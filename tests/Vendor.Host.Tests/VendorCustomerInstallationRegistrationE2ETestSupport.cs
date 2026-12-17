extern alias CustomerServer;

using System.Security.Cryptography;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;

using CustomerLicensing = CustomerServer::Infrastructure.Licensing;
using CustomerRegistration = CustomerServer::Infrastructure.Licensing.InstallationRegistration;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Minimal in-memory doubles for the cross-side installation registration E2E tests. The customer
/// side pieces mirror the interface contracts of the Server project; the private test keys never
/// leave the test process.
/// </summary>
internal static class VendorCustomerInstallationRegistrationE2ETestSupport
{
    public const string CustomerKeyId = "license-install-e2e-customer-v1";
    public const string VendorKeyId = "vendor-license-signing-e2e-v1";

    internal static readonly CustomerRegistration.InstallationServerInventoryFacts DefaultFacts = new(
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

    internal sealed class TestSigningKey : IDisposable
    {
        private TestSigningKey(ECDsa key, string keyId, CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioningResult metadata)
        {
            Key = key;
            KeyId = keyId;
            Metadata = metadata;
        }

        public ECDsa Key { get; }
        public string KeyId { get; }
        public CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioningResult Metadata { get; }

        public byte[] SignP1363(ReadOnlySpan<byte> payload) =>
            Key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

        public static TestSigningKey CreateInstallationKey(
            string providerName,
            CustomerLicensing.LicenseInstallationKeyAssurance assurance,
            string keyId = CustomerKeyId)
        {
            var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var spki = key.ExportSubjectPublicKeyInfo();
            var fingerprint = System.Convert.ToHexString(SHA256.HashData(spki)).ToLowerInvariant();
            var metadata = new CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioningResult(
                KeyName: "Faranou.License.Installation.e2e.v1",
                KeyId: keyId,
                ProviderName: providerName,
                Assurance: assurance,
                PublicKeySubjectPublicKeyInfo: spki,
                PublicKeyFingerprint: fingerprint,
                OsInstallationMarkerDigest: new string('a', 64),
                SoftwareProviderRiskAccepted: assurance == CustomerLicensing.LicenseInstallationKeyAssurance.SoftwareProtected);
            return new TestSigningKey(key, keyId, metadata);
        }

        public static TestSigningKey CreateVendorKey(string keyId = VendorKeyId)
        {
            var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var metadata = new CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioningResult(
                KeyName: "vendor-e2e", KeyId: keyId,
                ProviderName: CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
                Assurance: CustomerLicensing.LicenseInstallationKeyAssurance.SoftwareProtected,
                PublicKeySubjectPublicKeyInfo: key.ExportSubjectPublicKeyInfo(),
                PublicKeyFingerprint: string.Empty,
                OsInstallationMarkerDigest: string.Empty,
                SoftwareProviderRiskAccepted: true);
            return new TestSigningKey(key, keyId, metadata);
        }

        public void Dispose() => Key.Dispose();
    }

    internal sealed class FakeInstallationRegistrationSigner(TestSigningKey key)
        : CustomerRegistration.IInstallationRegistrationSigner
    {
        public byte[] SignCanonicalRequest(
            string installationId,
            CustomerLicensing.WindowsCngLicenseInstallationKeyOptions options,
            ReadOnlyMemory<byte> canonicalRequestBytes,
            bool softwareProviderRiskConsentRecorded) =>
            key.SignP1363(canonicalRequestBytes.Span);
    }

    internal sealed class FakeInstallationKeyMetadataProvider(TestSigningKey key)
        : CustomerLicensing.ILocalInstallationKeyMetadataProvider
    {
        public CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioningResult ReadExisting(
            string installationId, bool softwareProviderRiskConsentRecorded) => key.Metadata;
    }

    internal sealed class FakeInventoryCollector(CustomerRegistration.InstallationServerInventoryFacts facts)
        : CustomerRegistration.IInstallationServerInventoryCollector
    {
        public CustomerRegistration.InstallationServerInventoryFacts Collect(
            CancellationToken cancellationToken = default) => facts;
    }

    internal sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler) { BaseAddress = new Uri("https://vendor.example.com/") };
    }

    internal sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
