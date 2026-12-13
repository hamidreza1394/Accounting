using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain;
using Faranou.Licensing.Contracts;
using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Domain.Parties;
using Infrastructure.Access;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// HTTP integration tests of the temporary, Development-only commercial-license bypass of Trade
/// (<c>DevelopmentLicenseBypass:EnableTrade</c>) through the real pipeline:
/// <c>/api/v1/trade/capabilities</c>, <c>/api/v1/trade/parties</c>, <c>/api/v1/me/permissions</c>
/// and the admin module-activation endpoint. Covers the eight mandatory scenarios of the task.
/// </summary>
public abstract class DevelopmentTradeBypassFactory : FaranouApplicationFactory
{
    public const string InstallationId = "install-dev-bypass-http-01";

    public MutableCustomerLicenseEvaluator LicenseEvaluator { get; } = new();

    /// <summary>Stable per-factory InMemory database name — the options lambda runs per context instance.</summary>
    private readonly string inMemoryDatabaseName = $"faranou-it-{Guid.NewGuid():N}";

    /// <summary>Which host environment the factory runs (Development mirrors the local dev loop).</summary>
    protected virtual string HostEnvironment => "Development";

    /// <summary>Value of DevelopmentLicenseBypass:EnableTrade for this factory.</summary>
    protected virtual bool EnableBypass => true;

    /// <summary>Whether the global license runtime gate (Licensing:RuntimeGate:Enabled) is on.</summary>
    protected virtual bool RuntimeGateEnabled => true;

    /// <summary>Isolate the Development Trade bypass scenarios from license-state evaluation.</summary>
    protected virtual bool UseActiveLicenseStateFixture => true;

    public DevelopmentTradeBypassFactory()
    {
        // Environment variables are read after the appsettings files by the default host, so this
        // reliably neutralizes the Development-only auto-upgrade (which cannot run against the
        // in-memory test database) regardless of configuration source ordering.
        Environment.SetEnvironmentVariable("Database__ApplyMigrations", "false");
    }

    protected override IDictionary<string, string?> Settings =>
        new Dictionary<string, string?>(TradeHttp.WithDeploymentTenant(base.Settings))
        {
            // Development would auto-migrate on startup; keep the factory's own schema setup.
            ["Database:ApplyMigrations"] = "false",
            [$"{DevelopmentLicenseBypassOptions.SectionName}:{DevelopmentLicenseBypassOptions.EnableTradeKeyName}"] =
                EnableBypass ? "true" : "false",
            ["Licensing:RuntimeGate:Enabled"] = RuntimeGateEnabled ? "true" : "false",
            [$"{CustomerProvisioningSettings.SectionName}:InstallationId"] = InstallationId,
        };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Same wiring as FaranouApplicationFactory, but with the environment of this scenario.
        builder.UseEnvironment(HostEnvironment);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(Settings));
        builder.ConfigureTestServices(services =>
        {
            if (!IntegrationDatabase.UsesSqlServer)
            {
                services.RemoveAll<DbContextOptions<Data.DatabaseContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<Data.DatabaseContext>>();
                services.AddDbContext<Data.DatabaseContext>(options =>
                    options.UseInMemoryDatabase(inMemoryDatabaseName));
            }

            ConfigureServices(services);
        });
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        // The global Runtime Gate is always enabled. These focused Development bypass scenarios
        // use an active license-state fixture except where the test explicitly exercises the global
        // gate, which retains the real evaluator and remains fail-closed.
        if (UseActiveLicenseStateFixture)
        {
            services.RemoveAll<ILicenseRuntimeStateService>();
            services.AddSingleton<ILicenseRuntimeStateService, DevelopmentBypassActiveLicenseRuntimeStateService>();
        }

        // Keep the production ITradeModuleEntitlement (CompanyModuleTradeEntitlement) intact — the
        // bypass must flow through the real decision core. Only the installation license envelope
        // evaluator is swapped for a controllable stub.
        services.RemoveAll<ICustomerLicenseRuntimeEvaluator>();
        services.AddSingleton<ICustomerLicenseRuntimeEvaluator>(LicenseEvaluator);
    }

    private sealed class DevelopmentBypassActiveLicenseRuntimeStateService : ILicenseRuntimeStateService
    {
        public Task<LicenseRuntimeStateSnapshot> ResolveAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new LicenseRuntimeStateSnapshot(
                LicenseRuntimeState.Active,
                LicenseDeploymentModes.Dedicated,
                Status: null,
                ErrorCode: null,
                ValidatedPayload: null,
                ResolvedAtUtc: DateTimeOffset.UtcNow));
    }

    public sealed class MutableCustomerLicenseEvaluator : ICustomerLicenseRuntimeEvaluator
    {
        public CustomerLicenseRuntimeResult Result { get; set; } =
            CustomerLicenseRuntimeResult.Rejected("license_missing");

        public Task<CustomerLicenseRuntimeResult> EvaluateCurrentAsync(
            string localInstallationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result);
    }
}

