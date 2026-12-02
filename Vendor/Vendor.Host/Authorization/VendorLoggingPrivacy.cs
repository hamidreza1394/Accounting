using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// D-127 privacy for EF Core logging. A SQL Server unique-index violation (error 2601/2627) quotes the duplicate
/// key value in its message, e.g. a customer's <c>NationalId</c> or <c>NationalCode</c>. EF Core writes that
/// exception text itself through two categories before any endpoint can intervene:
/// <c>Microsoft.EntityFrameworkCore.Update</c> (<c>SaveChangesFailed</c>) and
/// <c>Microsoft.EntityFrameworkCore.Database.Command</c> (<c>CommandError</c>).
/// In Production both categories are switched off for every provider and every level, so the value cannot be
/// written even when an operator lowers the minimum level to Debug or Trace. Handled conflicts are still logged by
/// <see cref="VendorUniqueConflictLog"/> with the table and index name only. Development and Test keep the normal
/// EF Core logging (their data is synthetic); the reduction is deliberately not applied there.
/// </summary>
public static class VendorLoggingPrivacy
{
    /// <summary>EF Core categories whose entries carry exception text that can quote a duplicate key value.</summary>
    public static readonly IReadOnlyList<string> SuppressedEfCategories =
    [
        "Microsoft.EntityFrameworkCore.Update",
        "Microsoft.EntityFrameworkCore.Database.Command"
    ];

    /// <summary>True only for the Production environment.</summary>
    public static bool ShouldSuppressSensitiveEfLogging(IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return environment.IsProduction();
    }

    /// <summary>Applies the Production-only suppression; a no-op in every other environment.</summary>
    public static ILoggingBuilder ConfigureSensitiveEfLogging(ILoggingBuilder logging, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(logging);
        return ShouldSuppressSensitiveEfLogging(environment) ? SuppressSensitiveEfCategories(logging) : logging;
    }

    /// <summary>Unconditionally switches the sensitive EF Core categories off (all providers, all levels).</summary>
    public static ILoggingBuilder SuppressSensitiveEfCategories(ILoggingBuilder logging)
    {
        ArgumentNullException.ThrowIfNull(logging);
        foreach (var category in SuppressedEfCategories) logging.AddFilter(category, LogLevel.None);
        return logging;
    }
}
