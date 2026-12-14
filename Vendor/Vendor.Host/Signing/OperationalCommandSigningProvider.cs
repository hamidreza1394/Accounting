using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Faranou.Licensing.Contracts;

namespace Faranou.Vendor.Host.Signing;

/// <summary>
/// Isolated signing boundary for Vendor operational commands (D-131 / D-134). Private key material
/// never crosses this boundary and operational command signing keys are strictly purpose-separated
/// from license, provisioning, offline-revocation, and Customer ACK keys.
/// </summary>
public interface IOperationalCommandSigningProvider
{
    ValueTask<LicenseSigningResult> SignAsync(
        ReadOnlyMemory<byte> canonicalPayload,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Fail-closed default provider used when no dedicated operational-command signer is configured.
/// Never generates, caches, embeds, or substitutes a private key.
/// </summary>
public sealed class UnavailableOperationalCommandSigningProvider : IOperationalCommandSigningProvider
{
    public ValueTask<LicenseSigningResult> SignAsync(
        ReadOnlyMemory<byte> canonicalPayload,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(LicenseSigningResult.Unavailable());
}

/// <summary>
/// Configuration entry for one trusted Vendor operational-command signing public key.
/// Only SubjectPublicKeyInfo (public key) is accepted; private key material is never configured here.
/// </summary>
public sealed class OperationalCommandSigningTrustedKeyOptions
{
    public string KeyId { get; set; } = string.Empty;
    public string PublicKeySubjectPublicKeyInfoBase64 { get; set; } = string.Empty;
    public bool Revoked { get; set; }
}

/// <summary>
/// Independent public trust store for Vendor-side self-verification of issued operational command
/// envelopes before persistence and before offline export. Intentionally separate from license,
/// provisioning, offline-revocation, and Customer ACK trust stores (D-134).
/// </summary>
public sealed class OperationalCommandSigningTrustStore
{
    private static readonly Regex KeyIdPattern = new(
        "^[a-z0-9][a-z0-9-]{0,49}-v[1-9][0-9]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly IReadOnlyDictionary<string, TrustedKey> _keys;

    public OperationalCommandSigningTrustStore(
        IEnumerable<OperationalCommandSigningTrustedKeyOptions> configuredKeys)
    {
        ArgumentNullException.ThrowIfNull(configuredKeys);
        var keys = new Dictionary<string, TrustedKey>(StringComparer.Ordinal);

        foreach (var configuredKey in configuredKeys)
        {
            if (configuredKey is null || !IsValidKeyId(configuredKey.KeyId) || keys.ContainsKey(configuredKey.KeyId))
            {
                throw new InvalidOperationException(
                    "Operational command signing trust configuration contains an invalid or duplicate key ID.");
            }

            if (string.IsNullOrWhiteSpace(configuredKey.PublicKeySubjectPublicKeyInfoBase64))
            {
                throw new InvalidOperationException(
                    "Operational command signing trust configuration is missing public-key material.");
            }

            byte[] encoded;
            try
            {
                encoded = Convert.FromBase64String(configuredKey.PublicKeySubjectPublicKeyInfoBase64);
            }
            catch (FormatException exception)
            {
                throw new InvalidOperationException(
                    "Operational command signing public-key encoding is invalid.",
                    exception);
            }

            if (encoded.Length is 0 or > 1024)
            {
                throw new InvalidOperationException(
                    "Operational command signing public keys must be between 1 and 1024 bytes.");
            }

            try
            {
                using var publicKey = ECDsa.Create();
                publicKey.ImportSubjectPublicKeyInfo(encoded, out var bytesRead);
                if (bytesRead != encoded.Length || publicKey.KeySize != 256 ||
                    !string.Equals(
                        publicKey.ExportParameters(false).Curve.Oid.Value,
                        ECCurve.NamedCurves.nistP256.Oid.Value,
                        StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        "Operational command signing keys must be ECDSA P-256 public keys.");
                }
            }
            catch (CryptographicException exception)
            {
                throw new InvalidOperationException(
                    "Operational command signing public key is invalid.",
                    exception);
            }

            keys.Add(configuredKey.KeyId, new TrustedKey(encoded, configuredKey.Revoked));
        }

        _keys = keys;
    }

    public int ActiveTrustedKeyCount => _keys.Values.Count(entry => !entry.Revoked);

    public bool TryGetTrustedPublicKey(string? keyId, out ReadOnlyMemory<byte> subjectPublicKeyInfo)
    {
        subjectPublicKeyInfo = ReadOnlyMemory<byte>.Empty;
        if (!IsValidKeyId(keyId) || !_keys.TryGetValue(keyId!, out var key) || key.Revoked)
        {
            return false;
        }

        subjectPublicKeyInfo = key.SubjectPublicKeyInfo;
        return true;
    }

    public const int MaxKeyIdChars = 128;

    public static bool IsValidKeyId(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= MaxKeyIdChars &&
        KeyIdPattern.IsMatch(value);

    private sealed record TrustedKey(byte[] SubjectPublicKeyInfo, bool Revoked);
}

/// <summary>
/// Serializes a validated D-131 <see cref="VendorOperationalCommandPayload"/> to canonical JSON,
/// delegates ECDSA P-256 signing to <see cref="IOperationalCommandSigningProvider"/>, and returns
/// the envelope plus canonical SHA-256 payload digest.
/// </summary>
public sealed class VendorOperationalCommandEnvelopeFactory(
    IOperationalCommandSigningProvider signingProvider)
{
    private readonly IOperationalCommandSigningProvider _signingProvider =
        signingProvider ?? throw new ArgumentNullException(nameof(signingProvider));

    public async ValueTask<VendorOperationalCommandEnvelopeCreationResult> CreateAsync(
        VendorOperationalCommandPayload payload,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var payloadJson = VendorOperationalCommandValidator.Serialize(payload);
        if (payloadJson.Length > VendorOperationalCommandValidator.MaxPayloadJsonChars)
        {
            return VendorOperationalCommandEnvelopeCreationResult.Invalid(
                "operational_command_payload_too_large");
        }

        if (!VendorOperationalCommandValidator.TryValidatePayload(payloadJson, nowUtc, out _, out var payloadError))
        {
            return VendorOperationalCommandEnvelopeCreationResult.Invalid(
                string.IsNullOrWhiteSpace(payloadError) ? "operational_command_payload_invalid" : payloadError);
        }

        var payloadBytes = Encoding.UTF8.GetBytes(payloadJson);
        var signing = await _signingProvider.SignAsync(payloadBytes, cancellationToken).ConfigureAwait(false);
        if (!signing.Succeeded ||
            string.IsNullOrWhiteSpace(signing.KeyId) ||
            !OperationalCommandSigningTrustStore.IsValidKeyId(signing.KeyId) ||
            !string.Equals(signing.Algorithm, LicenseAlgorithms.EcdsaP256Sha256, StringComparison.Ordinal) ||
            signing.Signature.Length != 64)
        {
            return VendorOperationalCommandEnvelopeCreationResult.Unavailable(
                "operational_command_signing_unavailable");
        }

        var envelope = new VendorOperationalCommandEnvelope(
            FormatVersion: VendorOperationalCommandValidator.CurrentFormatVersion,
            KeyId: signing.KeyId,
            Algorithm: signing.Algorithm,
            PayloadJson: payloadJson,
            SignatureBase64: Convert.ToBase64String(signing.Signature.Span));

        var payloadSha256 = VendorOperationalCommandValidator.ComputePayloadSha256(payloadJson);
        return VendorOperationalCommandEnvelopeCreationResult.Success(envelope, payloadSha256);
    }
}

public sealed record VendorOperationalCommandEnvelopeCreationResult(
    bool Succeeded,
    VendorOperationalCommandEnvelope? Envelope,
    string? PayloadSha256,
    string? ErrorCode,
    bool IsUnavailable)
{
    public static VendorOperationalCommandEnvelopeCreationResult Success(
        VendorOperationalCommandEnvelope envelope,
        string payloadSha256) => new(true, envelope, payloadSha256, null, false);

    public static VendorOperationalCommandEnvelopeCreationResult Invalid(string errorCode) =>
        new(false, null, null, errorCode, false);

    public static VendorOperationalCommandEnvelopeCreationResult Unavailable(string errorCode) =>
        new(false, null, null, errorCode, true);
}
