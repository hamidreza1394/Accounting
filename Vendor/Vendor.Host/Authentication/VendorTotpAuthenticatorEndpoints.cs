using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace Faranou.Vendor.Host.Authentication;

/// <summary>
/// Authenticated management API for per-phone TOTP authenticator devices.
/// Mutating routes require MFA authorization, anti-forgery, and rate limiting.
/// Enrollment secrets are returned once with <c>Cache-Control: no-store</c> and never logged.
/// </summary>
public static class VendorTotpAuthenticatorEndpoints
{
    public static IEndpointRouteBuilder MapVendorTotpAuthenticators(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/auth/authenticators");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            context.HttpContext.Response.Headers["Pragma"] = "no-cache";
            return await next(context);
        });

        group.MapGet("/", async (
            HttpContext context,
            UserManager<VendorAdminUser> users,
            VendorTotpAuthenticatorService totp,
            CancellationToken cancellationToken) =>
        {
            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.IsEnabled)
            {
                return Results.Unauthorized();
            }

            await totp.EnsureLegacyMigratedAsync(user, cancellationToken);
            var devices = await totp.ListAsync(user.Id, cancellationToken);
            return Results.Ok(new
            {
                devices = devices.Select(d => new
                {
                    id = d.Id,
                    deviceName = d.DeviceName,
                    isEnabled = d.IsEnabled,
                    createdAtUtc = d.CreatedAtUtc,
                    lastUsedAtUtc = d.LastUsedAtUtc,
                    rowVersion = d.RowVersion
                }),
                maxDevices = VendorTotpAuthenticatorService.MaxDevicesPerUser
            });
        })
        .RequireAuthorization()
        .RequireRateLimiting("vendor-auth");

        group.MapPost("/setup", async (
            SetupTotpAuthenticatorRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users,
            VendorTotpAuthenticatorService totp,
            CancellationToken cancellationToken) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "invalid_antiforgery", message = "توکن امنیتی ضدجعل معتبر نیست." });
            }

            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.IsEnabled)
            {
                return Results.Unauthorized();
            }

            var (session, errorCode) = await totp.BeginSetupAsync(user, request.DeviceName ?? string.Empty, cancellationToken);
            if (session is null)
            {
                return errorCode switch
                {
                    "invalid_device_name" => Results.BadRequest(new
                    {
                        error = errorCode,
                        message = "نام دستگاه باید بین ۲ تا ۱۰۰ نویسه معتبر باشد."
                    }),
                    "duplicate_device_name" => Results.Conflict(new
                    {
                        error = errorCode,
                        message = "دستگاه فعال دیگری با همین نام ثبت شده است. نام متمایزی انتخاب کنید."
                    }),
                    "max_devices_reached" => Results.Conflict(new
                    {
                        error = errorCode,
                        message = "به سقف مجاز تعداد برنامه‌های احراز هویت برای این حساب رسیده‌اید."
                    }),
                    _ => Results.Conflict(new
                    {
                        error = errorCode ?? "setup_failed",
                        message = "آغاز ثبت برنامه احراز هویت جدید امکان‌پذیر نشد."
                    })
                };
            }

            return Results.Ok(new
            {
                pendingId = session.PendingId,
                deviceName = session.DeviceName,
                sharedKey = session.SharedKey,
                authenticatorUri = session.AuthenticatorUri,
                expiresInSeconds = session.ExpiresInSeconds
            });
        })
        .RequireAuthorization()
        .RequireRateLimiting("vendor-auth");

        group.MapPost("/confirm", async (
            ConfirmTotpAuthenticatorRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users,
            SignInManager<VendorAdminUser> signInManager,
            VendorTotpAuthenticatorService totp,
            CancellationToken cancellationToken) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "invalid_antiforgery", message = "توکن امنیتی ضدجعل معتبر نیست." });
            }

            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.IsEnabled)
            {
                return Results.Unauthorized();
            }

            if (request.PendingId == Guid.Empty || string.IsNullOrWhiteSpace(request.Code))
            {
                return Results.BadRequest(new { error = "invalid_request", message = "کد شش‌رقمی تأیید معتبر نیست." });
            }

            var outcome = await totp.ConfirmSetupAsync(user, request.PendingId, request.Code, cancellationToken);
            if (!outcome.Succeeded)
            {
                return outcome.ErrorCode switch
                {
                    "duplicate_device_name" or "max_devices_reached" => Results.Conflict(new
                    {
                        error = outcome.ErrorCode,
                        message = "ثبت دستگاه به دلیل تداخل نام یا تکمیل ظرفیت انجام نشد."
                    }),
                    "setup_expired" => Results.BadRequest(new
                    {
                        error = "setup_expired",
                        message = "مهلت ۱۰ دقیقه‌ای ثبت این دستگاه به پایان رسیده است؛ دوباره اقدام کنید."
                    }),
                    _ => Results.BadRequest(new
                    {
                        error = outcome.ErrorCode ?? "confirm_failed",
                        message = "کد شش‌رقمی واردشده معتبر نیست یا قبلاً استفاده شده است."
                    })
                };
            }

            await VendorSessionPolicy.RefreshSignInPreservingClaimsAsync(signInManager, context.User, user);
            return Results.Ok(new
            {
                enabled = true,
                device = outcome.Device is null ? null : new
                {
                    id = outcome.Device.Id,
                    deviceName = outcome.Device.DeviceName,
                    isEnabled = outcome.Device.IsEnabled,
                    createdAtUtc = outcome.Device.CreatedAtUtc,
                    lastUsedAtUtc = outcome.Device.LastUsedAtUtc,
                    rowVersion = outcome.Device.RowVersion
                },
                initialRecoveryCodes = outcome.InitialRecoveryCodes
            });
        })
        .RequireAuthorization()
        .RequireRateLimiting("vendor-auth");

        group.MapPost("/{deviceId:guid}/rename", async (
            Guid deviceId,
            RenameTotpAuthenticatorRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users,
            VendorTotpAuthenticatorService totp,
            CancellationToken cancellationToken) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "invalid_antiforgery", message = "توکن امنیتی ضدجعل معتبر نیست." });
            }

            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.IsEnabled)
            {
                return Results.Unauthorized();
            }

            var (succeeded, errorCode, updated) = await totp.RenameAsync(
                user.Id,
                deviceId,
                request.DeviceName ?? string.Empty,
                request.RowVersion,
                cancellationToken);

            if (!succeeded)
            {
                return errorCode switch
                {
                    "not_found" => Results.NotFound(new { error = "not_found", message = "دستگاه موردنظر یافت نشد." }),
                    "concurrency_conflict" => Results.Conflict(new
                    {
                        error = "concurrency_conflict",
                        message = "اطلاعات این دستگاه هم‌زمان تغییر کرده است؛ فهرست را نوسازی کنید."
                    }),
                    "duplicate_device_name" => Results.Conflict(new
                    {
                        error = "duplicate_device_name",
                        message = "دستگاه فعال دیگری با همین نام وجود دارد."
                    }),
                    _ => Results.BadRequest(new
                    {
                        error = errorCode ?? "rename_failed",
                        message = "نام انتخاب‌شده معتبر نیست."
                    })
                };
            }

            return Results.Ok(new
            {
                renamed = true,
                device = updated is null ? null : new
                {
                    id = updated.Id,
                    deviceName = updated.DeviceName,
                    isEnabled = updated.IsEnabled,
                    createdAtUtc = updated.CreatedAtUtc,
                    lastUsedAtUtc = updated.LastUsedAtUtc,
                    rowVersion = updated.RowVersion
                }
            });
        })
        .RequireAuthorization()
        .RequireRateLimiting("vendor-auth");

        group.MapDelete("/{deviceId:guid}", async (
            Guid deviceId,
            string? rowVersion,
            HttpContext context,
            IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users,
            SignInManager<VendorAdminUser> signInManager,
            VendorTotpAuthenticatorService totp,
            CancellationToken cancellationToken) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "invalid_antiforgery", message = "توکن امنیتی ضدجعل معتبر نیست." });
            }

            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.IsEnabled)
            {
                return Results.Unauthorized();
            }

            var (succeeded, errorCode) = await totp.RemoveAsync(user, deviceId, rowVersion, cancellationToken);
            if (!succeeded)
            {
                return errorCode switch
                {
                    "not_found" => Results.NotFound(new { error = "not_found", message = "دستگاه موردنظر یافت نشد." }),
                    "concurrency_conflict" => Results.Conflict(new
                    {
                        error = "concurrency_conflict",
                        message = "وضعیت این دستگاه تغییر کرده است؛ فهرست را نوسازی و دوباره بررسی کنید."
                    }),
                    "last_factor" => Results.Conflict(new
                    {
                        error = "last_factor",
                        message = "حذف آخرین عامل معتبر احراز هویت دومرحله‌ای مجاز نیست. ابتدا یک برنامه Authenticator یا کلید عبور (Passkey) جایگزین ثبت کنید."
                    }),
                    _ => Results.BadRequest(new
                    {
                        error = errorCode ?? "remove_failed",
                        message = "حذف دستگاه احراز هویت انجام نشد."
                    })
                };
            }

            var refreshedUser = await users.FindByIdAsync(user.Id.ToString("D"));
            if (refreshedUser is not null)
            {
                await VendorSessionPolicy.RefreshSignInPreservingClaimsAsync(signInManager, context.User, refreshedUser);
            }

            return Results.Ok(new { removed = true });
        })
        .RequireAuthorization()
        .RequireRateLimiting("vendor-auth");

        return endpoints;
    }

    public sealed record SetupTotpAuthenticatorRequest(string? DeviceName);
    public sealed record ConfirmTotpAuthenticatorRequest(Guid PendingId, string? Code);
    public sealed record RenameTotpAuthenticatorRequest(string? DeviceName, string? RowVersion = null);
}
