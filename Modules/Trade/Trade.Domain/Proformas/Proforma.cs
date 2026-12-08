using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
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

    /// <summary>A Revision identity is required so an order registration can reference the exact Revision later (P-5).</summary>
    RevisionIdMissing,

    /// <summary>The validity date is the date of the Revision; a default date is not a date.</summary>
    ValidUntilInvalid,

    /// <summary>The current Revision is already finalized: it is immutable and cannot be edited or finalized again (A-3).</summary>
    RevisionAlreadyFinalized,

    /// <summary>A new Revision needs a finalized current Revision; a Draft is completed first (A-3).</summary>
    RevisionNotFinalized,

    /// <summary>The stored Revisions are not reproducible (wrong order, missing identity, unreproducible terms).</summary>
    RevisionsIncoherent,

    /// <summary>A change of the validity date of a Draft needs its reason, so it stays traceable (A-2).</summary>
    ValidityReasonMissing,
}

/// <summary>
/// The lifecycle of a Proforma (owner decision A-3): a freshly created Proforma (and every Revision made after a
/// finalized one) is <see cref="Draft"/> and its current Revision may still be edited in place; finalizing the
/// current Revision makes it immutable, and from then on every change of the effective commercial information
/// (including the validity date, A-1/A-2) creates the next Revision. There is deliberately no other status: the
/// remaining lifecycle vocabulary (N-1) is still an open decision and is not invented here.
/// </summary>
public enum ProformaStatus
{
    Draft = 1,
    Finalized = 2,
}

/// <summary>
/// One immutable Revision of a Proforma: its identity, number, commercial terms, validity date, why it was made,
/// by whom and when, and when it was finalized. A Draft Revision (the current one, before
/// <see cref="Proforma.FinalizeRevision"/>) may still be edited in place through
/// <see cref="Proforma.UpdateDraftRevision"/>; a finalized Revision is never changed again (D-116 item 3, A-3).
/// </summary>
public sealed record ProformaRevision
{
    internal ProformaRevision(
        Guid id,
        int revisionNumber,
        DateOnly validUntil,
        ProformaCommercialTerms terms,
        string? reason,
        Guid createdByUserId,
        DateTime createdAtUtc)
    {
        Id = id;
        RevisionNumber = revisionNumber;
        ValidUntil = validUntil;
        Terms = terms;
        Reason = reason;
        CreatedByUserId = createdByUserId;
        CreatedAtUtc = createdAtUtc;
    }

    /// <summary>Stable identity of this exact Revision; the order registration links to it (P-5).</summary>
    public Guid Id { get; }

    /// <summary>1 for the first issue, then 2, 3, … in order.</summary>
    public int RevisionNumber { get; }

    /// <summary>The validity date stored on this Revision (A-1); the current Revision supplies the effective date.</summary>
    public DateOnly ValidUntil { get; internal set; }

    /// <summary>A private copy of the terms; the lines cannot be changed through the caller's original list.</summary>
    public ProformaCommercialTerms Terms { get; internal set; }

    /// <summary>Why the commercial terms changed; empty only for Revision 1 and for a Draft validity change.</summary>
    public string? Reason { get; }

    public Guid CreatedByUserId { get; }

    public DateTime CreatedAtUtc { get; }

    /// <summary>Whether this Revision is finalized and therefore immutable (A-3).</summary>
    public bool IsFinalized { get; internal set; }

    public Guid? FinalizedByUserId { get; internal set; }

    public DateTime? FinalizedAtUtc { get; internal set; }
}

/// <summary>
/// One change of the validity date of a Draft Revision (A-2): the Revision stays the same, so the earlier date,
/// who changed it, when and why live here. Entries are only ever added.
/// </summary>
public sealed record ProformaDraftValidityChange(
    Guid Id,
    Guid RevisionId,
    DateOnly PreviousValidUntil,
    DateOnly NewValidUntil,
    string Reason,
    Guid ChangedByUserId,
    DateTime ChangedAtUtc,
    int Sequence);

