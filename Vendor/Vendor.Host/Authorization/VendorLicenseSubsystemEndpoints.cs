using System.Diagnostics;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>Direct subsystem change of an issued installation-level license (D-158).</summary>
public static class VendorLicenseSubsystemEndpoints
{
    public static IEndpointRouteBuilder MapVendorLicenseSubsystemEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/vendor/licenses/{id:guid}/subsystems", async (
            Guid id, ChangeLicenseSubsystemsRequest request, HttpContext context, IAntiforgery antiforgery,
            IAuthorizationService authorization, UserManager<VendorAdminUser> users,
            VendorLicenseAmendmentIssuanceService issuance, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            // Enforced by exception, not by a caller-derived flag (CWE-807); see the customer status change.
            try { await antiforgery.ValidateRequestAsync(context); }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            }
            // It edits and signs a license, so both permissions are required, each scoped to this license.
            foreach (var permission in new[]
                     { VendorPermissionCatalog.LicensesManage, VendorPermissionCatalog.LicensesIssue })
            {
                var access = await authorization.AuthorizeAsync(context.User,
                    new VendorResourceDescriptor("license", id),
                    VendorResourceCatalog.PolicyFor("license", permission));
                if (!access.Succeeded) return Results.Forbid();
            }
            if (!VendorBusinessMutationRules.TryDecodeRowVersion(request.RowVersion, out var expectedVersion))
                return Results.BadRequest(new { error = "invalid_row_version" });
            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();

            var result = await issuance.ReissueSubsystemsAsync(id, expectedVersion,
                request.Subsystems ?? Array.Empty<string>(), actor.Id,
                Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N"), ct);
            return result.Succeeded
                ? Results.NoContent()
                : Results.Json(new { error = result.ErrorCode }, statusCode: result.StatusCode);
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesIssue));
        return endpoints;
    }
}

public sealed record ChangeLicenseSubsystemsRequest(string? RowVersion, IReadOnlyList<string>? Subsystems);
