using System.Reflection;
using Faranou.Modules.Trade.Application.Proformas;
using Xunit;

namespace Template.Tests;

/// <summary>
/// D-123 item 9: a payment stage is due on a fixed date, a number of days after an event, or on a controlled event.
/// The list of controlled events is still undecided, so an event code is only checked for its format here and is not
/// matched against any business list.
/// </summary>
public sealed class TradePaymentDueTermTests
{
    [Fact]
    public void AFixedDate_IsAccepted()
    {
        var date = new DateOnly(2027, 2, 15);

        Assert.True(PaymentDueTerm.TryFixedDate(date, out var term, out var issue));

        Assert.Equal(PaymentDueTermIssue.None, issue);
        Assert.Equal(PaymentDueTermKind.FixedDate, term!.Kind);
        Assert.Equal(date, term.FixedDate);
        Assert.Null(term.Days);
        Assert.Null(term.EventCode);
    }

    [Fact]
    public void AMissingFixedDate_IsRefused()
    {
        Assert.False(PaymentDueTerm.TryFixedDate(default, out var term, out var issue));
        Assert.Null(term);
        Assert.Equal(PaymentDueTermIssue.DateMissing, issue);
    }

    [Fact]
    public void DaysAfterAnEvent_IsAccepted_AndTheEventCodeIsNormalized()
    {
        Assert.True(PaymentDueTerm.TryDaysAfterEvent(30, "  bill_of_lading_date ", out var term, out var issue));

        Assert.Equal(PaymentDueTermIssue.None, issue);
        Assert.Equal(PaymentDueTermKind.DaysAfterEvent, term!.Kind);
        Assert.Equal(30, term.Days);
        Assert.Equal("BILL_OF_LADING_DATE", term.EventCode);
        Assert.Null(term.FixedDate);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void ZeroOrNegativeDays_AreRefused_BecauseZeroDaysIsTheOnEventKind(int days)
    {
        Assert.False(PaymentDueTerm.TryDaysAfterEvent(days, "BILL_OF_LADING_DATE", out var term, out var issue));
        Assert.Null(term);
        Assert.Equal(PaymentDueTermIssue.DaysNotPositive, issue);
    }

    [Fact]
    public void DaysAboveTheTechnicalGuard_AreRefused()
    {
        Assert.True(PaymentDueTerm.TryDaysAfterEvent(PaymentDueTerm.MaxDays, "EVENT", out _, out _));
        Assert.False(PaymentDueTerm.TryDaysAfterEvent(PaymentDueTerm.MaxDays + 1, "EVENT", out var term, out var issue));
        Assert.Null(term);
        Assert.Equal(PaymentDueTermIssue.DaysTooLarge, issue);
    }

    [Fact]
    public void OnAnEvent_IsAccepted()
    {
        Assert.True(PaymentDueTerm.TryOnEvent("ORDER_REGISTRATION_ISSUED", out var term, out var issue));

        Assert.Equal(PaymentDueTermIssue.None, issue);
        Assert.Equal(PaymentDueTermKind.OnEvent, term!.Kind);
        Assert.Equal("ORDER_REGISTRATION_ISSUED", term.EventCode);
        Assert.Null(term.Days);
        Assert.Null(term.FixedDate);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AMissingEventCode_IsRefused(string? code)
    {
        Assert.False(PaymentDueTerm.TryOnEvent(code, out var onEvent, out var onIssue));
        Assert.Null(onEvent);
        Assert.Equal(PaymentDueTermIssue.EventCodeMissing, onIssue);

        Assert.False(PaymentDueTerm.TryDaysAfterEvent(10, code, out var after, out var afterIssue));
        Assert.Null(after);
        Assert.Equal(PaymentDueTermIssue.EventCodeMissing, afterIssue);
    }

    [Theory]
    [InlineData("1EVENT")]
    [InlineData("_EVENT")]
    [InlineData("EVENT-DATE")]
    [InlineData("EVENT DATE")]
    [InlineData("رویداد")]
    [InlineData("EVENT;DROP")]
    [InlineData("\u017FHIPMENT")] // Latin long s upper-cases to ASCII 'S'; refused instead of silently becoming "SHIPMENT".
    [InlineData("EVENT\u0131D")] // Dotless i upper-cases to ASCII 'I'.
    [InlineData("\u212AELVIN")] // Kelvin sign.
    public void AnEventCodeWithAnInvalidFormat_IsRefused(string code)
    {
        Assert.False(PaymentDueTerm.TryOnEvent(code, out var term, out var issue));
        Assert.Null(term);
        Assert.Equal(PaymentDueTermIssue.EventCodeInvalid, issue);
    }

    [Fact]
    public void AnEventCodeLongerThanTheLimit_IsRefused()
    {
        var atLimit = "E" + new string('X', PaymentDueTerm.MaxEventCodeLength - 1);
        Assert.True(PaymentDueTerm.TryOnEvent(atLimit, out _, out _));

        Assert.False(PaymentDueTerm.TryOnEvent(atLimit + "X", out var term, out var issue));
        Assert.Null(term);
        Assert.Equal(PaymentDueTermIssue.EventCodeInvalid, issue);
    }

    [Fact]
    public void ATermCanOnlyComeFromTheValidatedFactories_AndIsImmutable()
    {
        var type = typeof(PaymentDueTerm);

        Assert.Empty(type.GetConstructors(BindingFlags.Public | BindingFlags.Instance));
        Assert.All(
            type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.Name != "EqualityContract"),
            property => Assert.Null(property.SetMethod));
    }
}
