using Server.Api.Inventory;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.TestHost;
using Infrastructure.Inventory;
using System.Net;
using System.Text.Json;
using Domain;
using Microsoft.EntityFrameworkCore;
using Server.Api;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>The actions that move a storage center between fiscal years (D-175, D-178).</summary>
public sealed partial class StorageCenterHttpTests
{
    private static Task<HttpResponseMessage> YearActionAsync(HttpClient client, Setup setup, string id, string action, string version) =>
        TradeHttp.SendAsync(client, HttpMethod.Post, $"{Url}/{id}/{action}", new { periodId = setup.PeriodId, rowVersion = version });

    private static string[] YearNames(JsonElement years) =>
        years.GetProperty("years").EnumerateArray()
            .Select(x => x.GetProperty("values").ValueKind == JsonValueKind.Null ? "-" : x.GetProperty("values").GetProperty("name").GetString()!)
            .ToArray();

    [Fact]
    public async Task ACenterOfALaterYearIsAddedToAnEarlierOpenOne_OnlyWhenAsked()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var second = await SeedAsync();
        var first = await AddYearAsync(second, -1);
        using var two = await SignInAsync(second);
        using var one = await SignInAsync(first);
        var id = Id(await CreateAsync(two, Center(second, "مرکز بعدی", docks: [Dock("جایگاه", isDefault: true)])));

        var unrecorded = Assert.Single((await ListOfAsync(one)).GetProperty("unrecorded").EnumerateArray());
        Assert.Equal(["-", "مرکز بعدی"], YearNames(await DetailOfAsync(one, id + "/years")));

