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
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests;

/// <summary>
/// D-132 §8: the initial company-admin membership created by a verified provisioning package is a
/// new active membership, so it consumes one seat of the signed company entitlement. The central
/// seat service decides; a refusal stores only the signed rejection and creates nothing.
/// These tests use the EF Core InMemory provider for speed only — they are not SQL Server proof
/// (see <c>CustomerProvisioningSeatSqlServerTests</c> for the real-provider verification).
/// </summary>
public sealed class CustomerProvisioningSeatEnforcementTests
{
    private const string AcknowledgementKeyId = "customer-ack-seat-unit-key";
    private const string LicenseId = "0a5f7d20-3a2c-4c8d-9e1f-2a6b7c8d9e10";
    private const string CompanyReference = "company-ref-0001";

    [Fact]
    public async Task CompanyBoundProvisioning_ReservesExactlyOneSeatForTheInitialAdmin()
    {
        await using var fixture = new Fixture();
        var payload = LicensePayloadFor(fixture.Settings.InstallationId, maxUsers: 1, CompanyReference);
        await fixture.SeedAsync(payload);
        var service = fixture.CreateService(enforcementEnabled: true, seatPayload: payload);

        var result = await service.ApplyAsync(fixture.NewPackage("seat-admin", CompanyReference), TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorCode);
        Assert.NotNull(result.Acknowledgement);
        Assert.Equal(1, await fixture.Database.Companies.CountAsync());
        Assert.Equal(1, await fixture.Database.CompanySetupRecords.CountAsync());
        Assert.Equal(1, await fixture.Database.Users.CountAsync());
        var membership = await fixture.Database.UserCompanyMemberships.SingleAsync();
        Assert.True(membership.IsActive);

        // No double counting: the provisioning membership is the one consumed seat, so the next
        // seat is refused by the block-new policy.
        var decision = await fixture.SeatService(payload).EvaluateAsync(membership.CompanyId);
        Assert.True(decision.Enforced);
        Assert.Equal(1, decision.MaxUsers);
        Assert.Equal(1, decision.ActiveUsers);
        Assert.Equal(
            Infrastructure.Licensing.CompanySeatEnforcementService.DenyCapacityExceeded,
            decision.DenyCode);
    }

