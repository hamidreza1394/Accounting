using System.Globalization;
using System.Text.Json;

namespace Faranou.Vendor.Host.Signing;

/// <summary>
/// Opt-in (<c>Signing:Automatic:Enabled</c>) wiring of the D-107 Windows CNG signer with no manual key
/// ceremony: at startup the idempotent <see cref="WindowsCngSigningCertificateCreation"/> creates or
/// reuses one non-exportable key per purpose (license, provisioning, operational command and the
/// D-168 offline-revocation purpose), and only thumbprints and public keys are published into
/// configuration. An explicitly configured provider always wins.
/// Development only: Production keeps the explicit D-107 key ceremony. Every public key ever used is
/// remembered in a local pin file, so a lost key is refused instead of silently replaced under the same
/// KeyId, and earlier keys stay trusted after a KeyId change.
/// </summary>
public static class WindowsCngAutomaticSigning
{
    public const string SectionName = "Signing:Automatic";
    private const int ValidDays = 1825;

    public sealed record Result(IReadOnlyDictionary<string, string?>? Configuration, string? Error);

    /// <summary>One remembered public key; the pin file holds no private material.</summary>
    internal sealed record Pin(string Purpose, string KeyId, string PublicKey);

    public static Result Provision(IConfiguration configuration, bool isDevelopment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (!isDevelopment)
            return new Result(null, "امضای خودکار فقط در محیط Development مجاز است؛ در سایر محیط‌ها کلیدها را طبق روال D-107 بسازید.");
        var section = configuration.GetSection(SectionName);
        var pinPath = section["PinFile"] ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Farano", "Vendor", "automatic-signing-keys.json");
        var outcome = WindowsCngSigningCertificateCreation.Run(
            section["LicenseKeyId"] ?? "vendor-license-v1",
            section["ProvisioningKeyId"] ?? "vendor-provisioning-v1",
            "CurrentUser",
            ValidDays,
            TextWriter.Null,
            section["OperationalCommandKeyId"] ?? "vendor-operational-v1",
            section["OfflineRevocationKeyId"] ?? "vendor-revocation-v1");
        if (outcome.ExitCode != 0 || outcome.ResultJson is null)
            return new Result(null, outcome.ErrorMessage);

        try
        {
            var pins = File.Exists(pinPath)
                ? JsonSerializer.Deserialize<List<Pin>>(File.ReadAllText(pinPath)) ?? []
                : [];
            var result = BuildConfiguration(configuration, outcome.ResultJson, pins);
            if (result.Configuration is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(pinPath))!);
                // Written beside the target and moved over it, so a failed write keeps the previous history.
                // The name is unique because two hosts of the same Windows user may start together.
                var pending = $"{pinPath}.{Guid.NewGuid():N}.tmp";
                try
                {
                    File.WriteAllText(pending, JsonSerializer.Serialize(pins));
                    File.Move(pending, pinPath, overwrite: true);
                }
                finally
                {
                    File.Delete(pending);
                }
            }

