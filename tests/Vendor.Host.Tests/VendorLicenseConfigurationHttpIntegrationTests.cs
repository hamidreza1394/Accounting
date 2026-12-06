using System.Net;
using System.Text.Json;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Phase-1 license configuration guarantees over real HTTP + SQL Server: server-owned numbering,
/// idempotent create (one immutable row per key, complete normalized fingerprint comparison),
/// catalog-only products, plan-owned ceilings for maxCompanies AND per-company maxUsers, mandatory
/// limit-change reasons with fail-closed, reference-keyed from/to audit metadata, the D-094 Trade
/// gate, payroll acceptance and the license-defaults bootstrap endpoint. Shares the partial harness
/// of <see cref="VendorCustomerMutationHttpIntegrationTests"/>.
/// </summary>
public sealed partial class VendorCustomerMutationHttpIntegrationTests
{
    [Fact]
    public async Task LicenseConfigurationEnforcesCatalogPlanCeilingReasonAndIdempotency()
    {
        var ct = TestContext.Current.CancellationToken;
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        var databaseName = "FaranouVendorLicenseConfig_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, ct);
        try
        {
            await using var factory = CreateSetupFactory(testConnection, configureServices: services =>
                services.PostConfigure<VendorLicensingOptions>(options =>
                {
                    // A bounded user ceiling so the per-company maxUsers rule is reachable over HTTP:
                    // the structural payload bound is 1,000,000, equal to the seed ceiling, so a
                    // smaller configured ceiling is what makes the plan rule testable end to end.
                    options.Plans =
                    [
                        new VendorLicensePlan
                        {
                            Code = "standard", Label = "پایه", DefaultMaxCompanies = 1,
                            MaxCompaniesCeiling = 100, DefaultMaxUsers = 10, MaxUsersCeiling = 500,
                        },
                    ];
                }));
            await MigrateSetupDatabaseAsync(factory, ct);
            var adminUserName = await SeedSetupUserAsync(factory, "liccfg-admin-", SetupAdminPermissions);
            using var client = CreateSetupClient(factory);
            var token = await SignInForSetupAsync(factory, client, adminUserName, ct);

            Guid customerId;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/customers/",
                new { customerType = "Individual", legalName = "License Config Customer" }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                customerId = json.RootElement.GetProperty("id").GetGuid();
            }

            // license-defaults: server-owned catalog, resolved product and plan defaults/ceilings.
            int ceiling;
            using (var response = await client.GetAsync($"/api/vendor/license-defaults?customerId={customerId:D}", ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                var products = json.RootElement.GetProperty("products").EnumerateArray()
                    .Select(item => item.GetProperty("code").GetString()).ToArray();
                Assert.Contains("FARANOU-BASE", products);
                Assert.Equal("FARANOU-BASE", json.RootElement.GetProperty("resolvedProductCode").GetString());
                Assert.Equal("standard", json.RootElement.GetProperty("plan").GetProperty("code").GetString());
                ceiling = json.RootElement.GetProperty("plan").GetProperty("maxCompaniesCeiling").GetInt32();
                Assert.True(ceiling >= 1);
                Assert.Equal(1, json.RootElement.GetProperty("plan").GetProperty("defaultMaxCompanies").GetInt32());
            }

            DateTimeOffset validFrom = DateTimeOffset.UtcNow.AddDays(-1);

            // Fabricated product codes never reach a row (catalog-only).
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "NOT-A-REAL-PRODUCT", validFromUtc = validFrom,
                licenseKind = "perpetual", maxCompanies = 1, subsystems = new[] { "finance" }, graceDays = 30
            }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_product", ct, field: "productCode");

            // The plan ceiling is enforced server-side on create.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "FARANOU-BASE", validFromUtc = validFrom,
                licenseKind = "perpetual", maxCompanies = ceiling + 1, subsystems = new[] { "finance" }, graceDays = 30
            }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "limit_above_plan_ceiling", ct, field: "maxCompanies");

            // D-094: Trade is company-scoped; the installation-level path gets a precise reason.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "FARANOU-BASE", validFromUtc = validFrom,
                licenseKind = "perpetual", maxCompanies = 1, subsystems = new[] { "finance", "TRADE_IMPORT" }, graceDays = 30
            }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "trade_requires_company_scope", ct, field: "subsystems");

            // Payroll is a first-class installation-level subsystem of the six-subsystem release.
            Guid licenseId;
            string licenseNumber;
            string rowVersion;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "FARANOU-BASE", validFromUtc = validFrom,
                licenseKind = "perpetual", maxCompanies = 1, subsystems = new[] { "finance", "payroll" }, graceDays = 30,
                idempotencyKey = "phase1-key-0001"
            }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                licenseId = json.RootElement.GetProperty("id").GetGuid();
                licenseNumber = json.RootElement.GetProperty("licenseNumber").GetString()!;
                rowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
                Assert.StartsWith("LIC-", licenseNumber, StringComparison.Ordinal);
                Assert.Contains("payroll", json.RootElement.GetProperty("subsystems")
                    .EnumerateArray().Select(item => item.GetString()));
                Assert.Equal("standard", json.RootElement.GetProperty("planCode").GetString());
            }

            // Idempotent replay: same key + same payload → 200 with the SAME license, no second row.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "FARANOU-BASE", validFromUtc = validFrom,
                licenseKind = "perpetual", maxCompanies = 1, subsystems = new[] { "finance", "payroll" }, graceDays = 30,
                idempotencyKey = "phase1-key-0001"
            }, token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal(licenseId, json.RootElement.GetProperty("id").GetGuid());
                Assert.Equal(licenseNumber, json.RootElement.GetProperty("licenseNumber").GetString());
            }

            // The same key with a divergent payload conflicts; it never becomes a second license.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "FARANOU-BASE", validFromUtc = validFrom,
                licenseKind = "perpetual", maxCompanies = 2, subsystems = new[] { "finance" }, graceDays = 30,
                idempotencyKey = "phase1-key-0001"
            }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "idempotency_key_mismatch", ct);

            // Changing ONLY the subsystems of an otherwise identical replay also conflicts: every
            // normalized create input participates in the persisted fingerprint.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "FARANOU-BASE", validFromUtc = validFrom,
                licenseKind = "perpetual", maxCompanies = 1, subsystems = new[] { "finance", "payroll", "sales" }, graceDays = 30,
                idempotencyKey = "phase1-key-0001"
            }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "idempotency_key_mismatch", ct);

            // The plan's user ceiling also bounds per-company maxUsers on create.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "FARANOU-BASE", licenseKind = "perpetual", maxCompanies = 1,
                graceDays = 30, validFromUtc = validFrom,
                companies = new[]
                {
                    new { descriptor = "Too Big", modules = new[] { "finance" }, maxUsers = 600, features = Array.Empty<object>() }
                }
            }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "limit_above_plan_ceiling", ct, field: "maxUsers");

            // Changing maxCompanies without a mandatory reason is rejected before any mutation.
            // (PUT requires the licenseNumber field; the stored value is echoed and never rewritten.)
            using (var response = await SendPutAsync(client, $"/api/vendor/licenses/{licenseId:D}", new
            {
                licenseNumber, productCode = "FARANOU-BASE", validFromUtc = validFrom,
                licenseKind = "perpetual", maxCompanies = 2, subsystems = new[] { "finance", "payroll" }, graceDays = 30,
                rowVersion
            }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "limit_change_reason_required", ct, field: "limitChangeReason");

            // With the reason the change succeeds; the license number stays server-owned.
            using (var response = await SendPutAsync(client, $"/api/vendor/licenses/{licenseId:D}", new
            {
                licenseNumber = "CLIENT-ATTEMPTED-NUMBER",
                productCode = "FARANOU-BASE", validFromUtc = validFrom,
                licenseKind = "perpetual", maxCompanies = 2, subsystems = new[] { "finance", "payroll" }, graceDays = 30,
                limitChangeReason = "expand capacity for the second entity",
                rowVersion
            }, token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal(licenseNumber, json.RootElement.GetProperty("licenseNumber").GetString());
                Assert.Equal(2, json.RootElement.GetProperty("maxCompanies").GetInt32());
                rowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }

            // A retry of the ORIGINAL create after the license was edited still returns the same
            // row: replay compares against the persisted immutable create fingerprint, never the
            // mutable current row state (comparing MaxCompanies would now wrongly return 409).
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "FARANOU-BASE", validFromUtc = validFrom,
                licenseKind = "perpetual", maxCompanies = 1, subsystems = new[] { "finance", "payroll" }, graceDays = 30,
                idempotencyKey = "phase1-key-0001"
            }, token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal(licenseId, json.RootElement.GetProperty("id").GetGuid());
            }

            // The stored plan owns the ceiling on edit too.
            using (var response = await SendPutAsync(client, $"/api/vendor/licenses/{licenseId:D}", new
            {
                licenseNumber, productCode = "FARANOU-BASE", validFromUtc = validFrom,
                licenseKind = "perpetual", maxCompanies = ceiling + 5, subsystems = new[] { "finance", "payroll" }, graceDays = 30,
                limitChangeReason = "attempt above the plan ceiling",
                rowVersion
            }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "limit_above_plan_ceiling", ct, field: "maxCompanies");

            // A reason carrying a control character can never be recorded in the audit metadata:
            // rejected at the boundary instead of committing an unaudited limit change.
            using (var response = await SendPutAsync(client, $"/api/vendor/licenses/{licenseId:D}", new
            {
                licenseNumber, productCode = "FARANOU-BASE", validFromUtc = validFrom,
                licenseKind = "perpetual", maxCompanies = 3, subsystems = new[] { "finance", "payroll" }, graceDays = 30,
                limitChangeReason = "capacity\u0001increase",
                rowVersion
            }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_license", ct, field: "limitChangeReason");

            // A blank/whitespace-only idempotency key means "no key": two such creates both succeed
            // (the key is normalized to NULL and never stored), so the empty string can never
            // collide inside the filtered unique index.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "FARANOU-BASE", validFromUtc = validFrom,
                licenseKind = "perpetual", maxCompanies = 1, subsystems = new[] { "finance" }, graceDays = 30,
                idempotencyKey = "   "
            }, token, ct))
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "FARANOU-BASE", validFromUtc = validFrom,
                licenseKind = "perpetual", maxCompanies = 1, subsystems = new[] { "sales" }, graceDays = 30,
                idempotencyKey = "   "
            }, token, ct))
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);

            // Audit: plan default (initial) + submitted (final) on create; from/to + reason on change.
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var created = await db.AuditEvents.AsNoTracking().SingleAsync(
                    item => item.ActionCode == "vendor.license.created" && item.SubjectId == licenseId.ToString("D"), ct);
                Assert.NotNull(created.MetadataJson);
                Assert.Contains("\"plan\":\"standard\"", created.MetadataJson, StringComparison.Ordinal);
                Assert.Contains("\"from\":\"1\"", created.MetadataJson, StringComparison.Ordinal);
                Assert.Contains("\"to\":\"1\"", created.MetadataJson, StringComparison.Ordinal);

                var limits = await db.AuditEvents.AsNoTracking().SingleAsync(
                    item => item.ActionCode == "vendor.license.limits-updated" && item.SubjectId == licenseId.ToString("D"), ct);
                Assert.NotNull(limits.MetadataJson);
                Assert.Contains("expand capacity for the second entity", limits.MetadataJson, StringComparison.Ordinal);
                Assert.Contains("\"from\":\"1\"", limits.MetadataJson, StringComparison.Ordinal);
                Assert.Contains("\"to\":\"2\"", limits.MetadataJson, StringComparison.Ordinal);

                // Exactly one row for the key: the replay never inserted a duplicate.
                Assert.Equal(1, await db.Licenses.AsNoTracking()
                    .CountAsync(item => item.IdempotencyKey == "phase1-key-0001", ct));
                var stored = await db.Licenses.AsNoTracking().SingleAsync(item => item.Id == licenseId, ct);
                Assert.Equal(licenseNumber, stored.LicenseNumber);
                Assert.Equal("standard", stored.PlanCode);
            }

            // D-094 the other way: Trade is accepted as a per-company module of a v2 license; the
            // created license also drives the combined-change audit assertions below.
            Guid v2LicenseId;
            string v2Number;
            string v2RowVersion;
            string v2Reference;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "FARANOU-BASE", licenseKind = "perpetual", maxCompanies = 1,
                graceDays = 30, validFromUtc = validFrom,
                companies = new[]
                {
                    new { descriptor = "Trade Desk", modules = new[] { "TRADE_IMPORT" }, maxUsers = 3, features = Array.Empty<object>() }
                }
            }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                v2LicenseId = json.RootElement.GetProperty("id").GetGuid();
                v2Number = json.RootElement.GetProperty("licenseNumber").GetString()!;
                v2RowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
                v2Reference = json.RootElement.GetProperty("companies").EnumerateArray().Single()
                    .GetProperty("companyReference").GetString()!;
            }

            // A combined change (maxCompanies AND a surviving company's maxUsers) records BOTH limit
            // transitions as separate allow-listed audit cards — the company card keyed by the
            // stable reference — and a Persian reason stays literal in the canonical metadata.
            using (var response = await SendPutAsync(client, $"/api/vendor/licenses/{v2LicenseId:D}", new
            {
                licenseNumber = v2Number, productCode = "FARANOU-BASE", licenseKind = "perpetual", maxCompanies = 2,
                graceDays = 30, validFromUtc = validFrom,
                companies = new[]
                {
                    new { companyReference = v2Reference, descriptor = "Trade Desk", modules = new[] { "TRADE_IMPORT" }, maxUsers = 9, features = Array.Empty<object>() }
                },
                limitChangeReason = "افزایش ظرفیت برای شعبهٔ دوم",
                rowVersion = v2RowVersion
            }, token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                v2RowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }

            // The stored plan also bounds per-company maxUsers on edit.
            using (var response = await SendPutAsync(client, $"/api/vendor/licenses/{v2LicenseId:D}", new
            {
                licenseNumber = v2Number, productCode = "FARANOU-BASE", licenseKind = "perpetual", maxCompanies = 2,
                graceDays = 30, validFromUtc = validFrom,
                companies = new[]
                {
                    new { companyReference = v2Reference, descriptor = "Trade Desk", modules = new[] { "TRADE_IMPORT" }, maxUsers = 600, features = Array.Empty<object>() }
                },
                limitChangeReason = "above the user ceiling",
                rowVersion = v2RowVersion
            }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "limit_above_plan_ceiling", ct, field: "maxUsers");

            // Audit of the combined change: exactly one maxCompanies card (1→2) and one
            // reference-keyed companyMaxUsers card (ref:3→ref:9), both carrying the Persian reason.
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var combinedCards = await db.AuditEvents.AsNoTracking().Where(
                        item => item.ActionCode == "vendor.license.limits-updated" && item.SubjectId == v2LicenseId.ToString("D"))
                    .ToListAsync(ct);
                Assert.Equal(2, combinedCards.Count);
                Assert.Contains(combinedCards, card =>
                    card.MetadataJson != null &&
                    card.MetadataJson.Contains("\"field\":\"maxCompanies\"", StringComparison.Ordinal) &&
                    card.MetadataJson.Contains("\"from\":\"1\"", StringComparison.Ordinal) &&
                    card.MetadataJson.Contains("\"to\":\"2\"", StringComparison.Ordinal) &&
                    card.MetadataJson.Contains("افزایش ظرفیت", StringComparison.Ordinal));
                Assert.Contains(combinedCards, card =>
                    card.MetadataJson != null &&
                    card.MetadataJson.Contains("\"field\":\"companyMaxUsers\"", StringComparison.Ordinal) &&
                    card.MetadataJson.Contains(v2Reference, StringComparison.Ordinal) &&
                    card.MetadataJson.Contains(":3\"", StringComparison.Ordinal) &&
                    card.MetadataJson.Contains(":9\"", StringComparison.Ordinal));
            }
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
        }
    }
}
