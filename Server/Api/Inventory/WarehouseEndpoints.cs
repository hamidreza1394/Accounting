using Domain;
using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Infrastructure.Persistence;
using Infrastructure.Access;
using Infrastructure.Inventory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>
/// The warehouse list, form, item assignment and Excel files. Products belong to the Trade module: choosing products
/// and reading the code, name or group of the items a warehouse holds also need the product view permission.
/// </summary>
public static partial class StorageCenterEndpoints
{
	public const string WarehouseViewPermission = "inventory.warehouses.view";
	public const string WarehouseCreatePermission = "inventory.warehouses.create";
	public const string WarehouseEditPermission = "inventory.warehouses.edit";
	public const string WarehouseDeactivatePermission = "inventory.warehouses.deactivate";
	public const string WarehouseDeletePermission = "inventory.warehouses.delete";

	private const string WarehouseEntity = "Warehouse";
	private const string CustomTypePrefix = "custom:";
	private const int MaxWarehouseTypes = 50;
	private const int MaxWarehouseItems = 5000;
	private const int MaxItemAssignments = 2000;
	private const int MaxCatalogRows = 200;
	private const decimal MaxQuantity = 999_999_999m;
	/// <summary>The form sends every item on each save: <see cref="MaxWarehouseItems"/> rows with full locations, plus notes.</summary>
	private const int MaxWarehouseSaveBytes = 4 * 1024 * 1024;

	private static readonly string[] TypeKeys =
		["product", "rawMaterial", "parts", "consignment", "returns", "waste", "quarantine", "service", "mobile"];

	private static readonly string[] TypeTitles =
		["محصول", "مواد اولیه", "قطعات", "امانی", "مرجوعی", "ضایعات", "قرنطینه", "خدمات", "سیار"];

	private static readonly string[] StockControlKeys = ["follow", "controlled", "none"];
	private static readonly string[] NegativeStockKeys = ["follow", "block", "warn", "allow"];

	private static readonly string[] ExcelHeaders =
		["کد (خالی: خودکار)", "عنوان", "نوع", "کد مرکز نگهداری", "کد در سیستم بیرونی"];

