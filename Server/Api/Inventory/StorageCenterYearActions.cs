using Domain;
using Infrastructure.Inventory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>
/// What the user can do across fiscal years (D-175, D-178): see a center in every year, add a center that only a later
/// year records to an earlier open one, and carry this year's values to the next open year. Nothing moves to another
/// year unless one of these is asked for.
/// </summary>
public static partial class StorageCenterEndpoints
{
	private static async Task<IResult> YearsAsync(
		Guid centerId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		CancellationToken cancellationToken)
	{
		if (Verified(httpContext) is not { } scope)
		{
			return ContextRequired();
		}

		var center = await Centers(database, scope).AsNoTracking().Include(x => x.Docks)
			.SingleOrDefaultAsync(x => x.Id == centerId, cancellationToken);
		if (center is null)
		{
			return NotFound();
		}

		var periods = await database.FiscalPeriods.AsNoTracking()
			.Where(x => x.CompanyId == scope.CompanyId)
			.OrderBy(x => x.StartDate).ThenBy(x => x.EndDate).ThenBy(x => x.Id)
			.Select(x => new { x.Id, x.Title, x.Status })
			.ToListAsync(cancellationToken);
		var years = await CenterYears.LoadAsync(database, scope, trackedCenterId: null, cancellationToken);
		return TypedResults.Ok(new CenterYearsResponse(scope.PeriodId, periods.Select(period =>
		{
			var values = years.Resolve(center, period.Id)?.Values;
			return new CenterYearRow(
				period.Id, period.Title, period.Status == FiscalPeriodStatus.Open,
				values is null
					? null
					: new CenterYearValues(
						values.Code, values.Name, StatusName(values.Status), values.StatusReason, values.RegionTitle,
						values.KeeperName, values.Phone, values.PostalCode, values.Address, values.TafsiliCode,
						values.TafsiliTitle));
		}).ToList()));
	}

