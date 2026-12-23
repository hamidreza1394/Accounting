using Faranou.Vendor.Host.Signing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>Configuration produced by automatic CNG signing; key creation itself is covered by the Windows CNG tests.</summary>
public sealed class WindowsCngAutomaticSigningTests
{
    private const string Report = """
        {"storeLocation":"CurrentUser","certificates":[
          {"purpose":"license","keyId":"vendor-license-v1","thumbprint":"AA","publicKeySubjectPublicKeyInfoBase64":"L"},
          {"purpose":"provisioning","keyId":"vendor-provisioning-v1","thumbprint":"BB","publicKeySubjectPublicKeyInfoBase64":"P"},
          {"purpose":"operational-command","keyId":"vendor-operational-v1","thumbprint":"CC","publicKeySubjectPublicKeyInfoBase64":"O"}
        ]}
        """;

    private static IConfiguration Config(params (string Key, string Value)[] entries) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(entries.ToDictionary(e => e.Key, e => (string?)e.Value))
            .Build();

    [Fact]
    public void PublishesSignerAndVendorTrustForEveryPurpose()
    {
        var result = WindowsCngAutomaticSigning.BuildConfiguration(Config(), Report, []);

        var settings = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string?>>(result.Configuration);
        Assert.Equal("true", settings["Signing:CertificateStore:Enabled"]);
        Assert.Equal("AA", settings["Signing:CertificateStore:LicenseKey:Thumbprint"]);
        Assert.Equal("BB", settings["Signing:CertificateStore:ProvisioningKey:Thumbprint"]);
        Assert.Equal("CC", settings["Signing:CertificateStore:OperationalCommandKey:Thumbprint"]);
        Assert.Equal("L", settings["Licensing:TrustedSigningKeys:vendor-license-v1:PublicKeySubjectPublicKeyInfoBase64"]);
        Assert.Equal("vendor-provisioning-v1", settings["ProvisioningSigningTrust:Keys:0:KeyId"]);
        Assert.Equal("O", settings["OperationalCommandSigningTrust:Keys:0:PublicKeySubjectPublicKeyInfoBase64"]);
    }

    [Fact]
    public void AppendsAfterExistingTrustAndDoesNotRepeatAListedKey()
    {
        var existing = Config(
            ("ProvisioningSigningTrust:Keys:0:KeyId", "old-v1"),
            ("ProvisioningSigningTrust:Keys:0:PublicKeySubjectPublicKeyInfoBase64", "old"),
            ("OperationalCommandSigningTrust:Keys:0:KeyId", "vendor-operational-v1"),
            ("OperationalCommandSigningTrust:Keys:0:PublicKeySubjectPublicKeyInfoBase64", "O"));

        var settings = WindowsCngAutomaticSigning.BuildConfiguration(existing, Report, []).Configuration!;

        Assert.Equal("vendor-provisioning-v1", settings["ProvisioningSigningTrust:Keys:1:KeyId"]);
        Assert.DoesNotContain(settings.Keys, key => key.StartsWith("OperationalCommandSigningTrust:", StringComparison.Ordinal));
    }

    [Fact]
    public void RefusesADifferentPublicKeyUnderTheSameKeyId()
    {
        var existing = Config(("Licensing:TrustedSigningKeys:vendor-license-v1:PublicKeySubjectPublicKeyInfoBase64", "other"));

        var result = WindowsCngAutomaticSigning.BuildConfiguration(existing, Report, []);

        Assert.Null(result.Configuration);
        Assert.Contains("vendor-license-v1", result.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Licensing:TrustedSigningKeys:vendor-license-v1:Revoked", "true")]
    [InlineData("Licensing:TrustedSigningKeys:vendor-license-v1:Revoked", "not-a-bool")]
    public void RefusesARevokedKey(string key, string value)
    {
        var result = WindowsCngAutomaticSigning.BuildConfiguration(Config((key, value)), Report, []);

        Assert.Null(result.Configuration);
    }

    [Fact]
    public void RefusesAReplacedKeyUnderARememberedKeyId()
    {
        List<WindowsCngAutomaticSigning.Pin> pins = [new("license", "vendor-license-v1", "earlier")];

        var result = WindowsCngAutomaticSigning.BuildConfiguration(Config(), Report, pins);

        Assert.Null(result.Configuration);
        Assert.Single(pins);
    }

    [Fact]
    public void KeepsEarlierKeysTrustedAfterAKeyIdChange()
    {
        List<WindowsCngAutomaticSigning.Pin> pins =
        [
            new("license", "vendor-license-v0", "L0"),
            new("provisioning", "vendor-provisioning-v0", "P0"),
        ];

        var settings = WindowsCngAutomaticSigning.BuildConfiguration(Config(), Report, pins).Configuration!;

        Assert.Equal("L0", settings["Licensing:TrustedSigningKeys:vendor-license-v0:PublicKeySubjectPublicKeyInfoBase64"]);
        Assert.Equal("vendor-provisioning-v0", settings["ProvisioningSigningTrust:Keys:1:KeyId"]);
        Assert.Equal(5, pins.Count);
    }

    [Fact]
    public void ARevokedEarlierKeyStaysUntrustedAndDoesNotBlockItsReplacement()
    {
        List<WindowsCngAutomaticSigning.Pin> pins =
        [
            new("license", "vendor-license-v0", "L0"),
            new("provisioning", "vendor-provisioning-v0", "P0"),
            new("operational-command", "vendor-operational-v0", "O0"),
        ];
        var existing = Config(
            ("Licensing:TrustedSigningKeys:vendor-license-v0:Revoked", "true"),
            ("ProvisioningSigningTrust:Keys:0:KeyId", "vendor-provisioning-v0"),
            ("ProvisioningSigningTrust:Keys:0:Revoked", "true"),
            ("OperationalCommandSigningTrust:Keys:0:KeyId", "vendor-operational-v0"),
            ("OperationalCommandSigningTrust:Keys:0:Revoked", "true"));

        var settings = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string?>>(
            WindowsCngAutomaticSigning.BuildConfiguration(existing, Report, pins).Configuration);

        Assert.Equal("AA", settings["Signing:CertificateStore:LicenseKey:Thumbprint"]);
        Assert.DoesNotContain(settings.Values, value => value is "L0" or "P0" or "O0");
        Assert.Equal("vendor-provisioning-v1", settings["ProvisioningSigningTrust:Keys:1:KeyId"]);
    }
}
