using Faranou.Licensing.Contracts;
using Xunit;

namespace Faranou.Licensing.Contracts.Tests;

/// <summary>
/// Regression contract for the Trade entitlement scope (issue #988). The company-level Trade rule
/// is based on D-059 and the v2/v3 license contracts — NOT on D-094, which only defines the opt-in
/// Trade migration execution policy. These tests pin the scope semantics that the provisioning
/// wizard, license issuance and runtime authorization must all share:
/// Trade is granted to a purchasing Company only, never installation-wide, never tenant-wide, and
/// never inherited by a sibling company or an individual accounting scope.
/// </summary>
public sealed class TradeEntitlementScopeContractTests
{
	private const string Trade = LicenseSubsystemCodes.TradeImport;
	private const string CompanyA = "company-0001";
	private const string CompanyB = "company-0002";
	private const string SubjectA = "subject-0001";
	private static readonly DateTimeOffset Issued = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
	private static readonly DateTimeOffset Now = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

	private static LicensePayload V1Payload(params string[] subsystems) =>
		new(LicensePayload.LegacyFormatVersion, "lic-1", "inst-1", "faranou",
			LicensePayload.KindPerpetual, Issued, null, null, 30, 1,
			new LicenseLimits(2, subsystems));

	private static CompanyLicenseEntitlement Company(string reference, params string[] modules) =>
		new(reference, modules, 5, Array.Empty<LicenseFeatureEntitlement?>());

	private static LicensePayload V2Payload(
		IReadOnlyList<CompanyLicenseEntitlement?> companies, IReadOnlyList<string>? legacySubsystems = null) =>
		new(LicensePayload.CurrentFormatVersion, "lic-2", "inst-1", "faranou",
			LicensePayload.KindPerpetual, Issued, null, null, 30, 1,
			new LicenseLimits(2, legacySubsystems ?? Array.Empty<string>()))
		{
			CompanyEntitlements = companies
		};

	private static LicenseModuleTerm DedicatedTradeTerm() =>
		new(Trade)
		{
			SupportUntil = LicenseOptionalDate.Null,
			UpdatesUntil = LicenseOptionalDate.Null
		};

	private static LicenseModuleTerm DedicatedFinanceTerm() =>
		new(LicenseSubsystemCodes.Finance)
		{
			SupportUntil = LicenseOptionalDate.Null,
			UpdatesUntil = LicenseOptionalDate.Null
		};

	/// <summary>
	/// v3 fixture: Subject A purchased Trade + finance; every company allocation is explicit.
	/// </summary>
	private static LicensePayload V3Payload(params CompanyLicenseEntitlement?[] companies) =>
		new(3, "lic-3", "inst-1", "faranou", LicensePayload.KindPerpetual, Issued, Issued, null, 0, 1,
			new LicenseLimits(2, Array.Empty<string>()))
		{
			DeploymentModel = LicenseDeploymentModels.Dedicated,
			Subjects = new LicenseSubjectEntitlement?[]
			{
				new(SubjectA, LicenseSubjectKinds.Legal, [Trade, LicenseSubsystemCodes.Finance],
					[DedicatedTradeTerm(), DedicatedFinanceTerm()], Array.Empty<LicenseFeatureEntitlement?>())
			},
			CompanyEntitlements = companies
		};

	// ---------- v1: Trade can never be installation-wide ----------

	[Fact]
	public void Trade_IsNeverInstallationWide_EvenWhenALegacyListCarriesIt()
	{
		// A corrupted or hand-edited v1 payload may list TRADE_IMPORT; the engine must still deny it
		// so no Tenant/installation-wide Trade entitlement can ever be created.
		var payload = V1Payload(LicenseSubsystemCodes.Finance, Trade);

		var trade = EntitlementPolicyEngine.EvaluateLegacySubsystem(payload, Trade);
		Assert.False(trade.Allowed);
		Assert.Equal("module_code_unknown", trade.DenyCode);

		var finance = EntitlementPolicyEngine.EvaluateLegacySubsystem(payload, LicenseSubsystemCodes.Finance);
		Assert.True(finance.Allowed);
	}

	// ---------- v2: Trade belongs to the purchasing Company ----------

	[Fact]
	public void Trade_IsGrantedOnlyThroughThePurchasingCompanysOwnModules_V2()
	{
		var payload = V2Payload([Company(CompanyA, Trade, LicenseSubsystemCodes.Finance)]);

		Assert.True(EntitlementPolicyEngine.EvaluateModule(payload, CompanyA, Trade).Allowed);
		Assert.True(EntitlementPolicyEngine.EvaluateModule(payload, CompanyA, LicenseSubsystemCodes.Finance).Allowed);
	}

	[Fact]
	public void Trade_DoesNotLeakToSiblingCompanies_V2()
	{
		var payload = V2Payload(
		[
			Company(CompanyA, Trade, LicenseSubsystemCodes.Finance),
			Company(CompanyB, LicenseSubsystemCodes.Finance)
		]);

		Assert.True(EntitlementPolicyEngine.EvaluateModule(payload, CompanyA, Trade).Allowed);

		// Company B bought finance only: no inheritance from Company A, no parent/holding rule.
		var sibling = EntitlementPolicyEngine.EvaluateModule(payload, CompanyB, Trade);
		Assert.False(sibling.Allowed);
		Assert.Equal("module_not_entitled", sibling.DenyCode);
	}

