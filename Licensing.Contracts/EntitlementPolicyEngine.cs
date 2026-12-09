namespace Faranou.Licensing.Contracts;

/// <summary>
/// Pure, side-effect-free decisions over a validated <see cref="LicensePayload"/>.
/// Callers must already have performed signature, installation-binding and revocation checks
/// (via <c>ICustomerLicenseRuntimeEvaluator</c> / envelope validators). This engine never
/// grants rights when data is missing or ambiguous (fail-closed).
/// </summary>
public static class EntitlementPolicyEngine
{
	public sealed record Decision(bool Allowed, string? DenyCode)
	{
		public static Decision Allow() => new(true, null);
		public static Decision Deny(string code) => new(false, code);
	}

	public sealed record SeatDecision(bool Allowed, int ActiveCount, int MaxUsers, string? DenyCode)
	{
		public static SeatDecision Allow(int active, int max) => new(true, active, max, null);
		public static SeatDecision Deny(int active, int max, string code) => new(false, active, max, code);
	}

	/// <summary>
	/// Resolves the company entitlement entry. Returns null when the payload is not v2,
	/// the company list is absent, or the reference is not present (fail-closed for v2).
	/// For legacy v1 payloads, company-scoped checks are not supported and return null.
	/// </summary>
	public static CompanyLicenseEntitlement? ResolveCompany(
		LicensePayload payload,
		string? companyReference)
	{
		if (payload is null)
			return null;

		if (payload.FormatVersion != LicensePayload.CurrentFormatVersion)
			return null; // v1 has no company list; do not invent rights

		if (string.IsNullOrWhiteSpace(companyReference))
			return null;

		var list = payload.CompanyEntitlements;
		if (list is null || list.Count == 0)
			return null;

		foreach (var item in list)
		{
			if (item is null)
				continue;
			if (string.Equals(item.CompanyReference, companyReference, StringComparison.Ordinal))
				return item;
		}

		return null;
	}

	/// <summary>
	/// Company must appear in the v2 entitlement list. Absence is deny.
	/// </summary>
	public static Decision EvaluateCompany(LicensePayload payload, string? companyReference)
	{
		var company = ResolveCompany(payload, companyReference);
		if (company is null)
			return Decision.Deny("company_not_entitled");
		return Decision.Allow();
	}

	/// <summary>
	/// Module must be listed for the company. Unknown or absent module is deny.
	/// TRADE_IMPORT is accepted only when present in the company modules list (v2).
	/// </summary>
	public static Decision EvaluateModule(
		LicensePayload payload,
		string? companyReference,
		string? moduleCode)
	{
		if (string.IsNullOrWhiteSpace(moduleCode))
			return Decision.Deny("module_code_invalid");

		if (!LicenseSubsystemCodes.IsAllowedCompanyModule(moduleCode))
			return Decision.Deny("module_code_unknown");

		var company = ResolveCompany(payload, companyReference);
		if (company is null)
			return Decision.Deny("company_not_entitled");

		var modules = company.Modules;
		if (modules is null || modules.Count == 0)
			return Decision.Deny("module_not_entitled");

		foreach (var m in modules)
		{
			if (string.Equals(m, moduleCode, StringComparison.Ordinal))
				return Decision.Allow();
		}

		return Decision.Deny("module_not_entitled");
	}

	/// <summary>
	/// Feature must be present and valid for the company. Type mismatch or missing value is deny.
	/// </summary>
	public static Decision EvaluateFeature(
		LicensePayload payload,
		string? companyReference,
		string? featureCode,
		int? requestedCount = null)
	{
		if (string.IsNullOrWhiteSpace(featureCode))
			return Decision.Deny("feature_code_invalid");

		if (!LicenseFeatureCatalog.TryGetDefinition(featureCode, out var definition) || definition is null)
			return Decision.Deny("feature_code_unknown");

		// Feature requires its owning module to be entitled.
		var moduleDecision = EvaluateModule(payload, companyReference, definition.RequiredModule);
		if (!moduleDecision.Allowed)
			return Decision.Deny(moduleDecision.DenyCode ?? "module_not_entitled");

		var company = ResolveCompany(payload, companyReference);
		if (company is null)
			return Decision.Deny("company_not_entitled");

		var features = company.Features;
		if (features is null || features.Count == 0)
			return Decision.Deny("feature_not_entitled");

		LicenseFeatureEntitlement? match = null;
		foreach (var f in features)
		{
			if (f is null)
				continue;
			if (string.Equals(f.Code, featureCode, StringComparison.Ordinal))
			{
				match = f;
				break;
			}
		}

		if (match is null)
			return Decision.Deny("feature_not_entitled");

		return EvaluateFeatureValue(match, definition, requestedCount);
	}

