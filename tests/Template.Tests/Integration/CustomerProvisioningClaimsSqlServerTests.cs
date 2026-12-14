using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Collections.Generic;
using Faranou.Licensing.Contracts;
using Infrastructure.Provisioning;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Infrastructure.Security;
using Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// Validates the customer provisioning claim migration and SQL Server constraints.
/// Each test uses a uniquely named disposable database; it never touches the shared test database.
/// </summary>
public sealed class CustomerProvisioningClaimsSqlServerTests
{
    private const string PreviousMigration = "20261023191000_AddCompanyCustomerBoundary";
    private const string ClaimsMigration = "20261029161402_AddCustomerProvisioningClaims";

    private static bool SqlServerAvailable()
    {
        if (IntegrationDatabase.UsesSqlServer)
            return true;

        if (Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
            throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");

        return false;
    }

    private static Data.DatabaseContext CreateContext(string databaseName)
    {
        var builder = new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString)
        {
            InitialCatalog = databaseName,
        };

        return new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
            .UseSqlServer(builder.ConnectionString, sql => sql.MigrationsAssembly(typeof(Data.DatabaseContext).Assembly.FullName))
            .Options);
    }

    private static async Task WithDatabaseAsync(Func<string, Task> test)
    {
        var name = "FaranouTests_Provisioning_" + Guid.NewGuid().ToString("N")[..12];
        try
        {
            await test(name);
        }
        finally
        {
            await using var cleanup = CreateContext(name);
            await cleanup.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    public async Task Migration_IsReversibleAndDatabaseRejectsReplayAndCrossCompanyClaims()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithDatabaseAsync(async name =>
        {
            Guid companyId;
            Guid periodId;
            await using (var before = CreateContext(name))
            {
                await before.GetService<IMigrator>().MigrateAsync(
                    PreviousMigration, TestContext.Current.CancellationToken);

                // Seed with SQL because later migrations add TenantId and rename FiscalPeriods.TenantId -> CompanyId.
                companyId = Guid.NewGuid();
                periodId = Guid.NewGuid();
                await before.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO Companies (Id, Ordering, InsertDateTime, Name, IsActive) VALUES ({companyId}, 0, SYSUTCDATETIME(), {"شرکت آزمایشی provisioning"}, 1)",
                    TestContext.Current.CancellationToken);
                await before.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO FiscalPeriods (Id, Ordering, InsertDateTime, TenantId, Title, StartDate, EndDate, Status) VALUES ({periodId}, 0, SYSUTCDATETIME(), {companyId}, {"سال مالی آزمایشی"}, {new DateOnly(2026, 3, 21)}, {new DateOnly(2027, 3, 20)}, {(int)FiscalPeriodStatus.Open})",
                    TestContext.Current.CancellationToken);
            }

            Guid requestId = Guid.NewGuid();
            var nonceHash = Hash("nonce-one");
            await using (var context = CreateContext(name))
            {
                await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
                Assert.Empty(await context.Database.GetPendingMigrationsAsync(TestContext.Current.CancellationToken));

                var claim = NewClaim(requestId, nonceHash, companyId, periodId);
                context.ProvisioningRequestClaims.Add(claim);
                await context.SaveChangesAsync(TestContext.Current.CancellationToken);

                var persisted = await context.ProvisioningRequestClaims.SingleAsync(
                    item => item.RequestId == requestId, TestContext.Current.CancellationToken);
                Assert.Equal(nonceHash, persisted.NonceHash);
                Assert.Equal(8, persisted.RowVersion.Length);
                Assert.True(persisted.MustChangePassword);
                Assert.Null(persisted.EnrollmentConsumedAtUtc);

                context.ChangeTracker.Clear();
                context.ProvisioningRequestClaims.Add(NewClaim(
                    requestId, Hash("nonce-two"), companyId, periodId, Hash("token-two")));
                await Assert.ThrowsAsync<DbUpdateException>(() =>
                    context.SaveChangesAsync(TestContext.Current.CancellationToken));

                context.ChangeTracker.Clear();
                context.ProvisioningRequestClaims.Add(NewClaim(
                    Guid.NewGuid(), nonceHash, companyId, periodId, Hash("token-three")));
                await Assert.ThrowsAsync<DbUpdateException>(() =>
                    context.SaveChangesAsync(TestContext.Current.CancellationToken));

                context.ChangeTracker.Clear();
                context.ProvisioningRequestClaims.Add(NewClaim(
                    Guid.NewGuid(), Hash("nonce-four"), companyId, periodId, Hash("token-four"),
                    parentCompanyId: Guid.NewGuid()));
                await Assert.ThrowsAsync<DbUpdateException>(() =>
                    context.SaveChangesAsync(TestContext.Current.CancellationToken));

                context.ChangeTracker.Clear();
                await context.GetService<IMigrator>().MigrateAsync(
                    PreviousMigration, TestContext.Current.CancellationToken);
            }

            await using (var afterDown = CreateContext(name))
            {
                Assert.Equal(1, await afterDown.Companies.CountAsync(TestContext.Current.CancellationToken));
                Assert.Equal(1, await afterDown.FiscalPeriods.CountAsync(TestContext.Current.CancellationToken));
                var tables = await afterDown.Database.SqlQueryRaw<string>(
                    "SELECT [name] AS [Value] FROM sys.tables WHERE [name] = 'ProvisioningRequestClaims'")
                    .ToListAsync(TestContext.Current.CancellationToken);
                Assert.Empty(tables);

                await afterDown.Database.MigrateAsync(TestContext.Current.CancellationToken);
                Assert.Empty(await afterDown.Database.GetPendingMigrationsAsync(TestContext.Current.CancellationToken));
                Assert.Equal(1, await afterDown.Companies.CountAsync(TestContext.Current.CancellationToken));
                Assert.Equal(1, await afterDown.FiscalPeriods.CountAsync(TestContext.Current.CancellationToken));
                Assert.Empty(await afterDown.ProvisioningRequestClaims.ToListAsync(TestContext.Current.CancellationToken));
            }
        });
    }

    [Fact]
    public async Task ParentResolver_UsesOnlyAppliedClaimWithinExactCustomerInstallationAndBoundary()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithDatabaseAsync(async name =>
        {
            await using (var setup = CreateContext(name))
            {
                await setup.Database.MigrateAsync(TestContext.Current.CancellationToken);
                var boundaryId = Guid.NewGuid();
                var parentCompany = new Company
                {
                    Name = "شرکت مادر",
                    CustomerBoundaryId = boundaryId,
                    IsActive = true
                };
                setup.Companies.Add(parentCompany);
                await setup.SaveChangesAsync(TestContext.Current.CancellationToken);

                var period = new FiscalPeriod
                {
                    CompanyId = parentCompany.Id,
                    Title = "سال مالی مادر",
                    StartDate = new DateOnly(2026, 3, 21),
                    EndDate = new DateOnly(2027, 3, 20)
                };
                setup.FiscalPeriods.Add(period);
                await setup.SaveChangesAsync(TestContext.Current.CancellationToken);

                var requestId = Guid.NewGuid();
                var claim = NewClaim(requestId, Hash("parent-nonce"), parentCompany.Id, period.Id);
                claim.CompanyType = "parent";
                claim.CustomerReference = "customer-ref";
                claim.InstallationId = "installation-ref";
                setup.ProvisioningRequestClaims.Add(claim);
                await setup.SaveChangesAsync(TestContext.Current.CancellationToken);

                var settings = new Infrastructure.Provisioning.CustomerProvisioningSettings
                {
                    CustomerReference = "customer-ref",
                    InstallationId = "installation-ref",
                    CustomerBoundaryId = boundaryId
                };
                var resolved = await Infrastructure.Provisioning.CustomerProvisioningParentClaimResolver.ResolveAsync(
                    setup, "subsidiary", requestId.ToString("D"), settings,
                    DateTime.UtcNow, TestContext.Current.CancellationToken);

                Assert.Null(resolved.ErrorCode);
                Assert.Equal(parentCompany.Id, resolved.ParentCompanyId);

                var wrongBoundary = new Infrastructure.Provisioning.CustomerProvisioningSettings
                {
                    CustomerReference = settings.CustomerReference,
                    InstallationId = settings.InstallationId,
                    CustomerBoundaryId = Guid.NewGuid()
                };
                var rejected = await Infrastructure.Provisioning.CustomerProvisioningParentClaimResolver.ResolveAsync(
                    setup, "subsidiary", requestId.ToString("D"), wrongBoundary,
                    DateTime.UtcNow, TestContext.Current.CancellationToken);
                Assert.Null(rejected.ParentCompanyId);
                Assert.Equal(
                    Infrastructure.Provisioning.CustomerProvisioningParentClaimResolver.InvalidParentReferenceError,
                    rejected.ErrorCode);
            }
        });
    }

    [Fact]
    public async Task ApplyIsAtomicIdempotentAndEnrollmentTokenCanBeReissuedAndConsumedOnce()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithDatabaseAsync(async name =>
        {
            await using var database = CreateContext(name);
            await database.Database.MigrateAsync(TestContext.Current.CancellationToken);

            var boundaryId = Guid.NewGuid();
            var settings = new CustomerProvisioningSettings
            {
                CustomerReference = "customer-ref",
                InstallationId = "installation-ref",
                CustomerBoundaryId = boundaryId
            };
            database.Tenants.Add(new Tenant
            {
                Name = "Customer Tenant",
                CustomerReference = settings.CustomerReference,
                IsActive = true,
            });
            database.PermissionDefinitions.AddRange(
                new PermissionDefinition { Code = "finance.invoice.create", Name = "Create invoice" },
                new PermissionDefinition { Code = "sales.customer.read", Name = "Read customer" });
            await database.SaveChangesAsync(TestContext.Current.CancellationToken);

            using var vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var acknowledgementKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Provisioning:TrustedVendorKeys:vendor-key-1"] =
                        Convert.ToBase64String(vendorKey.ExportSubjectPublicKeyInfo()),
                    [ConfigurationCustomerProvisioningAcknowledgementTrustStore.SectionPath + ":customer-ack-test-key"] =
                        Convert.ToBase64String(acknowledgementKey.ExportSubjectPublicKeyInfo())
                })
                .Build();
            var verifier = new CustomerProvisioningPackageVerifier(
                new ConfigurationCustomerProvisioningTrustStore(configuration),
                Options.Create(settings),
                TimeProvider.System);
            var signer = new TestAcknowledgementSigner(acknowledgementKey);
            var passwordHasher = new PasswordHashService();
            var service = new CustomerProvisioningApplyService(
                database, verifier, signer,
                new ConfigurationCustomerProvisioningAcknowledgementTrustStore(configuration),
                Options.Create(settings), passwordHasher, TimeProvider.System,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<CustomerProvisioningApplyService>.Instance);

            var now = DateTimeOffset.UtcNow;
            var payload = new CustomerProvisioningPayload(
                3,
                Guid.NewGuid().ToString("D"),
                settings.CustomerReference,
                settings.InstallationId,
                "شرکت راه‌اندازی‌شده",
                "parent",
                "initial-admin",
                new[] { "finance" },
                now.AddMinutes(-1),
                now.AddHours(1),
                "0123456789abcdefghijklmnopqrstuv",
                "سال مالی ۱۴۰۵",
                new DateOnly(2026, 3, 21),
                new DateOnly(2027, 3, 20),
                null,
                "admin@example.test");
            var payloadJson = CustomerProvisioningCanonicalJson.Serialize(payload);
            var signature = vendorKey.SignData(
                Encoding.UTF8.GetBytes(payloadJson),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            var package = new CustomerProvisioningPackage(
                CustomerProvisioningPackageValidator.CurrentFormatVersion,
                "vendor-key-1",
                LicenseAlgorithms.EcdsaP256Sha256,
                payloadJson,
                Convert.ToBase64String(signature));

            var applied = await service.ApplyAsync(package, TestContext.Current.CancellationToken);
            Assert.True(applied.Success);
            Assert.False(applied.Replayed);
            Assert.NotNull(applied.EnrollmentToken);
            Assert.NotNull(applied.Acknowledgement);
            Assert.Equal(43, applied.EnrollmentToken!.Length);

            var company = await database.Companies.SingleAsync(
                item => item.Name == payload.CompanyName, TestContext.Current.CancellationToken);
            Assert.Equal(boundaryId, company.CustomerBoundaryId);
            Assert.True(company.IsActive);
            Assert.Equal(1, await database.FiscalPeriods.CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(1, await database.Users.CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(1, await database.UserCompanyMemberships.CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(1, await database.CompanyRoles.CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(1, await database.CompanyRolePermissions.CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0, await database.CorporateGroupMembers.CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0, await database.OwnershipRelationships.CountAsync(TestContext.Current.CancellationToken));

            var claim = await database.ProvisioningRequestClaims.SingleAsync(
                item => item.RequestId == Guid.Parse(payload.RequestId), TestContext.Current.CancellationToken);
            Assert.Equal(applied.EnrollmentToken is null ? string.Empty : Hash(applied.EnrollmentToken), claim.EnrollmentTokenHash);
            Assert.True(claim.MustChangePassword);
            Assert.Null(claim.EnrollmentConsumedAtUtc);
            Assert.True(claim.EnrollmentExpiresAtUtc <= DateTime.UtcNow.AddMinutes(31));

            var auditJson = await database.SecurityAuditEvents.Select(item => item.DetailsJson)
                .ToListAsync(TestContext.Current.CancellationToken);
            Assert.DoesNotContain(auditJson, value => value?.Contains(applied.EnrollmentToken, StringComparison.Ordinal) == true);

            var payloadHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payloadJson)))
                .ToLowerInvariant();
            Assert.True(CustomerProvisioningAcknowledgementValidator.TryValidateAndVerify(
                applied.Acknowledgement,
                acknowledgementKey.ExportSubjectPublicKeyInfo(),
                payload.RequestId,
                payload.Nonce,
                payloadHash,
                payload.CustomerReference,
                payload.InstallationId,
                DateTimeOffset.UtcNow,
                out var ack,
                out var ackError), ackError);
            Assert.Equal("Applied", ack!.Result);

            // Before the enrollment the initial administrator has no usable session or sign-in, even
            // if a credential were somehow known (defense in depth; the provisioned one is random).
            var pendingAdmin = await database.Users.SingleAsync(
                item => item.Username == payload.InitialAdminUserName, TestContext.Current.CancellationToken);
            Assert.False(await SessionIsValidAsync(database, pendingAdmin.Id, pendingAdmin.Password));

            var authentication = new AuthenticationService(
                database, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
                new Infrastructure.Settings.ApplicationSettings(), passwordHasher);
            pendingAdmin.Password = passwordHasher.Hash("Known-Pending-Password-1");
            var knownPendingHash = pendingAdmin.Password;
            await database.SaveChangesAsync(TestContext.Current.CancellationToken);
            var pendingLogin = await authentication.AuthenticateAsync(
                payload.InitialAdminUserName, "Known-Pending-Password-1", "127.0.0.1");
            Assert.Equal(LoginOutcome.InvalidCredentials, pendingLogin.Outcome);
            Assert.False(await SessionIsValidAsync(database, pendingAdmin.Id, pendingAdmin.Password));

            var reissued = await service.ReissueEnrollmentTokenAsync(
                Guid.Parse(payload.RequestId), "delivery_lost", null, TestContext.Current.CancellationToken);
            Assert.True(reissued.Success);
            Assert.NotNull(reissued.EnrollmentToken);
            Assert.NotEqual(applied.EnrollmentToken, reissued.EnrollmentToken);

            var oldToken = await service.CompleteEnrollmentAsync(
                payload.InitialAdminUserName, applied.EnrollmentToken, "Strong-Passphrase-2026",
                null, TestContext.Current.CancellationToken);
            Assert.False(oldToken.Success);

            var enrolled = await service.CompleteEnrollmentAsync(
                payload.InitialAdminUserName, reissued.EnrollmentToken, "Strong-Passphrase-2026",
                null, TestContext.Current.CancellationToken);
            Assert.True(enrolled.Success);

            var admin = await database.Users.SingleAsync(
                item => item.Username == payload.InitialAdminUserName, TestContext.Current.CancellationToken);
            Assert.Equal(PasswordVerificationOutcome.Success,
                passwordHasher.Verify(admin.Password, "Strong-Passphrase-2026"));
            var consumedClaim = await database.ProvisioningRequestClaims.SingleAsync(
                item => item.RequestId == Guid.Parse(payload.RequestId), TestContext.Current.CancellationToken);
            Assert.False(consumedClaim.MustChangePassword);
            Assert.NotNull(consumedClaim.EnrollmentConsumedAtUtc);

            // After the enrollment the restriction is lifted: sign-in works with the new credential,
            // its session is valid, and a session of the previous credential is not.
            var completedLogin = await authentication.AuthenticateAsync(
                payload.InitialAdminUserName, "Strong-Passphrase-2026", "127.0.0.1");
            Assert.Equal(LoginOutcome.Succeeded, completedLogin.Outcome);
            Assert.True(await SessionIsValidAsync(database, admin.Id, admin.Password));
            Assert.False(await SessionIsValidAsync(database, admin.Id, knownPendingHash));

            var replayed = await service.ApplyAsync(package, TestContext.Current.CancellationToken);
            Assert.True(replayed.Success);
            Assert.True(replayed.Replayed);
            Assert.Null(replayed.EnrollmentToken);
            Assert.Equal(1, await database.Companies.CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(1, await database.Users.CountAsync(TestContext.Current.CancellationToken));
        });
    }

    [Fact]
    public async Task AcknowledgementSigningFailsClosedAndPersistsNothingUnlessTheSignatureVerifiesOffline()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithDatabaseAsync(async name =>
        {
            await using var database = CreateContext(name);
            await database.Database.MigrateAsync(TestContext.Current.CancellationToken);

            var settings = new CustomerProvisioningSettings
            {
                CustomerReference = "customer-ref",
                InstallationId = "installation-ref",
                CustomerBoundaryId = Guid.NewGuid()
            };
            database.Tenants.Add(new Tenant
            {
                Name = "Customer Tenant",
                CustomerReference = settings.CustomerReference,
                IsActive = true,
            });
            database.PermissionDefinitions.Add(
                new PermissionDefinition { Code = "finance.invoice.create", Name = "Create invoice" });
            await database.SaveChangesAsync(TestContext.Current.CancellationToken);

            using var vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var acknowledgementKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var attackerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Provisioning:TrustedVendorKeys:vendor-key-1"] =
                        Convert.ToBase64String(vendorKey.ExportSubjectPublicKeyInfo()),
                    [ConfigurationCustomerProvisioningAcknowledgementTrustStore.SectionPath + ":customer-ack-test-key"] =
                        Convert.ToBase64String(acknowledgementKey.ExportSubjectPublicKeyInfo())
                })
                .Build();
            var verifier = new CustomerProvisioningPackageVerifier(
                new ConfigurationCustomerProvisioningTrustStore(configuration),
                Options.Create(settings),
                TimeProvider.System);

            CustomerProvisioningApplyService ServiceWith(ICustomerProvisioningAcknowledgementSigningProvider signer) =>
                new(database, verifier, signer,
                    new ConfigurationCustomerProvisioningAcknowledgementTrustStore(configuration),
                    Options.Create(settings), new PasswordHashService(), TimeProvider.System,
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<CustomerProvisioningApplyService>.Instance);

            CustomerProvisioningPackage NewPackage(string companyType, string? parentReference, string adminName)
            {
                var now = DateTimeOffset.UtcNow;
                var payload = new CustomerProvisioningPayload(
                    3,
                    Guid.NewGuid().ToString("D"),
                    settings.CustomerReference,
                    settings.InstallationId,
                    "شرکت آزمایشی " + adminName,
                    companyType,
                    adminName,
                    new[] { "finance" },
                    now.AddMinutes(-1),
                    now.AddHours(1),
                    Guid.NewGuid().ToString("N"),
                    "سال مالی ۱۴۰۵",
                    new DateOnly(2026, 3, 21),
                    new DateOnly(2027, 3, 20),
                    parentReference,
                    adminName + "@example.test");
                var json = CustomerProvisioningCanonicalJson.Serialize(payload);
                var signature = vendorKey.SignData(
                    Encoding.UTF8.GetBytes(json),
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                return new CustomerProvisioningPackage(
                    CustomerProvisioningPackageValidator.CurrentFormatVersion,
                    "vendor-key-1",
                    LicenseAlgorithms.EcdsaP256Sha256,
                    json,
                    Convert.ToBase64String(signature));
            }

            async Task AssertNothingPersistedAsync()
            {
                Assert.Equal(0, await database.Companies.CountAsync(TestContext.Current.CancellationToken));
                Assert.Equal(0, await database.Users.CountAsync(TestContext.Current.CancellationToken));
                Assert.Equal(0, await database.ProvisioningRequestClaims.CountAsync(TestContext.Current.CancellationToken));
                Assert.Equal(0, await database.SecurityAuditEvents.CountAsync(
                    item => item.EventType == "ProvisioningApplied" || item.EventType == "ProvisioningRejected",
                    TestContext.Current.CancellationToken));
            }

            var failingCases = new (string Name, ICustomerProvisioningAcknowledgementSigningProvider Signer, string ExpectedError)[]
            {
                ("unavailable", new UnavailableCustomerProvisioningAcknowledgementSigningProvider(),
                    "provisioning_acknowledgement_signer_unavailable"),
                ("throws", new ThrowingAcknowledgementSigner(),
                    "provisioning_acknowledgement_signer_unavailable"),
                ("garbage", new GarbageSignatureAcknowledgementSigner(),
                    "provisioning_acknowledgement_signature_invalid"),
                ("wrongkey", new TestAcknowledgementSigner(attackerKey),
                    "provisioning_acknowledgement_signature_invalid"),
                ("untrustedkid", new TestAcknowledgementSigner(acknowledgementKey, "unknown-ack-key"),
                    "provisioning_acknowledgement_signer_key_untrusted"),
            };

            foreach (var (caseName, signer, expectedError) in failingCases)
            {
                var service = ServiceWith(signer);

                var applied = await service.ApplyAsync(
                    NewPackage("independent", null, "admin-" + caseName), TestContext.Current.CancellationToken);
                Assert.False(applied.Success);
                Assert.Equal(expectedError, applied.ErrorCode);
                Assert.Null(applied.Acknowledgement);
                Assert.Null(applied.EnrollmentToken);
                await AssertNothingPersistedAsync();

                // The business-rejection path signs too: an unverifiable signature must not be stored there either.
                var rejected = await service.ApplyAsync(
                    NewPackage("subsidiary", Guid.NewGuid().ToString("D"), "rej-" + caseName),
                    TestContext.Current.CancellationToken);
                Assert.False(rejected.Success);
                Assert.Equal(expectedError, rejected.ErrorCode);
                Assert.Null(rejected.Acknowledgement);
                await AssertNothingPersistedAsync();
            }

            // Control: the same package applies once a provider returns a signature that verifies offline.
            var good = await ServiceWith(new TestAcknowledgementSigner(acknowledgementKey)).ApplyAsync(
                NewPackage("independent", null, "admin-good"), TestContext.Current.CancellationToken);
            Assert.True(good.Success);
            Assert.NotNull(good.Acknowledgement);
            Assert.Equal(1, await database.Companies.CountAsync(TestContext.Current.CancellationToken));
        });
    }

    [Fact]
    public async Task DuplicateInitialAdmin_IsRejectedDeterministically_WithoutCreatingASecondAdmin()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithDatabaseAsync(async name =>
        {
            await using var database = CreateContext(name);
            await database.Database.MigrateAsync(TestContext.Current.CancellationToken);

            var settings = new CustomerProvisioningSettings
            {
                CustomerReference = "customer-ref",
                InstallationId = "installation-ref",
                CustomerBoundaryId = Guid.NewGuid()
            };
            database.Tenants.Add(new Tenant
            {
                Name = "Customer Tenant",
                CustomerReference = settings.CustomerReference,
                IsActive = true,
            });
            database.PermissionDefinitions.Add(
                new PermissionDefinition { Code = "finance.invoice.create", Name = "Create invoice" });
            await database.SaveChangesAsync(TestContext.Current.CancellationToken);

            using var vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var acknowledgementKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Provisioning:TrustedVendorKeys:vendor-key-1"] =
                        Convert.ToBase64String(vendorKey.ExportSubjectPublicKeyInfo()),
                    [ConfigurationCustomerProvisioningAcknowledgementTrustStore.SectionPath + ":customer-ack-test-key"] =
                        Convert.ToBase64String(acknowledgementKey.ExportSubjectPublicKeyInfo())
                })
                .Build();
            var verifier = new CustomerProvisioningPackageVerifier(
                new ConfigurationCustomerProvisioningTrustStore(configuration),
                Options.Create(settings),
                TimeProvider.System);
            var service = new CustomerProvisioningApplyService(
                database, verifier, new TestAcknowledgementSigner(acknowledgementKey),
                new ConfigurationCustomerProvisioningAcknowledgementTrustStore(configuration),
                Options.Create(settings), new PasswordHashService(), TimeProvider.System,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<CustomerProvisioningApplyService>.Instance);

            (CustomerProvisioningPackage Package, CustomerProvisioningPayload Payload) NewPackage(
                string companyName, string adminName, string adminEmail)
            {
                var now = DateTimeOffset.UtcNow;
                var payload = new CustomerProvisioningPayload(
                    3,
                    Guid.NewGuid().ToString("D"),
                    settings.CustomerReference,
                    settings.InstallationId,
                    companyName,
                    "independent",
                    adminName,
                    new[] { "finance" },
                    now.AddMinutes(-1),
                    now.AddHours(1),
                    Guid.NewGuid().ToString("N"),
                    "سال مالی ۱۴۰۵",
                    new DateOnly(2026, 3, 21),
                    new DateOnly(2027, 3, 20),
                    null,
                    adminEmail);
                var json = CustomerProvisioningCanonicalJson.Serialize(payload);
                var signature = vendorKey.SignData(
                    Encoding.UTF8.GetBytes(json),
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                return (
                    new CustomerProvisioningPackage(
                        CustomerProvisioningPackageValidator.CurrentFormatVersion,
                        "vendor-key-1",
                        LicenseAlgorithms.EcdsaP256Sha256,
                        json,
                        Convert.ToBase64String(signature)),
                    payload);
            }

            // The first valid provisioning creates the company and its initial administrator.
            var first = await service.ApplyAsync(
                NewPackage("شرکت اول", "initial-admin", "initial-admin@example.test").Package,
                TestContext.Current.CancellationToken);
            Assert.True(first.Success);
            Assert.False(first.Replayed);
            Assert.NotNull(first.EnrollmentToken);
            Assert.Equal(1, await database.Companies.CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(1, await database.Users.CountAsync(TestContext.Current.CancellationToken));

            // A second valid package reusing the same administrator username (with a different
            // e-mail, isolating the username conflict) is rejected with a stable, non-sensitive
            // code: no second administrator, company, membership or claim.
            var duplicate = NewPackage("شرکت دوم", "initial-admin", "other-admin@example.test");
            var rejected = await service.ApplyAsync(duplicate.Package, TestContext.Current.CancellationToken);
            Assert.False(rejected.Success);
            Assert.False(rejected.Replayed);
            Assert.Equal("provisioning_initial_admin_conflict", rejected.ErrorCode);
            Assert.Null(rejected.EnrollmentToken);
            Assert.NotNull(rejected.Acknowledgement);

            Assert.Equal(1, await database.Companies.CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(1, await database.Users.CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(1, await database.ProvisioningRequestClaims.CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(1, await database.UserCompanyMemberships.CountAsync(TestContext.Current.CancellationToken));

            // The stored rejection is signed and verifies offline against the trusted key.
            var duplicatePayloadHash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(duplicate.Package.PayloadJson))).ToLowerInvariant();
            Assert.True(CustomerProvisioningAcknowledgementValidator.TryValidateAndVerify(
                rejected.Acknowledgement,
                acknowledgementKey.ExportSubjectPublicKeyInfo(),
                duplicate.Payload.RequestId,
                duplicate.Payload.Nonce,
                duplicatePayloadHash,
                duplicate.Payload.CustomerReference,
                duplicate.Payload.InstallationId,
                DateTimeOffset.UtcNow,
                out var ack,
                out var ackError), ackError);
            Assert.Equal("Rejected", ack!.Result);
            Assert.Equal("provisioning_initial_admin_conflict", ack.ErrorCode);

            // Replaying the exact rejected package is idempotent: the stored rejection comes back
            // verbatim and still creates nothing.
            var replayed = await service.ApplyAsync(duplicate.Package, TestContext.Current.CancellationToken);
            Assert.False(replayed.Success);
            Assert.True(replayed.Replayed);
            Assert.Equal("provisioning_request_rejected", replayed.ErrorCode);
            Assert.Null(replayed.EnrollmentToken);
            Assert.Equal(1, await database.Companies.CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(1, await database.Users.CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(1, await database.ProvisioningRequestClaims.CountAsync(TestContext.Current.CancellationToken));

            // The original enrollment token stays usable and never appears in any audit JSON.
            var auditJson = await database.SecurityAuditEvents.Select(item => item.DetailsJson)
                .ToListAsync(TestContext.Current.CancellationToken);
            Assert.DoesNotContain(auditJson,
                value => value?.Contains(first.EnrollmentToken!, StringComparison.Ordinal) == true);
        });
    }

    private static async Task<bool> SessionIsValidAsync(
        Data.DatabaseContext database, Guid userId, string storedCredential)
    {
        // D-069: every validated session needs its server-side session row; the helper
        // seeds one so the test keeps exercising the credential/account semantics.
        var sessionId = Guid.NewGuid();
        database.UserSessions.Add(new Domain.UserSession
        {
            Id = sessionId,
            UserId = userId,
            CreatedAtUtc = DateTime.UtcNow,
            LastSeenAtUtc = DateTime.UtcNow,
        });
        await database.SaveChangesAsync(TestContext.Current.CancellationToken);

        using var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection()
            .AddSingleton(database)
            .BuildServiceProvider();
        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [
                new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, userId.ToString()),
                new System.Security.Claims.Claim(
                    Infrastructure.Tenancy.CompanyAccessService.AccountKindClaimType,
                    Infrastructure.Tenancy.CompanyAccessService.UserAccountKind),
                new System.Security.Claims.Claim(
                    Infrastructure.Tenancy.WorkContextCookie.SessionIdClaimType,
                    sessionId.ToString()),
                new System.Security.Claims.Claim(
                    SessionValidator.CredentialStampClaimType,
                    SessionValidator.ComputeCredentialStamp(storedCredential)),
            ],
            "Cookies"));
        return await SessionValidator.IsSessionValidAsync(
            principal, services, TestContext.Current.CancellationToken);
    }

    private sealed class TestAcknowledgementSigner(ECDsa key, string keyId = "customer-ack-test-key")
        : ICustomerProvisioningAcknowledgementSigningProvider
    {
        public Task<CustomerProvisioningAcknowledgementSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalAcknowledgementUtf8,
            CancellationToken cancellationToken)
        {
            var signature = key.SignData(
                canonicalAcknowledgementUtf8.Span,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return Task.FromResult(new CustomerProvisioningAcknowledgementSigningResult(
                true, keyId, Convert.ToBase64String(signature), null));
        }
    }

    private sealed class ThrowingAcknowledgementSigner : ICustomerProvisioningAcknowledgementSigningProvider
    {
        public Task<CustomerProvisioningAcknowledgementSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalAcknowledgementUtf8,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("provider secret detail must never be logged or returned");
    }

    private sealed class GarbageSignatureAcknowledgementSigner : ICustomerProvisioningAcknowledgementSigningProvider
    {
        public Task<CustomerProvisioningAcknowledgementSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalAcknowledgementUtf8,
            CancellationToken cancellationToken) =>
            Task.FromResult(new CustomerProvisioningAcknowledgementSigningResult(
                true, "customer-ack-test-key", Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)), null));
    }

    private static ProvisioningRequestClaim NewClaim(
        Guid requestId,
        string nonceHash,
        Guid companyId,
        Guid fiscalPeriodId,
        string? enrollmentTokenHash = null,
        Guid? parentCompanyId = null)
    {
        var now = DateTime.UtcNow;
        return new ProvisioningRequestClaim
        {
            RequestId = requestId,
            NonceHash = nonceHash,
            PayloadSha256 = Hash("payload-" + requestId.ToString("N")),
            CompanyType = parentCompanyId is null ? "independent" : "subsidiary",
            ParentCompanyId = parentCompanyId,
            SubsystemsJson = "[\"finance\"]",
            CustomerReference = "customer-test",
            InstallationId = "installation-test",
            CompanyId = companyId,
            FiscalPeriodId = fiscalPeriodId,
            AdminUserId = Guid.NewGuid(),
            EnrollmentTokenHash = enrollmentTokenHash ?? Hash("token-" + requestId.ToString("N")),
            EnrollmentExpiresAtUtc = now.AddHours(1),
            AppliedAtUtc = now,
            MustChangePassword = true,
        };
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