/// <summary>
/// The stored shape of one Revision, as read by the store: the already-rebuilt terms and the audit facts. The
/// store rebuilds <see cref="ProformaCommercialTerms"/> (payment plan and quantity snapshots) from its rows and
/// hands it here, so the aggregate never has to know a schema.
/// </summary>
public sealed record ProformaRevisionSeed(
    Guid Id,
    int RevisionNumber,
    DateOnly ValidUntil,
    ProformaCommercialTerms Terms,
    string? Reason,
    Guid CreatedByUserId,
    DateTime CreatedAtUtc,
    bool IsFinalized,
    Guid? FinalizedByUserId,
    DateTime? FinalizedAtUtc);

/// <summary>
/// A Proforma and its Revisions (S3-3; D-104, D-116 items 1 and 3, D-123 items 6, 7 and 8; N-4 option 1):
/// <list type="bullet">
/// <item>it belongs to exactly one <see cref="ImportCase" /> of the same tenant and company, and that link never changes;</item>
/// <item>the seller is a Party of the same tenant and company and part of the Proforma's identity: a new seller is a new
/// Proforma in the same case (D-123 item 6);</item>
/// <item>every change of the effective commercial information (<see cref="ProformaCommercialTerms.HasSameTermsAs" /> or the
/// validity date, A-1/A-2) after the current Revision was finalized is a new immutable Revision with a reason; earlier
/// Revisions are kept unchanged and are never updated or deleted (A-3);</item>
/// <item>while the Proforma is <see cref="ProformaStatus.Draft"/>, its current Revision is edited in place (A-3);</item>
/// <item>each Revision has one currency for its lines and payment plan, an Incoterm from the company's allowed list, and a
/// line count within the item cap; lines may carry different HS codes.</item>
/// </list>
/// Uniqueness of the number inside the company is the store's job. The link to an order registration (P-5) is the
/// order-registration slice's job; this aggregate only gives every Revision a stable identity.
/// </summary>
public sealed class Proforma
{
    public const int MaxReasonLength = 500;
    public const int MaxProductNameLength = 200;
    public const int MaxHsCodeLength = 16;

    private readonly List<ProformaRevision> revisions = [];
    private readonly List<ProformaDraftValidityChange> validityChanges = [];

    private Proforma(
        Guid id,
        Guid tenantId,
        Guid companyId,
        Guid importCaseId,
        TradeDocumentNumber number,
        Guid sellerPartyId,
        int maxItemsPerProforma,
        Guid createdByUserId,
        DateTime createdAtUtc)
    {
        Id = id;
        TenantId = tenantId;
        CompanyId = companyId;
        ImportCaseId = importCaseId;
        Number = number;
        SellerPartyId = sellerPartyId;
        MaxItemsPerProforma = maxItemsPerProforma;
        CreatedByUserId = createdByUserId;
        CreatedAtUtc = createdAtUtc;
    }

    public Guid Id { get; }

    public Guid TenantId { get; }

    public Guid CompanyId { get; }

    public Guid ImportCaseId { get; }

    public TradeDocumentNumber Number { get; }

    public Guid SellerPartyId { get; }

    /// <summary>The per-Proforma item cap of the case's recorded profile version (D-086 item 1).</summary>
    public int MaxItemsPerProforma { get; }

    /// <summary>Whether the current Revision is still editable in place (A-3).</summary>
    public ProformaStatus Status { get; private set; }

    public Guid CreatedByUserId { get; }

    public DateTime CreatedAtUtc { get; }

    public Guid? UpdatedByUserId { get; private set; }

    public DateTime? UpdatedAtUtc { get; private set; }

    /// <summary>Every Revision in order; the last one is current.</summary>
    public IReadOnlyList<ProformaRevision> Revisions => revisions.AsReadOnly();

    public ProformaRevision CurrentRevision => revisions[^1];

    /// <summary>Every validity-date change made while a Revision was a Draft, oldest first.</summary>
    public IReadOnlyList<ProformaDraftValidityChange> ValidityChanges => validityChanges.AsReadOnly();

