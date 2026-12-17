using System.Data.Common;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing.InstallationRegistration;

/// <summary>
/// Automatic registration of this customer server's installation identity with the Vendor before
/// the final activation bundle is issued. It extends (never replaces) the existing enrollment:
/// the enrolled installation key is reused, the real server inventory is collected on Windows,
/// the PR #991 contract request is signed with the non-exportable key and the Vendor's signed
/// response is verified against the configured trusted Vendor key before anything is stored.
/// <list type="bullet">
/// <item>The private key never leaves this server; only public, secret-free metadata is sent.</item>
/// <item>AssuranceLevel is carried honestly: a SoftwareProtected (no-TPM) installation stays SoftwareProtected.</item>
/// <item>Retries are idempotent: an already-accepted registration with the same key fingerprint and
/// hardware digest is not re-submitted, and the Vendor deduplicates by request identity.</item>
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
    IHttpClientFactory httpClientFactory,
    TimeProvider timeProvider,
    ILogger<CustomerInstallationRegistrationService> logger)
{
    public const string AuditEventType = "InstallationRegistrationResult";
    private static readonly JsonSerializerOptions EnvelopeJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Data.DatabaseContext _database = database;
    private readonly WindowsCngLicenseInstallationKeyOptions _keyOptions = keyOptions.Value;
    private readonly Infrastructure.Provisioning.CustomerProvisioningSettings _provisioningSettings = provisioningSettings.Value;
    private readonly InstallationRegistrationOptions _registrationOptions = registrationOptions.Value;
    private readonly ILocalInstallationKeyMetadataProvider _keyMetadataProvider = keyMetadataProvider;
    private readonly IInstallationRegistrationSigner _signer = signer;
    private readonly IInstallationServerInventoryCollector _inventoryCollector = inventoryCollector;
    private readonly ITrustedKeyResolver _trustedVendorKeys = trustedVendorKeys;
    private readonly IHttpClientFactory _httpClientFactory = httpClientFactory;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<CustomerInstallationRegistrationService> _logger = logger;

    public async Task<CustomerInstallationRegistrationOutcome> RegisterAsync(
        CancellationToken cancellationToken = default)
    {
        if (!_registrationOptions.Enabled)
            return Failure("installation_registration_disabled");

        var installationId = _provisioningSettings.InstallationId;
        var customerReference = _provisioningSettings.CustomerReference;
        if (string.IsNullOrWhiteSpace(installationId) || string.IsNullOrWhiteSpace(customerReference))
            return Failure("installation_identity_configuration_invalid");

        if (!Uri.TryCreate(_registrationOptions.VendorBaseUrl, UriKind.Absolute, out var vendorBase) ||
            vendorBase.Scheme != Uri.UriSchemeHttps)
            return Failure("installation_registration_vendor_unconfigured");

        var currentIdentity = await _database.InstallationIdentities
            .AsNoTracking()
            .Where(item => item.InstallationId == installationId &&
                           item.State == Domain.InstallationIdentity.StateCurrent)
            .OrderByDescending(item => item.KeyVersion)
            .FirstOrDefaultAsync(cancellationToken);
        if (currentIdentity is null)
            return Failure("installation_identity_not_enrolled");

        var nowUtc = _timeProvider.GetUtcNow().ToUniversalTime();
        var softwareConsent = currentIdentity.SoftwareProviderRiskAcceptedAtUtc is not null;

        WindowsCngLicenseInstallationKeyProvisioningResult keyMetadata;
        try
        {
            keyMetadata = _keyMetadataProvider.ReadExisting(installationId, softwareConsent);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(
                "The enrolled installation identity key is unavailable for registration. KeyId={KeyId} ExceptionType={ExceptionType}.",
                currentIdentity.KeyId, exception.GetType().Name);
            return await RecordFailureAsync(
                "installation_identity_key_unavailable", installationId, currentIdentity.KeyId, cancellationToken);
        }

        if (!string.Equals(keyMetadata.KeyId, currentIdentity.KeyId, StringComparison.Ordinal) ||
            keyMetadata.Assurance.ToString() != currentIdentity.AssuranceLevel)
            return await RecordFailureAsync(
                "installation_identity_key_mismatch", installationId, currentIdentity.KeyId, cancellationToken);

        // Idempotency: an accepted registration with the same key and the same hardware facts
        // is already registered; nothing is re-sent.
        InstallationServerInventoryFacts facts;
        try
        {
            facts = _inventoryCollector.Collect(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(
                "Server inventory collection failed. ExceptionType={ExceptionType}.", exception.GetType().Name);
            return await RecordFailureAsync(
                "installation_inventory_unavailable", installationId, currentIdentity.KeyId, cancellationToken);
        }

        var sqlVersion = await TryReadSqlServerFactsAsync(cancellationToken);
        facts = WindowsInstallationServerInventoryCollector.WithSqlServerFacts(
            facts, sqlVersion.ProductVersion, sqlVersion.Edition);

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
            _logger.LogError("The collected server inventory could not be mapped to the contract. {Message}", exception.Message);
            return await RecordFailureAsync(
                "installation_inventory_invalid", installationId, currentIdentity.KeyId, cancellationToken);
        }

        var hardwareDigest = InstallationRegistrationContract.ComputeHardwareProfileSha256(hardwareProfile);
        var softwareDigest = ComputeSoftwareProfileSha256(softwareProfile);
        if (await TryFindAlreadyRegisteredAsync(
                installationId, keyMetadata.PublicKeyFingerprint, hardwareDigest, softwareDigest,
                cancellationToken) is { } alreadyRegistered)
            return new CustomerInstallationRegistrationOutcome(
                true, true, InstallationRegistrationContract.DecisionAccepted,
                alreadyRegistered.VendorInstallationReference, alreadyRegistered.AssuranceLevel, null);

        InstallationRegistrationRequest request;
        string requestJson;
        byte[] signature;
        try
        {
            request = InstallationRegistrationRequestFactory.CreateRequest(
                keyMetadata, _keyOptions.KeyVersion, installationId, customerReference,
                _registrationOptions.ProductCode, productVersion, hardwareProfile, softwareProfile,
                nowUtc, InstallationRegistrationRequestFactory.CreateNonce());
            requestJson = InstallationRegistrationContract.SerializeRequest(request);
            signature = _signer.SignCanonicalRequest(
                installationId, _keyOptions,
                InstallationRegistrationRequestFactory.GetCanonicalRequestBytes(requestJson), softwareConsent);
        }
        catch (Exception exception) when (exception is ArgumentException or
            System.Security.Cryptography.CryptographicException or PlatformNotSupportedException or
            InvalidOperationException)
        {
            _logger.LogError(
                "The registration request could not be signed. KeyId={KeyId} ExceptionType={ExceptionType}.",
                keyMetadata.KeyId, exception.GetType().Name);
            return await RecordFailureAsync(
                "installation_registration_signing_failed", installationId, currentIdentity.KeyId, cancellationToken);
        }

        if (!InstallationRegistrationContract.TryValidateAndVerifyRequest(
                InstallationRegistrationRequestFactory.CreateEnvelope(request, requestJson, signature),
                nowUtc, out var verifiedRequest, out var requestErrorCode) ||
            verifiedRequest is null)
        {
            // A locally produced request must always satisfy the contract; reaching this branch is a defect.
            _logger.LogError(
                "The locally built registration request failed contract verification. ErrorCode={ErrorCode}.", requestErrorCode);
            return await RecordFailureAsync(
                "installation_registration_request_invalid", installationId, currentIdentity.KeyId, cancellationToken);
        }

        var envelope = InstallationRegistrationRequestFactory.CreateEnvelope(request, requestJson, signature);
        InstallationRegistrationResponseEnvelope? responseEnvelope;
        try
        {
            responseEnvelope = await SendAsync(envelope, vendorBase, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            _logger.LogWarning(
                "The installation registration request could not be delivered. ExceptionType={ExceptionType}.", exception.GetType().Name);
            return await RecordFailureAsync(
                "installation_registration_transport_failed", installationId, keyMetadata.KeyId, cancellationToken);
        }

        if (responseEnvelope is null)
            return await RecordFailureAsync(
                "installation_registration_vendor_unavailable", installationId, keyMetadata.KeyId, cancellationToken);

        if (!_trustedVendorKeys.TryResolve(responseEnvelope.KeyId, out var trustedVendorKey) ||
            trustedVendorKey is null || trustedVendorKey.Retired)
            return await RecordFailureAsync(
                "installation_registration_vendor_key_untrusted", installationId, keyMetadata.KeyId, cancellationToken);

        if (!InstallationRegistrationContract.TryValidateAndVerifyResponse(
                responseEnvelope, trustedVendorKey.PublicKeySpki, verifiedRequest, _timeProvider.GetUtcNow().ToUniversalTime(),
                out var response, out var responseErrorCode) ||
            response is null)
        {
            _logger.LogError(
                "The Vendor registration response failed verification. ErrorCode={ErrorCode}.", responseErrorCode);
            return await RecordFailureAsync(
                "installation_registration_response_verification_failed", installationId, keyMetadata.KeyId, cancellationToken,
                new { vendorErrorCode = responseErrorCode });
        }

        await WriteAuditAsync(installationId, keyMetadata.KeyId, new
        {
            requestId = request.RequestId,
            decision = response.Decision,
            vendorInstallationReference = response.VendorInstallationReference,
            assuranceLevel = currentIdentity.AssuranceLevel,
            publicKeyFingerprint = keyMetadata.PublicKeyFingerprint,
            hardwareProfileSha256 = hardwareDigest,
            softwareProfileSha256 = softwareDigest,
            vendorErrorCode = response.ErrorCode
        }, cancellationToken);

        return new CustomerInstallationRegistrationOutcome(
            true, false, response.Decision, response.VendorInstallationReference,
            currentIdentity.AssuranceLevel, response.ErrorCode);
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
                EntityId = System.Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(installationId))).ToLowerInvariant(),
                OccurredAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
                DetailsJson = JsonSerializer.Serialize(new
                {
                    keyId,
                    details
                }, EnvelopeJsonOptions)
            });
            await _database.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A metadata-only audit failure must never mask the registration outcome; the caller
            // still returns the real result and the failure is observable through logging.
            _logger.LogError(
                "The installation registration audit event could not be written. ExceptionType={ExceptionType}.", exception.GetType().Name);
        }
    }

    private async Task<InstallationRegistrationResponseEnvelope?> SendAsync(
        InstallationRegistrationRequestEnvelope envelope,
        Uri vendorBase,
        CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient("FaranouInstallationRegistration");
        client.BaseAddress = vendorBase;
        client.Timeout = TimeSpan.FromSeconds(Math.Clamp(_registrationOptions.HttpTimeoutSeconds, 1, 120));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var request = new HttpRequestMessage(HttpMethod.Post, _registrationOptions.RequestPath)
        {
            Content = JsonContent.Create(envelope, options: EnvelopeJsonOptions)
        };
        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning(
                "The Vendor registration intake answered HTTP {StatusCode}.", (int)response.StatusCode);
            return null;
        }

        try
        {
            return await response.Content.ReadFromJsonAsync<InstallationRegistrationResponseEnvelope>(
                EnvelopeJsonOptions, cancellationToken);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or System.Text.Json.JsonException)
        {
            _logger.LogError("The Vendor registration response body is not a valid envelope.");
            return null;
        }
    }

    private async Task<AcceptedRegistrationSummary?> TryFindAlreadyRegisteredAsync(
        string installationId, string publicKeyFingerprint, string hardwareDigest, string softwareDigest,
        CancellationToken cancellationToken)
    {
        try
        {
            var events = await _database.SecurityAuditEvents
                .AsNoTracking()
                .Where(item => item.EventType == AuditEventType && item.DetailsJson != null &&
                               item.EntityId == System.Convert.ToHexString(
                                   System.Security.Cryptography.SHA256.HashData(
                                       Encoding.UTF8.GetBytes(installationId))).ToLowerInvariant())
                .OrderByDescending(item => item.OccurredAtUtc)
                .Take(50)
                .Select(item => item.DetailsJson)
                .ToListAsync(cancellationToken);

            foreach (var detailsJson in events)
            {
                try
                {
                    var payload = JsonSerializer.Deserialize<RegistrationAuditPayload>(detailsJson!, EnvelopeJsonOptions);
                    if (payload?.Details is not { } details)
                        continue;
                    if (string.Equals(details.Decision, InstallationRegistrationContract.DecisionAccepted, StringComparison.Ordinal) &&
                        string.Equals(details.PublicKeyFingerprint, publicKeyFingerprint, StringComparison.Ordinal) &&
                        string.Equals(details.HardwareProfileSha256, hardwareDigest, StringComparison.Ordinal) &&
                        string.Equals(details.SoftwareProfileSha256, softwareDigest, StringComparison.Ordinal))
                        return new AcceptedRegistrationSummary(
                            details.VendorInstallationReference, details.AssuranceLevel);
                }
                catch (JsonException)
                {
                    // An unreadable historical audit row cannot prove registration; keep scanning.
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // When the audit trail cannot be read, do not skip the network registration:
            // the Vendor deduplicates by installation identity anyway.
            _logger.LogWarning(
                "The registration audit trail could not be read. ExceptionType={ExceptionType}.", exception.GetType().Name);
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

    private sealed record RegistrationAuditPayload(string? KeyId, RegistrationAuditDetails? Details);

    private sealed record RegistrationAuditDetails(
        string? Decision,
        string? VendorInstallationReference,
        string? AssuranceLevel,
        string? PublicKeyFingerprint,
        string? HardwareProfileSha256,
        string? SoftwareProfileSha256);

    /// <summary>Public summary of an already-accepted registration found in the local audit trail.</summary>
    public sealed record AcceptedRegistrationSummary(string? VendorInstallationReference, string? AssuranceLevel);
}
