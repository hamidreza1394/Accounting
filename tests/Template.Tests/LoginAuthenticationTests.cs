using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Captures the sign-in of the cookie handler. A sign-in produces the authentication
/// cookie; a challenge or a forbid produces none. Both are observable here without an
/// HTTP host, which keeps the tests deterministic.
/// </summary>
internal sealed class CapturingAuthenticationService : IAuthenticationService
{
	public int SignInCount { get; private set; }

	public int ChallengeCount { get; private set; }

	public int SignOutCount { get; private set; }

	public bool ThrowOnSignIn { get; set; }

	public Action? DuringSignIn { get; set; }

	public string? SignInScheme { get; private set; }

	public ClaimsPrincipal? Principal { get; private set; }

	public AuthenticationProperties? Properties { get; private set; }

	public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme)
	{
		return Task.FromResult(AuthenticateResult.NoResult());
	}

	public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
	{
		ChallengeCount++;
		return Task.CompletedTask;
	}

	public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
	{
		return Task.CompletedTask;
	}

	public Task SignInAsync
		(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties)
	{
		SignInCount++;
		SignInScheme = scheme;
		Principal = principal;
		Properties = properties;
		DuringSignIn?.Invoke();
		if (ThrowOnSignIn)
			throw new InvalidOperationException("Simulated cookie issuance failure.");

		return Task.CompletedTask;
	}

	public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
	{
		SignOutCount++;
		return Task.CompletedTask;
	}
}

/// <summary>
/// A real <see cref="UrlHelperBase" /> on a test action context, so the production
/// <c>Url.IsLocalUrl</c> implementation is exercised instead of a stub.
/// </summary>
internal sealed class TestUrlHelper : UrlHelperBase
{
	public TestUrlHelper(ActionContext actionContext) : base(actionContext)
	{
	}

	public override string? Action(UrlActionContext actionContext)
	{
		return null;
	}

	public override string? RouteUrl(UrlRouteContext routeContext)
	{
		return null;
	}
}

/// <summary>
/// TempData storage that survives a request boundary, so Post/Redirect/Get can be
/// asserted the way it behaves in the browser.
/// </summary>
internal sealed class InMemoryTempDataProvider : ITempDataProvider
{
	private IDictionary<string, object?> _data =
		new Dictionary<string, object?>(comparer: StringComparer.Ordinal);

	public IDictionary<string, object?> LoadTempData(HttpContext context)
	{
		return _data;
	}

	public void SaveTempData(HttpContext context, IDictionary<string, object?> values)
	{
		_data = values;
	}
}

/// <summary>
/// The sign-in flow of the login page: what the user sees for every outcome, whether an
/// authentication cookie is issued, and where a successful sign-in is redirected to.
/// </summary>
public sealed class LoginAuthenticationTests
{
	private sealed class StaticLicenseRuntimeStateService(
		Infrastructure.Licensing.LicenseRuntimeStateSnapshot snapshot)
		: Infrastructure.Licensing.ILicenseRuntimeStateService
	{
		public Task<Infrastructure.Licensing.LicenseRuntimeStateSnapshot> ResolveAsync(
			System.Threading.CancellationToken cancellationToken = default) =>
			Task.FromResult(snapshot);
	}

	private sealed class StaticCustomerOperationalControlStateService(
		Infrastructure.VendorCommands.CustomerOperationalControlSnapshot snapshot)
		: Infrastructure.VendorCommands.ICustomerOperationalControlStateService
	{
		public Task<Infrastructure.VendorCommands.CustomerOperationalControlSnapshot> ResolveAsync(
			Guid? companyId = null,
			System.Threading.CancellationToken cancellationToken = default) =>
			Task.FromResult(snapshot);
	}

	#region Harness
	private sealed class Harness : IDisposable
	{
		public Harness
			(string? masterUsername = null, string? masterPassword = null,
			Infrastructure.Licensing.ILicenseRuntimeStateService? licenseStateService = null,
			Infrastructure.VendorCommands.ICustomerOperationalControlStateService? operationalControlStateService = null)
		{
			Authentication = new CapturingAuthenticationService();

			var services = new ServiceCollection()
				.AddSingleton<IAuthenticationService>(implementationInstance: Authentication);
			if (licenseStateService is not null)
			{
				services.AddSingleton(licenseStateService);
			}
			if (operationalControlStateService is not null)
			{
				services.AddSingleton<Microsoft.Extensions.Options.IOptions<Infrastructure.VendorCommands.VendorOperationalCommandConsumerOptions>>(
					Microsoft.Extensions.Options.Options.Create(new Infrastructure.VendorCommands.VendorOperationalCommandConsumerOptions
					{
						Enabled = true,
						ExecuteCommands = true
					}));
				services.AddSingleton<Infrastructure.VendorCommands.ICustomerOperationalControlStateService>(
					operationalControlStateService);
			}
			Services = services.BuildServiceProvider();

			HttpContext =
				new DefaultHttpContext { RequestServices = Services };

			HttpContext.Request.Scheme = "https";
			HttpContext.Request.Host = new HostString(host: "localhost", port: 5001);

			TempDataProvider = new InMemoryTempDataProvider();
			TempData = new TempDataDictionary(context: HttpContext, provider: TempDataProvider);

			DatabaseOptions =
				new DbContextOptionsBuilder<Data.DatabaseContext>()
				.UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
				.Options;

			Database = new Data.DatabaseContext(options: DatabaseOptions);

			Settings =
				new Infrastructure.Settings.ApplicationSettings
				{
					MasterUsername = masterUsername,
					MasterPassword = masterPassword,
				};

			PasswordHashService = new Infrastructure.Security.PasswordHashService();

			AuthenticationService =
				new Infrastructure.Security.AuthenticationService
					(databaseContext: Database,
					logger: NullLogger.Instance,
					applicationSettings: Settings,
					passwordHashService: PasswordHashService);
		}

		public CapturingAuthenticationService Authentication { get; }

		public ServiceProvider Services { get; }

		public DefaultHttpContext HttpContext { get; }

		public InMemoryTempDataProvider TempDataProvider { get; }

		public ITempDataDictionary TempData { get; }

		public DbContextOptions<Data.DatabaseContext> DatabaseOptions { get; }

		public Data.DatabaseContext Database { get; }

		public Infrastructure.Settings.ApplicationSettings Settings { get; }

		public Infrastructure.Security.PasswordHashService PasswordHashService { get; }

		public Infrastructure.Security.AuthenticationService AuthenticationService { get; }

		public Server.Pages.Security.LoginModel CreateModel
			(string? username = null, string? password = null,
			bool rememberMe = false, string? returnUrl = null)
		{
			// A fresh action context per post: the model state of one attempt must not
			// leak into the next one.
			var actionContext =
				new ActionContext
					(httpContext: HttpContext,
					routeData: new RouteData(),
					actionDescriptor: new PageActionDescriptor());

			var pageContext =
				new PageContext(actionContext: actionContext);

			var model =
				new Server.Pages.Security.LoginModel
					(authenticationService: AuthenticationService,
					logger: NullLogger<Server.Pages.Security.LoginModel>.Instance)
				{
					PageContext = pageContext,
					Url = new TestUrlHelper(actionContext: actionContext),
					TempData = TempData,
					ReturnUrl = returnUrl,
					ViewModel =
						new ViewModels.Pages.Account.LoginViewModel
						{
							Username = username,
							Password = password,
							RememberMe = rememberMe,
						},
				};

			// The submitted values are not replayed here, because most scenarios do not
			// need them. A test that has to prove something about the submitted value
			// itself seeds it explicitly with ModelState.SetModelValue, which is the
			// same call the model binder makes.
			return model;
		}

		public Domain.User AddUser
			(string username, string? passwordHash, bool isActive = true)
		{
			var user =
				new Domain.User(emailAddress: $"{username}@example.test")
				{
					Username = username,
					Password = passwordHash,
					IsActive = isActive,
				};

			Database.Users.Add(entity: user);
			Database.SaveChanges();

			return user;
		}

		public IList<string>? GetMessages(string type)
		{
			return TempData[key: type] as IList<string>;
		}

