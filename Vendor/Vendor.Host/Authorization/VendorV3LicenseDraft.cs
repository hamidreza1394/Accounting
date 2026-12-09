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
    IReadOnlyList<LicenseFeatureEntitlement?>? Features,
    int? ScopeMaxUsers = null);

/// <summary>
/// Operator input for one individual AccountingScope allocation. <c>ScopeReference</c> is never
/// client-authoritative: it is accepted only when the server already stored it in the same license draft;
/// a new scope always receives a fresh server GUID-D (the operator never types a scope id).
/// </summary>
public sealed record VendorScopeDraftInput(
    string? SubjectReference,
    string? ScopeReference,
    string? Descriptor,
    IReadOnlyList<string>? Modules,
    int? MaxUsers,
    IReadOnlyList<LicenseFeatureEntitlement?>? Features);

/// <summary>Stored form of one draft scope. After issuance only identity, kind and descriptor remain.</summary>
public sealed record VendorScopeDraftEntry(
    string ScopeReference,
    string SubjectReference,
    string ScopeKind,
    string? Descriptor,
    IReadOnlyList<string>? Modules,
    int? MaxUsers,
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
        out string? errorCode,
        IReadOnlyList<VendorScopeDraftInput>? scopes = null,
        bool scopesEnabled = false)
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

        var existingScopeBySubject = new Dictionary<string, string>(StringComparer.Ordinal);
        var knownScopeReferences = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(existingDraftJson) &&
            VendorLicenseCompanyDraft.TryParse(existingDraftJson, out var existingScopeDraft) &&
            existingScopeDraft!.Scopes is not null)
            foreach (var scope in existingScopeDraft.Scopes)
            {
                knownScopeReferences.Add(scope.ScopeReference);
                existingScopeBySubject.TryAdd(scope.SubjectReference, scope.ScopeReference);
            }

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

        var normalizedScopes = new List<VendorScopeDraftEntry>();
        if (!TryNormalizeScopes(subjects, scopes, scopesEnabled, known, seenSubjects, normalizedCompanies,
                knownScopeReferences, existingScopeBySubject, normalizedScopes, out errorCode))
            return false;

        var draft = new VendorCompanyDraft(normalizedCompanies, FormatVersion, normalizedSubjects,
            normalizedScopes.Count == 0 ? null : normalizedScopes);
        if (!TryToEntitlements(draft, deploymentModel, out var probeSubjects, out var probeCompanies, out var probeScopes))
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
            CompanyEntitlements = probeCompanies,
            ScopeEntitlements = probeScopes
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

    private static bool TryNormalizeScopes(
        IReadOnlyList<VendorSubjectDraftInput> subjects,
        IReadOnlyList<VendorScopeDraftInput>? scopes,
        bool scopesEnabled,
        Dictionary<string, VendorLicenseSubject> known,
        HashSet<string> seenSubjects,
        List<VendorCompanyDraftEntry> companies,
        HashSet<string> knownScopeReferences,
        Dictionary<string, string> existingScopeBySubject,
        List<VendorScopeDraftEntry> result,
        out string? errorCode)
    {
        errorCode = null;
        const string invalidAllocation = "invalid_v3_scope_allocation";
        if (!scopesEnabled)
        {
            if (scopes is { Count: > 0 } || subjects.Any(subject => subject.ScopeMaxUsers is not null))
            {
                errorCode = invalidAllocation;
                return false;
            }

            return true;
        }

        var seenScopes = new HashSet<string>(StringComparer.Ordinal);
        var subjectsWithScope = new HashSet<string>(StringComparer.Ordinal);
        if (scopes is not null)
        {
            if (scopes.Count > LicenseInputLimits.MaxScopeEntitlementCount)
            {
                errorCode = invalidAllocation;
                return false;
            }

            foreach (var input in scopes)
            {
                // The subject must be an Active individual of this customer that is part of this draft; a legal
                // subject never owns a scope (D-141) and the scope kind is never client-chosen.
                if (input is null || !VendorLicenseCompanyDraft.IsValidDescriptor(input.Descriptor) ||
                    string.IsNullOrWhiteSpace(input.SubjectReference) ||
                    !seenSubjects.Contains(input.SubjectReference) ||
                    !known.TryGetValue(input.SubjectReference, out var stored) ||
                    stored.SubjectKind != LicenseSubjectKinds.Individual ||
                    input.Modules is null || input.MaxUsers is null || input.Features is null ||
                    input.Modules.Any(string.IsNullOrWhiteSpace) || input.Features.Any(feature => feature is null) ||
                    !subjectsWithScope.Add(input.SubjectReference))
                {
                    errorCode = invalidAllocation;
                    return false;
                }

                string reference;
                if (string.IsNullOrWhiteSpace(input.ScopeReference))
                {
                    // Redraft stability: an individual keeps the scope the server already generated for it.
                    reference = existingScopeBySubject.TryGetValue(input.SubjectReference, out var existing)
                        ? existing
                        : Guid.NewGuid().ToString("D");
                }
                else
                {
                    // Only the reference the server already issued to THIS subject is accepted; a reference of another
                    // subject must not be movable by the operator.
                    reference = input.ScopeReference.Trim();
                    if (!knownScopeReferences.Contains(reference) ||
                        !existingScopeBySubject.TryGetValue(input.SubjectReference, out var owned) ||
                        !string.Equals(owned, reference, StringComparison.Ordinal))
                    {
                        errorCode = "scope_reference_unknown";
                        return false;
                    }
                }

                if (!seenScopes.Add(reference))
                {
                    errorCode = "scope_reference_duplicate";
                    return false;
                }

                result.Add(new VendorScopeDraftEntry(
                    reference, stored.SubjectReference, LicenseScopeKinds.Individual, input.Descriptor!.Trim(),
                    input.Modules.Select(code => code.Trim()).Order(StringComparer.Ordinal).ToArray(),
                    input.MaxUsers,
                    input.Features.OrderBy(feature => feature!.Code, StringComparer.Ordinal).ToArray()));
            }
        }

        // Convenience: an individual with purchased (non-Trade) modules and no Company/scope allocation gets exactly
        // one server-generated scope. The operator supplies only maxUsers (ScopeMaxUsers); Trade stays Company-only.
        foreach (var input in subjects)
        {
            if (known[input.SubjectReference!].SubjectKind != LicenseSubjectKinds.Individual ||
                subjectsWithScope.Contains(input.SubjectReference!) ||
                companies.Any(company => company.SubjectReference == input.SubjectReference))
            {
                // ScopeMaxUsers is only meaningful for an auto-created scope; never silently ignore it.
                if (input.ScopeMaxUsers is not null)
                {
                    errorCode = invalidAllocation;
                    return false;
                }

                continue;
            }

            var modules = input.Modules!.Select(code => code.Trim())
                .Where(code => code != LicenseSubsystemCodes.TradeImport).Order(StringComparer.Ordinal).ToArray();
            if (modules.Length == 0)
            {
                if (input.ScopeMaxUsers is not null)
                {
                    errorCode = invalidAllocation;
                    return false;
                }

                continue;
            }

            if (input.ScopeMaxUsers is null)
            {
                errorCode = invalidAllocation;
                return false;
            }

            var reference = existingScopeBySubject.TryGetValue(input.SubjectReference!, out var existing)
                ? existing
                : Guid.NewGuid().ToString("D");
            if (!seenScopes.Add(reference))
            {
                errorCode = "scope_reference_duplicate";
                return false;
            }

            result.Add(new VendorScopeDraftEntry(
                reference, input.SubjectReference!, LicenseScopeKinds.Individual, input.Descriptor!.Trim(), modules,
                input.ScopeMaxUsers,
                input.Features!.Where(feature => feature is not null && !RequiresTrade(feature))
                    .OrderBy(feature => feature!.Code, StringComparer.Ordinal).ToArray()));
        }

        return true;
    }

    /// <summary>True when any company/scope/auto-scope user limit is above the plan ceiling.</summary>
    public static bool ExceedsMaxUsersCeiling(
        IReadOnlyList<VendorCompanyDraftInput>? companies,
        IReadOnlyList<VendorScopeDraftInput>? scopes,
        IReadOnlyList<VendorSubjectDraftInput>? subjects,
        int ceiling) =>
        companies?.Any(company => company is not null && company.MaxUsers > ceiling) == true ||
        scopes?.Any(scope => scope is not null && scope.MaxUsers > ceiling) == true ||
        subjects?.Any(subject => subject is not null && subject.ScopeMaxUsers > ceiling) == true;

    private static bool RequiresTrade(LicenseFeatureEntitlement feature) =>
        feature.Code is not null &&
        LicenseFeatureCatalog.TryGetDefinition(feature.Code, out var definition) &&
        string.Equals(definition?.RequiredModule, LicenseSubsystemCodes.TradeImport, StringComparison.Ordinal);

    public static bool TryToEntitlements(
        VendorCompanyDraft draft,
        string deploymentModel,
        out IReadOnlyList<LicenseSubjectEntitlement?> subjects,
        out IReadOnlyList<CompanyLicenseEntitlement?> companies) =>
        TryToEntitlements(draft, deploymentModel, out subjects, out companies, out _);

    /// <summary>Converts the stored draft; <paramref name="scopes"/> is null when the draft has no scope allocation.</summary>
    public static bool TryToEntitlements(
        VendorCompanyDraft draft,
        string deploymentModel,
        out IReadOnlyList<LicenseSubjectEntitlement?> subjects,
        out IReadOnlyList<CompanyLicenseEntitlement?> companies,
        out IReadOnlyList<ScopeLicenseEntitlement?>? scopes)
    {
        subjects = [];
        companies = [];
        scopes = null;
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

        if (draft.Scopes is { Count: > 0 })
        {
            var scopeList = new List<ScopeLicenseEntitlement?>(draft.Scopes.Count);
            foreach (var scope in draft.Scopes)
            {
                if (scope is null || scope.Modules is null || scope.MaxUsers is null || scope.Features is null)
                    return false;
                scopeList.Add(new ScopeLicenseEntitlement(
                    scope.ScopeReference, scope.SubjectReference, scope.ScopeKind, scope.Modules,
                    scope.MaxUsers.Value, scope.Features));
            }

            scopes = scopeList;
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
                subject.SubjectReference, subject.SubjectKind, subject.Descriptor, null, null, null)).ToArray(),
            draft.Scopes?.Select(scope => new VendorScopeDraftEntry(
                scope.ScopeReference, scope.SubjectReference, scope.ScopeKind, scope.Descriptor, null, null, null)).ToArray());
        return JsonSerializer.Serialize(reduced, Json);
    }
}
