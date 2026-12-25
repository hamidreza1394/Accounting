using System;
using System.IO;
using Xunit;

namespace Template.Tests.Licensing.KeyProtection;

/// <summary>
/// Source-level guard: the automatic key-protection selection must be wired exactly where the
/// task requires it, must keep the runtime gate and license validation untouched, and must never
/// introduce destructive automatic key resets.
/// </summary>
public sealed class KeyProtectionSourceContractTests
{
    private static string RepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "Template.sln")))
        {
            current = current.Parent;
        }

        Assert.NotNull(current);
        return current!.FullName;
    }

    private static string Read(params string[] relativePath) =>
        File.ReadAllText(Path.Combine(new[] { RepositoryRoot() }.Union(relativePath).ToArray()));

    [Fact]
    public void Program_RegistersTheAutomaticSelection_AndTheDpapiRevocationAnchorFallback()
    {
        var program = Read("Server", "Program.cs");

        // The provider/probe/selector/diagnostics composition.
        Assert.Contains("AddKeyProtection(", program);
        Assert.Contains("AutoSelectingInstallationKeyMetadataProvider", program);
        Assert.Contains("DpapiProtectedRollbackAnchor.TryCreate", program);

        // The opt-out keeps the pre-existing fail-closed unavailable anchor.
        Assert.Contains("UnavailableOfflineRevocationRollbackAnchor", program);

        // The mandatory runtime gate and the revocation-aware validator are unchanged.
        Assert.Contains("AddLicenseRuntimeGate(", program);
        Assert.Contains("RevocationAwareLicenseEnvelopeValidator(", program);
    }

    [Fact]
    public void TheInstallationKeyCeremony_TriesTheTpmFirst_AndFallsBackToTheAuditedSoftwareProvider()
    {
        var command = Read("Server", "Infrastructure", "Licensing", "WindowsCngLicenseInstallationKeyCommand.cs");

        Assert.Contains("KeyProtectionOptions.SectionName", command);
        Assert.Contains("Tpm2FailureClassification.ClassifyFailure", command);
        Assert.Contains("KeyProtectionReasonCodes.TpmOperational", command);
        Assert.Contains("selectionReason", command);
        // The explicit consent flag stays available for the legacy explicit-provider path (D-166 §software).
        Assert.Contains("--confirm-software-provider-risk", command);
        Assert.Contains("RefusesSoftwareProvider", command);
        // D-168: an unusable TPM falls back to the software provider automatically, and the automatic
        // decision is recorded (reason code + output metadata + enrollment row) — never a silent reset.
        Assert.Contains("(D-168)", command);
        Assert.Contains(
            "creationOptions.ProviderName == WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName &&",
            command);
        var singleSpaced = System.Text.RegularExpressions.Regex.Replace(command, @"\s+", " ");
        Assert.Contains(
            "confirmSoftwareProviderRisk: creationOptions.ProviderName == " +
            "WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName && (explicitSoftwareConsent || tpmFirst));",
            singleSpaced);
    }

    [Fact]
    public void TheProofVerifier_FollowsTheEnrolledIdentityProvider_ForControlledMigration()
    {
        var verifier = Read("Server", "Infrastructure", "Licensing",
            "WindowsCngLicenseInstallationIdentityProofVerifier.cs");

        Assert.Contains("DeriveEffectiveOptions", verifier);
        Assert.Contains("authoritative", verifier, StringComparison.OrdinalIgnoreCase);
        // Proof of possession and the OS marker check are unchanged.
        Assert.Contains("GetOsInstallationMarkerDigest", verifier);
        Assert.Contains("SignChallenge", verifier);
    }

    [Fact]
    public void TheDpapiAnchor_NeverPerformsADestructiveAutomaticReset()
    {
        var anchor = Read("Server", "Infrastructure", "Licensing", "KeyProtection",
            "DpapiProtectedRollbackAnchor.cs");

        Assert.Contains("OfflineRevocationRollbackAnchorUnavailableException", anchor);
        Assert.Contains("never reset or recreate silently", anchor);
        foreach (var forbidden in new[] { "DELETE FROM", "DROP TABLE", "File.Delete(FullPath", "key.Delete()" })
        {
            Assert.DoesNotContain(forbidden, anchor, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheSelector_KeepsTheVirtualTpmGuard_AndTheExplicitLadder()
    {
        var selector = Read("Server", "Infrastructure", "Licensing", "KeyProtection",
            "KeyProtectionProviderSelector.cs");

        Assert.Contains("KnownVirtualTpmManufacturers", selector);
        Assert.Contains("KeyProtectionReasonCodes.TpmVirtualRejected", selector);
        Assert.Contains("Tpm2Cng", selector);
        Assert.Contains("DpapiCng", selector);
        Assert.Contains("AclServiceAccount", selector);
        Assert.Contains("KeyProtectionReasonCodes.AclInvalid", selector);
        Assert.Contains("KeyProtectionReasonCodes.CngUnavailable", selector);
    }

    [Fact]
    public void TheServiceAccountProbe_CanonicalizesAndConstrainsTheStorageDirectory()
    {
        var prober = Read("Server", "Infrastructure", "Licensing", "KeyProtection",
            "KeyProtectionProviders.cs");

        // A configured directory is accepted only as an absolute, traversal-free path and is
        // canonicalized before it reaches filesystem APIs. The generated leaf is independently
        // reduced to a filename before Path.Combine.
        Assert.Contains("Path.IsPathFullyQualified(keyStorageDirectory)", prober);
        Assert.Contains("segment is \".\" or \"..\"", prober);
        Assert.Contains("Path.GetFullPath(keyStorageDirectory)", prober);
        Assert.Contains("Path.GetFileName(\"probe-\"", prober);
        Assert.Contains("Path.Combine(safeStorageDirectory, probeFileName)", prober);
    }

    [Fact]
    public void TheProbe_PracticallyCreatesSignsAndDeletesATpmKey()
    {
        var probe = Read("Server", "Infrastructure", "Licensing", "KeyProtection",
            "Tpm2CapabilityProbe.cs");

        // The usability proof is a real key lifecycle, not just device presence.
        Assert.Contains("CngKey.Create(", probe);
        Assert.Contains("SignData", probe);
        Assert.Contains("VerifyData", probe);
        Assert.Contains("key?.Delete()", probe);
        // Presence and access states stay strictly separated.
        Assert.Contains("TpmDriverServicePresent", probe);
        Assert.Contains("TpmAvailabilityState.AccessDenied", probe);
        Assert.Contains("TpmAvailabilityState.Absent", probe);
    }

    [Fact]
    public void Configuration_ShipsTheKeyProtectionDefaults_WithTheVirtualTpmGuard()
    {
        var appSettings = Read("Server", "appsettings.json");

        Assert.Contains("\"KeyProtection\"", appSettings);
        Assert.Contains("\"AutoSelectProvider\": true", appSettings);
        Assert.Contains("\"AllowVirtualTpm\": false", appSettings);
        Assert.Contains("\"AllowAutomaticRevocationAnchorFallback\": true", appSettings);
    }

    [Fact]
    public void TheWindowsRuntimeTests_AreNotSilentlySkipped_TheyRunInADedicatedWindowsJob()
    {
        var runtimeTests = Read("tests", "Template.Tests", "Licensing", "KeyProtection",
            "KeyProtectionWindowsRuntimeTests.cs");
        var workflow = Read(".github", "workflows", "customer-key-protection-windows.yml");

        // The Windows-only facts exist and are guarded with an explicit, visible skip.
        Assert.Contains("Assert.SkipUnless(OperatingSystem.IsWindows()", runtimeTests);
        // The dedicated Windows CI job really runs them (and fails on any failure).
        Assert.Contains("--filter-class \"Template.Tests.Licensing.KeyProtection.*\"", workflow);
        Assert.Contains("windows-latest", workflow);
        Assert.DoesNotContain("continue-on-error: true", workflow, StringComparison.Ordinal);
    }
}