		public void Dispose()
		{
			Database.Dispose();
			Services.Dispose();
		}
	}

	private const string PageError = "PageError";
	private const string PageSuccess = "PageSuccess";
	#endregion /Harness

	#region Pending provisioning enrollment
	[Fact]
	public async Task CorrectPassword_WithAPendingEnrollment_IssuesNoCookie_AndLooksLikeAWrongPassword()
	{
		using var harness = new Harness();
		var user = harness.AddUser
			(username: "first-admin",
			passwordHash: harness.PasswordHashService.Hash(password: "Correct-Password-1"));

		harness.Database.ProvisioningRequestClaims.Add(new Domain.ProvisioningRequestClaim
		{
			RequestId = Guid.NewGuid(),
			AdminUserId = user.Id,
			MustChangePassword = true,
		});
		harness.Database.SaveChanges();

		var model = harness.CreateModel(username: "first-admin", password: "Correct-Password-1");

		var result = await model.OnPostAsync();

		Assert.IsType<PageResult>(result);
		Assert.Equal(0, harness.Authentication.SignInCount);

		var messages = harness.GetMessages(type: PageError);
		Assert.NotNull(messages);
		Assert.Contains(messages, message =>
			message == Resources.Messages.Errors.InvalidUsernameOrPassword);

		Assert.Contains(harness.Database.SecurityAuditEvents, audit =>
			audit.EventType == "LoginDeniedEnrollmentPending" && audit.UserId == user.Id);
		Assert.DoesNotContain(harness.Database.SecurityAuditEvents, audit =>
			audit.EventType == "LoginFailed");
		Assert.Empty(harness.Database.LoginLogs);
	}

	[Fact]
	public async Task CorrectPassword_AfterTheEnrollmentIsCompleted_SignsIn()
	{
		using var harness = new Harness();
		var user = harness.AddUser
			(username: "first-admin",
			passwordHash: harness.PasswordHashService.Hash(password: "Correct-Password-1"));

		harness.Database.ProvisioningRequestClaims.Add(new Domain.ProvisioningRequestClaim
		{
			RequestId = Guid.NewGuid(),
			AdminUserId = user.Id,
			MustChangePassword = false,
		});
		harness.Database.SaveChanges();

		var model = harness.CreateModel(username: "first-admin", password: "Correct-Password-1");

		await model.OnPostAsync();

		Assert.Equal(1, harness.Authentication.SignInCount);
	}
	#endregion /Pending provisioning enrollment

	#region Scenario (a): empty or invalid fields
	[Fact]
	public async Task EmptyFields_ShowTheRequiredMessage_AndIssueNoCookie()
	{
		using var harness = new Harness();
		var model = harness.CreateModel(username: string.Empty, password: string.Empty);

		var result = await model.OnPostAsync();

		Assert.IsType<PageResult>(result);
		Assert.Equal(0, harness.Authentication.SignInCount);

		// The required-field message is shown by the validation summary of the form.
		Assert.True(model.ModelState.ContainsKey(key: string.Empty));

		var summaryErrors = model.ModelState[key: string.Empty]!.Errors;

		Assert.Contains
			(collection: summaryErrors,
			filter: error => error.ErrorMessage ==
				Resources.Messages.Errors.UsernameAndPasswordAreRequired);
	}

	[Fact]
	public async Task EmptyFields_NeverReachTheAuthenticationService()
	{
		using var harness = new Harness();
		var model = harness.CreateModel(username: "  ", password: "   ");

		var result = await model.OnPostAsync();

		Assert.IsType<PageResult>(result);
		Assert.Equal(0, harness.Authentication.SignInCount);
		Assert.Empty(collection: harness.Database.SecurityAuditEvents);
	}

	[Fact]
	public async Task PasswordAboveTheMaximumLength_KeepsTheValidationMessage_AndIssuesNoCookie()
	{
		using var harness = new Harness();
		harness.AddUser
			(username: "dariush",
			passwordHash: harness.PasswordHashService.Hash(password: "Correct-Password-1"));

		var tooLongPassword =
			new string(c: 'a', count: Constants.MaxLength.UserPassword + 1);

		var model =
			harness.CreateModel(username: "dariush", password: tooLongPassword);

		// **************************************************
		// Reproduce what the model binder does before the handler runs: the submitted
		// value is written into the model state, and the real data annotations of the
		// view model add the validation errors.
		//
		// Seeding the value is what makes the "cleared" assertions at the end of this
		// test meaningful: the model state entry is what the input tag helper reads when
		// it redisplays a failed post. Without the seed the raw value would be null from
		// the start, and the assertions could never fail.
		// **************************************************
		const string passwordKey = "ViewModel.Password";

		model.ModelState.SetModelValue
			(key: passwordKey,
			rawValue: tooLongPassword,
			attemptedValue: tooLongPassword);

		AddTheValidationErrorsOfTheViewModel(model: model);

		Assert.False(model.ModelState.IsValid);

		// The seed is really in the model state; otherwise the assertions below would
		// pass for the wrong reason.
		Assert.Equal
			(expected: tooLongPassword,
			actual: model.ModelState[passwordKey]!.RawValue as string);

		Assert.Equal
			(expected: tooLongPassword,
			actual: model.ModelState[passwordKey]!.AttemptedValue);

		var result = await model.OnPostAsync();

		Assert.IsType<PageResult>(result);
		Assert.Equal(0, harness.Authentication.SignInCount);
		Assert.Empty(collection: harness.Database.SecurityAuditEvents);

		// The message of the field survives, so the form is never rendered without an
		// explanation of why the sign-in did not happen.
		Assert.True(model.ModelState.TryGetValue
			(key: passwordKey, out var modelStateEntry));

		Assert.NotEmpty(collection: modelStateEntry!.Errors);

		// The message names the limit that was violated, so the user learns why the
		// sign-in did not happen instead of seeing the form again without an explanation.
		var maximumLength =
			Constants.MaxLength.UserPassword.ToString
				(provider: System.Globalization.CultureInfo.InvariantCulture);

		var renderedMessages =
			string.Join
				(separator: " ",
				values: modelStateEntry.Errors
					.Select(selector: error => error.ErrorMessage));

		Assert.Contains(maximumLength, renderedMessages);

		// The credential itself is not kept: not in the page model, and neither as the
		// raw value nor as the attempted value of the model state entry that the HTML
		// generator reads when it redisplays a failed post.
		Assert.Null(model.ViewModel.Password);
		Assert.Null(modelStateEntry.RawValue);
		Assert.Null(modelStateEntry.AttemptedValue);
	}

	/// <summary>
	/// Runs the real data annotations of the view model and copies the failures into the
	/// model state, exactly as the server-side validation of Razor Pages does before the
	/// page handler is invoked.
	/// </summary>
	private static void AddTheValidationErrorsOfTheViewModel
		(Server.Pages.Security.LoginModel model)
	{
		var validationResults =
			new List<System.ComponentModel.DataAnnotations.ValidationResult>();

		var validationContext =
			new System.ComponentModel.DataAnnotations.ValidationContext
				(instance: model.ViewModel);

		System.ComponentModel.DataAnnotations.Validator.TryValidateObject
			(instance: model.ViewModel,
			validationContext: validationContext,
			validationResults: validationResults,
			validateAllProperties: true);

		foreach (var validationResult in validationResults)
		{
			foreach (var memberName in validationResult.MemberNames)
			{
				model.ModelState.AddModelError
					(key: $"ViewModel.{memberName}",
					errorMessage: validationResult.ErrorMessage ?? string.Empty);
			}
		}
	}
	#endregion

	#region Scenario (b): wrong username or password
	[Fact]
	public async Task UnknownUsername_ShowsTheGenericMessage_AndIssuesNoCookie()
	{
		using var harness = new Harness();
		var model = harness.CreateModel(username: "nobody", password: "whatever");

		var result = await model.OnPostAsync();

		Assert.IsType<PageResult>(result);
		Assert.Equal(0, harness.Authentication.SignInCount);

		var messages = harness.GetMessages(type: PageError);
		Assert.NotNull(messages);
		Assert.Contains
			(expected: Resources.Messages.Errors.InvalidUsernameOrPassword,
			collection: messages!);
	}

