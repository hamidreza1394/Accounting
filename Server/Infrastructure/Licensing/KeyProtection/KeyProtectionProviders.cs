using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing.KeyProtection;

/// <summary>
/// Probes the real, current capability of the non-TPM protection mechanisms. Every probe is
/// secret-free: results carry only states, reason codes, exception types and error codes.
/// </summary>
public interface IKeyProtectionRuntimeProber
{
    Tpm2ProbeReport ProbeTpm(string installationId);

    DpapiProbeReport ProbeDpapi(string installationId, string storageDirectory);

    CngSoftwareKspProbeReport ProbeCngSoftwareKsp(string installationId);

    ServiceAccountProtectionReport ProbeServiceAccount(string keyStorageDirectory);
}

/// <summary>Non-Windows prober: the Windows mechanisms report as unavailable, never as errors.</summary>
public sealed class NonWindowsKeyProtectionRuntimeProber : IKeyProtectionRuntimeProber
{
    public static readonly NonWindowsKeyProtectionRuntimeProber Instance = new();

    public Tpm2ProbeReport ProbeTpm(string installationId) =>
        NonWindowsTpm2CapabilityProbe.Instance.Probe(installationId);

    public DpapiProbeReport ProbeDpapi(string installationId, string storageDirectory) =>
        new(false, KeyProtectionReasonCodes.DpapiUnavailable, "Windows DPAPI is only available on Windows.");

    public CngSoftwareKspProbeReport ProbeCngSoftwareKsp(string installationId) =>
        new(false, KeyProtectionReasonCodes.CngUnavailable, "Windows CNG is only available on Windows.");

    public ServiceAccountProtectionReport ProbeServiceAccount(string keyStorageDirectory) =>
        new(false, false, KeyProtectionReasonCodes.AclInvalid, "Windows service-account protection is only available on Windows.");
}