/// <summary>Development + bypass enabled (scenario 1).</summary>
public sealed class DevelopmentTradeBypassOnFactory : DevelopmentTradeBypassFactory
{
}

/// <summary>Development + bypass disabled (scenario 2).</summary>
public sealed class DevelopmentTradeBypassOffFactory : DevelopmentTradeBypassFactory
{
    protected override bool EnableBypass => false;
}

/// <summary>Development + bypass enabled + global license runtime gate enabled (Trade exemption path).</summary>
public sealed class DevelopmentTradeBypassGateOnFactory : DevelopmentTradeBypassFactory
{
    protected override bool RuntimeGateEnabled => true;
    protected override bool UseActiveLicenseStateFixture => false;
}

/// <summary>Non-Development host with the bypass flag enabled: must refuse to start (scenario 3).</summary>
public sealed class ProductionTradeBypassFlagFactory : DevelopmentTradeBypassFactory
{
    protected override string HostEnvironment => "Production";
}

/// <summary>Production-like (Testing) host without the bypass: real commercial control (scenarios 4, 5).</summary>
public sealed class TestingCommercialControlFactory : DevelopmentTradeBypassFactory
{
    protected override string HostEnvironment => "Testing";

    protected override bool EnableBypass => false;
    protected override bool UseActiveLicenseStateFixture => false;
}

[Collection(TradeHttp.CollectionName)]
public sealed class TradeDevelopmentBypassHttpTests : IClassFixture<DevelopmentTradeBypassOnFactory>
{
    private readonly DevelopmentTradeBypassOnFactory _factory;

    public TradeDevelopmentBypassHttpTests(DevelopmentTradeBypassOnFactory factory) => _factory = factory;

    private static readonly string PartyView = TradePermissionCodes.FormView("party");
    private static readonly string PartyCreate = TradePermissionCodes.FormCreate("party");

