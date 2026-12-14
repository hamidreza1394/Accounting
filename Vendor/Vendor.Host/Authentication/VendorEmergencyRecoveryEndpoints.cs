using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Faranou.Vendor.Host.Authentication;

/// <summary>
/// Implements 10-minute salted-hash one-time Email OTP recovery and independent, one-time,
/// revocable, auditable Emergency Owner Recovery (with zero static/shared secret or backdoor).
/// </summary>
public static class VendorEmergencyRecoveryEndpoints
{
    public const string ChannelEmailOtp = "email_otp";
    public const string ChannelOwnerEmergencyKit = "owner_emergency_kit";
    public const string ChannelOwnerEmergencyCli = "owner_emergency_cli";

    private const string RecoveryLockPrefix = "FaranouVendorRecovery:";
    private const int LockTimeoutMilliseconds = 5_000;
    private const string SafeRecoveryAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static (string SaltHex, string HashSha256) HashRecoverySecret(string normalizedSecret)
    {
        var saltBytes = RandomNumberGenerator.GetBytes(32);
        var saltHex = Convert.ToHexStringLower(saltBytes);
        var hashHex = ComputeSaltedSha256(saltHex, normalizedSecret);
        return (saltHex, hashHex);
    }

    public static bool VerifyRecoverySecret(string saltHex, string expectedHashHex, string candidateSecret)
    {
        if (string.IsNullOrWhiteSpace(saltHex) ||
            string.IsNullOrWhiteSpace(expectedHashHex) ||
            string.IsNullOrWhiteSpace(candidateSecret))
        {
            return false;
        }

        var normalized = NormalizeRecoveryCode(candidateSecret);
        if (normalized.Length == 0)
        {
            return false;
        }

        var actualHashHex = ComputeSaltedSha256(saltHex, normalized);
        var expectedBytes = Encoding.ASCII.GetBytes(expectedHashHex.ToLowerInvariant());
        var actualBytes = Encoding.ASCII.GetBytes(actualHashHex);
        return expectedBytes.Length == actualBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }

    public static string NormalizeRecoveryCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (ch is ' ' or '-' or '\t' or '\r' or '\n')
            {
                continue;
            }

