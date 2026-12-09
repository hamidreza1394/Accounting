using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain;
using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Licensing.Contracts;
using Infrastructure.Access;
using Infrastructure.Licensing;
using Microsoft.AspNetCore.Hosting;
using Infrastructure.Provisioning;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// Real host with the production gate. Production maps no finance/sales endpoint yet, so probe endpoints that use the
/// real <c>RequireCompanyModule</c> convention are mapped only in this test host; the policy under test
/// (<see cref="ModuleAccessPolicy"/> -> <see cref="CompanyModuleActivationService"/>) is never replaced. Only the
/// signed-license envelope evaluator is controllable (as in <c>TradeLicensedRuntimeHttpTests</c>).
/// </summary>
public sealed class ModuleProbeApplicationFactory : FaranouApplicationFactory
{
    public const string InstallationId = "install-module-enforcement-01";
    public const string FinanceView = "finance.invoice.view";
    public const string SalesView = "sales.order.view";

    public ProbeLicenseEvaluator License { get; } = new();

    public VetoScopeResolver Scope { get; } = new();

    protected override IDictionary<string, string?> Settings =>
        new Dictionary<string, string?>(TradeHttp.WithDeploymentTenant(base.Settings))
        {
            [$"{CustomerProvisioningSettings.SectionName}:InstallationId"] = InstallationId,
        };

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.RemoveAll<ICustomerLicenseRuntimeEvaluator>();
        services.AddSingleton<ICustomerLicenseRuntimeEvaluator>(License);
        services.AddSingleton<IModuleScopeResolver>(Scope);
        services.AddTransient<IStartupFilter, ProbeStartupFilter>();
    }

    public sealed class ProbeLicenseEvaluator : ICustomerLicenseRuntimeEvaluator
    {
        public CustomerLicenseRuntimeResult Result { get; set; } = CustomerLicenseRuntimeResult.Rejected("license_missing");

        public Exception? Failure { get; set; }

        public Task<CustomerLicenseRuntimeResult> EvaluateCurrentAsync(string localInstallationId, CancellationToken cancellationToken = default) =>
            Failure is null ? Task.FromResult(Result) : throw Failure;
    }

    /// <summary>Test stand-in for a future subject-scope resolver; it only vetoes, like the real extension point.</summary>
    public sealed class VetoScopeResolver : IModuleScopeResolver
    {
        public string? DenyCode { get; set; }

        public Task<ModuleScopeResolution> ResolveAsync(ModuleAccessRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(DenyCode is null ? ModuleScopeResolution.CompanyScope : ModuleScopeResolution.Deny(DenyCode));
    }

    private sealed class ProbeStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseEndpoints(endpoints =>
            {
                endpoints.MapGet("/api/v1/finance/_probe", () => TypedResults.Ok(new { ok = true }))
                    .RequireAuthorization()
                    .RequireCompanyModule(CompanyModuleSubsystems.Finance, FinanceView, CompanyModuleAccessIntent.Read);
                endpoints.MapGet("/api/v1/sales/_probe", () => TypedResults.Ok(new { ok = true }))
                    .RequireAuthorization()
                    .RequireCompanyModule(CompanyModuleSubsystems.Sales, SalesView, CompanyModuleAccessIntent.Read);
                // Forgotten annotation under a module prefix: the registry-driven middleware must deny it.
                endpoints.MapGet("/api/v1/inventory/_probe/unannotated", () => TypedResults.Ok(new { ok = true }))
                    .RequireAuthorization();
            });
        };
    }
}

[Collection(TradeHttp.CollectionName)]
public sealed class ModuleEnforcementHttpTests : IClassFixture<ModuleProbeApplicationFactory>
{
    private const string Finance = "/api/v1/finance/_probe";
    private const string Sales = "/api/v1/sales/_probe";

    private readonly ModuleProbeApplicationFactory factory;

    public ModuleEnforcementHttpTests(ModuleProbeApplicationFactory factory) => this.factory = factory;

    private sealed record Setup(SeededUser User, SeededCompany Company, Guid PeriodId, string Reference);

    private async Task<Setup> SeedAsync()
    {
        var (user, company, period) = await TradeHttp.SeedAsync(
            factory, FiscalPeriodStatus.Open, ModuleProbeApplicationFactory.FinanceView, ModuleProbeApplicationFactory.SalesView,
            TradePermissionCodes.FormView("party"));
        return new Setup(user, company, period, await BindAsync(company));
    }

