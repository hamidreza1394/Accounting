using System.Security.Cryptography;
using System.Text;
using Faranou.Licensing.Contracts;
using Xunit;

namespace Licensing.Contracts.Tests;

/// <summary>
/// Customer runtime acceptance of payload v3 (D-137 rollout steps 1-4): the envelope validator accepts v3 only
/// when the Customer policy is explicitly enabled. Keys are generated at test time; nothing is a real secret.
/// </summary>
public sealed class SubjectEntitlementEnvelopeValidatorTests
{
	private const string Finance = LicenseSubsystemCodes.Finance;
	private const string Sales = LicenseSubsystemCodes.Sales;
	private const string Installation = "installation-0001";
	private const string Kid = "v3-runtime-key";
	private static readonly DateTimeOffset Issued = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
	private static readonly DateTimeOffset Now = new(2027, 1, 15, 0, 0, 0, TimeSpan.Zero);
	private static readonly DateTimeOffset FinanceEnd = new(2027, 6, 30, 0, 0, 0, TimeSpan.Zero);
	private static readonly DateTimeOffset SalesEnd = new(2027, 12, 1, 0, 0, 0, TimeSpan.Zero);
	private static readonly DateTimeOffset ContractEnd = new(2027, 12, 31, 0, 0, 0, TimeSpan.Zero);

	private static SubjectEntitlementEnforcementPolicy On(string mode) => new(true, mode);

	[Fact]
	public void FlagOff_V3_IsRejectedWithTheHistoricalCode_ForNullAndDisabledPolicy()
	{
		using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var envelope = Sign(CanonicalJson.SerializePayload(Dedicated()), key);

		var withoutPolicy = Validator(key, null, Now).Validate(envelope, Installation);
		var withDisabled = Validator(key, new SubjectEntitlementEnforcementPolicy(false, "Dedicated"), Now).Validate(envelope, Installation);

		Assert.False(withoutPolicy.Success);
		Assert.Equal("payload_structure_invalid", withoutPolicy.ErrorCode);
		Assert.False(withDisabled.Success);
		Assert.Equal("payload_structure_invalid", withDisabled.ErrorCode);
	}

	[Fact]
	public void FlagOn_V1AndV2_BehaveExactlyLikeFlagOff()
	{
		using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var v1 = new LicensePayload(1, "lic-00000001", Installation, "faranou-accounting", LicensePayload.KindPerpetual,
			Issued, null, null, 30, 1, new LicenseLimits(3, [Finance]));
		var v2 = new LicensePayload(2, "lic-00000002", Installation, "faranou-accounting", LicensePayload.KindTerm,
			Issued, null, ContractEnd, 30, 1, new LicenseLimits(3, Array.Empty<string>()))
		{
			CompanyEntitlements = new CompanyLicenseEntitlement?[]
			{
				new("company-0001", [Finance], 5, Array.Empty<LicenseFeatureEntitlement?>())
			}
		};

		foreach (var payload in new[] { v1, v2 })
		{
			var envelope = Sign(CanonicalJson.SerializePayload(payload), key);
			var off = Validator(key, null, Now).Validate(envelope, Installation);
			var on = Validator(key, On("Cloud"), Now).Validate(envelope, Installation);

			Assert.True(off.Success, off.ErrorCode);
			Assert.True(on.Success, on.ErrorCode);
			Assert.Equal(off.Status, on.Status);
		}
	}

