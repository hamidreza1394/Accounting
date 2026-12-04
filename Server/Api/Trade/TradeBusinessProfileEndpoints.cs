using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Application.Profiles;
using Microsoft.AspNetCore.Mvc;

namespace Server.Api.Trade;

/// <summary>
/// Business profile endpoints (S3-1). Profile versions are company-scoped master data that belongs to no fiscal
/// period (D-086 item 7), so every route here is company-scoped: the gate resolves the server-validated tenant and
/// company pair and nothing tenant-related is read from the request. A published version is immutable, so there is
/// deliberately no update or delete endpoint; publishing always appends the next version.
/// </summary>
internal static class TradeBusinessProfileEndpoints
{
	private const string DuplicateVersionCode = "trade_profile_version_duplicate";

	public static void MapTradeBusinessProfileEndpoints(this RouteGroupBuilder trade)
	{
		var profile = trade.MapGroup("/profile");

		// Publishing answers with the new version detail, so publish also requires view; a user without
		// view learns nothing about the company's profile.
		IReadOnlyList<string> alsoView = [TradePermissionCodes.FormView("business-profile")];

		profile.MapGet("/", GetActiveAsync)
			.RequireCompanyScopedTradePermission(TradePermissionCodes.FormView("business-profile"), TradeAccessIntent.Read);
		profile.MapGet("/versions", ListVersionsAsync)
			.RequireCompanyScopedTradePermission(TradePermissionCodes.FormView("business-profile"), TradeAccessIntent.Read);
		profile.MapGet("/versions/{profileVersion:int}", GetVersionAsync)
			.RequireCompanyScopedTradePermission(TradePermissionCodes.FormView("business-profile"), TradeAccessIntent.Read);
		profile.MapPost("/versions", PublishAsync)
			.RequireCompanyScopedTradePermission(TradePermissionCodes.FormCreate("business-profile"), TradeAccessIntent.Write,
				alsoRequireRead: alsoView);
	}

	private static TradeCompanyAccessContext CompanyContext(HttpContext httpContext) =>
		(TradeCompanyAccessContext)httpContext.Items[TradeAccessFilter.CompanyAccessContextItemKey]!;

	private static async Task<IResult> GetActiveAsync(
		HttpContext httpContext,
		[FromServices] TradeBusinessProfileService service) =>
		Map(await service.GetActiveAsync(CompanyContext(httpContext), httpContext.RequestAborted));

	private static async Task<IResult> ListVersionsAsync(
		HttpContext httpContext,
		[FromServices] TradeBusinessProfileService service) =>
		Map(await service.ListVersionsAsync(CompanyContext(httpContext), httpContext.RequestAborted));

	private static async Task<IResult> GetVersionAsync(
		int profileVersion,
		HttpContext httpContext,
		[FromServices] TradeBusinessProfileService service) =>
		Map(await service.GetVersionAsync(CompanyContext(httpContext), profileVersion, httpContext.RequestAborted));

	private static async Task<IResult> PublishAsync(
		HttpContext httpContext,
		[FromServices] TradeBusinessProfileService service)
	{
		var (request, error) = await TradeJsonBody.ReadAsync<PublishTradeBusinessProfileRequest>(httpContext);
		if (error is not null)
		{
			return error;
		}

		return Map(await service.PublishAsync(CompanyContext(httpContext), request!, httpContext.RequestAborted));
	}

	private static IResult Map<T>(TradeBusinessProfileResult<T> result) => result.Outcome switch
	{
		TradeBusinessProfileOutcome.Success => TypedResults.Ok(result.Value),
		TradeBusinessProfileOutcome.ValidationFailed => TypedResults.ValidationProblem(result.Errors!),
		TradeBusinessProfileOutcome.NotFound => TypedResults.NotFound(),
		TradeBusinessProfileOutcome.DuplicateVersion => TypedResults.Problem(
			title: "نسخهٔ دیگری از پروفایل همین حالا منتشر شده است. صفحه را دوباره بارگذاری کنید.",
			detail: DuplicateVersionCode,
			statusCode: StatusCodes.Status409Conflict),
		TradeBusinessProfileOutcome.ModuleUnavailable => TypedResults.Problem(
			title: "دسترسی به ماژول بازرگانی ممکن نیست.",
			detail: "trade_module_unavailable",
			statusCode: StatusCodes.Status403Forbidden),
		_ => throw new InvalidOperationException("Unknown business profile outcome."),
	};
}
