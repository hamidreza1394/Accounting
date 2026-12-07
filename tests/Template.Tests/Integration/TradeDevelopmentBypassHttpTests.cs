using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain;
using Faranou.Modules.Trade.Application.Authorization;
using Infrastructure.Access;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// HTTP-level behaviour of the temporary Development-only Trade commercial license bypass
/// (DevelopmentLicenseBypass): on a real Development host with the explicit flag, the Trade
/// module works without any license payload or company activation — while the fail-closed
/// behaviour of every other environment is untouched, even when the same flag is configured.
/// </summary>
public class DevelopmentTradeBypassApplicationFactory : FaranouApplicationFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                // The real Development switch under test; ApplyMigrations is kept off because the
                // test host brings its own database up (appsettings.Development.json would turn
                // the startup migration convenience on otherwise).
                ["DevelopmentLicenseBypass:EnableTrade"] = "true",
                ["Database:ApplyMigrations"] = "false",
            }));
    }
}

/// <summary>The same flag configured on the regular (non-Development) test host: refused startup.</summary>
public sealed class NonDevelopmentTradeBypassFlagApplicationFactory : FaranouApplicationFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["DevelopmentLicenseBypass:EnableTrade"] = "true",
            }));
    }
}

/// <summary>Development host with the flag AND the opt-in installation license gate enabled.</summary>
public sealed class DevelopmentTradeBypassRuntimeGateApplicationFactory : DevelopmentTradeBypassApplicationFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Licensing:RuntimeGate:Enabled"] = "true",
            }));
    }
}

[Collection(TradeHttp.CollectionName)]
public sealed class TradeDevelopmentBypassHttpTests : IClassFixture<DevelopmentTradeBypassApplicationFactory>
{
    private readonly DevelopmentTradeBypassApplicationFactory _factory;

    public TradeDevelopmentBypassHttpTests(DevelopmentTradeBypassApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task DevelopmentBypassMakesTradeUsableWithoutAnyLicenseOrActivation()
    {
        var ct = TestContext.Current.CancellationToken;
        var partyView = TradePermissionCodes.FormView("party");

        var (user, company, period) = await TradeHttp.SeedAsync(_factory, FiscalPeriodStatus.Open, partyView);
        using var client = TradeHttp.Create(_factory, out _);
        await Browser.SignInAsync(client, user);
        await TradeHttp.SelectContextAsync(client, company.Id, period);

        // No license payload, no CompanySetupRecord and no CompanyModuleActivation row were
        // created; the capabilities hint must still be ready with the real permission codes.
        var capabilities = await client.GetFromJsonAsync<JsonElement>("/api/v1/trade/capabilities", ct);
        Assert.True(capabilities.GetProperty("available").GetBoolean());
        var permissions = capabilities.GetProperty("permissions").EnumerateArray().Select(x => x.GetString()!).ToArray();
        Assert.Equal([partyView], permissions);

        var me = await client.GetFromJsonAsync<JsonElement>("/api/v1/me/permissions", ct);
        Assert.True(me.GetProperty("isDevelopmentLicenseBypassActive").GetBoolean());
        var enabledModules = me.GetProperty("company").GetProperty("enabledModules")
            .EnumerateArray().Select(x => x.GetString()!).ToArray();
        Assert.Equal([CompanyModuleSubsystems.TradeImport], enabledModules);

        if (IntegrationDatabase.UsesSqlServer)
        {
            var list = await client.GetAsync("/api/v1/trade/parties", ct);
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        }
    }

    [Fact]
    public async Task DevelopmentBypassStillRequiresTheOperationalTradePermission()
    {
        var ct = TestContext.Current.CancellationToken;

        // A user with no trade.* permission code at all.
        var (user, company, period) = await TradeHttp.SeedAsync(_factory, FiscalPeriodStatus.Open, "users.list");
        using var client = TradeHttp.Create(_factory, out _);
        await Browser.SignInAsync(client, user);
        await TradeHttp.SelectContextAsync(client, company.Id, period);

        // The module itself is available in Development, but the permission hint stays empty...
        var capabilities = await client.GetFromJsonAsync<JsonElement>("/api/v1/trade/capabilities", ct);
        Assert.True(capabilities.GetProperty("available").GetBoolean());
        Assert.Empty(capabilities.GetProperty("permissions").EnumerateArray());

        // ...and the server still denies the operation with trade_forbidden (RBAC not bypassed).
        var list = await client.GetAsync("/api/v1/trade/parties", ct);
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.Equal("trade_forbidden", await TradeHttp.DetailAsync(list));
    }

    [Fact]
    public async Task DevelopmentBypassStillRejectsAnonymousRequests()
    {
        using var client = _factory.CreateBrowser();

        var response = await client.GetAsync("/api/v1/trade/capabilities", TestContext.Current.CancellationToken);

        // The bypass never covers authentication: an anonymous request is rejected by the API.
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}

public sealed class TradeNonDevelopmentBypassFlagHttpTests
{
    [Fact]
    public void NonDevelopmentHostRefusesToStartWhenTheFlagIsConfigured()
    {
        // The strongest fail-closed form: a non-Development host (here the regular Testing host,
        // like Production/Staging) with DevelopmentLicenseBypass:EnableTrade=true aborts during
        // startup — before any request can ever be served with the bypass.
        using var factory = new NonDevelopmentTradeBypassFlagApplicationFactory();

        Exception? failure = null;
        try
        {
            _ = factory.Services;
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        Assert.NotNull(failure);
        var root = failure is AggregateException aggregate ? aggregate.GetBaseException() : failure!;
        var invalidOperation = Assert.IsType<InvalidOperationException>(root);
        Assert.Contains("DevelopmentLicenseBypass", invalidOperation.Message, StringComparison.Ordinal);
    }
}

[Collection(TradeHttp.CollectionName)]
public sealed class TradeDevelopmentBypassRuntimeGateHttpTests : IClassFixture<DevelopmentTradeBypassRuntimeGateApplicationFactory>
{
    private readonly DevelopmentTradeBypassRuntimeGateApplicationFactory _factory;

    public TradeDevelopmentBypassRuntimeGateHttpTests(DevelopmentTradeBypassRuntimeGateApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RuntimeGatePassesTradePathsButKeepsOthersFailClosed()
    {
        using var client = _factory.CreateBrowser();

        // With the installation gate enabled and no license installed, non-Trade API paths stay
        // denied with license_required...
        var other = await client.GetAsync("/api/v1/me/permissions", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, other.StatusCode);
        Assert.Contains("license_required", await other.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);

        // ...while Trade API paths proceed (anonymous -> the API's own authentication rejects
        // them with 401 instead of the installation gate's 503).
        var trade = await client.GetAsync("/api/v1/trade/capabilities", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, trade.StatusCode);
    }
}
