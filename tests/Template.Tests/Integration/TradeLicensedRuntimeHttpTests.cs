using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain;
using Faranou.Licensing.Contracts;
using Faranou.Modules.Trade.Application.Authorization;
using Infrastructure.Access;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// Full HTTP + database integration tests using the production <see cref="Infrastructure.Trade.CompanyModuleTradeEntitlement"/>
/// (without replacing <c>ITradeModuleEntitlement</c>), proving end-to-end activation, isolation, and immediate revocation
/// across <c>/api/v1/admin/companies/{id}/modules</c>, <c>/api/v1/me/permissions</c>, <c>/api/v1/trade/capabilities</c>,
/// and <c>/api/v1/trade/parties</c>.
/// </summary>
public sealed class LicensedTradeApplicationFactory : FaranouApplicationFactory
{
    public const string InstallationId = "install-live-trade-http-01";

    public MutableCustomerLicenseEvaluator LicenseEvaluator { get; } = new();

    protected override IDictionary<string, string?> Settings =>
        new Dictionary<string, string?>(TradeHttp.WithDeploymentTenant(base.Settings))
        {
            [$"{CustomerProvisioningSettings.SectionName}:InstallationId"] = InstallationId,
        };

    protected override void ConfigureServices(IServiceCollection services)
    {
        // Keep production ITradeModuleEntitlement (CompanyModuleTradeEntitlement) intact!
        // Only supply a controllable installation license envelope evaluator for test transitions.
        services.RemoveAll<ICustomerLicenseRuntimeEvaluator>();
        services.AddSingleton<ICustomerLicenseRuntimeEvaluator>(LicenseEvaluator);
    }

    public sealed class MutableCustomerLicenseEvaluator : ICustomerLicenseRuntimeEvaluator
    {
        public CustomerLicenseRuntimeResult Result { get; set; } =
            CustomerLicenseRuntimeResult.Rejected("license_missing");

        public Task<CustomerLicenseRuntimeResult> EvaluateCurrentAsync(
            string localInstallationId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result);
    }
}

[Collection(TradeHttp.CollectionName)]
public sealed class TradeLicensedRuntimeHttpTests : IClassFixture<LicensedTradeApplicationFactory>
{
    private readonly LicensedTradeApplicationFactory _factory;

