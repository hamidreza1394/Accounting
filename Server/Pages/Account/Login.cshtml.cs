using Microsoft.AspNetCore.Authentication;

namespace Server.Pages.Security
{
	/// <summary>
	/// The sign-in page of Faranou. The login button is connected to the real
	/// authentication of the project (<see cref="Infrastructure.Security.AuthenticationService" />):
	/// credentials are verified against the user store (or the configured
	/// infrastructure account), failures are throttled and recorded in the security
	/// audit trail, and the redirect target is restricted to local URLs.
	/// </summary>
	/// <remarks>
	/// The page only coordinates the flow: validation, the authentication decision and
	/// the sign-in itself are separate steps. The authentication service is resolved from
	/// dependency injection (it owns the scoped database context) and is never created with
	/// <c>new</c> here.
	/// </remarks>
	public class LoginModel : Infrastructure.BasePageModel
	{
		#region Constants
		/// <summary>
		/// The React client. It asks <c>GET /api/v1/context</c> and shows the company and
		/// fiscal period selection (or enters directly / shows the status page), see D-031.
		/// </summary>
		public const string WorkContextAppPath = "/app/";

		/// <summary>
		/// The Razor home of the infrastructure (master) account. That account has no
		/// company, so the company selection is not meaningful for it (D-015).
		/// </summary>
		public const string InfrastructureHomePath = "/";
		#endregion /Constants

		#region Constructor
		public LoginModel
			(Infrastructure.Security.AuthenticationService authenticationService,
			Microsoft.Extensions.Logging.ILogger<LoginModel> logger) : base()
		{
			ViewModel = new();
			Logger = logger;
			AuthenticationService = authenticationService;
		}
		#endregion /Constructor

		#region GetDefaultDestination
		/// <summary>
		/// The destination of a signed-in browser that has no (safe) return URL: the company and
		/// fiscal period selection for company users, the Razor home for the infrastructure account.
		/// </summary>
		public static string GetDefaultDestination
			(System.Security.Claims.ClaimsPrincipal? principal)
		{
			var isInfrastructure =
				string.Equals
				(a: principal?.FindFirst(type: Infrastructure.Tenancy.CompanyAccessService.AccountKindClaimType)?.Value,
				b: "Infrastructure",
				comparisonType: System.StringComparison.Ordinal);

			return isInfrastructure ? InfrastructureHomePath : WorkContextAppPath;
		}
		#endregion /GetDefaultDestination

		#region Properties
		[Microsoft.AspNetCore.Mvc.BindProperty]
		public string? ReturnUrl { get; set; }

		[Microsoft.AspNetCore.Mvc.BindProperty]
		public ViewModels.Pages.Account.LoginViewModel ViewModel { get; set; }

		private Microsoft.Extensions.Logging.ILogger<LoginModel> Logger { get; }

		private Infrastructure.Security.AuthenticationService AuthenticationService { get; }
		#endregion /Properties

		#region Methods
		private const string RememberedUsernameCookieName = ".Faranou.RememberedUsername";

		/// <summary>
		/// Stable, non-disclosing message for a normal account that tries to sign in on an
		/// installation without a usable license (see the bootstrap guard in <see cref="OnPostAsync"/>).
		/// </summary>
		internal const string InfrastructureRecoveryOnlyMessage =
			"در حال حاضر تنها ورود حساب زیرساخت (اپراتور) برای فعال‌سازی یا بازیابی مجوز مجاز است.";

		/// <summary>
		/// True when a company account may sign in on this host. Normally only an actual usable
		/// license (Active, or Restricted on a Dedicated installation) admits one. D-169 adds one
		/// explicit, Development-only effective-access case: with the temporary Development test
		/// bypass enabled a company account may sign in so the customer host can be exercised
		/// locally, while the reported license state stays the actual installed-license state
		/// everywhere else. Credential verification, account-active, membership and role rules in
		/// <see cref="Infrastructure.Security.AuthenticationService"/> are unchanged either way.
		/// A missing licensing stack (first-run Database Setup host) is treated as usable so that
		/// page behaviour is unchanged; the runtime gate stays the HTTP enforcement point.
		/// </summary>
		private async System.Threading.Tasks.Task<bool> IsCompanySignInAllowedAsync()
		{
			var stateService = HttpContext.RequestServices
				.GetService<Infrastructure.Licensing.ILicenseRuntimeStateService>();
			if (stateService is null)
			{
				return true;
			}

			try
			{
				var snapshot = await stateService.ResolveAsync(HttpContext.RequestAborted);
				return snapshot.HasDevelopmentRuntimeAccess ||
					snapshot.State == Infrastructure.Licensing.LicenseRuntimeState.Active ||
					(snapshot.State == Infrastructure.Licensing.LicenseRuntimeState.Restricted &&
					 string.Equals(snapshot.DeploymentMode, Infrastructure.Licensing.LicenseDeploymentModes.Dedicated,
						 System.StringComparison.OrdinalIgnoreCase));
			}
			catch (System.Exception ex) when (ex is not System.OperationCanceledException)
			{
				Logger.LogWarning(
					message: "License state could not be resolved during sign-in; refusing the company account. ExceptionType={ExceptionType}.",
					args: ex.GetType().FullName);
				return false;
			}
		}

