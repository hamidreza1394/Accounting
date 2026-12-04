using Faranou.Modules.Trade.Domain.Common;

namespace Faranou.Modules.Trade.Domain.ImportCases;

/// <summary>Machine-readable reason an ImportCase operation was refused. Never carries the rejected value.</summary>
public enum ImportCaseIssue
{
    None = 0,
    IdMissing,
    TenantMissing,
    CompanyMissing,
    CaseNumberMissing,
    CaseNumberTooLong,
    CaseNumberInvalid,
    ProfileVersionInvalid,
    ItemCapInvalid,
    ActorMissing,
    TimeNotUtc,
    ProductMissing,

    /// <summary>The product belongs to another company; a case only carries its own company's products (D-119).</summary>
    ProductFromAnotherCompany,

    /// <summary>The product is already on another line of this case.</summary>
    ProductAlreadyOnCase,

    /// <summary>A replacement must exchange the product for a different one.</summary>
    SameProduct,

    /// <summary>One more line would exceed the item cap of the case's recorded profile version (D-086 item 1).</summary>
    TooManyItems,

    LineNotFound,
    ReasonMissing,
    ReasonTooLong,

    /// <summary>The goods are frozen because the case received an order registration number (D-086 item 4).</summary>
    ItemsLocked,

    OrderRegistrationMissing,
    ReplacedCaseMissing,

    /// <summary>A replacement case may only replace a case of the same company.</summary>
    ReplacedCaseFromAnotherCompany,

    ReplacesItself,
    EvidenceMissing,
    EvidenceTooLong,

    /// <summary>Rehydrated history data is structurally impossible (unknown kind, incoherent products, missing reason).</summary>
    HistoryIncoherent,
}

/// <summary>One line of the goods of an ImportCase. The line number stays with the line when its product is replaced.</summary>
public sealed record ImportCaseItem(int LineNumber, ImportCaseProduct Product);

/// <summary>
/// A foreign-trade import case and its goods (S3-2; D-086 items 1 and 4, D-080 P-1, D-123 items 10 and 11; schema-free,
/// N-4 option 1). Rules:
/// <list type="bullet">
/// <item>the case number is a <see cref="TradeDocumentNumber" />; uniqueness inside the company is the store's job;</item>
/// <item>the case keeps the profile version and item cap it was created with, so a later profile change does not affect it;</item>
/// <item>every change of the goods after creation needs a reason and is kept as an append-only <see cref="ImportCaseItemChange" />;</item>
/// <item>once the case receives an order registration number the goods are frozen (<see cref="ImportCaseIssue.ItemsLocked" />);</item>
/// <item>a replacement case records the case it replaces, a reason and a traceable evidence reference; the old case is not touched.</item>
/// </list>
/// <c>TenantId</c> and <c>CompanyId</c> are independent identifiers from the validated server-side context (D-087); the
/// legacy equality of the two is not assumed. The case has no fiscal period (D-086 item 7). Persistence, the case status
/// vocabulary and closing rules (OD-001..OD-004) are not modelled here.
/// </summary>
public sealed class ImportCase
{
    public const int MaxReasonLength = 500;
    public const int MaxEvidenceReferenceLength = 200;

    private readonly List<ImportCaseItem> items = [];
    private readonly List<ImportCaseItemChange> history = [];
    private int lastLineNumber;

    private ImportCase(
        Guid id,
        Guid tenantId,
        Guid companyId,
        TradeDocumentNumber caseNumber,
        int profileVersion,
        int maxItemsPerCase,
        Guid createdByUserId,
        DateTime createdAtUtc)
    {
        Id = id;
        TenantId = tenantId;
        CompanyId = companyId;
        CaseNumber = caseNumber;
        ProfileVersion = profileVersion;
        MaxItemsPerCase = maxItemsPerCase;
        CreatedByUserId = createdByUserId;
        CreatedAtUtc = createdAtUtc;
    }

    public Guid Id { get; }

    public Guid TenantId { get; }

    public Guid CompanyId { get; }

    public TradeDocumentNumber CaseNumber { get; }

    /// <summary>The business profile version recorded at creation (D-123 item 11).</summary>
    public int ProfileVersion { get; }

    /// <summary>The item cap of <see cref="ProfileVersion" /> (D-086 item 1); it never follows later profile versions.</summary>
    public int MaxItemsPerCase { get; }

