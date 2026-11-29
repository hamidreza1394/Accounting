using Faranou.Modules.Trade.Application.Proformas;
using Faranou.Modules.Trade.Application.ReferenceData;
using Xunit;

namespace Template.Tests;

/// <summary>
/// D-123 item 8: an Incoterm comes from the ICC Incoterms 2020 catalog, and a company may restrict it to a smaller
/// AllowedIncoterms list. The company list is only ever a subset of the catalog.
/// </summary>
public sealed class TradeCompanyIncotermPolicyTests
{
    [Fact]
    public void TheCatalogDefault_AllowsEveryCatalogRuleAndNothingElse()
    {
        var policy = CompanyIncotermPolicy.CatalogDefault;

        Assert.Equal(TradeReferenceData.Incoterms.Select(i => i.Code), policy.AllowedCodes);
        Assert.All(TradeReferenceData.Incoterms, i => Assert.True(policy.IsAllowed(i.Code)));
        Assert.False(policy.IsAllowed("DAT")); // Incoterms 2010 rule, replaced by DPU in 2020.
        Assert.False(policy.IsAllowed(null));
        Assert.False(policy.IsAllowed(""));
    }

    [Fact]
    public void ARestrictedList_AllowsOnlyItsCodes_AndLookupIsCaseInsensitive()
    {
        Assert.True(CompanyIncotermPolicy.TryCreate(["cfr", " FOB "], out var policy, out var issue));

        Assert.Equal(CompanyIncotermPolicyIssue.None, issue);
        Assert.NotNull(policy);
        Assert.True(policy.IsAllowed("FOB"));
        Assert.True(policy.IsAllowed("cfr"));
        Assert.False(policy.IsAllowed("CIF"));
        Assert.False(policy.IsAllowed("EXW"));
    }

    [Fact]
    public void AllowedCodes_AreCanonicalAndInCatalogOrder()
    {
        Assert.True(CompanyIncotermPolicy.TryCreate(["cfr", "fob", "EXW"], out var policy, out _));

        // Catalog order: EXW … FOB, CFR.
        Assert.Equal(["EXW", "FOB", "CFR"], policy!.AllowedCodes);
    }

    [Fact]
    public void ACodeOutsideTheCatalog_IsRefused()
    {
        Assert.False(CompanyIncotermPolicy.TryCreate(["FOB", "DAT"], out var policy, out var issue));
        Assert.Null(policy);
        Assert.Equal(CompanyIncotermPolicyIssue.UnknownCode, issue);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ABlankCode_IsRefused(string? code)
    {
        Assert.False(CompanyIncotermPolicy.TryCreate(["FOB", code], out var policy, out var issue));
        Assert.Null(policy);
        Assert.Equal(CompanyIncotermPolicyIssue.UnknownCode, issue);
    }

    [Fact]
    public void ADuplicateCode_IsRefusedInsteadOfSilentlyMerged()
    {
        Assert.False(CompanyIncotermPolicy.TryCreate(["FOB", "fob"], out var policy, out var issue));
        Assert.Null(policy);
        Assert.Equal(CompanyIncotermPolicyIssue.DuplicateCode, issue);
    }

    [Fact]
    public void AnEmptyOrMissingList_IsRefused_BecauseTheCatalogDefaultExpressesNoRestriction()
    {
        Assert.False(CompanyIncotermPolicy.TryCreate([], out var empty, out var emptyIssue));
        Assert.Null(empty);
        Assert.Equal(CompanyIncotermPolicyIssue.Empty, emptyIssue);

        Assert.False(CompanyIncotermPolicy.TryCreate(null, out var missing, out var missingIssue));
        Assert.Null(missing);
        Assert.Equal(CompanyIncotermPolicyIssue.Empty, missingIssue);
    }

    [Fact]
    public void TheCallersListIsCopied_SoLaterChangesDoNotAlterThePolicy()
    {
        var codes = new List<string?> { "FOB" };
        Assert.True(CompanyIncotermPolicy.TryCreate(codes, out var policy, out _));

        codes.Add("CIF");

        Assert.False(policy!.IsAllowed("CIF"));
        Assert.Equal(["FOB"], policy.AllowedCodes);
    }
}
