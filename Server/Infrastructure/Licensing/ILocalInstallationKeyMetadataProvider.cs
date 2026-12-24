namespace Infrastructure.Licensing;

public interface ILocalInstallationKeyMetadataProvider
{
    Task<WindowsCngLicenseInstallationKeyProvisioningResult> ReadExistingAsync(
        string installationId,
        bool softwareProviderRiskConsentRecorded,
        CancellationToken cancellationToken = default);
}

/// <summary>Reads metadata from the explicitly configured Windows CNG key; it never creates keys.</summary>
public sealed class WindowsCngLocalInstallationKeyMetadataProvider(
    Microsoft.Extensions.Options.IOptions<WindowsCngLicenseInstallationKeyOptions> options)
    : ILocalInstallationKeyMetadataProvider
{
    private readonly WindowsCngLicenseInstallationKeyOptions _options = options.Value;

    public Task<WindowsCngLicenseInstallationKeyProvisioningResult> ReadExistingAsync(
        string installationId,
        bool softwareProviderRiskConsentRecorded,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Windows CNG installation keys are unavailable on this platform.");

        return Task.FromResult(WindowsCngLicenseInstallationKeyProvisioner.ReadExisting(
            _options,
            installationId,
            softwareProviderRiskConsentRecorded));
    }
}
