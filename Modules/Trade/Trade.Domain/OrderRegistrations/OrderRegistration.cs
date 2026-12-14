using Faranou.Modules.Trade.Domain.Common;
using Faranou.Modules.Trade.Domain.ImportCases;
using Faranou.Modules.Trade.Domain.Proformas;

namespace Faranou.Modules.Trade.Domain.OrderRegistrations;

/// <summary>Machine-readable reason an OrderRegistration operation was refused. Never carries the rejected value.</summary>
public enum OrderRegistrationIssue
{
    None = 0,
    IdMissing,
    TenantMissing,
    CompanyMissing,
    ImportCaseMissing,
    ProformaMissing,

    /// <summary>The Proforma has no Revision to link to (the aggregate always has one; fail closed if it does not).</summary>
    ProformaRevisionMissing,

    /// <summary>The ImportCase belongs to another tenant or company than the registration (D-087, D-119).</summary>
    ImportCaseFromAnotherCompany,

    /// <summary>The Proforma belongs to another tenant or company than the registration (D-087, D-119).</summary>
    ProformaFromAnotherCompany,

    /// <summary>The Proforma belongs to another ImportCase than the one the registration is made for.</summary>
    ProformaNotInImportCase,

    /// <summary>The ledger (existing registrations and used numbers) was not supplied: fail closed, never guess.</summary>
    LedgerMissing,

    NumberMissing,
    NumberTooLong,
    NumberInvalid,

    /// <summary>The Proforma already has a registration, cancelled or not (D-104: one-to-one).</summary>
    ProformaAlreadyRegistered,

    /// <summary>The number was used by an active or a cancelled registration of the company; a number is never reused.</summary>
    NumberAlreadyUsed,

    ActorMissing,
    TimeNotUtc,

    /// <summary>The Proforma has expired and no second approval was supplied (D-123 item 3).</summary>
    ExpiredProformaRequiresSecondApproval,

    /// <summary>The approval was given for another user's request (or the requester is missing).</summary>
    ApprovalRequesterMismatch,

    /// <summary>The Proforma has expired and no reason was recorded (D-123 item 3).</summary>
    ExpiredProformaReasonMissing,

    ExpiredProformaReasonTooLong,
    ReasonMissing,
    ReasonTooLong,
    SummaryMissing,
    SummaryTooLong,

    /// <summary>A cancelled registration is final: it cannot be amended or cancelled again.</summary>
    RegistrationCancelled,

    /// <summary>The case already holds a cancelled registration: the re-registration goes to a new ImportCase (D-080 P-1).</summary>
    CaseHasCancelledRegistration,

    /// <summary>No registration to replace was supplied; a replacement never degrades into an ordinary registration.</summary>
    ReplacedRegistrationMissing,

    /// <summary>The registration to replace belongs to another tenant or company.</summary>
    ReplacedRegistrationFromAnotherCompany,

    /// <summary>Only a cancelled registration can be replaced (D-080 P-1).</summary>
    ReplacedRegistrationNotCancelled,

    /// <summary>The ImportCase is not the replacement (<c>ReplacesImportCaseId</c>) of the replaced registration's case.</summary>
    ImportCaseDoesNotReplaceTheRegistrationsCase,

    /// <summary>The cap of current order registrations of the case is unknown (fail closed).</summary>
    CurrentRegistrationCapUnavailable,

    /// <summary>The registrations of the case were not supplied or a list entry is missing (fail closed).</summary>
    CaseRegistrationsUnavailable,

    /// <summary>A supplied registration belongs to another tenant or company than the case.</summary>
    CaseRegistrationFromAnotherCompany,

    /// <summary>A supplied registration belongs to another ImportCase.</summary>
    CaseRegistrationOfAnotherCase,

    /// <summary>The case already has the maximum number of current order registrations (D-086 item 4.1).</summary>
    CurrentRegistrationCapReached,

    /// <summary>The current Revision is still a Draft, so it can change and cannot be the immutable basis (D-139 A-3, P-5).</summary>
    ProformaRevisionNotFinalized,
}

