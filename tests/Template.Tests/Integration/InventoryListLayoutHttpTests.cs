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

/// <summary>Each user's own column layout over the real host and module gate: whose it is and what is refused.</summary>
[Collection(TradeHttp.CollectionName)]
public sealed class InventoryListLayoutHttpTests : IClassFixture<ModuleProbeApplicationFactory>
{
    private const string Layout = "/api/v1/inventory/storage-centers/list-layout";

    private readonly ModuleProbeApplicationFactory factory;

    public InventoryListLayoutHttpTests(ModuleProbeApplicationFactory factory) => this.factory = factory;

    private sealed record Setup(SeededUser User, SeededCompany Company, Guid PeriodId);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<Setup> SeedAsync(FiscalPeriodStatus status = FiscalPeriodStatus.Open)
    {
        // The view permission alone: saving one's own columns is not an edit of any record.
        var (user, company, period) = await TradeHttp.SeedAsync(factory, status, [StorageCenterEndpoints.ViewPermission]);
        var reference = $"layout-ref-{company.Id:N}";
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
                LicensePayload.CurrentFormatVersion, "lic-list-layout-1", ModuleProbeApplicationFactory.InstallationId,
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

    private static Task<HttpResponseMessage> SaveAsync(HttpClient client, Guid companyId, string[] order, string[] hidden) =>
        TradeHttp.SendAsync(client, HttpMethod.Put, Layout, new { order, hidden, companyId });

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static string[] List(JsonElement response, string name) =>
        [.. response.GetProperty("layout").GetProperty(name).EnumerateArray().Select(x => x.GetString()!)];

    private Task<int> StoredCountAsync(Guid companyId) => factory.WithDatabaseAsync(async db =>
        await db.InventoryListLayouts.CountAsync(x => x.CompanyId == companyId, Token));

    [Fact]
    public async Task ASavedLayoutIsReadBack_AndASecondSaveReplacesIt()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        var none = await ReadAsync(await client.GetAsync(Layout, Token));
        Assert.Equal(JsonValueKind.Null, none.GetProperty("layout").ValueKind);

        await ReadAsync(await SaveAsync(client, setup.Company.Id, ["code", "name"], ["phone"]));
        await ReadAsync(await SaveAsync(client, setup.Company.Id, ["name", "code"], []));

        var read = await ReadAsync(await client.GetAsync(Layout, Token));
        Assert.Equal(["name", "code"], List(read, "order"));
        Assert.Empty(List(read, "hidden"));
        Assert.Equal(1, await StoredCountAsync(setup.Company.Id));
    }

    [Fact]
    public async Task OneUserNeverSeesTheLayoutOfAnother()
    {
        var mine = await SeedAsync();
        using var client = await SignInAsync(mine);
        await ReadAsync(await SaveAsync(client, mine.Company.Id, ["code", "name"], []));

        // A layout stored for another user of the same company, written directly so only the read filter is tested.
        var (other, _, _) = await TradeHttp.SeedAsync(factory, FiscalPeriodStatus.Open, [StorageCenterEndpoints.ViewPermission]);
        await factory.WithDatabaseAsync(async db =>
        {
            var row = await db.InventoryListLayouts.SingleAsync(x => x.CompanyId == mine.Company.Id, Token);
            var userId = await db.Users.Where(x => x.Username == other.Username).Select(x => x.Id).SingleAsync(Token);
            row.UserId = userId;
            await db.SaveChangesAsync();
        });

        var read = await ReadAsync(await client.GetAsync(Layout, Token));
        Assert.Equal(JsonValueKind.Null, read.GetProperty("layout").ValueKind);
    }

    [Fact]
    public async Task AClosedPeriodStillKeepsTheUsersColumns()
    {
        var setup = await SeedAsync(FiscalPeriodStatus.Closed);
        using var client = await SignInAsync(setup);

        await ReadAsync(await SaveAsync(client, setup.Company.Id, ["name"], ["code"]));
    }

    [Fact]
    public async Task AnotherCompanyOrInvalidColumnsStoreNothing()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        // A save queued for the user who was signed in before this one.
        var foreign = await TradeHttp.SendAsync(client, HttpMethod.Put, Layout,
            new { order = new[] { "name" }, hidden = Array.Empty<string>(), companyId = setup.Company.Id, account = "someone-else" });
        Assert.Equal(System.Net.HttpStatusCode.Conflict, foreign.StatusCode);
        var moved = await SaveAsync(client, Guid.NewGuid(), ["name"], []);
        Assert.Equal(HttpStatusCode.Conflict, moved.StatusCode);
        Assert.Equal("inventory_list_layout_other_company", await TradeHttp.DetailAsync(moved));

        foreach (var order in new[]
        {
            new[] { "name", "name" },
            ["<script>"],
            [new string('a', 33)],
            [.. Enumerable.Range(0, ListLayoutEndpoints.MaxColumns + 1).Select(i => $"c{i}")],
        })
        {
            var refused = await SaveAsync(client, setup.Company.Id, order, []);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        Assert.Equal(0, await StoredCountAsync(setup.Company.Id));
    }
}