	[Fact]
	public async Task WrongPassword_ShowsTheSameGenericMessage_AndIssuesNoCookie()
	{
		using var harness = new Harness();
		var passwordHash = harness.PasswordHashService.Hash(password: "Correct-Password-1");
		harness.AddUser(username: "dariush", passwordHash: passwordHash);

		var model = harness.CreateModel(username: "dariush", password: "Wrong-Password-1");

		var result = await model.OnPostAsync();

		Assert.IsType<PageResult>(result);
		Assert.Equal(0, harness.Authentication.SignInCount);

		var messages = harness.GetMessages(type: PageError);
		Assert.NotNull(messages);

		// The same message for an unknown account and for a wrong password: the
		// response never discloses whether the account exists.
		Assert.Equal
			(expected: Resources.Messages.Errors.InvalidUsernameOrPassword,
			actual: Assert.Single(collection: messages!));
	}

	[Fact]
	public async Task WrongPassword_IsRemovedFromTheResponse()
	{
		using var harness = new Harness();
		var passwordHash = harness.PasswordHashService.Hash(password: "Correct-Password-1");
		harness.AddUser(username: "dariush", passwordHash: passwordHash);

		var model = harness.CreateModel(username: "dariush", password: "Wrong-Password-1");

		await model.OnPostAsync();

		Assert.Null(model.ViewModel.Password);

		// The input tag helper would otherwise read the submitted value back from the
		// model state and write it into the HTML.
		Assert.False(model.ModelState.ContainsKey(key: "ViewModel.Password"));
	}

	[Fact]
	public async Task FailedAttempt_IsRecordedInTheAuditTrail()
	{
		using var harness = new Harness();
		harness.AddUser
			(username: "dariush",
			passwordHash: harness.PasswordHashService.Hash(password: "Correct-Password-1"));

		var model = harness.CreateModel(username: "dariush", password: "Wrong-Password-1");

		await model.OnPostAsync();

		var auditEvent =
			Assert.Single(collection: harness.Database.SecurityAuditEvents.ToList());

		Assert.Equal(expected: "LoginFailed", actual: auditEvent.EventType);
		Assert.Equal(expected: "dariush", actual: auditEvent.EntityId);
	}
	#endregion

	#region Scenario (c): inactive or locked account
	[Fact]
	public async Task InactiveAccount_ShowsItsMessage_AndIssuesNoCookie()
	{
		using var harness = new Harness();

		harness.AddUser
			(username: "dariush",
			passwordHash: harness.PasswordHashService.Hash(password: "Correct-Password-1"),
			isActive: false);

		var model = harness.CreateModel(username: "dariush", password: "Correct-Password-1");

		var result = await model.OnPostAsync();

		Assert.IsType<PageResult>(result);
		Assert.Equal(0, harness.Authentication.SignInCount);

		var messages = harness.GetMessages(type: PageError);
		Assert.NotNull(messages);
		Assert.Contains
			(expected: Resources.Messages.Errors.UserAccountIsNotActive,
			collection: messages!);
	}

	[Fact]
	public async Task InactiveAccount_IsOnlyReportedAfterTheCorrectPassword()
	{
		using var harness = new Harness();

		harness.AddUser
			(username: "dariush",
			passwordHash: harness.PasswordHashService.Hash(password: "Correct-Password-1"),
			isActive: false);

		var model = harness.CreateModel(username: "dariush", password: "Wrong-Password-1");

		await model.OnPostAsync();

		var messages = harness.GetMessages(type: PageError);

		// A wrong password must not reveal that the account is disabled.
		Assert.NotNull(messages);
		Assert.DoesNotContain
			(expected: Resources.Messages.Errors.UserAccountIsNotActive,
			collection: messages!);
		Assert.Contains
			(expected: Resources.Messages.Errors.InvalidUsernameOrPassword,
			collection: messages!);
	}

	[Fact]
	public async Task TooManyFailedAttempts_LockTheSignIn_AndIssueNoCookie()
	{
		using var harness = new Harness();
		harness.AddUser
			(username: "dariush",
			passwordHash: harness.PasswordHashService.Hash(password: "Correct-Password-1"));

		for (var attempt = 0;
			attempt < Infrastructure.Security.AuthenticationService.MaxFailedAttempts;
			attempt++)
		{
			var failedModel =
				harness.CreateModel(username: "dariush", password: "Wrong-Password-1");

			await failedModel.OnPostAsync();
		}

		// The correct password does not help while the sign-in is locked.
		var lockedModel =
			harness.CreateModel(username: "dariush", password: "Correct-Password-1");

		var result = await lockedModel.OnPostAsync();

		Assert.IsType<PageResult>(result);
		Assert.Equal(0, harness.Authentication.SignInCount);

		var messages = harness.GetMessages(type: PageError);
		Assert.NotNull(messages);
		Assert.Contains
			(expected: Resources.Messages.Errors.AccountIsTemporarilyLocked,
			collection: messages!);
	}
	#endregion

	[Fact]
	public async Task ActiveCompanyLogin_ThroughTheRecoveryReturnUrl_IsNotTreatedAsRecoveryOnly()
	{
		// Regression guard for the D-142 admission rule: the "recovery-only" refusal must depend on
		// the installation state AND the account kind, never on the return URL alone. A licensed
		// installation keeps normal company sign-in, including when the browser happens to carry the
		// activation return URL.
		var snapshot = new Infrastructure.Licensing.LicenseRuntimeStateSnapshot(
			Infrastructure.Licensing.LicenseRuntimeState.Active,
			"Dedicated",
			Faranou.Licensing.Contracts.LicenseStatus.Valid,
			null,
			null,
			DateTimeOffset.UtcNow);
		using var harness = new Harness(
			licenseStateService: new StaticLicenseRuntimeStateService(snapshot));
		harness.AddUser(
			username: "active-user",
			passwordHash: harness.PasswordHashService.Hash("Correct-Password-1"));

		var model = harness.CreateModel(
			username: "active-user",
			password: "Correct-Password-1",
			returnUrl: "/licensing/activation");

		await model.OnPostAsync();

		Assert.Equal(1, harness.Authentication.SignInCount);
		Assert.Single(harness.Database.UserSessions);
	}

	[Fact]
	public async Task UnlicensedCompanyLogin_IsDeniedBeforeSessionOrSuccessAuditIsPersisted()
	{
		var snapshot = new Infrastructure.Licensing.LicenseRuntimeStateSnapshot(
			Infrastructure.Licensing.LicenseRuntimeState.Unlicensed,
			"Dedicated",
			null,
			"license_missing",
			null,
			DateTimeOffset.UtcNow);
		using var harness = new Harness(
			licenseStateService: new StaticLicenseRuntimeStateService(snapshot));
		var user = harness.AddUser(
			username: "licensed-user",
			passwordHash: harness.PasswordHashService.Hash("Correct-Password-1"));

		var model = harness.CreateModel(
			username: "licensed-user",
			password: "Correct-Password-1",
			returnUrl: "/licensing/activation");

		var result = await model.OnPostAsync();

		Assert.IsType<PageResult>(result);
		Assert.Equal(StatusCodes.Status403Forbidden, harness.HttpContext.Response.StatusCode);
		Assert.Equal(0, harness.Authentication.SignInCount);
		Assert.Empty(harness.Database.UserSessions);
		Assert.Empty(harness.Database.LoginLogs);
		Assert.DoesNotContain(harness.Database.SecurityAuditEvents,
			audit => audit.EventType == "LoginSucceeded" && audit.UserId == user.Id);
	}

