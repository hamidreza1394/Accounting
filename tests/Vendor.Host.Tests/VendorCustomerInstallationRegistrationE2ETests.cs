extern alias CustomerServer;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

using CustomerLicensing = CustomerServer::Infrastructure.Licensing;
using CustomerRegistration = CustomerServer::Infrastructure.Licensing.InstallationRegistration;
using CustomerProvisioning = CustomerServer::Infrastructure.Provisioning;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Offline-first cross-side end-to-end tests: the real Customer service exports a signed request
/// file, the real Vendor service verifies/decides/persists/signs the response file, and the real
/// Customer service imports and verifies that response file. No simulated intermediate stands in
/// for either service. In-memory databases stand in for both sides; SQL Server behavior of the
/// indexes, concurrency and Unicode persistence is covered by the SQL Server-gated tests.
/// </summary>
public sealed class VendorCustomerInstallationRegistrationE2ETests : IDisposable
{
    private const string CustomerReference = "customer-ref-e2e-01";
    private static readonly Guid OperatorId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly Data.DatabaseContext _customerDatabase = new(
        new DbContextOptionsBuilder<Data.DatabaseContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly VendorDbContext _vendorDatabase = new(
        new DbContextOptionsBuilder<VendorDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(warnings => warnings.Ignore(
                Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options);
    private readonly VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey _vendorKey =
        VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey.CreateVendorKey();
    private readonly string _exchangeDirectory =
        Path.Combine(Path.GetTempPath(), "faranou-vendor-registration-" + Guid.NewGuid().ToString("N"));
    private InstallationRegistrationRequestEnvelope? lastRequestEnvelope;

    public void Dispose()
    {
        _vendorKey.Dispose();
        _customerDatabase.Dispose();
        _vendorDatabase.Dispose();
        try { Directory.Delete(_exchangeDirectory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class TestLicenseSigningProvider(
        VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey vendorKey,
        bool fail = false) : ILicenseSigningProvider
    {
        public int SignCallCount { get; private set; }

        public ValueTask<LicenseSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken = default)
        {
            SignCallCount++;
            return ValueTask.FromResult(fail
                ? LicenseSigningResult.Failed()
                : LicenseSigningResult.Success(
                    vendorKey.KeyId,
                    LicenseAlgorithms.EcdsaP256Sha256,
                    vendorKey.SignP1363(canonicalPayload.Span)));
        }
    }

    private sealed class TestVendorAuditWriter : IVendorAuditWriter
    {
        public List<VendorAuditWriteRequest> Requests { get; } = [];
        public List<string> Actions => Requests.Select(item => item.ActionCode).ToList();

        public Task<VendorAuditWriteResult> AppendAsync(
            VendorAuditWriteRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(new VendorAuditWriteResult(Guid.NewGuid(), "hash", "previous-hash"));
        }
    }

    private VendorInstallationRegistrationService CreateVendorService(
        TestVendorAuditWriter? audit = null, TestLicenseSigningProvider? signer = null) =>
        new(_vendorDatabase,
            signer ?? new TestLicenseSigningProvider(_vendorKey),
            audit ?? new TestVendorAuditWriter(),
            TimeProvider.System,
            NullLogger<VendorInstallationRegistrationService>.Instance);

    private (CustomerRegistration.CustomerInstallationRegistrationService Service,
        VendorCustomerInstallationRegistrationE2ETestSupport.FakeInstallationRegistrationSigner Signer)
        CreateCustomerService(
            VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey customerKey,
            string installationId,
            VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey? enrolledKey = null,
            CustomerServer::Infrastructure.Licensing.LicenseInstallationKeyAssurance? assurance = null,
            CustomerRegistration.InstallationServerInventoryFacts? facts = null,
            DateTimeOffset? utcNow = null)
    {
        var effectiveKey = enrolledKey ?? customerKey;
        var effectiveAssurance = assurance ?? customerKey.Metadata.Assurance;
        var signer = new VendorCustomerInstallationRegistrationE2ETestSupport.FakeInstallationRegistrationSigner(customerKey);
        var service = new CustomerRegistration.CustomerInstallationRegistrationService(
            _customerDatabase,
            Options.Create(new CustomerLicensing.WindowsCngLicenseInstallationKeyOptions
            {
                ProviderName = customerKey.Metadata.ProviderName,
                KeyVersion = 1,
                MachineKey = true,
            }),
            Options.Create(new CustomerProvisioning.CustomerProvisioningSettings
            {
                InstallationId = installationId,
                CustomerReference = CustomerReference,
            }),
            Options.Create(new CustomerRegistration.InstallationRegistrationOptions
            {
                Enabled = true,
                ExchangeDirectory = _exchangeDirectory,
            }),
            new VendorCustomerInstallationRegistrationE2ETestSupport.FakeInstallationKeyMetadataProvider(effectiveKey),
            signer,
            new VendorCustomerInstallationRegistrationE2ETestSupport.FakeInventoryCollector(
                facts ?? VendorCustomerInstallationRegistrationE2ETestSupport.DefaultFacts),
            new StaticTrustedKeyResolver(
            [
                new TrustedPublicKey(
                    VendorCustomerInstallationRegistrationE2ETestSupport.VendorKeyId,
                    LicenseAlgorithms.EcdsaP256Sha256,
                    _vendorKey.Metadata.PublicKeySubjectPublicKeyInfo)
            ]),
            new VendorCustomerInstallationRegistrationE2ETestSupport.FixedTimeProvider(utcNow ?? DateTimeOffset.UtcNow),
            NullLogger<CustomerRegistration.CustomerInstallationRegistrationService>.Instance);
        return (service, signer);
    }

    private async Task<Guid> SeedEnrolledIdentityAsync(
        string installationId,
        VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey key)
    {
        var assurance = key.Metadata.Assurance;
        var identity = new Domain.InstallationIdentity
        {
            InstallationId = installationId,
            KeyId = key.KeyId,
            KeyVersion = 1,
            ProviderName = key.Metadata.ProviderName,
            AssuranceLevel = assurance.ToString(),
            OsInstallationMarkerDigest = key.Metadata.OsInstallationMarkerDigest,
            PublicKeyFingerprint = key.Metadata.PublicKeyFingerprint,
            PublicKeySubjectPublicKeyInfoBase64 = string.Empty,
            SoftwareProviderRiskAcceptedAtUtc = assurance == CustomerLicensing.LicenseInstallationKeyAssurance.SoftwareProtected
                ? new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
                : null,
            State = Domain.InstallationIdentity.StateCurrent,
            ProvisionedAtUtc = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        _customerDatabase.InstallationIdentities.Add(identity);
        await _customerDatabase.SaveChangesAsync();

        // The registration request resolves its product code from the current installed license
        // payload — a real Vendor catalog product, exactly like the production flow.
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedInstalledLicenseAsync(
            _customerDatabase, identity.Id, installationId,
            VendorCustomerInstallationRegistrationE2ETestSupport.ProductCode,
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        return identity.Id;
    }

    /// <summary>Runs one full offline exchange: Customer export -> Vendor import -> Customer response import.</summary>
    private async Task<CustomerRegistration.CustomerInstallationRegistrationOutcome> RunOfflineExchangeAsync(
        VendorInstallationRegistrationService vendorService,
        CustomerRegistration.CustomerInstallationRegistrationService customerService,
        bool expectAccepted = true)
    {
        var exported = await customerService.ExportRequestAsync();
        Assert.True(exported.Succeeded, exported.ErrorCode);
        Assert.False(exported.AlreadyRegistered);
        Assert.NotNull(exported.FilePath);

        var envelope = VendorCustomerInstallationRegistrationE2ETestSupport.DeserializeRequestEnvelope(exported.FilePath!);
        lastRequestEnvelope = envelope;
        var processed = await vendorService.ProcessAsync(envelope, OperatorId, "corr-e2e", CancellationToken.None);
        Assert.True(processed.Succeeded, processed.ErrorCode);
        Assert.NotNull(processed.ResponseEnvelopeJson);
        if (expectAccepted)
            Assert.Contains(InstallationRegistrationContract.DecisionAccepted, processed.ResponseEnvelopeJson);

        var responseFile = VendorCustomerInstallationRegistrationE2ETestSupport.WriteResponseEnvelopeFile(
            _exchangeDirectory, _vendorKey, processed.ResponseEnvelopeJson!, exported.RequestId!);
        var imported = await customerService.ImportResponseAsync(responseFile);
        Assert.True(imported.Succeeded, imported.ErrorCode);
        return imported;
    }

    [Fact]
    public async Task HardwareTpm_OfflineExchangeAcceptsAndReplaysIdempotently()
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        using var customerKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedEnrolledIdentityAsync("install-e2e-01", customerKey);
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
            _vendorDatabase, CustomerReference, "install-e2e-01", now);
        var audit = new TestVendorAuditWriter();
        var vendorService = CreateVendorService(audit);
        var (customerService, signer) = CreateCustomerService(customerKey, "install-e2e-01", utcNow: now);

        var outcome = await RunOfflineExchangeAsync(vendorService, customerService);

        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, outcome.Decision);
        Assert.Equal("HardwareTpm", outcome.AssuranceLevel);
        Assert.Equal(CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, signer.LastOptions!.ProviderName);

        var baseline = await _vendorDatabase.InstallationRegistrations
            .SingleAsync(item => item.InstallationId == "install-e2e-01");
        Assert.Equal(VendorInstallationRegistrationStatuses.Current, baseline.Status);
        Assert.Equal("HardwareTpm", baseline.AssuranceLevel);
        Assert.Equal(1, baseline.BaselineVersion);
        Assert.Equal(OperatorId, audit.Requests.Single(item =>
            item.ActionCode == "vendor.installation-registration.accepted").ActorUserId);

        var consumed = await _vendorDatabase.InstallationRegistrationConsumedRequests
            .SingleAsync(item => item.InstallationId == "install-e2e-01");
        Assert.Equal(baseline.RequestId, consumed.RequestId);

        // A byte-identical re-import of the same request replays the exact stored signed response.
        var replay = await vendorService.ProcessAsync(
            lastRequestEnvelope!, OperatorId, "corr-replay", CancellationToken.None);
        Assert.True(replay.Succeeded, replay.ErrorCode);
        Assert.True(replay.Replayed);
        var replayEnvelope = JsonSerializer.Deserialize<InstallationRegistrationResponseEnvelope>(
            replay.ResponseEnvelopeJson!, VendorCustomerInstallationRegistrationE2ETestSupport.EnvelopeJsonOptions);
        Assert.Equal(consumed.SignatureBase64, replayEnvelope!.SignatureBase64);
        Assert.Equal(consumed.ResponseJson, replayEnvelope.ResponseJson);
        Assert.Equal(consumed.ResponseKeyId, replayEnvelope.KeyId);
    }

    [Fact]
    public async Task SoftwareFactUpdate_ProducesANewAcceptedBaselineVersionWithoutANewReference()
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        using var customerKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedEnrolledIdentityAsync("install-e2e-02", customerKey);
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
            _vendorDatabase, CustomerReference, "install-e2e-02", now);
        var vendorService = CreateVendorService();
        var (firstService, _) = CreateCustomerService(customerKey, "install-e2e-02", utcNow: now);
        var first = await RunOfflineExchangeAsync(vendorService, firstService);
        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, first.Decision);

        _customerDatabase.ChangeTracker.Clear();
        _vendorDatabase.ChangeTracker.Clear();
        var patchedFacts = VendorCustomerInstallationRegistrationE2ETestSupport.DefaultFacts with
        {
            OperatingSystemBuild = "26200"
        };
        var (patchedService, _) = CreateCustomerService(
            customerKey, "install-e2e-02", facts: patchedFacts, utcNow: now.AddSeconds(1));

        var second = await RunOfflineExchangeAsync(vendorService, patchedService);

        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, second.Decision);
        Assert.Equal(first.VendorInstallationReference, second.VendorInstallationReference);

        var versions = await _vendorDatabase.InstallationRegistrations
            .Where(item => item.InstallationId == "install-e2e-02")
            .OrderBy(item => item.BaselineVersion)
            .ToListAsync();
        Assert.Equal(2, versions.Count);
        Assert.Equal(VendorInstallationRegistrationStatuses.Superseded, versions[0].Status);
        Assert.Equal(VendorInstallationRegistrationStatuses.Current, versions[1].Status);
        Assert.Contains("26200", versions[1].SoftwareProfileJson);
    }

