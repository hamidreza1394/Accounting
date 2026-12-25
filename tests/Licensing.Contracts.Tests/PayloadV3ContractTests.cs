using System.Security.Cryptography;
using System.Text;
using Faranou.Licensing.Contracts;
using Xunit;

namespace Licensing.Contracts.Tests;

/// <summary>
/// Structural contract of payload v3 (D-137, design section 5). v3 is parsed and validated only by explicit calls;
/// it is not enabled at Runtime (see CommercialModelInvariantTests).
/// </summary>
public sealed class PayloadV3ContractTests
{
	private const string Finance = LicenseSubsystemCodes.Finance;
	private const string Sales = LicenseSubsystemCodes.Sales;
	private const string Inventory = LicenseSubsystemCodes.Inventory;
	private const string SubjectA = "subject-0001";
	private const string SubjectB = "subject-0002";
	private static readonly DateTimeOffset Issued = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
	private static readonly DateTimeOffset ContractEnd = new(2027, 12, 31, 0, 0, 0, TimeSpan.Zero);
	private static readonly DateTimeOffset AccessEnd = new(2027, 6, 30, 0, 0, 0, TimeSpan.Zero);

	private const string DedicatedGolden =
		"{\"formatVersion\":3,\"licenseId\":\"lic-00000003\",\"installationId\":\"installation-0001\",\"productCode\":\"faranou-accounting\",\"licenseKind\":\"perpetual\",\"deploymentModel\":\"dedicated\",\"issuedAtUtc\":\"2026-01-01T00:00:00.0000000+00:00\",\"notBeforeUtc\":\"2026-01-01T00:00:00.0000000+00:00\",\"graceDays\":0,\"sequence\":1,\"limits\":{\"maxCompanies\":3,\"subsystems\":[]},\"subjects\":[{\"subjectReference\":\"subject-0001\",\"subjectKind\":\"legal\",\"modules\":[\"finance\",\"sales\"],\"moduleTerms\":[{\"code\":\"finance\",\"supportUntilUtc\":\"2027-01-01T00:00:00.0000000+00:00\",\"updatesUntilUtc\":null},{\"code\":\"sales\",\"supportUntilUtc\":null,\"updatesUntilUtc\":null}],\"features\":[{\"code\":\"finance.budgeting\",\"type\":\"enabled\",\"enabled\":true}]},{\"subjectReference\":\"subject-0002\",\"subjectKind\":\"individual\",\"modules\":[],\"moduleTerms\":[],\"features\":[]}],\"companyEntitlements\":[{\"companyReference\":\"company-0001\",\"subjectReference\":\"subject-0001\",\"modules\":[\"finance\"],\"maxUsers\":25,\"features\":[{\"code\":\"finance.budgeting\",\"type\":\"enabled\",\"enabled\":true}]}]}";

	// ---------- canonical form, parse and round trip ----------

	[Fact]
	public void PayloadV3_Dedicated_CanonicalGoldenVector_IncludesExplicitNullAndRoundTrips()
	{
		var json = CanonicalJson.SerializePayload(Dedicated());

		Assert.Equal(DedicatedGolden, json);
		Assert.Contains("\"updatesUntilUtc\":null", json, StringComparison.Ordinal);
		Assert.True(CanonicalJson.TryParseCanonicalPayloadV3(json, out var parsed, out var error), error);
		Assert.Equal(json, CanonicalJson.SerializePayload(parsed!));
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(parsed!));

