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
/// Storage centers, their regions and the minimum warehouse record of the current company. Company and tenant come
/// only from the server-verified work context; the module gate enforces licence, activation, permission, anti-forgery
/// and the read-only state of a closed fiscal period. Regions and warehouses are maintained with the center permissions.
/// </summary>
public static class StorageCenterEndpoints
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

	private static readonly JsonSerializerOptions HistoryJson = new(JsonSerializerDefaults.Web)
	{
		Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
	};

	public static RouteGroupBuilder MapStorageCenterEndpoints(this RouteGroupBuilder api)
	{
		var centers = api.MapGroup("/inventory/storage-centers");
		Read(centers.MapGet("", ListAsync));
		Read(centers.MapGet("/options", OptionsAsync));
		Read(centers.MapGet("/{centerId:guid}", GetAsync));
		Read(centers.MapGet("/{centerId:guid}/history", HistoryAsync));
		Write(centers.MapPost("", CreateAsync), CreatePermission);
		Write(centers.MapPut("/{centerId:guid}", UpdateAsync), EditPermission);
		Write(centers.MapPost("/{centerId:guid}/status", ChangeStatusAsync), DeactivatePermission);
		Write(centers.MapPost("/{centerId:guid}/delete", DeleteAsync), DeletePermission);

		var regions = api.MapGroup("/inventory/regions");
		Write(regions.MapPost("", CreateRegionAsync), CreatePermission);
		Write(regions.MapPut("/{regionId:guid}", UpdateRegionAsync), EditPermission);
		Write(regions.MapPost("/{regionId:guid}/delete", DeleteRegionAsync), DeletePermission);

		var warehouses = api.MapGroup("/inventory/warehouses");
		Write(warehouses.MapPost("", CreateWarehouseAsync), CreatePermission);
		Write(warehouses.MapPut("/{warehouseId:guid}", UpdateWarehouseAsync), EditPermission);
		return api;

		static void Read(RouteHandlerBuilder route) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, ViewPermission, CompanyModuleAccessIntent.Read,
				alternativeReadPermissions: [CreatePermission, EditPermission, DeactivatePermission, DeletePermission])
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);

		static void Write(RouteHandlerBuilder route, string permission) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, permission, CompanyModuleAccessIntent.Write)
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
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
		return TypedResults.Ok(new StorageCenterListResponse(
			scope.PeriodId,
			scope.AllowsWrites,
			centers.Select(x => new StorageCenterRow(
				x.Id, x.Code, x.Name, StatusName(x.Status), x.RegionId, x.KeeperName, x.Phone,
				linked.GetValueOrDefault(x.Id), x.UpdatedAtUtc)).ToList(),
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
		var centerCodes = await Centers(database, scope).Select(x => x.Code).ToListAsync(cancellationToken);
		var warehouses = await Warehouses(database, scope).AsNoTracking().OrderBy(x => x.Code).ToListAsync(cancellationToken);
		return TypedResults.Ok(new StorageCenterOptionsResponse(
			scope.PeriodId,
			scope.AllowsWrites,
			centerLength,
			centerLocked,
			StorageCenterRules.NextCode(centerCodes.ToHashSet(), centerLength),
			warehouseLength,
			StorageCenterRules.NextCode(warehouses.Select(x => x.Code).ToHashSet(), warehouseLength),
			await RegionRowsAsync(database, scope, cancellationToken),
			warehouses.Select(x => new WarehouseRow(x.Id, x.Code, x.Name, x.StorageCenterId, Convert.ToBase64String(x.RowVersion))).ToList()));
	}

	private static async Task<IResult> GetAsync(
		Guid centerId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		CancellationToken cancellationToken) =>
		Verified(httpContext) is { } scope
			? await DetailAsync(database, scope, centerId, cancellationToken)
			: ContextRequired();

	private static async Task<IResult> DetailAsync(
		Data.DatabaseContext database, Scope scope, Guid centerId, CancellationToken cancellationToken)
	{
		var center = await Centers(database, scope).AsNoTracking().Include(x => x.Docks)
			.SingleOrDefaultAsync(x => x.Id == centerId, cancellationToken);
		if (center is null)
		{
			return NotFound();
		}

		var warehouseIds = await Warehouses(database, scope).Where(x => x.StorageCenterId == centerId)
			.OrderBy(x => x.Code).Select(x => x.Id).ToListAsync(cancellationToken);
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
			warehouseIds,
			center.Docks.OrderBy(x => x.Ordering).ThenBy(x => x.Name)
				.Select(x => new DockRow(x.Id, x.Name, x.IsActive, x.IsDefault)).ToList(),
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

		var entityId = centerId.ToString();
		var events = await database.SecurityAuditEvents.AsNoTracking()
			.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId
				&& x.EntityType == CenterEntity && x.EntityId == entityId)
			.OrderByDescending(x => x.OccurredAtUtc)
			.Take(HistoryLimit)
			.ToListAsync(cancellationToken);
		var userIds = events.Select(x => x.UserId).Distinct().ToList();
		var users = await database.Users.AsNoTracking()
			.Where(x => userIds.Contains(x.Id))
			.Select(x => new { x.Id, x.FirstName, x.LastName, x.Username })
			.ToListAsync(cancellationToken);
		var names = users.ToDictionary(x => (Guid?)x.Id,
			x => $"{x.FirstName} {x.LastName}".Trim() is { Length: > 0 } full ? full : x.Username ?? string.Empty);

		return TypedResults.Ok(events.Select(x => new HistoryEntry(
			x.OccurredAtUtc,
			names.GetValueOrDefault(x.UserId, string.Empty),
			x.EventType,
			x.DetailsJson is null
				? []
				: JsonSerializer.Deserialize<HistoryDetails>(x.DetailsJson, HistoryJson)?.Changes ?? [])).ToList());
	}

	private static Task<IResult> CreateAsync(
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] IStorageUsageRegistry usage,
		[FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken) =>
		SaveAsync(httpContext, database, usage, timeProvider, centerId: null, cancellationToken);

	private static Task<IResult> UpdateAsync(
		Guid centerId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] IStorageUsageRegistry usage,
		[FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken) =>
		SaveAsync(httpContext, database, usage, timeProvider, centerId, cancellationToken);

	private static async Task<IResult> SaveAsync(
		HttpContext httpContext,
		Data.DatabaseContext database,
		IStorageUsageRegistry usage,
		TimeProvider timeProvider,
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
			center = await Centers(database, scope).Include(x => x.Docks).SingleOrDefaultAsync(x => x.Id == centerId, cancellationToken);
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

		if (errors.Count > 0)
		{
			return Invalid(errors);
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
		center.UpdatedAtUtc = now;
		center.UpdatedByUserId = scope.UserId;
		if (!create)
		{
			// Always write the root row, so its rowversion is checked even when only docks or warehouses changed.
			database.Entry(center).Property(x => x.UpdatedAtUtc).IsModified = true;
		}

		ApplyDocks(database, center, docks);
		foreach (var warehouse in removed)
		{
			warehouse.StorageCenterId = null;
		}

		foreach (var warehouse in selected)
		{
			warehouse.StorageCenterId = center.Id;
		}

		var after = await SnapshotAsync(database, scope, center, selected, cancellationToken);
		AddHistory(database, httpContext, scope, center.Id, create ? "StorageCenterCreated" : "StorageCenterUpdated", now,
			Differences(before, after));

		if (await TrySaveAsync(database, cancellationToken) is { } failure)
		{
			return failure;
		}

		return await DetailAsync(database, scope, center.Id, cancellationToken);
	}

	private static List<DockInput> ValidateDocks(List<DockInput>? input, StorageCenter? center, List<string> errors)
	{
		var docks = (input ?? []).Select(x => x with { Name = StorageCenterRules.Clean(x?.Name) }).ToList();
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

		StorageCenterStatus? status = request.Status switch
		{
			"active" => StorageCenterStatus.Active,
			"suspended" => StorageCenterStatus.Suspended,
			"inactive" => StorageCenterStatus.Inactive,
			_ => null,
		};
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
		if (center.StatusReason != reason)
		{
			changes.Add(new FieldChange("دلیل وضعیت", center.StatusReason, reason));
		}

		center.Status = target;
		center.StatusReason = reason;
		center.UpdatedAtUtc = now;
		center.UpdatedByUserId = scope.UserId;
		AddHistory(database, httpContext, scope, center.Id, "StorageCenterStatusChanged", now, changes);
		if (await TrySaveAsync(database, cancellationToken) is { } failure)
		{
			return failure;
		}

		return await DetailAsync(database, scope, center.Id, cancellationToken);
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

		if (blockers.Count > 0)
		{
			return Problem(StatusCodes.Status409Conflict, "storage_center_in_use",
				$"مرکز دارای {string.Join(" و ", blockers)} است و حذف نمی‌شود.");
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		AddHistory(database, httpContext, scope, center.Id, "StorageCenterDeleted", now,
			[new FieldChange("مرکز", $"{center.Code} - {center.Name}", string.Empty)]);
		database.StorageCenters.Remove(center);
		return await TrySaveAsync(database, cancellationToken) ?? TypedResults.NoContent();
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
		await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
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

		await transaction.CommitAsync(cancellationToken);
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

		await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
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

		await transaction.CommitAsync(cancellationToken);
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

	private static Task<IResult> CreateWarehouseAsync(
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken) =>
		SaveWarehouseAsync(httpContext, database, timeProvider, warehouseId: null, cancellationToken);

	private static Task<IResult> UpdateWarehouseAsync(
		Guid warehouseId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken) =>
		SaveWarehouseAsync(httpContext, database, timeProvider, warehouseId, cancellationToken);

	private static async Task<IResult> SaveWarehouseAsync(
		HttpContext httpContext,
		Data.DatabaseContext database,
		TimeProvider timeProvider,
		Guid? warehouseId,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<SaveWarehouseRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		if (request.PeriodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		Warehouse? warehouse = null;
		if (warehouseId is not null)
		{
			warehouse = await Warehouses(database, scope).SingleOrDefaultAsync(x => x.Id == warehouseId, cancellationToken);
			if (warehouse is null)
			{
				return NotFound();
			}

			if (!TryDecode(request.RowVersion, out var version) || !version.SequenceEqual(warehouse.RowVersion))
			{
				return Conflict();
			}
		}

		var (length, _) = await CodeLengthAsync(database, scope, warehouse: true, cancellationToken);
		var name = StorageCenterRules.Clean(request.Name);
		var nameKey = StorageCenterRules.NameKey(request.Name);
		var code = InventoryCodingRules.NormalizeCode(request.Code);
		if (code.Length == 0 && warehouse is null)
		{
			var codes = await Warehouses(database, scope).Select(x => x.Code).ToListAsync(cancellationToken);
			code = StorageCenterRules.NextCode(codes.ToHashSet(), length) ?? string.Empty;
		}

		if (name.Length is 0 or > StorageCenterRules.MaxName)
		{
			return Invalid(["عنوان انبار را وارد کنید (حداکثر ۲۰۰ نویسه)."]);
		}

		if (!StorageCenterRules.IsCode(code, length))
		{
			return Invalid([$"کد انبار باید دقیقاً {Fa(length)} رقم و غیر صفر باشد."]);
		}

		if (await Warehouses(database, scope).AnyAsync(x => x.Id != warehouseId && (x.Code == code || x.NormalizedName == nameKey), cancellationToken))
		{
			return Problem(StatusCodes.Status409Conflict, "storage_duplicate_warehouse", "انبار دیگری همین کد یا عنوان را دارد.");
		}

		if (warehouse is null)
		{
			warehouse = new Warehouse { TenantId = scope.TenantId, CompanyId = scope.CompanyId };
			database.Warehouses.Add(warehouse);
		}

		warehouse.Code = code;
		warehouse.Name = name;
		warehouse.NormalizedName = nameKey;
		Audit(database, httpContext, scope, "Warehouse", warehouse.Id,
			warehouseId is null ? "WarehouseCreated" : "WarehouseUpdated", timeProvider, $"{code} - {name}");
		if (await TrySaveAsync(database, cancellationToken) is { } failure)
		{
			return failure;
		}

		return TypedResults.Ok(new WarehouseRow(
			warehouse.Id, warehouse.Code, warehouse.Name, warehouse.StorageCenterId, Convert.ToBase64String(warehouse.RowVersion)));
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
	private static void AddHistory(
		Data.DatabaseContext database, HttpContext httpContext, Scope scope, Guid centerId, string eventType, DateTime now,
		List<FieldChange> changes)
	{
		const int maxValue = 300;
		const int maxJson = 3800;
		static string Cut(string value) => value.Length <= maxValue ? value : value[..maxValue] + "…";

		var batch = new List<FieldChange>();
		void Flush() => database.SecurityAuditEvents.Add(Event(httpContext, scope, CenterEntity, centerId, eventType, now,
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
	List<DockInput>? Docks);

public sealed record DockInput(Guid? Id, string? Name, bool IsActive, bool IsDefault);

public sealed record ChangeStorageCenterStatusRequest(Guid PeriodId, string? RowVersion, string? Status, string? Reason);

public sealed record RowVersionRequest(Guid PeriodId, string? RowVersion);

public sealed record SaveRegionRequest(
	Guid PeriodId, string? RowVersion, string? Name, Guid? ParentId, string? Type, string? Code, string? SecondName,
	string? Abbreviation, string? PhonePrefix, string? AssetCode);

public sealed record SaveWarehouseRequest(Guid PeriodId, string? RowVersion, string? Code, string? Name);

public sealed record RegionRow(
	Guid Id, Guid? ParentId, string Name, string Type, string Code, string SecondName, string Abbreviation,
	string PhonePrefix, string AssetCode, string RowVersion);

public sealed record WarehouseRow(Guid Id, string Code, string Name, Guid? StorageCenterId, string RowVersion);

public sealed record DockRow(Guid Id, string Name, bool IsActive, bool IsDefault);

public sealed record StorageCenterRow(
	Guid Id, string Code, string Name, string Status, Guid? RegionId, string KeeperName, string Phone, int WarehouseCount,
	DateTime UpdatedAtUtc);

public sealed record StorageCenterListResponse(
	Guid PeriodId, bool AllowsWrites, List<StorageCenterRow> Items, List<RegionRow> Regions);

public sealed record StorageCenterOptionsResponse(
	Guid PeriodId, bool AllowsWrites, int CodeLength, bool CodeLengthLocked, string? NextCode, int WarehouseCodeLength,
	string? NextWarehouseCode, List<RegionRow> Regions, List<WarehouseRow> Warehouses);

public sealed record StorageCenterDetail(
	Guid PeriodId, bool AllowsWrites, Guid Id, string RowVersion, string Code, bool CodeLocked, string Name, string Status,
	string StatusReason, Guid? RegionId, string KeeperName, string Phone, string PostalCode, string Address,
	string TafsiliCode, string TafsiliTitle, List<Guid> WarehouseIds, List<DockRow> Docks, DateTime CreatedAtUtc,
	DateTime UpdatedAtUtc);

public sealed record FieldChange(string Field, string Old, string New);

public sealed record HistoryDetails(List<FieldChange> Changes);

public sealed record HistoryEntry(DateTime OccurredAtUtc, string UserName, string EventType, List<FieldChange> Changes);
