using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Faranou.Vendor.Host.Signing;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Regression for the hardware-free D-107 provisioning step: the purpose-separated certificates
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
        Assert.Equal(2, invalidDays.ExitCode);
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

            var report = ParseReport(output.ToString());
            var certificates = report.Certificates;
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

            // The report must carry the exact real values of this run so the operator never has to
            // guess variable names or re-derive trust entries.
            Assert.Equal(storeLocation.ToString(), report.Root["storeLocation"]);
            Assert.Equal("My", report.Root["storeName"]);
            Assert.Equal(WindowsCngSigningOptions.RequiredAssuranceLevel, report.Root["assuranceLevel"]);
            Assert.Equal("CN=Faranou Vendor License Signing", certificates[0]["subject"]);
            Assert.Equal("CN=Faranou Vendor Provisioning Signing", certificates[1]["subject"]);
            Assert.Equal("CN=Faranou Vendor Operational Command Signing", certificates[2]["subject"]);
            foreach (var certificate in certificates)
            {
                Assert.True(DateTimeOffset.TryParse(certificate["notAfterUtc"], out var notAfter));
                Assert.True(notAfter > DateTimeOffset.UtcNow);
                Assert.False(string.IsNullOrWhiteSpace(certificate["publicKeySubjectPublicKeyInfoBase64"]));
                using var spki = ECDsa.Create();
                spki.ImportSubjectPublicKeyInfo(
                    Convert.FromBase64String(certificate["publicKeySubjectPublicKeyInfoBase64"]),
                    out var bytesRead);
                Assert.Equal(256, spki.KeySize);
            }

            var environmentVariables = report.EnvironmentVariables;
            Assert.Equal("true", environmentVariables["FARANO_VENDOR_Signing__CertificateStore__Enabled"]);
            Assert.Equal(
                WindowsCngSigningOptions.RequiredAssuranceLevel,
                environmentVariables["FARANO_VENDOR_Signing__CertificateStore__AssuranceLevel"]);
            Assert.Equal("LocalMachine", environmentVariables["FARANO_VENDOR_Signing__CertificateStore__StoreLocation"]);
            Assert.Equal("My", environmentVariables["FARANO_VENDOR_Signing__CertificateStore__StoreName"]);
            Assert.Equal(LicenseKeyId, environmentVariables["FARANO_VENDOR_Signing__CertificateStore__LicenseKey__KeyId"]);
            Assert.Equal(licenseThumbprint, environmentVariables["FARANO_VENDOR_Signing__CertificateStore__LicenseKey__Thumbprint"]);
            Assert.Equal(ProvisioningKeyId, environmentVariables["FARANO_VENDOR_Signing__CertificateStore__ProvisioningKey__KeyId"]);
            Assert.Equal(provisioningThumbprint, environmentVariables["FARANO_VENDOR_Signing__CertificateStore__ProvisioningKey__Thumbprint"]);
            Assert.Equal(OperationalCommandKeyId, environmentVariables["FARANO_VENDOR_Signing__CertificateStore__OperationalCommandKey__KeyId"]);
            Assert.Equal(operationalThumbprint, environmentVariables["FARANO_VENDOR_Signing__CertificateStore__OperationalCommandKey__Thumbprint"]);

            var settings = report.Settings; // flattened nested objects: "LicenseKey:KeyId", ...
            Assert.Equal(LicenseKeyId, settings["LicenseKey:KeyId"]);
            Assert.Equal(licenseThumbprint, settings["LicenseKey:Thumbprint"]);
            Assert.Equal(ProvisioningKeyId, settings["ProvisioningKey:KeyId"]);
            Assert.Equal(provisioningThumbprint, settings["ProvisioningKey:Thumbprint"]);
            Assert.Equal(OperationalCommandKeyId, settings["OperationalCommandKey:KeyId"]);
            Assert.Equal(operationalThumbprint, settings["OperationalCommandKey:Thumbprint"]);

            var trustEntries = report.TrustEntries;
            Assert.Equal(3, trustEntries.Count);
            Assert.Equal($"Licensing:TrustedSigningKeys:{LicenseKeyId}", trustEntries[0]["section"]);
            Assert.Equal("ProvisioningSigningTrust:Keys", trustEntries[1]["section"]);
            Assert.Equal("OperationalCommandSigningTrust:Keys", trustEntries[2]["section"]);
            Assert.Equal(
                certificates[0]["publicKeySubjectPublicKeyInfoBase64"],
                trustEntries[0]["publicKeySubjectPublicKeyInfoBase64"]);
            Assert.Equal(
                certificates[2]["publicKeySubjectPublicKeyInfoBase64"],
                trustEntries[2]["publicKeySubjectPublicKeyInfoBase64"]);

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
            var secondCertificates = ParseReport(secondOutput.ToString()).Certificates;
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

    [Fact]
    public async Task ReportWithoutOperationalKeyOmitsOperationalEntries()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "The real CNG creation runs only on Windows; the Vendor CI Windows job executes it.");

        using var output = new StringWriter();
        var storeLocation = StoreLocation.LocalMachine;
        try
        {
            var outcome = WindowsCngSigningCertificateCreation.Run(
                LicenseKeyId, ProvisioningKeyId, storeLocation.ToString(), 365, output);
            Assert.Equal(0, outcome.ExitCode);

            var report = ParseReport(output.ToString());
            Assert.Equal(2, report.Certificates.Count);
            Assert.Equal(8, report.EnvironmentVariables.Count);
            Assert.DoesNotContain(
                report.EnvironmentVariables,
                entry => entry.Key.Contains("OperationalCommand", StringComparison.Ordinal));
            Assert.Null(report.Settings.TryGetValue("OperationalCommandKey:KeyId", out var operationalSetting) ? operationalSetting : null);
            Assert.Equal(2, report.TrustEntries.Count);
        }
        finally
        {
            Cleanup(storeLocation);
        }

        await Task.CompletedTask;
    }

    [Fact]
    public async Task ExpiredCertificateForExistingKeyIsReportedWithoutReplacingAnything()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "The real CNG creation runs only on Windows; the Vendor CI Windows job executes it.");

        var storeLocation = StoreLocation.LocalMachine;
        try
        {
            using var firstOutput = new StringWriter();
            var first = WindowsCngSigningCertificateCreation.Run(
                LicenseKeyId, ProvisioningKeyId, storeLocation.ToString(), 365, firstOutput);
            Assert.Equal(0, first.ExitCode);
            var licenseThumbprint = ParseReport(firstOutput.ToString()).Certificates[0]["thumbprint"];

            // Replace the valid license certificate with an expired one bound to the SAME KSP key:
            // this is exactly the state an operator reaches when a certificate ages out while the
            // non-exportable key persists.
            RemoveCertificate(storeLocation, licenseThumbprint);
            var expiredThumbprint = AddCertificateSignedByItsKey(
                storeLocation, LicenseKeyName, "CN=Expired Test", DateTime.UtcNow.AddDays(-10), DateTime.UtcNow.AddDays(-5));

            using var secondOutput = new StringWriter();
            var second = WindowsCngSigningCertificateCreation.Run(
                LicenseKeyId, ProvisioningKeyId, storeLocation.ToString(), 365, secondOutput);

            // The expired certificate must be rejected with an actionable error, exit code 1, and
            // nothing may be replaced: the key and the stored certificate stay untouched.
            Assert.Equal(1, second.ExitCode);
            Assert.Contains("certificate_validity_window_invalid", second.ErrorMessage, StringComparison.Ordinal);
            Assert.Null(second.ResultJson);
            Assert.Empty(secondOutput.ToString());
            Assert.True(
                CngKey.Exists(LicenseKeyName, CngProvider.MicrosoftSoftwareKeyStorageProvider, CngKeyOpenOptions.MachineKey),
                "The existing non-exportable key must survive a rejected certificate.");
            Assert.Equal(
                expiredThumbprint,
                FindThumbprintsBoundToKeyName(storeLocation, LicenseKeyName).Single());
            Assert.Single(
                OpenStore(storeLocation).Find(X509FindType.FindByThumbprint, expiredThumbprint, validOnly: false));
        }
        finally
        {
            Cleanup(storeLocation);
        }

        await Task.CompletedTask;
    }

    [Fact]
    public async Task UnsupportedCurveKeyIsNeverRenewedInPlaceEvenWhenItsCertificateExpired()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "The real CNG creation runs only on Windows; the Vendor CI Windows job executes it.");

        var storeLocation = StoreLocation.LocalMachine;
        try
        {
            // Stage a P-384 key under the provisioning KeyId name with an expired certificate:
            // the expiry is certificate-level, the curve is key-level, and the guidance must
            // therefore direct the operator to a NEW versioned KeyId — never to an in-place
            // renewal that would issue another unusable certificate on the same key.
            using (var unsupportedCurveKey = CngKey.Create(
                CngAlgorithm.ECDsaP384,
                ProvisioningKeyName,
                new CngKeyCreationParameters
                {
                    KeyUsage = CngKeyUsages.Signing,
                    ExportPolicy = CngExportPolicies.None,
                    KeyCreationOptions = CngKeyCreationOptions.MachineKey
                }))
            {
            }

            AddCertificateSignedByItsKey(
                storeLocation, ProvisioningKeyName, "CN=Expired Unsupported Curve",
                DateTime.UtcNow.AddDays(-10), DateTime.UtcNow.AddDays(-5));

            using var output = new StringWriter();
            var outcome = WindowsCngSigningCertificateCreation.Run(
                LicenseKeyId, ProvisioningKeyId, storeLocation.ToString(), 365, output);

            // Both the certificate-level and the key-level error must surface, and only the
            // new-KeyId instruction may be printed for the affected purpose.
            Assert.Equal(1, outcome.ExitCode);
            Assert.Contains("certificate_validity_window_invalid", outcome.ErrorMessage, StringComparison.Ordinal);
            Assert.Contains("certificate_algorithm_unsupported", outcome.ErrorMessage, StringComparison.Ordinal);
            Assert.Contains("حالت B", outcome.ErrorMessage, StringComparison.Ordinal);
            Assert.DoesNotContain("حالت A", outcome.ErrorMessage, StringComparison.Ordinal);

            // Even if the operator deletes the certificate anyway, the fresh certificate issued
            // on the unsupported curve must still be rejected: a successful renewal may never
            // return another unusable certificate.
            RemoveCertificate(storeLocation, FindThumbprintsBoundToKeyName(storeLocation, ProvisioningKeyName).Single());
            using var secondOutput = new StringWriter();
            var second = WindowsCngSigningCertificateCreation.Run(
                LicenseKeyId, ProvisioningKeyId, storeLocation.ToString(), 365, secondOutput);

            Assert.Equal(1, second.ExitCode);
            Assert.Contains("certificate_algorithm_unsupported", second.ErrorMessage, StringComparison.Ordinal);
            Assert.DoesNotContain("حالت A", second.ErrorMessage, StringComparison.Ordinal);
        }
        finally
        {
            Cleanup(storeLocation);
        }

        await Task.CompletedTask;
    }

    [Fact]
    public async Task ExpiredCertificateAfterKeyRecreationIsDetectedAsMismatchNotRenewal()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "The real CNG creation runs only on Windows; the Vendor CI Windows job executes it.");

        var storeLocation = StoreLocation.LocalMachine;
        try
        {
            using var firstOutput = new StringWriter();
            var first = WindowsCngSigningCertificateCreation.Run(
                LicenseKeyId, ProvisioningKeyId, storeLocation.ToString(), 365, firstOutput);
            Assert.Equal(0, first.ExitCode);
            var licenseThumbprint = ParseReport(firstOutput.ToString()).Certificates[0]["thumbprint"];

            // Expire the license certificate on the CURRENT key...
            RemoveCertificate(storeLocation, licenseThumbprint);
            AddCertificateSignedByItsKey(
                storeLocation, LicenseKeyName, "CN=Expired Test",
                DateTime.UtcNow.AddDays(-10), DateTime.UtcNow.AddDays(-5));

            // ...then recreate the key under the same name: the stored certificate now belongs to
            // a different key pair. The expiry must not hide the mismatch — an in-place renewal
            // would claim the public key is unchanged although it changed.
            if (CngKey.Exists(LicenseKeyName, CngProvider.MicrosoftSoftwareKeyStorageProvider, CngKeyOpenOptions.MachineKey))
            {
                using var oldKey = CngKey.Open(
                    LicenseKeyName, CngProvider.MicrosoftSoftwareKeyStorageProvider, CngKeyOpenOptions.MachineKey);
                oldKey.Delete();
            }

            using (var recreatedKey = CngKey.Create(
                CngAlgorithm.ECDsaP256,
                LicenseKeyName,
                new CngKeyCreationParameters
                {
                    KeyUsage = CngKeyUsages.Signing,
                    ExportPolicy = CngExportPolicies.None,
                    KeyCreationOptions = CngKeyCreationOptions.MachineKey
                }))
            {
            }

            using var secondOutput = new StringWriter();
            var second = WindowsCngSigningCertificateCreation.Run(
                LicenseKeyId, ProvisioningKeyId, storeLocation.ToString(), 365, secondOutput);

            Assert.Equal(1, second.ExitCode);
            Assert.Contains("certificate_validity_window_invalid", second.ErrorMessage, StringComparison.Ordinal);
            Assert.Contains("certificate_does_not_match_private_key", second.ErrorMessage, StringComparison.Ordinal);
            Assert.Contains("حالت B", second.ErrorMessage, StringComparison.Ordinal);
            Assert.DoesNotContain("حالت A", second.ErrorMessage, StringComparison.Ordinal);
        }
        finally
        {
            Cleanup(storeLocation);
        }

        await Task.CompletedTask;
    }

    [Fact]
    public async Task CertificateBoundToADifferentKeyIsRejectedByThePolicy()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "The real CNG creation runs only on Windows; the Vendor CI Windows job executes it.");

        var storeLocation = StoreLocation.LocalMachine;
        try
        {
            using var firstOutput = new StringWriter();
            var first = WindowsCngSigningCertificateCreation.Run(
                LicenseKeyId, ProvisioningKeyId, storeLocation.ToString(), 365, firstOutput);
            Assert.Equal(0, first.ExitCode);
            var licenseThumbprint = ParseReport(firstOutput.ToString()).Certificates[0]["thumbprint"];

            // The matching certificate passes; a certificate from an independent ephemeral key must
            // be rejected even though a store key-name binding could make it look usable. (.NET
            // itself refuses CopyWithPrivateKey on mismatch, so the guard is exercised directly.)
            using var matchingCertificate = OpenStoreCertificate(storeLocation, licenseThumbprint);
            using var cngKey = CngKey.Open(
                LicenseKeyName, CngProvider.MicrosoftSoftwareKeyStorageProvider, CngKeyOpenOptions.MachineKey);
            Assert.Null(WindowsCngCertificatePolicy.ValidateCertificateMatchesKey(matchingCertificate, cngKey));

            using var ephemeral = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=Foreign Key Test", ephemeral, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
            using var foreignCertificate = request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(365));
            Assert.Equal(
                "certificate_does_not_match_private_key",
                WindowsCngCertificatePolicy.ValidateCertificateMatchesKey(foreignCertificate, cngKey));

            // A certificate with no public key at all is also rejected.
            using var rsaCertificate = new CertificateRequest(
                "CN=Rsa Foreign", RSA.Create(2048), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                .CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(365));
            Assert.Equal(
                "certificate_public_key_missing",
                WindowsCngCertificatePolicy.ValidateCertificateMatchesKey(rsaCertificate, cngKey));
        }
        finally
        {
            Cleanup(storeLocation);
        }

        await Task.CompletedTask;
    }

    private sealed record ProvisioningReport(
        Dictionary<string, string> Root,
        List<Dictionary<string, string>> Certificates,
        Dictionary<string, string> EnvironmentVariables,
        Dictionary<string, string> Settings,
        List<Dictionary<string, string>> TrustEntries);

    private static ProvisioningReport ParseReport(string json)
    {
        // Copy every field out of the document before disposal: JsonElement values reference the
        // document's lifetime and must never escape this scope.
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        static Dictionary<string, string> ReadObject(JsonElement element) =>
            element.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.ToString());

        var certificates = root.GetProperty("certificates").EnumerateArray()
            .Select(entry => new Dictionary<string, string>(ReadObject(entry)))
            .ToList();
        var environmentVariables = root.GetProperty("environmentVariables").EnumerateArray()
            .ToDictionary(entry => entry.GetProperty("Key").GetString()!, entry => entry.GetProperty("Value").GetString()!);
        var settingsSection = root.GetProperty("settings").GetProperty("Signing:CertificateStore");
        var settings = settingsSection.EnumerateObject()
            .Where(property => property.Value.ValueKind == JsonValueKind.Object)
            .SelectMany(property => property.Value.EnumerateObject().Select(inner => ($"{property.Name}:{inner.Name}", inner.Value.ToString())))
            .Concat(settingsSection.EnumerateObject()
                .Where(property => property.Value.ValueKind != JsonValueKind.Object)
                .Select(property => (property.Name, property.Value.ToString())))
            .ToDictionary(entry => entry.Item1, entry => entry.Item2);
        var trustEntries = root.GetProperty("trustEntries").EnumerateArray()
            .Select(entry => new Dictionary<string, string>(ReadObject(entry)))
            .ToList();

        return new ProvisioningReport(
            ReadObject(root),
            certificates,
            environmentVariables,
            settings,
            trustEntries);
    }

    private static X509Certificate2 OpenStoreCertificate(StoreLocation storeLocation, string thumbprint)
    {
        using var store = new X509Store(StoreName.My, storeLocation);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        var matches = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false);
        Assert.Single(matches);
        return matches[0];
    }

    private static X509Certificate2Collection OpenStore(StoreLocation storeLocation)
    {
        var store = new X509Store(StoreName.My, storeLocation);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        return store.Certificates;
    }

    private static void RemoveCertificate(StoreLocation storeLocation, string thumbprint)
    {
        using var store = new X509Store(StoreName.My, storeLocation);
        store.Open(OpenFlags.ReadWrite);
        var matches = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false);
        foreach (var match in matches)
        {
            store.Remove(match);
        }
    }

    /// <summary>
    /// Adds a certificate genuinely signed by the named KSP key with an explicit validity window
    /// (used to stage an expired certificate for the rejection tests).
    /// </summary>
    private static string AddCertificateSignedByItsKey(
        StoreLocation storeLocation,
        string keyName,
        string subject,
        DateTime notBefore,
        DateTime notAfter)
    {
        using var cngKey = CngKey.Open(
            keyName, CngProvider.MicrosoftSoftwareKeyStorageProvider,
            storeLocation == StoreLocation.LocalMachine ? CngKeyOpenOptions.MachineKey : CngKeyOpenOptions.None);
        using var ecdsa = new ECDsaCng(cngKey);
        var request = new CertificateRequest(subject, ecdsa, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        using var generated = request.Create(
            new X500DistinguishedName(subject),
            X509SignatureGenerator.CreateForECDsa(ecdsa),
            new DateTimeOffset(notBefore, TimeSpan.Zero),
            new DateTimeOffset(notAfter, TimeSpan.Zero),
            serial);
        using var certificate = generated.CopyWithPrivateKey(ecdsa);
        using var store = new X509Store(StoreName.My, storeLocation);
        store.Open(OpenFlags.ReadWrite);
        store.Add(certificate);
        return certificate.Thumbprint;
    }

    private static List<string> FindThumbprintsBoundToKeyName(StoreLocation storeLocation, string keyName)
    {
        var thumbprints = new List<string>();
        using var store = new X509Store(StoreName.My, storeLocation);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        foreach (var candidate in store.Certificates)
        {
            try
            {
                using var privateKey = candidate.GetECDsaPrivateKey();
                if (privateKey is ECDsaCng cng &&
                    string.Equals(cng.Key.KeyName, keyName, StringComparison.OrdinalIgnoreCase))
                {
                    thumbprints.Add(candidate.Thumbprint);
                }
            }
            catch
            {
                candidate.Dispose();
            }
        }

        return thumbprints;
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

/// <summary>
/// Platform-neutral structural certificate policy rules used by the D-107 signer: expired
/// certificates, unsupported curves and missing DigitalSignature key usage must all be rejected
/// before any signature is produced or any provisioning step reports success.
/// </summary>
public sealed class WindowsCngCertificatePolicyStructuralTests
{
    [Fact]
    public void ValidCertificatePassesStructuralValidation()
    {
        using var certificate = CreateSelfSignedCertificate(
            ECCurve.NamedCurves.nistP256, X509KeyUsageFlags.DigitalSignature,
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(365));

        Assert.Null(WindowsCngCertificatePolicy.ValidateStructural(certificate, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void ExpiredCertificateIsRejected()
    {
        using var certificate = CreateSelfSignedCertificate(
            ECCurve.NamedCurves.nistP256, X509KeyUsageFlags.DigitalSignature,
            DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddHours(-1));

        Assert.Equal(
            "certificate_validity_window_invalid",
            WindowsCngCertificatePolicy.ValidateStructural(certificate, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void NotYetValidCertificateIsRejected()
    {
        using var certificate = CreateSelfSignedCertificate(
            ECCurve.NamedCurves.nistP256, X509KeyUsageFlags.DigitalSignature,
            DateTimeOffset.UtcNow.AddHours(2), DateTimeOffset.UtcNow.AddDays(365));

        Assert.Equal(
            "certificate_validity_window_invalid",
            WindowsCngCertificatePolicy.ValidateStructural(certificate, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void UnsupportedCurveIsRejected()
    {
        using var certificate = CreateSelfSignedCertificate(
            ECCurve.NamedCurves.nistP384, X509KeyUsageFlags.DigitalSignature,
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(365));

        Assert.Equal(
            "certificate_algorithm_unsupported",
            WindowsCngCertificatePolicy.ValidateStructural(certificate, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void KeyUsageWithoutDigitalSignatureIsRejected()
    {
        using var certificate = CreateSelfSignedCertificate(
            ECCurve.NamedCurves.nistP256, X509KeyUsageFlags.KeyEncipherment,
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(365));

        Assert.Equal(
            "certificate_key_usage_invalid",
            WindowsCngCertificatePolicy.ValidateStructural(certificate, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void MissingKeyUsageIsRejected()
    {
        var request = new CertificateRequest(
            "CN=No Key Usage",
            ECDsa.Create(ECCurve.NamedCurves.nistP256),
            HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(365));

        Assert.Equal(
            "certificate_key_usage_invalid",
            WindowsCngCertificatePolicy.ValidateStructural(certificate, DateTimeOffset.UtcNow));
    }

    private static X509Certificate2 CreateSelfSignedCertificate(
        ECCurve curve,
        X509KeyUsageFlags keyUsages,
        DateTimeOffset notBefore,
        DateTimeOffset notAfter)
    {
        using var key = ECDsa.Create(curve);
        var request = new CertificateRequest("CN=Structural Policy Test", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(keyUsages, critical: true));
        return request.CreateSelfSigned(notBefore, notAfter);
    }
}
