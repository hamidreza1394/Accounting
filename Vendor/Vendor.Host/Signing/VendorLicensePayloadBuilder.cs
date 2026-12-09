using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence.Domain;

namespace Faranou.Vendor.Host.Signing;

/// <summary>
/// Builds the license payload from Vendor control-plane metadata: v1 (installation-level) when no company draft exists, v2 (company-scoped) otherwise. This does not sign, persist,
/// or change license state; those actions remain gated behind the approval workflow.
/// </summary>
public static class VendorLicensePayloadBuilder
{
    public static bool TryBuild(
        VendorLicense license,
        VendorInstallation installation,
        DateTimeOffset issuedAtUtc,
        out LicensePayload? payload,
        out string? errorCode,
        IReadOnlyList<VendorLicenseSubject>? knownSubjects = null)
    {
        ArgumentNullException.ThrowIfNull(license);
        ArgumentNullException.ThrowIfNull(installation);
        payload = null;
        errorCode = null;

        if (license.Id == Guid.Empty || installation.Id == Guid.Empty ||
            license.InstallationId != installation.Id)
            return Fail("license_installation_mismatch", out errorCode);

        if (license.Status != "Draft" ||
            installation.Status != "Active" ||
            license.CustomerId != installation.CustomerId)
            return Fail("license_not_issuable", out errorCode);

        if (string.IsNullOrWhiteSpace(license.ProductCode) ||
            license.ProductCode.Length > 64 ||
            string.IsNullOrWhiteSpace(license.LicenseNumber) ||
            license.GraceDays is < 0 or > LicensePayload.MaxGraceDaysCeiling ||
            license.LastIssuedSequence < 0 ||
            license.LastIssuedSequence == int.MaxValue)
            return Fail("license_metadata_invalid", out errorCode);

        if (license.LicenseKind == LicensePayload.KindPerpetual && license.ValidUntilUtc is not null ||
            license.LicenseKind == LicensePayload.KindTerm && license.ValidUntilUtc is null ||
            license.LicenseKind is not (LicensePayload.KindPerpetual or LicensePayload.KindTerm) ||
            license.ValidUntilUtc is not null && license.ValidUntilUtc <= license.ValidFromUtc)
            return Fail("license_term_invalid", out errorCode);

        if (VendorLicenseCompanyDraft.IsV3(license.CompanyEntitlementsDraftJson))
            return TryBuildV3(license, installation, issuedAtUtc, knownSubjects, out payload, out errorCode);

        if (license.CompanyEntitlementsDraftJson is not null)
            return TryBuildCompanyScoped(license, installation, issuedAtUtc, out payload, out errorCode);

        string[] subsystems;
        try
        {
            subsystems = JsonSerializer.Deserialize<string[]>(license.SubsystemsJson) ?? [];
        }
        catch (JsonException)
        {
            return Fail("license_subsystems_invalid", out errorCode);
        }

        if (subsystems.Length > 16 ||
            subsystems.Any(code => string.IsNullOrWhiteSpace(code) || !LicenseSubsystemCodes.IsAllowed(code)) ||
            subsystems.Distinct(StringComparer.Ordinal).Count() != subsystems.Length)
            return Fail("license_subsystems_invalid", out errorCode);

        if (license.MaxCompanies is < 1)
            return Fail("license_company_limit_invalid", out errorCode);

        payload = new LicensePayload(
            FormatVersion: 1,
            LicenseId: license.Id.ToString("D"),
            InstallationId: installation.Id.ToString("D"),
            ProductCode: license.ProductCode,
            LicenseKind: license.LicenseKind,
            IssuedAtUtc: issuedAtUtc.ToUniversalTime(),
            NotBeforeUtc: license.ValidFromUtc.ToUniversalTime(),
            ExpiresAtUtc: license.ValidUntilUtc?.ToUniversalTime(),
            GraceDays: license.GraceDays,
            Sequence: license.LastIssuedSequence + 1,
            Limits: new LicenseLimits(
                license.MaxCompanies,
                subsystems.OrderBy(code => code, StringComparer.Ordinal).ToArray()));

        return true;
    }

