using System.Text.Json;
using System.Text.Json.Serialization;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Persistence.Domain;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>Operator input for one purchased Subject right. References are server-owned and immutable.</summary>
public sealed record VendorSubjectDraftInput(
    string? SubjectReference,
    string? SubjectKind,
    string? Descriptor,
    IReadOnlyList<string>? Modules,
    IReadOnlyList<VendorModuleTermInput>? ModuleTerms,
    IReadOnlyList<LicenseFeatureEntitlement?>? Features);

/// <summary>
/// Wire-friendly module term. Presence flags distinguish an omitted Cloud service date from an
/// explicit null; Dedicated omitted service dates are normalized to explicit null by the server.
/// </summary>
public sealed record VendorModuleTermInput(
    string? Code,
    DateTimeOffset? AccessUntilUtc = null,
    DateTimeOffset? SupportUntilUtc = null,
    DateTimeOffset? UpdatesUntilUtc = null,
    bool AccessUntilSpecified = false,
    bool SupportUntilSpecified = false,
    bool UpdatesUntilSpecified = false);

/// <summary>Stored v3 Subject draft. After issuance only identity fields remain.</summary>
public sealed record VendorSubjectDraftEntry(
    string SubjectReference,
    string SubjectKind,
    string? Descriptor,
    IReadOnlyList<string>? Modules,
    IReadOnlyList<VendorModuleTermInput>? ModuleTerms,
    IReadOnlyList<LicenseFeatureEntitlement?>? Features);

/// <summary>Validation and conversion for the v3 section of CompanyEntitlementsDraftJson.</summary>
public static class VendorV3LicenseDraft
{
    public const int FormatVersion = LicensePayload.SubjectEntitlementFormatVersion;
    public const int MaxJsonBytes = LicenseInputLimits.MaxPayloadJsonChars;
    public const int MaxDescriptorLength = VendorLicenseCompanyDraft.MaxDescriptorLength;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static bool TryNormalize(
        IReadOnlyList<VendorSubjectDraftInput>? subjects,
        IReadOnlyList<VendorCompanyDraftInput>? companies,
        Guid customerId,
        IReadOnlyList<VendorLicenseSubject> knownSubjects,
        string deploymentModel,
        int? maxCompanies,
        DateTimeOffset validFromUtc,
        DateTimeOffset? validUntilUtc,
        string? existingDraftJson,
        IReadOnlyList<string>? additionalKnownCompanyReferences,
        out string? json,
        out string? errorCode)
    {
        json = null;
        errorCode = null;
        if (subjects is null || subjects.Count == 0 || subjects.Count > LicenseInputLimits.MaxSubjectCount ||
            companies is null || companies.Count > LicenseInputLimits.MaxCompanyEntitlementCount ||
            maxCompanies is not >= 1 || !LicenseDeploymentModels.IsValid(deploymentModel))
        {
            errorCode = "invalid_v3_license_draft";
            return false;
        }

        var known = knownSubjects
            .Where(subject => subject.CustomerId == customerId && subject.Status == "Active")
            .ToDictionary(subject => subject.SubjectReference, StringComparer.Ordinal);
        var normalizedSubjects = new List<VendorSubjectDraftEntry>(subjects.Count);
        var seenSubjects = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in subjects)
        {
            if (input is null || string.IsNullOrWhiteSpace(input.SubjectReference) ||
                !seenSubjects.Add(input.SubjectReference) ||
                !known.TryGetValue(input.SubjectReference, out var stored) ||
                !string.Equals(stored.SubjectKind, input.SubjectKind, StringComparison.Ordinal) ||
                !VendorLicenseCompanyDraft.IsValidDescriptor(input.Descriptor) ||
                input.Modules is null || input.ModuleTerms is null || input.Features is null ||
                input.Modules.Any(string.IsNullOrWhiteSpace) ||
                input.ModuleTerms.Any(term => term is null) ||
                input.Features.Any(feature => feature is null))
            {
                errorCode = "invalid_v3_subject";
                return false;
            }

            normalizedSubjects.Add(new VendorSubjectDraftEntry(
                stored.SubjectReference,
                stored.SubjectKind,
                input.Descriptor!.Trim(),
                input.Modules.Select(code => code.Trim()).Order(StringComparer.Ordinal).ToArray(),
                input.ModuleTerms.Select(term => new VendorModuleTermInput(
                    term.Code?.Trim(), term.AccessUntilUtc, term.SupportUntilUtc, term.UpdatesUntilUtc,
                    term.AccessUntilSpecified, term.SupportUntilSpecified, term.UpdatesUntilSpecified)).ToArray(),
                input.Features.OrderBy(feature => feature!.Code, StringComparer.Ordinal).ToArray()));
        }

