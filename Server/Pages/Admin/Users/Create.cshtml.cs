using System.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;

namespace Server.Pages.Admin.Users;

[Microsoft.AspNetCore.Authorization
	.Authorize(Roles = Constants.Role.Admin)]
public class CreateModel : Infrastructure.BasePageModelWithDatabaseContext
{
	#region Constructor
	public CreateModel(Data.DatabaseContext databaseContext,
		Microsoft.Extensions.Logging.ILogger<CreateModel> logger,
		Infrastructure.Security.PasswordHashService passwordHashService) :
		base(databaseContext: databaseContext)
	{
		Logger = logger;
		PasswordHashService = passwordHashService;
		ViewModel = new();
	}
	#endregion /Constructor

	#region Properties
	private Microsoft.Extensions.Logging.ILogger<CreateModel> Logger { get; }

	private Infrastructure.Security.PasswordHashService PasswordHashService { get; }

	[Microsoft.AspNetCore.Mvc.BindProperty]
	public ViewModels.Pages.Admin.Users.CreateViewModel ViewModel { get; set; }

	public Microsoft.AspNetCore.Mvc.Rendering.SelectList? RolesSelectList { get; set; }
	#endregion /Properties

	#region Methods

	#region OnGetAsync
	public async System.Threading.Tasks.Task
		<Microsoft.AspNetCore.Mvc.IActionResult> OnGetAsync()
	{
		try
		{
			RolesSelectList =
				await
				Infrastructure.SelectLists.GetRolesAsync
				(databaseContext: DatabaseContext, selectedValue: null);

			return Page();
		}
		catch (System.Exception ex)
		{
			Logger.LogError
				(message: "Operation failed. ExceptionType={ExceptionType}.", args: ex.GetType().FullName);

			AddToastError
				(message: Resources.Messages.Errors.UnexpectedError);

			return RedirectToPage(pageName: "Index");
		}
		finally
		{
			await DisposeDatabaseContextAsync();
		}
	}
	#endregion /OnGetAsync

