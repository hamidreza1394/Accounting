using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Infrastructure.Errors;

/// <summary>
/// Classifies a failure with reliable, structured information — never by guessing from exception
/// message text. An unknown error is answered with <see cref="ErrorCatalog.InternalError"/> and
/// is never re-labelled as a known category. A bare <see cref="TimeoutException"/>, which carries
/// no evidence about what timed out (network, database, file system, internal operation), is never
/// reported as a network (or any other) error;
/// timed-out network operations are surfaced by their own transport exceptions (<see cref="SocketException"/>
/// with <see cref="SocketError.TimedOut"/>, or <see cref="HttpRequestException"/> with a known
/// structured error) and are classified there.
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
        HttpRequestException http => (MapHttp(http), 6),
        SocketException socket => (MapSocket(socket), 6),
        AuthenticationException _ => (ErrorCatalog.AuthenticationFailed, 8),
        DbUpdateException _ => (ErrorCatalog.DatabaseError, 9),
        IOException _ => (ErrorCatalog.FileSystemError, 10),
        _ => (null, 0),
    };

    /// <summary>
    /// HTTP transport failures. <see cref="HttpRequestException.HttpRequestError"/> is the
    /// structured transport signal; message text is never inspected. A TLS handshake failure
    /// (SecureConnectionError) is the only transport error reported as TLS; a user-authentication
    /// rejection is an authentication failure; every other transport ambiguity degrades to the
    /// generic, retryable network failure.
    /// </summary>
    private static string MapHttp(HttpRequestException exception) => exception.HttpRequestError switch
    {
        HttpRequestError.SecureConnectionError => ErrorCatalog.NetworkTlsUntrusted,
        HttpRequestError.UserAuthenticationError => ErrorCatalog.AuthenticationFailed,
        _ => ErrorCatalog.NetworkUnavailable,
    };

    /// <summary>
    /// A socket failure whose <see cref="SocketException.SocketErrorCode"/> says TimedOut is a
    /// genuine network timeout; every other socket failure is a generic, retryable network
    /// unavailability. The distinction is structural, not message-based.
    /// </summary>
    private static string MapSocket(SocketException exception) =>
        exception.SocketErrorCode == SocketError.TimedOut
            ? ErrorCatalog.NetworkTimeout
            : ErrorCatalog.NetworkUnavailable;
}
