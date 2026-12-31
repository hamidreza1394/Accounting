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

/// <summary>Values of item attributes over the real host and module gate, together with the settings that own them.</summary>
[Collection(TradeHttp.CollectionName)]
public sealed class InventoryAttributeHttpTests : IClassFixture<ModuleProbeApplicationFactory>
{
    private const string Route = "/api/v1/inventory/attributes";
    private const string Values = Route + "/values";
    private const string SettingsRoute = "/api/v1/inventory/settings";

    private static readonly string[] AllPermissions =
    [
        StorageCenterEndpoints.AttributeViewPermission, StorageCenterEndpoints.AttributeCreatePermission,
        StorageCenterEndpoints.AttributeEditPermission, StorageCenterEndpoints.AttributeDeactivatePermission,
        StorageCenterEndpoints.AttributeDeletePermission, InventorySettingsEndpoints.ViewPermission,
        InventorySettingsEndpoints.CreatePermission, InventorySettingsEndpoints.EditPermission,
    ];

    private readonly ModuleProbeApplicationFactory factory;

    public InventoryAttributeHttpTests(ModuleProbeApplicationFactory factory) => this.factory = factory;

    private sealed record Setup(SeededUser User, SeededCompany Company, Guid PeriodId);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<Setup> SeedAsync(string[]? permissions = null, FiscalPeriodStatus status = FiscalPeriodStatus.Open)
    {
        var (user, company, period) = await TradeHttp.SeedAsync(factory, status, permissions ?? AllPermissions);
        var reference = $"attr-ref-{company.Id:N}";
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
                LicensePayload.CurrentFormatVersion, "lic-attributes-1", ModuleProbeApplicationFactory.InstallationId,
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

