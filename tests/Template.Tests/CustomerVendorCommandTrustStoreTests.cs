using System.Security.Cryptography;
using Infrastructure.VendorCommands;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Customer-side operational command trust (D-131) is an independent configuration path: command
/// keys live under <c>Provisioning:TrustedVendorCommandKeys</c>, revocation is explicit under
/// <c>Provisioning:RevokedVendorCommandKeys</c>, and a provisioning-package key registered under
/// <c>Provisioning:TrustedVendorKeys</c> must never substitute for command trust.
/// </summary>
public sealed class CustomerVendorCommandTrustStoreTests
{
    [Fact]
    public void RegisteredCommandKeyIsTrustedAsPublicSpkiOnly()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Provisioning:TrustedVendorCommandKeys:vendor-operational-v1"] =
                    Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())
            })
            .Build();
        var trustStore = new ConfigurationCustomerVendorCommandTrustStore(configuration);

        Assert.True(trustStore.TryGetPublicKey("vendor-operational-v1", out var publicKey));
        Assert.True(publicKey.SequenceEqual(key.ExportSubjectPublicKeyInfo()));
    }

    [Fact]
    public void UnknownCommandKeyFailsClosed()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Provisioning:TrustedVendorCommandKeys:vendor-operational-v1"] =
                    Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())
            })
            .Build();
        var trustStore = new ConfigurationCustomerVendorCommandTrustStore(configuration);

        Assert.False(trustStore.TryGetPublicKey("vendor-operational-v2", out var unknownKey));
        Assert.Empty(unknownKey);
        Assert.False(trustStore.TryGetPublicKey(null, out _));
        Assert.False(trustStore.TryGetPublicKey("bad key id!", out _));
    }

    [Fact]
    public void RevokedCommandKeyStopsBeingTrustedWhileTheEntryStaysForAudit()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Provisioning:TrustedVendorCommandKeys:vendor-operational-v1"] =
                    Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
                ["Provisioning:RevokedVendorCommandKeys:vendor-operational-v1"] = "true"
            })
            .Build();
        var trustStore = new ConfigurationCustomerVendorCommandTrustStore(configuration);

        Assert.False(trustStore.TryGetPublicKey("vendor-operational-v1", out _));

        // A malformed revocation flag is a configuration error and must never read as active trust.
        var malformedConfiguration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Provisioning:TrustedVendorCommandKeys:vendor-operational-v1"] =
                    Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
                ["Provisioning:RevokedVendorCommandKeys:vendor-operational-v1"] = "not-a-boolean"
            })
            .Build();
        var malformedStore = new ConfigurationCustomerVendorCommandTrustStore(malformedConfiguration);
        Assert.False(malformedStore.TryGetPublicKey("vendor-operational-v1", out _));
    }

    [Fact]
    public void ProvisioningPackageTrustNeverSubstitutesForCommandTrust()
    {
        using var provisioningKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Provisioning:TrustedVendorKeys:vendor-operational-v1"] =
                    Convert.ToBase64String(provisioningKey.ExportSubjectPublicKeyInfo())
            })
            .Build();
        var trustStore = new ConfigurationCustomerVendorCommandTrustStore(configuration);

        // Same KeyId, but registered only under the provisioning-package section: an operational
        // command presented with this KeyId must still be rejected as untrusted.
        Assert.False(trustStore.TryGetPublicKey("vendor-operational-v1", out _));
    }
}
