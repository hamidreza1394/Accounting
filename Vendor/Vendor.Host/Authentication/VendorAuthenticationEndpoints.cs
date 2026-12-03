using System.Diagnostics;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Faranou.Vendor.Host.Authentication;

public static class VendorAuthenticationEndpoints
{
    private const string GenericSignInFailure = "Sign-in failed. Check your credentials or authentication method.";
    private const string OtpAmr = "otp";
    private const string PasskeyAmr = "passkey";

    public static IEndpointRouteBuilder MapVendorAuthentication(this IEndpointRouteBuilder endpoints)
    {
        var auth = endpoints.MapGroup("/api/auth");
        auth.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers["Cache-Control"] = "no-store";
            return await next(context);
        });

        auth.MapGet("/antiforgery", (HttpContext context, IAntiforgery antiforgery) =>
        {
            context.Response.Headers["Cache-Control"] = "no-store";
            var tokens = antiforgery.GetAndStoreTokens(context);
            return Results.Ok(new { requestToken = tokens.RequestToken });
        }).AllowAnonymous();

        auth.MapPost("/password", async (
            PasswordSignInRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users,
            SignInManager<VendorAdminUser> signInManager,
            VendorAccountLockoutMonitor lockoutMonitor,
            VendorAccountLockoutService lockoutService,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "Invalid anti-forgery token." });
            }

            if (string.IsNullOrWhiteSpace(request.UserName) ||
                string.IsNullOrEmpty(request.Password) ||
                request.UserName.Length > 256 ||
                request.Password.Length > 1024)
            {
                return Results.Unauthorized();
            }

            var trimmedIdentity = request.UserName.Trim();
            var sourceIpKey = context.Connection.RemoteIpAddress?.ToString() ?? "local";
            if (!lockoutMonitor.TryAcquireAttemptSlot(trimmedIdentity.ToUpperInvariant(), sourceIpKey, timeProvider.GetUtcNow()))
            {
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            }

            var user = await users.FindByNameAsync(trimmedIdentity);
            if (user is null && trimmedIdentity.Contains('@'))
            {
                // The sign-in UI explicitly accepts either username or email. Resolve email
                // through Identity's normalized, unique-email lookup; never query raw columns.
                user = await users.FindByEmailAsync(trimmedIdentity);
            }

            if (user is null)
            {
                return Results.Json(new { error = GenericSignInFailure }, statusCode: StatusCodes.Status401Unauthorized);
            }

            // Always perform a password check for disabled or MFA-unenrolled accounts so
            // this endpoint never creates an application cookie for a password-only login.
            if (!user.IsEnabled || !user.TwoFactorEnabled)
            {
                _ = await signInManager.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
                return Results.Json(new { error = GenericSignInFailure }, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (await users.IsLockedOutAsync(user))
            {
                return Results.Json(
                    new
                    {
                        error = "حساب کاربری به دلیل تلاش‌های ناموفق متوالی به صورت موقت قفل شده است. لطفاً پس از پایان مهلت امنیتی دوباره تلاش کنید.",
                        errorCode = "account_locked"
                    },
                    statusCode: StatusCodes.Status423Locked);
            }

            if (!await users.CheckPasswordAsync(user, request.Password))
            {
                if (users.SupportsUserLockout)
                {
                    var lockedNow = await lockoutService.RecordFailedAttemptAsync(
                        user,
                        "password_failures",
                        "password",
                        context,
                        cancellationToken);
                    if (lockedNow)
                    {
                        return Results.Json(
                            new
                            {
                                error = "حساب کاربری به دلیل تلاش‌های ناموفق متوالی به صورت موقت قفل شده است. لطفاً پس از پایان مهلت امنیتی دوباره تلاش کنید.",
                                errorCode = "account_locked"
                            },
                            statusCode: StatusCodes.Status423Locked);
                    }
                }

                return Results.Json(new { error = GenericSignInFailure }, statusCode: StatusCodes.Status401Unauthorized);
            }

            // Do not reset AccessFailedCount on password-only verification: resetting before MFA
            // would let an attacker with a known password clear failed TOTP attempts indefinitely.
            var result = await signInManager.PasswordSignInAsync(
                user,
                request.Password,
                isPersistent: false,
                lockoutOnFailure: false);

            if (result.IsLockedOut)
            {
                return Results.Json(
                    new
                    {
                        error = "حساب کاربری به دلیل تلاش‌های ناموفق متوالی به صورت موقت قفل شده است. لطفاً پس از پایان مهلت امنیتی دوباره تلاش کنید.",
                        errorCode = "account_locked"
                    },
                    statusCode: StatusCodes.Status423Locked);
            }

            if (result.RequiresTwoFactor)
            {
                return Results.Ok(new { requiresSecondFactor = true, method = "totp" });
            }

            // A password-only result is never acceptable for this control plane.
            if (result.Succeeded)
            {
                await signInManager.SignOutAsync();
            }

            return Results.Json(new { error = GenericSignInFailure }, statusCode: StatusCodes.Status401Unauthorized);
        })
        .AllowAnonymous()
        .RequireRateLimiting("vendor-auth-attempt");

        auth.MapPost("/totp/verify", async (
            TotpSignInRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users,
            SignInManager<VendorAdminUser> signInManager,
            VendorTotpAuthenticatorService totpService,
            VendorAccountLockoutService lockoutService,
            VendorAdminSessionService sessionService,
            VendorDbContext db,
            IVendorAuditWriter auditWriter,
            ILoggerFactory loggerFactory,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Pragma"] = "no-cache";

            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "Invalid anti-forgery token." });
            }

            if (string.IsNullOrWhiteSpace(request.Code) || request.Code.Length > 32)
            {
                return Results.Json(new { error = GenericSignInFailure }, statusCode: StatusCodes.Status401Unauthorized);
            }

            var twoFactorUser = await signInManager.GetTwoFactorAuthenticationUserAsync();
            if (twoFactorUser is null)
            {
                return Results.Json(new { error = GenericSignInFailure }, statusCode: StatusCodes.Status401Unauthorized);
            }

            var user = await users.FindByIdAsync(twoFactorUser.Id.ToString("D"));
            if (user is null || !user.IsEnabled || !user.TwoFactorEnabled)
            {
                return Results.Json(new { error = GenericSignInFailure }, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (await users.IsLockedOutAsync(user))
            {
                return Results.Json(
                    new
                    {
                        error = "به دلیل تلاش‌های ناموفق متوالی، ورود به این حساب موقتاً مسدود شده است.",
                        errorCode = "account_locked"
                    },
                    statusCode: StatusCodes.Status423Locked);
            }

            var verifyOutcome = await totpService.VerifySignInCodeAsync(user, request.Code, cancellationToken);
            if (!verifyOutcome.Succeeded)
            {
                // A code that is only rejected by the anti-replay guard was valid once; resubmitting it
                // proves nothing about the attacker's guessing ability. Counting it would let a stale
                // form or an automatic retry drive the account to lockout, so it is reported separately
                // and leaves the failed-attempt counter untouched.
                if (verifyOutcome.ReplayedCode)
                {
                    return Results.Json(
                        new
                        {
                            error = "این کد قبلاً استفاده شده است؛ کد تازهٔ Authenticator را وارد کنید.",
                            errorCode = "totp_code_already_used"
                        },
                        statusCode: StatusCodes.Status401Unauthorized);
                }

                if (users.SupportsUserLockout)
                {
                    var lockedNow = await lockoutService.RecordFailedAttemptAsync(
                        user,
                        "totp_failures",
                        "totp",
                        context,
                        cancellationToken);
                    if (lockedNow)
                    {
                        return Results.Json(
                            new
                            {
                                error = "به دلیل تلاش‌های ناموفق متوالی، ورود به این حساب موقتاً مسدود شده است.",
                                errorCode = "account_locked"
                            },
                            statusCode: StatusCodes.Status423Locked);
                    }
                }

                return Results.Json(new { error = GenericSignInFailure }, statusCode: StatusCodes.Status401Unauthorized);
            }

            // A failed lockout-counter reset must not be followed by session issuance: the account's
            // failed-attempt state could not be cleared, so the second factor is not fully complete.
            if (users.SupportsUserLockout && user.AccessFailedCount > 0)
            {
                var resetOutcome = await users.ResetAccessFailedCountAsync(user);
                if (!resetOutcome.Succeeded)
                {
                    return Results.Json(new { error = GenericSignInFailure }, statusCode: StatusCodes.Status401Unauthorized);
                }
            }

            user.LastSuccessfulSignInAtUtc = timeProvider.GetUtcNow().ToUniversalTime();
            if (!(await users.UpdateAsync(user)).Succeeded)
            {
                return Results.Json(new { error = GenericSignInFailure }, statusCode: StatusCodes.Status401Unauthorized);
            }

            var (session, sessionFailure) = await IssueAuditedSessionAsync(
                db, sessionService, auditWriter, user.Id, OtpAmr, context, cancellationToken);
            if (session is null)
            {
                loggerFactory.CreateLogger(typeof(VendorAuthenticationEndpoints)).LogError(
                    "Vendor sign-in session could not be committed with its audit event ({ExceptionType}).",
                    sessionFailure?.GetType().Name);
                return Results.Json(
                    new { error = "ورود انجام نشد؛ وضعیت نشست ثبت نشد. دوباره تلاش کنید.", errorCode = "session_issue_failed" },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            await context.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);
            await signInManager.SignInWithClaimsAsync(
                user,
                isPersistent: false,
                additionalClaims:
                [
                    new Claim("amr", OtpAmr),
                    new Claim(VendorSessionPolicy.SessionIdClaimType, session.Id.ToString("D"))
                ]);

            return Results.Ok(new
            {
                authenticated = true,
                deviceName = verifyOutcome.DeviceName
            });
        })
        .AllowAnonymous()
        .RequireRateLimiting("vendor-auth-attempt");

        auth.MapPost("/passkey/options", async (
            PasskeyOptionsRequest _,
            HttpContext context,
            IAntiforgery antiforgery,
            SignInManager<VendorAdminUser> signInManager) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "Invalid anti-forgery token." });
            }

            // Never resolve the supplied username here: per-user allowCredentials can
            // reveal whether an account or passkey exists. Use discoverable credentials
            // for every request so the response shape is independent of account state.
            context.Response.Headers["Cache-Control"] = "no-store";
            var optionsJson = await signInManager.MakePasskeyRequestOptionsAsync(user: null);
            return Results.Content(optionsJson, "application/json");
        })
        .AllowAnonymous()
        .RequireRateLimiting("vendor-auth");

        auth.MapPost("/passkey/sign-in", async (
            PasskeySignInRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users,
            SignInManager<VendorAdminUser> signInManager,
            VendorAdminSessionService sessionService,
            VendorDbContext db,
            IVendorAuditWriter auditWriter,
            ILoggerFactory loggerFactory,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "Invalid anti-forgery token." });
            }

            if (string.IsNullOrWhiteSpace(request.CredentialJson) || request.CredentialJson.Length > 64 * 1024)
            {
                return Results.Json(new { error = GenericSignInFailure }, statusCode: StatusCodes.Status401Unauthorized);
            }

            var assertion = await signInManager.PerformPasskeyAssertionAsync(request.CredentialJson);
            if (!assertion.Succeeded ||
                assertion.User is not { IsEnabled: true } user ||
                assertion.Passkey is not { } updatedPasskey)
            {
                return Results.Json(new { error = GenericSignInFailure }, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (await users.IsLockedOutAsync(user))
            {
                return Results.Json(
                    new
                    {
                        error = "به دلیل تلاش‌های ناموفق متوالی، ورود به این حساب موقتاً مسدود شده است.",
                        errorCode = "account_locked"
                    },
                    statusCode: StatusCodes.Status423Locked);
            }

            // The assertion API does not persist the updated signature counter automatically.
            // Persist it only after checking that the resolved administrator is still enabled.
            var updatePasskey = await users.AddOrUpdatePasskeyAsync(user, updatedPasskey);
            if (!updatePasskey.Succeeded)
            {
                return Results.Json(new { error = GenericSignInFailure }, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (users.SupportsUserLockout && user.AccessFailedCount > 0)
            {
                var resetOutcome = await users.ResetAccessFailedCountAsync(user);
                if (!resetOutcome.Succeeded)
                {
                    return Results.Json(new { error = GenericSignInFailure }, statusCode: StatusCodes.Status401Unauthorized);
                }
            }

            user.LastSuccessfulSignInAtUtc = timeProvider.GetUtcNow().ToUniversalTime();
            if (!(await users.UpdateAsync(user)).Succeeded)
            {
                return Results.Json(new { error = GenericSignInFailure }, statusCode: StatusCodes.Status401Unauthorized);
            }

            var (session, sessionFailure) = await IssueAuditedSessionAsync(
                db, sessionService, auditWriter, user.Id, PasskeyAmr, context, cancellationToken);
            if (session is null)
            {
                loggerFactory.CreateLogger(typeof(VendorAuthenticationEndpoints)).LogError(
                    "Vendor passkey sign-in session could not be committed with its audit event ({ExceptionType}).",
                    sessionFailure?.GetType().Name);
                return Results.Json(
                    new { error = "ورود انجام نشد؛ وضعیت نشست ثبت نشد. دوباره تلاش کنید.", errorCode = "session_issue_failed" },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            await signInManager.SignInWithClaimsAsync(
                user,
                isPersistent: false,
                additionalClaims:
                [
                    new Claim("amr", PasskeyAmr),
                    new Claim(VendorSessionPolicy.SessionIdClaimType, session.Id.ToString("D"))
                ]);

            return Results.Ok(new { authenticated = true });
        })
        .AllowAnonymous()
        .RequireRateLimiting("vendor-auth-attempt");

        auth.MapPost("/passkey/creation-options", async (
            HttpContext context,
            IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users,
            SignInManager<VendorAdminUser> signInManager) =>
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

            if ((await users.GetPasskeysAsync(user)).Count >= 5)
            {
                return Results.Conflict(new { error = "The passkey limit for this account has been reached." });
            }

            var userName = await users.GetUserNameAsync(user) ?? user.Email ?? "Vendor administrator";
            var optionsJson = await signInManager.MakePasskeyCreationOptionsAsync(new PasskeyUserEntity
            {
                Id = user.Id.ToString("D"),
                Name = userName,
                DisplayName = userName
            });

            return Results.Content(optionsJson, "application/json");
        })
        .RequireAuthorization()
        .RequireRateLimiting("vendor-auth");

        auth.MapPost("/passkey/register", async (
            PasskeyRegistrationRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users,
            SignInManager<VendorAdminUser> signInManager,
            VendorDbContext db,
            IVendorAuditWriter auditWriter,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "Invalid anti-forgery token." });
            }

            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.IsEnabled ||
                string.IsNullOrWhiteSpace(request.CredentialJson) ||
                request.CredentialJson.Length > 64 * 1024)
            {
                return Results.BadRequest(new { error = "Passkey registration failed." });
            }

            var attestation = await signInManager.PerformPasskeyAttestationAsync(request.CredentialJson);
            if (!attestation.Succeeded ||
                !string.Equals(attestation.UserEntity.Id, user.Id.ToString("D"), StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new { error = "Passkey registration failed." });
            }

            var passkey = attestation.Passkey;
            if (!string.IsNullOrWhiteSpace(request.DisplayName))
            {
                passkey.Name = request.DisplayName.Trim()[..Math.Min(request.DisplayName.Trim().Length, 100)];
            }

            var existingPasskeys = await users.GetPasskeysAsync(user);
            var credentialAlreadyRegistered = existingPasskeys.Any(existing =>
                existing.CredentialId.AsSpan().SequenceEqual(passkey.CredentialId));
            if (!credentialAlreadyRegistered && existingPasskeys.Count >= 5)
            {
                return Results.Conflict(new { error = "The passkey limit for this account has been reached." });
            }

            if (!db.Database.IsSqlServer())
            {
                var plainResult = await users.AddOrUpdatePasskeyAsync(user, passkey);
                return plainResult.Succeeded
                    ? Results.Ok(new { registered = true })
                    : Results.BadRequest(new { error = "Passkey registration failed." });
            }

            // The stored credential and its audit event commit together: a credential that cannot
            // be audited must not remain usable.
            var subjectId = Convert.ToHexStringLower(
                System.Security.Cryptography.SHA256.HashData(passkey.CredentialId))[..32];
            IDbContextTransaction? registrationTransaction = null;
            try
            {
                registrationTransaction = await db.Database.BeginTransactionAsync(cancellationToken);
                var result = await users.AddOrUpdatePasskeyAsync(user, passkey);
                if (!result.Succeeded)
                {
                    await registrationTransaction.RollbackAsync(CancellationToken.None);
                    return Results.BadRequest(new { error = "Passkey registration failed." });
                }

                await auditWriter.AppendAsync(
                    new VendorAuditWriteRequest(
                        user.Id,
                        "vendor.auth.passkey.added",
                        "VendorAdminPasskey",
                        subjectId,
                        Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")),
                    cancellationToken);

                await registrationTransaction.CommitAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                if (registrationTransaction is not null)
                {
                    try
                    {
                        await registrationTransaction.RollbackAsync(CancellationToken.None);
                    }
                    catch (Exception rollbackException) when (rollbackException is not OperationCanceledException)
                    {
                        // Cleanup failure must not mask the coded response below.
                    }
                }

                loggerFactory.CreateLogger(typeof(VendorAuthenticationEndpoints)).LogError(
                    "Vendor passkey registration could not be committed with its audit event ({ExceptionType}).",
                    exception.GetType().Name);
                return Results.Json(
                    new { error = "ثبت کلید امنیتی انجام نشد؛ دوباره تلاش کنید.", errorCode = "passkey_registration_failed" },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            finally
            {
                if (registrationTransaction is not null)
                {
                    await registrationTransaction.DisposeAsync();
                }
            }

            return Results.Ok(new { registered = true });
        })
        .RequireAuthorization()
        .RequireRateLimiting("vendor-auth");

        auth.MapPost("/totp/setup", async (
            HttpContext context,
            IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users,
            SignInManager<VendorAdminUser> signInManager) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "Invalid anti-forgery token." });
            }

            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.IsEnabled || user.TwoFactorEnabled)
            {
                return Results.Conflict(new { error = "Authenticator setup is unavailable." });
            }

            context.Response.Headers["Cache-Control"] = "no-store";
            context.Response.Headers["Pragma"] = "no-cache";

            var key = await users.GetAuthenticatorKeyAsync(user);
            if (string.IsNullOrWhiteSpace(key))
            {
                var reset = await users.ResetAuthenticatorKeyAsync(user);
                if (!reset.Succeeded)
                {
                    return Results.Problem(detail: "Authenticator setup could not be started.");
                }

                key = await users.GetAuthenticatorKeyAsync(user);

                // Resetting the authenticator key rotates the security stamp; keep this session valid (D-126).
                await VendorSessionPolicy.RefreshSignInPreservingClaimsAsync(signInManager, context.User, user);
            }

            if (string.IsNullOrWhiteSpace(key))
            {
                return Results.Problem(detail: "Authenticator setup could not be started.");
            }

            var label = Uri.EscapeDataString(user.Email ?? user.UserName ?? user.Id.ToString("D"));
            var issuer = Uri.EscapeDataString("Faranou Vendor");
            var uri = $"otpauth://totp/{issuer}:{label}?secret={UrlEncoder.Default.Encode(key)}&issuer={issuer}&digits=6";

            // The shared key is returned only to an already MFA-authenticated administrator.
            return Results.Ok(new { sharedKey = key, authenticatorUri = uri });
        })
        .RequireAuthorization()
        .RequireRateLimiting("vendor-auth");

        auth.MapPost("/totp/confirm", async (
            TotpSetupConfirmationRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users,
            SignInManager<VendorAdminUser> signInManager) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "Invalid anti-forgery token." });
            }

            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.IsEnabled || user.TwoFactorEnabled ||
                string.IsNullOrWhiteSpace(request.Code) || request.Code.Length > 32)
            {
                return Results.BadRequest(new { error = "Authenticator confirmation failed." });
            }

            var valid = await users.VerifyTwoFactorTokenAsync(
                user,
                users.Options.Tokens.AuthenticatorTokenProvider,
                request.Code);

            if (!valid)
            {
                return Results.BadRequest(new { error = "Authenticator confirmation failed." });
            }

            var result = await users.SetTwoFactorEnabledAsync(user, true);
            if (!result.Succeeded)
            {
                return Results.BadRequest(new { error = "Authenticator confirmation failed." });
            }

            var totpService = context.RequestServices.GetRequiredService<VendorTotpAuthenticatorService>();
            await totpService.EnsureLegacyMigratedAsync(user, context.RequestAborted);

            // Enabling 2FA rotates the security stamp; keep this session valid (D-126).
            await VendorSessionPolicy.RefreshSignInPreservingClaimsAsync(signInManager, context.User, user);
            return Results.Ok(new { enabled = true });
        })
        .RequireAuthorization()
        .RequireRateLimiting("vendor-auth");

        auth.MapGet("/me", async (
            HttpContext context,
            UserManager<VendorAdminUser> users,
            VendorDbContext db,
            VendorTotpAuthenticatorService totpService,
            CancellationToken cancellationToken) =>
        {
            var user = await users.GetUserAsync(context.User);
            if (user is null || !user.IsEnabled)
            {
                return Results.Unauthorized();
            }

            await totpService.EnsureLegacyMigratedAsync(user, cancellationToken);
            var totpDeviceCount = await db.TotpAuthenticators
                .AsNoTracking()
                .CountAsync(item => item.UserId == user.Id && item.IsEnabled, cancellationToken);
            var passkeys = await users.GetPasskeysAsync(user);
            var claims = await users.GetClaimsAsync(user);
            var fullName = claims
                .FirstOrDefault(claim => claim.Type == VendorSecurityCredentialsPolicy.FullNameClaimType)
                ?.Value;
            var recoveryHashesJson = await users.GetAuthenticationTokenAsync(
                user,
                VendorSecurityCredentialsPolicy.RecoveryCodeLoginProvider,
                VendorSecurityCredentialsPolicy.ActiveRecoveryCodesTokenName);
            var hashedRecoveryCount = VendorSecurityCredentialsPolicy.ParseRecoveryCodeHashes(recoveryHashesJson).Length;
            var recoveryCodesLeft = hashedRecoveryCount > 0
                ? hashedRecoveryCount
                : await users.CountRecoveryCodesAsync(user);

            return Results.Ok(new
            {
                id = user.Id,
                userName = user.UserName,
                fullName,
                email = user.Email,
                totpEnabled = user.TwoFactorEnabled || totpDeviceCount > 0,
                totpDeviceCount,
                passkeyCount = passkeys.Count,
                recoveryCodesLeft,
                mustChangePassword = user.MustChangePassword,
                permissions = context.User.FindAll(VendorPermissionCatalog.ClaimType)
                    .Select(claim => claim.Value)
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .ToArray()
            });
        }).RequireAuthorization();

        auth.MapPost("/logout", async (
            HttpContext context,
            IAntiforgery antiforgery,
            SignInManager<VendorAdminUser> signInManager,
            VendorAdminSessionService sessionService,
            VendorDbContext db,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "Invalid anti-forgery token." });
            }

            var sessionRevoked = true;
            if (context.User.Identity?.IsAuthenticated == true &&
                Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) &&
                VendorAdminSessionService.ReadSessionId(context.User) is { } currentSid &&
                db.Database.IsSqlServer())
            {
                var correlationId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
                try
                {
                    sessionRevoked = await sessionService.RevokeSessionAsync(
                        userId,
                        currentSid,
                        "self_signout",
                        correlationId,
                        cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    sessionRevoked = false;
                    loggerFactory.CreateLogger(typeof(VendorAuthenticationEndpoints)).LogWarning(
                        "Vendor sign-out could not revoke the server-side session ({ExceptionType}).",
                        exception.GetType().Name);
                }
            }

            // The browser ticket is always cleared. This is NOT a fail-closed guarantee for the
            // server-side row: an unreboked session only ends through the 30-minute idle timeout,
            // use of the ticket keeps sliding that window, and the security stamp only rejects other
            // tickets when it rotates. `sessionRevoked=false` tells the caller (and the audit trail)
            // that an administrator must revoke the session from the active-sessions screen.
            await signInManager.SignOutAsync();
            await context.SignOutAsync(IdentityConstants.ApplicationScheme);
            await context.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);
            await context.SignOutAsync(IdentityConstants.TwoFactorRememberMeScheme);
            return Results.Ok(new { signedOut = true, sessionRevoked });
        }).AllowAnonymous();

        return endpoints;
    }

    /// <summary>
    /// Issues the durable server-side session and appends its success audit event in one transaction
    /// on SQL Server, so an audit failure cannot leave a live, unrevocable, unaudited session behind
    /// when the browser never receives its ticket. Returns a null session together with the failure
    /// when the pair could not be committed.
    /// </summary>
    private static async Task<(VendorAdminSession? Session, Exception? Failure)> IssueAuditedSessionAsync(
        VendorDbContext db,
        VendorAdminSessionService sessionService,
        IVendorAuditWriter auditWriter,
        Guid userId,
        string authenticationMethod,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (!db.Database.IsSqlServer())
        {
            var plainSession = await sessionService.IssueSessionAsync(
                userId,
                authenticationMethod,
                context,
                cancellationToken);
            return (plainSession, null);
        }

        // Transaction acquisition is inside the protected scope: a connection that dies before
        // BeginTransactionAsync must produce the same coded failure as one that dies after it.
        IDbContextTransaction? transaction = null;
        try
        {
            transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var session = await sessionService.IssueSessionAsync(
                userId,
                authenticationMethod,
                context,
                cancellationToken);
            await auditWriter.AppendAsync(
                new VendorAuditWriteRequest(
                    userId,
                    "vendor.auth.signin.succeeded",
                    nameof(VendorAdminSession),
                    session.Id.ToString("D"),
                    Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier),
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return (session, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A broken connection can make the rollback itself fail; cleanup must never replace
            // the original failure or skip the caller's coded response.
            if (transaction is not null)
            {
                try
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                }
                catch (Exception rollbackException) when (rollbackException is not OperationCanceledException)
                {
                    // The transaction and its connection are unusable; the caller still fails closed.
                }
            }

            return (null, exception);
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }
        }
    }

    public sealed record PasswordSignInRequest(string UserName, string Password);
    public sealed record TotpSignInRequest(string Code);
    public sealed record PasskeyOptionsRequest(string? UserName);
    public sealed record PasskeySignInRequest(string CredentialJson);
    public sealed record PasskeyRegistrationRequest(string CredentialJson, string? DisplayName);
    public sealed record TotpSetupConfirmationRequest(string Code);
}
