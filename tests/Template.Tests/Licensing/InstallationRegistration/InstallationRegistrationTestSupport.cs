using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Infrastructure.Licensing.InstallationRegistration;

namespace Template.Tests.Licensing.InstallationRegistration;

/// <summary>
/// Shared in-memory signing and fake infrastructure for the installation registration tests. The
/// private test keys never leave the test process; they stand in for the Windows CNG installation
/// key (customer side) and the Vendor license signing key (vendor side).
/// </summary>
public static class InstallationRegistrationTestSupport
{
    public const string CustomerKeyId = "license-install-test-customer-v1";
    public const string VendorKeyId = "vendor-license-signing-test-v1";

    public static readonly InstallationServerInventoryFacts DefaultFacts = new(
        IsWindows: true,
        MachineManufacturer: "Contoso",
        MachineModel: "Precision 5000",
        CpuVendor: "GenuineIntel",
        CpuModel: "Intel(R) Core(TM) i7-10700 CPU @ 2.90GHz",
        LogicalProcessorCount: 16,
        PhysicalMemoryBytes: 34_359_738_368,
        MotherboardManufacturer: "Contoso",
        MotherboardProduct: "0K9T7X",
        BiosVendor: "Contoso",
        BiosVersion: "1.4.9",
        SystemDiskCapacityBytes: 512_110_190_592,
        OperatingSystemName: "Microsoft Windows",
        OperatingSystemVersion: "10.0",
        OperatingSystemBuild: "26100",
        Architecture: "X64",
        DotNetRuntimeVersion: "10.0.3",
        SqlServerProductVersion: "16.0.1000.6",
        SqlServerEdition: "Standard Edition (64-bit)");

    public static InstallationServerInventoryFacts FactsWithOsBuild(string build) =>
        DefaultFacts with { OperatingSystemBuild = build };

    public sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public void Advance(TimeSpan delta) => utcNow += delta;
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    /// <summary>An in-memory ECDSA P-256 key with the public metadata the provisioning result carries.</summary>
    public sealed class TestSigningKey : IDisposable
    {
        private TestSigningKey(ECDsa key, string keyId, WindowsCngLicenseInstallationKeyProvisioningResult metadata)
        {
            Key = key;
            KeyId = keyId;
            Metadata = metadata;
        }

        public ECDsa Key { get; }
        public string KeyId { get; }
        public WindowsCngLicenseInstallationKeyProvisioningResult Metadata { get; }

        public byte[] SignP1363(ReadOnlySpan<byte> payload) =>
            Key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

        public static TestSigningKey CreateInstallationKey(
            string providerName,
            LicenseInstallationKeyAssurance assurance,
            string keyId = CustomerKeyId)
        {
            var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var spki = key.ExportSubjectPublicKeyInfo();
            var fingerprint = System.Convert.ToHexString(SHA256.HashData(spki)).ToLowerInvariant();
            var metadata = new WindowsCngLicenseInstallationKeyProvisioningResult(
                KeyName: "Faranou.License.Installation.test.v1",
                KeyId: keyId,
                ProviderName: providerName,
                Assurance: assurance,
                PublicKeySubjectPublicKeyInfo: spki,
                PublicKeyFingerprint: fingerprint,
                OsInstallationMarkerDigest: new string('a', 64),
                SoftwareProviderRiskAccepted: assurance == LicenseInstallationKeyAssurance.SoftwareProtected);
            return new TestSigningKey(key, keyId, metadata);
        }

        public static TestSigningKey CreateVendorKey(string keyId = VendorKeyId)
        {
            var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var metadata = new WindowsCngLicenseInstallationKeyProvisioningResult(
                KeyName: "vendor-test", KeyId: keyId,
                ProviderName: WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
                Assurance: LicenseInstallationKeyAssurance.SoftwareProtected,
                PublicKeySubjectPublicKeyInfo: key.ExportSubjectPublicKeyInfo(),
                PublicKeyFingerprint: string.Empty,
                OsInstallationMarkerDigest: string.Empty,
                SoftwareProviderRiskAccepted: true);
            return new TestSigningKey(key, keyId, metadata);
        }

        public void Dispose() => Key.Dispose();
    }

