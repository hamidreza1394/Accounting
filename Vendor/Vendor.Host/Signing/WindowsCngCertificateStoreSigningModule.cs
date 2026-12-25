using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Faranou.Licensing.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Faranou.Vendor.Host.Signing;

/// <summary>
/// Narrow signing boundary over the Windows Certificate Store. Purpose-specific certificates are
/// selected by thumbprint; the private key is only requested for a Sign operation and is never
/// exported, serialized or persisted. Signing requires an ECDSA P-256 key with CNG export policies
/// that forbid export (D-107 MachineKey requirement); a usable-key failure always fails closed.
/// </summary>
public interface IWindowsCngSigningModule
{
    ValueTask<LicenseSigningResult> SignAsync(
        WindowsCngSigningKeyOptions key,
        ReadOnlyMemory<byte> canonicalPayload,
        CancellationToken cancellationToken = default);

    ValueTask<bool> IsAvailableAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Purpose-specific availability probe: true only when this exact key is configured, present in
    /// the store and usable (structural validity, non-exportable private key, distinct from every
    /// other configured purpose). Readiness reporting must verify each purpose independently —
    /// especially the optional offline-revocation key, whose absence or breakage must never be
    /// masked by healthy license/provisioning certificates (and never flip core signing health).
    /// </summary>
    ValueTask<bool> IsKeyAvailableAsync(
        WindowsCngSigningKeyOptions key,
        CancellationToken cancellationToken = default);
}