/// <summary>What the store knows about registrations of one company. Supplied by the caller from the validated server-side store.</summary>
public interface IOrderRegistrationLedger
{
    /// <summary>True when any registration, cancelled included, already exists for the Proforma (D-104).</summary>
    bool HasRegistrationForProforma(Guid proformaId);

    /// <summary>True when the number belongs to any registration of the company, cancelled included.</summary>
    bool IsNumberUsed(TradeDocumentNumber number);
}

public enum OrderRegistrationStatus
{
    Registered = 1,
    Cancelled = 2,
}

/// <summary>An append-only history entry for an amendment. The registration number never changes.</summary>
public sealed record OrderRegistrationAmendment
{
    internal OrderRegistrationAmendment(int amendmentNumber, string summary, string reason, Guid amendedByUserId, DateTime amendedAtUtc)
    {
        AmendmentNumber = amendmentNumber;
        Summary = summary;
        Reason = reason;
        AmendedByUserId = amendedByUserId;
        AmendedAtUtc = amendedAtUtc;
    }

    public int AmendmentNumber { get; }

    public string Summary { get; }

    public string Reason { get; }

    public Guid AmendedByUserId { get; }

    public DateTime AmendedAtUtc { get; }
}

/// <summary>
/// An order registration made from one Proforma of one ImportCase (S3-4; D-086, D-104, D-123 item 3; schema-free, N-4 option 1):
/// <list type="bullet">
/// <item>one-to-one with its Proforma, checked against the supplied <see cref="IOrderRegistrationLedger" />;</item>
/// <item>linked to the exact, finalized (immutable) <see cref="ProformaRevision" /> that was the basis of the registration
/// (<see cref="BasedOnProformaRevisionId" />, P-5): the link is set once and never moved;</item>
/// <item>TenantId and CompanyId of the registration, the ImportCase and the Proforma must be equal; the Proforma must belong to the case;</item>
/// <item>an expired Proforma is usable only with a <see cref="TradeSecondApproval" /> for this requester and a reason
/// (<see cref="ProformaOrderRegistrationEligibility" />);</item>
/// <item>registering is refused when the case already has its maximum of current registrations
/// (<see cref="ImportCaseCurrentOrderRegistrationCap" />, fail closed), and otherwise locks the case items
/// (<see cref="ImportCase.LockItemsForOrderRegistration" />; the first lock is kept);</item>
/// <item>an amendment keeps the number and appends to the history; a cancellation is final and its number is never reusable
/// (the ledger counts cancelled numbers as used).</item>
/// </list>
/// Approval thresholds (OD-010), the amendable fields, whether a cancellation frees the Proforma or unlocks the items, and
/// the status lifecycle beyond Registered and Cancelled are not decided and are not modelled. Uniqueness is enforced by the
/// store; the ledger makes the rule explicit and testable.
/// </summary>
public sealed class OrderRegistration
{
    public const int MaxReasonLength = 500;
    public const int MaxSummaryLength = 1000;

    private readonly List<OrderRegistrationAmendment> amendments = [];

    private OrderRegistration(
        Guid id, Guid tenantId, Guid companyId, Guid importCaseId, Guid proformaId, Guid basedOnProformaRevisionId,
        TradeDocumentNumber number, Guid? replacesOrderRegistrationId,
        ProformaOrderRegistrationBasis basis, TradeSecondApproval? approval, string? expiredReason, Guid registeredByUserId, DateTime registeredAtUtc)
    {
        Id = id;
        TenantId = tenantId;
        CompanyId = companyId;
        ImportCaseId = importCaseId;
        ProformaId = proformaId;
        BasedOnProformaRevisionId = basedOnProformaRevisionId;
        Number = number;
        ReplacesOrderRegistrationId = replacesOrderRegistrationId;
        Basis = basis;
        ExpiredProformaApprovedByUserId = approval?.ApprovedByUserId;
        ExpiredProformaReason = expiredReason;
        RegisteredByUserId = registeredByUserId;
        RegisteredAtUtc = registeredAtUtc;
        Status = OrderRegistrationStatus.Registered;
    }

