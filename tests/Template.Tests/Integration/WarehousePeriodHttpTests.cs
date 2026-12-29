using System.Net;
using System.Text.Json;
using Domain;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>Warehouse settings belong to a fiscal year, and move to another one only when asked (D-175, D-178).</summary>
public sealed partial class WarehouseHttpTests
{
    private async Task<Setup> AddYearAsync(Setup setup, int offset)
    {
        var period = new FiscalPeriod
        {
            CompanyId = setup.Company.Id,
            Title = $"دوره {offset}",
            StartDate = TradeHttp.Start.AddYears(offset),
            EndDate = TradeHttp.End.AddYears(offset),
            Status = FiscalPeriodStatus.Open,
        };
        await factory.WithDatabaseAsync(async db =>
        {
            db.FiscalPeriods.Add(period);
            await db.SaveChangesAsync();
        });
        return setup with { PeriodId = period.Id };
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, string path) =>
        await ReadAsync(await client.GetAsync($"{Url}/{path}", Token));

    private static Task<HttpResponseMessage> UpdateAsync(HttpClient client, Setup setup, JsonElement detail, string name) =>
        TradeHttp.SendAsync(client, HttpMethod.Put, $"{Url}/{Id(detail)}", new
        {
            periodId = setup.PeriodId,
            name,
            code = detail.GetProperty("code").GetString(),
            rowVersion = Version(detail),
        });

    private static Task<HttpResponseMessage> YearActionAsync(HttpClient client, Setup setup, string id, string action, string version) =>
        PostAsync(client, $"{Url}/{id}/{action}", new { periodId = setup.PeriodId, rowVersion = version });

    private static string[] YearNames(JsonElement years) =>
        years.GetProperty("years").EnumerateArray()
            .Select(x => x.GetProperty("values").ValueKind == JsonValueKind.Null ? "-" : x.GetProperty("values").GetProperty("name").GetString()!)
            .ToArray();

    [Fact]
    public async Task ARenameInOneYearStaysInThatYear()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var first = await SeedAsync();
        using var one = await SignInAsync(first);
        var created = await CreateAsync(one, first, "آغاز");
        var second = await AddYearAsync(first, 1);
        using var two = await SignInAsync(second);

        await ReadAsync(await UpdateAsync(two, second, await GetAsync(two, Id(created)), "سال دوم"));

