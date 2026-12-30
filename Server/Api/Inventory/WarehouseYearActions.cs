using Domain;
using Faranou.Modules.Trade.Infrastructure.Persistence;
using Infrastructure.Inventory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>
/// The warehouse's counterpart of the center year actions (D-175, D-178). Nothing moves to another year unless one of
/// these is asked for.
/// </summary>
public static partial class StorageCenterEndpoints
{
	private static async Task<IResult> WarehouseYearsAsync(
		Guid warehouseId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var warehouse = await Warehouses(database, scope).AsNoTracking()
			.SingleOrDefaultAsync(x => x.Id == warehouseId, cancellationToken);
		if (warehouse is null)
		{
			return NotFound();
		}

		var periods = await database.FiscalPeriods.AsNoTracking()
			.Where(x => x.CompanyId == scope.CompanyId)
			.OrderBy(x => x.StartDate).ThenBy(x => x.EndDate).ThenBy(x => x.Id)
			.Select(x => new { x.Id, x.Title, x.Status })
			.ToListAsync(cancellationToken);
		var years = await WarehouseYears.LoadAsync(database, scope, tracked: false, itemsOf: [warehouseId], cancellationToken);
		var types = await WarehouseTypes(database, scope).AsNoTracking()
			.ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);
		var identities = await CenterIdentitiesAsync(database, scope, cancellationToken);
		var centerYears = await CenterYears.LoadAsync(database, scope, trackedCenterId: null, cancellationToken);
		return TypedResults.Ok(new WarehouseYearsResponse(scope.PeriodId, periods.Select(period =>
		{
			var state = years.Resolve(warehouse, period.Id);
			WarehouseYearValues? values = null;
			if (state is not null)
			{
				var center = state.CenterId is { } id && identities.TryGetValue(id, out var identity)
					? centerYears.Resolve(identity, period.Id)?.Values.Name ?? identity.Name
					: string.Empty;
				var x = state.Values;
				values = new WarehouseYearValues(
					x.Code, x.Name, StatusName(x.Status), x.StatusReason, TypeTitleOf(x, types), center,
					StockControlKeys[(int)x.StockControl], NegativeStockKeys[(int)x.NegativeStock], !x.BlocksSales,
					x.TafsiliCode, x.TafsiliTitle, state.Items.Count);
			}

			return new WarehouseYearRow(period.Id, period.Title, period.Status == FiscalPeriodStatus.Open, values);
		}).ToList()));
	}

	/// <summary>
	/// The warehouse starts in this year with the values and items of the earliest year that records it. It joins that
	/// year's center only when this year records the center too, and only with the docks the center has here.
	/// </summary>
	private static Task<IResult> AddWarehouseToPeriodAsync(
		Guid warehouseId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] TradeDbContext trade,
		[FromServices] IStorageUsageRegistry usage,
		[FromServices] TimeProvider timeProvider,
		[FromServices] Infrastructure.Tenancy.CompanyAccessService companyAccess,
		CancellationToken cancellationToken) =>
		WarehouseActionAsync(httpContext, database, trade, usage, companyAccess, warehouseId, cancellationToken,
			async (scope, warehouse, years) =>
			{
				if (years.Resolve(warehouse, scope.PeriodId) is not null
					|| years.EarliestLater(warehouse.Id, scope.PeriodId) is not { } source)
				{
					return Problem(StatusCodes.Status409Conflict, "storage_already_recorded", "این انبار در این دوره ثبت است.");
				}

				// Later open years without a row of their own will read the new one too.
				List<Guid> shownIn =
				[
					scope.PeriodId,
					.. years.LaterOpen(scope.PeriodId).TakeWhile(x => years.Resolve(warehouse, x) is null),
				];
				foreach (var period in shownIn)
				{
					if (await WarehouseClashAsync(database, scope, years, warehouse.Id, period, source.Values,
						cancellationToken) is { } clash)
					{
						return clash;
					}
				}

				var now = timeProvider.GetUtcNow().UtcDateTime;
				var values = Copy(source.Values, scope.PeriodId);
				values.IsRemoved = false;
				values.CreatedAtUtc = values.UpdatedAtUtc = now;
				values.CreatedByUserId = values.UpdatedByUserId = scope.UserId;
				var year = years.Add(database, values);
				year = years.SetItems(database, warehouse, year, source.Items
					.Select(x => new ItemValues(x.ProductId, x.Location, x.MinQuantity, x.MaxQuantity)).ToList());

				var identities = await CenterIdentitiesAsync(database, scope, cancellationToken);
				var centerYears = await CenterYears.LoadAsync(database, scope, trackedCenterId: null, cancellationToken, trackAll: true);
				// Only an active center takes a warehouse, as on the warehouse form.
				if (source.CenterId is { } centerId && identities.TryGetValue(centerId, out var center)
					&& centerYears.Resolve(center, scope.PeriodId)?.Values.Status == StorageCenterStatus.Active)
				{
					// Every year that will read the new row has to have room for it.
					foreach (var period in shownIn)
					{
						if ((await CentersOfWarehousesAsync(database, scope with { PeriodId = period }, cancellationToken))
							.Count(x => x.Value == centerId) >= StorageCenterRules.MaxWarehouses)
						{
							return Invalid(["تعداد انبارهای این مرکز به سقف مجاز رسیده است."]);
						}
					}

					var ofCenter = centerYears.Own(database, center, scope.PeriodId)!;
					years.Assign(database, warehouse, year, centerId, source.Links.Select(x => x.DockId)
						.Where(dock => ofCenter.Docks.Any(x => x.DockId == dock)).ToList());

					// Stamped, so a center form opened before this is refused instead of detaching the warehouse.
					var root = await Centers(database, scope).SingleAsync(x => x.Id == centerId, cancellationToken);
					root.UpdatedAtUtc = now;
					root.UpdatedByUserId = scope.UserId;
				}

				AddHistory(database, httpContext, scope, WarehouseEntity, warehouse.Id, "WarehouseAddedToPeriod", now,
					[new FieldChange("دورهٔ مالی", string.Empty, await PeriodTitleAsync(database, scope.PeriodId, cancellationToken))]);
				return null;
			});

	/// <summary>Writes this year's settings over the next open year. The center, docks and items stay as they are there.</summary>
	private static Task<IResult> ApplyWarehouseToNextYearAsync(
		Guid warehouseId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] TradeDbContext trade,
		[FromServices] IStorageUsageRegistry usage,
		[FromServices] TimeProvider timeProvider,
		[FromServices] Infrastructure.Tenancy.CompanyAccessService companyAccess,
		CancellationToken cancellationToken) =>
		WarehouseActionAsync(httpContext, database, trade, usage, companyAccess, warehouseId, cancellationToken,
			async (scope, warehouse, years) =>
			{
				if (years.Resolve(warehouse, scope.PeriodId) is not { } source)
				{
					return PeriodNotRecorded();
				}

				var next = years.LaterOpen(scope.PeriodId).FirstOrDefault();
				if (next == Guid.Empty)
				{
					return Problem(StatusCodes.Status409Conflict, "storage_no_next_year", "سال مالی باز بعدی وجود ندارد.");
				}

				if (years.Resolve(warehouse, next) is not { } target)
				{
					return PeriodNotRecorded();
				}

				var from = source.Values;
				var statusChanges = from.Status != target.Values.Status || from.StatusReason != target.Values.StatusReason;
				if (statusChanges && !await companyAccess.HasPermissionAsync(
					scope.UserId, scope.CompanyId, WarehouseDeactivatePermission, cancellationToken))
				{
					return Problem(StatusCodes.Status403Forbidden, "storage_deactivate_forbidden",
						"شما مجوز تغییر وضعیت انبار را ندارید.");
				}

				if (statusChanges && from.Status == WarehouseStatus.Inactive
					&& (await usage.GetUsedWarehousesAsync(scope.TenantId, scope.CompanyId, [warehouse.Id], cancellationToken)).Count > 0)
				{
					return Problem(StatusCodes.Status409Conflict, "storage_warehouse_in_use",
						"انبار موجودی یا سند دارد و غیرفعال نمی‌شود.");
				}

				if (await WarehouseClashAsync(database, scope, years, warehouse.Id, next, from, cancellationToken) is { } clash)
				{
					return clash;
				}

				var types = await WarehouseTypes(database, scope).AsNoTracking()
					.ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);
				// Taken before PrepareWrite, which may add rows that change what is resolved.
				var before = WarehouseYearFields(target.Values, types);
				var after = WarehouseYearFields(from, types);
				var centerYears = await CenterYears.LoadAsync(database, scope, trackedCenterId: null, cancellationToken, trackAll: true);
				var year = years.PrepareWrite(
					database, centerYears, await CenterIdentitiesAsync(database, scope, cancellationToken), warehouse, next)!;
				var values = year.Values;
				var now = timeProvider.GetUtcNow().UtcDateTime;
				values.Code = from.Code;
				values.Name = from.Name;
				values.NormalizedName = from.NormalizedName;
				values.Status = from.Status;
				values.StatusReason = from.StatusReason;
				values.Type = from.Type;
				values.CustomTypeId = from.CustomTypeId;
				values.CustomTypeTitle = from.CustomTypeTitle;
				values.StockControl = from.StockControl;
				values.NegativeStock = from.NegativeStock;
				values.BlocksSales = from.BlocksSales;
				values.TafsiliCode = from.TafsiliCode;
				values.TafsiliTitle = from.TafsiliTitle;
				values.UpdatedAtUtc = now;
				values.UpdatedByUserId = scope.UserId;
				if (years.IsLatestOpen(next))
				{
					await SyncIdentityAsync(database, warehouse, year, cancellationToken);
				}

				var changes = Differences(before, after);
				changes.Insert(0, new FieldChange("دورهٔ مالی", string.Empty, await PeriodTitleAsync(database, next, cancellationToken)));
				AddHistory(database, httpContext, scope, WarehouseEntity, warehouse.Id, "WarehouseAppliedToNextPeriod", now, changes);
				return null;
			});

	/// <summary>The shared frame of a warehouse year action: locks, the sent version, one transaction, the detail.</summary>
	private static async Task<IResult> WarehouseActionAsync(
		HttpContext httpContext,
		Data.DatabaseContext database,
		TradeDbContext trade,
		IStorageUsageRegistry usage,
		Infrastructure.Tenancy.CompanyAccessService companyAccess,
		Guid warehouseId,
		CancellationToken cancellationToken,
		Func<Scope, Warehouse, WarehouseYears, Task<IResult?>> act)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<CenterYearActionRequest>(httpContext);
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
		if (await act(scope, warehouse, years) is { } failure)
		{
			return failure;
		}

		warehouse.UpdatedByUserId = scope.UserId;
		warehouse.UpdatedAtUtc = httpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
		// Always write the root row, so two actions on the same version cannot both pass.
		database.Entry(warehouse).Property(x => x.UpdatedByUserId).IsModified = true;
		if (await TrySaveAsync(database, cancellationToken) is { } saveFailure)
		{
			return saveFailure;
		}

		if (transaction is not null)
		{
			await transaction.CommitAsync(cancellationToken);
		}

		database.ChangeTracker.Clear();
		return await WarehouseDetailAsync(database, trade, usage, companyAccess, scope, warehouseId, cancellationToken);
	}

	/// <summary>A code or title that another warehouse already shows in the target year (or holds as its identity).</summary>
	private static async Task<IResult?> WarehouseClashAsync(
		Data.DatabaseContext database, Scope scope, WarehouseYears years, Guid warehouseId, Guid periodId,
		WarehousePeriodSettings values, CancellationToken cancellationToken)
	{
		var others = await OtherWarehouseValuesAsync(
			database, scope with { PeriodId = periodId }, warehouseId, includeLaterYears: false, cancellationToken);
		var taken = others.Any(x => x.Code == values.Code || x.NormalizedName == values.NormalizedName)
			|| (years.IsLatestOpen(periodId) && await Warehouses(database, scope).AnyAsync(
				x => x.Id != warehouseId && (x.Code == values.Code || x.NormalizedName == values.NormalizedName),
				cancellationToken));
		return taken
			? Problem(StatusCodes.Status409Conflict, "storage_duplicate_warehouse", "انبار دیگری همین کد یا عنوان را دارد.")
			: null;
	}

	private static Dictionary<string, string> WarehouseYearFields(
		WarehousePeriodSettings values, IReadOnlyDictionary<Guid, string> types) => new()
		{
			["کد"] = values.Code,
			["عنوان"] = values.Name,
			["وضعیت"] = StatusTitle(values.Status),
			["دلیل وضعیت"] = values.StatusReason,
			["نوع"] = TypeTitleOf(values, types),
			["کنترل موجودی"] = StockControlKeys[(int)values.StockControl],
			["موجودی منفی"] = NegativeStockKeys[(int)values.NegativeStock],
			["قابل فروش"] = values.BlocksSales ? "خیر" : "بله",
			["تفصیلی"] = $"{values.TafsiliCode} {values.TafsiliTitle}".Trim(),
		};
}

public sealed record WarehouseYearValues(
	string Code, string Name, string Status, string StatusReason, string TypeTitle, string CenterName,
	string StockControl, string NegativeStock, bool Sellable, string TafsiliCode, string TafsiliTitle, int ItemCount);

/// <param name="Values">Null when the year records nothing for the warehouse.</param>
public sealed record WarehouseYearRow(Guid PeriodId, string Title, bool Open, WarehouseYearValues? Values);

public sealed record WarehouseYearsResponse(Guid PeriodId, List<WarehouseYearRow> Years);