    /// <summary>Scenario 1: Development + bypass → Trade usable without any commercial license or activation.</summary>
    [Fact]
    public async Task DevelopmentBypass_TradeIsUsableWithoutLicenseOrActivation_AndUIReportsDevelopmentMode()
    {
        var ct = TestContext.Current.CancellationToken;
        var (user, company, period) = await TradeHttp.SeedAsync(
            _factory, FiscalPeriodStatus.Open, "users.list", PartyView, PartyCreate);

        using var client = TradeHttp.Create(_factory, out _);
        await Browser.SignInAsync(client, user);
        await TradeHttp.SelectContextAsync(client, company.Id, period);

        // 1. Capabilities: available with the bypass, and honestly flagged as development mode.
        var capabilities = await client.GetFromJsonAsync<JsonElement>("/api/v1/trade/capabilities", ct);
        Assert.True(capabilities.GetProperty("available").GetBoolean());
        Assert.True(capabilities.GetProperty("developmentBypass").GetBoolean());
        var granted = capabilities.GetProperty("permissions").EnumerateArray().Select(x => x.GetString()!).ToArray();
        Assert.Equal([PartyCreate, PartyView], granted);

        // 2. The permission surface exposes trade.* again (entitlement no longer filters them).
        var me = await client.GetFromJsonAsync<JsonElement>("/api/v1/me/permissions", ct);
        var modules = me.GetProperty("company").GetProperty("modules").EnumerateArray().ToArray();
        var tradeModule = modules.Single(item =>
            item.GetProperty("subsystemCode").GetString() == CompanyModuleSubsystems.TradeImport);
        Assert.True(tradeModule.GetProperty("isEffectivelyEnabled").GetBoolean());
        Assert.True(tradeModule.GetProperty("isLicenseEntitled").GetBoolean());
        Assert.False(tradeModule.GetProperty("isActivatedInCompany").GetBoolean());
        var meCodes = me.GetProperty("company").GetProperty("permissionCodes")
            .EnumerateArray().Select(x => x.GetString()!).ToArray();
        Assert.Contains(PartyView, meCodes);
        Assert.Contains(PartyCreate, meCodes);

        // 3. Party read/write endpoints really work (SQL Server runs the full store).
        if (IntegrationDatabase.UsesSqlServer)
        {
            var createParty = await TradeHttp.SendAsync(
                client, HttpMethod.Post, TradePartyTestSupport.Base,
                TradePartyTestSupport.Body("DEV-001", legalName: "تامین‌کنندهٔ محیط توسعه"));
            Assert.Equal(HttpStatusCode.Created, createParty.StatusCode);

            var list = await TradeHttp.SendAsync(client, HttpMethod.Get, TradePartyTestSupport.Base);
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        }
    }

    /// <summary>Scenario 6: even in Development, a user without Trade permissions stays out.</summary>
    [Fact]
    public async Task DevelopmentBypass_DoesNotBypassUserPermissions()
    {
        var ct = TestContext.Current.CancellationToken;
        var (user, company, period) = await TradeHttp.SeedAsync(_factory, FiscalPeriodStatus.Open, "users.list");

        using var client = TradeHttp.Create(_factory, out _);
        await Browser.SignInAsync(client, user);
        await TradeHttp.SelectContextAsync(client, company.Id, period);

        var capabilities = await client.GetFromJsonAsync<JsonElement>("/api/v1/trade/capabilities", ct);
        // The module is available, but the user holds no Trade permission codes.
        Assert.True(capabilities.GetProperty("available").GetBoolean());
        Assert.Empty(capabilities.GetProperty("permissions").EnumerateArray());

        var list = await client.GetAsync(TradePartyTestSupport.Base, ct);
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.Equal("trade_forbidden", await TradeHttp.DetailAsync(list));

        var create = await TradeHttp.SendAsync(
            client, HttpMethod.Post, TradePartyTestSupport.Base,
            TradePartyTestSupport.Body("DEV-403"));
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Equal("trade_forbidden", await TradeHttp.DetailAsync(create));
    }