/// <summary>Windows prober using real DPAPI, real CNG and the real process/service identity.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsKeyProtectionRuntimeProber : IKeyProtectionRuntimeProber
{
    public Tpm2ProbeReport ProbeTpm(string installationId)
    {
        try
        {
            return OperatingSystem.IsWindows()
                ? new WindowsTpm2CapabilityProbe().Probe(installationId)
                : NonWindowsKeyProtectionRuntimeProber.Instance.ProbeTpm(installationId);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and
            not StackOverflowException)
        {
            // Defence in depth: a prober bug must surface as a reportable state, never as an
            // exception that could break activation or startup.
            return new Tpm2ProbeReport(TpmAvailabilityState.OperationalFailure, null, null, false,
                KeyProtectionReasonCodes.TpmOperationalFailure,
                $"{exception.GetType().Name}:0x{exception.HResult:X8}");
        }
    }

    public DpapiProbeReport ProbeDpapi(string installationId, string storageDirectory)
    {
        if (!OperatingSystem.IsWindows())
        {
            return NonWindowsKeyProtectionRuntimeProber.Instance.ProbeDpapi(installationId, storageDirectory);
        }

        try
        {
            var protector = new WindowsDpapiLocalKeyProtector(installationId);
            var nonce = RandomNumberGenerator.GetBytes(32);
            var blob = protector.TryProtect(nonce);
            if (blob is null)
            {
                return new DpapiProbeReport(false, KeyProtectionReasonCodes.DpapiUnavailable,
                    "DPAPI could not protect a probe value.");
            }

            var opened = protector.TryUnprotect(blob);
            if (opened is null || !CryptographicOperations.FixedTimeEquals(opened, nonce))
            {
                return new DpapiProbeReport(false, KeyProtectionReasonCodes.DpapiUnavailable,
                    "The DPAPI probe round-trip failed.");
            }

            return new DpapiProbeReport(true, null, null);
        }
        catch (Exception exception) when (exception is CryptographicException or
            UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return new DpapiProbeReport(false, KeyProtectionReasonCodes.DpapiUnavailable,
                $"{exception.GetType().Name}:0x{exception.HResult:X8}");
        }
    }

    public CngSoftwareKspProbeReport ProbeCngSoftwareKsp(string installationId)
    {
        if (!OperatingSystem.IsWindows())
        {
            return NonWindowsKeyProtectionRuntimeProber.Instance.ProbeCngSoftwareKsp(installationId);
        }

        try
        {
            RunSoftwareKspProbeKey(installationId);
            return new CngSoftwareKspProbeReport(true, null, null);
        }
        catch (Exception exception) when (exception is CryptographicException or
            UnauthorizedAccessException or InvalidOperationException or
            System.ComponentModel.Win32Exception)
        {
            return new CngSoftwareKspProbeReport(false, KeyProtectionReasonCodes.CngUnavailable,
                $"{exception.GetType().Name}:0x{exception.HResult:X8}");
        }
    }

    public ServiceAccountProtectionReport ProbeServiceAccount(string keyStorageDirectory)
    {
        if (!OperatingSystem.IsWindows())
        {
            return NonWindowsKeyProtectionRuntimeProber.Instance.ProbeServiceAccount(keyStorageDirectory);
        }

        try
        {
            // The dedicated Windows service account: a virtual NT SERVICE\S-1-5-80-* identity or
            // any explicit service identity configured by the installer (never a normal user).
            string accountKind;
            using (var identity = WindowsIdentity.GetCurrent())
            {
                var sid = identity.User?.Value ?? string.Empty;
                accountKind = sid.StartsWith("S-1-5-80-", StringComparison.Ordinal)
                    ? "NtServiceVirtualAccount"
                    : identity.IsSystem ? "LocalSystem" : "Interactive";
            }

            var isDedicated = accountKind is "NtServiceVirtualAccount" or "LocalSystem";

            // Treat the configured directory as a path boundary, not as an arbitrary path
            // fragment. Require an absolute path, reject traversal segments, and canonicalize
            // before any filesystem operation.
            var safeStorageDirectory = ValidateKeyStorageDirectory(keyStorageDirectory);
            System.IO.Directory.CreateDirectory(safeStorageDirectory);
            var probeFileName = Path.GetFileName("probe-" + Guid.NewGuid().ToString("N") + ".tmp");
            var probePath = Path.Combine(safeStorageDirectory, probeFileName);
            var nonce = RandomNumberGenerator.GetBytes(16);
            File.WriteAllBytes(probePath, nonce);
            byte[] readBack;
            try
            {
                readBack = File.ReadAllBytes(probePath);
            }
            finally
            {
                try { File.Delete(probePath); } catch (IOException) { }
            }

            var usable = CryptographicOperations.FixedTimeEquals(readBack, nonce);
            return new ServiceAccountProtectionReport(isDedicated, usable,
                usable ? null : KeyProtectionReasonCodes.AclInvalid,
                usable ? null : "The key-storage directory is not usable by the service account.");
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or
            System.ComponentModel.Win32Exception)
        {
            return new ServiceAccountProtectionReport(false, false, KeyProtectionReasonCodes.AclInvalid,
                $"{exception.GetType().Name}:0x{exception.HResult:X8}");
        }
    }

    private static string ValidateKeyStorageDirectory(string keyStorageDirectory)
    {
        if (string.IsNullOrWhiteSpace(keyStorageDirectory) ||
            !Path.IsPathFullyQualified(keyStorageDirectory))
        {
            throw new ArgumentException("The key-storage directory must be an absolute path.", nameof(keyStorageDirectory));
        }

        var segments = keyStorageDirectory.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(segment => segment is "." or ".."))
        {
            throw new ArgumentException("The key-storage directory cannot contain traversal segments.", nameof(keyStorageDirectory));
        }

        return Path.GetFullPath(keyStorageDirectory);
    }

    /// <summary>
    /// Practical usability check of the Windows CNG software KSP: creates, uses and deletes a
    /// per-installation machine-scoped probe key. It is never a shared static key.
    /// </summary>
    private static void RunSoftwareKspProbeKey(string installationId)
    {
        var digest = System.Convert.ToHexString(
            SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("Faranou.KeyProtection.CngProbe|" + installationId)))
            .ToLowerInvariant();
        var probeKeyName = "Faranou.KeyProtection.Probe." + digest[..24];

        CngKey? key = null;
        try
        {
            try
            {
                key = CngKey.Open(probeKeyName,
                    new CngProvider(WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName),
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
                    Provider = new CngProvider(WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName),
                    ExportPolicy = CngExportPolicies.None,
                    KeyUsage = CngKeyUsages.Signing,
                    KeyCreationOptions = CngKeyCreationOptions.MachineKey |
                                         CngKeyCreationOptions.OverwriteExistingKey,
                };
                key = CngKey.Create(CngAlgorithm.ECDsaP256, probeKeyName, parameters);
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
                throw new CryptographicException("The CNG software KSP probe signature could not be verified.");
            }
        }
        finally
        {
            try { key?.Delete(); } catch (CryptographicException) { }
            catch (UnauthorizedAccessException) { }
            finally { key?.Dispose(); }
        }
    }
}