		public void OnGet(string? returnUrl)
		{
			ReturnUrl = returnUrl;

			// The cookie is user-controlled input: only a plausible user name is restored
			// (length of the field, no control characters); anything else is ignored.
			if (HttpContext.Request.Cookies.TryGetValue(RememberedUsernameCookieName, out var rememberedUsername) &&
				IsPlausibleUsername(rememberedUsername))
			{
				ViewModel.Username = rememberedUsername;
				ViewModel.RememberMe = true;
			}
		}

		public async System.Threading.Tasks.Task
			<Microsoft.AspNetCore.Mvc.IActionResult> OnPostAsync()
		{
			// Opting out immediately removes the remembered username, including when
			// authentication subsequently fails. Passwords are never stored by this app.
			if (ViewModel.RememberMe == false &&
				HttpContext.Request.Cookies.ContainsKey(RememberedUsernameCookieName))
			{
				DeleteRememberedUsername();
			}
			// **************************************************
			// Scenario (a): the required fields are empty. The field messages are
			// produced by the model validation; one summary message is added as well.
			// **************************************************
			if (string.IsNullOrWhiteSpace(value: ViewModel.Username) ||
				string.IsNullOrWhiteSpace(value: ViewModel.Password))
			{
				ModelState.AddModelError
					(key: string.Empty,
					errorMessage: Resources.Messages.Errors.UsernameAndPasswordAreRequired);

				ClearPassword();

				return Page();
			}

			if (ModelState.IsValid == false)
			{
				ClearPassword();

				return Page();
			}

			System.Security.Claims.ClaimsPrincipal? claimsPrincipal = null;
			Infrastructure.Security.LoginResult? cookieResult = null;
			var cookieAttempted = false;

			async System.Threading.Tasks.Task IssueCookieAsync(Infrastructure.Security.LoginResult result)
			{
				cookieResult = result;
				claimsPrincipal = BuildClaimsPrincipal(result);
				var properties = new Microsoft.AspNetCore.Authentication.AuthenticationProperties
				{
					IsPersistent = ViewModel.RememberMe,
				};
				cookieAttempted = true;
				await HttpContext.SignInAsync(
					Infrastructure.Security.Utility.AuthenticationScheme, claimsPrincipal, properties);
			}

			try
			{
				var userIP =
					HttpContext.Connection.RemoteIpAddress?.ToString();

				string? policyDenialMessage = null;
				var loginResult = await AuthenticationService
					.AuthenticateAsync
					(username: ViewModel.Username, password: ViewModel.Password,
					userIP: userIP,
					canCompleteSignIn: async isInfrastructureMaster =>
					{
						var vendorCmdOpts = HttpContext.RequestServices
							.GetService<Microsoft.Extensions.Options.IOptions<Infrastructure.VendorCommands.VendorOperationalCommandConsumerOptions>>()?.Value;
						if (vendorCmdOpts is { Enabled: true, ExecuteCommands: true })
						{
							var opControl = HttpContext.RequestServices
								.GetService<Infrastructure.VendorCommands.ICustomerOperationalControlStateService>();
							if (opControl is not null)
							{
								var opSnapshot = await opControl.ResolveAsync(companyId: null, HttpContext.RequestAborted);
								// The pre-auth gate admits only this exact query destination. Mirror that
								// check and the bound form value so an Infrastructure identity can recover
								// from a lock without receiving a general sign-in bypass.
								if (opSnapshot.InstallationLocked &&
									(!isInfrastructureMaster ||
									 !string.Equals(
										ReturnUrl?.Trim(),
										"/licensing/operational-commands",
										StringComparison.OrdinalIgnoreCase) ||
									 !Infrastructure.Licensing.LicenseRuntimeGateMiddleware
										.IsOperationalRecoveryLoginRequest(HttpContext)))
								{
									policyDenialMessage = "سامانه در حال حاضر قفل عملیاتی است؛ ورود فقط از مسیر بازیابی حساب زیرساخت مجاز است.";
									return false;
								}
							}
						}

						// D-142 / D-098: while the installation has no usable license only the
						// Infrastructure operator may sign in, and only to reach activation or
						// recovery. A company account is refused with the same stable, non-disclosing
						// message, and no session/login/audit row is written.
						if (!await IsCompanySignInAllowedAsync() && !isInfrastructureMaster)
						{
							policyDenialMessage = InfrastructureRecoveryOnlyMessage;
							return false;
						}

						return true;
					},
					beforeSessionPersistence: IssueCookieAsync);

				if (policyDenialMessage is not null)
				{
					AddPageError(message: policyDenialMessage);
					ClearPassword();
					HttpContext.Response.StatusCode = Microsoft.AspNetCore.Http.StatusCodes.Status403Forbidden;
					return Page();
				}

				switch (loginResult.Outcome)
				{
					// **************************************************
					// Scenario (c): too many failed attempts.
					// **************************************************
					case Infrastructure.Security.LoginOutcome.TemporarilyLocked:
					{
						AddPageError(message:
							Resources.Messages.Errors.AccountIsTemporarilyLocked);

						ClearPassword();

						return Page();
					}

					// **************************************************
					// Scenario (c): the account is disabled. This state is only
					// reported after the correct password is supplied, so it cannot
					// be used to find out whether an account exists.
					// **************************************************
					case Infrastructure.Security.LoginOutcome.AccountIsNotActive:
					{
						AddPageError(message:
							Resources.Messages.Errors.UserAccountIsNotActive);

						ClearPassword();

						return Page();
					}

					// **************************************************
					// Scenario (b): wrong username or password - one generic and
					// secure message for both cases.
					// **************************************************
					case Infrastructure.Security.LoginOutcome.InvalidCredentials:
					{
						AddPageError(message:
							Resources.Messages.Errors.InvalidUsernameOrPassword);

						ClearPassword();

						return Page();
					}

					// **************************************************
					// Scenario (d): the credential is verified. The principal is
					// built from the verified account only; company identifiers come
					// from the validated memberships and never from client input.
					// **************************************************
					case Infrastructure.Security.LoginOutcome.Succeeded:
					{
						// Normal user cookies were issued before the server-side session was saved.
						// The infrastructure account has no session row and retains its existing path.
						if (loginResult.IsInfrastructureMaster)
							await IssueCookieAsync(loginResult);
						else if (claimsPrincipal is null)
							throw new System.InvalidOperationException("A successful user sign-in did not issue a cookie.");

						if (ViewModel.RememberMe)
						{
							RememberUsername(ViewModel.Username!);
						}

						// The previous choice of company and fiscal period never survives a new sign-in.
						HttpContext.RequestServices
							.GetService<Infrastructure.Tenancy.WorkContextCookie>()
							?.Delete(httpContext: HttpContext);

						ClearPassword();

						// **************************************************
						// Post/Redirect/Get: the signed-in browser is redirected, so a
						// refresh of the destination never posts the form again and
						// never shows the "resubmit" dialog of the browser.
						// **************************************************
						var localReturnUrl = GetLocalReturnUrl();

						if (localReturnUrl != null)
						{
							return Redirect(url: localReturnUrl);
						}

						// No return URL: the work environment is chosen first. The server
						// validates the company and the period again when one is chosen.
						return Redirect(url: GetDefaultDestination(principal: claimsPrincipal));
					}
				}

				// Unreachable in practice; kept fail-closed.
				AddPageError(message: Resources.Messages.Errors.UnexpectedError);
				ClearPassword();

				return Page();
			}
			catch (System.Exception ex)
			{
				// A partial cookie must not survive a later error. A normal session is only
				// written after cookie issuance; also revoke it if an error occurred after the save
				// (or its outcome was ambiguous). Do not use the already-aborted request token.
				try
				{
					await AuthenticationService.RevokeFailedSignInSessionAsync(cookieResult);
				}
				catch (System.Exception cleanupError)
				{
					Logger.LogError("Failed to revoke a session after sign-in failure. ExceptionType={ExceptionType}.", cleanupError.GetType().FullName);
				}

				if (cookieAttempted)
				{
					try
					{
						await HttpContext.SignOutAsync(Infrastructure.Security.Utility.AuthenticationScheme);
					}
					catch (System.Exception cleanupError)
					{
						Logger.LogError("Failed to clear an authentication cookie after sign-in failure. ExceptionType={ExceptionType}.", cleanupError.GetType().FullName);
					}
				}

				// Scenario (e): unexpected server error. The technical details stay
				// in the log; the user only sees a generic message. The exception is
				// logged without any credential, cookie or token.
				Logger.LogError
					(message: "Sign-in failed with an unexpected error. ExceptionType={ExceptionType}.", args: ex.GetType().FullName);

				AddPageError(message:
					Resources.Messages.Errors.UnexpectedError);

				ClearPassword();

				return Page();
			}
		}

