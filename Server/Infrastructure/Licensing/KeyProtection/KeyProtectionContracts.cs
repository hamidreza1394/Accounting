using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing.KeyProtection;

/// <summary>
/// The local key-protection method selected for this installation. The selection ladder is
/// TPM 2.0 → Windows DPAPI + Windows CNG → ACL-restricted storage under the dedicated
/// Windows service account. The runtime gate, license signature validation and trust stores
/// are deliberately outside this abstraction and never change with the selected method.
/// </summary>
public enum KeyProtectionMethod
{
    /// <summary>TPM 2.0-backed non-exportable CNG key (Microsoft Platform Crypto Provider).</summary>
    Tpm2Cng = 1,

    /// <summary>Windows DPAPI-protected local key state combined with Windows CNG software keys.</summary>
    DpapiCng = 2,

    /// <summary>ACL-restricted local key storage protected by the dedicated Windows service account.</summary>
    AclServiceAccount = 3,
}

/// <summary>
/// Disaggregated TPM 2.0 availability. An access error must never be reported as an absent TPM
/// and vice versa: the reportable state drives the fallback reason in diagnostics.
/// </summary>
public enum TpmAvailabilityState
{
    /// <summary>The TPM 2.0 is present, ready and a protected key was practically created and used.</summary>
    Operational = 0,

    /// <summary>No TPM device exists on this machine.</summary>
    Absent = 1,

    /// <summary>A TPM exists but is disabled (firmware/BIOS or TBS cannot serve it).</summary>
    Disabled = 2,

    /// <summary>A TPM exists but is not ready (provisioning incomplete, self-test pending).</summary>
    NotReady = 3,

    /// <summary>Access to the TPM or its key storage was denied; the TPM itself may be fine.</summary>
    AccessDenied = 4,

    /// <summary>A TPM exists but lacks a required capability (for example it is not TPM 2.0).</summary>
    Unsupported = 5,

    /// <summary>An unexpected TPM or driver failure occurred; never mislabelled as Absent.</summary>
    OperationalFailure = 6,
}

/// <summary>Public, secret-free TPM probe result. Only exception types and error codes are kept.</summary>
public sealed record Tpm2ProbeReport(
    TpmAvailabilityState State,
    string? ManufacturerIdText,
    string? SpecVersion,
    bool IsVirtual,
    string? FailureReasonCode,
    string? FailureDetail)
{
    /// <summary>Metadata-only text for logs; never contains key material or secret state.</summary>
    public override string ToString() =>
        $"Tpm2ProbeReport {{ State = {State}, Manufacturer = {ManufacturerIdText ?? "-"}, SpecVersion = {SpecVersion ?? "-"}, IsVirtual = {IsVirtual}, FailureReasonCode = {FailureReasonCode ?? "-"} }}";
}

/// <summary>Public, secret-free DPAPI usability report for the local key storage.</summary>
public sealed record DpapiProbeReport(
    bool IsUsable,
    string? FailureReasonCode,
    string? FailureDetail)
{
    public override string ToString() =>
        $"DpapiProbeReport {{ IsUsable = {IsUsable}, FailureReasonCode = {FailureReasonCode ?? "-"} }}";
}

/// <summary>Public, secret-free Windows CNG software KSP usability report.</summary>
public sealed record CngSoftwareKspProbeReport(
    bool IsUsable,
    string? FailureReasonCode,
    string? FailureDetail)
{
    public override string ToString() =>
        $"CngSoftwareKspProbeReport {{ IsUsable = {IsUsable}, FailureReasonCode = {FailureReasonCode ?? "-"} }}";
}

/// <summary>Public, secret-free report of the service-account and ACL protection state.</summary>
public sealed record ServiceAccountProtectionReport(
    bool IsDedicatedServiceAccount,
    bool KeyStorageDirectoryUsable,
    string? FailureReasonCode,
    string? FailureDetail)
{
    public override string ToString() =>
        $"ServiceAccountProtectionReport {{ IsDedicatedServiceAccount = {IsDedicatedServiceAccount}, KeyStorageDirectoryUsable = {KeyStorageDirectoryUsable}, FailureReasonCode = {FailureReasonCode ?? "-"} }}";
}

