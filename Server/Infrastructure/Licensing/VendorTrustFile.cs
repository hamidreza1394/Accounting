using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Licensing;

/// <summary>
/// The public-only trust anchors packaged beside Server.exe (<c>vendor-trust.json</c>) or named by
/// <c>Licensing:VendorTrustFile</c>. Only keys that configuration does not already define are added, so the
/// existing trust keys keep working and win. Trust is never taken from an activation file, a request or the UI.
/// Sources are a union: removing a key from one does not remove it from another. A license key is retired by
/// listing its id in <c>Licensing:RetiredLicenseKeys</c>.
/// </summary>
public static class VendorTrustFile
{
    public const string FileName = "vendor-trust.json";
    public const string PathKey = "Licensing:VendorTrustFile";
    private const int MaximumLength = 64 * 1024;
    private static readonly byte[] P256Prefix =
        System.Convert.FromHexString("3059301306072A8648CE3D020106082A8648CE3D03010703420004");

    private static readonly (string Purpose, string Section)[] Purposes =
    [
        ("licenseKeys", "Licensing:TrustedLicenseKeys"),
        ("provisioningKeys", "Provisioning:TrustedVendorKeys"),
        ("revocationKeys", "Licensing:OfflineRevocation:TrustedKeys")
    ];

    /// <summary>Fails start-up on a configured file that is missing, or on any file that is not strictly valid.</summary>
    /// <returns>The key names the file packages (never key material), for the start-up log.</returns>
    public static IReadOnlyList<string> Add(
        IConfigurationBuilder builder, IConfiguration configuration, string baseDirectory, string? developmentPath = null)
    {
        var path = configuration[PathKey];
        if (string.IsNullOrWhiteSpace(path))
        {
            path = Path.Combine(baseDirectory, FileName);
            if (!File.Exists(path))
            {
                // Development only (the caller decides): the file the Vendor panel on this machine exports.
                if (developmentPath is null || !File.Exists(developmentPath))
                    return [];
                path = developmentPath;
            }
        }
        else if (!File.Exists(path))
        {
            throw new InvalidOperationException("The configured vendor trust file does not exist.");
        }

        if (new FileInfo(path).Length > MaximumLength)
            throw new InvalidOperationException("The vendor trust file is too large.");

        // Appended (not inserted): inserting a source would reload the others and drop values set in code.
        var packaged = Parse(File.ReadAllText(path));
        // Materialized before adding: the new source would otherwise take part in its own filter.
        builder.AddInMemoryCollection(packaged.Where(entry => configuration[entry.Key] is null).ToArray());
        return packaged.Keys.Order(StringComparer.Ordinal).ToArray();
    }

    public static IReadOnlyDictionary<string, string?> Parse(string json)
    {
        if (json.Contains("PRIVATE", StringComparison.OrdinalIgnoreCase))
            throw Invalid("it must contain public keys only");

        var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                root.EnumerateObject().Any(property =>
                    property.Name != "formatVersion" && Purposes.All(item => item.Purpose != property.Name)) ||
                root.EnumerateObject().GroupBy(property => property.Name, StringComparer.Ordinal).Any(group => group.Count() > 1) ||
                !root.TryGetProperty("formatVersion", out var version) ||
                version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != 1)
                throw Invalid("unknown format");

            foreach (var (purpose, section) in Purposes)
            {
                if (!root.TryGetProperty(purpose, out var keys) || keys.ValueKind != JsonValueKind.Object ||
                    !keys.EnumerateObject().Any())
                    throw Invalid("a key purpose is missing");

                foreach (var key in keys.EnumerateObject())
                {
                    if (key.Name.Length is 0 or > 128 ||
                        !key.Name.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_') ||
                        key.Value.ValueKind != JsonValueKind.String ||
                        !IsPublicP256(key.Value.GetString()!) ||
                        !settings.TryAdd(section + ":" + key.Name, key.Value.GetString()))
                        throw Invalid("a key entry is not an ECDSA P-256 public key");
                }
            }
        }
        catch (JsonException)
        {
            throw Invalid("it is not valid JSON");
        }

        return settings;
    }

    /// <summary>SubjectPublicKeyInfo only: a private key structure does not import this way.</summary>
    private static bool IsPublicP256(string base64)
    {
        try
        {
            var bytes = System.Convert.FromBase64String(base64);
            // The publish and install checks require the same form: P-256 with an uncompressed point.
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

    private static InvalidOperationException Invalid(string reason) =>
        new("The vendor trust file was refused: " + reason + ".");
}
