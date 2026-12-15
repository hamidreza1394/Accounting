using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Phase 1 runtime evidence for Customer V3 (D-137) over a real SQL Server database.
/// The gated enforcement code path already exists on main; these tests harden it with negative
/// (fail-closed when the switch is OFF) and per-module (accessUntil window) coverage. The Vendor
/// v3 issuance gate (VendorV3IssuanceGate) stays closed throughout — no Vendor-side v3 issuance.
/// </summary>
public sealed partial class VendorV3SubjectEntitlementTests
{
    [Fact]
    public async Task Phase1_FlagOff_FailsClosedAtImportAndRuntime_WithDisabledRejectionCode()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var seq = await IssueSequenceAsync(key, 1);
        await customer.SeedIdentityAsync(seq.InstallationId);
        var ct = TestContext.Current.CancellationToken;

        // A v3 envelope is imported and stays usable while the enforcement switch is ON...
        await using (var on = customer.Open(key, enforcement: true, mode: "Dedicated"))
        {
            var imported = await on.Import.ImportAsync(seq.EnvelopeJson, seq.InstallationId, null, ct);
            Assert.True(imported.Success, imported.ErrorCode);
        }

        // ...but flipping the switch OFF fails closed with the single disabled code at BOTH layers:
        // the already-installed v3 becomes unusable at runtime, and a re-import is refused.
        await using var off = customer.Open(key, enforcement: false, mode: "Dedicated");
        var runtime = await off.Runtime.EvaluateCurrentAsync(seq.InstallationId, ct);
        Assert.False(runtime.IsUsable);
        Assert.Equal("payload_structure_invalid", runtime.ErrorCode);
        Assert.Null(runtime.ValidatedPayload);

        var reimport = await off.Import.ImportAsync(seq.EnvelopeJson, seq.InstallationId, null, ct);
        Assert.False(reimport.Success);
        Assert.Equal("payload_structure_invalid", reimport.ErrorCode);
    }

    [Fact]
    public async Task Phase1_Cloud_PerModuleAccessUntil_ExpiredModuleDeniedWhileTermStillValid()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var financeEnd = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
        var salesEnd = new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);
        var contractEnd = new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var cloud = await IssueCloudAsync(financeEnd, salesEnd, contractEnd);
        var cloudJson = JsonSerializer.Serialize(Resign(cloud.Payload, key), JsonSerializerOptions.Web);
        cloud.Key.Dispose();
        await customer.SeedIdentityAsync(cloud.InstallationId);

        // Import while every module access window is still open; evaluate later, after finance has lapsed
        // but the contract term is still Valid, to prove the per-module accessUntil window is enforced
        // independently of the overall license term.
        var importNow = new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero);
        var evalNow = new DateTimeOffset(2027, 1, 15, 0, 0, 0, TimeSpan.Zero);
        var ct = TestContext.Current.CancellationToken;

        await using (var importRun = customer.Open(key, enforcement: true, mode: "Cloud", importNow))
        {
            var imported = await importRun.Import.ImportAsync(cloudJson, cloud.InstallationId, null, ct);
            Assert.True(imported.Success, imported.ErrorCode);
        }

        await using var evalRun = customer.Open(key, enforcement: true, mode: "Cloud", evalNow);
        var runtime = await evalRun.Runtime.EvaluateCurrentAsync(cloud.InstallationId, ct);
        Assert.True(runtime.IsUsable, runtime.ErrorCode);
        var companyRef = runtime.ValidatedPayload!.CompanyEntitlements![0]!.CompanyReference!;
        Assert.False(
            EntitlementPolicyEngine.EvaluateModuleV3(runtime.ValidatedPayload, companyRef, "finance", evalNow).Allowed,
            "finance access ended 2026-09-01, before the evaluation time 2027-01-15.");
        Assert.True(
            EntitlementPolicyEngine.EvaluateModuleV3(runtime.ValidatedPayload, companyRef, "sales", evalNow).Allowed,
            "sales access ends 2027-03-01, after the evaluation time 2027-01-15.");
    }

    [Fact]
    public async Task Phase1_ScopeOnlyV3_RejectedAtImport_IndividualScopeNotSupported()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var installationId = Guid.NewGuid().ToString("D");
        await customer.SeedIdentityAsync(installationId);
        var ct = TestContext.Current.CancellationToken;

        // A v3 envelope with a single INDIVIDUAL subject and no Company allocation: the D-141 scope-only
        // shape. The Customer AccountingScope runtime does not exist yet, so it must be rejected at import
        // (rather than turning the installation Active with no usable scope). This mirrors the proven
        // envelope-validator contract (ValidatePayloadV3 accepts it; the temporary guard rejects it).
        var individualOnly = new LicensePayload(
            3, "lic-phase1-scope", installationId, "faranou-accounting", LicensePayload.KindPerpetual,
            ValidFrom, ValidFrom, null, 0, 1, new LicenseLimits(3, Array.Empty<string>()))
        {
            DeploymentModel = LicenseDeploymentModels.Dedicated,
            Subjects = new LicenseSubjectEntitlement?[]
            {
                new(
                    "subject-individual-1",
                    LicenseSubjectKinds.Individual,
                    ["finance"],
                    [new LicenseModuleTerm("finance") { SupportUntil = LicenseOptionalDate.Null, UpdatesUntil = LicenseOptionalDate.Null }],
                    Array.Empty<LicenseFeatureEntitlement?>())
            },
            CompanyEntitlements = Array.Empty<CompanyLicenseEntitlement?>()
        };
        var json = JsonSerializer.Serialize(Resign(individualOnly, key), JsonSerializerOptions.Web);

        await using var run = customer.Open(key, enforcement: true, mode: "Dedicated");
        var imported = await run.Import.ImportAsync(json, installationId, null, ct);
        Assert.False(imported.Success);
        Assert.Equal("individual_scope_not_supported", imported.ErrorCode);

        // And no license was planted: the runtime still sees nothing.
        var runtime = await run.Runtime.EvaluateCurrentAsync(installationId, ct);
        Assert.False(runtime.IsUsable);
        Assert.Equal("license_missing", runtime.ErrorCode);
        Assert.Null(runtime.ValidatedPayload);
    }

    [Fact]
    public async Task Phase1_Http_FlagOff_RejectsV3Import_WithDisabledRejectionCode()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var seq = await IssueSequenceAsync(key, 1);
        await customer.SeedIdentityAsync(seq.InstallationId);
        var ct = TestContext.Current.CancellationToken;

        // Real Customer Host, real SQL database, switch OFF: a v3 envelope POST is refused with the
        // disabled code, exactly as the defence-in-depth design requires.
        await using var host = new CustomerHost(customer, key, seq.InstallationId, enforcement: false, mode: "Dedicated");
        await host.LoginAsync(ct);
        var result = await host.ImportAsync(seq.EnvelopeJson, ct);
        Assert.NotEqual(HttpStatusCode.OK, result.Status);
        Assert.Contains("payload_structure_invalid", result.Body);
    }
}
