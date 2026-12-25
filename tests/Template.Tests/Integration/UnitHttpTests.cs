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

/// <summary>Units of measure over the real host, module gate and database provider.</summary>
[Collection(TradeHttp.CollectionName)]
public sealed class UnitHttpTests : IClassFixture<ModuleProbeApplicationFactory>
{
    private const string Url = "/api/v1/inventory/units";

    private static readonly string[] All =
    [
        StorageCenterEndpoints.UnitViewPermission, StorageCenterEndpoints.UnitCreatePermission,
        StorageCenterEndpoints.UnitEditPermission, StorageCenterEndpoints.UnitDeactivatePermission,
        StorageCenterEndpoints.UnitDeletePermission,
    ];

    private readonly ModuleProbeApplicationFactory factory;

    public UnitHttpTests(ModuleProbeApplicationFactory factory) => this.factory = factory;

    private sealed record Setup(SeededUser User, SeededCompany Company, Guid PeriodId);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<Setup> SeedAsync(FiscalPeriodStatus status = FiscalPeriodStatus.Open, params string[] permissions)
    {
        var (user, company, period) = await TradeHttp.SeedAsync(factory, status, permissions.Length == 0 ? All : permissions);
        var reference = $"unit-ref-{company.Id:N}";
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
                LicensePayload.CurrentFormatVersion, "lic-units-000001", ModuleProbeApplicationFactory.InstallationId,
                "FARANOU", LicensePayload.KindPerpetual, DateTimeOffset.UtcNow, null, null, 0, 1, LicenseLimits.Empty)
            {
                CompanyEntitlements = [new CompanyLicenseEntitlement(reference, [CompanyModuleSubsystems.Inventory], 10, [])],
            });
        return new Setup(user, company, period);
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

    private static async Task<JsonElement> CreateAsync(HttpClient client, Setup setup, string name, string dimension = "weight") =>
        await ReadAsync(await PostAsync(client, Url, new { periodId = setup.PeriodId, name, dimension }));

    private static async Task<string> WorkbookTextAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var archive = new System.IO.Compression.ZipArchive(await response.Content.ReadAsStreamAsync(Token));
        var text = new System.Text.StringBuilder();
        foreach (var entry in archive.Entries.Where(x => x.FullName.EndsWith(".xml", StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(entry.Open());
            text.Append(System.Net.WebUtility.HtmlDecode(await reader.ReadToEndAsync(Token)));
        }

        return text.ToString();
    }

    private static string Id(JsonElement detail) => detail.GetProperty("id").GetString()!;

    private static string Version(JsonElement detail) => detail.GetProperty("rowVersion").GetString()!;

    [Fact]
    public async Task CreateGivesRunningCodes_AndNamesAreUniquePerPeriod()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        var first = await CreateAsync(client, setup, "كيلوگرم");
        var second = await CreateAsync(client, setup, "متر", "length");

        Assert.Equal("کیلوگرم", first.GetProperty("name").GetString());
        Assert.Equal(1, first.GetProperty("code").GetInt32());
        Assert.Equal(2, second.GetProperty("code").GetInt32());
        await RefusedAsync(await PostAsync(client, Url, new { periodId = setup.PeriodId, name = "کیلوگرم", dimension = "weight" }),
            HttpStatusCode.Conflict, "inventory_duplicate_unit");
        foreach (var bad in new object[]
        {
            new { periodId = setup.PeriodId, name = "  ", dimension = "weight" },
            new { periodId = setup.PeriodId, name = "لیتر", dimension = "money" },
            new { periodId = setup.PeriodId, name = "لیتر" },
            new { periodId = setup.PeriodId, name = "لیتر", dimension = "volume", status = "suspended" },
        })
        {
            await RefusedAsync(await PostAsync(client, Url, bad), HttpStatusCode.BadRequest);
        }

        Assert.Equal(2, (await ReadAsync(await client.GetAsync(Url, Token))).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task ExportAndTemplateAreWorkbooks_AndImportRejectsAWrongFile()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        await CreateAsync(client, setup, "کیلوگرم");

        var first = (await ReadAsync(await client.GetAsync(Url, Token))).GetProperty("items")[0].GetProperty("id").GetString();
        foreach (var response in new[]
        {
            await client.GetAsync($"{Url}/export?id={first}", Token),
            await client.GetAsync($"{Url}/import-template", Token),
        })
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", response.Content.Headers.ContentType?.MediaType);
        }

        var listed = (await ReadAsync(await client.GetAsync(Url, Token))).GetProperty("items")[0];
        var asOf = Uri.EscapeDataString(listed.GetProperty("updatedAtUtc").GetString()!.TrimEnd('Z'));
        await CreateAsync(client, setup, "گرم");
        var before = await WorkbookTextAsync(await client.GetAsync($"{Url}/export?asOf={asOf}", Token));
        Assert.Contains("کیلوگرم", before, StringComparison.Ordinal);
        Assert.DoesNotContain(">گرم<", before, StringComparison.Ordinal);
        Assert.Contains(">گرم<", await WorkbookTextAsync(await client.GetAsync($"{Url}/export", Token)), StringComparison.Ordinal);

        await RefusedAsync(await PostAsync(client, $"{Url}/import", new { periodId = setup.PeriodId, content = new byte[] { 1, 2, 3 } }),
            HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AnotherCompanyNeverSeesAUnit()
    {
        var owner = await SeedAsync();
        using var first = await SignInAsync(owner);
        var unit = await CreateAsync(first, owner, "کیلوگرم");

        var other = await SeedAsync();
        using var second = await SignInAsync(other);

        await RefusedAsync(await second.GetAsync($"{Url}/{Id(unit)}", Token), HttpStatusCode.NotFound);
        await RefusedAsync(await second.GetAsync($"{Url}/{Id(unit)}/history", Token), HttpStatusCode.NotFound);
        Assert.Equal(0, (await ReadAsync(await second.GetAsync(Url, Token))).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task ViewerCannotWrite_AndClosedPeriodIsReadOnly()
    {
        var viewer = await SeedAsync(FiscalPeriodStatus.Open, StorageCenterEndpoints.UnitViewPermission);
        using var reader = await SignInAsync(viewer);
        await ReadAsync(await reader.GetAsync(Url, Token));
        await RefusedAsync(await PostAsync(reader, Url, new { periodId = viewer.PeriodId, name = "الف", dimension = "count" }),
            HttpStatusCode.Forbidden);

        var closed = await SeedAsync(FiscalPeriodStatus.Closed);
        using var client = await SignInAsync(closed);
        Assert.False((await ReadAsync(await client.GetAsync(Url, Token))).GetProperty("allowsWrites").GetBoolean());
        Assert.False((await PostAsync(client, Url, new { periodId = closed.PeriodId, name = "الف", dimension = "count" })).IsSuccessStatusCode);
    }

    [Fact]
    public async Task OneNoteSentTwiceIsRefused()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var created = await ReadAsync(await PostAsync(client, Url,
            new { periodId = setup.PeriodId, name = "متر", dimension = "weight", notes = new[] { new { title = "یک", text = "" } } }));
        var note = created.GetProperty("notes")[0].GetProperty("id").GetString();

        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Url}/{Id(created)}", new
        {
            periodId = setup.PeriodId, rowVersion = Version(created), name = "متر", dimension = "weight",
            notes = new[] { new { id = note, title = "اول", text = "" }, new { id = note, title = "دوم", text = "" } },
        }), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task EditStatusHistoryAndDelete_GuardTheRowVersion()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var created = await CreateAsync(client, setup, "کیلوگرم");

        var edited = await ReadAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Url}/{Id(created)}",
            new { periodId = setup.PeriodId, rowVersion = Version(created), name = "گرم", shortName = "g", dimension = "weight" }));
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Url}/{Id(created)}",
                new { periodId = setup.PeriodId, rowVersion = Version(created), name = "کهنه", dimension = "weight" }),
            HttpStatusCode.Conflict, "inventory_concurrency_conflict");

        var status = await PostAsync(client, $"{Url}/{Id(created)}/status",
            new { periodId = setup.PeriodId, rowVersion = Version(edited), status = "inactive", reason = "دیگر به کار نمی‌رود" });
        Assert.Equal(HttpStatusCode.NoContent, status.StatusCode);
        var current = await ReadAsync(await client.GetAsync($"{Url}/{Id(created)}", Token));
        Assert.Equal("inactive", current.GetProperty("status").GetString());
        Assert.Equal(3, (await ReadAsync(await client.GetAsync($"{Url}/{Id(created)}/history", Token))).GetArrayLength());

        var deleted = await PostAsync(client, $"{Url}/{Id(created)}/delete",
            new { periodId = setup.PeriodId, rowVersion = Version(current) });
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await RefusedAsync(await client.GetAsync($"{Url}/{Id(created)}", Token), HttpStatusCode.NotFound);
    }
}