    /// <summary>
    /// Fail-closed lookup of the current Revision: a valid aggregate always has one, but a caller that received an
    /// aggregate from another boundary must not assume it. Used by the OrderRegistration link (P-5).
    /// </summary>
    public bool TryGetCurrentRevision([NotNullWhen(true)] out ProformaRevision? revision)
    {
        if (revisions.Count == 0)
        {
            revision = null;
            return false;
        }

        revision = revisions[^1];
        return true;
    }

    /// <summary>The effective validity date: the one stored on the current Revision (A-1).</summary>
    public DateOnly CurrentValidUntil => CurrentRevision.ValidUntil;

    /// <summary>
    /// Creates a Proforma with Revision 1 in <see cref="ProformaStatus.Draft"/>. <paramref name="tenantId" /> and
    /// <paramref name="companyId" /> come from the validated server-side context; the case and the seller must belong
    /// to exactly that tenant and company. <paramref name="revisionId" /> is the stable identity of Revision 1 (P-5).
    /// </summary>
    public static bool TryCreate(
        Guid id,
        Guid tenantId,
        Guid companyId,
        ImportCase? importCase,
        string? number,
        ProformaSeller? seller,
        Guid revisionId,
        DateOnly validUntil,
        ProformaCommercialTerms? terms,
        IIncotermAllowList? incotermPolicy,
        int maxItemsPerProforma,
        Guid createdByUserId,
        DateTime createdAtUtc,
        out Proforma? proforma,
        out ProformaIssue issue)
    {
        proforma = null;
        // A conditional expression's `out var` is not definitely assigned on both branches, so the missing case is
        // an early return and the header is validated once the case is known to exist.
        if (importCase is null)
        {
            issue = ProformaIssue.ImportCaseMissing;
            return false;
        }

        issue = ValidateHeader(id, tenantId, companyId, importCase, number, seller, maxItemsPerProforma, out var documentNumber);
        if (issue == ProformaIssue.None && seller is null)
        {
            issue = ProformaIssue.SellerMissing;
        }

        if (issue == ProformaIssue.None)
        {
            issue = ValidateRevisionIdentity(revisionId, validUntil);
        }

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

        var created = new Proforma(
            id, tenantId, companyId, importCase!.Id, documentNumber!, seller!.PartyId, maxItemsPerProforma,
            createdByUserId, createdAtUtc)
        {
            Status = ProformaStatus.Draft,
        };
        created.revisions.Add(new ProformaRevision(
            revisionId, 1, validUntil, Copy(terms!), null, createdByUserId, createdAtUtc));
        proforma = created;
        return true;
    }

    /// <summary>
    /// Records changed effective commercial information as the next Revision (A-2/A-3). The current Revision must be
    /// finalized; equal terms and the same validity date are refused, not stored again. The new Revision is a Draft.
    /// </summary>
    public ProformaIssue CreateRevision(
        ProformaCommercialTerms? terms,
        DateOnly validUntil,
        IIncotermAllowList? incotermPolicy,
        string? reason,
        Guid createdByUserId,
        DateTime createdAtUtc)
    {
        var issue = ValidateActor(createdByUserId, createdAtUtc);
        if (issue == ProformaIssue.None)
        {
            issue = ValidateRevisionIdentity(Guid.NewGuid(), validUntil);
        }

        if (issue == ProformaIssue.None)
        {
            issue = Status == ProformaStatus.Draft
                ? ProformaIssue.RevisionNotFinalized
                : ProformaIssue.None;
        }

        var trimmed = reason?.Trim();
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

        if (issue == ProformaIssue.None && CurrentRevision.Terms.HasSameTermsAs(terms!)
            && CurrentRevision.ValidUntil == validUntil)
        {
            issue = ProformaIssue.NoCommercialChange;
        }

        if (issue != ProformaIssue.None)
        {
            return issue;
        }

        revisions.Add(new ProformaRevision(
            Guid.NewGuid(), revisions.Count + 1, validUntil, Copy(terms!), trimmed, createdByUserId, createdAtUtc));
        Status = ProformaStatus.Draft;
        UpdatedByUserId = createdByUserId;
        UpdatedAtUtc = createdAtUtc;
        return ProformaIssue.None;
    }

