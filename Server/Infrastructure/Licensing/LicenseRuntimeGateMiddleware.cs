using Faranou.Licensing.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing;

/// <summary>
/// License-first runtime gate (D-060 §1-6, D-026, D-059 §7, D-098; Issue #396). Enforced
/// server-side for every normal request; hiding menus in the React client is not access control.
/// <list type="bullet">
/// <item>Enabled is mandatory; an explicitly disabled gate is rejected during startup.</item>
/// <item>Unlicensed/Invalid: only the activation and recovery paths stay reachable.</item>
/// <item>Restricted + Dedicated: reads stay reachable, normal writes are blocked (block-new/no data loss).</item>
/// <item>Restricted + Cloud: normal operations are blocked; renewal/recovery paths stay reachable (D-098).</item>
/// <item>Active: normal operations.</item>
/// </list>
/// </summary>
public sealed class LicenseRuntimeGateMiddleware(RequestDelegate next)
{
    /// <summary>
    /// Paths that stay reachable in every state: activation, provisioning, installation identity
    /// and status. Authorization on these endpoints remains independently enforced.
    /// </summary>
    private static readonly string[] AlwaysAllowedPathPrefixes =
    [
        "/api/v1/licensing",
        "/api/v1/provisioning",
        "/licensing/operational-commands",
        // D-142: the first-activation page route only (its assets are static files served before the gate;
        // its API lives under /api/v1/licensing). Opens no data path.
        ActivationPagePath,
        "/DatabaseSetup",
        "/error"
    ];

    public const string ActivationPagePath = "/licensing/activation";

    /// <summary>Session hygiene that must survive every state (logout, sign-out callback).</summary>
    private static readonly string[] SessionExitPathPrefixes = ["/account/logout", "/api/v1/session/logout"];

    /// <summary>
    /// Trade module API subtree (<c>Server.Api.ApiEndpoints.RoutePrefix</c> + <c>/v1/trade</c>),
    /// the only paths the temporary Development license bypass may exempt from the license stage.
    /// </summary>
    internal const string TradeModuleApiPathPrefix = "/api/v1/trade";

    /// <summary>
    /// The only sign-in surface the gate lets through while the installation has no usable license.
    /// It carries an explicit, non-default destination (the operational recovery page or the
    /// activation page), so the login form opened without that destination stays closed. The page
    /// itself refuses every account that is not the Infrastructure operator, and it never issues a
    /// company session, so this is not a public re-opening of <c>/Account/Login</c>.
    /// </summary>
    private static readonly string[] InfrastructureRecoverySignInReturnUrls =
    [
        "/licensing/operational-commands",
        ActivationPagePath
    ];