	/// <summary>Shared by v2 and v3: the allocated feature entry must match the catalog type and carry a usable value.</summary>
	static Decision EvaluateFeatureValue(
		LicenseFeatureEntitlement match,
		LicenseFeatureDefinition definition,
		int? requestedCount)
	{
		if (!string.Equals(match.Type, definition.ValueType, StringComparison.Ordinal))
			return Decision.Deny("feature_type_mismatch");

		return definition.ValueType switch
		{
			LicenseFeatureValueTypes.Enabled =>
				match.Enabled == true
					? Decision.Allow()
					: Decision.Deny("feature_disabled"),

			LicenseFeatureValueTypes.MaxCount =>
				EvaluateMaxCount(match.MaxCount, requestedCount),

			LicenseFeatureValueTypes.Enum =>
				// Enum values are reserved until product-approved list exists.
				Decision.Deny("feature_enum_not_supported"),

			_ => Decision.Deny("feature_type_unknown")
		};
	}

	// ------------------------------------------------------------------------------------------------
	// Payload v3 (D-137 stage 2): Subject -> Company -> Module/Feature. Pure and fail-closed.
	// The v3 methods accept only FormatVersion 3 and the v1/v2 methods above keep returning "not entitled"
	// for v3 (ResolveCompany requires v2). IsSupportedFormatVersion still rejects v3; the Customer runtime hands a
	// v3 payload to these methods only after LicenseEnvelopeValidator accepted it under the explicit
	// Licensing:SubjectEntitlementEnforcement:Enabled switch (default off). A caller must have run
	// signature/binding/revocation checks and LicensePayloadV3Validation.ValidatePayloadV3; the policy
	// nevertheless re-checks every allocation link it depends on and never invents a right.
	// Seats (maxUsers) are intentionally not evaluated for v3: the quantity pool is open decision OD-35.
	// ------------------------------------------------------------------------------------------------

	sealed record V3Allocation(
		IReadOnlyList<string>? Modules,
		IReadOnlyList<LicenseFeatureEntitlement?>? Features,
		LicenseSubjectEntitlement? Subject,
		bool IsScope,
		string? DenyCode)
	{
		public static V3Allocation Deny(string code) => new(null, null, null, false, code);
	}

	/// <summary>
	/// Company must be allocated from exactly one existing Subject of the payload (v3).
	/// </summary>
	public static Decision EvaluateCompanyV3(LicensePayload payload, string? companyReference)
	{
		var allocation = ResolveAllocationV3(payload, companyReference);
		return allocation.DenyCode is null ? Decision.Allow() : Decision.Deny(allocation.DenyCode);
	}

	/// <summary>
	/// Module must be allocated to the company, purchased by its Subject, have a module term, and be inside its
	/// access period: Dedicated has no access end date (support/updates dates never close access); Cloud requires
	/// <c>accessUntilUtc</c> and denies from that instant on. The comparison uses <paramref name="nowUtc"/>;
	/// a module that expires never affects another module or Subject.
	/// </summary>
	public static Decision EvaluateModuleV3(
		LicensePayload payload,
		string? companyReference,
		string? moduleCode,
		DateTimeOffset nowUtc)
		=> EvaluateModuleCoreV3(payload, ResolveAllocationV3(payload, companyReference), moduleCode, nowUtc);

	/// <summary>
	/// Feature must be allocated to the company (a Subject purchase alone grants nothing), purchased by its
	/// Subject, and its owning module must itself be allowed at <paramref name="nowUtc"/>.
	/// </summary>
	public static Decision EvaluateFeatureV3(
		LicensePayload payload,
		string? companyReference,
		string? featureCode,
		DateTimeOffset nowUtc,
		int? requestedCount = null)
		=> EvaluateFeatureCoreV3(payload, ResolveAllocationV3(payload, companyReference), featureCode, nowUtc, requestedCount);

