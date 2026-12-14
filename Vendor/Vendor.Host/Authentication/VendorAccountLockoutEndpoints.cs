using System.Diagnostics;
using System.Security.Claims;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authentication;

public static class VendorAccountLockoutEndpoints
{
    public static IEndpointRouteBuilder MapVendorAccountLockoutEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints
            .MapGroup("/api/admin/security/lockouts")
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.AdministratorsManage));

        group.MapGet("/", async (
            int? page,
            int? pageSize,
            Guid? userId,
            HttpContext context,
            VendorDbContext db,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var now = timeProvider.GetUtcNow();
            var safePage = Math.Max(1, page ?? 1);
            var safePageSize = Math.Clamp(pageSize ?? 25, 1, 100);

            var cutoff24h = now.AddHours(-24);
            var cutoff7d = now.AddDays(-7);
            var cutoff30d = now.AddDays(-30);

            var allUsers = await db.Users
                .AsNoTracking()
                .OrderBy(item => item.UserName)
                .Select(item => new
                {
                    item.Id,
                    item.UserName,
                    item.Email,
                    item.IsEnabled,
                    item.AccessFailedCount,
                    item.LockoutEnabled,
                    item.LockoutEnd
                })
                .ToListAsync(cancellationToken);

            var lockCounts30d = await db.AccountLockoutEvents
                .AsNoTracking()
                .Where(item => item.StartedAtUtc >= cutoff30d)
                .GroupBy(item => item.UserId)
                .Select(group => new
                {
                    UserId = group.Key,
                    LockCount = group.Count(),
                    LastReason = group.OrderByDescending(x => x.StartedAtUtc).Select(x => x.ReasonCode).FirstOrDefault(),
                    LastStartedAtUtc = group.Max(x => x.StartedAtUtc)
                })
                .ToDictionaryAsync(item => item.UserId, cancellationToken);

            var adminNameLookup = allUsers.ToDictionary(
                item => item.Id,
                item => item.UserName ?? VendorClientTelemetryMasking.MaskEmail(item.Email));

            var accounts = allUsers.Select(item =>
            {
                var isLockedOut = item.LockoutEnabled && item.LockoutEnd.HasValue && item.LockoutEnd.Value > now;
                lockCounts30d.TryGetValue(item.Id, out var stats);
                return new
                {
                    id = item.Id,
                    userName = item.UserName ?? string.Empty,
                    emailMasked = VendorClientTelemetryMasking.MaskEmail(item.Email),
                    isEnabled = item.IsEnabled,
                    isLockedOut,
                    lockoutEndUtc = isLockedOut ? item.LockoutEnd : null,
                    remainingSeconds = isLockedOut && item.LockoutEnd.HasValue
                        ? Math.Max(0, (int)Math.Ceiling((item.LockoutEnd.Value - now).TotalSeconds))
                        : 0,
                    failedAttemptsCurrentWindow = item.AccessFailedCount,
                    trueLockCount30d = stats?.LockCount ?? 0,
                    lastLockReason = stats?.LastReason,
                    lastLockedAtUtc = stats?.LastStartedAtUtc
                };
            }).ToList();

            var eventsQuery = db.AccountLockoutEvents.AsNoTracking();
            if (userId.HasValue && userId.Value != Guid.Empty)
            {
                eventsQuery = eventsQuery.Where(item => item.UserId == userId.Value);
            }

            var totalEvents = await eventsQuery.CountAsync(cancellationToken);
            var rawEvents = await eventsQuery
                .OrderByDescending(item => item.StartedAtUtc)
                .ThenByDescending(item => item.Id)
                .Skip((safePage - 1) * safePageSize)
                .Take(safePageSize)
                .ToListAsync(cancellationToken);

            var events = rawEvents.Select(item =>
            {
                var status = item.UnlockedAtUtc.HasValue
                    ? "Unlocked"
                    : item.EndsAtUtc > now
                        ? "ActiveLock"
                        : "Expired";
                return new
                {
                    id = item.Id,
                    userId = item.UserId,
                    userName = item.UserNameSnapshot,
                    reasonCode = item.ReasonCode,
                    authMethod = item.AuthMethod,
                    failedAttemptCount = item.FailedAttemptCount,
                    progressiveLevel = item.ProgressiveLevel,
                    startedAtUtc = item.StartedAtUtc,
                    endsAtUtc = item.EndsAtUtc,
                    durationSeconds = item.DurationSeconds,
                    clientIpMasked = item.ClientIpMasked,
                    deviceSummary = item.DeviceSummary,
                    status,
                    unlockedAtUtc = item.UnlockedAtUtc,
                    unlockedByAdmin = item.UnlockedByUserId.HasValue && adminNameLookup.TryGetValue(item.UnlockedByUserId.Value, out var adminName)
                        ? adminName
                        : null,
                    unlockMethod = item.UnlockMethod,
                    unlockReason = item.UnlockReason
                };
            }).ToList();

            var lockoutsLast24h = await db.AccountLockoutEvents
                .AsNoTracking()
                .CountAsync(item => item.StartedAtUtc >= cutoff24h, cancellationToken);
            var lockoutsLast7d = await db.AccountLockoutEvents
                .AsNoTracking()
                .CountAsync(item => item.StartedAtUtc >= cutoff7d, cancellationToken);
            var manualUnlocksLast30d = await db.AccountLockoutEvents
                .AsNoTracking()
                .CountAsync(item => item.UnlockedAtUtc >= cutoff30d && item.UnlockMethod == "admin_manual", cancellationToken);

            return Results.Ok(new
            {
                generatedAtUtc = now,
                summary = new
                {
                    currentlyLockedAccounts = accounts.Count(item => item.isLockedOut),
                    lockoutsLast24h,
                    lockoutsLast7d,
                    manualUnlocksLast30d
                },
                accounts,
                events = new
                {
                    page = safePage,
                    pageSize = safePageSize,
                    totalCount = totalEvents,
                    items = events
                }
            });
        });

        group.MapPost("/{userId:guid}/unlock", async (
            Guid userId,
            AdminUnlockAccountRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users,
            VendorAccountLockoutService lockoutService,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            }

            var actorIdValue = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!Guid.TryParse(actorIdValue, out var actorId))
            {
                return Results.Unauthorized();
            }

            var reason = request.Reason?.Trim() ?? string.Empty;
            if (reason.Length is < 5 or > 300)
            {
                return Results.BadRequest(new { error = "invalid_unlock_reason" });
            }

            var targetUser = await users.FindByIdAsync(userId.ToString("D"));
            if (targetUser is null)
            {
                return Results.NotFound(new { error = "user_not_found" });
            }

            var correlationId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
            await lockoutService.UnlockAccountByAdminAsync(
                targetUser,
                actorId,
                reason,
                correlationId,
                cancellationToken);

            return Results.Ok(new
            {
                unlocked = true,
                userId = targetUser.Id
            });
        }).RequireRateLimiting("vendor-auth");

        return endpoints;
    }

    public sealed record AdminUnlockAccountRequest(string Reason);
}