	[Fact]
	public void Trade_IsNotGrantedByInstallationLimitsOrAnUnknownCompany_V2()
	{
		// The legacy installation-wide subsystem list and maxCompanies are never company grants.
		var payload = V2Payload([Company(CompanyA, LicenseSubsystemCodes.Finance)], legacySubsystems: [Trade]);

		Assert.False(EntitlementPolicyEngine.EvaluateModule(payload, CompanyA, Trade).Allowed);
		Assert.False(EntitlementPolicyEngine.EvaluateModule(payload, "company-unknown", Trade).Allowed);

		// An empty entitlement list grants nothing tenant-wide either.
		var empty = V2Payload(Array.Empty<CompanyLicenseEntitlement?>(), legacySubsystems: [Trade]);
		var denied = EntitlementPolicyEngine.EvaluateModule(empty, CompanyA, Trade);
		Assert.False(denied.Allowed);
		Assert.Equal("company_not_entitled", denied.DenyCode);
	}

	// ---------- v3: purchase on the Subject, operational grant via explicit Company allocation ----------

	[Fact]
	public void Trade_IsAllowed_WhenPurchasedBySubjectAndAllocatedToCompany_V3()
	{
		var payload = V3Payload(
			new CompanyLicenseEntitlement(CompanyA, [Trade], 5, []) { SubjectReference = SubjectA });

		Assert.True(EntitlementPolicyEngine.EvaluateCompanyV3(payload, CompanyA).Allowed);
		Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyA, Trade, Now).Allowed);
	}

	[Fact]
	public void Trade_IsDenied_WhenTheCompanyIsNotAllocatedTrade_V3()
	{
		var payload = V3Payload(
			new CompanyLicenseEntitlement(CompanyA, [Trade], 5, []) { SubjectReference = SubjectA },
			new CompanyLicenseEntitlement(CompanyB, [LicenseSubsystemCodes.Finance], 5, []) { SubjectReference = SubjectA });

		Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyA, Trade, Now).Allowed);

		// Sibling company of the same Subject: allocation is per company, nothing is inherited.
		var sibling = EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyB, Trade, Now);
		Assert.False(sibling.Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.ModuleNotAllocatedToCompany, sibling.DenyCode);
	}

	[Fact]
	public void Trade_IsDenied_WhenTheOwningSubjectDidNotPurchaseIt_V3()
	{
		// An allocation can only ever be a subset of the Subject's purchase: a company holding
		// TRADE_IMPORT without the Subject purchase is denied fail-closed.
		var payload = new LicensePayload(3, "lic-3", "inst-1", "faranou", LicensePayload.KindPerpetual,
				Issued, Issued, null, 0, 1, new LicenseLimits(2, Array.Empty<string>()))
		{
			DeploymentModel = LicenseDeploymentModels.Dedicated,
			Subjects = new LicenseSubjectEntitlement?[]
			{
				new(SubjectA, LicenseSubjectKinds.Legal, [LicenseSubsystemCodes.Finance],
					[DedicatedFinanceTerm()], Array.Empty<LicenseFeatureEntitlement?>())
			},
			CompanyEntitlements = new CompanyLicenseEntitlement?[]
			{
				new(CompanyA, [Trade, LicenseSubsystemCodes.Finance], 5, []) { SubjectReference = SubjectA }
			}
		};

		var decision = EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyA, Trade, Now);
		Assert.False(decision.Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.SubjectNotEntitled, decision.DenyCode);
	}

	[Fact]
	public void Trade_IsNeverScopeWide_AnIndividualScopeCannotReceiveTrade_V3()
	{
		// Even when an Individual Subject purchased Trade, an accounting-scope allocation carrying
		// TRADE_IMPORT is vetoed: Trade stays company-level (D-059 / TradeScopeGuard semantics).
		var payload = new LicensePayload(3, "lic-3", "inst-1", "faranou", LicensePayload.KindPerpetual,
				Issued, Issued, null, 0, 1, new LicenseLimits(2, Array.Empty<string>()))
		{
			DeploymentModel = LicenseDeploymentModels.Dedicated,
			Subjects = new LicenseSubjectEntitlement?[]
			{
				new("subject-0002", LicenseSubjectKinds.Individual, [Trade, LicenseSubsystemCodes.Finance],
					[DedicatedTradeTerm(), DedicatedFinanceTerm()], Array.Empty<LicenseFeatureEntitlement?>())
			},
			ScopeEntitlements = new ScopeLicenseEntitlement?[]
			{
				new("scope-0001", "subject-0002", LicenseScopeKinds.Individual, [Trade, LicenseSubsystemCodes.Finance], 3,
					Array.Empty<LicenseFeatureEntitlement?>())
			}
		};

		Assert.True(EntitlementPolicyEngine.EvaluateScopeModuleV3(payload, "scope-0001", LicenseSubsystemCodes.Finance, Now).Allowed);
		var decision = EntitlementPolicyEngine.EvaluateScopeModuleV3(payload, "scope-0001", Trade, Now);
		Assert.False(decision.Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.TradeRequiresCompanyScope, decision.DenyCode);
	}

	[Fact]
	public void Trade_IsDeniedWithoutAnyCompanyAllocation_V3()
	{
		var payload = V3Payload();

		Assert.False(EntitlementPolicyEngine.EvaluateCompanyV3(payload, CompanyA).Allowed);
		Assert.False(EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyA, Trade, Now).Allowed);
		Assert.False(EntitlementPolicyEngine.EvaluateModuleV3(payload, null, Trade, Now).Allowed);
	}
}
