using System.Security.Cryptography;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// D-168 software-backed offline-revocation signing on Windows CNG: the provider signs with the
/// dedicated revocation certificate only, fails closed when it is unconfigured, and the signing
/// result is verifier-compatible with the independent <c>OfflineRevocationSigningTrust</c> store.
/// Configuration policy: the revocation key must never share a KeyId or certificate with another
/// purpose, and omitting it keeps revocation signing unavailable (pre-D-168 behaviour preserved).
/// </summary>
public sealed class WindowsCngOfflineRevocationSigningTests
{
    private const string KeyId = "vendor-revocation-v1";

    [Fact]
    public async Task SignsExactCanonicalBytesAndVerifiesAgainstTheIndependentRevocationTrustStore()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        // The payload is built by the REAL canonical serializer so the signature test exercises the
        // same bytes a real snapshot production would hand to the signer.
        var now = DateTimeOffset.UtcNow;
        var payloadJson = OfflineRevocationListValidator.Serialize(new OfflineRevocationList(
            OfflineRevocationListValidator.CurrentSchemaVersion,
            Guid.NewGuid().ToString("N"), 1, now, now.AddDays(1), Array.Empty<string>()));
        var payload = System.Text.Encoding.UTF8.GetBytes(payloadJson);
        var provider = CreateProvider(key);

        var result = await provider.SignAsync(payload);

        Assert.True(result.Succeeded, result.ErrorCode);
        Assert.Equal(KeyId, result.KeyId);
        Assert.Equal(LicenseAlgorithms.EcdsaP256Sha256, result.Algorithm);

