using System.Text.RegularExpressions;

namespace Faranou.Licensing.Contracts;

/// <summary>
/// Stable error codes of payload v3 (design: docs/LICENSING_SUBJECT_ENTITLEMENT_DESIGN.md sections 4 and 5).
/// Structural codes are returned by <see cref="LicensePayloadV3Validation.ValidatePayloadV3"/>.
/// Runtime/Amendment codes are only reserved here; no logic uses them yet.
/// </summary>
public static class LicensePayloadV3ErrorCodes
{
	// Structural (ValidatePayloadV3)
	public const string PayloadFormatVersionUnsupported = "payload_format_version_unsupported";
	public const string PayloadFieldInvalid = "payload_field_invalid";
	public const string DeploymentModelInvalid = "deployment_model_invalid";
	public const string DeploymentLicenseKindMismatch = "deployment_license_kind_mismatch";
	public const string GraceDaysNotAllowed = "grace_days_not_allowed";
	public const string MaxConcurrentSessionsInvalid = "max_concurrent_sessions_invalid";
	public const string SubjectsRequired = "subjects_required";
	public const string SubjectsTooMany = "subjects_too_many";
	public const string SubjectReferenceInvalid = "subject_reference_invalid";
	public const string SubjectReferenceDuplicate = "subject_reference_duplicate";
	public const string SubjectKindInvalid = "subject_kind_invalid";
	public const string SubjectModuleInvalid = "subject_module_invalid";
	public const string SubjectFeatureInvalid = "subject_feature_invalid";
	public const string SubjectLimitsExceeded = "subject_limits_exceeded";
	public const string SubjectFeatureModuleNotPurchased = "subject_feature_module_not_purchased";
	public const string ModuleTermMissing = "module_term_missing";
	public const string ModuleTermOrphan = "module_term_orphan";
	public const string ModuleTermDuplicate = "module_term_duplicate";
	public const string ModuleTermPropertyMissing = "module_term_property_missing";
	public const string AccessUntilForbiddenInDedicated = "access_until_forbidden_in_dedicated";
	public const string AccessUntilRequiredInCloud = "access_until_required_in_cloud";
	public const string AccessUntilExceedsContract = "access_until_exceeds_contract";
	public const string SupportUntilMismatchAccess = "support_until_mismatch_access";
	public const string UpdatesUntilMismatchAccess = "updates_until_mismatch_access";
	public const string TimestampNotUtc = "timestamp_not_utc";
	public const string CompanyEntitlementInvalid = "company_entitlement_invalid";
	public const string CompanySubjectMissing = "company_subject_missing";
	public const string CompanySubjectUnknown = "company_subject_unknown";
	public const string CompanyReferenceDuplicate = "company_reference_duplicate";
	public const string LegalSubjectRequiresExactlyOneCompany = "legal_subject_requires_exactly_one_company";
	public const string AllocationExceedsPurchase = "allocation_exceeds_purchase";
	public const string FeatureNotAllocatedToCompany = "feature_not_allocated_to_company";
	public const string CompaniesExceedMax = "companies_exceed_max";

	// Individual accounting scopes (scopeEntitlements, OD-34 contract; fail-closed)
	public const string ScopeEntitlementInvalid = "scope_entitlement_invalid";
	public const string ScopeSubjectMissing = "scope_subject_missing";
	public const string ScopeSubjectUnknown = "scope_subject_unknown";
	public const string ScopeKindNotAllowedForSubject = "scope_kind_not_allowed_for_subject";
	public const string ScopeReferenceDuplicate = "scope_reference_duplicate";
	public const string IndividualScopeLimitExceeded = "individual_scope_limit_exceeded";
	public const string TradeRequiresCompanyScope = "trade_requires_company_scope";
	public const string FeatureNotAllocatedToScope = "feature_not_allocated_to_scope";

	// Reserved for Runtime enforcement (no logic yet)
	public const string SubjectNotEntitled = "subject_not_entitled";
	public const string CompanyNotAllocatedToSubject = "company_not_allocated_to_subject";
	public const string ModuleNotAllocatedToCompany = "module_not_allocated_to_company";
	public const string ModuleNotAllocatedToScope = "module_not_allocated_to_scope";
	public const string ScopeReferenceConflictsCompany = "scope_reference_conflicts_company";
	public const string ScopeReferenceConflictsSubject = "scope_reference_conflicts_subject";
	public const string ModuleSubscriptionExpired = "module_subscription_expired";
	public const string ScopeNotAllocatedToSubject = "scope_not_allocated_to_subject";
	public const string ScopeNotEntitled = "scope_not_entitled";