        Assert.Equal("آغاز", (await GetAsync(one, Id(created))).GetProperty("name").GetString());
        Assert.Equal("سال دوم", (await GetAsync(two, Id(created))).GetProperty("name").GetString());
        Assert.Equal(["آغاز", "سال دوم"], YearNames(await GetAsync(one, Id(created) + "/years")));
    }

    [Fact]
    public async Task ACenterCreatedInAnEarlierYearLeavesTheLatestLinkOfTheWarehouseAlone()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var first = await SeedAsync();
        using var one = await SignInAsync(first);
        var created = await CreateAsync(one, first, "انبار");
        var second = await AddYearAsync(first, 1);
        using var two = await SignInAsync(second);
        await ReadAsync(await UpdateAsync(two, second, await GetAsync(two, Id(created)), "سال دوم"));
        var region = await factory.WithDatabaseAsync(db => db.InventoryRegions
            .Where(x => x.CompanyId == first.Company.Id).Select(x => x.Id).SingleAsync());

        await ReadAsync(await PostAsync(one, "/api/v1/inventory/storage-centers", new
        {
            periodId = first.PeriodId,
            name = "مرکز سال اول",
            regionId = region,
            keeperName = "",
            phone = "021-88123456",
            postalCode = "",
            address = "نشانی آزمون",
            tafsiliCode = "",
            tafsiliTitle = "",
            tafsiliCurrency = "",
            warehouseIds = new[] { Guid.Parse(Id(created)) },
            docks = Array.Empty<object>(),
            notes = Array.Empty<object>(),
            messages = Array.Empty<object>(),
            dockPairs = Array.Empty<object>(),
        }));

        Assert.Null(await factory.WithDatabaseAsync(db => db.Warehouses
            .Where(x => x.Id == Guid.Parse(Id(created))).Select(x => x.StorageCenterId).SingleAsync()));
    }

    [Fact]
    public async Task ApplyingAWarehouseToTheNextYearIsTheOnlyWayItsValuesMove()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var first = await SeedAsync();
        using var one = await SignInAsync(first);
        var created = await CreateAsync(one, first, "آغاز");
        var second = await AddYearAsync(first, 1);
        using var two = await SignInAsync(second);
        await ReadAsync(await UpdateAsync(two, second, await GetAsync(two, Id(created)), "سال دوم"));
        await ReadAsync(await UpdateAsync(one, first, await GetAsync(one, Id(created)), "سال اول تازه"));
        Assert.Equal("سال دوم", (await GetAsync(two, Id(created))).GetProperty("name").GetString());

        var current = await GetAsync(one, Id(created));
        await ReadAsync(await YearActionAsync(one, first, Id(created), "apply-to-next-year", Version(current)));

        Assert.Equal("سال اول تازه", (await GetAsync(two, Id(created))).GetProperty("name").GetString());
        await RefusedAsync(
            await YearActionAsync(one, first, Id(created), "apply-to-next-year", Version(current)), HttpStatusCode.Conflict);
        var latest = await GetAsync(two, Id(created));
        await RefusedAsync(
            await YearActionAsync(two, second, Id(created), "apply-to-next-year", Version(latest)),
            HttpStatusCode.Conflict, "storage_no_next_year");
    }

    [Fact]
    public async Task AWarehouseOfALaterYearIsAddedToAnEarlierOpenOne_OnlyWhenAsked()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var second = await SeedAsync();
        var first = await AddYearAsync(second, -1);
        using var two = await SignInAsync(second);
        using var one = await SignInAsync(first);
        var id = Id(await CreateAsync(two, second, "انبار بعدی"));

        var list = await ReadAsync(await one.GetAsync(Url, Token));
        var unrecorded = Assert.Single(list.GetProperty("unrecorded").EnumerateArray());
        Assert.Equal(["-", "انبار بعدی"], YearNames(await GetAsync(one, id + "/years")));
        await RefusedAsync(await one.GetAsync($"{Url}/{id}", Token), HttpStatusCode.Conflict, "storage_period_not_recorded");

        var added = await ReadAsync(await YearActionAsync(one, first, id, "add-to-period", Version(unrecorded)));

        Assert.Equal("انبار بعدی", added.GetProperty("name").GetString());
        Assert.Equal(["انبار بعدی", "انبار بعدی"], YearNames(await GetAsync(one, id + "/years")));
        await RefusedAsync(
            await YearActionAsync(one, first, id, "add-to-period", Version(added)), HttpStatusCode.Conflict, "storage_already_recorded");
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
        var id = Id(await CreateAsync(three, third, "تکراری"));
        var other = await CreateAsync(two, second, "دیگر");
        await ReadAsync(await UpdateAsync(two, second, other, "تکراری"));
        var unrecorded = Assert.Single(
            (await ReadAsync(await one.GetAsync(Url, Token))).GetProperty("unrecorded").EnumerateArray(),
            x => Id(x) == id);

        await RefusedAsync(
            await YearActionAsync(one, first, id, "add-to-period", Version(unrecorded)),
            HttpStatusCode.Conflict, "storage_duplicate_warehouse");
    }

    [Fact]
    public async Task AWarehouseKnownInAnotherYearKeepsItsCodeAndCannotBeDeleted()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var first = await SeedAsync();
        await AddYearAsync(first, 1);
        using var one = await SignInAsync(first);
        var created = await CreateAsync(one, first, "انبار");
        Assert.True(created.GetProperty("codeLocked").GetBoolean());

        await RefusedAsync(
            await TradeHttp.SendAsync(one, HttpMethod.Put, $"{Url}/{Id(created)}",
                new { periodId = first.PeriodId, name = "انبار", code = "77", rowVersion = Version(created) }),
            HttpStatusCode.Conflict, "storage_code_locked");
        await RefusedAsync(
            await PostAsync(one, $"{Url}/{Id(created)}/delete", new { periodId = first.PeriodId, rowVersion = Version(created) }),
            HttpStatusCode.Conflict, "storage_warehouse_in_other_period");
    }
}
