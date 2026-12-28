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
        var kilo = Check(Id(await CreateAsync(client, setup, "کیلوگرم")));

        foreach (var response in new[]
        {
            await client.GetAsync($"{Url}/export?periodId={setup.PeriodId}&codes={Bits(1)}&check={kilo}", Token),
            await client.GetAsync($"{Url}/import-template", Token),
        })
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", response.Content.Headers.ContentType?.MediaType);
        }

        // Only what was selected, even when more has been added since.
        await CreateAsync(client, setup, "گرم");
        var one = await WorkbookTextAsync(await client.GetAsync($"{Url}/export?periodId={setup.PeriodId}&codes={Bits(1)}&check={kilo}", Token));
        Assert.Contains("کیلوگرم", one, StringComparison.Ordinal);
        Assert.DoesNotContain(">گرم<", one, StringComparison.Ordinal);
        await RefusedAsync(await client.GetAsync($"{Url}/export?periodId={Guid.NewGuid()}&codes={Bits(1)}&check={kilo}", Token), HttpStatusCode.Conflict);
        await RefusedAsync(await client.GetAsync($"{Url}/export?periodId={setup.PeriodId}&codes={Bits(1, 2, 3)}", Token),
            HttpStatusCode.Conflict, "inventory_unit_selection_changed");
        // The same code naming another unit than the one read is refused, not exported in its place.
        await RefusedAsync(await client.GetAsync($"{Url}/export?periodId={setup.PeriodId}&codes={Bits(1)}&check={Check(Guid.NewGuid().ToString())}", Token),
            HttpStatusCode.Conflict, "inventory_unit_selection_changed");
        foreach (var bad in new[] { "", "1", "0.AQ", "1.", "1.!!", "1.AA" })
        {
            await RefusedAsync(await client.GetAsync($"{Url}/export?periodId={setup.PeriodId}&codes={bad}", Token), HttpStatusCode.BadRequest);
        }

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
    public async Task PrintTemplatesAreSharedByTheCompany_AndSavingNeedsTheEditPermission()
    {
        const string url = "/api/v1/inventory/units/print-templates";
        var content = new { defaultId = "a", logo = "", layouts = new[] { new { id = "a", name = "استاندارد", doc = new { extras = Array.Empty<object>() } } } };

        var owner = await SeedAsync();
        using var first = await SignInAsync(owner);
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(await first.GetAsync(url, Token))).GetProperty("content").ValueKind);
        // The save names the company the layouts were read in; a body without it is refused rather than guessed.
        await ReadAsync(await TradeHttp.SendAsync(first, HttpMethod.Put, url, new { content, rowVersion = (string?)null, companyId = owner.Company.Id }));
        var saved = await ReadAsync(await first.GetAsync(url, Token));
        Assert.Equal("a", saved.GetProperty("content").GetProperty("defaultId").GetString());

        // A save that did not read the stored layouts must not replace them.
        await RefusedAsync(await TradeHttp.SendAsync(first, HttpMethod.Put, url, new { content, rowVersion = (string?)null, companyId = owner.Company.Id }),
            HttpStatusCode.Conflict, "inventory_print_template_changed");
        await RefusedAsync(await TradeHttp.SendAsync(first, HttpMethod.Put, url, new { content = new { layouts = Array.Empty<object>() }, rowVersion = Version(saved), companyId = owner.Company.Id }),
            HttpStatusCode.BadRequest, "inventory_print_template_invalid");

        var other = await SeedAsync();
        using var second = await SignInAsync(other);
        Assert.Equal(JsonValueKind.Null, (await ReadAsync(await second.GetAsync(url, Token))).GetProperty("content").ValueKind);

        var viewer = await SeedAsync(FiscalPeriodStatus.Open, StorageCenterEndpoints.UnitViewPermission);
        using var reader = await SignInAsync(viewer);
        await ReadAsync(await reader.GetAsync(url, Token));
        await RefusedAsync(await TradeHttp.SendAsync(reader, HttpMethod.Put, url, new { content, rowVersion = (string?)null, companyId = viewer.Company.Id }),
            HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ADeletedUnitGivesItsCodeBackInTheSameYear()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "The filtered unique index needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var first = await SeedAsync();
        using var client = await SignInAsync(first);
        var kilo = await CreateAsync(client, first, "کیلوگرم");
        await CreateAsync(client, first, "متر", "length");
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(client, $"{Url}/{Id(kilo)}/delete",
            new { periodId = first.PeriodId, rowVersion = Version(kilo) })).StatusCode);

        Assert.Equal(1, (await ReadAsync(await client.GetAsync($"{Url}/options", Token))).GetProperty("nextCode").GetInt32());
        await CreateAsync(client, first, "لیتر", "volume");
        await CreateAsync(client, first, "تن");

        Assert.Equal(new[] { 1, 2, 3 }, (await ListAsync(client)).Select(x => x.Code).Order().ToArray());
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

    private async Task<Setup> LaterPeriodAsync(Setup first)
    {
        var later = await factory.WithDatabaseAsync(async db =>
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
        return first with { PeriodId = later };
    }

    /// <summary>The selection as the client sends it: «first.bits».</summary>
    private static string Bits(params int[] codes)
    {
        var first = codes.Min();
        var bytes = new byte[((codes.Max() - first) / 8) + 1];
        foreach (var code in codes)
        {
            bytes[(code - first) / 8] |= (byte)(1 << ((code - first) % 8));
        }

        return $"{first}.{Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')}";
    }

    /// <summary>The client's FNV-1a of the unit ids in code order.</summary>
    private static string Check(params string[] ids) => string.Join(',', ids)
        .Aggregate(2166136261u, (hash, c) => unchecked((hash ^ c) * 16777619u)).ToString("x8", System.Globalization.CultureInfo.InvariantCulture);

    private static async Task<List<(string Id, int Code, string Name)>> ListAsync(HttpClient client) =>
        (await ReadAsync(await client.GetAsync(Url, Token))).GetProperty("items").EnumerateArray()
            .Select(x => (x.GetProperty("id").GetString()!, x.GetProperty("code").GetInt32(), x.GetProperty("name").GetString()!))
            .ToList();

    [Fact]
    public async Task ALaterPeriodGetsItsOwnCopy_AndChangingItLeavesTheEarlierOneAlone()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var first = await SeedAsync();
        using var client = await SignInAsync(first);
        var kilo = await ReadAsync(await PostAsync(client, Url, new
        {
            periodId = first.PeriodId, name = "کیلوگرم", shortName = "kg", dimension = "weight",
            notes = new[] { new { title = "یادداشت دورهٔ اول", text = "" } },
        }));
        var metre = await CreateAsync(client, first, "متر", "length");

        var second = await LaterPeriodAsync(first);
        using var next = await SignInAsync(second);
        var carried = await ListAsync(next);

        // The same units, by identity and code.
        Assert.Equal([(Id(kilo), 1, "کیلوگرم"), (Id(metre), 2, "متر")], carried);
        var copy = await ReadAsync(await next.GetAsync($"{Url}/{Id(kilo)}", Token));
        // What was written in the earlier period stays there.
        Assert.Equal(0, copy.GetProperty("notes").GetArrayLength());

        await ReadAsync(await TradeHttp.SendAsync(next, HttpMethod.Put, $"{Url}/{Id(kilo)}",
            new { periodId = second.PeriodId, rowVersion = Version(copy), name = "کیلو", shortName = "k", dimension = "weight" }));
        var gone = await ReadAsync(await next.GetAsync($"{Url}/{Id(metre)}", Token));
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(next, $"{Url}/{Id(metre)}/delete",
            new { periodId = second.PeriodId, rowVersion = Version(gone) })).StatusCode);
        var litre = await CreateAsync(next, second, "لیتر", "volume");

        // A deleted unit gives its code back (owner decision, 2026-12-28); the unit itself is not carried in again.
        Assert.Equal(2, litre.GetProperty("code").GetInt32());
        Assert.Equal([(Id(kilo), 1, "کیلو"), (Id(litre), 2, "لیتر")], await ListAsync(next));
        await RefusedAsync(await PostAsync(next, Url, new { periodId = second.PeriodId, name = "کیلو", dimension = "weight" }),
            HttpStatusCode.Conflict, "inventory_duplicate_unit");

        using var back = await SignInAsync(first);
        Assert.Equal([(Id(kilo), 1, "کیلوگرم"), (Id(metre), 2, "متر")], await ListAsync(back));
        var original = await ReadAsync(await back.GetAsync($"{Url}/{Id(kilo)}", Token));
        Assert.Equal("kg", original.GetProperty("shortName").GetString());
        Assert.Equal(1, original.GetProperty("notes").GetArrayLength());
        // Another period may use the same title for another unit.
        await CreateAsync(back, first, "لیتر", "volume");

        var versions = await factory.WithDatabaseAsync(db => db.UnitOfMeasureVersions.AsNoTracking()
            .CountAsync(x => x.CompanyId == first.Company.Id, Token));
        Assert.Equal(6, versions);

        // Another company sees neither the unit nor its identity.
        var other = await SeedAsync();
        using var stranger = await SignInAsync(other);
        await RefusedAsync(await stranger.GetAsync($"{Url}/{Id(kilo)}", Token), HttpStatusCode.NotFound);
        await RefusedAsync(await PostAsync(stranger, Url,
                new { periodId = other.PeriodId, name = "الف", dimension = "count", createId = Id(kilo) }),
            HttpStatusCode.Conflict);
        Assert.Empty(await ListAsync(stranger));
    }

    [Fact]
    public async Task AnInheritedVersionIsAcceptedOnlyForTheDefinitionThatWasCopied()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var first = await SeedAsync();
        using var client = await SignInAsync(first);
        var unit = Id(await CreateAsync(client, first, "کیلوگرم"));

        var second = await LaterPeriodAsync(first);
        var third = await LaterPeriodAsync(second);
        using var last = await SignInAsync(third);
        var stale = Version(await ReadAsync(await last.GetAsync($"{Url}/{unit}", Token)));

        // Someone else then gives the period in between its own definition.
        using var middle = await SignInAsync(second);
        var inherited = await ReadAsync(await middle.GetAsync($"{Url}/{unit}", Token));
        await ReadAsync(await TradeHttp.SendAsync(middle, HttpMethod.Put, $"{Url}/{unit}",
            new { periodId = second.PeriodId, rowVersion = Version(inherited), name = "کیلو", shortName = "k", dimension = "weight" }));

        await RefusedAsync(await TradeHttp.SendAsync(last, HttpMethod.Put, $"{Url}/{unit}",
            new { periodId = third.PeriodId, rowVersion = stale, name = "کیلوگرم", shortName = "kg", dimension = "weight" }),
            HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task AnInheritedVersionStaysGoodWhenAPeriodInBetweenGetsItsRowsLater()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var first = await SeedAsync();
        using var client = await SignInAsync(first);
        var unit = Id(await CreateAsync(client, first, "کیلوگرم"));
        var second = await LaterPeriodAsync(first);
        var third = await LaterPeriodAsync(second);
        using var last = await SignInAsync(third);
        var read = Version(await ReadAsync(await last.GetAsync($"{Url}/{unit}", Token)));

        // An accepted write copies the units, first into the last period and then into the one in between.
        await CreateAsync(last, third, "گرم");
        using var middle = await SignInAsync(second);
        await CreateAsync(middle, second, "لیتر", "volume");

        await ReadAsync(await TradeHttp.SendAsync(last, HttpMethod.Put, $"{Url}/{unit}",
            new { periodId = third.PeriodId, rowVersion = read, name = "کیلو", shortName = "k", dimension = "weight" }));
    }

    [Fact]
    public async Task TheFirstWriteOfAPeriodWaitsForOneThatIsStillCopying()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "sp_getapplock needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var first = await SeedAsync();
        using var client = await SignInAsync(first);
        await CreateAsync(client, first, "کیلوگرم");
        var second = await LaterPeriodAsync(first);
        using var next = await SignInAsync(second);
        Task<HttpResponseMessage>? write = null;

        await factory.WithDatabaseAsync(async db =>
        {
            await using var holder = await db.Database.BeginTransactionAsync(Token);
            var resource = $"faranou:uom-carry:{second.PeriodId:D}";
            await db.Database.ExecuteSqlAsync(
                $"EXEC sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive', @LockOwner = 'Transaction';", Token);
            write = PostAsync(next, Url, new { periodId = second.PeriodId, name = "متر", dimension = "length" });
            await Task.Delay(TimeSpan.FromSeconds(2), Token);
            Assert.False(write.IsCompleted);
            await holder.CommitAsync(Token);
            return true;
        });

        await ReadAsync(await write!);
        Assert.Equal(2, (await ListAsync(next)).Count);
    }

    [Fact]
    public async Task ARepeatedCreateAddsNothing()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var body = new { periodId = setup.PeriodId, name = "کیلوگرم", dimension = "weight", createId = Guid.NewGuid() };
        var created = await ReadAsync(await PostAsync(client, Url, body));

        Assert.Equal(body.createId.ToString(), Id(created));
        await RefusedAsync(await PostAsync(client, Url, body), HttpStatusCode.Conflict, "inventory_unit_already_created");
        Assert.Single(await ListAsync(client));
    }

    [Fact]
    public async Task ReadingTakesTheViewPermission()
    {
        var setup = await SeedAsync(FiscalPeriodStatus.Open, StorageCenterEndpoints.UnitCreatePermission,
            StorageCenterEndpoints.UnitEditPermission, StorageCenterEndpoints.UnitDeletePermission);
        using var client = await SignInAsync(setup);
        var id = Guid.NewGuid();
        foreach (var path in new[]
        {
            Url, $"{Url}/{id}", $"{Url}/{id}/history", $"{Url}/{id}/attachments/{id}",
            $"{Url}/export?periodId={setup.PeriodId}&codes={Bits(1)}",
        })
        {
            await RefusedAsync(await client.GetAsync(path, Token), HttpStatusCode.Forbidden);
        }

        // A change answers with the unit's notes and files, so it is refused without the view permission too.
        await RefusedAsync(await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Url}/{id}",
            new { periodId = setup.PeriodId, rowVersion = "", name = "الف", dimension = "count" }),
            HttpStatusCode.Forbidden, "unit_view_required");
    }

    [Fact]
    public async Task ARepeatedUploadNeverBringsBackADeletedFile()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var unit = await CreateAsync(client, setup, "کیلوگرم");
        var upload = Guid.NewGuid();
        var body = new { periodId = setup.PeriodId, uploadId = upload, name = "a.txt", content = Convert.ToBase64String("abc"u8.ToArray()) };
        var files = $"{Url}/{Id(unit)}/attachments";
        async Task<int> CountAsync() =>
            (await ReadAsync(await client.GetAsync($"{Url}/{Id(unit)}", Token))).GetProperty("attachments").GetArrayLength();

        Assert.True((await PostAsync(client, files, body)).IsSuccessStatusCode);
        Assert.True((await PostAsync(client, files, body)).IsSuccessStatusCode);
        Assert.Equal(1, await CountAsync());
        var remove = new { periodId = setup.PeriodId };
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(client, $"{files}/{upload}/delete", remove)).StatusCode);
        // The delete and the upload, both sent again late.
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(client, $"{files}/{upload}/delete", remove)).StatusCode);
        Assert.True((await PostAsync(client, files, body)).IsSuccessStatusCode);
        Assert.Equal(0, await CountAsync());

        // The id stays with that unit: another one cannot use it.
        var other = await CreateAsync(client, setup, "متر", "length");
        await RefusedAsync(await PostAsync(client, $"{Url}/{Id(other)}/attachments", body), HttpStatusCode.Conflict);
        await RefusedAsync(await client.GetAsync($"{Url}/{Id(other)}/attachments/{upload}", Token), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task RequestsThatArriveTogetherCarryTheUnitsOnce()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var first = await SeedAsync();
        using var client = await SignInAsync(first);
        foreach (var name in new[] { "الف", "ب", "پ", "ت", "ث" })
        {
            await CreateAsync(client, first, name, "count");
        }

        var second = await LaterPeriodAsync(first);
        using var next = await SignInAsync(second);
        // Reading shows the inherited units and writes nothing.
        Assert.Equal(5, (await ListAsync(next)).Count);
        await ReadAsync(await next.GetAsync($"{Url}/options", Token));
        Assert.Equal(0, await RowsAsync(second));

        // Eight first writes that arrive together and are all refused take turns, and none of them leaves a copy behind.
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => PostAsync(next,
            $"{Url}/{Guid.NewGuid()}/attachments/{Guid.NewGuid()}/delete", new { periodId = second.PeriodId })));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.NotFound, response.StatusCode));
        Assert.Equal(0, await RowsAsync(second));
        Assert.Equal(5, (await ListAsync(next)).Count);

        // The first accepted write is the one that copies them, once.
        await CreateAsync(next, second, "ج");
        Assert.Equal(6, await RowsAsync(second));
        Assert.Equal(6, (await ListAsync(next)).Count);

        Task<int> RowsAsync(Setup setup) => factory.WithDatabaseAsync(db => db.UnitOfMeasureVersions.AsNoTracking()
            .CountAsync(x => x.CompanyId == setup.Company.Id && x.FiscalPeriodId == setup.PeriodId, Token));
    }

    [Fact]
    public async Task ExportTakesExactlyTheSelection_WhenBothSidesAreOverAHundred()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var ids = new List<string>();
        await factory.WithDatabaseAsync(async db =>
        {
            var now = DateTime.UtcNow;
            for (var code = 1; code <= 260; code++)
            {
                var unit = new UnitOfMeasure { TenantId = TradeHttp.DeploymentTenantId, CompanyId = setup.Company.Id, CreatedAtUtc = now };
                db.UnitsOfMeasure.Add(unit);
                if (code % 2 == 1)
                {
                    ids.Add(unit.Id.ToString());
                }

                db.UnitOfMeasureVersions.Add(new UnitOfMeasureVersion
                {
                    TenantId = TradeHttp.DeploymentTenantId,
                    CompanyId = setup.Company.Id,
                    FiscalPeriodId = setup.PeriodId,
                    UnitOfMeasureId = unit.Id,
                    Code = code,
                    Name = $"واحد-{code}-پایان",
                    NormalizedName = $"واحد-{code}-پایان",
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                });
            }

            await db.SaveChangesAsync();
        });

        // 130 chosen, 130 left out.
        var codes = Bits(Enumerable.Range(0, 130).Select(i => i * 2 + 1).ToArray());
        var text = await WorkbookTextAsync(await client.GetAsync($"{Url}/export?periodId={setup.PeriodId}&codes={codes}&check={Check(ids.ToArray())}", Token));

        var written = Enumerable.Range(1, 260).Where(code => text.Contains($"واحد-{code}-پایان", StringComparison.Ordinal)).ToList();
        Assert.Equal(Enumerable.Range(0, 130).Select(i => i * 2 + 1), written);
    }

    [Fact]
    public async Task CreatingTakesTheOptionsWithoutTheViewPermission()
    {
        // A user who may only create still has to reach the form's metadata, and nothing else.
        var setup = await SeedAsync(FiscalPeriodStatus.Open, StorageCenterEndpoints.UnitCreatePermission,
            StorageCenterEndpoints.UnitEditPermission);
        using var client = await SignInAsync(setup);

        var options = await ReadAsync(await client.GetAsync($"{Url}/options", Token));
        Assert.Equal(setup.PeriodId, options.GetProperty("periodId").GetGuid());
        Assert.Equal(1, options.GetProperty("nextCode").GetInt32());
        Assert.True(options.GetProperty("dimensions").GetArrayLength() > 0);
        // No unit, note, message or file travels with it.
        foreach (var absent in new[] { "items", "notes", "messages", "attachments" })
        {
            Assert.False(options.TryGetProperty(absent, out _), absent);
        }

        // The rest of the reading stays with the view permission, and the creation itself works.
        await RefusedAsync(await client.GetAsync(Url, Token), HttpStatusCode.Forbidden);
        var created = await CreateAsync(client, setup, "کیلوگرم");
        Assert.Equal("کیلوگرم", created.GetProperty("name").GetString());
        await RefusedAsync(await client.GetAsync($"{Url}/{Id(created)}", Token), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task APeriodWhoseSourceHoldsOnlyRemovedUnitsIsInitializedOnce()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var first = await SeedAsync();
        using var client = await SignInAsync(first);
        var kilo = await CreateAsync(client, first, "کیلوگرم");
        // The delete answers 204 with no body, like every other removal here.
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(client, $"{Url}/{Id(kilo)}/delete",
            new { periodId = first.PeriodId, rowVersion = Version(kilo) })).StatusCode);

        // The source now holds one removed definition and nothing else. The accepted write copies that row alone, so
        // the period has a definition set of its own and never reads the earlier one again.
        var second = await LaterPeriodAsync(first);
        using var next = await SignInAsync(second);
        await CreateAsync(next, second, "متر", "length");
        // A removed unit gives its code back, so the new unit takes number one (owner decision, 2026-12-28).
        Assert.Equal(1, (await ListAsync(next)).Single().Code);
        Assert.Equal(2, await RowsAsync(second));

        // A unit the earlier period gains afterwards is not copied into the initialized one.
        using var back = await SignInAsync(first);
        await CreateAsync(back, first, "لیتر", "volume");
        using var again = await SignInAsync(second);
        var only = await ListAsync(again);
        Assert.Equal(1, only.Single().Code);
        Assert.Equal("متر", only.Single().Name);
        Assert.Equal(2, await RowsAsync(second));

        Task<int> RowsAsync(Setup setup) => factory.WithDatabaseAsync(db => db.UnitOfMeasureVersions.AsNoTracking()
            .CountAsync(x => x.CompanyId == setup.Company.Id && x.FiscalPeriodId == setup.PeriodId, Token));
    }

    [Fact]
    public async Task ARefusedFirstWriteLeavesNeitherACopyNorAnInitializedPeriod()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "the rollback needs a real transaction (FARANOU_TEST_SQLSERVER).");
        var first = await SeedAsync();
        using var client = await SignInAsync(first);
        await CreateAsync(client, first, "کیلوگرم");
        var second = await LaterPeriodAsync(first);
        using var next = await SignInAsync(second);

        // Refused after the copy had been written in this transaction: nothing of it may stay behind.
        await RefusedAsync(await PostAsync(next, Url, new { periodId = second.PeriodId, name = "", dimension = "weight" }),
            HttpStatusCode.BadRequest);
        Assert.Equal(0, await RowsAsync(second));
        // Not initialized, so the period still reads the earlier one's definitions and numbers after them.
        Assert.Single(await ListAsync(next));
        Assert.Equal(2, (await ReadAsync(await next.GetAsync($"{Url}/options", Token))).GetProperty("nextCode").GetInt32());

        // The first accepted write copies them once, and the period keeps its own set from then on.
        await CreateAsync(next, second, "متر", "length");
        Assert.Equal(2, await RowsAsync(second));
        Assert.Equal(2, (await ListAsync(next)).Count);

        Task<int> RowsAsync(Setup setup) => factory.WithDatabaseAsync(db => db.UnitOfMeasureVersions.AsNoTracking()
            .CountAsync(x => x.CompanyId == setup.Company.Id && x.FiscalPeriodId == setup.PeriodId, Token));
    }

    [Fact]
    public async Task AnUploadIdOfAnotherCompanyLooksLikeOneOfThisCompany()
    {
        var owner = await SeedAsync();
        using var first = await SignInAsync(owner);
        var unit = await CreateAsync(first, owner, "کیلوگرم");
        var upload = Guid.NewGuid();
        static object Body(Guid periodId, Guid uploadId, string name) => new
        {
            periodId, uploadId, name, content = Convert.ToBase64String("abc"u8.ToArray()),
        };
        var files = $"{Url}/{Id(unit)}/attachments";
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(first, files, Body(owner.PeriodId, upload, "a.txt"))).StatusCode);

        // The same id for another unit of this company: one answer.
        var second = await CreateAsync(first, owner, "متر", "length");
        await RefusedAsync(await PostAsync(first, $"{Url}/{Id(second)}/attachments", Body(owner.PeriodId, upload, "b.txt")),
            HttpStatusCode.Conflict, "storage_upload_taken");

        // The same id in another company: the same answer, with no hint that somebody else holds it.
        var other = await SeedAsync();
        using var stranger = await SignInAsync(other);
        var theirs = await CreateAsync(stranger, other, "لیتر", "volume");
        await RefusedAsync(await PostAsync(stranger, $"{Url}/{Id(theirs)}/attachments", Body(other.PeriodId, upload, "c.txt")),
            HttpStatusCode.Conflict, "storage_upload_taken");
        var stored = await ReadAsync(await stranger.GetAsync($"{Url}/{Id(theirs)}", Token));
        Assert.Equal(0, stored.GetProperty("attachments").GetArrayLength());
    }

    [Fact]
    public async Task ACreateIdOfAnotherCompanyLooksLikeOneOfThisCompany()
    {
        var owner = await SeedAsync();
        using var first = await SignInAsync(owner);
        var taken = Guid.NewGuid();
        var created = await ReadAsync(await PostAsync(first, Url,
            new { periodId = owner.PeriodId, name = "کیلوگرم", dimension = "weight", createId = taken }));
        Assert.Equal(taken.ToString(), Id(created));

        // The same id in another company: the one generic answer, with no hint that somebody else holds it.
        var other = await SeedAsync();
        using var stranger = await SignInAsync(other);
        await RefusedAsync(await PostAsync(stranger, Url,
                new { periodId = other.PeriodId, name = "کیلوگرم", dimension = "weight", createId = taken }),
            HttpStatusCode.Conflict, "storage_upload_taken");
        Assert.Empty(await ListAsync(stranger));

        // The stranger's own next create works, so the refusal never blocked the form itself.
        await CreateAsync(stranger, other, "متر", "length");
        Assert.Single(await ListAsync(stranger));
    }

    [Fact]
    public async Task TwoCreatesThatRaceForOneCreateIdStoreOneUnit()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "the race needs a real database (FARANOU_TEST_SQLSERVER).");
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        using var rival = await SignInAsync(setup);
        var createId = Guid.NewGuid();

        // Two first writes with one id that really arrive together: one is stored, and the other — resent as
        // the client retries a retryable conflict — is told the record already exists, with nothing added twice.
        var responses = await Task.WhenAll(
            PostAsync(client, Url, new { periodId = setup.PeriodId, name = "کیلوگرم", dimension = "weight", createId }),
            PostAsync(rival, Url, new { periodId = setup.PeriodId, name = "گرم", dimension = "weight", createId }));
        var loser = responses.Single(response => !response.IsSuccessStatusCode);
        if (!loser.IsSuccessStatusCode && loser.StatusCode == HttpStatusCode.Conflict
            && (await loser.Content.ReadAsStringAsync(Token)).Contains("concurrency_conflict", StringComparison.Ordinal))
        {
            loser = await PostAsync(rival, Url, new { periodId = setup.PeriodId, name = "گرم", dimension = "weight", createId });
        }

        await RefusedAsync(loser, HttpStatusCode.Conflict, "inventory_unit_already_created");
        Assert.Single(await ListAsync(client));
        Assert.Equal(1, await RowsAsync());

        Task<int> RowsAsync() => factory.WithDatabaseAsync(db => db.UnitOfMeasureVersions.AsNoTracking()
            .CountAsync(x => x.CompanyId == setup.Company.Id && x.FiscalPeriodId == setup.PeriodId, Token));
    }

    [Fact]
    public async Task ADeadlockWithoutAnIdentityWinnerRestartsTheWholeAttempt()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "the deadlock needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        await CreateAsync(client, setup, "کیلوگرم");
        var held = await factory.WithDatabaseAsync(async db => await db.UnitOfMeasureVersions.AsNoTracking()
            .Where(x => x.CompanyId == setup.Company.Id && x.FiscalPeriodId == setup.PeriodId)
            .Select(x => (Guid?)x.Id).SingleAsync(Token));
        var createId = Guid.NewGuid();
        var resource = $"faranou:uom-carry:{setup.PeriodId:D}";
        Task<HttpResponseMessage>? write = null;

        await factory.WithDatabaseAsync(async db =>
        {
            // A session that outranks the request keeps the empty slot of the create id, parks the request
            // on the copy lock, and then lets it in. The request runs its reads, parks on the insert of
            // its create id, and this session's update of the period's row then waits for that parked
            // request: SQL Server makes the request the victim — a deadlock that leaves no winner for the
            // create id on the table, so the create must be restarted whole instead of answered once.
            await using var holder = await db.Database.BeginTransactionAsync(Token);
            await db.Database.ExecuteSqlAsync($"SET DEADLOCK_PRIORITY HIGH;", Token);
            await db.Database.ExecuteSqlAsync(
                $"SELECT Id FROM UnitsOfMeasure WITH (UPDLOCK, HOLDLOCK) WHERE Id = {createId};", Token);
            await db.Database.ExecuteSqlAsync(
                $"EXEC sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive', @LockOwner = 'Transaction';", Token);
            write = PostAsync(client, Url, new { periodId = setup.PeriodId, name = "متر", dimension = "length", createId });
            await Task.Delay(TimeSpan.FromSeconds(2), Token);
            Assert.False(write.IsCompleted);
            await db.Database.ExecuteSqlAsync(
                $"EXEC sp_releaseapplock @Resource = {resource}, @LockOwner = 'Transaction';", Token);
            // The request is parked on its insert now, and its own reads hold this row shared, so this
            // update only finishes once the victim's attempt has been rolled back and the whole attempt
            // has been restarted.
            await Task.Delay(TimeSpan.FromSeconds(1), Token);
            await db.Database.ExecuteSqlAsync($"UPDATE UnitOfMeasureVersions SET ShortName = N's1' WHERE Id = {held};", Token);
            await holder.CommitAsync(Token);
            return true;
        });

        // The restarted attempt completes the create: not a bare conflict, and nothing is lost.
        var created = await ReadAsync(await write!);
        Assert.Equal(createId.ToString(), Id(created));
        Assert.Equal(2, created.GetProperty("code").GetInt32());
        var codes = await factory.WithDatabaseAsync(async db => await db.UnitOfMeasureVersions.AsNoTracking()
            .Where(x => x.CompanyId == setup.Company.Id && x.FiscalPeriodId == setup.PeriodId)
            .OrderBy(x => x.Code).Select(x => x.Code).ToListAsync(Token));
        Assert.Equal(new[] { 1, 2 }, codes);
    }

    [Fact]
    public async Task AWriteThatNeverTakesTheCopyLockEndsBusyAfterBoundedRestarts()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "the lock wait needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var first = await SeedAsync();
        using var client = await SignInAsync(first);
        await CreateAsync(client, first, "کیلوگرم");
        var second = await LaterPeriodAsync(first);
        using var next = await SignInAsync(second);
        var resource = $"faranou:uom-carry:{second.PeriodId:D}";

        await factory.WithDatabaseAsync(async db =>
        {
            // A copy lock that is never released: every attempt waits out its own lock timeout, the
            // filter restarts the attempt twice, and the last wait ends the request as a busy database —
            // not as an endless restart and not as a plain conflict.
            await using var holder = await db.Database.BeginTransactionAsync(Token);
            await db.Database.ExecuteSqlAsync(
                $"EXEC sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive', @LockOwner = 'Transaction';", Token);
            var write = PostAsync(next, Url, new { periodId = second.PeriodId, name = "متر", dimension = "length" });
            var response = await write;
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Contains("database_busy", await response.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
            await holder.CommitAsync(Token);
            return true;
        });

        Assert.Equal(0, await factory.WithDatabaseAsync(db => db.UnitOfMeasureVersions.AsNoTracking()
            .CountAsync(x => x.CompanyId == second.Company.Id && x.FiscalPeriodId == second.PeriodId, Token)));
    }
}