	// Customer Runtime enforcement (only reachable when Licensing:SubjectEntitlementEnforcement:Enabled=true)
	public const string PayloadV3StructureInvalid = "payload_v3_structure_invalid";
	public const string DeploymentModelMismatch = "deployment_model_mismatch";
	public const string IndividualScopeNotSupported = "individual_scope_not_supported";

	// Reserved for Amendment / upgrade rules (no logic yet)
	public const string CompanySubjectChanged = "company_subject_changed";
	public const string CompanyReferencesRemoved = "company_references_removed";
	public const string ScopeReferencesRemoved = "scope_references_removed";
	public const string ScopeSubjectChanged = "scope_subject_changed";
	public const string SubjectReferencesRemoved = "subject_references_removed";
	public const string LicenseKindChanged = "license_kind_changed";
	public const string TermShortened = "term_shortened";
	public const string EntitlementReduced = "entitlement_reduced";
	public const string UpgradeDropsEntitlement = "upgrade_drops_entitlement";
	public const string PayloadFormatUpgradeNotSupported = "payload_format_upgrade_not_supported";
	public const string DeploymentModelChanged = "deployment_model_changed";
	public const string SubjectKindChanged = "subject_kind_changed";
	public const string PayloadFormatV3SuccessorNotSupported = "payload_format_v3_successor_not_supported";
}

/// <summary>
/// Structural validation of payload v3. <see cref="StructuralValidation.ValidatePayload"/> and the v1/v2 paths still
/// reject version 3; <see cref="LicenseEnvelopeValidator"/> calls this only when the Customer policy
/// (Licensing:SubjectEntitlementEnforcement:Enabled, default off) is on. Pure and side-effect free.
/// Quantities (maxUsers, MaxCount, EnumValue) are only shape-checked; pool-vs-per-company semantics are open (OD-35).
/// </summary>
public static class LicensePayloadV3Validation
{
	private static readonly Regex IdPattern = new(
		@"^[A-Za-z0-9._-]{8," + LicenseInputLimits.MaxIdChars + "}\\z",
		RegexOptions.Compiled | RegexOptions.CultureInvariant);

	private static readonly Regex CodePattern = new(
		@"^[A-Za-z0-9._-]{1," + LicenseInputLimits.MaxCodeChars + "}\\z",
		RegexOptions.Compiled | RegexOptions.CultureInvariant);

	/// <summary>Returns the distinct stable error codes (empty when the payload is structurally valid).</summary>
	public static IReadOnlyList<string> ValidatePayloadV3(LicensePayload payload)
	{
		ArgumentNullException.ThrowIfNull(payload);
		var errors = new ErrorSet();

		if (payload.FormatVersion != LicensePayload.SubjectEntitlementFormatVersion)
		{
			errors.Add(LicensePayloadV3ErrorCodes.PayloadFormatVersionUnsupported);
			return errors.Codes;
		}

		ValidateHeader(payload, errors);

		var deployment = payload.DeploymentModel;
		if (!LicenseDeploymentModels.IsValid(deployment))
		{
			errors.Add(LicensePayloadV3ErrorCodes.DeploymentModelInvalid);
		}
		else if (deployment == LicenseDeploymentModels.Dedicated && payload.LicenseKind != LicensePayload.KindPerpetual ||
				 deployment == LicenseDeploymentModels.Cloud && payload.LicenseKind != LicensePayload.KindTerm)
		{
			errors.Add(LicensePayloadV3ErrorCodes.DeploymentLicenseKindMismatch);
		}

		var subjectsByReference = ValidateSubjects(payload, deployment, errors);
		ValidateCompanies(payload, subjectsByReference, errors);
		ValidateScopes(payload, subjectsByReference, errors);
		return errors.Codes;
	}

