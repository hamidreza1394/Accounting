using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Inventory;
using Infrastructure.Licensing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Server.Api.Inventory;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// The shared print layouts over the real host, module gate and database provider: who may read them, who may save
/// them, which company they belong to, and what happens when two saves meet.
/// </summary>
[Collection(TradeHttp.CollectionName)]
public sealed class InventoryPrintTemplateHttpTests : IClassFixture<ModuleProbeApplicationFactory>
{
    private const string Templates = "/api/v1/inventory/storage-centers/print-templates";

    private static readonly string[] Writer =
    [
        StorageCenterEndpoints.ViewPermission, StorageCenterEndpoints.CreatePermission, StorageCenterEndpoints.EditPermission,
        StorageCenterEndpoints.WarehouseViewPermission, StorageCenterEndpoints.WarehouseCreatePermission,
        StorageCenterEndpoints.WarehouseEditPermission,
    ];

    private readonly ModuleProbeApplicationFactory factory;

    public InventoryPrintTemplateHttpTests(ModuleProbeApplicationFactory factory) => this.factory = factory;

    private sealed record Setup(SeededUser User, SeededCompany Company, Guid PeriodId, string Reference);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<Setup> SeedAsync(params string[] permissions)
    {
        var (user, company, period) = await TradeHttp.SeedAsync(factory, FiscalPeriodStatus.Open, permissions.Length == 0 ? Writer : permissions);
        var reference = $"print-ref-{company.Id:N}";
        await ActivateAsync(company.Id, reference);
        Grant(reference);
        return new Setup(user, company, period, reference);
    }

    /// <summary>A second company of the same user, so a work context that moved can be reproduced for real.</summary>
    private async Task<Setup> SeedOtherCompanyAsync(Setup first)
    {
        var (company, period) = await TradeHttp.SeedCompanyForUserAsync(factory, first.User, FiscalPeriodStatus.Open, Writer);
        var reference = $"print-ref-{company.Id:N}";
        await ActivateAsync(company.Id, reference);
        Grant(first.Reference, reference);
        return new Setup(first.User, company, period, reference);
    }

    private Task ActivateAsync(Guid companyId, string reference) =>
        factory.WithDatabaseAsync(async db =>
        {
            var now = DateTime.UtcNow;
            db.CompanySetupRecords.Add(new CompanySetupRecord
            {
                CompanyId = companyId,
                CompanyReference = reference,
                InstallationId = ModuleProbeApplicationFactory.InstallationId,
                CreatedAtUtc = now,
            });
            db.CompanyModuleActivations.Add(new CompanyModuleActivation
            {
                CompanyId = companyId,
                TenantId = TradeHttp.DeploymentTenantId,
                SubsystemCode = CompanyModuleSubsystems.Inventory,
                IsEnabled = true,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
            });
            await db.SaveChangesAsync();
        });

    private void Grant(params string[] references) =>
        factory.License.Result = CustomerLicenseRuntimeResult.Usable(
            LicenseStatus.Valid,
            new LicensePayload(
                LicensePayload.CurrentFormatVersion, "lic-print-templates-1", ModuleProbeApplicationFactory.InstallationId,
                "FARANOU", LicensePayload.KindPerpetual, DateTimeOffset.UtcNow, null, null, 0, 1, LicenseLimits.Empty)
            {
                CompanyEntitlements = [.. references.Select(reference => new CompanyLicenseEntitlement(reference, [CompanyModuleSubsystems.Inventory], 10, []))],
            });

    private async Task<HttpClient> SignInAsync(Setup setup, WebApplicationFactory<Program>? host = null)
    {
        var client = TradeHttp.Create(host ?? factory, out _);
        await Browser.SignInAsync(client, setup.User);
        await TradeHttp.SelectContextAsync(client, setup.Company.Id, setup.PeriodId);
        return client;
    }

    /// <summary>One drawn element; `type` and `src` are given when a test needs a value of another type.</summary>
    private static Dictionary<string, object?> Element(object? type = null, string? source = null)
    {
        var element = new Dictionary<string, object?>
        {
            ["id"] = 1,
            ["type"] = type ?? "text",
            ["text"] = "متن",
            ["x"] = 10,
            ["y"] = 10,
            ["w"] = 100,
            ["fs"] = 12,
            ["align"] = "right",
            ["color"] = "#142f47",
            ["lock"] = false,
        };
        if (source is not null)
        {
            element["src"] = source;
        }

        return element;
    }

