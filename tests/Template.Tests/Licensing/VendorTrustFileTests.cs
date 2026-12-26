using System.Security.Cryptography;
using System.Text.Json;
using Infrastructure.Licensing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Template.Tests.Licensing;

public sealed class VendorTrustFileTests
{
    private static string NewPublicKey()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    }

    private static Dictionary<string, object> Valid() => new()
    {
        ["formatVersion"] = 1,
        ["licenseKeys"] = new Dictionary<string, string> { ["license-1"] = NewPublicKey() },
        ["provisioningKeys"] = new Dictionary<string, string> { ["vendor-1"] = NewPublicKey() },
        ["revocationKeys"] = new Dictionary<string, string> { ["revocation-1"] = NewPublicKey() }
    };

    [Fact]
    public void PackagedKeys_FillTheExistingSections_AndExplicitConfigurationWins()
    {
        var directory = Directory.CreateTempSubdirectory("faranou-trust-").FullName;
        var file = Valid();
        File.WriteAllText(Path.Combine(directory, VendorTrustFile.FileName), JsonSerializer.Serialize(file));
        var configuration = new ConfigurationManager();
        configuration["Licensing:TrustedLicenseKeys:license-1"] = "configured";

        VendorTrustFile.Add(configuration, configuration, directory);

        Assert.Equal("configured", configuration["Licensing:TrustedLicenseKeys:license-1"]);
        Assert.NotNull(configuration["Provisioning:TrustedVendorKeys:vendor-1"]);
        Assert.NotNull(configuration["Licensing:OfflineRevocation:TrustedKeys:revocation-1"]);
    }

    [Fact]
    public void TheSharedDevelopmentFile_IsReadOnlyWhenItIsOfferedAndNothingElseProvidesOne()
    {
        var application = Directory.CreateTempSubdirectory("faranou-trust-").FullName;
        var shared = Path.Combine(Directory.CreateTempSubdirectory("faranou-shared-").FullName, VendorTrustFile.FileName);
        File.WriteAllText(shared, JsonSerializer.Serialize(Valid()));

        var notOffered = new ConfigurationManager();
        Assert.Empty(VendorTrustFile.Add(notOffered, notOffered, application));

        var offered = new ConfigurationManager();
        VendorTrustFile.Add(offered, offered, application, shared);
        Assert.NotNull(offered["Provisioning:TrustedVendorKeys:vendor-1"]);

        var packaged = Valid();
        packaged["provisioningKeys"] = new Dictionary<string, string> { ["packaged-1"] = NewPublicKey() };
        File.WriteAllText(Path.Combine(application, VendorTrustFile.FileName), JsonSerializer.Serialize(packaged));
        var both = new ConfigurationManager();
        VendorTrustFile.Add(both, both, application, shared);
        Assert.NotNull(both["Provisioning:TrustedVendorKeys:packaged-1"]);
        Assert.Null(both["Provisioning:TrustedVendorKeys:vendor-1"]);
    }

    [Theory]
    [InlineData("missing-purpose")]
    [InlineData("empty-purpose")]
    [InlineData("private-key")]
    [InlineData("unknown-property")]
    [InlineData("not-json")]
    public void AnythingElse_IsRefused(string kind)
    {
        var file = Valid();
        var json = "{";
        if (kind == "missing-purpose")
            file.Remove("revocationKeys");
        if (kind == "empty-purpose")
            file["revocationKeys"] = new Dictionary<string, string>();
        if (kind == "private-key")
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            file["licenseKeys"] = new Dictionary<string, string> { ["license-1"] = Convert.ToBase64String(key.ExportPkcs8PrivateKey()) };
        }

        if (kind == "unknown-property")
            file["extra"] = "value";
        if (kind != "not-json")
            json = JsonSerializer.Serialize(file);

        Assert.Throws<InvalidOperationException>(() => VendorTrustFile.Parse(json));
    }

    [Theory]
    [InlineData("\"license-1\":", "\"license\\u002d1\":\"x\",\"license-1\":")]
    [InlineData("\"license-1\":", "\"LICENSE-1\":\"x\",\"license-1\":")]
    [InlineData("\"formatVersion\":1", "\"formatVersion\":1,\"formatVersion\":1.0")]
    [InlineData("\"formatVersion\":1", "\"formatVersion\":1,\"format\\u0056ersion\":1")]
    [InlineData("\"formatVersion\":1", "\"formatVersion\":1.0")]
    [InlineData("\"licenseKeys\":", "\"licenseKeys\":{},\"licenseKeys\":")]
    public void DuplicateNamesAndOtherVersionForms_AreRefused(string find, string replacement)
    {
        var json = JsonSerializer.Serialize(Valid());
        Assert.Contains(find, json);

        Assert.Throws<InvalidOperationException>(() => VendorTrustFile.Parse(json.Replace(find, replacement)));
    }

    [Fact]
    public void APointOffTheCurve_AndAnotherCurve_AreRefused()
    {
        var offCurve = Convert.FromBase64String(NewPublicKey());
        offCurve[^1] ^= 1;
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        foreach (var key in new[] { offCurve, other.ExportSubjectPublicKeyInfo() })
        {
            var file = Valid();
            file["licenseKeys"] = new Dictionary<string, string> { ["license-1"] = Convert.ToBase64String(key) };

            Assert.Throws<InvalidOperationException>(() => VendorTrustFile.Parse(JsonSerializer.Serialize(file)));
        }
    }

    [Fact]
    public void AConfiguredPathThatDoesNotExist_Fails()
    {
        var configuration = new ConfigurationManager();
        configuration[VendorTrustFile.PathKey] = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        Assert.Throws<InvalidOperationException>(() =>
            VendorTrustFile.Add(configuration, configuration, AppContext.BaseDirectory));
    }
}
