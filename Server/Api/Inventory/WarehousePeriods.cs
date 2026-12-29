using Domain;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>
/// What a warehouse is in one fiscal year (D-178): its period row, its center of that year, its items and the docks
/// serving it. The warehouse row is the company-wide identity. Reading and writing follow the rules of the centers
/// (<c>CenterYears</c>).
/// </summary>
public static partial class StorageCenterEndpoints
{
	private sealed record WarehouseState(
		WarehousePeriodSettings Values,
		WarehouseCenterPeriodAssignment? Assignment,
		List<WarehouseItemPeriodSettings> Items,
		List<StorageCenterDockWarehousePeriodLink> Links,
		bool Own)
	{
		public Guid? CenterId => Assignment?.StorageCenterId;
	}

	private sealed record ItemValues(Guid ProductId, string Location, decimal? MinQuantity, decimal? MaxQuantity);

	private sealed class WarehouseYears
	{
		private readonly Dictionary<Guid, DateOnly> starts;
		private readonly List<Guid> openPeriods;
		private readonly List<WarehousePeriodSettings> rows;
		private readonly List<WarehouseCenterPeriodAssignment> assignments;
		private readonly List<WarehouseItemPeriodSettings> items;
		private readonly List<StorageCenterDockWarehousePeriodLink> links;

		// Read only for warehouses without any period row, which still show their identity.
		private readonly ILookup<Guid, WarehouseItem> identityItems;
		private readonly ILookup<Guid, Guid> identityDocks;

		private WarehouseYears(
			Dictionary<Guid, DateOnly> starts, List<Guid> openPeriods, List<WarehousePeriodSettings> rows,
			List<WarehouseCenterPeriodAssignment> assignments, List<WarehouseItemPeriodSettings> items,
			List<StorageCenterDockWarehousePeriodLink> links, ILookup<Guid, WarehouseItem> identityItems,
			ILookup<Guid, Guid> identityDocks)
		{
			this.starts = starts;
			this.openPeriods = openPeriods;
			this.rows = rows;
			this.assignments = assignments;
			this.items = items;
			this.links = links;
			this.identityItems = identityItems;
			this.identityDocks = identityDocks;
		}

