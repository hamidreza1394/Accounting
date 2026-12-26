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

    // The limits of the customer's VendorTrustFile: it refuses to start on a file that breaks one of them.
    private const int MaximumLength = 64 * 1024;
    private static readonly byte[] P256Prefix =
        Convert.FromHexString("3059301306072A8648CE3D020106082A8648CE3D03010703420004");

    public static string? Build(IConfiguration configuration)
    {
        var license = Keys(configuration.GetSection("Licensing:TrustedSigningKeys"), entry => entry.Key);
        var provisioning = Keys(configuration.GetSection("ProvisioningSigningTrust:Keys"), entry => entry["KeyId"]);
        var revocation = Keys(configuration.GetSection("OfflineRevocationSigningTrust:Keys"), entry => entry["KeyId"]);
        if (license is null || provisioning is null || revocation is null)
            return null;

        var content = JsonSerializer.Serialize(new
        {
            formatVersion = 1,
            licenseKeys = license,
            provisioningKeys = provisioning,
            revocationKeys = revocation
        });
        return content.Contains("PRIVATE", StringComparison.OrdinalIgnoreCase) ||
               System.Text.Encoding.UTF8.GetByteCount(content) > MaximumLength
            ? null
            : content;
    }

    public static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporary, content);
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>
    /// Never stops the panel. When the current trust cannot be exported the earlier file is removed, so a
    /// revoked key is not handed on from it.
    /// </summary>
    public static void Export(IConfiguration configuration, ILogger logger)
    {
        var configured = configuration[PathKey];
        var path = string.IsNullOrWhiteSpace(configured) ? VendorTrustLocation.DevelopmentPath : configured;
        try
        {
            var content = Build(configuration);
            if (content is null)
            {
                File.Delete(path);
                logger.LogWarning("vendor-trust.json was not written and any earlier copy was removed: a public key set is missing or invalid.");
                return;
            }

            Write(path, content);
            logger.LogInformation("The vendor public keys were written to {Path}.", path);
        }
        catch (DirectoryNotFoundException)
        {
            // Nothing was exported there before, so there is nothing to remove.
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              or ArgumentException or NotSupportedException)
        {
            logger.LogWarning(exception, "vendor-trust.json could not be updated at {Path}.", path);
        }
    }

    /// <summary>Null when the set is empty or holds anything that must not be shipped.</summary>
    private static SortedDictionary<string, string>? Keys(IConfigurationSection section, Func<IConfigurationSection, string?> keyId)
    {
        var keys = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in section.GetChildren())
        {
            var revoked = entry["Revoked"];
            if (!string.IsNullOrWhiteSpace(revoked) && (!bool.TryParse(revoked, out var isRevoked) || isRevoked))
                continue;

            var id = keyId(entry);
            var value = entry[Spki];
            if (id is not { Length: > 0 and <= 128 } || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
                !IsPublicP256(value) || !keys.TryAdd(id, value!))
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
            if (bytes.Length != 91 || !bytes.AsSpan().StartsWith(P256Prefix))
                return false;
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