    [Fact]
    public async Task CompanyBoundProvisioning_WithoutEvaluator_NeverTrustsAnUnverifiedDatabaseRow()
    {
        await using var fixture = new Fixture();
        var payload = LicensePayloadFor(fixture.Settings.InstallationId, maxUsers: 5, CompanyReference);
        await fixture.SeedAsync(payload); // row with a placeholder (unverifiable) signature
        var service = fixture.CreateService(enforcementEnabled: false, provideEvaluator: false);

        var result = await service.ApplyAsync(fixture.NewPackage("forged-admin", CompanyReference), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("provisioning_license_not_installed", result.ErrorCode);
        Assert.Equal(0, await fixture.Database.Companies.CountAsync());
        Assert.Equal(0, await fixture.Database.Users.CountAsync());
    }

    [Fact]
    public async Task CompanyBoundProvisioning_WhenEvaluatorRejectsTheEnvelope_CreatesNothing()
    {
        await using var fixture = new Fixture();
        var payload = LicensePayloadFor(fixture.Settings.InstallationId, maxUsers: 5, CompanyReference);
        await fixture.SeedAsync(payload);
        var rejecting = new RejectingEvaluator();
        var service = fixture.CreateService(enforcementEnabled: false, evaluatorOverride: rejecting);

        var result = await service.ApplyAsync(fixture.NewPackage("tampered-admin", CompanyReference), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("provisioning_license_not_installed", result.ErrorCode);
        Assert.Equal(1, rejecting.Calls);
        Assert.Equal(0, await fixture.Database.Companies.CountAsync());
        Assert.Equal(0, await fixture.Database.Users.CountAsync());
    }

    [Fact]
    public async Task CompanyBoundProvisioning_EvaluatesTheLicenseBeforeOpeningTheApplyTransaction()
    {
        await using var fixture = new Fixture();
        var payload = LicensePayloadFor(fixture.Settings.InstallationId, maxUsers: 5, CompanyReference);
        await fixture.SeedAsync(payload);
        var probe = new TransactionProbeEvaluator(fixture.Database);
        var service = fixture.CreateService(enforcementEnabled: false, evaluatorOverride: probe);

        var result = await service.ApplyAsync(fixture.NewPackage("probe-admin", CompanyReference), TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorCode);
        Assert.Equal(1, probe.Calls);
        // The real evaluator opens its own transaction on the shared DbContext (revocation state store).
        Assert.False(probe.TransactionWasActive);
    }

    private sealed class TransactionProbeEvaluator : Infrastructure.Licensing.ICustomerLicenseRuntimeEvaluator
    {
        private readonly Data.DatabaseContext _database;
        private readonly Template.Tests.TestSupport.RowBackedLicenseEvaluator _inner;

        public TransactionProbeEvaluator(Data.DatabaseContext database)
        {
            _database = database;
            _inner = new Template.Tests.TestSupport.RowBackedLicenseEvaluator(database);
        }

        public int Calls { get; private set; }
        public bool TransactionWasActive { get; private set; }

        public Task<Infrastructure.Licensing.CustomerLicenseRuntimeResult> EvaluateCurrentAsync(
            string localInstallationId,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            TransactionWasActive |= _database.Database.CurrentTransaction is not null;
            return _inner.EvaluateCurrentAsync(localInstallationId, cancellationToken);
        }
    }

    private sealed class RejectingEvaluator : Infrastructure.Licensing.ICustomerLicenseRuntimeEvaluator
    {
        public int Calls { get; private set; }

        public Task<Infrastructure.Licensing.CustomerLicenseRuntimeResult> EvaluateCurrentAsync(
            string localInstallationId,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(Infrastructure.Licensing.CustomerLicenseRuntimeResult.Rejected("signature_invalid"));
        }
    }

    [Fact]
    public async Task CompanyBoundProvisioning_IsRejectedAndCreatesNothingWhenTheLicenseIsNotActive()
    {
        await using var fixture = new Fixture();
        var payload = LicensePayloadFor(fixture.Settings.InstallationId, maxUsers: 5, CompanyReference);
        await fixture.SeedAsync(payload);
        var service = fixture.CreateService(
            enforcementEnabled: true,
            seatPayload: payload,
            state: Infrastructure.Licensing.LicenseRuntimeState.Restricted);

        var result = await service.ApplyAsync(fixture.NewPackage("restricted-admin", CompanyReference), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(
            Infrastructure.Licensing.CompanySeatEnforcementService.DenyLicenseNotActive,
            result.ErrorCode);
        Assert.NotNull(result.Acknowledgement);
        await fixture.AssertNothingWasProvisionedAsync();
    }

    [Fact]
    public async Task LegacyProvisioning_IsRejectedFailClosedWhenEnforcementIsEnabled()
    {
        await using var fixture = new Fixture();
        var payload = LicensePayloadFor(fixture.Settings.InstallationId, maxUsers: 5, CompanyReference);
        await fixture.SeedAsync(payload);
        var service = fixture.CreateService(enforcementEnabled: true, seatPayload: payload);

        // A package without a company reference has no signed CompanySetupRecord mapping.
        var result = await service.ApplyAsync(fixture.NewPackage("legacy-admin", companyReference: null), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(
            Infrastructure.Licensing.CompanySeatEnforcementService.DenyCompanyNotProvisioned,
            result.ErrorCode);
        Assert.NotNull(result.Acknowledgement);
        await fixture.AssertNothingWasProvisionedAsync();
    }

    [Fact]
    public async Task SeatService_IsTheFinalAuthorityWhenTheProvisioningResolverWouldAllow()
    {
        await using var fixture = new Fixture();
        var installed = LicensePayloadFor(fixture.Settings.InstallationId, maxUsers: 5, CompanyReference);
        await fixture.SeedAsync(installed);
        // The runtime license state the seat service trusts does not entitle the reference.
        var runtime = LicensePayloadFor(fixture.Settings.InstallationId, maxUsers: 5);
        var service = fixture.CreateService(enforcementEnabled: true, seatPayload: runtime);

        var result = await service.ApplyAsync(fixture.NewPackage("unentitled-admin", CompanyReference), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(
            Infrastructure.Licensing.CompanySeatEnforcementService.DenyEntitlementMissing,
            result.ErrorCode);
        Assert.NotNull(result.Acknowledgement);
        await fixture.AssertNothingWasProvisionedAsync();
    }

    [Fact]
    public async Task RejectedProvisioning_ReplaysTheStoredRejectionWithoutSideEffects()
    {
        await using var fixture = new Fixture();
        var payload = LicensePayloadFor(fixture.Settings.InstallationId, maxUsers: 5, CompanyReference);
        await fixture.SeedAsync(payload);
        var service = fixture.CreateService(
            enforcementEnabled: true,
            seatPayload: payload,
            state: Infrastructure.Licensing.LicenseRuntimeState.Invalid);
        var package = fixture.NewPackage("replay-admin", CompanyReference);

        var first = await service.ApplyAsync(package, TestContext.Current.CancellationToken);
        var second = await service.ApplyAsync(package, TestContext.Current.CancellationToken);

        Assert.False(first.Success);
        Assert.False(second.Success);
        Assert.True(second.Replayed);
        Assert.Equal("provisioning_request_rejected", second.ErrorCode);
        Assert.Equal(first.Acknowledgement!.AcknowledgementJson, second.Acknowledgement!.AcknowledgementJson);
        Assert.Equal(first.Acknowledgement.SignatureBase64, second.Acknowledgement.SignatureBase64);
        await fixture.AssertNothingWasProvisionedAsync();
        // The replay returns the stored rejection; it must not append a second rejection audit row.
        Assert.Equal(1, await fixture.Database.SecurityAuditEvents
            .CountAsync(audit => audit.EventType == "ProvisioningRejected"));
    }

    [Fact]
    public async Task ProvisioningFailsClosedWhenEnforcementIsEnabledButTheSeatServiceIsMissing()
    {
        await using var fixture = new Fixture();
        var payload = LicensePayloadFor(fixture.Settings.InstallationId, maxUsers: 5, CompanyReference);
        await fixture.SeedAsync(payload);
        var service = fixture.CreateService(enforcementEnabled: true, provideSeatService: false);

        var result = await service.ApplyAsync(fixture.NewPackage("no-service-admin", CompanyReference), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("provisioning_seat_enforcement_unavailable", result.ErrorCode);
        Assert.Null(result.Acknowledgement);
        await fixture.AssertNothingWasProvisionedAsync();
    }

    [Fact]
    public async Task DisabledEnforcement_KeepsTheExistingProvisioningBehaviour()
    {
        await using var fixture = new Fixture();
        var payload = LicensePayloadFor(fixture.Settings.InstallationId, maxUsers: 5, CompanyReference);
        await fixture.SeedAsync(payload);
        var service = fixture.CreateService(enforcementEnabled: false, seatPayload: payload);

        var legacy = await service.ApplyAsync(fixture.NewPackage("legacy-ok-admin", companyReference: null), TestContext.Current.CancellationToken);
        var bound = await service.ApplyAsync(fixture.NewPackage("bound-ok-admin", CompanyReference), TestContext.Current.CancellationToken);

        Assert.True(legacy.Success, legacy.ErrorCode);
        Assert.True(bound.Success, bound.ErrorCode);
        Assert.Equal(2, await fixture.Database.Companies.CountAsync());
        Assert.Equal(2, await fixture.Database.UserCompanyMemberships.CountAsync());
    }

    [Fact]
    public async Task SeatLockUnavailable_IsRetryableAndStoresNoRejection()
    {
        await using var fixture = new Fixture();
        var payload = LicensePayloadFor(fixture.Settings.InstallationId, maxUsers: 5, CompanyReference);
        await fixture.SeedAsync(payload);
        var service = fixture.CreateService(
            enforcementEnabled: true,
            seatServiceOverride: new StubSeatService(Infrastructure.Licensing.CompanySeatDecision.Deny(
                Infrastructure.Licensing.CompanySeatEnforcementService.DenyLockUnavailable, null, 0)));

        var result = await service.ApplyAsync(fixture.NewPackage("lock-timeout-admin", CompanyReference), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("provisioning_apply_busy", result.ErrorCode);
        Assert.Null(result.Acknowledgement);
        await fixture.AssertNothingWasProvisionedAsync();
    }

    [Fact]
    public async Task SeatDenialWithoutAStableCode_FailsClosedWithoutStoringARejection()
    {
        await using var fixture = new Fixture();
        var payload = LicensePayloadFor(fixture.Settings.InstallationId, maxUsers: 5, CompanyReference);
        await fixture.SeedAsync(payload);
        var service = fixture.CreateService(
            enforcementEnabled: true,
            seatServiceOverride: new StubSeatService(
                Infrastructure.Licensing.CompanySeatDecision.Deny(string.Empty, null, 0)));

        var result = await service.ApplyAsync(fixture.NewPackage("no-code-admin", CompanyReference), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("provisioning_seat_enforcement_unavailable", result.ErrorCode);
        Assert.Null(result.Acknowledgement);
        await fixture.AssertNothingWasProvisionedAsync();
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

    private sealed class StubSeatService(Infrastructure.Licensing.CompanySeatDecision decision)
        : Infrastructure.Licensing.ICompanySeatEnforcementService
    {
        public Task<Infrastructure.Licensing.CompanySeatDecision> EvaluateAsync(
            Guid companyId, CancellationToken cancellationToken = default) => Task.FromResult(decision);

        public Task<Infrastructure.Licensing.CompanySeatReservation> ReserveAsync(
            Guid companyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Infrastructure.Licensing.CompanySeatReservation(decision, null));

        public Task<Infrastructure.Licensing.CompanySeatReservation> ReserveForProvisioningAsync(
            Guid companyId,
            string? companyReference,
            string installationId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new Infrastructure.Licensing.CompanySeatReservation(decision, null));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ECDsa _vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly ECDsa _acknowledgementKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly IConfiguration _configuration;

        public Fixture()
        {
            Settings = new CustomerProvisioningSettings
            {
                CustomerReference = "customer-seat-unit",
                InstallationId = "installation-seat-unit",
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

            Database = new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                // The apply service always opens a transaction; the InMemory provider only needs
                // to tolerate it. Atomicity is proven on SQL Server, never here.
                .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
                .Options);
        }

        public CustomerProvisioningSettings Settings { get; }

        public Data.DatabaseContext Database { get; }

        public async Task SeedAsync(LicensePayload payload)
        {
            Database.Tenants.Add(new Tenant
            {
                Name = "مشتری آزمون ظرفیت",
                CustomerReference = Settings.CustomerReference,
                IsActive = true,
            });
            Database.PermissionDefinitions.Add(new PermissionDefinition
            {
                Code = "finance.invoice.create",
                Name = "Create invoice",
            });
            var identity = new InstallationIdentity
            {
                InstallationId = Settings.InstallationId,
                KeyId = "identity-key-seat-unit",
                KeyVersion = 1,
                ProviderName = "Microsoft Platform Crypto Provider",
                AssuranceLevel = InstallationIdentity.AssuranceHardwareTpm,
                OsInstallationMarkerDigest = new string('a', 64),
                PublicKeyFingerprint = new string('b', 64),
                PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(new byte[] { 1, 2, 3 }),
                State = InstallationIdentity.StateCurrent,
            };
            Database.InstallationIdentities.Add(identity);
            Database.InstalledLicenses.Add(new InstalledLicense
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
            await Database.SaveChangesAsync();
        }

        public Infrastructure.Licensing.ICompanySeatEnforcementService SeatService(
            LicensePayload? seatPayload,
            Infrastructure.Licensing.LicenseRuntimeState state =
                Infrastructure.Licensing.LicenseRuntimeState.Active,
            bool enabled = true) =>
            new Infrastructure.Licensing.CompanySeatEnforcementService(
                Database,
                new StubLicenseState(new Infrastructure.Licensing.LicenseRuntimeStateSnapshot(
                    state,
                    Infrastructure.Licensing.LicenseDeploymentModes.Dedicated,
                    LicenseStatus.Valid,
                    null,
                    seatPayload,
                    DateTimeOffset.UtcNow)),
                Options.Create(new Infrastructure.Licensing.CompanySeatEnforcementOptions { Enabled = enabled }));

        public CustomerProvisioningApplyService CreateService(
            bool enforcementEnabled,
            bool provideSeatService = true,
            LicensePayload? seatPayload = null,
            Infrastructure.Licensing.LicenseRuntimeState state =
                Infrastructure.Licensing.LicenseRuntimeState.Active,
            Infrastructure.Licensing.ICompanySeatEnforcementService? seatServiceOverride = null,
            bool provideEvaluator = true,
            Infrastructure.Licensing.ICustomerLicenseRuntimeEvaluator? evaluatorOverride = null) =>
            new(
                Database,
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
                licenseEvaluator: evaluatorOverride ?? (provideEvaluator
                    ? new Template.Tests.TestSupport.RowBackedLicenseEvaluator(Database)
                    : null),
                seatEnforcement: seatServiceOverride ??
                    (provideSeatService ? SeatService(seatPayload, state, enforcementEnabled) : null),
                seatEnforcementOptions: Options.Create(
                    new Infrastructure.Licensing.CompanySeatEnforcementOptions { Enabled = enforcementEnabled }));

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

        public async Task AssertNothingWasProvisionedAsync()
        {
            Assert.Equal(0, await Database.Companies.CountAsync());
            Assert.Equal(0, await Database.CompanySetupRecords.CountAsync());
            Assert.Equal(0, await Database.Users.CountAsync());
            Assert.Equal(0, await Database.UserCompanyMemberships.CountAsync());
            Assert.Equal(0, await Database.ProvisioningRequestClaims.CountAsync());
            Assert.Equal(0, await Database.FiscalPeriods.CountAsync());
            Assert.Equal(0, await Database.CompanyRoles.CountAsync());
        }

        public ValueTask DisposeAsync()
        {
            _vendorKey.Dispose();
            _acknowledgementKey.Dispose();
            return Database.DisposeAsync();
        }
    }
}
