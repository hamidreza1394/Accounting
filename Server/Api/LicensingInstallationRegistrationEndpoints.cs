using Infrastructure.Licensing.InstallationRegistration;
using Faranou.Licensing.Contracts;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Server.Api;

/// <summary>
/// Local surface of the offline-first installation registration (PR #991 contract implementation).
/// Loopback-only, anonymous like the first-activation surface (D-142): the caller gets no session,
/// cookie or permission — the endpoints only export the signed request file and import the
/// Vendor-signed response file through the local registration service. Antiforgery validation is
/// enforced by an endpoint filter before the handler runs. Disabled deployments answer 404.
/// </summary>
public static class LicensingInstallationRegistrationEndpoints
{
    private static readonly string[] LocalHosts = ["localhost", "127.0.0.1", "[::1]", "::1"];
    private static readonly string[] ForwardingHeaders = ["X-Forwarded-For", "X-Forwarded-Host", "X-Forwarded-Proto", "Forwarded"];

    public static IEndpointRouteBuilder MapLicensingInstallationRegistrationEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/licensing/installation-registration/request", ExportRequestAsync)
            .AllowAnonymous()
            .AddEndpointFilter<LocalAntiforgeryValidationFilter>()
            .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ActivationPolicy);
        api.MapPost("/licensing/installation-registration/response", ImportResponseAsync)
            .AllowAnonymous()
            .AddEndpointFilter<LocalAntiforgeryValidationFilter>()
            .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ActivationPolicy);
        return api;
    }

    /// <summary>Endpoint filter that validates the antiforgery token before the handler runs.</summary>
    private sealed class LocalAntiforgeryValidationFilter : IEndpointFilter
    {
        public async ValueTask<object?> InvokeAsync(
            EndpointFilterInvocationContext context, EndpointFilterDelegate next)
        {
            var httpContext = context.HttpContext;
            var antiforgery = httpContext.RequestServices.GetRequiredService<IAntiforgery>();
            if (!await antiforgery.IsRequestValidAsync(httpContext))
                return Fail(httpContext, "installation_registration_antiforgery_invalid", StatusCodes.Status400BadRequest);
            return await next(context);
        }
    }

    public sealed record ImportInstallationRegistrationResponseRequest(string? ResponseFilePath);

    private static bool IsEnabled(HttpContext context) =>
        context.RequestServices.GetService<IOptions<InstallationRegistrationOptions>>()!.Value.Enabled;

    /// <summary>Loopback peer, local Host header and no unprocessed forwarding header (same rule as D-142 T-A7).</summary>
    internal static bool IsLocalRequest(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        if (address is null)
            return false;
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (!System.Net.IPAddress.IsLoopback(address))
            return false;
        if (ForwardingHeaders.Any(header => context.Request.Headers.ContainsKey(header)))
            return false;
        var host = context.Request.Host.Host;
        return LocalHosts.Contains(host, StringComparer.OrdinalIgnoreCase) || LocalHosts.Contains("[" + host + "]");
    }

    private static IResult Fail(HttpContext context, string code, int status)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
        return TypedResults.Problem(
            title: "ثبت هویت نصب انجام نشد.", detail: code, statusCode: status);
    }

    private static int MapStatus(string? errorCode) => errorCode switch
    {
        "installation_registration_disabled" => StatusCodes.Status404NotFound,
        "installation_registration_response_file_invalid" or
            "installation_registration_request_not_found" or
            "installation_registration_request_scope_mismatch" or
            "installation_registration_request_invalid" => StatusCodes.Status400BadRequest,
        _ => StatusCodes.Status409Conflict,
    };

    private static bool CheckEnabledAndLocal(HttpContext context, out IResult? failure)
    {
        if (!IsEnabled(context))
        {
            failure = TypedResults.NotFound();
            return false;
        }

        if (!IsLocalRequest(context))
        {
            context.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("Server.Api.LicensingInstallationRegistration")
                .LogWarning("Installation registration refused: request is not local.");
            failure = Fail(context, "installation_registration_local_only", StatusCodes.Status403Forbidden);
            return false;
        }

        failure = null;
        return true;
    }

    private static async Task<IResult> ExportRequestAsync(
        HttpContext context,
        [FromServices] CustomerInstallationRegistrationService service,
        CancellationToken cancellationToken)
    {
        if (!CheckEnabledAndLocal(context, out var refusal))
            return refusal!;

        var result = await service.ExportRequestAsync(cancellationToken);

        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
        if (!result.Succeeded)
            return Fail(context, result.ErrorCode ?? "installation_registration_failed", MapStatus(result.ErrorCode));

        return TypedResults.Ok(new
        {
            exported = !result.AlreadyRegistered,
            alreadyRegistered = result.AlreadyRegistered,
            requestId = result.RequestId,
            requestFilePath = result.FilePath,
            decision = result.Decision,
            vendorInstallationReference = result.VendorInstallationReference,
            assuranceLevel = result.AssuranceLevel
        });
    }

    private static async Task<IResult> ImportResponseAsync(
        ImportInstallationRegistrationResponseRequest? request,
        HttpContext context,
        [FromServices] CustomerInstallationRegistrationService service,
        CancellationToken cancellationToken)
    {
        if (!CheckEnabledAndLocal(context, out var refusal))
            return refusal!;

        var result = await service.ImportResponseAsync(request?.ResponseFilePath, cancellationToken);

        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
        if (!result.Succeeded)
            return Fail(context, result.ErrorCode ?? "installation_registration_failed", MapStatus(result.ErrorCode));

        return TypedResults.Ok(new
        {
            // "registered" reports a locally accepted registration only; a processed Rejected or
            // PendingReview decision is a successful import but does not make this installation
            // registered. The decision field carries the exact Vendor outcome.
            registered = string.Equals(result.Decision, InstallationRegistrationContract.DecisionAccepted, StringComparison.Ordinal),
            imported = true,
            requestId = result.RequestId,
            decision = result.Decision,
            vendorInstallationReference = result.VendorInstallationReference,
            assuranceLevel = result.AssuranceLevel,
            errorCode = result.ErrorCode
        });
    }
}
