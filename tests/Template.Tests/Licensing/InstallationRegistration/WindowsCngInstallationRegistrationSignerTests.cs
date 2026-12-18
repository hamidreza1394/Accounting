using System.Security.Cryptography;
using System.Text;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Infrastructure.Licensing.InstallationRegistration;
using Xunit;

namespace Template.Tests.Licensing.InstallationRegistration;

/// <summary>
/// Real Windows CNG signer tests: they create a non-exportable installation key through the
/// production provisioner, sign the canonical registration payload, verify the IEEE P1363 ECDSA
/// signature, and prove tampering fails. The class runs on the Windows CNG CI job; on non-Windows
/// hosts every test returns early (xUnit reports it as passed, not skipped).
/// </summary>
public sealed class WindowsCngInstallationRegistrationSignerTests
{
    private static string NewInstallationId() =>
        "install-cng-" + Guid.NewGuid().ToString("N")[..12];

    private static InstallationRegistrationRequestEnvelope SignRegistrationRequest(
        WindowsCngLicenseInstallationKeyOptions options,
        LicenseInstallationKeyAssurance assurance,
        DateTimeOffset now,
        string installationId)
    {
        var metadata = WindowsCngLicenseInstallationKeyProvisioner.Create(
            options, installationId, confirmSoftwareProviderRisk: assurance == LicenseInstallationKeyAssurance.SoftwareProtected);
        var hardware = InstallationRegistrationProfileMapper.MapHardware(
            InstallationRegistrationTestSupport.DefaultFacts with
            {
                CpuModel = "Windows CNG signer test CPU",
                MotherboardProduct = "CNG-TEST"
            });
        var software = InstallationRegistrationProfileMapper.MapSoftware(
            InstallationRegistrationTestSupport.DefaultFacts, "1.0.0-cng");
        var request = InstallationRegistrationRequestFactory.CreateRequest(
            metadata, options.KeyVersion, installationId, "customer-ref-cng", "Faranou.CustomerServer",
            "1.0.0-cng", hardware, software, now, InstallationRegistrationRequestFactory.CreateNonce());
        var requestJson = InstallationRegistrationContract.SerializeRequest(request);
        var signer = new WindowsCngInstallationRegistrationSigner();
        var signature = signer.SignCanonicalRequest(
            installationId, options, InstallationRegistrationRequestFactory.GetCanonicalRequestBytes(requestJson),
            assurance == LicenseInstallationKeyAssurance.SoftwareProtected);
        return InstallationRegistrationRequestFactory.CreateEnvelope(request, requestJson, signature);
    }

    [Fact]
    public void TpmBackedSigner_ProducesAValidContractSignature()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var options = new WindowsCngLicenseInstallationKeyOptions
        {
            ProviderName = WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
            KeyVersion = 1,
            MachineKey = true,
        };
        var now = DateTimeOffset.UtcNow;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            return;

        try
        {
            var envelope = SignRegistrationRequest(options, LicenseInstallationKeyAssurance.HardwareTpm, now, NewInstallationId());
            Assert.True(InstallationRegistrationContract.TryValidateAndVerifyRequest(
                envelope, now.AddSeconds(30), out var verified, out var error), error);
            Assert.Equal("HardwareTpm", verified!.Identity.AssuranceLevel);
            Assert.Equal(WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, verified.Identity.ProviderName);
        }
        catch (CryptographicException)
        {
            // A Windows runner without a TPM must not fail the TPM test; the software fallback test
            // below still proves real CNG signing on the same runner.
        }
    }

    [Fact]
    public void SoftwareKspSigner_ProducesAValidContractSignatureAndHonestAssurance()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var options = new WindowsCngLicenseInstallationKeyOptions
        {
            ProviderName = WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
            KeyVersion = 1,
            MachineKey = true,
        };
        var now = DateTimeOffset.UtcNow;

        var envelope = SignRegistrationRequest(options, LicenseInstallationKeyAssurance.SoftwareProtected, now, NewInstallationId());

        Assert.True(InstallationRegistrationContract.TryValidateAndVerifyRequest(
            envelope, now.AddSeconds(30), out var verified, out var error), error);
        Assert.Equal("SoftwareProtected", verified!.Identity.AssuranceLevel);
        Assert.Equal(WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName, verified.Identity.ProviderName);
    }

    [Fact]
    public void SignCanonicalPayload_TamperedPayloadFailsVerification()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var options = new WindowsCngLicenseInstallationKeyOptions
        {
            ProviderName = WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
            KeyVersion = 1,
            MachineKey = true,
        };
        var installationId = NewInstallationId();
        var key = WindowsCngLicenseInstallationKeyProvisioner.Create(
            options, installationId, confirmSoftwareProviderRisk: true);
        var payload = Encoding.UTF8.GetBytes(new string('p', 128));
        var signature = WindowsCngLicenseInstallationKeyProvisioner.SignCanonicalPayload(
            options, installationId, payload, softwareProviderRiskConsentRecorded: true);

        Assert.Equal(64, signature.Length);
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(key.PublicKeySubjectPublicKeyInfo, out var bytesRead);
        Assert.Equal(key.PublicKeySubjectPublicKeyInfo.Length, bytesRead);
        Assert.True(verifier.VerifyData(payload, signature, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        var tampered = payload.ToArray();
        tampered[0] ^= 0x01;
        Assert.False(verifier.VerifyData(tampered, signature, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    [Fact]
    public void SoftwareSigningWithoutRecordedConsent_FailsClosed()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var options = new WindowsCngLicenseInstallationKeyOptions
        {
            ProviderName = WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
            KeyVersion = 1,
            MachineKey = true,
        };
        var installationId = NewInstallationId();
        var key = WindowsCngLicenseInstallationKeyProvisioner.Create(
            options, installationId, confirmSoftwareProviderRisk: true);
        Assert.Equal(LicenseInstallationKeyAssurance.SoftwareProtected, key.Assurance);

        Assert.Throws<InvalidOperationException>(() =>
            WindowsCngLicenseInstallationKeyProvisioner.SignCanonicalPayload(
                options, installationId, Encoding.UTF8.GetBytes(new string('p', 128)),
                softwareProviderRiskConsentRecorded: false));
    }
}