        // The signature must satisfy the SAME contract the PKCS#11 revocation provider satisfies:
        // a valid OfflineRevocationListEnvelope whose signature verifies against the trust store.
        var envelope = new OfflineRevocationListEnvelope(
            OfflineRevocationListValidator.CurrentSchemaVersion,
            result.KeyId!,
            result.Algorithm!,
            payloadJson,
            Convert.ToBase64String(result.Signature.Span));
        var trustStore = new OfflineRevocationSigningTrustStore(
        [
            new OfflineRevocationSigningTrustedKeyOptions
            {
                KeyId = KeyId,
                PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())
            }
        ]);
        Assert.True(trustStore.TryGetTrustedPublicKey(envelope.KeyId, out var trustedKey));
        Assert.True(
            OfflineRevocationListValidator.TryValidateAndVerify(
                envelope, trustedKey.Span, DateTimeOffset.UtcNow, 0, out var list, out var error),
            error);
        Assert.NotNull(list);
    }

    [Fact]
    public async Task WithoutAConfiguredRevocationKey_SigningFailsClosed()
    {
        var provider = new WindowsCngOfflineRevocationSigningProvider(
            new ThrowingSigningModule(),
            Options.Create(new WindowsCngSigningOptions()),
            new RecordingAuditWriter(),
            NullLogger<WindowsCngOfflineRevocationSigningProvider>.Instance);

        var result = await provider.SignAsync(new byte[] { 1, 2, 3 });

        Assert.False(result.Succeeded);
        Assert.Equal("signing_provider_unavailable", result.ErrorCode);
        Assert.Empty(result.Signature.ToArray());
    }

    [Fact]
    public async Task SigningIsAuditedAndAuditFailureDiscardsTheSignature()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var audit = new RecordingAuditWriter();
        var provider = CreateProvider(key, audit);

        var payload = new byte[] { 4, 5, 6 };
        var result = await provider.SignAsync(payload);
        Assert.True(result.Succeeded, result.ErrorCode);
        Assert.Equal("vendor.signing.offline-revocation." + KeyId + ".succeeded", audit.LastActionCode);

        var failingProvider = CreateProvider(key, new AlwaysFailingAuditWriter());
        var discarded = await failingProvider.SignAsync(payload);
        Assert.False(discarded.Succeeded);
        Assert.Equal("signing_provider_unavailable", discarded.ErrorCode);
        // The discarded result must not carry the signature bytes: an unaudited signature never leaks.
        Assert.Empty(discarded.Signature.ToArray());
    }

    [Fact]
    public void ConfigurationPolicy_RevocationKeyMustStayDistinctFromEveryOtherPurpose()
    {
        static WindowsCngSigningOptions BaseOptions() => new()
        {
            AssuranceLevel = WindowsCngSigningOptions.RequiredAssuranceLevel,
            LicenseKey = new WindowsCngSigningKeyOptions { KeyId = "vendor-license-v1", Thumbprint = new string('a', 40) },
            ProvisioningKey = new WindowsCngSigningKeyOptions { KeyId = "vendor-provisioning-v1", Thumbprint = new string('b', 40) }
        };

        // Valid: a distinct revocation certificate passes validation.
        var valid = BaseOptions();
        valid.OfflineRevocationKey = new WindowsCngSigningKeyOptions { KeyId = KeyId, Thumbprint = new string('c', 40) };
        valid.Validate(isProduction: false, isWindowsHost: true);

        // Same KeyId as another purpose is refused.
        var sameKeyId = BaseOptions();
        sameKeyId.OfflineRevocationKey = new WindowsCngSigningKeyOptions { KeyId = "vendor-license-v1", Thumbprint = new string('c', 40) };
        Assert.Throws<InvalidOperationException>(() => sameKeyId.Validate(isProduction: false, isWindowsHost: true));

        // Same certificate as another purpose is refused.
        var sameThumbprint = BaseOptions();
        sameThumbprint.OfflineRevocationKey = new WindowsCngSigningKeyOptions { KeyId = KeyId, Thumbprint = new string('b', 40) };
        Assert.Throws<InvalidOperationException>(() => sameThumbprint.Validate(isProduction: false, isWindowsHost: true));

        // Sharing with the operational-command purpose is refused as well.
        var withOperational = BaseOptions();
        withOperational.OperationalCommandKey = new WindowsCngSigningKeyOptions { KeyId = "vendor-operational-v1", Thumbprint = new string('d', 40) };
        withOperational.OfflineRevocationKey = new WindowsCngSigningKeyOptions { KeyId = "vendor-operational-v1", Thumbprint = new string('c', 40) };
        Assert.Throws<InvalidOperationException>(() => withOperational.Validate(isProduction: false, isWindowsHost: true));
    }

    /// <summary>CodeRabbit round 2 (configuration isolation): an unusable OPTIONAL revocation entry
    /// must fail closed only for the revocation purpose — the core purposes keep validating, signing
    /// and reporting health while the revocation entry stays broken.</summary>
    [Fact]
    public void ConfigurationPolicy_MalformedOptionalRevocationEntry_IsScopedToTheRevocationPurpose()
    {
        static WindowsCngSigningOptions BaseOptions() => new()
        {
            AssuranceLevel = WindowsCngSigningOptions.RequiredAssuranceLevel,
            LicenseKey = new WindowsCngSigningKeyOptions { KeyId = "vendor-license-v1", Thumbprint = new string('a', 40) },
            ProvisioningKey = new WindowsCngSigningKeyOptions { KeyId = "vendor-provisioning-v1", Thumbprint = new string('b', 40) }
        };

        // Malformed KeyId on the optional entry.
        var malformed = BaseOptions();
        malformed.OfflineRevocationKey = new WindowsCngSigningKeyOptions { KeyId = "NotAVersionedId", Thumbprint = new string('c', 40) };
        Assert.Throws<InvalidOperationException>(() => malformed.Validate(isProduction: false, isWindowsHost: true));
        Assert.Throws<InvalidOperationException>(() => malformed.ValidateRevocationKey(isProduction: false, isWindowsHost: true));
        malformed.ValidateCoreKeys(isProduction: false, isWindowsHost: true);

        // A colliding (same certificate as provisioning) optional entry is likewise scoped.
        var colliding = BaseOptions();
        colliding.OfflineRevocationKey = new WindowsCngSigningKeyOptions { KeyId = KeyId, Thumbprint = new string('b', 40) };
        Assert.Throws<InvalidOperationException>(() => colliding.Validate(isProduction: false, isWindowsHost: true));
        Assert.Throws<InvalidOperationException>(() => colliding.ValidateRevocationKey(isProduction: false, isWindowsHost: true));
        colliding.ValidateCoreKeys(isProduction: false, isWindowsHost: true);
    }

    /// <summary>CodeRabbit round 3 (scope selection): the validation scope follows WHICH configured
    /// purpose instance the caller used, never KeyId equality — a revocation entry whose KeyId
    /// collides with a core purpose must not reroute that core purpose into revocation validation,
    /// and a blank revocation thumbprint stays scoped to the revocation purpose.</summary>
    [Fact]
    public void ConfigurationPolicy_ValidationScopeFollowsTheConfiguredPurposeInstance_NotTheKeyId()
    {
        var options = new WindowsCngSigningOptions
        {
            AssuranceLevel = WindowsCngSigningOptions.RequiredAssuranceLevel,
            LicenseKey = new WindowsCngSigningKeyOptions { KeyId = "vendor-license-v1", Thumbprint = new string('a', 40) },
            ProvisioningKey = new WindowsCngSigningKeyOptions { KeyId = "vendor-provisioning-v1", Thumbprint = new string('b', 40) },
        };
        var module = new WindowsCngCertificateStoreSigningModule(
            Options.Create(options),
            new OfflineRevocationTestHostEnvironment(),
            NullLogger<WindowsCngCertificateStoreSigningModule>.Instance);

        // Duplicate revocation KeyId (same as the license) with a valid thumbprint: the revocation
        // entry itself is invalid, but the LICENSE purpose instance must still pass core scope.
        options.OfflineRevocationKey = new WindowsCngSigningKeyOptions { KeyId = "vendor-license-v1", Thumbprint = new string('c', 40) };
        Assert.Throws<InvalidOperationException>(() =>
            module.ValidateOptionsForRequestedKey(options.OfflineRevocationKey!, isProduction: false, isWindowsHost: true));
        module.ValidateOptionsForRequestedKey(options.LicenseKey, isProduction: false, isWindowsHost: true);
        module.ValidateOptionsForRequestedKey(options.ProvisioningKey, isProduction: false, isWindowsHost: true);

        // A blank revocation thumbprint is unusable for the revocation purpose only; core purposes
        // are unaffected and the key-separation lookup skips the unresolvable entry.
        options.OfflineRevocationKey = new WindowsCngSigningKeyOptions { KeyId = KeyId, Thumbprint = "  " };
        Assert.Throws<InvalidOperationException>(() =>
            module.ValidateOptionsForRequestedKey(options.OfflineRevocationKey!, isProduction: false, isWindowsHost: true));
        module.ValidateOptionsForRequestedKey(options.LicenseKey, isProduction: false, isWindowsHost: true);
    }

    private static WindowsCngOfflineRevocationSigningProvider CreateProvider(
        ECDsa key, IVendorAuditWriter? audit = null) => new(
        new FixedKeySigningModule(key),
        Options.Create(new WindowsCngSigningOptions
        {
            AssuranceLevel = WindowsCngSigningOptions.RequiredAssuranceLevel,
            OfflineRevocationKey = new WindowsCngSigningKeyOptions { KeyId = KeyId, Thumbprint = new string('c', 40) }
        }),
        audit ?? new RecordingAuditWriter(),
        NullLogger<WindowsCngOfflineRevocationSigningProvider>.Instance);

    /// <summary>Stand-in for the real certificate-store module: same contract, in-memory key.</summary>
    private sealed class FixedKeySigningModule(ECDsa key) : IWindowsCngSigningModule
    {
        public ValueTask<LicenseSigningResult> SignAsync(
            WindowsCngSigningKeyOptions keyOptions,
            ReadOnlyMemory<byte> canonicalPayload,
            CancellationToken cancellationToken = default)
        {
            Assert.Equal(KeyId, keyOptions.KeyId);
            var signature = key.SignData(
                canonicalPayload.Span,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return ValueTask.FromResult(LicenseSigningResult.Success(
                keyOptions.KeyId, LicenseAlgorithms.EcdsaP256Sha256, signature));
        }

        public ValueTask<bool> IsAvailableAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(true);

        public ValueTask<bool> IsKeyAvailableAsync(
            WindowsCngSigningKeyOptions key,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(true);
    }

    private sealed class ThrowingSigningModule : IWindowsCngSigningModule
    {
        public ValueTask<LicenseSigningResult> SignAsync(
            WindowsCngSigningKeyOptions key,
            ReadOnlyMemory<byte> canonicalPayload,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The module must never be reached without a configured key.");

        public ValueTask<bool> IsAvailableAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(false);

        public ValueTask<bool> IsKeyAvailableAsync(
            WindowsCngSigningKeyOptions key,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(false);
    }

    private sealed class RecordingAuditWriter : IVendorAuditWriter
    {
        public string? LastActionCode { get; private set; }

        public Task<VendorAuditWriteResult> AppendAsync(VendorAuditWriteRequest request, CancellationToken cancellationToken = default)
        {
            LastActionCode = request.ActionCode;
            return Task.FromResult(new VendorAuditWriteResult(Guid.NewGuid(), new string('a', 64), new string('b', 64)));
        }
    }

    private sealed class OfflineRevocationTestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Faranou.Vendor.Host.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class AlwaysFailingAuditWriter : IVendorAuditWriter
    {
        public Task<VendorAuditWriteResult> AppendAsync(VendorAuditWriteRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Simulated audit outage.");
    }
}
