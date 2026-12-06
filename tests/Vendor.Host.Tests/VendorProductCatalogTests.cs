using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Product catalog + plan policy unit tests (D-127 phase 2): the catalog is the single server-owned
/// source of product codes and plan limits, and the subsystem vocabulary change keeps every legacy
/// code verifiable while never offering it for new purchases.
/// </summary>
public sealed class VendorProductCatalogTests
{
    [Fact]
    public void Catalog_DefinesExactlyOneDefaultProductWithStableUniqueCodes()
    {
        var codes = VendorProductCatalog.All.Select(item => item.Code).ToArray();
        Assert.Equal(codes.Length, codes.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(1, VendorProductCatalog.All.Count(item => item.IsDefault));
        Assert.Same(VendorProductCatalog.Default, VendorProductCatalog.All.Single(item => item.IsDefault));
    }

    [Fact]
    public void Catalog_KeepsEveryPlanValuePositiveAndInsideItsOwnCeiling()
    {
        foreach (var product in VendorProductCatalog.All)
        {
            Assert.InRange(product.DefaultMaxCompanies, 1, product.MaxCompaniesCeiling);
            Assert.InRange(product.DefaultMaxUsers, 1, product.MaxUsersCeiling);
            Assert.True(product.MaxCompaniesCeiling >= 1);
            Assert.True(product.MaxUsersCeiling >= 1);
            Assert.False(string.IsNullOrWhiteSpace(product.Title));
        }
    }

    [Fact]
    public void Catalog_ResolvesOnlyKnownCodesAndRejectsEverythingElse()
    {
        Assert.NotNull(VendorProductCatalog.Find("FARANOU"));
        Assert.NotNull(VendorProductCatalog.Find("FARANOU-BASE"));
        Assert.Null(VendorProductCatalog.Find("FARANOU-PLUS"));
        Assert.Null(VendorProductCatalog.Find(" made-up "));
        Assert.Null(VendorProductCatalog.Find(null));
        Assert.Null(VendorProductCatalog.Find(string.Empty));
        // Matching is exact and ordinal: no case-insensitive or whitespace-tolerant aliases.
        Assert.False(VendorProductCatalog.IsValidProductCode("faranou"));
    }

    [Fact]
    public void SuiteProduct_CoversTheFiveInstallationSubsystemsIncludingAccountingAndPayroll()
    {
        var suite = VendorProductCatalog.Suite;
        Assert.Contains(LicenseSubsystemCodes.Accounting, suite.IncludedSubsystems);
        Assert.Contains(LicenseSubsystemCodes.Payroll, suite.IncludedSubsystems);
        Assert.Contains(LicenseSubsystemCodes.Inventory, suite.IncludedSubsystems);
        Assert.Contains(LicenseSubsystemCodes.Sales, suite.IncludedSubsystems);
        Assert.Contains(LicenseSubsystemCodes.Treasury, suite.IncludedSubsystems);
        // Trade stays a company-scoped module per the current gates; it is never an installation-wide code.
        Assert.DoesNotContain(LicenseSubsystemCodes.TradeImport, suite.IncludedSubsystems);
        Assert.DoesNotContain(LicenseSubsystemCodes.Finance, suite.IncludedSubsystems);
    }

    [Fact]
    public void SubsystemCodes_AcceptTheNewCanonicalCodesAndKeepTheLegacyAliasVerifiable()
    {
        Assert.True(LicenseSubsystemCodes.IsAllowed(LicenseSubsystemCodes.Accounting));
        Assert.True(LicenseSubsystemCodes.IsAllowed(LicenseSubsystemCodes.Payroll));
        Assert.True(LicenseSubsystemCodes.IsAllowed(LicenseSubsystemCodes.Finance));
        Assert.True(LicenseSubsystemCodes.IsAllowed(LicenseSubsystemCodes.Sales));
        Assert.True(LicenseSubsystemCodes.IsAllowed(LicenseSubsystemCodes.Inventory));
        Assert.True(LicenseSubsystemCodes.IsAllowed(LicenseSubsystemCodes.Treasury));
        Assert.False(LicenseSubsystemCodes.IsAllowed(LicenseSubsystemCodes.TradeImport));
        Assert.False(LicenseSubsystemCodes.IsAllowed("unknown"));
        Assert.False(LicenseSubsystemCodes.IsAllowed(null));

        // Company modules additionally accept the gated Trade code.
        Assert.True(LicenseSubsystemCodes.IsAllowedCompanyModule(LicenseSubsystemCodes.TradeImport));
        Assert.True(LicenseSubsystemCodes.IsAllowedCompanyModule(LicenseSubsystemCodes.Payroll));
    }

    [Fact]
    public void Canonicalize_MapsOnlyTheLegacyFinanceAliasToAccounting()
    {
        Assert.Equal(LicenseSubsystemCodes.Accounting, LicenseSubsystemCodes.Canonicalize("finance"));
        Assert.Equal(LicenseSubsystemCodes.Accounting, LicenseSubsystemCodes.Canonicalize(LicenseSubsystemCodes.Accounting));
        Assert.Equal(LicenseSubsystemCodes.Payroll, LicenseSubsystemCodes.Canonicalize("payroll"));
        Assert.Equal("unknown", LicenseSubsystemCodes.Canonicalize("unknown"));
        Assert.Equal(string.Empty, LicenseSubsystemCodes.Canonicalize(null));
    }
}
