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

/// <summary>Outcome of an authorized operator decision on a PendingReview registration row.</summary>
public sealed record VendorInstallationRegistrationDecisionResult(
    bool Succeeded,
    int StatusCode,
    string? ErrorCode,
    Guid? RegistrationId,
    string? Status,
    string? Decision)
{
    public static VendorInstallationRegistrationDecisionResult Success(
        Guid registrationId, string status, string decision) =>
        new(true, StatusCodes.Status200OK, null, registrationId, status, decision);

    public static VendorInstallationRegistrationDecisionResult Failure(int statusCode, string errorCode) =>
        new(false, statusCode, errorCode, null, null, null);
}

/// <summary>
/// Vendor-side intake processor of the signed installation registration envelope (PR #991 contract
/// implementation) for the offline-first flow: an authorized operator imports the request file and
/// receives the signed response file. It is the only writer of the versioned installation baseline.
/// <list type="bullet">
/// <item>Verifies the canonical request, the installation public key fingerprint and the ECDSA
/// P-256/SHA-256 signature through <see cref="InstallationRegistrationContract"/> before any state
/// is read or written.</item>
/// <item>Before the first baseline is created, the CustomerReference and InstallationId must be
/// bound to a real, active Vendor customer and installation and to a valid license or confirmed
/// provisioning record; the installation key alone never proves ownership of a customer.</item>
/// <item>Protects against replay and misuse: the same <c>RequestId</c> replays the exact stored
/// signed response; a <c>RequestId</c> or <c>Nonce</c> reused with different content is a conflict.</item>
/// <item>Decides through <see cref="VendorInstallationRegistrationDecisionPolicy"/> and persists the
/// versioned baseline atomically; the filtered unique index is the hard backstop for the first server.</item>
/// <item>Signs the response with the trusted Vendor license signer; a signing failure rolls the whole
/// exchange back so a consumed request never exists without its signed response.</item>
/// <item>Concurrent identical requests are resolved with bounded retries: after a rollback the
/// consumed request is looked up again and the winner's stored signed response is replayed.</item>
/// <item>PendingReview rows are resolved by an authorized operator decision with actor, reason and
/// audit; the current accepted baseline is never silently replaced.</item>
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
    public const int MaximumPersistenceAttempts = 3;
    public const int MaximumDecisionReasonLength = 200;
    public const string DecisionApproved = "Approved";
    public const string DecisionRejected = "Rejected";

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
                "The installation registration envelope failed contract verification. ErrorCode={ErrorCode}.",
                errorCode);
            return VendorInstallationRegistrationProcessResult.Failure(
                StatusCodes.Status400BadRequest, errorCode);
        }

        var requestJsonSha256 = System.Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(envelope.RequestJson))).ToLowerInvariant();

        for (var attempt = 1; attempt <= MaximumPersistenceAttempts; attempt++)
        {
            var outcome = await TryProcessInTransactionAsync(
                envelope, request, requestJsonSha256, operatorUserId, nowUtc, effectiveCorrelationId,
                cancellationToken);
            if (outcome is not null)
                return outcome;

            // A concurrent writer won (unique index or deadlock). Re-read the consumed request after
            // a short bounded delay: an identical retry must replay the stored signed response.
            await Task.Delay(TimeSpan.FromMilliseconds(25 * attempt), cancellationToken);
            var replayed = await FindReplayResultAsync(request.RequestId, requestJsonSha256, cancellationToken);
            if (replayed is not null)
                return replayed;
        }

        return VendorInstallationRegistrationProcessResult.Failure(
            StatusCodes.Status409Conflict, "installation_registration_persistence_conflict");
    }

    /// <summary>
    /// Resolves one PendingReview row. Only an authorized operator identity is passed in; the
    /// caller enforces permission and antiforgery. The decision preserves history: approval
    /// supersedes the previous Current baseline of the same installation instead of deleting it,
    /// rejection records a terminal Rejected row, and both record the actor and reason in audit.
    /// </summary>
    public async Task<VendorInstallationRegistrationDecisionResult> DecidePendingReviewAsync(
        Guid registrationId,
        Guid operatorUserId,
        string? decision,
        string? reason,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        if (registrationId == Guid.Empty || operatorUserId == Guid.Empty)
            return VendorInstallationRegistrationDecisionResult.Failure(
                StatusCodes.Status400BadRequest, "installation_registration_decision_invalid");

        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > MaximumDecisionReasonLength ||
            reason.Any(character => char.IsControl(character)))
            return VendorInstallationRegistrationDecisionResult.Failure(
                StatusCodes.Status400BadRequest, "installation_registration_decision_reason_invalid");

        var normalizedDecision = decision?.Trim();
        if (normalizedDecision is not (DecisionApproved or DecisionRejected))
            return VendorInstallationRegistrationDecisionResult.Failure(
                StatusCodes.Status400BadRequest, "installation_registration_decision_invalid");

        var nowUtc = _timeProvider.GetUtcNow().ToUniversalTime();
        var effectiveCorrelationId = string.IsNullOrWhiteSpace(correlationId)
            ? Guid.NewGuid().ToString("N")
            : correlationId.Trim();
        var trimmedReason = reason.Trim();

        await using var transaction = await _db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        try
        {
            var row = await _db.InstallationRegistrations
                .SingleOrDefaultAsync(item => item.Id == registrationId, cancellationToken);
            if (row is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return VendorInstallationRegistrationDecisionResult.Failure(
                    StatusCodes.Status404NotFound, "installation_registration_not_found");
            }

            if (row.Status != VendorInstallationRegistrationStatuses.PendingReview)
            {
                await transaction.RollbackAsync(cancellationToken);
                return VendorInstallationRegistrationDecisionResult.Failure(
                    StatusCodes.Status409Conflict, "installation_registration_not_pending_review");
            }

            if (normalizedDecision == DecisionApproved)
            {
                var currentBaseline = await _db.InstallationRegistrations
                    .Where(item => item.InstallationId == row.InstallationId &&
                                   item.Id != row.Id &&
                                   item.Status == VendorInstallationRegistrationStatuses.Current)
                    .OrderByDescending(item => item.BaselineVersion)
                    .FirstOrDefaultAsync(cancellationToken);
                var maxVersion = await _db.InstallationRegistrations
                    .Where(item => item.InstallationId == row.InstallationId)
                    .MaxAsync(item => (int?)item.BaselineVersion, cancellationToken) ?? 0;

                if (currentBaseline is not null)
                {
                    currentBaseline.Status = VendorInstallationRegistrationStatuses.Superseded;
                    currentBaseline.UpdatedAtUtc = nowUtc;
                    row.BaselineVersion = Math.Max(currentBaseline.BaselineVersion + 1, maxVersion + 1);
                    row.VendorInstallationReference ??= currentBaseline.VendorInstallationReference;
                }
                else
                {
                    row.BaselineVersion = maxVersion + 1;
                }

                row.VendorInstallationReference ??=
                    VendorInstallationRegistrationDecisionPolicy.GenerateVendorReference();
                row.Decision = InstallationRegistrationContract.DecisionAccepted;
                row.Status = VendorInstallationRegistrationStatuses.Current;
                row.ErrorCode = null;
            }
            else
            {
                row.Decision = InstallationRegistrationContract.DecisionRejected;
                row.Status = VendorInstallationRegistrationStatuses.Rejected;
                row.ErrorCode = "installation_registration_rejected_by_operator";
            }

            row.UpdatedAtUtc = nowUtc;

            var auditAction = normalizedDecision == DecisionApproved
                ? "vendor.installation-registration.review-approved"
                : "vendor.installation-registration.review-rejected";
            await _audit.AppendAsync(new VendorAuditWriteRequest(
                operatorUserId,
                auditAction,
                nameof(VendorInstallationRegistration),
                row.Id.ToString("D"),
                effectiveCorrelationId,
                JsonSerializer.Serialize(new { reason = trimmedReason }, ProfileJsonOptions)), cancellationToken);

            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return VendorInstallationRegistrationDecisionResult.Success(
                row.Id, row.Status, row.Decision);
        }
        catch (Exception exception) when (exception is DbUpdateException or DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            _db.ChangeTracker.Clear();
            _logger.LogWarning(
                "The installation registration review decision could not be persisted. CorrelationId={CorrelationId} ExceptionType={ExceptionType}.",
                effectiveCorrelationId, exception.GetType().Name);
            return VendorInstallationRegistrationDecisionResult.Failure(
                StatusCodes.Status409Conflict, "installation_registration_decision_conflict");
        }
    }

    private async Task<VendorInstallationRegistrationProcessResult?> TryProcessInTransactionAsync(
        InstallationRegistrationRequestEnvelope envelope,
        InstallationRegistrationRequest request,
        string requestJsonSha256,
        Guid? operatorUserId,
        DateTimeOffset nowUtc,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var hardwareProfileSha256 = InstallationRegistrationContract.ComputeHardwareProfileSha256(request.Hardware);
        var softwareProfileJson = JsonSerializer.Serialize(request.Software, ProfileJsonOptions);

        await using var transaction = await _db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);

        // ---- replay protection ----
        var consumed = await _db.InstallationRegistrationConsumedRequests
            .SingleOrDefaultAsync(item => item.RequestId == request.RequestId, cancellationToken);
        if (consumed is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            return ReplayFromConsumed(consumed, requestJsonSha256);
        }

        if (await _db.InstallationRegistrationConsumedRequests
                .AnyAsync(item => item.Nonce == request.Nonce, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            return VendorInstallationRegistrationProcessResult.Failure(
                StatusCodes.Status409Conflict, "installation_registration_nonce_reuse");
        }

        // ---- trusted customer binding (never trust the presented CustomerReference alone) ----
        var bindingError = await CheckTrustedCustomerBindingAsync(request, nowUtc, cancellationToken);
        if (bindingError is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return VendorInstallationRegistrationProcessResult.Failure(
                StatusCodes.Status403Forbidden, bindingError);
        }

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
            await transaction.RollbackAsync(cancellationToken);
            _logger.LogError(
                "The installation registration response could not be signed. ErrorCode={ErrorCode}.",
                signing.ErrorCode);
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
        catch (DbUpdateException exception)
        {
            await transaction.RollbackAsync(cancellationToken);
            _db.ChangeTracker.Clear();
            _logger.LogWarning(
                "The installation registration could not be persisted; retrying or replaying. CorrelationId={CorrelationId} Exception={ExceptionType}.",
                correlationId, exception.GetType().Name);
            return null;
        }
        catch (Microsoft.Data.SqlClient.SqlException exception) when (
            exception.Number is 1205 or 2601 or 2627)
        {
            await transaction.RollbackAsync(cancellationToken);
            _db.ChangeTracker.Clear();
            _logger.LogWarning(
                "The installation registration hit a SQL concurrency conflict; retrying or replaying. CorrelationId={CorrelationId} SqlError={SqlError}.",
                correlationId, exception.Number);
            return null;
        }

        await WriteAuditQuietlyAsync(decision, request, baselineRow, operatorUserId,
            correlationId, cancellationToken);

        return VendorInstallationRegistrationProcessResult.Success(
            JsonSerializer.Serialize(responseEnvelope, ProfileJsonOptions), replayed: false);
    }

    private async Task<VendorInstallationRegistrationProcessResult?> FindReplayResultAsync(
        string requestId, string requestJsonSha256, CancellationToken cancellationToken)
    {
        try
        {
            _db.ChangeTracker.Clear();
            var consumed = await _db.InstallationRegistrationConsumedRequests
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.RequestId == requestId, cancellationToken);
            return consumed is null ? null : ReplayFromConsumed(consumed, requestJsonSha256);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(
                "The consumed installation registration request could not be re-read. ExceptionType={ExceptionType}.",
                exception.GetType().Name);
            return null;
        }
    }

    private static VendorInstallationRegistrationProcessResult ReplayFromConsumed(
        VendorInstallationRegistrationConsumedRequest consumed, string requestJsonSha256)
    {
        if (!string.Equals(consumed.RequestJsonSha256, requestJsonSha256, StringComparison.Ordinal))
            return VendorInstallationRegistrationProcessResult.Failure(
                StatusCodes.Status409Conflict, "installation_registration_request_id_conflict");

        var replayEnvelope = new InstallationRegistrationResponseEnvelope(
            FormatVersion: InstallationRegistrationContract.CurrentSchemaVersion,
            KeyId: consumed.ResponseKeyId,
            Algorithm: LicenseAlgorithms.EcdsaP256Sha256,
            ResponseJson: consumed.ResponseJson,
            SignatureBase64: consumed.SignatureBase64);
        return VendorInstallationRegistrationProcessResult.Success(
            JsonSerializer.Serialize(replayEnvelope, ProfileJsonOptions), replayed: true);
    }

    /// <summary>
    /// Proves that the presented CustomerReference belongs to a real, active Vendor customer, that
    /// the InstallationId is an active installation of that customer, and that a valid license or
    /// confirmed provisioning record authorizes the registration. The installation signature alone
    /// is never treated as proof of customer ownership.
    /// </summary>
    private async Task<string?> CheckTrustedCustomerBindingAsync(
        InstallationRegistrationRequest request,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        var customer = await _db.Customers.AsNoTracking()
            .SingleOrDefaultAsync(item =>
                item.CustomerNumber == request.CustomerReference && item.Status == "Active",
                cancellationToken);
        if (customer is null)
            return "installation_registration_customer_not_trusted";

        var installation = await _db.Installations.AsNoTracking()
            .SingleOrDefaultAsync(item =>
                item.InstallationCode == request.InstallationId &&
                item.CustomerId == customer.Id &&
                item.Status == "Active",
                cancellationToken);
        if (installation is null)
            return "installation_registration_installation_not_registered";

        var hasValidLicense = await _db.Licenses.AsNoTracking()
            .AnyAsync(item =>
                item.CustomerId == customer.Id &&
                item.InstallationId == installation.Id &&
                item.ProductCode == request.ProductCode &&
                item.Status == "Issued" &&
                item.ValidFromUtc <= nowUtc &&
                (item.LicenseKind == "perpetual" && item.ValidUntilUtc == null ||
                 item.LicenseKind == "term" && item.ValidUntilUtc != null && item.ValidUntilUtc > nowUtc),
                cancellationToken);
        if (hasValidLicense)
            return null;

        var hasConfirmedProvisioning = await _db.ProvisioningRequests.AsNoTracking()
            .AnyAsync(item =>
                item.CustomerId == customer.Id &&
                item.InstallationId == installation.Id &&
                item.Status == "Confirmed" &&
                item.ConfirmedAtUtc != null &&
                item.AcknowledgedAtUtc != null &&
                (item.AcknowledgementResult == "Applied" || item.AcknowledgementResult == "AlreadyApplied"),
                cancellationToken);
        return hasConfirmedProvisioning
            ? null
            : "installation_registration_customer_authorization_missing";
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