    /// <summary>Saves settings with one flat attribute (two digits) and one tree attribute (country, then city).</summary>
    private static async Task SaveSettingsAsync(HttpClient client, Setup setup)
    {
        var settings = JsonNode.Parse((await ReadAsync(await client.GetAsync(SettingsRoute, Token))).GetProperty("settings").GetRawText())!;
        settings["attributes"] = JsonNode.Parse("""
            [
              {"title":"رنگ","kind":"numeric","length":2,"isTree":false,"values":[{"title":"مشکی","code":"01"}],"levels":[]},
              {"title":"ساخت","kind":"numeric","length":5,"isTree":true,"values":[],
               "levels":[{"title":"کشور","kind":"numeric","length":2},{"title":"شهر","kind":"numeric","length":3}]}
            ]
            """);
        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, SettingsRoute,
            new { periodId = setup.PeriodId, rowVersion = (string?)null, settings }));
    }

    private static async Task<JsonElement> ListAsync(HttpClient client) => await ReadAsync(await client.GetAsync(Route, Token));

    private static JsonElement Attribute(JsonElement list, string title) =>
        list.GetProperty("attributes").EnumerateArray().Single(x => x.GetProperty("title").GetString() == title);

    private static JsonElement Value(JsonElement list, string title) =>
        list.GetProperty("attributes").EnumerateArray().SelectMany(x => x.GetProperty("values").EnumerateArray())
            .Single(x => x.GetProperty("title").GetString() == title);

    private static object Draft(Setup setup, JsonElement list, string code, string title, Guid? attributeId = null,
        Guid? parentId = null, bool isLastLayer = true, string? external = null) => new
    {
        periodId = setup.PeriodId,
        rowVersion = list.GetProperty("rowVersion").GetString(),
        attributeId,
        parentId,
        code,
        title,
        latinTitle = "",
        externalCode = external,
        note = "",
        isLastLayer,
    };

    private static async Task<JsonElement> AddAsync(HttpClient client, object draft) =>
        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, Values, draft));

    [Fact]
    public async Task ATreeIsBuiltLayerByLayerAndAParentBecomesAGroupUntilItsChildIsRemoved()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        await SaveSettingsAsync(client, setup);
        var list = await ListAsync(client);
        var tree = Attribute(list, "ساخت").GetProperty("id").GetGuid();

        list = await AddAsync(client, Draft(setup, list, "۰۱", "ایران", tree));
        var country = Value(list, "ایران").GetProperty("id").GetGuid();
        Assert.False(Value(list, "ایران").GetProperty("isGroup").GetBoolean());
        list = await AddAsync(client, Draft(setup, list, "001", "تهران", tree, country));
        var city = Value(list, "تهران").GetProperty("id").GetGuid();
        Assert.True(Value(list, "ایران").GetProperty("isGroup").GetBoolean());

        var held = await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Values}/{country}/delete",
            new { periodId = setup.PeriodId, rowVersion = list.GetProperty("rowVersion").GetString() });
        Assert.Equal(HttpStatusCode.Conflict, held.StatusCode);
        list = await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Values}/{city}/delete",
            new { periodId = setup.PeriodId, rowVersion = list.GetProperty("rowVersion").GetString() }));
        Assert.False(Value(list, "ایران").GetProperty("isGroup").GetBoolean());
        var history = await ReadAsync(await client.GetAsync($"{Values}/{country}/history", Token));
        Assert.Contains("ایران", history.GetRawText());
    }

    [Fact]
    public async Task AGroupMarkedByTheUserSurvivesAnEditAndTheRemovalOfItsLastChild()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        await SaveSettingsAsync(client, setup);
        var list = await ListAsync(client);
        var tree = Attribute(list, "ساخت").GetProperty("id").GetGuid();

        list = await AddAsync(client, Draft(setup, list, "01", "ایران", tree, isLastLayer: false));
        var country = Value(list, "ایران").GetProperty("id").GetGuid();
        list = await AddAsync(client, Draft(setup, list, "001", "تهران", tree, country));
        var city = Value(list, "تهران").GetProperty("id").GetGuid();
        list = await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Values}/{country}",
            Draft(setup, list, "01", "ایران نو", isLastLayer: false)));
        list = await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Values}/{city}/delete",
            new { periodId = setup.PeriodId, rowVersion = list.GetProperty("rowVersion").GetString() }));

        Assert.True(Value(list, "ایران نو").GetProperty("isGroup").GetBoolean());
    }

    [Fact]
    public async Task ACodeOrTitleThatBreaksTheStructureIsRefused()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        await SaveSettingsAsync(client, setup);
        var list = await ListAsync(client);
        var colour = Attribute(list, "رنگ").GetProperty("id").GetGuid();
        var black = Value(list, "مشکی").GetProperty("id").GetGuid();
        list = await AddAsync(client, Draft(setup, list, "02", "سفید", colour, external: "CLR-2"));

        foreach (var draft in new[]
        {
            Draft(setup, list, "3", "قرمز", colour),
            Draft(setup, list, "ab", "قرمز", colour),
            Draft(setup, list, "02", "قرمز", colour),
            Draft(setup, list, "03", "سفید", colour),
            Draft(setup, list, "03", "قرمز", colour, external: "clr-2"),
            Draft(setup, list, "03", "قرمز", colour, parentId: black),
            Draft(setup, list, "03", "قرمز"),
        })
        {
            var response = await TradeHttp.SendAsync(client, HttpMethod.Post, Values, draft);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        Assert.Equal(2, Attribute(await ListAsync(client), "رنگ").GetProperty("values").GetArrayLength());
    }

    [Fact]
    public async Task SavingTheSettingsKeepsTheTreeAndTheDetailsAndTheStructureOfAUsedTreeIsFixed()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        await SaveSettingsAsync(client, setup);
        var stale = await ReadAsync(await client.GetAsync(SettingsRoute, Token));
        var list = await ListAsync(client);
        var tree = Attribute(list, "ساخت").GetProperty("id").GetGuid();
        list = await AddAsync(client, Draft(setup, list, "01", "ایران", tree));
        var black = Value(list, "مشکی").GetProperty("id").GetGuid();
        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Values}/{black}/status",
            new { periodId = setup.PeriodId, rowVersion = list.GetProperty("rowVersion").GetString(), status = "suspended" }));

        // The form that was open before the values changed cannot overwrite them.
        var old = await TradeHttp.SendAsync(client, HttpMethod.Put, SettingsRoute, new
        {
            periodId = setup.PeriodId,
            rowVersion = stale.GetProperty("rowVersion").GetString(),
            settings = stale.GetProperty("settings"),
        });
        Assert.Equal(HttpStatusCode.Conflict, old.StatusCode);

        var fresh = await ReadAsync(await client.GetAsync(SettingsRoute, Token));
        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, SettingsRoute, new
        {
            periodId = setup.PeriodId,
            rowVersion = fresh.GetProperty("rowVersion").GetString(),
            settings = fresh.GetProperty("settings"),
        }));
        list = await ListAsync(client);
        Assert.Equal("suspended", Value(list, "مشکی").GetProperty("status").GetString());
        Assert.Equal("01", Value(list, "ایران").GetProperty("code").GetString());

        fresh = await ReadAsync(await client.GetAsync(SettingsRoute, Token));
        var changed = JsonNode.Parse(fresh.GetProperty("settings").GetRawText())!;
        changed["attributes"]![1]!["levels"]![0]!["length"] = 1;
        var refused = await TradeHttp.SendAsync(client, HttpMethod.Put, SettingsRoute,
            new { periodId = setup.PeriodId, rowVersion = fresh.GetProperty("rowVersion").GetString(), settings = changed });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("inventory_attribute_has_values", await refused.Content.ReadAsStringAsync(Token));

        var removed = JsonNode.Parse(fresh.GetProperty("settings").GetRawText())!;
        removed["attributes"]!.AsArray().RemoveAt(1);
        var omitted = await TradeHttp.SendAsync(client, HttpMethod.Put, SettingsRoute,
            new { periodId = setup.PeriodId, rowVersion = fresh.GetProperty("rowVersion").GetString(), settings = removed });
        Assert.Equal(HttpStatusCode.Conflict, omitted.StatusCode);
        Assert.Contains("inventory_attribute_has_values", await omitted.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task WritingNeedsSavedSettingsThePermissionAndTheCurrentVersion()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var early = await TradeHttp.SendAsync(client, HttpMethod.Post, Values,
            new { periodId = setup.PeriodId, rowVersion = "AAAA", code = "01", title = "x" });
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Contains("inventory_settings_not_saved", await early.Content.ReadAsStringAsync(Token));

        await SaveSettingsAsync(client, setup);
        var list = await ListAsync(client);
        var colour = Attribute(list, "رنگ").GetProperty("id").GetGuid();
        await AddAsync(client, Draft(setup, list, "02", "سفید", colour));
        var stale = await TradeHttp.SendAsync(client, HttpMethod.Post, Values, Draft(setup, list, "03", "قرمز", colour));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        var viewer = await SeedAsync([StorageCenterEndpoints.AttributeViewPermission]);
        using var reader = await SignInAsync(viewer);
        var forbidden = await TradeHttp.SendAsync(reader, HttpMethod.Post, Values,
            new { periodId = viewer.PeriodId, rowVersion = "AAAA", code = "01", title = "x" });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [Fact]
    public async Task ANewFiscalPeriodGetsItsOwnCopyOfTheTreeAndTheDetails()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        await SaveSettingsAsync(client, setup);
        var list = await ListAsync(client);
        var tree = Attribute(list, "ساخت").GetProperty("id").GetGuid();
        var colour = Attribute(list, "رنگ").GetProperty("id").GetGuid();
        list = await AddAsync(client, Draft(setup, list, "01", "ایران", tree));
        list = await AddAsync(client, Draft(setup, list, "001", "تهران", tree, Value(list, "ایران").GetProperty("id").GetGuid()));
        await AddAsync(client, Draft(setup, list, "02", "سفید", colour, external: "CLR-2"));
        var oldCountry = Value(list, "ایران").GetProperty("id").GetGuid();

        var next = await factory.WithDatabaseAsync(db => TestData.AddFiscalPeriodAsync(
            db, setup.Company, "next", TradeHttp.End.AddDays(1), TradeHttp.End.AddYears(1), FiscalPeriodStatus.Open));
        await TradeHttp.SelectContextAsync(client, setup.Company.Id, next);
        var inherited = await ReadAsync(await client.GetAsync(SettingsRoute, Token));
        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, SettingsRoute, new
        {
            periodId = next,
            rowVersion = (string?)null,
            copiedFromRowVersion = inherited.GetProperty("copiedFromRowVersion").GetString(),
            settings = inherited.GetProperty("settings"),
        }));

        var copied = await ListAsync(client);
        var country = Value(copied, "ایران").GetProperty("id").GetGuid();
        Assert.NotEqual(oldCountry, country);
        Assert.Equal(country, Value(copied, "تهران").GetProperty("parentId").GetGuid());
        Assert.True(Value(copied, "ایران").GetProperty("isGroup").GetBoolean());
        Assert.Equal("CLR-2", Value(copied, "سفید").GetProperty("externalCode").GetString());
    }

    [Fact]
    public async Task ExcelRowsBuildTheTreeAllTogetherOrNotAtAll()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        await SaveSettingsAsync(client, setup);
        string[] headers = ["عنوان ویژگی", "مسیر والد", "کد", "عنوان فارسی", "عنوان انگلیسی", "کد مرجع خارجی", "وضعیت"];
        byte[] File(params IReadOnlyList<string>[] rows) => WarehouseWorkbook.Write("ویژگی‌ها", headers, rows);
        async Task<HttpResponseMessage> Import(byte[] content) => await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Route}/import",
            new { periodId = setup.PeriodId, rowVersion = (await ListAsync(client)).GetProperty("rowVersion").GetString(), content });

        var broken = await Import(File(
            ["ساخت", "", "01", "ایران", "", "", ""],
            ["ساخت", "ترکیه", "001", "آنکارا", "", "", ""]));
        Assert.Equal(HttpStatusCode.BadRequest, broken.StatusCode);
        Assert.Contains("attributeValue", await broken.Content.ReadAsStringAsync(Token));
        Assert.Empty(Attribute(await ListAsync(client), "ساخت").GetProperty("values").EnumerateArray());

        await ReadAsync(await Import(File(
            ["ساخت", "", "01", "ایران", "Iran", "IR", ""],
            ["ساخت", "ایران", "001", "تهران", "", "", ""])));
        var list = await ListAsync(client);
        Assert.True(Value(list, "ایران").GetProperty("isGroup").GetBoolean());
        Assert.Equal(Value(list, "ایران").GetProperty("id").GetGuid(), Value(list, "تهران").GetProperty("parentId").GetGuid());

        var export = await client.GetAsync($"{Route}/export?id={Value(list, "تهران").GetProperty("id").GetGuid()}", Token);
        var sheet = WarehouseWorkbook.ReadTemplate(await export.Content.ReadAsByteArrayAsync(Token), headers, out _);
        var row = Assert.Single(sheet!);
        Assert.Equal("ایران", row.Item2[1]);
        Assert.Equal("تهران", row.Item2[3]);
    }

    [Fact]
    public async Task EachUserKeepsAColumnLayoutOfTheAttributeList()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        const string layout = Route + "/list-layout";

        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, layout,
            new { companyId = setup.Company.Id, order = new[] { "code", "name" }, hidden = new[] { "ext" } }));

        Assert.Contains("ext", (await ReadAsync(await client.GetAsync(layout, Token))).GetRawText());
    }
}
