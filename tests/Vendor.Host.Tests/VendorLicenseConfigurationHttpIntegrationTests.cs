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
/// limit-change reasons with fail-closed, reference-keyed from/to audit metadata, the Trade
/// company-scope gate (D-059), payroll acceptance and the license-defaults bootstrap endpoint.
/// Shares the partial harness of <see cref="VendorCustomerMutationHttpIntegrationTests"/>.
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

            // Trade is a company-level entitlement (D-059 and the v2/v3 license contracts, not the
            // D-094 Trade migration policy); the installation-level path gets a precise reason.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "FARANOU-BASE", validFromUtc = validFrom,
                licenseKind = "perpetual", maxCompanies = 1, subsystems = new[] { "finance", "TRADE_IMPORT" }, graceDays = 30
            }, token, ct))
            {
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "trade_requires_company_scope", ct, field: "subsystems");
                // The reason is observable behavior: it must cite the real basis (D-059 / the v2
                // contract) and must never attribute the entitlement rule to the D-094 migration policy.
                using var reasonJson = await ReadJsonAsync(response, ct);
                var reason = reasonJson.RootElement.GetProperty("reason").GetString()!;
                Assert.Contains("D-059", reason, StringComparison.Ordinal);
                Assert.DoesNotContain("D-094", reason, StringComparison.Ordinal);
            }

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

            // The other direction: Trade is accepted as a per-company module of a v2 license (D-059
            // company-level entitlement); the created license also drives the combined-change audit
            // assertions below.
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

    [Fact]
    public async Task SecondLicenseForTheSameInstallationIsRejected()
    {
        var ct = TestContext.Current.CancellationToken;
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        var databaseName = "FaranouVendorOneLicense_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, ct);
        try
        {
            await using var factory = CreateSetupFactory(testConnection, configureServices: null);
            await MigrateSetupDatabaseAsync(factory, ct);
            var adminUserName = await SeedSetupUserAsync(factory, "onelic-admin-", SetupAdminPermissions);
            using var client = CreateSetupClient(factory);
            var token = await SignInForSetupAsync(factory, client, adminUserName, ct);

            Guid customerId;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/customers/",
                new { customerType = "Individual", legalName = "One License Customer" }, token, ct))
            {
                using var json = await ReadJsonAsync(response, ct);
                customerId = json.RootElement.GetProperty("id").GetGuid();
            }

            Guid installationId;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/installations/",
                new { customerId, name = "install", environment = "Production", deploymentType = "Dedicated" }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                installationId = json.RootElement.GetProperty("id").GetGuid();
            }

            object License(string key) => new
            {
                customerId, installationId, productCode = "FARANOU-BASE", validFromUtc = DateTimeOffset.UtcNow.AddDays(-1),
                licenseKind = "perpetual", maxCompanies = 1, subsystems = new[] { "finance" }, graceDays = 30,
                idempotencyKey = key
            };

            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", License("one-license-1"), token, ct))
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", License("one-license-2"), token, ct))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "installation_license_exists", ct);

            async Task<Guid> CreateInstallation(string name)
            {
                using var response = await PostWithTokenAsync(client, "/api/vendor/installations/",
                    new { customerId, name, environment = "Production", deploymentType = "Dedicated" }, token, ct);
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                return json.RootElement.GetProperty("id").GetGuid();
            }

            Task<HttpResponseMessage> Create(Guid target, string key) => PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, installationId = target, productCode = "FARANOU-BASE",
                validFromUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
                licenseKind = "perpetual", maxCompanies = 1, subsystems = new[] { "finance" }, graceDays = 30, idempotencyKey = key
            }, token, ct);

            static async Task<HttpStatusCode[]> StatusCodesOf(IEnumerable<Task<HttpResponseMessage>> calls)
            {
                var responses = await Task.WhenAll(calls);
                var codes = responses.Select(response => response.StatusCode).ToArray();
                foreach (var response in responses) response.Dispose();
                return codes;
            }

            // Different requests for one installation at the same time: exactly one license is created.
            var raced = await CreateInstallation("raced");
            var different = await StatusCodesOf(Enumerable.Range(0, 6).Select(index => Create(raced, $"race-{index}")));
            Assert.Single(different, code => code == HttpStatusCode.Created);
            Assert.Equal(5, different.Count(code => code == HttpStatusCode.Conflict));

            // The same keyed request sent several times at once is replayed, never called a duplicate license.
            var repeated = await CreateInstallation("repeated");
            var same = await StatusCodesOf(Enumerable.Range(0, 4).Select(_ => Create(repeated, "same-key")));
            Assert.Single(same, code => code == HttpStatusCode.Created);
            Assert.Equal(3, same.Count(code => code == HttpStatusCode.OK));

            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            Assert.Equal(1, await db.Licenses.CountAsync(item => item.InstallationId == raced, ct));
            Assert.Equal(1, await db.Licenses.CountAsync(item => item.InstallationId == repeated, ct));
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
        }
    }

    /// <summary>
    /// Review-hardening guarantees: blank idempotency keys create instead of conflicting, the plan's
    /// per-company user ceiling binds on create and edit, unnormalizable limit-change reasons fail
    /// closed, each changed limit records its own audit event, and a keyed create replays from the
    /// immutable fingerprint even after the license was edited.
    /// </summary>
    [Fact]
    public async Task LicenseUserCeilingBlankKeyFailClosedReasonsAndFingerprintReplay()
    {
        var ct = TestContext.Current.CancellationToken;
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        var databaseName = "FaranouVendorUserCeiling_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, ct);
        try
        {
            // An operator-configured plan list replaces the seeds (EffectivePlans), and its low user
            // ceiling makes the plan limit bite below the structural 1M company cap.
            await using var factory = CreateSetupFactory(testConnection, services =>
                services.Configure<VendorLicensingOptions>(options =>
                {
                    options.Plans =
                    [
                        new VendorLicensePlan
                        {
                            Code = VendorLicensePlanCodes.Standard,
                            Label = "پایه",
                            DefaultMaxCompanies = 1,
                            MaxCompaniesCeiling = 100,
                            DefaultMaxUsers = 10,
                            MaxUsersCeiling = 50,
                        },
                    ];
                }));
            await MigrateSetupDatabaseAsync(factory, ct);
            var adminUserName = await SeedSetupUserAsync(factory, "userceil-admin-", SetupAdminPermissions);
            using var client = CreateSetupClient(factory);
            var token = await SignInForSetupAsync(factory, client, adminUserName, ct);

            Guid customerId;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/customers/",
                new { customerType = "Individual", legalName = "User Ceiling Customer" }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                customerId = json.RootElement.GetProperty("id").GetGuid();
            }

            DateTimeOffset validFrom = DateTimeOffset.UtcNow.AddDays(-1);
            object Company(string descriptor, int maxUsers, string? reference = null) => new
            {
                companyReference = reference,
                descriptor,
                modules = new[] { "finance" },
                maxUsers,
                features = Array.Empty<object>(),
            };

            // A blank idempotency key is "no key": the create succeeds instead of conflicting (#4).
            Guid blankKeyId;
            string blankKeyNumber;
            string blankKeyReference;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "FARANOU-BASE", licenseKind = "perpetual", maxCompanies = 1,
                graceDays = 30, validFromUtc = validFrom,
                companies = new[] { Company("Blank Key Desk", 40) },
                idempotencyKey = ""
            }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                blankKeyId = json.RootElement.GetProperty("id").GetGuid();
                blankKeyNumber = json.RootElement.GetProperty("licenseNumber").GetString()!;
                blankKeyReference = json.RootElement.GetProperty("companies").EnumerateArray().Single()
                    .GetProperty("companyReference").GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(blankKeyNumber));
                Assert.True(Guid.TryParseExact(blankKeyReference!, "D", out _));
            }

            // The plan owns the per-company user ceiling on create: 51 > 50 (#5).
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "FARANOU-BASE", licenseKind = "perpetual", maxCompanies = 1,
                graceDays = 30, validFromUtc = validFrom,
                companies = new[] { Company("Over Ceiling", 51) },
            }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "limit_above_plan_ceiling", ct, field: "maxUsers");

            // Keyed create: the fingerprint baseline for replay decisions (#7/#8).
            const string fingerprintKey = "phase1-key-fingerprint";
            Guid licenseId;
            string licenseNumber;
            string rowVersion;
            string survivorReference;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "FARANOU-BASE", licenseKind = "perpetual", maxCompanies = 1,
                graceDays = 30, validFromUtc = validFrom,
                companies = new[] { Company("Fingerprint Desk", 40) },
                idempotencyKey = fingerprintKey
            }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                licenseId = json.RootElement.GetProperty("id").GetGuid();
                licenseNumber = json.RootElement.GetProperty("licenseNumber").GetString()!;
                rowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
                survivorReference = json.RootElement.GetProperty("companies").EnumerateArray().Single()
                    .GetProperty("companyReference").GetString()!;
            }

            // Same key + same normalized payload replays as 200 before any edit.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "FARANOU-BASE", licenseKind = "perpetual", maxCompanies = 1,
                graceDays = 30, validFromUtc = validFrom,
                companies = new[] { Company("Fingerprint Desk", 40) },
                idempotencyKey = fingerprintKey
            }, token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal(licenseId, json.RootElement.GetProperty("id").GetGuid());
            }

            // Same key with a divergent payload still conflicts.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "FARANOU-BASE", licenseKind = "perpetual", maxCompanies = 1,
                graceDays = 30, validFromUtc = validFrom,
                companies = new[] { Company("Fingerprint Desk", 41) },
                idempotencyKey = fingerprintKey
            }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "idempotency_key_mismatch", ct);

            var licensePath = $"/api/vendor/licenses/{licenseId:D}";
            object PutBody(object[] companies, string? reason, string currentRowVersion, int maxCompanies = 1) => new
            {
                licenseNumber, productCode = "FARANOU-BASE", licenseKind = "perpetual",
                maxCompanies, graceDays = 30, validFromUtc = validFrom, companies,
                limitChangeReason = reason, rowVersion = currentRowVersion,
            };

            // A reason that cannot be normalized (control character) fails closed instead of being
            // silently dropped from the audit metadata (#9/#11).
            using (var response = await SendPutAsync(client, licensePath,
                PutBody([Company("Fingerprint Desk", 45, survivorReference)], "budget\u0007raise", rowVersion), token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_license", ct, field: "limitChangeReason");
            // The failed attempt left the row untouched: the stale retry below proves the rowVersion.

            // A Persian reason normalizes and the user-limit change is accepted with its own event.
            using (var response = await SendPutAsync(client, licensePath,
                PutBody([Company("Fingerprint Desk", 45, survivorReference)], "افزایش سقف کاربران برای تیم فروش", rowVersion), token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal(45, json.RootElement.GetProperty("companies").EnumerateArray().Single()
                    .GetProperty("maxUsers").GetInt32());
                rowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }

            // Raising maxCompanies and moving a surviving company's maxUsers in one request records
            // two separate audit events, one per changed limit (#6 Hhl).
            using (var response = await SendPutAsync(client, licensePath,
                PutBody(
                    [
                        Company("Fingerprint Desk", 30, survivorReference),
                        Company("Second Desk", 10),
                    ],
                    "grow the desk footprint for the second entity", rowVersion, maxCompanies: 2), token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal(2, json.RootElement.GetProperty("maxCompanies").GetInt32());
                Assert.Equal(2, json.RootElement.GetProperty("companies").EnumerateArray().Count());
                rowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }

            // The plan owns the user ceiling on edit too: 51 > 50 (#5), rejected before any mutation.
            using (var response = await SendPutAsync(client, licensePath,
                PutBody(
                    [
                        Company("Fingerprint Desk", 51, survivorReference),
                        Company("Second Desk", 10),
                    ],
                    reason: null, rowVersion, maxCompanies: 2), token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "limit_above_plan_ceiling", ct, field: "maxUsers");

            // Replay after the edits still returns the same license: the fingerprint is immutable (#7/#8).
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "FARANOU-BASE", licenseKind = "perpetual", maxCompanies = 1,
                graceDays = 30, validFromUtc = validFrom,
                companies = new[] { Company("Fingerprint Desk", 40) },
                idempotencyKey = fingerprintKey
            }, token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal(licenseId, json.RootElement.GetProperty("id").GetGuid());
                Assert.Equal(licenseNumber, json.RootElement.GetProperty("licenseNumber").GetString());
            }

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();

                // One row per key and exactly one row for the blank key (never a duplicate).
                Assert.Equal(1, await db.Licenses.AsNoTracking()
                    .CountAsync(item => item.IdempotencyKey == fingerprintKey, ct));
                Assert.Equal(1, await db.Licenses.AsNoTracking()
                    .CountAsync(item => item.Id == blankKeyId && item.IdempotencyKey == null, ct));
                Assert.Equal(1, await db.Licenses.AsNoTracking()
                    .CountAsync(item => item.Id == blankKeyId && item.LicenseNumber == blankKeyNumber, ct));

                var limitEvents = await db.AuditEvents.AsNoTracking()
                    .Where(item => item.ActionCode == "vendor.license.limits-updated"
                        && item.SubjectId == licenseId.ToString("D"))
                    .ToListAsync(ct);
                // One event for the Persian single-limit change, two for the combined change.
                Assert.Equal(3, limitEvents.Count);
                Assert.Single(limitEvents, item =>
                    item.MetadataJson != null &&
                    item.MetadataJson.Contains("\"field\":\"companyMaxUsers\"", StringComparison.Ordinal) &&
                    item.MetadataJson.Contains($"\"from\":\"{survivorReference}:40\"", StringComparison.Ordinal) &&
                    item.MetadataJson.Contains($"\"to\":\"{survivorReference}:45\"", StringComparison.Ordinal));
                Assert.Single(limitEvents, item =>
                    item.MetadataJson != null &&
                    item.MetadataJson.Contains("\"field\":\"maxCompanies\"", StringComparison.Ordinal) &&
                    item.MetadataJson.Contains("\"from\":\"1\"", StringComparison.Ordinal) &&
                    item.MetadataJson.Contains("\"to\":\"2\"", StringComparison.Ordinal));
                Assert.Single(limitEvents, item =>
                    item.MetadataJson != null &&
                    item.MetadataJson.Contains("\"field\":\"companyMaxUsers\"", StringComparison.Ordinal) &&
                    item.MetadataJson.Contains($"\"from\":\"{survivorReference}:45\"", StringComparison.Ordinal) &&
                    item.MetadataJson.Contains($"\"to\":\"{survivorReference}:30\"", StringComparison.Ordinal));

                // The blank-key create never stored an idempotency fingerprint either.
                var blankKeyRow = await db.Licenses.AsNoTracking().SingleAsync(item => item.Id == blankKeyId, ct);
                Assert.Null(blankKeyRow.IdempotencyFingerprint);
                var keyedRow = await db.Licenses.AsNoTracking().SingleAsync(item => item.Id == licenseId, ct);
                Assert.Equal(64, keyedRow.IdempotencyFingerprint!.Length);
            }
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
        }
    }
}
