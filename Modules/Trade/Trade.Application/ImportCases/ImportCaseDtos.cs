namespace Faranou.Modules.Trade.Application.ImportCases;

/// <summary>The product of one case line as served to the client: the stored snapshot, not the live master data.</summary>
public sealed record ImportCaseProductView(Guid ProductId, string Code, string Name, string? HsCode);

/// <summary>One active line of a case.</summary>
public sealed record ImportCaseItemView(int LineNumber, ImportCaseProductView Product);

/// <summary>
/// One append-only change of the goods as served to the client. <see cref="Kind" /> is the exact name of
/// <see cref="ImportCaseItemChangeKind" /> (Added / Replaced / Removed); a creation line has no reason,
/// every later change carries one.
/// </summary>
public sealed record ImportCaseHistoryEntryView(
    int Sequence,
    string Kind,
    int LineNumber,
    ImportCaseProductView? PreviousProduct,
    ImportCaseProductView? NewProduct,
    string? Reason,
    Guid ActorUserId,
    DateTime OccurredAtUtc);

/// <summary>Detail of one case as served to the client: the header facts, the active lines and the full change history
/// (no tenant/company identifiers; the server keeps them in the resolved context).</summary>
public sealed record ImportCaseDetail(
    Guid Id,
    string CaseNumberDisplay,
    int ProfileVersion,
    int MaxItemsPerCase,
    Guid CreatedByUserId,
    DateTime CreatedAtUtc,
    Guid? ReplacesImportCaseId,
    string? ReplacementReason,
    string? ReplacementEvidenceReference,
    Guid? ItemsLockedByOrderRegistrationId,
    DateTime? ItemsLockedAtUtc,
    bool AreItemsLocked,
    IReadOnlyList<ImportCaseItemView> Items,
    IReadOnlyList<ImportCaseHistoryEntryView> ItemHistory);

/// <summary>One page of the company's cases (<see cref="ImportCaseSummary" /> comes from the store port).</summary>
public sealed record ImportCaseListResponse(IReadOnlyList<ImportCaseSummary> Items, int Page, int PageSize, int TotalCount);

/// <summary>Raw list query as received from the client; validated by <see cref="ImportCaseService" />.</summary>
public sealed record ImportCaseListQuery(string? Search, int Page, int PageSize);

/// <summary>
/// Create request. The tenant and company are never client input; the item cap and profile version come from
/// the company's active profile version read by the service. A replacement case additionally carries the case
/// it replaces, a reason and a traceable evidence reference. Unknown fields are ignored by deserialization.
/// </summary>
public sealed record CreateImportCaseRequest(
    string? CaseNumber,
    IReadOnlyList<Guid?>? ProductIds,
    Guid? ReplacesImportCaseId,
    string? ReplacementReason,
    string? ReplacementEvidenceReference);

/// <summary>Add-item request: the product of the new line and the mandatory reason of the change.</summary>
public sealed record AddImportCaseItemRequest(Guid? ProductId, string? Reason);

/// <summary>Replace-item request: the new product of the line and the mandatory reason of the change.</summary>
public sealed record ReplaceImportCaseItemRequest(Guid? ProductId, string? Reason);

/// <summary>Remove-item request: the mandatory reason of the change.</summary>
public sealed record RemoveImportCaseItemRequest(string? Reason);

public enum ImportCaseOutcome
{
    Success = 1,
    ValidationFailed = 2,
    NotFound = 3,
    DuplicateCaseNumber = 4,
    ConcurrencyConflict = 5,
    ProfileUnavailable = 6,
    ItemsLocked = 7,
    ModuleUnavailable = 8,
}

public sealed record ImportCaseResult<T>(
    ImportCaseOutcome Outcome,
    T? Value = default,
    IReadOnlyDictionary<string, string[]>? Errors = null);