    /// <summary>Scenario 7: another company's data stays unreachable — ownership is never bypassed.</summary>
    [Fact]
    public async Task DevelopmentBypass_DoesNotBypassCompanyDataIsolation()
    {
        Assert.SkipUnless(TradePartyTestSupport.SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var ct = TestContext.Current.CancellationToken;
        var (user, company, period) = await TradeHttp.SeedAsync(
            _factory, FiscalPeriodStatus.Open, "users.list", PartyView, PartyCreate);
        await TradePartyTestSupport.SeedPartyAsync(_factory, company.Id, "DEV-OWN", roles: [PartyRole.Seller]);
        var foreignCompany = await TradeHttp.AddTenantCompanyAsync(_factory, TestData.Unique("foreign-"));
        await TradePartyTestSupport.SeedPartyAsync(_factory, foreignCompany.Id, "DEV-FOREIGN", roles: [PartyRole.Seller]);

        using var client = TradeHttp.Create(_factory, out _);
        await Browser.SignInAsync(client, user);
        await TradeHttp.SelectContextAsync(client, company.Id, period);

        // Own company: visible. Another company's party: the same empty 404 for every access shape.
        var list = await TradeHttp.SendAsync(client, HttpMethod.Get, $"{TradePartyTestSupport.Base}?search=DEV-FOREIGN");
        var body = await TradePartyTestSupport.JsonAsync(list);
        Assert.Equal(0, body.GetProperty("totalCount").GetInt32());

        var foreignId = Guid.Empty;
        await TradePartyTestSupport.WithTradeAsync(_factory, async db =>
        {
            foreignId = await db.Parties.AsNoTracking()
                .Where(item => item.Code == "DEV-FOREIGN")
                .Select(item => item.Id)
                .SingleAsync(ct);
        });
        var foreignDetail = await client.GetAsync($"{TradePartyTestSupport.Base}/{foreignId}", ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignDetail.StatusCode);
        Assert.Equal(string.Empty, await TradePartyTestSupport.BodyAsync(foreignDetail));
    }

    /// <summary>
    /// Scenario 8 (part 1): other subsystems are untouched, and the admin activation mutation is
    /// still license-bounded — the bypass never fabricates activation/license data.
    /// </summary>
    [Fact]
    public async Task DevelopmentBypass_LeavesOtherSubsystemsAndAdminMutationsUntouched()
    {
        var ct = TestContext.Current.CancellationToken;
        var (user, company, period) = await TradeHttp.SeedAsync(
            _factory, FiscalPeriodStatus.Open, "roles.view", "roles.update", "users.list", PartyView, PartyCreate);

        using var client = TradeHttp.Create(_factory, out _);
        await Browser.SignInAsync(client, user);
        await TradeHttp.SelectContextAsync(client, company.Id, period);

        // Finance (and every other module) stays disabled without a license.
        var me = await client.GetFromJsonAsync<JsonElement>("/api/v1/me/permissions", ct);
        var modules = me.GetProperty("company").GetProperty("modules").EnumerateArray().ToArray();
        Assert.All(modules, item =>
        {
            var isTrade = item.GetProperty("subsystemCode").GetString() == CompanyModuleSubsystems.TradeImport;
            Assert.Equal(isTrade, item.GetProperty("isEffectivelyEnabled").GetBoolean());
        });
        Assert.Empty(me.GetProperty("company").GetProperty("enabledModules").EnumerateArray()
            .Where(code => code.GetString() != CompanyModuleSubsystems.TradeImport));

        // The administration mutation still fails closed on the missing license — no row is created
        // for this company (factories share one database, so the count must be company-scoped).
        var activate = await TradeHttp.SendAsync(
            client, HttpMethod.Put,
            $"/api/v1/admin/companies/{company.Id}/modules/{CompanyModuleSubsystems.TradeImport}",
            new { isEnabled = true, changeReason = "تلاش برای فعال‌سازی بدون مجوز" });
        Assert.Equal(HttpStatusCode.Forbidden, activate.StatusCode);
        var activationRows = await _factory.WithDatabaseAsync(db =>
            db.CompanyModuleActivations.CountAsync(item => item.CompanyId == company.Id, ct));
        Assert.Equal(0, activationRows);

        // Sanity: the selected work context is the company of this test (period used above).
        Assert.NotEqual(Guid.Empty, period);
    }
}

[Collection(TradeHttp.CollectionName)]
public sealed class TradeDevelopmentBypassDisabledHttpTests : IClassFixture<DevelopmentTradeBypassOffFactory>
{
    private readonly DevelopmentTradeBypassOffFactory _factory;

    public TradeDevelopmentBypassDisabledHttpTests(DevelopmentTradeBypassOffFactory factory) => _factory = factory;

    private static readonly string PartyView = TradePermissionCodes.FormView("party");

