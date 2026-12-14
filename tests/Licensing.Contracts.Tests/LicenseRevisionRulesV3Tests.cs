using Faranou.Licensing.Contracts;
using Xunit;

namespace Licensing.Contracts.Tests;

/// <summary>
/// Pure, fail-closed successor rules for payload v3. Signature authentication and replay persistence
/// remain the caller's responsibility. v1/v2 behaviour is covered by CompanyEntitlementContractTests.
/// </summary>
public sealed class LicenseRevisionRulesV3Tests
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
	private static readonly DateTimeOffset AccessEnd = new(2027, 6, 30, 0, 0, 0, TimeSpan.Zero);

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

	private static LicensePayload Dedicated()
		=> Build(
			LicenseDeploymentModels.Dedicated,
			LicensePayload.KindPerpetual,
			null,
			[
				new LicenseSubjectEntitlement(SubjectA, LicenseSubjectKinds.Legal, [Finance, Sales],
					[DedicatedTerm(Finance), DedicatedTerm(Sales)], [Budgeting()]),
				new LicenseSubjectEntitlement(SubjectB, LicenseSubjectKinds.Individual, [Inventory],
					[DedicatedTerm(Inventory)], [Warehouses(5)])
			],
			[
				new(CompanyA, [Finance], 25, [Budgeting()]) { SubjectReference = SubjectA },
				new(CompanyB, [Inventory], 5, [Warehouses(2)]) { SubjectReference = SubjectB }
			]);

	private static LicensePayload Cloud()
		=> Build(
			LicenseDeploymentModels.Cloud,
			LicensePayload.KindTerm,
			ContractEnd,
			[
				new LicenseSubjectEntitlement(SubjectA, LicenseSubjectKinds.Legal, [Finance, Sales],
					[CloudTerm(Finance, AccessEnd), CloudTerm(Sales, ContractEnd)], [Budgeting()]),
				new LicenseSubjectEntitlement(SubjectB, LicenseSubjectKinds.Individual, [Inventory],
					[CloudTerm(Inventory, ContractEnd)], [Warehouses(5)])
			],
			[
				new(CompanyA, [Finance], 25, [Budgeting()]) { SubjectReference = SubjectA },
				new(CompanyB, [Inventory], 5, [Warehouses(2)]) { SubjectReference = SubjectB }
			]);

	private static LicensePayload Build(
		string deployment,
		string kind,
		DateTimeOffset? expires,
		LicenseSubjectEntitlement?[] subjects,
		CompanyLicenseEntitlement?[] companies)
		=> new(3, "lic-00000003", "installation-0001", "faranou-accounting", kind, Issued, Issued, expires, 0, 1,
			new LicenseLimits(3, Array.Empty<string>()))
		{
			DeploymentModel = deployment,
			Subjects = subjects,
			CompanyEntitlements = companies
		};

	private static LicensePayload Next(LicensePayload current) => current with { Sequence = current.Sequence + 1 };

	private static LicensePayload ReplaceSubject(LicensePayload payload, LicenseSubjectEntitlement subject)
		=> payload with { Subjects = payload.Subjects!.Select(item => item!.SubjectReference == subject.SubjectReference ? subject : item).ToArray() };

	private static LicensePayload ReplaceCompany(LicensePayload payload, CompanyLicenseEntitlement company)
		=> payload with { CompanyEntitlements = payload.CompanyEntitlements!.Select(item => item!.CompanyReference == company.CompanyReference ? company : item).ToArray() };

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void V3Successor_AllowsHigherSequenceAndUnchangedRights(bool cloud)
	{
		var current = cloud ? Cloud() : Dedicated();

		Assert.True(LicenseRevisionRules.TryValidateSuccessor(current, Next(current), out var error), error);
		Assert.Null(error);
	}

	[Theory]
	[InlineData(0, "candidate_payload_invalid")]
	[InlineData(1, "sequence_not_increasing")]
	public void V3Successor_RejectsReplayAndLowerSequence(int sequence, string expected)
	{
		var current = Dedicated();
		var candidate = current with { Sequence = sequence };

		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, candidate, out var error));
		Assert.Equal(expected, error);
	}

	[Fact]
	public void V3Successor_RejectsIdentityFormatDeploymentAndKindChanges()
	{
		var current = Dedicated();
		foreach (var (candidate, expected) in new (LicensePayload, string)[]
		{
			(Next(current) with { LicenseId = "lic-00000004" }, "license_id_changed"),
			(Next(current) with { InstallationId = "installation-0002" }, "installation_id_changed"),
			(Next(current) with { ProductCode = "other-product" }, "product_code_changed"),
			(Next(current) with { FormatVersion = 2, CompanyEntitlements = [] }, "payload_format_downgrade"),
			(Next(current) with { DeploymentModel = LicenseDeploymentModels.Cloud }, "candidate_payload_invalid"),
			(Next(current) with { LicenseKind = LicensePayload.KindTerm, ExpiresAtUtc = ContractEnd }, "candidate_payload_invalid")
		})
		{
			Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, candidate, out var error));
			Assert.Equal(expected, error);
		}

		var cloud = Cloud();
		var changedDeployment = Next(cloud) with
		{
			DeploymentModel = LicenseDeploymentModels.Dedicated,
			LicenseKind = LicensePayload.KindPerpetual,
			ExpiresAtUtc = null,
			Subjects = cloud.Subjects!.Select(subject => subject! with
			{
				ModuleTerms = subject.ModuleTerms!.Select(term => DedicatedTerm(term!.Code!)).ToArray()
			}).ToArray()
		};
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(cloud, changedDeployment, out var deploymentError));
		Assert.Equal("deployment_model_changed", deploymentError);
	}

	[Fact]
	public void V3Successor_RejectsInvalidCurrentAndCandidatePayloads()
	{
		var current = Dedicated();
		var invalidCurrent = current with { CompanyEntitlements = [] };
		var invalidCandidate = Next(current) with { Subjects = null! };

		Assert.False(LicenseRevisionRules.TryValidateSuccessor(invalidCurrent, Next(invalidCurrent), out var currentError));
		Assert.Equal("current_payload_invalid", currentError);
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, invalidCandidate, out var candidateError));
		Assert.Equal("candidate_payload_invalid", candidateError);
	}

	[Fact]
	public void V3Successor_AllowsAddingCompanyToIndividualSubject_ButNotRemovingOrMovingAnyCompany()
	{
		var baseline = Dedicated();
		var current = baseline with
		{
			Subjects = baseline.Subjects!.Select(subject => subject!.SubjectReference == SubjectB
				? subject with
				{
					Modules = [Inventory, Finance],
					ModuleTerms = [DedicatedTerm(Inventory), DedicatedTerm(Finance)]
				}
				: subject with { SubjectKind = LicenseSubjectKinds.Individual }).ToArray()
		};
		var added = Next(current) with
		{
			CompanyEntitlements = current.CompanyEntitlements!.Append(
				new CompanyLicenseEntitlement("company-0003", [Inventory], 3, []) { SubjectReference = SubjectB }).ToArray()
		};
		Assert.True(LicenseRevisionRules.TryValidateSuccessor(current, added, out var addedError), addedError);

		var removed = Next(current) with { CompanyEntitlements = current.CompanyEntitlements!.Take(1).ToArray() };
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, removed, out var removedError));
		Assert.Equal("company_references_removed", removedError);

		var moved = Next(current) with
		{
			CompanyEntitlements = current.CompanyEntitlements!.Select(company => company!.CompanyReference == CompanyA
				? company with { SubjectReference = SubjectB, Modules = [Inventory], Features = [] }
				: company).ToArray()
		};
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, moved, out var movedError));
		Assert.Equal("company_subject_changed", movedError);
	}

	[Fact]
	public void V3Successor_LegalSubjectCannotGainASecondCompany()
	{
		var current = Dedicated();
		var candidate = Next(current) with
		{
			CompanyEntitlements = current.CompanyEntitlements!.Append(
				new CompanyLicenseEntitlement("company-0003", [Sales], 3, []) { SubjectReference = SubjectA }).ToArray()
		};

		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, candidate, out var error));
		Assert.Equal("candidate_payload_invalid", error);
	}

	[Fact]
	public void V3Successor_AllowsNewSubject_ButRequiresItsLegalCompanyAndPreservesExistingSubjectKind()
	{
		var current = Dedicated();
		var newIndividual = new LicenseSubjectEntitlement("subject-0003", LicenseSubjectKinds.Individual,
			[Inventory], [DedicatedTerm(Inventory)], [Warehouses(3)]);
		var added = Next(current) with { Subjects = current.Subjects!.Append(newIndividual).ToArray() };
		Assert.True(LicenseRevisionRules.TryValidateSuccessor(current, added, out var addedError), addedError);

		var changedKind = Next(current) with
		{
			Subjects = current.Subjects!.Select(subject => subject!.SubjectReference == SubjectB
				? subject with { SubjectKind = LicenseSubjectKinds.Legal }
				: subject).ToArray()
		};
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, changedKind, out var kindError));
		Assert.Equal("subject_kind_changed", kindError);

		var missingCompany = Next(current) with
		{
			Subjects = current.Subjects!.Take(1).ToArray(),
			CompanyEntitlements = current.CompanyEntitlements!.Where(company => company!.SubjectReference != SubjectB).ToArray()
		};
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, missingCompany, out var removedError));
		Assert.Equal("subject_references_removed", removedError);
	}

	[Fact]
	public void V3Successor_RejectsRemovedSubjectRightsAndReducedAllocationValues()
	{
		var baseline = Dedicated();
		var subjectWithExtraFeature = baseline.Subjects![0]! with
		{
			Features = [Budgeting(), new LicenseFeatureEntitlement("sales.pos", LicenseFeatureValueTypes.Enabled, Enabled: true)]
		};
		var current = baseline with
		{
			Subjects = baseline.Subjects!.Select(item => item!.SubjectReference == SubjectA ? subjectWithExtraFeature : item).ToArray()
		};
		var subject = current.Subjects![0]!;
		var company = current.CompanyEntitlements![0]!;
		foreach (var candidate in new[]
		{
			Next(current) with { Subjects = current.Subjects!.Select(item => item!.SubjectReference == SubjectA ? subject with { Modules = [Finance], ModuleTerms = [DedicatedTerm(Finance)], Features = [Budgeting()] } : item).ToArray() },
			Next(current) with { Subjects = current.Subjects!.Select(item => item!.SubjectReference == SubjectA ? subject with { Features = [Budgeting()] } : item).ToArray() },
			Next(current) with { CompanyEntitlements = current.CompanyEntitlements!.Select(item => item!.CompanyReference == CompanyA ? company with { Modules = [], Features = [] } : item).ToArray() },
			Next(current) with { CompanyEntitlements = current.CompanyEntitlements!.Select(item => item!.CompanyReference == CompanyA ? company with { MaxUsers = 24 } : item).ToArray() },
			Next(current) with { Limits = new LicenseLimits(2, []) }
		})
		{
			Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, candidate, out var error));
			Assert.Equal("entitlement_reduced", error);
		}
	}

	[Fact]
	public void V3Successor_RejectsShortenedDedicatedSupportAndCloudAccessOrContract()
	{
		var dedicated = Dedicated();
		var withSupport = dedicated with
		{
			Subjects = dedicated.Subjects!.Select(subject => subject!.SubjectReference == SubjectA
				? subject with { ModuleTerms = [DedicatedTerm(Finance, AccessEnd), DedicatedTerm(Sales)] }
				: subject).ToArray()
		};
		Assert.True(LicenseRevisionRules.TryValidateSuccessor(dedicated, Next(withSupport), out var dedicatedError), dedicatedError);

		var shortenedSupport = Next(withSupport) with
		{
			Subjects = withSupport.Subjects!.Select(subject => subject!.SubjectReference == SubjectA
				? subject with { ModuleTerms = [DedicatedTerm(Finance), DedicatedTerm(Sales)] }
				: subject).ToArray()
		};
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(withSupport, shortenedSupport, out var supportError));
		Assert.Equal("term_shortened", supportError);

		var cloud = Cloud();
		var shortenedAccess = Next(cloud) with
		{
			Subjects = cloud.Subjects!.Select(subject => subject!.SubjectReference == SubjectA
				? subject with { ModuleTerms = [CloudTerm(Finance, AccessEnd.AddDays(-1)), CloudTerm(Sales, ContractEnd)] }
				: subject).ToArray()
		};
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(cloud, shortenedAccess, out var accessError));
		Assert.Equal("term_shortened", accessError);
		var shortenedContractEnd = ContractEnd.AddDays(-1);
		var shortenedContract = Next(cloud) with
		{
			ExpiresAtUtc = shortenedContractEnd,
			Subjects = cloud.Subjects!.Select(subject => subject! with
			{
				ModuleTerms = subject!.ModuleTerms!.Select(term => CloudTerm(term!.Code!,
					term.Code == Finance ? AccessEnd : shortenedContractEnd)).ToArray()
			}).ToArray()
		};
		Assert.True(LicensePayloadV3Validation.ValidatePayloadV3(shortenedContract).Count == 0,
			string.Join(',', LicensePayloadV3Validation.ValidatePayloadV3(shortenedContract)));
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(cloud, shortenedContract, out var contractError));
		Assert.Equal("term_shortened", contractError);
	}

	[Fact]
	public void V3Successor_AllowsRenewalAndAddedRightsWithinStructuralLimits()
	{
		var current = Cloud();
		var candidate = Next(current) with
		{
			ExpiresAtUtc = ContractEnd.AddYears(1),
			Subjects = current.Subjects!.Select(subject => subject!.SubjectReference == SubjectA
				? subject with
				{
					Modules = [Finance, Sales, Inventory],
					ModuleTerms = [CloudTerm(Finance, ContractEnd.AddYears(1)), CloudTerm(Sales, ContractEnd.AddYears(1)), CloudTerm(Inventory, ContractEnd.AddYears(1))]
				}
				: subject).ToArray(),
			CompanyEntitlements = current.CompanyEntitlements!.Select(company => company!.CompanyReference == CompanyA
				? company with { Modules = [Finance, Sales], MaxUsers = 30 }
				: company).ToArray()
		};

		Assert.True(LicenseRevisionRules.TryValidateSuccessor(current, candidate, out var error), error);
	}

	private static LicensePayload Legacy(int formatVersion) => new(formatVersion,
		"lic-00000003", "installation-0001", "faranou-accounting", LicensePayload.KindPerpetual,
		Issued, Issued, null, 0, 1,
		new LicenseLimits(3, formatVersion == 1 ? [Finance] : []))
	{
		CompanyEntitlements = formatVersion == 1 ? null : Dedicated().CompanyEntitlements
	};

	[Fact]
	public void UpgradeMatrix_RejectsV1AndDowngrade_AllowsOnlyExactV2Conversion()
	{
		var v1 = Legacy(1);
		var v2 = Legacy(2);
		var v3 = Dedicated();
		Assert.True(StructuralValidation.ValidatePayload(v1).Count == 0,
			string.Join(',', StructuralValidation.ValidatePayload(v1)));
		Assert.True(StructuralValidation.ValidatePayload(v2).Count == 0,
			string.Join(',', StructuralValidation.ValidatePayload(v2)));
		Assert.True(LicensePayloadV3Validation.ValidatePayloadV3(Next(v3)).Count == 0);
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(v1, Next(v3), out var v1Error));
		Assert.Equal("payload_format_upgrade_not_supported", v1Error);

		var downgrade = v3 with { FormatVersion = 2, Subjects = null };
		Assert.True(StructuralValidation.ValidatePayload(downgrade).Count == 0,
			string.Join(',', StructuralValidation.ValidatePayload(downgrade)));
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(v3, downgrade, out var downgradeError));
		Assert.Equal("payload_format_downgrade", downgradeError);

		// A v3 successor remains constrained by the same immutable identity and monotonic sequence.
		Assert.True(LicenseRevisionRules.TryValidateSuccessor(v3, Next(v3), out var v3Error), v3Error);
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(v3, v3, out var replayError));
		Assert.Equal("sequence_not_increasing", replayError);

		Assert.True(LicenseRevisionRules.TryValidateSuccessor(v2, Next(v3), out var upgradeError), upgradeError);
		Assert.True(LicensePayloadV3Validation.ValidatePayloadV3(Next(Cloud())).Count == 0);
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(v2, Next(Cloud()), out var kindError));
		Assert.Equal("license_kind_changed", kindError);
		var droppedCompany = Next(v3) with
		{
			Subjects = [v3.Subjects![0]],
			CompanyEntitlements = [v3.CompanyEntitlements![0]]
		};
		Assert.True(LicensePayloadV3Validation.ValidatePayloadV3(droppedCompany).Count == 0,
			string.Join(',', LicensePayloadV3Validation.ValidatePayloadV3(droppedCompany)));
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(v2, droppedCompany, out var dropError));
		Assert.Equal("upgrade_drops_entitlement", dropError);
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(v2, Next(v3) with { Limits = new LicenseLimits(2, []) }, out var limitError));
		Assert.Equal("upgrade_drops_entitlement", limitError);
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(v2, Next(v3) with { ProductCode = "other-product" }, out var productError));
		Assert.Equal("product_code_changed", productError);
	}

	[Fact]
	public void V2ToV3Upgrade_PreservesEveryCompanyAllocationAndRejectsDrops()
	{
		var current = new LicensePayload(2, "lic-00000003", "installation-0001", "faranou-accounting",
			LicensePayload.KindPerpetual, Issued, Issued, null, 0, 1, new LicenseLimits(3, []))
		{
			CompanyEntitlements = Dedicated().CompanyEntitlements
		};
		var candidate = Next(Dedicated());
		Assert.True(LicenseRevisionRules.TryValidateSuccessor(current, candidate, out var error), error);

		var droppedFeature = Next(candidate) with
		{
			CompanyEntitlements = candidate.CompanyEntitlements!.Select(company => company!.CompanyReference == CompanyA
				? company with { Features = [] }
				: company).ToArray()
		};
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, droppedFeature, out var featureError));
		Assert.Equal("upgrade_drops_entitlement", featureError);

		var droppedModule = Next(candidate) with
		{
			CompanyEntitlements = candidate.CompanyEntitlements!.Select(company => company!.CompanyReference == CompanyA
				? company with { Modules = [], Features = [] }
				: company).ToArray()
		};
		Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, droppedModule, out var moduleError));
		Assert.Equal("upgrade_drops_entitlement", moduleError);
	}
}