	private static void MapWarehouseEndpoints(RouteGroupBuilder api)
	{
		var warehouses = api.MapGroup("/inventory/warehouses");
		warehouses.AddEndpointFilter(new Infrastructure.FiscalPeriods.FiscalPeriodProblemFilter());
		Read(warehouses.MapGet("", WarehouseListAsync));
		Read(warehouses.MapGet("/options", WarehouseOptionsAsync));
		Read(warehouses.MapGet("/{warehouseId:guid}", WarehouseGetAsync));
		Read(warehouses.MapGet("/{warehouseId:guid}/history", WarehouseHistoryAsync));
		Read(warehouses.MapGet("/export", ExportAsync));
		Read(warehouses.MapGet("/import-template", ImportTemplate));
		Write(warehouses.MapPost("", CreateWarehouseAsync), WarehouseCreatePermission);
		Write(warehouses.MapPut("/{warehouseId:guid}", UpdateWarehouseAsync), WarehouseEditPermission);
		Write(warehouses.MapPost("/{warehouseId:guid}/status", ChangeWarehouseStatusAsync), WarehouseDeactivatePermission);
		Write(warehouses.MapPost("/{warehouseId:guid}/delete", DeleteWarehouseAsync), WarehouseDeletePermission, Sensitive);
		Read(warehouses.MapGet("/{warehouseId:guid}/years", WarehouseYearsAsync));
		Write(warehouses.MapPost("/{warehouseId:guid}/add-to-period", AddWarehouseToPeriodAsync), WarehouseEditPermission);
		Write(warehouses.MapPost("/{warehouseId:guid}/apply-to-next-year", ApplyWarehouseToNextYearAsync), WarehouseEditPermission);
		Write(warehouses.MapPost("/types", CreateWarehouseTypeAsync), WarehouseCreatePermission);
		Write(warehouses.MapPost("/import", ImportAsync), WarehouseCreatePermission, Sensitive);
		Write(warehouses.MapPost("/items", AssignItemsAsync), WarehouseEditPermission);
		// Listing products to choose from is only for someone who may add them.
		Write(warehouses.MapPost("/items-catalog", ItemCatalogAsync), WarehouseEditPermission);
		Read(warehouses.MapGet("/{warehouseId:guid}/attachments/{attachmentId:guid}", DownloadWarehouseAttachmentAsync));
		Write(warehouses.MapPost("/{warehouseId:guid}/attachments", UploadWarehouseAttachmentAsync)
			.WithMetadata(new RequestSizeLimitAttribute(MaxAttachmentRequestBytes)), WarehouseEditPermission, Sensitive);
		Write(warehouses.MapPost("/{warehouseId:guid}/attachments/{attachmentId:guid}/delete", DeleteWarehouseAttachmentAsync),
			WarehouseEditPermission);

		static void Read(RouteHandlerBuilder route) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, WarehouseViewPermission, CompanyModuleAccessIntent.Read,
				alternativeReadPermissions:
				[WarehouseCreatePermission, WarehouseEditPermission, WarehouseDeactivatePermission, WarehouseDeletePermission])
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy);

		static void Write(RouteHandlerBuilder route, string permission, string policy = Infrastructure.Security.RateLimitingPolicies.ApiPolicy) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, permission, CompanyModuleAccessIntent.Write)
			.RequireRateLimiting(policy);
	}

	private static IQueryable<InventoryWarehouseType> WarehouseTypes(Data.DatabaseContext database, Scope scope) =>
		database.InventoryWarehouseTypes.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);

	private static IQueryable<WarehouseItem> WarehouseItems(Data.DatabaseContext database, Scope scope) =>
		database.WarehouseItems.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);

	private static IQueryable<WarehouseAttachment> WarehouseFiles(Data.DatabaseContext database, Scope scope) =>
		database.WarehouseAttachments.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);

	private static async Task<IResult> WarehouseListAsync(
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		CancellationToken cancellationToken) =>
		Verified(httpContext) is { } scope
			? await ListResponseAsync(database, scope, cancellationToken)
			: ContextRequired();

	private static async Task<IResult> ListResponseAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken)
	{
		var (rows, unrecorded) = await WarehouseRowsAsync(database, scope, cancellationToken);
		return TypedResults.Ok(new WarehouseListResponse(scope.PeriodId, scope.AllowsWrites, rows, unrecorded));
	}

	/// <summary>The warehouses as the selected year shows them, and those it has no values for.</summary>
	private static async Task<(List<WarehouseListRow> Rows, List<UnrecordedRow> Unrecorded)> WarehouseRowsAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken)
	{
		var warehouses = await Warehouses(database, scope).AsNoTracking().OrderBy(x => x.Code).ToListAsync(cancellationToken);
		var centers = await CenterNamesAsync(database, scope, cancellationToken);
		var types = await WarehouseTypes(database, scope).AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);
		var years = await WarehouseYears.LoadAsync(database, scope, tracked: false, itemsOf: [], cancellationToken);
		var identityCounts = await WarehouseItems(database, scope).GroupBy(x => x.WarehouseId)
			.Select(x => new { x.Key, Count = x.Count() })
			.ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);
		var yearCounts = (await database.WarehouseItemPeriodSettings
				.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId)
				.GroupBy(x => new { x.WarehouseId, x.FiscalPeriodId })
				.Select(x => new { x.Key.WarehouseId, x.Key.FiscalPeriodId, Count = x.Count() })
				.ToListAsync(cancellationToken))
			.ToDictionary(x => (x.WarehouseId, x.FiscalPeriodId), x => x.Count);
		var shown = warehouses.Select(x => (Warehouse: x, State: years.Resolve(x, scope.PeriodId))).ToList();
		var rows = shown.Where(x => x.State is not null)
			.Select(x => (x.Warehouse, x.State!.Values, x.State.CenterId))
			.OrderBy(x => x.Values.Code, StringComparer.Ordinal)
			.Select(x => new WarehouseListRow(
				x.Warehouse.Id, x.Values.Code, x.Values.Name, StatusName(x.Values.Status), x.Values.StatusReason,
				TypeKeyOf(x.Values), TypeTitleOf(x.Values, types), x.CenterId,
				x.CenterId is { } centerId ? centers.GetValueOrDefault(centerId, string.Empty) : string.Empty,
				years.HasRows(x.Warehouse.Id)
					? yearCounts.GetValueOrDefault((x.Warehouse.Id, x.Values.FiscalPeriodId))
					: identityCounts.GetValueOrDefault(x.Warehouse.Id),
				x.Warehouse.ExternalCode, x.Warehouse.Gln, x.Warehouse.StartDate, x.Warehouse.UpdatedAtUtc,
				Convert.ToBase64String(x.Warehouse.RowVersion)))
			.ToList();
		return (rows, shown.Where(x => x.State is null)
			.Select(x => new UnrecordedRow(x.Warehouse.Id, x.Warehouse.Code, x.Warehouse.Name,
				Convert.ToBase64String(x.Warehouse.RowVersion)))
			.ToList());
	}

	/// <summary>The center titles as the selected year shows them.</summary>
	private static async Task<Dictionary<Guid, string>> CenterNamesAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken)
	{
		var identities = await CenterIdentitiesAsync(database, scope, cancellationToken);
		var years = await CenterYears.LoadAsync(database, scope, trackedCenterId: null, cancellationToken);
		return identities.Values.ToDictionary(x => x.Id, x => years.Resolve(x, scope.PeriodId)?.Values.Name ?? x.Name);
	}

	/// <summary>
	/// Every other warehouse as the selected year shows it; for a new one also as the later open years show it,
	/// because they will show the new one too.
	/// </summary>
	private static async Task<List<WarehousePeriodSettings>> OtherWarehouseValuesAsync(
		Data.DatabaseContext database, Scope scope, Guid? except, bool includeLaterYears, CancellationToken cancellationToken)
	{
		var warehouses = await Warehouses(database, scope).AsNoTracking().Where(x => x.Id != except).ToListAsync(cancellationToken);
		var years = await WarehouseYears.LoadAsync(database, scope, tracked: false, itemsOf: [], cancellationToken);
		List<Guid> shown = includeLaterYears ? [scope.PeriodId, .. years.LaterOpen(scope.PeriodId)] : [scope.PeriodId];
		return shown.SelectMany(period => warehouses.Select(x => years.Resolve(x, period)?.Values))
			.OfType<WarehousePeriodSettings>().ToList();
	}

	/// <summary>The center of every warehouse that the selected year records.</summary>
	private static async Task<Dictionary<Guid, Guid?>> CentersOfWarehousesAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken)
	{
		var warehouses = await Warehouses(database, scope).AsNoTracking().ToListAsync(cancellationToken);
		var years = await WarehouseYears.LoadAsync(database, scope, tracked: false, itemsOf: [], cancellationToken);
		return warehouses.Select(x => (x.Id, State: years.Resolve(x, scope.PeriodId)))
			.Where(x => x.State is not null)
			.ToDictionary(x => x.Id, x => x.State!.CenterId);
	}

	private static async Task<IResult> WarehouseOptionsAsync(
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] Infrastructure.Tenancy.CompanyAccessService companyAccess,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (length, _) = await CodeLengthAsync(database, scope, warehouse: true, cancellationToken);
		var used = await Warehouses(database, scope).Select(x => x.Code).ToListAsync(cancellationToken);
		var centerIdentities = await CenterIdentitiesAsync(database, scope, cancellationToken);
		var centerYears = await CenterYears.LoadAsync(database, scope, trackedCenterId: null, cancellationToken);
		var centers = centerIdentities.Values.Select(x => centerYears.Resolve(x, scope.PeriodId)?.Values)
			.OfType<StorageCenterPeriodSettings>().OrderBy(x => x.Code, StringComparer.Ordinal).ToList();
		var types = await WarehouseTypes(database, scope).AsNoTracking().OrderBy(x => x.Name).ToListAsync(cancellationToken);
		return TypedResults.Ok(new WarehouseOptionsResponse(
			scope.PeriodId,
			scope.AllowsWrites,
			length,
			StorageCenterRules.NextCode(used.ToHashSet(), length),
			centers.Select(x => new WarehouseCenterOption(x.StorageCenterId, x.Code, x.Name, StatusName(x.Status))).ToList(),
			TypeKeys.Select((key, index) => new WarehouseTypeOption(key, TypeTitles[index]))
				.Concat(types.Select(x => new WarehouseTypeOption(CustomTypePrefix + x.Id, x.Name))).ToList(),
			await companyAccess.HasPermissionAsync(scope.UserId, scope.CompanyId, TradePermissionCodes.FormView("product"), cancellationToken)));
	}

	private static async Task<IResult> WarehouseGetAsync(
		Guid warehouseId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] TradeDbContext trade,
		[FromServices] IStorageUsageRegistry usage,
		[FromServices] Infrastructure.Tenancy.CompanyAccessService companyAccess,
		CancellationToken cancellationToken) =>
		Verified(httpContext) is { } scope
			? await WarehouseDetailAsync(database, trade, usage, companyAccess, scope, warehouseId, cancellationToken)
			: ContextRequired();

	private static async Task<IResult> WarehouseDetailAsync(
		Data.DatabaseContext database, TradeDbContext trade, IStorageUsageRegistry usage,
		Infrastructure.Tenancy.CompanyAccessService companyAccess, Scope scope, Guid warehouseId,
		CancellationToken cancellationToken)
	{
		var warehouse = await Warehouses(database, scope).AsNoTracking()
			.SingleOrDefaultAsync(x => x.Id == warehouseId, cancellationToken);
		if (warehouse is null)
		{
			return NotFound();
		}

		var years = await WarehouseYears.LoadAsync(database, scope, tracked: false, itemsOf: [warehouseId], cancellationToken);
		if (years.Resolve(warehouse, scope.PeriodId) is not { } state)
		{
			return PeriodNotRecorded();
		}

		var values = state.Values;
		var items = state.Items;
		var productIds = items.Select(x => x.ProductId).ToList();
		// Without the product view permission the ids and places still go out, so saving the form keeps every item.
		var showProducts = productIds.Count > 0
			&& await companyAccess.HasPermissionAsync(scope.UserId, scope.CompanyId, TradePermissionCodes.FormView("product"), cancellationToken);
		// The Trade tables are optional (installed only once Trade is activated), so they are read only when needed.
		var products = (showProducts
				? await trade.Products.AsNoTracking()
					.Where(x => x.TenantId == scope.TenantId && x.CompanyId == scope.CompanyId && productIds.Contains(x.Id))
					.Select(x => new { x.Id, x.Code, x.Name, x.ProductGroupCode })
					.ToListAsync(cancellationToken)
				: [])
			.ToDictionary(x => x.Id);
		var others = await OtherHoldersAsync(database, scope, years, warehouseId, productIds, cancellationToken);
		var otherNames = others.ToLookup(x => x.ProductId, x => x.Name);
		var notes = await database.WarehouseNotes.AsNoTracking()
			.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && x.WarehouseId == warehouseId)
			.OrderByDescending(x => x.IsPinned).ThenByDescending(x => x.CreatedAtUtc).ToListAsync(cancellationToken);
		var messages = await database.WarehouseMessages.AsNoTracking()
			.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && x.WarehouseId == warehouseId)
			.OrderBy(x => x.CreatedAtUtc).ToListAsync(cancellationToken);
		var files = await WarehouseFiles(database, scope).AsNoTracking().Where(x => x.WarehouseId == warehouseId)
			.OrderBy(x => x.CreatedAtUtc).Select(x => new AttachmentRow(x.Id, x.FileName, x.Size)).ToListAsync(cancellationToken);
		var names = await UserNamesAsync(database,
			notes.Select(x => x.CreatedByUserId).Concat(messages.Select(x => x.CreatedByUserId)), cancellationToken);
		var used = await usage.GetUsedWarehousesAsync(scope.TenantId, scope.CompanyId, [warehouseId], cancellationToken);
		return TypedResults.Ok(new WarehouseDetail(
			scope.PeriodId,
			scope.AllowsWrites,
			warehouse.Id,
			Convert.ToBase64String(warehouse.RowVersion),
			values.Code,
			values.Name,
			StatusName(values.Status),
			values.StatusReason,
			TypeKeyOf(values),
			state.CenterId,
			warehouse.Gln,
			warehouse.ExternalCode,
			warehouse.StartDate,
			StockControlKeys[(int)values.StockControl],
			NegativeStockKeys[(int)values.NegativeStock],
			!values.BlocksSales,
			values.TafsiliCode,
			values.TafsiliTitle,
			used.Count > 0,
			items.Select(x => new WarehouseItemRow(
					x.ProductId,
					products.TryGetValue(x.ProductId, out var product) ? product.Code : string.Empty,
					product?.Name ?? (showProducts ? "کالای حذف‌شده" : string.Empty),
					product?.ProductGroupCode ?? string.Empty,
					x.Location, x.MinQuantity, x.MaxQuantity, otherNames[x.ProductId].Order().ToList()))
				.OrderBy(x => x.Code, StringComparer.Ordinal).ToList(),
			notes.Select(x => new NoteRow(x.Id, x.Title, x.Text, x.IsPinned,
				names.GetValueOrDefault(x.CreatedByUserId, string.Empty), x.CreatedAtUtc)).ToList(),
			messages.Select(x => new MessageRow(x.Id, x.Text,
				names.GetValueOrDefault(x.CreatedByUserId, string.Empty), x.CreatedAtUtc)).ToList(),
			files,
			warehouse.CreatedAtUtc,
			warehouse.UpdatedAtUtc,
			CodeLocked: years.UsedByOtherPeriods(warehouseId, scope.PeriodId)));
	}

	/// <summary>Which other warehouses hold the same products in the selected year.</summary>
	private static async Task<List<(Guid ProductId, string Name)>> OtherHoldersAsync(
		Data.DatabaseContext database, Scope scope, WarehouseYears years, Guid warehouseId, List<Guid> productIds,
		CancellationToken cancellationToken)
	{
		var warehouses = await Warehouses(database, scope).AsNoTracking().Where(x => x.Id != warehouseId)
			.ToListAsync(cancellationToken);
		var recorded = await database.WarehouseItemPeriodSettings.AsNoTracking()
			.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && x.WarehouseId != warehouseId
				&& productIds.Contains(x.ProductId))
			.Select(x => new { x.WarehouseId, x.FiscalPeriodId, x.ProductId })
			.ToListAsync(cancellationToken);
		var identity = await WarehouseItems(database, scope).AsNoTracking()
			.Where(x => x.WarehouseId != warehouseId && productIds.Contains(x.ProductId))
			.Select(x => new { x.WarehouseId, x.ProductId })
			.ToListAsync(cancellationToken);
		var result = new List<(Guid, string)>();
		foreach (var warehouse in warehouses)
		{
			if (years.Resolve(warehouse, scope.PeriodId) is not { Values: var values })
			{
				continue;
			}

			var held = years.HasRows(warehouse.Id)
				? recorded.Where(x => x.WarehouseId == warehouse.Id && x.FiscalPeriodId == values.FiscalPeriodId).Select(x => x.ProductId)
				: identity.Where(x => x.WarehouseId == warehouse.Id).Select(x => x.ProductId);
			result.AddRange(held.Select(x => (x, values.Name)));
		}

		return result;
	}

	private static async Task<IResult> WarehouseHistoryAsync(
		Guid warehouseId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		if (!await Warehouses(database, scope).AnyAsync(x => x.Id == warehouseId, cancellationToken))
		{
			return NotFound();
		}

		return TypedResults.Ok(await HistoryEntriesAsync(database, scope, WarehouseEntity, warehouseId, cancellationToken));
	}

	private static Task<IResult> CreateWarehouseAsync(
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] TradeDbContext trade,
		[FromServices] IStorageUsageRegistry usage,
		[FromServices] TimeProvider timeProvider,
		[FromServices] Infrastructure.Tenancy.CompanyAccessService companyAccess,
		CancellationToken cancellationToken) =>
		SaveWarehouseAsync(httpContext, database, trade, usage, timeProvider, companyAccess, warehouseId: null, cancellationToken);

	private static Task<IResult> UpdateWarehouseAsync(
		Guid warehouseId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] TradeDbContext trade,
		[FromServices] IStorageUsageRegistry usage,
		[FromServices] TimeProvider timeProvider,
		[FromServices] Infrastructure.Tenancy.CompanyAccessService companyAccess,
		CancellationToken cancellationToken) =>
		SaveWarehouseAsync(httpContext, database, trade, usage, timeProvider, companyAccess, warehouseId, cancellationToken);

	/// <summary>
	/// Creates or replaces a warehouse. A field that is absent from the request keeps its stored value, so the small
	/// "new warehouse" box of the center form only sends a code and a name.
	/// </summary>
	private static async Task<IResult> SaveWarehouseAsync(
		HttpContext httpContext,
		Data.DatabaseContext database,
		TradeDbContext trade,
		IStorageUsageRegistry usage,
		TimeProvider timeProvider,
		Infrastructure.Tenancy.CompanyAccessService companyAccess,
		Guid? warehouseId,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<SaveWarehouseRequest>(httpContext, MaxWarehouseSaveBytes);
		if (request is null)
		{
			return bodyError!;
		}

		if (request.PeriodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		await using var transaction = await SerializableAsync(database, scope, cancellationToken);
		await LockStorageAsync(database, scope, cancellationToken);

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

		var years = await WarehouseYears.LoadAsync(
			database, scope, tracked: true, itemsOf: [warehouseId ?? Guid.Empty], cancellationToken);
		var centerYears = await CenterYears.LoadAsync(database, scope, trackedCenterId: null, cancellationToken, trackAll: true);
		var centerIdentities = await CenterIdentitiesAsync(database, scope, cancellationToken);
		var current = warehouse is null ? null : years.Resolve(warehouse, scope.PeriodId);
		if (warehouse is not null && current is null)
		{
			return PeriodNotRecorded();
		}

		var stored = current?.Values;
		var items = current?.Items ?? [];
		var types = await WarehouseTypes(database, scope).ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);
		var (length, _) = await CodeLengthAsync(database, scope, warehouse: true, cancellationToken);
		var errors = new List<string>();

		var name = StorageCenterRules.Clean(request.Name);
		var nameKey = StorageCenterRules.NameKey(request.Name);
		if (name.Length is 0 or > StorageCenterRules.MaxName)
		{
			errors.Add("عنوان انبار را وارد کنید (حداکثر ۲۰۰ نویسه).");
		}

		var code = InventoryCodingRules.NormalizeCode(request.Code);
		var writesIdentity = warehouse is null || years.IsLatestOpen(scope.PeriodId);
		var others = await OtherWarehouseValuesAsync(
			database, scope, warehouseId, includeLaterYears: warehouse is null, cancellationToken);
		if (code.Length == 0 && warehouse is null)
		{
			var codes = await Warehouses(database, scope).Select(x => x.Code).ToListAsync(cancellationToken);
			codes.AddRange(others.Select(x => x.Code));
			code = StorageCenterRules.NextCode(codes.ToHashSet(), length) ?? string.Empty;
		}

		if (!StorageCenterRules.IsCode(code, length))
		{
			errors.Add($"کد انبار باید دقیقاً {Fa(length)} رقم و غیر صفر باشد.");
		}

		var currentStatus = stored?.Status ?? WarehouseStatus.Active;
		var status = request.Status is null ? currentStatus : ParseWarehouseStatus(request.Status);
		var reason = request.Status is null
			? stored?.StatusReason ?? string.Empty
			: StorageCenterRules.Clean(request.StatusReason);
		if (status is null)
		{
			errors.Add("وضعیت معتبر نیست.");
		}
		else if (status == WarehouseStatus.Active)
		{
			reason = string.Empty;
		}
		else if (reason.Length is 0 or > StorageCenterRules.MaxReason)
		{
			errors.Add("دلیل تغییر وضعیت را بنویسید (حداکثر ۵۰۰ نویسه).");
		}

		var type = stored?.Type ?? WarehouseType.Product;
		var customTypeId = stored?.CustomTypeId;
		if (request.Type is not null && !TryParseType(request.Type, types, out type, out customTypeId))
		{
			errors.Add("نوع انبار معتبر نیست.");
		}

		var stockControl = request.StockControl is null
			? stored?.StockControl ?? WarehouseStockControl.FollowSettings
			: (WarehouseStockControl)Array.IndexOf(StockControlKeys, request.StockControl);
		var negative = request.NegativeStock is null
			? stored?.NegativeStock ?? WarehouseNegativeStockPolicy.FollowSettings
			: (WarehouseNegativeStockPolicy)Array.IndexOf(NegativeStockKeys, request.NegativeStock);
		if (!Enum.IsDefined(stockControl) || !Enum.IsDefined(negative))
		{
			errors.Add("سیاست موجودی معتبر نیست.");
		}

		var gln = request.Gln is null ? warehouse?.Gln ?? string.Empty : StorageCenterRules.Digits(request.Gln);
		if (gln.Length > 0 && !IsGln(gln))
		{
			errors.Add("GLN باید ۱۳ رقم با رقم کنترل درست باشد.");
		}

		var external = request.ExternalCode is null ? warehouse?.ExternalCode ?? string.Empty : StorageCenterRules.Clean(request.ExternalCode);
		if (external.Length > 50)
		{
			errors.Add("کد در سیستم بیرونی حداکثر ۵۰ نویسه است.");
		}

		var tafsiliCode = request.TafsiliCode is null ? stored?.TafsiliCode ?? string.Empty : StorageCenterRules.Digits(request.TafsiliCode);
		var tafsiliTitle = request.TafsiliTitle is null ? stored?.TafsiliTitle ?? string.Empty : StorageCenterRules.Clean(request.TafsiliTitle);
		if (tafsiliCode.Length > 20 || !tafsiliCode.All(char.IsAsciiDigit) || tafsiliTitle.Length > StorageCenterRules.MaxName)
		{
			errors.Add("کد تفصیلی باید حداکثر ۲۰ رقم و عنوان آن حداکثر ۲۰۰ نویسه باشد.");
		}

		var currentCenter = current?.CenterId;
		var centerId = request.CenterSet ? request.StorageCenterId : currentCenter;
		var centerIds = new[] { currentCenter, centerId }.Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
		var centers = await Centers(database, scope).Where(x => centerIds.Contains(x.Id)).ToListAsync(cancellationToken);
		var centerNames = await CenterNamesAsync(database, scope, cancellationToken);
		if (centerId is not null && centerId != currentCenter
			&& !(centerIdentities.TryGetValue(centerId.Value, out var chosen)
				&& centerYears.Resolve(chosen, scope.PeriodId)?.Values.Status == StorageCenterStatus.Active))
		{
			errors.Add("مرکز نگهداری انتخاب‌شده پیدا نشد یا فعال نیست.");
		}

		var existingIds = items.Select(x => x.ProductId).ToHashSet();
		var wanted = request.Items?.Where(x => x is not null).ToList();
		if (wanted is not null)
		{
			if (wanted.Count > MaxWarehouseItems || wanted.Select(x => x.ProductId).Distinct().Count() != wanted.Count)
			{
				errors.Add("فهرست کالاها معتبر نیست.");
			}
			else if (wanted.Any(x => StorageCenterRules.Clean(x.Location).Length > 100
				|| x.MinQuantity is < 0 or > MaxQuantity || x.MaxQuantity is < 0 or > MaxQuantity
				|| x.MinQuantity > x.MaxQuantity))
			{
				errors.Add("محل کالا حداکثر ۱۰۰ نویسه است و حداقل و حداکثر نباید منفی یا وارونه باشند.");
			}
		}

		var notes = await database.WarehouseNotes
			.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && x.WarehouseId == warehouseId)
			.ToListAsync(cancellationToken);
		if (request.Notes is { } noteInputs)
		{
			if (noteInputs.Count > MaxNotes || noteInputs.Any(x => x is null
				|| StorageCenterRules.Clean(x.Title).Length is 0 or > 200 || (x.Text ?? string.Empty).Length > 2000
				|| (x.Id is { } id && notes.All(note => note.Id != id))))
			{
				errors.Add("هر یادداشت باید عنوان داشته باشد (حداکثر ۲۰۰ نویسه) و متن آن حداکثر ۲۰۰۰ نویسه باشد.");
			}
		}

		var messages = (request.Messages ?? []).Select(x => (x?.Text ?? string.Empty).Trim()).ToList();
		var messageCount = warehouse is null
			? 0
			: await database.WarehouseMessages.CountAsync(x => x.CompanyId == scope.CompanyId && x.WarehouseId == warehouse.Id, cancellationToken);
		if (messages.Any(x => x.Length is 0 or > 1000) || messageCount + messages.Count > MaxMessages)
		{
			errors.Add("هر پیام باید متن داشته باشد (حداکثر ۱۰۰۰ نویسه) و تعداد پیام‌ها محدود است.");
		}

		if (errors.Count > 0)
		{
			return Invalid(errors);
		}

		if ((status != currentStatus || reason != (stored?.StatusReason ?? string.Empty))
			&& !await companyAccess.HasPermissionAsync(scope.UserId, scope.CompanyId, WarehouseDeactivatePermission, cancellationToken))
		{
			return Problem(StatusCodes.Status403Forbidden, "warehouse_deactivate_forbidden", "شما مجوز تغییر وضعیت انبار را ندارید.");
		}

		// Moving or detaching a warehouse changes the old center, which the warehouse permission alone does not cover.
		if (currentCenter is not null && centerId != currentCenter
			&& !await companyAccess.HasPermissionAsync(scope.UserId, scope.CompanyId, EditPermission, cancellationToken))
		{
			return Problem(StatusCodes.Status403Forbidden, "storage_center_edit_forbidden",
				"تغییر یا برداشتن مرکز نگهداری انبار به مجوز ویرایش مراکز نگهداری نیاز دارد.");
		}

		var added = wanted?.Where(x => !existingIds.Contains(x.ProductId)).Select(x => x.ProductId).ToList() ?? [];
		if (added.Count > 0)
		{
			if (!await companyAccess.HasPermissionAsync(scope.UserId, scope.CompanyId, TradePermissionCodes.FormView("product"), cancellationToken))
			{
				return ProductsForbidden();
			}

			var known = await trade.Products.CountAsync(
				x => x.TenantId == scope.TenantId && x.CompanyId == scope.CompanyId && !x.IsDeleted && added.Contains(x.Id),
				cancellationToken);
			if (known != added.Count)
			{
				return Invalid(["کالای انتخاب‌شده پیدا نشد."]);
			}
		}

		if (warehouse is not null && (centerId != currentCenter || (status == WarehouseStatus.Inactive && status != currentStatus))
			&& (await usage.GetUsedWarehousesAsync(scope.TenantId, scope.CompanyId, [warehouse.Id], cancellationToken)).Count > 0)
		{
			return Problem(StatusCodes.Status409Conflict, "storage_warehouse_in_use",
				"انباری که موجودی یا سند دارد غیرفعال یا از مرکز جدا نمی‌شود.");
		}

		if (stored is not null && stored.Code != code && years.UsedByOtherPeriods(warehouse!.Id, scope.PeriodId))
		{
			return Problem(StatusCodes.Status409Conflict, "storage_code_locked",
				"انبار در سال مالی دیگری هم ثبت است و کد آن قابل تغییر نیست.");
		}

		if (others.Any(x => x.Code == code || x.NormalizedName == nameKey)
			|| (writesIdentity && await Warehouses(database, scope)
				.AnyAsync(x => x.Id != warehouseId && (x.Code == code || x.NormalizedName == nameKey), cancellationToken)))
		{
			return Problem(StatusCodes.Status409Conflict, "storage_duplicate_warehouse", "انبار دیگری همین کد یا عنوان را دارد.");
		}

		// The centre form sends its whole list back, so a centre over the limit could no longer be saved.
		if (centerId is { } target && centerId != currentCenter
			&& (await CentersOfWarehousesAsync(database, scope, cancellationToken)).Count(x => x.Value == target)
				>= StorageCenterRules.MaxWarehouses)
		{
			return Invalid(["تعداد انبارهای این مرکز به سقف مجاز رسیده است."]);
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		var create = warehouse is null;
		var before = current is null
			? []
			: Snapshot(current.Values, warehouse!, types, centerNames, currentCenter, items.Count, notes.Count);
		if (warehouse is null)
		{
			warehouse = new Warehouse
			{
				TenantId = scope.TenantId,
				CompanyId = scope.CompanyId,
				CreatedAtUtc = now,
				CreatedByUserId = scope.UserId,
			};
			database.Warehouses.Add(warehouse);
		}

		var year = create
			? years.Create(database, warehouse, scope.PeriodId)
			: years.PrepareWrite(database, centerYears, centerIdentities, warehouse, scope.PeriodId)!;
		var values = year.Values;
		values.Code = code;
		values.Name = name;
		values.NormalizedName = nameKey;
		values.Status = status!.Value;
		values.StatusReason = reason;
		if (values.CustomTypeId != customTypeId || values.CustomTypeTitle.Length == 0)
		{
			values.CustomTypeTitle = customTypeId is { } custom ? types.GetValueOrDefault(custom, string.Empty) : string.Empty;
		}

		values.Type = type;
		values.CustomTypeId = customTypeId;
		values.StockControl = stockControl;
		values.NegativeStock = negative;
		values.BlocksSales = request.Sellable is { } sellable ? !sellable : values.BlocksSales;
		values.TafsiliCode = tafsiliCode;
		values.TafsiliTitle = tafsiliTitle;
		values.UpdatedAtUtc = now;
		values.UpdatedByUserId = scope.UserId;
		if (create)
		{
			values.CreatedAtUtc = now;
			values.CreatedByUserId = scope.UserId;
		}

		// Not yearly: one value for the warehouse, whatever year it is edited from.
		warehouse.Gln = gln;
		warehouse.ExternalCode = external;
		warehouse.StartDate = request.StartDateSet ? request.StartDate : warehouse.StartDate;
		warehouse.UpdatedAtUtc = now;
		warehouse.UpdatedByUserId = scope.UserId;
		if (!create)
		{
			// Always write the root row, so its rowversion is checked even when only the year changed.
			database.Entry(warehouse).Property(x => x.UpdatedAtUtc).IsModified = true;
		}

		if (centerId != currentCenter)
		{
			if (centerId is { } joined)
			{
				centerYears.Own(database, centerIdentities[joined], scope.PeriodId);
			}

			// The dock links belong to the old center. Both centers are stamped, so a center form opened before this
			// change is refused instead of undoing it.
			year = years.Assign(database, warehouse, year, centerId, []);
			foreach (var center in centers)
			{
				center.UpdatedAtUtc = now;
				center.UpdatedByUserId = scope.UserId;
			}
		}

		if (wanted is not null)
		{
			year = years.SetItems(database, warehouse, year, wanted
				.Select(x => new ItemValues(x.ProductId, StorageCenterRules.Clean(x.Location), x.MinQuantity, x.MaxQuantity))
				.ToList());
		}

		if (writesIdentity)
		{
			await SyncIdentityAsync(database, warehouse, year, cancellationToken);
		}

		var itemCount = year.Items.Count;

		var noteCount = notes.Count;
		if (request.Notes is { } updatedNotes)
		{
			foreach (var note in notes.Where(x => updatedNotes.All(input => input.Id != x.Id)))
			{
				database.WarehouseNotes.Remove(note);
			}

			foreach (var input in updatedNotes)
			{
				var note = notes.SingleOrDefault(x => x.Id == input.Id);
				if (note is null)
				{
					note = new WarehouseNote
					{
						TenantId = scope.TenantId,
						CompanyId = scope.CompanyId,
						WarehouseId = warehouse.Id,
						CreatedAtUtc = now,
						CreatedByUserId = scope.UserId,
					};
					database.WarehouseNotes.Add(note);
				}

				note.Title = StorageCenterRules.Clean(input.Title);
				note.Text = (input.Text ?? string.Empty).Trim();
				note.IsPinned = input.IsPinned;
			}

			noteCount = updatedNotes.Count;
		}

		foreach (var text in messages)
		{
			database.WarehouseMessages.Add(new WarehouseMessage
			{
				TenantId = scope.TenantId,
				CompanyId = scope.CompanyId,
				WarehouseId = warehouse.Id,
				Text = text,
				CreatedAtUtc = now,
				CreatedByUserId = scope.UserId,
			});
		}

		var after = Snapshot(values, warehouse, types, centerNames, year.CenterId, itemCount, noteCount);
		var changes = after
			.Where(x => before.GetValueOrDefault(x.Key, string.Empty) != x.Value)
			.Select(x => new FieldChange(x.Key, before.GetValueOrDefault(x.Key, string.Empty), x.Value))
			.ToList();
		if (changes.Count > 0 || create)
		{
			AddHistory(database, httpContext, scope, WarehouseEntity, warehouse.Id,
				create ? "WarehouseCreated" : "WarehouseUpdated", now, changes);
		}

		if (await TrySaveAsync(database, cancellationToken) is { } failure)
		{
			return failure;
		}

		if (transaction is not null)
		{
			await transaction.CommitAsync(cancellationToken);
		}

		database.ChangeTracker.Clear();
		return await WarehouseDetailAsync(database, trade, usage, companyAccess, scope, warehouse.Id, cancellationToken);
	}

	private static Dictionary<string, string> Snapshot(
		WarehousePeriodSettings x, Warehouse identity, IReadOnlyDictionary<Guid, string> types,
		IReadOnlyDictionary<Guid, string> centers, Guid? centerId, int items, int notes) => new()
		{
			["کد"] = x.Code,
			["عنوان"] = x.Name,
			["وضعیت"] = StatusTitle(x.Status),
			["دلیل وضعیت"] = x.StatusReason,
			["نوع"] = TypeTitleOf(x, types),
			["مرکز نگهداری"] = centerId is { } id ? centers.GetValueOrDefault(id, string.Empty) : string.Empty,
			["GLN"] = identity.Gln,
			["کد بیرونی"] = identity.ExternalCode,
			["تاریخ شروع"] = identity.StartDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
			["کنترل موجودی"] = StockControlKeys[(int)x.StockControl],
			["موجودی منفی"] = NegativeStockKeys[(int)x.NegativeStock],
			["قابل فروش"] = x.BlocksSales ? "خیر" : "بله",
			["تفصیلی"] = $"{x.TafsiliCode} {x.TafsiliTitle}".Trim(),
			["تعداد کالا"] = Fa(items),
			["تعداد یادداشت"] = Fa(notes),
		};

	private static async Task<IResult> ChangeWarehouseStatusAsync(
		Guid warehouseId,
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

		await using var transaction = await SerializableAsync(database, scope, cancellationToken);
		await LockStorageAsync(database, scope, cancellationToken);
		var warehouse = await Warehouses(database, scope).SingleOrDefaultAsync(x => x.Id == warehouseId, cancellationToken);
		if (warehouse is null)
		{
			return NotFound();
		}

		if (!TryDecode(request.RowVersion, out var version) || !version.SequenceEqual(warehouse.RowVersion))
		{
			return Conflict();
		}

		var years = await WarehouseYears.LoadAsync(database, scope, tracked: true, itemsOf: [warehouseId], cancellationToken);
		if (years.Resolve(warehouse, scope.PeriodId) is not { } current)
		{
			return PeriodNotRecorded();
		}

		var status = ParseWarehouseStatus(request.Status);
		var reason = StorageCenterRules.Clean(request.Reason);
		if (status is null)
		{
			return Invalid(["وضعیت معتبر نیست."]);
		}

		if (status == WarehouseStatus.Active)
		{
			reason = string.Empty;
		}
		else if (reason.Length is 0 or > StorageCenterRules.MaxReason)
		{
			return Invalid(["دلیل تغییر وضعیت را بنویسید (حداکثر ۵۰۰ نویسه)."]);
		}

		if (status == WarehouseStatus.Inactive
			&& (await usage.GetUsedWarehousesAsync(scope.TenantId, scope.CompanyId, [warehouseId], cancellationToken)).Count > 0)
		{
			return Problem(StatusCodes.Status409Conflict, "storage_warehouse_in_use", "انبار موجودی یا سند دارد و غیرفعال نمی‌شود.");
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		AddHistory(database, httpContext, scope, WarehouseEntity, warehouse.Id, "WarehouseStatusChanged", now,
		[
			new FieldChange("وضعیت", StatusTitle(current.Values.Status), StatusTitle(status.Value)),
			new FieldChange("دلیل وضعیت", current.Values.StatusReason, reason),
		]);
		var centerYears = await CenterYears.LoadAsync(database, scope, trackedCenterId: null, cancellationToken, trackAll: true);
		var year = years.PrepareWrite(
			database, centerYears, await CenterIdentitiesAsync(database, scope, cancellationToken), warehouse, scope.PeriodId)!;
		year.Values.Status = status.Value;
		year.Values.StatusReason = reason;
		year.Values.UpdatedAtUtc = now;
		year.Values.UpdatedByUserId = scope.UserId;
		warehouse.UpdatedAtUtc = now;
		warehouse.UpdatedByUserId = scope.UserId;
		database.Entry(warehouse).Property(x => x.UpdatedAtUtc).IsModified = true;
		if (years.IsLatestOpen(scope.PeriodId))
		{
			warehouse.Status = status.Value;
			warehouse.StatusReason = reason;
		}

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

	private static async Task<IResult> DeleteWarehouseAsync(
		Guid warehouseId,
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
		await LockStorageAsync(database, scope, cancellationToken);
		var warehouse = await Warehouses(database, scope).SingleOrDefaultAsync(x => x.Id == warehouseId, cancellationToken);
		if (warehouse is null)
		{
			return NotFound();
		}

		if (!TryDecode(request.RowVersion, out var version) || !version.SequenceEqual(warehouse.RowVersion))
		{
			return Conflict();
		}

		var years = await WarehouseYears.LoadAsync(database, scope, tracked: true, itemsOf: [warehouseId], cancellationToken);
		if (years.Resolve(warehouse, scope.PeriodId) is not { } current)
		{
			return PeriodNotRecorded();
		}

		// Deleting the identity would also erase what the other years show.
		if (years.UsedByOtherPeriods(warehouseId, scope.PeriodId))
		{
			return Problem(StatusCodes.Status409Conflict, "storage_warehouse_in_other_period",
				"انبار در سال مالی دیگری هم ثبت است و حذف نمی‌شود؛ می‌توانید آن را غیرفعال کنید.");
		}

		var blockers = new List<string>();
		if ((await usage.GetUsedWarehousesAsync(scope.TenantId, scope.CompanyId, [warehouseId], cancellationToken)).Count > 0)
		{
			blockers.Add("موجودی یا سند");
		}

		if (current.Items.Count > 0 || await database.InventoryGoodsItems.AnyAsync(
			x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && !x.IsRemoved
				&& x.Stock.Contains(warehouseId.ToString()), cancellationToken))
		{
			blockers.Add("کالا");
		}

		if (current.Links.Count > 0)
		{
			blockers.Add("اتصال به جایگاه");
		}

		if (current.Values.TafsiliCode.Length > 0 || current.Values.TafsiliTitle.Length > 0)
		{
			blockers.Add("تفصیلی");
		}

		if (await database.WarehouseNotes.AnyAsync(x => x.CompanyId == scope.CompanyId && x.WarehouseId == warehouseId, cancellationToken)
			|| await database.WarehouseMessages.AnyAsync(x => x.CompanyId == scope.CompanyId && x.WarehouseId == warehouseId, cancellationToken)
			|| await WarehouseFiles(database, scope).AnyAsync(x => x.WarehouseId == warehouseId, cancellationToken))
		{
			blockers.Add("سابقه (یادداشت، گفتگو یا پیوست)");
		}

		if (blockers.Count > 0)
		{
			return Problem(StatusCodes.Status409Conflict, "storage_warehouse_in_use",
				$"انبار دارای {string.Join(" و ", blockers)} است و حذف نمی‌شود.");
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		AddHistory(database, httpContext, scope, WarehouseEntity, warehouse.Id, "WarehouseDeleted", now,
			[new FieldChange("انبار", $"{current.Values.Code} - {current.Values.Name}", string.Empty)]);
		if (current.CenterId is { } centerId
			&& await Centers(database, scope).SingleOrDefaultAsync(x => x.Id == centerId, cancellationToken) is { } center)
		{
			center.UpdatedAtUtc = now;
			center.UpdatedByUserId = scope.UserId;
		}

		years.Remove(database, current);
		database.Warehouses.Remove(warehouse);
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

	private static async Task<IResult> CreateWarehouseTypeAsync(
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<CreateWarehouseTypeRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		if (request.PeriodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		var name = StorageCenterRules.Clean(request.Name);
		var key = StorageCenterRules.NameKey(request.Name);
		if (name.Length is 0 or > 100)
		{
			return Invalid(["عنوان نوع انبار را وارد کنید (حداکثر ۱۰۰ نویسه)."]);
		}

		if (TypeTitles.Any(x => StorageCenterRules.NameKey(x) == key)
			|| await WarehouseTypes(database, scope).AnyAsync(x => x.NormalizedName == key, cancellationToken))
		{
			return Problem(StatusCodes.Status409Conflict, "storage_duplicate_warehouse_type", "این نوع انبار از قبل هست.");
		}

		if (await WarehouseTypes(database, scope).CountAsync(cancellationToken) >= MaxWarehouseTypes)
		{
			return Invalid(["تعداد نوع‌های انبار به حد مجاز رسیده است."]);
		}

		var type = new InventoryWarehouseType { TenantId = scope.TenantId, CompanyId = scope.CompanyId, Name = name, NormalizedName = key };
		database.InventoryWarehouseTypes.Add(type);
		Audit(database, httpContext, scope, "InventoryWarehouseType", type.Id, "WarehouseTypeCreated", timeProvider, name);
		return await TrySaveAsync(database, cancellationToken)
			?? TypedResults.Ok(new WarehouseTypeOption(CustomTypePrefix + type.Id, type.Name));
	}

	private static async Task<IResult> ItemCatalogAsync(
		HttpContext httpContext,
		[FromServices] TradeDbContext trade,
		[FromServices] Infrastructure.Tenancy.CompanyAccessService companyAccess,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<ItemCatalogRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		if (!await companyAccess.HasPermissionAsync(scope.UserId, scope.CompanyId, TradePermissionCodes.FormView("product"), cancellationToken))
		{
			return ProductsForbidden();
		}

		var search = StorageCenterRules.Clean(request.Search);
		if (search.Length > 100)
		{
			return Invalid(["عبارت جستجو طولانی است."]);
		}

		var query = trade.Products.AsNoTracking()
			.Where(x => x.TenantId == scope.TenantId && x.CompanyId == scope.CompanyId && !x.IsDeleted && x.IsActive);
		if (search.Length > 0)
		{
			query = query.Where(x => x.Code.Contains(search) || x.Name.Contains(search));
		}

		var total = await query.CountAsync(cancellationToken);
		var rows = await query.OrderBy(x => x.Code).Take(MaxCatalogRows)
			.Select(x => new CatalogItem(x.Id, x.Code, x.Name, x.ProductGroupCode ?? string.Empty))
			.ToListAsync(cancellationToken);
		return TypedResults.Ok(new ItemCatalogResponse(rows, total));
	}

	/// <summary>
	/// Adds products to several warehouses at once. Pairs that already exist are skipped. A row names its product by id
	/// (chosen from the catalog) or by code (pasted or read from a sheet); unknown codes are reported and nothing of
	/// an unknown row is written.
	/// </summary>
	private static async Task<IResult> AssignItemsAsync(
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] TradeDbContext trade,
		[FromServices] TimeProvider timeProvider,
		[FromServices] Infrastructure.Tenancy.CompanyAccessService companyAccess,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<AssignItemsRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		if (request.PeriodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		if (!await companyAccess.HasPermissionAsync(scope.UserId, scope.CompanyId, TradePermissionCodes.FormView("product"), cancellationToken))
		{
			return ProductsForbidden();
		}

		var warehouseIds = (request.WarehouseIds ?? []).Distinct().ToList();
		var inputs = (request.Items ?? []).Where(x => x is not null).ToList();
		if (warehouseIds.Count == 0 || inputs.Count == 0 || (long)warehouseIds.Count * inputs.Count > MaxItemAssignments
			|| inputs.Any(x => StorageCenterRules.Clean(x.Location).Length > 100 || (x.Code ?? string.Empty).Length > 64))
		{
			return Invalid([$"دست‌کم یک کالا و یک انبار انتخاب کنید (حداکثر {Fa(MaxItemAssignments)} ارتباط در هر بار)."]);
		}

		await using var transaction = await SerializableAsync(database, scope, cancellationToken);
		await LockStorageAsync(database, scope, cancellationToken);
		var targets = await Warehouses(database, scope).Where(x => warehouseIds.Contains(x.Id)).ToListAsync(cancellationToken);
		var years = await WarehouseYears.LoadAsync(database, scope, tracked: true, itemsOf: warehouseIds, cancellationToken);
		var states = targets.ToDictionary(x => x.Id, x => years.Resolve(x, scope.PeriodId));
		if (targets.Count != warehouseIds.Count
			|| states.Values.Any(x => x is null || x.Values.Status == WarehouseStatus.Inactive))
		{
			return Invalid(["انبار انتخاب‌شده پیدا نشد یا غیرفعال است."]);
		}

		var ids = inputs.Where(x => x.ProductId != null).Select(x => x.ProductId!.Value).ToList();
		var codes = inputs.Where(x => x.ProductId == null).Select(x => (x.Code ?? string.Empty).Trim()).ToList();
		var products = await trade.Products.AsNoTracking()
			.Where(x => x.TenantId == scope.TenantId && x.CompanyId == scope.CompanyId && !x.IsDeleted
				&& (ids.Contains(x.Id) || codes.Contains(x.Code)))
			.Select(x => new { x.Id, x.Code })
			.ToListAsync(cancellationToken);
		var byId = products.ToDictionary(x => x.Id);
		var byCode = products.GroupBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
			.ToDictionary(x => x.Key, x => x.First().Id, StringComparer.OrdinalIgnoreCase);

		var unknown = new List<string>();
		var chosen = new Dictionary<Guid, string>();
		foreach (var input in inputs)
		{
			Guid? productId = input.ProductId is { } id
				? byId.ContainsKey(id) ? id : null
				: byCode.TryGetValue((input.Code ?? string.Empty).Trim(), out var found) ? found : null;
			if (productId is null)
			{
				unknown.Add(input.Code ?? string.Empty);
			}
			else
			{
				chosen.TryAdd(productId.Value, StorageCenterRules.Clean(input.Location));
			}
		}

		var existing = states.SelectMany(x => x.Value!.Items.Select(item => (x.Key, item.ProductId))).ToHashSet();
		var counts = states.ToDictionary(x => x.Key, x => x.Value!.Items.Count);
		var centerYears = await CenterYears.LoadAsync(database, scope, trackedCenterId: null, cancellationToken, trackAll: true);
		var centerIdentities = await CenterIdentitiesAsync(database, scope, cancellationToken);
		var now = timeProvider.GetUtcNow().UtcDateTime;
		var added = 0;
		var skipped = 0;
		foreach (var warehouse in targets)
		{
			var before = counts.GetValueOrDefault(warehouse.Id);
			var here = new List<ItemValues>();
			foreach (var (productId, location) in chosen)
			{
				if (existing.Contains((warehouse.Id, productId)))
				{
					skipped++;
					continue;
				}

				here.Add(new ItemValues(productId, location, null, null));
			}

			added += here.Count;
			if (before + here.Count > MaxWarehouseItems)
			{
				return Invalid([$"تعداد کالاهای انبار «{states[warehouse.Id]!.Values.Name}» از حد مجاز بیشتر می‌شود."]);
			}

			if (here.Count > 0 && !request.Preview)
			{
				var year = years.PrepareWrite(database, centerYears, centerIdentities, warehouse, scope.PeriodId)!;
				year = years.SetItems(database, warehouse, year,
				[
					.. year.Items.Select(x => new ItemValues(x.ProductId, x.Location, x.MinQuantity, x.MaxQuantity)),
					.. here,
				]);
				if (years.IsLatestOpen(scope.PeriodId))
				{
					await SyncIdentityAsync(database, warehouse, year, cancellationToken);
				}

				// Stamping the warehouse makes a form opened before this change reload instead of removing the new items.
				warehouse.UpdatedAtUtc = now;
				warehouse.UpdatedByUserId = scope.UserId;
				AddHistory(database, httpContext, scope, WarehouseEntity, warehouse.Id, "WarehouseItemsAdded", now,
					[new FieldChange("تعداد کالا", Fa(before), Fa(before + here.Count))]);
			}
		}

		if (!request.Preview)
		{
			if (await TrySaveAsync(database, cancellationToken) is { } failure)
			{
				return failure;
			}

			if (transaction is not null)
			{
				await transaction.CommitAsync(cancellationToken);
			}
		}

		return TypedResults.Ok(new AssignItemsResponse(added, skipped, unknown));
	}

	private static async Task<IResult> ExportAsync(
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromQuery] Guid[]? id,
		[FromQuery] Guid[]? except,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (rows, _) = await WarehouseRowsAsync(database, scope, cancellationToken);
		if (id is { Length: > 0 })
		{
			var chosen = id.ToHashSet();
			rows = rows.Where(x => chosen.Contains(x.Id)).ToList();
		}

		// A long filtered list is named by what it leaves out, so the address stays short.
		if (except is { Length: > 0 })
		{
			var left = except.ToHashSet();
			rows = rows.Where(x => !left.Contains(x.Id)).ToList();
		}

		var content = WarehouseWorkbook.Write("انبارها",
			["کد", "عنوان", "نوع", "مرکز نگهداری", "تعداد کالا", "وضعیت", "دلیل وضعیت", "کد در سیستم بیرونی", "GLN"],
			rows.Select(x => (IReadOnlyList<string>)
				[x.Code, x.Name, x.TypeTitle, x.CenterName, Fa(x.ItemCount), StatusTitle(ParseWarehouseStatus(x.Status)!.Value),
					x.StatusReason, x.ExternalCode, x.Gln]));
		return TypedResults.File(content, WarehouseWorkbook.ContentType, "warehouses.xlsx");
	}

	/// <summary>Excel turns a typed «01» into 1, so a short all-digit code gets its leading zeros back.</summary>
	private static string PaddedCode(string cell, int length)
	{
		var code = InventoryCodingRules.NormalizeCode(cell);
		return code.Length > 0 && code.All(char.IsAsciiDigit) ? code.PadLeft(length, '0') : code;
	}

	/// <summary>Only the kind of failure is written: the message of a parser can quote the file.</summary>
	private static void LogUnreadableWorkbook(ILoggerFactory factory, Exception failure) =>
		UnreadableWorkbook(factory.CreateLogger("Server.Api.Inventory.ExcelImport"), failure.GetType().Name, null);

	private static readonly Action<ILogger, string, Exception?> UnreadableWorkbook =
		LoggerMessage.Define<string>(LogLevel.Warning, new EventId(1, "UnreadableWorkbook"), "An imported workbook could not be read ({FailureType}).");

	private static IResult ImportTemplate() =>
		TypedResults.File(WarehouseWorkbook.Write("انبارها", ExcelHeaders, []), WarehouseWorkbook.ContentType, "warehouses-template.xlsx");

	/// <summary>Creates the warehouses of a sheet built on the template; one bad row rejects the whole file.</summary>
	private static async Task<IResult> ImportAsync(
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] ILoggerFactory loggerFactory,
		[FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken)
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

		var sheet = WarehouseWorkbook.ReadTemplate(request.Content ?? [], ExcelHeaders, out var wrongHeader,
			failure => LogUnreadableWorkbook(loggerFactory, failure));
		if (wrongHeader)
		{
			return Invalid(["سرستون‌های فایل با الگو یکی نیست؛ فایل الگوی همین فهرست را دریافت و پر کنید."]);
		}

		if (sheet is null || sheet.Count == 0)
		{
			return Invalid([$"فایل Excel خوانده نشد؛ از فایل الگو استفاده کنید (حداکثر {Fa(WarehouseWorkbook.MaxRows)} ردیف)."]);
		}

		await using var transaction = await SerializableAsync(database, scope, cancellationToken);
		await LockStorageAsync(database, scope, cancellationToken);
		var (length, _) = await CodeLengthAsync(database, scope, warehouse: true, cancellationToken);
		var existing = await Warehouses(database, scope).Select(x => new { x.Code, x.NormalizedName }).ToListAsync(cancellationToken);
		var codes = existing.Select(x => x.Code).ToHashSet();
		var names = existing.Select(x => x.NormalizedName).ToHashSet();
		var shownValues = await OtherWarehouseValuesAsync(database, scope, except: null, includeLaterYears: true, cancellationToken);
		codes.UnionWith(shownValues.Select(x => x.Code));
		names.UnionWith(shownValues.Select(x => x.NormalizedName));
		var years = await WarehouseYears.LoadAsync(database, scope, tracked: true, itemsOf: [], cancellationToken);
		var centerYears = await CenterYears.LoadAsync(database, scope, trackedCenterId: null, cancellationToken, trackAll: true);
		var centerIdentities = await CenterIdentitiesAsync(database, scope, cancellationToken);
		var centers = (await Centers(database, scope).ToListAsync(cancellationToken))
			.Select(x => (Center: x, Values: centerYears.Resolve(centerIdentities[x.Id], scope.PeriodId)?.Values))
			.Where(x => x.Values?.Status == StorageCenterStatus.Active)
			.ToList();
		var types = await WarehouseTypes(database, scope).ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);
		var typeKeys = TypeTitles.Select((title, index) => (Key: StorageCenterRules.NameKey(title), Type: (WarehouseType)index, Custom: (Guid?)null))
			.Concat(types.Select(x => (Key: StorageCenterRules.NameKey(x.Value), Type: WarehouseType.Product, Custom: (Guid?)x.Key)))
			.ToList();
		// Explicit codes are reserved first, so an automatic code never takes one that a later row asks for.
		var explicitCodes = sheet.Select(x => PaddedCode(x.Cells[0], length)).Where(x => x.Length > 0).ToHashSet();

		var linked = (await CentersOfWarehousesAsync(database, scope, cancellationToken)).Values.OfType<Guid>()
			.GroupBy(x => x).ToDictionary(x => x.Key, x => x.Count());

		var errors = new List<string>();
		var now = timeProvider.GetUtcNow().UtcDateTime;
		foreach (var (line, cells) in sheet)
		{
			var problems = new List<string>();
			var name = StorageCenterRules.Clean(cells[1]);
			var nameKey = StorageCenterRules.NameKey(cells[1]);
			if (name.Length is 0 or > StorageCenterRules.MaxName)
			{
				problems.Add("عنوان خالی یا طولانی است");
			}
			else if (!names.Add(nameKey))
			{
				problems.Add("عنوان تکراری است");
			}

			var code = PaddedCode(cells[0], length);
			if (code.Length == 0)
			{
				code = StorageCenterRules.NextCode(codes.Union(explicitCodes).ToHashSet(), length) ?? string.Empty;
			}

			if (!StorageCenterRules.IsCode(code, length))
			{
				problems.Add($"کد باید {Fa(length)} رقم باشد");
			}
			else if (!codes.Add(code))
			{
				problems.Add("کد تکراری است");
			}

			var type = typeKeys.FirstOrDefault(x => x.Key == StorageCenterRules.NameKey(cells[2]));
			if (cells[2].Length > 0 && type.Key is null)
			{
				problems.Add("نوع انبار تعریف نشده است");
			}

			var centerCode = InventoryCodingRules.NormalizeCode(cells[3]);
			// Excel drops leading zeros of a typed number, so the codes are compared without them as well.
			var match = centers.FirstOrDefault(x => x.Values!.Code == centerCode);
			if (match.Center is null)
			{
				match = centers.FirstOrDefault(x => x.Values!.Code.TrimStart('0') == centerCode.TrimStart('0'));
			}

			var center = centerCode.Length > 0 ? match.Center : null;
			if (centerCode.Length > 0 && center is null)
			{
				problems.Add("مرکز نگهداری فعالی با این کد نیست");
			}

			if (center is not null)
			{
				linked[center.Id] = linked.GetValueOrDefault(center.Id) + 1;
				if (linked[center.Id] > StorageCenterRules.MaxWarehouses)
				{
					problems.Add("تعداد انبارهای این مرکز از سقف مجاز بیشتر می‌شود");
				}
			}

			var external = StorageCenterRules.Clean(cells[4]);
			if (external.Length > 50)
			{
				problems.Add("کد بیرونی طولانی است");
			}

			if (problems.Count > 0)
			{
				errors.Add($"ردیف {Fa(line)}: {string.Join("، ", problems)}");
				continue;
			}

			var warehouse = new Warehouse
			{
				TenantId = scope.TenantId,
				CompanyId = scope.CompanyId,
				Code = code,
				Name = name,
				NormalizedName = nameKey,
				Type = type.Key is null ? WarehouseType.Product : type.Type,
				CustomTypeId = type.Key is null ? null : type.Custom,
				StorageCenterId = center?.Id,
				ExternalCode = external,
				CreatedAtUtc = now,
				CreatedByUserId = scope.UserId,
				UpdatedAtUtc = now,
				UpdatedByUserId = scope.UserId,
			};
			database.Warehouses.Add(warehouse);
			var year = years.Create(database, warehouse, scope.PeriodId);
			year.Values.CustomTypeTitle = warehouse.CustomTypeId is { } custom ? types.GetValueOrDefault(custom, string.Empty) : string.Empty;
			if (center is not null)
			{
				centerYears.Own(database, centerIdentities[center.Id], scope.PeriodId);
				years.Assign(database, warehouse, year, center.Id, []);
				center.UpdatedAtUtc = now;
				center.UpdatedByUserId = scope.UserId;
			}

			AddHistory(database, httpContext, scope, WarehouseEntity, warehouse.Id, "WarehouseImported", now,
				[new FieldChange("انبار", string.Empty, $"{code} - {name}")]);
		}

		if (errors.Count > 0)
		{
			return Invalid(errors.Take(20).ToList());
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

	private static async Task<IResult> DownloadWarehouseAttachmentAsync(
		Guid warehouseId,
		Guid attachmentId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database, [FromServices] Infrastructure.Files.FileService files,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var file = await WarehouseFiles(database, scope).AsNoTracking()
			.SingleOrDefaultAsync(x => x.Id == attachmentId && x.WarehouseId == warehouseId, cancellationToken);
		// Always a download with a neutral type, so an uploaded file is never rendered by the browser.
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

	private static async Task<IResult> UploadWarehouseAttachmentAsync(
		Guid warehouseId,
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

		await using var transaction = await SerializableAsync(database, scope, cancellationToken);
		if (!await Warehouses(database, scope).AnyAsync(x => x.Id == warehouseId, cancellationToken))
		{
			return NotFound();
		}

		var uploadId = request.UploadId is { } given && given != Guid.Empty ? given : (Guid?)null;
		if (uploadId is { } repeated
			&& await WarehouseFiles(database, scope).AnyAsync(x => x.Id == repeated && x.WarehouseId == warehouseId, cancellationToken))
		{
			return TypedResults.NoContent();
		}

		// After the retry is recognised: a file accepted by an earlier version must still be acknowledged.
		if (Infrastructure.Files.FileContentRules.Reject(fileName, content) is { } refused)
		{
			return Invalid([refused]);
		}

		if (await WarehouseFiles(database, scope).CountAsync(x => x.WarehouseId == warehouseId, cancellationToken) >= MaxAttachments)
		{
			return Problem(StatusCodes.Status409Conflict, "storage_attachment_limit", "تعداد پیوست‌های این انبار به حد مجاز رسیده است.");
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
		var attachment = new WarehouseAttachment
		{
			TenantId = scope.TenantId,
			CompanyId = scope.CompanyId,
			WarehouseId = warehouseId,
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

		database.WarehouseAttachments.Add(attachment);
		AddHistory(database, httpContext, scope, WarehouseEntity, warehouseId, "WarehouseAttachmentAdded", now,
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

	private static async Task<IResult> DeleteWarehouseAttachmentAsync(
		Guid warehouseId,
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

		var file = await WarehouseFiles(database, scope)
			.SingleOrDefaultAsync(x => x.Id == attachmentId && x.WarehouseId == warehouseId, cancellationToken);
		if (file is null)
		{
			return NotFound();
		}

		await Infrastructure.Files.FileService.ReleaseAsync(database, scope.TenantId, scope.CompanyId, file.StoredFileId,
			timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
		database.WarehouseAttachments.Remove(file);
		AddHistory(database, httpContext, scope, WarehouseEntity, warehouseId, "WarehouseAttachmentRemoved",
			timeProvider.GetUtcNow().UtcDateTime, [new FieldChange("پیوست‌ها", file.FileName, string.Empty)]);
		return await TrySaveAsync(database, cancellationToken) ?? TypedResults.NoContent();
	}

	private static bool TryParseType(
		string key, IReadOnlyDictionary<Guid, string> custom, out WarehouseType type, out Guid? customTypeId)
	{
		type = WarehouseType.Product;
		customTypeId = null;
		if (key.StartsWith(CustomTypePrefix, StringComparison.Ordinal))
		{
			if (Guid.TryParse(key[CustomTypePrefix.Length..], out var id) && custom.ContainsKey(id))
			{
				customTypeId = id;
				return true;
			}

			return false;
		}

		var index = Array.IndexOf(TypeKeys, key);
		type = index < 0 ? WarehouseType.Product : (WarehouseType)index;
		return index >= 0;
	}

	private static string TypeKeyOf(WarehousePeriodSettings x) =>
		x.CustomTypeId is { } id ? CustomTypePrefix + id : TypeKeys[(int)x.Type];

	/// <summary>The custom type title of that year; rows read from the identity carry none and take the current one.</summary>
	private static string TypeTitleOf(WarehousePeriodSettings x, IReadOnlyDictionary<Guid, string> custom) =>
		x.CustomTypeId is not { } id ? TypeTitles[(int)x.Type]
		: x.CustomTypeTitle.Length > 0 ? x.CustomTypeTitle : custom.GetValueOrDefault(id, string.Empty);

	/// <summary>
	/// Warehouse writes change what a center shows, so both kinds of record take their turn, always in this order.
	/// </summary>
	private static async Task LockStorageAsync(Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken)
	{
		await LockNewCodeAsync(database, scope.CompanyId, "center", cancellationToken);
		await LockNewCodeAsync(database, scope.CompanyId, "warehouse", cancellationToken);
	}

	private static WarehouseStatus? ParseWarehouseStatus(string? value) => value switch
	{
		"active" => WarehouseStatus.Active,
		"suspended" => WarehouseStatus.Suspended,
		"inactive" => WarehouseStatus.Inactive,
		_ => null,
	};

	private static string StatusName(WarehouseStatus status) => status switch
	{
		WarehouseStatus.Suspended => "suspended",
		WarehouseStatus.Inactive => "inactive",
		_ => "active",
	};

	private static string StatusTitle(WarehouseStatus status) => status switch
	{
		WarehouseStatus.Suspended => "معلق",
		WarehouseStatus.Inactive => "غیرفعال",
		_ => "فعال",
	};

	/// <summary>Thirteen digits whose last one is the GS1 check digit.</summary>
	private static bool IsGln(string value) =>
		value.Length == 13 && value.All(char.IsAsciiDigit)
		&& value.Select((c, index) => (c - '0') * (index % 2 == 0 ? 1 : 3)).Sum() % 10 == 0;

	private static IResult ProductsForbidden() =>
		Problem(StatusCodes.Status403Forbidden, "warehouse_products_forbidden", "برای انتخاب کالا مجوز مشاهدهٔ کالا لازم است.");
}

public sealed record SaveWarehouseRequest(
	Guid PeriodId,
	string? RowVersion,
	string? Code,
	string? Name,
	string? Status = null,
	string? StatusReason = null,
	string? Type = null,
	bool CenterSet = false,
	Guid? StorageCenterId = null,
	string? Gln = null,
	string? ExternalCode = null,
	bool StartDateSet = false,
	DateOnly? StartDate = null,
	string? StockControl = null,
	string? NegativeStock = null,
	bool? Sellable = null,
	string? TafsiliCode = null,
	string? TafsiliTitle = null,
	List<WarehouseItemInput>? Items = null,
	List<NoteInput>? Notes = null,
	List<MessageInput>? Messages = null);

public sealed record WarehouseItemInput(Guid ProductId, string? Location, decimal? MinQuantity, decimal? MaxQuantity);

public sealed record CreateWarehouseTypeRequest(Guid PeriodId, string? Name);

public sealed record ItemCatalogRequest(string? Search);

public sealed record AssignItemInput(Guid? ProductId, string? Code, string? Location);

public sealed record AssignItemsRequest(Guid PeriodId, List<Guid>? WarehouseIds, List<AssignItemInput>? Items, bool Preview = false);

public sealed record AssignItemsResponse(int Added, int Skipped, List<string> UnknownCodes);

public sealed record ImportWarehousesRequest(Guid PeriodId, byte[]? Content);

public sealed record ImportWarehousesResponse(int Created);

public sealed record CatalogItem(Guid Id, string Code, string Name, string Group);

public sealed record ItemCatalogResponse(List<CatalogItem> Items, int Total);

public sealed record WarehouseListRow(
	Guid Id, string Code, string Name, string Status, string StatusReason, string Type, string TypeTitle, Guid? StorageCenterId,
	string CenterName, int ItemCount, string ExternalCode, string Gln, DateOnly? StartDate, DateTime UpdatedAtUtc, string RowVersion);

public sealed record WarehouseListResponse(
	Guid PeriodId, bool AllowsWrites, List<WarehouseListRow> Items, List<UnrecordedRow> Unrecorded);

public sealed record WarehouseCenterOption(Guid Id, string Code, string Name, string Status);

public sealed record WarehouseTypeOption(string Key, string Title);

public sealed record WarehouseOptionsResponse(
	Guid PeriodId, bool AllowsWrites, int CodeLength, string? NextCode, List<WarehouseCenterOption> Centers,
	List<WarehouseTypeOption> Types, bool CanChooseProducts);

public sealed record WarehouseItemRow(
	Guid ProductId, string Code, string Name, string Group, string Location, decimal? MinQuantity, decimal? MaxQuantity,
	List<string> OtherWarehouses);

public sealed record WarehouseDetail(
	Guid PeriodId, bool AllowsWrites, Guid Id, string RowVersion, string Code, string Name, string Status, string StatusReason,
	string Type, Guid? StorageCenterId, string Gln, string ExternalCode, DateOnly? StartDate, string StockControl,
	string NegativeStock, bool Sellable, string TafsiliCode, string TafsiliTitle, bool InUse, List<WarehouseItemRow> Items,
	List<NoteRow> Notes, List<MessageRow> Messages, List<AttachmentRow> Attachments, DateTime CreatedAtUtc, DateTime UpdatedAtUtc,
	bool CodeLocked);
