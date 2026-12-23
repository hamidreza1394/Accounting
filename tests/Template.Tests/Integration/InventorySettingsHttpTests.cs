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
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Server.Api.Inventory;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>Inventory coding settings (D-155) over the real host, module gate and database provider.</summary>
[Collection(TradeHttp.CollectionName)]
public sealed class InventorySettingsHttpTests : IClassFixture<ModuleProbeApplicationFactory>
{
    private const string Url = "/api/v1/inventory/settings";

    private readonly ModuleProbeApplicationFactory factory;

    public InventorySettingsHttpTests(ModuleProbeApplicationFactory factory) => this.factory = factory;

    private sealed record Setup(SeededUser User, SeededCompany Company, Guid PeriodId);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<Setup> SeedAsync(FiscalPeriodStatus status = FiscalPeriodStatus.Open, params string[] permissions)
    {
        var (user, company, period) = await TradeHttp.SeedAsync(
            factory, status,
            permissions.Length == 0 ? [InventorySettingsEndpoints.CreatePermission, InventorySettingsEndpoints.EditPermission] : permissions);
        await LicenseAsync(company);
        return new Setup(user, company, period);
    }

    private Task LicenseAsync(SeededCompany company) => LicenseAsync(company, TradeHttp.DeploymentTenantId);

