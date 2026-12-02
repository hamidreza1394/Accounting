using System.Security.Cryptography;
using System.Text;
using Data;
using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Provisioning;
using Infrastructure.Security;
using Infrastructure.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// Live SQL Server verification for the Core Tenant 3-step migration chain
/// (<c>20261202010000_CreateTenants</c>, <c>20261202020000_RenameCoreLegacyTenantColumns</c>,
/// <c>20261202030000_AddCoreTenantOwnership</c>), filtered <c>Users</c> uniqueness (D-118),
/// <see cref="TenantManifestBackfillService"/> (D-092), and <see cref="CustomerProvisioningApplyService"/>
/// <c>CustomerReference -&gt; Tenant</c> fail-closed &amp; multi-tenant enrollment behavior (D-089).
/// </summary>
public sealed class CoreTenantMigrationSqlServerTests
{
    private const string PreTenantMigration = "20261116070805_AddCompanySetupRecords";
    private const string CreateTenantsMigration = "20261202010000_CreateTenants";
    private const string RenameColumnsMigration = "20261202020000_RenameCoreLegacyTenantColumns";
    private const string AddTenantOwnershipMigration = "20261202030000_AddCoreTenantOwnership";
    private const string AddCompanyModuleActivationsMigration = "20261202040000_AddCompanyModuleActivations";

    private static bool SqlServerAvailable()
    {
        if (IntegrationDatabase.UsesSqlServer)
        {
            return true;
        }

        if (Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
        {
            throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");
        }

        return false;
    }

    private static string ConnectionFor(string databaseName) =>
        new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString)
        {
            InitialCatalog = databaseName,
        }.ConnectionString;

    private static DatabaseContext CreateContext(string databaseName) =>
        new(new DbContextOptionsBuilder<DatabaseContext>()
            .UseSqlServer(ConnectionFor(databaseName), sql => sql.MigrationsAssembly(typeof(DatabaseContext).Assembly.FullName))
            .Options);

    private static async Task WithDisposableDatabaseAsync(Func<string, Task> body)
    {
        TenantMigrationSqlServerValidationTests.Target.Validate(IntegrationDatabase.SqlServerConnectionString!);
        var databaseName = "FaranouTests_CoreTenant_" + Guid.NewGuid().ToString("N")[..12];

        var masterBuilder = new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString)
        {
            InitialCatalog = "master",
        };
        await using (var master = new SqlConnection(masterBuilder.ConnectionString))
        {
            await master.OpenAsync(TestContext.Current.CancellationToken);
            await using var create = new SqlCommand($"CREATE DATABASE [{databaseName}];", master);
            await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        try
        {
            await body(databaseName);
        }
        finally
        {
            await using var master = new SqlConnection(masterBuilder.ConnectionString);
            await master.OpenAsync(TestContext.Current.CancellationToken);
            await using var drop = new SqlCommand(
                "IF DB_ID(@name) IS NOT NULL BEGIN " +
                "DECLARE @sql nvarchar(max) = N'ALTER DATABASE ' + QUOTENAME(@name) + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE ' + QUOTENAME(@name); " +
                "EXEC (@sql) END",
                master);
            drop.Parameters.AddWithValue("@name", databaseName);
            await drop.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }
    }

    private static async Task<Dictionary<string, int>> ReadPinnedConstraintObjectIdsAsync(string databaseName)
    {
        const string sql = @"
SELECT name, object_id FROM sys.key_constraints
WHERE name IN (
    'AK_CompanyRoles_Id_TenantId',
    'AK_FiscalPeriods_Id_TenantId',
    'AK_CompanyEmployees_Id_TenantId',
    'AK_CompanyOrganizationalUnits_Id_TenantId',
    'AK_CompanyPositions_Id_TenantId',
    'AK_UserCompanyMemberships_Id_TenantId'
)
UNION ALL
SELECT name, object_id FROM sys.foreign_keys
WHERE name IN (
    'FK_CompanyRoles_Companies_TenantId',
    'FK_FiscalPeriods_Companies_TenantId',
    'FK_UserCompanyMemberships_Companies_TenantId',
    'FK_UserCompanyMemberships_CompanyRoles_RoleId_TenantId',
    'FK_CompanyMembershipRequests_Companies_DestinationTenantId',
    'FK_ConsolidationRunCompanies_FiscalPeriods_FiscalPeriodId_CompanyId',
    'FK_ProvisioningRequestClaims_FiscalPeriods_FiscalPeriodId_CompanyId'
);";

        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        await using var conn = new SqlConnection(ConnectionFor(databaseName));
        await conn.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd = new SqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            result[reader.GetString(0)] = reader.GetInt32(1);
        }

