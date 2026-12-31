using Domain;
using Infrastructure.Access;
using Infrastructure.Inventory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>Tax identifiers of goods and services: list, form, status, history and Excel.</summary>
public static partial class StorageCenterEndpoints
{
	public const string TaxIdViewPermission = "inventory.tax-ids.view";
	public const string TaxIdCreatePermission = "inventory.tax-ids.create";
	public const string TaxIdEditPermission = "inventory.tax-ids.edit";
	public const string TaxIdDeactivatePermission = "inventory.tax-ids.deactivate";
	public const string TaxIdDeletePermission = "inventory.tax-ids.delete";

	private const string TaxIdEntity = "InventoryTaxId";
	private const int MaxTaxIds = 20000;
	private const int MaxTaxIdSelection = 100;

	private static readonly string[] TaxKindKeys =
		["privateDomestic", "privateImported", "privateService", "publicDomestic", "publicImported", "publicService"];

	private static readonly string[] TaxKindTitles =
		["اختصاصی داخل", "اختصاصی وارداتی", "اختصاصی خدمت", "عمومی داخل", "عمومی وارداتی", "عمومی خدمت"];

	private static readonly string[] TaxIdExcelHeaders =
		["شناسه", "نام کالا و خدمات", "نوع", "ارزش افزوده (٪)", "تاریخ ایجاد", "تاریخ اجرا", "تاریخ انقضا"];

