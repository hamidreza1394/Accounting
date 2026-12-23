using System.Data;
using System.Text.Json;
using Domain;
using Infrastructure.Access;
using Infrastructure.Inventory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>
/// Inventory coding settings of the current company and fiscal period (D-155). Company, tenant and period come only
/// from the server-verified work context; the module gate enforces licence, activation, permission, anti-forgery and
/// the read-only state of a closed period.
/// </summary>
public static class InventorySettingsEndpoints
{
	public const string ViewPermission = "inventory.settings.view";
	public const string CreatePermission = "inventory.settings.create";
	public const string EditPermission = "inventory.settings.edit";

	private const string SavedEventType = "InventorySettingsSaved";
	private const int LockTimeoutMilliseconds = 15_000;
	private const string ConcurrencyMessage = "کاربر دیگری تنظیمات را تغییر داده است؛ اطلاعات تازه را بارگذاری کنید.";

	public static RouteGroupBuilder MapInventorySettingsEndpoints(this RouteGroupBuilder api)
	{
		var settings = api.MapGroup("/inventory/settings");
		settings.MapGet("", GetAsync)
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, ViewPermission, CompanyModuleAccessIntent.Read,
				alternativeReadPermissions: [CreatePermission, EditPermission])
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
		// The first save of a fiscal period creates its settings; every later one edits them.
		settings.MapPost("", CreateAsync)
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, CreatePermission, CompanyModuleAccessIntent.Write)
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
		settings.MapPut("", UpdateAsync)
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, EditPermission, CompanyModuleAccessIntent.Write)
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
		return api;
	}

	public static async Task<IResult> GetAsync(
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] IInventoryItemRegistry items,
		CancellationToken cancellationToken)
	{
		var scope = CompanyModuleEndpointFilter.GetVerifiedContext(httpContext);
		if (scope.TenantId is not { } tenantId)
		{
			return TenantRequired();
		}

		if (scope.FiscalPeriodId is not { } periodId)
		{
			return ContextRequired();
		}

		var period = await database.FiscalPeriods.AsNoTracking()
			.SingleOrDefaultAsync(x => x.Id == periodId && x.CompanyId == scope.CompanyId, cancellationToken);
		if (period is null)
		{
			return ContextRequired();
		}

		var saved = await WithChildren(database.InventoryCodingSettings.AsNoTracking())
			.SingleOrDefaultAsync(x => x.CompanyId == scope.CompanyId && x.TenantId == tenantId && x.FiscalPeriodId == periodId, cancellationToken);

		// A new fiscal period starts from the settings of the latest earlier one (D-155). Nothing is written until
		// the user saves; items and stock are never carried over by this.
		string? copiedFrom = null;
		var source = saved;
		var copied = source is null;
		if (source is null)
		{
			(source, copiedFrom) = await PreviousAsync(database, tenantId, scope.CompanyId, period.StartDate, cancellationToken);
		}

		// Sent back with the first save, so a copy that became stale meanwhile is refused instead of saved.
		var copiedVersion = copied && source is not null ? Convert.ToBase64String(source.RowVersion) : null;
		source ??= Default();
		var locked = await items.HasItemsAsync(tenantId, scope.CompanyId, periodId, cancellationToken);
		var used = await items.GetUsedAttributeKeysAsync(tenantId, scope.CompanyId, periodId, cancellationToken);
		return TypedResults.Ok(new InventorySettingsResponse(
			ToDraft(source),
			Saved: saved is not null,
			RowVersion: saved is null ? null : Convert.ToBase64String(saved.RowVersion),
			CopiedFromPeriodTitle: copiedFrom,
			CopiedFromRowVersion: copiedVersion,
			Locked: locked,
			LockedAttributeIds: source.Attributes.Where(x => used.Contains(x.StableKey)).Select(x => x.Id).ToList(),
			AllowsWrites: scope.AllowsWrites,
			PeriodTitle: period.Title,
			PeriodId: periodId));
	}

	public static Task<IResult> CreateAsync(
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] IInventoryItemRegistry items,
		[FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken) =>
		SaveAsync(httpContext, database, items, timeProvider, create: true, cancellationToken);

	public static Task<IResult> UpdateAsync(
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] IInventoryItemRegistry items,
		[FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken) =>
		SaveAsync(httpContext, database, items, timeProvider, create: false, cancellationToken);

	private static async Task<IResult> SaveAsync(
		HttpContext httpContext,
		Data.DatabaseContext database,
		IInventoryItemRegistry items,
		TimeProvider timeProvider,
		bool create,
		CancellationToken cancellationToken)
	{
		var scope = CompanyModuleEndpointFilter.GetVerifiedContext(httpContext);
		if (scope.TenantId is not { } tenantId)
		{
			return TenantRequired();
		}

		if (scope.FiscalPeriodId is not { } periodId)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<SaveInventorySettingsRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		// The work context lives in the session cookie, so another browser tab can change it while the form is
		// open. The id only has to match; it never selects where the settings are written.
		if (request.PeriodId != periodId)
		{
			return Problem(StatusCodes.Status409Conflict, "inventory_context_changed",
				"شرکت یا دوره مالی فعال تغییر کرده است؛ صفحه را تازه کنید.");
		}

		if (request.Settings is not { } draft)
		{
			return Invalid(["تنظیمات ارسال نشده است."]);
		}

		var errors = InventoryCodingRules.Validate(draft);
		if (errors.Count > 0)
		{
			return Invalid(errors);
		}

		// The first save of a period checks the version of an earlier period's settings and writes another row, which no
		// rowversion covers. All saves of one company therefore run one after another, so that source cannot change
		// between the check and the insert. Every early return rolls the transaction back, which releases the lock.
		await using var transaction = database.Database.IsRelational()
			? await database.Database.BeginTransactionAsync(cancellationToken)
			: null;
		if (!await TryLockCompanySettingsAsync(database, tenantId, scope.CompanyId, cancellationToken))
		{
			return Conflict();
		}

		var settings = await WithChildren(database.InventoryCodingSettings)
			.SingleOrDefaultAsync(x => x.CompanyId == scope.CompanyId && x.TenantId == tenantId && x.FiscalPeriodId == periodId, cancellationToken);
		var now = timeProvider.GetUtcNow().UtcDateTime;
		// Each verb was authorized for its own permission, so it must not do the work of the other one.
		if (create != (settings is null))
		{
			return Conflict();
		}

		var before = settings is null ? null : ToDraft(settings);
		// What the structure lock compares with: the saved settings, or what this period was started from.
		var baseline = settings;
		// Rows carried over from an earlier period keep their stable key.
		var carried = new Dictionary<Guid, Guid>();
		if (settings is null)
		{
			if (request.RowVersion is not null)
			{
				return Conflict();
			}

			settings = new InventoryCodingSettings
			{
				TenantId = tenantId,
				CompanyId = scope.CompanyId,
				FiscalPeriodId = periodId,
				CreatedAtUtc = now,
				CreatedByUserId = scope.UserId,
			};
			database.InventoryCodingSettings.Add(settings);

			var startDate = await database.FiscalPeriods.AsNoTracking()
				.Where(x => x.Id == periodId && x.CompanyId == scope.CompanyId)
				.Select(x => x.StartDate)
				.SingleAsync(cancellationToken);
			var (previous, _) = await PreviousAsync(database, tenantId, scope.CompanyId, startDate, cancellationToken);
			if (request.CopiedFromRowVersion != (previous is null ? null : Convert.ToBase64String(previous.RowVersion)))
			{
				return Conflict();
			}

			if (previous is not null)
			{
				baseline = previous;
				foreach (var row in Rows(previous))
				{
					carried[row.Id] = row.StableKey;
				}
			}
		}
		else
		{
			if (request.RowVersion is null || !TryDecode(request.RowVersion, out var rowVersion))
			{
				return Conflict();
			}

			database.Entry(settings).Property(x => x.RowVersion).OriginalValue = rowVersion;
		}

		if (baseline is not null)
		{
			var current = ToDraft(baseline);
			if (InventoryCodingRules.CodingSignature(current) != InventoryCodingRules.CodingSignature(draft)
				&& await items.HasItemsAsync(tenantId, scope.CompanyId, periodId, cancellationToken))
			{
				return Problem(StatusCodes.Status409Conflict, "inventory_structure_locked",
					"به‌دلیل استفاده از ساختار در کالاهای ثبت‌شده، این تغییر مجاز نیست.");
			}

			// Each attribute is locked on its own, once an item variant uses it.
			var used = await items.GetUsedAttributeKeysAsync(tenantId, scope.CompanyId, periodId, cancellationToken);
			var usedIds = baseline.Attributes.Where(x => used.Contains(x.StableKey)).Select(x => x.Id).ToHashSet();
			// The code of an item variant follows the order of its attributes, so their relative order is locked too.
			if (!current.Attributes!.Select(x => x.Id).Where(x => usedIds.Contains(x!.Value))
				.SequenceEqual(draft.Attributes!.Select(x => x.Id).Where(x => x is { } id && usedIds.Contains(id)))
				&& usedIds.All(id => draft.Attributes!.Any(x => x.Id == id)))
			{
				return Problem(StatusCodes.Status409Conflict, "inventory_attribute_locked",
					"ترتیب ویژگی‌های استفاده‌شده در ترکیب کالا قابل تغییر نیست.");
			}

			foreach (var attribute in baseline.Attributes.Where(x => used.Contains(x.StableKey)))
			{
				if (!InventoryCodingRules.KeepsStructure(
					current.Attributes!.Single(x => x.Id == attribute.Id),
					draft.Attributes!.FirstOrDefault(x => x.Id == attribute.Id)))
				{
					return Problem(StatusCodes.Status409Conflict, "inventory_attribute_locked",
						$"ویژگی «{attribute.Title}» در ترکیب کالا استفاده شده و تغییر ساختار آن مجاز نیست.");
				}
			}
		}

		Apply(settings, draft, carried);
		settings.UpdatedAtUtc = now;
		settings.UpdatedByUserId = scope.UserId;
		if (!create)
		{
			// Always write the root row, so its rowversion is checked even when only child rows or nothing changed.
			database.Entry(settings).Property(x => x.UpdatedAtUtc).IsModified = true;
		}

		database.SecurityAuditEvents.Add(new SecurityAuditEvent
		{
			UserId = scope.UserId,
			TenantId = tenantId,
			CompanyId = scope.CompanyId,
			EventType = SavedEventType,
			EntityType = nameof(InventoryCodingSettings),
			EntityId = settings.Id.ToString(),
			OccurredAtUtc = now,
			CorrelationId = System.Diagnostics.Activity.Current?.Id,
			IpAddress = httpContext.Connection.RemoteIpAddress?.ToString(),
			DetailsJson = JsonSerializer.Serialize(new
			{
				FiscalPeriodId = periodId,
				Created = create,
				Layers = settings.Layers.Count,
				Attributes = settings.Attributes.Count,
				Changes = Changes(before, ToDraft(settings)),
			}),
		});

		try
		{
			await database.SaveChangesAsync(cancellationToken);
			if (transaction is not null)
			{
				await transaction.CommitAsync(cancellationToken);
			}
		}
		catch (DbUpdateConcurrencyException)
		{
			return Conflict();
		}
		catch (DbUpdateException exception) when (exception.InnerException is SqlException { Number: 2601 or 2627 })
		{
			// The unique index is the last guard against two first saves of one period.
			return Conflict();
		}

		return await GetAsync(httpContext, database, items, cancellationToken);
	}

	/// <summary>Held until the surrounding transaction ends. Other providers than SQL Server run tests only.</summary>
	private static async Task<bool> TryLockCompanySettingsAsync(
		Data.DatabaseContext database, Guid tenantId, Guid companyId, CancellationToken cancellationToken)
	{
		if (!database.Database.IsSqlServer())
		{
			return true;
		}

		var result = new SqlParameter("@result", SqlDbType.Int) { Direction = ParameterDirection.Output };
		await database.Database.ExecuteSqlRawAsync(
			"EXEC @result = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = @timeout;",
			new object[]
			{
				result,
				new SqlParameter("@resource", $"inventory-settings:{tenantId:N}:{companyId:N}"),
				new SqlParameter("@timeout", LockTimeoutMilliseconds),
			},
			cancellationToken);

		// 0 and 1 are granted; negative values are timeout, cancellation, deadlock or error.
		return result.Value is int code && code >= 0;
	}

	/// <summary>The settings of the latest earlier period that has any.</summary>
	private static async Task<(InventoryCodingSettings? Settings, string? PeriodTitle)> PreviousAsync(
		Data.DatabaseContext database, Guid tenantId, Guid companyId, DateOnly startDate, CancellationToken cancellationToken)
	{
		var previous = await (
				from candidate in database.InventoryCodingSettings.AsNoTracking()
				join other in database.FiscalPeriods.AsNoTracking() on candidate.FiscalPeriodId equals other.Id
				where candidate.CompanyId == companyId && candidate.TenantId == tenantId && other.StartDate < startDate
				orderby other.StartDate descending, other.EndDate descending, candidate.Id
				select new { candidate.Id, other.Title })
			.FirstOrDefaultAsync(cancellationToken);
		return previous is null
			? (null, null)
			: (await WithChildren(database.InventoryCodingSettings.AsNoTracking()).SingleAsync(x => x.Id == previous.Id, cancellationToken), previous.Title);
	}

	private static IEnumerable<IInventorySettingsChild> Rows(InventoryCodingSettings settings) =>
		settings.Layers.Cast<IInventorySettingsChild>()
			.Concat(settings.Attributes)
			.Concat(settings.Attributes.SelectMany(x => x.Values))
			.Concat(settings.Attributes.SelectMany(x => x.Levels));

	/// <summary>
	/// Short description of what a save changed: names of the changed top-level settings with old and new value,
	/// and counts of added, removed and edited rows. Bounded, so it always fits the audit column.
	/// </summary>
	private static Dictionary<string, object> Changes(InventoryCodingDraft? before, InventoryCodingDraft after)
	{
		var changes = new Dictionary<string, object>();
		if (before is null)
		{
			return changes;
		}

		void Compare<T>(string name, T old, T now)
		{
			if (!EqualityComparer<T>.Default.Equals(old, now))
			{
				changes[name] = new object?[] { old, now };
			}
		}

		Compare("Separator", before.Separator, after.Separator);
		Compare("AutoCode", before.AutoCode, after.AutoCode);
		Compare("ItemSerial", before.ItemSerial, after.ItemSerial);
		Compare("WarehouseCodeLength", before.WarehouseCodeLength, after.WarehouseCodeLength);
		Compare("StorageCenterCodeLength", before.StorageCenterCodeLength, after.StorageCenterCodeLength);
		Compare("Rules", before.Rules, after.Rules);

		var old = Flatten(before);
		var now = Flatten(after);
		var added = now.Keys.Count(x => !old.ContainsKey(x));
		var removed = old.Keys.Count(x => !now.ContainsKey(x));
		var edited = now.Count(x => old.TryGetValue(x.Key, out var value) && value != x.Value);
		if (added + removed + edited > 0)
		{
			changes["Rows"] = new { Added = added, Removed = removed, Edited = edited };
		}

		return changes;
	}

	private static Dictionary<Guid, string> Flatten(InventoryCodingDraft draft)
	{
		var rows = new Dictionary<Guid, string>();
		var ordinal = 0;
		void Put(Guid? id, string text) => rows[id!.Value] = $"{ordinal++}|{text}";
		foreach (var layer in draft.Layers!)
		{
			Put(layer.Id, $"{layer.Title}|{layer.Kind}|{layer.Length}");
		}

		var position = 0;
		foreach (var attribute in draft.Attributes!)
		{
			ordinal = position++;
			Put(attribute.Id, $"{attribute.Title}|{attribute.Kind}|{attribute.Length}|{attribute.IsTree}");
			ordinal = 0;
			foreach (var value in attribute.Values!)
			{
				Put(value.Id, $"{value.Title}|{value.Code}");
			}

			foreach (var level in attribute.Levels!)
			{
				Put(level.Id, $"{level.Title}|{level.Kind}|{level.Length}");
			}
		}

		return rows;
	}

	private static IQueryable<InventoryCodingSettings> WithChildren(IQueryable<InventoryCodingSettings> query) =>
		query.Include(x => x.Layers)
			.Include(x => x.Attributes).ThenInclude(x => x.Values)
			.Include(x => x.Attributes).ThenInclude(x => x.Levels)
			.AsSplitQuery();

	private static InventoryCodingSettings Default() => new()
	{
		Layers =
		{
			new InventoryCodingLayer { Ordinal = 1, Title = "گروه اصلی", Kind = InventoryCodeKind.Numeric, Length = 2 },
			new InventoryCodingLayer { Ordinal = 2, Title = "گروه فرعی", Kind = InventoryCodeKind.Numeric, Length = 2 },
			new InventoryCodingLayer { Ordinal = 3, Title = "طبقه کالا", Kind = InventoryCodeKind.Numeric, Length = 4 },
		},
	};

	private static InventoryCodingDraft ToDraft(InventoryCodingSettings settings) => new(
		settings.Separator,
		settings.AutoCode,
		new InventorySerialDraft(settings.ItemSerialEnabled, InventoryCodingRules.KindName(settings.ItemSerialKind), settings.ItemSerialLength),
		settings.WarehouseCodeLength,
		settings.StorageCenterCodeLength,
		new InventoryRulesDraft(settings.AllowManualCode, settings.UniqueName, settings.UniqueLatinName,
			settings.AllowRenameWithTransactions, settings.LastLayerOnly),
		settings.Layers.OrderBy(x => x.Ordinal)
			.Select(x => new InventoryLayerDraft(x.Id, x.Title, InventoryCodingRules.KindName(x.Kind), x.Length))
			.ToList(),
		settings.Attributes.OrderBy(x => x.Ordinal)
			.Select(x => new InventoryAttributeDraft(
				x.Id,
				x.Title,
				InventoryCodingRules.KindName(x.Kind),
				x.Length,
				x.IsTree,
				x.Values.OrderBy(v => v.Ordinal).Select(v => new InventoryValueDraft(v.Id, v.Title, v.Code)).ToList(),
				x.Levels.OrderBy(l => l.Ordinal)
					.Select(l => new InventoryLayerDraft(l.Id, l.Title, InventoryCodingRules.KindName(l.Kind), l.Length))
					.ToList()))
			.ToList());

	/// <summary>Copies a validated draft onto the tracked aggregate. Ids that are not already part of it are ignored.</summary>
	private static void Apply(InventoryCodingSettings settings, InventoryCodingDraft draft, IReadOnlyDictionary<Guid, Guid> carried)
	{
		var serial = draft.ItemSerial!;
		var rules = draft.Rules!;
		settings.Separator = draft.Separator!;
		settings.AutoCode = draft.AutoCode;
		settings.ItemSerialEnabled = serial.Enabled;
		settings.ItemSerialKind = InventoryCodingRules.ParseKind(serial.Kind)!.Value;
		settings.ItemSerialLength = serial.Length;
		settings.WarehouseCodeLength = draft.WarehouseCodeLength;
		settings.StorageCenterCodeLength = draft.StorageCenterCodeLength;
		settings.AllowManualCode = rules.AllowManualCode;
		settings.UniqueName = rules.UniqueName;
		settings.UniqueLatinName = rules.UniqueLatinName;
		settings.AllowRenameWithTransactions = rules.AllowRenameWithTransactions;
		settings.LastLayerOnly = rules.LastLayerOnly;

		Sync(settings, settings.Layers, draft.Layers!, carried, x => x.Id, (row, source) =>
		{
			row.SettingsId = settings.Id;
			row.Title = InventoryCodingRules.NormalizeTitle(source.Title);
			row.Kind = InventoryCodingRules.ParseKind(source.Kind)!.Value;
			row.Length = source.Length;
		});

		Sync(settings, settings.Attributes, draft.Attributes ?? [], carried, x => x.Id, (row, source) =>
		{
			row.SettingsId = settings.Id;
			row.Title = InventoryCodingRules.NormalizeTitle(source.Title);
			row.Kind = InventoryCodingRules.ParseKind(source.Kind)!.Value;
			row.Length = source.Length;
			row.IsTree = source.IsTree;
			Sync(settings, row.Values, source.IsTree ? [] : source.Values ?? [], carried, x => x.Id, (value, input) =>
			{
				value.AttributeId = row.Id;
				value.Title = InventoryCodingRules.NormalizeTitle(input.Title);
				value.Code = InventoryCodingRules.NormalizeCode(input.Code);
			});
			Sync(settings, row.Levels, source.IsTree ? source.Levels ?? [] : [], carried, x => x.Id, (level, input) =>
			{
				level.AttributeId = row.Id;
				level.Title = InventoryCodingRules.NormalizeTitle(input.Title);
				level.Kind = InventoryCodingRules.ParseKind(input.Kind)!.Value;
				level.Length = input.Length;
			});
		});
	}

	private static void Sync<TRow, TInput>(
		InventoryCodingSettings owner,
		ICollection<TRow> rows,
		IReadOnlyList<TInput> inputs,
		IReadOnlyDictionary<Guid, Guid> carried,
		Func<TInput, Guid?> idOf,
		Action<TRow, TInput> copy)
		where TRow : class, IInventorySettingsChild, new()
	{
		var byId = rows.ToDictionary(x => x.Id);
		var kept = new HashSet<TRow>();
		for (var index = 0; index < inputs.Count; index++)
		{
			var sentId = idOf(inputs[index]);
			if (sentId is not { } id || !byId.Remove(id, out var row))
			{
				// A stable key is used once, even if the same source id is sent twice.
				var key = sentId is { } source && carried.TryGetValue(source, out var stable) && !kept.Any(x => x.StableKey == stable)
					? stable
					: Guid.NewGuid();
				row = new TRow { TenantId = owner.TenantId, CompanyId = owner.CompanyId, StableKey = key };
				rows.Add(row);
			}

			row.Ordinal = index + 1;
			copy(row, inputs[index]);
			kept.Add(row);
		}

		foreach (var removed in rows.Where(x => !kept.Contains(x)).ToList())
		{
			rows.Remove(removed);
		}
	}

	private static bool TryDecode(string value, out byte[] bytes)
	{
		var buffer = new byte[8];
		var ok = Convert.TryFromBase64String(value, buffer, out var written);
		bytes = ok ? buffer[..written] : [];
		return ok;
	}

	private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult ContextRequired() =>
		Problem(StatusCodes.Status409Conflict, "module_context_required", "ابتدا شرکت و دوره مالی را انتخاب کنید.");

	/// <summary>
	/// A company without a Tenant gets no inventory data (D-087: every row carries both ids, and a CompanyId never
	/// stands in for the TenantId). Say so, instead of asking for a company and period that are already selected.
	/// </summary>
	private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult TenantRequired() =>
		Problem(StatusCodes.Status409Conflict, "inventory_tenant_required",
			"این شرکت هنوز به Tenant (مشتریِ مالک داده) متصل نیست و تنظیمات انبار برای آن در دسترس نیست. از مدیر نصب بخواهید Tenant را ثبت کند و شرکت را با فرمان انتقال (--backfill-tenants) به آن متصل کند.");

	private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult Conflict() =>
		Problem(StatusCodes.Status409Conflict, "inventory_concurrency_conflict", ConcurrencyMessage);

	private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult Invalid(IReadOnlyList<string> errors) =>
		TypedResults.Problem(
			title: errors[0],
			detail: "inventory_settings_invalid",
			statusCode: StatusCodes.Status400BadRequest,
			extensions: new Dictionary<string, object?> { ["errors"] = new Dictionary<string, IReadOnlyList<string>> { ["settings"] = errors } });

	private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult Problem(int status, string code, string title) =>
		TypedResults.Problem(title: title, detail: code, statusCode: status);
}

public sealed record SaveInventorySettingsRequest(InventoryCodingDraft? Settings, string? RowVersion, Guid? PeriodId, string? CopiedFromRowVersion = null);

public sealed record InventorySettingsResponse(
	InventoryCodingDraft Settings,
	bool Saved,
	string? RowVersion,
	string? CopiedFromPeriodTitle,
	string? CopiedFromRowVersion,
	bool Locked,
	IReadOnlyList<Guid> LockedAttributeIds,
	bool AllowsWrites,
	string PeriodTitle,
	Guid PeriodId);
