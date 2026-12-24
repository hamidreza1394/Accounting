namespace Faranou.Licensing.Contracts;

/// <summary>
/// Pure successor rules for an already signature-verified payload. Callers must validate both
/// source envelopes first. This helper does not authenticate signatures or persist replay state.
/// </summary>
public static class LicenseRevisionRules
{
	public static bool TryValidateSuccessor(
		LicensePayload current,
		LicensePayload candidate,
		out string? errorCode)
	{
		ArgumentNullException.ThrowIfNull(current);
		ArgumentNullException.ThrowIfNull(candidate);
		errorCode = null;

		if (current.FormatVersion == LicensePayload.SubjectEntitlementFormatVersion ||
			candidate.FormatVersion == LicensePayload.SubjectEntitlementFormatVersion)
		{
			return TryValidateSubjectEntitlementSuccessor(current, candidate, out errorCode);
		}

		if (!IsStructurallyValid(current))
		{
			errorCode = "current_payload_invalid";
			return false;
		}

		if (!IsStructurallyValid(candidate))
		{
			errorCode = "candidate_payload_invalid";
			return false;
		}

		if (!string.Equals(current.LicenseId, candidate.LicenseId, StringComparison.Ordinal))
		{
			errorCode = "license_id_changed";
			return false;
		}

		if (!string.Equals(current.InstallationId, candidate.InstallationId, StringComparison.Ordinal))
		{
			errorCode = "installation_id_changed";
			return false;
		}

		if (!string.Equals(current.ProductCode, candidate.ProductCode, StringComparison.Ordinal))
		{
			errorCode = "product_code_changed";
			return false;
		}

		if (candidate.FormatVersion < current.FormatVersion)
		{
			errorCode = "payload_format_downgrade";
			return false;
		}

		if (candidate.Sequence <= current.Sequence)
		{
			errorCode = "sequence_not_increasing";
			return false;
		}

		// A v2 payload may gain a deployment model but never lose or change one.
		if (current.DeploymentModel is not null &&
			!string.Equals(current.DeploymentModel, candidate.DeploymentModel, StringComparison.Ordinal))
		{
			errorCode = LicensePayloadV3ErrorCodes.DeploymentModelChanged;
			return false;
		}

		// A v1 -> v2 step may introduce CompanyReferences for the first time. Once a v2 payload
		// exists the set is immutable: no reference may be changed, removed, replaced or added.
		// Both payloads passed StructuralValidation above, so entries are non-null, valid and unique.
		if (current.FormatVersion == LicensePayload.CurrentFormatVersion &&
			candidate.FormatVersion == LicensePayload.CurrentFormatVersion &&
			!CompanyReferences(current).SetEquals(CompanyReferences(candidate)))
		{
			errorCode = "company_references_changed";
			return false;
		}

		return true;
	}

