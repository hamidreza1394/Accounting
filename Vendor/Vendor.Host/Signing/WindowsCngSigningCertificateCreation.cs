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
/// the same keys. This is a provisioning helper: it runs at host startup only through the opt-in Development <see cref="WindowsCngAutomaticSigning"/> and it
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
    public const string OfflineRevocationKeyNamePrefix = "FaranouVendor.Signing.offline-revocation.";

    public sealed record CreationOutcome(int ExitCode, string? ErrorMessage, string? ResultJson = null);

    /// <summary>One provisioned purpose certificate plus its validation verdict (null = acceptable).</summary>
    internal sealed record ProvisionedCertificate(string Purpose, string KeyId, X509Certificate2 Certificate, string? ValidationError);

    /// <summary>
    /// Failures that only invalidate the certificate while the persisted D-107 private key stays
    /// healthy: deleting the certificate and re-running with the SAME KeyId renews in place and
    /// keeps the public key (and every registered trust entry) unchanged. Any other failure
    /// (unsupported curve, missing public key, non-CNG/foreign/exportable/non-MachineKey key or a
    /// mismatched pair) means the key itself must never be reused under the same KeyId.
    /// </summary>
    private static readonly string[] CertificateRenewalErrors =
    {
        "certificate_validity_window_invalid",
        "certificate_key_usage_invalid"
    };

    public static CreationOutcome Run(
        string? licenseKeyId,
        string? provisioningKeyId,
        string storeLocation,
        int validDays,
        TextWriter output,
        string? operationalCommandKeyId = null,
        string? offlineRevocationKeyId = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new CreationOutcome(
                2,
                "create-self-signed فقط روی Windows پشتیبانی می‌شود (CNG Software KSP جزء ویندوز است).");
        }

        if (!IsValidVersionedKeyId(licenseKeyId) || !IsValidVersionedKeyId(provisioningKeyId) ||
            (operationalCommandKeyId is not null && !IsValidVersionedKeyId(operationalCommandKeyId)) ||
            (offlineRevocationKeyId is not null && !IsValidVersionedKeyId(offlineRevocationKeyId)))
        {
            return new CreationOutcome(
                2,
                "شناسهٔ کلید باید با الگوی نسخه‌دار مطابقت کند: حروف کوچک/عدد/خط تیره و پسوند -v<عدد> (مثال: vendor-license-v1).");
        }

        if (string.Equals(licenseKeyId, provisioningKeyId, StringComparison.Ordinal) ||
            (!string.IsNullOrWhiteSpace(operationalCommandKeyId) &&
             (string.Equals(operationalCommandKeyId, licenseKeyId, StringComparison.Ordinal) ||
              string.Equals(operationalCommandKeyId, provisioningKeyId, StringComparison.Ordinal))) ||
            (!string.IsNullOrWhiteSpace(offlineRevocationKeyId) &&
             (string.Equals(offlineRevocationKeyId, licenseKeyId, StringComparison.Ordinal) ||
              string.Equals(offlineRevocationKeyId, provisioningKeyId, StringComparison.Ordinal) ||
              string.Equals(offlineRevocationKeyId, operationalCommandKeyId, StringComparison.Ordinal))))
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
            if (!string.IsNullOrWhiteSpace(offlineRevocationKeyId))
            {
                created.Add(Provision("offline-revocation", offlineRevocationKeyId!, OfflineRevocationKeyNamePrefix, "CN=Faranou Vendor Offline Revocation Signing", parsedStoreLocation, validDays, now));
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
                    return new CreationOutcome(1, BuildRecoveryGuidance(allErrors));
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
                    operationalCommandKeyId,
                    offlineRevocationKeyId));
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
    /// Builds the operator recovery guidance for a failed provisioning run, split into the two
    /// genuinely different recovery paths: (A) a certificate-level failure on a healthy D-107 key
    /// is renewed in place under the SAME KeyId — the public key and every registered trust entry
    /// stay valid; (B) a key-level failure (exportable, foreign provider, non-CNG, non-P-256,
    /// wrong store scope, mismatched pair or a lost/re-created key) must NEVER reuse the KeyId —
    /// the operator creates a new versioned KeyId, updates KeyId/Thumbprint settings, registers
    /// the new public key in the Vendor and Customer trust stores and keeps the previous public
    /// key trusted for as long as historical licenses/packages/commands must validate. Nothing is
    /// replaced, deleted or rotated automatically; revocation of the old key happens only for an
    /// intentional compromise/distrust decision, never as a routine rotation step.
    ///
    /// Key-level failures take precedence PER PURPOSE: a purpose whose errors contain any
    /// non-certificate code never also receives the same-KeyId renewal instruction — following
    /// that instruction would reopen the broken key. Both paths stay available when different
    /// purposes require them.
    /// </summary>
    internal static string BuildRecoveryGuidance(IReadOnlyList<(string Purpose, string Error)> errors)
    {
        static string[] SplitErrorCodes(string error) =>
            error.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var details = string.Join(", ", errors.Select(entry => $"{entry.Purpose}={entry.Error}"));
        var parts = new List<string>
        {
            $"گواهی یا کلید ساخته‌شده/موجود شرایط D-107 را ندارد ({details}). هیچ کلید یا گواهی‌ای جایگزین، حذف یا بازتولید نشد."
        };

        var purposesWithKeyLevelFailure = errors
            .Where(entry => SplitErrorCodes(entry.Error)
                .Any(code => !CertificateRenewalErrors.Contains(code, StringComparer.Ordinal)))
            .Select(entry => entry.Purpose)
            .ToHashSet(StringComparer.Ordinal);

        var certificateErrors = errors
            .Where(entry => !purposesWithKeyLevelFailure.Contains(entry.Purpose))
            .ToList();
        if (certificateErrors.Count > 0)
        {
            var certificateDetails = string.Join(", ", certificateErrors.Select(entry => $"{entry.Purpose}={entry.Error}"));
            parts.Add(
                $"حالت A — کلید خصوصی سالم است و فقط گواهی نامعتبر است ({certificateDetails}): " +
                "همین گواهی‌ها را از Certificate Store حذف و همین دستور را با همان KeyId دوباره اجرا کنید؛ " +
                "گواهی تازه روی همان کلید ساخته می‌شود، کلید عمومی و Trust ثبت‌شده قبلی بدون تغییر می‌مانند؛ " +
                "سپس Thumbprint گواهی جدید را از خروجی موفق همین دستور در تنظیمات همان Purpose " +
                "(Signing:CertificateStore:LicenseKey/ProvisioningKey/OperationalCommandKey:Thumbprint) اعمال و Vendor را Restart کنید — " +
                "thumbprint قدیمی به گواهی حذف‌شده اشاره می‌کند و تا اعمال آن امضا در دسترس نیست.");
        }

        var keyErrors = errors
            .Where(entry => purposesWithKeyLevelFailure.Contains(entry.Purpose))
            .ToList();
        if (keyErrors.Count > 0)
        {
            var keyDetails = string.Join(", ", keyErrors.Select(entry => $"{entry.Purpose}={entry.Error}"));
            parts.Add(
                $"حالت B — کلید خصوصی ناسازگار یا مفقود است ({keyDetails}): " +
                "این KeyId را دوباره استفاده نکنید؛ حذف گواهی مشکلی را حل نمی‌کند و اجرای بعدی همان کلید ناسازگار را باز می‌کند. " +
                "برای هر Purpose آسیب‌دیده یک KeyId نسخهٔ جدید (مثلاً vendor-license-v1 → vendor-license-v2) با همین دستور بسازید، " +
                "مقادیر KeyId/Thumbprint تنظیمات را به‌روز کنید، کلید عمومی جدید را در Trust متناظر Vendor و Customer ثبت کنید " +
                "و کلید عمومی قبلی را تا زمانی که مجوزها/بسته‌ها/فرمان‌های تاریخی باید معتبر بمانند حفظ کنید " +
                "(حذف یا Revoked=true فقط برای compromise یا ابطال عمدی امنیتی، طبق سیاست). " +
                "اگر کلید خصوصی از دست رفته یا بازسازی شده است نیز همین مسیر KeyId جدید اعمال می‌شود.");
        }

        return string.Join(" ", parts);
    }

    /// <summary>
    /// Opens or creates the persisted KSP key for the KeyId (never regenerated under the same name),
    /// then returns the matching certificate together with every validation verdict that applies.
    /// Certificate-level and key-level checks run independently — an expired or wrong-usage
    /// certificate must never hide an unsupported curve or a certificate-to-key mismatch — and a
    /// freshly issued certificate is validated before it is stored, so a renewal can never report
    /// success while producing another unusable certificate. An unusable existing certificate is
    /// reported, never replaced and never silently accepted.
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
                // opened KSP key; anything else is reported instead of replaced. Every check runs
                // independently: a validity or usage failure must never hide a key-level failure
                // (unsupported curve or foreign certificate), because only the latter forbids
                // renewing under the same KeyId.
                return (existing, JoinErrors(CollectCertificateErrors(existing, cngKey, now)));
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

            // The freshly issued certificate is validated before it is stored: issuing on an
            // unsupported or foreign key must fail closed here instead of reporting a successful
            // renewal that produces another unusable certificate.
            var freshErrors = CollectCertificateErrors(certificate, cngKey, now);
            if (freshErrors.Count > 0)
            {
                return (certificate, JoinErrors(freshErrors));
            }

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

    /// <summary>
    /// Runs the structural, algorithm and certificate-to-key checks independently and returns
    /// every distinct error code (joined later as a comma-separated list), so a certificate-level
    /// failure never masks a key-level one.
    /// </summary>
    private static List<string> CollectCertificateErrors(
        X509Certificate2 certificate,
        CngKey cngKey,
        DateTimeOffset now)
    {
        var errors = new List<string>();
        void Add(string? error)
        {
            if (error is not null && !errors.Contains(error, StringComparer.Ordinal))
            {
                errors.Add(error);
            }
        }

        Add(WindowsCngCertificatePolicy.ValidateStructural(certificate, now));
        Add(WindowsCngCertificatePolicy.ValidateSupportedAlgorithm(certificate));
        Add(WindowsCngCertificatePolicy.ValidateCertificateMatchesKey(certificate, cngKey));
        return errors;
    }

    private static string? JoinErrors(IReadOnlyCollection<string> errors) =>
        errors.Count == 0 ? null : string.Join(", ", errors);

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
    /// Complete, operator-ready provisioning report: every environment variable, Vendor trust
    /// entry and Customer trust entry the operator must register, derived from the exact
    /// certificates and arguments of this run. The report contains public material only
    /// (thumbprints, subjects, SPKI) and never private keys.
    /// </summary>
    internal static object BuildProvisioningReport(
        string storeLocation,
        IReadOnlyList<ProvisionedCertificate> created,
        string? operationalCommandKeyId,
        string? offlineRevocationKeyId)
    {
        var certificates = created.Select(entry => ToExport(entry.Purpose, entry.KeyId, entry.Certificate)).ToList();
        var license = created.Single(entry => entry.Purpose == "license");
        var provisioning = created.Single(entry => entry.Purpose == "provisioning");
        var operational = created.FirstOrDefault(entry => entry.Purpose == "operational-command");
        var revocation = created.FirstOrDefault(entry => entry.Purpose == "offline-revocation");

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
        if (revocation is not null)
        {
            environmentVariables.Add(new("FARANO_VENDOR_Signing__CertificateStore__OfflineRevocationKey__KeyId", revocation.KeyId));
            environmentVariables.Add(new("FARANO_VENDOR_Signing__CertificateStore__OfflineRevocationKey__Thumbprint", revocation.Certificate.Thumbprint));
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
        if (revocation is not null)
        {
            settings["OfflineRevocationKey"] = new Dictionary<string, string>
            {
                ["KeyId"] = revocation.KeyId,
                ["Thumbprint"] = revocation.Certificate.Thumbprint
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
        if (revocation is not null)
        {
            // The offline-revocation trust (D-168) is likewise independent from every other
            // trust set; a revocation signer key is never a license or package signer key.
            trustEntries.Add(new
            {
                section = "OfflineRevocationSigningTrust:Keys",
                purpose = "offline-revocation",
                keyId = revocation.KeyId,
                publicKeySubjectPublicKeyInfoBase64 = SpkiBase64(revocation.Certificate)
            });
        }

        // Customer-side trust is independent: registering a key on the Vendor never makes it
        // trusted on the Customer installation. These entries are the exact Customer configuration
        // sections (public SPKI only) the operator must register over an authenticated channel.
        var customerTrustEntries = new List<object>
        {
            new
            {
                section = $"Licensing:TrustedLicenseKeys:{license.KeyId}",
                purpose = "license",
                keyId = license.KeyId,
                publicKeySubjectPublicKeyInfoBase64 = SpkiBase64(license.Certificate)
            },
            new
            {
                section = $"Provisioning:TrustedVendorKeys:{provisioning.KeyId}",
                purpose = "provisioning",
                keyId = provisioning.KeyId,
                publicKeySubjectPublicKeyInfoBase64 = SpkiBase64(provisioning.Certificate)
            }
        };
        if (operational is not null)
        {
            customerTrustEntries.Add(new
            {
                section = $"Provisioning:TrustedVendorCommandKeys:{operational.KeyId}",
                purpose = "operational-command",
                keyId = operational.KeyId,
                publicKeySubjectPublicKeyInfoBase64 = SpkiBase64(operational.Certificate)
            });
        }

        if (revocation is not null)
        {
            // Without this the Customer rejects the activation file with offline_revocation_key_unknown.
            customerTrustEntries.Add(new
            {
                section = $"Licensing:OfflineRevocation:TrustedKeys:{revocation.KeyId}",
                purpose = "offline-revocation",
                keyId = revocation.KeyId,
                publicKeySubjectPublicKeyInfoBase64 = SpkiBase64(revocation.Certificate)
            });
        }

        var purposes = (operational is null, revocation is null) switch
        {
            (true, true) => "License و Provisioning",
            (false, true) => "License و Provisioning و OperationalCommand",
            (true, false) => "License و Provisioning و OfflineRevocation",
            (false, false) => "License و Provisioning و OperationalCommand و OfflineRevocation",
        };
        var lockUnlockStep = operational is null
            ? " فرمان Lock/Unlock در این پیکربندی در دسترس نیست: OperationalCommandKey ساخته نشده، Provider بدون کلید اختصاصی Unavailable است و کلیدهای License/Provisioning برای امضای فرمان قرض گرفته نمی‌شوند؛ برای فعال‌سازی، create-self-signed را با یک KeyId نسخه‌دار OperationalCommand اجرا و تنظیمات و Trust طرفین را کامل کنید."
            : " Lock/Unlock فقط پس از کامل شدن همهٔ این شرایط Ready است: ثبت OperationalCommandKey در تنظیمات Vendor، ثبت OperationalCommandSigningTrust:Keys در Vendor، ثبت Provisioning:TrustedVendorCommandKeys در Customer، سالم بودن /health/signing و موفقیت یک امضای واقعی فرمان که Customer آن را مستقل Verify کند — صرف وجود کلید در این گزارش یا Healthy شدن Health Check به‌تنهایی کافی نیست.";
        return new
        {
            storeLocation,
            storeName = "My",
            assuranceLevel = WindowsCngSigningOptions.RequiredAssuranceLevel,
            certificates,
            environmentVariables,
            settings = new Dictionary<string, object> { ["Signing:CertificateStore"] = settings },
            trustEntries,
            customerTrustEntries,
            nextSteps = new[]
            {
                $"۱) کلیدهای {purposes} ساخته یا بازیابی شدند (اجرای مجدد همین دستور چیزی را تغییر نمی‌دهد؛ هر کلید فقط با KeyId نسخهٔ خودش معتبر است).",
                "۲) متغیرهای محیطی فهرست environmentVariables را دقیقاً با همان مقادیر تنظیم کنید (یا بخش settings را در منبع پیکربندی امن خود بگذارید). هیچ مقدار محرمانه‌ای در این خروجی نیست؛ کلید خصوصی در KSP می‌ماند.",
                "۳) Trust را در هر دو سمت ثبت کنید: در Vendor، برای هر Purpose مقدار publicKeySubjectPublicKeyInfoBase64 از trustEntries را در بخش متناظر همان Purpose بگذارید (License در Licensing:TrustedSigningKeys، Provisioning در ProvisioningSigningTrust:Keys و فرمان Lock/Unlock در OperationalCommandSigningTrust:Keys؛ این سه Trust Store مستقل‌اند و ProvisioningAcknowledgementTrust ربطی به کلید OperationalCommand ندارد)؛ در نصب Customer، بخش‌های customerTrustEntries را عیناً ثبت کنید (Licensing:TrustedLicenseKeys برای مجوز، Provisioning:TrustedVendorKeys برای بستهٔ Provisioning و Provisioning:TrustedVendorCommandKeys برای فرمان). ثبت فقط در Vendor کافی نیست: بدون Trust ثبت‌شده در Customer، بستهٔ Provisioning با provisioning_trusted_key_unknown و فرمان با vendor_command_trusted_key_invalid رد می‌شود. انتقال این مقادیر فقط از کانال احرازشده و با تطبیق KeyId و Purpose انجام شود.",
                "۴) Vendor را Restart کنید؛ /health/signing باید Healthy شود. پس از ثبت تنظیمات و Trust در هر دو سمت، صدور مجوز و ثبت/تحویل Provisioning با امضای SoftwareProtected آماده می‌شوند و Customer امضا و Binding را مستقل اعتبارسنجی می‌کند." + lockUnlockStep + " کلید عمومی هر Purpose را بعداً با dotnet Vendor.Host.dll --signing-certificate export-public دوباره می‌گیرید."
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
