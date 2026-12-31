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

/// <summary>Goods over the real host: main-field rules, numbering, links, periods and ownership.</summary>
[Collection(TradeHttp.CollectionName)]
public sealed class InventoryGoodsItemHttpTests : IClassFixture<ModuleProbeApplicationFactory>
{
    private const string Route = "/api/v1/inventory/goods-groups";
    private const string GoodsRoute = "/api/v1/inventory/goods";
    private const string LookupRoute = "/api/v1/inventory/goods-lookups";
    private const string UnitRoute = "/api/v1/inventory/units";
    private const string TaxRoute = "/api/v1/inventory/tax-ids";
    private const string SettingsRoute = "/api/v1/inventory/settings";

    private static readonly string[] AllPermissions =
    [
        StorageCenterEndpoints.GoodsViewPermission, StorageCenterEndpoints.GoodsCreatePermission,
        StorageCenterEndpoints.GoodsEditPermission, StorageCenterEndpoints.GoodsDeactivatePermission,
        StorageCenterEndpoints.GoodsDeletePermission, InventorySettingsEndpoints.ViewPermission,
        InventorySettingsEndpoints.CreatePermission, InventorySettingsEndpoints.EditPermission,
        StorageCenterEndpoints.UnitViewPermission, StorageCenterEndpoints.UnitCreatePermission,
        StorageCenterEndpoints.UnitDeletePermission, StorageCenterEndpoints.TaxIdViewPermission,
        StorageCenterEndpoints.TaxIdCreatePermission, StorageCenterEndpoints.TaxIdDeletePermission,
        StorageCenterEndpoints.AttributeViewPermission, StorageCenterEndpoints.AttributeDeletePermission,
        StorageCenterEndpoints.WarehouseViewPermission, StorageCenterEndpoints.WarehouseCreatePermission,
        StorageCenterEndpoints.WarehouseDeletePermission,
    ];

    private readonly ModuleProbeApplicationFactory factory;

    public InventoryGoodsItemHttpTests(ModuleProbeApplicationFactory factory) => this.factory = factory;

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

    private sealed record Base(Setup Setup, Guid Leaf, Guid Unit, Guid Nature);

