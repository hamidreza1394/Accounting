using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// D-127 customer setup wizard over real HTTP and SQL Server: minimal customer data, server numbering,
/// immutability, identifier uniqueness, and a wizard whose step completion is proven only by persisted
/// evidence (a successful signed acknowledgement), never by client claims.
/// Shares the HTTP/TOTP/database helpers of <see cref="VendorCustomerMutationHttpIntegrationTests"/>.
/// </summary>
public sealed partial class VendorCustomerMutationHttpIntegrationTests
{
    private const string SetupPassword = "Strong-Vendor#2026-Setup-Wizard";

    [Fact]
    public async Task CustomerSetupWizardUsesMinimalDataServerNumbersAndPersistedEvidenceOnly()
    {
        var ct = TestContext.Current.CancellationToken;
        var baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
        if (string.IsNullOrWhiteSpace(baseConnection))
        {
            if (string.Equals(Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER"), "1", StringComparison.Ordinal))
                Assert.Fail("CI requires FARANO_VENDOR_TEST_SQLSERVER for Vendor customer setup integration tests.");
            Assert.Skip("A disposable SQL Server connection is required for Vendor customer setup integration tests.");
            return;
        }

        var databaseName = "FaranouVendorSetup_" + Guid.NewGuid().ToString("N");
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
            var adminUserName = await SeedSetupUserAsync(factory, "setup-admin-", SetupAdminPermissions);
            using var client = CreateSetupClient(factory);
            var token = await SignInForSetupAsync(factory, client, adminUserName, ct);

            // --- Customer: minimal data (type + name), server number, DisplayName defaults to LegalName.
            Guid individualId;
            string individualVersion;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/customers/",
                new { customerType = "Individual", legalName = "Minimal Individual" }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal("CUS-0001", json.RootElement.GetProperty("customerNumber").GetString());
                Assert.Equal("Minimal Individual", json.RootElement.GetProperty("displayName").GetString());
                Assert.Equal("Individual", json.RootElement.GetProperty("customerType").GetString());
                Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("nationalCode").ValueKind);
                individualId = json.RootElement.GetProperty("id").GetGuid();
                individualVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }

            using (var response = await PostWithTokenAsync(client, "/api/vendor/customers/",
                new { legalName = "Missing Type" }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_customer", ct, field: "customerType");

            const string legalNationalId = "10100000001";
            Guid legalId;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/customers/",
                new { customerType = "Legal", legalName = "Legal Co", nationalId = "۱۰۱۰۰۰۰۰۰۰۱", postalCode = "" }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal("CUS-0002", json.RootElement.GetProperty("customerNumber").GetString());
                Assert.Equal(legalNationalId, json.RootElement.GetProperty("nationalId").GetString());
                Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("postalCode").ValueKind);
                legalId = json.RootElement.GetProperty("id").GetGuid();
            }

            using (var response = await PostWithTokenAsync(client, "/api/vendor/customers/",
                new { customerType = "Legal", legalName = "Duplicate Co", nationalId = legalNationalId }, token, ct))
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                Assert.Contains("customer_national_id_exists", body, StringComparison.Ordinal);
                Assert.DoesNotContain(legalNationalId, body, StringComparison.Ordinal);
            }

