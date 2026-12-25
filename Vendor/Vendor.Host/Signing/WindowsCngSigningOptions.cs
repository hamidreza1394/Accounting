using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;

namespace Faranou.Vendor.Host.Signing;

/// <summary>
/// Configuration for the D-107 SoftwareProtected Vendor signer backed by the Windows Certificate
/// Store and CNG. License and Provisioning/Amendment are the core purposes; the offline-revocation
/// purpose is optional but when configured signs with its own certificate (D-168 software-backed
/// default; the D-055 HSM-only policy was amended after documenting the trade-off, the trust set
/// stays independent). Omitting it keeps the pre-D-168 behaviour: revocation signing stays
/// unavailable and fails closed.
/// </summary>
public sealed class WindowsCngSigningOptions
{
    private static readonly Regex VersionedKeyIdPattern = new(
        "^[a-z0-9][a-z0-9-]{0,49}-v[1-9][0-9]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ThumbprintPattern = new(
        "^[0-9a-fA-F]{40}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Fixed assurance level of this provider; it never claims hardware assurance.</summary>
    public const string RequiredAssuranceLevel = "SoftwareProtected";

    /// <summary>
    /// True when every field required to use the certificate-store signer is present. An
    /// incomplete configuration is a normal fail-closed state (certificates not provisioned yet):
    /// the provider then reports Unavailable instead of throwing, so signing problems never
    /// crash the host or block the Vendor panel. The optional offline-revocation key does not
    /// affect readiness of the core purposes.
    /// </summary>
    public bool IsConfigured() =>
        !string.IsNullOrWhiteSpace(AssuranceLevel) &&
        !string.IsNullOrWhiteSpace(LicenseKey?.KeyId) &&
        !string.IsNullOrWhiteSpace(LicenseKey?.Thumbprint) &&
        !string.IsNullOrWhiteSpace(ProvisioningKey?.KeyId) &&
        !string.IsNullOrWhiteSpace(ProvisioningKey?.Thumbprint) &&
        (OperationalCommandKey is null ||
         (!string.IsNullOrWhiteSpace(OperationalCommandKey.KeyId) &&
          !string.IsNullOrWhiteSpace(OperationalCommandKey.Thumbprint)));

    public string AssuranceLevel { get; set; } = string.Empty;
    public string StoreLocation { get; set; } = "LocalMachine";
    public string StoreName { get; set; } = "My";
    public WindowsCngSigningKeyOptions LicenseKey { get; set; } = new();
    public WindowsCngSigningKeyOptions ProvisioningKey { get; set; } = new();
    public WindowsCngSigningKeyOptions? OperationalCommandKey { get; set; }

    /// <summary>
    /// Optional dedicated offline-revocation signing certificate (D-168). When absent, revocation
    /// signing stays unavailable (fail closed); when present it must be distinct from every other
    /// purpose so revocation trust can never be confused with license or package trust.
    /// </summary>
    public WindowsCngSigningKeyOptions? OfflineRevocationKey { get; set; }

    /// <summary>
    /// Validates non-secret configuration without exposing certificate material in exceptions or logs.
    /// Production requires the machine certificate store (MachineKey per D-107); non-Windows hosts
    /// must never enable this provider (D-107: no Linux signer is supported in the first version).
    /// Validates the shared rules, every core purpose AND the optional revocation entry when
    /// configured — use the scoped <see cref="ValidateCoreKeys"/>/
    /// <see cref="ValidateRevocationKey"/> at runtime so an unusable optional entry stops only its
    /// own purpose (CodeRabbit round 2).
    /// </summary>
    public void Validate(bool isProduction, bool isWindowsHost)
    {
        ValidateCoreKeys(isProduction, isWindowsHost);
        if (OfflineRevocationKey is not null)
            ValidateRevocationKey(isProduction, isWindowsHost);
    }

    /// <summary>
    /// Shared host/store/assurance rules of the D-107 signer (both scopes enforce them).
    /// </summary>
    private void ValidateShared(bool isProduction, bool isWindowsHost)
    {
        if (!isWindowsHost)
        {
            throw new InvalidOperationException(
                "The Windows CNG certificate-store signer requires a Windows host (D-107).");
        }

        if (!string.Equals(AssuranceLevel, RequiredAssuranceLevel, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Windows CNG signing assurance must be explicitly configured as SoftwareProtected.");
        }

        if (!string.Equals(StoreName, "My", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Windows CNG signing requires the personal certificate store (My).");
        }

        if (!string.Equals(StoreLocation, "LocalMachine", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(StoreLocation, "CurrentUser", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Windows CNG signing store location must be LocalMachine or CurrentUser.");
        }

        if (isProduction && !string.Equals(StoreLocation, "LocalMachine", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Production Windows CNG signing requires the LocalMachine (MachineKey) certificate store (D-107).");
        }
    }

    /// <summary>
    /// The license, provisioning and operational-command purposes only. The optional offline-
    /// revocation entry is deliberately OUT of scope: a malformed or colliding revocation entry
    /// stops exactly the revocation purpose and can never disable previously working core signing
    /// (CodeRabbit round 2 — configuration isolation matches the advertised purpose isolation).
    /// </summary>
    public void ValidateCoreKeys(bool isProduction, bool isWindowsHost)
    {
        ValidateShared(isProduction, isWindowsHost);

        ValidateKey(LicenseKey);
        ValidateKey(ProvisioningKey);

        if (string.Equals(LicenseKey.KeyId, ProvisioningKey.KeyId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("License and provisioning signing keys must have distinct versioned KeyIds.");
        }

        if (string.Equals(
                LicenseKey.Thumbprint,
                ProvisioningKey.Thumbprint,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("License and provisioning signing keys must use distinct certificates.");
        }

        if (OperationalCommandKey is not null)
        {
            ValidateKey(OperationalCommandKey);
            if (string.Equals(OperationalCommandKey.KeyId, LicenseKey.KeyId, StringComparison.Ordinal) ||
                string.Equals(OperationalCommandKey.KeyId, ProvisioningKey.KeyId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Operational command signing key must have a distinct versioned KeyId.");
            }

            if (string.Equals(OperationalCommandKey.Thumbprint, LicenseKey.Thumbprint, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(OperationalCommandKey.Thumbprint, ProvisioningKey.Thumbprint, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Operational command signing key must use a distinct certificate.");
            }
        }
    }

    /// <summary>
    /// The optional offline-revocation purpose only (D-168): when it is not configured there is
    /// nothing to enforce and core signing is unaffected; when it is configured it must be a valid
    /// versioned key, distinct by KeyId AND certificate from every configured purpose.
    /// </summary>
    public void ValidateRevocationKey(bool isProduction, bool isWindowsHost)
    {
        ValidateShared(isProduction, isWindowsHost);
        if (OfflineRevocationKey is null)
            return;

        ValidateKey(OfflineRevocationKey);
        var configured = new[] { LicenseKey, ProvisioningKey, OperationalCommandKey }
            .Where(item => item is not null)
            .ToArray();
        if (configured.Any(item => string.Equals(item!.KeyId, OfflineRevocationKey.KeyId, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("Offline revocation signing key must have a distinct versioned KeyId.");
        }

        if (configured.Any(item => string.Equals(
                item!.Thumbprint, OfflineRevocationKey.Thumbprint, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Offline revocation signing key must use a distinct certificate.");
        }
    }

    private void ValidateKey(WindowsCngSigningKeyOptions? key)
    {
        if (key is null)
        {
            throw new InvalidOperationException("Separate license and provisioning signing keys are required.");
        }

        if (key.KeyId is null || !VersionedKeyIdPattern.IsMatch(key.KeyId))
        {
            throw new InvalidOperationException(
                "Windows CNG signing KeyId must be a unique, versioned lower-case identifier.");
        }

        if (key.Thumbprint is null || !ThumbprintPattern.IsMatch(key.Thumbprint))
        {
            throw new InvalidOperationException("Windows CNG signing certificate thumbprint must be a 40-character hex value.");
        }
    }

    /// <summary>Thumbprint normalised for store lookups; input stays unmodified.</summary>
    public string ThumbprintNormalised(WindowsCngSigningKeyOptions key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key?.Thumbprint);
        return key.Thumbprint.ToUpperInvariant();
    }

    /// <summary>
    /// Security policy (D-107): Production may only run this signer on the approved LocalMachine
    /// (MachineKey) certificate store. Unlike configuration completeness (<see cref="IsConfigured"/>)
    /// and ordinary validity (<see cref="Validate"/>), a policy violation must stop startup and is
    /// never swallowed by the fail-closed handling — the host must not serve with a forbidden store.
    /// Missing or incomplete values stay tolerated here, so a not-yet-provisioned Production host
    /// still starts (fail-closed, signing unavailable) instead of crashing.
    /// </summary>
    public void EnsureEnvironmentAllowed(IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (environment.IsProduction() &&
            !string.Equals(StoreLocation, "LocalMachine", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Production Windows CNG signing policy (D-107) requires the LocalMachine (MachineKey) certificate store; the host must not serve with a forbidden store.");
        }
    }
}

/// <summary>Certificate selected for one signing purpose; identified by thumbprint and versioned KeyId.</summary>
public sealed class WindowsCngSigningKeyOptions
{
    public string KeyId { get; set; } = string.Empty;
    public string Thumbprint { get; set; } = string.Empty;
}
