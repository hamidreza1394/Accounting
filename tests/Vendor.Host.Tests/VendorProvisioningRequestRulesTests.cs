using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

public sealed class VendorProvisioningRequestRulesTests
{

    [Fact]
    public void InitialAdminEmail_IsRequiredAndMustBeValid()
    {
        Assert.Equal("invalid_provisioning_admin_email",
            VendorProvisioningRequestRules.Validate(ValidRequest() with { InitialAdminEmail = null }));
        Assert.Equal("invalid_provisioning_admin_email",
            VendorProvisioningRequestRules.Validate(ValidRequest() with { InitialAdminEmail = "not-an-email" }));
        Assert.Null(VendorProvisioningRequestRules.Validate(ValidRequest() with { InitialAdminEmail = "admin@example.com" }));
    }

    [Fact]
    public void InitialAdminUserName_FollowsTheCustomerSoftwareRule()
    {
        // The customer software signs in only ^[a-zA-Z0-9._@+-]{3,20}$ (Constants.RegularExpression.Username);
        // a wider Vendor rule let the operator fill the whole form and fail after the package was signed.
        Assert.Equal("invalid_provisioning_configuration",
            VendorProvisioningRequestRules.Validate(ValidRequest() with { InitialAdminUserName = "ab" }));
        Assert.Equal("invalid_provisioning_configuration",
            VendorProvisioningRequestRules.Validate(ValidRequest() with { InitialAdminUserName = new string('a', 21) }));
        Assert.Null(VendorProvisioningRequestRules.Validate(
            ValidRequest() with { InitialAdminUserName = new string('a', 20) }));
        Assert.Equal("invalid_provisioning_configuration",
            VendorProvisioningRequestRules.Validate(ValidRequest() with { InitialAdminUserName = "مدیر_اول" }));
        Assert.Null(VendorProvisioningRequestRules.Validate(
            ValidRequest() with { InitialAdminUserName = "admin.alef" }));
    }

    [Fact]
    public void ArchivedCustomer_IsDeliverableButNeverActive()
    {
        // An accepted exchange stays completable after the archive (D-173 §3.1) ...
        Assert.True(VendorProvisioningRequestRules.IsTargetDeliverable("Archived", "Active"));
        Assert.False(VendorProvisioningRequestRules.IsTargetActive("Archived", "Active"));
        // ... while a suspended/expired target still refuses a stale signed package, and an archived
        // customer with a non-active installation is never a delivery target.
        Assert.False(VendorProvisioningRequestRules.IsTargetDeliverable("Suspended", "Active"));
        Assert.False(VendorProvisioningRequestRules.IsTargetDeliverable("Archived", "Suspended"));
        Assert.False(VendorProvisioningRequestRules.IsTargetDeliverable(null, "Active"));
        Assert.True(VendorProvisioningRequestRules.IsTargetDeliverable("Active", "Active"));
    }

    [Fact]
    public void ValidConfiguration_IsAccepted()
    {
        var error = VendorProvisioningRequestRules.Validate(ValidRequest());

        Assert.Null(error);
    }

    [Fact]
    public void MissingOrInvalidFiscalPeriod_IsRejected()
    {
        var request = ValidRequest();

        Assert.Equal("invalid_provisioning_fiscal_period",
            VendorProvisioningRequestRules.Validate(request with { FiscalPeriodTitle = null }));
        Assert.Equal("invalid_provisioning_fiscal_period",
            VendorProvisioningRequestRules.Validate(request with
            {
                FiscalPeriodStartDate = new DateOnly(2027, 1, 1),
                FiscalPeriodEndDate = new DateOnly(2026, 1, 1)
            }));
    }

    [Fact]
    public void ParentCompanyReference_IsRequiredOnlyForSubsidiaries()
    {
        var request = ValidRequest();

        Assert.Equal("invalid_provisioning_parent_company_reference",
            VendorProvisioningRequestRules.Validate(request with
            {
                CompanyType = "subsidiary",
                ParentCompanyReference = null
            }));
        Assert.Equal("invalid_provisioning_parent_company_reference",
            VendorProvisioningRequestRules.Validate(request with
            {
                CompanyType = "independent",
                ParentCompanyReference = "a0b1c2d3-e4f5-4678-9012-abcdefabcdef"
            }));
        Assert.Null(VendorProvisioningRequestRules.Validate(request with
        {
            CompanyType = "subsidiary",
            ParentCompanyReference = "a0b1c2d3-e4f5-4678-9012-abcdefabcdef"
        }));

        Assert.Equal("invalid_provisioning_parent_company_reference",
            VendorProvisioningRequestRules.Validate(request with
            {
                CompanyType = "subsidiary",
                ParentCompanyReference = "parent-001"
            }));
        Assert.Null(VendorProvisioningRequestRules.Validate(request with
        {
            CompanyType = "subsidiary",
            ParentCompanyReference = "A0B1C2D3-E4F5-4678-9012-ABCDEFABCDEF"
        }));
    }

