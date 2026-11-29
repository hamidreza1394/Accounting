namespace Faranou.Modules.Trade.Application.Proformas;

/// <summary>Machine-readable reason a second approval was refused. Never reflects caller input.</summary>
public enum TradeSecondApprovalIssue
{
    None = 0,
    RequesterMissing,
    ApproverMissing,
    ApproverIsRequester,
}

/// <summary>
/// A Maker-Checker pair (D-123 items 3 and 4): the approver is a different person from the requester. Both identifiers
/// must come from the validated server-side session, never from a client body. Whether the approver holds the right
/// role or permission is checked by the caller's authorization; which role that is remains undecided.
/// </summary>
public sealed record TradeSecondApproval
{
    private TradeSecondApproval(Guid requestedByUserId, Guid approvedByUserId)
    {
        RequestedByUserId = requestedByUserId;
        ApprovedByUserId = approvedByUserId;
    }

    public Guid RequestedByUserId { get; }

    public Guid ApprovedByUserId { get; }

    public static bool TryCreate(
        Guid requestedByUserId,
        Guid approvedByUserId,
        out TradeSecondApproval? approval,
        out TradeSecondApprovalIssue issue)
    {
        approval = null;
        issue = Validate(requestedByUserId, approvedByUserId);
        if (issue != TradeSecondApprovalIssue.None)
        {
            return false;
        }

        approval = new(requestedByUserId, approvedByUserId);
        return true;
    }

    internal static TradeSecondApprovalIssue Validate(Guid requestedByUserId, Guid approvedByUserId)
    {
        if (requestedByUserId == Guid.Empty)
        {
            return TradeSecondApprovalIssue.RequesterMissing;
        }

        if (approvedByUserId == Guid.Empty)
        {
            return TradeSecondApprovalIssue.ApproverMissing;
        }

        return requestedByUserId == approvedByUserId
            ? TradeSecondApprovalIssue.ApproverIsRequester
            : TradeSecondApprovalIssue.None;
    }
}
