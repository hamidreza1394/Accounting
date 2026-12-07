using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Access;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Infrastructure.Tenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Tests of the temporary, Development-only commercial license bypass of the Trade module
/// (DevelopmentLicenseBypass). Fail-closed guarantees: the bypass is inert (and configured
/// hosts refuse to start) outside Development, only TRADE_IMPORT is covered, and the
/// company/tenant scope plus the operational RBAC permission stay fully enforced.
/// </summary>
public sealed class DevelopmentLicenseBypassTests
{
    private const string InstallationId = "install-dev-bypass-01";

    // --- 1. resolved state and fail-fast validation -------------------------------------------------

    [Fact]
    public void DevelopmentHostWithoutTheFlagIsInert()
    {
        var bypass = new DevelopmentLicenseBypass(
            Env(Environments.Development), Options.Create(new DevelopmentLicenseBypassOptions()));

        Assert.False(bypass.EnableTrade);
        Assert.False(bypass.IsActive);
        Assert.False(bypass.IsCommercialControlSkipped(CompanyModuleSubsystems.TradeImport));
    }

    [Fact]
    public void DevelopmentHostWithTheFlagIsActiveForTradeOnly()
    {
        var bypass = new DevelopmentLicenseBypass(
            Env(Environments.Development),
            Options.Create(new DevelopmentLicenseBypassOptions { EnableTrade = true }));

        Assert.True(bypass.IsActive);
        Assert.True(bypass.IsCommercialControlSkipped(CompanyModuleSubsystems.TradeImport));
        // Every other company module keeps its full commercial enforcement.
        Assert.False(bypass.IsCommercialControlSkipped(CompanyModuleSubsystems.Finance));
        Assert.False(bypass.IsCommercialControlSkipped(CompanyModuleSubsystems.Sales));
        Assert.False(bypass.IsCommercialControlSkipped(CompanyModuleSubsystems.Inventory));
        Assert.False(bypass.IsCommercialControlSkipped(CompanyModuleSubsystems.Treasury));
        Assert.False(bypass.IsCommercialControlSkipped("anything_else"));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("Testing")]
    public void NonDevelopmentHostWithTheFlagRefusesToStart(string environmentName)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => new DevelopmentLicenseBypass(
            Env(environmentName),
            Options.Create(new DevelopmentLicenseBypassOptions { EnableTrade = true })));

        Assert.Contains(DevelopmentLicenseBypassOptions.SectionName, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NonDevelopmentHostWithoutTheFlagStartsAndStaysInert()
    {
        var bypass = new DevelopmentLicenseBypass(
            Env(Environments.Production),
            Options.Create(new DevelopmentLicenseBypassOptions { EnableTrade = false }));

        Assert.False(bypass.IsActive);
        Assert.False(bypass.IsCommercialControlSkipped(CompanyModuleSubsystems.TradeImport));
    }

    // --- 2. CompanyModuleActivationService.EvaluateModuleAccessAsync --------------------------------

    [Fact]
    public async Task DevelopmentWithBypassAllowsTradeWithoutAnyLicenseOrActivation()
    {
        await using var fixture = new ModuleFixture(bypassActive: true);
        await fixture.SaveAsync();

        // No license payload is installed and no CompanyModuleActivation row exists; the module
        // runtime decision for Trade must still be allowed (read and write).
        var read = await fixture.ModuleActivation.EvaluateModuleAccessAsync(
            fixture.CompanyId, CompanyModuleSubsystems.TradeImport, isWriteIntent: false,
            cancellationToken: TestContext.Current.CancellationToken);
        var write = await fixture.ModuleActivation.EvaluateModuleAccessAsync(
            fixture.CompanyId, CompanyModuleSubsystems.TradeImport, isWriteIntent: true,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(read.Allowed, read.DenyCode ?? "no deny code");
        Assert.True(write.Allowed, write.DenyCode ?? "no deny code");
        Assert.Equal(fixture.TenantId, read.CompanyTenantId);
    }

    [Fact]
    public async Task DevelopmentWithBypassStillEnforcesTenantAndCompanyScope()
    {
        await using var fixture = new ModuleFixture(bypassActive: true);
        await fixture.SaveAsync();
        var otherTenantCompanyId = fixture.AddOtherTenantCompany();
        await fixture.SaveAsync();

        // The trusted tenant boundary of the host (requiredTenantId) is NOT part of the bypass:
        // a company of another tenant stays CompanyNotFound even with the bypass active, so the
        // bypass never weakens TenantId/CompanyId ownership controls.
        var crossTenant = await fixture.ModuleActivation.EvaluateModuleAccessAsync(
            otherTenantCompanyId, CompanyModuleSubsystems.TradeImport, isWriteIntent: false,
            requiredTenantId: fixture.TenantId,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(crossTenant.Allowed);
        Assert.Equal("company_not_found", crossTenant.DenyCode);

        // The company of the resolved tenant keeps working under the bypass.
        var ownTenant = await fixture.ModuleActivation.EvaluateModuleAccessAsync(
            fixture.CompanyId, CompanyModuleSubsystems.TradeImport, isWriteIntent: false,
            requiredTenantId: fixture.TenantId,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(ownTenant.Allowed, ownTenant.DenyCode ?? "no deny code");
    }

    [Fact]
    public async Task DevelopmentWithBypassKeepsOtherSubsystemsFailClosed()
    {
        await using var fixture = new ModuleFixture(bypassActive: true);
        await fixture.SaveAsync();

        foreach (var code in new[] { CompanyModuleSubsystems.Finance, CompanyModuleSubsystems.Sales, CompanyModuleSubsystems.Inventory, CompanyModuleSubsystems.Treasury })
        {
            var decision = await fixture.ModuleActivation.EvaluateModuleAccessAsync(
                fixture.CompanyId, code, isWriteIntent: false,
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.False(decision.Allowed);
            Assert.Equal("license_missing", decision.DenyCode);
        }
    }

    [Fact]
    public async Task DevelopmentWithoutBypassKeepsNormalLicenseControl()
    {
        await using var fixture = new ModuleFixture(bypassActive: false);
        await fixture.SaveAsync();

        var decision = await fixture.ModuleActivation.EvaluateModuleAccessAsync(
            fixture.CompanyId, CompanyModuleSubsystems.TradeImport, isWriteIntent: false,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(decision.Allowed);
        Assert.Equal("license_missing", decision.DenyCode);
    }

    [Fact]
    public async Task DevelopmentWithBypassAllowsTradeEvenWhenLicensedButNotActivated()
    {
        // The bypass covers BOTH commercial controls: a valid licensed installation that has not
        // enabled the module for the company must still be usable in Development with the bypass,
        // so teams can test the module before the activation workflow exists.
        await using var fixture = new ModuleFixture(bypassActive: true);
        fixture.SetValidLicenseForCompany([CompanyModuleSubsystems.Finance]);
        await fixture.SaveAsync();

        var decision = await fixture.ModuleActivation.EvaluateModuleAccessAsync(
            fixture.CompanyId, CompanyModuleSubsystems.TradeImport, isWriteIntent: true,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(decision.Allowed, decision.DenyCode ?? "no deny code");
    }

    [Fact]
    public async Task NonDevelopmentHostWithExpiredLicenseFollowsRestrictedPolicyForTrade()
    {
        // Defence in depth: even if a bypass instance existed on a non-Development host, the
        // resolved state would be inert and the license decision stays fail-closed.
        await using var fixture = new ModuleFixture(
            bypassActive: false,
            bypassEnvironment: Environments.Production,
            bypassEnableTrade: false);

        fixture.SetExpiredLicenseForCompany([CompanyModuleSubsystems.TradeImport]);
        fixture.EnableModuleActivation(CompanyModuleSubsystems.TradeImport);
        await fixture.SaveAsync();

        var read = await fixture.ModuleActivation.EvaluateModuleAccessAsync(
            fixture.CompanyId, CompanyModuleSubsystems.TradeImport, isWriteIntent: false,
            cancellationToken: TestContext.Current.CancellationToken);
        var write = await fixture.ModuleActivation.EvaluateModuleAccessAsync(
            fixture.CompanyId, CompanyModuleSubsystems.TradeImport, isWriteIntent: true,
            cancellationToken: TestContext.Current.CancellationToken);

        // Restricted (expired term) + Dedicated: read stays visible, write is denied (D-059 §7).
        Assert.True(read.Allowed, read.DenyCode ?? "no deny code");
        Assert.False(write.Allowed);
        Assert.Equal("license_restricted", write.DenyCode);
    }

    [Fact]
    public async Task NonDevelopmentHostWithRevokedLicenseDeniesTrade()
    {
        await using var fixture = new ModuleFixture(
            bypassActive: false,
            bypassEnvironment: Environments.Production,
            bypassEnableTrade: false);

        fixture.SetInvalidLicense("license_invalid");
        await fixture.SaveAsync();

        var decision = await fixture.ModuleActivation.EvaluateModuleAccessAsync(
            fixture.CompanyId, CompanyModuleSubsystems.TradeImport, isWriteIntent: false,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(decision.Allowed);
        Assert.Equal("license_invalid", decision.DenyCode);
    }

    // --- 3. RBAC and company isolation through the service guard ------------------------------------

    [Fact]
    public async Task DevelopmentWithBypassStillRequiresTheOperationalPermission()
    {
        await using var fixture = new ModuleFixture(bypassActive: true);
        fixture.AddMembershipPermission(fixture.UserId, "trade.form.party.view");
        await fixture.SaveAsync();

        var withoutPermission = await fixture.CreateGuard().AuthorizeAsync(
            fixture.UserId, fixture.CompanyId, CompanyModuleSubsystems.TradeImport,
            "trade.form.party.create", CompanyModuleAccessIntent.Write,
            TestContext.Current.CancellationToken);
        var withPermission = await fixture.CreateGuard().AuthorizeAsync(
            fixture.UserId, fixture.CompanyId, CompanyModuleSubsystems.TradeImport,
            "trade.form.party.view", CompanyModuleAccessIntent.Read,
            TestContext.Current.CancellationToken);

        // The bypass only covers the commercial license/activation control; the RBAC permission
        // (and the permission/subsystem binding) is still enforced even in Development.
        Assert.Equal(CompanyModuleServiceOutcome.Forbidden, withoutPermission.Outcome);
        Assert.Equal("permission_denied", withoutPermission.DenyCode);
        Assert.Equal(CompanyModuleServiceOutcome.Allowed, withPermission.Outcome);
    }

    [Fact]
    public async Task DevelopmentWithBypassStillRequiresCompanyMembership()
    {
        await using var fixture = new ModuleFixture(bypassActive: true);
        fixture.AddMembershipPermission(fixture.UserId, "trade.form.party.view");
        await fixture.SaveAsync();
        var otherTenantCompanyId = fixture.AddOtherTenantCompany();
        await fixture.SaveAsync();

        var decision = await fixture.CreateGuard().AuthorizeAsync(
            fixture.UserId, otherTenantCompanyId, CompanyModuleSubsystems.TradeImport,
            "trade.form.party.view", CompanyModuleAccessIntent.Read,
            TestContext.Current.CancellationToken);

        // A user of another company/tenant learns nothing and sees nothing (company_not_found),
        // with or without the bypass.
        Assert.Equal(CompanyModuleServiceOutcome.CompanyNotFound, decision.Outcome);
    }

    [Fact]
    public async Task ServiceGuardRefusesNonTradeModulePermissionBindingEvenWithBypass()
    {
        await using var fixture = new ModuleFixture(bypassActive: true);
        fixture.AddMembershipPermission(fixture.UserId, "users.list");
        await fixture.SaveAsync();

        var decision = await fixture.CreateGuard().AuthorizeAsync(
            fixture.UserId, fixture.CompanyId, CompanyModuleSubsystems.TradeImport,
            "users.list", CompanyModuleAccessIntent.Read,
            TestContext.Current.CancellationToken);

        // The classifier binding (permission belongs to the declared subsystem) stays enforced.
        Assert.Equal(CompanyModuleServiceOutcome.Forbidden, decision.Outcome);
        Assert.Equal("permission_module_mismatch", decision.DenyCode);
    }

    // --- 4. module snapshot / UI hint ----------------------------------------------------------------

    [Fact]
    public async Task DevelopmentWithBypassReportsTradeAsEffectivelyEnabledWithoutFakingEntitlement()
    {
        await using var fixture = new ModuleFixture(bypassActive: true);
        await fixture.SaveAsync();

        var result = await fixture.ModuleActivation.GetCompanyModulesAsync(
            fixture.CompanyId, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(CompanyModuleQueryStatus.Succeeded, result.Status);
        var items = result.Snapshot!.Modules;
        var trade = items.Single(item => item.SubsystemCode == CompanyModuleSubsystems.TradeImport);
        var finance = items.Single(item => item.SubsystemCode == CompanyModuleSubsystems.Finance);

        // The hint follows what the runtime gates allow (menus usable in Development) while the
        // reported license entitlement stays truthful (false — no license was installed).
        Assert.True(trade.IsEffectivelyEnabled);
        Assert.False(trade.IsLicenseEntitled);
        Assert.False(trade.IsActivatedInCompany);

        Assert.False(finance.IsEffectivelyEnabled);
        Assert.False(finance.IsLicenseEntitled);
    }

    // --- 5. LicenseRuntimeGateMiddleware (installation-level gate) -----------------------------------

    [Fact]
    public async Task RuntimeGateWithBypassPassesTradePathsWhileLicenseIsMissing()
    {
        var (context, _) = await InvokeGateAsync(
            gateEnabled: true,
            state: LicenseRuntimeState.Unlicensed,
            bypass: Development(activateTrade: true),
            method: "GET",
            path: "/api/v1/trade/parties");

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task RuntimeGateWithBypassStillDeniesOtherPathsWhileLicenseIsMissing()
    {
        var context = (await InvokeGateAsync(
            gateEnabled: true,
            state: LicenseRuntimeState.Unlicensed,
            bypass: Development(activateTrade: true),
            method: "GET",
            path: "/api/v1/me/permissions")).Context;

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        var body = await ReadBodyAsync(context);
        Assert.Contains("license_required", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RuntimeGateWithoutBypassDeniesTradePathsWhileLicenseIsMissing()
    {
        var context = (await InvokeGateAsync(
            gateEnabled: true,
            state: LicenseRuntimeState.Unlicensed,
            bypass: Development(activateTrade: false),
            method: "GET",
            path: "/api/v1/trade/parties")).Context;

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
    }

    [Fact]
    public async Task RuntimeGateBypassNeverAppliesOutsideDevelopment()
    {
        // Even with the flag configured, a non-Development host keeps the gate behaviour: the
        // resolved bypass state is inert there (fail-closed defence in depth).
        var context = (await InvokeGateAsync(
            gateEnabled: true,
            state: LicenseRuntimeState.Unlicensed,
            bypass: NonDevelopment(),
            method: "GET",
            path: "/api/v1/trade/parties")).Context;

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
    }

    [Fact]
    public async Task RuntimeGateWithBypassPassesTradeWritesWhileRestricted()
    {
        var (context, nextCalls) = await InvokeGateAsync(
            gateEnabled: true,
            state: LicenseRuntimeState.Restricted,
            bypass: Development(activateTrade: true),
            method: "POST",
            path: "/api/v1/trade/parties");

        // The module-level gate re-checks the write intent server-side; the installation gate
        // itself must not stand between Development testing and the Trade module.
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Single(nextCalls);
    }

    // --- helpers --------------------------------------------------------------------------------------

    private static IHostEnvironment Env(string name) => new StubHostEnvironment { EnvironmentName = name };

    private static DevelopmentLicenseBypass Development(bool activateTrade)
    {
        var options = new DevelopmentLicenseBypassOptions { EnableTrade = activateTrade };
        return new DevelopmentLicenseBypass(Env(Environments.Development), Options.Create(options));
    }

    private static DevelopmentLicenseBypass NonDevelopment()
    {
        // Construction with EnableTrade=true outside Development throws; this helper models the
        // only state a running non-Development host could ever observe: the flag configured but
        // resolved inert (the environment check wins over the configuration).
        return new DevelopmentLicenseBypass(Env("Production"), Options.Create(new DevelopmentLicenseBypassOptions()));
    }

    private static async Task<(HttpContext Context, List<HttpContext> NextCalls)> InvokeGateAsync(
        bool gateEnabled,
        LicenseRuntimeState state,
        DevelopmentLicenseBypass? bypass,
        string method,
        string path)
    {
        var nextCalls = new List<HttpContext>();
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();

        var services = new ServiceCollection();
        services.AddSingleton<ILicenseRuntimeStateService>(
            new FixedStateService(new LicenseRuntimeStateSnapshot(
                state, LicenseDeploymentModes.Dedicated, null, "license_missing", null, DateTimeOffset.UtcNow)));
        services.AddSingleton(Options.Create(new LicenseRuntimeGateOptions { Enabled = gateEnabled }));
        if (bypass is not null)
        {
            services.AddSingleton(bypass);
        }

        services.AddSingleton<Microsoft.Extensions.Logging.ILogger<LicenseRuntimeGateMiddleware>>(
            NullLogger<LicenseRuntimeGateMiddleware>.Instance);
        context.RequestServices = services.BuildServiceProvider();

        var middleware = new LicenseRuntimeGateMiddleware(_ =>
        {
            nextCalls.Add(_);
            return Task.CompletedTask;
        });
        await middleware.InvokeAsync(context);
        return (context, nextCalls);
    }

    private static async Task<string> ReadBodyAsync(HttpContext context)
    {
        context.Response.Body.Position = 0;
        return await new StreamReader(context.Response.Body).ReadToEndAsync();
    }

    private sealed class FixedStateService(LicenseRuntimeStateSnapshot snapshot) : ILicenseRuntimeStateService
    {
        public Task<LicenseRuntimeStateSnapshot> ResolveAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(snapshot);
    }

    private sealed class StubHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Template.Tests";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class StubLicenseEvaluator : ICustomerLicenseRuntimeEvaluator
    {
        public CustomerLicenseRuntimeResult Result { get; set; } =
            CustomerLicenseRuntimeResult.Rejected("license_missing");

        public Task<CustomerLicenseRuntimeResult> EvaluateCurrentAsync(
            string localInstallationId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result);
    }

    /// <summary>Fresh in-memory database with one tenant, one company and one member user.</summary>
    private sealed class ModuleFixture : IAsyncDisposable
    {
        private readonly Data.DatabaseContext database;
        private readonly ServiceProvider services;
        private readonly StubLicenseEvaluator evaluator = new();
        private readonly Company company;
        private readonly User user;
        private readonly CompanyRole role;

        public ModuleFixture(
            bool bypassActive,
            string bypassEnvironment = "Development",
            bool? bypassEnableTrade = null)
        {
            database = new Data.DatabaseContext(
                new DbContextOptionsBuilder<Data.DatabaseContext>()
                    .UseInMemoryDatabase("DevBypassTests_" + Guid.NewGuid().ToString("N"))
                    .Options);

            var tenant = new Tenant
            {
                Name = "Tenant Dev Bypass",
                CustomerReference = "cust-dev-bypass",
                CanonicalHost = "dev-bypass.example.test",
                IsActive = true,
            };
            database.Tenants.Add(tenant);
            company = new Company { Name = "شرکت توسعه", TenantId = tenant.Id, IsActive = true };
            database.Companies.Add(company);
            database.CompanySetupRecords.Add(new CompanySetupRecord
            {
                CompanyId = company.Id,
                CompanyReference = "comp-ref-dev-bypass",
                InstallationId = InstallationId,
                CreatedAtUtc = DateTime.UtcNow,
            });
            role = new CompanyRole
            {
                CompanyId = company.Id,
                TenantId = tenant.Id,
                Code = "TRADE-TEST",
                Name = "TRADE-TEST",
                IsActive = true,
            };
            database.CompanyRoles.Add(role);
            user = new User($"dev-bypass-{Guid.NewGuid():N}@example.test")
            {
                Username = "dev-bypass-user",
                TenantId = tenant.Id,
                IsActive = true,
                Password = new Infrastructure.Security.PasswordHashService().Hash(Guid.NewGuid().ToString("N")),
            };
            database.Users.Add(user);
            database.UserCompanyMemberships.Add(new UserCompanyMembership
            {
                UserId = user.Id,
                CompanyId = company.Id,
                TenantId = tenant.Id,
                Role = role,
                RoleId = role.Id,
                IsActive = true,
            });

            TenantId = tenant.Id;
            CompanyId = company.Id;
            UserId = user.Id;

            var bypass = new DevelopmentLicenseBypass(
                new StubHostEnvironment { EnvironmentName = bypassEnvironment },
                Options.Create(new DevelopmentLicenseBypassOptions
                {
                    EnableTrade = bypassEnableTrade ?? bypassActive,
                }));

            ModuleActivation = new CompanyModuleActivationService(
                database,
                evaluator,
                Options.Create(new CustomerProvisioningSettings { InstallationId = InstallationId }),
                TimeProvider.System,
                NullLogger<CompanyModuleActivationService>.Instance,
                Options.Create(new LicenseRuntimeGateOptions()),
                bypass);

            var sc = new ServiceCollection();
            sc.AddLogging();
            sc.AddOptions();
            sc.AddSingleton<IHostEnvironment>(new StubHostEnvironment { EnvironmentName = bypassEnvironment });
            sc.AddSingleton(database);
            sc.AddSingleton(ModuleActivation);
            sc.AddSingleton(new CompanyAccessService(database));
            sc.AddSingleton(new TrustedTenantResolver(database, Options.Create(new TenantResolutionSettings())));
            sc.AddSingleton<CompanyModuleServiceGuard>();
            services = sc.BuildServiceProvider();
        }

        public Guid TenantId { get; }

        public Guid CompanyId { get; }

        public Guid UserId { get; }

        public Data.DatabaseContext Database => database;

        public CompanyModuleActivationService ModuleActivation { get; }

        public CompanyModuleServiceGuard CreateGuard() => services.GetRequiredService<CompanyModuleServiceGuard>();

        public async Task SaveAsync() => await database.SaveChangesAsync(TestContext.Current.CancellationToken);

        public Guid AddOtherTenantCompany()
        {
            var otherTenant = new Tenant
            {
                Name = "Tenant Other",
                CustomerReference = "cust-other",
                CanonicalHost = "other.example.test",
                IsActive = true,
            };
            database.Tenants.Add(otherTenant);
            var otherCompany = new Company { Name = "شرکت دیگر", TenantId = otherTenant.Id, IsActive = true };
            database.Companies.Add(otherCompany);
            return otherCompany.Id;
        }

        public void EnableModuleActivation(string subsystemCode)
        {
            var now = DateTime.UtcNow;
            database.CompanyModuleActivations.Add(new CompanyModuleActivation
            {
                CompanyId = company.Id,
                TenantId = company.TenantId,
                SubsystemCode = subsystemCode,
                IsEnabled = true,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
            });
        }

        public void AddMembershipPermission(Guid userId, string permissionCode)
        {
            var definition = database.PermissionDefinitions.SingleOrDefault(item => item.Code == permissionCode);
            if (definition is null)
            {
                definition = new PermissionDefinition { Code = permissionCode, Name = permissionCode };
                database.PermissionDefinitions.Add(definition);
            }

            database.CompanyRolePermissions.Add(new CompanyRolePermission
            {
                RoleId = role.Id,
                PermissionId = definition.Id,
            });
        }

        public void SetValidLicenseForCompany(string[] subsystems)
        {
            evaluator.Result = CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, Payload(subsystems));
        }

        public void SetExpiredLicenseForCompany(string[] subsystems)
        {
            evaluator.Result = CustomerLicenseRuntimeResult.Usable(LicenseStatus.Restricted, Payload(subsystems));
        }

        public void SetInvalidLicense(string errorCode)
        {
            evaluator.Result = CustomerLicenseRuntimeResult.Rejected(errorCode);
        }

        private LicensePayload Payload(string[] subsystems) => new(
            LicensePayload.CurrentFormatVersion,
            "lic-dev-bypass-01",
            InstallationId,
            "FARANOU",
            LicensePayload.KindPerpetual,
            DateTimeOffset.UtcNow,
            null,
            null,
            0,
            1,
            LicenseLimits.Empty)
        {
            CompanyEntitlements =
            [
                new CompanyLicenseEntitlement("comp-ref-dev-bypass", subsystems, 10, []),
            ],
        };

        public async ValueTask DisposeAsync()
        {
            await database.DisposeAsync();
            await services.DisposeAsync();
        }
    }
}