    public Guid CreatedByUserId { get; }

    public DateTime CreatedAtUtc { get; }

    /// <summary>The case this one replaces (D-080 P-1), or <see langword="null" />.</summary>
    public Guid? ReplacesImportCaseId { get; private init; }

    public string? ReplacementReason { get; private init; }

    /// <summary>A reference to the traceable evidence of the replacement (D-123 item 10). Its document format is not decided yet.</summary>
    public string? ReplacementEvidenceReference { get; private init; }

    /// <summary>The order registration whose number froze the goods, or <see langword="null" /> while the goods may change.</summary>
    public Guid? ItemsLockedByOrderRegistrationId { get; private set; }

    public DateTime? ItemsLockedAtUtc { get; private set; }

    public bool AreItemsLocked => ItemsLockedByOrderRegistrationId is not null;

    /// <summary>Current lines in line-number order.</summary>
    public IReadOnlyList<ImportCaseItem> Items => items.AsReadOnly();

    /// <summary>Every change of the goods in the order it happened, starting with the lines added at creation.</summary>
    public IReadOnlyList<ImportCaseItemChange> ItemHistory => history.AsReadOnly();

    /// <summary>Creates a case. <paramref name="initialProducts" /> may be empty; each one becomes an <see cref="ImportCaseItemChangeKind.Added" /> entry without a reason.</summary>
    public static bool TryCreate(
        Guid id,
        Guid tenantId,
        Guid companyId,
        string? caseNumber,
        int profileVersion,
        int maxItemsPerCase,
        IEnumerable<ImportCaseProduct>? initialProducts,
        Guid createdByUserId,
        DateTime createdAtUtc,
        out ImportCase? importCase,
        out ImportCaseIssue issue)
    {
        importCase = null;
        issue = ValidateHeader(id, tenantId, companyId, caseNumber, profileVersion, maxItemsPerCase, createdByUserId, createdAtUtc, out var number);
        if (issue != ImportCaseIssue.None)
        {
            return false;
        }

        var created = new ImportCase(id, tenantId, companyId, number!, profileVersion, maxItemsPerCase, createdByUserId, createdAtUtc);
        foreach (var product in initialProducts ?? [])
        {
            issue = created.ValidateNewProduct(product, replacingLine: null);
            if (issue != ImportCaseIssue.None)
            {
                return false;
            }

            created.AppendLine(product, reason: null, createdByUserId, createdAtUtc);
        }

        importCase = created;
        return true;
    }

