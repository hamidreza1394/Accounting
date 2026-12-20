using System.ComponentModel;
using System.Net.Sockets;
using System.Security.Authentication;
using Faranou.Vendor.Host.Errors;
using Microsoft.Data.SqlClient;

namespace Faranou.Vendor.Host.DatabaseRecovery;

/// <summary>
/// Non-secret, structured diagnosis of a database or local-store failure. Never carries SQL
/// error text, exception <c>Message</c>/<c>ToString()</c>, server paths from SQL or connection strings;
/// only stable catalog codes, static Persian guidance and numeric SQL error identifiers.
/// </summary>
public sealed record RecoveryFailure(
    string Code,
    string Category,
    string Severity,
    int Status,
    bool IsRetryable,
    string UserMessage,
    string SuggestedAction,
    int[] SqlErrorNumbers,
    int? SqlNumber,
    int? SqlClass,
    int? SqlState);

/// <summary>
/// Classifies SQL Server and local permission failures using ONLY structured exception fields:
/// <see cref="SqlException.Number"/>, <see cref="SqlException.Class"/>, <see cref="SqlException.State"/>,
/// every <c>Errors[*].Number</c>, inner <see cref="Win32Exception.NativeErrorCode"/> and
/// <see cref="SocketException.SocketErrorCode"/>/<see cref="SocketException.ErrorCode"/>.
/// Message text and <c>ToString()</c> are never inspected anywhere in this class.
/// </summary>
internal static class SqlFailureDiagnosis
{
    internal const string UnavailableCode = "database_unavailable";

    private static readonly int[] AuthNumbers = [18456, 18452, 18470, 18487, 18488];
    private static readonly int[] InstanceNumbers = [26, 40];
    private static readonly int[] TimeoutNumbers = [-2, 258];
    private static readonly int[] NetworkNumbers = [53, 2, 10060, 11001, -1, 10061, 11002, 11003, 11004, 10050, 10051, 10065];
    private static readonly int[] ClosedNumbers = [233, 10054];
    private static readonly int[] TargetAccessNumbers = [4060, 916, 4064];
    private static readonly int[] PermissionNumbers = [262, 229, 15247, 230, 297, 300, 2760];
    private static readonly int[] FileNumbers = [5170, 5133, 5120, 1802];
    private static readonly int[] DiskNumbers = [1105, 9002];

    private static readonly int[] Win32NetworkCodes = [53, 2, 121, 1225, 10060, 10061, 11001];

    /// <summary>Maps an exception chain to a stable, catalog-backed failure without reading text.</summary>
    public static RecoveryFailure Classify(Exception exception, bool preferDdlPermissionCode = false)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var sqlNumbers = new HashSet<int>();
        var firstSqlNumber = (int?)null;
        var maxClass = (int?)null;
        var state = (int?)null;
        var sawSqlException = false;
        var hasPermissionDeniedType = false;
        var win32Codes = new List<int>();
        var socketCodes = new List<SocketError>();
        var sawSocketTimeout = false;
        var sawTlsAuthException = false;

        var depth = 0;
        for (Exception? current = exception; current is not null && depth < 32; current = current.InnerException, depth++)
        {
            switch (current)
            {
                case SqlException sql:
                    sawSqlException = true;
                    firstSqlNumber ??= sql.Number;
                    sqlNumbers.Add(sql.Number);
                    maxClass = Math.Max(maxClass ?? 0, sql.Class);
                    state ??= sql.State;
                    foreach (SqlError error in sql.Errors)
                    {
                        sqlNumbers.Add(error.Number);
                        maxClass = Math.Max(maxClass ?? 0, error.Class);
                    }
                    break;

                case SocketException socket:
                    // SocketException derives from Win32Exception; match the derived type first.
                    socketCodes.Add(socket.SocketErrorCode);
                    win32Codes.Add(socket.ErrorCode);
                    if (socket.SocketErrorCode == SocketError.TimedOut)
                    {
                        sawSocketTimeout = true;
                    }
                    break;

                case Win32Exception win32:
                    win32Codes.Add(win32.NativeErrorCode);
                    if (win32.NativeErrorCode == 5)
                    {
                        hasPermissionDeniedType = true;
                    }
                    break;

                case UnauthorizedAccessException:
                    hasPermissionDeniedType = true;
                    break;

                case AuthenticationException:
                    sawTlsAuthException = true;
                    break;
            }
        }

