using System.Text.Json;
using Domain;
using Infrastructure.Tenancy;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Net.Http.Headers;
using Server.Api.Trade;

namespace Infrastructure.Access;

public enum CompanyModuleAccessIntent
{
    Read = 0,
    Write = 1,
}

public enum CompanyModuleContextSource
{
    WorkContext = 0,
    CompanyRoute = 1,
}

public enum CompanyModuleServiceOutcome
{
    Allowed = 0,
    Unauthenticated = 1,
    CompanyNotFound = 2,
    ModuleUnavailable = 3,
    Forbidden = 4,
}

/// <summary>Marker proving an endpoint participates in the three-layer company module gate.</summary>
public sealed record CompanyModuleGateMarker;

/// <summary>
/// Declarative module + permission metadata validated at endpoint registration time and enforced at
/// both Layer 1 (<see cref="CompanyModuleGateMiddleware"/>) and Layer 2 (<see cref="CompanyModuleEndpointFilter"/>).
/// <see cref="FeatureCode"/> is optional: when set it must be a cataloged feature of the same subsystem, and the
/// pipeline additionally requires that feature to be entitled for the company in the installed license (D-137).
/// <see cref="AlternativeReadPermissions"/> (Read endpoints only) are accepted in place of <see cref="PermissionCode"/>:
/// one of them is enough. <see cref="AdditionalReadPermissions"/> are all required on top of that.
/// </summary>
public sealed record CompanyModuleEndpointMetadata(
    string SubsystemCode,
    string PermissionCode,
    CompanyModuleAccessIntent Intent,
    CompanyModuleContextSource ContextSource = CompanyModuleContextSource.WorkContext,
    bool PeriodIndependent = false,
    string CompanyRouteParameter = "companyId",
    IReadOnlyList<string>? AdditionalReadPermissions = null,
    string? FeatureCode = null,
    IReadOnlyList<string>? AlternativeReadPermissions = null);

public sealed record CompanyModuleVerifiedContext(
    Guid UserId,
    Guid CompanyId,
    Guid? TenantId,
    Guid? FiscalPeriodId,
    string SubsystemCode,
    bool AllowsWrites);

public sealed record CompanyModuleServiceDecision(
    CompanyModuleServiceOutcome Outcome,
    CompanyModuleVerifiedContext? Context,
    string? DenyCode = null);

/// <summary>
/// Layer 1 (HTTP pipeline middleware) of the three-layer company module runtime enforcement model:
/// <list type="number">
/// <item>Enforces <see cref="TrustedTenantResolver"/> canonical host / configured tenant boundary ahead of
/// every <see cref="TradeGateMarker"/> and <see cref="CompanyModuleEndpointMetadata"/> endpoint.</item>
/// <item>For <see cref="CompanyModuleEndpointMetadata"/> endpoints, enforces <c>no-store</c>, verb/intent
/// compatibility, CSRF + JSON media type on writes, authenticated company membership / work context, and
/// live <see cref="CompanyModuleActivationService.EvaluateModuleAccessAsync"/> entitlement + company activation.</item>
/// </list>
/// </summary>
public sealed class CompanyModuleGateMiddleware(RequestDelegate next)
{
    internal static readonly object VerifiedContextItemKey = new();

