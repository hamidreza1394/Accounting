using System.Data;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Domain;
using Infrastructure.Access;
using Infrastructure.Inventory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>
/// Storage centers, regions and warehouses of the current company. Company and tenant come
/// only from the server-verified work context; the module gate enforces licence, activation, permission, anti-forgery
/// and the read-only state of a closed fiscal period. Regions are maintained with the center permissions; warehouses have their own.
/// </summary>
public static partial class StorageCenterEndpoints
{
	public const string ViewPermission = "inventory.storage-centers.view";
	public const string CreatePermission = "inventory.storage-centers.create";
	public const string EditPermission = "inventory.storage-centers.edit";
	public const string DeactivatePermission = "inventory.storage-centers.deactivate";
	public const string DeletePermission = "inventory.storage-centers.delete";

	private const string CenterEntity = "StorageCenter";
	private const int DefaultCodeLength = 2;
	private const int MaxRegionDepth = 8;
	private const int HistoryLimit = 200;
	private const int MaxAttachmentBytes = 5 * 1024 * 1024;
	// Base64 in JSON is a third larger than the file; a file just over the limit still gets its own message.
	private const int MaxAttachmentRequestBytes = 8 * 1024 * 1024;
	private const int MaxAttachments = 20;
	private const int MaxNotes = 50;
	private const int MaxMessages = 500;

	private static readonly JsonSerializerOptions HistoryJson = new(JsonSerializerDefaults.Web)
	{
		Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
	};

	private const string Sensitive = Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy;

