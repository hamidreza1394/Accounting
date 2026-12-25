using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Real Windows CNG proof for the D-168 offline-revocation path through the REAL certificate-store
/// module (not a stand-in): the CLI creates the dedicated, non-exportable revocation certificate
/// (<c>--offline-revocation-key-id</c>), the module accepts the revocation purpose for signing and
/// for its per-purpose availability probe, the signature verifies against the independent
/// <c>OfflineRevocationSigningTrust</c> SPKI, purpose separation holds (the license key cannot
/// verify a revocation signature) and a missing revocation certificate never reports Ready.
/// Runs in the Vendor CI Windows job.
/// </summary>
public sealed class WindowsCngOfflineRevocationRealModuleTests
{
    private const string LicenseKeyId = "license-revocation-selftest-v1";
    private const string ProvisioningKeyId = "provisioning-revocation-selftest-v1";
    private const string OfflineRevocationKeyId = "revocation-revocation-selftest-v1";

    [Fact]
    public async Task RealCngModule_SignsTheRevocationPurpose_VerifiesAgainstItsOwnTrustKey_AndProbesItIndependently()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows CNG is available only on Windows; the Vendor CI Windows job executes it.");

        var storeLocation = StoreLocation.LocalMachine;
        try
        {
            // Provision through the real CLI path, including the D-168 revocation argument, so the
            // parse-forward-creation chain is exercised end to end.
            using var output = new StringWriter();
            using var error = new StringWriter();
            var exitCode = await WindowsCngSigningCertificateCommand.RunAsync(
            [
                WindowsCngSigningCertificateCommand.CommandName,
                WindowsCngSigningCertificateCreation.CreateSelfSignedAction,
                "--license-key-id", LicenseKeyId,
                "--provisioning-key-id", ProvisioningKeyId,
                "--offline-revocation-key-id", OfflineRevocationKeyId,
                "--store-location", storeLocation.ToString(),
                "--valid-days", "365",
            ],
                new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?>()).Build(),
                output,
                error);
            Assert.True(exitCode == 0, $"create-self-signed failed with exit {exitCode}: {error} {output}");

            var certificates = ParseCertificates(output.ToString());
            var licenseThumbprint = certificates.Single(entry => entry["purpose"] == "license")["thumbprint"];
            var provisioningThumbprint = certificates.Single(entry => entry["purpose"] == "provisioning")["thumbprint"];
            var revocationThumbprint = certificates.Single(entry => entry["purpose"] == "offline-revocation")["thumbprint"];
            var revocationSpkiBase64 = certificates
                .Single(entry => entry["purpose"] == "offline-revocation")["publicKeySubjectPublicKeyInfoBase64"];
            var licenseSpkiBase64 = certificates
                .Single(entry => entry["purpose"] == "license")["publicKeySubjectPublicKeyInfoBase64"];

            var options = new WindowsCngSigningOptions
            {
                AssuranceLevel = WindowsCngSigningOptions.RequiredAssuranceLevel,
                StoreLocation = storeLocation.ToString(),
                StoreName = "My",
                LicenseKey = new WindowsCngSigningKeyOptions { KeyId = LicenseKeyId, Thumbprint = licenseThumbprint },
                ProvisioningKey = new WindowsCngSigningKeyOptions { KeyId = ProvisioningKeyId, Thumbprint = provisioningThumbprint },
                OfflineRevocationKey = new WindowsCngSigningKeyOptions { KeyId = OfflineRevocationKeyId, Thumbprint = revocationThumbprint },
            };
            var module = new WindowsCngCertificateStoreSigningModule(
                Options.Create(options),
                new TestHostEnvironment(Environments.Development),
                NullLogger<WindowsCngCertificateStoreSigningModule>.Instance);

            // Per-purpose probes: the real module now accepts the revocation purpose for signing
            // (ValidateRequestedKey) and probes it independently of the core pair.
            Assert.True(await module.IsAvailableAsync());
            Assert.True(await module.IsKeyAvailableAsync(options.OfflineRevocationKey!));
            Assert.True(await module.IsKeyAvailableAsync(options.LicenseKey));

            // Vendor side: sign a real canonical revocation payload through the module.
            var now = DateTimeOffset.UtcNow;
            var payloadJson = OfflineRevocationListValidator.Serialize(new OfflineRevocationList(
                OfflineRevocationListValidator.CurrentSchemaVersion,
                Guid.NewGuid().ToString("N"), 1, now, now.AddDays(1), Array.Empty<string>()));
            var signer = new WindowsCngOfflineRevocationSigningProvider(
                module,
                Options.Create(options),
                new RecordingAuditWriter(),
                NullLogger<WindowsCngOfflineRevocationSigningProvider>.Instance);
            var signed = await signer.SignAsync(Encoding.UTF8.GetBytes(payloadJson));

