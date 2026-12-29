using Domain;
using Infrastructure.FiscalPeriods;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>What the database itself guarantees for the yearly settings of storage centers.</summary>
[Collection(TradeHttp.CollectionName)]
public sealed class StorageCenterPeriodGuardSqlServerTests : IClassFixture<FaranouApplicationFactory>
{
	private readonly FaranouApplicationFactory factory;

	public StorageCenterPeriodGuardSqlServerTests(FaranouApplicationFactory factory) => this.factory = factory;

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

	[Fact]
	public async Task ACodeIsUniqueInsideOneYearOnly()
	{
		var setup = await SeedAsync();
		var next = await AddPeriodAsync(setup, 2040, FiscalPeriodStatus.Open);
		var (other, _) = await AddCenterAsync(setup.TenantId, setup.CompanyId, "02");

		await SaveAsync(Center(setup, setup.PeriodId, setup.CenterId, "01"));
		await SaveAsync(Center(setup, next, setup.CenterId, "01"));
		await RefusedAsync(2601, () => SaveAsync(Center(setup, setup.PeriodId, other, "01")));

		var removed = Center(setup, setup.PeriodId, other, "01");
		removed.IsRemoved = true;
		await SaveAsync(removed);
	}

	[Fact]
	public async Task RowsOfAClosedYearCannotBeAddedChangedOrDeleted()
	{
		var setup = await SeedAsync();
		await SaveAsync(Center(setup, setup.PeriodId, setup.CenterId, "01"));
		await SaveAsync(Dock(setup, setup.PeriodId, setup.CenterId, setup.DockId));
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
		var (other, _) = await AddCenterAsync(setup.TenantId, setup.CompanyId, "02");

		await RefusedAsync(51410, () => SaveAsync(Center(setup, setup.PeriodId, other, "02")));
		await RefusedAsync(51410, () => InDatabaseAsync(database =>
			database.StorageCenterPeriodSettings.Where(x => x.FiscalPeriodId == setup.PeriodId)
				.ExecuteUpdateAsync(x => x.SetProperty(row => row.Name, "دیگر"), Token)));
		await RefusedAsync(51410, () => InDatabaseAsync(database =>
			database.StorageCenterDockPeriodSettings.Where(x => x.FiscalPeriodId == setup.PeriodId).ExecuteDeleteAsync(Token)));
	}

	[Fact]
	public async Task ARowCannotMoveToAnotherYear()
	{
		var setup = await SeedAsync();
		var next = await AddPeriodAsync(setup, 2040, FiscalPeriodStatus.Open);
		await SaveAsync(Center(setup, setup.PeriodId, setup.CenterId, "01"));

		await RefusedAsync(51414, () => InDatabaseAsync(database =>
			database.StorageCenterPeriodSettings.Where(x => x.FiscalPeriodId == setup.PeriodId)
				.ExecuteUpdateAsync(x => x.SetProperty(row => row.FiscalPeriodId, next), Token)));
		// Changing the key in the same statement must not slip past the guard.
		await RefusedAsync(51414, () => InDatabaseAsync(database => database.Database.ExecuteSqlAsync(
			$"UPDATE [StorageCenterPeriodSettings] SET [Id] = NEWID(), [FiscalPeriodId] = {next} WHERE [FiscalPeriodId] = {setup.PeriodId}", Token)));
	}

	[Fact]
	public async Task RowsStayInsideTheirOwner()
	{
		var setup = await SeedAsync();
		var second = await SeedAsync();
		var (otherCenter, otherDock) = await AddCenterAsync(setup.TenantId, setup.CompanyId, "02");
		await SaveAsync(Center(setup, setup.PeriodId, setup.CenterId, "01"));
		await SaveAsync(Center(setup, setup.PeriodId, otherCenter, "02"));

		// A center of another company, and a year of another company: refused by the composite foreign keys.
		await RefusedAsync(547, () => SaveAsync(Center(setup, setup.PeriodId, second.CenterId, "03")));
		await RefusedAsync(547, () => SaveAsync(Center(setup, second.PeriodId, setup.CenterId, "04")));
		// A dock of another center.
		await RefusedAsync(51415, () => SaveAsync(Dock(setup, setup.PeriodId, setup.CenterId, otherDock)));
		// A tenant that does not own the center.
		var foreignTenant = new Tenant { Name = "دیگر" };
		await SaveAsync(foreignTenant);
		var wrong = Center(setup, await AddPeriodAsync(setup, 2040, FiscalPeriodStatus.Open), setup.CenterId, "01");
		wrong.TenantId = foreignTenant.Id;
		await RefusedAsync(51415, () => SaveAsync(wrong));
	}
}
