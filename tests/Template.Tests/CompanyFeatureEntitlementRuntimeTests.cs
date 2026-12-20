using System;
using System.Threading.Tasks;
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
/// Runtime enforcement of licensed FEATURES (D-137 stage 3): the single decision point
/// <see cref="CompanyModuleActivationService.EvaluateFeatureAccessAsync"/> and its wiring through
/// <see cref="ModuleAccessPolicy"/> (the same decision the three-layer company module gate and
/// <see cref="CompanyModuleServiceGuard"/> use). The license payload always arrives through the
/// runtime evaluator contract (signature, binding, revocation and the enforcement switch), never
/// from a database row, and every failure mode denies with a stable code.
/// </summary>
public sealed class CompanyFeatureEntitlementRuntimeTests
{
    private const string InstallationId = "installation-feat-0001";
    private const string SubjectA = "subject-feat-0001";
    private const string SubjectB = "subject-feat-0002";
    private const string CompanyRefA = "company-feat-0001";
    private const string CompanyRefB = "company-feat-0002";
    private const string Finance = LicenseSubsystemCodes.Finance;
    private const string Sales = LicenseSubsystemCodes.Sales;

    private const string Budgeting = "finance.budgeting";
    private const string AnalyticLevels = "finance.analytic_account_levels";
    private const string Pos = "sales.pos";

    private static readonly DateTimeOffset Issued = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2027, 1, 15, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset FinanceEnd = new(2027, 6, 30, 0, 0, 0, TimeSpan.Zero);

    // ------------------------------------------------------------------ allowed / isolation

    [Fact]
    public async Task FeatureAllowed_WhenPurchasedAllocatedAndModuleEnabled_AndOtherCompanyIsNotAffected()
    {
        await using var fixture = DedicatedFixture.Create();
        var (companyA, companyB) = await fixture.AddTwoCompaniesAsync();

        fixture.SetV3License(DedicatedPayload());
        await fixture.EnableModuleAsync(companyA, Finance);
        await fixture.EnableModuleAsync(companyB, Finance);

        var allowed = await fixture.Service.EvaluateFeatureAccessAsync(companyA.Id, Budgeting, null, isWriteIntent: false);
        Assert.True(allowed.Allowed, allowed.DenyCode);

        // Company B exists on the same installation but is not part of this payload at all: the
        // company binding (signed CompanySetupRecord) resolves, yet no signed allocation covers it →
        // denied. No entitlement leaks between companies (CompanyRefB needs its own payload row).
        var other = await fixture.Service.EvaluateFeatureAccessAsync(companyB.Id, Budgeting, null, isWriteIntent: false);
        Assert.False(other.Allowed);
        Assert.Equal("company_not_entitled", other.DenyCode);
    }

    [Fact]
    public async Task FeatureAllowed_UnderDedicatedEvenAfterSupportExpiry()
    {
        await using var fixture = DedicatedFixture.Create();
        var company = (await fixture.AddTwoCompaniesAsync()).Item1;
        fixture.SetV3License(DedicatedPayload(supportEnd: Now.AddDays(-1)));
        await fixture.EnableModuleAsync(company, Finance);

        // Dedicated is perpetual: support ending never blocks the purchased feature (D-137).
        fixture.AtTime(Now.AddDays(30));
        var decision = await fixture.Service.EvaluateFeatureAccessAsync(company.Id, Budgeting, null, isWriteIntent: false);
        Assert.True(decision.Allowed, decision.DenyCode);
    }

    // ------------------------------------------------------------------ purchase / allocation rules

    [Fact]
    public async Task FeatureNotAllocatedToCompany_IsDenied()
    {
        await using var fixture = DedicatedFixture.Create();
        var company = (await fixture.AddTwoCompaniesAsync()).Item1;
        fixture.SetV3License(DedicatedPayload());
        await fixture.EnableModuleAsync(company, Finance);

        var decision = await fixture.Service.EvaluateFeatureAccessAsync(company.Id, Pos, null, isWriteIntent: false);
        Assert.False(decision.Allowed);
        Assert.Equal(LicensePayloadV3ErrorCodes.FeatureNotAllocatedToCompany, decision.DenyCode);
    }

