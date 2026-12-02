using System.Diagnostics;
using System.Security.Claims;
using Faranou.Vendor.Persistence;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authentication;

public static class VendorAdminSessionEndpoints
{
    public static IEndpointRouteBuilder MapVendorAdminSessionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints
            .MapGroup("/api/auth/sessions")
            .RequireAuthorization();

        group.MapGet("/", async (
            HttpContext context,
            VendorDbContext db,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var userIdRaw = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!Guid.TryParse(userIdRaw, out var userId))
            {
                return Results.Unauthorized();
            }

            var currentSid = VendorAdminSessionService.ReadSessionId(context.User);
            var now = timeProvider.GetUtcNow();
            var recentCutoff = now.AddDays(-14);

            var rows = await db.AdminSessions
                .AsNoTracking()
                .Where(item => item.UserId == userId && (item.RevokedAtUtc == null || item.RevokedAtUtc >= recentCutoff))
                .OrderByDescending(item => item.LastSeenAtUtc)
                .ThenByDescending(item => item.CreatedAtUtc)
                .Take(30)
                .ToListAsync(cancellationToken);

            var items = rows.Select(item =>
            {
                var isActive = item.RevokedAtUtc is null && item.ExpiresAtUtc > now;
                return new
                {
                    id = item.Id,
                    isCurrent = currentSid.HasValue && item.Id == currentSid.Value,
                    isActive,
                    status = item.RevokedAtUtc.HasValue ? "Revoked" : item.ExpiresAtUtc <= now ? "Expired" : "Active",
                    authMethod = item.AuthMethod,
                    clientIpMasked = item.ClientIpMasked,
                    browserSummary = item.BrowserSummary ?? "مرورگر نامشخص",
                    createdAtUtc = item.CreatedAtUtc,
                    lastSeenAtUtc = item.LastSeenAtUtc,
                    expiresAtUtc = item.ExpiresAtUtc,
                    revokedAtUtc = item.RevokedAtUtc,
                    revokeReason = item.RevokeReason
                };
            }).ToList();

            return Results.Ok(new
            {
                idleTimeoutMinutes = (int)VendorSessionPolicy.IdleTimeout.TotalMinutes,
                currentSessionId = currentSid,
                activeCount = items.Count(item => item.isActive),
                items
            });
        });

        group.MapDelete("/{sessionId:guid}", async (
            Guid sessionId,
            HttpContext context,
            IAntiforgery antiforgery,
            VendorAdminSessionService sessionService,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            }

            var userIdRaw = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!Guid.TryParse(userIdRaw, out var userId))
            {
                return Results.Unauthorized();
            }

            var currentSid = VendorAdminSessionService.ReadSessionId(context.User);
            var isCurrent = currentSid.HasValue && currentSid.Value == sessionId;
            var correlationId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;

            var revoked = await sessionService.RevokeSessionAsync(
                userId,
                sessionId,
                isCurrent ? "self_signout" : "manual_revoke",
                correlationId,
                cancellationToken);
            if (!revoked)
            {
                return Results.NotFound(new { error = "session_not_found" });
            }

            if (isCurrent)
            {
                await context.SignOutAsync(IdentityConstants.ApplicationScheme);
                await context.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);
                await context.SignOutAsync(IdentityConstants.TwoFactorRememberMeScheme);
            }

            return Results.Ok(new { revoked = true, signedOutCurrent = isCurrent });
        }).RequireRateLimiting("vendor-auth");

        group.MapPost("/revoke-others", async (
            HttpContext context,
            IAntiforgery antiforgery,
            VendorAdminSessionService sessionService,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            }

            var userIdRaw = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!Guid.TryParse(userIdRaw, out var userId))
            {
                return Results.Unauthorized();
            }

            var currentSid = VendorAdminSessionService.ReadSessionId(context.User);
            if (!currentSid.HasValue)
            {
                return Results.BadRequest(new { error = "current_session_missing" });
            }

            var correlationId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
            await using var transaction = await context.RequestServices
                .GetRequiredService<VendorDbContext>()
                .Database.BeginTransactionAsync(cancellationToken);
            var revokedCount = await sessionService.RevokeOtherSessionsAsync(
                userId,
                currentSid.Value,
                "revoke_others",
                correlationId,
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return Results.Ok(new { revokedCount });
        }).RequireRateLimiting("vendor-auth");

        return endpoints;
    }
}
