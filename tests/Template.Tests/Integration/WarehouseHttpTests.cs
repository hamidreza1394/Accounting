using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain;
using Faranou.Licensing.Contracts;
using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Domain.Products;
using Faranou.Modules.Trade.Infrastructure.Persistence;
using Infrastructure.Inventory;
using Infrastructure.Licensing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Server.Api.Inventory;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>The warehouse list, form, item assignment and Excel files over the real host, module gate and database provider.</summary>
[Collection(TradeHttp.CollectionName)]
public sealed partial class WarehouseHttpTests : IClassFixture<ModuleProbeApplicationFactory>
{
    private const string Url = "/api/v1/inventory/warehouses";
    private static readonly string ProductView = TradePermissionCodes.FormView("product");

    private static readonly string[] Writer =
    [
        StorageCenterEndpoints.ViewPermission, StorageCenterEndpoints.CreatePermission, StorageCenterEndpoints.EditPermission,
        StorageCenterEndpoints.WarehouseViewPermission, StorageCenterEndpoints.WarehouseCreatePermission,
        StorageCenterEndpoints.WarehouseEditPermission, StorageCenterEndpoints.WarehouseDeactivatePermission,
        StorageCenterEndpoints.WarehouseDeletePermission,
    ];

    private static readonly string[] All = [.. Writer, ProductView];

    private readonly ModuleProbeApplicationFactory factory;

    public WarehouseHttpTests(ModuleProbeApplicationFactory factory) => this.factory = factory;

    private sealed record Setup(SeededUser User, SeededCompany Company, Guid PeriodId, Guid RegionId);

    private sealed class WarehousesInUse : IStorageUsageRegistry
    {
        public Task<IReadOnlySet<Guid>> GetUsedWarehousesAsync(
            Guid tenantId, Guid companyId, IReadOnlyCollection<Guid> warehouseIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<Guid>>(warehouseIds.ToHashSet());
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The header rows of the two import templates.
    private static readonly string[] WarehouseHeaders =
        ["کد (خالی: خودکار)", "عنوان", "نوع", "کد مرکز نگهداری", "کد در سیستم بیرونی"];

    private static readonly string[] CenterHeaders =
        ["کد (خالی: خودکار)", "عنوان", "بخش (عنوان یا کد)", "تلفن", "نشانی", "کد پستی", "انباردار"];

    private async Task<Setup> SeedAsync(FiscalPeriodStatus status = FiscalPeriodStatus.Open, params string[] permissions)
    {
        var (user, company, period) = await TradeHttp.SeedAsync(factory, status, permissions.Length == 0 ? All : permissions);
        var reference = $"wh-ref-{company.Id:N}";
        var region = new InventoryRegion { TenantId = TradeHttp.DeploymentTenantId, CompanyId = company.Id, Name = "بخش آزمون" };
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
            db.InventoryRegions.Add(region);
            await db.SaveChangesAsync();
        });
        factory.License.Result = CustomerLicenseRuntimeResult.Usable(
            LicenseStatus.Valid,
            new LicensePayload(
                LicensePayload.CurrentFormatVersion, "lic-warehouses-01", ModuleProbeApplicationFactory.InstallationId,
                "FARANOU", LicensePayload.KindPerpetual, DateTimeOffset.UtcNow, null, null, 0, 1, LicenseLimits.Empty)
            {
                CompanyEntitlements = [new CompanyLicenseEntitlement(reference, [CompanyModuleSubsystems.Inventory], 10, [])],
            });
        return new Setup(user, company, period, region.Id);
    }

    private async Task<HttpClient> SignInAsync(Setup setup, WebApplicationFactory<Program>? host = null)
    {
        var client = TradeHttp.Create(host ?? factory, out _);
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

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string? code = null)
    {
        var text = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {text}");
        if (code is not null)
        {
            Assert.Contains(code, text, StringComparison.Ordinal);
        }
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object body) =>
        TradeHttp.SendAsync(client, HttpMethod.Post, path, body);

