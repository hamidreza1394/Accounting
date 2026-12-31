using Domain;
using Infrastructure.Access;
using Infrastructure.Inventory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>
/// Goods and services of the current fiscal period (D-183). Like the groups they hang on, a period without items of
/// its own reads those of the latest earlier period and takes its own copy with its first write; the public id of an
/// item is its stable key. Links to other records are by their stable ids, and a new link to an inactive one is
/// refused while the links an item already has are left alone.
/// </summary>
public static partial class StorageCenterEndpoints
{
	private const string GoodsItemEntity = "InventoryGoodsItem";
	private const int MaxGoodsItems = 50000;

	private static readonly string[] GoodsKinds = ["goods", "service"];
	private static readonly string[] ValuationNames = ["average", "fifo", "specific", "standard"];
	private static readonly string[] ReserveNames = ["warehouse", "center", "none"];
	private static readonly string[] GoodsStatusNames = ["active", "suspended", "inactive"];
	private static readonly string[] GoodsStatusTitles = ["فعال", "معلق", "غیرفعال"];

	/// <summary>Columns that say which row it is and who wrote it, not what the item is.</summary>
	private static readonly HashSet<string> GoodsRowColumns = new(StringComparer.Ordinal)
	{
		nameof(InventoryGoodsItem.Id), nameof(InventoryGoodsItem.FiscalPeriodId), nameof(InventoryGoodsItem.RowVersion),
		nameof(InventoryGoodsItem.CreatedAtUtc), nameof(InventoryGoodsItem.CreatedByUserId),
		nameof(InventoryGoodsItem.UpdatedAtUtc), nameof(InventoryGoodsItem.UpdatedByUserId),
	};

