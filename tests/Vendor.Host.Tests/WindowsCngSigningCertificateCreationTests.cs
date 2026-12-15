using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Faranou.Vendor.Host.Signing;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Regression for the hardware-free D-107 provisioning step: the two purpose-separated certificates
/// are created against the real Windows CNG Software KSP (non-exportable private keys), are
/// idempotent across runs (keys are never regenerated under the same KeyId) and refuse to run on
/// non-Windows hosts. The creation tests run only on Windows; the Vendor CI Windows job executes
/// them against a real Windows runner.
/// </summary>
public sealed class WindowsCngSigningCertificateCreationTests
{
    private const string LicenseKeyId = "license-selftest-v1";
    private const string ProvisioningKeyId = "provisioning-selftest-v1";
    private const string OperationalCommandKeyId = "operational-selftest-v1";
    private static readonly string LicenseKeyName =
        WindowsCngSigningCertificateCreation.LicenseKeyNamePrefix + LicenseKeyId;
    private static readonly string ProvisioningKeyName =
        WindowsCngSigningCertificateCreation.ProvisioningKeyNamePrefix + ProvisioningKeyId;
    private static readonly string OperationalCommandKeyName =
        WindowsCngSigningCertificateCreation.OperationalCommandKeyNamePrefix + OperationalCommandKeyId;