    public Guid Id { get; }

    public Guid TenantId { get; }

    public Guid CompanyId { get; }

    public Guid ImportCaseId { get; }

    public Guid ProformaId { get; }

    /// <summary>
    /// The exact <see cref="ProformaRevision" /> this registration was based on (P-5). Set once at creation and never
    /// changed: a later Revision of the same Proforma does not move the link, and a Proforma is never re-based.
    /// </summary>
    public Guid BasedOnProformaRevisionId { get; }

    public TradeDocumentNumber Number { get; }

    /// <summary>The cancelled registration this one replaces (D-080 P-1); <see langword="null" /> for an ordinary registration.</summary>
    public Guid? ReplacesOrderRegistrationId { get; }

    public ProformaOrderRegistrationBasis Basis { get; }

    public Guid? ExpiredProformaApprovedByUserId { get; }

    public string? ExpiredProformaReason { get; }

    public Guid RegisteredByUserId { get; }

    public DateTime RegisteredAtUtc { get; }

    public OrderRegistrationStatus Status { get; private set; }

    public string? CancellationReason { get; private set; }

    public Guid? CancelledByUserId { get; private set; }

    public DateTime? CancelledAtUtc { get; private set; }

    public IReadOnlyList<OrderRegistrationAmendment> Amendments => amendments.AsReadOnly();

    /// <summary>
    /// Registers an order and locks the items of <paramref name="importCase" />. The lock is applied only after every check
    /// passed; the caller must store the registration and the case in one transaction.
    /// </summary>
    /// <param name="maxCurrentOrderRegistrationsPerCase">The cap from the case's recorded profile version; <see langword="null" /> fails closed.</param>
    /// <param name="registrationsOfCase">Every registration of the case, cancelled included (see <see cref="ImportCaseCurrentOrderRegistrationCap" />).</param>
    public static bool TryCreate(
        Guid id,
        Guid tenantId,
        Guid companyId,
        ImportCase? importCase,
        Proforma? proforma,
        string? number,
        IOrderRegistrationLedger? ledger,
        int? maxCurrentOrderRegistrationsPerCase,
        IEnumerable<OrderRegistration>? registrationsOfCase,
        TradeSecondApproval? expiredProformaApproval,
        string? expiredProformaReason,
        Guid registeredByUserId,
        DateTime registeredAtUtc,
        out OrderRegistration? registration,
        out OrderRegistrationIssue issue)
    {
        return Create(id, tenantId, companyId, importCase, proforma, number, ledger, maxCurrentOrderRegistrationsPerCase, registrationsOfCase, expiredProformaApproval, expiredProformaReason, registeredByUserId, registeredAtUtc, null, out registration, out issue);
    }

    /// <summary>
    /// Registers an order that replaces a cancelled registration of another case (D-080 item 7 and P-1: after a cancellation
    /// the re-registration is a new, independent record with a new number in a new ImportCase that replaces the old one;
    /// <see cref="ReplacesOrderRegistrationId" /> points to the cancelled record, which stays unchanged). The same rules as
    /// <see cref="TryCreate" /> apply, plus: the replaced registration is cancelled and of the same tenant and company, the case
    /// is the replacement of the replaced registration's case, and the number differs from the replaced one.
    /// </summary>
    public static bool TryCreateReplacement(
        OrderRegistration? replaced,
        Guid id,
        Guid tenantId,
        Guid companyId,
        ImportCase? importCase,
        Proforma? proforma,
        string? number,
        IOrderRegistrationLedger? ledger,
        int? maxCurrentOrderRegistrationsPerCase,
        IEnumerable<OrderRegistration>? registrationsOfCase,
        TradeSecondApproval? expiredProformaApproval,
        string? expiredProformaReason,
        Guid registeredByUserId,
        DateTime registeredAtUtc,
        out OrderRegistration? registration,
        out OrderRegistrationIssue issue)
    {
        if (replaced is null)
        {
            registration = null;
            issue = OrderRegistrationIssue.ReplacedRegistrationMissing;
            return false;
        }

        return Create(id, tenantId, companyId, importCase, proforma, number, ledger, maxCurrentOrderRegistrationsPerCase, registrationsOfCase, expiredProformaApproval, expiredProformaReason, registeredByUserId, registeredAtUtc, replaced, out registration, out issue);
    }