    /// <summary>
    /// Rebuilds a case from its persisted state (persistence support only; not a business operation).
    /// Unlike <see cref="TryCreate" />, it restores the original line numbers, the full change history,
    /// the order-registration lock and the replacement fields, and it restores the internal line-number
    /// counter from the highest line ever used, so a removed line number is never handed out again.
    /// </summary>
    /// <remarks>
    /// The rows come from the store that wrote them; the checks here still fail closed on structurally
    /// impossible data (corruption, manual edits): duplicated or non-positive line numbers, the same
    /// product on two active lines, an active item count above the recorded cap, a history
    /// that does not start at 1 or is not contiguous, an unknown or incoherent change kind (the previous
    /// and new product of the kind, the reason of a post-creation change, foreign-company history
    /// products, an active line whose final change is Removed), a replacement identifier without its
    /// reason and evidence, an empty actor, a non-UTC
    /// timestamp, a foreign-company product, or a lock without a UTC time. Content-level rules that the
    /// store validated when it wrote the rows (reason and evidence lengths) are not re-checked here.
    /// </remarks>
    public static bool TryRehydrate(
        Guid id,
        Guid tenantId,
        Guid companyId,
        string? caseNumber,
        int profileVersion,
        int maxItemsPerCase,
        Guid? replacesImportCaseId,
        string? replacementReason,
        string? replacementEvidenceReference,
        Guid? itemsLockedByOrderRegistrationId,
        DateTime? itemsLockedAtUtc,
        IEnumerable<(int LineNumber, ImportCaseProduct Product)>? currentItems,
        IEnumerable<ImportCaseItemChangeSeed>? itemHistory,
        Guid createdByUserId,
        DateTime createdAtUtc,
        out ImportCase? importCase,
        out ImportCaseIssue issue)
    {
        importCase = null;
        issue = ValidateHeader(id, tenantId, companyId, caseNumber, profileVersion, maxItemsPerCase, createdByUserId, createdAtUtc, out var number);
        if (issue != ImportCaseIssue.None)
        {
            return false;
        }

        if (itemsLockedByOrderRegistrationId is { } lockId && lockId == Guid.Empty)
        {
            issue = ImportCaseIssue.OrderRegistrationMissing;
            return false;
        }

        if (itemsLockedByOrderRegistrationId is not null && itemsLockedAtUtc is null)
        {
            issue = ImportCaseIssue.TimeNotUtc;
            return false;
        }

        if (itemsLockedAtUtc is { } lockedAt && lockedAt.Kind != DateTimeKind.Utc)
        {
            issue = ImportCaseIssue.TimeNotUtc;
            return false;
        }

        if (replacesImportCaseId is { } replacedId && replacedId == Guid.Empty)
        {
            issue = ImportCaseIssue.ReplacedCaseMissing;
            return false;
        }

        // A replacement must carry its reason and its evidence reference (D-123 item 10) exactly as
        // TryCreateReplacement requires them: the SQL CHECK only demands non-null, so blank values
        // would otherwise round-trip as a replacement without its recorded justification.
        if (replacesImportCaseId is not null)
        {
            if (string.IsNullOrWhiteSpace(replacementReason))
            {
                issue = ImportCaseIssue.ReasonMissing;
                return false;
            }

            if (string.IsNullOrWhiteSpace(replacementEvidenceReference))
            {
                issue = ImportCaseIssue.EvidenceMissing;
                return false;
            }
        }

        var items = new List<ImportCaseItem>();
        var seenLines = new HashSet<int>();
        var seenProductIds = new HashSet<Guid>();
        foreach (var (lineNumber, product) in currentItems ?? [])
        {
            if (lineNumber < 1 || !seenLines.Add(lineNumber))
            {
                issue = ImportCaseIssue.LineNotFound;
                return false;
            }

            if (product is null)
            {
                issue = ImportCaseIssue.ProductMissing;
                return false;
            }

            if (product.CompanyId != companyId)
            {
                issue = ImportCaseIssue.ProductFromAnotherCompany;
                return false;
            }

            if (!seenProductIds.Add(product.ProductId))
            {
                // The same product on two active lines is unreachable through the domain
                // (TryCreate and AddItem both refuse it): fail closed on the stored state.
                issue = ImportCaseIssue.ProductAlreadyOnCase;
                return false;
            }

            items.Add(new ImportCaseItem(lineNumber, product));
        }

        if (items.Count > maxItemsPerCase)
        {
            // An active count above the recorded cap is unreachable through the domain (AddItem
            // refuses it with TooManyItems) and behind it: fail closed on the stored state.
            issue = ImportCaseIssue.TooManyItems;
            return false;
        }

        var history = new List<ImportCaseItemChange>();
        var highestLineNumber = seenLines.Count == 0 ? 0 : seenLines.Max();
        // The lines added at creation are the only history entries without a reason: they form the
        // prefix of Added entries before any post-creation change. Once a later change is seen,
        // every entry must carry its reason (the change trail of D-123 item 11).
        var postCreationChangeSeen = false;
        foreach (var seed in itemHistory ?? [])
        {
            if (seed is null ||
                seed.Sequence != history.Count + 1 ||
                seed.LineNumber < 1 ||
                seed.Kind is ImportCaseItemChangeKind.None or > ImportCaseItemChangeKind.Removed ||
                seed.ActorUserId == Guid.Empty ||
                seed.OccurredAtUtc.Kind != DateTimeKind.Utc)
            {
                issue = ImportCaseIssue.TimeNotUtc;
                return false;
            }

            var coherent = seed.Kind switch
            {
                ImportCaseItemChangeKind.Added => seed.NewProduct is not null && seed.PreviousProduct is null,
                ImportCaseItemChangeKind.Replaced => seed.NewProduct is not null && seed.PreviousProduct is not null,
                ImportCaseItemChangeKind.Removed => seed.NewProduct is null && seed.PreviousProduct is not null,
                _ => false,
            };

            // History snapshots carry the same company ownership as the active lines (D-119): a
            // stored change naming a product of another company is not reproducible data.
            if ((seed.PreviousProduct is { } previousProduct && previousProduct.CompanyId != companyId) ||
                (seed.NewProduct is { } newProduct && newProduct.CompanyId != companyId))
            {
                issue = ImportCaseIssue.ProductFromAnotherCompany;
                return false;
            }

            // The lines added at creation are recorded by TryCreate with the creation actor and the
            // creation timestamp; a reasonless Added entry that does not match them is a later
            // addition whose reason was lost, not a creation line (fail closed).
            var initialAddition = !postCreationChangeSeen &&
                seed.Kind == ImportCaseItemChangeKind.Added &&
                string.IsNullOrEmpty(seed.Reason) &&
                seed.ActorUserId == createdByUserId &&
                seed.OccurredAtUtc == createdAtUtc;
            if (!coherent ||
                (!initialAddition && string.IsNullOrEmpty(seed.Reason)))
            {
                issue = ImportCaseIssue.HistoryIncoherent;
                return false;
            }

            if (!initialAddition)
            {
                postCreationChangeSeen = true;
            }

            if (seed.LineNumber > highestLineNumber)
            {
                highestLineNumber = seed.LineNumber;
            }

            history.Add(new ImportCaseItemChange(
                seed.Sequence, seed.Kind, seed.LineNumber, seed.PreviousProduct, seed.NewProduct, seed.Reason, seed.ActorUserId, seed.OccurredAtUtc));
        }

        // The active lines and the change trail must tell the same story: a line whose final change
        // is Removed cannot be active, and a line whose final change is not Removed must be active.
        // Anything else is structurally impossible stored state (fail closed).
        if (history.Count > 0)
        {
            var lastKindByLine = new Dictionary<int, ImportCaseItemChangeKind>();
            foreach (var change in history)
            {
                lastKindByLine[change.LineNumber] = change.Kind;
            }

            foreach (var item in items)
            {
                if (lastKindByLine.TryGetValue(item.LineNumber, out var lastKind) &&
                    lastKind == ImportCaseItemChangeKind.Removed)
                {
                    issue = ImportCaseIssue.HistoryIncoherent;
                    return false;
                }
            }

            foreach (var (lastLineNumber, lastKind) in lastKindByLine)
            {
                if (lastKind != ImportCaseItemChangeKind.Removed && !seenLines.Contains(lastLineNumber))
                {
                    issue = ImportCaseIssue.HistoryIncoherent;
                    return false;
                }
            }
        }

        var created = new ImportCase(id, tenantId, companyId, number!, profileVersion, maxItemsPerCase, createdByUserId, createdAtUtc)
        {
            ReplacesImportCaseId = replacesImportCaseId,
            ReplacementReason = replacementReason,
            ReplacementEvidenceReference = replacementEvidenceReference,
            ItemsLockedByOrderRegistrationId = itemsLockedByOrderRegistrationId,
            ItemsLockedAtUtc = itemsLockedAtUtc,
        };
        created.items.AddRange(items);
        created.history.AddRange(history);
        created.lastLineNumber = highestLineNumber;
        importCase = created;
        return true;
    }

