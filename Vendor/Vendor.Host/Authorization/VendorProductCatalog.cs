namespace Faranou.Vendor.Host.Authorization;

/// <summary>One sellable product of the Vendor catalog.</summary>
public sealed record VendorProductDefinition(string Code, string Name, bool IsDefault);

/// <summary>
/// Server-owned product catalog for license metadata. A license <c>ProductCode</c> must be one of
/// these codes: free-form codes are rejected at the API so a license can never point at a product
/// that does not exist in the system. The catalog is code-owned (the established "static catalog"
/// pattern of OD-15); an empty deployment-specific catalog is served as-is and the form shows the
/// "no valid product" message instead of inventing data.
/// </summary>
public static class VendorProductCatalog
{
    /// <summary>
    /// The Farano product lines already referenced by real license records and HTTP integration
    /// tests (<c>FARANOU-BASE</c>, <c>FARANOU-PRO</c>). Amendment/order line codes such as
    /// <c>addon.company*</c> or <c>renewal.support*</c> are commercial line items, not products.
    /// </summary>
    public static IReadOnlyList<VendorProductDefinition> Products { get; } =
    [
        new("FARANOU-BASE", "فرانو — نسخه پایه", IsDefault: true),
        new("FARANOU-PRO", "فرانو — نسخه حرفه‌ای", IsDefault: false),
    ];

    public static bool IsKnown(string? code) =>
        !string.IsNullOrWhiteSpace(code) &&
        Products.Any(product => string.Equals(product.Code, code, StringComparison.Ordinal));

    public static VendorProductDefinition? Find(string? code) =>
        Products.FirstOrDefault(product => string.Equals(product.Code, code, StringComparison.Ordinal));

    /// <summary>Default product of the catalog; null when the catalog is empty.</summary>
    public static VendorProductDefinition? Default() =>
        Products.FirstOrDefault(product => product.IsDefault) ?? Products.FirstOrDefault();
}