    private static bool Create(
        Guid id,
        Guid tenantId,
        Guid companyId,
        ImportCase? importCase,
        Proforma? proforma,
        string? number,
        IOrderRegistrationLedger? ledger,
        int? maxCurrentOrderRegistrationsPerCase,
        IEnumerable<OrderRegistration>? registrationsOfCase,
        TradeSecondApproval? expiredProformaApproval,
        string? expiredProformaReason,
        Guid registeredByUserId,
        DateTime registeredAtUtc,
        OrderRegistration? replaced,
        out OrderRegistration? registration,
        out OrderRegistrationIssue issue)
    {
        registration = null;
        issue = ValidateHeader(id, tenantId, companyId, importCase, proforma, ledger, number, out var documentNumber);
        if (issue == OrderRegistrationIssue.None && replaced is not null)
        {
            issue = ValidateReplacement(replaced, tenantId, companyId, importCase!, documentNumber!);
        }

        if (issue == OrderRegistrationIssue.None)
        {
            issue = registeredByUserId == Guid.Empty ? OrderRegistrationIssue.ActorMissing
                : registeredAtUtc.Kind != DateTimeKind.Utc ? OrderRegistrationIssue.TimeNotUtc
                : OrderRegistrationIssue.None;
        }

        // The validity date and the linked identifier come from the same current Revision (A-1, P-5), never from a caller.
        ProformaRevision? currentRevision = null;
        if (issue == OrderRegistrationIssue.None && !proforma!.TryGetCurrentRevision(out currentRevision))
        {
            issue = OrderRegistrationIssue.ProformaRevisionMissing;
        }
        else if (issue == OrderRegistrationIssue.None && !currentRevision!.IsFinalized)
        {
            // A Draft is edited in place (A-3): linking to it would let the basis change after the registration.
            issue = OrderRegistrationIssue.ProformaRevisionNotFinalized;
        }

        var reason = expiredProformaReason?.Trim();
        var basis = ProformaOrderRegistrationBasis.None;
        if (issue == OrderRegistrationIssue.None)
        {
            issue = Evaluate(currentRevision!.ValidUntil, registeredAtUtc, registeredByUserId, expiredProformaApproval, reason, out basis);
        }

        if (issue == OrderRegistrationIssue.None)
        {
            var caseRegistrations = registrationsOfCase?.ToList();
            ImportCaseCurrentOrderRegistrationCap.TryAdmitOneMore(importCase, maxCurrentOrderRegistrationsPerCase, caseRegistrations, out var capIssue);
            issue = capIssue switch
            {
                CurrentOrderRegistrationCapIssue.None => OrderRegistrationIssue.None,
                CurrentOrderRegistrationCapIssue.CapUnavailable => OrderRegistrationIssue.CurrentRegistrationCapUnavailable,
                CurrentOrderRegistrationCapIssue.RegistrationsUnavailable => OrderRegistrationIssue.CaseRegistrationsUnavailable,
                CurrentOrderRegistrationCapIssue.RegistrationFromAnotherCompany => OrderRegistrationIssue.CaseRegistrationFromAnotherCompany,
                CurrentOrderRegistrationCapIssue.RegistrationOfAnotherCase => OrderRegistrationIssue.CaseRegistrationOfAnotherCase,
                _ => OrderRegistrationIssue.CurrentRegistrationCapReached,
            };

            // D-080 P-1 (Accepted): a cancelled registration stays in its case for good and a re-registration goes to a new
            // ImportCase. The cap does not count cancelled registrations, so without this check a case with a cancelled
            // registration would take a new one. (Whether a company with a cap above one may do so is open: decision 2 of #833.)
            if (issue == OrderRegistrationIssue.None && caseRegistrations!.Any(existing => existing.Status == OrderRegistrationStatus.Cancelled))
            {
                issue = OrderRegistrationIssue.CaseHasCancelledRegistration;
            }
        }

        if (issue != OrderRegistrationIssue.None)
        {
            return false;
        }

        var created = new OrderRegistration(
            id, tenantId, companyId, importCase!.Id, proforma!.Id, currentRevision!.Id, documentNumber!, replaced?.Id, basis,
            basis == ProformaOrderRegistrationBasis.ExpiredWithSecondApproval ? expiredProformaApproval : null,
            basis == ProformaOrderRegistrationBasis.ExpiredWithSecondApproval ? reason : null,
            registeredByUserId, registeredAtUtc);

        var lockIssue = importCase.LockItemsForOrderRegistration(id, registeredAtUtc);
        if (lockIssue != ImportCaseIssue.None)
        {
            issue = lockIssue == ImportCaseIssue.TimeNotUtc ? OrderRegistrationIssue.TimeNotUtc : OrderRegistrationIssue.IdMissing;
            return false;
        }

        registration = created;
        return true;
    }

