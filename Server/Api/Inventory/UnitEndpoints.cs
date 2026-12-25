using Domain;
using Infrastructure.Access;
using Infrastructure.Inventory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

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
		Read(units.MapGet("", UnitListAsync));
		Read(units.MapGet("/options", UnitOptionsAsync));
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

		static void Read(RouteHandlerBuilder route) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, UnitViewPermission, CompanyModuleAccessIntent.Read,
				alternativeReadPermissions:
				[UnitCreatePermission, UnitEditPermission, UnitDeactivatePermission, UnitDeletePermission])
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy);

		static void Write(RouteHandlerBuilder route, string permission, string policy = Infrastructure.Security.RateLimitingPolicies.ApiPolicy) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, permission, CompanyModuleAccessIntent.Write)
			.RequireRateLimiting(policy);
	}

	private static IQueryable<UnitOfMeasure> Units(Data.DatabaseContext database, Scope scope) =>
		database.UnitsOfMeasure.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId
			&& x.FiscalPeriodId == scope.PeriodId);

	private static IQueryable<UnitOfMeasureNote> UnitNotes(Data.DatabaseContext database, Scope scope) =>
		database.UnitOfMeasureNotes.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);

	private static IQueryable<UnitOfMeasureMessage> UnitMessages(Data.DatabaseContext database, Scope scope) =>
		database.UnitOfMeasureMessages.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);

	private static IQueryable<UnitOfMeasureAttachment> UnitFiles(Data.DatabaseContext database, Scope scope) =>
		database.UnitOfMeasureAttachments.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);

	private static IResult UnitInvalid(IReadOnlyList<string> errors) =>
		TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["unit"] = errors.ToArray() });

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

	private static async Task<List<UnitListRow>> UnitRowsAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken) =>
		(await Units(database, scope).AsNoTracking().OrderBy(x => x.Code).ToListAsync(cancellationToken))
		.Select(x => new UnitListRow(x.Id, x.Code, x.Name, x.ShortName, DimensionKeys[(int)x.Dimension],
			DimensionTitles[(int)x.Dimension], UnitStatusName(x.Status), x.StatusReason, x.UpdatedAtUtc,
			Convert.ToBase64String(x.RowVersion)))
		.ToList();

	private static async Task<IResult> UnitListAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, CancellationToken cancellationToken) =>
		Verified(httpContext) is { } scope
			? TypedResults.Ok(new UnitListResponse(scope.PeriodId, scope.AllowsWrites,
				await UnitRowsAsync(database, scope, cancellationToken)))
			: ContextRequired();

	private static async Task<IResult> UnitOptionsAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var last = await Units(database, scope).MaxAsync(x => (int?)x.Code, cancellationToken) ?? 0;
		return TypedResults.Ok(new UnitOptionsResponse(scope.PeriodId, scope.AllowsWrites, last + 1,
			DimensionKeys.Select((key, index) => new UnitDimensionOption(key, DimensionTitles[index])).ToList()));
	}

	private static async Task<IResult> UnitGetAsync(
		Guid unitId, HttpContext httpContext, [FromServices] Data.DatabaseContext database, CancellationToken cancellationToken) =>
		Verified(httpContext) is { } scope
			? await UnitDetailAsync(database, scope, unitId, cancellationToken)
			: ContextRequired();

	private static async Task<IResult> UnitDetailAsync(
		Data.DatabaseContext database, Scope scope, Guid unitId, CancellationToken cancellationToken)
	{
		var unit = await Units(database, scope).AsNoTracking().SingleOrDefaultAsync(x => x.Id == unitId, cancellationToken);
		if (unit is null)
		{
			return NotFound();
		}

		var notes = await UnitNotes(database, scope).AsNoTracking().Where(x => x.UnitOfMeasureId == unitId)
			.OrderByDescending(x => x.IsPinned).ThenByDescending(x => x.CreatedAtUtc).ToListAsync(cancellationToken);
		var messages = await UnitMessages(database, scope).AsNoTracking().Where(x => x.UnitOfMeasureId == unitId)
			.OrderBy(x => x.CreatedAtUtc).ToListAsync(cancellationToken);
		var files = await UnitFiles(database, scope).AsNoTracking().Where(x => x.UnitOfMeasureId == unitId)
			.OrderBy(x => x.CreatedAtUtc).Select(x => new AttachmentRow(x.Id, x.FileName, x.Size)).ToListAsync(cancellationToken);
		var names = await UserNamesAsync(database,
			notes.Select(x => x.CreatedByUserId).Concat(messages.Select(x => x.CreatedByUserId)), cancellationToken);
		return TypedResults.Ok(new UnitDetail(
			scope.PeriodId, scope.AllowsWrites, unit.Id, Convert.ToBase64String(unit.RowVersion), unit.Code, unit.Name,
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

		return await Units(database, scope).AnyAsync(x => x.Id == unitId, cancellationToken)
			? TypedResults.Ok(await HistoryEntriesAsync(database, scope, UnitEntity, unitId, cancellationToken))
			: NotFound();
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

		await using var transaction = await SerializableAsync(database, cancellationToken);
		UnitOfMeasure? unit = null;
		if (unitId is not null)
		{
			unit = await Units(database, scope).SingleOrDefaultAsync(x => x.Id == unitId, cancellationToken);
			if (unit is null)
			{
				return NotFound();
			}

			if (!TryDecode(request.RowVersion, out var version) || !version.SequenceEqual(unit.RowVersion))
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

		var notes = await UnitNotes(database, scope).Where(x => x.UnitOfMeasureId == unitId).ToListAsync(cancellationToken);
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
			: await UnitMessages(database, scope).CountAsync(x => x.UnitOfMeasureId == unit.Id, cancellationToken);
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

		if (await Units(database, scope).AnyAsync(x => x.Id != unitId && x.NormalizedName == nameKey, cancellationToken))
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

			unit = new UnitOfMeasure
			{
				TenantId = scope.TenantId,
				CompanyId = scope.CompanyId,
				FiscalPeriodId = scope.PeriodId,
				Code = (await Units(database, scope).MaxAsync(x => (int?)x.Code, cancellationToken) ?? 0) + 1,
				CreatedAtUtc = now,
				CreatedByUserId = scope.UserId,
			};
			database.UnitsOfMeasure.Add(unit);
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
						UnitOfMeasureId = unit.Id,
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
				UnitOfMeasureId = unit.Id,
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

		if (await TrySaveAsync(database, cancellationToken) is { } failure)
		{
			return failure;
		}

		if (transaction is not null)
		{
			await transaction.CommitAsync(cancellationToken);
		}

		return await UnitDetailAsync(database, scope, unit.Id, cancellationToken);
	}

	private static Dictionary<string, string> UnitSnapshot(UnitOfMeasure x, int notes) => new()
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

		var unit = await Units(database, scope).SingleOrDefaultAsync(x => x.Id == unitId, cancellationToken);
		if (unit is null)
		{
			return NotFound();
		}

		if (!TryDecode(request.RowVersion, out var version) || !version.SequenceEqual(unit.RowVersion))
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
		return await TrySaveAsync(database, cancellationToken) ?? TypedResults.NoContent();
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

		await using var transaction = await SerializableAsync(database, cancellationToken);
		var unit = await Units(database, scope).SingleOrDefaultAsync(x => x.Id == unitId, cancellationToken);
		if (unit is null)
		{
			return NotFound();
		}

		if (!TryDecode(request.RowVersion, out var version) || !version.SequenceEqual(unit.RowVersion))
		{
			return Conflict();
		}

		if (await UnitNotes(database, scope).AnyAsync(x => x.UnitOfMeasureId == unitId, cancellationToken)
			|| await UnitMessages(database, scope).AnyAsync(x => x.UnitOfMeasureId == unitId, cancellationToken)
			|| await UnitFiles(database, scope).AnyAsync(x => x.UnitOfMeasureId == unitId, cancellationToken))
		{
			return Problem(StatusCodes.Status409Conflict, "inventory_unit_in_use",
				"واحد سنجش دارای سابقه (یادداشت، گفتگو یا پیوست) است و حذف نمی‌شود.");
		}

		AddHistory(database, httpContext, scope, UnitEntity, unit.Id, "UnitDeleted", timeProvider.GetUtcNow().UtcDateTime,
			[new FieldChange("واحد سنجش", $"{Fa(unit.Code)} - {unit.Name}", string.Empty)]);
		database.UnitsOfMeasure.Remove(unit);
		if (await TrySaveAsync(database, cancellationToken) is { } failure)
		{
			return failure;
		}

		if (transaction is not null)
		{
			await transaction.CommitAsync(cancellationToken);
		}

		return TypedResults.NoContent();
	}

	private static async Task<IResult> UnitExportAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromQuery] Guid[]? id, [FromQuery] Guid[]? except, [FromQuery] DateTime? asOf,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var rows = await UnitRowsAsync(database, scope, cancellationToken);
		if (id is { Length: > 0 })
		{
			var chosen = id.ToHashSet();
			rows = rows.Where(x => chosen.Contains(x.Id)).ToList();
		}

		// A unit added after the list was read was never selected, so it is left out too.
		if (asOf is { } read)
		{
			var existed = (await Units(database, scope).Where(x => x.CreatedAtUtc <= read).Select(x => x.Id)
				.ToListAsync(cancellationToken)).ToHashSet();
			rows = rows.Where(x => existed.Contains(x.Id)).ToList();
		}

		if (except is { Length: > 0 })
		{
			var left = except.ToHashSet();
			rows = rows.Where(x => !left.Contains(x.Id)).ToList();
		}

		var content = WarehouseWorkbook.Write("واحدهای سنجش",
			["کد", "عنوان", "بعد سنجش", "عنوان اختصار", "وضعیت", "دلیل وضعیت"],
			rows.Select(x => (IReadOnlyList<string>)
				[Fa(x.Code), x.Name, x.DimensionTitle, x.ShortName, UnitStatusTitle(ParseUnitStatus(x.Status)!.Value), x.StatusReason]));
		return TypedResults.File(content, WarehouseWorkbook.ContentType, "units.xlsx");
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

		await using var transaction = await SerializableAsync(database, cancellationToken);
		var names = (await Units(database, scope).Select(x => x.NormalizedName).ToListAsync(cancellationToken)).ToHashSet();
		if (names.Count + sheet.Count > MaxUnits)
		{
			return UnitInvalid(["تعداد واحدهای سنجش از سقف مجاز بیشتر می‌شود."]);
		}

		var code = await Units(database, scope).MaxAsync(x => (int?)x.Code, cancellationToken) ?? 0;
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

			var unit = new UnitOfMeasure
			{
				TenantId = scope.TenantId,
				CompanyId = scope.CompanyId,
				FiscalPeriodId = scope.PeriodId,
				Code = ++code,
				Name = name,
				NormalizedName = nameKey,
				ShortName = shortName,
				Dimension = (UnitOfMeasureDimension)dimension,
				CreatedAtUtc = now,
				CreatedByUserId = scope.UserId,
				UpdatedAtUtc = now,
				UpdatedByUserId = scope.UserId,
			};
			database.UnitsOfMeasure.Add(unit);
			AddHistory(database, httpContext, scope, UnitEntity, unit.Id, "UnitImported", now,
				[new FieldChange("واحد سنجش", string.Empty, $"{Fa(unit.Code)} - {name}")]);
		}

		if (errors.Count > 0)
		{
			return UnitInvalid(errors.Take(20).ToList());
		}

		if (await TrySaveAsync(database, cancellationToken) is { } failure)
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
		Guid unitId, Guid attachmentId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		if (!await Units(database, scope).AnyAsync(x => x.Id == unitId, cancellationToken))
		{
			return NotFound();
		}

		var file = await UnitFiles(database, scope).AsNoTracking()
			.SingleOrDefaultAsync(x => x.Id == attachmentId && x.UnitOfMeasureId == unitId, cancellationToken);
		return file is null ? NotFound() : TypedResults.File(file.Content, "application/octet-stream", file.FileName);
	}

	private static async Task<IResult> UploadUnitAttachmentAsync(
		Guid unitId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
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

		await using var transaction = await SerializableAsync(database, cancellationToken);
		if (!await Units(database, scope).AnyAsync(x => x.Id == unitId, cancellationToken))
		{
			return NotFound();
		}

		var uploadId = request.UploadId is { } given && given != Guid.Empty ? given : (Guid?)null;
		if (uploadId is { } repeated
			&& await UnitFiles(database, scope).AnyAsync(x => x.Id == repeated && x.UnitOfMeasureId == unitId, cancellationToken))
		{
			return TypedResults.NoContent();
		}

		if (await UnitFiles(database, scope).CountAsync(x => x.UnitOfMeasureId == unitId, cancellationToken) >= MaxAttachments)
		{
			return Problem(StatusCodes.Status409Conflict, "storage_attachment_limit", "تعداد پیوست‌های این واحد به حد مجاز رسیده است.");
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		var attachment = new UnitOfMeasureAttachment
		{
			TenantId = scope.TenantId,
			CompanyId = scope.CompanyId,
			UnitOfMeasureId = unitId,
			FileName = fileName,
			Size = content.Length,
			Content = content,
			CreatedAtUtc = now,
			CreatedByUserId = scope.UserId,
		};
		if (uploadId is { } chosen)
		{
			attachment.SetId(chosen);
		}

		database.UnitOfMeasureAttachments.Add(attachment);
		AddHistory(database, httpContext, scope, UnitEntity, unitId, "UnitAttachmentAdded", now,
			[new FieldChange("پیوست‌ها", string.Empty, fileName)]);
		if (await TrySaveAsync(database, cancellationToken) is { } failure)
		{
			return failure;
		}

		if (transaction is not null)
		{
			await transaction.CommitAsync(cancellationToken);
		}

		return TypedResults.NoContent();
	}

	private static async Task<IResult> DeleteUnitAttachmentAsync(
		Guid unitId, Guid attachmentId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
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

		if (!await Units(database, scope).AnyAsync(x => x.Id == unitId, cancellationToken))
		{
			return NotFound();
		}

		var file = await UnitFiles(database, scope)
			.SingleOrDefaultAsync(x => x.Id == attachmentId && x.UnitOfMeasureId == unitId, cancellationToken);
		if (file is null)
		{
			return NotFound();
		}

		database.UnitOfMeasureAttachments.Remove(file);
		AddHistory(database, httpContext, scope, UnitEntity, unitId, "UnitAttachmentRemoved",
			timeProvider.GetUtcNow().UtcDateTime, [new FieldChange("پیوست‌ها", file.FileName, string.Empty)]);
		return await TrySaveAsync(database, cancellationToken) ?? TypedResults.NoContent();
	}
}

public sealed record SaveUnitRequest(
	Guid PeriodId, string? RowVersion, string? Name, string? ShortName, string? Dimension, string? Status = null,
	string? StatusReason = null, List<NoteInput>? Notes = null, List<MessageInput>? Messages = null);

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
