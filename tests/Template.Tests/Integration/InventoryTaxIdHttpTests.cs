using System.Net;
using System.Text.Json;
using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Inventory;
using Infrastructure.Licensing;
using Microsoft.EntityFrameworkCore;
using Server.Api.Inventory;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>Tax identifiers over the real host and module gate: what is stored, what is refused and whose it is.</summary>
[Collection(TradeHttp.CollectionName)]
public sealed class InventoryTaxIdHttpTests : IClassFixture<ModuleProbeApplicationFactory>
{
    private const string Route = "/api/v1/inventory/tax-ids";
    private const string Code = "2720000019175";

    private static readonly string[] AllPermissions =
    [
        StorageCenterEndpoints.TaxIdViewPermission, StorageCenterEndpoints.TaxIdCreatePermission,
        StorageCenterEndpoints.TaxIdEditPermission, StorageCenterEndpoints.TaxIdDeactivatePermission,
        StorageCenterEndpoints.TaxIdDeletePermission,
    ];

    private readonly ModuleProbeApplicationFactory factory;

    public InventoryTaxIdHttpTests(ModuleProbeApplicationFactory factory) => this.factory = factory;

    private sealed record Setup(SeededUser User, SeededCompany Company, Guid PeriodId);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<Setup> SeedAsync(string[]? permissions = null, FiscalPeriodStatus status = FiscalPeriodStatus.Open)
    {
        var (user, company, period) = await TradeHttp.SeedAsync(factory, status, permissions ?? AllPermissions);
        var reference = $"tax-ref-{company.Id:N}";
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
                LicensePayload.CurrentFormatVersion, "lic-tax-ids-1", ModuleProbeApplicationFactory.InstallationId,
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