		/// <summary>
		/// <paramref name="itemsOf"/> limits the item rows to these warehouses (null: all of them), as a company can
		/// hold many. A write needs tracked rows and the items of every warehouse it may copy.
		/// </summary>
		public static async Task<WarehouseYears> LoadAsync(
			Data.DatabaseContext database, Scope scope, bool tracked, IReadOnlyCollection<Guid>? itemsOf,
			CancellationToken cancellationToken)
		{
			var periods = await database.FiscalPeriods.AsNoTracking()
				.Where(x => x.CompanyId == scope.CompanyId)
				.OrderBy(x => x.StartDate).ThenBy(x => x.EndDate).ThenBy(x => x.Id)
				.Select(x => new { x.Id, x.StartDate, x.Status })
				.ToListAsync(cancellationToken);
			var settings = database.WarehousePeriodSettings
				.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);
			var centers = database.WarehouseCenterPeriodAssignments
				.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);
			var members = database.WarehouseItemPeriodSettings
				.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);
			var docks = database.StorageCenterDockWarehousePeriodLinks
				.Where(x => x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId);
			if (itemsOf is not null)
			{
				members = members.Where(x => itemsOf.Contains(x.WarehouseId));
			}

			if (!tracked)
			{
				settings = settings.AsNoTracking();
				centers = centers.AsNoTracking();
				members = members.AsNoTracking();
				docks = docks.AsNoTracking();
			}

			var rows = await settings.ToListAsync(cancellationToken);
			var recorded = database.WarehousePeriodSettings.Where(x => x.CompanyId == scope.CompanyId);
			var unrecordedItems = WarehouseItems(database, scope).AsNoTracking()
				.Where(x => !recorded.Any(row => row.WarehouseId == x.WarehouseId));
			if (itemsOf is not null)
			{
				unrecordedItems = unrecordedItems.Where(x => itemsOf.Contains(x.WarehouseId));
			}

			var unrecordedDocks = await database.StorageCenterDockWarehouses.AsNoTracking()
				.Where(x => x.CompanyId == scope.CompanyId && !recorded.Any(row => row.WarehouseId == x.WarehouseId))
				.ToListAsync(cancellationToken);
			return new WarehouseYears(
				periods.ToDictionary(x => x.Id, x => x.StartDate),
				periods.Where(x => x.Status == FiscalPeriodStatus.Open).Select(x => x.Id).ToList(),
				rows,
				await centers.ToListAsync(cancellationToken),
				await members.ToListAsync(cancellationToken),
				await docks.ToListAsync(cancellationToken),
				(await unrecordedItems.ToListAsync(cancellationToken)).ToLookup(x => x.WarehouseId),
				unrecordedDocks.ToLookup(x => x.WarehouseId, x => x.DockId));
		}

		public bool IsLatestOpen(Guid periodId) => openPeriods.Count > 0 && openPeriods[^1] == periodId;

		public List<Guid> LaterOpen(Guid periodId) => openPeriods.Where(x => starts[x] > starts[periodId]).ToList();

		/// <summary>Whether a year other than this one holds, or reads, values of the warehouse.</summary>
		public bool UsedByOtherPeriods(Guid warehouseId, Guid periodId) =>
			rows.Any(x => x.WarehouseId == warehouseId && x.FiscalPeriodId != periodId)
			|| LaterOpen(periodId).Any(later => rows.All(x => x.WarehouseId != warehouseId || x.FiscalPeriodId != later));

		/// <summary>Whether any year has its own row; without one the warehouse shows its identity.</summary>
		public bool HasRows(Guid warehouseId) => rows.Any(x => x.WarehouseId == warehouseId);

		/// <summary>Null when the year has no recorded values for the warehouse.</summary>
		public WarehouseState? Resolve(Warehouse warehouse, Guid periodId)
		{
			var ofWarehouse = rows.Where(x => x.WarehouseId == warehouse.Id).ToList();
			if (ofWarehouse.Count == 0)
			{
				return new WarehouseState(
					FromIdentity(warehouse, periodId),
					warehouse.StorageCenterId is { } centerId ? Assignment(warehouse, periodId, centerId) : null,
					identityItems[warehouse.Id].Select(x => Item(warehouse, periodId, x.ProductId, x.Location, x.MinQuantity, x.MaxQuantity))
						.ToList(),
					warehouse.StorageCenterId is { } linkedTo
						? identityDocks[warehouse.Id].Select(x => Link(warehouse, periodId, linkedTo, x)).ToList()
						: [],
					Own: false);
			}

			var row = ofWarehouse.SingleOrDefault(x => x.FiscalPeriodId == periodId)
				?? ofWarehouse.Where(x => starts[x.FiscalPeriodId] < starts[periodId])
					.OrderByDescending(x => starts[x.FiscalPeriodId]).ThenByDescending(x => x.FiscalPeriodId)
					.FirstOrDefault();
			return row is null or { IsRemoved: true } ? null : StateOf(row, own: row.FiscalPeriodId == periodId);
		}

		/// <summary>The values of the first later year that records the warehouse. Null when none does.</summary>
		public WarehouseState? EarliestLater(Guid warehouseId, Guid periodId)
		{
			var row = rows.Where(x => x.WarehouseId == warehouseId && !x.IsRemoved && starts[x.FiscalPeriodId] > starts[periodId])
				.OrderBy(x => starts[x.FiscalPeriodId]).ThenBy(x => x.FiscalPeriodId)
				.FirstOrDefault();
			return row is null ? null : StateOf(row, own: false);
		}

		private WarehouseState StateOf(WarehousePeriodSettings row, bool own) => new(
			row,
			assignments.SingleOrDefault(x => x.WarehouseId == row.WarehouseId && x.FiscalPeriodId == row.FiscalPeriodId),
			items.Where(x => x.WarehouseId == row.WarehouseId && x.FiscalPeriodId == row.FiscalPeriodId).ToList(),
			links.Where(x => x.WarehouseId == row.WarehouseId && x.FiscalPeriodId == row.FiscalPeriodId).ToList(),
			own);

		/// <summary>The year's own tracked rows, created from what it reads now when it has none. Null when it has no values.</summary>
		public WarehouseState? Own(
			Data.DatabaseContext database, CenterYears centers, IReadOnlyDictionary<Guid, StorageCenter> identities,
			Warehouse warehouse, Guid periodId) =>
			Resolve(warehouse, periodId) is { } state ? Materialize(database, centers, identities, state, periodId) : null;

		/// <summary>Before a write: later open years keep what they show now, and the written year gets its rows.</summary>
		public WarehouseState? PrepareWrite(
			Data.DatabaseContext database, CenterYears centers, IReadOnlyDictionary<Guid, StorageCenter> identities,
			Warehouse warehouse, Guid periodId)
		{
			if (Resolve(warehouse, periodId) is not { } mine)
			{
				return null;
			}

			var later = LaterOpen(periodId).Select(x => (Period: x, State: Resolve(warehouse, x))).ToList();
			foreach (var (period, state) in later)
			{
				if (state is not null)
				{
					Materialize(database, centers, identities, state, period);
				}
			}

			return Materialize(database, centers, identities, mine, periodId);
		}

		/// <summary>The rows of a new warehouse in the year it is created in.</summary>
		public WarehouseState Create(Data.DatabaseContext database, Warehouse warehouse, Guid periodId)
		{
			var values = FromIdentity(warehouse, periodId);
			database.WarehousePeriodSettings.Add(values);
			rows.Add(values);
			return new WarehouseState(values, null, [], [], Own: true);
		}

		/// <summary>Starts a year from prepared values.</summary>
		public WarehouseState Add(Data.DatabaseContext database, WarehousePeriodSettings values)
		{
			database.WarehousePeriodSettings.Add(values);
			rows.Add(values);
			return new WarehouseState(values, null, [], [], Own: true);
		}

		/// <summary>Sets the center of an own year and the docks serving the warehouse there.</summary>
		public WarehouseState Assign(
			Data.DatabaseContext database, Warehouse warehouse, WarehouseState state, Guid? centerId,
			IReadOnlyCollection<Guid> dockIds)
		{
			var periodId = state.Values.FiscalPeriodId;
			var assignment = state.Assignment;
			var kept = state.Links.ToList();
			if (assignment?.StorageCenterId != centerId)
			{
				Drop(database.StorageCenterDockWarehousePeriodLinks, links, kept);
				kept.Clear();
				if (assignment is not null)
				{
					database.WarehouseCenterPeriodAssignments.Remove(assignment);
					assignments.Remove(assignment);
					assignment = null;
				}

				if (centerId is { } target)
				{
					assignment = Assignment(warehouse, periodId, target);
					database.WarehouseCenterPeriodAssignments.Add(assignment);
					assignments.Add(assignment);
				}
			}

			var gone = kept.Where(x => !dockIds.Contains(x.DockId)).ToList();
			Drop(database.StorageCenterDockWarehousePeriodLinks, links, gone);
			kept.RemoveAll(gone.Contains);
			if (centerId is { } of)
			{
				foreach (var dockId in dockIds.Where(id => kept.All(x => x.DockId != id)))
				{
					var link = Link(warehouse, periodId, of, dockId);
					database.StorageCenterDockWarehousePeriodLinks.Add(link);
					links.Add(link);
					kept.Add(link);
				}
			}

			return state with { Assignment = assignment, Links = kept };
		}

		/// <summary>Replaces the items of an own year.</summary>
		public WarehouseState SetItems(
			Data.DatabaseContext database, Warehouse warehouse, WarehouseState state, IReadOnlyCollection<ItemValues> wanted)
		{
			var kept = state.Items.ToList();
			var ids = wanted.Select(x => x.ProductId).ToHashSet();
			var gone = kept.Where(x => !ids.Contains(x.ProductId)).ToList();
			Drop(database.WarehouseItemPeriodSettings, items, gone);
			kept.RemoveAll(gone.Contains);
			var byProduct = kept.ToDictionary(x => x.ProductId);
			foreach (var input in wanted)
			{
				if (!byProduct.TryGetValue(input.ProductId, out var item))
				{
					item = Item(warehouse, state.Values.FiscalPeriodId, input.ProductId, string.Empty, null, null);
					database.WarehouseItemPeriodSettings.Add(item);
					items.Add(item);
					kept.Add(item);
				}

				item.Location = input.Location;
				item.MinQuantity = input.MinQuantity;
				item.MaxQuantity = input.MaxQuantity;
			}

			return state with { Items = kept };
		}

		/// <summary>Removes the rows of an own year; a year that only reads another one has nothing to remove.</summary>
		public void Remove(Data.DatabaseContext database, WarehouseState state)
		{
			if (!state.Own)
			{
				return;
			}

			Drop(database.StorageCenterDockWarehousePeriodLinks, links, state.Links);
			Drop(database.WarehouseItemPeriodSettings, items, state.Items);
			if (state.Assignment is { } assignment)
			{
				database.WarehouseCenterPeriodAssignments.Remove(assignment);
				assignments.Remove(assignment);
			}

			database.WarehousePeriodSettings.Remove(state.Values);
			rows.Remove(state.Values);
		}

		private static void Drop<T>(DbSet<T> set, List<T> cache, IReadOnlyCollection<T> gone)
			where T : class
		{
			foreach (var row in gone.ToList())
			{
				set.Remove(row);
				cache.Remove(row);
			}
		}

		private WarehouseState Materialize(
			Data.DatabaseContext database, CenterYears centers, IReadOnlyDictionary<Guid, StorageCenter> identities,
			WarehouseState state, Guid periodId)
		{
			if (state.Own)
			{
				return state;
			}

			var values = Copy(state.Values, periodId);
			database.WarehousePeriodSettings.Add(values);
			rows.Add(values);

			// The center and its docks need rows in this year before the warehouse can hang on them.
			WarehouseCenterPeriodAssignment? assignment = null;
			List<StorageCenterDockWarehousePeriodLink> docks = [];
			if (state.CenterId is { } centerId && identities.TryGetValue(centerId, out var center)
				&& centers.Own(database, center, periodId) is { } ofCenter)
			{
				assignment = new WarehouseCenterPeriodAssignment
				{
					TenantId = values.TenantId,
					CompanyId = values.CompanyId,
					FiscalPeriodId = periodId,
					WarehouseId = values.WarehouseId,
					StorageCenterId = centerId,
				};
				database.WarehouseCenterPeriodAssignments.Add(assignment);
				assignments.Add(assignment);
				docks = state.Links.Where(x => ofCenter.Docks.Any(dock => dock.DockId == x.DockId))
					.Select(x => new StorageCenterDockWarehousePeriodLink
					{
						TenantId = x.TenantId,
						CompanyId = x.CompanyId,
						FiscalPeriodId = periodId,
						WarehouseId = x.WarehouseId,
						StorageCenterId = centerId,
						DockId = x.DockId,
					}).ToList();
				database.StorageCenterDockWarehousePeriodLinks.AddRange(docks);
				links.AddRange(docks);
			}

			var copies = state.Items.Select(x => new WarehouseItemPeriodSettings
			{
				TenantId = x.TenantId,
				CompanyId = x.CompanyId,
				FiscalPeriodId = periodId,
				WarehouseId = x.WarehouseId,
				ProductId = x.ProductId,
				Location = x.Location,
				MinQuantity = x.MinQuantity,
				MaxQuantity = x.MaxQuantity,
			}).ToList();
			database.WarehouseItemPeriodSettings.AddRange(copies);
			items.AddRange(copies);
			return new WarehouseState(values, assignment, copies, docks, Own: true);
		}
	}

	private static WarehouseCenterPeriodAssignment Assignment(Warehouse warehouse, Guid periodId, Guid centerId) => new()
	{
		TenantId = warehouse.TenantId,
		CompanyId = warehouse.CompanyId,
		FiscalPeriodId = periodId,
		WarehouseId = warehouse.Id,
		StorageCenterId = centerId,
	};

	private static StorageCenterDockWarehousePeriodLink Link(Warehouse warehouse, Guid periodId, Guid centerId, Guid dockId) => new()
	{
		TenantId = warehouse.TenantId,
		CompanyId = warehouse.CompanyId,
		FiscalPeriodId = periodId,
		WarehouseId = warehouse.Id,
		StorageCenterId = centerId,
		DockId = dockId,
	};

	private static WarehouseItemPeriodSettings Item(
		Warehouse warehouse, Guid periodId, Guid productId, string location, decimal? min, decimal? max) => new()
		{
			TenantId = warehouse.TenantId,
			CompanyId = warehouse.CompanyId,
			FiscalPeriodId = periodId,
			WarehouseId = warehouse.Id,
			ProductId = productId,
			Location = location,
			MinQuantity = min,
			MaxQuantity = max,
		};

	private static WarehousePeriodSettings FromIdentity(Warehouse warehouse, Guid periodId) => new()
	{
		TenantId = warehouse.TenantId,
		CompanyId = warehouse.CompanyId,
		FiscalPeriodId = periodId,
		WarehouseId = warehouse.Id,
		Code = warehouse.Code,
		Name = warehouse.Name,
		NormalizedName = warehouse.NormalizedName,
		Status = warehouse.Status,
		StatusReason = warehouse.StatusReason,
		Type = warehouse.Type,
		CustomTypeId = warehouse.CustomTypeId,
		StockControl = warehouse.StockControl,
		NegativeStock = warehouse.NegativeStock,
		BlocksSales = warehouse.BlocksSales,
		TafsiliCode = warehouse.TafsiliCode,
		TafsiliTitle = warehouse.TafsiliTitle,
		CreatedAtUtc = warehouse.CreatedAtUtc,
		CreatedByUserId = warehouse.CreatedByUserId,
		UpdatedAtUtc = warehouse.UpdatedAtUtc,
		UpdatedByUserId = warehouse.UpdatedByUserId,
	};

	private static WarehousePeriodSettings Copy(WarehousePeriodSettings source, Guid periodId) => new()
	{
		TenantId = source.TenantId,
		CompanyId = source.CompanyId,
		FiscalPeriodId = periodId,
		WarehouseId = source.WarehouseId,
		Code = source.Code,
		Name = source.Name,
		NormalizedName = source.NormalizedName,
		Status = source.Status,
		StatusReason = source.StatusReason,
		Type = source.Type,
		CustomTypeId = source.CustomTypeId,
		CustomTypeTitle = source.CustomTypeTitle,
		StockControl = source.StockControl,
		NegativeStock = source.NegativeStock,
		BlocksSales = source.BlocksSales,
		TafsiliCode = source.TafsiliCode,
		TafsiliTitle = source.TafsiliTitle,
		CreatedAtUtc = source.CreatedAtUtc,
		CreatedByUserId = source.CreatedByUserId,
		UpdatedAtUtc = source.UpdatedAtUtc,
		UpdatedByUserId = source.UpdatedByUserId,
	};

	/// <summary>
	/// The identity follows the latest open year: its values, center, items and dock links, for whatever is not period
	/// aware yet and for the company-wide unique code and title.
	/// </summary>
	private static async Task SyncIdentityAsync(
		Data.DatabaseContext database, Warehouse warehouse, WarehouseState state, CancellationToken cancellationToken)
	{
		var values = state.Values;
		warehouse.Code = values.Code;
		warehouse.Name = values.Name;
		warehouse.NormalizedName = values.NormalizedName;
		warehouse.Status = values.Status;
		warehouse.StatusReason = values.StatusReason;
		warehouse.Type = values.Type;
		warehouse.CustomTypeId = values.CustomTypeId;
		warehouse.StockControl = values.StockControl;
		warehouse.NegativeStock = values.NegativeStock;
		warehouse.BlocksSales = values.BlocksSales;
		warehouse.TafsiliCode = values.TafsiliCode;
		warehouse.TafsiliTitle = values.TafsiliTitle;
		warehouse.StorageCenterId = state.CenterId;

		var stored = await database.WarehouseItems
			.Where(x => x.CompanyId == warehouse.CompanyId && x.WarehouseId == warehouse.Id)
			.ToListAsync(cancellationToken);
		var byProduct = stored.ToDictionary(x => x.ProductId);
		database.WarehouseItems.RemoveRange(stored.Where(x => state.Items.All(item => item.ProductId != x.ProductId)));
		foreach (var item in state.Items)
		{
			if (!byProduct.TryGetValue(item.ProductId, out var row))
			{
				row = new WarehouseItem
				{
					TenantId = warehouse.TenantId,
					CompanyId = warehouse.CompanyId,
					WarehouseId = warehouse.Id,
					ProductId = item.ProductId,
				};
				database.WarehouseItems.Add(row);
			}

			row.Location = item.Location;
			row.MinQuantity = item.MinQuantity;
			row.MaxQuantity = item.MaxQuantity;
		}

		var pairs = await database.StorageCenterDockWarehouses
			.Where(x => x.CompanyId == warehouse.CompanyId && x.WarehouseId == warehouse.Id)
			.ToListAsync(cancellationToken);
		database.StorageCenterDockWarehouses.RemoveRange(pairs.Where(x => state.Links.All(link => link.DockId != x.DockId)));
		foreach (var link in state.Links.Where(link => pairs.All(x => x.DockId != link.DockId)))
		{
			database.StorageCenterDockWarehouses.Add(new StorageCenterDockWarehouse
			{
				TenantId = warehouse.TenantId,
				CompanyId = warehouse.CompanyId,
				DockId = link.DockId,
				WarehouseId = warehouse.Id,
			});
		}
	}

	private sealed record LinkedWarehouse(Guid Id, string Code, List<Guid> DockIds);

	/// <summary>The warehouses of a center in the selected year, in code order, with the docks serving each.</summary>
	private static async Task<(List<LinkedWarehouse> Linked, WarehouseYears Years)> WarehousesOfCenterAsync(
		Data.DatabaseContext database, Scope scope, Guid centerId, CancellationToken cancellationToken)
	{
		var warehouses = await Warehouses(database, scope).AsNoTracking().ToListAsync(cancellationToken);
		var years = await WarehouseYears.LoadAsync(database, scope, tracked: false, itemsOf: [], cancellationToken);
		var linked = warehouses.Select(x => (x.Id, State: years.Resolve(x, scope.PeriodId)))
			.Where(x => x.State?.CenterId == centerId)
			.Select(x => new LinkedWarehouse(x.Id, x.State!.Values.Code, x.State.Links.Select(link => link.DockId).ToList()))
			.OrderBy(x => x.Code, StringComparer.Ordinal)
			.ToList();
		return (linked, years);
	}

	/// <summary>Every center of the company with its docks, as identities for copying a year.</summary>
	private static async Task<Dictionary<Guid, StorageCenter>> CenterIdentitiesAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken) =>
		await Centers(database, scope).AsNoTracking().Include(x => x.Docks).ToDictionaryAsync(x => x.Id, cancellationToken);

	/// <summary>
	/// Called while the year is being closed or created: what it shows by reading another row becomes its own, so a
	/// closed year never changes again. The centers are written first.
	/// </summary>
	internal static async Task SnapshotWarehousesAsync(
		Data.DatabaseContext database, Guid tenantId, Guid companyId, Guid periodId, Guid userId,
		CancellationToken cancellationToken)
	{
		var scope = new Scope(tenantId, companyId, periodId, userId, AllowsWrites: true);
		var warehouses = await Warehouses(database, scope).AsNoTracking().ToListAsync(cancellationToken);
		var identities = await CenterIdentitiesAsync(database, scope, cancellationToken);
		var centers = await CenterYears.LoadAsync(database, scope, trackedCenterId: null, cancellationToken, trackAll: true);
		var years = await WarehouseYears.LoadAsync(database, scope, tracked: true, itemsOf: null, cancellationToken);
		var types = await WarehouseTypes(database, scope).AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);
		foreach (var warehouse in warehouses)
		{
			if (years.Own(database, centers, identities, warehouse, periodId) is { Values: { CustomTypeId: { } type } values }
				&& values.CustomTypeTitle.Length == 0)
			{
				values.CustomTypeTitle = types.GetValueOrDefault(type, string.Empty);
			}
		}

		// The rows must reach the database while the year is still open; the trigger refuses them afterwards.
		await database.SaveChangesAsync(cancellationToken);
	}
}
