using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Security;
using System.Security.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Infrastructure.Errors;

/// <summary>
/// Classifies a failure with reliable exception types and structured SQL Server error numbers —
/// never by guessing from exception message text. An unknown error is answered with
/// <see cref="ErrorCatalog.InternalError"/> and is never re-labelled as a known category.
/// </summary>
public static class ErrorClassifier
{
    /// <summary>The stable source component name written into the response.</summary>
    public static ErrorClassification Classify(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        // Client errors (malformed body, payload over the cap) preserve the framework status and
        // must never be logged as Error-level server faults.
        if (exception is BadHttpRequestException bad)
        {
            return ErrorCatalog.Resolve(ErrorCatalog.BadRequest, bad.StatusCode);
        }

        string? bestCode = null;
        int bestPriority = int.MaxValue;

        for (var current = exception; current is not null; current = current.InnerException)
        {
            var (code, priority) = MapType(current);
            if (code is null)
            {
                continue;
            }

            if (priority < bestPriority)
            {
                bestCode = code;
                bestPriority = priority;
            }
        }

        return ErrorCatalog.Resolve(bestCode ?? ErrorCatalog.InternalError);
    }

    /// <summary>
    /// Returns the stable code and the precedence (lower wins). Only exception types that carry
    /// structured information are mapped here; anything else returns <c>(null, 0)</c>.
    /// </summary>
    private static (string? Code, int Priority) MapType(Exception exception) => exception switch
    {
        DbUpdateConcurrencyException _ => (ErrorCatalog.ConcurrencyConflict, 2),
        UnauthorizedAccessException _ => (ErrorCatalog.WindowsPermissionDenied, 3),
        SqlException sql => (SqlErrorClassifier.MapNumber(sql.Number, sql.Class) ?? ErrorCatalog.DatabaseError, 4),
        _ when exception is OptionsValidationException =>
            (ErrorCatalog.ConfigInvalid, 5),
        HttpRequestException _ => (ErrorCatalog.NetworkUnavailable, 6),
        SocketException _ => (ErrorCatalog.NetworkUnavailable, 6),
        TimeoutException _ => (ErrorCatalog.NetworkTimeout, 7),
        AuthenticationException _ => (MapAuthentication(exception), 8),
        DbUpdateException _ => (ErrorCatalog.DatabaseError, 9),
        IOException _ => (ErrorCatalog.FileSystemError, 10),
        _ => (null, 0),
    };

    /// <summary>
    /// A trust-store style failure (certificate/trust/handshake/TLS) is a network/TLS failure; any
    /// other AuthenticationException is treated as an authentication failure. The message check is
    /// the same narrow one the existing setup classifier uses.
    /// </summary>
    private static string MapAuthentication(Exception exception)
    {
        var message = exception.Message ?? string.Empty;
        if (message.Contains("certificate", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("trust", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("handshake", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("tls", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("ssl", StringComparison.OrdinalIgnoreCase))
        {
            return ErrorCatalog.NetworkTlsUntrusted;
        }

        return ErrorCatalog.AuthenticationFailed;
    }
}