	private static void ValidateHeader(LicensePayload payload, ErrorSet errors)
	{
		const string field = LicensePayloadV3ErrorCodes.PayloadFieldInvalid;
		if (!IsId(payload.LicenseId) || !IsId(payload.InstallationId) ||
			payload.ProductCode is null || !CodePattern.IsMatch(payload.ProductCode) ||
			payload.Sequence < 1)
		{
			errors.Add(field);
		}

		if (payload.LicenseKind is not (LicensePayload.KindPerpetual or LicensePayload.KindTerm))
		{
			errors.Add(field);
		}
		else if (payload.LicenseKind == LicensePayload.KindTerm && payload.ExpiresAtUtc is null ||
				 payload.LicenseKind == LicensePayload.KindPerpetual && payload.ExpiresAtUtc is not null)
		{
			errors.Add(field);
		}

		if (payload.NotBeforeUtc is { } nbf && payload.ExpiresAtUtc is { } exp && nbf > exp)
		{
			errors.Add(field);
		}

		if (payload.GraceDays != 0)
		{
			errors.Add(LicensePayloadV3ErrorCodes.GraceDaysNotAllowed);
		}

		// D-133: optional member, structural check only (positive and bounded). It grants nothing and is never enforced here.
		if (payload.MaxConcurrentSessions is { } maxSessions &&
			(maxSessions < 1 || maxSessions > LicenseInputLimits.MaxConcurrentSessions))
		{
			errors.Add(LicensePayloadV3ErrorCodes.MaxConcurrentSessionsInvalid);
		}

		// Installation-level dates are legacy display data: only structurally checked, never a source of rights.
		foreach (var date in new[] { payload.IssuedAtUtc, payload.NotBeforeUtc, payload.ExpiresAtUtc, payload.SupportUntilUtc, payload.UpdatesUntilUtc })
		{
			CheckUtc(date, errors);
		}

		var limits = payload.Limits;
		if (limits is null || limits.MaxCompanies is < 1 || limits.Subsystems is null || limits.Subsystems.Count > 0)
		{
			errors.Add(field); // v3 has no installation-wide subsystems
		}
	}

	private static Dictionary<string, LicenseSubjectEntitlement> ValidateSubjects(
		LicensePayload payload, string? deployment, ErrorSet errors)
	{
		var known = new Dictionary<string, LicenseSubjectEntitlement>(StringComparer.Ordinal);
		var subjects = payload.Subjects;
		if (subjects is null)
		{
			errors.Add(LicensePayloadV3ErrorCodes.SubjectsRequired);
			return known;
		}

		if (subjects.Count > LicenseInputLimits.MaxSubjectCount)
		{
			errors.Add(LicensePayloadV3ErrorCodes.SubjectsTooMany);
			return known;
		}

		foreach (var subject in subjects)
		{
			if (subject is null || !IsId(subject.SubjectReference))
			{
				errors.Add(LicensePayloadV3ErrorCodes.SubjectReferenceInvalid);
				continue;
			}

			if (!known.TryAdd(subject.SubjectReference!, subject))
			{
				errors.Add(LicensePayloadV3ErrorCodes.SubjectReferenceDuplicate);
			}

			if (!LicenseSubjectKinds.IsValid(subject.SubjectKind))
			{
				errors.Add(LicensePayloadV3ErrorCodes.SubjectKindInvalid);
			}

			var purchased = ValidateSubjectModules(subject, errors);
			ValidateModuleTerms(subject, purchased, deployment, payload.ExpiresAtUtc, errors);
			ValidateSubjectFeatures(subject, purchased, errors);
		}

		return known;
	}

	private static HashSet<string> ValidateSubjectModules(LicenseSubjectEntitlement subject, ErrorSet errors)
	{
		var purchased = new HashSet<string>(StringComparer.Ordinal);
		if (subject.Modules is null)
		{
			errors.Add(LicensePayloadV3ErrorCodes.SubjectModuleInvalid);
			return purchased;
		}

		if (subject.Modules.Count > LicenseInputLimits.MaxSubsystemCount)
		{
			errors.Add(LicensePayloadV3ErrorCodes.SubjectLimitsExceeded);
			return purchased;
		}

		foreach (var module in subject.Modules)
		{
			if (!IsModuleCode(module) || !purchased.Add(module!))
			{
				errors.Add(LicensePayloadV3ErrorCodes.SubjectModuleInvalid);
			}
		}

		return purchased;
	}

