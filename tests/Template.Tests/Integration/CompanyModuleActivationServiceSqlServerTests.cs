using System.Security.Cryptography;
using System.Text;
using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Access;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Infrastructure.Security;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// Live SQL Server verification for <see cref="CompanyModuleActivationService"/> and
/// <see cref="CustomerProvisioningApplyService"/> module activation materialization:
/// atomic provisioning rows, v5 per-company subsystem entitlement bounding, and real
/// 8-byte SQL Server <c>RowVersion</c> optimistic concurrency with atomic audit events.
/// </summary>
public sealed class CompanyModuleActivationServiceSqlServerTests
{
    private const string AcknowledgementKeyId = "customer-ack-mod-test-key";
    private const string LicenseId = "3d8c4a10-5b2e-4f9d-8a1c-7e6b5c4d3e21";

    private static bool SqlServerAvailable()
    {
        if (IntegrationDatabase.UsesSqlServer)
            return true;

        if (Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
            throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");

        return false;
    }

    [Fact]
    public async Task ProvisioningMaterializesModuleActivations_RejectsUnentitledV5Modules_AndServiceEnforcesSqlRowVersionConcurrency()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        TenantMigrationSqlServerValidationTests.Target.Validate(IntegrationDatabase.SqlServerConnectionString!);
        var databaseName = "FaranouTests_ModSvc_" + Guid.NewGuid().ToString("N")[..12];
        using var harness = new Harness(databaseName);

        try
        {
            Guid tenantId;
            Guid adminUserId;

            await using (var setup = harness.CreateContext())
            {
                await setup.Database.MigrateAsync(TestContext.Current.CancellationToken);

                var tenant = new Tenant
                {
                    Name = "مشتری ماژول",
                    CustomerReference = harness.Settings.CustomerReference,
                    IsActive = true,
                };
                var adminRole = new Role(Constants.Role.Admin) { IsActive = true };
                var adminUser = new User("install-admin@mod.test")
                {
                    Username = "install-admin",
                    IsActive = true,
                    Password = new PasswordHashService().Hash(Guid.NewGuid().ToString("N")),
                    Role = adminRole,
                    RoleId = adminRole.Id,
                };

                setup.Tenants.Add(tenant);
                setup.Roles.Add(adminRole);
                setup.Users.Add(adminUser);
                setup.PermissionDefinitions.AddRange(
                    new PermissionDefinition { Code = "finance.invoice.create", Name = "Create invoice" },
                    new PermissionDefinition { Code = "sales.order.create", Name = "Create sales order" });
                await setup.SaveChangesAsync(TestContext.Current.CancellationToken);

                tenantId = tenant.Id;
                adminUserId = adminUser.Id;

                // Seed v2 license: company-ref-0001 gets [finance, inventory, TRADE_IMPORT]; company-ref-0002 gets [finance] only.
                await harness.SeedLicenseAsync(
                    setup,
                    new CompanyLicenseEntitlement(
                        "company-ref-0001",
                        [LicenseSubsystemCodes.Finance, LicenseSubsystemCodes.Inventory, LicenseSubsystemCodes.TradeImport],
                        10,
                        []),
                    new CompanyLicenseEntitlement(
                        "company-ref-0002",
                        [LicenseSubsystemCodes.Finance],
                        5,
                        []));
            }

            // 1. V5 package requesting [finance, sales] for company-ref-0002 (only entitled to [finance]) is rejected fail-closed!
            var unentitledSubsystemPkg = harness.NewPackage(
                "unentitled-mod-admin",
                "company-ref-0002",
                [LicenseSubsystemCodes.Finance, LicenseSubsystemCodes.Sales]);

            await using (var rejectCtx = harness.CreateContext())
            {
                var rejectRes = await harness.CreateProvisioningService(rejectCtx)
                    .ApplyAsync(unentitledSubsystemPkg, TestContext.Current.CancellationToken);

                Assert.False(rejectRes.Success);
                Assert.Equal("provisioning_not_entitled_for_company", rejectRes.ErrorCode);
                Assert.Equal(0, await rejectCtx.Companies.CountAsync(TestContext.Current.CancellationToken));
                Assert.Equal(0, await rejectCtx.CompanyModuleActivations.CountAsync(TestContext.Current.CancellationToken));
            }

            // 2. Valid V5 package requesting [finance, inventory] for company-ref-0001 creates Company + atomic CompanyModuleActivations!
            Guid companyId;
            var validPkg = harness.NewPackage(
                "entitled-mod-admin",
                "company-ref-0001",
                [LicenseSubsystemCodes.Finance, LicenseSubsystemCodes.Inventory]);

            await using (var applyCtx = harness.CreateContext())
            {
                var applyRes = await harness.CreateProvisioningService(applyCtx)
                    .ApplyAsync(validPkg, TestContext.Current.CancellationToken);

                Assert.True(applyRes.Success, applyRes.ErrorCode);
                var company = await applyCtx.Companies.SingleAsync(TestContext.Current.CancellationToken);
                companyId = company.Id;

                var activations = await applyCtx.CompanyModuleActivations
                    .AsNoTracking()
                    .Where(x => x.CompanyId == companyId)
                    .OrderBy(x => x.SubsystemCode)
                    .ToListAsync(TestContext.Current.CancellationToken);

                Assert.Equal(
                    [LicenseSubsystemCodes.Finance, LicenseSubsystemCodes.Inventory],
                    activations.Select(x => x.SubsystemCode).ToArray());
                Assert.All(activations, row =>
                {
                    Assert.True(row.IsEnabled);
                    Assert.Equal(CompanyModuleActivationSources.Provisioning, row.Source);
                    Assert.Equal(tenantId, row.TenantId);
                    Assert.Equal(8, row.RowVersion.Length);
                });
            }

            // 3. CompanyModuleActivationService reads real SQL RowVersion and enforces optimistic concurrency across concurrent writers!
            string staleRowVersion;
            await using (var readCtx = harness.CreateContext())
            {
                var query = await harness.CreateModuleService(readCtx)
                    .GetCompanyModulesAsync(companyId, tenantId, TestContext.Current.CancellationToken);

                Assert.Equal(CompanyModuleQueryStatus.Succeeded, query.Status);
                var finance = Assert.Single(query.Snapshot!.Modules, m => m.SubsystemCode == LicenseSubsystemCodes.Finance);
                var trade = Assert.Single(query.Snapshot.Modules, m => m.SubsystemCode == LicenseSubsystemCodes.TradeImport);
                var sales = Assert.Single(query.Snapshot.Modules, m => m.SubsystemCode == LicenseSubsystemCodes.Sales);

                Assert.True(finance.IsLicenseEntitled);
                Assert.True(finance.IsActivatedInCompany);
                Assert.True(finance.IsEffectivelyEnabled);
                Assert.NotEmpty(finance.RowVersion!);
                staleRowVersion = finance.RowVersion!;

                // TRADE_IMPORT is licensed for company-ref-0001, not yet provisioned -> IsLicenseEntitled = true, IsActivatedInCompany = false.
                Assert.True(trade.IsLicenseEntitled);
                Assert.False(trade.IsActivatedInCompany);
                Assert.False(trade.IsEffectivelyEnabled);
                Assert.Null(trade.RowVersion);

                // Sales is neither licensed nor activated.
                Assert.False(sales.IsLicenseEntitled);
                Assert.False(sales.IsEffectivelyEnabled);
            }

            // Writer 1 disables finance using current RowVersion -> Succeeded + advances RowVersion.
            await using (var writer1Ctx = harness.CreateContext())
            {
                var res1 = await harness.CreateModuleService(writer1Ctx).SetModuleActivationAsync(
                    new SetCompanyModuleActivationCommand(
                        companyId,
                        tenantId,
                        LicenseSubsystemCodes.Finance,
                        IsEnabled: false,
                        staleRowVersion,
                        "غیرفعال‌سازی برنامه‌ریزی‌شده",
                        adminUserId,
                        ActorIsInstallationAdministrator: true,
                        "127.0.0.1"),
                    TestContext.Current.CancellationToken);

                Assert.Equal(CompanyModuleMutationStatus.Succeeded, res1.Status);
                Assert.False(res1.Module!.IsActivatedInCompany);
                Assert.False(res1.Module.IsEffectivelyEnabled);
                Assert.NotEqual(staleRowVersion, res1.Module.RowVersion);
            }

            // Writer 2 attempts to update finance with staleRowVersion -> ConcurrencyConflict (409) and writes NO extra audit event!
            await using (var writer2Ctx = harness.CreateContext())
            {
                var auditCountBefore = await writer2Ctx.SecurityAuditEvents.CountAsync(TestContext.Current.CancellationToken);

                var res2 = await harness.CreateModuleService(writer2Ctx).SetModuleActivationAsync(
                    new SetCompanyModuleActivationCommand(
                        companyId,
                        tenantId,
                        LicenseSubsystemCodes.Finance,
                        IsEnabled: true,
                        staleRowVersion,
                        "تغییر هم‌زمان با توکن قدیمی",
                        adminUserId,
                        ActorIsInstallationAdministrator: true,
                        "127.0.0.1"),
                    TestContext.Current.CancellationToken);

                Assert.Equal(CompanyModuleMutationStatus.ConcurrencyConflict, res2.Status);
                Assert.Equal(
                    auditCountBefore,
                    await writer2Ctx.SecurityAuditEvents.CountAsync(TestContext.Current.CancellationToken));
            }

            // 4. Legacy v4 package without CompanyReference applied under an installed v1 license only materializes
            //    enabled CompanyModuleActivation rows for subsystems entitled by that v1 license (never unentitled ones).
            var v1Payload = new LicensePayload(
                LicensePayload.LegacyFormatVersion,
                LicenseId,
                harness.Settings.InstallationId,
                "FARANOU",
                LicensePayload.KindPerpetual,
                DateTimeOffset.UtcNow,
                null,
                null,
                0,
                2,
                new LicenseLimits(5, [LicenseSubsystemCodes.Finance]));

            await using (var v1Ctx = harness.CreateContext())
            {
                var currentLicenses = await v1Ctx.InstalledLicenses.ToListAsync(TestContext.Current.CancellationToken);
                foreach (var existing in currentLicenses)
                    existing.State = "superseded";

                var identity = await v1Ctx.InstallationIdentities.SingleAsync(TestContext.Current.CancellationToken);
                v1Ctx.InstalledLicenses.Add(new InstalledLicense
                {
                    InstallationIdentityId = identity.Id,
                    InstallationId = harness.Settings.InstallationId,
                    LicenseId = LicenseId,
                    Sequence = 2,
                    FormatVersion = LicensePayload.LegacyFormatVersion,
                    Kid = "license-key-1",
                    Algorithm = LicenseAlgorithms.EcdsaP256Sha256,
                    PayloadJson = CanonicalJson.SerializePayload(v1Payload),
                    SignatureBase64 = "c2lnbmF0dXJl",
                    EnvelopeJson = "{}",
                    PayloadDigest = new string('d', 64),
                    ImportedAtUtc = DateTime.UtcNow,
                    State = InstalledLicense.StateCurrent,
                });
                await v1Ctx.SaveChangesAsync(TestContext.Current.CancellationToken);

                var legacyV4Pkg = harness.NewPackage(
                    "legacy-v4-admin",
                    companyReference: null,
                    [LicenseSubsystemCodes.Finance, LicenseSubsystemCodes.Sales]);

                var v4Res = await harness.CreateProvisioningService(v1Ctx)
                    .ApplyAsync(legacyV4Pkg, TestContext.Current.CancellationToken);
                Assert.True(v4Res.Success, v4Res.ErrorCode);

                var legacyCompany = await v1Ctx.Companies
                    .SingleAsync(c => c.Name == "شرکت legacy-v4-admin", TestContext.Current.CancellationToken);
                var legacyActivations = await v1Ctx.CompanyModuleActivations
                    .AsNoTracking()
                    .Where(x => x.CompanyId == legacyCompany.Id)
                    .Select(x => x.SubsystemCode)
                    .ToListAsync(TestContext.Current.CancellationToken);

                Assert.Equal([LicenseSubsystemCodes.Finance], legacyActivations);
            }
        }
        finally
        {
            await using var cleanup = harness.CreateContext();
            await cleanup.Database.EnsureDeletedAsync();
        }
    }