	/// <summary>The center starts in this year with the values of the earliest year that records it.</summary>
	private static Task<IResult> AddToPeriodAsync(
		Guid centerId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] IStorageUsageRegistry usage,
		[FromServices] TimeProvider timeProvider,
		CancellationToken cancellationToken) =>
		YearActionAsync(httpContext, database, centerId, cancellationToken, async (scope, center, years) =>
		{
			if (years.Resolve(center, scope.PeriodId) is not null || years.EarliestLater(center.Id, scope.PeriodId) is not { } source)
			{
				return (Problem(StatusCodes.Status409Conflict, "storage_already_recorded",
					"این مرکز در این دوره ثبت است."), scope.PeriodId);
			}

			// Later open years without a row of their own will read the new one too.
			List<Guid> shownIn =
			[
				scope.PeriodId,
				.. years.LaterOpen(scope.PeriodId).TakeWhile(x => years.Resolve(center, x) is null),
			];
			foreach (var period in shownIn)
			{
				if (await ClashAsync(database, scope, years, center.Id, period, source.Values, cancellationToken) is { } clash)
				{
					return (clash, scope.PeriodId);
				}
			}

			var now = timeProvider.GetUtcNow().UtcDateTime;
			var values = Copy(source.Values, scope.PeriodId);
			values.IsRemoved = false;
			values.CreatedAtUtc = values.UpdatedAtUtc = now;
			values.CreatedByUserId = values.UpdatedByUserId = scope.UserId;
			database.StorageCenterPeriodSettings.Add(values);
			database.StorageCenterDockPeriodSettings.AddRange(source.Docks.Select(x => Copy(x, scope.PeriodId)));
			AddHistory(database, httpContext, scope, center.Id, "StorageCenterAddedToPeriod", now,
				[new FieldChange("دورهٔ مالی", string.Empty, await PeriodTitleAsync(database, scope.PeriodId, cancellationToken))]);
			return (null, scope.PeriodId);
		}, usage);

	/// <summary>Writes this year's fields over the next open year. Docks and warehouse links stay as they are there.</summary>
	private static Task<IResult> ApplyToNextYearAsync(
		Guid centerId,
		HttpContext httpContext,
		[FromServices] Data.DatabaseContext database,
		[FromServices] IStorageUsageRegistry usage,
		[FromServices] TimeProvider timeProvider,
		[FromServices] Infrastructure.Tenancy.CompanyAccessService companyAccess,
		CancellationToken cancellationToken) =>
		YearActionAsync(httpContext, database, centerId, cancellationToken, async (scope, center, years) =>
		{
			if (years.Resolve(center, scope.PeriodId) is not { } source)
			{
				return (PeriodNotRecorded(), scope.PeriodId);
			}

			var next = years.LaterOpen(scope.PeriodId).FirstOrDefault();
			if (next == Guid.Empty)
			{
				return (Problem(StatusCodes.Status409Conflict, "storage_no_next_year", "سال مالی باز بعدی وجود ندارد."), scope.PeriodId);
			}

			if (years.Resolve(center, next) is not { } target)
			{
				return (PeriodNotRecorded(), scope.PeriodId);
			}

			var from = source.Values;
			var statusChanges = from.Status != target.Values.Status || from.StatusReason != target.Values.StatusReason;
			if (statusChanges
				&& !await companyAccess.HasPermissionAsync(scope.UserId, scope.CompanyId, DeactivatePermission, cancellationToken))
			{
				return (Problem(StatusCodes.Status403Forbidden, "storage_deactivate_forbidden",
					"شما مجوز تغییر وضعیت مرکز را ندارید."), scope.PeriodId);
			}

			if (statusChanges && from.Status == StorageCenterStatus.Inactive)
			{
				// The warehouses the target year has in this center, not those of the latest open year.
				var warehouseIds = (await WarehousesOfCenterAsync(database, scope with { PeriodId = next }, center.Id, cancellationToken))
					.Linked.Select(x => x.Id).ToList();
				if ((await usage.GetUsedWarehousesAsync(scope.TenantId, scope.CompanyId, warehouseIds, cancellationToken)).Count > 0)
				{
					return (Problem(StatusCodes.Status409Conflict, "storage_center_has_stock",
						"مرکز موجودی یا سند دارد و غیرفعال نمی‌شود."), scope.PeriodId);
				}
			}

			if (await ClashAsync(database, scope, years, center.Id, next, from, cancellationToken) is { } clash)
			{
				return (clash, scope.PeriodId);
			}

			// Taken before PrepareWrite, which may add rows that change what is resolved.
			var before = YearFields(target.Values);
			var after = YearFields(from);
			var now = timeProvider.GetUtcNow().UtcDateTime;
			var values = years.PrepareWrite(database, center, next)!.Values;
			values.Code = from.Code;
			values.Name = from.Name;
			values.NormalizedName = from.NormalizedName;
			values.Status = from.Status;
			values.StatusReason = from.StatusReason;
			values.RegionId = from.RegionId;
			values.RegionTitle = from.RegionTitle;
			values.KeeperName = from.KeeperName;
			values.Phone = from.Phone;
			values.PostalCode = from.PostalCode;
			values.Address = from.Address;
			values.TafsiliCode = from.TafsiliCode;
			values.TafsiliTitle = from.TafsiliTitle;
			values.TafsiliSecondTitle = from.TafsiliSecondTitle;
			values.TafsiliClassification = from.TafsiliClassification;
			values.TafsiliParentCode = from.TafsiliParentCode;
			values.TafsiliCurrency = from.TafsiliCurrency;
			values.UpdatedAtUtc = now;
			values.UpdatedByUserId = scope.UserId;
			if (years.IsLatestOpen(next))
			{
				CopyToIdentity(values, center);
				center.UpdatedAtUtc = now;
			}

			var changes = Differences(before, after);
			changes.Insert(0, new FieldChange("دورهٔ مالی", string.Empty, await PeriodTitleAsync(database, next, cancellationToken)));
			AddHistory(database, httpContext, scope, center.Id, "StorageCenterAppliedToNextPeriod", now, changes);
			return (null, scope.PeriodId);
		}, usage);

	/// <summary>The shared frame of a year action: locks, the sent version, one transaction, then the year's detail.</summary>
	private static async Task<IResult> YearActionAsync(
		HttpContext httpContext,
		Data.DatabaseContext database,
		Guid centerId,
		CancellationToken cancellationToken,
		Func<Scope, StorageCenter, CenterYears, Task<(IResult? Failure, Guid ShownPeriod)>> act,
		IStorageUsageRegistry usage)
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
		await LockNewCodeAsync(database, scope.CompanyId, "center", cancellationToken);
		var center = await Centers(database, scope).Include(x => x.Docks)
			.SingleOrDefaultAsync(x => x.Id == centerId, cancellationToken);
		if (center is null)
		{
			return NotFound();
		}

		if (!TryDecode(request.RowVersion, out var version) || !version.SequenceEqual(center.RowVersion))
		{
			return Conflict();
		}

		var years = await CenterYears.LoadAsync(database, scope, centerId, cancellationToken);
		var (failure, shown) = await act(scope, center, years);
		if (failure is not null)
		{
			return failure;
		}

		center.UpdatedByUserId = scope.UserId;
		// Always write the root row, so two actions on the same version cannot both pass.
		database.Entry(center).Property(x => x.UpdatedByUserId).IsModified = true;
		if (await TrySaveAsync(database, cancellationToken) is { } saveFailure)
		{
			return saveFailure;
		}

		if (transaction is not null)
		{
			await transaction.CommitAsync(cancellationToken);
		}

		database.ChangeTracker.Clear();
		return await DetailAsync(database, usage, scope with { PeriodId = shown }, centerId, cancellationToken);
	}

	/// <summary>A code or title that another center already shows in the target year (or holds as its identity).</summary>
	private static async Task<IResult?> ClashAsync(
		Data.DatabaseContext database, Scope scope, CenterYears years, Guid centerId, Guid periodId,
		StorageCenterPeriodSettings values, CancellationToken cancellationToken)
	{
		var target = scope with { PeriodId = periodId };
		var others = await OtherValuesAsync(database, target, centerId, includeLaterYears: false, cancellationToken);
		var identity = years.IsLatestOpen(periodId)
			? await Centers(database, scope).AsNoTracking().Where(x => x.Id != centerId)
				.Select(x => new { x.Code, x.NormalizedName }).ToListAsync(cancellationToken)
			: [];
		if (others.Any(x => x.Code == values.Code) || identity.Any(x => x.Code == values.Code))
		{
			return Problem(StatusCodes.Status409Conflict, "storage_duplicate_code", "مرکز دیگری همین کد را دارد.");
		}

		return others.Any(x => x.NormalizedName == values.NormalizedName)
			|| identity.Any(x => x.NormalizedName == values.NormalizedName)
				? Problem(StatusCodes.Status409Conflict, "storage_duplicate_name", "مرکز دیگری همین عنوان را دارد.")
				: null;
	}

	private static Task<string> PeriodTitleAsync(Data.DatabaseContext database, Guid periodId, CancellationToken cancellationToken) =>
		database.FiscalPeriods.AsNoTracking().Where(x => x.Id == periodId).Select(x => x.Title).SingleAsync(cancellationToken);

	private static Dictionary<string, string> YearFields(StorageCenterPeriodSettings values) => new()
	{
		["کد"] = values.Code,
		["عنوان"] = values.Name,
		["وضعیت"] = StatusTitle(values.Status),
		["دلیل وضعیت"] = values.StatusReason,
		["بخش"] = values.RegionTitle,
		["انباردار"] = values.KeeperName,
		["تلفن"] = values.Phone,
		["کد پستی"] = values.PostalCode,
		["نشانی"] = values.Address,
		["کد تفصیلی"] = values.TafsiliCode,
		["عنوان تفصیلی"] = values.TafsiliTitle,
		["عنوان دوم تفصیلی"] = values.TafsiliSecondTitle,
		["طبقه‌بندی تفصیلی"] = values.TafsiliClassification,
		["تفصیلی پدر"] = values.TafsiliParentCode,
		["ارز پیش‌فرض"] = values.TafsiliCurrency,
	};
}

public sealed record CenterYearActionRequest(Guid PeriodId, string? RowVersion);

public sealed record CenterYearValues(
	string Code, string Name, string Status, string StatusReason, string RegionTitle, string KeeperName, string Phone,
	string PostalCode, string Address, string TafsiliCode, string TafsiliTitle);

/// <param name="Values">Null when the year records nothing for the center.</param>
public sealed record CenterYearRow(Guid PeriodId, string Title, bool Open, CenterYearValues? Values);

public sealed record CenterYearsResponse(Guid PeriodId, List<CenterYearRow> Years);
