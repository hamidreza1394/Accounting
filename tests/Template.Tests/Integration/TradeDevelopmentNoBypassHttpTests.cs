using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain;
using Faranou.Modules.Trade.Application.Authorization;
using Infrastructure.Access;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// HTTP integration tests proving that NO Development license bypass exists any more
/// (mission 7.4): the mandatory <see cref="LicenseRuntimeGateMiddleware"/> and the production
/// module-entitlement path apply the same commercial control in the Development environment as
/// everywhere else. The legacy <c>DevelopmentLicenseBypass:EnableTrade</c> configuration key is
/// deliberately still present in these hosts' settings to prove it is inert: nothing reads it.
/// </summary>
public abstract class DevelopmentLicenseControlFactory : FaranouApplicationFactory
{
    public const string InstallationId = "install-dev-no-bypass-http-01";

    public MutableCustomerLicenseEvaluator LicenseEvaluator { get; } = new();

    /// <summary>Stable per-factory InMemory database name — the options lambda runs per context instance.</summary>
    private readonly string inMemoryDatabaseName = $"faranou-it-{Guid.NewGuid():N}";

    public DevelopmentLicenseControlFactory()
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
            // Legacy key of the removed Development bypass, kept on purpose: an unrecognised key
            // must not reopen any path (the old fail-closed validator is gone with the feature).
            ["DevelopmentLicenseBypass:EnableTrade"] = "true",
            ["Licensing:RuntimeGate:Enabled"] = "true",
            [$"{CustomerProvisioningSettings.SectionName}:InstallationId"] = InstallationId,
        };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Same wiring as FaranouApplicationFactory, but in the Development environment (the
        // environment whose bypass the mission removes).
        builder.UseEnvironment("Development");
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
        // Keep the production ITradeModuleEntitlement (CompanyModuleTradeEntitlement) intact —
        // the no-bypass proof must flow through the real decision core. Only the installation
        // license envelope evaluator is swapped for a controllable stub.
        services.RemoveAll<ICustomerLicenseRuntimeEvaluator>();
        services.AddSingleton<ICustomerLicenseRuntimeEvaluator>(LicenseEvaluator);

        if (UseActiveLicenseStateFixture)
        {
            services.RemoveAll<ILicenseRuntimeStateService>();
            services.AddSingleton<ILicenseRuntimeStateService, ActiveLicenseRuntimeStateService>();
        }
    }

    private sealed class ActiveLicenseRuntimeStateService : ILicenseRuntimeStateService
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
            string localInstallationId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result);
    }
}

/// <summary>Development host without any usable license: the global gate must deny everything normal.</summary>
public sealed class DevelopmentUnlicensedFactory : DevelopmentLicenseControlFactory
{
    protected override bool UseActiveLicenseStateFixture => false;
}

/// <summary>
/// Development host whose installation-level gate is satisfied but whose license evaluator
/// reports no usable license: the module-entitlement layer must still deny Trade.
/// </summary>
public sealed class DevelopmentNoEntitlementFactory : DevelopmentLicenseControlFactory
{
}

[Collection(TradeHttp.CollectionName)]
public sealed class TradeDevelopmentNoBypassHttpTests : IClassFixture<DevelopmentUnlicensedFactory>
{
    private readonly DevelopmentUnlicensedFactory _factory;

    public TradeDevelopmentNoBypassHttpTests(DevelopmentUnlicensedFactory factory) => _factory = factory;

    /// <summary>
    /// The legacy Development bypass key is present but unread: an unlicensed Development host
    /// keeps the Trade subtree (and every other normal path) fail-closed behind the mandatory
    /// license gate — 503 license_required, exactly like any other environment.
    /// </summary>
    [Fact]
    public async Task LegacyDevelopmentBypassConfiguration_DoesNotExemptTradeFromTheLicenseGate()
    {
        var ct = TestContext.Current.CancellationToken;
        _factory.LicenseEvaluator.Result = CustomerLicenseRuntimeResult.Rejected("license_missing");
        using var client = _factory.CreateClient();

        var capabilities = await client.GetAsync("/api/v1/trade/capabilities", ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, capabilities.StatusCode);
        var problem = await capabilities.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal("license_required", problem.GetProperty("error").GetString());

        var parties = await client.GetAsync("/api/v1/trade/parties", ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, parties.StatusCode);

        var session = await client.GetAsync("/api/v1/session", ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, session.StatusCode);

        var me = await client.GetAsync("/api/v1/me/permissions", ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, me.StatusCode);
    }
}

