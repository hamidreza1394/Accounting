using Domain;
using Faranou.Licensing.Contracts;

namespace Infrastructure.Access;

/// <summary>
/// Pure, deterministic classifier mapping operational permission codes to their governing
/// company-activatable subsystem (<see cref="CompanyModuleSubsystems"/>) per D-074 and
/// <c>docs/SUBSYSTEM_CATALOG.md</c> §2–§3.
/// </summary>
/// <remarks>
/// Core administrative subsystems (<c>users.*</c>, <c>roles.*</c>, <c>hr.*</c>,
/// <c>corporate-groups.*</c>, <c>consolidation.*</c>, <c>reporting.*</c>, <c>account.*</c>,
/// <c>admin.*</c>) have no commercial module gate under D-075; operational module prefixes
/// (<c>finance.*</c>, <c>sales.*</c>, <c>inventory.*</c>, <c>treasury.*</c>, <c>trade.*</c>)
/// are strictly bounded by both the validated license ceiling and the active company's
/// <see cref="CompanyModuleActivation"/> state.
/// </remarks>
public static class CompanyModulePermissionClassifier
{
    private const string FinancePrefix = "finance.";
    private const string SalesPrefix = "sales.";
    private const string InventoryPrefix = "inventory.";
    private const string TreasuryPrefix = "treasury.";
    private const string TradePrefix = "trade.";

    /// <summary>
    /// Resolves the canonical <see cref="CompanyModuleSubsystems"/> code governing
    /// <paramref name="permissionCode"/>, or returns <see langword="false"/> when the
    /// permission belongs to an ungated core subsystem.
    /// </summary>
    public static bool TryGetGoverningSubsystem(string? permissionCode, out string subsystemCode)
    {
        if (string.IsNullOrWhiteSpace(permissionCode))
        {
            subsystemCode = string.Empty;
            return false;
        }

        if (permissionCode.StartsWith(TradePrefix, StringComparison.Ordinal))
        {
            subsystemCode = LicenseSubsystemCodes.TradeImport;
            return true;
        }

        if (permissionCode.StartsWith(FinancePrefix, StringComparison.Ordinal))
        {
            subsystemCode = LicenseSubsystemCodes.Finance;
            return true;
        }

        if (permissionCode.StartsWith(SalesPrefix, StringComparison.Ordinal))
        {
            subsystemCode = LicenseSubsystemCodes.Sales;
            return true;
        }

        if (permissionCode.StartsWith(InventoryPrefix, StringComparison.Ordinal))
        {
            subsystemCode = LicenseSubsystemCodes.Inventory;
            return true;
        }

        if (permissionCode.StartsWith(TreasuryPrefix, StringComparison.Ordinal))
        {
            subsystemCode = LicenseSubsystemCodes.Treasury;
            return true;
        }

        subsystemCode = string.Empty;
        return false;
    }

    /// <summary>
    /// Intersects role-granted operational permission codes with the set of company modules
    /// that are effectively enabled right now (<c>IsLicenseEntitled &amp;&amp; IsActivatedInCompany</c>).
    /// Blank/unknown strings are discarded; core ungated permissions pass through unchanged.
    /// </summary>
    public static IReadOnlyList<string> FilterEffectivePermissions(
        IEnumerable<string> grantedPermissionCodes,
        IReadOnlySet<string> effectivelyEnabledModules)
    {
        ArgumentNullException.ThrowIfNull(grantedPermissionCodes);
        ArgumentNullException.ThrowIfNull(effectivelyEnabledModules);

        var filtered = new List<string>();
        foreach (var raw in grantedPermissionCodes)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            var code = raw.Trim();
            if (TryGetGoverningSubsystem(code, out var governingSubsystem) &&
                !effectivelyEnabledModules.Contains(governingSubsystem))
            {
                continue;
            }

            filtered.Add(code);
        }

        return filtered
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }
}