	/// <summary>
	/// Individual accounting scope (v3 <c>scopeEntitlements</c>) must exist exactly once, be of kind individual and
	/// be allocated from exactly one existing Subject of kind individual. Pure contract evaluation: no Runtime
	/// AccountingScope exists yet, so nothing in the Customer host calls this to grant access.
	/// </summary>
	public static Decision EvaluateScopeV3(LicensePayload payload, string? scopeReference)
	{
		var allocation = ResolveScopeAllocationV3(payload, scopeReference);
		return allocation.DenyCode is null ? Decision.Allow() : Decision.Deny(allocation.DenyCode);
	}

	/// <summary>
	/// Same rules as <see cref="EvaluateModuleV3"/> for a scope (Cloud per-module <c>accessUntilUtc</c>, Dedicated
	/// perpetual). <c>TRADE_IMPORT</c> is always denied for a scope: Trade stays Company-only (D-059).
	/// </summary>
	public static Decision EvaluateScopeModuleV3(
		LicensePayload payload,
		string? scopeReference,
		string? moduleCode,
		DateTimeOffset nowUtc)
		=> EvaluateModuleCoreV3(payload, ResolveScopeAllocationV3(payload, scopeReference), moduleCode, nowUtc);

	/// <summary>Same rules as <see cref="EvaluateFeatureV3"/> for a scope.</summary>
	public static Decision EvaluateScopeFeatureV3(
		LicensePayload payload,
		string? scopeReference,
		string? featureCode,
		DateTimeOffset nowUtc,
		int? requestedCount = null)
		=> EvaluateFeatureCoreV3(payload, ResolveScopeAllocationV3(payload, scopeReference), featureCode, nowUtc, requestedCount);

	static Decision EvaluateModuleCoreV3(
		LicensePayload payload,
		V3Allocation allocation,
		string? moduleCode,
		DateTimeOffset nowUtc)
	{
		if (allocation.DenyCode is not null)
			return Decision.Deny(allocation.DenyCode);

		if (string.IsNullOrWhiteSpace(moduleCode))
			return Decision.Deny("module_code_invalid");

		if (!LicenseSubsystemCodes.IsAllowedCompanyModule(moduleCode))
			return Decision.Deny("module_code_unknown");

		if (allocation.IsScope && string.Equals(moduleCode, LicenseSubsystemCodes.TradeImport, StringComparison.Ordinal))
			return Decision.Deny(LicensePayloadV3ErrorCodes.TradeRequiresCompanyScope);

		var subject = allocation.Subject!;

		if (!ContainsOrdinal(allocation.Modules, moduleCode))
			return Decision.Deny(allocation.IsScope
				? LicensePayloadV3ErrorCodes.ModuleNotAllocatedToScope
				: LicensePayloadV3ErrorCodes.ModuleNotAllocatedToCompany);

		if (!ContainsOrdinal(subject.Modules, moduleCode))
			return Decision.Deny(LicensePayloadV3ErrorCodes.SubjectNotEntitled);

		LicenseModuleTerm? term = null;
		if (subject.ModuleTerms is not null)
		{
			foreach (var candidate in subject.ModuleTerms)
			{
				if (candidate is not null && string.Equals(candidate.Code, moduleCode, StringComparison.Ordinal))
				{
					term = candidate;
					break;
				}
			}
		}

		if (term is null)
			return Decision.Deny(LicensePayloadV3ErrorCodes.ModuleTermMissing);

		switch (payload.DeploymentModel)
		{
			case LicenseDeploymentModels.Dedicated:
				return term.AccessUntil.IsPresent
					? Decision.Deny(LicensePayloadV3ErrorCodes.AccessUntilForbiddenInDedicated)
					: Decision.Allow();

			case LicenseDeploymentModels.Cloud:
				if (!term.AccessUntil.IsPresent || term.AccessUntil.Value is not { } accessUntil)
					return Decision.Deny(LicensePayloadV3ErrorCodes.AccessUntilRequiredInCloud);

				return nowUtc < accessUntil
					? Decision.Allow()
					: Decision.Deny(LicensePayloadV3ErrorCodes.ModuleSubscriptionExpired);

			default:
				return Decision.Deny(LicensePayloadV3ErrorCodes.DeploymentModelInvalid);
		}
	}

