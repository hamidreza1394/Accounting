extern alias CustomerServer;

using System.Security.Cryptography;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.EntityFrameworkCore;

using CustomerLicensing = CustomerServer::Infrastructure.Licensing;
using CustomerRegistration = CustomerServer::Infrastructure.Licensing.InstallationRegistration;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Shared in-memory doubles and seeding helpers for the offline-first cross-side installation
/// registration E2E tests. The private test keys never leave the test process.
/// </summary>
internal static class VendorCustomerInstallationRegistrationE2ETestSupport
{
    public const string CustomerKeyId = "license-install-e2e-customer-v1";
    public const string VendorKeyId = "vendor-license-signing-e2e-v1";
    public const string ProductCode = "Faranou.CustomerServer";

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

    internal static readonly System.Text.Json.JsonSerializerOptions EnvelopeJsonOptions = new(System.Text.Json.JsonSerializerDefaults.Web);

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
        public CustomerLicensing.WindowsCngLicenseInstallationKeyOptions? LastOptions { get; private set; }

        public byte[] SignCanonicalRequest(
            string installationId,
            CustomerLicensing.WindowsCngLicenseInstallationKeyOptions options,
            ReadOnlyMemory<byte> canonicalRequestBytes,
            bool softwareProviderRiskConsentRecorded)
        {
            if (!string.Equals(options.ProviderName, key.Metadata.ProviderName, StringComparison.Ordinal))
                throw new CryptographicException("The selected provider does not hold the installation key.");
            LastOptions = options;
            return key.SignP1363(canonicalRequestBytes.Span);
        }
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

    internal sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    /// <summary>
    /// Seeds the trusted Vendor-side binding of a CustomerReference to a real customer and
    /// installation plus either a valid issued license or a confirmed provisioning request.
    /// </summary>
    internal static async Task SeedTrustedBindingAsync(
        VendorDbContext db,
        string customerReference,
        string installationCode,
        DateTimeOffset nowUtc,
        bool activeCustomer = true,
        bool activeInstallation = true,
        bool includeLicense = true,
        bool includeProvisioning = false,
        string productCode = ProductCode)
    {
        var customer = await db.Customers
            .FirstOrDefaultAsync(item => item.CustomerNumber == customerReference)
            .ConfigureAwait(false);
        if (customer is null)
        {
            customer = new VendorCustomer
            {
                Id = Guid.NewGuid(),
                CustomerNumber = customerReference,
                LegalName = "E2E customer",
                DisplayName = "E2E customer",
                Status = activeCustomer ? "Active" : "Suspended",
                CreatedAtUtc = nowUtc,
                UpdatedAtUtc = nowUtc,
            };
            db.Customers.Add(customer);
            await db.SaveChangesAsync().ConfigureAwait(false);
        }

        var installation = await db.Installations
            .FirstOrDefaultAsync(item => item.InstallationCode == installationCode)
            .ConfigureAwait(false);
        if (installation is null)
        {
            installation = new VendorInstallation
            {
                Id = Guid.NewGuid(),
                CustomerId = customer.Id,
                InstallationCode = installationCode,
                Name = "E2E installation",
                Environment = "Production",
                Status = activeInstallation ? "Active" : "Inactive",
                CreatedAtUtc = nowUtc,
            };
            db.Installations.Add(installation);
            await db.SaveChangesAsync().ConfigureAwait(false);
        }

        if (includeLicense)
        {
            db.Licenses.Add(new VendorLicense
            {
                Id = Guid.NewGuid(),
                CustomerId = customer.Id,
                InstallationId = installation.Id,
                LicenseNumber = "LIC-" + Guid.NewGuid().ToString("N")[..12],
                ProductCode = productCode,
                Status = "Issued",
                LicenseKind = "perpetual",
                SubsystemsJson = "[]",
                GraceDays = 30,
                LastIssuedSequence = 1,
                ValidFromUtc = nowUtc.AddDays(-1),
                ValidUntilUtc = null,
                CreatedAtUtc = nowUtc,
            });
        }

        if (includeProvisioning)
        {
            db.ProvisioningRequests.Add(new VendorProvisioningRequest
            {
                Id = Guid.NewGuid(),
                CustomerId = customer.Id,
                InstallationId = installation.Id,
                RequestId = Guid.NewGuid().ToString("D"),
                Nonce = Guid.NewGuid().ToString("N"),
                PayloadJson = "{}",
                PayloadSha256 = new string('0', 64),
                Status = "Confirmed",
                ConfirmedAtUtc = nowUtc,
                AcknowledgedAtUtc = nowUtc,
                AcknowledgementSha256 = new string('1', 64),
                AcknowledgementResult = "Applied",
                CreatedAtUtc = nowUtc,
                UpdatedAtUtc = nowUtc,
            });
        }

        await db.SaveChangesAsync().ConfigureAwait(false);
    }

    internal static InstallationRegistrationRequestEnvelope DeserializeRequestEnvelope(string requestFilePath) =>
        System.Text.Json.JsonSerializer.Deserialize<InstallationRegistrationRequestEnvelope>(
            File.ReadAllText(requestFilePath), EnvelopeJsonOptions)!;

    internal static string WriteResponseEnvelopeFile(
        string exchangeDirectory, TestSigningKey vendorKey, string responseEnvelopeJson, string requestId)
    {
        var directory = Path.Combine(exchangeDirectory, "responses");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"installation-registration-response-{requestId}.json");
        File.WriteAllText(path, responseEnvelopeJson);
        return path;
    }
}