	private static void ValidateModuleTerms(
		LicenseSubjectEntitlement subject,
		HashSet<string> purchased,
		string? deployment,
		DateTimeOffset? contractEnd,
		ErrorSet errors)
	{
		var terms = subject.ModuleTerms;
		if (terms is null)
		{
			if (purchased.Count > 0)
			{
				errors.Add(LicensePayloadV3ErrorCodes.ModuleTermMissing);
			}

			return;
		}

		if (terms.Count > LicenseInputLimits.MaxModuleTermsPerSubject)
		{
			errors.Add(LicensePayloadV3ErrorCodes.SubjectLimitsExceeded);
			return;
		}

		var seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (var term in terms)
		{
			if (term?.Code is null || !purchased.Contains(term.Code))
			{
				errors.Add(LicensePayloadV3ErrorCodes.ModuleTermOrphan);
				continue;
			}

			if (!seen.Add(term.Code))
			{
				errors.Add(LicensePayloadV3ErrorCodes.ModuleTermDuplicate);
				continue;
			}

			foreach (var date in new[] { term.AccessUntil, term.SupportUntil, term.UpdatesUntil })
			{
				CheckUtc(date.Value, errors);
			}

			if (deployment == LicenseDeploymentModels.Dedicated)
			{
				if (term.AccessUntil.IsPresent)
				{
					errors.Add(LicensePayloadV3ErrorCodes.AccessUntilForbiddenInDedicated);
				}

				if (!term.SupportUntil.IsPresent || !term.UpdatesUntil.IsPresent)
				{
					errors.Add(LicensePayloadV3ErrorCodes.ModuleTermPropertyMissing);
				}
			}
			else if (deployment == LicenseDeploymentModels.Cloud)
			{
				if (!term.AccessUntil.IsPresent || term.AccessUntil.Value is not { } access)
				{
					errors.Add(LicensePayloadV3ErrorCodes.AccessUntilRequiredInCloud);
					if (term.SupportUntil.IsPresent)
					{
						errors.Add(LicensePayloadV3ErrorCodes.SupportUntilMismatchAccess);
					}

					if (term.UpdatesUntil.IsPresent)
					{
						errors.Add(LicensePayloadV3ErrorCodes.UpdatesUntilMismatchAccess);
					}

					continue;
				}

				if (contractEnd is { } end && access > end)
				{
					errors.Add(LicensePayloadV3ErrorCodes.AccessUntilExceedsContract);
				}

				if (term.SupportUntil.IsPresent && term.SupportUntil.Value != access)
				{
					errors.Add(LicensePayloadV3ErrorCodes.SupportUntilMismatchAccess);
				}

				if (term.UpdatesUntil.IsPresent && term.UpdatesUntil.Value != access)
				{
					errors.Add(LicensePayloadV3ErrorCodes.UpdatesUntilMismatchAccess);
				}
			}
		}

		if (purchased.Any(module => !seen.Contains(module)))
		{
			errors.Add(LicensePayloadV3ErrorCodes.ModuleTermMissing);
		}
	}

	private static void ValidateSubjectFeatures(
		LicenseSubjectEntitlement subject, HashSet<string> purchased, ErrorSet errors)
	{
		if (subject.Features is null)
		{
			errors.Add(LicensePayloadV3ErrorCodes.SubjectFeatureInvalid);
			return;
		}

		if (subject.Features.Count > LicenseInputLimits.MaxFeaturesPerSubject)
		{
			errors.Add(LicensePayloadV3ErrorCodes.SubjectLimitsExceeded);
			return;
		}

		var seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (var feature in subject.Features)
		{
			if (!IsValidFeature(feature, out var definition) || !seen.Add(feature!.Code!))
			{
				errors.Add(LicensePayloadV3ErrorCodes.SubjectFeatureInvalid);
				continue;
			}

			if (!purchased.Contains(definition!.RequiredModule))
			{
				errors.Add(LicensePayloadV3ErrorCodes.SubjectFeatureModuleNotPurchased);
			}
		}
	}

