using Domain;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>
/// What a storage center is in one fiscal year (D-178). The center row is the company-wide identity; the values of a
/// year are its period row and the dock rows of that year, read together as one snapshot.
/// </summary>
/// <remarks>
/// <para>A period reads its own row; without one, the row of the latest earlier period. A center that has no row at all
/// (its company had no open period when the data moved) reads its identity, as before. A center whose rows all belong
/// to later periods has no recorded values in this one.</para>
/// <para>A write never changes what another year shows: later open years that still read through the written one get
/// their own copy first. The identity keeps the values of the latest open year, which is what the warehouse screens
/// (not yet period aware) read.</para>
/// </remarks>
public static partial class StorageCenterEndpoints
{
	private sealed record YearState(
		StorageCenterPeriodSettings Values, List<StorageCenterDockPeriodSettings> Docks, bool Own);

	private sealed class CenterYears
	{
		private readonly Dictionary<Guid, DateOnly> starts;
		private readonly List<Guid> openPeriods;
		private readonly List<StorageCenterPeriodSettings> rows;
		private readonly List<StorageCenterDockPeriodSettings> docks;
		private readonly Dictionary<Guid, string> regions;

		private CenterYears(
			Dictionary<Guid, DateOnly> starts, List<Guid> openPeriods, Dictionary<Guid, string> regions,
			List<StorageCenterPeriodSettings> rows, List<StorageCenterDockPeriodSettings> docks)
		{
			this.regions = regions;
			this.starts = starts;
			this.openPeriods = openPeriods;
			this.rows = rows;
			this.docks = docks;
		}

		/// <summary>Rows are tracked for writing: those of one center, or all of them when asked. Otherwise read only.</summary>
		public static async Task<CenterYears> LoadAsync(
			Data.DatabaseContext database, Scope scope, Guid? trackedCenterId, CancellationToken cancellationToken,
			bool trackAll = false)
		{
			var periods = await database.FiscalPeriods.AsNoTracking()
				.Where(x => x.CompanyId == scope.CompanyId)
				.OrderBy(x => x.StartDate).ThenBy(x => x.EndDate).ThenBy(x => x.Id)
				.Select(x => new { x.Id, x.StartDate, x.Status })
				.ToListAsync(cancellationToken);
			var rows = database.StorageCenterPeriodSettings
				.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);
			var docks = database.StorageCenterDockPeriodSettings
				.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);
			if (trackedCenterId is { } centerId)
			{
				rows = rows.Where(x => x.StorageCenterId == centerId);
				docks = docks.Where(x => x.StorageCenterId == centerId);
			}
			else if (!trackAll)
			{
				rows = rows.AsNoTracking();
				docks = docks.AsNoTracking();
			}

