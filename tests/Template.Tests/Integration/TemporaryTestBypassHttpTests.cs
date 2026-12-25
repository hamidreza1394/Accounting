using System.Net;
using Domain;
using Server.Api.Inventory;
using Infrastructure.Licensing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>TEMPORARY (branch-only): the Development test bypass with no license installed at all.</summary>
[Collection(TradeHttp.CollectionName)]
public sealed class TemporaryTestBypassHttpTests(ModuleProbeApplicationFactory factory)
    : IClassFixture<ModuleProbeApplicationFactory>
{
    [Theory]
    [InlineData("true", HttpStatusCode.OK)]
    [InlineData("false", HttpStatusCode.ServiceUnavailable)]
    public async Task UnlicensedInventoryRequest_FollowsTheSwitch(string bypass, HttpStatusCode expected)
    {
        var token = TestContext.Current.CancellationToken;
        var (user, company, period) = await TradeHttp.SeedAsync(
            factory, FiscalPeriodStatus.Open, [StorageCenterEndpoints.WarehouseViewPermission]);
        factory.License.Result = CustomerLicenseRuntimeResult.Rejected("license_missing");

        // Sign in on the licensed test host, then send the same session to the host under test.
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Licensing:RuntimeGate:DevelopmentTestBypass", bypass);
            builder.UseSetting("Database:ApplyMigrations", "false");
            builder.UseSetting("Database:ApplyTradeMigrations", "false");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ILicenseRuntimeStateService>();
                services.AddScoped<ILicenseRuntimeStateService, LicenseRuntimeStateService>();
            });
        });
        using var client = TradeHttp.Create(host, out _);
        if (bypass == "true")
        {
            await Browser.SignInAsync(client, user);
            await TradeHttp.SelectContextAsync(client, company.Id, period);
        }

        var response = await client.GetAsync($"/api/v1/inventory/warehouses?periodId={period}", token);

        Assert.Equal(expected, response.StatusCode);
    }
}
