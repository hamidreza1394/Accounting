namespace Faranou.Modules.Trade.Infrastructure.Persistence.Entities;

/// <summary>
/// One foreign-trade import case and its goods (S3-2; D-086 items 1 and 4, D-080 P-1, D-123 items 10 and 11).
/// The case is a company-owned document: physical deletion does not exist, the case number never changes and
/// the header audit fields never change after creation. <c>TenantId</c> and <c>CompanyId</c> are independent
/// identifiers written only from the server-validated context; the table takes no foreign key to Core (D-090),
/// so the validity of the pair is enforced where the row is written.
/// </summary>
public sealed class ImportCaseRow
{
    public Guid Id { get; internal set; }

    public Guid TenantId { get; internal set; }

    public Guid CompanyId { get; internal set; }

    /// <summary>The case number as the user entered it (display form of <see cref="Trade.Domain.Common.TradeDocumentNumber" />).</summary>
    public string CaseNumberDisplay { get; internal set; } = string.Empty;

    /// <summary>The canonical form for uniqueness inside the company, built by the application, not by collation.</summary>
    public string CaseNumberNormalized { get; internal set; } = string.Empty;

    /// <summary>The business profile version recorded at creation (D-123 item 11); never follows later versions.</summary>
    public int ProfileVersion { get; internal set; }

    /// <summary>The item cap of <see cref="ProfileVersion" /> at creation (D-086 item 1).</summary>
    public int MaxItemsPerCase { get; internal set; }

    public Guid CreatedByUserId { get; internal set; }

    public DateTime CreatedAtUtc { get; internal set; }

    /// <summary>The case this one replaces (D-080 P-1), or null. Never changes after creation.</summary>
    public Guid? ReplacesImportCaseId { get; internal set; }

    /// <summary>The recorded reason of the replacement; required when <see cref="ReplacesImportCaseId" /> is set (D-123 item 10).</summary>
    public string? ReplacementReason { get; internal set; }

    /// <summary>A reference to the traceable evidence of the replacement (D-123 item 10); document format not decided yet.</summary>
    public string? ReplacementEvidenceReference { get; internal set; }

    /// <summary>The order registration whose number froze the goods (D-086 item 4), or null. Id only: order
    /// registration persistence is a later slice, so there is no foreign key target yet.</summary>
    public Guid? ItemsLockedByOrderRegistrationId { get; internal set; }

    public DateTime? ItemsLockedAtUtc { get; internal set; }

    public Guid? UpdatedByUserId { get; internal set; }

    public DateTime? UpdatedAtUtc { get; internal set; }

    /// <summary>SQL Server rowversion for optimistic concurrency of every aggregate write.</summary>
    public byte[] RowVersion { get; internal set; } = [];

    public List<ImportCaseItemRow> Items { get; internal set; } = [];

    public List<ImportCaseItemChangeRow> ItemChanges { get; internal set; } = [];
}

/// <summary>
/// One line of the goods of a case: the product of the line as it was when it was put on the line (identifier
/// and a copy of code, name and HS code; a later edit of the product master data never changes the line,
/// TRADE_S3_ARCHITECTURE section 4). A removed line keeps its row with <see cref="IsDeleted" /> = true so its
/// line number stays used and is never handed out again. The line has no separate audit columns: every change
/// of the line is an append-only <see cref="ImportCaseItemChangeRow" />.
/// </summary>
/// <remarks>
/// There is deliberately no foreign key from the product columns to <c>trade.Products</c>: the product
/// identifier and its snapshots were validated against the company's own catalog when the line was written
/// (D-119), and a database link would encode the legacy single-identifier equation the D-120/D-122 migration
/// is about to replace. <see cref="ProductId" /> is information, not a live reference.
/// </remarks>
public sealed class ImportCaseItemRow
{
    public Guid Id { get; internal set; }

    public Guid TenantId { get; internal set; }

    public Guid CompanyId { get; internal set; }

    /// <summary>The case of this line; part of the composite foreign key including the ownership.</summary>
    public Guid CaseId { get; internal set; }

    /// <summary>1, 2, 3, … unique inside the case; kept when the line is replaced, never reused after removal.</summary>
    public int LineNumber { get; internal set; }

    public Guid ProductId { get; internal set; }

    public string ProductCode { get; internal set; } = string.Empty;

    public string ProductName { get; internal set; } = string.Empty;

    public string? ProductHsCode { get; internal set; }

    /// <summary>Soft removal of the line (D-086 item 4 keeps the change history; the row is never physically deleted).</summary>
    public bool IsDeleted { get; internal set; }
}

/// <summary>
/// One append-only history entry of the goods of a case (D-086 item 4): the previous and new product snapshot,
/// the user, the time and the reason. Rows are only ever inserted; the store fails closed if a save marks a
/// row of this table as modified or deleted.
/// </summary>
public sealed class ImportCaseItemChangeRow
{
    public Guid Id { get; internal set; }

    public Guid TenantId { get; internal set; }

    public Guid CompanyId { get; internal set; }

    /// <summary>The case of this entry; part of the composite foreign key including the ownership.</summary>
    public Guid CaseId { get; internal set; }

    /// <summary>1, 2, 3, … unique inside the case, in the order the changes happened.</summary>
    public int Sequence { get; internal set; }

    /// <summary><see cref="Trade.Domain.ImportCases.ImportCaseItemChangeKind" /> as its integer value.</summary>
    public int Kind { get; internal set; }

    public int LineNumber { get; internal set; }

    public Guid? PreviousProductId { get; internal set; }

    public string? PreviousProductCode { get; internal set; }

    public string? PreviousProductName { get; internal set; }

    public string? PreviousProductHsCode { get; internal set; }

    public Guid? NewProductId { get; internal set; }

    public string? NewProductCode { get; internal set; }

    public string? NewProductName { get; internal set; }

    public string? NewProductHsCode { get; internal set; }

    /// <summary>Empty only for lines put on the case when it was created (D-086 item 4.3).</summary>
    public string? Reason { get; internal set; }

    public Guid ActorUserId { get; internal set; }

    public DateTime OccurredAtUtc { get; internal set; }
}
