extern alias CustomerServer;

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

using CustomerLicensing = CustomerServer::Infrastructure.Licensing;
using CustomerRegistration = CustomerServer::Infrastructure.Licensing.InstallationRegistration;
using CustomerProvisioning = CustomerServer::Infrastructure.Provisioning;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Cross-side end-to-end tests: the real Customer registration service produces, signs and sends
/// the PR #991 envelope, and the real Vendor registration service verifies, decides, persists and
/// signs the answer — no simulated intermediate. In-memory databases stand in for both sides; the
/// SQL Server behavior of the baseline indexes is verified by the CI database checks.
/// </summary>
public sealed class VendorCustomerInstallationRegistrationE2ETests : IDisposable
{
    private static readonly string VendorBaseUrl = "https://vendor.example.com";
    private static readonly string CustomerReference = "customer-ref-e2e-01";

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

    public void Dispose()
    {
        _vendorKey.Dispose();
        _customerDatabase.Dispose();
        _vendorDatabase.Dispose();
    }

    /// <summary>Adapter that lets the Customer HTTP client reach the real Vendor service.</summary>
    private sealed class VendorServiceHttpAdapter(VendorInstallationRegistrationService vendorService) : HttpMessageHandler
    {
        public string? LastEnvelopeJson { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastEnvelopeJson = await request.Content!.ReadAsStringAsync(cancellationToken);
            var envelope = JsonSerializer.Deserialize<InstallationRegistrationRequestEnvelope>(
                LastEnvelopeJson, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var result = await vendorService.ProcessAsync(
                envelope, operatorUserId: null, correlationId: null, cancellationToken);

            if (!result.Succeeded || result.ResponseEnvelopeJson is null)
                return new HttpResponseMessage((HttpStatusCode)result.StatusCode)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(new { error = result.ErrorCode }),
                        Encoding.UTF8, "application/json")
                };

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(result.ResponseEnvelopeJson, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class TestLicenseSigningProvider(
        VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey vendorKey) : ILicenseSigningProvider
    {
        public ValueTask<LicenseSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(LicenseSigningResult.Success(
                vendorKey.KeyId,
                LicenseAlgorithms.EcdsaP256Sha256,
                vendorKey.SignP1363(canonicalPayload.Span)));
    }

    private sealed class TestVendorAuditWriter : IVendorAuditWriter
    {
        public List<string> Actions { get; } = [];

        public Task<VendorAuditWriteResult> AppendAsync(
            VendorAuditWriteRequest request, CancellationToken cancellationToken = default)
        {
            Actions.Add(request.ActionCode);
            return Task.FromResult(new VendorAuditWriteResult(Guid.NewGuid(), "hash", "previous-hash"));
        }
    }

    private VendorInstallationRegistrationService CreateVendorService(TestVendorAuditWriter audit) =>
        new(_vendorDatabase,
            new TestLicenseSigningProvider(_vendorKey),
            audit,
            TimeProvider.System,
            NullLogger<VendorInstallationRegistrationService>.Instance);

    private (CustomerRegistration.CustomerInstallationRegistrationService Service,
        VendorCustomerInstallationRegistrationE2ETestSupport.FakeInventoryCollector Collector,
        VendorServiceHttpAdapter Adapter) CreateCustomerService(
            VendorInstallationRegistrationService vendorService,
            VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey customerKey,
            string installationId,
            CustomerLicensing.LicenseInstallationKeyAssurance assurance,
            CustomerRegistration.InstallationServerInventoryFacts facts,
            DateTimeOffset utcNow)
    {
        var collector = new VendorCustomerInstallationRegistrationE2ETestSupport.FakeInventoryCollector(facts);
        var adapter = new VendorServiceHttpAdapter(vendorService);
        var service = new CustomerRegistration.CustomerInstallationRegistrationService(
            _customerDatabase,
            Options.Create(new CustomerLicensing.WindowsCngLicenseInstallationKeyOptions
            {
                ProviderName = customerKey.Metadata.ProviderName,
                KeyVersion = 1,
            }),
            Options.Create(new CustomerProvisioning.CustomerProvisioningSettings
            {
                InstallationId = installationId,
                CustomerReference = CustomerReference,
            }),
            Options.Create(new CustomerRegistration.InstallationRegistrationOptions
            {
                Enabled = true,
                VendorBaseUrl = VendorBaseUrl,
            }),
            new VendorCustomerInstallationRegistrationE2ETestSupport.FakeInstallationKeyMetadataProvider(customerKey),
            new VendorCustomerInstallationRegistrationE2ETestSupport.FakeInstallationRegistrationSigner(customerKey),
            collector,
            new StaticTrustedKeyResolver(
            [
                new TrustedPublicKey(
                    VendorCustomerInstallationRegistrationE2ETestSupport.VendorKeyId,
                    LicenseAlgorithms.EcdsaP256Sha256,
                    _vendorKey.Metadata.PublicKeySubjectPublicKeyInfo)
            ]),
            new VendorCustomerInstallationRegistrationE2ETestSupport.FakeHttpClientFactory(adapter),
            new VendorCustomerInstallationRegistrationE2ETestSupport.FixedTimeProvider(utcNow),
            NullLogger<CustomerRegistration.CustomerInstallationRegistrationService>.Instance);
        return (service, collector, adapter);
    }

    private async Task SeedEnrolledIdentityAsync(
        string installationId,
        string keyId,
        CustomerLicensing.LicenseInstallationKeyAssurance assurance)
    {
        _customerDatabase.InstallationIdentities.Add(new Domain.InstallationIdentity
        {
            InstallationId = installationId,
            KeyId = keyId,
            KeyVersion = 1,
            ProviderName = assurance == CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm
                ? CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName
                : CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
            AssuranceLevel = assurance.ToString(),
            OsInstallationMarkerDigest = new string('a', 64),
            PublicKeyFingerprint = new string('b', 64),
            PublicKeySubjectPublicKeyInfoBase64 = string.Empty,
            SoftwareProviderRiskAcceptedAtUtc = assurance ==
                CustomerLicensing.LicenseInstallationKeyAssurance.SoftwareProtected
                    ? new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
                    : null,
            State = Domain.InstallationIdentity.StateCurrent,
            ProvisionedAtUtc = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
        });
        await _customerDatabase.SaveChangesAsync();
    }

    [Fact]
    public async Task HardwareTpmInstallation_RegistersAcceptedOnTheVendorAndReplaysIdempotently()
    {
        using var customerKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedEnrolledIdentityAsync(
            "install-e2e-01", customerKey.KeyId, CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        var audit = new TestVendorAuditWriter();
        var vendorService = CreateVendorService(audit);
        var (service, _, adapter) = CreateCustomerService(
            vendorService, customerKey, "install-e2e-01",
            CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm,
            VendorCustomerInstallationRegistrationE2ETestSupport.DefaultFacts,
            DateTimeOffset.UtcNow);

        var outcome = await service.RegisterAsync();

        Assert.True(outcome.Succeeded, outcome.ErrorCode);
        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, outcome.Decision);
        Assert.False(string.IsNullOrWhiteSpace(outcome.VendorInstallationReference));
        Assert.Equal("HardwareTpm", outcome.AssuranceLevel);

        var baseline = await _vendorDatabase.InstallationRegistrations
            .SingleAsync(item => item.InstallationId == "install-e2e-01");
        Assert.Equal(VendorInstallationRegistrationStatuses.Current, baseline.Status);
        Assert.Equal("HardwareTpm", baseline.AssuranceLevel);
        Assert.Equal(1, baseline.BaselineVersion);
        Assert.Contains("vendor.installation-registration.accepted", audit.Actions);

        var consumed = await _vendorDatabase.InstallationRegistrationConsumedRequests
            .SingleAsync(item => item.InstallationId == "install-e2e-01");
        Assert.Equal(baseline.RequestId, consumed.RequestId);

        // A byte-identical re-submission of the same envelope replays the same signed response.
        var originalEnvelopeJson = adapter.LastEnvelopeJson;
        Assert.False(string.IsNullOrWhiteSpace(originalEnvelopeJson));
        var originalEnvelope = JsonSerializer.Deserialize<InstallationRegistrationRequestEnvelope>(
            originalEnvelopeJson!, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var firstProcessed = await vendorService.ProcessAsync(
            originalEnvelope, operatorUserId: null, correlationId: null, CancellationToken.None);
        Assert.True(firstProcessed.Succeeded);
        Assert.True(firstProcessed.Replayed);
        // The replay is the stored signed response: identical signature, identical payload.
        var replayEnvelope = JsonSerializer.Deserialize<InstallationRegistrationResponseEnvelope>(
            firstProcessed.ResponseEnvelopeJson!, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(replayEnvelope);
        Assert.Equal(consumed.SignatureBase64, replayEnvelope!.SignatureBase64);
        Assert.Equal(consumed.ResponseJson, replayEnvelope.ResponseJson);
        Assert.Equal(consumed.ResponseKeyId, replayEnvelope.KeyId);
    }

    [Fact]
    public async Task SoftwareFactUpdate_ProducesANewAcceptedBaselineVersionWithoutANewReference()
    {
        using var customerKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedEnrolledIdentityAsync(
            "install-e2e-02", customerKey.KeyId, CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        var vendorService = CreateVendorService(new TestVendorAuditWriter());
        var (service, _, _) = CreateCustomerService(
            vendorService, customerKey, "install-e2e-02",
            CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm,
            VendorCustomerInstallationRegistrationE2ETestSupport.DefaultFacts,
            DateTimeOffset.UtcNow);

        var first = await service.RegisterAsync();
        Assert.True(first.Succeeded, first.ErrorCode);

        // Only the operating-system build changed (for example a Windows patch).
        _customerDatabase.ChangeTracker.Clear();
        _vendorDatabase.ChangeTracker.Clear();
        var afterPatch = VendorCustomerInstallationRegistrationE2ETestSupport.DefaultFacts with
        {
            OperatingSystemBuild = "26200"
        };
        var (patchedService, _, _) = CreateCustomerService(
            vendorService, customerKey, "install-e2e-02",
            CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm,
            afterPatch,
            DateTimeOffset.UtcNow.AddSeconds(30));

        var second = await patchedService.RegisterAsync();

        Assert.True(second.Succeeded, second.ErrorCode);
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
    public async Task SecondInstallationOfTheSameCustomerReference_GoesToPendingReview()
    {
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
        await SeedEnrolledIdentityAsync(
            "install-e2e-first", firstKey.KeyId, CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedEnrolledIdentityAsync(
            "install-e2e-second", secondKey.KeyId, CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        var vendorService = CreateVendorService(new TestVendorAuditWriter());

        var (firstService, _, _) = CreateCustomerService(
            vendorService, firstKey, "install-e2e-first",
            CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm,
            VendorCustomerInstallationRegistrationE2ETestSupport.DefaultFacts,
            DateTimeOffset.UtcNow);
        var firstOutcome = await firstService.RegisterAsync();
        Assert.True(firstOutcome.Succeeded, firstOutcome.ErrorCode);
        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, firstOutcome.Decision);

        var (secondService, _, _) = CreateCustomerService(
            vendorService, secondKey, "install-e2e-second",
            CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm,
            VendorCustomerInstallationRegistrationE2ETestSupport.DefaultFacts,
            DateTimeOffset.UtcNow);
        var secondOutcome = await secondService.RegisterAsync();

        Assert.True(secondOutcome.Succeeded, secondOutcome.ErrorCode);
        Assert.Equal(InstallationRegistrationContract.DecisionPendingReview, secondOutcome.Decision);
        Assert.Equal(
            VendorInstallationRegistrationDecisionPolicy.SecondServerPendingReview,
            secondOutcome.ErrorCode);
        Assert.Null(secondOutcome.VendorInstallationReference);

        // The first server's baseline is untouched: a pending review is never a lock-out.
        var firstBaseline = await _vendorDatabase.InstallationRegistrations.SingleAsync(
            item => item.InstallationId == "install-e2e-first");
        Assert.Equal(VendorInstallationRegistrationStatuses.Current, firstBaseline.Status);
        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, firstBaseline.Decision);

        var pendingRow = await _vendorDatabase.InstallationRegistrations.SingleAsync(
            item => item.InstallationId == "install-e2e-second");
        Assert.Equal(VendorInstallationRegistrationStatuses.PendingReview, pendingRow.Status);
    }

    [Fact]
    public async Task NoTpmInstallation_RegistersWithHonestSoftwareProtectedAssurance()
    {
        using var customerKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.SoftwareProtected);
        await SeedEnrolledIdentityAsync(
            "install-e2e-soft", customerKey.KeyId,
            CustomerLicensing.LicenseInstallationKeyAssurance.SoftwareProtected);
        var vendorService = CreateVendorService(new TestVendorAuditWriter());
        var (service, _, _) = CreateCustomerService(
            vendorService, customerKey, "install-e2e-soft",
            CustomerLicensing.LicenseInstallationKeyAssurance.SoftwareProtected,
            VendorCustomerInstallationRegistrationE2ETestSupport.DefaultFacts,
            DateTimeOffset.UtcNow);

        var outcome = await service.RegisterAsync();

        Assert.True(outcome.Succeeded, outcome.ErrorCode);
        Assert.Equal("SoftwareProtected", outcome.AssuranceLevel);
        var baseline = await _vendorDatabase.InstallationRegistrations
            .SingleAsync(item => item.InstallationId == "install-e2e-soft");
        Assert.Equal("SoftwareProtected", baseline.AssuranceLevel);
        Assert.Equal(CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
            baseline.ProviderName);
    }

    [Fact]
    public async Task VendorRejectsNonceReuseAcrossDifferentRequests()
    {
        using var customerKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedEnrolledIdentityAsync(
            "install-e2e-replay", customerKey.KeyId,
            CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        var vendorService = CreateVendorService(new TestVendorAuditWriter());
        var (service, _, _) = CreateCustomerService(
            vendorService, customerKey, "install-e2e-replay",
            CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm,
            VendorCustomerInstallationRegistrationE2ETestSupport.DefaultFacts,
            DateTimeOffset.UtcNow);

        Assert.True((await service.RegisterAsync()).Succeeded);

        // A new request reusing the consumed nonce (simulated theft of the nonce) is a conflict.
        var originalConsumed = await _vendorDatabase.InstallationRegistrationConsumedRequests
            .SingleAsync(item => item.InstallationId == "install-e2e-replay");
        var originalEnvelope = await _vendorDatabase.InstallationRegistrations
            .SingleAsync(item => item.InstallationId == "install-e2e-replay");
        var forgedRequest = BuildForgedRequestWithSameNonce(originalEnvelope.RequestId + "-forged", originalConsumed.Nonce, customerKey);
        var forgedJson = InstallationRegistrationContract.SerializeRequest(forgedRequest);
        var forgedEnvelope = new InstallationRegistrationRequestEnvelope(
            FormatVersion: InstallationRegistrationContract.CurrentSchemaVersion,
            KeyId: customerKey.KeyId,
            Algorithm: LicenseAlgorithms.EcdsaP256Sha256,
            RequestJson: forgedJson,
            SignatureBase64: System.Convert.ToBase64String(
                customerKey.SignP1363(Encoding.UTF8.GetBytes(forgedJson))));

        var result = await vendorService.ProcessAsync(
            forgedEnvelope, operatorUserId: null, correlationId: null, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(StatusCodes.Status409Conflict, result.StatusCode);
        Assert.Equal("installation_registration_nonce_reuse", result.ErrorCode);
    }

    private static InstallationRegistrationRequest BuildForgedRequestWithSameNonce(
        string requestId,
        string nonce,
        VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey customerKey)
    {
        var hardware = CustomerRegistration.InstallationRegistrationProfileMapper.MapHardware(
            VendorCustomerInstallationRegistrationE2ETestSupport.DefaultFacts);
        var software = CustomerRegistration.InstallationRegistrationProfileMapper.MapSoftware(
            VendorCustomerInstallationRegistrationE2ETestSupport.DefaultFacts, "1.2.3");
        var request = new InstallationRegistrationRequest(
            SchemaVersion: InstallationRegistrationContract.CurrentSchemaVersion,
            RequestId: requestId,
            Nonce: nonce,
            CustomerReference: CustomerReference,
            InstallationId: "install-e2e-replay",
            ProductCode: "Faranou.CustomerServer",
            ProductVersion: "1.2.3",
            CreatedAtUtc: DateTimeOffset.UtcNow,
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
        return request;
    }
}