    /// <summary>
    /// The lock file (L) and the company setup package (P, made for license sequence 1) give the same modules in
    /// every order. L2 is the license after the customer bought «sales»; «inventory» is licensed but not packaged.
    /// </summary>
    [Theory]
    [InlineData("L1 P", "finance")]
    [InlineData("P L1", "finance")]
    // The license could not be evaluated while the package was applied; importing it again completes the modules.
    [InlineData("L1 P? L1", "finance")]
    [InlineData("L1 P L2", "finance,sales")]
    [InlineData("P L1 L2", "finance,sales")]
    [InlineData("L1 L2 P", "finance,sales")]
    [InlineData("L1 L2 P L2", "finance,sales")]
    // Several customers share the installation: the purchase is not attributed to any one of them.
    [InlineData("P L1", "finance", true)]
    [InlineData("L1 P L2", "finance", true)]
    [InlineData("L1 L2 P", "finance", true)]
    public async Task ModulesDoNotDependOnTheOrderOfTheTwoFiles(string order, string expected, bool shared = false)
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        TenantMigrationSqlServerValidationTests.Target.Validate(IntegrationDatabase.SqlServerConnectionString!);
        var ct = TestContext.Current.CancellationToken;
        using var harness = new Harness("FaranouTests_ModOrder_" + Guid.NewGuid().ToString("N")[..12]);
        try
        {
            await using (var context = harness.CreateContext())
            {
                await context.Database.MigrateAsync(ct);
                harness.AddIdentity(context);
                context.Add(new PermissionDefinition { Code = "sales.orders.view", Name = "نمایش سفارش" });
                if (shared)
                {
                    harness.Settings.AllowAnyCustomerReference = true;
                    context.Tenants.Add(new Tenant
                    {
                        Name = "مشتری اشتراکی", CustomerReference = harness.Settings.CustomerReference, IsActive = true
                    });
                }

                await context.SaveChangesAsync(ct);
            }

            var package = harness.NewPackage("order-admin", companyReference: null, [LicenseSubsystemCodes.Finance]);
            foreach (var file in order.Split(' '))
            {
                await using var context = harness.CreateContext();
                if (file[0] == 'P')
                {
                    var applied = await harness
                        .CreateProvisioningService(context, file == "P?" ? new UnavailableEvaluator() : null)
                        .ApplyAsync(package, ct);
                    Assert.True(applied.Success, applied.ErrorCode);
                    continue;
                }

                string[] subsystems = file == "L1"
                    ? [LicenseSubsystemCodes.Finance, LicenseSubsystemCodes.Inventory]
                    : [LicenseSubsystemCodes.Finance, LicenseSubsystemCodes.Inventory, LicenseSubsystemCodes.Sales];
                var imported = await harness.ImportLegacyLicenseAsync(context, file == "L1" ? 1 : 2, subsystems, ct);
                Assert.True(imported.Success, imported.ErrorCode);
            }

            await using var verify = harness.CreateContext();
            var company = await verify.Companies.SingleAsync(item => item.Name == "شرکت order-admin", ct);
            var active = await verify.CompanyModuleActivations.AsNoTracking()
                .Where(item => item.CompanyId == company.Id && item.IsEnabled)
                .Select(item => item.SubsystemCode).ToListAsync(ct);
            Assert.Equal(expected.Split(','), active.Order(StringComparer.Ordinal));
            Assert.Equal(active.Count, await verify.CompanyModuleActivations.CountAsync(ct));
            // A bought module comes with its permissions, otherwise the administrator could not use it.
            Assert.Equal(expected.Contains("sales"), await verify.Set<CompanyRolePermission>().AnyAsync(
                item => item.Role!.CompanyId == company.Id && item.Permission!.Code == "sales.orders.view", ct));
        }
        finally
        {
            await using var cleanup = harness.CreateContext();
            await cleanup.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData(2, "offline_revocation_unavailable", 2, "provisioning_license_unavailable")]
    [InlineData(1, "license_state_unavailable", null, "provisioning_apply_busy")]
    public async Task APackageThatWouldLoseModulesToAnUnreadableLicenseIsNotApplied(
        int installedSequence, string evaluationError, int? evaluatedSequence, string expectedError)
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        TenantMigrationSqlServerValidationTests.Target.Validate(IntegrationDatabase.SqlServerConnectionString!);
        var ct = TestContext.Current.CancellationToken;
        using var harness = new Harness("FaranouTests_ModUnread_" + Guid.NewGuid().ToString("N")[..12]);
        try
        {
            await using var context = harness.CreateContext();
            await context.Database.MigrateAsync(ct);
            harness.AddIdentity(context);
            await context.SaveChangesAsync(ct);
            string[] subsystems = [LicenseSubsystemCodes.Finance, LicenseSubsystemCodes.Sales];
            for (var sequence = 1; sequence <= installedSequence; sequence++)
                Assert.True((await harness.ImportLegacyLicenseAsync(context, sequence, subsystems[..sequence], ct)).Success);
            var package = harness.NewPackage("unread-admin", companyReference: null, [LicenseSubsystemCodes.Finance]);

            var refused = await harness.CreateProvisioningService(context, new UnavailableEvaluator(evaluationError, evaluatedSequence))
                .ApplyAsync(package, ct);
            Assert.Equal(expectedError, refused.ErrorCode);
            Assert.False(await context.Companies.AnyAsync(ct));

            // The same package works, with every module, once the license can be read.
            Assert.True((await harness.CreateProvisioningService(context).ApplyAsync(package, ct)).Success);
            Assert.Equal(subsystems[..installedSequence], await context.CompanyModuleActivations.AsNoTracking()
                .Select(item => item.SubsystemCode).Order().ToListAsync(ct));

            // Its stored answer stays available even while the license cannot be evaluated.
            var repeated = await harness.CreateProvisioningService(context, new UnavailableEvaluator(evaluationError, evaluatedSequence))
                .ApplyAsync(package, ct);
            Assert.True(repeated.Success, repeated.ErrorCode);
            Assert.NotNull(repeated.Acknowledgement);
        }
        finally
        {
            await using var cleanup = harness.CreateContext();
            await cleanup.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALicenseImportedWhileThePackageIsAppliedMakesThePackageRetry(bool firstLicenseInstalled)
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        TenantMigrationSqlServerValidationTests.Target.Validate(IntegrationDatabase.SqlServerConnectionString!);
        var ct = TestContext.Current.CancellationToken;
        using var harness = new Harness("FaranouTests_ModRace_" + Guid.NewGuid().ToString("N")[..12]);
        try
        {
            await using var context = harness.CreateContext();
            await context.Database.MigrateAsync(ct);
            harness.AddIdentity(context);
            await context.SaveChangesAsync(ct);
            if (firstLicenseInstalled)
                await harness.ImportLegacyLicenseAsync(context, 1, [LicenseSubsystemCodes.Finance], ct);
            var package = harness.NewPackage("race-admin", companyReference: null, [LicenseSubsystemCodes.Finance]);

            // The license is committed right after the package evaluated what was installed before it.
            var interleaved = new AfterEvaluation(new Template.Tests.TestSupport.RowBackedLicenseEvaluator(context), async () =>
            {
                await using var other = harness.CreateContext();
                Assert.True((await harness.ImportLegacyLicenseAsync(
                    other, 2, [LicenseSubsystemCodes.Finance, LicenseSubsystemCodes.Sales], ct)).Success);
            });
            var refused = await harness.CreateProvisioningService(context, interleaved).ApplyAsync(package, ct);
            Assert.Equal("provisioning_apply_busy", refused.ErrorCode);
            Assert.False(await context.Companies.AnyAsync(ct));

            Assert.True((await harness.CreateProvisioningService(context).ApplyAsync(package, ct)).Success);
            string[] expected = firstLicenseInstalled
                ? [LicenseSubsystemCodes.Finance, LicenseSubsystemCodes.Sales]
                : [LicenseSubsystemCodes.Finance];
            Assert.Equal(
                expected,
                await context.CompanyModuleActivations.AsNoTracking()
                    .Select(item => item.SubsystemCode).Order().ToListAsync(ct));
        }
        finally
        {
            await using var cleanup = harness.CreateContext();
            await cleanup.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    private sealed class UnavailableEvaluator(string errorCode = "offline_revocation_unavailable", int? sequence = 1)
        : ICustomerLicenseRuntimeEvaluator
    {
        public Task<CustomerLicenseRuntimeResult> EvaluateCurrentAsync(
            string localInstallationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(CustomerLicenseRuntimeResult.Rejected(errorCode, sequence is null ? null : LicenseId, sequence));
    }

    private sealed class AfterEvaluation(ICustomerLicenseRuntimeEvaluator inner, Func<Task> then) : ICustomerLicenseRuntimeEvaluator
    {
        public async Task<CustomerLicenseRuntimeResult> EvaluateCurrentAsync(
            string localInstallationId, CancellationToken cancellationToken = default)
        {
            var result = await inner.EvaluateCurrentAsync(localInstallationId, cancellationToken);
            await then();
            return result;
        }
    }

    private sealed class AcceptingValidator(LicensePayload payload) : ICustomerLicenseEnvelopeValidator
    {
        public Task<LicenseValidationResult> ValidateAsync(
            LicenseEnvelope envelope, string localInstallationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(LicenseValidationResult.Ok(LicenseStatus.Valid, payload));
    }

    private sealed class ValidIdentityProof : IInstallationIdentityProofVerifier
    {
        public Task<InstallationIdentityProofStatus> VerifyAsync(
            InstallationIdentity identity, CancellationToken cancellationToken = default) =>
            Task.FromResult(InstallationIdentityProofStatus.Valid);
    }

    private sealed class Harness : IDisposable
    {
        private readonly ECDsa _vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly ECDsa _acknowledgementKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly IConfiguration _configuration;
        private LicensePayload? _currentPayload;

        public string DatabaseName { get; }
        public CustomerProvisioningSettings Settings { get; }

        public Harness(string databaseName)
        {
            DatabaseName = databaseName;
            Settings = new CustomerProvisioningSettings
            {
                CustomerReference = "cust-mod-sql",
                InstallationId = "install-mod-sql-01",
                CustomerBoundaryId = Guid.NewGuid(),
            };
            _configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Provisioning:TrustedVendorKeys:vendor-key-1"] =
                        Convert.ToBase64String(_vendorKey.ExportSubjectPublicKeyInfo()),
                    [ConfigurationCustomerProvisioningAcknowledgementTrustStore.SectionPath + ":" + AcknowledgementKeyId] =
                        Convert.ToBase64String(_acknowledgementKey.ExportSubjectPublicKeyInfo()),
                })
                .Build();
        }

        public Data.DatabaseContext CreateContext()
        {
            var builder = new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString)
            {
                InitialCatalog = DatabaseName,
            };
            var options = new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseSqlServer(builder.ConnectionString, sql => sql.MigrationsAssembly(typeof(Data.DatabaseContext).Assembly.FullName))
                .Options;
            return new Data.DatabaseContext(options);
        }

        public CustomerProvisioningApplyService CreateProvisioningService(
            Data.DatabaseContext database, ICustomerLicenseRuntimeEvaluator? evaluator = null) =>
            new(
                database,
                new CustomerProvisioningPackageVerifier(
                    new ConfigurationCustomerProvisioningTrustStore(_configuration),
                    Options.Create(Settings),
                    TimeProvider.System),
                new LocalSigner(_acknowledgementKey),
                new ConfigurationCustomerProvisioningAcknowledgementTrustStore(_configuration),
                Options.Create(Settings),
                new PasswordHashService(),
                TimeProvider.System,
                NullLogger<CustomerProvisioningApplyService>.Instance,
                licenseEvaluator: evaluator ?? new Template.Tests.TestSupport.RowBackedLicenseEvaluator(database));

        public CompanyModuleActivationService CreateModuleService(Data.DatabaseContext database) =>
            new(
                database,
                new StaticUsableEvaluator(_currentPayload!),
                Options.Create(Settings),
                TimeProvider.System);

        public InstallationIdentity AddIdentity(Data.DatabaseContext database)
        {
            var identity = new InstallationIdentity
            {
                InstallationId = Settings.InstallationId,
                KeyId = "identity-key-mod-1",
                KeyVersion = 1,
                ProviderName = "Microsoft Platform Crypto Provider",
                AssuranceLevel = InstallationIdentity.AssuranceHardwareTpm,
                OsInstallationMarkerDigest = new string('a', 64),
                PublicKeyFingerprint = new string('b', 64),
                PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(new byte[] { 1, 2, 3 }),
                State = InstallationIdentity.StateCurrent,
            };
            database.InstallationIdentities.Add(identity);
            return identity;
        }

        public Task<CustomerLicenseImportResult> ImportLegacyLicenseAsync(
            Data.DatabaseContext database, int sequence, string[] subsystems, CancellationToken cancellationToken)
        {
            var payload = new LicensePayload(
                LicensePayload.LegacyFormatVersion, LicenseId, Settings.InstallationId, "FARANOU",
                LicensePayload.KindPerpetual, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), null, null, 0,
                sequence, new LicenseLimits(5, subsystems));
            var envelope = new LicenseEnvelope(
                LicensePayload.LegacyFormatVersion, "license-key-1", LicenseAlgorithms.EcdsaP256Sha256,
                CanonicalJson.SerializePayload(payload), "c2lnbmF0dXJl");
            return new CustomerLicenseImportService(
                    database, new AcceptingValidator(payload), new ValidIdentityProof(), TimeProvider.System,
                    NullLogger<CustomerLicenseImportService>.Instance, provisioningSettings: Options.Create(Settings))
                .ImportAsync(
                    System.Text.Json.JsonSerializer.Serialize(
                        envelope, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)),
                    Settings.InstallationId, null, cancellationToken);
        }