	private static bool TryValidateSubjectEntitlementSuccessor(
		LicensePayload current,
		LicensePayload candidate,
		out string? errorCode)
	{
		errorCode = null;
		if (!IsStructurallyValid(current))
		{
			errorCode = "current_payload_invalid";
			return false;
		}

		if (!IsStructurallyValid(candidate))
		{
			errorCode = "candidate_payload_invalid";
			return false;
		}

		if (!string.Equals(current.LicenseId, candidate.LicenseId, StringComparison.Ordinal))
		{
			errorCode = "license_id_changed";
			return false;
		}

		if (!string.Equals(current.InstallationId, candidate.InstallationId, StringComparison.Ordinal))
		{
			errorCode = "installation_id_changed";
			return false;
		}

		if (!string.Equals(current.ProductCode, candidate.ProductCode, StringComparison.Ordinal))
		{
			errorCode = "product_code_changed";
			return false;
		}

		if (candidate.FormatVersion < current.FormatVersion)
		{
			errorCode = "payload_format_downgrade";
			return false;
		}

		if (candidate.Sequence <= current.Sequence)
		{
			errorCode = "sequence_not_increasing";
			return false;
		}

		if (current.FormatVersion < LicensePayload.SubjectEntitlementFormatVersion)
		{
			// A v2 payload may gain a deployment model (v2 or v3 successor) but never lose or change one.
			if (current.DeploymentModel is not null &&
				!string.Equals(current.DeploymentModel, candidate.DeploymentModel, StringComparison.Ordinal))
			{
				errorCode = LicensePayloadV3ErrorCodes.DeploymentModelChanged;
				return false;
			}

			// v1 has no Company entitlement contract. Inventing Subjects, ownership or allocations
			// while upgrading would fabricate commercial rights; only the documented v2 -> v3
			// conversion is supported. v3 -> v2 was rejected by the downgrade check above.
			if (current.FormatVersion != LicensePayload.CurrentFormatVersion)
			{
				errorCode = LicensePayloadV3ErrorCodes.PayloadFormatUpgradeNotSupported;
				return false;
			}

			if (!string.Equals(current.LicenseKind, candidate.LicenseKind, StringComparison.Ordinal))
			{
				errorCode = LicensePayloadV3ErrorCodes.LicenseKindChanged;
				return false;
			}

			// v2 -> v3 is an explicit contract upgrade, not an ordinary Amendment. Every v2
			// Company allocation must survive exactly; there is no guessed Subject/backfill here.
			if (current.FormatVersion == LicensePayload.CurrentFormatVersion)
			{
				if (candidate.Limits!.MaxCompanies < current.Limits!.MaxCompanies ||
					Shortened(current.ExpiresAtUtc, candidate.ExpiresAtUtc))
				{
					errorCode = LicensePayloadV3ErrorCodes.UpgradeDropsEntitlement;
					return false;
				}

				if (!CompanyReferences(current).SetEquals(CompanyReferences(candidate)) ||
					!V2CompaniesPreserved(current, candidate))
				{
					errorCode = LicensePayloadV3ErrorCodes.UpgradeDropsEntitlement;
					return false;
				}
			}

			return true;
		}

		if (!string.Equals(current.DeploymentModel, candidate.DeploymentModel, StringComparison.Ordinal))
		{
			errorCode = LicensePayloadV3ErrorCodes.DeploymentModelChanged;
			return false;
		}

		if (!string.Equals(current.LicenseKind, candidate.LicenseKind, StringComparison.Ordinal))
		{
			errorCode = LicensePayloadV3ErrorCodes.LicenseKindChanged;
			return false;
		}

		if (candidate.Limits!.MaxCompanies < current.Limits!.MaxCompanies)
		{
			errorCode = LicensePayloadV3ErrorCodes.EntitlementReduced;
			return false;
		}

		if (Shortened(current.ExpiresAtUtc, candidate.ExpiresAtUtc))
		{
			errorCode = LicensePayloadV3ErrorCodes.TermShortened;
			return false;
		}

		var subjectError = ValidateSubjects(current, candidate);
		if (subjectError is not null)
		{
			errorCode = subjectError;
			return false;
		}

		var companyError = ValidateCompanies(current, candidate);
		if (companyError is not null)
		{
			errorCode = companyError;
			return false;
		}

		var scopeError = ValidateScopes(current, candidate);
		if (scopeError is not null)
		{
			errorCode = scopeError;
			return false;
		}

		return true;
	}

