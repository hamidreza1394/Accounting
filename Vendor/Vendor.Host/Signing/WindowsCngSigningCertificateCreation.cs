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
            var created = new List<(string Purpose, string KeyId, X509Certificate2 Certificate)>
            {
                ("license", licenseKeyId!, EnsureCertificate(
                    LicenseKeyNamePrefix + licenseKeyId,
                    licenseKeyId!,
                    "Faranou Vendor License Signing (self-signed)",
                    parsedStoreLocation,
                    validDays)),
                ("provisioning", provisioningKeyId!, EnsureCertificate(
                    ProvisioningKeyNamePrefix + provisioningKeyId,
                    provisioningKeyId!,
                    "Faranou Vendor Provisioning Signing (self-signed)",
                    parsedStoreLocation,
                    validDays))
            };
            if (!string.IsNullOrWhiteSpace(operationalCommandKeyId))
            {
                created.Add(("operational-command", operationalCommandKeyId!, EnsureCertificate(
                    OperationalCommandKeyNamePrefix + operationalCommandKeyId,
                    operationalCommandKeyId!,
                    "Faranou Vendor Operational Command Signing (self-signed)",
                    parsedStoreLocation,
                    validDays)));
            }

            try
            {
                // Fail closed if anything about the created keys violates the D-107 policy.
                var keyErrors = created
                    .Select(entry => (entry.Purpose, Error: WindowsCngCertificatePolicy.ValidatePrivateKey(entry.Certificate, machineKey)))
                    .Where(entry => entry.Error is not null)
                    .ToList();
                if (keyErrors.Count > 0)
                {
                    return new CreationOutcome(
                        1,
                        $"کلید ساخته‌شده شرایط D-107 را ندارد ({string.Join(", ", keyErrors.Select(entry => $"{entry.Purpose}={entry.Error}"))}). هیچ تنظیمی ثبت نشد.");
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

                var result = JsonSerializer.Serialize(new
                {
                    storeLocation = parsedStoreLocation.ToString(),
                    certificates = created.Select(entry => ToExport(entry.Purpose, entry.KeyId, entry.Certificate)).ToList(),
                    nextSteps = new[]
                    {
                        "۱) برای هر KeyId مقدار FARANO_VENDOR_Signing__CertificateStore__LicenseKey__Thumbprint و ProvisioningKey__Thumbprint (و برای فرمان Lock/Unlock سه‌گانهٔ OperationalCommandKey:KeyId/Thumbprint) را با اثر انگشت بالا تنظیم کنید (یا پروفایل Vendor.Host.SoftwareSigning را تکمیل کنید).",
                        "۲) کلید عمومی هر Purpose را با --signing-certificate export-public دریافت و در Trust Store مربوطه (Licensing:TrustedSigningKeys و ProvisioningSigningTrust:Keys و OperationalCommandSigningTrust:Keys) ثبت کنید.",
                        "۳) Vendor را اجرا کنید؛ صدور مجوز و فرمان Lock/Unlock با امضای SoftwareProtected انجام می‌شود. کلید خصوصی هیچ‌گاه از KSP خارج نمی‌شود."
                    }
                });
                output.WriteLine(result);
                return new CreationOutcome(0, null, result);
            }
            finally
            {
                foreach (var (_, _, certificate) in created)
                {
                    certificate.Dispose();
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

    /// <summary>Reuses the persisted KSP key for an existing KeyId; never regenerates under the same name.</summary>
    private static X509Certificate2 EnsureCertificate(
        string keyName,
        string keyId,
        string subject,
        StoreLocation storeLocation,
        int validDays)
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

        var existing = FindCertificateInStore(storeLocation, cngKey);
        if (existing is not null)
        {
            cngKey.Dispose();
            return existing;
        }

        using var ecdsa = new ECDsaCng(cngKey);
        var request = new CertificateRequest(subject, ecdsa, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));

        var notBefore = DateTimeOffset.UtcNow.AddMinutes(-5);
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
        return certificate;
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
            notAfterUtc = certificate.NotAfter.ToUniversalTime().ToString("O"),
            publicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(publicKey.ExportSubjectPublicKeyInfo())
        };
    }

    private static bool IsValidVersionedKeyId(string? keyId) =>
        !string.IsNullOrWhiteSpace(keyId) && VersionedKeyIdPattern().IsMatch(keyId);
}
