using System.Security.Claims;
using Infrastructure.Files;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Server.Api;

/// <summary>
/// The file storage of this installation, for the installation administrator only: state, usage, the list of files
/// and the recycle list (read only), moving the files that are still inside the database, and an integrity check.
/// File content is never served here.
/// </summary>
internal static class FileStorageAdministrationEndpoints
{
	private const int PageSize = 50;
	private const int ShownProblems = 200;

	public static RouteGroupBuilder MapFileStorageAdministrationEndpoints(this RouteGroupBuilder api)
	{
		var group = api.MapGroup("/admin/file-storage")
			.RequireAuthorization(policy => policy.RequireClaim(
				Infrastructure.Tenancy.CompanyAccessService.AccountKindClaimType,
				Infrastructure.Tenancy.CompanyAccessService.UserAccountKind));
		// Progress is polled every two seconds, so reads use the normal limit and only the actions the strict one.
		const string reads = Infrastructure.Security.RateLimitingPolicies.ApiPolicy;
		const string actions = Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy;
		group.MapGet("", GetStatusAsync).RequireRateLimiting(reads);
		group.MapGet("/files", GetFilesAsync).RequireRateLimiting(reads);
		group.MapGet("/transfer", GetTransferAsync).RequireRateLimiting(reads);
		group.MapPost("/transfer/start", StartTransferAsync).RequireRateLimiting(actions);
		group.MapPost("/transfer/stop", StopTransferAsync).RequireRateLimiting(actions);
		group.MapPost("/check", CheckAsync).RequireRateLimiting(actions);
		return api;
	}

	internal static async Task<IResult> GetStatusAsync(HttpContext httpContext, ClaimsPrincipal principal,
		[FromServices] Data.DatabaseContext database, [FromServices] IFileStore store,
		[FromServices] FileTransferService transfer, CancellationToken cancellationToken)
	{
		if (await Authorize(principal, database, cancellationToken) is { } refused)
		{
			return refused;
		}

		var usage = await database.StoredFiles.AsNoTracking()
			.GroupBy(x => new { x.CompanyId, Recycled = x.DeletedAtUtc != null })
			.Select(x => new { x.Key.CompanyId, x.Key.Recycled, Files = x.Count(), Bytes = x.Sum(f => (long)f.Size) })
			.ToListAsync(cancellationToken);
		var names = await CompanyNamesAsync(database, usage.Select(x => x.CompanyId), cancellationToken);
		var status = store.Status();
		httpContext.Response.Headers.CacheControl = "no-store";
		return TypedResults.Ok(new
		{
			status.Location,
			status.Available,
			status.FreeBytes,
			pending = await transfer.CountPendingAsync(database, cancellationToken),
			companies = usage.GroupBy(x => x.CompanyId).Select(x => new
			{
				companyId = x.Key,
				name = names.GetValueOrDefault(x.Key, "—"),
				files = x.Where(u => !u.Recycled).Sum(u => u.Files),
				bytes = x.Where(u => !u.Recycled).Sum(u => u.Bytes),
				recycledFiles = x.Where(u => u.Recycled).Sum(u => u.Files),
				recycledBytes = x.Where(u => u.Recycled).Sum(u => u.Bytes),
			}).OrderBy(x => x.name, StringComparer.Ordinal),
		});
	}

