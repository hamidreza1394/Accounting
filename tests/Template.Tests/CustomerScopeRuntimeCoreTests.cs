using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Infrastructure.Access;
using Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Schema-free Customer AccountingScope runtime core (D-141, P1). Every validated payload below goes through the real
/// signing chain (signature, binding, v3 validation, deployment model) and the real runtime evaluator; the resolver
/// only ever sees <see cref="CustomerLicenseRuntimeResult.ValidatedPayload"/>. No table or Migration is involved.
/// </summary>
public sealed class CustomerScopeRuntimeCoreTests
{
    private const string InstallationId = "installation-0001";
    private const string Kid = "scope-runtime-key";
    private const string Legal = "subject-0001";
    private const string Person = "subject-0002";
    private const string OtherPerson = "subject-0003";
    private const string CompanyRef = "company-0001";
    private const string ScopeRef = "scope-0001";
    private const string Finance = LicenseSubsystemCodes.Finance;
    private const string Inventory = LicenseSubsystemCodes.Inventory;
    private const string Sales = LicenseSubsystemCodes.Sales;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset Issued = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2027, 1, 15, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset FinanceEnd = new(2027, 6, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset InventoryEnd = new(2027, 9, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ContractEnd = new(2027, 12, 31, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PastSupport = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

    // ------------------------------------------------------------------ runtime selection (signed chain)

    [Fact]
    public async Task Dedicated_Individual_ModulesAllowed_SupportAndUpdatesExpiryNeverBlock_TradeDenied()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, "Dedicated");
        Assert.True((await fixture.ImportAsync(DedicatedPayload())).Success);
        var license = Select(await fixture.EvaluateAsync());
        Assert.NotNull(license);

        // Finance support/updates ended in 2026 (see term); Now is 2027: Dedicated access stays perpetual.
        var finance = Module(license, Finance, Now);
        var inventoryFarFuture = Module(license, Inventory, Now.AddYears(30));
        var trade = Module(license, LicenseSubsystemCodes.TradeImport, Now);
        var notAllocated = Module(license, Sales, Now);

        Assert.True(finance.Allowed);
        Assert.True(inventoryFarFuture.Allowed);
        Assert.False(trade.Allowed);
        Assert.Equal("trade_requires_company_scope", trade.DenyCode);
        Assert.False(notAllocated.Allowed);
        Assert.Equal(AccountingScopeKind.Individual, license!.Binding.Kind);
        Assert.Equal(2, license.MaxUsers);
    }

    [Fact]
    public async Task Cloud_Individual_PerModuleAccessUntilBlocksOnlyThatModule()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, "Cloud");
        Assert.True((await fixture.ImportAsync(CloudPayload())).Success);
        var license = Select(await fixture.EvaluateAsync());

        var beforeAny = Module(license, Finance, Now);
        var financeAtBoundary = Module(license, Finance, FinanceEnd);
        var financeAfter = Module(license, Finance, FinanceEnd.AddDays(1));
        var inventoryAfterFinance = Module(license, Inventory, FinanceEnd.AddDays(1));
        var inventoryAfterEnd = Module(license, Inventory, InventoryEnd);