        public async Task SeedLicenseAsync(
            Data.DatabaseContext database,
            params CompanyLicenseEntitlement[] entitlements)
        {
            var identity = AddIdentity(database);

            _currentPayload = new LicensePayload(
                LicensePayload.CurrentFormatVersion,
                LicenseId,
                Settings.InstallationId,
                "FARANOU",
                LicensePayload.KindPerpetual,
                DateTimeOffset.UtcNow,
                null,
                null,
                0,
                1,
                LicenseLimits.Empty)
            {
                CompanyEntitlements = entitlements,
            };

            database.InstalledLicenses.Add(new InstalledLicense
            {
                InstallationIdentityId = identity.Id,
                InstallationId = Settings.InstallationId,
                LicenseId = LicenseId,
                Sequence = 1,
                FormatVersion = LicensePayload.CurrentFormatVersion,
                Kid = "license-key-1",
                Algorithm = LicenseAlgorithms.EcdsaP256Sha256,
                PayloadJson = CanonicalJson.SerializePayload(_currentPayload),
                SignatureBase64 = "c2lnbmF0dXJl",
                EnvelopeJson = "{}",
                PayloadDigest = new string('c', 64),
                ImportedAtUtc = DateTime.UtcNow,
                State = InstalledLicense.StateCurrent,
            });
            await database.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        public CustomerProvisioningPackage NewPackage(
            string adminName,
            string? companyReference,
            string[] subsystems)
        {
            var now = DateTimeOffset.UtcNow;
            var schemaVersion = companyReference is null
                ? CustomerProvisioningPackageValidator.CurrentPayloadSchemaVersion
                : CustomerProvisioningPackageValidator.CompanyReferencePayloadSchemaVersion;
            var payload = new CustomerProvisioningPayload(
                schemaVersion,
                Guid.NewGuid().ToString("D"),
                Settings.CustomerReference,
                Settings.InstallationId,
                "شرکت " + adminName,
                "independent",
                adminName,
                subsystems,
                now.AddMinutes(-1),
                now.AddHours(2),
                Guid.NewGuid().ToString("N"),
                "سال مالی ۱۴۰۵",
                new DateOnly(2026, 3, 21),
                new DateOnly(2027, 3, 20),
                null,
                adminName + "@example.test",
                LicenseId,
                1,
                companyReference);
            var json = CustomerProvisioningCanonicalJson.Serialize(payload);
            var sig = _vendorKey.SignData(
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

        public void Dispose()
        {
            _vendorKey.Dispose();
            _acknowledgementKey.Dispose();
        }
    }

    private sealed class StaticUsableEvaluator(LicensePayload payload) : ICustomerLicenseRuntimeEvaluator
    {
        public Task<CustomerLicenseRuntimeResult> EvaluateCurrentAsync(
            string localInstallationId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, payload));
    }

    private sealed class LocalSigner(ECDsa key) : ICustomerProvisioningAcknowledgementSigningProvider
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
                true,
                AcknowledgementKeyId,
                Convert.ToBase64String(signature),
                null));
        }
    }
}
