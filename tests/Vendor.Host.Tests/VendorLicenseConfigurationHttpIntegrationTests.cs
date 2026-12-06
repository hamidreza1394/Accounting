using System.Net;
using System.Text.Json;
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
/// idempotent create (one row per key), catalog-only products, plan-owned ceilings, mandatory
/// limit-change reasons with from/to audit metadata, the D-094 Trade gate, payroll acceptance and
/// the license-defaults bootstrap endpoint. Shares the partial harness of
/// <see cref="VendorCustomerMutationHttpIntegrationTests"/>.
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
            await using var factory = CreateSetupFactory(testConnection, configureServices: null);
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

            // The stored plan owns the ceiling on edit too.
            using (var response = await SendPutAsync(client, $"/api/vendor/licenses/{licenseId:D}", new
            {
                licenseNumber, productCode = "FARANOU-BASE", validFromUtc = validFrom,
                licenseKind = "perpetual", maxCompanies = ceiling + 5, subsystems = new[] { "finance", "payroll" }, graceDays = 30,
                limitChangeReason = "attempt above the plan ceiling",
                rowVersion
            }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "limit_above_plan_ceiling", ct, field: "maxCompanies");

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

            // D-094 the other way: Trade is accepted as a per-company module of a v2 license.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, productCode = "FARANOU-BASE", licenseKind = "perpetual", maxCompanies = 1,
                graceDays = 30, validFromUtc = validFrom,
                companies = new[]
                {
                    new { descriptor = "Trade Desk", modules = new[] { "TRADE_IMPORT" }, maxUsers = 3, features = Array.Empty<object>() }
                }
            }, token, ct))
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
        }
    }
}