    public async Task InvokeAsync(HttpContext context)
    {
        var requestServices = context.RequestServices;
        var gate = requestServices.GetRequiredService<IOptions<LicenseRuntimeGateOptions>>().Value;
        if (!gate.Enabled)
        {
            // ValidateOnStart is the primary guard; this request-time check prevents an alternate
            // host or a direct middleware composition from turning an invalid option into bypass.
            throw new InvalidOperationException(
                "Licensing:RuntimeGate:Enabled must be true; refusing to process requests without the license gate.");
        }

        var vendorCommands = requestServices.GetService<IOptions<Infrastructure.VendorCommands.VendorOperationalCommandConsumerOptions>>()?.Value;
        var operationalControlEnabled = vendorCommands is { Enabled: true, ExecuteCommands: true };

        var path = context.Request.Path;
        if (IsAlwaysAllowed(path) || IsSessionExit(path))
        {
            await next(context);
            return;
        }

        var logger = requestServices.GetRequiredService<ILogger<LicenseRuntimeGateMiddleware>>();

        // Stage 2 operational lock enforcement (D-026, D-098, D-099): evaluated server-side from
        // durable Applied Vendor commands only (never from hardware changes or unapplied rows).
        // The scoped Infrastructure recovery sign-in route (/Account/Login?ReturnUrl=/licensing/operational-commands)
        // passes through so an Infrastructure operator with an expired session can authenticate and
        // unlock; Login.cshtml.cs refuses all non-Infrastructure accounts while locked (D-098).
        if (operationalControlEnabled && !IsOperationalRecoveryLoginRequest(context))
        {
            var operationalControlService = requestServices.GetService<Infrastructure.VendorCommands.ICustomerOperationalControlStateService>();
            if (operationalControlService is not null)
            {
                var activeCompanyId = TryResolveAuthenticatedCompanyId(context, requestServices);
                var opSnapshot = await operationalControlService.ResolveAsync(activeCompanyId, context.RequestAborted);
                if (opSnapshot.IsLocked)
                {
                    var isDedicated = string.Equals(
                        gate.DeploymentMode,
                        LicenseDeploymentModes.Dedicated,
                        StringComparison.OrdinalIgnoreCase);

                    if (isDedicated && IsReadRequest(context.Request.Method))
                    {
                        // D-026: Dedicated operational lock keeps reads available and never deletes data.
                    }
                    else
                    {
                        var errorCode = (isDedicated, opSnapshot.InstallationLocked) switch
                        {
                            (true, true) => "installation_operationally_locked",
                            (true, false) => "company_operationally_locked",
                            (false, true) => "installation_cloud_operationally_locked",
                            (false, false) => "company_cloud_operationally_locked"
                        };

                        await DenyOperationalLockAsync(context, errorCode, gate.DeploymentMode, opSnapshot);
                        logger.LogInformation(
                            "Operational command gate denied request. Scope={Scope} CommandId={CommandId} DeploymentMode={DeploymentMode}.",
                            opSnapshot.LockScope,
                            opSnapshot.ActiveLockCommandId,
                            gate.DeploymentMode);
                        return;
                    }
                }
            }
        }

        if (!gate.Enabled)
        {
            await next(context);
            return;
        }

        // Temporary Development-only bypass: Trade module paths skip ONLY the installation-level
        // license state stage below when the explicit DevelopmentLicenseBypass:EnableTrade flag is
        // active. The operational-lock stage above is never skipped (it is not a commercial-license
        // control), and the bypass guard itself is fail-closed: it reports an active bypass only in
        // the Development environment with the flag enabled — a Production host with the flag
        // enabled refuses to start (ValidateOnStart).
        if (requestServices.GetService<DevelopmentLicenseBypass>() is { IsTradeBypassActive: true } &&
            IsTradeModulePath(context.Request.Path))
        {
            await next(context);
            return;
        }

        // Infrastructure-only recovery sign-in (D-142 / D-098): the customer cannot log in before a
        // license exists, but an operator must be able to reach the activation/recovery surface. This
        // admits exactly GET+POST of /Account/Login carrying one of the two explicit recovery
        // destinations; the page then refuses every account that is not the Infrastructure operator
        // while the installation has no usable license, so no company session can be created through
        // this surface. Every other path stays fail-closed, and this admission runs AFTER the
        // operational-lock stage above, which still denies on POST for a non-Infrastructure principal.
        if (await IsInfrastructureRecoverySignInAsync(context))
        {
            await next(context);
            return;
        }

        var stateService = requestServices.GetRequiredService<ILicenseRuntimeStateService>();

        var snapshot = await stateService.ResolveAsync(context.RequestAborted);
        switch (snapshot.State)
        {
            case LicenseRuntimeState.Active:
                await next(context);
                return;

            case LicenseRuntimeState.Restricted when
                string.Equals(snapshot.DeploymentMode, LicenseDeploymentModes.Dedicated, StringComparison.OrdinalIgnoreCase):
                // D-059 §7: expiry never deletes or locks data; reads stay available, ordinary
                // writes stop. No implicit grace period applies.
                // D-026: the restricted Dedicated state keeps login; the sign-in POST is the only
                // non-read request admitted besides always-allowed/session-exit paths.
                if (IsReadRequest(context.Request.Method) || IsLoginSubmission(context))
                {
                    await next(context);
                    return;
                }

                await DenyAsync(context, StatusCodes.Status403Forbidden, "license_restricted", snapshot);
                logger.LogInformation(
                    "License gate denied a write while restricted. DeploymentMode={DeploymentMode}.",
                    snapshot.DeploymentMode);
                return;

            default:
                // Unlicensed, Invalid, and Restricted under Cloud (D-098: normal operations stop,
                // renewal/recovery stay reachable) all fail closed for normal requests.
                var (status, errorCode) = snapshot.State switch
                {
                    LicenseRuntimeState.Restricted => (StatusCodes.Status403Forbidden, "license_cloud_expired"),
                    LicenseRuntimeState.Unlicensed => (StatusCodes.Status503ServiceUnavailable, "license_required"),
                    _ => (StatusCodes.Status503ServiceUnavailable, "license_invalid")
                };
                // D-142 routing contract: while the installation has no usable license, a browser is
                // never stranded on a raw JSON denial and never asked to sign in first. Every HTML
                // navigation goes to the activation page, regardless of the FirstActivation switch:
                // the page itself degrades safely when the anonymous surface is off, expired or
                // reverse-proxy-suppressed (it then renders the Infrastructure import screen), and
                // the activation API below keeps answering 404 fail-closed, so this redirect opens
                // no anonymous bootstrap path and no data path.
                if (snapshot.State == LicenseRuntimeState.Unlicensed &&
                    IsHtmlNavigation(context.Request))
                {
                    context.Response.Headers.CacheControl = "no-store";
                    context.Response.Redirect(ActivationPagePath);
                    return;
                }

                await DenyAsync(context, status, errorCode, snapshot);
                logger.LogInformation(
                    "License gate denied a normal request. State={State} DeploymentMode={DeploymentMode}.",
                    snapshot.State,
                    snapshot.DeploymentMode);
                return;
        }
    }

