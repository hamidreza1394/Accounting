using System.Security.Cryptography;
using System.Text;
using Faranou.Licensing.Contracts;
using Xunit;

namespace Licensing.Contracts.Tests;

/// <summary>
/// Contract of payload v3 <c>scopeEntitlements[]</c> (OD-34 contract, PR-1): an Individual Subject can be licensed
/// without any Company. Contract only: no Runtime AccountingScope exists and v3 stays outside
/// <see cref="LicensePayload.IsSupportedFormatVersion"/>.
/// </summary>
public sealed class ScopeEntitlementContractTests
{
	private const string Finance = LicenseSubsystemCodes.Finance;
	private const string Sales = LicenseSubsystemCodes.Sales;
	private const string Inventory = LicenseSubsystemCodes.Inventory;
	private const string Trade = LicenseSubsystemCodes.TradeImport;
	private const string Legal = "subject-0001";
	private const string Person = "subject-0002";
	private const string Scope = "scope-0001";
	private const string Installation = "installation-0001";
	private const string Kid = "v3-scope-key";
	private static readonly DateTimeOffset Issued = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
	private static readonly DateTimeOffset ContractEnd = new(2027, 12, 31, 0, 0, 0, TimeSpan.Zero);
	private static readonly DateTimeOffset FinanceEnd = new(2027, 6, 30, 0, 0, 0, TimeSpan.Zero);
	private static readonly DateTimeOffset InventoryEnd = new(2027, 9, 30, 0, 0, 0, TimeSpan.Zero);
	private static readonly DateTimeOffset Now = new(2027, 1, 15, 0, 0, 0, TimeSpan.Zero);

	private const string ScopeGolden =
		"{\"formatVersion\":3,\"licenseId\":\"lic-00000003\",\"installationId\":\"installation-0001\",\"productCode\":\"faranou-accounting\",\"licenseKind\":\"perpetual\",\"deploymentModel\":\"dedicated\",\"issuedAtUtc\":\"2026-01-01T00:00:00.0000000+00:00\",\"notBeforeUtc\":\"2026-01-01T00:00:00.0000000+00:00\",\"graceDays\":0,\"sequence\":1,\"limits\":{\"maxCompanies\":1,\"subsystems\":[]},\"subjects\":[{\"subjectReference\":\"subject-0001\",\"subjectKind\":\"legal\",\"modules\":[\"finance\"],\"moduleTerms\":[{\"code\":\"finance\",\"supportUntilUtc\":null,\"updatesUntilUtc\":null}],\"features\":[]},{\"subjectReference\":\"subject-0002\",\"subjectKind\":\"individual\",\"modules\":[\"finance\",\"inventory\"],\"moduleTerms\":[{\"code\":\"finance\",\"supportUntilUtc\":null,\"updatesUntilUtc\":null},{\"code\":\"inventory\",\"supportUntilUtc\":null,\"updatesUntilUtc\":null}],\"features\":[{\"code\":\"finance.budgeting\",\"type\":\"enabled\",\"enabled\":true},{\"code\":\"inventory.warehouses\",\"type\":\"max_count\",\"maxCount\":5}]}],\"companyEntitlements\":[{\"companyReference\":\"company-0001\",\"subjectReference\":\"subject-0001\",\"modules\":[\"finance\"],\"maxUsers\":5,\"features\":[]}],\"scopeEntitlements\":[{\"scopeReference\":\"scope-0001\",\"subjectReference\":\"subject-0002\",\"scopeKind\":\"individual\",\"modules\":[\"finance\",\"inventory\"],\"maxUsers\":2,\"features\":[{\"code\":\"finance.budgeting\",\"type\":\"enabled\",\"enabled\":true},{\"code\":\"inventory.warehouses\",\"type\":\"max_count\",\"maxCount\":3}]}]}";

	// ---------- positive ----------

