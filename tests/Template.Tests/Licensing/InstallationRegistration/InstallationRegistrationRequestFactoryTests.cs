using System.Text;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Infrastructure.Licensing.InstallationRegistration;
using Xunit;

namespace Template.Tests.Licensing.InstallationRegistration;

public sealed class InstallationRegistrationRequestFactoryTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    private static (InstallationRegistrationRequest Request, InstallationRegistrationRequestEnvelope Envelope)
        BuildValidRequest(
            Infrastructure.Licensing.LicenseInstallationKeyAssurance assurance =
                Infrastructure.Licensing.LicenseInstallationKeyAssurance.HardwareTpm,
            byte[]? nonce = null)
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            assurance == Infrastructure.Licensing.LicenseInstallationKeyAssurance.HardwareTpm
                ? WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName
                : WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
            assurance);
        var hardware = InstallationRegistrationProfileMapper.MapHardware(InstallationRegistrationTestSupport.DefaultFacts);
        var software = InstallationRegistrationProfileMapper.MapSoftware(
            InstallationRegistrationTestSupport.DefaultFacts, "1.2.3");
        var request = InstallationRegistrationRequestFactory.CreateRequest(
            key.Metadata, keyVersion: 1, installationId: "install-0001",
            customerReference: "customer-ref-01", productCode: "Faranou.CustomerServer",
            productVersion: "1.2.3", hardware, software, FixedNow,
            nonce ?? InstallationRegistrationRequestFactory.CreateNonce());
        var requestJson = InstallationRegistrationContract.SerializeRequest(request);
        var signature = key.SignP1363(Encoding.UTF8.GetBytes(requestJson));
        return (request, InstallationRegistrationRequestFactory.CreateEnvelope(request, requestJson, signature));
    }

    [Fact]
    public void HardwareTpmRequest_PassesTheContractVerification()
    {
        var (request, envelope) = BuildValidRequest();

        Assert.True(InstallationRegistrationContract.TryValidateAndVerifyRequest(
            envelope, FixedNow.AddSeconds(30), out var verified, out var errorCode));
        Assert.NotNull(verified);
        Assert.Equal(request.RequestId, verified!.RequestId);
        Assert.Equal("HardwareTpm", request.Identity.AssuranceLevel);
        Assert.Equal(WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, request.Identity.ProviderName);
        Assert.Equal(string.Empty, errorCode);
    }

    [Fact]
    public void SoftwareProtectedRequest_KeepsTheLowerAssuranceLevel()
    {
        var (request, envelope) = BuildValidRequest(
            Infrastructure.Licensing.LicenseInstallationKeyAssurance.SoftwareProtected);

        Assert.True(InstallationRegistrationContract.TryValidateAndVerifyRequest(
            envelope, FixedNow.AddSeconds(30), out _, out _));
        Assert.Equal("SoftwareProtected", request.Identity.AssuranceLevel);
        Assert.Equal(WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName, request.Identity.ProviderName);
    }

    [Fact]
    public void Nonce_MustContainExactly32Bytes()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
        {
            var (request, _) = BuildValidRequest(nonce: new byte[31]);
        });
        Assert.Contains("32 bytes", exception.Message);
    }

    [Fact]
    public void Envelope_MustCarryA64ByteSignature()
    {
        var (request, _) = BuildValidRequest();
        var requestJson = InstallationRegistrationContract.SerializeRequest(request);

        Assert.Throws<ArgumentException>(() => InstallationRegistrationRequestFactory.CreateEnvelope(
            request, requestJson, new byte[63]));
    }

    [Fact]
    public void Envelope_BindsTheKeyIdOfTheSigningKey()
    {
        var (_, envelope) = BuildValidRequest();

        Assert.Equal(InstallationRegistrationTestSupport.CustomerKeyId, envelope.KeyId);
        Assert.Equal(LicenseAlgorithms.EcdsaP256Sha256, envelope.Algorithm);
        Assert.Equal(InstallationRegistrationContract.CurrentSchemaVersion, envelope.FormatVersion);
    }

    [Fact]
    public void CreateNonce_ProducesFreshRandom32ByteValues()
    {
        var first = InstallationRegistrationRequestFactory.CreateNonce();
        var second = InstallationRegistrationRequestFactory.CreateNonce();

        Assert.Equal(32, first.Length);
        Assert.Equal(32, second.Length);
        Assert.False(first.AsSpan().SequenceEqual(second));
    }
}
