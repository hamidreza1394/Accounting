using Domain;
using Infrastructure.Access;
using Infrastructure.Inventory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Server.Api.Inventory;

/// <summary>Units of measure: list, form, status, notes, conversation, files and Excel, in the same shape as warehouses.</summary>
public static partial class StorageCenterEndpoints
{
	public const string UnitViewPermission = "inventory.units.view";
	public const string UnitCreatePermission = "inventory.units.create";
	public const string UnitEditPermission = "inventory.units.edit";
	public const string UnitDeactivatePermission = "inventory.units.deactivate";
	public const string UnitDeletePermission = "inventory.units.delete";

	private const string UnitEntity = "UnitOfMeasure";
	private const int MaxUnits = 2000;
	/// <summary>Longest selection bitmap accepted, so the request line stays within the server limit.</summary>
	private const int MaxCodeText = 1800;
	private const int MaxUnitName = 100;
	private const int MaxUnitShortName = 20;

	private static readonly string[] DimensionKeys =
		["count", "weight", "volume", "length", "time", "energy", "temperature", "pressure", "frequency"];

	private static readonly string[] DimensionTitles =
		["سایر (شمارشی)", "وزن", "حجم", "متراژ", "زمان", "انرژی", "دما", "فشار", "فرکانس"];

	private static readonly string[] UnitExcelHeaders = ["عنوان", "بعد سنجش", "عنوان اختصار"];

