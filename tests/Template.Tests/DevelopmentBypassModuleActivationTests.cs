using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Access;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests;

/// <summary>
/// D-169 regression suite for company module activation under the Development test bypass.
/// Persisted <see cref="CompanyModuleActivation"/> state and the actual license entitlement are
/// always reported truthfully; the bypass appears only as separate effective Development
/// runtime access, and activation writes stay bounded by the real license (no fabricated rows).
/// </summary>
public sealed class DevelopmentBypassModuleActivationTests
{
    private const string InstallationId = "installation-bypass-01";
    private const string CompanyReference = "company-ref-bypass-01";
    private const string Finance = LicenseSubsystemCodes.Finance;
    private const string BudgetingFeature = "finance.budgeting";

    private sealed class StubEvaluator : ICustomerLicenseRuntimeEvaluator
    {
        public CustomerLicenseRuntimeResult Result { get; set; } =
            CustomerLicenseRuntimeResult.Rejected("license_missing");

        public Task<CustomerLicenseRuntimeResult> EvaluateCurrentAsync(
            string localInstallationId,
            CancellationToken cancellationToken = default) => Task.FromResult(Result);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public Fixture()
        {
            Database = new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options);
            Evaluator = new StubEvaluator();
        }

        public Data.DatabaseContext Database { get; }

        public StubEvaluator Evaluator { get; }

        public CompanyModuleActivationService CreateService(bool bypass) => new(
            Database,
            Evaluator,
            Options.Create(new CustomerProvisioningSettings { InstallationId = InstallationId }),
            TimeProvider.System,
            NullLogger<CompanyModuleActivationService>.Instance,
            Options.Create(new LicenseRuntimeGateOptions
            {
                Enabled = true,
                DeploymentMode = LicenseDeploymentModes.Dedicated,
                DevelopmentTestBypass = bypass
            }));

        public async Task<Company> AddCompanyAsync()
        {
            var company = new Company { Name = "شرکت آزمون", IsActive = true };
            Database.Add(company);
            Database.CompanySetupRecords.Add(new CompanySetupRecord
            {
                CompanyId = company.Id,
                CompanyReference = CompanyReference,
                InstallationId = InstallationId,
                CreatedAtUtc = DateTime.UtcNow,
            });
            await Database.SaveChangesAsync(TestContext.Current.CancellationToken);
            return company;
        }

        public async Task<CompanyModuleActivation> AddActivationAsync(Company company, bool isEnabled)
        {
            var row = new CompanyModuleActivation
            {
                CompanyId = company.Id,
                SubsystemCode = Finance,
                IsEnabled = isEnabled,
                Source = CompanyModuleActivationSources.Provisioning,
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow,
            };
            Database.CompanyModuleActivations.Add(row);
            await Database.SaveChangesAsync(TestContext.Current.CancellationToken);
            return row;
        }