	private static void ValidateCompanies(
		LicensePayload payload, Dictionary<string, LicenseSubjectEntitlement> subjects, ErrorSet errors)
	{
		var companies = payload.CompanyEntitlements;
		if (companies is null)
		{
			errors.Add(LicensePayloadV3ErrorCodes.CompanyEntitlementInvalid);
			return;
		}

		if (companies.Count > LicenseInputLimits.MaxCompanyEntitlementCount ||
			payload.Limits?.MaxCompanies is { } maxCompanies && companies.Count > maxCompanies)
		{
			errors.Add(LicensePayloadV3ErrorCodes.CompaniesExceedMax);
		}

		if (companies.Count > LicenseInputLimits.MaxCompanyEntitlementCount)
		{
			return;
		}

		var seenCompanies = new HashSet<string>(StringComparer.Ordinal);
		var companiesBySubject = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
		var ownershipValid = true;
		foreach (var company in companies)
		{
			if (company is null || !IsId(company.CompanyReference))
			{
				errors.Add(LicensePayloadV3ErrorCodes.CompanyEntitlementInvalid);
				continue;
			}

			if (!seenCompanies.Add(company.CompanyReference!))
			{
				errors.Add(LicensePayloadV3ErrorCodes.CompanyReferenceDuplicate);
			}

			if (company.MaxUsers < 1 || company.MaxUsers > LicenseInputLimits.MaxUsersPerCompany)
			{
				errors.Add(LicensePayloadV3ErrorCodes.CompanyEntitlementInvalid);
			}

			LicenseSubjectEntitlement? subject = null;
			if (string.IsNullOrEmpty(company.SubjectReference))
			{
				errors.Add(LicensePayloadV3ErrorCodes.CompanySubjectMissing);
				ownershipValid = false;
			}
			else if (!subjects.TryGetValue(company.SubjectReference, out subject))
			{
				errors.Add(LicensePayloadV3ErrorCodes.CompanySubjectUnknown);
				ownershipValid = false;
			}
			else
			{
				// Count distinct CompanyReference allocations, not duplicate rows: a duplicate reference is
				// already rejected above and must not manufacture an additional cardinality diagnosis.
				if (!companiesBySubject.TryGetValue(company.SubjectReference!, out var references))
				{
					references = new HashSet<string>(StringComparer.Ordinal);
					companiesBySubject.Add(company.SubjectReference!, references);
				}

				references.Add(company.CompanyReference!);
			}

			var allocated = ValidateAllocatedModules(
				company.Modules, subject, LicensePayloadV3ErrorCodes.CompanyEntitlementInvalid, errors);
			ValidateAllocatedFeatures(
				company.Features, subject, allocated,
				LicensePayloadV3ErrorCodes.CompanyEntitlementInvalid,
				LicensePayloadV3ErrorCodes.FeatureNotAllocatedToCompany,
				errors);
		}

		// Unknown ownership is the root cause; cardinality cannot be meaningfully diagnosed from it.
		if (!ownershipValid) return;
		foreach (var subject in subjects.Values)
		{
			if (subject.SubjectKind == LicenseSubjectKinds.Legal &&
				(!companiesBySubject.TryGetValue(subject.SubjectReference!, out var references) || references.Count != 1))
			{
				errors.Add(LicensePayloadV3ErrorCodes.LegalSubjectRequiresExactlyOneCompany);
			}
		}
	}

