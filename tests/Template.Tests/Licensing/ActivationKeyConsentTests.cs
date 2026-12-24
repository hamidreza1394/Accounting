using System.Security.Cryptography;
using Infrastructure.Licensing;
using Infrastructure.Licensing.KeyProtection;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// The activation keys follow the one central provider decision (the same selector the identity enrollment
/// uses), and a software key — selected automatically or configured — needs the operator's explicit consent.
/// </summary>
public sealed class ActivationKeyConsentTests
{
    private const string Tpm = WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName;
    private const string Software = WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName;

    private static readonly DpapiProbeReport DpapiUsable = new(true, null, null);
    private static readonly CngSoftwareKspProbeReport CngUsable = new(true, null, null);
    private static readonly ServiceAccountProtectionReport ServiceAccountUsable = new(true, true, null, null);

    private static KeyProtectionSelection Select(
        TpmAvailabilityState tpmState, bool virtualTpm = false, bool allowVirtualTpm = false,
        DpapiProbeReport? dpapi = null, CngSoftwareKspProbeReport? cng = null,
        ServiceAccountProtectionReport? serviceAccount = null) =>
        new KeyProtectionProviderSelector().Select(
            new Tpm2ProbeReport(tpmState, virtualTpm ? "SWTPM" : "INTC", "2.0", virtualTpm,
                tpmState == TpmAvailabilityState.Operational ? null : KeyProtectionReasonCodes.TpmAbsent, null),
            dpapi ?? DpapiUsable, cng ?? CngUsable, serviceAccount ?? ServiceAccountUsable,
            allowVirtualTpm, DateTimeOffset.UtcNow);

    private static (string? Provider, Exception? Error) Resolve(
        bool autoSelect, KeyProtectionSelection? selection, bool consented, string configured = Tpm)
    {
        string? provider = null;
        var error = Record.Exception(() =>
            provider = WindowsCngActivationKeyProvisioner.ResolveProvider(autoSelect, configured, selection, consented));
        return (provider, error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AUsableTpm_IsUsed_WithOrWithoutConsent(bool consented) =>
        Assert.Equal(Tpm, Resolve(true, Select(TpmAvailabilityState.Operational), consented).Provider);

    [Fact]
    public void AnUnusableTpm_WithoutConsent_SelectsNoSoftwareKey()
    {
        var (provider, error) = Resolve(true, Select(TpmAvailabilityState.Absent), consented: false);

        Assert.Null(provider);
        Assert.IsType<SoftwareKeyConsentRequiredException>(error);
    }

    [Fact]
    public void AnUnusableTpm_WithConsent_SelectsTheSoftwareKey() =>
        Assert.Equal(Software, Resolve(true, Select(TpmAvailabilityState.Absent), consented: true).Provider);

    /// <summary>
    /// The virtual-TPM policy of the enrollment applies to activation too: an operational vTPM is not used
    /// (the enrollment would look for a software key), so the decision is the software provider with consent.
    /// </summary>
    [Fact]
    public void AVirtualTpm_FollowsTheSelectorPolicy_NotTheConfiguredProvider()
    {
        var rejected = Select(TpmAvailabilityState.Operational, virtualTpm: true);
        Assert.Equal(KeyProtectionReasonCodes.TpmVirtualRejected, rejected.ReasonCode);

        Assert.IsType<SoftwareKeyConsentRequiredException>(Resolve(true, rejected, consented: false).Error);
        Assert.Equal(Software, Resolve(true, rejected, consented: true).Provider);
        Assert.Equal(Tpm, Resolve(true, Select(TpmAvailabilityState.Operational, virtualTpm: true, allowVirtualTpm: true), false).Provider);
    }

    [Fact]
    public void NothingUsable_FailsClosed_WithTheSelectorReason()
    {
        var unusable = Select(TpmAvailabilityState.Absent,
            dpapi: new DpapiProbeReport(false, KeyProtectionReasonCodes.DpapiUnavailable, null),
            serviceAccount: new ServiceAccountProtectionReport(false, false, KeyProtectionReasonCodes.AclInvalid, null));
        Assert.False(unusable.IsUsable);

        var (provider, error) = Resolve(true, unusable, consented: true);

        Assert.Null(provider);
        var exception = Assert.IsType<CryptographicException>(error);
        Assert.Equal(unusable.ReasonCode, exception.Message);
        Assert.IsType<CryptographicException>(Resolve(true, null, consented: true).Error);
    }

    [Fact]
    public void WithoutAutomaticSelection_TheConfiguredProviderStands_AndNoLadderIsConsulted()
    {
        Assert.Equal(Tpm, Resolve(false, null, consented: false).Provider);
        Assert.Equal(Tpm, Resolve(false, Select(TpmAvailabilityState.Absent), consented: true).Provider);
        Assert.IsType<SoftwareKeyConsentRequiredException>(Resolve(false, null, consented: false, configured: Software).Error);
        Assert.Equal(Software, Resolve(false, null, consented: true, configured: Software).Provider);
    }
}
