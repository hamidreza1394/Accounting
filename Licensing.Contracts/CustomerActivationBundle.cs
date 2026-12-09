using System.Text.Json;
using System.Text.Json.Serialization;

namespace Faranou.Licensing.Contracts;

/// <summary>
/// Versioned first-activation file (D-142). It carries no signature of its own: every component is
/// independently signed by the Vendor and verified with the Customer's own trust store, then bound to the
/// others (<c>LicenseId</c>, <c>InstallationId</c>) and to the installation configuration.
/// <c>LicenseEnvelopeJson</c> is the exact envelope text (the import path compares it byte for byte).
/// </summary>
public sealed record CustomerActivationBundle(
    int FormatVersion,
    string? LicenseEnvelopeJson,
    OfflineRevocationListEnvelope? RevocationSnapshot,
    IReadOnlyList<CustomerProvisioningPackage>? ProvisioningPackages)
{
    public const int CurrentFormatVersion = 1;

    /// <summary>Hard ceiling of the whole file (the HTTP body is capped at the same order of magnitude).</summary>
    public const int MaximumBundleChars = 1_048_576;

    public const int MaximumProvisioningPackages = 128;

    private static readonly JsonSerializerOptions ParseOptions = new(JsonSerializerDefaults.Web)
    {
        // An unknown member is a malformed (or smuggled) bundle: fail closed instead of ignoring it.
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 16,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow
    };

    /// <summary>Strict parse; any shape problem yields <c>false</c> without exposing parser text.</summary>
    public static bool TryParse(string? json, out CustomerActivationBundle? bundle)
    {
        bundle = null;
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaximumBundleChars)
            return false;

        try
        {
            bundle = JsonSerializer.Deserialize<CustomerActivationBundle>(json, ParseOptions);
        }
        catch (JsonException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }

        return bundle is not null;
    }
}
