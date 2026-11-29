namespace Faranou.Modules.Trade.Domain.Profiles;

/// <summary>Machine-readable reason a profile snapshot was refused. Never carries the rejected value.</summary>
public enum TradeBusinessProfileIssue
{
    None = 0,
    TenantMissing,
    CompanyMissing,
    ProfileVersionInvalid,
    MaxItemsPerCaseInvalid,
    MaxItemsPerProformaInvalid,
    MaxCurrentProformasPerCaseInvalid,
    MaxCurrentOrderRegistrationsPerCaseInvalid,
}

/// <summary>
/// One immutable version of a company's foreign-trade activity profile (S3-1; D-086 item 1, D-123 item 11; schema-free,
/// N-4 option 1). It holds only the settings whose content is Accepted: the maximum items per case and per Proforma, the
/// maximum current Proformas and current order registrations per case, and whether a Proforma's seller may be changed.
/// Each ImportCase records the version it was created under, and a later version never changes earlier cases.
/// <para>
/// There are deliberately no default values: the current activity's values (one current Proforma, one current order
/// registration, single-item Proformas) are profile data entered by the owner of the profile, not constants of this code, and an
/// unknown value must fail closed in the policies that read it (<c>CurrentCountCap</c>). The shipping, bill-of-lading,
/// declaration and warehouse-receipt cardinalities, the exact versioning mechanism and the form of a profile change are not decided
/// and are not modelled (S3-1 NeedsApproval). Every cap must be at least 1: whether a company may configure a cap of 0 (which the
/// cap policies read as "admit nothing") is not decided, so it is refused until the owner decides; allowing it later breaks no stored data.
/// </para>
/// </summary>
public sealed record TradeBusinessProfile
{
    private TradeBusinessProfile(
        Guid tenantId, Guid companyId, int profileVersion, int maxItemsPerCase, int maxItemsPerProforma,
        int maxCurrentProformasPerCase, bool allowProformaSellerChange, int maxCurrentOrderRegistrationsPerCase)
    {
        TenantId = tenantId;
        CompanyId = companyId;
        ProfileVersion = profileVersion;
        MaxItemsPerCase = maxItemsPerCase;
        MaxItemsPerProforma = maxItemsPerProforma;
        MaxCurrentProformasPerCase = maxCurrentProformasPerCase;
        AllowProformaSellerChange = allowProformaSellerChange;
        MaxCurrentOrderRegistrationsPerCase = maxCurrentOrderRegistrationsPerCase;
    }

    /// <summary>The tenant that owns the company (D-087). Comes from the validated server-side context.</summary>
    public Guid TenantId { get; }

    /// <summary>The company the profile belongs to; each company has one active profile.</summary>
    public Guid CompanyId { get; }

    /// <summary>1, 2, 3, … recorded on each ImportCase created under this version.</summary>
    public int ProfileVersion { get; }

    public int MaxItemsPerCase { get; }

    /// <summary>Independent of <see cref="MaxItemsPerCase" /> (D-086 item 3.2); neither is derived from the other.</summary>
    public int MaxItemsPerProforma { get; }

    public int MaxCurrentProformasPerCase { get; }

    /// <summary>Whether a Proforma's seller may be replaced by a new Proforma in the same case (D-123 item 6).</summary>
    public bool AllowProformaSellerChange { get; }

    public int MaxCurrentOrderRegistrationsPerCase { get; }

    public static bool TryCreate(
        Guid tenantId,
        Guid companyId,
        int profileVersion,
        int maxItemsPerCase,
        int maxItemsPerProforma,
        int maxCurrentProformasPerCase,
        bool allowProformaSellerChange,
        int maxCurrentOrderRegistrationsPerCase,
        out TradeBusinessProfile? profile,
        out TradeBusinessProfileIssue issue)
    {
        profile = null;
        issue = tenantId == Guid.Empty ? TradeBusinessProfileIssue.TenantMissing
            : companyId == Guid.Empty ? TradeBusinessProfileIssue.CompanyMissing
            : profileVersion < 1 ? TradeBusinessProfileIssue.ProfileVersionInvalid
            : maxItemsPerCase < 1 ? TradeBusinessProfileIssue.MaxItemsPerCaseInvalid
            : maxItemsPerProforma < 1 ? TradeBusinessProfileIssue.MaxItemsPerProformaInvalid
            : maxCurrentProformasPerCase < 1 ? TradeBusinessProfileIssue.MaxCurrentProformasPerCaseInvalid
            : maxCurrentOrderRegistrationsPerCase < 1 ? TradeBusinessProfileIssue.MaxCurrentOrderRegistrationsPerCaseInvalid
            : TradeBusinessProfileIssue.None;
        if (issue != TradeBusinessProfileIssue.None)
        {
            return false;
        }

        profile = new(
            tenantId, companyId, profileVersion, maxItemsPerCase, maxItemsPerProforma, maxCurrentProformasPerCase,
            allowProformaSellerChange, maxCurrentOrderRegistrationsPerCase);
        return true;
    }

    /// <summary>
    /// The next version of this profile with new settings. The version number is always the previous one plus one and the
    /// owner (tenant and company) never changes; this profile object stays unchanged.
    /// </summary>
    public bool TryCreateNextVersion(
        int maxItemsPerCase,
        int maxItemsPerProforma,
        int maxCurrentProformasPerCase,
        bool allowProformaSellerChange,
        int maxCurrentOrderRegistrationsPerCase,
        out TradeBusinessProfile? next,
        out TradeBusinessProfileIssue issue) =>
        TryCreate(
            TenantId, CompanyId, ProfileVersion == int.MaxValue ? 0 : ProfileVersion + 1, maxItemsPerCase, maxItemsPerProforma,
            maxCurrentProformasPerCase, allowProformaSellerChange, maxCurrentOrderRegistrationsPerCase, out next, out issue);
}
