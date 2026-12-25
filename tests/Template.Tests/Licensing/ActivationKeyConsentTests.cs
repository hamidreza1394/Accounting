using System.Security.Cryptography;
using Infrastructure.Licensing;
using Infrastructure.Licensing.KeyProtection;
using Infrastructure.Provisioning;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// The activation keys follow the one central provider decision (the same selector the identity enrollment
/// uses). D-168: with automatic selection the decision itself is the auditable software-consent record, so a
/// TPM-less machine selects the software provider without a confirmation; a manually configured (non-automatic)
/// software provider still needs the explicit consent.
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
    public void AnUnusableTpm_WithoutConsent_SelectsTheSoftwareKeyAutomatically()
    {
        // D-168: the automatic fallback is the audited consent record — no confirmation is required.
        Assert.Equal(Software, Resolve(true, Select(TpmAvailabilityState.Absent), consented: false).Provider);
        Assert.Equal(Software, Resolve(true, Select(TpmAvailabilityState.Absent), consented: true).Provider);
    }

    /// <summary>
    /// The virtual-TPM policy of the enrollment applies to activation too: an operational vTPM is not used
    /// (the enrollment would look for a software key), so the decision is the audited software fallback (D-168).
    /// </summary>
    [Fact]
    public void AVirtualTpm_FollowsTheSelectorPolicy_NotTheConfiguredProvider()
    {
        var rejected = Select(TpmAvailabilityState.Operational, virtualTpm: true);
        Assert.Equal(KeyProtectionReasonCodes.TpmVirtualRejected, rejected.ReasonCode);

        Assert.Equal(Software, Resolve(true, rejected, consented: false).Provider);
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

    [Fact]
    public void TheAutomaticSoftwareAcknowledgement_FollowsTheSelectedProvider_WithoutAConsentFlag()
    {
        // D-168: the automatic selection decision is the recorded consent.
        Assert.Equal(Software,
            WindowsCngActivationKeyProvisioner.ResolveAcknowledgementProvider(true, Tpm, Software, false));
        Assert.Equal(Software,
            WindowsCngActivationKeyProvisioner.ResolveAcknowledgementProvider(true, Tpm, Software, true));
    }

    [Fact]
    public void TheManuallyConfiguredSoftwareAcknowledgement_StillNeedsTheExplicitConsent()
    {
        Assert.Throws<SoftwareKeyConsentRequiredException>(() =>
            WindowsCngActivationKeyProvisioner.ResolveAcknowledgementProvider(false, Software, Tpm, false));
        Assert.Equal(Software,
            WindowsCngActivationKeyProvisioner.ResolveAcknowledgementProvider(false, Software, Tpm, true));
    }

    [Fact]
    public void SelectingTheSoftwareProvider_IsNeverConsent()
    {
        Assert.Throws<SoftwareKeyConsentRequiredException>(
            () => AutoSelectingInstallationKeyMetadataProvider.RequireSoftwareConsent(Software, consented: false));
        AutoSelectingInstallationKeyMetadataProvider.RequireSoftwareConsent(Software, consented: true);
        AutoSelectingInstallationKeyMetadataProvider.RequireSoftwareConsent(Tpm, consented: false);
    }

    [Fact]
    public async Task AsynchronousSelection_SelectsTheAuditedSoftwareFallback_AndHonoursCancellation()
    {
        var provisioner = new WindowsCngActivationKeyProvisioner(
            Options.Create(new WindowsCngLicenseInstallationKeyOptions()),
            Options.Create(new WindowsCngCustomerAcknowledgementSigningOptions()),
            Options.Create(new KeyProtectionOptions { Enabled = true, AutoSelectProvider = true }),
            new KeyProtectionProviderSelector(), new NoTpmProber(),
            NullLogger<WindowsCngActivationKeyProvisioner>.Instance);
        var token = TestContext.Current.CancellationToken;

        // D-168: no usable TPM → the automatic software fallback is selected without any consent flag.
        Assert.Equal(Software, await provisioner.SelectProviderAsync("install-0001", false, token));
        Assert.Equal(Software, await provisioner.SelectProviderAsync("install-0001", true, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provisioner.SelectProviderAsync("install-0001", true, new CancellationToken(canceled: true)));
    }

    [Theory]
    [InlineData(Software, false, true)]
    [InlineData(Software, true, false)]
    [InlineData(Tpm, false, false)]
    public void TheKeyCommand_RefusesASoftwareKeyWithoutTheConsentFlag(string provider, bool consented, bool refused)
    {
        var error = new StringWriter();

        Assert.Equal(refused, WindowsCngLicenseInstallationKeyCommand.RefusesSoftwareProvider(provider, consented, error));

        if (refused)
            Assert.Contains("software_provider_explicit_consent_required", error.ToString());
        else
            Assert.Empty(error.ToString());
    }

    private sealed class NoTpmProber : IKeyProtectionRuntimeProber
    {
        public Tpm2ProbeReport ProbeTpm(string installationId) =>
            new(TpmAvailabilityState.Absent, null, null, false, KeyProtectionReasonCodes.TpmAbsent, null);
        public DpapiProbeReport ProbeDpapi(string installationId, string storageDirectory) => DpapiUsable;
        public CngSoftwareKspProbeReport ProbeCngSoftwareKsp(string installationId) => CngUsable;
        public ServiceAccountProtectionReport ProbeServiceAccount(string keyStorageDirectory) => ServiceAccountUsable;
    }

    [Theory]
    [InlineData(true, true, true, false)]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, true, true)]
    [InlineData(false, false, false, false)]
    public void StateAsksForConsent_OnlyForAConfiguredProviderThatWillBeUsed(
        bool autoSelect, bool softwareLicenseKey, bool softwareAcknowledgementKey, bool expected)
    {
        static string Provider(bool software) =>
            software ? WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName : "Microsoft Platform Crypto Provider";

        Assert.Equal(expected, WindowsCngActivationKeyProvisioner.ConfiguredSoftwareKeyNeedsConsent(
            autoSelect, Provider(softwareLicenseKey), Provider(softwareAcknowledgementKey)));
    }
}