	private static void MapGoodsItemEndpoints(RouteGroupBuilder api)
	{
		var goods = api.MapGroup("/inventory/goods");
		goods.AddEndpointFilter(new Infrastructure.FiscalPeriods.FiscalPeriodProblemFilter());
		// Every write needs the list for its row version.
		Read(goods.MapGet("", GoodsListAsync), GoodsCreatePermission, GoodsEditPermission, GoodsDeactivatePermission,
			GoodsDeletePermission);
		Read(goods.MapGet("/{goodsId:guid}/history", GoodsHistoryAsync));
		Read(goods.MapGet("/{goodsId:guid}/status-history", GoodsStatusHistoryAsync));
		Read(goods.MapGet("/{goodsId:guid}/messages", GoodsMessagesAsync));
		Write(goods.MapPost("/{goodsId:guid}/messages", AddGoodsMessageAsync), GoodsEditPermission);
		Write(goods.MapPost("", CreateGoodsAsync), GoodsCreatePermission);
		Read(goods.MapGet("/import-template", GoodsImportTemplate), GoodsCreatePermission);
		Write(goods.MapPost("/import", ImportGoodsAsync), GoodsCreatePermission);
		Write(goods.MapPost("/allocate-warehouses", AllocateWarehousesAsync), GoodsEditPermission);
		// Stopping and resuming sales is a change of status.
		Write(goods.MapPost("/sale-stop", ChangeSaleStopAsync), GoodsDeactivatePermission);
		Write(goods.MapPut("/{goodsId:guid}", UpdateGoodsAsync), GoodsEditPermission);
		Write(goods.MapPost("/{goodsId:guid}/status", ChangeGoodsStatusAsync), GoodsDeactivatePermission);
		Write(goods.MapPost("/{goodsId:guid}/delete", DeleteGoodsAsync), GoodsDeletePermission);
		MapGoodsLookupEndpoints(api);
		MapGoodsFileEndpoints(goods);

		static void Read(RouteHandlerBuilder route, params string[] alternatives) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, GoodsViewPermission, CompanyModuleAccessIntent.Read,
				alternativeReadPermissions: alternatives.Length == 0 ? null : (IReadOnlyList<string>)alternatives)
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy);

		static void Write(RouteHandlerBuilder route, string permission) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, permission, CompanyModuleAccessIntent.Write)
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy);
	}

	private static IQueryable<InventoryGoodsItem> GoodsItemRows(Data.DatabaseContext database, Scope scope) =>
		database.InventoryGoodsItems.Where(x =>
			x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && x.FiscalPeriodId == scope.PeriodId);

	private static async Task<Guid?> InheritedGoodsItemsAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken)
	{
		if (!scope.AllowsWrites || await GoodsItemRows(database, scope).AnyAsync(cancellationToken))
		{
			return null;
		}

		var start = await database.FiscalPeriods.Where(x => x.Id == scope.PeriodId && x.CompanyId == scope.CompanyId)
			.Select(x => x.StartDate).SingleAsync(cancellationToken);
		return await database.FiscalPeriods
			.Where(x => x.CompanyId == scope.CompanyId && x.StartDate < start
				&& database.InventoryGoodsItems.Any(g => g.FiscalPeriodId == x.Id && g.CompanyId == scope.CompanyId
					&& g.TenantId == scope.TenantId))
			.OrderByDescending(x => x.StartDate).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(cancellationToken);
	}

	/// <summary>The items this period shows, its own or the inherited ones.</summary>
	private static async Task<IQueryable<InventoryGoodsItem>> CurrentGoodsItemsAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken)
	{
		var source = await InheritedGoodsItemsAsync(database, scope, cancellationToken) is { } earlier
			? scope with { PeriodId = earlier }
			: scope;
		return GoodsItemRows(database, source).Where(x => !x.IsRemoved);
	}

	/// <summary>Stable keys of the groups that have at least one item in this period.</summary>
	private static async Task<HashSet<Guid>> GroupsWithGoodsAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken) =>
		(await (await CurrentGoodsItemsAsync(database, scope, cancellationToken)).Select(x => x.GroupKey).Distinct()
			.ToListAsync(cancellationToken)).ToHashSet();

	private static IEnumerable<Microsoft.EntityFrameworkCore.ChangeTracking.PropertyEntry> GoodsColumns(
		Data.DatabaseContext database, InventoryGoodsItem item) =>
		database.Entry(item).Properties.Where(x => !GoodsRowColumns.Contains(x.Metadata.Name));

	/// <summary>Gives a period without items its own copy of the inherited ones, once.</summary>
	internal static async Task SnapshotGoodsItemsAsync(
		Data.DatabaseContext database, Guid tenantId, Guid companyId, Guid periodId, Guid userId, DateTime now,
		CancellationToken cancellationToken)
	{
		var scope = new Scope(tenantId, companyId, periodId, userId, AllowsWrites: true);
		if (await InheritedGoodsItemsAsync(database, scope, cancellationToken) is not { } source)
		{
			return;
		}

		foreach (var row in await GoodsItemRows(database, scope with { PeriodId = source }).AsNoTracking()
			.ToListAsync(cancellationToken))
		{
			var copy = new InventoryGoodsItem
			{
				FiscalPeriodId = periodId,
				CreatedAtUtc = now,
				CreatedByUserId = userId,
				UpdatedAtUtc = now,
				UpdatedByUserId = userId,
			};
			var values = GoodsColumns(database, row).ToDictionary(x => x.Metadata.Name, x => x.CurrentValue, StringComparer.Ordinal);
			database.InventoryGoodsItems.Add(copy);
			foreach (var column in GoodsColumns(database, copy))
			{
				column.CurrentValue = values[column.Metadata.Name];
			}
		}

		await database.SaveChangesAsync(cancellationToken);
	}

	/// <summary>Is this the version the client read, here or as the identical row this one was copied from?</summary>
	private static async Task<bool> SameGoodsVersionAsync(
		Data.DatabaseContext database, Scope scope, InventoryGoodsItem item, string? rowVersion, CancellationToken cancellationToken)
	{
		if (!TryDecode(rowVersion, out var version))
		{
			return false;
		}

		if (version.SequenceEqual(item.RowVersion))
		{
			return true;
		}

		if (item.UpdatedAtUtc != item.CreatedAtUtc)
		{
			return false;
		}

		var read = await database.InventoryGoodsItems.AsNoTracking()
			.SingleOrDefaultAsync(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId
				&& x.StableKey == item.StableKey && x.RowVersion == version, cancellationToken);
		if (read is null)
		{
			return false;
		}

		var values = GoodsColumns(database, read).ToDictionary(x => x.Metadata.Name, x => x.CurrentValue, StringComparer.Ordinal);
		return GoodsColumns(database, item).All(x => Equals(x.CurrentValue, values[x.Metadata.Name]));
	}

	private static async Task<GoodsListResponse> GoodsResponseAsync(
		Data.DatabaseContext database, Scope scope, DateOnly today, CancellationToken cancellationToken)
	{
		var settings = await GoodsSettingsAsync(database, scope, cancellationToken);
		var separator = settings?.Separator ?? string.Empty;
		var groups = (await CurrentGoodsGroupsAsync(database, scope, cancellationToken)).ToDictionary(x => x.StableKey);
		var items = await (await CurrentGoodsItemsAsync(database, scope, cancellationToken)).AsNoTracking()
			.ToListAsync(cancellationToken);

		// The names a row refers to, so a viewer of goods needs no permission of the unit or tax identifier screens.
		var unitSource = await InheritedFromAsync(database, scope, cancellationToken) ?? scope.PeriodId;
		var units = await database.UnitOfMeasureVersions.AsNoTracking()
			.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && x.FiscalPeriodId == unitSource && !x.IsRemoved)
			.OrderBy(x => x.Code).ToListAsync(cancellationToken);
		var taxes = await TaxIds(database, scope).AsNoTracking().OrderBy(x => x.Code).ToListAsync(cancellationToken);

		string CodeOf(InventoryGoodsItem item)
		{
			var parts = new List<string>();
			if (item.Serial.Length > 0)
			{
				parts.Add(item.Serial);
			}

			for (var key = item.GroupKey; groups.TryGetValue(key, out var group); key = group.ParentKey)
			{
				parts.Insert(0, group.Code);
			}

			return string.Join(separator, parts);
		}

		return new GoodsListResponse(
			scope.PeriodId,
			scope.AllowsWrites,
			settings is not null,
			settings?.ItemSerialEnabled ?? true,
			settings?.AllowManualCode ?? false,
			items.Select(x => new GoodsRow(
				x.StableKey, CodeOf(x), x.GroupKey, x.Serial, x.Title, x.LatinTitle, x.ExternalCode, x.TechnicalNumber,
				GoodsKinds[(int)x.Kind], x.UnitId, x.NatureId, ValuationNames[(int)x.Valuation], x.ValueClassId,
				ReserveNames[(int)x.ReserveLevel], x.TaxId, x.TaxTitle, x.TaxGroupId, x.CanBuy, x.CanSell, x.CanMake,
				x.IsNonStock, x.HasSerialNumbers, x.HasExpiryDate, x.ReservesByFactor, x.HoldsOnReceipt, x.HoldsOnIssue,
				x.TechnicalSpec, x.MakerId, x.OtherSpec, x.Length, x.Width, x.Height, x.Weight, x.Extra1, x.Extra2,
				x.Description, GoodsStatusNames[(int)x.Status], x.StatusReason, x.UpdatedAtUtc,
				Convert.ToBase64String(x.RowVersion), InventoryGoodsVariants.Parse(x.Variants),
				InventoryGoodsStock.Parse(x.Stock)))
				.OrderBy(x => x.Code, StringComparer.Ordinal).ToList(),
			units.Select(x => new GoodsOption(
				x.UnitOfMeasureId, x.Name, x.Status == UnitOfMeasureStatus.Active)).ToList(),
			taxes.Select(x => new GoodsOption(
				x.Id, $"{x.Code} - {x.Title}", x.Status == InventoryTaxIdStatus.Active && !(x.ExpiresOn < today))).ToList(),
			await GoodsAttributesAsync(database, scope, cancellationToken),
			await GoodsWarehousesAsync(database, scope, cancellationToken),
			await GoodsCentersAsync(database, scope, cancellationToken),
			taxes.Select(x => new GoodsTaxDetail(x.Id, x.VatRate, (int)x.Kind, x.EffectiveOn, x.ExpiresOn)).ToList());
	}

	private static async Task<IResult> GoodsListAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, [FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken) =>
		Verified(httpContext) is { } scope
			? TypedResults.Ok(await GoodsResponseAsync(
				database, scope, DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime), cancellationToken))
			: ContextRequired();

	private const string GoodsMessageEvent = "GoodsMessage";
	private const int MaxGoodsMessage = 250;

	private static Task<IResult> GoodsHistoryAsync(
		Guid goodsId, HttpContext httpContext, [FromServices] Data.DatabaseContext database, CancellationToken cancellationToken) =>
		GoodsEventsAsync(goodsId, null, httpContext, database, cancellationToken);

	private static Task<IResult> GoodsStatusHistoryAsync(
		Guid goodsId, HttpContext httpContext, [FromServices] Data.DatabaseContext database, CancellationToken cancellationToken) =>
		GoodsEventsAsync(goodsId, "GoodsStatusChanged", httpContext, database, cancellationToken);

	private static Task<IResult> GoodsMessagesAsync(
		Guid goodsId, HttpContext httpContext, [FromServices] Data.DatabaseContext database, CancellationToken cancellationToken) =>
		GoodsEventsAsync(goodsId, GoodsMessageEvent, httpContext, database, cancellationToken);

	private static async Task<IResult> GoodsEventsAsync(
		Guid goodsId, string? only, HttpContext httpContext, Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var items = await CurrentGoodsItemsAsync(database, scope, cancellationToken);
		return await items.AnyAsync(x => x.StableKey == goodsId, cancellationToken)
			? TypedResults.Ok(await HistoryEntriesAsync(database, scope, GoodsItemEntity, goodsId, cancellationToken, only))
			: NotFound();
	}

	/// <summary>A message is kept with the item's history: its writer and time are the server's and it cannot be edited.</summary>
	private static async Task<IResult> AddGoodsMessageAsync(
		Guid goodsId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<GoodsMessageRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		if (request.PeriodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		var text = StorageCenterRules.Clean(request.Text);
		if (text.Length is 0 or > MaxGoodsMessage)
		{
			return GoodsInvalid("متن پیام را بنویسید (حداکثر ۲۵۰ نویسه).");
		}

		var items = await CurrentGoodsItemsAsync(database, scope, cancellationToken);
		if (!await items.AnyAsync(x => x.StableKey == goodsId, cancellationToken))
		{
			return NotFound();
		}

		AddHistory(database, httpContext, scope, GoodsItemEntity, goodsId, GoodsMessageEvent,
			timeProvider.GetUtcNow().UtcDateTime, [new FieldChange("پیام", string.Empty, text)]);
		await database.SaveChangesAsync(cancellationToken);
		return TypedResults.Ok(await HistoryEntriesAsync(database, scope, GoodsItemEntity, goodsId, cancellationToken, GoodsMessageEvent));
	}

	private static Microsoft.AspNetCore.Http.HttpResults.ValidationProblem GoodsInvalid(string error) =>
		TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["goods"] = [error] });

	private static IResult GoodsRule(string code, string title) => Problem(StatusCodes.Status409Conflict, code, title);

	/// <summary>
	/// One write under the period lock: the period first gets its own copy of the groups and items, then the change
	/// runs on tracked rows. Nothing is kept when the change is refused. The settings save takes the same lock, so
	/// the structure cannot change between the check of an item and its commit.
	/// </summary>
	private static async Task<IResult> WriteGoodsAsync(
		Data.DatabaseContext database, Scope scope, Guid periodId, DateTime now,
		Func<InventoryCodingSettings, Task<IResult?>> change, CancellationToken cancellationToken)
	{
		if (periodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		try
		{
			await using var transaction = await SerializableAsync(database, scope, cancellationToken);
			var settings = await GoodsSettingsAsync(database, scope, cancellationToken);
			if (settings is null)
			{
				return AttributeSettingsMissing();
			}

			await SnapshotGoodsGroupsAsync(
				database, scope.TenantId, scope.CompanyId, scope.PeriodId, scope.UserId, now, cancellationToken);
			await SnapshotGoodsItemsAsync(
				database, scope.TenantId, scope.CompanyId, scope.PeriodId, scope.UserId, now, cancellationToken);
			await StoreDefaultLookupsAsync(database, scope, now, cancellationToken);
			if (await change(settings) is { } refusal)
			{
				return refusal;
			}

			await database.SaveChangesAsync(cancellationToken);
			if (transaction is not null)
			{
				await transaction.CommitAsync(cancellationToken);
			}

			return TypedResults.Ok(await GoodsResponseAsync(
				database, scope, DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, TimeZoneInfo.Local)), cancellationToken));
		}
		catch (DbUpdateConcurrencyException)
		{
			return Conflict();
		}
		catch (DbUpdateException exception) when (exception.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 or 1205 })
		{
			return Conflict();
		}
		catch (Exception exception) when (Infrastructure.Licensing.CompanySeatConcurrency.IsRetryableFailure(exception))
		{
			return Conflict();
		}
	}

	/// <summary>
	/// Checks the request and writes it on the item; returns why it cannot be done, or null. A link is checked only
	/// when it changes, so an item keeps the ones that were deactivated after it got them.
	/// </summary>
	private static async Task<IResult?> ApplyGoodsAsync(
		Data.DatabaseContext database, Scope scope, InventoryCodingSettings settings, InventoryGoodsItem item,
		SaveGoodsRequest request, bool isNew, DateOnly today, bool canStop, CancellationToken cancellationToken)
	{
		var kind = Array.IndexOf(GoodsKinds, request.Kind);
		var valuation = Array.IndexOf(ValuationNames, request.Valuation);
		var reserve = Array.IndexOf(ReserveNames, request.ReserveLevel);
		if (kind < 0 || valuation < 0 || reserve < 0)
		{
			return GoodsInvalid("نوع، روش قیمت‌گذاری یا سطح رزرو شناخته‌شده نیست.");
		}

		if (request.GroupId is not { } groupId || request.UnitId is not { } unitId || request.NatureId is not { } natureId)
		{
			return GoodsInvalid("طبقه، واحد سنجش و ماهیت کالا را انتخاب کنید.");
		}

		var before = (Group: item.GroupKey, Unit: item.UnitId, Nature: item.NatureId, Value: item.ValueClassId,
			TaxGroup: item.TaxGroupId, Maker: item.MakerId, Tax: item.TaxId);

		item.Kind = (InventoryGoodsKind)kind;
		item.Valuation = (InventoryValuationMethod)valuation;
		item.ReserveLevel = (InventoryReserveLevel)reserve;
		item.GroupKey = groupId;
		item.UnitId = unitId;
		item.NatureId = natureId;
		item.ValueClassId = request.ValueClassId;
		item.TaxGroupId = request.TaxGroupId;
		item.MakerId = request.MakerId;
		item.TaxId = request.TaxId;
		item.Title = StorageCenterRules.Clean(request.Title);
		item.NormalizedTitle = StorageCenterRules.NameKey(item.Title);
		item.LatinTitle = StorageCenterRules.Clean(request.LatinTitle);
		item.ExternalCode = StorageCenterRules.Clean(request.ExternalCode);
		item.TechnicalNumber = StorageCenterRules.Clean(request.TechnicalNumber);
		item.TaxTitle = StorageCenterRules.Clean(request.TaxTitle);
		item.CanBuy = request.CanBuy;
		item.CanSell = request.CanSell;
		item.CanMake = request.CanMake;
		item.IsNonStock = request.IsNonStock;
		item.HasSerialNumbers = request.HasSerialNumbers;
		item.HasExpiryDate = request.HasExpiryDate;
		item.ReservesByFactor = request.ReservesByFactor;
		item.HoldsOnReceipt = request.HoldsOnReceipt;
		item.HoldsOnIssue = request.HoldsOnIssue;
		item.TechnicalSpec = StorageCenterRules.Clean(request.TechnicalSpec);
		item.OtherSpec = StorageCenterRules.Clean(request.OtherSpec);
		item.Length = request.Length;
		item.Width = request.Width;
		item.Height = request.Height;
		item.Weight = request.Weight;
		item.Extra1 = StorageCenterRules.Clean(request.Extra1);
		item.Extra2 = StorageCenterRules.Clean(request.Extra2);
		item.Description = (request.Description ?? string.Empty).Trim();
		if (InventoryGoodsItemRules.Invalid(item) is { } error)
		{
			return GoodsInvalid(error);
		}

		var items = GoodsItemRows(database, scope).Where(x => !x.IsRemoved && x.StableKey != item.StableKey);
		if (isNew || before.Group != groupId)
		{
			var group = await GoodsGroupRows(database, scope)
				.SingleOrDefaultAsync(x => !x.IsRemoved && x.StableKey == groupId, cancellationToken);
			if (group is null)
			{
				return GoodsInvalid("طبقهٔ کالا پیدا نشد.");
			}

			if (!group.IsActive)
			{
				return GoodsRule("inventory_goods_link_inactive", $"طبقهٔ «{group.Title}» غیرفعال است.");
			}

			if (!group.IsLastLayer)
			{
				return GoodsRule("inventory_goods_group_not_last",
					$"گروه «{group.Title}» زیرگروه دارد و کالا مستقیم زیر آن تعریف نمی‌شود.");
			}
		}

		if (settings.UniqueName && await items.AnyAsync(x => x.NormalizedTitle == item.NormalizedTitle, cancellationToken))
		{
			return GoodsRule("inventory_goods_title_taken", "کالای دیگری همین عنوان را دارد.");
		}

		if (settings.UniqueLatinName && item.LatinTitle.Length > 0
			&& await items.AnyAsync(x => x.LatinTitle == item.LatinTitle, cancellationToken))
		{
			return GoodsRule("inventory_goods_latin_taken", "کالای دیگری همین عنوان انگلیسی را دارد.");
		}

		if (item.ExternalCode.Length > 0 && await items.Where(x => x.ExternalCode == item.ExternalCode)
			.Select(x => x.Title).FirstOrDefaultAsync(cancellationToken) is { } twin)
		{
			return GoodsRule("inventory_goods_external_code_taken", $"این کد مرجع خارجی برای «{twin}» ثبت شده است.");
		}

		if (isNew || before.Unit != unitId)
		{
			var source = await InheritedFromAsync(database, scope, cancellationToken) ?? scope.PeriodId;
			var unit = await database.UnitOfMeasureVersions.AsNoTracking().SingleOrDefaultAsync(x =>
				x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && x.FiscalPeriodId == source
				&& x.UnitOfMeasureId == unitId && !x.IsRemoved, cancellationToken);
			if (unit is null)
			{
				return GoodsInvalid("واحد سنجش پیدا نشد.");
			}

			if (unit.Status != UnitOfMeasureStatus.Active)
			{
				return GoodsRule("inventory_goods_link_inactive", $"واحد سنجش «{unit.Name}» فعال نیست.");
			}
		}

		foreach (var (id, previous, lookupKind, label) in new[]
		{
			((Guid?)natureId, (Guid?)before.Nature, InventoryGoodsLookupKind.Nature, "ماهیت کالا"),
			(item.ValueClassId, before.Value, InventoryGoodsLookupKind.ValueClass, "نوع ارزش"),
			(item.TaxGroupId, before.TaxGroup, InventoryGoodsLookupKind.TaxGroup, "گروه مالیاتی"),
			(item.MakerId, before.Maker, InventoryGoodsLookupKind.Maker, "سازنده"),
		})
		{
			if (id is null || (!isNew && id == previous))
			{
				continue;
			}

			// The defaults stored by this very write are still pending in the context.
			var entry = database.InventoryGoodsLookups.Local.FirstOrDefault(x => x.Id == id && x.CompanyId == scope.CompanyId)
				?? await GoodsLookups(database, scope).SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
			if (entry is null || entry.Kind != lookupKind)
			{
				return GoodsInvalid($"{label} پیدا نشد.");
			}

			if (!entry.IsActive)
			{
				return GoodsRule("inventory_goods_link_inactive", $"«{entry.Title}» غیرفعال است.");
			}
		}

		if (item.TaxId is { } taxId && (isNew || before.Tax != taxId))
		{
			var tax = await TaxIds(database, scope).AsNoTracking().SingleOrDefaultAsync(x => x.Id == taxId, cancellationToken);
			if (tax is null)
			{
				return GoodsInvalid("شناسهٔ مالیاتی پیدا نشد.");
			}

			if (tax.Status != InventoryTaxIdStatus.Active || tax.ExpiresOn < today)
			{
				return GoodsRule("inventory_goods_link_inactive",
					$"شناسهٔ {tax.Code} فعال نیست یا منقضی شده و نمی‌تواند به کالا وصل شود.");
			}
		}

		if (request.Variants is { } variants
			&& await ApplyVariantsAsync(database, scope, item, variants, cancellationToken) is { } broken)
		{
			return broken;
		}

		// The main unit may have changed, so what is already stored is checked against it too.
		if (await ApplyStockAsync(database, scope, item, request.Stock, canStop, today, cancellationToken) is { } unfit)
		{
			return unfit;
		}

		return await NumberGoodsAsync(database, scope, settings, item, request.Serial, isNew || before.Group != groupId,
			cancellationToken);
	}

	/// <summary>Gives the item its row number inside its group, by the coding settings of the period.</summary>
	private static async Task<IResult?> NumberGoodsAsync(
		Data.DatabaseContext database, Scope scope, InventoryCodingSettings settings, InventoryGoodsItem item,
		string? requested, bool moved, CancellationToken cancellationToken)
	{
		var others = GoodsItemRows(database, scope)
			.Where(x => !x.IsRemoved && x.GroupKey == item.GroupKey && x.StableKey != item.StableKey);
		if (!settings.ItemSerialEnabled)
		{
			item.Serial = item.SerialKey = string.Empty;
			return await others.AnyAsync(cancellationToken)
				? GoodsRule("inventory_goods_single_per_group",
					"ردیف کالا در تنظیمات غیرفعال است؛ هر طبقهٔ آخر فقط یک کالا می‌پذیرد.")
				: null;
		}

		var used = await others.Select(x => x.Serial).ToListAsync(cancellationToken);
		var wanted = settings.AllowManualCode ? InventoryGoodsGroupRules.Code(requested) : string.Empty;
		if (wanted.Length == 0)
		{
			if (!moved)
			{
				return null;
			}

			if (InventoryGoodsItemRules.NextSerial(used, settings.ItemSerialKind, settings.ItemSerialLength) is not { } next)
			{
				return GoodsRule("inventory_goods_group_full", "ظرفیت ردیف کالا در این طبقه تمام شده است.");
			}

			wanted = next;
		}
		else if (!InventoryGoodsGroupRules.CodeFits(wanted, settings.ItemSerialKind, settings.ItemSerialLength))
		{
			return GoodsInvalid("ردیف کالا با نوع و طول تعیین‌شده در تنظیمات کدینگ سازگار نیست.");
		}
		else if (used.Contains(wanted))
		{
			return GoodsRule("inventory_goods_code_taken", "این کد برای کالای دیگری ثبت شده است.");
		}

		item.Serial = item.SerialKey = wanted;
		return null;
	}

	private static async Task<List<FieldChange>> GoodsChangesAsync(
		Data.DatabaseContext database, Scope scope, InventoryGoodsItem? before, InventoryGoodsItem after,
		CancellationToken cancellationToken)
	{
		var groups = await GoodsGroupRows(database, scope).AsNoTracking()
			.ToDictionaryAsync(x => x.StableKey, x => x.Title, cancellationToken);
		var units = await database.UnitOfMeasureVersions.AsNoTracking()
			.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && x.FiscalPeriodId == scope.PeriodId
				&& (x.UnitOfMeasureId == after.UnitId || (before != null && x.UnitOfMeasureId == before.UnitId)))
			.ToListAsync(cancellationToken);
		var lookups = (await GoodsLookups(database, scope).AsNoTracking().ToListAsync(cancellationToken))
			.Concat(database.InventoryGoodsLookups.Local)
			.DistinctBy(x => x.Id).ToDictionary(x => x.Id, x => x.Title);
		var combinationTaxes = (InventoryGoodsStock.Parse(after.Stock).CombinationTaxes?.Rows ?? [])
			.Concat(InventoryGoodsStock.Parse(before?.Stock).CombinationTaxes?.Rows ?? []).Select(x => x.TaxId).ToList();
		var taxes = await TaxIds(database, scope).AsNoTracking()
			.Where(x => x.Id == after.TaxId || (before != null && x.Id == before.TaxId) || combinationTaxes.Contains(x.Id))
			.ToDictionaryAsync(x => x.Id, x => x.Code, cancellationToken);

		static string Text(decimal? value) =>
			value?.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
		static string YesNo(bool value) => value ? "بله" : "خیر";
		string Lookup(Guid? id) => id is { } key && lookups.TryGetValue(key, out var title) ? title : string.Empty;

		var attributes = await GoodsAttributesAsync(database, scope, cancellationToken);
		var allUnits = await database.UnitOfMeasureVersions.AsNoTracking()
			.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && x.FiscalPeriodId == scope.PeriodId)
			.ToListAsync(cancellationToken);
		string UnitName(Guid id) => allUnits.FirstOrDefault(u => u.UnitOfMeasureId == id)?.Name ?? string.Empty;

		var warehouses = (await GoodsWarehousesAsync(database, scope, cancellationToken)).ToDictionary(x => x.Id, x => x.Title);
		var factorTitles = attributes.ToDictionary(x => x.Id, x => x.Title);
		var goodsTitles = await GoodsItemRows(database, scope).Where(x => !x.IsRemoved)
			.ToDictionaryAsync(x => x.StableKey, x => x.Title, cancellationToken);
		var centerTitles = (await GoodsCentersAsync(database, scope, cancellationToken)).ToDictionary(x => x.Id, x => x.Title);
		foreach (var (id, title) in lookups)
		{
			factorTitles[id] = title;
		}

		(string Label, Func<InventoryGoodsItem, string> Read)[] fields =
		[
			("طبقه کالا", x => groups.GetValueOrDefault(x.GroupKey, string.Empty)),
			("ردیف کالا", x => x.Serial),
			("عنوان", x => x.Title),
			("عنوان انگلیسی", x => x.LatinTitle),
			("کد مرجع خارجی", x => x.ExternalCode),
			("شماره فنی", x => x.TechnicalNumber),
			("کالا / خدمت", x => x.Kind == InventoryGoodsKind.Service ? "خدمت" : "کالا"),
			("واحد سنجش", x => units.FirstOrDefault(u => u.UnitOfMeasureId == x.UnitId)?.Name ?? string.Empty),
			("ماهیت کالا", x => Lookup(x.NatureId)),
			("روش قیمت‌گذاری", x => ValuationNames[(int)x.Valuation]),
			("نوع ارزش", x => Lookup(x.ValueClassId)),
			("سطح رزرو", x => ReserveNames[(int)x.ReserveLevel]),
			("شناسه مالیاتی", x => x.TaxId is { } id ? taxes.GetValueOrDefault(id, string.Empty) : string.Empty),
			("شرح مالیاتی", x => x.TaxTitle),
			("گروه مالیاتی", x => Lookup(x.TaxGroupId)),
			("خریدنی", x => YesNo(x.CanBuy)),
			("قابل فروش", x => YesNo(x.CanSell)),
			("ساختنی", x => YesNo(x.CanMake)),
			("غیرموجودی", x => YesNo(x.IsNonStock)),
			("دارای سریال", x => YesNo(x.HasSerialNumbers)),
			("تاریخ مصرف", x => YesNo(x.HasExpiryDate)),
			("رزرو بر اساس عامل", x => YesNo(x.ReservesByFactor)),
			("معلق در اسناد ورودی", x => YesNo(x.HoldsOnReceipt)),
			("معلق در اسناد خروجی", x => YesNo(x.HoldsOnIssue)),
			("مشخصات فنی", x => x.TechnicalSpec),
			("سازنده", x => Lookup(x.MakerId)),
			("سایر مشخصات", x => x.OtherSpec),
			("طول", x => Text(x.Length)),
			("عرض", x => Text(x.Width)),
			("ارتفاع", x => Text(x.Height)),
			("وزن", x => Text(x.Weight)),
			("فیلد اختیاری ۱", x => x.Extra1),
			("فیلد اختیاری ۲", x => x.Extra2),
			("توضیحات", x => x.Description),
			("ویژگی‌ها", x => VariantsText(InventoryGoodsVariants.Parse(x.Variants), attributes)),
			("وضعیت و واحد ترکیب‌ها", x => CombinationsText(InventoryGoodsVariants.Parse(x.Variants), attributes, UnitName)),
			("واحدهای فرعی", x => SubUnitsText(InventoryGoodsStock.Parse(x.Stock), UnitName)),
			("انبارهای کالا", x => GoodsWarehousesText(InventoryGoodsStock.Parse(x.Stock), warehouses)),
			("عامل‌های کنترل موجودی", x => FactorsText(InventoryGoodsStock.Parse(x.Stock), factorTitles)),
			("سیاست کنترل موجودی", x => PolicyText(InventoryGoodsStock.Parse(x.Stock).Policy)),
			("بارکدها", x => BarcodesText(InventoryGoodsStock.Parse(x.Stock))),
			("الگوی بارکد", x => PatternsText(InventoryGoodsStock.Parse(x.Stock), factorTitles)),
			("کالاهای جایگزین", x => SubstitutesText(InventoryGoodsStock.Parse(x.Stock), goodsTitles, attributes)),
			("اطلاعات سفارش‌گذاری", x => ReordersText(InventoryGoodsStock.Parse(x.Stock), centerTitles)),
			("یادداشت‌ها", x => NotesText(InventoryGoodsStock.Parse(x.Stock))),
			("اجزای کالا", x => FormulasText(InventoryGoodsStock.Parse(x.Stock), goodsTitles)),
			("شناسهٔ مالیاتی ترکیب‌ها", x => CombinationTaxText(InventoryGoodsStock.Parse(x.Stock).CombinationTaxes, taxes)),
			("کد تفصیلی", x => InventoryGoodsStock.Parse(x.Stock).Subsidiary?.Code ?? string.Empty),
			("عنوان تفصیلی", x => InventoryGoodsStock.Parse(x.Stock).Subsidiary?.Title ?? string.Empty),
			("گروه‌بندی‌ها", x => string.Join("، ", (InventoryGoodsStock.Parse(x.Stock).Groupings ?? [])
				.Select(id => factorTitles.GetValueOrDefault(id, string.Empty)))),
			("توقف فروش", x => StopText(InventoryGoodsStock.Parse(x.Stock).SaleStop)),
			// On its own too: a typed reason may read like the date in the text above.
			("پایان توقف فروش", x => InventoryGoodsStock.Parse(x.Stock).SaleStop?.Until?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty),
			("ارزها", x => CurrencyText(InventoryGoodsStock.Parse(x.Stock).Currency, Lookup, attributes)),
		];
		return fields.Select(x => new FieldChange(x.Label, before is null ? string.Empty : x.Read(before), x.Read(after)))
			// A new item records what it was given, not the switches that are simply off.
			.Where(x => x.Old != x.New && !(before is null && x.New == "خیر"))
			.ToList();
	}

	private static async Task<IResult> CreateGoodsAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, [FromServices] TimeProvider timeProvider, [FromServices] Infrastructure.Tenancy.CompanyAccessService companyAccess,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<SaveGoodsRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		if (request.Id is not { } id || id == Guid.Empty)
		{
			return GoodsInvalid("شناسهٔ کالای تازه ارسال نشده است.");
		}

		var canStop = await companyAccess.HasPermissionAsync(scope.UserId, scope.CompanyId, GoodsDeactivatePermission, cancellationToken);
		var now = timeProvider.GetUtcNow().UtcDateTime;
		var today = DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);
		return await WriteGoodsAsync(database, scope, request.PeriodId, now, async settings =>
		{
			// The id belongs to one item for ever, in every period and company.
			if (await database.InventoryGoodsItems.AnyAsync(x => x.StableKey == id, cancellationToken))
			{
				return Conflict();
			}

			if (await GoodsItemRows(database, scope).CountAsync(x => !x.IsRemoved, cancellationToken) >= MaxGoodsItems)
			{
				return GoodsRule("inventory_goods_limit", "تعداد کالاها به سقف مجاز رسیده است.");
			}

			var item = new InventoryGoodsItem
			{
				TenantId = scope.TenantId,
				CompanyId = scope.CompanyId,
				FiscalPeriodId = scope.PeriodId,
				StableKey = id,
				Status = InventoryGoodsStatus.Active,
				CreatedAtUtc = now,
				CreatedByUserId = scope.UserId,
				UpdatedAtUtc = now,
				UpdatedByUserId = scope.UserId,
			};
			if (await ApplyGoodsAsync(database, scope, settings, item, request, isNew: true, today, canStop, cancellationToken) is { } refusal)
			{
				return refusal;
			}

			database.InventoryGoodsItems.Add(item);
			AddHistory(database, httpContext, scope, GoodsItemEntity, id, "GoodsCreated", now,
				await GoodsChangesAsync(database, scope, null, item, cancellationToken));
			return null;
		}, cancellationToken);
	}

	private static async Task<IResult> UpdateGoodsAsync(
		Guid goodsId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider, [FromServices] Infrastructure.Tenancy.CompanyAccessService companyAccess, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<SaveGoodsRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		var canStop = await companyAccess.HasPermissionAsync(scope.UserId, scope.CompanyId, GoodsDeactivatePermission, cancellationToken);
		var now = timeProvider.GetUtcNow().UtcDateTime;
		var today = DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);
		return await WriteGoodsAsync(database, scope, request.PeriodId, now, async settings =>
		{
			var item = await GoodsItemRows(database, scope)
				.SingleOrDefaultAsync(x => !x.IsRemoved && x.StableKey == goodsId, cancellationToken);
			if (item is null)
			{
				return NotFound();
			}

			if (!await SameGoodsVersionAsync(database, scope, item, request.RowVersion, cancellationToken))
			{
				return Conflict();
			}

			var before = (InventoryGoodsItem)database.Entry(item).CurrentValues.ToObject();
			if (await ApplyGoodsAsync(database, scope, settings, item, request, isNew: false, today, canStop, cancellationToken) is { } refusal)
			{
				return refusal;
			}

			item.UpdatedAtUtc = now;
			item.UpdatedByUserId = scope.UserId;
			// The row is always written, so a stale version is refused even when nothing else changed.
			database.Entry(item).Property(x => x.UpdatedByUserId).IsModified = true;
			var changes = await GoodsChangesAsync(database, scope, before, item, cancellationToken);
			if (changes.Count > 0)
			{
				AddHistory(database, httpContext, scope, GoodsItemEntity, goodsId, "GoodsUpdated", now, changes);
			}

			return null;
		}, cancellationToken);
	}

	private static async Task<IResult> ChangeGoodsStatusAsync(
		Guid goodsId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<GoodsStatusRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		var status = Array.IndexOf(GoodsStatusNames, request.Status);
		var reason = StorageCenterRules.Clean(request.Reason);
		if (status < 0)
		{
			return GoodsInvalid("وضعیت شناخته‌شده نیست.");
		}

		if (status != (int)InventoryGoodsStatus.Active && reason.Length == 0)
		{
			return GoodsInvalid("دلیل تغییر وضعیت را بنویسید.");
		}

		if (reason.Length > InventoryGoodsItemRules.MaxReason)
		{
			return GoodsInvalid("دلیل حداکثر ۵۰۰ نویسه است.");
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		return await WriteGoodsAsync(database, scope, request.PeriodId, now, async _ =>
		{
			var item = await GoodsItemRows(database, scope)
				.SingleOrDefaultAsync(x => !x.IsRemoved && x.StableKey == goodsId, cancellationToken);
			if (item is null)
			{
				return NotFound();
			}

			if (!await SameGoodsVersionAsync(database, scope, item, request.RowVersion, cancellationToken))
			{
				return Conflict();
			}

			if ((int)item.Status == status)
			{
				return null;
			}

			var changes = new List<FieldChange>
			{
				new("وضعیت", GoodsStatusTitles[(int)item.Status], GoodsStatusTitles[status]),
			};
			if (reason.Length > 0)
			{
				changes.Add(new("دلیل", item.StatusReason, reason));
			}

			AddHistory(database, httpContext, scope, GoodsItemEntity, goodsId, "GoodsStatusChanged", now, changes);
			item.Status = (InventoryGoodsStatus)status;
			item.StatusReason = reason;
			item.UpdatedAtUtc = now;
			item.UpdatedByUserId = scope.UserId;
			return null;
		}, cancellationToken);
	}

	private static async Task<IResult> DeleteGoodsAsync(
		Guid goodsId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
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

		var now = timeProvider.GetUtcNow().UtcDateTime;
		return await WriteGoodsAsync(database, scope, request.PeriodId, now, async _ =>
		{
			var item = await GoodsItemRows(database, scope)
				.SingleOrDefaultAsync(x => !x.IsRemoved && x.StableKey == goodsId, cancellationToken);
			if (item is null)
			{
				return NotFound();
			}

			if (!await SameGoodsVersionAsync(database, scope, item, request.RowVersion, cancellationToken))
			{
				return Conflict();
			}

			AddHistory(database, httpContext, scope, GoodsItemEntity, goodsId, "GoodsDeleted", now,
				[new FieldChange("کالا", item.Title, string.Empty)]);
			item.IsRemoved = true;
			item.SerialKey = item.Id.ToString("N");
			item.UpdatedAtUtc = now;
			item.UpdatedByUserId = scope.UserId;
			return null;
		}, cancellationToken);
	}
}

