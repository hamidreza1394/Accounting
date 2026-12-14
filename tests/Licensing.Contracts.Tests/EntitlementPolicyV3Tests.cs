using Faranou.Licensing.Contracts;
using Xunit;

namespace Licensing.Contracts.Tests;

/// <summary>
/// D-137 stage 2: pure v3 Policy (Subject, Company allocation, Feature allocation, module term,
/// Dedicated versus Cloud). These tests prove decisions, not the existence of methods. v3 stays rejected at
/// Runtime; see <see cref="CommercialModelInvariantTests"/> and the Server resolver tests.
/// </summary>
public sealed class EntitlementPolicyV3Tests
{
	private const string Finance = LicenseSubsystemCodes.Finance;
	private const string Sales = LicenseSubsystemCodes.Sales;
	private const string Inventory = LicenseSubsystemCodes.Inventory;
	private const string SubjectA = "subject-0001";
	private const string SubjectB = "subject-0002";
	private const string CompanyA = "company-0001";
	private const string CompanyB = "company-0002";
	private static readonly DateTimeOffset Issued = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
	private static readonly DateTimeOffset ContractEnd = new(2027, 12, 31, 0, 0, 0, TimeSpan.Zero);
	private static readonly DateTimeOffset FinanceEnd = new(2027, 6, 30, 0, 0, 0, TimeSpan.Zero);
	private static readonly DateTimeOffset SalesEnd = new(2027, 3, 31, 0, 0, 0, TimeSpan.Zero);
	private static readonly DateTimeOffset Now = new(2027, 1, 15, 0, 0, 0, TimeSpan.Zero);

	// ---------- fixtures ----------

	private static LicenseFeatureEntitlement Budgeting() =>
		new("finance.budgeting", LicenseFeatureValueTypes.Enabled, Enabled: true);

	private static LicenseFeatureEntitlement Warehouses(int max) =>
		new("inventory.warehouses", LicenseFeatureValueTypes.MaxCount, MaxCount: max);

	private static LicenseModuleTerm DedicatedTerm(string code, DateTimeOffset? support = null) => new(code)
	{
		SupportUntil = support is null ? LicenseOptionalDate.Null : LicenseOptionalDate.At(support.Value),
		UpdatesUntil = LicenseOptionalDate.Null
	};

	private static LicenseModuleTerm CloudTerm(string code, DateTimeOffset until) =>
		new(code) { AccessUntil = LicenseOptionalDate.At(until) };

