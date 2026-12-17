using System.Text;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Intake of the signed Customer installation registration envelope (PR #991 contract
/// implementation). Two routes share one service and one decision policy:
/// <list type="bullet">
/// <item><c>POST /api/vendor/installations/registration</c> — the online machine-to-machine route.
/// It is anonymous like the acknowledgement intake, but it is authenticated strictly by the
/// ECDSA P-256 signature of the installation key inside the envelope: nothing is read or written
/// before the contract verification succeeds. Rate-limited and size-capped.</item>
/// <item><c>POST /api/vendor/installations/registration/import</c> — the offline route: the same
/// envelope travels as a file and an authorized operator imports it. Antiforgery and the
/// <c>vendor.installations.manage</c> permission are required; the cryptographic verification and
/// the decision policy are identical, so online and offline paths cannot diverge.</item>
/// </list>
/// </summary>
public static class VendorInstallationRegistrationEndpoints
{
    public const int MaximumBodyBytes = 64 * 1024;

    public static IEndpointRouteBuilder MapVendorInstallationRegistrationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/vendor/installations");

        // M2M Customer signed registration intake. Anonymous but signature-authenticated; every
        // state mutation happens only after the contract verifies the envelope.
        group.MapPost("/registration", async (
            InstallationRegistrationRequestEnvelope? envelope,
            HttpContext context,
            VendorInstallationRegistrationService service,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.Pragma = "no-cache";
            var correlationId = System.Diagnostics.Activity.Current?.TraceId.ToString();
            var result = await service.ProcessAsync(
                envelope,
                operatorUserId: null,
                correlationId,
                ct);

            if (!result.Succeeded || result.ResponseEnvelopeJson is null)
                return Results.Json(
                    new { error = result.ErrorCode ?? "installation_registration_failed" },
                    statusCode: result.StatusCode);

            return Results.Text(result.ResponseEnvelopeJson, "application/json", Encoding.UTF8);
        })
            .AllowAnonymous()
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaximumBodyBytes))
            .RequireRateLimiting("installation-registration");

        // Operator offline/air-gapped import of the same envelope (identical verification path).
        group.MapPost("/registration/import", async (
            InstallationRegistrationRequestEnvelope? envelope,
            HttpContext context,
            IAntiforgery antiforgery,
            IAuthorizationService authorization,
            UserManager<VendorAdminUser> users,
            VendorInstallationRegistrationService service,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.Pragma = "no-cache";
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });

            var actor = await users.GetUserAsync(context.User);
            if (actor is null || string.IsNullOrWhiteSpace(actor.UserName))
                return Results.Forbid();

            if (!(await authorization.AuthorizeAsync(
                    context.User,
                    VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.InstallationsManage))).Succeeded)
                return Results.Forbid();

            var correlationId = System.Diagnostics.Activity.Current?.TraceId.ToString();
            var result = await service.ProcessAsync(
                envelope,
                actor.Id,
                correlationId,
                ct);

            if (!result.Succeeded || result.ResponseEnvelopeJson is null)
                return Results.Json(
                    new { error = result.ErrorCode ?? "installation_registration_failed" },
                    statusCode: result.StatusCode);

            return Results.Text(result.ResponseEnvelopeJson, "application/json", Encoding.UTF8);
        })
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.InstallationsManage));

        return endpoints;
    }
}