	[Fact]
	public void IndividualDedicated_WithScopeAndNoCompany_Validates_AndCompanyLimitIgnoresScopes()
	{
		var payload = IndividualOnly(Dedicated());

		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(payload));
		Assert.False(LicensePayload.IsSupportedFormatVersion(LicensePayload.SubjectEntitlementFormatVersion));
		// maxCompanies=1 is satisfied by the legal company; the scope is not counted in it.
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(Dedicated()));
		Assert.Equal(1, Dedicated().Limits.MaxCompanies);
	}

	[Fact]
	public void IndividualCloud_WithScope_Validates()
		=> Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(Cloud()));

	[Fact]
	public void ScopeEntitlements_AbsentOrEmpty_StaysValid_AndAbsentIsOmittedFromCanonicalForm()
	{
		var without = Dedicated() with { ScopeEntitlements = null };
		var empty = Dedicated() with { ScopeEntitlements = Array.Empty<ScopeLicenseEntitlement?>() };

		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(without));
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(empty));
		Assert.DoesNotContain("scopeEntitlements", CanonicalJson.SerializePayload(without), StringComparison.Ordinal);
		Assert.EndsWith("\"scopeEntitlements\":[]}", CanonicalJson.SerializePayload(empty), StringComparison.Ordinal);
	}

	// ---------- canonical ----------

	[Fact]
	public void Scope_CanonicalGoldenVector_RoundTrips_AndSortsByScopeReference()
	{
		var json = CanonicalJson.SerializePayload(Dedicated());

		Assert.Equal(ScopeGolden, json);
		Assert.True(CanonicalJson.TryParseCanonicalPayloadV3(json, out var parsed, out var error), error);
		Assert.Equal(json, CanonicalJson.SerializePayload(parsed!));
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(parsed!));
		var parsedScope = parsed!.ScopeEntitlements!.Single()!;
		Assert.Equal(Scope, parsedScope.ScopeReference);
		Assert.Equal(Person, parsedScope.SubjectReference);
		Assert.Equal("individual", parsedScope.ScopeKind);
		Assert.Equal(2, parsedScope.MaxUsers);

		var second = parsedScope with { ScopeReference = "scope-0000" };
		var reordered = Dedicated() with { ScopeEntitlements = new ScopeLicenseEntitlement?[] { parsedScope, second } };
		var text = CanonicalJson.SerializePayload(reordered);
		Assert.True(text.IndexOf("scope-0000", StringComparison.Ordinal) < text.IndexOf("\"scopeReference\":\"scope-0001", StringComparison.Ordinal));
	}

	[Theory]
	[InlineData("unknown_member_in_scope")]
	[InlineData("duplicate_member_in_scope")]
	[InlineData("module_terms_in_scope")]
	[InlineData("explicit_null_scope_list")]
	public void Scope_ParserRejectsUnknownOrDuplicateMembers_AndNonCanonicalNull(string scenario)
	{
		var json = scenario switch
		{
			"unknown_member_in_scope" => ScopeGolden.Replace("\"scopeKind\":\"individual\",", "\"scopeKind\":\"individual\",\"owner\":\"x\",", StringComparison.Ordinal),
			"duplicate_member_in_scope" => ScopeGolden.Replace("\"maxUsers\":2,", "\"maxUsers\":2,\"maxUsers\":2,", StringComparison.Ordinal),
			"module_terms_in_scope" => ScopeGolden.Replace("\"maxUsers\":2,", "\"maxUsers\":2,\"moduleTerms\":[],", StringComparison.Ordinal),
			_ => ScopeGolden.Replace(ScopeGolden[(ScopeGolden.IndexOf(",\"scopeEntitlements\"", StringComparison.Ordinal))..^1], ",\"scopeEntitlements\":null", StringComparison.Ordinal)
		};
		Assert.NotEqual(ScopeGolden, json);

		if (scenario == "explicit_null_scope_list")
		{
			// Parseable, but not the canonical form of what it means: rejected by the strict canonical entry point.
			Assert.False(CanonicalJson.TryParseCanonicalPayloadV3(json, out _, out var nullError));
			Assert.Equal("payload_not_canonical", nullError);
			return;
		}

		Assert.False(CanonicalJson.TryParsePayload(json, out var payload, out var error));
		Assert.Null(payload);
		Assert.Equal("payload_json_invalid", error);
		Assert.False(CanonicalJson.TryParseCanonicalPayloadV3(json, out _, out var strictError));
		Assert.Equal("payload_json_invalid", strictError);
	}

	// ---------- negative validation ----------

	[Fact]
	public void LegalSubject_WithScope_IsRejected_ScopeKindNotAllowedForSubject()
	{
		var payload = Dedicated() with { ScopeEntitlements = new[] { ScopeOf(Scope, Legal, [Finance]) } };

		AssertOnly(LicensePayloadV3ErrorCodes.ScopeKindNotAllowedForSubject, payload);
		Assert.Equal("scope_kind_not_allowed_for_subject", LicensePayloadV3ErrorCodes.ScopeKindNotAllowedForSubject);
	}

	[Fact]
	public void LegalSubject_StillNeedsExactlyOneCompany_EvenWhenAScopeExists()
	{
		var payload = Dedicated() with { CompanyEntitlements = Array.Empty<CompanyLicenseEntitlement?>() };

		AssertOnly(LicensePayloadV3ErrorCodes.LegalSubjectRequiresExactlyOneCompany, payload);
	}

	[Fact]
	public void DuplicateScopeReference_IsRejected_AlsoAcrossTwoSubjects()
	{
		var sameSubject = Dedicated() with { ScopeEntitlements = new[] { Scoped(), Scoped() } };
		var twoPersons = TwoPersons() with
		{
			ScopeEntitlements = new[] { Scoped(), ScopeOf(Scope, "subject-0003", [Finance]) }
		};

		Assert.Contains(LicensePayloadV3ErrorCodes.ScopeReferenceDuplicate, LicensePayloadV3Validation.ValidatePayloadV3(sameSubject));
		Assert.Contains(LicensePayloadV3ErrorCodes.ScopeReferenceDuplicate, LicensePayloadV3Validation.ValidatePayloadV3(twoPersons));
	}

	[Fact]
	public void ScopeModuleOrFeatureOutsideSubjectPurchase_IsRejected_AllocationExceedsPurchase()
	{
		var module = Dedicated() with { ScopeEntitlements = new[] { ScopeOf(Scope, Person, [Finance, Sales]) } };
		var feature = Dedicated() with
		{
			ScopeEntitlements = new[]
			{
				ScopeOf(Scope, Person, [Finance], new LicenseFeatureEntitlement("finance.budgeting", LicenseFeatureValueTypes.Enabled, Enabled: true))
			}
		};
		var notBought = Dedicated() with
		{
			Subjects = new[] { Dedicated().Subjects![0], PersonSubject(features: []) }
		};

		AssertOnly(LicensePayloadV3ErrorCodes.AllocationExceedsPurchase, module);
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(feature));
		AssertOnly(LicensePayloadV3ErrorCodes.AllocationExceedsPurchase, notBought);
	}

	[Fact]
	public void ScopeFeatureWithoutAllocatedModule_IsRejected()
	{
		var payload = Dedicated() with
		{
			ScopeEntitlements = new[]
			{
				ScopeOf(Scope, Person, [Inventory], new LicenseFeatureEntitlement("finance.budgeting", LicenseFeatureValueTypes.Enabled, Enabled: true))
			}
		};

		AssertOnly(LicensePayloadV3ErrorCodes.FeatureNotAllocatedToScope, payload);
	}

	[Fact]
	public void TradeImportInScope_IsRejected_TradeRequiresCompanyScope()
	{
		var withTrade = Dedicated() with
		{
			Subjects = new[] { Dedicated().Subjects![0], PersonSubject([Finance, Inventory, Trade]) },
			ScopeEntitlements = new[] { ScopeOf(Scope, Person, [Finance, Trade]) }
		};

		AssertOnly(LicensePayloadV3ErrorCodes.TradeRequiresCompanyScope, withTrade);
		// Trade purchased by the Subject and allocated to a Company stays valid (Company-scoped).
		var company = Dedicated() with
		{
			Subjects = new[] { Dedicated().Subjects![0], PersonSubject([Finance, Inventory, Trade]) },
			CompanyEntitlements = new CompanyLicenseEntitlement?[]
			{
				new("company-0001", [Finance], 5, []) { SubjectReference = Legal },
				new("company-0009", [Trade], 5, []) { SubjectReference = Person }
			},
			Limits = new LicenseLimits(2, Array.Empty<string>())
		};
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(company));
	}

	[Fact]
	public void MoreThanOneIndividualScopePerSubject_IsRejected_AndOnePerSubjectIsAllowed()
	{
		var two = Dedicated() with
		{
			ScopeEntitlements = new[] { Scoped(), ScopeOf("scope-0002", Person, [Finance]) }
		};
		var perSubject = TwoPersons();

		AssertOnly(LicensePayloadV3ErrorCodes.IndividualScopeLimitExceeded, two);
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(perSubject));
		Assert.Equal("individual_scope_limit_exceeded", LicensePayloadV3ErrorCodes.IndividualScopeLimitExceeded);
	}

	[Fact]
	public void Scopes_AreNotCountedInMaxCompanies()
	{
		var manyScopes = TwoPersons() with { Limits = new LicenseLimits(1, Array.Empty<string>()) };

		Assert.Equal(2, manyScopes.ScopeEntitlements!.Count);
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(manyScopes));
	}

	[Theory]
	[InlineData("kind")]
	[InlineData("reference")]
	[InlineData("reference_terminal_lf")]
	[InlineData("seats")]
	[InlineData("subject_missing")]
	[InlineData("subject_unknown")]
	[InlineData("null_item")]
	public void MalformedScope_IsRejected_FailClosed(string scenario)
	{
		var scope = Scoped();
		ScopeLicenseEntitlement?[] scopes = scenario switch
		{
			"kind" => [scope with { ScopeKind = "legal" }],
			"reference" => [scope with { ScopeReference = "x" }],
			// `$` would accept a final LF; the identifier check must use an absolute end anchor.
			"reference_terminal_lf" => [scope with { ScopeReference = Scope + "\n" }],
			"seats" => [scope with { MaxUsers = 0 }],
			"subject_missing" => [scope with { SubjectReference = null }],
			"subject_unknown" => [scope with { SubjectReference = "subject-9999" }],
			_ => [null]
		};
		var expected = scenario switch
		{
			"subject_missing" => LicensePayloadV3ErrorCodes.ScopeSubjectMissing,
			"subject_unknown" => LicensePayloadV3ErrorCodes.ScopeSubjectUnknown,
			_ => LicensePayloadV3ErrorCodes.ScopeEntitlementInvalid
		};

		Assert.Contains(expected, LicensePayloadV3Validation.ValidatePayloadV3(Dedicated() with { ScopeEntitlements = scopes }));
	}

	[Fact]
	public void ScopeReference_WithoutTerminalNewline_RemainsAccepted()
	{
		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(Dedicated() with { ScopeEntitlements = [Scoped()] }));
	}

	// ---------- policy engine ----------

	[Fact]
	public void Policy_Dedicated_ScopeModulesAndFeatures_ArePerpetual()
	{
		var payload = Dedicated();
		var far = new DateTimeOffset(2040, 1, 1, 0, 0, 0, TimeSpan.Zero);

		Assert.True(EntitlementPolicyEngine.EvaluateScopeV3(payload, Scope).Allowed);
		Assert.True(EntitlementPolicyEngine.EvaluateScopeModuleV3(payload, Scope, Finance, far).Allowed);
		Assert.True(EntitlementPolicyEngine.EvaluateScopeFeatureV3(payload, Scope, "finance.budgeting", far).Allowed);
		Assert.True(EntitlementPolicyEngine.EvaluateScopeFeatureV3(payload, Scope, "inventory.warehouses", far, 3).Allowed);
		Assert.Equal("feature_limit_exceeded",
			EntitlementPolicyEngine.EvaluateScopeFeatureV3(payload, Scope, "inventory.warehouses", far, 4).DenyCode);
		Assert.Equal(LicensePayloadV3ErrorCodes.ModuleNotAllocatedToScope,
			EntitlementPolicyEngine.EvaluateScopeModuleV3(payload, Scope, Sales, far).DenyCode);
	}

	[Fact]
	public void Policy_Cloud_ScopeModuleExpiresIndependently_AtAccessUntil()
	{
		var payload = Cloud();

		Assert.True(EntitlementPolicyEngine.EvaluateScopeModuleV3(payload, Scope, Finance, FinanceEnd.AddTicks(-1)).Allowed);
		Assert.Equal(LicensePayloadV3ErrorCodes.ModuleSubscriptionExpired,
			EntitlementPolicyEngine.EvaluateScopeModuleV3(payload, Scope, Finance, FinanceEnd).DenyCode);
		Assert.True(EntitlementPolicyEngine.EvaluateScopeModuleV3(payload, Scope, Inventory, FinanceEnd.AddDays(1)).Allowed);
		// The feature follows its owning module's period.
		Assert.False(EntitlementPolicyEngine.EvaluateScopeFeatureV3(payload, Scope, "finance.budgeting", FinanceEnd).Allowed);
	}

	[Fact]
	public void Policy_Scope_FailsClosed_ForUnknownLegalDuplicateTradeAndWrongVersion()
	{
		var payload = Dedicated();
		var legalOwned = payload with { ScopeEntitlements = new[] { ScopeOf(Scope, Legal, [Finance]) } };
		var duplicate = payload with { ScopeEntitlements = new[] { Scoped(), Scoped() } };
		var tradeBought = payload with
		{
			Subjects = new[] { payload.Subjects![0], PersonSubject([Finance, Inventory, Trade]) },
			ScopeEntitlements = new[] { ScopeOf(Scope, Person, [Finance, Trade]) }
		};

		Assert.Equal(LicensePayloadV3ErrorCodes.ScopeNotEntitled, EntitlementPolicyEngine.EvaluateScopeV3(payload, "scope-9999").DenyCode);
		Assert.Equal(LicensePayloadV3ErrorCodes.ScopeNotEntitled, EntitlementPolicyEngine.EvaluateScopeV3(payload, " ").DenyCode);
		Assert.Equal(LicensePayloadV3ErrorCodes.ScopeKindNotAllowedForSubject, EntitlementPolicyEngine.EvaluateScopeV3(legalOwned, Scope).DenyCode);
		Assert.Equal(LicensePayloadV3ErrorCodes.ScopeReferenceDuplicate, EntitlementPolicyEngine.EvaluateScopeV3(duplicate, Scope).DenyCode);
		Assert.Equal(LicensePayloadV3ErrorCodes.TradeRequiresCompanyScope,
			EntitlementPolicyEngine.EvaluateScopeModuleV3(tradeBought, Scope, Trade, Now).DenyCode);
		Assert.Equal("payload_format_v3_required",
			EntitlementPolicyEngine.EvaluateScopeV3(payload with { FormatVersion = 2 }, Scope).DenyCode);
		// A scope reference is never a company reference and vice versa.
		Assert.False(EntitlementPolicyEngine.EvaluateModuleV3(payload, Scope, Finance, Now).Allowed);
		Assert.False(EntitlementPolicyEngine.EvaluateScopeModuleV3(payload, "company-0001", Finance, Now).Allowed);
	}

	// ---------- amendment ----------

	[Fact]
	public void Amendment_AddingFirstScopeOrRaisingValues_IsAllowed()
	{
		var current = Dedicated() with { ScopeEntitlements = null };
		var raised = Next(Dedicated(), scope => scope with { MaxUsers = 9, Modules = [Finance, Inventory] });

		Assert.True(LicenseRevisionRules.TryValidateSuccessor(current, Next(Dedicated()), out var e1), e1);
		Assert.True(LicenseRevisionRules.TryValidateSuccessor(Dedicated(), raised, out var e2), e2);
	}

	[Fact]
	public void Amendment_RemovingOrReassigningScope_IsForbidden()
	{
		var removed = Dedicated() with { Sequence = 2, ScopeEntitlements = Array.Empty<ScopeLicenseEntitlement?>() };
		var renamed = Next(Dedicated(), scope => scope with { ScopeReference = "scope-0099" });
		var otherSubject = TwoPersons();
		var moved = Next(otherSubject, scope => scope with { SubjectReference = "subject-0003" }, scopeIndex: 0);

		Assert.False(LicenseRevisionRules.TryValidateSuccessor(Dedicated(), removed, out var e1));
		Assert.Equal(LicensePayloadV3ErrorCodes.ScopeReferencesRemoved, e1);
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(Dedicated(), renamed, out var e2));
		Assert.Equal(LicensePayloadV3ErrorCodes.ScopeReferencesRemoved, e2);
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(otherSubject, moved with { Sequence = 2 }, out var e3), e3);
	}

	[Fact]
	public void Amendment_ScopeSubjectChange_IsReportedAsScopeSubjectChanged()
	{
		var current = TwoPersons();
		// Swap which person owns each scope: both scopes keep one scope per Subject, so only the owner differs.
		var swapped = current with
		{
			Sequence = 2,
			ScopeEntitlements = new[]
			{
				current.ScopeEntitlements![0]! with { SubjectReference = "subject-0003" },
				current.ScopeEntitlements![1]! with { SubjectReference = Person }
			}
		};

		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, swapped, out var error));
		Assert.Equal(LicensePayloadV3ErrorCodes.ScopeSubjectChanged, error);
	}

	[Fact]
	public void Amendment_ReducingScopeSeatsModulesFeaturesOrShorteningTerm_IsForbidden()
	{
		var seats = Next(Dedicated(), scope => scope with { MaxUsers = 1 });
		var modules = Next(Dedicated(), scope => scope with
		{
			Modules = [Finance],
			Features = new LicenseFeatureEntitlement?[] { new("finance.budgeting", LicenseFeatureValueTypes.Enabled, Enabled: true) }
		});
		var features = Next(Dedicated(), scope => scope with { Features = [] });
		var lowerCount = Next(Dedicated(), scope => scope with
		{
			Features = new LicenseFeatureEntitlement?[]
			{
				new("finance.budgeting", LicenseFeatureValueTypes.Enabled, Enabled: true),
				new("inventory.warehouses", LicenseFeatureValueTypes.MaxCount, MaxCount: 1)
			}
		});

		foreach (var candidate in new[] { seats, modules, features, lowerCount })
		{
			Assert.False(LicenseRevisionRules.TryValidateSuccessor(Dedicated(), candidate, out var error));
			Assert.Equal(LicensePayloadV3ErrorCodes.EntitlementReduced, error);
		}

		var cloud = Cloud();
		var shortened = cloud with
		{
			Sequence = 2,
			Subjects = new[]
			{
				cloud.Subjects![0],
				cloud.Subjects![1]! with
				{
					ModuleTerms = new LicenseModuleTerm?[]
					{
						new(Finance) { AccessUntil = LicenseOptionalDate.At(FinanceEnd.AddDays(-1)) },
						new(Inventory) { AccessUntil = LicenseOptionalDate.At(InventoryEnd) }
					}
				}
			}
		};
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(cloud, shortened, out var termError));
		Assert.Equal(LicensePayloadV3ErrorCodes.TermShortened, termError);
	}

	// ---------- envelope validator, end to end ----------

	[Fact]
	public void Contract_IndividualDedicatedV3_WithScope_IsValidAtContractLevel_AndPolicyAllowsModule()
	{
		var payload = IndividualOnly(Dedicated());

		Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(payload));
		Assert.True(EntitlementPolicyEngine.EvaluateScopeModuleV3(payload, Scope, Finance, Now).Allowed);
	}

	[Fact]
	public void Envelope_ScopeOnlyPayload_IsRejected_UntilCustomerScopeRuntimeExists()
	{
		// TEMPORARY guard (OD-31/D-141): a scope-only payload must not turn the installation Active.
		using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		foreach (var (payload, mode) in new[] { (IndividualOnly(Dedicated()), "Dedicated"), (IndividualOnly(Cloud()), "Cloud") })
		{
			var result = Validator(key, new SubjectEntitlementEnforcementPolicy(true, mode))
				.Validate(Sign(CanonicalJson.SerializePayload(payload), key), Installation);

			Assert.False(result.Success);
			Assert.Equal("individual_scope_not_supported", result.ErrorCode);
		}
	}

	[Fact]
	public void Envelope_ScopeOnlyPayload_WhenEnforcementDisabledOrMissing_IsStructureInvalid()
	{
		using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var envelope = Sign(CanonicalJson.SerializePayload(IndividualOnly(Dedicated())), key);

		Assert.Equal("payload_structure_invalid",
			Validator(key, new SubjectEntitlementEnforcementPolicy(false, "Dedicated")).Validate(envelope, Installation).ErrorCode);
		Assert.Equal("payload_structure_invalid", Validator(key, null).Validate(envelope, Installation).ErrorCode);
	}

	[Fact]
	public void Envelope_Tampering_OfScopeOnlyPayload_IsRejectedAsSignatureInvalid()
	{
		using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var json = CanonicalJson.SerializePayload(IndividualOnly(Cloud()));

		var tampered = Validator(key, new SubjectEntitlementEnforcementPolicy(true, "Cloud")).Validate(
			Sign(json, key) with { PayloadJson = json.Replace("\"maxUsers\":2", "\"maxUsers\":99", StringComparison.Ordinal) },
			Installation);

		Assert.Equal("signature_invalid", tampered.ErrorCode);
	}

	[Fact]
	public void ScopeReference_EqualToACompanyReference_IsRejected()
	{
		var company = Dedicated().CompanyEntitlements![0].CompanyReference;
		var payload = Dedicated() with
		{
			ScopeEntitlements = new[] { ScopeOf(company, Person, [Finance]) }
		};

		Assert.Contains(LicensePayloadV3ErrorCodes.ScopeReferenceConflictsCompany,
			LicensePayloadV3Validation.ValidatePayloadV3(payload));
	}

	[Fact]
	public void ScopeReference_DifferingFromACompanyReferenceOnlyByCase_IsRejected()
	{
		var company = Dedicated().CompanyEntitlements![0].CompanyReference;
		var payload = Dedicated() with
		{
			Subjects = new[] { Dedicated().Subjects![0], PersonSubject(features: []) },
			ScopeEntitlements = new[] { ScopeOf(company.ToUpperInvariant(), Person, [Finance]) }
		};

		Assert.Contains(LicensePayloadV3ErrorCodes.ScopeReferenceConflictsCompany,
			LicensePayloadV3Validation.ValidatePayloadV3(payload));
	}

	[Fact]
	public void ScopeReference_EqualToASubjectReference_IsRejected_EvenWhenCaseDiffers()
	{
		foreach (var reference in new[] { Person, Person.ToUpperInvariant() })
		{
			var payload = Dedicated() with
			{
				Subjects = new[] { Dedicated().Subjects![0], PersonSubject(features: []) },
				ScopeEntitlements = new[] { ScopeOf(reference, Person, [Finance]) }
			};

			Assert.Contains(LicensePayloadV3ErrorCodes.ScopeReferenceConflictsSubject,
				LicensePayloadV3Validation.ValidatePayloadV3(payload));
		}
	}

	[Fact]
	public void ScopeReferences_DifferingOnlyByCase_AreDuplicates()
	{
		var payload = Dedicated() with
		{
			Subjects = new[] { Dedicated().Subjects![0], PersonSubject(features: []) },
			ScopeEntitlements = new[] { ScopeOf("scope-0001", Person, [Finance]), ScopeOf("SCOPE-0001", Person, [Finance]) }
		};

		Assert.Contains(LicensePayloadV3ErrorCodes.ScopeReferenceDuplicate,
			LicensePayloadV3Validation.ValidatePayloadV3(payload));
	}

	[Fact]
	public void Envelope_InvalidScope_IsRejectedAsStructureInvalid()
	{
		using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var invalid = IndividualOnly(Dedicated()) with { ScopeEntitlements = new[] { ScopeOf(Scope, Legal, [Finance]) } };

		var result = Validator(key, new SubjectEntitlementEnforcementPolicy(true, "Dedicated"))
			.Validate(Sign(CanonicalJson.SerializePayload(invalid), key), Installation);

		Assert.False(result.Success);
		Assert.Equal("payload_v3_structure_invalid", result.ErrorCode);
	}

	// ---------- helpers ----------

	private static void AssertOnly(string code, LicensePayload payload)
		=> Assert.Equal([code], LicensePayloadV3Validation.ValidatePayloadV3(payload));

	private static LicenseEnvelopeValidator Validator(ECDsa key, SubjectEntitlementEnforcementPolicy? policy)
		=> new(
			new StaticTrustedKeyResolver([new TrustedPublicKey(Kid, LicenseAlgorithms.EcdsaP256Sha256, key.ExportSubjectPublicKeyInfo())]),
			new EcdsaP256Sha256Verifier(),
			new LicenseEvaluator(new FakeTime(Now)),
			policy);

	private static LicenseEnvelope Sign(string payloadJson, ECDsa key)
	{
		var signature = key.SignData(
			Encoding.UTF8.GetBytes(payloadJson), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
		return new LicenseEnvelope(
			LicenseAlgorithms.CurrentFormatVersion, Kid, LicenseAlgorithms.EcdsaP256Sha256, payloadJson, Convert.ToBase64String(signature));
	}

	private static ScopeLicenseEntitlement ScopeOf(
		string reference, string subject, string[] modules, params LicenseFeatureEntitlement[] features)
		=> new(reference, subject, LicenseScopeKinds.Individual, modules, 2, features);

	private static ScopeLicenseEntitlement Scoped() => Dedicated().ScopeEntitlements![0]!;

	private static LicenseModuleTerm DedicatedTerm(string code) => new(code)
	{
		SupportUntil = LicenseOptionalDate.Null,
		UpdatesUntil = LicenseOptionalDate.Null
	};

	private static LicenseSubjectEntitlement PersonSubject(string[]? modules = null, LicenseFeatureEntitlement?[]? features = null, string reference = Person)
	{
		modules ??= [Finance, Inventory];
		return new(
			reference, LicenseSubjectKinds.Individual, modules, modules.Select(DedicatedTerm).ToArray(),
			features ?? new LicenseFeatureEntitlement?[]
			{
				new("finance.budgeting", LicenseFeatureValueTypes.Enabled, Enabled: true),
				new("inventory.warehouses", LicenseFeatureValueTypes.MaxCount, MaxCount: 5)
			});
	}

	private static LicensePayload Dedicated() => new(
		3, "lic-00000003", Installation, "faranou-accounting", LicensePayload.KindPerpetual,
		Issued, Issued, null, 0, 1, new LicenseLimits(1, Array.Empty<string>()))
	{
		DeploymentModel = LicenseDeploymentModels.Dedicated,
		Subjects = new LicenseSubjectEntitlement?[]
		{
			new(Legal, LicenseSubjectKinds.Legal, [Finance], [DedicatedTerm(Finance)], Array.Empty<LicenseFeatureEntitlement?>()),
			PersonSubject()
		},
		CompanyEntitlements = new CompanyLicenseEntitlement?[]
		{
			new("company-0001", [Finance], 5, Array.Empty<LicenseFeatureEntitlement?>()) { SubjectReference = Legal }
		},
		ScopeEntitlements = new ScopeLicenseEntitlement?[]
		{
			new(Scope, Person, LicenseScopeKinds.Individual, [Finance, Inventory], 2,
				new LicenseFeatureEntitlement?[]
				{
					new("finance.budgeting", LicenseFeatureValueTypes.Enabled, Enabled: true),
					new("inventory.warehouses", LicenseFeatureValueTypes.MaxCount, MaxCount: 3)
				})
		}
	};

	private static LicensePayload Cloud()
	{
		var dedicated = Dedicated();
		var legal = new LicenseSubjectEntitlement(
			Legal, LicenseSubjectKinds.Legal, [Finance],
			[new LicenseModuleTerm(Finance) { AccessUntil = LicenseOptionalDate.At(FinanceEnd) }],
			Array.Empty<LicenseFeatureEntitlement?>());
		var person = dedicated.Subjects![1]! with
		{
			ModuleTerms = new LicenseModuleTerm?[]
			{
				new(Finance) { AccessUntil = LicenseOptionalDate.At(FinanceEnd) },
				new(Inventory) { AccessUntil = LicenseOptionalDate.At(InventoryEnd) }
			}
		};
		return dedicated with
		{
			LicenseKind = LicensePayload.KindTerm,
			ExpiresAtUtc = ContractEnd,
			DeploymentModel = LicenseDeploymentModels.Cloud,
			Subjects = new LicenseSubjectEntitlement?[] { legal, person }
		};
	}

	/// <summary>Drops the legal subject and company: an Individual Subject licensed only through its scope.</summary>
	private static LicensePayload IndividualOnly(LicensePayload baseline) => baseline with
	{
		Subjects = new[] { baseline.Subjects![1] },
		CompanyEntitlements = Array.Empty<CompanyLicenseEntitlement?>()
	};

	/// <summary>Dedicated payload with a legal subject plus two individual subjects owning one scope each.</summary>
	private static LicensePayload TwoPersons()
	{
		var baseline = Dedicated();
		return baseline with
		{
			Subjects = new[] { baseline.Subjects![0], baseline.Subjects![1], PersonSubject(reference: "subject-0003") },
			ScopeEntitlements = new[]
			{
				baseline.ScopeEntitlements![0],
				ScopeOf("scope-0002", "subject-0003", [Finance])
			}
		};
	}

	private static LicensePayload Next(
		LicensePayload baseline, Func<ScopeLicenseEntitlement, ScopeLicenseEntitlement>? map = null, int scopeIndex = 0)
	{
		var scopes = baseline.ScopeEntitlements!.ToArray();
		if (map is not null)
		{
			scopes[scopeIndex] = map(scopes[scopeIndex]!);
		}

		return baseline with { Sequence = baseline.Sequence + 1, ScopeEntitlements = scopes };
	}

	private sealed class FakeTime(DateTimeOffset now) : TimeProvider
	{
		public override DateTimeOffset GetUtcNow() => now;
	}
}
