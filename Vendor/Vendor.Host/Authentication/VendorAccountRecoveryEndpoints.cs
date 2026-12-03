using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Faranou.Vendor.Host.Authentication;

public static class VendorAccountRecoveryEndpoints
{
	private const string GenericRecoveryFailure = "درخواست بازیابی نامعتبر، منقضی یا قبلاً استفاده شده است.";
	private const string GenericSecondFactorFailure = "Sign-in failed. Check your credentials or authentication method.";
	private const string RecoveryCodeAmr = "recovery_code";
	private const string RecoveryLockPrefix = "FaranouVendorRecovery:";
	private const int LockTimeoutMilliseconds = 10_000;
	private static readonly TimeSpan PasswordResetTokenLifetime = TimeSpan.FromMinutes(15);

	private static readonly Action<ILogger, string, Exception?> LogEmailDispatchError =
		LoggerMessage.Define<string>(
			LogLevel.Warning,
			new EventId(5301, nameof(LogEmailDispatchError)),
			"Vendor recovery email dispatch failed. Exception type: {ExceptionType}. Recipient omitted.");

	public static IEndpointRouteBuilder MapVendorAccountRecovery(this IEndpointRouteBuilder endpoints)
	{
		var recovery = endpoints.MapGroup("/api/auth/recovery");
		recovery.AddEndpointFilter(async (context, next) =>
		{
			context.HttpContext.Response.Headers.CacheControl = "no-store";
			context.HttpContext.Response.Headers["Pragma"] = "no-cache";
			return await next(context);
		});

		recovery.MapGet("/capabilities", (IVendorEmailSender emailSender) => Results.Ok(new
		{
			emailProviderConfigured = emailSender.IsConfigured,
			recoveryCodeSignInSupported = true,
			passkeySupported = true,
			passwordMinLength = VendorSecurityCredentialsPolicy.MinimumPasswordLength,
			emailOtpSupported = true,
			emailOtpLifetimeMinutes = 10,
			emergencyOwnerRecoverySupported = true
		}))
		.AllowAnonymous()
		.RequireRateLimiting("vendor-auth");

		recovery.MapPost("/username", async (
			UsernameRecoveryRequest request,
			HttpContext context,
			IAntiforgery antiforgery,
			IVendorEmailSender emailSender,
			UserManager<VendorAdminUser> users,
			VendorDbContext db,
			IVendorAuditWriter auditWriter,
			ILoggerFactory loggerFactory,
			CancellationToken cancellationToken) =>
		{
			if (!await antiforgery.IsRequestValidAsync(context))
			{
				return Results.BadRequest(new { error = "Invalid anti-forgery token.", errorCode = "invalid_antiforgery" });
			}

			if (!VendorSecurityCredentialsPolicy.IsValidEmail(request.Email))
			{
				return Results.BadRequest(new { error = "نشانی ایمیل معتبر نیست.", errorCode = "invalid_email" });
			}

			if (!emailSender.IsConfigured)
			{
				return Results.Json(
					new
					{
						error = "سرویس ارسال ایمیل در این محیط پیکربندی نشده است. از مسیر بازیابی کنترل‌شده محیط عملیاتی استفاده کنید.",
						errorCode = "email_provider_unconfigured"
					},
					statusCode: StatusCodes.Status503ServiceUnavailable);
			}

			var normalizedEmail = request.Email.Trim();
			var user = await users.FindByEmailAsync(normalizedEmail);
			var targetSubjectId = user is { IsEnabled: true } ? user.Id.ToString("N") : null;

			if (db.Database.IsSqlServer())
			{
				await auditWriter.AppendAsync(
					new VendorAuditWriteRequest(
						null,
						"vendor.auth.username-recovery.requested",
						targetSubjectId is null ? null : nameof(VendorAdminUser),
						targetSubjectId,
						CurrentCorrelationId()),
					cancellationToken);
			}

			if (user is { IsEnabled: true, Email: { Length: > 0 } emailAddress, UserName: { Length: > 0 } userName })
			{
				try
				{
					await emailSender.SendUsernameReminderAsync(emailAddress, userName, cancellationToken);
				}
				catch (Exception exception)
				{
					var logger = loggerFactory.CreateLogger("VendorAccountRecovery");
					LogEmailDispatchError(logger, exception.GetType().Name, null);
				}
			}

			return Results.Ok(new { accepted = true });
		})
		.AllowAnonymous()
		.RequireRateLimiting("vendor-recovery-attempt");

		recovery.MapPost("/password/request", async (
			PasswordRecoveryInitiationRequest request,
			HttpContext context,
			IAntiforgery antiforgery,
			IVendorEmailSender emailSender,
			UserManager<VendorAdminUser> users,
			VendorDbContext db,
			IVendorAuditWriter auditWriter,
			TimeProvider timeProvider,
			ILoggerFactory loggerFactory,
			CancellationToken cancellationToken) =>
		{
			if (!await antiforgery.IsRequestValidAsync(context))
			{
				return Results.BadRequest(new { error = "Invalid anti-forgery token.", errorCode = "invalid_antiforgery" });
			}

			if (!VendorSecurityCredentialsPolicy.IsValidEmail(request.Email))
			{
				return Results.BadRequest(new { error = "نشانی ایمیل معتبر نیست.", errorCode = "invalid_email" });
			}

			if (!emailSender.IsConfigured)
			{
				return Results.Json(
					new
					{
						error = "سرویس ارسال ایمیل در این محیط پیکربندی نشده است. بازنشانی خودکار ایمیلی غیرفعال است.",
						errorCode = "email_provider_unconfigured"
					},
					statusCode: StatusCodes.Status503ServiceUnavailable);
			}

			var user = await users.FindByEmailAsync(request.Email.Trim());
			if (user is { IsEnabled: true, Email: { Length: > 0 } emailAddress })
			{
				var (rawToken, serializedChallengeJson, expiresAtUtc) =
					VendorSecurityCredentialsPolicy.CreatePasswordRecoveryChallenge(
						timeProvider,
						PasswordResetTokenLifetime);

				await using var transaction = await db.Database.BeginTransactionAsync(
					IsolationLevel.ReadCommitted,
					cancellationToken);
				await AcquireRecoveryLockAsync(db, transaction, user.Id, cancellationToken);

				var saveToken = await users.SetAuthenticationTokenAsync(
					user,
					VendorSecurityCredentialsPolicy.PasswordRecoveryLoginProvider,
					VendorSecurityCredentialsPolicy.PasswordRecoveryTokenName,
					serializedChallengeJson);
				if (!saveToken.Succeeded)
				{
					throw new InvalidOperationException("Could not persist hashed password recovery token.");
				}

				await auditWriter.AppendAsync(
					new VendorAuditWriteRequest(
						null,
						"vendor.auth.password-recovery.requested",
						nameof(VendorAdminUser),
						user.Id.ToString("N"),
						CurrentCorrelationId()),
					cancellationToken);
				await transaction.CommitAsync(cancellationToken);

				var resetUri = BuildFragmentResetUri(context.Request, user.Id, rawToken);
				try
				{
					await emailSender.SendPasswordResetLinkAsync(emailAddress, resetUri, expiresAtUtc, cancellationToken);
				}
				catch (Exception exception)
				{
					var logger = loggerFactory.CreateLogger("VendorAccountRecovery");
					LogEmailDispatchError(logger, exception.GetType().Name, null);
				}
			}
			else if (db.Database.IsSqlServer())
			{
				await auditWriter.AppendAsync(
					new VendorAuditWriteRequest(
						null,
						"vendor.auth.password-recovery.requested",
						null,
						null,
						CurrentCorrelationId()),
					cancellationToken);
			}

			return Results.Ok(new { accepted = true, expiresInMinutes = 15 });
		})
		.AllowAnonymous()
		.RequireRateLimiting("vendor-recovery-attempt");

		recovery.MapPost("/password/confirm", async (
			PasswordRecoveryConfirmationRequest request,
			HttpContext context,
			IAntiforgery antiforgery,
			UserManager<VendorAdminUser> users,
			VendorDbContext db,
			IVendorAuditWriter auditWriter,
			TimeProvider timeProvider,
			CancellationToken cancellationToken) =>
		{
			if (!await antiforgery.IsRequestValidAsync(context))
			{
				return Results.BadRequest(new { error = "Invalid anti-forgery token.", errorCode = "invalid_antiforgery" });
			}

			if (!Guid.TryParse(request.UserId, out var parsedUserId) ||
				string.IsNullOrWhiteSpace(request.Token) ||
				request.Token.Length > 256 ||
				!string.Equals(request.NewPassword, request.ConfirmPassword, StringComparison.Ordinal))
			{
				return Results.BadRequest(new { error = GenericRecoveryFailure, errorCode = "invalid_recovery_request" });
			}

			if (!db.Database.IsSqlServer())
			{
				return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
			}

			await using var transaction = await db.Database.BeginTransactionAsync(
				IsolationLevel.ReadCommitted,
				cancellationToken);
			await AcquireRecoveryLockAsync(db, transaction, parsedUserId, cancellationToken);

			var user = await users.FindByIdAsync(parsedUserId.ToString("D"));
			if (user is null || !user.IsEnabled)
			{
				await auditWriter.AppendAsync(
					new VendorAuditWriteRequest(
						null,
						"vendor.auth.password-recovery.rejected",
						null,
						null,
						CurrentCorrelationId()),
					cancellationToken);
				await transaction.CommitAsync(cancellationToken);
				return Results.BadRequest(new { error = GenericRecoveryFailure, errorCode = "invalid_or_expired_token" });
			}

			var storedChallenge = await users.GetAuthenticationTokenAsync(
				user,
				VendorSecurityCredentialsPolicy.PasswordRecoveryLoginProvider,
				VendorSecurityCredentialsPolicy.PasswordRecoveryTokenName);

			// Single-use invariant: always consume the active token slot inside the lock so a leaked
			// or guessed token cannot be replayed or brute-forced across requests.
			_ = await users.RemoveAuthenticationTokenAsync(
				user,
				VendorSecurityCredentialsPolicy.PasswordRecoveryLoginProvider,
				VendorSecurityCredentialsPolicy.PasswordRecoveryTokenName);

			var now = timeProvider.GetUtcNow().ToUniversalTime();
			if (!VendorSecurityCredentialsPolicy.VerifyPasswordRecoveryChallenge(storedChallenge, request.Token, now))
			{
				await auditWriter.AppendAsync(
					new VendorAuditWriteRequest(
						null,
						"vendor.auth.password-recovery.rejected",
						nameof(VendorAdminUser),
						user.Id.ToString("N"),
						CurrentCorrelationId()),
					cancellationToken);
				await transaction.CommitAsync(cancellationToken);
				return Results.BadRequest(new { error = GenericRecoveryFailure, errorCode = "invalid_or_expired_token" });
			}

			var policyCheck = VendorSecurityCredentialsPolicy.EvaluatePassword(
				request.NewPassword,
				user.UserName,
				user.Email);
			if (!policyCheck.IsValid)
			{
				await transaction.RollbackAsync(CancellationToken.None);
				return Results.BadRequest(new
				{
					error = "گذرواژه جدید با سیاست امنیتی سازگار نیست. لطفاً یک پیوند بازیابی جدید درخواست کنید.",
					errorCode = "password_policy_violation"
				});
			}

			foreach (var validator in users.PasswordValidators)
			{
				var validationResult = await validator.ValidateAsync(users, user, request.NewPassword);
				if (!validationResult.Succeeded)
				{
					await transaction.RollbackAsync(CancellationToken.None);
					return Results.BadRequest(new
					{
						error = "گذرواژه جدید با سیاست امنیتی سازگار نیست.",
						errorCode = "password_policy_violation"
					});
				}
			}

			if (await users.HasPasswordAsync(user))
			{
				var removeExisting = await users.RemovePasswordAsync(user);
				if (!removeExisting.Succeeded)
				{
					await transaction.RollbackAsync(CancellationToken.None);
					return Results.BadRequest(new { error = GenericRecoveryFailure, errorCode = "password_update_failed" });
				}
			}

			var addPassword = await users.AddPasswordAsync(user, request.NewPassword);
			if (!addPassword.Succeeded)
			{
				await transaction.RollbackAsync(CancellationToken.None);
				return Results.BadRequest(new { error = GenericRecoveryFailure, errorCode = "password_update_failed" });
			}

			user.MustChangePassword = false;
			user.AccessFailedCount = 0;
			user.LockoutEnd = null;
			var updateResult = await users.UpdateAsync(user);
			if (!updateResult.Succeeded)
			{
				await transaction.RollbackAsync(CancellationToken.None);
				return Results.BadRequest(new { error = GenericRecoveryFailure, errorCode = "password_update_failed" });
			}

			var stampResult = await users.UpdateSecurityStampAsync(user);
			if (!stampResult.Succeeded)
			{
				await transaction.RollbackAsync(CancellationToken.None);
				return Results.BadRequest(new { error = GenericRecoveryFailure, errorCode = "password_update_failed" });
			}

			var sessionService = context.RequestServices.GetRequiredService<VendorAdminSessionService>();
			var lockoutService = context.RequestServices.GetRequiredService<VendorAccountLockoutService>();
			await sessionService.RevokeOtherSessionsAsync(
				user.Id,
				keepSessionId: null,
				"password_recovery",
				CurrentCorrelationId(),
				cancellationToken,
				writeAudit: false);
			await lockoutService.StampRecoveryUnlockAsync(user.Id, "password_recovery", cancellationToken);

			await auditWriter.AppendAsync(
				new VendorAuditWriteRequest(
					null,
					"vendor.auth.password-recovery.completed",
					nameof(VendorAdminUser),
					user.Id.ToString("N"),
					CurrentCorrelationId()),
				cancellationToken);
			await transaction.CommitAsync(cancellationToken);

			return Results.Ok(new
			{
				reset = true,
				mfaStillRequired = user.TwoFactorEnabled
			});
		})
		.AllowAnonymous()
		.RequireRateLimiting("vendor-recovery-attempt");

		endpoints.MapPost("/api/auth/recovery-code/verify", async (
			RecoveryCodeSignInRequest request,
			HttpContext context,
			IAntiforgery antiforgery,
			UserManager<VendorAdminUser> users,
			SignInManager<VendorAdminUser> signInManager,
			VendorDbContext db,
			IVendorAuditWriter auditWriter,
			TimeProvider timeProvider,
			CancellationToken cancellationToken) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			context.Response.Headers["Pragma"] = "no-cache";

			if (!await antiforgery.IsRequestValidAsync(context))
			{
				return Results.BadRequest(new { error = "Invalid anti-forgery token." });
			}

			if (string.IsNullOrWhiteSpace(request.RecoveryCode) || request.RecoveryCode.Length > 64)
			{
				return Results.Json(new { error = GenericSecondFactorFailure }, statusCode: StatusCodes.Status401Unauthorized);
			}

			var twoFactorUser = await signInManager.GetTwoFactorAuthenticationUserAsync();
			if (twoFactorUser is null || !twoFactorUser.IsEnabled || !twoFactorUser.TwoFactorEnabled)
			{
				return Results.Json(new { error = GenericSecondFactorFailure }, statusCode: StatusCodes.Status401Unauthorized);
			}

			if (!db.Database.IsSqlServer())
			{
				return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
			}

			await using var transaction = await db.Database.BeginTransactionAsync(
				IsolationLevel.ReadCommitted,
				cancellationToken);
			await AcquireRecoveryLockAsync(db, transaction, twoFactorUser.Id, cancellationToken);

			var user = await users.FindByIdAsync(twoFactorUser.Id.ToString("D"));
			if (user is null || !user.IsEnabled || !user.TwoFactorEnabled)
			{
				await transaction.RollbackAsync(CancellationToken.None);
				return Results.Json(new { error = GenericSecondFactorFailure }, statusCode: StatusCodes.Status401Unauthorized);
			}

			if (await users.IsLockedOutAsync(user))
			{
				await transaction.RollbackAsync(CancellationToken.None);
				return Results.Json(
					new
					{
						error = "به دلیل تلاش‌های ناموفق متوالی، ورود به این حساب موقتاً مسدود شده است.",
						errorCode = "account_locked"
					},
					statusCode: StatusCodes.Status423Locked);
			}

			var storedHashesJson = await users.GetAuthenticationTokenAsync(
				user,
				VendorSecurityCredentialsPolicy.RecoveryCodeLoginProvider,
				VendorSecurityCredentialsPolicy.ActiveRecoveryCodesTokenName);
			var storedHashes = VendorSecurityCredentialsPolicy.ParseRecoveryCodeHashes(storedHashesJson);

			var consumedHashedSet = VendorSecurityCredentialsPolicy.TryConsumeRecoveryCodeHash(
				storedHashes,
				request.RecoveryCode,
				out var remainingHashes);

			var remainingCount = remainingHashes.Length;
			if (consumedHashedSet)
			{
				var saveRemaining = await users.SetAuthenticationTokenAsync(
					user,
					VendorSecurityCredentialsPolicy.RecoveryCodeLoginProvider,
					VendorSecurityCredentialsPolicy.ActiveRecoveryCodesTokenName,
					JsonSerializer.Serialize(remainingHashes));
				if (!saveRemaining.Succeeded)
				{
					await transaction.RollbackAsync(CancellationToken.None);
					return Results.Json(new { error = GenericSecondFactorFailure }, statusCode: StatusCodes.Status401Unauthorized);
				}
			}
			else
			{
				var nativeResult = await users.RedeemTwoFactorRecoveryCodeAsync(
					user,
					request.RecoveryCode.Trim());
				if (!nativeResult.Succeeded)
				{
					await auditWriter.AppendAsync(
						new VendorAuditWriteRequest(
							null,
							"vendor.auth.mfa-recovery.rejected",
							nameof(VendorAdminUser),
							user.Id.ToString("N"),
							CurrentCorrelationId()),
						cancellationToken);
					await transaction.CommitAsync(cancellationToken);
					return Results.Json(new { error = GenericSecondFactorFailure }, statusCode: StatusCodes.Status401Unauthorized);
				}

				remainingCount = await users.CountRecoveryCodesAsync(user);
			}

			user.LastSuccessfulSignInAtUtc = timeProvider.GetUtcNow().ToUniversalTime();
			_ = await users.UpdateAsync(user);

			await auditWriter.AppendAsync(
				new VendorAuditWriteRequest(
					user.Id,
					"vendor.auth.mfa-recovery.completed",
					nameof(VendorAdminUser),
					user.Id.ToString("N"),
					CurrentCorrelationId()),
				cancellationToken);
			if (users.SupportsUserLockout && user.AccessFailedCount > 0)
			{
				_ = await users.ResetAccessFailedCountAsync(user);
			}
			await transaction.CommitAsync(cancellationToken);

			var sessionService = context.RequestServices.GetRequiredService<VendorAdminSessionService>();
			var session = await sessionService.IssueSessionAsync(user.Id, RecoveryCodeAmr, context, cancellationToken);

			await context.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);
			await signInManager.SignInWithClaimsAsync(
				user,
				isPersistent: false,
				additionalClaims:
				[
					new Claim("amr", RecoveryCodeAmr),
					new Claim(VendorSessionPolicy.SessionIdClaimType, session.Id.ToString("D"))
				]);

			return Results.Ok(new
			{
				authenticated = true,
				remainingRecoveryCodes = remainingCount
			});
		})
		.AllowAnonymous()
		.RequireRateLimiting("vendor-auth-attempt");

		endpoints.MapPost("/api/auth/recovery-codes/regenerate", async (
			HttpContext context,
			IAntiforgery antiforgery,
			UserManager<VendorAdminUser> users,
			VendorDbContext db,
			IVendorAuditWriter auditWriter,
			CancellationToken cancellationToken) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			context.Response.Headers["Pragma"] = "no-cache";

			if (!await antiforgery.IsRequestValidAsync(context))
			{
				return Results.BadRequest(new { error = "Invalid anti-forgery token." });
			}

			var user = await users.GetUserAsync(context.User);
			if (user is null || !user.IsEnabled || !user.TwoFactorEnabled)
			{
				return Results.Conflict(new { error = "تولید کدهای بازیابی نیازمند فعال بودن MFA روی حساب مدیر است." });
			}

			if (!db.Database.IsSqlServer())
			{
				return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
			}

			await using var transaction = await db.Database.BeginTransactionAsync(
				IsolationLevel.ReadCommitted,
				cancellationToken);
			await AcquireRecoveryLockAsync(db, transaction, user.Id, cancellationToken);

			var (plaintextCodes, hashesJson) = VendorSecurityCredentialsPolicy.GenerateRecoveryCodes();
			var storeResult = await users.SetAuthenticationTokenAsync(
				user,
				VendorSecurityCredentialsPolicy.RecoveryCodeLoginProvider,
				VendorSecurityCredentialsPolicy.ActiveRecoveryCodesTokenName,
				hashesJson);
			if (!storeResult.Succeeded)
			{
				await transaction.RollbackAsync(CancellationToken.None);
				return Results.Problem(detail: "Could not persist regenerated MFA recovery codes.");
			}

			await auditWriter.AppendAsync(
				new VendorAuditWriteRequest(
					user.Id,
					"vendor.auth.recovery-codes.regenerated",
					nameof(VendorAdminUser),
					user.Id.ToString("N"),
					CurrentCorrelationId()),
				cancellationToken);
			await transaction.CommitAsync(cancellationToken);

			return Results.Ok(new
			{
				recoveryCodes = plaintextCodes,
				count = plaintextCodes.Length
			});
		})
		.RequireAuthorization()
		.RequireRateLimiting("vendor-password-change");

		return endpoints;
	}

	private static Uri BuildFragmentResetUri(HttpRequest request, Guid userId, string rawToken)
	{
		var scheme = string.IsNullOrWhiteSpace(request.Scheme) ? "https" : request.Scheme;
		var host = request.Host.HasValue ? request.Host.Value : "localhost";
		var fragment = $"#recovery=reset&uid={userId:N}&token={Uri.EscapeDataString(rawToken)}";
		return new Uri($"{scheme}://{host}/{fragment}");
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
			throw new TimeoutException("Could not acquire Vendor account recovery lock.");
		}
	}

	private static string CurrentCorrelationId() =>
		Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");

	public sealed record UsernameRecoveryRequest(string Email);
	public sealed record PasswordRecoveryInitiationRequest(string Email);
	public sealed record PasswordRecoveryConfirmationRequest(
		string UserId,
		string Token,
		string NewPassword,
		string ConfirmPassword);
	public sealed record RecoveryCodeSignInRequest(string RecoveryCode);
}
