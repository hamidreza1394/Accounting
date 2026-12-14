using System.Buffers.Binary;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace Faranou.Vendor.Host.Authentication;

/// <summary>
/// Ensures ASP.NET Core Identity discovers active <see cref="VendorTotpAuthenticator"/> devices
/// as valid two-factor providers even after legacy <c>AuthenticatorKey</c> tokens are migrated and
/// removed on accounts without confirmed email/phone (such as CLI-bootstrapped owners).
/// </summary>
public sealed class VendorMultiTotpTokenProvider(
    VendorDbContext db) : AuthenticatorTokenProvider<VendorAdminUser>
{
    public override async Task<bool> CanGenerateTwoFactorTokenAsync(
        UserManager<VendorAdminUser> manager,
        VendorAdminUser user)
    {
        if (await base.CanGenerateTwoFactorTokenAsync(manager, user))
        {
            return true;
        }

        if (!manager.SupportsUserTwoFactor || !await manager.GetTwoFactorEnabledAsync(user))
        {
            return false;
        }

        return await db.TotpAuthenticators
            .AsNoTracking()
            .AnyAsync(item => item.UserId == user.Id && item.IsEnabled);
    }
}

/// <summary>
/// Manages per-device TOTP authenticators encrypted at rest via ASP.NET Core Data Protection
/// (<c>Faranou.Vendor.TotpSecret.v1</c>), idempotent migration of legacy ASP.NET Identity
/// <c>AuthenticatorKey</c> tokens, anti-replay RFC 6238 verification, and concurrency-safe
/// last-factor protection across TOTP devices and WebAuthn passkeys.
/// </summary>
public sealed class VendorTotpAuthenticatorService(
    VendorDbContext db,
    UserManager<VendorAdminUser> users,
    IDataProtectionProvider dataProtectionProvider,
    IVendorAuditWriter auditWriter,
    TimeProvider timeProvider,
    ILogger<VendorTotpAuthenticatorService> logger)
{
    public const string DataProtectionPurpose = "Faranou.Vendor.TotpSecret.v1";
    public const string DefaultLegacyDeviceName = "Authenticator اصلی";
    public const int MaxDevicesPerUser = 8;
    public const int SecretLengthBytes = 20;
    public static readonly TimeSpan PendingEnrollmentLifetime = TimeSpan.FromMinutes(10);

    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private const string IdentityInternalLoginProvider = "[AspNetUserStore]";
    private const string IdentityAuthenticatorKeyTokenName = "AuthenticatorKey";
    private const string MfaLockPrefix = "FaranouVendorMfa:";
    private const int LockTimeoutMilliseconds = 10_000;
    private const string TotpIssuer = "Faranou Vendor";

    private readonly IDataProtector _protector = dataProtectionProvider.CreateProtector(DataProtectionPurpose);

    public sealed record TotpDeviceSummary(
        Guid Id,
        string DeviceName,
        bool IsEnabled,
        DateTimeOffset CreatedAtUtc,
        DateTimeOffset? LastUsedAtUtc,
        string RowVersion);

    public sealed record PendingTotpSetupSession(
        Guid PendingId,
        string DeviceName,
        string SharedKey,
        string AuthenticatorUri,
        int ExpiresInSeconds);

    public sealed record ConfirmTotpOutcome(
        bool Succeeded,
        string? ErrorCode,
        TotpDeviceSummary? Device,
        IReadOnlyList<string>? InitialRecoveryCodes);

    /// <param name="ReplayedCode">
    /// True when the submitted code is a code that was already accepted for this account and is
    /// rejected only by the anti-replay step guard. Such a submission proves the caller once held a
    /// valid code, so it must not advance the failed-attempt counter (it would otherwise let a stale
    /// form or a network retry lock the administrator out).
    /// </param>
    public sealed record VerifyTotpSignInOutcome(
        bool Succeeded,
        Guid? DeviceId,
        string? DeviceName,
        bool ReplayedCode = false);

    public async Task EnsureLegacyMigratedAsync(
        VendorAdminUser user,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);

        var legacyToken = await db.UserTokens
            .FirstOrDefaultAsync(
                token => token.UserId == user.Id &&
                         token.LoginProvider == IdentityInternalLoginProvider &&
                         token.Name == IdentityAuthenticatorKeyTokenName,
                cancellationToken);

        if (legacyToken is null || string.IsNullOrWhiteSpace(legacyToken.Value) || !user.TwoFactorEnabled)
        {
            return;
        }

        IDbContextTransaction? ownedTransaction = null;
        if (db.Database.IsSqlServer() && db.Database.CurrentTransaction is null)
        {
            ownedTransaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            await AcquireMfaLockAsync(db, ownedTransaction, user.Id, cancellationToken);
        }

        try
        {
            var refreshedLegacyToken = await db.UserTokens
                .FirstOrDefaultAsync(
                    token => token.UserId == user.Id &&
                             token.LoginProvider == IdentityInternalLoginProvider &&
                             token.Name == IdentityAuthenticatorKeyTokenName,
                    cancellationToken);

            if (refreshedLegacyToken is null || string.IsNullOrWhiteSpace(refreshedLegacyToken.Value))
            {
                if (ownedTransaction is not null)
                {
                    await ownedTransaction.CommitAsync(cancellationToken);
                }

                return;
            }

            var normalizedLegacyKey = NormalizeBase32(refreshedLegacyToken.Value);
            var existingDevices = await db.TotpAuthenticators
                .Where(item => item.UserId == user.Id && item.IsEnabled)
                .ToListAsync(cancellationToken);

            var alreadyMigrated = existingDevices.Any(item =>
            {
                var plain = TryUnprotectSecret(item.ProtectedSecret);
                return plain is not null && FixedTimeEqualsAscii(NormalizeBase32(plain), normalizedLegacyKey);
            });

            if (!alreadyMigrated)
            {
                var label = DefaultLegacyDeviceName;
                var suffix = 2;
                while (existingDevices.Any(item =>
                           string.Equals(item.DeviceName, label, StringComparison.OrdinalIgnoreCase)))
                {
                    label = $"{DefaultLegacyDeviceName} ({suffix.ToString(CultureInfo.InvariantCulture)})";
                    suffix++;
                }

                var createdAt = user.CreatedAtUtc == default
                    ? timeProvider.GetUtcNow().ToUniversalTime()
                    : user.CreatedAtUtc;

                db.TotpAuthenticators.Add(new VendorTotpAuthenticator
                {
                    Id = Guid.NewGuid(),
                    UserId = user.Id,
                    DeviceName = label,
                    ProtectedSecret = _protector.Protect(normalizedLegacyKey),
                    IsEnabled = true,
                    CreatedAtUtc = createdAt
                });
            }

            // Remove the plaintext Identity AuthenticatorKey row directly from VendorAdminUserTokens
            // without touching VendorAdminUsers.SecurityStamp or ConcurrencyStamp so active sessions remain valid.
            db.UserTokens.Remove(refreshedLegacyToken);
            await db.SaveChangesAsync(cancellationToken);

            if (ownedTransaction is not null)
            {
                await ownedTransaction.CommitAsync(cancellationToken);
            }
        }
        finally
        {
            if (ownedTransaction is not null)
            {
                await ownedTransaction.DisposeAsync();
            }
        }
    }

    public async Task<IReadOnlyList<TotpDeviceSummary>> ListAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var cutoff = timeProvider.GetUtcNow().ToUniversalTime() - PendingEnrollmentLifetime;
        var stalePending = await db.TotpAuthenticators
            .Where(item => item.UserId == userId && !item.IsEnabled && item.CreatedAtUtc < cutoff)
            .ToListAsync(cancellationToken);
        if (stalePending.Count > 0)
        {
            db.TotpAuthenticators.RemoveRange(stalePending);
            await db.SaveChangesAsync(cancellationToken);
        }

        var devices = await db.TotpAuthenticators
            .AsNoTracking()
            .Where(item => item.UserId == userId && item.IsEnabled)
            .OrderBy(item => item.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        return devices.Select(MapSummary).ToArray();
    }

    public async Task<(PendingTotpSetupSession? Session, string? ErrorCode)> BeginSetupAsync(
        VendorAdminUser user,
        string rawDeviceName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);

        if (!TryNormalizeDeviceName(rawDeviceName, out var deviceName))
        {
            return (null, "invalid_device_name");
        }

        await EnsureLegacyMigratedAsync(user, cancellationToken);

        var now = timeProvider.GetUtcNow().ToUniversalTime();
        var staleCutoff = now - PendingEnrollmentLifetime;
        var stalePending = await db.TotpAuthenticators
            .Where(item => item.UserId == user.Id && !item.IsEnabled)
            .ToListAsync(cancellationToken);
        if (stalePending.Count > 0)
        {
            // Keep at most the current enrollment attempt per user to avoid accumulation.
            var expiredOrSuperseded = stalePending
                .Where(item => item.CreatedAtUtc < staleCutoff || stalePending.Count >= 3)
                .ToArray();
            if (expiredOrSuperseded.Length > 0)
            {
                db.TotpAuthenticators.RemoveRange(expiredOrSuperseded);
                await db.SaveChangesAsync(cancellationToken);
            }
        }

        var activeDevices = await db.TotpAuthenticators
            .AsNoTracking()
            .Where(item => item.UserId == user.Id && item.IsEnabled)
            .ToListAsync(cancellationToken);

        if (activeDevices.Count >= MaxDevicesPerUser)
        {
            return (null, "max_devices_reached");
        }

        if (activeDevices.Any(item => string.Equals(item.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase)))
        {
            return (null, "duplicate_device_name");
        }

        var secretBytes = RandomNumberGenerator.GetBytes(SecretLengthBytes);
        var sharedKey = EncodeBase32(secretBytes);
        CryptographicOperations.ZeroMemory(secretBytes);

        var pending = new VendorTotpAuthenticator
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            DeviceName = deviceName,
            ProtectedSecret = _protector.Protect(sharedKey),
            IsEnabled = false,
            CreatedAtUtc = now
        };

        db.TotpAuthenticators.Add(pending);
        await db.SaveChangesAsync(cancellationToken);

        var accountPart = user.Email ?? user.UserName ?? user.Id.ToString("D");
        var escapedIssuer = Uri.EscapeDataString(TotpIssuer);
        var escapedAccount = Uri.EscapeDataString($"{accountPart} ({deviceName})");
        var uri =
            $"otpauth://totp/{escapedIssuer}:{escapedAccount}?secret={UrlEncoder.Default.Encode(sharedKey)}&issuer={escapedIssuer}&algorithm=SHA1&digits=6&period=30";

        return (new PendingTotpSetupSession(
            pending.Id,
            deviceName,
            sharedKey,
            uri,
            (int)PendingEnrollmentLifetime.TotalSeconds), null);
    }

    public async Task<ConfirmTotpOutcome> ConfirmSetupAsync(
        VendorAdminUser user,
        Guid pendingId,
        string rawCode,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);

        var normalizedCode = NormalizeOtpCode(rawCode);
        if (normalizedCode is null)
        {
            return new ConfirmTotpOutcome(false, "invalid_code", null, null);
        }

        var now = timeProvider.GetUtcNow().ToUniversalTime();
        IDbContextTransaction? ownedTransaction = null;
        if (db.Database.IsSqlServer())
        {
            ownedTransaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            await AcquireMfaLockAsync(db, ownedTransaction, user.Id, cancellationToken);
        }

        try
        {
            var pending = await db.TotpAuthenticators
                .FirstOrDefaultAsync(
                    item => item.Id == pendingId && item.UserId == user.Id && !item.IsEnabled,
                    cancellationToken);

            if (pending is null)
            {
                if (ownedTransaction is not null)
                {
                    await ownedTransaction.RollbackAsync(CancellationToken.None);
                }

                return new ConfirmTotpOutcome(false, "pending_not_found", null, null);
            }

            if (now - pending.CreatedAtUtc > PendingEnrollmentLifetime)
            {
                db.TotpAuthenticators.Remove(pending);
                await db.SaveChangesAsync(cancellationToken);
                if (ownedTransaction is not null)
                {
                    await ownedTransaction.CommitAsync(cancellationToken);
                }

                return new ConfirmTotpOutcome(false, "setup_expired", null, null);
            }

            var activeCount = await db.TotpAuthenticators
                .CountAsync(item => item.UserId == user.Id && item.IsEnabled, cancellationToken);
            if (activeCount >= MaxDevicesPerUser)
            {
                if (ownedTransaction is not null)
                {
                    await ownedTransaction.RollbackAsync(CancellationToken.None);
                }

                return new ConfirmTotpOutcome(false, "max_devices_reached", null, null);
            }

            var nameTaken = await db.TotpAuthenticators
                .AnyAsync(
                    item => item.UserId == user.Id &&
                            item.IsEnabled &&
                            item.DeviceName == pending.DeviceName,
                    cancellationToken);
            if (nameTaken)
            {
                if (ownedTransaction is not null)
                {
                    await ownedTransaction.RollbackAsync(CancellationToken.None);
                }

                return new ConfirmTotpOutcome(false, "duplicate_device_name", null, null);
            }

            var plainSecret = TryUnprotectSecret(pending.ProtectedSecret);
            if (plainSecret is null || !TryVerifyTotpCode(plainSecret, normalizedCode, now, pending.LastVerifiedTimeStep, out var matchedStep))
            {
                if (ownedTransaction is not null)
                {
                    await ownedTransaction.RollbackAsync(CancellationToken.None);
                }

                return new ConfirmTotpOutcome(false, "invalid_code", null, null);
            }

            pending.IsEnabled = true;
            pending.LastUsedAtUtc = now;
            pending.LastVerifiedTimeStep = matchedStep;

            IReadOnlyList<string>? initialRecoveryCodes = null;

            // Read the flag from the database while holding the MFA lock. A concurrent removal may
            // have deleted the last active device, cleared the flag and rotated ConcurrencyStamp
            // after this user instance was loaded. Reloading the tracked instance refreshes both, so
            // enabling 2FA cannot fail with a concurrency error after the new device was accepted.
            bool twoFactorEnabledNow;
            var userEntry = db.Entry(user);
            if (userEntry.State == EntityState.Detached)
            {
                twoFactorEnabledNow = await db.Users
                    .AsNoTracking()
                    .Where(item => item.Id == user.Id)
                    .Select(item => item.TwoFactorEnabled)
                    .SingleAsync(cancellationToken);
            }
            else
            {
                await userEntry.ReloadAsync(cancellationToken);
                twoFactorEnabledNow = user.TwoFactorEnabled;
            }
            if (!twoFactorEnabledNow)
            {
                var setTwoFactor = await users.SetTwoFactorEnabledAsync(user, true);
                if (!setTwoFactor.Succeeded)
                {
                    if (ownedTransaction is not null)
                    {
                        await ownedTransaction.RollbackAsync(CancellationToken.None);
                    }

                    return new ConfirmTotpOutcome(false, "enable_2fa_failed", null, null);
                }
            }

            var existingRecoveryJson = await users.GetAuthenticationTokenAsync(
                user,
                VendorSecurityCredentialsPolicy.RecoveryCodeLoginProvider,
                VendorSecurityCredentialsPolicy.ActiveRecoveryCodesTokenName);
            var existingHashes = VendorSecurityCredentialsPolicy.ParseRecoveryCodeHashes(existingRecoveryJson);
            if (existingHashes.Length == 0 && await users.CountRecoveryCodesAsync(user) == 0)
            {
                var (plainCodes, serializedHashesJson) = VendorSecurityCredentialsPolicy.GenerateRecoveryCodes();
                var saveCodes = await users.SetAuthenticationTokenAsync(
                    user,
                    VendorSecurityCredentialsPolicy.RecoveryCodeLoginProvider,
                    VendorSecurityCredentialsPolicy.ActiveRecoveryCodesTokenName,
                    serializedHashesJson);
                if (saveCodes.Succeeded)
                {
                    initialRecoveryCodes = plainCodes;
                }
            }

            await db.SaveChangesAsync(cancellationToken);

            if (db.Database.IsSqlServer())
            {
                await auditWriter.AppendAsync(
                    new VendorAuditWriteRequest(
                        user.Id,
                        "vendor.auth.totp.added",
                        nameof(VendorTotpAuthenticator),
                        pending.Id.ToString("N"),
                        CurrentCorrelationId()),
                    cancellationToken);
            }

            if (ownedTransaction is not null)
            {
                await ownedTransaction.CommitAsync(cancellationToken);
            }

            return new ConfirmTotpOutcome(true, null, MapSummary(pending), initialRecoveryCodes);
        }
        finally
        {
            if (ownedTransaction is not null)
            {
                await ownedTransaction.DisposeAsync();
            }
        }
    }

    public async Task<VerifyTotpSignInOutcome> VerifySignInCodeAsync(
        VendorAdminUser user,
        string rawCode,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);

        var normalizedCode = NormalizeOtpCode(rawCode);
        if (normalizedCode is null)
        {
            return new VerifyTotpSignInOutcome(false, null, null);
        }

        await EnsureLegacyMigratedAsync(user, cancellationToken);

        var now = timeProvider.GetUtcNow().ToUniversalTime();
        IDbContextTransaction? ownedTransaction = null;
        if (db.Database.IsSqlServer())
        {
            ownedTransaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            await AcquireMfaLockAsync(db, ownedTransaction, user.Id, cancellationToken);
        }

        try
        {
            var activeDevices = await db.TotpAuthenticators
                .Where(item => item.UserId == user.Id && item.IsEnabled)
                .OrderByDescending(item => item.LastUsedAtUtc)
                .ThenBy(item => item.CreatedAtUtc)
                .ToListAsync(cancellationToken);

            var replayedCode = false;
            foreach (var device in activeDevices)
            {
                var secret = TryUnprotectSecret(device.ProtectedSecret);
                if (secret is null)
                {
                    continue;
                }

                if (TryVerifyTotpCode(secret, normalizedCode, now, device.LastVerifiedTimeStep, out var matchedStep))
                {
                    device.LastUsedAtUtc = now;
                    device.LastVerifiedTimeStep = matchedStep;
                    await db.SaveChangesAsync(cancellationToken);

                    if (db.Database.IsSqlServer())
                    {
                        await auditWriter.AppendAsync(
                            new VendorAuditWriteRequest(
                                user.Id,
                                "vendor.auth.totp.verified",
                                nameof(VendorTotpAuthenticator),
                                device.Id.ToString("N"),
                                CurrentCorrelationId()),
                            cancellationToken);
                    }

                    if (ownedTransaction is not null)
                    {
                        await ownedTransaction.CommitAsync(cancellationToken);
                    }

                    return new VerifyTotpSignInOutcome(true, device.Id, device.DeviceName);
                }

                // Distinguish "wrong code" from "this code was already burned": only the latter is a
                // replay that the sign-in endpoint must not count as a failed attempt.
                if (IsReplayedTotpCode(secret, normalizedCode, now, device.LastVerifiedTimeStep))
                {
                    replayedCode = true;
                }
            }

            if (ownedTransaction is not null)
            {
                await ownedTransaction.RollbackAsync(CancellationToken.None);
            }

            return new VerifyTotpSignInOutcome(false, null, null, replayedCode);
        }
        finally
        {
            if (ownedTransaction is not null)
            {
                await ownedTransaction.DisposeAsync();
            }
        }
    }

    public async Task<(bool Succeeded, string? ErrorCode, TotpDeviceSummary? Device)> RenameAsync(
        Guid userId,
        Guid deviceId,
        string rawDeviceName,
        string? expectedRowVersionBase64 = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryNormalizeDeviceName(rawDeviceName, out var deviceName))
        {
            return (false, "invalid_device_name", null);
        }

        IDbContextTransaction? ownedTransaction = null;
        if (db.Database.IsSqlServer())
        {
            ownedTransaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            await AcquireMfaLockAsync(db, ownedTransaction, userId, cancellationToken);
        }

        try
        {
            var device = await db.TotpAuthenticators
                .FirstOrDefaultAsync(
                    item => item.Id == deviceId && item.UserId == userId && item.IsEnabled,
                    cancellationToken);
            if (device is null)
            {
                if (ownedTransaction is not null)
                {
                    await ownedTransaction.RollbackAsync(CancellationToken.None);
                }

                return (false, "not_found", null);
            }

            if (!MatchesRowVersion(device.RowVersion, expectedRowVersionBase64))
            {
                if (ownedTransaction is not null)
                {
                    await ownedTransaction.RollbackAsync(CancellationToken.None);
                }

                return (false, "concurrency_conflict", null);
            }

            var duplicate = await db.TotpAuthenticators
                .AnyAsync(
                    item => item.UserId == userId &&
                            item.IsEnabled &&
                            item.Id != deviceId &&
                            item.DeviceName == deviceName,
                    cancellationToken);
            if (duplicate)
            {
                if (ownedTransaction is not null)
                {
                    await ownedTransaction.RollbackAsync(CancellationToken.None);
                }

                return (false, "duplicate_device_name", null);
            }

            device.DeviceName = deviceName;
            await db.SaveChangesAsync(cancellationToken);

            if (db.Database.IsSqlServer())
            {
                await auditWriter.AppendAsync(
                    new VendorAuditWriteRequest(
                        userId,
                        "vendor.auth.totp.renamed",
                        nameof(VendorTotpAuthenticator),
                        device.Id.ToString("N"),
                        CurrentCorrelationId()),
                    cancellationToken);
            }

            if (ownedTransaction is not null)
            {
                await ownedTransaction.CommitAsync(cancellationToken);
            }

            return (true, null, MapSummary(device));
        }
        finally
        {
            if (ownedTransaction is not null)
            {
                await ownedTransaction.DisposeAsync();
            }
        }
    }

    public async Task<(bool Succeeded, string? ErrorCode)> RemoveAsync(
        VendorAdminUser user,
        Guid deviceId,
        string? expectedRowVersionBase64 = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);

        await EnsureLegacyMigratedAsync(user, cancellationToken);

        IDbContextTransaction? ownedTransaction = null;
        if (db.Database.IsSqlServer())
        {
            ownedTransaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            await AcquireMfaLockAsync(db, ownedTransaction, user.Id, cancellationToken);
        }

        try
        {
            var device = await db.TotpAuthenticators
                .FirstOrDefaultAsync(
                    item => item.Id == deviceId && item.UserId == user.Id && item.IsEnabled,
                    cancellationToken);
            if (device is null)
            {
                if (ownedTransaction is not null)
                {
                    await ownedTransaction.RollbackAsync(CancellationToken.None);
                }

                return (false, "not_found");
            }

            if (!MatchesRowVersion(device.RowVersion, expectedRowVersionBase64))
            {
                if (ownedTransaction is not null)
                {
                    await ownedTransaction.RollbackAsync(CancellationToken.None);
                }

                return (false, "concurrency_conflict");
            }

            var remainingTotpCount = await db.TotpAuthenticators
                .CountAsync(
                    item => item.UserId == user.Id && item.IsEnabled && item.Id != deviceId,
                    cancellationToken);
            var passkeyCount = await db.Set<IdentityUserPasskey<Guid>>()
                .CountAsync(item => item.UserId == user.Id, cancellationToken);

            if (remainingTotpCount + passkeyCount <= 0)
            {
                if (ownedTransaction is not null)
                {
                    await ownedTransaction.RollbackAsync(CancellationToken.None);
                }

                return (false, "last_factor");
            }

            db.TotpAuthenticators.Remove(device);

            if (remainingTotpCount == 0 && user.TwoFactorEnabled)
            {
                var trackedUser = await users.FindByIdAsync(user.Id.ToString("D"));
                if (trackedUser is not null)
                {
                    var disableResult = await users.SetTwoFactorEnabledAsync(trackedUser, false);
                    if (!disableResult.Succeeded)
                    {
                        if (ownedTransaction is not null)
                        {
                            await ownedTransaction.RollbackAsync(CancellationToken.None);
                        }

                        return (false, "update_2fa_failed");
                    }
                }
            }

            await db.SaveChangesAsync(cancellationToken);

            if (db.Database.IsSqlServer())
            {
                await auditWriter.AppendAsync(
                    new VendorAuditWriteRequest(
                        user.Id,
                        "vendor.auth.totp.removed",
                        nameof(VendorTotpAuthenticator),
                        deviceId.ToString("N"),
                        CurrentCorrelationId()),
                    cancellationToken);
            }

            if (ownedTransaction is not null)
            {
                await ownedTransaction.CommitAsync(cancellationToken);
            }

            return (true, null);
        }
        finally
        {
            if (ownedTransaction is not null)
            {
                await ownedTransaction.DisposeAsync();
            }
        }
    }

    public static async Task AcquireMfaLockAsync(
        VendorDbContext db,
        IDbContextTransaction transaction,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText =
            "DECLARE @result int; " +
            "EXEC @result = sp_getapplock " +
            "@Resource = @resource, " +
            "@LockMode = 'Exclusive', " +
            "@LockOwner = 'Transaction', " +
            "@LockTimeout = @timeout; " +
            "SELECT @result;";

        var resourceParam = command.CreateParameter();
        resourceParam.ParameterName = "@resource";
        resourceParam.Value = MfaLockPrefix + userId.ToString("N");
        command.Parameters.Add(resourceParam);

        var timeoutParam = command.CreateParameter();
        timeoutParam.ParameterName = "@timeout";
        timeoutParam.Value = LockTimeoutMilliseconds;
        command.Parameters.Add(timeoutParam);

        var result = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
        if (result < 0)
        {
            throw new InvalidOperationException($"Could not acquire MFA serialization lock (code {result}).");
        }
    }

    public static bool TryNormalizeDeviceName(string? input, out string normalized)
    {
        normalized = (input ?? string.Empty).Trim();
        if (normalized.Length is < 2 or > 100)
        {
            return false;
        }

        foreach (var ch in normalized)
        {
            if (char.IsControl(ch))
            {
                return false;
            }
        }

        return true;
    }

    public static string? NormalizeOtpCode(string? rawCode)
    {
        if (string.IsNullOrWhiteSpace(rawCode) || rawCode.Length > 32)
        {
            return null;
        }

        Span<char> digits = stackalloc char[6];
        var count = 0;
        foreach (var ch in rawCode)
        {
            if (char.IsWhiteSpace(ch) || ch == '-')
            {
                continue;
            }

            char ascii;
            if (ch is >= '0' and <= '9')
            {
                ascii = ch;
            }
            else if (ch is >= '\u06F0' and <= '\u06F9')
            {
                ascii = (char)('0' + (ch - '\u06F0'));
            }
            else if (ch is >= '\u0660' and <= '\u0669')
            {
                ascii = (char)('0' + (ch - '\u0660'));
            }
            else
            {
                return null;
            }

            if (count >= 6)
            {
                return null;
            }

            digits[count++] = ascii;
        }

        return count == 6 ? new string(digits) : null;
    }

    public static bool TryVerifyTotpCode(
        string base32Secret,
        string sixDigitCode,
        DateTimeOffset nowUtc,
        long? lastVerifiedTimeStep,
        out long matchedTimeStep)
    {
        matchedTimeStep = 0;
        if (!TryDecodeBase32(base32Secret, out var secretBytes) || secretBytes.Length == 0)
        {
            return false;
        }

        try
        {
            var currentStep = nowUtc.ToUnixTimeSeconds() / 30;
            ReadOnlySpan<int> offsets = [0, -1, 1];
            foreach (var offset in offsets)
            {
                var candidateStep = currentStep + offset;
                if (lastVerifiedTimeStep.HasValue && candidateStep <= lastVerifiedTimeStep.Value)
                {
                    continue;
                }

                var expected = ComputeHotp6(secretBytes, candidateStep);
                if (FixedTimeEqualsAscii(expected, sixDigitCode))
                {
                    matchedTimeStep = candidateStep;
                    return true;
                }
            }

            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secretBytes);
        }
    }

    /// <summary>
    /// True when <paramref name="sixDigitCode"/> matches a time step that has already been consumed
    /// for this device. The anti-replay guard in <see cref="TryVerifyTotpCode"/> rejects those codes,
    /// so this check exists only to classify the rejection as a replay instead of a wrong code.
    /// </summary>
    public static bool IsReplayedTotpCode(
        string base32Secret,
        string sixDigitCode,
        DateTimeOffset nowUtc,
        long? lastVerifiedTimeStep)
    {
        if (lastVerifiedTimeStep is null ||
            !TryDecodeBase32(base32Secret, out var secretBytes) ||
            secretBytes.Length == 0)
        {
            return false;
        }

        try
        {
            var currentStep = nowUtc.ToUnixTimeSeconds() / 30;
            ReadOnlySpan<int> offsets = [0, -1, 1];
            foreach (var offset in offsets)
            {
                var candidateStep = currentStep + offset;
                if (candidateStep > lastVerifiedTimeStep.Value)
                {
                    continue;
                }

                if (FixedTimeEqualsAscii(ComputeHotp6(secretBytes, candidateStep), sixDigitCode))
                {
                    return true;
                }
            }

            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secretBytes);
        }
    }

    public static string GenerateCodeForStep(string base32Secret, DateTimeOffset timestampUtc)
    {
        if (!TryDecodeBase32(base32Secret, out var secretBytes) || secretBytes.Length == 0)
        {
            throw new ArgumentException("Invalid Base32 secret.", nameof(base32Secret));
        }

        try
        {
            var step = timestampUtc.ToUnixTimeSeconds() / 30;
            return ComputeHotp6(secretBytes, step);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secretBytes);
        }
    }

    public static string EncodeBase32(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return string.Empty;
        }

        var output = new StringBuilder((data.Length * 8 + 4) / 5);
        var buffer = 0;
        var bitsLeft = 0;

        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                bitsLeft -= 5;
                output.Append(Base32Alphabet[(buffer >> bitsLeft) & 0x1F]);
            }
        }

        if (bitsLeft > 0)
        {
            output.Append(Base32Alphabet[(buffer << (5 - bitsLeft)) & 0x1F]);
        }

        return output.ToString();
    }

    public static bool TryDecodeBase32(string? input, out byte[] bytes)
    {
        bytes = [];
        var normalized = NormalizeBase32(input);
        if (normalized.Length == 0)
        {
            return false;
        }

        var output = new List<byte>(normalized.Length * 5 / 8);
        var buffer = 0;
        var bitsLeft = 0;

        foreach (var ch in normalized)
        {
            var idx = Base32Alphabet.IndexOf(ch, StringComparison.Ordinal);
            if (idx < 0)
            {
                return false;
            }

            buffer = (buffer << 5) | idx;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                bitsLeft -= 8;
                output.Add((byte)((buffer >> bitsLeft) & 0xFF));
            }
        }

        bytes = output.ToArray();
        return bytes.Length > 0;
    }

    private static string NormalizeBase32(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (char.IsWhiteSpace(ch) || ch is '-' or '=')
            {
                continue;
            }

            builder.Append(char.ToUpperInvariant(ch));
        }

        return builder.ToString();
    }

    private static string ComputeHotp6(byte[] key, long counter)
    {
        Span<byte> counterBytes = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(counterBytes, counter);

        Span<byte> hash = stackalloc byte[20];
        HMACSHA1.HashData(key, counterBytes, hash);

        var offset = hash[^1] & 0x0F;
        var binaryCode = ((hash[offset] & 0x7F) << 24)
            | ((hash[offset + 1] & 0xFF) << 16)
            | ((hash[offset + 2] & 0xFF) << 8)
            | (hash[offset + 3] & 0xFF);

        return (binaryCode % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    private string? TryUnprotectSecret(string protectedSecret)
    {
        try
        {
            return _protector.Unprotect(protectedSecret);
        }
        catch (CryptographicException ex)
        {
            logger.LogWarning("Failed to unprotect a stored TOTP authenticator secret ({ExceptionType}).", ex.GetType().Name);
            return null;
        }
    }

    private static bool MatchesRowVersion(byte[] currentRowVersion, string? expectedBase64)
    {
        if (string.IsNullOrWhiteSpace(expectedBase64))
        {
            return true;
        }

        try
        {
            var expectedBytes = Convert.FromBase64String(expectedBase64);
            return CryptographicOperations.FixedTimeEquals(currentRowVersion, expectedBytes);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool FixedTimeEqualsAscii(string left, string right)
    {
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return leftBytes.Length == rightBytes.Length &&
               CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static TotpDeviceSummary MapSummary(VendorTotpAuthenticator item) =>
        new(
            item.Id,
            item.DeviceName,
            item.IsEnabled,
            item.CreatedAtUtc,
            item.LastUsedAtUtc,
            item.RowVersion is { Length: > 0 } ? Convert.ToBase64String(item.RowVersion) : string.Empty);

    private static string CurrentCorrelationId() =>
        Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
}
