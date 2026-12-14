using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Faranou.Vendor.Host.Errors;

/// <summary>
/// The single place that turns an <see cref="ErrorClassification"/> into an HTTP response.
/// The API answer is an RFC 9457 ProblemDetails-style body with the stable error fields alongside
/// <c>title</c>/<c>detail</c>/<c>status</c>, so existing clients keep working while the new
/// fields are free for a future client to consume.
/// </summary>
public static class ApiErrorResponses
{
    /// <summary>HttpContext.Items key for the per-request correlation id.</summary>
    public const string CorrelationIdItemKey = "Faranou.Vendor.CorrelationId";

    /// <summary>Response header that carries the same id.</summary>
    public const string CorrelationIdHeader = "X-Correlation-Id";

    /// <summary>
    /// Web JSON defaults: camelCase, no indentation, non-ASCII text (Persian messages) written
    /// verbatim. The body is a fully server-generated ProblemDetails document (static Persian catalog
    /// text, hex correlation id, invariant timestamp) that is never reflected into HTML or a script
    /// context, so nothing user-controlled is at risk of being unescaped. Nothing in this body
    /// may ever carry exception text, path data or any other user-controlled string; if that
    /// ever changes, this encoder must be reconsidered.
    /// </summary>
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Returns the correlation id of this request, creating and storing one if needed. The id is
    /// always server-generated (a fresh <c>N</c>-hex GUID): caller-controlled headers are never
    /// trusted and never logged.
    /// </summary>
    public static string GetOrCreateCorrelationId(HttpContext context)
    {
        if (context.Items.TryGetValue(CorrelationIdItemKey, out var existing) &&
            existing is string existingId &&
            existingId.Length == 32 &&
            IsHex(existingId))
        {
            return existingId;
        }

        var generated = Guid.NewGuid().ToString("N");
        context.Items[CorrelationIdItemKey] = generated;
        return generated;
    }

    /// <summary>
    /// The stable JSON body of an API error: <c>title</c>/<c>detail</c>/<c>status</c> keep the
    /// existing client contract; the extra fields carry the stable code and the correlation id.
    /// </summary>
    public static Dictionary<string, object?> BuildBody(ErrorClassification classification, string correlationId)
    {
        var timestamp = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        return new Dictionary<string, object?>
        {
            ["title"] = classification.UserMessage,
            ["status"] = classification.Status,
            ["detail"] = classification.Code,
            ["errorCode"] = classification.Code,
            ["category"] = ErrorCategoryNames.Code(classification.Category),
            ["severity"] = ErrorSeverityNames.Code(classification.Severity),
            ["userMessage"] = classification.UserMessage,
            ["suggestedAction"] = classification.SuggestedAction,
            ["correlationId"] = correlationId,
            ["isRetryable"] = classification.IsRetryable,
            ["timestamp"] = timestamp,
            ["source"] = classification.Source,
        };
    }

    /// <summary>
    /// Sets the shared response headers of an error contract response. Called after
    /// <c>Response.Clear()</c> so it never inherits a buffered header.
    /// </summary>
    public static void ApplyHeaders(HttpContext context, ErrorClassification classification, string correlationId)
    {
        // A previous Retry-After may have leaked in from an earlier middleware or endpoint; an
        // error response that is never retryable must never keep it.
        context.Response.Headers.Remove("Retry-After");

        // Cache-Control must not leak a previous value; clear it first.
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers[CorrelationIdHeader] = correlationId;
        context.Response.Headers.Pragma = "no-cache";

        // Retry-After is only ever sent for genuinely retryable failures with a server status:
        // a client that should never retry learns that by the absence of the header, not by a wait.
        if (classification.IsRetryable && classification.Status >= StatusCodes.Status500InternalServerError)
        {
            context.Response.Headers.RetryAfter = "30";
        }
    }

    /// <summary>
    /// Writes the ProblemDetails-style response for an API failure. The body never contains
    /// the exception, stack trace, SQL text, connection strings or any user data.
    /// </summary>
    /// <param name="messageOverride">
    /// Optional, caller-owned Persian message used for the triggering state (e.g. the sign-in
    /// variant of the required-schema code). The catalog remains the source of truth for every
    /// other field; the override never changes the code, category, severity or status.
    /// </param>
    public static async Task WriteProblemAsync(HttpContext context, ErrorClassification classification, string correlationId, string? messageOverride = null)
    {
        // A response that already started cannot safely be replaced; a second body would
        // corrupt the response. The caller is expected to have aborted instead.
        if (context.Response.HasStarted)
        {
            return;
        }

        if (messageOverride is not null)
        {
            classification = classification with { UserMessage = messageOverride };
        }

        ApplyHeaders(context, classification, correlationId);

        context.Response.StatusCode = classification.Status;
        context.Response.ContentType = "application/problem+json";

        await context.Response.WriteAsync(
            JsonSerializer.Serialize(BuildBody(classification, correlationId), JsonOptions),
            Encoding.UTF8);
    }

    /// <summary>
    /// Writes the plain-text error body for non-API (page) failures: a generic message and a
    /// reference id that the user can hand to support.
    /// </summary>
    public static async Task WritePlainErrorAsync(HttpContext context, string correlationId, ErrorClassification? classification = null)
    {
        // A response that already started cannot safely be replaced.
        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.Headers.Remove("Retry-After");
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
        context.Response.Headers[CorrelationIdHeader] = correlationId;
        context.Response.Headers.ContentType = "text/plain; charset=utf-8";

        if (classification is { IsRetryable: true, Status: >= StatusCodes.Status500InternalServerError })
        {
            context.Response.Headers.RetryAfter = "30";
        }

        await context.Response.WriteAsync($"An unexpected error occurred. Reference: {correlationId}.", Encoding.UTF8);
    }

    private static bool IsHex(string value)
    {
        foreach (var character in value)
        {
            if (!Uri.IsHexDigit(character))
            {
                return false;
            }
        }

        return true;
    }
}
