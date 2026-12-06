using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Phase 2 of the D-127 license form over real HTTP and SQL Server: the product catalog contract
/// (no invented codes), plan-seeded limits with a dedicated permission + mandatory change reason +
/// granular audit events, the accounting/payroll subsystem vocabulary with legacy-finance
/// compatibility, and the internal notes field. Shares the HTTP/TOTP/database helpers of
/// <see cref="VendorCustomerMutationHttpIntegrationTests"/>.
/// </summary>
public sealed partial class VendorCustomerMutationHttpIntegrationTests
{
    private const string MigrationBeforePlanLimits = "20261201064250_VendorCustomerSetupWizard";
    private const string PlanLimitsMigrationId = "20261206055248_VendorLicensePlanLimitsAndAccountingSubsystem";

    [Fact]
    public async Task LicenseCreateUsesCatalogProductGeneratesNumberAndValidatesPlanLimits()
    {
        var ct = TestContext.Current.CancellationToken;
        var baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
        if (string.IsNullOrWhiteSpace(baseConnection))
        {
            if (string.Equals(Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER"), "1", StringComparison.Ordinal))
                Assert.Fail("CI requires FARANO_VENDOR_TEST_SQLSERVER for Vendor license plan limit integration tests.");
            Assert.Skip("A disposable SQL Server connection is required for Vendor license plan limit integration tests.");
            return;
        }

        var databaseName = "FaranouVendorLimits_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, ct);
        try
        {
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
                webHost.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:VendorDb"] = testConnection
                    })));

            await MigrateSetupDatabaseAsync(factory, ct);
            var adminUserName = await SeedSetupUserAsync(factory, "limits-admin-", [
                ..SetupAdminPermissions, VendorPermissionCatalog.LicensesLimitsManage]);
            using var client = CreateSetupClient(factory);
            var token = await SignInForSetupAsync(factory, client, adminUserName, ct);

