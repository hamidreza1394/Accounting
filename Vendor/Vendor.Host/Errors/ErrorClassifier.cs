using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using Faranou.Vendor.Host.Signing.Development;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Net.Pkcs11Interop.Common;

namespace Faranou.Vendor.Host.Errors;

/// <summary>
/// Classifies a failure with reliable, structured information — never by guessing from exception
/// message text. An unknown error is answered with <see cref="ErrorCatalog.InternalError"/> and
/// is never re-labelled as a known category.
///
/// Timeout is never guessed: a bare <see cref="TimeoutException"/>, which carries no evidence about
/// what timed out (network, database, internal operation), is never reported as a network (or any
/// other) error. A timed-out network operation surfaces through its own transport exceptions
/// (<see cref="SocketException"/> with <see cref="SocketError.TimedOut"/>, or
/// <see cref="HttpRequestException"/> with a structured <see cref="HttpRequestException.HttpRequestError"/>)
/// and is classified there. Cancellation is never classified as an error either: the middleware
/// handles <see cref="OperationCanceledException"/> at the request boundary with the 499/abort path.
///
/// A <see cref="Pkcs11Exception"/> is a hardware-security failure (HSM/token), never a network or
/// database failure; a <see cref="CryptographicException"/> is a signing-side failure, never a
/// database failure; a TLS handshake failure is never an authentication failure; a Windows permission
/// denial is never a database permission denial. A platform-unsupported exception is not guessed:
/// its cause is unknown (unrelated features throw it too), so it falls back to the internal error.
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
        DevelopmentSigningTrustConflictException _ => (ErrorCatalog.SigningTrustConflict, 1),
        DevelopmentSigningTrustRevokedException _ => (ErrorCatalog.SigningTrustRevoked, 1),
        DbUpdateConcurrencyException _ => (ErrorCatalog.ConcurrencyConflict, 2),
        UnauthorizedAccessException _ => (ErrorCatalog.WindowsPermissionDenied, 3),
        SqlException sql => (SqlErrorClassifier.MapNumber(sql.Number, sql.Class) ?? ErrorCatalog.DatabaseError, 4),
        CryptographicException _ => (ErrorCatalog.CryptoSigningFailed, 4),
        DevelopmentSigningDirectoryException _ => (ErrorCatalog.WindowsPermissionDenied, 3),
        _ when exception is OptionsValidationException =>
            (ErrorCatalog.ConfigInvalid, 5),
        Pkcs11Exception _ => (ErrorCatalog.HardwareSecurityUnavailable, 6),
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
    /// Socket failures. A timed-out connect/read/write is a network timeout (retryable); every other
    /// socket fault is a generic, retryable network failure.
    /// </summary>
    private static string MapSocket(SocketException exception) => exception.SocketErrorCode == SocketError.TimedOut
        ? ErrorCatalog.NetworkTimeout
        : ErrorCatalog.NetworkUnavailable;
}