	public static RouteGroupBuilder MapStorageCenterEndpoints(this RouteGroupBuilder api)
	{
		var centers = api.MapGroup("/inventory/storage-centers");
		centers.AddEndpointFilter(new Infrastructure.FiscalPeriods.FiscalPeriodProblemFilter());
		Read(centers.MapGet("", ListAsync));
		Read(centers.MapGet("/options", OptionsAsync));
		Read(centers.MapGet("/{centerId:guid}", GetAsync));
		Read(centers.MapGet("/{centerId:guid}/history", HistoryAsync));
		Write(centers.MapPost("", CreateAsync), CreatePermission);
		Read(centers.MapGet("/import-template", CenterImportTemplate));
		Write(centers.MapPost("/import", ImportCentersAsync), CreatePermission, Sensitive);
		Write(centers.MapPost("/{centerId:guid}/status", ChangeStatusAsync), DeactivatePermission);
		Write(centers.MapPut("/{centerId:guid}", UpdateAsync), EditPermission);
		Write(centers.MapPost("/{centerId:guid}/delete", DeleteAsync), DeletePermission, Sensitive);

		Read(centers.MapGet("/{centerId:guid}/attachments/{attachmentId:guid}", DownloadAttachmentAsync));
		// The attachment belongs to the center, not to a period, and repeating an upload writes nothing: the handler
		// answers a repeated upload id itself and refuses a new one while the period is closed.
		Write(centers.MapPost("/{centerId:guid}/attachments", UploadAttachmentAsync)
			.WithMetadata(new RequestSizeLimitAttribute(MaxAttachmentRequestBytes)), EditPermission, Sensitive, periodIndependent: true);
		Write(centers.MapPost("/{centerId:guid}/attachments/{attachmentId:guid}/delete", DeleteAttachmentAsync), EditPermission);

		var regions = api.MapGroup("/inventory/regions");
		regions.AddEndpointFilter(new Infrastructure.FiscalPeriods.FiscalPeriodProblemFilter());
		Write(regions.MapPost("", CreateRegionAsync), CreatePermission);
		Write(regions.MapPut("/{regionId:guid}", UpdateRegionAsync), EditPermission);
		Write(regions.MapPost("/{regionId:guid}/delete", DeleteRegionAsync), DeletePermission);

		MapWarehouseEndpoints(api);
		MapUnitEndpoints(api);
		return api;

		static void Read(RouteHandlerBuilder route) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, ViewPermission, CompanyModuleAccessIntent.Read,
				alternativeReadPermissions: [CreatePermission, EditPermission, DeactivatePermission, DeletePermission])
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy);

		// Bulk status changes and multi-file saves are ordinary work; only deleting and uploading stay on the narrow budget.
		static void Write(RouteHandlerBuilder route, string permission, string policy = Infrastructure.Security.RateLimitingPolicies.ApiPolicy, bool periodIndependent = false) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, permission, CompanyModuleAccessIntent.Write, periodIndependent: periodIndependent)
			.RequireRateLimiting(policy);
	}

	private sealed record Scope(Guid TenantId, Guid CompanyId, Guid PeriodId, Guid UserId, bool AllowsWrites);

	private static Scope? Verified(HttpContext httpContext)
	{
		var verified = CompanyModuleEndpointFilter.GetVerifiedContext(httpContext);
		return verified.TenantId is { } tenantId && verified.FiscalPeriodId is { } periodId
			? new Scope(tenantId, verified.CompanyId, periodId, verified.UserId, verified.AllowsWrites)
			: null;
	}

	private static IQueryable<StorageCenter> Centers(Data.DatabaseContext database, Scope scope) =>
		database.StorageCenters.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);

	private static IQueryable<Warehouse> Warehouses(Data.DatabaseContext database, Scope scope) =>
		database.Warehouses.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);

	private static IQueryable<InventoryRegion> Regions(Data.DatabaseContext database, Scope scope) =>
		database.InventoryRegions.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);

	/// <summary>
	/// Once a center (or warehouse) exists, its code length is fixed for the company; before that the settings of the
	/// current fiscal period, or of the latest earlier one, decide.
	/// </summary>
	private static async Task<(int Length, bool Locked)> CodeLengthAsync(
		Data.DatabaseContext database, Scope scope, bool warehouse, CancellationToken cancellationToken)
	{
		var existing = warehouse
			? await Warehouses(database, scope).Select(x => x.Code).FirstOrDefaultAsync(cancellationToken)
			: await Centers(database, scope).Select(x => x.Code).FirstOrDefaultAsync(cancellationToken);
		if (existing is not null)
		{
			return (existing.Length, true);
		}

		var start = await database.FiscalPeriods.AsNoTracking()
			.Where(x => x.Id == scope.PeriodId && x.CompanyId == scope.CompanyId)
			.Select(x => x.StartDate)
			.SingleAsync(cancellationToken);
		var settings = await (
				from row in database.InventoryCodingSettings.AsNoTracking()
				join period in database.FiscalPeriods.AsNoTracking() on row.FiscalPeriodId equals period.Id
				where row.CompanyId == scope.CompanyId && row.TenantId == scope.TenantId && period.StartDate <= start
				orderby period.StartDate descending, period.EndDate descending
				select new { row.WarehouseCodeLength, row.StorageCenterCodeLength })
			.FirstOrDefaultAsync(cancellationToken);
		var length = warehouse ? settings?.WarehouseCodeLength : settings?.StorageCenterCodeLength;
		return (length ?? DefaultCodeLength, false);
	}

	private static async Task<IResult> ListAsync(
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var centers = await Centers(database, scope).AsNoTracking().OrderBy(x => x.Code).ToListAsync(cancellationToken);
		var linked = await Warehouses(database, scope).AsNoTracking()
			.Where(x => x.StorageCenterId != null)
			.GroupBy(x => x.StorageCenterId!.Value)
			.Select(x => new { CenterId = x.Key, Count = x.Count() })
			.ToDictionaryAsync(x => x.CenterId, x => x.Count, cancellationToken);
		var defaultDocks = await database.StorageCenterDocks.AsNoTracking()
			.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && x.IsDefault)
			.Select(x => new { x.CenterId, x.Name })
			.ToListAsync(cancellationToken);
		var docks = defaultDocks.GroupBy(x => x.CenterId).ToDictionary(x => x.Key, x => x.First().Name);
		return TypedResults.Ok(new StorageCenterListResponse(
			scope.PeriodId,
			scope.AllowsWrites,
			centers.Select(x => new StorageCenterRow(
				x.Id, x.Code, x.Name, StatusName(x.Status), x.RegionId, x.KeeperName, x.Phone,
				linked.GetValueOrDefault(x.Id), x.UpdatedAtUtc, x.StatusReason,
				docks.GetValueOrDefault(x.Id, string.Empty), Convert.ToBase64String(x.RowVersion), x.Address)).ToList(),
			await RegionRowsAsync(database, scope, cancellationToken)));
	}

	private static async Task<IResult> OptionsAsync(
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (centerLength, centerLocked) = await CodeLengthAsync(database, scope, warehouse: false, cancellationToken);
		var (warehouseLength, _) = await CodeLengthAsync(database, scope, warehouse: true, cancellationToken);
		var centers = await Centers(database, scope).AsNoTracking().OrderBy(x => x.Code)
			.Select(x => new CenterRef(x.Id, x.Code, x.Name, x.TafsiliCode, x.TafsiliTitle)).ToListAsync(cancellationToken);
		var warehouses = await Warehouses(database, scope).AsNoTracking().OrderBy(x => x.Code).ToListAsync(cancellationToken);
		return TypedResults.Ok(new StorageCenterOptionsResponse(
			scope.PeriodId,
			scope.AllowsWrites,
			centerLength,
			centerLocked,
			StorageCenterRules.NextCode(centers.Select(x => x.Code).ToHashSet(), centerLength),
			warehouseLength,
			StorageCenterRules.NextCode(warehouses.Select(x => x.Code).ToHashSet(), warehouseLength),
			await RegionRowsAsync(database, scope, cancellationToken),
			warehouses.Select(x => new WarehouseRow(x.Id, x.Code, x.Name, x.StorageCenterId, Convert.ToBase64String(x.RowVersion))).ToList(),
			centers));
	}

	private static async Task<IResult> GetAsync(
		Guid centerId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] IStorageUsageRegistry usage,
		CancellationToken cancellationToken) =>
		Verified(httpContext) is { } scope
			? await DetailAsync(database, usage, scope, centerId, cancellationToken)
			: ContextRequired();

	private static async Task<IResult> DetailAsync(
		Data.DatabaseContext database, IStorageUsageRegistry usage, Scope scope, Guid centerId, CancellationToken cancellationToken)
	{
		var center = await Centers(database, scope).AsNoTracking()
			.Include(x => x.Docks).ThenInclude(x => x.Warehouses)
			.Include(x => x.Notes)
			.Include(x => x.Messages)
			.AsSplitQuery()
			.SingleOrDefaultAsync(x => x.Id == centerId, cancellationToken);
		if (center is null)
		{
			return NotFound();
		}

		var warehouseIds = await Warehouses(database, scope).Where(x => x.StorageCenterId == centerId)
			.OrderBy(x => x.Code).Select(x => x.Id).ToListAsync(cancellationToken);
		var used = await usage.GetUsedWarehousesAsync(scope.TenantId, scope.CompanyId, warehouseIds, cancellationToken);
		// The file bytes are never loaded with the record.
		var attachments = await Attachments(database, scope).AsNoTracking().Where(x => x.CenterId == centerId)
			.OrderBy(x => x.CreatedAtUtc).Select(x => new AttachmentRow(x.Id, x.FileName, x.Size)).ToListAsync(cancellationToken);
		var names = await UserNamesAsync(database,
			center.Notes.Select(x => x.CreatedByUserId).Concat(center.Messages.Select(x => x.CreatedByUserId)), cancellationToken);
		return TypedResults.Ok(new StorageCenterDetail(
			scope.PeriodId,
			scope.AllowsWrites,
			center.Id,
			Convert.ToBase64String(center.RowVersion),
			center.Code,
			CodeLocked: warehouseIds.Count > 0,
			center.Name,
			StatusName(center.Status),
			center.StatusReason,
			center.RegionId,
			center.KeeperName,
			center.Phone,
			center.PostalCode,
			center.Address,
			center.TafsiliCode,
			center.TafsiliTitle,
			center.TafsiliSecondTitle,
			center.TafsiliClassification,
			center.TafsiliParentCode,
			center.TafsiliCurrency,
			warehouseIds,
			used.ToList(),
			center.Docks.OrderBy(x => x.Ordering).ThenBy(x => x.Name)
				.Select(x => new DockRow(x.Id, x.Name, x.IsActive, x.IsDefault)).ToList(),
			center.Docks.OrderBy(x => x.Ordering)
				.SelectMany(dock => dock.Warehouses.Select(x => new DockPairRow(x.WarehouseId, dock.Name))).ToList(),
			center.Notes.OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.Ordering)
				.Select(x => new NoteRow(x.Id, x.Title, x.Text, x.IsPinned, names.GetValueOrDefault(x.CreatedByUserId, string.Empty), x.CreatedAtUtc))
				.ToList(),
			center.Messages.OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.Ordering)
				.Select(x => new MessageRow(x.Id, x.Text, names.GetValueOrDefault(x.CreatedByUserId, string.Empty), x.CreatedAtUtc))
				.ToList(),
			attachments,
			center.CreatedAtUtc,
			center.UpdatedAtUtc));
	}

	private static async Task<IResult> HistoryAsync(
		Guid centerId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		if (!await Centers(database, scope).AnyAsync(x => x.Id == centerId, cancellationToken))
		{
			return NotFound();
		}

		return TypedResults.Ok(await HistoryEntriesAsync(database, scope, CenterEntity, centerId, cancellationToken));
	}

	private static async Task<List<HistoryEntry>> HistoryEntriesAsync(
		Data.DatabaseContext database, Scope scope, string entity, Guid id, CancellationToken cancellationToken)
	{
		var entityId = id.ToString();
		var events = await database.SecurityAuditEvents.AsNoTracking()
			.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId
				&& x.EntityType == entity && x.EntityId == entityId)
			.OrderByDescending(x => x.OccurredAtUtc)
			.Take(HistoryLimit)
			.ToListAsync(cancellationToken);
		var names = await UserNamesAsync(database, events.Where(x => x.UserId != null).Select(x => x.UserId!.Value), cancellationToken);

		return events.Select(x => new HistoryEntry(
			x.OccurredAtUtc,
			x.UserId is { } userId ? names.GetValueOrDefault(userId, string.Empty) : string.Empty,
			x.EventType,
			x.DetailsJson is null
				? []
				: JsonSerializer.Deserialize<HistoryDetails>(x.DetailsJson, HistoryJson)?.Changes ?? [])).ToList();
	}

	private static Task<IResult> CreateAsync(
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] IStorageUsageRegistry usage,
		[FromServices] TimeProvider timeProvider,
		[FromServices] Infrastructure.Tenancy.CompanyAccessService companyAccess,
		CancellationToken cancellationToken) =>
		SaveAsync(httpContext, database, usage, timeProvider, companyAccess, centerId: null, cancellationToken);

	private static Task<IResult> UpdateAsync(
		Guid centerId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] IStorageUsageRegistry usage,
		[FromServices] TimeProvider timeProvider,
		[FromServices] Infrastructure.Tenancy.CompanyAccessService companyAccess,
		CancellationToken cancellationToken) =>
		SaveAsync(httpContext, database, usage, timeProvider, companyAccess, centerId, cancellationToken);

	private static async Task<IResult> SaveAsync(
		HttpContext httpContext,
		Data.DatabaseContext database,
		IStorageUsageRegistry usage,
		TimeProvider timeProvider,
		Infrastructure.Tenancy.CompanyAccessService companyAccess,
		Guid? centerId,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<SaveStorageCenterRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		if (request.PeriodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		var create = centerId is null;
		StorageCenter? center = null;
		if (!create)
		{
			center = await Centers(database, scope)
				.Include(x => x.Docks).ThenInclude(x => x.Warehouses)
				.Include(x => x.Notes)
				.Include(x => x.Messages)
				.AsSplitQuery()
				.SingleOrDefaultAsync(x => x.Id == centerId, cancellationToken);
			if (center is null)
			{
				return NotFound();
			}

			if (!TryDecode(request.RowVersion, out var version) || !version.SequenceEqual(center.RowVersion))
			{
				return Conflict();
			}
		}

		var linked = center is null
			? []
			: await Warehouses(database, scope).Where(x => x.StorageCenterId == center.Id).ToListAsync(cancellationToken);
		// A new code must not be written with a length that the settings are changing at the same moment.
		await using var transaction = create ? await SerializableAsync(database, scope, cancellationToken) : null;
		if (create)
		{
			await LockNewCodeAsync(database, scope.CompanyId, "center", cancellationToken);
		}

		var (codeLength, _) = await CodeLengthAsync(database, scope, warehouse: false, cancellationToken);

		var errors = new List<string>();
		var name = StorageCenterRules.Clean(request.Name);
		var nameKey = StorageCenterRules.NameKey(request.Name);
		if (name.Length is 0 or > StorageCenterRules.MaxName)
		{
			errors.Add("عنوان مرکز را وارد کنید (حداکثر ۲۰۰ نویسه).");
		}

		var code = InventoryCodingRules.NormalizeCode(request.Code);
		if (create && code.Length == 0)
		{
			var codes = await Centers(database, scope).Select(x => x.Code).ToListAsync(cancellationToken);
			code = StorageCenterRules.NextCode(codes.ToHashSet(), codeLength) ?? string.Empty;
			if (code.Length == 0)
			{
				errors.Add("کد آزادی با این طول باقی نمانده است.");
			}
		}

		if (code.Length > 0 && !StorageCenterRules.IsCode(code, codeLength))
		{
			errors.Add($"کد باید دقیقاً {Fa(codeLength)} رقم و غیر صفر باشد.");
		}
		else if (code.Length == 0 && !create)
		{
			errors.Add("کد مرکز را وارد کنید.");
		}

		var keeper = StorageCenterRules.Clean(request.KeeperName);
		var phone = StorageCenterRules.Digits(request.Phone);
		var postal = StorageCenterRules.Digits(request.PostalCode);
		var address = StorageCenterRules.Clean(request.Address);
		var tafsiliCode = StorageCenterRules.Digits(request.TafsiliCode);
		var tafsiliTitle = StorageCenterRules.Clean(request.TafsiliTitle);
		if (keeper.Length > StorageCenterRules.MaxName)
		{
			errors.Add("نام انباردار طولانی است.");
		}

		if (request.RegionId is null)
		{
			errors.Add("بخش را انتخاب کنید.");
		}

		if (phone.Length == 0)
		{
			errors.Add("تلفن را وارد کنید.");
		}
		else if (!StorageCenterRules.IsPhone(phone))
		{
			errors.Add("تلفن معتبر نیست؛ مانند ۰۳۱-۳۵۷۲۰۰۰۰ وارد کنید.");
		}

		if (!StorageCenterRules.IsPostalCode(postal))
		{
			errors.Add("کد پستی باید ۱۰ رقم باشد.");
		}

		if (address.Length == 0)
		{
			errors.Add("نشانی را وارد کنید.");
		}
		else if (address.Length > StorageCenterRules.MaxAddress)
		{
			errors.Add("نشانی حداکثر ۱۰۰۰ نویسه است.");
		}

		if (tafsiliCode.Length > 20 || !tafsiliCode.All(char.IsAsciiDigit) || tafsiliTitle.Length > StorageCenterRules.MaxName)
		{
			errors.Add("کد تفصیلی باید حداکثر ۲۰ رقم و عنوان آن حداکثر ۲۰۰ نویسه باشد.");
		}

		var secondTitle = StorageCenterRules.Clean(request.TafsiliSecondTitle);
		var classification = StorageCenterRules.Clean(request.TafsiliClassification);
		var parentCode = StorageCenterRules.Digits(request.TafsiliParentCode);
		var currency = request.TafsiliCurrency ?? string.Empty;
		if (secondTitle.Length > StorageCenterRules.MaxName || classification.Length > 20
			|| parentCode.Length > 20 || !parentCode.All(char.IsAsciiDigit) || currency is not ("" or "irr" or "usd" or "eur"))
		{
			errors.Add("اطلاعات تفصیلی معتبر نیست.");
		}

		var currentStatus = center?.Status ?? StorageCenterStatus.Active;
		var status = request.Status is null ? currentStatus : ParseStatus(request.Status);
		var reason = StorageCenterRules.Clean(request.StatusReason);
		if (status is null)
		{
			errors.Add("وضعیت معتبر نیست.");
		}
		else if (status == StorageCenterStatus.Active)
		{
			reason = string.Empty;
		}
		else if (reason.Length > StorageCenterRules.MaxReason || reason.Length == 0)
		{
			errors.Add("دلیل تغییر وضعیت را بنویسید (حداکثر ۵۰۰ نویسه).");
		}

		var notes = ValidateNotes(request.Notes, center, errors);
		var messages = (request.Messages ?? []).Select(x => (x?.Text ?? string.Empty).Trim()).ToList();
		if (messages.Any(x => x.Length is 0 or > 1000) || (center?.Messages.Count ?? 0) + messages.Count > MaxMessages)
		{
			errors.Add("هر پیام باید متن داشته باشد (حداکثر ۱۰۰۰ نویسه) و تعداد پیام‌ها محدود است.");
		}

		if (request.RegionId is { } regionId && !await Regions(database, scope).AnyAsync(x => x.Id == regionId, cancellationToken))
		{
			errors.Add("بخش انتخاب‌شده پیدا نشد.");
		}

		var docks = ValidateDocks(request.Docks, center, errors);
		var warehouseIds = (request.WarehouseIds ?? []).Distinct().ToList();
		if (warehouseIds.Count > StorageCenterRules.MaxWarehouses)
		{
			errors.Add("تعداد انبارهای یک مرکز بیش از حد مجاز است.");
		}

		var pairs = (request.DockPairs ?? []).Where(x => x is not null)
			.Select(x => new DockPairInput(x.WarehouseId, StorageCenterRules.Clean(x.DockName))).Distinct().ToList();
		if (pairs.Count > StorageCenterRules.MaxDocks * 4
			|| pairs.Any(x => !warehouseIds.Contains(x.WarehouseId) || docks.All(dock => dock.Name != x.DockName)))
		{
			errors.Add("اتصال جایگاه و انبار فقط میان انبارها و جایگاه‌های همین مرکز است.");
		}

		if (errors.Count > 0)
		{
			return Invalid(errors);
		}

		// Changing the status or its reason needs its own permission, separate from editing.
		if ((status != currentStatus || reason != (center?.StatusReason ?? string.Empty))
			&& !await companyAccess.HasPermissionAsync(scope.UserId, scope.CompanyId, DeactivatePermission, cancellationToken))
		{
			return Problem(StatusCodes.Status403Forbidden, "storage_deactivate_forbidden", "شما مجوز تغییر وضعیت مرکز را ندارید.");
		}

		var selected = await Warehouses(database, scope).Where(x => warehouseIds.Contains(x.Id)).ToListAsync(cancellationToken);
		if (selected.Count != warehouseIds.Count)
		{
			return Invalid(["انبار انتخاب‌شده پیدا نشد."]);
		}

		// One warehouse belongs to at most one center.
		if (selected.Any(x => x.StorageCenterId is { } other && other != center?.Id))
		{
			return Problem(StatusCodes.Status409Conflict, "storage_warehouse_taken",
				"یکی از انبارهای انتخاب‌شده به مرکز دیگری متصل است.");
		}

		if (status == StorageCenterStatus.Inactive && status != currentStatus
			&& (await usage.GetUsedWarehousesAsync(scope.TenantId, scope.CompanyId, warehouseIds, cancellationToken)).Count > 0)
		{
			return Problem(StatusCodes.Status409Conflict, "storage_center_has_stock", "مرکز موجودی یا سند دارد و غیرفعال نمی‌شود.");
		}

		var removed = linked.Where(x => !warehouseIds.Contains(x.Id)).ToList();
		var used = await usage.GetUsedWarehousesAsync(scope.TenantId, scope.CompanyId, removed.Select(x => x.Id).ToList(), cancellationToken);
		if (used.Count > 0)
		{
			return Problem(StatusCodes.Status409Conflict, "storage_warehouse_in_use",
				"انباری که موجودی یا سند دارد از مرکز جدا نمی‌شود.");
		}

		if (center is not null && linked.Count > 0 && center.Code != code)
		{
			return Problem(StatusCodes.Status409Conflict, "storage_code_locked",
				"مرکز به انبار متصل است و کد آن قابل تغییر نیست.");
		}

		if (await Centers(database, scope).AnyAsync(x => x.Id != centerId && x.Code == code, cancellationToken))
		{
			return Problem(StatusCodes.Status409Conflict, "storage_duplicate_code", "مرکز دیگری همین کد را دارد.");
		}

		if (await Centers(database, scope).AnyAsync(x => x.Id != centerId && x.NormalizedName == nameKey, cancellationToken))
		{
			return Problem(StatusCodes.Status409Conflict, "storage_duplicate_name", "مرکز دیگری همین عنوان را دارد.");
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		var before = center is null ? [] : await SnapshotAsync(database, scope, center, linked, cancellationToken);
		// Read before the form is applied: unlinking while renaming records the old name.
		var previousLabel = center is null ? string.Empty : $"{center.Code} - {center.Name}";
		if (center is null)
		{
			center = new StorageCenter
			{
				TenantId = scope.TenantId,
				CompanyId = scope.CompanyId,
				CreatedAtUtc = now,
				CreatedByUserId = scope.UserId,
			};
			database.StorageCenters.Add(center);
		}

		center.Code = code;
		center.Name = name;
		center.NormalizedName = nameKey;
		center.RegionId = request.RegionId;
		center.KeeperName = keeper;
		center.Phone = phone;
		center.PostalCode = postal;
		center.Address = address;
		center.TafsiliCode = tafsiliCode;
		center.TafsiliTitle = tafsiliTitle;
		center.TafsiliSecondTitle = secondTitle;
		center.TafsiliClassification = classification;
		center.TafsiliParentCode = parentCode;
		center.TafsiliCurrency = currency;
		center.Status = status!.Value;
		center.StatusReason = reason;
		center.UpdatedAtUtc = now;
		center.UpdatedByUserId = scope.UserId;
		if (!create)
		{
			// Always write the root row, so its rowversion is checked even when only docks or warehouses changed.
			database.Entry(center).Property(x => x.UpdatedAtUtc).IsModified = true;
		}

		ApplyDocks(database, center, docks);
		ApplyDockPairs(database, center, pairs);
		ApplyNotes(database, center, notes, scope.UserId, now);
		var messageOrder = center.Messages.Count;
		foreach (var message in messages)
		{
			var row = new StorageCenterMessage
			{
				TenantId = scope.TenantId,
				CompanyId = scope.CompanyId,
				CenterId = center.Id,
				Text = message,
				Ordering = ++messageOrder,
				CreatedAtUtc = now,
				CreatedByUserId = scope.UserId,
			};
			database.StorageCenterMessages.Add(row);
		}

		foreach (var warehouse in removed)
		{
			warehouse.StorageCenterId = null;
			RecordLink(warehouse, previousLabel, string.Empty);
		}

		foreach (var warehouse in selected.Where(x => x.StorageCenterId != center.Id))
		{
			warehouse.StorageCenterId = center.Id;
			RecordLink(warehouse, string.Empty, $"{center.Code} - {center.Name}");
		}

		// A link made from the centre side is part of the warehouse's own history too.
		void RecordLink(Warehouse warehouse, string oldCenter, string newCenter)
		{
			warehouse.UpdatedAtUtc = now;
			warehouse.UpdatedByUserId = scope.UserId;
			AddHistory(database, httpContext, scope, WarehouseEntity, warehouse.Id, "WarehouseUpdated", now,
				[new FieldChange("مرکز نگهداری", oldCenter, newCenter)]);
		}

		var after = await SnapshotAsync(database, scope, center, selected, cancellationToken);
		AddHistory(database, httpContext, scope, center.Id, create ? "StorageCenterCreated" : "StorageCenterUpdated", now,
			Differences(before, after));

		if (await TrySaveAsync(database, cancellationToken) is { } failure)
		{
			return failure;
		}

		if (transaction is not null)
		{
			await transaction.CommitAsync(cancellationToken);
		}

		database.ChangeTracker.Clear();
		return await DetailAsync(database, usage, scope, center.Id, cancellationToken);
	}

	private static List<DockInput> ValidateDocks(List<DockInput>? input, StorageCenter? center, List<string> errors)
	{
		var docks = (input ?? []).Where(x => x is not null).Select(x => x with { Name = StorageCenterRules.Clean(x?.Name) }).ToList();
		if (docks.Count > StorageCenterRules.MaxDocks)
		{
			errors.Add("تعداد جایگاه‌ها بیش از حد مجاز است.");
		}
		else if (docks.Any(x => x.Name!.Length is 0 or > StorageCenterRules.MaxRegionName))
		{
			errors.Add("عنوان هر جایگاه را وارد کنید (حداکثر ۱۰۰ نویسه).");
		}
		else if (docks.Select(x => StorageCenterRules.NameKey(x.Name)).Distinct().Count() != docks.Count)
		{
			errors.Add("عنوان جایگاه‌ها نباید تکراری باشد.");
		}

		if (docks.Count(x => x.IsDefault) > 1 || docks.Any(x => x.IsDefault && !x.IsActive))
		{
			errors.Add("فقط یک جایگاه فعال می‌تواند پیش‌فرض باشد.");
		}

		var known = center?.Docks.Select(x => x.Id).ToHashSet() ?? [];
		var sent = docks.Where(x => x.Id is not null).Select(x => x.Id!.Value).ToList();
		if (sent.Distinct().Count() != sent.Count || sent.Any(x => !known.Contains(x)))
		{
			errors.Add("جایگاه ارسال‌شده معتبر نیست؛ اطلاعات را دوباره بارگذاری کنید.");
		}

		return docks;
	}

	private static void ApplyDocks(Data.DatabaseContext database, StorageCenter center, List<DockInput> docks)
	{
		var kept = docks.Where(x => x.Id is not null).Select(x => x.Id!.Value).ToHashSet();
		foreach (var dock in center.Docks.Where(x => !kept.Contains(x.Id)).ToList())
		{
			center.Docks.Remove(dock);
			database.StorageCenterDocks.Remove(dock);
		}

		var order = 0;
		foreach (var input in docks)
		{
			var dock = center.Docks.SingleOrDefault(x => x.Id == input.Id);
			if (dock is null)
			{
				dock = new StorageCenterDock { TenantId = center.TenantId, CompanyId = center.CompanyId, CenterId = center.Id };
				database.StorageCenterDocks.Add(dock);
				if (!center.Docks.Contains(dock))
				{
					center.Docks.Add(dock);
				}
			}

			dock.Name = input.Name!;
			dock.IsActive = input.IsActive;
			dock.IsDefault = input.IsDefault;
			dock.Ordering = ++order;
		}
	}

	private static async Task<IResult> ChangeStatusAsync(
		Guid centerId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] IStorageUsageRegistry usage,
		[FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken)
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

		var status = ParseStatus(request.Status);
		var reason = StorageCenterRules.Clean(request.Reason);
		if (status is not { } target)
		{
			return Invalid(["وضعیت معتبر نیست."]);
		}

		if (reason.Length > StorageCenterRules.MaxReason || (reason.Length == 0 && target != StorageCenterStatus.Active))
		{
			return Invalid(["دلیل تغییر وضعیت را بنویسید (حداکثر ۵۰۰ نویسه)."]);
		}

		var center = await Centers(database, scope).SingleOrDefaultAsync(x => x.Id == centerId, cancellationToken);
		if (center is null)
		{
			return NotFound();
		}

		if (!TryDecode(request.RowVersion, out var version) || !version.SequenceEqual(center.RowVersion))
		{
			return Conflict();
		}

		if (center.Status == target)
		{
			return Invalid(["مرکز همین وضعیت را دارد."]);
		}

		if (target == StorageCenterStatus.Inactive)
		{
			var warehouseIds = await Warehouses(database, scope).Where(x => x.StorageCenterId == centerId)
				.Select(x => x.Id).ToListAsync(cancellationToken);
			if ((await usage.GetUsedWarehousesAsync(scope.TenantId, scope.CompanyId, warehouseIds, cancellationToken)).Count > 0)
			{
				return Problem(StatusCodes.Status409Conflict, "storage_center_has_stock",
					"مرکز موجودی یا سند دارد و غیرفعال نمی‌شود.");
			}
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		var changes = new List<FieldChange> { new("وضعیت", StatusTitle(center.Status), StatusTitle(target)) };
		var newReason = target == StorageCenterStatus.Active ? string.Empty : reason;
		if (center.StatusReason != newReason)
		{
			changes.Add(new FieldChange("دلیل وضعیت", center.StatusReason, newReason));
		}

		center.Status = target;
		center.StatusReason = target == StorageCenterStatus.Active ? string.Empty : reason;
		center.UpdatedAtUtc = now;
		center.UpdatedByUserId = scope.UserId;
		AddHistory(database, httpContext, scope, center.Id, "StorageCenterStatusChanged", now, changes);
		if (await TrySaveAsync(database, cancellationToken) is { } failure)
		{
			return failure;
		}

		return await DetailAsync(database, usage, scope, center.Id, cancellationToken);
	}

	private static async Task<IResult> DeleteAsync(
		Guid centerId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken)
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

		// A file, note or warehouse added between the checks below and the delete would be erased with the center.
		await using var transaction = await SerializableAsync(database, scope, cancellationToken);
		var center = await Centers(database, scope).Include(x => x.Docks).SingleOrDefaultAsync(x => x.Id == centerId, cancellationToken);
		if (center is null)
		{
			return NotFound();
		}

		if (!TryDecode(request.RowVersion, out var version) || !version.SequenceEqual(center.RowVersion))
		{
			return Conflict();
		}

		// Stock and documents belong to warehouses, so a center without a warehouse has neither.
		var blockers = new List<string>();
		if (await Warehouses(database, scope).AnyAsync(x => x.StorageCenterId == centerId, cancellationToken))
		{
			blockers.Add("انبار متصل");
		}

		if (center.Docks.Count > 0)
		{
			blockers.Add("جایگاه");
		}

		if (center.TafsiliCode.Length > 0 || center.TafsiliTitle.Length > 0)
		{
			blockers.Add("تفصیلی");
		}

		// Notes, messages and files are the center's history; deleting the center would delete them with it.
		if (await Centers(database, scope).AnyAsync(x => x.Id == centerId && (x.Notes.Any() || x.Messages.Any()), cancellationToken)
			|| await Attachments(database, scope).AnyAsync(x => x.CenterId == centerId, cancellationToken))
		{
			blockers.Add("سابقه (یادداشت، گفتگو یا پیوست)");
		}

		if (blockers.Count > 0)
		{
			return Problem(StatusCodes.Status409Conflict, "storage_center_in_use",
				$"مرکز دارای {string.Join(" و ", blockers)} است و حذف نمی‌شود.");
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		AddHistory(database, httpContext, scope, center.Id, "StorageCenterDeleted", now,
			[new FieldChange("مرکز", $"{center.Code} - {center.Name}", string.Empty)]);
		database.StorageCenters.Remove(center);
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

	private static async Task<IResult> CreateRegionAsync(
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<SaveRegionRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		if (request.PeriodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		var name = StorageCenterRules.Clean(request.Name);
		if (name.Length is 0 or > StorageCenterRules.MaxRegionName)
		{
			return Invalid(["عنوان بخش را وارد کنید (حداکثر ۱۰۰ نویسه)."]);
		}

		// Serializable: two users must not add the same sibling name at the same time.
		await using var transaction = await SerializableAsync(database, scope, cancellationToken);
		var regions = await Regions(database, scope).ToListAsync(cancellationToken);
		var depth = 0;
		for (var parent = request.ParentId; parent is not null; depth++)
		{
			var node = regions.SingleOrDefault(x => x.Id == parent);
			if (node is null)
			{
				return Invalid(["بخش بالادست پیدا نشد."]);
			}

			parent = node.ParentId;
		}

		if (depth >= MaxRegionDepth)
		{
			return Invalid(["عمق درخت بخش‌ها بیش از حد مجاز است."]);
		}

		if (HasSibling(regions, request.ParentId, name, except: null))
		{
			return DuplicateRegion();
		}

		var region = new InventoryRegion { TenantId = scope.TenantId, CompanyId = scope.CompanyId, ParentId = request.ParentId, Name = name };
		if (ApplyRegionDetails(region, request) is { } detailError)
		{
			return detailError;
		}

		database.InventoryRegions.Add(region);
		Audit(database, httpContext, scope, "InventoryRegion", region.Id, "InventoryRegionCreated", timeProvider, name);
		if (await TrySaveAsync(database, cancellationToken) is { } failure)
		{
			return failure;
		}

		if (transaction is not null)
		{
			await transaction.CommitAsync(cancellationToken);
		}

		return TypedResults.Ok(RegionRowOf(region));
	}

	private static async Task<IResult> UpdateRegionAsync(
		Guid regionId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<SaveRegionRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		if (request.PeriodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		var name = StorageCenterRules.Clean(request.Name);
		if (name.Length is 0 or > StorageCenterRules.MaxRegionName)
		{
			return Invalid(["عنوان بخش را وارد کنید (حداکثر ۱۰۰ نویسه)."]);
		}

		await using var transaction = await SerializableAsync(database, scope, cancellationToken);
		var regions = await Regions(database, scope).ToListAsync(cancellationToken);
		var region = regions.SingleOrDefault(x => x.Id == regionId);
		if (region is null)
		{
			return NotFound();
		}

		if (!TryDecode(request.RowVersion, out var version) || !version.SequenceEqual(region.RowVersion))
		{
			return Conflict();
		}

		if (HasSibling(regions, region.ParentId, name, region.Id))
		{
			return DuplicateRegion();
		}

		if (ApplyRegionDetails(region, request) is { } detailError)
		{
			return detailError;
		}

		region.Name = name;
		Audit(database, httpContext, scope, "InventoryRegion", region.Id, "InventoryRegionUpdated", timeProvider, name);
		if (await TrySaveAsync(database, cancellationToken) is { } failure)
		{
			return failure;
		}

		if (transaction is not null)
		{
			await transaction.CommitAsync(cancellationToken);
		}

		return TypedResults.Ok(RegionRowOf(region));
	}

	private static async Task<IResult> DeleteRegionAsync(
		Guid regionId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken)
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

		var region = await Regions(database, scope).SingleOrDefaultAsync(x => x.Id == regionId, cancellationToken);
		if (region is null)
		{
			return NotFound();
		}

		if (!TryDecode(request.RowVersion, out var version) || !version.SequenceEqual(region.RowVersion))
		{
			return Conflict();
		}

		if (await Regions(database, scope).AnyAsync(x => x.ParentId == regionId, cancellationToken)
			|| await Centers(database, scope).AnyAsync(x => x.RegionId == regionId, cancellationToken))
		{
			return Problem(StatusCodes.Status409Conflict, "storage_region_in_use",
				"بخش دارای زیربخش یا مرکز نگهداری است و حذف نمی‌شود.");
		}

		Audit(database, httpContext, scope, "InventoryRegion", region.Id, "InventoryRegionDeleted", timeProvider, region.Name);
		database.InventoryRegions.Remove(region);
		return await TrySaveAsync(database, cancellationToken) ?? TypedResults.NoContent();
	}

	private static readonly string[] RegionTypeNames = ["country", "province", "county", "city"];

	private static RegionRow RegionRowOf(InventoryRegion x) => new(
		x.Id, x.ParentId, x.Name, RegionTypeNames[(int)x.Type - 1], x.Code, x.SecondName, x.Abbreviation, x.PhonePrefix,
		x.AssetCode, Convert.ToBase64String(x.RowVersion));

	/// <summary>Sets the attributes beside the name; returns a refusal when one is not acceptable.</summary>
	private static IResult? ApplyRegionDetails(InventoryRegion region, SaveRegionRequest request)
	{
		var type = Array.IndexOf(RegionTypeNames, request.Type);
		var code = StorageCenterRules.Digits(request.Code);
		var secondName = StorageCenterRules.Clean(request.SecondName);
		var abbreviation = StorageCenterRules.Clean(request.Abbreviation);
		var prefix = StorageCenterRules.Digits(request.PhonePrefix);
		var assetCode = StorageCenterRules.Digits(request.AssetCode);
		if (type < 0)
		{
			return Invalid(["نوع بخش را انتخاب کنید."]);
		}

		if (code.Length > 20 || secondName.Length > StorageCenterRules.MaxRegionName || abbreviation.Length > 20 || assetCode.Length > 50)
		{
			return Invalid(["یکی از مشخصات بخش بیش از حد طولانی است."]);
		}

		if (prefix.Length > 10 || !prefix.All(char.IsAsciiDigit))
		{
			return Invalid(["پیش‌شماره باید حداکثر ۱۰ رقم باشد."]);
		}

		region.Type = (InventoryRegionType)(type + 1);
		region.Code = code;
		region.SecondName = secondName;
		region.Abbreviation = abbreviation;
		region.PhonePrefix = prefix;
		region.AssetCode = assetCode;
		return null;
	}

	private static bool HasSibling(List<InventoryRegion> regions, Guid? parentId, string name, Guid? except) =>
		regions.Any(x => x.ParentId == parentId && x.Id != except
			&& StorageCenterRules.NameKey(x.Name) == StorageCenterRules.NameKey(name));

	private static async Task<List<RegionRow>> RegionRowsAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken) =>
		(await Regions(database, scope).AsNoTracking().OrderBy(x => x.InsertDateTime).ToListAsync(cancellationToken))
		.Select(RegionRowOf)
		.ToList();

	/// <summary>The fields the change history compares, as the user sees them.</summary>
	private static async Task<Dictionary<string, string>> SnapshotAsync(
		Data.DatabaseContext database, Scope scope, StorageCenter center, List<Warehouse> warehouses, CancellationToken cancellationToken)
	{
		var region = center.RegionId is { } regionId
			? await Regions(database, scope).Where(x => x.Id == regionId).Select(x => x.Name).SingleOrDefaultAsync(cancellationToken)
			: null;
		return new Dictionary<string, string>
		{
			["کد"] = center.Code,
			["عنوان"] = center.Name,
			["بخش"] = region ?? string.Empty,
			["انباردار"] = center.KeeperName,
			["تلفن"] = center.Phone,
			["کد پستی"] = center.PostalCode,
			["نشانی"] = center.Address,
			["کد تفصیلی"] = center.TafsiliCode,
			["عنوان تفصیلی"] = center.TafsiliTitle,
			["عنوان دوم تفصیلی"] = center.TafsiliSecondTitle,
			["طبقه‌بندی تفصیلی"] = center.TafsiliClassification,
			["تفصیلی پدر"] = center.TafsiliParentCode,
			["ارز پیش‌فرض"] = center.TafsiliCurrency,
			["وضعیت"] = center.Name.Length == 0 ? string.Empty : StatusTitle(center.Status),
			["دلیل وضعیت"] = center.StatusReason,
			["جایگاه–انبار"] = string.Join("، ", center.Docks.OrderBy(x => x.Ordering).SelectMany(dock => dock.Warehouses
				.Select(pair => dock.Name + " ← " + warehouses.FirstOrDefault(x => x.Id == pair.WarehouseId)?.Name))),
			["یادداشت‌ها"] = string.Join("، ", center.Notes.OrderBy(x => x.Ordering).Select(x => x.Title + (x.IsPinned ? " ★" : string.Empty))),
			["انبارها"] = string.Join("، ", warehouses.OrderBy(x => x.Code).Select(x => x.Name)),
			["جایگاه‌ها"] = string.Join("، ", center.Docks.OrderBy(x => x.Ordering)
				.Select(x => x.Name + (x.IsDefault ? " (پیش‌فرض)" : string.Empty) + (x.IsActive ? string.Empty : " (غیرفعال)"))),
		};
	}

	private static List<FieldChange> Differences(Dictionary<string, string> before, Dictionary<string, string> after) =>
		after.Select(x => new FieldChange(x.Key, before.GetValueOrDefault(x.Key, string.Empty), x.Value))
			.Where(x => x.Old != x.New)
			.ToList();

	/// <summary>The history of a center is its audit events. A large change is split so each fits the audit column.</summary>
	private static IQueryable<StorageCenterAttachment> Attachments(Data.DatabaseContext database, Scope scope) =>
		database.StorageCenterAttachments.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);

	private static StorageCenterStatus? ParseStatus(string? value) => value switch
	{
		"active" => StorageCenterStatus.Active,
		"suspended" => StorageCenterStatus.Suspended,
		"inactive" => StorageCenterStatus.Inactive,
		_ => null,
	};

	private static async Task<Dictionary<Guid, string>> UserNamesAsync(
		Data.DatabaseContext database, IEnumerable<Guid> userIds, CancellationToken cancellationToken)
	{
		var ids = userIds.Distinct().ToList();
		var users = await database.Users.AsNoTracking()
			.Where(x => ids.Contains(x.Id))
			.Select(x => new { x.Id, x.FirstName, x.LastName, x.Username })
			.ToListAsync(cancellationToken);
		return users.ToDictionary(x => x.Id,
			x => $"{x.FirstName} {x.LastName}".Trim() is { Length: > 0 } full ? full : x.Username ?? string.Empty);
	}

	private static List<NoteInput> ValidateNotes(List<NoteInput>? input, StorageCenter? center, List<string> errors)
	{
		var notes = (input ?? []).Where(x => x is not null)
			.Select(x => x with { Title = StorageCenterRules.Clean(x.Title), Text = (x.Text ?? string.Empty).Trim() }).ToList();
		var known = center?.Notes.Select(x => x.Id).ToHashSet() ?? [];
		var sent = notes.Where(x => x.Id is not null).Select(x => x.Id!.Value).ToList();
		if (notes.Count > MaxNotes || notes.Any(x => x.Title!.Length is 0 or > 200 || x.Text!.Length > 2000)
			|| sent.Distinct().Count() != sent.Count || sent.Any(x => !known.Contains(x)))
		{
			errors.Add("یادداشت‌ها معتبر نیستند؛ هر یادداشت عنوان دارد و متن آن حداکثر ۲۰۰۰ نویسه است.");
		}

		return notes;
	}

	private static void ApplyNotes(Data.DatabaseContext database, StorageCenter center, List<NoteInput> notes, Guid userId, DateTime now)
	{
		var kept = notes.Where(x => x.Id is not null).Select(x => x.Id!.Value).ToHashSet();
		foreach (var note in center.Notes.Where(x => !kept.Contains(x.Id)).ToList())
		{
			center.Notes.Remove(note);
			database.StorageCenterNotes.Remove(note);
		}

		var order = 0;
		foreach (var input in notes)
		{
			var note = center.Notes.SingleOrDefault(x => x.Id == input.Id);
			if (note is null)
			{
				note = new StorageCenterNote
				{
					TenantId = center.TenantId,
					CompanyId = center.CompanyId,
					CenterId = center.Id,
					CreatedAtUtc = now,
					CreatedByUserId = userId,
				};
				database.StorageCenterNotes.Add(note);
				if (!center.Notes.Contains(note))
				{
					center.Notes.Add(note);
				}
			}

			note.Title = input.Title!;
			note.Text = input.Text!;
			note.IsPinned = input.IsPinned;
			note.Ordering = ++order;
		}
	}

	private static void ApplyDockPairs(Data.DatabaseContext database, StorageCenter center, List<DockPairInput> pairs)
	{
		foreach (var dock in center.Docks)
		{
			var wanted = pairs.Where(x => x.DockName == dock.Name).Select(x => x.WarehouseId).ToHashSet();
			foreach (var pair in dock.Warehouses.Where(x => !wanted.Contains(x.WarehouseId)).ToList())
			{
				dock.Warehouses.Remove(pair);
				database.StorageCenterDockWarehouses.Remove(pair);
			}

			foreach (var warehouseId in wanted.Where(id => dock.Warehouses.All(x => x.WarehouseId != id)).ToList())
			{
				var pair = new StorageCenterDockWarehouse
				{
					TenantId = center.TenantId,
					CompanyId = center.CompanyId,
					DockId = dock.Id,
					WarehouseId = warehouseId,
				};
				database.StorageCenterDockWarehouses.Add(pair);
				if (!dock.Warehouses.Contains(pair))
				{
					dock.Warehouses.Add(pair);
				}
			}
		}
	}

	private static async Task<IResult> DownloadAttachmentAsync(
		Guid centerId,
		Guid attachmentId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] Infrastructure.Files.FileService files,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var file = await Attachments(database, scope).AsNoTracking()
			.SingleOrDefaultAsync(x => x.Id == attachmentId && x.CenterId == centerId, cancellationToken);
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

		// Always a download of opaque bytes, so an uploaded page can never run in the application's origin.
		httpContext.Response.Headers.XContentTypeOptions = "nosniff";
		return TypedResults.File(content, "application/octet-stream", file.FileName);
	}

	private static async Task<IResult> UploadAttachmentAsync(
		Guid centerId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] Infrastructure.Files.FileService files,
		[FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		// Read here, not bound as a parameter: binding would buffer the file before the permission is checked.
		var (request, bodyError) = await InventoryJsonBody.ReadAsync<UploadAttachmentRequest>(httpContext, MaxAttachmentRequestBytes);
		if (request is null)
		{
			return bodyError!;
		}

		if (request.PeriodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		if (!await Centers(database, scope).AnyAsync(x => x.Id == centerId, cancellationToken))
		{
			return NotFound();
		}

		var fileName = StorageCenterRules.Clean(Path.GetFileName((request.Name ?? string.Empty).Replace('\\', '/')));
		if (fileName.Length is 0 or > 200 || fileName.Any(char.IsControl))
		{
			return Invalid(["نام فایل معتبر نیست (حداکثر ۲۰۰ نویسه)."]);
		}

		var content = request.Content ?? [];
		if (content.Length == 0)
		{
			return Invalid(["فایل خالی است."]);
		}

		if (content.Length > MaxAttachmentBytes)
		{
			return AttachmentTooLarge();
		}

		var uploadId = request.UploadId is { } given && given != Guid.Empty ? given : (Guid?)null;
		// A client that lost the answer repeats the same upload id. Nothing is written then, so the answer stays the
		// same even when the period was closed in between; a genuinely new upload still needs the open period, which
		// the write lock below checks before anything is read.
		if (uploadId is { } earlier
			&& await Attachments(database, scope).AnyAsync(x => x.Id == earlier && x.CenterId == centerId, cancellationToken))
		{
			return TypedResults.NoContent();
		}

		// Nothing was written above, so the endpoint may read the request before the gate's period answer: a new
		// upload is still a write and needs an open period, which the lock below checks again.
		if (!scope.AllowsWrites)
		{
			return Problem(StatusCodes.Status409Conflict, "module_period_read_only",
				"دوره مالی بسته است و تغییر داده‌های آن مجاز نیست.");
		}

		// Two uploads at once must not both take the last free slot.
		await using var transaction = await SerializableAsync(database, scope, cancellationToken);
		// The same upload id may have been committed by a request that raced this one.
		if (uploadId is { } repeated
			&& await Attachments(database, scope).AnyAsync(x => x.Id == repeated && x.CenterId == centerId, cancellationToken))
		{
			return TypedResults.NoContent();
		}

		// After the retry is recognised: a file accepted by an earlier version must still be acknowledged.
		if (Infrastructure.Files.FileContentRules.Reject(fileName, content) is { } refused)
		{
			return Invalid([refused]);
		}

		if (await Attachments(database, scope).CountAsync(x => x.CenterId == centerId, cancellationToken) >= MaxAttachments)
		{
			return Problem(StatusCodes.Status409Conflict, "storage_attachment_limit", "تعداد پیوست‌های این مرکز به حد مجاز رسیده است.");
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
		var attachment = new StorageCenterAttachment
		{
			TenantId = scope.TenantId,
			CompanyId = scope.CompanyId,
			CenterId = centerId,
			FileName = fileName,
			Size = content.Length,
			StoredFileId = staged.File.Id,
			CreatedAtUtc = now,
			CreatedByUserId = scope.UserId,
		};
		if (uploadId is { } chosen)
		{
			attachment.SetId(chosen);
		}

		database.StorageCenterAttachments.Add(attachment);
		AddHistory(database, httpContext, scope, centerId, "StorageCenterAttachmentAdded", now,
			[new FieldChange("پیوست‌ها", string.Empty, fileName)]);
		if (await TrySaveAsync(database, cancellationToken) is { } failure)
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

	private static IResult AttachmentTooLarge() =>
		Problem(StatusCodes.Status413PayloadTooLarge, "storage_attachment_too_large", "اندازهٔ هر پیوست حداکثر ۵ مگابایت است.");

	private static async Task<IResult> DeleteAttachmentAsync(
		Guid centerId,
		Guid attachmentId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] Infrastructure.Files.FileService files,
		[FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken)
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

		var file = await Attachments(database, scope)
			.Where(x => x.Id == attachmentId && x.CenterId == centerId)
			.Select(x => new { x.FileName })
			.SingleOrDefaultAsync(cancellationToken);
		if (file is null)
		{
			return NotFound();
		}

		var removed = await Attachments(database, scope).SingleAsync(x => x.Id == attachmentId, cancellationToken);
		await Infrastructure.Files.FileService.ReleaseAsync(database, scope.TenantId, scope.CompanyId, removed.StoredFileId,
			timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
		database.StorageCenterAttachments.Remove(removed);
		AddHistory(database, httpContext, scope, centerId, "StorageCenterAttachmentRemoved",
			timeProvider.GetUtcNow().UtcDateTime, [new FieldChange("پیوست‌ها", file.FileName, string.Empty)]);
		return await TrySaveAsync(database, cancellationToken) ?? TypedResults.NoContent();
	}

	private static void AddHistory(
		Data.DatabaseContext database, HttpContext httpContext, Scope scope, Guid centerId, string eventType, DateTime now,
		List<FieldChange> changes) =>
		AddHistory(database, httpContext, scope, CenterEntity, centerId, eventType, now, changes);

	private static void AddHistory(
		Data.DatabaseContext database, HttpContext httpContext, Scope scope, string entity, Guid id, string eventType, DateTime now,
		List<FieldChange> changes)
	{
		const int maxValue = 300;
		const int maxJson = 3800;
		static string Cut(string value) => value.Length <= maxValue ? value : value[..maxValue] + "…";

		var batch = new List<FieldChange>();
		void Flush() => database.SecurityAuditEvents.Add(Event(httpContext, scope, entity, id, eventType, now,
			JsonSerializer.Serialize(new HistoryDetails(batch.ToList()), HistoryJson)));
		foreach (var change in changes)
		{
			var next = new FieldChange(change.Field, Cut(change.Old), Cut(change.New));
			if (batch.Count > 0 && JsonSerializer.Serialize(new HistoryDetails([.. batch, next]), HistoryJson).Length > maxJson)
			{
				Flush();
				batch.Clear();
			}

			batch.Add(next);
		}

		Flush();
	}

	private static void Audit(
		Data.DatabaseContext database, HttpContext httpContext, Scope scope, string entity, Guid id, string eventType,
		TimeProvider timeProvider, string name) =>
		database.SecurityAuditEvents.Add(Event(httpContext, scope, entity, id, eventType,
			timeProvider.GetUtcNow().UtcDateTime, JsonSerializer.Serialize(new { Name = name }, HistoryJson)));

	private static SecurityAuditEvent Event(
		HttpContext httpContext, Scope scope, string entity, Guid id, string eventType, DateTime now, string details) => new()
		{
			UserId = scope.UserId,
			TenantId = scope.TenantId,
			CompanyId = scope.CompanyId,
			EventType = eventType,
			EntityType = entity,
			EntityId = id.ToString(),
			OccurredAtUtc = now,
			CorrelationId = System.Diagnostics.Activity.Current?.Id,
			IpAddress = httpContext.Connection.RemoteIpAddress?.ToString(),
			DetailsJson = details,
		};

	/// <summary>
	/// A serializable write of the working context. The fiscal period locks come first, before any row is read, so
	/// the transaction cannot form a cycle with closing the year (D-175).
	/// </summary>
	private static async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> SerializableAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken)
	{
		if (!database.Database.IsRelational())
		{
			return null;
		}

		var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
		try
		{
			await Infrastructure.FiscalPeriods.FiscalPeriodLock.EnterWriteAsync(
				database, scope.CompanyId, scope.PeriodId, cancellationToken);
			return transaction;
		}
		catch
		{
			await transaction.DisposeAsync();
			throw;
		}
	}

	/// <summary>
	/// New codes of one company are handed out one request at a time, until that request commits. Two users who were
	/// suggested the same code then get two codes, instead of one of them losing a deadlock or a unique index.
	/// </summary>
	internal static async Task LockNewCodeAsync(
		Data.DatabaseContext database, Guid companyId, string kind, CancellationToken cancellationToken)
	{
		if (!database.Database.IsSqlServer())
		{
			return;
		}

		var resource = $"inventory-new-code:{kind}:{companyId:N}";
		await database.Database.ExecuteSqlAsync(
			$"DECLARE @r int; EXEC @r = sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000; IF @r = -1 THROW 51401, 'New inventory codes are busy.', 1; IF @r < -1 THROW 51402, 'The new-code lock was lost to a deadlock.', 1;",
			cancellationToken);
	}

	private static async Task<IResult?> TrySaveAsync(Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		try
		{
			await database.SaveChangesAsync(cancellationToken);
			return null;
		}
		catch (DbUpdateConcurrencyException)
		{
			return Conflict();
		}
		catch (DbUpdateException exception) when (exception.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 or 547 or 1205 })
		{
			// Another user took the code or name, linked something, or removed a referenced row in the meantime.
			return Conflict();
		}
	}

	private static bool TryDecode(string? value, out byte[] bytes)
	{
		var buffer = new byte[8];
		if (value is not null && Convert.TryFromBase64String(value, buffer, out var written) && written == 8)
		{
			bytes = buffer;
			return true;
		}

		bytes = [];
		return false;
	}

	private static string StatusName(StorageCenterStatus status) => status switch
	{
		StorageCenterStatus.Suspended => "suspended",
		StorageCenterStatus.Inactive => "inactive",
		_ => "active",
	};

	private static string StatusTitle(StorageCenterStatus status) => status switch
	{
		StorageCenterStatus.Suspended => "معلق",
		StorageCenterStatus.Inactive => "غیرفعال",
		_ => "فعال",
	};

	private static string Fa(int number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture)
		.Aggregate(string.Empty, (text, c) => text + (char)('۰' + (c - '0')));

	private static IResult Problem(int status, string code, string title) =>
		TypedResults.Problem(title: title, detail: code, statusCode: status);

	private static IResult ContextRequired() =>
		Problem(StatusCodes.Status409Conflict, "module_context_required", "ابتدا شرکت و دوره مالی را انتخاب کنید.");

	private static IResult ContextChanged() =>
		Problem(StatusCodes.Status409Conflict, "inventory_context_changed", "شرکت یا دوره مالی فعال تغییر کرده است؛ صفحه را تازه کنید.");

	private static IResult Conflict() =>
		Problem(StatusCodes.Status409Conflict, "inventory_concurrency_conflict",
			"کاربر دیگری این اطلاعات را تغییر داده است؛ نسخهٔ تازه را بارگذاری کنید.");

	private static IResult NotFound() =>
		Problem(StatusCodes.Status404NotFound, "storage_not_found", "مورد پیدا نشد.");

	private static IResult DuplicateRegion() =>
		Problem(StatusCodes.Status409Conflict, "storage_duplicate_region", "در همین سطح بخشی با این عنوان هست.");

	private static IResult Invalid(IReadOnlyList<string> errors) =>
		TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["center"] = errors.ToArray() });
}

