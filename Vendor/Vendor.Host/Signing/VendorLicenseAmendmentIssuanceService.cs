using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Domain;
using Faranou.Vendor.Host.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Signing;

/// <summary>
/// Issues an approved license amendment inside the caller's Vendor database transaction. The
/// candidate payload is always rebuilt by the official amendment builder from the latest
/// signature-verified envelope (never from stored drafts or purchase metadata), signed by the
/// existing fail-closed license signer and persisted as the next sequence of the same license
/// and LicenseId. Payment state is never read here: issuance follows the approval, not the
/// payment (D-108), and nothing in this service records, verifies or allocates payments.
/// </summary>
public sealed class VendorLicenseAmendmentIssuanceService(
    VendorDbContext db,
    VendorLicenseEnvelopeFactory envelopeFactory,
    LicenseSigningTrustStore trustStore,
    IVendorAuditWriter audit,
    TimeProvider timeProvider,
    // Optional so existing direct constructions keep compiling; DI always supplies it. Used only to log a
    // handled unique conflict (table + index name, never the exception message).
    ILogger<VendorLicenseAmendmentIssuanceService>? logger = null)
{
    private static readonly JsonSerializerOptions EnvelopeJsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<VendorLicenseAmendmentIssuanceResult> IssueApprovedAsync(
        VendorApprovalRequest approval,
        Guid reviewerUserId,
        byte[] expectedApprovalVersion,
        string? reviewComment,
        string correlationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(approval);
        ArgumentNullException.ThrowIfNull(expectedApprovalVersion);

        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("License amendment issuance must run inside the approval transaction.");

        if (approval.ResourceType != "licenseAmendment" || approval.TargetStatus != "Issued" ||
            approval.Status != "Pending" ||
            approval.ResourceId == Guid.Empty || expectedApprovalVersion.Length != 8 ||
            !approval.RowVersion.AsSpan().SequenceEqual(expectedApprovalVersion))
            return VendorLicenseAmendmentIssuanceResult.Conflict("stale_approval_version");

        var request = await db.LicenseAmendmentRequests.SingleOrDefaultAsync(
            item => item.Id == approval.ResourceId, cancellationToken);
        if (request is null)
            return VendorLicenseAmendmentIssuanceResult.NotFound("amendment_request_not_found");
        if (request.Status != VendorLicenseAmendmentRequest.StatusPendingApproval ||
            !request.RowVersion.AsSpan().SequenceEqual(approval.ExpectedResourceRowVersion))
            return VendorLicenseAmendmentIssuanceResult.Conflict("approval_resource_stale");

        var license = await db.Licenses.SingleOrDefaultAsync(
            item => item.Id == request.LicenseId, cancellationToken);
        if (license is null)
            return VendorLicenseAmendmentIssuanceResult.NotFound("license_not_found");
        if (license.CustomerId != request.CustomerId)
            return VendorLicenseAmendmentIssuanceResult.Conflict("license_installation_mismatch");

        var customer = await db.Customers.SingleOrDefaultAsync(
            item => item.Id == request.CustomerId, cancellationToken);
        var installation = license.InstallationId is { } installationId
            ? await db.Installations.SingleOrDefaultAsync(item => item.Id == installationId, cancellationToken)
            : null;
        if (customer is null || installation is null)
            return VendorLicenseAmendmentIssuanceResult.Conflict("license_installation_mismatch");

        var now = timeProvider.GetUtcNow().ToUniversalTime();

        // The current payload comes only from the latest stored envelope after signature
        // verification against the deployment trust store (D-056); stored drafts are ignored.
        var currentPayloadResult = await TryVerifyLatestPayloadAsync(
            license, installation, IsCloudRenewalRequest(request, now), cancellationToken);
        if (currentPayloadResult.Error is not null || currentPayloadResult.Payload is null)
            return new VendorLicenseAmendmentIssuanceResult(false, currentPayloadResult.StatusCode, currentPayloadResult.Error);

        var currentPayload = currentPayloadResult.Payload;
        if (request.Kind == VendorLicenseAmendmentRequest.KindV3Entitlements)
        {
            // Persisted/direct-call rows are not trusted to satisfy create-time validation. Never
            // dereference a missing base sequence or pass unequal buffers to FixedTimeEquals.
            if (request.BaseSequence is not >= 1)
                return VendorLicenseAmendmentIssuanceResult.Conflict("invalid_amendment_request");
            if (request.BasePayloadSha256 is not { Length: 64 } || !request.BasePayloadSha256.All(Uri.IsHexDigit))
                return VendorLicenseAmendmentIssuanceResult.Conflict("amendment_base_payload_mismatch");
            var baseHash = Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes(CanonicalJson.SerializePayload(currentPayload)))).ToLowerInvariant();
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(baseHash), Encoding.ASCII.GetBytes(request.BasePayloadSha256)))
                return VendorLicenseAmendmentIssuanceResult.Conflict("amendment_base_payload_mismatch");
        }
        LicensePayload? candidate;
        string? buildError;
        switch (request.Kind)
        {
            case VendorLicenseAmendmentRequest.KindMaxCompanies:
                candidate = VendorLicenseAmendmentPayloadBuilder.TryBuildMaxCompaniesIncrease(
                    currentPayload, license, installation, customer, request.RequestedMaxCompanies!.Value, now,
                    out var maxCompaniesCandidate, out var maxCompaniesError) ? maxCompaniesCandidate : null;
                buildError = maxCompaniesError;
                break;
            case VendorLicenseAmendmentRequest.KindSupportUpdates:
                candidate = VendorLicenseAmendmentPayloadBuilder.TryBuildSupportAndUpdatePeriodExtension(
                    currentPayload, license, installation, customer, request.RequestedSupportUntilUtc,
                    request.RequestedUpdatesUntilUtc, now, out var extensionCandidate, out var extensionError) ? extensionCandidate : null;
                buildError = extensionError;
                break;
            case VendorLicenseAmendmentRequest.KindV3Entitlements:
                var subjects = await db.LicenseSubjects.AsNoTracking()
                    .Where(item => item.CustomerId == request.CustomerId).ToListAsync(cancellationToken);
                candidate = VendorLicenseAmendmentPayloadBuilder.TryBuildV3Entitlements(
                    currentPayload, license, installation, customer, request.RequestedEntitlementsJson!,
                    request.BaseSequence!.Value, subjects, now, out var v3Candidate, out var v3Error) ? v3Candidate : null;
                buildError = v3Error;
                break;
            default:
                candidate = null;
                buildError = "invalid_amendment_kind";
                break;
        }
        if (candidate is null || buildError is not null)
            return VendorLicenseAmendmentIssuanceResult.Conflict(buildError ?? "amendment_payload_invalid");
        if (VendorV3IssuanceGate.Validate(
                request.Kind == VendorLicenseAmendmentRequest.KindV3Entitlements ||
                candidate.FormatVersion == LicensePayload.SubjectEntitlementFormatVersion) is { } gateError)
            return VendorLicenseAmendmentIssuanceResult.Conflict(gateError);

        // Final-payload entitlement policy gate: the pure engine must accept the amended payload
        // before anything is signed or persisted (fail-closed; violation signs nothing).
        if (VendorAmendmentEntitlementPolicy.ValidateSuccessorKeepsEntitlements(currentPayload, candidate) is
            { } policyError)
            return VendorLicenseAmendmentIssuanceResult.Conflict(policyError);

        var creation = await envelopeFactory.CreateAsync(candidate, cancellationToken);
        if (!creation.Succeeded || creation.Envelope is null)
        {
            if (creation.ErrorCode is
                "signing_provider_unavailable" or "signing_failed" or "signing_provider_failed" or
                "signing_result_invalid" or "signed_envelope_invalid")
                return VendorLicenseAmendmentIssuanceResult.Unavailable("license_amendment_issuance_unavailable");

            return VendorLicenseAmendmentIssuanceResult.Conflict(creation.ErrorCode ?? "amendment_payload_invalid");
        }

        var envelope = creation.Envelope;
        var payloadBytes = Encoding.UTF8.GetBytes(envelope.PayloadJson);
        var payloadHash = Convert.ToHexString(SHA256.HashData(payloadBytes)).ToLowerInvariant();
        var envelopeJson = JsonSerializer.Serialize(envelope);

        // The approval pins the amendment REQUEST row version (captured after PendingApproval);
        // the license row keeps its own optimistic-concurrency version: a concurrent issuance of
        // the same license still fails SaveChanges (stale) or the unique (LicenseId, Sequence).
        db.Entry(request).Property(item => item.RowVersion).OriginalValue =
            approval.ExpectedResourceRowVersion;
        request.Status = VendorLicenseAmendmentRequest.StatusIssued;
        request.UpdatedAtUtc = now;
        request.ApprovalRequestId = approval.Id;
        // Pins the exact signed envelope this request produced: delivery and every customer
        // acknowledgement bind to (LicenseId, IssuedSequence) → stored envelope payload hash, so
        // a later issuance of the same license can never be delivered for this older request.
        request.IssuedSequence = candidate.Sequence;
        license.LastIssuedSequence = candidate.Sequence;
        // Keep the license row in lockstep with the signed payload: the delivery resolver and
        // every future amendment builder compare license.MaxCompanies against the payload's
        // value, and a stale column would reject the very amendment just issued. Support and
        // update periods exist only in the signed payload, so there is nothing to mirror.
        if (request.Kind == VendorLicenseAmendmentRequest.KindMaxCompanies ||
            request.Kind == VendorLicenseAmendmentRequest.KindV3Entitlements)
            license.MaxCompanies = candidate.Limits.MaxCompanies;
        if (request.Kind == VendorLicenseAmendmentRequest.KindV3Entitlements)
            license.ValidUntilUtc = candidate.ExpiresAtUtc;

        db.Entry(approval).Property(item => item.RowVersion).OriginalValue = expectedApprovalVersion;
        approval.Status = "Approved";
        approval.ReviewedByUserId = reviewerUserId;
        approval.ReviewedAtUtc = now;
        approval.ReviewComment = string.IsNullOrWhiteSpace(reviewComment) ? null : reviewComment.Trim();

        var issuedEnvelope = new VendorSignedLicenseEnvelope
        {
            Id = Guid.NewGuid(),
            LicenseId = license.Id,
            Sequence = candidate.Sequence,
            KeyId = envelope.Kid,
            Algorithm = envelope.Algorithm,
            EnvelopeJson = envelopeJson,
            PayloadSha256 = payloadHash,
            CreatedAtUtc = now
        };
        request.IssuedEnvelopeId = issuedEnvelope.Id;
        db.SignedLicenseEnvelopes.Add(issuedEnvelope);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return VendorLicenseAmendmentIssuanceResult.Conflict("stale_approval_or_resource_version");
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            VendorUniqueConflictLog.Log(logger, exception);
            return VendorLicenseAmendmentIssuanceResult.Conflict("license_sequence_already_issued");
        }

        // VendorAuditWriter participates in the current transaction: a failing audit append rolls
        // back the envelope, sequence, request status and approval decision together (fail-closed).
        await audit.AppendAsync(new VendorAuditWriteRequest(
            reviewerUserId, "vendor.approval.approved", nameof(VendorApprovalRequest),
            approval.Id.ToString("D"), correlationId), cancellationToken);
        await audit.AppendAsync(new VendorAuditWriteRequest(
            reviewerUserId, "vendor.amendment.issued", nameof(VendorLicenseAmendmentRequest),
            request.Id.ToString("D"), correlationId), cancellationToken);

        return VendorLicenseAmendmentIssuanceResult.Success(candidate.Sequence);
    }

    /// <summary>
    /// Applies an Approved=Rejected decision through the production decision path: marks the
    /// amendment request Rejected with a stable failure code and the approval Rejected in the
    /// caller's transaction, with RowVersion pinning and two independent audit events. Never
    /// signs or persists an envelope, and never touches payment state (D-108).
    /// </summary>
    public async Task<VendorLicenseAmendmentRejectionResult> RejectApprovedAsync(
        VendorApprovalRequest approval,
        Guid reviewerUserId,
        byte[] expectedApprovalVersion,
        string? reviewComment,
        string correlationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(approval);
        ArgumentNullException.ThrowIfNull(expectedApprovalVersion);

        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("License amendment rejection must run inside the approval transaction.");

        if (approval.ResourceType != "licenseAmendment" ||
            approval.Status != "Pending" ||
            approval.ResourceId == Guid.Empty || expectedApprovalVersion.Length != 8 ||
            !approval.RowVersion.AsSpan().SequenceEqual(expectedApprovalVersion))
            return VendorLicenseAmendmentRejectionResult.Conflict("stale_approval_version");

        var request = await db.LicenseAmendmentRequests.SingleOrDefaultAsync(
            item => item.Id == approval.ResourceId, cancellationToken);
        if (request is null)
            return VendorLicenseAmendmentRejectionResult.NotFound("amendment_request_not_found");
        if (request.Status != VendorLicenseAmendmentRequest.StatusPendingApproval ||
            !request.RowVersion.AsSpan().SequenceEqual(approval.ExpectedResourceRowVersion))
            return VendorLicenseAmendmentRejectionResult.Conflict("approval_resource_stale");

        var now = timeProvider.GetUtcNow().ToUniversalTime();
        db.Entry(request).Property(item => item.RowVersion).OriginalValue =
            approval.ExpectedResourceRowVersion;
        request.Status = VendorLicenseAmendmentRequest.StatusRejected;
        request.FailureCode = "amendment_rejected";
        request.UpdatedAtUtc = now;

        approval.Status = "Rejected";
        approval.ReviewedByUserId = reviewerUserId;
        approval.ReviewedAtUtc = now;
        approval.ReviewComment = string.IsNullOrWhiteSpace(reviewComment) ? null : reviewComment.Trim();
        db.Entry(approval).Property(item => item.RowVersion).OriginalValue = expectedApprovalVersion;

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return VendorLicenseAmendmentRejectionResult.Conflict("stale_approval_or_resource_version");
        }

        // VendorAuditWriter participates in the current transaction: a failing audit append rolls
        // the request status and approval decision back together (fail-closed).
        await audit.AppendAsync(new VendorAuditWriteRequest(
            reviewerUserId, "vendor.approval.rejected", nameof(VendorApprovalRequest),
            approval.Id.ToString("D"), correlationId), cancellationToken);
        await audit.AppendAsync(new VendorAuditWriteRequest(
            reviewerUserId, "vendor.amendment.rejected", nameof(VendorLicenseAmendmentRequest),
            request.Id.ToString("D"), correlationId), cancellationToken);

        return VendorLicenseAmendmentRejectionResult.Success();
    }

    /// <summary>
    /// Read-only review support: rebuilds the candidate from the latest signature-verified
    /// envelope and returns its summary without persisting, auditing or advancing any state.
    /// </summary>
    public async Task<VendorLicenseAmendmentPreviewResult> PreviewAsync(
        VendorLicenseAmendmentRequest request, CancellationToken cancellationToken)
    {
        var license = await db.Licenses.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == request.LicenseId, cancellationToken);
        if (license is null)
            return VendorLicenseAmendmentPreviewResult.Conflict("license_not_found");
        if (license.CustomerId != request.CustomerId)
            return VendorLicenseAmendmentPreviewResult.Conflict("license_installation_mismatch");

        var customer = await db.Customers.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == request.CustomerId, cancellationToken);
        var installation = license.InstallationId is { } installationId
            ? await db.Installations.AsNoTracking().SingleOrDefaultAsync(item => item.Id == installationId, cancellationToken)
            : null;
        if (customer is null || installation is null)
            return VendorLicenseAmendmentPreviewResult.Conflict("license_installation_mismatch");

        var now = timeProvider.GetUtcNow().ToUniversalTime();
        var currentPayloadResult = await TryVerifyLatestPayloadAsync(
            license, installation, IsCloudRenewalRequest(request, now), cancellationToken);
        if (currentPayloadResult.Error is not null || currentPayloadResult.Payload is null)
            return new VendorLicenseAmendmentPreviewResult(false, currentPayloadResult.StatusCode, currentPayloadResult.Error, null);

        LicensePayload? candidate;
        string? buildError;
        switch (request.Kind)
        {
            case VendorLicenseAmendmentRequest.KindMaxCompanies:
                candidate = VendorLicenseAmendmentPayloadBuilder.TryBuildMaxCompaniesIncrease(
                    currentPayloadResult.Payload, license, installation, customer, request.RequestedMaxCompanies!.Value, now,
                    out var maxCompaniesCandidate, out var maxCompaniesError) ? maxCompaniesCandidate : null;
                buildError = maxCompaniesError;
                break;
            case VendorLicenseAmendmentRequest.KindSupportUpdates:
                candidate = VendorLicenseAmendmentPayloadBuilder.TryBuildSupportAndUpdatePeriodExtension(
                    currentPayloadResult.Payload, license, installation, customer, request.RequestedSupportUntilUtc,
                    request.RequestedUpdatesUntilUtc, now, out var extensionCandidate, out var extensionError) ? extensionCandidate : null;
                buildError = extensionError;
                break;
            case VendorLicenseAmendmentRequest.KindV3Entitlements:
                if (request.BaseSequence is not >= 1)
                    return VendorLicenseAmendmentPreviewResult.Conflict("invalid_amendment_request");
                var subjects = await db.LicenseSubjects.AsNoTracking()
                    .Where(item => item.CustomerId == request.CustomerId).ToListAsync(cancellationToken);
                candidate = VendorLicenseAmendmentPayloadBuilder.TryBuildV3Entitlements(
                    currentPayloadResult.Payload, license, installation, customer, request.RequestedEntitlementsJson!,
                    request.BaseSequence!.Value, subjects, now, out var v3Candidate, out var v3Error) ? v3Candidate : null;
                buildError = v3Error;
                break;
            default:
                candidate = null;
                buildError = "invalid_amendment_kind";
                break;
        }
        if (candidate is null || buildError is not null)
            return VendorLicenseAmendmentPreviewResult.Conflict(buildError ?? "amendment_payload_invalid");

        return VendorLicenseAmendmentPreviewResult.Success(candidate);
    }

    /// <summary>
    /// Read-only preparation of a v3 request: verifies the latest envelope, pins BaseSequence and its
    /// payload hash, validates persisted Subject ownership and stores a normalized immutable snapshot.
    /// No request row, signature or license state is changed here.
    /// </summary>
    public async Task<(string? SnapshotJson, string? BasePayloadSha256, string? Error, int StatusCode)> PrepareV3RequestAsync(
        CreateVendorLicenseAmendmentRequest body,
        VendorLicenseAmendmentRequest transient,
        CancellationToken cancellationToken)
    {
        var license = await db.Licenses.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == body.LicenseId, cancellationToken);
        if (license is null)
            return (null, null, "license_not_found", StatusCodes.Status404NotFound);
        if (license.CustomerId != transient.CustomerId)
            return (null, null, "license_installation_mismatch", StatusCodes.Status409Conflict);
        var installation = license.InstallationId is { } installationId
            ? await db.Installations.AsNoTracking().SingleOrDefaultAsync(item => item.Id == installationId, cancellationToken)
            : null;
        if (installation is null)
            return (null, null, "license_installation_mismatch", StatusCodes.Status409Conflict);

        var now = timeProvider.GetUtcNow().ToUniversalTime();
        var verified = await TryVerifyLatestPayloadAsync(
            license, installation, IsCloudRenewalRequest(body, installation, now), cancellationToken);
        if (verified.Error is not null || verified.Payload is null)
            return (null, null, verified.Error ?? "amendment_envelope_invalid", verified.StatusCode);
        var current = verified.Payload;
        if (current.FormatVersion != LicensePayload.SubjectEntitlementFormatVersion)
            return (null, null, "v3_entitlements_require_payload_v3", StatusCodes.Status409Conflict);
        if (body.BaseSequence != current.Sequence)
            return (null, null, "amendment_base_sequence_stale", StatusCodes.Status409Conflict);
        if (body.Entitlements is null)
            return (null, null, "invalid_amendment_request", StatusCodes.Status409Conflict);

        var subjects = await db.LicenseSubjects.AsNoTracking()
            .Where(item => item.CustomerId == license.CustomerId).ToListAsync(cancellationToken);
        var companyReferences = current.CompanyEntitlements!
            .Select(company => company!.CompanyReference!).ToArray();
        if (!VendorV3AmendmentDraft.TryCreate(
                current.DeploymentModel!, body.Entitlements.MaxCompanies, body.Entitlements.ValidUntilUtc,
                body.Entitlements.Subjects, body.Entitlements.Companies, license.CustomerId, subjects,
                companyReferences, license.ValidFromUtc, out var snapshotJson, out var snapshotError))
            return (null, null, snapshotError ?? "invalid_amendment_request", StatusCodes.Status409Conflict);

        var baseHash = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(CanonicalJson.SerializePayload(current)))).ToLowerInvariant();
        return (snapshotJson, baseHash, null, StatusCodes.Status200OK);
    }

    /// <summary>
    /// Request-time period validation for support/updates amendments. The reference point is the
    /// latest STORED envelope after signature and payload-hash verification against the
    /// deployment trust store (D-056) — never operator input and never a guessed state. Returns
    /// null when the requested periods are buildable today; otherwise the same stable error code
    /// the issuance builder would fail with later, so the endpoints can reject an invalid request
    /// before it is ever stored as Requested. Payment state is deliberately absent (D-108 §1);
    /// this method is read-only and never creates, signs or issues anything by itself.
    /// </summary>
    public async Task<(string? Error, int StatusCode)> ValidateRequestedPeriodsAsync(
        Guid licenseId,
        Guid customerId,
        DateTimeOffset? requestedSupportUntilUtc,
        DateTimeOffset? requestedUpdatesUntilUtc,
        CancellationToken cancellationToken)
    {
        var license = await db.Licenses.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == licenseId, cancellationToken);
        if (license is null)
            return ("license_not_found", StatusCodes.Status404NotFound);
        if (license.CustomerId != customerId)
            return ("license_installation_mismatch", StatusCodes.Status409Conflict);
        var installation = license.InstallationId is { } installationId
            ? await db.Installations.AsNoTracking().SingleOrDefaultAsync(
                item => item.Id == installationId, cancellationToken)
            : null;
        if (installation is null)
            return ("license_installation_mismatch", StatusCodes.Status409Conflict);

        // Verification failures keep their verifier status (e.g. 503 for an untrusted signing
        // key) instead of degrading into a request conflict; invalid requested periods are 409.
        var verified = await TryVerifyLatestPayloadAsync(
            license, installation, allowExpiredCloudRenewal: false, cancellationToken);
        if (verified.Error is not null || verified.Payload is null)
            return (verified.Error ?? "amendment_envelope_invalid", verified.StatusCode);

        var ruleError = VendorLicenseAmendmentPayloadBuilder.ValidateRequestedPeriods(
            verified.Payload, requestedSupportUntilUtc, requestedUpdatesUntilUtc,
            timeProvider.GetUtcNow().ToUniversalTime());
        return (ruleError, ruleError is null
            ? StatusCodes.Status200OK
            : StatusCodes.Status409Conflict);
    }

    internal static bool IsCloudRenewalRequest(
        VendorLicenseAmendmentRequest request, DateTimeOffset now) =>
        request.Kind == VendorLicenseAmendmentRequest.KindV3Entitlements &&
        VendorV3AmendmentDraft.TryParse(request.RequestedEntitlementsJson, out var snapshot) &&
        snapshot is not null &&
        string.Equals(snapshot.DeploymentModel, LicenseDeploymentModels.Cloud, StringComparison.Ordinal) &&
        snapshot.ValidUntilUtc is { } validUntil && validUntil > now;

    internal static bool IsCloudRenewalRequest(
        CreateVendorLicenseAmendmentRequest body, VendorInstallation installation, DateTimeOffset now) =>
        body.Kind == VendorLicenseAmendmentRequest.KindV3Entitlements &&
        string.Equals(installation.DeploymentType, "Cloud", StringComparison.OrdinalIgnoreCase) &&
        body.Entitlements is { ValidUntilUtc: { } validUntil } && validUntil > now;

    /// <summary>
    /// Adds or removes subsystems of an issued installation-level (payload v1) license without a sales order
    /// (D-158). The same license is re-signed with the next sequence, because a Customer rejects a different
    /// LicenseId and any sequence that does not increase. Every other signed term is carried over from the latest
    /// verified envelope. Company-scoped (v2/v3) licenses keep their own amendment flow.
    /// </summary>
    public async Task<VendorLicenseAmendmentIssuanceResult> ReissueSubsystemsAsync(
        Guid licenseId, byte[] expectedLicenseVersion, IReadOnlyList<string> requestedSubsystems,
        Guid actorUserId, string correlationId, CancellationToken cancellationToken)
    {
        var codes = requestedSubsystems.Select(code => code?.Trim() ?? string.Empty)
            .Order(StringComparer.Ordinal).ToArray();
        if (codes.Contains(LicenseSubsystemCodes.TradeImport, StringComparer.OrdinalIgnoreCase))
            return VendorLicenseAmendmentIssuanceResult.Conflict("trade_requires_company_scope");
        if (codes.Length == 0 || codes.Any(code => !LicenseSubsystemCodes.IsAllowed(code)) ||
            codes.Distinct(StringComparer.Ordinal).Count() != codes.Length)
            return VendorLicenseAmendmentIssuanceResult.Conflict("invalid_subsystems");

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Until commit, no approval or amendment request can appear for this license after the checks below.
        await VendorRowLocks.LicenseAsync(db, licenseId, cancellationToken);
        var license = await db.Licenses.SingleOrDefaultAsync(item => item.Id == licenseId, cancellationToken);
        if (license is null)
            return VendorLicenseAmendmentIssuanceResult.NotFound("license_not_found");
        if (!license.RowVersion.AsSpan().SequenceEqual(expectedLicenseVersion))
            return VendorLicenseAmendmentIssuanceResult.Conflict("stale_row_version");
        if (license.Status != "Issued")
            return VendorLicenseAmendmentIssuanceResult.Conflict("license_not_issued");
        if (license.CompanyEntitlementsDraftJson is not null)
            return VendorLicenseAmendmentIssuanceResult.Conflict("subsystems_change_company_scoped");
        if (await db.LicenseAmendmentRequests.AnyAsync(item => item.LicenseId == licenseId &&
                (item.Status == VendorLicenseAmendmentRequest.StatusRequested ||
                 item.Status == VendorLicenseAmendmentRequest.StatusPendingApproval), cancellationToken))
            return VendorLicenseAmendmentIssuanceResult.Conflict("amendment_pending");
        // Changing the row would strand a pending license approval (for example a revocation).
        if (await db.ApprovalRequests.AnyAsync(item => item.ResourceType == "license" &&
                item.ResourceId == licenseId && item.Status == "Pending", cancellationToken))
            return VendorLicenseAmendmentIssuanceResult.Conflict("license_approval_pending");

        // Held until commit: a suspension decided meanwhile waits, so no lock file is signed for a suspended owner.
        await VendorRowLocks.CustomerAsync(db, license.CustomerId, cancellationToken);
        if (license.InstallationId is { } lockedInstallationId)
            await VendorRowLocks.InstallationAsync(db, lockedInstallationId, cancellationToken);
        var installation = license.InstallationId is { } installationId
            ? await db.Installations.SingleOrDefaultAsync(item => item.Id == installationId, cancellationToken)
            : null;
        if (installation is null)
            return VendorLicenseAmendmentIssuanceResult.Conflict("license_installation_mismatch");
        var customer = await db.Customers.SingleOrDefaultAsync(item => item.Id == license.CustomerId, cancellationToken);
        if (customer?.Status != "Active" || installation.Status != "Active")
            return VendorLicenseAmendmentIssuanceResult.Conflict("license_not_amendable");

        var current = await TryVerifyLatestPayloadAsync(license, installation, false, cancellationToken);
        if (current.Error is not null || current.Payload is null)
            return new VendorLicenseAmendmentIssuanceResult(false, current.StatusCode, current.Error);
        var payload = current.Payload;
        if (payload.FormatVersion != LicensePayload.LegacyFormatVersion)
            return VendorLicenseAmendmentIssuanceResult.Conflict("subsystems_change_company_scoped");
        if (codes.SequenceEqual(payload.Limits.Subsystems.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            return VendorLicenseAmendmentIssuanceResult.Conflict("subsystems_unchanged");

        var previous = string.Join(',', payload.Limits.Subsystems.Order(StringComparer.Ordinal));
        var now = timeProvider.GetUtcNow().ToUniversalTime();
        var candidate = payload with
        {
            IssuedAtUtc = now > payload.IssuedAtUtc ? now : payload.IssuedAtUtc,
            Sequence = payload.Sequence + 1,
            Limits = new LicenseLimits(payload.Limits.MaxCompanies, Array.AsReadOnly(codes))
        };
        if (StructuralValidation.ValidatePayload(candidate).Count > 0 ||
            !LicenseRevisionRules.TryValidateSuccessor(payload, candidate, out _))
            return VendorLicenseAmendmentIssuanceResult.Conflict("amendment_payload_invalid");

        var creation = await envelopeFactory.CreateAsync(candidate, cancellationToken);
        if (!creation.Succeeded || creation.Envelope is null)
        {
            if (creation.ErrorCode is
                "signing_provider_unavailable" or "signing_failed" or "signing_provider_failed" or
                "signing_result_invalid" or "signed_envelope_invalid")
                return VendorLicenseAmendmentIssuanceResult.Unavailable("license_amendment_issuance_unavailable");
            return VendorLicenseAmendmentIssuanceResult.Conflict(creation.ErrorCode ?? "amendment_payload_invalid");
        }

        var envelope = creation.Envelope;
        db.Entry(license).Property(item => item.RowVersion).OriginalValue = expectedLicenseVersion;
        license.LastIssuedSequence = candidate.Sequence;
        license.SubsystemsJson = JsonSerializer.Serialize(codes);
        db.SignedLicenseEnvelopes.Add(new VendorSignedLicenseEnvelope
        {
            Id = Guid.NewGuid(),
            LicenseId = license.Id,
            Sequence = candidate.Sequence,
            KeyId = envelope.Kid,
            Algorithm = envelope.Algorithm,
            EnvelopeJson = JsonSerializer.Serialize(envelope),
            PayloadSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(envelope.PayloadJson)))
                .ToLowerInvariant(),
            CreatedAtUtc = now
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return VendorLicenseAmendmentIssuanceResult.Conflict("stale_row_version");
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            if (logger is not null) VendorUniqueConflictLog.Log(logger, exception);
            return VendorLicenseAmendmentIssuanceResult.Conflict("license_sequence_already_issued");
        }

        await audit.AppendAsync(new VendorAuditWriteRequest(
            actorUserId, "vendor.license.subsystems-changed", nameof(VendorLicense),
            license.Id.ToString("D"), correlationId,
            // No sales order or approval exists for this change, so the audit keeps before and after.
            VendorAuditMetadata.TryNormalize(JsonSerializer.Serialize(
                new { field = "subsystems", from = previous, to = string.Join(',', codes) }), out var metadata)
                ? metadata : null), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return VendorLicenseAmendmentIssuanceResult.Success(candidate.Sequence);
    }

    private async Task<(LicensePayload? Payload, int StatusCode, string? Error)> TryVerifyLatestPayloadAsync(
        VendorLicense license, VendorInstallation installation, bool allowExpiredCloudRenewal,
        CancellationToken cancellationToken)
    {
        var storedEnvelope = await db.SignedLicenseEnvelopes.AsNoTracking()
            .Where(item => item.LicenseId == license.Id)
            .OrderByDescending(item => item.Sequence)
            .FirstOrDefaultAsync(cancellationToken);
        if (storedEnvelope is null || storedEnvelope.Sequence != license.LastIssuedSequence)
            return (null, StatusCodes.Status409Conflict, "amendment_envelope_missing");

        LicenseEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<LicenseEnvelope>(storedEnvelope.EnvelopeJson, EnvelopeJsonOptions);
        }
        catch (JsonException)
        {
            return (null, StatusCodes.Status409Conflict, "amendment_envelope_invalid");
        }

        if (envelope is null ||
            envelope.FormatVersion != LicenseAlgorithms.CurrentFormatVersion ||
            !string.Equals(envelope.Kid, storedEnvelope.KeyId, StringComparison.Ordinal) ||
            !string.Equals(envelope.Algorithm, storedEnvelope.Algorithm, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(envelope.PayloadJson) ||
            !string.Equals(
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(envelope.PayloadJson))).ToLowerInvariant(),
                storedEnvelope.PayloadSha256, StringComparison.Ordinal))
            return (null, StatusCodes.Status409Conflict, "amendment_envelope_invalid");

        if (!trustStore.TryGetTrustedPublicKey(envelope.Kid, out var publicKey))
            return (null, StatusCodes.Status503ServiceUnavailable, "amendment_signing_key_untrusted");

        var inspector = new VendorLicenseEnvelopeInspector(timeProvider);
        // Only a Cloud v3 request that extends the term into the future may use an expired base.
        // Every other amendment path evaluates the current envelope normally. Signature, canonical
        // payload, NotBefore and installation binding remain mandatory in both cases.
        var validation = inspector.Validate(
            envelope, installation.Id.ToString("D"), publicKey.ToArray(), allowExpiredTerm: allowExpiredCloudRenewal);
        if (!validation.Success || validation.Payload is null ||
            validation.Status is LicenseStatus.Grace or LicenseStatus.Restricted or LicenseStatus.Invalid)
            return (null, StatusCodes.Status409Conflict, "amendment_signature_or_payload_invalid");

        var payload = validation.Payload;
        if (payload.Sequence != storedEnvelope.Sequence ||
            !string.Equals(payload.LicenseId, license.Id.ToString("D"), StringComparison.Ordinal) ||
            !string.Equals(payload.InstallationId, installation.Id.ToString("D"), StringComparison.Ordinal))
            return (null, StatusCodes.Status409Conflict, "amendment_envelope_binding_invalid");

        return (payload, StatusCodes.Status200OK, null);
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: 2601 or 2627 };
}

