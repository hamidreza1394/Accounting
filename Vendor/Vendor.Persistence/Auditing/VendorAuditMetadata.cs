using System.Text.Encodings.Web;
using System.Text.Json;

namespace Faranou.Vendor.Persistence.Auditing;

/// <summary>
/// Approval rules for the optional <see cref="VendorAuditEvent.MetadataJson"/> of an audit event.
/// The chain is metadata-only by default; the only approved payload is a small, flat, allow-listed
/// object carrying non-sensitive change context (e.g. an operator reason plus the previous/new value
/// of a numeric limit). The allow-list bounds STRUCTURE only (keys, lengths, types); the free-text
/// <c>reason</c> is operator input and is NOT scanned for PII — callers must not put secrets, tokens
/// or personal data into it, and the verifier rejects any other shape. Payloads and free-form blobs
/// stay rejected, so the chain verifier can keep failing closed on anything unapproved.
/// </summary>
public static class VendorAuditMetadata
{
    /// <summary>Hard ceiling for one metadata document.</summary>
    public const int MaxJsonChars = 500;

    /// <summary>
    /// The approved keys. <c>installationId</c> and <c>registrationId</c> carry the evidence
    /// reference of a recorded installation confirmation (D-171 §4): opaque identifiers, never
    /// tokens, keys or payload data, so the confirmed fact stays traceable in the chain.
    /// </summary>
    private static readonly string[] AllowedKeys =
        ["field", "from", "installationId", "plan", "reason", "registrationId", "to"];

    /// <summary>
    /// The canonical writer keeps non-ASCII (e.g. Persian reasons) literal instead of \uXXXX
    /// escapes: with the default encoder a 200-character Persian reason expands past the 500-char
    /// ceiling and would be silently dropped from the mandatory audit context. JSON-required escapes
    /// (quote, backslash, control characters) are still applied.
    /// </summary>
    private static readonly JsonWriterOptions CanonicalWriterOptions =
        new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Validates <paramref name="json"/> and returns the canonical form (fixed key order) to persist.
    /// NULL is approved as-is (legacy events carry no metadata). Returns false for anything else.
    /// </summary>
    public static bool TryNormalize(string? json, out string? normalized)
    {
        normalized = null;
        if (json is null) return true;
        if (json.Length is 0 or > MaxJsonChars) return false;

        JsonDocument document;
        try { document = JsonDocument.Parse(json); }
        catch (JsonException) { return false; }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? field = null, plan = null, reason = null;
            string? from = null, to = null, installationId = null, registrationId = null;

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!AllowedKeys.Contains(property.Name, StringComparer.Ordinal) || !seen.Add(property.Name))
                    return false;

                switch (property.Name)
                {
                    case "field":
                        if (!TryReadBoundedText(property.Value, 64, allowNumber: false, out field)) return false;
                        break;
                    case "plan":
                        if (!TryReadBoundedText(property.Value, 32, allowNumber: false, out plan)) return false;
                        break;
                    case "reason":
                        if (!TryReadBoundedText(property.Value, 200, allowNumber: false, out reason)) return false;
                        break;
                    case "from":
                        if (!TryReadBoundedText(property.Value, 64, allowNumber: true, out from)) return false;
                        break;
                    case "installationId":
                        if (!TryReadBoundedText(property.Value, 64, allowNumber: false, out installationId)) return false;
                        break;
                    case "registrationId":
                        if (!TryReadBoundedText(property.Value, 64, allowNumber: false, out registrationId)) return false;
                        break;
                    case "to":
                        if (!TryReadBoundedText(property.Value, 64, allowNumber: true, out to)) return false;
                        break;
                    default:
                        return false;
                }
            }

            if (seen.Count == 0) return false;
            if (field is not null && field.Length is 0) return false;
            if (plan is not null && plan.Length is 0) return false;
            if (reason is not null && reason.Trim().Length == 0) return false;
            if (installationId is not null && installationId.Length == 0) return false;
            if (registrationId is not null && registrationId.Length == 0) return false;

            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, CanonicalWriterOptions))
            {
                writer.WriteStartObject();
                if (field is not null) writer.WriteString("field", field);
                if (from is not null) writer.WriteString("from", from);
                if (installationId is not null) writer.WriteString("installationId", installationId);
                if (plan is not null) writer.WriteString("plan", plan);
                if (reason is not null) writer.WriteString("reason", reason);
                if (registrationId is not null) writer.WriteString("registrationId", registrationId);
                if (to is not null) writer.WriteString("to", to);
                writer.WriteEndObject();
            }

            var canonical = System.Text.Encoding.UTF8.GetString(stream.ToArray());
            if (canonical.Length > MaxJsonChars) return false;
            normalized = canonical;
            return true;
        }
    }

    /// <summary>True when the document is absent or approved by <see cref="TryNormalize"/>.</summary>
    public static bool IsApproved(string? json) => TryNormalize(json, out _);

    private static bool TryReadBoundedText(JsonElement value, int maxLength, bool allowNumber, out string? result)
    {
        result = null;
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                var text = value.GetString();
                if (text is null || text.Length > maxLength) return false;
                if (text.Any(character => char.IsControl(character) && character is not ('\t' or '\n' or '\r')))
                    return false;
                result = text;
                return true;
            case JsonValueKind.Number when allowNumber:
                if (!value.TryGetInt64(out var number) || number is < -1_000_000_000 or > 1_000_000_000)
                    return false;
                result = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return true;
            default:
                return false;
        }
    }
}
