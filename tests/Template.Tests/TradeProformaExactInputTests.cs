using System;
using System.Globalization;
using System.Text.Json;
using Faranou.Modules.Trade.Application.Proformas;
using Faranou.Modules.Trade.Domain.Proformas;
using Xunit;

namespace Template.Tests;

public sealed class TradeProformaExactInputTests
{
    private static decimal? Read(string number) =>
        JsonSerializer.Deserialize<ProformaPaymentStageInput>($$"""{"amount":{{number}}}""", JsonSerializerOptions.Web)!.Amount;

    [Theory]
    [InlineData(65, "e-65", "1")]
    [InlineData(100, "e-98", "100")]
    public void AnExponentThatTheMantissaCancels_IsRead(int zeros, string exponent, string expected) =>
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), Read("1" + new string('0', zeros) + exponent));

    [Theory]
    [InlineData("0.00000000000000000000000000000000000000000000000000000000000000001e65", "1")]
    [InlineData("0e2000000000", "0")]
    [InlineData("1e-28", "0.0000000000000000000000000001")]
    public void AnEquivalentSpelling_IsRead(string number, string expected) =>
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), Read(number));

    [Theory]
    [InlineData("1e-65")]
    [InlineData("1e-29")]
    [InlineData("1e29")]
    [InlineData("1e2000000000")]
    [InlineData("1e-2000000000")]
    [InlineData("1e99999999999999999999")]
    public void AValueDecimalCannotHold_IsRefusedWithoutALargeAllocation(string number)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();

        Assert.Throws<JsonException>(() => Read(number));

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 5_000_000);
    }

    [Fact]
    public void ARevisionWithoutLines_IsNotRehydrated()
    {
        Assert.True(PaymentPlanCalculator.TryBuild(
            "USD", 100m, [new PaymentPlanStageInput("TT", 100m, null)], allowedMethodCodes: null, out var plan, out _));
        var at = new DateTime(2026, 12, 4, 9, 0, 0, DateTimeKind.Utc);
        var seed = new ProformaRevisionSeed(
            Guid.NewGuid(), 1, new DateOnly(2027, 1, 1), new ProformaCommercialTerms("USD", null, [], plan!), null,
            Guid.NewGuid(), at, false, null, null);

        var restored = Proforma.TryRehydrate(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "PI-1", Guid.NewGuid(), 5, ProformaStatus.Draft,
            Guid.NewGuid(), at, null, null, [seed], out _, out var issue);

        Assert.False(restored);
        Assert.Equal(ProformaIssue.RevisionsIncoherent, issue);
    }
}
