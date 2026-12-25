using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Server.Api.Inventory;

/// <summary>
/// Reads the settings body inside the handler, so only after the module gate has checked identity, anti-forgery and
/// the edit permission, and with a hard cap for declared and chunked lengths.
/// </summary>
internal static class InventoryJsonBody
{
	/// <summary>The largest valid form (10 attributes of 200 values each) stays well below this.</summary>
	public const int MaxBodyBytes = 1024 * 1024;

	public static async Task<(T? Value, IResult? Error)> ReadAsync<T>(HttpContext httpContext, int maxBytes = MaxBodyBytes)
		where T : class
	{
		var request = httpContext.Request;
		if (request.ContentLength > maxBytes)
		{
			return (null, TooLarge());
		}

		using var buffer = new MemoryStream();
		var chunk = new byte[8192];
		int read;
		while ((read = await request.Body.ReadAsync(chunk, httpContext.RequestAborted)) > 0)
		{
			if (buffer.Length + read > maxBytes)
			{
				return (null, TooLarge());
			}

			buffer.Write(chunk, 0, read);
		}

		try
		{
			var options = httpContext.RequestServices.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
			var value = JsonSerializer.Deserialize<T>(buffer.GetBuffer().AsSpan(0, (int)buffer.Length), options);
			return value is null ? (null, InvalidBody()) : (value, null);
		}
		catch (JsonException)
		{
			return (null, InvalidBody());
		}
	}

	private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult TooLarge() =>
		TypedResults.Problem(
			title: "حجم تنظیمات ارسالی بیش از حد مجاز است.",
			detail: "inventory_request_too_large",
			statusCode: StatusCodes.Status413PayloadTooLarge);

	private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult InvalidBody() =>
		TypedResults.Problem(
			title: "اطلاعات ارسالی قابل خواندن نیست؛ صفحه را تازه کنید.",
			detail: "inventory_invalid_request_body",
			statusCode: StatusCodes.Status400BadRequest);
}