    /// <summary>
    /// Creates a case that replaces <paramref name="replaced" /> (D-080 P-1) with a recorded reason and a traceable
    /// evidence reference (D-123 item 10). The replaced case and its history are not changed.
    /// </summary>
    public static bool TryCreateReplacement(
        ImportCase? replaced,
        string? reason,
        string? evidenceReference,
        Guid id,
        Guid tenantId,
        Guid companyId,
        string? caseNumber,
        int profileVersion,
        int maxItemsPerCase,
        IEnumerable<ImportCaseProduct>? initialProducts,
        Guid createdByUserId,
        DateTime createdAtUtc,
        out ImportCase? importCase,
        out ImportCaseIssue issue)
    {
        importCase = null;
        var trimmedReason = reason?.Trim();
        var trimmedEvidence = evidenceReference?.Trim();

        issue = replaced is null ? ImportCaseIssue.ReplacedCaseMissing
            : replaced.CompanyId != companyId || replaced.TenantId != tenantId ? ImportCaseIssue.ReplacedCaseFromAnotherCompany
            : replaced.Id == id ? ImportCaseIssue.ReplacesItself
            : ValidateReason(trimmedReason);
        if (issue == ImportCaseIssue.None)
        {
            issue = string.IsNullOrEmpty(trimmedEvidence) ? ImportCaseIssue.EvidenceMissing
                : trimmedEvidence.Length > MaxEvidenceReferenceLength ? ImportCaseIssue.EvidenceTooLong
                : ImportCaseIssue.None;
        }

        if (issue != ImportCaseIssue.None)
        {
            return false;
        }

        if (!TryCreate(id, tenantId, companyId, caseNumber, profileVersion, maxItemsPerCase, initialProducts, createdByUserId, createdAtUtc, out var created, out issue))
        {
            return false;
        }

        importCase = new ImportCase(created!, replaced!.Id, trimmedReason!, trimmedEvidence!);
        return true;
    }

