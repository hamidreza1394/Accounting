using System.Security.Cryptography;
using Data;
using Infrastructure.Provisioning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing.KeyProtection;

/// <summary>
/// Automatic central selection of the Windows CNG provider used for the installation identity
/// key. It wraps (never rewrites) the existing explicit Windows CNG provisioner:
///
/// - An already-enrolled installation identity row is authoritative: its provider is used and a
///   silently switching provider is impossible. An unavailable enrolled key is a distinct,
///   reportable error (<c>key_protection_enrolled_key_unavailable</c>).
/// - A fresh installation (no current identity row) is provisioned through the central ladder:
///   TPM 2.0 when really usable, otherwise Windows DPAPI + CNG, otherwise ACL/service-account
///   storage — without any manual customer configuration.
///
/// The software-provider consent argument is satisfied by the automatic selection decision
/// itself; the decision (reason code) is written to the diagnostics log and audited by the
/// enrollment row, so no manual customer toggle is needed.
/// </summary>
public sealed class AutoSelectingInstallationKeyMetadataProvider : ILocalInstallationKeyMetadataProvider
{
    private readonly DatabaseContext _database;
    private readonly WindowsCngLicenseInstallationKeyOptions _baseOptions;
    private readonly string _installationId;
    private readonly KeyProtectionProviderSelector _selector;
    private readonly IKeyProtectionRuntimeProber _prober;
    private readonly KeyProtectionOptions _keyProtectionOptions;
    private readonly string _storageDirectory;
    private readonly ILogger<AutoSelectingInstallationKeyMetadataProvider> _logger;