    private async Task LicenseAsync(SeededCompany company, Guid? tenantId)
    {
        var reference = $"inv-ref-{company.Id:N}";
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
                TenantId = tenantId,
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
                LicensePayload.CurrentFormatVersion, "lic-inventory-settings-01", ModuleProbeApplicationFactory.InstallationId,
                "FARANOU", LicensePayload.KindPerpetual, DateTimeOffset.UtcNow, null, null, 0, 1, LicenseLimits.Empty)
            {
                CompanyEntitlements = [new CompanyLicenseEntitlement(reference, [CompanyModuleSubsystems.Inventory], 10, [])],
            });
    }

    private async Task<HttpClient> SignInAsync(Setup setup, WebApplicationFactory<Program>? host = null)
    {
        var client = TradeHttp.Create(host ?? factory, out _);
        await Browser.SignInAsync(client, setup.User);
        await TradeHttp.SelectContextAsync(client, setup.Company.Id, setup.PeriodId);
        return client;
    }

    private static Task<JsonElement> GetAsync(HttpClient client) => client.GetFromJsonAsync<JsonElement>(Url, Token);

    private static object Body(Guid periodId, string? rowVersion, string firstTitle = "گروه اصلی", int layerLength = 2) => new
    {
        periodId,
        rowVersion,
        settings = new
        {
            separator = "-",
            autoCode = true,
            itemSerial = new { enabled = true, kind = "numeric", length = 4 },
            warehouseCodeLength = 3,
            storageCenterCodeLength = 2,
            rules = new { allowManualCode = false, uniqueName = true, uniqueLatinName = false, allowRenameWithTransactions = true, lastLayerOnly = true },
            layers = new[] { new { title = firstTitle, kind = "numeric", length = layerLength } },
            attributes = new object[]
            {
                new { title = "رنگ", kind = "numeric", length = 2, isTree = false, values = new[] { new { title = "سفید", code = "۰۱" } } },
                new
                {
                    title = "مدل", kind = "alphanumeric", length = 4, isTree = true,
                    levels = new[] { new { title = "برند", kind = "alphanumeric", length = 1 }, new { title = "سری", kind = "alphanumeric", length = 1 } },
                },
            },
        },
    };

    [Fact]
    public async Task FirstGetIsDefaults_FirstSavePersistsTheWholeForm_AndAudits()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        var first = await GetAsync(client);
        Assert.False(first.GetProperty("saved").GetBoolean());
        Assert.Equal(3, first.GetProperty("settings").GetProperty("layers").GetArrayLength());

        var put = await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Body(setup.PeriodId, null));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var saved = await GetAsync(client);
        Assert.True(saved.GetProperty("saved").GetBoolean());
        var settings = saved.GetProperty("settings");
        Assert.Equal(3, settings.GetProperty("warehouseCodeLength").GetInt32());
        Assert.Equal("01", settings.GetProperty("attributes")[0].GetProperty("values")[0].GetProperty("code").GetString());
        Assert.Equal("سری", settings.GetProperty("attributes")[1].GetProperty("levels")[1].GetProperty("title").GetString());
        await factory.WithDatabaseAsync(async db =>
        {
            var row = await db.InventoryCodingSettings.SingleAsync(x => x.CompanyId == setup.Company.Id, Token);
            Assert.Equal(TradeHttp.DeploymentTenantId, row.TenantId);
            Assert.Equal(setup.PeriodId, row.FiscalPeriodId);
            Assert.True(await db.SecurityAuditEvents.AnyAsync(x => x.CompanyId == setup.Company.Id && x.EventType == "InventorySettingsSaved", Token));
        });
    }

    [Fact]
    public async Task SecondSaveKeepsRowIds_AndASaveWithoutRowVersionIsAConflict()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        Assert.Equal(HttpStatusCode.OK, (await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Body(setup.PeriodId, null))).StatusCode);
        var saved = await GetAsync(client);

        var blind = await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Body(setup.PeriodId, null, "دیگر"));
        Assert.Equal(HttpStatusCode.Conflict, blind.StatusCode);
        Assert.Equal("inventory_concurrency_conflict", await TradeHttp.DetailAsync(blind));
        var blindUpdate = await TradeHttp.SendAsync(client, HttpMethod.Put, Url, Body(setup.PeriodId, null, "دیگر"));
        Assert.Equal(HttpStatusCode.Conflict, blindUpdate.StatusCode);

        // Send the stored form back with one title changed, as the page does.
        var form = System.Text.Json.Nodes.JsonNode.Parse(saved.GetProperty("settings").GetRawText())!;
        var layerId = form["layers"]![0]!["id"]!.GetValue<Guid>();
        form["layers"]![0]!["title"] = "گروه کالا";
        var update = await TradeHttp.SendAsync(client, HttpMethod.Put, Url,
            new { periodId = setup.PeriodId, rowVersion = saved.GetProperty("rowVersion").GetString(), settings = form });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        var after = (await GetAsync(client)).GetProperty("settings").GetProperty("layers")[0];
        Assert.Equal(layerId, after.GetProperty("id").GetGuid());
        Assert.Equal("گروه کالا", after.GetProperty("title").GetString());
    }

    [Fact]
    public async Task StaleRowVersionIsAConflict()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Body(setup.PeriodId, null));
        var version = (await GetAsync(client)).GetProperty("rowVersion").GetString();
        Assert.Equal(HttpStatusCode.OK, (await TradeHttp.SendAsync(client, HttpMethod.Put, Url, Body(setup.PeriodId, version, "یک"))).StatusCode);

        var stale = await TradeHttp.SendAsync(client, HttpMethod.Put, Url, Body(setup.PeriodId, version, "دو"));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("inventory_concurrency_conflict", await TradeHttp.DetailAsync(stale));
    }

    [Fact]
    public async Task InvalidFormReturnsPersianMessagesAndSavesNothing()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var response = await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Body(setup.PeriodId, null, "  ", 9));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Token);
        var messages = problem.GetProperty("errors").GetProperty("settings").EnumerateArray().Select(x => x.GetString()!).ToList();
        Assert.Equal(2, messages.Count);
        Assert.Contains(messages, x => x.Contains("خالی است", StringComparison.Ordinal));
        Assert.Contains(messages, x => x.Contains("طول کد", StringComparison.Ordinal));
        Assert.False((await GetAsync(client)).GetProperty("saved").GetBoolean());
    }

    [Fact]
    public async Task EachCompanySeesOnlyItsOwnSettings()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Body(setup.PeriodId, null, "شرکت الف"));

        var (other, otherPeriod) = await TradeHttp.SeedCompanyForUserAsync(
            factory, setup.User, FiscalPeriodStatus.Open, InventorySettingsEndpoints.ViewPermission);
        await LicenseAsync(other);
        await TradeHttp.SelectContextAsync(client, other.Id, otherPeriod);

        var response = await GetAsync(client);
        Assert.False(response.GetProperty("saved").GetBoolean());
        Assert.Equal(JsonValueKind.Null, response.GetProperty("copiedFromPeriodTitle").ValueKind);
        var titles = response.GetProperty("settings").GetProperty("layers").EnumerateArray().Select(x => x.GetProperty("title").GetString());
        Assert.Equal(["گروه اصلی", "گروه فرعی", "طبقه کالا"], titles);
        Assert.Equal(0, response.GetProperty("settings").GetProperty("attributes").GetArrayLength());
    }

    [Fact]
    public async Task NewFiscalPeriodStartsFromThePreviousSettings_AndEditingItLeavesTheOldOneAlone()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Body(setup.PeriodId, null, "سال قبل"));

        var next = await factory.WithDatabaseAsync(db => TestData.AddFiscalPeriodAsync(
            db, setup.Company, "next", TradeHttp.End.AddDays(1), TradeHttp.End.AddYears(1), FiscalPeriodStatus.Open));
        await TradeHttp.SelectContextAsync(client, setup.Company.Id, next);

        var inherited = await GetAsync(client);
        Assert.False(inherited.GetProperty("saved").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, inherited.GetProperty("copiedFromPeriodTitle").ValueKind);
        var form = System.Text.Json.Nodes.JsonNode.Parse(inherited.GetProperty("settings").GetRawText())!;
        Assert.Equal("سال قبل", form["layers"]![0]!["title"]!.GetValue<string>());
        form["layers"]![0]!["title"] = "سال جدید";
        // A form that was not started from the current version of the earlier settings is refused.
        var stale = await TradeHttp.SendAsync(client, HttpMethod.Post, Url, new { periodId = next, rowVersion = (string?)null, copiedFromRowVersion = "AAAA", settings = form });
        Assert.Equal("inventory_concurrency_conflict", await TradeHttp.DetailAsync(stale));
        var copiedFromRowVersion = inherited.GetProperty("copiedFromRowVersion").GetString();
        var put = await TradeHttp.SendAsync(client, HttpMethod.Post, Url, new { periodId = next, rowVersion = (string?)null, copiedFromRowVersion, settings = form });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        await TradeHttp.SelectContextAsync(client, setup.Company.Id, setup.PeriodId);
        Assert.Equal("سال قبل", (await GetAsync(client)).GetProperty("settings").GetProperty("layers")[0].GetProperty("title").GetString());
        await factory.WithDatabaseAsync(async db =>
            Assert.Equal(2, await db.InventoryCodingSettings.CountAsync(x => x.CompanyId == setup.Company.Id, Token)));
    }

    [Fact]
    public async Task ViewOnlyUserCannotSave_AndClosedPeriodIsReadOnly()
    {
        var viewer = await SeedAsync(FiscalPeriodStatus.Open, InventorySettingsEndpoints.ViewPermission);
        using (var client = await SignInAsync(viewer))
        {
            var forbidden = await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Body(viewer.PeriodId, null));
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }

        var closed = await SeedAsync(FiscalPeriodStatus.Closed);
        using (var client = await SignInAsync(closed))
        {
            Assert.False((await GetAsync(client)).GetProperty("allowsWrites").GetBoolean());
            var refused = await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Body(closed.PeriodId, null));
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal("module_period_read_only", await TradeHttp.DetailAsync(refused));
        }
    }

    [Fact]
    public async Task WithoutAntiforgeryTokenOrModuleTheRequestIsRefused()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(Url, Body(setup.PeriodId, null), Token)).StatusCode);

        factory.License.Result = CustomerLicenseRuntimeResult.Rejected("license_missing");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Url, Token)).StatusCode);
    }

    [Fact]
    public async Task ASaveFromAFormOfAnotherPeriodOrCompanyIsRefused()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        var response = await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Body(Guid.NewGuid(), null));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("inventory_context_changed", await TradeHttp.DetailAsync(response));
        Assert.False((await GetAsync(client)).GetProperty("saved").GetBoolean());
    }

    [Fact]
    public async Task OversizedBodyIsRefused_AndAViewerIsRefusedBeforeItIsRead()
    {
        var setup = await SeedAsync();
        using (var client = await SignInAsync(setup))
        {
            var response = await TradeHttp.SendAsync(client, HttpMethod.Put, Url,
                new { periodId = setup.PeriodId, rowVersion = new string('a', 1_100_000) });
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }

        var viewer = await SeedAsync(FiscalPeriodStatus.Open, InventorySettingsEndpoints.ViewPermission);
        using (var client = await SignInAsync(viewer))
        {
            var response = await TradeHttp.SendAsync(client, HttpMethod.Put, Url,
                new { periodId = viewer.PeriodId, rowVersion = new string('a', 1_100_000) });
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task ANewPeriodKeepsTheStableKeyOfCarriedRows()
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Body(setup.PeriodId, null));

        var next = await factory.WithDatabaseAsync(db => TestData.AddFiscalPeriodAsync(
            db, setup.Company, "next", TradeHttp.End.AddDays(1), TradeHttp.End.AddYears(1), FiscalPeriodStatus.Open));
        await TradeHttp.SelectContextAsync(client, setup.Company.Id, next);
        var inherited = await GetAsync(client);
        var form = System.Text.Json.Nodes.JsonNode.Parse(inherited.GetProperty("settings").GetRawText())!;
        var copiedFromRowVersion = inherited.GetProperty("copiedFromRowVersion").GetString();
        var put = await TradeHttp.SendAsync(client, HttpMethod.Post, Url, new { periodId = next, rowVersion = (string?)null, copiedFromRowVersion, settings = form });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        await factory.WithDatabaseAsync(async db =>
        {
            var rows = await db.InventoryCodingSettings.Where(x => x.CompanyId == setup.Company.Id)
                .SelectMany(x => x.Layers).Select(x => new { x.StableKey, x.Id }).ToListAsync(Token);
            Assert.Equal(2, rows.Count);
            Assert.Single(rows.Select(x => x.StableKey).Distinct());
            Assert.Equal(2, rows.Select(x => x.Id).Distinct().Count());
        });
    }

    [Fact]
    public async Task EachVerbNeedsItsOwnPermission_AndAnyOfThemMayRead()
    {
        var creator = await SeedAsync(FiscalPeriodStatus.Open, InventorySettingsEndpoints.CreatePermission);
        using (var client = await SignInAsync(creator))
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Url, Token)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Body(creator.PeriodId, null))).StatusCode);
            var version = (await GetAsync(client)).GetProperty("rowVersion").GetString();
            var update = await TradeHttp.SendAsync(client, HttpMethod.Put, Url, Body(creator.PeriodId, version));
            Assert.Equal(HttpStatusCode.Forbidden, update.StatusCode);
        }

        var editor = await SeedAsync(FiscalPeriodStatus.Open, InventorySettingsEndpoints.EditPermission);
        using (var client = await SignInAsync(editor))
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Url, Token)).StatusCode);
            var create = await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Body(editor.PeriodId, null));
            Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);

            // An edit cannot stand in for the missing create permission.
            var update = await TradeHttp.SendAsync(client, HttpMethod.Put, Url, Body(editor.PeriodId, null));
            Assert.Equal(HttpStatusCode.Conflict, update.StatusCode);
            Assert.False((await GetAsync(client)).GetProperty("saved").GetBoolean());
        }

        var stranger = await SeedAsync(FiscalPeriodStatus.Open, "sales.orders.view");
        using (var client = await SignInAsync(stranger))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Url, Token)).StatusCode);
        }
    }

    [Fact]
    public async Task UsedAttributesKeepTheirRelativeOrder()
    {
        var items = new FakeItems();
        using var host = HostWith(items);
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup, host);
        await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Body(setup.PeriodId, null));
        await factory.WithDatabaseAsync(async db => items.UsedAttributes.UnionWith(await db.InventoryCodingSettings
            .Where(x => x.CompanyId == setup.Company.Id).SelectMany(x => x.Attributes).Select(x => x.StableKey).ToListAsync(Token)));
        var saved = await GetAsync(client);
        var form = System.Text.Json.Nodes.JsonNode.Parse(saved.GetProperty("settings").GetRawText())!;
        var attributes = form["attributes"]!.AsArray();
        var first = attributes[0]!;
        attributes.RemoveAt(0);
        attributes.Add(first);

        var refused = await UpdateAsync(client, setup, saved.GetProperty("rowVersion").GetString(), form);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("inventory_attribute_locked", await TradeHttp.DetailAsync(refused));
    }

    [Fact]
    public async Task TheSourceOfANewPeriodCannotChangeWhileItIsBeingCreated()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "the company lock and rowversion need SQL Server (FARANOU_TEST_SQLSERVER).");
        var items = new FakeItems();
        using var host = HostWith(items);
        var setup = await SeedAsync();
        using var creator = await SignInAsync(setup, host);
        Assert.Equal(HttpStatusCode.OK, (await TradeHttp.SendAsync(creator, HttpMethod.Post, Url, Body(setup.PeriodId, null, "قدیم"))).StatusCode);
        using var editor = await SignInAsync(setup, host);
        var editorVersion = (await GetAsync(editor)).GetProperty("rowVersion").GetString();

        var next = await factory.WithDatabaseAsync(db => TestData.AddFiscalPeriodAsync(
            db, setup.Company, "next", TradeHttp.End.AddDays(1), TradeHttp.End.AddYears(1), FiscalPeriodStatus.Open));
        await TradeHttp.SelectContextAsync(creator, setup.Company.Id, next);
        var inherited = await GetAsync(creator);
        var form = System.Text.Json.Nodes.JsonNode.Parse(inherited.GetProperty("settings").GetRawText())!;
        var copiedFromRowVersion = inherited.GetProperty("copiedFromRowVersion").GetString();

        // While the create is between its check of the source version and its insert, another user edits the source.
        Task<HttpResponseMessage>? edit = null;
        var editedInTheMiddle = false;
        items.OnUsedAttributes = async periodId =>
        {
            if (periodId != next || edit is not null)
            {
                return;
            }

            edit = TradeHttp.SendAsync(editor, HttpMethod.Put, Url, Body(setup.PeriodId, editorVersion, "جدید"));
            editedInTheMiddle = await Task.WhenAny(edit, Task.Delay(TimeSpan.FromSeconds(3), Token)) == edit;
        };
        var create = await TradeHttp.SendAsync(creator, HttpMethod.Post, Url,
            new { periodId = next, rowVersion = (string?)null, copiedFromRowVersion, settings = form });

        Assert.NotNull(edit);
        Assert.False(editedInTheMiddle, "The source settings changed while a new period was being created from them.");
        Assert.Equal(HttpStatusCode.OK, create.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await edit).StatusCode);
    }

    [Fact]
    public async Task ACreateAfterTheSourceChangedIsAConflict()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "rowversion needs SQL Server (FARANOU_TEST_SQLSERVER).");
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Body(setup.PeriodId, null));
        var version = (await GetAsync(client)).GetProperty("rowVersion").GetString();
        var next = await factory.WithDatabaseAsync(db => TestData.AddFiscalPeriodAsync(
            db, setup.Company, "next", TradeHttp.End.AddDays(1), TradeHttp.End.AddYears(1), FiscalPeriodStatus.Open));
        await TradeHttp.SelectContextAsync(client, setup.Company.Id, next);
        var inherited = await GetAsync(client);

        await TradeHttp.SelectContextAsync(client, setup.Company.Id, setup.PeriodId);
        Assert.Equal(HttpStatusCode.OK, (await TradeHttp.SendAsync(client, HttpMethod.Put, Url, Body(setup.PeriodId, version, "جدید"))).StatusCode);
        await TradeHttp.SelectContextAsync(client, setup.Company.Id, next);

        var create = await TradeHttp.SendAsync(client, HttpMethod.Post, Url, new
        {
            periodId = next,
            rowVersion = (string?)null,
            copiedFromRowVersion = inherited.GetProperty("copiedFromRowVersion").GetString(),
            settings = System.Text.Json.Nodes.JsonNode.Parse(inherited.GetProperty("settings").GetRawText()),
        });
        Assert.Equal("inventory_concurrency_conflict", await TradeHttp.DetailAsync(create));
    }

    [Fact]
    public async Task ACompanyWithoutATenantIsToldSoInPersian()
    {
        // A deployment with no configured Tenant: the module gate passes a company that was never attached to one.
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?> { [TradeHttp.TenantSettingKey] = null })));
        var user = await factory.WithDatabaseAsync(db => TestData.AddUserAsync(db));
        var company = await factory.WithDatabaseAsync(db => TestData.AddCompanyAsync(db, TestData.Unique("no-tenant-")));
        await factory.WithDatabaseAsync(db => TestData.AddMembershipAsync(db, user, company));
        var periodId = await factory.WithDatabaseAsync(db => TestData.AddFiscalPeriodAsync(
            db, company, "no-tenant", TradeHttp.Start, TradeHttp.End, FiscalPeriodStatus.Open));
        await factory.WithDatabaseAsync(async db =>
        {
            foreach (var code in new[] { InventorySettingsEndpoints.CreatePermission, InventorySettingsEndpoints.EditPermission })
            {
                var permission = await db.PermissionDefinitions.SingleOrDefaultAsync(x => x.Code == code);
                if (permission is null)
                {
                    permission = new PermissionDefinition { Code = code, Name = code };
                    db.PermissionDefinitions.Add(permission);
                }

                db.CompanyRolePermissions.Add(new CompanyRolePermission { RoleId = company.RoleId, PermissionId = permission.Id });
            }

            await db.SaveChangesAsync();
        });
        await LicenseAsync(company, tenantId: null);
        using var client = await SignInAsync(new Setup(user, company, periodId), host);

        foreach (var response in new[]
        {
            await client.GetAsync(Url, Token),
            await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Body(periodId, null)),
        })
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Token);
            Assert.Equal("inventory_tenant_required", problem.GetProperty("detail").GetString());
            Assert.Contains("Tenant", problem.GetProperty("title").GetString()!, StringComparison.Ordinal);
        }

        await factory.WithDatabaseAsync(async db =>
            Assert.False(await db.InventoryCodingSettings.AnyAsync(x => x.CompanyId == company.Id, Token)));
    }

    private sealed class FakeItems : IInventoryItemRegistry
    {
        /// <summary>Runs inside the request, after the settings of the request were read.</summary>
        public Func<Guid, Task>? OnUsedAttributes { get; set; }

        public bool HasItems { get; init; }
        public HashSet<Guid> UsedAttributes { get; } = [];

        public Task<bool> HasItemsAsync(Guid tenantId, Guid companyId, Guid fiscalPeriodId, CancellationToken cancellationToken) =>
            Task.FromResult(HasItems);

        public async Task<IReadOnlySet<Guid>> GetUsedAttributeKeysAsync(Guid tenantId, Guid companyId, Guid fiscalPeriodId, CancellationToken cancellationToken)
        {
            if (OnUsedAttributes is not null)
            {
                await OnUsedAttributes(fiscalPeriodId);
            }

            return UsedAttributes;
        }
    }

    private WebApplicationFactory<Program> HostWith(IInventoryItemRegistry items) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IInventoryItemRegistry>();
            services.AddSingleton(items);
        }));

    private static Task<HttpResponseMessage> UpdateAsync(HttpClient client, Setup setup, string? version, System.Text.Json.Nodes.JsonNode form) =>
        TradeHttp.SendAsync(client, HttpMethod.Put, Url, new { periodId = setup.PeriodId, rowVersion = version, settings = form });

    [Fact]
    public async Task OnceAnItemExists_TheCodingIsLocked_ButTitlesAndUnusedAttributesStayEditable()
    {
        using var host = HostWith(new FakeItems { HasItems = true });
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup, host);
        Assert.Equal(HttpStatusCode.OK, (await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Body(setup.PeriodId, null))).StatusCode);
        var saved = await GetAsync(client);
        Assert.True(saved.GetProperty("locked").GetBoolean());
        Assert.Equal(0, saved.GetProperty("lockedAttributeIds").GetArrayLength());
        var version = saved.GetProperty("rowVersion").GetString();

        var form = System.Text.Json.Nodes.JsonNode.Parse(saved.GetProperty("settings").GetRawText())!;
        form["layers"]![0]!["length"] = 3;
        var refused = await UpdateAsync(client, setup, version, form);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("inventory_structure_locked", await TradeHttp.DetailAsync(refused));

        form["layers"]![0]!["length"] = 2;
        // A layer sent as new changes its identity and is refused as well.
        var layerId = form["layers"]![0]!["id"]!.GetValue<Guid>();
        form["layers"]![0]!["id"] = null;
        Assert.Equal("inventory_structure_locked", await TradeHttp.DetailAsync(await UpdateAsync(client, setup, version, form)));

        form["layers"]![0]!["id"] = layerId;
        form["layers"]![0]!["title"] = "گروه کالا";
        form["attributes"]![0]!["length"] = 3;
        Assert.Equal(HttpStatusCode.OK, (await UpdateAsync(client, setup, version, form)).StatusCode);
    }

    [Fact]
    public async Task AUsedAttributeIsLockedAlone_AlsoOnTheFirstSaveOfTheNextPeriod()
    {
        var items = new FakeItems();
        using var host = HostWith(items);
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup, host);
        await TradeHttp.SendAsync(client, HttpMethod.Post, Url, Body(setup.PeriodId, null));
        await factory.WithDatabaseAsync(async db => items.UsedAttributes.Add(await db.InventoryCodingSettings
            .Where(x => x.CompanyId == setup.Company.Id).SelectMany(x => x.Attributes).Where(x => x.Title == "رنگ")
            .Select(x => x.StableKey).SingleAsync(Token)));

        var saved = await GetAsync(client);
        var version = saved.GetProperty("rowVersion").GetString();
        var form = System.Text.Json.Nodes.JsonNode.Parse(saved.GetProperty("settings").GetRawText())!;
        Assert.False(saved.GetProperty("locked").GetBoolean());
        Assert.Equal(form["attributes"]![0]!["id"]!.GetValue<Guid>(), Assert.Single(saved.GetProperty("lockedAttributeIds").EnumerateArray()).GetGuid());

        form["attributes"]![0]!["length"] = 3;
        var refused = await UpdateAsync(client, setup, version, form);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("inventory_attribute_locked", await TradeHttp.DetailAsync(refused));

        // The other attribute and the coding layers are not affected.
        form["attributes"]![0]!["length"] = 2;
        form["attributes"]![0]!["title"] = "رنگ بدنه";
        form["attributes"]!.AsArray().RemoveAt(1);
        form["layers"]![0]!["length"] = 3;
        Assert.Equal(HttpStatusCode.OK, (await UpdateAsync(client, setup, version, form)).StatusCode);

        var next = await factory.WithDatabaseAsync(db => TestData.AddFiscalPeriodAsync(
            db, setup.Company, "next", TradeHttp.End.AddDays(1), TradeHttp.End.AddYears(1), FiscalPeriodStatus.Open));
        await TradeHttp.SelectContextAsync(client, setup.Company.Id, next);
        var inherited = await GetAsync(client);
        var copy = System.Text.Json.Nodes.JsonNode.Parse(inherited.GetProperty("settings").GetRawText())!;
        var copiedFromRowVersion = inherited.GetProperty("copiedFromRowVersion").GetString();
        copy["attributes"] = new System.Text.Json.Nodes.JsonArray();
        var first = await TradeHttp.SendAsync(client, HttpMethod.Post, Url, new { periodId = next, rowVersion = (string?)null, copiedFromRowVersion, settings = copy });
        Assert.Equal("inventory_attribute_locked", await TradeHttp.DetailAsync(first));
    }
}
