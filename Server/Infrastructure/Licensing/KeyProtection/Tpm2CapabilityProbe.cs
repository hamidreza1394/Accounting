using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.Win32;
using Tpm2Lib;

namespace Infrastructure.Licensing.KeyProtection;

/// <summary>
/// Probes the real usability of the local TPM 2.0. The probe never settles for "a device exists":
/// it reads the TPM capabilities (manufacturer, firmware) through TBS and practically creates,
/// uses (signs and verifies with) and deletes a TPM-protected CNG key before reporting
/// <see cref="TpmAvailabilityState.Operational"/>.
/// </summary>
public interface ITpm2CapabilityProbe
{
    Tpm2ProbeReport Probe(string installationId);
}

/// <summary>
/// Non-Windows probe: no Windows TPM/TBS exists, so the TPM state is Unsupported and the
/// selector automatically falls back to the DPAPI/CNG ladder. Never throws.
/// </summary>
public sealed class NonWindowsTpm2CapabilityProbe : ITpm2CapabilityProbe
{
    public static readonly NonWindowsTpm2CapabilityProbe Instance = new();

    public Tpm2ProbeReport Probe(string installationId) =>
        new(TpmAvailabilityState.Unsupported, null, null, false,
            KeyProtectionReasonCodes.TpmUnsupported,
            "The Windows TPM 2.0 probe is not implemented for this platform; the DPAPI/CNG fallback applies.");
}

/// <summary>
/// Pure, testable classification of TPM probe failures (no platform dependency). Access errors
/// are AccessDenied and are never reported as Absent; every unmapped failure stays
/// OperationalFailure. Used by the Windows probe and by the automatic key ceremony.
/// </summary>
public static class Tpm2FailureClassification
{
    /// <summary>TBS_E_SERVICE_NOT_RUNNING: the TPM driver exists but TBS cannot serve the TPM.</summary>
    public const int TbsServiceNotRunning = unchecked((int)0x80284001);

    /// <summary>TBS_E_INTERNAL_ERROR.</summary>
    public const int TbsInternalError = unchecked((int)0x80284002);

    /// <summary>NTE_BAD_KEYSET / NTE_KEYSET_NOT_DEF: the provider has no usable TPM key storage.</summary>
    public const int NteBadKeyset = unchecked((int)0x80090016);
    public const int NteKeysetNotDefined = unchecked((int)0x80090019);
    public const int NteBadKeysetParam = unchecked((int)0x8009001F);

    public const int ErrorAccessDenied = 5;
    public const int HResultAccessDenied = unchecked((int)0x80070005);

    public static TpmAvailabilityState ClassifyFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var hresult = exception.HResult;

        if (hresult is ErrorAccessDenied or HResultAccessDenied ||
            exception is UnauthorizedAccessException)
        {
            return TpmAvailabilityState.AccessDenied;
        }

        return hresult switch
        {
            TbsServiceNotRunning => TpmAvailabilityState.Disabled,
            NteBadKeyset or NteKeysetNotDefined or NteBadKeysetParam => TpmAvailabilityState.Unsupported,
            TbsInternalError => TpmAvailabilityState.OperationalFailure,
            _ when exception is PlatformNotSupportedException => TpmAvailabilityState.Unsupported,
            _ => TpmAvailabilityState.OperationalFailure,
        };
    }
}