    private static object Draft(Setup setup, Guid? id, string code = Code, string? rowVersion = null, decimal vat = 10m,
        string? effectiveOn = "2023-12-06", string? expiresOn = null) => new
    {
        periodId = setup.PeriodId,
        id,
        rowVersion,
        code,
        title = "کیف اداري",
        kind = "publicDomestic",
        vatRate = vat,
        issuedOn = "2025-08-27",
        effectiveOn,
        expiresOn,
    };

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task<JsonElement> CreateAsync(HttpClient client, Setup setup, Guid id, string code = Code) =>
        (await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, Route, Draft(setup, id, code)))).GetProperty("item");

    private Task<int> StoredCountAsync(Guid companyId) => factory.WithDatabaseAsync(async db =>
        await db.InventoryTaxIds.CountAsync(x => x.CompanyId == companyId, Token));

    [Fact]
    public async Task ACreatedIdentifierIsNormalizedListedAndHasItsHistory()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var id = Guid.NewGuid();

        var item = await CreateAsync(client, setup, id, "۲۷۲۰۰۰۰۰۱۹۱۷۵");

        Assert.Equal(Code, item.GetProperty("code").GetString());
        Assert.Equal("کیف اداری", item.GetProperty("title").GetString());
        Assert.Equal("active", item.GetProperty("status").GetString());
        var list = await ReadAsync(await client.GetAsync(Route, Token));
        Assert.Equal(id, list.GetProperty("items")[0].GetProperty("id").GetGuid());
        var history = await ReadAsync(await client.GetAsync($"{Route}/{id}/history", Token));
        Assert.Contains(Code, history.GetRawText());
    }

    [Fact]
    public async Task WrongOrRepeatedValuesStoreNothingMore()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var id = Guid.NewGuid();
        await CreateAsync(client, setup, id);

        foreach (var draft in new[]
        {
            Draft(setup, Guid.NewGuid(), "123"),
            Draft(setup, Guid.NewGuid(), "27200000191AB"),
            Draft(setup, Guid.NewGuid(), "2720000019176", vat: 101m),
            Draft(setup, Guid.NewGuid(), "2720000019176", vat: 1.234m),
            Draft(setup, Guid.NewGuid(), "2720000019176", effectiveOn: "2026-02-01", expiresOn: "2026-01-01"),
        })
        {
            var refused = await TradeHttp.SendAsync(client, HttpMethod.Post, Route, draft);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        var sameCode = await TradeHttp.SendAsync(client, HttpMethod.Post, Route, Draft(setup, Guid.NewGuid()));
        Assert.Equal("inventory_tax_id_code_taken", await TradeHttp.DetailAsync(sameCode));
        var again = await TradeHttp.SendAsync(client, HttpMethod.Post, Route, Draft(setup, id, "2720000019999"));
        Assert.Equal("inventory_tax_id_already_created", await TradeHttp.DetailAsync(again));
        Assert.Equal(1, await StoredCountAsync(setup.Company.Id));
    }

    [Fact]
    public async Task AStaleVersionNeitherChangesNorDeletes_AndAFreshOneDoesBoth()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var id = Guid.NewGuid();
        var created = await CreateAsync(client, setup, id);
        var first = created.GetProperty("rowVersion").GetString()!;

        var noReason = await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Route}/{id}/status",
            new { periodId = setup.PeriodId, rowVersion = first, status = "inactive", reason = " " });
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        var suspended = (await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Route}/{id}/status",
            new { periodId = setup.PeriodId, rowVersion = first, status = "suspended", reason = "بررسی" }))).GetProperty("item");
        var second = suspended.GetProperty("rowVersion").GetString()!;

        var staleEdit = await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Route}/{id}", Draft(setup, null, rowVersion: first, vat: 9m));
        Assert.Equal(HttpStatusCode.Conflict, staleEdit.StatusCode);
        var staleDelete = await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Route}/{id}/delete",
            new { periodId = setup.PeriodId, rowVersion = first });
        Assert.Equal(HttpStatusCode.Conflict, staleDelete.StatusCode);

        var deleted = await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Route}/{id}/delete",
            new { periodId = setup.PeriodId, rowVersion = second });
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(0, await StoredCountAsync(setup.Company.Id));
    }

    [Fact]
    public async Task AnotherCompanyNeverReadsOrChangesAnIdentifier()
    {
        var owner = await SeedAsync();
        using var ownerClient = await SignInAsync(owner);
        var id = Guid.NewGuid();
        var version = (await CreateAsync(ownerClient, owner, id)).GetProperty("rowVersion").GetString();

        var other = await SeedAsync();
        using var client = await SignInAsync(other);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Route}/{id}", Token)).StatusCode);
        Assert.Equal(0, (await ReadAsync(await client.GetAsync(Route, Token))).GetProperty("items").GetArrayLength());
        var delete = await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Route}/{id}/delete",
            new { periodId = other.PeriodId, rowVersion = version });
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        // The same official code is free in another company.
        await CreateAsync(client, other, Guid.NewGuid());
    }

    [Fact]
    public async Task ViewingAloneAndAClosedPeriodAllowNoWrite()
    {
        var viewer = await SeedAsync([StorageCenterEndpoints.TaxIdViewPermission]);
        using var client = await SignInAsync(viewer);
        var refused = await TradeHttp.SendAsync(client, HttpMethod.Post, Route, Draft(viewer, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        var closed = await SeedAsync(status: FiscalPeriodStatus.Closed);
        using var closedClient = await SignInAsync(closed);
        var late = await TradeHttp.SendAsync(closedClient, HttpMethod.Post, Route, Draft(closed, Guid.NewGuid()));
        Assert.False(late.IsSuccessStatusCode);
        Assert.Equal(0, await StoredCountAsync(viewer.Company.Id) + await StoredCountAsync(closed.Company.Id));
    }

    [Fact]
    public async Task CreatingAloneOpensTheNewFormButReadsNoIdentifier()
    {
        var setup = await SeedAsync([StorageCenterEndpoints.TaxIdCreatePermission]);
        using var client = await SignInAsync(setup);

        await ReadAsync(await client.GetAsync($"{Route}/options", Token));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Route, Token)).StatusCode);
    }

    [Fact]
    public async Task AFileWithOneWrongRowStoresNothing_AndARightOneStoresEveryRow()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        string[] headers = ["شناسه", "نام کالا و خدمات", "نوع", "ارزش افزوده (٪)", "تاریخ ایجاد", "تاریخ اجرا", "تاریخ انقضا"];
        byte[] File(params IReadOnlyList<string>[] rows) => WarehouseWorkbook.Write("شناسه", headers, rows);
        Task<HttpResponseMessage> Import(byte[] content) =>
            TradeHttp.SendAsync(client, HttpMethod.Post, $"{Route}/import", new { periodId = setup.PeriodId, content });

        var wrong = await Import(File(
            [Code, "کیف", "عمومی داخل", "10", "۱۴۰۴/۰۶/۰۵", "", ""],
            ["2720000276349", "چمدان", "ناشناخته", "10", "1404/13/01", "", ""]));
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal(0, await StoredCountAsync(setup.Company.Id));

        // A preview reports each row and stores nothing.
        var preview = await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Route}/import", new
        {
            periodId = setup.PeriodId,
            preview = true,
            content = File([Code, "کیف", "عمومی داخل", "10", "", "", ""], ["2720000276349", "چمدان", "ناشناخته", "10", "", "", ""]),
        }));
        var rows = preview.GetProperty("rows");
        Assert.Equal(2, rows.GetArrayLength());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, rows[0].GetProperty("problem").ValueKind);
        Assert.False(string.IsNullOrEmpty(rows[1].GetProperty("problem").GetString()));
        Assert.Equal(0, await StoredCountAsync(setup.Company.Id));

        var right = await ReadAsync(await Import(File(
            [Code, "کیف", "عمومی داخل", "10", "۱۴۰۴/۰۶/۰۵", "", ""],
            ["2720000276349", "چمدان", "عمومی وارداتی", "۹", "", "", ""])));
        Assert.Equal(2, right.GetProperty("created").GetInt32());

        var export = await client.GetAsync($"{Route}/export", Token);
        var sheet = WarehouseWorkbook.ReadTemplate(await export.Content.ReadAsByteArrayAsync(Token), headers, out _);
        Assert.Equal([Code, "2720000276349"], sheet!.Select(x => x.Cells[0]));
        Assert.Equal("1404/06/05", sheet![0].Cells[4]);
    }

    [Fact]
    public async Task ItsListLayoutAndPrintTemplatesAreKept()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Route}/list-layout",
            new { order = new[] { "name", "code" }, hidden = Array.Empty<string>(), companyId = setup.Company.Id }));
        await ReadAsync(await client.GetAsync($"{Route}/print-templates", Token));
    }
}