        Assert.True(beforeAny.Allowed);
        Assert.False(financeAtBoundary.Allowed);
        Assert.False(financeAfter.Allowed);
        Assert.Equal("module_subscription_expired", financeAfter.DenyCode);
        Assert.True(inventoryAfterFinance.Allowed);
        Assert.False(inventoryAfterEnd.Allowed);
    }

    [Fact]
    public async Task Features_FollowTheScopeAllocation_AndCapAtTheAllocatedCount()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, "Dedicated");
        Assert.True((await fixture.ImportAsync(DedicatedPayload())).Success);
        var license = Select(await fixture.EvaluateAsync());

        Assert.True(Feature(license, "finance.budgeting", Now).Allowed);
        Assert.True(Feature(license, "inventory.warehouses", Now, 3).Allowed);
        // purchased 5, allocated to the scope 3: the allocation caps it.
        Assert.False(Feature(license, "inventory.warehouses", Now, 4).Allowed);
        Assert.False(Feature(license, "sales.unknown_feature", Now).Allowed);
    }

    [Fact]
    public async Task IndividualEntitlementDecision_UsesStoredBindingAndChecksModuleAndFeatureTogether()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, "Dedicated");
        Assert.True((await fixture.ImportAsync(DedicatedPayload())).Success);
        var evaluation = await fixture.EvaluateAsync();
        var tenant = Guid.NewGuid();
        var stored = new StoredAccountingScope(Binding(), InstallationId, tenant);

        EntitlementPolicyEngine.Decision Decide(string module, string? feature = null, int? count = null) =>
            ModuleAccessPolicy.EvaluateIndividualEntitlement(evaluation, stored, tenant, InstallationId,
                module, feature, count, Now, true, "Dedicated");

        Assert.True(Decide(Finance).Allowed);
        Assert.Equal("feature_code_invalid", Decide(Finance, null, 1).DenyCode);
        Assert.True(Decide(Finance, "finance.budgeting").Allowed);
        Assert.True(Decide(Inventory, "inventory.warehouses", 3).Allowed);
        Assert.False(Decide(Inventory, "inventory.warehouses", 4).Allowed);
        Assert.Equal("feature_module_mismatch", Decide(Finance, "inventory.warehouses").DenyCode);
        Assert.Equal("feature_code_invalid", Decide(Finance, " ").DenyCode);
        Assert.Equal("feature_code_unknown", Decide(Finance, "finance.unknown").DenyCode);
        Assert.Equal("trade_requires_company_scope", Decide(LicenseSubsystemCodes.TradeImport).DenyCode);
        Assert.False(Decide(Sales).Allowed);
    }

    [Fact]
    public async Task IndividualEntitlementDecision_DeniesForeignTenantSubjectInstallationAndCompanyBinding()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, "Dedicated");
        Assert.True((await fixture.ImportAsync(DedicatedPayload())).Success);
        var evaluation = await fixture.EvaluateAsync();
        var tenant = Guid.NewGuid();
        var stored = new StoredAccountingScope(Binding(), InstallationId, tenant);

        EntitlementPolicyEngine.Decision Decide(StoredAccountingScope? scope, Guid? requiredTenant, string? installation) =>
            ModuleAccessPolicy.EvaluateIndividualEntitlement(evaluation, scope, requiredTenant, installation,
                Finance, "finance.budgeting", null, Now, true, "Dedicated");

        Assert.True(Decide(stored, tenant, InstallationId).Allowed);
        Assert.False(Decide(null, tenant, InstallationId).Allowed);
        Assert.False(Decide(stored, null, InstallationId).Allowed);
        Assert.False(Decide(stored, Guid.Empty, InstallationId).Allowed);
        Assert.False(Decide(stored, Guid.NewGuid(), InstallationId).Allowed);
        Assert.False(Decide(stored with { TenantId = Guid.Empty }, tenant, InstallationId).Allowed);
        Assert.False(Decide(stored with { Binding = Binding(OtherPerson) }, tenant, InstallationId).Allowed);
        Assert.False(Decide(stored with { Binding = new AccountingScopeBinding("scope-9999", Person, AccountingScopeKind.Individual) }, tenant, InstallationId).Allowed);
        Assert.False(Decide(stored with { Binding = Binding(kind: AccountingScopeKind.Company) }, tenant, InstallationId).Allowed);
        Assert.False(Decide(stored with { InstallationId = "installation-9999" }, tenant, InstallationId).Allowed);
        Assert.False(Decide(stored, tenant, "installation-9999").Allowed);
        Assert.False(Decide(stored, tenant, null).Allowed);
    }

    [Fact]
    public async Task IndividualEntitlementDecision_EnforcesRuntimeGateAndCloudExpiry()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, "Cloud");
        Assert.True((await fixture.ImportAsync(CloudPayload())).Success);
        var evaluation = await fixture.EvaluateAsync();
        var tenant = Guid.NewGuid();
        var stored = new StoredAccountingScope(Binding(), InstallationId, tenant);

        EntitlementPolicyEngine.Decision Decide(CustomerLicenseRuntimeResult? result, DateTimeOffset now, bool enabled, string mode) =>
            ModuleAccessPolicy.EvaluateIndividualEntitlement(result, stored, tenant, InstallationId,
                Finance, "finance.budgeting", null, now, enabled, mode);

        Assert.True(Decide(evaluation, Now, true, "Cloud").Allowed);
        Assert.Equal("module_subscription_expired", Decide(evaluation, FinanceEnd, true, "Cloud").DenyCode);
        Assert.False(Decide(evaluation, Now, false, "Cloud").Allowed);
        Assert.False(Decide(evaluation, Now, true, "Dedicated").Allowed);
        Assert.False(Decide(null, Now, true, "Cloud").Allowed);
        Assert.False(Decide(CustomerLicenseRuntimeResult.Rejected("license_invalid"), Now, true, "Cloud").Allowed);
    }

    [Fact]
    public async Task IndividualEntitlementDecision_DedicatedSupportExpiryNeverBlocks_ButUnpurchasedAndTradeFeaturesAreDenied()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, "Dedicated");
        Assert.True((await fixture.ImportAsync(DedicatedPayload())).Success);
        var evaluation = await fixture.EvaluateAsync();
        var tenant = Guid.NewGuid();
        var stored = new StoredAccountingScope(Binding(), InstallationId, tenant);

        EntitlementPolicyEngine.Decision Decide(string module, string? feature, DateTimeOffset now, int? count = null) =>
            ModuleAccessPolicy.EvaluateIndividualEntitlement(evaluation, stored, tenant, InstallationId,
                module, feature, count, now, true, "Dedicated");

        // Finance support/updates ended in 2026 and the clock is decades later: Dedicated never blocks on those dates.
        Assert.True(Decide(Finance, null, Now.AddYears(30)).Allowed);
        Assert.True(Decide(Finance, "finance.budgeting", Now.AddYears(30)).Allowed);

        // A cataloged feature of an allocated module that was never allocated to this scope is not entitled.
        Assert.False(Decide(Finance, "finance.cost_centers", Now, 1).Allowed);
        // Trade is never available to an Individual scope, with or without a feature or a count.
        Assert.False(Decide(LicenseSubsystemCodes.TradeImport, null, Now).Allowed);
        Assert.False(Decide(LicenseSubsystemCodes.TradeImport, "finance.budgeting", Now).Allowed);
        // Counts must be valid: a negative request never passes, an over-cap request never passes. A request for
        // zero is within the cap by the shared engine's rule (the same rule the Company path uses).
        Assert.Equal("feature_request_invalid", Decide(Inventory, "inventory.warehouses", Now, -1).DenyCode);
        Assert.Equal("feature_limit_exceeded", Decide(Inventory, "inventory.warehouses", Now, 4).DenyCode);
        Assert.True(Decide(Inventory, "inventory.warehouses", Now, 0).Allowed);
        // The module code itself is never inferred from the feature code.
        Assert.False(Decide(" ", "finance.budgeting", Now).Allowed);
    }

    [Fact]
    public async Task IndividualEntitlementDecision_CloudExpiredModuleDeniesItsFeaturesToo()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, "Cloud");
        Assert.True((await fixture.ImportAsync(CloudPayload())).Success);
        var evaluation = await fixture.EvaluateAsync();
        var tenant = Guid.NewGuid();
        var stored = new StoredAccountingScope(Binding(), InstallationId, tenant);

        EntitlementPolicyEngine.Decision Decide(string module, string? feature, DateTimeOffset now, int? count = null) =>
            ModuleAccessPolicy.EvaluateIndividualEntitlement(evaluation, stored, tenant, InstallationId,
                module, feature, count, now, true, "Cloud");

        var afterFinance = FinanceEnd.AddDays(1);
        Assert.False(Decide(Finance, "finance.budgeting", afterFinance).Allowed);
        Assert.True(Decide(Inventory, "inventory.warehouses", afterFinance, 3).Allowed);
        Assert.False(Decide(Inventory, "inventory.warehouses", InventoryEnd, 3).Allowed);
    }

    [Fact]
    public async Task IndividualEntitlementDecision_NeverTrustsAFabricatedOrPayloadlessRuntimeResult()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, "Dedicated");
        Assert.True((await fixture.ImportAsync(DedicatedPayload())).Success);
        var genuine = await fixture.EvaluateAsync();
        var tenant = Guid.NewGuid();
        var stored = new StoredAccountingScope(Binding(), InstallationId, tenant);

        EntitlementPolicyEngine.Decision Decide(CustomerLicenseRuntimeResult? result, StoredAccountingScope scope) =>
            ModuleAccessPolicy.EvaluateIndividualEntitlement(result, scope, tenant, InstallationId,
                Finance, "finance.budgeting", null, Now, true, "Dedicated");

        Assert.True(Decide(genuine, stored).Allowed);

        // IsUsable can be set by anyone through the public constructor, but without the privately
        // initialized validated payload it must never grant anything.
        var fabricated = new CustomerLicenseRuntimeResult(true, LicenseStatus.Valid, null, "lic-00000003", 3);
        Assert.False(Decide(fabricated, stored).Allowed);

        // A genuine payload that is flagged unusable (for instance after a later rejection) is refused as well.
        Assert.False(Decide(genuine with { IsUsable = false }, stored).Allowed);

        // A stored scope without a binding at all is refused, not defaulted (blank references cannot be
        // constructed: AccountingScopeBinding validates them).
        Assert.False(Decide(genuine, stored with { Binding = null! }).Allowed);
    }

    [Fact]
    public async Task Select_RefusesWrongSubject_WrongInstallation_UnknownScope_AndEmptyInput()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, "Dedicated");
        Assert.True((await fixture.ImportAsync(DedicatedPayload())).Success);
        var evaluation = await fixture.EvaluateAsync();

        Assert.NotNull(CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(evaluation, ScopeRef, Person, InstallationId));
        // confused deputy: the scope exists but belongs to another Subject
        Assert.Null(CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(evaluation, ScopeRef, OtherPerson, InstallationId));
        Assert.Null(CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(evaluation, ScopeRef, Legal, InstallationId));
        Assert.Null(CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(evaluation, ScopeRef, Person, "installation-9999"));
        Assert.Null(CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(evaluation, "scope-9999", Person, InstallationId));
        Assert.Null(CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(evaluation, ScopeRef.ToUpperInvariant(), Person, InstallationId));
        Assert.Null(CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(evaluation, null, Person, InstallationId));
        Assert.Null(CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(evaluation, ScopeRef, " ", InstallationId));
        Assert.Null(CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(evaluation, ScopeRef, Person, null));
        Assert.Null(CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(null, ScopeRef, Person, InstallationId));
    }

    [Fact]
    public async Task Select_RefusesRejectedEvaluation_FlagOff_AndNeverReadsTheDatabaseRow()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, "Dedicated");
        Assert.True((await fixture.ImportAsync(DedicatedPayload())).Success);

        var flagOff = await fixture.WithFlag(false).EvaluateAsync();
        var rejected = CustomerLicenseRuntimeResult.Rejected("license_invalid");

        Assert.False(flagOff.IsUsable);
        Assert.Null(CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(flagOff, ScopeRef, Person, InstallationId));
        Assert.Null(CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(rejected, ScopeRef, Person, InstallationId));
        // the row is in the database but the resolver has no database dependency at all
        Assert.Single(fixture.Database.InstalledLicenses);
        var methods = typeof(CustomerScopeEntitlementResolver).GetMethods(BindingFlags.Public | BindingFlags.Static);
        Assert.DoesNotContain(methods, m => m.GetParameters().Any(p => p.ParameterType == typeof(Data.DatabaseContext)));
    }

    [Fact]
    public async Task Select_V1V2AndCompanyOnlyV3_NeverYieldAScope()
    {
        var v2 = new LicensePayload(2, "lic-00000002", InstallationId, "faranou-accounting", LicensePayload.KindTerm,
            Issued, null, ContractEnd, 30, 1, new LicenseLimits(3, Array.Empty<string>()))
        {
            CompanyEntitlements = new CompanyLicenseEntitlement?[] { new(CompanyRef, [Finance], 5, Array.Empty<LicenseFeatureEntitlement?>()) }
        };
        var v1 = v2 with { FormatVersion = 1, CompanyEntitlements = null };
        var companyOnly = DedicatedPayload() with
        {
            Subjects = new[] { DedicatedPayload().Subjects![0] },
            ScopeEntitlements = null
        };

        foreach (var payload in new[] { v1, v2, companyOnly })
        {
            var result = CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, payload);
            Assert.Null(CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(result, ScopeRef, Person, InstallationId));
        }

        // The Legal/Company path of the very same company+scope payload is unchanged.
        Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(DedicatedPayload(), CompanyRef, Finance, Now).Allowed);
        Assert.True(EntitlementPolicyEngine.EvaluateCompanyV3(DedicatedPayload(), CompanyRef).Allowed);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Evaluate_DisabledFlag_DeploymentMismatch_AndNullLicense_AllDeny()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, "Dedicated");
        Assert.True((await fixture.ImportAsync(DedicatedPayload())).Success);
        var license = Select(await fixture.EvaluateAsync());

        var off = CustomerScopeEntitlementResolver.EvaluateModule(license, Finance, Now, false, "Dedicated");
        var mismatch = CustomerScopeEntitlementResolver.EvaluateModule(license, Finance, Now, true, "Cloud");
        var blank = CustomerScopeEntitlementResolver.EvaluateModule(license, Finance, Now, true, null);
        var missing = CustomerScopeEntitlementResolver.EvaluateModule(null, Finance, Now, true, "Dedicated");
        var featureOff = CustomerScopeEntitlementResolver.EvaluateFeature(license, "finance.budgeting", Now, false, "Dedicated");

        Assert.Equal("payload_structure_invalid", off.DenyCode);
        Assert.Equal("deployment_model_mismatch", mismatch.DenyCode);
        Assert.False(blank.Allowed);
        Assert.Equal("scope_not_entitled", missing.DenyCode);
        Assert.False(featureOff.Allowed);
    }

    [Fact]
    public void ValidatedScopeLicense_CannotBeConstructedOutsideTheResolver()
    {
        var constructors = typeof(ValidatedScopeLicense).GetConstructors(BindingFlags.Public | BindingFlags.Instance);
        Assert.Empty(constructors);
    }

    // ------------------------------------------------------------------ envelope guard (unchanged) regression

    [Fact]
    public async Task EnvelopeGuard_ScopeOnlyPayloadStillRejected_CompanyPlusScopeAccepted()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, "Dedicated");
        var scopeOnly = DedicatedPayload() with
        {
            Subjects = new[] { DedicatedPayload().Subjects![1] },
            CompanyEntitlements = Array.Empty<CompanyLicenseEntitlement?>()
        };

        var rejected = await fixture.ImportAsync(scopeOnly);
        var accepted = await fixture.ImportAsync(DedicatedPayload());

        Assert.Equal("individual_scope_not_supported", rejected.ErrorCode);
        Assert.True(accepted.Success, accepted.ErrorCode);
    }

    // ------------------------------------------------------------------ seats

    [Fact]
    public async Task MaxUsersPerScope_FromTheSignedAllocation_BlocksTheThirdMember()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, "Dedicated");
        Assert.True((await fixture.ImportAsync(DedicatedPayload())).Success);
        var license = Select(await fixture.EvaluateAsync())!;

        var counter = new FixedCounter(0);
        var first = await ScopeSeatPolicy.DecideAsync(license.Binding, license.MaxUsers, counter);
        counter.Count = 1;
        var second = await ScopeSeatPolicy.DecideAsync(license.Binding, license.MaxUsers, counter);
        counter.Count = 2;
        var third = await ScopeSeatPolicy.DecideAsync(license.Binding, license.MaxUsers, counter);

        Assert.True(first.Allowed);
        Assert.True(second.Allowed);
        Assert.False(third.Allowed);
        Assert.Equal("scope_seat_capacity_exceeded", third.DenyCode);
        Assert.Same(license.Binding, counter.LastScope);
    }

    [Theory]
    [InlineData(0, 0, "scope_seat_limit_invalid")]
    [InlineData(-1, 0, "scope_seat_limit_invalid")]
    [InlineData(1, -1, "scope_seat_count_invalid")]
    [InlineData(1, 1, "scope_seat_capacity_exceeded")]
    [InlineData(1, 5, "scope_seat_capacity_exceeded")]
    public void SeatPolicy_FailsClosedOnInvalidCapOrCount(int max, int active, string code)
    {
        var decision = ScopeSeatPolicy.Decide(max, active);

        Assert.False(decision.Allowed);
        Assert.Equal(code, decision.DenyCode);
    }

    [Fact]
    public async Task SeatPolicy_InvalidCap_NeverReadsTheCounter()
    {
        var counter = new FixedCounter(0);
        var decision = await ScopeSeatPolicy.DecideAsync(Binding(), 0, counter);

        Assert.False(decision.Allowed);
        Assert.Equal(0, counter.Calls);
    }

    // ------------------------------------------------------------------ binding guard

    [Fact]
    public void BindingGuard_SameBinding_IsIdempotent_NewIsAllowed()
    {
        var existing = Binding();

        var again = ScopeBindingGuard.EvaluateBinding(existing, Binding());
        var fresh = ScopeBindingGuard.EvaluateBinding(null, Binding());

        Assert.True(again.Allowed);
        Assert.True(again.AlreadyBound);
        Assert.True(fresh.Allowed);
        Assert.False(fresh.AlreadyBound);
    }

    [Fact]
    public void BindingGuard_RejectsSubjectTransfer_KindChange_TenantMismatch()
    {
        var existing = Binding();
        var tenantA = Guid.NewGuid();

        var transfer = ScopeBindingGuard.EvaluateBinding(existing, Binding(subject: OtherPerson));
        var kind = ScopeBindingGuard.EvaluateBinding(existing, Binding(kind: AccountingScopeKind.Company));
        var tenant = ScopeBindingGuard.EvaluateBinding(existing, Binding(), tenantA, Guid.NewGuid());
        var sameTenant = ScopeBindingGuard.EvaluateBinding(existing, Binding(), tenantA, tenantA);

        Assert.Equal(ScopeBindingConflictReason.SubjectTransfer, transfer.Reason);
        Assert.Equal(ScopeBindingConflictReason.KindChange, kind.Reason);
        Assert.Equal(ScopeBindingConflictReason.TenantMismatch, tenant.Reason);
        Assert.All(new[] { transfer, kind, tenant }, d => Assert.Equal("scope_binding_conflict", d.Code));
        Assert.True(sameTenant.Allowed);
    }

    [Fact]
    public void BindingGuard_RejectsReferenceReusedAcrossKinds_CaseInsensitively()
    {
        var incoming = Binding();

        var collision = ScopeBindingGuard.EvaluateReferenceUniqueness(incoming, [CompanyRef, ScopeRef.ToUpperInvariant()]);
        var clean = ScopeBindingGuard.EvaluateReferenceUniqueness(incoming, [CompanyRef, Legal, null]);

        Assert.False(collision.Allowed);
        Assert.Equal(ScopeBindingConflictReason.ReferenceUsedByOtherKind, collision.Reason);
        Assert.True(clean.Allowed);
    }

    [Fact]
    public void Binding_RejectsEmptyReferencesAndUndefinedKind()
    {
        Assert.Throws<ArgumentException>(() => new AccountingScopeBinding(" ", Person, AccountingScopeKind.Individual));
        Assert.Throws<ArgumentException>(() => new AccountingScopeBinding(ScopeRef, "", AccountingScopeKind.Individual));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AccountingScopeBinding(ScopeRef, Person, default));
    }

    // ------------------------------------------------------------------ provisioner (storage-free rules)

    [Fact]
    public async Task Provisioner_IsIdempotent_AndConflictingRebindIsRejectedWithoutWriting()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, "Dedicated");
        Assert.True((await fixture.ImportAsync(DedicatedPayload())).Success);
        var license = Select(await fixture.EvaluateAsync())!;
        var tenant = Guid.NewGuid();
        var store = new InMemoryStore();
        var provisioner = new AccountingScopeProvisioner(store);

        var first = await provisioner.EnsureProvisionedAsync(license, tenant);
        var second = await provisioner.EnsureProvisionedAsync(license, tenant);
        var otherTenant = await provisioner.EnsureProvisionedAsync(license, Guid.NewGuid());
        var noTenant = await provisioner.EnsureProvisionedAsync(license, Guid.Empty);

        Assert.Equal(ScopeBindOutcome.Created, first.Outcome);
        Assert.Equal(ScopeBindOutcome.AlreadyBound, second.Outcome);
        Assert.Equal("scope_binding_conflict", otherTenant.ErrorCode);
        Assert.Equal("scope_binding_conflict", noTenant.ErrorCode);
        Assert.Equal(1, store.Writes);

        // Another store state: same reference already bound to a different Subject / Installation.
        var transferred = new InMemoryStore();
        transferred.Seed(new StoredAccountingScope(Binding(subject: OtherPerson), InstallationId, tenant));
        var otherInstallation = new InMemoryStore();
        otherInstallation.Seed(new StoredAccountingScope(Binding(), "installation-9999", tenant));

        var transferResult = await new AccountingScopeProvisioner(transferred).EnsureProvisionedAsync(license, tenant);
        var installationResult = await new AccountingScopeProvisioner(otherInstallation).EnsureProvisionedAsync(license, tenant);

        Assert.Equal("scope_binding_conflict", transferResult.ErrorCode);
        Assert.Equal("scope_binding_conflict", installationResult.ErrorCode);
        Assert.Equal(0, transferred.Writes + otherInstallation.Writes);
    }

    // ------------------------------------------------------------------ Trade veto

    [Theory]
    [InlineData(AccountingScopeKind.Individual, true)]
    [InlineData(AccountingScopeKind.Individual, false)]
    [InlineData((AccountingScopeKind)0, true)]
    [InlineData((AccountingScopeKind)99, true)]
    public void TradeGuard_DeniesAnyNonCompanyKind_EvenWhenAGenericEntitlementAllows(AccountingScopeKind kind, bool generic)
    {
        Assert.False(TradeScopeGuard.IsTradeAllowed(kind));
        Assert.False(TradeScopeGuard.IsTradeAllowed(kind, generic));
    }

    [Fact]
    public void TradeGuard_Company_IsAllowedOnlyWhenTheGenericDecisionAllows()
    {
        Assert.True(TradeScopeGuard.IsTradeAllowed(AccountingScopeKind.Company));
        Assert.True(TradeScopeGuard.IsTradeAllowed(AccountingScopeKind.Company, true));
        Assert.False(TradeScopeGuard.IsTradeAllowed(AccountingScopeKind.Company, false));
    }

    [Fact]
    public async Task GenericEntitlement_ForAnIndividualScope_NeverOpensTrade_AndOwnershipScopeKeepsCompanyTradeOpen()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, "Dedicated");
        Assert.True((await fixture.ImportAsync(DedicatedPayload())).Success);
        var license = Select(await fixture.EvaluateAsync())!;

        var generic = CustomerScopeEntitlementResolver.EvaluateModule(license, Finance, Now, true, "Dedicated");
        var tradeEntitlement = CustomerScopeEntitlementResolver.EvaluateModule(
            license, LicenseSubsystemCodes.TradeImport, Now, true, "Dedicated");

        Assert.True(generic.Allowed);
        Assert.False(TradeScopeGuard.IsTradeAllowed(license.Binding.Kind, generic.Allowed));
        Assert.False(tradeEntitlement.Allowed);

        var access = new CompanyAccess(Guid.NewGuid(), "c", null, Guid.NewGuid(), "r", "r", Guid.NewGuid());
        var ownership = OwnershipScope.FromVerifiedCompany(access);
        Assert.Equal(AccountingScopeKind.Company, ownership.Kind);
        Assert.True(ownership.AllowsTrade);
    }

    [Fact]
    public void TradeAuthorizationAdapter_AppliesTheScopeKindVeto_BeforeAnyPermissionCheck()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot(), "Server", "Infrastructure", "Trade", "TradeAuthorizationAdapter.cs"));

        Assert.Equal(2, CountOccurrences(source, "FromVerifiedContext(current).AllowsTrade"));
    }

    // ------------------------------------------------------------------ helpers

    private static AccountingScopeBinding Binding(
        string subject = Person, AccountingScopeKind kind = AccountingScopeKind.Individual) =>
        new(ScopeRef, subject, kind);

    private static ValidatedScopeLicense? Select(CustomerLicenseRuntimeResult evaluation)
    {
        Assert.True(evaluation.IsUsable, evaluation.ErrorCode);
        return CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(evaluation, ScopeRef, Person, InstallationId);
    }

    private static EntitlementPolicyEngine.Decision Module(ValidatedScopeLicense? license, string code, DateTimeOffset at) =>
        CustomerScopeEntitlementResolver.EvaluateModule(
            license, code, at, true, license?.DeploymentModel == "cloud" ? "Cloud" : "Dedicated");

    private static EntitlementPolicyEngine.Decision Feature(
        ValidatedScopeLicense? license, string code, DateTimeOffset at, int? count = null) =>
        CustomerScopeEntitlementResolver.EvaluateFeature(
            license, code, at, true, license?.DeploymentModel == "cloud" ? "Cloud" : "Dedicated", count);

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Template.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Template.sln not found.");
    }

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = text.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    private static LicenseModuleTerm Term(string code, DateTimeOffset? support = null) => new(code)
    {
        SupportUntil = support is { } s ? LicenseOptionalDate.At(s) : LicenseOptionalDate.Null,
        UpdatesUntil = support is { } u ? LicenseOptionalDate.At(u) : LicenseOptionalDate.Null
    };

    private static LicenseSubjectEntitlement PersonSubject(string reference, LicenseModuleTerm[] terms) => new(
        reference, LicenseSubjectKinds.Individual, terms.Select(t => t.Code!).ToArray(), terms,
        new LicenseFeatureEntitlement?[]
        {
            new("finance.budgeting", LicenseFeatureValueTypes.Enabled, Enabled: true),
            new("inventory.warehouses", LicenseFeatureValueTypes.MaxCount, MaxCount: 5)
        });

    private static LicensePayload DedicatedPayload() => new(
        3, "lic-00000003", InstallationId, "faranou-accounting", LicensePayload.KindPerpetual,
        Issued, Issued, null, 0, 1, new LicenseLimits(1, Array.Empty<string>()))
    {
        DeploymentModel = LicenseDeploymentModels.Dedicated,
        Subjects = new LicenseSubjectEntitlement?[]
        {
            new(Legal, LicenseSubjectKinds.Legal, [Finance], [Term(Finance)], Array.Empty<LicenseFeatureEntitlement?>()),
            PersonSubject(Person, [Term(Finance, PastSupport), Term(Inventory)])
        },
        CompanyEntitlements = new CompanyLicenseEntitlement?[]
        {
            new(CompanyRef, [Finance], 5, Array.Empty<LicenseFeatureEntitlement?>()) { SubjectReference = Legal }
        },
        ScopeEntitlements = new ScopeLicenseEntitlement?[]
        {
            new(ScopeRef, Person, LicenseScopeKinds.Individual, [Finance, Inventory], 2,
                new LicenseFeatureEntitlement?[]
                {
                    new("finance.budgeting", LicenseFeatureValueTypes.Enabled, Enabled: true),
                    new("inventory.warehouses", LicenseFeatureValueTypes.MaxCount, MaxCount: 3)
                })
        }
    };

    private static LicensePayload CloudPayload()
    {
        var baseline = DedicatedPayload();
        return baseline with
        {
            LicenseKind = LicensePayload.KindTerm,
            ExpiresAtUtc = ContractEnd,
            DeploymentModel = LicenseDeploymentModels.Cloud,
            Subjects = new LicenseSubjectEntitlement?[]
            {
                new(Legal, LicenseSubjectKinds.Legal, [Finance],
                    [new LicenseModuleTerm(Finance) { AccessUntil = LicenseOptionalDate.At(FinanceEnd) }],
                    Array.Empty<LicenseFeatureEntitlement?>()),
                baseline.Subjects![1]! with
                {
                    ModuleTerms = new LicenseModuleTerm?[]
                    {
                        new(Finance) { AccessUntil = LicenseOptionalDate.At(FinanceEnd) },
                        new(Inventory) { AccessUntil = LicenseOptionalDate.At(InventoryEnd) }
                    }
                }
            }
        };
    }

    private sealed class FixedCounter(int count) : IScopeMembershipCounter
    {
        public int Count { get; set; } = count;

        public int Calls { get; private set; }

        public AccountingScopeBinding? LastScope { get; private set; }

        public Task<int> CountActiveMembersAsync(AccountingScopeBinding scope, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastScope = scope;
            return Task.FromResult(Count);
        }
    }

    private sealed class InMemoryStore : IAccountingScopeStore
    {
        private readonly Dictionary<string, StoredAccountingScope> _rows = new(StringComparer.Ordinal);

        public int Writes { get; private set; }

        public void Seed(StoredAccountingScope scope) => _rows[scope.Binding.ScopeReference] = scope;

        public Task<StoredAccountingScope?> FindByReferenceAsync(string scopeReference, CancellationToken cancellationToken = default) =>
            Task.FromResult(_rows.GetValueOrDefault(scopeReference));

        public Task<ScopeBindResult> TryBindAsync(StoredAccountingScope scope, CancellationToken cancellationToken = default)
        {
            Writes++;
            _rows[scope.Binding.ScopeReference] = scope;
            return Task.FromResult(ScopeBindResult.Created());
        }
    }

    private sealed class MutableTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class ChainValidator(LicenseEnvelopeValidator inner) : ICustomerLicenseEnvelopeValidator
    {
        public Task<LicenseValidationResult> ValidateAsync(
            LicenseEnvelope envelope, string localInstallationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(inner.Validate(envelope, localInstallationId));
    }

    private sealed class ValidIdentityProof : IInstallationIdentityProofVerifier
    {
        public Task<InstallationIdentityProofStatus> VerifyAsync(
            Domain.InstallationIdentity identity, CancellationToken cancellationToken = default) =>
            Task.FromResult(InstallationIdentityProofStatus.Valid);
    }

    /// <summary>Real signing chain over an in-memory database (same shape as the v3 enforcement suite).</summary>
    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ECDsa _key;
        private readonly bool _enabled;
        private readonly string _mode;
        private readonly bool _owner;
        private readonly MutableTime _time = new(Now);

        public Fixture(ECDsa key, string mode)
        {
            _key = key;
            _mode = mode;
            _enabled = true;
            _owner = true;
            Database = new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
            Database.InstallationIdentities.Add(new Domain.InstallationIdentity
            {
                InstallationId = InstallationId,
                KeyId = "key-123",
                KeyVersion = 1,
                ProviderName = "Microsoft Platform Crypto Provider",
                AssuranceLevel = Domain.InstallationIdentity.AssuranceHardwareTpm,
                OsInstallationMarkerDigest = new string('a', 64),
                PublicKeyFingerprint = new string('b', 64),
                PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(new byte[] { 1, 2, 3 }),
                State = Domain.InstallationIdentity.StateCurrent
            });
            Database.SaveChanges();
        }

        private Fixture(Fixture root, bool enabled)
        {
            _key = root._key;
            _mode = root._mode;
            _enabled = enabled;
            Database = root.Database;
        }

        public Data.DatabaseContext Database { get; }

        public Fixture WithFlag(bool enabled) => new(this, enabled);

        private LicenseEnvelope Sign(LicensePayload payload)
        {
            var json = CanonicalJson.SerializePayload(payload);
            var signature = _key.SignData(
                Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return new LicenseEnvelope(
                LicenseAlgorithms.CurrentFormatVersion, Kid, LicenseAlgorithms.EcdsaP256Sha256, json, Convert.ToBase64String(signature));
        }

        private ICustomerLicenseEnvelopeValidator Validator() =>
            new ChainValidator(new LicenseEnvelopeValidator(
                new StaticTrustedKeyResolver(
                    [new TrustedPublicKey(Kid, LicenseAlgorithms.EcdsaP256Sha256, _key.ExportSubjectPublicKeyInfo())]),
                new EcdsaP256Sha256Verifier(),
                new LicenseEvaluator(_time),
                new SubjectEntitlementEnforcementPolicy(_enabled, _mode)));

        private IOptions<SubjectEntitlementEnforcementOptions> Flag() =>
            Options.Create(new SubjectEntitlementEnforcementOptions { Enabled = _enabled });

        public Task<CustomerLicenseImportResult> ImportAsync(LicensePayload payload) =>
            new CustomerLicenseImportService(
                Database, Validator(), new ValidIdentityProof(), _time,
                NullLogger<CustomerLicenseImportService>.Instance, Flag())
                .ImportAsync(JsonSerializer.Serialize(Sign(payload), JsonOptions), InstallationId, null);

        public Task<CustomerLicenseRuntimeResult> EvaluateAsync() =>
            new CustomerLicenseRuntimeEvaluator(
                Database, Validator(), NullLogger<CustomerLicenseRuntimeEvaluator>.Instance, Flag())
                .EvaluateCurrentAsync(InstallationId);

        public ValueTask DisposeAsync() => _owner ? Database.DisposeAsync() : ValueTask.CompletedTask;
    }
}
