using Domain;
using Infrastructure.Inventory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>Creating storage centers from an Excel sheet. A row is held to the same rules as the form.</summary>
public static partial class StorageCenterEndpoints
{
	private static readonly string[] CenterExcelHeaders =
		["کد (خالی: خودکار)", "عنوان", "بخش (عنوان یا کد)", "تلفن", "نشانی", "کد پستی", "انباردار"];

	private static IResult CenterImportTemplate() =>
		TypedResults.File(WarehouseWorkbook.Write("مراکز نگهداری", CenterExcelHeaders, []), WarehouseWorkbook.ContentType,
			"storage-centers-template.xlsx");

	/// <summary>One bad row rejects the whole file.</summary>
	private static async Task<IResult> ImportCentersAsync(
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

		var sheet = WarehouseWorkbook.ReadTemplate(request.Content ?? [], CenterExcelHeaders, out var wrongHeader,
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
		await LockNewCodeAsync(database, scope.CompanyId, "center", cancellationToken);
		var (length, _) = await CodeLengthAsync(database, scope, warehouse: false, cancellationToken);
		var existing = await Centers(database, scope).Select(x => new { x.Code, x.NormalizedName }).ToListAsync(cancellationToken);
		var codes = existing.Select(x => x.Code).ToHashSet();
		var names = existing.Select(x => x.NormalizedName).ToHashSet();
		// A title of this year can differ from the identity's, which follows the latest open year.
		foreach (var other in await OtherValuesAsync(database, scope, except: null, includeLaterYears: true, cancellationToken))
		{
			codes.Add(other.Code);
			names.Add(other.NormalizedName);
		}
		var regions = await Regions(database, scope).AsNoTracking()
			.Select(x => new { x.Id, x.Name, x.Code }).ToListAsync(cancellationToken);
		// Explicit codes are reserved first, so an automatic code never takes one that a later row asks for.
		var explicitCodes = sheet.Select(x => PaddedCode(x.Cells[0], length)).Where(x => x.Length > 0).ToHashSet();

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

			var regionKey = StorageCenterRules.NameKey(cells[2]);
			var regionCode = InventoryCodingRules.NormalizeCode(cells[2]);
			var found = regions.Where(x => StorageCenterRules.NameKey(x.Name) == regionKey
				|| (x.Code.Length > 0 && x.Code == regionCode)).Take(2).ToList();
			if (found.Count != 1)
			{
				problems.Add(found.Count == 0 ? "بخش پیدا نشد" : "بیش از یک بخش با این مشخصه هست؛ کد بخش را بنویسید");
			}

			var phone = StorageCenterRules.Digits(cells[3]);
			if (phone.Length == 0 || !StorageCenterRules.IsPhone(phone))
			{
				problems.Add("تلفن خالی یا نامعتبر است");
			}

			var address = StorageCenterRules.Clean(cells[4]);
			if (address.Length == 0 || address.Length > StorageCenterRules.MaxAddress)
			{
				problems.Add("نشانی خالی یا طولانی است");
			}

			var postal = StorageCenterRules.Digits(cells[5]).Replace("-", string.Empty);
			if (!StorageCenterRules.IsPostalCode(postal))
			{
				problems.Add("کد پستی باید ۱۰ رقم باشد");
			}

			var keeper = StorageCenterRules.Clean(cells[6]);
			if (keeper.Length > StorageCenterRules.MaxName)
			{
				problems.Add("نام انباردار طولانی است");
			}

			if (problems.Count > 0)
			{
				errors.Add($"ردیف {Fa(line)}: {string.Join("، ", problems)}");
				continue;
			}

			var center = new StorageCenter
			{
				TenantId = scope.TenantId,
				CompanyId = scope.CompanyId,
				Code = code,
				Name = name,
				NormalizedName = nameKey,
				RegionId = found[0].Id,
				Phone = phone,
				Address = address,
				PostalCode = postal,
				KeeperName = keeper,
				CreatedAtUtc = now,
				CreatedByUserId = scope.UserId,
				UpdatedAtUtc = now,
				UpdatedByUserId = scope.UserId,
			};
			database.StorageCenters.Add(center);
			var values = FromIdentity(center, scope.PeriodId);
			values.RegionTitle = found[0].Name;
			database.StorageCenterPeriodSettings.Add(values);
			AddHistory(database, httpContext, scope, center.Id, "StorageCenterImported", now,
				[new FieldChange("مرکز", string.Empty, $"{code} - {name}")]);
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
}
