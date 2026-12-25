using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Infrastructure.Licensing.InstallationRegistration;

namespace Template.Tests.Licensing.InstallationRegistration;

/// <summary>
/// Shared in-memory signing infrastructure for the offline-first installation registration tests.
/// The private test keys never leave the test process; they stand in for the Windows CNG
/// installation key (customer side) and the Vendor license signing key (vendor side).
/// </summary>
public static class InstallationRegistrationTestSupport
{
    public const string CustomerKeyId = "license-install-test-customer-v1";
    public const string VendorKeyId = "vendor-license-signing-test-v1";

    public static readonly JsonSerializerOptions EnvelopeJsonOptions = new(JsonSerializerDefaults.Web);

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
            string keyId = CustomerKeyId,
            string osMarker = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")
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
                OsInstallationMarkerDigest: osMarker,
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

    /// <summary>Stands in for the Windows CNG installation key signer and records the exact options used.</summary>
    public sealed class FakeInstallationRegistrationSigner : IInstallationRegistrationSigner
    {
        private readonly TestSigningKey? _key;

        public FakeInstallationRegistrationSigner(TestSigningKey? key = null) => _key = key;

        public List<ReadOnlyMemory<byte>> SignedPayloads { get; } = [];
        public WindowsCngLicenseInstallationKeyOptions? LastOptions { get; private set; }
        public bool? LastSoftwareConsent { get; private set; }

        public byte[] SignCanonicalRequest(
            string installationId,
            WindowsCngLicenseInstallationKeyOptions options,
            ReadOnlyMemory<byte> canonicalRequestBytes,
            bool softwareProviderRiskConsentRecorded)
        {
            if (_key is null)
                throw new PlatformNotSupportedException("No signing key is available in this test.");
            if (!string.Equals(options.ProviderName, _key.Metadata.ProviderName, StringComparison.Ordinal))
                throw new CryptographicException("The selected provider does not hold the installation key.");
            LastOptions = options;
            LastSoftwareConsent = softwareProviderRiskConsentRecorded;
            SignedPayloads.Add(canonicalRequestBytes);
            return _key.SignP1363(canonicalRequestBytes.Span);
        }
    }

    /// <summary>Stands in for the enrolled installation key metadata provider.</summary>
    public sealed class FakeInstallationKeyMetadataProvider : ILocalInstallationKeyMetadataProvider
    {
        private readonly TestSigningKey? _key;
        private readonly bool _throw;

        public FakeInstallationKeyMetadataProvider(TestSigningKey? key, bool @throw = false)
        {
            _key = key;
            _throw = @throw;
        }

        public Task<WindowsCngLicenseInstallationKeyProvisioningResult> ReadExistingAsync(
            string installationId, bool softwareProviderRiskConsentRecorded,
            CancellationToken cancellationToken = default)
        {
            if (_throw || _key is null)
                throw new CryptographicException("simulated unavailable key");
            return Task.FromResult(_key.Metadata);
        }
    }

    /// <summary>Metadata provider returning a different provider than the enrolled identity records.</summary>
    public sealed class MismatchedProviderMetadataProvider(
        WindowsCngLicenseInstallationKeyProvisioningResult metadata) : ILocalInstallationKeyMetadataProvider
    {
        public Task<WindowsCngLicenseInstallationKeyProvisioningResult> ReadExistingAsync(
            string installationId, bool softwareProviderRiskConsentRecorded,
            CancellationToken cancellationToken = default) => Task.FromResult(metadata);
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

    public static string WriteResponseFile(
        string exchangeDirectory,
        TestSigningKey vendorKey,
        InstallationRegistrationRequest request,
        Func<InstallationRegistrationRequest, InstallationRegistrationResponse>? responseFactory = null,
        string? fileName = null)
    {
        var response = responseFactory is not null
            ? responseFactory(request)
            : DefaultAcceptedResponse(request);
        var responseJson = InstallationRegistrationContract.SerializeResponse(response);
        var envelope = new InstallationRegistrationResponseEnvelope(
            FormatVersion: InstallationRegistrationContract.CurrentSchemaVersion,
            KeyId: vendorKey.KeyId,
            Algorithm: LicenseAlgorithms.EcdsaP256Sha256,
            ResponseJson: responseJson,
            SignatureBase64: System.Convert.ToBase64String(
                vendorKey.SignP1363(Encoding.UTF8.GetBytes(responseJson))));

        var directory = Path.Combine(exchangeDirectory, "responses");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory,
            fileName ?? $"installation-registration-response-{response.RequestId}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(envelope, EnvelopeJsonOptions));
        return path;
    }

    public static InstallationRegistrationResponse DefaultAcceptedResponse(
        InstallationRegistrationRequest request) =>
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
            IssuedAtUtc: request.CreatedAtUtc,
            ValidUntilUtc: null,
            ErrorCode: null,
            BaselineVersion: 1);

    public static InstallationRegistrationRequestEnvelope ReadRequestEnvelope(string requestFilePath) =>
        JsonSerializer.Deserialize<InstallationRegistrationRequestEnvelope>(
            File.ReadAllText(requestFilePath), EnvelopeJsonOptions)!;

    /// <summary>Seeds the current installed license the production export flow resolves the
    /// registration ProductCode from. The payload uses a real Vendor catalog product.</summary>
    public static async Task SeedInstalledLicenseAsync(
        Data.DatabaseContext database,
        Guid installationIdentityId,
        string installationId,
        string productCode,
        string licenseId,
        DateTimeOffset issuedAtUtc)
    {
        var payload = new LicensePayload(
            FormatVersion: LicensePayload.CurrentFormatVersion,
            LicenseId: licenseId,
            InstallationId: installationId,
            ProductCode: productCode,
            LicenseKind: "perpetual",
            IssuedAtUtc: issuedAtUtc,
            NotBeforeUtc: issuedAtUtc.AddDays(-1),
            ExpiresAtUtc: null,
            GraceDays: 30,
            Sequence: 1,
            Limits: LicenseLimits.Empty);
        var payloadJson = CanonicalJson.SerializePayload(payload);
        database.InstalledLicenses.Add(new Domain.InstalledLicense
        {
            InstallationIdentityId = installationIdentityId,
            InstallationId = installationId,
            LicenseId = licenseId,
            Sequence = payload.Sequence,
            FormatVersion = payload.FormatVersion,
            Kid = VendorKeyId,
            Algorithm = LicenseAlgorithms.EcdsaP256Sha256,
            PayloadJson = payloadJson,
            SignatureBase64 = Convert.ToBase64String(new byte[64]),
            EnvelopeJson = JsonSerializer.Serialize(new LicenseEnvelope(
                LicensePayload.CurrentFormatVersion, VendorKeyId, LicenseAlgorithms.EcdsaP256Sha256,
                payloadJson, Convert.ToBase64String(new byte[64]))),
            PayloadDigest = System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes(payloadJson))).ToLowerInvariant(),
            ImportedAtUtc = issuedAtUtc.UtcDateTime,
            State = Domain.InstalledLicense.StateCurrent,
        });
        await database.SaveChangesAsync();
    }

    public static InstallationRegistrationRequest ReadRequest(string requestFilePath) =>
        JsonSerializer.Deserialize<InstallationRegistrationRequest>(
            ReadRequestEnvelope(requestFilePath).RequestJson, EnvelopeJsonOptions)!;
}
