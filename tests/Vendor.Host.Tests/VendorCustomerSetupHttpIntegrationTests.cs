using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                await db.Database.MigrateAsync(ct);
                var users = scope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
                var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
                var role = new IdentityRole<Guid>("customer-setup-test") { Id = Guid.NewGuid() };
                Assert.True((await roles.CreateAsync(role)).Succeeded);
                foreach (var permission in new[]
                {
                    VendorPermissionCatalog.CustomersRead, VendorPermissionCatalog.CustomersManage,
                    VendorPermissionCatalog.InstallationsRead, VendorPermissionCatalog.InstallationsManage,
                    VendorPermissionCatalog.ContractsRead, VendorPermissionCatalog.ContractsManage,
                    VendorPermissionCatalog.LicensesRead, VendorPermissionCatalog.LicensesManage
                })
                    Assert.True((await roles.AddClaimAsync(role, new Claim(VendorPermissionCatalog.ClaimType, permission))).Succeeded);
                var user = new VendorAdminUser
                {
                    UserName = "mutation-" + Guid.NewGuid().ToString("N"),
                    Email = Guid.NewGuid().ToString("N") + "@example.invalid",
                    EmailConfirmed = true, IsEnabled = true, MustChangePassword = false,
                    CreatedAtUtc = DateTimeOffset.UtcNow
                };
                Assert.True((await users.CreateAsync(user, SetupPassword)).Succeeded);
                Assert.True((await users.AddToRoleAsync(user, role.Name!)).Succeeded);
                Assert.True((await users.ResetAuthenticatorKeyAsync(user)).Succeeded);
                Assert.True((await users.SetTwoFactorEnabledAsync(user, true)).Succeeded);
            }

            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"), HandleCookies = true
            });
            var token = await SignInForSetupAsync(factory, client, ct);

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
                Assert.Equal("INS-0001", json.RootElement.GetProperty("installationCode").GetString());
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
                Assert.Equal("INS-0002", json.RootElement.GetProperty("installationCode").GetString());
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
                    PayloadJson = "{}", PayloadSha256 = new string('0', 64), Status = "Confirmed",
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

    private static async Task<string> SignInForSetupAsync(
        WebApplicationFactory<Program> factory, HttpClient client, CancellationToken ct)
    {
        var (anonymousToken, _) = await GetAntiforgeryTokenAsync(client, ct);
        var userName = await GetTestUserNameAsync(factory, ct);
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
