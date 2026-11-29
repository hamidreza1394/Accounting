using Faranou.Modules.Trade.Domain.Profiles;
using Xunit;

namespace Template.Tests;

/// <summary>
/// One immutable version of a company's foreign-trade profile (S3-1; D-086 item 1, D-123 item 11). Pure and schema-free.
/// Only the Accepted settings exist; their defaults, a cap of zero, the other cardinalities and the versioning mechanism are not decided.
/// </summary>
public sealed class TradeBusinessProfileTests
{
    private static readonly Guid Tenant = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Company = new("22222222-2222-4222-8222-222222222222");

    private static TradeBusinessProfile Valid(int version = 1, int items = 5, int perProforma = 1, int proformas = 1, bool sellerChange = false, int registrations = 1)
    {
        Assert.True(TradeBusinessProfile.TryCreate(Tenant, Company, version, items, perProforma, proformas, sellerChange, registrations, out var profile, out var issue));
        Assert.Equal(TradeBusinessProfileIssue.None, issue);
        return profile!;
    }

    [Fact]
    public void ACreatedProfileKeepsEverySettingAndItsOwner()
    {
        var profile = Valid(version: 3, items: 8, perProforma: 2, proformas: 3, sellerChange: true, registrations: 2);

        Assert.Equal(Tenant, profile.TenantId);
        Assert.Equal(Company, profile.CompanyId);
        Assert.Equal(3, profile.ProfileVersion);
        Assert.Equal(8, profile.MaxItemsPerCase);
        Assert.Equal(2, profile.MaxItemsPerProforma);
        Assert.Equal(3, profile.MaxCurrentProformasPerCase);
        Assert.True(profile.AllowProformaSellerChange);
        Assert.Equal(2, profile.MaxCurrentOrderRegistrationsPerCase);
    }

    [Fact]
    public void TheCurrentActivityShapeIsJustDataNotACodeDefault()
    {
        // One current Proforma, one current order registration, single-item Proforma: valid values supplied by the caller.
        var profile = Valid(items: 1, perProforma: 1, proformas: 1, registrations: 1);
        Assert.Equal(1, profile.MaxCurrentProformasPerCase);
        Assert.Equal(1, profile.MaxCurrentOrderRegistrationsPerCase);
    }

    [Fact]
    public void ItemCapsAreIndependentOfEachOther()
    {
        var profile = Valid(items: 2, perProforma: 10);
        Assert.Equal(2, profile.MaxItemsPerCase);
        Assert.Equal(10, profile.MaxItemsPerProforma);
    }

    [Fact]
    public void AnEmptyTenantOrCompanyIsRefused()
    {
        Assert.False(TradeBusinessProfile.TryCreate(Guid.Empty, Company, 1, 5, 1, 1, false, 1, out var a, out var issueA));
        Assert.Null(a);
        Assert.Equal(TradeBusinessProfileIssue.TenantMissing, issueA);
        Assert.False(TradeBusinessProfile.TryCreate(Tenant, Guid.Empty, 1, 5, 1, 1, false, 1, out _, out var issueB));
        Assert.Equal(TradeBusinessProfileIssue.CompanyMissing, issueB);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void AVersionBelowOneIsRefused(int version)
    {
        Assert.False(TradeBusinessProfile.TryCreate(Tenant, Company, version, 5, 1, 1, false, 1, out _, out var issue));
        Assert.Equal(TradeBusinessProfileIssue.ProfileVersionInvalid, issue);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ItemCapsBelowOneAreRefused(int cap)
    {
        Assert.False(TradeBusinessProfile.TryCreate(Tenant, Company, 1, cap, 1, 1, false, 1, out _, out var perCase));
        Assert.Equal(TradeBusinessProfileIssue.MaxItemsPerCaseInvalid, perCase);
        Assert.False(TradeBusinessProfile.TryCreate(Tenant, Company, 1, 5, cap, 1, false, 1, out _, out var perProforma));
        Assert.Equal(TradeBusinessProfileIssue.MaxItemsPerProformaInvalid, perProforma);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ACurrentCapBelowOneIsRefusedUntilTheOwnerDecidesAboutZero(int cap)
    {
        Assert.False(TradeBusinessProfile.TryCreate(Tenant, Company, 1, 5, 1, cap, false, 1, out var a, out var proformas));
        Assert.Null(a);
        Assert.Equal(TradeBusinessProfileIssue.MaxCurrentProformasPerCaseInvalid, proformas);
        Assert.False(TradeBusinessProfile.TryCreate(Tenant, Company, 1, 5, 1, 1, false, cap, out var b, out var registrations));
        Assert.Null(b);
        Assert.Equal(TradeBusinessProfileIssue.MaxCurrentOrderRegistrationsPerCaseInvalid, registrations);
    }

    [Fact]
    public void ANextVersionCannotIntroduceAZeroCapEither()
    {
        var first = Valid();
        Assert.False(first.TryCreateNextVersion(5, 1, 0, false, 1, out _, out var issue));
        Assert.Equal(TradeBusinessProfileIssue.MaxCurrentProformasPerCaseInvalid, issue);
    }

    [Fact]
    public void TheDomainAssemblyDoesNotReferenceApplicationOrPersistence()
    {
        var referenced = typeof(TradeBusinessProfile).Assembly.GetReferencedAssemblies().Select(name => name.Name!);
        Assert.DoesNotContain(referenced, name => name.Contains("Trade.Application", StringComparison.Ordinal)
            || name.Contains("Trade.Infrastructure", StringComparison.Ordinal)
            || name.Contains("EntityFramework", StringComparison.Ordinal));
    }

    [Fact]
    public void TheNextVersionIsThePreviousPlusOneForTheSameOwnerAndTheOldOneIsUnchanged()
    {
        var first = Valid();

        Assert.True(first.TryCreateNextVersion(9, 3, 2, true, 2, out var second, out var issue));

        Assert.Equal(TradeBusinessProfileIssue.None, issue);
        Assert.Equal(2, second!.ProfileVersion);
        Assert.Equal(Tenant, second.TenantId);
        Assert.Equal(Company, second.CompanyId);
        Assert.Equal(9, second.MaxItemsPerCase);
        Assert.Equal(1, first.ProfileVersion);
        Assert.Equal(5, first.MaxItemsPerCase);
        Assert.False(first.AllowProformaSellerChange);
    }

    [Fact]
    public void ANextVersionWithInvalidSettingsIsRefusedAndKeepsTheOldVersion()
    {
        var first = Valid();

        Assert.False(first.TryCreateNextVersion(0, 1, 1, false, 1, out var next, out var issue));

        Assert.Null(next);
        Assert.Equal(TradeBusinessProfileIssue.MaxItemsPerCaseInvalid, issue);
        Assert.Equal(1, first.ProfileVersion);
    }

    [Fact]
    public void TheVersionNumberCannotWrapAround()
    {
        var last = Valid(version: int.MaxValue);

        Assert.False(last.TryCreateNextVersion(5, 1, 1, false, 1, out var next, out var issue));

        Assert.Null(next);
        Assert.Equal(TradeBusinessProfileIssue.ProfileVersionInvalid, issue);
    }

    [Fact]
    public void ThePublicSurfaceOffersNoWayToChangeASettingInPlace()
    {
        var type = typeof(TradeBusinessProfile);
        Assert.All(type.GetProperties(), property => Assert.True(property.SetMethod is null || !property.SetMethod.IsPublic, property.Name));
        Assert.Empty(type.GetConstructors());
    }
}