public sealed record SaveStorageCenterRequest(
	Guid PeriodId,
	string? RowVersion,
	string? Code,
	string? Name,
	Guid? RegionId,
	string? KeeperName,
	string? Phone,
	string? PostalCode,
	string? Address,
	string? TafsiliCode,
	string? TafsiliTitle,
	List<Guid>? WarehouseIds,
	List<DockInput>? Docks,
	string? Status = null,
	string? StatusReason = null,
	string? TafsiliSecondTitle = null,
	string? TafsiliClassification = null,
	string? TafsiliParentCode = null,
	string? TafsiliCurrency = null,
	List<DockPairInput>? DockPairs = null,
	List<NoteInput>? Notes = null,
	List<MessageInput>? Messages = null);

public sealed record ChangeStorageCenterStatusRequest(Guid PeriodId, string? RowVersion, string? Status, string? Reason);

/// <param name="UploadId">Chosen by the client and kept for retries, so a repeated upload stores one file.</param>
public sealed record UploadAttachmentRequest(Guid PeriodId, string? Name, byte[]? Content, Guid? UploadId = null);

public sealed record DockPairInput(Guid WarehouseId, string? DockName);

public sealed record NoteInput(Guid? Id, string? Title, string? Text, bool IsPinned);

public sealed record MessageInput(string? Text);

