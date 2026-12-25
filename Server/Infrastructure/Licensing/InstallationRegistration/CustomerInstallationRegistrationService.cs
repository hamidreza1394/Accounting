using System.Data.Common;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing.InstallationRegistration;

/// <summary>
/// Offline-first registration of this customer server's installation identity with the Vendor
/// (PR #991 contract implementation). The exchange is file-based: this service exports a signed
/// request envelope into the configured exchange directory and later imports the Vendor-signed
/// response envelope from that directory. No HTTP transport is used in this phase, so no signed
/// envelope ever travels over an unverified or plaintext channel.
/// <list type="bullet">
/// <item>The private key never leaves this server; only public, secret-free metadata is exchanged.</item>
/// <item>The request is signed with the enrolled key's recorded CNG provider (TPM 2.0 or Software KSP).</item>
/// <item>AssuranceLevel is carried honestly: a SoftwareProtected (no-TPM) installation stays SoftwareProtected.</item>
/// <item>Only the latest accepted baseline decides idempotency; an older acceptance never hides a newer one.</item>
/// <item>An imported response is verified against the trusted Vendor key and bound to the exact pending request.</item>
/// <item>A consumed request cannot be accepted twice; replay, expiry and installation mismatch fail closed.</item>
/// <item>Only metadata-only audit events are written; no secret, key material or full payload is stored.</item>
/// </list>
/// </summary>
public sealed class CustomerInstallationRegistrationService(
    Data.DatabaseContext database,
    IOptions<WindowsCngLicenseInstallationKeyOptions> keyOptions,
    IOptions<Infrastructure.Provisioning.CustomerProvisioningSettings> provisioningSettings,
    IOptions<InstallationRegistrationOptions> registrationOptions,
    ILocalInstallationKeyMetadataProvider keyMetadataProvider,
    IInstallationRegistrationSigner signer,
    IInstallationServerInventoryCollector inventoryCollector,
    ITrustedKeyResolver trustedVendorKeys,
    TimeProvider timeProvider,
    ILogger<CustomerInstallationRegistrationService> logger)
{
    public const string AuditEventType = "InstallationRegistrationResult";
    public const string RequestFilePrefix = "installation-registration-request-";
    public const string RequestFileSuffix = ".json";

    private static readonly JsonSerializerOptions EnvelopeJsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly JsonSerializerOptions AuditJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Data.DatabaseContext _database = database;
    private readonly WindowsCngLicenseInstallationKeyOptions _keyOptions = keyOptions.Value;
    private readonly Infrastructure.Provisioning.CustomerProvisioningSettings _provisioningSettings = provisioningSettings.Value;
    private readonly InstallationRegistrationOptions _registrationOptions = registrationOptions.Value;
    private readonly ILocalInstallationKeyMetadataProvider _keyMetadataProvider = keyMetadataProvider;
    private readonly IInstallationRegistrationSigner _signer = signer;
    private readonly IInstallationServerInventoryCollector _inventoryCollector = inventoryCollector;
    private readonly ITrustedKeyResolver _trustedVendorKeys = trustedVendorKeys;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<CustomerInstallationRegistrationService> _logger = logger;

    /// <summary>
    /// Exports one signed registration request file into the configured exchange directory.
    /// The request is only produced when the current facts differ from the latest accepted
    /// baseline; an unchanged, already-accepted installation answers AlreadyRegistered instead.
    /// </summary>
    public async Task<CustomerInstallationRegistrationOutcome> ExportRequestAsync(
        CancellationToken cancellationToken = default)
    {
        if (!_registrationOptions.Enabled)
            return Failure("installation_registration_disabled");

        if (!TryGetExchangeDirectory(out var exchangeDirectory, out var exchangeError))
            return Failure(exchangeError!);

        var installationId = _provisioningSettings.InstallationId;
        var customerReference = _provisioningSettings.CustomerReference;
        if (string.IsNullOrWhiteSpace(installationId) || string.IsNullOrWhiteSpace(customerReference))
            return Failure("installation_identity_configuration_invalid");

        var currentIdentity = await LoadCurrentIdentityAsync(installationId, cancellationToken);
        if (currentIdentity is null)
            return Failure("installation_identity_not_enrolled");

        var nowUtc = _timeProvider.GetUtcNow().ToUniversalTime();
        var softwareConsent = currentIdentity.SoftwareProviderRiskAcceptedAtUtc is not null;

        var (keyResolution, keyMetadata, signingOptions) =
            await ResolveEnrolledKeyAsync(currentIdentity, softwareConsent, cancellationToken);
        if (keyResolution is not null)
            return await RecordFailureAsync(
                keyResolution, installationId, currentIdentity.KeyId, cancellationToken);

        InstallationServerInventoryFacts facts;
        try
        {
            facts = _inventoryCollector.Collect(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(
                "Server inventory collection failed. ExceptionType={ExceptionType}.",
                exception.GetType().Name);
            return await RecordFailureAsync(
                "installation_inventory_unavailable", installationId, currentIdentity.KeyId, cancellationToken);
        }

        var (sqlVersion, sqlEdition) = await TryReadSqlServerFactsAsync(cancellationToken);
        facts = WindowsInstallationServerInventoryCollector.WithSqlServerFacts(facts, sqlVersion, sqlEdition);

        var productVersion = ResolveProductVersion();
        InstallationHardwareProfile hardwareProfile;
        InstallationSoftwareProfile softwareProfile;
        try
        {
            hardwareProfile = InstallationRegistrationProfileMapper.MapHardware(facts);
            softwareProfile = InstallationRegistrationProfileMapper.MapSoftware(facts, productVersion);
        }
        catch (InvalidOperationException exception)
        {
            _logger.LogError(
                "The collected server inventory could not be mapped to the contract. {Message}", exception.Message);
            return await RecordFailureAsync(
                "installation_inventory_invalid", installationId, currentIdentity.KeyId, cancellationToken);
        }

        var hardwareDigest = InstallationRegistrationContract.ComputeHardwareProfileSha256(hardwareProfile);
        var softwareDigest = ComputeSoftwareProfileSha256(softwareProfile);

        // The product code comes from the server's own current, still-valid installed license
        // payload — the authoritative product source of this installation. A configuration default
        // can never invent a product the Vendor catalog does not sell; an expired or not-yet-valid
        // license fails closed before every success path, including the cached-acceptance shortcut.
        var productCode = await TryResolveCurrentLicensedProductCodeAsync(installationId, nowUtc, cancellationToken);
        if (string.IsNullOrWhiteSpace(productCode))
            return await RecordFailureAsync(
                "installation_registration_product_code_unavailable", installationId, currentIdentity.KeyId, cancellationToken);

        // Only the latest accepted baseline counts: if the latest acceptance matches the current
        // facts, nothing is re-exported; if a newer baseline exists (even when the customer later
        // rolled back to older facts), a new request is produced so the Vendor can decide.
        var latestAccepted = await FindLatestAcceptedRegistrationAsync(installationId, cancellationToken);
        if (latestAccepted is not null &&
            string.Equals(latestAccepted.PublicKeyFingerprint, keyMetadata!.PublicKeyFingerprint, StringComparison.Ordinal) &&
            string.Equals(latestAccepted.HardwareProfileSha256, hardwareDigest, StringComparison.Ordinal) &&
            string.Equals(latestAccepted.SoftwareProfileSha256, softwareDigest, StringComparison.Ordinal))
        {
            return new CustomerInstallationRegistrationOutcome(
                true, true, InstallationRegistrationContract.DecisionAccepted,
                latestAccepted.VendorInstallationReference,
                latestAccepted.AssuranceLevel ?? currentIdentity.AssuranceLevel, null,
                latestAccepted.RequestId);
        }

        InstallationRegistrationRequest request;
        string requestJson;
        byte[] signature;
        InstallationRegistrationRequestEnvelope envelope;
        try
        {
            request = InstallationRegistrationRequestFactory.CreateRequest(
                keyMetadata!, currentIdentity.KeyVersion, installationId, customerReference,
                productCode, productVersion, hardwareProfile, softwareProfile,
                nowUtc, InstallationRegistrationRequestFactory.CreateNonce());
            requestJson = InstallationRegistrationContract.SerializeRequest(request);
            signature = _signer.SignCanonicalRequest(
                installationId, signingOptions!,
                InstallationRegistrationRequestFactory.GetCanonicalRequestBytes(requestJson), softwareConsent);
            envelope = InstallationRegistrationRequestFactory.CreateEnvelope(request, requestJson, signature);
        }
        catch (Exception exception) when (exception is ArgumentException or
            System.Security.Cryptography.CryptographicException or PlatformNotSupportedException or
            InvalidOperationException)
        {
            _logger.LogError(
                "The registration request could not be signed. KeyId={KeyId} ExceptionType={ExceptionType}.",
                keyMetadata?.KeyId, exception.GetType().Name);
            return await RecordFailureAsync(
                "installation_registration_signing_failed", installationId, currentIdentity.KeyId, cancellationToken);
        }

        if (!InstallationRegistrationContract.TryValidateAndVerifyRequest(
                envelope, nowUtc, out var verifiedRequest, out var requestErrorCode) ||
            verifiedRequest is null)
        {
            // A locally produced request must always satisfy the contract; reaching this branch is a defect.
            _logger.LogError(
                "The locally built registration request failed contract verification. ErrorCode={ErrorCode}.",
                requestErrorCode);
            return await RecordFailureAsync(
                "installation_registration_request_invalid", installationId, currentIdentity.KeyId, cancellationToken);
        }

        var requestFilePath = GetRequestFilePath(exchangeDirectory, request.RequestId);
        try
        {
            await WriteFileAtomicallyAsync(
                requestFilePath, JsonSerializer.Serialize(envelope, EnvelopeJsonOptions), cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogError(
                "The registration request file could not be written. ExceptionType={ExceptionType}.",
                exception.GetType().Name);
            return await RecordFailureAsync(
                "installation_registration_request_file_failed", installationId, currentIdentity.KeyId, cancellationToken);
        }

        await WriteAuditAsync(installationId, keyMetadata!.KeyId, new
        {
            requestId = request.RequestId,
            outcome = "request_exported",
            assuranceLevel = currentIdentity.AssuranceLevel,
            publicKeyFingerprint = keyMetadata.PublicKeyFingerprint,
            hardwareProfileSha256 = hardwareDigest,
            softwareProfileSha256 = softwareDigest
        }, cancellationToken);

        return new CustomerInstallationRegistrationOutcome(
            true, false, null, null, currentIdentity.AssuranceLevel, null,
            request.RequestId, requestFilePath);
    }

    /// <summary>
    /// Imports the Vendor-signed response envelope file from the exchange directory, verifies the
    /// Vendor signature with the configured trusted key, checks the full binding with the pending
    /// request and accepts the decision exactly once.
    /// </summary>
    public async Task<CustomerInstallationRegistrationOutcome> ImportResponseAsync(
        string? responseFilePath,
        CancellationToken cancellationToken = default)
    {
        if (!_registrationOptions.Enabled)
            return Failure("installation_registration_disabled");

        if (!TryGetExchangeDirectory(out var exchangeDirectory, out var exchangeError))
            return Failure(exchangeError!);

        var installationId = _provisioningSettings.InstallationId;
        var customerReference = _provisioningSettings.CustomerReference;
        if (string.IsNullOrWhiteSpace(installationId) || string.IsNullOrWhiteSpace(customerReference))
            return Failure("installation_identity_configuration_invalid");

        if (!TryResolveExchangeFile(exchangeDirectory, responseFilePath, out var resolvedResponsePath))
            return await RecordFailureAsync(
                "installation_registration_response_file_invalid", installationId, null, cancellationToken);

        var nowUtc = _timeProvider.GetUtcNow().ToUniversalTime();
        var currentIdentity = await LoadCurrentIdentityAsync(installationId, cancellationToken);
        if (currentIdentity is null)
            return Failure("installation_identity_not_enrolled");

        string responseFileText;
        try
        {
            var fileInfo = new FileInfo(resolvedResponsePath);
            if (!fileInfo.Exists || fileInfo.Length == 0 || fileInfo.Length > _registrationOptions.MaxResponseFileBytes)
                return await RecordFailureAsync(
                    "installation_registration_response_file_invalid", installationId, currentIdentity.KeyId, cancellationToken);
            responseFileText = await File.ReadAllTextAsync(resolvedResponsePath, Encoding.UTF8, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning(
                "The registration response file could not be read. ExceptionType={ExceptionType}.",
                exception.GetType().Name);
            return await RecordFailureAsync(
                "installation_registration_response_file_invalid", installationId, currentIdentity.KeyId, cancellationToken);
        }

        var responseEnvelopeSha256 = Sha256Hex(responseFileText);

        InstallationRegistrationResponseEnvelope? responseEnvelope;
        try
        {
            responseEnvelope = JsonSerializer.Deserialize<InstallationRegistrationResponseEnvelope>(
                responseFileText, EnvelopeJsonOptions);
        }
        catch (JsonException)
        {
            responseEnvelope = null;
        }

        if (responseEnvelope is null ||
            string.IsNullOrWhiteSpace(responseEnvelope.ResponseJson) ||
            responseEnvelope.ResponseJson.Length > InstallationRegistrationContract.MaxResponseJsonChars)
            return await RecordFailureAsync(
                "installation_registration_response_file_invalid", installationId, currentIdentity.KeyId, cancellationToken);

        if (!_trustedVendorKeys.TryResolve(responseEnvelope.KeyId, out var trustedVendorKey) ||
            trustedVendorKey is null || trustedVendorKey.Retired)
            return await RecordFailureAsync(
                "installation_registration_vendor_key_untrusted", installationId, currentIdentity.KeyId, cancellationToken);

        string? responseRequestId;
        try
        {
            responseRequestId = JsonSerializer.Deserialize<InstallationRegistrationResponse>(
                responseEnvelope.ResponseJson, EnvelopeJsonOptions)?.RequestId;
        }
        catch (JsonException)
        {
            responseRequestId = null;
        }

        if (string.IsNullOrWhiteSpace(responseRequestId))
            return await RecordFailureAsync(
                "installation_registration_response_file_invalid", installationId, currentIdentity.KeyId, cancellationToken);

        if (!IsRequestIdFileNameSafe(responseRequestId))
            return await RecordFailureAsync(
                "installation_registration_response_file_invalid", installationId, currentIdentity.KeyId, cancellationToken,
                new { requestId = responseRequestId });

        // A recorded decision reconciles the import regardless of the request's expiry: the
        // response was already verified and committed, so only the file operations may be missing.
        // The recorded envelope digest must match the presented file exactly — a different file
        // with the same request id is never treated as the recorded outcome.
        var reconciled = await TryReconcileRecordedImportAsync(
            exchangeDirectory, responseRequestId, responseEnvelopeSha256, installationId, currentIdentity,
            cancellationToken);
        if (reconciled is not null)
            return reconciled;

        var pending = await FindPendingRequestAsync(exchangeDirectory, responseRequestId, cancellationToken);
        if (pending is null)
            return await RecordFailureAsync(
                "installation_registration_request_not_found", installationId, currentIdentity.KeyId, cancellationToken,
                new { requestId = responseRequestId });

        if (!InstallationRegistrationContract.TryValidateAndVerifyRequest(
                pending, nowUtc, out var verifiedRequest, out var pendingErrorCode) ||
            verifiedRequest is null)
            return await RecordFailureAsync(
                "installation_registration_request_invalid", installationId, currentIdentity.KeyId, cancellationToken,
                new { vendorErrorCode = pendingErrorCode });

        if (!string.Equals(verifiedRequest.InstallationId, installationId, StringComparison.Ordinal) ||
            !string.Equals(verifiedRequest.CustomerReference, customerReference, StringComparison.Ordinal))
            return await RecordFailureAsync(
                "installation_registration_request_scope_mismatch", installationId, currentIdentity.KeyId, cancellationToken);

        var validityHours = Math.Clamp(_registrationOptions.RequestValidityHours, 1, 24 * 30);
        if (verifiedRequest.CreatedAtUtc.AddHours(validityHours) < nowUtc)
            return await RecordFailureAsync(
                "installation_registration_request_expired", installationId, currentIdentity.KeyId, cancellationToken,
                new { requestId = verifiedRequest.RequestId });

        if (!string.Equals(verifiedRequest.Identity.KeyId, currentIdentity.KeyId, StringComparison.Ordinal) ||
            !string.Equals(verifiedRequest.Identity.PublicKeyFingerprintSha256, currentIdentity.PublicKeyFingerprint, StringComparison.Ordinal) ||
            !string.Equals(verifiedRequest.Identity.AssuranceLevel, currentIdentity.AssuranceLevel, StringComparison.Ordinal) ||
            verifiedRequest.Identity.KeyVersion != currentIdentity.KeyVersion)
            return await RecordFailureAsync(
                "installation_registration_identity_changed", installationId, currentIdentity.KeyId, cancellationToken);

        if (!InstallationRegistrationContract.TryValidateAndVerifyResponse(
                responseEnvelope, trustedVendorKey.PublicKeySpki, verifiedRequest, nowUtc,
                out var response, out var responseErrorCode) ||
            response is null)
        {
            _logger.LogError(
                "The Vendor registration response failed verification. ErrorCode={ErrorCode}.", responseErrorCode);
            return await RecordFailureAsync(
                "installation_registration_response_verification_failed", installationId, currentIdentity.KeyId,
                cancellationToken, new { vendorErrorCode = responseErrorCode });
        }

        // Durable acceptance first, consumption marker second: the audit event IS the durable
        // accepted state of this server. A SaveChanges failure is never reported as success and
        // never leaves a consumed marker without a recorded decision. Concurrent imports of the
        // same response serialize on a per-request file lock, so exactly one audit row exists and
        // the loser completes the marker and returns the recorded outcome.
        var hardwareDigest = InstallationRegistrationContract.ComputeHardwareProfileSha256(verifiedRequest.Hardware);
        var softwareDigest = ComputeSoftwareProfileSha256(verifiedRequest.Software);
        try
        {
            var importLockPath = Path.Combine(exchangeDirectory, "consumed",
                $"import-{ValidateRequestIdForFileName(response.RequestId)}.lock");
            Directory.CreateDirectory(Path.GetDirectoryName(importLockPath)!);
            await using var importLock = new FileStream(
                importLockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

            var alreadyRecorded = await FindDecidedStateAsync(installationId, response.RequestId, cancellationToken);
            if (alreadyRecorded is null)
            {
                try
                {
                    await PersistDecisionStateAsync(installationId, currentIdentity.KeyId, response,
                        currentIdentity.AssuranceLevel, currentIdentity.PublicKeyFingerprint,
                        hardwareDigest, softwareDigest, responseEnvelopeSha256, cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    _logger.LogError(
                        "The installation registration decision state could not be persisted durably. ExceptionType={ExceptionType}.",
                        exception.GetType().Name);
                    return Failure("installation_registration_decision_state_not_persisted");
                }
            }

            try
            {
                MarkConsumed(exchangeDirectory, response.RequestId);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                _logger.LogError(
                    "The registration response could not be marked consumed. ExceptionType={ExceptionType}.",
                    exception.GetType().Name);
                return await RecordFailureAsync(
                    "installation_registration_response_file_failed", installationId, currentIdentity.KeyId, cancellationToken);
            }

            TryArchiveConsumedRequestFile(exchangeDirectory, response.RequestId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogError(
                "The registration import lock could not be acquired. ExceptionType={ExceptionType}.",
                exception.GetType().Name);
            return await RecordFailureAsync(
                "installation_registration_response_file_failed", installationId, currentIdentity.KeyId, cancellationToken);
        }

        return new CustomerInstallationRegistrationOutcome(
            true, false, response.Decision, response.VendorInstallationReference,
            currentIdentity.AssuranceLevel, response.ErrorCode, response.RequestId, resolvedResponsePath);
    }

    private async Task<Domain.InstallationIdentity?> LoadCurrentIdentityAsync(
        string installationId, CancellationToken cancellationToken) =>
        await _database.InstallationIdentities
            .AsNoTracking()
            .Where(item => item.InstallationId == installationId &&
                           item.State == Domain.InstallationIdentity.StateCurrent)
            .OrderByDescending(item => item.KeyVersion)
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Reads the enrolled key metadata and derives the exact signing options from the recorded
    /// provider. The provider is never guessed and never falls back during signing: a metadata or
    /// identity mismatch fails closed before any signature is produced.
    /// </summary>
    private async Task<EnrolledKey> ResolveEnrolledKeyAsync(
        Domain.InstallationIdentity identity,
        bool softwareConsent,
        CancellationToken cancellationToken)
    {

        var expectedAssurance = identity.ProviderName switch
        {
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName => LicenseInstallationKeyAssurance.HardwareTpm,
            WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName => LicenseInstallationKeyAssurance.SoftwareProtected,
            _ => (LicenseInstallationKeyAssurance?)null
        };
        if (expectedAssurance is null ||
            !string.Equals(identity.AssuranceLevel, expectedAssurance.ToString(), StringComparison.Ordinal) ||
            identity.KeyVersion != _keyOptions.KeyVersion)
        {
            _logger.LogError(
                "The enrolled installation identity key metadata is inconsistent. KeyId={KeyId}.",
                identity.KeyId);
            return new("installation_identity_key_mismatch", null, null);
        }

        WindowsCngLicenseInstallationKeyProvisioningResult keyMetadata;
        try
        {
            keyMetadata = await _keyMetadataProvider.ReadExistingAsync(
                identity.InstallationId, softwareConsent, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(
                "The enrolled installation identity key is unavailable for registration. KeyId={KeyId} ExceptionType={ExceptionType}.",
                identity.KeyId, exception.GetType().Name);
            return new("installation_identity_key_unavailable", null, null);
        }

        if (!string.Equals(keyMetadata.KeyId, identity.KeyId, StringComparison.Ordinal) ||
            keyMetadata.Assurance != expectedAssurance ||
            !string.Equals(keyMetadata.ProviderName, identity.ProviderName, StringComparison.Ordinal))
        {
            _logger.LogError(
                "The enrolled installation identity key does not match the recorded provider or key id. KeyId={KeyId}.",
                identity.KeyId);
            return new("installation_identity_key_provider_mismatch", null, null);
        }

        // Build the signing options from the verified provider metadata, keeping the approved key
        // version and machine scope and never upgrading SoftwareProtected to HardwareTpm.
        var signingOptions = new WindowsCngLicenseInstallationKeyOptions
        {
            ProviderName = keyMetadata.ProviderName,
            KeyVersion = identity.KeyVersion,
            MachineKey = _keyOptions.MachineKey
        };
        return new(null, keyMetadata, signingOptions);
    }

    private sealed record EnrolledKey(
        string? ErrorCode,
        WindowsCngLicenseInstallationKeyProvisioningResult? Metadata,
        WindowsCngLicenseInstallationKeyOptions? SigningOptions);

    private bool TryGetExchangeDirectory(out string exchangeDirectory, out string? errorCode)
    {
        exchangeDirectory = string.Empty;
        errorCode = null;
        if (string.IsNullOrWhiteSpace(_registrationOptions.ExchangeDirectory) ||
            !Path.IsPathFullyQualified(_registrationOptions.ExchangeDirectory))
        {
            errorCode = "installation_registration_exchange_unconfigured";
            return false;
        }

        exchangeDirectory = Path.GetFullPath(_registrationOptions.ExchangeDirectory);
        try
        {
            Directory.CreateDirectory(exchangeDirectory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogError(
                "The exchange directory could not be created. ExceptionType={ExceptionType}.",
                exception.GetType().Name);
            errorCode = "installation_registration_exchange_unavailable";
            return false;
        }
        return true;
    }

    private static bool TryResolveExchangeFile(string exchangeDirectory, string? candidatePath, out string resolvedPath)
    {
        resolvedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(candidatePath))
            return false;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(candidatePath);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        var root = exchangeDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
            Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!fullPath.StartsWith(root, comparison) || fullPath.Length <= root.Length)
            return false;

        resolvedPath = fullPath;
        return true;
    }

    private static string GetRequestFilePath(string exchangeDirectory, string requestId) =>
        Path.Combine(exchangeDirectory,
            $"{RequestFilePrefix}{ValidateRequestIdForFileName(requestId)}{RequestFileSuffix}");

    private static bool IsRequestIdFileNameSafe(string requestId) =>
        requestId.Length is >= 1 and <= 128 &&
        requestId.All(character => char.IsLetterOrDigit(character) || character is '-' or '_');

    private static string ValidateRequestIdForFileName(string requestId)
    {
        if (!IsRequestIdFileNameSafe(requestId))
            throw new InvalidOperationException("The registration request identifier is not file-name safe.");
        return requestId;
    }

    private static string GetConsumedMarkerPath(string exchangeDirectory, string requestId) =>
        Path.Combine(exchangeDirectory, "consumed", ValidateRequestIdForFileName(requestId) + ".consumed");

    private bool IsConsumed(string exchangeDirectory, string requestId) =>
        File.Exists(GetConsumedMarkerPath(exchangeDirectory, requestId));

    private void MarkConsumed(string exchangeDirectory, string requestId)
    {
        var markerPath = GetConsumedMarkerPath(exchangeDirectory, requestId);
        Directory.CreateDirectory(Path.GetDirectoryName(markerPath)!);
        File.WriteAllText(markerPath, DateTimeOffset.UtcNow.ToString("O"));
    }

    private void TryArchiveConsumedRequestFile(string exchangeDirectory, string requestId)
    {
        try
        {
            var requestPath = GetRequestFilePath(exchangeDirectory, requestId);
            if (File.Exists(requestPath))
                File.Delete(requestPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The consumed marker already blocks replay; keeping the request file is harmless.
            _logger.LogWarning(
                "The consumed registration request file could not be removed. ExceptionType={ExceptionType}.",
                exception.GetType().Name);
        }
    }

    private async Task<InstallationRegistrationRequestEnvelope?> FindPendingRequestAsync(
        string exchangeDirectory,
        string requestId,
        CancellationToken cancellationToken)
    {
        string[] candidates;
        try
        {
            candidates = Directory.GetFiles(
                exchangeDirectory, $"{RequestFilePrefix}*{RequestFileSuffix}", SearchOption.TopDirectoryOnly);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        foreach (var candidate in candidates)
        {
            try
            {
                var info = new FileInfo(candidate);
                if (!info.Exists || info.Length == 0 || info.Length > 128 * 1024)
                    continue;
                var text = await File.ReadAllTextAsync(candidate, Encoding.UTF8, cancellationToken);
                var envelope = JsonSerializer.Deserialize<InstallationRegistrationRequestEnvelope>(
                    text, EnvelopeJsonOptions);
                if (envelope is null ||
                    string.IsNullOrWhiteSpace(envelope.RequestJson) ||
                    envelope.RequestJson.Length > InstallationRegistrationContract.MaxRequestJsonChars)
                    continue;
                var parsedRequest = JsonSerializer.Deserialize<InstallationRegistrationRequest>(
                    envelope.RequestJson, EnvelopeJsonOptions);
                if (parsedRequest is not null &&
                    string.Equals(parsedRequest.RequestId, requestId, StringComparison.Ordinal))
                    return envelope;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                // An unreadable or malformed pending file cannot bind the response; keep scanning.
            }
        }

        return null;
    }

    private static async Task WriteFileAtomicallyAsync(
        string path, string content, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var temporaryPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(temporaryPath, content, new UTF8Encoding(false), cancellationToken);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Best-effort cleanup of the temporary file.
            }
        }
    }

    private async Task<CustomerInstallationRegistrationOutcome> RecordFailureAsync(
        string errorCode,
        string installationId,
        string? keyId,
        CancellationToken cancellationToken,
        object? details = null)
    {
        await WriteAuditAsync(installationId, keyId, new
        {
            errorCode,
            details
        }, cancellationToken);
        return Failure(errorCode);
    }

    private async Task WriteAuditAsync(
        string installationId, string? keyId, object details, CancellationToken cancellationToken)
    {
        try
        {
            _database.SecurityAuditEvents.Add(new Domain.SecurityAuditEvent
            {
                EventType = AuditEventType,
                EntityType = "InstallationIdentity",
                EntityId = Sha256Hex(installationId),
                OccurredAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
                DetailsJson = JsonSerializer.Serialize(new
                {
                    keyId,
                    details
                }, AuditJsonOptions)
            });
            await _database.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A metadata-only audit failure must never mask the registration outcome; the caller
            // still returns the real result and the failure is observable through logging.
            _logger.LogError(
                "The installation registration audit event could not be written. ExceptionType={ExceptionType}.",
                exception.GetType().Name);
        }
    }

    /// <summary>
    /// Resolves the product code from this server's current installed license payload. The stored
    /// envelope was fully validated (signature and binding) at import time and is the authoritative
    /// product source of the installation; there is deliberately no configuration fallback that
    /// could claim a product the Vendor catalog does not sell. An expired or not-yet-valid license
    /// payload cannot supply a product code: the export fails closed.
    /// </summary>
    private async Task<string?> TryResolveCurrentLicensedProductCodeAsync(
        string installationId, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        try
        {
            var current = await _database.InstalledLicenses.AsNoTracking()
                .SingleOrDefaultAsync(item => item.InstallationId == installationId &&
                                               item.State == Domain.InstalledLicense.StateCurrent, cancellationToken);
            if (current is null || string.IsNullOrWhiteSpace(current.PayloadJson))
                return null;
            return CanonicalJson.TryParsePayload(current.PayloadJson, out var payload, out _) &&
                   !string.IsNullOrWhiteSpace(payload?.ProductCode) &&
                   (payload.NotBeforeUtc is null || payload.NotBeforeUtc <= nowUtc) &&
                   (payload.ExpiresAtUtc is null || payload.ExpiresAtUtc > nowUtc)
                ? payload.ProductCode
                : null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(
                "The installed license product code could not be resolved. ExceptionType={ExceptionType}.",
                exception.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// Deterministic reconciliation of an already-recorded import, used before any expiry or
    /// verification gate: when the durable decision state exists and the presented file is the
    /// exact verified envelope (digest match), the missing file operations are completed and the
    /// recorded outcome is returned again — never a second decision. A different file with the
    /// same request id, or a consumed request without a recorded decision, stays a replay failure.
    /// </summary>
    private async Task<CustomerInstallationRegistrationOutcome?> TryReconcileRecordedImportAsync(
        string exchangeDirectory,
        string responseRequestId,
        string responseEnvelopeSha256,
        string installationId,
        Domain.InstallationIdentity currentIdentity,
        CancellationToken cancellationToken)
    {
        var recorded = await FindDecidedStateAsync(installationId, responseRequestId, cancellationToken);
        if (recorded is null)
            return null;

        if (!string.Equals(recorded.EnvelopeSha256, responseEnvelopeSha256, StringComparison.Ordinal))
            return await RecordFailureAsync(
                "installation_registration_response_replayed", installationId, currentIdentity.KeyId, cancellationToken,
                new { requestId = responseRequestId });

        try
        {
            MarkConsumed(exchangeDirectory, responseRequestId);
            TryArchiveConsumedRequestFile(exchangeDirectory, responseRequestId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            _logger.LogError(
                "The recorded registration response could not complete its file operations. ExceptionType={ExceptionType}.",
                exception.GetType().Name);
            return await RecordFailureAsync(
                "installation_registration_response_file_failed", installationId, currentIdentity.KeyId, cancellationToken);
        }

        return new CustomerInstallationRegistrationOutcome(
            true, true, recorded.Decision, recorded.VendorInstallationReference,
            recorded.AssuranceLevel ?? currentIdentity.AssuranceLevel, recorded.VendorErrorCode,
            responseRequestId, null);
    }

    /// <summary>
    /// Persists the Vendor decision state durably (audit event) BEFORE the response is marked
    /// consumed. This write is critical: its failure must fail the import so the response file
    /// stays importable and a retry can complete the decision without losing anything.
    /// </summary>
    private async Task PersistDecisionStateAsync(
        string installationId,
        string? keyId,
        InstallationRegistrationResponse response,
        string? assuranceLevel,
        string? publicKeyFingerprint,
        string hardwareDigest,
        string softwareDigest,
        string responseEnvelopeSha256,
        CancellationToken cancellationToken)
    {
        _database.SecurityAuditEvents.Add(new Domain.SecurityAuditEvent
        {
            EventType = AuditEventType,
            EntityType = "InstallationIdentity",
            EntityId = Sha256Hex(installationId),
            OccurredAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
            DetailsJson = JsonSerializer.Serialize(new
            {
                keyId,
                details = new RegistrationAuditDetails(
                    response.RequestId,
                    response.Decision,
                    response.VendorInstallationReference,
                    assuranceLevel,
                    publicKeyFingerprint,
                    hardwareDigest,
                    softwareDigest,
                    response.BaselineVersion,
                    response.ErrorCode,
                    responseEnvelopeSha256)
            }, AuditJsonOptions)
        });
        await _database.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Returns the latest accepted registration recorded locally. Historical acceptances are never
    /// considered, and the comparison is anchored on the Vendor-signed baseline version first:
    /// a local import timestamp can never promote an older acceptance over a newer one, even when
    /// responses arrive out of order or share the same import timestamp.
    /// </summary>
    private async Task<AcceptedRegistrationSummary?> FindLatestAcceptedRegistrationAsync(
        string installationId, CancellationToken cancellationToken)
    {
        try
        {
            var entityId = Sha256Hex(installationId);
            var events = await _database.SecurityAuditEvents
                .AsNoTracking()
                .Where(item => item.EventType == AuditEventType && item.DetailsJson != null &&
                               item.EntityId == entityId)
                .OrderByDescending(item => item.OccurredAtUtc)
                .ThenByDescending(item => item.Id)
                .Select(item => item.DetailsJson)
                .ToListAsync(cancellationToken);

            AcceptedRegistrationSummary? latest = null;
            foreach (var detailsJson in events)
            {
                try
                {
                    var payload = JsonSerializer.Deserialize<RegistrationAuditPayload>(detailsJson!, AuditJsonOptions);
                    if (payload?.Details is not { } details ||
                        !string.Equals(details.Decision, InstallationRegistrationContract.DecisionAccepted, StringComparison.Ordinal))
                        continue;

                    var candidate = new AcceptedRegistrationSummary(
                        details.RequestId,
                        details.VendorInstallationReference,
                        details.AssuranceLevel,
                        details.PublicKeyFingerprint,
                        details.HardwareProfileSha256,
                        details.SoftwareProfileSha256,
                        details.BaselineVersion);
                    // Events arrive newest-first; a candidate wins only with a strictly higher
                    // Vendor-signed baseline version, so the newest event is the tiebreaker and an
                    // out-of-order import of an older version can never displace the newer one.
                    if (latest is null || (candidate.BaselineVersion ?? 0) > (latest.BaselineVersion ?? 0))
                        latest = candidate;
                }
                catch (JsonException)
                {
                    // An unreadable historical audit row cannot prove registration; keep scanning.
                }
            }
            return latest;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(
                "The registration audit trail could not be read. ExceptionType={ExceptionType}.",
                exception.GetType().Name);
        }

        return null;
    }

    /// <summary>Reads the durable decision state recorded for one response request id.</summary>
    private async Task<RegistrationAuditDetails?> FindDecidedStateAsync(
        string installationId, string requestId, CancellationToken cancellationToken)
    {
        try
        {
            var entityId = Sha256Hex(installationId);
            var events = await _database.SecurityAuditEvents
                .AsNoTracking()
                .Where(item => item.EventType == AuditEventType && item.DetailsJson != null &&
                               item.EntityId == entityId)
                .OrderByDescending(item => item.OccurredAtUtc)
                .ThenByDescending(item => item.Id)
                .Select(item => item.DetailsJson)
                .ToListAsync(cancellationToken);

            foreach (var detailsJson in events)
            {
                try
                {
                    var payload = JsonSerializer.Deserialize<RegistrationAuditPayload>(detailsJson!, AuditJsonOptions);
                    var details = payload?.Details;
                    if (details is not null &&
                        string.Equals(details.RequestId, requestId, StringComparison.Ordinal) &&
                        details.Decision is InstallationRegistrationContract.DecisionAccepted or
                            InstallationRegistrationContract.DecisionPendingReview or
                            InstallationRegistrationContract.DecisionRejected)
                        return details;
                }
                catch (JsonException)
                {
                    // An unreadable historical audit row cannot prove a recorded decision.
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(
                "The registration decision trail could not be read. ExceptionType={ExceptionType}.",
                exception.GetType().Name);
        }

        return null;
    }

    private async Task<(string? ProductVersion, string? Edition)> TryReadSqlServerFactsAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            var connection = _database.Database.GetDbConnection();
            return await WindowsInstallationServerInventoryCollector.TryReadSqlServerFactsAsync(
                connection, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException &&
            exception is InvalidOperationException or DbException or NotSupportedException)
        {
            return (null, null);
        }
    }

    private static string ResolveProductVersion()
    {
        var informational = System.Reflection.Assembly.GetEntryAssembly()?
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
            return informational;

        var version = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version;
        return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
    }

    private static CustomerInstallationRegistrationOutcome Failure(string errorCode) =>
        new(false, false, null, null, null, errorCode);

    /// <summary>
    /// Deterministic digest of the software profile, used only for the local idempotency check
    /// (mirrors the contract's canonical serialization semantics: camelCase, no indentation).
    /// </summary>
    private static string ComputeSoftwareProfileSha256(InstallationSoftwareProfile software) =>
        System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(software, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = false,
            })))).ToLowerInvariant();

    private static string Sha256Hex(string value) =>
        System.Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private sealed record RegistrationAuditPayload(string? KeyId, RegistrationAuditDetails? Details);

    private sealed record RegistrationAuditDetails(
        string? RequestId,
        string? Decision,
        string? VendorInstallationReference,
        string? AssuranceLevel,
        string? PublicKeyFingerprint,
        string? HardwareProfileSha256,
        string? SoftwareProfileSha256,
        int? BaselineVersion = null,
        string? VendorErrorCode = null,
        string? EnvelopeSha256 = null);

    /// <summary>Public summary of the latest accepted registration found in the local audit trail.</summary>
    public sealed record AcceptedRegistrationSummary(
        string? RequestId,
        string? VendorInstallationReference,
        string? AssuranceLevel,
        string? PublicKeyFingerprint,
        string? HardwareProfileSha256,
        string? SoftwareProfileSha256,
        int? BaselineVersion = null);
}
