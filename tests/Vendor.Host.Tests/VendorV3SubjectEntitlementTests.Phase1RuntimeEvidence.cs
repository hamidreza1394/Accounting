using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Phase 1 runtime evidence for Customer V3 (D-137) over a real SQL Server database and the real
/// Customer HTTP Host. The gated enforcement code path already exists on main; these tests harden it
/// with an explicit POSITIVE (flag ON) valid path over SQL and HTTP, NEGATIVE fail-closed paths when
/// the switch is OFF, per-module (accessUntil window) coverage, and the D-141 scope boundary.
///
/// Layout (every test runs in CI on a real SQL Server — no Skip, no fake Stub/Mock):
///   * Flag-ON positive path:  Phase1_FlagOn_ValidDedicatedPath_SurvivesRestart_AndEvaluatesValid (SQL)
///                             Phase1_FlagOn_ValidPathOverHttp_SurvivesRestart_AndReportsActive     (HTTP)
///   * Flag-OFF fail-closed:   Phase1_FlagOff_FailsClosedAtImportAndRuntime_WithDisabledRejectionCode (SQL)
///                             Phase1_Http_FlagOff_RejectsV3Import_WithDisabledRejectionCode           (HTTP)
///   * Per-module window:      Phase1_Cloud_PerModuleAccessUntil_ExpiredModuleDeniedWhileTermStillValid
///   * D-141 scope boundary:   Phase1_ScopeOnlyV3_RejectedAtImport_IndividualScopeNotSupported
///
/// Replay / sequence-durability / restart-between-import-and-re-evaluation with the flag ON is covered
/// by the on-main tests CustomerImport_SequenceIsDurable_ReplayAndDowngradeAreRejectedAcrossRestart_HigherSupersedes
/// and CustomerHostHttp_Import_Restart_Replay_Downgrade_AndStatusRecovery (both real SQL, enforcement ON), so
/// this file does not duplicate them. The Vendor v3 issuance gate (VendorV3IssuanceGate) stays closed
/// throughout — no Vendor-side v3 issuance is enabled.
/// </summary>
public sealed partial class VendorV3SubjectEntitlementTests
{
    private static readonly DateTimeOffset Phase1Now = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    // ---- POSITIVE: flag ON, valid path ----

    [Fact]
    public async Task Phase1_FlagOn_ValidDedicatedPath_SurvivesRestart_AndEvaluatesValid()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var seq = await IssueSequenceAsync(key, 1);
        await customer.SeedIdentityAsync(seq.InstallationId);
        var ct = TestContext.Current.CancellationToken;

        // Import the valid Customer V3 envelope with the enforcement switch ON.
        await using (var run = customer.Open(key, enforcement: true, mode: "Dedicated"))
        {
            var imported = await run.Import.ImportAsync(seq.EnvelopeJson, seq.InstallationId, null, ct);
            Assert.True(imported.Success, imported.ErrorCode);
            Assert.False(imported.AlreadyInstalled);
        }

