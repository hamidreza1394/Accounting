using System.Diagnostics;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace Faranou.Vendor.Host.Authentication;

public static class VendorPasswordChangeEndpoints
{
    public static IEndpointRouteBuilder MapVendorPasswordChange(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/auth/change-password", async (
            ChangePasswordRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users,
            SignInManager<VendorAdminUser> signInManager,
            VendorDbContext db,
            VendorAdminSessionService sessionService,
            IVendorAuditWriter auditWriter) =>
        {
            context.Response.Headers.CacheControl = "no-store";

            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "Invalid anti-forgery token." });
            }

            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.IsEnabled)
            {
                return Results.Unauthorized();
            }

            if (string.IsNullOrEmpty(request.CurrentPassword) ||
                string.IsNullOrEmpty(request.NewPassword) ||
                request.CurrentPassword.Length > 1024 ||
                request.NewPassword.Length is < 14 or > 1024 ||
                string.Equals(request.CurrentPassword, request.NewPassword, StringComparison.Ordinal) ||
                !VendorSecurityCredentialsPolicy.EvaluatePassword(request.NewPassword, user.UserName, user.Email).IsValid)
            {
                return Results.BadRequest(new { error = "Password change failed. Check the current password and password policy." });
            }

            var currentSid = VendorAdminSessionService.ReadSessionId(context.User);
            var preservedClaims = context.User.FindAll("amr")
                .Select(claim => new System.Security.Claims.Claim("amr", claim.Value))
                .ToList();
            if (currentSid.HasValue)
            {
                preservedClaims.Add(new System.Security.Claims.Claim(
                    VendorSessionPolicy.SessionIdClaimType,
                    currentSid.Value.ToString("D")));
            }

            var correlationId = Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
            // The Identity update, other-session revocation, and hash-chain audit entry share one SQL Server transaction.
            await using var transaction = await db.Database.BeginTransactionAsync(context.RequestAborted);
            var mustChangePassword = user.MustChangePassword;
            user.MustChangePassword = false;
            var result = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
            if (!result.Succeeded)
            {
                user.MustChangePassword = mustChangePassword;
                await transaction.RollbackAsync(CancellationToken.None);
                return Results.BadRequest(new { error = "Password change failed. Check the current password and password policy." });
            }

            await sessionService.RevokeOtherSessionsAsync(
                user.Id,
                currentSid,
                "password_changed",
                correlationId,
                context.RequestAborted,
                writeAudit: false);

            await auditWriter.AppendAsync(new VendorAuditWriteRequest(
                user.Id,
                "admin.password.changed",
                nameof(VendorAdminUser),
                user.Id.ToString("D"),
                correlationId), context.RequestAborted);
            await transaction.CommitAsync(context.RequestAborted);

            // Re-issue this session with the new security stamp while preserving verified "amr" and "sid" claims (D-126).
            await signInManager.SignInWithClaimsAsync(user, isPersistent: false, preservedClaims);

            return Results.Ok(new { changed = true, mustChangePassword = false });
        })
        .RequireAuthorization()
        .RequireRateLimiting("vendor-password-change");

        return endpoints;
    }

    public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
}