/// <summary>
/// TPM 2.0 provider: the first rung of the selection ladder. Reports the real TPM probe result;
/// the actual key operations stay in the existing Windows CNG provisioner.
/// </summary>
public sealed class TpmKeyProtectionProvider : IKeyProtectionProvider
{
    private readonly ITpm2CapabilityProbe _probe;
    private readonly string _installationId;

    public TpmKeyProtectionProvider(ITpm2CapabilityProbe probe, string installationId)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _installationId = installationId;
    }

    public KeyProtectionMethod Method => KeyProtectionMethod.Tpm2Cng;

    public string ProviderName => WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName;

    public Task<KeyProtectionProbeResult> ProbeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var report = _probe.Probe(_installationId);
        return Task.FromResult(new KeyProtectionProbeResult(
            Method,
            report.State == TpmAvailabilityState.Operational,
            KeyProtectionProviderSelector.TpmReasonCode(report, allowVirtualTpm: false),
            Tpm: report));
    }
}

/// <summary>
/// DPAPI provider: protects the local key state (for example the automatic offline-revocation
/// anchor) with Windows DPAPI bound to the dedicated service account and the installation.
/// </summary>
public sealed class DpapiKeyProtectionProvider : IKeyProtectionProvider
{
    private readonly IKeyProtectionRuntimeProber _prober;
    private readonly string _installationId;
    private readonly string _storageDirectory;

    public DpapiKeyProtectionProvider(
        IKeyProtectionRuntimeProber prober,
        string installationId,
        string storageDirectory)
    {
        _prober = prober ?? throw new ArgumentNullException(nameof(prober));
        _installationId = installationId;
        _storageDirectory = storageDirectory;
    }

    public KeyProtectionMethod Method => KeyProtectionMethod.DpapiCng;

    public string ProviderName => WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName;

    public Task<KeyProtectionProbeResult> ProbeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var report = _prober.ProbeDpapi(_installationId, _storageDirectory);
        return Task.FromResult(new KeyProtectionProbeResult(
            Method, report.IsUsable, report.IsUsable ? KeyProtectionReasonCodes.DpapiSelected : KeyProtectionReasonCodes.DpapiUnavailable,
            Dpapi: report));
    }
}

/// <summary>
/// Windows CNG provider with ACL-restricted storage under the dedicated service account: the
/// third rung of the ladder and the CNG requirement of the second rung (the non-exportable,
/// machine-scoped software KSP keys).
/// </summary>
public sealed class WindowsCngKeyProtectionProvider : IKeyProtectionProvider
{
    private readonly IKeyProtectionRuntimeProber _prober;
    private readonly string _installationId;
    private readonly string _storageDirectory;