    private static async Task<JsonElement> CreateAsync(HttpClient client, Setup setup, string name, string? code = null) =>
        await ReadAsync(await PostAsync(client, Url, new { periodId = setup.PeriodId, name, code }));

    private static string Id(JsonElement detail) => detail.GetProperty("id").GetString()!;

    private static string Version(JsonElement detail) => detail.GetProperty("rowVersion").GetString()!;

    private async Task<Guid> ProductAsync(Setup setup, string code)
    {
        var product = new Product(TradeHttp.DeploymentTenantId, setup.Company.Id, code, $"کالای {code}", Guid.NewGuid(), DateTime.UtcNow);
        using var scope = factory.Services.CreateScope();
        var trade = scope.ServiceProvider.GetRequiredService<TradeDbContext>();
        trade.Products.Add(product);
        await trade.SaveChangesAsync(Token);
        return product.Id;
    }

    [Fact]
    public async Task CreateAssignsNextCode_StoresTheForm_AndKeepsAbsentFields()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        var first = await ReadAsync(await PostAsync(client, Url, new
        {
            periodId = setup.PeriodId,
            name = "  انبار   مركزي ",
            type = "rawMaterial",
            gln = "4006381333931",
            externalCode = "EXT-1",
            stockControl = "controlled",
            negativeStock = "warn",
            sellable = false,
        }));
        var second = await CreateAsync(client, setup, "انبار دوم");