public sealed record VendorLicenseAmendmentRejectionResult(bool Succeeded, int StatusCode, string? ErrorCode)
{
    public static VendorLicenseAmendmentRejectionResult Success() =>
        new(true, StatusCodes.Status200OK, null);
    public static VendorLicenseAmendmentRejectionResult Conflict(string code) =>
        new(false, StatusCodes.Status409Conflict, code);
    public static VendorLicenseAmendmentRejectionResult NotFound(string code) =>
        new(false, StatusCodes.Status404NotFound, code);
}

public sealed record VendorLicenseAmendmentIssuanceResult(bool Succeeded, int StatusCode, string? ErrorCode)
{
    public static VendorLicenseAmendmentIssuanceResult Success(int sequence) =>
        new(true, StatusCodes.Status200OK, null);
    public static VendorLicenseAmendmentIssuanceResult Conflict(string code) =>
        new(false, StatusCodes.Status409Conflict, code);
    public static VendorLicenseAmendmentIssuanceResult NotFound(string code) =>
        new(false, StatusCodes.Status404NotFound, code);
    public static VendorLicenseAmendmentIssuanceResult Unavailable(string code) =>
        new(false, StatusCodes.Status503ServiceUnavailable, code);
}

public sealed record VendorLicenseAmendmentPreviewResult(
    bool Succeeded, int StatusCode, string? ErrorCode, VendorLicenseAmendmentPreviewSummary? Candidate)
{
    public static VendorLicenseAmendmentPreviewResult Success(LicensePayload candidate) =>
        new(true, StatusCodes.Status200OK, null, new VendorLicenseAmendmentPreviewSummary(
            candidate.Sequence, candidate.Limits.MaxCompanies, candidate.SupportUntilUtc,
            candidate.UpdatesUntilUtc, candidate.IssuedAtUtc, CanonicalJson.SerializePayload(candidate)));
    public static VendorLicenseAmendmentPreviewResult Conflict(string code) =>
        new(false, StatusCodes.Status409Conflict, code, null);
}

public sealed record VendorLicenseAmendmentPreviewSummary(
    int Sequence, int? MaxCompanies, DateTimeOffset? SupportUntilUtc,
    DateTimeOffset? UpdatesUntilUtc, DateTimeOffset IssuedAtUtc, string PayloadJson);
