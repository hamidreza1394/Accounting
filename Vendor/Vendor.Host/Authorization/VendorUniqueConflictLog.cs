using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Structured log for a handled SQL Server unique-index conflict (D-127 privacy). EF Core's own
/// SaveChangesFailed/CommandError events are not emitted (VendorLoggingPrivacy) because the SQL Server 2601/2627 message
/// quotes the duplicate key value (possibly a national code); handlers log here instead with the table and
/// index name only. The exception message and SQL text are never written.
/// </summary>
public static class VendorUniqueConflictLog
{
    private static readonly Regex IndexNamePattern = new(
        "'((?:IX|PK|AK|UQ)_[A-Za-z0-9_]{1,128})'",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static readonly Action<ILogger, string, string, Exception?> Message =
        LoggerMessage.Define<string, string>(LogLevel.Information,
            new EventId(4128, "VendorUniqueConstraintConflict"),
            "Unique constraint conflict on {Table} ({IndexName}); handled as a conflict.");

    /// <summary>Extracts only identifier-shaped constraint/index names; never returns message text.</summary>
    public static (string Table, string IndexName) Describe(DbUpdateException exception)
    {
        string indexName;
        try
        {
            var match = IndexNamePattern.Match(exception.GetBaseException().Message);
            indexName = match.Success ? match.Groups[1].Value : "unknown";
        }
        catch (RegexMatchTimeoutException)
        {
            indexName = "unknown";
        }

        var parts = indexName.Split('_');
        var table = parts.Length > 1 && parts[1].StartsWith("Vendor", StringComparison.Ordinal) ? parts[1] : "unknown";
        return (table, indexName);
    }

    public static void Log(ILogger? logger, DbUpdateException exception)
    {
        if (logger is null) return;
        var (table, indexName) = Describe(exception);
        Message(logger, table, indexName, null);
    }

    public static void Log(HttpContext context, string category, DbUpdateException exception) =>
        Log(context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger(category), exception);
}