	[Fact]
	public async Task DevelopmentBypassCompanyLogin_UnlicensedButEffectiveDevAccess_SucceedsWithRealCredentials()
	{
		// D-169: the Development bypass is effective runtime access, not a license state. A
		// company account with valid credentials/membership signs in on such a host exactly as
		// before; authentication itself is unchanged (the wrong-password case below still fails).
		var snapshot = new Infrastructure.Licensing.LicenseRuntimeStateSnapshot(
			Infrastructure.Licensing.LicenseRuntimeState.Unlicensed,
			"Dedicated",
			null,
			"license_missing",
			null,
			DateTimeOffset.UtcNow,
			DevelopmentTestBypassEnabled: true);
		Assert.Equal(Infrastructure.Licensing.LicenseRuntimeState.Unlicensed, snapshot.State);
		Assert.Null(snapshot.ValidatedPayload);
		using var harness = new Harness(
			licenseStateService: new StaticLicenseRuntimeStateService(snapshot));
		harness.AddUser(
			username: "dev-bypass-user",
			passwordHash: harness.PasswordHashService.Hash("Correct-Password-1"));

		var model = harness.CreateModel(
			username: "dev-bypass-user",
			password: "Correct-Password-1");

		await model.OnPostAsync();

		Assert.Equal(1, harness.Authentication.SignInCount);
		Assert.Single(harness.Database.UserSessions);
		Assert.Single(harness.Database.LoginLogs);
	}

	[Fact]
	public async Task DevelopmentBypassCompanyLogin_WrongPassword_StillFailsAuthentication()
	{
		var snapshot = new Infrastructure.Licensing.LicenseRuntimeStateSnapshot(
			Infrastructure.Licensing.LicenseRuntimeState.Unlicensed,
			"Dedicated",
			null,
			"license_missing",
			null,
			DateTimeOffset.UtcNow,
			DevelopmentTestBypassEnabled: true);
		using var harness = new Harness(
			licenseStateService: new StaticLicenseRuntimeStateService(snapshot));
		harness.AddUser(
			username: "dev-bypass-user",
			passwordHash: harness.PasswordHashService.Hash("Correct-Password-1"));

		var model = harness.CreateModel(
			username: "dev-bypass-user",
			password: "Wrong-Password-1");

		var result = await model.OnPostAsync();

		// Effective Development access never substitutes for credential verification.
		Assert.IsType<PageResult>(result);
		Assert.Equal(0, harness.Authentication.SignInCount);
		Assert.Empty(harness.Database.UserSessions);
		var messages = harness.GetMessages(type: PageError);
		Assert.Contains(Resources.Messages.Errors.InvalidUsernameOrPassword, messages!);
	}

	[Fact]
	public async Task RestrictedCloudCompanyLogin_IsDeniedBeforeSessionPersistence()
	{
		var snapshot = new Infrastructure.Licensing.LicenseRuntimeStateSnapshot(
			Infrastructure.Licensing.LicenseRuntimeState.Restricted,
			"Cloud",
			Faranou.Licensing.Contracts.LicenseStatus.Restricted,
			null,
			null,
			DateTimeOffset.UtcNow);
		using var harness = new Harness(
			licenseStateService: new StaticLicenseRuntimeStateService(snapshot));
		harness.AddUser(
			username: "cloud-user",
			passwordHash: harness.PasswordHashService.Hash("Correct-Password-1"));

		var model = harness.CreateModel(
			username: "cloud-user",
			password: "Correct-Password-1",
			returnUrl: "/licensing/activation");

		await model.OnPostAsync();

		Assert.Equal(StatusCodes.Status403Forbidden, harness.HttpContext.Response.StatusCode);
		Assert.Equal(0, harness.Authentication.SignInCount);
		Assert.Empty(harness.Database.UserSessions);
		Assert.Empty(harness.Database.LoginLogs);
		Assert.DoesNotContain(harness.Database.SecurityAuditEvents,
			audit => audit.EventType == "LoginSucceeded");
	}

	[Fact]
	public async Task RestrictedDedicatedCompanyLogin_RemainsAvailable()
	{
		var snapshot = new Infrastructure.Licensing.LicenseRuntimeStateSnapshot(
			Infrastructure.Licensing.LicenseRuntimeState.Restricted,
			"Dedicated",
			Faranou.Licensing.Contracts.LicenseStatus.Restricted,
			null,
			null,
			DateTimeOffset.UtcNow);
		using var harness = new Harness(
			licenseStateService: new StaticLicenseRuntimeStateService(snapshot));
		harness.AddUser(
			username: "dedicated-user",
			passwordHash: harness.PasswordHashService.Hash("Correct-Password-1"));

		var model = harness.CreateModel(
			username: "dedicated-user",
			password: "Correct-Password-1");

		await model.OnPostAsync();

		Assert.Equal(1, harness.Authentication.SignInCount);
		Assert.Single(harness.Database.UserSessions);
		Assert.Single(harness.Database.LoginLogs);
		Assert.Contains(harness.Database.SecurityAuditEvents,
			audit => audit.EventType == "LoginSucceeded");
	}

	[Fact]
	public async Task UnlicensedInfrastructureOperatorLogin_RemainsAvailableForActivationAndRecovery()
	{
		// D-142 / D-098: while the installation has no usable license the ONLY admitted sign-in is
		// the Infrastructure operator, and only towards activation/recovery. This guard must not
		// close the operator off from the very surface that installs a license (otherwise the
		// installation could never be activated without an out-of-band unlock).
		var snapshot = new Infrastructure.Licensing.LicenseRuntimeStateSnapshot(
			Infrastructure.Licensing.LicenseRuntimeState.Unlicensed,
			"Dedicated",
			null,
			"license_missing",
			null,
			DateTimeOffset.UtcNow);
		using var harness = new Harness(
			masterUsername: "infra-operator",
			masterPassword: new Infrastructure.Security.PasswordHashService().Hash("Operator-Password-1"),
			licenseStateService: new StaticLicenseRuntimeStateService(snapshot));

		var model = harness.CreateModel(
			username: "infra-operator",
			password: "Operator-Password-1",
			returnUrl: "/licensing/activation");

		var result = await model.OnPostAsync();

		// The operator signs in (the page then redirects to /licensing/activation) and is never
		// refused with the company-account message. No 403 is written for this account.
		Assert.Equal(1, harness.Authentication.SignInCount);
		Assert.IsType<RedirectResult>(result);
		Assert.NotEqual(StatusCodes.Status403Forbidden, harness.HttpContext.Response.StatusCode);
		var messages = harness.GetMessages(type: PageError);
		Assert.True(messages is null ||
			!messages.Any(message => message == Server.Pages.Security.LoginModel.InfrastructureRecoveryOnlyMessage));
	}

	[Fact]
	public async Task OperationallyLockedInstallationAllowsInfrastructureSignInOnlyToExplicitRecovery()
	{
		var lockedSnapshot = new Infrastructure.VendorCommands.CustomerOperationalControlSnapshot(
			InstallationId: "install-login-lock-test",
			InstallationLocked: true,
			CompanyLocked: false,
			LockScope: "installation",
			ActiveLockCommandId: Guid.NewGuid(),
			ActiveLockSequence: 1,
			ActiveLockReasonCode: "security_incident",
			LockedAtUtc: DateTime.UtcNow,
			ActiveCompanyLocks: Array.Empty<Infrastructure.VendorCommands.ActiveCompanyOperationalLock>());
		var operationalControl = new StaticCustomerOperationalControlStateService(lockedSnapshot);

		using var infrastructureHarness = new Harness(
			masterUsername: "infra-operator",
			masterPassword: new Infrastructure.Security.PasswordHashService().Hash("Operator-Password-1"),
			operationalControlStateService: operationalControl);
		var recoveryModel = infrastructureHarness.CreateModel(
			username: "infra-operator",
			password: "Operator-Password-1",
			returnUrl: "/licensing/operational-commands");
		infrastructureHarness.HttpContext.Request.Path = "/Account/Login";
		infrastructureHarness.HttpContext.Request.QueryString =
			QueryString.Create("ReturnUrl", "/licensing/operational-commands");

		var recoveryResult = await recoveryModel.OnPostAsync();

		Assert.Equal(1, infrastructureHarness.Authentication.SignInCount);
		Assert.Equal("/licensing/operational-commands", Assert.IsType<RedirectResult>(recoveryResult).Url);
		Assert.Empty(infrastructureHarness.Database.UserSessions);

		using var companyHarness = new Harness(operationalControlStateService: operationalControl);
		var companyUser = companyHarness.AddUser(
			username: "company-user",
			passwordHash: companyHarness.PasswordHashService.Hash("Correct-Password-1"));
		var companyModel = companyHarness.CreateModel(
			username: "company-user",
			password: "Correct-Password-1",
			returnUrl: "/licensing/operational-commands");
		companyHarness.HttpContext.Request.Path = "/Account/Login";
		companyHarness.HttpContext.Request.QueryString =
			QueryString.Create("ReturnUrl", "/licensing/operational-commands");

		var companyResult = await companyModel.OnPostAsync();

		Assert.IsType<PageResult>(companyResult);
		Assert.Equal(StatusCodes.Status403Forbidden, companyHarness.HttpContext.Response.StatusCode);
		Assert.Equal(0, companyHarness.Authentication.SignInCount);
		Assert.Empty(companyHarness.Database.UserSessions);
		Assert.Empty(companyHarness.Database.LoginLogs);
		Assert.DoesNotContain(companyHarness.Database.SecurityAuditEvents,
			audit => audit.EventType == "LoginSucceeded" && audit.UserId == companyUser.Id);
	}

