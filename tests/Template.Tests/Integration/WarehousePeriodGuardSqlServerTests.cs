using Domain;
using Infrastructure.FiscalPeriods;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>What the database itself guarantees for the yearly settings of warehouses.</summary>
[Collection(TradeHttp.CollectionName)]
public sealed class WarehousePeriodGuardSqlServerTests : IClassFixture<FaranouApplicationFactory>
{
	private readonly FaranouApplicationFactory factory;

	public WarehousePeriodGuardSqlServerTests(FaranouApplicationFactory factory) => this.factory = factory;

	private static CancellationToken Token => TestContext.Current.CancellationToken;

	private sealed record Setup(Guid TenantId, Guid CompanyId, Guid PeriodId, Guid CenterId, Guid DockId);

	private static void RequireSqlServer()
	{
		if (!IntegrationDatabase.UsesSqlServer
			&& Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
		{
			throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");
		}

		Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
	}

	private async Task<TResult> InDatabaseAsync<TResult>(Func<Data.DatabaseContext, Task<TResult>> action)
	{
		using var scope = factory.Services.CreateScope();
		return await action(scope.ServiceProvider.GetRequiredService<Data.DatabaseContext>());
	}

	private Task<int> SaveAsync(params object[] rows) => InDatabaseAsync(database =>
	{
		database.AddRange(rows);
		return database.SaveChangesAsync(Token);
	});

	private async Task<(Guid CenterId, Guid DockId)> AddCenterAsync(Guid tenantId, Guid companyId, string code)
	{
		var center = new StorageCenter { TenantId = tenantId, CompanyId = companyId, Code = code, Name = code, NormalizedName = code };
		var dock = new StorageCenterDock { TenantId = tenantId, CompanyId = companyId, CenterId = center.Id, Name = "بارانداز " + code };
		await SaveAsync(center, dock);
		return (center.Id, dock.Id);
	}

	private async Task<Setup> SeedAsync()
	{
		RequireSqlServer();
		var (_, company, periodId) = await TradeHttp.SeedAsync(factory, FiscalPeriodStatus.Open, []);
		var (centerId, dockId) = await AddCenterAsync(TradeHttp.DeploymentTenantId, company.Id, "01");
		return new Setup(TradeHttp.DeploymentTenantId, company.Id, periodId, centerId, dockId);
	}

	private async Task<Guid> AddPeriodAsync(Setup setup, int year, FiscalPeriodStatus status)
	{
		var period = new FiscalPeriod
		{
			TenantId = setup.TenantId,
			CompanyId = setup.CompanyId,
			Title = $"سال {year}",
			StartDate = new DateOnly(year, 1, 1),
			EndDate = new DateOnly(year, 12, 31),
			Status = status,
		};
		await SaveAsync(period);
		return period.Id;
	}

	private static StorageCenterPeriodSettings Center(Setup setup, Guid periodId, Guid centerId, string code, string? name = null) => new()
	{
		TenantId = setup.TenantId,
		CompanyId = setup.CompanyId,
		FiscalPeriodId = periodId,
		StorageCenterId = centerId,
		Code = code,
		Name = name ?? "مرکز " + centerId,
		NormalizedName = name ?? "مرکز " + centerId,
	};

	private static StorageCenterDockPeriodSettings Dock(Setup setup, Guid periodId, Guid centerId, Guid dockId) => new()
	{
		TenantId = setup.TenantId,
		CompanyId = setup.CompanyId,
		FiscalPeriodId = periodId,
		StorageCenterId = centerId,
		DockId = dockId,
		Name = "بارانداز",
	};

	private static async Task RefusedAsync(int number, Func<Task> action)
	{
		var failure = await Assert.ThrowsAnyAsync<Exception>(action);
		var sql = Assert.IsType<SqlException>(failure.GetBaseException());
		Assert.Equal(number, sql.Number);
	}

	private async Task<Guid> AddWarehouseAsync(Setup setup, string code)
	{
		var warehouse = new Warehouse { TenantId = setup.TenantId, CompanyId = setup.CompanyId, Code = code, Name = code, NormalizedName = code };
		await SaveAsync(warehouse);
		return warehouse.Id;
	}

	private static WarehousePeriodSettings Settings(Setup setup, Guid periodId, Guid warehouseId, string code) => new()
	{
		TenantId = setup.TenantId,
		CompanyId = setup.CompanyId,
		FiscalPeriodId = periodId,
		WarehouseId = warehouseId,
		Code = code,
		Name = "انبار " + warehouseId,
		NormalizedName = "انبار " + warehouseId,
	};

	private static WarehouseCenterPeriodAssignment Assignment(Setup setup, Guid warehouseId) => new()
	{
		TenantId = setup.TenantId,
		CompanyId = setup.CompanyId,
		FiscalPeriodId = setup.PeriodId,
		WarehouseId = warehouseId,
		StorageCenterId = setup.CenterId,
	};

	private static StorageCenterDockWarehousePeriodLink Link(Setup setup, Guid warehouseId, Guid dockId) => new()
	{
		TenantId = setup.TenantId,
		CompanyId = setup.CompanyId,
		FiscalPeriodId = setup.PeriodId,
		WarehouseId = warehouseId,
		StorageCenterId = setup.CenterId,
		DockId = dockId,
	};

	private static WarehouseItemPeriodSettings Item(Setup setup, Guid warehouseId) => new()
	{
		TenantId = setup.TenantId,
		CompanyId = setup.CompanyId,
		FiscalPeriodId = setup.PeriodId,
		WarehouseId = warehouseId,
		ProductId = Guid.NewGuid(),
	};

	[Fact]
	public async Task ARowOfAYearNeedsTheRowsItHangsOnInThatYear()
	{
		var setup = await SeedAsync();
		var warehouse = await AddWarehouseAsync(setup, "01");

		// No warehouse row, then no center row in the year: refused by the foreign keys.
		await RefusedAsync(547, () => SaveAsync(Item(setup, warehouse)));
		await SaveAsync(Settings(setup, setup.PeriodId, warehouse, "01"));
		await RefusedAsync(547, () => SaveAsync(Assignment(setup, warehouse)));
		await SaveAsync(Center(setup, setup.PeriodId, setup.CenterId, "01"));
		await RefusedAsync(547, () => SaveAsync(Link(setup, warehouse, setup.DockId)));
		await SaveAsync(Assignment(setup, warehouse));
		// A dock that has no row in this year.
		await RefusedAsync(547, () => SaveAsync(Link(setup, warehouse, setup.DockId)));
		await SaveAsync(Dock(setup, setup.PeriodId, setup.CenterId, setup.DockId));
		await SaveAsync(Link(setup, warehouse, setup.DockId), Item(setup, warehouse));
	}

	[Fact]
	public async Task RowsOfAClosedYearCannotBeAddedChangedOrDeleted()
	{
		var setup = await SeedAsync();
		var warehouse = await AddWarehouseAsync(setup, "01");
		var other = await AddWarehouseAsync(setup, "02");
		await SaveAsync(Center(setup, setup.PeriodId, setup.CenterId, "01"), Dock(setup, setup.PeriodId, setup.CenterId, setup.DockId));
		await SaveAsync(Settings(setup, setup.PeriodId, warehouse, "01"));
		await SaveAsync(Assignment(setup, warehouse));
		await SaveAsync(Link(setup, warehouse, setup.DockId), Item(setup, warehouse));
		await InDatabaseAsync(async database =>
		{
			await using var transaction = await database.Database.BeginTransactionAsync(Token);
			await FiscalPeriodLock.LockPeriodsAsync(database, [setup.PeriodId], Token);
			var period = await database.FiscalPeriods.SingleAsync(x => x.Id == setup.PeriodId, Token);
			period.Status = FiscalPeriodStatus.Closed;
			await database.SaveChangesAsync(Token);
			await transaction.CommitAsync(Token);
			return 0;
		});

		await RefusedAsync(51410, () => SaveAsync(Settings(setup, setup.PeriodId, other, "02")));
		await RefusedAsync(51410, () => InDatabaseAsync(database =>
			database.WarehousePeriodSettings.Where(x => x.FiscalPeriodId == setup.PeriodId)
				.ExecuteUpdateAsync(x => x.SetProperty(row => row.Name, "دیگر"), Token)));
		await RefusedAsync(51410, () => InDatabaseAsync(database =>
			database.StorageCenterDockWarehousePeriodLinks.Where(x => x.FiscalPeriodId == setup.PeriodId).ExecuteDeleteAsync(Token)));
		await RefusedAsync(51410, () => InDatabaseAsync(database =>
			database.WarehouseItemPeriodSettings.Where(x => x.FiscalPeriodId == setup.PeriodId).ExecuteDeleteAsync(Token)));
		await RefusedAsync(51410, () => InDatabaseAsync(database =>
			database.WarehouseCenterPeriodAssignments.Where(x => x.FiscalPeriodId == setup.PeriodId)
				.ExecuteUpdateAsync(x => x.SetProperty(row => row.Ordering, 1), Token)));
	}

	[Fact]
	public async Task ARowCannotChangeItsKey()
	{
		var setup = await SeedAsync();
		var warehouse = await AddWarehouseAsync(setup, "01");
		await SaveAsync(Center(setup, setup.PeriodId, setup.CenterId, "01"));
		await SaveAsync(Settings(setup, setup.PeriodId, warehouse, "01"));
		await SaveAsync(Assignment(setup, warehouse));
		await SaveAsync(Dock(setup, setup.PeriodId, setup.CenterId, setup.DockId));
		await SaveAsync(Link(setup, warehouse, setup.DockId), Item(setup, warehouse));

		// With a new key the old and new rows no longer match each other, so the year check alone would miss a move.
		foreach (var table in new[] { "WarehousePeriodSettings", "WarehouseCenterPeriodAssignments", "WarehouseItemPeriodSettings", "StorageCenterDockWarehousePeriodLinks" })
		{
			var update = "UPDATE [" + table + "] SET [Id] = NEWID()";
			await RefusedAsync(51414, () => InDatabaseAsync(database => database.Database.ExecuteSqlRawAsync(update, Token)));
		}
	}

	[Fact]
	public async Task RowsStayInsideTheirOwner()
	{
		var setup = await SeedAsync();
		var second = await SeedAsync();
		var warehouse = await AddWarehouseAsync(setup, "01");
		var foreign = await AddWarehouseAsync(second, "01");
		var type = new InventoryWarehouseType { TenantId = second.TenantId, CompanyId = second.CompanyId, Name = "x", NormalizedName = "x" };
		await SaveAsync(type);

		await RefusedAsync(51415, () => SaveAsync(Settings(setup, setup.PeriodId, foreign, "02")));
		var wrongType = Settings(setup, setup.PeriodId, warehouse, "01");
		wrongType.CustomTypeId = type.Id;
		await RefusedAsync(51415, () => SaveAsync(wrongType));
		// A year of another company: refused by the composite foreign key.
		await RefusedAsync(547, () => SaveAsync(Settings(setup, second.PeriodId, warehouse, "01")));
	}
}
