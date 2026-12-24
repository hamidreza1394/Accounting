using System.Security.Cryptography;
using System.Text;
using Faranou.Licensing.Contracts;
using Xunit;

namespace Licensing.Contracts.Tests;

public sealed class CompanyEntitlementContractTests
{
	[Fact]
	public void PayloadV2_RoundTripsCompanyScopedTradeAndFeatureEntitlements()
	{
		var payload = SampleV2();
		var json = CanonicalJson.SerializePayload(payload);

		Assert.Contains("\"formatVersion\":2", json, StringComparison.Ordinal);
		Assert.Contains("\"modules\":[\"TRADE_IMPORT\",\"finance\",\"inventory\"]", json, StringComparison.Ordinal);
		Assert.True(CanonicalJson.TryParsePayload(json, out var parsed, out var error), error);
		Assert.NotNull(parsed);
		Assert.Equal(2, parsed!.FormatVersion);
		Assert.Equal("company-0001", parsed.CompanyEntitlements![0]!.CompanyReference);
		Assert.Contains(LicenseSubsystemCodes.TradeImport, parsed.CompanyEntitlements[0]!.Modules!);
		Assert.Equal(25, parsed.CompanyEntitlements[0]!.MaxUsers);
		Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), parsed.SupportUntilUtc);
		Assert.Equal(new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero), parsed.UpdatesUntilUtc);
	}

	[Fact]
	public void PayloadV2_ValidEnvelopeAcceptsCompanyScopedTradeEntitlement()
	{
		using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var payload = SampleV2();
		var envelope = Sign(CanonicalJson.SerializePayload(payload), signingKey);
		var validator = CreateValidator(signingKey);

		var result = validator.Validate(envelope, payload.InstallationId);

		Assert.True(result.Success, result.ErrorCode);
		Assert.Contains(
			LicenseSubsystemCodes.TradeImport,
			result.Payload!.CompanyEntitlements![0]!.Modules!);
	}

	[Fact]
	public void PayloadV2_TamperedExactPayloadBytesFailSignatureVerification()
	{
		using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var json = CanonicalJson.SerializePayload(SampleV2());
		var envelope = Sign(json, signingKey);
		var validator = CreateValidator(signingKey);

		var result = validator.Validate(
			envelope with { PayloadJson = json.Replace("TRADE_IMPORT", "treasury", StringComparison.Ordinal) },
			"installation-0001");

		Assert.False(result.Success);
		Assert.Equal("signature_invalid", result.ErrorCode);
	}

	[Fact]
	public void PayloadV2_NonCanonicalJsonIsRejectedEvenWhenItsExactBytesAreSigned()
	{
		using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var canonical = CanonicalJson.SerializePayload(SampleV2());
		var nonCanonical = canonical.Replace("{", "{ ", StringComparison.Ordinal);
		var envelope = Sign(nonCanonical, signingKey);
		var validator = CreateValidator(signingKey);

		var result = validator.Validate(envelope, "installation-0001");

		Assert.False(result.Success);
		Assert.Equal("payload_not_canonical", result.ErrorCode);
	}

	[Fact]
	public void PayloadV2_UnknownJsonPropertiesAreRejected()
	{
		using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var canonical = CanonicalJson.SerializePayload(SampleV2());
		var withUnknownProperty = canonical.Replace(
			"{\"formatVersion\":2,",
			"{\"formatVersion\":2,\"unexpected\":true,",
			StringComparison.Ordinal);
		var envelope = Sign(withUnknownProperty, signingKey);
		var validator = CreateValidator(signingKey);

		var result = validator.Validate(envelope, "installation-0001");

		Assert.False(result.Success);
		Assert.Equal("payload_json_invalid", result.ErrorCode);
	}

	[Fact]
	public void PayloadV1_CanonicalGoldenVectorRemainsUnchanged()
	{
		var json = CanonicalJson.SerializePayload(SampleV1());

		Assert.Equal(
			"{\"formatVersion\":1,\"licenseId\":\"lic-00000001\",\"installationId\":\"installation-0001\",\"productCode\":\"faranou-accounting\",\"licenseKind\":\"perpetual\",\"issuedAtUtc\":\"2026-01-01T00:00:00.0000000+00:00\",\"notBeforeUtc\":\"2026-01-01T00:00:00.0000000+00:00\",\"graceDays\":30,\"sequence\":1,\"limits\":{\"maxCompanies\":5,\"subsystems\":[\"finance\"]}}",
			json);
	}

	[Fact]
	public void PayloadV2_CanonicalGoldenVectorRemainsUnchanged()
	{
		var json = CanonicalJson.SerializePayload(SampleV2());

		Assert.Equal(
			"{\"formatVersion\":2,\"licenseId\":\"lic-00000001\",\"installationId\":\"installation-0001\",\"productCode\":\"faranou-accounting\",\"licenseKind\":\"perpetual\",\"issuedAtUtc\":\"2026-01-01T00:00:00.0000000+00:00\",\"notBeforeUtc\":\"2026-01-01T00:00:00.0000000+00:00\",\"supportUntilUtc\":\"2027-01-01T00:00:00.0000000+00:00\",\"updatesUntilUtc\":\"2027-06-01T00:00:00.0000000+00:00\",\"graceDays\":30,\"sequence\":1,\"limits\":{\"maxCompanies\":2,\"subsystems\":[]},\"companyEntitlements\":[{\"companyReference\":\"company-0001\",\"modules\":[\"TRADE_IMPORT\",\"finance\",\"inventory\"],\"maxUsers\":25,\"features\":[{\"code\":\"finance.analytic_account_levels\",\"type\":\"max_count\",\"maxCount\":4},{\"code\":\"finance.budgeting\",\"type\":\"enabled\",\"enabled\":true},{\"code\":\"inventory.warehouses\",\"type\":\"max_count\",\"maxCount\":8}]}]}",
			json);
	}

	[Fact]
	public void PayloadV2_SignatureGoldenVector_BytesHashIsPinnedAndSignatureVerifiesOverExactBytes()
	{
		// ECDSA signatures are randomized, so the stable signed artifact is the exact UTF-8 byte sequence.
		var json = CanonicalJson.SerializePayload(SampleV2());
		var bytes = CanonicalJson.GetUtf8Bytes(json);

		Assert.Equal(
			"E923EE9B758A72A10C8A744D5C0FB989B14D0EEAA8603C3C8F42B55FC01F527A",
			Convert.ToHexString(SHA256.HashData(bytes)));

		using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var envelope = Sign(json, signingKey);
		Assert.True(new EcdsaP256Sha256Verifier().TryVerify(envelope, signingKey.ExportSubjectPublicKeyInfo(), out _));
		Assert.False(new EcdsaP256Sha256Verifier().TryVerify(
			envelope with { PayloadJson = json + " " }, signingKey.ExportSubjectPublicKeyInfo(), out _));
	}

	[Fact]
	public void PayloadV2_WithDeploymentModel_AppendsOneMemberToTheGoldenVector_AndRoundTrips()
	{
		var without = CanonicalJson.SerializePayload(SampleV2());

		var json = CanonicalJson.SerializePayload(SampleV2() with { DeploymentModel = LicenseDeploymentModels.Dedicated });

		Assert.Equal(without[..^1] + ",\"deploymentModel\":\"dedicated\"}", json);
		Assert.True(CanonicalJson.TryParsePayload(json, out var parsed, out var error), error);
		Assert.Equal(LicenseDeploymentModels.Dedicated, parsed!.DeploymentModel);
		Assert.Empty(StructuralValidation.ValidatePayload(parsed));
		Assert.Equal(json, CanonicalJson.SerializePayload(parsed));
		using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var result = new LicenseEnvelopeValidator(
			new StaticTrustedKeyResolver([new TrustedPublicKey("kid-0001", LicenseAlgorithms.EcdsaP256Sha256,
				signingKey.ExportSubjectPublicKeyInfo())]),
			new EcdsaP256Sha256Verifier(), new LicenseEvaluator(TimeProvider.System))
			.Validate(Sign(json, signingKey) with { Kid = "kid-0001" }, parsed.InstallationId);
		Assert.True(result.Success, result.ErrorCode);
	}

	[Theory]
	[InlineData("\"Dedicated\"", "payload_structure_invalid")]
	[InlineData("\"hybrid\"", "payload_structure_invalid")]
	[InlineData("\"\"", "payload_structure_invalid")]
	[InlineData("null", "payload_not_canonical")]
	[InlineData("1", "payload_json_invalid")]
	public void PayloadV2_WithAnUnknownDeploymentModel_FailsClosed(string value, string expected)
	{
		var json = CanonicalJson.SerializePayload(SampleV2());
		json = json[..^1] + ",\"deploymentModel\":" + value + "}";
		using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

		var result = new LicenseEnvelopeValidator(
			new StaticTrustedKeyResolver([new TrustedPublicKey("kid-0001", LicenseAlgorithms.EcdsaP256Sha256,
				signingKey.ExportSubjectPublicKeyInfo())]),
			new EcdsaP256Sha256Verifier(), new LicenseEvaluator(TimeProvider.System))
			.Validate(Sign(json, signingKey) with { Kid = "kid-0001" }, "installation-0001");

		Assert.False(result.Success);
		Assert.Equal(expected, result.ErrorCode);
	}

	[Theory]
	[InlineData("Dedicated", "Dedicated", "cloud")]
	[InlineData(null, "Dedicated", "cloud")]
	[InlineData("Cloud", "Cloud", "dedicated")]
	public void PayloadV2_DeploymentModelMustAgreeWithTheHost(string? expected, string host, string signed)
	{
		var payload = SampleV2() with { DeploymentModel = signed };
		payload = payload with
		{
			LicenseKind = signed == "cloud" ? LicensePayload.KindTerm : LicensePayload.KindPerpetual,
			ExpiresAtUtc = signed == "cloud" ? DateTimeOffset.UtcNow.AddDays(100) : null
		};

		var structural = StructuralValidation.ValidatePayload(payload);
		Assert.Empty(structural);
		Assert.Equal(LicensePayloadV3ErrorCodes.DeploymentModelMismatch,
			ValidateOnHost(payload, new SubjectEntitlementEnforcementPolicy(false, expected) { HostDeploymentModel = host }).ErrorCode);
		// Outside a host (tools) nothing is compared.
		Assert.True(ValidateOnHost(payload, SubjectEntitlementEnforcementPolicy.Disabled).Success);
	}

	[Theory]
	[InlineData("dedicated", LicensePayload.KindTerm)]
	[InlineData("cloud", LicensePayload.KindPerpetual)]
	public void PayloadV2_DeploymentModelAndLicenseKindMustMatch(string model, string kind)
	{
		var payload = SampleV2() with
		{
			DeploymentModel = model,
			LicenseKind = kind,
			ExpiresAtUtc = kind == LicensePayload.KindTerm ? DateTimeOffset.UtcNow.AddDays(100) : null
		};

		Assert.Contains("deploymentModel does not match licenseKind", StructuralValidation.ValidatePayload(payload));
	}

	[Theory]
	[InlineData(null, "dedicated", true)]
	[InlineData("dedicated", "dedicated", true)]
	[InlineData("dedicated", null, false)]
	public void RevisionRules_DeploymentModelIsNeverLostOrChanged(string? current, string? next, bool allowed)
	{
		var installed = SampleV2() with { DeploymentModel = current };
		var successor = installed with { Sequence = installed.Sequence + 1, DeploymentModel = next };

		var result = LicenseRevisionRules.TryValidateSuccessor(installed, successor, out var error);

		Assert.True(result == allowed, error);
		if (!allowed)
			Assert.Equal(LicensePayloadV3ErrorCodes.DeploymentModelChanged, error);
	}

	private static LicenseValidationResult ValidateOnHost(LicensePayload payload, SubjectEntitlementEnforcementPolicy policy)
	{
		using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		return new LicenseEnvelopeValidator(
			new StaticTrustedKeyResolver([new TrustedPublicKey("kid-0001", LicenseAlgorithms.EcdsaP256Sha256,
				signingKey.ExportSubjectPublicKeyInfo())]),
			new EcdsaP256Sha256Verifier(), new LicenseEvaluator(TimeProvider.System), policy)
			.Validate(Sign(CanonicalJson.SerializePayload(payload), signingKey) with { Kid = "kid-0001" }, payload.InstallationId);
	}

	[Fact]
	public void PayloadV1_IgnoresFieldsIntroducedByV2ToPreserveLegacyParsing()
	{
		var legacy = CanonicalJson.SerializePayload(SampleV1());
		var withV2OnlyFields = legacy.Replace(
			"\"graceDays\":30",
			"\"supportUntilUtc\":{\"bad\":true},\"updatesUntilUtc\":123,\"companyEntitlements\":{\"bad\":true},\"graceDays\":30",
			StringComparison.Ordinal);

		Assert.True(CanonicalJson.TryParsePayload(withV2OnlyFields, out var parsed, out var error), error);
		Assert.NotNull(parsed);
		Assert.Null(parsed!.SupportUntilUtc);
		Assert.Null(parsed.UpdatesUntilUtc);
		Assert.Null(parsed.CompanyEntitlements);
		Assert.Empty(StructuralValidation.ValidatePayload(parsed));
	}

	[Fact]
	public void PayloadV1_CannotGrantTradeImportThroughLegacyGlobalSubsystems()
	{
		var payload = SampleV1() with
		{
			Limits = new LicenseLimits(5, new[] { LicenseSubsystemCodes.TradeImport })
		};

		Assert.Contains(
			StructuralValidation.ValidatePayload(payload),
			error => error.Contains("unsupported subsystem code", StringComparison.Ordinal));
	}

	[Fact]
	public void PayloadV2_RejectsUnknownCompanyModule()
	{
		var payload = SampleV2() with
		{
			CompanyEntitlements = new[]
			{
				SampleCompany() with { Modules = new[] { "finance", "future-module" } }
			}
		};

		Assert.Contains(
			StructuralValidation.ValidatePayload(payload),
			error => error.Contains("unsupported company module code", StringComparison.Ordinal));
	}

	[Fact]
	public void PayloadV2_RejectsUnknownFeatureCode()
	{
		var payload = SampleV2() with
		{
			CompanyEntitlements = new[]
			{
				SampleCompany() with
				{
					Features = new[]
					{
						new LicenseFeatureEntitlement("finance.unknown_feature", LicenseFeatureValueTypes.Enabled, Enabled: true)
					}
				}
			}
		};

		Assert.Contains(
			StructuralValidation.ValidatePayload(payload),
			error => error.Contains("unsupported feature code", StringComparison.Ordinal));
	}

	[Fact]
	public void PayloadV2_RejectsFeatureTypeThatDoesNotMatchCatalog()
	{
		var payload = SampleV2() with
		{
			CompanyEntitlements = new[]
			{
				SampleCompany() with
				{
					Features = new[]
					{
						new LicenseFeatureEntitlement(
							"finance.budgeting",
							LicenseFeatureValueTypes.MaxCount,
							MaxCount: 3)
					}
				}
			}
		};

		Assert.Contains(
			StructuralValidation.ValidatePayload(payload),
			error => error.Contains("feature value type does not match catalog", StringComparison.Ordinal));
	}

	[Fact]
	public void PayloadV2_RejectsMalformedTypedFeatureUnion()
	{
		var payload = SampleV2() with
		{
			CompanyEntitlements = new[]
			{
				SampleCompany() with
				{
					Features = new[]
					{
						new LicenseFeatureEntitlement(
							"finance.budgeting",
							LicenseFeatureValueTypes.Enabled,
							Enabled: true,
							MaxCount: 2)
					}
				}
			}
		};

		Assert.Contains(
			StructuralValidation.ValidatePayload(payload),
			error => error.Contains("enabled feature value is invalid", StringComparison.Ordinal));
	}

	[Fact]
	public void PayloadV2_RejectsDuplicateCompanyModuleAndFeatureEntries()
	{
		var duplicateCompany = SampleV2() with
		{
			CompanyEntitlements = new[] { SampleCompany(), SampleCompany() }
		};
		var duplicateModule = SampleV2() with
		{
			CompanyEntitlements = new[]
			{
				SampleCompany() with { Modules = new[] { "finance", "finance" } }
			}
		};
		var duplicateFeature = SampleV2() with
		{
			CompanyEntitlements = new[]
			{
				SampleCompany() with
				{
					Features = new[]
					{
						new LicenseFeatureEntitlement("finance.budgeting", LicenseFeatureValueTypes.Enabled, Enabled: true),
						new LicenseFeatureEntitlement("finance.budgeting", LicenseFeatureValueTypes.Enabled, Enabled: false)
					}
				}
			}
		};

		Assert.Contains(StructuralValidation.ValidatePayload(duplicateCompany), e => e.Contains("duplicate company reference", StringComparison.Ordinal));
		Assert.Contains(StructuralValidation.ValidatePayload(duplicateModule), e => e.Contains("duplicate company module code", StringComparison.Ordinal));
		Assert.Contains(StructuralValidation.ValidatePayload(duplicateFeature), e => e.Contains("duplicate feature code", StringComparison.Ordinal));
	}

	[Fact]
	public void PayloadV2_RejectsCompanyEntitlementsAboveInstallationLimit()
	{
		var payload = SampleV2() with
		{
			Limits = new LicenseLimits(1, Array.Empty<string>()),
			CompanyEntitlements = new[]
			{
				SampleCompany(),
				SampleCompany() with { CompanyReference = "company-0002" }
			}
		};

		Assert.Contains(
			StructuralValidation.ValidatePayload(payload),
			error => error.Contains("company entitlements exceed maxCompanies", StringComparison.Ordinal));
	}

	[Fact]
	public void PayloadV2_RequiresCompanyScopedEntitlementsAndNoGlobalSubsystems()
	{
		var missingCompanies = SampleV2() with { CompanyEntitlements = null };
		var globalSubsystems = SampleV2() with
		{
			Limits = new LicenseLimits(2, new[] { "finance" })
		};

		Assert.Contains(
			StructuralValidation.ValidatePayload(missingCompanies),
			error => error.Contains("companyEntitlements is required", StringComparison.Ordinal));
		Assert.Contains(
			StructuralValidation.ValidatePayload(globalSubsystems),
			error => error.Contains("installation-wide subsystems", StringComparison.Ordinal));
	}

	[Fact]
	public void PayloadV2_RequiresPositiveCompanySeatLimitAndEntitledModuleForFeature()
	{
		var noSeats = SampleV2() with
		{
			CompanyEntitlements = new[] { SampleCompany() with { MaxUsers = 0 } }
		};
		var missingFeatureModule = SampleV2() with
		{
			CompanyEntitlements = new[]
			{
				SampleCompany() with
				{
					Modules = new[] { "sales" },
					Features = new[]
					{
						new LicenseFeatureEntitlement(
							"finance.budgeting",
							LicenseFeatureValueTypes.Enabled,
							Enabled: true)
					}
				}
			}
		};

		Assert.Contains(
			StructuralValidation.ValidatePayload(noSeats),
			error => error.Contains("company maxUsers is out of range", StringComparison.Ordinal));
		Assert.Contains(
			StructuralValidation.ValidatePayload(missingFeatureModule),
			error => error.Contains("feature module is not entitled", StringComparison.Ordinal));
	}

	[Fact]
	public void RevisionRules_AcceptHigherSequenceForSameLicenseAndInstallation()
	{
		var current = SampleV1();
		var candidate = SampleV2() with
		{
			Sequence = 2,
			LicenseId = current.LicenseId,
			InstallationId = current.InstallationId,
			ProductCode = current.ProductCode
		};

		Assert.True(LicenseRevisionRules.TryValidateSuccessor(current, candidate, out var error));
		Assert.Null(error);
	}

	[Theory]
	[InlineData(1, 1)]
	[InlineData(2, 1)]
	public void RevisionRules_RejectReplayAndLowerSequence(int currentSequence, int candidateSequence)
	{
		var current = SampleV1() with { Sequence = currentSequence };
		var candidate = SampleV1() with { Sequence = candidateSequence };

		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, candidate, out var error));
		Assert.Equal("sequence_not_increasing", error);
	}

	[Fact]
	public void RevisionRules_RejectLicenseOrInstallationReplacement()
	{
		var current = SampleV1();
		var changedLicense = current with { LicenseId = "lic-00000002", Sequence = 2 };
		var changedInstallation = current with { InstallationId = "installation-0002", Sequence = 2 };

		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, changedLicense, out var licenseError));
		Assert.Equal("license_id_changed", licenseError);
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, changedInstallation, out var installationError));
		Assert.Equal("installation_id_changed", installationError);
	}

	[Fact]
	public void RevisionRules_RejectPayloadFormatDowngrade()
	{
		var current = SampleV2();
		var candidate = SampleV1() with
		{
			LicenseId = current.LicenseId,
			InstallationId = current.InstallationId,
			ProductCode = current.ProductCode,
			Sequence = current.Sequence + 1
		};

		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, candidate, out var error));
		Assert.Equal("payload_format_downgrade", error);
	}

	[Fact]
	public void RevisionRules_AllowV1ToV2_ToIntroduceCompanyReferencesForTheFirstTime()
	{
		var current = SampleV1();
		var candidate = SampleV2WithCompanies("company-0001", "company-0002") with
		{
			Sequence = 2,
			LicenseId = current.LicenseId,
			InstallationId = current.InstallationId,
			ProductCode = current.ProductCode
		};

		Assert.True(LicenseRevisionRules.TryValidateSuccessor(current, candidate, out var error), error);
		Assert.Null(error);
	}

	[Fact]
	public void RevisionRules_AllowV2ToV2_WhenCompanyReferencesAreIdentical()
	{
		var current = SampleV2WithCompanies("company-0001", "company-0002");
		var candidate = current with
		{
			Sequence = current.Sequence + 1,
			CompanyEntitlements = new[]
			{
				SampleCompany("company-0001") with { MaxUsers = 40 },
				SampleCompany("company-0002")
			}
		};

		Assert.True(LicenseRevisionRules.TryValidateSuccessor(current, candidate, out var error), error);
		Assert.Null(error);
	}

	[Fact]
	public void RevisionRules_AllowV2ToV2_WhenOnlyEntitlementOrderDiffers()
	{
		var current = SampleV2WithCompanies("company-0001", "company-0002");
		var candidate = current with
		{
			Sequence = current.Sequence + 1,
			CompanyEntitlements = new[] { SampleCompany("company-0002"), SampleCompany("company-0001") }
		};

		Assert.True(LicenseRevisionRules.TryValidateSuccessor(current, candidate, out var error), error);
		Assert.Null(error);
	}

	[Fact]
	public void RevisionRules_RejectV2ToV2_WhenACompanyReferenceIsChanged()
	{
		var current = SampleV2WithCompanies("company-0001");
		var candidate = SampleV2WithCompanies("company-9999") with { Sequence = current.Sequence + 1 };

		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, candidate, out var error));
		Assert.Equal("company_references_changed", error);
	}

	[Fact]
	public void RevisionRules_RejectV2ToV2_WhenACompanyIsRemoved()
	{
		var current = SampleV2WithCompanies("company-0001", "company-0002");
		var candidate = SampleV2WithCompanies("company-0001") with { Sequence = current.Sequence + 1 };

		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, candidate, out var error));
		Assert.Equal("company_references_changed", error);
	}

	[Fact]
	public void RevisionRules_RejectV2ToV2_WhenACompanyReferenceIsReplacedByANewOne()
	{
		var current = SampleV2WithCompanies("company-0001", "company-0002");
		var candidate = SampleV2WithCompanies("company-0001", "company-0003") with
		{
			Sequence = current.Sequence + 1
		};

		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, candidate, out var error));
		Assert.Equal("company_references_changed", error);
	}

	[Fact]
	public void RevisionRules_RejectV2ToV2_WhenACompanyReferenceIsAdded()
	{
		var current = SampleV2WithCompanies("company-0001");
		var candidate = SampleV2WithCompanies("company-0001", "company-0002") with
		{
			Sequence = current.Sequence + 1
		};

		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, candidate, out var error));
		Assert.Equal("company_references_changed", error);
	}

	[Theory]
	[InlineData("duplicate")]
	[InlineData("invalid")]
	public void RevisionRules_RejectV2ToV2_WhenCandidateHasDuplicateOrInvalidCompanyReference(string defect)
	{
		var current = SampleV2WithCompanies("company-0001", "company-0002");
		var candidate = (defect == "duplicate"
			? SampleV2WithCompanies("company-0001", "company-0001")
			: SampleV2WithCompanies("company-0001", "x")) with { Sequence = current.Sequence + 1 };

		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, candidate, out var error));
		Assert.Equal("candidate_payload_invalid", error);
	}

	[Fact]
	public void RevisionRules_FailClosed_WhenCurrentV2PayloadHasNoEntitlementList()
	{
		var current = SampleV2() with { CompanyEntitlements = null };
		var candidate = SampleV2() with { Sequence = current.Sequence + 1 };

		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, candidate, out var error));
		Assert.Equal("current_payload_invalid", error);
	}

	[Fact]
	public void RevisionRules_FailClosed_WhenCurrentV2PayloadHasNullOrInvalidEntitlementEntry()
	{
		var withNullEntry = SampleV2() with
		{
			CompanyEntitlements = new CompanyLicenseEntitlement?[] { null }
		};
		var withInvalidReference = SampleV2WithCompanies("x");
		var candidate = SampleV2() with { Sequence = 2 };

		Assert.False(LicenseRevisionRules.TryValidateSuccessor(withNullEntry, candidate, out var nullEntryError));
		Assert.Equal("current_payload_invalid", nullEntryError);
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(withInvalidReference, candidate, out var invalidError));
		Assert.Equal("current_payload_invalid", invalidError);
	}

	[Fact]
	public void RevisionRules_V1ToV1_IsUnaffectedByCompanyReferenceRule()
	{
		var current = SampleV1();
		var candidate = SampleV1() with { Sequence = 2, Limits = new LicenseLimits(9, new[] { "finance" }) };

		Assert.True(LicenseRevisionRules.TryValidateSuccessor(current, candidate, out var error), error);
		Assert.Null(error);
	}

	[Fact]
	public void RevisionRules_ExistingErrorCodesKeepPrecedenceOverCompanyReferenceRule()
	{
		var current = SampleV2WithCompanies("company-0001");
		var replayWithChangedReference = SampleV2WithCompanies("company-9999");
		var changedLicenseAndReference = SampleV2WithCompanies("company-9999") with
		{
			LicenseId = "lic-00000002",
			Sequence = current.Sequence + 1
		};

		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, replayWithChangedReference, out var replayError));
		Assert.Equal("sequence_not_increasing", replayError);
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, changedLicenseAndReference, out var licenseError));
		Assert.Equal("license_id_changed", licenseError);
	}

	private static LicenseEnvelopeValidator CreateValidator(ECDsa signingKey)
	{
		var resolver = new StaticTrustedKeyResolver(new[]
		{
			new TrustedPublicKey(
				"company-entitlement-key",
				LicenseAlgorithms.EcdsaP256Sha256,
				signingKey.ExportSubjectPublicKeyInfo())
		});
		return new LicenseEnvelopeValidator(
			resolver,
			new EcdsaP256Sha256Verifier(),
			new LicenseEvaluator(TimeProvider.System));
	}

	private static LicenseEnvelope Sign(string payloadJson, ECDsa signingKey)
	{
		var signature = signingKey.SignData(
			Encoding.UTF8.GetBytes(payloadJson),
			HashAlgorithmName.SHA256,
			DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
		return new LicenseEnvelope(
			LicenseAlgorithms.CurrentFormatVersion,
			"company-entitlement-key",
			LicenseAlgorithms.EcdsaP256Sha256,
			payloadJson,
			Convert.ToBase64String(signature));
	}

	private static LicensePayload SampleV1() => new(
		LicensePayload.LegacyFormatVersion,
		"lic-00000001",
		"installation-0001",
		"faranou-accounting",
		LicensePayload.KindPerpetual,
		new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
		new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
		null,
		30,
		1,
		new LicenseLimits(5, new[] { "finance" }));

	private static LicensePayload SampleV2() => SampleV1() with
	{
		FormatVersion = LicensePayload.CurrentFormatVersion,
		Limits = new LicenseLimits(2, Array.Empty<string>()),
		CompanyEntitlements = new[] { SampleCompany() },
		SupportUntilUtc = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero),
		UpdatesUntilUtc = new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero)
	};

	private static LicensePayload SampleV2WithCompanies(params string[] references) => SampleV2() with
	{
		CompanyEntitlements = references.Select(reference => SampleCompany(reference)).ToArray()
	};

	private static CompanyLicenseEntitlement SampleCompany(string reference = "company-0001") => new(
		reference,
		new[] { LicenseSubsystemCodes.TradeImport, LicenseSubsystemCodes.Finance, LicenseSubsystemCodes.Inventory },
		25,
		new LicenseFeatureEntitlement?[]
		{
			new("finance.analytic_account_levels", LicenseFeatureValueTypes.MaxCount, MaxCount: 4),
			new("finance.budgeting", LicenseFeatureValueTypes.Enabled, Enabled: true),
			new("inventory.warehouses", LicenseFeatureValueTypes.MaxCount, MaxCount: 8)
		});
}
