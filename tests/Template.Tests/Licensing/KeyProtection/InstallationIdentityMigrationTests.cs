using System;
using Infrastructure.Licensing;
using Xunit;

namespace Template.Tests.Licensing.KeyProtection;

/// <summary>
/// Controlled migration: the installation identity proof follows the enrolled identity row's
/// provider (TPM → software and software → TPM), while unknown provider names never become
/// acceptable. Proof of possession itself is unchanged.
/// </summary>
public sealed class InstallationIdentityMigrationTests
{
    private static Domain.InstallationIdentity Row(string providerName, string assurance) => new()
    {
        InstallationId = "install-migration",
        ProviderName = providerName,
        AssuranceLevel = assurance,
        KeyVersion = 1,
    };

    [Fact]
    public void EnrolledTpmIdentity_KeepsTheTpmProvider_AfterTheKeyBecameSoftwareIneligible()
    {
        var configured = new WindowsCngLicenseInstallationKeyOptions
        {
            ProviderName = WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
            KeyVersion = 1,
            MachineKey = true,
        };

        var effective = WindowsCngLicenseInstallationIdentityProofVerifier.DeriveEffectiveOptions(
            Row(WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                Domain.InstallationIdentity.AssuranceHardwareTpm),
            configured);

        Assert.Equal(WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, effective.ProviderName);
        Assert.Equal(1, effective.KeyVersion);
        Assert.True(effective.MachineKey);
    }

    [Fact]
    public void EnrolledSoftwareIdentity_IsAcceptedWhileTheConfigurationStillSaysTpm()
    {
        // Migration TPM → software: the enrolled row is authoritative; the configured default
        // provider must not reject an already-enrolled software identity.
        var configured = new WindowsCngLicenseInstallationKeyOptions
        {
            ProviderName = WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
            KeyVersion = 1,
            MachineKey = true,
        };

        var effective = WindowsCngLicenseInstallationIdentityProofVerifier.DeriveEffectiveOptions(
            Row(WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
                Domain.InstallationIdentity.AssuranceSoftwareProtected),
            configured);

        Assert.Equal(WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName, effective.ProviderName);
    }

    [Fact]
    public void EnrolledIdentity_AfterASoftwareToTpmMigration_UsesTheTpmProviderAgain()
    {
        var configured = new WindowsCngLicenseInstallationKeyOptions
        {
            ProviderName = WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
            KeyVersion = 2,
            MachineKey = true,
        };

        var effective = WindowsCngLicenseInstallationIdentityProofVerifier.DeriveEffectiveOptions(
            Row(WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                Domain.InstallationIdentity.AssuranceHardwareTpm),
            configured);

        Assert.Equal(WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, effective.ProviderName);
        Assert.Equal(2, effective.KeyVersion);
    }

    [Fact]
    public void UnknownEnrolledProviderName_KeepsTheConfiguredOptions_AndIsRejectedByTheMismatchCheck()
    {
        var configured = new WindowsCngLicenseInstallationKeyOptions
        {
            ProviderName = WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
            KeyVersion = 1,
            MachineKey = true,
        };

        var effective = WindowsCngLicenseInstallationIdentityProofVerifier.DeriveEffectiveOptions(
            Row("Some Tampered Provider", Domain.InstallationIdentity.AssuranceHardwareTpm),
            configured);

        // The row is not honoured; the verifier's provider-name mismatch check then rejects it.
        Assert.Equal(WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, effective.ProviderName);
        Assert.NotEqual("Some Tampered Provider", effective.ProviderName);
    }
}