	#region OnPostAsync
	public async System.Threading.Tasks.Task
		<Microsoft.AspNetCore.Mvc.IActionResult> OnPostAsync()
	{
		try
		{
			RolesSelectList =
				await
				Infrastructure.SelectLists.GetRolesAsync
				(databaseContext: DatabaseContext, selectedValue: ViewModel.RoleId);

			if (ModelState.IsValid == false)
			{
				return Page();
			}

			await using var activationHold = await Infrastructure.Licensing.ActivationSqlLock.TryHoldOffActivationAsync(
				DatabaseContext, Logger, HttpContext.RequestAborted);
			if (activationHold is null)
			{
				AddToastError(message: Infrastructure.Licensing.ActivationSqlLock.BusyMessage);
				return Page();
			}

			// **************************************************
			var fixedEmailAddress =
				Dtat.Utility.FixText
				(text: ViewModel.EmailAddress);

			var foundedAny =
				await
				DatabaseContext.Users
				.Where(current => current.EmailAddress != null && current.EmailAddress.ToLower() == fixedEmailAddress.ToLower())
				.AnyAsync();

			if (foundedAny)
			{
				var key =
					$"{nameof(ViewModel)}.{nameof(ViewModel.EmailAddress)}";

				var errorMessage = string.Format
					(format: Resources.Messages.Errors.AlreadyExists,
					arg0: Resources.DataDictionary.EmailAddress);

				ModelState.AddModelError
					(key: key, errorMessage: errorMessage);
			}
			// **************************************************

			// **************************************************
			var fixedUsername =
				Dtat.Utility.FixText
				(text: ViewModel.Username);

			if (fixedUsername != null)
			{
				foundedAny =
					await
					DatabaseContext.Users
					.Where(current => current.Username.ToLower() == fixedUsername.ToLower())
					.AnyAsync();

				if (foundedAny)
				{
					var key =
						$"{nameof(ViewModel)}.{nameof(ViewModel.Username)}";

					var errorMessage = string.Format
						(format: Resources.Messages.Errors.AlreadyExists,
						arg0: Resources.DataDictionary.Username);

					ModelState.AddModelError
						(key: key, errorMessage: errorMessage);
				}
			}
			// **************************************************

			// **************************************************
			var fixedCellPhoneNumber =
				Dtat.Utility.FixText
				(text: ViewModel.CellPhoneNumber);

			if (fixedCellPhoneNumber != null)
			{
				foundedAny =
					await
					DatabaseContext.Users
					.Where(current => current.CellPhoneNumber == fixedCellPhoneNumber)
					.AnyAsync();

				if (foundedAny)
				{
					var key =
						$"{nameof(ViewModel)}.{nameof(ViewModel.CellPhoneNumber)}";

					var errorMessage = string.Format
						(format: Resources.Messages.Errors.AlreadyExists,
						arg0: Resources.DataDictionary.CellPhoneNumber);

					ModelState.AddModelError
						(key: key, errorMessage: errorMessage);
				}
			}
			// **************************************************

			if (ModelState.IsValid == false)
			{
				return Page();
			}

			// **************************************************
			var fixedFirstName =
				Dtat.Utility.FixText
				(text: ViewModel.FirstName);

			var fixedLastName =
				Dtat.Utility.FixText
				(text: ViewModel.LastName);

			var fixedDescription =
				Dtat.Utility.FixText
				(text: ViewModel.Description);

			var fixedAdminDescription =
				Dtat.Utility.FixText
				(text: ViewModel.AdminDescription);

			var fixedTitleInContactUsPage =
				Dtat.Utility.FixText
				(text: ViewModel.TitleInContactUsPage);

			var hashOfPassword =
				PasswordHashService.Hash
				(password: ViewModel.Password!);

			var newEntity =
				new Domain.User(emailAddress: fixedEmailAddress)
				{
					//Id
					//Role
					//LoginLogs
					//CreatedPages
					//EmailAddress
					//InsertDateTime
					//UpdateDateTime
					//EmailAddressVerificationKey
					//CellPhoneNumberVerificationKey

					RoleId = ViewModel.RoleId,

					Ordering = ViewModel.Ordering,

					IsSystemic = false,
					IsUndeletable = false,

					IsActive = ViewModel.IsActive,
					IsProgrammer = ViewModel.IsProgrammer,
					IsProfilePublic = ViewModel.IsProfilePublic,
					IsEmailAddressVerified = ViewModel.IsEmailAddressVerified,
					IsVisibleInContactUsPage = ViewModel.IsVisibleInContactUsPage,
					IsCellPhoneNumberVerified = ViewModel.IsCellPhoneNumberVerified,

					Password = hashOfPassword,

					Username = fixedUsername,
					LastName = fixedLastName,
					FirstName = fixedFirstName,
					Description = fixedDescription,
					CellPhoneNumber = fixedCellPhoneNumber,
					AdminDescription = fixedAdminDescription,
					TitleInContactUsPage = fixedTitleInContactUsPage,
				};

			var entityEntry =
				await
				DatabaseContext.AddAsync(entity: newEntity);

			DatabaseContext.SecurityAuditEvents.Add(Infrastructure.Security.InstallationAdminAudit.CreateEvent(
				Infrastructure.Security.InstallationAdminAudit.GetActorId(User), "UserCreated", "User", newEntity.Id.ToString(),
				new
				{
					channel = "AdminPage",
					subjectUserId = newEntity.Id,
					changes = Infrastructure.Security.InstallationAdminAudit.Diff(
						("Username", null, newEntity.Username),
						("FirstName", null, newEntity.FirstName),
						("LastName", null, newEntity.LastName),
						("EmailAddress", null, newEntity.EmailAddress),
						("CellPhoneNumber", null, newEntity.CellPhoneNumber),
						("RoleId", null, newEntity.RoleId?.ToString()),
						("IsActive", null, newEntity.IsActive.ToString()),
						("IsProgrammer", null, newEntity.IsProgrammer.ToString())),
					reason = (string?)null,
				},
				HttpContext.Connection.RemoteIpAddress?.ToString()));

			var affectedRows =
				await
				DatabaseContext.SaveChangesAsync();
			// **************************************************

			// **************************************************
			var successMessage = string.Format
				(format: Resources.Messages.Successes.Created,
				arg0: Resources.DataDictionary.User);

			AddToastSuccess(message: successMessage);
			// **************************************************

			return RedirectToPage(pageName: "Index");
		}
		catch (System.Exception ex)
		{
			Logger.LogError
				(message: "Operation failed. ExceptionType={ExceptionType}.", args: ex.GetType().FullName);

			AddToastError
				(message: Resources.Messages.Errors.UnexpectedError);

			return RedirectToPage(pageName: "Index");
		}
		finally
		{
			//await SetAccessibleRoleAsync()

			await DisposeDatabaseContextAsync();
		}
	}
	#endregion /OnPostAsync

	#endregion /Methods
}