    public TradeLicensedRuntimeHttpTests(LicensedTradeApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ProductionTradeEntitlement_EnforcesLicenseActivationCompanyIsolationAndImmediateRevocationOverHttp()
    {
        var ct = TestContext.Current.CancellationToken;
        var partyView = TradePermissionCodes.FormView("party");
        var partyCreate = TradePermissionCodes.FormCreate("party");

        var (user, companyA, periodA) = await TradeHttp.SeedAsync(
            _factory,
            FiscalPeriodStatus.Open,
            "roles.view",
            "roles.update",
            "users.list",
            partyView,
            partyCreate);
        var (companyB, periodB) = await TradeHttp.SeedCompanyForUserAsync(
            _factory,
            user,
            FiscalPeriodStatus.Open,
            "users.list",
            partyView,
            partyCreate);

        var companyRefA = $"comp-ref-a-{companyA.Id:N}";
        var companyRefB = $"comp-ref-b-{companyB.Id:N}";
        await _factory.WithDatabaseAsync(async db =>
        {
            db.CompanySetupRecords.AddRange(
                new CompanySetupRecord
                {
                    CompanyId = companyA.Id,
                    CompanyReference = companyRefA,
                    InstallationId = LicensedTradeApplicationFactory.InstallationId,
                    CreatedAtUtc = DateTime.UtcNow,
                },
                new CompanySetupRecord
                {
                    CompanyId = companyB.Id,
                    CompanyReference = companyRefB,
                    InstallationId = LicensedTradeApplicationFactory.InstallationId,
                    CreatedAtUtc = DateTime.UtcNow,
                });
            await db.SaveChangesAsync(ct);
        });

        // Install v2 license entitling Company A to TRADE_IMPORT and Company B to finance only.
        _factory.LicenseEvaluator.Result = CustomerLicenseRuntimeResult.Usable(
            LicenseStatus.Valid,
            BuildV2Payload(
                new CompanyLicenseEntitlement(companyRefA, [LicenseSubsystemCodes.TradeImport], 10, []),
                new CompanyLicenseEntitlement(companyRefB, [LicenseSubsystemCodes.Finance], 10, [])));

        using var client = TradeHttp.Create(_factory, out _);
        await Browser.SignInAsync(client, user);
        await TradeHttp.SelectContextAsync(client, companyA.Id, periodA);

        // 1. Licensed for TRADE_IMPORT, but NOT yet activated in Company A -> unavailable everywhere!
        var capBefore = await client.GetFromJsonAsync<JsonElement>("/api/v1/trade/capabilities", ct);
        Assert.False(capBefore.GetProperty("available").GetBoolean());
        Assert.Empty(capBefore.GetProperty("permissions").EnumerateArray());

        var listBefore = await client.GetAsync("/api/v1/trade/parties", ct);
        Assert.Equal(HttpStatusCode.Forbidden, listBefore.StatusCode);
        Assert.Equal("trade_module_unavailable", await TradeHttp.DetailAsync(listBefore));

        var meBefore = await client.GetFromJsonAsync<JsonElement>("/api/v1/me/permissions", ct);
        var meCodesBefore = meBefore.GetProperty("company").GetProperty("permissionCodes")
            .EnumerateArray().Select(x => x.GetString()!).ToArray();
        Assert.Contains("users.list", meCodesBefore);
        Assert.DoesNotContain(partyView, meCodesBefore);
        Assert.DoesNotContain(partyCreate, meCodesBefore);
        Assert.Empty(meBefore.GetProperty("company").GetProperty("enabledModules").EnumerateArray());

        // 2. Enable TRADE_IMPORT for Company A via the real administration endpoint!
        var activateResponse = await TradeHttp.SendAsync(
            client,
            HttpMethod.Put,
            $"/api/v1/admin/companies/{companyA.Id}/modules/{CompanyModuleSubsystems.TradeImport}",
            new { isEnabled = true, changeReason = "فعال‌سازی بازرگانی برای شرکت الف" });
        Assert.Equal(HttpStatusCode.OK, activateResponse.StatusCode);
        var activateBody = await activateResponse.Content.ReadFromJsonAsync<JsonElement>(ct);
        var rowVersion = activateBody.GetProperty("rowVersion").GetString();
        Assert.True(activateBody.GetProperty("isEffectivelyEnabled").GetBoolean());

        // 3. Capabilities, /me/permissions, and Party read/write endpoints are now live for Company A!
        var capAfter = await client.GetFromJsonAsync<JsonElement>("/api/v1/trade/capabilities", ct);
        Assert.True(capAfter.GetProperty("available").GetBoolean());
        var capPerms = capAfter.GetProperty("permissions").EnumerateArray().Select(x => x.GetString()!).ToArray();
        Assert.Equal([partyCreate, partyView], capPerms);

        var meAfter = await client.GetFromJsonAsync<JsonElement>("/api/v1/me/permissions", ct);
        var meCodesAfter = meAfter.GetProperty("company").GetProperty("permissionCodes")
            .EnumerateArray().Select(x => x.GetString()!).ToArray();
        Assert.Contains(partyView, meCodesAfter);
        Assert.Contains(partyCreate, meCodesAfter);
        var enabledAfter = meAfter.GetProperty("company").GetProperty("enabledModules")
            .EnumerateArray().Select(x => x.GetString()!).ToArray();
        Assert.Equal([CompanyModuleSubsystems.TradeImport], enabledAfter);

        if (IntegrationDatabase.UsesSqlServer)
        {
            var createParty = await TradeHttp.SendAsync(
                client,
                HttpMethod.Post,
                TradePartyTestSupport.Base,
                TradePartyTestSupport.Body("LIVE-001", roles: ["Importer"], legalName: "تامین‌کننده آزمایشی"));
            Assert.Equal(HttpStatusCode.Created, createParty.StatusCode);

            var listAfter = await client.GetAsync(TradePartyTestSupport.Base, ct);
            Assert.Equal(HttpStatusCode.OK, listAfter.StatusCode);
        }

        // 4. Switch work context to sibling Company B (not entitled/activated for TRADE_IMPORT) -> strictly isolated (403)!
        await TradeHttp.SelectContextAsync(client, companyB.Id, periodB);
        var companyBList = await client.GetAsync("/api/v1/trade/parties", ct);
        Assert.Equal(HttpStatusCode.Forbidden, companyBList.StatusCode);
        Assert.Equal("trade_module_unavailable", await TradeHttp.DetailAsync(companyBList));

        // 5. Switch back to Company A and deactivate TRADE_IMPORT -> access and /me/permissions revoke immediately!
        await TradeHttp.SelectContextAsync(client, companyA.Id, periodA);
        var deactivateResponse = await TradeHttp.SendAsync(
            client,
            HttpMethod.Put,
            $"/api/v1/admin/companies/{companyA.Id}/modules/{CompanyModuleSubsystems.TradeImport}",
            new { isEnabled = false, rowVersion, changeReason = "تعلیق موقت ماژول بازرگانی" });
        Assert.Equal(HttpStatusCode.OK, deactivateResponse.StatusCode);

        var listRevoked = await client.GetAsync("/api/v1/trade/parties", ct);
        Assert.Equal(HttpStatusCode.Forbidden, listRevoked.StatusCode);
        Assert.Equal("trade_module_unavailable", await TradeHttp.DetailAsync(listRevoked));

        var meRevoked = await client.GetFromJsonAsync<JsonElement>("/api/v1/me/permissions", ct);
        var meCodesRevoked = meRevoked.GetProperty("company").GetProperty("permissionCodes")
            .EnumerateArray().Select(x => x.GetString()!).ToArray();
        Assert.DoesNotContain(partyView, meCodesRevoked);
        Assert.Empty(meRevoked.GetProperty("company").GetProperty("enabledModules").EnumerateArray());
    }

    private static LicensePayload BuildV2Payload(params CompanyLicenseEntitlement[] entitlements) =>
        new(
            LicensePayload.CurrentFormatVersion,
            "lic-live-trade-0001",
            LicensedTradeApplicationFactory.InstallationId,
            "FARANOU",
            LicensePayload.KindPerpetual,
            DateTimeOffset.UtcNow,
            null,
            null,
            0,
            1,
            LicenseLimits.Empty)
        {
            CompanyEntitlements = entitlements,
        };
}
