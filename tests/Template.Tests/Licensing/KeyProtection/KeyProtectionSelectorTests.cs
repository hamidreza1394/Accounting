using System;
using Infrastructure.Licensing;
using Infrastructure.Licensing.KeyProtection;
using Xunit;

namespace Template.Tests.Licensing.KeyProtection;

/// <summary>
/// The central selection ladder must be deterministic, reportable and fail-closed for every
/// required scenario (TPM healthy/disabled/inaccessible/incapable/absent, DPAPI failure,
/// CNG failure, invalid ACL, unprivileged service account and the virtual-TPM guard).
/// </summary>
public sealed class KeyProtectionSelectorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

    private static readonly Tpm2ProbeReport TpmOperational =
        new(TpmAvailabilityState.Operational, "MSFT", "1.6.4", false, null, null);

    private static readonly DpapiProbeReport DpapiUsable = new(true, null, null);
    private static readonly CngSoftwareKspProbeReport CngUsable = new(true, null, null);
    private static readonly ServiceAccountProtectionReport ServiceAccountUsable =
        new(true, true, null, null);

    private static Tpm2ProbeReport Tpm(TpmAvailabilityState state, bool isVirtual = false) =>
        new(state, isVirtual ? "IBM" : null, null, isVirtual,
            KeyProtectionProviderSelector.TpmReasonCode(
                new Tpm2ProbeReport(state, null, null, isVirtual, null, null), allowVirtualTpm: false),
            $"{state}:0x00000000");

    [Fact]
    public void HealthyTpm2_SelectsTheTpmMethod()
    {
        var selection = new KeyProtectionProviderSelector().Select(
            TpmOperational, DpapiUsable, CngUsable, ServiceAccountUsable,
            allowVirtualTpm: false, Now);

        Assert.True(selection.IsUsable);
        Assert.Equal(KeyProtectionMethod.Tpm2Cng, selection.Method);
        Assert.Equal(WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, selection.ProviderName);
        Assert.Equal(KeyProtectionReasonCodes.TpmOperational, selection.ReasonCode);
    }

    [Theory]
    [InlineData(TpmAvailabilityState.Absent, KeyProtectionReasonCodes.TpmAbsent)]
    [InlineData(TpmAvailabilityState.Disabled, KeyProtectionReasonCodes.TpmDisabled)]
    [InlineData(TpmAvailabilityState.NotReady, KeyProtectionReasonCodes.TpmNotReady)]
    [InlineData(TpmAvailabilityState.AccessDenied, KeyProtectionReasonCodes.TpmAccessDenied)]
    [InlineData(TpmAvailabilityState.Unsupported, KeyProtectionReasonCodes.TpmUnsupported)]
    [InlineData(TpmAvailabilityState.OperationalFailure, KeyProtectionReasonCodes.TpmOperationalFailure)]
    public void UnusableTpm_AutomaticallyFallsBackToDpapiCng_WithTheSpecificReason(
        TpmAvailabilityState state, string expectedReasonCode)
    {
        var selection = new KeyProtectionProviderSelector().Select(
            Tpm(state), DpapiUsable, CngUsable, ServiceAccountUsable,
            allowVirtualTpm: false, Now);

        Assert.True(selection.IsUsable);
        Assert.Equal(KeyProtectionMethod.DpapiCng, selection.Method);
        Assert.Equal(WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName, selection.ProviderName);
        Assert.Equal(expectedReasonCode, selection.ReasonCode);
    }

    [Fact]
    public void VirtualTpm_IsNeverSelectedAsAProductionMethod()
    {
        var selection = new KeyProtectionProviderSelector().Select(
            Tpm(TpmAvailabilityState.Operational, isVirtual: true),
            DpapiUsable, CngUsable, ServiceAccountUsable,
            allowVirtualTpm: false, Now);

        Assert.True(selection.IsUsable);
        Assert.Equal(KeyProtectionMethod.DpapiCng, selection.Method);
        Assert.Equal(KeyProtectionReasonCodes.TpmVirtualRejected, selection.ReasonCode);
    }

    [Fact]
    public void VirtualTpm_IsSelectableOnlyThroughTheExplicitTestEscape()
    {
        var selection = new KeyProtectionProviderSelector().Select(
            Tpm(TpmAvailabilityState.Operational, isVirtual: true),
            DpapiUsable, CngUsable, ServiceAccountUsable,
            allowVirtualTpm: true, Now);

        Assert.True(selection.IsUsable);
        Assert.Equal(KeyProtectionMethod.Tpm2Cng, selection.Method);
    }

    [Fact]
    public void DpapiFailure_FallsBackToAclServiceAccount()
    {
        var selection = new KeyProtectionProviderSelector().Select(
            Tpm(TpmAvailabilityState.Absent),
            new DpapiProbeReport(false, KeyProtectionReasonCodes.DpapiUnavailable, "CryptographicException:0x80070005"),
            CngUsable, ServiceAccountUsable,
            allowVirtualTpm: false, Now);

        Assert.True(selection.IsUsable);
        Assert.Equal(KeyProtectionMethod.AclServiceAccount, selection.Method);
        Assert.Equal(KeyProtectionReasonCodes.AclServiceAccountSelected, selection.ReasonCode);
    }

    [Fact]
    public void CngFailure_FallsBackToAclServiceAccount_WhenDpapiAlsoFails()
    {
        var selection = new KeyProtectionProviderSelector().Select(
            Tpm(TpmAvailabilityState.Absent),
            new DpapiProbeReport(false, KeyProtectionReasonCodes.DpapiUnavailable, "CryptographicException:0x80090005"),
            new CngSoftwareKspProbeReport(false, KeyProtectionReasonCodes.CngUnavailable, "CryptographicException:0x80090016"),
            ServiceAccountUsable,
            allowVirtualTpm: false, Now);

        Assert.True(selection.IsUsable);
        Assert.Equal(KeyProtectionMethod.AclServiceAccount, selection.Method);
        Assert.Equal(KeyProtectionReasonCodes.AclServiceAccountSelected, selection.ReasonCode);
    }

    [Fact]
    public void InvalidAcl_WithBrokenDpapi_FailsClosedWithADistinctCode()
    {
        var selection = new KeyProtectionProviderSelector().Select(
            Tpm(TpmAvailabilityState.Absent),
            new DpapiProbeReport(false, KeyProtectionReasonCodes.DpapiUnavailable, "CryptographicException:0x80090005"),
            CngUsable,
            new ServiceAccountProtectionReport(true, false, KeyProtectionReasonCodes.AclInvalid,
                "The key-storage directory is not usable by the service account."),
            allowVirtualTpm: false, Now);

        Assert.False(selection.IsUsable);
        Assert.Null(selection.Method);
        Assert.Equal(KeyProtectionReasonCodes.AclInvalid, selection.ReasonCode);
    }

    [Fact]
    public void ServiceAccountWithoutPrivileges_DoesNotBlockAWorkingDpapiSelection()
    {
        var selection = new KeyProtectionProviderSelector().Select(
            Tpm(TpmAvailabilityState.Absent),
            DpapiUsable, CngUsable,
            new ServiceAccountProtectionReport(false, true, null, null),
            allowVirtualTpm: false, Now);

        Assert.True(selection.IsUsable);
        Assert.Equal(KeyProtectionMethod.DpapiCng, selection.Method);
        Assert.False(selection.ServiceAccount.IsDedicatedServiceAccount);
    }

    [Fact]
    public void EverythingBroken_FailsClosedWithoutGuessingAProvider()
    {
        var selection = new KeyProtectionProviderSelector().Select(
            Tpm(TpmAvailabilityState.OperationalFailure),
            new DpapiProbeReport(false, KeyProtectionReasonCodes.DpapiUnavailable, "CryptographicException:0x80090005"),
            new CngSoftwareKspProbeReport(false, KeyProtectionReasonCodes.CngUnavailable, "CryptographicException:0x80090016"),
            new ServiceAccountProtectionReport(false, false, KeyProtectionReasonCodes.AclInvalid, null),
            allowVirtualTpm: false, Now);

        Assert.False(selection.IsUsable);
        Assert.Null(selection.Method);
        Assert.Null(selection.ProviderName);
        // The last line of defence reports its own failure; nothing is guessed as usable.
        Assert.Equal(KeyProtectionReasonCodes.AclInvalid, selection.ReasonCode);
    }

    [Fact]
    public void Selection_IsDeterministicAcrossServiceRestarts()
    {
        var first = new KeyProtectionProviderSelector().Select(
            Tpm(TpmAvailabilityState.Absent), DpapiUsable, CngUsable, ServiceAccountUsable,
            allowVirtualTpm: false, Now);
        var second = new KeyProtectionProviderSelector().Select(
            Tpm(TpmAvailabilityState.Absent), DpapiUsable, CngUsable, ServiceAccountUsable,
            allowVirtualTpm: false, Now);

        Assert.Equal(first, second);
        Assert.Equal(first.ToString(), second.ToString());
    }

    [Fact]
    public void SelectionReport_NeverCarriesKeyMaterialOrSecrets()
    {
        var selection = new KeyProtectionProviderSelector().Select(
            Tpm(TpmAvailabilityState.AccessDenied), DpapiUsable, CngUsable, ServiceAccountUsable,
            allowVirtualTpm: false, Now);

        var text = string.Join("|", selection.ToString(), selection.Tpm.ToString(),
            selection.Dpapi.ToString(), selection.Cng.ToString(), selection.ServiceAccount.ToString());
        Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("privatekey", text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("IBM", true)]
    [InlineData("swtpm", true)]
    [InlineData("LIBTPMS", true)]
    [InlineData("MSFT", false)]
    [InlineData("INTC", false)]
    [InlineData(null, false)]
    public void VirtualTpmManufacturerDetection_FollowsTheKnownVirtualList(
        string? manufacturer, bool expectedVirtual) =>
        Assert.Equal(expectedVirtual, KeyProtectionProviderSelector.IsKnownVirtualTpm(manufacturer));
}