	static Decision EvaluateFeatureCoreV3(
		LicensePayload payload,
		V3Allocation allocation,
		string? featureCode,
		DateTimeOffset nowUtc,
		int? requestedCount)
	{
		if (allocation.DenyCode is not null)
			return Decision.Deny(allocation.DenyCode);

		if (string.IsNullOrWhiteSpace(featureCode))
			return Decision.Deny("feature_code_invalid");

		if (!LicenseFeatureCatalog.TryGetDefinition(featureCode, out var definition) || definition is null)
			return Decision.Deny("feature_code_unknown");

		var moduleDecision = EvaluateModuleCoreV3(payload, allocation, definition.RequiredModule, nowUtc);
		if (!moduleDecision.Allowed)
			return moduleDecision;

		var allocated = FindFeature(allocation.Features, featureCode);
		if (allocated is null)
			return Decision.Deny(allocation.IsScope
				? LicensePayloadV3ErrorCodes.FeatureNotAllocatedToScope
				: LicensePayloadV3ErrorCodes.FeatureNotAllocatedToCompany);

		var purchased = FindFeature(allocation.Subject!.Features, featureCode);
		if (purchased is null)
			return Decision.Deny(LicensePayloadV3ErrorCodes.SubjectNotEntitled);

		var allocatedDecision = EvaluateFeatureValue(allocated, definition, requestedCount);
		if (!allocatedDecision.Allowed)
			return allocatedDecision;

		// The company can never hold more than its Subject bought: the purchased value must allow the same
		// request (enabled: both true; max_count: the lower of the two caps applies). Quantity pooling
		// across companies stays open decision OD-35.
		return EvaluateFeatureValue(purchased, definition, requestedCount).Allowed
			? allocatedDecision
			: Decision.Deny(LicensePayloadV3ErrorCodes.AllocationExceedsPurchase);
	}

	static V3Allocation ResolveAllocationV3(LicensePayload? payload, string? companyReference)
	{
		if (payload is null || payload.FormatVersion != LicensePayload.SubjectEntitlementFormatVersion)
			return V3Allocation.Deny("payload_format_v3_required");

		if (string.IsNullOrWhiteSpace(companyReference))
			return V3Allocation.Deny("company_not_entitled");

		CompanyLicenseEntitlement? company = null;
		if (payload.CompanyEntitlements is not null)
		{
			foreach (var item in payload.CompanyEntitlements)
			{
				if (item is not null && string.Equals(item.CompanyReference, companyReference, StringComparison.Ordinal))
				{
					if (company is not null)
						return V3Allocation.Deny(LicensePayloadV3ErrorCodes.CompanyReferenceDuplicate);

					company = item;
				}
			}
		}

		if (company is null)
			return V3Allocation.Deny("company_not_entitled");

		if (string.IsNullOrWhiteSpace(company.SubjectReference))
			return V3Allocation.Deny(LicensePayloadV3ErrorCodes.CompanyNotAllocatedToSubject);

		var (subject, subjectDeny) = FindSubjectV3(payload, company.SubjectReference);
		return subject is null
			? V3Allocation.Deny(subjectDeny!)
			: new V3Allocation(company.Modules, company.Features, subject, false, null);
	}

	static V3Allocation ResolveScopeAllocationV3(LicensePayload? payload, string? scopeReference)
	{
		if (payload is null || payload.FormatVersion != LicensePayload.SubjectEntitlementFormatVersion)
			return V3Allocation.Deny("payload_format_v3_required");

		if (string.IsNullOrWhiteSpace(scopeReference))
			return V3Allocation.Deny(LicensePayloadV3ErrorCodes.ScopeNotEntitled);

		ScopeLicenseEntitlement? scope = null;
		if (payload.ScopeEntitlements is not null)
		{
			foreach (var item in payload.ScopeEntitlements)
			{
				if (item is not null && string.Equals(item.ScopeReference, scopeReference, StringComparison.Ordinal))
				{
					if (scope is not null)
						return V3Allocation.Deny(LicensePayloadV3ErrorCodes.ScopeReferenceDuplicate);

					scope = item;
				}
			}
		}

		if (scope is null)
			return V3Allocation.Deny(LicensePayloadV3ErrorCodes.ScopeNotEntitled);

		if (!LicenseScopeKinds.IsValid(scope.ScopeKind))
			return V3Allocation.Deny(LicensePayloadV3ErrorCodes.ScopeEntitlementInvalid);

		if (string.IsNullOrWhiteSpace(scope.SubjectReference))
			return V3Allocation.Deny(LicensePayloadV3ErrorCodes.ScopeNotAllocatedToSubject);

		var (subject, subjectDeny) = FindSubjectV3(payload, scope.SubjectReference);
		if (subject is null)
			return V3Allocation.Deny(subjectDeny!);

		// A scope can only be licensed from an Individual Subject; a legal Subject needs a Company (B3/B10).
		return subject.SubjectKind == LicenseSubjectKinds.Individual
			? new V3Allocation(scope.Modules, scope.Features, subject, true, null)
			: V3Allocation.Deny(LicensePayloadV3ErrorCodes.ScopeKindNotAllowedForSubject);
	}

