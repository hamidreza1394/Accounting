namespace Faranou.Licensing.Contracts;

/// <summary>
/// Single safe entry point for untrusted envelopes:
/// size/structure → algorithm allowlist → kid trust → signature on exact PayloadJson bytes
/// → parse that same JSON → structural/canonical payload rules → time evaluation.
/// </summary>
public sealed class LicenseEnvelopeValidator
{
	private readonly ITrustedKeyResolver _keys;
	private readonly ILicenseSignatureVerifier _verifier;
	private readonly LicenseEvaluator _evaluator;
	private readonly SubjectEntitlementEnforcementPolicy _subjectPolicy;

	/// <param name="subjectPolicy">
	/// Payload v3 policy. Null (or <see cref="SubjectEntitlementEnforcementPolicy.Disabled"/>) keeps v3 rejected
	/// fail-closed exactly as before; v1/v2 validation never depends on it.
	/// </param>
	public LicenseEnvelopeValidator(
		ITrustedKeyResolver keys,
		ILicenseSignatureVerifier verifier,
		LicenseEvaluator evaluator,
		SubjectEntitlementEnforcementPolicy? subjectPolicy = null)
	{
		_subjectPolicy = subjectPolicy ?? SubjectEntitlementEnforcementPolicy.Disabled;
		_keys = keys ?? throw new ArgumentNullException(nameof(keys));
		_verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
		_evaluator = evaluator ?? throw new ArgumentNullException(nameof(evaluator));
	}

	public LicenseValidationResult Validate(LicenseEnvelope envelope, string localInstallationId)
	{
		if (envelope is null)
			return LicenseValidationResult.Fail("envelope_null");

		var structural = StructuralValidation.ValidateEnvelopeStructure(envelope);
		if (structural.Count > 0)
			return LicenseValidationResult.Fail("envelope_structure_invalid");

		if (!LicenseAlgorithms.IsAllowed(envelope.Algorithm)
			|| !string.Equals(envelope.Algorithm, _verifier.Algorithm, StringComparison.Ordinal))
			return LicenseValidationResult.Fail("algorithm_not_allowed");

		if (!_keys.TryResolve(envelope.Kid, out var trusted) || trusted is null)
			return LicenseValidationResult.Fail("kid_unknown");

		if (trusted.Retired)
			return LicenseValidationResult.Fail("kid_retired");

		if (!string.Equals(trusted.Algorithm, envelope.Algorithm, StringComparison.Ordinal))
			return LicenseValidationResult.Fail("kid_algorithm_mismatch");

		if (!_verifier.TryVerify(envelope, trusted.PublicKeySpki, out _))
			return LicenseValidationResult.Fail("signature_invalid");

		if (!CanonicalJson.TryParsePayload(envelope.PayloadJson, out var payload, out var parseError) || payload is null)
			return LicenseValidationResult.Fail(parseError ?? "payload_parse_failed");

		// Payload v3 is accepted only when the Customer policy is explicitly enabled; otherwise it falls through
		// to the v1/v2 structural check below, which rejects it with the historical code.
		if (payload.FormatVersion == LicensePayload.SubjectEntitlementFormatVersion && _subjectPolicy.Enabled)
			return ValidateSubjectEntitlementPayload(envelope, payload, localInstallationId);

		var payloadErrors = StructuralValidation.ValidatePayload(payload);
		if (payloadErrors.Count > 0)
			return LicenseValidationResult.Fail("payload_structure_invalid");

		// v2 is canonical by contract. v1 retains historical parsing behavior for compatibility.
		if (payload.FormatVersion != LicensePayload.LegacyFormatVersion &&
			!string.Equals(
				CanonicalJson.SerializePayload(payload),
				envelope.PayloadJson,
				StringComparison.Ordinal))
			return LicenseValidationResult.Fail("payload_not_canonical");

		// Same rule as v3: a signed deployment model must agree with the host it runs on.
		var host = _subjectPolicy.ExpectedDeploymentModel ?? _subjectPolicy.HostDeploymentModel;
		if (payload.DeploymentModel is not null && host is not null &&
			!string.Equals(host.Trim(), payload.DeploymentModel, StringComparison.OrdinalIgnoreCase))
			return LicenseValidationResult.Fail(LicensePayloadV3ErrorCodes.DeploymentModelMismatch);

		var status = _evaluator.Evaluate(payload, localInstallationId);
		if (status == LicenseStatus.Invalid)
			return LicenseValidationResult.Fail("evaluation_invalid", LicenseStatus.Invalid);

		return LicenseValidationResult.Ok(status, payload);
	}

	private LicenseValidationResult ValidateSubjectEntitlementPayload(
		LicenseEnvelope envelope,
		LicensePayload payload,
		string localInstallationId)
	{
		if (LicensePayloadV3Validation.ValidatePayloadV3(payload).Count > 0)
			return LicenseValidationResult.Fail(LicensePayloadV3ErrorCodes.PayloadV3StructureInvalid);

		// The signed deployment model is authoritative for behaviour (G5); the host configuration must agree
		// with it, otherwise a Cloud contract could be run with Dedicated semantics (or vice versa).
		var expected = _subjectPolicy.ExpectedDeploymentModel;
		if (!LicenseDeploymentModels.IsValid(expected?.Trim().ToLowerInvariant()) ||
			!string.Equals(expected!.Trim(), payload.DeploymentModel, StringComparison.OrdinalIgnoreCase))
			return LicenseValidationResult.Fail(LicensePayloadV3ErrorCodes.DeploymentModelMismatch);

		if (!string.Equals(
				CanonicalJson.SerializePayload(payload),
				envelope.PayloadJson,
				StringComparison.Ordinal))
			return LicenseValidationResult.Fail("payload_not_canonical");

		// TEMPORARY guard (not a permanent product decision, OD-31/D-141): a payload without a Company allocation grants
		// no operational access yet. A scopeEntitlements allocation is accepted by the CONTRACT (ValidatePayloadV3),
		// but the Customer Runtime for AccountingScope does not exist, so installing such a payload would turn the
		// whole installation Active without any usable scope. Lift this guard only together with the Customer
		// AccountingScope Runtime (D-141 PR-4/PR-5).
		if (payload.CompanyEntitlements is null || payload.CompanyEntitlements.Count == 0)
			return LicenseValidationResult.Fail(LicensePayloadV3ErrorCodes.IndividualScopeNotSupported);

		var status = _evaluator.EvaluateSubjectEntitlement(payload, localInstallationId);
		if (status == LicenseStatus.Invalid)
			return LicenseValidationResult.Fail("evaluation_invalid", LicenseStatus.Invalid);

		return LicenseValidationResult.Ok(status, payload);
	}
}
