using Faranou.Modules.Trade.Domain.Proformas;
using Faranou.Modules.Trade.Application.Proformas;
using Xunit;

namespace Template.Tests;

/// <summary>
/// D-123 items 1, 2, 3 and 5: a Proforma is valid until the end of its ValidUntil day in Asia/Tehran, expiry is derived
/// from server time (never stored), an expired Proforma reaches a new OrderRegistration only with a second approval and a
/// reason, and an expired Proforma does not count as current.
/// </summary>
public sealed class TradeProformaValidityTests
{
    private static readonly DateOnly ValidUntil = new(2026, 11, 29);
    private static readonly Guid Requester = Guid.NewGuid();
    private static readonly Guid Approver = Guid.NewGuid();

    // Tehran has no daylight saving time since 2023, so 2026 is UTC+03:30: the day 2026-11-29 ends at 20:30 UTC.
    private static readonly DateTime LastMomentOfTheDayUtc = new DateTime(2026, 11, 29, 20, 30, 0, DateTimeKind.Utc).AddTicks(-1);
    private static readonly DateTime FirstMomentOfNextDayUtc = new(2026, 11, 29, 20, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void TheBusinessTimeZone_IsTehran() =>
        Assert.Equal("Asia/Tehran", TradeBusinessCalendar.TimeZoneId);

    [Fact]
    public void TheBusinessDate_FollowsTehranAndNotUtc()
    {
        // 21:00 UTC on 2026-11-29 is already 00:30 on 2026-11-30 in Tehran.
        Assert.Equal(new DateOnly(2026, 11, 30), TradeBusinessCalendar.GetBusinessDate(new DateTime(2026, 11, 29, 21, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(new DateOnly(2026, 11, 29), TradeBusinessCalendar.GetBusinessDate(new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public void TheBusinessDate_UsesTheZoneRulesAndNotAFixedOffset()
    {
        // In June 2021 Tehran observed daylight saving time (UTC+04:30): 19:30 UTC was already midnight of the next day.
        // A fixed +03:30 offset would give 23:00 on 2021-06-01.
        Assert.Equal(new DateOnly(2021, 6, 2), TradeBusinessCalendar.GetBusinessDate(new DateTime(2021, 6, 1, 19, 30, 0, DateTimeKind.Utc)));
    }

    [Theory]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Unspecified)]
    public void ANonUtcServerTime_IsRefusedInsteadOfGuessed(DateTimeKind kind) =>
        Assert.Throws<ArgumentException>(() => TradeBusinessCalendar.GetBusinessDate(DateTime.SpecifyKind(FirstMomentOfNextDayUtc, kind)));

    [Fact]
    public void AProforma_IsValidUntilTheLastMomentOfItsDayInTehran()
    {
        Assert.False(ProformaValidity.IsExpired(ValidUntil, LastMomentOfTheDayUtc));
        Assert.True(ProformaValidity.IsCurrentByValidity(ValidUntil, LastMomentOfTheDayUtc));
    }

    [Fact]
    public void AProforma_IsExpiredFromTheFirstMomentOfTheNextDayInTehran()
    {
        Assert.True(ProformaValidity.IsExpired(ValidUntil, FirstMomentOfNextDayUtc));
        Assert.False(ProformaValidity.IsCurrentByValidity(ValidUntil, FirstMomentOfNextDayUtc));
    }

    [Fact]
    public void ExpiryIsDerived_SoOnlyServerTimeChangesIt()
    {
        // The same stored date gives both answers; nothing is written to become expired, and an extension (a later
        // ValidUntil) makes the Proforma valid again without any status change.
        var before = ProformaValidity.IsExpired(ValidUntil, LastMomentOfTheDayUtc);
        var after = ProformaValidity.IsExpired(ValidUntil, FirstMomentOfNextDayUtc);
        var extended = ProformaValidity.IsExpired(ValidUntil.AddDays(1), FirstMomentOfNextDayUtc);

        Assert.False(before);
        Assert.True(after);
        Assert.False(extended);
    }

    [Fact]
    public void AValidProforma_IsEligibleForAnOrderRegistrationWithoutApproval()
    {
        Assert.True(ProformaOrderRegistrationEligibility.TryEvaluate(
            ValidUntil, LastMomentOfTheDayUtc, Requester, approval: null, reason: null, out var basis, out var issue));

        Assert.Equal(ProformaOrderRegistrationBasis.Valid, basis);
        Assert.Equal(ProformaOrderRegistrationIssue.None, issue);
    }

    [Fact]
    public void AnExpiredProforma_WithoutApproval_IsRefused()
    {
        Assert.False(ProformaOrderRegistrationEligibility.TryEvaluate(
            ValidUntil, FirstMomentOfNextDayUtc, Requester, approval: null, reason: "buyer confirmed", out var basis, out var issue));

        Assert.Equal(ProformaOrderRegistrationBasis.None, basis);
        Assert.Equal(ProformaOrderRegistrationIssue.ExpiredRequiresSecondApproval, issue);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AnExpiredProforma_WithApprovalButNoReason_IsRefused(string? reason)
    {
        Assert.True(TradeSecondApproval.TryCreate(Requester, Approver, out var approval, out _));

        Assert.False(ProformaOrderRegistrationEligibility.TryEvaluate(
            ValidUntil, FirstMomentOfNextDayUtc, Requester, approval, reason, out var basis, out var issue));

        Assert.Equal(ProformaOrderRegistrationBasis.None, basis);
        Assert.Equal(ProformaOrderRegistrationIssue.ExpiredReasonMissing, issue);
    }

    [Fact]
    public void AnExpiredProforma_WithASecondApprovalAndAReason_IsEligibleAndMarkedAsSuch()
    {
        Assert.True(TradeSecondApproval.TryCreate(Requester, Approver, out var approval, out _));

        Assert.True(ProformaOrderRegistrationEligibility.TryEvaluate(
            ValidUntil, FirstMomentOfNextDayUtc, Requester, approval, "buyer confirmed the old terms in writing", out var basis, out var issue));

        Assert.Equal(ProformaOrderRegistrationBasis.ExpiredWithSecondApproval, basis);
        Assert.Equal(ProformaOrderRegistrationIssue.None, issue);
    }

    [Fact]
    public void ANonUtcServerTime_IsRefusedByTheEligibilityCheckToo() =>
        Assert.Throws<ArgumentException>(() => ProformaOrderRegistrationEligibility.TryEvaluate(
            ValidUntil, DateTime.SpecifyKind(LastMomentOfTheDayUtc, DateTimeKind.Unspecified), Requester, null, null, out _, out _));

    [Fact]
    public void AnApprovalForSomeoneElsesRequest_IsRefused_SoTheApproverCanNotActForThemself()
    {
        // The approval names X as requester and Y as approver; Y is the one creating the OrderRegistration. Accepting
        // it would let Y approve their own use of the expired Proforma (review finding on D-123 item 3).
        Assert.True(TradeSecondApproval.TryCreate(Requester, Approver, out var approval, out _));

        Assert.False(ProformaOrderRegistrationEligibility.TryEvaluate(
            ValidUntil, FirstMomentOfNextDayUtc, Approver, approval, "buyer confirmed", out var basis, out var issue));

        Assert.Equal(ProformaOrderRegistrationBasis.None, basis);
        Assert.Equal(ProformaOrderRegistrationIssue.ApprovalRequesterMismatch, issue);
    }

    [Fact]
    public void AMissingRequester_IsRefusedForAnExpiredProforma()
    {
        Assert.True(TradeSecondApproval.TryCreate(Requester, Approver, out var approval, out _));

        Assert.False(ProformaOrderRegistrationEligibility.TryEvaluate(
            ValidUntil, FirstMomentOfNextDayUtc, Guid.Empty, approval, "buyer confirmed", out _, out var issue));

        Assert.Equal(ProformaOrderRegistrationIssue.ApprovalRequesterMismatch, issue);
    }
}
