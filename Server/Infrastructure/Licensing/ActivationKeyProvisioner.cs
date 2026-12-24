using System.Runtime.Versioning;
using System.Security.Cryptography;
using Infrastructure.Licensing.KeyProtection;
using Infrastructure.Provisioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing;

public sealed record ActivationKeyResult(
    bool Success,
    string? ErrorCode,
    string? AcknowledgementKeyId = null,
    string? AcknowledgementPublicKey = null,
    string? AcknowledgementProviderName = null);

/// <summary>
/// Creates the missing installation and acknowledgement keys during a first activation; it never replaces an
/// existing key. With <paramref name="createMissing"/> false (an installation identity row of any state exists)
/// nothing is created: only the public half of an existing acknowledgement key is read back.
/// </summary>
public interface IActivationKeyProvisioner
{
    ActivationKeyResult Ensure(string installationId, bool confirmSoftwareProviderRisk, bool createMissing = true);
}

public sealed class SoftwareKeyConsentRequiredException()
    : InvalidOperationException("A software key needs the operator's explicit consent.");

public sealed class WindowsCngActivationKeyProvisioner(
    IOptions<WindowsCngLicenseInstallationKeyOptions> licenseKeyOptions,
    IOptions<WindowsCngCustomerAcknowledgementSigningOptions> signingOptions,
    IOptions<KeyProtectionOptions> keyProtectionOptions,
    ILogger<WindowsCngActivationKeyProvisioner> logger) : IActivationKeyProvisioner
{
    public const string ConsentRequired = "software_provider_explicit_consent_required";

    /// <summary>
    /// The one place a key is created. A Software KSP key in place of an unusable TPM needs the operator's explicit
    /// consent (D-058, D-059 §18 for the installation identity; D-055 for the acknowledgement key): there is no
    /// automatic fallback.
    /// </summary>
    public static void CreateKey(
        bool softwareFallbackAvailable, bool consented, Action createConfigured, Action createSoftware)
    {
        try
        {
            createConfigured();
        }
        catch (Exception exception) when (softwareFallbackAvailable &&
            exception is CryptographicException or UnauthorizedAccessException or InvalidOperationException
                or System.ComponentModel.Win32Exception)
        {
            if (!consented)
                throw new SoftwareKeyConsentRequiredException();
            createSoftware();
        }
    }

    public ActivationKeyResult Ensure(string installationId, bool confirmSoftwareProviderRisk, bool createMissing = true)
    {
        // Nothing to create off Windows; identity enrollment stays fail-closed there.
        if (!OperatingSystem.IsWindows())
            return new ActivationKeyResult(true, null);

        try
        {
            if (createMissing)
                EnsureLicenseKey(installationId, confirmSoftwareProviderRisk);
            return EnsureAcknowledgementKey(installationId, confirmSoftwareProviderRisk, createMissing);
        }
        catch (SoftwareKeyConsentRequiredException)
        {
            logger.LogWarning("Activation needs explicit consent for a software key: no usable TPM.");
            return new ActivationKeyResult(false, ConsentRequired);
        }
        catch (Exception exception) when (exception is CryptographicException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or PlatformNotSupportedException)
        {
            logger.LogError("Activation key creation failed. ExceptionType={ExceptionType}.", exception.GetType().FullName);
            return new ActivationKeyResult(false, "installation_identity_key_unavailable");
        }
    }

    private bool AutoSelect => keyProtectionOptions.Value is { Enabled: true, AutoSelectProvider: true };

    [SupportedOSPlatform("windows")]
    private void EnsureLicenseKey(string installationId, bool confirmSoftwareProviderRisk)
    {
        var configured = licenseKeyOptions.Value;
        var software = new WindowsCngLicenseInstallationKeyOptions
        {
            ProviderName = WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
            KeyVersion = configured.KeyVersion,
            MachineKey = configured.MachineKey
        };
        var keyName = WindowsCngLicenseInstallationKeyProvisioner.GetKeyName(installationId, configured.KeyVersion);
        if (Exists(keyName, configured.ProviderName, configured.MachineKey) ||
            AutoSelect && Exists(keyName, software.ProviderName, configured.MachineKey))
            return;

        // An explicitly configured software provider needs the same consent.
        if (configured.ProviderName == WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName &&
            !confirmSoftwareProviderRisk)
            throw new SoftwareKeyConsentRequiredException();

        CreateKey(
            AutoSelect && configured.ProviderName == WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
            confirmSoftwareProviderRisk,
            () => WindowsCngLicenseInstallationKeyProvisioner.Create(configured, installationId, confirmSoftwareProviderRisk),
            () => WindowsCngLicenseInstallationKeyProvisioner.Create(software, installationId, confirmSoftwareProviderRisk));
    }

    [SupportedOSPlatform("windows")]
    private ActivationKeyResult EnsureAcknowledgementKey(
        string installationId, bool confirmSoftwareProviderRisk, bool createMissing)
    {
        var configured = signingOptions.Value;
        var keyName = WindowsCngCustomerAcknowledgementKeyProvisioner.GetKeyName(installationId, configured.KeyVersion);
        var keyId = WindowsCngCustomerAcknowledgementKeyProvisioner.GetKeyId(installationId, configured.KeyVersion);
        var provider = configured.ProviderName;
        var software = WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName;
        if (!Exists(keyName, provider, configured.MachineKey) && AutoSelect &&
            Exists(keyName, software, configured.MachineKey))
            provider = software;

        if (!Exists(keyName, provider, configured.MachineKey))
        {
            if (!createMissing)
                return new ActivationKeyResult(true, null);

            var options = new WindowsCngCustomerAcknowledgementSigningOptions
            {
                ProviderName = provider,
                KeyVersion = configured.KeyVersion,
                MachineKey = configured.MachineKey
            };
            // An explicitly configured software provider is itself the deployment's choice (D-055 appendix).
            CreateKey(
                AutoSelect && provider != software,
                confirmSoftwareProviderRisk,
                () => WindowsCngCustomerAcknowledgementKeyProvisioner.Create(options, installationId),
                () =>
                {
                    options.ProviderName = provider = software;
                    WindowsCngCustomerAcknowledgementKeyProvisioner.Create(options, installationId);
                });
        }

        using var key = CngKey.Open(keyName, new CngProvider(provider),
            configured.MachineKey ? CngKeyOpenOptions.MachineKey : CngKeyOpenOptions.None);
        WindowsCngCustomerAcknowledgementKeyProvisioner.EnsureKeyContract(key);
        using var signer = new ECDsaCng(key);
        return new ActivationKeyResult(
            true, null, keyId, System.Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo()), provider);
    }

    [SupportedOSPlatform("windows")]
    private static bool Exists(string keyName, string providerName, bool machineKey)
    {
        try
        {
            return CngKey.Exists(keyName, new CngProvider(providerName),
                machineKey ? CngKeyOpenOptions.MachineKey : CngKeyOpenOptions.None);
        }
        catch (CryptographicException) when (
            providerName == WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName)
        {
            // No usable TPM: "not there", so the software fallback of the caller still runs.
            return false;
        }
    }
}
