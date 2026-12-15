using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Real Windows CNG proof for the operational command (Lock/Unlock) path without any hardware:
/// the non-exportable Software KSP key signs the command payload, the signature verifies against
/// the trust-store SPKI exactly like the independent Customer-side validation does, purpose
/// separation holds (the license key cannot verify a command) and the operational trust store
/// accepts only the configured keyId. Runs in the Vendor CI Windows job.
/// </summary>
public sealed class WindowsCngOperationalCommandSigningTests
{
    private const string LicenseKeyId = "license-opcmd-selftest-v1";
    private const string ProvisioningKeyId = "provisioning-opcmd-selftest-v1";
    private const string OperationalCommandKeyId = "operational-opcmd-selftest-v1";

    [Fact]
    public async Task OperationalCommandSignatureIsIssuedByCngAndVerifiesAgainstItsOwnTrustKey()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows CNG is available only on Windows; the Vendor CI Windows job executes it.");

        var storeLocation = StoreLocation.LocalMachine;
        try
        {
            // Provision the three purpose-separated, non-exportable certificates for real.
            using var creationOutput = new StringWriter();
            var creation = WindowsCngSigningCertificateCreation.Run(
                LicenseKeyId, ProvisioningKeyId, storeLocation.ToString(), 365, creationOutput, OperationalCommandKeyId);
            Assert.True(
                creation.ExitCode == 0,
                $"create-self-signed failed with exit {creation.ExitCode}: {creation.ErrorMessage ?? "<no error message>"}. Output: {creationOutput}");

            var reportCertificates = ParseCertificates(creationOutput.ToString());
            var licenseThumbprint = reportCertificates.Single(entry => entry["purpose"] == "license")["thumbprint"];
            var provisioningThumbprint = reportCertificates.Single(entry => entry["purpose"] == "provisioning")["thumbprint"];
            var operationalThumbprint = reportCertificates.Single(entry => entry["purpose"] == "operational-command")["thumbprint"];
            var operationalSpkiBase64 = reportCertificates
                .Single(entry => entry["purpose"] == "operational-command")["publicKeySubjectPublicKeyInfoBase64"];
            var licenseSpkiBase64 = reportCertificates
                .Single(entry => entry["purpose"] == "license")["publicKeySubjectPublicKeyInfoBase64"];

            var options = new WindowsCngSigningOptions
            {
                AssuranceLevel = WindowsCngSigningOptions.RequiredAssuranceLevel,
                StoreLocation = storeLocation.ToString(),
                StoreName = "My",
                LicenseKey = new WindowsCngSigningKeyOptions { KeyId = LicenseKeyId, Thumbprint = licenseThumbprint },
                ProvisioningKey = new WindowsCngSigningKeyOptions { KeyId = ProvisioningKeyId, Thumbprint = provisioningThumbprint },
                OperationalCommandKey = new WindowsCngSigningKeyOptions { KeyId = OperationalCommandKeyId, Thumbprint = operationalThumbprint }
            };
            var module = new WindowsCngCertificateStoreSigningModule(
                Options.Create(options),
                new TestHostEnvironment(Environments.Development),
                NullLogger<WindowsCngCertificateStoreSigningModule>.Instance);
            Assert.True(await module.IsAvailableAsync());

            // Vendor side: issue (sign) a Lock command payload through the CNG module.
            var payload = Encoding.UTF8.GetBytes(
                "{\"schemaVersion\":2,\"commandId\":\"6d0b1d3a-1f2e-4a5b-8c7d-000000000001\",\"action\":\"lock\"}");
            var signer = new WindowsCngOperationalCommandSigningProvider(
                module,
                Options.Create(options),
                new RecordingAuditWriter(),
                NullLogger<WindowsCngOperationalCommandSigningProvider>.Instance);
            var signed = await signer.SignAsync(payload);

            Assert.True(signed.Succeeded, signed.ErrorCode);
            Assert.Equal(OperationalCommandKeyId, signed.KeyId);
            Assert.Equal(LicenseAlgorithms.EcdsaP256Sha256, signed.Algorithm);
            Assert.Equal(64, signed.Signature.Length);

            // Customer side (independent): verify the envelope against the trust-store SPKI only.
            var operationalSpki = Convert.FromBase64String(operationalSpkiBase64);
            using var trustVerifier = ECDsa.Create();
            trustVerifier.ImportSubjectPublicKeyInfo(operationalSpki, out var bytesRead);
            Assert.Equal(operationalSpki.Length, bytesRead);
            Assert.True(trustVerifier.VerifyData(
                payload,
                signed.Signature.ToArray(),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

            // Purpose separation: the license public key must not verify a command signature.
            using var licenseVerifier = ECDsa.Create();
            licenseVerifier.ImportSubjectPublicKeyInfo(
                Convert.FromBase64String(licenseSpkiBase64), out _);
            Assert.False(licenseVerifier.VerifyData(
                payload,
                signed.Signature.ToArray(),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

            // The Vendor-side operational trust store accepts exactly this keyId and rejects others.
            var trustStore = new OperationalCommandSigningTrustStore(
            [
                new OperationalCommandSigningTrustedKeyOptions
                {
                    KeyId = OperationalCommandKeyId,
                    PublicKeySubjectPublicKeyInfoBase64 = operationalSpkiBase64
                }
            ]);
            Assert.True(trustStore.TryGetTrustedPublicKey(OperationalCommandKeyId, out var trustedSpki));
            Assert.Equal(
                Convert.FromBase64String(operationalSpkiBase64).Length,
                trustedSpki.Length);
            Assert.False(trustStore.TryGetTrustedPublicKey("untrusted-operational-v1", out _));
        }
        finally
        {
            Cleanup(storeLocation);
        }

        await Task.CompletedTask;
    }

    private static List<Dictionary<string, string>> ParseCertificates(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("certificates").EnumerateArray()
            .Select(entry => new Dictionary<string, string>
            {
                ["purpose"] = entry.GetProperty("purpose").GetString()!,
                ["keyId"] = entry.GetProperty("keyId").GetString()!,
                ["thumbprint"] = entry.GetProperty("thumbprint").GetString()!,
                ["publicKeySubjectPublicKeyInfoBase64"] = entry.GetProperty("publicKeySubjectPublicKeyInfoBase64").GetString()!
            })
            .ToList();
    }

    private static void Cleanup(StoreLocation storeLocation)
    {
        try
        {
            using var store = new X509Store(StoreName.My, storeLocation);
            store.Open(OpenFlags.ReadWrite);
            foreach (var keyName in new[]
                     {
                         WindowsCngSigningCertificateCreation.LicenseKeyNamePrefix + LicenseKeyId,
                         WindowsCngSigningCertificateCreation.ProvisioningKeyNamePrefix + ProvisioningKeyId,
                         WindowsCngSigningCertificateCreation.OperationalCommandKeyNamePrefix + OperationalCommandKeyId
                     })
            {
                foreach (var certificate in store.Certificates)
                {
                    try
                    {
                        using var privateKey = certificate.GetECDsaPrivateKey();
                        if (privateKey is ECDsaCng cng &&
                            string.Equals(cng.Key.KeyName, keyName, StringComparison.OrdinalIgnoreCase))
                        {
                            store.Remove(certificate);
                        }
                    }
                    catch
                    {
                        certificate.Dispose();
                    }
                }

                if (CngKey.Exists(keyName, CngProvider.MicrosoftSoftwareKeyStorageProvider, CngKeyOpenOptions.MachineKey))
                {
                    using var key = CngKey.Open(
                        keyName, CngProvider.MicrosoftSoftwareKeyStorageProvider, CngKeyOpenOptions.MachineKey);
                    key.Delete();
                }
            }
        }
        catch (CryptographicException)
        {
            // Cleanup is best effort; the assertion results above stay authoritative.
        }
    }

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Faranou.Vendor.Host.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class RecordingAuditWriter : IVendorAuditWriter
    {
        public List<VendorAuditWriteRequest> Requests { get; } = [];

        public Task<VendorAuditWriteResult> AppendAsync(
            VendorAuditWriteRequest request,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(
                new VendorAuditWriteResult(Guid.NewGuid(), new string('a', 64), new string('b', 64)));
        }
    }
}
