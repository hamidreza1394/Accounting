using Faranou.Licensing.Contracts;
using Microsoft.AspNetCore.Http;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Selects the one CompanyReference a company-bound provisioning request may carry. The reference is
/// read only from the verified, signed LicensePayload v2 (<c>CompanyEntitlements</c>). The operator value
/// is a selector: it must already be a member of the signed set and is never used as the issued value.
/// Installation-wide limits (<c>MaxCompanies</c>, legacy <c>Subsystems</c>) are never company grants.
/// </summary>
public static class VendorProvisioningCompanyReferenceRules
{
    public static VendorProvisioningCompanySelection Select(
        LicensePayload signedPayload,
        string? requestedCompanyReference,
        IReadOnlyList<string>? requestedSubsystems,
        DateTimeOffset? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(signedPayload);

        var isV3 = signedPayload.FormatVersion == LicensePayload.SubjectEntitlementFormatVersion;
        if (signedPayload.FormatVersion != LicensePayload.CurrentFormatVersion && !isV3)
            return VendorProvisioningCompanySelection.BadRequest("provisioning_company_reference_not_applicable");

        if (requestedCompanyReference is null)
            return VendorProvisioningCompanySelection.BadRequest("provisioning_company_reference_required");

        var companies = signedPayload.CompanyEntitlements ?? [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var company in companies)
        {
            // A well-formed signed payload never contains these; refuse rather than choose between them.
            if (company is null ||
                !StructuralValidation.IsValidCompanyReference(company.CompanyReference) ||
                !seen.Add(company.CompanyReference!))
                return VendorProvisioningCompanySelection.Conflict("provisioning_company_reference_invalid");
        }

        // Company resolution is the engine's decision over the signed payload: the selector must
        // already be a member of the signed entitlement set, never an inferred or client value.
        // v3: the company must additionally be allocated from exactly one existing Subject of the payload.
        var selected = !isV3
            ? EntitlementPolicyEngine.ResolveCompany(signedPayload, requestedCompanyReference)
            : EntitlementPolicyEngine.EvaluateCompanyV3(signedPayload, requestedCompanyReference).Allowed
                ? ResolveListedCompany(signedPayload, requestedCompanyReference)
                : null;
        if (selected is null)
            return VendorProvisioningCompanySelection.Conflict("provisioning_company_reference_not_entitled");

        // TRADE_IMPORT is a company module but not a provisioning subsystem code, and payroll has
        // no customer-side activation yet: both stay out of provisioning packages (the license may
        // still carry them; only the package path is narrower — IsProvisioningReady).
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        bool ModuleAllowed(string code) => isV3
            ? EntitlementPolicyEngine.EvaluateModuleV3(signedPayload, selected.CompanyReference, code, now).Allowed
            : EntitlementPolicyEngine.EvaluateModule(signedPayload, selected.CompanyReference, code).Allowed;

        var entitlements = (selected.Modules ?? [])
            .Where(LicenseSubsystemCodes.IsProvisioningReady)
            .Where(ModuleAllowed)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (entitlements.Length == 0)
            return VendorProvisioningCompanySelection.Conflict("provisioning_license_has_no_subsystems");

        string[] chosen;
        if (requestedSubsystems is null)
        {
            chosen = entitlements;
        }
        else
        {
            // Precise rejection before the generic shape check so the operator sees why payroll
            // cannot be provisioned yet.
            if (requestedSubsystems.Any(code => string.Equals(code?.Trim(), LicenseSubsystemCodes.Payroll, StringComparison.Ordinal)))
                return VendorProvisioningCompanySelection.BadRequest("payroll_provisioning_not_available");

            if (requestedSubsystems.Count is < 1 or > CustomerProvisioningPackageValidator.MaxPackageSubsystemCount ||
                requestedSubsystems.Any(code => string.IsNullOrWhiteSpace(code) ||
                    !LicenseSubsystemCodes.IsAllowed(code)) ||
                requestedSubsystems.Distinct(StringComparer.Ordinal).Count() != requestedSubsystems.Count)
                return VendorProvisioningCompanySelection.BadRequest("invalid_provisioning_subsystems");

            chosen = requestedSubsystems.Order(StringComparer.Ordinal).ToArray();
            // Module entitlement is decided by the engine over the signed company entitlement:
            // the requested subset can only narrow, never expand, the signed grant.
            if (chosen.Any(code => !ModuleAllowed(code)))
                return VendorProvisioningCompanySelection.Conflict("provisioning_subsystem_not_entitled");
        }

        return VendorProvisioningCompanySelection.Success(selected.CompanyReference!, chosen, entitlements);
    }

    private static CompanyLicenseEntitlement? ResolveListedCompany(LicensePayload payload, string companyReference) =>
        (payload.CompanyEntitlements ?? []).FirstOrDefault(item =>
            item is not null && string.Equals(item.CompanyReference, companyReference, StringComparison.Ordinal));
}

public sealed record VendorProvisioningCompanySelection(
    bool Succeeded,
    int StatusCode,
    string? ErrorCode,
    string? CompanyReference = null,
    IReadOnlyList<string>? Subsystems = null,
    IReadOnlyList<string>? Entitlements = null)
{
    public static VendorProvisioningCompanySelection Success(
        string companyReference, IReadOnlyList<string> subsystems, IReadOnlyList<string> entitlements) =>
        new(true, StatusCodes.Status200OK, null, companyReference, subsystems, entitlements);

    public static VendorProvisioningCompanySelection BadRequest(string code) =>
        new(false, StatusCodes.Status400BadRequest, code);

    public static VendorProvisioningCompanySelection Conflict(string code) =>
        new(false, StatusCodes.Status409Conflict, code);
}
