using System.Net;
using System.Text.Json;
using Domain;
using Microsoft.EntityFrameworkCore;
using Server.Api;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>Stage 2 of D-178: reads and writes of storage centers follow the selected fiscal year.</summary>
public sealed partial class StorageCenterHttpTests
{
    private const string PeriodNotRecordedCode = "storage_period_not_recorded";

    private async Task<Setup> AddYearAsync(Setup setup, int yearsFromSeeded, FiscalPeriodStatus status = FiscalPeriodStatus.Open)
    {
        var period = new FiscalPeriod
        {
            TenantId = TradeHttp.DeploymentTenantId,
            CompanyId = setup.Company.Id,
            Title = $"سال {yearsFromSeeded}",
            StartDate = TradeHttp.Start.AddYears(yearsFromSeeded),
            EndDate = TradeHttp.End.AddYears(yearsFromSeeded),
            Status = status,
        };
        await factory.WithDatabaseAsync(async db =>
        {
            db.FiscalPeriods.Add(period);
            await db.SaveChangesAsync(Token);
        });
        return setup with { PeriodId = period.Id };
    }

    private static async Task<JsonElement> DetailOfAsync(HttpClient client, string id) =>
        await ReadAsync(await client.GetAsync($"{Url}/{id}", Token));

    private static async Task<JsonElement> ListOfAsync(HttpClient client) => await ReadAsync(await client.GetAsync(Url, Token));

    private static string Text(JsonElement detail, string property) => detail.GetProperty(property).GetString()!;

    private static object Dock(string name, string? id = null, bool isDefault = false) =>
        new { id, name, isActive = true, isDefault };

    private static string[] DockNames(JsonElement detail) =>
        detail.GetProperty("docks").EnumerateArray().Select(x => x.GetProperty("name").GetString()!).ToArray();

    private static string DockId(JsonElement detail, string name) =>
        detail.GetProperty("docks").EnumerateArray().Single(x => x.GetProperty("name").GetString() == name)
            .GetProperty("id").GetString()!;

    [Fact]
    public async Task EachYearKeepsItsOwnValues_WhicheverYearIsEditedFirst()
    {
        var first = await SeedAsync();
        var second = await AddYearAsync(first, 1);
        using var one = await SignInAsync(first);
        using var two = await SignInAsync(second);
        var created = await CreateAsync(one, Center(first, "نام آغازین", docks: [Dock("جایگاه یک", isDefault: true)]));
        var id = Id(created);
        var code = Text(created, "code");

        // A new year reads the latest earlier values until it is written.
        Assert.Equal("نام آغازین", Text(await DetailOfAsync(two, id), "name"));

        var dockId = DockId(created, "جایگاه یک");
        await CreateOrUpdateAsync(one, id, Center(first, "نام سال اول", code, Version(created),
            docks: [Dock("جایگاه سال اول", dockId, isDefault: true)]));
        var later = await DetailOfAsync(two, id);
        Assert.Equal("نام آغازین", Text(later, "name"));
        Assert.Equal(["جایگاه یک"], DockNames(later));

        await CreateOrUpdateAsync(two, id, Center(second, "نام سال دوم", code, Version(later), phone: "021-11111111",
            docks: [Dock("جایگاه یک", dockId), Dock("جایگاه تازه", isDefault: true)]));
        var earlier = await DetailOfAsync(one, id);
        Assert.Equal("نام سال اول", Text(earlier, "name"));
        Assert.Equal("021-88123456", Text(earlier, "phone"));
        Assert.Equal(["جایگاه سال اول"], DockNames(earlier));
        Assert.Equal("نام سال دوم", Text(await DetailOfAsync(two, id), "name"));
        Assert.Equal("نام سال اول", Text((await ListOfAsync(one)).GetProperty("items")[0], "name"));
        Assert.Equal("جایگاه تازه", Text((await ListOfAsync(two)).GetProperty("items")[0], "defaultDock"));

        // The identity, which the warehouse screens read, follows the latest open year.
        await CreateOrUpdateAsync(one, id, Center(first, "اصلاح سال اول", code, Version(earlier),
            docks: [Dock("جایگاه سال اول", dockId, isDefault: true)]));
        var identity = await factory.WithDatabaseAsync(db => db.StorageCenters.AsNoTracking()
            .SingleAsync(x => x.CompanyId == first.Company.Id, Token));
        Assert.Equal("نام سال دوم", identity.Name);
    }

