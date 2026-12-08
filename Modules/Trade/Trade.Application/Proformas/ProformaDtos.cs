using System.Text.Json.Serialization;
using Faranou.Modules.Trade.Domain.Proformas;

namespace Faranou.Modules.Trade.Application.Proformas;

/// <summary>Which Proformas a list query returns: all, only the current ones, only the expired ones.</summary>
public enum ProformaValidityFilter
{
    All = 0,
    Current = 1,
    Expired = 2,
}

/// <summary>Validated list filter; every store query is additionally bound to one tenant and one company.
/// <see cref="Today"/> is the Tehran business date the service resolved; the store never reads a clock.</summary>
public sealed record ProformaListFilter(string? Search, Guid? ImportCaseId, ProformaValidityFilter Validity, DateOnly Today, int Skip, int Take);

/// <summary>Light list row of one Proforma: the header facts and the current Revision's validity, nothing else.</summary>
public sealed record ProformaSummary(
    Guid Id,
    string ProformaNumberDisplay,
    Guid ImportCaseId,
    Guid SellerPartyId,
    /// <summary>The exact name of <see cref="ProformaStatus" /> (Draft / Finalized), as the API's enum convention.</summary>
    string Status,
    int CurrentRevisionNumber,
    DateOnly ValidUntil,
    bool IsExpired,
    Guid CreatedByUserId,
    DateTime CreatedAtUtc,
    Guid? UpdatedByUserId,
    DateTime? UpdatedAtUtc);

public sealed record ProformaPage(IReadOnlyList<ProformaSummary> Items, int TotalCount);

/// <summary>A Proforma prepared for mutation: the rehydrated aggregate and the row version it was read with.</summary>
public sealed record ProformaUpdateState(Proforma Proforma, byte[] RowVersion);

public enum ProformaSaveOutcome
{
    Saved = 1,
    NotFound = 2,
    DuplicateNumber = 3,
    ConcurrencyConflict = 4,
}

/// <summary>
/// Narrow persistence port of the Proforma use cases (S3-3; not a generic repository). Every method takes the
/// tenant and the company explicitly; both identifiers are always the server-validated pair of the current
/// context, never a client input. Rows of another tenant or company are never returned and never written.
/// </summary>
/// <remarks>
/// Revision lines and payment stages are insert-only for a finalized Revision; the store replaces the children of
/// the current Draft Revision when the Draft is edited, and fails closed if a save would touch the children of a
/// finalized Revision (A-3).
/// </remarks>
public interface IProformaStore
{
    /// <summary>Page of the company's Proformas, ordered by normalized number; search matches the normalized number.</summary>
    Task<ProformaPage> ListAsync(Guid tenantId, Guid companyId, ProformaListFilter filter, CancellationToken cancellationToken);

    /// <summary>Read-only lookup with every Revision, its lines and its payment stages; null when missing or of
    /// another tenant/company (or when the stored data is not reproducible — fail closed).</summary>
    Task<Proforma?> FindAsync(Guid tenantId, Guid companyId, Guid proformaId, CancellationToken cancellationToken);

    /// <summary>Tracked lookup for a following <see cref="SaveChangesAsync"/>; returns the rehydrated aggregate and
    /// the row version it was read with. Null when missing or of another tenant/company.</summary>
    Task<ProformaUpdateState?> FindForUpdateAsync(Guid tenantId, Guid companyId, Guid proformaId, CancellationToken cancellationToken);

    /// <summary>
    /// Read-only lookup that also returns the root RowVersion (base64 by the caller), so the detail DTO can carry the
    /// concurrency token of the read. Null when missing or of another tenant/company.
    /// </summary>
    Task<ProformaUpdateState?> FindWithRowVersionAsync(Guid tenantId, Guid companyId, Guid proformaId, CancellationToken cancellationToken);

    /// <summary>Uniqueness pre-check inside the company, comparing the <see cref="Domain.Common.TradeDocumentNumber.Normalized" /> form.</summary>
    Task<bool> NumberExistsAsync(Guid tenantId, Guid companyId, string normalizedNumber, Guid? excludingProformaId, CancellationToken cancellationToken);

    /// <summary>The number of current (not expired) Proformas of one case at the given Tehran business date,
    /// excluding one Proforma (the one a change is about to make current again).</summary>
    Task<int> CountCurrentByCaseAsync(
        Guid tenantId, Guid companyId, Guid importCaseId, DateOnly today, Guid? excludingProformaId, CancellationToken cancellationToken);

    /// <summary>
    /// Runs <paramref name="work" /> as the only writer of one case's current-Proforma cap: the count and the save
    /// inside it commit together, and a second caller for the same case waits (D-123).
    /// </summary>
    /// <exception cref="ProformaCaseLockTimeoutException">The case lock was not granted in time; nothing ran.</exception>
    Task<T> ExecuteInCaseScopeAsync<T>(
        Guid tenantId, Guid companyId, Guid importCaseId, Func<Task<T>> work, CancellationToken cancellationToken);

