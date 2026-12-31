using Domain;
using Infrastructure.Access;
using Infrastructure.Inventory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>
/// Values of item attributes, flat or tree, in the coding settings of the current fiscal period (D-181). The
/// structure (kind, lengths, levels) comes from the settings and is never changed here. Every write bumps the
/// row version of the settings, so a settings form that was opened earlier cannot remove a new value.
/// </summary>
public static partial class StorageCenterEndpoints
{
	public const string AttributeViewPermission = "inventory.attributes.view";
	public const string AttributeCreatePermission = "inventory.attributes.create";
	public const string AttributeEditPermission = "inventory.attributes.edit";
	public const string AttributeDeactivatePermission = "inventory.attributes.deactivate";
	public const string AttributeDeletePermission = "inventory.attributes.delete";

	private const string AttributeEntity = "InventoryAttributeValue";
	private const int MaxTreeValues = 5000;

	private static void MapAttributeValueEndpoints(RouteGroupBuilder api)
	{
		var attributes = api.MapGroup("/inventory/attributes");
		attributes.AddEndpointFilter(new Infrastructure.FiscalPeriods.FiscalPeriodProblemFilter());
		// Every write needs the list for its row version.
		Read(attributes.MapGet("", AttributeListAsync), AttributeCreatePermission, AttributeEditPermission,
			AttributeDeactivatePermission, AttributeDeletePermission);
		Read(attributes.MapGet("/values/{valueId:guid}/history", AttributeHistoryAsync));
		Read(attributes.MapGet("/export", AttributeExportAsync));
		Read(attributes.MapGet("/import-template", AttributeImportTemplate));
		Write(attributes.MapPost("/import", ImportAttributeValuesAsync), AttributeCreatePermission);
		Write(attributes.MapPost("/values", CreateAttributeValueAsync), AttributeCreatePermission);
		Write(attributes.MapPut("/values/{valueId:guid}", UpdateAttributeValueAsync), AttributeEditPermission);
		Write(attributes.MapPost("/values/{valueId:guid}/status", ChangeAttributeStatusAsync), AttributeDeactivatePermission);
		Write(attributes.MapPost("/values/{valueId:guid}/delete", DeleteAttributeValueAsync), AttributeDeletePermission);

		static void Read(RouteHandlerBuilder route, params string[] alternatives) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, AttributeViewPermission, CompanyModuleAccessIntent.Read,
				alternativeReadPermissions: alternatives.Length == 0 ? null : (IReadOnlyList<string>)alternatives)
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy);

		static void Write(RouteHandlerBuilder route, string permission) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, permission, CompanyModuleAccessIntent.Write)
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy);
	}

	private static IQueryable<InventoryCodingSettings> AttributeSettings(Data.DatabaseContext database, Scope scope) =>
		database.InventoryCodingSettings
			.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && x.FiscalPeriodId == scope.PeriodId)
			.Include(x => x.Attributes).ThenInclude(x => x.Values)
			.Include(x => x.Attributes).ThenInclude(x => x.Levels)
			.AsSplitQuery();

	private static AttributeListResponse AttributeList(Scope scope, InventoryCodingSettings? settings) => new(
		scope.PeriodId,
		scope.AllowsWrites,
		settings is null ? null : Convert.ToBase64String(settings.RowVersion),
		(settings?.Attributes ?? []).OrderBy(x => x.Ordinal).Select(x => new AttributeNode(
			x.Id, x.Title, InventoryCodingRules.KindName(x.Kind), x.Length, x.IsTree,
			x.Levels.OrderBy(l => l.Ordinal)
				.Select(l => new AttributeLevel(l.Title, InventoryCodingRules.KindName(l.Kind), l.Length)).ToList(),
			x.Values.OrderBy(v => v.Code, StringComparer.Ordinal).ThenBy(v => v.Ordinal).Select(v => new AttributeValueRow(
				v.Id, v.ParentId, v.Code, v.Title, v.LatinTitle, v.ExternalCode, AttributeStatusName(v.Status),
				v.IsGroup, v.Note)).ToList())).ToList());

	private static string AttributeStatusName(InventoryAttributeValueStatus status) => status switch
	{
		InventoryAttributeValueStatus.Suspended => "suspended",
		InventoryAttributeValueStatus.Inactive => "inactive",
		_ => "active",
	};

	private static string AttributeStatusTitle(InventoryAttributeValueStatus status) => status switch
	{
		InventoryAttributeValueStatus.Suspended => "معلق",
		InventoryAttributeValueStatus.Inactive => "غیرفعال",
		_ => "فعال",
	};

	private static IResult AttributeInvalid(string error) =>
		TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["attributeValue"] = [error] });

	private static IResult AttributeSettingsMissing() =>
		Problem(StatusCodes.Status409Conflict, "inventory_settings_not_saved",
			"ابتدا «تنظیمات کدینگ کالا و انبار» این دوره مالی را ذخیره کنید.");

	private static async Task<IResult> AttributeListAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		return TypedResults.Ok(AttributeList(scope,
			await AttributeSettings(database, scope).AsNoTracking().SingleOrDefaultAsync(cancellationToken)));
	}

	private static async Task<IResult> AttributeHistoryAsync(
		Guid valueId, HttpContext httpContext, [FromServices] Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var settings = await AttributeSettings(database, scope).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
		var value = settings?.Attributes.SelectMany(x => x.Values).SingleOrDefault(x => x.Id == valueId);
		// The history follows the value across fiscal periods by its stable key.
		return value is null
			? NotFound()
			: TypedResults.Ok(await HistoryEntriesAsync(database, scope, AttributeEntity, value.StableKey, cancellationToken));
	}

	/// <summary>One write under the period lock, on settings whose row version the caller has seen.</summary>
	private static async Task<IResult> WriteAttributesAsync(
		HttpContext httpContext, Data.DatabaseContext database, Scope scope, Guid periodId, string? rowVersion,
		Func<InventoryCodingSettings, IResult?> change, CancellationToken cancellationToken,
		Func<InventoryCodingSettings, Task<IResult?>>? check = null)
	{
		if (periodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		try
		{
			await using var transaction = await SerializableAsync(database, scope, cancellationToken);
			var settings = await AttributeSettings(database, scope).SingleOrDefaultAsync(cancellationToken);
			if (settings is null)
			{
				return AttributeSettingsMissing();
			}

			if (!TryDecode(rowVersion, out var version) || !version.SequenceEqual(settings.RowVersion))
			{
				return Conflict();
			}

			// What needs other data is read here, under the same lock as the change.
			if (check is not null && await check(settings) is { } blocked)
			{
				return blocked;
			}

			if (change(settings) is { } refusal)
			{
				return refusal;
			}

			database.Entry(settings).Property(x => x.UpdatedAtUtc).IsModified = true;
			await database.SaveChangesAsync(cancellationToken);
			if (transaction is not null)
			{
				await transaction.CommitAsync(cancellationToken);
			}

			return TypedResults.Ok(AttributeList(scope, settings));
		}
		catch (DbUpdateConcurrencyException)
		{
			return Conflict();
		}
		catch (Exception exception) when (Infrastructure.Licensing.CompanySeatConcurrency.IsRetryableFailure(exception))
		{
			return Conflict();
		}
	}

	private static (InventoryAttributeDefinition? Attribute, InventoryAttributeValue? Value) FindValue(
		InventoryCodingSettings settings, Guid valueId)
	{
		foreach (var attribute in settings.Attributes)
		{
			if (attribute.Values.SingleOrDefault(x => x.Id == valueId) is { } value)
			{
				return (attribute, value);
			}
		}

		return (null, null);
	}

	private static int DepthOf(InventoryAttributeDefinition attribute, Guid? parentId)
	{
		var depth = 1;
		for (var id = parentId; id is not null && depth <= InventoryCodingRules.MaxTreeLevels; depth++)
		{
			id = attribute.Values.Single(x => x.Id == id).ParentId;
		}

		return depth;
	}

	private static Task<IResult> CreateAttributeValueAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, [FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken) =>
		SaveAttributeValueAsync(httpContext, database, timeProvider, valueId: null, cancellationToken);

	private static Task<IResult> UpdateAttributeValueAsync(
		Guid valueId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider, CancellationToken cancellationToken) =>
		SaveAttributeValueAsync(httpContext, database, timeProvider, valueId, cancellationToken);

	private static async Task<IResult> SaveAttributeValueAsync(
		HttpContext httpContext, Data.DatabaseContext database, TimeProvider timeProvider, Guid? valueId,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<SaveAttributeValueRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		return await WriteAttributesAsync(httpContext, database, scope, request.PeriodId, request.RowVersion, settings =>
		{
			if (valueId is { } id && FindValue(settings, id).Value is null)
			{
				return NotFound();
			}

			return ApplyValue(httpContext, database, scope, settings, valueId, request, now) is { } error
				? AttributeInvalid(error)
				: null;
		}, cancellationToken);
	}

	/// <summary>Adds or changes one value on the tracked settings; returns why it cannot be done, or null.</summary>
	private static string? ApplyValue(
		HttpContext httpContext, Data.DatabaseContext database, Scope scope, InventoryCodingSettings settings, Guid? valueId,
		SaveAttributeValueRequest request, DateTime now)
	{
		InventoryAttributeDefinition? attribute;
		InventoryAttributeValue? row = null;
		if (valueId is { } id)
		{
			(attribute, row) = FindValue(settings, id);
			if (row is null)
			{
				return "این مورد دیگر وجود ندارد.";
			}
		}
		else
		{
			attribute = settings.Attributes.SingleOrDefault(x => x.Id == request.AttributeId);
			if (attribute is null)
			{
				return ("«لایه کدینگ» را انتخاب کنید.");
			}
		}

		// The place of a saved value does not change; only a new one chooses its parent.
		var parentId = row is null ? request.ParentId : row.ParentId;
		var parent = parentId is { } p ? attribute!.Values.SingleOrDefault(x => x.Id == p) : null;
		if (parentId is not null && (!attribute!.IsTree || parent is null))
		{
			return ("«پیش کد» معتبر نیست.");
		}

		var levels = attribute!.Levels.OrderBy(x => x.Ordinal).ToList();
		var tree = attribute.IsTree && levels.Count > 0;
		var depth = DepthOf(attribute, parentId);
		if (depth > (tree ? levels.Count : 1))
		{
			return ("برای این سطح در تنظیمات کدینگ لایه‌ای تعریف نشده است.");
		}

		var (kind, length) = tree ? (levels[depth - 1].Kind, levels[depth - 1].Length) : (attribute.Kind, attribute.Length);
		var code = InventoryCodingRules.NormalizeCode(request.Code);
		// An unchanged code stays valid: the settings screen keeps codes shorter than the length.
		var fits = string.Equals(code, row?.Code, StringComparison.Ordinal) || (code.Length == length && kind switch
		{
			InventoryCodeKind.Numeric => code.All(char.IsAsciiDigit),
			InventoryCodeKind.Alpha => code.All(char.IsAsciiLetter),
			_ => code.All(char.IsAsciiLetterOrDigit),
		});
		if (!fits)
		{
			var kindTitle = kind switch { InventoryCodeKind.Numeric => "رقم", InventoryCodeKind.Alpha => "حرف لاتین", _ => "حرف لاتین یا رقم" };
			return ($"کد باید دقیقاً {Fa(length)} {kindTitle} باشد.");
		}

		var title = InventoryCodingRules.NormalizeTitle(request.Title);
		if (title.Length is 0 or > InventoryCodingRules.MaxTitleLength)
		{
			return ("«عنوان فارسی» را وارد کنید (حداکثر ۱۰۰ نویسه).");
		}

		var latin = StorageCenterRules.Clean(request.LatinTitle);
		var external = StorageCenterRules.Clean(request.ExternalCode);
		var note = (request.Note ?? string.Empty).Trim();
		if (latin.Length > 100 || external.Length > 50 || note.Length > 1000)
		{
			return ("عنوان انگلیسی، کد مرجع یا یادداشت بیش از حد بلند است.");
		}

		var others = attribute.Values.Where(x => x.Id != row?.Id).ToList();
		var siblings = others.Where(x => x.ParentId == parentId).ToList();
		if (siblings.Any(x => string.Equals(x.Code, code, StringComparison.OrdinalIgnoreCase)))
		{
			return ("این کد در همین لایه تکراری است.");
		}

		if (siblings.Any(x => StorageCenterRules.NameKey(x.Title) == StorageCenterRules.NameKey(title)))
		{
			return ("این عنوان در همین لایه تکراری است.");
		}

		if (external.Length > 0 && others.Any(x => string.Equals(x.ExternalCode, external, StringComparison.OrdinalIgnoreCase)))
		{
			return ("این کد مرجع خارجی برای مقدار دیگری ثبت شده است.");
		}

		var hasChildren = row is not null && others.Any(x => x.ParentId == row.Id);
		var deepest = !tree || depth == levels.Count;
		var group = !deepest && (hasChildren || !request.IsLastLayer);
		if (row is null)
		{
			if (attribute.Values.Count >= (attribute.IsTree ? MaxTreeValues : InventoryCodingRules.MaxValues))
			{
				return ("تعداد مقادیر این ویژگی از سقف مجاز بیشتر می‌شود.");
			}

			row = new InventoryAttributeValue
			{
				TenantId = scope.TenantId,
				CompanyId = scope.CompanyId,
				AttributeId = attribute.Id,
				StableKey = Guid.NewGuid(),
				Ordinal = attribute.Values.Count == 0 ? 1 : attribute.Values.Max(x => x.Ordinal) + 1,
				ParentId = parentId,
			};
			attribute.Values.Add(row);
			database.Entry(row).State = EntityState.Added;
			AddHistory(database, httpContext, scope, AttributeEntity, row.StableKey, "AttributeValueCreated", now,
				[new FieldChange("تعریف", string.Empty, title)]);
			// A value that gets a child is a group from then on.
			if (parent is { IsGroup: false })
			{
				parent.IsGroup = true;
				AddHistory(database, httpContext, scope, AttributeEntity, parent.StableKey, "AttributeValueUpdated", now,
					[new FieldChange("لایهٔ آخر", "بله", "خیر")]);
			}
		}
		else
		{
			var changes = new[]
			{
				new FieldChange("کد", row.Code, code),
				new FieldChange("عنوان فارسی", row.Title, title),
				new FieldChange("عنوان انگلیسی", row.LatinTitle, latin),
				new FieldChange("کد مرجع خارجی", row.ExternalCode, external),
				new FieldChange("یادداشت", row.Note, note),
				new FieldChange("لایهٔ آخر", row.IsGroup ? "خیر" : "بله", group ? "خیر" : "بله"),
			}.Where(x => x.Old != x.New).ToList();
			if (changes.Count > 0)
			{
				AddHistory(database, httpContext, scope, AttributeEntity, row.StableKey, "AttributeValueUpdated", now, changes);
			}
		}

		row.Code = code;
		row.Title = title;
		row.LatinTitle = latin;
		row.ExternalCode = external;
		row.Note = note;
		row.IsGroup = group;
		// A mark the user set earlier stays while the value has children.
		row.GroupByUser = group && (!hasChildren || row.GroupByUser);
		return null;
	}

	private static async Task<IResult> ChangeAttributeStatusAsync(
		Guid valueId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<ChangeAttributeStatusRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		InventoryAttributeValueStatus? status = request.Status switch
		{
			"active" => InventoryAttributeValueStatus.Active,
			"suspended" => InventoryAttributeValueStatus.Suspended,
			"inactive" => InventoryAttributeValueStatus.Inactive,
			_ => null,
		};
		if (status is null)
		{
			return AttributeInvalid("وضعیت معتبر نیست.");
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		return await WriteAttributesAsync(httpContext, database, scope, request.PeriodId, request.RowVersion, settings =>
		{
			if (FindValue(settings, valueId).Value is not { } row)
			{
				return NotFound();
			}

			if (row.Status != status)
			{
				AddHistory(database, httpContext, scope, AttributeEntity, row.StableKey, "AttributeValueStatusChanged", now,
					[new FieldChange("وضعیت", AttributeStatusTitle(row.Status), AttributeStatusTitle(status.Value))]);
				row.Status = status.Value;
			}

			return null;
		}, cancellationToken);
	}

	private static async Task<IResult> DeleteAttributeValueAsync(
		Guid valueId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider, [FromServices] Infrastructure.Inventory.IInventoryItemRegistry items,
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

		var now = timeProvider.GetUtcNow().UtcDateTime;
		return await WriteAttributesAsync(httpContext, database, scope, request.PeriodId, request.RowVersion, settings =>
		{
			var (attribute, row) = FindValue(settings, valueId);
			if (row is null)
			{
				return NotFound();
			}

			if (attribute!.Values.Any(x => x.ParentId == row.Id))
			{
				return Problem(StatusCodes.Status409Conflict, "inventory_attribute_value_has_children",
					"زیرمجموعه دارد؛ ابتدا آن‌ها را حذف کنید.");
			}

			attribute.Values.Remove(row);
			database.Remove(row);
			AddHistory(database, httpContext, scope, AttributeEntity, row.StableKey, "AttributeValueDeleted", now,
				[new FieldChange("تعریف", row.Title, string.Empty)]);
			var parent = attribute.Values.SingleOrDefault(x => x.Id == row.ParentId);
			if (parent is { GroupByUser: false } && !attribute.Values.Any(x => x.ParentId == parent.Id))
			{
				parent.IsGroup = false;
			}

			return null;
		}, cancellationToken, async settings =>
			FindValue(settings, valueId).Value is { } chosen
			&& (await items.GetUsedAttributeValueKeysAsync(scope.TenantId, scope.CompanyId, scope.PeriodId, cancellationToken))
				.Contains(chosen.StableKey)
				? Problem(StatusCodes.Status409Conflict, "inventory_attribute_value_used",
					"این مقدار در کالا استفاده شده و حذف نمی‌شود؛ می‌توانید آن را غیرفعال کنید.")
				: null);
	}

	private const char PathSeparator = '‹';

	private static readonly string[] AttributeExcelHeaders =
		["عنوان ویژگی", "مسیر والد", "کد", "عنوان فارسی", "عنوان انگلیسی", "کد مرجع خارجی", "وضعیت"];

	/// <summary>The titles from the first level down to the parent of a value.</summary>
	private static string ParentPath(InventoryAttributeDefinition attribute, InventoryAttributeValue value)
	{
		var titles = new List<string>();
		for (var id = value.ParentId; id is not null && titles.Count < InventoryCodingRules.MaxTreeLevels;)
		{
			var parent = attribute.Values.Single(x => x.Id == id);
			titles.Insert(0, parent.Title);
			id = parent.ParentId;
		}

		return string.Join($" {PathSeparator} ", titles);
	}

	private static async Task<IResult> AttributeExportAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, [FromQuery(Name = "id")] Guid[] ids,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var settings = await AttributeSettings(database, scope).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
		var rows = (settings?.Attributes ?? []).OrderBy(x => x.Ordinal)
			.SelectMany(a => a.Values.OrderBy(v => ParentPath(a, v), StringComparer.Ordinal).ThenBy(v => v.Code, StringComparer.Ordinal)
				.Where(v => ids.Length == 0 || ids.Contains(v.Id))
				.Select(v => (IReadOnlyList<string>)
					[a.Title, ParentPath(a, v), v.Code, v.Title, v.LatinTitle, v.ExternalCode, AttributeStatusTitle(v.Status)]));
		return TypedResults.File(WarehouseWorkbook.Write("ویژگی‌ها", AttributeExcelHeaders, rows),
			WarehouseWorkbook.ContentType, "attributes.xlsx");
	}

	private static IResult AttributeImportTemplate() =>
		TypedResults.File(WarehouseWorkbook.Write("ویژگی‌ها", AttributeExcelHeaders,
		[
			["رنگ", "", "01", "نمونه: مشکی", "Black", "CLR-01", "فعال"],
		]), WarehouseWorkbook.ContentType, "attributes-template.xlsx");

	/// <summary>
	/// All rows are stored, or none. A parent is named by its path and is either saved already or stands on an
	/// earlier row. The status column is for reading only: a new value is always active.
	/// </summary>
	private static async Task<IResult> ImportAttributeValuesAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, [FromServices] ILoggerFactory loggerFactory,
		[FromServices] TimeProvider timeProvider, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<ImportAttributeValuesRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		var sheet = WarehouseWorkbook.ReadTemplate(request.Content ?? [], AttributeExcelHeaders, out var wrongHeader,
			failure => LogUnreadableWorkbook(loggerFactory, failure));
		if (wrongHeader)
		{
			return AttributeInvalid("سرستون‌های فایل با الگو یکی نیست؛ فایل الگوی همین فهرست را دریافت و پر کنید.");
		}

		if (sheet is null || sheet.Count == 0)
		{
			return AttributeInvalid($"فایل Excel خوانده نشد؛ از فایل الگو استفاده کنید (حداکثر {Fa(WarehouseWorkbook.MaxRows)} ردیف).");
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		return await WriteAttributesAsync(httpContext, database, scope, request.PeriodId, request.RowVersion, settings =>
		{
			var errors = new List<string>();
			foreach (var (line, cells) in sheet)
			{
				var error = ImportRow(httpContext, database, scope, settings, cells, now);
				if (error is not null)
				{
					errors.Add($"ردیف {Fa(line)}: {error}");
				}
			}

			return errors.Count == 0
				? null
				: TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["attributeValue"] = errors.Take(20).ToArray() });
		}, cancellationToken);
	}

	private static string? ImportRow(
		HttpContext httpContext, Data.DatabaseContext database, Scope scope, InventoryCodingSettings settings,
		IReadOnlyList<string> cells, DateTime now)
	{
		var name = StorageCenterRules.NameKey(cells[0]);
		var attribute = settings.Attributes.FirstOrDefault(x => StorageCenterRules.NameKey(x.Title) == name);
		if (attribute is null)
		{
			return "این ویژگی در تنظیمات کدینگ نیست.";
		}

		Guid? parentId = null;
		foreach (var title in cells[1].Split(PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			var key = StorageCenterRules.NameKey(title);
			var parent = attribute.Values.FirstOrDefault(x => x.ParentId == parentId && StorageCenterRules.NameKey(x.Title) == key);
			if (parent is null)
			{
				return $"والد «{title}» پیدا نشد؛ ردیف آن باید پیش از زیرمجموعه بیاید.";
			}

			parentId = parent.Id;
		}

		var request = new SaveAttributeValueRequest(
			scope.PeriodId, null, attribute.Id, parentId, cells[2], cells[3], cells[4], cells[5], string.Empty);
		return ApplyValue(httpContext, database, scope, settings, valueId: null, request, now);
	}
}

public sealed record AttributeValueRow(
	Guid Id, Guid? ParentId, string Code, string Title, string LatinTitle, string ExternalCode, string Status, bool IsGroup,
	string Note);

public sealed record AttributeLevel(string Title, string Kind, int Length);

public sealed record AttributeNode(
	Guid Id, string Title, string Kind, int Length, bool IsTree, IReadOnlyList<AttributeLevel> Levels,
	IReadOnlyList<AttributeValueRow> Values);

public sealed record AttributeListResponse(
	Guid PeriodId, bool AllowsWrites, string? RowVersion, IReadOnlyList<AttributeNode> Attributes);

public sealed record SaveAttributeValueRequest(
	Guid PeriodId, string? RowVersion, Guid? AttributeId, Guid? ParentId, string? Code, string? Title, string? LatinTitle,
	string? ExternalCode, string? Note, bool IsLastLayer = true);

public sealed record ImportAttributeValuesRequest(Guid PeriodId, string? RowVersion, byte[]? Content);

public sealed record ChangeAttributeStatusRequest(Guid PeriodId, string? RowVersion, string? Status);