    private static bool TryBuildV3(
        VendorLicense license,
        VendorInstallation installation,
        DateTimeOffset issuedAtUtc,
        IReadOnlyList<VendorLicenseSubject>? knownSubjects,
        out LicensePayload? payload,
        out string? errorCode)
    {
        payload = null;
        if (license.GraceDays != 0 || license.MaxCompanies is not >= 1)
            return Fail("license_v3_metadata_invalid", out errorCode);

        var deployment = installation.DeploymentType switch
        {
            "Dedicated" => LicenseDeploymentModels.Dedicated,
            "Cloud" => LicenseDeploymentModels.Cloud,
            _ => null
        };
        if (deployment is null ||
            deployment == LicenseDeploymentModels.Dedicated && license.LicenseKind != LicensePayload.KindPerpetual ||
            deployment == LicenseDeploymentModels.Cloud && license.LicenseKind != LicensePayload.KindTerm)
            return Fail("license_deployment_model_invalid", out errorCode);

        if (!VendorLicenseCompanyDraft.TryParse(license.CompanyEntitlementsDraftJson, out var draft) ||
            draft!.FormatVersion != VendorV3LicenseDraft.FormatVersion || draft.Subjects is null ||
            !VendorV3LicenseDraft.TryToEntitlements(draft, deployment, out var subjects, out var companies, out var scopes))
            return Fail("license_company_draft_invalid", out errorCode);

        var storedSubjects = knownSubjects?
            .Where(subject => subject.CustomerId == license.CustomerId && subject.Status == "Active")
            .ToDictionary(subject => subject.SubjectReference, StringComparer.Ordinal);
        if (storedSubjects is null)
            return Fail("license_v3_subjects_required", out errorCode);
        foreach (var subject in subjects)
        {
            if (subject is null ||
                !storedSubjects.TryGetValue(subject.SubjectReference!, out var stored) ||
                !string.Equals(stored.SubjectKind, subject.SubjectKind, StringComparison.Ordinal))
                return Fail("license_v3_subjects_required", out errorCode);
        }

        var candidate = new LicensePayload(
            FormatVersion: VendorV3LicenseDraft.FormatVersion,
            LicenseId: license.Id.ToString("D"),
            InstallationId: installation.Id.ToString("D"),
            ProductCode: license.ProductCode,
            LicenseKind: license.LicenseKind,
            IssuedAtUtc: issuedAtUtc.ToUniversalTime(),
            NotBeforeUtc: license.ValidFromUtc.ToUniversalTime(),
            ExpiresAtUtc: license.ValidUntilUtc?.ToUniversalTime(),
            GraceDays: 0,
            Sequence: license.LastIssuedSequence + 1,
            Limits: new LicenseLimits(license.MaxCompanies, Array.Empty<string>()))
        {
            DeploymentModel = deployment,
            Subjects = subjects,
            CompanyEntitlements = companies,
            ScopeEntitlements = scopes
        };

        if (LicensePayloadV3Validation.ValidatePayloadV3(candidate).Count > 0)
            return Fail("license_v3_payload_invalid", out errorCode);

        payload = candidate;
        errorCode = null;
        return true;
    }

    /// <summary>
    /// Initial company-scoped payload (format v2). The legacy <c>SubsystemsJson</c> is neither read nor
    /// reinterpreted, installation-level subsystems stay empty, and every entry is validated by the contract.
    /// </summary>
    private static bool TryBuildCompanyScoped(
        VendorLicense license,
        VendorInstallation installation,
        DateTimeOffset issuedAtUtc,
        out LicensePayload? payload,
        out string? errorCode)
    {
        payload = null;
        if (license.MaxCompanies is < 1)
            return Fail("license_company_limit_invalid", out errorCode);

        if (!VendorLicenseCompanyDraft.TryParse(license.CompanyEntitlementsDraftJson, out var draft) ||
            draft!.Companies.Count == 0 ||
            !VendorLicenseCompanyDraft.TryToEntitlements(draft.Companies, license.MaxCompanies, out var entitlements))
            return Fail("license_company_draft_invalid", out errorCode);

        var candidate = new LicensePayload(
            FormatVersion: LicensePayload.CurrentFormatVersion,
            LicenseId: license.Id.ToString("D"),
            InstallationId: installation.Id.ToString("D"),
            ProductCode: license.ProductCode,
            LicenseKind: license.LicenseKind,
            IssuedAtUtc: issuedAtUtc.ToUniversalTime(),
            NotBeforeUtc: license.ValidFromUtc.ToUniversalTime(),
            ExpiresAtUtc: license.ValidUntilUtc?.ToUniversalTime(),
            GraceDays: license.GraceDays,
            Sequence: license.LastIssuedSequence + 1,
            Limits: new LicenseLimits(license.MaxCompanies, Array.Empty<string>()))
        {
            CompanyEntitlements = entitlements.OrderBy(c => c!.CompanyReference, StringComparer.Ordinal).ToArray()
        };

        if (StructuralValidation.ValidatePayload(candidate).Count > 0)
            return Fail("license_company_draft_invalid", out errorCode);

        payload = candidate;
        errorCode = null;
        return true;
    }

    private static bool Fail(string code, out string? errorCode)
    {
        errorCode = code;
        return false;
    }
}
