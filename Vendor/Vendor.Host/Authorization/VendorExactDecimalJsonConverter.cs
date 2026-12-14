using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Exact decimal contract for money amounts (PR #853 Option C). Output is always a JSON string with
/// scale 2 (for example <c>"1250000.00"</c>) so JavaScript never rounds it through an IEEE-754 number.
/// Input accepts the legacy JSON number (backward compatible) and the plain decimal string
/// (<c>-?digits[.digits]</c>, invariant culture, no whitespace, separators or exponent).
/// Anything that cannot be represented without rounding (more than two significant fractional digits,
/// more digits than <see cref="decimal"/> holds) is rejected, never silently rounded or truncated.
/// Range and sign are enforced by <see cref="VendorBusinessDetailRules"/>, and the column stays decimal(18,2).
/// </summary>
public sealed partial class VendorExactDecimalJsonConverter : JsonConverter<decimal?>
{
    public override decimal? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return null;
            case JsonTokenType.Number:
                var raw = Encoding.UTF8.GetString(reader.HasValueSequence
                    ? reader.ValueSequence.ToArray()
                    : reader.ValueSpan);
                return raw.AsSpan().IndexOfAny('e', 'E') >= 0 ? ParseExponent(raw) : ParseExact(raw);
            case JsonTokenType.String:
                return ParseExact(reader.GetString());
            default:
                throw Invalid();
        }
    }

    public override void Write(Utf8JsonWriter writer, decimal? value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStringValue(value.Value.ToString("F2", CultureInfo.InvariantCulture));
    }

    private static decimal ParseExact(string? text)
    {
        if (string.IsNullOrEmpty(text) || !IsPlainDecimal(text))
        {
            throw Invalid();
        }

        var dot = text.IndexOf('.');
        if (dot >= 0 && text.AsSpan(dot + 1).TrimEnd('0').Length > 2)
        {
            throw Invalid();
        }

        if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var value))
        {
            throw Invalid();
        }

        return value;
    }

    /// <summary>
    /// Legacy numeric tokens may use exponent notation (<c>1.5e2</c>). Accepted only when <see cref="decimal"/>
    /// represents the value exactly (at most 28 significant digits and scale 28); anything else would be rounded
    /// by the parser and is rejected instead. Scale above two is rejected by <see cref="VendorBusinessDetailRules"/>.
    /// </summary>
    private static decimal ParseExponent(string raw)
    {
        var match = ExponentToken().Match(raw);
        if (!match.Success)
        {
            throw Invalid();
        }

        var integerDigits = match.Groups["i"].Value;
        var fractionDigits = match.Groups["f"].Value;
        if (!int.TryParse(match.Groups["e"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var exponent))
        {
            throw Invalid();
        }

        var significant = (integerDigits + fractionDigits).TrimStart('0').TrimEnd('0').Length;
        var scale = (long)fractionDigits.Length - exponent;
        if (significant > 28 || scale > 28 || !decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            throw Invalid();
        }

        return value;
    }

    [GeneratedRegex(@"^-?(?<i>\d+)(?:\.(?<f>\d+))?[eE](?<e>[+-]?\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ExponentToken();

    /// <summary>-?digits(.digits)? with ASCII digits only.</summary>
    private static bool IsPlainDecimal(string text)
    {
        var i = text[0] == '-' ? 1 : 0;
        var intDigits = 0;
        while (i < text.Length && text[i] is >= '0' and <= '9') { i++; intDigits++; }
        if (intDigits == 0) return false;
        if (i == text.Length) return true;
        if (text[i] != '.') return false;
        i++;
        var fracDigits = 0;
        while (i < text.Length && text[i] is >= '0' and <= '9') { i++; fracDigits++; }
        return fracDigits > 0 && i == text.Length;
    }

    private static JsonException Invalid() =>
        new("amount must be a decimal number or an exact decimal string with at most two fractional digits.");
}
