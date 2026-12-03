using Faranou.Vendor.Host.Authentication;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Bootstrap;

/// <summary>
/// Interactive local-console emergency recovery command (<c>issue-owner-recovery</c>).
/// Requires physical/RDP interactive terminal access to the Vendor host, refuses CLI arguments
/// and redirected I/O, verifies that the target account holds <c>vendor.administrators.manage</c>,
/// stores only a salted SHA-256 30-minute single-use challenge, and writes a hash-chained audit record.
/// </summary>
public static class VendorOwnerEmergencyRecoveryCommand
{
    public const string CommandName = "issue-owner-recovery";

    public static bool IsRequested(string[] args) =>
        args.Length > 0 &&
        string.Equals(args[0], CommandName, StringComparison.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(
        IServiceProvider services,
        TextReader input,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        await output.WriteLineAsync("Faranou Vendor — Emergency Owner Recovery Issuance (Interactive Console Only)");
        await output.WriteAsync("Enter active Vendor SuperAdmin username or email: ");
        await output.FlushAsync(cancellationToken);

        var identityInput = (await input.ReadLineAsync(cancellationToken))?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(identityInput))
        {
            await error.WriteLineAsync("Owner username or email is required.");
            return 2;
        }

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        var auditWriter = scope.ServiceProvider.GetRequiredService<IVendorAuditWriter>();
        var timeProvider = scope.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System;

        var user = await users.FindByNameAsync(identityInput);
        if (user is null && identityInput.Contains('@'))
        {
            user = await users.FindByEmailAsync(identityInput);
        }

        if (user is null || !user.IsEnabled ||
            !await VendorEmergencyRecoveryEndpoints.HasOwnerAdministratorPermissionAsync(users, roles, user))
        {
            await error.WriteLineAsync("Target account was not found, is disabled, or does not hold SuperAdmin privileges.");
            return 3;
        }

        var now = timeProvider.GetUtcNow().ToUniversalTime();
        var expiresAtUtc = now.AddMinutes(30);
        var formattedKey = VendorEmergencyRecoveryEndpoints.GenerateOwnerEmergencyKey();
        var normalizedKey = VendorEmergencyRecoveryEndpoints.NormalizeRecoveryCode(formattedKey);
        var (saltHex, hashSha256) = VendorEmergencyRecoveryEndpoints.HashRecoverySecret(normalizedKey);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var activeCliChallenges = await db.RecoveryChallenges
            .Where(item =>
                item.UserId == user.Id &&
                item.Channel == VendorEmergencyRecoveryEndpoints.ChannelOwnerEmergencyCli &&
                item.ConsumedAtUtc == null &&
                item.RevokedAtUtc == null)
            .ToListAsync(cancellationToken);

        foreach (var existing in activeCliChallenges)
        {
            existing.RevokedAtUtc = now;
        }

        var audit = await auditWriter.AppendAsync(new VendorAuditWriteRequest(
            user.Id,
            "vendor.auth.recovery.owner-cli.issued",
            nameof(VendorAdminUser),
            user.Id.ToString("D"),
            Guid.NewGuid().ToString("N")), cancellationToken);

        db.RecoveryChallenges.Add(new VendorRecoveryChallenge
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Channel = VendorEmergencyRecoveryEndpoints.ChannelOwnerEmergencyCli,
            CodeHashSha256 = hashSha256,
            CodeSaltHex = saltHex,
            IssuedAtUtc = now,
            ExpiresAtUtc = expiresAtUtc,
            AttemptCount = 0,
            MaxAttempts = 3,
            ClientIpMasked = "local-console",
            AuditEventId = audit.EventId
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await output.WriteLineAsync();
        await output.WriteLineAsync("One-time Emergency Owner Recovery Key (valid for 30 minutes, single use):");
        await output.WriteLineAsync($"    {formattedKey}");
        await output.WriteLineAsync($"Expires (UTC): {expiresAtUtc:O}");
        await output.WriteLineAsync("Complete recovery in the Vendor sign-in recovery page under 'بازیابی اضطراری مالک'.");
        return 0;
    }
}
