using Domain;
using Faranou.Licensing.Contracts;

namespace Infrastructure.Licensing;

/// <summary>
/// A scope allocation proven by the signature-validated runtime payload (lesson #929). The constructor is internal:
/// only <see cref="CustomerScopeEntitlementResolver"/> can create one, and only from a usable
/// <see cref="CustomerLicenseRuntimeResult"/>. The trust boundary is that callers feed the resolver exclusively with a result
/// produced by <see cref="ICustomerLicenseRuntimeEvaluator"/> (<c>CustomerLicenseRuntimeResult.Usable</c> is public and must not be used
/// elsewhere); the type system alone does not stop a hand-built result, so review of the future reconciler must enforce this.
/// </summary>
public sealed record ValidatedScopeLicense
{
	internal ValidatedScopeLicense(LicensePayload payload, ScopeLicenseEntitlement entitlement, AccountingScopeBinding binding)
	{
		Payload = payload;
		Entitlement = entitlement;
		Binding = binding;
	}

	internal LicensePayload Payload { get; }

	internal ScopeLicenseEntitlement Entitlement { get; }

	public AccountingScopeBinding Binding { get; }

	public string InstallationId => Payload.InstallationId;

	public string LicenseId => Payload.LicenseId;

	/// <summary>The signed deployment model (<c>dedicated</c> or <c>cloud</c>).</summary>
	public string? DeploymentModel => Payload.DeploymentModel;

	/// <summary>Per-scope seat cap of the signed allocation (never a Subject-wide pool, OD-35).</summary>
	public int MaxUsers => Entitlement.MaxUsers;

	/// <summary>Reference lists of the same license, used to refuse a scope reference that collides with another kind.</summary>
	internal IEnumerable<string?> OtherKindReferences() =>
		(Payload.CompanyEntitlements ?? []).Select(item => item?.CompanyReference)
			.Concat((Payload.Subjects ?? []).Select(item => item?.SubjectReference));
}

/// <summary>
/// Customer runtime resolution of payload v3 <c>scopeEntitlements</c> (D-141, P1 schema-free part). Mirrors the
/// Company resolver: input is only the <see cref="CustomerLicenseRuntimeResult"/> produced by
/// <see cref="ICustomerLicenseRuntimeEvaluator"/> (flag, signature, installation binding, revocation and v3
/// validation already passed). Nothing here reads the database. Module/feature decisions come from the pure
/// <see cref="EntitlementPolicyEngine"/> scope methods: Dedicated never blocks on support/updates dates, Cloud
/// blocks only the module whose <c>accessUntilUtc</c> passed, and TRADE_IMPORT is always denied for a scope.
/// </summary>
public static class CustomerScopeEntitlementResolver
{
	/// <summary>
	/// Accepts a scope only when the evaluation is usable, is payload v3 for exactly this installation, the scope is
	/// allocated once, is of kind individual, belongs to exactly the given Subject and has a valid seat cap.
	/// Anything else yields null (fail-closed). Both references are server-side values (for instance a stored binding),
	/// never client input: a mismatching Subject is a confused-deputy attempt and is refused.
	/// </summary>
	public static ValidatedScopeLicense? SelectValidatedScopeLicense(
		CustomerLicenseRuntimeResult? evaluation,
		string? scopeReference,
		string? subjectReference,
		string? installationId)
	{
		if (evaluation is not { IsUsable: true, ValidatedPayload: { FormatVersion: LicensePayload.SubjectEntitlementFormatVersion } payload })
			return null;

		if (string.IsNullOrWhiteSpace(scopeReference) ||
			string.IsNullOrWhiteSpace(subjectReference) ||
			string.IsNullOrWhiteSpace(installationId) ||
			!string.Equals(payload.InstallationId, installationId, StringComparison.Ordinal))
			return null;

		if (!EntitlementPolicyEngine.EvaluateScopeV3(payload, scopeReference).Allowed)
			return null;

		var entitlement = payload.ScopeEntitlements?.SingleOrDefault(item =>
			item is not null && string.Equals(item.ScopeReference, scopeReference, StringComparison.Ordinal));
		if (entitlement is null ||
			!LicenseScopeKinds.IsValid(entitlement.ScopeKind) ||
			!string.Equals(entitlement.SubjectReference, subjectReference, StringComparison.Ordinal) ||
			entitlement.MaxUsers < 1)
			return null;

		return new ValidatedScopeLicense(
			payload,
			entitlement,
			new AccountingScopeBinding(scopeReference, subjectReference, AccountingScopeKind.Individual));
	}

	/// <summary>
	/// Module decision for a validated scope. <paramref name="enforcementEnabled"/> is the existing
	/// <c>Licensing:SubjectEntitlementEnforcement:Enabled</c> switch (off denies, like the evaluator does) and
	/// <paramref name="expectedDeploymentModel"/> is the host's explicit mode, which must equal the signed one.
	/// </summary>
	public static EntitlementPolicyEngine.Decision EvaluateModule(
		ValidatedScopeLicense? license,
		string? moduleCode,
		DateTimeOffset nowUtc,
		bool enforcementEnabled,
		string? expectedDeploymentModel)
	{
		var gate = Gate(license, enforcementEnabled, expectedDeploymentModel);
		return gate ?? EntitlementPolicyEngine.EvaluateScopeModuleV3(
			license!.Payload, license.Binding.ScopeReference, moduleCode, nowUtc);
	}

	/// <summary>Feature decision for a validated scope; same gating as <see cref="EvaluateModule"/>.</summary>
	public static EntitlementPolicyEngine.Decision EvaluateFeature(
		ValidatedScopeLicense? license,
		string? featureCode,
		DateTimeOffset nowUtc,
		bool enforcementEnabled,
		string? expectedDeploymentModel,
		int? requestedCount = null)
	{
		var gate = Gate(license, enforcementEnabled, expectedDeploymentModel);
		return gate ?? EntitlementPolicyEngine.EvaluateScopeFeatureV3(
			license!.Payload, license.Binding.ScopeReference, featureCode, nowUtc, requestedCount);
	}

	private static EntitlementPolicyEngine.Decision? Gate(
		ValidatedScopeLicense? license, bool enforcementEnabled, string? expectedDeploymentModel)
	{
		if (license is null)
			return EntitlementPolicyEngine.Decision.Deny(LicensePayloadV3ErrorCodes.ScopeNotEntitled);

		if (!enforcementEnabled)
			return EntitlementPolicyEngine.Decision.Deny(SubjectEntitlementEnforcementOptions.DisabledRejectionCode);

		return string.Equals(expectedDeploymentModel?.Trim(), license.DeploymentModel, StringComparison.OrdinalIgnoreCase)
			? null
			: EntitlementPolicyEngine.Decision.Deny(LicensePayloadV3ErrorCodes.DeploymentModelMismatch);
	}
}