    private ImportCase(ImportCase source, Guid replacesImportCaseId, string reason, string evidenceReference)
        : this(source.Id, source.TenantId, source.CompanyId, source.CaseNumber, source.ProfileVersion, source.MaxItemsPerCase, source.CreatedByUserId, source.CreatedAtUtc)
    {
        items.AddRange(source.items);
        history.AddRange(source.history);
        lastLineNumber = source.lastLineNumber;
        ReplacesImportCaseId = replacesImportCaseId;
        ReplacementReason = reason;
        ReplacementEvidenceReference = evidenceReference;
    }

    /// <summary>Puts one more product on the case.</summary>
    public ImportCaseIssue AddItem(ImportCaseProduct? product, string? reason, Guid actorUserId, DateTime occurredAtUtc)
    {
        var trimmed = reason?.Trim();
        var issue = ValidateChange(trimmed, actorUserId, occurredAtUtc);
        if (issue == ImportCaseIssue.None)
        {
            issue = ValidateNewProduct(product, replacingLine: null);
        }

        if (issue != ImportCaseIssue.None)
        {
            return issue;
        }

        AppendLine(product!, trimmed, actorUserId, occurredAtUtc);
        return ImportCaseIssue.None;
    }

    /// <summary>Exchanges the product of line <paramref name="lineNumber" />; the line keeps its number.</summary>
    public ImportCaseIssue ReplaceItem(int lineNumber, ImportCaseProduct? product, string? reason, Guid actorUserId, DateTime occurredAtUtc)
    {
        var trimmed = reason?.Trim();
        var issue = ValidateChange(trimmed, actorUserId, occurredAtUtc);
        var index = items.FindIndex(item => item.LineNumber == lineNumber);
        if (issue == ImportCaseIssue.None && index < 0)
        {
            issue = ImportCaseIssue.LineNotFound;
        }

        if (issue == ImportCaseIssue.None)
        {
            issue = ValidateNewProduct(product, replacingLine: items[index]);
        }

        if (issue != ImportCaseIssue.None)
        {
            return issue;
        }

        var previous = items[index].Product;
        items[index] = new ImportCaseItem(lineNumber, product!);
        Record(ImportCaseItemChangeKind.Replaced, lineNumber, previous, product, trimmed, actorUserId, occurredAtUtc);
        return ImportCaseIssue.None;
    }

    /// <summary>Takes line <paramref name="lineNumber" /> off the case. Its number is never reused.</summary>
    public ImportCaseIssue RemoveItem(int lineNumber, string? reason, Guid actorUserId, DateTime occurredAtUtc)
    {
        var trimmed = reason?.Trim();
        var issue = ValidateChange(trimmed, actorUserId, occurredAtUtc);
        var index = items.FindIndex(item => item.LineNumber == lineNumber);
        if (issue == ImportCaseIssue.None && index < 0)
        {
            issue = ImportCaseIssue.LineNotFound;
        }

        if (issue != ImportCaseIssue.None)
        {
            return issue;
        }

        var previous = items[index].Product;
        items.RemoveAt(index);
        Record(ImportCaseItemChangeKind.Removed, lineNumber, previous, null, trimmed, actorUserId, occurredAtUtc);
        return ImportCaseIssue.None;
    }

    /// <summary>
    /// Freezes the goods because the case received an order registration number (D-086 item 4). The first order
    /// registration wins; a later call for another order registration keeps the original lock and succeeds, because the
    /// goods are frozen either way.
    /// </summary>
    public ImportCaseIssue LockItemsForOrderRegistration(Guid orderRegistrationId, DateTime lockedAtUtc)
    {
        if (orderRegistrationId == Guid.Empty)
        {
            return ImportCaseIssue.OrderRegistrationMissing;
        }

        if (lockedAtUtc.Kind != DateTimeKind.Utc)
        {
            return ImportCaseIssue.TimeNotUtc;
        }

        if (!AreItemsLocked)
        {
            ItemsLockedByOrderRegistrationId = orderRegistrationId;
            ItemsLockedAtUtc = lockedAtUtc;
        }

        return ImportCaseIssue.None;
    }