            using (var response = await PostWithTokenAsync(client, "/api/vendor/customers/",
                new { customerType = "Individual", legalName = "Wrong Identifier", nationalId = "10100000002" }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_customer", ct, field: "nationalId");

            // --- CustomerNumber is immutable; same value with profile updates is accepted.
            var customerPath = $"/api/vendor/customers/{individualId:D}";
            using (var response = await SendPutAsync(client, customerPath, new
            {
                customerNumber = "CUS-9999", legalName = "Minimal Individual", displayName = "Renamed", rowVersion = individualVersion
            }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "customer_number_immutable", ct);
            const string nationalCode = "0499370899";
            using (var response = await SendPutAsync(client, customerPath, new
            {
                customerNumber = "CUS-0001", legalName = "Minimal Individual", displayName = "Renamed",
                nationalCode = "۰۴۹۹۳۷۰۸۹۹", city = "Tehran", rowVersion = individualVersion
            }, token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal("CUS-0001", json.RootElement.GetProperty("customerNumber").GetString());
                Assert.Equal(nationalCode, json.RootElement.GetProperty("nationalCode").GetString());
                Assert.Equal("Individual", json.RootElement.GetProperty("customerType").GetString());
            }

            // --- Installation: server code, Production default, immutable code.
            Guid installationId;
            string installationVersion;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/installations/",
                new { customerId = individualId, name = "Main", deploymentType = "Dedicated" }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Matches("^INS-0001-[A-Z2-9]{8}$", json.RootElement.GetProperty("installationCode").GetString());
                Assert.Equal("Production", json.RootElement.GetProperty("environment").GetString());
                Assert.Equal("Dedicated", json.RootElement.GetProperty("deploymentType").GetString());
                installationId = json.RootElement.GetProperty("id").GetGuid();
                installationVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }
            using (var response = await SendPutAsync(client, $"/api/vendor/installations/{installationId:D}",
                new { installationCode = "INS-0500", name = "Main", environment = "Production", rowVersion = installationVersion }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "installation_code_immutable", ct);
            using (var response = await PostWithTokenAsync(client, "/api/vendor/installations/",
                new { customerId = individualId, name = "No Deployment" }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_installation", ct);

            Guid foreignInstallationId;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/installations/",
                new { customerId = legalId, name = "Foreign", deploymentType = "Cloud" }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Matches("^INS-0002-[A-Z2-9]{8}$", json.RootElement.GetProperty("installationCode").GetString());
                foreignInstallationId = json.RootElement.GetProperty("id").GetGuid();
            }

            // --- License: MaxCompanies required for new licenses; server number.
            object LicenseBody(int? maxCompanies) => new
            {
                customerId = individualId, installationId, productCode = "FARANOU-BASE",
                validFromUtc = DateTimeOffset.UtcNow.AddDays(-1), licenseKind = "perpetual",
                maxCompanies, subsystems = new[] { "finance", "sales" }, graceDays = 30
            };
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", LicenseBody(null), token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_license", ct);
            Guid licenseId;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", LicenseBody(2), token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal("LIC-0001", json.RootElement.GetProperty("licenseNumber").GetString());
                licenseId = json.RootElement.GetProperty("id").GetGuid();
            }

            // --- Setup lifecycle.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/customer-setups/",
                new { customerId = Guid.NewGuid() }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "customer_not_found", ct);

            Guid setupId;
            string setupVersion;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/customer-setups/",
                new { customerId = individualId }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal("InProgress", json.RootElement.GetProperty("status").GetString());
                Assert.Equal([1], Steps(json));
                Assert.Equal("InProgress", json.RootElement.GetProperty("softwareStatus").GetString());
                setupId = json.RootElement.GetProperty("id").GetGuid();
                setupVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }
            using (var response = await PostWithTokenAsync(client, "/api/vendor/customer-setups/",
                new { customerId = individualId }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal("setup_in_progress", json.RootElement.GetProperty("error").GetString());
                Assert.Equal(setupId, json.RootElement.GetProperty("setupId").GetGuid());
            }

            var setupPath = $"/api/vendor/customer-setups/{setupId:D}";
            object SetupBody(int step, Guid? installation, Guid? provisioning, string version) => new
            {
                currentStep = step, contractSkipped = true, contractId = (Guid?)null, licenseId = (Guid?)licenseId,
                installationId = installation, provisioningRequestId = provisioning, rowVersion = version
            };
            using (var response = await SendPutAsync(client, setupPath, SetupBody(4, foreignInstallationId, null, setupVersion), token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "setup_link_customer_mismatch", ct);
            using (var response = await SendPutAsync(client, setupPath, SetupBody(9, installationId, null, setupVersion), token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_setup_step", ct);

            var staleVersion = setupVersion;
            using (var response = await SendPutAsync(client, setupPath, SetupBody(5, installationId, null, setupVersion), token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal([1, 2, 3, 4], Steps(json));
                setupVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }
            using (var response = await SendPutAsync(client, setupPath, SetupBody(5, installationId, null, staleVersion), token, ct))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "stale_row_version", ct);
            // The license is still Draft: the client cannot move past "review and issue".
            using (var response = await SendPutAsync(client, setupPath, SetupBody(6, installationId, null, setupVersion), token, ct))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "setup_step_not_satisfied", ct);
            using (var response = await PostWithTokenAsync(client, setupPath + "/complete", new { rowVersion = setupVersion }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "setup_step_not_satisfied", ct);

            // Simulate persisted results of the existing Maker-Checker issuance and provisioning flows.
            // The wizard API itself never changes these rows.
            var provisioningId = Guid.NewGuid();
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var license = await db.Licenses.SingleAsync(item => item.Id == licenseId, ct);
                license.Status = "Issued";
                license.LastIssuedSequence = 1;
                var now = DateTimeOffset.UtcNow;
                db.ProvisioningRequests.Add(new VendorProvisioningRequest
                {
                    Id = provisioningId, CustomerId = individualId, InstallationId = installationId,
                    RequestId = Guid.NewGuid().ToString("D"), Nonce = Guid.NewGuid().ToString("N"),
                    PayloadJson = ProvisioningPayloadBoundTo(licenseId), PayloadSha256 = new string('0', 64), Status = "Confirmed",
                    CreatedAtUtc = now, UpdatedAtUtc = now, SignedAtUtc = now, DeliveredAtUtc = now,
                    ConfirmedAtUtc = now, AcknowledgedAtUtc = now, AcknowledgementSha256 = new string('a', 64),
                    AcknowledgementResult = "Rejected"
                });
                await db.SaveChangesAsync(ct);
            }

            using (var response = await SendPutAsync(client, setupPath, SetupBody(8, installationId, provisioningId, setupVersion), token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal([1, 2, 3, 4, 5, 6, 7], Steps(json));
                Assert.Equal("Failed", json.RootElement.GetProperty("softwareStatus").GetString());
                setupVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }
            // Confirmed + ConfirmedAtUtc + SHA but a Rejected result is not activation.
            using (var response = await PostWithTokenAsync(client, setupPath + "/complete", new { rowVersion = setupVersion }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "setup_step_not_satisfied", ct);

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var request = await db.ProvisioningRequests.SingleAsync(item => item.Id == provisioningId, ct);
                request.AcknowledgementResult = "Applied";
                await db.SaveChangesAsync(ct);
            }

            using (var response = await client.GetAsync(setupPath, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], Steps(json));
                Assert.Equal("Active", json.RootElement.GetProperty("softwareStatus").GetString());
            }
            using (var response = await PostWithTokenAsync(client, setupPath + "/complete", new { rowVersion = setupVersion }, token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal("Completed", json.RootElement.GetProperty("status").GetString());
                Assert.NotEqual(JsonValueKind.Null, json.RootElement.GetProperty("completedAtUtc").ValueKind);
                setupVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }
            using (var response = await SendPutAsync(client, setupPath, SetupBody(8, installationId, provisioningId, setupVersion), token, ct))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "setup_not_in_progress", ct);

            // A new setup is allowed after completion; cancelling it leaves linked records untouched.
            Guid secondSetupId;
            string secondVersion;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/customer-setups/",
                new { customerId = individualId }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                secondSetupId = json.RootElement.GetProperty("id").GetGuid();
                secondVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }
            var secondPath = $"/api/vendor/customer-setups/{secondSetupId:D}";
            using (var response = await SendPutAsync(client, secondPath, SetupBody(4, installationId, null, secondVersion), token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                secondVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }
            using (var response = await PostWithTokenAsync(client, secondPath + "/cancel", new { rowVersion = secondVersion }, token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal("Cancelled", json.RootElement.GetProperty("status").GetString());
            }

            // The paged customer list supplies a current setup summary in bulk: cancelled recent
            // work is visible, while operational row-version/link identifiers and PII are absent.
            using (var response = await client.GetAsync("/api/vendor/customers/?page=1&pageSize=25", ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                var listedCustomer = json.RootElement.GetProperty("items").EnumerateArray()
                    .Single(item => item.GetProperty("id").GetGuid() == individualId);
                var summary = listedCustomer.GetProperty("setupSummary");
                Assert.Equal("Cancelled", summary.GetProperty("status").GetString());
                Assert.Equal(4, summary.GetProperty("currentStep").GetInt32());
                Assert.Equal("Active", summary.GetProperty("softwareStatus").GetString());
                Assert.False(summary.TryGetProperty("rowVersion", out _));
                Assert.False(summary.TryGetProperty("licenseId", out _));
                Assert.False(summary.TryGetProperty("customerId", out _));

                var customerWithoutSetup = json.RootElement.GetProperty("items").EnumerateArray()
                    .Single(item => item.GetProperty("id").GetGuid() == legalId);
                var noSetupSummary = customerWithoutSetup.GetProperty("setupSummary");
                Assert.Equal(JsonValueKind.Null, noSetupSummary.GetProperty("status").ValueKind);
                Assert.Empty(noSetupSummary.GetProperty("verifiedSteps").EnumerateArray());
                Assert.Equal("Ready", noSetupSummary.GetProperty("softwareStatus").GetString());
            }

            using (var response = await client.GetAsync($"/api/vendor/customer-setups/?customerId={individualId:D}&status=Completed", ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal(1, json.RootElement.GetProperty("totalCount").GetInt32());
                Assert.Equal(setupId, json.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid());
            }

            using (var response = await client.GetAsync($"/api/vendor/customers/{individualId:D}/summary", ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                var root = json.RootElement;
                Assert.Equal("Active", root.GetProperty("softwareStatus").GetString());
                Assert.Equal("Incomplete", root.GetProperty("profileCompleteness").GetString());
                Assert.Contains("postalCode", root.GetProperty("missingProfileFields").EnumerateArray().Select(item => item.GetString()));
                Assert.Equal(0, root.GetProperty("contractCount").GetInt32());
                Assert.Equal(1, root.GetProperty("licenseCount").GetInt32());
                Assert.Equal(1, root.GetProperty("installationCount").GetInt32());
                Assert.Equal(1, root.GetProperty("provisioningRequestCount").GetInt32());
                Assert.Equal("None", root.GetProperty("supportStatus").GetString());
                Assert.Equal(JsonValueKind.Null, root.GetProperty("activeSetupId").ValueKind);
                Assert.Equal(["no_contract", "profile_incomplete"],
                    root.GetProperty("warnings").EnumerateArray().Select(item => item.GetString()!).ToArray());
            }

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                Assert.Equal("Issued", (await db.Licenses.AsNoTracking().SingleAsync(item => item.Id == licenseId, ct)).Status);
                Assert.Equal("Active", (await db.Installations.AsNoTracking().SingleAsync(item => item.Id == installationId, ct)).Status);
                Assert.Equal(1, await db.ProvisioningRequests.CountAsync(item => item.Id == provisioningId, ct));
                Assert.Equal(2, await db.AuditEvents.CountAsync(item => item.ActionCode == VendorCustomerSetupEndpoints.AuditCreated, ct));
                Assert.Equal(1, await db.AuditEvents.CountAsync(item => item.ActionCode == VendorCustomerSetupEndpoints.AuditCompleted, ct));
                Assert.Equal(1, await db.AuditEvents.CountAsync(item => item.ActionCode == VendorCustomerSetupEndpoints.AuditCancelled, ct));
                Assert.Equal(3, await db.AuditEvents.CountAsync(item => item.ActionCode == VendorCustomerSetupEndpoints.AuditUpdated, ct));
                // Identifier values never reach the audit chain.
                Assert.Equal(0, await db.AuditEvents.CountAsync(item =>
                    (item.MetadataJson != null && (item.MetadataJson.Contains(legalNationalId) || item.MetadataJson.Contains(nationalCode))) ||
                    (item.SubjectId != null && (item.SubjectId.Contains(legalNationalId) || item.SubjectId.Contains(nationalCode))), ct));
            }
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
        }
    }

    [Fact]
    public async Task CustomerSetupRejectsForeignLinksMissingAntiforgeryAndMissingPermissions()
    {
        var ct = TestContext.Current.CancellationToken;
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        var databaseName = "FaranouVendorSetupSec_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, ct);
        try
        {
            await using var factory = CreateSetupFactory(testConnection, configureServices: null);
            await MigrateSetupDatabaseAsync(factory, ct);
            var adminName = await SeedSetupUserAsync(factory, "setup-admin-", SetupAdminPermissions);
            var readerName = await SeedSetupUserAsync(factory, "setup-reader-", [VendorPermissionCatalog.CustomersRead]);
            var noneName = await SeedSetupUserAsync(factory, "setup-none-", [VendorPermissionCatalog.LicensesRead]);

            var now = DateTimeOffset.UtcNow;
            var a = SeedCustomer("SEC-A");
            var b = SeedCustomer("SEC-B");
            var a1 = SeedInstallation(a.Id, "SEC-A1");
            var a2 = SeedInstallation(a.Id, "SEC-A2");
            var b1 = SeedInstallation(b.Id, "SEC-B1");
            var contractB = new VendorContract
            {
                Id = Guid.NewGuid(), CustomerId = b.Id, ContractNumber = "SEC-CB", Status = "Draft",
                StartsAtUtc = now.AddDays(-1), CurrencyCode = "EUR", CreatedAtUtc = now
            };
            var licenseA1 = SeedLicense(a.Id, a1.Id, "SEC-LA1", "perpetual", null);
            var licenseA2 = SeedLicense(a.Id, a2.Id, "SEC-LA2", "perpetual", null);
            var licenseB = SeedLicense(b.Id, b1.Id, "SEC-LB", "perpetual", null);
            var licenseBTerm = SeedLicense(b.Id, b1.Id, "SEC-LBT", "term", now.AddDays(200));
            var provisioningA1 = SeedAppliedProvisioning(a.Id, a1.Id, licenseA1.Id);
            var provisioningA2 = SeedAppliedProvisioning(a.Id, a2.Id, licenseA2.Id);
            var provisioningB = SeedAppliedProvisioning(b.Id, b1.Id, licenseB.Id);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                db.Customers.AddRange(a, b);
                db.Installations.AddRange(a1, a2, b1);
                db.Contracts.Add(contractB);
                db.Licenses.AddRange(licenseA1, licenseA2, licenseB, licenseBTerm);
                db.ProvisioningRequests.AddRange(provisioningA1, provisioningA2, provisioningB);
                await db.SaveChangesAsync(ct);
                // B4: support only comes from perpetual licenses. The perpetual payload's support has
                // expired; the term license's (future) support must be ignored.
                db.SignedLicenseEnvelopes.AddRange(
                    SignedEnvelope(licenseB, b1.Id, now.AddDays(-5)),
                    SignedEnvelope(licenseBTerm, b1.Id, now.AddDays(100)));
                await db.SaveChangesAsync(ct);
            }

            using var admin = CreateSetupClient(factory);
            var token = await SignInForSetupAsync(factory, admin, adminName, ct);

            Guid setupId;
            string version;
            using (var response = await PostWithTokenAsync(admin, "/api/vendor/customer-setups/", new { customerId = a.Id }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                setupId = json.RootElement.GetProperty("id").GetGuid();
                version = json.RootElement.GetProperty("rowVersion").GetString()!;
            }
            var setupPath = $"/api/vendor/customer-setups/{setupId:D}";
            object Body(int step, Guid? contract, Guid? license, Guid? installation, Guid? provisioning) => new
            {
                currentStep = step, contractSkipped = false, contractId = contract, licenseId = license,
                installationId = installation, provisioningRequestId = provisioning, rowVersion = version
            };

            // B7: foreign contract, license, installation and provisioning request are rejected.
            foreach (var body in new[]
            {
                Body(1, contractB.Id, null, null, null),
                Body(1, null, licenseB.Id, null, null),
                Body(1, null, null, b1.Id, null),
                Body(1, null, null, a1.Id, provisioningB.Id),
                Body(1, null, null, a1.Id, Guid.NewGuid())
            })
            {
                using var response = await SendPutAsync(admin, setupPath, body, token, ct);
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "setup_link_customer_mismatch", ct);
            }
            // B2: same customer, different (or no) installation.
            using (var response = await SendPutAsync(admin, setupPath, Body(1, null, null, a1.Id, provisioningA2.Id), token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "setup_provisioning_installation_mismatch", ct);
            using (var response = await SendPutAsync(admin, setupPath, Body(1, null, null, null, provisioningA1.Id), token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "setup_provisioning_installation_mismatch", ct);

            // B1: an issued license bound to another installation does not prove step 5.
            using (var response = await SendPutAsync(admin, setupPath, Body(5, null, licenseA2.Id, a1.Id, null), token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal([1, 3, 4], Steps(json));
                version = json.RootElement.GetProperty("rowVersion").GetString()!;
            }
            using (var response = await SendPutAsync(admin, setupPath, Body(6, null, licenseA2.Id, a1.Id, null), token, ct))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "setup_step_not_satisfied", ct);
            using (var response = await SendPutAsync(admin, setupPath, Body(8, null, licenseA1.Id, a1.Id, provisioningA1.Id), token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal([1, 3, 4, 5, 6, 7, 8], Steps(json));
                version = json.RootElement.GetProperty("rowVersion").GetString()!;
            }

            // B3: a later-revoked license blocks completion even though the acknowledgement still exists.
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                (await db.Licenses.SingleAsync(item => item.Id == licenseA1.Id, ct)).Status = "Revoked";
                await db.SaveChangesAsync(ct);
            }
            using (var response = await PostWithTokenAsync(admin, setupPath + "/complete", new { rowVersion = version }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "setup_step_not_satisfied", ct);
            using (var response = await admin.GetAsync(setupPath, ct))
            {
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal([1, 3, 4, 6, 7, 8], Steps(json));
            }

            // B7: anti-forgery is required on every mutation.
            foreach (var (method, path, body) in new (HttpMethod, string, object)[]
            {
                (HttpMethod.Post, "/api/vendor/customer-setups/", new { customerId = b.Id }),
                (HttpMethod.Put, setupPath, Body(1, null, null, null, null)),
                (HttpMethod.Post, setupPath + "/complete", new { rowVersion = version }),
                (HttpMethod.Post, setupPath + "/cancel", new { rowVersion = version })
            })
            {
                using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
                using var response = await admin.SendAsync(request, ct);
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_antiforgery_token", ct);
            }

            // B7: CustomersRead without CustomersManage can read but not mutate.
            using (var reader = CreateSetupClient(factory, "198.51.100.11"))
            {
                var readerToken = await SignInForSetupAsync(factory, reader, readerName, ct);
                foreach (var (method, path, body) in new (HttpMethod, string, object)[]
                {
                    (HttpMethod.Post, "/api/vendor/customer-setups/", new { customerId = b.Id }),
                    (HttpMethod.Put, setupPath, Body(1, null, null, null, null)),
                    (HttpMethod.Post, setupPath + "/complete", new { rowVersion = version }),
                    (HttpMethod.Post, setupPath + "/cancel", new { rowVersion = version })
                })
                {
                    using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
                    request.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", readerToken);
                    using var response = await reader.SendAsync(request, ct);
                    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                }
                using (var response = await reader.GetAsync(setupPath, ct))
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using (var response = await reader.GetAsync($"/api/vendor/customers/{a.Id:D}/summary", ct))
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }

            // B7: without CustomersRead, reads are forbidden too.
            using (var none = CreateSetupClient(factory, "198.51.100.12"))
            {
                await SignInForSetupAsync(factory, none, noneName, ct);
                foreach (var path in new[]
                {
                    setupPath, "/api/vendor/customer-setups/", $"/api/vendor/customers/{a.Id:D}/summary"
                })
                {
                    using var response = await none.GetAsync(path, ct);
                    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                }
            }

            using (var response = await admin.GetAsync($"/api/vendor/customers/{b.Id:D}/summary", ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal("Expired", json.RootElement.GetProperty("supportStatus").GetString());
                Assert.Contains("support_expired",
                    json.RootElement.GetProperty("warnings").EnumerateArray().Select(item => item.GetString()));
            }

            // Nothing linked was changed by the wizard.
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                Assert.Equal("Issued", (await db.Licenses.AsNoTracking().SingleAsync(item => item.Id == licenseB.Id, ct)).Status);
                Assert.Equal("Confirmed", (await db.ProvisioningRequests.AsNoTracking().SingleAsync(item => item.Id == provisioningB.Id, ct)).Status);
            }
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
        }
    }

    [Fact]
    public async Task ServerNumbersSurviveConcurrentCreatesAndDuplicateIdentifierRacesKeepValuesOutOfLogs()
    {
        var ct = TestContext.Current.CancellationToken;
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        var databaseName = "FaranouVendorSetupRace_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, ct);
        var logs = new InformationAndAboveCapturingLoggerProvider();
        try
        {
            // Staging: the real Program.cs wiring stops EF Core from emitting SaveChangesFailed/CommandError
            // (the persistence layer no longer downgrades them). The Trace-level proof with a conflicting
            // provider-specific rule is in DuplicateIdentifierRacesKeepValuesOutOfEveryLogLevelInStagingEvenWithProviderSpecificRule.
            await using var factory = CreateSetupFactory(testConnection, services =>
            {
                services.AddLogging(logging => logging.AddProvider(logs));
                services.AddSingleton<SetupQueryGate>();
                services.ConfigureDbContext<VendorDbContext>((provider, options) =>
                    options.AddInterceptors(provider.GetRequiredService<SetupQueryGate>()));
            }, environment: "Staging");
            await MigrateSetupDatabaseAsync(factory, ct);
            var adminName = await SeedSetupUserAsync(factory, "setup-admin-", SetupAdminPermissions);
            using var client = CreateSetupClient(factory);
            var token = await SignInForSetupAsync(factory, client, adminName, ct);
            var gate = factory.Services.GetRequiredService<SetupQueryGate>();

            // B5a: explicit values in the server pattern beyond the 9-digit cap are rejected.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/customers/",
                new { customerType = "Legal", legalName = "Poison", customerNumber = "CUS-1000000000" }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_customer", ct, field: "customerNumber");

            // B5b: two concurrent creates both read the same MAX before either inserts; the unique index
            // rejects one INSERT and the server-generated retry must yield a distinct number.
            gate.Enable(text => text.Contains("FROM [VendorCustomers]", StringComparison.Ordinal) &&
                text.Contains(" LIKE ", StringComparison.Ordinal));
            var first = PostWithTokenAsync(client, "/api/vendor/customers/",
                new { customerType = "Legal", legalName = "Race One" }, token, ct);
            var second = PostWithTokenAsync(client, "/api/vendor/customers/",
                new { customerType = "Legal", legalName = "Race Two" }, token, ct);
            using var firstResponse = await first;
            using var secondResponse = await second;
            gate.Disable();
            Assert.Equal(HttpStatusCode.Created, firstResponse.StatusCode);
            Assert.Equal(HttpStatusCode.Created, secondResponse.StatusCode);
            string NumberOf(string body) => JsonDocument.Parse(body).RootElement.GetProperty("customerNumber").GetString()!;
            var numbers = new[]
            {
                NumberOf(await firstResponse.Content.ReadAsStringAsync(ct)),
                NumberOf(await secondResponse.Content.ReadAsStringAsync(ct))
            };
            Assert.Equal(2, numbers.Distinct(StringComparer.Ordinal).Count());
            Assert.Contains("CUS-0001", numbers);
            Assert.All(numbers, number => Assert.True(VendorBusinessNumbering.TryParseSequence("CUS", number, out _)));
            // Both initial MAX queries plus at least one retry query ran: the retry path was exercised.
            Assert.True(gate.Arrivals >= 3, $"Expected a retry numbering query; observed {gate.Arrivals}.");

            Guid customerId;
            await using (var scope = factory.Services.CreateAsyncScope())
                customerId = await scope.ServiceProvider.GetRequiredService<VendorDbContext>().Customers
                    .Where(item => item.CustomerNumber == "CUS-0001").Select(item => item.Id).SingleAsync(ct);
            using (var response = await PostWithTokenAsync(client, "/api/vendor/installations/",
                new { customerId, name = "Poison", deploymentType = "Cloud", installationCode = "INS-0000000001" }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_installation", ct, field: "installationCode");
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, licenseNumber = "lic-12345678901", productCode = "FARANOU-BASE",
                validFromUtc = DateTimeOffset.UtcNow.AddDays(-1), licenseKind = "perpetual", maxCompanies = 1,
                subsystems = new[] { "finance" }, graceDays = 30
            }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_license", ct, field: "licenseNumber");

            // R1: explicit values in the server pattern are capped at 6 digits, so even the generation
            // ceiling (9 digits) cannot be reached explicitly; a 6-digit value is accepted and auto-numbering
            // simply continues after it.
            foreach (var reserved in new[] { "CUS-999999999", "CUS-1000000", "cus-0000001" })
            {
                using var response = await PostWithTokenAsync(client, "/api/vendor/customers/",
                    new { customerType = "Legal", legalName = "Reserved", customerNumber = reserved }, token, ct);
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_customer", ct, field: "customerNumber");
            }
            using (var response = await PostWithTokenAsync(client, "/api/vendor/customers/",
                new { customerType = "Legal", legalName = "Six Digits", customerNumber = "CUS-123456" }, token, ct))
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using (var response = await PostWithTokenAsync(client, "/api/vendor/customers/",
                new { customerType = "Legal", legalName = "After Six Digits" }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                Assert.Equal("CUS-123457", NumberOf(await response.Content.ReadAsStringAsync(ct)));
            }

            // R1: the Draft license update path applies the same reservation.
            object LicenseUpdate(string number, string version) => new
            {
                licenseNumber = number, productCode = "FARANOU-BASE", validFromUtc = DateTimeOffset.UtcNow.AddDays(-1),
                licenseKind = "perpetual", maxCompanies = 1, subsystems = new[] { "finance" }, graceDays = 30,
                rowVersion = version
            };
            Guid draftLicenseId;
            string draftVersion;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/", new
            {
                customerId, licenseNumber = "LIC-0100", productCode = "FARANOU-BASE",
                validFromUtc = DateTimeOffset.UtcNow.AddDays(-1), licenseKind = "perpetual", maxCompanies = 1,
                subsystems = new[] { "finance" }, graceDays = 30
            }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                draftLicenseId = json.RootElement.GetProperty("id").GetGuid();
                draftVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }
            foreach (var reserved in new[] { "LIC-1234567", "LIC-999999999" })
            {
                using var response = await SendPutAsync(client, $"/api/vendor/licenses/{draftLicenseId:D}",
                    LicenseUpdate(reserved, draftVersion), token, ct);
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_license", ct, field: "licenseNumber");
            }
            using (var response = await SendPutAsync(client, $"/api/vendor/licenses/{draftLicenseId:D}",
                LicenseUpdate("LIC-654321", draftVersion), token, ct))
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            // B6: both requests pass the duplicate pre-check, so the unique index decides; the 409 body
            // and every captured log entry (including exception text) must not contain the national code.
            const string duplicateCode = "0084575948";
            gate.Enable(text => text.Contains("[VendorCustomers]", StringComparison.Ordinal) &&
                text.Contains("[NationalCode]", StringComparison.Ordinal) &&
                text.Contains("EXISTS", StringComparison.Ordinal) &&
                !text.Contains("INSERT", StringComparison.Ordinal));
            var piiFirst = PostWithTokenAsync(client, "/api/vendor/customers/", new
            {
                customerType = "Individual", legalName = "Pii One", customerNumber = "PII-ONE", nationalCode = duplicateCode
            }, token, ct);
            var piiSecond = PostWithTokenAsync(client, "/api/vendor/customers/", new
            {
                customerType = "Individual", legalName = "Pii Two", customerNumber = "PII-TWO", nationalCode = "۰۰۸۴۵۷۵۹۴۸"
            }, token, ct);
            using var piiFirstResponse = await piiFirst;
            using var piiSecondResponse = await piiSecond;
            gate.Disable();
            Assert.Equal(2, gate.Arrivals);
            var statuses = new[] { piiFirstResponse.StatusCode, piiSecondResponse.StatusCode };
            Assert.Single(statuses, status => status == HttpStatusCode.Created);
            Assert.Single(statuses, status => status == HttpStatusCode.Conflict);
            var conflict = piiFirstResponse.StatusCode == HttpStatusCode.Conflict ? piiFirstResponse : piiSecondResponse;
            var conflictBody = await conflict.Content.ReadAsStringAsync(ct);
            Assert.Contains("customer_national_code_exists", conflictBody, StringComparison.Ordinal);
            Assert.DoesNotContain(duplicateCode, conflictBody, StringComparison.Ordinal);

            var entries = logs.Entries;
            Assert.Contains(entries, entry => entry.Contains("VendorUniqueConstraintConflict", StringComparison.Ordinal) &&
                entry.Contains("IX_VendorCustomers_NationalCode", StringComparison.Ordinal));
            Assert.DoesNotContain(entries, entry => entry.Contains(duplicateCode, StringComparison.Ordinal));
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
        }
    }

    [Theory]
    [InlineData(false, "0084575948", "۰۰۸۴۵۷۵۹۴۸", "IX_VendorCustomers_NationalCode")]
    [InlineData(true, "10101234567", "۱۰۱۰۱۲۳۴۵۶۷", "IX_VendorCustomers_NationalId")]
    public async Task DuplicateIdentifierRacesKeepValuesOutOfEveryLogLevelInStagingEvenWithProviderSpecificRule(
        bool legal, string identifier, string persianIdentifier, string indexName)
    {
        var ct = TestContext.Current.CancellationToken;
        var (conflictBody, entries) = await RunDuplicateIdentifierRaceAsync(
            environment: "Staging", legal, identifier, persianIdentifier, ct);

        Assert.DoesNotContain(identifier, conflictBody, StringComparison.Ordinal);
        // Trace level and a conflicting provider-specific rule (Microsoft.EntityFrameworkCore=Trace for the capturing
        // provider) were enabled for the whole host: the value must not appear in ANY entry, in either numeral form.
        Assert.DoesNotContain(entries, entry => entry.Contains(identifier, StringComparison.Ordinal));
        Assert.DoesNotContain(entries, entry => entry.Contains(persianIdentifier, StringComparison.Ordinal));
        // The two sensitive EF events are never emitted; the Error-level entries of both categories are gone and the
        // handled conflict is still observable.
        Assert.DoesNotContain(entries, entry =>
            entry.Contains(".SaveChangesFailed|", StringComparison.Ordinal) ||
            entry.Contains(".CommandError|", StringComparison.Ordinal));
        // Other EF Core entries are still written (the rule above is honoured for everything but the two events).
        Assert.Contains(entries, entry => entry.StartsWith("Microsoft.EntityFrameworkCore.Database.Command|", StringComparison.Ordinal));
        Assert.Contains(entries, entry => entry.Contains("VendorUniqueConstraintConflict", StringComparison.Ordinal) &&
            entry.Contains(indexName, StringComparison.Ordinal));
    }

    /// <summary>
    /// Control for the test above: in Development the same race DOES leak the value through EF Core's own
    /// categories. This proves the capture harness sees those entries, so the Staging test cannot pass vacuously.
    /// Development and Test intentionally keep normal EF Core logging.
    /// </summary>
    [Fact]
    public async Task DuplicateIdentifierRaceLeaksThroughEfCategoriesInDevelopment()
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, entries) = await RunDuplicateIdentifierRaceAsync(
            environment: "Development", legal: false, "0084575948", "۰۰۸۴۵۷۵۹۴۸", ct);

        Assert.Contains(entries, entry =>
            entry.StartsWith("Microsoft.EntityFrameworkCore.", StringComparison.Ordinal) &&
            entry.Contains("0084575948", StringComparison.Ordinal));
        Assert.Contains(entries, entry => entry.Contains(".SaveChangesFailed|", StringComparison.Ordinal));
    }

    /// <summary>
    /// Runs two concurrent creates that both pass the duplicate pre-check so the unique index decides, with the
    /// host's minimum log level forced to Trace. Returns the 409 body and every captured entry (message and
    /// exception text, any level, any category).
    /// </summary>
    private static async Task<(string ConflictBody, string[] Entries)> RunDuplicateIdentifierRaceAsync(
        string environment, bool legal, string identifier, string persianIdentifier, CancellationToken ct)
    {
        if (SetupSqlServerConnection() is not { } baseConnection) return ("", []);
        var databaseName = "FaranouVendorLogPrivacy_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, ct);
        var logs = new InformationAndAboveCapturingLoggerProvider();
        try
        {
            await using var factory = CreateSetupFactory(testConnection, services =>
            {
                services.AddLogging(logging =>
                {
                    logging.SetMinimumLevel(LogLevel.Trace);
                    logging.AddProvider(logs);
                    // Deliberately hostile configuration: a provider-specific rule takes precedence over any
                    // category rule without a provider, so a logging filter could not have kept the value out.
                    logging.AddFilter<InformationAndAboveCapturingLoggerProvider>("Microsoft.EntityFrameworkCore", LogLevel.Trace);
                });
                services.AddSingleton<SetupQueryGate>();
                services.ConfigureDbContext<VendorDbContext>((provider, options) =>
                    options.AddInterceptors(provider.GetRequiredService<SetupQueryGate>()));
            }, environment);
            await MigrateSetupDatabaseAsync(factory, ct);
            var adminName = await SeedSetupUserAsync(factory, "setup-admin-", SetupAdminPermissions);
            using var client = CreateSetupClient(factory);
            var token = await SignInForSetupAsync(factory, client, adminName, ct);
            var gate = factory.Services.GetRequiredService<SetupQueryGate>();

            var column = legal ? "[NationalId]" : "[NationalCode]";
            gate.Enable(text => text.Contains("[VendorCustomers]", StringComparison.Ordinal) &&
                text.Contains(column, StringComparison.Ordinal) &&
                text.Contains("EXISTS", StringComparison.Ordinal) &&
                !text.Contains("INSERT", StringComparison.Ordinal));
            object Body(string number, string name, string value) => legal
                ? new { customerType = "Legal", legalName = name, customerNumber = number, nationalId = value }
                : new { customerType = "Individual", legalName = name, customerNumber = number, nationalCode = value };
            var first = PostWithTokenAsync(client, "/api/vendor/customers/", Body("PII-ONE", "Pii One", identifier), token, ct);
            var second = PostWithTokenAsync(client, "/api/vendor/customers/", Body("PII-TWO", "Pii Two", persianIdentifier), token, ct);
            using var firstResponse = await first;
            using var secondResponse = await second;
            gate.Disable();
            Assert.Equal(2, gate.Arrivals);
            var statuses = new[] { firstResponse.StatusCode, secondResponse.StatusCode };
            Assert.Single(statuses, status => status == HttpStatusCode.Created);
            Assert.Single(statuses, status => status == HttpStatusCode.Conflict);
            var conflict = firstResponse.StatusCode == HttpStatusCode.Conflict ? firstResponse : secondResponse;
            return (await conflict.Content.ReadAsStringAsync(ct), logs.Entries);
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
        }
    }

    private static string? SetupSqlServerConnection()
    {
        var baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
        if (!string.IsNullOrWhiteSpace(baseConnection)) return baseConnection;
        if (string.Equals(Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER"), "1", StringComparison.Ordinal))
            Assert.Fail("CI requires FARANO_VENDOR_TEST_SQLSERVER for Vendor customer setup integration tests.");
        Assert.Skip("A disposable SQL Server connection is required for Vendor customer setup integration tests.");
        return null;
    }

    private static WebApplicationFactory<Program> CreateSetupFactory(
        string testConnection, Action<IServiceCollection>? configureServices, string? environment = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
        {
            if (environment is not null) webHost.UseEnvironment(environment);
            webHost.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:VendorDb"] = testConnection
                }));
            webHost.ConfigureTestServices(services =>
            {
                services.AddSingleton<IStartupFilter, SetupClientIpStartupFilter>();
                configureServices?.Invoke(services);
            });
        });

    private static VendorCustomer SeedCustomer(string number)
    {
        var now = DateTimeOffset.UtcNow;
        return new VendorCustomer
        {
            Id = Guid.NewGuid(), CustomerNumber = number, LegalName = number, DisplayName = number,
            CustomerType = "Legal", Status = "Active", CreatedAtUtc = now, UpdatedAtUtc = now
        };
    }

    private static VendorInstallation SeedInstallation(Guid customerId, string code) => new()
    {
        Id = Guid.NewGuid(), CustomerId = customerId, InstallationCode = code, Name = code,
        Environment = "Production", Status = "Active", DeploymentType = "Dedicated", CreatedAtUtc = DateTimeOffset.UtcNow
    };

    private static VendorLicense SeedLicense(Guid customerId, Guid installationId, string number, string kind, DateTimeOffset? validUntil) => new()
    {
        Id = Guid.NewGuid(), CustomerId = customerId, InstallationId = installationId, LicenseNumber = number,
        ProductCode = "FARANOU-BASE", Status = "Issued", LicenseKind = kind, MaxCompanies = 1, LastIssuedSequence = 1,
        ValidFromUtc = DateTimeOffset.UtcNow.AddDays(-10), ValidUntilUtc = validUntil, CreatedAtUtc = DateTimeOffset.UtcNow
    };

    /// <summary>
    /// The part of a signed provisioning payload the setup reads: the license it is bound to (schema v4+).
    /// Evidence only counts for the license named here (finding 2); "{}" no longer proves anything.
    /// </summary>
    private static string ProvisioningPayloadBoundTo(Guid licenseId) =>
        JsonSerializer.Serialize(new { schemaVersion = 4, licenseId = licenseId.ToString("D"), sequence = 1 });

    private static VendorProvisioningRequest SeedAppliedProvisioning(Guid customerId, Guid installationId, Guid licenseId)
    {
        var now = DateTimeOffset.UtcNow;
        return new VendorProvisioningRequest
        {
            Id = Guid.NewGuid(), CustomerId = customerId, InstallationId = installationId,
            RequestId = Guid.NewGuid().ToString("D"), Nonce = Guid.NewGuid().ToString("N"),
            PayloadJson = ProvisioningPayloadBoundTo(licenseId), PayloadSha256 = new string('0', 64), Status = "Confirmed",
            CreatedAtUtc = now, UpdatedAtUtc = now, SignedAtUtc = now, DeliveredAtUtc = now,
            ConfirmedAtUtc = now, AcknowledgedAtUtc = now, AcknowledgementSha256 = new string('a', 64),
            AcknowledgementResult = "Applied"
        };
    }

    /// <summary>Stored envelope with a real v2 payload and matching digest (signature is not used by the summary).</summary>
    private static VendorSignedLicenseEnvelope SignedEnvelope(VendorLicense license, Guid installationId, DateTimeOffset supportUntil)
    {
        var payload = new LicensePayload(LicensePayload.CurrentFormatVersion, license.Id.ToString("D"),
            installationId.ToString("D"), license.ProductCode, license.LicenseKind, DateTimeOffset.UtcNow.AddDays(-1),
            null, license.ValidUntilUtc, 30, 1, new LicenseLimits(1, ["finance"]))
        {
            SupportUntilUtc = supportUntil,
            CompanyEntitlements = []
        };
        var payloadJson = CanonicalJson.SerializePayload(payload);
        return new VendorSignedLicenseEnvelope
        {
            Id = Guid.NewGuid(), LicenseId = license.Id, Sequence = 1, KeyId = "test-license-key",
            Algorithm = LicenseAlgorithms.EcdsaP256Sha256,
            EnvelopeJson = JsonSerializer.Serialize(new LicenseEnvelope(LicenseAlgorithms.CurrentFormatVersion,
                "test-license-key", LicenseAlgorithms.EcdsaP256Sha256, payloadJson, Convert.ToBase64String(new byte[64]))),
            PayloadSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payloadJson))).ToLowerInvariant(),
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
    }

    /// <summary>Holds the first two matching commands until both have executed; later matches pass through.</summary>
    private sealed class SetupQueryGate : DbCommandInterceptor
    {
        private Func<string, bool>? _match;
        private int _arrivals;
        private TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Arrivals => Volatile.Read(ref _arrivals);

        public void Enable(Func<string, bool> match)
        {
            Interlocked.Exchange(ref _arrivals, 0);
            _released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _match, match);
        }

        public void Disable() => Volatile.Write(ref _match, null);

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            await WaitAsync(command, cancellationToken);
            return result;
        }

        public override async ValueTask<object?> ScalarExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default)
        {
            await WaitAsync(command, cancellationToken);
            return result;
        }

        private async Task WaitAsync(DbCommand command, CancellationToken cancellationToken)
        {
            var match = Volatile.Read(ref _match);
            if (match is null || !match(command.CommandText)) return;
            var arrival = Interlocked.Increment(ref _arrivals);
            if (arrival > 2) return;
            if (arrival == 2) _released.TrySetResult();
            await _released.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
        }
    }

