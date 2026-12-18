using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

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

    /// <summary>
    /// Audit metadata serializer. The audit chain canonical writer keeps non-ASCII (e.g. Persian
    /// operator reasons) literal instead of \uXXXX escapes, exactly like
    /// <see cref="VendorAuditMetadata.CanonicalWriterOptions"/>: with the default encoder a
    /// 100-character Persian reason expands past MaxJsonChars=500 and the whole review decision
    /// transaction would abort. Length limits stay enforced by <see cref="VendorAuditMetadata"/>.
    /// </summary>
    private static readonly JsonSerializerOptions AuditMetadataJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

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

        // Validate the escaped audit metadata BEFORE the transaction: a reason that cannot satisfy
        // the audit contract (e.g. beyond MaxJsonChars after escaping) is an input problem and must
        // not roll back an open Serializable transaction.
        var reasonMetadataJson = JsonSerializer.Serialize(new { reason = trimmedReason }, AuditMetadataJsonOptions);
        if (reasonMetadataJson.Length > Faranou.Vendor.Persistence.Auditing.VendorAuditMetadata.MaxJsonChars ||
            !Faranou.Vendor.Persistence.Auditing.VendorAuditMetadata.IsApproved(reasonMetadataJson))
            return VendorInstallationRegistrationDecisionResult.Failure(
                StatusCodes.Status400BadRequest, "installation_registration_decision_reason_invalid");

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
                reasonMetadataJson), cancellationToken);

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

        // The contract proves the nonce decodes to exactly 32 bytes but not that the Base64 spelling
        // is canonical. Replay protection and the unique index use the decoded-then-re-encoded
        // (canonical) nonce so two valid spellings of the same bytes cannot bypass the check; the
        // response still carries the signed nonce exactly as the Customer sent it.
        var canonicalNonce = System.Convert.ToBase64String(
            System.Convert.FromBase64String(request.Nonce));

        await using var transaction = await _db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);

        // One bounded retry covers the WHOLE transaction, the initial serializable reads included:
        // a deadlock (SQL 1205) or unique violation can also surface on the early reads, not only
        // on SaveChanges. The failed transaction rolls back, the tracker is cleared and the caller
        // re-runs the exchange after re-reading the consumed request.
        try
        {
            // ---- replay protection ----
            var consumed = await _db.InstallationRegistrationConsumedRequests
                .SingleOrDefaultAsync(item => item.RequestId == request.RequestId, cancellationToken);
            if (consumed is not null)
            {
                await transaction.CommitAsync(cancellationToken);
                return ReplayFromConsumed(consumed, requestJsonSha256);
            }

            if (await _db.InstallationRegistrationConsumedRequests
                    .AnyAsync(item => item.Nonce == canonicalNonce, cancellationToken))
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

            // ---- terminal rejection delivery ----
            // An operator rejection of this exact installation identity is final: a follow-up
            // exchange with a fresh request receives the signed rejection instead of being recorded
            // as a new PendingReview, while the original exchange keeps replaying its stored
            // response byte-for-byte. History and audit stay intact.
            var rejectedRow = await _db.InstallationRegistrations.AsNoTracking()
                .Where(item => item.InstallationId == request.InstallationId &&
                               item.Status == VendorInstallationRegistrationStatuses.Rejected &&
                               item.PublicKeyFingerprintSha256 == request.Identity.PublicKeyFingerprintSha256 &&
                               item.HardwareProfileSha256 == hardwareProfileSha256)
                .OrderByDescending(item => item.UpdatedAtUtc)
                .ThenByDescending(item => item.BaselineVersion)
                .FirstOrDefaultAsync(cancellationToken);
            if (rejectedRow is not null)
            {
                return await SignPersistAndCommitAsync(
                    new InstallationRegistrationResponse(
                        SchemaVersion: InstallationRegistrationContract.CurrentSchemaVersion,
                        RequestId: request.RequestId,
                        Nonce: request.Nonce,
                        CustomerReference: request.CustomerReference,
                        InstallationId: request.InstallationId,
                        VendorInstallationReference: rejectedRow.VendorInstallationReference,
                        HardwareProfileSha256: hardwareProfileSha256,
                        PublicKeyFingerprintSha256: request.Identity.PublicKeyFingerprintSha256,
                        Decision: InstallationRegistrationContract.DecisionRejected,
                        IssuedAtUtc: nowUtc,
                        ValidUntilUtc: null,
                        ErrorCode: rejectedRow.ErrorCode ?? "installation_registration_rejected_by_operator",
                        BaselineVersion: null),
                    request,
                    requestJsonSha256,
                    canonicalNonce,
                    nowUtc,
                    operatorUserId,
                    correlationId,
                    auditAction: "vendor.installation-registration.rejected-delivered",
                    baselineRow: rejectedRow,
                    transaction,
                    cancellationToken);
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
            var identicalPendingReview = await _db.InstallationRegistrations
                .Where(item => item.InstallationId == request.InstallationId &&
                               item.Status == VendorInstallationRegistrationStatuses.PendingReview &&
                               item.PublicKeyFingerprintSha256 == request.Identity.PublicKeyFingerprintSha256 &&
                               item.HardwareProfileSha256 == hardwareProfileSha256)
                .OrderByDescending(item => item.UpdatedAtUtc)
                .FirstOrDefaultAsync(cancellationToken);
            var identicalPendingReviewExists = identicalPendingReview is not null;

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
                    // The audit event must identify the review it concerns: the matching pending
                    // row is the subject of a replayed pending-review decision, not the Current
                    // baseline (and never null when no Current baseline exists).
                    baselineRow = identicalPendingReview ?? currentBaseline;
                    break;

                case VendorInstallationRegistrationDecisionPolicy.RegistrationAction.ReplayExistingDecision:
                default:
                    baselineRow = currentBaseline;
                    break;
            }

            // The Vendor-signed baseline version is the authoritative ordering fact of the response:
            // the Customer can never let an older acceptance displace a newer baseline.
            var responseBaselineVersion = decision.Action switch
            {
                VendorInstallationRegistrationDecisionPolicy.RegistrationAction.CreateFirstAcceptedBaseline => 1,
                VendorInstallationRegistrationDecisionPolicy.RegistrationAction.CreateSupersedingAcceptedBaseline
                    => currentBaseline!.BaselineVersion + 1,
                VendorInstallationRegistrationDecisionPolicy.RegistrationAction.ReplayExistingDecision
                    => currentBaseline!.BaselineVersion,
                _ => (int?)null,
            };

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
                ErrorCode: decision.ErrorCode,
                BaselineVersion: responseBaselineVersion);

            var auditAction = decision.Decision switch
            {
                InstallationRegistrationContract.DecisionAccepted => "vendor.installation-registration.accepted",
                InstallationRegistrationContract.DecisionPendingReview => "vendor.installation-registration.pending-review",
                _ => "vendor.installation-registration.rejected",
            };

            return await SignPersistAndCommitAsync(
                response, request, requestJsonSha256, canonicalNonce, nowUtc, operatorUserId, correlationId,
                auditAction, baselineRow, transaction, cancellationToken);
        }
        catch (Exception exception) when (IsConcurrencyConflict(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            _db.ChangeTracker.Clear();
            _logger.LogWarning(
                "The installation registration hit a SQL concurrency conflict; retrying or replaying. CorrelationId={CorrelationId} Exception={ExceptionType}.",
                correlationId, exception.GetType().Name);
            return null;
        }
    }

    /// <summary>True when the exception is a bounded-retry SQL conflict (deadlock or unique-index
    /// violation), including the EF-wrapped forms.</summary>
    private static bool IsConcurrencyConflict(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is Microsoft.Data.SqlClient.SqlException sqlException &&
                sqlException.Number is 1205 or 2601 or 2627)
                return true;
        }
        return exception is DbUpdateException or DbUpdateConcurrencyException;
    }

    /// <summary>
    /// Shared atomic tail of one exchange: sign the response, append the audit event inside the
    /// transaction, then store the consumed request together with the signed response and the audit
    /// event in one commit — a committed exchange never exists without its signed response or its
    /// audit event. A signing, audit or persistence failure rolls the whole transaction back and
    /// the failure is reported instead of a success.
    /// </summary>
    private async Task<VendorInstallationRegistrationProcessResult> SignPersistAndCommitAsync(
        InstallationRegistrationResponse response,
        InstallationRegistrationRequest request,
        string requestJsonSha256,
        string canonicalNonce,
        DateTimeOffset nowUtc,
        Guid? operatorUserId,
        string correlationId,
        string auditAction,
        VendorInstallationRegistration? baselineRow,
        IDbContextTransaction transaction,
        CancellationToken cancellationToken)
    {
        var responseJson = InstallationRegistrationContract.SerializeResponse(response);
        var signing = await _licenseSigningProvider.SignAsync(
            Encoding.UTF8.GetBytes(responseJson), cancellationToken);
        if (!signing.Succeeded)
        {
            await transaction.RollbackAsync(cancellationToken);
            // The rollback does not detach staged changes: a retried exchange on the same context
            // would flush the previous exchange's pending baseline again. Clear the tracker so the
            // retry starts clean (exactly one Current baseline and one consumed request survive).
            _db.ChangeTracker.Clear();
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

        _db.InstallationRegistrationConsumedRequests.Add(new VendorInstallationRegistrationConsumedRequest
        {
            RequestId = request.RequestId,
            Nonce = canonicalNonce,
            RequestJsonSha256 = requestJsonSha256,
            InstallationId = request.InstallationId,
            CustomerReference = request.CustomerReference,
            Decision = response.Decision,
            ResponseJson = responseJson,
            SignatureBase64 = responseEnvelope.SignatureBase64,
            ResponseKeyId = signing.KeyId!,
            ConsumedAtUtc = nowUtc,
        });

        // The acceptance/PendingReview audit event is part of the durable exchange: it is written
        // inside this transaction and committed together with the baseline and the consumed
        // request, so a committed exchange never exists without its audit event. A replay never
        // appends a second event. An audit failure rolls the exchange back and is reported as
        // unavailable instead of being reported as success.
        try
        {
            await _audit.AppendAsync(new VendorAuditWriteRequest(
                operatorUserId,
                auditAction,
                nameof(VendorInstallationRegistration),
                baselineRow?.Id.ToString("D"),
                correlationId), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (IsConcurrencyConflict(exception))
        {
            throw;
        }
        catch (Exception exception)
        {
            await transaction.RollbackAsync(cancellationToken);
            _db.ChangeTracker.Clear();
            _logger.LogError(
                "The installation registration audit event could not be written; the exchange is not reported as successful. CorrelationId={CorrelationId} ExceptionType={ExceptionType}.",
                correlationId, exception.GetType().Name);
            return VendorInstallationRegistrationProcessResult.Failure(
                StatusCodes.Status503ServiceUnavailable, "installation_registration_audit_unavailable");
        }

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        // Persistence failures propagate to the caller's single rollback/clear/retry handler so a
        // failed transaction is rolled back exactly once and never double-rolled-back.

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
}
