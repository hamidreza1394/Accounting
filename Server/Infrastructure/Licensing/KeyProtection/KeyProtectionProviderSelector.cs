namespace Infrastructure.Licensing.KeyProtection;

/// <summary>
/// Central, deterministic, testable selection of the local key-protection method. The ladder is:
/// 1. TPM 2.0, when it is really usable (a protected key could be created and used) and is not a
///    virtual TPM in production; 2. Windows DPAPI together with Windows CNG; 3. ACL-restricted
///    key storage under the dedicated Windows service account. The selection never rewrites an
///    enrolled installation identity and never disables the runtime gate or license validation.
/// </summary>
public sealed class KeyProtectionProviderSelector
{
    /// <summary>
    /// Manufacturer identifiers that are known virtual-TPM implementations (libtpms/swtpm and
    /// similar). A real firmware TPM from Microsoft, Intel, AMD, STMicro, Infineon and others is
    /// never listed here. A virtual TPM is only selectable when
    /// <see cref="KeyProtectionOptions.AllowVirtualTpm"/> is enabled (test hosts only).
    /// </summary>
    public static readonly IReadOnlySet<string> KnownVirtualTpmManufacturers = new HashSet<string>(
        new[] { "IBM", "SWTPM", "LIBTPMS", "SIM" },
        StringComparer.OrdinalIgnoreCase);

    public KeyProtectionSelection Select(
        Tpm2ProbeReport tpm,
        DpapiProbeReport dpapi,
        CngSoftwareKspProbeReport cng,
        ServiceAccountProtectionReport serviceAccount,
        bool allowVirtualTpm,
        DateTimeOffset selectedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(tpm);
        ArgumentNullException.ThrowIfNull(dpapi);
        ArgumentNullException.ThrowIfNull(cng);
        ArgumentNullException.ThrowIfNull(serviceAccount);

        // 1) TPM 2.0 — only when it is genuinely usable. "Present" alone is never enough: the probe
        //    must have created and used a TPM-protected key. A virtual TPM is excluded unless the
        //    test-only escape is configured, so a vTPM can never become a production method.
        if (tpm.State == TpmAvailabilityState.Operational)
        {
            if (tpm.IsVirtual && !allowVirtualTpm)
            {
                // Continue down the ladder with an explicit, reportable reason.
            }
            else
            {
                return new KeyProtectionSelection(
                    true, KeyProtectionMethod.Tpm2Cng,
                    WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                    KeyProtectionReasonCodes.TpmOperational,
                    tpm, dpapi, cng, serviceAccount, selectedAtUtc);
            }
        }

        var tpmReasonCode = TpmReasonCode(tpm, allowVirtualTpm);

        // 2) Windows DPAPI + Windows CNG — the automatic fallback that keeps customer installations
        //    working without any TPM. CNG software keys stay non-exportable and machine-scoped.
        if (dpapi.IsUsable && cng.IsUsable)
        {
            return new KeyProtectionSelection(
                true, KeyProtectionMethod.DpapiCng,
                WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
                tpmReasonCode,
                tpm, dpapi, cng, serviceAccount, selectedAtUtc);
        }

        // 3) ACL + dedicated service account — last resort when DPAPI itself is unusable but the
        //    OS-level file protection of the dedicated service account is intact.
        if (serviceAccount.IsDedicatedServiceAccount && serviceAccount.KeyStorageDirectoryUsable)
        {
            return new KeyProtectionSelection(
                true, KeyProtectionMethod.AclServiceAccount,
                WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
                KeyProtectionReasonCodes.AclServiceAccountSelected,
                tpm, dpapi, cng, serviceAccount, selectedAtUtc);
        }

        // Fail closed with the most specific available reason; never guess a method that is not
        // usable. The ACL/service-account state is the last line of defence, so its failure is
        // reported first, then CNG, then DPAPI.
        var unavailableReason =
            !serviceAccount.IsDedicatedServiceAccount || !serviceAccount.KeyStorageDirectoryUsable
                ? KeyProtectionReasonCodes.AclInvalid
                : !cng.IsUsable
                    ? KeyProtectionReasonCodes.CngUnavailable
                    : KeyProtectionReasonCodes.DpapiUnavailable;
        return new KeyProtectionSelection(
            false, null, null, unavailableReason,
            tpm, dpapi, cng, serviceAccount, selectedAtUtc);
    }

    /// <summary>
    /// Maps a TPM probe state to its stable reason code. A virtual TPM that was rejected reports
    /// its own reason instead of pretending the TPM was absent.
    /// </summary>
    public static string TpmReasonCode(Tpm2ProbeReport tpm, bool allowVirtualTpm) =>
        tpm.State switch
        {
            TpmAvailabilityState.Operational when tpm.IsVirtual && !allowVirtualTpm =>
                KeyProtectionReasonCodes.TpmVirtualRejected,
            TpmAvailabilityState.Operational => KeyProtectionReasonCodes.TpmOperational,
            TpmAvailabilityState.Absent => KeyProtectionReasonCodes.TpmAbsent,
            TpmAvailabilityState.Disabled => KeyProtectionReasonCodes.TpmDisabled,
            TpmAvailabilityState.NotReady => KeyProtectionReasonCodes.TpmNotReady,
            TpmAvailabilityState.AccessDenied => KeyProtectionReasonCodes.TpmAccessDenied,
            TpmAvailabilityState.Unsupported => KeyProtectionReasonCodes.TpmUnsupported,
            _ => KeyProtectionReasonCodes.TpmOperationalFailure,
        };

    /// <summary>
    /// Marks a TPM probe as virtual when its manufacturer matches a known virtual implementation.
    /// Unknown manufacturers are treated as real hardware and stay selectable.
    /// </summary>
    public static bool IsKnownVirtualTpm(string? manufacturerIdText) =>
        !string.IsNullOrWhiteSpace(manufacturerIdText) &&
        KnownVirtualTpmManufacturers.Contains(manufacturerIdText.Trim());
}