	private static string? ValidateSubjects(LicensePayload current, LicensePayload candidate)
	{
		var currentSubjects = current.Subjects!.Where(subject => subject is not null)
			.ToDictionary(subject => subject!.SubjectReference!, subject => subject!, StringComparer.Ordinal);
		var candidateSubjects = candidate.Subjects!.Where(subject => subject is not null)
			.ToDictionary(subject => subject!.SubjectReference!, subject => subject!, StringComparer.Ordinal);

		foreach (var (reference, oldSubject) in currentSubjects)
		{
			if (!candidateSubjects.TryGetValue(reference, out var newSubject))
			{
				return LicensePayloadV3ErrorCodes.SubjectReferencesRemoved;
			}

			if (!string.Equals(oldSubject.SubjectKind, newSubject.SubjectKind, StringComparison.Ordinal))
			{
				return LicensePayloadV3ErrorCodes.SubjectKindChanged;
			}

			if (!oldSubject.Modules!.All(module => newSubject.Modules!.Contains(module, StringComparer.Ordinal)) ||
				!FeaturesNotReduced(oldSubject.Features!, newSubject.Features!))
			{
				return LicensePayloadV3ErrorCodes.EntitlementReduced;
			}

			var newTerms = (newSubject.ModuleTerms ?? Array.Empty<LicenseModuleTerm?>()).Where(term => term is not null)
				.ToDictionary(term => term!.Code!, term => term!, StringComparer.Ordinal);
			foreach (var oldTermEntry in oldSubject.ModuleTerms ?? Array.Empty<LicenseModuleTerm?>())
			{
				if (oldTermEntry is null) return LicensePayloadV3ErrorCodes.EntitlementReduced;
				var oldTerm = oldTermEntry;
				if (!newTerms.TryGetValue(oldTerm.Code!, out var newTerm))
				{
					return LicensePayloadV3ErrorCodes.EntitlementReduced;
				}

				if (Shortened(oldTerm.AccessUntil, newTerm.AccessUntil) ||
					Shortened(oldTerm.SupportUntil, newTerm.SupportUntil) ||
					Shortened(oldTerm.UpdatesUntil, newTerm.UpdatesUntil))
				{
					return LicensePayloadV3ErrorCodes.TermShortened;
				}
			}
		}

		return null;
	}

	private static string? ValidateCompanies(LicensePayload current, LicensePayload candidate)
	{
		var currentCompanies = current.CompanyEntitlements!.Where(company => company is not null)
			.ToDictionary(company => company!.CompanyReference!, company => company!, StringComparer.Ordinal);
		var candidateCompanies = candidate.CompanyEntitlements!.Where(company => company is not null)
			.ToDictionary(company => company!.CompanyReference!, company => company!, StringComparer.Ordinal);

		foreach (var (reference, oldCompany) in currentCompanies)
		{
			if (!candidateCompanies.TryGetValue(reference, out var newCompany))
			{
				return LicensePayloadV3ErrorCodes.CompanyReferencesRemoved;
			}

			if (!string.Equals(oldCompany.SubjectReference, newCompany.SubjectReference, StringComparison.Ordinal))
			{
				return LicensePayloadV3ErrorCodes.CompanySubjectChanged;
			}

			if (newCompany.MaxUsers < oldCompany.MaxUsers ||
				!oldCompany.Modules!.All(module => newCompany.Modules!.Contains(module, StringComparer.Ordinal)) ||
				!FeaturesNotReduced(oldCompany.Features!, newCompany.Features!))
			{
				return LicensePayloadV3ErrorCodes.EntitlementReduced;
			}
		}

		return null;
	}

	/// <summary>
	/// Individual scopes (scopeEntitlements) are additive: a scopeReference may not be removed or move to another
	/// Subject, and its seats/modules/features may not shrink. Term shortening is a Subject rule (ValidateSubjects).
	/// A current v3 payload without scopeEntitlements simply has none, so adding the first scope is allowed.
	/// </summary>
	private static string? ValidateScopes(LicensePayload current, LicensePayload candidate)
	{
		var candidateScopes = (candidate.ScopeEntitlements ?? Array.Empty<ScopeLicenseEntitlement?>())
			.Where(scope => scope is not null)
			.ToDictionary(scope => scope!.ScopeReference!, scope => scope!, StringComparer.Ordinal);

		foreach (var oldScope in (current.ScopeEntitlements ?? Array.Empty<ScopeLicenseEntitlement?>()).Where(scope => scope is not null))
		{
			if (!candidateScopes.TryGetValue(oldScope!.ScopeReference!, out var newScope))
			{
				return LicensePayloadV3ErrorCodes.ScopeReferencesRemoved;
			}

			if (!string.Equals(oldScope.SubjectReference, newScope.SubjectReference, StringComparison.Ordinal))
			{
				return LicensePayloadV3ErrorCodes.ScopeSubjectChanged;
			}

			if (newScope.MaxUsers < oldScope.MaxUsers ||
				!oldScope.Modules!.All(module => newScope.Modules!.Contains(module, StringComparer.Ordinal)) ||
				!FeaturesNotReduced(oldScope.Features!, newScope.Features!))
			{
				return LicensePayloadV3ErrorCodes.EntitlementReduced;
			}
		}

		return null;
	}