            Assert.True(signed.Succeeded, signed.ErrorCode);
            Assert.Equal(OfflineRevocationKeyId, signed.KeyId);
            Assert.Equal(LicenseAlgorithms.EcdsaP256Sha256, signed.Algorithm);
            Assert.Equal(64, signed.Signature.Length);

            // Customer side (independent): the envelope verifies against the trust-store SPKI only.
            var envelope = new OfflineRevocationListEnvelope(
                OfflineRevocationListValidator.CurrentSchemaVersion,
                signed.KeyId!,
                signed.Algorithm!,
                payloadJson,
                Convert.ToBase64String(signed.Signature.Span));
            var trustStore = new OfflineRevocationSigningTrustStore(
            [
                new OfflineRevocationSigningTrustedKeyOptions
                {
                    KeyId = OfflineRevocationKeyId,
                    PublicKeySubjectPublicKeyInfoBase64 = revocationSpkiBase64
                }
            ]);
            Assert.Equal(1, trustStore.ActiveTrustedKeyCount);
            Assert.True(trustStore.TryGetTrustedPublicKey(envelope.KeyId, out var trustedKey));
            Assert.True(
                OfflineRevocationListValidator.TryValidateAndVerify(
                    envelope, trustedKey.Span, DateTimeOffset.UtcNow, 0, out _, out var verificationError),
                verificationError);

            // Purpose separation: the license public key must not verify a revocation signature.
            using var licenseVerifier = ECDsa.Create();
            licenseVerifier.ImportSubjectPublicKeyInfo(
                Convert.FromBase64String(licenseSpkiBase64), out _);
            Assert.False(licenseVerifier.VerifyData(
                Encoding.UTF8.GetBytes(payloadJson),
                signed.Signature.ToArray(),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        }
        finally
        {
            Cleanup(storeLocation);
        }

        await Task.CompletedTask;
    }

    [Fact]
    public async Task RealCngModule_MissingRevocationCertificate_IsNotAvailableAndIsolatedFromCoreHealth()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows CNG is available only on Windows; the Vendor CI Windows job executes it.");

        var storeLocation = StoreLocation.LocalMachine;
        try
        {
            using var output = new StringWriter();
            var creation = WindowsCngSigningCertificateCreation.Run(
                LicenseKeyId, ProvisioningKeyId, storeLocation.ToString(), 365, output);
            Assert.True(creation.ExitCode == 0, $"create-self-signed failed: {creation.ErrorMessage} {output}");
            var certificates = ParseCertificates(output.ToString());

            // The revocation key is configured but its certificate does NOT exist in the store.
            var options = new WindowsCngSigningOptions
            {
                AssuranceLevel = WindowsCngSigningOptions.RequiredAssuranceLevel,
                StoreLocation = storeLocation.ToString(),
                StoreName = "My",
                LicenseKey = new WindowsCngSigningKeyOptions
                {
                    KeyId = LicenseKeyId,
                    Thumbprint = certificates.Single(entry => entry["purpose"] == "license")["thumbprint"]
                },
                ProvisioningKey = new WindowsCngSigningKeyOptions
                {
                    KeyId = ProvisioningKeyId,
                    Thumbprint = certificates.Single(entry => entry["purpose"] == "provisioning")["thumbprint"]
                },
                OfflineRevocationKey = new WindowsCngSigningKeyOptions { KeyId = OfflineRevocationKeyId, Thumbprint = new string('9', 40) },
            };
            var module = new WindowsCngCertificateStoreSigningModule(
                Options.Create(options),
                new TestHostEnvironment(Environments.Development),
                NullLogger<WindowsCngCertificateStoreSigningModule>.Instance);

            // Core signing health stays independent of the broken optional purpose; the revocation
            // purpose itself must never report available, and signing through it fails closed.
            Assert.True(await module.IsAvailableAsync());
            Assert.False(await module.IsKeyAvailableAsync(options.OfflineRevocationKey!));
            var provider = new WindowsCngOfflineRevocationSigningProvider(
                module,
                Options.Create(options),
                new RecordingAuditWriter(),
                NullLogger<WindowsCngOfflineRevocationSigningProvider>.Instance);
            var result = await provider.SignAsync(new byte[] { 1, 2, 3 });
            Assert.False(result.Succeeded);
            Assert.Equal("signing_provider_unavailable", result.ErrorCode);
            Assert.Empty(result.Signature.ToArray());
        }
        finally
        {
            Cleanup(storeLocation);
        }

