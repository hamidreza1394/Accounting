using System.Security.Cryptography;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Signing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>The quick-install readiness proves a signature verifies against trust, whatever the provider class is.</summary>
public sealed class VendorSigningReadinessProbeTests
{
    private const string KeyId = "probe-key-v1";

    private sealed class Signer(Func<byte[], CancellationToken, Task<LicenseSigningResult>> sign)
    {
        public ValueTask<LicenseSigningResult> Sign(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken) =>
            new(sign(payload.ToArray(), cancellationToken));
    }

    private static Signer Software(ECDsa key) => new((payload, _) => Task.FromResult(LicenseSigningResult.Success(
        KeyId, LicenseAlgorithms.EcdsaP256Sha256,
        key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))));

    private static VendorSigningReadinessProbe.TrustLookup Trust(ECDsa? key) =>
        (string? id, out ReadOnlyMemory<byte> publicKey) =>
        {
            publicKey = key?.ExportSubjectPublicKeyInfo() ?? [];
            return key is not null && id == KeyId;
        };

    private static Task<VendorSigningProbeOutcome> ProbeAsync(
        Signer signer, VendorSigningReadinessProbe.TrustLookup trust, TimeSpan? limit = null) =>
        VendorSigningReadinessProbe.ProbeAsync(signer, signer.Sign, trust, NullLogger.Instance,
            VendorSigningPurpose.License, TestContext.Current.CancellationToken, limit);

    [Fact]
    public async Task SoftwareKeyRegisteredInTrustIsReady()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Equal(VendorSigningProbeOutcome.Ready, await ProbeAsync(Software(key), Trust(key)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingOrInaccessibleKeyIsNotReady(bool missing)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var signer = new Signer((_, _) => Task.FromResult(missing ? LicenseSigningResult.Unavailable() : LicenseSigningResult.Failed()));
        Assert.Equal(VendorSigningProbeOutcome.KeyUnavailable, await ProbeAsync(signer, Trust(key)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnregisteredOrDifferentTrustedKeyIsNotReady(bool unregistered)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Equal(VendorSigningProbeOutcome.SignatureRejected,
            await ProbeAsync(Software(key), Trust(unregistered ? null : other)));
    }

    [Fact]
    public async Task ThrowingAndStalledSignersAreTemporaryFailures()
    {
        var throwing = new Signer((_, _) => throw new CryptographicException("provider gone"));
        Assert.Equal(VendorSigningProbeOutcome.TemporaryFailure, await ProbeAsync(throwing, Trust(null)));
        var stalled = new Signer((_, _) => new TaskCompletionSource<LicenseSigningResult>().Task);
        Assert.Equal(VendorSigningProbeOutcome.TemporaryFailure,
            await ProbeAsync(stalled, Trust(null), TimeSpan.FromMilliseconds(50)));
    }

    [Fact]
    public async Task TimeoutCancelsTheQueuedSigningOperation()
    {
        var cancellationObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var signer = new Signer((_, cancellationToken) =>
        {
            cancellationToken.Register(() => cancellationObserved.TrySetResult());
            return new TaskCompletionSource<LicenseSigningResult>().Task;
        });

        Assert.Equal(VendorSigningProbeOutcome.TemporaryFailure,
            await ProbeAsync(signer, Trust(null), TimeSpan.FromMilliseconds(50)));
        await cancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task DefaultUnavailableProvidersAreNotReady()
    {
        var provider = new UnavailableLicenseSigningProvider();
        Assert.Equal(VendorSigningProbeOutcome.KeyUnavailable, await VendorSigningReadinessProbe.ProbeAsync(
            provider, provider.SignAsync, Trust(null), NullLogger.Instance,
            VendorSigningPurpose.License, TestContext.Current.CancellationToken));
    }
}
