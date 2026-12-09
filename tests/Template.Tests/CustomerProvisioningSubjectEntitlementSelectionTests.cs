using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Provisioning may use a payload v3 only when the runtime evaluator vouched for exactly this license and
/// installation. These tests pin each condition so removing one turns a test red.
/// </summary>
public sealed class CustomerProvisioningSubjectEntitlementSelectionTests
{
    private const string Installation = "install-0001";
    private const string LicenseId = "lic-00000003";

    private static LicensePayload V3(string installation = Installation, string licenseId = LicenseId) => new(
        LicensePayload.SubjectEntitlementFormatVersion, licenseId, installation, "faranou-accounting",
        LicensePayload.KindPerpetual, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, 0, 1,
        new LicenseLimits(3, Array.Empty<string>()))
    {
        DeploymentModel = LicenseDeploymentModels.Dedicated
    };

    [Fact]
    public void UsableEvaluation_ForSameLicenseAndInstallation_IsAccepted()
    {
        var payload = V3();
        var evaluation = CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, payload);

        var selected = CustomerCompanyEntitlementResolver.SelectValidatedCompanyLicense(
            evaluation, LicenseId, Installation);

        Assert.Same(payload, selected);
    }

    [Fact]
    public void RejectedEvaluation_FlagOffOrInvalid_YieldsNothing()
    {
        var rejected = CustomerLicenseRuntimeResult.Rejected("payload_structure_invalid", LicenseId, 1);

        Assert.Null(CustomerCompanyEntitlementResolver.SelectValidatedCompanyLicense(
            rejected, LicenseId, Installation));
        Assert.Null(CustomerCompanyEntitlementResolver.SelectValidatedCompanyLicense(
            null, LicenseId, Installation));
    }

    [Fact]
    public void DifferentLicenseId_IsRejected()
    {
        var evaluation = CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, V3(licenseId: "lic-OTHER"));

        Assert.Null(CustomerCompanyEntitlementResolver.SelectValidatedCompanyLicense(
            evaluation, LicenseId, Installation));
    }

    [Fact]
    public void DifferentInstallation_IsRejected()
    {
        var evaluation = CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, V3(installation: "install-9999"));

        Assert.Null(CustomerCompanyEntitlementResolver.SelectValidatedCompanyLicense(
            evaluation, LicenseId, Installation));
    }

    [Fact]
    public void V2Payload_FromUsableEvaluation_IsAccepted()
    {
        var v2 = V3() with { FormatVersion = LicensePayload.CurrentFormatVersion };
        var evaluation = CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, v2);

        Assert.Same(v2, CustomerCompanyEntitlementResolver.SelectValidatedCompanyLicense(
            evaluation, LicenseId, Installation));
    }

    [Fact]
    public void V1Payload_IsNeverSelectedForCompanyBoundProvisioning()
    {
        var v1 = V3() with { FormatVersion = 1 };
        var evaluation = CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, v1);

        Assert.Null(CustomerCompanyEntitlementResolver.SelectValidatedCompanyLicense(
            evaluation, LicenseId, Installation));
    }
}
