using System.Collections.Immutable;
using Faranou.Modules.Trade.Domain.Common;
using Faranou.Modules.Trade.Domain.ImportCases;

namespace Faranou.Modules.Trade.Domain.Proformas;

/// <summary>Machine-readable reason a Proforma operation was refused. Never carries the rejected value.</summary>
public enum ProformaIssue
{
    None = 0,
    IdMissing,
    TenantMissing,
    CompanyMissing,
    ImportCaseMissing,

    /// <summary>The ImportCase belongs to another tenant or company than the Proforma (D-087, D-119).</summary>
    ImportCaseFromAnotherCompany,

    NumberMissing,
    NumberTooLong,
    NumberInvalid,
    SellerMissing,

    /// <summary>The seller Party belongs to another tenant or company than the Proforma (D-119).</summary>
    SellerFromAnotherCompany,

    ItemCapInvalid,
    IncotermPolicyMissing,
    ActorMissing,
    TimeNotUtc,
    TermsMissing,

    /// <summary>
    /// The terms and the payment plan are in different currencies: a Revision has exactly one currency (D-123 item 7).
    /// The payment plan's currency is already a catalog code (it is built only by <c>PaymentPlanCalculator</c>), so an
    /// unknown or non-canonical terms currency also lands here.
    /// </summary>
    PaymentPlanCurrencyMismatch,

    /// <summary>The Incoterm is not in the company's allowed list, which is a subset of ICC Incoterms 2020 (D-123 item 8).</summary>
    IncotermNotAllowed,

    LinesMissing,

    /// <summary>More lines than the per-Proforma item cap of the case's profile version (D-086 item 1, D-116 item 1).</summary>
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
/// <item>it belongs to exactly one <see cref="ImportCase" /> of the same tenant and company, and that link never changes;</item>
/// <item>the seller is a Party of the same tenant and company and part of the Proforma's identity: a new seller is a new
/// Proforma in the same case (D-123 item 6);</item>
/// <item>every change of commercial terms (<see cref="ProformaCommercialTerms.HasSameTermsAs" />, also used by <c>ProformaChangeClassifier</c>) is a new immutable Revision with a
/// reason; earlier Revisions are kept unchanged;</item>
/// <item>each Revision has one currency for its lines and payment plan, an Incoterm from the company's allowed list, and a
/// line count within the item cap; lines may carry different HS codes.</item>
/// </list>
/// Where <c>ValidUntil</c> is stored (A-1), the lifecycle statuses (N-1), the fields that count as commercial terms (A-3)
/// and the link to an order registration (P-5) are not decided and are not modelled here. Uniqueness of the number inside
/// the company is the store's job.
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

    /// <summary>
    /// Creates a Proforma with Revision 1. <paramref name="tenantId" /> and <paramref name="companyId" /> come from the
    /// validated server-side context; the case and the seller must belong to exactly that tenant and company.
    /// </summary>
    public static bool TryCreate(
        Guid id,
        Guid tenantId,
        Guid companyId,
        ImportCase? importCase,
        string? number,
        ProformaSeller? seller,
        ProformaCommercialTerms? terms,
        IIncotermAllowList? incotermPolicy,
        int maxItemsPerProforma,
        Guid createdByUserId,
        DateTime createdAtUtc,
        out Proforma? proforma,
        out ProformaIssue issue)
    {
        proforma = null;
        issue = ValidateHeader(id, tenantId, companyId, importCase, number, seller, maxItemsPerProforma, out var documentNumber);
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

        var created = new Proforma(id, tenantId, companyId, importCase!.Id, documentNumber!, seller!.PartyId, maxItemsPerProforma);
        created.revisions.Add(new ProformaRevision(1, Copy(terms!), null, createdByUserId, createdAtUtc));
        proforma = created;
        return true;
    }

    /// <summary>Records changed commercial terms as the next Revision. Equal terms (<see cref="ProformaCommercialTerms.HasSameTermsAs" />) are refused, not stored again.</summary>
    public ProformaIssue CreateRevision(
        ProformaCommercialTerms? terms,
        IIncotermAllowList? incotermPolicy,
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

        if (issue == ProformaIssue.None && CurrentRevision.Terms.HasSameTermsAs(terms!))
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

    private static ProformaCommercialTerms Copy(ProformaCommercialTerms terms) =>
        terms with { Lines = ImmutableArray.CreateRange(terms.Lines) };

    private static ProformaIssue ValidateHeader(
        Guid id,
        Guid tenantId,
        Guid companyId,
        ImportCase? importCase,
        string? number,
        ProformaSeller? seller,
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

        if (importCase is null)
        {
            return ProformaIssue.ImportCaseMissing;
        }

        if (importCase.TenantId != tenantId || importCase.CompanyId != companyId)
        {
            return ProformaIssue.ImportCaseFromAnotherCompany;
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

        if (seller is null)
        {
            return ProformaIssue.SellerMissing;
        }

        if (seller.TenantId != tenantId || seller.CompanyId != companyId)
        {
            return ProformaIssue.SellerFromAnotherCompany;
        }

        return maxItemsPerProforma < 1 ? ProformaIssue.ItemCapInvalid : ProformaIssue.None;
    }

    private static ProformaIssue ValidateActor(Guid actorUserId, DateTime atUtc) =>
        actorUserId == Guid.Empty ? ProformaIssue.ActorMissing
        : atUtc.Kind != DateTimeKind.Utc ? ProformaIssue.TimeNotUtc
        : ProformaIssue.None;

    private static ProformaIssue ValidateTerms(ProformaCommercialTerms? terms, IIncotermAllowList? incotermPolicy, int maxItems)
    {
        if (incotermPolicy is null)
        {
            return ProformaIssue.IncotermPolicyMissing;
        }

        if (terms is null || terms.PaymentPlan is null || terms.Lines is null)
        {
            return ProformaIssue.TermsMissing;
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