public sealed class WindowsCngCertificateStoreSigningModule(
    IOptions<WindowsCngSigningOptions> options,
    IHostEnvironment environment,
    ILogger<WindowsCngCertificateStoreSigningModule> logger,
    TimeProvider? timeProvider = null) : IWindowsCngSigningModule
{
    private readonly WindowsCngSigningOptions _options = options.Value;
    private readonly IHostEnvironment _environment = environment;
    private readonly ILogger<WindowsCngCertificateStoreSigningModule> _logger = logger;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async ValueTask<LicenseSigningResult> SignAsync(
        WindowsCngSigningKeyOptions key,
        ReadOnlyMemory<byte> canonicalPayload,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var payloadCopy = canonicalPayload.ToArray();

        try
        {
            return await Task.Run(
                () => SignCore(key, payloadCopy),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not AccessViolationException)
        {
            _logger.LogWarning(
                "Windows CNG signing provider is unavailable. KeyId={KeyId} FailureType={FailureType}.",
                key?.KeyId ?? "unknown",
                exception.GetType().Name);
            return LicenseSigningResult.Unavailable();
        }
    }

    public async ValueTask<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            return await Task.Run(
                IsConfiguredPairUsable,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not AccessViolationException)
        {
            _logger.LogWarning(
                "Windows CNG signing health probe failed. FailureType={FailureType}.",
                exception.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// True when the given purpose key is configured, found in the store, structurally usable, has
    /// an acceptable private key, and does not share a public key with any other configured purpose.
    /// Never mutates anything and never reads private key material beyond the policy check.
    /// </summary>
    public async ValueTask<bool> IsKeyAvailableAsync(
        WindowsCngSigningKeyOptions key,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (key is null)
            return false;

        try
        {
            return await Task.Run(
                () => IsKeyUsable(key),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not AccessViolationException)
        {
            // Metadata-only diagnostics: the probe outcome and the failure type, never the KeyId or
            // any key-derived identifier (CodeQL: a key identifier must not be persisted in a log).
            _logger.LogWarning(
                "Windows CNG signing purpose probe failed. PurposeKeyConfigured={Configured} FailureType={FailureType}.",
                key.KeyId is not null,
                exception.GetType().Name);
            return false;
        }
    }

    private bool IsKeyUsable(WindowsCngSigningKeyOptions key)
    {
        if (!_options.IsConfigured())
            return false;

        try
        {
            // Scoped validation: see ValidateOptionsForRequestedKey.
            ValidateOptionsForRequestedKey(key, _environment.IsProduction(), OperatingSystem.IsWindows());
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        ValidateRequestedKey(key);
        using var certificate = FindConfiguredCertificate(key);
        if (certificate is null)
            return false;

        var now = _timeProvider.GetUtcNow();
        if (WindowsCngCertificatePolicy.ValidateStructural(certificate, now) is not null ||
            WindowsCngCertificatePolicy.ValidatePrivateKey(certificate, requireMachineKey: _environment.IsProduction()) is not null)
            return false;

        // The signing path ALSO requires the core pair to be usable (SignCore enforces it before any
        // purpose signs), so the purpose probe must reflect that prerequisite too: a broken license
        // or provisioning certificate makes revocation signing unavailable, and readiness must say so
        // (CodeRabbit round 4 — readiness consistent with the signing prerequisites).
        return !PublicKeySharedWithAnotherPurpose(certificate, key) && IsConfiguredPairUsable();
    }

    /// <summary>
    /// Scoped options validation for ONE requested purpose. The scope is chosen by WHICH configured
    /// purpose instance the caller used (the providers pass the option instances), never by KeyId
    /// equality: a revocation entry whose KeyId collides with a core purpose must not reroute that
    /// core purpose into revocation validation (CodeRabbit round 3). The optional offline-revocation
    /// entry validates (and fails closed) only in its own scope, while a malformed revocation entry
    /// cannot disable the core purposes.
    /// </summary>
    internal void ValidateOptionsForRequestedKey(
        WindowsCngSigningKeyOptions key, bool isProduction, bool isWindowsHost)
    {
        if (key is not null &&
            ReferenceEquals(key, _options.OfflineRevocationKey) &&
            _options.OfflineRevocationKey is not null)
        {
            _options.ValidateRevocationKey(isProduction, isWindowsHost);
            return;
        }

        _options.ValidateCoreKeys(isProduction, isWindowsHost);
    }

    /// <summary>
    /// True when the certificate's public key equals another configured purpose's public key (SPKI
    /// comparison only; actual key separation, not just distinct thumbprints or KeyIds). An entry
    /// whose certificate cannot be referenced yet (blank thumbprint) is skipped locally: it is
    /// unusable for its own purpose and must never fail another purpose's lookup (CodeRabbit round 3).
    /// </summary>
    private bool PublicKeySharedWithAnotherPurpose(X509Certificate2 certificate, WindowsCngSigningKeyOptions key)
    {
        foreach (var other in new[] { _options.LicenseKey, _options.ProvisioningKey, _options.OperationalCommandKey, _options.OfflineRevocationKey })
        {
            if (other is null ||
                string.IsNullOrWhiteSpace(other.Thumbprint) ||
                string.Equals(other.KeyId, key.KeyId, StringComparison.Ordinal))
                continue;
            using var otherCertificate = FindConfiguredCertificate(other);
            if (otherCertificate is not null &&
                WindowsCngCertificatePolicy.HaveSamePublicKey(certificate, otherCertificate))
                return true;
        }

        return false;
    }

    private bool IsConfiguredPairUsable()
    {
        if (!_options.IsConfigured())
        {
            return false;
        }

        // Core scope only: the optional revocation entry is validated (and fails closed) on its own
        // purpose path, so a broken optional entry can never flip core signing health (CodeRabbit
        // round 2). The revocation purpose itself ran its full scope via
        // ValidateOptionsForRequestedKey before reaching here.
        _options.ValidateCoreKeys(_environment.IsProduction(), OperatingSystem.IsWindows());

        using var licenseCertificate = FindConfiguredCertificate(_options.LicenseKey);
        using var provisioningCertificate = FindConfiguredCertificate(_options.ProvisioningKey);
        if (licenseCertificate is null || provisioningCertificate is null)
        {
            return false;
        }

        var now = _timeProvider.GetUtcNow();
        var pairValid = WindowsCngCertificatePolicy.ValidateStructural(licenseCertificate, now) is null &&
               WindowsCngCertificatePolicy.ValidatePrivateKey(licenseCertificate, requireMachineKey: _environment.IsProduction()) is null &&
               WindowsCngCertificatePolicy.ValidateStructural(provisioningCertificate, now) is null &&
               WindowsCngCertificatePolicy.ValidatePrivateKey(provisioningCertificate, requireMachineKey: _environment.IsProduction()) is null &&
               !WindowsCngCertificatePolicy.HaveSamePublicKey(licenseCertificate, provisioningCertificate);
        if (!pairValid)
        {
            return false;
        }

        if (_options.OperationalCommandKey is null)
        {
            return HealthAfterOptionalRevocationCrossCheck(licenseCertificate, provisioningCertificate, null);
        }

        using var commandCertificate = FindConfiguredCertificate(_options.OperationalCommandKey);
        if (commandCertificate is null)
        {
            return false;
        }

        if (WindowsCngCertificatePolicy.ValidateStructural(commandCertificate, now) is not null ||
            WindowsCngCertificatePolicy.ValidatePrivateKey(commandCertificate, requireMachineKey: _environment.IsProduction()) is not null ||
            WindowsCngCertificatePolicy.HaveSamePublicKey(licenseCertificate, commandCertificate) ||
            WindowsCngCertificatePolicy.HaveSamePublicKey(provisioningCertificate, commandCertificate))
        {
            return false;
        }

        return HealthAfterOptionalRevocationCrossCheck(licenseCertificate, provisioningCertificate, commandCertificate);
    }

    /// <summary>
    /// Core health must reflect what signing actually enforces: when the optional revocation
    /// certificate RESOLVES in the store, a shared underlying key with any core purpose means the
    /// signing path refuses those purposes, so health reports it. An absent or unresolvable
    /// optional certificate stays out of core health (configuration isolation, CodeRabbit round 3).
    /// </summary>
    private bool HealthAfterOptionalRevocationCrossCheck(
        X509Certificate2 licenseCertificate, X509Certificate2 provisioningCertificate, X509Certificate2? commandCertificate)
    {
        var revocationKey = _options.OfflineRevocationKey;
        if (revocationKey is null || string.IsNullOrWhiteSpace(revocationKey.Thumbprint))
            return true;

        using var revocationCertificate = FindConfiguredCertificate(revocationKey);
        if (revocationCertificate is null)
            return true;

        return !WindowsCngCertificatePolicy.HaveSamePublicKey(licenseCertificate, revocationCertificate) &&
               !WindowsCngCertificatePolicy.HaveSamePublicKey(provisioningCertificate, revocationCertificate) &&
               (commandCertificate is null ||
                !WindowsCngCertificatePolicy.HaveSamePublicKey(commandCertificate, revocationCertificate));
    }

    private LicenseSigningResult SignCore(WindowsCngSigningKeyOptions key, byte[] canonicalPayload)
    {
        if (!_options.IsConfigured())
        {
            return LicenseSigningResult.Unavailable();
        }

        ValidateRequestedKey(key);
        // Scoped validation: the optional revocation purpose enforces its own entry (and fails
        // closed on it), while a malformed revocation entry can never disable the core purposes.
        ValidateOptionsForRequestedKey(key, _environment.IsProduction(), OperatingSystem.IsWindows());
        if (!IsConfiguredPairUsable())
        {
            return LicenseSigningResult.Unavailable();
        }

        var certificate = FindConfiguredCertificate(key);
        if (certificate is null)
        {
            return LicenseSigningResult.Unavailable();
        }

        try
        {
            var now = _timeProvider.GetUtcNow();
            var structuralError = WindowsCngCertificatePolicy.ValidateStructural(certificate, now);
            if (structuralError is not null)
            {
                _logger.LogWarning(
                    "Windows CNG signing certificate is not usable. KeyId={KeyId} Reason={Reason}.",
                    key.KeyId,
                    structuralError);
                return LicenseSigningResult.Unavailable();
            }

            var keyError = WindowsCngCertificatePolicy.ValidatePrivateKey(certificate);
            if (keyError is not null)
            {
                _logger.LogWarning(
                    "Windows CNG signing private key is not acceptable. KeyId={KeyId} Reason={Reason}.",
                    key.KeyId,
                    keyError);
                return LicenseSigningResult.Unavailable();
            }

            // Actual key separation at SIGNING time (not only in readiness): two store entries built
            // over the same underlying key with different thumbprints and KeyIds must never make a
            // purpose sign with another purpose's key (CodeRabbit round 2, D-168 independence).
            if (PublicKeySharedWithAnotherPurpose(certificate, key))
            {
                _logger.LogWarning(
                    "Windows CNG signing certificate shares its public key with another configured purpose; signing refused. PurposeKeyConfigured={Configured}.",
                    key.KeyId is not null);
                return LicenseSigningResult.Unavailable();
            }

            using var ecdsa = certificate.GetECDsaPrivateKey();
            if (ecdsa is null)
            {
                return LicenseSigningResult.Unavailable();
            }

            var signature = ecdsa.SignData(
                canonicalPayload,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            if (signature.Length != 64)
            {
                return LicenseSigningResult.Unavailable();
            }

            return LicenseSigningResult.Success(
                key.KeyId,
                LicenseAlgorithms.EcdsaP256Sha256,
                signature);
        }
        finally
        {
            certificate.Dispose();
        }
    }

    /// <summary>Finds exactly one certificate for the purpose. Anything ambiguous fails closed.</summary>
    private X509Certificate2? FindConfiguredCertificate(WindowsCngSigningKeyOptions key)
    {
        if (!Enum.TryParse(_options.StoreLocation, ignoreCase: true, out StoreLocation storeLocation))
        {
            return null;
        }

        using var store = new X509Store(_options.StoreName, storeLocation);
        try
        {
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        }
        catch (CryptographicException exception)
        {
            _logger.LogWarning(
                "Windows CNG certificate store is unavailable. StoreLocation={StoreLocation} Reason={Reason}.",
                storeLocation,
                exception.GetType().Name);
            return null;
        }

        return WindowsCngCertificateLookup.TakeExactlyOne(
            store.Certificates,
            _options.ThumbprintNormalised(key));
    }

    private void ValidateRequestedKey(WindowsCngSigningKeyOptions key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!string.Equals(key.KeyId, _options.LicenseKey.KeyId, StringComparison.Ordinal) &&
            !string.Equals(key.KeyId, _options.ProvisioningKey.KeyId, StringComparison.Ordinal) &&
            (_options.OperationalCommandKey is null ||
             !string.Equals(key.KeyId, _options.OperationalCommandKey.KeyId, StringComparison.Ordinal)) &&
            (_options.OfflineRevocationKey is null ||
             !string.Equals(key.KeyId, _options.OfflineRevocationKey.KeyId, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                "Windows CNG signing KeyId is not configured for an approved Vendor signing purpose.");
        }
    }
}

/// <summary>
/// Shared certificate policy for the D-107 signer. Structural checks run everywhere; the private
/// key check requires a CNG key whose export policy forbids any export (MachineKey semantics).
/// </summary>
public static class WindowsCngCertificatePolicy
{
    /// <summary>Structural, platform-neutral certificate usability rules.</summary>
    public static string? ValidateStructural(X509Certificate2 certificate, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        if (certificate.NotBefore > nowUtc || certificate.NotAfter < nowUtc)
        {
            return "certificate_validity_window_invalid";
        }

        var algorithmError = ValidateSupportedAlgorithm(certificate);
        if (algorithmError is not null)
        {
            return algorithmError;
        }

        var keyUsageExtensions = certificate.Extensions.OfType<X509KeyUsageExtension>().ToArray();
        if (keyUsageExtensions.Length != 1 ||
            !keyUsageExtensions[0].KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature))
        {
            return "certificate_key_usage_invalid";
        }

        return null;
    }

    /// <summary>
    /// Key-level usability rule kept separate from <see cref="ValidateStructural"/> so callers can
    /// run it independently of the validity and key-usage checks: an expired or wrong-usage
    /// certificate must never hide an unsupported curve, because renewing in place would then
    /// issue another unusable certificate on the same key and report success.
    /// </summary>
    public static string? ValidateSupportedAlgorithm(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        using var publicKey = certificate.PublicKey.GetECDsaPublicKey();
        if (publicKey is null || publicKey.KeySize != 256 ||
            !string.Equals(
                publicKey.ExportParameters(false).Curve.Oid.Value,
                ECCurve.NamedCurves.nistP256.Oid.Value,
                StringComparison.Ordinal))
        {
            return "certificate_algorithm_unsupported";
        }

        return null;
    }

    /// <summary>Compares public SPKI only; private key material is never accessed.</summary>
    public static bool HaveSamePublicKey(X509Certificate2 first, X509Certificate2 second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        using var firstKey = first.GetECDsaPublicKey();
        using var secondKey = second.GetECDsaPublicKey();
        if (firstKey is null || secondKey is null)
        {
            return false;
        }

        var firstSpki = firstKey.ExportSubjectPublicKeyInfo();
        var secondSpki = secondKey.ExportSubjectPublicKeyInfo();
        return firstSpki.Length == secondSpki.Length &&
               CryptographicOperations.FixedTimeEquals(firstSpki, secondSpki);
    }

    /// <summary>
    /// Rejects a certificate whose public key does not belong to the given CNG key (public SPKI
    /// comparison only; private key material is never read). Defense in depth for the certificate
    /// store: a key-name binding alone must never make a foreign certificate usable.
    /// </summary>
    public static string? ValidateCertificateMatchesKey(X509Certificate2 certificate, CngKey key)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(key);
        if (!OperatingSystem.IsWindows())
        {
            return "certificate_key_not_cng_non_exportable";
        }

        using var certificateKey = certificate.GetECDsaPublicKey();
        if (certificateKey is null)
        {
            return "certificate_public_key_missing";
        }

        using var keyPublic = new ECDsaCng(key);
        var certificateSpki = certificateKey.ExportSubjectPublicKeyInfo();
        var keySpki = keyPublic.ExportSubjectPublicKeyInfo();
        return certificateSpki.AsSpan().SequenceEqual(keySpki)
            ? null
            : "certificate_does_not_match_private_key";
    }

    /// <summary>Rejects non-CNG or exportable private keys; private key material is never read.</summary>
    public static string? ValidatePrivateKey(X509Certificate2 certificate, bool requireMachineKey = false)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        if (!OperatingSystem.IsWindows())
        {
            return "certificate_key_not_cng_non_exportable";
        }

        using var ecdsa = certificate.GetECDsaPrivateKey();
        if (ecdsa is not ECDsaCng cngEcdsa)
        {
            return "certificate_key_not_cng_non_exportable";
        }

        if (!cngEcdsa.Key.Provider.Equals(CngProvider.MicrosoftSoftwareKeyStorageProvider))
        {
            return "certificate_key_provider_unsupported";
        }

        if (cngEcdsa.Key.ExportPolicy != CngExportPolicies.None)
        {
            return "certificate_key_exportable";
        }

        if (requireMachineKey && !cngEcdsa.Key.IsMachineKey)
        {
            return "certificate_key_not_machine_key";
        }

        return null;
    }
}

/// <summary>
/// Selects exactly one certificate while disposing every certificate wrapper returned by the store
/// except the selected wrapper, whose ownership transfers to the caller.
/// </summary>
internal static class WindowsCngCertificateLookup
{
    public static X509Certificate2? TakeExactlyOne(
        X509Certificate2Collection certificates,
        string thumbprint)
    {
        ArgumentNullException.ThrowIfNull(certificates);
        ArgumentException.ThrowIfNullOrWhiteSpace(thumbprint);

        X509Certificate2? selected = null;
        var matchCount = 0;
        foreach (var certificate in certificates)
        {
            if (string.Equals(certificate.Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase))
            {
                matchCount++;
                if (matchCount == 1)
                {
                    selected = certificate;
                }
                else
                {
                    certificate.Dispose();
                }
            }
            else
            {
                certificate.Dispose();
            }
        }

        if (matchCount == 1)
        {
            return selected;
        }

        selected?.Dispose();
        return null;
    }
}
