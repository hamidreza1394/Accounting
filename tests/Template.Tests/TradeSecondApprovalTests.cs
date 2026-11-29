using Faranou.Modules.Trade.Domain.Proformas;
using System.Reflection;
using Faranou.Modules.Trade.Application.Proformas;
using Xunit;

namespace Template.Tests;

/// <summary>
/// D-123 items 3 and 4: the second approval comes from a person other than the requester (Maker-Checker). Which role
/// or permission an approver needs is still undecided and is not modelled here.
/// </summary>
public sealed class TradeSecondApprovalTests
{
    private static readonly Guid Requester = Guid.NewGuid();
    private static readonly Guid Approver = Guid.NewGuid();

    [Fact]
    public void TwoDifferentUsers_FormASecondApproval()
    {
        Assert.True(TradeSecondApproval.TryCreate(Requester, Approver, out var approval, out var issue));

        Assert.Equal(TradeSecondApprovalIssue.None, issue);
        Assert.NotNull(approval);
        Assert.Equal(Requester, approval.RequestedByUserId);
        Assert.Equal(Approver, approval.ApprovedByUserId);
    }

    [Fact]
    public void TheRequesterCanNotApproveTheirOwnRequest()
    {
        Assert.False(TradeSecondApproval.TryCreate(Requester, Requester, out var approval, out var issue));

        Assert.Null(approval);
        Assert.Equal(TradeSecondApprovalIssue.ApproverIsRequester, issue);
    }

    [Fact]
    public void AMissingRequester_IsRefused()
    {
        Assert.False(TradeSecondApproval.TryCreate(Guid.Empty, Approver, out var approval, out var issue));
        Assert.Null(approval);
        Assert.Equal(TradeSecondApprovalIssue.RequesterMissing, issue);
    }

    [Fact]
    public void AMissingApprover_IsRefused()
    {
        Assert.False(TradeSecondApproval.TryCreate(Requester, Guid.Empty, out var approval, out var issue));
        Assert.Null(approval);
        Assert.Equal(TradeSecondApprovalIssue.ApproverMissing, issue);
    }

    [Fact]
    public void AnApprovalCanOnlyComeFromTheValidatedFactory_AndIsImmutable()
    {
        var type = typeof(TradeSecondApproval);

        Assert.Empty(type.GetConstructors(BindingFlags.Public | BindingFlags.Instance));
        Assert.All(
            type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.Name != "EqualityContract"),
            property => Assert.Null(property.SetMethod));
    }
}