        var orderedNumbers = sqlNumbers.OrderBy(number => number).ToArray();

        if (ContainsAny(orderedNumbers, AuthNumbers))
        {
            return FromCatalog(ErrorCatalog.DatabaseAuthenticationFailed, orderedNumbers, firstSqlNumber, maxClass, state);
        }

        if (ContainsAny(orderedNumbers, TimeoutNumbers))
        {
            return FromCatalog(ErrorCatalog.DatabaseTimeout, orderedNumbers, firstSqlNumber, maxClass, state);
        }

        if (ContainsAny(orderedNumbers, InstanceNumbers))
        {
            return FromCatalog(ErrorCatalog.DatabaseInstanceNotFound, orderedNumbers, firstSqlNumber, maxClass, state);
        }

        if (ContainsAny(orderedNumbers, NetworkNumbers) || (sqlNumbers.Contains(0) && maxClass is >= 20) ||
            win32Codes.Any(Win32NetworkCodes.Contains) ||
            socketCodes.Any(IsNetworkSocketFailure))
        {
            return FromCatalog(ErrorCatalog.DatabaseUnavailable, orderedNumbers, firstSqlNumber, maxClass, state);
        }

        if (ContainsAny(orderedNumbers, ClosedNumbers))
        {
            return FromCatalog(ErrorCatalog.DatabaseConnectionClosed, orderedNumbers, firstSqlNumber, maxClass, state);
        }

        if (ContainsAny(orderedNumbers, TargetAccessNumbers))
        {
            return FromCatalog(ErrorCatalog.DatabaseAccessDenied, orderedNumbers, firstSqlNumber, maxClass, state);
        }

        if (ContainsAny(orderedNumbers, PermissionNumbers))
        {
            var code = preferDdlPermissionCode && sqlNumbers.Any(n => n is 262 or 2760)
                ? ErrorCatalog.DdlPermissionDenied
                : ErrorCatalog.DatabasePermissionDenied;
            return FromCatalog(code, orderedNumbers, firstSqlNumber, maxClass, state);
        }

        if (ContainsAny(orderedNumbers, DiskNumbers))
        {
            return FromCatalog(ErrorCatalog.DatabaseDiskFull, orderedNumbers, firstSqlNumber, maxClass, state);
        }

        if (ContainsAny(orderedNumbers, FileNumbers))
        {
            return FromCatalog(ErrorCatalog.DatabaseFileError, orderedNumbers, firstSqlNumber, maxClass, state);
        }

        if (sawSqlException)
        {
            return FromCatalog(ErrorCatalog.DatabaseError, orderedNumbers, firstSqlNumber, maxClass, state);
        }

        // Non-SQL transport failures (without a SqlException in the chain): structured socket/timeout flags only.
        if (sawSocketTimeout || socketCodes.Contains(SocketError.TimedOut))
        {
            return FromCatalog(ErrorCatalog.NetworkTimeout, orderedNumbers, null, null, null);
        }

        if (sawTlsAuthException)
        {
            return FromCatalog(ErrorCatalog.NetworkTlsUntrusted, orderedNumbers, null, null, null);
        }

        if (hasPermissionDeniedType)
        {
            var code = preferDdlPermissionCode ? ErrorCatalog.DdlPermissionDenied : ErrorCatalog.WindowsPermissionDenied;
            return FromCatalog(code, orderedNumbers, null, null, null);
        }

