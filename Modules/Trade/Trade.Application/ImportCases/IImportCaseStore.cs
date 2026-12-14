using Faranou.Modules.Trade.Domain.Common;
using Faranou.Modules.Trade.Domain.ImportCases;

namespace Faranou.Modules.Trade.Application.ImportCases;

/// <summary>Validated list filter; every store query is additionally bound to one tenant and one company.</summary>
public sealed record ImportCaseListFilter(string? Search, int Skip, int Take);

/// <summary>Light list row of one case: the header facts only, without the goods and the history.</summary>
public sealed record ImportCaseSummary(
    Guid Id,
    string CaseNumberDisplay,
    int ProfileVersion,
    int MaxItemsPerCase,
    Guid CreatedByUserId,
    DateTime CreatedAtUtc,
    Guid? ReplacesImportCaseId,
    Guid? ItemsLockedByOrderRegistrationId,
    int ActiveItemCount);

public sealed record ImportCasePage(IReadOnlyList<ImportCaseSummary> Items, int TotalCount);

/// <summary>A case prepared for mutation: the rehydrated aggregate and the row version it was read with.</summary>
public sealed record ImportCaseUpdateState(ImportCase ImportCase, byte[] RowVersion);

public enum ImportCaseSaveOutcome
{
    Saved = 1,
    NotFound = 2,
    DuplicateCaseNumber = 3,
    ConcurrencyConflict = 4,
}

/// <summary>
/// Narrow persistence port of the ImportCase use cases (S3-2; not a generic repository). Every method takes
/// the tenant and the company explicitly; both identifiers are always the server-validated pair of the current
/// context, never a client input. Rows of another tenant or company are never returned and never written.
/// </summary>
/// <remarks>
/// Item history rows are append-only: the store inserts them, never updates or deletes them, and fails closed
/// if a save attempt marks a history row as modified or deleted. Removed case lines keep their row (soft
/// removal) so their line numbers stay used and are never handed out again.
/// </remarks>
public interface IImportCaseStore
{
    /// <summary>Page of the company's cases, ordered by normalized case number; search matches the normalized number.</summary>
    Task<ImportCasePage> ListAsync(Guid tenantId, Guid companyId, ImportCaseListFilter filter, CancellationToken cancellationToken);

    /// <summary>Read-only lookup with the current items and the full item history; null when missing or of another tenant/company
    /// (or when the stored data is not reproducible — fail closed).</summary>
    Task<ImportCase?> FindAsync(Guid tenantId, Guid companyId, Guid importCaseId, CancellationToken cancellationToken);

    /// <summary>Tracked lookup for a following <see cref="SaveChangesAsync" />; returns the rehydrated aggregate and the
    /// row version it was read with. Null when missing or of another tenant/company.</summary>
    Task<ImportCaseUpdateState?> FindForUpdateAsync(Guid tenantId, Guid companyId, Guid importCaseId, CancellationToken cancellationToken);

    /// <summary>Uniqueness pre-check inside the company, comparing the <see cref="TradeDocumentNumber.Normalized" /> form.</summary>
    Task<bool> CaseNumberExistsAsync(
        Guid tenantId, Guid companyId, string normalizedCaseNumber, Guid? excludingImportCaseId, CancellationToken cancellationToken);

    /// <summary>
    /// Persists a new case with its items and their creation history entries. The tenant and company of
    /// <paramref name="importCase" /> must be the server-validated pair of the current context.
    /// A concurrent case with the same normalized number loses the unique index and returns
    /// <see cref="ImportCaseSaveOutcome.DuplicateCaseNumber" />.
    /// </summary>
    Task<ImportCaseSaveOutcome> AddAsync(ImportCase importCase, CancellationToken cancellationToken);

    /// <summary>
    /// Persists an item change or the order-registration lock of a case read with
    /// <see cref="FindForUpdateAsync" /> in the same context, against the given row version. The scope
    /// (tenant and company) must match the aggregate's own pair; anything else fails closed. The aggregate
    /// must have reached its new state through the domain methods, so a locked case never changes its lines.
    /// </summary>
    Task<ImportCaseSaveOutcome> SaveChangesAsync(
        Guid tenantId,
        Guid companyId,
        ImportCase importCase,
        Guid actorUserId,
        DateTime occurredAtUtc,
        byte[] originalRowVersion,
        CancellationToken cancellationToken);
}
