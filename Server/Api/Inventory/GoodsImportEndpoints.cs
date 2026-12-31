using Domain;
using Infrastructure.Inventory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>Creating goods from an Excel sheet. A row is held to the same rules as the form.</summary>
public static partial class StorageCenterEndpoints
{
	private static readonly string[] GoodsExcelHeaders =
	[
		"کد گروه (لایهٔ آخر)", "عنوان", "عنوان انگلیسی", "واحد سنجش", "ماهیت کالا", "کالا یا خدمت",
		"خریدنی (بله/خیر)", "فروختنی (بله/خیر)", "ساختنی (بله/خیر)", "کد مرجع خارجی", "شماره فنی", "شرح",
		"بارکد", "کد مالیاتی",
	];

	private static IResult GoodsImportTemplate() =>
		TypedResults.File(WarehouseWorkbook.Write("کالاها", GoodsExcelHeaders, []), WarehouseWorkbook.ContentType,
			"goods-template.xlsx");

	/// <summary>
	/// With <see cref="ImportGoodsRequest.Preview"/> every row is tried and reported and nothing is kept. Without it
	/// the rows that are not skipped are all created, or none: the first bad one rejects the file.
	/// </summary>
	private static async Task<IResult> ImportGoodsAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, [FromServices] ILoggerFactory loggerFactory,
		[FromServices] TimeProvider timeProvider, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<ImportGoodsRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		var sheet = WarehouseWorkbook.ReadTemplate(request.Content ?? [], GoodsExcelHeaders, out var wrongHeader,
			failure => LogUnreadableWorkbook(loggerFactory, failure));
		if (wrongHeader)
		{
			return GoodsInvalid("سرستون‌های فایل با الگو یکی نیست؛ فایل الگوی کالا را دریافت و پر کنید.");
		}

		if (sheet is null || sheet.Count == 0)
		{
			return GoodsInvalid($"فایل Excel خوانده نشد؛ از فایل الگو استفاده کنید (حداکثر {Fa(WarehouseWorkbook.MaxRows)} ردیف).");
		}

