using System.Security.Cryptography;
using System.Text;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Signing;
using Microsoft.AspNetCore.Authorization;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Domain;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Explicit operator-initiated license amendment requests tied to purchased sales order lines
/// (D-108/D-109). Starting a request only records intent: the candidate payload is rebuilt by the
/// official builder from the latest signature-verified envelope, reviewed as a separate approval
/// and issued by the existing signing pipeline. Payment verification never starts or issues an
/// amendment, and company-scoped kinds stay Blocked until CompanyReference mapping (#392) is
/// operational.
/// </summary>
public static class VendorLicenseAmendmentEndpoints
{
    public static IEndpointRouteBuilder MapVendorLicenseAmendmentEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/vendor/license-amendment-requests");

        group.MapPost("/preview", async (
            CreateVendorLicenseAmendmentRequest body, HttpContext context,
            IAntiforgery antiforgery, IAuthorizationService authorization, VendorDbContext db,
            VendorLicenseAmendmentIssuanceService issuance, TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            var access = await authorization.AuthorizeAsync(
                context.User,
                VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesManage));
            if (!access.Succeeded) return Results.Forbid();

            var (request, error) = await BuildTransientRequestAsync(
                body, db, timeProvider, requireFreshCheck: false, ct);
            if (error is not null || request is null)
                return Results.Conflict(new { error });

            var (periodError, periodStatus) = await ValidateRequestedPeriodsAsync(
                body, request, issuance, ct);
            if (periodError is not null)
                return Results.Json(new { error = periodError }, statusCode: periodStatus);
            if (request.Kind == VendorLicenseAmendmentRules.KindV3Entitlements)
            {
                var prepared = await issuance.PrepareV3RequestAsync(body, request, ct);
                if (prepared.Error is not null)
                    return Results.Json(new { error = prepared.Error }, statusCode: prepared.StatusCode);
                request.RequestedEntitlementsJson = prepared.SnapshotJson;
                request.BasePayloadSha256 = prepared.BasePayloadSha256;
            }

            var preview = await issuance.PreviewAsync(request, ct);
            if (!preview.Succeeded || preview.Candidate is null)
                return Results.Json(new { error = preview.ErrorCode }, statusCode: preview.StatusCode);

            return Results.Ok(new
            {
                sequence = preview.Candidate.Sequence,
                maxCompanies = preview.Candidate.MaxCompanies,
                supportUntilUtc = preview.Candidate.SupportUntilUtc,
                updatesUntilUtc = preview.Candidate.UpdatesUntilUtc,
                issuedAtUtc = preview.Candidate.IssuedAtUtc,
                payloadJson = preview.Candidate.PayloadJson,
                issuanceGate = VendorV3IssuanceGate.Validate(body.Kind == VendorLicenseAmendmentRules.KindV3Entitlements)
            });
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesManage));

        group.MapPost("/", async (
            CreateVendorLicenseAmendmentRequest body, HttpContext context,
            IAntiforgery antiforgery, IAuthorizationService authorization, VendorDbContext db,
            VendorLicenseAmendmentIssuanceService issuance,
            UserManager<VendorAdminUser> users, IVendorAuditWriter audit,
            TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            var access = await authorization.AuthorizeAsync(
                context.User,
                VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesManage));
            if (!access.Succeeded) return Results.Forbid();

            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();

            var idempotencyKey = body.IdempotencyKey?.Trim();
            if (idempotencyKey is { Length: > 0 } && !VendorLicenseAmendmentFingerprint.IsValidKey(idempotencyKey))
                return Results.BadRequest(new { error = "invalid_amendment_idempotency_key" });
            if (idempotencyKey is { Length: 0 }) idempotencyKey = null;
            string? fingerprint = null;
            if (idempotencyKey is not null)
            {
                fingerprint = VendorLicenseAmendmentFingerprint.Compute(body);
                var replay = await db.LicenseAmendmentRequests.AsNoTracking()
                    .SingleOrDefaultAsync(item => item.IdempotencyKey == idempotencyKey, ct);
                if (replay is not null)
                    return string.Equals(replay.IdempotencyFingerprint, fingerprint, StringComparison.Ordinal)
                        ? Results.Ok(ToResponse(replay))
                        : Results.Conflict(new { error = "idempotency_key_mismatch" });
            }

            var (transient, error) = await BuildTransientRequestAsync(
                body, db, timeProvider, requireFreshCheck: true, ct);
            if (error is not null || transient is null)
            {
                // A concurrent keyed request may have committed after the first lookup and
                // before the active-line check. Recover that exact retry rather than reporting
                // an unrelated active-request conflict.
                if (error == "amendment_request_already_active" && idempotencyKey is not null)
                {
                    var raced = await db.LicenseAmendmentRequests.AsNoTracking()
                        .SingleOrDefaultAsync(item => item.IdempotencyKey == idempotencyKey, ct);
                    if (raced is not null)
                        return string.Equals(raced.IdempotencyFingerprint, fingerprint, StringComparison.Ordinal)
                            ? Results.Ok(ToResponse(raced))
                            : Results.Conflict(new { error = "idempotency_key_mismatch" });
                }
                return Results.Conflict(new { error });
            }

            // supportUpdates requests are validated against the latest SIGNATURE-VERIFIED
            // envelope before anything is stored: an invalid or not-yet-extendable period fails
            // here with an actionable code instead of surfacing later at issuance time.
            var (periodError, periodStatus) = await ValidateRequestedPeriodsAsync(
                body, transient, issuance, ct);
            if (periodError is not null)
                return Results.Json(new { error = periodError }, statusCode: periodStatus);
            if (transient.Kind == VendorLicenseAmendmentRules.KindV3Entitlements)
            {
                var prepared = await issuance.PrepareV3RequestAsync(body, transient, ct);
                if (prepared.Error is not null)
                    return Results.Json(new { error = prepared.Error }, statusCode: prepared.StatusCode);
                transient.RequestedEntitlementsJson = prepared.SnapshotJson;
                transient.BasePayloadSha256 = prepared.BasePayloadSha256;
            }

            var request = new VendorLicenseAmendmentRequest
            {
                Id = Guid.NewGuid(),
                OrderId = transient.OrderId,
                OrderLineId = transient.OrderLineId,
                CustomerId = transient.CustomerId,
                LicenseId = transient.LicenseId,
                Kind = transient.Kind,
                RequestedMaxCompanies = transient.RequestedMaxCompanies,
                RequestedSupportUntilUtc = transient.RequestedSupportUntilUtc,
                RequestedUpdatesUntilUtc = transient.RequestedUpdatesUntilUtc,
                BaseSequence = transient.BaseSequence,
                BasePayloadSha256 = transient.BasePayloadSha256,
                RequestedEntitlementsJson = transient.RequestedEntitlementsJson,
                Reason = transient.Reason,
                IdempotencyKey = idempotencyKey,
                IdempotencyFingerprint = fingerprint,
                Status = VendorLicenseAmendmentRequest.StatusRequested,
                RequestedByUserId = actor.Id,
                CreatedAtUtc = timeProvider.GetUtcNow().ToUniversalTime(),
                UpdatedAtUtc = timeProvider.GetUtcNow().ToUniversalTime()
            };
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // A subsystem change may have re-signed the license since a pinned base sequence was read.
            await VendorRowLocks.LicenseAsync(db, request.LicenseId, ct);
            if (!await db.Licenses.AnyAsync(item => item.Id == request.LicenseId && item.Status == "Issued" &&
                    (request.BaseSequence == null || item.LastIssuedSequence == request.BaseSequence), ct))
                return Results.Conflict(new { error = "stale_row_version" });
            db.LicenseAmendmentRequests.Add(request);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
            {
                if (idempotencyKey is not null)
                {
                    var raced = await db.LicenseAmendmentRequests.AsNoTracking()
                        .SingleOrDefaultAsync(item => item.IdempotencyKey == idempotencyKey, ct);
                    if (raced is not null)
                        return string.Equals(raced.IdempotencyFingerprint, fingerprint, StringComparison.Ordinal)
                            ? Results.Ok(ToResponse(raced))
                            : Results.Conflict(new { error = "idempotency_key_mismatch" });
                }
                return Results.Conflict(new { error = "amendment_request_already_active" });
            }

            // The audit event shares the request's transaction: a failing audit append rolls the
            // request row back instead of leaving an unaudited purchase-fulfillment record.
            await audit.AppendAsync(new VendorAuditWriteRequest(
                actor.Id, "vendor.amendment.requested", nameof(VendorLicenseAmendmentRequest),
                request.Id.ToString("D"), CorrelationId(context)), ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/vendor/license-amendment-requests/{request.Id:D}", ToResponse(request));
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesManage));

        group.MapGet("/", async (
            int? page, int? pageSize, Guid? orderId, Guid? customerId, VendorDbContext db,
            TimeProvider timeProvider, CancellationToken ct) =>
        {
            var paging = VendorPageRequest.Normalize(page, pageSize);
            IQueryable<VendorLicenseAmendmentRequest> query = db.LicenseAmendmentRequests.AsNoTracking();
            if (orderId is { } orderFilter) query = query.Where(item => item.OrderId == orderFilter);
            if (customerId is { } customerFilter) query = query.Where(item => item.CustomerId == customerFilter);
            query = query.OrderByDescending(item => item.CreatedAtUtc).ThenBy(item => item.Id);
            var totalCount = await query.CountAsync(ct);
            var items = await query.Skip(paging.Skip).Take(paging.PageSize)
                .Select(item => ToResponse(item))
                .ToListAsync(ct);
            return Results.Ok(new VendorPageResponse<VendorLicenseAmendmentResponse>(items, paging.Page, paging.PageSize, totalCount));
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesRead));

        group.MapGet("/{id:guid}", async (
            Guid id, VendorDbContext db, CancellationToken ct) =>
        {
            var request = await db.LicenseAmendmentRequests.AsNoTracking()
                .Where(item => item.Id == id)
                .Select(item => ToResponse(item))
                .SingleOrDefaultAsync(ct);
            return request is null ? Results.NotFound() : Results.Ok(request);
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesRead));

        group.MapPost("/{id:guid}/approval-request", async (
            Guid id, CreateVendorLicenseAmendmentApprovalRequest body, HttpContext context,
            IAntiforgery antiforgery, IAuthorizationService authorization, VendorDbContext db,
            UserManager<VendorAdminUser> users, IVendorAuditWriter audit,
            TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            if (!VendorBusinessMutationRules.TryDecodeRowVersion(body.RowVersion, out var expectedRequestVersion))
                return Results.BadRequest(new { error = "invalid_amendment_approval_request" });

            var access = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("licenseAmendment", id),
                VendorResourceCatalog.PolicyFor("licenseAmendment", VendorPermissionCatalog.LicensesIssue));
            if (!access.Succeeded) return Results.Forbid();

            var request = await db.LicenseAmendmentRequests.SingleOrDefaultAsync(item => item.Id == id, ct);
            if (request is null) return Results.NotFound();
            if (request.Status != VendorLicenseAmendmentRequest.StatusRequested)
                return Results.Conflict(new { error = "invalid_amendment_transition" });
            if (!request.RowVersion.AsSpan().SequenceEqual(expectedRequestVersion))
                return Results.Conflict(new { error = "stale_row_version" });

            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var approval = new VendorApprovalRequest
            {
                Id = Guid.NewGuid(),
                ResourceType = "licenseAmendment",
                ResourceId = id,
                TargetStatus = "Issued",
                ExpectedResourceRowVersion = expectedRequestVersion,
                RequestedByUserId = actor.Id,
                RequestedAtUtc = timeProvider.GetUtcNow().ToUniversalTime(),
                Status = "Pending"
            };
            db.ApprovalRequests.Add(approval);
            request.Status = VendorLicenseAmendmentRequest.StatusPendingApproval;
            request.ApprovalRequestId = approval.Id;
            request.UpdatedAtUtc = timeProvider.GetUtcNow().ToUniversalTime();
            try
            {
                await db.SaveChangesAsync(ct);
                // The approval must pin the request state it approved: PendingApproval, which is
                // the row version EF assigned by the save above (the operator-submitted version
                // belonged to Requested and is intentionally superseded here).
                approval.ExpectedResourceRowVersion = request.RowVersion.ToArray();
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                // A concurrent write raced the pre-transaction version check: fail closed.
                return Results.Conflict(new { error = "stale_row_version" });
            }
            catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
            {
                return Results.Conflict(new { error = "approval_already_pending" });
            }

            await audit.AppendAsync(new VendorAuditWriteRequest(
                actor.Id, "vendor.amendment.approval-requested", nameof(VendorLicenseAmendmentRequest),
                id.ToString("D"), CorrelationId(context)), ct);
            await tx.CommitAsync(ct);
            return Results.Accepted($"/api/vendor/approvals/{approval.Id:D}",
                new { approval.Id, RowVersion = Convert.ToBase64String(approval.RowVersion) });
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesIssue));

        group.MapPost("/{id:guid}/delivery", async (
            Guid id, HttpContext context,
            IAntiforgery antiforgery, IAuthorizationService authorization, VendorDbContext db,
            UserManager<VendorAdminUser> users,
            VendorLicenseAmendmentDeliveryService delivery, CancellationToken ct) =>
        {
            // Review fix: every response path of this handler is no-store (docs/SECURITY.md policy,
            // including the early 400/403/404 returns below).
            context.Response.Headers.CacheControl = "no-store";

            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });

            var access = await authorization.AuthorizeAsync(
                context.User,
                VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesIssue));
            if (!access.Succeeded) return Results.Forbid();

            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();

            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
            // A3 review fix: read the row inside the Serializable transaction with UPDLOCK (like the
            // acknowledgement intake) so a concurrent duplicate delivery blocks here — instead of
            // deadlocking on two shared locks — and, after the first delivery commits, observes
            // Delivered and answers as the documented idempotent re-export.
            var request = await db.LicenseAmendmentRequests
                .FromSqlRaw("SELECT * FROM VendorLicenseAmendmentRequests WITH (UPDLOCK, ROWLOCK) WHERE Id = {0}", id)
                .SingleOrDefaultAsync(ct);
            if (request is null) return Results.NotFound();

            var result = await delivery.DeliverAsync(
                request, actor.Id, CorrelationId(context), ct);
            if (!result.Succeeded || result.Delivery is null)
            {
                return Results.Json(new { error = result.ErrorCode }, statusCode: result.StatusCode);
            }

            await tx.CommitAsync(ct);
            return Results.Ok(result.Delivery);
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesIssue));

        // Machine-to-machine endpoint: authenticate the signed acknowledgement using a
        // deployment-configured trust key, not the browser session or an envelope-supplied key.
        // The canonical envelope/validator/trust store are the provisioning ones (S-B decision:
        // no second signature protocol); bindings are the amendment request ID, the per-delivery
        // nonce, the delivered signed payload hash, the CustomerReference and the InstallationCode.
        group.MapPost("/{id:guid}/acknowledgement", async (
            Guid id, CustomerProvisioningAcknowledgementEnvelope? envelope,
            VendorDbContext db,
            ProvisioningAcknowledgementTrustStore trustStore,
            TimeProvider timeProvider,
            IVendorAuditWriter audit,
            HttpContext context,
            CancellationToken ct) =>
        {
            // Review fix: every response path of this handler is no-store (docs/SECURITY.md policy,
            // including the early 400/401 returns below).
            context.Response.Headers.CacheControl = "no-store";

            if (envelope is null ||
                string.IsNullOrWhiteSpace(envelope.AcknowledgementJson) ||
                envelope.AcknowledgementJson.Length > CustomerProvisioningAcknowledgementValidator.MaxAcknowledgementJsonChars)
                return Results.BadRequest(new { error = "amendment_acknowledgement_envelope_invalid" });

            if (!trustStore.TryGetTrustedPublicKey(envelope.KeyId, out var trustedPublicKey))
                return Results.Unauthorized();

            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
            // A3 review fix: read with UPDLOCK inside the Serializable transaction so a concurrent
            // duplicate acknowledgement blocks here instead of deadlocking; after the first ACK
            // commits, this read observes the stored digest and the first-wins comparison answers
            // idempotently (or 409 for a different signed outcome).
            var request = await db.LicenseAmendmentRequests
                .FromSqlRaw("SELECT * FROM VendorLicenseAmendmentRequests WITH (UPDLOCK, ROWLOCK) WHERE Id = {0}", id)
                .SingleOrDefaultAsync(ct);
            if (request is null) return Results.NotFound();

            var licence = await db.Licenses.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == request.LicenseId, ct);
            if (licence is null || licence.CustomerId != request.CustomerId)
                return Results.NotFound();
            var customer = await db.Customers.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == request.CustomerId, ct);
            var installation = licence.InstallationId is { } installationId
                ? await db.Installations.AsNoTracking().SingleOrDefaultAsync(item => item.Id == installationId, ct)
                : null;
            if (customer is null || installation is null)
                return Results.NotFound();

            // Review fix: bind every acknowledgement to the identifiers RECORDED AT DELIVERY TIME,
            // not to the live customer/installation rows — those may be edited while a signed ACK
            // is queued offline, and the offline ACK must not be stranded by such an edit.
            var deliveredCustomerNumber = request.DeliveredCustomerNumber;
            var deliveredInstallationCode = request.DeliveredInstallationCode;

            // A4 review fix: the replay digest must be stable against serializer/model evolution, so
            // it is computed over the exact received acknowledgement bytes plus the trust key id —
            // never over a re-serialization of the bound model. An exact signed retry (same bytes,
            // same key) yields the same digest; any different signed outcome yields a different one.
            var acknowledgementDigest = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
                    envelope.AcknowledgementJson + '\n' + envelope.KeyId))).ToLowerInvariant();

            // First ACK wins: an exact signed retry is idempotent; a different signed outcome can
            // never rewrite an acknowledgement already accepted for this amendment.
            if (request.AcknowledgementSha256 is not null)
            {
                // Review fix: verify the signature BEFORE treating a submission as a signed retry.
                // The replay digest does not cover the signature bytes, so an unverified submission
                // must never produce an acknowledgement-retried audit event or a 200 response.
                if (string.IsNullOrWhiteSpace(deliveredCustomerNumber) ||
                    string.IsNullOrWhiteSpace(deliveredInstallationCode))
                    return Results.Conflict(new { error = "amendment_delivery_metadata_invalid" });

                if (!trustStore.IsTrustedForInstallation(
                    envelope.KeyId,
                    deliveredCustomerNumber,
                    deliveredInstallationCode))
                    return Results.Unauthorized();

                if (!CustomerProvisioningAcknowledgementValidator.TryValidateAndVerify(
                        envelope,
                        trustedPublicKey.Span,
                        request.Id.ToString("D"),
                        request.DeliveredNonce!,
                        request.DeliveredPayloadSha256!,
                        deliveredCustomerNumber,
                        deliveredInstallationCode,
                        timeProvider.GetUtcNow().ToUniversalTime(),
                        out _,
                        out var retryValidationError))
                    return Results.BadRequest(new { error = retryValidationError });

                if (System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                        System.Text.Encoding.ASCII.GetBytes(request.AcknowledgementSha256),
                        System.Text.Encoding.ASCII.GetBytes(acknowledgementDigest)))
                {
                    await audit.AppendAsync(new VendorAuditWriteRequest(
                        null, "vendor.amendment.acknowledgement-retried", nameof(VendorLicenseAmendmentRequest),
                        request.Id.ToString("D"), CorrelationId(context)), ct);
                    await tx.CommitAsync(ct);
                    return Results.Ok(new { status = request.Status, repeated = true });
                }

                return Results.Conflict(new { error = "amendment_acknowledgement_conflict" });
            }

            if (!VendorLicenseAmendmentAcknowledgementRules.CanAcceptAcknowledgement(
                    request.Status, request.DeliveredAtUtc, request.DeliveredNonce, request.DeliveredPayloadSha256))
                return Results.Conflict(new { error = "amendment_request_not_delivered" });

            if (string.IsNullOrWhiteSpace(deliveredCustomerNumber) ||
                string.IsNullOrWhiteSpace(deliveredInstallationCode))
                return Results.Conflict(new { error = "amendment_delivery_metadata_invalid" });

            // The signing key must be explicitly scoped to the exact delivered customer/installation
            // pair, so one installation's trusted key cannot acknowledge another installation's amendment.
            if (!trustStore.IsTrustedForInstallation(
                        envelope.KeyId,
                        deliveredCustomerNumber,
                        deliveredInstallationCode))
                return Results.Unauthorized();

            if (!CustomerProvisioningAcknowledgementValidator.TryValidateAndVerify(
                    envelope,
                    trustedPublicKey.Span,
                    request.Id.ToString("D"),
                    request.DeliveredNonce!,
                    request.DeliveredPayloadSha256!,
                    deliveredCustomerNumber,
                    deliveredInstallationCode,
                    timeProvider.GetUtcNow().ToUniversalTime(),
                    out var acknowledgement,
                    out var validationError))
                return Results.BadRequest(new { error = validationError });

            // Fail closed: an outcome outside the stable amendment rejection allowlist advances
            // nothing — the row stays Delivered with no acknowledgement recorded.
            if (!VendorLicenseAmendmentAcknowledgementRules.TryResolveOutcome(
                    acknowledgement!.Result, acknowledgement.ErrorCode, out var targetStatus, out var failureCode))
                return Results.BadRequest(new { error = "amendment_acknowledgement_payload_invalid" });

            var now = timeProvider.GetUtcNow().ToUniversalTime();
            request.AcknowledgementSha256 = acknowledgementDigest;
            request.AcknowledgementKeyId = envelope.KeyId;
            request.AcknowledgementResult = acknowledgement.Result;
            request.AcknowledgementErrorCode = acknowledgement.ErrorCode;
            request.CustomerProcessedAtUtc = acknowledgement.ProcessedAtUtc.ToUniversalTime();
            request.AcknowledgedAtUtc = now;
            request.Status = targetStatus;
            request.FailureCode = failureCode;
            request.UpdatedAtUtc = now;

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict(new { error = "stale_row_version" });
            }

            await audit.AppendAsync(new VendorAuditWriteRequest(
                null,
                acknowledgement.Result == "Rejected"
                    ? "vendor.amendment.acknowledgement-rejected"
                    : "vendor.amendment.acknowledgement-confirmed",
                nameof(VendorLicenseAmendmentRequest),
                request.Id.ToString("D"), CorrelationId(context)), ct);

            await tx.CommitAsync(ct);
            return Results.Ok(new { status = request.Status, repeated = false });
        })
        .AllowAnonymous()
        .RequireRateLimiting("provisioning-acknowledgement");

        return endpoints;
    }

    /// <summary>
    /// Envelope-backed period validation for supportUpdates requests: shared by preview and
    /// creation so both paths fail identically before any state is stored. Other kinds skip
    /// this check — maxCompanies has its own rules, and no payment state is ever consulted.
    /// </summary>
    private static async Task<(string? Error, int StatusCode)> ValidateRequestedPeriodsAsync(
        CreateVendorLicenseAmendmentRequest body, VendorLicenseAmendmentRequest transient,
        VendorLicenseAmendmentIssuanceService issuance, CancellationToken ct) =>
        transient.Kind == VendorLicenseAmendmentRules.KindSupportUpdates
            ? await issuance.ValidateRequestedPeriodsAsync(
                body.LicenseId, transient.CustomerId,
                body.RequestedSupportUntilUtc, body.RequestedUpdatesUntilUtc, ct)
            : (null, StatusCodes.Status200OK);

    /// <summary>
    /// Shared eligibility validation for preview and creation. Loads the purchased line, its order
    /// and the referenced license, then applies the pure rules. Payment state is intentionally not
    /// consulted (D-108 §1). No state is persisted; the returned entity is transient.
    /// </summary>
    private static async Task<(VendorLicenseAmendmentRequest? Request, string? Error)> BuildTransientRequestAsync(
        CreateVendorLicenseAmendmentRequest body, VendorDbContext db, TimeProvider timeProvider,
        bool requireFreshCheck, CancellationToken ct)
    {
        if (body.OrderLineId == Guid.Empty || body.LicenseId == Guid.Empty)
            return (null, "invalid_amendment_request");

        var line = await db.Set<VendorSalesOrderLine>().AsNoTracking()
            .Where(item => item.Id == body.OrderLineId)
            .Select(item => new { item.Id, item.OrderId, item.ProductCode, item.LicenseId })
            .SingleOrDefaultAsync(ct);
        if (line is null) return (null, "order_line_not_found");

        var order = await db.SalesOrders.AsNoTracking()
            .Where(item => item.Id == line.OrderId)
            .Select(item => new { item.Id, item.CustomerId })
            .SingleOrDefaultAsync(ct);
        if (order is null) return (null, "order_line_not_found");

        var license = await db.Licenses.AsNoTracking()
            .Where(item => item.Id == body.LicenseId)
            .Select(item => new { item.Id, item.CustomerId, item.Status, item.MaxCompanies })
            .SingleOrDefaultAsync(ct);
        if (license is null) return (null, "license_not_found");
        if (license.CustomerId != order.CustomerId)
            return (null, "license_order_line_mismatch");

        var validationError = VendorLicenseAmendmentRules.ValidateCreate(
            body.Kind, line.ProductCode, line.LicenseId, body.LicenseId, license.Status,
            body.RequestedMaxCompanies, license.MaxCompanies,
            body.RequestedSupportUntilUtc, body.RequestedUpdatesUntilUtc,
            timeProvider.GetUtcNow().ToUniversalTime(), body.BaseSequence, body.Reason,
            body.Entitlements is not null);
        if (validationError is not null) return (null, validationError);

        // Validate the submitted line before the active-line rule so malformed retries get a
        // precise error. The caller performs keyed replay first and recovers a keyed race if this
        // check observes the concurrently committed active request.
        if (requireFreshCheck && await db.LicenseAmendmentRequests.AsNoTracking().AnyAsync(
                amendment => amendment.OrderLineId == line.Id &&
                    VendorLicenseAmendmentRules.BlockingStatuses.Contains(amendment.Status), ct))
            return (null, "amendment_request_already_active");

        return (new VendorLicenseAmendmentRequest
        {
            Id = Guid.Empty,
            OrderId = order.Id,
            OrderLineId = line.Id,
            CustomerId = order.CustomerId,
            LicenseId = license.Id,
            Kind = body.Kind!,
            RequestedMaxCompanies = body.RequestedMaxCompanies,
            RequestedSupportUntilUtc = body.RequestedSupportUntilUtc,
            RequestedUpdatesUntilUtc = body.RequestedUpdatesUntilUtc,
            BaseSequence = body.BaseSequence,
            Reason = string.IsNullOrWhiteSpace(body.Reason) ? null : body.Reason.Trim()
        }, null);
    }

    private static VendorLicenseAmendmentResponse ToResponse(VendorLicenseAmendmentRequest item) => new(
        item.Id, item.OrderId, item.OrderLineId, item.CustomerId, item.LicenseId,
        item.Kind, item.RequestedMaxCompanies, item.RequestedSupportUntilUtc,
        item.RequestedUpdatesUntilUtc, item.Status, item.ApprovalRequestId,
        item.FailureCode, item.CreatedAtUtc, item.UpdatedAtUtc,
        item.IssuedSequence, item.DeliveredAtUtc, item.AcknowledgementResult,
        item.AcknowledgedAtUtc, Convert.ToBase64String(item.RowVersion),
        item.BaseSequence, item.Reason, item.RequestedEntitlementsJson, item.IssuedEnvelopeId);

    private static bool IsUniqueConstraintViolation(DbUpdateException exception) =>
        exception.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 };

    private static string CorrelationId(HttpContext context) =>
        System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
}