    /// <summary>
    /// Captures every entry the host lets through, with its formatted message AND exception text. The host's
    /// default minimum level is Information; tests that must see Debug/Trace entries raise the minimum level
    /// explicitly (see <see cref="RunDuplicateIdentifierRaceAsync"/>).
    /// </summary>
    private sealed class InformationAndAboveCapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _entries = new();

        public string[] Entries => _entries.ToArray();

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _entries);

        public void Dispose()
        {
        }

        private sealed class Logger(string category, ConcurrentQueue<string> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) =>
                entries.Enqueue($"{category}|{logLevel}|{eventId.Name}|{formatter(state, exception)}|{exception}");
        }
    }

    private static int[] Steps(JsonDocument json) =>
        json.RootElement.GetProperty("verifiedSteps").EnumerateArray().Select(item => item.GetInt32()).ToArray();

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));

    private static async Task AssertErrorAsync(
        HttpResponseMessage response, HttpStatusCode status, string error, CancellationToken ct, string? field = null)
    {
        var body = await response.Content.ReadAsStringAsync(ct);
        Assert.True(status == response.StatusCode, $"Expected {status} {error}, got {response.StatusCode}: {body}");
        using var json = JsonDocument.Parse(body);
        Assert.Equal(error, json.RootElement.GetProperty("error").GetString());
        if (field is not null) Assert.Equal(field, json.RootElement.GetProperty("field").GetString());
    }

    private static readonly string[] SetupAdminPermissions =
    [
        VendorPermissionCatalog.CustomersRead, VendorPermissionCatalog.CustomersManage,
        VendorPermissionCatalog.InstallationsRead, VendorPermissionCatalog.InstallationsManage,
        VendorPermissionCatalog.ContractsRead, VendorPermissionCatalog.ContractsManage,
        VendorPermissionCatalog.LicensesRead, VendorPermissionCatalog.LicensesManage
    ];

    /// <summary>
    /// Each client gets its own test client IP (see <see cref="SetupClientIpStartupFilter"/>) so several
    /// users can sign in within one host without tripping the per-IP auth attempt limiter.
    /// </summary>
    private static HttpClient CreateSetupClient(WebApplicationFactory<Program> factory, string clientIp = "198.51.100.10")
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), HandleCookies = true
        });
        client.DefaultRequestHeaders.Add("X-Test-Client-Ip", clientIp);
        return client;
    }

    private sealed class SetupClientIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                app.Use((context, continuation) =>
                {
                    if (context.Request.Headers.TryGetValue("X-Test-Client-Ip", out var header) &&
                        IPAddress.TryParse(header.ToString(), out var parsed))
                        context.Connection.RemoteIpAddress = parsed;
                    return continuation();
                });
                next(app);
            };
    }

    private static async Task MigrateSetupDatabaseAsync(WebApplicationFactory<Program> factory, CancellationToken ct)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<VendorDbContext>().Database.MigrateAsync(ct);
    }

    /// <summary>Creates an MFA-enabled user whose only role grants exactly <paramref name="permissions"/>.</summary>
    private static async Task<string> SeedSetupUserAsync(
        WebApplicationFactory<Program> factory, string prefix, IReadOnlyList<string> permissions)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        var role = new IdentityRole<Guid>(prefix + Guid.NewGuid().ToString("N")[..8]) { Id = Guid.NewGuid() };
        Assert.True((await roles.CreateAsync(role)).Succeeded);
        foreach (var permission in permissions)
            Assert.True((await roles.AddClaimAsync(role, new Claim(VendorPermissionCatalog.ClaimType, permission))).Succeeded);
        var user = new VendorAdminUser
        {
            UserName = prefix + Guid.NewGuid().ToString("N"),
            Email = Guid.NewGuid().ToString("N") + "@example.invalid",
            EmailConfirmed = true, IsEnabled = true, MustChangePassword = false,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
        Assert.True((await users.CreateAsync(user, SetupPassword)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, role.Name!)).Succeeded);
        Assert.True((await users.ResetAuthenticatorKeyAsync(user)).Succeeded);
        Assert.True((await users.SetTwoFactorEnabledAsync(user, true)).Succeeded);
        return user.UserName;
    }

    private static async Task<string> SignInForSetupAsync(
        WebApplicationFactory<Program> factory, HttpClient client, string userName, CancellationToken ct)
    {
        var (anonymousToken, _) = await GetAntiforgeryTokenAsync(client, ct);
        using (var response = await PostWithTokenAsync(client, "/api/auth/password",
            new { userName, password = SetupPassword }, anonymousToken, ct))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string authenticatorKey;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
            authenticatorKey = (await users.GetAuthenticatorKeyAsync((await users.FindByNameAsync(userName))!))!;
        }
        using (var response = await PostWithTokenAsync(client, "/api/auth/totp/verify",
            new { code = GenerateTotpCode(authenticatorKey) }, anonymousToken, ct))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // Antiforgery tokens are bound to the identity; refresh after sign-in.
        var (token, _) = await GetAntiforgeryTokenAsync(client, ct);
        return token;
    }
}