	/// <summary>
	/// Individual accounting scopes (scopeEntitlements). A scope is licensed from exactly one Subject of kind
	/// individual and never from a legal one; it never counts toward <c>limits.maxCompanies</c>; Trade stays
	/// Company-only (D-059). Allocation rules are the Company rules (shared helpers), with scope-specific codes.
	/// </summary>
	private static void ValidateScopes(
		LicensePayload payload, Dictionary<string, LicenseSubjectEntitlement> subjects, ErrorSet errors)
	{
		var scopes = payload.ScopeEntitlements;
		if (scopes is null)
		{
			return; // optional member
		}

		if (scopes.Count > LicenseInputLimits.MaxScopeEntitlementCount)
		{
			errors.Add(LicensePayloadV3ErrorCodes.ScopeEntitlementInvalid);
			return;
		}

		var seenScopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var scopesBySubject = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
		foreach (var scope in scopes)
		{
			if (scope is null || !IsId(scope.ScopeReference))
			{
				errors.Add(LicensePayloadV3ErrorCodes.ScopeEntitlementInvalid);
				continue;
			}

			// A scopeReference must never equal any companyReference: a shared identifier could be applied to the wrong
			// kind of owner by a reference-keyed lookup (confused deputy). Rejecting it is cheap and fail-closed.
			// The identifier pattern is case-sensitive but a Customer database may compare case-insensitively, so the
			// collision check is case-insensitive too.
			if (payload.CompanyEntitlements?.Any(company => company is not null &&
					string.Equals(company.CompanyReference, scope.ScopeReference, StringComparison.OrdinalIgnoreCase)) == true)
			{
				errors.Add(LicensePayloadV3ErrorCodes.ScopeReferenceConflictsCompany);
				continue;
			}

			if (payload.Subjects?.Any(subject => subject is not null &&
					string.Equals(subject.SubjectReference, scope.ScopeReference, StringComparison.OrdinalIgnoreCase)) == true)
			{
				errors.Add(LicensePayloadV3ErrorCodes.ScopeReferenceConflictsSubject);
				continue;
			}

			// One scopeReference can appear once: this also covers "one scope owned by two subjects".
			if (!seenScopes.Add(scope.ScopeReference!))
			{
				errors.Add(LicensePayloadV3ErrorCodes.ScopeReferenceDuplicate);
			}

			if (!LicenseScopeKinds.IsValid(scope.ScopeKind) ||
				scope.MaxUsers < 1 || scope.MaxUsers > LicenseInputLimits.MaxUsersPerCompany)
			{
				errors.Add(LicensePayloadV3ErrorCodes.ScopeEntitlementInvalid);
			}

			LicenseSubjectEntitlement? subject = null;
			if (string.IsNullOrEmpty(scope.SubjectReference))
			{
				errors.Add(LicensePayloadV3ErrorCodes.ScopeSubjectMissing);
			}
			else if (!subjects.TryGetValue(scope.SubjectReference, out subject))
			{
				errors.Add(LicensePayloadV3ErrorCodes.ScopeSubjectUnknown);
			}
			else if (subject.SubjectKind != LicenseSubjectKinds.Individual)
			{
				errors.Add(LicensePayloadV3ErrorCodes.ScopeKindNotAllowedForSubject);
			}
			else
			{
				if (!scopesBySubject.TryGetValue(scope.SubjectReference!, out var owned))
				{
					owned = new HashSet<string>(StringComparer.Ordinal);
					scopesBySubject.Add(scope.SubjectReference!, owned);
				}

				owned.Add(scope.ScopeReference!);
			}

			var allocated = ValidateAllocatedModules(
				scope.Modules, subject, LicensePayloadV3ErrorCodes.ScopeEntitlementInvalid, errors);
			ValidateAllocatedFeatures(
				scope.Features, subject, allocated,
				LicensePayloadV3ErrorCodes.ScopeEntitlementInvalid,
				LicensePayloadV3ErrorCodes.FeatureNotAllocatedToScope,
				errors);

			if (allocated.Contains(LicenseSubsystemCodes.TradeImport) ||
				scope.Features is { } scopeFeatures && scopeFeatures.Any(feature =>
					feature?.Code is not null &&
					LicenseFeatureCatalog.TryGetDefinition(feature.Code, out var definition) &&
					string.Equals(definition?.RequiredModule, LicenseSubsystemCodes.TradeImport, StringComparison.Ordinal)))
			{
				errors.Add(LicensePayloadV3ErrorCodes.TradeRequiresCompanyScope);
			}
		}

		// NOTE: at most one individual scope per Subject is a TEMPORARY CONSERVATIVE limit pending open decision
		// OD-34. It is NOT a permanent product decision; relax it only through an explicit owner decision/ADR.
		if (scopesBySubject.Values.Any(owned => owned.Count > 1))
		{
			errors.Add(LicensePayloadV3ErrorCodes.IndividualScopeLimitExceeded);
		}
	}

	private static HashSet<string> ValidateAllocatedModules(
		IReadOnlyList<string>? allocatedModules, LicenseSubjectEntitlement? subject, string invalidCode, ErrorSet errors)
	{
		var allocated = new HashSet<string>(StringComparer.Ordinal);
		if (allocatedModules is null || allocatedModules.Count > LicenseInputLimits.MaxSubsystemCount)
		{
			errors.Add(invalidCode);
			return allocated;
		}

		var purchased = subject?.Modules is { } modules ? new HashSet<string>(modules.Where(m => m is not null), StringComparer.Ordinal) : null;
		foreach (var module in allocatedModules)
		{
			if (!IsModuleCode(module) || !allocated.Add(module!))
			{
				errors.Add(invalidCode);
				continue;
			}

			if (purchased is not null && !purchased.Contains(module!))
			{
				errors.Add(LicensePayloadV3ErrorCodes.AllocationExceedsPurchase);
			}
		}

		return allocated;
	}