		var financeTerm = parsed!.Subjects![0]!.ModuleTerms!.Single(t => t!.Code == Finance)!;
		Assert.False(financeTerm.AccessUntil.IsPresent);
		Assert.True(financeTerm.UpdatesUntil.IsPresent);
		Assert.Null(financeTerm.UpdatesUntil.Value);
		Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), financeTerm.SupportUntil.Value);
	}

	[Fact]
	public void PayloadV3_Cloud_CanonicalPreservesPresenceOfOptionalSupportAndUpdates()
	{
		var minimal = CanonicalJson.SerializePayload(Cloud());
		var withSupport = CanonicalJson.SerializePayload(Cloud(term => term with { SupportUntil = LicenseOptionalDate.At(AccessEnd) }));

		Assert.DoesNotContain("supportUntilUtc\":\"2027-06-30", minimal, StringComparison.Ordinal);
		Assert.Contains("\"accessUntilUtc\":\"2027-06-30T00:00:00.0000000+00:00\"", minimal, StringComparison.Ordinal);
		Assert.Contains("\"supportUntilUtc\":\"2027-06-30T00:00:00.0000000+00:00\"", withSupport, StringComparison.Ordinal);
		Assert.True(CanonicalJson.TryParseCanonicalPayloadV3(minimal, out var parsedMinimal, out var e1), e1);
		Assert.True(CanonicalJson.TryParseCanonicalPayloadV3(withSupport, out var parsedWith, out var e2), e2);
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(parsedMinimal!));
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(parsedWith!));
		Assert.False(parsedMinimal!.Subjects![0]!.ModuleTerms![0]!.SupportUntil.IsPresent);
		Assert.True(parsedWith!.Subjects![0]!.ModuleTerms![0]!.SupportUntil.IsPresent);
	}

	[Fact]
	public void PayloadV3_SignatureOverCanonicalBytesVerifiesAndTamperingBreaksIt()
	{
		var json = CanonicalJson.SerializePayload(Dedicated());
		Assert.Equal(
			Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(DedicatedGolden))),
			Convert.ToHexString(SHA256.HashData(CanonicalJson.GetUtf8Bytes(json))));

		using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var envelope = Sign(json, key);
		var verifier = new EcdsaP256Sha256Verifier();
		Assert.True(verifier.TryVerify(envelope, key.ExportSubjectPublicKeyInfo(), out _));
		Assert.False(verifier.TryVerify(
			envelope with { PayloadJson = json.Replace("legal", "individual", StringComparison.Ordinal) },
			key.ExportSubjectPublicKeyInfo(),
			out _));
	}

	[Fact]
	public void PayloadV3_SerializationSortsSubjectsOrdinally()
	{
		var payload = Dedicated() with
		{
			Subjects = new[] { SubjectOf(SubjectB, "individual", []), Dedicated().Subjects![0] }
		};

		var json = CanonicalJson.SerializePayload(payload);

		Assert.True(
			json.IndexOf(SubjectA, StringComparison.Ordinal) < json.IndexOf("\"subjectReference\":\"" + SubjectB, StringComparison.Ordinal));
	}

	[Theory]
	[InlineData("duplicate_key")]
	[InlineData("unknown_member")]
	[InlineData("unknown_member_in_subject")]
	[InlineData("forbidden_parent_member")]
	[InlineData("forbidden_scope_allocations")]
	public void PayloadV3_ParserRejectsDuplicateAndUnknownMembers_FailClosed(string scenario)
	{
		var json = scenario switch
		{
			"duplicate_key" => DedicatedGolden.Replace("\"graceDays\":0,", "\"graceDays\":0,\"graceDays\":0,", StringComparison.Ordinal),
			"unknown_member" => DedicatedGolden.Replace("\"graceDays\":0,", "\"unexpected\":true,\"graceDays\":0,", StringComparison.Ordinal),
			"unknown_member_in_subject" => DedicatedGolden.Replace("\"subjectKind\":\"legal\",", "\"subjectKind\":\"legal\",\"owner\":\"x\",", StringComparison.Ordinal),
			"forbidden_parent_member" => DedicatedGolden.Replace("\"maxUsers\":25,", "\"maxUsers\":25,\"parentCompanyReference\":\"company-0009\",", StringComparison.Ordinal),
			"forbidden_scope_allocations" => DedicatedGolden.Replace("\"companyEntitlements\":", "\"scopeAllocations\":[],\"companyEntitlements\":", StringComparison.Ordinal),
			_ => throw new ArgumentOutOfRangeException(nameof(scenario))
		};
		Assert.NotEqual(DedicatedGolden, json);

		Assert.False(CanonicalJson.TryParsePayload(json, out var payload, out var error));
		Assert.Null(payload);
		Assert.Equal("payload_json_invalid", error);
		Assert.False(CanonicalJson.TryParseCanonicalPayloadV3(json, out _, out var strictError));
		Assert.Equal("payload_json_invalid", strictError);
	}

	[Theory]
	[InlineData("order")]
	[InlineData("whitespace")]
	[InlineData("escaping")]
	public void PayloadV3_TamperedOrReorderedButParseablePayload_IsCanonicalMismatch(string scenario)
	{
		var json = scenario switch
		{
			"order" => DedicatedGolden.Replace("\"graceDays\":0,\"sequence\":1", "\"sequence\":1,\"graceDays\":0", StringComparison.Ordinal),
			"whitespace" => DedicatedGolden.Replace("{\"formatVersion\"", "{ \"formatVersion\"", StringComparison.Ordinal),
			_ => DedicatedGolden.Replace("\"productCode\":\"faranou-accounting\"", "\"productCode\":\"faranou\\u002daccounting\"", StringComparison.Ordinal)
		};
		Assert.NotEqual(DedicatedGolden, json);

		Assert.True(CanonicalJson.TryParsePayload(json, out var parsed, out var parseError), parseError);
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(parsed!));
		Assert.False(CanonicalJson.TryParseCanonicalPayloadV3(json, out var payload, out var error));
		Assert.Null(payload);
		Assert.Equal("payload_not_canonical", error);
	}

	[Fact]
	public void Parser_RejectsLoneSurrogateWithControlledErrorInsteadOfThrowing()
	{
		var json = DedicatedGolden.Replace("\"subjectKind\":\"legal\"", "\"subjectKind\":\"\\ud800\"", StringComparison.Ordinal);
		Assert.NotEqual(DedicatedGolden, json);

		var parsed = CanonicalJson.TryParsePayload(json, out var payload, out var error);

		Assert.False(parsed);
		Assert.Null(payload);
		Assert.Equal("payload_json_invalid", error);
	}

	[Theory]
	[InlineData(0)]
	[InlineData(4)]
	[InlineData(99)]
	public void UnknownFormatVersions_KeepPreviousBehaviour_RejectedByStructuralValidation(int version)
	{
		var json = DedicatedGolden.Replace("\"formatVersion\":3", $"\"formatVersion\":{version}", StringComparison.Ordinal);

		// Same outcome as before v3 existed: the parser does not invent a new error code; the payload is
		// either not parseable or is rejected by StructuralValidation (Envelope reports payload_structure_invalid).
		if (CanonicalJson.TryParsePayload(json, out var payload, out _))
		{
			Assert.NotNull(payload);
			Assert.False(LicensePayload.IsSupportedFormatVersion(payload.FormatVersion));
			Assert.NotEmpty(StructuralValidation.ValidatePayload(payload));
		}

		Assert.False(CanonicalJson.TryParseCanonicalPayloadV3(json, out _, out _));
	}

	[Fact]
	public void Parser_ExplicitNullIsDistinctFromAbsentProperty()
	{
		var withoutProperty = DedicatedGolden.Replace("\"supportUntilUtc\":null,\"updatesUntilUtc\":null", "\"updatesUntilUtc\":null", StringComparison.Ordinal);
		Assert.True(CanonicalJson.TryParsePayload(withoutProperty, out var parsed, out var error), error);
		Assert.Contains(LicensePayloadV3ErrorCodes.ModuleTermPropertyMissing, LicensePayloadV3Validation.ValidatePayloadV3(parsed!));
		Assert.True(CanonicalJson.TryParseCanonicalPayloadV3(withoutProperty, out _, out _));

		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(Dedicated()));
	}

	[Fact]
	public void PayloadV3_ParserRejectsInvalidModuleTermDateWithStableCode()
	{
		var json = DedicatedGolden.Replace("\"supportUntilUtc\":\"2027-01-01T00:00:00.0000000+00:00\"", "\"supportUntilUtc\":\"not-a-date\"", StringComparison.Ordinal);

		Assert.False(CanonicalJson.TryParsePayload(json, out _, out var error));
		Assert.Equal("module_term_date_invalid", error);
	}

	// ---------- structural rules (valid shapes) ----------

	[Fact]
	public void Subject_WithoutCompanyAndWithoutModules_IsValid()
	{
		var payload = Dedicated() with
		{
			Subjects = new[] { SubjectOf(SubjectB, "individual", []) },
			CompanyEntitlements = Array.Empty<CompanyLicenseEntitlement?>()
		};

		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(payload));
	}

	[Fact]
	public void LegalSubject_WithoutCompany_IsRejected()
	{
		var payload = Dedicated() with { CompanyEntitlements = Array.Empty<CompanyLicenseEntitlement?>() };

		AssertOnly("legal_subject_requires_exactly_one_company", payload);
	}

	[Fact]
	public void LegalSubject_WithMoreThanOneCompany_IsRejected()
	{
		var company = Dedicated().CompanyEntitlements![0]!;
		var payload = Dedicated() with
		{
			CompanyEntitlements = new[] { company, company with { CompanyReference = "company-0002" } }
		};

		AssertOnly("legal_subject_requires_exactly_one_company", payload);
	}

	[Fact]
	public void IndividualSubject_WithPurchasedModulesAndNoCompany_IsValid()
	{
		var baseline = Dedicated();
		var payload = baseline with
		{
			Subjects = new[] { baseline.Subjects![0]! with { SubjectKind = LicenseSubjectKinds.Individual } },
			CompanyEntitlements = Array.Empty<CompanyLicenseEntitlement?>()
		};

		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(payload));
	}

	[Fact]
	public void IndividualSubject_WithMultipleCompanies_IsValid_ButEachCompanyStillHasOneOwner()
	{
		foreach (var payload in new[] { WithTwoSubjectsAndThreeCompanies(Dedicated()), WithTwoSubjectsAndThreeCompanies(Cloud()) })
		{
			Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(payload));
			var json = CanonicalJson.SerializePayload(payload);
			Assert.True(CanonicalJson.TryParseCanonicalPayloadV3(json, out var parsed, out var error), error);
			Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(parsed!));
		}
	}

	[Fact]
	public void MultipleValidAllocationsAcrossSubjects_AreValid_Dedicated_And_Cloud()
	{
		foreach (var payload in new[] { WithTwoSubjectsAndThreeCompanies(Dedicated()), WithTwoSubjectsAndThreeCompanies(Cloud()) })
		{
			Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(payload));
			var json = CanonicalJson.SerializePayload(payload);
			Assert.True(CanonicalJson.TryParseCanonicalPayloadV3(json, out var parsed, out var error), error);
			Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(parsed!));
		}
	}

	[Fact]
	public void InstallationLevelSupportAndUpdates_AreOnlyStructurallyChecked_AndNeverGrantRights()
	{
		var payload = Dedicated() with
		{
			SupportUntilUtc = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero),
			UpdatesUntilUtc = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero)
		};

		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(payload));
	}

	// ---------- deployment and base rules ----------

	[Fact]
	public void NotV3_IsRejectedWithUnsupportedFormat()
	{
		AssertOnly(LicensePayloadV3ErrorCodes.PayloadFormatVersionUnsupported, Dedicated() with { FormatVersion = 2 });
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("Dedicated")]
	[InlineData("hybrid")]
	public void DeploymentModel_MustBeDedicatedOrCloud(string? model)
	{
		AssertOnly(LicensePayloadV3ErrorCodes.DeploymentModelInvalid, Dedicated() with { DeploymentModel = model });
	}

	[Fact]
	public void Dedicated_RequiresPerpetual_AndCloud_RequiresTerm()
	{
		var dedicatedTerm = Dedicated() with { LicenseKind = LicensePayload.KindTerm, ExpiresAtUtc = ContractEnd };
		var cloudPerpetual = Cloud() with { LicenseKind = LicensePayload.KindPerpetual, ExpiresAtUtc = null };

		Assert.Contains(LicensePayloadV3ErrorCodes.DeploymentLicenseKindMismatch, LicensePayloadV3Validation.ValidatePayloadV3(dedicatedTerm));
		Assert.Contains(LicensePayloadV3ErrorCodes.DeploymentLicenseKindMismatch, LicensePayloadV3Validation.ValidatePayloadV3(cloudPerpetual));
	}

	[Theory]
	[InlineData(1)]
	[InlineData(30)]
	public void GraceDays_MustBeZero(int days)
	{
		AssertOnly(LicensePayloadV3ErrorCodes.GraceDaysNotAllowed, Dedicated() with { GraceDays = days });
	}

	[Fact]
	public void Header_InvalidIdsLimitsAndSubsystems_AreRejectedWithFieldCode()
	{
		AssertOnly(LicensePayloadV3ErrorCodes.PayloadFieldInvalid, Dedicated() with { LicenseId = "short" });
		AssertOnly(LicensePayloadV3ErrorCodes.PayloadFieldInvalid, Dedicated() with { Sequence = 0 });
		AssertOnly(LicensePayloadV3ErrorCodes.PayloadFieldInvalid, Dedicated() with { Limits = new LicenseLimits(3, [Finance]) });
		AssertOnly(LicensePayloadV3ErrorCodes.PayloadFieldInvalid, Dedicated() with { ExpiresAtUtc = ContractEnd });
	}

	[Fact]
	public void SubjectsMember_AbsentIsRequired_ButEmptyArrayIsValidWithoutCompanies()
	{
		AssertOnly(LicensePayloadV3ErrorCodes.SubjectsRequired, Dedicated() with { Subjects = null, CompanyEntitlements = Array.Empty<CompanyLicenseEntitlement?>() });

		var empty = Dedicated() with { Subjects = Array.Empty<LicenseSubjectEntitlement?>(), CompanyEntitlements = Array.Empty<CompanyLicenseEntitlement?>() };
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(empty));

		var absentInJson = DedicatedGolden[..DedicatedGolden.IndexOf(",\"subjects\":", StringComparison.Ordinal)] + "}";
		Assert.True(CanonicalJson.TryParsePayload(absentInJson, out var parsed, out var error), error);
		Assert.Null(parsed!.Subjects);
		Assert.Contains(LicensePayloadV3ErrorCodes.SubjectsRequired, LicensePayloadV3Validation.ValidatePayloadV3(parsed));
	}

	[Fact]
	public void SubjectsTooMany_IsRejected()
	{
		var subjects = Enumerable.Range(0, LicenseInputLimits.MaxSubjectCount + 1)
			.Select(i => SubjectOf($"subject-{i:D5}", "legal", []))
			.ToArray();

		AssertOnly(LicensePayloadV3ErrorCodes.SubjectsTooMany, Dedicated() with { Subjects = subjects, CompanyEntitlements = Array.Empty<CompanyLicenseEntitlement?>() });
	}

	[Fact]
	public void SubjectReference_InvalidDuplicateAndKind_AreRejected()
	{
		var subject = Dedicated().Subjects![0]!;

		AssertOnly(
			LicensePayloadV3ErrorCodes.SubjectReferenceInvalid,
			Dedicated() with { Subjects = new[] { subject with { SubjectReference = "bad ref" } }, CompanyEntitlements = Array.Empty<CompanyLicenseEntitlement?>() });
		AssertOnly(
			LicensePayloadV3ErrorCodes.SubjectReferenceDuplicate,
			Dedicated() with { Subjects = new[] { subject, subject } });
		AssertOnly(
			LicensePayloadV3ErrorCodes.SubjectKindInvalid,
			Dedicated() with { Subjects = new[] { subject with { SubjectKind = "holding" } } });
	}

	// ---------- module terms ----------

	[Fact]
	public void PurchasedModuleWithoutModuleTerm_IsRejected()
	{
		var subject = Dedicated().Subjects![0]! with { ModuleTerms = Dedicated().Subjects![0]!.ModuleTerms!.Where(t => t!.Code != Sales).ToArray() };

		AssertOnly(LicensePayloadV3ErrorCodes.ModuleTermMissing, Dedicated() with { Subjects = new[] { subject } });
	}

	[Fact]
	public void ModuleTermWithoutPurchasedModule_IsRejected()
	{
		var original = Dedicated().Subjects![0]!;
		var subject = original with { ModuleTerms = original.ModuleTerms!.Append(DedicatedTerm(Inventory)).ToArray() };

		AssertOnly(LicensePayloadV3ErrorCodes.ModuleTermOrphan, Dedicated() with { Subjects = new[] { subject } });
	}

	[Fact]
	public void DuplicateModuleTerm_IsRejected()
	{
		var original = Dedicated().Subjects![0]!;
		var subject = original with { ModuleTerms = original.ModuleTerms!.Append(DedicatedTerm(Finance)).ToArray() };

		AssertOnly(LicensePayloadV3ErrorCodes.ModuleTermDuplicate, Dedicated() with { Subjects = new[] { subject } });
	}

	[Theory]
	[InlineData("access_value")]
	[InlineData("access_null")]
	public void Dedicated_ForbidsAccessUntilEvenWhenNull(string scenario)
	{
		var access = scenario == "access_value" ? LicenseOptionalDate.At(AccessEnd) : LicenseOptionalDate.Null;

		AssertOnly(LicensePayloadV3ErrorCodes.AccessUntilForbiddenInDedicated, Dedicated(term => term with { AccessUntil = access }));
	}

	[Theory]
	[InlineData("support")]
	[InlineData("updates")]
	public void Dedicated_RequiresSupportAndUpdatesProperties(string missing)
	{
		AssertOnly(
			LicensePayloadV3ErrorCodes.ModuleTermPropertyMissing,
			Dedicated(term => missing == "support"
				? term with { SupportUntil = LicenseOptionalDate.Absent }
				: term with { UpdatesUntil = LicenseOptionalDate.Absent }));
	}

	[Fact]
	public void Dedicated_AllowsExplicitNullAndIndependentDates()
	{
		var payload = Dedicated(term => term with
		{
			SupportUntil = LicenseOptionalDate.Null,
			UpdatesUntil = LicenseOptionalDate.At(new DateTimeOffset(2019, 1, 1, 0, 0, 0, TimeSpan.Zero))
		});

		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(payload));
	}

	[Theory]
	[InlineData("absent")]
	[InlineData("null")]
	public void Cloud_RequiresAccessUntil(string scenario)
	{
		var access = scenario == "absent" ? LicenseOptionalDate.Absent : LicenseOptionalDate.Null;

		Assert.Contains(
			LicensePayloadV3ErrorCodes.AccessUntilRequiredInCloud,
			LicensePayloadV3Validation.ValidatePayloadV3(Cloud(term => term with { AccessUntil = access })));
	}

	[Fact]
	public void Cloud_AccessUntilBeyondContractEnd_IsRejected_AndEqualToContractEndIsValid()
	{
		AssertOnly(
			LicensePayloadV3ErrorCodes.AccessUntilExceedsContract,
			Cloud(term => term with { AccessUntil = LicenseOptionalDate.At(ContractEnd.AddSeconds(1)) }));
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(Cloud(term => term with { AccessUntil = LicenseOptionalDate.At(ContractEnd) })));
	}

	[Fact]
	public void Cloud_SupportAndUpdatesMustEqualAccessUntilWhenPresent()
	{
		AssertOnly(
			LicensePayloadV3ErrorCodes.SupportUntilMismatchAccess,
			Cloud(term => term with { SupportUntil = LicenseOptionalDate.At(AccessEnd.AddDays(1)) }));
		AssertOnly(
			LicensePayloadV3ErrorCodes.SupportUntilMismatchAccess,
			Cloud(term => term with { SupportUntil = LicenseOptionalDate.Null }));
		AssertOnly(
			LicensePayloadV3ErrorCodes.UpdatesUntilMismatchAccess,
			Cloud(term => term with { UpdatesUntil = LicenseOptionalDate.At(AccessEnd.AddDays(-1)) }));
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(Cloud(term => term with
		{
			SupportUntil = LicenseOptionalDate.At(AccessEnd),
			UpdatesUntil = LicenseOptionalDate.At(AccessEnd)
		})));
	}

	[Fact]
	public void Cloud_ModulesHaveIndependentPeriods()
	{
		var payload = Cloud(term => term.Code == Sales
			? term with { AccessUntil = LicenseOptionalDate.At(AccessEnd.AddMonths(-3)) }
			: term);

		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(payload));
	}

	[Theory]
	[InlineData("issuedAt")]
	[InlineData("moduleSupport")]
	[InlineData("cloudAccess")]
	[InlineData("installationSupport")]
	public void NonZeroOffsetTimestamps_AreRejected(string field)
	{
		var plus330 = new TimeSpan(3, 30, 0);
		var payload = field switch
		{
			"issuedAt" => Dedicated() with { IssuedAtUtc = Issued.ToOffset(plus330) },
			"moduleSupport" => Dedicated(term => term with { SupportUntil = LicenseOptionalDate.At(Issued.AddYears(1).ToOffset(plus330)) }),
			"cloudAccess" => Cloud(term => term with { AccessUntil = LicenseOptionalDate.At(AccessEnd.ToOffset(plus330)) }),
			_ => Dedicated() with { SupportUntilUtc = Issued.ToOffset(plus330) }
		};

		Assert.Contains(LicensePayloadV3ErrorCodes.TimestampNotUtc, LicensePayloadV3Validation.ValidatePayloadV3(payload));
	}

	[Fact]
	public void NonZeroOffsetInJson_IsParsedAsIsAndRejectedStructurally_AndNotCanonical()
	{
		var json = DedicatedGolden.Replace("\"issuedAtUtc\":\"2026-01-01T00:00:00.0000000+00:00\"", "\"issuedAtUtc\":\"2026-01-01T03:30:00.0000000+03:30\"", StringComparison.Ordinal);

		Assert.True(CanonicalJson.TryParsePayload(json, out var parsed, out var error), error);
		Assert.Contains(LicensePayloadV3ErrorCodes.TimestampNotUtc, LicensePayloadV3Validation.ValidatePayloadV3(parsed!));
		Assert.False(CanonicalJson.TryParseCanonicalPayloadV3(json, out _, out var canonicalError));
		Assert.Equal("payload_not_canonical", canonicalError);
	}

	// ---------- companies and allocation ----------

	[Fact]
	public void CompanyWithoutSubject_AndWithUnknownSubject_AreRejected()
	{
		AssertOnly(LicensePayloadV3ErrorCodes.CompanySubjectMissing, WithCompany(company => company with { SubjectReference = null }));
		AssertOnly(LicensePayloadV3ErrorCodes.CompanySubjectUnknown, WithCompany(company => company with { SubjectReference = "subject-9999" }));
	}

	[Fact]
	public void CompanyWithSubjectsArrayEmpty_IsUnknownSubject()
	{
		AssertOnly(LicensePayloadV3ErrorCodes.CompanySubjectUnknown, Dedicated() with { Subjects = Array.Empty<LicenseSubjectEntitlement?>() });
	}

	[Fact]
	public void CompanyCannotReceiveModuleOwnedByAnotherSubject()
	{
		var payload = WithTwoSubjectsAndThreeCompanies(Dedicated());
		var other = payload.CompanyEntitlements!.Select(c => c!.CompanyReference == "company-0002" ? c with { Modules = [Finance, Inventory] } : c).ToArray();

		var errors = LicensePayloadV3Validation.ValidatePayloadV3(payload with { CompanyEntitlements = other });

		Assert.Equal([LicensePayloadV3ErrorCodes.AllocationExceedsPurchase], errors);
	}

	[Fact]
	public void AllocatedModuleOutsideSubjectPurchase_IsRejected()
	{
		AssertOnly(LicensePayloadV3ErrorCodes.AllocationExceedsPurchase, WithCompany(company => company with { Modules = [Finance, Inventory] }));
	}

	[Fact]
	public void AllocatedFeatureNotPurchasedBySubject_IsRejected()
	{
		var feature = new LicenseFeatureEntitlement("finance.cost_centers", LicenseFeatureValueTypes.MaxCount, MaxCount: 2);

		AssertOnly(
			LicensePayloadV3ErrorCodes.AllocationExceedsPurchase,
			WithCompany(company => company with { Features = company.Features!.Append(feature).ToArray() }));
	}

	[Fact]
	public void FeatureWithoutAllocatedOwningModule_IsRejected()
	{
		// Subject purchased finance+sales and the sales.pos feature; company gets only finance but also sales.pos.
		var posFeature = new LicenseFeatureEntitlement("sales.pos", LicenseFeatureValueTypes.Enabled, Enabled: true);
		var original = Dedicated().Subjects![0]!;
		var subject = original with { Features = original.Features!.Append(posFeature).ToArray() };
		var payload = WithCompany(company => company with { Features = company.Features!.Append(posFeature).ToArray() }, subject);

		AssertOnly(LicensePayloadV3ErrorCodes.FeatureNotAllocatedToCompany, payload);
	}

	[Fact]
	public void SubjectFeatureWithoutPurchasedModule_IsRejected()
	{
		var posFeature = new LicenseFeatureEntitlement("inventory.warehouses", LicenseFeatureValueTypes.MaxCount, MaxCount: 3);
		var original = Dedicated().Subjects![0]!;

		AssertOnly(
			LicensePayloadV3ErrorCodes.SubjectFeatureModuleNotPurchased,
			Dedicated() with { Subjects = new[] { original with { Features = original.Features!.Append(posFeature).ToArray() } } });
	}

	[Fact]
	public void MalformedFeaturesAndModules_AreRejectedWithStableCodes()
	{
		var original = Dedicated().Subjects![0]!;
		var badFeature = new LicenseFeatureEntitlement("finance.budgeting", LicenseFeatureValueTypes.MaxCount, MaxCount: 1);

		AssertOnly(
			LicensePayloadV3ErrorCodes.SubjectFeatureInvalid,
			Dedicated() with { Subjects = new[] { original with { Features = new[] { badFeature } } } });
		AssertOnly(
			LicensePayloadV3ErrorCodes.SubjectModuleInvalid,
			Dedicated() with { Subjects = new[] { original with { Modules = [Finance, Sales, "bogus"] } } });
		AssertOnly(
			LicensePayloadV3ErrorCodes.CompanyEntitlementInvalid,
			WithCompany(company => company with { MaxUsers = 0 }));
	}

	[Fact]
	public void DuplicateCompanyReference_IsRejected()
	{
		var company = Dedicated().CompanyEntitlements![0]!;

		AssertOnly(LicensePayloadV3ErrorCodes.CompanyReferenceDuplicate, Dedicated() with { CompanyEntitlements = new[] { company, company } });
	}

	[Fact]
	public void CompaniesExceedMaxCompanies_IsRejected()
	{
		var company = Dedicated().CompanyEntitlements![0]!;
		var baseline = Dedicated();
		var payload = baseline with
		{
			Subjects = baseline.Subjects!.Select(subject => subject! with { SubjectKind = LicenseSubjectKinds.Individual }).ToArray(),
			Limits = new LicenseLimits(1, Array.Empty<string>()),
			CompanyEntitlements = new[] { company, company with { CompanyReference = "company-0002" } }
		};

		AssertOnly(LicensePayloadV3ErrorCodes.CompaniesExceedMax, payload);
	}

	// ---------- compatibility ----------

	[Fact]
	public void V1AndV2_AreStillSupportedAndV3IsNotSupportedByRuntimeCheck()
	{
		Assert.Equal(2, LicensePayload.CurrentFormatVersion);
		Assert.Equal(3, LicensePayload.SubjectEntitlementFormatVersion);
		Assert.True(LicensePayload.IsSupportedFormatVersion(1));
		Assert.True(LicensePayload.IsSupportedFormatVersion(2));
		Assert.False(LicensePayload.IsSupportedFormatVersion(3));
	}

	[Fact]
	public void V2Parser_StillRejectsV3OnlyMembersInsideAV2Payload()
	{
		var v2 = CanonicalJson.SerializePayload(new LicensePayload(
			2, "lic-00000002", "installation-0001", "faranou-accounting", LicensePayload.KindPerpetual,
			Issued, null, null, 30, 1, new LicenseLimits(1, Array.Empty<string>()))
		{
			CompanyEntitlements = new[] { new CompanyLicenseEntitlement("company-0001", [Finance], 5, Array.Empty<LicenseFeatureEntitlement?>()) }
		});
		var withSubject = v2.Replace("\"maxUsers\":5", "\"subjectReference\":\"subject-0001\",\"maxUsers\":5", StringComparison.Ordinal);
		var withDeployment = v2.Replace("\"graceDays\":30", "\"deploymentModel\":\"dedicated\",\"graceDays\":30", StringComparison.Ordinal);

		Assert.True(CanonicalJson.TryParsePayload(v2, out _, out var error), error);
		Assert.False(CanonicalJson.TryParsePayload(withSubject, out _, out var subjectError));
		Assert.Equal("payload_json_invalid", subjectError);
		// deploymentModel is an optional v2 member; out of its canonical position it still fails the canonical check.
		Assert.True(CanonicalJson.TryParsePayload(withDeployment, out var parsed, out var deploymentError), deploymentError);
		Assert.NotEqual(withDeployment, CanonicalJson.SerializePayload(parsed!));
	}

	[Fact]
	public void RevisionRules_ValidateV3Successors_WithoutEnablingRuntimeV3()
	{
		var v3 = Dedicated();

		Assert.True(LicenseRevisionRules.TryValidateSuccessor(v3, v3 with { Sequence = 2 }, out var error), error);
		Assert.Null(error);
		Assert.False(LicensePayload.IsSupportedFormatVersion(v3.FormatVersion));
	}

	// ---------- maxConcurrentSessions (D-133): optional, structural only ----------

	private static string WithMaxConcurrentSessions(string value)
		=> DedicatedGolden.Replace("\"sequence\":1,", "\"sequence\":1,\"maxConcurrentSessions\":" + value + ",", StringComparison.Ordinal);

	[Fact]
	public void PayloadV3_MaxConcurrentSessions_AbsentStaysCanonicalAndValid()
	{
		Assert.DoesNotContain("maxConcurrentSessions", DedicatedGolden, StringComparison.Ordinal);
		Assert.True(CanonicalJson.TryParseCanonicalPayloadV3(DedicatedGolden, out var parsed, out var error), error);
		Assert.Null(parsed!.MaxConcurrentSessions);
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(parsed));
	}

	[Theory]
	[InlineData("1")]
	[InlineData("5")]
	[InlineData("1000000")]
	public void PayloadV3_MaxConcurrentSessions_PresentIsAcceptedRoundTripsAndGrantsNothing(string value)
	{
		var json = WithMaxConcurrentSessions(value);

		Assert.True(CanonicalJson.TryParseCanonicalPayloadV3(json, out var parsed, out var error), error);
		Assert.Equal(int.Parse(value, System.Globalization.CultureInfo.InvariantCulture), parsed!.MaxConcurrentSessions);
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(parsed));
		Assert.Equal(json, CanonicalJson.SerializePayload(parsed));
		Assert.True(CanonicalJson.TryParsePayload(json, out var viaGeneral, out _));
		Assert.Equal(parsed.MaxConcurrentSessions, viaGeneral!.MaxConcurrentSessions);
		// Structural acceptance never enables v3 at Runtime or changes any entitlement decision.
		Assert.False(LicensePayload.IsSupportedFormatVersion(parsed.FormatVersion));
	}

	[Theory]
	[InlineData("0")]
	[InlineData("-1")]
	[InlineData("1000001")]
	public void PayloadV3_MaxConcurrentSessions_OutOfRangeIsRejectedStructurally(string value)
	{
		Assert.True(CanonicalJson.TryParseCanonicalPayloadV3(WithMaxConcurrentSessions(value), out var parsed, out var error), error);

		Assert.Equal(
			[LicensePayloadV3ErrorCodes.MaxConcurrentSessionsInvalid],
			LicensePayloadV3Validation.ValidatePayloadV3(parsed!));
	}

	[Theory]
	[InlineData("\"5\"")]
	[InlineData("5.5")]
	[InlineData("true")]
	[InlineData("null")]
	[InlineData("99999999999")]
	public void PayloadV3_MaxConcurrentSessions_WrongTypeOrNullIsRejected(string value)
	{
		Assert.False(CanonicalJson.TryParseCanonicalPayloadV3(WithMaxConcurrentSessions(value), out _, out var error));
		Assert.NotNull(error);
	}

	[Fact]
	public void PayloadV3_MaxConcurrentSessions_WrongPositionOrDuplicateIsRejected()
	{
		var wrongPosition = DedicatedGolden.Replace("\"graceDays\":0,", "\"maxConcurrentSessions\":5,\"graceDays\":0,", StringComparison.Ordinal);
		var duplicate = WithMaxConcurrentSessions("5").Replace("\"maxConcurrentSessions\":5,", "\"maxConcurrentSessions\":5,\"maxConcurrentSessions\":5,", StringComparison.Ordinal);

		Assert.False(CanonicalJson.TryParseCanonicalPayloadV3(wrongPosition, out _, out var positionError));
		Assert.Equal("payload_not_canonical", positionError);
		Assert.False(CanonicalJson.TryParseCanonicalPayloadV3(duplicate, out _, out _));
	}

	[Fact]
	public void PayloadV3_GraceDaysMustBeZero()
	{
		var payload = Dedicated() with { GraceDays = 30 };

		AssertOnly(LicensePayloadV3ErrorCodes.GraceDaysNotAllowed, payload);
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(Dedicated()));
	}

	[Fact]
	public void PayloadV2_RejectsMaxConcurrentSessions_BecauseItIsV3Only()
	{
		var v2 = CanonicalJson.SerializePayload(new LicensePayload(
			2, "lic-00000002", "installation-0001", "faranou-accounting", LicensePayload.KindTerm,
			Issued, null, ContractEnd, 30, 1, new LicenseLimits(3, Array.Empty<string>()))
		{
			CompanyEntitlements = Array.Empty<CompanyLicenseEntitlement?>()
		});
		var withField = v2.Replace("\"sequence\":1,", "\"sequence\":1,\"maxConcurrentSessions\":5,", StringComparison.Ordinal);

		Assert.NotEqual(v2, withField);
		Assert.False(CanonicalJson.TryParsePayload(withField, out _, out _));
	}

	[Fact]
	public void PayloadV3_Cloud_AccessUntilMarkedAbsentButCarryingAValue_IsRejected()
	{
		var payload = Cloud(term => term with { AccessUntil = new LicenseOptionalDate(false, AccessEnd) });

		Assert.Contains(LicensePayloadV3ErrorCodes.AccessUntilRequiredInCloud, LicensePayloadV3Validation.ValidatePayloadV3(payload));
	}

	[Fact]
	public void PayloadV3_CompanyCannotEnableAFeatureItsSubjectBoughtDisabled()
	{
		var payload = Dedicated();
		var subject = payload.Subjects![0]! with
		{
			Features = new LicenseFeatureEntitlement?[] { new("finance.budgeting", LicenseFeatureValueTypes.Enabled, Enabled: false) }
		};
		payload = payload with { Subjects = new LicenseSubjectEntitlement?[] { subject, payload.Subjects![1] } };

		AssertOnly(LicensePayloadV3ErrorCodes.AllocationExceedsPurchase, payload);
		// Allocating it disabled, or buying it enabled, stays valid.
		var disabledAllocation = payload with
		{
			CompanyEntitlements = new CompanyLicenseEntitlement?[]
			{
				new("company-0001", [Finance], 25, new LicenseFeatureEntitlement?[] { new("finance.budgeting", LicenseFeatureValueTypes.Enabled, Enabled: false) })
				{
					SubjectReference = SubjectA
				}
			}
		};
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(disabledAllocation));
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(Dedicated()));
	}

	// ---------- helpers ----------

	private static void AssertOnly(string code, LicensePayload payload)
		=> Assert.Equal([code], LicensePayloadV3Validation.ValidatePayloadV3(payload));

	private static LicenseModuleTerm DedicatedTerm(string code) => new(code)
	{
		SupportUntil = LicenseOptionalDate.Null,
		UpdatesUntil = LicenseOptionalDate.Null
	};

	private static LicenseModuleTerm CloudTerm(string code) => new(code) { AccessUntil = LicenseOptionalDate.At(AccessEnd) };

	private static LicenseSubjectEntitlement SubjectOf(string reference, string kind, string[] modules, Func<string, LicenseModuleTerm>? term = null)
		=> new(reference, kind, modules, modules.Select(term ?? DedicatedTerm).ToArray(), Array.Empty<LicenseFeatureEntitlement?>());

	private static LicenseFeatureEntitlement Budgeting() => new("finance.budgeting", LicenseFeatureValueTypes.Enabled, Enabled: true);

	private static LicensePayload Dedicated(Func<LicenseModuleTerm, LicenseModuleTerm>? mapTerm = null)
	{
		var subject = new LicenseSubjectEntitlement(
			SubjectA,
			LicenseSubjectKinds.Legal,
			[Finance, Sales],
			new LicenseModuleTerm?[]
			{
				new LicenseModuleTerm(Finance)
				{
					SupportUntil = LicenseOptionalDate.At(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)),
					UpdatesUntil = LicenseOptionalDate.Null
				},
				DedicatedTerm(Sales)
			}.Select(t => mapTerm is null ? t : mapTerm(t!)).ToArray(),
			new LicenseFeatureEntitlement?[] { Budgeting() });
		var second = SubjectOf(SubjectB, LicenseSubjectKinds.Individual, []);

		return new LicensePayload(
			3, "lic-00000003", "installation-0001", "faranou-accounting", LicensePayload.KindPerpetual,
			Issued, Issued, null, 0, 1, new LicenseLimits(3, Array.Empty<string>()))
		{
			DeploymentModel = LicenseDeploymentModels.Dedicated,
			Subjects = new LicenseSubjectEntitlement?[] { subject, second },
			CompanyEntitlements = new CompanyLicenseEntitlement?[]
			{
				new CompanyLicenseEntitlement("company-0001", [Finance], 25, new LicenseFeatureEntitlement?[] { Budgeting() })
				{
					SubjectReference = SubjectA
				}
			}
		};
	}

	private static LicensePayload Cloud(Func<LicenseModuleTerm, LicenseModuleTerm>? mapTerm = null)
	{
		var dedicated = Dedicated();
		var subjectA = dedicated.Subjects![0]! with
		{
			ModuleTerms = new[] { Finance, Sales }
				.Select(code => mapTerm is null ? CloudTerm(code) : mapTerm(CloudTerm(code)))
				.ToArray()
		};
		var subjectB = SubjectOf(SubjectB, LicenseSubjectKinds.Individual, [], CloudTerm);

		return dedicated with
		{
			LicenseKind = LicensePayload.KindTerm,
			ExpiresAtUtc = ContractEnd,
			DeploymentModel = LicenseDeploymentModels.Cloud,
			Subjects = new LicenseSubjectEntitlement?[] { subjectA, subjectB }
		};
	}

	private static LicensePayload WithCompany(
		Func<CompanyLicenseEntitlement, CompanyLicenseEntitlement> map,
		LicenseSubjectEntitlement? subject = null)
	{
		var payload = Dedicated();
		return payload with
		{
			Subjects = subject is null ? payload.Subjects : new LicenseSubjectEntitlement?[] { subject, payload.Subjects![1] },
			CompanyEntitlements = payload.CompanyEntitlements!.Select(c => map(c!)).ToArray()
		};
	}

	private static LicensePayload WithTwoSubjectsAndThreeCompanies(LicensePayload baseline)
	{
		var isCloud = baseline.DeploymentModel == LicenseDeploymentModels.Cloud;
		var secondModules = new[] { Sales, Inventory };
		var second = new LicenseSubjectEntitlement(
			SubjectB,
			LicenseSubjectKinds.Individual,
			secondModules,
			secondModules.Select(code => isCloud ? CloudTerm(code) : DedicatedTerm(code)).ToArray(),
			new LicenseFeatureEntitlement?[] { new("inventory.warehouses", LicenseFeatureValueTypes.MaxCount, MaxCount: 5) });

		return baseline with
		{
			Subjects = new LicenseSubjectEntitlement?[] { baseline.Subjects![0], second },
			CompanyEntitlements = new CompanyLicenseEntitlement?[]
			{
				baseline.CompanyEntitlements![0],
				new CompanyLicenseEntitlement("company-0002", [Sales, Inventory], 10, new LicenseFeatureEntitlement?[] { new("inventory.warehouses", LicenseFeatureValueTypes.MaxCount, MaxCount: 2) })
				{
					SubjectReference = SubjectB
				},
				new CompanyLicenseEntitlement("company-0003", [Sales], 3, Array.Empty<LicenseFeatureEntitlement?>())
				{
					SubjectReference = SubjectB
				}
			}
		};
	}

	private static LicenseEnvelope Sign(string payloadJson, ECDsa key)
	{
		var signature = key.SignData(
			Encoding.UTF8.GetBytes(payloadJson),
			HashAlgorithmName.SHA256,
			DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
		return new LicenseEnvelope(
			LicenseAlgorithms.CurrentFormatVersion,
			"v3-contract-key",
			LicenseAlgorithms.EcdsaP256Sha256,
			payloadJson,
			Convert.ToBase64String(signature));
	}
}