		private static bool IsPlausibleUsername(string? value)
		{
			return string.IsNullOrWhiteSpace(value) == false &&
				value.Length <= Constants.MaxLength.Username &&
				value.Any(char.IsControl) == false;
		}

		// Same rule as the authentication and the work-context cookies: HTTPS only outside
		// development (not "whatever the request looked like", which depends on proxy settings).
		private Microsoft.AspNetCore.Http.CookieOptions CreateRememberedUsernameOptions()
		{
			var environment = HttpContext.RequestServices
				.GetRequiredService<Microsoft.Extensions.Hosting.IHostEnvironment>();

			return new Microsoft.AspNetCore.Http.CookieOptions
			{
				HttpOnly = true,
				Secure = environment.IsDevelopment() == false || HttpContext.Request.IsHttps,
				SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax,
				Path = "/",
				IsEssential = true,
			};
		}

		private void RememberUsername(string username)
		{
			var options = CreateRememberedUsernameOptions();
			options.Expires = DateTimeOffset.UtcNow.AddDays(365);

			HttpContext.Response.Cookies.Append(
				RememberedUsernameCookieName,
				username.Trim(),
				options);
		}

		private void DeleteRememberedUsername()
		{
			HttpContext.Response.Cookies.Delete(
				RememberedUsernameCookieName,
				CreateRememberedUsernameOptions());
		}

