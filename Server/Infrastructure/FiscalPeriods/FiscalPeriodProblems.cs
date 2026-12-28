using Microsoft.AspNetCore.Http;

namespace Infrastructure.FiscalPeriods;

/// <summary>
/// Turns a refusal of the fiscal period lock or of its database triggers into the answer of an endpoint.
/// Put it on every endpoint group that writes period data.
/// </summary>
public sealed class FiscalPeriodProblemFilter : IEndpointFilter
{
	public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
	{
		try
		{
			return await next(context);
		}
		catch (Exception exception) when (IsNotOpen(exception))
		{
			return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict,
				title: "دوره مالی بسته است و تغییر داده‌های آن مجاز نیست.",
				extensions: new Dictionary<string, object?> { ["code"] = "module_period_read_only" });
		}
		catch (Exception exception) when (IsBusy(exception))
		{
			return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict,
				title: "دوره مالی در حال تغییر است؛ چند لحظه بعد دوباره تلاش کنید.",
				extensions: new Dictionary<string, object?> { ["code"] = "fiscal_period_busy" });
		}
	}

	private static bool IsNotOpen(Exception exception) =>
		exception is FiscalPeriodNotOpenException || HasSqlError(exception, FiscalPeriodLock.NotOpenError);

	public static bool IsBusy(Exception exception) =>
		HasSqlError(exception, FiscalPeriodLock.BusyError, FiscalPeriodLock.LostError);

	private static bool HasSqlError(Exception exception, params int[] numbers)
	{
		for (var current = exception; current is not null; current = current.InnerException)
		{
			if (current is Microsoft.Data.SqlClient.SqlException sql && numbers.Contains(sql.Number))
			{
				return true;
			}
		}

		return false;
	}
}
