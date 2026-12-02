using Faranou.Vendor.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// D-127 privacy for EF Core logging. A SQL Server unique-index violation (error 2601/2627) quotes the duplicate
/// key value in its message, e.g. a customer's <c>NationalId</c> or <c>NationalCode</c>. EF Core writes that
/// exception text itself, before any endpoint can intervene, through two events:
/// <see cref="CoreEventId.SaveChangesFailed"/> (category <c>Microsoft.EntityFrameworkCore.Update</c>) and
/// <see cref="RelationalEventId.CommandError"/> (category <c>Microsoft.EntityFrameworkCore.Database.Command</c>).
/// <para>
/// Outside Development and Testing (Production, Staging and any other name: fail closed) both events are switched
/// off <b>at the source</b>, with <c>ConfigureWarnings(w =&gt; w.Ignore(...))</c> on <see cref="VendorDbContext"/>:
/// EF Core then never writes the <c>ILogger</c> entry, so no logging rule can bring it back. A logging filter was rejected because a provider-specific rule
/// (e.g. <c>Logging:Console:LogLevel:Microsoft.EntityFrameworkCore=Trace</c>) takes precedence over a category rule
/// without a provider and re-enables the entry. Every other EF Core category and event keeps the normal behavior.
/// Scope: this guarantees the <c>ILogger</c> sink only. EF Core still hands the exception to
/// <c>DiagnosticListener</c> subscribers and to interceptors; the Vendor host registers none, and any future EF
/// instrumentation (OpenTelemetry, APM) must scrub the exception text of these two events.
/// Handled conflicts are still logged by <see cref="VendorUniqueConflictLog"/> with the table and index name only.
/// </para>
/// Development and Testing keep the normal EF Core logging (their data is synthetic); the reduction is deliberately
/// not applied there.
/// </summary>
public static class VendorLoggingPrivacy
{
    /// <summary>EF Core events whose entries carry exception text that can quote a duplicate key value.</summary>
    public static readonly IReadOnlyList<EventId> SuppressedEfEvents =
    [
        CoreEventId.SaveChangesFailed,
        RelationalEventId.CommandError
    ];

    /// <summary>True for every environment except Development and Testing (fail closed: Staging and unknown names count as real data).</summary>
    public static bool ShouldSuppressSensitiveEfLogging(IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return !(environment.IsDevelopment() || environment.IsEnvironment("Testing"));
    }

    /// <summary>Applies the suppression unless the environment is Development or Testing.</summary>
    public static IServiceCollection ConfigureSensitiveEfLogging(IServiceCollection services, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        return ShouldSuppressSensitiveEfLogging(environment) ? SuppressSensitiveEfEvents(services) : services;
    }

    /// <summary>Unconditionally stops EF Core from emitting the sensitive events for <see cref="VendorDbContext"/>.</summary>
    public static IServiceCollection SuppressSensitiveEfEvents(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.ConfigureDbContext<VendorDbContext>(options =>
            options.ConfigureWarnings(warnings => warnings.Ignore(SuppressedEfEvents.ToArray())));
    }
}
