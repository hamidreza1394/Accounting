using Faranou.Modules.Trade.Application.Licensing;
using Faranou.Modules.Trade.Domain;
using Infrastructure.Access;
using Infrastructure.Tenancy;
using Microsoft.AspNetCore.Http;

namespace Infrastructure.Trade;

/// <summary>
/// Production <see cref="ITradeModuleEntitlement"/> adapter backed by
/// <see cref="CompanyModuleActivationService"/> and <see cref="TrustedTenantResolver"/>.
/// Evaluates the signed customer license envelope, installation binding, deployment-mode
/// <c>Restricted</c> rules (D-059 §7 / D-098), company entitlement ceiling for
/// <see cref="TradeModuleIdentity.ModuleCode"/> (<c>TRADE_IMPORT</c>), and the company's
/// persisted <see cref="Domain.CompanyModuleActivation"/> state on every call with no cache.
/// </summary>
public sealed class CompanyModuleTradeEntitlement : ITradeModuleEntitlement
{
    private readonly CompanyModuleActivationService _moduleActivationService;
    private readonly TrustedTenantResolver _tenantResolver;
    private readonly IHttpContextAccessor _httpContextAccessor;

    public CompanyModuleTradeEntitlement(
        CompanyModuleActivationService moduleActivationService,
        TrustedTenantResolver tenantResolver,
        IHttpContextAccessor httpContextAccessor)
    {
        _moduleActivationService = moduleActivationService ?? throw new ArgumentNullException(nameof(moduleActivationService));
        _tenantResolver = tenantResolver ?? throw new ArgumentNullException(nameof(tenantResolver));
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
    }

    public async Task<bool> IsEnabledForCompanyAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty)
            return false;

        var httpContext = _httpContextAccessor.HttpContext;
        var tenantResolution = await _tenantResolver.ResolveAsync(httpContext, cancellationToken);
        if (tenantResolution.Outcome == TenantResolutionOutcome.Unresolved)
            return false;

        var requiredTenantId = tenantResolution.Outcome == TenantResolutionOutcome.Resolved
            ? tenantResolution.TenantId
            : null;

        // Without a verified read-only HTTP request verb, treat the call as write-capable so
        // Restricted mode fails closed for non-HTTP or mutating callers (D-059 §7 / D-098).
        var isWriteIntent = httpContext is null || !IsSafeReadMethod(httpContext.Request.Method);

        var decision = await _moduleActivationService.EvaluateModuleAccessAsync(
            tenantId,
            TradeModuleIdentity.ModuleCode,
            isWriteIntent,
            requiredTenantId,
            cancellationToken);

        return decision.Allowed;
    }

    private static bool IsSafeReadMethod(string method) =>
        HttpMethods.IsGet(method) ||
        HttpMethods.IsHead(method) ||
        HttpMethods.IsOptions(method);
}
