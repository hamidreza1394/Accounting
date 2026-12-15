using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Faranou.Licensing.Contracts;
using Infrastructure.Provisioning;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests;

public sealed class CustomerProvisioningPackageVerifierTests
{
    [Fact]
    public void ValidPackage_IsVerifiedAgainstIndependentTrustAndInstallationSettings()
    {
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var verifier = CreateVerifier(signingKey, "customer-001", "install-001");
        var package = Sign(signingKey, Sample("customer-001", "install-001"));

        Assert.True(verifier.TryVerify(package, out var payload, out var error), error);
        Assert.NotNull(payload);
        Assert.Equal("customer-001", payload!.CustomerReference);
        Assert.Equal("install-001", payload.InstallationId);
    }

    [Fact]
    public void CompanyBoundV5Package_IsVerifiedOnceTheCustomerConsumerMapsCompanyReference()
    {
        // The customer consumer now maps CompanyReference (Issue #392, PR-2): a correctly signed
        // v5 package for this very customer and installation passes verification; the entitlement,
        // duplicate and capacity checks run later inside the apply transaction, not here.
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var verifier = CreateVerifier(signingKey, "customer-001", "install-001");
        var package = Sign(signingKey, Sample("customer-001", "install-001") with
        {
            SchemaVersion = CustomerProvisioningPackageValidator.CompanyReferencePayloadSchemaVersion,
            CompanyReference = "company-ref-0001"
        });

        Assert.True(verifier.TryVerify(package, out var payload, out var error), error);
        Assert.NotNull(payload);
        Assert.Equal("company-ref-0001", payload!.CompanyReference);
    }

