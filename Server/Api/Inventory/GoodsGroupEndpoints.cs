using Domain;
using Infrastructure.Access;
using Infrastructure.Inventory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>
/// The layered coding of goods: groups of each layer of the current fiscal period (D-182). A period without groups
/// of its own reads those of the latest earlier period and takes its own copy with its first write. The public id of
/// a group is its stable key, so a client keeps working across that copy.
/// </summary>
public static partial class StorageCenterEndpoints
{
	public const string GoodsViewPermission = "inventory.goods.view";
	public const string GoodsCreatePermission = "inventory.goods.create";
	public const string GoodsEditPermission = "inventory.goods.edit";
	public const string GoodsDeactivatePermission = "inventory.goods.deactivate";
	public const string GoodsDeletePermission = "inventory.goods.delete";

	private const string GoodsGroupEntity = "InventoryGoodsGroup";
	private const int MaxGoodsGroups = 20000;

	private static void MapGoodsGroupEndpoints(RouteGroupBuilder api)
	{
		var groups = api.MapGroup("/inventory/goods-groups");
		groups.AddEndpointFilter(new Infrastructure.FiscalPeriods.FiscalPeriodProblemFilter());
		// Every writer needs the list for the row version its own request carries.
		Read(groups.MapGet("", GoodsGroupListAsync),
			GoodsCreatePermission, GoodsEditPermission, GoodsDeactivatePermission, GoodsDeletePermission);
		Read(groups.MapGet("/{groupId:guid}/history", GoodsGroupHistoryAsync));
		Write(groups.MapPost("", CreateGoodsGroupAsync), GoodsCreatePermission);
		Write(groups.MapPut("/{groupId:guid}", UpdateGoodsGroupAsync), GoodsEditPermission);
		Write(groups.MapPost("/{groupId:guid}/status", ChangeGoodsGroupStatusAsync), GoodsDeactivatePermission);
		Write(groups.MapPost("/{groupId:guid}/delete", DeleteGoodsGroupAsync), GoodsDeletePermission);

		static void Read(RouteHandlerBuilder route, params string[] alternatives) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, GoodsViewPermission, CompanyModuleAccessIntent.Read,
				alternativeReadPermissions: alternatives.Length == 0 ? null : (IReadOnlyList<string>)alternatives)
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy);

		static void Write(RouteHandlerBuilder route, string permission) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, permission, CompanyModuleAccessIntent.Write)
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy);
	}

	/// <summary>Every group row of this period, removed ones included.</summary>
	private static IQueryable<InventoryGoodsGroup> GoodsGroupRows(Data.DatabaseContext database, Scope scope) =>
		database.InventoryGoodsGroups.Where(x =>
			x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && x.FiscalPeriodId == scope.PeriodId);

	/// <summary>The earlier period this one still reads from, or null when it has rows of its own or is closed.</summary>
	private static async Task<Guid?> InheritedGoodsGroupsAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken)
	{
		if (!scope.AllowsWrites || await GoodsGroupRows(database, scope).AnyAsync(cancellationToken))
		{
			return null;
		}

		var start = await database.FiscalPeriods.Where(x => x.Id == scope.PeriodId && x.CompanyId == scope.CompanyId)
			.Select(x => x.StartDate).SingleAsync(cancellationToken);
		return await database.FiscalPeriods
			.Where(x => x.CompanyId == scope.CompanyId && x.StartDate < start
				&& database.InventoryGoodsGroups.Any(g => g.FiscalPeriodId == x.Id && g.CompanyId == scope.CompanyId
					&& g.TenantId == scope.TenantId))
			.OrderByDescending(x => x.StartDate).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(cancellationToken);
	}

	private static async Task<List<InventoryGoodsGroup>> CurrentGoodsGroupsAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken)
	{
		var source = await InheritedGoodsGroupsAsync(database, scope, cancellationToken) is { } earlier
			? scope with { PeriodId = earlier }
			: scope;
		return await GoodsGroupRows(database, source).AsNoTracking().Where(x => !x.IsRemoved)
			.OrderBy(x => x.Level).ThenBy(x => x.Code).ToListAsync(cancellationToken);
	}

	/// <summary>
	/// Whether every group of this period still fits the given coding layers. The settings must not be changed so
	/// that a stored group falls outside its layer, and a layer that holds groups keeps its kind and length even
	/// when the stored codes would also fit the new ones.
	/// </summary>
	internal static async Task<bool> GoodsGroupsFitAsync(
		Data.DatabaseContext database, Guid tenantId, Guid companyId, Guid periodId,
		IReadOnlyList<(InventoryCodeKind Kind, int Length)> layers,
		IReadOnlyList<(InventoryCodeKind Kind, int Length)>? previous, CancellationToken cancellationToken)
	{
		var scope = new Scope(tenantId, companyId, periodId, Guid.Empty, AllowsWrites: true);
		return (await CurrentGoodsGroupsAsync(database, scope, cancellationToken)).All(x =>
			x.Level < layers.Count && InventoryGoodsGroupRules.CodeFits(x.Code, layers[x.Level].Kind, layers[x.Level].Length)
			&& (previous is null || x.Level >= previous.Count || previous[x.Level] == layers[x.Level]));
	}

	/// <summary>Gives a period without groups its own copy of the inherited ones, once.</summary>
	internal static async Task SnapshotGoodsGroupsAsync(
		Data.DatabaseContext database, Guid tenantId, Guid companyId, Guid periodId, Guid userId, DateTime now,
		CancellationToken cancellationToken)
	{
		var scope = new Scope(tenantId, companyId, periodId, userId, AllowsWrites: true);
		if (await InheritedGoodsGroupsAsync(database, scope, cancellationToken) is not { } source)
		{
			return;
		}

		foreach (var row in await GoodsGroupRows(database, scope with { PeriodId = source }).AsNoTracking()
			.ToListAsync(cancellationToken))
		{
			database.InventoryGoodsGroups.Add(new InventoryGoodsGroup
			{
				TenantId = tenantId,
				CompanyId = companyId,
				FiscalPeriodId = periodId,
				StableKey = row.StableKey,
				ParentKey = row.ParentKey,
				Level = row.Level,
				Code = row.Code,
				CodeKey = row.CodeKey,
				Title = row.Title,
				NormalizedTitle = row.NormalizedTitle,
				LatinTitle = row.LatinTitle,
				IsLastLayer = row.IsLastLayer,
				KeepsSubGroups = row.KeepsSubGroups,
				IsActive = row.IsActive,
				IsRemoved = row.IsRemoved,
				CreatedAtUtc = now,
				CreatedByUserId = userId,
				UpdatedAtUtc = now,
				UpdatedByUserId = userId,
			});
		}

		await database.SaveChangesAsync(cancellationToken);
	}

	private static Task<InventoryCodingSettings?> GoodsSettingsAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken) =>
		database.InventoryCodingSettings.AsNoTracking().Include(x => x.Layers)
			.SingleOrDefaultAsync(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId
				&& x.FiscalPeriodId == scope.PeriodId, cancellationToken);

	private static async Task<GoodsGroupListResponse> GoodsGroupResponseAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken)
	{
		var settings = await GoodsSettingsAsync(database, scope, cancellationToken);
		return new GoodsGroupListResponse(
			scope.PeriodId,
			scope.AllowsWrites,
			settings is not null,
			settings?.Separator ?? string.Empty,
			(settings?.Layers ?? []).OrderBy(x => x.Ordinal)
				.Select(x => new GoodsLayer(x.Title, InventoryCodingRules.KindName(x.Kind), x.Length)).ToList(),
			(await CurrentGoodsGroupsAsync(database, scope, cancellationToken)).Select(x => new GoodsGroupRow(
				x.StableKey, x.ParentKey == Guid.Empty ? null : x.ParentKey, x.Level, x.Code, x.Title, x.LatinTitle,
				x.IsLastLayer, x.IsActive, Convert.ToBase64String(x.RowVersion))).ToList());
	}

	private static async Task<IResult> GoodsGroupListAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, CancellationToken cancellationToken) =>
		Verified(httpContext) is { } scope
			? TypedResults.Ok(await GoodsGroupResponseAsync(database, scope, cancellationToken))
			: ContextRequired();

	private static async Task<IResult> GoodsGroupHistoryAsync(
		Guid groupId, HttpContext httpContext, [FromServices] Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		// A removed group keeps its history.
		var source = await InheritedGoodsGroupsAsync(database, scope, cancellationToken) is { } earlier
			? scope with { PeriodId = earlier }
			: scope;
		return await GoodsGroupRows(database, source).AnyAsync(x => x.StableKey == groupId, cancellationToken)
			? TypedResults.Ok(await HistoryEntriesAsync(database, scope, GoodsGroupEntity, groupId, cancellationToken))
			: NotFound();
	}

	private static Microsoft.AspNetCore.Http.HttpResults.ValidationProblem GoodsGroupInvalid(string error) =>
		TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["goodsGroup"] = [error] });

	private static IResult GoodsGroupRule(string code, string title) => Problem(StatusCodes.Status409Conflict, code, title);

	/// <summary>
	/// One write under the period lock: the period first gets its own copy of the groups, then the change runs on
	/// the tracked rows. Nothing is kept when the change is refused.
	/// </summary>
	private static async Task<IResult> WriteGoodsGroupsAsync(
		Data.DatabaseContext database, Scope scope, Guid periodId, DateTime now,
		Func<List<InventoryGoodsGroup>, InventoryCodingSettings, Task<IResult?>> change, CancellationToken cancellationToken)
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
			var rows = await GoodsGroupRows(database, scope).ToListAsync(cancellationToken);
			if (await change(rows, settings) is { } refusal)
			{
				return refusal;
			}

			await database.SaveChangesAsync(cancellationToken);
			if (transaction is not null)
			{
				await transaction.CommitAsync(cancellationToken);
			}

			return TypedResults.Ok(await GoodsGroupResponseAsync(database, scope, cancellationToken));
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
	/// Is this the version the client read? A copy nobody has changed also answers to the version of the identical
	/// row of an earlier period, which is what a client read before this period had rows of its own.
	/// </summary>
	private static async Task<bool> SameGroupVersionAsync(
		Data.DatabaseContext database, Scope scope, InventoryGoodsGroup group, string? rowVersion, CancellationToken cancellationToken)
	{
		if (!TryDecode(rowVersion, out var version))
		{
			return false;
		}

		if (version.SequenceEqual(group.RowVersion))
		{
			return true;
		}

		if (group.UpdatedAtUtc != group.CreatedAtUtc)
		{
			return false;
		}

		var read = await database.InventoryGoodsGroups.AsNoTracking()
			.SingleOrDefaultAsync(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId
				&& x.StableKey == group.StableKey && x.RowVersion == version, cancellationToken);
		return read is not null
			&& (read.Code, read.Title, read.LatinTitle, read.IsLastLayer, read.IsActive)
				== (group.Code, group.Title, group.LatinTitle, group.IsLastLayer, group.IsActive);
	}

	/// <summary>Checks and writes the editable fields of a group; returns why it cannot be done, or null.</summary>
	private static IResult? ApplyGoodsGroup(
		List<InventoryGoodsGroup> rows, InventoryCodingSettings settings, InventoryGoodsGroup group,
		SaveGoodsGroupRequest request, HashSet<Guid> groupsWithGoods)
	{
		var layers = settings.Layers.OrderBy(x => x.Ordinal).ToList();
		if (group.Level >= layers.Count)
		{
			return GoodsGroupRule("inventory_goods_group_layer", "این لایه در تنظیمات کدینگ دوره وجود ندارد.");
		}

		var layer = layers[group.Level];
		var code = InventoryGoodsGroupRules.Code(request.Code);
		var title = StorageCenterRules.Clean(request.Title);
		var latin = StorageCenterRules.Clean(request.LatinTitle);
		if (InventoryGoodsGroupRules.Invalid(code, title, latin, layer.Title, layer.Kind, layer.Length) is { } error)
		{
			return GoodsGroupInvalid(error);
		}

		var nameKey = StorageCenterRules.NameKey(title);
		var siblings = rows.Where(x => !x.IsRemoved && x.ParentKey == group.ParentKey && x.StableKey != group.StableKey)
			.ToList();
		if (siblings.Any(x => x.CodeKey == code))
		{
			return GoodsGroupRule("inventory_goods_group_code_taken", "این کد در همین لایه تکراری است.");
		}

		if (siblings.Any(x => x.NormalizedTitle == nameKey))
		{
			return GoodsGroupRule("inventory_goods_group_title_taken", "این عنوان در همین لایه تکراری است.");
		}

		var hasChildren = rows.Any(x => !x.IsRemoved && x.ParentKey == group.StableKey);
		// The deepest layer can only be a last layer.
		var isLast = request.IsLastLayer || group.Level == layers.Count - 1;
		if (isLast && hasChildren)
		{
			return GoodsGroupRule("inventory_goods_group_has_children",
				"این مورد زیرگروه دارد و کالا زیر آن تعریف نمی‌شود.");
		}

		if (!isLast && groupsWithGoods.Contains(group.StableKey))
		{
			return GoodsGroupRule("inventory_goods_group_has_goods",
				"این گروه کالا دارد و باید «کالا زیر همین گروه» بماند.");
		}

		group.Code = code;
		group.CodeKey = code;
		group.Title = title;
		group.NormalizedTitle = nameKey;
		group.LatinTitle = latin;
		group.IsLastLayer = isLast;
		group.KeepsSubGroups = !isLast && (!hasChildren || group.KeepsSubGroups);
		return null;
	}

	private static List<FieldChange> GoodsGroupChanges(InventoryGoodsGroup? before, InventoryGoodsGroup after)
	{
		static string YesNo(bool value) => value ? "بله" : "خیر";
		var changes = new List<FieldChange>
		{
			new("کد", before?.Code ?? string.Empty, after.Code),
			new("عنوان", before?.Title ?? string.Empty, after.Title),
			new("عنوان انگلیسی", before?.LatinTitle ?? string.Empty, after.LatinTitle),
			new("کالا زیر همین گروه", before is null ? string.Empty : YesNo(before.IsLastLayer), YesNo(after.IsLastLayer)),
		};
		return changes.Where(x => x.Old != x.New).ToList();
	}

	private static async Task<IResult> CreateGoodsGroupAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, [FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<SaveGoodsGroupRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		if (request.Id is not { } id || id == Guid.Empty)
		{
			return GoodsGroupInvalid("شناسهٔ مورد تازه ارسال نشده است.");
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		return await WriteGoodsGroupsAsync(database, scope, request.PeriodId, now, async (rows, settings) =>
		{
			// The id belongs to one group for ever, in every period and company.
			if (await database.InventoryGoodsGroups.AnyAsync(x => x.StableKey == id, cancellationToken))
			{
				return Conflict();
			}

			if (rows.Count(x => !x.IsRemoved) >= MaxGoodsGroups)
			{
				return GoodsGroupRule("inventory_goods_group_limit", "تعداد گروه‌ها به سقف مجاز رسیده است.");
			}

			InventoryGoodsGroup? parent = null;
			if (request.ParentId is { } parentId)
			{
				parent = rows.SingleOrDefault(x => !x.IsRemoved && x.StableKey == parentId);
				if (parent is null)
				{
					return NotFound();
				}

				if (!parent.IsActive)
				{
					return GoodsGroupRule("inventory_goods_group_inactive", $"گروه «{parent.Title}» غیرفعال است.");
				}

				if ((await GroupsWithGoodsAsync(database, scope, cancellationToken)).Contains(parent.StableKey))
				{
					return GoodsGroupRule("inventory_goods_group_has_goods",
						$"گروه «{parent.Title}» کالا دارد و زیرگروه نمی‌گیرد.");
				}
			}

			var group = new InventoryGoodsGroup
			{
				TenantId = scope.TenantId,
				CompanyId = scope.CompanyId,
				FiscalPeriodId = scope.PeriodId,
				StableKey = id,
				ParentKey = parent?.StableKey ?? Guid.Empty,
				Level = parent is null ? 0 : parent.Level + 1,
				IsActive = true,
				CreatedAtUtc = now,
				CreatedByUserId = scope.UserId,
				UpdatedAtUtc = now,
				UpdatedByUserId = scope.UserId,
			};
			if (ApplyGoodsGroup(rows, settings, group, request, []) is { } refusal)
			{
				return refusal;
			}

			if (parent is not null && (parent.IsLastLayer || parent.KeepsSubGroups))
			{
				// KeepsSubGroups stays: it is the user's own choice and decides what the last removal restores.
				parent.IsLastLayer = false;
				parent.UpdatedAtUtc = now;
				parent.UpdatedByUserId = scope.UserId;
			}

			database.InventoryGoodsGroups.Add(group);
			AddHistory(database, httpContext, scope, GoodsGroupEntity, id, "GoodsGroupCreated", now,
				GoodsGroupChanges(null, group));
			return null;
		}, cancellationToken);
	}

	private static async Task<IResult> UpdateGoodsGroupAsync(
		Guid groupId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<SaveGoodsGroupRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		return await WriteGoodsGroupsAsync(database, scope, request.PeriodId, now, async (rows, settings) =>
		{
			var group = rows.SingleOrDefault(x => !x.IsRemoved && x.StableKey == groupId);
			if (group is null)
			{
				return NotFound();
			}

			if (!await SameGroupVersionAsync(database, scope, group, request.RowVersion, cancellationToken))
			{
				return Conflict();
			}

			var before = (InventoryGoodsGroup)database.Entry(group).CurrentValues.ToObject();
			var groupsWithGoods = await GroupsWithGoodsAsync(database, scope, cancellationToken);
			if (ApplyGoodsGroup(rows, settings, group, request, groupsWithGoods) is { } refusal)
			{
				return refusal;
			}

			group.UpdatedAtUtc = now;
			group.UpdatedByUserId = scope.UserId;
			// The row is always written, so a stale version is refused even when nothing else changed.
			database.Entry(group).Property(x => x.UpdatedByUserId).IsModified = true;
			var changes = GoodsGroupChanges(before, group);
			if (changes.Count > 0)
			{
				AddHistory(database, httpContext, scope, GoodsGroupEntity, groupId, "GoodsGroupUpdated", now, changes);
			}

			return null;
		}, cancellationToken);
	}

	private static async Task<IResult> ChangeGoodsGroupStatusAsync(
		Guid groupId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<GoodsGroupStatusRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		return await WriteGoodsGroupsAsync(database, scope, request.PeriodId, now, async (rows, _) =>
		{
			var group = rows.SingleOrDefault(x => !x.IsRemoved && x.StableKey == groupId);
			if (group is null)
			{
				return NotFound();
			}

			if (!await SameGroupVersionAsync(database, scope, group, request.RowVersion, cancellationToken))
			{
				return Conflict();
			}

			if (group.IsActive == request.IsActive)
			{
				return null;
			}

			AddHistory(database, httpContext, scope, GoodsGroupEntity, groupId, "GoodsGroupStatusChanged", now,
				[new FieldChange("وضعیت", group.IsActive ? "فعال" : "غیرفعال", request.IsActive ? "فعال" : "غیرفعال")]);
			group.IsActive = request.IsActive;
			group.UpdatedAtUtc = now;
			group.UpdatedByUserId = scope.UserId;
			return null;
		}, cancellationToken);
	}

	private static async Task<IResult> DeleteGoodsGroupAsync(
		Guid groupId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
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
		return await WriteGoodsGroupsAsync(database, scope, request.PeriodId, now, async (rows, _) =>
		{
			var group = rows.SingleOrDefault(x => !x.IsRemoved && x.StableKey == groupId);
			if (group is null)
			{
				return NotFound();
			}

			if (!await SameGroupVersionAsync(database, scope, group, request.RowVersion, cancellationToken))
			{
				return Conflict();
			}

			if (rows.Any(x => !x.IsRemoved && x.ParentKey == groupId))
			{
				return GoodsGroupRule("inventory_goods_group_has_children", "این گروه زیرگروه دارد و حذف نمی‌شود.");
			}

			if ((await GroupsWithGoodsAsync(database, scope, cancellationToken)).Contains(groupId))
			{
				return GoodsGroupRule("inventory_goods_group_has_goods", "این گروه کالا دارد و حذف نمی‌شود.");
			}

			// A parent left without sub groups takes goods again, unless the user said it keeps sub groups.
			if (rows.SingleOrDefault(x => !x.IsRemoved && x.StableKey == group.ParentKey) is { KeepsSubGroups: false } parent
				&& !rows.Any(x => !x.IsRemoved && x.ParentKey == parent.StableKey && x.StableKey != groupId))
			{
				parent.IsLastLayer = true;
				parent.UpdatedAtUtc = now;
				parent.UpdatedByUserId = scope.UserId;
			}

			AddHistory(database, httpContext, scope, GoodsGroupEntity, groupId, "GoodsGroupDeleted", now,
				[new FieldChange("گروه", $"{group.Code} - {group.Title}", string.Empty)]);
			group.IsRemoved = true;
			group.CodeKey = group.Id.ToString("N");
			group.NormalizedTitle = group.Id.ToString("N");
			group.UpdatedAtUtc = now;
			group.UpdatedByUserId = scope.UserId;
			return null;
		}, cancellationToken);
	}
}

public sealed record SaveGoodsGroupRequest(
	Guid PeriodId,
	Guid? Id,
	Guid? ParentId,
	string? RowVersion,
	string? Code,
	string? Title,
	string? LatinTitle,
	bool IsLastLayer);

public sealed record GoodsGroupStatusRequest(Guid PeriodId, string? RowVersion, bool IsActive);

public sealed record GoodsLayer(string Title, string Kind, int Length);

public sealed record GoodsGroupRow(
	Guid Id,
	Guid? ParentId,
	int Level,
	string Code,
	string Title,
	string LatinTitle,
	bool IsLastLayer,
	bool IsActive,
	string RowVersion);

public sealed record GoodsGroupListResponse(
	Guid PeriodId,
	bool AllowsWrites,
	bool SettingsSaved,
	string Separator,
	IReadOnlyList<GoodsLayer> Layers,
	IReadOnlyList<GoodsGroupRow> Groups);