/// <summary>
/// Windows implementation: TBS capability read plus a real CNG Platform Crypto Provider probe.
/// Probe keys are per installation (the name is derived from the installation identity), deleted
/// after use and never shared between customers.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsTpm2CapabilityProbe : ITpm2CapabilityProbe
{
    public Tpm2ProbeReport Probe(string installationId)
    {
        try
        {
            return ProbeCore(installationId);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and
            not StackOverflowException)
        {
            // The probe is a best-effort read of the machine state: it must never throw and
            // never turn an implementation bug into a customer-visible startup failure.
            return new Tpm2ProbeReport(TpmAvailabilityState.OperationalFailure, null, null, false,
                KeyProtectionReasonCodes.TpmOperationalFailure,
                $"{exception.GetType().Name}:0x{exception.HResult:X8}");
        }
    }

    private Tpm2ProbeReport ProbeCore(string installationId)
    {
        if (!OperatingSystem.IsWindows())
        {
            return NonWindowsTpm2CapabilityProbe.Instance.Probe(installationId);
        }

        var (manufacturer, firmware, tbs) = ReadTbsInformation();

        // Authoritative absence: without the TPM driver service, or when TBS itself reports that
        // no TPM device exists, an access error can never be misreported as "no TPM" (the reverse
        // matters just as much: a missing device is never disguised as an access problem).
        if (!TpmDriverServicePresent() || tbs == TbsReadOutcome.TpmNotFound)
        {
            return new Tpm2ProbeReport(TpmAvailabilityState.Absent, null, null, false,
                KeyProtectionReasonCodes.TpmAbsent,
                tbs == TbsReadOutcome.TpmNotFound
                    ? "TBS reports that no TPM device exists on this machine."
                    : "The Windows TPM driver service is not present on this machine.");
        }

        try
        {
            RunCngProbeKey(installationId);
            return new Tpm2ProbeReport(TpmAvailabilityState.Operational, manufacturer, firmware,
                KeyProtectionProviderSelector.IsKnownVirtualTpm(manufacturer), null, null);
        }
        catch (Exception exception) when (exception is CryptographicException or
            UnauthorizedAccessException or InvalidOperationException or
            System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
            var state = Tpm2FailureClassification.ClassifyFailure(exception);
            return new Tpm2ProbeReport(state, manufacturer, firmware,
                KeyProtectionProviderSelector.IsKnownVirtualTpm(manufacturer),
                KeyProtectionProviderSelector.TpmReasonCode(
                    new Tpm2ProbeReport(state, null, null, false, null, null), allowVirtualTpm: false),
                $"{exception.GetType().Name}:0x{exception.HResult:X8}");
        }
    }

    private static bool TpmDriverServicePresent() =>
        Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\TPM", writable: false) is not null;

    private enum TbsReadOutcome
    {
        Succeeded,
        /// <summary>TBS reported that the machine has no TPM device.</summary>
        TpmNotFound,
        Unavailable,
    }

    /// <summary>
    /// Best-effort TPM manufacturer and firmware read through TBS. It never throws: TSS.MSR
    /// reports TBS status codes (including TbsTpmNotFound) as plain exceptions, and a failed
    /// capability read must stay non-fatal — the practical CNG probe below is the decisive
    /// usability check.
    /// </summary>
    private static (string? Manufacturer, string? Firmware, TbsReadOutcome Outcome) ReadTbsInformation()
    {
        try
        {
            using var device = new TbsDevice();
            device.Connect();
            using var tpm = new Tpm2(device);

            // One range covers Pt.Manufacturer (261) .. Pt.FirmwareVersion2 (268).
            tpm.GetCapability(Cap.TpmProperties, (uint)Pt.Manufacturer, 8, out ICapabilitiesUnion union);
            var properties = ((TaggedTpmPropertyArray)union).tpmProperty;

            var manufacturerValue = properties.FirstOrDefault(p => p.property == Pt.Manufacturer).value;
            var firmwareValue = properties.FirstOrDefault(p => p.property == Pt.FirmwareVersion1).value;

            var manufacturer = DecodeManufacturer(manufacturerValue);
            var firmware = firmwareValue == 0
                ? null
                : $"{firmwareValue >> 24:X2}.{(firmwareValue >> 16) & 0xFF:X2}.{(firmwareValue >> 8) & 0xFF:X2}.{firmwareValue & 0xFF:X2}";
            return (manufacturer, firmware, TbsReadOutcome.Succeeded);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and
            not StackOverflowException)
        {
            var tpmNotFound = exception.Message is not null &&
                exception.Message.Contains("TbsTpmNotFound", StringComparison.Ordinal);
            return (null, null,
                tpmNotFound ? TbsReadOutcome.TpmNotFound : TbsReadOutcome.Unavailable);
        }
    }

    private static string? DecodeManufacturer(uint manufacturerValue)
    {
        var bytes = new[]
        {
            (byte)((manufacturerValue >> 24) & 0xFF),
            (byte)((manufacturerValue >> 16) & 0xFF),
            (byte)((manufacturerValue >> 8) & 0xFF),
            (byte)(manufacturerValue & 0xFF),
        };
        if (bytes.All(b => b == 0))
        {
            return null;
        }

        var text = System.Text.Encoding.ASCII.GetString(bytes).Trim('\0', ' ');
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    /// <summary>
    /// The decisive usability check: creates an ECDSA P-256 key inside the Microsoft Platform
    /// Crypto Provider (TPM-backed), signs a fresh nonce, verifies the signature with the public
    /// key and deletes the probe key. The probe key name is derived from the installation
    /// identity, so it is never a fixed key shared between customers.
    /// </summary>
    private static void RunCngProbeKey(string installationId)
    {
        var probeKeyName = GetProbeKeyName(installationId);
        CngKey? key = null;
        try
        {
            try
            {
                // A leftover probe key from an interrupted run is reused and deleted below.
                key = CngKey.Open(probeKeyName, new CngProvider(WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName),
                    CngKeyOpenOptions.MachineKey);
            }
            catch (CryptographicException)
            {
                key = null;
            }

            if (key is null)
            {
                var parameters = new CngKeyCreationParameters
                {
                    Provider = new CngProvider(WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName),
                    ExportPolicy = CngExportPolicies.None,
                    KeyUsage = CngKeyUsages.Signing,
                    KeyCreationOptions = CngKeyCreationOptions.MachineKey |
                                         CngKeyCreationOptions.OverwriteExistingKey,
                };
                key = CngKey.Create(CngAlgorithm.ECDsaP256, probeKeyName, parameters);
            }

            if (key.Algorithm != CngAlgorithm.ECDsaP256 || key.ExportPolicy != CngExportPolicies.None)
            {
                throw new CryptographicException("The TPM probe key does not satisfy the required key policy.");
            }

            using var signer = new ECDsaCng(key);
            var nonce = RandomNumberGenerator.GetBytes(32);
            var signature = signer.SignData(nonce, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            var publicKey = signer.ExportSubjectPublicKeyInfo();
            using var verifier = ECDsa.Create();
            verifier.ImportSubjectPublicKeyInfo(publicKey, out var bytesRead);
            if (bytesRead != publicKey.Length ||
                !verifier.VerifyData(nonce, signature, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            {
                throw new CryptographicException("The TPM probe signature could not be verified.");
            }
        }
        finally
        {
            try
            {
                key?.Delete();
            }
            catch (CryptographicException)
            {
                // A probe key that cannot be deleted must not change the probe verdict; the name
                // is installation-derived and the next probe reuses (overwrites) it.
            }
            catch (UnauthorizedAccessException)
            {
            }
            finally
            {
                key?.Dispose();
            }
        }
    }

    public static string GetProbeKeyName(string installationId)
    {
        if (string.IsNullOrWhiteSpace(installationId) || installationId.Length > 128)
        {
            throw new ArgumentException("The installation identifier is invalid.", nameof(installationId));
        }

        var digest = System.Convert.ToHexString(
            SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("Faranou.KeyProtection.TpmProbe|" + installationId)))
            .ToLowerInvariant();
        return "Faranou.KeyProtection.Probe." + digest[..24];
    }
}