    [Fact]
    public async Task FeatureDisabled_EnabledTypeFalse_IsDeniedWithStableCode()
    {
        await using var fixture = DedicatedFixture.Create();
        var company = (await fixture.AddTwoCompaniesAsync()).Item1;
        fixture.SetV3License(DedicatedPayload(budgetingEnabled: false));
        await fixture.EnableModuleAsync(company, Finance);

        var decision = await fixture.Service.EvaluateFeatureAccessAsync(company.Id, Budgeting, null, isWriteIntent: false);
        Assert.False(decision.Allowed);
        Assert.Equal("feature_disabled", decision.DenyCode);
    }

    [Fact]
    public async Task FeatureMaxCount_WithinCapAllowed_OverCapDenied()
    {
        await using var fixture = DedicatedFixture.Create();
        var company = (await fixture.AddTwoCompaniesAsync()).Item1;
        fixture.SetV3License(DedicatedPayload());
        await fixture.EnableModuleAsync(company, Finance);

        var within = await fixture.Service.EvaluateFeatureAccessAsync(company.Id, AnalyticLevels, 2, isWriteIntent: false);
        Assert.True(within.Allowed, within.DenyCode);

        var over = await fixture.Service.EvaluateFeatureAccessAsync(company.Id, AnalyticLevels, 3, isWriteIntent: false);
        Assert.False(over.Allowed);
        Assert.Equal("feature_limit_exceeded", over.DenyCode);
    }

    [Fact]
    public async Task FeatureAllocationExceedingPurchase_IsDenied()
    {
        await using var fixture = DedicatedFixture.Create();
        var company = (await fixture.AddTwoCompaniesAsync()).Item1;
        fixture.SetV3License(DedicatedPayload(companyAnalyticLevels: 5));
        await fixture.EnableModuleAsync(company, Finance);

        // The company allocation (5) exceeds what the Subject purchased (2): the lower cap applies,
        // so a request of 3 must fail even though the allocation row itself carries 5 (OD-35 open).
        var decision = await fixture.Service.EvaluateFeatureAccessAsync(company.Id, AnalyticLevels, 3, isWriteIntent: false);
        Assert.False(decision.Allowed);
        Assert.Equal(LicensePayloadV3ErrorCodes.AllocationExceedsPurchase, decision.DenyCode);
    }

    // ------------------------------------------------------------------ cloud expiry / module state

    [Fact]
    public async Task Feature_OnExpiredCloudModule_IsDeniedWhileOtherModulesKeepWorking()
    {
        await using var fixture = DedicatedFixture.Create();
        var company = (await fixture.AddTwoCompaniesAsync()).Item1;
        fixture.SetV3License(CloudPayload());
        await fixture.EnableModuleAsync(company, Finance);
        await fixture.EnableModuleAsync(company, Sales);

        // finance's accessUntil (FinanceEnd) has passed; sales is still inside its term.
        fixture.SetNow(FinanceEnd.AddDays(1));

        var expiredModuleFeature = await fixture.Service.EvaluateFeatureAccessAsync(company.Id, Budgeting, null, isWriteIntent: false);
        Assert.False(expiredModuleFeature.Allowed);

        var liveModuleFeature = await fixture.Service.EvaluateFeatureAccessAsync(company.Id, Pos, null, isWriteIntent: false);
        Assert.True(liveModuleFeature.Allowed, liveModuleFeature.DenyCode);
    }

    [Fact]
    public async Task Feature_WithModuleNotEnabledInCompany_IsDenied()
    {
        await using var fixture = DedicatedFixture.Create();
        var company = (await fixture.AddTwoCompaniesAsync()).Item1;
        fixture.SetV3License(DedicatedPayload());
        // No CompanyModuleActivations row for finance: entitled but deactivated → deny.

        var decision = await fixture.Service.EvaluateFeatureAccessAsync(company.Id, Budgeting, null, isWriteIntent: false);
        Assert.False(decision.Allowed);
        Assert.Equal("module_not_activated_in_company", decision.DenyCode);
    }

    // ------------------------------------------------------------------ fail-closed formats and inputs