    /// <summary>A store shaped exactly like the one the designer sends.</summary>
    private static Dictionary<string, object?> Content(string title = "چاپ آزمایشی", string logo = "", object? type = null, string? source = null)
    {
        var doc = new Dictionary<string, object?>
        {
            ["kind"] = "list",
            ["theme"] = "formal",
            ["title"] = title,
            ["size"] = "A4",
            ["orient"] = "p",
            ["margin"] = 10,
            ["font"] = 11,
            ["rowH"] = 28,
            ["accent"] = "#142f47",
            ["watermark"] = "",
            ["footer"] = "",
            ["logo"] = true,
            ["company"] = true,
            ["date"] = true,
            ["user"] = true,
            ["pageNo"] = true,
            ["total"] = true,
            ["zebra"] = true,
            ["borders"] = true,
            ["rowNo"] = true,
            ["mark"] = true,
            ["summary"] = true,
            ["bw"] = false,
            ["statuses"] = new Dictionary<string, object?> { ["active"] = true, ["suspended"] = true, ["inactive"] = false },
            ["sec"] = new Dictionary<string, object?> { ["basic"] = true },
            ["sortBy"] = "code",
            ["groupBy"] = "",
            ["cols"] = new[] { new Dictionary<string, object?> { ["id"] = "code", ["on"] = true, ["w"] = 1 } },
            ["extras"] = new[] { Element(type, source) },
        };

        return new Dictionary<string, object?>
        {
            ["defaultId"] = "a",
            ["logo"] = logo,
            ["layouts"] = new[] { new Dictionary<string, object?> { ["id"] = "a", ["name"] = title, ["doc"] = doc } },
        };
    }

