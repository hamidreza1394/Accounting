using System.Security.Claims;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace Faranou.Vendor.Host.Authentication;

/// <summary>
/// Management API for independent TOTP authenticator devices.
/// All mutating endpoints require authentication, antiforgery, and rate limiting.
/// Secrets are returned only once during setup and never logged.
/// </summary>
public static class VendorTotpAuthenticatorEndpoints
{
    public static IEndpointRouteBuilder MapVendorTotpAuthenticators(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/auth/authenticators");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers["Cache-Control"] = "no-store";
            context.HttpContext.Response.Headers["Pragma"] = "no-cache";
            return await next(context);
        });

        group.MapGet("/", async (
            HttpContext context,
            UserManager<VendorAdminUser> users,
            VendorTotpAuthenticatorService totp) =>
        {
            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.IsEnabled)
            {
                return Results.Unauthorized();
            }

            await totp.EnsureLegacyMigratedAsync(user);
            var devices = await totp.ListAsync(user.Id);
            return Results.Ok(new
            {
                devices = devices.Select(d => new
                {
                    id = d.Id,
                    deviceName = d.DeviceName,
                    isEnabled = d.IsEnabled,
                    createdAtUtc = d.CreatedAtUtc,
                    lastUsedAtUtc = d.LastUsedAtUtc
                }),
                maxDevices = VendorTotpAuthenticatorService.MaxDevicesPerUser
            });
        })
        .RequireAuthorization()
        .RequireRateLimiting("vendor-auth");

        group.MapPost("/setup", async (
            SetupRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users,
            VendorTotpAuthenticatorService totp) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "Invalid anti-forgery token." });
            }

            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.IsEnabled)
            {
                return Results.Unauthorized();
            }

            var (session, error) = await totp.BeginSetupAsync(user, request.DeviceName ?? string.Empty);
            if (session is null)
            {
                return Results.Conflict(new { error = error ?? "setup_failed" });
            }

            // Secret and URI are returned ONLY here, once. UI must mask and auto-hide.
            return Results.Ok(new
            {
                pendingId = session.PendingId,
                sharedKey = session.SharedKey,
                authenticatorUri = session.AuthenticatorUri
            });
        })
        .RequireAuthorization()
        .RequireRateLimiting("vendor-auth");

        group.MapPost("/confirm", async (
            ConfirmRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users,
            SignInManager<VendorAdminUser> signInManager,
            VendorTotpAuthenticatorService totp) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "Invalid anti-forgery token." });
            }

            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.IsEnabled)
            {
                return Results.Unauthorized();
            }

            if (request.PendingId == Guid.Empty || string.IsNullOrWhiteSpace(request.Code))
            {
                return Results.BadRequest(new { error = "invalid_request" });
            }

            var (ok, error) = await totp.ConfirmSetupAsync(user, request.PendingId, request.Code);
            if (!ok)
            {
                return Results.BadRequest(new { error = error ?? "confirm_failed" });
            }

            await signInManager.RefreshSignInAsync(user);
            return Results.Ok(new { enabled = true });
        })
        .RequireAuthorization()
        .RequireRateLimiting("vendor-auth");

        group.MapPost("/{deviceId:guid}/rename", async (
            Guid deviceId,
            RenameRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users,
            VendorTotpAuthenticatorService totp) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "Invalid anti-forgery token." });
            }

            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.IsEnabled)
            {
                return Results.Unauthorized();
            }

            var (ok, error) = await totp.RenameAsync(user.Id, deviceId, request.DeviceName ?? string.Empty);
            if (!ok)
            {
                return Results.BadRequest(new { error = error ?? "rename_failed" });
            }

            return Results.Ok(new { renamed = true });
        })
        .RequireAuthorization()
        .RequireRateLimiting("vendor-auth");

        group.MapDelete("/{deviceId:guid}", async (
            Guid deviceId,
            HttpContext context,
            IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users,
            VendorTotpAuthenticatorService totp) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "Invalid anti-forgery token." });
            }

            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.IsEnabled)
            {
                return Results.Unauthorized();
            }

            var (ok, error) = await totp.RemoveAsync(user, deviceId);
            if (!ok)
            {
                if (error == "last_factor")
                {
                    return Results.Conflict(new
                    {
                        error = "last_factor",
                        message = "حذف آخرین عامل احراز هویت معتبر مجاز نیست. ابتدا یک Authenticator یا Passkey جایگزین ثبت کنید."
                    });
                }

                return Results.BadRequest(new { error = error ?? "remove_failed" });
            }

            return Results.Ok(new { removed = true });
        })
        .RequireAuthorization()
        .RequireRateLimiting("vendor-auth");

        return endpoints;
    }

    public sealed record SetupRequest(string? DeviceName);
    public sealed record ConfirmRequest(Guid PendingId, string? Code);
    public sealed record RenameRequest(string? DeviceName);
}