    [Fact]
    public void V4PayloadJson_WithInjectedCompanyReference_IsStillRejected()
    {
        // The v4 canonical JSON has no companyReference field. A payload claiming schema v4 while
        // carrying the field is malformed and must stay rejected even though the signature is valid.
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var verifier = CreateVerifier(signingKey, "customer-001", "install-001");
        var payloadJson = CustomerProvisioningCanonicalJson.Serialize(Sample("customer-001", "install-001"));
        var injectedJson = payloadJson.Insert(payloadJson.Length - 1, ",\"companyReference\":\"company-ref-0001\"");
        var signature = signingKey.SignData(
            Encoding.UTF8.GetBytes(injectedJson),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var package = new CustomerProvisioningPackage(
            CustomerProvisioningPackageValidator.CurrentFormatVersion,
            "vendor-key-1",
            LicenseAlgorithms.EcdsaP256Sha256,
            injectedJson,
            Convert.ToBase64String(signature));

        Assert.False(verifier.TryVerify(package, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("provisioning_payload_invalid", error);
    }

    [Fact]
    public void UnknownKeyId_IsRejectedWithoutTrustingPackageKeyMaterial()
    {
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var verifier = CreateVerifier(signingKey, "customer-001", "install-001");
        var package = Sign(signingKey, Sample("customer-001", "install-001")) with { KeyId = "attacker-key" };

        Assert.False(verifier.TryVerify(package, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("provisioning_trusted_key_unknown", error);
    }

    [Fact]
    public void RotatedKeyUnderTheSameKeyId_WithDifferentPublicKey_IsRejected()
    {
        // Rotation on the Vendor side must introduce a NEW KeyId: if the signing key changes while
        // the KeyId hint stays the same, the signature can no longer be produced with the public
        // key this customer actually trusts under that KeyId and verification must fail closed.
        using var trustedKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var verifier = CreateVerifier(trustedKey, "customer-001", "install-001");
        var package = Sign(otherKey, Sample("customer-001", "install-001"));

        Assert.False(verifier.TryVerify(package, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("provisioning_signature_invalid", error);
    }

    [Fact]
    public void WrongCustomerReference_IsRejectedAfterSignatureVerification()
    {
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var verifier = CreateVerifier(signingKey, "customer-001", "install-001");
        var package = Sign(signingKey, Sample("customer-other", "install-001"));

        Assert.False(verifier.TryVerify(package, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("provisioning_customer_mismatch", error);
    }

    [Fact]
    public void WrongInstallation_IsRejectedAfterSignatureVerification()
    {
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var verifier = CreateVerifier(signingKey, "customer-001", "install-001");
        var package = Sign(signingKey, Sample("customer-001", "install-other"));

        Assert.False(verifier.TryVerify(package, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("provisioning_installation_mismatch", error);
    }

    [Fact]
    public void ExpiredPackage_IsRejected()
    {
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var verifier = CreateVerifier(signingKey, "customer-001", "install-001");
        var now = DateTimeOffset.UtcNow;
        var package = Sign(signingKey, Sample("customer-001", "install-001") with
        {
            IssuedAtUtc = now.AddHours(-25),
            ExpiresAtUtc = now.AddHours(-1)
        });

        Assert.False(verifier.TryVerify(package, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("provisioning_payload_invalid", error);
    }

    [Fact]
    public void TamperedPayload_IsRejectedBeforeAnyConsumerStateCanBeApplied()
    {
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var verifier = CreateVerifier(signingKey, "customer-001", "install-001");
        var signedPackage = Sign(signingKey, Sample("customer-001", "install-001"));
        var package = signedPackage with
        {
            PayloadJson = signedPackage.PayloadJson
                .Replace("Company Example", "Other Company", StringComparison.Ordinal)
        };

        Assert.False(verifier.TryVerify(package, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("provisioning_signature_invalid", error);
    }

    [Fact]
    public void MissingExpectedInstallationIdentity_FailsClosed()
    {
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var verifier = CreateVerifier(signingKey, " ", "install-001");
        var package = Sign(signingKey, Sample("customer-001", "install-001"));

        Assert.False(verifier.TryVerify(package, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("provisioning_consumer_not_configured", error);
    }

    [Fact]
    public void ControlCharactersInConfiguredIdentity_FailClosed()
    {
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var verifier = CreateVerifier(signingKey, "customer-001\n", "install-001");
        var package = Sign(signingKey, Sample("customer-001", "install-001"));

        Assert.False(verifier.TryVerify(package, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("provisioning_consumer_not_configured", error);
    }

    [Fact]
    public void OversizedConfiguredIdentity_FailsClosed()
    {
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var verifier = CreateVerifier(signingKey, new string('c', 129), "install-001");
        var package = Sign(signingKey, Sample("customer-001", "install-001"));

        Assert.False(verifier.TryVerify(package, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("provisioning_consumer_not_configured", error);
    }

    [Fact]
    public void MalformedConfiguredPublicKey_IsNotAcceptedAsTrusted()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Provisioning:TrustedVendorKeys:vendor-key-1"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("not-a-public-key"))
            })
            .Build();
        var trustStore = new ConfigurationCustomerProvisioningTrustStore(configuration);

        Assert.False(trustStore.TryGetPublicKey("vendor-key-1", out var key));
        Assert.Empty(key);
    }

    [Fact]
    public void TryVerify_RequiresCustomerBoundaryInDedicatedMode_AndAllowsPerCustomerBoundaryInSharedMode()
    {
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Provisioning:TrustedVendorKeys:vendor-key-1"] =
                    Convert.ToBase64String(signingKey.ExportSubjectPublicKeyInfo())
            })
            .Build();
        var trustStore = new ConfigurationCustomerProvisioningTrustStore(configuration);
        var packageAlpha = Sign(signingKey, Sample("cust-alpha", "shared-install-01"));
        var packageBeta = Sign(signingKey, Sample("cust-beta", "shared-install-01"));

        var dedicatedMissingBoundary = new CustomerProvisioningPackageVerifier(
            trustStore,
            Options.Create(new CustomerProvisioningSettings
            {
                AllowAnyCustomerReference = false,
                CustomerReference = "cust-alpha",
                InstallationId = "shared-install-01",
                CustomerBoundaryId = Guid.Empty
            }),
            TimeProvider.System);
        Assert.False(dedicatedMissingBoundary.TryVerify(packageAlpha, out _, out var dedicatedError));
        Assert.Equal("provisioning_consumer_not_configured", dedicatedError);

        var sharedVerifier = new CustomerProvisioningPackageVerifier(
            trustStore,
            Options.Create(new CustomerProvisioningSettings
            {
                AllowAnyCustomerReference = true,
                InstallationId = "shared-install-01",
                CustomerBoundaryId = Guid.Empty
            }),
            TimeProvider.System);
        Assert.True(sharedVerifier.TryVerify(packageAlpha, out var alphaPayload, out _));
        Assert.Equal("cust-alpha", alphaPayload!.CustomerReference);
        Assert.True(sharedVerifier.TryVerify(packageBeta, out var betaPayload, out _));
        Assert.Equal("cust-beta", betaPayload!.CustomerReference);
    }

    private static CustomerProvisioningPackageVerifier CreateVerifier(
        ECDsa signingKey,
        string customerReference,
        string installationId)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Provisioning:TrustedVendorKeys:vendor-key-1"] =
                    Convert.ToBase64String(signingKey.ExportSubjectPublicKeyInfo())
            })
            .Build();
        return new CustomerProvisioningPackageVerifier(
            new ConfigurationCustomerProvisioningTrustStore(configuration),
            Options.Create(new CustomerProvisioningSettings
            {
                CustomerReference = customerReference,
                InstallationId = installationId,
                CustomerBoundaryId = Guid.NewGuid()
            }),
            TimeProvider.System);
    }

    private static CustomerProvisioningPackage Sign(
        ECDsa signingKey,
        CustomerProvisioningPayload payload)
    {
        var payloadJson = CustomerProvisioningCanonicalJson.Serialize(payload);
        var signature = signingKey.SignData(
            Encoding.UTF8.GetBytes(payloadJson),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new CustomerProvisioningPackage(
            CustomerProvisioningPackageValidator.CurrentFormatVersion,
            "vendor-key-1",
            LicenseAlgorithms.EcdsaP256Sha256,
            payloadJson,
            Convert.ToBase64String(signature));
    }

    private static CustomerProvisioningPayload Sample(string customerReference, string installationId)
    {
        var now = DateTimeOffset.UtcNow;
        return new CustomerProvisioningPayload(
            CustomerProvisioningPackageValidator.CurrentPayloadSchemaVersion,
            Guid.NewGuid().ToString("D"),
            customerReference,
            installationId,
            "Company Example",
            "independent",
            "initial-admin",
            new[] { "finance", "inventory" },
            now.AddMinutes(-1),
            now.AddHours(1),
            "0123456789abcdefghijklmnopqrstuv",
            "سال مالی ۱۴۰۵",
            new DateOnly(2026, 3, 21),
            new DateOnly(2027, 3, 20),
            null,
            "admin@example.com",
            "0a5f7d20-3a2c-4c8d-9e1f-2a6b7c8d9e10",
            1);
    }
}
