using Faranou.Licensing.Contracts;

namespace Faranou.Vendor.Host.Signing;

/// <summary>
/// Vendor-side verification of stored signed envelopes. v1/v2 keep using the Customer-safe validator;
/// v3 is accepted only through this explicit Vendor path after canonical parsing, structural validation
/// and signature verification. This does not enable v3 in Customer runtime.
/// </summary>
public sealed class VendorLicenseEnvelopeInspector(TimeProvider timeProvider)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

    /// <summary>
    /// Verifies signature, canonical payload and installation identity. <paramref name="allowExpiredTerm"/>
    /// is reserved for Vendor Cloud renewal-base verification: renewal must be buildable from a
    /// correctly signed, correctly bound expired Cloud term without treating it as currently valid.
    /// Dedicated payloads, not-before, signature, canonicality and identity failures always remain failures.
    /// </summary>
    public LicenseValidationResult Validate(
        LicenseEnvelope envelope, string installationId, byte[] publicKeySpki, bool allowExpiredTerm = false)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(publicKeySpki);

        if (StructuralValidation.ValidateEnvelopeStructure(envelope).Count > 0)
            return LicenseValidationResult.Fail("envelope_structure_invalid");
        if (!LicenseAlgorithms.IsAllowed(envelope.Algorithm) ||
            !string.Equals(envelope.Algorithm, LicenseAlgorithms.EcdsaP256Sha256, StringComparison.Ordinal))
            return LicenseValidationResult.Fail("algorithm_not_allowed");

        LicensePayload? payload;
        if (!CanonicalJson.TryParsePayload(envelope.PayloadJson, out payload, out var parseError) || payload is null)
            return LicenseValidationResult.Fail(parseError ?? "payload_parse_failed");

        if (payload.FormatVersion != LicensePayload.SubjectEntitlementFormatVersion)
        {
            var legacyValidator = new LicenseEnvelopeValidator(
                new StaticTrustedKeyResolver([
                    new TrustedPublicKey(envelope.Kid, envelope.Algorithm, publicKeySpki)
                ]),
                new EcdsaP256Sha256Verifier(),
                new LicenseEvaluator(_timeProvider));
            return legacyValidator.Validate(envelope, installationId);
        }

        if (!CanonicalJson.TryParseCanonicalPayloadV3(envelope.PayloadJson, out payload, out var canonicalError) || payload is null)
            return LicenseValidationResult.Fail(canonicalError ?? "payload_not_canonical");
        if (LicensePayloadV3Validation.ValidatePayloadV3(payload).Count > 0)
            return LicenseValidationResult.Fail("payload_structure_invalid");
        if (!string.Equals(payload.InstallationId, installationId, StringComparison.Ordinal))
            return LicenseValidationResult.Fail("evaluation_invalid");
        if (!new EcdsaP256Sha256Verifier().TryVerify(envelope, publicKeySpki, out _))
            return LicenseValidationResult.Fail("signature_invalid");

        var now = _timeProvider.GetUtcNow();
        if (payload.NotBeforeUtc is { } notBefore && now < notBefore)
            return LicenseValidationResult.Fail("evaluation_invalid");
        if (payload.LicenseKind == LicensePayload.KindTerm)
        {
            if (payload.ExpiresAtUtc is not { } expires)
                return LicenseValidationResult.Fail("evaluation_invalid");
            if (now > expires)
                return allowExpiredTerm &&
                    string.Equals(payload.DeploymentModel, LicenseDeploymentModels.Cloud, StringComparison.Ordinal)
                    ? LicenseValidationResult.Ok(LicenseStatus.Valid, payload)
                    : LicenseValidationResult.Fail("evaluation_invalid", LicenseStatus.Restricted);
            if (expires - now <= TimeSpan.FromDays(14))
                return LicenseValidationResult.Ok(LicenseStatus.ExpiringSoon, payload);
        }

        return LicenseValidationResult.Ok(LicenseStatus.Valid, payload);
    }
}
