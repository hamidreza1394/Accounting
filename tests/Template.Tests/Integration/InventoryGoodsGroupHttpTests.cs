using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Inventory;
using Infrastructure.Licensing;
using Microsoft.EntityFrameworkCore;
using Server.Api.Inventory;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>The layered goods groups over the real host: layer rules, versions, periods and ownership.</summary>
[Collection(TradeHttp.CollectionName)]
public sealed class InventoryGoodsGroupHttpTests : IClassFixture<ModuleProbeApplicationFactory>
{
    private const string Route = "/api/v1/inventory/goods-groups";
    private const string SettingsRoute = "/api/v1/inventory/settings";

    private static readonly string[] AllPermissions =
    [
        StorageCenterEndpoints.GoodsViewPermission, StorageCenterEndpoints.GoodsCreatePermission,
        StorageCenterEndpoints.GoodsEditPermission, StorageCenterEndpoints.GoodsDeactivatePermission,
        StorageCenterEndpoints.GoodsDeletePermission, InventorySettingsEndpoints.ViewPermission,
        InventorySettingsEndpoints.CreatePermission, InventorySettingsEndpoints.EditPermission,
    ];

    private readonly ModuleProbeApplicationFactory factory;

    public InventoryGoodsGroupHttpTests(ModuleProbeApplicationFactory factory) => this.factory = factory;

    private sealed record Setup(SeededUser User, SeededCompany Company, Guid PeriodId);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<Setup> SeedAsync(string[]? permissions = null, FiscalPeriodStatus status = FiscalPeriodStatus.Open)
    {
        var (user, company, period) = await TradeHttp.SeedAsync(factory, status, permissions ?? AllPermissions);
        var reference = $"goods-ref-{company.Id:N}";
        await factory.WithDatabaseAsync(async db =>
        {
            var now = DateTime.UtcNow;
            db.CompanySetupRecords.Add(new CompanySetupRecord
            {
                CompanyId = company.Id,
                CompanyReference = reference,
                InstallationId = ModuleProbeApplicationFactory.InstallationId,
                CreatedAtUtc = now,
            });
            db.CompanyModuleActivations.Add(new CompanyModuleActivation
            {
                CompanyId = company.Id,
                TenantId = TradeHttp.DeploymentTenantId,
                SubsystemCode = CompanyModuleSubsystems.Inventory,
                IsEnabled = true,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
            });
            await db.SaveChangesAsync();
        });
        factory.License.Result = CustomerLicenseRuntimeResult.Usable(
            LicenseStatus.Valid,
            new LicensePayload(
                LicensePayload.CurrentFormatVersion, "lic-goods-1", ModuleProbeApplicationFactory.InstallationId,
                "FARANOU", LicensePayload.KindPerpetual, DateTimeOffset.UtcNow, null, null, 0, 1, LicenseLimits.Empty)
            {
                CompanyEntitlements = [new CompanyLicenseEntitlement(reference, [CompanyModuleSubsystems.Inventory], 10, [])],
            });
        return new Setup(user, company, period);
    }