        var added = await ReadAsync(await YearActionAsync(one, first, id, "add-to-period", Version(unrecorded)));
        Assert.Equal("مرکز بعدی", Text(added, "name"));
        Assert.Equal(["جایگاه"], DockNames(added));
        Assert.Equal(["مرکز بعدی", "مرکز بعدی"], YearNames(await DetailOfAsync(one, id + "/years")));
        await RefusedAsync(
            await YearActionAsync(one, first, id, "add-to-period", Version(added)), HttpStatusCode.Conflict, "storage_already_recorded");
    }

    [Fact]
    public async Task ApplyingToTheNextYearWritesThatYearOnly()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var first = await SeedAsync();
        var second = await AddYearAsync(first, 1);
        var third = await AddYearAsync(first, 2);
        using var one = await SignInAsync(first);
        using var two = await SignInAsync(second);
        using var three = await SignInAsync(third);
        var created = await CreateAsync(one, Center(first, "آغاز"));
        var id = Id(created);
        await CreateOrUpdateAsync(two, id, Center(second, "سال دوم", Text(created, "code"), Version(await DetailOfAsync(two, id))));
        var changed = await DetailOfAsync(one, id);
        await CreateOrUpdateAsync(one, id, Center(first, "سال اول تازه", Text(changed, "code"), Version(changed)));

        var current = await DetailOfAsync(one, id);
        await ReadAsync(await YearActionAsync(one, first, id, "apply-to-next-year", Version(current)));

        Assert.Equal("سال اول تازه", Text(await DetailOfAsync(two, id), "name"));
        // The third year got its own copy when the second was first edited; applying to the second never reaches it.
        Assert.Equal("آغاز", Text(await DetailOfAsync(three, id), "name"));
        await RefusedAsync(
            await YearActionAsync(one, first, id, "apply-to-next-year", Version(current)), HttpStatusCode.Conflict);
        var latest = await DetailOfAsync(three, id);
        await RefusedAsync(
            await YearActionAsync(three, third, id, "apply-to-next-year", Version(latest)),
            HttpStatusCode.Conflict, "storage_no_next_year");
    }

    [Fact]
    public async Task ApplyingCannotRepeatATitleOfTheNextYear()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var first = await SeedAsync();
        using var one = await SignInAsync(first);
        var a = await CreateAsync(one, Center(first, "الف"));
        var b = await CreateAsync(one, Center(first, "ب"));
        var second = await AddYearAsync(first, 1);
        using var two = await SignInAsync(second);
        var bLater = await DetailOfAsync(two, Id(b));
        await CreateOrUpdateAsync(two, Id(b), Center(second, "ج", Text(bLater, "code"), Version(bLater)));
        var aNow = await DetailOfAsync(one, Id(a));
        await CreateOrUpdateAsync(one, Id(a), Center(first, "ج", Text(aNow, "code"), Version(aNow)));

        await RefusedAsync(
            await YearActionAsync(one, first, Id(a), "apply-to-next-year", Version(await DetailOfAsync(one, Id(a)))),
            HttpStatusCode.Conflict, "storage_duplicate_name");
        Assert.Equal("الف", Text(await DetailOfAsync(two, Id(a)), "name"));
    }

    [Fact]
    public async Task ANewYearStartsWithItsOwnCopyOfEveryCenter()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var first = await SeedAsync(FiscalPeriodStatus.Open, [.. All, FiscalPeriodAdministrationEndpoints.CreatePermission]);
        using var one = await SignInAsync(first);
        var id = Id(await CreateAsync(one, Center(first, "مرکز", docks: [Dock("جایگاه", isDefault: true)])));

        var start = TradeHttp.End.AddDays(1);
        var year = await ReadAsync(await TradeHttp.SendAsync(one, HttpMethod.Post,
            $"/api/v1/admin/companies/{first.Company.Id}/fiscal-periods",
            new { title = "سال تازه", startDate = start, endDate = start.AddYears(1).AddDays(-1) }));

        var newId = year.GetProperty("id").GetGuid();
        var rows = await factory.WithDatabaseAsync(db => db.StorageCenterPeriodSettings.AsNoTracking()
            .Where(x => x.FiscalPeriodId == newId).CountAsync(Token));
        var docks = await factory.WithDatabaseAsync(db => db.StorageCenterDockPeriodSettings.AsNoTracking()
            .Where(x => x.FiscalPeriodId == newId).CountAsync(Token));
        Assert.Equal((1, 1), (rows, docks));
    }

    [Fact]
    public async Task AddingToAnEarlierYearCannotRepeatATitleOfAYearBetween()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var third = await SeedAsync();
        var second = await AddYearAsync(third, -1);
        var first = await AddYearAsync(third, -2);
        using var three = await SignInAsync(third);
        using var two = await SignInAsync(second);
        using var one = await SignInAsync(first);
        var id = Id(await CreateAsync(three, Center(third, "تکراری")));
        var other = await CreateAsync(two, Center(second, "دیگر"));
        await CreateOrUpdateAsync(two, Id(other), Center(second, "تکراری", Text(other, "code"), Version(other)));
        var unrecorded = Assert.Single(
            (await ListOfAsync(one)).GetProperty("unrecorded").EnumerateArray(), x => Id(x) == id);

        await RefusedAsync(
            await YearActionAsync(one, first, id, "add-to-period", Version(unrecorded)),
            HttpStatusCode.Conflict, "storage_duplicate_name");
    }

    [Fact]
    public async Task ApplyingInactiveChecksTheStockOfTheTargetYearsWarehouses()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var first = await SeedAsync();
        using var one = await SignInAsync(first);
        var warehouse = await WarehouseAsync(one, first, "انبار");
        var id = Id(await CreateAsync(one, Center(first, "مرکز")));
        var second = await AddYearAsync(first, 1);
        await AddYearAsync(first, 2);
        using var two = await SignInAsync(second);
        var later = await DetailOfAsync(two, id);
        await CreateOrUpdateAsync(two, id, Center(second, "مرکز", Text(later, "code"), Version(later), warehouses: [warehouse]));
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IStorageUsageRegistry>();
            services.AddScoped<IStorageUsageRegistry, WarehousesInUse>();
        }));
        using var stocked = await SignInAsync(first, host);
        var now = await DetailOfAsync(stocked, id);
        await ReadAsync(await TradeHttp.SendAsync(stocked, HttpMethod.Post, $"{Url}/{id}/status",
            new { periodId = first.PeriodId, status = "inactive", reason = "تعطیل", rowVersion = Version(now) }));

        await RefusedAsync(
            await YearActionAsync(stocked, first, id, "apply-to-next-year", Version(await DetailOfAsync(stocked, id))),
            HttpStatusCode.Conflict, "storage_center_has_stock");
    }

    [Fact]
    public async Task AddingAWarehouseToAYearMakesAnOpenCenterFormStale()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var second = await SeedAsync(FiscalPeriodStatus.Open, [.. All, StorageCenterEndpoints.WarehouseEditPermission]);
        using var two = await SignInAsync(second);
        var warehouse = await WarehouseAsync(two, second, "انبار");
        var id = Id(await CreateAsync(two, Center(second, "مرکز", warehouses: [warehouse])));
        var first = await AddYearAsync(second, -1);
        using var one = await SignInAsync(first);
        var center = Assert.Single((await ListOfAsync(one)).GetProperty("unrecorded").EnumerateArray());
        var opened = await ReadAsync(await YearActionAsync(one, first, id, "add-to-period", Version(center)));
        var list = await ReadAsync(await one.GetAsync(Warehouses, Token));
        var unrecorded = Assert.Single(list.GetProperty("unrecorded").EnumerateArray());
        await ReadAsync(await TradeHttp.SendAsync(one, HttpMethod.Post, $"{Warehouses}/{warehouse}/add-to-period",
            new { periodId = first.PeriodId, rowVersion = Version(unrecorded) }));

        Assert.Equal(warehouse, Assert.Single((await DetailOfAsync(one, id)).GetProperty("warehouseIds").EnumerateArray()).GetGuid());
        await RefusedAsync(
            await TradeHttp.SendAsync(one, HttpMethod.Put, $"{Url}/{id}",
                Center(first, "مرکز", Text(opened, "code"), Version(opened))),
            HttpStatusCode.Conflict);
    }
}