    [Fact]
    public async Task Feature_OnV2License_IsDenied_FailClosed()
    {
        await using var fixture = DedicatedFixture.Create();
        var company = (await fixture.AddTwoCompaniesAsync()).Item1;
        fixture.SetV2License();
        await fixture.EnableModuleAsync(company, Finance);

        var decision = await fixture.Service.EvaluateFeatureAccessAsync(company.Id, Budgeting, null, isWriteIntent: false);
        Assert.False(decision.Allowed);
        Assert.Equal("feature_not_in_license", decision.DenyCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("made.up.feature")]
    public async Task Feature_UnknownOrEmptyCode_IsDenied(string featureCode)
    {
        await using var fixture = DedicatedFixture.Create();
        var company = (await fixture.AddTwoCompaniesAsync()).Item1;
        fixture.SetV3License(DedicatedPayload());
        await fixture.EnableModuleAsync(company, Finance);

        var decision = await fixture.Service.EvaluateFeatureAccessAsync(company.Id, featureCode, null, isWriteIntent: false);
        Assert.False(decision.Allowed);
        Assert.Equal(
            string.IsNullOrWhiteSpace(featureCode) ? "feature_code_invalid" : "feature_code_unknown",
            decision.DenyCode);
    }

    [Fact]
    public async Task Feature_WithRuntimeFlagOff_IsDeniedFailClosed()
    {
        await using var fixture = DedicatedFixture.Create();
        var company = (await fixture.AddTwoCompaniesAsync()).Item1;
        fixture.SetV3License(DedicatedPayload());
        await fixture.EnableModuleAsync(company, Finance);

        // Same installation, same payload, enforcement switch off: the evaluator stops being usable,
        // so the feature decision must deny with the evaluator's stable rejection code.
        fixture.SetV3License(DedicatedPayload(), enabled: false);

        var decision = await fixture.Service.EvaluateFeatureAccessAsync(company.Id, Budgeting, null, isWriteIntent: false);
        Assert.False(decision.Allowed);
        Assert.Equal(SubjectEntitlementEnforcementOptions.DisabledRejectionCode, decision.DenyCode);
    }

    // ------------------------------------------------------------------ wiring through ModuleAccessPolicy

    [Fact]
    public async Task ModuleAccessPolicy_FeatureStep_IsPartOfTheSameDecision()
    {
        await using var fixture = DedicatedFixture.Create();
        var company = (await fixture.AddTwoCompaniesAsync()).Item1;
        fixture.SetV3License(DedicatedPayload());
        await fixture.EnableModuleAsync(company, Finance);

        var withoutFeature = await ModuleAccessPolicy.EvaluateAsync(
            fixture.Service,
            new ModuleAccessRequest(company.Id, Finance, IsWriteIntent: false, null),
            scopeResolver: null,
            NullLogger.Instance,
            TestContext.Current.CancellationToken);
        Assert.True(withoutFeature.Allowed, withoutFeature.DenyCode);

        var withFeature = await ModuleAccessPolicy.EvaluateAsync(
            fixture.Service,
            new ModuleAccessRequest(company.Id, Finance, IsWriteIntent: false, null, Budgeting),
            scopeResolver: null,
            NullLogger.Instance,
            TestContext.Current.CancellationToken);
        Assert.True(withFeature.Allowed, withFeature.DenyCode);

        var withUnallocatedFeature = await ModuleAccessPolicy.EvaluateAsync(
            fixture.Service,
            new ModuleAccessRequest(company.Id, Finance, IsWriteIntent: false, null, Pos),
            scopeResolver: null,
            NullLogger.Instance,
            TestContext.Current.CancellationToken);
        Assert.False(withUnallocatedFeature.Allowed);
        Assert.Equal(LicensePayloadV3ErrorCodes.FeatureNotAllocatedToCompany, withUnallocatedFeature.DenyCode);

        // A direct server caller that explicitly supplies a blank feature declaration must not
        // silently downgrade the request to module-only authorization.
        foreach (var invalidFeatureCode in new[] { string.Empty, "   " })
        {
            var invalidFeature = await ModuleAccessPolicy.EvaluateAsync(
                fixture.Service,
                new ModuleAccessRequest(company.Id, Finance, IsWriteIntent: false, null, invalidFeatureCode),
                scopeResolver: null,
                NullLogger.Instance,
                TestContext.Current.CancellationToken);

            Assert.False(invalidFeature.Allowed);
            Assert.Equal("feature_code_invalid", invalidFeature.DenyCode);
        }
    }

    [Fact]
    public void ServiceGuard_FeatureOfAnotherModule_IsRefusedBeforeAnyLicenseWork()
    {
        // Layer 3 (direct service call) refuses a feature declared on a foreign module before it
        // touches the license, mirroring the endpoint registration-time validation of the gate.
        using var database = new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options);
        var guard = new CompanyModuleServiceGuard(
            new CompanyModuleActivationService(
                database,
                new StubEvaluator(),
                Options.Create(new CustomerProvisioningSettings { InstallationId = InstallationId }),
                TimeProvider.System,
                NullLogger<CompanyModuleActivationService>.Instance,
                Options.Create(new LicenseRuntimeGateOptions())),
            new Infrastructure.Tenancy.CompanyAccessService(database));

        var decision = guard.AuthorizeAsync(
            Guid.NewGuid(), Guid.NewGuid(), Finance, "finance.invoice.view",
            CompanyModuleAccessIntent.Read, Pos).GetAwaiter().GetResult();

        Assert.Equal(CompanyModuleServiceOutcome.Forbidden, decision.Outcome);
        Assert.Equal("feature_module_mismatch", decision.DenyCode);
    }

