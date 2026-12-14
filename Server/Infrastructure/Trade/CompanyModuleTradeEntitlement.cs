using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Application.Licensing;
using Faranou.Modules.Trade.Domain;
using Infrastructure.Access;
using Infrastructure.Tenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Server.Api.Trade;

namespace Infrastructure.Trade;

/// <summary>
/// Production <see cref="ITradeModuleEntitlement"/> adapter backed by
/// <see cref="CompanyModuleActivationService"/> and <see cref="TrustedTenantResolver"/>.
/// Evaluates <see cref="TradeModuleIdentity.ModuleCode"/> (<c>TRADE_IMPORT</c>) from fresh
/// signed-license + company-activation state on every request without caching.
/// </summary>
public sealed class CompanyModuleTradeEntitlement : ITradeModuleEntitlement
{
    private readonly CompanyModuleActivationService _moduleActivationService;
    private readonly TrustedTenantResolver _tenantResolver;
    private readonly IHttpContextAccessor? _httpContextAccessor;
    private readonly IModuleScopeResolver? _scopeResolver;
    private readonly ILogger _logger;

    public CompanyModuleTradeEntitlement(
        CompanyModuleActivationService moduleActivationService,
        TrustedTenantResolver tenantResolver,
        IHttpContextAccessor? httpContextAccessor = null,
        IModuleScopeResolver? scopeResolver = null,
        ILogger<CompanyModuleTradeEntitlement>? logger = null)
    {
        _scopeResolver = scopeResolver;
        _logger = logger ?? NullLogger<CompanyModuleTradeEntitlement>.Instance;
        _moduleActivationService = moduleActivationService ?? throw new ArgumentNullException(nameof(moduleActivationService));
        _tenantResolver = tenantResolver ?? throw new ArgumentNullException(nameof(tenantResolver));
        _httpContextAccessor = httpContextAccessor;
    }

    public Task<bool> IsEnabledForCompanyAsync(
        Guid companyId,
        CancellationToken cancellationToken = default) =>
        IsEnabledForCompanyAsync(companyId, isWriteIntent: false, cancellationToken);

    /// <remarks>
    /// Per D-059 / D-060 / D-119, <paramref name="companyId"/> on <see cref="ITradeModuleEntitlement"/>
    /// carries the selected <c>Company.Id</c>. Write intent combines the caller's explicit
    /// <paramref name="isWriteIntent"/>, any <see cref="TradeOperationMetadata"/> attached to the endpoint,
    /// and HTTP verb safety so expired/restricted licenses never admit a state-changing operation.
    /// </remarks>
    public async Task<bool> IsEnabledForCompanyAsync(
        Guid companyId,
        bool isWriteIntent,
        CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty)
            return false;

        var httpContext = _httpContextAccessor?.HttpContext;
        var tenantResolution = await _tenantResolver.ResolveAsync(httpContext, cancellationToken);
        if (tenantResolution.Outcome == TenantResolutionOutcome.Unresolved)
            return false;

        var requiredTenantId = tenantResolution.Outcome == TenantResolutionOutcome.Resolved
            ? tenantResolution.TenantId
            : null;

        var declaredWrite = httpContext?.GetEndpoint()?.Metadata
            .GetMetadata<TradeOperationMetadata>()?.Intent == TradeAccessIntent.Write;

        // Fail-closed: if there is no HTTP context, the caller/endpoint declared a write, or the HTTP verb
        // is non-safe, require full write-capable license status so Restricted mode never allows mutations.
        var effectiveWriteIntent = isWriteIntent ||
                                   httpContext is null ||
                                   declaredWrite ||
                                   !IsSafeReadMethod(httpContext.Request.Method);

        var decision = await ModuleAccessPolicy.EvaluateAsync(
            _moduleActivationService,
            new ModuleAccessRequest(companyId, TradeModuleIdentity.ModuleCode, effectiveWriteIntent, requiredTenantId),
            _scopeResolver,
            _logger,
            cancellationToken);

        // The port returns a bool; a failed evaluation is signalled by an exception so the gate answers 503,
        // never confusing it with a business denial (the gate also never falls back to user permission).
        if (string.Equals(decision.DenyCode, ModuleAccessPolicy.EvaluationFailedCode, StringComparison.Ordinal))
            throw new ModuleEvaluationFailedException();

        return decision.Allowed;
    }

    private static bool IsSafeReadMethod(string? method) =>
        HttpMethods.IsGet(method ?? string.Empty) ||
        HttpMethods.IsHead(method ?? string.Empty) ||
        HttpMethods.IsOptions(method ?? string.Empty) ||
        HttpMethods.IsTrace(method ?? string.Empty);
}