	private static void ValidateAllocatedFeatures(
		IReadOnlyList<LicenseFeatureEntitlement?>? allocatedFeatures,
		LicenseSubjectEntitlement? subject,
		HashSet<string> allocatedModules,
		string invalidCode,
		string notAllocatedCode,
		ErrorSet errors)
	{
		if (allocatedFeatures is null || allocatedFeatures.Count > LicenseInputLimits.MaxFeaturesPerCompany)
		{
			errors.Add(invalidCode);
			return;
		}

		HashSet<string>? purchasedFeatures = subject?.Features is { } features
			? new HashSet<string>(features.Where(f => f?.Code is not null).Select(f => f!.Code!), StringComparer.Ordinal)
			: null;
		// Boolean purchases only: a company may not enable what its Subject bought disabled. MaxCount/EnumValue
		// comparison stays deferred (OD-35).
		var purchasedEnabled = subject?.Features is { } purchased
			? purchased
				.Where(f => f?.Code is not null && f.Type == LicenseFeatureValueTypes.Enabled)
				.GroupBy(f => f!.Code!, StringComparer.Ordinal)
				.ToDictionary(g => g.Key, g => g.Any(f => f!.Enabled == true), StringComparer.Ordinal)
			: null;
		var seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (var feature in allocatedFeatures)
		{
			if (!IsValidFeature(feature, out var definition) || !seen.Add(feature!.Code!))
			{
				errors.Add(invalidCode);
				continue;
			}

			if (purchasedFeatures is not null && !purchasedFeatures.Contains(feature.Code!))
			{
				errors.Add(LicensePayloadV3ErrorCodes.AllocationExceedsPurchase);
			}
			else if (feature.Type == LicenseFeatureValueTypes.Enabled && feature.Enabled == true &&
					 purchasedEnabled is not null &&
					 purchasedEnabled.TryGetValue(feature.Code!, out var subjectEnabled) && !subjectEnabled)
			{
				errors.Add(LicensePayloadV3ErrorCodes.AllocationExceedsPurchase);
			}

			if (!allocatedModules.Contains(definition!.RequiredModule))
			{
				errors.Add(notAllocatedCode);
			}
		}
	}

	/// <summary>Code in catalog, wire type equal to the catalog type, and exactly the one value field of that type.</summary>
	private static bool IsValidFeature(LicenseFeatureEntitlement? feature, out LicenseFeatureDefinition? definition)
	{
		definition = null;
		if (feature?.Code is null || !CodePattern.IsMatch(feature.Code) ||
			!LicenseFeatureCatalog.TryGetDefinition(feature.Code, out definition) || definition is null ||
			!string.Equals(feature.Type, definition.ValueType, StringComparison.Ordinal))
		{
			return false;
		}

		var hasEnabled = feature.Enabled.HasValue;
		var hasMaxCount = feature.MaxCount.HasValue;
		var hasEnumValue = feature.EnumValue is not null;
		return feature.Type switch
		{
			LicenseFeatureValueTypes.Enabled => hasEnabled && !hasMaxCount && !hasEnumValue,
			LicenseFeatureValueTypes.MaxCount => hasMaxCount && !hasEnabled && !hasEnumValue &&
				feature.MaxCount is >= 0 and <= LicenseInputLimits.MaxFeatureCount,
			LicenseFeatureValueTypes.Enum => !hasEnabled && !hasMaxCount && hasEnumValue &&
				feature.EnumValue!.Length <= LicenseInputLimits.MaxFeatureEnumValueChars &&
				CodePattern.IsMatch(feature.EnumValue),
			_ => false
		};
	}

	private static bool IsId(string? value) => value is not null && IdPattern.IsMatch(value);

	private static bool IsModuleCode(string? value) =>
		value is not null && CodePattern.IsMatch(value) && LicenseSubsystemCodes.IsAllowedCompanyModule(value);

	private static void CheckUtc(DateTimeOffset? value, ErrorSet errors)
	{
		if (value is { } v && v.Offset != TimeSpan.Zero)
		{
			errors.Add(LicensePayloadV3ErrorCodes.TimestampNotUtc);
		}
	}

	private sealed class ErrorSet
	{
		private readonly List<string> _codes = [];
		public IReadOnlyList<string> Codes => _codes;

		public void Add(string code)
		{
			if (!_codes.Contains(code))
			{
				_codes.Add(code);
			}
		}
	}
}