    // ------------------------------------------------------------------ fixtures

    private static LicensePayload DedicatedPayload(
        DateTimeOffset? supportEnd = null,
        bool budgetingEnabled = true,
        int companyAnalyticLevels = 2) => new(
        3, "lic-feat-0001", InstallationId, "faranou-accounting", LicensePayload.KindPerpetual,
        Issued, Issued, null, 0, 1, new LicenseLimits(5, Array.Empty<string>()))
    {
        DeploymentModel = LicenseDeploymentModels.Dedicated,
        Subjects = new LicenseSubjectEntitlement?[]
        {
            new(
                SubjectA,
                LicenseSubjectKinds.Legal,
                [Finance, Sales],
                [
                    new LicenseModuleTerm(Finance)
                    {
                        SupportUntil = supportEnd is { } end ? LicenseOptionalDate.At(end) : LicenseOptionalDate.Null,
                        UpdatesUntil = LicenseOptionalDate.Null
                    },
                    new LicenseModuleTerm(Sales)
                    {
                        SupportUntil = LicenseOptionalDate.Null,
                        UpdatesUntil = LicenseOptionalDate.Null
                    }
                ],
                [
                    new LicenseFeatureEntitlement(Budgeting, LicenseFeatureValueTypes.Enabled, budgetingEnabled),
                    new LicenseFeatureEntitlement(AnalyticLevels, LicenseFeatureValueTypes.MaxCount, MaxCount: 2)
                ])
        },
        CompanyEntitlements = new CompanyLicenseEntitlement?[]
        {
            new(
                CompanyRefA,
                [Finance, Sales],
                10,
                [
                    new LicenseFeatureEntitlement(Budgeting, LicenseFeatureValueTypes.Enabled, budgetingEnabled),
                    new LicenseFeatureEntitlement(AnalyticLevels, LicenseFeatureValueTypes.MaxCount, MaxCount: companyAnalyticLevels)
                ])
            {
                SubjectReference = SubjectA
            }
        }
    };

    private static LicensePayload CloudPayload()
    {
        var dedicated = DedicatedPayload();
        return dedicated with
        {
            LicenseKind = LicensePayload.KindTerm,
            ExpiresAtUtc = FinanceEnd.AddYears(1),
            DeploymentModel = LicenseDeploymentModels.Cloud,
            Subjects = new LicenseSubjectEntitlement?[]
            {
                dedicated.Subjects![0]! with
                {
                    ModuleTerms =
                    [
                        new LicenseModuleTerm(Finance) { AccessUntil = LicenseOptionalDate.At(FinanceEnd) },
                        new LicenseModuleTerm(Sales) { AccessUntil = LicenseOptionalDate.At(FinanceEnd.AddYears(1)) }
                    ],
                    Features =
                    [
                        .. dedicated.Subjects[0]!.Features!,
                        new LicenseFeatureEntitlement(Pos, LicenseFeatureValueTypes.Enabled, true)
                    ]
                }
            },
            CompanyEntitlements = new CompanyLicenseEntitlement?[]
            {
                dedicated.CompanyEntitlements![0]! with
                {
                    Features =
                    [
                        .. dedicated.CompanyEntitlements[0]!.Features!,
                        new LicenseFeatureEntitlement(Pos, LicenseFeatureValueTypes.Enabled, true)
                    ]
                }
            }
        };
    }