	[Fact]
	public async Task OperationallyLockedInstallationRequiresRecoveryQueryAndPostedReturnUrlToMatch()
	{
		var lockedSnapshot = new Infrastructure.VendorCommands.CustomerOperationalControlSnapshot(
			InstallationId: "install-login-lock-test",
			InstallationLocked: true,
			CompanyLocked: false,
			LockScope: "installation",
			ActiveLockCommandId: Guid.NewGuid(),
			ActiveLockSequence: 1,
			ActiveLockReasonCode: "security_incident",
			LockedAtUtc: DateTime.UtcNow,
			ActiveCompanyLocks: Array.Empty<Infrastructure.VendorCommands.ActiveCompanyOperationalLock>());

		foreach (var (queryReturnUrl, formReturnUrl) in new[]
		{
			("/licensing/operational-commands", "/"),
			("/", "/licensing/operational-commands")
		})
		{
			using var harness = new Harness(
				masterUsername: "infra-operator",
				masterPassword: new Infrastructure.Security.PasswordHashService().Hash("Operator-Password-1"),
				operationalControlStateService: new StaticCustomerOperationalControlStateService(lockedSnapshot));
			var model = harness.CreateModel(
				username: "infra-operator",
				password: "Operator-Password-1",
				returnUrl: formReturnUrl);
			harness.HttpContext.Request.Path = "/Account/Login";
			harness.HttpContext.Request.QueryString = QueryString.Create("ReturnUrl", queryReturnUrl);

			var result = await model.OnPostAsync();

			Assert.IsType<PageResult>(result);
			Assert.Equal(StatusCodes.Status403Forbidden, harness.HttpContext.Response.StatusCode);
			Assert.Equal(0, harness.Authentication.SignInCount);
			Assert.Empty(harness.Database.UserSessions);
		}
	}

	[Fact]
	public async Task OperationallyLockedInstallationDoesNotGiveInfrastructureAGeneralSignInBypass()
	{
		var lockedSnapshot = new Infrastructure.VendorCommands.CustomerOperationalControlSnapshot(
			InstallationId: "install-login-lock-test",
			InstallationLocked: true,
			CompanyLocked: false,
			LockScope: "installation",
			ActiveLockCommandId: Guid.NewGuid(),
			ActiveLockSequence: 1,
			ActiveLockReasonCode: "security_incident",
			LockedAtUtc: DateTime.UtcNow,
			ActiveCompanyLocks: Array.Empty<Infrastructure.VendorCommands.ActiveCompanyOperationalLock>());
		using var harness = new Harness(
			masterUsername: "infra-operator",
			masterPassword: new Infrastructure.Security.PasswordHashService().Hash("Operator-Password-1"),
			operationalControlStateService: new StaticCustomerOperationalControlStateService(lockedSnapshot));
		var model = harness.CreateModel(
			username: "infra-operator",
			password: "Operator-Password-1",
			returnUrl: "/");
		harness.HttpContext.Request.Path = "/Account/Login";
		harness.HttpContext.Request.QueryString = QueryString.Create("ReturnUrl", "/");

		var result = await model.OnPostAsync();

		Assert.IsType<PageResult>(result);
		Assert.Equal(StatusCodes.Status403Forbidden, harness.HttpContext.Response.StatusCode);
		Assert.Equal(0, harness.Authentication.SignInCount);
		Assert.Empty(harness.Database.UserSessions);
	}

	#region Scenario (d): successful sign-in
	[Fact]
	public async Task ValidCredentials_IssueTheCookie_AndRedirectToTheWorkContextSelection()
	{
		using var harness = new Harness();
		harness.AddUser
			(username: "dariush",
			passwordHash: harness.PasswordHashService.Hash(password: "Correct-Password-1"));

		var model = harness.CreateModel(username: "dariush", password: "Correct-Password-1");

		var result = await model.OnPostAsync();

		var redirect = Assert.IsType<RedirectResult>(result);
		Assert.Equal
			(expected: Server.Pages.Security.LoginModel.WorkContextAppPath,
			actual: redirect.Url);

		Assert.Equal(expected: 1, actual: harness.Authentication.SignInCount);
		Assert.Equal
			(expected: Infrastructure.Security.Utility.AuthenticationScheme,
			actual: harness.Authentication.SignInScheme);

		Assert.NotNull(harness.Authentication.Principal);
		Assert.Equal
			(expected: "dariush",
			actual: harness.Authentication.Principal!.Identity!.Name);

		Assert.False(harness.Authentication.Properties!.IsPersistent);
	}

	[Fact]
	public async Task CookieIssuanceFailure_CreatesNoSessionOrSuccessRecords_EvenAfterLaterSave()
	{
		using var harness = new Harness();
		var legacyHash = Dtat.Security.Hashing.GetSha256("Correct-Password-1");
		var user = harness.AddUser("cookie-failure", legacyHash);
		harness.Authentication.ThrowOnSignIn = true;
		harness.Authentication.DuringSignIn = () => Assert.Empty(harness.Database.UserSessions);
		var model = harness.CreateModel("cookie-failure", "Correct-Password-1");

		Assert.IsType<PageResult>(await model.OnPostAsync());
		Assert.Equal(1, harness.Authentication.SignInCount);
		Assert.Equal(1, harness.Authentication.SignOutCount);
		Assert.Empty(harness.Database.UserSessions);
		Assert.Empty(harness.Database.LoginLogs);
		Assert.DoesNotContain(harness.Database.SecurityAuditEvents, item => item.EventType == "LoginSucceeded");
		Assert.Equal(legacyHash, user.Password);
		Assert.Null(user.LastLoginDateTime);
		Assert.Null(model.ViewModel.Password);

		// Even a later SaveChanges on the scoped context cannot persist a pending session.
		await harness.Database.SaveChangesAsync();
		Assert.Empty(harness.Database.UserSessions);
		using var services = new ServiceCollection().AddSingleton(harness.Database).BuildServiceProvider();
		Assert.False(await Infrastructure.Security.SessionValidator.IsSessionValidAsync(
			harness.Authentication.Principal!, services, default));
	}

	[Fact]
	public async Task CookieIssuanceSuccess_PersistsSessionOnlyAfterIssuance()
	{
		using var harness = new Harness();
		var user = harness.AddUser("cookie-success", harness.PasswordHashService.Hash("Correct-Password-1"));
		harness.Authentication.DuringSignIn = () => Assert.Empty(harness.Database.UserSessions);

		Assert.IsType<RedirectResult>(await harness.CreateModel("cookie-success", "Correct-Password-1").OnPostAsync());
		var session = Assert.Single(harness.Database.UserSessions);
		Assert.Equal(user.Id, session.UserId);
		Assert.Equal(session.Id, Infrastructure.Tenancy.WorkContextCookie.GetSessionId(harness.Authentication.Principal));
		Assert.Equal(0, harness.Authentication.SignOutCount);
	}

