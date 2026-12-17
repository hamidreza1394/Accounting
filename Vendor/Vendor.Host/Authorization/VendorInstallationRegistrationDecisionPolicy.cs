using Faranou.Licensing.Contracts;
using Faranou.Vendor.Persistence.Domain;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Pure, deterministic decision policy of the Vendor installation registration (PR #991 contract
/// implementation). Every outcome is decided from facts only; nothing here reads configuration or
/// the clock. Rules:
/// <list type="bullet">
/// <item>The first installation of a customer reference is registered atomically as Accepted.</item>
/// <item>A second, different installation under the same customer reference goes to PendingReview
/// (authorized operator review); it never mutates or removes the first server's baseline.</item>
/// <item>An already-accepted installation re-submitting the same key fingerprint, hardware digest
/// and software profile replays its existing decision (idempotent; no new baseline version).</item>
/// <item>Software facts only (OS, SQL Server, .NET, product version) produce a new Accepted
/// baseline version — the history stays comparable and nothing is downgraded.</item>
/// <item>A changed key fingerprint or hardware identity goes to PendingReview and never supersedes
/// the current accepted baseline; a RAM change or a Windows patch is therefore never a hard lock.</item>
/// <item>An identical pending review already recorded for the same identity is not recorded twice.</item>
/// </list>
/// </summary>
public static class VendorInstallationRegistrationDecisionPolicy
{
    public const string DecisionAccepted = InstallationRegistrationContract.DecisionAccepted;
    public const string DecisionPendingReview = InstallationRegistrationContract.DecisionPendingReview;

    public const string SecondServerPendingReview = "installation_registration_second_server_pending_review";
    public const string KeyChangePendingReview = "installation_registration_key_change_pending_review";
    public const string HardwareChangePendingReview = "installation_registration_hardware_change_pending_review";

    /// <summary>The authoritative view of the installation's current accepted baseline, if any.</summary>
    public sealed record CurrentBaselineView(
        string PublicKeyFingerprintSha256,
        string HardwareProfileSha256,
        string? VendorInstallationReference);

    /// <summary>The stable outcome of one registration exchange.</summary>
    public sealed record DecisionOutcome(
        string Decision,
        string? ErrorCode,
        RegistrationAction Action,
        string? VendorInstallationReference);

    /// <summary>The persistence action the service must perform for the decided outcome.</summary>
    public enum RegistrationAction
    {
        /// <summary>Insert the first accepted baseline (atomic first server).</summary>
        CreateFirstAcceptedBaseline,

        /// <summary>Supersede the current baseline with a new accepted version (software facts update).</summary>
        CreateSupersedingAcceptedBaseline,

        /// <summary>Record a pending-review row; the current accepted baseline stays untouched.</summary>
        RecordPendingReview,

        /// <summary>Answer with the pending-review decision again without recording a duplicate row.</summary>
        ReplayPendingReview,

        /// <summary>Re-issue the existing accepted decision without any baseline change.</summary>
        ReplayExistingDecision,
    }

    /// <summary>All facts the policy is allowed to look at.</summary>
    public sealed record RegistrationFacts(
        CurrentBaselineView? CurrentBaseline,
        bool AnotherAcceptedInstallationExistsForCustomer,
        bool IdenticalPendingReviewExists,
        string RequestedKeyFingerprintSha256,
        string RequestedHardwareProfileSha256,
        bool SoftwareProfileChanged);

    public static DecisionOutcome Decide(RegistrationFacts facts)
    {
        var current = facts.CurrentBaseline;
        if (current is null)
        {
            if (facts.AnotherAcceptedInstallationExistsForCustomer)
                return PendingReviewOutcome(
                    SecondServerPendingReview, facts.IdenticalPendingReviewExists, null);
            return new DecisionOutcome(
                DecisionAccepted, null,
                RegistrationAction.CreateFirstAcceptedBaseline, GenerateVendorReference());
        }

        if (!string.Equals(current.PublicKeyFingerprintSha256, facts.RequestedKeyFingerprintSha256, StringComparison.Ordinal))
            return PendingReviewOutcome(
                KeyChangePendingReview, facts.IdenticalPendingReviewExists, current.VendorInstallationReference);

        if (!string.Equals(current.HardwareProfileSha256, facts.RequestedHardwareProfileSha256, StringComparison.Ordinal))
            return PendingReviewOutcome(
                HardwareChangePendingReview, facts.IdenticalPendingReviewExists, current.VendorInstallationReference);

        if (facts.SoftwareProfileChanged)
            return new DecisionOutcome(
                DecisionAccepted, null,
                RegistrationAction.CreateSupersedingAcceptedBaseline, current.VendorInstallationReference);

        return new DecisionOutcome(
            DecisionAccepted, null,
            RegistrationAction.ReplayExistingDecision, current.VendorInstallationReference);
    }

    private static DecisionOutcome PendingReviewOutcome(
        string errorCode, bool identicalPendingReviewExists, string? vendorReference) =>
        new(
            DecisionPendingReview,
            errorCode,
            identicalPendingReviewExists ? RegistrationAction.ReplayPendingReview : RegistrationAction.RecordPendingReview,
            vendorReference);

    /// <summary>Opaque, non-reversible vendor reference for an accepted installation. It carries no
    /// customer or installation data and is bounded to the contract's 128-character limit.</summary>
    public static string GenerateVendorReference() =>
        "registration-" + Guid.NewGuid().ToString("N");
}