    private sealed class MutableTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class StubEvaluator : ICustomerLicenseRuntimeEvaluator
    {
        public CustomerLicenseRuntimeResult Result { get; set; } = CustomerLicenseRuntimeResult.Rejected("license_missing");

        public Task<CustomerLicenseRuntimeResult> EvaluateCurrentAsync(
            string localInstallationId, CancellationToken cancellationToken = default) => Task.FromResult(Result);
    }

    /// <summary>
    /// Mirrors the fixture shape of <see cref="CustomerSubjectEntitlementEnforcementTests"/>: one installation
    /// identity, a stubbed runtime evaluator whose payload is set per test, and two provisioned companies bound
    /// to different subjects via the signed CompanySetupRecord mapping.
    /// </summary>
    private sealed class DedicatedFixture : IAsyncDisposable
    {
        private readonly MutableTime _time = new(Now);

        private DedicatedFixture()
        {
            Database = new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                .Options);
            Database.InstallationIdentities.Add(new Domain.InstallationIdentity
            {
                InstallationId = InstallationId,
                KeyId = "key-feat-1",
                KeyVersion = 1,
                ProviderName = "Microsoft Platform Crypto Provider",
                AssuranceLevel = Domain.InstallationIdentity.AssuranceHardwareTpm,
                OsInstallationMarkerDigest = new string('a', 64),
                PublicKeyFingerprint = new string('b', 64),
                PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(new byte[] { 1, 2, 3 }),
                State = Domain.InstallationIdentity.StateCurrent
            });
            Database.SaveChanges();
            Evaluator = new StubEvaluator();
            Service = new CompanyModuleActivationService(
                Database,
                Evaluator,
                Options.Create(new CustomerProvisioningSettings { InstallationId = InstallationId }),
                _time,
                NullLogger<CompanyModuleActivationService>.Instance,
                Options.Create(new LicenseRuntimeGateOptions()));
        }

        public static DedicatedFixture Create() => new();

        public Data.DatabaseContext Database { get; }

        public StubEvaluator Evaluator { get; }

        public CompanyModuleActivationService Service { get; }

        public DedicatedFixture AtTime(DateTimeOffset now)
        {
            _time.Now = now;
            return this;
        }

        public void SetNow(DateTimeOffset now) => _time.Now = now;

        public void SetV3License(LicensePayload payload, bool enabled = true) =>
            Evaluator.Result = enabled
                ? CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, payload)
                : CustomerLicenseRuntimeResult.Rejected(SubjectEntitlementEnforcementOptions.DisabledRejectionCode);

        public void SetV2License()
        {
            var payload = new LicensePayload(
                LicensePayload.CurrentFormatVersion,
                "lic-feat-v2",
                InstallationId,
                "FARANOU",
                LicensePayload.KindPerpetual,
                Issued,
                null,
                null,
                0,
                1,
                LicenseLimits.Empty)
            {
                CompanyEntitlements = [new CompanyLicenseEntitlement(CompanyRefA, [Finance], 10, [])],
            };
            Evaluator.Result = CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, payload);
        }

        public async Task<(Domain.Company CompanyA, Domain.Company CompanyB)> AddTwoCompaniesAsync()
        {
            var companyA = await AddCompanyAsync(CompanyRefA);
            var companyB = await AddCompanyAsync(CompanyRefB);
            return (companyA, companyB);
        }

        private async Task<Domain.Company> AddCompanyAsync(string reference)
        {
            var company = new Domain.Company { Name = "شرکت آزمون " + reference, IsActive = true };
            Database.Add(company);
            Database.CompanySetupRecords.Add(new Domain.CompanySetupRecord
            {
                CompanyId = company.Id,
                CompanyReference = reference,
                InstallationId = InstallationId,
                CreatedAtUtc = DateTime.UtcNow,
            });
            await Database.SaveChangesAsync(TestContext.Current.CancellationToken);
            return company;
        }

        public async Task EnableModuleAsync(Domain.Company company, string subsystem)
        {
            Database.CompanyModuleActivations.Add(new Domain.CompanyModuleActivation
            {
                CompanyId = company.Id,
                SubsystemCode = subsystem,
                IsEnabled = true,
                Source = Domain.CompanyModuleActivationSources.Provisioning,
                CreatedAtUtc = DateTime.UtcNow,
                UpdatedAtUtc = DateTime.UtcNow,
            });
            await Database.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }
}