	/// <summary>
	/// Subject A (legal) bought finance + sales (+ budgeting), Subject B (individual) bought inventory.
	/// Company A is allocated finance + budgeting from A; Company B is allocated inventory from B.
	/// </summary>
	private static LicensePayload Dedicated(string supportExpiredFor = "")
	{
		var financeSupport = supportExpiredFor == Finance ? new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero) : (DateTimeOffset?)null;
		return Build(
			LicenseDeploymentModels.Dedicated,
			LicensePayload.KindPerpetual,
			null,
			[
				new LicenseSubjectEntitlement(SubjectA, LicenseSubjectKinds.Legal, [Finance, Sales],
					[DedicatedTerm(Finance, financeSupport), DedicatedTerm(Sales)], [Budgeting()]),
				new LicenseSubjectEntitlement(SubjectB, LicenseSubjectKinds.Individual, [Inventory],
					[DedicatedTerm(Inventory)], [Warehouses(5)])
			]);
	}

	private static LicensePayload Cloud()
		=> Build(
			LicenseDeploymentModels.Cloud,
			LicensePayload.KindTerm,
			ContractEnd,
			[
				new LicenseSubjectEntitlement(SubjectA, LicenseSubjectKinds.Legal, [Finance, Sales],
					[CloudTerm(Finance, FinanceEnd), CloudTerm(Sales, SalesEnd)], [Budgeting()]),
				new LicenseSubjectEntitlement(SubjectB, LicenseSubjectKinds.Individual, [Inventory],
					[CloudTerm(Inventory, ContractEnd)], [Warehouses(5)])
			]);

	private static LicensePayload Build(
		string deployment, string kind, DateTimeOffset? expires, LicenseSubjectEntitlement?[] subjects)
		=> new(3, "lic-00000003", "installation-0001", "faranou-accounting", kind, Issued, Issued, expires, 0, 1,
			new LicenseLimits(3, Array.Empty<string>()))
		{
			DeploymentModel = deployment,
			Subjects = subjects,
			CompanyEntitlements = new CompanyLicenseEntitlement?[]
			{
				new(CompanyA, [Finance], 25, new LicenseFeatureEntitlement?[] { Budgeting() }) { SubjectReference = SubjectA },
				new(CompanyB, [Inventory], 5, new LicenseFeatureEntitlement?[] { Warehouses(2) }) { SubjectReference = SubjectB }
			}
		};

	private static LicensePayload WithCompanies(LicensePayload payload, params CompanyLicenseEntitlement?[] companies)
		=> payload with { CompanyEntitlements = companies };

	[Fact]
	public void Fixtures_AreStructurallyValidV3()
	{
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(Dedicated()));
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(Cloud()));
	}

	// ---------- company and subject allocation ----------

	[Fact]
	public void Company_AllocatedToSubject_IsAllowed()
	{
		Assert.True(EntitlementPolicyEngine.EvaluateCompanyV3(Dedicated(), CompanyA).Allowed);
		Assert.True(EntitlementPolicyEngine.EvaluateCompanyV3(Dedicated(), CompanyB).Allowed);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("  ")]
	[InlineData("company-unknown")]
	[InlineData("COMPANY-0001")]
	public void Company_NotInPayload_IsDenied(string? reference)
	{
		var decision = EntitlementPolicyEngine.EvaluateCompanyV3(Dedicated(), reference);

		Assert.False(decision.Allowed);
		Assert.Equal("company_not_entitled", decision.DenyCode);
	}

	[Fact]
	public void Company_WithoutSubjectReference_IsDeniedAsNotAllocated()
	{
		var payload = WithCompanies(Dedicated(), new CompanyLicenseEntitlement(CompanyA, [Finance], 25, []));

		var decision = EntitlementPolicyEngine.EvaluateCompanyV3(payload, CompanyA);

		Assert.False(decision.Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.CompanyNotAllocatedToSubject, decision.DenyCode);
	}

	[Fact]
	public void Company_PointingAtUnknownSubject_IsDeniedAsNoSubject()
	{
		var payload = WithCompanies(Dedicated(),
			new CompanyLicenseEntitlement(CompanyA, [Finance], 25, []) { SubjectReference = "subject-ghost" });

		var decision = EntitlementPolicyEngine.EvaluateCompanyV3(payload, CompanyA);

		Assert.False(decision.Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.SubjectNotEntitled, decision.DenyCode);
	}

	[Fact]
	public void NoSubjectsAtAll_DeniesEveryCompanyDecision()
	{
		var payload = Dedicated() with { Subjects = Array.Empty<LicenseSubjectEntitlement?>() };

		Assert.Equal(LicensePayloadV3ErrorCodes.SubjectNotEntitled, EntitlementPolicyEngine.EvaluateCompanyV3(payload, CompanyA).DenyCode);
		Assert.Equal(LicensePayloadV3ErrorCodes.SubjectNotEntitled, EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyA, Finance, Now).DenyCode);
		Assert.Equal(LicensePayloadV3ErrorCodes.SubjectNotEntitled, EntitlementPolicyEngine.EvaluateFeatureV3(payload, CompanyA, "finance.budgeting", Now).DenyCode);

		var nullSubjects = Dedicated() with { Subjects = null };
		Assert.False(EntitlementPolicyEngine.EvaluateCompanyV3(nullSubjects, CompanyA).Allowed);
		Assert.False(EntitlementPolicyEngine.EvaluateModuleV3(nullSubjects, CompanyA, Finance, Now).Allowed);
	}

	[Fact]
	public void Subject_IsNeverInheritedBetweenCompanies()
	{
		// Company B is allocated from Subject B only; it can never use what Subject A bought, even though
		// both companies live in the same installation license.
		var payload = Dedicated();

		var decision = EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyB, Finance, Now);

		Assert.False(decision.Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.ModuleNotAllocatedToCompany, decision.DenyCode);
		Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyB, Inventory, Now).Allowed);
	}

	[Fact]
	public void Company_ClaimingModuleItsSubjectNeverBought_IsDeniedFailClosed()
	{
		// Structurally invalid (allocation exceeds purchase); the pure policy still refuses it by itself.
		var payload = WithCompanies(Dedicated(),
			new CompanyLicenseEntitlement(CompanyB, [Inventory, Finance], 5, []) { SubjectReference = SubjectB });

		var decision = EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyB, Finance, Now);

		Assert.False(decision.Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.SubjectNotEntitled, decision.DenyCode);
	}

	// ---------- module decisions ----------

	[Fact]
	public void Module_AllocatedAndPurchased_IsAllowed()
	{
		Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(Dedicated(), CompanyA, Finance, Now).Allowed);
		Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(Cloud(), CompanyA, Finance, Now).Allowed);
	}

	[Fact]
	public void Module_PurchasedBySubjectButNotAllocatedToCompany_IsDenied()
	{
		// Subject A also bought sales, but Company A was only allocated finance.
		var decision = EntitlementPolicyEngine.EvaluateModuleV3(Dedicated(), CompanyA, Sales, Now);

		Assert.False(decision.Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.ModuleNotAllocatedToCompany, decision.DenyCode);
	}

	[Theory]
	[InlineData(null, "module_code_invalid")]
	[InlineData("", "module_code_invalid")]
	[InlineData("accounting-magic", "module_code_unknown")]
	public void Module_InvalidCode_IsDenied(string? code, string expected)
	{
		var decision = EntitlementPolicyEngine.EvaluateModuleV3(Dedicated(), CompanyA, code, Now);

		Assert.False(decision.Allowed);
		Assert.Equal(expected, decision.DenyCode);
	}

	[Fact]
	public void Module_WithoutTerm_IsDenied()
	{
		var payload = Dedicated();
		var subject = payload.Subjects![0]! with { ModuleTerms = [DedicatedTerm(Sales)] };
		payload = payload with { Subjects = [subject, payload.Subjects![1]] };

		var decision = EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyA, Finance, Now);

		Assert.False(decision.Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.ModuleTermMissing, decision.DenyCode);
	}

	// ---------- Dedicated versus Cloud (accessUntilUtc) ----------

	[Fact]
	public void Dedicated_ExpiredSupport_KeepsPerpetualUseRight()
	{
		var payload = Dedicated(supportExpiredFor: Finance);
		var farFuture = new DateTimeOffset(2040, 1, 1, 0, 0, 0, TimeSpan.Zero);

		Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyA, Finance, Now).Allowed);
		Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyA, Finance, farFuture).Allowed);
	}

	[Fact]
	public void Dedicated_AccessUntilPresent_IsDeniedFailClosed()
	{
		var payload = Dedicated();
		var subject = payload.Subjects![0]! with
		{
			ModuleTerms = [CloudTerm(Finance, FinanceEnd), DedicatedTerm(Sales)]
		};
		payload = payload with { Subjects = [subject, payload.Subjects![1]] };

		var decision = EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyA, Finance, Now);

		Assert.False(decision.Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.AccessUntilForbiddenInDedicated, decision.DenyCode);
	}

	[Fact]
	public void Cloud_ModuleActiveBeforeAccessUntil_ExpiredAtAndAfter()
	{
		var payload = Cloud();

		Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyA, Finance, FinanceEnd.AddTicks(-1)).Allowed);

		var atBoundary = EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyA, Finance, FinanceEnd);
		Assert.False(atBoundary.Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.ModuleSubscriptionExpired, atBoundary.DenyCode);
		Assert.False(EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyA, Finance, FinanceEnd.AddDays(1)).Allowed);
	}

	[Fact]
	public void Cloud_OneModuleExpiring_DoesNotAffectOtherModulesOrSubjects()
	{
		// Company A (Subject A) holds finance and sales; sales expires first, finance and Subject B stay active.
		var payload = Cloud();
		payload = WithCompanies(payload,
			new CompanyLicenseEntitlement(CompanyA, [Finance, Sales], 25, []) { SubjectReference = SubjectA },
			new CompanyLicenseEntitlement(CompanyB, [Inventory], 5, []) { SubjectReference = SubjectB });
		var afterSales = SalesEnd.AddDays(1);

		var sales = EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyA, Sales, afterSales);
		Assert.False(sales.Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.ModuleSubscriptionExpired, sales.DenyCode);
		Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyA, Finance, afterSales).Allowed);
		Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyB, Inventory, afterSales).Allowed);
	}

	[Fact]
	public void Cloud_WholeContractExpiry_DeniesEveryModule()
	{
		var payload = Cloud();
		var after = ContractEnd.AddDays(1);

		Assert.Equal(LicensePayloadV3ErrorCodes.ModuleSubscriptionExpired, EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyA, Finance, after).DenyCode);
		Assert.Equal(LicensePayloadV3ErrorCodes.ModuleSubscriptionExpired, EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyB, Inventory, after).DenyCode);
	}

	[Fact]
	public void Cloud_MissingAccessUntil_IsDeniedFailClosed()
	{
		var payload = Cloud();
		var subject = payload.Subjects![0]! with
		{
			ModuleTerms = [new LicenseModuleTerm(Finance), CloudTerm(Sales, SalesEnd)]
		};
		payload = payload with { Subjects = [subject, payload.Subjects![1]] };

		var decision = EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyA, Finance, Now);

		Assert.False(decision.Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.AccessUntilRequiredInCloud, decision.DenyCode);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("hybrid")]
	public void UnknownDeploymentModel_IsDenied(string? deployment)
	{
		var payload = Dedicated() with { DeploymentModel = deployment };

		var decision = EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyA, Finance, Now);

		Assert.False(decision.Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.DeploymentModelInvalid, decision.DenyCode);
	}

	[Fact]
	public void DuplicateCompanyOrSubjectReference_IsDeniedFailClosed()
	{
		var dupCompany = Dedicated() with
		{
			CompanyEntitlements = new CompanyLicenseEntitlement?[]
			{
				new(CompanyA, [Finance], 25, []) { SubjectReference = SubjectA },
				new(CompanyA, [Finance], 25, []) { SubjectReference = SubjectA }
			}
		};
		var baseline = Dedicated();
		var dupSubject = baseline with { Subjects = [baseline.Subjects![0], baseline.Subjects![0], baseline.Subjects![1]] };

		Assert.Equal(LicensePayloadV3ErrorCodes.CompanyReferenceDuplicate, EntitlementPolicyEngine.EvaluateCompanyV3(dupCompany, CompanyA).DenyCode);
		Assert.Equal(LicensePayloadV3ErrorCodes.SubjectReferenceDuplicate, EntitlementPolicyEngine.EvaluateModuleV3(dupSubject, CompanyA, Finance, Now).DenyCode);
	}

	[Fact]
	public void Cloud_AccessUntilPresentWithNullValue_IsDenied()
	{
		var payload = Cloud();
		var subject = payload.Subjects![0]! with
		{
			ModuleTerms = [new LicenseModuleTerm(Finance) { AccessUntil = LicenseOptionalDate.Null }, CloudTerm(Sales, SalesEnd)]
		};
		payload = payload with { Subjects = [subject, payload.Subjects![1]] };

		Assert.Equal(LicensePayloadV3ErrorCodes.AccessUntilRequiredInCloud,
			EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyA, Finance, Now).DenyCode);
	}

	// ---------- feature decisions ----------

	[Fact]
	public void Feature_AllocatedToCompany_IsAllowed()
	{
		Assert.True(EntitlementPolicyEngine.EvaluateFeatureV3(Dedicated(), CompanyA, "finance.budgeting", Now).Allowed);
		Assert.True(EntitlementPolicyEngine.EvaluateFeatureV3(Cloud(), CompanyA, "finance.budgeting", Now).Allowed);
	}

	[Fact]
	public void Feature_PurchasedBySubjectButNotAllocatedToCompany_IsDenied()
	{
		var payload = WithCompanies(Dedicated(),
			new CompanyLicenseEntitlement(CompanyA, [Finance], 25, []) { SubjectReference = SubjectA });

		var decision = EntitlementPolicyEngine.EvaluateFeatureV3(payload, CompanyA, "finance.budgeting", Now);

		Assert.False(decision.Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.FeatureNotAllocatedToCompany, decision.DenyCode);
	}

	[Fact]
	public void Feature_OfAnotherSubject_IsNeverUsableByThisCompany()
	{
		var decision = EntitlementPolicyEngine.EvaluateFeatureV3(Dedicated(), CompanyA, "inventory.warehouses", Now);

		Assert.False(decision.Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.ModuleNotAllocatedToCompany, decision.DenyCode);
	}

	[Fact]
	public void Feature_AllocatedWithoutItsModule_IsDenied()
	{
		var payload = WithCompanies(Dedicated(),
			new CompanyLicenseEntitlement(CompanyA, [], 25, new LicenseFeatureEntitlement?[] { Budgeting() }) { SubjectReference = SubjectA });

		var decision = EntitlementPolicyEngine.EvaluateFeatureV3(payload, CompanyA, "finance.budgeting", Now);

		Assert.False(decision.Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.ModuleNotAllocatedToCompany, decision.DenyCode);
	}

	[Fact]
	public void Feature_ClaimedByCompanyButNeverPurchasedBySubject_IsDenied()
	{
		var payload = Dedicated();
		var subject = payload.Subjects![0]! with { Features = Array.Empty<LicenseFeatureEntitlement?>() };
		payload = payload with { Subjects = [subject, payload.Subjects![1]] };

		var decision = EntitlementPolicyEngine.EvaluateFeatureV3(payload, CompanyA, "finance.budgeting", Now);

		Assert.False(decision.Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.SubjectNotEntitled, decision.DenyCode);
	}

	[Fact]
	public void Feature_InCloud_FollowsItsModuleExpiry()
	{
		var payload = Cloud();

		Assert.True(EntitlementPolicyEngine.EvaluateFeatureV3(payload, CompanyA, "finance.budgeting", FinanceEnd.AddTicks(-1)).Allowed);
		var expired = EntitlementPolicyEngine.EvaluateFeatureV3(payload, CompanyA, "finance.budgeting", FinanceEnd);
		Assert.False(expired.Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.ModuleSubscriptionExpired, expired.DenyCode);
	}

	[Fact]
	public void Feature_MaxCount_UsesTheCompanyAllocationNotTheSubjectPurchase()
	{
		var payload = Dedicated();

		Assert.True(EntitlementPolicyEngine.EvaluateFeatureV3(payload, CompanyB, "inventory.warehouses", Now, requestedCount: 2).Allowed);
		var over = EntitlementPolicyEngine.EvaluateFeatureV3(payload, CompanyB, "inventory.warehouses", Now, requestedCount: 3);
		Assert.False(over.Allowed);
		Assert.Equal("feature_limit_exceeded", over.DenyCode);
	}

	[Fact]
	public void Feature_DisabledOrTypeMismatch_IsDenied()
	{
		var disabled = WithCompanies(Dedicated(),
			new CompanyLicenseEntitlement(CompanyA, [Finance], 25,
				new LicenseFeatureEntitlement?[] { new("finance.budgeting", LicenseFeatureValueTypes.Enabled, Enabled: false) })
			{ SubjectReference = SubjectA });
		var mismatch = WithCompanies(Dedicated(),
			new CompanyLicenseEntitlement(CompanyA, [Finance], 25,
				new LicenseFeatureEntitlement?[] { new("finance.budgeting", LicenseFeatureValueTypes.MaxCount, MaxCount: 1) })
			{ SubjectReference = SubjectA });

		Assert.Equal("feature_disabled", EntitlementPolicyEngine.EvaluateFeatureV3(disabled, CompanyA, "finance.budgeting", Now).DenyCode);
		Assert.Equal("feature_type_mismatch", EntitlementPolicyEngine.EvaluateFeatureV3(mismatch, CompanyA, "finance.budgeting", Now).DenyCode);
	}

	[Fact]
	public void Feature_CompanyValueCannotExceedWhatTheSubjectPurchased()
	{
		var payload = Dedicated();
		var disabledForSubject = payload.Subjects![0]! with
		{
			Features = new LicenseFeatureEntitlement?[] { new("finance.budgeting", LicenseFeatureValueTypes.Enabled, Enabled: false) }
		};
		var lowCap = payload.Subjects![1]! with { Features = new LicenseFeatureEntitlement?[] { Warehouses(1) } };
		payload = payload with { Subjects = [disabledForSubject, lowCap] };

		var enabled = EntitlementPolicyEngine.EvaluateFeatureV3(payload, CompanyA, "finance.budgeting", Now);
		var withinBoth = EntitlementPolicyEngine.EvaluateFeatureV3(payload, CompanyB, "inventory.warehouses", Now, requestedCount: 1);
		var overSubject = EntitlementPolicyEngine.EvaluateFeatureV3(payload, CompanyB, "inventory.warehouses", Now, requestedCount: 2);

		Assert.Equal(LicensePayloadV3ErrorCodes.AllocationExceedsPurchase, enabled.DenyCode);
		Assert.True(withinBoth.Allowed, withinBoth.DenyCode);
		Assert.Equal(LicensePayloadV3ErrorCodes.AllocationExceedsPurchase, overSubject.DenyCode);
	}

	[Theory]
	[InlineData(null, "feature_code_invalid")]
	[InlineData("", "feature_code_invalid")]
	[InlineData("finance.unknown", "feature_code_unknown")]
	public void Feature_InvalidCode_IsDenied(string? code, string expected)
	{
		var decision = EntitlementPolicyEngine.EvaluateFeatureV3(Dedicated(), CompanyA, code, Now);

		Assert.False(decision.Allowed);
		Assert.Equal(expected, decision.DenyCode);
	}

	// ---------- format guard: v1 and v2 behaviour is untouched ----------

	[Fact]
	public void V3Methods_RejectV1AndV2Payloads()
	{
		var v2 = new LicensePayload(2, "lic-1", "installation-0001", "faranou-accounting", LicensePayload.KindTerm,
			Issued, null, ContractEnd, 0, 1, new LicenseLimits(3, Array.Empty<string>()))
		{
			CompanyEntitlements = new CompanyLicenseEntitlement?[] { new(CompanyA, [Finance], 3, []) }
		};
		var v1 = v2 with { FormatVersion = 1, CompanyEntitlements = null };

		foreach (var payload in new[] { v1, v2 })
		{
			var decision = EntitlementPolicyEngine.EvaluateModuleV3(payload, CompanyA, Finance, Now);
			Assert.False(decision.Allowed);
			Assert.Equal("payload_format_v3_required", decision.DenyCode);
			Assert.Equal("payload_format_v3_required", EntitlementPolicyEngine.EvaluateCompanyV3(payload, CompanyA).DenyCode);
			Assert.Equal("payload_format_v3_required", EntitlementPolicyEngine.EvaluateFeatureV3(payload, CompanyA, "finance.budgeting", Now).DenyCode);
		}
	}

	[Fact]
	public void V1AndV2Methods_StillRejectV3Payloads()
	{
		var v3 = Dedicated();

		Assert.Equal("company_not_entitled", EntitlementPolicyEngine.EvaluateCompany(v3, CompanyA).DenyCode);
		Assert.Equal("company_not_entitled", EntitlementPolicyEngine.EvaluateModule(v3, CompanyA, Finance).DenyCode);
		Assert.Equal("company_not_entitled", EntitlementPolicyEngine.EvaluateFeature(v3, CompanyA, "finance.budgeting").DenyCode);
		Assert.False(EntitlementPolicyEngine.EvaluateSeatCapacity(v3, CompanyA, 0).Allowed);
		Assert.Equal("legacy_payload_required", EntitlementPolicyEngine.EvaluateLegacySubsystem(v3, Finance).DenyCode);
	}

	[Fact]
	public void NullPayload_IsDeniedWithoutThrowing()
	{
		Assert.Equal("payload_format_v3_required", EntitlementPolicyEngine.EvaluateModuleV3(null!, CompanyA, Finance, Now).DenyCode);
	}
}