        return result;
    }

    [Fact]
    public async Task LiveCoreMigrations_PreservePinnedConstraintsAcrossRename_SupportUpDown_AndBackfillOnSqlServer()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithDisposableDatabaseAsync(async databaseName =>
        {
            var companyId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            var roleId = Guid.NewGuid();
            var periodId = Guid.NewGuid();
            var auditId = Guid.NewGuid();

            await using (var context = CreateContext(databaseName))
            {
                var migrator = context.GetInfrastructure().GetRequiredService<IMigrator>();
                await migrator.MigrateAsync(PreTenantMigration, TestContext.Current.CancellationToken);
            }

            // Seed pre-migration rows using the legacy TenantId / DestinationTenantId schema.
            await using (var conn = new SqlConnection(ConnectionFor(databaseName)))
            {
                await conn.OpenAsync(TestContext.Current.CancellationToken);
                await using var cmd = new SqlCommand(@"
INSERT INTO Companies (Id, Ordering, InsertDateTime, Name, IsActive)
VALUES (@companyId, 1, SYSUTCDATETIME(), N'Pre-Migration Co', 1);

INSERT INTO Users (Id, Ordering, InsertDateTime, UpdateDateTime, Username, EmailAddress, EmailAddressVerificationKey, IsActive, IsEmailAddressVerified, IsCellPhoneNumberVerified, IsProfilePublic, IsProgrammer, IsSystemic, IsUndeletable, IsVisibleInContactUsPage)
VALUES (@userId, 1, SYSUTCDATETIME(), SYSUTCDATETIME(), N'legacy-user', 'legacy-user@example.test', NEWID(), 1, 0, 0, 0, 0, 0, 0, 0);

INSERT INTO CompanyRoles (Id, Ordering, InsertDateTime, TenantId, Code, Name, IsSystemRole, IsActive)
VALUES (@roleId, 1, SYSUTCDATETIME(), @companyId, 'ADMIN', N'مدیر', 1, 1);

INSERT INTO UserCompanyMemberships (Id, Ordering, InsertDateTime, UserId, TenantId, RoleId, IsActive, CreatedAtUtc)
VALUES (NEWID(), 1, SYSUTCDATETIME(), @userId, @companyId, @roleId, 1, SYSUTCDATETIME());

INSERT INTO FiscalPeriods (Id, Ordering, InsertDateTime, TenantId, Title, StartDate, EndDate, Status)
VALUES (@periodId, 1, SYSUTCDATETIME(), @companyId, N'سال ۱۴۰۵', '2026-03-21', '2027-03-20', 1);

INSERT INTO SecurityAuditEvents (Id, Ordering, InsertDateTime, UserId, TenantId, EventType, OccurredAtUtc)
VALUES (@auditId, 1, SYSUTCDATETIME(), @userId, @companyId, 'PreMigrationEvent', SYSUTCDATETIME());
", conn);
                cmd.Parameters.AddWithValue("@companyId", companyId);
                cmd.Parameters.AddWithValue("@userId", userId);
                cmd.Parameters.AddWithValue("@roleId", roleId);
                cmd.Parameters.AddWithValue("@periodId", periodId);
                cmd.Parameters.AddWithValue("@auditId", auditId);
                await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }

            var beforeRenameIds = await ReadPinnedConstraintObjectIdsAsync(databaseName);
            Assert.Equal(13, beforeRenameIds.Count);

            await using (var context = CreateContext(databaseName))
            {
                var migrator = context.GetInfrastructure().GetRequiredService<IMigrator>();
                await migrator.MigrateAsync(CreateTenantsMigration, TestContext.Current.CancellationToken);
                await migrator.MigrateAsync(RenameColumnsMigration, TestContext.Current.CancellationToken);

                // sp_rename preserves every pinned AK and FK object_id without dropping/recreating constraints.
                var afterRenameIds = await ReadPinnedConstraintObjectIdsAsync(databaseName);
                Assert.Equal(beforeRenameIds, afterRenameIds);

                await migrator.MigrateAsync(AddTenantOwnershipMigration, TestContext.Current.CancellationToken);

                // Verify Down and Up reversibility before any Tenant rows exist.
                await migrator.MigrateAsync(PreTenantMigration, TestContext.Current.CancellationToken);
                await migrator.MigrateAsync(AddTenantOwnershipMigration, TestContext.Current.CancellationToken);
                await migrator.MigrateAsync(AddCompanyModuleActivationsMigration, TestContext.Current.CancellationToken);
            }

            // Verify live SQL Server manifest backfill (Serializable transaction + sp_getapplock + BeginAuditTenantBackfillScope + D-092 digest/approver gates).
            var tenantId = Guid.NewGuid();
            var baseManifest = new TenantBackfillManifest(
            [
                new TenantBackfillManifestEntry(tenantId, "Migrated Customer", "cust-migrated", "migrated.example.test", [companyId]),
            ]);
            var expectedSha256 = TenantManifestBackfillService.ComputeManifestSha256(baseManifest);
            var appSettings = new Infrastructure.Settings.ApplicationSettings
            {
                MasterUsername = "infra-master",
                MasterPassword = new PasswordHashService().Hash("Infra-Master-Strong-2026!"),
            };

            await using (var backfillContext = CreateContext(databaseName))
            {
                var backfill = new TenantManifestBackfillService(backfillContext, TimeProvider.System, appSettings);
                var dryRun = await backfill.ExecuteAsync(baseManifest, apply: false, TestContext.Current.CancellationToken);
                Assert.True(dryRun.Succeeded);
                Assert.Equal(0, await backfillContext.Tenants.CountAsync(TestContext.Current.CancellationToken));

                var missingDigest = await backfill.ExecuteAsync(
                    baseManifest with { ApprovedBy = "infra-master" },
                    apply: true,
                    TestContext.Current.CancellationToken);
                Assert.False(missingDigest.Succeeded);
                Assert.Equal("manifest_digest_required", missingDigest.ErrorCode);

                var unverifiedApprover = await backfill.ExecuteAsync(
                    baseManifest with { ApprovedBy = "ops-lead@faranou.test", ExpectedSha256 = expectedSha256 },
                    apply: true,
                    TestContext.Current.CancellationToken);
                Assert.False(unverifiedApprover.Succeeded);
                Assert.Equal("manifest_approver_unverified", unverifiedApprover.ErrorCode);

                var applied = await backfill.ExecuteAsync(
                    baseManifest with { ApprovedBy = "infra-master", ExpectedSha256 = expectedSha256 },
                    apply: true,
                    TestContext.Current.CancellationToken);
                Assert.True(applied.Succeeded, applied.ErrorMessage);
            }

            await using (var verifyContext = CreateContext(databaseName))
            {
                Assert.Equal(tenantId, (await verifyContext.Companies.SingleAsync(TestContext.Current.CancellationToken)).TenantId);
                Assert.Equal(tenantId, (await verifyContext.Users.SingleAsync(TestContext.Current.CancellationToken)).TenantId);
                Assert.Equal(tenantId, (await verifyContext.CompanyRoles.SingleAsync(TestContext.Current.CancellationToken)).TenantId);
                Assert.Equal(tenantId, (await verifyContext.FiscalPeriods.SingleAsync(TestContext.Current.CancellationToken)).TenantId);
                Assert.Equal(tenantId, (await verifyContext.SecurityAuditEvents.SingleAsync(e => e.Id == auditId, TestContext.Current.CancellationToken)).TenantId);
            }
        });
    }

    [Fact]
    public async Task UsersFilteredUniqueIndexes_AllowSameUsernameAcrossDistinctTenants_AndRejectDuplicatesWithinSameScope()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithDisposableDatabaseAsync(async databaseName =>
        {
            await using var context = CreateContext(databaseName);
            await context.Database.MigrateAsync(TestContext.Current.CancellationToken);

            var tenantA = new Tenant { Name = "Tenant A", CustomerReference = "ref-a" };
            var tenantB = new Tenant { Name = "Tenant B", CustomerReference = "ref-b" };
            context.Tenants.AddRange(tenantA, tenantB);
            context.Users.AddRange(
                new User("admin-a@example.test") { Username = "admin", TenantId = tenantA.Id, IsActive = true },
                new User("admin-b@example.test") { Username = "admin", TenantId = tenantB.Id, IsActive = true },
                new User("admin-null@example.test") { Username = "admin", TenantId = null, IsActive = true });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);

            // Duplicate inside Tenant A is rejected by IX_Users_TenantId_Username.
            await using (var dupTenant = CreateContext(databaseName))
            {
                dupTenant.Users.Add(new User("dup-a@example.test") { Username = "admin", TenantId = tenantA.Id, IsActive = true });
                await Assert.ThrowsAsync<DbUpdateException>(() => dupTenant.SaveChangesAsync(TestContext.Current.CancellationToken));
            }

            // Duplicate tenantless username is rejected by IX_Users_Username.
            await using (var dupNull = CreateContext(databaseName))
            {
                dupNull.Users.Add(new User("dup-null@example.test") { Username = "admin", TenantId = null, IsActive = true });
                await Assert.ThrowsAsync<DbUpdateException>(() => dupNull.SaveChangesAsync(TestContext.Current.CancellationToken));
            }
        });
    }

    [Fact]
    public async Task Provisioning_FailsClosedWhenCustomerReferenceHasNoRegisteredTenant_AndSupportsMultiTenantSharedMode()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithDisposableDatabaseAsync(async databaseName =>
        {
            using var vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var ackKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

            var settings = new CustomerProvisioningSettings
            {
                AllowAnyCustomerReference = true,
                InstallationId = "shared-install-01",
                CustomerBoundaryId = Guid.Empty,
            };
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Provisioning:TrustedVendorKeys:vendor-key-1"] =
                        Convert.ToBase64String(vendorKey.ExportSubjectPublicKeyInfo()),
                    [ConfigurationCustomerProvisioningAcknowledgementTrustStore.SectionPath + ":ack-key-1"] =
                        Convert.ToBase64String(ackKey.ExportSubjectPublicKeyInfo()),
                })
                .Build();

            CustomerProvisioningPackage BuildPackage(string customerRef, string companyName, string adminUser, string adminEmail)
            {
                var now = DateTimeOffset.UtcNow;
                var payload = new CustomerProvisioningPayload(
                    3,
                    Guid.NewGuid().ToString("D"),
                    customerRef,
                    settings.InstallationId,
                    companyName,
                    "independent",
                    adminUser,
                    ["finance"],
                    now.AddMinutes(-1),
                    now.AddHours(1),
                    Guid.NewGuid().ToString("N"),
                    "سال مالی ۱۴۰۵",
                    new DateOnly(2026, 3, 21),
                    new DateOnly(2027, 3, 20),
                    null,
                    adminEmail);
                var json = CustomerProvisioningCanonicalJson.Serialize(payload);
                var sig = vendorKey.SignData(
                    Encoding.UTF8.GetBytes(json),
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                return new CustomerProvisioningPackage(
                    CustomerProvisioningPackageValidator.CurrentFormatVersion,
                    "vendor-key-1",
                    LicenseAlgorithms.EcdsaP256Sha256,
                    json,
                    Convert.ToBase64String(sig));
            }

            CustomerProvisioningApplyService CreateApplyService(DatabaseContext db) =>
                new(
                    db,
                    new CustomerProvisioningPackageVerifier(
                        new ConfigurationCustomerProvisioningTrustStore(config),
                        Options.Create(settings),
                        TimeProvider.System),
                    new LocalAckSigner(ackKey),
                    new ConfigurationCustomerProvisioningAcknowledgementTrustStore(config),
                    Options.Create(settings),
                    new PasswordHashService(),
                    TimeProvider.System,
                    NullLogger<CustomerProvisioningApplyService>.Instance);

            await using (var setup = CreateContext(databaseName))
            {
                await setup.Database.MigrateAsync(TestContext.Current.CancellationToken);
                setup.PermissionDefinitions.Add(new PermissionDefinition { Code = "finance.invoice.create", Name = "Create invoice" });
                await setup.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            // 1. D-089: Unregistered CustomerReference fails closed without auto-creating Tenant or Company.
            await using (var unregisteredDb = CreateContext(databaseName))
            {
                var unregResult = await CreateApplyService(unregisteredDb).ApplyAsync(
                    BuildPackage("unregistered-customer", "Unregistered Co", "admin", "unreg@example.test"),
                    TestContext.Current.CancellationToken);
                Assert.False(unregResult.Success);
                Assert.Equal("provisioning_tenant_not_found", unregResult.ErrorCode);
                Assert.Equal(0, await unregisteredDb.Tenants.CountAsync(TestContext.Current.CancellationToken));
                Assert.Equal(0, await unregisteredDb.Companies.CountAsync(TestContext.Current.CancellationToken));
            }

            // 2. Register two distinct Tenants and provision both with the SAME InitialAdminUserName ("admin").
            var tenantAlpha = new Tenant { Name = "Alpha", CustomerReference = "cust-alpha", CanonicalHost = "alpha.example.test" };
            var tenantBeta = new Tenant { Name = "Beta", CustomerReference = "cust-beta", CanonicalHost = "beta.example.test" };
            await using (var regDb = CreateContext(databaseName))
            {
                regDb.Tenants.AddRange(tenantAlpha, tenantBeta);
                await regDb.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            string tokenAlpha;
            string tokenBeta;
            await using (var applyAlphaDb = CreateContext(databaseName))
            {
                var resAlpha = await CreateApplyService(applyAlphaDb).ApplyAsync(
                    BuildPackage("cust-alpha", "Alpha Co", "admin", "admin@alpha.example.test"),
                    TestContext.Current.CancellationToken);
                Assert.True(resAlpha.Success, resAlpha.ErrorCode);
                tokenAlpha = resAlpha.EnrollmentToken!;
            }

            await using (var applyBetaDb = CreateContext(databaseName))
            {
                var resBeta = await CreateApplyService(applyBetaDb).ApplyAsync(
                    BuildPackage("cust-beta", "Beta Co", "admin", "admin@beta.example.test"),
                    TestContext.Current.CancellationToken);
                Assert.True(resBeta.Success, resBeta.ErrorCode);
                tokenBeta = resBeta.EnrollmentToken!;
            }

            // Tenant-resolved enrollment rejects cross-tenant token usage, and shared-username wrong tokens are audited & rate-limited.
            await using (var crossTenantEnrollDb = CreateContext(databaseName))
            {
                var hostResolver = new TrustedTenantResolver(
                    crossTenantEnrollDb,
                    Options.Create(new TenantResolutionSettings
                    {
                        ResolveFromRequestHost = true,
                        RequireTenantResolution = true,
                        TrustedHosts = ["*.example.test"],
                    }));
                var alphaHttp = new Microsoft.AspNetCore.Http.DefaultHttpContext();
                alphaHttp.Request.Host = new Microsoft.AspNetCore.Http.HostString("alpha.example.test");
                var alphaScopedService = new CustomerProvisioningApplyService(
                    crossTenantEnrollDb,
                    new CustomerProvisioningPackageVerifier(
                        new ConfigurationCustomerProvisioningTrustStore(config),
                        Options.Create(settings),
                        TimeProvider.System),
                    new LocalAckSigner(ackKey),
                    new ConfigurationCustomerProvisioningAcknowledgementTrustStore(config),
                    Options.Create(settings),
                    new PasswordHashService(),
                    TimeProvider.System,
                    NullLogger<CustomerProvisioningApplyService>.Instance,
                    hostResolver,
                    new StaticHttpContextAccessor(alphaHttp));

                // Beta's valid token cannot complete Alpha's enrollment on alpha.example.test.
                var crossAttempt = await alphaScopedService.CompleteEnrollmentAsync(
                    "admin", tokenBeta, "Beta-Strong-Pass-2026!", "127.0.0.1", TestContext.Current.CancellationToken);
                Assert.False(crossAttempt.Success);
                Assert.Equal("enrollment_invalid", crossAttempt.ErrorCode);
            }

            // Both "admin" accounts complete enrollment independently via their token binding,
            // and Alpha Co and Beta Co receive distinct non-empty CustomerBoundaryIds!
            await using (var enrollDb = CreateContext(databaseName))
            {
                var service = CreateApplyService(enrollDb);
                var eAlpha = await service.CompleteEnrollmentAsync(
                    "admin", tokenAlpha, "Alpha-Strong-Pass-2026!", "127.0.0.1", TestContext.Current.CancellationToken);
                var eBeta = await service.CompleteEnrollmentAsync(
                    "admin", tokenBeta, "Beta-Strong-Pass-2026!", "127.0.0.1", TestContext.Current.CancellationToken);
                Assert.True(eAlpha.Success, eAlpha.ErrorCode);
                Assert.True(eBeta.Success, eBeta.ErrorCode);

                var companies = await enrollDb.Companies.ToListAsync(TestContext.Current.CancellationToken);
                Assert.Equal(2, companies.Count);
                var alphaCo = Assert.Single(companies, c => c.Name == "Alpha Co" && c.TenantId == tenantAlpha.Id);
                var betaCo = Assert.Single(companies, c => c.Name == "Beta Co" && c.TenantId == tenantBeta.Id);
                Assert.NotNull(alphaCo.CustomerBoundaryId);
                Assert.NotNull(betaCo.CustomerBoundaryId);
                Assert.NotEqual(Guid.Empty, alphaCo.CustomerBoundaryId!.Value);
                Assert.NotEqual(Guid.Empty, betaCo.CustomerBoundaryId!.Value);
                Assert.NotEqual(alphaCo.CustomerBoundaryId, betaCo.CustomerBoundaryId);
            }

            // Shared-username enrollment brute-force attempts (without HttpContext) are audited and rate-limited after 5 failures.
            await using (var rateLimitApplyAlpha = CreateContext(databaseName))
            {
                var r1 = await CreateApplyService(rateLimitApplyAlpha).ApplyAsync(
                    BuildPackage("cust-alpha", "Alpha Ops Co", "ops-shared", "ops@alpha.example.test"),
                    TestContext.Current.CancellationToken);
                Assert.True(r1.Success, r1.ErrorCode);
                var alphaOpsCo = await rateLimitApplyAlpha.Companies.SingleAsync(
                    c => c.Name == "Alpha Ops Co", TestContext.Current.CancellationToken);
                var alphaRootCo = await rateLimitApplyAlpha.Companies.SingleAsync(
                    c => c.Name == "Alpha Co", TestContext.Current.CancellationToken);
                // Second company of the same customer reuses that customer's CustomerBoundaryId!
                Assert.Equal(alphaRootCo.CustomerBoundaryId, alphaOpsCo.CustomerBoundaryId);
            }

            string validBetaOpsToken;
            await using (var rateLimitApplyBeta = CreateContext(databaseName))
            {
                var r2 = await CreateApplyService(rateLimitApplyBeta).ApplyAsync(
                    BuildPackage("cust-beta", "Beta Ops Co", "ops-shared", "ops@beta.example.test"),
                    TestContext.Current.CancellationToken);
                Assert.True(r2.Success, r2.ErrorCode);
                validBetaOpsToken = r2.EnrollmentToken!;
            }

            var wrongToken = new string('A', 43);
            for (var attempt = 0; attempt < 5; attempt++)
            {
                await using var failDb = CreateContext(databaseName);
                var failAttempt = await CreateApplyService(failDb).CompleteEnrollmentAsync(
                    "ops-shared", wrongToken, "Wrong-Token-Strong-2026!", "127.0.0.1", TestContext.Current.CancellationToken);
                Assert.False(failAttempt.Success);
                Assert.Equal("enrollment_invalid", failAttempt.ErrorCode);
            }

            await using (var sixthDb = CreateContext(databaseName))
            {
                var rateLimitedWrong = await CreateApplyService(sixthDb).CompleteEnrollmentAsync(
                    "ops-shared", wrongToken, "Wrong-Token-Strong-2026!", "127.0.0.1", TestContext.Current.CancellationToken);
                Assert.False(rateLimitedWrong.Success);
                Assert.Equal("enrollment_rate_limited", rateLimitedWrong.ErrorCode);

                var rateLimitedEvenWithValidToken = await CreateApplyService(sixthDb).CompleteEnrollmentAsync(
                    "ops-shared", validBetaOpsToken, "Beta-Ops-Strong-2026!", "127.0.0.1", TestContext.Current.CancellationToken);
                Assert.False(rateLimitedEvenWithValidToken.Success);
                Assert.Equal("enrollment_rate_limited", rateLimitedEvenWithValidToken.ErrorCode);
            }

            // Upgraded shared installation guard: if two customers' existing companies ever share one CustomerBoundaryId,
            // provisioning a new company refuses to extend the collided boundary and fails closed with provisioning_customer_boundary_conflict.
            await using (var collideDb = CreateContext(databaseName))
            {
                var alphaRoot = await collideDb.Companies.SingleAsync(c => c.Name == "Alpha Co", TestContext.Current.CancellationToken);
                var betaRoot = await collideDb.Companies.SingleAsync(c => c.Name == "Beta Co", TestContext.Current.CancellationToken);
                var betaOps = await collideDb.Companies.SingleAsync(c => c.Name == "Beta Ops Co", TestContext.Current.CancellationToken);
                betaRoot.CustomerBoundaryId = alphaRoot.CustomerBoundaryId;
                betaOps.CustomerBoundaryId = alphaRoot.CustomerBoundaryId;
                await collideDb.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            await using (var conflictApplyDb = CreateContext(databaseName))
            {
                var collided = await CreateApplyService(conflictApplyDb).ApplyAsync(
                    BuildPackage("cust-beta", "Beta Post-Collision Co", "post-collision-admin", "post@beta.example.test"),
                    TestContext.Current.CancellationToken);
                Assert.False(collided.Success);
                Assert.Equal("provisioning_customer_boundary_conflict", collided.ErrorCode);
            }
        });
    }

    private sealed class StaticHttpContextAccessor(Microsoft.AspNetCore.Http.HttpContext? context)
        : Microsoft.AspNetCore.Http.IHttpContextAccessor
    {
        public Microsoft.AspNetCore.Http.HttpContext? HttpContext { get; set; } = context;
    }

    private sealed class LocalAckSigner(ECDsa key) : ICustomerProvisioningAcknowledgementSigningProvider
    {
        public Task<CustomerProvisioningAcknowledgementSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalAcknowledgementUtf8, CancellationToken cancellationToken)
        {
            var sig = key.SignData(
                canonicalAcknowledgementUtf8.Span,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return Task.FromResult(new CustomerProvisioningAcknowledgementSigningResult(
                true, "ack-key-1", Convert.ToBase64String(sig), null));
        }
    }
}