    public async Task InvokeAsync(HttpContext context)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint is null)
        {
            await next(context);
            return;
        }

        var hasTradeGate = endpoint.Metadata.GetMetadata<TradeGateMarker>() is not null;
        var moduleMetadata = endpoint.Metadata.GetMetadata<CompanyModuleEndpointMetadata>();

        // Data-driven fail-closed check (ModuleEnforcementRegistry): a route under a module prefix must carry
        // the gate of exactly that module, otherwise a forgotten annotation would bypass the module policy.
        var effectiveModule = moduleMetadata?.SubsystemCode ??
            (hasTradeGate ? CompanyModuleSubsystems.TradeImport : null);
        // Both the request path and the matched route template are checked, so a path-normalisation difference
        // between routing and the raw path can never hide a claimed route.
        // Routing's synthetic endpoints (for example "405 HTTP Method Not Supported") are not RouteEndpoints, run no
        // handler and carry no data; they keep their own answer.
        var routeTemplate = (endpoint as RouteEndpoint)?.RoutePattern.RawText;
        foreach (var candidate in routeTemplate is null ? [] : new[] { context.Request.Path.Value, routeTemplate })
        {
            if (!ModuleEnforcementRegistry.TryResolveModuleForPath(candidate, out var claimedModule) ||
                string.Equals(claimedModule, effectiveModule, StringComparison.Ordinal))
            {
                continue;
            }

            context.RequestServices.GetService<ILogger<CompanyModuleGateMiddleware>>()?.LogError(
                "Endpoint {Endpoint} is under the {Module} module prefix without that module's gate; denying fail-closed.",
                endpoint.DisplayName,
                claimedModule);
            SetNoStoreHeaders(context);
            await CompanyModulePipelineEvaluator
                .ModuleProblem(StatusCodes.Status403Forbidden, "module_policy_missing")
                .ExecuteAsync(context);
            return;
        }

        if (!hasTradeGate && moduleMetadata is null)
        {
            await next(context);
            return;
        }

        SetNoStoreHeaders(context);

        var services = context.RequestServices;
        var tenantResolver = services.GetService<TrustedTenantResolver>();
        Guid? requiredTenantId = null;
        if (tenantResolver is not null)
        {
            var tenantResolution = await tenantResolver.ResolveAsync(context, context.RequestAborted);
            if (tenantResolution.Outcome == TenantResolutionOutcome.Unresolved)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            if (tenantResolution.Outcome == TenantResolutionOutcome.Resolved)
                requiredTenantId = tenantResolution.TenantId;
        }

        if (moduleMetadata is null)
        {
            // Trade endpoints proceed to Layer 2 (TradeAccessFilter -> TradeAccessGate -> CompanyModuleTradeEntitlement)
            // and Layer 3 (PartyService / ProductService) with the host/tenant boundary already verified.
            await next(context);
            return;
        }

        var outcome = await CompanyModulePipelineEvaluator.EvaluateLayerOneAsync(
            context,
            moduleMetadata,
            requiredTenantId,
            services.GetRequiredService<IAntiforgery>(),
            services.GetRequiredService<CompanyAccessService>(),
            services.GetRequiredService<WorkContextService>(),
            services.GetRequiredService<CompanyModuleActivationService>(),
            services.GetRequiredService<ILogger<CompanyModuleGateMiddleware>>(),
            context.RequestAborted,
            services.GetService<IModuleScopeResolver>());

        if (outcome.DeniedResult is not null)
        {
            await outcome.DeniedResult.ExecuteAsync(context);
            return;
        }

        context.Items[VerifiedContextItemKey] = outcome.VerifiedContext!;
        await next(context);
    }

    internal static void SetNoStoreHeaders(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
    }
}

