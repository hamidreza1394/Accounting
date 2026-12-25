using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Net.Pkcs11Interop.Common;
using Net.Pkcs11Interop.HighLevelAPI;

namespace Faranou.Vendor.Host.Signing;

/// <summary>Configuration for one PKCS#11 module and three purpose-separated signing keys.</summary>
public sealed class Pkcs11SigningOptions
{
    private static readonly Regex VersionedKeyIdPattern = new(
        "^[a-z0-9][a-z0-9-]{0,49}-v[1-9][0-9]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public string? ModulePath { get; set; }
    public string? TokenLabel { get; set; }
    public string? ApprovedTokenManufacturer { get; set; }
    public string? ApprovedTokenModel { get; set; }
    public string? UserPin { get; set; }
    public string AssuranceLevel { get; set; } = string.Empty;
    public bool AcceptSoftwareKeyRisk { get; set; }
    public Pkcs11SigningKeyOptions LicenseKey { get; set; } = new();
    public Pkcs11SigningKeyOptions ProvisioningKey { get; set; } = new();
    public Pkcs11SigningKeyOptions OfflineRevocationKey { get; set; } = new();
    public Pkcs11SigningKeyOptions? OperationalCommandKey { get; set; }

    /// <summary>
    /// Validates non-secret configuration without exposing PIN values in exceptions or logs.
    /// </summary>
    public void Validate() => Validate(isProduction: false);

    /// <summary>
    /// True when every field required to open a PKCS#11 session is present. An incomplete
    /// configuration is a normal fail-closed state (for example after a failed Development
    /// bootstrap): providers then report Unavailable instead of throwing, so signing problems
    /// never crash the host or block the Vendor panel.
    /// </summary>
    public bool IsConfigured() =>
        !string.IsNullOrWhiteSpace(ModulePath) &&
        !string.IsNullOrWhiteSpace(TokenLabel) &&
        !string.IsNullOrWhiteSpace(UserPin) &&
        !string.IsNullOrWhiteSpace(AssuranceLevel) &&
        !string.IsNullOrWhiteSpace(LicenseKey?.KeyId) &&
        !string.IsNullOrWhiteSpace(ProvisioningKey?.KeyId) &&
        !string.IsNullOrWhiteSpace(OfflineRevocationKey?.KeyId);

    public void Validate(bool isProduction)
    {
        if (!string.Equals(AssuranceLevel, "Software", StringComparison.Ordinal) &&
            !string.Equals(AssuranceLevel, "Hardware", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Signing assurance level must be explicitly configured as Software or Hardware.");
        }

        if (isProduction && string.Equals(AssuranceLevel, "Software", StringComparison.Ordinal) && !AcceptSoftwareKeyRisk)
        {
            throw new InvalidOperationException("Production software signing requires explicit AcceptSoftwareKeyRisk=true.");
        }

        if (LicenseKey is null || ProvisioningKey is null || OfflineRevocationKey is null)
        {
            throw new InvalidOperationException("Separate license, provisioning and offline-revocation signing key identifiers are required.");
        }

        if (string.IsNullOrWhiteSpace(ModulePath) || !Path.IsPathFullyQualified(ModulePath))
        {
            throw new InvalidOperationException("PKCS#11 module path must be an absolute path.");
        }

        if (string.IsNullOrWhiteSpace(TokenLabel) || Encoding.UTF8.GetByteCount(TokenLabel) > 32)
        {
            throw new InvalidOperationException("PKCS#11 token label is missing or invalid.");
        }

        if (string.IsNullOrWhiteSpace(UserPin))
        {
            throw new InvalidOperationException("PKCS#11 user PIN is not configured.");
        }

        ValidateKeyId(LicenseKey.KeyId);
        ValidateKeyId(ProvisioningKey.KeyId);
        ValidateKeyId(OfflineRevocationKey.KeyId);

        var configuredKeyIds = new HashSet<string>(StringComparer.Ordinal)
        {
            LicenseKey.KeyId,
            ProvisioningKey.KeyId,
            OfflineRevocationKey.KeyId
        };
        if (configuredKeyIds.Count != 3)
        {
            throw new InvalidOperationException("License, provisioning and offline-revocation signing keys must have distinct versioned KeyIds.");
        }

        if (OperationalCommandKey is not null)
        {
            ValidateKeyId(OperationalCommandKey.KeyId);
            if (!configuredKeyIds.Add(OperationalCommandKey.KeyId))
            {
                throw new InvalidOperationException("Operational command signing key must have a distinct versioned KeyId.");
            }
        }
    }

    private static void ValidateKeyId(string? keyId)
    {
        if (keyId is null || keyId.Length > 60 || !VersionedKeyIdPattern.IsMatch(keyId))
        {
            throw new InvalidOperationException("PKCS#11 signing KeyId must be a unique, versioned lower-case identifier.");
        }
    }
}

/// <summary>Identifier of a private key object created during the controlled HSM Key Ceremony.</summary>
public sealed class Pkcs11SigningKeyOptions
{
    public string KeyId { get; set; } = string.Empty;
}

/// <summary>
/// Raised when a PKCS#11 operation is attempted while the signing options are incomplete (no
/// module path, PIN or key identifiers). It is a fail-closed state, never a crash: callers treat
/// it like any other unavailable-provider outcome.
/// </summary>
public sealed class Pkcs11SigningNotConfiguredException : InvalidOperationException
{
    public Pkcs11SigningNotConfiguredException()
        : base("The PKCS#11 signing provider is not fully configured; signing stays unavailable.")
    {
    }
}

/// <summary>
/// Narrow boundary around the PKCS#11 module. The two Vendor signing interfaces receive distinct
/// key options and cannot silently share a key identifier.
/// </summary>
public interface IPkcs11SigningModule
{
    ValueTask<LicenseSigningResult> SignAsync(
        Pkcs11SigningKeyOptions key,
        ReadOnlyMemory<byte> canonicalPayload,
        CancellationToken cancellationToken = default);

    ValueTask<bool> IsAvailableAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Lets a supervisor discard a broken PKCS#11 library handle so the next operation re-loads it
/// (for example after the token or module was reinstalled). It never touches key material.
/// </summary>
public interface IPkcs11SigningModuleRecovery
{
    /// <summary>
    /// Runs <paramref name="action"/> while no signing or health call is in flight, after discarding the cached
    /// library handle, so the action may load the PKCS#11 module itself (a module can be initialised only once).
    /// </summary>
    Task<T> RunWithExclusiveConnectionAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken = default);

    /// <summary>True once the token refused the configured PIN; the module then never presents that PIN again.</summary>
    bool LoginRejected { get; }
}

/// <summary>
/// PKCS#11 ECDSA P-256 implementation. Private keys are looked up as non-extractable token objects;
/// this class never creates, exports, serializes, or persists private key material.
/// </summary>
public sealed class Pkcs11SigningModule : IPkcs11SigningModule, IPkcs11SigningModuleRecovery, IDisposable
{
    private static readonly byte[] P256EcParameters =
    [
        0x06, 0x08, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x03, 0x01, 0x07
    ];

    private static readonly CKA[] PrivateKeyAttributes =
    [
        CKA.CKA_SENSITIVE,
        CKA.CKA_EXTRACTABLE,
        CKA.CKA_ALWAYS_SENSITIVE,
        CKA.CKA_NEVER_EXTRACTABLE,
        CKA.CKA_SIGN,
        CKA.CKA_EC_PARAMS
    ];

    private readonly Pkcs11SigningOptions _options;
    private readonly IHostEnvironment _environment;
    private readonly ILogger<Pkcs11SigningModule> _logger;
    private Lazy<IPkcs11Library> _library;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly object _libraryLock = new();

    public Pkcs11SigningModule(
        IOptions<Pkcs11SigningOptions> options,
        IHostEnvironment environment,
        ILogger<Pkcs11SigningModule> logger)
    {
        _options = options.Value;
        _environment = environment;
        _logger = logger;
        _library = new Lazy<IPkcs11Library>(LoadLibrary, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public async ValueTask<LicenseSigningResult> SignAsync(
        Pkcs11SigningKeyOptions key,
        ReadOnlyMemory<byte> canonicalPayload,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var payloadCopy = canonicalPayload.ToArray();

        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (LoginRejected)
            {
                return LicenseSigningResult.Unavailable();
            }

            return await Task.Run(
                () => SignCore(key, payloadCopy),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Pkcs11Exception exception)
        {
            _logger.LogWarning(
                "PKCS#11 signing failed. KeyId={KeyId} FailureCode={FailureCode}.",
                key?.KeyId ?? "unknown",
                exception.RV.ToString());
            NoteLoginFailure(exception);
            DiscardLibraryHandle();
            return LicenseSigningResult.Unavailable();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not AccessViolationException)
        {
            _logger.LogWarning(
                "PKCS#11 signing provider is unavailable. KeyId={KeyId} FailureType={FailureType}.",
                key?.KeyId ?? "unknown",
                exception.GetType().Name);
            DiscardLibraryHandle();
            return LicenseSigningResult.Unavailable();
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async ValueTask<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (LoginRejected)
            {
                return false;
            }

            return await Task.Run(CheckAvailableCore, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not AccessViolationException)
        {
            _logger.LogWarning(
                "PKCS#11 signing health probe failed. FailureType={FailureType}.",
                exception.GetType().Name);
            NoteLoginFailure(exception);
            DiscardLibraryHandle();
            return false;
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private string? _rejectedPin;
    private int _loginAttempts;

    /// <summary>Number of PKCS#11 user logins this module attempted (test and diagnostics evidence).</summary>
    internal int LoginAttempts => Volatile.Read(ref _loginAttempts);

    /// <inheritdoc />
    public bool LoginRejected
    {
        get
        {
            var rejected = Volatile.Read(ref _rejectedPin);
            return rejected is not null && string.Equals(rejected, _options.UserPin, StringComparison.Ordinal);
        }
    }

    private void NoteLoginFailure(Exception exception)
    {
        if (exception is Pkcs11Exception { RV: CKR.CKR_PIN_INCORRECT or CKR.CKR_PIN_LOCKED or CKR.CKR_PIN_EXPIRED })
        {
            // Remember WHICH pin was refused: a changed credential is allowed to try again, the same one never is.
            Volatile.Write(ref _rejectedPin, _options.UserPin);
        }
    }

    /// <summary>Drops the cached library handle after a failure so the next call re-initialises the module.</summary>
    private void DiscardLibraryHandle()
    {
        Lazy<IPkcs11Library> previous;
        lock (_libraryLock)
        {
            previous = _library;
            _library = new Lazy<IPkcs11Library>(LoadLibrary, LazyThreadSafetyMode.ExecutionAndPublication);
        }

        if (!previous.IsValueCreated)
        {
            return;
        }

        try
        {
            previous.Value.Dispose();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not AccessViolationException)
        {
            _logger.LogDebug("Discarding the PKCS#11 library handle failed. FailureType={FailureType}.", exception.GetType().Name);
        }
    }

    public async Task<T> RunWithExclusiveConnectionAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DiscardLibraryHandle();
            return await action(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private IPkcs11Library LoadLibrary()
    {
        if (!_options.IsConfigured())
        {
            throw new Pkcs11SigningNotConfiguredException();
        }

        _options.Validate(_environment.IsProduction());
        Pkcs11SigningEnvironmentPolicy.EnsureAllowed(_options, _environment);
        var factories = new Pkcs11InteropFactories();
        return factories.Pkcs11LibraryFactory.LoadPkcs11Library(
            factories,
            _options.ModulePath!,
            AppType.MultiThreaded);
    }

    private LicenseSigningResult SignCore(Pkcs11SigningKeyOptions key, byte[] canonicalPayload)
    {
        if (!_options.IsConfigured())
        {
            return LicenseSigningResult.Unavailable();
        }

        _options.Validate(_environment.IsProduction());
        ValidateRequestedKey(key);

        var slot = FindConfiguredSlot();
        if (slot is null || !SupportsEcdsa(slot))
        {
            return LicenseSigningResult.Unavailable();
        }

        using var session = slot.OpenSession(SessionType.ReadOnly);
        var loggedIn = false;
        try
        {
            Interlocked.Increment(ref _loginAttempts);
            session.Login(CKU.CKU_USER, _options.UserPin!);
            loggedIn = true;

            var privateKey = FindAndValidatePrivateKey(session, key);
            if (privateKey is null)
            {
                return LicenseSigningResult.Unavailable();
            }

            // CKM_ECDSA accepts a digest, not the original message. Hash exactly once with SHA-256.
            var digest = SHA256.HashData(canonicalPayload);
            using var mechanism = session.Factories.MechanismFactory.Create(CKM.CKM_ECDSA);
            var signature = session.Sign(mechanism, privateKey, digest);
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
            if (loggedIn)
            {
                session.Logout();
            }
        }
    }

    private bool CheckAvailableCore()
    {
        if (!_options.IsConfigured())
        {
            return false;
        }

        _options.Validate(_environment.IsProduction());
        var slot = FindConfiguredSlot();
        if (slot is null || !SupportsEcdsa(slot))
        {
            return false;
        }

        using var session = slot.OpenSession(SessionType.ReadOnly);
        var loggedIn = false;
        try
        {
            Interlocked.Increment(ref _loginAttempts);
            session.Login(CKU.CKU_USER, _options.UserPin!);
            loggedIn = true;
            return FindAndValidatePrivateKey(session, _options.LicenseKey) is not null &&
                   FindAndValidatePrivateKey(session, _options.ProvisioningKey) is not null &&
                   FindAndValidatePrivateKey(session, _options.OfflineRevocationKey) is not null &&
                   (_options.OperationalCommandKey is null ||
                    FindAndValidatePrivateKey(session, _options.OperationalCommandKey) is not null);
        }
        finally
        {
            if (loggedIn)
            {
                session.Logout();
            }
        }
    }

    private ISlot? FindConfiguredSlot()
    {
        var matchingSlots = new List<ISlot>();
        foreach (var slot in _library.Value.GetSlotList(SlotsType.WithTokenPresent))
        {
            var tokenInfo = slot.GetTokenInfo();
            if (string.Equals(tokenInfo.Label.Trim(), _options.TokenLabel, StringComparison.Ordinal))
            {
                matchingSlots.Add(slot);
            }
        }

        if (matchingSlots.Count != 1)
        {
            return null;
        }

        var selected = matchingSlots[0];
        if (!Pkcs11SigningEnvironmentPolicy.IsTokenAllowed(selected.GetTokenInfo(), _environment))
        {
            return null;
        }

        if (_environment.IsEnvironment("Testing"))
        {
            return selected;
        }

        var slotInfo = selected.GetSlotInfo();
        if (string.Equals(_options.AssuranceLevel, "Software", StringComparison.Ordinal))
        {
            return slotInfo.SlotFlags.HardwareSlot ? null : selected;
        }

        // Hardware assurance requires an explicitly allowlisted physical token.
        var selectedTokenInfo = selected.GetTokenInfo();
        if (!slotInfo.SlotFlags.HardwareSlot ||
            string.IsNullOrWhiteSpace(_options.ApprovedTokenManufacturer) ||
            string.IsNullOrWhiteSpace(_options.ApprovedTokenModel) ||
            !string.Equals(
                selectedTokenInfo.ManufacturerId.Trim(),
                _options.ApprovedTokenManufacturer,
                StringComparison.Ordinal) ||
            !string.Equals(
                selectedTokenInfo.Model.Trim(),
                _options.ApprovedTokenModel,
                StringComparison.Ordinal))
        {
            return null;
        }

        return selected;
    }

    private static bool SupportsEcdsa(ISlot slot) =>
        slot.GetMechanismList().Contains(CKM.CKM_ECDSA);

    internal static IObjectHandle? FindAndValidatePrivateKey(Net.Pkcs11Interop.HighLevelAPI.ISession session, Pkcs11SigningKeyOptions key)
    {
        var keyId = Encoding.ASCII.GetBytes(key.KeyId);
        var searchTemplate = new List<IObjectAttribute>
        {
            session.Factories.ObjectAttributeFactory.Create(CKA.CKA_CLASS, CKO.CKO_PRIVATE_KEY),
            session.Factories.ObjectAttributeFactory.Create(CKA.CKA_KEY_TYPE, CKK.CKK_EC),
            session.Factories.ObjectAttributeFactory.Create(CKA.CKA_LABEL, key.KeyId),
            session.Factories.ObjectAttributeFactory.Create(CKA.CKA_ID, keyId),
            session.Factories.ObjectAttributeFactory.Create(CKA.CKA_SIGN, true)
        };

        List<IObjectHandle> matches;
        try
        {
            matches = session.FindAllObjects(searchTemplate);
        }
        finally
        {
            foreach (var attribute in searchTemplate)
            {
                attribute.Dispose();
            }
        }

        if (matches.Count != 1)
        {
            return null;
        }

        var privateKey = matches[0];
        var attributes = session.GetAttributeValue(privateKey, PrivateKeyAttributes.ToList());
        try
        {
            if (attributes.Count != PrivateKeyAttributes.Length || attributes.Any(attribute => attribute.CannotBeRead))
            {
                return null;
            }

            var isSensitive = attributes[0].GetValueAsBool();
            var isExtractable = attributes[1].GetValueAsBool();
            var alwaysSensitive = attributes[2].GetValueAsBool();
            var neverExtractable = attributes[3].GetValueAsBool();
            var canSign = attributes[4].GetValueAsBool();
            var ecParameters = attributes[5].GetValueAsByteArray();

            if (!isSensitive || isExtractable || !alwaysSensitive || !neverExtractable || !canSign ||
                !CryptographicOperations.FixedTimeEquals(ecParameters, P256EcParameters))
            {
                return null;
            }

            return privateKey;
        }
        finally
        {
            foreach (var attribute in attributes)
            {
                attribute.Dispose();
            }
        }
    }

    private void ValidateRequestedKey(Pkcs11SigningKeyOptions key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!string.Equals(key.KeyId, _options.LicenseKey.KeyId, StringComparison.Ordinal) &&
            !string.Equals(key.KeyId, _options.ProvisioningKey.KeyId, StringComparison.Ordinal) &&
            !string.Equals(key.KeyId, _options.OfflineRevocationKey.KeyId, StringComparison.Ordinal) &&
            (_options.OperationalCommandKey is null ||
             !string.Equals(key.KeyId, _options.OperationalCommandKey.KeyId, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("PKCS#11 signing KeyId is not configured for an approved Vendor signing purpose.");
        }
    }

    public void Dispose()
    {
        if (_library.IsValueCreated)
        {
            _library.Value.Dispose();
        }
        _operationGate.Dispose();
        GC.SuppressFinalize(this);
    }
}

/// <summary>Shared metadata-only audit wrapper for the two purpose-specific signing providers.</summary>
public abstract class Pkcs11SigningProviderBase
{
    private readonly IPkcs11SigningModule _module;
    private readonly IVendorAuditWriter _auditWriter;
    private readonly ILogger _logger;
    private readonly string _purpose;

    protected Pkcs11SigningProviderBase(
        IPkcs11SigningModule module,
        IVendorAuditWriter auditWriter,
        ILogger logger,
        string purpose)
    {
        _module = module;
        _auditWriter = auditWriter;
        _logger = logger;
        _purpose = purpose;
    }

    /// <summary>Readiness probe: the same module and key, without a signing audit event.</summary>
    protected ValueTask<LicenseSigningResult> ProbeAsync(
        Pkcs11SigningKeyOptions? key, ReadOnlyMemory<byte> probePayload, CancellationToken cancellationToken) =>
        key is null || string.IsNullOrWhiteSpace(key.KeyId)
            ? ValueTask.FromResult(LicenseSigningResult.Unavailable())
            : _module.SignAsync(key, probePayload, cancellationToken);

    protected async ValueTask<LicenseSigningResult> SignAsync(
        Pkcs11SigningKeyOptions key,
        ReadOnlyMemory<byte> canonicalPayload,
        CancellationToken cancellationToken)
    {
        var auditKeyId = string.IsNullOrWhiteSpace(key?.KeyId) ? "unconfigured-v0" : key.KeyId;
        var result = await _module.SignAsync(key, canonicalPayload, cancellationToken).ConfigureAwait(false);
        var outcome = result.Succeeded ? "succeeded" : "failed";

        try
        {
            await _auditWriter.AppendAsync(
                new VendorAuditWriteRequest(
                    null,
                    $"vendor.signing.{_purpose}.{auditKeyId}.{outcome}",
                    "signing_operation",
                    null,
                    Activity.Current?.TraceId.ToString()),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not AccessViolationException)
        {
            // A signature is never returned to the caller if its audit event cannot be persisted.
            _logger.LogCritical(
                "Vendor signing audit append failed; signature result was discarded. Purpose={Purpose} KeyId={KeyId} FailureType={FailureType}.",
                _purpose,
                auditKeyId,
                exception.GetType().Name);
            return LicenseSigningResult.Unavailable();
        }

        if (result.Succeeded)
        {
            _logger.LogInformation(
                "Vendor signing operation completed. Purpose={Purpose} KeyId={KeyId} Result={Result}.",
                _purpose,
                auditKeyId,
                outcome);
        }
        else
        {
            _logger.LogWarning(
                "Vendor signing operation did not complete. Purpose={Purpose} KeyId={KeyId} Result={Result}.",
                _purpose,
                key.KeyId,
                outcome);
        }

        return result;
    }
}

/// <summary>PKCS#11-backed Vendor license signer using its license-only KeyId.</summary>
public sealed class Pkcs11LicenseSigningProvider : Pkcs11SigningProviderBase, ILicenseSigningProvider, ISigningReadinessProbe
{
    public ValueTask<LicenseSigningResult> ProbeSignAsync(ReadOnlyMemory<byte> probePayload, CancellationToken cancellationToken) =>
        ProbeAsync(_key, probePayload, cancellationToken);

    private readonly Pkcs11SigningKeyOptions _key;

    public Pkcs11LicenseSigningProvider(
        IPkcs11SigningModule module,
        IOptions<Pkcs11SigningOptions> options,
        IVendorAuditWriter auditWriter,
        ILogger<Pkcs11LicenseSigningProvider> logger)
        : base(module, auditWriter, logger, "license")
    {
        _key = options.Value.LicenseKey;
    }

    public ValueTask<LicenseSigningResult> SignAsync(
        ReadOnlyMemory<byte> canonicalPayload,
        CancellationToken cancellationToken = default) =>
        base.SignAsync(_key, canonicalPayload, cancellationToken);
}

/// <summary>PKCS#11-backed Vendor provisioning-package signer using its package-only KeyId.</summary>
public sealed class Pkcs11ProvisioningSigningProvider : Pkcs11SigningProviderBase, IProvisioningSigningProvider, ISigningReadinessProbe
{
    public ValueTask<LicenseSigningResult> ProbeSignAsync(ReadOnlyMemory<byte> probePayload, CancellationToken cancellationToken) =>
        ProbeAsync(_key, probePayload, cancellationToken);

    private readonly Pkcs11SigningKeyOptions _key;

    public Pkcs11ProvisioningSigningProvider(
        IPkcs11SigningModule module,
        IOptions<Pkcs11SigningOptions> options,
        IVendorAuditWriter auditWriter,
        ILogger<Pkcs11ProvisioningSigningProvider> logger)
        : base(module, auditWriter, logger, "provisioning")
    {
        _key = options.Value.ProvisioningKey;
    }

    public ValueTask<LicenseSigningResult> SignAsync(
        ReadOnlyMemory<byte> canonicalPayload,
        CancellationToken cancellationToken = default) =>
        base.SignAsync(_key, canonicalPayload, cancellationToken);
}

/// <summary>PKCS#11-backed Vendor offline-revocation signer using its dedicated revocation-only KeyId.</summary>
public sealed class Pkcs11OfflineRevocationSigningProvider : Pkcs11SigningProviderBase, IOfflineRevocationSigningProvider, ISigningReadinessProbe
{
    public ValueTask<LicenseSigningResult> ProbeSignAsync(ReadOnlyMemory<byte> probePayload, CancellationToken cancellationToken) =>
        ProbeAsync(_key, probePayload, cancellationToken);

    private readonly Pkcs11SigningKeyOptions _key;

    public Pkcs11OfflineRevocationSigningProvider(
        IPkcs11SigningModule module,
        IOptions<Pkcs11SigningOptions> options,
        IVendorAuditWriter auditWriter,
        ILogger<Pkcs11OfflineRevocationSigningProvider> logger)
        : base(module, auditWriter, logger, "offline-revocation")
    {
        _key = options.Value.OfflineRevocationKey;
    }

    public ValueTask<LicenseSigningResult> SignAsync(
        ReadOnlyMemory<byte> canonicalPayload,
        CancellationToken cancellationToken = default) =>
        base.SignAsync(_key, canonicalPayload, cancellationToken);
}

/// <summary>PKCS#11-backed Vendor operational-command signer using its dedicated command-only KeyId.</summary>
public sealed class Pkcs11OperationalCommandSigningProvider : Pkcs11SigningProviderBase, IOperationalCommandSigningProvider
{
    private readonly Pkcs11SigningKeyOptions? _key;

    public Pkcs11OperationalCommandSigningProvider(
        IPkcs11SigningModule module,
        IOptions<Pkcs11SigningOptions> options,
        IVendorAuditWriter auditWriter,
        ILogger<Pkcs11OperationalCommandSigningProvider> logger)
        : base(module, auditWriter, logger, "operational-command")
    {
        _key = options.Value.OperationalCommandKey;
    }

    public ValueTask<LicenseSigningResult> SignAsync(
        ReadOnlyMemory<byte> canonicalPayload,
        CancellationToken cancellationToken = default) =>
        _key is null
            ? ValueTask.FromResult(LicenseSigningResult.Unavailable())
            : base.SignAsync(_key, canonicalPayload, cancellationToken);
}

/// <summary>Readiness probe for the configured PKCS#11 module and all three purpose-separated keys.</summary>
public sealed class Pkcs11SigningHealthCheck(
    IPkcs11SigningModule module,
    IOptions<Pkcs11SigningOptions> options) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var available = await module.IsAvailableAsync(cancellationToken).ConfigureAwait(false);
        var data = new Dictionary<string, object>
        {
            ["assuranceLevel"] = options.Value.AssuranceLevel
        };
        return available
            ? HealthCheckResult.Healthy("PKCS#11 signing provider is available.", data)
            : HealthCheckResult.Unhealthy("PKCS#11 signing provider is unavailable.", data: data);
    }
}
