using Faranou.Licensing.Contracts;
using System.Net.Mail;

namespace Faranou.Vendor.Host.Authorization;

/// <param name="CompanyReference">
/// Selector among the references granted by the signed company-scoped license. It is never the issued
/// value: the issued reference is read from the verified signed payload
/// (see <see cref="VendorProvisioningCompanyReferenceRules"/>).
/// </param>
public sealed record CreateVendorProvisioningRequest(
    Guid RequestId,
    Guid CustomerId,
    Guid InstallationId,
    Guid LicenseId,
    string? CompanyName,
    string? CompanyType,
    string? InitialAdminUserName,
    IReadOnlyList<string>? Subsystems,
    string? FiscalPeriodTitle = null,
    DateOnly? FiscalPeriodStartDate = null,
    DateOnly? FiscalPeriodEndDate = null,
    string? ParentCompanyReference = null,
    string? InitialAdminEmail = null,
    string? CompanyReference = null);

/// <summary>Pure validation rules for a Vendor-side provisioning request; no customer DB access.</summary>
public static class VendorProvisioningRequestRules
{
    private static readonly HashSet<string> CompanyTypes =
        new(StringComparer.Ordinal) { "independent", "parent", "subsidiary" };

    public static string? Validate(CreateVendorProvisioningRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.RequestId == Guid.Empty || request.CustomerId == Guid.Empty || request.InstallationId == Guid.Empty || request.LicenseId == Guid.Empty)
            return "invalid_provisioning_request_id";

        var companyName = request.CompanyName?.Trim();
        var companyType = request.CompanyType?.Trim();
        var adminUserName = request.InitialAdminUserName?.Trim();
        if (string.IsNullOrWhiteSpace(companyName) || companyName.Length > 200 ||
            companyName.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(companyType) || !CompanyTypes.Contains(companyType) ||
            // The customer software only signs in Latin user names (Constants.RegularExpression.Username,
            // mirrored by the quick-install form): reject anything else here, before any record is
            // created, instead of letting the customer activation fail after the package was signed.
            adminUserName is null ||
            !System.Text.RegularExpressions.Regex.IsMatch(adminUserName, "^[a-zA-Z0-9._@+-]{3,20}$"))
            return "invalid_provisioning_configuration";

        var adminEmail = request.InitialAdminEmail?.Trim();
        if (string.IsNullOrWhiteSpace(adminEmail) ||
            adminEmail.Length > 254 ||
            adminEmail.Any(char.IsControl) ||
            !MailAddress.TryCreate(adminEmail, out var parsedEmail) ||
            !string.Equals(parsedEmail.Address, adminEmail, StringComparison.OrdinalIgnoreCase))
            return "invalid_provisioning_admin_email";

        // Payroll is licensable but its customer-side activation does not exist yet: reject the
        // request precisely (with a dedicated code) instead of failing later in the package
        // validator or reporting a provisioning success that never activates the subsystem.
        if (request.Subsystems is not null &&
            request.Subsystems.Any(code => string.Equals(code?.Trim(), LicenseSubsystemCodes.Payroll, StringComparison.Ordinal)))
            return "payroll_provisioning_not_available";

        if (request.Subsystems is not null &&
            (request.Subsystems.Count is < 1 or > CustomerProvisioningPackageValidator.MaxPackageSubsystemCount ||
             request.Subsystems.Any(code => string.IsNullOrWhiteSpace(code) || !LicenseSubsystemCodes.IsAllowed(code)) ||
             request.Subsystems.Distinct(StringComparer.Ordinal).Count() != request.Subsystems.Count))
            return "invalid_provisioning_subsystems";

        var fiscalPeriodTitle = request.FiscalPeriodTitle?.Trim();
        if (string.IsNullOrWhiteSpace(fiscalPeriodTitle) ||
            fiscalPeriodTitle.Length > 100 ||
            fiscalPeriodTitle.Any(char.IsControl) ||
            request.FiscalPeriodStartDate is null ||
            request.FiscalPeriodEndDate is null ||
            request.FiscalPeriodStartDate.Value >= request.FiscalPeriodEndDate.Value)
            return "invalid_provisioning_fiscal_period";

        if (request.CompanyReference is not null &&
            !StructuralValidation.IsValidCompanyReference(request.CompanyReference))
            return "invalid_provisioning_company_reference";

        var parentReference = request.ParentCompanyReference?.Trim();
        var hasValidParentReference = Guid.TryParseExact(parentReference, "D", out var parentRequestId) &&
            parentRequestId != Guid.Empty &&
            string.Equals(parentReference, parentRequestId.ToString("D"), StringComparison.OrdinalIgnoreCase);
        if (companyType == "subsidiary" ? !hasValidParentReference : request.ParentCompanyReference is not null)
            return "invalid_provisioning_parent_company_reference";

