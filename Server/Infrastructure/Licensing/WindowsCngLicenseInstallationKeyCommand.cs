using System;
using System.Security.Cryptography;
using System.Text.Json;
using Infrastructure.Provisioning;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Licensing;

/// <summary>
/// One-time local operator ceremony for a customer's license installation proof key.
/// Only public key material and non-secret identity metadata are written to stdout.
/// </summary>
public static class WindowsCngLicenseInstallationKeyCommand
{
    private const string CommandName = "--license-installation-key";
    private const string SoftwareConsentFlag = "--confirm-software-provider-risk";

    public static bool IsCommand(string[] args) =>
        args.Length > 0 && string.Equals(args[0], CommandName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The documented refusal of a software provider without consent; exit status 3.</summary>
    public static bool RefusesSoftwareProvider(string providerName, bool consented, TextWriter error)
    {
        if (providerName != WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName || consented)
            return false;

        error.WriteLine(
            "Key provisioning failed closed (software_provider_explicit_consent_required): no key was created. " +
            "Read the software-key risk in docs/KEY_PROTECTION_AUTO_SELECTION.md and run again with " +
            SoftwareConsentFlag + ".");
        return true;
    }

    public static int RunOnConsole(string[] args, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(configuration);

        var explicitSoftwareConsent = args.Length == 3 &&
            string.Equals(args[2], SoftwareConsentFlag, StringComparison.Ordinal);
        if (args.Length is < 2 or > 3 ||
            !string.Equals(args[1], "create", StringComparison.OrdinalIgnoreCase) ||
            (args.Length == 3 && !explicitSoftwareConsent))
        {
            Console.Error.WriteLine(
                "Usage: Server --license-installation-key create [--confirm-software-provider-risk]");
            return 2;
        }

        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("Customer license installation keys require Windows CNG.");
            return 2;
        }

        try
        {
            var options = configuration
                .GetSection(WindowsCngLicenseInstallationKeyOptions.SectionName)
                .Get<WindowsCngLicenseInstallationKeyOptions>()
                ?? new WindowsCngLicenseInstallationKeyOptions();
            var provisioning = configuration
                .GetSection(CustomerProvisioningSettings.SectionName)
                .Get<CustomerProvisioningSettings>()
                ?? new CustomerProvisioningSettings();

            if (string.IsNullOrWhiteSpace(provisioning.InstallationId))
            {
                Console.Error.WriteLine("License installation key provisioning failed closed (installation_id_missing).");
                return 2;
            }

            if (!options.MachineKey)
            {
                Console.Error.WriteLine("License installation key provisioning requires machine-scoped CNG storage.");
                return 2;
            }

            // Automatic key-protection selection (Licensing:KeyProtection): when the TPM provider is
            // the configured one and auto-selection is on, the TPM is attempted first. When the machine
            // has no usable TPM 2.0, the automatic decision falls back to the software provider WITHOUT
            // a confirmation flag (D-168): the selection reason code, this command's output metadata and
            // the later enrollment row record the decision, so an ordinary TPM-less installation is never
            // an operator-facing obstacle. The flag stays meaningful as the explicit override, and an
            // explicitly configured software provider (auto-selection off) keeps the pre-D-168
            // explicit-consent contract and is never created without the flag.
            var keyProtectionOptions = configuration
                .GetSection(Infrastructure.Licensing.KeyProtection.KeyProtectionOptions.SectionName)
                .Get<Infrastructure.Licensing.KeyProtection.KeyProtectionOptions>()
                ?? new Infrastructure.Licensing.KeyProtection.KeyProtectionOptions();
            var tpmFirst = keyProtectionOptions.Enabled && keyProtectionOptions.AutoSelectProvider &&
                options.ProviderName == WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName;
            string selectionReason;
            var creationOptions = options;
            if (tpmFirst)
            {
                // An existing versioned key is never a TPM failure (CodeRabbit round 4): a repeated
                // ceremony for the same installation and KeyVersion reuses the existing TPM key, so
                // the duplicate-name error is never misread as an unusable TPM and no software key is
                // created beside the healthy TPM key.
                var tpmKeyName = WindowsCngLicenseInstallationKeyProvisioner.GetKeyName(
                    provisioning.InstallationId, options.KeyVersion);
                var tpmKeyExists = OperatingSystem.IsWindows() && System.Security.Cryptography.CngKey.Exists(
                    tpmKeyName,
                    new System.Security.Cryptography.CngProvider(WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName),
                    options.MachineKey ? System.Security.Cryptography.CngKeyOpenOptions.MachineKey : System.Security.Cryptography.CngKeyOpenOptions.None);
                if (tpmKeyExists)
                {
                    var reused = WindowsCngLicenseInstallationKeyProvisioner.ReadExisting(
                        options, provisioning.InstallationId, softwareProviderRiskConsentRecorded: false);
                    Console.Out.WriteLine(JsonSerializer.Serialize(new
                    {
                        purpose = "license-installation-identity",
                        algorithm = "ECDSA-P256-SHA256",
                        installationId = provisioning.InstallationId,
                        keyId = reused.KeyId,
                        keyVersion = options.KeyVersion,
                        provider = reused.ProviderName,
                        assurance = reused.Assurance.ToString(),
                        softwareProviderRiskAccepted = reused.SoftwareProviderRiskAccepted,
                        publicKeyFingerprintSha256 = reused.PublicKeyFingerprint,
                        osInstallationMarkerSha256 = reused.OsInstallationMarkerDigest,
                        publicKeySubjectPublicKeyInfoBase64 = System.Convert.ToBase64String(
                            reused.PublicKeySubjectPublicKeyInfo),
                        selectionReason = Infrastructure.Licensing.KeyProtection.KeyProtectionReasonCodes.TpmOperational,
                        reused = true,
                        createdAtUtc = DateTimeOffset.UtcNow,
                    }, new JsonSerializerOptions { WriteIndented = true }));
                    return 0;
                }

                try
                {
                    var tpmCreated = WindowsCngLicenseInstallationKeyProvisioner.Create(
                        options, provisioning.InstallationId, confirmSoftwareProviderRisk: false);
                    Console.Out.WriteLine(JsonSerializer.Serialize(new
                    {
                        purpose = "license-installation-identity",
                        algorithm = "ECDSA-P256-SHA256",
                        installationId = provisioning.InstallationId,
                        keyId = tpmCreated.KeyId,
                        keyVersion = options.KeyVersion,
                        provider = tpmCreated.ProviderName,
                        assurance = tpmCreated.Assurance.ToString(),
                        softwareProviderRiskAccepted = tpmCreated.SoftwareProviderRiskAccepted,
                        publicKeyFingerprintSha256 = tpmCreated.PublicKeyFingerprint,
                        osInstallationMarkerSha256 = tpmCreated.OsInstallationMarkerDigest,
                        publicKeySubjectPublicKeyInfoBase64 = System.Convert.ToBase64String(
                            tpmCreated.PublicKeySubjectPublicKeyInfo),
                        selectionReason = Infrastructure.Licensing.KeyProtection.KeyProtectionReasonCodes.TpmOperational,
                        createdAtUtc = DateTimeOffset.UtcNow,
                    }, new JsonSerializerOptions { WriteIndented = true }));
                    return 0;
                }
                catch (Exception exception) when (exception is CryptographicException or
                    UnauthorizedAccessException or InvalidOperationException or
                    System.ComponentModel.Win32Exception)
                {
                    var tpmState = Infrastructure.Licensing.KeyProtection.Tpm2FailureClassification.ClassifyFailure(exception);
                    var tpmReasonCode = Infrastructure.Licensing.KeyProtection.KeyProtectionProviderSelector.TpmReasonCode(
                        new Infrastructure.Licensing.KeyProtection.Tpm2ProbeReport(
                            tpmState, null, null, false, null, null), allowVirtualTpm: false);
                    Console.Error.WriteLine(
                        "The TPM 2.0 provider is not usable ({0}); the automatic selection falls back to the software provider (D-168). ReasonCode={1}. The decision is recorded in this output and in the enrollment audit; no private key was exported.",
                        tpmState, tpmReasonCode);
                    creationOptions = new WindowsCngLicenseInstallationKeyOptions
                    {
                        ProviderName = WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
                        KeyVersion = options.KeyVersion,
                        MachineKey = options.MachineKey,
                    };
                    selectionReason = tpmReasonCode;
                }
            }
            else
            {
                selectionReason = explicitSoftwareConsent
                    ? "key_protection_explicit_software_consent"
                    : "key_protection_configured_provider";
            }

            // The explicit flag is still required when automatic selection is off (explicit provider choice).
            // Under the automatic D-168 fallback (TPM attempted first, then unusable) the same effective
            // consent that reaches Create also reaches this refusal check, so the documented no-flag
            // ceremony on a TPM-less machine actually creates the software key instead of exiting here.
            if (RefusesSoftwareProvider(creationOptions.ProviderName, explicitSoftwareConsent || tpmFirst, Console.Error))
                return 3;
            var created = WindowsCngLicenseInstallationKeyProvisioner.Create(
                creationOptions,
                provisioning.InstallationId,
                confirmSoftwareProviderRisk:
                    creationOptions.ProviderName == WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName &&
                    (explicitSoftwareConsent || tpmFirst));

            Console.Out.WriteLine(JsonSerializer.Serialize(new
            {
                purpose = "license-installation-identity",
                algorithm = "ECDSA-P256-SHA256",
                installationId = provisioning.InstallationId,
                keyId = created.KeyId,
                keyVersion = creationOptions.KeyVersion,
                provider = created.ProviderName,
                assurance = created.Assurance.ToString(),
                softwareProviderRiskAccepted = created.SoftwareProviderRiskAccepted,
                publicKeyFingerprintSha256 = created.PublicKeyFingerprint,
                osInstallationMarkerSha256 = created.OsInstallationMarkerDigest,
                publicKeySubjectPublicKeyInfoBase64 = System.Convert.ToBase64String(
                    created.PublicKeySubjectPublicKeyInfo),
                selectionReason = selectionReason,
                createdAtUtc = DateTimeOffset.UtcNow,
            }, new JsonSerializerOptions { WriteIndented = true }));

            return 0;
        }
        catch (Exception exception) when (exception is ArgumentException or
            CryptographicException or InvalidOperationException or
            UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Provider diagnostics may disclose machine/key-store details; expose only the exception type.
            Console.Error.WriteLine(
                "License installation key provisioning failed closed (" +
                exception.GetType().Name + "). No private key was exported.");
            return 1;
        }
    }
}