    [Theory]
    [InlineData("future-module")]
    [InlineData("finance")]
    public void UnknownOrDuplicateSubsystems_AreRejected(string subsystem)
    {
        var request = ValidRequest() with
        {
            Subsystems = subsystem == "finance"
                ? new[] { "finance", "finance" }
                : new[] { subsystem }
        };

        Assert.Equal("invalid_provisioning_subsystems", VendorProvisioningRequestRules.Validate(request));
    }

    [Fact]
    public void Payroll_IsRejectedWithAPreciseCodeUntilCustomerSideActivationExists()
    {
        // Payroll stays licensable but its customer-side activation does not exist yet: the vendor
        // request path rejects it precisely instead of failing later in the package validator.
        var request = ValidRequest() with { Subsystems = new[] { "finance", "payroll" } };

        Assert.Equal("payroll_provisioning_not_available", VendorProvisioningRequestRules.Validate(request));
    }

    [Theory]
    [InlineData("company", "invalid", "administrator", "invalid_provisioning_configuration")]
    [InlineData("", "independent", "administrator", "invalid_provisioning_configuration")]
    [InlineData("Company", "independent", "x", "invalid_provisioning_configuration")]
    public void InvalidCompanyOrAdminSettings_AreRejected(
        string companyName, string companyType, string adminUserName, string expectedError)
    {
        var request = ValidRequest() with
        {
            CompanyName = companyName,
            CompanyType = companyType,
            InitialAdminUserName = adminUserName
        };

        Assert.Equal(expectedError, VendorProvisioningRequestRules.Validate(request));
    }

    [Theory]
    [InlineData("Active", "Active", true)]
    [InlineData("Inactive", "Active", false)]
    [InlineData("Suspended", "Active", false)]
    [InlineData("Active", "Inactive", false)]
    [InlineData(null, "Active", false)]
    [InlineData("Active", null, false)]
    public void ProvisioningTargetMustBeActive(string? customerStatus, string? installationStatus, bool expected)
    {
        Assert.Equal(expected, VendorProvisioningRequestRules.IsTargetActive(customerStatus, installationStatus));
    }

    [Fact]
    public void RepeatedRequestId_WithSameConfiguration_IsIdempotent()
    {
        var request = ValidRequest();
        var payload = new CustomerProvisioningPayload(
            CustomerProvisioningPackageValidator.CurrentPayloadSchemaVersion,
            request.RequestId.ToString("D"),
            "customer-001",
            "install-001",
            request.CompanyName!,
            request.CompanyType!,
            request.InitialAdminUserName!,
            request.Subsystems!,
            DateTimeOffset.UtcNow.AddMinutes(-1),
            DateTimeOffset.UtcNow.AddHours(1),
            "abcdefghijklmnopqrstuvwxyz0123456789_-",
            request.FiscalPeriodTitle,
            request.FiscalPeriodStartDate,
            request.FiscalPeriodEndDate,
            request.ParentCompanyReference,
            request.InitialAdminEmail,
            request.LicenseId.ToString("D"),
            7);

        Assert.True(VendorProvisioningRequestRules.MatchesExisting(payload, request, "customer-001", "install-001",
            VendorProvisioningLicenseBindingResult.Success(request.LicenseId.ToString("D"), 7,
                request.Subsystems!, request.Subsystems!)));
    }

    [Fact]
    public void LicenseIdIsRequiredAndSubsystemSelectionMayBeOmitted()
    {
        Assert.Equal("invalid_provisioning_request_id",
            VendorProvisioningRequestRules.Validate(ValidRequest() with { LicenseId = Guid.Empty }));
        Assert.Null(VendorProvisioningRequestRules.Validate(ValidRequest() with { Subsystems = null }));
    }

    [Fact]
    public void RepeatedRequestId_RequiresSameLicenseAndSequence()
    {
        var request = ValidRequest();
        var payload = new CustomerProvisioningPayload(
            4, request.RequestId.ToString("D"), "customer-001", "install-001",
            request.CompanyName!, request.CompanyType!, request.InitialAdminUserName!,
            request.Subsystems!, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1),
            "abcdefghijklmnopqrstuvwxyz0123456789_-", request.FiscalPeriodTitle,
            request.FiscalPeriodStartDate, request.FiscalPeriodEndDate,
            request.ParentCompanyReference, request.InitialAdminEmail,
            request.LicenseId.ToString("D"), 7);

