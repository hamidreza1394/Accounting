using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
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
    /// against <c>Tenants.CanonicalHost</c>. Only enable behind a properly configured
    /// reverse proxy / host allowlist.
    /// </summary>
    public bool ResolveFromRequestHost { get; set; }

    /// <summary>
    /// When <c>true</c> (Shared multi-tenant mode), any request that cannot be resolved
    /// to an active <see cref="Domain.Tenant" /> fails closed.
    /// </summary>
    public bool RequireTenantResolution { get; set; }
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
    IOptions<TenantResolutionSettings> options)
{
    private readonly Data.DatabaseContext _database = databaseContext;
    private readonly TenantResolutionSettings _settings = options.Value;

    public async Task<TenantResolutionResult> ResolveAsync(
        HttpContext? httpContext,
        CancellationToken cancellationToken = default)
    {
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
            var rawHost = httpContext?.Request.Host.Host;
            var normalizedHost = NormalizeHost(rawHost);
            if (normalizedHost is not null)
            {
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
        if (trimmed.Length == 0 || trimmed.Length > 253 || trimmed.Any(char.IsControl))
        {
            return null;
        }

        return trimmed;
    }
}
