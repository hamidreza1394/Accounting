using Faranou.Vendor.Host.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Faranou.Vendor.Host.Errors;

/// <summary>
/// Terminates unexpected request failures without passing exception objects to framework
/// exception handlers, diagnostic listeners, or the server's unhandled-exception logger.
/// A response that has already started is aborted because it cannot safely be replaced.
/// </summary>
public sealed class VendorSafeRequestExceptionMiddleware(RequestDelegate next, ILogger<VendorSafeRequestExceptionMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        // One server-generated correlation id per request, shared by the response and the log line.
        ApiErrorResponses.GetOrCreateCorrelationId(context);

        try
        {
            await next(context);
        }
        catch (Exception exception) when (
            (exception is OperationCanceledException or IOException) && context.RequestAborted.IsCancellationRequested)
        {
            // Client-side cancellation: the request is gone; never answer it, never log it as a server fault.
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = 499; // Client Closed Request
            }
            else
            {
                context.Abort();
            }
        }
        catch (Exception exception)
        {
            if (context.Response.HasStarted)
            {
                SafeExceptionLogging.LogRequestFailure(logger, context, exception);
                context.Abort();
                return;
            }

            try
            {
                context.Response.Clear();
                context.Response.Headers.CacheControl = "no-store";
                // Request-body binding failures are client errors, not unexpected server faults:
                // they are classified with their framework status but never logged as Error-level faults.
                if (exception is not BadHttpRequestException)
                {
                    SafeExceptionLogging.LogRequestFailure(logger, context, exception);
                }

                var classification = ErrorClassifier.Classify(exception);
                var correlationId = ApiErrorResponses.GetOrCreateCorrelationId(context);

                if (IsApiRequest(context.Request.Path))
                {
                    await ApiErrorResponses.WriteProblemAsync(context, classification, correlationId);
                }
                else
                {
                    context.Response.StatusCode = classification.Status;
                    await ApiErrorResponses.WritePlainErrorAsync(context, correlationId, classification);
                }
            }
            catch (Exception handlerException)
            {
                // Error rendering can itself fail (e.g. the client disconnects). Do not allow
                // either exception to escape to an unhandled-exception logger.
                SafeExceptionLogging.LogRequestFailure(logger, context, handlerException);
                context.Abort();
            }
        }
    }

    internal static bool IsApiRequest(PathString path) =>
        path.StartsWithSegments("/api");
}