    /// <summary>
    /// Persists a new Proforma with its Revisions, lines and payment stages. The tenant and company of
    /// <paramref name="proforma" /> must be the server-validated pair of the current context. A concurrent Proforma
    /// with the same normalized number loses the unique index and returns
    /// <see cref="ProformaSaveOutcome.DuplicateNumber" />.
    /// </summary>
    Task<ProformaSaveOutcome> AddAsync(Proforma proforma, CancellationToken cancellationToken);

    /// <summary>
    /// Persists a change of a Proforma read with <see cref="FindForUpdateAsync"/> in the same context, against the
    /// given row version. The scope (tenant and company) must match the aggregate's own pair; anything else fails
    /// closed. Only the current Draft Revision may change; a finalized Revision is never updated or deleted (A-3).
    /// </summary>
    Task<ProformaSaveOutcome> SaveChangesAsync(
        Guid tenantId,
        Guid companyId,
        Proforma proforma,
        Guid actorUserId,
        DateTime occurredAtUtc,
        byte[] originalRowVersion,
        CancellationToken cancellationToken);
}

/// <summary>Another writer held the lock of the case for longer than the store waits.</summary>
public sealed class ProformaCaseLockTimeoutException : Exception
{
    public ProformaCaseLockTimeoutException()
        : this("The Proforma case lock was not granted in time.")
    {
    }

    public ProformaCaseLockTimeoutException(string message)
        : base(message)
    {
    }

