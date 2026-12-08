using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Faranou.Modules.Trade.Application.Proformas;

/// <summary>
/// Proforma numbers travel as JSON strings, because a JavaScript client cannot hold a long decimal in a Number
/// without changing it. A request may still send a plain JSON number. Anything <see cref="decimal" /> cannot hold
/// exactly (it would round silently) is rejected.
/// </summary>
public sealed class ExactDecimalJsonConverter : JsonConverter<decimal>
{
    private const string Format = "0.############################";
    private const int MaxDigits = 29;
    private const int MaxScale = 28;

    public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString(),
            JsonTokenType.Number => Encoding.UTF8.GetString(reader.ValueSpan),
            _ => null,
        };
        // A JSON number may use an exponent; a string stays a plain decimal.
        if (reader.TokenType == JsonTokenType.Number && text is not null)
        {
            text = ExpandExponent(text);
        }

        return text is not null &&
               decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) &&
               value.ToString(Format, CultureInfo.InvariantCulture) == Canonical(text)
            ? value
            : throw new JsonException("The value is not an exact decimal number.");
    }

    public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.ToString(Format, CultureInfo.InvariantCulture));
    }

    // "1.25E+3" as "1250"; null when the value is outside what decimal can hold. The zeros of the mantissa are
    // weighed against the exponent first, and nothing longer than a decimal is ever built.
    private static string? ExpandExponent(string text)
    {
        var mark = text.IndexOfAny(['e', 'E']);
        if (mark < 0)
        {
            return text;
        }

        var negative = text.StartsWith('-');
        var mantissa = text[(negative ? 1 : 0)..mark];
        var dot = mantissa.IndexOf('.', StringComparison.Ordinal);
        var all = mantissa.Replace(".", string.Empty, StringComparison.Ordinal);
        var digits = all.TrimStart('0');
        var leadingZeros = all.Length - digits.Length;
        digits = digits.TrimEnd('0');
        if (digits.Length == 0)
        {
            return "0";
        }

        if (!int.TryParse(text.AsSpan(mark + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var exponent))
        {
            return null;
        }

        // Where the decimal point stands, counted from the first significant digit.
        var position = (long)(dot < 0 ? mantissa.Length : dot) - leadingZeros + exponent;
        if (digits.Length > MaxDigits || position > MaxDigits || digits.Length - position > MaxScale)
        {
            return null;
        }

        var point = (int)position;
        var plain = point <= 0 ? "0." + new string('0', -point) + digits
            : point >= digits.Length ? digits + new string('0', point - digits.Length)
            : digits[..point] + "." + digits[point..];
        return negative ? "-" + plain : plain;
    }

    // The input without the zeros that carry no value, so that "007.50" compares equal to 7.5.
    private static string Canonical(string text)
    {
        var negative = text.StartsWith('-');
        var digits = text.TrimStart('-', '+');
        var dot = digits.IndexOf('.', StringComparison.Ordinal);
        var whole = (dot < 0 ? digits : digits[..dot]).TrimStart('0');
        var fraction = dot < 0 ? string.Empty : digits[(dot + 1)..].TrimEnd('0');
        var canonical = (whole.Length == 0 ? "0" : whole) + (fraction.Length == 0 ? string.Empty : "." + fraction);
        return negative && canonical != "0" ? "-" + canonical : canonical;
    }
}
