using Domain;
using Faranou.Licensing.Contracts;
using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Application.Licensing;
using Infrastructure.Access;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Infrastructure.Tenancy;
using Infrastructure.Trade;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Server.Api.Trade;
using Xunit;

namespace Template.Tests;

public sealed class CompanyModuleTradeEntitlementTests
{
    private const string InstallationId = "install-trade-entitlement-01";

    [Fact]
    public async Task DeniesEmptyCompanyUnlicensedUnentitledOrInactiveActivation_AndAllowsOnlyEntitledActiveCompany()
    {
        await using var db = CreateDatabase();
        var now = DateTime.UtcNow;
        var tenant = new Tenant { Name = "Tenant A", CustomerReference = "cust-a", CanonicalHost = "a.example.test", IsActive = true };
        var companyA = new Company { Name = "Co A", TenantId = tenant.Id, IsActive = true };
        var companyB = new Company { Name = "Co B", TenantId = tenant.Id, IsActive = true };
        db.AddRange(
            tenant,
            companyA,
            companyB,
            new CompanySetupRecord
            {
                CompanyId = companyA.Id,
                CompanyReference = "comp-ref-a",
                InstallationId = InstallationId,
                CreatedAtUtc = now,
            },
            new CompanySetupRecord
            {
                CompanyId = companyB.Id,
                CompanyReference = "comp-ref-b",
                InstallationId = InstallationId,
                CreatedAtUtc = now,
            });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var evaluator = new StubLicenseEvaluator();
        var resolver = new TrustedTenantResolver(db, Options.Create(new TenantResolutionSettings()));
        var accessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext { Request = { Method = HttpMethods.Get } } };
        var entitlement = CreateEntitlement(db, evaluator, resolver, accessor);

        Assert.False(await entitlement.IsEnabledForCompanyAsync(Guid.Empty, TestContext.Current.CancellationToken));