    public ProformaCaseLockTimeoutException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

// ---------------------------------------------------------------------------
// Service-facing DTOs
// ---------------------------------------------------------------------------

/// <summary>One goods line as served to the client: the stored snapshot, not the live master data.</summary>
public sealed record ProformaLineView(
    int LineNumber,
    Guid ProductId,
    string? HsCode,
    string ProductName,
    string TradeUnitCode,
    [property: JsonConverter(typeof(ExactDecimalJsonConverter))] decimal TradeQuantity,
    string BaseUnitCode,
    [property: JsonConverter(typeof(ExactDecimalJsonConverter))] decimal BaseQuantity,
    [property: JsonConverter(typeof(ExactDecimalJsonConverter))] decimal UnitPrice);

/// <summary>One payment stage as served to the client.</summary>
public sealed record ProformaPaymentStageView(
    int StageNumber, string MethodCode,
    [property: JsonConverter(typeof(ExactDecimalJsonConverter))] decimal? Percent,
    [property: JsonConverter(typeof(ExactDecimalJsonConverter))] decimal Amount);

/// <summary>One Revision as served to the client: its identity, terms, validity and finalization audit (P-5, A-1).</summary>
public sealed record ProformaRevisionView(
    Guid Id,
    int RevisionNumber,
    DateOnly ValidUntil,
    string CurrencyCode,
    string? IncotermCode,
    string? Reason,
    bool IsFinalized,
    Guid CreatedByUserId,
    DateTime CreatedAtUtc,
    Guid? FinalizedByUserId,
    DateTime? FinalizedAtUtc,
    [property: JsonConverter(typeof(ExactDecimalJsonConverter))] decimal FinalAmount,
    IReadOnlyList<ProformaLineView> Lines,
    IReadOnlyList<ProformaPaymentStageView> Stages);

/// <summary>One validity-date change of a Draft Revision, as served to the client (A-2).</summary>
public sealed record ProformaValidityChangeView(
    Guid RevisionId,
    DateOnly PreviousValidUntil,
    DateOnly NewValidUntil,
    string Reason,
    Guid ChangedByUserId,
    DateTime ChangedAtUtc);

/// <summary>Summary of one Revision in a history list; carries no lines or stages.</summary>
public sealed record ProformaRevisionSummary(
    Guid Id,
    int RevisionNumber,
    DateOnly ValidUntil,
    bool IsFinalized,
    string? Reason,
    Guid CreatedByUserId,
    DateTime CreatedAtUtc,
    Guid? FinalizedByUserId,
    DateTime? FinalizedAtUtc);

/// <summary>Detail of one Proforma: the header facts, the derived validity and every Revision (no tenant/company).</summary>
public sealed record ProformaDetail(
    Guid Id,
    string ProformaNumberDisplay,
    Guid ImportCaseId,
    Guid SellerPartyId,
    /// <summary>The exact name of <see cref="ProformaStatus" /> (Draft / Finalized), as the API's enum convention.</summary>
    string Status,
    int CurrentRevisionNumber,
    DateOnly ValidUntil,
    bool IsExpired,
    Guid CreatedByUserId,
    DateTime CreatedAtUtc,
    Guid? UpdatedByUserId,
    DateTime? UpdatedAtUtc,
    IReadOnlyList<ProformaRevisionSummary> Revisions,
    IReadOnlyList<ProformaValidityChangeView> ValidityChanges,
    /// <summary>The root RowVersion (base64) of this read; the client sends it back on the next write (P-5/A-2/A-3).</summary>
    string RowVersion);

/// <summary>One page of the company's Proformas.</summary>
public sealed record ProformaListResponse(IReadOnlyList<ProformaSummary> Items, int Page, int PageSize, int TotalCount);

/// <summary>One Revision of one Proforma with its lines and stages.</summary>
public sealed record ProformaRevisionDetail(ProformaRevisionView Revision);

/// <summary>The history of one Proforma: every Revision in order with its lines and stages.</summary>
public sealed record ProformaRevisionListResponse(IReadOnlyList<ProformaRevisionSummary> Items);

/// <summary>A comparison of two Revisions: both full Revisions and the names of the fields that differ.</summary>
public sealed record ProformaComparison(
    Guid ProformaId,
    Guid FromRevisionId,
    int FromRevisionNumber,
    Guid ToRevisionId,
    int ToRevisionNumber,
    IReadOnlyList<string> ChangedFields,
    ProformaRevisionView From,
    ProformaRevisionView To);

/// <summary>Raw list query as received from the client; validated by <see cref="ProformaService"/>.</summary>
public sealed record ProformaListQuery(Guid? ImportCaseId, string? Search, string? Validity, int Page, int PageSize);

public sealed record ProformaLineInput(
    Guid? ProductId,
    [property: JsonConverter(typeof(ExactDecimalJsonConverter))] decimal? Quantity,
    string? UnitCode,
    [property: JsonConverter(typeof(ExactDecimalJsonConverter))] decimal? UnitPrice);

public sealed record ProformaPaymentStageInput(
    string? MethodCode,
    [property: JsonConverter(typeof(ExactDecimalJsonConverter))] decimal? Percent,
    [property: JsonConverter(typeof(ExactDecimalJsonConverter))] decimal? Amount);

/// <summary>
/// Create request. The tenant and company are never client input; the item cap, the Incoterm allow-list and the
/// current-Proforma cap come from the profile version recorded on the import case (not from the company's latest
/// version), read by the service. The Proforma number,
/// the seller and the lines are user input, but the ownership they act on is the resolved pair of the context.
/// </summary>
public sealed record CreateProformaRequest(
    Guid? ImportCaseId,
    string? ProformaNumber,
    Guid? SellerPartyId,
    DateOnly? ValidUntil,
    string? CurrencyCode,
    string? IncotermCode,
    IReadOnlyList<ProformaLineInput>? Lines,
    [property: JsonConverter(typeof(ExactDecimalJsonConverter))] decimal? FinalAmount,
    IReadOnlyList<ProformaPaymentStageInput>? Stages);

/// <summary>Draft edit request: the effective commercial information of the current Revision (A-3).
/// <see cref="RowVersion"/> is the root row version the edit was based on.</summary>
public sealed record UpdateProformaDraftRequest(
    DateOnly? ValidUntil,
    string? CurrencyCode,
    string? IncotermCode,
    IReadOnlyList<ProformaLineInput>? Lines,
    [property: JsonConverter(typeof(ExactDecimalJsonConverter))] decimal? FinalAmount,
    IReadOnlyList<ProformaPaymentStageInput>? Stages,
    string? RowVersion,
    /// <summary>Required only when <see cref="ValidUntil"/> differs from the stored date (A-2).</summary>
    string? ValidityChangeReason = null);

/// <summary>New-Revision request: the full effective terms plus the mandatory reason (A-2/A-3).</summary>
public sealed record CreateProformaRevisionRequest(
    DateOnly? ValidUntil,
    string? CurrencyCode,
    string? IncotermCode,
    IReadOnlyList<ProformaLineInput>? Lines,
    [property: JsonConverter(typeof(ExactDecimalJsonConverter))] decimal? FinalAmount,
    IReadOnlyList<ProformaPaymentStageInput>? Stages,
    string? ChangeReason,
    string? RowVersion);

/// <summary>Validity-change request after finalization: the new date and the mandatory reason (A-2).</summary>
public sealed record ChangeProformaValidityRequest(DateOnly? ValidUntil, string? Reason, string? RowVersion);

/// <summary>Finalize request: only the root row version the finalization was based on (A-3).</summary>
public sealed record FinalizeProformaRequest(string? RowVersion);

public enum ProformaOutcome
{
    Success = 1,
    ValidationFailed = 2,
    NotFound = 3,
    DuplicateNumber = 4,
    ConcurrencyConflict = 5,
    ProfileUnavailable = 6,
    CapReached = 7,
    CapUnavailable = 8,
    ModuleUnavailable = 9,
}

public sealed record ProformaResult<T>(
    ProformaOutcome Outcome,
    T? Value = default,
    IReadOnlyDictionary<string, string[]>? Errors = null);