	[Fact]
	public async Task NoCompanyOrFiscalPeriod_CredentialsIssueARealRevocableUserSession()
	{
		using var harness = new Harness();
		var user = harness.AddUser("independent-user", harness.PasswordHashService.Hash("Correct-Password-1"));
		var model = harness.CreateModel("independent-user", "Correct-Password-1");

		Assert.Empty(harness.Database.Companies);
		Assert.Empty(harness.Database.FiscalPeriods);
		Assert.Empty(harness.Database.UserCompanyMemberships);
		Assert.IsType<RedirectResult>(await model.OnPostAsync());

		var principal = Assert.IsType<ClaimsPrincipal>(harness.Authentication.Principal);
		var session = Assert.Single(harness.Database.UserSessions);
		Assert.Equal(user.Id, session.UserId);
		Assert.NotEqual(Guid.Empty, session.Id);
		Assert.Equal(session.Id, Infrastructure.Tenancy.WorkContextCookie.GetSessionId(principal));
		Assert.Empty(principal.FindAll("CompanyId"));
		Assert.Empty(principal.FindAll("FiscalPeriodId"));
		Assert.Empty(principal.FindAll("TenantId"));
		Assert.Empty(principal.FindAll("ScopeId"));

		using var services = new ServiceCollection()
			.AddSingleton(harness.Database)
			.BuildServiceProvider();
		Assert.True(await Infrastructure.Security.SessionValidator.IsSessionValidAsync(principal, services, default));

		// A session belonging to someone else, or one revoked after login, is never valid.
		session.UserId = Guid.NewGuid();
		await harness.Database.SaveChangesAsync();
		Assert.False(await Infrastructure.Security.SessionValidator.IsSessionValidAsync(principal, services, default));
		session.UserId = user.Id;
		session.RevokedAtUtc = DateTime.UtcNow;
		session.RevocationReasonCode = "self_revoked";
		await harness.Database.SaveChangesAsync();
		Assert.False(await Infrastructure.Security.SessionValidator.IsSessionValidAsync(principal, services, default));
	}

	[Theory]
	[InlineData("missing-user")]
	[InlineData("empty-user")]
	[InlineData("missing-session")]
	[InlineData("empty-session")]
	[InlineData("missing-stamp")]
	public void IncompleteSuccessfulUserResult_CannotBuildAPrincipal(string invalidPart)
	{
		using var harness = new Harness();
		var user = new Domain.User("incomplete-user@example.test") { Username = "incomplete-user" };
		if (invalidPart == "empty-user")
			user.SetId(Guid.Empty);
		var result = new Infrastructure.Security.LoginResult
		{
			Outcome = Infrastructure.Security.LoginOutcome.Succeeded,
			User = invalidPart == "missing-user" ? null : user,
			SessionId = invalidPart == "missing-session" ? null : invalidPart == "empty-session" ? Guid.Empty : Guid.NewGuid(),
			CredentialStamp = invalidPart == "missing-stamp" ? null : "stamp",
		};
		var method = typeof(Server.Pages.Security.LoginModel).GetMethod("BuildClaimsPrincipal",
			System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

		var exception = Assert.Throws<System.Reflection.TargetInvocationException>(() =>
			method.Invoke(harness.CreateModel(username: "incomplete-user"), [result]));
		Assert.IsType<InvalidOperationException>(exception.InnerException);
		Assert.Equal(0, harness.Authentication.SignInCount);
	}

	[Fact]
	public async Task SuccessfulSignIn_IssuesTheUserIdentifier_AndNoCompanyClaims()
	{
		using var harness = new Harness();
		var user = harness.AddUser
			(username: "dariush",
			passwordHash: harness.PasswordHashService.Hash(password: "Correct-Password-1"));

		var model = harness.CreateModel(username: "dariush", password: "Correct-Password-1");

		await model.OnPostAsync();

		var principal = harness.Authentication.Principal!;

		Assert.Equal
			(expected: user.Id.ToString(),
			actual: principal.FindFirst(type: ClaimTypes.NameIdentifier)?.Value);

		// Company access is resolved from the database on each request; a company claim
		// in the cookie would outlive a revoked membership.
		Assert.Empty(principal.FindAll(type: "TenantId"));
		Assert.Equal(expected: user.Id, actual: Infrastructure.Tenancy.CompanyAccessService.GetUserId(principal));
	}

	[Fact]
	public async Task SuccessfulSignIn_AddsNoPageSuccessMessage()
	{
		using var harness = new Harness();
		harness.AddUser
			(username: "dariush",
			passwordHash: harness.PasswordHashService.Hash(password: "Correct-Password-1"));

		var model = harness.CreateModel(username: "dariush", password: "Correct-Password-1");

		await model.OnPostAsync();

		Assert.Null(harness.GetMessages(type: PageSuccess));
	}

	[Fact]
	public async Task RememberMe_KeepsAPersistentCookie()
	{
		using var harness = new Harness();
		harness.AddUser
			(username: "dariush",
			passwordHash: harness.PasswordHashService.Hash(password: "Correct-Password-1"));

		var model =
			harness.CreateModel
				(username: "dariush", password: "Correct-Password-1", rememberMe: true);

		await model.OnPostAsync();

		Assert.True(harness.Authentication.Properties!.IsPersistent);
	}

	[Fact]
	public async Task SuccessfulSignIn_RecordsTheLoginLogAndTheLastLogin()
	{
		using var harness = new Harness();
		var user =
			harness.AddUser
				(username: "dariush",
				passwordHash: harness.PasswordHashService.Hash(password: "Correct-Password-1"));

		var model = harness.CreateModel(username: "dariush", password: "Correct-Password-1");

		await model.OnPostAsync();

		var storedUser = harness.Database.Users.Single();
		Assert.NotNull(storedUser.LastLoginDateTime);
		Assert.True(storedUser.Id == user.Id);

		Assert.Single(collection: harness.Database.LoginLogs.ToList());

		var auditEvent =
			Assert.Single(collection: harness.Database.SecurityAuditEvents.ToList());

		Assert.Equal(expected: "LoginSucceeded", actual: auditEvent.EventType);
	}

	[Fact]
	public async Task SuccessfulSignIn_ClearsTheSubmittedPassword()
	{
		using var harness = new Harness();
		harness.AddUser
			(username: "dariush",
			passwordHash: harness.PasswordHashService.Hash(password: "Correct-Password-1"));

		var model = harness.CreateModel(username: "dariush", password: "Correct-Password-1");

		await model.OnPostAsync();

		Assert.Null(model.ViewModel.Password);
		Assert.False(model.ModelState.ContainsKey(key: "ViewModel.Password"));
	}

	[Fact]
	public async Task LegacyCredential_StillSignsIn_AndIsUpgraded()
	{
		using var harness = new Harness();

		// A credential written by the previous implementation: Base64 SHA-256.
		var legacyHash = Dtat.Security.Hashing.GetSha256(text: "Legacy-Password-1");
		harness.AddUser(username: "legacy", passwordHash: legacyHash);

		var model = harness.CreateModel(username: "legacy", password: "Legacy-Password-1");

		var result = await model.OnPostAsync();

		Assert.IsType<RedirectResult>(result);
		Assert.Equal(expected: 1, actual: harness.Authentication.SignInCount);

		var storedUser = harness.Database.Users.Single();
		Assert.NotEqual(expected: legacyHash, actual: storedUser.Password);
		Assert.False
			(Infrastructure.Security.PasswordHashService
				.IsLegacySha256Hash(value: storedUser.Password));

		// The upgraded credential is a real credential: the next sign-in works with it.
		Assert.Equal
			(expected: Infrastructure.Security.PasswordVerificationOutcome.Success,
			actual: harness.PasswordHashService.Verify
				(storedHash: storedUser.Password, password: "Legacy-Password-1"));
	}

	[Fact]
	public async Task MasterAccount_SignsIn_WithTheInfrastructureClaims()
	{
		using var harness = new Harness();

		var hashService = new Infrastructure.Security.PasswordHashService();

		harness.Settings.MasterUsername = "master";
		harness.Settings.MasterPassword = hashService.Hash(password: "Master-Password-1");

		var model = harness.CreateModel(username: "master", password: "Master-Password-1");

		var result = await model.OnPostAsync();

		Assert.IsType<RedirectResult>(result);
		Assert.Equal(expected: 1, actual: harness.Authentication.SignInCount);

		var principal = harness.Authentication.Principal!;

		Assert.Contains
			(expected: "Infrastructure",
			collection: principal.FindAll(type: "AccountKind").Select(selector: claim => claim.Value));

		Assert.True(principal.IsInRole(role: Constants.Role.Admin));
	}

	[Fact]
	public async Task MasterAccount_WithALegacyConfiguredDigest_StillSignsIn()
	{
		using var harness = new Harness();

		harness.Settings.MasterUsername = "master";
		harness.Settings.MasterPassword = Dtat.Security.Hashing.GetSha256(text: "Master-Password-1");

		var model = harness.CreateModel(username: "master", password: "Master-Password-1");

		var result = await model.OnPostAsync();

		Assert.IsType<RedirectResult>(result);
		Assert.Equal(expected: 1, actual: harness.Authentication.SignInCount);
	}
	#endregion

	#region ReturnUrl
	[Fact]
	public async Task LocalReturnUrl_IsFollowed()
	{
		using var harness = new Harness();
		harness.AddUser
			(username: "dariush",
			passwordHash: harness.PasswordHashService.Hash(password: "Correct-Password-1"));

		var model =
			harness.CreateModel
				(username: "dariush", password: "Correct-Password-1",
				returnUrl: "/account/profile");

		var result = await model.OnPostAsync();

		var redirect = Assert.IsType<RedirectResult>(result);
		Assert.Equal(expected: "/account/profile", actual: redirect.Url);
	}

	[Theory]
	[InlineData("https://evil.example/steal")]
	[InlineData("//evil.example/steal")]
	[InlineData("http://localhost.evil.example/")]
	[InlineData("\\\\evil.example")]
	public async Task ExternalReturnUrl_IsNeverFollowed(string returnUrl)
	{
		using var harness = new Harness();
		harness.AddUser
			(username: "dariush",
			passwordHash: harness.PasswordHashService.Hash(password: "Correct-Password-1"));

		var model =
			harness.CreateModel
				(username: "dariush", password: "Correct-Password-1", returnUrl: returnUrl);

		var result = await model.OnPostAsync();

		// The sign-in still succeeds, but the browser goes to the default destination.
		var redirect = Assert.IsType<RedirectResult>(result);
		Assert.Equal
			(expected: Server.Pages.Security.LoginModel.WorkContextAppPath,
			actual: redirect.Url);
	}
	#endregion

	#region Failure of the infrastructure
	[Fact]
	public async Task DatabaseFailure_ShowsAGenericMessage_AndIssuesNoCookie()
	{
		using var harness = new Harness();

		// A disposed context fails every query, which stands for any infrastructure
		// error of the sign-in path.
		harness.Database.Dispose();

		var model = harness.CreateModel(username: "dariush", password: "Correct-Password-1");

		var result = await model.OnPostAsync();

		Assert.IsType<PageResult>(result);
		Assert.Equal(0, harness.Authentication.SignInCount);

		var messages = harness.GetMessages(type: PageError);
		Assert.NotNull(messages);
		Assert.Contains
			(expected: Resources.Messages.Errors.UnexpectedError,
			collection: messages!);
	}
	#endregion
}

/// <summary>
/// The credential format of the application: new credentials are produced by the
/// standard ASP.NET Core hasher, and credentials of the legacy format keep working.
/// </summary>
public sealed class PasswordHashServiceTests
{
	private readonly Infrastructure.Security.PasswordHashService _service = new();

