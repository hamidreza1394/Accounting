using Faranou.Modules.Trade.Domain.Proformas;
using System.Reflection;
using Faranou.Modules.Trade.Application.Proformas;
using Xunit;

namespace Template.Tests;

/// <summary>
/// The current-Proforma cap of one ImportCase (D-086 items 1 and 3.1, D-123 items 5 and 12; owner's working name
/// <c>MaxCurrentProformasPerCase</c>). Pure and schema-free: reading the cap from the case's recorded profile version and
/// counting current Proformas inside one transaction belong to the future Persistence (D-123 acceptance criteria 6 and 9,
/// NotRun until then).
/// </summary>
public sealed class TradeImportCaseCurrentProformaCapTests
{
    // 2026-11-24 08:00 UTC = 11:30 Tehran: the Tehran business date is 2026-11-24.
    private static readonly DateTime Now = new(2026, 11, 24, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 11, 24);
    private static readonly DateOnly Yesterday = new(2026, 11, 23);
    private static readonly DateOnly NextMonth = new(2026, 12, 24);

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(5, 4)]
    public void OneMoreIsAdmittedWhileTheCountStaysWithinTheCap(int cap, int current)
    {
        Assert.True(ImportCaseCurrentProformaCap.TryAdmitOneMore(cap, current, out var issue));
        Assert.Equal(CurrentProformaCapIssue.None, issue);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(1, 3)] // already above the cap (for example a lowered profile): never admit more
    [InlineData(0, 0)]
    public void OneMoreIsRefusedWhenItWouldExceedTheCap(int cap, int current)
    {
        Assert.False(ImportCaseCurrentProformaCap.TryAdmitOneMore(cap, current, out var issue));
        Assert.Equal(CurrentProformaCapIssue.CapReached, issue);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1)]
    public void AnUnknownCapFailsClosed(int? cap)
    {
        Assert.False(ImportCaseCurrentProformaCap.TryAdmitOneMore(cap, 0, out var issue));
        Assert.Equal(CurrentProformaCapIssue.CapUnavailable, issue);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1)]
    public void AnUnreliableCountFailsClosed(int? current)
    {
        Assert.False(ImportCaseCurrentProformaCap.TryAdmitOneMore(5, current, out var issue));
        Assert.Equal(CurrentProformaCapIssue.CountUnavailable, issue);
    }

    [Fact]
    public void AnUnknownCapIsReportedBeforeAnUnreliableCount()
    {
        Assert.False(ImportCaseCurrentProformaCap.TryAdmitOneMore(null, null, out var issue));
        Assert.Equal(CurrentProformaCapIssue.CapUnavailable, issue);
    }

    // D-123 acceptance criterion 7: cap 1, A expired, B created; extending A is refused.
    [Fact]
    public void ExtendingAnExpiredProformaIsRefusedWhenAnotherCurrentProformaFillsTheCap()
    {
        Assert.False(ImportCaseCurrentProformaCap.TryAllowValidityChange(
            Yesterday, NextMonth, Now, maxCurrentProformasPerCase: 1, currentProformasInCase: 1, out var effect, out var issue));

        Assert.Equal(CurrentProformaCapIssue.CapReached, issue);
        Assert.Equal(ProformaValidityChangeCapEffect.BecomesCurrent, effect);
    }

    // D-123 acceptance criterion 7: once B leaves the current count (cancelled or expired), the same extension passes.
    [Fact]
    public void TheSameExtensionIsAllowedOnceTheOtherProformaLeavesTheCurrentCount()
    {
        Assert.True(ImportCaseCurrentProformaCap.TryAllowValidityChange(
            Yesterday, NextMonth, Now, maxCurrentProformasPerCase: 1, currentProformasInCase: 0, out var effect, out var issue));

        Assert.Equal(CurrentProformaCapIssue.None, issue);
        Assert.Equal(ProformaValidityChangeCapEffect.BecomesCurrent, effect);
    }

    // D-123 acceptance criterion 7: cap 2 with one other current Proforma.
    [Fact]
    public void ExtendingAnExpiredProformaIsAllowedWhenTheCapHasRoom()
    {
        Assert.True(ImportCaseCurrentProformaCap.TryAllowValidityChange(
            Yesterday, NextMonth, Now, maxCurrentProformasPerCase: 2, currentProformasInCase: 1, out _, out var issue));

        Assert.Equal(CurrentProformaCapIssue.None, issue);
    }

    // D-123 acceptance criterion 8: missing cap or profile version fails closed.
    [Fact]
    public void ExtendingAnExpiredProformaWithoutAKnownCapFailsClosed()
    {
        Assert.False(ImportCaseCurrentProformaCap.TryAllowValidityChange(
            Yesterday, NextMonth, Now, maxCurrentProformasPerCase: null, currentProformasInCase: 0, out _, out var issue));

        Assert.Equal(CurrentProformaCapIssue.CapUnavailable, issue);
    }

    [Fact]
    public void ExtendingAnExpiredProformaWithoutAReliableCountFailsClosed()
    {
        Assert.False(ImportCaseCurrentProformaCap.TryAllowValidityChange(
            Yesterday, NextMonth, Now, maxCurrentProformasPerCase: 1, currentProformasInCase: null, out _, out var issue));

        Assert.Equal(CurrentProformaCapIssue.CountUnavailable, issue);
    }

    // The boundary of D-123 item 1: a date of today keeps the Proforma current until the end of the Tehran day.
    [Fact]
    public void ExtendingToTodayMakesTheProformaCurrentAndIsCapped()
    {
        Assert.False(ImportCaseCurrentProformaCap.TryAllowValidityChange(
            Yesterday, Today, Now, maxCurrentProformasPerCase: 1, currentProformasInCase: 1, out var effect, out var issue));

        Assert.Equal(ProformaValidityChangeCapEffect.BecomesCurrent, effect);
        Assert.Equal(CurrentProformaCapIssue.CapReached, issue);
    }

    // A Proforma that is already current is already in the count: a later date does not add one.
    [Fact]
    public void ExtendingACurrentProformaDoesNotAddToTheCountEvenAtTheCap()
    {
        Assert.True(ImportCaseCurrentProformaCap.TryAllowValidityChange(
            Today, NextMonth, Now, maxCurrentProformasPerCase: 1, currentProformasInCase: 1, out var effect, out var issue));

        Assert.Equal(ProformaValidityChangeCapEffect.CountDoesNotGrow, effect);
        Assert.Equal(CurrentProformaCapIssue.None, issue);
    }

    [Fact]
    public void AChangeThatKeepsTheProformaExpiredDoesNotAddToTheCount()
    {
        var older = new DateOnly(2026, 10, 1);
        Assert.True(ImportCaseCurrentProformaCap.TryAllowValidityChange(
            older, Yesterday, Now, maxCurrentProformasPerCase: 1, currentProformasInCase: 1, out var effect, out var issue));

        Assert.Equal(ProformaValidityChangeCapEffect.CountDoesNotGrow, effect);
        Assert.Equal(CurrentProformaCapIssue.None, issue);
    }

    // Regression (review of #824): the cap check follows the Tehran business day, not the UTC day. Tehran is UTC+03:30,
    // so 2026-11-23 20:29:59 UTC is still 23:59:59 on 2026-11-23 in Tehran and 20:30:00 UTC is already 2026-11-24.
    [Fact]
    public void JustBeforeTehranMidnightAProformaValidUntilTodayIsStillCurrentSoExtendingItIsNotCapped()
    {
        var lastTehranSecond = new DateTime(2026, 11, 23, 20, 29, 59, DateTimeKind.Utc);

        Assert.True(ImportCaseCurrentProformaCap.TryAllowValidityChange(
            Yesterday, NextMonth, lastTehranSecond, maxCurrentProformasPerCase: 1, currentProformasInCase: 1, out var effect, out var issue));

        Assert.Equal(ProformaValidityChangeCapEffect.CountDoesNotGrow, effect);
        Assert.Equal(CurrentProformaCapIssue.None, issue);
    }

    [Fact]
    public void FromTehranMidnightTheSameProformaIsExpiredSoExtendingItIsCappedAlthoughTheUtcDateIsUnchanged()
    {
        var tehranMidnight = new DateTime(2026, 11, 23, 20, 30, 0, DateTimeKind.Utc);

        Assert.False(ImportCaseCurrentProformaCap.TryAllowValidityChange(
            Yesterday, NextMonth, tehranMidnight, maxCurrentProformasPerCase: 1, currentProformasInCase: 1, out var effect, out var issue));

        Assert.Equal(ProformaValidityChangeCapEffect.BecomesCurrent, effect);
        Assert.Equal(CurrentProformaCapIssue.CapReached, issue);
    }

    // Shortening a current Proforma into the past (A-2, undecided) never needs a free place: the count can only shrink.
    // Whether shortening is allowed at all is not decided by this policy.
    [Fact]
    public void MovingACurrentProformaIntoThePastNeverAsksForAFreePlace()
    {
        Assert.True(ImportCaseCurrentProformaCap.TryAllowValidityChange(
            NextMonth, Yesterday, Now, maxCurrentProformasPerCase: null, currentProformasInCase: null, out var effect, out var issue));

        Assert.Equal(ProformaValidityChangeCapEffect.CountDoesNotGrow, effect);
        Assert.Equal(CurrentProformaCapIssue.None, issue);
    }

    // The cap is about what becomes current, not about who asked or by which path: the check takes only dates, the cap
    // and the count. A Revision that moves an expired ValidUntil into the future (D-123 item 12, "no bypass") goes
    // through the same method and gets the same answer as a validity extension.
    [Fact]
    public void TheDecisionDependsOnlyOnDatesCapAndCountSoNoPathCanBypassIt()
    {
        var parameters = typeof(ImportCaseCurrentProformaCap)
            .GetMethod(nameof(ImportCaseCurrentProformaCap.TryAllowValidityChange))!
            .GetParameters()
            .Select(parameter => parameter.ParameterType)
            .ToArray();

        Assert.DoesNotContain(typeof(TradeSecondApproval), parameters);
        Assert.DoesNotContain(parameters, type => type == typeof(string));
        Assert.DoesNotContain(parameters, type => type == typeof(bool));
    }

    // D-123 acceptance criterion 8: a valid second approval and reason never bypass the cap.
    [Fact]
    public void AValidSecondApprovalAndReasonDoNotChangeTheCapDecision()
    {
        Assert.True(TradeSecondApproval.TryCreate(Guid.NewGuid(), Guid.NewGuid(), out var approval, out _));
        Assert.NotNull(approval);
        Assert.True(ProformaValidityExtendedEvent.TryCreate(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Yesterday, NextMonth, "seller confirmed", approval.RequestedByUserId,
            approval.ApprovedByUserId, Now, out _, out _));

        Assert.False(ImportCaseCurrentProformaCap.TryAllowValidityChange(
            Yesterday, NextMonth, Now, maxCurrentProformasPerCase: 1, currentProformasInCase: 1, out _, out var issue));
        Assert.Equal(CurrentProformaCapIssue.CapReached, issue);
    }

    [Fact]
    public void ANonUtcServerTimeIsRefusedNotGuessed()
    {
        var local = new DateTime(2026, 11, 24, 8, 0, 0, DateTimeKind.Local);
        Assert.Throws<ArgumentException>(() => ImportCaseCurrentProformaCap.TryAllowValidityChange(
            Yesterday, NextMonth, local, 1, 0, out _, out _));
    }

    [Fact]
    public void ThePolicyIsAStaticPureTypeWithoutState()
    {
        var type = typeof(ImportCaseCurrentProformaCap);
        Assert.True(type.IsAbstract && type.IsSealed); // static class
        Assert.Empty(type.GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));
    }
}