        public void SetValidLicense()
        {
            var payload = new LicensePayload(
                LicensePayload.CurrentFormatVersion,
                "license-bypass-01",
                InstallationId,
                "FARANOU",
                LicensePayload.KindPerpetual,
                DateTimeOffset.UtcNow.AddDays(-1),
                null,
                null,
                0,
                1,
                LicenseLimits.Empty)
            {
                CompanyEntitlements =
                [
                    new CompanyLicenseEntitlement(CompanyReference, [Finance], 10, []),
                ],
            };
            Evaluator.Result = CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, payload);
        }

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }

    private static CompanyModuleStateItem FinanceItem(CompanyModulesSnapshot snapshot) =>
        snapshot.Modules.Single(item => item.SubsystemCode == Finance);

    [Fact]
    public async Task BypassOn_NoLicenseNoRow_ReportsPersistedTruthfullyAndGrantsEffectiveDevAccess()
    {
        await using var fixture = new Fixture();
        var company = await fixture.AddCompanyAsync();
        var service = fixture.CreateService(bypass: true);

        var result = await service.GetCompanyModulesAsync(company.Id, cancellationToken: TestContext.Current.CancellationToken);
        var finance = FinanceItem(result.Snapshot!);
        var access = await service.EvaluateModuleAccessAsync(company.Id, Finance, isWriteIntent: false, cancellationToken: TestContext.Current.CancellationToken);
        var featureAccess = await service.EvaluateFeatureAccessAsync(company.Id, BudgetingFeature, requestedCount: null, isWriteIntent: false, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Snapshot!.LicenseUsable);
        Assert.Equal("license_missing", result.Snapshot.LicenseErrorCode);
        Assert.True(result.Snapshot.DevelopmentTestBypassEnabled);
        Assert.False(finance.IsLicenseEntitled);
        Assert.Equal("license_missing", finance.LicenseDenyCode);
        Assert.False(finance.IsActivatedInCompany);
        Assert.False(finance.IsEffectivelyEnabled);
        Assert.True(finance.IsDevelopmentBypassAccessible);
        Assert.True(access.Allowed, access.DenyCode);
        Assert.True(featureAccess.Allowed, featureAccess.DenyCode);

        // Effective access is read-only: no activation row was fabricated as a side effect.
        Assert.Equal(0, await fixture.Database.CompanyModuleActivations.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BypassOff_NoLicenseNoRow_DeniesModuleAccess()
    {
        await using var fixture = new Fixture();
        var company = await fixture.AddCompanyAsync();
        var service = fixture.CreateService(bypass: false);

        var result = await service.GetCompanyModulesAsync(company.Id, cancellationToken: TestContext.Current.CancellationToken);
        var finance = FinanceItem(result.Snapshot!);
        var access = await service.EvaluateModuleAccessAsync(company.Id, Finance, isWriteIntent: false, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Snapshot!.DevelopmentTestBypassEnabled);
        Assert.False(finance.IsDevelopmentBypassAccessible);
        Assert.False(finance.IsActivatedInCompany);
        Assert.False(finance.IsEffectivelyEnabled);
        Assert.False(access.Allowed);
        Assert.Equal("license_missing", access.DenyCode);
    }

    [Fact]
    public async Task BypassOn_PersistedDisabledRow_StaysDisabledInReportingAndStorage()
    {
        await using var fixture = new Fixture();
        var company = await fixture.AddCompanyAsync();
        await fixture.AddActivationAsync(company, isEnabled: false);
        var service = fixture.CreateService(bypass: true);

        var result = await service.GetCompanyModulesAsync(company.Id, cancellationToken: TestContext.Current.CancellationToken);
        var finance = FinanceItem(result.Snapshot!);
        var access = await service.EvaluateModuleAccessAsync(company.Id, Finance, isWriteIntent: false, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(finance.IsActivatedInCompany);
        Assert.False(finance.IsEffectivelyEnabled);
        Assert.True(finance.IsDevelopmentBypassAccessible);
        Assert.True(access.Allowed, access.DenyCode);
        var stored = Assert.Single(await fixture.Database.CompanyModuleActivations.ToListAsync(TestContext.Current.CancellationToken));
        Assert.False(stored.IsEnabled);
    }

    [Fact]
    public async Task BypassOn_ValidLicenseAndEnabledRow_ReportsAllLayersAndDeactivationStaysTruthful()
    {
        await using var fixture = new Fixture();
        var company = await fixture.AddCompanyAsync();
        await fixture.AddActivationAsync(company, isEnabled: true);
        fixture.SetValidLicense();
        var service = fixture.CreateService(bypass: true);

        var before = FinanceItem((await service.GetCompanyModulesAsync(
            company.Id, cancellationToken: TestContext.Current.CancellationToken)).Snapshot!);
        Assert.True(before.IsLicenseEntitled);
        Assert.Null(before.LicenseDenyCode);
        Assert.True(before.IsActivatedInCompany);
        Assert.True(before.IsEffectivelyEnabled);
        Assert.True(before.IsDevelopmentBypassAccessible);

        // Regression (PR #1054 review): a saved deactivation must not be reported back as activated.
        var mutation = await service.SetModuleActivationAsync(
            new SetCompanyModuleActivationCommand(
                company.Id,
                RequiredTenantId: null,
                Finance,
                IsEnabled: false,
                before.RowVersion,
                "غیرفعال‌سازی آزمایشی در Development",
                Guid.NewGuid(),
                ActorIsInstallationAdministrator: false,
                IpAddress: null),
            TestContext.Current.CancellationToken);

        Assert.Equal(CompanyModuleMutationStatus.Succeeded, mutation.Status);
        Assert.False(mutation.Module!.IsActivatedInCompany);
        Assert.False(mutation.Module.IsEffectivelyEnabled);
        Assert.True(mutation.Module.IsDevelopmentBypassAccessible);
        var stored = Assert.Single(await fixture.Database.CompanyModuleActivations.ToListAsync(TestContext.Current.CancellationToken));
        Assert.False(stored.IsEnabled);

        var after = FinanceItem((await service.GetCompanyModulesAsync(
            company.Id, cancellationToken: TestContext.Current.CancellationToken)).Snapshot!);
        Assert.False(after.IsActivatedInCompany);
        Assert.False(after.IsEffectivelyEnabled);
        Assert.True(after.IsDevelopmentBypassAccessible);
    }

    [Fact]
    public async Task BypassOn_MissingLicense_ActivationWriteStaysLicenseBoundAndCreatesNoRow()
    {
        await using var fixture = new Fixture();
        var company = await fixture.AddCompanyAsync();
        var service = fixture.CreateService(bypass: true);

        var mutation = await service.SetModuleActivationAsync(
            new SetCompanyModuleActivationCommand(
                company.Id,
                RequiredTenantId: null,
                Finance,
                IsEnabled: true,
                RowVersionBase64: null,
                "تلاش برای فعال‌سازی بدون مجوز",
                Guid.NewGuid(),
                ActorIsInstallationAdministrator: false,
                IpAddress: null),
            TestContext.Current.CancellationToken);

        Assert.Equal(CompanyModuleMutationStatus.DeniedByLicenseCeiling, mutation.Status);
        Assert.Equal("license_missing", mutation.ErrorCode);
        Assert.Null(mutation.Module);
        Assert.Equal(0, await fixture.Database.CompanyModuleActivations.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BypassOff_ValidLicenseWithDisabledRow_StaysDeniedByPersistedState()
    {
        await using var fixture = new Fixture();
        var company = await fixture.AddCompanyAsync();
        await fixture.AddActivationAsync(company, isEnabled: false);
        fixture.SetValidLicense();
        var service = fixture.CreateService(bypass: false);

        var result = await service.GetCompanyModulesAsync(company.Id, cancellationToken: TestContext.Current.CancellationToken);
        var finance = FinanceItem(result.Snapshot!);
        var access = await service.EvaluateModuleAccessAsync(company.Id, Finance, isWriteIntent: false, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(finance.IsLicenseEntitled);
        Assert.False(finance.IsActivatedInCompany);
        Assert.False(finance.IsEffectivelyEnabled);
        Assert.False(finance.IsDevelopmentBypassAccessible);
        Assert.False(access.Allowed);
        Assert.Equal("module_not_activated_in_company", access.DenyCode);
    }
}