	[Fact]
	public void Hash_ProducesACredentialOfTheCurrentFormat()
	{
		var hash = _service.Hash(password: "C0rrect-Phrase-1405!");

		Assert.False(Infrastructure.Security.PasswordHashService.IsLegacySha256Hash(value: hash));
		Assert.True(hash.Length <= Constants.FixedLength.PasswordHash);
		Assert.Equal
			(expected: Infrastructure.Security.PasswordVerificationOutcome.Success,
			actual: _service.Verify(storedHash: hash, password: "C0rrect-Phrase-1405!"));
	}

	[Fact]
	public void Hash_UsesAFreshSaltForEveryCredential()
	{
		var first = _service.Hash(password: "C0rrect-Phrase-1405!");
		var second = _service.Hash(password: "C0rrect-Phrase-1405!");

		Assert.NotEqual(expected: first, actual: second);

		Assert.Equal
			(expected: Infrastructure.Security.PasswordVerificationOutcome.Success,
			actual: _service.Verify(storedHash: first, password: "C0rrect-Phrase-1405!"));

		Assert.Equal
			(expected: Infrastructure.Security.PasswordVerificationOutcome.Success,
			actual: _service.Verify(storedHash: second, password: "C0rrect-Phrase-1405!"));
	}

	[Fact]
	public void Verify_RejectsAWrongPassword()
	{
		var hash = _service.Hash(password: "C0rrect-Phrase-1405!");

		Assert.Equal
			(expected: Infrastructure.Security.PasswordVerificationOutcome.Failed,
			actual: _service.Verify(storedHash: hash, password: "c0rrect-phrase-1405!"));
	}

	[Fact]
	public void Verify_AcceptsALegacyDigest_AndAsksForARehash()
	{
		var legacyHash = Dtat.Security.Hashing.GetSha256(text: "Legacy-Password-1");

		Assert.True
			(Infrastructure.Security.PasswordHashService.IsLegacySha256Hash(value: legacyHash));

		Assert.Equal
			(expected: Infrastructure.Security.PasswordVerificationOutcome.SuccessRehashNeeded,
			actual: _service.Verify(storedHash: legacyHash, password: "Legacy-Password-1"));

		Assert.Equal
			(expected: Infrastructure.Security.PasswordVerificationOutcome.Failed,
			actual: _service.Verify(storedHash: legacyHash, password: "Legacy-Password-2"));
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("not-a-credential")]
	[InlineData("0000000000000000000000000000000000000000000=")]
	public void Verify_RejectsAnEmptyOrMalformedCredential(string? storedHash)
	{
		Assert.Equal
			(expected: Infrastructure.Security.PasswordVerificationOutcome.Failed,
			actual: _service.Verify(storedHash: storedHash, password: "whatever"));
	}

	[Fact]
	public void IsLegacySha256Hash_DoesNotConfuseTheCurrentFormat()
	{
		var current = _service.Hash(password: "C0rrect-Phrase-1405!");

		Assert.False
			(Infrastructure.Security.PasswordHashService.IsLegacySha256Hash(value: current));
	}

	[Fact]
	public void LegacyVerification_PaysTheCostClassOfTheCurrentFormat()
	{
		var legacyHash = Dtat.Security.Hashing.GetSha256(text: "Legacy-Password-1");
		var currentHash = _service.Hash(password: "C0rrect-Phrase-1405!");

		// Warm up the JIT and the PBKDF2 path, so the first measurement is not the one
		// that pays for the initialisation.
		_service.SimulateVerification(password: "warm-up-password");
		_service.Verify(storedHash: currentHash, password: "warm-up-password");
		_service.Verify(storedHash: legacyHash, password: "warm-up-password");

		var dummyCost = MeasureMinimumCost
			(action: () => _service.SimulateVerification(password: "Legacy-Password-1"));

		var legacySuccessCost = MeasureMinimumCost
			(action: () => _service.Verify
				(storedHash: legacyHash, password: "Legacy-Password-1"));

		var legacyFailureCost = MeasureMinimumCost
			(action: () => _service.Verify
				(storedHash: legacyHash, password: "Legacy-Password-2"));

		// A legacy digest on its own is a single SHA-256, which is about four orders of
		// magnitude cheaper than the dummy PBKDF2 of the unknown-username path. The
		// threshold is deliberately generous: it asserts the cost class of the two paths,
		// not an equality of their durations.
		var minimumAcceptedCost = dummyCost / 5;

		Assert.True
			(condition: legacySuccessCost >= minimumAcceptedCost,
			userMessage: $"A matching legacy digest was verified in {legacySuccessCost} ticks, the dummy PBKDF2 needed {dummyCost}.");

		Assert.True
			(condition: legacyFailureCost >= minimumAcceptedCost,
			userMessage: $"A non-matching legacy digest was verified in {legacyFailureCost} ticks, the dummy PBKDF2 needed {dummyCost}.");
	}

