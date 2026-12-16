using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Regression contract for issue #988: runtime Trade authorization and provisioning must use
/// identical entitlement semantics. Both layers decide entitlement with the same pure
/// <see cref="EntitlementPolicyEngine"/> over the signed payload, keyed by the purchasing
/// CompanyReference; the only documented difference is that a provisioning *package* additionally
/// requires an activation-ready subsystem code (Trade/payroll are licensable per company but are
/// activated by company-module activation, never by an installation package). The package path
/// must therefore narrow activation, never reinterpret entitlement: a Trade-only company is
/// reported as having no provisionable subsystem, never as "not entitled".
/// </summary>
public sealed class TradeEntitlementProvisioningParityTests
{
    private const string Trade = LicenseSubsystemCodes.TradeImport;
    private const string RefA = "company-ref-0001";
    private const string RefB = "company-ref-0002";
    private const string RefC = "company-ref-0003";
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly string[] ProvisioningReady =
    [
        LicenseSubsystemCodes.Finance, LicenseSubsystemCodes.Sales,
        LicenseSubsystemCodes.Inventory, LicenseSubsystemCodes.Treasury
    ];

    private static CompanyLicenseEntitlement Entry(string reference, params string[] modules) =>
        new(reference, Array.AsReadOnly(modules), 5, Array.Empty<LicenseFeatureEntitlement?>());

    private static LicensePayload V2Payload(params CompanyLicenseEntitlement[] companies) =>
        new(LicensePayload.CurrentFormatVersion, Guid.NewGuid().ToString("D"),
            Guid.NewGuid().ToString("D"), "FARANOU", LicensePayload.KindPerpetual,
            DateTimeOffset.UtcNow, null, null, 30, 1,
            new LicenseLimits(10, Array.Empty<string>()))
        {
            CompanyEntitlements = companies
        };

    private static LicenseModuleTerm DedicatedTerm(string code) =>
        new(code) { SupportUntil = LicenseOptionalDate.Null, UpdatesUntil = LicenseOptionalDate.Null };

    private static LicensePayload V3Payload() =>
        new(3, Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"), "FARANOU",
            LicensePayload.KindPerpetual, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, 0, 1,
            new LicenseLimits(10, Array.Empty<string>()))
        {
            DeploymentModel = LicenseDeploymentModels.Dedicated,
            Subjects = new LicenseSubjectEntitlement?[]
            {
                new("subject-0001", LicenseSubjectKinds.Legal,
                    [Trade, LicenseSubsystemCodes.Finance],
                    [DedicatedTerm(Trade), DedicatedTerm(LicenseSubsystemCodes.Finance)],
                    Array.Empty<LicenseFeatureEntitlement?>())
            },
            CompanyEntitlements = new CompanyLicenseEntitlement?[]
            {
                new(RefA, [Trade, LicenseSubsystemCodes.Finance], 5, []) { SubjectReference = "subject-0001" },
                new(RefB, [LicenseSubsystemCodes.Finance], 5, []) { SubjectReference = "subject-0001" }
            }
        };

    [Fact]
    public void V2_TradeEntitlementDecisions_AreIdenticalBetweenRuntimeAndProvisioning()
    {
        var payload = V2Payload(
            Entry(RefA, Trade, LicenseSubsystemCodes.Finance),
            Entry(RefB, LicenseSubsystemCodes.Finance),
            Entry(RefC, Trade));

        // Runtime semantics (what CompanyModuleActivationService evaluates per company):
        Assert.True(EntitlementPolicyEngine.EvaluateModule(payload, RefA, Trade).Allowed);
        Assert.True(EntitlementPolicyEngine.EvaluateModule(payload, RefB, LicenseSubsystemCodes.Finance).Allowed);
        Assert.False(EntitlementPolicyEngine.EvaluateModule(payload, RefB, Trade).Allowed);
        Assert.True(EntitlementPolicyEngine.EvaluateModule(payload, RefC, Trade).Allowed);
        Assert.False(EntitlementPolicyEngine.EvaluateModule(payload, RefC, LicenseSubsystemCodes.Finance).Allowed);

        // Provisioning semantics: every provisioning-ready decision equals the runtime engine decision.
        foreach (var reference in new[] { RefA, RefB })
        {
            var selection = VendorProvisioningCompanyReferenceRules.Select(payload, reference, null);
            Assert.True(selection.Succeeded, selection.ErrorCode);
            foreach (var code in ProvisioningReady)
            {
                Assert.Equal(
                    EntitlementPolicyEngine.EvaluateModule(payload, reference, code).Allowed,
                    selection.Entitlements!.Contains(code));
            }
        }

        // Trade itself is decided by the same engine; the package path is an activation filter only.
        Assert.Contains(LicenseSubsystemCodes.Finance, VendorProvisioningCompanyReferenceRules
            .Select(payload, RefA, null).Entitlements!);
    }

    [Fact]
    public void V2_TradeOnlyCompany_IsNeverMisreportedAsNotEntitledByProvisioning()
    {
        var payload = V2Payload(Entry(RefC, Trade));

        // Runtime grants Trade to the purchasing company…
        Assert.True(EntitlementPolicyEngine.EvaluateModule(payload, RefC, Trade).Allowed);

        // …while the provisioning package path reports the activation gap, not an entitlement denial.
        var selection = VendorProvisioningCompanyReferenceRules.Select(payload, RefC, null);
        Assert.False(selection.Succeeded);
        Assert.Equal("provisioning_license_has_no_subsystems", selection.ErrorCode);
        Assert.NotEqual("provisioning_company_reference_not_entitled", selection.ErrorCode);
    }

    [Fact]
    public void V2_TradeNeverLeaksAcrossCompanies_InRuntimeOrProvisioning()
    {
        var payload = V2Payload(Entry(RefA, Trade, LicenseSubsystemCodes.Finance), Entry(RefB, LicenseSubsystemCodes.Finance));

        // Both layers deny Trade for the sibling company on the same signed payload: the
        // provisioning selection exposes exactly the engine-entitled, activation-ready modules.
        Assert.False(EntitlementPolicyEngine.EvaluateModule(payload, RefB, Trade).Allowed);
        var selection = VendorProvisioningCompanyReferenceRules.Select(payload, RefB, null);
        Assert.True(selection.Succeeded, selection.ErrorCode);
        Assert.Equal(new[] { LicenseSubsystemCodes.Finance }, selection.Entitlements);
        Assert.DoesNotContain(Trade, selection.Entitlements!);
    }

    [Fact]
    public void V3_TradeEntitlementDecisions_AreIdenticalBetweenRuntimeAndProvisioning()
    {
        var payload = V3Payload();

        // Runtime: purchased on the Subject, granted only by explicit company allocation.
        Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(payload, RefA, Trade, Now).Allowed);
        Assert.False(EntitlementPolicyEngine.EvaluateModuleV3(payload, RefB, Trade, Now).Allowed);

        var selectionA = VendorProvisioningCompanyReferenceRules.Select(payload, RefA, null);
        Assert.True(selectionA.Succeeded, selectionA.ErrorCode);
        foreach (var code in ProvisioningReady)
        {
            Assert.Equal(
                EntitlementPolicyEngine.EvaluateModuleV3(payload, RefA, code, Now).Allowed,
                selectionA.Entitlements!.Contains(code));
        }

        var selectionB = VendorProvisioningCompanyReferenceRules.Select(payload, RefB, null);
        Assert.True(selectionB.Succeeded, selectionB.ErrorCode);
        Assert.Equal(new[] { LicenseSubsystemCodes.Finance }, selectionB.Entitlements);
    }
}
