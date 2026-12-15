using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Faranou.Vendor.Host.Signing;

/// <summary>
/// Hardware-free provisioning step for the D-107 Windows CNG signer: creates two purpose-separated
/// self-signed ECDSA P-256 certificates whose private keys live in the Windows CNG Software KSP
/// (MicrosoftSoftwareKeyStorageProvider) with an export policy that forbids any export. Keys are
/// persisted by stable KSP names and are never regenerated for an existing KeyId, so restarts keep
/// the same keys. This is a provisioning helper: it never runs during normal host startup and it
/// never outputs private key material.
/// </summary>
public static partial class WindowsCngSigningCertificateCreation
{
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,49}-v[1-9][0-9]*$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionedKeyIdPattern();

    public const string CreateSelfSignedAction = "create-self-signed";
    public const string LicenseKeyNamePrefix = "FaranouVendor.Signing.license.";
    public const string ProvisioningKeyNamePrefix = "FaranouVendor.Signing.provisioning.";
    public const string OperationalCommandKeyNamePrefix = "FaranouVendor.Signing.operational-command.";

    public sealed record CreationOutcome(int ExitCode, string? ErrorMessage, string? ResultJson = null);

    /// <summary>One provisioned purpose certificate plus its validation verdict (null = acceptable).</summary>
    private sealed record ProvisionedCertificate(string Purpose, string KeyId, X509Certificate2 Certificate, string? ValidationError);

    public static CreationOutcome Run(
        string? licenseKeyId,
        string? provisioningKeyId,
        string storeLocation,
        int validDays,
        TextWriter output,
        string? operationalCommandKeyId = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new CreationOutcome(
                2,
                "create-self-signed فقط روی Windows پشتیبانی می‌شود (CNG Software KSP جزء ویندوز است).");
        }

        if (!IsValidVersionedKeyId(licenseKeyId) || !IsValidVersionedKeyId(provisioningKeyId) ||
            (operationalCommandKeyId is not null && !IsValidVersionedKeyId(operationalCommandKeyId)))
        {
            return new CreationOutcome(
                2,
                "شناسهٔ کلید باید با الگوی نسخه‌دار مطابقت کند: حروف کوچک/عدد/خط تیره و پسوند -v<عدد> (مثال: vendor-license-v1).");
        }

        if (string.Equals(licenseKeyId, provisioningKeyId, StringComparison.Ordinal) ||
            (!string.IsNullOrWhiteSpace(operationalCommandKeyId) &&
             (string.Equals(operationalCommandKeyId, licenseKeyId, StringComparison.Ordinal) ||
              string.Equals(operationalCommandKeyId, provisioningKeyId, StringComparison.Ordinal))))
        {
            return new CreationOutcome(
                2,
                "شناسهٔ کلید هر Purpose باید متفاوت باشد تا تفکیک کلیدها حفظ شود.");
        }

        if (validDays is < 30 or > 3650)
        {
            return new CreationOutcome(
                2,
                "طول اعتبار گواهی باید بین ۳۰ و ۳۶۵۰ روز باشد.");
        }

        if (!Enum.TryParse(storeLocation, ignoreCase: true, out StoreLocation parsedStoreLocation) ||
            (parsedStoreLocation != StoreLocation.CurrentUser && parsedStoreLocation != StoreLocation.LocalMachine))
        {
            return new CreationOutcome(
                2,
                "موقعیت Store باید CurrentUser یا LocalMachine باشد.");
        }

        try
        {
            var machineKey = parsedStoreLocation == StoreLocation.LocalMachine;
            var now = DateTimeOffset.UtcNow;
            var created = new List<ProvisionedCertificate>
            {
                Provision("license", licenseKeyId!, LicenseKeyNamePrefix, "CN=Faranou Vendor License Signing", parsedStoreLocation, validDays, now),
                Provision("provisioning", provisioningKeyId!, ProvisioningKeyNamePrefix, "CN=Faranou Vendor Provisioning Signing", parsedStoreLocation, validDays, now)
            };
            if (!string.IsNullOrWhiteSpace(operationalCommandKeyId))
            {
                created.Add(Provision("operational-command", operationalCommandKeyId!, OperationalCommandKeyNamePrefix, "CN=Faranou Vendor Operational Command Signing", parsedStoreLocation, validDays, now));
            }

            try
            {
                // Fail closed if anything about the created keys violates the D-107 policy or the
                // certificate is not structurally usable: an expired certificate, an unsupported
                // curve, a missing DigitalSignature key usage or a certificate that does not belong
                // to its CNG key must be reported, never silently accepted or replaced.
                var validationErrors = created
                    .Where(entry => entry.ValidationError is not null)
                    .Select(entry => (entry.Purpose, Error: entry.ValidationError!))
                    .ToList();
                var keyErrors = created
                    .Select(entry => (entry.Purpose, Error: WindowsCngCertificatePolicy.ValidatePrivateKey(entry.Certificate, machineKey)))
                    .Where(entry => entry.Error is not null)
                    .Select(entry => (entry.Purpose, Error: entry.Error!))
                    .ToList();
                var allErrors = validationErrors.Concat(keyErrors).ToList();
                if (allErrors.Count > 0)
                {
                    return new CreationOutcome(
                        1,
                        $"گواهی یا کلید ساخته‌شده/موجود شرایط D-107 را ندارد ({string.Join(", ", allErrors.Select(entry => $"{entry.Purpose}={entry.Error}"))}). هیچ کلید یا گواهی‌ای جایگزین نشد؛ برای صدور گواهی تازه روی همان کلید، فقط گواهی نامعتبر را از Certificate Store حذف و دستور را دوباره اجرا کنید (شناسهٔ کلید تغییر نمی‌کند). اگر خود کلید خصوصی از دست رفته است، طبق Vendor/README.md یک KeyId نسخهٔ جدید انتخاب کنید.");
                }

                for (var first = 0; first < created.Count; first++)
                {
                    for (var second = first + 1; second < created.Count; second++)
                    {
                        if (WindowsCngCertificatePolicy.HaveSamePublicKey(created[first].Certificate, created[second].Certificate))
                        {
                            return new CreationOutcome(
                                1,
                                $"کلید عمومی {created[first].Purpose} و {created[second].Purpose} یکسان شد؛ تفکیک کلیدها حفظ نشد. هیچ تنظیمی ثبت نشد.");
                        }
                    }
                }

                var result = JsonSerializer.Serialize(BuildProvisioningReport(
                    parsedStoreLocation.ToString(),
                    created,
                    operationalCommandKeyId));
                output.WriteLine(result);
                return new CreationOutcome(0, null, result);
            }
            finally
            {
                foreach (var provisioned in created)
                {
                    provisioned.Certificate.Dispose();
                }
            }
        }
        catch (CryptographicException exception)
        {
            // NCrypt error messages carry no key material; surfacing them makes the provisioning
            // failure actionable instead of a bare exception type.
            return new CreationOutcome(
                1,
                "ساخت کلید/گواهی در Windows CNG ناموفق بود. برای StoreLocation=LocalMachine اجرا با دسترسی Administrator لازم است؛ خطای سیستمی: " + exception.Message + " (HRESULT=0x" + exception.HResult.ToString("X8") + ").");
        }
        catch (UnauthorizedAccessException)
        {
            return new CreationOutcome(
                1,
                "دسترسی نوشتن به Certificate Store وجود ندارد. برای LocalMachine با دسترسی Administrator اجرا کنید یا از CurrentUser استفاده کنید.");
        }
    }

    /// <summary>
    /// Opens or creates the persisted KSP key for the KeyId (never regenerated under the same name),
    /// then returns the matching certificate together with a structural validation verdict. An
    /// unusable existing certificate is reported, never replaced and never silently accepted.
    /// </summary>
    private static ProvisionedCertificate Provision(
        string purpose,
        string keyId,
        string keyNamePrefix,
        string subject,
        StoreLocation storeLocation,
        int validDays,
        DateTimeOffset now)
    {
        var keyName = keyNamePrefix + keyId;
        var (certificate, certificateError) = EnsureCertificate(keyName, subject, storeLocation, validDays, now);
        return new ProvisionedCertificate(purpose, keyId, certificate, certificateError);
    }

    /// <summary>Reuses the persisted KSP key for an existing KeyId; never regenerates under the same name.</summary>
    private static (X509Certificate2 Certificate, string? ValidationError) EnsureCertificate(
        string keyName,
        string subject,
        StoreLocation storeLocation,
        int validDays,
        DateTimeOffset now)
    {
        var machineKey = storeLocation == StoreLocation.LocalMachine;
        var openOptions = machineKey ? CngKeyOpenOptions.MachineKey : CngKeyOpenOptions.None;
        var creationOptions = machineKey ? CngKeyCreationOptions.MachineKey : CngKeyCreationOptions.None;

        CngKey cngKey;
        if (CngKey.Exists(keyName, CngProvider.MicrosoftSoftwareKeyStorageProvider, openOptions))
        {
            cngKey = CngKey.Open(keyName, CngProvider.MicrosoftSoftwareKeyStorageProvider, openOptions);
        }
        else
        {
            cngKey = CngKey.Create(
                CngAlgorithm.ECDsaP256,
                keyName,
                new CngKeyCreationParameters
                {
                    // Do not pin the provider explicitly: the machine default resolves to the
                    // Microsoft software KSP, and pinning it breaks EC key creation on some
                    // Windows builds (NTE_PROV_TYPE_INVALID).
                    ExportPolicy = CngExportPolicies.None,
                    KeyCreationOptions = creationOptions,
                    KeyUsage = CngKeyUsages.Signing
                });
        }

        try
        {
            var existing = FindCertificateInStore(storeLocation, cngKey);
            if (existing is not null)
            {
                // The stored certificate must be structurally usable and must really belong to the
                // opened KSP key; anything else is reported instead of replaced.
                var existingError = ValidateCertificateUsability(existing, cngKey, now);
                return (existing, existingError);
            }

            using var ecdsa = new ECDsaCng(cngKey);
            var request = new CertificateRequest(subject, ecdsa, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));

            var notBefore = now.AddMinutes(-5);
            var notAfter = notBefore.AddDays(validDays);

            // Sign manually instead of CreateSelfSigned: the generator signs with the KSP key and
            // CopyWithPrivateKey associates it, so the non-exportable private key is never exported
            // and no certificate copy constructor re-resolves the key.
            var serial = RandomNumberGenerator.GetBytes(16);
            serial[0] &= 0x7F; // keep the serial number positive
            using var generated = request.Create(
                new X500DistinguishedName(subject),
                X509SignatureGenerator.CreateForECDsa(ecdsa),
                notBefore,
                notAfter,
                serial);
            var certificate = generated.CopyWithPrivateKey(ecdsa);

            using var store = new X509Store(StoreName.My, storeLocation);
            store.Open(OpenFlags.ReadWrite);
            store.Add(certificate);
            return (certificate, null);
        }
        finally
        {
            cngKey.Dispose();
        }
    }

    /// <summary>Structural usability of one certificate plus binding to its CNG key (public SPKI only).</summary>
    private static string? ValidateCertificateUsability(X509Certificate2 certificate, CngKey cngKey, DateTimeOffset now)
    {
        var structuralError = WindowsCngCertificatePolicy.ValidateStructural(certificate, now);
        if (structuralError is not null)
        {
            return structuralError;
        }

        using var certificateKey = certificate.GetECDsaPublicKey();
        if (certificateKey is null)
        {
            return "certificate_public_key_missing";
        }

        using var keyPublic = new ECDsaCng(cngKey);
        var certificateSpki = certificateKey.ExportSubjectPublicKeyInfo();
        var keySpki = keyPublic.ExportSubjectPublicKeyInfo();
        return certificateSpki.AsSpan().SequenceEqual(keySpki)
            ? null
            : "certificate_does_not_match_private_key";
    }

    private static X509Certificate2? FindCertificateInStore(StoreLocation storeLocation, CngKey cngKey)
    {
        using var store = new X509Store(StoreName.My, storeLocation);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        foreach (var candidate in store.Certificates)
        {
            try
            {
                using var candidateKey = candidate.GetECDsaPrivateKey();
                if (candidateKey is ECDsaCng candidateCng &&
                    string.Equals(candidateCng.Key.KeyName, cngKey.KeyName, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
            catch
            {
                candidate.Dispose();
            }
        }

        return null;
    }

    private static object ToExport(string purpose, string keyId, X509Certificate2 certificate)
    {
        using var publicKey = certificate.GetECDsaPublicKey()
            ?? throw new InvalidOperationException("The created certificate has no ECDSA public key.");
        return new
        {
            purpose,
            keyId,
            thumbprint = certificate.Thumbprint,
            subject = certificate.Subject,
            notBeforeUtc = certificate.NotBefore.ToUniversalTime().ToString("O"),
            notAfterUtc = certificate.NotAfter.ToUniversalTime().ToString("O"),
            publicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(publicKey.ExportSubjectPublicKeyInfo())
        };
    }

    /// <summary>
    /// Complete, operator-ready provisioning report: every environment variable and trust entry the
    /// operator must register, derived from the exact certificates and arguments of this run. The
    /// report contains public material only (thumbprints, subjects, SPKI) and never private keys.
    /// </summary>
    private static object BuildProvisioningReport(
        string storeLocation,
        IReadOnlyList<ProvisionedCertificate> created,
        string? operationalCommandKeyId)
    {
        var certificates = created.Select(entry => ToExport(entry.Purpose, entry.KeyId, entry.Certificate)).ToList();
        var license = created.Single(entry => entry.Purpose == "license");
        var provisioning = created.Single(entry => entry.Purpose == "provisioning");
        var operational = created.FirstOrDefault(entry => entry.Purpose == "operational-command");

        var environmentVariables = new List<KeyValuePair<string, string>>
        {
            new("FARANO_VENDOR_Signing__CertificateStore__Enabled", "true"),
            new("FARANO_VENDOR_Signing__CertificateStore__AssuranceLevel", WindowsCngSigningOptions.RequiredAssuranceLevel),
            new("FARANO_VENDOR_Signing__CertificateStore__StoreLocation", storeLocation),
            new("FARANO_VENDOR_Signing__CertificateStore__StoreName", "My"),
            new("FARANO_VENDOR_Signing__CertificateStore__LicenseKey__KeyId", license.KeyId),
            new("FARANO_VENDOR_Signing__CertificateStore__LicenseKey__Thumbprint", license.Certificate.Thumbprint),
            new("FARANO_VENDOR_Signing__CertificateStore__ProvisioningKey__KeyId", provisioning.KeyId),
            new("FARANO_VENDOR_Signing__CertificateStore__ProvisioningKey__Thumbprint", provisioning.Certificate.Thumbprint)
        };
        if (operational is not null)
        {
            environmentVariables.Add(new("FARANO_VENDOR_Signing__CertificateStore__OperationalCommandKey__KeyId", operational.KeyId));
            environmentVariables.Add(new("FARANO_VENDOR_Signing__CertificateStore__OperationalCommandKey__Thumbprint", operational.Certificate.Thumbprint));
        }

        // The complete Signing:CertificateStore section, ready to paste into a deployment
        // configuration source (secrets store, environment file, service configuration).
        var settings = new Dictionary<string, object>
        {
            ["Enabled"] = true,
            ["AssuranceLevel"] = WindowsCngSigningOptions.RequiredAssuranceLevel,
            ["StoreLocation"] = storeLocation,
            ["StoreName"] = "My",
            ["LicenseKey"] = new Dictionary<string, string>
            {
                ["KeyId"] = license.KeyId,
                ["Thumbprint"] = license.Certificate.Thumbprint
            },
            ["ProvisioningKey"] = new Dictionary<string, string>
            {
                ["KeyId"] = provisioning.KeyId,
                ["Thumbprint"] = provisioning.Certificate.Thumbprint
            }
        };
        if (operational is not null)
        {
            settings["OperationalCommandKey"] = new Dictionary<string, string>
            {
                ["KeyId"] = operational.KeyId,
                ["Thumbprint"] = operational.Certificate.Thumbprint
            };
        }

        var trustEntries = new List<object>
        {
            // The license trust store is keyed by KeyId: Licensing:TrustedSigningKeys:<keyId>:...
            new
            {
                section = $"Licensing:TrustedSigningKeys:{license.KeyId}",
                purpose = "license",
                keyId = license.KeyId,
                publicKeySubjectPublicKeyInfoBase64 = SpkiBase64(license.Certificate)
            },
            new
            {
                section = "ProvisioningSigningTrust:Keys",
                purpose = "provisioning",
                keyId = provisioning.KeyId,
                publicKeySubjectPublicKeyInfoBase64 = SpkiBase64(provisioning.Certificate)
            }
        };
        if (operational is not null)
        {
            // The operational command trust is independent from the provisioning-acknowledgement
            // trust and from the provisioning-package trust (D-134); never merge them.
            trustEntries.Add(new
            {
                section = "OperationalCommandSigningTrust:Keys",
                purpose = "operational-command",
                keyId = operational.KeyId,
                publicKeySubjectPublicKeyInfoBase64 = SpkiBase64(operational.Certificate)
            });
        }

        var purposes = operational is null
            ? "License و Provisioning"
            : "License و Provisioning و OperationalCommand";
        return new
        {
            storeLocation,
            storeName = "My",
            assuranceLevel = WindowsCngSigningOptions.RequiredAssuranceLevel,
            certificates,
            environmentVariables,
            settings = new Dictionary<string, object> { ["Signing:CertificateStore"] = settings },
            trustEntries,
            nextSteps = new[]
            {
                $"۱) کلیدهای {purposes} ساخته یا بازیابی شدند (اجرای مجدد همین دستور چیزی را تغییر نمی‌دهد؛ هر کلید فقط با KeyId نسخهٔ خودش معتبر است).",
                "۲) متغیرهای محیطی فهرست environmentVariables را دقیقاً با همان مقادیر تنظیم کنید (یا بخش settings را در منبع پیکربندی امن خود بگذارید). هیچ مقدار محرمانه‌ای در این خروجی نیست؛ کلید خصوصی در KSP می‌ماند.",
                "۳) برای هر Purpose، مقدار publicKeySubjectPublicKeyInfoBase64 را در Trust Store متناظر همان بخش (trustEntries) ثبت کنید: License در Licensing:TrustedSigningKeys، Provisioning در ProvisioningSigningTrust:Keys و فرمان Lock/Unlock در OperationalCommandSigningTrust:Keys؛ این سه Trust Store مستقل‌اند و ProvisioningAcknowledgementTrust ربطی به کلید OperationalCommand ندارد.",
                "۴) Vendor را Restart کنید؛ /health/signing باید Healthy شود. سپس صدور مجوز و فرمان Lock/Unlock با امضای SoftwareProtected کار می‌کند و Customer همچنان امضا و Binding را مستقل اعتبارسنجی می‌کند. کلید عمومی همین خروجی را می‌توانید بعداً با --signing-certificate export-public دوباره دریافت کنید."
            }
        };
    }

    private static string SpkiBase64(X509Certificate2 certificate)
    {
        using var publicKey = certificate.GetECDsaPublicKey()
            ?? throw new InvalidOperationException("The created certificate has no ECDSA public key.");
        return Convert.ToBase64String(publicKey.ExportSubjectPublicKeyInfo());
    }

    private static bool IsValidVersionedKeyId(string? keyId) =>
        !string.IsNullOrWhiteSpace(keyId) && VersionedKeyIdPattern().IsMatch(keyId);
}
