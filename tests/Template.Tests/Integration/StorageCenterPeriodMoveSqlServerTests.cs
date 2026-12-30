using Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>The move of current storage center values into the open fiscal year, on a database of its own.</summary>
public sealed class StorageCenterPeriodMoveSqlServerTests
{
    private const string PreviousMigration = "20261228060313_ReuseRemovedUnitCodes";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MovesIntoTheLatestOpenYearOnce_AndLosesNothing()
    {
        if (!IntegrationDatabase.UsesSqlServer
            && Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
        {
            throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");
        }

        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var builder = new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString)
        {
            InitialCatalog = "FaranoTests_CenterMove_" + Guid.NewGuid().ToString("N")[..12],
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
            var region = new InventoryRegion { TenantId = tenant.Id, CompanyId = withOpen.Id, Name = "بخش شمال" };
            database.InventoryRegions.Add(region);

            StorageCenter Stored(Guid companyId, string code) => new()
            {
                TenantId = tenant.Id,
                CompanyId = companyId,
                Code = code,
                Name = "مرکز " + code,
                NormalizedName = "مرکز " + code,
                Status = StorageCenterStatus.Inactive,
                StatusReason = "تعمیر",
                Phone = "021-1",
                Address = "نشانی",
                TafsiliCode = "77",
            };
            var center = Stored(withOpen.Id, "01");
            center.RegionId = region.Id;
            var left = Stored(withoutOpen.Id, "01");
            database.StorageCenters.AddRange(center, left);
            database.StorageCenterDocks.Add(new StorageCenterDock
            {
                TenantId = tenant.Id, CompanyId = withOpen.Id, CenterId = center.Id, Name = "جایگاه", IsDefault = true,
            });
            await database.SaveChangesAsync(Token);

            await database.Database.MigrateAsync(Token);

            var moved = await database.StorageCenterPeriodSettings.AsNoTracking().SingleAsync(Token);
            Assert.Equal((center.Id, latest.Id, withOpen.Id, tenant.Id),
                (moved.StorageCenterId, moved.FiscalPeriodId, moved.CompanyId, moved.TenantId));
            Assert.Equal(("01", "مرکز 01", StorageCenterStatus.Inactive, "تعمیر", "بخش شمال", "021-1", "نشانی", "77"),
                (moved.Code, moved.Name, moved.Status, moved.StatusReason, moved.RegionTitle, moved.Phone, moved.Address,
                    moved.TafsiliCode));
            var dock = await database.StorageCenterDockPeriodSettings.AsNoTracking().SingleAsync(Token);
            Assert.Equal((latest.Id, center.Id, "جایگاه", true), (dock.FiscalPeriodId, dock.StorageCenterId, dock.Name, dock.IsDefault));
            Assert.Equal(2, await database.StorageCenters.CountAsync(Token));
            Assert.Equal(1, await database.StorageCenterDocks.CountAsync(Token));

            var statements = new Data.Migrations.AddStorageCenterPeriodSettings().UpOperations.OfType<SqlOperation>()
                .Select(x => x.Sql).Where(x => x.StartsWith("INSERT INTO", StringComparison.Ordinal)).ToList();
            Assert.Equal(2, statements.Count);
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