    private static Task<HttpResponseMessage> SaveAsync(
        HttpClient client, Setup setup, object? content = null, string? rowVersion = null, Guid? companyId = null) =>
        TradeHttp.SendAsync(client, HttpMethod.Put, Templates, new
        {
            content = content ?? Content(),
            rowVersion,
            companyId = companyId ?? setup.Company.Id,
        });

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string? code = null)
    {
        Assert.Equal(status, response.StatusCode);
        if (code is not null)
        {
            Assert.Equal(code, await TradeHttp.DetailAsync(response));
        }
    }

    private static string NameOf(JsonElement response) =>
        response.GetProperty("content").GetProperty("layouts")[0].GetProperty("name").GetString()!;

    private Task<int> StoredCountAsync(params Guid[] companies) => factory.WithDatabaseAsync(async db =>
        await db.InventoryPrintTemplates.CountAsync(x => companies.Contains(x.CompanyId), Token));

    [Fact]
    public async Task SaveStoresTheLayoutsOfTheContext_AndAReadNamesTheCompany()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        var saved = await ReadAsync(await SaveAsync(client, setup));
        Assert.Equal(setup.Company.Id, saved.GetProperty("companyId").GetGuid());
        // The version of what was stored comes back, so the next save of this browser can name it.
        Assert.Equal(JsonValueKind.String, saved.GetProperty("rowVersion").ValueKind);
        Assert.Equal(JsonValueKind.Object, saved.GetProperty("content").ValueKind);

        var read = await ReadAsync(await client.GetAsync(Templates, Token));
        Assert.Equal(setup.Company.Id, read.GetProperty("companyId").GetGuid());
        Assert.Equal("چاپ آزمایشی", NameOf(read));

        await factory.WithDatabaseAsync(async db =>
        {
            var row = await db.InventoryPrintTemplates.SingleAsync(x => x.CompanyId == setup.Company.Id, Token);
            // The tenant of a stored layout comes from the verified context, never from the request body.
            Assert.Equal(TradeHttp.DeploymentTenantId, row.TenantId);
            Assert.Equal("storage-centers", row.Kind);
        });
    }

    [Fact]
    public async Task AViewerReadsTheLayoutsButCannotSaveThem()
    {
        var setup = await SeedAsync(StorageCenterEndpoints.ViewPermission);
        using var client = await SignInAsync(setup);

        var read = await ReadAsync(await client.GetAsync(Templates, Token));
        Assert.Equal(setup.Company.Id, read.GetProperty("companyId").GetGuid());
        Assert.Equal(JsonValueKind.Null, read.GetProperty("content").ValueKind);

        await RefusedAsync(await SaveAsync(client, setup), HttpStatusCode.Forbidden);
        Assert.Equal(0, await StoredCountAsync(setup.Company.Id));
    }

    [Fact]
    public async Task TheLayoutsOfAnotherCompanyAreNeverStored()
    {
        var mine = await SeedAsync();
        var other = await SeedOtherCompanyAsync(mine);
        using var client = await SignInAsync(mine);

        // The layouts were read in the other company, so this context must not receive them.
        await RefusedAsync(
            await SaveAsync(client, mine, Content("چاپ شرکت دیگر"), companyId: other.Company.Id),
            HttpStatusCode.Conflict, "inventory_print_template_other_company");
        Assert.Equal(0, await StoredCountAsync(mine.Company.Id, other.Company.Id));

        // A request that cannot say which company it read the layouts of is refused, not guessed.
        await RefusedAsync(
            await TradeHttp.SendAsync(client, HttpMethod.Put, Templates, new { content = Content(), rowVersion = (string?)null }),
            HttpStatusCode.Conflict, "inventory_print_template_other_company");
        Assert.Equal(0, await StoredCountAsync(mine.Company.Id, other.Company.Id));

        // The company that owns them stores its own set, and that set is what the read answers with.
        await ReadAsync(await SaveAsync(client, mine, Content("چاپ شرکت من")));
        Assert.Equal("چاپ شرکت من", NameOf(await ReadAsync(await client.GetAsync(Templates, Token))));

        // Read in the company the save was refused for, the same request matches and nothing of the other company shows.
        using var theirs = await SignInAsync(other);
        var readThere = await ReadAsync(await theirs.GetAsync(Templates, Token));
        Assert.Equal(other.Company.Id, readThere.GetProperty("companyId").GetGuid());
        Assert.Equal(JsonValueKind.Null, readThere.GetProperty("content").ValueKind);
        await ReadAsync(await SaveAsync(theirs, other, Content("چاپ شرکت دیگر")));
        Assert.Equal("چاپ شرکت دیگر", NameOf(await ReadAsync(await theirs.GetAsync(Templates, Token))));
    }

    [Fact]
    public async Task ContentTheDesignerCouldNotReadBackIsRefusedWhole()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        foreach (var content in new object[]
        {
            // An element whose `type` is not a string breaks every reader of the stored layouts.
            Content(type: new { toString = (string?)null }),
            Content(source: "https://example.test/logo.png"),
            Content(logo: "data:image/svg+xml;base64,AAAA"),
            new Dictionary<string, object?> { ["defaultId"] = "a", ["logo"] = "", ["layouts"] = Array.Empty<object>() },
        })
        {
            await RefusedAsync(
                await SaveAsync(client, setup, content),
                HttpStatusCode.BadRequest, "inventory_print_template_invalid");
        }

        Assert.Equal(0, await StoredCountAsync(setup.Company.Id));
    }

    [Fact]
    public async Task StaleVersionIsRefusedWithoutOverwriting()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var first = await ReadAsync(await SaveAsync(client, setup, Content("چاپ اول")));
        var version = first.GetProperty("rowVersion").GetString()!;

        await ReadAsync(await SaveAsync(client, setup, Content("چاپ دوم"), version));
        await RefusedAsync(
            await SaveAsync(client, setup, Content("چاپ کهنه"), version),
            HttpStatusCode.Conflict, "inventory_print_template_changed");
        Assert.Equal("چاپ دوم", NameOf(await ReadAsync(await client.GetAsync(Templates, Token))));
    }

    [Fact]
    public async Task TwoFirstSavesAtOnce_StoreOneSetAndTellTheOther()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var setup = await SeedAsync();
        using var one = await SignInAsync(setup);
        using var two = await SignInAsync(setup);

        var responses = await Task.WhenAll(
            SaveAsync(one, setup, Content("چاپ الف")),
            SaveAsync(two, setup, Content("چاپ ب")));

        // Exactly one of the two wins; the other is told that the layouts were saved in between and stores nothing.
        Assert.Equal(1, responses.Count(response => response.IsSuccessStatusCode));
        await RefusedAsync(responses.Single(response => !response.IsSuccessStatusCode),
            HttpStatusCode.Conflict, "inventory_print_template_changed");

        Assert.Equal(1, await StoredCountAsync(setup.Company.Id));
        var stored = await ReadAsync(await one.GetAsync(Templates, Token));
        Assert.False(string.IsNullOrWhiteSpace(stored.GetProperty("rowVersion").GetString()));
    }

    [Fact]
    public async Task TheThreeFormsKeepTheirOwnLayouts()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, Templates,
            new { content = Content("چاپ مراکز"), rowVersion = (string?)null, companyId = setup.Company.Id }));
        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, "/api/v1/inventory/warehouses/print-templates",
            new { content = Content("چاپ انبارها"), rowVersion = (string?)null, companyId = setup.Company.Id }));

        Assert.Equal("چاپ مراکز", NameOf(await ReadAsync(await client.GetAsync(Templates, Token))));
        Assert.Equal("چاپ انبارها", NameOf(await ReadAsync(await client.GetAsync("/api/v1/inventory/warehouses/print-templates", Token))));
        Assert.Equal(2, await StoredCountAsync(setup.Company.Id));
    }
}