[Collection(TradeHttp.CollectionName)]
public sealed class TradeDevelopmentNoEntitlementBypassHttpTests : IClassFixture<DevelopmentNoEntitlementFactory>
{
    private readonly DevelopmentNoEntitlementFactory _factory;

    private static readonly string PartyView = TradePermissionCodes.FormView("party");
    private static readonly string PartyCreate = TradePermissionCodes.FormCreate("party");

    public TradeDevelopmentNoEntitlementBypassHttpTests(DevelopmentNoEntitlementFactory factory) => _factory = factory;

    /// <summary>
    /// With the gate satisfied, a Development host without a usable license keeps the normal
    /// commercial control: Trade is unavailable, the removed bypass hint is gone from the
    /// capabilities contract, and the administration mutation stays license-bounded.
    /// </summary>
    [Fact]
    public async Task DevelopmentWithoutLicense_KeepsCommercialControlAndNoBypassHint()
    {
        var ct = TestContext.Current.CancellationToken;
        _factory.LicenseEvaluator.Result = CustomerLicenseRuntimeResult.Rejected("license_missing");
        var (user, company, period) = await TradeHttp.SeedAsync(
            _factory, FiscalPeriodStatus.Open, "roles.view", "roles.update", "users.list", PartyView, PartyCreate);

        using var client = TradeHttp.Create(_factory, out _);
        await Browser.SignInAsync(client, user);
        await TradeHttp.SelectContextAsync(client, company.Id, period);

        // The capabilities probe answers honestly: no module, no permissions, and the removed
        // development-bypass hint is no longer part of the response contract at all.
        var capabilities = await client.GetFromJsonAsync<JsonElement>("/api/v1/trade/capabilities", ct);
        Assert.False(capabilities.GetProperty("available").GetBoolean());
        Assert.False(capabilities.TryGetProperty("developmentBypass", out _));
        Assert.Empty(capabilities.GetProperty("permissions").EnumerateArray());

        var list = await client.GetAsync(TradePartyTestSupport.Base, ct);
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.Equal("trade_module_unavailable", await TradeHttp.DetailAsync(list));

        var create = await TradeHttp.SendAsync(
            client, HttpMethod.Post, TradePartyTestSupport.Base,
            TradePartyTestSupport.Body("DEV-NO-BYPASS"));
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Equal("trade_module_unavailable", await TradeHttp.DetailAsync(create));

        // No module is effectively enabled while the installation has no usable license.
        var me = await client.GetFromJsonAsync<JsonElement>("/api/v1/me/permissions", ct);
        var modules = me.GetProperty("company").GetProperty("modules").EnumerateArray().ToArray();
        Assert.All(modules, item => Assert.False(item.GetProperty("isEffectivelyEnabled").GetBoolean()));
        Assert.Empty(me.GetProperty("company").GetProperty("enabledModules").EnumerateArray());

        // The administration mutation still fails closed on the missing license — no row is
        // created for this company (factories share one database, so the count is company-scoped).
        var activate = await TradeHttp.SendAsync(
            client, HttpMethod.Put,
            $"/api/v1/admin/companies/{company.Id}/modules/{CompanyModuleSubsystems.TradeImport}",
            new { isEnabled = true, changeReason = "تلاش برای فعال‌سازی بدون مجوز" });
        Assert.Equal(HttpStatusCode.Forbidden, activate.StatusCode);
        var activationRows = await _factory.WithDatabaseAsync(db =>
            db.CompanyModuleActivations.CountAsync(item => item.CompanyId == company.Id, ct));
        Assert.Equal(0, activationRows);
    }
}
