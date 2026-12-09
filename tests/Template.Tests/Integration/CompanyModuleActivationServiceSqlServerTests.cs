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

        public CustomerProvisioningApplyService CreateProvisioningService(Data.DatabaseContext database) =>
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
                licenseEvaluator: new Template.Tests.TestSupport.RowBackedLicenseEvaluator(database));

        public CompanyModuleActivationService CreateModuleService(Data.DatabaseContext database) =>
            new(
                database,
                new StaticUsableEvaluator(_currentPayload!),
                Options.Create(Settings),
                TimeProvider.System);

        public async Task SeedLicenseAsync(
            Data.DatabaseContext database,
            params CompanyLicenseEntitlement[] entitlements)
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