        var knownCompanyReferences = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(existingDraftJson) &&
            VendorLicenseCompanyDraft.TryParse(existingDraftJson, out var existingDraft))
            foreach (var company in existingDraft!.Companies) knownCompanyReferences.Add(company.CompanyReference);
        if (additionalKnownCompanyReferences is not null)
            foreach (var reference in additionalKnownCompanyReferences) knownCompanyReferences.Add(reference);

        var normalizedCompanies = new List<VendorCompanyDraftEntry>(companies.Count);
        var seenCompanies = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in companies)
        {
            if (input is null || !VendorLicenseCompanyDraft.IsValidDescriptor(input.Descriptor) ||
                string.IsNullOrWhiteSpace(input.SubjectReference) ||
                !seenSubjects.Contains(input.SubjectReference) ||
                input.Modules is null || input.MaxUsers is null ||
                input.Modules.Any(string.IsNullOrWhiteSpace) || input.Features is null ||
                input.Features.Any(feature => feature is null))
            {
                errorCode = "invalid_v3_company_allocation";
                return false;
            }

            var reference = string.IsNullOrWhiteSpace(input.CompanyReference)
                ? Guid.NewGuid().ToString("D")
                : input.CompanyReference.Trim();
            if (!string.IsNullOrWhiteSpace(input.CompanyReference) && !knownCompanyReferences.Contains(reference))
            {
                errorCode = "company_reference_unknown";
                return false;
            }

            if (!seenCompanies.Add(reference))
            {
                errorCode = "company_reference_duplicate";
                return false;
            }

            normalizedCompanies.Add(new VendorCompanyDraftEntry(
                reference,
                input.Descriptor!.Trim(),
                input.Modules.Select(code => code.Trim()).Order(StringComparer.Ordinal).ToArray(),
                input.MaxUsers,
                input.Features.OrderBy(feature => feature!.Code, StringComparer.Ordinal).ToArray(),
                input.SubjectReference));
        }

        var draft = new VendorCompanyDraft(normalizedCompanies, FormatVersion, normalizedSubjects);
        if (!TryToEntitlements(draft, deploymentModel, out var probeSubjects, out var probeCompanies))
        {
            errorCode = "invalid_v3_license_draft";
            return false;
        }

        var kind = deploymentModel == LicenseDeploymentModels.Dedicated
            ? LicensePayload.KindPerpetual
            : LicensePayload.KindTerm;
        var probe = new LicensePayload(
            VendorV3LicenseDraft.FormatVersion, Guid.Empty.ToString("D"), Guid.Empty.ToString("D"),
            "faranou-accounting", kind, DateTimeOffset.UnixEpoch, validFromUtc, validUntilUtc,
            0, 1, new LicenseLimits(maxCompanies, Array.Empty<string>()))
        {
            DeploymentModel = deploymentModel,
            Subjects = probeSubjects,
            CompanyEntitlements = probeCompanies
        };
        if (LicensePayloadV3Validation.ValidatePayloadV3(probe).Count > 0)
        {
            errorCode = "invalid_v3_license_draft";
            return false;
        }

        var serialized = JsonSerializer.Serialize(draft, Json);
        if (System.Text.Encoding.UTF8.GetByteCount(serialized) > MaxJsonBytes)
        {
            errorCode = "company_draft_too_large";
            return false;
        }

        json = serialized;
        return true;
    }

    public static bool TryToEntitlements(
        VendorCompanyDraft draft,
        string deploymentModel,
        out IReadOnlyList<LicenseSubjectEntitlement?> subjects,
        out IReadOnlyList<CompanyLicenseEntitlement?> companies)
    {
        subjects = [];
        companies = [];
        if (draft.FormatVersion != FormatVersion || draft.Subjects is null ||
            !LicenseDeploymentModels.IsValid(deploymentModel))
            return false;

        var subjectList = new List<LicenseSubjectEntitlement?>(draft.Subjects.Count);
        foreach (var subject in draft.Subjects)
        {
            if (subject is null || !LicenseSubjectKinds.IsValid(subject.SubjectKind) ||
                !StructuralValidation.IsValidCompanyReference(subject.SubjectReference) ||
                subject.Modules is null || subject.ModuleTerms is null || subject.Features is null)
                return false;

            var terms = new List<LicenseModuleTerm?>(subject.ModuleTerms.Count);
            foreach (var input in subject.ModuleTerms)
            {
                if (input is null) return false;
                var support = input.SupportUntilSpecified || deploymentModel == LicenseDeploymentModels.Dedicated
                    ? input.SupportUntilUtc is { } supportValue ? LicenseOptionalDate.At(supportValue) : LicenseOptionalDate.Null
                    : LicenseOptionalDate.Absent;
                var updates = input.UpdatesUntilSpecified || deploymentModel == LicenseDeploymentModels.Dedicated
                    ? input.UpdatesUntilUtc is { } updatesValue ? LicenseOptionalDate.At(updatesValue) : LicenseOptionalDate.Null
                    : LicenseOptionalDate.Absent;
                var access = input.AccessUntilSpecified
                    ? input.AccessUntilUtc is { } accessValue ? LicenseOptionalDate.At(accessValue) : LicenseOptionalDate.Null
                    : LicenseOptionalDate.Absent;
                terms.Add(new LicenseModuleTerm(input.Code)
                {
                    AccessUntil = access,
                    SupportUntil = support,
                    UpdatesUntil = updates
                });
            }

            subjectList.Add(new LicenseSubjectEntitlement(
                subject.SubjectReference, subject.SubjectKind, subject.Modules, terms, subject.Features));
        }

        var companyList = new List<CompanyLicenseEntitlement?>(draft.Companies.Count);
        foreach (var company in draft.Companies)
        {
            if (company is null || company.Modules is null || company.MaxUsers is null || company.Features is null)
                return false;
            companyList.Add(new CompanyLicenseEntitlement(
                company.CompanyReference, company.Modules, company.MaxUsers.Value, company.Features)
            {
                SubjectReference = company.SubjectReference
            });
        }

        subjects = subjectList;
        companies = companyList;
        return true;
    }

    public static string Reduce(string draftJson)
    {
        if (!VendorLicenseCompanyDraft.TryParse(draftJson, out var draft) || draft!.FormatVersion != FormatVersion)
            throw new InvalidOperationException("Stored v3 entitlement draft is invalid.");
        var reduced = new VendorCompanyDraft(
            draft.Companies.Select(company => new VendorCompanyDraftEntry(
                company.CompanyReference, company.Descriptor, null, null, null, company.SubjectReference)).ToArray(),
            FormatVersion,
            draft.Subjects!.Select(subject => new VendorSubjectDraftEntry(
                subject.SubjectReference, subject.SubjectKind, subject.Descriptor, null, null, null)).ToArray());
        return JsonSerializer.Serialize(reduced, Json);
    }
}
