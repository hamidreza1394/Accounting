using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;

namespace Server.Pages.Google
{
	public class ResponseModel : Infrastructure.BasePageModel
	{
		private readonly IAuthenticationSchemeProvider _schemeProvider;

		public ResponseModel(IAuthenticationSchemeProvider schemeProvider)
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

			return RedirectToPage(pageName: "/Index");
		}
	}
}