public sealed record SaveGoodsRequest(
	Guid PeriodId, Guid? Id, string? RowVersion, Guid? GroupId, string? Serial, string? Title, string? LatinTitle,
	string? ExternalCode, string? TechnicalNumber, string? Kind, Guid? UnitId, Guid? NatureId, string? Valuation,
	Guid? ValueClassId, string? ReserveLevel, Guid? TaxId, string? TaxTitle, Guid? TaxGroupId, bool CanBuy, bool CanSell,
	bool CanMake, bool IsNonStock, bool HasSerialNumbers, bool HasExpiryDate, bool ReservesByFactor, bool HoldsOnReceipt,
	bool HoldsOnIssue, string? TechnicalSpec, Guid? MakerId, string? OtherSpec, decimal? Length, decimal? Width,
	decimal? Height, decimal? Weight, string? Extra1, string? Extra2, string? Description,
	// Null leaves the attributes and combinations of the item as they are.
	InventoryGoodsVariants? Variants = null,
	// Null leaves the units, warehouses, factors and policy as they are.
	InventoryGoodsStock? Stock = null);

public sealed record GoodsMessageRequest(Guid PeriodId, string? Text);
public sealed record GoodsStatusRequest(Guid PeriodId, string? RowVersion, string? Status, string? Reason);