    [Fact]
    public void NonWindowsHostRefusesCreationWithActionableMessage()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "This refusal applies to non-Windows hosts only.");

        using var output = new StringWriter();
        using var error = new StringWriter();

        var outcome = WindowsCngSigningCertificateCreation.Run(
            LicenseKeyId, ProvisioningKeyId, "CurrentUser", 365, output);

        Assert.Equal(2, outcome.ExitCode);
        Assert.NotNull(outcome.ErrorMessage);
        Assert.Empty(output.ToString());
    }

    [Fact]
    public void InvalidOrDuplicateKeyIdentifiersAreRejectedBeforeAnyStoreAccess()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Argument validation is reachable only on Windows; the Windows CI job runs it for real.");

        using var output = new StringWriter();
        using var error = new StringWriter();

        var invalidId = WindowsCngSigningCertificateCreation.Run(
            "LICENSE-V1", ProvisioningKeyId, "CurrentUser", 365, output);
        Assert.Equal(2, invalidId.ExitCode);
        Assert.NotNull(invalidId.ErrorMessage);

        var duplicateIds = WindowsCngSigningCertificateCreation.Run(
            LicenseKeyId, LicenseKeyId, "CurrentUser", 365, output);
        Assert.Equal(2, duplicateIds.ExitCode);

        var invalidDays = WindowsCngSigningCertificateCreation.Run(
            LicenseKeyId, ProvisioningKeyId, "CurrentUser", 5, output);
        Assert.Equal(2, invalidDays.ExitCode);

        var invalidStore = WindowsCngSigningCertificateCreation.Run(
            LicenseKeyId, ProvisioningKeyId, "Everyone", 365, output);
        Assert.Equal(2, invalidStore.ExitCode);

        var duplicateOperationalId = WindowsCngSigningCertificateCreation.Run(
            LicenseKeyId, ProvisioningKeyId, "CurrentUser", 365, output, LicenseKeyId);
        Assert.Equal(2, duplicateOperationalId.ExitCode);
    }

    [Fact]
    public async Task CreatesPurposeSeparatedNonExportableCertificatesAndIsIdempotent()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "The real CNG creation runs only on Windows; the Vendor CI Windows job executes it.");

        // LocalMachine/MachineKey is the D-107 Production configuration and works on the CI
        // runner (administrator, machine profile loaded). CurrentUser is exercised on real
        // interactive workstations where the per-user profile is loaded.
        using var output = new StringWriter();
        var storeLocation = StoreLocation.LocalMachine;
        try
        {
            var first = WindowsCngSigningCertificateCreation.Run(
                LicenseKeyId, ProvisioningKeyId, storeLocation.ToString(), 365, output, OperationalCommandKeyId);
            Assert.True(
                first.ExitCode == 0,
                $"create-self-signed failed with exit {first.ExitCode}: {first.ErrorMessage ?? "<no error message>"}. Output: {output}");

            var certificates = ParseCertificates(output.ToString());
            Assert.Equal(3, certificates.Count);
            Assert.Equal("license", certificates[0]["purpose"]);
            Assert.Equal(LicenseKeyId, certificates[0]["keyId"]);
            Assert.Equal("provisioning", certificates[1]["purpose"]);
            Assert.Equal(ProvisioningKeyId, certificates[1]["keyId"]);
            Assert.Equal("operational-command", certificates[2]["purpose"]);
            Assert.Equal(OperationalCommandKeyId, certificates[2]["keyId"]);

            var licenseThumbprint = certificates[0]["thumbprint"];
            var provisioningThumbprint = certificates[1]["thumbprint"];
            var operationalThumbprint = certificates[2]["thumbprint"];
            Assert.NotEqual(licenseThumbprint, provisioningThumbprint);
            Assert.NotEqual(licenseThumbprint, operationalThumbprint);
            Assert.NotEqual(provisioningThumbprint, operationalThumbprint);

            // The created private keys must be CNG software-KSP keys that forbid any export (D-107).
            using var licenseCertificate = OpenStoreCertificate(storeLocation, licenseThumbprint);
            using var provisioningCertificate = OpenStoreCertificate(storeLocation, provisioningThumbprint);
            using var operationalCertificate = OpenStoreCertificate(storeLocation, operationalThumbprint);
            Assert.Null(WindowsCngCertificatePolicy.ValidatePrivateKey(licenseCertificate, requireMachineKey: false));
            Assert.Null(WindowsCngCertificatePolicy.ValidatePrivateKey(provisioningCertificate, requireMachineKey: false));
            Assert.Null(WindowsCngCertificatePolicy.ValidatePrivateKey(operationalCertificate, requireMachineKey: false));
            Assert.Null(WindowsCngCertificatePolicy.ValidateStructural(licenseCertificate, DateTimeOffset.UtcNow));
            Assert.Null(WindowsCngCertificatePolicy.ValidateStructural(provisioningCertificate, DateTimeOffset.UtcNow));
            Assert.False(WindowsCngCertificatePolicy.HaveSamePublicKey(licenseCertificate, provisioningCertificate));
            Assert.False(WindowsCngCertificatePolicy.HaveSamePublicKey(licenseCertificate, operationalCertificate));

            // A second run reuses the persisted keys: same thumbprints, no regeneration, no error.
            using var secondOutput = new StringWriter();
            var second = WindowsCngSigningCertificateCreation.Run(
                LicenseKeyId, ProvisioningKeyId, storeLocation.ToString(), 365, secondOutput, OperationalCommandKeyId);
            Assert.Equal(0, second.ExitCode);
            var secondCertificates = ParseCertificates(secondOutput.ToString());
            Assert.Equal(licenseThumbprint, secondCertificates[0]["thumbprint"]);
            Assert.Equal(provisioningThumbprint, secondCertificates[1]["thumbprint"]);
            Assert.Equal(operationalThumbprint, secondCertificates[2]["thumbprint"]);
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
                ["thumbprint"] = entry.GetProperty("thumbprint").GetString()!
            })
            .ToList();
    }

    private static X509Certificate2 OpenStoreCertificate(StoreLocation storeLocation, string thumbprint)
    {
        using var store = new X509Store(StoreName.My, storeLocation);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        var matches = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false);
        Assert.Single(matches);
        return matches[0];
    }

    private static void Cleanup(StoreLocation storeLocation)
    {
        // Remove the certificates and the software-KSP keys this test created (CI runners are
        // disposable, but a local Windows run must not accumulate test keys).
        try
        {
            using var store = new X509Store(StoreName.My, storeLocation);
            store.Open(OpenFlags.ReadWrite);
            foreach (var keyName in new[] { LicenseKeyName, ProvisioningKeyName, OperationalCommandKeyName })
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
            // Cleanup is best effort; the key assertion results above stay authoritative.
        }
    }
}