        // 1. Unlicensed -> denied even if DB activation row exists.
        db.CompanyModuleActivations.Add(new CompanyModuleActivation
        {
            CompanyId = companyA.Id,
            TenantId = tenant.Id,
            SubsystemCode = CompanyModuleSubsystems.TradeImport,
            IsEnabled = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        Assert.False(await entitlement.IsEnabledForCompanyAsync(companyA.Id, TestContext.Current.CancellationToken));

        // 2. License entitles TRADE_IMPORT for Company A and finance for Company B -> Company A allowed, Company B denied.
        evaluator.Result = CustomerLicenseRuntimeResult.Usable(
            LicenseStatus.Valid,
            BuildV2Payload(
                new CompanyLicenseEntitlement("comp-ref-a", [LicenseSubsystemCodes.TradeImport], 10, []),
                new CompanyLicenseEntitlement("comp-ref-b", [LicenseSubsystemCodes.Finance], 10, [])));

        Assert.True(await entitlement.IsEnabledForCompanyAsync(companyA.Id, TestContext.Current.CancellationToken));
        Assert.False(await entitlement.IsEnabledForCompanyAsync(companyB.Id, TestContext.Current.CancellationToken));

        // 3. Deactivating Company A's row immediately revokes effective access on the next call (no cache).
        var activation = await db.CompanyModuleActivations.SingleAsync(TestContext.Current.CancellationToken);
        activation.IsEnabled = false;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        Assert.False(await entitlement.IsEnabledForCompanyAsync(companyA.Id, TestContext.Current.CancellationToken));

        // 4. Downward license amendment revokes access even if row is re-enabled.
        activation.IsEnabled = true;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        evaluator.Result = CustomerLicenseRuntimeResult.Usable(
            LicenseStatus.Valid,
            BuildV2Payload(new CompanyLicenseEntitlement("comp-ref-a", [LicenseSubsystemCodes.Finance], 10, [])));
        Assert.False(await entitlement.IsEnabledForCompanyAsync(companyA.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RestrictedLicense_HonorsDedicatedReadOnlyAndDeniesWritesIncludingSafeVerbDeclaredAsWriteAndCloudDeployments()
    {
        await using var db = CreateDatabase();
        var now = DateTime.UtcNow;
        var company = new Company { Name = "Co Dedicated", IsActive = true };
        db.AddRange(
            company,
            new CompanySetupRecord
            {
                CompanyId = company.Id,
                CompanyReference = "comp-ref-a",
                InstallationId = InstallationId,
                CreatedAtUtc = now,
            },
            new CompanyModuleActivation
            {
                CompanyId = company.Id,
                SubsystemCode = CompanyModuleSubsystems.TradeImport,
                IsEnabled = true,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
            });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var evaluator = new StubLicenseEvaluator
        {
            Result = CustomerLicenseRuntimeResult.Usable(
                LicenseStatus.Restricted,
                BuildV2Payload(new CompanyLicenseEntitlement("comp-ref-a", [LicenseSubsystemCodes.TradeImport], 10, []))),
        };
        var resolver = new TrustedTenantResolver(db, Options.Create(new TenantResolutionSettings()));

        // Dedicated + GET + Read intent -> allowed (read-only continuity per D-059 §7 / D-098).
        var getContext = new DefaultHttpContext { Request = { Method = HttpMethods.Get } };
        var dedicatedGet = CreateEntitlement(
            db, evaluator, resolver, new HttpContextAccessor { HttpContext = getContext }, LicenseDeploymentModes.Dedicated);
        Assert.True(await dedicatedGet.IsEnabledForCompanyAsync(company.Id, isWriteIntent: false, TestContext.Current.CancellationToken));

        // Explicit write intent on a GET request -> denied under Restricted!
        Assert.False(await dedicatedGet.IsEnabledForCompanyAsync(company.Id, isWriteIntent: true, TestContext.Current.CancellationToken));

        // GET request whose endpoint metadata declares TradeAccessIntent.Write -> denied even via 2-arg overload!
        var getDeclaredWrite = new DefaultHttpContext { Request = { Method = HttpMethods.Get } };
        getDeclaredWrite.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new TradeOperationMetadata("trade.form.party.create", TradeAccessIntent.Write)),
            "MiswiredWriteOnGet"));
        var dedicatedMiswired = CreateEntitlement(
            db, evaluator, resolver, new HttpContextAccessor { HttpContext = getDeclaredWrite }, LicenseDeploymentModes.Dedicated);
        Assert.False(await dedicatedMiswired.IsEnabledForCompanyAsync(company.Id, TestContext.Current.CancellationToken));

        // Dedicated + POST or missing HttpContext -> fail-closed (write intent denied under Restricted).
        var postContext = new DefaultHttpContext { Request = { Method = HttpMethods.Post } };
        var dedicatedPost = CreateEntitlement(
            db, evaluator, resolver, new HttpContextAccessor { HttpContext = postContext }, LicenseDeploymentModes.Dedicated);
        Assert.False(await dedicatedPost.IsEnabledForCompanyAsync(company.Id, TestContext.Current.CancellationToken));

        var noHttpContext = CreateEntitlement(
            db, evaluator, resolver, new HttpContextAccessor { HttpContext = null }, LicenseDeploymentModes.Dedicated);
        Assert.False(await noHttpContext.IsEnabledForCompanyAsync(company.Id, TestContext.Current.CancellationToken));

        // Cloud + Restricted -> denied even on GET (D-098).
        var cloudGet = CreateEntitlement(
            db, evaluator, resolver, new HttpContextAccessor { HttpContext = getContext }, LicenseDeploymentModes.Cloud);
        Assert.False(await cloudGet.IsEnabledForCompanyAsync(company.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task EnforcesTrustedTenantBoundary_DenyingUnresolvedHostAndCrossTenantCompany()
    {
        await using var db = CreateDatabase();
        var now = DateTime.UtcNow;
        var tenantA = new Tenant { Name = "Tenant A", CustomerReference = "cust-a", CanonicalHost = "a.example.test", IsActive = true };
        var tenantB = new Tenant { Name = "Tenant B", CustomerReference = "cust-b", CanonicalHost = "b.example.test", IsActive = true };
        var companyB = new Company { Name = "Co B", TenantId = tenantB.Id, IsActive = true };
        db.AddRange(
            tenantA,
            tenantB,
            companyB,
            new CompanySetupRecord
            {
                CompanyId = companyB.Id,
                CompanyReference = "comp-ref-b",
                InstallationId = InstallationId,
                CreatedAtUtc = now,
            },
            new CompanyModuleActivation
            {
                CompanyId = companyB.Id,
                TenantId = tenantB.Id,
                SubsystemCode = CompanyModuleSubsystems.TradeImport,
                IsEnabled = true,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
            });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var evaluator = new StubLicenseEvaluator
        {
            Result = CustomerLicenseRuntimeResult.Usable(
                LicenseStatus.Valid,
                BuildV2Payload(new CompanyLicenseEntitlement("comp-ref-b", [LicenseSubsystemCodes.TradeImport], 10, []))),
        };
        var resolver = new TrustedTenantResolver(
            db,
            Options.Create(new TenantResolutionSettings
            {
                ResolveFromRequestHost = true,
                TrustedHosts = ["a.example.test", "b.example.test"],
            }));

        // Request arrives on Tenant A's canonical host asking for Company B -> denied.
        var crossTenantHttp = new DefaultHttpContext { Request = { Method = HttpMethods.Get, Host = new HostString("a.example.test") } };
        var crossTenant = CreateEntitlement(db, evaluator, resolver, new HttpContextAccessor { HttpContext = crossTenantHttp });
        Assert.False(await crossTenant.IsEnabledForCompanyAsync(companyB.Id, TestContext.Current.CancellationToken));

        // Request arrives on unknown host -> denied.
        var unknownHttp = new DefaultHttpContext { Request = { Method = HttpMethods.Get, Host = new HostString("evil.example.test") } };
        var unknownHost = CreateEntitlement(db, evaluator, resolver, new HttpContextAccessor { HttpContext = unknownHttp });
        Assert.False(await unknownHost.IsEnabledForCompanyAsync(companyB.Id, TestContext.Current.CancellationToken));

        // Request arrives on Tenant B's canonical host -> allowed.
        var matchingHttp = new DefaultHttpContext { Request = { Method = HttpMethods.Get, Host = new HostString("b.example.test") } };
        var matchingHost = CreateEntitlement(db, evaluator, resolver, new HttpContextAccessor { HttpContext = matchingHttp });
        Assert.True(await matchingHost.IsEnabledForCompanyAsync(companyB.Id, TestContext.Current.CancellationToken));
    }

    private static ITradeModuleEntitlement CreateEntitlement(
        Data.DatabaseContext db,
        ICustomerLicenseRuntimeEvaluator evaluator,
        TrustedTenantResolver resolver,
        IHttpContextAccessor accessor,
        string deploymentMode = LicenseDeploymentModes.Dedicated)
    {
        var service = new CompanyModuleActivationService(
            db,
            evaluator,
            Options.Create(new CustomerProvisioningSettings { InstallationId = InstallationId }),
            TimeProvider.System,
            NullLogger<CompanyModuleActivationService>.Instance,
            Options.Create(new LicenseRuntimeGateOptions { DeploymentMode = deploymentMode }));
        return new CompanyModuleTradeEntitlement(service, resolver, accessor);
    }

    private static Data.DatabaseContext CreateDatabase() =>
        new(new DbContextOptionsBuilder<Data.DatabaseContext>()
            .UseInMemoryDatabase("TradeEntitlementTests_" + Guid.NewGuid().ToString("N"))
            .Options);

    private static LicensePayload BuildV2Payload(params CompanyLicenseEntitlement[] entitlements) =>
        new(
            LicensePayload.CurrentFormatVersion,
            "lic-trade-ent-0001",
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
            string localInstallationId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result);
    }
}
