namespace Faranou.Modules.Trade.Infrastructure.Persistence.Entities;

/// <summary>
/// One Proforma header and its Revisions (S3-3; D-104, D-116, D-123). The header carries the identity that never
/// changes (case, number, seller) and the lifecycle status (Draft / Finalized, owner decision A-3); the effective
/// validity date and the commercial terms live on the current Revision (A-1). <c>TenantId</c> and <c>CompanyId</c>
/// are independent identifiers written only from the server-validated context; the table takes no foreign key to
/// Core (D-090). Physical deletion does not exist and the header audit fields never change after creation.
/// </summary>
public sealed class ProformaRow
{
    public Guid Id { get; internal set; }

    public Guid TenantId { get; internal set; }

    public Guid CompanyId { get; internal set; }

    /// <summary>The case this Proforma belongs to; part of the composite foreign key including the ownership.</summary>
    public Guid ImportCaseId { get; internal set; }

    /// <summary>The Proforma number as the user entered it (display form of <see cref="Trade.Domain.Common.TradeDocumentNumber" />).</summary>
    public string ProformaNumberDisplay { get; internal set; } = string.Empty;

    /// <summary>The canonical form for uniqueness inside the company, built by the application, not by collation.</summary>
    public string ProformaNumberNormalized { get; internal set; } = string.Empty;

    /// <summary>The seller Party of the Proforma; part of its identity and never changed (D-123 item 6).</summary>
    public Guid SellerPartyId { get; internal set; }

    /// <summary>The per-Proforma item cap of the case's recorded profile version (D-086 item 1).</summary>
    public int MaxItemsPerProforma { get; internal set; }

    /// <summary><see cref="Trade.Domain.Proformas.ProformaStatus"/> as its integer value (A-3).</summary>
    public int Status { get; internal set; }

    public Guid CreatedByUserId { get; internal set; }

    public DateTime CreatedAtUtc { get; internal set; }

    public Guid? UpdatedByUserId { get; internal set; }

    public DateTime? UpdatedAtUtc { get; internal set; }

    /// <summary>SQL Server rowversion for optimistic concurrency of every aggregate write.</summary>
    public byte[] RowVersion { get; internal set; } = [];

    public List<ProformaRevisionRow> Revisions { get; internal set; } = [];
}

/// <summary>
/// One immutable Revision of a Proforma (D-116 item 3, A-1/A-3): its stable identity (P-5), number, validity date,
/// currency, Incoterm, reason and finalization audit. A Draft Revision (the current one) may still be edited in
/// place; a finalized one is never changed again. Lines and payment stages are children of the Revision.
/// </summary>
public sealed class ProformaRevisionRow
{
    public Guid Id { get; internal set; }

    public Guid TenantId { get; internal set; }

    public Guid CompanyId { get; internal set; }

    /// <summary>The Proforma of this Revision; part of the composite foreign key including the ownership.</summary>
    public Guid ProformaId { get; internal set; }

    /// <summary>1, 2, 3, … unique inside the Proforma.</summary>
    public int RevisionNumber { get; internal set; }

    /// <summary>The validity date stored on this Revision (A-1); the current Revision supplies the effective date.</summary>
    public DateOnly ValidUntil { get; internal set; }

    public string CurrencyCode { get; internal set; } = string.Empty;

    public string? IncotermCode { get; internal set; }

    /// <summary>The seller's final amount of the Revision; the payment stages sum exactly to it (D-123 item 9).</summary>
    public decimal FinalAmount { get; internal set; }

    /// <summary>Why the commercial terms changed; empty only for Revision 1 and for a Draft validity change.</summary>
    public string? Reason { get; internal set; }

    public bool IsFinalized { get; internal set; }

    public Guid CreatedByUserId { get; internal set; }

    public DateTime CreatedAtUtc { get; internal set; }

    public Guid? FinalizedByUserId { get; internal set; }

    public DateTime? FinalizedAtUtc { get; internal set; }

    public List<ProformaRevisionLineRow> Lines { get; internal set; } = [];

    public List<ProformaRevisionPaymentStageRow> Stages { get; internal set; } = [];

    public List<ProformaValidityChangeRow> ValidityChanges { get; internal set; } = [];
}

/// <summary>
/// One goods line of a Revision: the product name and HS code as they were when the line was written (a later
/// edit of the product master data never changes the line) and the stored quantity snapshot with its own copy of
/// the conversion inputs (D-080/D-086 snapshot rule). Rows are only ever inserted with their Revision; a Draft
/// Revision's lines are replaced by the store when the Draft is edited, and a finalized Revision's lines never
/// change (A-3).
/// </summary>
public sealed class ProformaRevisionLineRow
{
    public Guid Id { get; internal set; }

    public Guid TenantId { get; internal set; }

    public Guid CompanyId { get; internal set; }

    public Guid ProformaId { get; internal set; }

    /// <summary>The Revision of this line; part of the composite foreign key including the ownership.</summary>
    public Guid RevisionId { get; internal set; }

    public int LineNumber { get; internal set; }

    /// <summary>The picked product (no foreign key: the line keeps its own snapshot of name and HS code).</summary>
    public Guid ProductId { get; internal set; }

    public string ProductName { get; internal set; } = string.Empty;

    public string? ProductHsCode { get; internal set; }

    public string TradeUnitCode { get; internal set; } = string.Empty;

    public decimal TradeQuantity { get; internal set; }

    public string BaseUnitCode { get; internal set; } = string.Empty;

    public decimal ConversionFactor { get; internal set; }

    public decimal BaseQuantity { get; internal set; }

    public int RoundingDecimals { get; internal set; }

    /// <summary><see cref="Trade.Domain.Units.TradeRoundingMode"/> as its integer value.</summary>
    public int RoundingMode { get; internal set; }

    public decimal UnitPrice { get; internal set; }
}

/// <summary>
/// One payment stage of a Revision, as resolved by <c>PaymentPlanCalculator</c> (D-123 item 9): the method, the
/// percent (only for a percentage plan) and the exact amount. Rows are only ever inserted with their Revision.
/// </summary>
public sealed class ProformaRevisionPaymentStageRow
{
    public Guid Id { get; internal set; }

    public Guid TenantId { get; internal set; }

    public Guid CompanyId { get; internal set; }

    public Guid ProformaId { get; internal set; }

    /// <summary>The Revision of this stage; part of the composite foreign key including the ownership.</summary>
    public Guid RevisionId { get; internal set; }

    public int StageNumber { get; internal set; }

    public string MethodCode { get; internal set; } = string.Empty;

    public decimal? Percent { get; internal set; }

    public decimal Amount { get; internal set; }
}

/// <summary>One change of a Draft Revision's validity date (A-2). Rows are only ever inserted.</summary>
public sealed class ProformaValidityChangeRow
{
    public Guid Id { get; internal set; }

    public Guid TenantId { get; internal set; }

    public Guid CompanyId { get; internal set; }

    public Guid ProformaId { get; internal set; }

    public Guid RevisionId { get; internal set; }

    public DateOnly PreviousValidUntil { get; internal set; }

    public DateOnly NewValidUntil { get; internal set; }

    public string Reason { get; internal set; } = string.Empty;

    public Guid ChangedByUserId { get; internal set; }

    public DateTime ChangedAtUtc { get; internal set; }

    /// <summary>The write order inside one Proforma, starting at 1; timestamps may be equal.</summary>
    public int Sequence { get; internal set; }
}