	private static bool FeaturesNotReduced(
		IReadOnlyList<LicenseFeatureEntitlement?> oldFeatures,
		IReadOnlyList<LicenseFeatureEntitlement?> newFeatures)
	{
		var candidates = newFeatures.Where(feature => feature is not null)
			.ToDictionary(feature => feature!.Code!, feature => feature!, StringComparer.Ordinal);
		foreach (var oldFeatureEntry in oldFeatures)
		{
			if (oldFeatureEntry is null) return false;
			var oldFeature = oldFeatureEntry;
			if (!candidates.TryGetValue(oldFeature.Code!, out var newFeature) ||
				!string.Equals(oldFeature.Type, newFeature.Type, StringComparison.Ordinal))
			{
				return false;
			}

			var notReduced = oldFeature.Type switch
			{
				LicenseFeatureValueTypes.Enabled => oldFeature.Enabled != true || newFeature.Enabled == true,
				LicenseFeatureValueTypes.MaxCount => newFeature.MaxCount >= oldFeature.MaxCount,
				// No enum values are product-approved yet. Until their ordering is decided, changing an
				// existing enum value is fail-closed rather than guessing that it is an increase.
				LicenseFeatureValueTypes.Enum => string.Equals(oldFeature.EnumValue, newFeature.EnumValue, StringComparison.Ordinal),
				_ => false
			};
			if (!notReduced)
			{
				return false;
			}
		}

		return true;
	}

	private static bool V2CompaniesPreserved(LicensePayload current, LicensePayload candidate)
	{
		var candidates = candidate.CompanyEntitlements!.Where(company => company is not null)
			.ToDictionary(company => company!.CompanyReference!, company => company!, StringComparer.Ordinal);
		foreach (var oldCompanyEntry in current.CompanyEntitlements!)
		{
			if (oldCompanyEntry is null) return false;
			var oldCompany = oldCompanyEntry;
			if (!candidates.TryGetValue(oldCompany.CompanyReference!, out var newCompany) ||
				newCompany.MaxUsers != oldCompany.MaxUsers ||
				!oldCompany.Modules!.ToHashSet(StringComparer.Ordinal)
					.SetEquals(newCompany.Modules!.ToHashSet(StringComparer.Ordinal)) ||
				!oldCompany.Features!.Where(feature => feature is not null)
					.ToDictionary(feature => feature!.Code!, StringComparer.Ordinal)
					.All(feature => newCompany.Features!.Any(candidateFeature =>
						candidateFeature is not null && candidateFeature.Equals(feature.Value))))
			{
				return false;
			}
		}

		return true;
	}

	private static bool Shortened(DateTimeOffset? current, DateTimeOffset? candidate) =>
		current is { } oldEnd && (candidate is not { } newEnd || newEnd < oldEnd);

	private static bool Shortened(LicenseOptionalDate current, LicenseOptionalDate candidate) =>
		current.Value is { } oldEnd && (candidate.Value is not { } newEnd || newEnd < oldEnd);

	private static bool IsStructurallyValid(LicensePayload payload) =>
		payload.FormatVersion == LicensePayload.SubjectEntitlementFormatVersion
			? LicensePayloadV3Validation.ValidatePayloadV3(payload).Count == 0
			: StructuralValidation.ValidatePayload(payload).Count == 0;

	private static HashSet<string> CompanyReferences(LicensePayload payload) =>
		payload.CompanyEntitlements!
			.Select(company => company!.CompanyReference!)
			.ToHashSet(StringComparer.Ordinal);
}