        await Task.CompletedTask;
    }

    [Fact]
    public async Task RealCngModule_RefusesRevocationSigningWhenTheCertificateSharesAnotherPurposesUnderlyingKey()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows CNG is available only on Windows; the Vendor CI Windows job executes it.");

        var storeLocation = StoreLocation.LocalMachine;
        try
        {
            // Provision the two core purpose keys for real.
            using var output = new StringWriter();
            var creation = WindowsCngSigningCertificateCreation.Run(
                LicenseKeyId, ProvisioningKeyId, storeLocation.ToString(), 365, output);
            Assert.True(creation.ExitCode == 0, $"create-self-signed failed: {creation.ErrorMessage} {output}");
            var certificates = ParseCertificates(output.ToString());
            var licenseThumbprint = certificates.Single(entry => entry["purpose"] == "license")["thumbprint"];

            // Build a SECOND certificate over the SAME underlying license CNG key: different subject
            // (different thumbprint) and a distinct KeyId, so every configuration-level check passes —
            // only the actual public-key separation can catch this reuse (CodeRabbit round 2).
            // Signed manually with the same CopyWithPrivateKey pattern the provisioning helper uses,
            // so the non-exportable key is never exported.
            using var licenseCngKey = CngKey.Open(
                WindowsCngSigningCertificateCreation.LicenseKeyNamePrefix + LicenseKeyId,
                CngProvider.MicrosoftSoftwareKeyStorageProvider,
                CngKeyOpenOptions.MachineKey);
            using var licenseEcdsa = new ECDsaCng(licenseCngKey);
            const string duplicateSubject = "CN=Faranou Vendor Revocation Duplicate Underlying Key";
            var duplicateRequest = new CertificateRequest(duplicateSubject, licenseEcdsa, HashAlgorithmName.SHA256);
            duplicateRequest.CertificateExtensions.Add(
                new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
            var serial = RandomNumberGenerator.GetBytes(16);
            serial[0] &= 0x7F; // keep the serial number positive
            using var generated = duplicateRequest.Create(
                new X500DistinguishedName(duplicateSubject),
                X509SignatureGenerator.CreateForECDsa(licenseEcdsa),
                DateTimeOffset.UtcNow.AddMinutes(-5),
                DateTimeOffset.UtcNow.AddDays(365),
                serial);
            using var duplicateCertificate = generated.CopyWithPrivateKey(licenseEcdsa);
            Assert.NotEqual(licenseThumbprint, duplicateCertificate.Thumbprint, StringComparer.OrdinalIgnoreCase);

            using (var store = new X509Store(StoreName.My, storeLocation))
            {
                store.Open(OpenFlags.ReadWrite);
                store.Add(duplicateCertificate);
            }

            var options = new WindowsCngSigningOptions
            {
                AssuranceLevel = WindowsCngSigningOptions.RequiredAssuranceLevel,
                StoreLocation = storeLocation.ToString(),
                StoreName = "My",
                LicenseKey = new WindowsCngSigningKeyOptions { KeyId = LicenseKeyId, Thumbprint = licenseThumbprint },
                ProvisioningKey = new WindowsCngSigningKeyOptions
                {
                    KeyId = ProvisioningKeyId,
                    Thumbprint = certificates.Single(entry => entry["purpose"] == "provisioning")["thumbprint"]
                },
                OfflineRevocationKey = new WindowsCngSigningKeyOptions { KeyId = OfflineRevocationKeyId, Thumbprint = duplicateCertificate.Thumbprint },
            };
            options.Validate(isProduction: false, isWindowsHost: true);
            var module = new WindowsCngCertificateStoreSigningModule(
                Options.Create(options),
                new TestHostEnvironment(Environments.Development),
                NullLogger<WindowsCngCertificateStoreSigningModule>.Instance);

            // The purpose probe and the real signing path both refuse the shared underlying key.
            Assert.False(await module.IsKeyAvailableAsync(options.OfflineRevocationKey!));
            var signer = new WindowsCngOfflineRevocationSigningProvider(
                module,
                Options.Create(options),
                new RecordingAuditWriter(),
                NullLogger<WindowsCngOfflineRevocationSigningProvider>.Instance);
            var signed = await signer.SignAsync(new byte[] { 1, 2, 3, 4 });
            Assert.False(signed.Succeeded);
            Assert.Equal("signing_provider_unavailable", signed.ErrorCode);
            Assert.Empty(signed.Signature.ToArray());

            // Both purposes refuse: a shared underlying key contaminates BOTH directions, and the
            // deliberate fail-closed answer for the reuse configuration is refusal everywhere until
            // the operator replaces the duplicate certificate (never a silent acceptance).
            Assert.False(await module.IsKeyAvailableAsync(options.LicenseKey));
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
                         WindowsCngSigningCertificateCreation.OfflineRevocationKeyNamePrefix + OfflineRevocationKeyId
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
        public Task<VendorAuditWriteResult> AppendAsync(
            VendorAuditWriteRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(
                new VendorAuditWriteResult(Guid.NewGuid(), new string('a', 64), new string('b', 64)));
    }
}
