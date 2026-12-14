using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

public sealed class VendorLicenseAmendmentFingerprintTests
{
    private static CreateVendorLicenseAmendmentRequest Request(string reason = "commercial amendment") => new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"),
        Guid.Parse("22222222-2222-2222-2222-222222222222"),
        VendorLicenseAmendmentRules.KindV3Entitlements, null, null, null, 4, reason, "retry-key-0001",
        new VendorV3AmendmentEntitlements(5, null,
            [new VendorSubjectDraftInput("subject-0001", LicenseSubjectKinds.Individual, "individual",
                ["finance"], [new VendorModuleTermInput("finance", SupportUntilUtc: null, SupportUntilSpecified: true,
                    UpdatesUntilUtc: null, UpdatesUntilSpecified: true)], [])],
            [new VendorCompanyDraftInput("company-0001", "company", ["finance"], 3, [], "subject-0001")]));

    [Fact]
    public void FingerprintIsStableForEquivalentOperatorFormatting()
    {
        var baseline = Request();
        var formatted = Request("  commercial amendment  ") with
        {
            Entitlements = baseline.Entitlements! with
            {
                Subjects = [baseline.Entitlements.Subjects![0]! with { Descriptor = " individual " }],
                Companies = [baseline.Entitlements.Companies![0]! with { Descriptor = " company " }]
            }
        };
        Assert.Equal(VendorLicenseAmendmentFingerprint.Compute(baseline),
            VendorLicenseAmendmentFingerprint.Compute(formatted));
    }

    [Fact]
    public void FingerprintChangesForEveryCommercialInputAndIsIndependentOfRetryKey()
    {
        var baseline = Request();
        var hash = VendorLicenseAmendmentFingerprint.Compute(baseline);
        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.Equal(hash, VendorLicenseAmendmentFingerprint.Compute(baseline with { IdempotencyKey = "another-key" }));
        Assert.NotEqual(hash, VendorLicenseAmendmentFingerprint.Compute(baseline with { BaseSequence = 3 }));
        Assert.NotEqual(hash, VendorLicenseAmendmentFingerprint.Compute(Request("different commercial reason")));
        Assert.NotEqual(hash, VendorLicenseAmendmentFingerprint.Compute(baseline with
        {
            Entitlements = baseline.Entitlements! with { MaxCompanies = 4 }
        }));
        Assert.NotEqual(hash, VendorLicenseAmendmentFingerprint.Compute(baseline with
        {
            Entitlements = baseline.Entitlements! with
            {
                Companies = [baseline.Entitlements.Companies![0]! with { MaxUsers = 2 }]
            }
        }));
    }
}
