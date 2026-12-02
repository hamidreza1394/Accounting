using System.Text.Json;
using Faranou.Vendor.Host.Authorization;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Option C (PR #853, finding 6): contract amounts are exchanged as exact decimal strings.
/// Output is always a string with scale 2; input accepts the legacy JSON number and the exact string.
/// </summary>
public sealed class VendorExactDecimalJsonTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static string Body(string amountJson) =>
        $$"""{"customerId":"{{Guid.Empty}}","startsAtUtc":"2026-01-01T00:00:00+00:00","amount":{{amountJson}}}""";

    private static decimal? Read(string amountJson) =>
        JsonSerializer.Deserialize<CreateContractRequest>(Body(amountJson), Web)!.Amount;

    [Theory]
    [InlineData("1250000", "1250000")]
    [InlineData("1250000.5", "1250000.5")]
    [InlineData("1250000.50", "1250000.50")]
    [InlineData("0", "0")]
    [InlineData("0.01", "0.01")]
    [InlineData("9999999999999999.99", "9999999999999999.99")]
    public void LegacyNumericInputIsAcceptedExactly(string json, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), Read(json));

    [Theory]
    [InlineData("\"1250000\"", "1250000")]
    [InlineData("\"1250000.50\"", "1250000.50")]
    [InlineData("\"0.01\"", "0.01")]
    [InlineData("\"9999999999999999.99\"", "9999999999999999.99")]
    [InlineData("\"1.500\"", "1.5")]
    public void ExactStringInputIsAcceptedWithoutPrecisionLoss(string json, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), Read(json));

    [Fact]
    public void StringInputBeyondDoublePrecisionSurvivesExactly()
    {
        // 9007199254740993 is 2^53 + 1, not representable as a JS number / double.
        Assert.Equal(9007199254740993.01m, Read("\"9007199254740993.01\""));
    }

    [Fact]
    public void NullAndMissingAmountStayNull()
    {
        Assert.Null(Read("null"));
        Assert.Null(JsonSerializer.Deserialize<CreateContractRequest>(
            $$"""{"customerId":"{{Guid.Empty}}","startsAtUtc":"2026-01-01T00:00:00+00:00"}""", Web)!.Amount);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\" 1\"")]
    [InlineData("\"1 \"")]
    [InlineData("\"abc\"")]
    [InlineData("\"1,000\"")]
    [InlineData("\"1e5\"")]
    [InlineData("\"+5\"")]
    [InlineData("\".5\"")]
    [InlineData("\"5.\"")]
    [InlineData("\"1.234\"")]
    [InlineData("\"1.0000000000000000000000000001\"")]
    [InlineData("\"99999999999999999999999999999999\"")]
    [InlineData("1.234")]
    [InlineData("1.0000000000000000000000000001")]
    [InlineData("true")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void MalformedOrLossyInputIsRejectedNotRounded(string json) =>
        Assert.Throws<JsonException>(() => Read(json));

    [Theory]
    [InlineData("1e-30")]
    [InlineData("1.0000000000000000000000000000001e0")]
    [InlineData("1e400")]
    [InlineData("1.5e-1000")]
    public void ExponentNotationThatCannotBeRepresentedExactlyIsRejectedNotRounded(string json) =>
        Assert.Throws<JsonException>(() => Read(json));

    [Theory]
    [InlineData("1E+2", "100")]
    [InlineData("1.5e2", "150")]
    [InlineData("12500e-2", "125")]
    [InlineData("5e-1", "0.5")]
    public void ExactExponentNotationStaysAcceptedForLegacyNumericClients(string json, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), Read(json));

    [Fact]
    public void NegativeIsParsedSoTheDomainRuleCanReportIt()
    {
        Assert.Equal(-5m, Read("\"-5\""));
        Assert.Equal(-5m, Read("-5"));
    }

    [Theory]
    [InlineData(1250000, "1250000.00")]
    [InlineData(0.5, "0.50")]
    [InlineData(0, "0.00")]
    public void ResponseWritesAStringWithScaleTwo(double value, string expected)
    {
        var json = JsonSerializer.Serialize(Response((decimal)value), Web);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.String, doc.RootElement.GetProperty("amount").ValueKind);
        Assert.Equal(expected, doc.RootElement.GetProperty("amount").GetString());
    }

    [Fact]
    public void ResponseWritesMaximumAmountExactly()
    {
        var json = JsonSerializer.Serialize(Response(9_999_999_999_999_999.99m), Web);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("9999999999999999.99", doc.RootElement.GetProperty("amount").GetString());
    }

    [Fact]
    public void ResponseWritesNullAmountAsNull()
    {
        var json = JsonSerializer.Serialize(Response(null), Web);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("amount").ValueKind);
    }

    [Fact]
    public void UpdateRequestUsesTheSameContract()
    {
        var update = JsonSerializer.Deserialize<UpdateContractRequest>(
            """{"startsAtUtc":"2026-01-01T00:00:00+00:00","amount":"12.30"}""", Web)!;
        Assert.Equal(12.30m, update.Amount);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<UpdateContractRequest>(
            """{"startsAtUtc":"2026-01-01T00:00:00+00:00","amount":"12.345"}""", Web));
    }

    [Fact]
    public void ResponseRoundTripsThroughItsOwnWireFormat()
    {
        var wire = JsonSerializer.Serialize(Response(1234.50m), Web);
        var back = JsonSerializer.Deserialize<ContractResponse>(wire, Web)!;
        Assert.Equal(1234.50m, back.Amount);
    }

    private static ContractResponse Response(decimal? amount) => new(
        Guid.NewGuid(), Guid.NewGuid(), "C-1", "Active", DateTimeOffset.UnixEpoch, null, "IRR",
        DateTimeOffset.UnixEpoch, "AAAA", Amount: amount);
}
