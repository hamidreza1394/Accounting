namespace Faranou.Modules.Trade.Application.Proformas;

/// <summary>On what basis a Proforma may be used for a new OrderRegistration.</summary>
public enum ProformaOrderRegistrationBasis
{
    None = 0,
    Valid,

    /// <summary>The Proforma had expired; a second person approved its use and a reason was recorded (D-123 item 3).</summary>
    ExpiredWithSecondApproval,
}

/// <summary>Machine-readable reason a Proforma may not be used. Never reflects caller input.</summary>
public enum ProformaOrderRegistrationIssue
{
    None = 0,
    ExpiredRequiresSecondApproval,
    ExpiredReasonMissing,

    /// <summary>The approval was given for another user's request (or the requester is missing), so it does not cover this one.</summary>
    ApprovalRequesterMismatch,
}

/// <summary>
/// The validity rule for creating a new OrderRegistration from a Proforma (D-123 item 3): a valid Proforma is usable;
/// an expired one only with a <see cref="TradeSecondApproval" /> whose requester is the user creating the
/// OrderRegistration (so the approver can never act for themself) and a non-blank reason. Only the validity dimension:
/// the one-to-one rule (D-104), lifecycle state and authorization are checked by their own owners.
/// </summary>
public static class ProformaOrderRegistrationEligibility
{
    /// <param name="requesterUserId">The user creating the OrderRegistration, from the validated server-side session.</param>
    /// <exception cref="ArgumentException"><paramref name="utcNow" /> is not UTC.</exception>
    public static bool TryEvaluate(
        DateOnly validUntil,
        DateTime utcNow,
        Guid requesterUserId,
        TradeSecondApproval? approval,
        string? reason,
        out ProformaOrderRegistrationBasis basis,
        out ProformaOrderRegistrationIssue issue)
    {
        basis = ProformaOrderRegistrationBasis.None;
        issue = ProformaOrderRegistrationIssue.None;

        if (!ProformaValidity.IsExpired(validUntil, utcNow))
        {
            basis = ProformaOrderRegistrationBasis.Valid;
            return true;
        }

        if (approval is null)
        {
            issue = ProformaOrderRegistrationIssue.ExpiredRequiresSecondApproval;
            return false;
        }

        if (requesterUserId == Guid.Empty || approval.RequestedByUserId != requesterUserId)
        {
            issue = ProformaOrderRegistrationIssue.ApprovalRequesterMismatch;
            return false;
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            issue = ProformaOrderRegistrationIssue.ExpiredReasonMissing;
            return false;
        }

        basis = ProformaOrderRegistrationBasis.ExpiredWithSecondApproval;
        return true;
    }
}
