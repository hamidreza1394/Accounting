using System.Security.Cryptography;
using Infrastructure.Licensing;
using Xunit;

namespace Template.Tests.Integration;

public sealed class ActivationKeyConsentTests
{
    private static (List<string> Created, Exception? Error) Run(
        bool fallbackAvailable, bool consented, bool tpmFails)
    {
        var created = new List<string>();
        var error = Record.Exception(() => WindowsCngActivationKeyProvisioner.CreateKey(
            fallbackAvailable, consented,
            () =>
            {
                if (tpmFails)
                    throw new CryptographicException();
                created.Add("tpm");
            },
            () => created.Add("software")));
        return (created, error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AUsableTpm_IsUsed(bool consented) =>
        Assert.Equal(["tpm"], Run(fallbackAvailable: true, consented, tpmFails: false).Created);

    [Fact]
    public void AnUnusableTpm_WithoutConsent_CreatesNoSoftwareKey()
    {
        var (created, error) = Run(fallbackAvailable: true, consented: false, tpmFails: true);

        Assert.Empty(created);
        Assert.IsType<SoftwareKeyConsentRequiredException>(error);
    }

    [Fact]
    public void AnUnusableTpm_WithConsent_CreatesTheSoftwareKey() =>
        Assert.Equal(["software"], Run(fallbackAvailable: true, consented: true, tpmFails: true).Created);

    [Fact]
    public void WithoutAFallback_TheTpmFailureStands()
    {
        var (created, error) = Run(fallbackAvailable: false, consented: true, tpmFails: true);

        Assert.Empty(created);
        Assert.IsType<CryptographicException>(error);
    }
}
