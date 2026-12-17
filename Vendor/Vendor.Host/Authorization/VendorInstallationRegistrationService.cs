using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>Outcome of processing one Customer-signed installation registration envelope.</summary>
public sealed record VendorInstallationRegistrationProcessResult(
    bool Succeeded,
    int StatusCode,
    string? ErrorCode,
    string? ResponseEnvelopeJson,
    bool Replayed)
{
    public static VendorInstallationRegistrationProcessResult Success(
        string responseEnvelopeJson, bool replayed) =>
        new(true, StatusCodes.Status200OK, null, responseEnvelopeJson, replayed);

    public static VendorInstallationRegistrationProcessResult Failure(
        int statusCode, string errorCode) =>
        new(false, statusCode, errorCode, null, false);
}

/// <summary>
/// Vendor-side intake processor of the signed installation registration envelope (PR #991 contract
/// implementation). It is the only writer of the versioned installation registration baseline.
/// <list type="bullet">
/// <item>Verifies the canonical request, the installation public key fingerprint and the ECDSA
/// P-256/SHA-256 signature through <see cref="InstallationRegistrationContract"/> before any state
/// is read or written.</item>
/// <item>Protects against replay and misuse: the same <c>RequestId</c> replays the exact stored
/// signed response; a <c>RequestId</c> or <c>Nonce</c> reused with different content is a conflict.</item>
/// <item>Decides through <see cref="VendorInstallationRegistrationDecisionPolicy"/> and persists the
/// versioned baseline atomically; the filtered unique index is the hard backstop for the first server.</item>
/// <item>Signs the response with the trusted Vendor license signer; a signing failure rolls the whole
/// exchange back so a consumed request never exists without its signed response.</item>
/// <item>Audit events carry metadata only — never key material, profiles' raw payloads or customer data.</item>
/// </list>
/// </summary>
public sealed class VendorInstallationRegistrationService(
    VendorDbContext db,
    ILicenseSigningProvider licenseSigningProvider,
    IVendorAuditWriter audit,
    TimeProvider timeProvider,
    ILogger<VendorInstallationRegistrationService> logger)
{
    private static readonly JsonSerializerOptions ProfileJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly VendorDbContext _db = db;
    private readonly ILicenseSigningProvider _licenseSigningProvider = licenseSigningProvider;
    private readonly IVendorAuditWriter _audit = audit;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<VendorInstallationRegistrationService> _logger = logger;

    public async Task<VendorInstallationRegistrationProcessResult> ProcessAsync(
        InstallationRegistrationRequestEnvelope? envelope,
        Guid? operatorUserId,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        var nowUtc = _timeProvider.GetUtcNow().ToUniversalTime();
        var effectiveCorrelationId = string.IsNullOrWhiteSpace(correlationId)
            ? Guid.NewGuid().ToString("N")
            : correlationId.Trim();

        if (!InstallationRegistrationContract.TryValidateAndVerifyRequest(
                envelope, nowUtc, out var request, out var errorCode) || request is null || envelope is null)
        {
            _logger.LogInformation(
                "The installation registration envelope failed contract verification. ErrorCode={ErrorCode}.", errorCode);
            return VendorInstallationRegistrationProcessResult.Failure(
                StatusCodes.Status400BadRequest, errorCode);
        }

        var requestJsonSha256 = System.Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(envelope.RequestJson))).ToLowerInvariant();
        var hardwareProfileSha256 = InstallationRegistrationContract.ComputeHardwareProfileSha256(request.Hardware);
        var softwareProfileJson = JsonSerializer.Serialize(request.Software, ProfileJsonOptions);

        await using var transaction = await _db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);

        // ---- replay protection ----
        var consumed = await _db.InstallationRegistrationConsumedRequests
            .SingleOrDefaultAsync(item => item.RequestId == request.RequestId, cancellationToken);
        if (consumed is not null)
        {
            if (string.Equals(consumed.RequestJsonSha256, requestJsonSha256, StringComparison.Ordinal))
            {
                var replayEnvelope = new InstallationRegistrationResponseEnvelope(
                    FormatVersion: InstallationRegistrationContract.CurrentSchemaVersion,
                    KeyId: consumed.ResponseKeyId,
                    Algorithm: LicenseAlgorithms.EcdsaP256Sha256,
                    ResponseJson: consumed.ResponseJson,
                    SignatureBase64: consumed.SignatureBase64);
                await transaction.CommitAsync(cancellationToken);
                return VendorInstallationRegistrationProcessResult.Success(
                    JsonSerializer.Serialize(replayEnvelope, ProfileJsonOptions), replayed: true);
            }

            return VendorInstallationRegistrationProcessResult.Failure(
                StatusCodes.Status409Conflict, "installation_registration_request_id_conflict");
        }

        if (await _db.InstallationRegistrationConsumedRequests
                .AnyAsync(item => item.Nonce == request.Nonce, cancellationToken))
            return VendorInstallationRegistrationProcessResult.Failure(
                StatusCodes.Status409Conflict, "installation_registration_nonce_reuse");

        // ---- baseline facts ----
        var currentBaseline = await _db.InstallationRegistrations
            .Where(item => item.InstallationId == request.InstallationId &&
                           item.Status == VendorInstallationRegistrationStatuses.Current)
            .OrderByDescending(item => item.BaselineVersion)
            .FirstOrDefaultAsync(cancellationToken);
        var anotherAcceptedInstallationExists = await _db.InstallationRegistrations
            .AnyAsync(item => item.CustomerReference == request.CustomerReference &&
                              item.Status == VendorInstallationRegistrationStatuses.Current &&
                              item.Decision == InstallationRegistrationContract.DecisionAccepted &&
                              item.InstallationId != request.InstallationId, cancellationToken);
        var identicalPendingReviewExists = await _db.InstallationRegistrations
            .AnyAsync(item => item.InstallationId == request.InstallationId &&
                              item.Status == VendorInstallationRegistrationStatuses.PendingReview &&
                              item.PublicKeyFingerprintSha256 == request.Identity.PublicKeyFingerprintSha256 &&
                              item.HardwareProfileSha256 == hardwareProfileSha256, cancellationToken);

        var softwareProfileChanged = currentBaseline is not null &&
            !string.Equals(currentBaseline.SoftwareProfileJson, softwareProfileJson, StringComparison.Ordinal);

        var decision = VendorInstallationRegistrationDecisionPolicy.Decide(
            new VendorInstallationRegistrationDecisionPolicy.RegistrationFacts(
                currentBaseline is null
                    ? null
                    : new VendorInstallationRegistrationDecisionPolicy.CurrentBaselineView(
                        currentBaseline.PublicKeyFingerprintSha256,
                        currentBaseline.HardwareProfileSha256,
                        currentBaseline.VendorInstallationReference),
                anotherAcceptedInstallationExists,
                identicalPendingReviewExists,
                request.Identity.PublicKeyFingerprintSha256,
                hardwareProfileSha256,
                softwareProfileChanged));

        // ---- baseline persistence ----
        VendorInstallationRegistration? baselineRow;
        switch (decision.Action)
        {
            case VendorInstallationRegistrationDecisionPolicy.RegistrationAction.CreateFirstAcceptedBaseline:
                baselineRow = CreateBaselineRow(request, hardwareProfileSha256, softwareProfileJson, decision,
                    baselineVersion: 1, status: VendorInstallationRegistrationStatuses.Current, nowUtc);
                _db.InstallationRegistrations.Add(baselineRow);
                break;

            case VendorInstallationRegistrationDecisionPolicy.RegistrationAction.CreateSupersedingAcceptedBaseline:
                currentBaseline!.Status = VendorInstallationRegistrationStatuses.Superseded;
                currentBaseline.UpdatedAtUtc = nowUtc;
                baselineRow = CreateBaselineRow(request, hardwareProfileSha256, softwareProfileJson, decision,
                    baselineVersion: currentBaseline.BaselineVersion + 1,
                    status: VendorInstallationRegistrationStatuses.Current, nowUtc);
                _db.InstallationRegistrations.Add(baselineRow);
                break;

            case VendorInstallationRegistrationDecisionPolicy.RegistrationAction.RecordPendingReview:
                baselineRow = CreateBaselineRow(request, hardwareProfileSha256, softwareProfileJson, decision,
                    baselineVersion: (currentBaseline?.BaselineVersion ?? 0) + 1,
                    status: VendorInstallationRegistrationStatuses.PendingReview, nowUtc);
                _db.InstallationRegistrations.Add(baselineRow);
                break;

            case VendorInstallationRegistrationDecisionPolicy.RegistrationAction.ReplayPendingReview:
            case VendorInstallationRegistrationDecisionPolicy.RegistrationAction.ReplayExistingDecision:
            default:
                baselineRow = currentBaseline;
                break;
        }

        // ---- signed response ----
        var response = new InstallationRegistrationResponse(
            SchemaVersion: InstallationRegistrationContract.CurrentSchemaVersion,
            RequestId: request.RequestId,
            Nonce: request.Nonce,
            CustomerReference: request.CustomerReference,
            InstallationId: request.InstallationId,
            VendorInstallationReference: decision.VendorInstallationReference,
            HardwareProfileSha256: hardwareProfileSha256,
            PublicKeyFingerprintSha256: request.Identity.PublicKeyFingerprintSha256,
            Decision: decision.Decision,
            IssuedAtUtc: nowUtc,
            ValidUntilUtc: null,
            ErrorCode: decision.ErrorCode);

        var responseJson = InstallationRegistrationContract.SerializeResponse(response);
        var signing = await _licenseSigningProvider.SignAsync(
            Encoding.UTF8.GetBytes(responseJson), cancellationToken);
        if (!signing.Succeeded)
        {
            _logger.LogError(
                "The installation registration response could not be signed. ErrorCode={ErrorCode}.", signing.ErrorCode);
            return VendorInstallationRegistrationProcessResult.Failure(
                StatusCodes.Status503ServiceUnavailable, "signing_provider_unavailable");
        }

        var responseEnvelope = new InstallationRegistrationResponseEnvelope(
            FormatVersion: InstallationRegistrationContract.CurrentSchemaVersion,
            KeyId: signing.KeyId!,
            Algorithm: signing.Algorithm!,
            ResponseJson: responseJson,
            SignatureBase64: System.Convert.ToBase64String(signing.Signature.Span));

        // A consumed request never exists without its signed response: both are committed together.
        _db.InstallationRegistrationConsumedRequests.Add(new VendorInstallationRegistrationConsumedRequest
        {
            RequestId = request.RequestId,
            Nonce = request.Nonce,
            RequestJsonSha256 = requestJsonSha256,
            InstallationId = request.InstallationId,
            CustomerReference = request.CustomerReference,
            Decision = decision.Decision,
            ResponseJson = responseJson,
            SignatureBase64 = responseEnvelope.SignatureBase64,
            ResponseKeyId = signing.KeyId!,
            ConsumedAtUtc = nowUtc,
        });

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(cancellationToken);
            _logger.LogWarning(
                "The installation registration could not be persisted (concurrent registration). CorrelationId={CorrelationId}.",
                effectiveCorrelationId);
            return VendorInstallationRegistrationProcessResult.Failure(
                StatusCodes.Status409Conflict, "installation_registration_persistence_conflict");
        }

        await WriteAuditQuietlyAsync(decision, request, baselineRow, operatorUserId,
            effectiveCorrelationId, cancellationToken);

        return VendorInstallationRegistrationProcessResult.Success(
            JsonSerializer.Serialize(responseEnvelope, ProfileJsonOptions), replayed: false);
    }

    private static VendorInstallationRegistration CreateBaselineRow(
        InstallationRegistrationRequest request,
        string hardwareProfileSha256,
        string softwareProfileJson,
        VendorInstallationRegistrationDecisionPolicy.DecisionOutcome decision,
        int baselineVersion,
        string status,
        DateTimeOffset nowUtc) => new()
    {
        Id = Guid.NewGuid(),
        CustomerReference = request.CustomerReference,
        InstallationId = request.InstallationId,
        BaselineVersion = baselineVersion,
        Status = status,
        Decision = decision.Decision,
        ErrorCode = decision.ErrorCode,
        VendorInstallationReference = decision.VendorInstallationReference,
        KeyId = request.Identity.KeyId,
        KeyVersion = request.Identity.KeyVersion,
        PublicKeyFingerprintSha256 = request.Identity.PublicKeyFingerprintSha256,
        AssuranceLevel = request.Identity.AssuranceLevel,
        ProviderName = request.Identity.ProviderName,
        MachineKind = request.Hardware.MachineKind,
        CloudProvider = request.Hardware.CloudProvider,
        HardwareProfileJson = JsonSerializer.Serialize(request.Hardware, ProfileJsonOptions),
        HardwareProfileSha256 = hardwareProfileSha256,
        SoftwareProfileJson = softwareProfileJson,
        ProductCode = request.ProductCode,
        ProductVersion = request.ProductVersion,
        RequestId = request.RequestId,
        RegisteredAtUtc = nowUtc,
        UpdatedAtUtc = nowUtc,
    };

    private async Task WriteAuditQuietlyAsync(
        VendorInstallationRegistrationDecisionPolicy.DecisionOutcome decision,
        InstallationRegistrationRequest request,
        VendorInstallationRegistration? baselineRow,
        Guid? operatorUserId,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var action = decision.Decision switch
        {
            InstallationRegistrationContract.DecisionAccepted => "vendor.installation-registration.accepted",
            InstallationRegistrationContract.DecisionPendingReview => "vendor.installation-registration.pending-review",
            _ => "vendor.installation-registration.rejected",
        };

        try
        {
            await _audit.AppendAsync(new VendorAuditWriteRequest(
                operatorUserId,
                action,
                nameof(VendorInstallationRegistration),
                baselineRow?.Id.ToString("D"),
                correlationId), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(
                "Could not audit the installation registration outcome. CorrelationId={CorrelationId} ExceptionType={ExceptionType}.",
                correlationId, exception.GetType().Name);
        }
    }
}