    /// <summary>
    /// Edits the current Revision in place while the Proforma is a Draft (A-3). No new Revision is created. A change
    /// of the validity date needs a reason and is added to <see cref="ValidityChanges" /> (A-2); other edits need
    /// none and are recorded in the root audit fields. A finalized Revision is refused.
    /// </summary>
    public ProformaIssue UpdateDraftRevision(
        ProformaCommercialTerms? terms,
        DateOnly validUntil,
        IIncotermAllowList? incotermPolicy,
        Guid updatedByUserId,
        DateTime updatedAtUtc,
        string? validityReason = null)
    {
        var issue = ValidateActor(updatedByUserId, updatedAtUtc);
        if (issue == ProformaIssue.None)
        {
            issue = ValidateRevisionIdentity(Guid.NewGuid(), validUntil);
        }

        if (issue == ProformaIssue.None)
        {
            issue = Status == ProformaStatus.Finalized
                ? ProformaIssue.RevisionAlreadyFinalized
                : ProformaIssue.None;
        }

        if (issue == ProformaIssue.None)
        {
            issue = ValidateTerms(terms, incotermPolicy, MaxItemsPerProforma);
        }

        if (issue != ProformaIssue.None)
        {
            return issue;
        }

        var current = CurrentRevision;
        var dateChanged = current.ValidUntil != validUntil;
        var trimmed = validityReason?.Trim() ?? string.Empty;
        if (dateChanged && trimmed.Length is 0 or > MaxReasonLength)
        {
            return trimmed.Length == 0 ? ProformaIssue.ValidityReasonMissing : ProformaIssue.ReasonTooLong;
        }

        if (dateChanged)
        {
            validityChanges.Add(new ProformaDraftValidityChange(
                Guid.NewGuid(), current.Id, current.ValidUntil, validUntil, trimmed, updatedByUserId, updatedAtUtc,
                // The write order inside this Proforma; two writers of one version cannot both be saved.
                validityChanges.Count == 0 ? 1 : validityChanges[^1].Sequence + 1));
        }

        current.Terms = Copy(terms!);
        current.ValidUntil = validUntil;
        UpdatedByUserId = updatedByUserId;
        UpdatedAtUtc = updatedAtUtc;
        return ProformaIssue.None;
    }

    /// <summary>
    /// Finalizes the current Revision (A-3): from now on it is immutable and every change creates the next Revision.
    /// The Proforma itself becomes <see cref="ProformaStatus.Finalized"/>.
    /// </summary>
    public ProformaIssue FinalizeRevision(Guid finalizedByUserId, DateTime finalizedAtUtc)
    {
        var issue = ValidateActor(finalizedByUserId, finalizedAtUtc);
        if (issue == ProformaIssue.None)
        {
            issue = Status == ProformaStatus.Finalized
                ? ProformaIssue.RevisionAlreadyFinalized
                : ProformaIssue.None;
        }

        if (issue != ProformaIssue.None)
        {
            return issue;
        }

        var current = CurrentRevision;
        current.IsFinalized = true;
        current.FinalizedByUserId = finalizedByUserId;
        current.FinalizedAtUtc = finalizedAtUtc;
        Status = ProformaStatus.Finalized;
        UpdatedByUserId = finalizedByUserId;
        UpdatedAtUtc = finalizedAtUtc;
        return ProformaIssue.None;
    }