/// <summary>
/// The central, stable selection decision. It is deterministic for the same probe reports and
/// always carries a reportable reason code, including when nothing is usable (fail closed).
/// </summary>
public sealed record KeyProtectionSelection(
    bool IsUsable,
    KeyProtectionMethod? Method,
    string? ProviderName,
    string ReasonCode,
    Tpm2ProbeReport Tpm,
    DpapiProbeReport Dpapi,
    CngSoftwareKspProbeReport Cng,
    ServiceAccountProtectionReport ServiceAccount,
    DateTimeOffset SelectedAtUtc)
{
    /// <summary>Metadata-only text for logs; never contains key material or secret state.</summary>
    public override string ToString() =>
        $"KeyProtectionSelection {{ IsUsable = {IsUsable}, Method = {Method?.ToString() ?? "None"}, ProviderName = {ProviderName ?? "-"}, ReasonCode = {ReasonCode} }}";
}

/// <summary>Stable reason codes reported by the selector and the diagnostics log.</summary>
public static class KeyProtectionReasonCodes
{
    public const string TpmOperational = "key_protection_tpm_operational";
    public const string TpmVirtualRejected = "key_protection_tpm_virtual_rejected";
    public const string TpmAbsent = "key_protection_tpm_absent";
    public const string TpmDisabled = "key_protection_tpm_disabled";
    public const string TpmNotReady = "key_protection_tpm_not_ready";
    public const string TpmAccessDenied = "key_protection_tpm_access_denied";
    public const string TpmUnsupported = "key_protection_tpm_unsupported";
    public const string TpmOperationalFailure = "key_protection_tpm_operational_failure";
    public const string DpapiSelected = "key_protection_dpapi_selected";
    public const string DpapiUnavailable = "key_protection_dpapi_unavailable";
    public const string CngUnavailable = "key_protection_cng_unavailable";
    public const string AclServiceAccountSelected = "key_protection_acl_service_account_selected";
    public const string AclInvalid = "key_protection_acl_invalid";
    public const string Unavailable = "key_protection_unavailable";
}

/// <summary>
/// Configuration of the automatic local key-protection selection (Licensing:KeyProtection).
/// The runtime gate, license validation and trust configuration are unaffected by these values.
/// </summary>
public sealed class KeyProtectionOptions
{
    public const string SectionName = "Licensing:KeyProtection";

    /// <summary>Master switch. When false, the host keeps the pre-existing explicit-provider behaviour.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// When true (default) the installation identity key ceremony and the metadata provider choose
    /// the CNG provider automatically instead of requiring a manual customer configuration.
    /// </summary>
    public bool AutoSelectProvider { get; set; } = true;

    /// <summary>
    /// Test-only escape: allows a virtual TPM (for example a vTPM used by CI) to be selected.
    /// A virtual TPM is never selected as a production key-protection method.
    /// </summary>
    public bool AllowVirtualTpm { get; set; }

    /// <summary>
    /// When no explicit TPM NV anchor is configured for offline revocation, allow the
    /// DPAPI-protected local rollback anchor (automatic fallback, still fail-closed on failure).
    /// </summary>
    public bool AllowAutomaticRevocationAnchorFallback { get; set; } = true;

    /// <summary>
    /// Directory for the DPAPI-protected local key state. Null uses the default
    /// ProgramData\Faranou\Customer\KeyProtection directory.
    /// </summary>
    public string? KeyStorageDirectory { get; set; }
}

/// <summary>
/// The single abstraction every local key-protection provider implements. Providers probe their
/// own real capability; the central selector turns the probe reports into one stable decision.
/// </summary>
public interface IKeyProtectionProvider
{
    KeyProtectionMethod Method { get; }

    /// <summary>The Windows CNG provider name backing this method (for the installation identity key).</summary>
    string ProviderName { get; }

    /// <summary>Reports the real, current capability of this provider without secrets.</summary>
    Task<KeyProtectionProbeResult> ProbeAsync(CancellationToken cancellationToken = default);
}

/// <summary>Secret-free probe outcome of one <see cref="IKeyProtectionProvider"/>.</summary>
public sealed record KeyProtectionProbeResult(
    KeyProtectionMethod Method,
    bool IsUsable,
    string ReasonCode,
    Tpm2ProbeReport? Tpm = null,
    DpapiProbeReport? Dpapi = null,
    CngSoftwareKspProbeReport? Cng = null,
    ServiceAccountProtectionReport? ServiceAccount = null);
