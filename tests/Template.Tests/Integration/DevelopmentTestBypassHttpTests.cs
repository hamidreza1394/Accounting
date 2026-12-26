using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain;
using Faranou.Licensing.Contracts;
using Server.Api.Inventory;
using Infrastructure.Licensing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// D-169 HTTP proof on a real Development host whose license evaluator reports no license at
/// all: with the bypass on, a company user signs in through this same host and reaches normal
/// APIs, while <c>/licensing/status</c> and the module administration view keep reporting the
/// actual (missing) license and the truthful persisted activation state. With the bypass off
/// the same host stays fail-closed behind the license gate.
/// </summary>
[Collection(TradeHttp.CollectionName)]
public sealed class DevelopmentTestBypassHttpTests(ModuleProbeApplicationFactory factory)
    : IClassFixture<ModuleProbeApplicationFactory>
{
    [Theory]
    [InlineData("true", HttpStatusCode.OK)]
    [InlineData("false", HttpStatusCode.ServiceUnavailable)]
    public async Task UnlicensedDevelopmentRequest_FollowsTheBypassSwitch(string bypass, HttpStatusCode expected)
    {
        var token = TestContext.Current.CancellationToken;
        var (user, company, period) = await TradeHttp.SeedAsync(
            factory,
            FiscalPeriodStatus.Open,
            [StorageCenterEndpoints.WarehouseViewPermission, "roles.view"]);
        factory.License.Result = CustomerLicenseRuntimeResult.Rejected("license_missing");

        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Licensing:RuntimeGate:DevelopmentTestBypass", bypass);
            builder.UseSetting("Database:ApplyMigrations", "false");
            builder.UseSetting("Database:ApplyTradeMigrations", "false");
            builder.ConfigureTestServices(services =>
            {
                // Drive the real runtime-state projection from the controllable evaluator
                // (the factory's default fixture would always report an active license).
                services.RemoveAll<ILicenseRuntimeStateService>();
                services.AddScoped<ILicenseRuntimeStateService, LicenseRuntimeStateService>();
            });
        });
        using var client = TradeHttp.Create(host, out _);

        if (bypass != "true")
        {
            // Bypass off: the license gate denies before anything else, exactly like the
            // pre-D-169 Development host (see TradeDevelopmentNoBypassHttpTests).
            var denied = await client.GetAsync($"/api/v1/inventory/warehouses?periodId={period}", token);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, denied.StatusCode);
            Assert.Equal(expected, denied.StatusCode);
            return;
        }

        // Sign in through the very host under test: credentials, membership and role checks run
        // for real; only the license runtime gates are opened by the Development bypass.
        await Browser.SignInAsync(client, user);
        await TradeHttp.SelectContextAsync(client, company.Id, period);

        var inventory = await client.GetAsync($"/api/v1/inventory/warehouses?periodId={period}", token);
        Assert.Equal(expected, inventory.StatusCode);

        // The status endpoint still reports the actual installed license (missing), with the
        // effective Development access carried only by its own flag.
        var status = await client.GetFromJsonAsync<JsonElement>("/api/v1/licensing/status", token);
        Assert.Equal("unlicensed", status.GetProperty("state").GetString());
        Assert.Equal("license_missing", status.GetProperty("errorCode").GetString());
        Assert.True(status.GetProperty("developmentTestBypassEnabled").GetBoolean());
        Assert.Equal(JsonValueKind.Null, status.GetProperty("license").ValueKind);

        // Module administration: persisted activation stays truthful (no row exists for this
        // company), the license stays unusable, and only the separate bypass flag is on.
        var modules = await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/admin/companies/{company.Id}/modules", token);
        Assert.False(modules.GetProperty("licenseUsable").GetBoolean());
        Assert.Equal("license_missing", modules.GetProperty("licenseErrorCode").GetString());
        Assert.True(modules.GetProperty("developmentTestBypassEnabled").GetBoolean());
        var inventoryModule = modules.GetProperty("modules").EnumerateArray()
            .Single(item => item.GetProperty("subsystemCode").GetString() == LicenseSubsystemCodes.Inventory);
        Assert.False(inventoryModule.GetProperty("isLicenseEntitled").GetBoolean());
        Assert.False(inventoryModule.GetProperty("isActivatedInCompany").GetBoolean());
        Assert.False(inventoryModule.GetProperty("isEffectivelyEnabled").GetBoolean());
        Assert.True(inventoryModule.GetProperty("isDevelopmentBypassAccessible").GetBoolean());

        // /me/permissions follows effective access for its UI hint while each row remains truthful.
        var me = await client.GetFromJsonAsync<JsonElement>("/api/v1/me/permissions", token);
        var meCompany = me.GetProperty("company");
        Assert.Contains(
            LicenseSubsystemCodes.Inventory,
            meCompany.GetProperty("enabledModules").EnumerateArray().Select(item => item.GetString()));
        var meInventory = meCompany.GetProperty("modules").EnumerateArray()
            .Single(item => item.GetProperty("subsystemCode").GetString() == LicenseSubsystemCodes.Inventory);
        Assert.False(meInventory.GetProperty("isActivatedInCompany").GetBoolean());
        Assert.True(meInventory.GetProperty("isDevelopmentBypassAccessible").GetBoolean());

        // Nothing was persisted as a side effect of the bypass.
        var activationRows = await factory.WithDatabaseAsync(db =>
            db.CompanyModuleActivations.CountAsync(item => item.CompanyId == company.Id, token));
        Assert.Equal(0, activationRows);
    }
}
