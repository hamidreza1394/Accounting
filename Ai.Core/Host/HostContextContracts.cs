namespace Faranou.AI.Host;

/// <summary>
/// Server-resolved identity and authorization scope. Never construct this from model output
/// or trust a client-supplied TenantId, CompanyId, FiscalPeriodId, or permission list.
/// </summary>
public sealed record HostExecutionContext(
    string TenantId,
    string? CompanyId,
    string? FiscalPeriodId,
    string UserId,
    IReadOnlySet<string> PermissionCodes);

/// <summary>Obtains the authenticated and authorized context from the current host request.</summary>
public interface IHostContextConnector
{
    ValueTask<HostExecutionContext> GetCurrentContextAsync(
        CancellationToken cancellationToken = default);
}
