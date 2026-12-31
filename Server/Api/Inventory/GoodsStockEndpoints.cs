using System.Text.Json;
﻿using System.Globalization;
using Domain;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>Further units, warehouses, control factors and stock policy of a goods item.</summary>
public static partial class StorageCenterEndpoints
{
	private const int MaxAllocationGoods = 200;

	/// <summary>Adds the chosen warehouses to each chosen item that does not have them yet; all items or none.</summary>
	private static async Task<IResult> AllocateWarehousesAsync(
		HttpContext httpContext, [Microsoft.AspNetCore.Mvc.FromServices] Data.DatabaseContext database,
		[Microsoft.AspNetCore.Mvc.FromServices] TimeProvider timeProvider, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<AllocateWarehousesRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		var goodsIds = (request.GoodsIds ?? []).Distinct().ToList();
		var warehouseIds = (request.WarehouseIds ?? []).Distinct().ToList();
		if (goodsIds.Count is 0 or > MaxAllocationGoods || warehouseIds.Count is 0 or > InventoryGoodsStock.MaxWarehouses)
		{
			return GoodsInvalid($"دست‌کم یک کالا و یک انبار انتخاب کنید (حداکثر {Fa(MaxAllocationGoods)} کالا).");
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		return await WriteGoodsAsync(database, scope, request.PeriodId, now, async _ =>
		{
			if (await database.Warehouses.CountAsync(x =>
				x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && warehouseIds.Contains(x.Id)
				&& x.Status == WarehouseStatus.Active, cancellationToken) != warehouseIds.Count)
			{
				return GoodsRule("inventory_goods_link_inactive", "انبار پیدا نشد یا فعال نیست.");
			}

			var items = await GoodsItemRows(database, scope)
				.Where(x => !x.IsRemoved && goodsIds.Contains(x.StableKey)).ToListAsync(cancellationToken);
			if (items.Count != goodsIds.Count)
			{
				return NotFound();
			}

			foreach (var item in items)
			{
				var stock = InventoryGoodsStock.Parse(item.Stock);
				var added = warehouseIds.Except(stock.Warehouses.Select(x => x.WarehouseId))
					.Select(id => new InventoryGoodsWarehouse(id, InventoryGoodsStatus.Active)).ToList();
				if (added.Count == 0)
				{
					continue;
				}

				var next = stock with { Warehouses = [.. stock.Warehouses, .. added] };
				if (next.Invalid(item.UnitId) is { } error)
				{
					return GoodsInvalid($"{item.Title}: {error}");
				}

				var before = (InventoryGoodsItem)database.Entry(item).CurrentValues.ToObject();
				item.Stock = next.Serialize();
				item.UpdatedAtUtc = now;
				item.UpdatedByUserId = scope.UserId;
				AddHistory(database, httpContext, scope, GoodsItemEntity, item.StableKey, "GoodsUpdated", now,
					await GoodsChangesAsync(database, scope, before, item, cancellationToken));
			}

			return null;
		}, cancellationToken);
	}

	/// <summary>One stop for the whole of each chosen item, or lifts whatever stop they have; all items or none.</summary>
	private static async Task<IResult> ChangeSaleStopAsync(
		HttpContext httpContext, [Microsoft.AspNetCore.Mvc.FromServices] Data.DatabaseContext database,
		[Microsoft.AspNetCore.Mvc.FromServices] TimeProvider timeProvider, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<GoodsSaleStopRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		var goodsIds = (request.GoodsIds ?? []).Distinct().ToList();
		if (goodsIds.Count is 0 or > MaxAllocationGoods)
		{
			return GoodsInvalid($"دست‌کم یک کالا انتخاب کنید (حداکثر {Fa(MaxAllocationGoods)} کالا).");
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, TimeZoneInfo.Local));
		var stop = request.On ? new InventoryGoodsSaleStop(true, request.Reason?.Trim() ?? string.Empty, request.Until, null) : null;
		if (stop is not null && stop.Until < today)
		{
			return GoodsInvalid("«تا تاریخ» توقف فروش نباید پیش از امروز باشد.");
		}

		return await WriteGoodsAsync(database, scope, request.PeriodId, now, async _ =>
		{
			var items = await GoodsItemRows(database, scope)
				.Where(x => !x.IsRemoved && goodsIds.Contains(x.StableKey)).ToListAsync(cancellationToken);
			if (items.Count != goodsIds.Count)
			{
				return NotFound();
			}

			foreach (var item in items)
			{
				var stock = InventoryGoodsStock.Parse(item.Stock);
				if (StopKey(stock.SaleStop) == StopKey(stop))
				{
					continue;
				}

				if (stop is not null && !item.CanSell)
				{
					return GoodsRule("inventory_goods_not_sellable", $"«{item.Title}» قابل فروش نیست.");
				}

				var next = stock with { SaleStop = stop };
				if (next.Invalid(item.UnitId) is { } error)
				{
					return GoodsInvalid($"{item.Title}: {error}");
				}

				var before = (InventoryGoodsItem)database.Entry(item).CurrentValues.ToObject();
				item.Stock = next.Serialize();
				item.UpdatedAtUtc = now;
				item.UpdatedByUserId = scope.UserId;
				AddHistory(database, httpContext, scope, GoodsItemEntity, item.StableKey, "GoodsUpdated", now,
					await GoodsChangesAsync(database, scope, before, item, cancellationToken));
			}

			return null;
		}, cancellationToken);
	}