    private async Task<HttpClient> SignInAsync(Setup setup)
    {
        var client = TradeHttp.Create(factory, out _);
        await Browser.SignInAsync(client, setup.User);
        await TradeHttp.SelectContextAsync(client, setup.Company.Id, setup.PeriodId);
        return client;
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>Saves the default settings: three numeric layers of 2, 2 and 4 digits.</summary>
    private static async Task SaveSettingsAsync(HttpClient client, Setup setup)
    {
        var current = await ReadAsync(await client.GetAsync(SettingsRoute, Token));
        var settings = JsonNode.Parse(current.GetProperty("settings").GetRawText())!;
        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, SettingsRoute, new
        {
            periodId = setup.PeriodId,
            rowVersion = (string?)null,
            // A later period starts from the settings of an earlier one and says which version it copied.
            copiedFromRowVersion = current.GetProperty("copiedFromRowVersion").GetString(),
            settings,
        }));
    }

    private static object Draft(Setup setup, string code, string title, Guid? id = null, Guid? parentId = null,
        bool isLastLayer = true, string? rowVersion = null) => new
    {
        periodId = setup.PeriodId,
        id,
        parentId,
        rowVersion,
        code,
        title,
        latinTitle = "",
        isLastLayer,
    };

    private static async Task<JsonElement> AddAsync(HttpClient client, object draft) =>
        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, Route, draft));

    private static async Task<JsonElement> ListAsync(HttpClient client) => await ReadAsync(await client.GetAsync(Route, Token));

    private static JsonElement Group(JsonElement list, Guid id) =>
        list.GetProperty("groups").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == id);

    private static string Version(JsonElement list, Guid id) => Group(list, id).GetProperty("rowVersion").GetString()!;

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string? detail = null)
    {
        Assert.Equal(status, response.StatusCode);
        if (detail is not null)
        {
            Assert.Equal(detail, await TradeHttp.DetailAsync(response));
        }
    }

    private async Task<Setup> ReadyAsync()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        await SaveSettingsAsync(client, setup);
        return setup;
    }

    [Fact]
    public async Task GroupsNeedSavedSettings()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, Route, Draft(setup, "01", "لوازم", Guid.NewGuid())),
            HttpStatusCode.Conflict, "inventory_settings_not_saved");
        Assert.False((await ListAsync(client)).GetProperty("settingsSaved").GetBoolean());
    }

    [Fact]
    public async Task ATreeIsBuiltLayerByLayer_AndAParentTakesGoodsAgainWhenItsLastChildGoes()
    {
        var setup = await ReadyAsync();
        using var client = await SignInAsync(setup);
        Guid main = Guid.NewGuid(), sub = Guid.NewGuid(), leaf = Guid.NewGuid();

        var list = await AddAsync(client, Draft(setup, "۰۱", "لوازم جانبي", main));
        Assert.Equal("01", Group(list, main).GetProperty("code").GetString());
        Assert.Equal("لوازم جانبی", Group(list, main).GetProperty("title").GetString());
        Assert.True(Group(list, main).GetProperty("isLastLayer").GetBoolean());

        list = await AddAsync(client, Draft(setup, "01", "کیف", sub, main));
        Assert.False(Group(list, main).GetProperty("isLastLayer").GetBoolean());
        // The deepest layer is a last layer whatever the request says.
        list = await AddAsync(client, Draft(setup, "0001", "کیف اداری", leaf, sub, isLastLayer: false));
        Assert.Equal(2, Group(list, leaf).GetProperty("level").GetInt32());
        Assert.True(Group(list, leaf).GetProperty("isLastLayer").GetBoolean());

        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Route}/{main}/delete",
            new { periodId = setup.PeriodId, rowVersion = Version(list, main) }),
            HttpStatusCode.Conflict, "inventory_goods_group_has_children");
        list = await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Route}/{leaf}/delete",
            new { periodId = setup.PeriodId, rowVersion = Version(list, leaf) }));
        Assert.True(Group(list, sub).GetProperty("isLastLayer").GetBoolean());
        var removed = await ReadAsync(await client.GetAsync($"{Route}/{leaf}/history", Token));
        Assert.Contains("0001", removed.GetRawText());
        // The code and title of a deleted group are free again.
        await AddAsync(client, Draft(setup, "0001", "کیف اداری", Guid.NewGuid(), sub));
        var history = await ReadAsync(await client.GetAsync($"{Route}/{main}/history", Token));
        Assert.Contains("01", history.GetRawText());
    }

    [Fact]
    public async Task AWrongCodeOrARepeatedCodeOrTitleStoresNothing()
    {
        var setup = await ReadyAsync();
        using var client = await SignInAsync(setup);
        var main = Guid.NewGuid();
        await AddAsync(client, Draft(setup, "01", "لوازم", main));

        foreach (var code in new[] { "1", "001", "AB", "" })
        {
            await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, Route, Draft(setup, code, "تازه", Guid.NewGuid())),
                HttpStatusCode.BadRequest);
        }

        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, Route, Draft(setup, "01", "دیگر", Guid.NewGuid())),
            HttpStatusCode.Conflict, "inventory_goods_group_code_taken");
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, Route, Draft(setup, "02", "لوازم", Guid.NewGuid())),
            HttpStatusCode.Conflict, "inventory_goods_group_title_taken");
        // The same id cannot be used twice.
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, Route, Draft(setup, "02", "دوم", main)),
            HttpStatusCode.Conflict);
        Assert.Equal(1, (await ListAsync(client)).GetProperty("groups").GetArrayLength());
    }

    [Fact]
    public async Task AStaleVersionIsRefused_AndAnInactiveGroupTakesNoSubGroup()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var setup = await ReadyAsync();
        using var client = await SignInAsync(setup);
        var main = Guid.NewGuid();
        var first = Version(await AddAsync(client, Draft(setup, "01", "لوازم", main)), main);

        var off = await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Route}/{main}/status",
            new { periodId = setup.PeriodId, rowVersion = first, isActive = false }));
        Assert.False(Group(off, main).GetProperty("isActive").GetBoolean());

        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Route}/{main}",
            Draft(setup, "01", "تغییر", rowVersion: first)), HttpStatusCode.Conflict, "inventory_concurrency_conflict");
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, Route,
            Draft(setup, "01", "زیر", Guid.NewGuid(), main)), HttpStatusCode.Conflict, "inventory_goods_group_inactive");
    }

    [Fact]
    public async Task ALayerThatHoldsGroupsKeepsItsKindAndLength()
    {
        var setup = await ReadyAsync();
        using var client = await SignInAsync(setup);
        await AddAsync(client, Draft(setup, "01", "لوازم", Guid.NewGuid()));
        var saved = await ReadAsync(await client.GetAsync(SettingsRoute, Token));
        var settings = JsonNode.Parse(saved.GetProperty("settings").GetRawText())!;
        settings["layers"]![0]!["length"] = 3;

        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, SettingsRoute,
            new { periodId = setup.PeriodId, rowVersion = saved.GetProperty("rowVersion").GetString(), settings }),
            HttpStatusCode.Conflict, "inventory_goods_groups_exist");

        // Digits would still fit a wider kind; the layer is locked all the same.
        settings["layers"]![0]!["length"] = 2;
        settings["layers"]![0]!["kind"] = "alphanumeric";
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, SettingsRoute,
            new { periodId = setup.PeriodId, rowVersion = saved.GetProperty("rowVersion").GetString(), settings }),
            HttpStatusCode.Conflict, "inventory_goods_groups_exist");
    }

    [Fact]
    public async Task AParentTheUserMarkedKeepsSubGroupsAfterItsLastChildGoes()
    {
        var setup = await ReadyAsync();
        using var client = await SignInAsync(setup);
        Guid main = Guid.NewGuid(), sub = Guid.NewGuid();

        await AddAsync(client, Draft(setup, "01", "لوازم", main, isLastLayer: false));
        var list = await AddAsync(client, Draft(setup, "01", "کیف", sub, main));
        list = await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Route}/{sub}/delete",
            new { periodId = setup.PeriodId, rowVersion = Version(list, sub) }));

        Assert.False(Group(list, main).GetProperty("isLastLayer").GetBoolean());
    }

    [Fact]
    public async Task ALaterPeriodGetsItsOwnCopy_AndChangingItLeavesTheEarlierOneAlone()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var first = await ReadyAsync();
        using var client = await SignInAsync(first);
        var main = Guid.NewGuid();
        await AddAsync(client, Draft(first, "01", "لوازم", main));

        var laterId = await factory.WithDatabaseAsync(async db =>
        {
            var period = await db.FiscalPeriods.SingleAsync(x => x.Id == first.PeriodId, Token);
            var next = new FiscalPeriod
            {
                TenantId = period.TenantId,
                CompanyId = first.Company.Id,
                Title = "دورهٔ بعد",
                StartDate = period.EndDate.AddDays(1),
                EndDate = period.EndDate.AddDays(365),
            };
            db.FiscalPeriods.Add(next);
            await db.SaveChangesAsync(Token);
            return next.Id;
        });
        var second = first with { PeriodId = laterId };
        using var next = await SignInAsync(second);
        await SaveSettingsAsync(next, second);
        var inherited = await ListAsync(next);

        // The version read before the copy is still good for the first change.
        var changed = await ReadAsync(await TradeHttp.SendAsync(next, HttpMethod.Put, $"{Route}/{main}",
            Draft(second, "02", "لوازم تازه", rowVersion: Version(inherited, main))));
        Assert.Equal("02", Group(changed, main).GetProperty("code").GetString());

        using var back = await SignInAsync(first);
        var original = await ListAsync(back);
        Assert.Equal("01", Group(original, main).GetProperty("code").GetString());
        Assert.Equal("لوازم", Group(original, main).GetProperty("title").GetString());
    }

    [Fact]
    public async Task AnotherCompanyNeverReadsOrChangesAGroup_AndViewingIsNotWriting()
    {
        var owner = await ReadyAsync();
        using var ownerClient = await SignInAsync(owner);
        var main = Guid.NewGuid();
        var version = Version(await AddAsync(ownerClient, Draft(owner, "01", "لوازم", main)), main);

        var other = await ReadyAsync();
        using var client = await SignInAsync(other);
        Assert.Equal(0, (await ListAsync(client)).GetProperty("groups").GetArrayLength());
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Route}/{main}/delete",
            new { periodId = other.PeriodId, rowVersion = version }), HttpStatusCode.NotFound);

        var reader = await SeedAsync([StorageCenterEndpoints.GoodsViewPermission]);
        using var readerClient = await SignInAsync(reader);
        await ListAsync(readerClient);
        await RefusedAsync(await TradeHttp.SendAsync(readerClient, HttpMethod.Post, Route,
            Draft(reader, "01", "لوازم", Guid.NewGuid())), HttpStatusCode.Forbidden);
    }
}