	[Fact]
	public void FlagOn_ValidDedicatedV3_IsAccepted_AndExpiredSupportNeverRestricts()
	{
		using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var payload = Dedicated();
		var envelope = Sign(CanonicalJson.SerializePayload(payload), key);
		var farFuture = new DateTimeOffset(2040, 1, 1, 0, 0, 0, TimeSpan.Zero);

		var result = Validator(key, On("Dedicated"), farFuture).Validate(envelope, Installation);

		Assert.True(result.Success, result.ErrorCode);
		Assert.Equal(LicenseStatus.Valid, result.Status);
		// supportUntilUtc of the module is long over, yet access is still allowed (perpetual).
		Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(result.Payload!, "company-0001", Finance, farFuture).Allowed);
	}

	[Fact]
	public void FlagOn_ValidCloudV3_IsAccepted_ModuleExpiryAffectsOnlyThatModule_ContractExpiryRestricts()
	{
		using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var envelope = Sign(CanonicalJson.SerializePayload(Cloud()), key);

		var accepted = Validator(key, On("cloud"), Now).Validate(envelope, Installation);
		Assert.True(accepted.Success, accepted.ErrorCode);
		Assert.Equal(LicenseStatus.Valid, accepted.Status);
		var payload = accepted.Payload!;

		var afterFinance = new DateTimeOffset(2027, 7, 1, 0, 0, 0, TimeSpan.Zero);
		Assert.False(EntitlementPolicyEngine.EvaluateModuleV3(payload, "company-0001", Finance, afterFinance).Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.ModuleSubscriptionExpired,
			EntitlementPolicyEngine.EvaluateModuleV3(payload, "company-0001", Finance, FinanceEnd).DenyCode);
		Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(payload, "company-0001", Sales, afterFinance).Allowed);

		// Whole-contract expiry: no grace in v3, so the licence is Restricted (D-098 gate behaviour applies).
		var afterContract = ContractEnd.AddSeconds(1);
		var restricted = Validator(key, On("Cloud"), afterContract).Validate(envelope, Installation);
		Assert.True(restricted.Success, restricted.ErrorCode);
		Assert.Equal(LicenseStatus.Restricted, restricted.Status);
	}

	[Theory]
	[InlineData("Cloud", true)]
	[InlineData("Dedicated", false)]
	[InlineData(null, false)]
	[InlineData("", false)]
	[InlineData("Hybrid", false)]
	public void FlagOn_DeploymentModelMustMatchConfiguration(string? configured, bool payloadIsDedicated)
	{
		using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var payload = payloadIsDedicated ? Dedicated() : Cloud();
		var envelope = Sign(CanonicalJson.SerializePayload(payload), key);

		var result = Validator(key, new SubjectEntitlementEnforcementPolicy(true, configured), Now).Validate(envelope, Installation);

		Assert.False(result.Success);
		Assert.Equal("deployment_model_mismatch", result.ErrorCode);
	}

	[Fact]
	public void FlagOn_TamperedPayloadUnknownKidAndWrongInstallation_AreRejected()
	{
		using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var json = CanonicalJson.SerializePayload(Dedicated());
		var envelope = Sign(json, key);
		var tampered = envelope with { PayloadJson = json.Replace("\"maxUsers\":25", "\"maxUsers\":99", StringComparison.Ordinal) };
		var foreign = Sign(json, otherKey); // signed by a key the Customer does not trust

		Assert.Equal("signature_invalid", Validator(key, On("Dedicated"), Now).Validate(tampered, Installation).ErrorCode);
		Assert.Equal("signature_invalid", Validator(key, On("Dedicated"), Now).Validate(foreign, Installation).ErrorCode);
		Assert.Equal("evaluation_invalid", Validator(key, On("Dedicated"), Now).Validate(envelope, "installation-9999").ErrorCode);
	}

	[Fact]
	public void FlagOn_SignedButNonCanonicalOrStructurallyInvalidV3_IsRejected()
	{
		using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var json = CanonicalJson.SerializePayload(Dedicated());
		var spaced = json.Replace("\"formatVersion\":3,", "\"formatVersion\": 3,", StringComparison.Ordinal);
		var brokenAllocation = Dedicated() with
		{
			CompanyEntitlements = new CompanyLicenseEntitlement?[]
			{
				new("company-0001", [Finance], 25, Array.Empty<LicenseFeatureEntitlement?>()) { SubjectReference = "subject-unknown" }
			}
		};

		var nonCanonical = Validator(key, On("Dedicated"), Now).Validate(Sign(spaced, key), Installation);
		var invalid = Validator(key, On("Dedicated"), Now)
			.Validate(Sign(CanonicalJson.SerializePayload(brokenAllocation), key), Installation);

		Assert.Equal("payload_not_canonical", nonCanonical.ErrorCode);
		Assert.Equal("payload_v3_structure_invalid", invalid.ErrorCode);
	}

	[Fact]
	public void FlagOn_V3WithoutAnyCompanyAllocation_GrantsNoAccess_IndividualScopeNotSupported()
	{
		using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var individualOnly = Dedicated() with
		{
			Subjects = new LicenseSubjectEntitlement?[]
			{
				new("subject-0003", LicenseSubjectKinds.Individual, [Finance],
					[new LicenseModuleTerm(Finance) { SupportUntil = LicenseOptionalDate.Null, UpdatesUntil = LicenseOptionalDate.Null }],
					Array.Empty<LicenseFeatureEntitlement?>())
			},
			CompanyEntitlements = Array.Empty<CompanyLicenseEntitlement?>()
		};
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(individualOnly));

		var result = Validator(key, On("Dedicated"), Now)
			.Validate(Sign(CanonicalJson.SerializePayload(individualOnly), key), Installation);

		Assert.False(result.Success);
		Assert.Equal("individual_scope_not_supported", result.ErrorCode);
		Assert.False(EntitlementPolicyEngine.EvaluateModuleV3(individualOnly, "company-0001", Finance, Now).Allowed);
	}

	[Fact]
	public void EvaluateSubjectEntitlement_RequiresV3_AndEvaluateStillRejectsV3()
	{
		var evaluator = new LicenseEvaluator(new FakeTime(Now));

		Assert.Equal(LicenseStatus.Valid, evaluator.EvaluateSubjectEntitlement(Dedicated(), Installation));
		Assert.Equal(LicenseStatus.Invalid, evaluator.EvaluateSubjectEntitlement(Dedicated(), "installation-9999"));
		Assert.Equal(LicenseStatus.Invalid, evaluator.EvaluateSubjectEntitlement(Dedicated() with { FormatVersion = 2 }, Installation));
		Assert.Equal(LicenseStatus.Invalid, evaluator.Evaluate(Dedicated(), Installation));
		Assert.False(LicensePayload.IsSupportedFormatVersion(LicensePayload.SubjectEntitlementFormatVersion));
	}

	// ---------- helpers ----------

	private static LicenseEnvelopeValidator Validator(ECDsa key, SubjectEntitlementEnforcementPolicy? policy, DateTimeOffset now)
		=> new(
			new StaticTrustedKeyResolver([new TrustedPublicKey(Kid, LicenseAlgorithms.EcdsaP256Sha256, key.ExportSubjectPublicKeyInfo())]),
			new EcdsaP256Sha256Verifier(),
			new LicenseEvaluator(new FakeTime(now)),
			policy);

	private static LicenseEnvelope Sign(string payloadJson, ECDsa key)
	{
		var signature = key.SignData(
			Encoding.UTF8.GetBytes(payloadJson),
			HashAlgorithmName.SHA256,
			DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
		return new LicenseEnvelope(
			LicenseAlgorithms.CurrentFormatVersion, Kid, LicenseAlgorithms.EcdsaP256Sha256, payloadJson, Convert.ToBase64String(signature));
	}

	private static LicenseModuleTerm DedicatedTerm(string code, DateTimeOffset? supportEnd = null) => new(code)
	{
		SupportUntil = supportEnd is { } end ? LicenseOptionalDate.At(end) : LicenseOptionalDate.Null,
		UpdatesUntil = LicenseOptionalDate.Null
	};

	private static LicensePayload Dedicated() => new(
		3, "lic-00000003", Installation, "faranou-accounting", LicensePayload.KindPerpetual,
		Issued, Issued, null, 0, 1, new LicenseLimits(3, Array.Empty<string>()))
	{
		DeploymentModel = LicenseDeploymentModels.Dedicated,
		Subjects = new LicenseSubjectEntitlement?[]
		{
			new("subject-0001", LicenseSubjectKinds.Legal, [Finance, Sales],
				[DedicatedTerm(Finance, new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero)), DedicatedTerm(Sales)],
				Array.Empty<LicenseFeatureEntitlement?>())
		},
		CompanyEntitlements = new CompanyLicenseEntitlement?[]
		{
			new("company-0001", [Finance, Sales], 25, Array.Empty<LicenseFeatureEntitlement?>()) { SubjectReference = "subject-0001" }
		}
	};

	private static LicensePayload Cloud() => Dedicated() with
	{
		LicenseKind = LicensePayload.KindTerm,
		ExpiresAtUtc = ContractEnd,
		DeploymentModel = LicenseDeploymentModels.Cloud,
		Subjects = new LicenseSubjectEntitlement?[]
		{
			new("subject-0001", LicenseSubjectKinds.Legal, [Finance, Sales],
				[
					new LicenseModuleTerm(Finance) { AccessUntil = LicenseOptionalDate.At(FinanceEnd) },
					new LicenseModuleTerm(Sales) { AccessUntil = LicenseOptionalDate.At(SalesEnd) }
				],
				Array.Empty<LicenseFeatureEntitlement?>())
		}
	};

	private sealed class FakeTime(DateTimeOffset now) : TimeProvider
	{
		public override DateTimeOffset GetUtcNow() => now;
	}
}