	private static async Task<List<GoodsWarehouseOption>> GoodsWarehousesAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken)
	{
		var centers = await database.StorageCenters.AsNoTracking()
			.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId)
			.ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);
		return (await database.Warehouses.AsNoTracking()
				.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId)
				.OrderBy(x => x.Code).ToListAsync(cancellationToken))
			.Select(x => new GoodsWarehouseOption(x.Id, $"{x.Code} - {x.Name}", x.Status == WarehouseStatus.Active,
				x.StorageCenterId is { } center ? centers.GetValueOrDefault(center, string.Empty) : string.Empty))
			.ToList();
	}

	/// <summary>
	/// Checks the stock details and writes them on the item; returns why it cannot be done, or null. A null request
	/// keeps the stored details. A link the item already has is left alone even if it is inactive now.
	/// </summary>
	private static async Task<IResult?> ApplyStockAsync(
		Data.DatabaseContext database, Scope scope, InventoryGoodsItem item, InventoryGoodsStock? sent,
		bool canStop, DateOnly today, CancellationToken cancellationToken)
	{
		var before = InventoryGoodsStock.Parse(item.Stock);
		// A sender that says nothing about one of the lists added later keeps the stored one.
		var stock = sent is null
			? before
			: sent with
			{
				Barcodes = sent.Barcodes ?? before.Barcodes,
				Patterns = sent.Patterns ?? before.Patterns,
				Substitutes = sent.Substitutes ?? before.Substitutes,
				Reorders = sent.Reorders ?? before.Reorders,
				Notes = sent.Notes ?? before.Notes,
				Formulas = sent.Formulas ?? before.Formulas,
				Currency = sent.Currency ?? before.Currency,
				Groupings = sent.Groupings ?? before.Groupings,
				CombinationTaxes = sent.CombinationTaxes ?? before.CombinationTaxes,
				// Sent empty, the subsidiary account is removed.
				Subsidiary = sent.Subsidiary is null ? before.Subsidiary : sent.Subsidiary is { Code: "", Title: "" } ? null : sent.Subsidiary,
				// Sent switched off, the stop is lifted and nothing of it is kept.
				SaleStop = sent.SaleStop is null ? before.SaleStop : sent.SaleStop.On ? sent.SaleStop : null,
			};
		if (stock.Invalid(item.UnitId) is { } error)
		{
			return GoodsInvalid(error);
		}

		if (sent is null)
		{
			return null;
		}

		if (StopKey(stock.SaleStop) != StopKey(before.SaleStop))
		{
			// Stopping and resuming sales is a change of status, not an ordinary edit.
			if (!canStop)
			{
				return Problem(StatusCodes.Status403Forbidden, "inventory_goods_stop_forbidden",
					"توقف یا ازسرگیری فروش مجوز تغییر وضعیت کالا می‌خواهد.");
			}

			if (stock.SaleStop?.Until < today)
			{
				return GoodsInvalid("«تا تاریخ» توقف فروش نباید پیش از امروز باشد.");
			}
		}

		var units = stock.Units.Select(x => x.UnitId).Except(before.Units.Select(x => x.UnitId)).ToList();
		if (units.Count > 0)
		{
			var source = await InheritedFromAsync(database, scope, cancellationToken) ?? scope.PeriodId;
			if (await database.UnitOfMeasureVersions.CountAsync(x =>
				x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && x.FiscalPeriodId == source
				&& units.Contains(x.UnitOfMeasureId) && !x.IsRemoved && x.Status == UnitOfMeasureStatus.Active,
				cancellationToken) != units.Count)
			{
				return GoodsRule("inventory_goods_link_inactive", "واحد سنجش فرعی پیدا نشد یا فعال نیست.");
			}
		}

		if (await TakenBarcodeAsync(database, scope, item, before, stock, cancellationToken) is { } taken)
		{
			return GoodsRule("inventory_goods_barcode_taken", taken);
		}

		var patterns = (stock.Patterns ?? []).Except(before.Patterns ?? []).ToList();
		if (patterns.Count > 0 && await GoodsLookups(database, scope).CountAsync(x =>
			patterns.Contains(x.Id) && x.Kind == InventoryGoodsLookupKind.BarcodePattern && x.IsActive,
			cancellationToken) != patterns.Count)
		{
			return GoodsRule("inventory_goods_link_inactive", "الگوی بارکد پیدا نشد یا فعال نیست.");
		}

		var substitutes = (stock.Substitutes ?? []).Select(x => x.GoodsId).Distinct()
			.Except((before.Substitutes ?? []).Select(x => x.GoodsId)).ToList();
		if (substitutes.Count > 0 && (substitutes.Contains(item.StableKey) || await GoodsItemRows(database, scope)
			.CountAsync(x => substitutes.Contains(x.StableKey) && !x.IsRemoved && x.Status == InventoryGoodsStatus.Active,
				cancellationToken) != substitutes.Count))
		{
			return GoodsRule("inventory_goods_link_inactive", "کالای جایگزین باید کالای فعال دیگری باشد.");
		}

		if (await UnfitComponentAsync(database, scope, item, before, stock, cancellationToken) is { } unfitComponent)
		{
			return unfitComponent;
		}

		var currencies = (stock.Currency?.Ids() ?? []).Except(before.Currency?.Ids() ?? []).ToList();
		if (currencies.Count > 0 && await GoodsLookups(database, scope).CountAsync(x =>
			currencies.Contains(x.Id) && x.Kind == InventoryGoodsLookupKind.Currency && x.IsActive,
			cancellationToken) != currencies.Count)
		{
			return GoodsRule("inventory_goods_link_inactive", "ارز پیدا نشد یا فعال نیست.");
		}

		var groupings = (stock.Groupings ?? []).Except(before.Groupings ?? []).ToList();
		if (groupings.Count > 0 && await GoodsLookups(database, scope).CountAsync(x =>
			groupings.Contains(x.Id) && x.Kind == InventoryGoodsLookupKind.Grouping && x.IsActive,
			cancellationToken) != groupings.Count)
		{
			return GoodsRule("inventory_goods_link_inactive", "گروه‌بندی پیدا نشد یا فعال نیست.");
		}

		var taxIds = (stock.CombinationTaxes?.Rows ?? []).Select(x => x.TaxId)
			.Except((before.CombinationTaxes?.Rows ?? []).Select(x => x.TaxId)).Distinct().ToList();
		if (taxIds.Count > 0 && await TaxIds(database, scope).CountAsync(x =>
			taxIds.Contains(x.Id) && x.Status == InventoryTaxIdStatus.Active && (x.ExpiresOn == null || x.ExpiresOn >= today),
			cancellationToken) != taxIds.Count)
		{
			return GoodsRule("inventory_goods_link_inactive", "شناسهٔ مالیاتی ترکیب پیدا نشد، فعال نیست یا منقضی شده است.");
		}

		var centers = (stock.Reorders ?? []).Select(x => x.CenterId)
			.Except((before.Reorders ?? []).Select(x => x.CenterId)).ToList();
		if (centers.Count > 0 && await database.StorageCenters.CountAsync(x =>
			x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && centers.Contains(x.Id)
			&& x.Status == StorageCenterStatus.Active, cancellationToken) != centers.Count)
		{
			return GoodsRule("inventory_goods_link_inactive", "مرکز نگهداری پیدا نشد یا فعال نیست.");
		}

		var warehouses = stock.Warehouses.Select(x => x.WarehouseId)
			.Except(before.Warehouses.Select(x => x.WarehouseId)).ToList();
		if (warehouses.Count > 0 && await database.Warehouses.CountAsync(x =>
			x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && warehouses.Contains(x.Id)
			&& x.Status == WarehouseStatus.Active, cancellationToken) != warehouses.Count)
		{
			return GoodsRule("inventory_goods_link_inactive", "انبار پیدا نشد یا فعال نیست.");
		}

		// A factor is either an entry of the factor list or one of the attributes this item is described by.
		var ownAttributes = InventoryGoodsVariants.Parse(item.Variants).Attributes.Select(x => x.AttributeId).ToHashSet();
		foreach (var id in stock.Factors.Select(x => x.FactorId).Except(before.Factors.Select(x => x.FactorId))
			.Where(x => !ownAttributes.Contains(x)))
		{
			var entry = await GoodsLookups(database, scope).SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
			if (entry is null || entry.Kind != InventoryGoodsLookupKind.ControlFactor)
			{
				return GoodsInvalid("عامل کنترل موجودی پیدا نشد.");
			}

			if (!entry.IsActive)
			{
				return GoodsRule("inventory_goods_link_inactive", $"«{entry.Title}» غیرفعال است.");
			}
		}

		item.Stock = (stock with { Factors = stock.Factors.OrderBy(x => x.Priority).ToList() }).Serialize();
		return null;
	}

	/// <summary>Why a barcode new to this item cannot be its barcode, or null: another item of the company has it.</summary>
	private static async Task<string?> TakenBarcodeAsync(
		Data.DatabaseContext database, Scope scope, InventoryGoodsItem item, InventoryGoodsStock before,
		InventoryGoodsStock stock, CancellationToken cancellationToken)
	{
		var added = (stock.Barcodes ?? []).Select(x => x.Code)
			.Except((before.Barcodes ?? []).Select(x => x.Code), StringComparer.OrdinalIgnoreCase)
			.ToHashSet(StringComparer.OrdinalIgnoreCase);
		if (added.Count == 0)
		{
			return null;
		}

		// Every fiscal period of the company: a barcode belongs to one item of the company (D-188), not of one period.
		var others = await database.InventoryGoodsItems
			.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId
				&& !x.IsRemoved && x.StableKey != item.StableKey && x.Stock.Contains("\"code\""))
			.Select(x => new { x.Title, x.Stock }).ToListAsync(cancellationToken);
		foreach (var other in others)
		{
			if ((InventoryGoodsStock.Parse(other.Stock).Barcodes ?? []).FirstOrDefault(x => added.Contains(x.Code)) is { } same)
			{
				return $"بارکد «{same.Code}» قبلاً برای «{other.Title}» ثبت شده است.";
			}
		}

		return null;
	}

	private static string BarcodesText(InventoryGoodsStock stock) =>
		string.Join("؛ ", (stock.Barcodes ?? []).Select(x =>
			x.Code + (x.IsDefault ? " (پیش‌فرض)" : string.Empty) + (x.IsActive ? string.Empty : " (غیرفعال)")
			+ (x.Combination is { Count: > 0 } ? " (ترکیب)" : string.Empty)));

	private static string PatternsText(InventoryGoodsStock stock, Dictionary<Guid, string> titles) =>
		string.Join("؛ ", (stock.Patterns ?? []).Select(x => titles.GetValueOrDefault(x, "؟")));

	private static async Task<List<GoodsOption>> GoodsCentersAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken) =>
		(await database.StorageCenters.AsNoTracking()
			.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId)
			.OrderBy(x => x.Code).ToListAsync(cancellationToken))
		.Select(x => new GoodsOption(x.Id, $"{x.Code} - {x.Name}", x.Status == StorageCenterStatus.Active))
		.ToList();

	private static string SubstitutesText(
		InventoryGoodsStock stock, Dictionary<Guid, string> titles, List<GoodsAttributeOption> attributes)
	{
		var values = ValueLabels(attributes);
		return string.Join("؛ ", (stock.Substitutes ?? []).Select(x =>
			$"{x.Priority}. {titles.GetValueOrDefault(x.GoodsId, "؟")}: نسبت {Number(x.Ratio)}"
			+ (x.Reverse ? "، رابطهٔ عکس" : string.Empty)
			+ (x.Combination is null ? string.Empty : $"، ترکیب {CombinationLabel(x.Combination, values)}")));
	}

	private static string ReordersText(InventoryGoodsStock stock, Dictionary<Guid, string> titles) =>
		string.Join("؛ ", (stock.Reorders ?? []).Select(x =>
			$"{titles.GetValueOrDefault(x.CenterId, "؟")}: احتیاطی {Number(x.Safety)}، حداقل {Number(x.Minimum)}، "
			+ $"حداکثر {Number(x.Maximum)}، نقطه سفارش {Number(x.Point)}، اقتصادی {Number(x.EconomicQuantity)}، "
			+ $"قابل سفارش {Number(x.Orderable)}، پیشرو {x.LeadDays?.ToString(CultureInfo.InvariantCulture) ?? "-"}، "
			+ $"مصرف {Number(x.MonthlyUse)}، برنامه‌ریزی {x.PlanCode}، پرمصرف {x.PeakFrom} تا {x.PeakTo}، "
			+ $"کد قبلی {x.PreviousCode}، {x.Note}"));

	/// <summary>Tells two stops apart; the history text cannot, since a typed reason may look like a date.</summary>
	private static string StopKey(InventoryGoodsSaleStop? stop) => stop is null
		? string.Empty
		: JsonSerializer.Serialize(new { stop.Reason, stop.Until, Combinations = StopText(stop with { Reason = string.Empty, Until = null }) });

	private static string StopText(InventoryGoodsSaleStop? stop) => stop is null
		? string.Empty
		: $"{stop.Reason}{(stop.Until is { } until ? $" تا {until:yyyy-MM-dd}" : string.Empty)}"
			+ (stop.Combinations is { Count: > 0 } chosen
				? $" (ترکیب‌ها: {string.Join("|", chosen.Select(x => string.Join(",", x.Order())).Order())})"
				: string.Empty);

	// Two attributes may share value titles, so a value is named together with its attribute.
	private static Dictionary<Guid, string> ValueLabels(List<GoodsAttributeOption> attributes) =>
		attributes.SelectMany(x => x.Values.Select(v => (v.Id, Label: $"{x.Title}={v.Title}")))
			.DistinctBy(x => x.Id).ToDictionary(x => x.Id, x => x.Label);

	// By id, so that the order a request listed the values in makes no difference.
	private static string CombinationLabel(IEnumerable<Guid> combination, Dictionary<Guid, string> values) =>
		string.Join(" / ", combination.Order().Select(id => values.GetValueOrDefault(id, "؟")));

	/// <summary>The currency settings as the history keeps them; empty while the item never had any.</summary>
	private static string CurrencyText(
		InventoryGoodsCurrencies? currency, Func<Guid?, string> name, List<GoodsAttributeOption> attributes)
	{
		if (currency is null || (!currency.Enabled && currency.Rows.Count == 0 && currency.Combinations.Count == 0))
		{
			return string.Empty;
		}

		var values = ValueLabels(attributes);
		string Rows(IEnumerable<InventoryGoodsCurrency> rows) => string.Join("، ", rows.Select(x =>
			name(x.CurrencyId)
			+ (x.IsDefault ? " (پیش‌فرض)" : string.Empty) + (x.IsActive ? string.Empty : " (غیرفعال)")
			+ (x.Warehouse ? " (انبار)" : string.Empty) + (x.Sale ? " (فروش)" : string.Empty))
			.Order(StringComparer.Ordinal));

		var parts = new List<string>
		{
			(currency.Enabled ? "ارزی" : "غیرارزی") + (currency.PerCombination ? "، بر اساس ترکیب" : string.Empty),
			Rows(currency.Rows),
		};
		// The ids give one order whatever order the request listed them in.
		parts.AddRange(currency.Combinations.OrderBy(x => string.Join(',', x.Combination.Order()), StringComparer.Ordinal).Select(x =>
			$"{CombinationLabel(x.Combination, values)}: "
			+ (x.IsActive ? string.Empty : "غیرفعال، ") + (x.Rows is null ? "مانند کالا" : Rows(x.Rows))));
		return string.Join("؛ ", parts.Where(x => x.Length > 0));
	}

	// The switch is part of the value: turning it on or off with no rows is a change too, and rows are kept while it is off.
	private static string CombinationTaxText(InventoryGoodsCombinationTaxes? taxes, Dictionary<Guid, string> codes) =>
		taxes is null || (!taxes.Enabled && taxes.Rows.Count == 0)
			? string.Empty
			: string.Join("؛ ", taxes.Rows.Select(x => $"{string.Join(",", x.Combination.Order())}: {codes.GetValueOrDefault(x.TaxId, "؟")}")
				.Order(StringComparer.Ordinal)
				.Prepend(taxes.Enabled ? "روشن" : "خاموش"));

	private static string NotesText(InventoryGoodsStock stock) =>
		string.Join("؛ ", (stock.Notes ?? []).Select(x =>
			$"{x.Title}: {x.Text}" + (x.Pinned ? " (سنجاق)" : string.Empty)));

	/// <summary>
	/// A component new to the item is another active item that is not made, directly or through others, from this one.
	/// </summary>
	private static async Task<IResult?> UnfitComponentAsync(
		Data.DatabaseContext database, Scope scope, InventoryGoodsItem item, InventoryGoodsStock before,
		InventoryGoodsStock stock, CancellationToken cancellationToken)
	{
		var added = stock.Components().Except(before.Components()).ToList();
		if (added.Count == 0)
		{
			return null;
		}

		var cycle = "کالایی که از همین کالا ساخته می‌شود نمی‌تواند جزء آن باشد.";
		if (added.Contains(item.StableKey))
		{
			return GoodsRule("inventory_goods_formula_cycle", cycle);
		}

		var rows = (await GoodsItemRows(database, scope).Where(x => !x.IsRemoved)
				.Select(x => new { x.StableKey, x.Status, x.Stock }).ToListAsync(cancellationToken))
			.ToDictionary(x => x.StableKey);
		if (added.Any(x => !rows.TryGetValue(x, out var row) || row.Status != InventoryGoodsStatus.Active))
		{
			return GoodsRule("inventory_goods_link_inactive", "جزء باید کالای فعالی باشد.");
		}

		var seen = new HashSet<Guid>();
		var pending = new Stack<Guid>(added);
		while (pending.TryPop(out var id))
		{
			if (id == item.StableKey)
			{
				return GoodsRule("inventory_goods_formula_cycle", cycle);
			}

			if (seen.Add(id) && rows.TryGetValue(id, out var row))
			{
				foreach (var next in InventoryGoodsStock.Parse(row.Stock).Components())
				{
					pending.Push(next);
				}
			}
		}

		return null;
	}

	private static string FormulasText(InventoryGoodsStock stock, Dictionary<Guid, string> titles) =>
		string.Join("؛ ", (stock.Formulas ?? []).Select(x =>
			$"{x.Code} - {x.Title} (مبنا {Number(x.Base)}): " + string.Join("، ", x.Items.Select(item =>
				$"{titles.GetValueOrDefault(item.GoodsId, "؟")} {Number(item.Quantity)} (ضایعات {Number(item.Waste)})"))));

	private static string Number(decimal? value) => value?.ToString("0.####", CultureInfo.InvariantCulture) ?? "-";

	private static string SubUnitsText(InventoryGoodsStock stock, Func<Guid, string> unitName) =>
		string.Join("؛ ", stock.Units.Select(x =>
			$"{unitName(x.UnitId)}: ضریب {Number(x.Factor)}، تلرانس {Number(x.Tolerance)}، وزن {Number(x.Weight)}، "
			+ $"ابعاد {Number(x.Length)}×{Number(x.Width)}×{Number(x.Height)}" + (x.IsDefault ? "، پیش‌فرض" : string.Empty)));

	private static string GoodsWarehousesText(InventoryGoodsStock stock, Dictionary<Guid, string> titles) =>
		string.Join("؛ ", stock.Warehouses.Select(x =>
			$"{titles.GetValueOrDefault(x.WarehouseId, "؟")}: {GoodsStatusTitles[(int)x.Status]}"));

	private static string FactorsText(InventoryGoodsStock stock, Dictionary<Guid, string> titles) =>
		string.Join("؛ ", stock.Factors.Select(x =>
			$"{x.Priority}. {titles.GetValueOrDefault(x.FactorId, "؟")}"
			+ (x.AffectsPrice ? "، مؤثر در قیمت" : string.Empty)
			+ (x.InStocktaking ? "، مؤثر در انبارگردانی" : string.Empty)
			+ (x.OptionalInDraft ? "، اختیاری در اسناد موقت" : string.Empty)));

	private static string PolicyText(InventoryGoodsPolicy? policy)
	{
		if (policy is null)
		{
			return string.Empty;
		}

		string[] modes = ["مجاز", "هشدار", "توقف"];
		string[] levels = ["کل شرکت", "هر انبار", "هر انبار و ترکیب ویژگی"];
		return $"موجودی منفی: {modes[(int)policy.Negative]}؛ کمتر از حداقل: {modes[(int)policy.BelowMinimum]}؛ "
			+ $"بیشتر از حداکثر: {modes[(int)policy.AboveMaximum]}؛ تاریخ‌گذشته: {modes[(int)policy.Expired]}؛ "
			+ $"سطح کنترل: {levels[(int)policy.Level]}؛ سند با تاریخ گذشته: {(policy.CheckBackdated ? "کنترل می‌شود" : "کنترل نمی‌شود")}";
	}
}

public sealed record AllocateWarehousesRequest(Guid PeriodId, Guid[]? GoodsIds, Guid[]? WarehouseIds);

/// <summary>Stops (<see cref="On"/>) or resumes new sales of several items; a null <see cref="Until"/> lasts until lifted.</summary>
public sealed record GoodsSaleStopRequest(Guid PeriodId, Guid[]? GoodsIds, bool On, string? Reason, DateOnly? Until);
