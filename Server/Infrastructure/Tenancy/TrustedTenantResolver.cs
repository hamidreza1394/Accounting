using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Infrastructure.Tenancy;

/// <summary>
/// Deployment settings for server-side Tenant resolution (D-103, D-118).
/// Tenant identity is resolved only from trusted deployment configuration or a trusted
/// canonical request host — never from query strings, request bodies, or unverified headers.
/// </summary>
public sealed class TenantResolutionSettings
{
    public const string SectionName = "Tenancy";

    /// <summary>
    /// Explicit Tenant identifier pinned for a single-tenant (Dedicated) deployment.
    /// </summary>
    public Guid? ConfiguredTenantId { get; set; }

    /// <summary>
    /// Whether the server resolves the active Tenant from <c>HttpContext.Request.Host</c>
    /// against <c>Tenants.CanonicalHost</c>. Requires an explicit non-wildcard host allowlist
    /// (<see cref="TrustedHosts" /> or <c>AllowedHosts</c>).
    /// </summary>
    public bool ResolveFromRequestHost { get; set; }

    /// <summary>
    /// Explicit non-wildcard host patterns (<c>tenant.example.com</c> or <c>*.example.com</c>)
    /// accepted for host-based Tenant resolution. When empty, <c>AllowedHosts</c> must be a
    /// concrete non-wildcard list.
    /// </summary>
    public IReadOnlyList<string> TrustedHosts { get; set; } = [];

    /// <summary>
    /// When <c>true</c> (Shared multi-tenant mode), any request that cannot be resolved
    /// to an active <see cref="Domain.Tenant" /> fails closed.
    /// </summary>
    public bool RequireTenantResolution { get; set; }

    public static IReadOnlyList<string> GetEffectiveAllowedHosts(
        TenantResolutionSettings settings,
        IConfiguration? configuration)
    {
        if (settings.TrustedHosts is { Count: > 0 })
        {
            var patterns = settings.TrustedHosts
                .Where(entry => !string.IsNullOrWhiteSpace(entry))
                .Select(entry => entry.Trim().TrimEnd('.').ToLowerInvariant())
                .ToArray();
            return patterns.Length == 0 || patterns.Any(entry => !IsValidHostAllowlistPattern(entry))
                ? []
                : patterns;
        }

        var rawAllowedHosts = configuration?["AllowedHosts"];
        if (string.IsNullOrWhiteSpace(rawAllowedHosts))
        {
            return [];
        }

        var parsed = rawAllowedHosts
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(entry => entry.TrimEnd('.').ToLowerInvariant())
            .ToArray();

        return parsed.Length == 0 || parsed.Any(entry => !IsValidHostAllowlistPattern(entry))
            ? []
            : parsed;
    }

    public static bool IsValidHostAllowlistPattern(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern == "*" || pattern.Length > 253)
        {
            return false;
        }

