extern alias CustomerServer;

using System.Security.Cryptography;
using Faranou.Vendor.Host.Signing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using CustomerTrustFile = CustomerServer::Infrastructure.Licensing.VendorTrustFile;

namespace Faranou.Vendor.Host.Tests;

public sealed class VendorTrustFileExportTests
{
    private const string Spki = "PublicKeySubjectPublicKeyInfoBase64";

    private static (string Public, string Private) NewKey()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()), Convert.ToBase64String(key.ExportPkcs8PrivateKey()));
    }

    private static Dictionary<string, string?> Trust() => new()
    {
        [$"Licensing:TrustedSigningKeys:license-1:{Spki}"] = NewKey().Public,
        ["ProvisioningSigningTrust:Keys:0:KeyId"] = "vendor-1",
        [$"ProvisioningSigningTrust:Keys:0:{Spki}"] = NewKey().Public,
        ["OfflineRevocationSigningTrust:Keys:0:KeyId"] = "revocation-1",
        [$"OfflineRevocationSigningTrust:Keys:0:{Spki}"] = NewKey().Public
    };

    private static IConfiguration Configuration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    [Fact]
    public void TheExportedFile_IsAcceptedByTheCustomerSoftware()
    {
        var values = Trust();

        var parsed = CustomerTrustFile.Parse(VendorTrustFileExport.Build(Configuration(values))!);

        Assert.Equal(values[$"Licensing:TrustedSigningKeys:license-1:{Spki}"], parsed["Licensing:TrustedLicenseKeys:license-1"]);
        Assert.Equal(values[$"ProvisioningSigningTrust:Keys:0:{Spki}"], parsed["Provisioning:TrustedVendorKeys:vendor-1"]);
        Assert.Equal(values[$"OfflineRevocationSigningTrust:Keys:0:{Spki}"], parsed["Licensing:OfflineRevocation:TrustedKeys:revocation-1"]);
    }

    [Fact]
    public void RevokedKeys_AreLeftOut()
    {
        var values = Trust();
        values[$"Licensing:TrustedSigningKeys:license-0:{Spki}"] = NewKey().Public;
        values["Licensing:TrustedSigningKeys:license-0:Revoked"] = "true";

        var parsed = CustomerTrustFile.Parse(VendorTrustFileExport.Build(Configuration(values))!);

        Assert.False(parsed.ContainsKey("Licensing:TrustedLicenseKeys:license-0"));
    }

    [Theory]
    [InlineData("Licensing")]
    [InlineData("ProvisioningSigningTrust")]
    [InlineData("OfflineRevocationSigningTrust")]
    public void AMissingPurpose_ProducesNoFile(string section)
    {
        var values = Trust().Where(entry => !entry.Key.StartsWith(section, StringComparison.Ordinal))
            .ToDictionary(entry => entry.Key, entry => entry.Value);

        Assert.Null(VendorTrustFileExport.Build(Configuration(values)));
    }

    /// <summary>A mistake in configuration must never copy a private key into a file that is shipped to customers.</summary>
    [Fact]
    public void APrivateKeyInTrustConfiguration_IsNeverWritten()
    {
        var values = Trust();
        values[$"Licensing:TrustedSigningKeys:license-1:{Spki}"] = NewKey().Private;

        Assert.Null(VendorTrustFileExport.Build(Configuration(values)));
    }

    [Theory]
    [InlineData("bad id")]
    [InlineData("license-private-v1")]
    [InlineData("VENDOR-1")]
    public void WhatTheCustomerWouldRefuse_IsNeverExported(string keyId)
    {
        var values = Trust();
        values["ProvisioningSigningTrust:Keys:1:KeyId"] = keyId;
        values[$"ProvisioningSigningTrust:Keys:1:{Spki}"] = NewKey().Public;

        Assert.Null(VendorTrustFileExport.Build(Configuration(values)));
    }

    [Fact]
    public void ACompressedPoint_IsNeverExported()
    {
        var values = Trust();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var point = key.ExportParameters(false).Q;
        byte[] compressed =
        [
            .. Convert.FromHexString("3039301306072A8648CE3D020106082A8648CE3D030107032200"),
            (byte)(2 + (point.Y![^1] & 1)), .. point.X!
        ];
        values[$"Licensing:TrustedSigningKeys:license-1:{Spki}"] = Convert.ToBase64String(compressed);

        Assert.Null(VendorTrustFileExport.Build(Configuration(values)));
    }

    [Fact]
    public void WhenTrustCanNoLongerBeExported_TheOldFileIsRemoved()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("faranou-export-").FullName, "vendor-trust.json");
        var values = Trust();
        values[VendorTrustFileExport.PathKey] = path;
        VendorTrustFileExport.Export(Configuration(values), NullLogger.Instance);
        Assert.True(File.Exists(path));

        values["OfflineRevocationSigningTrust:Keys:0:Revoked"] = "true";
        VendorTrustFileExport.Export(Configuration(values), NullLogger.Instance);

        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Write_ReplacesAnExistingFile()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("faranou-export-").FullName, "nested", "vendor-trust.json");
        VendorTrustFileExport.Write(path, "old");

        VendorTrustFileExport.Write(path, "new");

        Assert.Equal("new", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
    }
}