    /// <summary>
    /// Rebuilds a stored Proforma. The Revisions must be in order, numbered 1..n, carry a stable identity and be
    /// reproducible; a finalized Revision that is not the last one is the normal history, while the last one may be
    /// a Draft. Anything else is refused (fail closed).
    /// </summary>
    public static bool TryRehydrate(
        Guid id,
        Guid tenantId,
        Guid companyId,
        Guid importCaseId,
        string numberDisplay,
        Guid sellerPartyId,
        int maxItemsPerProforma,
        ProformaStatus status,
        Guid createdByUserId,
        DateTime createdAtUtc,
        Guid? updatedByUserId,
        DateTime? updatedAtUtc,
        IReadOnlyList<ProformaRevisionSeed> revisions,
        out Proforma? proforma,
        out ProformaIssue issue,
        IReadOnlyList<ProformaDraftValidityChange>? storedValidityChanges = null)
    {
        proforma = null;
        issue = ValidateHeader(id, tenantId, companyId, null, numberDisplay, null, maxItemsPerProforma, out var documentNumber);
        if (issue == ProformaIssue.None)
        {
            issue = ValidateActor(createdByUserId, createdAtUtc);
        }

        if (issue == ProformaIssue.None)
        {
            issue = ValidateSeeds(revisions);
        }

        // The root status is derived state: it must say what the current Revision says.
        if (issue == ProformaIssue.None &&
            status != (revisions[^1].IsFinalized ? ProformaStatus.Finalized : ProformaStatus.Draft))
        {
            issue = ProformaIssue.RevisionsIncoherent;
        }

        if (issue != ProformaIssue.None)
        {
            return false;
        }

        var restored = new Proforma(
            id, tenantId, companyId, importCaseId, documentNumber!, sellerPartyId, maxItemsPerProforma,
            createdByUserId, createdAtUtc)
        {
            Status = status,
            UpdatedByUserId = updatedByUserId,
            UpdatedAtUtc = updatedAtUtc,
        };
        foreach (var seed in revisions)
        {
            restored.revisions.Add(new ProformaRevision(
                seed.Id, seed.RevisionNumber, seed.ValidUntil, Copy(seed.Terms), seed.Reason,
                seed.CreatedByUserId, seed.CreatedAtUtc)
            {
                IsFinalized = seed.IsFinalized,
                FinalizedByUserId = seed.FinalizedByUserId,
                FinalizedAtUtc = seed.FinalizedAtUtc,
            });
        }

        // The order of the history is one counter over the whole Proforma; a damaged one is refused, not guessed.
        var previousSequence = 0;
        foreach (var change in storedValidityChanges ?? [])
        {
            if (change.Sequence <= previousSequence)
            {
                issue = ProformaIssue.RevisionsIncoherent;
                return false;
            }

            previousSequence = change.Sequence;
            restored.validityChanges.Add(change);
        }

        proforma = restored;
        return true;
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

        if (importCase is not null)
        {
            if (importCase.TenantId != tenantId || importCase.CompanyId != companyId)
            {
                return ProformaIssue.ImportCaseFromAnotherCompany;
            }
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

        if (seller is not null)
        {
            if (seller.TenantId != tenantId || seller.CompanyId != companyId)
            {
                return ProformaIssue.SellerFromAnotherCompany;
            }
        }

        return maxItemsPerProforma < 1 ? ProformaIssue.ItemCapInvalid : ProformaIssue.None;
    }

    private static ProformaIssue ValidateRevisionIdentity(Guid revisionId, DateOnly validUntil) =>
        revisionId == Guid.Empty ? ProformaIssue.RevisionIdMissing
        : validUntil == default ? ProformaIssue.ValidUntilInvalid
        : ProformaIssue.None;

    private static ProformaIssue ValidateSeeds(IReadOnlyList<ProformaRevisionSeed> revisions)
    {
        if (revisions.Count == 0)
        {
            return ProformaIssue.RevisionsIncoherent;
        }

        for (var i = 0; i < revisions.Count; i++)
        {
            var seed = revisions[i];
            if (seed.Id == Guid.Empty || seed.RevisionNumber != i + 1 || seed.ValidUntil == default
                || seed.Terms?.Lines is not { Count: > 0 })
            {
                return ProformaIssue.RevisionsIncoherent;
            }

            if (seed.IsFinalized && (seed.FinalizedByUserId is null || seed.FinalizedAtUtc is null))
            {
                return ProformaIssue.RevisionsIncoherent;
            }

            if (!seed.IsFinalized && (seed.FinalizedByUserId is not null || seed.FinalizedAtUtc is not null))
            {
                return ProformaIssue.RevisionsIncoherent;
            }

            // Only the last Revision may be a Draft; every earlier one was finalized before the next was created.
            if (!seed.IsFinalized && i != revisions.Count - 1)
            {
                return ProformaIssue.RevisionsIncoherent;
            }
        }

        return ProformaIssue.None;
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
                : line.ProductName!.Length > MaxProductNameLength ? ProformaIssue.LineProductNameTooLong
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