        if (pattern.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch) || ch is '/' or '\\' or ':' or '?' or '#' or '@'))
        {
            return false;
        }

        if (pattern.Contains('*'))
        {
            if (!pattern.StartsWith("*.", StringComparison.Ordinal) || pattern.IndexOf('*', 1) >= 0)
            {
                return false;
            }

            var suffixDomain = pattern[2..];
            // Refuse single-label TLD wildcards such as "*.com" or "*.local", empty labels, and invalid DNS labels.
            return suffixDomain.Length >= 3 &&
                   suffixDomain.Contains('.') &&
                   IsValidHostnameLabels(suffixDomain);
        }

        return IsValidHostnameLabels(pattern);
    }

    public static bool IsValidHostnameLabels(string? host)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Length > 253)
        {
            return false;
        }

        if (host.StartsWith('.') || host.EndsWith('.') || host.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        var labels = host.Split('.');
        foreach (var label in labels)
        {
            if (label.Length is < 1 or > 63 || label.StartsWith('-') || label.EndsWith('-'))
            {
                return false;
            }

            if (!label.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-'))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsHostAllowed(string normalizedHost, IReadOnlyList<string> allowedPatterns)
    {
        if (!IsValidHostnameLabels(normalizedHost))
        {
            return false;
        }

        foreach (var pattern in allowedPatterns)
        {
            if (string.Equals(normalizedHost, pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (pattern.StartsWith("*.", StringComparison.Ordinal) && pattern.Length > 2)
            {
                var suffix = pattern[1..]; // ".example.com"
                if (normalizedHost.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                    normalizedHost.Length > suffix.Length)
                {
                    return true;
                }
            }
        }

        return false;
    }
}

public enum TenantResolutionOutcome
{
    NotConfigured = 0,
    Resolved = 1,
    Unresolved = 2,
}

public sealed record TenantResolutionResult(
    TenantResolutionOutcome Outcome,
    Guid? TenantId,
    string? CustomerReference);

/// <summary>
/// Resolves the active <see cref="Domain.Tenant" /> of a request from trusted server-side
/// configuration or canonical host mapping (D-103, D-118).
/// </summary>
public sealed class TrustedTenantResolver(
    Data.DatabaseContext databaseContext,
    IOptions<TenantResolutionSettings> options,
    IConfiguration? configuration = null)
{
    private readonly Data.DatabaseContext _database = databaseContext;
    private readonly TenantResolutionSettings _settings = options.Value;
    private readonly IConfiguration? _configuration = configuration;

    public async Task<TenantResolutionResult> ResolveAsync(
        HttpContext? httpContext,
        CancellationToken cancellationToken = default)
    {
        if (_settings.ConfiguredTenantId is not null && _settings.ResolveFromRequestHost)
        {
            return new TenantResolutionResult(TenantResolutionOutcome.Unresolved, null, null);
        }

        if (_settings.ConfiguredTenantId is { } configuredId)
        {
            if (configuredId == Guid.Empty)
            {
                return new TenantResolutionResult(TenantResolutionOutcome.Unresolved, null, null);
            }

            var configuredTenant = await _database.Tenants
                .AsNoTracking()
                .Where(tenant => tenant.Id == configuredId && tenant.IsActive)
                .Select(tenant => new { tenant.Id, tenant.CustomerReference })
                .SingleOrDefaultAsync(cancellationToken);

            return configuredTenant is null
                ? new TenantResolutionResult(TenantResolutionOutcome.Unresolved, null, null)
                : new TenantResolutionResult(
                    TenantResolutionOutcome.Resolved,
                    configuredTenant.Id,
                    configuredTenant.CustomerReference);
        }

        if (_settings.ResolveFromRequestHost)
        {
            var allowedHosts = TenantResolutionSettings.GetEffectiveAllowedHosts(_settings, _configuration);
            if (allowedHosts.Count == 0)
            {
                // Host-based Tenant resolution refuses to trust Request.Host when no concrete
                // non-wildcard host allowlist is configured.
                return new TenantResolutionResult(TenantResolutionOutcome.Unresolved, null, null);
            }

            if (httpContext is null)
            {
                return _settings.RequireTenantResolution
                    ? new TenantResolutionResult(TenantResolutionOutcome.Unresolved, null, null)
                    : new TenantResolutionResult(TenantResolutionOutcome.NotConfigured, null, null);
            }

            var rawHost = httpContext.Request.Host.Host;
            var normalizedHost = NormalizeHost(rawHost);
            if (normalizedHost is null || !TenantResolutionSettings.IsHostAllowed(normalizedHost, allowedHosts))
            {
                // A request carrying an untrusted or malformed Host header always fails closed,
                // even when RequireTenantResolution is false.
                return new TenantResolutionResult(TenantResolutionOutcome.Unresolved, null, null);
            }

            var hostTenant = await _database.Tenants
                .AsNoTracking()
                .Where(tenant => tenant.CanonicalHost == normalizedHost && tenant.IsActive)
                .Select(tenant => new { tenant.Id, tenant.CustomerReference })
                .SingleOrDefaultAsync(cancellationToken);

            if (hostTenant is not null)
            {
                return new TenantResolutionResult(
                    TenantResolutionOutcome.Resolved,
                    hostTenant.Id,
                    hostTenant.CustomerReference);
            }

            return _settings.RequireTenantResolution
                ? new TenantResolutionResult(TenantResolutionOutcome.Unresolved, null, null)
                : new TenantResolutionResult(TenantResolutionOutcome.NotConfigured, null, null);
        }

        return _settings.RequireTenantResolution
            ? new TenantResolutionResult(TenantResolutionOutcome.Unresolved, null, null)
            : new TenantResolutionResult(TenantResolutionOutcome.NotConfigured, null, null);
    }

    public static string? NormalizeHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return null;
        }

        var trimmed = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (!TenantResolutionSettings.IsValidHostnameLabels(trimmed))
        {
            return null;
        }

        return trimmed;
    }
}
