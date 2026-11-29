using System.Collections.Immutable;
using Faranou.Modules.Trade.Application.ReferenceData;
using Faranou.Modules.Trade.Domain.Common;

namespace Faranou.Modules.Trade.Application.Proformas;

/// <summary>Machine-readable reason a Proforma operation was refused. Never carries the rejected value.</summary>
public enum ProformaIssue
{
    None = 0,
    IdMissing,
    TenantMissing,
    CompanyMissing,
    ImportCaseMissing,
    NumberMissing,
    NumberTooLong,
    NumberInvalid,
    SellerMissing,
    ItemCapInvalid,
    IncotermPolicyMissing,
    ActorMissing,
    TimeNotUtc,
    TermsMissing,

    /// <summary>The currency is not in the reference catalog.</summary>
    CurrencyUnknown,

    /// <summary>The payment plan is in another currency: a Revision has exactly one currency (D-123 item 7).</summary>
    PaymentPlanCurrencyMismatch,

    /// <summary>The Incoterm is not in the company's allowed list or the ICC 2020 catalog (D-123 item 8).</summary>
    IncotermNotAllowed,

    LinesMissing,

    /// <summary>More lines than the item cap of the case's profile version (D-086 item 1, D-116 item 1).</summary>
    TooManyLines,

    LineMissing,
    LineProductNameMissing,
    LineProductNameTooLong,
    LineHsCodeTooLong,
    LineUnitPriceNotPositive,
    ReasonMissing,
    ReasonTooLong,

    /// <summary>The proposed terms equal the current Revision: no new Revision is created (D-116 item 3).</summary>
    NoCommercialChange,
}

/// <summary>One immutable Revision of a Proforma: its number, commercial terms, why it was made, by whom and when.</summary>
public sealed record ProformaRevision
{
    internal ProformaRevision(int revisionNumber, ProformaCommercialTerms terms, string? reason, Guid createdByUserId, DateTime createdAtUtc)
    {
        RevisionNumber = revisionNumber;
        Terms = terms;
        Reason = reason;
        CreatedByUserId = createdByUserId;
        CreatedAtUtc = createdAtUtc;
    }

    /// <summary>1 for the first issue, then 2, 3, … in order.</summary>
    public int RevisionNumber { get; }

    /// <summary>A private copy of the terms; the lines cannot be changed through the caller's original list.</summary>
    public ProformaCommercialTerms Terms { get; }

    /// <summary>Why the commercial terms changed; empty only for Revision 1.</summary>
    public string? Reason { get; }

    public Guid CreatedByUserId { get; }

    public DateTime CreatedAtUtc { get; }
}

/// <summary>
/// A Proforma and its Revisions (S3-3; D-104, D-116 items 1 and 3, D-123 items 6, 7 and 8; schema-free, N-4 option 1):
/// <list type="bullet">
/// <item>it belongs to exactly one ImportCase and that link never changes;</item>
/// <item>the seller is part of its identity: there is no way to change it, a new seller is a new Proforma in the same case (D-123 item 6);</item>
/// <item>every change of commercial terms (<see cref="ProformaChangeClassifier" />) is a new immutable Revision with a reason; earlier Revisions are kept unchanged;</item>
/// <item>each Revision has one currency for its lines and payment plan, an Incoterm from the company's allowed list, and a line count within the item cap;</item>
/// <item>lines may carry different HS codes.</item>
/// </list>
/// Where <c>ValidUntil</c> is stored (A-1), the lifecycle statuses (N-1), the fields that count as commercial terms (A-3)
/// and the link to an order registration (P-5) are not decided and are not modelled here. Validity, extension, second
/// approval and the current-Proforma cap live in <see cref="ProformaValidity" />, <see cref="ProformaValidityExtendedEvent" />,
/// <see cref="TradeSecondApproval" /> and the cap policy. Uniqueness of the number inside the company is the store's job.
/// </summary>
public sealed class Proforma
{
    public const int MaxReasonLength = 500;
    public const int MaxProductNameLength = 200;
    public const int MaxHsCodeLength = 16;