	private static void MapTaxIdEndpoints(RouteGroupBuilder api)
	{
		var taxIds = api.MapGroup("/inventory/tax-ids");
		taxIds.AddEndpointFilter(new Infrastructure.FiscalPeriods.FiscalPeriodProblemFilter());
		Read(taxIds.MapGet("", TaxIdListAsync));
		// The new form only needs to know the period, so creating is enough; no identifier is read for it.
		Read(taxIds.MapGet("/options", TaxIdOptions), TaxIdCreatePermission);
		Read(taxIds.MapGet("/{taxId:guid}", TaxIdGetAsync));
		Read(taxIds.MapGet("/{taxId:guid}/history", TaxIdHistoryAsync));
		Read(taxIds.MapGet("/export", TaxIdExportAsync));
		Read(taxIds.MapGet("/import-template", TaxIdImportTemplate));
		Write(taxIds.MapPost("", CreateTaxIdAsync), TaxIdCreatePermission);
		Write(taxIds.MapPut("/{taxId:guid}", UpdateTaxIdAsync), TaxIdEditPermission);
		Write(taxIds.MapPost("/{taxId:guid}/status", ChangeTaxIdStatusAsync), TaxIdDeactivatePermission);
		Write(taxIds.MapPost("/{taxId:guid}/delete", DeleteTaxIdAsync), TaxIdDeletePermission, Sensitive);
		Write(taxIds.MapPost("/import", ImportTaxIdsAsync), TaxIdCreatePermission, Sensitive);

		static void Read(RouteHandlerBuilder route, params string[] alternatives) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, TaxIdViewPermission, CompanyModuleAccessIntent.Read,
				alternativeReadPermissions: alternatives.Length == 0 ? null : (IReadOnlyList<string>)alternatives)
			.RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy);

		static void Write(RouteHandlerBuilder route, string permission, string policy = Infrastructure.Security.RateLimitingPolicies.ApiPolicy) => route
			.RequireCompanyModule(CompanyModuleSubsystems.Inventory, permission, CompanyModuleAccessIntent.Write)
			.RequireRateLimiting(policy);
	}

	private static IQueryable<InventoryTaxId> TaxIds(Data.DatabaseContext database, Scope scope) =>
		database.InventoryTaxIds.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);

	private static TaxIdRow TaxRow(InventoryTaxId x) => new(
		x.Id, x.Code, x.Title, TaxKindKeys[(int)x.Kind], TaxKindTitles[(int)x.Kind], x.VatRate, TaxStatusName(x.Status),
		x.StatusReason, x.IssuedOn, x.EffectiveOn, x.ExpiresOn, x.UpdatedAtUtc, Convert.ToBase64String(x.RowVersion));

	private static string TaxStatusName(InventoryTaxIdStatus status) => status switch
	{
		InventoryTaxIdStatus.Suspended => "suspended",
		InventoryTaxIdStatus.Inactive => "inactive",
		_ => "active",
	};

	private static string TaxStatusTitle(InventoryTaxIdStatus status) => status switch
	{
		InventoryTaxIdStatus.Suspended => "معلق",
		InventoryTaxIdStatus.Inactive => "غیرفعال",
		_ => "فعال",
	};

	private static IResult TaxInvalid(IReadOnlyList<string> errors) =>
		TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["taxId"] = errors.ToArray() });

	private static IResult TaxCodeTaken() =>
		Problem(StatusCodes.Status409Conflict, "inventory_tax_id_code_taken", "این شناسه قبلاً ثبت شده است.");

	private static async Task<IResult> TaxIdListAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var rows = await TaxIds(database, scope).AsNoTracking().OrderBy(x => x.Code).ToListAsync(cancellationToken);
		return TypedResults.Ok(new TaxIdListResponse(scope.PeriodId, scope.AllowsWrites, rows.Select(TaxRow).ToList()));
	}

	private static IResult TaxIdOptions(HttpContext httpContext) =>
		Verified(httpContext) is { } scope
			? TypedResults.Ok(new TaxIdOptionsResponse(scope.PeriodId, scope.AllowsWrites))
			: ContextRequired();

	private static async Task<IResult> TaxIdGetAsync(
		Guid taxId, HttpContext httpContext, [FromServices] Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var row = await TaxIds(database, scope).AsNoTracking().SingleOrDefaultAsync(x => x.Id == taxId, cancellationToken);
		return row is null ? NotFound() : TypedResults.Ok(new TaxIdDetail(scope.PeriodId, scope.AllowsWrites, TaxRow(row)));
	}

	private static async Task<IResult> TaxIdHistoryAsync(
		Guid taxId, HttpContext httpContext, [FromServices] Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		return await TaxIds(database, scope).AnyAsync(x => x.Id == taxId, cancellationToken)
			? TypedResults.Ok(await HistoryEntriesAsync(database, scope, TaxIdEntity, taxId, cancellationToken))
			: NotFound();
	}

	/// <summary>The checked values of a tax identifier, or what is wrong with them.</summary>
	private static (InventoryTaxId? Value, List<string> Errors) CheckTaxId(
		string? code, string? title, int kind, decimal? vatRate, DateOnly? issuedOn, DateOnly? effectiveOn, DateOnly? expiresOn)
	{
		var errors = new List<string>();
		var digits = StorageCenterRules.Digits(code);
		if (digits.Length != InventoryTaxId.CodeLength || !digits.All(char.IsAsciiDigit))
		{
			errors.Add("شناسه باید دقیقاً ۱۳ رقم باشد.");
		}

		var name = StorageCenterRules.Clean(title);
		if (name.Length is 0 or > InventoryTaxId.MaxTitle)
		{
			errors.Add("«نام کالا و خدمات» را وارد کنید (حداکثر ۳۰۰ نویسه).");
		}

		if (kind < 0 || kind >= TaxKindKeys.Length)
		{
			errors.Add("«نوع» را انتخاب کنید.");
		}

		if (vatRate is not { } rate || rate < 0 || rate > 100 || decimal.Round(rate, 2) != rate)
		{
			errors.Add("«ارزش افزوده» باید عددی از ۰ تا ۱۰۰ با حداکثر دو رقم اعشار باشد.");
		}

		if (effectiveOn is { } start && expiresOn is { } end && end < start)
		{
			errors.Add("تاریخ انقضا پیش از تاریخ اجراست.");
		}

		return errors.Count > 0
			? (null, errors)
			: (new InventoryTaxId
			{
				Code = digits,
				Title = name,
				Kind = (InventoryTaxIdKind)kind,
				VatRate = vatRate!.Value,
				IssuedOn = issuedOn,
				EffectiveOn = effectiveOn,
				ExpiresOn = expiresOn,
			}, errors);
	}

	private static List<FieldChange> TaxChanges(InventoryTaxId before, InventoryTaxId after)
	{
		static string Date(DateOnly? value) => value?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
		static string Rate(decimal value) => value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
		return new[]
		{
			new FieldChange("شناسه", before.Code, after.Code),
			new FieldChange("نام کالا و خدمات", before.Title, after.Title),
			new FieldChange("نوع", TaxKindTitles[(int)before.Kind], TaxKindTitles[(int)after.Kind]),
			new FieldChange("ارزش افزوده", Rate(before.VatRate), Rate(after.VatRate)),
			new FieldChange("تاریخ ایجاد", Date(before.IssuedOn), Date(after.IssuedOn)),
			new FieldChange("تاریخ اجرا", Date(before.EffectiveOn), Date(after.EffectiveOn)),
			new FieldChange("تاریخ انقضا", Date(before.ExpiresOn), Date(after.ExpiresOn)),
		}.Where(x => x.Old != x.New).ToList();
	}

	private static Task<IResult> CreateTaxIdAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, [FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken) =>
		SaveTaxIdAsync(httpContext, database, timeProvider, taxId: null, cancellationToken);

	private static Task<IResult> UpdateTaxIdAsync(
		Guid taxId, HttpContext httpContext, [FromServices] Data.DatabaseContext database, [FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken) =>
		SaveTaxIdAsync(httpContext, database, timeProvider, taxId, cancellationToken);

	private static async Task<IResult> SaveTaxIdAsync(
		HttpContext httpContext, Data.DatabaseContext database, TimeProvider timeProvider, Guid? taxId,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var (request, bodyError) = await InventoryJsonBody.ReadAsync<SaveTaxIdRequest>(httpContext);
		if (request is null)
		{
			return bodyError!;
		}

		if (request.PeriodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		var (value, errors) = CheckTaxId(request.Code, request.Title, Array.IndexOf(TaxKindKeys, request.Kind), request.VatRate,
			request.IssuedOn, request.EffectiveOn, request.ExpiresOn);
		if (value is null)
		{
			return TaxInvalid(errors);
		}

		await using var transaction = await SerializableAsync(database, scope, cancellationToken);
		var now = timeProvider.GetUtcNow().UtcDateTime;
		InventoryTaxId row;
		if (taxId is { } id)
		{
			var found = await TaxIds(database, scope).SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
			if (found is null)
			{
				return NotFound();
			}

			if (!TryDecode(request.RowVersion, out var version) || !version.SequenceEqual(found.RowVersion))
			{
				return Conflict();
			}

			row = found;
		}
		else
		{
			if (request.Id is not { } createId || createId == Guid.Empty)
			{
				return TaxInvalid(["شناسهٔ درخواست ثبت ارسال نشده است."]);
			}

			// The same create sent again after a lost answer; an id of another company gets the same answer.
			if (await database.InventoryTaxIds.AnyAsync(x => x.Id == createId, cancellationToken))
			{
				return Problem(StatusCodes.Status409Conflict, "inventory_tax_id_already_created", "این درخواست پیش‌تر ثبت شده است.");
			}

			if (await TaxIds(database, scope).CountAsync(cancellationToken) >= MaxTaxIds)
			{
				return TaxInvalid(["تعداد شناسه‌های مالیاتی از سقف مجاز بیشتر می‌شود."]);
			}

			row = new InventoryTaxId { TenantId = scope.TenantId, CompanyId = scope.CompanyId, CreatedAtUtc = now, CreatedByUserId = scope.UserId };
			row.SetId(createId);
		}

		if (await TaxIds(database, scope).AnyAsync(x => x.Code == value.Code && x.Id != row.Id, cancellationToken))
		{
			return TaxCodeTaken();
		}

		var changes = taxId is null
			? [new FieldChange("تعریف شناسه", string.Empty, value.Code)]
			: TaxChanges(row, value);
		if (changes.Count == 0)
		{
			return TypedResults.Ok(new TaxIdDetail(scope.PeriodId, scope.AllowsWrites, TaxRow(row)));
		}

		row.Code = value.Code;
		row.Title = value.Title;
		row.Kind = value.Kind;
		row.VatRate = value.VatRate;
		row.IssuedOn = value.IssuedOn;
		row.EffectiveOn = value.EffectiveOn;
		row.ExpiresOn = value.ExpiresOn;
		row.UpdatedAtUtc = now;
		row.UpdatedByUserId = scope.UserId;
		if (taxId is null)
		{
			database.InventoryTaxIds.Add(row);
		}

		AddHistory(database, httpContext, scope, TaxIdEntity, row.Id, taxId is null ? "TaxIdCreated" : "TaxIdUpdated", now, changes);
		return await CommitTaxIdsAsync(database, transaction, cancellationToken)
			?? TypedResults.Ok(new TaxIdDetail(scope.PeriodId, scope.AllowsWrites, TaxRow(row)));
	}

	/// <summary>Saves and commits; a clash with another writer is answered instead of failing.</summary>
	private static async Task<IResult?> CommitTaxIdsAsync(
		Data.DatabaseContext database, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction,
		CancellationToken cancellationToken)
	{
		try
		{
			await database.SaveChangesAsync(cancellationToken);
			if (transaction is not null)
			{
				await transaction.CommitAsync(cancellationToken);
			}

			return null;
		}
		catch (DbUpdateConcurrencyException)
		{
			return Conflict();
		}
		catch (DbUpdateException exception) when (exception.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 1205 or 2601 or 2627 or 547 })
		{
			return Conflict();
		}
	}

	private static async Task<IResult> ChangeTaxIdStatusAsync(
		Guid taxId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
		[FromServices] TimeProvider timeProvider, CancellationToken cancellationToken)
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

		InventoryTaxIdStatus? status = request.Status switch
		{
			"active" => InventoryTaxIdStatus.Active,
			"suspended" => InventoryTaxIdStatus.Suspended,
			"inactive" => InventoryTaxIdStatus.Inactive,
			_ => null,
		};
		if (status is null)
		{
			return TaxInvalid(["وضعیت معتبر نیست."]);
		}

		var reason = status == InventoryTaxIdStatus.Active ? string.Empty : StorageCenterRules.Clean(request.Reason);
		if (status != InventoryTaxIdStatus.Active && reason.Length is 0 or > InventoryTaxId.MaxReason)
		{
			return TaxInvalid(["دلیل تغییر وضعیت را بنویسید (حداکثر ۵۰۰ نویسه)."]);
		}

		await using var transaction = await SerializableAsync(database, scope, cancellationToken);
		var row = await TaxIds(database, scope).SingleOrDefaultAsync(x => x.Id == taxId, cancellationToken);
		if (row is null)
		{
			return NotFound();
		}

		if (!TryDecode(request.RowVersion, out var version) || !version.SequenceEqual(row.RowVersion))
		{
			return Conflict();
		}

		var now = timeProvider.GetUtcNow().UtcDateTime;
		AddHistory(database, httpContext, scope, TaxIdEntity, row.Id, "TaxIdStatusChanged", now,
		[
			new FieldChange("وضعیت", TaxStatusTitle(row.Status), TaxStatusTitle(status.Value)),
			new FieldChange("دلیل وضعیت", row.StatusReason, reason),
		]);
		row.Status = status.Value;
		row.StatusReason = reason;
		row.UpdatedAtUtc = now;
		row.UpdatedByUserId = scope.UserId;
		return await CommitTaxIdsAsync(database, transaction, cancellationToken)
			?? TypedResults.Ok(new TaxIdDetail(scope.PeriodId, scope.AllowsWrites, TaxRow(row)));
	}

	private static async Task<IResult> DeleteTaxIdAsync(
		Guid taxId, HttpContext httpContext, [FromServices] Data.DatabaseContext database,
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

		if (request.PeriodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		await using var transaction = await SerializableAsync(database, scope, cancellationToken);
		var row = await TaxIds(database, scope).SingleOrDefaultAsync(x => x.Id == taxId, cancellationToken);
		if (row is null)
		{
			return NotFound();
		}

		if (!TryDecode(request.RowVersion, out var version) || !version.SequenceEqual(row.RowVersion))
		{
			return Conflict();
		}

		// An identifier belongs to the company, so an item of any period keeps it from being deleted.
		// A combination's own identifier is inside the stock details of its item.
		var inStock = taxId.ToString();
		if (await database.InventoryGoodsItems.AnyAsync(
			x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && !x.IsRemoved
				&& (x.TaxId == taxId || x.Stock.Contains(inStock)),
			cancellationToken))
		{
			return Problem(StatusCodes.Status409Conflict, "inventory_tax_id_in_use", "این شناسه به کالا وصل است و حذف نمی‌شود.");
		}

		database.InventoryTaxIds.Remove(row);
		AddHistory(database, httpContext, scope, TaxIdEntity, row.Id, "TaxIdDeleted", timeProvider.GetUtcNow().UtcDateTime,
			[new FieldChange("شناسه", row.Code, string.Empty)]);
		return await CommitTaxIdsAsync(database, transaction, cancellationToken) ?? TypedResults.NoContent();
	}

	private static async Task<IResult> TaxIdExportAsync(
		HttpContext httpContext, [FromServices] Data.DatabaseContext database, [FromQuery(Name = "id")] Guid[] ids,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		if (ids.Length > MaxTaxIdSelection)
		{
			return TaxInvalid(["برای خروجی حداکثر ۱۰۰ مورد را انتخاب کنید."]);
		}

		var query = TaxIds(database, scope).AsNoTracking();
		if (ids.Length > 0)
		{
			query = query.Where(x => ids.Contains(x.Id));
		}

		var rows = await query.OrderBy(x => x.Code).ToListAsync(cancellationToken);
		return TypedResults.File(WarehouseWorkbook.Write("شناسه مالیاتی", TaxIdExcelHeaders, rows.Select(x => (IReadOnlyList<string>)
		[
			x.Code, x.Title, TaxKindTitles[(int)x.Kind], x.VatRate.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
			JalaliText(x.IssuedOn), JalaliText(x.EffectiveOn), JalaliText(x.ExpiresOn),
		])), WarehouseWorkbook.ContentType, "tax-ids.xlsx");
	}

	private static IResult TaxIdImportTemplate() =>
		TypedResults.File(WarehouseWorkbook.Write("شناسه مالیاتی", TaxIdExcelHeaders,
		[
			["2720000019175", "نمونه: کیف اداری", "عمومی داخل", "10", "1405/01/01", "1405/01/01", ""],
		]), WarehouseWorkbook.ContentType, "tax-ids-template.xlsx");

	private static string JalaliText(DateOnly? value)
	{
		if (value is not { } date)
		{
			return string.Empty;
		}

		var calendar = new System.Globalization.PersianCalendar();
		var at = date.ToDateTime(TimeOnly.MinValue);
		return string.Create(System.Globalization.CultureInfo.InvariantCulture,
			$"{calendar.GetYear(at):0000}/{calendar.GetMonth(at):00}/{calendar.GetDayOfMonth(at):00}");
	}

	/// <summary>A Persian date written as year/month/day with either digit set; false when the text is not one.</summary>
	private static bool TryJalali(string text, out DateOnly? value)
	{
		value = null;
		var latin = StorageCenterRules.Digits(text);
		if (latin.Length == 0)
		{
			return true;
		}

		var parts = latin.Split('/', '-');
		if (parts.Length != 3
			|| !int.TryParse(parts[0], out var year) || !int.TryParse(parts[1], out var month) || !int.TryParse(parts[2], out var day))
		{
			return false;
		}

		try
		{
			value = DateOnly.FromDateTime(new System.Globalization.PersianCalendar().ToDateTime(year, month, day, 0, 0, 0, 0));
			return year is >= 1300 and <= 1500;
		}
		catch (ArgumentOutOfRangeException)
		{
			return false;
		}
	}

	/// <summary>
	/// With <see cref="ImportGoodsRequest.Preview"/> every row is checked and reported and nothing is kept. Without it
	/// the rows that are not skipped are all stored, or none: one wrong row refuses the file with the reason of each.
	/// </summary>
	private static async Task<IResult> ImportTaxIdsAsync(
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

		if (request.PeriodId != scope.PeriodId)
		{
			return ContextChanged();
		}

		var sheet = WarehouseWorkbook.ReadTemplate(request.Content ?? [], TaxIdExcelHeaders, out var wrongHeader,
			failure => LogUnreadableWorkbook(loggerFactory, failure));
		if (wrongHeader)
		{
			return TaxInvalid(["سرستون‌های فایل با الگو یکی نیست؛ فایل الگوی همین فهرست را دریافت و پر کنید."]);
		}

		if (sheet is null || sheet.Count == 0)
		{
			return TaxInvalid([$"فایل Excel خوانده نشد؛ از فایل الگو استفاده کنید (حداکثر {Fa(WarehouseWorkbook.MaxRows)} ردیف)."]);
		}

		var skip = (request.Skip ?? []).ToHashSet();
		if (!request.Preview)
		{
			sheet = sheet.Where(x => !skip.Contains(x.Row)).ToList();
			if (sheet.Count == 0)
			{
				return TaxInvalid(["هیچ ردیفی برای ورود انتخاب نشده است."]);
			}
		}

		await using var transaction = await SerializableAsync(database, scope, cancellationToken);
		var codes = (await TaxIds(database, scope).Select(x => x.Code).ToListAsync(cancellationToken)).ToHashSet();
		if (!request.Preview && codes.Count + sheet.Count > MaxTaxIds)
		{
			return TaxInvalid(["تعداد شناسه‌های مالیاتی از سقف مجاز بیشتر می‌شود."]);
		}

		var kinds = TaxKindTitles.Select(StorageCenterRules.NameKey).ToList();
		var errors = new List<string>();
		var checkedRows = new List<TaxIdImportRow>();
		var now = timeProvider.GetUtcNow().UtcDateTime;
		foreach (var (line, cells) in sheet)
		{
			var datesRead = TryJalali(cells[4], out var issuedOn);
			datesRead &= TryJalali(cells[5], out var effectiveOn);
			datesRead &= TryJalali(cells[6], out var expiresOn);
			decimal? rate = decimal.TryParse(StorageCenterRules.Digits(cells[3]), System.Globalization.NumberStyles.AllowDecimalPoint,
				System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
			var (value, problems) = CheckTaxId(cells[0], cells[1], kinds.IndexOf(StorageCenterRules.NameKey(cells[2])), rate,
				issuedOn, effectiveOn, expiresOn);
			if (!datesRead)
			{
				problems.Add("تاریخ باید به شکل ۱۴۰۵/۰۱/۳۱ باشد");
			}
			else if (value is not null && !codes.Add(value.Code))
			{
				problems.Add("شناسه تکراری است");
			}

			if (request.Preview)
			{
				// Nothing of a preview is added to the context, so nothing can be saved.
				checkedRows.Add(new TaxIdImportRow(line, cells[0], cells[1], cells[2], problems.Count > 0 ? string.Join("، ", problems) : null));
				continue;
			}

			if (value is null || problems.Count > 0)
			{
				errors.Add($"ردیف {Fa(line)}: {string.Join("، ", problems)}");
				continue;
			}

			value.SetId(Guid.NewGuid());
			value.TenantId = scope.TenantId;
			value.CompanyId = scope.CompanyId;
			value.CreatedAtUtc = value.UpdatedAtUtc = now;
			value.CreatedByUserId = value.UpdatedByUserId = scope.UserId;
			database.InventoryTaxIds.Add(value);
			AddHistory(database, httpContext, scope, TaxIdEntity, value.Id, "TaxIdCreated", now,
				[new FieldChange("تعریف شناسه", string.Empty, value.Code)]);
		}

		if (request.Preview)
		{
			return TypedResults.Ok(new TaxIdImportPreview(checkedRows));
		}

		if (errors.Count > 0)
		{
			return TaxInvalid(errors.Take(20).ToList());
		}

		return await CommitTaxIdsAsync(database, transaction, cancellationToken) ?? TypedResults.Ok(new TaxIdImportResponse(sheet.Count));
	}
}

public sealed record TaxIdRow(
	Guid Id, string Code, string Title, string Kind, string KindTitle, decimal VatRate, string Status, string StatusReason,
	DateOnly? IssuedOn, DateOnly? EffectiveOn, DateOnly? ExpiresOn, DateTime UpdatedAtUtc, string RowVersion);

public sealed record TaxIdListResponse(Guid PeriodId, bool AllowsWrites, IReadOnlyList<TaxIdRow> Items);

public sealed record TaxIdOptionsResponse(Guid PeriodId, bool AllowsWrites);

public sealed record TaxIdDetail(Guid PeriodId, bool AllowsWrites, TaxIdRow Item);

public sealed record SaveTaxIdRequest(
	Guid PeriodId, Guid? Id, string? RowVersion, string? Code, string? Title, string? Kind, decimal? VatRate,
	DateOnly? IssuedOn, DateOnly? EffectiveOn, DateOnly? ExpiresOn);

public sealed record TaxIdImportResponse(int Created);

public sealed record TaxIdImportRow(int Row, string Code, string Title, string Kind, string? Problem);

public sealed record TaxIdImportPreview(IReadOnlyList<TaxIdImportRow> Rows);