    private static ImportCaseIssue ValidateHeader(
        Guid id,
        Guid tenantId,
        Guid companyId,
        string? caseNumber,
        int profileVersion,
        int maxItemsPerCase,
        Guid actorUserId,
        DateTime atUtc,
        out TradeDocumentNumber? number)
    {
        number = null;
        if (id == Guid.Empty)
        {
            return ImportCaseIssue.IdMissing;
        }

        if (tenantId == Guid.Empty)
        {
            return ImportCaseIssue.TenantMissing;
        }

        if (companyId == Guid.Empty)
        {
            return ImportCaseIssue.CompanyMissing;
        }

        if (!TradeDocumentNumber.TryCreate(caseNumber, out number, out var numberError))
        {
            return numberError switch
            {
                TradeDocumentNumberError.Missing => ImportCaseIssue.CaseNumberMissing,
                TradeDocumentNumberError.TooLong => ImportCaseIssue.CaseNumberTooLong,
                _ => ImportCaseIssue.CaseNumberInvalid,
            };
        }

        if (profileVersion < 1)
        {
            return ImportCaseIssue.ProfileVersionInvalid;
        }

        if (maxItemsPerCase < 1)
        {
            return ImportCaseIssue.ItemCapInvalid;
        }

        if (actorUserId == Guid.Empty)
        {
            return ImportCaseIssue.ActorMissing;
        }

        return atUtc.Kind == DateTimeKind.Utc ? ImportCaseIssue.None : ImportCaseIssue.TimeNotUtc;
    }

    private static ImportCaseIssue ValidateReason(string? trimmed) =>
        string.IsNullOrEmpty(trimmed) ? ImportCaseIssue.ReasonMissing
        : trimmed.Length > MaxReasonLength ? ImportCaseIssue.ReasonTooLong
        : ImportCaseIssue.None;

    private ImportCaseIssue ValidateChange(string? trimmedReason, Guid actorUserId, DateTime occurredAtUtc)
    {
        if (AreItemsLocked)
        {
            return ImportCaseIssue.ItemsLocked;
        }

        if (actorUserId == Guid.Empty)
        {
            return ImportCaseIssue.ActorMissing;
        }

        if (occurredAtUtc.Kind != DateTimeKind.Utc)
        {
            return ImportCaseIssue.TimeNotUtc;
        }

        return ValidateReason(trimmedReason);
    }

    private ImportCaseIssue ValidateNewProduct(ImportCaseProduct? product, ImportCaseItem? replacingLine)
    {
        if (product is null)
        {
            return ImportCaseIssue.ProductMissing;
        }

        if (product.CompanyId != CompanyId)
        {
            return ImportCaseIssue.ProductFromAnotherCompany;
        }

        if (replacingLine is not null && replacingLine.Product.ProductId == product.ProductId)
        {
            return ImportCaseIssue.SameProduct;
        }

        if (items.Exists(item => item.Product.ProductId == product.ProductId))
        {
            return ImportCaseIssue.ProductAlreadyOnCase;
        }

        return replacingLine is null && items.Count >= MaxItemsPerCase ? ImportCaseIssue.TooManyItems : ImportCaseIssue.None;
    }

    private void AppendLine(ImportCaseProduct product, string? reason, Guid actorUserId, DateTime occurredAtUtc)
    {
        var lineNumber = ++lastLineNumber;
        items.Add(new ImportCaseItem(lineNumber, product));
        Record(ImportCaseItemChangeKind.Added, lineNumber, null, product, reason, actorUserId, occurredAtUtc);
    }

    private void Record(
        ImportCaseItemChangeKind kind,
        int lineNumber,
        ImportCaseProduct? previous,
        ImportCaseProduct? next,
        string? reason,
        Guid actorUserId,
        DateTime occurredAtUtc) =>
        history.Add(new ImportCaseItemChange(history.Count + 1, kind, lineNumber, previous, next, reason, actorUserId, occurredAtUtc));
}
