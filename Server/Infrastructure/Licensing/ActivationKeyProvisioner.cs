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
    Task<ActivationKeyResult> EnsureAsync(
        string installationId, bool confirmSoftwareProviderRisk, bool createMissing = true,
        CancellationToken cancellationToken = default);
}

public sealed class SoftwareKeyConsentRequiredException()
    : InvalidOperationException("A software key needs the operator's explicit consent.");

/// <summary>
/// The activation-time key provisioner. Which CNG provider holds the keys is decided exactly once, by the same
/// central selection the identity enrollment follows afterwards (<see cref="KeyProtectionProviderSelector"/>,
/// including the virtual-TPM policy): a key is never created in a provider the enrollment would not look at.
/// With automatic selection, the decision itself is the auditable software-consent record (D-168): the reason
/// code and the enrollment row document a software key, so the normal TPM-less installation needs no extra
/// confirmation. A manually configured (non-automatic) software provider still needs the explicit consent of
/// the activation request (D-058, D-059 §18, D-055, D-166 §software keys; amended by D-168).
/// </summary>
public sealed class WindowsCngActivationKeyProvisioner(
    IOptions<WindowsCngLicenseInstallationKeyOptions> licenseKeyOptions,
    IOptions<WindowsCngCustomerAcknowledgementSigningOptions> signingOptions,
    IOptions<KeyProtectionOptions> keyProtectionOptions,
    KeyProtectionProviderSelector selector,
    IKeyProtectionRuntimeProber prober,
    ILogger<WindowsCngActivationKeyProvisioner> logger) : IActivationKeyProvisioner
{
    public const string ConsentRequired = "software_provider_explicit_consent_required";

    /// <summary>
    /// The one provider decision, pure and testable without Windows. With automatic selection the central
    /// ladder result is binding: a usable (non-virtual) TPM is used as it is, and the automatic decision to
    /// fall back to the software provider is itself the recorded consent (D-168), so no TPM-less installation
    /// is blocked on a confirmation. An unusable ladder still fails closed with its reason code. Without
    /// automatic selection the configured provider is used, with the explicit-consent rule for the software
    /// provider. There is no second, silent fallback after the decision: a failing provider is reported,
    /// never replaced.
    /// </summary>
    public static string ResolveProvider(
        bool autoSelect, string configuredProvider, KeyProtectionSelection? selection, bool consented)
    {
        string provider;
        if (autoSelect)
        {
            if (selection is null || !selection.IsUsable || string.IsNullOrWhiteSpace(selection.ProviderName))
                throw new CryptographicException(selection?.ReasonCode ?? KeyProtectionReasonCodes.Unavailable);
            provider = selection.ProviderName;
        }
        else
        {
            provider = configuredProvider;
        }

        if (provider == WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName && !consented && !autoSelect)
            throw new SoftwareKeyConsentRequiredException();
        return provider;
    }

    /// <summary>
    /// The acknowledgement key is a second, independent key: with automatic selection it follows the selected
    /// provider (whose software decision is the recorded consent, D-168), otherwise its own configured one, and a
    /// manually configured software one still needs the explicit consent of the activation request (D-166 §
    /// software keys; amended by D-168).
    /// </summary>
    public static bool ConfiguredSoftwareKeyNeedsConsent(
        bool autoSelect, string licenseProvider, string acknowledgementProvider) =>
        // Automatic selection ignores both configured providers; the selected one is only known after probing, and
        // activation then answers with the consent-required code.
        !autoSelect &&
        (licenseProvider == WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName ||
         acknowledgementProvider == WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName);

    /// <summary>The acknowledgement key's provider, refused when it is a software provider without consent.</summary>
    public static string ResolveAcknowledgementProvider(
        bool autoSelect, string configuredProvider, string selectedProvider, bool consented)
    {
        var provider = autoSelect ? selectedProvider : configuredProvider;
        if (provider == WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName && !consented && !autoSelect)
            throw new SoftwareKeyConsentRequiredException();
        return provider;
    }

    public async Task<ActivationKeyResult> EnsureAsync(
        string installationId, bool confirmSoftwareProviderRisk, bool createMissing = true,
        CancellationToken cancellationToken = default)
    {
        // Nothing to create off Windows; identity enrollment stays fail-closed there.
        if (!OperatingSystem.IsWindows())
            return new ActivationKeyResult(true, null);

        try
        {
            if (!createMissing)
                return ReadAcknowledgementKey(installationId);

            // Both providers and their consent are decided before the first key is created: a refusal leaves nothing.
            var provider = await SelectProviderAsync(installationId, confirmSoftwareProviderRisk, cancellationToken);
            // D-168: an automatic selection that lands on the software provider is the auditable consent record
            // itself; the explicit request flag remains required only for a manually configured software provider.
            var softwareConsentRecorded = confirmSoftwareProviderRisk ||
                (AutoSelect && provider == WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName);
            var acknowledgementProvider = ResolveAcknowledgementProvider(
                AutoSelect, signingOptions.Value.ProviderName, provider, softwareConsentRecorded);
            EnsureLicenseKey(installationId, provider, softwareConsentRecorded);
            return EnsureAcknowledgementKey(installationId, acknowledgementProvider);
        }
        catch (SoftwareKeyConsentRequiredException)
        {
            logger.LogWarning("Activation needs explicit consent for a software key: no usable TPM.");
            return new ActivationKeyResult(false, ConsentRequired);
        }
        catch (Exception exception) when (exception is CryptographicException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or PlatformNotSupportedException or
            System.ComponentModel.Win32Exception)
        {
            logger.LogError(
                "Activation key creation failed. ExceptionType={ExceptionType} Detail={Detail}.",
                exception.GetType().FullName, exception is CryptographicException ? exception.Message : "-");
            return new ActivationKeyResult(false, "installation_identity_key_unavailable");
        }
    }

    private bool AutoSelect => keyProtectionOptions.Value is { Enabled: true, AutoSelectProvider: true };

    /// <summary>Probes and decides the installation-key provider; creates nothing.</summary>
    public async Task<string> SelectProviderAsync(
        string installationId, bool confirmSoftwareProviderRisk, CancellationToken cancellationToken)
    {
        KeyProtectionSelection? selection = null;
        if (AutoSelect)
        {
            // The very same probes, selector and options the identity enrollment uses for a fresh installation
            // (AutoSelectingInstallationKeyMetadataProvider), so both arrive at one provider.
            var providers = KeyProtectionProviderCatalog.CreateProviders(
                prober, installationId, KeyProtectionProviderCatalog.ResolveStorageDirectory(keyProtectionOptions));
            var (tpm, dpapi, cng, serviceAccount) =
                await KeyProtectionProviderCatalog.ProbeAllAsync(providers, cancellationToken);
            selection = selector.Select(tpm, dpapi, cng, serviceAccount,
                allowVirtualTpm: keyProtectionOptions.Value.AllowVirtualTpm,
                selectedAtUtc: DateTimeOffset.UtcNow);
            logger.LogInformation(
                "Activation key-protection selection completed. {Selection} Tpm={TpmReport}",
                selection.ToString(), selection.Tpm.ToString());
        }

        return ResolveProvider(AutoSelect, licenseKeyOptions.Value.ProviderName, selection, confirmSoftwareProviderRisk);
    }

    [SupportedOSPlatform("windows")]
    private void EnsureLicenseKey(string installationId, string provider, bool confirmSoftwareProviderRisk)
    {
        var configured = licenseKeyOptions.Value;
        var options = provider == configured.ProviderName
            ? configured
            : new WindowsCngLicenseInstallationKeyOptions
            {
                ProviderName = provider,
                KeyVersion = configured.KeyVersion,
                MachineKey = configured.MachineKey
            };
        var keyName = WindowsCngLicenseInstallationKeyProvisioner.GetKeyName(installationId, options.KeyVersion);
        if (Exists(keyName, provider, options.MachineKey))
            return;

        WindowsCngLicenseInstallationKeyProvisioner.Create(options, installationId, confirmSoftwareProviderRisk);
    }

    /// <summary>
    /// The acknowledgement key in the provider <see cref="ResolveAcknowledgementProvider"/> allowed.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private ActivationKeyResult EnsureAcknowledgementKey(string installationId, string provider)
    {
        var configured = signingOptions.Value;
        var keyName = WindowsCngCustomerAcknowledgementKeyProvisioner.GetKeyName(installationId, configured.KeyVersion);
        if (!Exists(keyName, provider, configured.MachineKey))
        {
            WindowsCngCustomerAcknowledgementKeyProvisioner.Create(new WindowsCngCustomerAcknowledgementSigningOptions
            {
                ProviderName = provider,
                KeyVersion = configured.KeyVersion,
                MachineKey = configured.MachineKey
            }, installationId);
        }

        // Proven to sign BEFORE the installation binding is written: a key that opens but cannot sign would
        // otherwise only surface in the acknowledgement signer check, after the binding exists.
        return ReadAcknowledgementKey(installationId, provider, probeSigning: true)
            ?? throw new CryptographicException("The acknowledgement key was not found after it was created.");
    }

    /// <summary>
    /// Read-back for an installation that already has an identity row: the consent for a software key is recorded
    /// there, so the key is only looked up — first in the acknowledgement provider the binding/configuration names,
    /// then (automatic selection) in the other approved provider. Nothing is created.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private ActivationKeyResult ReadAcknowledgementKey(string installationId)
    {
        var configured = signingOptions.Value.ProviderName;
        var candidates = new List<string> { configured };
        if (AutoSelect)
        {
            foreach (var name in new[]
                     {
                         WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                         WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName
                     })
            {
                if (name != configured)
                    candidates.Add(name);
            }
        }

        foreach (var provider in candidates)
        {
            if (ReadAcknowledgementKey(installationId, provider, probeSigning: false) is { } result)
                return result;
        }

        return new ActivationKeyResult(true, null);
    }

    [SupportedOSPlatform("windows")]
    private ActivationKeyResult? ReadAcknowledgementKey(string installationId, string provider, bool probeSigning)
    {
        var configured = signingOptions.Value;
        var keyName = WindowsCngCustomerAcknowledgementKeyProvisioner.GetKeyName(installationId, configured.KeyVersion);
        if (!Exists(keyName, provider, configured.MachineKey))
            return null;

        using var key = CngKey.Open(keyName, new CngProvider(provider),
            configured.MachineKey ? CngKeyOpenOptions.MachineKey : CngKeyOpenOptions.None);
        WindowsCngCustomerAcknowledgementKeyProvisioner.EnsureKeyContract(key);
        using var signer = new ECDsaCng(key);
        var publicKey = signer.ExportSubjectPublicKeyInfo();
        if (probeSigning)
        {
            var probe = RandomNumberGenerator.GetBytes(32);
            var signature = signer.SignData(probe, HashAlgorithmName.SHA256);
            using var verifier = ECDsa.Create();
            verifier.ImportSubjectPublicKeyInfo(publicKey, out _);
            if (!verifier.VerifyData(probe, signature, HashAlgorithmName.SHA256))
                throw new CryptographicException("The acknowledgement key does not verify its own signature.");
        }

        return new ActivationKeyResult(
            true, null,
            WindowsCngCustomerAcknowledgementKeyProvisioner.GetKeyId(installationId, configured.KeyVersion),
            System.Convert.ToBase64String(publicKey),
            provider);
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
            // No usable TPM: "not there"; the following create reports the real failure.
            return false;
        }
    }
}
