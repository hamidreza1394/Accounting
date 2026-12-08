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

    public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString(),
            JsonTokenType.Number => Encoding.UTF8.GetString(reader.ValueSpan),
            _ => null,
        };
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
