using System;

namespace Faranou.Vendor.Host.Errors;

/// <summary>
/// A fully resolved, safe-to-publish error description. The technical exception stays server-side;
/// this record is everything that may cross the API boundary (and the client).
/// </summary>
/// <param name="Code">Stable machine code (snake_case). The heart of the contract.</param>
/// <param name="Category">The stable detector-category (e.g. <c>database</c>, <c>network</c>).</param>
/// <param name="Severity">How serious this is from the operator's point of view.</param>
/// <param name="Status">HTTP status to write.</param>
/// <param name="IsRetryable">Whether a client may reasonably retry (transient) — false otherwise.</param>
/// <param name="UserMessage">Persian, safe-to-show message. Never contains technical exception text.</param>
/// <param name="SuggestedAction">Persian, safe-to-show operator action.</param>
/// <param name="Source">The producing component/host (e.g. <c>Vendor</c>).</param>
public sealed record ErrorClassification(
    string Code,
    ErrorCategory Category,
    ErrorSeverity Severity,
    int Status,
    bool IsRetryable,
    string UserMessage,
    string SuggestedAction,
    string Source);
