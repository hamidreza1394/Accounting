using System.Net;
using System.Security.Claims;
using Faranou.Vendor.Host.Authentication;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace Faranou.Vendor.Host.Bootstrap;

public static class VendorBootstrapEndpoints
{
	public static IEndpointRouteBuilder MapVendorBootstrap(this IEndpointRouteBuilder endpoints)
	{
		var group = endpoints.MapGroup("/api/bootstrap");
		group.AddEndpointFilter(async (context, next) =>
		{
			context.HttpContext.Response.Headers.CacheControl = "no-store";
			context.HttpContext.Response.Headers["Pragma"] = "no-cache";
			return await next(context);
		});

		group.MapGet("/status", async (
			HttpContext context,
			VendorGraphicalBootstrapService bootstrapService,
			CancellationToken cancellationToken) =>
		{
			var status = await bootstrapService.GetStatusAsync(
				IsLoopbackConnection(context),
				cancellationToken);
			return Results.Ok(status);
		})
		.AllowAnonymous()
		.RequireRateLimiting("vendor-bootstrap-read");

		group.MapPost("/check-username", async (
			CheckUserNameRequest request,
			HttpContext context,
			IAntiforgery antiforgery,
			VendorGraphicalBootstrapService bootstrapService,
			CancellationToken cancellationToken) =>
		{
			if (!await antiforgery.IsRequestValidAsync(context))
			{
				return Results.BadRequest(new { error = "Invalid anti-forgery token.", errorCode = "invalid_antiforgery" });
			}

			var cookie = context.Request.Cookies[VendorGraphicalBootstrapService.BootstrapCookieName];
			var outcome = await bootstrapService.CheckUserNameAsync(
				request.UserName,
				request.FullName,
				request.Email,
				cookie,
				IsLoopbackConnection(context),
				cancellationToken);

			if (!outcome.Succeeded)
			{
				return Results.Json(
					new { error = outcome.ErrorMessage, errorCode = outcome.ErrorCode },
					statusCode: outcome.StatusCode);
			}

			return Results.Ok(outcome.Value);
		})
		.AllowAnonymous()
		.RequireRateLimiting("vendor-bootstrap-read");

		group.MapPost("/account", async (
			VendorGraphicalBootstrapService.BootstrapAccountSetupRequest request,
			HttpContext context,
			IAntiforgery antiforgery,
			VendorGraphicalBootstrapService bootstrapService,
			CancellationToken cancellationToken) =>
		{
			if (!await antiforgery.IsRequestValidAsync(context))
			{
				return Results.BadRequest(new { error = "Invalid anti-forgery token.", errorCode = "invalid_antiforgery" });
			}

			var cookie = context.Request.Cookies[VendorGraphicalBootstrapService.BootstrapCookieName];
			var outcome = await bootstrapService.StartAccountSetupAsync(
				request,
				cookie,
				IsLoopbackConnection(context),
				cancellationToken);

			if (!outcome.Succeeded || outcome.Value is null)
			{
				return Results.Json(
					new { error = outcome.ErrorMessage, errorCode = outcome.ErrorCode },
					statusCode: outcome.StatusCode);
			}

			WriteBootstrapCookie(context, outcome.Value.SealedBootstrapCookie);
			return Results.Ok(new
			{
				userName = outcome.Value.UserName,
				fullName = outcome.Value.FullName,
				email = outcome.Value.Email,
				sharedKey = outcome.Value.SharedKey,
				authenticatorUri = outcome.Value.AuthenticatorUri,
				recoveryCodes = outcome.Value.RecoveryCodes,
				emailVerificationSupported = outcome.Value.EmailVerificationSupported
			});
		})
		.AllowAnonymous()
		.RequireRateLimiting("vendor-bootstrap-mutate");

		group.MapPost("/verify-mfa", async (
			VendorGraphicalBootstrapService.BootstrapVerifyMfaRequest request,
			HttpContext context,
			IAntiforgery antiforgery,
			VendorGraphicalBootstrapService bootstrapService,
			CancellationToken cancellationToken) =>
		{
			if (!await antiforgery.IsRequestValidAsync(context))
			{
				return Results.BadRequest(new { error = "Invalid anti-forgery token.", errorCode = "invalid_antiforgery" });
			}

			var cookie = context.Request.Cookies[VendorGraphicalBootstrapService.BootstrapCookieName];
			var outcome = await bootstrapService.VerifyMfaEnrollmentAsync(
				request,
				cookie,
				IsLoopbackConnection(context),
				cancellationToken);

			if (!outcome.Succeeded || outcome.Value is null)
			{
				return Results.Json(
					new { error = outcome.ErrorMessage, errorCode = outcome.ErrorCode },
					statusCode: outcome.StatusCode);
			}

			WriteBootstrapCookie(context, outcome.Value.SealedBootstrapCookie);
			return Results.Ok(new { mfaVerified = true });
		})
		.AllowAnonymous()
		.RequireRateLimiting("vendor-bootstrap-mutate");

		group.MapPost("/complete", async (
			HttpContext context,
			IAntiforgery antiforgery,
			VendorGraphicalBootstrapService bootstrapService,
			SignInManager<VendorAdminUser> signInManager,
			VendorAdminSessionService sessionService,
			ILoggerFactory loggerFactory,
			CancellationToken cancellationToken) =>
		{
			if (!await antiforgery.IsRequestValidAsync(context))
			{
				return Results.BadRequest(new { error = "Invalid anti-forgery token.", errorCode = "invalid_antiforgery" });
			}

			var cookie = context.Request.Cookies[VendorGraphicalBootstrapService.BootstrapCookieName];
			var outcome = await bootstrapService.CompleteBootstrapAsync(
				cookie,
				IsLoopbackConnection(context),
				cancellationToken);

			if (!outcome.Succeeded || outcome.Value is null)
			{
				return Results.Json(
					new { error = outcome.ErrorMessage, errorCode = outcome.ErrorCode },
					statusCode: outcome.StatusCode);
			}

			DeleteBootstrapCookie(context);

			// The first administrator must sign in through the same server-side session row as every
			// later sign-in; otherwise session listing/revocation cannot end the bootstrap ticket.
			VendorAdminSession session;
			try
			{
				session = await sessionService.IssueSessionAsync(
					outcome.Value.ActivatedUser.Id,
					"otp",
					context,
					cancellationToken);
			}
			catch (Exception exception) when (exception is not OperationCanceledException)
			{
				loggerFactory.CreateLogger(typeof(VendorBootstrapEndpoints)).LogError(
					"Bootstrap administrator session could not be issued ({ExceptionType}).",
					exception.GetType().Name);
				return Results.Json(
					new
					{
						error = "راه‌اندازی انجام شد اما نشست مدیر ثبت نشد؛ با همان حساب و کد Authenticator وارد شوید.",
						errorCode = "bootstrap_session_issue_failed"
					},
					statusCode: StatusCodes.Status503ServiceUnavailable);
			}

			await signInManager.SignInWithClaimsAsync(
				outcome.Value.ActivatedUser,
				isPersistent: false,
				additionalClaims:
				[
					new Claim("amr", "otp"),
					new Claim(VendorSessionPolicy.SessionIdClaimType, session.Id.ToString("D"))
				]);

			return Results.Ok(new
			{
				completed = true,
				authenticated = true,
				userName = outcome.Value.ActivatedUser.UserName,
				fullName = outcome.Value.FullName,
				email = outcome.Value.ActivatedUser.Email,
				recoveryCodesRemaining = outcome.Value.RecoveryCodesRemaining,
				stages = outcome.Value.Stages
			});
		})
		.AllowAnonymous()
		.RequireRateLimiting("vendor-bootstrap-mutate");

		return endpoints;
	}

	internal static bool IsLoopbackConnection(HttpContext context)
	{
		if (!IsLoopbackHostName(context.Request.Host.Host))
		{
			return false;
		}

		if (context.Connection.RemoteIpAddress is { } address)
		{
			return IPAddress.IsLoopback(address);
		}

		return context.Connection.LocalIpAddress is null;
	}

	private static bool IsLoopbackHostName(string host) =>
		string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
		(IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));

	private static void WriteBootstrapCookie(HttpContext context, string value) =>
		context.Response.Cookies.Append(
			VendorGraphicalBootstrapService.BootstrapCookieName,
			value,
			new CookieOptions
			{
				HttpOnly = true,
				Secure = true,
				SameSite = SameSiteMode.Strict,
				Path = "/",
				IsEssential = true,
				MaxAge = TimeSpan.FromMinutes(15)
			});

	private static void DeleteBootstrapCookie(HttpContext context) =>
		context.Response.Cookies.Delete(
			VendorGraphicalBootstrapService.BootstrapCookieName,
			new CookieOptions
			{
				HttpOnly = true,
				Secure = true,
				SameSite = SameSiteMode.Strict,
				Path = "/"
			});

	public sealed record CheckUserNameRequest(string? UserName, string? FullName, string? Email);
}