    [Fact]
    public async Task StatusAndRegionTitleBelongToTheSelectedYear()
    {
        var first = await SeedAsync();
        var second = await AddYearAsync(first, 1);
        using var one = await SignInAsync(first);
        using var two = await SignInAsync(second);
        var created = await CreateAsync(one, Center(first, "مرکز"));
        var id = Id(created);

        await ReadAsync(await TradeHttp.SendAsync(two, HttpMethod.Post, $"{Url}/{id}/status",
            new { periodId = second.PeriodId, rowVersion = Version(created), status = "inactive", reason = "تعمیر" }));
        Assert.NotEqual(Text(await DetailOfAsync(one, id), "status"), Text(await DetailOfAsync(two, id), "status"));

        var region = (await ListOfAsync(two)).GetProperty("regions")[0];
        await ReadAsync(await TradeHttp.SendAsync(two, HttpMethod.Put, $"{Regions}/{first.RegionId}",
            new { periodId = second.PeriodId, rowVersion = region.GetProperty("rowVersion").GetString(), name = "بخش تغییرنام‌یافته", type = "province" }));
        Assert.Equal("بخش تغییرنام‌یافته", Text(await DetailOfAsync(two, id), "regionTitle"));
        Assert.Equal("بخش آزمون", Text(await DetailOfAsync(one, id), "regionTitle"));
    }

    [Fact]
    public async Task APastYearWithoutRecordedValuesShowsNothingAsItsHistory()
    {
        var current = await SeedAsync();
        using var now = await SignInAsync(current);
        var id = Id(await CreateAsync(now, Center(current, "مرکز امروز")));

        var past = await AddYearAsync(current, -1, FiscalPeriodStatus.Closed);
        using var then = await SignInAsync(past);
        var list = await ListOfAsync(then);
        Assert.Equal(0, list.GetProperty("items").GetArrayLength());
        Assert.Equal(1, list.GetProperty("unrecordedCount").GetInt32());
        await RefusedAsync(await then.GetAsync($"{Url}/{id}", Token), HttpStatusCode.Conflict, PeriodNotRecordedCode);
    }