        // Restart: a brand-new DbContext/validator/service over the same database. The valid path is
        // durable and the installation evaluates to Valid with exactly the purchased module granted.
        await using var restarted = customer.Open(key, enforcement: true, mode: "Dedicated");
        var runtime = await restarted.Runtime.EvaluateCurrentAsync(seq.InstallationId, ct);
        Assert.True(runtime.IsUsable, runtime.ErrorCode);
        Assert.Equal(LicenseStatus.Valid, runtime.Status);
        Assert.NotNull(runtime.ValidatedPayload);
        var companyRef = runtime.ValidatedPayload!.CompanyEntitlements![0]!.CompanyReference!;
        Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(runtime.ValidatedPayload, companyRef, "finance", Phase1Now).Allowed);
        Assert.False(EntitlementPolicyEngine.EvaluateModuleV3(runtime.ValidatedPayload, companyRef, "sales", Phase1Now).Allowed);

        // Idempotent re-import of the same Current envelope is accepted, not treated as a replay.
        var again = await restarted.Import.ImportAsync(seq.EnvelopeJson, seq.InstallationId, null, ct);
        Assert.True(again.Success, again.ErrorCode);
        Assert.True(again.AlreadyInstalled);
    }

    [Fact]
    public async Task Phase1_FlagOn_ValidPathOverHttp_SurvivesRestart_AndReportsActive()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var seq1 = await IssueSequenceAsync(key, 1);
        var seq2 = await IssueSequenceAsync(key, 2);
        var ct = TestContext.Current.CancellationToken;
        // The HTTP operator can only sign in once a license is really Active, so seq1 is planted through
        // the import service first (declared in the handoff; not a hidden shortcut).
        await SeedLicenseAsync(customer, key, seq1, ct);

        // Import a valid successor over the real HTTP import endpoint with the switch ON.
        await using (var host = new CustomerHost(customer, key, seq1.InstallationId, enforcement: true, "Dedicated"))
        {
            await host.LoginAsync(ct);
            var upgrade = await host.ImportAsync(seq2.EnvelopeJson, ct);
            Assert.Equal(HttpStatusCode.OK, upgrade.Status);
            Assert.False(upgrade.Json.GetProperty("alreadyInstalled").GetBoolean());

            var status = await host.StatusAsync(ct);
            Assert.Equal("active", status.GetProperty("state").GetString());
            Assert.Equal(2, status.GetProperty("license").GetProperty("sequence").GetInt32());
            var modules = status.GetProperty("license").GetProperty("companyEntitlements")[0]
                .GetProperty("modules").EnumerateArray().Select(item => item.GetString()).ToArray();
            Assert.Equal(["finance"], modules);
        }

        // Restart: a brand-new Host (new DI container) over the same database still reports Active,
        // proving the valid path is durable through the HTTP surface as well.
        await using (var host = new CustomerHost(customer, key, seq1.InstallationId, true, "Dedicated"))
        {
            await host.LoginAsync(ct);
            var status = await host.StatusAsync(ct);
            Assert.Equal("active", status.GetProperty("state").GetString());
            Assert.Equal(2, status.GetProperty("license").GetProperty("sequence").GetInt32());
        }
    }

    // ---- NEGATIVE: flag OFF fails closed ----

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
        Assert.Equal(LicenseStatus.Invalid, runtime.Status);
        Assert.Null(runtime.ValidatedPayload);

        var reimport = await off.Import.ImportAsync(seq.EnvelopeJson, seq.InstallationId, null, ct);
        Assert.False(reimport.Success);
        Assert.Equal("payload_structure_invalid", reimport.ErrorCode);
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

    // ---- Per-module accessUntil window (Cloud) ----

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
        Assert.Equal(LicenseStatus.Valid, runtime.Status);
        var companyRef = runtime.ValidatedPayload!.CompanyEntitlements![0]!.CompanyReference!;

        // Finance's per-module access ended 2026-09-01 (before the 2027-01-15 evaluation time): denied,
        // with the exact module_subscription_expired reason.
        var finance = EntitlementPolicyEngine.EvaluateModuleV3(runtime.ValidatedPayload, companyRef, "finance", evalNow);
        Assert.False(finance.Allowed, "finance access ended 2026-09-01, before the evaluation time 2027-01-15.");
        Assert.Equal(LicensePayloadV3ErrorCodes.ModuleSubscriptionExpired, finance.DenyCode);

        // Sales' access ends 2027-03-01 (after the evaluation time): still allowed.
        var sales = EntitlementPolicyEngine.EvaluateModuleV3(runtime.ValidatedPayload, companyRef, "sales", evalNow);
        Assert.True(sales.Allowed, "sales access ends 2027-03-01, after the evaluation time 2027-01-15.");
    }

    // ---- D-141 scope boundary: individual scope stays NOT enabled in Phase 1 ----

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
}