	private static void MapUnitEndpoints(RouteGroupBuilder api)
	{
		var units = api.MapGroup("/inventory/units");
		// A refused attempt restarts whole (a new transaction from the copy lock onwards) when SQL Server
		// made one attempt a deadlock victim; bounded, so a persistent deadlock still ends in its own answer.
		units.AddEndpointFilter(new Infrastructure.FiscalPeriods.FiscalPeriodProblemFilter());
		units.AddEndpointFilter(new DeadlockRestartFilter());
		Read(units.MapGet("", UnitListAsync));
		// The form needs the next code and the dimensions before it can create anything, so creating is enough here.
		// The answer carries form metadata only: no unit, note, message or file is read for it.
		Read(units.MapGet("/options", UnitOptionsAsync), UnitCreatePermission);
		Read(units.MapGet("/{unitId:guid}", UnitGetAsync));
		Read(units.MapGet("/{unitId:guid}/history", UnitHistoryAsync));
		Read(units.MapGet("/export", UnitExportAsync));
		Read(units.MapGet("/import-template", UnitImportTemplate));
		Write(units.MapPost("", CreateUnitAsync), UnitCreatePermission);
		Write(units.MapPut("/{unitId:guid}", UpdateUnitAsync), UnitEditPermission);
		Write(units.MapPost("/{unitId:guid}/status", ChangeUnitStatusAsync), UnitDeactivatePermission);
		Write(units.MapPost("/{unitId:guid}/delete", DeleteUnitAsync), UnitDeletePermission, Sensitive);
		Write(units.MapPost("/import", ImportUnitsAsync), UnitCreatePermission, Sensitive);
		Read(units.MapGet("/{unitId:guid}/attachments/{attachmentId:guid}", DownloadUnitAttachmentAsync));
		Write(units.MapPost("/{unitId:guid}/attachments", UploadUnitAttachmentAsync)
			.WithMetadata(new RequestSizeLimitAttribute(MaxAttachmentRequestBytes)), UnitEditPermission, Sensitive);
		Write(units.MapPost("/{unitId:guid}/attachments/{attachmentId:guid}/delete", DeleteUnitAttachmentAsync), UnitEditPermission);

		// Reading takes the view permission and nothing else: being allowed to change units does not show them.
		static void Read(RouteHandlerBuilder route, params string[] alternatives) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, UnitViewPermission, CompanyModuleAccessIntent.Read,
				alternativeReadPermissions: alternatives.Length == 0 ? null : (IReadOnlyList<string>)alternatives)
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy);

		static void Write(RouteHandlerBuilder route, string permission, string policy = Infrastructure.Security.RateLimitingPolicies.ApiPolicy) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, permission, CompanyModuleAccessIntent.Write)
			.RequireRateLimiting(policy);
	}

	/// <summary>Every version of this period, removed ones included: for codes, identity and carrying forward.</summary>
	private static IQueryable<UnitOfMeasureVersion> UnitVersions(Data.DatabaseContext database, Scope scope) =>
		database.UnitOfMeasureVersions.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId
			&& x.FiscalPeriodId == scope.PeriodId);

	private static IQueryable<UnitOfMeasureVersion> Units(Data.DatabaseContext database, Scope scope) =>
		UnitVersions(database, scope).Where(x => !x.IsRemoved);

	private static IQueryable<UnitOfMeasureNote> UnitNotes(Data.DatabaseContext database, Scope scope) =>
		database.UnitOfMeasureNotes.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);

	private static IQueryable<UnitOfMeasureMessage> UnitMessages(Data.DatabaseContext database, Scope scope) =>
		database.UnitOfMeasureMessages.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);

	private static IQueryable<UnitOfMeasureAttachment> UnitFiles(Data.DatabaseContext database, Scope scope) =>
		database.UnitOfMeasureAttachments.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);

	private static IQueryable<UnitOfMeasureUpload> UnitUploads(Data.DatabaseContext database, Scope scope) =>
		database.UnitOfMeasureUploads.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);

	/// <summary>
	/// The earlier period an open period still takes its units from: the latest one that has any, until this period is first
	/// written to. Null once it has its own, and always for a closed period.
	/// </summary>
	private static async Task<Guid?> InheritedFromAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken) =>
		!scope.AllowsWrites || await UnitVersions(database, scope).AnyAsync(cancellationToken)
			? null
			: await LatestEarlierAsync(database, scope, cancellationToken);

	/// <summary>The latest period before this one that has units.</summary>
	private static async Task<Guid?> LatestEarlierAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken)
	{
		var start = await database.FiscalPeriods.Where(x => x.Id == scope.PeriodId && x.CompanyId == scope.CompanyId)
			.Select(x => x.StartDate).SingleAsync(cancellationToken);
		return await database.FiscalPeriods
			.Where(x => x.CompanyId == scope.CompanyId && x.StartDate < start
				&& database.UnitOfMeasureVersions.Any(v => v.FiscalPeriodId == x.Id && v.CompanyId == scope.CompanyId
					&& v.TenantId == scope.TenantId))
			.OrderByDescending(x => x.StartDate).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(cancellationToken);
	}

	/// <summary>Where the unit rows of this period are read from. Reading never writes anything.</summary>
	private static async Task<Scope> RowsScopeAsync(Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken) =>
		await InheritedFromAsync(database, scope, cancellationToken) is { } source ? scope with { PeriodId = source } : scope;

	/// <summary>
	/// Gives the period its own copy of the inherited units, once, as part of its first write: the request has then passed
	/// the permission, antiforgery and licence checks of a write. Notes, messages and files stay where they were written.
	/// The rows join the transaction of that write and are committed with it, so a request that is refused afterwards
	/// leaves neither a copy nor an initialized period behind.
	/// </summary>
	private static async Task CarryUnitsForwardAsync(
		Data.DatabaseContext database, HttpContext httpContext, Scope scope, DateTime now,
		Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction, CancellationToken cancellationToken)
	{
		// First: every write of units passes here, at the start of its transaction and before any row is read.
		await Infrastructure.FiscalPeriods.FiscalPeriodLock.EnterWriteAsync(database, scope.CompanyId, scope.PeriodId, cancellationToken);

		var resource = $"faranou:uom-carry:{scope.PeriodId:D}";
		var sqlServer = transaction is not null && database.Database.IsSqlServer();
		if (sqlServer)
		{
			// First writes of a period take turns, so it gets one copy of one source even if the source changes
			// meanwhile. The lock is taken before any read of the unit rows, so a request queuing for it holds no
			// row locks of its own and cannot deadlock with the request that is copying. It ends with the
			// transaction; a period that turns out to have rows of its own already releases it at once, so the
			// writes of an initialized period never queue behind one another. A wait that times out is a busy
			// database (51401, retryable); one that lost the lock to a deadlock is a rerun (51402).
			await database.Database.ExecuteSqlAsync(
				$"DECLARE @r int; EXEC @r = sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000; IF @r = -1 THROW 51401, 'The unit copy of this period is busy.', 1; IF @r < -1 THROW 51402, 'The unit copy of this period lost the lock to a deadlock.', 1;",
				cancellationToken);
		}

		// Reading again under the lock shows what the request before this one copied.
		if (await InheritedFromAsync(database, scope, cancellationToken) is not { } source)
		{
			if (sqlServer)
			{
				await database.Database.ExecuteSqlAsync(
					$"EXEC sp_releaseapplock @Resource = {resource}, @LockOwner = 'Transaction';",
					cancellationToken);
			}

			return;
		}

		await CopyUnitsAsync(database, httpContext, scope, source, now, cancellationToken);
	}

	/// <summary>
	/// Gives a period without units its own copy of the units it inherits. Used when a period is created or closed,
	/// by a caller that holds the exclusive fiscal period locks; does nothing when the period already has units.
	/// </summary>
	internal static async Task SnapshotUnitsAsync(
		Data.DatabaseContext database, HttpContext httpContext, Guid tenantId, Guid companyId, Guid periodId, Guid userId,
		DateTime now, CancellationToken cancellationToken)
	{
		var scope = new Scope(tenantId, companyId, periodId, userId, AllowsWrites: true);
		if (await InheritedFromAsync(database, scope, cancellationToken) is { } source)
		{
			await CopyUnitsAsync(database, httpContext, scope, source, now, cancellationToken);
		}
	}

	private static async Task CopyUnitsAsync(
		Data.DatabaseContext database, HttpContext httpContext, Scope scope, Guid source, DateTime now,
		CancellationToken cancellationToken)
	{
		// The whole definition set of the source, removed versions included: a source that only holds removed units still
		// leaves the period with rows of its own, which is what marks it as initialized from that source for good.
		var carried = await database.UnitOfMeasureVersions.AsNoTracking()
			.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && x.FiscalPeriodId == source)
			.ToListAsync(cancellationToken);
		foreach (var version in carried)
		{
			var copy = new UnitOfMeasureVersion
			{
				TenantId = scope.TenantId,
				CompanyId = scope.CompanyId,
				FiscalPeriodId = scope.PeriodId,
				UnitOfMeasureId = version.UnitOfMeasureId,
				Code = version.Code,
				Name = version.Name,
				NormalizedName = version.NormalizedName,
				ShortName = version.ShortName,
				Dimension = version.Dimension,
				Status = version.Status,
				StatusReason = version.StatusReason,
				IsRemoved = version.IsRemoved,
				CreatedAtUtc = now,
				CreatedByUserId = scope.UserId,
				UpdatedAtUtc = now,
				UpdatedByUserId = scope.UserId,
			};
			database.UnitOfMeasureVersions.Add(copy);
			if (version.IsRemoved)
			{
				// A unit that is gone in the source is not carried in as a new definition, so it is not announced either.
				continue;
			}

			AddHistory(database, httpContext, scope, UnitEntity, copy.Id, "UnitCarriedForward", now,
				[new FieldChange("واحد سنجش", string.Empty, $"{Fa(copy.Code)} - {copy.Name}")]);
		}

		await database.SaveChangesAsync(cancellationToken);
	}

	private static IResult UnitInvalid(IReadOnlyList<string> errors) =>
		TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["unit"] = errors.ToArray() });

	/// <summary>
	/// An upload id that is already taken, whether by this company or by another owner: one answer for both cases, so a
	/// caller can never learn from it that an id belongs to somebody else. The user sends the file again for a new id.
	/// </summary>
	private static IResult UploadIdTaken() =>
		Problem(StatusCodes.Status409Conflict, "storage_upload_taken", "این شناسهٔ بارگذاری پیش‌تر استفاده شده است؛ فایل را دوباره بفرستید.");

	private const int MaxDeadlockRestarts = 2;

	/// <summary>
	/// Restarts a unit attempt, whole, when SQL Server made it a deadlock victim: a new transaction from the copy
	/// lock onwards, every check re-read after it, and the request body readable again. A deadlock victim's own
	/// transaction is already rolled back by SQL Server, so nothing of the failed attempt survives the restart.
	/// </summary>
	private sealed class DeadlockRestartFilter : IEndpointFilter
	{
		public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
		{
			var httpContext = context.HttpContext;
			// The handler reads the body itself, so it is buffered here and rewound for every restart.
			httpContext.Request.EnableBuffering();
			for (var attempt = 1; ; attempt++)
			{
				try
				{
					return await next(context);
				}
				catch (Exception exception) when (attempt <= MaxDeadlockRestarts
					&& !httpContext.Response.HasStarted && RestartWorthy(exception))
				{
					httpContext.RequestServices.GetRequiredService<Data.DatabaseContext>().ChangeTracker.Clear();
					if (httpContext.Request.Body.CanSeek)
					{
						httpContext.Request.Body.Position = 0;
					}
				}
			}
		}

		/// <summary>A deadlock victim anywhere in the attempt: a row deadlock, or the copy lock lost to one, or a
		/// copy lock wait that could not finish because the holder was deadlocked with someone else.</summary>
		private static bool RestartWorthy(Exception exception)
		{
			for (var current = exception; current is not null; current = current.InnerException)
			{
				if (current is Microsoft.Data.SqlClient.SqlException { Number: 1205 or 51401 or 51402 or Infrastructure.FiscalPeriods.FiscalPeriodLock.LostError })
				{
					return true;
				}
			}

			return false;
		}
	}

	/// <summary>
	/// A create id that is already taken, whether by this company or by another owner: one answer for both cases,
	/// with the same stable code as an upload id, so a caller can never learn from it that an id belongs to
	/// somebody else. The user sends the create again with a new id.
	/// </summary>
	private static IResult UnitIdTaken() =>
		Problem(StatusCodes.Status409Conflict, "storage_upload_taken", "این شناسه پیش‌تر استفاده شده است؛ درخواست را با شناسهٔ تازه دوباره بفرستید.");

	private sealed record UnitIdentityOwner(Guid TenantId, Guid CompanyId);

	private static bool OwnUnitIdentity(UnitIdentityOwner owner, Scope scope) =>
		owner.TenantId == scope.TenantId && owner.CompanyId == scope.CompanyId;

	private static async Task<UnitIdentityOwner?> UnitIdentityOwnerAsync(
		Data.DatabaseContext database, Guid id, CancellationToken cancellationToken) =>
		await database.UnitsOfMeasure.AsNoTracking()
			.Where(x => x.Id == id)
			.Select(x => new UnitIdentityOwner(x.TenantId, x.CompanyId))
			.FirstOrDefaultAsync(cancellationToken);

	/// <summary>Did the insert of a new unit's identity lose a race against a request that stored the same id first?</summary>
	private static bool IdentityClash(DbUpdateException exception) =>
		exception.Entries.Any(entry => entry.Entity is UnitOfMeasure)
		&& exception.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 };

	private static bool DeadlockVictim(Exception exception)
	{
		for (var current = exception; current is not null; current = current.InnerException)
		{
			if (current is Microsoft.Data.SqlClient.SqlException { Number: 1205 })
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Saves a unit write. The id of a new unit is unique across the whole table, so two requests that race for one
	/// create id cannot both succeed: the loser's insert is refused by SQL Server and the state of the table then
	/// decides its answer — the record of this company (the same create sent again), or the one generic refusal
	/// that never says whose id it is. A deadlock victim's transaction is already rolled back by SQL Server, so
	/// the state is read after it is gone.
	/// </summary>
	private static async Task<IResult?> TrySaveUnitAsync(
		Data.DatabaseContext database, Scope scope, Guid? createId, CancellationToken cancellationToken)
	{
		try
		{
			await database.SaveChangesAsync(cancellationToken);
			return null;
		}
		catch (DbUpdateException exception) when (createId is { } && IdentityClash(exception))
		{
			database.ChangeTracker.Clear();
			return await UnitIdentityOwnerAsync(database, createId.Value, cancellationToken) is { } winner
				? OwnUnitIdentity(winner, scope)
					? Problem(StatusCodes.Status409Conflict, "inventory_unit_already_created", "این واحد سنجش پیش‌تر ثبت شده است.")
					: UnitIdTaken()
				: Conflict();
		}
		catch (DbUpdateException exception) when (createId is { } && database.Database.IsSqlServer() && DeadlockVictim(exception))
		{
			database.ChangeTracker.Clear();
			if (database.Database.CurrentTransaction is { } doomed)
			{
				await doomed.RollbackAsync(cancellationToken);
			}

			// A deadlock that actually decided the create-id race has its winner on the table now:
			// the loser answers from the stored state, like any other late loser. With no winner at
			// all the deadlock was about rows this create never raced for, so swallowing it here
			// would hide a retryable failure behind a bare conflict; the attempt is thrown again and
			// the filter restarts the whole request, bounded, instead.
			var winner = await UnitIdentityOwnerAsync(database, createId.Value, cancellationToken);
			if (winner is null)
			{
				throw;
			}

			return OwnUnitIdentity(winner, scope)
				? Problem(StatusCodes.Status409Conflict, "inventory_unit_already_created", "این واحد سنجش پیش‌تر ثبت شده است.")
				: UnitIdTaken();
		}
		catch (DbUpdateConcurrencyException)
		{
			return Conflict();
		}
		catch (DbUpdateException exception) when (exception.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 or 547 })
		{
			// Another user took the code or name, linked something, or removed a referenced row in the meantime.
			// A deadlock victim is not swallowed here: it restarts the whole attempt above instead.
			return Conflict();
		}
	}

	private static string UnitStatusName(UnitOfMeasureStatus status) => status switch
	{
		UnitOfMeasureStatus.Suspended => "suspended",
		UnitOfMeasureStatus.Inactive => "inactive",
		_ => "active",
	};

	private static string UnitStatusTitle(UnitOfMeasureStatus status) => status switch
	{
		UnitOfMeasureStatus.Suspended => "معلق",
		UnitOfMeasureStatus.Inactive => "غیرفعال",
		_ => "فعال",
	};

	private static UnitOfMeasureStatus? ParseUnitStatus(string? value) => value switch
	{
		"active" => UnitOfMeasureStatus.Active,
		"suspended" => UnitOfMeasureStatus.Suspended,
		"inactive" => UnitOfMeasureStatus.Inactive,
		_ => null,
	};

	/// <summary>
	/// Is this the version the client read? A copy nobody has changed also answers to the version of an identical row
	/// of another period, which is what a client read before this period had rows of its own.
	/// </summary>
	private static async Task<bool> SameVersionAsync(
		Data.DatabaseContext database, Scope scope, UnitOfMeasureVersion unit, string? rowVersion, CancellationToken cancellationToken)
	{
		if (!TryDecode(rowVersion, out var version))
		{
			return false;
		}

		if (version.SequenceEqual(unit.RowVersion))
		{
			return true;
		}

		if (unit.UpdatedAtUtc != unit.CreatedAtUtc)
		{
			return false;
		}

		// The row that version names still says exactly what the copy says, so the client read what is stored here.
		var read = await database.UnitOfMeasureVersions.AsNoTracking()
			.SingleOrDefaultAsync(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId
				&& x.UnitOfMeasureId == unit.UnitOfMeasureId && x.RowVersion == version, cancellationToken);
		return read is not null
			&& (read.Code, read.Name, read.ShortName, read.Dimension, read.Status, read.StatusReason)
				== (unit.Code, unit.Name, unit.ShortName, unit.Dimension, unit.Status, unit.StatusReason);
	}

	private static async Task<List<UnitListRow>> UnitRowsAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken) =>
		(await Units(database, scope).AsNoTracking().OrderBy(x => x.Code).ToListAsync(cancellationToken))
		.Select(x => new UnitListRow(x.UnitOfMeasureId, x.Code, x.Name, x.ShortName, DimensionKeys[(int)x.Dimension],
			DimensionTitles[(int)x.Dimension], UnitStatusName(x.Status), x.StatusReason, x.UpdatedAtUtc,
			Convert.ToBase64String(x.RowVersion)))
		.ToList();

	private static async Task<IResult> UnitListAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var rows = await RowsScopeAsync(database, scope, cancellationToken);
		return TypedResults.Ok(new UnitListResponse(scope.PeriodId, scope.AllowsWrites,
			await UnitRowsAsync(database, rows, cancellationToken)));
	}

	private static async Task<IResult> UnitOptionsAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var rows = await RowsScopeAsync(database, scope, cancellationToken);
		var taken = await TakenUnitCodesAsync(database, rows, cancellationToken);
		return TypedResults.Ok(new UnitOptionsResponse(scope.PeriodId, scope.AllowsWrites, FirstFreeCode(taken),
			DimensionKeys.Select((key, index) => new UnitDimensionOption(key, DimensionTitles[index])).ToList()));
	}

	/// <summary>The codes in use in a period. A removed unit gives its code back (owner decision, 2026-12-28).</summary>
	private static async Task<HashSet<int>> TakenUnitCodesAsync(Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken) =>
		(await UnitVersions(database, scope).Where(x => !x.IsRemoved).Select(x => x.Code).ToListAsync(cancellationToken)).ToHashSet();

	private static int FirstFreeCode(HashSet<int> taken)
	{
		var code = 1;
		while (taken.Contains(code))
		{
			code++;
		}

		return code;
	}

	private static int TakeFirstFreeCode(HashSet<int> taken)
	{
		var code = FirstFreeCode(taken);
		taken.Add(code);
		return code;
	}

	private static async Task<IResult> UnitGetAsync(
		Guid unitId, HttpContext httpContext, [FromServices] Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		return await UnitDetailAsync(database, scope, unitId, cancellationToken);
	}

	private static async Task<IResult> UnitDetailAsync(
		Data.DatabaseContext database, Scope scope, Guid unitId, CancellationToken cancellationToken)
	{
		var rows = await RowsScopeAsync(database, scope, cancellationToken);
		var unit = await Units(database, rows).AsNoTracking().SingleOrDefaultAsync(x => x.UnitOfMeasureId == unitId, cancellationToken);
		if (unit is null)
		{
			return NotFound();
		}

		// An inherited unit shows its definition only: notes, messages and files belong to the period they were written in.
		Guid? own = rows == scope ? unit.Id : null;
		var notes = await UnitNotes(database, scope).AsNoTracking().Where(x => x.UnitOfMeasureVersionId == own)
			.OrderByDescending(x => x.IsPinned).ThenByDescending(x => x.CreatedAtUtc).ToListAsync(cancellationToken);
		var messages = await UnitMessages(database, scope).AsNoTracking().Where(x => x.UnitOfMeasureVersionId == own)
			.OrderBy(x => x.CreatedAtUtc).ToListAsync(cancellationToken);
		var files = await UnitFiles(database, scope).AsNoTracking().Where(x => x.UnitOfMeasureVersionId == own)
			.OrderBy(x => x.CreatedAtUtc).Select(x => new AttachmentRow(x.Id, x.FileName, x.Size)).ToListAsync(cancellationToken);
		var names = await UserNamesAsync(database,
			notes.Select(x => x.CreatedByUserId).Concat(messages.Select(x => x.CreatedByUserId)), cancellationToken);
		return TypedResults.Ok(new UnitDetail(
			scope.PeriodId, scope.AllowsWrites, unit.UnitOfMeasureId, Convert.ToBase64String(unit.RowVersion), unit.Code, unit.Name,
			unit.ShortName, DimensionKeys[(int)unit.Dimension], UnitStatusName(unit.Status), unit.StatusReason,
			notes.Select(x => new NoteRow(x.Id, x.Title, x.Text, x.IsPinned,
				names.GetValueOrDefault(x.CreatedByUserId, string.Empty), x.CreatedAtUtc)).ToList(),
			messages.Select(x => new MessageRow(x.Id, x.Text,
				names.GetValueOrDefault(x.CreatedByUserId, string.Empty), x.CreatedAtUtc)).ToList(),
			files, unit.CreatedAtUtc, unit.UpdatedAtUtc));
	}

	private static async Task<IResult> UnitHistoryAsync(
		Guid unitId, HttpContext httpContext, [FromServices] Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var rows = await RowsScopeAsync(database, scope, cancellationToken);
		var version = await Units(database, rows).AsNoTracking().SingleOrDefaultAsync(x => x.UnitOfMeasureId == unitId, cancellationToken);
		// An inherited unit has no history of its own yet.
		return version is null
			? NotFound()
			: TypedResults.Ok(await HistoryEntriesAsync(database, scope, UnitEntity, rows == scope ? version.Id : Guid.Empty, cancellationToken));
	}

	private static Task<IResult> CreateUnitAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, [FromServices] TimeProvider timeProvider,
		[FromServices] Infrastructure.Tenancy.CompanyAccessService companyAccess, CancellationToken cancellationToken) =>
		SaveUnitAsync(httpContext, database, timeProvider, companyAccess, unitId: null, cancellationToken);

	private static Task<IResult> UpdateUnitAsync(
		Guid unitId, HttpContext httpContext, [FromServices] Data.DatabaseContext database, [FromServices] TimeProvider timeProvider,
		[FromServices] Infrastructure.Tenancy.CompanyAccessService companyAccess, CancellationToken cancellationToken) =>
		SaveUnitAsync(httpContext, database, timeProvider, companyAccess, unitId, cancellationToken);

	private static async Task<IResult> SaveUnitAsync(
		HttpContext httpContext, Data.DatabaseContext database, TimeProvider timeProvider,
		Infrastructure.Tenancy.CompanyAccessService companyAccess, Guid? unitId, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<SaveUnitRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		if (request.PeriodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		// The answer to a change carries the notes, messages and files, so changing takes the view permission too.
		if (unitId is not null
			&& !await companyAccess.HasPermissionAsync(scope.UserId, scope.CompanyId, UnitViewPermission, cancellationToken))
		{
			return Problem(StatusCodes.Status403Forbidden, "unit_view_required", "برای تغییر واحد سنجش مجوز مشاهدهٔ آن لازم است.");
		}

		// The copy of the inherited units is part of this write: it is committed with it, or rolled back with it.
		await using var transaction = await SerializableAsync(database, scope, cancellationToken);
		if (unitId is null)
		{
			await StorageCenterEndpoints.LockNewCodeAsync(database, scope.CompanyId, "unit", cancellationToken);
		}

		await CarryUnitsForwardAsync(database, httpContext, scope, timeProvider.GetUtcNow().UtcDateTime, transaction, cancellationToken);
		var createId = unitId is null && request.CreateId is { } chosen && chosen != Guid.Empty ? chosen : (Guid?)null;
		// The id of a unit is unique across the whole table, so an id another company holds cannot be created again
		// anywhere. A record of this company is the same create sent again after its answer was lost: nothing is
		// added, and the client reads the record by this id and saves what differs with its row version. A record of
		// another owner gets the one generic answer, so no answer reveals whose id it is.
		if (createId is { } taken && await UnitIdentityOwnerAsync(database, taken, cancellationToken) is { } owner)
		{
			return OwnUnitIdentity(owner, scope)
				? Problem(StatusCodes.Status409Conflict, "inventory_unit_already_created", "این واحد سنجش پیش‌تر ثبت شده است.")
				: UnitIdTaken();
		}

		UnitOfMeasureVersion? unit = null;
		if (unitId is not null)
		{
			unit = await Units(database, scope).SingleOrDefaultAsync(x => x.UnitOfMeasureId == unitId, cancellationToken);
			if (unit is null)
			{
				return NotFound();
			}

			if (!await SameVersionAsync(database, scope, unit, request.RowVersion, cancellationToken))
			{
				return Conflict();
			}
		}

		var errors = new List<string>();
		var name = StorageCenterRules.Clean(request.Name);
		var nameKey = StorageCenterRules.NameKey(request.Name);
		if (name.Length is 0 or > MaxUnitName)
		{
			errors.Add("عنوان واحد سنجش را وارد کنید (حداکثر ۱۰۰ نویسه).");
		}

		var shortName = StorageCenterRules.Clean(request.ShortName);
		if (shortName.Length > MaxUnitShortName)
		{
			errors.Add("عنوان اختصار حداکثر ۲۰ نویسه است.");
		}

		var dimension = Array.IndexOf(DimensionKeys, request.Dimension);
		if (dimension < 0)
		{
			errors.Add("بعد سنجش را انتخاب کنید.");
		}

		var currentStatus = unit?.Status ?? UnitOfMeasureStatus.Active;
		var status = request.Status is null ? currentStatus : ParseUnitStatus(request.Status);
		var reason = request.Status is null ? unit?.StatusReason ?? string.Empty : StorageCenterRules.Clean(request.StatusReason);
		if (status is null)
		{
			errors.Add("وضعیت معتبر نیست.");
		}
		else if (status == UnitOfMeasureStatus.Active)
		{
			reason = string.Empty;
		}
		else if (reason.Length is 0 or > StorageCenterRules.MaxReason)
		{
			errors.Add("دلیل تغییر وضعیت را بنویسید (حداکثر ۵۰۰ نویسه).");
		}

		var versionId = unit?.Id;
		var notes = await UnitNotes(database, scope).Where(x => x.UnitOfMeasureVersionId == versionId).ToListAsync(cancellationToken);
		if (request.Notes is { } noteInputs && (noteInputs.Count > MaxNotes || noteInputs.Any(x => x is null
			|| StorageCenterRules.Clean(x.Title).Length is 0 or > 200 || (x.Text ?? string.Empty).Length > 2000
			|| (x.Id is { } id && notes.All(note => note.Id != id)))
			|| noteInputs.Where(x => x.Id is not null).GroupBy(x => x.Id).Any(group => group.Count() > 1)))
		{
			errors.Add("هر یادداشت باید عنوان داشته باشد (حداکثر ۲۰۰ نویسه) و متن آن حداکثر ۲۰۰۰ نویسه باشد.");
		}

		var messages = (request.Messages ?? []).Select(x => (x?.Text ?? string.Empty).Trim()).ToList();
		var messageCount = unit is null
			? 0
			: await UnitMessages(database, scope).CountAsync(x => x.UnitOfMeasureVersionId == unit.Id, cancellationToken);
		if (messages.Any(x => x.Length is 0 or > 1000) || messageCount + messages.Count > MaxMessages)
		{
			errors.Add("هر پیام باید متن داشته باشد (حداکثر ۱۰۰۰ نویسه) و تعداد پیام‌ها محدود است.");
		}

		if (errors.Count > 0)
		{
			return UnitInvalid(errors);
		}

		if ((status != currentStatus || reason != (unit?.StatusReason ?? string.Empty))
			&& !await companyAccess.HasPermissionAsync(scope.UserId, scope.CompanyId, UnitDeactivatePermission, cancellationToken))
		{
			return Problem(StatusCodes.Status403Forbidden, "unit_deactivate_forbidden", "شما مجوز تغییر وضعیت واحد سنجش را ندارید.");
		}

		if (await Units(database, scope).AnyAsync(x => x.UnitOfMeasureId != unitId && x.NormalizedName == nameKey, cancellationToken))
		{
			return Problem(StatusCodes.Status409Conflict, "inventory_duplicate_unit", "واحد سنجش دیگری همین عنوان را دارد.");
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		var create = unit is null;
		var before = unit is null ? [] : UnitSnapshot(unit, notes.Count);
		if (unit is null)
		{
			if (await Units(database, scope).CountAsync(cancellationToken) >= MaxUnits)
			{
				return UnitInvalid(["تعداد واحدهای سنجش به سقف مجاز رسیده است."]);
			}

			var identity = new UnitOfMeasure
			{
				TenantId = scope.TenantId,
				CompanyId = scope.CompanyId,
				CreatedAtUtc = now,
				CreatedByUserId = scope.UserId,
			};
			if (createId is { } given)
			{
				identity.SetId(given);
			}

			database.UnitsOfMeasure.Add(identity);
			unit = new UnitOfMeasureVersion
			{
				TenantId = scope.TenantId,
				CompanyId = scope.CompanyId,
				FiscalPeriodId = scope.PeriodId,
				UnitOfMeasureId = identity.Id,
				Code = FirstFreeCode(await TakenUnitCodesAsync(database, scope, cancellationToken)),
				CreatedAtUtc = now,
				CreatedByUserId = scope.UserId,
			};
			database.UnitOfMeasureVersions.Add(unit);
		}

		unit.Name = name;
		unit.NormalizedName = nameKey;
		unit.ShortName = shortName;
		unit.Dimension = (UnitOfMeasureDimension)dimension;
		unit.Status = status!.Value;
		unit.StatusReason = reason;
		unit.UpdatedAtUtc = now;
		unit.UpdatedByUserId = scope.UserId;

		var noteCount = notes.Count;
		if (request.Notes is { } updated)
		{
			database.UnitOfMeasureNotes.RemoveRange(notes.Where(x => updated.All(input => input.Id != x.Id)));
			foreach (var input in updated)
			{
				var note = notes.SingleOrDefault(x => x.Id == input.Id);
				if (note is null)
				{
					note = new UnitOfMeasureNote
					{
						TenantId = scope.TenantId,
						CompanyId = scope.CompanyId,
						UnitOfMeasureVersionId = unit.Id,
						CreatedAtUtc = now,
						CreatedByUserId = scope.UserId,
					};
					database.UnitOfMeasureNotes.Add(note);
				}

				note.Title = StorageCenterRules.Clean(input.Title);
				note.Text = (input.Text ?? string.Empty).Trim();
				note.IsPinned = input.IsPinned;
			}

			noteCount = updated.Count;
		}

		foreach (var text in messages)
		{
			database.UnitOfMeasureMessages.Add(new UnitOfMeasureMessage
			{
				TenantId = scope.TenantId,
				CompanyId = scope.CompanyId,
				UnitOfMeasureVersionId = unit.Id,
				Text = text,
				CreatedAtUtc = now,
				CreatedByUserId = scope.UserId,
			});
		}

		var changes = UnitSnapshot(unit, noteCount)
			.Where(x => before.GetValueOrDefault(x.Key, string.Empty) != x.Value)
			.Select(x => new FieldChange(x.Key, before.GetValueOrDefault(x.Key, string.Empty), x.Value))
			.ToList();
		if (changes.Count > 0 || create)
		{
			AddHistory(database, httpContext, scope, UnitEntity, unit.Id, create ? "UnitCreated" : "UnitUpdated", now, changes);
		}

		if (await TrySaveUnitAsync(database, scope, createId, cancellationToken) is { } failure)
		{
			return failure;
		}

		if (transaction is not null)
		{
			await transaction.CommitAsync(cancellationToken);
		}

		return await UnitDetailAsync(database, scope, unit.UnitOfMeasureId, cancellationToken);
	}

	private static Dictionary<string, string> UnitSnapshot(UnitOfMeasureVersion x, int notes) => new()
	{
		["عنوان"] = x.Name,
		["عنوان اختصار"] = x.ShortName,
		["بعد سنجش"] = DimensionTitles[(int)x.Dimension],
		["وضعیت"] = UnitStatusTitle(x.Status),
		["دلیل وضعیت"] = x.StatusReason,
		["تعداد یادداشت"] = Fa(notes),
	};

	private static async Task<IResult> ChangeUnitStatusAsync(
		Guid unitId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<ChangeStorageCenterStatusRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		if (request.PeriodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		await using var transaction = await SerializableAsync(database, scope, cancellationToken);
		await CarryUnitsForwardAsync(database, httpContext, scope, timeProvider.GetUtcNow().UtcDateTime, transaction, cancellationToken);
		var unit = await Units(database, scope).SingleOrDefaultAsync(x => x.UnitOfMeasureId == unitId, cancellationToken);
		if (unit is null)
		{
			return NotFound();
		}

		if (!await SameVersionAsync(database, scope, unit, request.RowVersion, cancellationToken))
		{
			return Conflict();
		}

		var status = ParseUnitStatus(request.Status);
		var reason = StorageCenterRules.Clean(request.Reason);
		if (status is null)
		{
			return UnitInvalid(["وضعیت معتبر نیست."]);
		}

		if (status == UnitOfMeasureStatus.Active)
		{
			reason = string.Empty;
		}
		else if (reason.Length is 0 or > StorageCenterRules.MaxReason)
		{
			return UnitInvalid(["دلیل تغییر وضعیت را بنویسید (حداکثر ۵۰۰ نویسه)."]);
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		AddHistory(database, httpContext, scope, UnitEntity, unit.Id, "UnitStatusChanged", now,
		[
			new FieldChange("وضعیت", UnitStatusTitle(unit.Status), UnitStatusTitle(status.Value)),
			new FieldChange("دلیل وضعیت", unit.StatusReason, reason),
		]);
		unit.Status = status.Value;
		unit.StatusReason = reason;
		unit.UpdatedAtUtc = now;
		unit.UpdatedByUserId = scope.UserId;
		if (await TrySaveUnitAsync(database, scope, null, cancellationToken) is { } failure)
		{
			return failure;
		}

		if (transaction is not null)
		{
			await transaction.CommitAsync(cancellationToken);
		}

		return TypedResults.NoContent();
	}

	// Nothing refers to a unit yet; the first table that does must add its blocker here.
	private static async Task<IResult> DeleteUnitAsync(
		Guid unitId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<RowVersionRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		if (request.PeriodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		await using var transaction = await SerializableAsync(database, scope, cancellationToken);
		await CarryUnitsForwardAsync(database, httpContext, scope, timeProvider.GetUtcNow().UtcDateTime, transaction, cancellationToken);
		var unit = await Units(database, scope).SingleOrDefaultAsync(x => x.UnitOfMeasureId == unitId, cancellationToken);
		if (unit is null)
		{
			return NotFound();
		}

		if (!await SameVersionAsync(database, scope, unit, request.RowVersion, cancellationToken))
		{
			return Conflict();
		}

		if (await UnitNotes(database, scope).AnyAsync(x => x.UnitOfMeasureVersionId == unit.Id, cancellationToken)
			|| await UnitMessages(database, scope).AnyAsync(x => x.UnitOfMeasureVersionId == unit.Id, cancellationToken)
			|| await UnitFiles(database, scope).AnyAsync(x => x.UnitOfMeasureVersionId == unit.Id, cancellationToken))
		{
			return Problem(StatusCodes.Status409Conflict, "inventory_unit_in_use",
				"واحد سنجش دارای سابقه (یادداشت، گفتگو یا پیوست) است و حذف نمی‌شود.");
		}

		if (await (await CurrentGoodsItemsAsync(database, scope, cancellationToken))
			// Further units and the units of combinations are written inside these two columns.
			.AnyAsync(x => x.UnitId == unitId || x.Stock.Contains(unitId.ToString()) || x.Variants.Contains(unitId.ToString()),
				cancellationToken))
		{
			return Problem(StatusCodes.Status409Conflict, "inventory_unit_in_use",
				"واحد سنجش در کالا به‌کار رفته و حذف نمی‌شود.");
		}

		// A combination of a goods item can carry a unit of its own; that reference keeps the unit alive too,
		// or the goods reader keeps a combination whose unit it can no longer name.
		foreach (var holder in await (await CurrentGoodsItemsAsync(database, scope, cancellationToken))
			.Where(x => x.Variants.Length > 0).Select(x => new { x.Title, x.Variants })
			.ToListAsync(cancellationToken))
		{
			if (InventoryGoodsVariants.Parse(holder.Variants).Combinations.Any(x => x.UnitId == unitId))
			{
				return Problem(StatusCodes.Status409Conflict, "inventory_unit_in_use",
					$"واحد سنجش در ترکیب کالای «{holder.Title}» به‌کار رفته و حذف نمی‌شود.");
			}
		}

		AddHistory(database, httpContext, scope, UnitEntity, unit.Id, "UnitDeleted", timeProvider.GetUtcNow().UtcDateTime,
			[new FieldChange("واحد سنجش", $"{Fa(unit.Code)} - {unit.Name}", string.Empty)]);
		// Only this period forgets the unit; its name becomes free again.
		unit.IsRemoved = true;
		unit.NormalizedName = unit.Id.ToString("N");
		unit.UpdatedAtUtc = timeProvider.GetUtcNow().UtcDateTime;
		unit.UpdatedByUserId = scope.UserId;
		if (await TrySaveUnitAsync(database, scope, null, cancellationToken) is { } failure)
		{
			return failure;
		}

		if (transaction is not null)
		{
			await transaction.CommitAsync(cancellationToken);
		}

		return TypedResults.NoContent();
	}

	/// <summary>
	/// Exactly the selected units. Their codes travel as «first.bits»: a base64url bitmap whose bit n means code first+n, so
	/// the address stays short however the selection is spread, and exact because a code is never used twice in a period.
	/// </summary>
	private static async Task<IResult> UnitExportAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromQuery] Guid periodId, [FromQuery] string? codes, [FromQuery] string? check, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		if (periodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		if (ParseCodes(codes) is not { } chosen)
		{
			return UnitInvalid(["ردیفی برای خروجی انتخاب نشده است."]);
		}

		var rows = (await UnitRowsAsync(database, await RowsScopeAsync(database, scope, cancellationToken), cancellationToken)).Where(x => chosen.Contains(x.Code)).ToList();
		// A code names a row only within what was read; the check names the units themselves.
		if (rows.Count != chosen.Count || IdentityCheck(rows.Select(x => x.Id)) != check)
		{
			return Problem(StatusCodes.Status409Conflict, "inventory_unit_selection_changed",
				"برخی از واحدهای انتخاب‌شده دیگر وجود ندارند؛ فهرست را تازه کنید.");
		}

		var content = WarehouseWorkbook.Write("واحدهای سنجش",
			["کد", "عنوان", "بعد سنجش", "عنوان اختصار", "وضعیت", "دلیل وضعیت"],
			rows.Select(x => (IReadOnlyList<string>)
				[Fa(x.Code), x.Name, x.DimensionTitle, x.ShortName, UnitStatusTitle(ParseUnitStatus(x.Status)!.Value), x.StatusReason]));
		return TypedResults.File(content, WarehouseWorkbook.ContentType, "units.xlsx");
	}

	/// <summary>FNV-1a of the unit ids in code order, as eight hex digits; the client computes the same.</summary>
	private static string IdentityCheck(IEnumerable<Guid> ids)
	{
		var hash = 2166136261u;
		foreach (var c in string.Join(',', ids))
		{
			hash = unchecked((hash ^ c) * 16777619u);
		}

		return hash.ToString("x8", System.Globalization.CultureInfo.InvariantCulture);
	}

	private static HashSet<int>? ParseCodes(string? value)
	{
		var parts = (value ?? string.Empty).Split('.');
		if (parts.Length != 2 || parts[1].Length is 0 or > MaxCodeText
			|| !int.TryParse(parts[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var first)
			|| first < 1 || first > int.MaxValue - (MaxCodeText * 6))
		{
			return null;
		}

		var codes = new HashSet<int>();
		var bits = new byte[parts[1].Length * 3 / 4];
		var text = parts[1].Replace('-', '+').Replace('_', '/');
		if (!Convert.TryFromBase64String(text.PadRight((text.Length + 3) / 4 * 4, '='), bits, out var length))
		{
			return null;
		}

		for (var bit = 0; bit < length * 8 && codes.Count <= MaxUnits; bit++)
		{
			if ((bits[bit / 8] & (1 << (bit % 8))) != 0)
			{
				codes.Add(first + bit);
			}
		}

		return codes.Count is > 0 and <= MaxUnits ? codes : null;
	}

	private static IResult UnitImportTemplate() =>
		TypedResults.File(WarehouseWorkbook.Write("واحدهای سنجش", UnitExcelHeaders, []), WarehouseWorkbook.ContentType, "units-template.xlsx");

	/// <summary>Creates the units of a sheet built on the template; one bad row rejects the whole file.</summary>
	private static async Task<IResult> ImportUnitsAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, [FromServices] ILoggerFactory loggerFactory,
		[FromServices] TimeProvider timeProvider, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<ImportWarehousesRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		if (request.PeriodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		var sheet = WarehouseWorkbook.ReadTemplate(request.Content ?? [], UnitExcelHeaders, out var wrongHeader,
			failure => LogUnreadableWorkbook(loggerFactory, failure));
		if (wrongHeader)
		{
			return UnitInvalid(["سرستون‌های فایل با الگو یکی نیست؛ فایل الگوی همین فهرست را دریافت و پر کنید."]);
		}

		if (sheet is null || sheet.Count == 0)
		{
			return UnitInvalid([$"فایل Excel خوانده نشد؛ از فایل الگو استفاده کنید (حداکثر {Fa(WarehouseWorkbook.MaxRows)} ردیف)."]);
		}

		await using var transaction = await SerializableAsync(database, scope, cancellationToken);
		await StorageCenterEndpoints.LockNewCodeAsync(database, scope.CompanyId, "unit", cancellationToken);
		await CarryUnitsForwardAsync(database, httpContext, scope, timeProvider.GetUtcNow().UtcDateTime, transaction, cancellationToken);
		var names = (await Units(database, scope).Select(x => x.NormalizedName).ToListAsync(cancellationToken)).ToHashSet();
		if (names.Count + sheet.Count > MaxUnits)
		{
			return UnitInvalid(["تعداد واحدهای سنجش از سقف مجاز بیشتر می‌شود."]);
		}

		var taken = await TakenUnitCodesAsync(database, scope, cancellationToken);
		var dimensions = DimensionTitles.Select(StorageCenterRules.NameKey).ToList();
		var errors = new List<string>();
		var now = timeProvider.GetUtcNow().UtcDateTime;
		foreach (var (line, cells) in sheet)
		{
			var problems = new List<string>();
			var name = StorageCenterRules.Clean(cells[0]);
			var nameKey = StorageCenterRules.NameKey(cells[0]);
			if (name.Length is 0 or > MaxUnitName)
			{
				problems.Add("عنوان خالی یا طولانی است");
			}
			else if (!names.Add(nameKey))
			{
				problems.Add("عنوان تکراری است");
			}

			var dimension = dimensions.IndexOf(StorageCenterRules.NameKey(cells[1]));
			if (dimension < 0)
			{
				problems.Add("بعد سنجش تعریف نشده است");
			}

			var shortName = StorageCenterRules.Clean(cells[2]);
			if (shortName.Length > MaxUnitShortName)
			{
				problems.Add("عنوان اختصار طولانی است");
			}

			if (problems.Count > 0)
			{
				errors.Add($"ردیف {Fa(line)}: {string.Join("، ", problems)}");
				continue;
			}

			var identity = new UnitOfMeasure
			{
				TenantId = scope.TenantId,
				CompanyId = scope.CompanyId,
				CreatedAtUtc = now,
				CreatedByUserId = scope.UserId,
			};
			database.UnitsOfMeasure.Add(identity);
			var unit = new UnitOfMeasureVersion
			{
				TenantId = scope.TenantId,
				CompanyId = scope.CompanyId,
				FiscalPeriodId = scope.PeriodId,
				UnitOfMeasureId = identity.Id,
				Code = TakeFirstFreeCode(taken),
				Name = name,
				NormalizedName = nameKey,
				ShortName = shortName,
				Dimension = (UnitOfMeasureDimension)dimension,
				CreatedAtUtc = now,
				CreatedByUserId = scope.UserId,
				UpdatedAtUtc = now,
				UpdatedByUserId = scope.UserId,
			};
			database.UnitOfMeasureVersions.Add(unit);
			AddHistory(database, httpContext, scope, UnitEntity, unit.Id, "UnitImported", now,
				[new FieldChange("واحد سنجش", string.Empty, $"{Fa(unit.Code)} - {name}")]);
		}

		if (errors.Count > 0)
		{
			return UnitInvalid(errors.Take(20).ToList());
		}

		if (await TrySaveUnitAsync(database, scope, null, cancellationToken) is { } failure)
		{
			return failure;
		}

		if (transaction is not null)
		{
			await transaction.CommitAsync(cancellationToken);
		}

		return TypedResults.Ok(new ImportWarehousesResponse(sheet.Count));
	}

	private static async Task<IResult> DownloadUnitAttachmentAsync(
		Guid unitId, Guid attachmentId, HttpContext httpContext, [FromServices] Data.DatabaseContext database, [FromServices] Infrastructure.Files.FileService files,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var version = await Units(database, scope).AsNoTracking().SingleOrDefaultAsync(x => x.UnitOfMeasureId == unitId, cancellationToken);
		if (version is null)
		{
			return NotFound();
		}

		var file = await UnitFiles(database, scope).AsNoTracking()
			.SingleOrDefaultAsync(x => x.Id == attachmentId && x.UnitOfMeasureVersionId == version.Id, cancellationToken);
		if (file is null)
		{
			return NotFound();
		}

		var content = file.StoredFileId is { } storedId
			? await files.ReadAsync(database, scope.TenantId, scope.CompanyId, storedId, cancellationToken)
			: file.Content;
		if (content is null)
		{
			return Problem(StatusCodes.Status503ServiceUnavailable, "file_unavailable", "فایل در دسترس نیست. به مدیر سیستم اطلاع دهید.");
		}

		httpContext.Response.Headers.XContentTypeOptions = "nosniff";
		return TypedResults.File(content, "application/octet-stream", file.FileName);
	}

	private static async Task<IResult> UploadUnitAttachmentAsync(
		Guid unitId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromServices] Infrastructure.Files.FileService files,
		[FromServices] TimeProvider timeProvider, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<UploadAttachmentRequest>(httpContext, MaxAttachmentRequestBytes);
		if (request is null)
		{
			return httpContext.Request.ContentLength > MaxAttachmentRequestBytes ? AttachmentTooLarge() : bodyError!;
		}

		if (request.PeriodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		var fileName = StorageCenterRules.Clean(Path.GetFileName((request.Name ?? string.Empty).Replace('\\', '/')));
		if (fileName.Length is 0 or > 200 || fileName.Any(char.IsControl))
		{
			return UnitInvalid(["نام فایل معتبر نیست (حداکثر ۲۰۰ نویسه)."]);
		}

		var content = request.Content ?? [];
		if (content.Length == 0)
		{
			return UnitInvalid(["فایل خالی است."]);
		}

		if (content.Length > MaxAttachmentBytes)
		{
			return AttachmentTooLarge();
		}

		await using var transaction = await SerializableAsync(database, scope, cancellationToken);
		await CarryUnitsForwardAsync(database, httpContext, scope, timeProvider.GetUtcNow().UtcDateTime, transaction, cancellationToken);
		var version = await Units(database, scope).AsNoTracking().SingleOrDefaultAsync(x => x.UnitOfMeasureId == unitId, cancellationToken);
		if (version is null)
		{
			return NotFound();
		}

		var uploadId = request.UploadId is { } given && given != Guid.Empty ? given : Guid.NewGuid();
		// This company's receipt answers the question; an id that some other owner already took gets the same generic
		// answer as one taken inside this company, so nothing about another tenant can be inferred from it.
		var receipt = await UnitUploads(database, scope).AsNoTracking()
			.SingleOrDefaultAsync(x => x.Id == uploadId && x.UnitOfMeasureVersionId == version.Id, cancellationToken);
		if (receipt is not null)
		{
			return TypedResults.NoContent();
		}

		if (await database.UnitOfMeasureUploads.AnyAsync(x => x.Id == uploadId, cancellationToken)
			|| await database.UnitOfMeasureAttachments.AnyAsync(x => x.Id == uploadId, cancellationToken))
		{
			return UploadIdTaken();
		}

		// After the retry is recognised: a file accepted by an earlier version must still be acknowledged.
		if (Infrastructure.Files.FileContentRules.Reject(fileName, content) is { } refused)
		{
			return Invalid([refused]);
		}

		if (await UnitFiles(database, scope).CountAsync(x => x.UnitOfMeasureVersionId == version.Id, cancellationToken) >= MaxAttachments)
		{
			return Problem(StatusCodes.Status409Conflict, "storage_attachment_limit", "تعداد پیوست‌های این واحد به حد مجاز رسیده است.");
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		Infrastructure.Files.StagedFile staged;
		try
		{
			staged = await files.StageAsync(database, scope.TenantId, scope.CompanyId, scope.UserId, fileName,
				Infrastructure.Files.FileContentRules.Detect(content), content, now, cancellationToken);
		}
		catch (Infrastructure.Files.FileStoreUnavailableException)
		{
			return Problem(StatusCodes.Status503ServiceUnavailable, "file_store_unavailable", "پوشهٔ فایل‌ها در دسترس نیست و چیزی ثبت نشد.");
		}

		// Unless the row is saved, leaving this method removes the written file again.
		using var stagedFile = staged;
		var attachment = new UnitOfMeasureAttachment
		{
			TenantId = scope.TenantId,
			CompanyId = scope.CompanyId,
			UnitOfMeasureVersionId = version.Id,
			FileName = fileName,
			Size = content.Length,
			StoredFileId = staged.File.Id,
			CreatedAtUtc = now,
			CreatedByUserId = scope.UserId,
		};
		attachment.SetId(uploadId);
		database.UnitOfMeasureAttachments.Add(attachment);
		var recorded = new UnitOfMeasureUpload
		{
			TenantId = scope.TenantId,
			CompanyId = scope.CompanyId,
			UnitOfMeasureVersionId = version.Id,
			CreatedAtUtc = now,
		};
		recorded.SetId(uploadId);
		database.UnitOfMeasureUploads.Add(recorded);
		AddHistory(database, httpContext, scope, UnitEntity, version.Id, "UnitAttachmentAdded", now,
			[new FieldChange("پیوست‌ها", string.Empty, fileName)]);
		if (await TrySaveUnitAsync(database, scope, null, cancellationToken) is { } failure)
		{
			return failure;
		}

		// From here only the commit is left; an unclear commit must never cost the file.
		staged.Keep();
		if (transaction is not null)
		{
			await transaction.CommitAsync(cancellationToken);
		}

		return TypedResults.NoContent();
	}

	private static async Task<IResult> DeleteUnitAttachmentAsync(
		Guid unitId, Guid attachmentId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromServices] Infrastructure.Files.FileService files,
		[FromServices] TimeProvider timeProvider, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<PeriodRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		if (request.PeriodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		await using var transaction = await SerializableAsync(database, scope, cancellationToken);
		await CarryUnitsForwardAsync(database, httpContext, scope, timeProvider.GetUtcNow().UtcDateTime, transaction, cancellationToken);
		var version = await Units(database, scope).AsNoTracking().SingleOrDefaultAsync(x => x.UnitOfMeasureId == unitId, cancellationToken);
		if (version is null)
		{
			return NotFound();
		}

		var file = await UnitFiles(database, scope)
			.SingleOrDefaultAsync(x => x.Id == attachmentId && x.UnitOfMeasureVersionId == version.Id, cancellationToken);
		if (file is null)
		{
			// Sent again after its answer was lost: the file was here and is gone, which is what was asked for.
			return await UnitUploads(database, scope)
				.AnyAsync(x => x.Id == attachmentId && x.UnitOfMeasureVersionId == version.Id, cancellationToken)
				? TypedResults.NoContent()
				: NotFound();
		}

		await Infrastructure.Files.FileService.ReleaseAsync(database, scope.TenantId, scope.CompanyId, file.StoredFileId,
			timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
		database.UnitOfMeasureAttachments.Remove(file);
		AddHistory(database, httpContext, scope, UnitEntity, version.Id, "UnitAttachmentRemoved",
			timeProvider.GetUtcNow().UtcDateTime, [new FieldChange("پیوست‌ها", file.FileName, string.Empty)]);
		if (await TrySaveUnitAsync(database, scope, null, cancellationToken) is { } failure)
		{
			return failure;
		}

		if (transaction is not null)
		{
			await transaction.CommitAsync(cancellationToken);
		}

		return TypedResults.NoContent();
	}
}

public sealed record SaveUnitRequest(
	Guid PeriodId, string? RowVersion, string? Name, string? ShortName, string? Dimension, string? Status = null,
	string? StatusReason = null, List<NoteInput>? Notes = null, List<MessageInput>? Messages = null,
	Guid? CreateId = null);

public sealed record UnitListRow(
	Guid Id, int Code, string Name, string ShortName, string Dimension, string DimensionTitle, string Status,
	string StatusReason, DateTime UpdatedAtUtc, string RowVersion);

public sealed record UnitListResponse(Guid PeriodId, bool AllowsWrites, List<UnitListRow> Items);

public sealed record UnitDimensionOption(string Key, string Title);

public sealed record UnitOptionsResponse(Guid PeriodId, bool AllowsWrites, int NextCode, List<UnitDimensionOption> Dimensions);

public sealed record UnitDetail(
	Guid PeriodId, bool AllowsWrites, Guid Id, string RowVersion, int Code, string Name, string ShortName, string Dimension,
	string Status, string StatusReason, List<NoteRow> Notes, List<MessageRow> Messages, List<AttachmentRow> Attachments,
	DateTime CreatedAtUtc, DateTime UpdatedAtUtc);
