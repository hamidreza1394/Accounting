using System.Security.Cryptography;
using System.Text;
using Faranou.Licensing.Contracts;

namespace Faranou.Vendor.Host.Signing;

/// <summary>
/// Signs with the configured key without writing a signing audit event: used only by the readiness probe, whose payload is
/// not a license, package or revocation document and whose signature never leaves the server process.
/// </summary>
public interface ISigningReadinessProbe
{
    ValueTask<LicenseSigningResult> ProbeSignAsync(ReadOnlyMemory<byte> probePayload, CancellationToken cancellationToken);
}

/// <summary>One signing capability the single activation file needs.</summary>
public enum VendorSigningPurpose
{
    License,
    Provisioning,
    OfflineRevocation
}

public enum VendorSigningProbeOutcome
{
    Ready,
    /// <summary>No signing key is configured, or the configured key cannot be used.</summary>
    KeyUnavailable,
    /// <summary>The key signs, but its public key is not the one registered in the trust store.</summary>
    SignatureRejected,
    /// <summary>The signer did not answer or failed unexpectedly; a later retry may succeed.</summary>
    TemporaryFailure
}

/// <summary>
/// Proves actual signing capability (not the provider class): a fresh probe payload is signed with the configured key and the
/// signature is verified against the public key the trust store holds for the returned KeyId. It reuses the existing
/// providers and trust stores, persists nothing and creates no license, package or snapshot.
/// </summary>
public static class VendorSigningReadinessProbe
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    public delegate bool TrustLookup(string? keyId, out ReadOnlyMemory<byte> publicKey);

    public static async Task<VendorSigningProbeOutcome> ProbeAsync(
        object signingProvider,
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask<LicenseSigningResult>> sign,
        TrustLookup trust,
        ILogger logger,
        VendorSigningPurpose purpose,
        CancellationToken cancellationToken,
        TimeSpan? limit = null)
    {
        ArgumentNullException.ThrowIfNull(signingProvider);
        // Deliberately not parseable as any signed document.
        var payload = Encoding.UTF8.GetBytes($"faranou-readiness-probe:{purpose}:{Guid.NewGuid():N}");
        try
        {
            var timeout = limit ?? Limit;
            using var probeCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            probeCancellation.CancelAfter(timeout);

            var signing = signingProvider is ISigningReadinessProbe probe
                ? probe.ProbeSignAsync(payload, probeCancellation.Token)
                : sign(payload, probeCancellation.Token);
            var result = await signing.AsTask().WaitAsync(probeCancellation.Token);
            if (!result.Succeeded) return VendorSigningProbeOutcome.KeyUnavailable;
            if (!trust(result.KeyId, out var publicKey)) return VendorSigningProbeOutcome.SignatureRejected;

            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(publicKey.Span, out _);
            return key.VerifyData(payload, result.Signature.Span, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
                ? VendorSigningProbeOutcome.Ready
                : VendorSigningProbeOutcome.SignatureRejected;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not AccessViolationException)
        {
            logger.LogWarning("Signing readiness probe failed. Purpose={Purpose} FailureType={FailureType}.",
                purpose, exception.GetType().Name);
            return VendorSigningProbeOutcome.TemporaryFailure;
        }
    }
}