    private async Task<string> BindAsync(SeededCompany company)
    {
        var reference = $"mod-ref-{company.Id:N}";
        await factory.WithDatabaseAsync(async db =>
        {
            db.CompanySetupRecords.Add(new CompanySetupRecord
            {
                CompanyId = company.Id,
                CompanyReference = reference,
                InstallationId = ModuleProbeApplicationFactory.InstallationId,
                CreatedAtUtc = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        });
        return reference;
    }

    private Task ActivateAsync(SeededCompany company, params string[] modules) =>
        factory.WithDatabaseAsync(async db =>
        {
            var now = DateTime.UtcNow;
            foreach (var module in modules)
            {
                db.CompanyModuleActivations.Add(new CompanyModuleActivation
                {
                    CompanyId = company.Id,
                    TenantId = TradeHttp.DeploymentTenantId,
                    SubsystemCode = module,
                    IsEnabled = true,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                });
            }

            await db.SaveChangesAsync();
        });

    private static LicenseModuleTerm Dedicated(string code, DateTimeOffset? supportUntil) =>
        new(code) { SupportUntil = supportUntil is { } s ? LicenseOptionalDate.At(s) : LicenseOptionalDate.Null, UpdatesUntil = LicenseOptionalDate.Null };

    private static LicenseModuleTerm Cloud(string code, DateTimeOffset accessUntil) =>
        new(code) { AccessUntil = LicenseOptionalDate.At(accessUntil) };

    /// <summary>v3 payload: each (company reference -> allocated modules) belongs to one Subject owning all of them.</summary>
    private static CustomerLicenseRuntimeResult V3(string deploymentModel, IReadOnlyList<LicenseModuleTerm> terms, params (string Reference, string[] Modules)[] companies) =>
        CustomerLicenseRuntimeResult.Usable(
            LicenseStatus.Valid,
            new LicensePayload(
                LicensePayload.SubjectEntitlementFormatVersion,
                "lic-module-enforcement-0001",
                ModuleProbeApplicationFactory.InstallationId,
                "FARANOU",
                LicensePayload.KindPerpetual,
                DateTimeOffset.UtcNow,
                null,
                null,
                0,
                1,
                LicenseLimits.Empty)
            {
                DeploymentModel = deploymentModel,
                CompanyEntitlements = companies
                    .Select(c => new CompanyLicenseEntitlement(c.Reference, c.Modules, 10, []) { SubjectReference = "subj-1" })
                    .ToArray(),
                Subjects =
                [
                    new LicenseSubjectEntitlement("subj-1", LicenseSubjectKinds.Legal, terms.Select(t => t.Code!).ToArray(), terms.ToArray(), []),
                ],
            });

    private async Task<HttpClient> SignInAsync(Setup setup)
    {
        var client = TradeHttp.Create(factory, out _);
        await Browser.SignInAsync(client, setup.User);
        await TradeHttp.SelectContextAsync(client, setup.Company.Id, setup.PeriodId);
        return client;
    }

    private static async Task AssertDeniedAsync(
        HttpClient client, string path, string detail = "module_unavailable", HttpStatusCode status = HttpStatusCode.Forbidden)
    {
        var response = await client.GetAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(detail, await TradeHttp.DetailAsync(response));
    }

    private static async Task AssertAllowedAsync(HttpClient client, string path) =>
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path, TestContext.Current.CancellationToken)).StatusCode);

    private static string[] FinanceAndSales => [CompanyModuleSubsystems.Finance, CompanyModuleSubsystems.Sales];

    [Fact]
    public async Task EntitledAndActivated_IsAllowed_ButEntitledNotActivated_IsDenied()
    {
        var setup = await SeedAsync();
        factory.License.Result = V3(LicenseDeploymentModels.Dedicated,
            [Dedicated(CompanyModuleSubsystems.Finance, null), Dedicated(CompanyModuleSubsystems.Sales, null)],
            (setup.Reference, FinanceAndSales));
        await ActivateAsync(setup.Company, CompanyModuleSubsystems.Finance);

        using var client = await SignInAsync(setup);
        await AssertAllowedAsync(client, Finance);
        await AssertDeniedAsync(client, Sales);
    }

    [Fact]
    public async Task ActivatedButNotEntitled_IsDenied()
    {
        var setup = await SeedAsync();
        factory.License.Result = V3(LicenseDeploymentModels.Dedicated,
            [Dedicated(CompanyModuleSubsystems.Sales, null)],
            (setup.Reference, [CompanyModuleSubsystems.Sales]));
        await ActivateAsync(setup.Company, CompanyModuleSubsystems.Finance, CompanyModuleSubsystems.Sales);

        using var client = await SignInAsync(setup);
        await AssertDeniedAsync(client, Finance);
        await AssertAllowedAsync(client, Sales);
    }

    [Fact]
    public async Task Cloud_ExpiredModuleDeniesOnlyThatModule()
    {
        var setup = await SeedAsync();
        factory.License.Result = V3(LicenseDeploymentModels.Cloud,
            [Cloud(CompanyModuleSubsystems.Finance, DateTimeOffset.UtcNow.AddDays(-1)), Cloud(CompanyModuleSubsystems.Sales, DateTimeOffset.UtcNow.AddDays(30))],
            (setup.Reference, FinanceAndSales));
        await ActivateAsync(setup.Company, CompanyModuleSubsystems.Finance, CompanyModuleSubsystems.Sales);

        using var client = await SignInAsync(setup);
        await AssertDeniedAsync(client, Finance);
        await AssertAllowedAsync(client, Sales);
    }

    [Fact]
    public async Task Dedicated_ExpiredSupportNeverBlocksAccess()
    {
        var setup = await SeedAsync();
        factory.License.Result = V3(LicenseDeploymentModels.Dedicated,
            [Dedicated(CompanyModuleSubsystems.Finance, DateTimeOffset.UtcNow.AddDays(-400)), Dedicated(CompanyModuleSubsystems.Sales, null)],
            (setup.Reference, FinanceAndSales));
        await ActivateAsync(setup.Company, CompanyModuleSubsystems.Finance, CompanyModuleSubsystems.Sales);

        using var client = await SignInAsync(setup);
        await AssertAllowedAsync(client, Finance);
        await AssertAllowedAsync(client, Sales);
    }

    [Fact]
    public async Task ModuleStateOfAnotherCompanyDoesNotLeak()
    {
        var a = await SeedAsync();
        var (companyB, periodB) = await TradeHttp.SeedCompanyForUserAsync(
            factory, a.User, FiscalPeriodStatus.Open, ModuleProbeApplicationFactory.FinanceView, ModuleProbeApplicationFactory.SalesView);
        var refB = await BindAsync(companyB);
        factory.License.Result = V3(LicenseDeploymentModels.Dedicated,
            [Dedicated(CompanyModuleSubsystems.Finance, null)],
            (a.Reference, [CompanyModuleSubsystems.Finance]),
            (refB, [CompanyModuleSubsystems.Finance]));
        await ActivateAsync(a.Company, CompanyModuleSubsystems.Finance); // B is entitled but never activated

        using var client = await SignInAsync(a);
        await AssertAllowedAsync(client, Finance);

        await TradeHttp.SelectContextAsync(client, companyB.Id, periodB);
        await AssertDeniedAsync(client, Finance);

        await TradeHttp.SelectContextAsync(client, a.Company.Id, a.PeriodId);
        await AssertAllowedAsync(client, Finance);
    }

    [Fact]
    public async Task EvaluationFailureDeniesFailClosed()
    {
        var setup = await SeedAsync();
        factory.License.Result = V3(LicenseDeploymentModels.Dedicated,
            [Dedicated(CompanyModuleSubsystems.Finance, null)], (setup.Reference, [CompanyModuleSubsystems.Finance]));
        await ActivateAsync(setup.Company, CompanyModuleSubsystems.Finance);

        using var client = await SignInAsync(setup);
        await AssertAllowedAsync(client, Finance);

        factory.License.Failure = new InvalidOperationException("simulated evaluator failure");
        try
        {
            // Not a business denial: 503 with its own code, and still never allowed.
            await AssertDeniedAsync(client, Finance, "module_evaluation_failed", HttpStatusCode.ServiceUnavailable);
        }
        finally
        {
            factory.License.Failure = null;
        }
    }

    [Fact]
    public async Task TradeKeepsItsBehaviourAndUsesTheSameDecision()
    {
        const string parties = "/api/v1/trade/parties";
        var setup = await SeedAsync();
        factory.License.Result = V3(LicenseDeploymentModels.Dedicated,
            [Dedicated(CompanyModuleSubsystems.TradeImport, null)], (setup.Reference, [CompanyModuleSubsystems.TradeImport]));

        using var client = await SignInAsync(setup);

        // Entitled but not activated: unchanged Trade code and status.
        await AssertDeniedAsync(client, parties, "trade_module_unavailable");

        await ActivateAsync(setup.Company, CompanyModuleSubsystems.TradeImport);
        var capabilities = await client.GetFromJsonAsync<JsonElement>("/api/v1/trade/capabilities", TestContext.Current.CancellationToken);
        Assert.True(capabilities.GetProperty("available").GetBoolean());

        // Scope veto reaches Trade through the same ModuleAccessPolicy (still the Trade 403 code).
        factory.Scope.DenyCode = "scope_denied";
        try
        {
            await AssertDeniedAsync(client, parties, "trade_module_unavailable");
        }
        finally
        {
            factory.Scope.DenyCode = null;
        }

        // Evaluation failure: 503 on every Trade path (list and capabilities), consistent with the generic gate.
        factory.License.Failure = new InvalidOperationException("simulated evaluator failure");
        try
        {
            await AssertDeniedAsync(client, parties, "module_evaluation_failed", HttpStatusCode.ServiceUnavailable);
            await AssertDeniedAsync(client, "/api/v1/trade/capabilities", "module_evaluation_failed", HttpStatusCode.ServiceUnavailable);
        }
        finally
        {
            factory.License.Failure = null;
        }
    }

    [Fact]
    public async Task ScopeResolverVetoDeniesAnEntitledActivatedModuleButNeverGrants()
    {
        var setup = await SeedAsync();
        factory.License.Result = V3(LicenseDeploymentModels.Dedicated,
            [Dedicated(CompanyModuleSubsystems.Finance, null)], (setup.Reference, [CompanyModuleSubsystems.Finance]));
        await ActivateAsync(setup.Company, CompanyModuleSubsystems.Finance);

        using var client = await SignInAsync(setup);
        factory.Scope.DenyCode = "scope_denied";
        try
        {
            await AssertDeniedAsync(client, Finance);
        }
        finally
        {
            factory.Scope.DenyCode = null;
        }

        await AssertAllowedAsync(client, Finance);

        // Sales is not activated: a resolver that does not veto must not grant it.
        await AssertDeniedAsync(client, Sales);
    }

    [Theory]
    [InlineData("/API/V1/FINANCE/_probe")]
    [InlineData("/api/v1/finance/_probe/")]
    [InlineData("/Api/V1/Finance/_Probe")]
    public async Task PathVariants_AreGatedExactlyLikeTheCanonicalPath(string path)
    {
        var allowed = await SeedAsync();
        factory.License.Result = V3(LicenseDeploymentModels.Dedicated,
            [Dedicated(CompanyModuleSubsystems.Finance, null)], (allowed.Reference, [CompanyModuleSubsystems.Finance]));
        await ActivateAsync(allowed.Company, CompanyModuleSubsystems.Finance);
        using (var client = await SignInAsync(allowed))
        {
            await AssertAllowedAsync(client, path);
        }

        var denied = await SeedAsync(); // bound but neither entitled nor activated
        factory.License.Result = V3(LicenseDeploymentModels.Dedicated,
            [Dedicated(CompanyModuleSubsystems.Finance, null)],
            (allowed.Reference, [CompanyModuleSubsystems.Finance]));
        using (var client = await SignInAsync(denied))
        {
            await AssertDeniedAsync(client, path);
        }
    }

    [Theory]
    [InlineData("/api/v1/inventory/_probe/unannotated")]
    [InlineData("/API/V1/INVENTORY/_PROBE/UNANNOTATED")]
    [InlineData("/api/v1/inventory/_probe/unannotated/")]
    [InlineData("/api/v1/%69nventory/_probe/unannotated")]
    [InlineData("//api/v1/inventory/_probe/unannotated")]
    [InlineData("/api/v1//inventory/_probe/unannotated")]
    public async Task UngatedRouteUnderModulePrefix_IsNeverReachableThroughAnyPathVariant(string path)
    {
        var setup = await SeedAsync();
        factory.License.Result = V3(LicenseDeploymentModels.Dedicated,
            [Dedicated(CompanyModuleSubsystems.Inventory, null)], (setup.Reference, [CompanyModuleSubsystems.Inventory]));
        await ActivateAsync(setup.Company, CompanyModuleSubsystems.Inventory);

        using var client = await SignInAsync(setup);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("https://localhost" + path));
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // Either the registry denies it or routing does not match it at all; it is never served.
        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task EndpointUnderModulePrefixWithoutGateIsDeniedByRegistry()
    {
        var setup = await SeedAsync();
        factory.License.Result = V3(LicenseDeploymentModels.Dedicated,
            [Dedicated(CompanyModuleSubsystems.Inventory, null)], (setup.Reference, [CompanyModuleSubsystems.Inventory]));
        await ActivateAsync(setup.Company, CompanyModuleSubsystems.Inventory);

        using var client = await SignInAsync(setup);
        await AssertDeniedAsync(client, "/api/v1/inventory/_probe/unannotated", "module_policy_missing");
    }
}