    /// <summary>Stands in for the Windows CNG installation key signer.</summary>
    public sealed class FakeInstallationRegistrationSigner(TestSigningKey key) : IInstallationRegistrationSigner
    {
        public List<ReadOnlyMemory<byte>> SignedPayloads { get; } = [];

        public byte[] SignCanonicalRequest(
            string installationId,
            WindowsCngLicenseInstallationKeyOptions options,
            ReadOnlyMemory<byte> canonicalRequestBytes,
            bool softwareProviderRiskConsentRecorded)
        {
            SignedPayloads.Add(canonicalRequestBytes);
            return key.SignP1363(canonicalRequestBytes.Span);
        }
    }

    /// <summary>Stands in for the enrolled installation key metadata provider.</summary>
    public sealed class FakeInstallationKeyMetadataProvider(TestSigningKey key) : ILocalInstallationKeyMetadataProvider
    {
        public WindowsCngLicenseInstallationKeyProvisioningResult ReadExisting(
            string installationId, bool softwareProviderRiskConsentRecorded) => key.Metadata;
    }

    /// <summary>Stands in for the real Windows inventory collector.</summary>
    public sealed class FakeInventoryCollector(InstallationServerInventoryFacts facts) : IInstallationServerInventoryCollector
    {
        public int CollectCount { get; private set; }

        public InstallationServerInventoryFacts Collect(CancellationToken cancellationToken = default)
        {
            CollectCount++;
            return facts;
        }
    }

    /// <summary>
    /// The Vendor side of the test harness: an HTTP handler that receives the signed envelope and
    /// answers with a Vendor-signed contract response. The response builder is replaceable so
    /// tests can simulate binding mismatches, untrusted keys and rejections.
    /// </summary>
    public sealed class FakeVendorRegistrationHandler(
        TestSigningKey vendorKey,
        Func<InstallationRegistrationRequest, InstallationRegistrationResponse>? responseFactory = null)
        : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        public InstallationRegistrationRequest? LastRequest { get; private set; }
        public InstallationRegistrationRequestEnvelope? LastEnvelope { get; private set; }

        private static readonly JsonSerializerOptions WebOptions = new(JsonSerializerDefaults.Web);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            LastEnvelope = JsonSerializer.Deserialize<InstallationRegistrationRequestEnvelope>(body, WebOptions);
            if (LastEnvelope is null)
                return new HttpResponseMessage(HttpStatusCode.BadRequest);

            var parsed = JsonSerializer.Deserialize<InstallationRegistrationRequest>(
                LastEnvelope.RequestJson, WebOptions);
            if (parsed is null)
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            LastRequest = parsed;

            var response = responseFactory is not null
                ? responseFactory(parsed)
                : DefaultAcceptedResponse(parsed);
            var responseJson = InstallationRegistrationContract.SerializeResponse(response);
            var envelope = new InstallationRegistrationResponseEnvelope(
                FormatVersion: InstallationRegistrationContract.CurrentSchemaVersion,
                KeyId: vendorKey.KeyId,
                Algorithm: LicenseAlgorithms.EcdsaP256Sha256,
                ResponseJson: responseJson,
                SignatureBase64: System.Convert.ToBase64String(vendorKey.SignP1363(Encoding.UTF8.GetBytes(responseJson))));

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(envelope, WebOptions), Encoding.UTF8, "application/json")
            };
        }

        public static InstallationRegistrationResponse DefaultAcceptedResponse(InstallationRegistrationRequest request) =>
            new(
                SchemaVersion: InstallationRegistrationContract.CurrentSchemaVersion,
                RequestId: request.RequestId,
                Nonce: request.Nonce,
                CustomerReference: request.CustomerReference,
                InstallationId: request.InstallationId,
                VendorInstallationReference: "registration-test0001",
                HardwareProfileSha256: InstallationRegistrationContract.ComputeHardwareProfileSha256(request.Hardware),
                PublicKeyFingerprintSha256: request.Identity.PublicKeyFingerprintSha256,
                Decision: InstallationRegistrationContract.DecisionAccepted,
                IssuedAtUtc: DateTimeOffset.UtcNow,
                ValidUntilUtc: null,
                ErrorCode: null);
    }

    public sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler) { BaseAddress = new Uri("https://vendor.example.com/") };
    }
}
