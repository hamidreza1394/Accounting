using Domain;
using Infrastructure.Access;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>
/// The user-kept lists of the goods form: natures, tax groups, value classes and makers. They belong to the company.
/// A list the company has never written shows built-in entries, which are stored with its first write.
/// </summary>
public static partial class StorageCenterEndpoints
{
	private const string GoodsLookupEntity = "InventoryGoodsLookup";
	private const int MaxGoodsLookups = 2000;

	private static readonly string[] LookupKindNames = ["nature", "tax-group", "value-class", "maker", "control-factor", "barcode-pattern", "currency", "grouping"];

	private static readonly IReadOnlyDictionary<InventoryGoodsLookupKind, string[]> DefaultLookups =
		new Dictionary<InventoryGoodsLookupKind, string[]>
		{
			[InventoryGoodsLookupKind.Nature] = ["ماده اولیه", "نیمه‌ساخته", "محصول نهایی", "ملزومات", "دارایی", "خدمت"],
			[InventoryGoodsLookupKind.TaxGroup] = ["مشمول", "معاف", "مشمول نرخ ویژه"],
			[InventoryGoodsLookupKind.ValueClass] = ["عادی", "باارزش", "استراتژیک"],
			[InventoryGoodsLookupKind.Grouping] = ["کالای پرفروش", "کالای فصلی", "کالای وارداتی"],
			[InventoryGoodsLookupKind.Currency] =
				["دلار آمریکا (USD)", "یورو (EUR)", "درهم امارات (AED)", "یوان چین (CNY)", "لیر ترکیه (TRY)"],
		};

