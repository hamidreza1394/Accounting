using Faranou.Modules.Trade.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Hosting;

/// <summary>
/// Keeps the application closed while the database cannot serve this build, so new code never meets a missing
/// column. It only reads: the schema is changed by the upgrade command (or at startup in Development).
/// </summary>
public sealed class CustomerSchemaGate(
	IServiceScopeFactory scopes, TimeProvider timeProvider, ILogger<CustomerSchemaGate> logger) : IDisposable
{
	private static readonly TimeSpan RecheckAfter = TimeSpan.FromSeconds(5);
	// Another node or a manual deployment can change the schema under a running process.
	private static readonly TimeSpan RecheckCompatibleAfter = TimeSpan.FromSeconds(30);
	private static readonly TimeSpan InspectionLimit = TimeSpan.FromSeconds(10);
	private readonly SemaphoreSlim _single = new(1, 1);
	private volatile Reading? _last;

	private sealed record Reading(CustomerSchemaReport Report, DateTimeOffset At);

	/// <summary>
	/// An unreachable database does not block: requests that need it fail on their own, and the gate looks again.
	/// A database that answers but whose schema cannot be read does block.
	/// </summary>
	public static bool Blocks(CustomerSchemaState state) => state is CustomerSchemaState.Empty
		or CustomerSchemaState.UpgradeRequired
		or CustomerSchemaState.NewerThanApplication
		or CustomerSchemaState.Foreign
		or CustomerSchemaState.Unverified;

	public async Task<CustomerSchemaReport> GetAsync(CancellationToken cancellationToken)
	{
		if (Fresh() is { } cached)
		{
			return cached;
		}

		// While one request re-reads a compatible schema, the others keep the last reading instead of waiting.
		if (_last is { Report.State: CustomerSchemaState.Compatible } stale)
		{
			if (!await _single.WaitAsync(0, cancellationToken))
			{
				return stale.Report;
			}
		}
		else
		{
			await _single.WaitAsync(cancellationToken);
		}

		try
		{
			if (Fresh() is { } read)
			{
				return read;
			}

			var previous = _last?.Report.State;
			using var limit = new CancellationTokenSource(InspectionLimit);
			CustomerSchemaReport report;
			try
			{
				await using var scope = scopes.CreateAsyncScope();
				report = await CustomerSchemaInspector.InspectAsync(
					scope.ServiceProvider.GetRequiredService<Data.DatabaseContext>(),
					scope.ServiceProvider.GetRequiredService<TradeDbContext>(),
					limit.Token);
			}
			catch (OperationCanceledException) when (limit.IsCancellationRequested)
			{
				report = new CustomerSchemaReport(CustomerSchemaState.Unavailable);
			}

			if (Blocks(report.State) && previous != report.State)
			{
				logger.LogError(
					"The application is closed: database schema state {SchemaState}. Pending Core: {CorePending}. Pending Trade: {TradePending}. Run the official upgrade (Server.dll --upgrade); see docs/DEPLOYMENT.md.",
					report.State, string.Join(", ", report.CorePending), string.Join(", ", report.TradePending));
			}

			_last = new Reading(report, timeProvider.GetUtcNow());
			return report;
		}
		finally
		{
			_single.Release();
		}
	}

	private CustomerSchemaReport? Fresh() =>
		_last is { } last && timeProvider.GetUtcNow() - last.At < (last.Report.State == CustomerSchemaState.Compatible ? RecheckCompatibleAfter : RecheckAfter)
			? last.Report
			: null;

	public void Dispose() => _single.Dispose();
}

/// <summary>Answers <c>/health/schema</c> and refuses every other request while the gate blocks.</summary>
public sealed class CustomerSchemaGateMiddleware(RequestDelegate next)
{
	public const string HealthPath = "/health/schema";

	public async Task InvokeAsync(HttpContext context, CustomerSchemaGate gate)
	{
		var report = await gate.GetAsync(context.RequestAborted);
		if (context.Request.Path.Equals(HealthPath, StringComparison.OrdinalIgnoreCase))
		{
			context.Response.StatusCode = report.State == CustomerSchemaState.Compatible
				? StatusCodes.Status200OK
				: StatusCodes.Status503ServiceUnavailable;
			context.Response.Headers.CacheControl = "no-store";
			// Counts only: this endpoint is anonymous.
			await context.Response.WriteAsJsonAsync(new
			{
				status = StatusCode(report.State),
				pendingCore = report.CorePending.Count,
				pendingTrade = report.TradePending.Count,
			});
			return;
		}

		if (!CustomerSchemaGate.Blocks(report.State))
		{
			await next(context);
			return;
		}

		const string message = "دیتابیس با این نسخهٔ برنامه سازگار نیست. مدیر سیستم باید ارتقای رسمی دیتابیس را اجرا کند.";
		context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
		context.Response.Headers.CacheControl = "no-store";
		context.Response.Headers.RetryAfter = "30";
		if (context.Request.Path.StartsWithSegments("/api"))
		{
			await context.Response.WriteAsJsonAsync(new { code = "schema_" + StatusCode(report.State), message });
			return;
		}

		context.Response.ContentType = "text/html; charset=utf-8";
		await context.Response.WriteAsync(
			"<!doctype html><html lang=\"fa\" dir=\"rtl\"><head><meta charset=\"utf-8\"><title>فرانو</title></head>" +
			$"<body><h1>دیتابیس آماده نیست</h1><p>{message}</p></body></html>");
	}

	private static string StatusCode(CustomerSchemaState state) => state switch
	{
		CustomerSchemaState.Compatible => "compatible",
		CustomerSchemaState.NewerThanApplication => "newer_than_application",
		CustomerSchemaState.Foreign => "foreign_database",
		CustomerSchemaState.Unavailable or CustomerSchemaState.Missing => "unavailable",
		CustomerSchemaState.Unverified => "unverified",
		_ => "upgrade_required",
	};
}
