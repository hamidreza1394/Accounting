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

            // Automatic key-protection selection (Licensing:KeyProtection): without the explicit
            // software consent flag the TPM provider is attempted first; when the machine has no
            // usable TPM 2.0, the approved software provider is selected automatically and the
            // decision (reason code) is reported. The explicit flag keeps the old behaviour.
            string selectionReason;
            var automaticSoftwareSelection = false;
            var creationOptions = options;
            if (explicitSoftwareConsent)
            {
                selectionReason = "key_protection_explicit_software_consent";
            }
            else
            {
                var keyProtectionOptions = configuration
                    .GetSection(Infrastructure.Licensing.KeyProtection.KeyProtectionOptions.SectionName)
                    .Get<Infrastructure.Licensing.KeyProtection.KeyProtectionOptions>()
                    ?? new Infrastructure.Licensing.KeyProtection.KeyProtectionOptions();
                // The TPM-first attempt only applies when the TPM provider is the configured one.
                // An explicitly configured software provider keeps the pre-existing explicit-consent
                // contract below and is never silently created without it.
                if (keyProtectionOptions.Enabled && keyProtectionOptions.AutoSelectProvider &&
                    options.ProviderName == WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName)
                {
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
                            "The TPM 2.0 provider is not usable ({0}); selecting the software provider automatically. ReasonCode={1}. No private key was exported.",
                            tpmState, tpmReasonCode);
                        creationOptions = new WindowsCngLicenseInstallationKeyOptions
                        {
                            ProviderName = WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
                            KeyVersion = options.KeyVersion,
                            MachineKey = options.MachineKey,
                        };
                        selectionReason = tpmReasonCode;
                        automaticSoftwareSelection = true;
                    }
                }
                else
                {
                    selectionReason = "key_protection_configured_provider";
                }
            }

            // The automatic selection decision carries the software consent (it is reported in
            // selectionReason and audited by the enrollment row); the explicit flag keeps the old
            // configured-provider contract unchanged.
            var created = WindowsCngLicenseInstallationKeyProvisioner.Create(
                creationOptions,
                provisioning.InstallationId,
                confirmSoftwareProviderRisk:
                    creationOptions.ProviderName == WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName &&
                    (automaticSoftwareSelection || explicitSoftwareConsent));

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
