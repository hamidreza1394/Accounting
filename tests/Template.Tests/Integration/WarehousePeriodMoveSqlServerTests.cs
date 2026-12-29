using Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>The move of current warehouse values into the open fiscal year, on a database of its own.</summary>
public sealed class WarehousePeriodMoveSqlServerTests
{
    private const string PreviousMigration = "20261228060313_ReuseRemovedUnitCodes";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // The center has its latest year already; only the linked dock is recorded earlier.
    public async Task ACenterRecordedOnlyInAnEarlierYearKeepsItsWarehouseInTheLatestOne(bool centerInLatest)
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var builder = new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString)
        {
            InitialCatalog = "FaranoTests_WarehouseCarry_" + Guid.NewGuid().ToString("N")[..12],
        };
        var options = new DbContextOptionsBuilder<Data.DatabaseContext>()
            .UseSqlServer(builder.ConnectionString, sql => sql.MigrationsAssembly(typeof(Data.DatabaseContext).Assembly.FullName))
            .Options;
        await using var database = new Data.DatabaseContext(options);
        try
        {
            // The center years exist already; the center was then created in the earlier of two open years.
            await database.GetService<IMigrator>().MigrateAsync("20261229041926_AddStorageCenterPeriodSettings", Token);
            var tenant = new Domain.Tenant { Name = TestData.Unique("tenant-"), CustomerReference = TestData.Unique("ref-") };
            database.Tenants.Add(tenant);
            var company = await TestData.AddCompanyAsync(database, TestData.Unique("carry-"));
            FiscalPeriod Year(int year) => new()
            {
                TenantId = tenant.Id,
                CompanyId = company.Id,
                Title = $"سال {year}",
                StartDate = new DateOnly(year, 1, 1),
                EndDate = new DateOnly(year, 12, 31),
                Status = FiscalPeriodStatus.Open,
            };
            var older = Year(2024);
            var latest = Year(2025);
            var center = new StorageCenter { TenantId = tenant.Id, CompanyId = company.Id, Code = "01", Name = "مرکز", NormalizedName = "مرکز" };
            var dock = new StorageCenterDock { TenantId = tenant.Id, CompanyId = company.Id, CenterId = center.Id, Name = "جایگاه" };
            var warehouse = new Warehouse
            {
                TenantId = tenant.Id, CompanyId = company.Id, Code = "01", Name = "انبار", NormalizedName = "انبار",
                StorageCenterId = center.Id,
            };
            database.AddRange(older, latest, center, dock, warehouse);
            database.Add(new StorageCenterDockWarehouse
            {
                TenantId = tenant.Id, CompanyId = company.Id, DockId = dock.Id, WarehouseId = warehouse.Id,
            });
            database.Add(new StorageCenterPeriodSettings
            {
                TenantId = tenant.Id, CompanyId = company.Id, FiscalPeriodId = older.Id, StorageCenterId = center.Id,
                Code = "01", Name = "مرکز", NormalizedName = "مرکز",
            });
            database.Add(new StorageCenterDockPeriodSettings
            {
                TenantId = tenant.Id, CompanyId = company.Id, FiscalPeriodId = older.Id, StorageCenterId = center.Id,
                DockId = dock.Id, Name = "جایگاه",
            });
            if (centerInLatest)
            {
                database.Add(new StorageCenterPeriodSettings
                {
                    TenantId = tenant.Id, CompanyId = company.Id, FiscalPeriodId = latest.Id, StorageCenterId = center.Id,
                    Code = "01", Name = "مرکز", NormalizedName = "مرکز",
                });
            }

            await database.SaveChangesAsync(Token);

            await database.Database.MigrateAsync(Token);

            var assignment = await database.WarehouseCenterPeriodAssignments.AsNoTracking().SingleAsync(Token);
            Assert.Equal((latest.Id, center.Id), (assignment.FiscalPeriodId, assignment.StorageCenterId));
            var link = await database.StorageCenterDockWarehousePeriodLinks.AsNoTracking().SingleAsync(Token);
            Assert.Equal((latest.Id, dock.Id), (link.FiscalPeriodId, link.DockId));
            Assert.Equal(2, await database.StorageCenterPeriodSettings.CountAsync(Token));
        }
        finally
        {
            await database.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task MovesWarehousesItemsAndLinksIntoTheLatestOpenYearOnce()
    {
        if (!IntegrationDatabase.UsesSqlServer
            && Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
        {
            throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");
        }

        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var builder = new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString)
        {
            InitialCatalog = "FaranoTests_WarehouseMove_" + Guid.NewGuid().ToString("N")[..12],
        };
        var options = new DbContextOptionsBuilder<Data.DatabaseContext>()
            .UseSqlServer(builder.ConnectionString, sql => sql.MigrationsAssembly(typeof(Data.DatabaseContext).Assembly.FullName))
            .Options;
        await using var database = new Data.DatabaseContext(options);
        try
        {
            await database.GetService<IMigrator>().MigrateAsync(PreviousMigration, Token);
            var tenant = new Domain.Tenant { Name = TestData.Unique("tenant-"), CustomerReference = TestData.Unique("ref-") };
            database.Tenants.Add(tenant);
            var withOpen = await TestData.AddCompanyAsync(database, TestData.Unique("open-"));
            var withoutOpen = await TestData.AddCompanyAsync(database, TestData.Unique("closed-"));

            FiscalPeriod Year(Guid companyId, int year, FiscalPeriodStatus status) => new()
            {
                TenantId = tenant.Id,
                CompanyId = companyId,
                Title = $"سال {year}",
                StartDate = new DateOnly(year, 1, 1),
                EndDate = new DateOnly(year, 12, 31),
                Status = status,
            };
            var older = Year(withOpen.Id, 2024, FiscalPeriodStatus.Open);
            var latest = Year(withOpen.Id, 2025, FiscalPeriodStatus.Open);
            database.FiscalPeriods.AddRange(older, latest, Year(withOpen.Id, 2023, FiscalPeriodStatus.Closed),
                Year(withoutOpen.Id, 2024, FiscalPeriodStatus.Closed));
            var type = new InventoryWarehouseType { TenantId = tenant.Id, CompanyId = withOpen.Id, Name = "سردخانه", NormalizedName = "سردخانه" };
            database.InventoryWarehouseTypes.Add(type);
            var center = new StorageCenter { TenantId = tenant.Id, CompanyId = withOpen.Id, Code = "01", Name = "مرکز", NormalizedName = "مرکز" };
            var dock = new StorageCenterDock { TenantId = tenant.Id, CompanyId = withOpen.Id, CenterId = center.Id, Name = "جایگاه" };
            database.StorageCenters.Add(center);
            database.StorageCenterDocks.Add(dock);

            Warehouse Stored(Guid companyId, string code) => new()
            {
                TenantId = tenant.Id,
                CompanyId = companyId,
                Code = code,
                Name = "انبار " + code,
                NormalizedName = "انبار " + code,
                Status = WarehouseStatus.Inactive,
                StatusReason = "تعمیر",
                TafsiliCode = "88",
                BlocksSales = true,
            };
            var warehouse = Stored(withOpen.Id, "01");
            warehouse.StorageCenterId = center.Id;
            warehouse.CustomTypeId = type.Id;
            var left = Stored(withoutOpen.Id, "01");
            database.Warehouses.AddRange(warehouse, left);
            var product = Guid.NewGuid();
            database.WarehouseItems.Add(new WarehouseItem
            {
                TenantId = tenant.Id, CompanyId = withOpen.Id, WarehouseId = warehouse.Id, ProductId = product,
                Location = "A-1", MinQuantity = 2, MaxQuantity = 9,
            });
            database.StorageCenterDockWarehouses.Add(new StorageCenterDockWarehouse
            {
                TenantId = tenant.Id, CompanyId = withOpen.Id, DockId = dock.Id, WarehouseId = warehouse.Id,
            });
            await database.SaveChangesAsync(Token);

            await database.Database.MigrateAsync(Token);

            var moved = await database.WarehousePeriodSettings.AsNoTracking().SingleAsync(Token);
            Assert.Equal((warehouse.Id, latest.Id, withOpen.Id, tenant.Id),
                (moved.WarehouseId, moved.FiscalPeriodId, moved.CompanyId, moved.TenantId));
            Assert.Equal(("01", "انبار 01", WarehouseStatus.Inactive, "تعمیر", "سردخانه", "88", true),
                (moved.Code, moved.Name, moved.Status, moved.StatusReason, moved.CustomTypeTitle, moved.TafsiliCode, moved.BlocksSales));
            var assignment = await database.WarehouseCenterPeriodAssignments.AsNoTracking().SingleAsync(Token);
            Assert.Equal((latest.Id, warehouse.Id, center.Id),
                (assignment.FiscalPeriodId, assignment.WarehouseId, assignment.StorageCenterId));
            var item = await database.WarehouseItemPeriodSettings.AsNoTracking().SingleAsync(Token);
            Assert.Equal((latest.Id, product, "A-1", 2m, 9m),
                (item.FiscalPeriodId, item.ProductId, item.Location, item.MinQuantity!.Value, item.MaxQuantity!.Value));
            var link = await database.StorageCenterDockWarehousePeriodLinks.AsNoTracking().SingleAsync(Token);
            Assert.Equal((latest.Id, dock.Id, warehouse.Id), (link.FiscalPeriodId, link.DockId, link.WarehouseId));
            Assert.Equal(2, await database.Warehouses.CountAsync(Token));
            Assert.Equal(1, await database.WarehouseItems.CountAsync(Token));

            var statements = new Data.Migrations.AddWarehousePeriodSettings().UpOperations.OfType<SqlOperation>()
                .Select(x => x.Sql).Where(x => x.StartsWith("INSERT INTO", StringComparison.Ordinal)
                    || x.StartsWith("DECLARE @Copied", StringComparison.Ordinal)).ToList();
            Assert.Equal(8, statements.Count);
            foreach (var statement in statements)
            {
                Assert.Equal(0, await database.Database.ExecuteSqlRawAsync(statement, Token));
            }
        }
        finally
        {
            await database.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }
}