    /// <summary>Scenario 2: Development with the flag off keeps the normal commercial control.</summary>
    [Fact]
    public async Task DevelopmentWithoutBypass_KeepsCommercialControl()
    {
        var ct = TestContext.Current.CancellationToken;
        var (user, company, period) = await TradeHttp.SeedAsync(_factory, FiscalPeriodStatus.Open, "users.list", PartyView);

        using var client = TradeHttp.Create(_factory, out _);
        await Browser.SignInAsync(client, user);
        await TradeHttp.SelectContextAsync(client, company.Id, period);

        // The capabilities probe stays reachable and honestly reports available=false (HTTP 200);
        // the gated operations are the ones that fail closed with 403 trade_module_unavailable.
        var capabilities = await client.GetFromJsonAsync<JsonElement>("/api/v1/trade/capabilities", ct);
        Assert.False(capabilities.GetProperty("available").GetBoolean());
        Assert.False(capabilities.GetProperty("developmentBypass").GetBoolean());
        Assert.Empty(capabilities.GetProperty("permissions").EnumerateArray());

        var list = await client.GetAsync(TradePartyTestSupport.Base, ct);
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.Equal("trade_module_unavailable", await TradeHttp.DetailAsync(list));

        var me = await client.GetFromJsonAsync<JsonElement>("/api/v1/me/permissions", ct);
        var modules = me.GetProperty("company").GetProperty("modules").EnumerateArray().ToArray();
        var tradeModule = modules.Single(item =>
            item.GetProperty("subsystemCode").GetString() == CompanyModuleSubsystems.TradeImport);
        Assert.False(tradeModule.GetProperty("isEffectivelyEnabled").GetBoolean());
    }
}

[Collection(TradeHttp.CollectionName)]
public sealed class TradeDevelopmentBypassGlobalGateHttpTests : IClassFixture<DevelopmentTradeBypassGateOnFactory>
{
    private readonly DevelopmentTradeBypassGateOnFactory _factory;

    public TradeDevelopmentBypassGlobalGateHttpTests(DevelopmentTradeBypassGateOnFactory factory) => _factory = factory;

    /// <summary>
    /// With the global license runtime gate enabled, an unlicensed Development host keeps every
    /// other path fail-closed (503 license_required — even the login page, per Issue #396) while
    /// the Trade subtree alone is exempted from the license stage. The Trade endpoints then answer
    /// with their own authentication verdict (401) instead of the license verdict (503), which
    /// proves the exemption without bypassing authentication.
    /// </summary>
    [Fact]
    public async Task GlobalLicenseGate_BlocksOtherPathsButExemptsOnlyTradeInDevelopment()
    {
        var ct = TestContext.Current.CancellationToken;
        _factory.LicenseEvaluator.Result = CustomerLicenseRuntimeResult.Rejected("license_missing");
        using var client = _factory.CreateClient();

        // Trade path: exempted from the license stage by the Development bypass (401 = its own auth).
        var capabilities = await client.GetAsync("/api/v1/trade/capabilities", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, capabilities.StatusCode);

        // Every other normal path: still fail-closed behind the license gate.
        var session = await client.GetAsync("/api/v1/session", ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, session.StatusCode);
        var problem = await session.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal("license_required", problem.GetProperty("error").GetString());

        var me = await client.GetAsync("/api/v1/me/permissions", ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, me.StatusCode);
    }
}

[Collection(TradeHttp.CollectionName)]
public sealed class TradeProductionLicenseControlHttpTests : IClassFixture<TestingCommercialControlFactory>
{
    private readonly TestingCommercialControlFactory _factory;

    private static readonly string PartyView = TradePermissionCodes.FormView("party");
    private static readonly string PartyCreate = TradePermissionCodes.FormCreate("party");

    public TradeProductionLicenseControlHttpTests(TestingCommercialControlFactory factory) => _factory = factory;

