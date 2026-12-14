namespace Faranou.Vendor.Host.Authorization;

/// <summary>Normalized optional installation details (D-127).</summary>
public sealed record VendorInstallationDetails(
    string? Domain, string? Hostname, string? OperatingSystem, string? ProductVersion, string? Edition, string? Notes);

/// <summary>Normalized optional contract details (D-127).</summary>
public sealed record VendorContractDetails(
    string? Title, string? ContractType, DateTimeOffset? SignedAtUtc, decimal? Amount, string? Notes);

/// <summary>Pure validation for the additive installation/contract fields of D-127.</summary>
public static class VendorBusinessDetailRules
{
    public const string DeploymentDedicated = "Dedicated";
    public const string DeploymentCloud = "Cloud";
    private const decimal MaxAmount = 9_999_999_999_999_999.99m; // decimal(18,2)

    public static bool IsSupportedDeploymentType(string? value) => value is DeploymentDedicated or DeploymentCloud;

    public static bool IsSupportedContractType(string? value) => value is "Sale" or "Subscription" or "Support" or "Other";

    private static bool IsSingleLine(string value) => !value.Any(char.IsControl);

    private static bool IsMultiLine(string value) => !value.Any(ch => char.IsControl(ch) && ch is not ('\r' or '\n' or '\t'));

    /// <summary>Host-like values (domain/hostname) must be a single token without whitespace.</summary>
    private static bool IsHostToken(string value) =>
        value.Length <= 253 && value.All(ch => !char.IsWhiteSpace(ch) && !char.IsControl(ch));

    public static bool TryNormalizeInstallationDetails(
        string? domain, string? hostname, string? operatingSystem, string? productVersion, string? edition, string? notes,
        out VendorInstallationDetails? details)
    {
        details = null;
        var normalizedDomain = VendorCustomerProfileRules.Clean(domain);
        var normalizedHostname = VendorCustomerProfileRules.Clean(hostname);
        var normalizedOs = VendorCustomerProfileRules.Clean(operatingSystem);
        var normalizedVersion = VendorCustomerProfileRules.CleanDigits(productVersion);
        var normalizedEdition = VendorCustomerProfileRules.Clean(edition);
        var normalizedNotes = VendorCustomerProfileRules.Clean(notes);
        if (normalizedDomain is not null && !IsHostToken(normalizedDomain) ||
            normalizedHostname is not null && !IsHostToken(normalizedHostname) ||
            normalizedOs is not null && (normalizedOs.Length > 100 || !IsSingleLine(normalizedOs)) ||
            normalizedVersion is not null && (normalizedVersion.Length > 32 || !IsSingleLine(normalizedVersion)) ||
            normalizedEdition is not null && (normalizedEdition.Length > 64 || !IsSingleLine(normalizedEdition)) ||
            normalizedNotes is not null && (normalizedNotes.Length > 2000 || !IsMultiLine(normalizedNotes)))
            return false;
        details = new VendorInstallationDetails(normalizedDomain, normalizedHostname, normalizedOs,
            normalizedVersion, normalizedEdition, normalizedNotes);
        return true;
    }

    /// <summary>Contract date rule: signed ≤ end (end ≥ start is checked by the existing rule).</summary>
    public static bool TryNormalizeContractDetails(
        string? title, string? contractType, DateTimeOffset? signedAtUtc, decimal? amount, string? notes,
        DateTimeOffset? endsAtUtc, out VendorContractDetails? details)
    {
        details = null;
        var normalizedTitle = VendorCustomerProfileRules.Clean(title);
        var normalizedType = VendorCustomerProfileRules.Clean(contractType);
        var normalizedNotes = VendorCustomerProfileRules.Clean(notes);
        if (normalizedTitle is not null && (normalizedTitle.Length > 200 || !IsSingleLine(normalizedTitle)) ||
            normalizedType is not null && !IsSupportedContractType(normalizedType) ||
            normalizedNotes is not null && (normalizedNotes.Length > 2000 || !IsMultiLine(normalizedNotes)) ||
            amount is { } value && (value < 0 || value > MaxAmount || decimal.Round(value, 2) != value) ||
            signedAtUtc.HasValue && endsAtUtc.HasValue && signedAtUtc.Value > endsAtUtc.Value)
            return false;
        details = new VendorContractDetails(normalizedTitle, normalizedType, signedAtUtc?.ToUniversalTime(),
            amount, normalizedNotes);
        return true;
    }
}