    /// <summary>Appends an amendment to the history. The registration number and every earlier entry stay unchanged.</summary>
    public OrderRegistrationIssue Amend(string? summary, string? reason, Guid amendedByUserId, DateTime amendedAtUtc)
    {
        var trimmedSummary = summary?.Trim();
        var trimmedReason = reason?.Trim();
        var issue = Status == OrderRegistrationStatus.Cancelled ? OrderRegistrationIssue.RegistrationCancelled
            : amendedByUserId == Guid.Empty ? OrderRegistrationIssue.ActorMissing
            : amendedAtUtc.Kind != DateTimeKind.Utc ? OrderRegistrationIssue.TimeNotUtc
            : string.IsNullOrEmpty(trimmedSummary) ? OrderRegistrationIssue.SummaryMissing
            : trimmedSummary.Length > MaxSummaryLength ? OrderRegistrationIssue.SummaryTooLong
            : string.IsNullOrEmpty(trimmedReason) ? OrderRegistrationIssue.ReasonMissing
            : trimmedReason.Length > MaxReasonLength ? OrderRegistrationIssue.ReasonTooLong
            : OrderRegistrationIssue.None;
        if (issue != OrderRegistrationIssue.None)
        {
            return issue;
        }

        amendments.Add(new OrderRegistrationAmendment(amendments.Count + 1, trimmedSummary!, trimmedReason!, amendedByUserId, amendedAtUtc));
        return OrderRegistrationIssue.None;
    }

    /// <summary>
    /// Cancels the registration for good. Its number stays reserved (the ledger counts cancelled numbers as used) and the
    /// history is kept. Whether a cancellation frees the Proforma or unlocks the case items is not decided, so neither happens.
    /// </summary>
    public OrderRegistrationIssue Cancel(string? reason, Guid cancelledByUserId, DateTime cancelledAtUtc)
    {
        var trimmed = reason?.Trim();
        var issue = Status == OrderRegistrationStatus.Cancelled ? OrderRegistrationIssue.RegistrationCancelled
            : cancelledByUserId == Guid.Empty ? OrderRegistrationIssue.ActorMissing
            : cancelledAtUtc.Kind != DateTimeKind.Utc ? OrderRegistrationIssue.TimeNotUtc
            : string.IsNullOrEmpty(trimmed) ? OrderRegistrationIssue.ReasonMissing
            : trimmed.Length > MaxReasonLength ? OrderRegistrationIssue.ReasonTooLong
            : OrderRegistrationIssue.None;
        if (issue != OrderRegistrationIssue.None)
        {
            return issue;
        }

        Status = OrderRegistrationStatus.Cancelled;
        CancellationReason = trimmed;
        CancelledByUserId = cancelledByUserId;
        CancelledAtUtc = cancelledAtUtc;
        return OrderRegistrationIssue.None;
    }

