using Infrastructure.FiscalPeriods;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Inventory;
using Infrastructure.Licensing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Server.Api;
using Server.Api.Inventory;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>Storage centers, regions and warehouses over the real host, module gate and database provider.</summary>
[Collection(TradeHttp.CollectionName)]
public sealed partial class StorageCenterHttpTests : IClassFixture<ModuleProbeApplicationFactory>
{
    private const string Url = "/api/v1/inventory/storage-centers";
    private const string Warehouses = "/api/v1/inventory/warehouses";
    private const string Regions = "/api/v1/inventory/regions";

    private static readonly string[] All =
    [
        StorageCenterEndpoints.ViewPermission, StorageCenterEndpoints.CreatePermission, StorageCenterEndpoints.EditPermission,
        StorageCenterEndpoints.DeactivatePermission, StorageCenterEndpoints.DeletePermission,
        StorageCenterEndpoints.WarehouseCreatePermission,
    ];

    private readonly ModuleProbeApplicationFactory factory;

    public StorageCenterHttpTests(ModuleProbeApplicationFactory factory) => this.factory = factory;

    private sealed record Setup(SeededUser User, SeededCompany Company, Guid PeriodId, Guid RegionId);

    private sealed class WarehousesInUse : IStorageUsageRegistry
    {
        public Task<IReadOnlySet<Guid>> GetUsedWarehousesAsync(
            Guid tenantId, Guid companyId, IReadOnlyCollection<Guid> warehouseIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<Guid>>(warehouseIds.ToHashSet());
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<Setup> SeedAsync(FiscalPeriodStatus status = FiscalPeriodStatus.Open, params string[] permissions)
    {
        var (user, company, period) = await TradeHttp.SeedAsync(factory, status, permissions.Length == 0 ? All : permissions);
        var reference = $"sc-ref-{company.Id:N}";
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
                LicensePayload.CurrentFormatVersion, "lic-storage-centers-01", ModuleProbeApplicationFactory.InstallationId,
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

    private static object Center(
        Setup setup, string name, string? code = null, string? rowVersion = null, Guid[]? warehouses = null,
        object[]? docks = null, Guid? regionId = null, string phone = "021-88123456", string postalCode = "", string tafsili = "",
        string address = "نشانی آزمون", string? status = null, string? statusReason = null,
        object[]? notes = null, object[]? messages = null, object[]? dockPairs = null, string currency = "") => new
        {
            periodId = setup.PeriodId,
            rowVersion,
            code,
            name,
            regionId = regionId ?? setup.RegionId,
            keeperName = "",
            phone,
            postalCode,
            address,
            tafsiliCode = tafsili,
            tafsiliTitle = tafsili.Length == 0 ? "" : "تفصیلی آزمون",
            tafsiliCurrency = currency,
            warehouseIds = warehouses ?? [],
            docks = docks ?? [],
            status,
            statusReason,
            notes = notes ?? [],
            messages = messages ?? [],
            dockPairs = dockPairs ?? [],
        };

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static async Task<JsonElement> CreateAsync(HttpClient client, object body) =>
        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, Url, body));