		#region GetLocalReturnUrl
		/// <summary>
		/// Returns the requested return URL only when it is a local URL of this
		/// application. Anything else - an absolute URL, a protocol-relative URL or a
		/// malformed value - yields <c>null</c>, so the caller falls back to the default
		/// destination and an open redirect is not possible. A return URL that points back
		/// to the sign-in pages is ignored as well, so the user never ends up in a loop.
		/// </summary>
		private string? GetLocalReturnUrl()
		{
			if (string.IsNullOrWhiteSpace(value: ReturnUrl))
			{
				return null;
			}

			if (Url.IsLocalUrl(url: ReturnUrl!) == false)
			{
				return null;
			}

			var path = ReturnUrl!.Split(separator: new[] { '?', '#' }, count: 2)[0];

			foreach (var signInPath in new[] { "/Account/Login", "/Account/LoginSuccess" })
			{
				// Equal to the page itself or below it ("/Account/Login/..."), nothing else.
				if (path.Equals(value: signInPath, comparisonType: System.StringComparison.OrdinalIgnoreCase) ||
					path.StartsWith
					(value: signInPath + "/", comparisonType: System.StringComparison.OrdinalIgnoreCase))
				{
					return null;
				}
			}

			return ReturnUrl;
		}
		#endregion /GetLocalReturnUrl

		#region ClearPassword
		/// <summary>
		/// Removes the supplied password from the page model and from the model state,
		/// without losing the validation errors that belong to the field.
		/// </summary>
		/// <remarks>
		/// Clearing only the property is not enough: the input tag helper takes the value
		/// of a failed post from the model state, so the password would otherwise be
		/// written back into the HTML of the response. Removing the whole model state entry
		/// is not right either, because it also drops the errors of the field - a password
		/// that violates the maximum length would then come back as a form without any
		/// message at all. The entry is therefore removed and its messages are re-added
		/// without a value.
		/// </remarks>
		private void ClearPassword()
		{
			ViewModel.Password = null;

			var modelStateKey =
				$"{nameof(ViewModel)}.{nameof(ViewModel.Password)}";

			if (ModelState.TryGetValue
				(key: modelStateKey, out var modelStateEntry) == false)
			{
				return;
			}

			var errorMessages =
				new System.Collections.Generic.List<string>();

			foreach (var error in modelStateEntry.Errors)
			{
				if (string.IsNullOrEmpty(value: error.ErrorMessage) == false)
				{
					errorMessages.Add(item: error.ErrorMessage);
				}
			}

			ModelState.Remove(key: modelStateKey);

			foreach (var errorMessage in errorMessages)
			{
				// Re-added without a value: the message stays, the credential does not.
				ModelState.AddModelError
					(key: modelStateKey, errorMessage: errorMessage);
			}
		}
		#endregion /ClearPassword