    private static OrderRegistrationIssue ValidateReplacement(
        OrderRegistration replaced, Guid tenantId, Guid companyId, ImportCase importCase, TradeDocumentNumber number)
    {
        if (replaced.TenantId != tenantId || replaced.CompanyId != companyId)
        {
            return OrderRegistrationIssue.ReplacedRegistrationFromAnotherCompany;
        }

        if (replaced.Status != OrderRegistrationStatus.Cancelled)
        {
            return OrderRegistrationIssue.ReplacedRegistrationNotCancelled;
        }

        if (importCase.ReplacesImportCaseId != replaced.ImportCaseId)
        {
            return OrderRegistrationIssue.ImportCaseDoesNotReplaceTheRegistrationsCase;
        }

        // The ledger already reserves every used number; this keeps the rule even when the ledger omits the replaced one.
        return number.Equals(replaced.Number) ? OrderRegistrationIssue.NumberAlreadyUsed : OrderRegistrationIssue.None;
    }

    private static OrderRegistrationIssue Evaluate(
        DateOnly validUntil, DateTime utcNow, Guid requester, TradeSecondApproval? approval, string? reason, out ProformaOrderRegistrationBasis basis)
    {
        if (reason is { Length: > MaxReasonLength })
        {
            basis = ProformaOrderRegistrationBasis.None;
            return OrderRegistrationIssue.ExpiredProformaReasonTooLong;
        }

        if (ProformaOrderRegistrationEligibility.TryEvaluate(validUntil, utcNow, requester, approval, reason, out basis, out var eligibility))
        {
            return OrderRegistrationIssue.None;
        }

        return eligibility switch
        {
            ProformaOrderRegistrationIssue.ExpiredRequiresSecondApproval => OrderRegistrationIssue.ExpiredProformaRequiresSecondApproval,
            ProformaOrderRegistrationIssue.ApprovalRequesterMismatch => OrderRegistrationIssue.ApprovalRequesterMismatch,
            _ => OrderRegistrationIssue.ExpiredProformaReasonMissing,
        };
    }

    private static OrderRegistrationIssue ValidateHeader(
        Guid id,
        Guid tenantId,
        Guid companyId,
        ImportCase? importCase,
        Proforma? proforma,
        IOrderRegistrationLedger? ledger,
        string? number,
        out TradeDocumentNumber? documentNumber)
    {
        documentNumber = null;
        if (id == Guid.Empty)
        {
            return OrderRegistrationIssue.IdMissing;
        }

        if (tenantId == Guid.Empty)
        {
            return OrderRegistrationIssue.TenantMissing;
        }

        if (companyId == Guid.Empty)
        {
            return OrderRegistrationIssue.CompanyMissing;
        }

        if (importCase is null)
        {
            return OrderRegistrationIssue.ImportCaseMissing;
        }

        if (proforma is null)
        {
            return OrderRegistrationIssue.ProformaMissing;
        }

        if (importCase.TenantId != tenantId || importCase.CompanyId != companyId)
        {
            return OrderRegistrationIssue.ImportCaseFromAnotherCompany;
        }

        if (proforma.TenantId != tenantId || proforma.CompanyId != companyId)
        {
            return OrderRegistrationIssue.ProformaFromAnotherCompany;
        }

        if (proforma.ImportCaseId != importCase.Id)
        {
            return OrderRegistrationIssue.ProformaNotInImportCase;
        }

        if (ledger is null)
        {
            return OrderRegistrationIssue.LedgerMissing;
        }

        if (!TradeDocumentNumber.TryCreate(number, out documentNumber, out var error))
        {
            return error switch
            {
                TradeDocumentNumberError.Missing => OrderRegistrationIssue.NumberMissing,
                TradeDocumentNumberError.TooLong => OrderRegistrationIssue.NumberTooLong,
                _ => OrderRegistrationIssue.NumberInvalid,
            };
        }

        if (ledger.HasRegistrationForProforma(proforma.Id))
        {
            return OrderRegistrationIssue.ProformaAlreadyRegistered;
        }

        return ledger.IsNumberUsed(documentNumber!) ? OrderRegistrationIssue.NumberAlreadyUsed : OrderRegistrationIssue.None;
    }
}
