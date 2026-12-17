using System.Security.Cryptography;
using Faranou.Vendor.Host.Signing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

public sealed class LicenseSigningTrustStoreTests
{
    [Fact]
    public void MalformedRevocationStateFailsClosed()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Licensing:TrustedSigningKeys:test-key:PublicKeySubjectPublicKeyInfoBase64"] =
                    Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
                ["Licensing:TrustedSigningKeys:test-key:Revoked"] = "not-a-boolean"
            })
            .Build();

        Assert.Throws<InvalidOperationException>(() => new LicenseSigningTrustStore(configuration));
    }

    [Fact]
    public void UnknownAndRevokedKeysAreNotTrusted()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Licensing:TrustedSigningKeys:revoked-key:PublicKeySubjectPublicKeyInfoBase64"] =
                    Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
                ["Licensing:TrustedSigningKeys:revoked-key:Revoked"] = "true"
            })
            .Build();
        var trustStore = new LicenseSigningTrustStore(configuration);

        Assert.False(trustStore.TryGetTrustedPublicKey("missing-key", out _));
        Assert.False(trustStore.TryGetTrustedPublicKey("revoked-key", out _));
    }

    [Fact]
    public void RotationKeepsTheHistoricalKeyTrustedUntilExplicitRevocation()
    {
        using var historicalKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var rotatedKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Licensing:TrustedSigningKeys:license-v1:PublicKeySubjectPublicKeyInfoBase64"] =
                    Convert.ToBase64String(historicalKey.ExportSubjectPublicKeyInfo()),
                ["Licensing:TrustedSigningKeys:license-v2:PublicKeySubjectPublicKeyInfoBase64"] =
                    Convert.ToBase64String(rotatedKey.ExportSubjectPublicKeyInfo())
            })
            .Build();
        var trustStore = new LicenseSigningTrustStore(configuration);

        // A normal rotation ADDS the new key: envelopes already issued with the previous KeyId must
        // keep verifying, and the new KeyId must verify as well.
        Assert.True(trustStore.TryGetTrustedPublicKey("license-v1", out var historicalSpki));
        Assert.True(
            historicalSpki.Span.SequenceEqual(historicalKey.ExportSubjectPublicKeyInfo()),
            "The historical KeyId must still resolve to its own public key after rotation.");
        Assert.True(trustStore.TryGetTrustedPublicKey("license-v2", out var rotatedSpki));
        Assert.True(rotatedSpki.Span.SequenceEqual(rotatedKey.ExportSubjectPublicKeyInfo()));
        Assert.False(trustStore.TryGetTrustedPublicKey("license-v3", out _));

        // Revocation stays fail-closed and is a separate, explicit decision — never a rotation step.
        var revokedConfiguration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Licensing:TrustedSigningKeys:license-v1:PublicKeySubjectPublicKeyInfoBase64"] =
                    Convert.ToBase64String(historicalKey.ExportSubjectPublicKeyInfo()),
                ["Licensing:TrustedSigningKeys:license-v1:Revoked"] = "true",
                ["Licensing:TrustedSigningKeys:license-v2:PublicKeySubjectPublicKeyInfoBase64"] =
                    Convert.ToBase64String(rotatedKey.ExportSubjectPublicKeyInfo())
            })
            .Build();
        var revokedStore = new LicenseSigningTrustStore(revokedConfiguration);
        Assert.False(revokedStore.TryGetTrustedPublicKey("license-v1", out _));
        Assert.True(revokedStore.TryGetTrustedPublicKey("license-v2", out _));
    }
}
