using Faranou.Modules.Trade.Application.Proformas;
using Faranou.Modules.Trade.Domain.Profiles;

namespace Faranou.Modules.Trade.Application.Profiles;

/// <summary>
/// One persisted profile version read back from the store: the immutable <see cref="TradeBusinessProfile" />
/// value and the company Incoterm allow-list that was published with it (D-123 item 8).
/// </summary>
public sealed record TradeBusinessProfileSnapshot(
    TradeBusinessProfile Profile,
    CompanyIncotermPolicy AllowedIncoterms,
    Guid CreatedByUserId,
    DateTime CreatedAtUtc);

/// <summary>Summary row of the version history of one company; carries no settings.</summary>
public sealed record TradeBusinessProfileVersionSummary(
    int ProfileVersion,
    int MaxItemsPerCase,
    int MaxItemsPerProforma,
    int MaxCurrentProformasPerCase,
    int MaxCurrentOrderRegistrationsPerCase,
    bool AllowProformaSellerChange,
    Guid CreatedByUserId,
    DateTime CreatedAtUtc);

public enum TradeBusinessProfileSaveOutcome
{
    Saved = 1,
    DuplicateVersion = 2,
}

/// <summary>
/// Narrow persistence port of the business profile (S3-1; not a generic repository). Every method takes
/// the tenant and the company explicitly; the tenant and company of the stored rows always come from the
/// server-validated context, never from a client input. The table is append-only: the port deliberately
/// exposes no update or delete, so a published version can never be changed again (D-124).
/// </summary>
public interface ITradeBusinessProfileStore
{
    /// <summary>The highest published version of the company, or null when the company has none yet
    /// (or when the stored Incoterm list is not reproducible against the current catalog — fail closed).</summary>
    Task<TradeBusinessProfileSnapshot?> FindActiveAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken);

    /// <summary>One specific version of the company; null when missing, of another company or unreproducible.</summary>
    Task<TradeBusinessProfileSnapshot?> FindVersionAsync(
        Guid tenantId, Guid companyId, int profileVersion, CancellationToken cancellationToken);

    /// <summary>All published versions, lowest version first; the history of a company never changes.</summary>
    Task<IReadOnlyList<TradeBusinessProfileVersionSummary>> ListVersionsAsync(
        Guid tenantId, Guid companyId, CancellationToken cancellationToken);

    Task<bool> VersionExistsAsync(Guid tenantId, Guid companyId, int profileVersion, CancellationToken cancellationToken);

    /// <summary>
    /// Appends one new version (the profile must come from <see cref="TradeBusinessProfile.TryCreate" /> or
    /// <see cref="TradeBusinessProfile.TryCreateNextVersion" />, the policy from
    /// <see cref="CompanyIncotermPolicy.TryCreate" />). A concurrent publish of the same version number loses
    /// the unique index and returns <see cref="TradeBusinessProfileSaveOutcome.DuplicateVersion" />.
    /// </summary>
    Task<TradeBusinessProfileSaveOutcome> AddAsync(
        TradeBusinessProfile profile,
        CompanyIncotermPolicy allowedIncoterms,
        Guid createdByUserId,
        DateTime createdAtUtc,
        CancellationToken cancellationToken);
}