        return null;
    }

    private static bool SameRequestReference(string? left, string? right)
    {
        if (left is null || right is null) return left is null && right is null;
        return Guid.TryParseExact(left, "D", out var leftId) &&
               Guid.TryParseExact(right.Trim(), "D", out var rightId) &&
               leftId == rightId;
    }

    public static bool IsTargetActive(string? customerStatus, string? installationStatus) =>
        string.Equals(customerStatus, "Active", StringComparison.Ordinal) &&
        string.Equals(installationStatus, "Active", StringComparison.Ordinal);

    /// <summary>
    /// A target that may still COMPLETE work accepted while it was active (D-171 §3.1): signing an
    /// approved request and delivering its signed package stay possible after the customer was
    /// archived — otherwise archiving would strand an accepted exchange — while a suspended or
    /// otherwise inactive target keeps refusing a stale package. It never permits new work.
    /// </summary>
    public static bool IsTargetDeliverable(string? customerStatus, string? installationStatus) =>
        IsTargetActive(customerStatus, installationStatus) ||
        string.Equals(customerStatus, VendorCustomerArchive.ArchivedStatus, StringComparison.Ordinal) &&
        string.Equals(installationStatus, "Active", StringComparison.Ordinal);

    /// <summary>
    /// Builds the canonical payload from a resolved binding. Schema v4 for legacy licenses; schema v5 only
    /// when the binding carries a CompanyReference read from the signed license. The browser-supplied
    /// selector is never copied into the payload.
    /// </summary>
    public static CustomerProvisioningPayload BuildPayload(
        CreateVendorProvisioningRequest request,
        string requestId,
        string customerReference,
        string installationId,
        VendorProvisioningLicenseBindingResult binding,
        DateTimeOffset now,
        string nonce)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(binding);
        if (!binding.Succeeded || binding.Subsystems is null || binding.LicenseId is null)
            throw new InvalidOperationException("A provisioning payload requires a successfully resolved license binding.");

        var schemaVersion = binding.CompanyReference is null
            ? CustomerProvisioningPackageValidator.CurrentPayloadSchemaVersion
            : CustomerProvisioningPackageValidator.CompanyReferencePayloadSchemaVersion;
        return new CustomerProvisioningPayload(
            schemaVersion,
            requestId,
            customerReference,
            installationId,
            request.CompanyName!.Trim(),
            request.CompanyType!.Trim(),
            request.InitialAdminUserName!.Trim(),
            binding.Subsystems,
            now,
            now.AddHours(CustomerProvisioningPackageValidator.MaxPackageLifetimeHours),
            nonce,
            request.FiscalPeriodTitle!.Trim(),
            request.FiscalPeriodStartDate,
            request.FiscalPeriodEndDate,
            request.ParentCompanyReference?.Trim(),
            request.InitialAdminEmail!.Trim(),
            binding.LicenseId,
            binding.Sequence,
            binding.CompanyReference);
    }

    public static bool MatchesExisting(
        CustomerProvisioningPayload existing,
        CreateVendorProvisioningRequest request,
        string customerReference,
        string installationId,
        VendorProvisioningLicenseBindingResult licenseBinding)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(licenseBinding);

        // Schema v4 (legacy license) carries no reference; schema v5 carries exactly the signed one, and a
        // replay is the same request only when the operator selected that same reference again.
        var expectedSchemaVersion = licenseBinding.CompanyReference is null
            ? CustomerProvisioningPackageValidator.CurrentPayloadSchemaVersion
            : CustomerProvisioningPackageValidator.CompanyReferencePayloadSchemaVersion;

        return licenseBinding.Succeeded &&
               string.Equals(request.CompanyReference, licenseBinding.CompanyReference, StringComparison.Ordinal) &&
               string.Equals(existing.CompanyReference, licenseBinding.CompanyReference, StringComparison.Ordinal) &&
               string.Equals(request.LicenseId.ToString("D"), licenseBinding.LicenseId, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(existing.RequestId, request.RequestId.ToString("D"), StringComparison.OrdinalIgnoreCase) &&
               string.Equals(existing.CustomerReference, customerReference, StringComparison.Ordinal) &&
               string.Equals(existing.InstallationId, installationId, StringComparison.Ordinal) &&
               string.Equals(existing.LicenseId, licenseBinding.LicenseId, StringComparison.OrdinalIgnoreCase) &&
               existing.Sequence == licenseBinding.Sequence &&
               string.Equals(existing.CompanyName, request.CompanyName?.Trim(), StringComparison.Ordinal) &&
               string.Equals(existing.CompanyType, request.CompanyType?.Trim(), StringComparison.Ordinal) &&
               string.Equals(existing.InitialAdminUserName, request.InitialAdminUserName?.Trim(), StringComparison.Ordinal) &&
               string.Equals(existing.InitialAdminEmail, request.InitialAdminEmail?.Trim(), StringComparison.OrdinalIgnoreCase) &&
               existing.SchemaVersion == expectedSchemaVersion &&
               string.Equals(existing.FiscalPeriodTitle, request.FiscalPeriodTitle?.Trim(), StringComparison.Ordinal) &&
               existing.FiscalPeriodStartDate == request.FiscalPeriodStartDate &&
               existing.FiscalPeriodEndDate == request.FiscalPeriodEndDate &&
               SameRequestReference(existing.ParentCompanyReference, request.ParentCompanyReference) &&
               licenseBinding.Subsystems is not null &&
               existing.Subsystems.Order(StringComparer.Ordinal)
                   .SequenceEqual(licenseBinding.Subsystems.Order(StringComparer.Ordinal), StringComparer.Ordinal);

}
}