    [Fact]
    public async Task BaselineRollback_S1ToS2ToS1_CreatesANewerAcceptedBaselineVersion()
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        using var customerKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedEnrolledIdentityAsync("install-e2e-rollback", customerKey);
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
            _vendorDatabase, CustomerReference, "install-e2e-rollback", now);
        var vendorService = CreateVendorService();

        // S1 accepted (v1).
        var (s1Service, _) = CreateCustomerService(customerKey, "install-e2e-rollback", utcNow: now);
        var s1 = await RunOfflineExchangeAsync(vendorService, s1Service);
        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, s1.Decision);

        // S2 accepted (v2).
        _customerDatabase.ChangeTracker.Clear();
        _vendorDatabase.ChangeTracker.Clear();
        var s2Facts = VendorCustomerInstallationRegistrationE2ETestSupport.DefaultFacts with { OperatingSystemBuild = "26200" };
        var (s2Service, _) = CreateCustomerService(
            customerKey, "install-e2e-rollback", facts: s2Facts, utcNow: now.AddSeconds(1));
        var s2 = await RunOfflineExchangeAsync(vendorService, s2Service);
        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, s2.Decision);

        // Customer rolls back to S1: a new request must be produced and the Vendor records v3 for S1.
        _customerDatabase.ChangeTracker.Clear();
        _vendorDatabase.ChangeTracker.Clear();
        var (rollbackService, _) = CreateCustomerService(
            customerKey, "install-e2e-rollback", utcNow: now.AddSeconds(2));
        var rolledBack = await RunOfflineExchangeAsync(vendorService, rollbackService);

        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, rolledBack.Decision);
        Assert.Equal(s1.VendorInstallationReference, rolledBack.VendorInstallationReference);

        var versions = await _vendorDatabase.InstallationRegistrations
            .Where(item => item.InstallationId == "install-e2e-rollback")
            .OrderBy(item => item.BaselineVersion)
            .ToListAsync();
        Assert.Equal(3, versions.Count);
        Assert.Equal([VendorInstallationRegistrationStatuses.Superseded,
            VendorInstallationRegistrationStatuses.Superseded,
            VendorInstallationRegistrationStatuses.Current],
            versions.Select(item => item.Status).ToArray());
        Assert.Contains("26200", versions[1].SoftwareProfileJson);
        Assert.Contains("26100", versions[2].SoftwareProfileJson);
        Assert.All(versions, item => Assert.Equal(InstallationRegistrationContract.DecisionAccepted, item.Decision));
    }

    [Fact]
    public async Task SecondInstallationOfTheSameCustomerReference_GoesToPendingReviewAndCanBeResolved()
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        using var firstKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm,
                "license-install-e2e-first-v1");
        using var secondKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm,
                "license-install-e2e-second-v1");
        await SeedEnrolledIdentityAsync("install-e2e-first", firstKey);
        await SeedEnrolledIdentityAsync("install-e2e-second", secondKey);
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
            _vendorDatabase, CustomerReference, "install-e2e-first", now);
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
            _vendorDatabase, CustomerReference, "install-e2e-second", now);
        var audit = new TestVendorAuditWriter();
        var vendorService = CreateVendorService(audit);

        var (firstService, _) = CreateCustomerService(firstKey, "install-e2e-first", utcNow: now);
        var firstOutcome = await RunOfflineExchangeAsync(vendorService, firstService);
        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, firstOutcome.Decision);

        var (secondService, _) = CreateCustomerService(secondKey, "install-e2e-second", utcNow: now);
        var exported = await secondService.ExportRequestAsync();
        Assert.True(exported.Succeeded, exported.ErrorCode);
        var envelope = VendorCustomerInstallationRegistrationE2ETestSupport.DeserializeRequestEnvelope(exported.FilePath!);
        var processed = await vendorService.ProcessAsync(envelope, OperatorId, "corr-second", CancellationToken.None);
        Assert.True(processed.Succeeded, processed.ErrorCode);
        var responseEnvelope = JsonSerializer.Deserialize<InstallationRegistrationResponseEnvelope>(
            processed.ResponseEnvelopeJson!, VendorCustomerInstallationRegistrationE2ETestSupport.EnvelopeJsonOptions)!;
        var response = JsonSerializer.Deserialize<InstallationRegistrationResponse>(
            responseEnvelope.ResponseJson, VendorCustomerInstallationRegistrationE2ETestSupport.EnvelopeJsonOptions)!;
        Assert.Equal(InstallationRegistrationContract.DecisionPendingReview, response.Decision);
        Assert.Equal(VendorInstallationRegistrationDecisionPolicy.SecondServerPendingReview, response.ErrorCode);

        // The first server's baseline is untouched.
        var firstBaseline = await _vendorDatabase.InstallationRegistrations
            .SingleAsync(item => item.InstallationId == "install-e2e-first");
        Assert.Equal(VendorInstallationRegistrationStatuses.Current, firstBaseline.Status);
        var pendingRow = await _vendorDatabase.InstallationRegistrations
            .SingleAsync(item => item.InstallationId == "install-e2e-second");
        Assert.Equal(VendorInstallationRegistrationStatuses.PendingReview, pendingRow.Status);

        // Authorized operator approves the second server; actor and reason are audited.
        var approval = await vendorService.DecidePendingReviewAsync(
            pendingRow.Id, OperatorId, "Approved", "approved second production server", "corr-decision", CancellationToken.None);
        Assert.True(approval.Succeeded, approval.ErrorCode);
        Assert.Equal(VendorInstallationRegistrationStatuses.Current, approval.Status);
        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, approval.Decision);

        _vendorDatabase.ChangeTracker.Clear();
        var resolved = await _vendorDatabase.InstallationRegistrations
            .SingleAsync(item => item.Id == pendingRow.Id);
        Assert.Equal(VendorInstallationRegistrationStatuses.Current, resolved.Status);
        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, resolved.Decision);
        Assert.False(string.IsNullOrWhiteSpace(resolved.VendorInstallationReference));
        var decisionAudit = audit.Requests.Single(item =>
            item.ActionCode == "vendor.installation-registration.review-approved");
        Assert.Equal(OperatorId, decisionAudit.ActorUserId);
        Assert.Contains("approved second production server", decisionAudit.MetadataJson);

        // A second decision on the resolved row is refused.
        var again = await vendorService.DecidePendingReviewAsync(
            pendingRow.Id, OperatorId, "Rejected", "late decision", "corr-decision-2", CancellationToken.None);
        Assert.False(again.Succeeded);
        Assert.Equal(StatusCodes.Status409Conflict, again.StatusCode);
    }

    [Fact]
    public async Task PendingReview_RejectedByOperator_IsRecordedWithoutChangingTheCurrentBaseline()
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        using var firstKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm,
                "license-install-e2e-first-v1");
        using var secondKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm,
                "license-install-e2e-second-v1");
        await SeedEnrolledIdentityAsync("install-e2e-first", firstKey);
        await SeedEnrolledIdentityAsync("install-e2e-second", secondKey);
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
            _vendorDatabase, CustomerReference, "install-e2e-first", now);
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
            _vendorDatabase, CustomerReference, "install-e2e-second", now);
        var audit = new TestVendorAuditWriter();
        var vendorService = CreateVendorService(audit);
        var (firstService, _) = CreateCustomerService(firstKey, "install-e2e-first", utcNow: now);
        await RunOfflineExchangeAsync(vendorService, firstService);

        var (secondService, _) = CreateCustomerService(secondKey, "install-e2e-second", utcNow: now);
        var exported = await secondService.ExportRequestAsync();
        var envelope = VendorCustomerInstallationRegistrationE2ETestSupport.DeserializeRequestEnvelope(exported.FilePath!);
        await vendorService.ProcessAsync(envelope, OperatorId, "corr-second", CancellationToken.None);
        var pendingRow = await _vendorDatabase.InstallationRegistrations
            .SingleAsync(item => item.InstallationId == "install-e2e-second");

        var rejection = await vendorService.DecidePendingReviewAsync(
            pendingRow.Id, OperatorId, "Rejected", "unexpected hardware", "corr-reject", CancellationToken.None);

        Assert.True(rejection.Succeeded, rejection.ErrorCode);
        Assert.Equal(VendorInstallationRegistrationStatuses.Rejected, rejection.Status);
        Assert.Equal(InstallationRegistrationContract.DecisionRejected, rejection.Decision);
        var firstBaseline = await _vendorDatabase.InstallationRegistrations
            .SingleAsync(item => item.InstallationId == "install-e2e-first");
        Assert.Equal(VendorInstallationRegistrationStatuses.Current, firstBaseline.Status);
        Assert.Contains(audit.Requests, item =>
            item.ActionCode == "vendor.installation-registration.review-rejected" &&
            item.ActorUserId == OperatorId &&
            item.MetadataJson!.Contains("unexpected hardware"));
    }

    [Fact]
    public async Task OperatorRejection_IsDeliveredToAFollowUpExchangeWhileTheOriginalReplays()
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        using var firstKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm,
                "license-install-e2e-first-v1");
        using var secondKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm,
                "license-install-e2e-second-v1");
        await SeedEnrolledIdentityAsync("install-e2e-first", firstKey);
        await SeedEnrolledIdentityAsync("install-e2e-second", secondKey);
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
            _vendorDatabase, CustomerReference, "install-e2e-first", now);
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
            _vendorDatabase, CustomerReference, "install-e2e-second", now);
        var vendorService = CreateVendorService();
        var (firstService, _) = CreateCustomerService(firstKey, "install-e2e-first", utcNow: now);
        await RunOfflineExchangeAsync(vendorService, firstService);

        var (secondService, _) = CreateCustomerService(secondKey, "install-e2e-second", utcNow: now);
        var exported = await secondService.ExportRequestAsync();
        Assert.True(exported.Succeeded, exported.ErrorCode);
        var originalEnvelope = VendorCustomerInstallationRegistrationE2ETestSupport.DeserializeRequestEnvelope(exported.FilePath!);
        var originalProcessed = await vendorService.ProcessAsync(originalEnvelope, OperatorId, "corr-second", CancellationToken.None);
        Assert.True(originalProcessed.Succeeded, originalProcessed.ErrorCode);
        var pendingRow = await _vendorDatabase.InstallationRegistrations
            .SingleAsync(item => item.InstallationId == "install-e2e-second");

        var rejection = await vendorService.DecidePendingReviewAsync(
            pendingRow.Id, OperatorId, "Rejected", "دستگاه تأیید نشده است", "corr-reject", CancellationToken.None);
        Assert.True(rejection.Succeeded, rejection.ErrorCode);
        Assert.Equal(VendorInstallationRegistrationStatuses.Rejected, rejection.Status);

        // 1) The original exchange still replays its stored PendingReview response byte-for-byte.
        var replay = await vendorService.ProcessAsync(originalEnvelope, OperatorId, "corr-replay", CancellationToken.None);
        Assert.True(replay.Succeeded, replay.ErrorCode);
        Assert.True(replay.Replayed);
        Assert.Contains(InstallationRegistrationContract.DecisionPendingReview, replay.ResponseEnvelopeJson);

        // 2) A fresh export of the same identity receives the signed terminal rejection instead of
        // a new PendingReview row — the customer learns the final decision.
        _customerDatabase.ChangeTracker.Clear();
        _vendorDatabase.ChangeTracker.Clear();
        var followUp = await secondService.ExportRequestAsync();
        Assert.True(followUp.Succeeded, followUp.ErrorCode);
        Assert.NotEqual(originalEnvelope.RequestJson, VendorCustomerInstallationRegistrationE2ETestSupport
            .DeserializeRequestEnvelope(followUp.FilePath!).RequestJson);
        var followUpEnvelope = VendorCustomerInstallationRegistrationE2ETestSupport.DeserializeRequestEnvelope(followUp.FilePath!);
        var followUpProcessed = await vendorService.ProcessAsync(followUpEnvelope, OperatorId, "corr-followup", CancellationToken.None);
        Assert.True(followUpProcessed.Succeeded, followUpProcessed.ErrorCode);
        var followUpResponseEnvelope = JsonSerializer.Deserialize<InstallationRegistrationResponseEnvelope>(
            followUpProcessed.ResponseEnvelopeJson!, VendorCustomerInstallationRegistrationE2ETestSupport.EnvelopeJsonOptions)!;
        var followUpResponse = JsonSerializer.Deserialize<InstallationRegistrationResponse>(
            followUpResponseEnvelope.ResponseJson, VendorCustomerInstallationRegistrationE2ETestSupport.EnvelopeJsonOptions)!;
        Assert.Equal(InstallationRegistrationContract.DecisionRejected, followUpResponse.Decision);
        Assert.Equal("installation_registration_rejected_by_operator", followUpResponse.ErrorCode);
        Assert.Null(followUpResponse.BaselineVersion);

        // No duplicate PendingReview row was recorded; the rejected row stays terminal.
        var rows = await _vendorDatabase.InstallationRegistrations
            .Where(item => item.InstallationId == "install-e2e-second").ToListAsync();
        Assert.Single(rows);
        Assert.Equal(VendorInstallationRegistrationStatuses.Rejected, rows.Single().Status);

        // 3) The customer imports the signed rejection and records it durably.
        var rejectionFile = VendorCustomerInstallationRegistrationE2ETestSupport.WriteResponseEnvelopeFile(
            _exchangeDirectory, _vendorKey, followUpProcessed.ResponseEnvelopeJson!, followUp.RequestId!);
        var imported = await secondService.ImportResponseAsync(rejectionFile);
        Assert.True(imported.Succeeded, imported.ErrorCode);
        Assert.Equal(InstallationRegistrationContract.DecisionRejected, imported.Decision);
        Assert.Equal("installation_registration_rejected_by_operator", imported.ErrorCode);

        // 4) Re-importing the consumed rejection returns the recorded outcome (never a second accept).
        var reImported = await secondService.ImportResponseAsync(rejectionFile);
        Assert.True(reImported.Succeeded, reImported.ErrorCode);
        Assert.True(reImported.AlreadyRegistered);
        Assert.Equal(InstallationRegistrationContract.DecisionRejected, reImported.Decision);
    }

    [Fact]
    public async Task OutOfOrderResponseImports_CanNeverRestoreAnOlderBaseline()
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        using var customerKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedEnrolledIdentityAsync("install-e2e-reorder", customerKey);
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
            _vendorDatabase, CustomerReference, "install-e2e-reorder", now);
        var vendorService = CreateVendorService();

        // S1 accepted (v1), S2 accepted (v2) — both request files stay in the exchange directory.
        var (s1Service, _) = CreateCustomerService(customerKey, "install-e2e-reorder", utcNow: now);
        var s1Export = await s1Service.ExportRequestAsync();
        Assert.True(s1Export.Succeeded, s1Export.ErrorCode);
        var s1Envelope = VendorCustomerInstallationRegistrationE2ETestSupport.DeserializeRequestEnvelope(s1Export.FilePath!);
        var s1Processed = await vendorService.ProcessAsync(s1Envelope, OperatorId, "corr-s1", CancellationToken.None);
        Assert.True(s1Processed.Succeeded, s1Processed.ErrorCode);

        _customerDatabase.ChangeTracker.Clear();
        _vendorDatabase.ChangeTracker.Clear();
        var s2Facts = VendorCustomerInstallationRegistrationE2ETestSupport.DefaultFacts with { OperatingSystemBuild = "26200" };
        var (s2Service, _) = CreateCustomerService(customerKey, "install-e2e-reorder", facts: s2Facts, utcNow: now.AddSeconds(1));
        var s2Export = await s2Service.ExportRequestAsync();
        Assert.True(s2Export.Succeeded, s2Export.ErrorCode);
        var s2Envelope = VendorCustomerInstallationRegistrationE2ETestSupport.DeserializeRequestEnvelope(s2Export.FilePath!);
        var s2Processed = await vendorService.ProcessAsync(s2Envelope, OperatorId, "corr-s2", CancellationToken.None);
        Assert.True(s2Processed.Succeeded, s2Processed.ErrorCode);

        // The customer imports the NEWER response first, then the OLDER one.
        var s2File = VendorCustomerInstallationRegistrationE2ETestSupport.WriteResponseEnvelopeFile(
            _exchangeDirectory, _vendorKey, s2Processed.ResponseEnvelopeJson!, s2Export.RequestId!);
        var s2Import = await s2Service.ImportResponseAsync(s2File);
        Assert.True(s2Import.Succeeded, s2Import.ErrorCode);

        var s1File = VendorCustomerInstallationRegistrationE2ETestSupport.WriteResponseEnvelopeFile(
            _exchangeDirectory, _vendorKey, s1Processed.ResponseEnvelopeJson!, s1Export.RequestId!);
        var s1Import = await s1Service.ImportResponseAsync(s1File);
        Assert.True(s1Import.Succeeded, s1Import.ErrorCode);

        // The Vendor-signed baseline version decides: the S2 acceptance (v2) stays the latest
        // baseline even though the older S1 response was imported last.
        _customerDatabase.ChangeTracker.Clear();
        var latestCheck = await s2Service.ExportRequestAsync();
        Assert.True(latestCheck.Succeeded, latestCheck.ErrorCode);
        Assert.True(latestCheck.AlreadyRegistered);
        Assert.Equal(s2Import.VendorInstallationReference, latestCheck.VendorInstallationReference);

        // And the older S1 facts are NOT considered registered: a fresh request is produced so the
        // Vendor can decide about the rolled-back software profile.
        var s1Check = await s1Service.ExportRequestAsync();
        Assert.True(s1Check.Succeeded, s1Check.ErrorCode);
        Assert.False(s1Check.AlreadyRegistered);
    }

    [Fact]
    public async Task IdenticalImportTimestamps_OrderIsDecidedByTheVendorSignedBaselineVersion()
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        using var customerKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedEnrolledIdentityAsync("install-e2e-sametime", customerKey);
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
            _vendorDatabase, CustomerReference, "install-e2e-sametime", now);
        var vendorService = CreateVendorService();

        var (s1Service, _) = CreateCustomerService(customerKey, "install-e2e-sametime", utcNow: now);
        var s1Export = await s1Service.ExportRequestAsync();
        Assert.True(s1Export.Succeeded, s1Export.ErrorCode);
        var s1Envelope = VendorCustomerInstallationRegistrationE2ETestSupport.DeserializeRequestEnvelope(s1Export.FilePath!);
        var s1Processed = await vendorService.ProcessAsync(s1Envelope, OperatorId, "corr-s1", CancellationToken.None);
        Assert.True(s1Processed.Succeeded, s1Processed.ErrorCode);

        _customerDatabase.ChangeTracker.Clear();
        _vendorDatabase.ChangeTracker.Clear();
        var s2Facts = VendorCustomerInstallationRegistrationE2ETestSupport.DefaultFacts with { OperatingSystemBuild = "26200" };
        var (s2Service, _) = CreateCustomerService(customerKey, "install-e2e-sametime", facts: s2Facts, utcNow: now.AddSeconds(1));
        var s2Export = await s2Service.ExportRequestAsync();
        Assert.True(s2Export.Succeeded, s2Export.ErrorCode);
        var s2Envelope = VendorCustomerInstallationRegistrationE2ETestSupport.DeserializeRequestEnvelope(s2Export.FilePath!);
        var s2Processed = await vendorService.ProcessAsync(s2Envelope, OperatorId, "corr-s2", CancellationToken.None);
        Assert.True(s2Processed.Succeeded, s2Processed.ErrorCode);

        // Both responses are imported with the exact same local timestamp (FixedTimeProvider):
        // ordering must come from the Vendor-signed baseline version, not the audit timestamp or
        // the row id.
        var fixedClock = now.AddHours(1);
        var s2File = VendorCustomerInstallationRegistrationE2ETestSupport.WriteResponseEnvelopeFile(
            _exchangeDirectory, _vendorKey, s2Processed.ResponseEnvelopeJson!, s2Export.RequestId!);
        var (s2ImportService, _) = CreateCustomerService(customerKey, "install-e2e-sametime", facts: s2Facts, utcNow: fixedClock);
        var s2Import = await s2ImportService.ImportResponseAsync(s2File);
        Assert.True(s2Import.Succeeded, s2Import.ErrorCode);

        var s1File = VendorCustomerInstallationRegistrationE2ETestSupport.WriteResponseEnvelopeFile(
            _exchangeDirectory, _vendorKey, s1Processed.ResponseEnvelopeJson!, s1Export.RequestId!);
        var (s1ImportService, _) = CreateCustomerService(customerKey, "install-e2e-sametime", utcNow: fixedClock);
        var s1Import = await s1ImportService.ImportResponseAsync(s1File);
        Assert.True(s1Import.Succeeded, s1Import.ErrorCode);

        _customerDatabase.ChangeTracker.Clear();
        var latestCheck = await s2ImportService.ExportRequestAsync();
        Assert.True(latestCheck.Succeeded, latestCheck.ErrorCode);
        Assert.True(latestCheck.AlreadyRegistered);
        Assert.Equal(s2Import.VendorInstallationReference, latestCheck.VendorInstallationReference);
    }

    [Fact]
    public async Task NoTpmInstallation_RegistersWithHonestSoftwareProtectedAssurance()
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        using var customerKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.SoftwareProtected);
        await SeedEnrolledIdentityAsync("install-e2e-soft", customerKey);
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
            _vendorDatabase, CustomerReference, "install-e2e-soft", now);
        var vendorService = CreateVendorService();
        var (service, signer) = CreateCustomerService(customerKey, "install-e2e-soft", utcNow: now);

        var outcome = await RunOfflineExchangeAsync(vendorService, service);

        Assert.Equal("SoftwareProtected", outcome.AssuranceLevel);
        Assert.Equal(CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName, signer.LastOptions!.ProviderName);
        var baseline = await _vendorDatabase.InstallationRegistrations
            .SingleAsync(item => item.InstallationId == "install-e2e-soft");
        Assert.Equal("SoftwareProtected", baseline.AssuranceLevel);
        Assert.Equal(CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
            baseline.ProviderName);
    }

    [Fact]
    public async Task UntrustedCustomerReference_IsRejectedBeforeAnyBaseline()
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        using var customerKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedEnrolledIdentityAsync("install-unknown", customerKey);
        var vendorService = CreateVendorService();
        var (service, _) = CreateCustomerService(customerKey, "install-unknown", utcNow: now);
        var exported = await service.ExportRequestAsync();
        var envelope = VendorCustomerInstallationRegistrationE2ETestSupport.DeserializeRequestEnvelope(exported.FilePath!);

        var processed = await vendorService.ProcessAsync(envelope, OperatorId, "corr-unknown", CancellationToken.None);

        Assert.False(processed.Succeeded);
        Assert.Equal(StatusCodes.Status403Forbidden, processed.StatusCode);
        Assert.Equal("installation_registration_customer_not_trusted", processed.ErrorCode);
        Assert.Empty(await _vendorDatabase.InstallationRegistrations.ToListAsync());
    }

    [Fact]
    public async Task CustomerWithoutValidLicenseOrProvisioning_IsRejectedBeforeAnyBaseline()
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        using var customerKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedEnrolledIdentityAsync("install-unauthorized", customerKey);
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
            _vendorDatabase, CustomerReference, "install-unauthorized", now,
            includeLicense: false, includeProvisioning: false);
        var vendorService = CreateVendorService();
        var (service, _) = CreateCustomerService(customerKey, "install-unauthorized", utcNow: now);
        var exported = await service.ExportRequestAsync();
        var envelope = VendorCustomerInstallationRegistrationE2ETestSupport.DeserializeRequestEnvelope(exported.FilePath!);

        var processed = await vendorService.ProcessAsync(envelope, OperatorId, "corr-unauthorized", CancellationToken.None);

        Assert.False(processed.Succeeded);
        Assert.Equal(StatusCodes.Status403Forbidden, processed.StatusCode);
        Assert.Equal("installation_registration_customer_authorization_missing", processed.ErrorCode);
        Assert.Empty(await _vendorDatabase.InstallationRegistrations.ToListAsync());
    }

    [Fact]
    public async Task ConfirmedProvisioningRecord_IsAValidCustomerBinding()
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        using var customerKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedEnrolledIdentityAsync("install-provisioned", customerKey);
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
            _vendorDatabase, CustomerReference, "install-provisioned", now,
            includeLicense: false, includeProvisioning: true);
        var vendorService = CreateVendorService();
        var (service, _) = CreateCustomerService(customerKey, "install-provisioned", utcNow: now);

        var outcome = await RunOfflineExchangeAsync(vendorService, service);

        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, outcome.Decision);
    }

    [Fact]
    public async Task CustomerWithZeroLicensesARefused()
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        using var customerKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedEnrolledIdentityAsync("install-missing-license", customerKey);
        // Customer exists, but the requested installation belongs to a different customer.
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
            _vendorDatabase, CustomerReference, "some-other-installation", now);
        var vendorService = CreateVendorService();
        var (service, _) = CreateCustomerService(customerKey, "install-missing-license", utcNow: now);
        var exported = await service.ExportRequestAsync();
        var envelope = VendorCustomerInstallationRegistrationE2ETestSupport.DeserializeRequestEnvelope(exported.FilePath!);

        var processed = await vendorService.ProcessAsync(envelope, OperatorId, "corr-scope", CancellationToken.None);

        Assert.False(processed.Succeeded);
        Assert.Equal("installation_registration_installation_not_registered", processed.ErrorCode);
        Assert.Empty(await _vendorDatabase.InstallationRegistrations.ToListAsync());
    }

    [Fact]
    public async Task VendorRejectsNonceReuseAcrossDifferentRequests()
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        using var customerKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedEnrolledIdentityAsync("install-e2e-replay", customerKey);
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
            _vendorDatabase, CustomerReference, "install-e2e-replay", now);
        var vendorService = CreateVendorService();
        var (service, _) = CreateCustomerService(customerKey, "install-e2e-replay", utcNow: now);
        var exported = await service.ExportRequestAsync();
        Assert.True(exported.Succeeded, exported.ErrorCode);
        var initialEnvelope = VendorCustomerInstallationRegistrationE2ETestSupport.DeserializeRequestEnvelope(exported.FilePath!);
        var initial = await vendorService.ProcessAsync(initialEnvelope, OperatorId, "corr-initial", CancellationToken.None);
        Assert.True(initial.Succeeded, initial.ErrorCode);

        var originalConsumed = await _vendorDatabase.InstallationRegistrationConsumedRequests
            .SingleAsync(item => item.InstallationId == "install-e2e-replay");
        var forgedRequest = BuildForgedRequestWithSameNonce(
            originalConsumed.RequestId + "-forged", originalConsumed.Nonce, customerKey, now);
        var forgedJson = InstallationRegistrationContract.SerializeRequest(forgedRequest);
        var forgedEnvelope = new InstallationRegistrationRequestEnvelope(
            FormatVersion: InstallationRegistrationContract.CurrentSchemaVersion,
            KeyId: customerKey.KeyId,
            Algorithm: LicenseAlgorithms.EcdsaP256Sha256,
            RequestJson: forgedJson,
            SignatureBase64: System.Convert.ToBase64String(
                customerKey.SignP1363(Encoding.UTF8.GetBytes(forgedJson))));

        var result = await vendorService.ProcessAsync(
            forgedEnvelope, OperatorId, "corr-nonce", CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(StatusCodes.Status409Conflict, result.StatusCode);
        Assert.Equal("installation_registration_nonce_reuse", result.ErrorCode);
    }

    [Fact]
    public async Task VendorRequestIdConflictWithDifferentContent_Returns409()
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        using var customerKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedEnrolledIdentityAsync("install-e2e-conflict", customerKey);
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
            _vendorDatabase, CustomerReference, "install-e2e-conflict", now);
        var vendorService = CreateVendorService();
        var (service, _) = CreateCustomerService(customerKey, "install-e2e-conflict", utcNow: now);
        var exported = await service.ExportRequestAsync();
        var envelope = VendorCustomerInstallationRegistrationE2ETestSupport.DeserializeRequestEnvelope(exported.FilePath!);
        var first = await vendorService.ProcessAsync(envelope, OperatorId, "corr-1", CancellationToken.None);
        Assert.True(first.Succeeded, first.ErrorCode);

        var parsed = JsonSerializer.Deserialize<InstallationRegistrationRequest>(
            envelope.RequestJson, VendorCustomerInstallationRegistrationE2ETestSupport.EnvelopeJsonOptions)!;
        var changed = parsed with { RequestId = parsed.RequestId, Nonce = System.Convert.ToBase64String(new byte[32]) };
        var changedJson = InstallationRegistrationContract.SerializeRequest(changed);
        var changedEnvelope = envelope with
        {
            RequestJson = changedJson,
            SignatureBase64 = System.Convert.ToBase64String(
                customerKey.SignP1363(Encoding.UTF8.GetBytes(changedJson))),
        };

        var second = await vendorService.ProcessAsync(changedEnvelope, OperatorId, "corr-2", CancellationToken.None);

        Assert.False(second.Succeeded);
        Assert.Equal(StatusCodes.Status409Conflict, second.StatusCode);
        Assert.Equal("installation_registration_request_id_conflict", second.ErrorCode);
    }

    [Fact]
    public async Task SigningFailure_RollsBackSoTheRequestIsNotConsumedAndCanBeRetried()
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        using var customerKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedEnrolledIdentityAsync("install-e2e-signfail", customerKey);
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
            _vendorDatabase, CustomerReference, "install-e2e-signfail", now);
        var failingVendor = CreateVendorService(signer: new TestLicenseSigningProvider(_vendorKey, fail: true));
        var vendorService = CreateVendorService();
        var (service, _) = CreateCustomerService(customerKey, "install-e2e-signfail", utcNow: now);
        var exported = await service.ExportRequestAsync();
        var envelope = VendorCustomerInstallationRegistrationE2ETestSupport.DeserializeRequestEnvelope(exported.FilePath!);

        var failed = await failingVendor.ProcessAsync(envelope, OperatorId, "corr-fail", CancellationToken.None);

        Assert.False(failed.Succeeded);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, failed.StatusCode);
        Assert.Empty(await _vendorDatabase.InstallationRegistrations.ToListAsync());
        Assert.Empty(await _vendorDatabase.InstallationRegistrationConsumedRequests.ToListAsync());

        var retry = await vendorService.ProcessAsync(envelope, OperatorId, "corr-retry", CancellationToken.None);
        Assert.True(retry.Succeeded, retry.ErrorCode);
        Assert.False(retry.Replayed);
    }

    [Fact]
    public async Task HardwareChange_GoesToPendingReviewWithoutSupersedingTheCurrentBaseline()
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        using var customerKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedEnrolledIdentityAsync("install-e2e-hardware", customerKey);
        await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
            _vendorDatabase, CustomerReference, "install-e2e-hardware", now);
        var vendorService = CreateVendorService();

        var (firstService, _) = CreateCustomerService(customerKey, "install-e2e-hardware", utcNow: now);
        var first = await RunOfflineExchangeAsync(vendorService, firstService);
        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, first.Decision);

        // A RAM change alters the hardware profile; it must never become a hard lock by itself.
        _customerDatabase.ChangeTracker.Clear();
        _vendorDatabase.ChangeTracker.Clear();
        var changedRam = VendorCustomerInstallationRegistrationE2ETestSupport.DefaultFacts with
        {
            PhysicalMemoryBytes = 68_719_476_736
        };
        var (changedService, _) = CreateCustomerService(
            customerKey, "install-e2e-hardware", facts: changedRam, utcNow: now.AddSeconds(1));
        var exported = await changedService.ExportRequestAsync();
        var envelope = VendorCustomerInstallationRegistrationE2ETestSupport.DeserializeRequestEnvelope(exported.FilePath!);

        var processed = await vendorService.ProcessAsync(envelope, OperatorId, "corr-hw", CancellationToken.None);

        Assert.True(processed.Succeeded, processed.ErrorCode);
        var responseEnvelope = JsonSerializer.Deserialize<InstallationRegistrationResponseEnvelope>(
            processed.ResponseEnvelopeJson!, VendorCustomerInstallationRegistrationE2ETestSupport.EnvelopeJsonOptions)!;
        var response = JsonSerializer.Deserialize<InstallationRegistrationResponse>(
            responseEnvelope.ResponseJson, VendorCustomerInstallationRegistrationE2ETestSupport.EnvelopeJsonOptions)!;
        Assert.Equal(InstallationRegistrationContract.DecisionPendingReview, response.Decision);
        Assert.Equal(VendorInstallationRegistrationDecisionPolicy.HardwareChangePendingReview, response.ErrorCode);

        var rows = await _vendorDatabase.InstallationRegistrations
            .Where(item => item.InstallationId == "install-e2e-hardware")
            .OrderBy(item => item.BaselineVersion)
            .ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal(VendorInstallationRegistrationStatuses.Current, rows[0].Status);
        Assert.Equal(VendorInstallationRegistrationStatuses.PendingReview, rows[1].Status);
    }

    private static InstallationRegistrationRequest BuildForgedRequestWithSameNonce(
        string requestId,
        string nonce,
        VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey customerKey,
        DateTimeOffset now)
    {
        var hardware = CustomerRegistration.InstallationRegistrationProfileMapper.MapHardware(
            VendorCustomerInstallationRegistrationE2ETestSupport.DefaultFacts);
        var software = CustomerRegistration.InstallationRegistrationProfileMapper.MapSoftware(
            VendorCustomerInstallationRegistrationE2ETestSupport.DefaultFacts, "1.2.3");
        return new InstallationRegistrationRequest(
            SchemaVersion: InstallationRegistrationContract.CurrentSchemaVersion,
            RequestId: requestId,
            Nonce: nonce,
            CustomerReference: CustomerReference,
            InstallationId: "install-e2e-replay",
            ProductCode: VendorCustomerInstallationRegistrationE2ETestSupport.ProductCode,
            ProductVersion: "1.2.3",
            CreatedAtUtc: now,
            Identity: new InstallationIdentityPublicMetadata(
                KeyId: customerKey.KeyId,
                KeyVersion: 1,
                ProviderName: customerKey.Metadata.ProviderName,
                AssuranceLevel: "HardwareTpm",
                PublicKeyFingerprintSha256: customerKey.Metadata.PublicKeyFingerprint,
                PublicKeySubjectPublicKeyInfoBase64: System.Convert.ToBase64String(
                    customerKey.Metadata.PublicKeySubjectPublicKeyInfo),
                OsInstallationMarkerDigestSha256: customerKey.Metadata.OsInstallationMarkerDigest),
            Hardware: hardware,
            Software: software);
    }
}