        Assert.False(VendorProvisioningRequestRules.MatchesExisting(payload, request with { LicenseId = Guid.NewGuid() },
            "customer-001", "install-001", VendorProvisioningLicenseBindingResult.Success(
                Guid.NewGuid().ToString("D"), 7, request.Subsystems!, request.Subsystems!)));
        Assert.False(VendorProvisioningRequestRules.MatchesExisting(payload, request,
            "customer-001", "install-001", VendorProvisioningLicenseBindingResult.Success(
                request.LicenseId.ToString("D"), 8, request.Subsystems!, request.Subsystems!)));
    }

    [Fact]
    public void RepeatedRequestId_WithChangedConfiguration_IsNotIdempotent()
    {
        var request = ValidRequest();
        var payload = new CustomerProvisioningPayload(
            CustomerProvisioningPackageValidator.CurrentPayloadSchemaVersion,
            request.RequestId.ToString("D"),
            "customer-001",
            "install-001",
            request.CompanyName!,
            request.CompanyType!,
            request.InitialAdminUserName!,
            request.Subsystems!,
            DateTimeOffset.UtcNow.AddMinutes(-1),
            DateTimeOffset.UtcNow.AddHours(1),
            "abcdefghijklmnopqrstuvwxyz0123456789_-",
            request.FiscalPeriodTitle,
            request.FiscalPeriodStartDate,
            request.FiscalPeriodEndDate,
            request.ParentCompanyReference,
            request.InitialAdminEmail,
            request.LicenseId.ToString("D"),
            7);

        Assert.False(VendorProvisioningRequestRules.MatchesExisting(
            payload, request with { CompanyName = "Different Company" }, "customer-001", "install-001",
            VendorProvisioningLicenseBindingResult.Success(request.LicenseId.ToString("D"), 7,
                request.Subsystems!, request.Subsystems!)));
    }

    [Fact]
    public void CurrentBindingComparisonRejectsOldSequenceWrongLicenseAndChangedSubsystems()
    {
        var request = ValidRequest();
        var payload = new CustomerProvisioningPayload(
            4, request.RequestId.ToString("D"), "customer-001", "install-001",
            request.CompanyName!, request.CompanyType!, request.InitialAdminUserName!,
            request.Subsystems!, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1),
            "abcdefghijklmnopqrstuvwxyz0123456789_-", request.FiscalPeriodTitle,
            request.FiscalPeriodStartDate, request.FiscalPeriodEndDate,
            request.ParentCompanyReference, request.InitialAdminEmail,
            request.LicenseId.ToString("D"), 7);

        var current = VendorProvisioningLicenseBindingResult.Success(
            request.LicenseId.ToString("D"), 7, request.Subsystems!, request.Subsystems!);
        Assert.True(VendorProvisioningLicenseBindingRules.MatchesCurrentBinding(payload, current));

        Assert.False(VendorProvisioningLicenseBindingRules.MatchesCurrentBinding(
            payload, VendorProvisioningLicenseBindingResult.Success(
                request.LicenseId.ToString("D"), 8, request.Subsystems!, request.Subsystems!)));
        Assert.False(VendorProvisioningLicenseBindingRules.MatchesCurrentBinding(
            payload, VendorProvisioningLicenseBindingResult.Success(
                Guid.NewGuid().ToString("D"), 7, request.Subsystems!, request.Subsystems!)));
        Assert.False(VendorProvisioningLicenseBindingRules.MatchesCurrentBinding(
            payload, VendorProvisioningLicenseBindingResult.Success(
                request.LicenseId.ToString("D"), 7, ["finance"], ["finance", "sales"])));
        Assert.False(VendorProvisioningLicenseBindingRules.MatchesCurrentBinding(
            payload with { SchemaVersion = 3, LicenseId = null, Sequence = null }, current));
    }

    private static CreateVendorProvisioningRequest ValidRequest() => new(
        Guid.Parse("9b0d2c4d-53bc-4bb2-a22c-90b30f2b58e8"),
        Guid.Parse("8b0d2c4d-53bc-4bb2-a22c-90b30f2b58e8"),
        Guid.Parse("7b0d2c4d-53bc-4bb2-a22c-90b30f2b58e8"),
        Guid.Parse("6b0d2c4d-53bc-4bb2-a22c-90b30f2b58e8"),
        "Company Example",
        "independent",
        "initial-admin",
        new[] { "inventory", "finance" },
        "سال مالی ۱۴۰۵",
        new DateOnly(2026, 3, 21),
        new DateOnly(2027, 3, 20),
        null,
        "admin@example.com");
}