        return FromCatalog(ErrorCatalog.InternalError, orderedNumbers, null, null, null);
    }

    /// <summary>
    /// Whether a failure while opening <c>master</c> occurred BEFORE a SQL Server session could answer.
    /// An authentication error (18456) or a server-side SQL error proves TCP and the SQL Server endpoint
    /// answered, so network/instance reachability is reported as reached and authentication/database fails next.
    /// </summary>
    public static bool IsNetworkStageFailure(RecoveryFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return failure.Code is
            ErrorCatalog.DatabaseUnavailable or
            ErrorCatalog.DatabaseInstanceNotFound or
            ErrorCatalog.DatabaseConnectionClosed or
            ErrorCatalog.DatabaseTimeout or
            ErrorCatalog.NetworkTimeout or
            ErrorCatalog.NetworkUnavailable;
    }

    public static RecoveryFailure FromCatalog(
        string code,
        int[]? sqlErrorNumbers = null,
        int? sqlNumber = null,
        int? sqlClass = null,
        int? sqlState = null,
        string? userMessageOverride = null,
        string? suggestedActionOverride = null)
    {
        var info = ErrorCatalog.Resolve(code);
        return new RecoveryFailure(
            info.Code,
            ErrorCategoryNames.Code(info.Category),
            ErrorSeverityNames.Code(info.Severity),
            info.Status,
            info.IsRetryable,
            userMessageOverride ?? info.UserMessage,
            suggestedActionOverride ?? info.SuggestedAction,
            sqlErrorNumbers ?? [],
            sqlNumber,
            sqlClass,
            sqlState);
    }

    /// <summary>Maps codes returned by <see cref="Faranou.Vendor.Host.Schema.VendorSchemaService.ApplyAsync"/> to safe text.</summary>
    public static RecoveryFailure FromApplyResult(string? errorCode, int[]? sqlErrorNumbers = null)
    {
        return errorCode switch
        {
            ErrorCatalog.DatabaseNotProvenVendor => FromCatalog(ErrorCatalog.DatabaseNotProvenVendor, sqlErrorNumbers),
            ErrorCatalog.DestructiveMigrationRequiresReview => FromCatalog(ErrorCatalog.DestructiveMigrationRequiresReview, sqlErrorNumbers),
            ErrorCatalog.DdlPermissionDenied => FromCatalog(ErrorCatalog.DdlPermissionDenied, sqlErrorNumbers),
            ErrorCatalog.MigrationTargetMismatch => FromCatalog(ErrorCatalog.MigrationTargetMismatch, sqlErrorNumbers),
            ErrorCatalog.MigrationTargetRejected => FromCatalog(ErrorCatalog.MigrationTargetRejected, sqlErrorNumbers),
            ErrorCatalog.MigrationTargetUnavailable => FromCatalog(ErrorCatalog.MigrationTargetUnavailable, sqlErrorNumbers),
            ErrorCatalog.MigrationTargetUnproven => FromCatalog(ErrorCatalog.MigrationTargetUnproven, sqlErrorNumbers),
            ErrorCatalog.MigrationVerificationFailed => FromCatalog(ErrorCatalog.MigrationVerificationFailed, sqlErrorNumbers),
            ErrorCatalog.MigrationRuntimeNotUpdated => FromCatalog(ErrorCatalog.MigrationRuntimeNotUpdated, sqlErrorNumbers),
            ErrorCatalog.SchemaStateUnavailable => FromCatalog(ErrorCatalog.SchemaStateUnavailable, sqlErrorNumbers),
            _ => FromCatalog(ErrorCatalog.MigrationFailed, sqlErrorNumbers),
        };
    }

    private static bool ContainsAny(IEnumerable<int> source, IEnumerable<int> candidates) => source.Any(candidates.Contains);

    private static bool IsNetworkSocketFailure(SocketError code) => code is
        SocketError.HostNotFound or
        SocketError.NoData or
        SocketError.TryAgain or
        SocketError.ConnectionRefused or
        SocketError.TimedOut or
        SocketError.NetworkUnreachable or
        SocketError.HostUnreachable or
        SocketError.ConnectionReset or
        SocketError.ConnectionAborted;
}
