using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Security
{
	/// <summary>
	/// The outcome of a sign-in attempt. Every failure of a credential is reported
	/// with the same generic <see cref="InvalidCredentials" /> result, so that the
	/// existence of an account is never disclosed by the login flow.
	/// </summary>
	public enum LoginOutcome
	{
		InvalidCredentials,
		TemporarilyLocked,
		AccountIsNotActive,
		Succeeded,
	}

	public sealed class LoginResult : object
	{
		public LoginOutcome Outcome { get; init; }

		public Domain.User? User { get; init; }

		/// <summary>
		/// The infrastructure (master) account of the deployment. It is not a
		/// company user and therefore has no company memberships.
		/// </summary>
		public bool IsInfrastructureMaster { get; init; }

		/// <summary>
		/// The identifiers of the companies the user is an active member of. The
		/// list is derived from the validated database memberships only - a
		/// company identifier is never taken from client input.
		/// </summary>
		public System.Collections.Generic.List<System.Guid> ActiveCompanyIds { get; init; } =
			new();

		/// <summary>
		/// The stamp of the credential that was verified (see <see cref="SessionValidator" />).
		/// A later change of the stored credential invalidates the session.
		/// </summary>
		public string? CredentialStamp { get; init; }

		/// <summary>
		/// The identifier of the server-side session row (D-069) that was created for
		/// this successful sign-in of a normal user, regardless of company membership. It is carried in the cookie as
		/// the <c>SessionId</c> claim and re-validated on every request. The
		/// infrastructure (master) account has no session row.
		/// </summary>
		public System.Guid? SessionId { get; init; }
	}

	/// <summary>
	/// Verifies sign-in credentials against the real user store (the Users table)
	/// and, as the documented bootstrap path of the deployment, against the
	/// configured infrastructure (master) account. The service records security
	/// audit events (never a password or a token), throttles failed attempts and
	/// keeps the LoginLogs and the LastLoginDateTime of a user up to date.
	/// </summary>
	public sealed class AuthenticationService : object
	{
		#region Constants
		/// <summary>
		/// The number of failed sign-in attempts for one username that is allowed
		/// inside <see cref="FailureWindow" /> before sign-in is temporarily locked.
		/// </summary>
		public const int MaxFailedAttempts = 5;

		public static readonly System.TimeSpan FailureWindow =
			System.TimeSpan.FromMinutes(15);

		private const string LoginSucceededEvent = "LoginSucceeded";
		private const string LoginFailedEvent = "LoginFailed";
		private const string LoginDeniedInactiveEvent = "LoginDeniedInactive";
		private const string LoginDeniedEnrollmentPendingEvent = "LoginDeniedEnrollmentPending";
		private const string UserEntityType = "User";
		private const string MasterEntityType = "MasterAccount";
		private const string UnknownUserIP = "0.0.0.0";
		#endregion /Constants

		#region Constructor
		public AuthenticationService
			(Data.DatabaseContext databaseContext,
			Microsoft.Extensions.Logging.ILogger logger,
			Infrastructure.Settings.ApplicationSettings applicationSettings,
			PasswordHashService passwordHashService,
			Tenancy.TrustedTenantResolver? tenantResolver = null,
			Microsoft.AspNetCore.Http.IHttpContextAccessor? httpContextAccessor = null) : base()
		{
			DatabaseContext = databaseContext;
			Logger = logger;
			ApplicationSettings = applicationSettings;
			PasswordHashService = passwordHashService;
			TenantResolver = tenantResolver;
			HttpContextAccessor = httpContextAccessor;
		}
		#endregion /Constructor

		#region Properties
		private Data.DatabaseContext DatabaseContext { get; }
		private Microsoft.Extensions.Logging.ILogger Logger { get; }
		private Infrastructure.Settings.ApplicationSettings ApplicationSettings { get; }
		private PasswordHashService PasswordHashService { get; }
		private Tenancy.TrustedTenantResolver? TenantResolver { get; }
		private Microsoft.AspNetCore.Http.IHttpContextAccessor? HttpContextAccessor { get; }
		#endregion /Properties

		#region Methods

		#region GetLockoutKey
		/// <summary>
		/// Failed attempts are counted per submitted username (and per Tenant when resolved, D-118).
		/// The key is stored in the audit trail, so the lockout behaves the same for an existing and
		/// for an unknown username and reveals nothing about the account.
		/// </summary>
		public static string GetLockoutKey(string username)
		{
			return username.Trim().ToLowerInvariant();
		}

		public static string GetLockoutKey(System.Guid? tenantId, string username)
		{
			var normalized = GetLockoutKey(username: username);
			return tenantId is { } id && id != System.Guid.Empty
				? $"{id:D}:{normalized}"
				: normalized;
		}
		#endregion /GetLockoutKey

		#region IsTemporarilyLockedAsync
		public async Task<bool> IsTemporarilyLockedAsync(string lockoutKey, System.Guid? tenantId = null)
		{
			var windowStartUtc =
				System.DateTime.UtcNow.Subtract(value: FailureWindow);

			var query = DatabaseContext.SecurityAuditEvents
				.Where(current => current.EventType == LoginFailedEvent)
				.Where(current => current.EntityId == lockoutKey)
				.Where(current => current.OccurredAtUtc >= windowStartUtc);

			if (tenantId is { } tid && tid != System.Guid.Empty)
			{
				query = query.Where(current => current.TenantId == tid);
			}

			var failedAttempts = await query.CountAsync();

			return failedAttempts >= MaxFailedAttempts;
		}
		#endregion /IsTemporarilyLockedAsync

		#region AuthenticateAsync
		public async Task<LoginResult> AuthenticateAsync
			(string? username, string? password, string? userIP, System.Guid? resolvedTenantId = null,
			System.Func<bool, System.Threading.Tasks.Task<bool>>? canCompleteSignIn = null)
		{
			if (string.IsNullOrWhiteSpace(value: username) ||
				string.IsNullOrWhiteSpace(value: password))
			{
				return new LoginResult { Outcome = LoginOutcome.InvalidCredentials, };
			}

			var fixedUsername = username.Trim();
			var auditIP = GetAuditIP(userIP: userIP);

			var effectiveTenantId = resolvedTenantId;
			if (effectiveTenantId is null && TenantResolver is not null)
			{
				var tenantResolution = await TenantResolver.ResolveAsync(HttpContextAccessor?.HttpContext);
				if (tenantResolution.Outcome == Tenancy.TenantResolutionOutcome.Unresolved)
				{
					PasswordHashService.SimulateVerification(password: password);
					return new LoginResult { Outcome = LoginOutcome.InvalidCredentials, };
				}

				effectiveTenantId = tenantResolution.TenantId;
			}

			// **************************************************
			// The infrastructure (master) account of the deployment, configured in
			// ApplicationSettings. It is kept as the bootstrap/administrator path
			// and is distinct from any company or tenant user; its brute-force lockout
			// counter is always installation-global so it never fails open or resets per host.
			// **************************************************
			var isMasterUsernameConfigured =
				!string.IsNullOrWhiteSpace(value: ApplicationSettings.MasterUsername) &&
				!string.IsNullOrWhiteSpace(value: ApplicationSettings.MasterPassword);

			if (isMasterUsernameConfigured &&
				string.Equals(fixedUsername, ApplicationSettings.MasterUsername,
				comparisonType: System.StringComparison.OrdinalIgnoreCase))
			{
				var masterLockoutKey = GetLockoutKey(tenantId: null, username: fixedUsername);

				if (await IsTemporarilyLockedAsync(lockoutKey: masterLockoutKey, tenantId: null))
				{
					return new LoginResult { Outcome = LoginOutcome.TemporarilyLocked, };
				}

				// The configured value may be a current-format credential (produced by
				// PasswordHashService) or the legacy Base64 SHA-256 digest that older
				// deployments used. Both are accepted; the configuration itself is never
				// rewritten by the application.
				var masterPasswordOutcome =
					PasswordHashService.Verify
					(storedHash: ApplicationSettings.MasterPassword,
					password: password);

				var isMasterPasswordCorrect =
					masterPasswordOutcome != PasswordVerificationOutcome.Failed;

				if (isMasterPasswordCorrect &&
					masterPasswordOutcome == PasswordVerificationOutcome.SuccessRehashNeeded &&
					!ApplicationSettings.AllowLegacyMasterPasswordHash)
				{
					// The legacy format was switched off by the operator: the correct password
					// is refused like a wrong one. Only the fact is logged, never a value.
					Logger.LogWarning(
						"Infrastructure account sign-in was refused because the configured password uses the legacy SHA-256 format and AllowLegacyMasterPasswordHash is false.");

					isMasterPasswordCorrect = false;
				}

				if (isMasterPasswordCorrect)
				{
					// Apply the same verified-account policy used for company users before any
					// success audit is written. The callback receives a server-derived account kind;
					// it must not be inferred from the submitted username or return destination.
					if (canCompleteSignIn is not null && !await canCompleteSignIn(true))
					{
						return new LoginResult { Outcome = LoginOutcome.InvalidCredentials, };
					}

					if (masterPasswordOutcome ==
						PasswordVerificationOutcome.SuccessRehashNeeded)
					{
						// Only the fact of the weak format is logged, never the value.
						Logger.LogWarning(
							"The configured infrastructure account password uses the legacy SHA-256 format. Replace it with a credential produced by the password hasher before production.");
					}

					await WriteAuditEventAsync
						(eventType: LoginSucceededEvent, entityType: MasterEntityType,
						entityId: masterLockoutKey, userId: null, auditIP: auditIP);

					return new LoginResult
					{
						Outcome = LoginOutcome.Succeeded,
						IsInfrastructureMaster = true,
						CredentialStamp =
							SessionValidator.ComputeCredentialStamp(ApplicationSettings.MasterPassword),
					};
				}

				await RegisterFailedAttemptAsync(lockoutKey: masterLockoutKey, auditIP: auditIP, tenantId: null);

				return new LoginResult { Outcome = LoginOutcome.InvalidCredentials, };
			}
			// **************************************************

			var lockoutKey = GetLockoutKey(tenantId: effectiveTenantId, username: fixedUsername);

			if (await IsTemporarilyLockedAsync(lockoutKey: lockoutKey, tenantId: effectiveTenantId))
			{
				return new LoginResult { Outcome = LoginOutcome.TemporarilyLocked, };
			}

			// **************************************************
			Domain.User? user = null;
			if (effectiveTenantId is { } targetTenantId)
			{
				var tenantIsActive = await DatabaseContext.Tenants
					.AsNoTracking()
					.AnyAsync(current => current.Id == targetTenantId && current.IsActive);
				if (tenantIsActive)
				{
					user = await DatabaseContext.Users
						.Include(current => current.Role)
						.Where(current => current.TenantId == targetTenantId)
						.Where(current => current.Username != null)
						.Where(current => current.Username!.ToLower() == fixedUsername.ToLower())
						.FirstOrDefaultAsync();
				}
			}
			else
			{
				var activeTenantCount = await DatabaseContext.Tenants
					.AsNoTracking()
					.Where(current => current.IsActive)
					.Take(2)
					.CountAsync();

				var candidateQuery = DatabaseContext.Users
					.Include(current => current.Role)
					.Where(current => current.Username != null)
					.Where(current => current.Username!.ToLower() == fixedUsername.ToLower())
					.Where(current => current.TenantId == null ||
						DatabaseContext.Tenants.Any(tenant => tenant.Id == current.TenantId && tenant.IsActive));

				// On a multi-tenant database (more than one active Tenant), a tenant-owned user
				// may only sign in through a resolved Tenant; filter for installation-level users
				// (TenantId == null) before Take(2) so tenant rows never hide an installation account.
				if (activeTenantCount > 1)
				{
					candidateQuery = candidateQuery.Where(current => current.TenantId == null);
				}

				var candidates = await candidateQuery
					.Take(2)
					.ToListAsync();

				if (candidates.Count == 1)
				{
					user = candidates[0];
				}
			}
			// **************************************************

			if (user == null)
			{
				// Same work as a wrong password, so a missing account is not faster.
				PasswordHashService.SimulateVerification(password: password);

				await RegisterFailedAttemptAsync(
					lockoutKey: lockoutKey,
					auditIP: auditIP,
					tenantId: effectiveTenantId);

				return new LoginResult { Outcome = LoginOutcome.InvalidCredentials, };
			}

			var auditTenantId = effectiveTenantId ?? user.TenantId;

			var passwordOutcome =
				PasswordHashService.Verify
				(storedHash: user.Password, password: password);

			var isPasswordCorrect =
				passwordOutcome != PasswordVerificationOutcome.Failed;

			if (!isPasswordCorrect)
			{
				await RegisterFailedAttemptAsync
					(lockoutKey: lockoutKey, auditIP: auditIP, userId: user.Id, tenantId: auditTenantId);

				return new LoginResult { Outcome = LoginOutcome.InvalidCredentials, };
			}

			// **************************************************
			// The initial administrator of a provisioning request gets no session until the
			// one-time enrollment has set the real credential (the provisioned password is a
			// random value nobody knows). If a correct password is nevertheless presented
			// while the enrollment is pending, the sign-in is refused with the same generic
			// result as a wrong password, so the account state is not disclosed. The event
			// type differs from LoginFailed, so the refusal does not feed the lockout counter.
			// **************************************************
			var isEnrollmentPending =
				await DatabaseContext.ProvisioningRequestClaims
				.AnyAsync(current => current.AdminUserId == user.Id && current.MustChangePassword);

			if (isEnrollmentPending)
			{
				await WriteAuditEventAsync
					(eventType: LoginDeniedEnrollmentPendingEvent, entityType: UserEntityType,
					entityId: lockoutKey, userId: user.Id, auditIP: auditIP, tenantId: auditTenantId);

				await DatabaseContext.SaveChangesAsync();

				return new LoginResult { Outcome = LoginOutcome.InvalidCredentials, };
			}

			if (user.IsActive == false)
			{
				await WriteAuditEventAsync
					(eventType: LoginDeniedInactiveEvent, entityType: UserEntityType,
					entityId: lockoutKey, userId: user.Id, auditIP: auditIP, tenantId: auditTenantId);

				return new LoginResult
				{
					Outcome = LoginOutcome.AccountIsNotActive,
					User = user,
				};
			}

			// A caller may enforce deployment policy after password verification but before any
			// success-side state is persisted. A denied sign-in must not create a session or success audit.
			// The verified account kind is passed in so a policy can distinguish the infrastructure
			// operator from a company account; it is never derived from client input. The infrastructure
			// branch invokes this same policy with true before its success audit; this branch is specifically
			// the company-user path.
			const bool isInfrastructureMaster = false;
			if (canCompleteSignIn is not null && !await canCompleteSignIn(isInfrastructureMaster))
			{
				return new LoginResult { Outcome = LoginOutcome.InvalidCredentials, };
			}

			// **************************************************
			// Successful sign-in: the login is recorded without any credential.
			// **************************************************
			user.LastLoginDateTime = Dtat.Utility.Now;

			// A credential in the legacy SHA-256 format is upgraded in place after a
			// successful sign-in. The password itself is known only here, so this is the
			// only point where the upgrade can happen without asking the user again.
			if (passwordOutcome == PasswordVerificationOutcome.SuccessRehashNeeded)
			{
				user.Password =
					PasswordHashService.Hash(password: password!);
			}

			var loginLog = new Domain.LoginLog
				(userId: user.Id, userIP: NormalizeLoginLogIP(userIP: userIP));

			await DatabaseContext.LoginLogs.AddAsync(entity: loginLog);

			// D-069: every successful sign-in of a normal user gets one server-side session
			// row. Its identifier becomes the SessionId claim of the cookie and is
			// re-validated on every request, so revoking the row ends exactly this device's
			// access on its next request. No IP address and no user agent are stored here;
			// connection metadata stays in the audit events.
			var nowUtc = System.DateTime.UtcNow;

			var userSession = new Domain.UserSession
			{
				UserId = user.Id,
				CreatedAtUtc = nowUtc,
				LastSeenAtUtc = nowUtc,
			};

			await DatabaseContext.UserSessions.AddAsync(entity: userSession);

			var userTenantActive = user.TenantId is not { } userTenantId ||
				await DatabaseContext.Tenants
					.AsNoTracking()
					.AnyAsync(tenant => tenant.Id == userTenantId && tenant.IsActive);

			List<System.Guid> activeCompanyIds;
			if (!userTenantActive)
			{
				activeCompanyIds = [];
			}
			else
			{
				var membershipsQuery = DatabaseContext.UserCompanyMemberships
					.AsNoTracking()
					.Where(current => current.UserId == user.Id)
					.Where(current => current.IsActive)
					.Where(current => current.Company.IsActive)
					.Where(current => current.Role != null && current.Role.IsActive);

				membershipsQuery = user.TenantId is { } tid
					? membershipsQuery.Where(current => current.Company.TenantId == tid)
					: membershipsQuery.Where(current => current.Company.TenantId == null);

				activeCompanyIds = await membershipsQuery
					.Select(current => current.CompanyId)
					.Distinct()
					.ToListAsync();
			}

			await WriteAuditEventAsync
				(eventType: LoginSucceededEvent, entityType: UserEntityType,
				entityId: lockoutKey, userId: user.Id, auditIP: auditIP, tenantId: auditTenantId);

			await DatabaseContext.SaveChangesAsync();
			// **************************************************

			return new LoginResult
			{
				Outcome = LoginOutcome.Succeeded,
				User = user,
				ActiveCompanyIds = activeCompanyIds,
				// Computed after a possible rehash, so the stamp matches the stored value.
				CredentialStamp = SessionValidator.ComputeCredentialStamp(user.Password),
				SessionId = userSession.Id,
			};
		}
		#endregion /AuthenticateAsync

		#region RegisterFailedAttemptAsync
		private async Task RegisterFailedAttemptAsync
			(string lockoutKey, string auditIP, System.Guid? userId = null, System.Guid? tenantId = null)
		{
			await WriteAuditEventAsync
				(eventType: LoginFailedEvent, entityType: UserEntityType,
				entityId: lockoutKey, userId: userId, auditIP: auditIP, tenantId: tenantId);

			await DatabaseContext.SaveChangesAsync();
		}
		#endregion /RegisterFailedAttemptAsync

		#region WriteAuditEventAsync
		private async Task WriteAuditEventAsync
			(string eventType, string entityType, string entityId,
			System.Guid? userId, string auditIP, System.Guid? tenantId = null)
		{
			// The audit trail never contains a password, a hash or a token.
			var auditEvent = new Domain.SecurityAuditEvent
			{
				EventType = eventType,
				EntityType = entityType,
				EntityId = entityId,
				UserId = userId,
				TenantId = tenantId,
				IpAddress = auditIP,
				OccurredAtUtc = System.DateTime.UtcNow,
				CorrelationId = System.Diagnostics.Activity.Current?.Id,
			};

			await DatabaseContext.SecurityAuditEvents.AddAsync(entity: auditEvent);

			Logger.LogInformation
				("Sign-in audit event {EventType} for {EntityType} '{EntityId}' from {IP}.",
				eventType, entityType, entityId, auditIP);
		}
		#endregion /WriteAuditEventAsync

		#region IsFixedTimeEqual
		/// <summary>
		/// Compares two Base64 digests without an early exit, so that the length of
		/// the shared prefix is not measurable. The implementation lives in
		/// <see cref="PasswordHashService" /> and is kept here for callers and tests
		/// that use the authentication service directly.
		/// </summary>
		public static bool IsFixedTimeEqual(string? left, string? right)
		{
			return PasswordHashService.IsFixedTimeEqual(left: left, right: right);
		}
		#endregion /IsFixedTimeEqual

		#region GetAuditIP
		public static string GetAuditIP(string? userIP)
		{
			if (string.IsNullOrWhiteSpace(value: userIP))
			{
				return UnknownUserIP;
			}

			return userIP.Length <= 50 ? userIP : userIP.Substring(startIndex: 0, length: 50);
		}
		#endregion /GetAuditIP

		#region NormalizeLoginLogIP
		/// <summary>
		/// The UserIP column of LoginLogs is an IPv4 varchar(15); an IPv6 address is
		/// reduced to the IPv4 form when possible and recorded as-is in the audit
		/// trail instead.
		/// </summary>
		public static string NormalizeLoginLogIP(string? userIP)
		{
			if (System.Net.IPAddress.TryParse(ipString: userIP, out var parsed))
			{
				if (parsed.IsIPv4MappedToIPv6)
				{
					parsed = parsed.MapToIPv4();
				}

				if (parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
				{
					return parsed.ToString();
				}
			}

			return UnknownUserIP;
		}
		#endregion /NormalizeLoginLogIP

		#endregion /Methods
	}
}
