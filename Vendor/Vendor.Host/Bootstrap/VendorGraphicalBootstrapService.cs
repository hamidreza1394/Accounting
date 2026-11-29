using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Faranou.Vendor.Host.Authentication;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Faranou.Vendor.Host.Bootstrap;

public sealed class VendorGraphicalBootstrapService(
	VendorDbContext db,
	UserManager<VendorAdminUser> users,
	RoleManager<IdentityRole<Guid>> roles,
	IVendorAuditWriter auditWriter,
	IDataProtectionProvider dataProtectionProvider,
	IConfiguration configuration,
	IHostEnvironment environment,
	IVendorEmailSender emailSender,
	TimeProvider timeProvider,
	ILogger<VendorGraphicalBootstrapService> logger)
{
	public const string BootstrapCookieName = "__Host-Faranou.Vendor.Bootstrap";
	private const string ProtectorPurpose = "Faranou.Vendor.Bootstrap.Session.v1";
	private const string ApplicationLockResource = "FaranouVendorBootstrap";
	private const int ApplicationLockTimeoutMilliseconds = 10_000;
	private const string TotpIssuer = "Faranou Vendor";
	private static readonly TimeSpan PendingReservationLifetime = TimeSpan.FromMinutes(15);

	private static readonly Action<ILogger, string, Exception?> LogBootstrapException =
		LoggerMessage.Define<string>(
			LogLevel.Error,
			new EventId(5201, nameof(LogBootstrapException)),
			"Graphical Vendor bootstrap failed. Exception type: {ExceptionType}. Sensitive details omitted.");

	private static readonly Action<ILogger, string, Exception?> LogAuditUnavailable =
		LoggerMessage.Define<string>(
			LogLevel.Warning,
			new EventId(5202, nameof(LogAuditUnavailable)),
			"Could not persist Vendor bootstrap audit event. Exception type: {ExceptionType}.");

	private readonly IDataProtector _protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);

	public sealed record BootstrapStatusResponse(
		bool RequiresBootstrap,
		bool CanBootstrap,
		bool RequiresOperatorSecret,
		string DeploymentPosture,
		bool EmailProviderConfigured,
		BootstrapPasswordPolicyDto PasswordPolicy);

	public sealed record BootstrapPasswordPolicyDto(
		int MinLength,
		bool RequireUppercase,
		bool RequireLowercase,
		bool RequireDigit,
		bool RequireNonAlphanumeric,
		int RequiredUniqueChars);

	public sealed record UserNameCheckResponse(
		bool Valid,
		bool Available,
		string NormalizedUserName,
		string SuggestedUserName,
		string? ReasonCode);

	public sealed record BootstrapAccountSetupRequest(
		string FullName,
		string UserName,
		string Email,
		string Password,
		string ConfirmPassword,
		string? OperatorSecret = null);

	public sealed record BootstrapAccountSetupResult(
		string UserName,
		string FullName,
		string Email,
		string SharedKey,
		string AuthenticatorUri,
		IReadOnlyList<string> RecoveryCodes,
		bool EmailVerificationSupported,
		string SealedBootstrapCookie);

	public sealed record BootstrapVerifyMfaRequest(
		string Code,
		bool RecoveryCodesSaved);

	public sealed record BootstrapVerifyMfaResult(
		bool MfaVerified,
		string SealedBootstrapCookie);

	public sealed record BootstrapProvisioningStageDto(
		string Key,
		string Status,
		DateTimeOffset CompletedAtUtc);

	public sealed record BootstrapCompletionResult(
		VendorAdminUser ActivatedUser,
		string FullName,
		int RecoveryCodesRemaining,
		IReadOnlyList<BootstrapProvisioningStageDto> Stages);

	public sealed record BootstrapOperationOutcome<T>(
		bool Succeeded,
		int StatusCode,
		string? ErrorCode,
		string? ErrorMessage,
		T? Value);

	private sealed record SealedBootstrapSession(
		Guid PendingUserId,
		string SecurityStamp,
		bool MfaVerified,
		DateTimeOffset IssuedAtUtc,
		DateTimeOffset ExpiresAtUtc);

	public async Task<BootstrapStatusResponse> GetStatusAsync(
		bool isLoopbackRequest,
		CancellationToken cancellationToken = default)
	{
		var hasEnabledAdmin = await db.Users
			.AsNoTracking()
			.AnyAsync(candidate => candidate.IsEnabled, cancellationToken);

		var policy = new BootstrapPasswordPolicyDto(
			VendorSecurityCredentialsPolicy.MinimumPasswordLength,
			RequireUppercase: true,
			RequireLowercase: true,
			RequireDigit: true,
			RequireNonAlphanumeric: true,
			RequiredUniqueChars: 4);

		if (hasEnabledAdmin)
		{
			return new BootstrapStatusResponse(
				RequiresBootstrap: false,
				CanBootstrap: false,
				RequiresOperatorSecret: false,
				DeploymentPosture: "bootstrapped",
				EmailProviderConfigured: emailSender.IsConfigured,
				PasswordPolicy: policy);
		}

		var access = EvaluateOperatorGate(isLoopbackRequest);
		return new BootstrapStatusResponse(
			RequiresBootstrap: true,
			CanBootstrap: access.CanBootstrap,
			RequiresOperatorSecret: access.RequiresOperatorSecret,
			DeploymentPosture: access.Posture,
			EmailProviderConfigured: emailSender.IsConfigured,
			PasswordPolicy: policy);
	}

	public async Task<BootstrapOperationOutcome<UserNameCheckResponse>> CheckUserNameAsync(
		string? userName,
		string? fullName,
		string? email,
		string? currentBootstrapCookie,
		bool isLoopbackRequest,
		CancellationToken cancellationToken = default)
	{
		var hasEnabledAdmin = await db.Users
			.AsNoTracking()
			.AnyAsync(candidate => candidate.IsEnabled, cancellationToken);
		if (hasEnabledAdmin)
		{
			return Fail<UserNameCheckResponse>(
				StatusCodes.Status409Conflict,
				"already_bootstrapped",
				"مدیر مرکزی پیش‌تر ایجاد شده است و راه‌اندازی اولیه غیرفعال است.");
		}

		var gate = EvaluateOperatorGate(isLoopbackRequest);
		if (!gate.CanBootstrap)
		{
			return Fail<UserNameCheckResponse>(
				StatusCodes.Status403Forbidden,
				"operator_secret_missing",
				"راه‌اندازی گرافیکی در این محیط نیازمند پیکربندی راز اپراتوری سرور است.");
		}

		var suggestion = VendorSecurityCredentialsPolicy.SuggestUserName(fullName, email);
		var target = string.IsNullOrWhiteSpace(userName) ? suggestion : userName;
		var validation = VendorSecurityCredentialsPolicy.ValidateUserName(target);
		if (!validation.IsValid)
		{
			return Ok(new UserNameCheckResponse(
				Valid: false,
				Available: false,
				NormalizedUserName: validation.NormalizedValue,
				SuggestedUserName: suggestion,
				ReasonCode: validation.ErrorCode));
		}

		var unsealed = TryUnsealCookie(currentBootstrapCookie);
		var existing = await users.FindByNameAsync(validation.NormalizedValue);
		var isAvailable = existing is null ||
			(!existing.IsEnabled &&
			 ((unsealed is not null && existing.Id == unsealed.PendingUserId) ||
			  IsExpiredPendingAccount(existing)));

		return Ok(new UserNameCheckResponse(
			Valid: true,
			Available: isAvailable,
			NormalizedUserName: validation.NormalizedValue,
			SuggestedUserName: suggestion,
			ReasonCode: isAvailable ? null : "already_taken"));
	}

	public async Task<BootstrapOperationOutcome<BootstrapAccountSetupResult>> StartAccountSetupAsync(
		BootstrapAccountSetupRequest request,
		string? currentBootstrapCookie,
		bool isLoopbackRequest,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);

		if (!db.Database.IsSqlServer())
		{
			return Fail<BootstrapAccountSetupResult>(
				StatusCodes.Status503ServiceUnavailable,
				"unsupported_database",
				"راه‌اندازی امن مدیر مرکزی فقط روی SQL Server پشتیبانی می‌شود.");
		}

		var gate = EvaluateOperatorGate(isLoopbackRequest);
		if (!gate.CanBootstrap)
		{
			await TryAppendAuditOutsideTransactionAsync("vendor.bootstrap.secret-missing", null, cancellationToken);
			return Fail<BootstrapAccountSetupResult>(
				StatusCodes.Status403Forbidden,
				"operator_secret_missing",
				"در محیط غیرمحلی یا Production، متغیر امنیتی FARANO_VENDOR_Bootstrap__Secret باید پیش از راه‌اندازی تنظیم شود.");
		}

		if (gate.RequiresOperatorSecret &&
			!VendorBootstrapCommand.MatchesSecret(gate.ExpectedSecret, request.OperatorSecret))
		{
			await TryAppendAuditOutsideTransactionAsync("vendor.bootstrap.secret-rejected", null, cancellationToken);
			return Fail<BootstrapAccountSetupResult>(
				StatusCodes.Status403Forbidden,
				"invalid_operator_secret",
				"راز راه‌اندازی اپراتور معتبر نیست. هیچ حسابی ایجاد نشد.");
		}

		var fullName = request.FullName?.Trim() ?? string.Empty;
		var email = request.Email?.Trim() ?? string.Empty;
		var userNameValidation = VendorSecurityCredentialsPolicy.ValidateUserName(request.UserName);
		var passwordValidation = VendorSecurityCredentialsPolicy.EvaluatePassword(
			request.Password,
			userNameValidation.NormalizedValue,
			email);

		if (!VendorSecurityCredentialsPolicy.IsValidFullName(fullName) ||
			!userNameValidation.IsValid ||
			!VendorSecurityCredentialsPolicy.IsValidEmail(email) ||
			!passwordValidation.IsValid ||
			!string.Equals(request.Password, request.ConfirmPassword, StringComparison.Ordinal))
		{
			await TryAppendAuditOutsideTransactionAsync("vendor.bootstrap.input-rejected", null, cancellationToken);
			return Fail<BootstrapAccountSetupResult>(
				StatusCodes.Status400BadRequest,
				"invalid_bootstrap_input",
				"اطلاعات واردشده با سیاست امنیتی نام کاربری، ایمیل یا گذرواژه هم‌خوانی ندارد.");
		}

		try
		{
			await using var transaction = await db.Database.BeginTransactionAsync(
				IsolationLevel.ReadCommitted,
				cancellationToken);
			await AcquireApplicationLockAsync(transaction, cancellationToken);

			var existingUsers = await users.Users
				.OrderBy(candidate => candidate.CreatedAtUtc)
				.Take(2)
				.ToListAsync(cancellationToken);

			if (existingUsers.Any(candidate => candidate.IsEnabled))
			{
				await auditWriter.AppendAsync(
					new VendorAuditWriteRequest(null, "vendor.bootstrap.rejected", null, null, CurrentCorrelationId()),
					cancellationToken);
				await transaction.CommitAsync(cancellationToken);
				return Fail<BootstrapAccountSetupResult>(
					StatusCodes.Status409Conflict,
					"already_bootstrapped",
					"مدیر مرکزی پیش‌تر ایجاد و فعال شده است؛ مسیر راه‌اندازی اولیه به صورت دائمی بسته است.");
			}

			var now = timeProvider.GetUtcNow().ToUniversalTime();
			var unsealedCookie = TryUnsealCookie(currentBootstrapCookie);
			VendorAdminUser user;

			if (existingUsers.Count == 1)
			{
				var pending = existingUsers[0];
				var ownedBySameSession = unsealedCookie is not null &&
					unsealedCookie.PendingUserId == pending.Id &&
					string.Equals(unsealedCookie.SecurityStamp, pending.SecurityStamp, StringComparison.Ordinal);

				if (!ownedBySameSession && !IsExpiredPendingAccount(pending))
				{
					await auditWriter.AppendAsync(
						new VendorAuditWriteRequest(null, "vendor.bootstrap.rejected", null, null, CurrentCorrelationId()),
						cancellationToken);
					await transaction.CommitAsync(cancellationToken);
					return Fail<BootstrapAccountSetupResult>(
						StatusCodes.Status409Conflict,
						"bootstrap_in_progress",
						"یک فرآیند راه‌اندازی اولیه هم‌زمان در حال انجام است. چند دقیقه صبر کنید یا در همان نشست ادامه دهید.");
				}

				var deletePending = await users.DeleteAsync(pending);
				if (!deletePending.Succeeded)
				{
					throw new InvalidOperationException("Could not replace unenabled pending bootstrap administrator.");
				}
			}
			else if (existingUsers.Count > 1)
			{
				await auditWriter.AppendAsync(
					new VendorAuditWriteRequest(null, "vendor.bootstrap.rejected", null, null, CurrentCorrelationId()),
					cancellationToken);
				await transaction.CommitAsync(cancellationToken);
				return Fail<BootstrapAccountSetupResult>(
					StatusCodes.Status409Conflict,
					"unexpected_identity_state",
					"وضعیت جدول مدیران برای راه‌اندازی اولیه مجاز نیست.");
			}

			user = new VendorAdminUser
			{
				UserName = userNameValidation.NormalizedValue,
				Email = email,
				EmailConfirmed = false,
				IsEnabled = false,
				TwoFactorEnabled = false,
				MustChangePassword = false,
				CreatedAtUtc = now
			};

			var createResult = await users.CreateAsync(user, request.Password);
			if (!createResult.Succeeded)
			{
				await auditWriter.AppendAsync(
					new VendorAuditWriteRequest(null, "vendor.bootstrap.account-create-rejected", null, null, CurrentCorrelationId()),
					cancellationToken);
				await transaction.CommitAsync(cancellationToken);
				return Fail<BootstrapAccountSetupResult>(
					StatusCodes.Status400BadRequest,
					"account_create_rejected",
					"ایجاد حساب اولیه پذیرفته نشد؛ یکتایی نام کاربری/ایمیل و پیچیدگی گذرواژه را بررسی کنید.");
			}

			var addFullName = await users.AddClaimAsync(
				user,
				new Claim(VendorSecurityCredentialsPolicy.FullNameClaimType, fullName));
			if (!addFullName.Succeeded)
			{
				throw new InvalidOperationException("Could not persist administrator display name claim.");
			}

			var resetKey = await users.ResetAuthenticatorKeyAsync(user);
			if (!resetKey.Succeeded)
			{
				throw new InvalidOperationException("Could not initialize TOTP authenticator key.");
			}

			var authenticatorKey = await users.GetAuthenticatorKeyAsync(user);
			if (string.IsNullOrWhiteSpace(authenticatorKey))
			{
				throw new InvalidOperationException("Authenticator key was empty after initialization.");
			}

			var (plaintextRecoveryCodes, recoveryHashesJson) =
				VendorSecurityCredentialsPolicy.GenerateRecoveryCodes();
			var storePendingCodes = await users.SetAuthenticationTokenAsync(
				user,
				VendorSecurityCredentialsPolicy.RecoveryCodeLoginProvider,
				VendorSecurityCredentialsPolicy.PendingRecoveryCodesTokenName,
				recoveryHashesJson);
			if (!storePendingCodes.Succeeded)
			{
				throw new InvalidOperationException("Could not store hashed MFA recovery codes.");
			}

			var securityStamp = await users.GetSecurityStampAsync(user);
			var sealedCookie = SealCookie(new SealedBootstrapSession(
				user.Id,
				securityStamp,
				MfaVerified: false,
				IssuedAtUtc: now,
				ExpiresAtUtc: now.Add(PendingReservationLifetime)));

			await auditWriter.AppendAsync(
				new VendorAuditWriteRequest(
					null,
					"vendor.bootstrap.pending-created",
					nameof(VendorAdminUser),
					user.Id.ToString("N"),
					CurrentCorrelationId()),
				cancellationToken);

			await transaction.CommitAsync(cancellationToken);

			var label = Uri.EscapeDataString(email);
			var issuer = Uri.EscapeDataString(TotpIssuer);
			var authenticatorUri =
				$"otpauth://totp/{issuer}:{label}?secret={UrlEncoder.Default.Encode(authenticatorKey)}&issuer={issuer}&digits=6&period=30";

			return Ok(new BootstrapAccountSetupResult(
				user.UserName!,
				fullName,
				email,
				FormatSharedKeyForDisplay(authenticatorKey),
				authenticatorUri,
				plaintextRecoveryCodes,
				EmailVerificationSupported: emailSender.IsConfigured,
				sealedCookie));
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception exception)
		{
			LogBootstrapException(logger, exception.GetType().Name, null);
			await TryAppendAuditOutsideTransactionAsync("vendor.bootstrap.failed", null, CancellationToken.None);
			return Fail<BootstrapAccountSetupResult>(
				StatusCodes.Status500InternalServerError,
				"bootstrap_internal_error",
				"خطای داخلی در آماده‌سازی حساب مدیر مرکزی رخ داد. هیچ حسابی فعال نشده است.");
		}
	}

	public async Task<BootstrapOperationOutcome<BootstrapVerifyMfaResult>> VerifyMfaEnrollmentAsync(
		BootstrapVerifyMfaRequest request,
		string? currentBootstrapCookie,
		bool isLoopbackRequest,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);

		if (!db.Database.IsSqlServer())
		{
			return Fail<BootstrapVerifyMfaResult>(
				StatusCodes.Status503ServiceUnavailable,
				"unsupported_database",
				"راه‌اندازی امن مدیر مرکزی فقط روی SQL Server پشتیبانی می‌شود.");
		}

		var gate = EvaluateOperatorGate(isLoopbackRequest);
		if (!gate.CanBootstrap)
		{
			return Fail<BootstrapVerifyMfaResult>(
				StatusCodes.Status403Forbidden,
				"operator_secret_missing",
				"وضعیت امنیتی محیط اجازه ادامه راه‌اندازی را نمی‌دهد.");
		}

		var session = TryUnsealCookie(currentBootstrapCookie);
		if (session is null)
		{
			return Fail<BootstrapVerifyMfaResult>(
				StatusCodes.Status403Forbidden,
				"bootstrap_session_expired",
				"نشست راه‌اندازی اولیه منقضی شده یا معتبر نیست. لطفاً از مرحله اول دوباره آغاز کنید.");
		}

		var normalizedCode = NormalizeSixDigitCode(request.Code);
		if (normalizedCode.Length != 6)
		{
			return Fail<BootstrapVerifyMfaResult>(
				StatusCodes.Status400BadRequest,
				"invalid_totp_format",
				"کد شش‌رقمی برنامه احراز هویت را به صورت عددی وارد کنید.");
		}

		if (!request.RecoveryCodesSaved)
		{
			return Fail<BootstrapVerifyMfaResult>(
				StatusCodes.Status400BadRequest,
				"recovery_codes_not_confirmed",
				"پیش از ادامه، ذخیره‌سازی امن کدهای بازیابی را تأیید کنید.");
		}

		try
		{
			await using var transaction = await db.Database.BeginTransactionAsync(
				IsolationLevel.ReadCommitted,
				cancellationToken);
			await AcquireApplicationLockAsync(transaction, cancellationToken);

			if (await db.Users.AsNoTracking().AnyAsync(candidate => candidate.IsEnabled, cancellationToken))
			{
				await auditWriter.AppendAsync(
					new VendorAuditWriteRequest(null, "vendor.bootstrap.rejected", null, null, CurrentCorrelationId()),
					cancellationToken);
				await transaction.CommitAsync(cancellationToken);
				return Fail<BootstrapVerifyMfaResult>(
					StatusCodes.Status409Conflict,
					"already_bootstrapped",
					"مدیر مرکزی پیش‌تر ایجاد شده است.");
			}

			var user = await users.FindByIdAsync(session.PendingUserId.ToString("D"));
			if (user is null ||
				user.IsEnabled ||
				user.TwoFactorEnabled ||
				!string.Equals(user.SecurityStamp, session.SecurityStamp, StringComparison.Ordinal))
			{
				await auditWriter.AppendAsync(
					new VendorAuditWriteRequest(null, "vendor.bootstrap.rejected", null, null, CurrentCorrelationId()),
					cancellationToken);
				await transaction.CommitAsync(cancellationToken);
				return Fail<BootstrapVerifyMfaResult>(
					StatusCodes.Status409Conflict,
					"pending_state_changed",
					"وضعیت حساب در حال راه‌اندازی تغییر کرده است؛ لطفاً از ابتدا تلاش کنید.");
			}

			var validTotp = await users.VerifyTwoFactorTokenAsync(
				user,
				users.Options.Tokens.AuthenticatorTokenProvider,
				normalizedCode);
			if (!validTotp)
			{
				await auditWriter.AppendAsync(
					new VendorAuditWriteRequest(
						null,
						"vendor.bootstrap.totp-rejected",
						nameof(VendorAdminUser),
						user.Id.ToString("N"),
						CurrentCorrelationId()),
					cancellationToken);
				await transaction.CommitAsync(cancellationToken);
				return Fail<BootstrapVerifyMfaResult>(
					StatusCodes.Status400BadRequest,
					"invalid_totp_code",
					"کد یک‌بارمصرف نامعتبر است یا زمان آن گذشته است. کد جدید برنامه Authenticator را وارد کنید.");
			}

			var pendingHashes = await users.GetAuthenticationTokenAsync(
				user,
				VendorSecurityCredentialsPolicy.RecoveryCodeLoginProvider,
				VendorSecurityCredentialsPolicy.PendingRecoveryCodesTokenName);
			if (VendorSecurityCredentialsPolicy.ParseRecoveryCodeHashes(pendingHashes).Length == 0)
			{
				throw new InvalidOperationException("Pending recovery code hashes were missing during MFA verification.");
			}

			var promoteCodes = await users.SetAuthenticationTokenAsync(
				user,
				VendorSecurityCredentialsPolicy.RecoveryCodeLoginProvider,
				VendorSecurityCredentialsPolicy.ActiveRecoveryCodesTokenName,
				pendingHashes!);
			if (!promoteCodes.Succeeded)
			{
				throw new InvalidOperationException("Could not activate hashed MFA recovery codes.");
			}

			_ = await users.RemoveAuthenticationTokenAsync(
				user,
				VendorSecurityCredentialsPolicy.RecoveryCodeLoginProvider,
				VendorSecurityCredentialsPolicy.PendingRecoveryCodesTokenName);

			var now = timeProvider.GetUtcNow().ToUniversalTime();
			var updatedCookie = SealCookie(new SealedBootstrapSession(
				user.Id,
				user.SecurityStamp ?? string.Empty,
				MfaVerified: true,
				IssuedAtUtc: session.IssuedAtUtc,
				ExpiresAtUtc: now.AddMinutes(10)));

			await auditWriter.AppendAsync(
				new VendorAuditWriteRequest(
					null,
					"vendor.bootstrap.mfa-verified",
					nameof(VendorAdminUser),
					user.Id.ToString("N"),
					CurrentCorrelationId()),
				cancellationToken);

			await transaction.CommitAsync(cancellationToken);

			return Ok(new BootstrapVerifyMfaResult(true, updatedCookie));
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception exception)
		{
			LogBootstrapException(logger, exception.GetType().Name, null);
			await TryAppendAuditOutsideTransactionAsync("vendor.bootstrap.failed", null, CancellationToken.None);
			return Fail<BootstrapVerifyMfaResult>(
				StatusCodes.Status500InternalServerError,
				"bootstrap_internal_error",
				"خطای داخلی هنگام تأیید تنظیمات امنیتی رخ داد.");
		}
	}

	public async Task<BootstrapOperationOutcome<BootstrapCompletionResult>> CompleteBootstrapAsync(
		string? currentBootstrapCookie,
		bool isLoopbackRequest,
		CancellationToken cancellationToken = default)
	{
		if (!db.Database.IsSqlServer())
		{
			return Fail<BootstrapCompletionResult>(
				StatusCodes.Status503ServiceUnavailable,
				"unsupported_database",
				"راه‌اندازی امن مدیر مرکزی فقط روی SQL Server پشتیبانی می‌شود.");
		}

		var gate = EvaluateOperatorGate(isLoopbackRequest);
		if (!gate.CanBootstrap)
		{
			return Fail<BootstrapCompletionResult>(
				StatusCodes.Status403Forbidden,
				"operator_secret_missing",
				"وضعیت امنیتی محیط اجازه تکمیل راه‌اندازی را نمی‌دهد.");
		}

		var session = TryUnsealCookie(currentBootstrapCookie);
		if (session is null || !session.MfaVerified)
		{
			return Fail<BootstrapCompletionResult>(
				StatusCodes.Status403Forbidden,
				"mfa_verification_required",
				"تأیید احراز هویت دومرحله‌ای تکمیل نشده یا نشست راه‌اندازی منقضی شده است.");
		}

		try
		{
			await using var transaction = await db.Database.BeginTransactionAsync(
				IsolationLevel.ReadCommitted,
				cancellationToken);
			await AcquireApplicationLockAsync(transaction, cancellationToken);

			var stages = new List<BootstrapProvisioningStageDto>(4);

			var allUsers = await users.Users
				.OrderBy(candidate => candidate.Id)
				.Take(2)
				.ToListAsync(cancellationToken);

			if (allUsers.Any(candidate => candidate.IsEnabled))
			{
				await auditWriter.AppendAsync(
					new VendorAuditWriteRequest(null, "vendor.bootstrap.rejected", null, null, CurrentCorrelationId()),
					cancellationToken);
				await transaction.CommitAsync(cancellationToken);
				return Fail<BootstrapCompletionResult>(
					StatusCodes.Status409Conflict,
					"already_bootstrapped",
					"مدیر مرکزی پیش‌تر ایجاد شده است و امکان تکمیل مجدد وجود ندارد.");
			}

			var user = await users.FindByIdAsync(session.PendingUserId.ToString("D"));
			if (user is null ||
				allUsers.Count != 1 ||
				allUsers[0].Id != user.Id ||
				user.IsEnabled ||
				user.TwoFactorEnabled ||
				!string.Equals(user.SecurityStamp, session.SecurityStamp, StringComparison.Ordinal))
			{
				await auditWriter.AppendAsync(
					new VendorAuditWriteRequest(null, "vendor.bootstrap.rejected", null, null, CurrentCorrelationId()),
					cancellationToken);
				await transaction.CommitAsync(cancellationToken);
				return Fail<BootstrapCompletionResult>(
					StatusCodes.Status409Conflict,
					"pending_state_changed",
					"وضعیت حساب اولیه تغییر کرده است؛ هیچ حسابی فعال نشد.");
			}

			stages.Add(new BootstrapProvisioningStageDto(
				"validate_input",
				"completed",
				timeProvider.GetUtcNow().ToUniversalTime()));

			var authenticatorKey = await users.GetAuthenticatorKeyAsync(user);
			var activeRecoveryHashesJson = await users.GetAuthenticationTokenAsync(
				user,
				VendorSecurityCredentialsPolicy.RecoveryCodeLoginProvider,
				VendorSecurityCredentialsPolicy.ActiveRecoveryCodesTokenName);
			var activeRecoveryHashes = VendorSecurityCredentialsPolicy.ParseRecoveryCodeHashes(activeRecoveryHashesJson);
			if (string.IsNullOrWhiteSpace(authenticatorKey) || activeRecoveryHashes.Length == 0)
			{
				throw new InvalidOperationException("Verified MFA material was missing prior to bootstrap completion.");
			}

			var superAdminRole = await roles.FindByNameAsync("Vendor.SuperAdmin");
			if (superAdminRole is null)
			{
				superAdminRole = new IdentityRole<Guid>
				{
					Id = Guid.NewGuid(),
					Name = "Vendor.SuperAdmin"
				};
				var createRole = await roles.CreateAsync(superAdminRole);
				if (!createRole.Succeeded)
				{
					throw new InvalidOperationException("Could not create Vendor.SuperAdmin role.");
				}
			}

			var existingClaims = await roles.GetClaimsAsync(superAdminRole);
			foreach (var permission in VendorPermissionCatalog.All)
			{
				var alreadyAssigned = existingClaims.Any(claim =>
					claim.Type == VendorPermissionCatalog.ClaimType &&
					string.Equals(claim.Value, permission, StringComparison.Ordinal));
				if (!alreadyAssigned)
				{
					var addClaim = await roles.AddClaimAsync(
						superAdminRole,
						new Claim(VendorPermissionCatalog.ClaimType, permission));
					if (!addClaim.Succeeded)
					{
						throw new InvalidOperationException("Could not assign SuperAdmin permission claim.");
					}
				}
			}

			if (!await users.IsInRoleAsync(user, superAdminRole.Name!))
			{
				var addToRole = await users.AddToRoleAsync(user, superAdminRole.Name!);
				if (!addToRole.Succeeded)
				{
					throw new InvalidOperationException("Could not assign Vendor.SuperAdmin role to central admin.");
				}
			}

			stages.Add(new BootstrapProvisioningStageDto(
				"create_admin",
				"completed",
				timeProvider.GetUtcNow().ToUniversalTime()));

			var enableTwoFactor = await users.SetTwoFactorEnabledAsync(user, true);
			if (!enableTwoFactor.Succeeded)
			{
				throw new InvalidOperationException("Could not enable two-factor authentication on central admin.");
			}

			stages.Add(new BootstrapProvisioningStageDto(
				"register_security",
				"completed",
				timeProvider.GetUtcNow().ToUniversalTime()));

			var completedAt = timeProvider.GetUtcNow().ToUniversalTime();
			user.IsEnabled = true;
			user.MustChangePassword = false;
			user.LastSuccessfulSignInAtUtc = completedAt;
			var activateResult = await users.UpdateAsync(user);
			if (!activateResult.Succeeded)
			{
				throw new InvalidOperationException("Could not activate verified central administrator.");
			}

			var claims = await users.GetClaimsAsync(user);
			var fullName = claims
				.FirstOrDefault(claim => claim.Type == VendorSecurityCredentialsPolicy.FullNameClaimType)
				?.Value ?? user.UserName ?? string.Empty;

			await auditWriter.AppendAsync(
				new VendorAuditWriteRequest(
					null,
					"vendor.bootstrap.superadmin-role-assigned",
					nameof(VendorAdminUser),
					user.Id.ToString("N"),
					CurrentCorrelationId()),
				cancellationToken);

			await auditWriter.AppendAsync(
				new VendorAuditWriteRequest(
					null,
					"vendor.bootstrap.completed",
					nameof(VendorAdminUser),
					user.Id.ToString("N"),
					CurrentCorrelationId()),
				cancellationToken);

			stages.Add(new BootstrapProvisioningStageDto(
				"finalize_bootstrap",
				"completed",
				completedAt));

			await transaction.CommitAsync(cancellationToken);

			return Ok(new BootstrapCompletionResult(
				user,
				fullName,
				activeRecoveryHashes.Length,
				stages));
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception exception)
		{
			LogBootstrapException(logger, exception.GetType().Name, null);
			await TryAppendAuditOutsideTransactionAsync("vendor.bootstrap.failed", null, CancellationToken.None);
			return Fail<BootstrapCompletionResult>(
				StatusCodes.Status500InternalServerError,
				"bootstrap_internal_error",
				"خطایی در نهایی‌سازی تراکنش راه‌اندازی رخ داد و تغییرات به صورت ایمن بازگردانی شدند.");
		}
	}

	private (bool CanBootstrap, bool RequiresOperatorSecret, string Posture, string? ExpectedSecret) EvaluateOperatorGate(
		bool isLoopbackRequest)
	{
		var configuredSecret = configuration["Bootstrap:Secret"];
		if (!string.IsNullOrWhiteSpace(configuredSecret) &&
			Encoding.UTF8.GetByteCount(configuredSecret) >= 32)
		{
			return (true, true, "operator-secret-protected", configuredSecret);
		}

		if (environment.IsDevelopment() && isLoopbackRequest)
		{
			return (true, false, "development-loopback", null);
		}

		return (false, true, "operator-secret-missing", null);
	}

	private bool IsExpiredPendingAccount(VendorAdminUser candidate) =>
		!candidate.IsEnabled &&
		timeProvider.GetUtcNow().ToUniversalTime() - candidate.CreatedAtUtc > PendingReservationLifetime;

	private string SealCookie(SealedBootstrapSession session) =>
		_protector.Protect(JsonSerializer.Serialize(session));

	private SealedBootstrapSession? TryUnsealCookie(string? protectedValue)
	{
		if (string.IsNullOrWhiteSpace(protectedValue))
		{
			return null;
		}

		try
		{
			var json = _protector.Unprotect(protectedValue);
			var session = JsonSerializer.Deserialize<SealedBootstrapSession>(json);
			if (session is null || timeProvider.GetUtcNow().ToUniversalTime() > session.ExpiresAtUtc)
			{
				return null;
			}

			return session;
		}
		catch (CryptographicException)
		{
			return null;
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private async Task AcquireApplicationLockAsync(
		IDbContextTransaction transaction,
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
		resourceParameter.Value = ApplicationLockResource;
		command.Parameters.Add(resourceParameter);

		var timeoutParameter = command.CreateParameter();
		timeoutParameter.ParameterName = "@timeout";
		timeoutParameter.Value = ApplicationLockTimeoutMilliseconds;
		command.Parameters.Add(timeoutParameter);

		var result = Convert.ToInt32(
			await command.ExecuteScalarAsync(cancellationToken),
			CultureInfo.InvariantCulture);
		if (result < 0)
		{
			throw new TimeoutException("Could not acquire Vendor bootstrap SQL application lock.");
		}
	}

	private async Task TryAppendAuditOutsideTransactionAsync(
		string actionCode,
		string? subjectId,
		CancellationToken cancellationToken)
	{
		if (!db.Database.IsSqlServer())
		{
			return;
		}

		try
		{
			await auditWriter.AppendAsync(
				new VendorAuditWriteRequest(
					null,
					actionCode,
					subjectId is null ? null : nameof(VendorAdminUser),
					subjectId,
					CurrentCorrelationId()),
				cancellationToken);
		}
		catch (Exception exception)
		{
			LogAuditUnavailable(logger, exception.GetType().Name, null);
		}
	}

	private static string NormalizeSixDigitCode(string? value)
	{
		var normalized = (value ?? string.Empty)
			.Replace(" ", string.Empty, StringComparison.Ordinal)
			.Replace("-", string.Empty, StringComparison.Ordinal);
		return normalized.Length == 6 && normalized.All(char.IsAsciiDigit)
			? normalized
			: string.Empty;
	}

	private static string FormatSharedKeyForDisplay(string rawKey)
	{
		var clean = rawKey.Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
		var builder = new StringBuilder(clean.Length + (clean.Length / 4));
		for (var i = 0; i < clean.Length; i++)
		{
			if (i > 0 && i % 4 == 0)
			{
				builder.Append(' ');
			}

			builder.Append(clean[i]);
		}

		return builder.ToString();
	}

	private static string CurrentCorrelationId() =>
		Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");

	private static BootstrapOperationOutcome<T> Ok<T>(T value) =>
		new(true, StatusCodes.Status200OK, null, null, value);

	private static BootstrapOperationOutcome<T> Fail<T>(int statusCode, string errorCode, string errorMessage) =>
		new(false, statusCode, errorCode, errorMessage, default);
}
