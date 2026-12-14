using Infrastructure.Errors;
using Microsoft.AspNetCore.Http;

namespace Server.Api;

/// <summary>
/// Cross-cutting behaviour of every API endpoint.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Responses contain company data, so they are never stored by a browser or a proxy
/// (<c>Cache-Control: no-store</c>).</item>
/// <item>An unexpected exception is logged with safe diagnostic metadata and answered with the
/// structured error contract of <see cref="ApiErrorResponses"/>: the client never receives a
/// stack trace, a SQL message or a connection string, and the error is never turned silently
/// into an empty result.</item>
/// </list>
/// </remarks>
public sealed class ApiResponseFilter : IEndpointFilter
{
	public ApiResponseFilter(ILogger<ApiResponseFilter> logger)
	{
		Logger = logger;
	}

	private ILogger<ApiResponseFilter> Logger { get; }

	public async ValueTask<object?> InvokeAsync(
		EndpointFilterInvocationContext context,
		EndpointFilterDelegate next)
	{
		var httpContext = context.HttpContext;

		httpContext.Response.Headers.CacheControl = "no-store";

		try
		{
			return await next(context);
		}
		catch (OperationCanceledException) when (httpContext.RequestAborted.IsCancellationRequested)
		{
			// The client went away; there is nobody to answer.
			throw;
		}
		catch (Exception exception)
		{
			// A response that already started cannot safely be replaced by a second error body;
			// let the outer middleware abort instead (it logs and aborts).
			if (httpContext.Response.HasStarted)
			{
				throw;
			}

			var classification = ErrorClassifier.Classify(exception);
			var correlationId = ApiErrorResponses.GetOrCreateCorrelationId(httpContext);

			// Client errors (malformed body, payload over the cap) are not Error-level server faults.
			if (classification.Code != ErrorCatalog.BadRequest)
			{
				Infrastructure.Security.SafeExceptionLogging.LogRequestFailure(Logger, httpContext, exception);
			}

			ApiErrorResponses.ApplyHeaders(httpContext, classification, correlationId);

			var body = ApiErrorResponses.BuildBody(classification, correlationId);
			return TypedResults.Json(body, ApiErrorResponses.JsonOptions, "application/problem+json", classification.Status);
		}
	}
}
