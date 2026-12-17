using Infrastructure.Licensing;
using Infrastructure.Licensing.InstallationRegistration;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Server.Api;

/// <summary>
/// Local surface of the automatic installation registration (PR #991 contract implementation).
/// Loopback-only, anonymous like the first-activation surface (D-142): the caller gets no session,
/// cookie or permission — the endpoint only triggers the already-signed registration service.
/// Disabled deployments answer 404 without revealing anything.
/// </summary>
public static class LicensingInstallationRegistrationEndpoints
{
    private static readonly string[] LocalHosts = ["localhost", "127.0.0.1", "[::1]", "::1"];
    private static readonly string[] ForwardingHeaders = ["X-Forwarded-For", "X-Forwarded-Host", "X-Forwarded-Proto", "Forwarded"];

    public static IEndpointRouteBuilder MapLicensingInstallationRegistrationEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/licensing/installation-registration", RegisterAsync)
            .AllowAnonymous()
            .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ActivationPolicy);
        return api;
    }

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
        "installation_registration_transport_failed" or "installation_registration_vendor_unavailable" or
            "installation_registration_vendor_key_untrusted" or "installation_registration_response_verification_failed" =>
            StatusCodes.Status503ServiceUnavailable,
        _ => StatusCodes.Status409Conflict,
    };

    private static async Task<IResult> RegisterAsync(
        HttpContext context,
        [FromServices] IAntiforgery antiforgery,
        [FromServices] CustomerInstallationRegistrationService service,
        [FromServices] ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        if (!IsEnabled(context))
            return TypedResults.NotFound();

        if (!LicensingActivationEndpoints.IsLocalRequest(context))
        {
            loggerFactory.CreateLogger("Server.Api.LicensingInstallationRegistration")
                .LogWarning("Installation registration refused: request is not local.");
            return Fail(context, "installation_registration_local_only", StatusCodes.Status403Forbidden);
        }

        if (!await antiforgery.IsRequestValidAsync(context))
            return Fail(context, "installation_registration_antiforgery_invalid", StatusCodes.Status400BadRequest);

        var result = await service.RegisterAsync(cancellationToken);

        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
        if (!result.Succeeded)
            return Fail(context, result.ErrorCode ?? "installation_registration_failed", MapStatus(result.ErrorCode));

        return TypedResults.Ok(new
        {
            registered = true,
            alreadyRegistered = result.AlreadyRegistered,
            decision = result.Decision,
            vendorInstallationReference = result.VendorInstallationReference,
            assuranceLevel = result.AssuranceLevel
        });
    }
}
