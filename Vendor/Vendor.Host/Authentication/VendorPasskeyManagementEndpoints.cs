using System.Data;
using System.Diagnostics;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authentication;

/// <summary>
/// Management endpoints for WebAuthn / Passkey credentials of the signed-in Vendor administrator.
/// Public keys and attestation payloads are never returned; revoking the last valid MFA factor is blocked.
/// </summary>
public static class VendorPasskeyManagementEndpoints
{
    public static IEndpointRouteBuilder MapVendorPasskeyManagement(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/auth/passkeys");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            context.HttpContext.Response.Headers["Pragma"] = "no-cache";
            return await next(context);
        });

        group.MapGet("/", async (
            HttpContext context,
            UserManager<VendorAdminUser> users) =>
        {
            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.IsEnabled)
            {
                return Results.Unauthorized();
            }

            var passkeys = await users.GetPasskeysAsync(user);
            var items = passkeys
                .OrderBy(item => item.CreatedAt)
                .Select(item => new
                {
                    credentialId = WebEncoders.Base64UrlEncode(item.CredentialId),
                    name = string.IsNullOrWhiteSpace(item.Name) ? "کلید عبور بدون نام" : item.Name,
                    createdAtUtc = item.CreatedAt,
                    isBackedUp = item.IsBackedUp,
                    isBackupEligible = item.IsBackupEligible,
                    isUserVerified = item.IsUserVerified,
                    transports = item.Transports ?? []
                })
                .ToArray();

            return Results.Ok(new { passkeys = items });
        })
        .RequireAuthorization()
        .RequireRateLimiting("vendor-auth");

        group.MapPost("/{credentialId}/rename", async (
            string credentialId,
            RenamePasskeyRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users,
            VendorDbContext db,
            IVendorAuditWriter auditWriter,
            CancellationToken cancellationToken) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "invalid_antiforgery", message = "توکن امنیتی ضدجعل معتبر نیست." });
            }

            if (!VendorTotpAuthenticatorService.TryNormalizeDeviceName(request.Name, out var normalizedName))
            {
                return Results.BadRequest(new
                {
                    error = "invalid_passkey_name",
                    message = "نام کلید عبور باید بین ۲ تا ۱۰۰ نویسه معتبر باشد."
                });
            }

            if (!TryDecodeCredentialId(credentialId, out var credentialBytes))
            {
                return Results.BadRequest(new { error = "invalid_credential_id", message = "شناسه کلید عبور معتبر نیست." });
            }

            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.IsEnabled)
            {
                return Results.Unauthorized();
            }

            var passkey = await users.GetPasskeyAsync(user, credentialBytes);
            if (passkey is null)
            {
                return Results.NotFound(new { error = "not_found", message = "کلید عبور موردنظر یافت نشد." });
            }

            passkey.Name = normalizedName;
            var save = await users.AddOrUpdatePasskeyAsync(user, passkey);
            if (!save.Succeeded)
            {
                return Results.BadRequest(new { error = "rename_failed", message = "تغییر نام کلید عبور انجام نشد." });
            }

            if (db.Database.IsSqlServer())
            {
                await auditWriter.AppendAsync(
                    new VendorAuditWriteRequest(
                        user.Id,
                        "vendor.auth.passkey.renamed",
                        "VendorAdminPasskey",
                        ShortCredentialSubjectId(credentialBytes),
                        CurrentCorrelationId()),
                    cancellationToken);
            }

            return Results.Ok(new { renamed = true, name = normalizedName });
        })
        .RequireAuthorization()
        .RequireRateLimiting("vendor-auth");

        group.MapDelete("/{credentialId}", async (
            string credentialId,
            HttpContext context,
            IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users,
            VendorDbContext db,
            VendorTotpAuthenticatorService totpService,
            IVendorAuditWriter auditWriter,
            CancellationToken cancellationToken) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "invalid_antiforgery", message = "توکن امنیتی ضدجعل معتبر نیست." });
            }

            if (!TryDecodeCredentialId(credentialId, out var credentialBytes))
            {
                return Results.BadRequest(new { error = "invalid_credential_id", message = "شناسه کلید عبور معتبر نیست." });
            }

            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.IsEnabled)
            {
                return Results.Unauthorized();
            }

            await totpService.EnsureLegacyMigratedAsync(user, cancellationToken);

            await using var transaction = db.Database.IsSqlServer()
                ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
                : null;
            if (transaction is not null)
            {
                await VendorTotpAuthenticatorService.AcquireMfaLockAsync(db, transaction, user.Id, cancellationToken);
            }

            var existingPasskey = await users.GetPasskeyAsync(user, credentialBytes);
            if (existingPasskey is null)
            {
                if (transaction is not null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                }

                return Results.NotFound(new { error = "not_found", message = "کلید عبور موردنظر یافت نشد." });
            }

            var enabledTotpCount = await db.TotpAuthenticators
                .CountAsync(item => item.UserId == user.Id && item.IsEnabled, cancellationToken);
            var allPasskeys = await users.GetPasskeysAsync(user);
            var remainingPasskeys = allPasskeys.Count(item => !item.CredentialId.AsSpan().SequenceEqual(credentialBytes));

            if (enabledTotpCount + remainingPasskeys <= 0)
            {
                if (transaction is not null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                }

                return Results.Conflict(new
                {
                    error = "last_factor",
                    message = "حذف آخرین عامل معتبر احراز هویت دومرحله‌ای مجاز نیست. ابتدا یک برنامه Authenticator یا کلید عبور دیگر ثبت کنید."
                });
            }

            var removeResult = await users.RemovePasskeyAsync(user, credentialBytes);
            if (!removeResult.Succeeded)
            {
                if (transaction is not null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                }

                return Results.BadRequest(new { error = "remove_failed", message = "حذف کلید عبور انجام نشد." });
            }

            if (db.Database.IsSqlServer())
            {
                await auditWriter.AppendAsync(
                    new VendorAuditWriteRequest(
                        user.Id,
                        "vendor.auth.passkey.removed",
                        "VendorAdminPasskey",
                        ShortCredentialSubjectId(credentialBytes),
                        CurrentCorrelationId()),
                    cancellationToken);
            }

            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            return Results.Ok(new { removed = true });
        })
        .RequireAuthorization()
        .RequireRateLimiting("vendor-auth");

        return endpoints;
    }

    public sealed record RenamePasskeyRequest(string? Name);

    private static bool TryDecodeCredentialId(string? encoded, out byte[] credentialBytes)
    {
        credentialBytes = [];
        if (string.IsNullOrWhiteSpace(encoded) || encoded.Length > 1024)
        {
            return false;
        }

        try
        {
            credentialBytes = WebEncoders.Base64UrlDecode(encoded);
            return credentialBytes.Length is > 0 and <= 512;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string ShortCredentialSubjectId(byte[] credentialBytes)
    {
        var hashHex = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(credentialBytes));
        return hashHex[..32];
    }

    private static string CurrentCorrelationId() =>
        Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
}
