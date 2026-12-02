namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Pure rules for the Vendor customer setup wizard and customer summary (D-127,
/// docs/VENDOR_CUSTOMER_SETUP.md §3). Step completion and software status are derived only from
/// persisted evidence; nothing the client claims can mark a step complete.
/// </summary>
public static class VendorCustomerSetupRules
{
    public const int FirstStep = 1;
    public const int LastStep = 8;

    /// <summary>Critical steps; step 2 (contract) is optional.</summary>
    public static readonly IReadOnlySet<int> CriticalSteps = new HashSet<int> { 1, 3, 4, 5, 6, 7, 8 };

    public const string SoftwareReady = "Ready";
    public const string SoftwareInProgress = "InProgress";
    public const string SoftwareAwaitingActivation = "AwaitingActivation";
    public const string SoftwareActive = "Active";
    public const string SoftwareFailed = "Failed";

    public const string SupportNone = "None";
    public const string SupportActive = "Active";
    public const string SupportExpired = "Expired";

    public const string WarningSupportExpired = "support_expired";
    public const string WarningLicenseExpiringSoon = "license_expiring_soon";
    public const string WarningLicenseExpired = "license_expired";
    public const string WarningNoContract = "no_contract";
    public const string WarningProfileIncomplete = "profile_incomplete";

    public static readonly TimeSpan ExpiringSoonWindow = TimeSpan.FromDays(30);

    /// <summary>
    /// Evidence for one setup. Every "Linked" flag is true only when the linked row exists AND belongs
    /// to the setup's customer (and, for provisioning, to the linked installation).
    /// </summary>
    public sealed record SetupEvidence(
        bool CustomerExists,
        bool ContractLinked,
        bool ContractSkipped,
        bool LicenseLinked,
        string? LicenseStatus,
        int LicenseLastIssuedSequence,
        bool LicenseBoundToLinkedInstallation,
        bool InstallationLinked,
        bool ProvisioningLinked,
        DateTimeOffset? ProvisioningSignedAtUtc,
        ProvisioningOutcome? Provisioning);

    /// <summary>Persisted provisioning acknowledgement facts.</summary>
    public sealed record ProvisioningOutcome(
        string Status,
        DateTimeOffset? ConfirmedAtUtc,
        DateTimeOffset? AcknowledgedAtUtc,
        string? AcknowledgementSha256,
        string? AcknowledgementResult,
        string? FailureCode);

    public static bool IsValidStep(int step) => step is >= FirstStep and <= LastStep;

    /// <summary>
    /// Mirrors the "confirmed and applied" predicate of VendorProvisioningEndpoints (eligible parent
    /// query): Confirmed, ConfirmedAtUtc/AcknowledgedAtUtc/AcknowledgementSha256 present and result
    /// Applied or AlreadyApplied.
    /// </summary>
    public static bool IsSuccessfullyAcknowledged(ProvisioningOutcome? outcome) =>
        outcome is not null &&
        string.Equals(outcome.Status, "Confirmed", StringComparison.Ordinal) &&
        outcome.ConfirmedAtUtc is not null &&
        outcome.AcknowledgedAtUtc is not null &&
        outcome.AcknowledgementSha256 is not null &&
        outcome.AcknowledgementResult is "Applied" or "AlreadyApplied";

    public static bool IsFailedOutcome(ProvisioningOutcome outcome) =>
        string.Equals(outcome.Status, "Failed", StringComparison.Ordinal) ||
        string.Equals(outcome.AcknowledgementResult, "Rejected", StringComparison.Ordinal) ||
        outcome.FailureCode is not null;

    public static IReadOnlyList<int> ComputeVerifiedSteps(SetupEvidence evidence)
    {
        var steps = new List<int>(LastStep);
        if (evidence.CustomerExists) steps.Add(1);
        if (evidence.CustomerExists && (evidence.ContractLinked || evidence.ContractSkipped)) steps.Add(2);
        if (evidence.LicenseLinked) steps.Add(3);
        if (evidence.InstallationLinked) steps.Add(4);
        // The issued license must be the one bound to the wizard's installation; otherwise the
        // provisioning steps that follow could not deliver it to that installation.
        if (evidence.LicenseLinked && evidence.InstallationLinked && evidence.LicenseBoundToLinkedInstallation &&
            string.Equals(evidence.LicenseStatus, "Issued", StringComparison.Ordinal) &&
            evidence.LicenseLastIssuedSequence >= 1)
            steps.Add(5);
        if (evidence.InstallationLinked && evidence.ProvisioningLinked) steps.Add(6);
        if (evidence.InstallationLinked && evidence.ProvisioningLinked && evidence.ProvisioningSignedAtUtc is not null)
            steps.Add(7);
        if (evidence.InstallationLinked && evidence.ProvisioningLinked && IsSuccessfullyAcknowledged(evidence.Provisioning))
            steps.Add(8);
        return steps;
    }

    /// <summary>
    /// Moving to <paramref name="targetStep"/> requires every critical step before it to be verified
    /// (contract: <c>409 setup_step_not_satisfied</c>). Moving backward is always satisfiable.
    /// </summary>
    public static bool CanEnterStep(int targetStep, IReadOnlyCollection<int> verifiedSteps)
    {
        if (!IsValidStep(targetStep)) return false;
        for (var step = FirstStep; step < targetStep; step++)
        {
            if (CriticalSteps.Contains(step) && !verifiedSteps.Contains(step)) return false;
        }

        return true;
    }

    /// <summary>
    /// Completion requires every critical step to still be verified at completion time (e.g. a license that
    /// was revoked or is no longer Issued blocks completion even if an older acknowledgement exists).
    /// </summary>
    public static bool CanComplete(IReadOnlyCollection<int> verifiedSteps) => CriticalSteps.All(verifiedSteps.Contains);

    /// <summary>Customer-level facts for <c>softwareStatus</c>.</summary>
    public sealed record SoftwareFacts(
        bool HasOpenSetup,
        bool HasIssuedLicense,
        bool HasSuccessfulAcknowledgement,
        ProvisioningOutcome? LatestProvisioning);

    /// <summary>
    /// Precedence: Failed (latest customer response failed) → Active (any successful ACK) →
    /// InProgress (open setup) → AwaitingActivation (issued license, no successful ACK) → Ready.
    /// Customers with only draft licenses/installations and no open setup are reported Ready
    /// (nothing has been issued or activated yet).
    /// </summary>
    public static string ResolveSoftwareStatus(SoftwareFacts facts)
    {
        if (facts.LatestProvisioning is not null && IsFailedOutcome(facts.LatestProvisioning)) return SoftwareFailed;
        if (facts.HasSuccessfulAcknowledgement) return SoftwareActive;
        if (facts.HasOpenSetup) return SoftwareInProgress;
        if (facts.HasIssuedLicense) return SoftwareAwaitingActivation;
        return SoftwareReady;
    }

    /// <summary>
    /// Support status from <c>SupportUntilUtc</c> values read from the latest signed payload of each issued
    /// license (NULL when the payload has no such field or is unreadable). Active wins over Expired.
    /// </summary>
    public static string ResolveSupportStatus(IEnumerable<DateTimeOffset?> supportUntilValues, DateTimeOffset nowUtc)
    {
        var values = supportUntilValues.Where(value => value.HasValue).Select(value => value!.Value).ToArray();
        if (values.Length == 0) return SupportNone;
        return values.Any(value => value > nowUtc) ? SupportActive : SupportExpired;
    }

    /// <summary>Earliest future expiry of issued term licenses; NULL when none is in the future.</summary>
    public static DateTimeOffset? NearestLicenseExpiry(IEnumerable<DateTimeOffset> issuedTermExpiries, DateTimeOffset nowUtc)
    {
        DateTimeOffset? nearest = null;
        foreach (var value in issuedTermExpiries)
        {
            if (value <= nowUtc) continue;
            if (nearest is null || value < nearest) nearest = value;
        }

        return nearest;
    }

    public static IReadOnlyList<string> ResolveWarnings(
        string supportStatus,
        IReadOnlyCollection<DateTimeOffset> issuedTermExpiries,
        int contractCount,
        string profileCompleteness,
        DateTimeOffset nowUtc)
    {
        var warnings = new List<string>(5);
        if (supportStatus == SupportExpired) warnings.Add(WarningSupportExpired);
        if (issuedTermExpiries.Any(value => value > nowUtc && value - nowUtc <= ExpiringSoonWindow))
            warnings.Add(WarningLicenseExpiringSoon);
        if (issuedTermExpiries.Any(value => value <= nowUtc)) warnings.Add(WarningLicenseExpired);
        if (contractCount == 0) warnings.Add(WarningNoContract);
        if (profileCompleteness != VendorCustomerProfileRules.CompletenessComplete) warnings.Add(WarningProfileIncomplete);
        return warnings;
    }
}