    public WindowsCngKeyProtectionProvider(
        IKeyProtectionRuntimeProber prober,
        string installationId,
        string storageDirectory)
    {
        _prober = prober ?? throw new ArgumentNullException(nameof(prober));
        _installationId = installationId;
        _storageDirectory = storageDirectory;
    }

    public KeyProtectionMethod Method => KeyProtectionMethod.AclServiceAccount;

    public string ProviderName => WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName;

    public Task<KeyProtectionProbeResult> ProbeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var cng = _prober.ProbeCngSoftwareKsp(_installationId);
        var serviceAccount = _prober.ProbeServiceAccount(_storageDirectory);
        var usable = cng.IsUsable;
        return Task.FromResult(new KeyProtectionProbeResult(
            Method, usable,
            usable ? KeyProtectionReasonCodes.AclServiceAccountSelected : KeyProtectionReasonCodes.CngUnavailable,
            Cng: cng,
            ServiceAccount: serviceAccount));
    }
}

/// <summary>Composition of the three providers in the fixed selection-ladder order.</summary>
public static class KeyProtectionProviderCatalog
{
    public static IReadOnlyList<IKeyProtectionProvider> CreateProviders(
        IKeyProtectionRuntimeProber prober,
        string installationId,
        string storageDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installationId);
        return new IKeyProtectionProvider[]
        {
            new TpmKeyProtectionProvider(
                prober is WindowsKeyProtectionRuntimeProber
                    ? new WindowsTpm2CapabilityProbe()
                    : NonWindowsTpm2CapabilityProbe.Instance,
                installationId),
            new DpapiKeyProtectionProvider(prober, installationId, storageDirectory),
            new WindowsCngKeyProtectionProvider(prober, installationId, storageDirectory),
        };
    }

    /// <summary>
    /// Runs every provider probe once, in the fixed ladder order, and returns the four
    /// secret-free reports the central selector consumes.
    /// </summary>
    public static async Task<
        (Tpm2ProbeReport Tpm,
         DpapiProbeReport Dpapi,
         CngSoftwareKspProbeReport Cng,
         ServiceAccountProtectionReport ServiceAccount)> ProbeAllAsync(
        IReadOnlyList<IKeyProtectionProvider> providers,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(providers);
        if (providers.Count != 3)
        {
            throw new ArgumentException("The provider catalog must contain the three ladder providers.", nameof(providers));
        }

        var tpmResult = await providers[0].ProbeAsync(cancellationToken);
        var dpapiResult = await providers[1].ProbeAsync(cancellationToken);
        var cngResult = await providers[2].ProbeAsync(cancellationToken);

        var tpm = tpmResult.Tpm ?? new Tpm2ProbeReport(
            TpmAvailabilityState.OperationalFailure, null, null, false,
            KeyProtectionReasonCodes.TpmOperationalFailure, "The TPM provider did not return a report.");
        var dpapi = dpapiResult.Dpapi ?? new DpapiProbeReport(
            false, KeyProtectionReasonCodes.DpapiUnavailable, "The DPAPI provider did not return a report.");
        var cng = cngResult.Cng ?? new CngSoftwareKspProbeReport(
            false, KeyProtectionReasonCodes.CngUnavailable, "The CNG provider did not return a report.");
        var serviceAccount = cngResult.ServiceAccount ?? new ServiceAccountProtectionReport(
            false, false, KeyProtectionReasonCodes.AclInvalid, "The CNG provider did not return a service-account report.");

        return (tpm, dpapi, cng, serviceAccount);
    }

    /// <summary>The DPAPI storage directory resolved from the configured options.</summary>
    public static string ResolveStorageDirectory(IOptions<KeyProtectionOptions> options) =>
        DpapiProtectedRollbackAnchor.ResolveStorageDirectory(options.Value.KeyStorageDirectory, null);
}