    /// <summary>Scenario 4: valid license + company activation grants access — no bypass involved.</summary>
    [Fact]
    public async Task ValidLicenseAndActivation_GrantsAccess_InNonDevelopmentEnvironment()
    {
        var ct = TestContext.Current.CancellationToken;
        var (user, company, period) = await TradeHttp.SeedAsync(
            _factory, FiscalPeriodStatus.Open, "roles.view", "roles.update", "users.list", PartyView, PartyCreate);
        var companyRef = $"comp-ref-{company.Id:N}";
        await _factory.WithDatabaseAsync(async db =>
        {
            db.CompanySetupRecords.Add(new CompanySetupRecord
            {
                CompanyId = company.Id,
                CompanyReference = companyRef,
                InstallationId = DevelopmentTradeBypassFactory.InstallationId,
                CreatedAtUtc = DateTime.UtcNow,
            });
            await db.SaveChangesAsync(ct);
        });
        _factory.LicenseEvaluator.Result = CustomerLicenseRuntimeResult.Usable(
            LicenseStatus.Valid,
            BuildV2Payload(new CompanyLicenseEntitlement(companyRef, [LicenseSubsystemCodes.TradeImport], 10, [])));

        using var client = TradeHttp.Create(_factory, out _);
        await Browser.SignInAsync(client, user);
        await TradeHttp.SelectContextAsync(client, company.Id, period);

        // Not activated yet -> the probe reports unavailable and the gated list stays blocked.
        var before = await client.GetFromJsonAsync<JsonElement>("/api/v1/trade/capabilities", ct);
        Assert.False(before.GetProperty("available").GetBoolean());
        var listBefore = await client.GetAsync(TradePartyTestSupport.Base, ct);
        Assert.Equal(HttpStatusCode.Forbidden, listBefore.StatusCode);
        Assert.Equal("trade_module_unavailable", await TradeHttp.DetailAsync(listBefore));

        // Activate through the real administration endpoint, bounded by the license ceiling.
        var activate = await TradeHttp.SendAsync(
            client, HttpMethod.Put,
            $"/api/v1/admin/companies/{company.Id}/modules/{CompanyModuleSubsystems.TradeImport}",
            new { isEnabled = true, changeReason = "فعال‌سازی بازرگانی با مجوز معتبر" });
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);

        var capabilities = await client.GetFromJsonAsync<JsonElement>("/api/v1/trade/capabilities", ct);
        Assert.True(capabilities.GetProperty("available").GetBoolean());
        Assert.False(capabilities.GetProperty("developmentBypass").GetBoolean());
    }

    /// <summary>Scenario 5: an invalid/expired license blocks Trade per the Licensing policy.</summary>
    [Fact]
    public async Task InvalidLicense_BlocksTrade_InNonDevelopmentEnvironment()
    {
        var ct = TestContext.Current.CancellationToken;
        // An invalid installation license is rejected by the mandatory Runtime Gate before
        // sign-in or Trade-specific authorization. Do not try to create a company session first:
        // the login page is intentionally unavailable while the installation is unlicensed.
        await TradeHttp.SeedAsync(_factory, FiscalPeriodStatus.Open, "users.list", PartyView);
        _factory.LicenseEvaluator.Result = CustomerLicenseRuntimeResult.Rejected("license_expired");

        using var client = TradeHttp.Create(_factory, out _);

        using var capabilities = await client.GetAsync("/api/v1/trade/capabilities", ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, capabilities.StatusCode);
        // The 503 here is produced by LicenseRuntimeGateMiddleware.DenyAsync, whose body carries
        // { error, state, deploymentMode }; the trade endpoints' own "detail" contract does not
        // apply to gate rejections, so read the gate's error/state fields.
        var gateBody = await capabilities.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal("license_invalid", gateBody.GetProperty("error").GetString());
        Assert.Equal("invalid", gateBody.GetProperty("state").GetString());

        using var list = await client.GetAsync(TradePartyTestSupport.Base, ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, list.StatusCode);
        var listBody = await list.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal("license_invalid", listBody.GetProperty("error").GetString());
        Assert.Equal("invalid", listBody.GetProperty("state").GetString());
    }

    private static LicensePayload BuildV2Payload(params CompanyLicenseEntitlement[] entitlements) =>
        new(
            LicensePayload.CurrentFormatVersion,
            "lic-dev-bypass-http-01",
            DevelopmentTradeBypassFactory.InstallationId,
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

[Collection(TradeHttp.CollectionName)]
public sealed class TradeProductionBypassGuardHttpTests
{
    /// <summary>
    /// Scenario 3: a Production (or any non-Development) host with the bypass flag enabled refuses
    /// to start — fail-closed at startup, before any request can be served.
    /// </summary>
    [Fact]
    public void ProductionHostWithBypassFlagEnabled_RefusesToStart()
    {
        using var factory = new ProductionTradeBypassFlagFactory();

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("DevelopmentLicenseBypass", exception.Message, StringComparison.Ordinal);
    }
}
