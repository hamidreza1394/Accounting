using System.Collections.Concurrent;
using System.Diagnostics;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authentication;

/// <summary>
/// Progressive account lockout, anti-DoS per-(account, source) burst throttling, persisted lockout/unlock
/// history, and authorized administrative unlock operations for Vendor administrators.
/// </summary>
public sealed class VendorAccountLockoutMonitor
{
    private readonly ConcurrentDictionary<string, SlidingBucket> _buckets = new(StringComparer.Ordinal);
    private int _cleanupCounter;

    /// <summary>
    /// Evaluates whether a specific (accountKey, sourceIp) pair has exceeded the anti-DoS burst threshold
    /// (max 12 attempts per minute per source+account) so a single attacker IP is rate-limited before
    /// hammering SQL Server, without letting one spoofed request immediately lock out a legitimate admin.
    /// </summary>
    public bool TryAcquireAttemptSlot(string normalizedAccountKey, string sourceIpKey, DateTimeOffset nowUtc)
    {
        if (Interlocked.Increment(ref _cleanupCounter) % 256 == 0)
        {
            PruneExpired(nowUtc);
        }

        var key = $"{sourceIpKey}|{normalizedAccountKey}";
        var bucket = _buckets.GetOrAdd(key, _ => new SlidingBucket());
        return bucket.TryAcquire(nowUtc, window: TimeSpan.FromMinutes(1), limit: 12);
    }

    private void PruneExpired(DateTimeOffset nowUtc)
    {
        foreach (var pair in _buckets)
        {
            if (pair.Value.IsStale(nowUtc, TimeSpan.FromMinutes(5)))
            {
                _buckets.TryRemove(pair.Key, out _);
            }
        }
    }

    private sealed class SlidingBucket
    {
        private readonly Queue<DateTimeOffset> _timestamps = new();
        private readonly object _sync = new();

        public bool TryAcquire(DateTimeOffset nowUtc, TimeSpan window, int limit)
        {
            lock (_sync)
            {
                var cutoff = nowUtc - window;
                while (_timestamps.Count > 0 && _timestamps.Peek() <= cutoff)
                {
                    _timestamps.Dequeue();
                }

                if (_timestamps.Count >= limit)
                {
                    return false;
                }

                _timestamps.Enqueue(nowUtc);
                return true;
            }
        }

        public bool IsStale(DateTimeOffset nowUtc, TimeSpan maxIdle)
        {
            lock (_sync)
            {
                return _timestamps.Count == 0 || (nowUtc - _timestamps.Peek()) > maxIdle;
            }
        }
    }
}