			return new CenterYears(
				periods.ToDictionary(x => x.Id, x => x.StartDate),
				periods.Where(x => x.Status == FiscalPeriodStatus.Open).Select(x => x.Id).ToList(),
				await Regions(database, scope).AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken),
				await rows.ToListAsync(cancellationToken),
				await docks.ToListAsync(cancellationToken));
		}

		public bool IsLatestOpen(Guid periodId) => openPeriods.Count > 0 && openPeriods[^1] == periodId;

		public List<Guid> LaterOpen(Guid periodId) => openPeriods.Where(x => starts[x] > starts[periodId]).ToList();

		/// <summary>Whether a year other than this one holds, or reads, values of the center.</summary>
		public bool UsedByOtherPeriods(Guid centerId, Guid periodId) =>
			rows.Any(x => x.StorageCenterId == centerId && x.FiscalPeriodId != periodId)
			|| LaterOpen(periodId).Any(later => rows.All(x => x.StorageCenterId != centerId || x.FiscalPeriodId != later));

		/// <summary>Null when the year has no recorded values for the center.</summary>
		public YearState? Resolve(StorageCenter center, Guid periodId)
		{
			var ofCenter = rows.Where(x => x.StorageCenterId == center.Id).ToList();
			if (ofCenter.Count == 0)
			{
				var identity = FromIdentity(center, periodId);
				identity.RegionTitle = center.RegionId is { } regionId ? regions.GetValueOrDefault(regionId, string.Empty) : string.Empty;
				return new YearState(
					identity,
					center.Docks.Select(x => FromIdentity(x, periodId)).OrderBy(x => x.Ordering).ThenBy(x => x.Name).ToList(),
					Own: false);
			}

			var row = ofCenter.SingleOrDefault(x => x.FiscalPeriodId == periodId)
				?? ofCenter.Where(x => starts[x.FiscalPeriodId] < starts[periodId])
					.OrderByDescending(x => starts[x.FiscalPeriodId]).ThenByDescending(x => x.FiscalPeriodId)
					.FirstOrDefault();
			return row is null or { IsRemoved: true }
				? null
				: new YearState(
					row,
					docks.Where(x => x.StorageCenterId == center.Id && x.FiscalPeriodId == row.FiscalPeriodId && !x.IsRemoved)
						.OrderBy(x => x.Ordering).ThenBy(x => x.Name).ToList(),
					Own: row.FiscalPeriodId == periodId);
		}

		/// <summary>The values of the first later year that records the center, with its docks. Null when none does.</summary>
		public YearState? EarliestLater(Guid centerId, Guid periodId)
		{
			var row = rows.Where(x => x.StorageCenterId == centerId && !x.IsRemoved && starts[x.FiscalPeriodId] > starts[periodId])
				.OrderBy(x => starts[x.FiscalPeriodId]).ThenBy(x => x.FiscalPeriodId)
				.FirstOrDefault();
			return row is null
				? null
				: new YearState(
					row,
					docks.Where(x => x.StorageCenterId == centerId && x.FiscalPeriodId == row.FiscalPeriodId && !x.IsRemoved)
						.OrderBy(x => x.Ordering).ThenBy(x => x.Name).ToList(),
					Own: false);
		}

		/// <summary>Tells what a write has just given a year, so that copies of it are made from the new rows.</summary>
		public void Record(StorageCenterPeriodSettings values, IReadOnlyCollection<StorageCenterDockPeriodSettings> yearDocks)
		{
			if (!rows.Contains(values))
			{
				rows.Add(values);
			}

			docks.RemoveAll(x => x.StorageCenterId == values.StorageCenterId && x.FiscalPeriodId == values.FiscalPeriodId);
			docks.AddRange(yearDocks);
		}

		/// <summary>Whether a dock still has values in some year.</summary>
		public bool DockUsedByOtherPeriods(Guid dockId, Guid periodId) =>
			docks.Any(x => x.DockId == dockId && x.FiscalPeriodId != periodId);

		/// <summary>
		/// The year's own tracked rows, created from what it reads now when it has none. Null when it has no values.
		/// </summary>
		public YearState? Own(Data.DatabaseContext database, StorageCenter center, Guid periodId) =>
			Resolve(center, periodId) is { } state ? Materialize(database, state, periodId) : null;

		/// <summary>Before a write: later open years keep what they show now, and the written year gets its rows.</summary>
		public YearState? PrepareWrite(Data.DatabaseContext database, StorageCenter center, Guid periodId)
		{
			if (Resolve(center, periodId) is not { } mine)
			{
				return null;
			}

			// Read all of them before adding any row: the first added row changes what the others would resolve to.
			var later = LaterOpen(periodId).Select(x => (Period: x, State: Resolve(center, x))).ToList();
			foreach (var (period, state) in later)
			{
				if (state is not null)
				{
					Materialize(database, state, period);
				}
			}

			return Materialize(database, mine, periodId);
		}

		private YearState Materialize(Data.DatabaseContext database, YearState state, Guid periodId)
		{
			if (state.Own)
			{
				return state;
			}

			var values = Copy(state.Values, periodId);
			var copies = state.Docks.Select(x => Copy(x, periodId)).ToList();
			database.StorageCenterPeriodSettings.Add(values);
			database.StorageCenterDockPeriodSettings.AddRange(copies);
			rows.Add(values);
			docks.AddRange(copies);
			return new YearState(values, copies, Own: true);
		}
	}

	/// <summary>
	/// Every other center as the selected year shows it; for a new center also as the later open years show it,
	/// because they will show the new one too.
	/// </summary>
	private static async Task<List<StorageCenterPeriodSettings>> OtherValuesAsync(
		Data.DatabaseContext database, Scope scope, Guid? except, bool includeLaterYears, CancellationToken cancellationToken)
	{
		var centers = await Centers(database, scope).AsNoTracking().Where(x => x.Id != except).ToListAsync(cancellationToken);
		var years = await CenterYears.LoadAsync(database, scope, trackedCenterId: null, cancellationToken);
		List<Guid> shown = includeLaterYears ? [scope.PeriodId, .. years.LaterOpen(scope.PeriodId)] : [scope.PeriodId];
		return shown.SelectMany(period => centers.Select(x => years.Resolve(x, period)?.Values))
			.OfType<StorageCenterPeriodSettings>().ToList();
	}

	private static StorageCenterPeriodSettings FromIdentity(StorageCenter center, Guid periodId) => new()
	{
		TenantId = center.TenantId,
		CompanyId = center.CompanyId,
		FiscalPeriodId = periodId,
		StorageCenterId = center.Id,
		Code = center.Code,
		Name = center.Name,
		NormalizedName = center.NormalizedName,
		Status = center.Status,
		StatusReason = center.StatusReason,
		RegionId = center.RegionId,
		KeeperName = center.KeeperName,
		Phone = center.Phone,
		PostalCode = center.PostalCode,
		Address = center.Address,
		TafsiliCode = center.TafsiliCode,
		TafsiliTitle = center.TafsiliTitle,
		TafsiliSecondTitle = center.TafsiliSecondTitle,
		TafsiliClassification = center.TafsiliClassification,
		TafsiliParentCode = center.TafsiliParentCode,
		TafsiliCurrency = center.TafsiliCurrency,
		CreatedAtUtc = center.CreatedAtUtc,
		CreatedByUserId = center.CreatedByUserId,
		UpdatedAtUtc = center.UpdatedAtUtc,
		UpdatedByUserId = center.UpdatedByUserId,
	};

	private static StorageCenterDockPeriodSettings FromIdentity(StorageCenterDock dock, Guid periodId) => new()
	{
		TenantId = dock.TenantId,
		CompanyId = dock.CompanyId,
		FiscalPeriodId = periodId,
		StorageCenterId = dock.CenterId,
		DockId = dock.Id,
		Name = dock.Name,
		IsActive = dock.IsActive,
		IsDefault = dock.IsDefault,
		Ordering = dock.Ordering,
	};

	private static StorageCenterPeriodSettings Copy(StorageCenterPeriodSettings source, Guid periodId) => new()
	{
		TenantId = source.TenantId,
		CompanyId = source.CompanyId,
		FiscalPeriodId = periodId,
		StorageCenterId = source.StorageCenterId,
		Code = source.Code,
		Name = source.Name,
		NormalizedName = source.NormalizedName,
		Status = source.Status,
		StatusReason = source.StatusReason,
		RegionId = source.RegionId,
		RegionTitle = source.RegionTitle,
		KeeperName = source.KeeperName,
		Phone = source.Phone,
		PostalCode = source.PostalCode,
		Address = source.Address,
		TafsiliCode = source.TafsiliCode,
		TafsiliTitle = source.TafsiliTitle,
		TafsiliSecondTitle = source.TafsiliSecondTitle,
		TafsiliClassification = source.TafsiliClassification,
		TafsiliParentCode = source.TafsiliParentCode,
		TafsiliCurrency = source.TafsiliCurrency,
		CreatedAtUtc = source.CreatedAtUtc,
		CreatedByUserId = source.CreatedByUserId,
		UpdatedAtUtc = source.UpdatedAtUtc,
		UpdatedByUserId = source.UpdatedByUserId,
	};

	private static StorageCenterDockPeriodSettings Copy(StorageCenterDockPeriodSettings source, Guid periodId) => new()
	{
		TenantId = source.TenantId,
		CompanyId = source.CompanyId,
		FiscalPeriodId = periodId,
		StorageCenterId = source.StorageCenterId,
		DockId = source.DockId,
		Name = source.Name,
		IsActive = source.IsActive,
		IsDefault = source.IsDefault,
		Ordering = source.Ordering,
		CreatedAtUtc = source.CreatedAtUtc,
		CreatedByUserId = source.CreatedByUserId,
		UpdatedAtUtc = source.UpdatedAtUtc,
		UpdatedByUserId = source.UpdatedByUserId,
	};

	/// <summary>The identity follows the latest open year, for the screens that are not period aware yet.</summary>
	private static void CopyToIdentity(StorageCenterPeriodSettings values, StorageCenter center)
	{
		center.Code = values.Code;
		center.Name = values.Name;
		center.NormalizedName = values.NormalizedName;
		center.Status = values.Status;
		center.StatusReason = values.StatusReason;
		center.RegionId = values.RegionId;
		center.KeeperName = values.KeeperName;
		center.Phone = values.Phone;
		center.PostalCode = values.PostalCode;
		center.Address = values.Address;
		center.TafsiliCode = values.TafsiliCode;
		center.TafsiliTitle = values.TafsiliTitle;
		center.TafsiliSecondTitle = values.TafsiliSecondTitle;
		center.TafsiliClassification = values.TafsiliClassification;
		center.TafsiliParentCode = values.TafsiliParentCode;
		center.TafsiliCurrency = values.TafsiliCurrency;
	}

	/// <summary>
	/// Called while the year is being closed and is still open: what it shows by reading another row becomes its own,
	/// so the closed year never changes again.
	/// </summary>
	internal static async Task SnapshotCentersAsync(
		Data.DatabaseContext database, Guid tenantId, Guid companyId, Guid periodId, Guid userId,
		CancellationToken cancellationToken)
	{
		var scope = new Scope(tenantId, companyId, periodId, userId, AllowsWrites: true);
		var centers = await Centers(database, scope).Include(x => x.Docks).ToListAsync(cancellationToken);
		var years = await CenterYears.LoadAsync(database, scope, trackedCenterId: null, cancellationToken);
		foreach (var center in centers)
		{
			years.Own(database, center, periodId);
		}

		// The rows must reach the database while the year is still open; the trigger refuses them afterwards.
		await database.SaveChangesAsync(cancellationToken);
	}

	private static IResult PeriodNotRecorded() =>
		Problem(StatusCodes.Status409Conflict, "storage_period_not_recorded",
			"اطلاعات تاریخی این دوره ثبت نشده است.");

	private static IResult UsedInOtherPeriods() =>
		Problem(StatusCodes.Status409Conflict, "storage_center_in_other_period",
			"مرکز در سال مالی دیگری هم ثبت است و حذف نمی‌شود؛ می‌توانید آن را غیرفعال کنید.");
}