        Assert.Equal("انبار مرکزی", first.GetProperty("name").GetString());
        Assert.NotEqual(first.GetProperty("code").GetString(), second.GetProperty("code").GetString());
        var renamed = await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Url}/{Id(first)}",
            new { periodId = setup.PeriodId, rowVersion = Version(first), name = "انبار مواد", code = first.GetProperty("code").GetString() }));
        Assert.Equal("rawMaterial", renamed.GetProperty("type").GetString());
        Assert.Equal("warn", renamed.GetProperty("negativeStock").GetString());
        Assert.Equal("4006381333931", renamed.GetProperty("gln").GetString());
        Assert.False(renamed.GetProperty("sellable").GetBoolean());
        var history = await ReadAsync(await client.GetAsync($"{Url}/{Id(first)}/history", Token));
        Assert.Equal(2, history.GetArrayLength());
    }

    [Fact]
    public async Task DuplicatesAndInvalidValuesAreRefused()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var first = await CreateAsync(client, setup, "انبار مواد");

        foreach (var duplicate in new object[]
        {
            new { periodId = setup.PeriodId, name = "انبار  مواد" },
            new { periodId = setup.PeriodId, name = "دیگر", code = first.GetProperty("code").GetString() },
        })
        {
            await RefusedAsync(await PostAsync(client, Url, duplicate), HttpStatusCode.Conflict, "storage_duplicate_warehouse");
        }

        foreach (var bad in new object[]
        {
            new { periodId = setup.PeriodId, name = "  " },
            new { periodId = setup.PeriodId, name = "الف", code = "abc" },
            new { periodId = setup.PeriodId, name = "ب", gln = "4006381333930" },
            new { periodId = setup.PeriodId, name = "پ", type = "custom:" + Guid.NewGuid() },
            new { periodId = setup.PeriodId, name = "ت", negativeStock = "never" },
            new { periodId = setup.PeriodId, name = "ث", status = "suspended" },
            new { periodId = setup.PeriodId, name = "ج", centerSet = true, storageCenterId = Guid.NewGuid() },
        })
        {
            await RefusedAsync(await PostAsync(client, Url, bad), HttpStatusCode.BadRequest);
        }

        var list = await ReadAsync(await client.GetAsync(Url, Token));
        Assert.Equal(1, list.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task CustomTypeIsOfferedAndSaved()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        await ReadAsync(await PostAsync(client, $"{Url}/types", new { periodId = setup.PeriodId, name = "امانی خارج از شرکت" }));
        var options = await ReadAsync(await client.GetAsync($"{Url}/options", Token));
        var key = options.GetProperty("types").EnumerateArray()
            .Single(x => x.GetProperty("title").GetString() == "امانی خارج از شرکت").GetProperty("key").GetString();
        var warehouse = await ReadAsync(await PostAsync(client, Url, new { periodId = setup.PeriodId, name = "الف", type = key }));

        Assert.Equal(key, warehouse.GetProperty("type").GetString());
    }

    [Fact]
    public async Task ProductsAreAddedToSeveralWarehousesOnce_AndBlockDeletion()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var first = await CreateAsync(client, setup, "الف");
        var second = await CreateAsync(client, setup, "ب");
        var product = await ProductAsync(setup, "P-1");
        await ProductAsync(setup, "P-2");
        object Request(bool preview) => new
        {
            periodId = setup.PeriodId,
            warehouseIds = new[] { Id(first), Id(second) },
            items = new object[] { new { productId = product }, new { code = "p-2" }, new { code = "NONE" } },
            preview,
        };

        var preview = await ReadAsync(await PostAsync(client, $"{Url}/items", Request(true)));
        var added = await ReadAsync(await PostAsync(client, $"{Url}/items", Request(false)));
        var again = await ReadAsync(await PostAsync(client, $"{Url}/items", Request(false)));

        Assert.Equal(4, preview.GetProperty("added").GetInt32());
        Assert.Equal(4, added.GetProperty("added").GetInt32());
        Assert.Equal("NONE", Assert.Single(added.GetProperty("unknownCodes").EnumerateArray()).GetString());
        Assert.Equal(0, again.GetProperty("added").GetInt32());
        Assert.Equal(4, again.GetProperty("skipped").GetInt32());
        var detail = await ReadAsync(await client.GetAsync($"{Url}/{Id(first)}", Token));
        Assert.Equal(2, detail.GetProperty("items").GetArrayLength());
        Assert.Equal("ب", Assert.Single(detail.GetProperty("items")[0].GetProperty("otherWarehouses").EnumerateArray()).GetString());
        await RefusedAsync(await PostAsync(client, $"{Url}/{Id(first)}/delete",
            new { periodId = setup.PeriodId, rowVersion = Version(detail) }), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task ChoosingProductsNeedsTheProductViewPermission()
    {
        var setup = await SeedAsync(FiscalPeriodStatus.Open, Writer);
        using var client = await SignInAsync(setup);
        var warehouse = await CreateAsync(client, setup, "الف");
        var product = await ProductAsync(setup, "P-1");

        await RefusedAsync(await PostAsync(client, $"{Url}/items-catalog", new { search = "" }),
            HttpStatusCode.Forbidden, "warehouse_products_forbidden");
        await RefusedAsync(await PostAsync(client, $"{Url}/items",
                new { periodId = setup.PeriodId, warehouseIds = new[] { Id(warehouse) }, items = new[] { new { productId = product } } }),
            HttpStatusCode.Forbidden, "warehouse_products_forbidden");
    }

    [Fact]
    public async Task ProductDetailsAreHiddenWithoutTheProductViewPermission_AndSavingKeepsTheItems()
    {
        var setup = await SeedAsync(FiscalPeriodStatus.Open, Writer);
        using var client = await SignInAsync(setup);
        var warehouse = await CreateAsync(client, setup, "الف");
        var product = await ProductAsync(setup, "P-SECRET");
        await factory.WithDatabaseAsync(async db =>
        {
            db.WarehouseItems.Add(new WarehouseItem
            {
                TenantId = TradeHttp.DeploymentTenantId,
                CompanyId = setup.Company.Id,
                WarehouseId = Guid.Parse(Id(warehouse)),
                ProductId = product,
                Location = "قفسه",
            });
            // The items of a year are their own rows; the warehouse was created in this one.
            db.WarehouseItemPeriodSettings.Add(new WarehouseItemPeriodSettings
            {
                TenantId = TradeHttp.DeploymentTenantId,
                CompanyId = setup.Company.Id,
                FiscalPeriodId = setup.PeriodId,
                WarehouseId = Guid.Parse(Id(warehouse)),
                ProductId = product,
                Location = "قفسه",
            });
            await db.SaveChangesAsync();
        });

        var response = await client.GetAsync($"{Url}/{Id(warehouse)}", Token);
        Assert.DoesNotContain("P-SECRET", await response.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
        var detail = await ReadAsync(response);
        var item = Assert.Single(detail.GetProperty("items").EnumerateArray());
        Assert.Equal(product, item.GetProperty("productId").GetGuid());
        Assert.Equal(string.Empty, item.GetProperty("name").GetString());
        Assert.Equal("قفسه", item.GetProperty("location").GetString());

        var saved = await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Url}/{Id(warehouse)}", new
        {
            periodId = setup.PeriodId,
            rowVersion = Version(detail),
            name = "ب",
            code = detail.GetProperty("code").GetString(),
            items = new[] { new { productId = product, location = "قفسه" } },
        });
        Assert.DoesNotContain("P-SECRET", await saved.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
        Assert.Single((await ReadAsync(saved)).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task MovingOrDetachingALinkedWarehouseNeedsTheCentreEditPermission()
    {
        var setup = await SeedAsync(FiscalPeriodStatus.Open,
            [.. All.Where(x => x != StorageCenterEndpoints.EditPermission)]);
        using var client = await SignInAsync(setup);
        const string centers = "/api/v1/inventory/storage-centers";
        await ReadAsync(await PostAsync(client, $"{centers}/import", new
        {
            periodId = setup.PeriodId,
            content = WarehouseWorkbook.Write("x", CenterHeaders,
            [
                ["1", "مرکز اول", "بخش آزمون", "021-12345678", "تهران", "", ""],
                ["2", "مرکز دوم", "بخش آزمون", "021-12345678", "تهران", "", ""],
            ]),
        }));
        Guid[] ids = [];
        await factory.WithDatabaseAsync(async db => ids = await db.StorageCenters
            .Where(x => x.CompanyId == setup.Company.Id).OrderBy(x => x.Code).Select(x => x.Id).ToArrayAsync());
        var warehouse = await CreateAsync(client, setup, "الف");
        Task<HttpResponseMessage> SaveAsync(JsonElement current, Guid? center) =>
            TradeHttp.SendAsync(client, HttpMethod.Put, $"{Url}/{Id(current)}", new
            {
                periodId = setup.PeriodId,
                rowVersion = Version(current),
                name = "الف",
                code = current.GetProperty("code").GetString(),
                centerSet = true,
                storageCenterId = center,
            });

        var linked = await ReadAsync(await SaveAsync(warehouse, ids[0]));
        var kept = await ReadAsync(await SaveAsync(linked, ids[0]));
        foreach (var target in new Guid?[] { ids[1], null })
        {
            await RefusedAsync(await SaveAsync(kept, target), HttpStatusCode.Forbidden, "storage_center_edit_forbidden");
        }

        var after = await ReadAsync(await client.GetAsync($"{Url}/{Id(warehouse)}", Token));
        Assert.Equal(ids[0], after.GetProperty("storageCenterId").GetGuid());
    }

    [Fact]
    public async Task SavingAWarehouseWithoutItemsNeverReadsTheTradeTables()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "Commands are only intercepted on a relational database.");
        var setup = await SeedAsync();
        var guard = new NoProductReads();
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.ConfigureDbContext<TradeDbContext>(options => options.AddInterceptors(guard))));
        using var client = await SignInAsync(setup, host);

        var created = await CreateAsync(client, setup, "الف");
        await ReadAsync(await client.GetAsync($"{Url}/{Id(created)}", Token));

        Assert.Equal(0, guard.Reads);
    }

    private sealed class NoProductReads : DbCommandInterceptor
    {
        public int Reads { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("Products", StringComparison.Ordinal))
            {
                Reads++;
            }

            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task TheSaveBodyHoldsEveryItemAWarehouseMayHave()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var location = new string('ق', 100);

        // Far over the 1 MiB default: it must reach the form rules instead of being refused as too large.
        await RefusedAsync(await PostAsync(client, Url, new
        {
            periodId = setup.PeriodId,
            name = "الف",
            items = Enumerable.Range(0, 4000).Select(_ => new { productId = Guid.NewGuid(), location }),
        }), HttpStatusCode.BadRequest);
    }

    [Fact]
    public void ALeadingApostropheSurvivesExportAndImport()
    {
        var content = WarehouseWorkbook.Write("x", ["a", "b", "c"], [["'ABC", "ABC", "=1+1"]]);

        var row = Assert.Single(WarehouseWorkbook.Read(content, 3)!);

        Assert.Equal(["'ABC", "ABC", "=1+1"], row.Cells);
    }

    [Fact]
    public async Task ExportCanLeaveWarehousesOut()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var first = await CreateAsync(client, setup, "الف");
        await CreateAsync(client, setup, "ب");

        var export = WarehouseWorkbook.Read(await client.GetByteArrayAsync($"{Url}/export?except={Id(first)}", Token), 9);

        Assert.Equal("ب", Assert.Single(export!).Cells[1]);
    }

    [Fact]
    public async Task ExcelImportIsAllOrNothing_AndExportReadsBack()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        byte[] Sheet(params string[][] rows) => WarehouseWorkbook.Write("x", WarehouseHeaders, rows);

        await RefusedAsync(await PostAsync(client, $"{Url}/import",
                new { periodId = setup.PeriodId, content = Sheet(["", "الف", "", "", ""], ["", "", "", "", "x"]) }),
            HttpStatusCode.BadRequest);
        var imported = await ReadAsync(await PostAsync(client, $"{Url}/import",
            new { periodId = setup.PeriodId, content = Sheet(["", "=1+1", "", "", ""], ["", "ب", "", "", ""]) }));
        var export = WarehouseWorkbook.Read(await client.GetByteArrayAsync($"{Url}/export", Token), 9);

        Assert.Equal(2, imported.GetProperty("created").GetInt32());
        Assert.NotNull(export);
        Assert.Equal(2, export.Count);
        Assert.Contains(export, x => x.Cells[1] == "=1+1");
    }

    [Fact]
    public async Task CenterExcelImportKeepsTheFormRules_AndIsAllOrNothing()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        const string centers = "/api/v1/inventory/storage-centers";
        byte[] Sheet(params string[][] rows) => WarehouseWorkbook.Write("x", CenterHeaders, rows);
        string[] good = ["1", "مرکز اول", "بخش آزمون", "021-12345678", "تهران", "", ""];

        await RefusedAsync(await PostAsync(client, $"{centers}/import",
                new { periodId = setup.PeriodId, content = Sheet(good, ["", "مرکز دوم", "ناشناخته", "", "", "12", ""]) }),
            HttpStatusCode.BadRequest);
        var imported = await ReadAsync(await PostAsync(client, $"{centers}/import",
            new { periodId = setup.PeriodId, content = Sheet(good) }));
        var list = await ReadAsync(await client.GetAsync(centers, Token));
        var template = await client.GetAsync($"{centers}/import-template", Token);

        Assert.Equal(1, imported.GetProperty("created").GetInt32());
        Assert.Equal("مرکز اول", Assert.Single(list.GetProperty("items").EnumerateArray()).GetProperty("name").GetString());
        // Excel drops the leading zero of a typed code; the import puts it back.
        Assert.Equal("01", Assert.Single(list.GetProperty("items").EnumerateArray()).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.OK, template.StatusCode);
    }

    [Fact]
    public async Task ImportRefusesAFileWhoseHeaderIsNotTheTemplates()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        const string centers = "/api/v1/inventory/storage-centers";
        // The sheet of the other list, and one whose columns were swapped.
        var other = WarehouseWorkbook.Write("x", CenterHeaders, [["", "الف", "", "", "", "", ""]]);
        string[] swapped = ["عنوان", "کد (خالی: خودکار)", "نوع", "کد مرکز نگهداری", "کد در سیستم بیرونی"];

        foreach (var content in new[] { other, WarehouseWorkbook.Write("x", swapped, [["الف", "", "", "", ""]]) })
        {
            await RefusedAsync(await PostAsync(client, $"{Url}/import", new { periodId = setup.PeriodId, content }),
                HttpStatusCode.BadRequest, "سرستون");
        }

        await RefusedAsync(await PostAsync(client, $"{centers}/import",
                new { periodId = setup.PeriodId, content = WarehouseWorkbook.Write("x", WarehouseHeaders, [["", "الف", "", "", ""]]) }),
            HttpStatusCode.BadRequest, "سرستون");
        Assert.Equal(0, (await ReadAsync(await client.GetAsync(Url, Token))).GetProperty("items").GetArrayLength());
        // The downloaded template itself is accepted.
        var template = await client.GetByteArrayAsync($"{Url}/import-template", Token);
        Assert.NotNull(WarehouseWorkbook.ReadTemplate(template, WarehouseHeaders, out var wrongHeader));
        Assert.False(wrongHeader);
    }

    [Fact]
    public async Task AttachmentUploadIsStoredOnce_AndItsRemovalNeedsTheSamePeriod()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var warehouse = await CreateAsync(client, setup, "الف");
        var path = $"{Url}/{Id(warehouse)}/attachments";
        var upload = new { periodId = setup.PeriodId, uploadId = Guid.NewGuid(), name = "نامه.txt", content = Convert.ToBase64String([1, 2]) };

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var sent = await PostAsync(client, path, upload);
            Assert.Equal(HttpStatusCode.NoContent, sent.StatusCode);
        }

        var file = Assert.Single((await ReadAsync(await client.GetAsync($"{Url}/{Id(warehouse)}", Token)))
            .GetProperty("attachments").EnumerateArray());
        Assert.Equal(upload.uploadId, file.GetProperty("id").GetGuid());

        var remove = $"{path}/{upload.uploadId}/delete";
        await RefusedAsync(await PostAsync(client, remove, new { periodId = Guid.NewGuid() }),
            HttpStatusCode.Conflict, "inventory_context_changed");
        await factory.WithDatabaseAsync(db => TestData.SetPeriodStatusAsync(
            db, setup.PeriodId, FiscalPeriodStatus.Closed));
        Assert.False((await PostAsync(client, remove, new { periodId = setup.PeriodId })).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{path}/{upload.uploadId}", Token)).StatusCode);

        await factory.WithDatabaseAsync(db => TestData.SetPeriodStatusAsync(
            db, setup.PeriodId, FiscalPeriodStatus.Open));
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(client, remove, new { periodId = setup.PeriodId })).StatusCode);
        await RefusedAsync(await PostAsync(client, remove, new { periodId = setup.PeriodId }),
            HttpStatusCode.NotFound, "storage_not_found");
    }

    [Fact]
    public void AWorkbookWithAFormulaIsNotRead()
    {
        using var workbook = new ClosedXML.Excel.XLWorkbook();
        var sheet = workbook.Worksheets.Add("x");
        sheet.Cell(1, 1).Value = "عنوان";
        sheet.Cell(2, 1).FormulaA1 = "1+1";
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);

        Assert.Null(WarehouseWorkbook.Read(stream.ToArray(), 1));
    }

    [Fact]
    public async Task LongNoteIsKept_AndATafsiliBlocksDeletion()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        var created = await ReadAsync(await PostAsync(client, Url, new
        {
            periodId = setup.PeriodId,
            name = "الف",
            tafsiliCode = "100",
            notes = new[] { new { title = "یادداشت", text = new string('م', 2000) } },
        }));
        var bare = await ReadAsync(await PostAsync(client, Url, new { periodId = setup.PeriodId, name = "ب", tafsiliCode = "101" }));

        Assert.Equal(2000, created.GetProperty("notes")[0].GetProperty("text").GetString()!.Length);
        await RefusedAsync(await PostAsync(client, $"{Url}/{Id(bare)}/delete",
            new { periodId = setup.PeriodId, rowVersion = Version(bare) }), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task ACentreNeverTakesMoreWarehousesThanItsFormCanSave()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        const string centers = "/api/v1/inventory/storage-centers";
        await ReadAsync(await PostAsync(client, $"{centers}/import", new
        {
            periodId = setup.PeriodId,
            content = WarehouseWorkbook.Write("x", CenterHeaders,
                [["1", "مرکز", "بخش آزمون", "021-12345678", "تهران", "", ""]]),
        }));
        var rows = Enumerable.Range(1, 101).Select(x => new[] { "", $"انبار {x}", "", "1", "" });

        await RefusedAsync(await PostAsync(client, $"{Url}/import",
                new { periodId = setup.PeriodId, content = WarehouseWorkbook.Write("x", WarehouseHeaders, rows) }),
            HttpStatusCode.BadRequest);
        Assert.Equal(0, (await ReadAsync(await client.GetAsync(Url, Token))).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task AnotherCompanySeesNothing_AndCannotAssignIntoIt()
    {
        var owner = await SeedAsync();
        using var first = await SignInAsync(owner);
        var warehouse = await CreateAsync(first, owner, "الف");
        var other = await SeedAsync();
        using var second = await SignInAsync(other);
        var foreignProduct = await ProductAsync(owner, "P-1");
        var ownProduct = await ProductAsync(other, "P-2");

        await RefusedAsync(await second.GetAsync($"{Url}/{Id(warehouse)}", Token), HttpStatusCode.NotFound);
        await RefusedAsync(await second.GetAsync($"{Url}/{Id(warehouse)}/history", Token), HttpStatusCode.NotFound);
        await RefusedAsync(await PostAsync(second, $"{Url}/items",
                new { periodId = other.PeriodId, warehouseIds = new[] { Id(warehouse) }, items = new[] { new { productId = ownProduct } } }),
            HttpStatusCode.BadRequest);
        var mine = await CreateAsync(second, other, "ب");
        var result = await ReadAsync(await PostAsync(second, $"{Url}/items",
            new { periodId = other.PeriodId, warehouseIds = new[] { Id(mine) }, items = new[] { new { productId = foreignProduct } } }));
        Assert.Equal(0, result.GetProperty("added").GetInt32());
        Assert.Equal(1, (await ReadAsync(await second.GetAsync(Url, Token))).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task ViewerCannotWrite_AndClosedPeriodIsReadOnly()
    {
        var viewer = await SeedAsync(FiscalPeriodStatus.Open, StorageCenterEndpoints.WarehouseViewPermission);
        using var reader = await SignInAsync(viewer);
        await ReadAsync(await reader.GetAsync(Url, Token));
        await RefusedAsync(await PostAsync(reader, Url, new { periodId = viewer.PeriodId, name = "الف" }), HttpStatusCode.Forbidden);

        var closed = await SeedAsync(FiscalPeriodStatus.Closed);
        using var client = await SignInAsync(closed);
        Assert.False((await ReadAsync(await client.GetAsync(Url, Token))).GetProperty("allowsWrites").GetBoolean());
        Assert.False((await PostAsync(client, Url, new { periodId = closed.PeriodId, name = "الف" })).IsSuccessStatusCode);
    }

    [Fact]
    public async Task StaleRowVersionNeverOverwrites()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var created = await CreateAsync(client, setup, "الف");
        var code = created.GetProperty("code").GetString();
        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Url}/{Id(created)}",
            new { periodId = setup.PeriodId, rowVersion = Version(created), name = "تازه", code }));

        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Url}/{Id(created)}",
                new { periodId = setup.PeriodId, rowVersion = Version(created), name = "کهنه", code }),
            HttpStatusCode.Conflict, "inventory_concurrency_conflict");
    }
}