    private static async Task<JsonElement> CreateOrUpdateAsync(HttpClient client, string id, object body) =>
        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Url}/{id}", body));

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, Setup setup, string path, string name, byte[] bytes) =>
        TradeHttp.SendAsync(client, HttpMethod.Post, path, new { periodId = setup.PeriodId, name, content = Convert.ToBase64String(bytes) });

    private static async Task<Guid> WarehouseAsync(HttpClient client, Setup setup, string name) =>
        (await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, Warehouses, new { periodId = setup.PeriodId, name })))
        .GetProperty("id").GetGuid();

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string? code = null)
    {
        Assert.Equal(status, response.StatusCode);
        if (code is not null)
        {
            Assert.Equal(code, await TradeHttp.DetailAsync(response));
        }
    }

    private static string Version(JsonElement detail) => detail.GetProperty("rowVersion").GetString()!;

    private static string Id(JsonElement detail) => detail.GetProperty("id").GetString()!;

    /// <summary>The first center of a company reads the period; it has to take the year's locks before that read (D-176).</summary>
    [Fact]
    public async Task CreatingACenterWhileTheYearIsBeingClosed_WaitsAndIsThenRefused()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        using var scope = factory.Services.CreateScope();
        var closer = scope.ServiceProvider.GetRequiredService<Data.DatabaseContext>();
        await using var closing = await closer.Database.BeginTransactionAsync(Token);
        await FiscalPeriodLock.LockCompanyAsync(closer, setup.Company.Id, Token);
        await FiscalPeriodLock.LockPeriodsAsync(closer, [setup.PeriodId], Token);

        var create = TradeHttp.SendAsync(client, HttpMethod.Post, Url, Center(setup, "مرکز هم‌زمان"));
        await FiscalPeriodSqlServerTests.UntilBlockedByAsync(factory, closer);
        Assert.False(create.IsCompleted, "the create did not wait for the close");

        await closer.FiscalPeriods.Where(x => x.Id == setup.PeriodId)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, FiscalPeriodStatus.Closed), Token);
        await closing.CommitAsync(Token);

        var response = await create;
        var text = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode}: {text}");
        Assert.Contains("module_period_read_only", text, StringComparison.Ordinal);
        Assert.False(await factory.WithDatabaseAsync(db => db.StorageCenters.AnyAsync(x => x.CompanyId == setup.Company.Id)));
    }

    [Fact]
    public async Task CreateAssignsNextCode_NormalizesTheName_AndRecordsHistory()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        var first = await CreateAsync(client, Center(setup, "  انبار   مركزي ", phone: "۰۳۱-۳۵۷۲۰۰۰۰"));
        var second = await CreateAsync(client, Center(setup, "انبار دوم"));

        Assert.Equal("01", first.GetProperty("code").GetString());
        Assert.Equal("02", second.GetProperty("code").GetString());
        Assert.Equal("انبار مرکزی", first.GetProperty("name").GetString());
        Assert.Equal("031-35720000", first.GetProperty("phone").GetString());
        var history = await ReadAsync(await client.GetAsync($"{Url}/{Id(first)}/history", Token));
        var entry = Assert.Single(history.EnumerateArray());
        Assert.Equal("StorageCenterCreated", entry.GetProperty("eventType").GetString());
        Assert.Contains(entry.GetProperty("changes").EnumerateArray(), x => x.GetProperty("new").GetString() == "انبار مرکزی");
        await factory.WithDatabaseAsync(async db =>
        {
            var row = await db.StorageCenters.SingleAsync(x => x.CompanyId == setup.Company.Id && x.Code == "01", Token);
            Assert.Equal(TradeHttp.DeploymentTenantId, row.TenantId);
        });
    }

    [Fact]
    public async Task DuplicateNameAndCode_AndInvalidValuesAreRefused()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        await CreateAsync(client, Center(setup, "انبار مرکزی"));

        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Center(setup, "انبار  مركزي")),
            HttpStatusCode.Conflict, "storage_duplicate_name");
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Center(setup, "دیگر", "۰۱")),
            HttpStatusCode.Conflict, "storage_duplicate_code");
        foreach (var bad in new[]
        {
            Center(setup, "الف", "1"),
            Center(setup, "ب", phone: "12345"),
            Center(setup, "پ", postalCode: "123"),
            Center(setup, "ت", phone: ""),
            Center(setup, "ث", address: "  "),
            Center(setup, "   "),
        })
        {
            await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, Url, bad), HttpStatusCode.BadRequest);
        }

        await factory.WithDatabaseAsync(async db =>
            Assert.Equal(1, await db.StorageCenters.CountAsync(x => x.CompanyId == setup.Company.Id, Token)));
    }

    [Fact]
    public async Task EveryOfferedTafsiliCurrencyFitsItsColumn()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        foreach (var currency in new[] { "irr", "usd", "eur" })
        {
            var center = await CreateAsync(client, Center(setup, $"مرکز {currency}", tafsili: "100", currency: currency));
            Assert.Equal(currency, center.GetProperty("tafsiliCurrency").GetString());
        }
    }

    [Fact]
    public async Task WarehouseBelongsToOneCenter_AndLocksTheCodeAndDeletion()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var warehouse = await WarehouseAsync(client, setup, "انبار مواد");
        var first = await CreateAsync(client, Center(setup, "مرکز یک", warehouses: [warehouse]));
        Assert.True(first.GetProperty("codeLocked").GetBoolean());

        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Center(setup, "مرکز دو", warehouses: [warehouse])),
            HttpStatusCode.Conflict, "storage_warehouse_taken");
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Url}/{Id(first)}",
                Center(setup, "مرکز یک", "09", Version(first), [warehouse])),
            HttpStatusCode.Conflict, "storage_code_locked");
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Url}/{Id(first)}/delete",
                new { periodId = setup.PeriodId, rowVersion = Version(first) }),
            HttpStatusCode.Conflict, "storage_center_in_use");
    }

    [Fact]
    public async Task UnlinkingWhileRenaming_RecordsTheOldCenterNameInTheWarehouseHistory()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var warehouse = await WarehouseAsync(client, setup, "انبار مواد");
        var center = await CreateAsync(client, Center(setup, "مرکز یک", warehouses: [warehouse]));

        await CreateOrUpdateAsync(client, Id(center), Center(setup, "مرکز دو", "01", Version(center)));

        var history = await ReadAsync(await client.GetAsync($"{Warehouses}/{warehouse}/history", Token));
        var changes = history.EnumerateArray().SelectMany(x => x.GetProperty("changes").EnumerateArray())
            .Where(x => x.GetProperty("field").GetString() == "مرکز نگهداری" && x.GetProperty("new").GetString()!.Length == 0);
        Assert.Equal("01 - مرکز یک", Assert.Single(changes).GetProperty("old").GetString());
    }

    [Fact]
    public async Task StockBlocksUnlinkingAndDeactivation_ButNotSuspension()
    {
        var setup = await SeedAsync();
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IStorageUsageRegistry>();
            services.AddScoped<IStorageUsageRegistry, WarehousesInUse>();
        }));
        using var client = await SignInAsync(setup, host);
        var warehouse = await WarehouseAsync(client, setup, "انبار مواد");
        var center = await CreateAsync(client, Center(setup, "مرکز یک", warehouses: [warehouse]));

        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Url}/{Id(center)}",
                Center(setup, "مرکز یک", "01", Version(center))),
            HttpStatusCode.Conflict, "storage_warehouse_in_use");
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Url}/{Id(center)}",
                Center(setup, "مرکز یک", "01", Version(center), [warehouse], status: "inactive", statusReason: "تعطیل")),
            HttpStatusCode.Conflict, "storage_center_has_stock");
        var suspended = await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Url}/{Id(center)}",
            Center(setup, "مرکز یک", "01", Version(center), [warehouse], status: "suspended", statusReason: "تعمیرات")));
        Assert.Equal("suspended", suspended.GetProperty("status").GetString());
        var history = await ReadAsync(await client.GetAsync($"{Url}/{Id(center)}/history", Token));
        Assert.Contains(history.EnumerateArray(), x => x.GetProperty("changes").EnumerateArray()
            .Any(change => change.GetProperty("field").GetString() == "وضعیت" && change.GetProperty("new").GetString() == "معلق"));
    }

    [Fact]
    public async Task DockAndTafsiliBlockDeletion_AndAnUnusedCenterIsDeleted()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var docked = await CreateAsync(client, Center(setup, "الف", docks: [new { name = "جایگاه یک", isActive = true, isDefault = true }]));
        var analytic = await CreateAsync(client, Center(setup, "ب", tafsili: "1001"));
        var free = await CreateAsync(client, Center(setup, "پ"));

        foreach (var used in new[] { docked, analytic })
        {
            await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Url}/{Id(used)}/delete",
                    new { periodId = setup.PeriodId, rowVersion = Version(used) }),
                HttpStatusCode.Conflict, "storage_center_in_use");
        }

        var deleted = await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Url}/{Id(free)}/delete",
            new { periodId = setup.PeriodId, rowVersion = Version(free) });
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        // Removing the dock and the analytic code frees the center.
        var cleared = await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Url}/{Id(docked)}",
            Center(setup, "الف", "01", Version(docked))));
        Assert.Equal(0, cleared.GetProperty("docks").GetArrayLength());
    }

    [Fact]
    public async Task NotesAreHistoryThatBlocksDeletion()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var noted = await CreateAsync(client, Center(setup, "الف", notes: [new { title = "یادداشت", text = "متن", isPinned = false }]));

        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Url}/{Id(noted)}/delete",
                new { periodId = setup.PeriodId, rowVersion = Version(noted) }),
            HttpStatusCode.Conflict, "storage_center_in_use");
    }

    [Fact]
    public async Task AFileAcceptedAfterADeletionWasReviewedKeepsTheCenter()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var reviewed = await CreateAsync(client, Center(setup, "مرکز"));
        Assert.Equal(HttpStatusCode.NoContent,
            (await UploadAsync(client, setup, $"{Url}/{Id(reviewed)}/attachments", "سند.txt", [1])).StatusCode);

        // The row version the user reviewed is still current, so only the check of the files can refuse.
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Url}/{Id(reviewed)}/delete",
                new { periodId = setup.PeriodId, rowVersion = Version(reviewed) }),
            HttpStatusCode.Conflict, "storage_center_in_use");
        var current = await ReadAsync(await client.GetAsync($"{Url}/{Id(reviewed)}", Token));
        Assert.Single(current.GetProperty("attachments").EnumerateArray());
    }

    [Fact]
    public async Task ConcurrentFirstDefinitionsInTwoPeriodsNeverCommitTwoCodeLengths()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "Range locks need SQL Server (FARANOU_TEST_SQLSERVER).");
        for (var round = 0; round < 5; round++)
        {
            var first = await SeedAsync();
            var laterId = await factory.WithDatabaseAsync(async db =>
            {
                var company = await db.Companies.SingleAsync(x => x.Id == first.Company.Id, Token);
                var period = await db.FiscalPeriods.SingleAsync(x => x.Id == first.PeriodId, Token);
                var later = new FiscalPeriod
                {
                    TenantId = period.TenantId,
                    CompanyId = company.Id,
                    Title = "دورهٔ بعد",
                    StartDate = period.EndDate.AddDays(1),
                    EndDate = period.EndDate.AddDays(365),
                };
                db.FiscalPeriods.Add(later);
                db.InventoryCodingSettings.Add(new InventoryCodingSettings
                {
                    TenantId = TradeHttp.DeploymentTenantId,
                    CompanyId = company.Id,
                    FiscalPeriodId = later.Id,
                    WarehouseCodeLength = 2,
                    StorageCenterCodeLength = 3,
                });
                await db.SaveChangesAsync(Token);
                return later.Id;
            });
            var second = first with { PeriodId = laterId };
            using var one = await SignInAsync(first);
            using var two = await SignInAsync(second);

            var responses = await Task.WhenAll(
                TradeHttp.SendAsync(one, HttpMethod.Post, Url, Center(first, "مرکز الف")),
                TradeHttp.SendAsync(two, HttpMethod.Post, Url, Center(second, "مرکز ب")));

            Assert.Contains(responses, x => x.IsSuccessStatusCode);
            Assert.All(responses, x => Assert.True(x.IsSuccessStatusCode || x.StatusCode == HttpStatusCode.Conflict, $"{(int)x.StatusCode}"));
            await factory.WithDatabaseAsync(async db =>
            {
                var codes = await db.StorageCenters.Where(x => x.CompanyId == first.Company.Id).Select(x => x.Code).ToListAsync(Token);
                Assert.Single(codes.Select(x => x.Length).Distinct());
            });
        }
    }

    [Fact]
    public async Task StaleRowVersionNeverOverwrites()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var created = await CreateAsync(client, Center(setup, "مرکز یک"));
        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Url}/{Id(created)}",
            Center(setup, "نام تازه", "01", Version(created))));

        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Url}/{Id(created)}",
                Center(setup, "نام کهنه", "01", Version(created))),
            HttpStatusCode.Conflict, "inventory_concurrency_conflict");
        var current = await ReadAsync(await client.GetAsync($"{Url}/{Id(created)}", Token));
        Assert.Equal("نام تازه", current.GetProperty("name").GetString());
    }

    [Fact]
    public async Task CodeLengthIsFixedOnceACenterExists()
    {
        var setup = await SeedAsync(FiscalPeriodStatus.Open,
            [.. All, InventorySettingsEndpoints.CreatePermission, InventorySettingsEndpoints.EditPermission]);
        using var client = await SignInAsync(setup);
        await CreateAsync(client, Center(setup, "مرکز یک"));

        var response = await TradeHttp.SendAsync(client, HttpMethod.Post, "/api/v1/inventory/settings", new
        {
            periodId = setup.PeriodId,
            settings = new
            {
                separator = "-",
                autoCode = true,
                itemSerial = new { enabled = false, kind = "numeric", length = 4 },
                warehouseCodeLength = 2,
                storageCenterCodeLength = 3,
                rules = new { allowManualCode = false, uniqueName = true, uniqueLatinName = false, allowRenameWithTransactions = true, lastLayerOnly = true },
                layers = new[] { new { title = "گروه", kind = "numeric", length = 2 } },
                attributes = Array.Empty<object>(),
            },
        });

        await RefusedAsync(response, HttpStatusCode.Conflict, "inventory_code_length_locked");

        // Settings show the length the records use, so the rest of the form can still be saved.
        var shown = await ReadAsync(await client.GetAsync("/api/v1/inventory/settings", Token));
        Assert.Equal(2, shown.GetProperty("settings").GetProperty("storageCenterCodeLength").GetInt32());
    }

    [Fact]
    public async Task RegionsFormATree_AndAUsedRegionStays()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "Region writes need a serializable transaction (FARANOU_TEST_SQLSERVER).");
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var root = await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, Regions, new { periodId = setup.PeriodId, name = "اصفهان", type = "province", code = "۳۱", phonePrefix = "۰۳۱" }));
        Assert.Equal("province", root.GetProperty("type").GetString());
        Assert.Equal("31", root.GetProperty("code").GetString());
        Assert.Equal("031", root.GetProperty("phonePrefix").GetString());
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, Regions, new { periodId = setup.PeriodId, name = "بی‌نوع" }),
            HttpStatusCode.BadRequest);
        var child = await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, Regions,
            new { periodId = setup.PeriodId, name = "مبارکه", type = "city", parentId = root.GetProperty("id").GetGuid() }));
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, Regions, new { periodId = setup.PeriodId, name = " اصفهان ", type = "province" }),
            HttpStatusCode.Conflict, "storage_duplicate_region");
        await CreateAsync(client, Center(setup, "مرکز", regionId: child.GetProperty("id").GetGuid()));

        foreach (var region in new[] { root, child })
        {
            await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Regions}/{Id(region)}/delete",
                    new { periodId = setup.PeriodId, rowVersion = Version(region) }),
                HttpStatusCode.Conflict, "storage_region_in_use");
        }
    }

    [Fact]
    public async Task ViewerCannotWrite_AndEditorCannotChangeStatusOrDelete()
    {
        var viewer = await SeedAsync(FiscalPeriodStatus.Open, StorageCenterEndpoints.ViewPermission);
        using var reading = await SignInAsync(viewer);
        Assert.Equal(HttpStatusCode.OK, (await reading.GetAsync(Url, Token)).StatusCode);
        await RefusedAsync(await TradeHttp.SendAsync(reading, HttpMethod.Post, Url, Center(viewer, "مرکز")), HttpStatusCode.Forbidden);

        var editor = await SeedAsync(FiscalPeriodStatus.Open, StorageCenterEndpoints.CreatePermission, StorageCenterEndpoints.EditPermission);
        using var writing = await SignInAsync(editor);
        var center = await CreateAsync(writing, Center(editor, "مرکز"));
        await RefusedAsync(await TradeHttp.SendAsync(writing, HttpMethod.Put, $"{Url}/{Id(center)}",
                Center(editor, "مرکز", "01", Version(center), status: "suspended", statusReason: "x")),
            HttpStatusCode.Forbidden, "storage_deactivate_forbidden");
        // A center suspended by someone else: its reason is part of the status, so editing alone cannot change it.
        await factory.WithDatabaseAsync(async db =>
        {
            var stored = await db.StorageCenters.SingleAsync(x => x.Id == Guid.Parse(Id(center)), Token);
            stored.Status = StorageCenterStatus.Suspended;
            stored.StatusReason = "دلیل نخست";
            await db.SaveChangesAsync(Token);
        });
        var suspended = await ReadAsync(await writing.GetAsync($"{Url}/{Id(center)}", Token));
        await RefusedAsync(await TradeHttp.SendAsync(writing, HttpMethod.Put, $"{Url}/{Id(center)}",
                Center(editor, "مرکز", "01", Version(suspended), status: "suspended", statusReason: "دلیل بی‌اجازه")),
            HttpStatusCode.Forbidden, "storage_deactivate_forbidden");
        await RefusedAsync(await TradeHttp.SendAsync(writing, HttpMethod.Post, $"{Url}/{Id(center)}/delete",
            new { periodId = editor.PeriodId, rowVersion = Version(center) }), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task NotesMessagesAndDockPairs_AreKeptEditedAndRecorded()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var warehouse = await WarehouseAsync(client, setup, "انبار مواد");
        object[] docks = [new { name = "جایگاه یک", isActive = true, isDefault = true }];
        var created = await CreateAsync(client, Center(setup, "مرکز", warehouses: [warehouse], docks: docks,
            notes: [new { title = "نکته", text = "متن", isPinned = true }],
            messages: [new { text = "سلام" }],
            dockPairs: [new { warehouseId = warehouse, dockName = "جایگاه یک" }]));
        var note = Assert.Single(created.GetProperty("notes").EnumerateArray());
        Assert.True(note.GetProperty("isPinned").GetBoolean());
        Assert.NotEqual(string.Empty, note.GetProperty("author").GetString());
        Assert.Single(created.GetProperty("messages").EnumerateArray());
        Assert.Equal(warehouse, Assert.Single(created.GetProperty("dockPairs").EnumerateArray()).GetProperty("warehouseId").GetGuid());

        var updated = await CreateOrUpdateAsync(client, Id(created), Center(setup, "مرکز", "01", Version(created), [warehouse], docks,
            notes: [new { id = note.GetProperty("id").GetGuid(), title = "نکتهٔ تازه", text = "متن", isPinned = false }],
            messages: [new { text = "دوم" }]));
        Assert.Equal("نکتهٔ تازه", Assert.Single(updated.GetProperty("notes").EnumerateArray()).GetProperty("title").GetString());
        Assert.Equal(2, updated.GetProperty("messages").GetArrayLength());
        Assert.Equal(0, updated.GetProperty("dockPairs").GetArrayLength());

        // A pair must use a warehouse and a dock of this center; a note id must belong to it.
        foreach (var bad in new[]
        {
            Center(setup, "مرکز", "01", Version(updated), [warehouse], docks,
                dockPairs: [new { warehouseId = Guid.NewGuid(), dockName = "جایگاه یک" }]),
            Center(setup, "مرکز", "01", Version(updated), [warehouse], docks,
                notes: [new { id = Guid.NewGuid(), title = "ساختگی", text = "", isPinned = false }]),
        })
        {
            await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Url}/{Id(created)}", bad), HttpStatusCode.BadRequest);
        }
    }

    [Fact]
    public async Task AttachmentsAreStoredDownloadedAsBytes_Limited_AndScopedToTheCompany()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var center = await CreateAsync(client, Center(setup, "مرکز"));
        var path = $"{Url}/{Id(center)}/attachments";

        var uploaded = await UploadAsync(client, setup, path, "../نامه.html", [1, 2, 3]);
        Assert.Equal(HttpStatusCode.NoContent, uploaded.StatusCode);
        var file = Assert.Single((await ReadAsync(await client.GetAsync($"{Url}/{Id(center)}", Token)))
            .GetProperty("attachments").EnumerateArray());
        Assert.Equal("نامه.html", file.GetProperty("name").GetString());
        Assert.Equal(3, file.GetProperty("size").GetInt32());

        var download = await client.GetAsync($"{path}/{Id(file)}", Token);
        Assert.Equal("application/octet-stream", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal([1, 2, 3], await download.Content.ReadAsByteArrayAsync(Token));

        await RefusedAsync(await UploadAsync(client, setup, path, "big.bin", new byte[(5 * 1024 * 1024) + 1]),
            HttpStatusCode.RequestEntityTooLarge);

        var kept = await UploadAsync(client, setup, path, "دیگر.txt", [9]);
        Assert.Equal(HttpStatusCode.NoContent, kept.StatusCode);
        // A retry after a lost answer carries the same id and stores nothing twice.
        var retried = new { periodId = setup.PeriodId, uploadId = Guid.NewGuid(), name = "تکرار.txt", content = Convert.ToBase64String([7]) };
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var sent = await TradeHttp.SendAsync(client, HttpMethod.Post, path, retried);
            Assert.Equal(HttpStatusCode.NoContent, sent.StatusCode);
        }

        // An accepted upload stays acknowledged even if the content rules would now refuse it; a new one is refused.
        var program = Convert.ToBase64String("#!/"u8.ToArray());
        Assert.Equal(HttpStatusCode.NoContent, (await TradeHttp.SendAsync(client, HttpMethod.Post, path,
            new { periodId = setup.PeriodId, retried.uploadId, name = "تکرار.txt", content = program })).StatusCode);
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, path,
            new { periodId = setup.PeriodId, uploadId = Guid.NewGuid(), name = "تازه.txt", content = program }), HttpStatusCode.BadRequest);

        var listed = (await ReadAsync(await client.GetAsync($"{Url}/{Id(center)}", Token))).GetProperty("attachments").EnumerateArray().ToList();
        var once = Assert.Single(listed, x => x.GetProperty("id").GetGuid() == retried.uploadId);
        await TradeHttp.SendAsync(client, HttpMethod.Post, $"{path}/{Id(once)}/delete", new { periodId = setup.PeriodId });

        // A removal queued in another period is refused like an upload, and the file stays.
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, $"{path}/{Id(file)}/delete", new { periodId = Guid.NewGuid() }),
            HttpStatusCode.Conflict, "inventory_context_changed");
        var removed = await TradeHttp.SendAsync(client, HttpMethod.Post, $"{path}/{Id(file)}/delete", new { periodId = setup.PeriodId });
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        await RefusedAsync(await client.GetAsync($"{path}/{Id(file)}", Token), HttpStatusCode.NotFound);
        file = Assert.Single((await ReadAsync(await client.GetAsync($"{Url}/{Id(center)}", Token)))
            .GetProperty("attachments").EnumerateArray());

        // Seeding the other company replaces the test licence, so only reads by the owner follow this.
        var other = await SeedAsync();
        using var stranger = await SignInAsync(other);
        await RefusedAsync(await stranger.GetAsync($"{path}/{Id(file)}", Token), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ARetriedUploadAfterThePeriodIsClosed_IsNotANewUpload()
    {
        var setup = await SeedAsync(FiscalPeriodStatus.Open,
            [.. All, FiscalPeriodAdministrationEndpoints.ClosePermission]);
        using var client = await SignInAsync(setup);
        var center = await CreateAsync(client, Center(setup, "مرکز"));
        var path = $"{Url}/{Id(center)}/attachments";

        var saved = new
        {
            periodId = setup.PeriodId,
            uploadId = Guid.NewGuid(),
            name = "نامه.txt",
            content = Convert.ToBase64String([4, 5]),
        };
        Assert.Equal(HttpStatusCode.NoContent, (await TradeHttp.SendAsync(client, HttpMethod.Post, path, saved)).StatusCode);

        Assert.True((await TradeHttp.SendAsync(client, HttpMethod.Post,
            $"/api/v1/admin/companies/{setup.Company.Id}/fiscal-periods/{setup.PeriodId}/close")).IsSuccessStatusCode);

        // The same upload id writes nothing, so its answer does not change when the period is closed in between.
        Assert.Equal(HttpStatusCode.NoContent, (await TradeHttp.SendAsync(client, HttpMethod.Post, path, saved)).StatusCode);

        // A new upload is a write and the closed period refuses it.
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, path, new
        {
            periodId = setup.PeriodId,
            uploadId = Guid.NewGuid(),
            name = "تازه.txt",
            content = Convert.ToBase64String([6]),
        }), HttpStatusCode.Conflict, "module_period_read_only");

        Assert.Single((await ReadAsync(await client.GetAsync($"{Url}/{Id(center)}", Token)))
            .GetProperty("attachments").EnumerateArray());
    }

    [Fact]
    public async Task StatusFromTheList_UsesTheRowVersion_NeedsAReason_AndItsOwnPermission()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        await CreateAsync(client, Center(setup, "مرکز", docks: [new { name = "بارانداز", isActive = true, isDefault = true }]));
        var row = Assert.Single((await ReadAsync(await client.GetAsync(Url, Token))).GetProperty("items").EnumerateArray());
        Assert.Equal("بارانداز", row.GetProperty("defaultDock").GetString());

        var path = $"{Url}/{Id(row)}/status";
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, path,
            new { periodId = setup.PeriodId, rowVersion = Version(row), status = "suspended", reason = "" }), HttpStatusCode.BadRequest);
        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, path,
            new { periodId = setup.PeriodId, rowVersion = Version(row), status = "suspended", reason = "انبارگردانی" }));
        var after = Assert.Single((await ReadAsync(await client.GetAsync(Url, Token))).GetProperty("items").EnumerateArray());
        Assert.Equal("suspended", after.GetProperty("status").GetString());
        Assert.Equal("انبارگردانی", after.GetProperty("statusReason").GetString());

        var editor = await SeedAsync(FiscalPeriodStatus.Open, StorageCenterEndpoints.CreatePermission, StorageCenterEndpoints.EditPermission);
        using var writing = await SignInAsync(editor);
        var center = await CreateAsync(writing, Center(editor, "مرکز"));
        await RefusedAsync(await TradeHttp.SendAsync(writing, HttpMethod.Post, $"{Url}/{Id(center)}/status",
            new { periodId = editor.PeriodId, rowVersion = Version(center), status = "suspended", reason = "x" }), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ClosedPeriodIsReadOnly_AndAnotherCompanySeesNothing()
    {
        var closed = await SeedAsync(FiscalPeriodStatus.Closed);
        using var reader = await SignInAsync(closed);
        var list = await ReadAsync(await reader.GetAsync(Url, Token));
        Assert.False(list.GetProperty("allowsWrites").GetBoolean());
        var refused = await TradeHttp.SendAsync(reader, HttpMethod.Post, Url, Center(closed, "مرکز"));
        Assert.False(refused.IsSuccessStatusCode);

        var owner = await SeedAsync();
        using var first = await SignInAsync(owner);
        var center = await CreateAsync(first, Center(owner, "مرکز"));
        var other = await SeedAsync();
        using var second = await SignInAsync(other);
        await RefusedAsync(await second.GetAsync($"{Url}/{Id(center)}", Token), HttpStatusCode.NotFound);
        await RefusedAsync(await second.GetAsync($"{Url}/{Id(center)}/history", Token), HttpStatusCode.NotFound);
        Assert.Equal(0, (await ReadAsync(await second.GetAsync(Url, Token))).GetProperty("items").GetArrayLength());
    }
}
