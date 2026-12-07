using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using Faranou.Licensing.Contracts;
using Xunit;

namespace Licensing.Contracts.Tests;

/// <summary>
/// Characterization tests for the commercial-model rules of D-137 (docs/LICENSING_SUBJECT_ENTITLEMENT_DESIGN.md).
/// They pin behaviour the CURRENT contract already has and that the planned payload v3 must not break:
/// entitlement is keyed by the exact company reference with no inheritance, support/update dates and
/// fiscal periods never decide module rights, and an expired term maps to Restricted independently of support.
/// Payload v3 structural rules are covered in PayloadV3ContractTests; only its Runtime rejection is pinned here.
/// </summary>
public sealed class CommercialModelInvariantTests
{
	private const string Installation = "installation-0001";
	private const string ParentCompany = "company-parent-0001";
	private const string SubsidiaryCompany = "company-subsidiary-0002";

	private static readonly string[] AllModules =
	[
		LicenseSubsystemCodes.Finance,
		LicenseSubsystemCodes.Inventory,
		LicenseSubsystemCodes.Sales,
		LicenseSubsystemCodes.Treasury
	];

	[Theory]
	[InlineData("2026-02-01T00:00:00Z")]
	[InlineData("2100-01-01T00:00:00Z")]
	public void PerpetualLicense_AllPurchasedModulesStayUsable_WhenSupportAndUpdatesHaveLongEnded(string nowUtc)
	{
		// Dedicated rule (B5/D-059 §7): ending support never locks purchased modules.
		var payload = PerpetualV2([Company(ParentCompany, AllModules)]) with
		{
			SupportUntilUtc = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero),
			UpdatesUntilUtc = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero)
		};

		Assert.Equal(LicenseStatus.Valid, Evaluator(nowUtc).Evaluate(payload, Installation));
		foreach (var module in AllModules)
		{
			Assert.True(
				EntitlementPolicyEngine.EvaluateModule(payload, ParentCompany, module).Allowed,
				$"module {module} must stay entitled after support ended");
		}
	}

	[Fact]
	public void ModuleDecisions_DoNotDependOnSupportOrUpdateDates()
	{
		var companies = new[] { Company(ParentCompany, AllModules) };
		var withLongSupport = PerpetualV2(companies) with
		{
			SupportUntilUtc = new DateTimeOffset(2099, 1, 1, 0, 0, 0, TimeSpan.Zero),
			UpdatesUntilUtc = new DateTimeOffset(2099, 1, 1, 0, 0, 0, TimeSpan.Zero)
		};
		var withExpiredSupport = withLongSupport with
		{
			SupportUntilUtc = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero),
			UpdatesUntilUtc = null
		};

		foreach (var module in AllModules)
		{
			Assert.Equal(
				EntitlementPolicyEngine.EvaluateModule(withLongSupport, ParentCompany, module),
				EntitlementPolicyEngine.EvaluateModule(withExpiredSupport, ParentCompany, module));
		}
	}

	[Fact]
	public void ExpiredTermLicense_IsRestricted_EvenWhenSupportDatesAreInTheFuture()
	{
		// Cloud rule basis (B6/D-098): the overall subscription end decides Restricted, not support dates.
		var payload = PerpetualV2([Company(ParentCompany, AllModules)]) with
		{
			LicenseKind = LicensePayload.KindTerm,
			ExpiresAtUtc = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
			GraceDays = 0,
			SupportUntilUtc = new DateTimeOffset(2099, 1, 1, 0, 0, 0, TimeSpan.Zero),
			UpdatesUntilUtc = new DateTimeOffset(2099, 1, 1, 0, 0, 0, TimeSpan.Zero)
		};

		Assert.Equal(LicenseStatus.Restricted, Evaluator("2026-07-01T00:00:00Z").Evaluate(payload, Installation));
	}

	[Fact]
	public void ParentCompanyPurchase_DoesNotEntitleSubsidiary()
	{
		// B3: holding/parent relationship never inherits a license; only the exact reference is entitled.
		var payload = PerpetualV2([Company(ParentCompany, AllModules)]);

		Assert.True(EntitlementPolicyEngine.EvaluateCompany(payload, ParentCompany).Allowed);

		var subsidiary = EntitlementPolicyEngine.EvaluateCompany(payload, SubsidiaryCompany);
		Assert.False(subsidiary.Allowed);
		Assert.Equal("company_not_entitled", subsidiary.DenyCode);

		var subsidiaryModule = EntitlementPolicyEngine.EvaluateModule(payload, SubsidiaryCompany, LicenseSubsystemCodes.Finance);
		Assert.False(subsidiaryModule.Allowed);
		Assert.Equal("company_not_entitled", subsidiaryModule.DenyCode);
	}

	[Theory]
	[InlineData("Company-Parent-0001")]
	[InlineData("company-parent-000")]
	[InlineData("company-parent-0001 ")]
	[InlineData("company-parent")]
	public void CompanyReferenceMatch_IsExactAndCaseSensitive_WithoutPrefixInheritance(string lookalike)
	{
		var payload = PerpetualV2([Company(ParentCompany, AllModules)]);

		Assert.False(EntitlementPolicyEngine.EvaluateCompany(payload, lookalike).Allowed);
	}

	[Fact]
	public void TwoIndependentCompanies_HaveIndependentModulePurchases()
	{
		var payload = PerpetualV2(
		[
			Company(ParentCompany, [LicenseSubsystemCodes.Finance, LicenseSubsystemCodes.Sales]),
			Company(SubsidiaryCompany, [LicenseSubsystemCodes.Treasury])
		]);

		Assert.True(EntitlementPolicyEngine.EvaluateModule(payload, ParentCompany, LicenseSubsystemCodes.Finance).Allowed);
		Assert.True(EntitlementPolicyEngine.EvaluateModule(payload, ParentCompany, LicenseSubsystemCodes.Sales).Allowed);
		Assert.False(EntitlementPolicyEngine.EvaluateModule(payload, ParentCompany, LicenseSubsystemCodes.Treasury).Allowed);

		Assert.True(EntitlementPolicyEngine.EvaluateModule(payload, SubsidiaryCompany, LicenseSubsystemCodes.Treasury).Allowed);
		Assert.False(EntitlementPolicyEngine.EvaluateModule(payload, SubsidiaryCompany, LicenseSubsystemCodes.Finance).Allowed);
		Assert.False(EntitlementPolicyEngine.EvaluateModule(payload, SubsidiaryCompany, LicenseSubsystemCodes.Sales).Allowed);
	}

	[Fact]
	public void PayloadWithNoCompanies_IsStructurallyValid_AndGrantsNoCompanyRights()
	{
		// Characterizes the CURRENT v2 contract only: an explicit empty list is a valid payload that grants nothing,
		// and no company is invented for it. It does NOT model a purchased right held by a Subject without a
		// Company; that needs the v3 contract (design doc section 5) and is not covered here.
		var payload = PerpetualV2([]);

		Assert.Empty(StructuralValidation.ValidatePayload(payload));
		Assert.Equal(LicenseStatus.Valid, Evaluator("2100-01-01T00:00:00Z").Evaluate(payload, Installation));

		var decision = EntitlementPolicyEngine.EvaluateCompany(payload, ParentCompany);
		Assert.False(decision.Allowed);
		Assert.Equal("company_not_entitled", decision.DenyCode);
	}

	[Fact]
	public void LegacyV1Payload_NeverGrantsCompanyScopedRights()
	{
		var v1 = PerpetualV2([Company(ParentCompany, AllModules)]) with
		{
			FormatVersion = LicensePayload.LegacyFormatVersion,
			CompanyEntitlements = null,
			Limits = new LicenseLimits(5, [LicenseSubsystemCodes.Finance])
		};

		Assert.False(EntitlementPolicyEngine.EvaluateModule(v1, ParentCompany, LicenseSubsystemCodes.Finance).Allowed);
	}

	[Fact]
	public void LicensePayloadContract_CarriesNoFiscalPeriodHoldingOrOwnershipFields()
	{
		// B3 and B7: fiscal periods and holding/ownership relations must never become part of an
		// entitlement key, date or inheritance rule. Provisioning-time company metadata is a separate contract.
		string[] forbidden = ["fiscal", "period", "parent", "holding", "subsidiar", "owner", "share"];
		Type[] contracts =
		[
			typeof(LicensePayload),
			typeof(LicenseLimits),
			typeof(CompanyLicenseEntitlement),
			typeof(LicenseFeatureEntitlement)
		];

		foreach (var contract in contracts)
		{
			foreach (var property in contract.GetProperties(BindingFlags.Public | BindingFlags.Instance))
			{
				foreach (var word in forbidden)
				{
					Assert.False(
						property.Name.Contains(word, StringComparison.OrdinalIgnoreCase),
						$"{contract.Name}.{property.Name} must not model '{word}' (D-137 B3/B7).");
				}
			}
		}
	}

	[Fact]
	public void PayloadFormatVersion3_IsParsedButRejectedAtRuntime_UntilEnforcement()
	{
		// Pins the fail-closed compatibility claim of D-137 section 5: v3 can be parsed and validated only by an
		// explicit ValidatePayloadV3 call, while every Runtime/Envelope path still rejects it until Enforcement ships.
		Assert.True(LicensePayload.IsSupportedFormatVersion(LicensePayload.LegacyFormatVersion));
		Assert.True(LicensePayload.IsSupportedFormatVersion(LicensePayload.CurrentFormatVersion));
		Assert.False(LicensePayload.IsSupportedFormatVersion(LicensePayload.SubjectEntitlementFormatVersion));
		Assert.Equal(2, LicensePayload.CurrentFormatVersion);

		var payload = new LicensePayload(
			LicensePayload.SubjectEntitlementFormatVersion,
			"lic-00000030",
			Installation,
			"faranou-accounting",
			LicensePayload.KindPerpetual,
			new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
			null,
			null,
			0,
			1,
			new LicenseLimits(1, Array.Empty<string>()))
		{
			DeploymentModel = LicenseDeploymentModels.Dedicated,
			Subjects = new LicenseSubjectEntitlement?[]
			{
				new("subject-0001", LicenseSubjectKinds.Individual, Array.Empty<string>(), Array.Empty<LicenseModuleTerm?>(), Array.Empty<LicenseFeatureEntitlement?>())
			},
			CompanyEntitlements = Array.Empty<CompanyLicenseEntitlement?>()
		};
		var json = CanonicalJson.SerializePayload(payload);

		// Explicit v3 validation accepts it...
		Assert.True(CanonicalJson.TryParseCanonicalPayloadV3(json, out var parsed, out var parseError), parseError);
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(parsed!));
		// ...the v2 structural validation and Runtime envelope validation reject it.
		Assert.NotEmpty(StructuralValidation.ValidatePayload(parsed!));

		using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var envelope = new LicenseEnvelope(
			LicenseAlgorithms.CurrentFormatVersion,
			"v3-runtime-key",
			LicenseAlgorithms.EcdsaP256Sha256,
			json,
			Convert.ToBase64String(key.SignData(
				System.Text.Encoding.UTF8.GetBytes(json),
				HashAlgorithmName.SHA256,
				DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
		var validator = new LicenseEnvelopeValidator(
			new StaticTrustedKeyResolver(new[]
			{
				new TrustedPublicKey("v3-runtime-key", LicenseAlgorithms.EcdsaP256Sha256, key.ExportSubjectPublicKeyInfo())
			}),
			new EcdsaP256Sha256Verifier(),
			Evaluator("2026-06-01T00:00:00Z"));

		var result = validator.Validate(envelope, Installation);

		Assert.False(result.Success);
		Assert.Equal("payload_structure_invalid", result.ErrorCode);
	}

	private static LicensePayload PerpetualV2(IReadOnlyList<CompanyLicenseEntitlement?> companies) => new(
		LicensePayload.CurrentFormatVersion,
		"lic-00000010",
		Installation,
		"faranou-accounting",
		LicensePayload.KindPerpetual,
		new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
		new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
		null,
		30,
		1,
		new LicenseLimits(5, Array.Empty<string>()))
	{
		CompanyEntitlements = companies
	};

	private static CompanyLicenseEntitlement Company(string reference, IReadOnlyList<string> modules)
		=> new(reference, modules, 10, Array.Empty<LicenseFeatureEntitlement?>());

	private static LicenseEvaluator Evaluator(string nowUtc) => new(new FakeTime(DateTimeOffset.Parse(nowUtc, CultureInfo.InvariantCulture)));

	private sealed class FakeTime(DateTimeOffset now) : TimeProvider
	{
		public override DateTimeOffset GetUtcNow() => now;
	}
}
