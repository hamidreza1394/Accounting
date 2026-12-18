using System.Text;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Operator-facing offline-first intake of the signed Customer installation registration envelope
/// (PR #991 contract implementation). The online anonymous machine-to-machine route is not part
/// of this phase: an authorized operator imports the signed request file and receives the signed
/// response file. Antiforgery validation and the <c>vendor.installations.manage</c> permission are
/// enforced by the endpoint filter and endpoint metadata before the handler runs. PendingReview
/// rows can be inspected and resolved by an authorized operator with an explicit reason; every
/// decision records the actor in the audit chain and preserves baseline history.
/// </summary>
public static class VendorInstallationRegistrationEndpoints
{
    public const int MaximumBodyBytes = 64 * 1024;
    public const string InvalidAntiforgeryErrorCode = "invalid_antiforgery_token";

    public static IEndpointRouteBuilder MapVendorInstallationRegistrationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/vendor/installations/registration");

        // Operator offline import of the signed Customer request file. The response body is the
        // signed response envelope file the customer server imports.
        group.MapPost("/import", async (
            InstallationRegistrationRequestEnvelope? envelope,
            HttpContext context,
            UserManager<VendorAdminUser> users,
            VendorInstallationRegistrationService service,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.Pragma = "no-cache";
            var actor = await users.GetUserAsync(context.User);
            if (actor is null || string.IsNullOrWhiteSpace(actor.UserName))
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

            context.Response.Headers.ContentDisposition =
                $"attachment; filename=\"installation-registration-response-{envelope!.RequestJsonSha256()}.json\"";
            return Results.Text(result.ResponseEnvelopeJson, "application/json", Encoding.UTF8);
        })
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.InstallationsManage))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaximumBodyBytes))
            .AddEndpointFilter<AntiforgeryValidationFilter>();

        // PendingReview evidence for the authorized operator: full metadata plus the diff context
        // needed to decide (the pending row never mutates the current baseline by itself).
        group.MapGet("/pending-review", async (
            HttpContext context,
            IAuthorizationService authorization,
            VendorDbContext db,
            CancellationToken ct) =>
        {
            if (!(await authorization.AuthorizeAsync(
                    context.User,
                    VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.InstallationsRead))).Succeeded)
                return Results.Forbid();

            context.Response.Headers.CacheControl = "no-store";
            var rows = await db.InstallationRegistrations.AsNoTracking()
                .Where(item => item.Status == VendorInstallationRegistrationStatuses.PendingReview)
                .OrderBy(item => item.RegisteredAtUtc)
                .Select(item => new
                {
                    item.Id,
                    item.CustomerReference,
                    item.InstallationId,
                    item.BaselineVersion,
                    item.Decision,
                    item.ErrorCode,
                    item.KeyId,
                    item.KeyVersion,
                    item.PublicKeyFingerprintSha256,
                    item.AssuranceLevel,
                    item.ProviderName,
                    item.HardwareProfileSha256,
                    item.HardwareProfileJson,
                    item.SoftwareProfileJson,
                    item.RequestId,
                    item.RegisteredAtUtc
                })
                .ToListAsync(ct);
            return Results.Ok(new { items = rows });
        })
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.InstallationsRead));

        // Authorized operator decision on one PendingReview row. Approval supersedes the previous
        // Current baseline of the same installation; rejection records a terminal Rejected row.
        group.MapPost("/{id:guid}/decision", async (
            Guid id,
            RegistrationDecisionRequest? request,
            HttpContext context,
            IAuthorizationService authorization,
            UserManager<VendorAdminUser> users,
            VendorInstallationRegistrationService service,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.Pragma = "no-cache";
            if (!(await authorization.AuthorizeAsync(
                    context.User,
                    VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.InstallationsManage))).Succeeded)
                return Results.Forbid();

            var actor = await users.GetUserAsync(context.User);
            if (actor is null || string.IsNullOrWhiteSpace(actor.UserName))
                return Results.Forbid();

            var correlationId = System.Diagnostics.Activity.Current?.TraceId.ToString();
            var result = await service.DecidePendingReviewAsync(
                id, actor.Id, request?.Decision, request?.Reason, correlationId, ct);
            if (!result.Succeeded)
                return Results.Json(
                    new { error = result.ErrorCode ?? "installation_registration_decision_failed" },
                    statusCode: result.StatusCode);

            return Results.Ok(new
            {
                registrationId = result.RegistrationId,
                status = result.Status,
                decision = result.Decision
            });
        })
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.InstallationsManage))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaximumBodyBytes))
            .AddEndpointFilter<AntiforgeryValidationFilter>();

        return endpoints;
    }

    public sealed record RegistrationDecisionRequest(string? Decision, string? Reason);

    /// <summary>
    /// Endpoint filter that validates the antiforgery token before the secured handler runs.
    /// Keeping it out of the handler body makes the middleware-style guard explicit and avoids a
    /// user-controlled branch around the sensitive operation.
    /// </summary>
    private sealed class AntiforgeryValidationFilter : IEndpointFilter
    {
        public async ValueTask<object?> InvokeAsync(
            EndpointFilterInvocationContext context, EndpointFilterDelegate next)
        {
            var httpContext = context.HttpContext;
            var antiforgery = httpContext.RequestServices.GetRequiredService<IAntiforgery>();
            if (!await antiforgery.IsRequestValidAsync(httpContext))
            {
                httpContext.Response.Headers.CacheControl = "no-store";
                httpContext.Response.Headers.Pragma = "no-cache";
                return Results.BadRequest(new { error = InvalidAntiforgeryErrorCode });
            }

            return await next(context);
        }
    }
}

internal static class InstallationRegistrationEnvelopeExtensions
{
    /// <summary>Stable file-name token derived from the request content hash (no request payload).</summary>
    public static string RequestJsonSha256(this InstallationRegistrationRequestEnvelope envelope) =>
        System.Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(envelope.RequestJson)))
            .ToLowerInvariant()[..16];
}
