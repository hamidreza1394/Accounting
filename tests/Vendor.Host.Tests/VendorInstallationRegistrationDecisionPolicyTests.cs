using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

public sealed class VendorInstallationRegistrationDecisionPolicyTests
{
    private static readonly string KeyFingerprint = new('a', 64);
    private static readonly string HardwareDigest = new('b', 64);
    private static readonly string VendorReference = "registration-000000000001";

    private static VendorInstallationRegistrationDecisionPolicy.CurrentBaselineView CurrentBaseline() => new(
        KeyFingerprint, HardwareDigest, VendorReference);

    private static VendorInstallationRegistrationDecisionPolicy.RegistrationFacts Facts(
        VendorInstallationRegistrationDecisionPolicy.CurrentBaselineView? current = null,
        bool anotherAccepted = false,
        bool identicalPending = false,
        string? keyFingerprint = null,
        string? hardwareDigest = null,
        bool softwareChanged = false) => new(
        current, anotherAccepted, identicalPending,
        keyFingerprint ?? KeyFingerprint, hardwareDigest ?? HardwareDigest, softwareChanged);

    [Fact]
    public void FirstInstallationOfACustomerReference_IsAcceptedAtomically()
    {
        var outcome = VendorInstallationRegistrationDecisionPolicy.Decide(
            Facts(current: null, anotherAccepted: false));

        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, outcome.Decision);
        Assert.Null(outcome.ErrorCode);
        Assert.Equal(
            VendorInstallationRegistrationDecisionPolicy.RegistrationAction.CreateFirstAcceptedBaseline,
            outcome.Action);
        Assert.False(string.IsNullOrWhiteSpace(outcome.VendorInstallationReference));
    }

    [Fact]
    public void SecondInstallationOfTheSameCustomerReference_GoesToPendingReview()
    {
        var outcome = VendorInstallationRegistrationDecisionPolicy.Decide(
            Facts(current: null, anotherAccepted: true));

        Assert.Equal(InstallationRegistrationContract.DecisionPendingReview, outcome.Decision);
        Assert.Equal(VendorInstallationRegistrationDecisionPolicy.SecondServerPendingReview, outcome.ErrorCode);
        Assert.Equal(
            VendorInstallationRegistrationDecisionPolicy.RegistrationAction.RecordPendingReview,
            outcome.Action);
        Assert.Null(outcome.VendorInstallationReference);
    }

    [Fact]
    public void IdenticalSecondServerPendingReview_IsNotRecordedTwice()
    {
        var outcome = VendorInstallationRegistrationDecisionPolicy.Decide(
            Facts(current: null, anotherAccepted: true, identicalPending: true));

        Assert.Equal(InstallationRegistrationContract.DecisionPendingReview, outcome.Decision);
        Assert.Equal(
            VendorInstallationRegistrationDecisionPolicy.RegistrationAction.ReplayPendingReview,
            outcome.Action);
    }

    [Fact]
    public void ChangedKeyFingerprint_GoesToPendingReviewWithoutSupersedingTheBaseline()
    {
        var outcome = VendorInstallationRegistrationDecisionPolicy.Decide(
            Facts(current: CurrentBaseline(), keyFingerprint: new string('c', 64)));

        Assert.Equal(InstallationRegistrationContract.DecisionPendingReview, outcome.Decision);
        Assert.Equal(VendorInstallationRegistrationDecisionPolicy.KeyChangePendingReview, outcome.ErrorCode);
        Assert.Equal(
            VendorInstallationRegistrationDecisionPolicy.RegistrationAction.RecordPendingReview,
            outcome.Action);
        // The existing accepted baseline and its reference are never removed by the policy.
        Assert.Equal(VendorReference, outcome.VendorInstallationReference);
    }

    [Fact]
    public void ChangedHardwareIdentity_GoesToPendingReview()
    {
        var outcome = VendorInstallationRegistrationDecisionPolicy.Decide(
            Facts(current: CurrentBaseline(), hardwareDigest: new string('d', 64)));

        Assert.Equal(InstallationRegistrationContract.DecisionPendingReview, outcome.Decision);
        Assert.Equal(VendorInstallationRegistrationDecisionPolicy.HardwareChangePendingReview, outcome.ErrorCode);
        Assert.Equal(
            VendorInstallationRegistrationDecisionPolicy.RegistrationAction.RecordPendingReview,
            outcome.Action);
    }

    [Fact]
    public void IdenticalHardwareChangePendingReview_IsNotRecordedTwice()
    {
        var outcome = VendorInstallationRegistrationDecisionPolicy.Decide(
            Facts(current: CurrentBaseline(), hardwareDigest: new string('d', 64), identicalPending: true));

        Assert.Equal(
            VendorInstallationRegistrationDecisionPolicy.RegistrationAction.ReplayPendingReview,
            outcome.Action);
    }

    [Fact]
    public void SoftwareFactsOnlyChange_ProducesANewAcceptedBaselineVersion()
    {
        var outcome = VendorInstallationRegistrationDecisionPolicy.Decide(
            Facts(current: CurrentBaseline(), softwareChanged: true));

        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, outcome.Decision);
        Assert.Null(outcome.ErrorCode);
        Assert.Equal(
            VendorInstallationRegistrationDecisionPolicy.RegistrationAction.CreateSupersedingAcceptedBaseline,
            outcome.Action);
        Assert.Equal(VendorReference, outcome.VendorInstallationReference);
    }

    [Fact]
    public void UnchangedIdentityAndFacts_ReplayTheExistingDecision()
    {
        var outcome = VendorInstallationRegistrationDecisionPolicy.Decide(
            Facts(current: CurrentBaseline(), softwareChanged: false));

        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, outcome.Decision);
        Assert.Equal(
            VendorInstallationRegistrationDecisionPolicy.RegistrationAction.ReplayExistingDecision,
            outcome.Action);
        Assert.Equal(VendorReference, outcome.VendorInstallationReference);
    }

    [Fact]
    public void GeneratedVendorReference_IsOpaqueAndBounded()
    {
        var first = VendorInstallationRegistrationDecisionPolicy.GenerateVendorReference();
        var second = VendorInstallationRegistrationDecisionPolicy.GenerateVendorReference();

        Assert.StartsWith("registration-", first);
        Assert.True(first.Length <= 128);
        Assert.StartsWith("registration-", second);
        Assert.NotEqual(first, second);
    }
}