    private static Guid? TryResolveAuthenticatedCompanyId(HttpContext context, IServiceProvider requestServices)
    {
        var user = context.User;
        if (user?.Identity?.IsAuthenticated != true)
            return null;

        var workContextCookie = requestServices.GetService<Infrastructure.Tenancy.WorkContextCookie>();
        if (workContextCookie is null)
            return null;

        var userIdValue = user.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(userIdValue, out var userId) || userId == Guid.Empty)
            return null;

        var sessionId = Infrastructure.Tenancy.WorkContextCookie.GetSessionId(user);
        if (sessionId is null)
            return null;

        var selected = workContextCookie.Read(context, userId, sessionId.Value);
        return selected?.CompanyId;
    }

    private static async Task DenyOperationalLockAsync(
        HttpContext context,
        string errorCode,
        string deploymentMode,
        Infrastructure.VendorCommands.CustomerOperationalControlSnapshot snapshot)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "application/json; charset=utf-8";
        var body = System.Text.Json.JsonSerializer.Serialize(new
        {
            error = errorCode,
            state = "operationally_locked",
            scope = snapshot.LockScope,
            commandId = snapshot.ActiveLockCommandId,
            reasonCode = snapshot.ActiveLockReasonCode,
            deploymentMode = deploymentMode.ToLowerInvariant()
        });
        await context.Response.WriteAsync(body, context.RequestAborted);
    }

    private static async Task DenyAsync(HttpContext context, int statusCode, string errorCode, LicenseRuntimeStateSnapshot snapshot)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json; charset=utf-8";
        var body = System.Text.Json.JsonSerializer.Serialize(new
        {
            error = errorCode,
            state = snapshot.State.ToString().ToLowerInvariant(),
            deploymentMode = snapshot.DeploymentMode.ToLowerInvariant()
        });
        await context.Response.WriteAsync(body, context.RequestAborted);
    }

    internal static bool IsHtmlNavigation(HttpRequest request) =>
        (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) &&
        !request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) &&
        request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase);

    internal static bool IsAlwaysAllowedPath(PathString path) =>
        MatchesAnyPrefix(path, AlwaysAllowedPathPrefixes);

    internal static bool IsSessionExitPath(PathString path) =>
        MatchesAnyPrefix(path, SessionExitPathPrefixes);

    internal static bool IsTradeModulePath(PathString path) =>
        path.StartsWithSegments(TradeModuleApiPathPrefix, StringComparison.OrdinalIgnoreCase);

    internal static bool IsOperationalRecoveryLoginRequest(HttpContext context)
    {
        if (!context.Request.Path.Equals("/account/login", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var returnUrl = context.Request.Query["ReturnUrl"].FirstOrDefault()
            ?? context.Request.Query["returnUrl"].FirstOrDefault();

        return string.Equals(returnUrl?.Trim(), "/licensing/operational-commands", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// GET/POST of the sign-in page carrying one of the two explicit Infrastructure recovery
    /// destinations. The destination comes from the query string (GET) or the form (POST), and the
    /// page re-validates it before use, so it can never be turned into an arbitrary return URL.
    /// </summary>
    internal static async Task<bool> IsInfrastructureRecoverySignInAsync(HttpContext context)
    {
        if (!context.Request.Path.Equals("/account/login", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsPost(context.Request.Method))
        {
            return false;
        }

        var candidates = context.Request.Query["ReturnUrl"]
            .Concat(context.Request.Query["returnUrl"])
            .ToList();
        if (HttpMethods.IsPost(context.Request.Method) && context.Request.HasFormContentType)
        {
            // Reading the form here is safe: the request is inside the server's own pipeline and the
            // body has already been size-limited by the host. A malformed body simply fails closed.
            try
            {
                var form = await context.Request.ReadFormAsync(context.RequestAborted);
                candidates.AddRange(form["ReturnUrl"]);
                candidates.AddRange(form["ViewModel.ReturnUrl"]);
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException)
            {
                return false;
            }
        }

        foreach (var candidate in candidates)
        {
            var trimmed = candidate?.Trim();
            if (trimmed is null)
            {
                continue;
            }

            foreach (var allowed in InfrastructureRecoverySignInReturnUrls)
            {
                if (string.Equals(trimmed, allowed, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static Task WriteOperationalLockDeniedAsync(
        HttpContext context,
        string errorCode,
        string deploymentMode,
        Infrastructure.VendorCommands.CustomerOperationalControlSnapshot snapshot) =>
        DenyOperationalLockAsync(context, errorCode, deploymentMode, snapshot);

    internal static bool IsLoginSubmission(HttpContext context) =>
        HttpMethods.IsPost(context.Request.Method) &&
        context.Request.Path.Equals("/account/login", StringComparison.OrdinalIgnoreCase);

    internal static bool IsReadHttpMethod(string method) => IsReadRequest(method);

    private static bool IsAlwaysAllowed(PathString path) => IsAlwaysAllowedPath(path);

    private static bool IsSessionExit(PathString path) => IsSessionExitPath(path);

    private static bool MatchesAnyPrefix(PathString path, string[] prefixes)
    {
        foreach (var prefix in prefixes)
        {
            if (path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsReadRequest(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);
}

/// <summary>
/// Post-authentication operational lock gate (Stage 2/7): runs AFTER <c>UseAuthentication</c> so
/// company-scoped operational locks are enforced against the authenticated user's route-targeted or
/// active-membership company (never relying on pre-auth anonymous context alone).
/// </summary>
public sealed class CompanyOperationalLockMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var requestServices = context.RequestServices;
        var vendorCommands = requestServices.GetService<IOptions<Infrastructure.VendorCommands.VendorOperationalCommandConsumerOptions>>()?.Value;
        if (vendorCommands is not { Enabled: true, ExecuteCommands: true })
        {
            await next(context);
            return;
        }

        var path = context.Request.Path;
        if (LicenseRuntimeGateMiddleware.IsAlwaysAllowedPath(path) ||
            LicenseRuntimeGateMiddleware.IsSessionExitPath(path) ||
            LicenseRuntimeGateMiddleware.IsOperationalRecoveryLoginRequest(context))
        {
            await next(context);
            return;
        }

        var user = context.User;
        if (user?.Identity?.IsAuthenticated != true)
        {
            await next(context);
            return;
        }

        var isInfrastructure = string.Equals(
            user.FindFirst(Infrastructure.Tenancy.CompanyAccessService.AccountKindClaimType)?.Value,
            "Infrastructure",
            StringComparison.Ordinal);
        if (isInfrastructure)
        {
            await next(context);
            return;
        }

        var operationalControlService = requestServices.GetService<Infrastructure.VendorCommands.ICustomerOperationalControlStateService>();
        if (operationalControlService is null)
        {
            await next(context);
            return;
        }

        var targetCompanyId = await ResolveTargetCompanyIdAsync(context, requestServices);
        if (!targetCompanyId.HasValue || targetCompanyId.Value == Guid.Empty)
        {
            await next(context);
            return;
        }

        var opSnapshot = await operationalControlService.ResolveAsync(targetCompanyId.Value, context.RequestAborted);
        if (!opSnapshot.IsLocked)
        {
            await next(context);
            return;
        }

        var gate = requestServices.GetRequiredService<IOptions<LicenseRuntimeGateOptions>>().Value;
        var isDedicated = string.Equals(
            gate.DeploymentMode,
            LicenseDeploymentModes.Dedicated,
            StringComparison.OrdinalIgnoreCase);

        if (isDedicated && LicenseRuntimeGateMiddleware.IsReadHttpMethod(context.Request.Method))
        {
            await next(context);
            return;
        }

        var errorCode = (isDedicated, opSnapshot.InstallationLocked) switch
        {
            (true, true) => "installation_operationally_locked",
            (true, false) => "company_operationally_locked",
            (false, true) => "installation_cloud_operationally_locked",
            (false, false) => "company_cloud_operationally_locked"
        };

        await LicenseRuntimeGateMiddleware.WriteOperationalLockDeniedAsync(context, errorCode, gate.DeploymentMode, opSnapshot);
        var logger = requestServices.GetRequiredService<ILogger<CompanyOperationalLockMiddleware>>();
        logger.LogInformation(
            "Post-auth company operational lock denied request. CompanyId={CompanyId} Scope={Scope} CommandId={CommandId} DeploymentMode={DeploymentMode}.",
            targetCompanyId.Value,
            opSnapshot.LockScope,
            opSnapshot.ActiveLockCommandId,
            gate.DeploymentMode);
    }

    private static async Task<Guid?> ResolveTargetCompanyIdAsync(HttpContext context, IServiceProvider requestServices)
    {
        // 1. Explicit route-level company target (covers endpoints authorizing a company directly,
        //    independently of the selected work-context cookie).
        if (context.Request.RouteValues.TryGetValue("companyId", out var rawRouteCompanyId) &&
            Guid.TryParse(rawRouteCompanyId?.ToString(), out var routeCompanyId) &&
            routeCompanyId != Guid.Empty)
        {
            return routeCompanyId;
        }

        // 2. Authenticated work-context cookie verified against live active company membership.
        var userIdValue = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (!Guid.TryParse(userIdValue, out var userId) || userId == Guid.Empty)
        {
            return null;
        }

        var sessionId = Infrastructure.Tenancy.WorkContextCookie.GetSessionId(context.User);
        if (sessionId is null)
        {
            return null;
        }

        var workContextCookie = requestServices.GetService<Infrastructure.Tenancy.WorkContextCookie>();
        var selected = workContextCookie?.Read(context, userId, sessionId.Value);
        if (!selected.HasValue || selected.Value.CompanyId == Guid.Empty)
        {
            return null;
        }

        var selectedCompanyId = selected.Value.CompanyId;
        var companyAccess = requestServices.GetService<Infrastructure.Tenancy.CompanyAccessService>();
        if (companyAccess is not null)
        {
            var access = await companyAccess.FindAccessibleCompanyAsync(userId, selectedCompanyId, context.RequestAborted);
            if (access is null)
            {
                return null;
            }
        }

        return selectedCompanyId;
    }
}

/// <summary>DI registration for the license-first runtime gate.</summary>
public static class LicenseRuntimeGateServiceCollectionExtensions
{
    public static IServiceCollection AddLicenseRuntimeGate(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<LicenseRuntimeGateOptions>()
            .Bind(configuration.GetSection(LicenseRuntimeGateOptions.SectionName))
            .PostConfigure(gate =>
            {
                var configuredMode = configuration[LicenseRuntimeGateOptions.DeploymentModeSectionName];
                if (!string.IsNullOrWhiteSpace(configuredMode))
                {
                    gate.DeploymentMode = configuredMode;
                }
            })
            .Validate(
                gate => gate.Enabled,
                "Customer host configuration error: Licensing:RuntimeGate:Enabled must be true; refusing to start without the license gate.")
            .Validate(
                gate => string.Equals(gate.DeploymentMode, LicenseDeploymentModes.Dedicated, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(gate.DeploymentMode, LicenseDeploymentModes.Cloud, StringComparison.OrdinalIgnoreCase),
                "Licensing:DeploymentMode must be either Dedicated or Cloud.")
            .ValidateOnStart();

        services.AddScoped<ILicenseRuntimeStateService, LicenseRuntimeStateService>();
        return services;
    }
}
