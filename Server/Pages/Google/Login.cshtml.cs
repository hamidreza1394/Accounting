using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;

namespace Server.Pages.Google
{
	public class LoginModel : Infrastructure.BasePageModel
	{
		private readonly IAuthenticationSchemeProvider _schemeProvider;

		public LoginModel(IAuthenticationSchemeProvider schemeProvider) : base()
		{
			_schemeProvider = schemeProvider;
		}

		public async System.Threading.Tasks.Task<IActionResult> OnGet()
		{
			var scheme = await _schemeProvider.GetSchemeAsync(
				Microsoft.AspNetCore.Authentication.Google.GoogleDefaults.AuthenticationScheme);
			if (scheme is null)
			{
				return NotFound();
			}

			var authenticationProperties = new AuthenticationProperties
			{
				RedirectUri = "/google/response",
			};

			return Challenge(
				authenticationProperties,
				Microsoft.AspNetCore.Authentication.Google.GoogleDefaults.AuthenticationScheme);
		}
	}
}
