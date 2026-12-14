using Faranou.Modules.Trade.Application.Authorization;
using Infrastructure.Access;
using Infrastructure.Tenancy;
using Microsoft.AspNetCore.Antiforgery;

namespace Server.Api.Trade;

/// <summary>
/// Fail-closed gate for every endpoint of the /trade group. An endpoint without explicit Trade
/// metadata is denied. The tenant and period come only from the server-validated work context.
/// </summary>
public sealed partial class TradeAccessFilter(
	TradeAccessGate gate,
	IAntiforgery antiforgery,
	ILogger<TradeAccessFilter> logger) : IEndpointFilter
{
	public const string AccessContextItemKey = "Faranou.Trade.AllowedAccessContext";

	/// <summary>Stored resolved <see cref="TradeCompanyAccessContext" /> of company-scoped endpoints; the handler
	/// reads it through <see cref="CompanyAccessContextItemKey" />. Kept separate from the period-bound key so one
	/// kind of context can never be mistaken for the other.</summary>
	public static readonly object CompanyAccessContextItemKey = new();

	public async ValueTask<object?> InvokeAsync(
		EndpointFilterInvocationContext context,
		EndpointFilterDelegate next)
	{
		var httpContext = context.HttpContext;
		var cancellationToken = httpContext.RequestAborted;
		var endpoint = httpContext.GetEndpoint();
		var operation = endpoint?.Metadata.GetMetadata<TradeOperationMetadata>();
		var isCapabilities = endpoint?.Metadata.GetMetadata<TradeCapabilitiesEndpointMetadata>() is not null;

		if ((operation is null) == !isCapabilities)
		{
			LogMissingMetadata(logger, endpoint?.DisplayName);
			return Problem(StatusCodes.Status403Forbidden, "trade_forbidden");
		}

		// The HTTP verb, not only the declared intent, decides whether the request mutates state.
		// Any disagreement between HTTP verb safety and declared operation intent (an unsafe verb on Read,
		// a safe verb on Write, or the capabilities probe on a non-GET verb) is a wiring error and is denied fail-closed.
		var unsafeVerb = !HttpMethods.IsGet(httpContext.Request.Method) &&
			!HttpMethods.IsHead(httpContext.Request.Method) &&
			!HttpMethods.IsOptions(httpContext.Request.Method) &&
			!HttpMethods.IsTrace(httpContext.Request.Method);
		var declaredWrite = operation?.Intent == TradeAccessIntent.Write;
		if ((unsafeVerb && !declaredWrite) || (!unsafeVerb && declaredWrite))
		{
			LogMissingMetadata(logger, endpoint?.DisplayName);
			return Problem(StatusCodes.Status403Forbidden, "trade_forbidden");
		}

		var mutating = declaredWrite;

		// Cheapest correct place: before anti-forgery, which may read a form body. A state-changing Trade request
		// must be application/json (charset allowed). A request with no body at all (nothing for anti-forgery or
		// the handler to read) may omit Content-Type; a body without Content-Type is rejected.
		if (mutating && !HasAcceptableContentType(httpContext.Request))
		{
			return TypedResults.Problem(
				title: "نوع محتوای درخواست پشتیبانی نمی‌شود.",
				detail: "trade_unsupported_media_type",
				statusCode: StatusCodes.Status415UnsupportedMediaType);
		}
		if (mutating && !await antiforgery.IsRequestValidAsync(httpContext))
		{
			return TypedResults.Problem(
				title: "درخواست نامعتبر است. صفحه را دوباره بارگذاری کنید.",
				statusCode: StatusCodes.Status400BadRequest);
		}

		var userId = CompanyAccessService.GetUserId(httpContext.User);
		if (userId is null)
		{
			return TypedResults.Unauthorized();
		}

		if (isCapabilities)
		{
			var capabilities = await gate.GetCapabilitiesAsync(userId.Value, cancellationToken);
			LogFault(capabilities.Fault);
			if (capabilities.Fault is ModuleEvaluationFailedException)
			{
				return EvaluationFailedProblem();
			}
			if (capabilities.Outcome is TradeAccessOutcome.ContextRequired or TradeAccessOutcome.Unauthenticated)
			{
				return Map(capabilities.Outcome);
			}

			httpContext.Items[CapabilitiesItemKey] = capabilities;
			return await next(context);
		}

		if (operation!.CompanyScoped)
		{
			var companyDecision = await gate.AuthorizeCompanyScopedAsync(
				userId.Value,
				operation.PermissionCode,
				operation.Intent,
				new TradeAccessOptions
				{
					AdditionalReadPermissions = operation.AdditionalReadPermissions,
				},
				cancellationToken);
			LogFault(companyDecision.Fault);
			if (companyDecision.Fault is ModuleEvaluationFailedException)
			{
				return EvaluationFailedProblem();
			}

			if (companyDecision.Outcome != TradeAccessOutcome.Allowed || companyDecision.Context is null)
			{
				return Map(companyDecision.Outcome);
			}

			// Only the filter stores a resolved context here; the handler reads it, never builds one.
			httpContext.Items[CompanyAccessContextItemKey] = companyDecision.Context;
			return await next(context);
		}

		var decision = await gate.AuthorizeAsync(
			userId.Value,
			operation!.PermissionCode,
			operation.Intent,
			new TradeAccessOptions
			{
				PeriodIndependent = operation.PeriodIndependent,
				AdditionalReadPermissions = operation.AdditionalReadPermissions,
			},
			cancellationToken);
		LogFault(decision.Fault);
		if (decision.Fault is ModuleEvaluationFailedException)
		{
			return EvaluationFailedProblem();
		}

		if (decision.Outcome != TradeAccessOutcome.Allowed || decision.Context is null)
		{
			return Map(decision.Outcome);
		}

		httpContext.Items[AccessContextItemKey] = decision.Context;
		return await next(context);
	}

	private static bool HasAcceptableContentType(HttpRequest request)
	{
		if (string.IsNullOrEmpty(request.ContentType))
		{
			var hasBody = request.ContentLength > 0 || request.Headers.TransferEncoding.Count > 0;
			return !hasBody;
		}

		return Microsoft.Net.Http.Headers.MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType) &&
			mediaType.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase);
	}

	public const string CapabilitiesItemKey = "Faranou.Trade.Capabilities";

	[LoggerMessage(Level = LogLevel.Error, Message = "Trade endpoint {Endpoint} has no (or ambiguous) Trade access metadata; request denied.")]
	private static partial void LogMissingMetadata(ILogger logger, string? endpoint);

	[LoggerMessage(Level = LogLevel.Error, Message = "Trade module entitlement check failed; access denied (fail closed).")]
	private static partial void LogEntitlementFailure(ILogger logger, Exception exception);

	private void LogFault(Exception? fault)
	{
		if (fault is not null)
		{
			LogEntitlementFailure(logger, fault);
		}
	}

	private static IResult Map(TradeAccessOutcome outcome) => outcome switch
	{
		TradeAccessOutcome.Unauthenticated => TypedResults.Unauthorized(),
		TradeAccessOutcome.ContextRequired => Problem(StatusCodes.Status409Conflict, "trade_context_required"),
		TradeAccessOutcome.PeriodReadOnly => Problem(StatusCodes.Status409Conflict, "trade_period_read_only"),
		TradeAccessOutcome.ModuleUnavailable => Problem(StatusCodes.Status403Forbidden, "trade_module_unavailable"),
		_ => Problem(StatusCodes.Status403Forbidden, "trade_forbidden"),
	};

	/// <summary>A failed module evaluation is a 503, not a business denial (same code as the generic module gate).</summary>
	private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult EvaluationFailedProblem() =>
		Problem(StatusCodes.Status503ServiceUnavailable, ModuleAccessPolicy.EvaluationFailedCode);

	private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult Problem(int status, string code) =>
		TypedResults.Problem(title: "دسترسی به ماژول بازرگانی ممکن نیست.", detail: code, statusCode: status);
}