/// <summary>
/// Layer 2 (Endpoint filter) of the three-layer company module runtime enforcement model.
/// Re-verifies the Layer 1 module context (including when an endpoint handler/filter is invoked
/// directly without middleware) and enforces operational RBAC permissions through
/// <see cref="CompanyAccessService"/>.
/// </summary>
public sealed class CompanyModuleEndpointFilter(
    IAntiforgery antiforgery,
    CompanyAccessService companyAccess,
    WorkContextService workContext,
    CompanyModuleActivationService moduleActivationService,
    ILogger<CompanyModuleEndpointFilter> logger,
    TrustedTenantResolver? tenantResolver = null,
    IModuleScopeResolver? scopeResolver = null) : IEndpointFilter
{
    public static CompanyModuleVerifiedContext GetVerifiedContext(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (httpContext.Items.TryGetValue(CompanyModuleGateMiddleware.VerifiedContextItemKey, out var value) &&
            value is CompanyModuleVerifiedContext verified)
        {
            return verified;
        }

        throw new InvalidOperationException("No verified company module context is present on the current request.");
    }

    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;
        var cancellationToken = httpContext.RequestAborted;
        CompanyModuleGateMiddleware.SetNoStoreHeaders(httpContext);

        var endpoint = httpContext.GetEndpoint();
        var metadata = endpoint?.Metadata.GetMetadata<CompanyModuleEndpointMetadata>();
        if (metadata is null)
        {
            logger.LogError(
                "Endpoint {Endpoint} invoked CompanyModuleEndpointFilter without CompanyModuleEndpointMetadata; denying fail-closed.",
                endpoint?.DisplayName);
            return CompanyModulePipelineEvaluator.ModuleProblem(StatusCodes.Status403Forbidden, "module_forbidden");
        }

        CompanyModuleVerifiedContext verified;
        if (httpContext.Items.TryGetValue(CompanyModuleGateMiddleware.VerifiedContextItemKey, out var existing) &&
            existing is CompanyModuleVerifiedContext middlewareContext &&
            string.Equals(middlewareContext.SubsystemCode, metadata.SubsystemCode, StringComparison.Ordinal))
        {
            verified = middlewareContext;
        }
        else
        {
            Guid? requiredTenantId = null;
            if (tenantResolver is not null)
            {
                var resolution = await tenantResolver.ResolveAsync(httpContext, cancellationToken);
                if (resolution.Outcome == TenantResolutionOutcome.Unresolved)
                    return TypedResults.NotFound();
                if (resolution.Outcome == TenantResolutionOutcome.Resolved)
                    requiredTenantId = resolution.TenantId;
            }

            var evaluated = await CompanyModulePipelineEvaluator.EvaluateLayerOneAsync(
                httpContext,
                metadata,
                requiredTenantId,
                antiforgery,
                companyAccess,
                workContext,
                moduleActivationService,
                logger,
                cancellationToken,
                scopeResolver);

            if (evaluated.DeniedResult is not null)
                return evaluated.DeniedResult;

            verified = evaluated.VerifiedContext!;
            httpContext.Items[CompanyModuleGateMiddleware.VerifiedContextItemKey] = verified;
        }

        if (!await HasPrimaryPermissionAsync(verified, metadata, cancellationToken))
        {
            return CompanyModulePipelineEvaluator.ModuleProblem(StatusCodes.Status403Forbidden, "module_forbidden");
        }

        if (metadata.AdditionalReadPermissions is { Count: > 0 } extraPermissions)
        {
            foreach (var extra in extraPermissions)
            {
                if (!await companyAccess.HasPermissionAsync(
                        verified.UserId, verified.CompanyId, extra, cancellationToken))
                {
                    return CompanyModulePipelineEvaluator.ModuleProblem(StatusCodes.Status403Forbidden, "module_forbidden");
                }
            }
        }

        // RBAC must be established before revealing any feature entitlement state. Otherwise a company
        // member without this operation's permission could distinguish purchased/allocated/disabled features.
        if (metadata.FeatureCode is not null)
        {
            CompanyModuleRuntimeAccessDecision featureDecision;
            try
            {
                featureDecision = await moduleActivationService.EvaluateFeatureAccessAsync(
                    verified.CompanyId,
                    metadata.FeatureCode,
                    requestedCount: null,
                    metadata.Intent == CompanyModuleAccessIntent.Write,
                    verified.TenantId,
                    cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogError(
                    exception,
                    "Feature entitlement evaluation failed for feature {FeatureCode}; denying fail-closed.",
                    metadata.FeatureCode);
                return CompanyModulePipelineEvaluator.ModuleProblem(
                    StatusCodes.Status503ServiceUnavailable,
                    ModuleAccessPolicy.EvaluationFailedCode);
            }

            if (!featureDecision.Allowed)
                return CompanyModulePipelineEvaluator.FeatureDeniedProblem(featureDecision.DenyCode);
        }

        return await next(context);
    }

    /// <summary>The endpoint's own permission, or on a Read endpoint one of its declared alternatives.</summary>
    private async Task<bool> HasPrimaryPermissionAsync(
        CompanyModuleVerifiedContext verified,
        CompanyModuleEndpointMetadata metadata,
        CancellationToken cancellationToken)
    {
        if (await companyAccess.HasPermissionAsync(
                verified.UserId, verified.CompanyId, metadata.PermissionCode, cancellationToken))
        {
            return true;
        }

        // Checked again here: metadata that was not built by RequireCompanyModule must not widen a write.
        if (metadata.Intent != CompanyModuleAccessIntent.Read)
            return false;

        foreach (var alternative in metadata.AlternativeReadPermissions ?? [])
        {
            if (await companyAccess.HasPermissionAsync(
                    verified.UserId, verified.CompanyId, alternative, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Layer 3 (Application / domain service guard) of the three-layer company module runtime enforcement
/// model. Enforces <see cref="TrustedTenantResolver"/>, <see cref="CompanyModuleActivationService"/>
/// license + activation state, and <see cref="CompanyAccessService"/> operational permission even when
/// a service is called outside an HTTP endpoint.
/// </summary>
public sealed class CompanyModuleServiceGuard
{
    private readonly CompanyModuleActivationService _moduleActivationService;
    private readonly CompanyAccessService _companyAccessService;
    private readonly TrustedTenantResolver? _tenantResolver;
    private readonly IHttpContextAccessor? _httpContextAccessor;
    private readonly IModuleScopeResolver? _scopeResolver;
    private readonly ILogger _logger;

    public CompanyModuleServiceGuard(
        CompanyModuleActivationService moduleActivationService,
        CompanyAccessService companyAccessService,
        TrustedTenantResolver? tenantResolver = null,
        IHttpContextAccessor? httpContextAccessor = null,
        IModuleScopeResolver? scopeResolver = null,
        ILogger<CompanyModuleServiceGuard>? logger = null)
    {
        _scopeResolver = scopeResolver;
        _logger = logger ?? NullLogger<CompanyModuleServiceGuard>.Instance;
        _moduleActivationService = moduleActivationService ?? throw new ArgumentNullException(nameof(moduleActivationService));
        _companyAccessService = companyAccessService ?? throw new ArgumentNullException(nameof(companyAccessService));
        _tenantResolver = tenantResolver;
        _httpContextAccessor = httpContextAccessor;
    }

    public async Task<CompanyModuleServiceDecision> AuthorizeAsync(
        Guid userId,
        Guid companyId,
        string subsystemCode,
        string permissionCode,
        CompanyModuleAccessIntent intent,
        string? featureCode = null,
        int? requestedFeatureCount = null,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty)
            return new CompanyModuleServiceDecision(CompanyModuleServiceOutcome.Unauthenticated, null, "unauthenticated");

        if (companyId == Guid.Empty ||
            !CompanyModuleSubsystems.IsAllowed(subsystemCode) ||
            string.IsNullOrWhiteSpace(permissionCode))
        {
            return new CompanyModuleServiceDecision(CompanyModuleServiceOutcome.Forbidden, null, "invalid_request");
        }

        if (featureCode is not null &&
            !string.Equals(CompanyModuleActivationService.GetOwningModule(featureCode), subsystemCode, StringComparison.Ordinal))
        {
            return new CompanyModuleServiceDecision(CompanyModuleServiceOutcome.Forbidden, null, "feature_module_mismatch");
        }

        if (!CompanyModulePermissionClassifier.TryGetGoverningSubsystem(permissionCode, out var governing) ||
            !string.Equals(governing, subsystemCode, StringComparison.Ordinal))
        {
            return new CompanyModuleServiceDecision(CompanyModuleServiceOutcome.Forbidden, null, "permission_module_mismatch");
        }

        Guid? requiredTenantId = null;
        if (_tenantResolver is not null)
        {
            var resolution = await _tenantResolver.ResolveAsync(_httpContextAccessor?.HttpContext, cancellationToken);
            if (resolution.Outcome == TenantResolutionOutcome.Unresolved)
                return new CompanyModuleServiceDecision(CompanyModuleServiceOutcome.CompanyNotFound, null, "tenant_unresolved");
            if (resolution.Outcome == TenantResolutionOutcome.Resolved)
                requiredTenantId = resolution.TenantId;
        }

        var accessible = await _companyAccessService.FindAccessibleCompanyAsync(userId, companyId, cancellationToken);
        if (accessible is null || (requiredTenantId is not null && accessible.TenantId != requiredTenantId))
            return new CompanyModuleServiceDecision(CompanyModuleServiceOutcome.CompanyNotFound, null, "company_not_found");

        var isWriteIntent = intent == CompanyModuleAccessIntent.Write;
        var moduleDecision = await ModuleAccessPolicy.EvaluateAsync(
            _moduleActivationService,
            new ModuleAccessRequest(
                companyId,
                subsystemCode,
                isWriteIntent,
                requiredTenantId),
            _scopeResolver,
            _logger,
            cancellationToken);
        if (!moduleDecision.Allowed)
        {
            return new CompanyModuleServiceDecision(
                CompanyModuleServiceOutcome.ModuleUnavailable, null, moduleDecision.DenyCode);
        }

        if (!await _companyAccessService.HasPermissionAsync(userId, companyId, permissionCode, cancellationToken))
            return new CompanyModuleServiceDecision(CompanyModuleServiceOutcome.Forbidden, null, "permission_denied");

        // Match the HTTP pipeline: operational permission is checked before feature state is observable.
        if (featureCode is not null)
        {
            CompanyModuleRuntimeAccessDecision featureDecision;
            try
            {
                featureDecision = await _moduleActivationService.EvaluateFeatureAccessAsync(
                    companyId,
                    featureCode,
                    requestedFeatureCount,
                    isWriteIntent,
                    requiredTenantId,
                    cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _logger.LogError(
                    exception,
                    "Feature entitlement evaluation failed for feature {FeatureCode}; denying service access fail-closed.",
                    featureCode);
                return new CompanyModuleServiceDecision(
                    CompanyModuleServiceOutcome.ModuleUnavailable,
                    null,
                    ModuleAccessPolicy.EvaluationFailedCode);
            }

            if (!featureDecision.Allowed)
            {
                return new CompanyModuleServiceDecision(
                    CompanyModuleServiceOutcome.ModuleUnavailable,
                    null,
                    featureDecision.DenyCode);
            }
        }

        return new CompanyModuleServiceDecision(
            CompanyModuleServiceOutcome.Allowed,
            new CompanyModuleVerifiedContext(
                userId,
                companyId,
                accessible.TenantId,
                FiscalPeriodId: null,
                subsystemCode,
                AllowsWrites: !isWriteIntent || moduleDecision.Allowed));
    }
}

public static class CompanyModuleEndpointExtensions
{
    public static TBuilder RequireCompanyModule<TBuilder>(
        this TBuilder builder,
        string subsystemCode,
        string permissionCode,
        CompanyModuleAccessIntent intent,
        CompanyModuleContextSource contextSource = CompanyModuleContextSource.WorkContext,
        bool periodIndependent = false,
        string companyRouteParameter = "companyId",
        IReadOnlyList<string>? additionalReadPermissions = null,
        string? featureCode = null,
        IReadOnlyList<string>? alternativeReadPermissions = null)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (!CompanyModuleSubsystems.IsAllowed(subsystemCode))
            throw new InvalidOperationException($"Unknown company module subsystem code '{subsystemCode}'.");
        if (string.IsNullOrWhiteSpace(permissionCode))
            throw new InvalidOperationException("A non-empty operational permission code is required.");
        if (!CompanyModulePermissionClassifier.TryGetGoverningSubsystem(permissionCode, out var governing) ||
            !string.Equals(governing, subsystemCode, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Permission '{permissionCode}' does not belong to company module '{subsystemCode}'.");
        }
        if (alternativeReadPermissions is { Count: > 0 })
        {
            if (intent != CompanyModuleAccessIntent.Read)
                throw new InvalidOperationException("alternativeReadPermissions may only be set on Read module endpoints.");
            foreach (var alternative in alternativeReadPermissions)
            {
                if (!CompanyModulePermissionClassifier.TryGetGoverningSubsystem(alternative, out var owner) ||
                    !string.Equals(owner, subsystemCode, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"Permission '{alternative}' does not belong to company module '{subsystemCode}'.");
                }
            }
        }
        if (periodIndependent && intent != CompanyModuleAccessIntent.Write)
            throw new InvalidOperationException("periodIndependent may only be set on Write module endpoints.");
        if (featureCode is not null &&
            !string.Equals(CompanyModuleActivationService.GetOwningModule(featureCode), subsystemCode, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Feature '{featureCode}' does not belong to company module '{subsystemCode}'.");
        }

        builder.AddEndpointFilter<TBuilder, CompanyModuleEndpointFilter>();
        builder.WithMetadata(
            new CompanyModuleGateMarker(),
            new CompanyModuleEndpointMetadata(
                subsystemCode,
                permissionCode,
                intent,
                contextSource,
                periodIndependent,
                companyRouteParameter,
                additionalReadPermissions,
                featureCode,
                alternativeReadPermissions));

        return builder;
    }
}

internal static class CompanyModulePipelineEvaluator
{
    internal sealed record LayerOneEvaluation(
        CompanyModuleVerifiedContext? VerifiedContext,
        IResult? DeniedResult);

    internal static async Task<LayerOneEvaluation> EvaluateLayerOneAsync(
        HttpContext httpContext,
        CompanyModuleEndpointMetadata metadata,
        Guid? requiredTenantId,
        IAntiforgery antiforgery,
        CompanyAccessService companyAccess,
        WorkContextService workContextService,
        CompanyModuleActivationService moduleActivationService,
        ILogger logger,
        CancellationToken cancellationToken,
        IModuleScopeResolver? scopeResolver = null)
    {
        var unsafeVerb = !HttpMethods.IsGet(httpContext.Request.Method) &&
                         !HttpMethods.IsHead(httpContext.Request.Method) &&
                         !HttpMethods.IsOptions(httpContext.Request.Method) &&
                         !HttpMethods.IsTrace(httpContext.Request.Method);
        var declaredWrite = metadata.Intent == CompanyModuleAccessIntent.Write;
        if ((unsafeVerb && !declaredWrite) || (!unsafeVerb && declaredWrite))
        {
            logger.LogError(
                "Module endpoint {Endpoint} received an HTTP verb incompatible with its declared intent {Intent}; denying fail-closed.",
                httpContext.GetEndpoint()?.DisplayName,
                metadata.Intent);
            return new LayerOneEvaluation(null, ModuleProblem(StatusCodes.Status403Forbidden, "module_forbidden"));
        }

        if (declaredWrite)
        {
            if (!HasAcceptableJsonContentType(httpContext.Request))
            {
                return new LayerOneEvaluation(
                    null,
                    TypedResults.Problem(
                        title: "نوع محتوای درخواست پشتیبانی نمی‌شود.",
                        detail: "module_unsupported_media_type",
                        statusCode: StatusCodes.Status415UnsupportedMediaType));
            }

            if (!await antiforgery.IsRequestValidAsync(httpContext))
            {
                return new LayerOneEvaluation(
                    null,
                    TypedResults.Problem(
                        title: "درخواست نامعتبر است. صفحه را دوباره بارگذاری کنید.",
                        statusCode: StatusCodes.Status400BadRequest));
            }
        }

        var userId = CompanyAccessService.GetUserId(httpContext.User);
        if (userId is null)
            return new LayerOneEvaluation(null, TypedResults.Unauthorized());

        Guid companyId;
        Guid? companyTenantId;
        Guid? fiscalPeriodId = null;
        var allowsWrites = true;

        if (metadata.ContextSource == CompanyModuleContextSource.CompanyRoute)
        {
            if (!httpContext.Request.RouteValues.TryGetValue(metadata.CompanyRouteParameter, out var rawCompanyId) ||
                rawCompanyId is null ||
                !Guid.TryParse(rawCompanyId.ToString(), out companyId) ||
                companyId == Guid.Empty)
            {
                return new LayerOneEvaluation(null, TypedResults.NotFound());
            }

            var accessible = await companyAccess.FindAccessibleCompanyAsync(userId.Value, companyId, cancellationToken);
            if (accessible is null || (requiredTenantId is not null && accessible.TenantId != requiredTenantId))
                return new LayerOneEvaluation(null, TypedResults.NotFound());

            companyTenantId = accessible.TenantId;
        }
        else
        {
            var sessionId = WorkContextCookie.GetSessionId(httpContext.User);
            var selected = sessionId is null
                ? null
                : await workContextService.GetCurrentAsync(
                    httpContext, userId.Value, sessionId.Value, cancellationToken);

            if (selected is null ||
                (requiredTenantId is not null && selected.Company.TenantId != requiredTenantId))
            {
                return new LayerOneEvaluation(null, ModuleProblem(StatusCodes.Status409Conflict, "module_context_required"));
            }

            if (declaredWrite && !selected.AllowsWrites && !metadata.PeriodIndependent)
                return new LayerOneEvaluation(null, ModuleProblem(StatusCodes.Status409Conflict, "module_period_read_only"));

            companyId = selected.Company.CompanyId;
            companyTenantId = selected.Company.TenantId;
            fiscalPeriodId = selected.FiscalPeriod.Id;
            allowsWrites = selected.AllowsWrites;
        }

        var moduleDecision = await ModuleAccessPolicy.EvaluateAsync(
            moduleActivationService,
            new ModuleAccessRequest(companyId, metadata.SubsystemCode, declaredWrite || unsafeVerb, requiredTenantId),
            scopeResolver,
            logger,
            cancellationToken);

        if (!moduleDecision.Allowed)
            return new LayerOneEvaluation(null, ModuleDeniedProblem(moduleDecision.DenyCode));

        return new LayerOneEvaluation(
            new CompanyModuleVerifiedContext(
                userId.Value,
                companyId,
                companyTenantId,
                fiscalPeriodId,
                metadata.SubsystemCode,
                allowsWrites),
            null);
    }

    /// <summary>A failed evaluation is 503 with its own code; every business denial stays 403 module_unavailable.</summary>
    internal static IResult ModuleDeniedProblem(string? denyCode) =>
        string.Equals(denyCode, ModuleAccessPolicy.EvaluationFailedCode, StringComparison.Ordinal)
            ? ModuleProblem(StatusCodes.Status503ServiceUnavailable, ModuleAccessPolicy.EvaluationFailedCode)
            : ModuleProblem(StatusCodes.Status403Forbidden, "module_unavailable");

    /// <summary>
    /// Feature business denials keep their stable cause code in the detail. Runtime dependency failures are
    /// different: the entitlement could not be evaluated, so callers must receive a retryable 503 rather than
    /// a misleading 403 that claims the customer did not purchase the feature.
    /// </summary>
    internal static IResult FeatureDeniedProblem(string? denyCode) =>
        string.Equals(denyCode, ModuleAccessPolicy.EvaluationFailedCode, StringComparison.Ordinal) ||
        IsTransientFeatureEvaluationFailure(denyCode)
            ? ModuleProblem(StatusCodes.Status503ServiceUnavailable, ModuleAccessPolicy.EvaluationFailedCode)
            : TypedResults.Problem(
                title: "این قابلیت در مجوز خریداری‌شدهٔ این شرکت فعال نیست.",
                detail: denyCode ?? "feature_not_entitled",
                statusCode: StatusCodes.Status403Forbidden);

    private static bool IsTransientFeatureEvaluationFailure(string? denyCode) =>
        denyCode is "license_state_unavailable"
            or "offline_revocation_unavailable"
            or "installation_identity_proof_unavailable"
            or "license_audit_unavailable";

    internal static IResult ModuleProblem(int statusCode, string detailCode) =>
        TypedResults.Problem(
            title: "دسترسی به این زیرسیستم مجاز نیست.",
            detail: detailCode,
            statusCode: statusCode);

    private static bool HasAcceptableJsonContentType(HttpRequest request)
    {
        if (string.IsNullOrEmpty(request.ContentType))
        {
            var hasBody = request.ContentLength > 0 || request.Headers.TransferEncoding.Count > 0;
            return !hasBody;
        }

        return MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType) &&
               mediaType.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase);
    }
}
