using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Claims;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// A narrow end-to-end mutation test: real Vendor SQL Server, Identity MFA cookie,
/// production permission/resource handlers, anti-forgery, rowversion and audit writer.
/// </summary>
public sealed partial class VendorCustomerMutationHttpIntegrationTests
{
    [Fact]
    public async Task CustomerUpdateEnforcesAntiforgeryAndRowVersionAndAuditsOnlyCommittedWrites()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var reviewerUserName = string.Empty;
        var reviewerAuthenticatorKey = string.Empty;
        var customerApprovalId = Guid.Empty;
        var customerApprovalRowVersion = string.Empty;
        var installationApprovalId = Guid.Empty;
        var installationApprovalRowVersion = string.Empty;
        var licenseApprovalId = Guid.Empty;
        var licenseApprovalRowVersion = string.Empty;
        var provisioningApprovalId = Guid.Empty;
        var inaccessibleProvisioningApprovalId = Guid.Empty;
        var provisioningApprovalRowVersion = string.Empty;
        var provisioningRequestRowVersion = string.Empty;
        var installationCodeForProvisioning = string.Empty;
        var baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
        if (string.IsNullOrWhiteSpace(baseConnection))
        {
            if (string.Equals(Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER"), "1", StringComparison.Ordinal))
                Assert.Fail("CI requires FARANO_VENDOR_TEST_SQLSERVER for Vendor mutation integration tests.");
            Assert.Skip("A disposable SQL Server connection is required for Vendor mutation integration tests.");
            return;
        }

        var databaseName = "FaranouVendorMutation_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        var signerLogs = new CapturingLoggerProvider();
        var timeProvider = new MutableTimeProvider(DateTimeOffset.UtcNow);
        using var licenseSigningKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await CreateDatabaseAsync(baseConnection, databaseName, cancellationToken);

        try
        {
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
            {
                webHost.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:VendorDb"] = testConnection,
                        ["Licensing:TrustedSigningKeys:test-license-key:PublicKeySubjectPublicKeyInfoBase64"] =
                            Convert.ToBase64String(licenseSigningKey.ExportSubjectPublicKeyInfo())
                    }));
                webHost.ConfigureTestServices(services =>
                {
                    services.AddLogging(logging => logging.AddProvider(signerLogs));
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(timeProvider);
                    services.RemoveAll<IVendorAuditWriter>();
                    services.RemoveAll<IProvisioningSigningProvider>();
                    services.RemoveAll<ProvisioningPackageSigningTrustStore>();
                    services.AddSingleton<SequencedProvisioningSigningProvider>(_ => new SequencedProvisioningSigningProvider());
                    services.AddSingleton<IProvisioningSigningProvider>(provider =>
                        provider.GetRequiredService<SequencedProvisioningSigningProvider>());
                    services.AddSingleton(provider =>
                    {
                        var signer = provider.GetRequiredService<SequencedProvisioningSigningProvider>();
                        return new ProvisioningPackageSigningTrustStore(
                        [
                            new ProvisioningPackageSigningTrustedKeyOptions
                            {
                                KeyId = "test-provisioning-key",
                                PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(signer.ExportPublicKey())
                            }
                        ]);
                    });
                    services.AddSingleton<AuditFailureSwitch>();
                    services.AddSingleton<CustomerInsertRaceGate>();
                    services.ConfigureDbContext<VendorDbContext>((provider, options) =>
                        options.AddInterceptors(provider.GetRequiredService<CustomerInsertRaceGate>()));
                    services.AddScoped<IVendorAuditWriter>(provider => new SwitchableVendorAuditWriter(
                        provider.GetRequiredService<VendorDbContext>(),
                        provider.GetRequiredService<TimeProvider>(),
                        provider.GetRequiredService<AuditFailureSwitch>()));
                });
            });

            await using (var setupScope = factory.Services.CreateAsyncScope())
            {
                var db = setupScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                await db.Database.MigrateAsync(cancellationToken);

                var users = setupScope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
                var roles = setupScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
                var role = new IdentityRole<Guid>("customer-mutation-test") { Id = Guid.NewGuid() };
                var roleResult = await roles.CreateAsync(role);
                Assert.True(roleResult.Succeeded, string.Join("; ", roleResult.Errors.Select(error => error.Code)));
                foreach (var permission in new[]
                {
                    VendorPermissionCatalog.CustomersRead,
                    VendorPermissionCatalog.CustomersManage,
                    VendorPermissionCatalog.InstallationsRead,
                    VendorPermissionCatalog.InstallationsManage,
                    VendorPermissionCatalog.ContractsRead,
                    VendorPermissionCatalog.ContractsManage,
                    VendorPermissionCatalog.LicensesRead,
                    VendorPermissionCatalog.LicensesManage,
                    VendorPermissionCatalog.LicensesIssue,
                    VendorPermissionCatalog.ApprovalsRead,
                    VendorPermissionCatalog.ApprovalsRequest,
                    VendorPermissionCatalog.ApprovalsReview
                })
                {
                    var permissionResult = await roles.AddClaimAsync(role,
                        new Claim(VendorPermissionCatalog.ClaimType, permission));
                    Assert.True(permissionResult.Succeeded, string.Join("; ", permissionResult.Errors.Select(error => error.Code)));
                }

                var user = new VendorAdminUser
                {
                    UserName = "mutation-" + Guid.NewGuid().ToString("N"),
                    Email = Guid.NewGuid().ToString("N") + "@example.invalid",
                    EmailConfirmed = true,
                    IsEnabled = true,
                    MustChangePassword = false,
                    CreatedAtUtc = DateTimeOffset.UtcNow
                };
                var userResult = await users.CreateAsync(user, "Strong-Vendor#2026-Password");
                Assert.True(userResult.Succeeded, string.Join("; ", userResult.Errors.Select(error => error.Code)));
                var addRoleResult = await users.AddToRoleAsync(user, role.Name!);
                Assert.True(addRoleResult.Succeeded, string.Join("; ", addRoleResult.Errors.Select(error => error.Code)));
                var keyResult = await users.ResetAuthenticatorKeyAsync(user);
                Assert.True(keyResult.Succeeded);
                var mfaResult = await users.SetTwoFactorEnabledAsync(user, true);
                Assert.True(mfaResult.Succeeded);

                var reviewer = new VendorAdminUser
                {
                    UserName = "reviewer-" + Guid.NewGuid().ToString("N"),
                    Email = Guid.NewGuid().ToString("N") + "@example.invalid",
                    EmailConfirmed = true,
                    IsEnabled = true,
                    MustChangePassword = false,
                    CreatedAtUtc = DateTimeOffset.UtcNow
                };
                var reviewerResult = await users.CreateAsync(reviewer, "Strong-Vendor#2026-Reviewer");
                Assert.True(reviewerResult.Succeeded, string.Join("; ", reviewerResult.Errors.Select(error => error.Code)));
                var reviewerRoleResult = await users.AddToRoleAsync(reviewer, role.Name!);
                Assert.True(reviewerRoleResult.Succeeded, string.Join("; ", reviewerRoleResult.Errors.Select(error => error.Code)));
                var reviewerKeyResult = await users.ResetAuthenticatorKeyAsync(reviewer);
                Assert.True(reviewerKeyResult.Succeeded);
                var reviewerMfaResult = await users.SetTwoFactorEnabledAsync(reviewer, true);
                Assert.True(reviewerMfaResult.Succeeded);
                reviewerUserName = reviewer.UserName!;
                reviewerAuthenticatorKey = (await users.GetAuthenticatorKeyAsync(reviewer))!;

                var customer = new VendorCustomer
                {
                    Id = Guid.NewGuid(),
                    CustomerNumber = string.Empty,
                    LegalName = "Integration Test Customer",
                    DisplayName = "Before Update",
                    Status = "Active",
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                };
                customer.CustomerNumber = "IT-" + customer.Id.ToString("N")[..20];
                var otherCustomer = new VendorCustomer
                {
                    Id = Guid.NewGuid(),
                    CustomerNumber = "OTHER-" + Guid.NewGuid().ToString("N")[..16],
                    LegalName = "Other Integration Customer",
                    DisplayName = "Other Customer",
                    Status = "Active",
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                };
                db.Customers.AddRange(customer, otherCustomer);
                await db.SaveChangesAsync(cancellationToken);

                var installation = new VendorInstallation
                {
                    Id = Guid.NewGuid(), CustomerId = customer.Id,
                    InstallationCode = "IT-INST-" + Guid.NewGuid().ToString("N")[..12],
                    Name = "Before Installation Update", Environment = "Production",
                    Status = "Active", CreatedAtUtc = DateTimeOffset.UtcNow
                };
                var otherInstallation = new VendorInstallation
                {
                    Id = Guid.NewGuid(), CustomerId = otherCustomer.Id,
                    InstallationCode = "OTHER-INST-" + Guid.NewGuid().ToString("N")[..12],
                    Name = "Other Installation", Environment = "Staging",
                    Status = "Active", CreatedAtUtc = DateTimeOffset.UtcNow
                };
                var contract = new VendorContract
                {
                    Id = Guid.NewGuid(), CustomerId = customer.Id,
                    ContractNumber = "IT-CON-" + Guid.NewGuid().ToString("N")[..12],
                    Status = "Draft", StartsAtUtc = DateTimeOffset.UtcNow.AddDays(-1),
                    CurrencyCode = "EUR", CreatedAtUtc = DateTimeOffset.UtcNow
                };
                var otherContract = new VendorContract
                {
                    Id = Guid.NewGuid(), CustomerId = otherCustomer.Id,
                    ContractNumber = "OTHER-CON-" + Guid.NewGuid().ToString("N")[..12],
                    Status = "Draft", StartsAtUtc = DateTimeOffset.UtcNow.AddDays(-1),
                    CurrencyCode = "EUR", CreatedAtUtc = DateTimeOffset.UtcNow
                };
                db.Installations.AddRange(installation, otherInstallation);
                db.Contracts.AddRange(contract, otherContract);
                await db.SaveChangesAsync(cancellationToken);

                var license = new VendorLicense
                {
                    Id = Guid.NewGuid(), CustomerId = customer.Id,
                    ContractId = contract.Id, InstallationId = installation.Id,
                    LicenseNumber = "IT-LIC-" + Guid.NewGuid().ToString("N")[..12],
                    ProductCode = "FARANOU-BASE", Status = "Draft",
                    ValidFromUtc = DateTimeOffset.UtcNow.AddDays(-1),
                    CreatedAtUtc = DateTimeOffset.UtcNow
                };
                var otherLicense = new VendorLicense
                {
                    Id = Guid.NewGuid(), CustomerId = otherCustomer.Id,
                    LicenseNumber = "OTHER-LIC-" + Guid.NewGuid().ToString("N")[..12],
                    ProductCode = "FARANOU-BASE", Status = "Draft",
                    ValidFromUtc = DateTimeOffset.UtcNow.AddDays(-1),
                    CreatedAtUtc = DateTimeOffset.UtcNow
                };
                db.Licenses.AddRange(license, otherLicense);
                await db.SaveChangesAsync(cancellationToken);

                // Read server-generated SQL Server rowversions after inserts.
                await db.Entry(customer).ReloadAsync(cancellationToken);
                await db.Entry(installation).ReloadAsync(cancellationToken);
                await db.Entry(contract).ReloadAsync(cancellationToken);
                await db.Entry(license).ReloadAsync(cancellationToken);
            }

            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                HandleCookies = true
            });

            var (antiForgeryToken, _) = await GetAntiforgeryTokenAsync(client, cancellationToken);
            using (var passwordResponse = await PostWithTokenAsync(client, "/api/auth/password",
                new { userName = await GetTestUserNameAsync(factory, cancellationToken), password = "Strong-Vendor#2026-Password" },
                antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, passwordResponse.StatusCode);
                using var passwordJson = JsonDocument.Parse(await passwordResponse.Content.ReadAsStringAsync(cancellationToken));
                Assert.True(passwordJson.RootElement.GetProperty("requiresSecondFactor").GetBoolean());
            }

            string authenticatorKey;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
                var user = await users.FindByNameAsync(await GetTestUserNameAsync(factory, cancellationToken));
                Assert.NotNull(user);
                authenticatorKey = (await users.GetAuthenticatorKeyAsync(user!))!;
            }

            using (var verifyResponse = await PostWithTokenAsync(client, "/api/auth/totp/verify",
                new { code = GenerateTotpCode(authenticatorKey) }, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, verifyResponse.StatusCode);
            }

            var provisioningCreatedAtUtc = DateTimeOffset.UtcNow.AddSeconds(30).ToUniversalTime();
            timeProvider.SetUtcNow(provisioningCreatedAtUtc);

            // Antiforgery request tokens are bound to the current claims identity.
            // The anonymous token used for password/TOTP requests must not be reused
            // after the authenticated application cookie is issued.
            (antiForgeryToken, _) = await GetAntiforgeryTokenAsync(client, cancellationToken);

            Guid customerId;
            Guid otherCustomerId;
            byte[] initialRowVersion;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var customer = await db.Customers.SingleAsync(item => item.CustomerNumber.StartsWith("IT-"), cancellationToken);
                var otherCustomer = await db.Customers.SingleAsync(item => item.CustomerNumber.StartsWith("OTHER-"), cancellationToken);
                customerId = customer.Id;
                otherCustomerId = otherCustomer.Id;
                initialRowVersion = customer.RowVersion.ToArray();
            }

            // Optional customerId filters must return only related records for dropdowns.
            foreach (var resource in new[] { "installations", "contracts", "licenses" })
            {
                using var response = await client.GetAsync(
                    $"/api/vendor/{resource}/?customerId={customerId:D}&page=1&pageSize=100", cancellationToken);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                var items = json.RootElement.GetProperty("items");
                Assert.Single(items.EnumerateArray());
                Assert.Equal(customerId.ToString("D"), items[0].GetProperty("customerId").GetString());
            }

            // Exercise the readiness endpoint through the real SQL Server-backed host. This
            // covers EF translation, resource authorization and the persisted customer snapshot;
            // the separate route test covers composition-root registration without a database.
            using (var readinessResponse = await client.GetAsync(
                $"/api/vendor/customers/{customerId:D}/readiness", cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, readinessResponse.StatusCode);
                using var readinessJson = JsonDocument.Parse(
                    await readinessResponse.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal(customerId, readinessJson.RootElement.GetProperty("customerId").GetGuid());
                var stages = readinessJson.RootElement.GetProperty("stages");
                var registration = stages.EnumerateArray().Single(stage =>
                    stage.GetProperty("key").GetString() == "customerRegistration");
                Assert.Equal("Ready", registration.GetProperty("status").GetString());
                var payment = stages.EnumerateArray().Single(stage =>
                    stage.GetProperty("key").GetString() == "payment");
                Assert.Equal("NotApplicable", payment.GetProperty("status").GetString());
            }

            // Resource authorization resolves the persisted customer before the handler;
            // an unknown ID is denied as 403 (not leaked as a 404 existence oracle).
            using (var unknownCustomerResponse = await client.GetAsync(
                $"/api/vendor/customers/{Guid.NewGuid():D}/readiness", cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Forbidden, unknownCustomerResponse.StatusCode);
            }

            // A verified payment on an older order must not make the latest unpaid order Ready.
            // The readiness row references the latest order, so its payment counts must use the
            // same order rather than a customer-wide aggregate.
            var olderOrderNumber = "OTHER-OLD-" + Guid.NewGuid().ToString("N")[..8];
            var latestOrderNumber = "OTHER-NEW-" + Guid.NewGuid().ToString("N")[..8];
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
                var verifier = await users.FindByNameAsync(reviewerUserName);
                Assert.NotNull(verifier);
                var olderOrder = new VendorSalesOrder
                {
                    Id = Guid.NewGuid(),
                    CustomerId = otherCustomerId,
                    OrderNumber = olderOrderNumber,
                    TotalAmount = 100m,
                    CurrencyCode = "EUR",
                    CreatedAtUtc = DateTimeOffset.UtcNow.AddDays(-2)
                };
                var latestOrder = new VendorSalesOrder
                {
                    Id = Guid.NewGuid(),
                    CustomerId = otherCustomerId,
                    OrderNumber = latestOrderNumber,
                    TotalAmount = 200m,
                    CurrencyCode = "EUR",
                    CreatedAtUtc = DateTimeOffset.UtcNow.AddDays(-1)
                };
                db.SalesOrders.AddRange(olderOrder, latestOrder);
                db.PaymentRecords.Add(new VendorPaymentRecord
                {
                    Id = Guid.NewGuid(),
                    OrderId = olderOrder.Id,
                    Amount = 100m,
                    CurrencyCode = "EUR",
                    Method = "bank-transfer",
                    ExternalReference = "IT-OLD-VERIFIED",
                    ClaimedPaidAtUtc = olderOrder.CreatedAtUtc,
                    Status = VendorPaymentRecord.StatusVerified,
                    VerifiedByUserId = verifier!.Id,
                    VerifiedAtUtc = olderOrder.CreatedAtUtc,
                    CreatedAtUtc = olderOrder.CreatedAtUtc
                });
                await db.SaveChangesAsync(cancellationToken);
            }

            using (var latestOrderReadinessResponse = await client.GetAsync(
                $"/api/vendor/customers/{otherCustomerId:D}/readiness", cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, latestOrderReadinessResponse.StatusCode);
                using var latestOrderReadiness = JsonDocument.Parse(
                    await latestOrderReadinessResponse.Content.ReadAsStringAsync(cancellationToken));
                var stages = latestOrderReadiness.RootElement.GetProperty("stages");
                var commercialOrder = stages.EnumerateArray().Single(stage =>
                    stage.GetProperty("key").GetString() == "commercialOrder");
                Assert.Equal(latestOrderNumber, commercialOrder.GetProperty("referenceId").GetString());
                var payment = stages.EnumerateArray().Single(stage =>
                    stage.GetProperty("key").GetString() == "payment");
                Assert.Equal("Pending", payment.GetProperty("status").GetString());
                Assert.Equal(latestOrderNumber, payment.GetProperty("referenceId").GetString());
                Assert.Contains("آخرین سفارش", payment.GetProperty("reason").GetString());
            }

            Guid installationIdForProvisioning;
            Guid otherInstallationIdForProvisioning;
            Guid provisioningLicenseId;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var provisioningInstallation = await db.Installations
                    .Where(item => item.CustomerId == customerId)
                    .Select(item => new { item.Id, item.InstallationCode }).SingleAsync(cancellationToken);
                installationIdForProvisioning = provisioningInstallation.Id;
                installationCodeForProvisioning = provisioningInstallation.InstallationCode;
                otherInstallationIdForProvisioning = await db.Installations
                    .Where(item => item.CustomerId != customerId)
                    .Select(item => item.Id).SingleAsync(cancellationToken);
            }

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var customer = await db.Customers.SingleAsync(item => item.Id == customerId, cancellationToken);
                var installation = await db.Installations.SingleAsync(item => item.Id == installationIdForProvisioning, cancellationToken);
                var now = DateTimeOffset.UtcNow;
                var signedLicense = new VendorLicense
                {
                    Id = Guid.NewGuid(),
                    CustomerId = customer.Id,
                    InstallationId = installation.Id,
                    LicenseNumber = "IT-PROVISION-" + Guid.NewGuid().ToString("N")[..8],
                    ProductCode = "FARANOU-BASE",
                    Status = "Issued",
                    LicenseKind = LicensePayload.KindPerpetual,
                    MaxCompanies = 10,
                    SubsystemsJson = "[\"finance\",\"sales\"]",
                    GraceDays = 30,
                    LastIssuedSequence = 1,
                    ValidFromUtc = now.AddMinutes(-5),
                    CreatedAtUtc = now
                };
                var licensePayload = new LicensePayload(
                    1, signedLicense.Id.ToString("D"), installation.InstallationCode,
                    signedLicense.ProductCode, signedLicense.LicenseKind, now,
                    signedLicense.ValidFromUtc, null, signedLicense.GraceDays, 1,
                    new LicenseLimits(signedLicense.MaxCompanies, ["finance", "sales"]));
                var licensePayloadJson = CanonicalJson.SerializePayload(licensePayload);
                var licenseSignature = licenseSigningKey.SignData(
                    System.Text.Encoding.UTF8.GetBytes(licensePayloadJson),
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                var licenseEnvelope = new LicenseEnvelope(
                    1, "test-license-key", LicenseAlgorithms.EcdsaP256Sha256,
                    licensePayloadJson, Convert.ToBase64String(licenseSignature));
                db.Licenses.Add(signedLicense);
                db.SignedLicenseEnvelopes.Add(new VendorSignedLicenseEnvelope
                {
                    Id = Guid.NewGuid(),
                    LicenseId = signedLicense.Id,
                    Sequence = 1,
                    KeyId = licenseEnvelope.Kid,
                    Algorithm = licenseEnvelope.Algorithm,
                    EnvelopeJson = JsonSerializer.Serialize(licenseEnvelope),
                    PayloadSha256 = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(licensePayloadJson))).ToLowerInvariant(),
                    CreatedAtUtc = now
                });
                await db.SaveChangesAsync(cancellationToken);
                provisioningLicenseId = signedLicense.Id;
            }

            using (var eligibleResponse = await client.GetAsync(
                $"/api/vendor/provisioning-requests/eligible-licenses?customerId={customerId:D}&installationId={installationIdForProvisioning:D}",
                cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, eligibleResponse.StatusCode);
                using var eligibleJson = JsonDocument.Parse(await eligibleResponse.Content.ReadAsStringAsync(cancellationToken));
                var eligible = eligibleJson.RootElement.GetProperty("items");
                Assert.Contains(eligible.EnumerateArray(), item =>
                    item.GetProperty("licenseId").GetGuid() == provisioningLicenseId &&
                    item.GetProperty("sequence").GetInt32() == 1);
            }

            var provisioningRequestId = Guid.NewGuid();
            var provisioningBody = new
            {
                requestId = provisioningRequestId,
                customerId,
                installationId = installationIdForProvisioning,
                licenseId = provisioningLicenseId,
                companyName = "Provisioning Integration Company",
                companyType = "independent",
                initialAdminUserName = "initial-admin",

                initialAdminEmail = "admin@example.com",
                subsystems = new[] { "finance", "sales" },
                fiscalPeriodTitle = "سال مالی ۱۴۰۵",
                fiscalPeriodStartDate = new DateOnly(2026, 3, 21),
                fiscalPeriodEndDate = new DateOnly(2027, 3, 20),
                parentCompanyReference = (string?)null
            };
            using (var missingTokenRequest = new HttpRequestMessage(HttpMethod.Post, "/api/vendor/provisioning-requests/")
            {
                Content = JsonContent.Create(provisioningBody)
            })
            using (var response = await client.SendAsync(missingTokenRequest, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }

            Guid provisioningRecordId;
            using (var createResponse = await PostWithTokenAsync(
                client, "/api/vendor/provisioning-requests/", provisioningBody, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
                using var json = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync(cancellationToken));
                provisioningRecordId = json.RootElement.GetProperty("id").GetGuid();
                provisioningRequestRowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
                Assert.Equal("AwaitingSigner", json.RootElement.GetProperty("status").GetString());
                Assert.False((await createResponse.Content.ReadAsStringAsync(cancellationToken))
                    .Contains("password", StringComparison.OrdinalIgnoreCase));
            }

            using (var replayResponse = await PostWithTokenAsync(
                client, "/api/vendor/provisioning-requests/", provisioningBody, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, replayResponse.StatusCode);
                using var json = JsonDocument.Parse(await replayResponse.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal(provisioningRecordId, json.RootElement.GetProperty("id").GetGuid());
            }

            using (var conflictingReplay = await PostWithTokenAsync(
                client,
                "/api/vendor/provisioning-requests/",
                new
                {
                    requestId = provisioningRequestId,
                    customerId,
                    installationId = installationIdForProvisioning,
                    licenseId = provisioningLicenseId,
                    companyName = "Different Company",
                    companyType = "independent",
                    initialAdminUserName = "initial-admin",

                    initialAdminEmail = "admin@example.com",
                    subsystems = new[] { "finance", "sales" },
                fiscalPeriodTitle = "سال مالی ۱۴۰۵",
                fiscalPeriodStartDate = new DateOnly(2026, 3, 21),
                fiscalPeriodEndDate = new DateOnly(2027, 3, 20),
                parentCompanyReference = (string?)null
                },
                antiForgeryToken,
                cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Conflict, conflictingReplay.StatusCode);
            }

            using (var crossCustomerInstallation = await PostWithTokenAsync(
                client,
                "/api/vendor/provisioning-requests/",
                new
                {
                    requestId = Guid.NewGuid(),
                    customerId,
                    installationId = otherInstallationIdForProvisioning,
                    licenseId = provisioningLicenseId,
                    companyName = "Provisioning Integration Company",
                    companyType = "independent",
                    initialAdminUserName = "initial-admin",

                    initialAdminEmail = "admin@example.com",
                    subsystems = new[] { "finance" },
                    fiscalPeriodTitle = "سال مالی ۱۴۰۵",
                    fiscalPeriodStartDate = new DateOnly(2026, 3, 21),
                    fiscalPeriodEndDate = new DateOnly(2027, 3, 20),
                    parentCompanyReference = (string?)null
                },
                antiForgeryToken,
                cancellationToken))
            {
                Assert.Equal(HttpStatusCode.NotFound, crossCustomerInstallation.StatusCode);
            }

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var savedRequest = await db.ProvisioningRequests.SingleAsync(
                    item => item.RequestId == provisioningRequestId.ToString("D"), cancellationToken);
                Assert.Equal("AwaitingSigner", savedRequest.Status);
                Assert.Equal(provisioningCreatedAtUtc, savedRequest.CreatedAtUtc);
                Assert.Equal(provisioningCreatedAtUtc, savedRequest.UpdatedAtUtc);
                Assert.False(savedRequest.PayloadJson.Contains("password", StringComparison.OrdinalIgnoreCase));
                Assert.Equal(1, await db.ProvisioningRequests.CountAsync(
                    item => item.RequestId == provisioningRequestId.ToString("D"), cancellationToken));
                Assert.Equal(1, await db.AuditEvents.CountAsync(
                    item => item.ActionCode == "vendor.provisioning.requested" &&
                            item.SubjectId == provisioningRecordId.ToString("D"), cancellationToken));
            }

            using (var provisioningApprovalResponse = await PostWithTokenAsync(
                client, $"/api/vendor/provisioning-requests/{provisioningRecordId:D}/approval-request",
                new { rowVersion = provisioningRequestRowVersion }, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Accepted, provisioningApprovalResponse.StatusCode);
                using var json = JsonDocument.Parse(await provisioningApprovalResponse.Content.ReadAsStringAsync(cancellationToken));
                provisioningApprovalId = json.RootElement.GetProperty("id").GetGuid();
                provisioningApprovalRowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
                Assert.Equal("Pending", json.RootElement.GetProperty("status").GetString());
            }


            var path = $"/api/vendor/customers/{customerId:D}";
            var updateBody = new
            {
                rowVersion = Convert.ToBase64String(initialRowVersion),
                customerNumber = "IT-" + customerId.ToString("N")[..20],
                legalName = "Integration Test Customer",
                displayName = "After Update"
            };

            using (var missingTokenRequest = new HttpRequestMessage(HttpMethod.Put, path)
            {
                Content = JsonContent.Create(updateBody)
            })
            using (var response = await client.SendAsync(missingTokenRequest, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }

            using (var invalidTokenRequest = new HttpRequestMessage(HttpMethod.Put, path)
            {
                Content = JsonContent.Create(updateBody)
            })
            {
                invalidTokenRequest.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", "not-a-valid-antiforgery-token");
                using var response = await client.SendAsync(invalidTokenRequest, cancellationToken);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }

            using (var malformedVersionRequest = new HttpRequestMessage(HttpMethod.Put, path)
            {
                Content = JsonContent.Create(new
                {
                    rowVersion = "not-base64",
                    customerNumber = "IT-" + customerId.ToString("N")[..20],
                    legalName = "Integration Test Customer",
                    displayName = "Must Not Persist"
                })
            })
            {
                malformedVersionRequest.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", antiForgeryToken);
                using var response = await client.SendAsync(malformedVersionRequest, cancellationToken);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("invalid_row_version", json.RootElement.GetProperty("error").GetString());
            }

            using (var validRequest = new HttpRequestMessage(HttpMethod.Put, path)
            {
                Content = JsonContent.Create(updateBody)
            })
            {
                validRequest.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", antiForgeryToken);
                using var response = await client.SendAsync(validRequest, cancellationToken);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }

            using (var staleRequest = new HttpRequestMessage(HttpMethod.Put, path)
            {
                Content = JsonContent.Create(updateBody)
            })
            {
                staleRequest.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", antiForgeryToken);
                using var response = await client.SendAsync(staleRequest, cancellationToken);
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("stale_row_version", json.RootElement.GetProperty("error").GetString());
            }

            await using (var verifyScope = factory.Services.CreateAsyncScope())
            {
                var db = verifyScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var persisted = await db.Customers.AsNoTracking().SingleAsync(item => item.Id == customerId, cancellationToken);
                Assert.Equal("After Update", persisted.DisplayName);
                Assert.Equal(provisioningCreatedAtUtc, persisted.UpdatedAtUtc);
                Assert.NotEqual(initialRowVersion, persisted.RowVersion);
                Assert.Equal(1, await db.AuditEvents.CountAsync(item =>
                    item.ActionCode == "vendor.customer.updated" && item.SubjectId == customerId.ToString("D"), cancellationToken));
            }

            // The direct status endpoint accepts only an explicit `targetStatus`; the transition itself is
            // validated against the operational allow-list. This legacy body shape carries no target and
            // is therefore refused, and the approved status-change path is exercised right below.
            byte[] customerStatusVersion;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                customerStatusVersion = (await db.Customers.AsNoTracking()
                    .SingleAsync(item => item.Id == customerId, cancellationToken)).RowVersion.ToArray();
            }

            using (var response = await PostWithTokenAsync(client, path + "/status",
                new { status = "Suspended", rowVersion = Convert.ToBase64String(customerStatusVersion) },
                antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("invalid_status_transition", json.RootElement.GetProperty("error").GetString());
            }

            using (var response = await PostWithTokenAsync(client, "/api/vendor/approvals/status-change",
                new
                {
                    resourceType = "customer",
                    resourceId = customerId,
                    targetStatus = "Draft",
                    rowVersion = Convert.ToBase64String(customerStatusVersion)
                }, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("invalid_status_transition", json.RootElement.GetProperty("error").GetString());
            }

            var approvalBody = new
            {
                resourceType = "customer",
                resourceId = customerId,
                targetStatus = "Suspended",
                rowVersion = Convert.ToBase64String(customerStatusVersion)
            };
            using (var response = await PostWithTokenAsync(client, "/api/vendor/approvals/status-change",
                approvalBody, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                customerApprovalId = json.RootElement.GetProperty("id").GetGuid();
                customerApprovalRowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
                Assert.Equal("Pending", json.RootElement.GetProperty("status").GetString());
            }

            using (var response = await client.GetAsync("/api/vendor/approvals/?status=Pending&page=1&pageSize=25", cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                // Customer status and provisioning issuance approvals are pending; the license
                // approval is intentionally created later after its RowVersion is refreshed.
                Assert.Equal(2, json.RootElement.GetProperty("totalCount").GetInt32());
                Assert.Contains(json.RootElement.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == customerApprovalId);
            }

            using (var response = await PostWithTokenAsync(client, "/api/vendor/approvals/status-change",
                approvalBody, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("approval_already_pending", json.RootElement.GetProperty("error").GetString());
            }

            // The server commits a Pending approval before it answers. If that answer is lost, the
            // requester recovers the SAME approval here — a second POST would only be rejected by the
            // unique pending index, and the approvals page needs `vendor.approvals.read`.
            using (var response = await client.GetAsync(
                $"/api/vendor/approvals/pending/customer/{customerId:D}", cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore,
                    $"the lookup must be uncacheable, got '{response.Headers.CacheControl}'");
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal(customerApprovalId, json.RootElement.GetProperty("id").GetGuid());
                Assert.Equal(customerApprovalRowVersion, json.RootElement.GetProperty("rowVersion").GetString());
                Assert.Equal("Pending", json.RootElement.GetProperty("status").GetString());
            }

            // Explicit lookup contract: an authorized operator addressing an existing customer that has
            // no Pending approval at all gets `200 status: None` — not a 404. A 404 is reserved for
            // "resource absent or not addressable", so the client can never confuse "nothing pending"
            // with "I cannot see it". `None` carries NEITHER `id` NOR `rowVersion`: the properties are
            // absent from the payload (not a placeholder empty value), so no client can mistake this
            // answer for a decidable approval.
            using (var response = await client.GetAsync(
                $"/api/vendor/approvals/pending/customer/{otherCustomerId:D}", cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore,
                    $"the lookup must be uncacheable, got '{response.Headers.CacheControl}'");
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("None", json.RootElement.GetProperty("status").GetString());
                Assert.False(json.RootElement.TryGetProperty("id", out _));
                Assert.False(json.RootElement.TryGetProperty("rowVersion", out _));
                Assert.DoesNotContain(customerApprovalId.ToString("D"), json.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
            }

            // A customer that does not exist is not addressable at all: 404, and no status in the body.
            using (var response = await client.GetAsync(
                $"/api/vendor/approvals/pending/customer/{Guid.NewGuid():D}", cancellationToken))
            {
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }

            // Exercise self-approval on an isolated resource so the original customer approval
            // remains Pending for the later suspension/provisioning scenario.
            var selfReviewCustomerId = Guid.NewGuid();
            byte[] selfReviewCustomerVersion;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                db.Customers.Add(new VendorCustomer
                {
                    Id = selfReviewCustomerId,
                    CustomerNumber = "IT-SELF-" + selfReviewCustomerId.ToString("N")[..12],
                    LegalName = "Self Review Test Customer",
                    DisplayName = "Self Review Test Customer",
                    Status = "Active",
                    CreatedAtUtc = timeProvider.GetUtcNow(),
                    UpdatedAtUtc = timeProvider.GetUtcNow()
                });
                await db.SaveChangesAsync(cancellationToken);
                selfReviewCustomerVersion = (await db.Customers.AsNoTracking()
                    .SingleAsync(item => item.Id == selfReviewCustomerId, cancellationToken)).RowVersion.ToArray();
            }

            Guid selfReviewApprovalId;
            string selfReviewApprovalVersion;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/approvals/status-change",
                new
                {
                    resourceType = "customer",
                    resourceId = selfReviewCustomerId,
                    targetStatus = "Suspended",
                    rowVersion = Convert.ToBase64String(selfReviewCustomerVersion)
                }, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                selfReviewApprovalId = json.RootElement.GetProperty("id").GetGuid();
                selfReviewApprovalVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }

            using (var response = await PostWithTokenAsync(client,
                $"/api/vendor/approvals/{selfReviewApprovalId:D}/decision",
                new { decision = "Rejected", rowVersion = selfReviewApprovalVersion, comment = "self-review allowed by D-109" },
                antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var persisted = await db.Customers.AsNoTracking()
                    .SingleAsync(item => item.Id == selfReviewCustomerId, cancellationToken);
                Assert.Equal("Active", persisted.Status);
                Assert.Equal(1, await db.ApprovalRequests.CountAsync(item =>
                    item.Id == selfReviewApprovalId && item.Status == "Rejected" &&
                    item.RequestedByUserId == item.ReviewedByUserId, cancellationToken));
                Assert.Equal(1, await db.AuditEvents.CountAsync(item =>
                    item.ActionCode == "vendor.approval.requested" &&
                    item.SubjectId == selfReviewApprovalId.ToString("D"), cancellationToken));
            }

            // Installation update: real HTTP, current RowVersion succeeds, replay is rejected.
            Guid installationId;
            byte[] installationRowVersion;
            string installationCode;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var installation = await db.Installations.SingleAsync(item => item.InstallationCode.StartsWith("IT-INST-"), cancellationToken);
                installationId = installation.Id;
                installationCode = installation.InstallationCode;
                installationRowVersion = installation.RowVersion.ToArray();
            }
            var installationPath = $"/api/vendor/installations/{installationId:D}";
            var installationBody = new
            {
                // Keep the installation identity stable: the provisioning request created earlier
                // is intentionally bound to this installation code and must not be signed after it changes.
                installationCode,
                name = "After Installation Update",
                environment = "Staging",
                rowVersion = Convert.ToBase64String(installationRowVersion)
            };
            using (var response = await SendPutAsync(client, installationPath, installationBody, antiForgeryToken, cancellationToken))
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using (var response = await SendPutAsync(client, installationPath, installationBody, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("stale_row_version", json.RootElement.GetProperty("error").GetString());
            }

            // Same contract for the installation: no explicit `targetStatus`, no transition; the approved
            // status-change path is exercised below.
            byte[] installationStatusVersion;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                installationStatusVersion = (await db.Installations.AsNoTracking()
                    .SingleAsync(item => item.Id == installationId, cancellationToken)).RowVersion.ToArray();
            }

            using (var response = await PostWithTokenAsync(client, installationPath + "/status",
                new { status = "Suspended", rowVersion = Convert.ToBase64String(installationStatusVersion) },
                antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("invalid_status_transition", json.RootElement.GetProperty("error").GetString());
            }

            using (var response = await PostWithTokenAsync(client, "/api/vendor/approvals/status-change",
                new
                {
                    resourceType = "installation",
                    resourceId = installationId,
                    targetStatus = "Suspended",
                    rowVersion = Convert.ToBase64String(installationStatusVersion)
                }, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                installationApprovalId = json.RootElement.GetProperty("id").GetGuid();
                installationApprovalRowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }

            // Contract update is allowed while Draft and enforces RowVersion on replay.
            Guid contractId;
            byte[] contractRowVersion;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var contract = await db.Contracts.SingleAsync(item => item.ContractNumber.StartsWith("IT-CON-"), cancellationToken);
                contractId = contract.Id;
                contractRowVersion = contract.RowVersion.ToArray();
            }
            var contractPath = $"/api/vendor/contracts/{contractId:D}";
            var contractBody = new
            {
                contractNumber = "IT-CON-UPDATED-" + contractId.ToString("N")[..8],
                startsAtUtc = DateTimeOffset.UtcNow.AddDays(-2),
                endsAtUtc = (DateTimeOffset?)DateTimeOffset.UtcNow.AddDays(365),
                currencyCode = "EUR",
                rowVersion = Convert.ToBase64String(contractRowVersion)
            };
            using (var response = await SendPutAsync(client, contractPath, contractBody, antiForgeryToken, cancellationToken))
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using (var response = await SendPutAsync(client, contractPath, contractBody, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("stale_row_version", json.RootElement.GetProperty("error").GetString());
            }

            // License update must reject contract/installation references owned by another customer.
            Guid licenseId;
            byte[] licenseRowVersion;
            Guid otherContractId;
            Guid otherInstallationId;
            Guid validContractId;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var license = await db.Licenses.SingleAsync(item => item.LicenseNumber.StartsWith("IT-LIC-"), cancellationToken);
                licenseId = license.Id;
                licenseRowVersion = license.RowVersion.ToArray();
                otherContractId = await db.Contracts.Where(item => item.ContractNumber.StartsWith("OTHER-CON-"))
                    .Select(item => item.Id).SingleAsync(cancellationToken);
                otherInstallationId = await db.Installations.Where(item => item.InstallationCode.StartsWith("OTHER-INST-"))
                    .Select(item => item.Id).SingleAsync(cancellationToken);
                validContractId = await db.Contracts.Where(item => item.ContractNumber.StartsWith("IT-CON-"))
                    .Select(item => item.Id).SingleAsync(cancellationToken);
            }
            var licensePath = $"/api/vendor/licenses/{licenseId:D}";
            var licenseBody = new
            {
                contractId = (Guid?)otherContractId,
                installationId = (Guid?)otherInstallationId,
                licenseNumber = "IT-LIC-UPDATED-" + licenseId.ToString("N")[..8],
                productCode = "FARANOU-PRO",
                licenseKind = "term",
                maxCompanies = 25,
                subsystems = new[] { "finance", "sales" },
                fiscalPeriodTitle = "سال مالی ۱۴۰۵",
                fiscalPeriodStartDate = new DateOnly(2026, 3, 21),
                fiscalPeriodEndDate = new DateOnly(2027, 3, 20),
                parentCompanyReference = (string?)null,
                graceDays = 30,
                validFromUtc = DateTimeOffset.UtcNow.AddDays(-1),
                validUntilUtc = (DateTimeOffset?)DateTimeOffset.UtcNow.AddDays(365),
                rowVersion = Convert.ToBase64String(licenseRowVersion)
            };
            using (var response = await SendPutAsync(client, licensePath, licenseBody, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("contract_customer_mismatch", json.RootElement.GetProperty("error").GetString());
            }

            // A valid contract does not make a foreign installation acceptable.
            var wrongInstallationLicenseBody = new
            {
                contractId = (Guid?)validContractId,
                installationId = (Guid?)otherInstallationId,
                licenseNumber = licenseBody.licenseNumber,
                productCode = licenseBody.productCode,
                licenseKind = licenseBody.licenseKind,
                maxCompanies = licenseBody.maxCompanies,
                subsystems = licenseBody.subsystems,
                graceDays = licenseBody.graceDays,
                validFromUtc = licenseBody.validFromUtc,
                validUntilUtc = licenseBody.validUntilUtc,
                rowVersion = Convert.ToBase64String(licenseRowVersion)
            };
            using (var response = await SendPutAsync(client, licensePath, wrongInstallationLicenseBody, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("installation_customer_mismatch", json.RootElement.GetProperty("error").GetString());
            }

            // Correct the relationships and prove the update succeeds, then reject replay of the old version.
            var validInstallationId = installationId;
            var validLicenseBody = new
            {
                contractId = (Guid?)validContractId,
                installationId = (Guid?)validInstallationId,
                licenseNumber = licenseBody.licenseNumber,
                productCode = licenseBody.productCode,
                licenseKind = licenseBody.licenseKind,
                maxCompanies = licenseBody.maxCompanies,
                subsystems = licenseBody.subsystems,
                graceDays = licenseBody.graceDays,
                validFromUtc = licenseBody.validFromUtc,
                validUntilUtc = licenseBody.validUntilUtc,
                // Limits move from the stored value (NULL on the legacy seeded row) to 25: the plan
                // rule requires a mandatory reason, which the limits-updated audit event records.
                limitChangeReason = "expand onboarding capacity for the migrated account",
                rowVersion = Convert.ToBase64String(licenseRowVersion)
            };
            using (var response = await SendPutAsync(client, licensePath, validLicenseBody, antiForgeryToken, cancellationToken))
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using (var response = await SendPutAsync(client, licensePath, validLicenseBody, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("stale_row_version", json.RootElement.GetProperty("error").GetString());
            }

            // Company-scoped (payload v2) license: server-generated GUID-D references, no client authority.
            var v2Number = "V2-LIC-" + Guid.NewGuid().ToString("N")[..8];
            object V2Body(object[] companies, string[]? subsystems = null, string? rowVersion = null) => new
            {
                customerId,
                licenseNumber = v2Number,
                productCode = "FARANOU-BASE",
                licenseKind = "perpetual",
                maxCompanies = 3,
                subsystems,
                graceDays = 30,
                validFromUtc = DateTimeOffset.UtcNow.AddDays(-1),
                companies,
                rowVersion
            };
            object V2Company(string descriptor, string? reference = null) => new
            {
                companyReference = reference,
                descriptor,
                modules = new[] { "finance", "sales" },
                maxUsers = 5,
                features = new[] { new { code = "finance.cost_centers", type = "max_count", maxCount = 4 } }
            };

            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/",
                V2Body([V2Company("Main", Guid.NewGuid().ToString("D"))]), antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("company_reference_not_assignable", json.RootElement.GetProperty("error").GetString());
            }
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/",
                V2Body([V2Company("Main")], subsystems: ["finance"]), antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("subsystems_not_allowed_for_company_license", json.RootElement.GetProperty("error").GetString());
            }
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/",
                V2Body([]), antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("invalid_company_entitlements", json.RootElement.GetProperty("error").GetString());
            }

            string v2LicenseId;
            string v2RowVersion;
            string[] v2References;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/",
                V2Body([V2Company("Main"), V2Company("Branch")]), antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                v2LicenseId = json.RootElement.GetProperty("id").GetGuid().ToString("D");
                v2RowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
                Assert.Empty(json.RootElement.GetProperty("subsystems").EnumerateArray());
                v2References = json.RootElement.GetProperty("companies").EnumerateArray()
                    .Select(item => item.GetProperty("companyReference").GetString()!).ToArray();
                Assert.Equal(2, v2References.Length);
                Assert.All(v2References, reference => Assert.True(Guid.TryParseExact(reference, "D", out _)));
            }

            // Legacy SubsystemsJson stays "[]" for a company-scoped license; no v1 data is invented.
            await using (var v2Scope = factory.Services.CreateAsyncScope())
            {
                var db = v2Scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var stored = await db.Licenses.AsNoTracking().SingleAsync(item => item.LicenseNumber == v2Number, cancellationToken);
                Assert.Equal("[]", stored.SubsystemsJson);
                Assert.NotNull(stored.CompanyEntitlementsDraftJson);
            }

            var v2Path = $"/api/vendor/licenses/{v2LicenseId}";
            using (var response = await SendPutAsync(client, v2Path,
                V2Body([V2Company("Main", v2References[0])], rowVersion: v2RowVersion), antiForgeryToken, cancellationToken))
            {
                var v2PutBody = await response.Content.ReadAsStringAsync(cancellationToken);
                Assert.True(response.StatusCode == HttpStatusCode.OK,
                    $"v2 license PUT expected 200, got {(int)response.StatusCode}: {v2PutBody}");
                using var json = JsonDocument.Parse(v2PutBody);
                var kept = json.RootElement.GetProperty("companies").EnumerateArray().Single();
                Assert.Equal(v2References[0], kept.GetProperty("companyReference").GetString());
                Assert.NotEqual(v2RowVersion, json.RootElement.GetProperty("rowVersion").GetString());
                v2RowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }

            // Removing a company is a structural Draft edit (bounded by maxCompanies), but changing a
            // surviving company's maxUsers is a limit change: mandatory reason first, then accepted.
            object V2CompanyWithMaxUsers(string descriptor, string reference, int maxUsers) => new
            {
                companyReference = reference,
                descriptor,
                modules = new[] { "finance", "sales" },
                maxUsers,
                features = new[] { new { code = "finance.cost_centers", type = "max_count", maxCount = 4 } }
            };
            using (var response = await SendPutAsync(client, v2Path,
                V2Body([V2CompanyWithMaxUsers("Main", v2References[0], 7)], rowVersion: v2RowVersion),
                antiForgeryToken, cancellationToken))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "limit_change_reason_required", ct: cancellationToken, field: "limitChangeReason");
            using (var response = await SendPutAsync(client, v2Path,
                new
                {
                    licenseNumber = v2Number, productCode = "FARANOU-BASE", licenseKind = "perpetual", maxCompanies = 3,
                    graceDays = 30, validFromUtc = DateTimeOffset.UtcNow.AddDays(-1),
                    companies = new[] { V2CompanyWithMaxUsers("Main", v2References[0], 7) },
                    limitChangeReason = "raise the desk seat ceiling for the trading team",
                    rowVersion = v2RowVersion
                }, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal(7, json.RootElement.GetProperty("companies").EnumerateArray().Single()
                    .GetProperty("maxUsers").GetInt32());
                v2RowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }

            // Removing a company and re-adding its old reference must not bypass server-only reference assignment.
            using (var response = await SendPutAsync(client, v2Path,
                V2Body([V2Company("Main", v2References[0]), V2Company("Branch", v2References[1])], rowVersion: v2RowVersion),
                antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("company_reference_not_assignable", json.RootElement.GetProperty("error").GetString());
            }

            // A company-scoped draft can never silently fall back to the installation-level v1 shape.
            using (var response = await SendPutAsync(client, v2Path,
                new
                {
                    licenseNumber = v2Number, productCode = "FARANOU-BASE", licenseKind = "perpetual", maxCompanies = 3,
                    subsystems = new[] { "finance" }, graceDays = 30, validFromUtc = DateTimeOffset.UtcNow.AddDays(-1),
                    rowVersion = v2RowVersion
                }, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("company_entitlements_required", json.RootElement.GetProperty("error").GetString());
            }

            using (var response = await client.GetAsync(v2Path, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Single(json.RootElement.GetProperty("companies").EnumerateArray());
            }

            Guid approvalLicenseId;
            byte[] licenseVersion;
            await using (var licenseScope = factory.Services.CreateAsyncScope())
            {
                var db = licenseScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var license = await db.Licenses.AsNoTracking()
                    .SingleAsync(item => item.LicenseNumber.StartsWith("IT-LIC-"), cancellationToken);
                approvalLicenseId = license.Id;
                licenseVersion = license.RowVersion.ToArray();
            }

            var licenseApprovalBody = new
            {
                action = "issue",
                rowVersion = Convert.ToBase64String(licenseVersion)
            };
            using (var response = await PostWithTokenAsync(client,
                $"/api/vendor/licenses/{approvalLicenseId:D}/approval-request",
                licenseApprovalBody, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                licenseApprovalId = json.RootElement.GetProperty("id").GetGuid();
                licenseApprovalRowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
                Assert.Equal("Pending", json.RootElement.GetProperty("status").GetString());
            }

            using (var response = await PostWithTokenAsync(client,
                $"/api/vendor/licenses/{approvalLicenseId:D}/approval-request",
                licenseApprovalBody, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("approval_already_pending", json.RootElement.GetProperty("error").GetString());
            }

            using (var response = await client.GetAsync(
                $"/api/vendor/approvals/pending/license/{approvalLicenseId:D}", cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal(licenseApprovalId, json.RootElement.GetProperty("id").GetGuid());
                Assert.Equal(licenseApprovalRowVersion, json.RootElement.GetProperty("rowVersion").GetString());
                Assert.Equal("Pending", json.RootElement.GetProperty("status").GetString());
            }

            using (var response = await client.GetAsync(
                $"/api/vendor/approvals/pending/provisioning/{provisioningRecordId:D}", cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal(provisioningApprovalId, json.RootElement.GetProperty("id").GetGuid());
                Assert.Equal(provisioningApprovalRowVersion, json.RootElement.GetProperty("rowVersion").GetString());
            }

            using (var response = await client.GetAsync(
                $"/api/vendor/provisioning-requests?customerId={customerId:D}&page=1&pageSize=10", cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                var request = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray()
                    .Where(item => item.GetProperty("id").GetGuid() == provisioningRecordId));
                Assert.Equal("Pending", request.GetProperty("approvalStatus").GetString());
                Assert.Equal(provisioningApprovalId, request.GetProperty("pendingApprovalId").GetGuid());
                Assert.Equal(provisioningApprovalRowVersion, request.GetProperty("pendingApprovalRowVersion").GetString());
            }

            using (var response = await client.GetAsync("/api/vendor/approvals/?status=Pending&page=1&pageSize=25", cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                // Customer, installation, license, and provisioning requests are still pending.
                Assert.Equal(4, json.RootElement.GetProperty("totalCount").GetInt32());
                var pendingIds = json.RootElement.GetProperty("items").EnumerateArray()
                    .Select(item => item.GetProperty("id").GetGuid())
                    .ToHashSet();
                Assert.Contains(customerApprovalId, pendingIds);
                Assert.Contains(installationApprovalId, pendingIds);
                Assert.Contains(licenseApprovalId, pendingIds);
                Assert.Contains(provisioningApprovalId, pendingIds);
            }

            // Seed a deliberately mismatched parent/installation record to prove authorization precedes
            // row-version conflict responses for the approval decision endpoint.
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
                var requester = await users.FindByNameAsync(await GetTestUserNameAsync(factory, cancellationToken));
                Assert.NotNull(requester);
                var original = await db.ProvisioningRequests.SingleAsync(
                    item => item.Id == provisioningRecordId, cancellationToken);
                var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                    .TrimEnd('=').Replace('+', '-').Replace('/', '_');
                var mismatched = new VendorProvisioningRequest
                {
                    Id = Guid.NewGuid(),
                    CustomerId = original.CustomerId,
                    InstallationId = otherInstallationIdForProvisioning,
                    RequestId = Guid.NewGuid().ToString("D"),
                    Nonce = nonce,
                    PayloadJson = original.PayloadJson,
                    PayloadSha256 = original.PayloadSha256,
                    Status = "AwaitingSigner",
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                };
                db.ProvisioningRequests.Add(mismatched);
                await db.SaveChangesAsync(cancellationToken);
                await db.Entry(mismatched).ReloadAsync(cancellationToken);

                var inaccessibleApproval = new VendorApprovalRequest
                {
                    Id = Guid.NewGuid(),
                    ResourceType = "provisioning",
                    ResourceId = mismatched.Id,
                    TargetStatus = "PendingDelivery",
                    ExpectedResourceRowVersion = mismatched.RowVersion.ToArray(),
                    RequestedByUserId = requester!.Id,
                    RequestedAtUtc = DateTimeOffset.UtcNow,
                    Status = "Pending"
                };
                db.ApprovalRequests.Add(inaccessibleApproval);
                await db.SaveChangesAsync(cancellationToken);
                inaccessibleProvisioningApprovalId = inaccessibleApproval.Id;
            }
            await using (var auditScope = factory.Services.CreateAsyncScope())
            {
                var db = auditScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                Assert.Equal(1, await db.AuditEvents.CountAsync(item =>
                    item.ActionCode == "vendor.installation.updated" && item.SubjectId == installationId.ToString("D"), cancellationToken));
                Assert.Equal(1, await db.AuditEvents.CountAsync(item =>
                    item.ActionCode == "vendor.contract.updated" && item.SubjectId == contractId.ToString("D"), cancellationToken));
                Assert.Equal(1, await db.AuditEvents.CountAsync(item =>
                    item.ActionCode == "vendor.license.limits-updated" && item.SubjectId == licenseId.ToString("D"), cancellationToken));
            }

            // A failed audit append must abort the enclosing business transaction.
            byte[] rollbackRowVersion;
            int customerAuditCountBeforeFailure;
            await using (var rollbackScope = factory.Services.CreateAsyncScope())
            {
                var db = rollbackScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var currentCustomer = await db.Customers.AsNoTracking()
                    .SingleAsync(item => item.Id == customerId, cancellationToken);
                rollbackRowVersion = currentCustomer.RowVersion.ToArray();
                customerAuditCountBeforeFailure = await db.AuditEvents.CountAsync(item =>
                    item.ActionCode == "vendor.customer.updated" && item.SubjectId == customerId.ToString("D"), cancellationToken);
            }

            var auditFailureSwitch = factory.Services.GetRequiredService<AuditFailureSwitch>();
            auditFailureSwitch.FailNextAppend = true;
            var rollbackBody = new
            {
                rowVersion = Convert.ToBase64String(rollbackRowVersion),
                customerNumber = "IT-" + customerId.ToString("N")[..20],
                legalName = "Integration Test Customer",
                displayName = "Must Roll Back"
            };
            var failureObserved = false;
            try
            {
                using var response = await SendPutAsync(client, path, rollbackBody, antiForgeryToken, cancellationToken);
                failureObserved = response.StatusCode == HttpStatusCode.InternalServerError;
            }
            catch (HttpRequestException)
            {
                // TestServer may surface an unhandled endpoint exception directly to the client.
                failureObserved = true;
            }
            Assert.True(failureObserved, "The injected audit failure must fail the HTTP mutation.");

            await using (var verificationScope = factory.Services.CreateAsyncScope())
            {
                var db = verificationScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var persistedCustomer = await db.Customers.AsNoTracking()
                    .SingleAsync(item => item.Id == customerId, cancellationToken);
                Assert.Equal("After Update", persistedCustomer.DisplayName);
                Assert.Equal(customerAuditCountBeforeFailure, await db.AuditEvents.CountAsync(item =>
                    item.ActionCode == "vendor.customer.updated" && item.SubjectId == customerId.ToString("D"), cancellationToken));
            }

            // Force two authenticated HTTP creates past the preflight duplicate check and
            // into SQL Server INSERT concurrently. The unique index must arbitrate the race.
            var raceGate = factory.Services.GetRequiredService<CustomerInsertRaceGate>();
            var racedCustomerCreatedAtUtc = provisioningCreatedAtUtc.AddMinutes(1);
            timeProvider.SetUtcNow(racedCustomerCreatedAtUtc);
            var racedCustomerNumber = "RACE-" + Guid.NewGuid().ToString("N")[..20];
            var racedCustomerBody = new
            {
                customerNumber = racedCustomerNumber,
                legalName = "Unique Race Integration Customer",
                displayName = "Unique Race Integration Customer",
                // D-127: CustomerType is required for new customers.
                customerType = "Legal"
            };
            raceGate.Enable();
            var firstRaceResponseTask = PostWithTokenAsync(
                client, "/api/vendor/customers/", racedCustomerBody, antiForgeryToken, cancellationToken);
            var secondRaceResponseTask = PostWithTokenAsync(
                client, "/api/vendor/customers/", racedCustomerBody, antiForgeryToken, cancellationToken);
            using var firstRaceResponse = await firstRaceResponseTask;
            using var secondRaceResponse = await secondRaceResponseTask;
            raceGate.Disable();

            // The status assertions alone can pass through the preflight duplicate check.
            // Require proof that both INSERT commands reached the SQL Server execution gate.
            Assert.Equal(2, raceGate.ObservedInsertCount);

            var raceStatuses = new[] { firstRaceResponse.StatusCode, secondRaceResponse.StatusCode };
            Assert.Single(raceStatuses, status => status == HttpStatusCode.Created);
            Assert.Single(raceStatuses, status => status == HttpStatusCode.Conflict);
            var conflictResponse = firstRaceResponse.StatusCode == HttpStatusCode.Conflict
                ? firstRaceResponse
                : secondRaceResponse;
            var createdResponse = firstRaceResponse.StatusCode == HttpStatusCode.Created
                ? firstRaceResponse
                : secondRaceResponse;
            using (var conflictJson = JsonDocument.Parse(await conflictResponse.Content.ReadAsStringAsync(cancellationToken)))
                Assert.Equal("customer_number_exists", conflictJson.RootElement.GetProperty("error").GetString());
            using var createdJson = JsonDocument.Parse(await createdResponse.Content.ReadAsStringAsync(cancellationToken));
            var createdCustomerId = createdJson.RootElement.GetProperty("id").GetGuid();

            // A distinct MFA-authenticated administrator can approve both requests.
            using var reviewerClient = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                HandleCookies = true
            });
            var (reviewerAntiForgeryToken, _) = await GetAntiforgeryTokenAsync(reviewerClient, cancellationToken);
            timeProvider.SetUtcNow(DateTimeOffset.UtcNow);
            using (var passwordResponse = await PostWithTokenAsync(reviewerClient, "/api/auth/password",
                new { userName = reviewerUserName, password = "Strong-Vendor#2026-Reviewer" },
                reviewerAntiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, passwordResponse.StatusCode);
                using var passwordJson = JsonDocument.Parse(await passwordResponse.Content.ReadAsStringAsync(cancellationToken));
                Assert.True(passwordJson.RootElement.GetProperty("requiresSecondFactor").GetBoolean());
            }

            using (var verifyResponse = await PostWithTokenAsync(reviewerClient, "/api/auth/totp/verify",
                new { code = GenerateTotpCode(reviewerAuthenticatorKey) },
                reviewerAntiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, verifyResponse.StatusCode);
            }
            (reviewerAntiForgeryToken, _) = await GetAntiforgeryTokenAsync(reviewerClient, cancellationToken);

            // Only the requester recovers a customer status approval: a colleague with the same
            // permissions never receives the approval (an approval id is not a capability). Because
            // that colleague IS authorized to address this customer and somebody else does hold its
            // pending approval, the lookup answers `PendingElsewhere` — not `None` (which would let the
            // operator start a request the unique pending index would reject, a dead end) and not the
            // approval itself. `PendingElsewhere` carries neither `id` nor `rowVersion`, so nothing of
            // the requesting operator is disclosed. A 404 stays reserved for a resource that is absent
            // or not addressable at all (an operator without `vendor.customers.manage` or a customer of
            // another tenant is denied by the resource policy: VendorPermissionAuthorizationTests, and
            // the 404 assertion below). No third interactive login is attempted here, because the
            // production MFA rate limit (`vendor-auth-attempt`, 5 attempts/minute) is a control this
            // test must not weaken.
            using (var response = await reviewerClient.GetAsync(
                $"/api/vendor/approvals/pending/customer/{customerId:D}", cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore,
                    $"the lookup must be uncacheable, got '{response.Headers.CacheControl}'");
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("PendingElsewhere", json.RootElement.GetProperty("status").GetString());
                Assert.False(json.RootElement.TryGetProperty("id", out _));
                Assert.False(json.RootElement.TryGetProperty("rowVersion", out _));
                Assert.DoesNotContain(customerApprovalId.ToString("D"), json.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
                // The other operator cannot decide it either, and the approval stays Pending for its
                // requester (asserted below through the requester's own lookup).
            }

            var approvalReviewedAtUtc = DateTimeOffset.UtcNow.AddMinutes(5).ToUniversalTime();
            timeProvider.SetUtcNow(approvalReviewedAtUtc);

            using (var inaccessibleDecision = await PostWithTokenAsync(reviewerClient,
                $"/api/vendor/approvals/{inaccessibleProvisioningApprovalId:D}/decision",
                new { decision = "Approved", rowVersion = Convert.ToBase64String(new byte[8]), comment = "Must not reveal approval state" },
                reviewerAntiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.NotFound, inaccessibleDecision.StatusCode);
            }

            using (var licenseDecisionResponse = await PostWithTokenAsync(reviewerClient,
                $"/api/vendor/approvals/{licenseApprovalId:D}/decision",
                new { decision = "Approved", rowVersion = licenseApprovalRowVersion, comment = "must fail closed without signer" },
                reviewerAntiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.ServiceUnavailable, licenseDecisionResponse.StatusCode);
                using var json = JsonDocument.Parse(await licenseDecisionResponse.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("license_issuance_unavailable", json.RootElement.GetProperty("error").GetString());
            }

            using (var provisioningDecisionResponse = await PostWithTokenAsync(reviewerClient,
                $"/api/vendor/approvals/{provisioningApprovalId:D}/decision",
                new { decision = "Approved", rowVersion = provisioningApprovalRowVersion, comment = "First attempt must fail closed" },
                reviewerAntiForgeryToken, cancellationToken))
            {
                var provisioningDecisionBody = await provisioningDecisionResponse.Content.ReadAsStringAsync(cancellationToken);
                Assert.True(provisioningDecisionResponse.StatusCode == HttpStatusCode.ServiceUnavailable,
                    $"Expected signer-unavailable 503 but received {(int)provisioningDecisionResponse.StatusCode}: {provisioningDecisionBody}");
                using var json = JsonDocument.Parse(provisioningDecisionBody);
                Assert.Equal("provisioning_signing_unavailable", json.RootElement.GetProperty("error").GetString());
                Assert.Contains(signerLogs.Messages, message =>
                    message.Contains(nameof(InvalidOperationException), StringComparison.Ordinal));
                Assert.DoesNotContain(signerLogs.Messages, message =>
                    message.Contains("simulated provider failure detail", StringComparison.Ordinal));
            }

            using (var packageResponse = await PostWithTokenAsync(reviewerClient,
                $"/api/vendor/provisioning-requests/{provisioningRecordId:D}/package/export",
                new { }, reviewerAntiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Conflict, packageResponse.StatusCode);
            }

            // A provider result with a correctly sized but cryptographically invalid signature must
            // remain unavailable and leave the same approval/request retryable.
            using (var invalidSignatureResponse = await PostWithTokenAsync(reviewerClient,
                $"/api/vendor/approvals/{provisioningApprovalId:D}/decision",
                new { decision = "Approved", rowVersion = provisioningApprovalRowVersion, comment = "Invalid signer output must fail closed" },
                reviewerAntiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.ServiceUnavailable, invalidSignatureResponse.StatusCode);
                using var json = JsonDocument.Parse(await invalidSignatureResponse.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("provisioning_signing_unavailable", json.RootElement.GetProperty("error").GetString());
                Assert.Contains(signerLogs.Messages, message =>
                    message.Contains("does not verify", StringComparison.Ordinal));
                Assert.DoesNotContain(signerLogs.Messages, message =>
                    message.Contains("test-provisioning-key", StringComparison.Ordinal));
            }

            using (var packageAfterInvalidSignature = await PostWithTokenAsync(reviewerClient,
                $"/api/vendor/provisioning-requests/{provisioningRecordId:D}/package/export",
                new { }, reviewerAntiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Conflict, packageAfterInvalidSignature.StatusCode);
            }

            // The same pending approval is retryable after the invalid signer result is rejected.
            using (var provisioningRetryResponse = await PostWithTokenAsync(reviewerClient,
                $"/api/vendor/approvals/{provisioningApprovalId:D}/decision",
                new { decision = "Approved", rowVersion = provisioningApprovalRowVersion, comment = "Retry after invalid signature was rejected" },
                reviewerAntiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, provisioningRetryResponse.StatusCode);
                using var json = JsonDocument.Parse(await provisioningRetryResponse.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("Approved", json.RootElement.GetProperty("status").GetString());
            }

            // The package was signed while the target was active. Suspend both resources before
            // first export to ensure a stale signed package cannot be delivered after suspension.
            foreach (var approval in new[]
            {
                (Id: customerApprovalId, RowVersion: customerApprovalRowVersion),
                (Id: installationApprovalId, RowVersion: installationApprovalRowVersion)
            })
            {
                using var response = await PostWithTokenAsync(reviewerClient,
                    $"/api/vendor/approvals/{approval.Id:D}/decision",
                    new { decision = "Approved", rowVersion = approval.RowVersion, comment = "Reviewed by a distinct administrator" },
                    reviewerAntiForgeryToken, cancellationToken);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("Approved", json.RootElement.GetProperty("status").GetString());
                Assert.NotEqual(Guid.Empty, json.RootElement.GetProperty("reviewedByUserId").GetGuid());
            }

            // A decided approval is no longer Pending work, so the recovery lookup answers the explicit
            // `None` of the contract (the requester may still address this customer) without `id`,
            // `rowVersion` or any trace of the decided approval.
            using (var response = await client.GetAsync(
                $"/api/vendor/approvals/pending/customer/{customerId:D}", cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore,
                    $"the lookup must be uncacheable, got '{response.Headers.CacheControl}'");
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("None", json.RootElement.GetProperty("status").GetString());
                Assert.False(json.RootElement.TryGetProperty("id", out _));
                Assert.False(json.RootElement.TryGetProperty("rowVersion", out _));
                Assert.DoesNotContain(customerApprovalId.ToString("D"), json.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
            }

            using (var inactiveTargetExport = await PostWithTokenAsync(reviewerClient,
                $"/api/vendor/provisioning-requests/{provisioningRecordId:D}/package/export",
                new { }, reviewerAntiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Conflict, inactiveTargetExport.StatusCode);
                using var json = JsonDocument.Parse(await inactiveTargetExport.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("provisioning_target_inactive", json.RootElement.GetProperty("error").GetString());
            }

            // Restore active status only to verify a subsequent authorized export succeeds; the
            // approved suspension remains the final state asserted below.
            await using (var restoreActiveScope = factory.Services.CreateAsyncScope())
            {
                var db = restoreActiveScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var customer = await db.Customers.SingleAsync(item => item.Id == customerId, cancellationToken);
                var installation = await db.Installations.SingleAsync(
                    item => item.Id == installationIdForProvisioning, cancellationToken);
                customer.Status = "Active";
                installation.Status = "Active";
                await db.SaveChangesAsync(cancellationToken);
            }

            using (var packageResponse = await PostWithTokenAsync(reviewerClient,
                $"/api/vendor/provisioning-requests/{provisioningRecordId:D}/package/export",
                new { }, reviewerAntiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, packageResponse.StatusCode);
                Assert.Equal("no-store", packageResponse.Headers.CacheControl?.ToString());
                using var json = JsonDocument.Parse(await packageResponse.Content.ReadAsStringAsync(cancellationToken));
                var package = new CustomerProvisioningPackage(
                    json.RootElement.GetProperty("formatVersion").GetInt32(),
                    json.RootElement.GetProperty("keyId").GetString()!,
                    json.RootElement.GetProperty("algorithm").GetString()!,
                    json.RootElement.GetProperty("payloadJson").GetString()!,
                    json.RootElement.GetProperty("signatureBase64").GetString()!);
                var signer = factory.Services.GetRequiredService<SequencedProvisioningSigningProvider>();
                Assert.True(CustomerProvisioningPackageValidator.TryValidateAndVerify(
                    package, signer.ExportPublicKey(), DateTimeOffset.UtcNow, out var parsedPayload, out var errorCode),
                    $"Exported provisioning package failed signature validation: {errorCode}");
                Assert.Equal(provisioningRequestId.ToString("D"), parsedPayload!.RequestId);
                Assert.Equal(installationCodeForProvisioning, parsedPayload.InstallationId);
            }

            await using (var restoreSuspendedScope = factory.Services.CreateAsyncScope())
            {
                var db = restoreSuspendedScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var customer = await db.Customers.SingleAsync(item => item.Id == customerId, cancellationToken);
                var installation = await db.Installations.SingleAsync(
                    item => item.Id == installationIdForProvisioning, cancellationToken);
                customer.Status = "Suspended";
                installation.Status = "Suspended";
                await db.SaveChangesAsync(cancellationToken);
            }

            await using (var licenseStateScope = factory.Services.CreateAsyncScope())
            {
                var db = licenseStateScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var license = await db.Licenses.AsNoTracking().SingleAsync(item => item.Id == licenseId, cancellationToken);
                Assert.Equal("Draft", license.Status);
                Assert.Equal("Pending", (await db.ApprovalRequests.AsNoTracking()
                    .SingleAsync(item => item.Id == licenseApprovalId, cancellationToken)).Status);
            }

            await using (var approvalVerificationScope = factory.Services.CreateAsyncScope())
            {
                var db = approvalVerificationScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var customer = await db.Customers.AsNoTracking().SingleAsync(item => item.Id == customerId, cancellationToken);
                var installation = await db.Installations.AsNoTracking().SingleAsync(item => item.Id == installationId, cancellationToken);
                Assert.Equal("Suspended", customer.Status);
                Assert.Equal("Suspended", installation.Status);
                var provisioningApproval = await db.ApprovalRequests.AsNoTracking()
                    .SingleAsync(item => item.Id == provisioningApprovalId, cancellationToken);
                var customerApproval = await db.ApprovalRequests.AsNoTracking()
                    .SingleAsync(item => item.Id == customerApprovalId, cancellationToken);
                var installationApproval = await db.ApprovalRequests.AsNoTracking()
                    .SingleAsync(item => item.Id == installationApprovalId, cancellationToken);
                var licenseApproval = await db.ApprovalRequests.AsNoTracking()
                    .SingleAsync(item => item.Id == licenseApprovalId, cancellationToken);
                Assert.Equal(provisioningCreatedAtUtc, provisioningApproval.RequestedAtUtc);
                Assert.Equal(provisioningCreatedAtUtc, customerApproval.RequestedAtUtc);
                Assert.Equal(provisioningCreatedAtUtc, installationApproval.RequestedAtUtc);
                Assert.Equal(provisioningCreatedAtUtc, licenseApproval.RequestedAtUtc);
                Assert.Equal(approvalReviewedAtUtc, provisioningApproval.ReviewedAtUtc);
                Assert.Equal(approvalReviewedAtUtc, customerApproval.ReviewedAtUtc);
                Assert.Equal(approvalReviewedAtUtc, installationApproval.ReviewedAtUtc);
                Assert.Equal(3, await db.ApprovalRequests.CountAsync(item => item.Status == "Approved", cancellationToken));
                Assert.Equal(3, await db.AuditEvents.CountAsync(item =>
                    item.ActionCode == "vendor.approval.approved", cancellationToken));
                Assert.Equal(2, await db.AuditEvents.CountAsync(item =>
                    item.ActionCode == "vendor.customer.status-changed" || item.ActionCode == "vendor.installation.status-changed",
                    cancellationToken));
            }

            // A pending request becomes Stale if the resource RowVersion changes before review.
            byte[] staleCustomerVersion;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                staleCustomerVersion = (await db.Customers.AsNoTracking()
                    .SingleAsync(item => item.Id == customerId, cancellationToken)).RowVersion.ToArray();
            }

            Guid staleApprovalId;
            string staleApprovalRowVersion;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/approvals/status-change",
                new
                {
                    resourceType = "customer",
                    resourceId = customerId,
                    targetStatus = "Active",
                    rowVersion = Convert.ToBase64String(staleCustomerVersion)
                }, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                staleApprovalId = json.RootElement.GetProperty("id").GetGuid();
                staleApprovalRowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var customer = await db.Customers.SingleAsync(item => item.Id == customerId, cancellationToken);
                customer.DisplayName = "Changed after approval request";
                customer.UpdatedAtUtc = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(cancellationToken);
            }

            using (var response = await PostWithTokenAsync(reviewerClient,
                $"/api/vendor/approvals/{staleApprovalId:D}/decision",
                new { decision = "Approved", rowVersion = staleApprovalRowVersion, comment = "stale resource check" },
                reviewerAntiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("approval_resource_stale", json.RootElement.GetProperty("error").GetString());
            }

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                Assert.Equal("Stale", (await db.ApprovalRequests.AsNoTracking()
                    .SingleAsync(item => item.Id == staleApprovalId, cancellationToken)).Status);
                Assert.Equal("Suspended", (await db.Customers.AsNoTracking()
                    .SingleAsync(item => item.Id == customerId, cancellationToken)).Status);
            }

            await using (var raceVerificationScope = factory.Services.CreateAsyncScope())
            {
                var db = raceVerificationScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                Assert.Equal(1, await db.Customers.CountAsync(item =>
                    item.CustomerNumber == racedCustomerNumber, cancellationToken));
                var racedCustomer = await db.Customers.AsNoTracking()
                    .SingleAsync(item => item.Id == createdCustomerId, cancellationToken);
                Assert.Equal(racedCustomerCreatedAtUtc, racedCustomer.CreatedAtUtc);
                Assert.Equal(racedCustomerCreatedAtUtc, racedCustomer.UpdatedAtUtc);
                Assert.Equal(1, await db.AuditEvents.CountAsync(item =>
                    item.ActionCode == "vendor.customer.created" &&
                    item.SubjectId == createdCustomerId.ToString("D"), cancellationToken));
            }

            // Verify deterministic timestamps for the remaining Vendor business create endpoints.
            // Keep the deterministic test clock within the authenticated cookie lifetime.
            var businessMutationClock = approvalReviewedAtUtc.AddMinutes(1);
            var createdInstallationCode = "CLOCK-INST-" + Guid.NewGuid().ToString("N")[..12];
            timeProvider.SetUtcNow(businessMutationClock);
            Guid createdInstallationId;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/installations/",
                new
                {
                    customerId,
                    installationCode = createdInstallationCode,
                    name = "Clock-controlled installation",
                    environment = "Staging",
                    // D-127: DeploymentType is required for new installations.
                    deploymentType = "Dedicated"
                }, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                createdInstallationId = json.RootElement.GetProperty("id").GetGuid();
                Assert.Equal(businessMutationClock, json.RootElement.GetProperty("createdAtUtc").GetDateTimeOffset());
            }

            var contractCreatedAtUtc = businessMutationClock.AddMinutes(1);
            var createdContractNumber = "CLOCK-CON-" + Guid.NewGuid().ToString("N")[..12];
            timeProvider.SetUtcNow(contractCreatedAtUtc);
            Guid createdContractId;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/contracts/",
                new
                {
                    customerId,
                    contractNumber = createdContractNumber,
                    startsAtUtc = contractCreatedAtUtc.AddDays(-1),
                    endsAtUtc = (DateTimeOffset?)null,
                    currencyCode = "EUR"
                }, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                createdContractId = json.RootElement.GetProperty("id").GetGuid();
                Assert.Equal(contractCreatedAtUtc, json.RootElement.GetProperty("createdAtUtc").GetDateTimeOffset());
            }

            // Option C (PR #853): contract amounts are exact decimal strings on output; input accepts the
            // legacy JSON number and the exact string; lossy/malformed values are rejected, never rounded.
            async Task<(HttpStatusCode Status, string? Amount, JsonValueKind Kind)> PostContractAmountAsync(string label, string amountJson)
            {
                var raw = $$"""
                    {"customerId":"{{customerId}}","contractNumber":"AMT-CON-{{label}}-{{Guid.NewGuid().ToString("N")[..8]}}",
                     "startsAtUtc":"{{contractCreatedAtUtc.AddDays(-1):O}}","currencyCode":"EUR","amount":{{amountJson}}}
                    """;
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/vendor/contracts/")
                {
                    Content = new StringContent(raw, System.Text.Encoding.UTF8, "application/json")
                };
                request.Headers.Add("X-CSRF-TOKEN", antiForgeryToken);
                using var response = await client.SendAsync(request, cancellationToken);
                if (response.StatusCode != HttpStatusCode.Created)
                {
                    return (response.StatusCode, null, JsonValueKind.Undefined);
                }

                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                var amount = json.RootElement.GetProperty("amount");
                return (response.StatusCode, amount.ValueKind == JsonValueKind.String ? amount.GetString() : null, amount.ValueKind);
            }

            Assert.Equal((HttpStatusCode.Created, "1250000.00", JsonValueKind.String), await PostContractAmountAsync("N1", "1250000"));
            Assert.Equal((HttpStatusCode.Created, "1250000.50", JsonValueKind.String), await PostContractAmountAsync("N2", "1250000.5"));
            Assert.Equal((HttpStatusCode.Created, "9007199254740993.01", JsonValueKind.String), await PostContractAmountAsync("S1", "\"9007199254740993.01\""));
            Assert.Equal((HttpStatusCode.Created, "9999999999999999.99", JsonValueKind.String), await PostContractAmountAsync("S2", "\"9999999999999999.99\""));
            Assert.Equal((HttpStatusCode.Created, null, JsonValueKind.Null), await PostContractAmountAsync("NULL", "null"));
            foreach (var bad in new[] { "\"1.234\"", "1.234", "\"abc\"", "\"1e5\"", "\"-1\"", "-1", "\"10000000000000000.00\"", "true" })
            {
                Assert.Equal(HttpStatusCode.BadRequest, (await PostContractAmountAsync("BAD", bad)).Status);
            }

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                Assert.Equal(9007199254740993.01m, (await db.Contracts.AsNoTracking()
                    .SingleAsync(item => item.ContractNumber.StartsWith("AMT-CON-S1-"), cancellationToken)).Amount);
                Assert.Equal(0, await db.Contracts.CountAsync(item => item.ContractNumber.StartsWith("AMT-CON-BAD-"), cancellationToken));
            }

            var licenseCreatedAtUtc = businessMutationClock.AddMinutes(2);
            timeProvider.SetUtcNow(licenseCreatedAtUtc);
            Guid createdLicenseId;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/licenses/",
                new
                {
                    customerId,
                    contractId = createdContractId,
                    installationId = createdInstallationId,
                    licenseNumber = "CLOCK-LIC-" + Guid.NewGuid().ToString("N")[..12],
                    productCode = "FARANOU-PRO",
                    validFromUtc = licenseCreatedAtUtc.AddDays(-1),
                    validUntilUtc = (DateTimeOffset?)null,
                    licenseKind = LicensePayload.KindPerpetual,
                    maxCompanies = 10,
                    subsystems = new[] { "finance", "sales" },
                    graceDays = 30
                }, antiForgeryToken, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                createdLicenseId = json.RootElement.GetProperty("id").GetGuid();
                Assert.Equal(licenseCreatedAtUtc, json.RootElement.GetProperty("createdAtUtc").GetDateTimeOffset());
            }

            await using (var clockVerificationScope = factory.Services.CreateAsyncScope())
            {
                var db = clockVerificationScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                Assert.Equal(businessMutationClock, (await db.Installations.AsNoTracking()
                    .SingleAsync(item => item.Id == createdInstallationId, cancellationToken)).CreatedAtUtc);
                Assert.Equal(contractCreatedAtUtc, (await db.Contracts.AsNoTracking()
                    .SingleAsync(item => item.Id == createdContractId, cancellationToken)).CreatedAtUtc);
                Assert.Equal(licenseCreatedAtUtc, (await db.Licenses.AsNoTracking()
                    .SingleAsync(item => item.Id == createdLicenseId, cancellationToken)).CreatedAtUtc);
            }
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
        }
    }

    private sealed class CustomerInsertRaceGate : DbCommandInterceptor
    {
        private TaskCompletionSource _bothArrived = NewCompletionSource();
        private int _arrivals;
        private int _enabled;

        public void Enable()
        {
            Interlocked.Exchange(ref _arrivals, 0);
            Interlocked.Exchange(ref _preflightArrivals, 0);
            _bothArrived = NewCompletionSource();
            _bothPreflightChecks = NewCompletionSource();
            Volatile.Write(ref _enabled, 1);
        }

        private TaskCompletionSource _bothPreflightChecks = NewCompletionSource();
        private int _preflightArrivals;

        public int ObservedInsertCount => Volatile.Read(ref _arrivals);

        public void Disable() => Volatile.Write(ref _enabled, 0);

        public override async ValueTask<object?> ScalarExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            object? result,
            CancellationToken cancellationToken = default)
        {
            await WaitForBothPreflightChecksAsync(command, cancellationToken);
            return result;
        }

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            await WaitForBothPreflightChecksAsync(command, cancellationToken);
            return result;
        }

        private async Task WaitForBothPreflightChecksAsync(
            DbCommand command,
            CancellationToken cancellationToken)
        {
            // EF Core may execute AnyAsync as either a scalar command or a reader,
            // depending on query translation/provider. Gate the completed preflight
            // in both paths so both requests observe the number as available before
            // either INSERT reaches the unique index.
            if (Volatile.Read(ref _enabled) == 1 &&
                command.CommandText.Contains("VendorCustomers", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains("CustomerNumber", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains("EXISTS", StringComparison.OrdinalIgnoreCase))
            {
                if (Interlocked.Increment(ref _preflightArrivals) == 2)
                    _bothPreflightChecks.TrySetResult();

                await _bothPreflightChecks.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref _enabled) == 1 &&
                command.CommandText.Contains("INSERT INTO [VendorCustomers]", StringComparison.OrdinalIgnoreCase))
            {
                if (Interlocked.Increment(ref _arrivals) == 2)
                    _bothArrived.TrySetResult();

                await _bothArrived.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }

            return result;
        }

        private static TaskCompletionSource NewCompletionSource() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class AuditFailureSwitch
    {
        public bool FailNextAppend { get; set; }
    }

    private sealed class SwitchableVendorAuditWriter(
        VendorDbContext dbContext,
        TimeProvider timeProvider,
        AuditFailureSwitch failureSwitch) : IVendorAuditWriter
    {
        public Task<VendorAuditWriteResult> AppendAsync(
            VendorAuditWriteRequest request,
            CancellationToken cancellationToken = default)
        {
            if (failureSwitch.FailNextAppend)
            {
                failureSwitch.FailNextAppend = false;
                throw new InvalidOperationException("Injected audit failure for rollback integration coverage.");
            }

            return new VendorAuditWriter(dbContext, timeProvider).AppendAsync(request, cancellationToken);
        }
    }

    private static async Task<string> GetTestUserNameAsync(WebApplicationFactory<Program> factory, CancellationToken ct)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
        return await db.Users.AsNoTracking().Where(user => user.UserName!.StartsWith("mutation-"))
            .Select(user => user.UserName!).SingleAsync(ct);
    }

    private static async Task<(string Token, string Cookie)> GetAntiforgeryTokenAsync(HttpClient client, CancellationToken ct)
    {
        using var response = await client.GetAsync("/api/auth/antiforgery", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var token = json.RootElement.GetProperty("requestToken").GetString();
        Assert.False(string.IsNullOrWhiteSpace(token));
        return (token!, response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.FirstOrDefault(value => value.StartsWith("__Host-Faranou.Vendor.AntiForgery=", StringComparison.Ordinal)) ?? string.Empty
            : string.Empty);
    }

    private static async Task<HttpResponseMessage> PostWithTokenAsync(
        HttpClient client, string path, object body, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", token);
        return await client.SendAsync(request, ct);
    }

    private static async Task<HttpResponseMessage> SendPutAsync(
        HttpClient client, string path, object body, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", token);
        return await client.SendAsync(request, ct);
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _messages = new();

        public string[] Messages => _messages.ToArray();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, _messages);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(
            string categoryName,
            ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel))
                    messages.Enqueue($"{categoryName}|{logLevel}|{formatter(state, exception)}");
            }
        }
    }

    private sealed class SequencedProvisioningSigningProvider : IProvisioningSigningProvider, IDisposable
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private int _calls;

        public ValueTask<LicenseSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalPayload,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var attempt = Interlocked.Increment(ref _calls);
            if (attempt == 1)
                throw new InvalidOperationException("simulated provider failure detail");
            if (attempt == 2)
            {
                // Correct length, wrong cryptographic signature: Vendor must verify before persistence.
                return ValueTask.FromResult(LicenseSigningResult.Success(
                    "test-provisioning-key", LicenseAlgorithms.EcdsaP256Sha256, new byte[64]));
            }

            var signature = _key.SignData(
                canonicalPayload.Span,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return ValueTask.FromResult(LicenseSigningResult.Success(
                "test-provisioning-key", LicenseAlgorithms.EcdsaP256Sha256, signature));
        }

        public byte[] ExportPublicKey() => _key.ExportSubjectPublicKeyInfo();

        public void Dispose() => _key.Dispose();
    }

    private static string GenerateTotpCode(string base32Secret)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var normalized = base32Secret.Trim().TrimEnd('=').ToUpperInvariant();
        var secret = new List<byte>(normalized.Length * 5 / 8);
        var buffer = 0;
        var bitsInBuffer = 0;
        foreach (var character in normalized)
        {
            var value = alphabet.IndexOf(character);
            if (value < 0) throw new InvalidOperationException("The persisted authenticator key is not valid Base32.");
            buffer = (buffer << 5) | value;
            bitsInBuffer += 5;
            if (bitsInBuffer >= 8)
            {
                bitsInBuffer -= 8;
                secret.Add((byte)((buffer >> bitsInBuffer) & 0xff));
            }
        }

        Span<byte> counter = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(counter, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        using var hmac = new HMACSHA1(secret.ToArray());
        var hash = hmac.ComputeHash(counter.ToArray());
        var offset = hash[^1] & 0x0f;
        var binaryCode = ((hash[offset] & 0x7f) << 24) | ((hash[offset + 1] & 0xff) << 16) |
            ((hash[offset + 2] & 0xff) << 8) | (hash[offset + 3] & 0xff);
        return (binaryCode % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    private static async Task CreateDatabaseAsync(string configuredConnection, string databaseName, CancellationToken ct)
    {
        var master = new SqlConnectionStringBuilder(configuredConnection) { InitialCatalog = "master" }.ConnectionString;
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE DATABASE [{databaseName}]";
        await command.ExecuteNonQueryAsync(ct);
    }

    private sealed class MutableTimeProvider : TimeProvider
    {
        private long _utcTicks;

        public MutableTimeProvider(DateTimeOffset initialUtcNow) => SetUtcNow(initialUtcNow);

        public override DateTimeOffset GetUtcNow() =>
            new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);

        public void SetUtcNow(DateTimeOffset value) =>
            Interlocked.Exchange(ref _utcTicks, value.ToUniversalTime().Ticks);
    }

    private static async Task DropDatabaseAsync(string configuredConnection, string databaseName, CancellationToken ct)
    {
        var master = new SqlConnectionStringBuilder(configuredConnection) { InitialCatalog = "master" }.ConnectionString;
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"IF DB_ID(@databaseName) IS NOT NULL BEGIN ALTER DATABASE [" + databaseName +
            "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" + databaseName + "]; END;";
        command.Parameters.AddWithValue("@databaseName", databaseName);
        await command.ExecuteNonQueryAsync(ct);
    }
}