    [Fact]
    public async Task ACenterOfSeveralYearsKeepsItsCodeAndIsNotDeleted()
    {
        var first = await SeedAsync();
        using var one = await SignInAsync(first);
        var created = await CreateAsync(one, Center(first, "مرکز"));
        var id = Id(created);
        var second = await AddYearAsync(first, 1);
        using var two = await SignInAsync(second);
        var detail = await DetailOfAsync(two, id);
        Assert.True(detail.GetProperty("codeLocked").GetBoolean());
        var otherCode = new string('9', Text(detail, "code").Length);

        await RefusedAsync(
            await TradeHttp.SendAsync(two, HttpMethod.Put, $"{Url}/{id}", Center(second, "مرکز", otherCode, Version(detail))),
            HttpStatusCode.Conflict, "storage_code_locked");
        foreach (var (client, setup) in new[] { (one, first), (two, second) })
        {
            await RefusedAsync(
                await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Url}/{id}/delete",
                    new { periodId = setup.PeriodId, rowVersion = Version(detail) }),
                HttpStatusCode.Conflict, "storage_center_in_other_period");
        }

        Assert.True(await factory.WithDatabaseAsync(db => db.StorageCenters.AnyAsync(x => x.CompanyId == first.Company.Id, Token)));
    }

    [Fact]
    public async Task ClosingAYearFreezesWhatItShowed_AndItStaysReadOnly()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var first = await SeedAsync(FiscalPeriodStatus.Open, [.. All, FiscalPeriodAdministrationEndpoints.ClosePermission]);
        var second = await AddYearAsync(first, 1);
        var third = await AddYearAsync(first, 2);
        using var one = await SignInAsync(first);
        var created = await CreateAsync(one, Center(first, "مرکز", docks: [Dock("جایگاه", isDefault: true)]));
        var id = Id(created);

        foreach (var year in new[] { first, second })
        {
            await ReadAsync(await TradeHttp.SendAsync(one, HttpMethod.Post,
                $"/api/v1/admin/companies/{first.Company.Id}/fiscal-periods/{year.PeriodId}/close"));
        }

        using var closed = await SignInAsync(second);
        var frozen = await DetailOfAsync(closed, id);
        Assert.False(frozen.GetProperty("allowsWrites").GetBoolean());
        var refused = await TradeHttp.SendAsync(closed, HttpMethod.Put, $"{Url}/{id}",
            Center(second, "تغییر ممنوع", Text(frozen, "code"), Version(frozen)));
        Assert.False(refused.IsSuccessStatusCode);

        using var three = await SignInAsync(third);
        var open = await DetailOfAsync(three, id);
        await CreateOrUpdateAsync(three, id, Center(third, "نام تازه", Text(open, "code"), Version(open),
            docks: [Dock("جایگاه تازه", DockId(open, "جایگاه"), isDefault: true)]));
        frozen = await DetailOfAsync(closed, id);
        Assert.Equal("مرکز", Text(frozen, "name"));
        Assert.Equal(["جایگاه"], DockNames(frozen));
        var rows = await factory.WithDatabaseAsync(db => db.StorageCenterPeriodSettings.AsNoTracking()
            .Where(x => x.CompanyId == first.Company.Id).CountAsync(Token));
        Assert.Equal(3, rows);
    }

    [Fact]
    public async Task TheDefaultDockMovesBetweenExistingDocks_InBothDirections()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var detail = await CreateAsync(client, Center(setup, "مرکز", docks: [Dock("الف", isDefault: true), Dock("ب")]));
        var id = Id(detail);
        string first = DockId(detail, "الف"), second = DockId(detail, "ب");

        // Twice each way: whichever row the database writes first, one of the moves meets the old default.
        foreach (var chosen in new[] { second, first, second, first })
        {
            detail = await CreateOrUpdateAsync(client, id, Center(setup, "مرکز", Text(detail, "code"), Version(detail),
                docks: [Dock("الف", first, chosen == first), Dock("ب", second, chosen == second)]));
            var now = detail.GetProperty("docks").EnumerateArray().Single(x => x.GetProperty("isDefault").GetBoolean());
            Assert.Equal(chosen, now.GetProperty("id").GetString());
        }
    }

    [Fact]
    public async Task UnlinkingAWarehouseInOneYearKeepsTheLinksOfAnEarlierYear()
    {
        var first = await SeedAsync();
        var second = await AddYearAsync(first, 1);
        using var one = await SignInAsync(first);
        using var two = await SignInAsync(second);
        var warehouse = await WarehouseAsync(one, first, "انبار");
        var created = await CreateAsync(one, Center(first, "مرکز", warehouses: [warehouse],
            docks: [Dock("جایگاه", isDefault: true)], dockPairs: [new { warehouseId = warehouse, dockName = "جایگاه" }]));
        var id = Id(created);

        var later = await DetailOfAsync(two, id);
        later = await CreateOrUpdateAsync(two, id, Center(second, "مرکز", Text(later, "code"), Version(later),
            warehouses: [warehouse]));
        await CreateOrUpdateAsync(two, id, Center(second, "مرکز", Text(later, "code"), Version(later)));

        // Membership is yearly (D-178): only the year that was edited lets the warehouse go.
        Assert.Equal(0, (await DetailOfAsync(two, id)).GetProperty("dockPairs").GetArrayLength());
        var earlier = await DetailOfAsync(one, id);
        Assert.Equal(warehouse, Assert.Single(earlier.GetProperty("dockPairs").EnumerateArray()).GetProperty("warehouseId").GetGuid());
        Assert.Equal(warehouse, Assert.Single(earlier.GetProperty("warehouseIds").EnumerateArray()).GetGuid());
    }

    [Fact]
    public async Task ANewCenterCannotRepeatATitleThatALaterOpenYearShows()
    {
        var first = await SeedAsync();
        using var one = await SignInAsync(first);
        var created = await CreateAsync(one, Center(first, "الف"));
        var middle = await AddYearAsync(first, 1);
        var last = await AddYearAsync(first, 2);
        using var two = await SignInAsync(middle);
        using var three = await SignInAsync(last);
        var shown = await DetailOfAsync(two, Id(created));
        shown = await CreateOrUpdateAsync(two, Id(created), Center(middle, "تکراری", Text(shown, "code"), Version(shown)));
        var newest = await DetailOfAsync(three, Id(created));
        await CreateOrUpdateAsync(three, Id(created), Center(last, "ج", Text(newest, "code"), Version(newest)));

        await RefusedAsync(await TradeHttp.SendAsync(one, HttpMethod.Post, Url, Center(first, "تکراری")),
            HttpStatusCode.Conflict, "storage_duplicate_name");
    }

    [Fact]
    public async Task RenamingARegionChangesOnlyTheSelectedYear()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "Region writes need a serializable transaction (FARANOU_TEST_SQLSERVER).");
        var first = await SeedAsync();
        var second = await AddYearAsync(first, 1);
        using var one = await SignInAsync(first);
        using var two = await SignInAsync(second);
        var id = Id(await CreateAsync(one, Center(first, "مرکز")));

        async Task RenameAsync(HttpClient client, Setup setup, string name)
        {
            var region = (await ListOfAsync(client)).GetProperty("regions")[0];
            await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Regions}/{setup.RegionId}",
                new { periodId = setup.PeriodId, rowVersion = region.GetProperty("rowVersion").GetString(), name, type = "province" }));
        }

        await RenameAsync(one, first, "عنوان سال اول");
        Assert.Equal("بخش آزمون", Text(await DetailOfAsync(two, id), "regionTitle"));
        await RenameAsync(two, second, "عنوان سال دوم");
        Assert.Equal("عنوان سال دوم", Text(await DetailOfAsync(two, id), "regionTitle"));

        var earlier = await DetailOfAsync(one, id);
        await CreateOrUpdateAsync(one, id, Center(first, "مرکز", Text(earlier, "code"), Version(earlier), phone: "021-22222222"));
        Assert.Equal("عنوان سال اول", Text(await DetailOfAsync(one, id), "regionTitle"));
    }
}
