using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Domain;
using Faranou.Licensing.Contracts;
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
/// Live SQL Server verification for D-132 §8: the initial company-admin membership created by a
/// verified provisioning package consumes one seat of the signed company entitlement, a refusal
/// stores only the signed rejection, and the last remaining seat is taken atomically through the
/// SERIALIZABLE transaction plus the transaction-owned application lock. Each test uses its own
/// uniquely named disposable database.
/// </summary>
public sealed class CustomerProvisioningSeatSqlServerTests
{
    private const string AcknowledgementKeyId = "customer-ack-seat-sql-key";
    private const string LicenseId = "0a5f7d20-3a2c-4c8d-9e1f-2a6b7c8d9e10";
    private const string CompanyReference = "company-ref-0001";

    [Fact]
    public async Task ProvisioningConsumesOneSeat_AndConcurrentContendersTakeTheLastSeatAtomically()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithHarnessAsync(async harness =>
        {
            var payload = LicensePayloadFor(harness.Settings.InstallationId, maxUsers: 2, CompanyReference);
            Guid tenantId;
            await using (var seed = harness.CreateContext())
            {
                tenantId = await harness.SeedAsync(seed, payload);
            }

            CustomerProvisioningApplyResult applied;
            await using (var applyContext = harness.CreateContext())
            {
                applied = await harness
                    .CreateService(applyContext, harness.CreateSeatService(applyContext, payload))
                    .ApplyAsync(harness.NewPackage("seat-sql-admin", CompanyReference), TestContext.Current.CancellationToken);
            }

            Assert.True(applied.Success, applied.ErrorCode);
            Assert.NotNull(applied.Acknowledgement);

            Guid companyId;
            await using (var read = harness.CreateContext())
            {
                companyId = await read.Companies.AsNoTracking()
                    .Select(company => company.Id)
                    .SingleAsync(TestContext.Current.CancellationToken);
                Assert.Equal(1, await read.CompanySetupRecords.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
                Assert.Equal(1, await read.UserCompanyMemberships.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
            }

            // One seat is left (MaxUsers = 2, one provisioning membership). Two independent
            // contenders race for it; the per-company lock serialises them and the recount under
            // the lock must let exactly one through.
            async Task<(bool Allowed, string? DenyCode)> TryTakeLastSeatAsync(string username)
            {
                await using var database = harness.CreateContext();
                var seats = harness.CreateSeatService(database, payload);
                await using var reservation = await seats.ReserveAsync(companyId, CancellationToken.None);
                if (!reservation.Decision.Allowed)
                    return (false, reservation.Decision.DenyCode);

                // Hold the lock briefly so the other contender is provably queued behind it.
                await Task.Delay(300, CancellationToken.None);

                var user = new User(username + "@example.test")
                {
                    TenantId = tenantId,
                    Username = username,
                    IsActive = true,
                    IsSystemic = false,
                    IsProgrammer = false,
                    IsUndeletable = false,
                    Password = "private-password",
                };
                database.Users.Add(user);
                database.UserCompanyMemberships.Add(new UserCompanyMembership
                {
                    UserId = user.Id,
                    TenantId = tenantId,
                    CompanyId = companyId,
                    IsActive = true,
                    CreatedAtUtc = DateTime.UtcNow,
                });
                await database.SaveChangesAsync(CancellationToken.None);
                await reservation.CommitAsync(CancellationToken.None);
                return (true, null);
            }

            var outcomes = await Task.WhenAll(
                TryTakeLastSeatAsync("last-seat-a"),
                TryTakeLastSeatAsync("last-seat-b"));

            Assert.Equal(1, outcomes.Count(outcome => outcome.Allowed));
            var denied = Assert.Single(outcomes.Where(outcome => !outcome.Allowed));
            Assert.Equal(
                Infrastructure.Licensing.CompanySeatEnforcementService.DenyCapacityExceeded,
                denied.DenyCode);

            await using var verify = harness.CreateContext();
            Assert.Equal(2, await verify.UserCompanyMemberships.AsNoTracking()
                .CountAsync(item => item.CompanyId == companyId, TestContext.Current.CancellationToken));
            var decision = await harness.CreateSeatService(verify, payload).EvaluateAsync(companyId);
            Assert.Equal(2, decision.ActiveUsers);
            Assert.Equal(2, decision.MaxUsers);
        });
    }

    [Fact]
    public async Task LegacyPackage_IsRejectedFailClosed_AndTheSignedRejectionReplaysIdentically()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithHarnessAsync(async harness =>
        {
            var payload = LicensePayloadFor(harness.Settings.InstallationId, maxUsers: 5, CompanyReference);
            await using (var seed = harness.CreateContext())
            {
                await harness.SeedAsync(seed, payload);
            }

            var package = harness.NewPackage("legacy-sql-admin", companyReference: null);
            CustomerProvisioningApplyResult first;
            CustomerProvisioningApplyResult second;
            await using (var applyContext = harness.CreateContext())
            {
                var service = harness.CreateService(applyContext, harness.CreateSeatService(applyContext, payload));
                first = await service.ApplyAsync(package, TestContext.Current.CancellationToken);
                second = await service.ApplyAsync(package, TestContext.Current.CancellationToken);
            }

            Assert.False(first.Success);
            Assert.Equal(
                Infrastructure.Licensing.CompanySeatEnforcementService.DenyCompanyNotProvisioned,
                first.ErrorCode);
            Assert.NotNull(first.Acknowledgement);
            Assert.False(second.Success);
            Assert.True(second.Replayed);
            Assert.Equal("provisioning_request_rejected", second.ErrorCode);
            Assert.Equal(first.Acknowledgement!.AcknowledgementJson, second.Acknowledgement!.AcknowledgementJson);
            Assert.Equal(first.Acknowledgement.SignatureBase64, second.Acknowledgement.SignatureBase64);

            await using var verify = harness.CreateContext();
            Assert.Equal(0, await verify.Companies.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0, await verify.CompanySetupRecords.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0, await verify.Users.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0, await verify.UserCompanyMemberships.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0, await verify.ProvisioningRequestClaims.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
        });
    }

    [Fact]
    public async Task ProvisioningIsRejectedAndCreatesNothingWhenTheRuntimeLicenseStateIsNotActive()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithHarnessAsync(async harness =>
        {
            var payload = LicensePayloadFor(harness.Settings.InstallationId, maxUsers: 5, CompanyReference);
            await using (var seed = harness.CreateContext())
            {
                await harness.SeedAsync(seed, payload);
            }

            CustomerProvisioningApplyResult result;
            await using (var applyContext = harness.CreateContext())
            {
                result = await harness
                    .CreateService(
                        applyContext,
                        harness.CreateSeatService(
                            applyContext,
                            payload,
                            Infrastructure.Licensing.LicenseRuntimeState.Restricted))
                    .ApplyAsync(harness.NewPackage("restricted-sql-admin", CompanyReference), TestContext.Current.CancellationToken);
            }

            Assert.False(result.Success);
            Assert.Equal(
                Infrastructure.Licensing.CompanySeatEnforcementService.DenyLicenseNotActive,
                result.ErrorCode);
            Assert.NotNull(result.Acknowledgement);

            await using var verify = harness.CreateContext();
            Assert.Equal(0, await verify.Companies.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0, await verify.CompanySetupRecords.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0, await verify.Users.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0, await verify.UserCompanyMemberships.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
        });
    }

    [Fact]
    public async Task ConcurrentPackagesForTheSameReference_CreateOneCompanyAndOneSeat()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithHarnessAsync(async harness =>
        {
            var payload = LicensePayloadFor(harness.Settings.InstallationId, maxUsers: 1, CompanyReference);
            await using (var seed = harness.CreateContext())
            {
                await harness.SeedAsync(seed, payload);
            }

            async Task<CustomerProvisioningApplyResult> ApplyAsync(CustomerProvisioningPackage package)
            {
                await using var database = harness.CreateContext();
                return await harness
                    .CreateService(database, harness.CreateSeatService(database, payload))
                    .ApplyAsync(package, CancellationToken.None);
            }

            // Both packages are entitled to the same reference and each wants the only seat; the
            // provisioning lock and the per-company seat lock must compose without a deadlock.
            var results = await Task.WhenAll(
                ApplyAsync(harness.NewPackage("same-ref-a", CompanyReference)),
                ApplyAsync(harness.NewPackage("same-ref-b", CompanyReference)));

            Assert.Equal(1, results.Count(result => result.Success));
            var rejected = Assert.Single(results.Where(result => !result.Success));
            Assert.Equal("provisioning_company_reference_conflict", rejected.ErrorCode);
            Assert.NotNull(rejected.Acknowledgement);

            await using var verify = harness.CreateContext();
            Assert.Equal(1, await verify.Companies.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(1, await verify.CompanySetupRecords.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(1, await verify.Users.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(1, await verify.UserCompanyMemberships.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
        });
    }

    private static LicensePayload LicensePayloadFor(string installationId, int maxUsers, params string[] references) =>
        new(
            LicensePayload.CurrentFormatVersion,
            LicenseId,
            installationId,
            "FARANOU",
            LicensePayload.KindPerpetual,
            DateTimeOffset.UtcNow,
            null,
            null,
            0,
            1,
            LicenseLimits.Empty)
        {
            CompanyEntitlements = references
                .Select(reference => new CompanyLicenseEntitlement(
                    reference,
                    new[] { LicenseSubsystemCodes.Finance },
                    maxUsers,
                    []))
                .ToList(),
        };

    private static bool SqlServerAvailable()
    {
        if (IntegrationDatabase.UsesSqlServer)
            return true;

        if (Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
            throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");

        return false;
    }

    private static async Task WithHarnessAsync(Func<Harness, Task> test)
    {
        var name = "FaranouTests_Seat_" + Guid.NewGuid().ToString("N")[..12];
        using var harness = new Harness(name);
        try
        {
            await using (var setup = harness.CreateContext())
            {
                await setup.Database.MigrateAsync(TestContext.Current.CancellationToken);
            }

            await test(harness);
        }
        finally
        {
            await using var cleanup = harness.CreateContext();
            await cleanup.Database.EnsureDeletedAsync();
        }
    }

    private sealed class StubLicenseState(Infrastructure.Licensing.LicenseRuntimeStateSnapshot snapshot)
        : Infrastructure.Licensing.ILicenseRuntimeStateService
    {
        public Task<Infrastructure.Licensing.LicenseRuntimeStateSnapshot> ResolveAsync(
            CancellationToken cancellationToken = default) => Task.FromResult(snapshot);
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

    private sealed class Harness : IDisposable
    {
        private readonly ECDsa _vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly ECDsa _acknowledgementKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly IConfiguration _configuration;

        public Harness(string databaseName)
        {
            DatabaseName = databaseName;
            Settings = new CustomerProvisioningSettings
            {
                CustomerReference = "customer-seat-sql",
                InstallationId = "installation-seat-sql",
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

        public string DatabaseName { get; }

        public CustomerProvisioningSettings Settings { get; }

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

        public Infrastructure.Licensing.ICompanySeatEnforcementService CreateSeatService(
            Data.DatabaseContext database,
            LicensePayload? seatPayload,
            Infrastructure.Licensing.LicenseRuntimeState state =
                Infrastructure.Licensing.LicenseRuntimeState.Active) =>
            new Infrastructure.Licensing.CompanySeatEnforcementService(
                database,
                new StubLicenseState(new Infrastructure.Licensing.LicenseRuntimeStateSnapshot(
                    state,
                    Infrastructure.Licensing.LicenseDeploymentModes.Dedicated,
                    LicenseStatus.Valid,
                    null,
                    seatPayload,
                    DateTimeOffset.UtcNow)),
                Options.Create(new Infrastructure.Licensing.CompanySeatEnforcementOptions { Enabled = true }));

        public CustomerProvisioningApplyService CreateService(
            Data.DatabaseContext database,
            Infrastructure.Licensing.ICompanySeatEnforcementService seatService) =>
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
                seatEnforcement: seatService,
                seatEnforcementOptions: Options.Create(
                    new Infrastructure.Licensing.CompanySeatEnforcementOptions { Enabled = true }));

        public async Task<Guid> SeedAsync(Data.DatabaseContext database, LicensePayload payload)
        {
            var tenant = new Tenant
            {
                Name = "مشتری ظرفیت",
                CustomerReference = Settings.CustomerReference,
                IsActive = true,
            };
            database.Tenants.Add(tenant);
            database.PermissionDefinitions.Add(new PermissionDefinition
            {
                Code = "finance.invoice.create",
                Name = "Create invoice",
            });

            var identity = new InstallationIdentity
            {
                InstallationId = Settings.InstallationId,
                KeyId = "identity-key-seat-sql",
                KeyVersion = 1,
                ProviderName = "Microsoft Platform Crypto Provider",
                AssuranceLevel = InstallationIdentity.AssuranceHardwareTpm,
                OsInstallationMarkerDigest = new string('a', 64),
                PublicKeyFingerprint = new string('b', 64),
                PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(new byte[] { 1, 2, 3 }),
                State = InstallationIdentity.StateCurrent,
            };
            database.InstallationIdentities.Add(identity);
            database.InstalledLicenses.Add(new InstalledLicense
            {
                InstallationIdentityId = identity.Id,
                InstallationId = Settings.InstallationId,
                LicenseId = LicenseId,
                Sequence = 1,
                FormatVersion = LicensePayload.CurrentFormatVersion,
                Kid = "license-key-1",
                Algorithm = LicenseAlgorithms.EcdsaP256Sha256,
                PayloadJson = CanonicalJson.SerializePayload(payload),
                SignatureBase64 = "c2lnbmF0dXJl",
                EnvelopeJson = "{}",
                PayloadDigest = new string('c', 64),
                ImportedAtUtc = DateTime.UtcNow,
                State = InstalledLicense.StateCurrent,
            });
            await database.SaveChangesAsync(TestContext.Current.CancellationToken);
            return tenant.Id;
        }

        public CustomerProvisioningPackage NewPackage(string adminName, string? companyReference)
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
                new[] { LicenseSubsystemCodes.Finance },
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
            var signature = _vendorKey.SignData(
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

        public void Dispose()
        {
            _vendorKey.Dispose();
            _acknowledgementKey.Dispose();
        }
    }
}