public sealed record CenterRef(Guid Id, string Code, string Name, string TafsiliCode, string TafsiliTitle);

public sealed record DockPairRow(Guid WarehouseId, string DockName);

public sealed record NoteRow(Guid Id, string Title, string Text, bool IsPinned, string Author, DateTime CreatedAtUtc);

public sealed record MessageRow(Guid Id, string Text, string Author, DateTime CreatedAtUtc);

public sealed record AttachmentRow(Guid Id, string Name, int Size);

public sealed record DockInput(Guid? Id, string? Name, bool IsActive, bool IsDefault);


internal sealed record PeriodRequest(Guid PeriodId);

public sealed record RowVersionRequest(Guid PeriodId, string? RowVersion);

public sealed record SaveRegionRequest(
	Guid PeriodId, string? RowVersion, string? Name, Guid? ParentId, string? Type, string? Code, string? SecondName,
	string? Abbreviation, string? PhonePrefix, string? AssetCode);

public sealed record RegionRow(
	Guid Id, Guid? ParentId, string Name, string Type, string Code, string SecondName, string Abbreviation,
	string PhonePrefix, string AssetCode, string RowVersion);

public sealed record WarehouseRow(Guid Id, string Code, string Name, Guid? StorageCenterId, string RowVersion);

public sealed record DockRow(Guid Id, string Name, bool IsActive, bool IsDefault);