	internal static async Task<IResult> GetFilesAsync(HttpContext httpContext, ClaimsPrincipal principal,
		[FromServices] Data.DatabaseContext database, [FromQuery] bool? recycled, [FromQuery] int? page,
		CancellationToken cancellationToken)
	{
		if (await Authorize(principal, database, cancellationToken) is { } refused)
		{
			return refused;
		}

		var deleted = recycled == true;
		var number = Math.Clamp(page ?? 1, 1, 100_000);
		var query = database.StoredFiles.AsNoTracking().Where(x => (x.DeletedAtUtc != null) == deleted);
		var total = await query.CountAsync(cancellationToken);
		var rows = await query.OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.Id)
			.Skip((number - 1) * PageSize).Take(PageSize).ToListAsync(cancellationToken);
		var names = await CompanyNamesAsync(database, rows.Select(x => x.CompanyId), cancellationToken);
		httpContext.Response.Headers.CacheControl = "no-store";
		return TypedResults.Ok(new
		{
			total,
			page = number,
			pageSize = PageSize,
			items = rows.Select(x => new
			{
				x.Id,
				company = names.GetValueOrDefault(x.CompanyId, "—"),
				name = x.OriginalName,
				x.ContentType,
				x.Size,
				x.CreatedAtUtc,
				x.DeletedAtUtc,
				x.PurgeAfterUtc,
			}),
		});
	}

	internal static async Task<IResult> GetTransferAsync(HttpContext httpContext, ClaimsPrincipal principal,
		[FromServices] Data.DatabaseContext database, [FromServices] FileTransferRunner runner,
		CancellationToken cancellationToken)
	{
		if (await Authorize(principal, database, cancellationToken) is { } refused)
		{
			return refused;
		}

		httpContext.Response.Headers.CacheControl = "no-store";
		return TypedResults.Ok(runner.State);
	}

	internal sealed record StartRequest(bool BackupConfirmed);

	internal static async Task<IResult> StartTransferAsync(HttpContext httpContext, ClaimsPrincipal principal,
		[FromServices] Data.DatabaseContext database, [FromServices] IAntiforgery antiforgery,
		[FromServices] FileTransferRunner runner, [FromServices] IFileStore store, [FromBody] StartRequest request,
		CancellationToken cancellationToken)
	{
		if (await Authorize(principal, database, cancellationToken) is { } refused)
		{
			return refused;
		}

		if (!await antiforgery.IsRequestValidAsync(httpContext))
		{
			return InvalidRequest();
		}

		if (!request.BackupConfirmed)
		{
			return TypedResults.BadRequest(new { error = "پیش از انتقال، گرفتن نسخهٔ پشتیبان را تأیید کنید." });
		}

		if (!store.Status().Available)
		{
			return TypedResults.Conflict(new { error = "پوشهٔ فایل‌ها در دسترس نیست." });
		}

		// The request is recorded before anything runs; «started» only when this request really started it.
		await AuditAsync(database, httpContext, principal, "FileTransferStartRequested", cancellationToken);
		if (!runner.Start())
		{
			return TypedResults.Conflict(new { error = "یک انتقال در حال اجراست." });
		}

		await AuditAsync(database, httpContext, principal, "FileTransferStarted", CancellationToken.None);
		return TypedResults.NoContent();
	}

	internal sealed record StopRequest(Guid RunId);

	internal static async Task<IResult> StopTransferAsync(HttpContext httpContext, ClaimsPrincipal principal,
		[FromServices] Data.DatabaseContext database, [FromServices] IAntiforgery antiforgery,
		[FromServices] FileTransferRunner runner, [FromBody] StopRequest request, CancellationToken cancellationToken)
	{
		if (await Authorize(principal, database, cancellationToken) is { } refused)
		{
			return refused;
		}

		if (!await antiforgery.IsRequestValidAsync(httpContext))
		{
			return InvalidRequest();
		}

		if (!runner.Stop(request.RunId))
		{
			return TypedResults.Conflict(new { error = "این انتقال دیگر در حال اجرا نیست." });
		}

		await AuditAsync(database, httpContext, principal, "FileTransferStopRequested", cancellationToken);
		return TypedResults.NoContent();
	}

	internal static async Task<IResult> CheckAsync(HttpContext httpContext, ClaimsPrincipal principal,
		[FromServices] Data.DatabaseContext database, [FromServices] IAntiforgery antiforgery,
		[FromServices] FileTransferService transfer, CancellationToken cancellationToken)
	{
		if (await Authorize(principal, database, cancellationToken) is { } refused)
		{
			return refused;
		}

		if (!await antiforgery.IsRequestValidAsync(httpContext))
		{
			return InvalidRequest();
		}

		try
		{
			var problems = await transfer.CheckAsync(database, cancellationToken);
			var names = await CompanyNamesAsync(database, problems.Select(x => x.CompanyId), cancellationToken);
			return TypedResults.Ok(new
			{
				total = problems.Count,
				problems = problems.Take(ShownProblems).Select(x => new
				{
					x.FileId,
					company = names.GetValueOrDefault(x.CompanyId, "—"),
					x.Name,
					x.Problem,
				}),
			});
		}
		catch (FileStoreUnavailableException)
		{
			return TypedResults.Conflict(new { error = "پوشهٔ فایل‌ها در دسترس نیست." });
		}
	}

	private static Task<IResult?> Authorize(ClaimsPrincipal principal, Data.DatabaseContext database,
		CancellationToken cancellationToken) =>
		UserAdministrationEndpoints.AuthorizeInstallationAdministratorAsync(principal, database, cancellationToken);

	private static IResult InvalidRequest() =>
		TypedResults.Problem(title: "درخواست نامعتبر است.", statusCode: StatusCodes.Status400BadRequest);

	private static async Task AuditAsync(Data.DatabaseContext database, HttpContext httpContext,
		ClaimsPrincipal principal, string eventType, CancellationToken cancellationToken)
	{
		database.SecurityAuditEvents.Add(Infrastructure.Security.InstallationAdminAudit.CreateEvent(
			Infrastructure.Tenancy.CompanyAccessService.GetUserId(principal)!.Value, eventType, "FileStorage", null,
			new { }, httpContext.Connection.RemoteIpAddress?.ToString()));
		await database.SaveChangesAsync(cancellationToken);
	}

	private static async Task<Dictionary<Guid, string>> CompanyNamesAsync(Data.DatabaseContext database,
		IEnumerable<Guid> ids, CancellationToken cancellationToken)
	{
		var wanted = ids.Distinct().ToList();
		return await database.Companies.AsNoTracking().Where(x => wanted.Contains(x.Id))
			.ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);
	}
}