    private readonly List<ProformaRevision> revisions = [];

    private Proforma(Guid id, Guid tenantId, Guid companyId, Guid importCaseId, TradeDocumentNumber number, Guid sellerPartyId, int maxItemsPerProforma)
    {
        Id = id;
        TenantId = tenantId;
        CompanyId = companyId;
        ImportCaseId = importCaseId;
        Number = number;
        SellerPartyId = sellerPartyId;
        MaxItemsPerProforma = maxItemsPerProforma;
    }

    public Guid Id { get; }

    public Guid TenantId { get; }

    public Guid CompanyId { get; }

    public Guid ImportCaseId { get; }

    public TradeDocumentNumber Number { get; }

    public Guid SellerPartyId { get; }

    /// <summary>The per-Proforma item cap of the case's recorded profile version (D-086 item 1).</summary>
    public int MaxItemsPerProforma { get; }

    /// <summary>Every Revision in order; the last one is current.</summary>
    public IReadOnlyList<ProformaRevision> Revisions => revisions.AsReadOnly();

    public ProformaRevision CurrentRevision => revisions[^1];

    /// <summary>Creates a Proforma with Revision 1.</summary>
    public static bool TryCreate(
        Guid id,
        Guid tenantId,
        Guid companyId,
        Guid importCaseId,
        string? number,
        Guid sellerPartyId,
        ProformaCommercialTerms? terms,
        CompanyIncotermPolicy? incotermPolicy,
        int maxItemsPerProforma,
        Guid createdByUserId,
        DateTime createdAtUtc,
        out Proforma? proforma,
        out ProformaIssue issue)
    {
        proforma = null;
        issue = ValidateHeader(id, tenantId, companyId, importCaseId, number, sellerPartyId, maxItemsPerProforma, out var documentNumber);
        if (issue == ProformaIssue.None)
        {
            issue = ValidateActor(createdByUserId, createdAtUtc);
        }

        if (issue == ProformaIssue.None)
        {
            issue = ValidateTerms(terms, incotermPolicy, maxItemsPerProforma);
        }

        if (issue != ProformaIssue.None)
        {
            return false;
        }

        var created = new Proforma(id, tenantId, companyId, importCaseId, documentNumber!, sellerPartyId, maxItemsPerProforma);
        created.revisions.Add(new ProformaRevision(1, Copy(terms!), null, createdByUserId, createdAtUtc));
        proforma = created;
        return true;
    }

    /// <summary>Records changed commercial terms as the next Revision. Equal terms are refused, not stored again.</summary>
    public ProformaIssue CreateRevision(
        ProformaCommercialTerms? terms,
        CompanyIncotermPolicy? incotermPolicy,
        string? reason,
        Guid createdByUserId,
        DateTime createdAtUtc)
    {
        var trimmed = reason?.Trim();
        var issue = ValidateActor(createdByUserId, createdAtUtc);
        if (issue == ProformaIssue.None)
        {
            issue = string.IsNullOrEmpty(trimmed) ? ProformaIssue.ReasonMissing
                : trimmed.Length > MaxReasonLength ? ProformaIssue.ReasonTooLong
                : ProformaIssue.None;
        }

        if (issue == ProformaIssue.None)
        {
            issue = ValidateTerms(terms, incotermPolicy, MaxItemsPerProforma);
        }

        if (issue == ProformaIssue.None && !TermsDiffer(CurrentRevision.Terms, terms!))
        {
            issue = ProformaIssue.NoCommercialChange;
        }

        if (issue != ProformaIssue.None)
        {
            return issue;
        }

        revisions.Add(new ProformaRevision(revisions.Count + 1, Copy(terms!), trimmed, createdByUserId, createdAtUtc));
        return ProformaIssue.None;
    }