    private static async Task<Guid> AddUnitAsync(HttpClient client, Setup setup, string name)
    {
        var response = await TradeHttp.SendAsync(client, HttpMethod.Post, UnitRoute,
            new { periodId = setup.PeriodId, name, shortName = name, dimension = "count" });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Token));
        var units = await ReadAsync(await client.GetAsync(UnitRoute, Token));
        return units.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("name").GetString() == name)
            .GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> LookupsAsync(HttpClient client) =>
        (await ReadAsync(await client.GetAsync(LookupRoute, Token))).GetProperty("items");

    private static JsonElement Lookup(JsonElement items, string title) =>
        items.EnumerateArray().Single(x => x.GetProperty("title").GetString() == title);

    /// <summary>A company with settings, one leaf group, one unit and the built-in natures.</summary>
    private async Task<(Base Data, HttpClient Client)> BaseAsync()
    {
        var setup = await ReadyAsync();
        var client = await SignInAsync(setup);
        var leaf = Guid.NewGuid();
        await AddAsync(client, Draft(setup, "01", "لوازم", leaf));
        var unit = await AddUnitAsync(client, setup, "عدد");
        var nature = Lookup(await LookupsAsync(client), "محصول نهایی").GetProperty("id").GetGuid();
        return (new Base(setup, leaf, unit, nature), client);
    }

    private static JsonObject Item(Base data, string title, Guid? id = null, string? rowVersion = null) => new()
    {
        ["periodId"] = data.Setup.PeriodId,
        ["id"] = id,
        ["rowVersion"] = rowVersion,
        ["groupId"] = data.Leaf,
        ["title"] = title,
        ["kind"] = "goods",
        ["unitId"] = data.Unit,
        ["natureId"] = data.Nature,
        ["valuation"] = "average",
        ["reserveLevel"] = "warehouse",
        ["canBuy"] = true,
    };

    private static async Task<JsonElement> GoodsAsync(HttpClient client) => await ReadAsync(await client.GetAsync(GoodsRoute, Token));

    private static async Task<JsonElement> CreateAsync(HttpClient client, JsonObject item) =>
        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, GoodsRoute, item));

    private static JsonElement One(JsonElement list, Guid id) =>
        list.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == id);

    private static string RowVersion(JsonElement list, Guid id) => One(list, id).GetProperty("rowVersion").GetString()!;

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string route, object body) =>
        TradeHttp.SendAsync(client, HttpMethod.Post, route, body);

    [Fact]
    public async Task AUserWhoCanOnlyDeactivateOrDeleteGoodsStillReadsTheLookups()
    {
        // Both goods screens read the lookups inside Promise.all, so a holder of either write permission
        // reads them too, exactly like the goods and group lists. Neither case holds the view permission:
        // the read must come from the alternative alone.
        foreach (var permissions in new[]
        {
            new[] { StorageCenterEndpoints.GoodsDeactivatePermission },
            new[] { StorageCenterEndpoints.GoodsDeletePermission },
        })
        {
            var reader = await SeedAsync(permissions);
            using var client = await SignInAsync(reader);
            var lookups = await LookupsAsync(client);
            Assert.Contains(lookups.EnumerateArray(), x => x.GetProperty("title").GetString() == "محصول نهایی");
        }
    }

    [Fact]
    public async Task AUnitACombinationUsesIsNotDeleted()
    {
        var (data, client) = await BaseAsync();
        using var _ = client;
        var packed = await AddUnitAsync(client, data.Setup, "بسته");

        var current = await ReadAsync(await client.GetAsync(SettingsRoute, Token));
        var settings = JsonNode.Parse(current.GetProperty("settings").GetRawText())!;
        settings["attributes"] = JsonNode.Parse(
            """[{"title":"رنگ","kind":"numeric","length":2,"isTree":false,"values":[{"title":"سفید","code":"01"}]}]""");
        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, SettingsRoute, new
        {
            periodId = data.Setup.PeriodId,
            rowVersion = current.GetProperty("rowVersion").GetString(),
            settings,
        }));

        var attribute = (await GoodsAsync(client)).GetProperty("attributes")[0];
        var white = attribute.GetProperty("values")[0].GetProperty("id").GetGuid();
        var id = Guid.NewGuid();
        var item = Item(data, "کیف", id);
        item["variants"] = new JsonObject
        {
            ["attributes"] = new JsonArray(new JsonObject
            {
                ["attributeId"] = attribute.GetProperty("id").GetGuid(),
                ["values"] = new JsonArray(white),
            }),
            ["combinations"] = new JsonArray(new JsonObject
            {
                ["values"] = new JsonArray(white),
                ["status"] = (int)InventoryGoodsStatus.Suspended,
                ["unitId"] = packed,
            }),
        };
        await CreateAsync(client, item);

        var units = await ReadAsync(await client.GetAsync(UnitRoute, Token));
        await RefusedAsync(await PostAsync(client, $"{UnitRoute}/{packed}/delete",
            new
            {
                periodId = data.Setup.PeriodId,
                rowVersion = units.GetProperty("items").EnumerateArray()
                    .Single(x => x.GetProperty("id").GetGuid() == packed).GetProperty("rowVersion").GetString(),
            }),
            HttpStatusCode.Conflict, "inventory_unit_in_use");
    }

    [Fact]
    public async Task AttributesMakeCombinations_AndAChosenValueCanNoLongerBeDeleted()
    {
        var (data, client) = await BaseAsync();
        using var _ = client;
        var current = await ReadAsync(await client.GetAsync(SettingsRoute, Token));
        var settings = JsonNode.Parse(current.GetProperty("settings").GetRawText())!;
        settings["attributes"] = JsonNode.Parse(
            """[{"title":"رنگ","kind":"numeric","length":2,"isTree":false,"values":[{"title":"سفید","code":"01"},{"title":"مشکی","code":"02"}]}]""");
        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, SettingsRoute, new
        {
            periodId = data.Setup.PeriodId,
            rowVersion = current.GetProperty("rowVersion").GetString(),
            settings,
        }));

        var attribute = (await GoodsAsync(client)).GetProperty("attributes")[0];
        var attributeId = attribute.GetProperty("id").GetGuid();
        var white = attribute.GetProperty("values")[0].GetProperty("id").GetGuid();
        var black = attribute.GetProperty("values")[1].GetProperty("id").GetGuid();
        var id = Guid.NewGuid();
        var item = Item(data, "کیف", id);
        item["variants"] = new JsonObject
        {
            ["attributes"] = new JsonArray(new JsonObject
            {
                ["attributeId"] = attributeId,
                ["values"] = new JsonArray(black, white),
            }),
            ["combinations"] = new JsonArray(
                new JsonObject { ["values"] = new JsonArray(black), ["status"] = (int)InventoryGoodsStatus.Inactive },
                new JsonObject { ["values"] = new JsonArray(white), ["status"] = (int)InventoryGoodsStatus.Active }),
        };
        var list = await CreateAsync(client, item);

        var variants = One(list, id).GetProperty("variants");
        Assert.Equal([white, black], variants.GetProperty("attributes")[0].GetProperty("values").EnumerateArray().Select(x => x.GetGuid()));
        Assert.Equal(black, Assert.Single(variants.GetProperty("combinations").EnumerateArray()).GetProperty("values")[0].GetGuid());

        // A save that says nothing about attributes keeps them.
        var renamed = await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{GoodsRoute}/{id}",
            Item(data, "کیف چرمی", rowVersion: RowVersion(list, id))));
        Assert.Equal(1, One(renamed, id).GetProperty("variants").GetProperty("attributes").GetArrayLength());

        var unknown = Item(data, "ساک", Guid.NewGuid());
        unknown["variants"] = new JsonObject
        {
            ["attributes"] = new JsonArray(new JsonObject { ["attributeId"] = Guid.NewGuid(), ["values"] = new JsonArray() }),
            ["combinations"] = new JsonArray(),
        };
        await RefusedAsync(await PostAsync(client, GoodsRoute, unknown), HttpStatusCode.BadRequest);

        const string attributeRoute = "/api/v1/inventory/attributes";
        var values = await ReadAsync(await client.GetAsync(attributeRoute, Token));
        var chosen = values.GetProperty("attributes")[0].GetProperty("values")[0].GetProperty("id").GetGuid();
        await RefusedAsync(await PostAsync(client, $"{attributeRoute}/values/{chosen}/delete",
            new { periodId = data.Setup.PeriodId, rowVersion = values.GetProperty("rowVersion").GetString() }),
            HttpStatusCode.Conflict, "inventory_attribute_value_used");

        current = await ReadAsync(await client.GetAsync(SettingsRoute, Token));
        var without = JsonNode.Parse(current.GetProperty("settings").GetRawText())!;
        without["attributes"]![0]!["values"]!.AsArray().RemoveAt(1);
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, SettingsRoute, new
        {
            periodId = data.Setup.PeriodId,
            rowVersion = current.GetProperty("rowVersion").GetString(),
            settings = without,
        }), HttpStatusCode.Conflict, "inventory_attribute_locked");
    }

    [Fact]
    public async Task PicturesAndAttachmentsLiveInTheFileStore_AndOneOfThePicturesIsTheMainOne()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var (data, client) = await BaseAsync();
        using var _ = client;
        var id = Guid.NewGuid();
        await CreateAsync(client, Item(data, "کیف", id));
        var files = $"{GoodsRoute}/{id}/files";
        var picture = Picture();
        object Body(string name, byte[] content, bool isImage, Guid? upload = null) =>
            new { periodId = data.Setup.PeriodId, name, content, isImage, uploadId = upload };
        async Task<List<JsonElement>> ListAsync() =>
            (await ReadAsync(await client.GetAsync(files, Token))).EnumerateArray().ToList();

        // A picture must really be one; a text file may only be an attachment.
        await RefusedAsync(await PostAsync(client, files, Body("a.txt", "متن"u8.ToArray(), true)), HttpStatusCode.BadRequest);
        var first = Guid.NewGuid();
        await ReadAsync(await PostAsync(client, files, Body("front.png", picture, true, first)));
        var second = Guid.NewGuid();
        await ReadAsync(await PostAsync(client, files, Body("back.png", picture, true, second)));
        await ReadAsync(await PostAsync(client, files, Body("manual.txt", "متن"u8.ToArray(), false)));
        var list = await ListAsync();
        Assert.Equal(3, list.Count);
        Assert.Equal(first, list.Single(x => x.GetProperty("isPrimary").GetBoolean()).GetProperty("id").GetGuid());

        var shown = await client.GetAsync($"{files}/{first}", Token);
        Assert.Equal("image/png", shown.Content.Headers.ContentType?.MediaType);
        Assert.Equal(picture, await shown.Content.ReadAsByteArrayAsync(Token));
        // The picture strip asks for a small copy; its longest side is at most 160 pixels.
        var wide = Guid.NewGuid();
        await ReadAsync(await PostAsync(client, files, Body("wide.png", Picture(640, 320), true, wide)));
        var thumbnail = await (await client.GetAsync($"{files}/{wide}?thumb=true", Token)).Content.ReadAsByteArrayAsync(Token);
        using (var small = SkiaSharp.SKBitmap.Decode(thumbnail))
        {
            Assert.Equal((160, 80), (small.Width, small.Height));
        }

        await ReadAsync(await PostAsync(client, $"{files}/{wide}/delete", new { periodId = data.Setup.PeriodId }));
        await factory.WithDatabaseAsync(async db =>
            Assert.NotNull((await db.InventoryGoodsFiles.SingleAsync(x => x.Id == first, Token)).StoredFileId));

        await ReadAsync(await PostAsync(client, $"{files}/{second}/primary", new { periodId = data.Setup.PeriodId }));
        Assert.Equal(second, (await ListAsync()).Single(x => x.GetProperty("isPrimary").GetBoolean()).GetProperty("id").GetGuid());

        // A replacement keeps the place and the main mark of the picture it replaces.
        var edited = Guid.NewGuid();
        await ReadAsync(await PostAsync(client, files,
            new { periodId = data.Setup.PeriodId, name = "back.png", content = picture, isImage = true, uploadId = edited, replaces = second }));
        Assert.Equal(edited, (await ListAsync()).Single(x => x.GetProperty("isPrimary").GetBoolean()).GetProperty("id").GetGuid());
        second = edited;

        // Removing the main picture hands the mark on; sending the old upload again brings nothing back.
        var delete = new { periodId = data.Setup.PeriodId };
        await ReadAsync(await PostAsync(client, $"{files}/{second}/delete", delete));
        await ReadAsync(await PostAsync(client, $"{files}/{second}/delete", delete));
        await ReadAsync(await PostAsync(client, files, Body("back.png", picture, true, second)));
        list = await ListAsync();
        Assert.Equal(2, list.Count);
        Assert.Equal(first, list.Single(x => x.GetProperty("isPrimary").GetBoolean()).GetProperty("id").GetGuid());
        await RefusedAsync(await client.GetAsync($"{files}/{second}", Token), HttpStatusCode.NotFound);
        await RefusedAsync(await client.GetAsync($"{GoodsRoute}/{Guid.NewGuid()}/files", Token), HttpStatusCode.NotFound);

        // Another company of the same deployment sees neither the item nor its files.
        var other = await SeedAsync();
        using var stranger = await SignInAsync(other);
        await RefusedAsync(await stranger.GetAsync($"{files}/{first}", Token), HttpStatusCode.NotFound);
    }

    private static byte[] Picture(int width = 4, int height = 4)
    {
        using var bitmap = new SkiaSharp.SKBitmap(width, height);
        bitmap.Erase(SkiaSharp.SKColors.Teal);
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    [Fact]
    public async Task ABarcodeBelongsToOneItem_AndIsKeptByASenderThatSaysNothingAboutBarcodes()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var (data, client) = await BaseAsync();
        using var _ = client;
        static JsonObject Stock(params (string Code, bool IsDefault)[] codes) => JsonSerializer.SerializeToNode(new
        {
            units = Array.Empty<object>(),
            warehouses = Array.Empty<object>(),
            factors = Array.Empty<object>(),
            barcodes = codes.Select(x => new { code = x.Code, isDefault = x.IsDefault, isActive = true }),
        })!.AsObject();

        var id = Guid.NewGuid();
        var item = Item(data, "کیف", id);
        item["stock"] = Stock(("626 1", true));
        await RefusedAsync(await PostAsync(client, GoodsRoute, item.DeepClone()), HttpStatusCode.BadRequest);
        item["stock"] = Stock(("A-1", true), ("a-1", false));
        await RefusedAsync(await PostAsync(client, GoodsRoute, item.DeepClone()), HttpStatusCode.BadRequest);
        item["stock"] = Stock(("A-1", true), ("B-2", true));
        await RefusedAsync(await PostAsync(client, GoodsRoute, item.DeepClone()), HttpStatusCode.BadRequest);
        item["stock"] = Stock(("A-1", true), ("B-2", false));
        var list = await CreateAsync(client, item);
        Assert.Equal(2, One(list, id).GetProperty("stock").GetProperty("barcodes").GetArrayLength());

        var other = Item(data, "کفش", Guid.NewGuid());
        other["stock"] = Stock(("a-1", true));
        await RefusedAsync(await PostAsync(client, GoodsRoute, other), HttpStatusCode.Conflict, "inventory_goods_barcode_taken");

        var update = Item(data, "کیف چرم", rowVersion: One(list, id).GetProperty("rowVersion").GetString());
        var stock = Stock();
        stock.Remove("barcodes");
        update["stock"] = stock;
        list = await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{GoodsRoute}/{id}", update));
        Assert.Equal(2, One(list, id).GetProperty("stock").GetProperty("barcodes").GetArrayLength());
    }

    [Fact]
    public async Task ABarcodePatternIsCheckedAndKept_AndAnItemTakesOnlyAnActiveOne()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var (data, client) = await BaseAsync();
        using var _ = client;
        const string route = "/api/v1/inventory/goods-lookups";
        var periodId = Item(data, "کیف")["periodId"]!.DeepClone();
        var id = Guid.NewGuid();
        JsonObject Pattern(Guid entry, string title, string code, params (int From, int To)[] values) => new()
        {
            ["periodId"] = periodId.DeepClone(),
            ["id"] = entry,
            ["kind"] = "barcode-pattern",
            ["title"] = title,
            ["pattern"] = JsonSerializer.SerializeToNode(new
            {
                code,
                once = false,
                parts = new[] { new { length = 12, kind = "spec", spec = "کد کالا" } },
                values = values.Select(x => new { type = "توضیحات", from = x.From, to = x.To }),
            }),
        };

        await RefusedAsync(await PostAsync(client, route, Pattern(id, "اول", "001", (1, 13))), HttpStatusCode.BadRequest);
        await RefusedAsync(await PostAsync(client, route, Pattern(id, "اول", "001", (1, 4), (4, 6))), HttpStatusCode.BadRequest);
        var list = await ReadAsync(await PostAsync(client, route, Pattern(id, "اول", "001", (5, 6), (1, 4))));
        var stored = list.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == id);
        Assert.Equal("001", stored.GetProperty("pattern").GetProperty("code").GetString());
        await RefusedAsync(await PostAsync(client, route, Pattern(Guid.NewGuid(), "دوم", "001")),
            HttpStatusCode.Conflict, "inventory_goods_lookup_taken");

        var goodsId = Guid.NewGuid();
        var item = Item(data, "کیف", goodsId);
        item["stock"] = JsonSerializer.SerializeToNode(new
        {
            units = Array.Empty<object>(),
            warehouses = Array.Empty<object>(),
            factors = Array.Empty<object>(),
            patterns = new[] { Guid.NewGuid() },
        });
        await RefusedAsync(await PostAsync(client, GoodsRoute, item.DeepClone()), HttpStatusCode.Conflict, "inventory_goods_link_inactive");
        var offId = Guid.NewGuid();
        var added = await ReadAsync(await PostAsync(client, route, Pattern(offId, "خاموش", "002")));
        var off = Pattern(offId, "خاموش", "002");
        off["isActive"] = false;
        off["rowVersion"] = added.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == offId).GetProperty("rowVersion").GetString();
        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{route}/{offId}", off));
        item["stock"]!["patterns"] = new JsonArray(offId.ToString());
        await RefusedAsync(await PostAsync(client, GoodsRoute, item.DeepClone()), HttpStatusCode.Conflict, "inventory_goods_link_inactive");
        item["stock"]!["patterns"] = new JsonArray(id.ToString());
        var goods = await CreateAsync(client, item);
        Assert.Equal(id, One(goods, goodsId).GetProperty("stock").GetProperty("patterns")[0].GetGuid());
    }

    [Fact]
    public async Task SubstitutesAndNotesAreCheckedAndKept()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var (data, client) = await BaseAsync();
        using var _ = client;
        var first = Guid.NewGuid();
        await CreateAsync(client, Item(data, "کیف", first));
        var second = Guid.NewGuid();
        var item = Item(data, "کوله", second);
        JsonNode Stock(Guid substitute, decimal ratio, decimal? minimum = null) => JsonSerializer.SerializeToNode(new
        {
            units = Array.Empty<object>(),
            warehouses = Array.Empty<object>(),
            factors = Array.Empty<object>(),
            substitutes = new[] { new { goodsId = substitute, priority = 1, ratio, reverse = true } },
            reorders = minimum is null ? [] : new[] { new { centerId = Guid.NewGuid(), minimum, maximum = 5m } },
            notes = new[] { new { title = "بسته‌بندی", text = "خشک نگه دارید", pinned = true } },
        })!;

        item["stock"] = Stock(second, 1);
        await RefusedAsync(await PostAsync(client, GoodsRoute, item.DeepClone()), HttpStatusCode.Conflict, "inventory_goods_link_inactive");
        item["stock"] = Stock(first, 0);
        await RefusedAsync(await PostAsync(client, GoodsRoute, item.DeepClone()), HttpStatusCode.BadRequest);
        item["stock"] = Stock(first, 1, minimum: 9);
        await RefusedAsync(await PostAsync(client, GoodsRoute, item.DeepClone()), HttpStatusCode.BadRequest);
        item["stock"] = Stock(first, 1, minimum: 1);
        await RefusedAsync(await PostAsync(client, GoodsRoute, item.DeepClone()), HttpStatusCode.Conflict, "inventory_goods_link_inactive");
        item["stock"] = Stock(first, 2);
        var list = await CreateAsync(client, item);
        var stock = One(list, second).GetProperty("stock");
        Assert.Equal(first, stock.GetProperty("substitutes")[0].GetProperty("goodsId").GetGuid());
        Assert.Equal("بسته‌بندی", stock.GetProperty("notes")[0].GetProperty("title").GetString());
    }

    [Fact]
    public void ASubstituteMayRepeatOnlyForAnotherCombination()
    {
        var (item, red) = (Guid.NewGuid(), Guid.NewGuid());
        string? Check(params Guid[]?[] combinations) => new Domain.InventoryGoodsStock([], [], [], null,
            Substitutes: combinations.Select(x => new Domain.InventoryGoodsSubstitute(item, 1, 1, false, x)).ToList()).Invalid(Guid.NewGuid());

        Assert.Null(Check(null, [red]));
        Assert.NotNull(Check([red], [red]));
        Assert.NotNull(Check(Array.Empty<Guid>()));
    }

    [Fact]
    public async Task AFormulaNeverMakesAnItemFromItself()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var (data, client) = await BaseAsync();
        using var _ = client;
        static JsonNode Stock(Guid component) => JsonSerializer.SerializeToNode(new
        {
            units = Array.Empty<object>(),
            warehouses = Array.Empty<object>(),
            factors = Array.Empty<object>(),
            formulas = new[] { new { code = "1", title = "اصلی", @base = 1, items = new[] { new { goodsId = component, quantity = 2 } } } },
        })!;
        var part = Guid.NewGuid();
        await CreateAsync(client, Item(data, "پارچه", part));
        var made = Guid.NewGuid();
        var item = Item(data, "کیف", made);
        item["stock"] = Stock(made);
        await RefusedAsync(await PostAsync(client, GoodsRoute, item.DeepClone()), HttpStatusCode.Conflict, "inventory_goods_formula_cycle");
        item["stock"] = Stock(part);
        var list = await CreateAsync(client, item);
        Assert.Equal(part, One(list, made).GetProperty("stock").GetProperty("formulas")[0].GetProperty("items")[0].GetProperty("goodsId").GetGuid());

        var update = Item(data, "پارچه", rowVersion: One(list, part).GetProperty("rowVersion").GetString());
        update["stock"] = Stock(made);
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{GoodsRoute}/{part}", update),
            HttpStatusCode.Conflict, "inventory_goods_formula_cycle");
    }

    [Fact]
    public async Task CurrenciesAreKeptAndNeedOneActiveDefault()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var (data, client) = await BaseAsync();
        using var _ = client;
        var id = Guid.NewGuid();
        var created = await CreateAsync(client, Item(data, "کالای ارزی", id));
        var lookups = await ReadAsync(await client.GetAsync("/api/v1/inventory/goods-lookups", TestContext.Current.CancellationToken));
        var currency = lookups.GetProperty("items").EnumerateArray()
            .First(x => x.GetProperty("kind").GetString() == "currency").GetProperty("id").GetGuid();

        JsonObject Body(bool isDefault, Guid currencyId)
        {
            var body = Item(data, "کالای ارزی", id);
            body["rowVersion"] = One(created, id).GetProperty("rowVersion").GetString();
            body["stock"] = JsonSerializer.SerializeToNode(new
            {
                units = Array.Empty<object>(),
                warehouses = Array.Empty<object>(),
                factors = Array.Empty<object>(),
                currency = new
                {
                    enabled = true,
                    perCombination = false,
                    rows = new[] { new { currencyId, isDefault, isActive = true, warehouse = true, sale = false } },
                    combinations = Array.Empty<object>(),
                },
            });
            return body;
        }

        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{GoodsRoute}/{id}", Body(false, currency)), HttpStatusCode.BadRequest);
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{GoodsRoute}/{id}", Body(true, Guid.NewGuid())), HttpStatusCode.Conflict);
        var saved = await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{GoodsRoute}/{id}", Body(true, currency)));
        Assert.Equal(currency, One(saved, id).GetProperty("stock").GetProperty("currency").GetProperty("rows")[0].GetProperty("currencyId").GetGuid());

        // Changing only the currencies is still a change someone made.
        var history = await ReadAsync(await client.GetAsync($"{GoodsRoute}/{id}/history", TestContext.Current.CancellationToken));
        Assert.Contains("ارزها", history.GetRawText());
    }

    [Fact]
    public async Task WarehousesAreAllocatedToSeveralItemsAtOnce()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var (data, client) = await BaseAsync();
        using var _ = client;
        var (first, second, warehouse) = (Guid.NewGuid(), Guid.NewGuid(), Guid.Empty);
        await CreateAsync(client, Item(data, "کالای یک", first));
        await CreateAsync(client, Item(data, "کالای دو", second));
        await factory.WithDatabaseAsync(async db =>
        {
            var row = new Domain.Warehouse
            {
                TenantId = db.InventoryGoodsItems.Where(x => x.CompanyId == data.Setup.Company.Id).Select(x => x.TenantId).First(),
                CompanyId = data.Setup.Company.Id,
                Code = "1",
                Name = "مرکزی",
                NormalizedName = "مرکزی",
            };
            db.Warehouses.Add(row);
            await db.SaveChangesAsync();
            warehouse = row.Id;
        });

        Task<HttpResponseMessage> Allocate(Guid id) => TradeHttp.SendAsync(client, HttpMethod.Post, $"{GoodsRoute}/allocate-warehouses",
            new { periodId = data.Setup.PeriodId, goodsIds = new[] { first, second }, warehouseIds = new[] { id } });

        await RefusedAsync(await Allocate(Guid.NewGuid()), HttpStatusCode.Conflict);
        await ReadAsync(await Allocate(warehouse));
        var list = await ReadAsync(await Allocate(warehouse));

        foreach (var id in new[] { first, second })
        {
            Assert.Equal(warehouse, One(list, id).GetProperty("stock").GetProperty("warehouses").EnumerateArray().Single()
                .GetProperty("warehouseId").GetGuid());
        }
    }

    [Fact]
    public async Task ASaleStopNeedsAReasonAndIsLiftedWhenSwitchedOff()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var (data, client) = await BaseAsync();
        using var _ = client;
        var id = Guid.NewGuid();
        var current = await CreateAsync(client, Item(data, "کالای متوقف", id));

        JsonObject Body(bool on, string reason, string? until)
        {
            var body = Item(data, "کالای متوقف", id);
            body["rowVersion"] = One(current, id).GetProperty("rowVersion").GetString();
            body["stock"] = JsonSerializer.SerializeToNode(new
            {
                units = Array.Empty<object>(),
                warehouses = Array.Empty<object>(),
                factors = Array.Empty<object>(),
                saleStop = new { on, reason, until },
            });
            return body;
        }

        Task<HttpResponseMessage> PutAsync(JsonObject body) => TradeHttp.SendAsync(client, HttpMethod.Put, $"{GoodsRoute}/{id}", body);

        await RefusedAsync(await PutAsync(Body(true, "", null)), HttpStatusCode.BadRequest);
        await RefusedAsync(await PutAsync(Body(true, "مشکل کیفی", "2000-01-01")), HttpStatusCode.BadRequest);
        current = await ReadAsync(await PutAsync(Body(true, "مشکل کیفی", null)));
        Assert.Equal("مشکل کیفی", One(current, id).GetProperty("stock").GetProperty("saleStop").GetProperty("reason").GetString());
        current = await ReadAsync(await PutAsync(Body(false, "", null)));
        Assert.Equal(JsonValueKind.Null, One(current, id).GetProperty("stock").GetProperty("saleStop").ValueKind);
    }

    [Fact]
    public async Task SalesOfSeveralItemsAreStoppedAndResumedTogether()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var (data, client) = await BaseAsync();
        using var _ = client;
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        var sellable = Item(data, "کالای یک", first);
        sellable["canSell"] = true;
        await CreateAsync(client, sellable);
        await CreateAsync(client, Item(data, "کالای دو", second));

        Task<HttpResponseMessage> Stop(bool on, string reason, params Guid[] ids) => TradeHttp.SendAsync(client, HttpMethod.Post,
            $"{GoodsRoute}/sale-stop", new { periodId = data.Setup.PeriodId, goodsIds = ids, on, reason, until = (string?)null });

        await RefusedAsync(await Stop(true, "  ", first), HttpStatusCode.BadRequest);
        // One item that cannot be sold refuses the whole request.
        await RefusedAsync(await Stop(true, "مشکل کیفی", first, second), HttpStatusCode.Conflict);
        var list = await GoodsAsync(client);
        Assert.DoesNotContain("مشکل کیفی", list.GetRawText());

        list = await ReadAsync(await Stop(true, "مشکل کیفی", first));
        Assert.Equal("مشکل کیفی", One(list, first).GetProperty("stock").GetProperty("saleStop").GetProperty("reason").GetString());

        list = await ReadAsync(await Stop(false, "", first, second));
        Assert.Equal(JsonValueKind.Null, One(list, first).GetProperty("stock").GetProperty("saleStop").ValueKind);
        var history = await ReadAsync(await client.GetAsync($"{GoodsRoute}/{first}/history", TestContext.Current.CancellationToken));
        Assert.Contains("توقف فروش", history.GetRawText());
    }

    [Fact]
    public async Task ACombinationTaxIdMustExist()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var (data, client) = await BaseAsync();
        using var _ = client;
        var id = Guid.NewGuid();
        var created = await CreateAsync(client, Item(data, "کالای مالیاتی", id));
        var body = Item(data, "کالای مالیاتی", id);
        body["rowVersion"] = One(created, id).GetProperty("rowVersion").GetString();
        body["stock"] = JsonSerializer.SerializeToNode(new
        {
            units = Array.Empty<object>(),
            warehouses = Array.Empty<object>(),
            factors = Array.Empty<object>(),
            combinationTaxes = new { enabled = true, rows = new[] { new { combination = new[] { Guid.NewGuid() }, taxId = Guid.NewGuid() } } },
        });
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{GoodsRoute}/{id}", body), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task TheSubsidiaryAccountIsKeptAndItsCodeIsDigits()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var (data, client) = await BaseAsync();
        using var _ = client;
        var id = Guid.NewGuid();
        var created = await CreateAsync(client, Item(data, "کالای تفصیلی", id));
        var body = Item(data, "کالای تفصیلی", id);
        body["rowVersion"] = One(created, id).GetProperty("rowVersion").GetString();
        JsonNode? Stock(string code) => JsonSerializer.SerializeToNode(new
        {
            units = Array.Empty<object>(),
            warehouses = Array.Empty<object>(),
            factors = Array.Empty<object>(),
            subsidiary = new { code, title = "حساب کالا" },
        });
        body["stock"] = Stock("12a");
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{GoodsRoute}/{id}", body), HttpStatusCode.BadRequest);
        body["stock"] = Stock("1204");
        using var saved = await TradeHttp.SendAsync(client, HttpMethod.Put, $"{GoodsRoute}/{id}", body);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Contains("1204", await saved.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MessagesAreKeptWithTheirWriterAndGroupingsMustExist()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var (data, client) = await BaseAsync();
        using var _ = client;
        var id = Guid.NewGuid();
        var created = await CreateAsync(client, Item(data, "کالای گفتگو", id));
        var period = Item(data, "کالای گفتگو", id)["periodId"]!.GetValue<Guid>();
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, $"{GoodsRoute}/{id}/messages",
            new JsonObject { ["periodId"] = period, ["text"] = " " }), HttpStatusCode.BadRequest);
        using var sent = await TradeHttp.SendAsync(client, HttpMethod.Post, $"{GoodsRoute}/{id}/messages",
            new JsonObject { ["periodId"] = period, ["text"] = "لطفاً موجودی بررسی شود" });
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Contains("لطفاً موجودی بررسی شود", JsonDocument.Parse(await sent.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.EnumerateArray().Single()
            .GetProperty("changes")[0].GetProperty("new").GetString());

        var body = Item(data, "کالای گفتگو", id);
        body["rowVersion"] = One(created, id).GetProperty("rowVersion").GetString();
        body["stock"] = JsonSerializer.SerializeToNode(new
        {
            units = Array.Empty<object>(),
            warehouses = Array.Empty<object>(),
            factors = Array.Empty<object>(),
            groupings = new[] { Guid.NewGuid() },
        });
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{GoodsRoute}/{id}", body), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task AnExcelFileCreatesAllItsItemsOrNone()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var (data, client) = await BaseAsync();
        using var _ = client;
        var seed = Guid.NewGuid();
        var list = await CreateAsync(client, Item(data, "نمونه", seed));
        var code = One(list, seed).GetProperty("code").GetString()!;
        // The template takes the group's code; an item's code is the group's followed by its serial.
        var groupCode = code[..^One(list, seed).GetProperty("serial").GetString()!.Length].TrimEnd('-', '.', '/', ' ');
        var unit = list.GetProperty("units").EnumerateArray()
            .Single(x => x.GetProperty("id").GetGuid() == One(list, seed).GetProperty("unitId").GetGuid()).GetProperty("title").GetString()!;

        using var template = await client.GetAsync($"{GoodsRoute}/import-template", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, template.StatusCode);
        var bytes = await template.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        var headers = new[]
        {
            "کد گروه (لایهٔ آخر)", "عنوان", "عنوان انگلیسی", "واحد سنجش", "ماهیت کالا", "کالا یا خدمت",
            "خریدنی (بله/خیر)", "فروختنی (بله/خیر)", "ساختنی (بله/خیر)", "کد مرجع خارجی", "شماره فنی", "شرح",
            "بارکد", "کد مالیاتی",
        };
        Assert.NotNull(Infrastructure.Inventory.WarehouseWorkbook.ReadTemplate(bytes, headers, out var wrong));
        Assert.False(wrong);

        object Body(params string[][] rows) => Request(false, [], rows);
        object Request(bool preview, int[] skip, params string[][] rows) => new
        {
            periodId = Item(data, "x")["periodId"]!.GetValue<Guid>(),
            content = Infrastructure.Inventory.WarehouseWorkbook.Write("کالاها", headers, rows),
            preview,
            skip,
        };
        string[] Row(string title, string group) => [group, title, "", unit, "ماده اولیه", "", "بله", "", "", "", "", "", "", ""];

        await RefusedAsync(await PostAsync(client, $"{GoodsRoute}/import", Body(Row("یک", groupCode), Row("دو", "999999"))), HttpStatusCode.BadRequest);
        var preview = await ReadAsync(await PostAsync(client, $"{GoodsRoute}/import",
            Request(true, [], Row("یک", groupCode), Row("یک", "999999"), Row("دو", groupCode))));
        var problems = preview.GetProperty("rows").EnumerateArray().Select(x => x.GetProperty("problem").GetString()).ToList();
        Assert.Equal([true, false, true], problems.Select(x => x is null));

        var barcoded = Row("دو", groupCode);
        barcoded[12] = "6260000000017";
        var imported = await ReadAsync(await PostAsync(client, $"{GoodsRoute}/import",
            Request(false, [3], Row("یک", groupCode), Row("خراب", "999999"), barcoded)));
        // The preview kept nothing, and the skipped row is not created.
        Assert.Equal(3, imported.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task StockDetailsAreKept_AndTheirUnitAndWarehouseAreThenInUse()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var (data, client) = await BaseAsync();
        using var _ = client;
        var box = await AddUnitAsync(client, data.Setup, "جعبه");
        const string warehouses = "/api/v1/inventory/warehouses";
        await ReadAsync(await PostAsync(client, warehouses, new { periodId = data.Setup.PeriodId, name = "انبار مرکزی" }));
        var warehouse = (await GoodsAsync(client)).GetProperty("warehouses")[0].GetProperty("id").GetGuid();
        var factor = (await ReadAsync(await PostAsync(client, LookupRoute, new
        {
            periodId = data.Setup.PeriodId, id = Guid.NewGuid(), rowVersion = "", kind = "control-factor", title = "سری ساخت", isActive = true,
        }))).GetProperty("items").EnumerateArray().Single(x => x.GetProperty("kind").GetString() == "control-factor")
            .GetProperty("id").GetGuid();

        JsonObject Stock(object units, object? policy = null) => JsonSerializer.SerializeToNode(new
        {
            units,
            warehouses = new[] { new { warehouseId = warehouse, status = 0 } },
            factors = new[] { new { factorId = factor, priority = 1, affectsPrice = true, inStocktaking = false, optionalInDraft = false } },
            policy,
        })!.AsObject();
        object Unit(Guid unit, decimal ratio) => new { unitId = unit, factor = ratio, weight = 1.5m, isDefault = true };

        var id = Guid.NewGuid();
        var item = Item(data, "کیف", id);
        // The main unit is not its own further unit, and a ratio is more than zero.
        item["stock"] = Stock(new[] { Unit(data.Unit, 12) });
        await RefusedAsync(await PostAsync(client, GoodsRoute, item.DeepClone()), HttpStatusCode.BadRequest);
        item["stock"] = Stock(new[] { Unit(box, 0) });
        await RefusedAsync(await PostAsync(client, GoodsRoute, item.DeepClone()), HttpStatusCode.BadRequest);
        item["stock"] = Stock(new[] { Unit(Guid.NewGuid(), 12) });
        await RefusedAsync(await PostAsync(client, GoodsRoute, item.DeepClone()), HttpStatusCode.Conflict, "inventory_goods_link_inactive");

        item["stock"] = Stock(new[] { Unit(box, 12) },
            new { negative = 1, belowMinimum = 1, aboveMaximum = 1, expired = 2, level = 1, checkBackdated = true });
        var list = await CreateAsync(client, item);
        var stored = One(list, id).GetProperty("stock");
        Assert.Equal(12, stored.GetProperty("units")[0].GetProperty("factor").GetDecimal());
        Assert.Equal(warehouse, stored.GetProperty("warehouses")[0].GetProperty("warehouseId").GetGuid());
        Assert.Equal(1, stored.GetProperty("policy").GetProperty("negative").GetInt32());

        // A save that says nothing about stock keeps it.
        list = await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{GoodsRoute}/{id}",
            Item(data, "کیف نو", rowVersion: RowVersion(list, id))));
        Assert.Equal(1, One(list, id).GetProperty("stock").GetProperty("units").GetArrayLength());

        var history = (await ReadAsync(await client.GetAsync($"{GoodsRoute}/{id}/history", Token))).ToString();
        Assert.Contains("واحدهای فرعی", history);

        var units = await ReadAsync(await client.GetAsync("/api/v1/inventory/units", Token));
        await RefusedAsync(await PostAsync(client, $"/api/v1/inventory/units/{box}/delete",
            new { periodId = data.Setup.PeriodId, rowVersion = VersionOf(units, box) }),
            HttpStatusCode.Conflict, "inventory_unit_in_use");
        var warehouseList = await ReadAsync(await client.GetAsync(warehouses, Token));
        await RefusedAsync(await PostAsync(client, $"{warehouses}/{warehouse}/delete",
            new { periodId = data.Setup.PeriodId, rowVersion = VersionOf(warehouseList, warehouse) }),
            HttpStatusCode.Conflict, "storage_warehouse_in_use");
    }

    private static string VersionOf(JsonElement list, Guid id) => list.GetProperty("items").EnumerateArray()
        .Single(x => x.GetProperty("id").GetGuid() == id).GetProperty("rowVersion").GetString()!;

    [Fact]
    public async Task GoodsAreNumberedInTheirGroup_AndTheGroupAndUnitAreThenInUse()
    {
        var (data, client) = await BaseAsync();
        using var _ = client;
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();

        await CreateAsync(client, Item(data, "کيف چرمي", first));
        var list = await CreateAsync(client, Item(data, "کیف پارچه‌ای", second));
        Assert.Equal("01-0001", One(list, first).GetProperty("code").GetString());
        Assert.Equal("کیف چرمی", One(list, first).GetProperty("title").GetString());
        Assert.Equal("01-0002", One(list, second).GetProperty("code").GetString());

        var groups = await ListAsync(client);
        await RefusedAsync(await PostAsync(client, $"{Route}/{data.Leaf}/delete",
            new { periodId = data.Setup.PeriodId, rowVersion = Version(groups, data.Leaf) }),
            HttpStatusCode.Conflict, "inventory_goods_group_has_goods");
        await RefusedAsync(await PostAsync(client, Route, Draft(data.Setup, "01", "زیر", Guid.NewGuid(), data.Leaf)),
            HttpStatusCode.Conflict, "inventory_goods_group_has_goods");
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Route}/{data.Leaf}",
            Draft(data.Setup, "01", "لوازم", isLastLayer: false, rowVersion: Version(groups, data.Leaf))),
            HttpStatusCode.Conflict, "inventory_goods_group_has_goods");

        var units = await ReadAsync(await client.GetAsync(UnitRoute, Token));
        await RefusedAsync(await PostAsync(client, $"{UnitRoute}/{data.Unit}/delete",
            new { periodId = data.Setup.PeriodId, rowVersion = units.GetProperty("items")[0].GetProperty("rowVersion").GetString() }),
            HttpStatusCode.Conflict, "inventory_unit_in_use");

        // A deleted item gives its code and title back, and the group is free of it.
        list = await ReadAsync(await PostAsync(client, $"{GoodsRoute}/{second}/delete",
            new { periodId = data.Setup.PeriodId, rowVersion = RowVersion(list, second) }));
        Assert.Equal(1, list.GetProperty("items").GetArrayLength());
        // The names a row refers to come with the list, so no unit or tax permission is needed to read it.
        Assert.Contains(list.GetProperty("units").EnumerateArray(), x => x.GetProperty("isActive").GetBoolean());
        Assert.Equal(0, list.GetProperty("taxIds").GetArrayLength());
        foreach (var screen in new[] { "list-layout", "print-templates" })
        {
            var response = await client.GetAsync($"{GoodsRoute}/{screen}", Token);
            Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        }
        foreach (var report in new[] { "goods-relations", "goods-currencies" })
        {
            var response = await client.GetAsync($"/api/v1/inventory/{report}/print-templates", Token);
            Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        }
        var third = Guid.NewGuid();
        Assert.Equal("01-0002", One(await CreateAsync(client, Item(data, "کیف پارچه‌ای", third)), third)
            .GetProperty("code").GetString());
    }

    [Fact]
    public async Task ARefusedItemStoresNothing()
    {
        var (data, client) = await BaseAsync();
        using var _ = client;
        var first = Item(data, "کیف", Guid.NewGuid());
        first["externalCode"] = "OLD-1";
        await CreateAsync(client, first);

        async Task Refused(Action<JsonObject> change, HttpStatusCode status, string? detail = null)
        {
            var item = Item(data, "تازه", Guid.NewGuid());
            change(item);
            await RefusedAsync(await PostAsync(client, GoodsRoute, item), status, detail);
        }

        await Refused(x => x["title"] = " ", HttpStatusCode.BadRequest);
        await Refused(x => x["canBuy"] = false, HttpStatusCode.BadRequest);
        await Refused(x => { x["canMake"] = true; x["isNonStock"] = true; }, HttpStatusCode.BadRequest);
        await Refused(x => { x["kind"] = "service"; x["hasSerialNumbers"] = true; }, HttpStatusCode.BadRequest);
        await Refused(x => { x["reserveLevel"] = "none"; x["reservesByFactor"] = true; }, HttpStatusCode.BadRequest);
        await Refused(x => x["weight"] = -1, HttpStatusCode.BadRequest);
        await Refused(x => x["unitId"] = Guid.NewGuid(), HttpStatusCode.BadRequest);
        await Refused(x => x["natureId"] = Guid.NewGuid(), HttpStatusCode.BadRequest);
        await Refused(x => x["groupId"] = Guid.NewGuid(), HttpStatusCode.BadRequest);
        await Refused(x => x["title"] = "کيف", HttpStatusCode.Conflict, "inventory_goods_title_taken");
        await Refused(x => x["externalCode"] = "OLD-1", HttpStatusCode.Conflict, "inventory_goods_external_code_taken");

        Assert.Equal(1, (await GoodsAsync(client)).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task AnInactiveEntryIsNotPickedAnew_ButStaysWhereItAlreadyIs()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var (data, client) = await BaseAsync();
        using var _ = client;
        var id = Guid.NewGuid();
        var list = await CreateAsync(client, Item(data, "کیف", id));

        var lookup = Lookup(await LookupsAsync(client), "محصول نهایی");
        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{LookupRoute}/{data.Nature}", new
        {
            periodId = data.Setup.PeriodId,
            rowVersion = lookup.GetProperty("rowVersion").GetString(),
            title = "محصول نهایی",
            isActive = false,
        }));

        await RefusedAsync(await PostAsync(client, GoodsRoute, Item(data, "دوم", Guid.NewGuid())),
            HttpStatusCode.Conflict, "inventory_goods_link_inactive");
        var changed = Item(data, "کیف نو", rowVersion: RowVersion(list, id));
        list = await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{GoodsRoute}/{id}", changed));
        Assert.Equal("کیف نو", One(list, id).GetProperty("title").GetString());
        // The version read before that change is now stale.
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{GoodsRoute}/{id}", changed),
            HttpStatusCode.Conflict, "inventory_concurrency_conflict");

        await RefusedAsync(await PostAsync(client, $"{GoodsRoute}/{id}/status",
            new { periodId = data.Setup.PeriodId, rowVersion = RowVersion(list, id), status = "inactive", reason = "" }),
            HttpStatusCode.BadRequest);
        list = await ReadAsync(await PostAsync(client, $"{GoodsRoute}/{id}/status",
            new { periodId = data.Setup.PeriodId, rowVersion = RowVersion(list, id), status = "suspended", reason = "بازبینی" }));
        Assert.Equal("suspended", One(list, id).GetProperty("status").GetString());
        var history = await ReadAsync(await client.GetAsync($"{GoodsRoute}/{id}/history", Token));
        Assert.Contains("بازبینی", history.GetRawText());
    }

    [Fact]
    public async Task ALookupCanBeAdded_AndItsTitleIsNotRepeated()
    {
        var (data, client) = await BaseAsync();
        using var _ = client;
        var maker = new { periodId = data.Setup.PeriodId, id = Guid.NewGuid(), kind = "maker", title = "سازندهٔ آزمایشی" };
        var items = (await ReadAsync(await PostAsync(client, LookupRoute, maker))).GetProperty("items");
        Assert.True(Lookup(items, "سازندهٔ آزمایشی").GetProperty("isActive").GetBoolean());
        // A never-edited entry of a user still needs its row version.
        var blind = await TradeHttp.SendAsync(client, HttpMethod.Put, $"{LookupRoute}/{maker.id}",
            new { periodId = data.Setup.PeriodId, rowVersion = "", title = "سازندهٔ دیگر", isActive = true });
        Assert.Equal(HttpStatusCode.Conflict, blind.StatusCode);
        // The built-in entries were stored by that write and are not listed twice.
        Assert.Single(items.EnumerateArray(), x => x.GetProperty("title").GetString() == "محصول نهایی");
        await RefusedAsync(await PostAsync(client, LookupRoute, maker with { id = Guid.NewGuid() }),
            HttpStatusCode.Conflict, "inventory_goods_lookup_taken");
    }

    [Fact]
    public async Task ATaxIdentifierThatAnItemUsesIsNotDeleted()
    {
        var (data, client) = await BaseAsync();
        using var _ = client;
        var tax = Guid.NewGuid();
        var created = await PostAsync(client, TaxRoute, new
        {
            periodId = data.Setup.PeriodId,
            id = tax,
            code = "2720000000001",
            title = "شناسهٔ آزمایشی",
            kind = "privateDomestic",
            vatRate = 10,
        });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync(Token));
        var item = Item(data, "کیف", Guid.NewGuid());
        item["taxId"] = tax;
        await CreateAsync(client, item);

        var rows = await ReadAsync(await client.GetAsync(TaxRoute, Token));
        await RefusedAsync(await PostAsync(client, $"{TaxRoute}/{tax}/delete",
            new { periodId = data.Setup.PeriodId, rowVersion = rows.GetProperty("items")[0].GetProperty("rowVersion").GetString() }),
            HttpStatusCode.Conflict, "inventory_tax_id_in_use");
    }

    [Fact]
    public async Task TheFirstItemLocksTheCodingStructure()
    {
        var (data, client) = await BaseAsync();
        using var _ = client;
        await CreateAsync(client, Item(data, "کیف", Guid.NewGuid()));
        var saved = await ReadAsync(await client.GetAsync(SettingsRoute, Token));
        Assert.True(saved.GetProperty("locked").GetBoolean());
    }

    [Fact]
    public async Task ALaterPeriodGetsItsOwnCopyOfGoods_AndChangingItLeavesTheEarlierOneAlone()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var (data, client) = await BaseAsync();
        using var _ = client;
        var id = Guid.NewGuid();
        await CreateAsync(client, Item(data, "کیف", id));

        var laterId = await factory.WithDatabaseAsync(async db =>
        {
            var period = await db.FiscalPeriods.SingleAsync(x => x.Id == data.Setup.PeriodId, Token);
            var next = new FiscalPeriod
            {
                TenantId = period.TenantId,
                CompanyId = data.Setup.Company.Id,
                Title = "دورهٔ بعد",
                StartDate = period.EndDate.AddDays(1),
                EndDate = period.EndDate.AddDays(365),
            };
            db.FiscalPeriods.Add(next);
            await db.SaveChangesAsync(Token);
            return next.Id;
        });
        var second = data with { Setup = data.Setup with { PeriodId = laterId } };
        using var next = await SignInAsync(second.Setup);
        await SaveSettingsAsync(next, second.Setup);
        var inherited = await GoodsAsync(next);
        Assert.Equal("01-0001", One(inherited, id).GetProperty("code").GetString());

        var changed = await ReadAsync(await TradeHttp.SendAsync(next, HttpMethod.Put, $"{GoodsRoute}/{id}",
            Item(second, "کیف تازه", rowVersion: RowVersion(inherited, id))));
        Assert.Equal("کیف تازه", One(changed, id).GetProperty("title").GetString());
        Assert.Equal("01-0001", One(changed, id).GetProperty("code").GetString());

        using var back = await SignInAsync(data.Setup);
        Assert.Equal("کیف", One(await GoodsAsync(back), id).GetProperty("title").GetString());
    }

    [Fact]
    public async Task ABarcodeHeldInAnotherFiscalPeriod_IsNotGivenToASecondItem()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var (data, client) = await BaseAsync();
        using var _ = client;
        var id = Guid.NewGuid();
        await CreateAsync(client, Item(data, "کیف", id));
        var laterId = await factory.WithDatabaseAsync(async db =>
        {
            var period = await db.FiscalPeriods.SingleAsync(x => x.Id == data.Setup.PeriodId, Token);
            var added = new FiscalPeriod
            {
                TenantId = period.TenantId,
                CompanyId = data.Setup.Company.Id,
                Title = "دورهٔ بعد",
                StartDate = period.EndDate.AddDays(1),
                EndDate = period.EndDate.AddDays(365),
            };
            db.FiscalPeriods.Add(added);
            await db.SaveChangesAsync(Token);
            return added.Id;
        });
        var second = data with { Setup = data.Setup with { PeriodId = laterId } };
        using var next = await SignInAsync(second.Setup);
        await SaveSettingsAsync(next, second.Setup);
        // A write, not a read, makes the later period's own copy of the goods.
        await CreateAsync(next, Item(second, "دستکش", Guid.NewGuid()));

        // Given to the earlier period's item after the later period took its copy.
        static JsonObject Stock() => JsonSerializer.SerializeToNode(new
        {
            units = Array.Empty<object>(),
            warehouses = Array.Empty<object>(),
            factors = Array.Empty<object>(),
            barcodes = new[] { new { code = "X-1", isDefault = true, isActive = true } },
        })!.AsObject();
        using var back = await SignInAsync(data.Setup);
        var update = Item(data, "کیف", rowVersion: RowVersion(await GoodsAsync(back), id));
        update["stock"] = Stock();
        await ReadAsync(await TradeHttp.SendAsync(back, HttpMethod.Put, $"{GoodsRoute}/{id}", update));

        using var later = await SignInAsync(second.Setup);
        var other = Item(second, "کفش", Guid.NewGuid());
        other["stock"] = Stock();
        await RefusedAsync(await PostAsync(later, GoodsRoute, other), HttpStatusCode.Conflict, "inventory_goods_barcode_taken");
    }

    [Fact]
    public async Task AnotherCompanyNeverReadsOrChangesGoods_AndViewingIsNotWriting()
    {
        var (data, ownerClient) = await BaseAsync();
        using var _ = ownerClient;
        var id = Guid.NewGuid();
        var version = RowVersion(await CreateAsync(ownerClient, Item(data, "کیف", id)), id);

        var other = await ReadyAsync();
        using var client = await SignInAsync(other);
        Assert.Equal(0, (await GoodsAsync(client)).GetProperty("items").GetArrayLength());
        await RefusedAsync(await PostAsync(client, $"{GoodsRoute}/{id}/delete",
            new { periodId = other.PeriodId, rowVersion = version }), HttpStatusCode.NotFound);

        var reader = await SeedAsync([StorageCenterEndpoints.GoodsViewPermission]);
        using var readerClient = await SignInAsync(reader);
        await GoodsAsync(readerClient);
        await RefusedAsync(await PostAsync(readerClient, GoodsRoute, Item(data, "دیگر", Guid.NewGuid())),
            HttpStatusCode.Forbidden);
    }
}
