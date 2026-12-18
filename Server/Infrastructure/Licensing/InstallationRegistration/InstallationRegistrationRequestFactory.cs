using System.Text;
using Faranou.Licensing.Contracts;

namespace Infrastructure.Licensing.InstallationRegistration;

/// <summary>
/// Pure construction of the versioned, signed installation registration request defined by the
/// PR #991 contract. The signer is injected so every rule here is testable without Windows CNG;
/// the production signer delegates to the existing installation key provisioner and never sees
/// or touches key material.
/// </summary>
public static class InstallationRegistrationRequestFactory
{
    public const int NonceByteCount = 32;

    /// <summary>Builds the canonical request. Throws <see cref="ArgumentException"/> when the
    /// nonce has the wrong size; the resulting request must pass
    /// <see cref="InstallationRegistrationContract.TryValidateAndVerifyRequest"/> before sending.</summary>
    public static InstallationRegistrationRequest CreateRequest(
        WindowsCngLicenseInstallationKeyProvisioningResult keyMetadata,
        int keyVersion,
        string installationId,
        string customerReference,
        string productCode,
        string productVersion,
        InstallationHardwareProfile hardware,
        InstallationSoftwareProfile software,
        DateTimeOffset createdAtUtc,
        byte[] nonce)
    {
        ArgumentNullException.ThrowIfNull(keyMetadata);
        if (keyVersion < 1)
            throw new ArgumentOutOfRangeException(nameof(keyVersion), "Key versions must be positive.");
        ArgumentException.ThrowIfNullOrWhiteSpace(installationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(customerReference);
        ArgumentException.ThrowIfNullOrWhiteSpace(productCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(productVersion);
        ArgumentNullException.ThrowIfNull(hardware);
        ArgumentNullException.ThrowIfNull(software);
        if (nonce.Length != NonceByteCount)
            throw new ArgumentException($"The registration nonce must contain exactly {NonceByteCount} bytes.", nameof(nonce));

        var assuranceLevel = keyMetadata.Assurance == LicenseInstallationKeyAssurance.HardwareTpm
            ? "HardwareTpm"
            : "SoftwareProtected";
        return new InstallationRegistrationRequest(
            SchemaVersion: InstallationRegistrationContract.CurrentSchemaVersion,
            RequestId: Guid.NewGuid().ToString("N"),
            Nonce: System.Convert.ToBase64String(nonce),
            CustomerReference: customerReference,
            InstallationId: installationId,
            ProductCode: productCode,
            ProductVersion: productVersion,
            CreatedAtUtc: createdAtUtc,
            Identity: new InstallationIdentityPublicMetadata(
                KeyId: keyMetadata.KeyId,
                KeyVersion: keyVersion,
                ProviderName: keyMetadata.ProviderName,
                AssuranceLevel: assuranceLevel,
                PublicKeyFingerprintSha256: keyMetadata.PublicKeyFingerprint,
                PublicKeySubjectPublicKeyInfoBase64: System.Convert.ToBase64String(keyMetadata.PublicKeySubjectPublicKeyInfo),
                OsInstallationMarkerDigestSha256: keyMetadata.OsInstallationMarkerDigest),
            Hardware: hardware,
            Software: software);
    }

    /// <summary>Builds the signed envelope over the exact canonical request bytes. The signature
    /// must be the 64-byte IEEE P1363 ECDSA P-256/SHA-256 value of <paramref name="requestJson"/>.</summary>
    public static InstallationRegistrationRequestEnvelope CreateEnvelope(
        InstallationRegistrationRequest request, string requestJson, byte[] signature)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestJson);
        if (signature.Length != 64)
            throw new ArgumentException("The registration signature must contain exactly 64 bytes.", nameof(signature));

        return new InstallationRegistrationRequestEnvelope(
            FormatVersion: InstallationRegistrationContract.CurrentSchemaVersion,
            KeyId: request.Identity.KeyId,
            Algorithm: LicenseAlgorithms.EcdsaP256Sha256,
            RequestJson: requestJson,
            SignatureBase64: System.Convert.ToBase64String(signature));
    }

    /// <summary>The exact byte sequence that is signed and transmitted: the canonical request JSON.</summary>
    public static byte[] GetCanonicalRequestBytes(string requestJson) =>
        Encoding.UTF8.GetBytes(requestJson);

    /// <summary>Deterministic nonce generation for tests and production (cryptographic randomness).</summary>
    public static byte[] CreateNonce() => System.Security.Cryptography.RandomNumberGenerator.GetBytes(NonceByteCount);
}