	/// <summary>
	/// Returns the cheapest of a few runs: noise and scheduling delays only ever make a
	/// single run slower, never faster.
	/// </summary>
	private static long MeasureMinimumCost(System.Action action, int iterations = 3)
	{
		var minimum = long.MaxValue;

		for (var index = 0; index < iterations; index++)
		{
			var stopwatch = System.Diagnostics.Stopwatch.StartNew();

			action();

			stopwatch.Stop();

			minimum = System.Math.Min(val1: minimum, val2: stopwatch.ElapsedTicks);
		}

		return minimum;
	}
}

/// <summary>
/// The deployment configuration of the sign-in: the cookie options, the middleware order
/// and the protection of the temporary success page.
/// </summary>
public sealed class LoginConfigurationTests
{
	private static string ReadRepositoryFile(string relativePath)
	{
		var directory = new DirectoryInfo(Directory.GetCurrentDirectory());

		while (directory.Parent != null &&
			!File.Exists(Path.Combine(directory.FullName, "Template.sln")))
		{
			directory = directory.Parent;
		}

		Assert.True
			(File.Exists(Path.Combine(directory.FullName, "Template.sln")),
			"Repository root could not be located.");

		var path =
			Path.Combine(directory.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));

		Assert.True(File.Exists(path), $"Expected repository file was not found: {path}");

		return File.ReadAllText(path);
	}

	[Fact]
	public void TheOldSuccessPage_RequiresAnAuthenticatedUser()
	{
		var attribute =
			typeof(Server.Pages.Account.LoginSuccessModel)
			.GetCustomAttributes(inherit: true)
			.OfType<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>()
			.SingleOrDefault();

		Assert.NotNull(attribute);
	}

	[Theory]
	[InlineData("User", "/app/")]
	[InlineData("Infrastructure", "/")]
	[InlineData(null, "/app/")]
	[InlineData("no-principal", "/app/")]
	public void TheDefaultDestination_FollowsTheAccountKind_AndIsAlwaysLocal(string? accountKind, string expected)
	{
		if (accountKind == "no-principal")
		{
			Assert.Equal(expected, Server.Pages.Security.LoginModel.GetDefaultDestination(principal: null));
			return;
		}

		var claims = new List<Claim>();
		if (accountKind != null)
		{
			claims.Add(new Claim("AccountKind", accountKind));
		}
		var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));

		var destination = Server.Pages.Security.LoginModel.GetDefaultDestination(principal: principal);

		Assert.Equal(expected, destination);
		Assert.StartsWith("/", destination);
		Assert.False(destination.StartsWith("//", StringComparison.Ordinal));
	}

	[Fact]
	public void TheLoginPage_KeepsItsAntiForgeryTokenAndPasswordToggle()
	{
		var markup = ReadRepositoryFile("Server/Pages/Account/Login.cshtml");

		Assert.Contains("@Html.AntiForgeryToken()", markup);
		Assert.Contains("asp-for=\"ViewModel.Password\"", markup);
		Assert.Contains("data-password-toggle", markup);
		Assert.Contains("taraz-submit-status", markup);
	}

	[Fact]
	public void Program_ConfiguresASecureCookie_AndTheMiddlewareOrder()
	{
		var program = ReadRepositoryFile("Server/Program.cs");

		Assert.Contains("options.Cookie.HttpOnly = true;", program);
		Assert.Contains("SameSiteMode.Lax", program);
		Assert.Contains("CookieSecurePolicy.Always", program);
		Assert.Contains("options.ExpireTimeSpan = TimeSpan.FromMinutes(30);", program);
		Assert.Contains("options.LoginPath = \"/Account/Login\";", program);

		var authenticationIndex = program.IndexOf("app.UseAuthentication();", StringComparison.Ordinal);
		var authorizationIndex = program.IndexOf("app.UseAuthorization();", StringComparison.Ordinal);

		Assert.True(authenticationIndex >= 0, "UseAuthentication is missing.");
		Assert.True(authorizationIndex > authenticationIndex, "UseAuthorization must run after UseAuthentication.");
	}

	[Fact]
	public void TheLoginPage_UsesViewportAwareCompactDesktopLayout_AndKeepsTheFinanceChart()
	{
		var stylesheet = ReadRepositoryFile("Server/wwwroot/css/rtl/taraz-login.css");

		Assert.Contains("@media (min-width: 961px) and (max-height: 960px)", stylesheet);
		Assert.Contains("--fn-stage-height: clamp(520px, calc(100dvh - 2 * var(--fn-stage-pad)), 960px);", stylesheet);
		Assert.Contains(".fn-chart {", stylesheet);
		Assert.Contains("bottom: clamp(16px, 2.5vh, 24px);", stylesheet);
		Assert.Contains("@media (min-width: 961px) and (max-height: 700px)", stylesheet);
	}

	[Fact]
	public void TheLoginPage_UsesBalancedDesktopPanelProportions()
	{
		var stylesheet = ReadRepositoryFile("Server/wwwroot/css/rtl/taraz-login.css");

		Assert.Contains("grid-template-columns: minmax(0, 1.08fr) minmax(0, 0.92fr);", stylesheet);
		Assert.Contains("width: min(100%, 520px);", stylesheet);
		Assert.Contains("width: min(100%, 460px);", stylesheet);
		Assert.Contains("transform: translateY(-10px);", stylesheet);
		Assert.Contains("transform: scale(0.92);", stylesheet);
	}

	[Fact]
	public void TheLoginPage_UsesTheFullDesktopCanvasAndAnchorsTheFormNearTheRightEdge()
	{
		var stylesheet = ReadRepositoryFile("Server/wwwroot/css/rtl/taraz-login.css");

		Assert.Contains("max-width: 1800px;", stylesheet);
		Assert.Contains("grid-template-columns: minmax(0, 1.08fr) minmax(0, 0.92fr);", stylesheet);
		Assert.Contains(".taraz-login[dir=\"rtl\"] .taraz-login__panel", stylesheet);
		Assert.Contains("align-items: flex-start;", stylesheet);
		Assert.Contains("min-height: clamp(720px, calc(100dvh - 150px), 820px);", stylesheet);
		Assert.Contains("width: min(100%, 560px);", stylesheet);
		Assert.Contains("width: min(100%, 500px);", stylesheet);
		Assert.Contains("transform: translateY(-28px);", stylesheet);
		Assert.Contains("transform: scale(1);", stylesheet);
	}


	[Fact]
	public void TheLoginPage_AdjustsOnlyTheRequestedDesktopPanelGeometry()
	{
		var stylesheet = ReadRepositoryFile("Server/wwwroot/css/rtl/taraz-login.css");

		Assert.Contains(".taraz-login[dir=\"rtl\"] .taraz-login__panel", stylesheet);
		Assert.Contains("transform: translateX(-3cm);", stylesheet);
		Assert.Contains("width: min(calc(560px - 2cm), 100%);", stylesheet);
		Assert.Contains(".taraz-login[dir=\"rtl\"] .taraz-login__visual", stylesheet);
		Assert.Contains("transform: translateY(-2cm);", stylesheet);
		Assert.DoesNotContain("transform: translate(3cm, -2cm);", stylesheet);
		Assert.DoesNotContain(".taraz-login[dir=\"rtl\"] .fn-brand-panel {\n\t\twidth: min(100%, 424px);", stylesheet);
	}

	[Fact]
	public void Program_ResolvesTheAuthenticationServiceFromTheContainer()
	{
		var program = ReadRepositoryFile("Server/Program.cs");

		Assert.Contains("AddScoped<Infrastructure.Security.AuthenticationService>", program);
		Assert.Contains("AddSingleton<Infrastructure.Security.PasswordHashService>", program);
	}
}
