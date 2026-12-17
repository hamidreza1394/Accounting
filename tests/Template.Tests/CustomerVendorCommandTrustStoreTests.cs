using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Infrastructure.VendorCommands;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Trust-store contract for Vendor operational commands (D-131/D-134): the same key material rules
/// as the provisioning acknowledgement trust store — Base64 SPKI of an ECDSA P-256 key — with the
/// separate revocation path and invalid-key-id fail-closed rules. The default is deliberately
/// UNCONFIGURED: no command trust is established by shipping the AppSettings file.
/// </summary>
public sealed class CustomerVendorCommandTrustStoreTests
{
    [Fact]
    public void TrustedVendorCommandKey_IsReturnedUntilExplicitlyRevoked()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        const string keyId = "vendor-command-key-1";
        var publicKey = key.ExportSubjectPublicKeyInfo();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ConfigurationCustomerVendorCommandTrustStore.SectionPath + ":" + keyId] =
                    Convert.ToBase64String(publicKey),
            })
            .Build();
        var trustStore = new ConfigurationCustomerVendorCommandTrustStore(configuration);

        Assert.True(trustStore.TryGetPublicKey(keyId, out var trusted));
        Assert.Equal(publicKey, trusted);
    }

    [Fact]
    public void RevokedVendorCommandKey_IsRejectedEvenWhileItsPublicKeyRemainsConfigured()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        const string keyId = "vendor-command-key-1";
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ConfigurationCustomerVendorCommandTrustStore.SectionPath + ":" + keyId] =
                    Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
                [ConfigurationCustomerVendorCommandTrustStore.RevokedSectionPath + ":" + keyId] = "true",
            })
            .Build();
        var trustStore = new ConfigurationCustomerVendorCommandTrustStore(configuration);

        Assert.False(trustStore.TryGetPublicKey(keyId, out var rejected));
        Assert.Empty(rejected);
    }

    [Fact]
    public void MalformedRevocationFlag_FailsClosed()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        const string keyId = "vendor-command-key-1";
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ConfigurationCustomerVendorCommandTrustStore.SectionPath + ":" + keyId] =
                    Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
                [ConfigurationCustomerVendorCommandTrustStore.RevokedSectionPath + ":" + keyId] = "not-a-boolean",
            })
            .Build();
        var trustStore = new ConfigurationCustomerVendorCommandTrustStore(configuration);

        Assert.False(trustStore.TryGetPublicKey(keyId, out var rejected));
        Assert.Empty(rejected);
    }

    [Fact]
    public void ARevokedKeyId_CannotBeReMaterializedToRestoreTrust()
    {
        // Rotation is by keyId, not by content: an attacker who swaps the key material of a
        // revoked keyId for a new, attacker-controlled key must not re-obtain trust.
        using var attackerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var realKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        const string keyId = "vendor-command-key-1";
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ConfigurationCustomerVendorCommandTrustStore.SectionPath + ":" + keyId] =
                    Convert.ToBase64String(attackerKey.ExportSubjectPublicKeyInfo()),
                [ConfigurationCustomerVendorCommandTrustStore.RevokedSectionPath + ":" + keyId] = "true",
            })
            .Build();
        var trustStore = new ConfigurationCustomerVendorCommandTrustStore(configuration);

        Assert.False(trustStore.TryGetPublicKey(keyId, out var rejected));
        Assert.Empty(rejected);

        // The revocation record is keyed by id, not by material: the real configured key cannot
        // become trusted either while the id is revoked.
        var configuration2 = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ConfigurationCustomerVendorCommandTrustStore.SectionPath + ":" + keyId] =
                    Convert.ToBase64String(realKey.ExportSubjectPublicKeyInfo()),
                [ConfigurationCustomerVendorCommandTrustStore.RevokedSectionPath + ":" + keyId] = "true",
            })
            .Build();
        var trustStore2 = new ConfigurationCustomerVendorCommandTrustStore(configuration2);
        Assert.False(trustStore2.TryGetPublicKey(keyId, out _));
    }

    [Fact]
    public void WrongCurveKeyMaterial_FailsClosed()
    {
        using var p384Key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        const string keyId = "vendor-command-key-1";
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ConfigurationCustomerVendorCommandTrustStore.SectionPath + ":" + keyId] =
                    Convert.ToBase64String(p384Key.ExportSubjectPublicKeyInfo()),
            })
            .Build();
        var trustStore = new ConfigurationCustomerVendorCommandTrustStore(configuration);

        Assert.False(trustStore.TryGetPublicKey(keyId, out var rejected));
        Assert.Empty(rejected);
    }

    [Fact]
    public void Rotation_AllowsNewVersionWhileOldVersionIsRevoked()
    {
        using var oldKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var newKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        const string oldKeyId = "vendor-command-key-1";
        const string newKeyId = "vendor-command-key-2";
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ConfigurationCustomerVendorCommandTrustStore.SectionPath + ":" + oldKeyId] =
                    Convert.ToBase64String(oldKey.ExportSubjectPublicKeyInfo()),
                [ConfigurationCustomerVendorCommandTrustStore.SectionPath + ":" + newKeyId] =
                    Convert.ToBase64String(newKey.ExportSubjectPublicKeyInfo()),
                [ConfigurationCustomerVendorCommandTrustStore.RevokedSectionPath + ":" + oldKeyId] = "true",
            })
            .Build();
        var trustStore = new ConfigurationCustomerVendorCommandTrustStore(configuration);

        Assert.False(trustStore.TryGetPublicKey(oldKeyId, out _));
        Assert.True(trustStore.TryGetPublicKey(newKeyId, out var trustedNewKey));
        Assert.Equal(newKey.ExportSubjectPublicKeyInfo(), trustedNewKey);
    }

    [Fact]
    public void AKeyIdWithAnExplicitFalseRevocation_RemainsTrusted()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        const string keyId = "vendor-command-key-1";
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ConfigurationCustomerVendorCommandTrustStore.SectionPath + ":" + keyId] =
                    Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
                [ConfigurationCustomerVendorCommandTrustStore.RevokedSectionPath + ":" + keyId] = "false",
            })
            .Build();
        var trustStore = new ConfigurationCustomerVendorCommandTrustStore(configuration);

        Assert.True(trustStore.TryGetPublicKey(keyId, out _));
    }

    [Fact]
    public void UnknownVendorCommandKey_IsNotTrusted()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        const string keyId = "vendor-command-key-1";
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ConfigurationCustomerVendorCommandTrustStore.SectionPath + ":" + keyId] =
                    Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
            })
            .Build();
        var trustStore = new ConfigurationCustomerVendorCommandTrustStore(configuration);

        Assert.False(trustStore.TryGetPublicKey("vendor-command-key-unknown", out var rejected));
        Assert.Empty(rejected);
    }

    [Fact]
    public void InvalidKeyId_IsRejectedWithoutReadingTheKey()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        const string keyId = "vendor-command-key-1";
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ConfigurationCustomerVendorCommandTrustStore.SectionPath + ":" + keyId] =
                    Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
            })
            .Build();
        var trustStore = new ConfigurationCustomerVendorCommandTrustStore(configuration);

        // Path-like or whitespace-bearing hints are not keys and never resolve.
        foreach (var invalid in new[] { "../vendor-command-key-1", "vendor command key 1", "v\0nder", new string('k', 129) })
        {
            Assert.False(trustStore.TryGetPublicKey(invalid, out _), invalid);
        }
    }

    [Fact]
    public void MalformedPublicKeyMaterial_FailsClosed()
    {
        const string keyId = "vendor-command-key-1";
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ConfigurationCustomerVendorCommandTrustStore.SectionPath + ":" + keyId] =
                    "not-base64-at-all!!!",
            })
            .Build();
        var trustStore = new ConfigurationCustomerVendorCommandTrustStore(configuration);

        Assert.False(trustStore.TryGetPublicKey(keyId, out var rejected));
        Assert.Empty(rejected);
    }

    [Fact]
    public void VendorCommandTrustStoreSectionsAreAbsentFromTheShippedDefaults()
    {
        // The executed command path and its trust store are opt-in; shipping the defaults must
        // never turn trust on. The AppSettings file is read as text, never guessed.
        foreach (var appSettingsFile in new[] { "appsettings.json", "appsettings.Development.json" })
        {
            var appSettings = File.ReadAllText(Path.Combine(RepositoryRoot(), "Server", appSettingsFile));

            Assert.DoesNotContain("VendorCommands", appSettings, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("TrustedVendorCommandKeys", appSettings, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("RevokedVendorCommandKeys", appSettings, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ProvisioningPackageTrustNeverSubstitutesForCommandTrust()
    {
        using var provisioningKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Provisioning:TrustedVendorKeys:vendor-command-key-1"] =
                    Convert.ToBase64String(provisioningKey.ExportSubjectPublicKeyInfo())
            })
            .Build();
        var trustStore = new ConfigurationCustomerVendorCommandTrustStore(configuration);

        // Same KeyId, but registered only under the provisioning-package section: an operational
        // command presented with this KeyId must still be rejected as untrusted — the two Customer
        // trust paths (Provisioning:TrustedVendorKeys vs Provisioning:TrustedVendorCommandKeys)
        // are deliberately independent and must never substitute for each other.
        Assert.False(trustStore.TryGetPublicKey("vendor-command-key-1", out var rejected));
        Assert.Empty(rejected);
    }

    private static string RepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "Template.sln")))
        {
            current = current.Parent;
        }

        Assert.NotNull(current);
        return current!.FullName;
    }
}
