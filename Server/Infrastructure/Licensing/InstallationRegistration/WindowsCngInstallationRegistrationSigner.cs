using System.Runtime.Versioning;

namespace Infrastructure.Licensing.InstallationRegistration;

/// <summary>
/// Production signer for the installation registration request: it delegates to the existing
/// Windows CNG installation-key provisioner, so the request is signed by exactly the enrolled
/// non-exportable key (TPM 2.0 or the automatically selected software KSP). It never creates,
/// replaces or exports a private key and fails closed on non-Windows platforms.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsCngInstallationRegistrationSigner : IInstallationRegistrationSigner
{
    public byte[] SignCanonicalRequest(
        string installationId,
        WindowsCngLicenseInstallationKeyOptions options,
        ReadOnlyMemory<byte> canonicalRequestBytes,
        bool softwareProviderRiskConsentRecorded)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Windows CNG installation registration signing requires Windows.");

        return WindowsCngLicenseInstallationKeyProvisioner.SignCanonicalPayload(
            options,
            installationId,
            canonicalRequestBytes.Span,
            softwareProviderRiskConsentRecorded);
    }
}
