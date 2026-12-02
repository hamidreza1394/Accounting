using System.Diagnostics;
using System.Security.Claims;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authentication;

public sealed class VendorAdminSessionService(
    VendorDbContext db,
    IVendorAuditWriter auditWriter,
    TimeProvider timeProvider)
{
    public static Guid? ReadSessionId(ClaimsPrincipal? principal)
    {
        var raw = principal?.FindFirstValue(VendorSessionPolicy.SessionIdClaimType);
        return Guid.TryParse(raw, out var id) && id != Guid.Empty ? id : null;
    }

    public async Task<VendorAdminSession> IssueSessionAsync(
        Guid userId,
        string authMethod,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var session = new VendorAdminSession
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            AuthMethod = authMethod,
            ClientIpMasked = VendorClientTelemetryMasking.MaskIpAddress(httpContext.Connection.RemoteIpAddress),
            BrowserSummary = VendorClientTelemetryMasking.SummarizeUserAgent(httpContext.Request.Headers.UserAgent.ToString()),
            CreatedAtUtc = now,
            LastSeenAtUtc = now,
            ExpiresAtUtc = now.Add(VendorSessionPolicy.IdleTimeout)
        };

        db.AdminSessions.Add(session);
        await db.SaveChangesAsync(cancellationToken);
        return session;
    }

    public async Task ValidateAndTouchPrincipalAsync(CookieValidatePrincipalContext context)
    {
        if (context.Principal?.Identity?.IsAuthenticated != true)
        {
            return;
        }

        var sessionId = ReadSessionId(context.Principal);
        if (!sessionId.HasValue)
        {
            return;
        }

        var userIdRaw = context.Principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdRaw, out var userId))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
            return;
        }

        var now = timeProvider.GetUtcNow();
        var session = await db.AdminSessions
            .SingleOrDefaultAsync(
                item => item.Id == sessionId.Value && item.UserId == userId,
                context.HttpContext.RequestAborted);

        if (session is null || session.RevokedAtUtc.HasValue || session.ExpiresAtUtc <= now)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
            return;
        }

        if (!VendorSessionPolicy.IsProbeRequest(context.HttpContext) &&
            now - session.LastSeenAtUtc >= VendorSessionPolicy.RenewalThreshold)
        {
            session.LastSeenAtUtc = now;
            session.ExpiresAtUtc = now.Add(VendorSessionPolicy.IdleTimeout);
            try
            {
                await db.SaveChangesAsync(context.HttpContext.RequestAborted);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Concurrent requests on the same active session do not invalidate the ticket unless revoked.
                db.ChangeTracker.Clear();
            }
        }
    }

    public async Task<bool> RevokeSessionAsync(
        Guid actorUserId,
        Guid sessionId,
        string revokeReason,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var session = await db.AdminSessions
            .SingleOrDefaultAsync(
                item => item.Id == sessionId && item.UserId == actorUserId,
                cancellationToken);
        if (session is null)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return false;
        }

        if (!session.RevokedAtUtc.HasValue)
        {
            session.RevokedAtUtc = now;
            session.RevokedByUserId = actorUserId;
            session.RevokeReason = revokeReason;

            await auditWriter.AppendAsync(new VendorAuditWriteRequest(
                actorUserId,
                "vendor.auth.session.revoked",
                nameof(VendorAdminSession),
                session.Id.ToString("D"),
                correlationId), cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<int> RevokeOtherSessionsAsync(
        Guid userId,
        Guid? keepSessionId,
        string revokeReason,
        string correlationId,
        CancellationToken cancellationToken,
        bool writeAudit = true)
    {
        var now = timeProvider.GetUtcNow();
        var sessions = await db.AdminSessions
            .Where(item =>
                item.UserId == userId &&
                item.RevokedAtUtc == null &&
                item.ExpiresAtUtc > now &&
                (!keepSessionId.HasValue || item.Id != keepSessionId.Value))
            .ToListAsync(cancellationToken);

        if (sessions.Count == 0)
        {
            return 0;
        }

        foreach (var item in sessions)
        {
            item.RevokedAtUtc = now;
            item.RevokedByUserId = userId;
            item.RevokeReason = revokeReason;
        }

        if (writeAudit)
        {
            await auditWriter.AppendAsync(new VendorAuditWriteRequest(
                userId,
                "vendor.auth.session.revoked-others",
                nameof(VendorAdminUser),
                userId.ToString("D"),
                correlationId), cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        return sessions.Count;
    }
}