		var skip = (request.Skip ?? []).ToHashSet();
		if (!request.Preview)
		{
			sheet = sheet.Where(x => !skip.Contains(x.Row)).ToList();
			if (sheet.Count == 0)
			{
				return GoodsInvalid("هیچ ردیفی برای ورود انتخاب نشده است.");
			}
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		var today = DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);
		return await WriteGoodsAsync(database, scope, request.PeriodId, now, async settings =>
		{
			var count = await GoodsItemRows(database, scope).CountAsync(x => !x.IsRemoved, cancellationToken);
			if (!request.Preview && count + sheet.Count > MaxGoodsItems)
			{
				return GoodsRule("inventory_goods_limit", "تعداد کالاها به سقف مجاز رسیده است.");
			}

			var groups = await GoodsGroupRows(database, scope).Where(x => !x.IsRemoved).ToListAsync(cancellationToken);
			var byKey = groups.ToDictionary(x => x.StableKey);
			var codes = groups.ToLookup(x => CompactCode(FullGroupCode(x, byKey), settings.Separator), x => x.StableKey);
			var source = await InheritedFromAsync(database, scope, cancellationToken) ?? scope.PeriodId;
			var units = (await database.UnitOfMeasureVersions.AsNoTracking()
					.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && x.FiscalPeriodId == source
						&& !x.IsRemoved && x.Status == UnitOfMeasureStatus.Active)
					.ToListAsync(cancellationToken))
				.ToLookup(x => StorageCenterRules.NameKey(x.Name), x => x.UnitOfMeasureId);
			var natures = (await GoodsLookups(database, scope)
					.Where(x => x.Kind == InventoryGoodsLookupKind.Nature && x.IsActive).ToListAsync(cancellationToken))
				.ToDictionary(x => x.NormalizedTitle, x => x.Id);

			var taxes = await TaxIds(database, scope).AsNoTracking().ToListAsync(cancellationToken);
			var taxIds = taxes.ToLookup(x => StorageCenterRules.Digits(x.Code).ToUpperInvariant(), x => x.Id);
			var checkedRows = new List<GoodsImportRow>();
			foreach (var (line, cells) in sheet)
			{
				var problem = await AddRowAsync(cells);
				if (request.Preview)
				{
					checkedRows.Add(new GoodsImportRow(line, cells[0], cells[1], cells[3], problem));
				}
				else if (problem is not null)
				{
					return GoodsInvalid($"ردیف {Fa(line)}: {problem}");
				}
			}

			// An answer here ends the write without a commit, so a preview keeps nothing.
			return request.Preview ? TypedResults.Ok(new GoodsImportPreview(checkedRows)) : null;

			async Task<string?> AddRowAsync(string[] cells)
			{
				var found = codes[CompactCode(cells[0], settings.Separator)].Take(2).ToList();
				if (found.Count != 1)
				{
					return "گروه کالا با این کد پیدا نشد.";
				}

				var unit = units[StorageCenterRules.NameKey(cells[3])].ToList();
				if (unit.Count != 1)
				{
					return "واحد سنجش فعال با این نام پیدا نشد.";
				}

				if (!natures.TryGetValue(StorageCenterRules.NameKey(cells[4]), out var nature))
				{
					return "ماهیت کالای فعال با این عنوان پیدا نشد.";
				}

				var kind = StorageCenterRules.Clean(cells[5]) switch { "" or "کالا" => 0, "خدمت" => 1, _ => -1 };
				var buy = YesNoCell(cells[6]);
				var sell = YesNoCell(cells[7]);
				var make = YesNoCell(cells[8]);
				if (kind < 0 || buy is null || sell is null || make is null)
				{
					return "«کالا یا خدمت» و ستون‌های بله/خیر را درست پر کنید.";
				}

				if (!(buy.Value || sell.Value || make.Value))
				{
					return "دست‌کم یکی از خریدنی، فروختنی یا ساختنی «بله» باشد.";
				}

				Guid? tax = null;
				if (StorageCenterRules.Digits(cells[13]).ToUpperInvariant() is { Length: > 0 } taxCode)
				{
					var matches = taxIds[taxCode].Take(2).ToList();
					if (matches.Count != 1)
					{
						return "کد مالیاتی در فهرست شناسه‌ها پیدا نشد.";
					}

					tax = matches[0];
				}

				var barcode = StorageCenterRules.Digits(cells[12]);
				var stock = barcode.Length == 0 ? null : new InventoryGoodsStock(
					[], [], [], null, Barcodes: [new InventoryGoodsBarcode(barcode, null, true, true, null)]);
				var id = Guid.NewGuid();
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
				var row = new SaveGoodsRequest(
					scope.PeriodId, id, null, found[0], null, cells[1], cells[2], cells[9], cells[10], GoodsKinds[kind],
					unit[0], nature, ValuationNames[0], null, ReserveNames[0], tax, null, null, buy.Value, sell.Value,
					make.Value, false, false, false, false, false, false, null, null, null, null, null, null, null, null,
					null, cells[11], null, stock);
				if (await ApplyGoodsAsync(database, scope, settings, item, row, isNew: true, today, canStop: false, cancellationToken) is { } refusal)
				{
					return RefusalText(refusal);
				}

				database.InventoryGoodsItems.Add(item);
				AddHistory(database, httpContext, scope, GoodsItemEntity, id, "GoodsImported", now,
					await GoodsChangesAsync(database, scope, null, item, cancellationToken));
				// The next row's serial and uniqueness checks must see this one; the transaction still holds it all.
				await database.SaveChangesAsync(cancellationToken);
				return null;
			}
		}, cancellationToken);
	}

	private static bool? YesNoCell(string text) => StorageCenterRules.Clean(text) switch
	{
		"بله" => true,
		"" or "خیر" => false,
		_ => null,
	};

	/// <summary>A code as typed in a sheet, without the separator the company writes between layers.</summary>
	private static string CompactCode(string code, string? separator)
	{
		var compact = InventoryGoodsGroupRules.Code(code);
		return string.IsNullOrEmpty(separator) ? compact : compact.Replace(separator, string.Empty, StringComparison.Ordinal);
	}

	private static string FullGroupCode(InventoryGoodsGroup group, Dictionary<Guid, InventoryGoodsGroup> groups) =>
		groups.TryGetValue(group.ParentKey, out var parent) ? FullGroupCode(parent, groups) + group.Code : group.Code;

	private static string RefusalText(IResult refusal) => (refusal as IValueHttpResult)?.Value switch
	{
		HttpValidationProblemDetails validation => string.Join(" ", validation.Errors.SelectMany(x => x.Value)),
		ProblemDetails problem => problem.Title ?? problem.Detail ?? "ردیف پذیرفته نشد.",
		_ => "ردیف پذیرفته نشد.",
	};
}

/// <summary>The sheet travels as base64; <see cref="Skip"/> holds the sheet rows the user left out.</summary>
public sealed record ImportGoodsRequest(Guid PeriodId, byte[]? Content, bool Preview = false, int[]? Skip = null);

public sealed record GoodsImportPreview(IReadOnlyList<GoodsImportRow> Rows);

public sealed record GoodsImportRow(int Line, string Group, string Title, string Unit, string? Problem);