            if (ch is >= '\u06F0' and <= '\u06F9')
            {
                sb.Append((char)('0' + (ch - '\u06F0')));
            }
            else if (ch is >= '\u0660' and <= '\u0669')
            {
                sb.Append((char)('0' + (ch - '\u0660')));
            }
            else
            {
                sb.Append(char.ToUpperInvariant(ch));
            }
        }

        return sb.ToString();
    }

    public static string GenerateOwnerEmergencyKey()
    {
        Span<char> raw = stackalloc char[20];
        for (var i = 0; i < raw.Length; i++)
        {
            raw[i] = SafeRecoveryAlphabet[RandomNumberGenerator.GetInt32(SafeRecoveryAlphabet.Length)];
        }

        return $"OWNR-{new string(raw[..4])}-{new string(raw.Slice(4, 4))}-{new string(raw.Slice(8, 4))}-{new string(raw.Slice(12, 4))}-{new string(raw.Slice(16, 4))}";
    }

    private static string ComputeSaltedSha256(string saltHex, string normalizedSecret)
    {
        var payload = Encoding.UTF8.GetBytes($"{saltHex.ToLowerInvariant()}:{normalizedSecret}");
        return Convert.ToHexStringLower(SHA256.HashData(payload));
    }

    public static IEndpointRouteBuilder MapVendorEmergencyRecoveryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var recovery = endpoints.MapGroup("/api/auth/recovery");
        recovery.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            context.HttpContext.Response.Headers["Pragma"] = "no-cache";
            return await next(context);
        });

        recovery.MapPost("/email-otp/request", async (
            EmailOtpRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            IVendorEmailSender emailSender,
            UserManager<VendorAdminUser> users,
            VendorDbContext db,
            IVendorAuditWriter auditWriter,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            }

            if (!emailSender.IsConfigured)
            {
                return Results.Json(
                    new
                    {
                        error = "ارسال ایمیل در این محیط پیکربندی نشده است. از کد بازیابی یک‌بارمصرف، Passkey یا بازیابی اضطراری مالک استفاده کنید.",
                        errorCode = "email_not_configured"
                    },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var trimmedEmail = request.Email?.Trim() ?? string.Empty;
            if (trimmedEmail.Length is < 3 or > 256 || !MailAddress.TryCreate(trimmedEmail, out _))
            {
                return Results.BadRequest(new { error = "invalid_email" });
            }

            if (!db.Database.IsSqlServer())
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            var now = timeProvider.GetUtcNow().ToUniversalTime();
            var correlationId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
            var user = await users.FindByEmailAsync(trimmedEmail);

            if (user is { IsEnabled: true } && !string.IsNullOrWhiteSpace(user.Email))
            {
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
                await AcquireRecoveryLockAsync(db, transaction, user.Id, cancellationToken);

                var oneMinuteAgo = now.AddSeconds(-60);
                var oneHourAgo = now.AddHours(-1);

                var recentCooldown = await db.RecoveryChallenges
                    .AnyAsync(
                        item => item.UserId == user.Id &&
                                item.Channel == ChannelEmailOtp &&
                                item.IssuedAtUtc >= oneMinuteAgo,
                        cancellationToken);
                var issuedLastHour = await db.RecoveryChallenges
                    .CountAsync(
                        item => item.UserId == user.Id &&
                                item.Channel == ChannelEmailOtp &&
                                item.IssuedAtUtc >= oneHourAgo,
                        cancellationToken);

                if (recentCooldown || issuedLastHour >= 5)
                {
                    await auditWriter.AppendAsync(new VendorAuditWriteRequest(
                        user.Id,
                        "vendor.auth.recovery.email-otp.throttled",
                        nameof(VendorAdminUser),
                        user.Id.ToString("D"),
                        correlationId), cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return Results.Ok(new { accepted = true, expiresInMinutes = 10 });
                }

                // Revoke any previous unconsumed Email OTP challenges so only the latest code is valid.
                var activePrevious = await db.RecoveryChallenges
                    .Where(item =>
                        item.UserId == user.Id &&
                        item.Channel == ChannelEmailOtp &&
                        item.ConsumedAtUtc == null &&
                        item.RevokedAtUtc == null)
                    .ToListAsync(cancellationToken);
                foreach (var previous in activePrevious)
                {
                    previous.RevokedAtUtc = now;
                }

                var otpCode = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
                var (saltHex, hashSha256) = HashRecoverySecret(otpCode);
                var expiresAtUtc = now.AddMinutes(10);

                var audit = await auditWriter.AppendAsync(new VendorAuditWriteRequest(
                    user.Id,
                    "vendor.auth.recovery.email-otp.requested",
                    nameof(VendorAdminUser),
                    user.Id.ToString("D"),
                    correlationId), cancellationToken);

                db.RecoveryChallenges.Add(new VendorRecoveryChallenge
                {
                    Id = Guid.NewGuid(),
                    UserId = user.Id,
                    Channel = ChannelEmailOtp,
                    CodeHashSha256 = hashSha256,
                    CodeSaltHex = saltHex,
                    IssuedAtUtc = now,
                    ExpiresAtUtc = expiresAtUtc,
                    AttemptCount = 0,
                    MaxAttempts = 5,
                    ClientIpMasked = VendorClientTelemetryMasking.MaskIpAddress(context.Connection.RemoteIpAddress),
                    AuditEventId = audit.EventId
                });

                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                await emailSender.SendEmailOtpAsync(user.Email, otpCode, expiresAtUtc, cancellationToken);
            }
            else
            {
                await auditWriter.AppendAsync(new VendorAuditWriteRequest(
                    null,
                    "vendor.auth.recovery.email-otp.requested",
                    null,
                    null,
                    correlationId), cancellationToken);
            }

            return Results.Ok(new { accepted = true, expiresInMinutes = 10 });
        })
        .AllowAnonymous()
        .RequireRateLimiting("vendor-recovery-attempt");

        recovery.MapPost("/email-otp/complete", async (
            EmailOtpCompletionRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            IVendorEmailSender emailSender,
            UserManager<VendorAdminUser> users,
            VendorDbContext db,
            VendorAdminSessionService sessionService,
            VendorAccountLockoutService lockoutService,
            IVendorAuditWriter auditWriter,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            }

            var trimmedEmail = request.Email?.Trim() ?? string.Empty;
            var normalizedOtp = NormalizeRecoveryCode(request.OtpCode);
            if (trimmedEmail.Length is < 3 or > 256 ||
                normalizedOtp.Length != 6 ||
                !string.Equals(request.NewPassword, request.ConfirmPassword, StringComparison.Ordinal))
            {
                return Results.BadRequest(new { error = "اطلاعات بازیابی نامعتبر است.", errorCode = "invalid_recovery_request" });
            }

            if (!db.Database.IsSqlServer())
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            var now = timeProvider.GetUtcNow().ToUniversalTime();
            var correlationId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
            var user = await users.FindByEmailAsync(trimmedEmail);
            if (user is null || !user.IsEnabled)
            {
                await auditWriter.AppendAsync(new VendorAuditWriteRequest(
                    null,
                    "vendor.auth.recovery.email-otp.rejected",
                    null,
                    null,
                    correlationId), cancellationToken);
                return Results.BadRequest(new { error = "کد یک‌بارمصرف نامعتبر یا منقضی شده است.", errorCode = "invalid_or_expired_otp" });
            }

            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            await AcquireRecoveryLockAsync(db, transaction, user.Id, cancellationToken);

            // Re-read the clock after the lock wait: a challenge that expired while this request
            // queued behind another recovery attempt must not still be accepted.
            now = timeProvider.GetUtcNow().ToUniversalTime();

            var challenge = await db.RecoveryChallenges
                .Where(item =>
                    item.UserId == user.Id &&
                    item.Channel == ChannelEmailOtp &&
                    item.ConsumedAtUtc == null &&
                    item.RevokedAtUtc == null &&
                    item.ExpiresAtUtc > now)
                .OrderByDescending(item => item.IssuedAtUtc)
                .FirstOrDefaultAsync(cancellationToken);

            if (challenge is null || challenge.AttemptCount >= challenge.MaxAttempts)
            {
                await auditWriter.AppendAsync(new VendorAuditWriteRequest(
                    user.Id,
                    "vendor.auth.recovery.email-otp.rejected",
                    nameof(VendorAdminUser),
                    user.Id.ToString("D"),
                    correlationId), cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return Results.BadRequest(new { error = "کد یک‌بارمصرف نامعتبر یا منقضی شده است.", errorCode = "invalid_or_expired_otp" });
            }

            if (!VerifyRecoverySecret(challenge.CodeSaltHex, challenge.CodeHashSha256, normalizedOtp))
            {
                challenge.AttemptCount += 1;
                if (challenge.AttemptCount >= challenge.MaxAttempts)
                {
                    challenge.RevokedAtUtc = now;
                }

                await auditWriter.AppendAsync(new VendorAuditWriteRequest(
                    user.Id,
                    "vendor.auth.recovery.email-otp.rejected",
                    nameof(VendorAdminUser),
                    user.Id.ToString("D"),
                    correlationId), cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return Results.BadRequest(new { error = "کد یک‌بارمصرف نامعتبر یا منقضی شده است.", errorCode = "invalid_or_expired_otp" });
            }

            var policyCheck = VendorSecurityCredentialsPolicy.EvaluatePassword(request.NewPassword, user.UserName, user.Email);
            if (!policyCheck.IsValid)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Results.BadRequest(new { error = "گذرواژه جدید با سیاست امنیتی سازگار نیست.", errorCode = "password_policy_violation" });
            }

            foreach (var validator in users.PasswordValidators)
            {
                var validation = await validator.ValidateAsync(users, user, request.NewPassword);
                if (!validation.Succeeded)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return Results.BadRequest(new { error = "گذرواژه جدید با سیاست امنیتی سازگار نیست.", errorCode = "password_policy_violation" });
                }
            }

            challenge.AttemptCount += 1;
            challenge.ConsumedAtUtc = now;

            if (await users.HasPasswordAsync(user))
            {
                var removed = await users.RemovePasswordAsync(user);
                if (!removed.Succeeded)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return Results.BadRequest(new { error = "بازنشانی گذرواژه انجام نشد.", errorCode = "password_update_failed" });
                }
            }

            var added = await users.AddPasswordAsync(user, request.NewPassword);
            if (!added.Succeeded)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Results.BadRequest(new { error = "بازنشانی گذرواژه انجام نشد.", errorCode = "password_update_failed" });
            }

            user.MustChangePassword = false;
            user.AccessFailedCount = 0;
            user.LockoutEnd = null;
            _ = await users.UpdateAsync(user);
            _ = await users.UpdateSecurityStampAsync(user);

            await sessionService.RevokeOtherSessionsAsync(user.Id, keepSessionId: null, "email_otp_recovery", correlationId, cancellationToken, writeAudit: false);
            await lockoutService.StampRecoveryUnlockAsync(user.Id, "password_recovery", cancellationToken);

            await auditWriter.AppendAsync(new VendorAuditWriteRequest(
                user.Id,
                "vendor.auth.recovery.email-otp.completed",
                nameof(VendorAdminUser),
                user.Id.ToString("D"),
                correlationId), cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            if (!string.IsNullOrWhiteSpace(user.Email) && emailSender.IsConfigured)
            {
                try
                {
                    await emailSender.SendSecurityAlertAsync(
                        user.Email,
                        "اطلاعیه بازنشانی گذرواژه با کد یک‌بارمصرف — پنل مرکزی فرانو",
                        $"گذرواژه حساب مدیر مرکزی شما در تاریخ {now:O} (UTC) از طریق کد یک‌بارمصرف ایمیل بازنشانی شد و تمامی نشست‌های قبلی باطل گردید. احراز هویت دومرحله‌ای (MFA) همچنان فعال است.",
                        cancellationToken);
                }
                catch (Exception ex)
                {
                    // Alert failure does not roll back a committed recovery transaction.
                    var logger = context.RequestServices
                        .GetRequiredService<ILoggerFactory>()
                        .CreateLogger("VendorEmergencyRecoveryEndpoints");
                    logger.LogWarning("Email OTP post-recovery security alert failed ({ExceptionType}).", ex.GetType().Name);
                }
            }

            return Results.Ok(new
            {
                reset = true,
                mfaStillRequired = user.TwoFactorEnabled
            });
        })
        .AllowAnonymous()
        .RequireRateLimiting("vendor-recovery-attempt");

        recovery.MapPost("/owner-emergency/complete", async (
            OwnerEmergencyCompletionRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            IVendorEmailSender emailSender,
            UserManager<VendorAdminUser> users,
            RoleManager<IdentityRole<Guid>> roles,
            VendorDbContext db,
            VendorAdminSessionService sessionService,
            VendorAccountLockoutService lockoutService,
            IVendorAuditWriter auditWriter,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            }

            var identityInput = request.UserNameOrEmail?.Trim() ?? string.Empty;
            var normalizedKey = NormalizeRecoveryCode(request.EmergencyRecoveryKey);
            if (identityInput.Length is < 2 or > 256 ||
                normalizedKey.Length is < 16 or > 64 ||
                !string.Equals(request.NewPassword, request.ConfirmPassword, StringComparison.Ordinal))
            {
                return Results.BadRequest(new { error = "اطلاعات بازیابی اضطراری مالک نامعتبر است.", errorCode = "invalid_emergency_request" });
            }

            if (!db.Database.IsSqlServer())
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            var now = timeProvider.GetUtcNow().ToUniversalTime();
            var correlationId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;

            var user = await users.FindByNameAsync(identityInput);
            if (user is null && identityInput.Contains('@'))
            {
                user = await users.FindByEmailAsync(identityInput);
            }

            if (user is null || !user.IsEnabled || !await HasOwnerAdministratorPermissionAsync(users, roles, user))
            {
                await auditWriter.AppendAsync(new VendorAuditWriteRequest(
                    null,
                    "vendor.auth.recovery.owner-emergency.rejected",
                    null,
                    null,
                    correlationId), cancellationToken);
                return Results.BadRequest(new { error = "کلید بازیابی اضطراری مالک نامعتبر، منقضی یا ابطال شده است.", errorCode = "invalid_emergency_key" });
            }

            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            await AcquireRecoveryLockAsync(db, transaction, user.Id, cancellationToken);

            var candidates = await db.RecoveryChallenges
                .Where(item =>
                    item.UserId == user.Id &&
                    (item.Channel == ChannelOwnerEmergencyKit || item.Channel == ChannelOwnerEmergencyCli) &&
                    item.ConsumedAtUtc == null &&
                    item.RevokedAtUtc == null &&
                    item.ExpiresAtUtc > now)
                .OrderByDescending(item => item.IssuedAtUtc)
                .ToListAsync(cancellationToken);

            VendorRecoveryChallenge? matched = null;
            foreach (var candidate in candidates)
            {
                if (VerifyRecoverySecret(candidate.CodeSaltHex, candidate.CodeHashSha256, normalizedKey))
                {
                    matched = candidate;
                    break;
                }
            }

            if (matched is null)
            {
                // Owner emergency keys carry 100 bits of entropy (20 Base32 symbols) and are rate-limited
                // per source IP and target account; never revoke active keys on unauthenticated wrong guesses
                // so an external caller cannot destroy the owner's emergency recovery kit.
                await auditWriter.AppendAsync(new VendorAuditWriteRequest(
                    user.Id,
                    "vendor.auth.recovery.owner-emergency.rejected",
                    nameof(VendorAdminUser),
                    user.Id.ToString("D"),
                    correlationId), cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return Results.BadRequest(new { error = "کلید بازیابی اضطراری مالک نامعتبر، منقضی یا ابطال شده است.", errorCode = "invalid_emergency_key" });
            }

            var policyCheck = VendorSecurityCredentialsPolicy.EvaluatePassword(request.NewPassword, user.UserName, user.Email);
            if (!policyCheck.IsValid)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Results.BadRequest(new { error = "گذرواژه جدید با سیاست امنیتی سازگار نیست.", errorCode = "password_policy_violation" });
            }

            foreach (var validator in users.PasswordValidators)
            {
                var validation = await validator.ValidateAsync(users, user, request.NewPassword);
                if (!validation.Succeeded)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return Results.BadRequest(new { error = "گذرواژه جدید با سیاست امنیتی سازگار نیست.", errorCode = "password_policy_violation" });
                }
            }

            matched.AttemptCount += 1;
            matched.ConsumedAtUtc = now;

            if (await users.HasPasswordAsync(user))
            {
                var removed = await users.RemovePasswordAsync(user);
                if (!removed.Succeeded)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return Results.BadRequest(new { error = "بازنشانی اضطراری انجام نشد.", errorCode = "password_update_failed" });
                }
            }

            var added = await users.AddPasswordAsync(user, request.NewPassword);
            if (!added.Succeeded)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return Results.BadRequest(new { error = "بازنشانی اضطراری انجام نشد.", errorCode = "password_update_failed" });
            }

            user.MustChangePassword = false;
            user.AccessFailedCount = 0;
            user.LockoutEnd = null;
            _ = await users.UpdateAsync(user);
            _ = await users.UpdateSecurityStampAsync(user);

            string[]? freshMfaRecoveryCodes = null;
            if (request.RotateMfaRecoveryCodes && user.TwoFactorEnabled)
            {
                var (plaintextCodes, hashesJson) = VendorSecurityCredentialsPolicy.GenerateRecoveryCodes();
                var savedTokens = await users.SetAuthenticationTokenAsync(
                    user,
                    VendorSecurityCredentialsPolicy.RecoveryCodeLoginProvider,
                    VendorSecurityCredentialsPolicy.ActiveRecoveryCodesTokenName,
                    hashesJson);
                if (!savedTokens.Succeeded)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return Results.BadRequest(new { error = "صدور کدهای بازیابی MFA انجام نشد.", errorCode = "recovery_code_rotation_failed" });
                }

                freshMfaRecoveryCodes = plaintextCodes;
            }

            await sessionService.RevokeOtherSessionsAsync(user.Id, keepSessionId: null, "owner_emergency_recovery", correlationId, cancellationToken, writeAudit: false);
            await lockoutService.StampRecoveryUnlockAsync(user.Id, "owner_emergency", cancellationToken);

            await auditWriter.AppendAsync(new VendorAuditWriteRequest(
                user.Id,
                "vendor.auth.recovery.owner-emergency.completed",
                nameof(VendorAdminUser),
                user.Id.ToString("D"),
                correlationId), cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            if (!string.IsNullOrWhiteSpace(user.Email) && emailSender.IsConfigured)
            {
                try
                {
                    await emailSender.SendSecurityAlertAsync(
                        user.Email,
                        "هشدار امنیتی سطح بالا: استفاده از بازیابی اضطراری مالک — پنل مرکزی فرانو",
                        $"بازیابی اضطراری یک‌بارمصرف مالک در تاریخ {now:O} (UTC) برای حساب شما اجرا شد، قفل حساب باز گردید و تمامی نشست‌های قبلی باطل شدند.",
                        cancellationToken);
                }
                catch (Exception ex)
                {
                    // Best-effort prior-channel alert.
                    var logger = context.RequestServices
                        .GetRequiredService<ILoggerFactory>()
                        .CreateLogger("VendorEmergencyRecoveryEndpoints");
                    logger.LogWarning("Owner emergency recovery security alert failed ({ExceptionType}).", ex.GetType().Name);
                }
            }

            return Results.Ok(new
            {
                recovered = true,
                mfaStillRequired = user.TwoFactorEnabled,
                recoveryCodes = freshMfaRecoveryCodes
            });
        })
        .AllowAnonymous()
        .RequireRateLimiting("vendor-recovery-attempt");

        var ownerKitGroup = endpoints
            .MapGroup("/api/admin/security/owner-recovery")
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.AdministratorsManage));

        ownerKitGroup.MapGet("/status", async (
            HttpContext context,
            VendorDbContext db,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            {
                return Results.Unauthorized();
            }

            var now = timeProvider.GetUtcNow().ToUniversalTime();
            var activeKit = await db.RecoveryChallenges
                .AsNoTracking()
                .Where(item =>
                    item.UserId == userId &&
                    (item.Channel == ChannelOwnerEmergencyKit || item.Channel == ChannelOwnerEmergencyCli) &&
                    item.ConsumedAtUtc == null &&
                    item.RevokedAtUtc == null &&
                    item.ExpiresAtUtc > now)
                .OrderByDescending(item => item.IssuedAtUtc)
                .Select(item => new
                {
                    id = item.Id,
                    channel = item.Channel,
                    issuedAtUtc = item.IssuedAtUtc,
                    expiresAtUtc = item.ExpiresAtUtc,
                    remainingAttempts = Math.Max(0, item.MaxAttempts - item.AttemptCount)
                })
                .FirstOrDefaultAsync(cancellationToken);

            var recentHistory = await db.RecoveryChallenges
                .AsNoTracking()
                .Where(item =>
                    item.UserId == userId &&
                    (item.Channel == ChannelOwnerEmergencyKit || item.Channel == ChannelOwnerEmergencyCli))
                .OrderByDescending(item => item.IssuedAtUtc)
                .Take(10)
                .Select(item => new
                {
                    id = item.Id,
                    channel = item.Channel,
                    issuedAtUtc = item.IssuedAtUtc,
                    expiresAtUtc = item.ExpiresAtUtc,
                    consumedAtUtc = item.ConsumedAtUtc,
                    revokedAtUtc = item.RevokedAtUtc
                })
                .ToListAsync(cancellationToken);

            return Results.Ok(new
            {
                hasActiveEmergencyKey = activeKit is not null,
                activeKit,
                recentHistory
            });
        });

        ownerKitGroup.MapPost("/issue", async (
            HttpContext context,
            IAntiforgery antiforgery,
            VendorDbContext db,
            IVendorAuditWriter auditWriter,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            }

            if (!Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            {
                return Results.Unauthorized();
            }

            if (!db.Database.IsSqlServer())
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            var now = timeProvider.GetUtcNow().ToUniversalTime();
            var correlationId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;

            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            await AcquireRecoveryLockAsync(db, transaction, userId, cancellationToken);

            var existingActive = await db.RecoveryChallenges
                .Where(item =>
                    item.UserId == userId &&
                    item.Channel == ChannelOwnerEmergencyKit &&
                    item.ConsumedAtUtc == null &&
                    item.RevokedAtUtc == null)
                .ToListAsync(cancellationToken);
            foreach (var previous in existingActive)
            {
                previous.RevokedAtUtc = now;
            }

            var formattedKey = GenerateOwnerEmergencyKey();
            var normalizedKey = NormalizeRecoveryCode(formattedKey);
            var (saltHex, hashSha256) = HashRecoverySecret(normalizedKey);
            var expiresAtUtc = now.AddDays(90);

            var audit = await auditWriter.AppendAsync(new VendorAuditWriteRequest(
                userId,
                "vendor.auth.recovery.owner-kit.issued",
                nameof(VendorAdminUser),
                userId.ToString("D"),
                correlationId), cancellationToken);

            var entity = new VendorRecoveryChallenge
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Channel = ChannelOwnerEmergencyKit,
                CodeHashSha256 = hashSha256,
                CodeSaltHex = saltHex,
                IssuedAtUtc = now,
                ExpiresAtUtc = expiresAtUtc,
                AttemptCount = 0,
                MaxAttempts = 3,
                ClientIpMasked = VendorClientTelemetryMasking.MaskIpAddress(context.Connection.RemoteIpAddress),
                AuditEventId = audit.EventId
            };
            db.RecoveryChallenges.Add(entity);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return Results.Ok(new
            {
                id = entity.Id,
                emergencyRecoveryKey = formattedKey,
                issuedAtUtc = now,
                expiresAtUtc
            });
        }).RequireRateLimiting("vendor-password-change");

        ownerKitGroup.MapPost("/revoke", async (
            HttpContext context,
            IAntiforgery antiforgery,
            VendorDbContext db,
            IVendorAuditWriter auditWriter,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            }

            if (!Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            {
                return Results.Unauthorized();
            }

            var now = timeProvider.GetUtcNow().ToUniversalTime();
            var correlationId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var activeKits = await db.RecoveryChallenges
                .Where(item =>
                    item.UserId == userId &&
                    (item.Channel == ChannelOwnerEmergencyKit || item.Channel == ChannelOwnerEmergencyCli) &&
                    item.ConsumedAtUtc == null &&
                    item.RevokedAtUtc == null)
                .ToListAsync(cancellationToken);

            foreach (var kit in activeKits)
            {
                kit.RevokedAtUtc = now;
            }

            await auditWriter.AppendAsync(new VendorAuditWriteRequest(
                userId,
                "vendor.auth.recovery.owner-kit.revoked",
                nameof(VendorAdminUser),
                userId.ToString("D"),
                correlationId), cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return Results.Ok(new { revokedCount = activeKits.Count });
        }).RequireRateLimiting("vendor-auth");

        return endpoints;
    }

    public static async Task<bool> HasOwnerAdministratorPermissionAsync(
        UserManager<VendorAdminUser> users,
        RoleManager<IdentityRole<Guid>> roles,
        VendorAdminUser user)
    {
        var directClaims = await users.GetClaimsAsync(user);
        if (directClaims.Any(c =>
                string.Equals(c.Type, VendorPermissionCatalog.ClaimType, StringComparison.Ordinal) &&
                string.Equals(c.Value, VendorPermissionCatalog.AdministratorsManage, StringComparison.Ordinal)))
        {
            return true;
        }

        var roleNames = await users.GetRolesAsync(user);
        foreach (var roleName in roleNames)
        {
            var role = await roles.FindByNameAsync(roleName);
            if (role is null)
            {
                continue;
            }

            var roleClaims = await roles.GetClaimsAsync(role);
            if (roleClaims.Any(c =>
                    string.Equals(c.Type, VendorPermissionCatalog.ClaimType, StringComparison.Ordinal) &&
                    string.Equals(c.Value, VendorPermissionCatalog.AdministratorsManage, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task AcquireRecoveryLockAsync(
        VendorDbContext db,
        IDbContextTransaction transaction,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock
                @Resource = @resource,
                @LockMode = 'Exclusive',
                @LockOwner = 'Transaction',
                @LockTimeout = @timeout;
            SELECT @result;
            """;

        var resourceParameter = command.CreateParameter();
        resourceParameter.ParameterName = "@resource";
        resourceParameter.Value = $"{RecoveryLockPrefix}{userId:N}";
        command.Parameters.Add(resourceParameter);

        var timeoutParameter = command.CreateParameter();
        timeoutParameter.ParameterName = "@timeout";
        timeoutParameter.Value = LockTimeoutMilliseconds;
        command.Parameters.Add(timeoutParameter);

        var result = Convert.ToInt32(
            await command.ExecuteScalarAsync(cancellationToken),
            CultureInfo.InvariantCulture);
        if (result < 0)
        {
            throw new TimeoutException("Could not acquire Vendor emergency recovery lock.");
        }
    }

    public sealed record EmailOtpRequest(string Email);

    public sealed record EmailOtpCompletionRequest(
        string Email,
        string OtpCode,
        string NewPassword,
        string ConfirmPassword);

    public sealed record OwnerEmergencyCompletionRequest(
        string UserNameOrEmail,
        string EmergencyRecoveryKey,
        string NewPassword,
        string ConfirmPassword,
        bool RotateMfaRecoveryCodes);
}