	private static void MapGoodsLookupEndpoints(RouteGroupBuilder api)
	{
		var lookups = api.MapGroup("/inventory/goods-lookups");
		lookups.AddEndpointFilter(new Infrastructure.FiscalPeriods.FiscalPeriodProblemFilter());
		lookups.MapGet("", GoodsLookupListAsync)
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, GoodsViewPermission, CompanyModuleAccessIntent.Read,
				alternativeReadPermissions: [GoodsCreatePermission, GoodsEditPermission, GoodsDeactivatePermission,
					GoodsDeletePermission])
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy);
		lookups.MapPost("", CreateGoodsLookupAsync)
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, GoodsCreatePermission, CompanyModuleAccessIntent.Write)
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy);
		lookups.MapPut("/{lookupId:guid}", UpdateGoodsLookupAsync)
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, GoodsEditPermission, CompanyModuleAccessIntent.Write)
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy);
	}

	private static IQueryable<InventoryGoodsLookup> GoodsLookups(Data.DatabaseContext database, Scope scope) =>
		database.InventoryGoodsLookups.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);

	/// <summary>The same company always gets the same id for a built-in entry, so a form can pick it before it is stored.</summary>
	private static Guid DefaultLookupId(Guid companyId, InventoryGoodsLookupKind kind, string title) =>
		new(System.Security.Cryptography.SHA256.HashData(
			System.Text.Encoding.UTF8.GetBytes($"{companyId:N}:{(int)kind}:{title}")).AsSpan(0, 16));

	/// <summary>Built-in entries of the lists that have no stored row yet.</summary>
	private static async Task<List<InventoryGoodsLookup>> MissingLookupsAsync(
		Data.DatabaseContext database, Scope scope, DateTime now, CancellationToken cancellationToken)
	{
		var stored = await GoodsLookups(database, scope).Select(x => x.Kind).Distinct().ToListAsync(cancellationToken);
		var missing = new List<InventoryGoodsLookup>();
		foreach (var (kind, titles) in DefaultLookups.Where(x => !stored.Contains(x.Key)))
		{
			foreach (var title in titles)
			{
				var entry = new InventoryGoodsLookup
				{
					TenantId = scope.TenantId,
					CompanyId = scope.CompanyId,
					Kind = kind,
					Title = title,
					NormalizedTitle = StorageCenterRules.NameKey(title),
					IsActive = true,
					CreatedAtUtc = now,
					CreatedByUserId = scope.UserId,
					UpdatedAtUtc = now,
					UpdatedByUserId = scope.UserId,
				};
				entry.SetId(DefaultLookupId(scope.CompanyId, kind, title));
				missing.Add(entry);
			}
		}

		return missing;
	}

	private static async Task StoreDefaultLookupsAsync(
		Data.DatabaseContext database, Scope scope, DateTime now, CancellationToken cancellationToken)
	{
		database.InventoryGoodsLookups.AddRange(await MissingLookupsAsync(database, scope, now, cancellationToken));
		await database.SaveChangesAsync(cancellationToken);
	}

	private static async Task<GoodsLookupListResponse> GoodsLookupResponseAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken)
	{
		var rows = await GoodsLookups(database, scope).AsNoTracking().ToListAsync(cancellationToken);
		rows.AddRange(await MissingLookupsAsync(database, scope, default, cancellationToken));
		return new GoodsLookupListResponse(rows
			.OrderBy(x => x.Kind).ThenBy(x => x.CreatedAtUtc).ThenBy(x => x.Title, StringComparer.Ordinal)
			.Select(x => new GoodsLookupRow(
				x.Id, LookupKindNames[(int)x.Kind], x.Title, x.IsActive, Convert.ToBase64String(x.RowVersion),
				InventoryBarcodePattern.Parse(x.Definition)))
			.ToList());
	}

	private static async Task<IResult> GoodsLookupListAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, CancellationToken cancellationToken) =>
		Verified(httpContext) is { } scope
			? TypedResults.Ok(await GoodsLookupResponseAsync(database, scope, cancellationToken))
			: ContextRequired();

	private static async Task<IResult> WriteGoodsLookupAsync(
		Data.DatabaseContext database, Scope scope, Guid periodId, DateTime now, Func<Task<IResult?>> change,
		CancellationToken cancellationToken)
	{
		if (periodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		try
		{
			await using var transaction = await SerializableAsync(database, scope, cancellationToken);
			await StoreDefaultLookupsAsync(database, scope, now, cancellationToken);
			if (await change() is { } refusal)
			{
				return refusal;
			}

			await database.SaveChangesAsync(cancellationToken);
			if (transaction is not null)
			{
				await transaction.CommitAsync(cancellationToken);
			}

			return TypedResults.Ok(await GoodsLookupResponseAsync(database, scope, cancellationToken));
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

	private static async Task<IResult?> CheckLookupTitleAsync(
		Data.DatabaseContext database, Scope scope, InventoryGoodsLookupKind kind, Guid id, string title,
		CancellationToken cancellationToken)
	{
		if (title.Length == 0 || title.Length > InventoryGoodsItemRules.MaxLookupTitle)
		{
			return GoodsInvalid("عنوان را وارد کنید (حداکثر ۱۰۰ نویسه).");
		}

		var nameKey = StorageCenterRules.NameKey(title);
		return await GoodsLookups(database, scope)
			.AnyAsync(x => x.Kind == kind && x.Id != id && x.NormalizedTitle == nameKey, cancellationToken)
			? GoodsRule("inventory_goods_lookup_taken", "این عنوان قبلاً ثبت شده است.")
			: null;
	}

	/// <summary>A barcode pattern entry needs a valid pattern whose code no other pattern has; others carry none.</summary>
	private static async Task<IResult?> CheckPatternAsync(
		Data.DatabaseContext database, Scope scope, Guid id, InventoryBarcodePattern? pattern,
		CancellationToken cancellationToken)
	{
		if (pattern is null)
		{
			return GoodsInvalid("اجزای الگوی بارکد ارسال نشده است.");
		}

		if (pattern.Invalid() is { } error)
		{
			return GoodsInvalid(error);
		}

		var others = await GoodsLookups(database, scope)
			.Where(x => x.Kind == InventoryGoodsLookupKind.BarcodePattern && x.Id != id)
			.Select(x => x.Definition).ToListAsync(cancellationToken);
		return others.Any(x => string.Equals(InventoryBarcodePattern.Parse(x)?.Code?.Trim(), pattern.Code.Trim(), StringComparison.OrdinalIgnoreCase))
			? GoodsRule("inventory_goods_lookup_taken", "این کد الگو تکراری است.")
			: null;
	}

	private static async Task<IResult> CreateGoodsLookupAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, [FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<SaveGoodsLookupRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		var kind = Array.IndexOf(LookupKindNames, request.Kind);
		if (kind < 0 || request.Id is not { } id || id == Guid.Empty)
		{
			return GoodsInvalid("نوع فهرست یا شناسهٔ مورد تازه ارسال نشده است.");
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		var title = StorageCenterRules.Clean(request.Title);
		return await WriteGoodsLookupAsync(database, scope, request.PeriodId, now, async () =>
		{
			if (await database.InventoryGoodsLookups.AnyAsync(x => x.Id == id, cancellationToken))
			{
				return Conflict();
			}

			if (await GoodsLookups(database, scope).CountAsync(cancellationToken) >= MaxGoodsLookups)
			{
				return GoodsRule("inventory_goods_lookup_limit", "تعداد موارد به سقف مجاز رسیده است.");
			}

			if (await CheckLookupTitleAsync(database, scope, (InventoryGoodsLookupKind)kind, id, title, cancellationToken) is { } refusal)
			{
				return refusal;
			}

			var isPattern = (InventoryGoodsLookupKind)kind == InventoryGoodsLookupKind.BarcodePattern;
			if (isPattern && await CheckPatternAsync(database, scope, id, request.Pattern, cancellationToken) is { } unfit)
			{
				return unfit;
			}

			var entry = new InventoryGoodsLookup
			{
				Definition = isPattern ? request.Pattern!.Serialize() : string.Empty,
				TenantId = scope.TenantId,
				CompanyId = scope.CompanyId,
				Kind = (InventoryGoodsLookupKind)kind,
				Title = title,
				NormalizedTitle = StorageCenterRules.NameKey(title),
				IsActive = true,
				CreatedAtUtc = now,
				CreatedByUserId = scope.UserId,
				UpdatedAtUtc = now,
				UpdatedByUserId = scope.UserId,
			};
			entry.SetId(id);
			database.InventoryGoodsLookups.Add(entry);
			AddHistory(database, httpContext, scope, GoodsLookupEntity, id, "GoodsLookupCreated", now,
				[new FieldChange("عنوان", string.Empty, title)]);
			return null;
		}, cancellationToken);
	}

	private static async Task<IResult> UpdateGoodsLookupAsync(
		Guid lookupId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<SaveGoodsLookupRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		var title = StorageCenterRules.Clean(request.Title);
		return await WriteGoodsLookupAsync(database, scope, request.PeriodId, now, async () =>
		{
			var entry = await GoodsLookups(database, scope).SingleOrDefaultAsync(x => x.Id == lookupId, cancellationToken);
			if (entry is null)
			{
				return NotFound();
			}

			// A built-in entry the client read before it was stored has no version yet.
			// An entry a user added is never in this state, even before its first edit.
			var untouched = string.IsNullOrEmpty(request.RowVersion) && entry.UpdatedAtUtc == entry.CreatedAtUtc &&
				entry.Id == DefaultLookupId(entry.CompanyId, entry.Kind, entry.Title);
			if (!untouched && (!TryDecode(request.RowVersion, out var version) || !version.SequenceEqual(entry.RowVersion)))
			{
				return Conflict();
			}

			if (await CheckLookupTitleAsync(database, scope, entry.Kind, entry.Id, title, cancellationToken) is { } refusal)
			{
				return refusal;
			}

			var definition = entry.Definition;
			if (entry.Kind == InventoryGoodsLookupKind.BarcodePattern && request.Pattern is not null)
			{
				if (await CheckPatternAsync(database, scope, entry.Id, request.Pattern, cancellationToken) is { } unfit)
				{
					return unfit;
				}

				definition = request.Pattern.Serialize();
			}

			var isActive = request.IsActive ?? entry.IsActive;
			AddHistory(database, httpContext, scope, GoodsLookupEntity, lookupId, "GoodsLookupUpdated", now,
				[new FieldChange("عنوان", entry.Title, title),
					new FieldChange("وضعیت", entry.IsActive ? "فعال" : "غیرفعال", isActive ? "فعال" : "غیرفعال"),
					new FieldChange("اجزای الگو", entry.Definition, definition)]);
			entry.Definition = definition;
			entry.Title = title;
			entry.NormalizedTitle = StorageCenterRules.NameKey(title);
			entry.IsActive = isActive;
			entry.UpdatedAtUtc = now;
			entry.UpdatedByUserId = scope.UserId;
			return null;
		}, cancellationToken);
	}
}

public sealed record SaveGoodsLookupRequest(
	Guid PeriodId, Guid? Id, string? RowVersion, string? Kind, string? Title, bool? IsActive,
	InventoryBarcodePattern? Pattern = null);

public sealed record GoodsLookupRow(
	Guid Id, string Kind, string Title, bool IsActive, string RowVersion, InventoryBarcodePattern? Pattern);

public sealed record GoodsLookupListResponse(IReadOnlyList<GoodsLookupRow> Items);