/// <summary>Preview/create payload; no entitlement value is accepted as an arbitrary string.</summary>
public sealed record CreateVendorLicenseAmendmentRequest(
    Guid OrderLineId,
    Guid LicenseId,
    string? Kind,
    int? RequestedMaxCompanies,
    DateTimeOffset? RequestedSupportUntilUtc,
    DateTimeOffset? RequestedUpdatesUntilUtc,
    int? BaseSequence = null,
    string? Reason = null,
    string? IdempotencyKey = null,
    VendorV3AmendmentEntitlements? Entitlements = null);

public sealed record VendorV3AmendmentEntitlements(
    int MaxCompanies,
    DateTimeOffset? ValidUntilUtc,
    IReadOnlyList<VendorSubjectDraftInput>? Subjects,
    IReadOnlyList<VendorCompanyDraftInput>? Companies);

public sealed record CreateVendorLicenseAmendmentApprovalRequest(string RowVersion);

public sealed record VendorLicenseAmendmentResponse(
    Guid Id, Guid OrderId, Guid OrderLineId, Guid CustomerId, Guid LicenseId,
    string Kind, int? RequestedMaxCompanies, DateTimeOffset? RequestedSupportUntilUtc,
    DateTimeOffset? RequestedUpdatesUntilUtc, string Status, Guid? ApprovalRequestId,
    string? FailureCode, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc,
    int? IssuedSequence, DateTimeOffset? DeliveredAtUtc, string? AcknowledgementResult,
    DateTimeOffset? AcknowledgedAtUtc, string RowVersion,
    int? BaseSequence = null, string? Reason = null, string? RequestedEntitlementsJson = null,
    Guid? IssuedEnvelopeId = null);