            return result;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new Result(null, $"فایل سابقهٔ کلیدهای امضا خوانده یا نوشته نشد ({pinPath}): {exception.Message}");
        }
    }

    /// <summary>
    /// Turns the public provisioning report into signer and Vendor trust settings. <paramref name="pins"/>
    /// is the key history; newly seen keys are appended to it.
    /// </summary>
    internal static Result BuildConfiguration(IConfiguration existing, string reportJson, List<Pin> pins)
    {
        using var report = JsonDocument.Parse(reportJson);
        var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Signing:CertificateStore:Enabled"] = "true",
            ["Signing:CertificateStore:AssuranceLevel"] = WindowsCngSigningOptions.RequiredAssuranceLevel,
            ["Signing:CertificateStore:StoreLocation"] = report.RootElement.GetProperty("storeLocation").GetString(),
            ["Signing:CertificateStore:StoreName"] = "My",
        };

        var current = new List<Pin>();
        foreach (var certificate in report.RootElement.GetProperty("certificates").EnumerateArray())
        {
            var pin = new Pin(
                certificate.GetProperty("purpose").GetString()!,
                certificate.GetProperty("keyId").GetString()!,
                certificate.GetProperty("publicKeySubjectPublicKeyInfoBase64").GetString()!);
            var known = pins.FirstOrDefault(p => p.Purpose == pin.Purpose && p.KeyId == pin.KeyId);
            if (known is not null && known.PublicKey != pin.PublicKey)
                return new Result(null, $"کلید خصوصی {pin.KeyId} تغییر کرده یا از دست رفته است؛ یک KeyId نسخهٔ جدید در Signing:Automatic تنظیم کنید.");

            var signerSection = pin.Purpose switch
            {
                "license" => "LicenseKey",
                "provisioning" => "ProvisioningKey",
                "operational-command" => "OperationalCommandKey",
                "offline-revocation" => "OfflineRevocationKey",
                _ => throw new InvalidOperationException("Unknown signing purpose in the provisioning report."),
            };
            settings[$"Signing:CertificateStore:{signerSection}:KeyId"] = pin.KeyId;
            settings[$"Signing:CertificateStore:{signerSection}:Thumbprint"] = certificate.GetProperty("thumbprint").GetString();
            current.Add(pin);
        }

        // Current keys first, then every earlier one so existing signatures stay verifiable.
        var nextIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var pin in current.Concat(pins.Where(p => !current.Contains(p))).ToArray())
        {
            // A revoked earlier key stays untrusted, but must not stop the key that replaced it.
            if (!current.Contains(pin) && FindTrust(existing, pin) is { } listed && IsRevoked(listed))
            {
                // The trust stores refuse an entry without key material, even a revoked one.
                if (string.IsNullOrWhiteSpace(listed["PublicKeySubjectPublicKeyInfoBase64"]))
                    settings[$"{listed.Path}:PublicKeySubjectPublicKeyInfoBase64"] = pin.PublicKey;
                continue;
            }

            var error = AddTrust(existing, settings, nextIndex, pin);
            if (error is not null)
                return new Result(null, error);
        }

        pins.AddRange(current.Where(pin => !pins.Contains(pin)));
        return new Result(settings, null);
    }

    /// <summary>The indexed trust list of a purpose; null for license keys, whose trust is keyed by KeyId.</summary>
    private static string? TrustSectionOf(Pin pin) => pin.Purpose switch
    {
        "provisioning" => "ProvisioningSigningTrust:Keys",
        "operational-command" => "OperationalCommandSigningTrust:Keys",
        "offline-revocation" => "OfflineRevocationSigningTrust:Keys",
        _ => null,
    };

    private static IConfigurationSection? FindTrust(IConfiguration existing, Pin pin) =>
        TrustSectionOf(pin) is { } section
            ? existing.GetSection(section).GetChildren()
                .FirstOrDefault(entry => string.Equals(entry["KeyId"], pin.KeyId, StringComparison.Ordinal))
            : existing.GetSection($"Licensing:TrustedSigningKeys:{pin.KeyId}");

    /// <summary>Any value other than an explicit "false" counts as revoked.</summary>
    private static bool IsRevoked(IConfigurationSection? trust) =>
        trust?["Revoked"] is { } revoked && !(bool.TryParse(revoked, out var value) && !value);

    private static string? AddTrust(
        IConfiguration existing, Dictionary<string, string?> settings, Dictionary<string, int> nextIndex, Pin pin)
    {
        var trustSection = TrustSectionOf(pin);
        var listed = FindTrust(existing, pin);
        if (IsRevoked(listed))
            return $"کلید {pin.KeyId} در Trust باطل‌شده است؛ امضا فعال نشد. یک KeyId نسخهٔ جدید تنظیم کنید.";

        var trusted = listed?["PublicKeySubjectPublicKeyInfoBase64"];
        if (trusted is not null)
        {
            return string.Equals(trusted, pin.PublicKey, StringComparison.Ordinal)
                ? null
                : $"برای شناسهٔ کلید {pin.KeyId} کلید عمومی متفاوتی در Trust ثبت شده است؛ امضا برای جلوگیری از ناسازگاری فعال نشد.";
        }

        if (trustSection is null)
        {
            settings[$"Licensing:TrustedSigningKeys:{pin.KeyId}:PublicKeySubjectPublicKeyInfoBase64"] = pin.PublicKey;
            return null;
        }

        if (!nextIndex.TryGetValue(trustSection, out var next))
        {
            next = existing.GetSection(trustSection).GetChildren()
                .Select(entry => int.TryParse(entry.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : -1)
                .DefaultIfEmpty(-1).Max() + 1;
        }

        settings[$"{trustSection}:{next}:KeyId"] = pin.KeyId;
        settings[$"{trustSection}:{next}:PublicKeySubjectPublicKeyInfoBase64"] = pin.PublicKey;
        nextIndex[trustSection] = next + 1;
        return null;
    }
}
