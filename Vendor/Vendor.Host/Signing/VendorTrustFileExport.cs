using System.Security.Cryptography;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Faranou.Vendor.Host.Signing;

/// <summary>
/// Writes the <c>vendor-trust.json</c> the customer software reads, from the Vendor's own public trust sets.
/// Revoked keys are left out. Anything that is not a P-256 public key stops the export.
/// </summary>
public static class VendorTrustFileExport
{
    public const string PathKey = "VendorTrust:ExportPath";
    private const string Spki = "PublicKeySubjectPublicKeyInfoBase64";

    public static string? Build(IConfiguration configuration)
    {
        var license = Keys(configuration.GetSection("Licensing:TrustedSigningKeys"), entry => entry.Key);
        var provisioning = Keys(configuration.GetSection("ProvisioningSigningTrust:Keys"), entry => entry["KeyId"]);
        var revocation = Keys(configuration.GetSection("OfflineRevocationSigningTrust:Keys"), entry => entry["KeyId"]);
        if (license is null || provisioning is null || revocation is null)
            return null;

        return JsonSerializer.Serialize(new
        {
            formatVersion = 1,
            licenseKeys = license,
            provisioningKeys = provisioning,
            revocationKeys = revocation
        });
    }

    public static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, content);
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Never stops the panel: a failed export is logged and the previous file stays.</summary>
    public static void Export(IConfiguration configuration, ILogger logger)
    {
        var path = configuration[PathKey] is { Length: > 0 } configured ? configured : VendorTrustLocation.DevelopmentPath;
        var content = Build(configuration);
        if (content is null)
        {
            logger.LogWarning("vendor-trust.json was not written: a public key set is missing or invalid.");
            return;
        }

        try
        {
            Write(path, content);
            logger.LogInformation("The vendor public keys were written to {Path}.", path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "vendor-trust.json could not be written to {Path}.", path);
        }
    }

    /// <summary>Null when the set is empty or holds anything that must not be shipped.</summary>
    private static SortedDictionary<string, string>? Keys(IConfigurationSection section, Func<IConfigurationSection, string?> keyId)
    {
        var keys = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in section.GetChildren())
        {
            var revoked = entry["Revoked"];
            if (!string.IsNullOrWhiteSpace(revoked) && (!bool.TryParse(revoked, out var isRevoked) || isRevoked))
                continue;

            var id = keyId(entry);
            var value = entry[Spki];
            if (string.IsNullOrWhiteSpace(id) || !IsPublicP256(value) || !keys.TryAdd(id, value!))
                return null;
        }

        return keys.Count == 0 ? null : keys;
    }

    private static bool IsPublicP256(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
            return false;
        try
        {
            var bytes = Convert.FromBase64String(base64);
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(bytes, out var read);
            return read == bytes.Length && key.KeySize == 256;
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            return false;
        }
    }
}
