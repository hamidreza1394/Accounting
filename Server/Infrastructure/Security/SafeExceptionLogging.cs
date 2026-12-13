using Infrastructure.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Security;

/// <summary>
/// Logs only server-generated failure identifiers and fixed diagnostic metadata. The failure
/// id of a request is the same id that is sent to the client (header + body), so support can
/// correlate the log line with the user-visible reference. No exception object, message text,
/// path, route metadata, TraceIdentifier or caller-controlled header value is ever logged.
/// </summary>
public static class SafeExceptionLogging
{
    public static void LogRequestFailure(ILogger logger, HttpContext context, Exception? exception)
    {
        var method = context.Request.Method switch
        {
            "GET" => "GET",
            "POST" => "POST",
            "PUT" => "PUT",
            "PATCH" => "PATCH",
            "DELETE" => "DELETE",
            "HEAD" => "HEAD",
            "OPTIONS" => "OPTIONS",
            _ => "OTHER",
        };

        var failureId = ApiErrorResponses.GetOrCreateCorrelationId(context);
        logger.LogError(new EventId(521, "UnexpectedRequestFailure"),
            "Unexpected request failure. FailureId={FailureId}; Method={Method}; ExceptionType={ExceptionType}.",
            failureId, method, exception?.GetType().FullName ?? "unknown");
    }
}
