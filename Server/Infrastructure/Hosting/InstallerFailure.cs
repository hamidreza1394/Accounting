using System.Security.Cryptography;
using Infrastructure.Errors;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Hosting;

/// <summary>
/// Stable, contract-based failure reporting for the official install/upgrade commands
/// (<c>--upgrade</c> / <c>--migrate</c> / <c>--schema-status</c> and the Development startup upgrade).
/// Every failure prints: a stable snake_case code (from the shared ErrorCatalog), a Persian user
/// message, a suggested action and a server-generated correlation ID. Technical details never
/// cross the console boundary — the exception stays server-side — and the safe log carries a
/// fixed-shape line (FailureId + code + step; no exception text). Nothing here ever recommends
/// db_owner/db_ddladmin or an elevated role for the Runtime identity.
/// </summary>
public static class InstallerFailure
{
    /// <summary>Server-generated correlation ID (32 lowercase hex characters, matching the API contract).</summary>
    public static string NewCorrelationId() =>
        System.Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    /// <summary>
    /// Writes the failure block and returns the correlation ID. Never includes exception text, SQL,
    /// connection strings or credentials; <paramref name="detail"/> is a fixed, structured tag
    /// (e.g. the failing context name), never free text.
    /// </summary>
    public static string Report(
        TextWriter output,
        string tag,
        string code,
        ILogger? logger = null,
        string? detail = null)
    {
        var classification = ErrorCatalog.Resolve(code);
        var correlationId = NewCorrelationId();
        var detailPart = string.IsNullOrWhiteSpace(detail) ? string.Empty : $" [{detail}]";
        output.WriteLine($"{tag} STOPPED [{classification.Code}]: {classification.UserMessage}{detailPart}");
        output.WriteLine($"{tag} اقدام پیشنهادی: {classification.SuggestedAction}");
        output.WriteLine($"{tag} TrackingId: {correlationId}");
        logger?.LogWarning(
            "Installer stopped. FailureId={FailureId}; Code={Code}; Step={Step}.",
            correlationId,
            classification.Code,
            string.IsNullOrWhiteSpace(detail) ? "unknown" : detail);
        return correlationId;
    }
}