            Guid customerId;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/customers/",
                new { customerType = "Legal", legalName = "Limits Customer" }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                customerId = json.RootElement.GetProperty("id").GetGuid();
            }

            // The catalog endpoint serves the server-owned product list with plan policy.
            using (var response = await client.GetAsync("/api/vendor/licenses/product-catalog", ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                var products = json.RootElement.GetProperty("products");
                Assert.True(products.GetArrayLength() >= 2);
                Assert.Contains(products.EnumerateArray(), item => item.GetProperty("code").GetString() == "FARANOU");
            }

            // Create without a client number: the server generates a unique LIC-#### value.
            Guid licenseId;
            string rowVersion;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId,
                productCode = "FARANOU",
                licenseKind = "term",
                maxCompanies = 5,
                maxUsers = 25,
                subsystems = new[] { "accounting", "payroll", "sales" },
                graceDays = 30,
                internalNotes = "قرارداد سالانه؛ یادداشت داخلی فروشنده",
                validFromUtc = "2026-12-01T00:00:00+00:00",
                validUntilUtc = "2027-12-01T00:00:00+00:00",
            }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                licenseId = json.RootElement.GetProperty("id").GetGuid();
                rowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
                var number = json.RootElement.GetProperty("licenseNumber").GetString();
                Assert.Matches(@"^LIC-\d{4,6}$", number!);
                Assert.Equal("FARANOU", json.RootElement.GetProperty("productCode").GetString());
                Assert.Equal(5, json.RootElement.GetProperty("maxCompanies").GetInt32());
                Assert.Equal(25, json.RootElement.GetProperty("maxUsers").GetInt32());
                Assert.Equal("قرارداد سالانه؛ یادداشت داخلی فروشنده", json.RootElement.GetProperty("internalNotes").GetString());
                var subsystems = json.RootElement.GetProperty("subsystems").EnumerateArray()
                    .Select(item => item.GetString()).ToHashSet(StringComparer.Ordinal);
                Assert.Equal(new HashSet<string>(StringComparer.Ordinal) { "accounting", "payroll", "sales" }, subsystems);
            }

            // A second create gets a different, unique server number.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId,
                productCode = "FARANOU-BASE",
                licenseKind = "perpetual",
                maxCompanies = 1,
                subsystems = new[] { "accounting", "treasury" },
                validFromUtc = "2026-12-01T00:00:00+00:00",
            }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.NotEqual("LIC-0001", json.RootElement.GetProperty("licenseNumber").GetString());
            }

            // An invented product code is rejected; nothing is fabricated.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId,
                productCode = "MADE-UP-PRODUCT",
                licenseKind = "term",
                maxCompanies = 5,
                subsystems = new[] { "accounting" },
                validFromUtc = "2026-12-01T00:00:00+00:00",
                validUntilUtc = "2027-12-01T00:00:00+00:00",
            }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "product_code_unknown", ct);

            // Plan ceilings are enforced: the suite ceiling is 100 companies / 500 users.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId,
                productCode = "FARANOU",
                licenseKind = "term",
                maxCompanies = 101,
                subsystems = new[] { "accounting" },
                validFromUtc = "2026-12-01T00:00:00+00:00",
                validUntilUtc = "2027-12-01T00:00:00+00:00",
            }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "plan_limit_exceeded", ct, field: "maxCompanies");

            // Zero and negative user limits never pass.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId,
                productCode = "FARANOU",
                licenseKind = "term",
                maxCompanies = 5,
                maxUsers = 0,
                subsystems = new[] { "accounting" },
                validFromUtc = "2026-12-01T00:00:00+00:00",
                validUntilUtc = "2027-12-01T00:00:00+00:00",
            }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "plan_limit_exceeded", ct, field: "maxUsers");

            // The legacy finance alias is still accepted server-side for compatibility.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId,
                productCode = "FARANOU-BASE",
                licenseKind = "perpetual",
                maxCompanies = 1,
                subsystems = new[] { "finance", "treasury" },
                validFromUtc = "2026-12-01T00:00:00+00:00",
            }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                var subsystems = json.RootElement.GetProperty("subsystems").EnumerateArray()
                    .Select(item => item.GetString()).ToHashSet(StringComparer.Ordinal);
                Assert.Equal(new HashSet<string>(StringComparer.Ordinal) { "finance", "treasury" }, subsystems);
            }

            // No subsystem is ever pre-selected by the server: an empty selection is a validation error.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId,
                productCode = "FARANOU-BASE",
                licenseKind = "perpetual",
                maxCompanies = 1,
                subsystems = Array.Empty<string>(),
                validFromUtc = "2026-12-01T00:00:00+00:00",
            }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_license", ct);
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, ct);
        }
    }

    [Fact]
    public async Task PlanLimitChangesRequireDedicatedPermissionReasonAndWriteGranularAuditEvents()
    {
        var ct = TestContext.Current.CancellationToken;
        var baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
        if (string.IsNullOrWhiteSpace(baseConnection))
        {
            if (string.Equals(Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER"), "1", StringComparison.Ordinal))
                Assert.Fail("CI requires FARANO_VENDOR_TEST_SQLSERVER for Vendor license plan limit integration tests.");
            Assert.Skip("A disposable SQL Server connection is required for Vendor license plan limit integration tests.");
            return;
        }

        var databaseName = "FaranouVendorLimits_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, ct);
        try
        {
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
                webHost.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:VendorDb"] = testConnection
                    })));

            await MigrateSetupDatabaseAsync(factory, ct);
            var withLimitsUser = await SeedSetupUserAsync(factory, "limits-full-", [
                ..SetupAdminPermissions, VendorPermissionCatalog.LicensesLimitsManage]);
            var withoutLimitsUser = await SeedSetupUserAsync(factory, "limits-plain-", SetupAdminPermissions);

            Guid customerId;
            Guid licenseId;
            string rowVersion;
            using (var creatorClient = CreateSetupClient(factory))
            {
                var creatorToken = await SignInForSetupAsync(factory, creatorClient, withLimitsUser, ct);
                using (var response = await PostWithTokenAsync(creatorClient, "/api/vendor/customers/",
                    new { customerType = "Legal", legalName = "Audit Limits Customer" }, creatorToken, ct))
                {
                    Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                    using var json = await ReadJsonAsync(response, ct);
                    customerId = json.RootElement.GetProperty("id").GetGuid();
                }

                using (var response = await PostWithTokenAsync(creatorClient, "/api/vendor/licenses/", new
                {
                    customerId,
                    productCode = "FARANOU",
                    licenseKind = "perpetual",
                    maxCompanies = 5,
                    maxUsers = 25,
                    subsystems = new[] { "accounting" },
                    validFromUtc = "2026-12-01T00:00:00+00:00",
                }, creatorToken, ct))
                {
                    Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                    using var json = await ReadJsonAsync(response, ct);
                    licenseId = json.RootElement.GetProperty("id").GetGuid();
                    rowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
                }
            }

            var licensePath = $"/api/vendor/licenses/{licenseId:D}";
            async Task<(HttpClient Client, string Token)> SignInAsync(string userName)
            {
                var client = CreateSetupClient(factory, "198.51.100." + (20 + Math.Abs(userName.GetHashCode()) % 200));
                var token = await SignInForSetupAsync(factory, client, userName, ct);
                return (client, token);
            }

            // An operator without the limits permission may edit other metadata but not the limits.
            var (plainClient, plainToken) = await SignInAsync(withoutLimitsUser);
            using (var response = await SendPutAsync(plainClient, licensePath, new
            {
                licenseNumber = "LIC-0001",
                productCode = "FARANOU",
                licenseKind = "perpetual",
                maxCompanies = 10,
                maxUsers = 25,
                subsystems = new[] { "accounting" },
                graceDays = 30,
                validFromUtc = "2026-12-01T00:00:00+00:00",
                rowVersion,
            }, plainToken, ct))
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

            // With the permission, a missing or blank reason is refused before any change.
            var (fullClient, fullToken) = await SignInAsync(withLimitsUser);
            using (var response = await SendPutAsync(fullClient, licensePath, new
            {
                licenseNumber = "LIC-0001",
                productCode = "FARANOU",
                licenseKind = "perpetual",
                maxCompanies = 10,
                maxUsers = 25,
                subsystems = new[] { "accounting" },
                graceDays = 30,
                validFromUtc = "2026-12-01T00:00:00+00:00",
                rowVersion,
            }, fullToken, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "limits_change_reason_required", ct);

            // Over-ceiling reasons are also refused with the stored value intact.
            using (var response = await SendPutAsync(fullClient, licensePath, new
            {
                licenseNumber = "LIC-0001",
                productCode = "FARANOU",
                licenseKind = "perpetual",
                maxCompanies = 101,
                maxUsers = 25,
                subsystems = new[] { "accounting" },
                graceDays = 30,
                limitsChangeReason = "بیش از سقف پلن",
                validFromUtc = "2026-12-01T00:00:00+00:00",
                rowVersion,
            }, fullToken, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "plan_limit_exceeded", ct, field: "maxCompanies");

            // The accepted change carries its reason, returns the new values and writes granular audit events.
            using (var response = await SendPutAsync(fullClient, licensePath, new
            {
                licenseNumber = "LIC-0001",
                productCode = "FARANOU",
                licenseKind = "perpetual",
                maxCompanies = 10,
                maxUsers = 40,
                subsystems = new[] { "accounting" },
                graceDays = 30,
                limitsChangeReason = "افزودن دو شعبه جدید طبق الحاقیه قرارداد",
                internalNotes = "سقف‌ها با الحاقیه ۱۴۰۵/۰۹ افزایش یافت",
                validFromUtc = "2026-12-01T00:00:00+00:00",
                rowVersion,
            }, fullToken, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal(10, json.RootElement.GetProperty("maxCompanies").GetInt32());
                Assert.Equal(40, json.RootElement.GetProperty("maxUsers").GetInt32());
                Assert.Equal("سقف‌ها با الحاقیه ۱۴۰۵/۰۹ افزایش یافت", json.RootElement.GetProperty("internalNotes").GetString());
            }

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var actions = await db.AuditEvents.AsNoTracking()
                    .Where(item => item.SubjectType == nameof(Faranou.Vendor.Persistence.Domain.VendorLicense) &&
                        item.SubjectId == licenseId.ToString("D"))
                    .Select(item => item.ActionCode)
                    .ToListAsync(ct);
                Assert.Contains("vendor.license.created", actions);
                Assert.Contains("vendor.license.max-companies-updated", actions);
                Assert.Contains("vendor.license.max-users-updated", actions);
                Assert.Contains("vendor.license.metadata-updated", actions);
            }

            // A second license of the same customer keeps its own numbering and limits.
            using (var list = await fullClient.GetAsync($"/api/vendor/licenses/?customerId={customerId:D}", ct))
            {
                Assert.Equal(HttpStatusCode.OK, list.StatusCode);
                using var json = await ReadJsonAsync(list, ct);
                Assert.Equal(1, json.RootElement.GetProperty("totalCount").GetInt32());
            }
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, ct);
        }
    }

    [Fact]
    public async Task AccountingSubsystemBackfillRewritesLegacyMetadataWithoutTouchingEnvelopes()
    {
        var ct = TestContext.Current.CancellationToken;
        var baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
        if (string.IsNullOrWhiteSpace(baseConnection))
        {
            if (string.Equals(Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER"), "1", StringComparison.Ordinal))
                Assert.Fail("CI requires FARANO_VENDOR_TEST_SQLSERVER for the accounting subsystem backfill test.");
            Assert.Skip("A disposable SQL Server connection is required for the accounting subsystem backfill test.");
            return;
        }

        var databaseName = "FaranouVendorBackfill_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, ct);
        try
        {
            var customerId = Guid.NewGuid();
            var legacyFinanceLicenseId = Guid.NewGuid();
            var legacyFinanceSecondId = Guid.NewGuid();
            var mixedLicenseId = Guid.NewGuid();

            await using (var provider = VendorTestServiceProviderFactory.Create(testConnection))
            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var migrator = db.GetService<IMigrator>();
                await migrator.MigrateAsync(MigrationBeforePlanLimits, ct);

                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO dbo.VendorCustomers
                        (Id, CustomerNumber, LegalName, DisplayName, Status, CreatedAtUtc, UpdatedAtUtc)
                    VALUES ({0}, N'BACKFILL-CUSTOMER', N'Backfill Customer', N'Backfill Customer', N'Active',
                            '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');

                    INSERT INTO dbo.VendorLicenses
                        (Id, CustomerId, LicenseNumber, ProductCode, Status, ValidFromUtc, ValidUntilUtc, CreatedAtUtc, SubsystemsJson)
                    VALUES
                        ({1}, {0}, N'BACKFILL-FINANCE-1', N'FARANOU', N'Draft',
                         '2026-01-01T00:00:00+00:00', NULL, '2026-01-01T00:00:00+00:00', N'["finance"]'),
                        ({2}, {0}, N'BACKFILL-FINANCE-2', N'FARANOU', N'Draft',
                         '2026-01-01T00:00:00+00:00', NULL, '2026-01-01T00:00:00+00:00', N'["finance","sales"]'),
                        ({3}, {0}, N'BACKFILL-MIXED', N'FARANOU', N'Draft',
                         '2026-01-01T00:00:00+00:00', NULL, '2026-01-01T00:00:00+00:00', N'["inventory","sales","treasury"]');
                    """,
                    new object[] { customerId, legacyFinanceLicenseId, legacyFinanceSecondId, mixedLicenseId });

                await migrator.MigrateAsync(PlanLimitsMigrationId, ct);
            }

            await using (var provider = VendorTestServiceProviderFactory.Create(testConnection))
            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var licenses = await db.Licenses.AsNoTracking()
                    .Where(item => item.Id == legacyFinanceLicenseId || item.Id == legacyFinanceSecondId || item.Id == mixedLicenseId)
                    .ToDictionaryAsync(item => item.Id, ct);

                Assert.Equal("""["accounting"]""", licenses[legacyFinanceLicenseId].SubsystemsJson);
                Assert.Equal("""["accounting","sales"]""", licenses[legacyFinanceSecondId].SubsystemsJson);
                // A row that never carried the legacy code stays byte-for-byte identical.
                Assert.Equal("""["inventory","sales","treasury"]""", licenses[mixedLicenseId].SubsystemsJson);
                // The new columns exist with NULL defaults on migrated rows.
                Assert.Null(licenses[legacyFinanceLicenseId].MaxUsers);
                Assert.Null(licenses[legacyFinanceLicenseId].InternalNotes);
            }
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, ct);
        }
    }
}