    public AutoSelectingInstallationKeyMetadataProvider(
        DatabaseContext database,
        IOptions<WindowsCngLicenseInstallationKeyOptions> baseOptions,
        IOptions<Infrastructure.Provisioning.CustomerProvisioningSettings> provisioningSettings,
        KeyProtectionProviderSelector selector,
        IKeyProtectionRuntimeProber prober,
        IOptions<KeyProtectionOptions> keyProtectionOptions,
        ILogger<AutoSelectingInstallationKeyMetadataProvider> logger)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _baseOptions = baseOptions.Value;
        _installationId = provisioningSettings.Value.InstallationId ?? string.Empty;
        _selector = selector ?? throw new ArgumentNullException(nameof(selector));
        _prober = prober ?? throw new ArgumentNullException(nameof(prober));
        _keyProtectionOptions = keyProtectionOptions.Value;
        _storageDirectory = DpapiProtectedRollbackAnchor.ResolveStorageDirectory(
            keyProtectionOptions.Value.KeyStorageDirectory, null);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public WindowsCngLicenseInstallationKeyProvisioningResult ReadExisting(
        string installationId,
        bool softwareProviderRiskConsentRecorded)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows CNG installation keys are unavailable on this platform.");
        }

        // 1) Follow the enrolled identity: migration is controlled, never silent.
        var current = ReadCurrentIdentityRow(installationId);
        if (current is not null)
        {
            var options = BuildOptionsForProvider(current.ProviderName, _baseOptions);
            var durableSoftwareConsent =
                string.Equals(current.AssuranceLevel, Domain.InstallationIdentity.AssuranceSoftwareProtected, StringComparison.Ordinal) &&
                current.SoftwareProviderRiskAcceptedAtUtc.HasValue;
            try
            {
                return WindowsCngLicenseInstallationKeyProvisioner.ReadExisting(options, installationId, durableSoftwareConsent);
            }
            catch (Exception exception) when (exception is CryptographicException or
                UnauthorizedAccessException or InvalidOperationException or ArgumentException or
                PlatformNotSupportedException)
            {
                _logger.LogError(
                    "The enrolled installation identity key is unavailable. ProviderName={ProviderName} KeyVersion={KeyVersion} ExceptionType={ExceptionType} HResult=0x{HResult:X8}. Recovery requires the explicit installation-key ceremony; no key is replaced automatically.",
                    current.ProviderName, current.KeyVersion, exception.GetType().Name, exception.HResult);
                throw new CryptographicException("key_protection_enrolled_key_unavailable", exception);
            }
        }

        // 2) Fresh installation: the central selection ladder decides the provider.
        var selection = SelectAutomatically(installationId);
        if (selection is null || !selection.IsUsable)
        {
            _logger.LogError(
                "Automatic key-protection selection failed closed. ReasonCode={ReasonCode}. No provider was selected and no key was created.",
                selection?.ReasonCode ?? KeyProtectionReasonCodes.Unavailable);
            throw new CryptographicException(
                selection?.ReasonCode ?? KeyProtectionReasonCodes.Unavailable);
        }

        _logger.LogInformation(
            "Automatic key-protection selection completed. {Selection} Tpm={TpmReport} Dpapi={DpapiReport} Cng={CngReport} ServiceAccount={ServiceAccountReport}",
            selection.ToString(), selection.Tpm.ToString(), selection.Dpapi.ToString(),
            selection.Cng.ToString(), selection.ServiceAccount.ToString());

        var selectedOptions = BuildOptionsForProvider(selection.ProviderName!, _baseOptions);
        try
        {
            // The automatic decision is the recorded consent for software protection; the reason
            // code above and the enrollment audit row keep the decision traceable.
            return WindowsCngLicenseInstallationKeyProvisioner.ReadExisting(
                selectedOptions, installationId,
                selectedOptions.ProviderName == WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName);
        }
        catch (Exception exception) when (exception is CryptographicException or
            UnauthorizedAccessException or InvalidOperationException or ArgumentException or
            PlatformNotSupportedException)
        {
            _logger.LogError(
                "The selected installation identity key is unavailable after automatic selection. Method={Method} ReasonCode={ReasonCode} ExceptionType={ExceptionType} HResult=0x{HResult:X8}.",
                selection.Method, selection.ReasonCode, exception.GetType().Name, exception.HResult);
            throw new CryptographicException(selection.ReasonCode, exception);
        }
    }

    internal Domain.InstallationIdentity? ReadCurrentIdentityRow(string installationId)
    {
        try
        {
            return _database.InstallationIdentities
                .AsNoTracking()
                .Where(item => item.InstallationId == installationId &&
                               item.State == Domain.InstallationIdentity.StateCurrent)
                .OrderByDescending(item => item.KeyVersion)
                .FirstOrDefault();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The identity row could not be read (database unavailable): fail closed with a
            // distinct reason instead of silently choosing a fresh provider.
            _logger.LogError(
                "The current installation identity row could not be read. ExceptionType={ExceptionType}.",
                exception.GetType().Name);
            throw new CryptographicException("key_protection_identity_row_unavailable", exception);
        }
    }

    private Infrastructure.Licensing.KeyProtection.KeyProtectionSelection SelectAutomatically(string installationId)
    {
        var providers = KeyProtectionProviderCatalog.CreateProviders(_prober, installationId, _storageDirectory);
        var (tpm, dpapi, cng, serviceAccount) =
            KeyProtectionProviderCatalog.ProbeAllAsync(providers).GetAwaiter().GetResult();

        return _selector.Select(tpm, dpapi, cng, serviceAccount,
            allowVirtualTpm: _keyProtectionOptions.AllowVirtualTpm,
            selectedAtUtc: DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Builds the explicit CNG options for one approved provider name (pure, testable). The
    /// unknown names are rejected; key version and machine-key scope come from the configuration.
    /// </summary>
    internal static WindowsCngLicenseInstallationKeyOptions BuildOptionsForProvider(
        string providerName,
        WindowsCngLicenseInstallationKeyOptions baseOptions)
    {
        ArgumentNullException.ThrowIfNull(baseOptions);
        if (providerName != WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName &&
            providerName != WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName)
        {
            throw new InvalidOperationException("The installation identity provider name is not approved.");
        }

        return new WindowsCngLicenseInstallationKeyOptions
        {
            ProviderName = providerName,
            KeyVersion = baseOptions.KeyVersion,
            MachineKey = baseOptions.MachineKey,
        };
    }
}
