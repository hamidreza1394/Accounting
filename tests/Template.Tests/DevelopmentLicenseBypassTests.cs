using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Access;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Service-level tests of the temporary, Development-only commercial-license bypass of the Trade
/// module (DevelopmentLicenseBypass:EnableTrade). Proves: fail-closed startup validation, the
/// environment guard, that only TRADE_IMPORT is covered (other subsystems and the admin activation
/// mutations stay license-bounded), and that company/tenant ownership and module-code validation
/// stay enforced while the bypass is active.
/// </summary>
public sealed class DevelopmentLicenseBypassTests
{
    private const string InstallationId = "install-dev-bypass-01";

    // ─────────────────────────── Startup validation (scenario 3) ───────────────────────────

    [Fact]
    public void Validator_AcceptsFlagOnlyInDevelopment()
    {
        var options = new DevelopmentLicenseBypassOptions { EnableTrade = true };

        Assert.True(new DevelopmentLicenseBypassOptionsValidator(Env("Development"))
            .Validate(null, options).Succeeded);
        // Flag off is always acceptable, in every environment.
        Assert.True(new DevelopmentLicenseBypassOptionsValidator(Env("Production"))
            .Validate(null, new DevelopmentLicenseBypassOptions { EnableTrade = false }).Succeeded);
        Assert.True(new DevelopmentLicenseBypassOptionsValidator(Env("Testing"))
            .Validate(null, new DevelopmentLicenseBypassOptions()).Succeeded);

        var failure = new DevelopmentLicenseBypassOptionsValidator(Env("Production"))
            .Validate(null, options);
        Assert.False(failure.Succeeded);
        Assert.Contains("Development", failure.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Development", true, true)]
    [InlineData("Development", false, false)]
    [InlineData("Production", true, false)]
    [InlineData("Production", false, false)]
    [InlineData("Testing", true, false)]
    [InlineData("Staging", true, false)]
    public void RuntimeGuard_IsActiveOnlyInDevelopmentWithFlag(string environmentName, bool flag, bool expected)
    {
        var guard = new DevelopmentLicenseBypass(
            Env(environmentName),
            Options.Create(new DevelopmentLicenseBypassOptions { EnableTrade = flag }));

        Assert.Equal(expected, guard.IsTradeBypassActive);
    }

    [Fact]
    public void TradeModulePath_MatchesOnlyTheTradeApiSubtree()
    {
        Assert.True(LicenseRuntimeGateMiddleware.IsTradeModulePath("/api/v1/trade/capabilities"));
        Assert.True(LicenseRuntimeGateMiddleware.IsTradeModulePath("/api/v1/trade/parties"));
        Assert.True(LicenseRuntimeGateMiddleware.IsTradeModulePath("/API/V1/TRADE/parties"));
        Assert.False(LicenseRuntimeGateMiddleware.IsTradeModulePath("/api/v1/me/permissions"));
        Assert.False(LicenseRuntimeGateMiddleware.IsTradeModulePath("/api/v1/admin/companies/x/modules"));
        Assert.False(LicenseRuntimeGateMiddleware.IsTradeModulePath("/api/v1/trading"));
    }

    // ───────────────────── Module decision core with the bypass (scenarios 1, 2, 6, 7, 8) ─────────────────────

    [Fact]
    public async Task DevelopmentBypass_AllowsTradeWithoutLicenseOrActivation_ButKeepsOwnershipAndCodeChecks()
    {
        var db = CreateDatabase();
        var (company, foreignTenantCompany) = await SeedAsync(db);

        var service = CreateService(db, evaluator: new StubLicenseEvaluator(), bypass: DevBypass("Development", flag: true));

        // 1. No license, no activation row: TRADE_IMPORT is allowed in Development.
        var trade = await service.EvaluateModuleAccessAsync(
            company.Id, CompanyModuleSubsystems.TradeImport, isWriteIntent: true, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(trade.Allowed);
        Assert.Null(trade.DenyCode);

        // 2. Ownership is NOT bypassed: a company/tenant mismatch is still denied.
        var crossTenant = await service.EvaluateModuleAccessAsync(
            company.Id, CompanyModuleSubsystems.TradeImport, isWriteIntent: false,
            requiredTenantId: Guid.NewGuid(), TestContext.Current.CancellationToken);
        Assert.False(crossTenant.Allowed);
        Assert.Equal("company_not_found", crossTenant.DenyCode);

        var inactiveCompany = await service.EvaluateModuleAccessAsync(
            Guid.NewGuid(), CompanyModuleSubsystems.TradeImport, isWriteIntent: false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(inactiveCompany.Allowed);
        Assert.Equal("company_not_found", inactiveCompany.DenyCode);

        // 3. Module-code validation is NOT bypassed.
        var invalidCode = await service.EvaluateModuleAccessAsync(
            company.Id, "not-a-subsystem", isWriteIntent: false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(invalidCode.Allowed);
        Assert.Equal("module_code_invalid", invalidCode.DenyCode);

        // 4. Other subsystems are NOT bypassed (scenario 8): finance still needs a real license.
        var finance = await service.EvaluateModuleAccessAsync(
            company.Id, CompanyModuleSubsystems.Finance, isWriteIntent: false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(finance.Allowed);
        Assert.Equal("license_missing", finance.DenyCode);

        // 5. Foreign company of the test fixture stays untouched.
        var foreignFinance = await service.EvaluateModuleAccessAsync(
            foreignTenantCompany.Id, CompanyModuleSubsystems.Finance, isWriteIntent: false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(foreignFinance.Allowed);
    }

    [Fact]
    public async Task DevelopmentBypass_ProjectsTradeAsEffectivelyEnabledInSnapshot_WhileOtherModulesStayHonest()
    {
        var db = CreateDatabase();
        var (company, _) = await SeedAsync(db);

        var service = CreateService(db, evaluator: new StubLicenseEvaluator(), bypass: DevBypass("Development", flag: true));

        var query = await service.GetCompanyModulesAsync(company.Id, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(CompanyModuleQueryStatus.Succeeded, query.Status);
        var snapshot = query.Snapshot!;
        // The installation really has no license: the snapshot keeps saying so.
        Assert.False(snapshot.LicenseUsable);

        var trade = snapshot.Modules.Single(item => item.SubsystemCode == CompanyModuleSubsystems.TradeImport);
        Assert.True(trade.IsLicenseEntitled);
        Assert.True(trade.IsEffectivelyEnabled);
        Assert.Null(trade.LicenseDenyCode);
        // Real persisted activation state stays honest (no activation row exists).
        Assert.False(trade.IsActivatedInCompany);
        Assert.Equal(DevelopmentLicenseBypass.SourceMarker, trade.Source);

        var finance = snapshot.Modules.Single(item => item.SubsystemCode == CompanyModuleSubsystems.Finance);
        Assert.False(finance.IsLicenseEntitled);
        Assert.False(finance.IsEffectivelyEnabled);
        Assert.NotEqual(DevelopmentLicenseBypass.SourceMarker, finance.Source);
    }

    [Fact]
    public async Task DevelopmentBypass_NeverBypassesActivationMutations_NoFakeLicenseDataIsCreated()
    {
        var db = CreateDatabase();
        var (company, _) = await SeedAsync(db);
        var service = CreateService(db, evaluator: new StubLicenseEvaluator(), bypass: DevBypass("Development", flag: true));

        var mutation = await service.SetModuleActivationAsync(
            new SetCompanyModuleActivationCommand(
                company.Id, null, CompanyModuleSubsystems.TradeImport, IsEnabled: true,
                RowVersionBase64: null, ChangeReason: "توسعهٔ ماژول بازرگانی", ActorUserId: Guid.NewGuid(),
                ActorIsInstallationAdministrator: false, IpAddress: null),
            TestContext.Current.CancellationToken);

        Assert.Equal(CompanyModuleMutationStatus.DeniedByLicenseCeiling, mutation.Status);
        Assert.Equal("license_missing", mutation.ErrorCode);
        Assert.False(await db.CompanyModuleActivations.AnyAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WithoutBypass_CommercialControlStaysFullyEnforced_InDevelopmentToo()
    {
        var db = CreateDatabase();
        var (company, _) = await SeedAsync(db);

        // No bypass service registered at all.
        var service = CreateService(db, evaluator: new StubLicenseEvaluator(), bypass: null);
        var trade = await service.EvaluateModuleAccessAsync(
            company.Id, CompanyModuleSubsystems.TradeImport, isWriteIntent: false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(trade.Allowed);
        Assert.Equal("license_missing", trade.DenyCode);

        // A bypass service that is inert (Development flag off, or a non-Development environment) changes nothing.
        foreach (var inactive in new[]
                 {
                     DevBypass("Development", flag: false),
                     DevBypass("Production", flag: true),
                 })
        {
            var inertService = CreateService(db, evaluator: new StubLicenseEvaluator(), bypass: inactive);
            var inertDecision = await inertService.EvaluateModuleAccessAsync(
                company.Id, CompanyModuleSubsystems.TradeImport, isWriteIntent: true, cancellationToken: TestContext.Current.CancellationToken);
            Assert.False(inertDecision.Allowed);
            Assert.Equal("license_missing", inertDecision.DenyCode);
        }
    }

    [Fact]
    public async Task NonDevelopment_LicenseAndActivationPathIsUnchanged()
    {
        var db = CreateDatabase();
        var (company, _) = await SeedAsync(db);
        db.CompanyModuleActivations.Add(new CompanyModuleActivation
        {
            CompanyId = company.Id,
            TenantId = null,
            SubsystemCode = CompanyModuleSubsystems.TradeImport,
            IsEnabled = true,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var evaluator = new StubLicenseEvaluator
        {
            Result = CustomerLicenseRuntimeResult.Usable(
                LicenseStatus.Valid,
                BuildV2Payload(new CompanyLicenseEntitlement("comp-ref-a", [LicenseSubsystemCodes.TradeImport], 10, []))),
        };

        // 1. Valid license + allowed activation: allowed — with or without a (potentially misconfigured) bypass flag.
        var licensed = CreateService(db, evaluator, bypass: null);
        Assert.True((await licensed.EvaluateModuleAccessAsync(
            company.Id, CompanyModuleSubsystems.TradeImport, isWriteIntent: false, cancellationToken: TestContext.Current.CancellationToken)).Allowed);

        // 2. Expired/invalid license: blocked per the Licensing policy (scenario 5) — the bypass flag is irrelevant.
        evaluator.Result = CustomerLicenseRuntimeResult.Rejected("license_expired");
        Assert.False((await licensed.EvaluateModuleAccessAsync(
            company.Id, CompanyModuleSubsystems.TradeImport, isWriteIntent: false, cancellationToken: TestContext.Current.CancellationToken)).Allowed);
        Assert.Equal("license_expired",
            (await licensed.EvaluateModuleAccessAsync(
                company.Id, CompanyModuleSubsystems.TradeImport, isWriteIntent: false, cancellationToken: TestContext.Current.CancellationToken)).DenyCode);

        // 3. License entitles the company only to finance: Trade is not entitled even with an activation row.
        evaluator.Result = CustomerLicenseRuntimeResult.Usable(
            LicenseStatus.Valid,
            BuildV2Payload(new CompanyLicenseEntitlement("comp-ref-a", [LicenseSubsystemCodes.Finance], 10, [])));
        var notEntitled = await licensed.EvaluateModuleAccessAsync(
            company.Id, CompanyModuleSubsystems.TradeImport, isWriteIntent: false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(notEntitled.Allowed);
        Assert.Equal("module_not_entitled", notEntitled.DenyCode);
    }

    // ─────────────────────────────────────── helpers ───────────────────────────────────────

    private static IHostEnvironment Env(string environmentName) => new FakeHostEnvironment(environmentName);

    private static DevelopmentLicenseBypass DevBypass(string environmentName, bool flag) =>
        new(
            Env(environmentName),
            Options.Create(new DevelopmentLicenseBypassOptions { EnableTrade = flag }));

    private static CompanyModuleActivationService CreateService(
        Data.DatabaseContext database,
        ICustomerLicenseRuntimeEvaluator evaluator,
        DevelopmentLicenseBypass? bypass) =>
        new(
            database,
            evaluator,
            Options.Create(new CustomerProvisioningSettings { InstallationId = InstallationId }),
            TimeProvider.System,
            NullLogger<CompanyModuleActivationService>.Instance,
            Options.Create(new LicenseRuntimeGateOptions { DeploymentMode = LicenseDeploymentModes.Dedicated }),
            bypass);

    private static Data.DatabaseContext CreateDatabase() =>
        new(new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<Data.DatabaseContext>()
            .UseInMemoryDatabase("DevBypassTests_" + Guid.NewGuid().ToString("N"))
            .Options);

    private static async Task<(Company Company, Company ForeignTenantCompany)> SeedAsync(Data.DatabaseContext db)
    {
        var tenant = new Tenant
        {
            Name = "Tenant A",
            CustomerReference = "cust-a",
            CanonicalHost = "a.example.test",
            IsActive = true,
        };
        var company = new Company { Name = "Co A", TenantId = tenant.Id, IsActive = true };
        var foreignTenantCompany = new Company { Name = "Co B", TenantId = tenant.Id, IsActive = true };
        db.AddRange(
            tenant,
            company,
            foreignTenantCompany,
            new CompanySetupRecord
            {
                CompanyId = company.Id,
                CompanyReference = "comp-ref-a",
                InstallationId = InstallationId,
                CreatedAtUtc = DateTime.UtcNow,
            });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return (company, foreignTenantCompany);
    }

    private static LicensePayload BuildV2Payload(params CompanyLicenseEntitlement[] entitlements) =>
        new(
            LicensePayload.CurrentFormatVersion,
            "lic-dev-bypass-0001",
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
            CompanyEntitlements = entitlements,
        };

    private sealed class StubLicenseEvaluator : ICustomerLicenseRuntimeEvaluator
    {
        public CustomerLicenseRuntimeResult Result { get; set; } =
            CustomerLicenseRuntimeResult.Rejected("license_missing");

        public Task<CustomerLicenseRuntimeResult> EvaluateCurrentAsync(
            string localInstallationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result);
    }

    private sealed class FakeHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string ApplicationName { get; set; } = "Faranou.Tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = "/";
        public string EnvironmentName { get; set; } = environmentName;
    }
}
