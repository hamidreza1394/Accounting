using System.Security.Cryptography;
using System.Runtime.Versioning;
using Faranou.Licensing.Contracts;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing;

public enum InstallationIdentityProofStatus
{
    Valid = 1,
    InstallationChanged = 2,
    Unavailable = 3
}

public interface IInstallationIdentityProofVerifier
{
    Task<InstallationIdentityProofStatus> VerifyAsync(
        Domain.InstallationIdentity identity,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Revalidates the current Windows OS marker and proves possession of the already-provisioned
/// non-exportable CNG installation key. It never creates or repairs a missing key.
/// </summary>
public sealed class WindowsCngLicenseInstallationIdentityProofVerifier
    : IInstallationIdentityProofVerifier
{
    private readonly WindowsCngLicenseInstallationKeyOptions _options;

    public WindowsCngLicenseInstallationIdentityProofVerifier(
        IOptions<WindowsCngLicenseInstallationKeyOptions> options)
    {
        _options = options.Value;
    }

    public Task<InstallationIdentityProofStatus> VerifyAsync(
        Domain.InstallationIdentity identity,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        cancellationToken.ThrowIfCancellationRequested();

        if (!OperatingSystem.IsWindows())
            return Task.FromResult(InstallationIdentityProofStatus.Unavailable);

        try
        {
            return Task.FromResult(VerifyWindows(identity));
        }
        catch (Exception exception) when (exception is CryptographicException or
            UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or FormatException or PlatformNotSupportedException)
        {
            return Task.FromResult(InstallationIdentityProofStatus.Unavailable);
        }
    }

    /// <summary>
    /// Derives the effective CNG options from the enrolled identity row: the row's provider name
    /// is authoritative (automatic selection / controlled migration), while the key version and
    /// the machine-key scope stay under the deployment configuration. Unknown provider names are
    /// never accepted: the configured options (and the mismatch rejection) stay in effect.
    /// </summary>
    internal static WindowsCngLicenseInstallationKeyOptions DeriveEffectiveOptions(
        Domain.InstallationIdentity identity,
        WindowsCngLicenseInstallationKeyOptions configuredOptions)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(configuredOptions);

        var effectiveProviderName = identity.ProviderName switch
        {
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName =>
                WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
            WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName =>
                WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
            _ => configuredOptions.ProviderName,
        };

        return new WindowsCngLicenseInstallationKeyOptions
        {
            ProviderName = effectiveProviderName,
            KeyVersion = configuredOptions.KeyVersion,
            MachineKey = configuredOptions.MachineKey,
        };
    }

    [SupportedOSPlatform("windows")]
    private InstallationIdentityProofStatus VerifyWindows(Domain.InstallationIdentity identity)
    {
        var currentOsMarker = WindowsCngLicenseInstallationKeyProvisioner.GetOsInstallationMarkerDigest();
        if (!string.Equals(currentOsMarker, identity.OsInstallationMarkerDigest, StringComparison.Ordinal))
            return InstallationIdentityProofStatus.InstallationChanged;

        // The enrolled identity row is authoritative for its provider (automatic key-protection
        // selection and controlled TPM↔software migration): the effective CNG options follow the
        // row's provider name. Unknown provider names keep the configured options and therefore
        // the provider-name mismatch rejection below; no row is ever rewritten here.
        var effectiveOptions = DeriveEffectiveOptions(identity, _options);

        var softwareConsentRecorded =
            identity.AssuranceLevel == Domain.InstallationIdentity.AssuranceSoftwareProtected &&
            identity.SoftwareProviderRiskAcceptedAtUtc.HasValue &&
            !string.IsNullOrWhiteSpace(identity.SoftwareProviderRiskAcceptedBy);

        if (identity.AssuranceLevel == Domain.InstallationIdentity.AssuranceHardwareTpm &&
            effectiveOptions.ProviderName != WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName)
            return InstallationIdentityProofStatus.Unavailable;

        if (identity.AssuranceLevel == Domain.InstallationIdentity.AssuranceSoftwareProtected &&
            (effectiveOptions.ProviderName != WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName ||
             !softwareConsentRecorded))
            return InstallationIdentityProofStatus.Unavailable;

        if (identity.AssuranceLevel is not (
            Domain.InstallationIdentity.AssuranceHardwareTpm or
            Domain.InstallationIdentity.AssuranceSoftwareProtected) ||
            identity.ProviderName != effectiveOptions.ProviderName ||
            identity.KeyVersion != effectiveOptions.KeyVersion ||
            !effectiveOptions.MachineKey)
            return InstallationIdentityProofStatus.Unavailable;

        var metadata = WindowsCngLicenseInstallationKeyProvisioner.ReadExisting(
            effectiveOptions,
            identity.InstallationId,
            softwareConsentRecorded);

        if (!string.Equals(metadata.KeyId, identity.KeyId, StringComparison.Ordinal) ||
            !string.Equals(metadata.ProviderName, identity.ProviderName, StringComparison.Ordinal) ||
            !string.Equals(metadata.Assurance.ToString(), identity.AssuranceLevel, StringComparison.Ordinal) ||
            !string.Equals(metadata.PublicKeyFingerprint, identity.PublicKeyFingerprint, StringComparison.Ordinal) ||
            !string.Equals(metadata.OsInstallationMarkerDigest, identity.OsInstallationMarkerDigest, StringComparison.Ordinal) ||
            !CryptographicOperations.FixedTimeEquals(
                metadata.PublicKeySubjectPublicKeyInfo,
                System.Convert.FromBase64String(identity.PublicKeySubjectPublicKeyInfoBase64)))
            return InstallationIdentityProofStatus.InstallationChanged;

        var challenge = RandomNumberGenerator.GetBytes(32);
        var signature = WindowsCngLicenseInstallationKeyProvisioner.SignChallenge(
            effectiveOptions,
            identity.InstallationId,
            challenge,
            softwareConsentRecorded);

        var storedPublicKey = System.Convert.FromBase64String(identity.PublicKeySubjectPublicKeyInfoBase64);
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(storedPublicKey, out var bytesRead);
        if (bytesRead != storedPublicKey.Length ||
            !verifier.VerifyData(
                challenge,
                signature,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            return InstallationIdentityProofStatus.Unavailable;

        return InstallationIdentityProofStatus.Valid;
    }
}
