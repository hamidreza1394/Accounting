namespace Infrastructure.Errors;

/// <summary>
/// Pure classification of SQL Server error numbers. Numbers and message text are read from
/// the structured <see cref="Microsoft.Data.SqlClient.SqlException"/>, never guessed from free text.
/// The same numbers as <c>DatabaseSetupErrorCatalog</c> are reused so both paths agree
/// (the setup page additionally distinguishes stages and a few code paths that are
/// specific to setup; this classifier is for the API contract).
/// </summary>
public static class SqlErrorClassifier
{
    /// <summary>
    /// Returns the stable catalog code for a SQL Server error number and class, or <c>null</c>
    /// when the number is not mapped (the caller then treats it as a generic database error).
    /// </summary>
    public static string? MapNumber(int number, int sqlClass) => number switch
    {
        18456 or 18452 or 18470 or 18487 or 18488 => ErrorCatalog.DatabaseAuthenticationFailed,
        53 or 2 or 10060 or 11001 or -1 => ErrorCatalog.DatabaseUnavailable,
        26 or 40 => ErrorCatalog.DatabaseInstanceNotFound,
        -2 or 258 => ErrorCatalog.DatabaseTimeout,
        233 or 10054 => ErrorCatalog.DatabaseConnectionClosed,
        4060 or 916 => ErrorCatalog.DatabaseAccessDenied,
        262 or 229 or 15247 => ErrorCatalog.DatabasePermissionDenied,
        5170 or 5133 or 5120 or 1802 => ErrorCatalog.DatabaseFileError,
        1105 or 9002 => ErrorCatalog.DatabaseDiskFull,
        // A deadlock victim (1205) anywhere in the stack is transient: a bounded retry at a
        // higher level is appropriate.
        1205 => ErrorCatalog.ConcurrencyConflict,
        // A unique-index violation (2601/2627) is deterministic: re-executing the same write
        // cannot succeed as long as the conflicting record exists — never auto-retried.
        2601 or 2627 => ErrorCatalog.UniqueConstraintConflict,
        // 51401 and 51402 are this code base's own signals from the application lock of the once-only copy of a
        // period's units (sp_getapplock): 51401 is a wait that timed out — a genuinely busy database, the work was
        // rolled back and nothing was written, so a later retry is the right answer; 51402 is the wait lost to a
        // deadlock, the same transient failure as SQL Server's own deadlock victims (1205). 51000 is left alone:
        // the migrations use it to refuse a destructive rollback, which must stay a plain, permanent error.
        51401 => ErrorCatalog.DatabaseBusy,
        51402 => ErrorCatalog.ConcurrencyConflict,
        // The managed SNI used on Linux reports a refused or unresolvable TCP connection
        // as number 0, severity 20 ("A network-related or instance-specific error ...").
        0 when sqlClass >= 20 => ErrorCatalog.DatabaseUnavailable,
        _ => null,
    };
}