		#region BuildClaimsPrincipal
		private System.Security.Claims.ClaimsPrincipal BuildClaimsPrincipal
			(Infrastructure.Security.LoginResult loginResult)
		{
			var claims =
				new System.Collections.Generic.List<System.Security.Claims.Claim>();

			if (loginResult.IsInfrastructureMaster)
			{
				// The infrastructure (master) account stays distinct from company
				// users and keeps its administrator role.
				claims.Add(item: new System.Security.Claims.Claim
					(type: System.Security.Claims.ClaimTypes.Name, value: ViewModel.Username!));

				claims.Add(item: new System.Security.Claims.Claim
					(type: "FullName", value: ViewModel.Username!));

				claims.Add(item: new System.Security.Claims.Claim
					(type: System.Security.Claims.ClaimTypes.Role, value: Constants.Role.Admin));

				claims.Add(item: new System.Security.Claims.Claim
					(type: "AccountKind", value: "Infrastructure"));

				claims.Add(item: new System.Security.Claims.Claim
					(type: Infrastructure.Security.SessionValidator.CredentialStampClaimType,
					value: loginResult.CredentialStamp ?? string.Empty));

				var claimsIdentity =
					new System.Security.Claims.ClaimsIdentity
					(claims: claims,
					authenticationType: Infrastructure.Security.Utility.AuthenticationScheme);

				return new System.Security.Claims.ClaimsPrincipal(identity: claimsIdentity);
			}

			// A normal identity is tied to a persisted server-side session, not to a
			// company or fiscal period. Never manufacture a replacement identifier if
			// the authentication service returns an incomplete success result.
			if (loginResult.User is not { } user || user.Id == System.Guid.Empty ||
				loginResult.SessionId is not { } sessionId || sessionId == System.Guid.Empty ||
				string.IsNullOrWhiteSpace(loginResult.CredentialStamp))
			{
				throw new System.InvalidOperationException("A successful user sign-in requires a user, credential stamp and server-side session.");
			}

			claims.Add(item: new System.Security.Claims.Claim
				(type: System.Security.Claims.ClaimTypes.Name, value: user.Username!));

			var fullName =
				$"{user.FirstName} {user.LastName}".Trim();

			if (string.IsNullOrWhiteSpace(value: fullName))
			{
				fullName = user.Username!;
			}

			claims.Add(item: new System.Security.Claims.Claim
				(type: "FullName", value: fullName));

			if (!string.IsNullOrWhiteSpace(value: user.Role?.Name))
			{
				claims.Add(item: new System.Security.Claims.Claim
					(type: System.Security.Claims.ClaimTypes.Role, value: user.Role!.Name!));
			}

			claims.Add(item: new System.Security.Claims.Claim
				(type: "AccountKind", value: "User"));

			// The identifier of THIS sign-in's server-side session row (D-069), created by
			// Infrastructure.Security.AuthenticationService during the verified sign-in. The
			// company and fiscal period a user chooses are bound to it
			// (Infrastructure.Tenancy.WorkContextCookie), so a choice made in an earlier
			// sign-in is never restored; and Infrastructure.Security.SessionValidator
			// re-validates the row on every request, so revoking the session ends this
			// device's access on its next request.
			claims.Add(item: new System.Security.Claims.Claim
				(type: Infrastructure.Tenancy.WorkContextCookie.SessionIdClaimType,
				value: sessionId.ToString()));

			// The stable identifier of the verified account. Every server-side access
			// decision (for example the company access of the API) resolves the
			// memberships of this identifier from the database on each request.
			claims.Add(item: new System.Security.Claims.Claim
				(type: System.Security.Claims.ClaimTypes.NameIdentifier,
				value: user.Id.ToString()));

			// Re-validated on every request (Infrastructure.Security.SessionValidator): a changed
			// password or a deactivated account ends this session on the next request.
			claims.Add(item: new System.Security.Claims.Claim
				(type: Infrastructure.Security.SessionValidator.CredentialStampClaimType,
				value: loginResult.CredentialStamp ?? string.Empty));

			// Company identifiers are intentionally NOT copied into the cookie. A claim
			// would outlive a revoked membership until the cookie expires; the company
			// access is therefore always read from the active memberships in the database
			// (Infrastructure.Tenancy.CompanyAccessService).

			var userClaimsIdentity =
				new System.Security.Claims.ClaimsIdentity
				(claims: claims,
				authenticationType: Infrastructure.Security.Utility.AuthenticationScheme);

			return new System.Security.Claims.ClaimsPrincipal(identity: userClaimsIdentity);
		}
		#endregion /BuildClaimsPrincipal

		#endregion /Methods
	}
}