public sealed record StorageCenterRow(
	Guid Id, string Code, string Name, string Status, Guid? RegionId, string KeeperName, string Phone, int WarehouseCount,
	DateTime UpdatedAtUtc, string StatusReason, string DefaultDock, string RowVersion, string Address);

public sealed record StorageCenterListResponse(
	Guid PeriodId, bool AllowsWrites, List<StorageCenterRow> Items, List<RegionRow> Regions);

public sealed record StorageCenterOptionsResponse(
	Guid PeriodId, bool AllowsWrites, int CodeLength, bool CodeLengthLocked, string? NextCode, int WarehouseCodeLength,
	string? NextWarehouseCode, List<RegionRow> Regions, List<WarehouseRow> Warehouses, List<CenterRef> Centers);

public sealed record StorageCenterDetail(
	Guid PeriodId, bool AllowsWrites, Guid Id, string RowVersion, string Code, bool CodeLocked, string Name, string Status,
	string StatusReason, Guid? RegionId, string KeeperName, string Phone, string PostalCode, string Address,
	string TafsiliCode, string TafsiliTitle, string TafsiliSecondTitle, string TafsiliClassification, string TafsiliParentCode,
	string TafsiliCurrency, List<Guid> WarehouseIds, List<Guid> UsedWarehouseIds, List<DockRow> Docks, List<DockPairRow> DockPairs,
	List<NoteRow> Notes, List<MessageRow> Messages, List<AttachmentRow> Attachments, DateTime CreatedAtUtc,
	DateTime UpdatedAtUtc);

public sealed record FieldChange(string Field, string Old, string New);

public sealed record HistoryDetails(List<FieldChange> Changes);

public sealed record HistoryEntry(DateTime OccurredAtUtc, string UserName, string EventType, List<FieldChange> Changes);