    private static bool TermsDiffer(ProformaCommercialTerms current, ProformaCommercialTerms proposed)
    {
        // The validity date is not part of the terms (D-116 item 2); the same date on both sides isolates the terms comparison.
        var anyDate = DateOnly.MinValue;
        return ProformaChangeClassifier.Classify(current, anyDate, proposed, anyDate).RequiresNewRevision;
    }

    private static ProformaCommercialTerms Copy(ProformaCommercialTerms terms) =>
        terms with { Lines = ImmutableArray.CreateRange(terms.Lines) };

    private static ProformaIssue ValidateHeader(
        Guid id,
        Guid tenantId,
        Guid companyId,
        Guid importCaseId,
        string? number,
        Guid sellerPartyId,
        int maxItemsPerProforma,
        out TradeDocumentNumber? documentNumber)
    {
        documentNumber = null;
        if (id == Guid.Empty)
        {
            return ProformaIssue.IdMissing;
        }

        if (tenantId == Guid.Empty)
        {
            return ProformaIssue.TenantMissing;
        }

        if (companyId == Guid.Empty)
        {
            return ProformaIssue.CompanyMissing;
        }

        if (importCaseId == Guid.Empty)
        {
            return ProformaIssue.ImportCaseMissing;
        }

        if (!TradeDocumentNumber.TryCreate(number, out documentNumber, out var error))
        {
            return error switch
            {
                TradeDocumentNumberError.Missing => ProformaIssue.NumberMissing,
                TradeDocumentNumberError.TooLong => ProformaIssue.NumberTooLong,
                _ => ProformaIssue.NumberInvalid,
            };
        }

        if (sellerPartyId == Guid.Empty)
        {
            return ProformaIssue.SellerMissing;
        }

        return maxItemsPerProforma < 1 ? ProformaIssue.ItemCapInvalid : ProformaIssue.None;
    }

    private static ProformaIssue ValidateActor(Guid actorUserId, DateTime atUtc) =>
        actorUserId == Guid.Empty ? ProformaIssue.ActorMissing
        : atUtc.Kind != DateTimeKind.Utc ? ProformaIssue.TimeNotUtc
        : ProformaIssue.None;

    private static ProformaIssue ValidateTerms(ProformaCommercialTerms? terms, CompanyIncotermPolicy? incotermPolicy, int maxItems)
    {
        if (incotermPolicy is null)
        {
            return ProformaIssue.IncotermPolicyMissing;
        }

        if (terms is null || terms.PaymentPlan is null || terms.Lines is null)
        {
            return ProformaIssue.TermsMissing;
        }

        if (!TradeReferenceData.TryFindCurrency(terms.CurrencyCode, out var currency) || currency.Code != terms.CurrencyCode)
        {
            return ProformaIssue.CurrencyUnknown;
        }

        if (!string.Equals(terms.PaymentPlan.CurrencyCode, terms.CurrencyCode, StringComparison.Ordinal))
        {
            return ProformaIssue.PaymentPlanCurrencyMismatch;
        }

        if (terms.IncotermCode is not null && !incotermPolicy.IsAllowed(terms.IncotermCode))
        {
            return ProformaIssue.IncotermNotAllowed;
        }

        if (terms.Lines.Count == 0)
        {
            return ProformaIssue.LinesMissing;
        }

        if (terms.Lines.Count > maxItems)
        {
            return ProformaIssue.TooManyLines;
        }

        foreach (var line in terms.Lines)
        {
            var lineIssue = line is null || line.Quantity is null ? ProformaIssue.LineMissing
                : string.IsNullOrWhiteSpace(line.ProductName) ? ProformaIssue.LineProductNameMissing
                : line.ProductName.Length > MaxProductNameLength ? ProformaIssue.LineProductNameTooLong
                : line.HsCode is { Length: > MaxHsCodeLength } ? ProformaIssue.LineHsCodeTooLong
                : line.UnitPrice <= 0 ? ProformaIssue.LineUnitPriceNotPositive
                : ProformaIssue.None;
            if (lineIssue != ProformaIssue.None)
            {
                return lineIssue;
            }
        }

        return ProformaIssue.None;
    }
}