	static (LicenseSubjectEntitlement? Subject, string? DenyCode) FindSubjectV3(LicensePayload payload, string subjectReference)
	{
		LicenseSubjectEntitlement? subject = null;
		if (payload.Subjects is not null)
		{
			foreach (var item in payload.Subjects)
			{
				if (item is not null && string.Equals(item.SubjectReference, subjectReference, StringComparison.Ordinal))
				{
					if (subject is not null)
						return (null, LicensePayloadV3ErrorCodes.SubjectReferenceDuplicate);

					subject = item;
				}
			}
		}

		return subject is null ? (null, LicensePayloadV3ErrorCodes.SubjectNotEntitled) : (subject, null);
	}

	static bool ContainsOrdinal(IReadOnlyList<string>? values, string code)
	{
		if (values is null)
			return false;

		foreach (var value in values)
		{
			if (string.Equals(value, code, StringComparison.Ordinal))
				return true;
		}

		return false;
	}

	static LicenseFeatureEntitlement? FindFeature(IReadOnlyList<LicenseFeatureEntitlement?>? features, string code)
	{
		if (features is null)
			return null;

		foreach (var feature in features)
		{
			if (feature is not null && string.Equals(feature.Code, code, StringComparison.Ordinal))
				return feature;
		}

		return null;
	}

	static Decision EvaluateMaxCount(int? maxCount, int? requestedCount)
	{
		if (maxCount is null || maxCount < 0)
			return Decision.Deny("feature_limit_invalid");

		if (requestedCount is null)
			return Decision.Allow(); // presence check only

		if (requestedCount < 0)
			return Decision.Deny("feature_request_invalid");

		return requestedCount <= maxCount
			? Decision.Allow()
			: Decision.Deny("feature_limit_exceeded");
	}

	/// <summary>
	/// Seat capacity for a company. <paramref name="activeHumanMembershipCount"/> must be the
	/// count of active human memberships already resolved from the database by the caller.
	/// Policy is block-new: when active >= MaxUsers the decision is deny.
	/// MaxUsers <= 0 is treated as deny (no seats granted).
	/// </summary>
	public static SeatDecision EvaluateSeatCapacity(
		LicensePayload payload,
		string? companyReference,
		int activeHumanMembershipCount)
	{
		if (activeHumanMembershipCount < 0)
			return SeatDecision.Deny(0, 0, "seat_count_invalid");

		var company = ResolveCompany(payload, companyReference);
		if (company is null)
			return SeatDecision.Deny(activeHumanMembershipCount, 0, "company_not_entitled");

		var max = company.MaxUsers;
		if (max <= 0)
			return SeatDecision.Deny(activeHumanMembershipCount, max, "seat_limit_zero");

		if (activeHumanMembershipCount >= max)
			return SeatDecision.Deny(activeHumanMembershipCount, max, "seat_limit_reached");

		return SeatDecision.Allow(activeHumanMembershipCount, max);
	}

	/// <summary>
	/// Legacy v1 installation-wide subsystem allowlist. Used only when FormatVersion == 1.
	/// Does not grant company-scoped or Trade rights.
	/// </summary>
	public static Decision EvaluateLegacySubsystem(LicensePayload payload, string? subsystemCode)
	{
		if (payload is null || payload.FormatVersion != LicensePayload.LegacyFormatVersion)
			return Decision.Deny("legacy_payload_required");

		if (string.IsNullOrWhiteSpace(subsystemCode))
			return Decision.Deny("module_code_invalid");

		if (!LicenseSubsystemCodes.IsAllowed(subsystemCode))
			return Decision.Deny("module_code_unknown");

		var list = payload.Limits.Subsystems;
		if (list is null || list.Count == 0)
			return Decision.Deny("module_not_entitled");

		foreach (var s in list)
		{
			if (string.Equals(s, subsystemCode, StringComparison.Ordinal))
				return Decision.Allow();
		}

		return Decision.Deny("module_not_entitled");
	}
}
