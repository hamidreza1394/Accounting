using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence.Domain;

namespace Faranou.Vendor.Host.Signing;

public static partial class VendorLicenseAmendmentPayloadBuilder
{
    /// <summary>
    /// Rebuilds a v3 Amendment from the latest signature-verified payload and the immutable normalized
    /// request snapshot. The shared successor rules reject removal, reassignment, reduced limits and
    /// shortened periods. Renewal after Cloud module expiry remains possible because expiry is a module
    /// access state, not a reason to destroy the commercial amendment path.
    /// </summary>
    public static bool TryBuildV3Entitlements(
        LicensePayload currentPayload,
        VendorLicense license,
        VendorInstallation installation,
        VendorCustomer customer,
        string snapshotJson,
        int baseSequence,
        IReadOnlyList<VendorLicenseSubject> knownSubjects,
        DateTimeOffset issuedAtUtc,
        out LicensePayload? amendmentPayload,
        out string? errorCode)
    {
        ArgumentNullException.ThrowIfNull(currentPayload);
        ArgumentNullException.ThrowIfNull(license);
        ArgumentNullException.ThrowIfNull(installation);
        ArgumentNullException.ThrowIfNull(customer);
        ArgumentNullException.ThrowIfNull(knownSubjects);
        amendmentPayload = null;
        errorCode = null;

        if (currentPayload.FormatVersion != LicensePayload.SubjectEntitlementFormatVersion)
            return Fail("v3_entitlements_require_payload_v3", out errorCode);
        if (license.Id == Guid.Empty || installation.Id == Guid.Empty || customer.Id == Guid.Empty ||
            license.InstallationId != installation.Id || license.CustomerId != customer.Id ||
            installation.CustomerId != customer.Id ||
            !string.Equals(currentPayload.LicenseId, license.Id.ToString("D"), StringComparison.Ordinal) ||
            !string.Equals(currentPayload.InstallationId, installation.Id.ToString("D"), StringComparison.Ordinal))
            return Fail("license_installation_mismatch", out errorCode);
        if (!string.Equals(customer.Status, "Active", StringComparison.Ordinal) ||
            !string.Equals(installation.Status, "Active", StringComparison.Ordinal) ||
            !string.Equals(license.Status, "Issued", StringComparison.Ordinal))
            return Fail("license_not_amendable", out errorCode);
        if (LicensePayloadV3Validation.ValidatePayloadV3(currentPayload).Count > 0)
            return Fail("current_license_payload_invalid", out errorCode);
        if (license.LastIssuedSequence != currentPayload.Sequence || baseSequence != currentPayload.Sequence)
            return Fail("amendment_base_sequence_stale", out errorCode);
        if (!string.Equals(license.ProductCode, currentPayload.ProductCode, StringComparison.Ordinal) ||
            !string.Equals(license.LicenseKind, currentPayload.LicenseKind, StringComparison.Ordinal) ||
            license.GraceDays != 0 || license.MaxCompanies != currentPayload.Limits.MaxCompanies ||
            license.ValidFromUtc.ToUniversalTime() != currentPayload.NotBeforeUtc?.ToUniversalTime() ||
            license.ValidUntilUtc?.ToUniversalTime() != currentPayload.ExpiresAtUtc?.ToUniversalTime())
            return Fail("license_metadata_stale", out errorCode);
        if (currentPayload.Sequence == int.MaxValue)
            return Fail("license_sequence_exhausted", out errorCode);

        var effectiveIssuedAt = issuedAtUtc.ToUniversalTime();
        if (effectiveIssuedAt == default || effectiveIssuedAt < currentPayload.IssuedAtUtc.ToUniversalTime() ||
            currentPayload.NotBeforeUtc is { } notBefore && notBefore.ToUniversalTime() > effectiveIssuedAt)
            return Fail("amendment_issued_at_invalid", out errorCode);
        if (!VendorV3AmendmentDraft.TryParse(snapshotJson, out var snapshot) || snapshot is null)
            return Fail("amendment_entitlement_request_invalid", out errorCode);
        if (!string.Equals(snapshot.DeploymentModel, currentPayload.DeploymentModel, StringComparison.Ordinal))
            return Fail("deployment_model_changed", out errorCode);
        if (!VendorV3LicenseDraft.TryToEntitlements(snapshot.Draft, snapshot.DeploymentModel, out var subjects, out var companies, out var scopes))
            return Fail("amendment_entitlement_request_invalid", out errorCode);

        var storedSubjects = knownSubjects
            .Where(subject => subject.CustomerId == license.CustomerId && subject.Status == "Active")
            .ToDictionary(subject => subject.SubjectReference, StringComparer.Ordinal);
        foreach (var subject in subjects)
        {
            if (subject is null ||
                !storedSubjects.TryGetValue(subject.SubjectReference!, out var stored) ||
                !string.Equals(stored.SubjectKind, subject.SubjectKind, StringComparison.Ordinal))
                return Fail("amendment_subject_not_assignable", out errorCode);
        }

        var candidate = currentPayload with
        {
            IssuedAtUtc = effectiveIssuedAt,
            Sequence = currentPayload.Sequence + 1,
            ExpiresAtUtc = snapshot.ValidUntilUtc?.ToUniversalTime(),
            Limits = new LicenseLimits(snapshot.MaxCompanies, Array.Empty<string>()),
            Subjects = subjects,
            CompanyEntitlements = companies,
            // Amendment requests carry no scope allocation yet (D-141 follow-up): without scopes in the snapshot the
            // current signed scopes are kept untouched (ScopeReferencesRemoved still guards any removal).
            ScopeEntitlements = scopes ?? currentPayload.ScopeEntitlements
        };
        if (LicensePayloadV3Validation.ValidatePayloadV3(candidate).Count > 0 ||
            !LicenseRevisionRules.TryValidateSuccessor(currentPayload, candidate, out _))
            return Fail("amendment_payload_invalid", out errorCode);

        amendmentPayload = candidate;
        return true;
    }
}
