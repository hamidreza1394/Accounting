using Faranou.Licensing.Contracts;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>One sellable product of the Vendor catalog with its plan policy (D-127 phase 2).</summary>
/// <param name="Code">Stable catalog code; the only productCode value a license may carry (new input).</param>
/// <param name="Title">Persian presentation title (UI only; never a permission or ownership basis).</param>
/// <param name="IncludedSubsystems">Installation-wide subsystems the product plan covers (payload v1).</param>
/// <param name="DefaultMaxCompanies">Plan default for a new license's company capacity.</param>
/// <param name="MaxCompaniesCeiling">Hard backend ceiling an operator change may not exceed.</param>
/// <param name="DefaultMaxUsers">Plan default for a new license's user limit.</param>
/// <param name="MaxUsersCeiling">Hard backend ceiling for the user limit.</param>
/// <param name="IsDefault">Auto-filled for a new license when the operator has not chosen one yet.</param>
/// <param name="CompanyModuleCode">Company-scoped module (payload v2) the product delivers, if any.</param>
public sealed record VendorProductCatalogEntry(
    string Code,
    string Title,
    IReadOnlyList<string> IncludedSubsystems,
    int DefaultMaxCompanies,
    int MaxCompaniesCeiling,
    int DefaultMaxUsers,
    int MaxUsersCeiling,
    bool IsDefault,
    string? CompanyModuleCode = null);

/// <summary>
/// Server-side product catalog and plan policy for license metadata (no table, no client input trust).
/// A license's <c>productCode</c> must reference an entry here (create) or keep its stored legacy value
/// (edit of an existing draft). The plan policy seeds the initial company capacity and user limit, and
/// its ceilings are validated by the backend on every later change — the UI is presentation only.
/// </summary>
public static class VendorProductCatalog
{
    /// <summary>All installation-wide subsystems the vendor currently sells in a payload v1 package.</summary>
    public static readonly string[] InstallSubsystemPlan =
        [
            LicenseSubsystemCodes.Accounting,
            LicenseSubsystemCodes.Inventory,
            LicenseSubsystemCodes.Sales,
            LicenseSubsystemCodes.Treasury,
            LicenseSubsystemCodes.Payroll,
        ];

    public static readonly VendorProductCatalogEntry Suite = new(
        Code: "FARANOU",
        Title: "سامانه جامع فرانو",
        IncludedSubsystems: InstallSubsystemPlan,
        DefaultMaxCompanies: 5,
        MaxCompaniesCeiling: 100,
        DefaultMaxUsers: 25,
        MaxUsersCeiling: 500,
        IsDefault: true);

    public static readonly VendorProductCatalogEntry Base = new(
        Code: "FARANOU-BASE",
        Title: "هسته حسابداری فرانو",
        IncludedSubsystems: [LicenseSubsystemCodes.Accounting, LicenseSubsystemCodes.Treasury],
        DefaultMaxCompanies: 1,
        MaxCompaniesCeiling: 10,
        DefaultMaxUsers: 10,
        MaxUsersCeiling: 100,
        IsDefault: false);

    public static readonly VendorProductCatalogEntry Trade = new(
        Code: "FARANOU-TRD",
        Title: "بازرگانی خارجی فرانو (شرکت‌محور)",
        IncludedSubsystems: [],
        DefaultMaxCompanies: 1,
        MaxCompaniesCeiling: 10,
        DefaultMaxUsers: 10,
        MaxUsersCeiling: 100,
        IsDefault: false,
        CompanyModuleCode: LicenseSubsystemCodes.TradeImport);

    private static readonly Dictionary<string, VendorProductCatalogEntry> Entries =
        new(StringComparer.Ordinal)
        {
            [Suite.Code] = Suite,
            [Base.Code] = Base,
            [Trade.Code] = Trade,
        };

    /// <summary>Catalog entries in stable order (suite first, then alphabetical).</summary>
    public static IReadOnlyList<VendorProductCatalogEntry> All { get; } =
    [
        Suite,
        Base,
        Trade,
    ];

    public static VendorProductCatalogEntry? Find(string? code) =>
        string.IsNullOrWhiteSpace(code) ? null : Entries.TryGetValue(code.Trim(), out var entry) ? entry : null;

    public static bool IsValidProductCode(string? code) => Find(code) is not null;

    /// <summary>The product auto-filled into a new license form; the catalog must always define exactly one.</summary>
    public static VendorProductCatalogEntry Default =>
        All.Count(item => item.IsDefault) == 1 ? All.Single(item => item.IsDefault) : All[0];
}