public sealed class VendorAccountLockoutService(
    VendorDbContext db,
    UserManager<VendorAdminUser> users,
    IVendorAuditWriter auditWriter,
    IVendorEmailSender emailSender,
    TimeProvider timeProvider,
    ILogger<VendorAccountLockoutService> logger)
{
    private static readonly TimeSpan[] ProgressiveDurations =
    [
        TimeSpan.FromMinutes(15),
        TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(2),
        TimeSpan.FromHours(12)
    ];

    public static TimeSpan ResolveProgressiveDuration(int priorLockoutsInWindow, out int progressiveLevel)
    {
        var index = Math.Clamp(priorLockoutsInWindow, 0, ProgressiveDurations.Length - 1);
        progressiveLevel = index + 1;
        return ProgressiveDurations[index];
    }

    /// <summary>
    /// Records a failed credential or MFA verification attempt and, if the threshold transitions the
    /// account into locked-out state, applies the progressive lockout duration, writes a hash-chained
    /// audit record, and persists a <see cref="VendorAccountLockoutEvent"/> row.
    /// </summary>
    public async Task<bool> RecordFailedAttemptAsync(
        VendorAdminUser user,
        string reasonCode,
        string authMethod,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(httpContext);

        var wasLockedOut = await users.IsLockedOutAsync(user);
        var failedBefore = user.AccessFailedCount;
        await users.AccessFailedAsync(user);
        var isNowLockedOut = await users.IsLockedOutAsync(user);

        if (wasLockedOut || !isNowLockedOut)
        {
            return isNowLockedOut;
        }

        var now = timeProvider.GetUtcNow();
        var windowStart = now.AddHours(-24);
        var priorLockouts = await db.AccountLockoutEvents
            .CountAsync(
                item => item.UserId == user.Id &&
                        item.StartedAtUtc >= windowStart &&
                        item.UnlockMethod != "admin_manual",
                cancellationToken);

        var duration = ResolveProgressiveDuration(priorLockouts, out var level);
        var endsAtUtc = now.Add(duration);
        await users.SetLockoutEndDateAsync(user, endsAtUtc);

        var correlationId = Activity.Current?.TraceId.ToString() ?? httpContext.TraceIdentifier;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var audit = await auditWriter.AppendAsync(new VendorAuditWriteRequest(
            user.Id,
            "vendor.auth.account.locked",
            nameof(VendorAdminUser),
            user.Id.ToString("D"),
            correlationId), cancellationToken);

        db.AccountLockoutEvents.Add(new VendorAccountLockoutEvent
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            UserNameSnapshot = user.UserName ?? user.Email ?? user.Id.ToString("D"),
            ReasonCode = reasonCode,
            AuthMethod = authMethod,
            FailedAttemptCount = Math.Max(failedBefore + 1, users.Options.Lockout.MaxFailedAccessAttempts),
            ProgressiveLevel = level,
            StartedAtUtc = now,
            EndsAtUtc = endsAtUtc,
            DurationSeconds = (int)Math.Round(duration.TotalSeconds),
            ClientIpMasked = VendorClientTelemetryMasking.MaskIpAddress(httpContext.Connection.RemoteIpAddress),
            DeviceSummary = VendorClientTelemetryMasking.SummarizeUserAgent(httpContext.Request.Headers.UserAgent.ToString()),
            AuditEventId = audit.EventId
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(user.Email) && emailSender.IsConfigured)
        {
            try
            {
                await emailSender.SendSecurityAlertAsync(
                    user.Email,
                    "هشدار قفل موقت حساب مدیر مرکزی فرانو",
                    $"حساب کاربری شما به دلیل تلاش‌های ناموفق متوالی ({authMethod}) تا ساعت {endsAtUtc:O} (UTC) به صورت خودکار قفل شد. اگر این تلاش از سوی شما نبوده است، با مالک پنل تماس بگیرید.",
                    cancellationToken);
            }
            catch (Exception ex)
            {
                // Security notification failure must never abort lockout enforcement.
                logger.LogWarning("Lockout security alert delivery failed ({ExceptionType}).", ex.GetType().Name);
            }
        }

        return true;
    }

    public async Task UnlockAccountByAdminAsync(
        VendorAdminUser targetUser,
        Guid unlockingAdminId,
        string unlockReason,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        await users.SetLockoutEndDateAsync(targetUser, null);
        await users.ResetAccessFailedCountAsync(targetUser);

        var openEvents = await db.AccountLockoutEvents
            .Where(item => item.UserId == targetUser.Id && item.UnlockedAtUtc == null && item.EndsAtUtc > now)
            .ToListAsync(cancellationToken);

        var audit = await auditWriter.AppendAsync(new VendorAuditWriteRequest(
            unlockingAdminId,
            "vendor.auth.account.unlocked",
            nameof(VendorAdminUser),
            targetUser.Id.ToString("D"),
            correlationId), cancellationToken);

        if (openEvents.Count == 0)
        {
            // Even if Identity's LockoutEnd was set directly without a prior history row, record the unlock trail.
            db.AccountLockoutEvents.Add(new VendorAccountLockoutEvent
            {
                Id = Guid.NewGuid(),
                UserId = targetUser.Id,
                UserNameSnapshot = targetUser.UserName ?? targetUser.Email ?? targetUser.Id.ToString("D"),
                ReasonCode = "identity_lockout",
                AuthMethod = "password",
                FailedAttemptCount = 0,
                ProgressiveLevel = 1,
                StartedAtUtc = now,
                EndsAtUtc = now,
                DurationSeconds = 0,
                UnlockedAtUtc = now,
                UnlockedByUserId = unlockingAdminId,
                UnlockMethod = "admin_manual",
                UnlockReason = unlockReason,
                AuditEventId = audit.EventId
            });
        }
        else
        {
            foreach (var item in openEvents)
            {
                item.UnlockedAtUtc = now;
                item.UnlockedByUserId = unlockingAdminId;
                item.UnlockMethod = "admin_manual";
                item.UnlockReason = unlockReason;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task StampRecoveryUnlockAsync(
        Guid userId,
        string unlockMethod,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var openEvents = await db.AccountLockoutEvents
            .Where(item => item.UserId == userId && item.UnlockedAtUtc == null && item.EndsAtUtc > now)
            .ToListAsync(cancellationToken);

        foreach (var item in openEvents)
        {
            item.UnlockedAtUtc = now;
            item.UnlockMethod = unlockMethod;
        }

        if (openEvents.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}