public sealed record GoodsRow(
	Guid Id, string Code, Guid GroupId, string Serial, string Title, string LatinTitle, string ExternalCode,
	string TechnicalNumber, string Kind, Guid UnitId, Guid NatureId, string Valuation, Guid? ValueClassId,
	string ReserveLevel, Guid? TaxId, string TaxTitle, Guid? TaxGroupId, bool CanBuy, bool CanSell, bool CanMake,
	bool IsNonStock, bool HasSerialNumbers, bool HasExpiryDate, bool ReservesByFactor, bool HoldsOnReceipt,
	bool HoldsOnIssue, string TechnicalSpec, Guid? MakerId, string OtherSpec, decimal? Length, decimal? Width,
	decimal? Height, decimal? Weight, string Extra1, string Extra2, string Description, string Status,
	string StatusReason, DateTime UpdatedAtUtc, string RowVersion, InventoryGoodsVariants Variants,
	InventoryGoodsStock Stock);

public sealed record GoodsListResponse(
	Guid PeriodId, bool AllowsWrites, bool SettingsSaved, bool SerialEnabled, bool ManualCodeAllowed,
	IReadOnlyList<GoodsRow> Items, IReadOnlyList<GoodsOption> Units, IReadOnlyList<GoodsOption> TaxIds,
	IReadOnlyList<GoodsAttributeOption> Attributes, IReadOnlyList<GoodsWarehouseOption> Warehouses,
	IReadOnlyList<GoodsOption> Centers, IReadOnlyList<GoodsTaxDetail> TaxDetails);

public sealed record GoodsTaxDetail(Guid Id, decimal VatRate, int Kind, DateOnly? EffectiveOn, DateOnly? ExpiresOn);
public sealed record GoodsWarehouseOption(Guid Id, string Title, bool IsActive, string Center);

/// <summary>An attribute of the period's coding settings; every id here is the stable key.</summary>
public sealed record GoodsAttributeOption(Guid Id, string Title, IReadOnlyList<GoodsValueOption> Values);

public sealed record GoodsValueOption(Guid Id, Guid? ParentId, string Code, string Title, bool IsActive, bool IsGroup);

public sealed record GoodsOption(Guid Id, string Title, bool IsActive);
