using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Domain;
using Faranou.Vendor.Persistence.Identity;
using Faranou.Vendor.Host.Signing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Persists Vendor-side provisioning intent and exposes an audited single-operator approval workflow.
/// A package is only downloadable after successful server signing; this API never claims customer-side provisioning is confirmed.
/// </summary>
public static class VendorProvisioningEndpoints
{
    private static readonly JsonSerializerOptions PayloadJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false
    };

    public static IEndpointRouteBuilder MapVendorProvisioningEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/vendor/provisioning-requests");

        // Machine-to-machine endpoint: authenticate the signed acknowledgement using a
        // deployment-configured trust key, not the browser session or an envelope-supplied key.
        group.MapPost("/{requestId}/acknowledgement", async (
            string requestId,
            CustomerProvisioningAcknowledgementEnvelope envelope,
            VendorDbContext db,
            ProvisioningAcknowledgementTrustStore trustStore,
            TimeProvider timeProvider,
            IVendorAuditWriter audit,
            HttpContext context,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";

            if (!Guid.TryParseExact(requestId, "D", out var parsedRequestId))
                return Results.BadRequest(new { error = "invalid_provisioning_request_id" });

            if (envelope is null ||
                string.IsNullOrWhiteSpace(envelope.AcknowledgementJson) ||
                envelope.AcknowledgementJson.Length > CustomerProvisioningAcknowledgementValidator.MaxAcknowledgementJsonChars)
                return Results.BadRequest(new { error = "provisioning_acknowledgement_envelope_invalid" });

            if (!trustStore.TryGetTrustedPublicKey(envelope.KeyId, out var trustedPublicKey))
                return Results.Unauthorized();

            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var item = await db.ProvisioningRequests
                .SingleOrDefaultAsync(value => value.RequestId == parsedRequestId.ToString("D"), ct);
            if (item is null) return Results.NotFound();

            var customer = await db.Customers.AsNoTracking()
                .SingleOrDefaultAsync(value => value.Id == item.CustomerId, ct);
            // Tracked: a freshly accepted acknowledgement stamps the installation's connection
            // health in the same transaction (LastSeenAtUtc).
            var installation = await db.Installations
                .SingleOrDefaultAsync(value => value.Id == item.InstallationId, ct);
            if (customer is null || installation is null || installation.CustomerId != customer.Id)
                return Results.NotFound();

            if (!trustStore.IsTrustedForInstallation(
                    envelope.KeyId,
                    customer.CustomerNumber,
                    installation.InstallationCode))
                return Results.Unauthorized();

            if (!CustomerProvisioningAcknowledgementValidator.TryValidateAndVerify(
                    envelope,
                    trustedPublicKey.Span,
                    item.RequestId,
                    item.Nonce,
                    item.PayloadSha256,
                    customer.CustomerNumber,
                    installation.InstallationCode,
                    timeProvider.GetUtcNow().ToUniversalTime(),
                    out var acknowledgement,
                    out var validationError))
                return Results.BadRequest(new { error = validationError });

            var envelopeJson = JsonSerializer.Serialize(envelope);
            var acknowledgementDigest = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(envelopeJson))).ToLowerInvariant();

            // An exact signed retry is idempotent. A different signed outcome cannot rewrite
            // an acknowledgement already accepted for this request.
            if (item.AcknowledgementSha256 is not null)
            {
                if (CryptographicOperations.FixedTimeEquals(
                        Encoding.ASCII.GetBytes(item.AcknowledgementSha256),
                        Encoding.ASCII.GetBytes(acknowledgementDigest)))
                {
                    await audit.AppendAsync(new VendorAuditWriteRequest(
                        null, "vendor.provisioning.acknowledgement-retried", nameof(VendorProvisioningRequest),
                        item.Id.ToString("D"), System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")), ct);
                    await tx.CommitAsync(ct);
                    return Results.Ok(new { status = item.Status, repeated = true });
                }

                return Results.Conflict(new { error = "provisioning_acknowledgement_conflict" });
            }

            if (item.Status != "PendingDelivery" || item.DeliveredAtUtc is null)
                return Results.Conflict(new { error = "provisioning_request_not_delivered" });

            var now = timeProvider.GetUtcNow().ToUniversalTime();
            item.AcknowledgementSha256 = acknowledgementDigest;
            item.AcknowledgementKeyId = envelope.KeyId;
            item.AcknowledgementResult = acknowledgement!.Result;
            item.AcknowledgedAtUtc = now;
            item.UpdatedAtUtc = now;

            if (!ProvisioningAcknowledgementStateRules.TryResolveOutcome(
                    acknowledgement.Result, acknowledgement.ErrorCode, out var targetStatus, out var failureCode))
                return Results.BadRequest(new { error = "provisioning_acknowledgement_payload_invalid" });

            item.Status = targetStatus;
            item.ConfirmedAtUtc = targetStatus == "Confirmed" ? now : null;
            item.FailureCode = failureCode;
            // A freshly accepted, signature-verified customer acknowledgement is the first proof
            // that the installation is alive: stamp connection health in the same transaction.
            // Exact signed retries return earlier and never rewrite this timestamp.
            installation.LastSeenAtUtc = now;

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict(new { error = "stale_provisioning_version" });
            }

            await audit.AppendAsync(new VendorAuditWriteRequest(
                null,
                acknowledgement.Result == "Rejected"
                    ? "vendor.provisioning.acknowledgement-rejected"
                    : "vendor.provisioning.acknowledgement-confirmed",
                nameof(VendorProvisioningRequest),
                item.Id.ToString("D"),
                System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")), ct);

            await tx.CommitAsync(ct);
            return Results.Ok(new { status = item.Status, repeated = false });
        })
        .AllowAnonymous()
        .RequireRateLimiting("provisioning-acknowledgement");


        group.MapPost("/", async (
            CreateVendorProvisioningRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            IAuthorizationService authorization,
            VendorDbContext db,
            UserManager<VendorAdminUser> users,
            IVendorAuditWriter audit,
            VendorProvisioningLicenseResolver licenseResolver,
            TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });

            var customer = await db.Customers.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == request.CustomerId, ct);
            var installation = await db.Installations.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == request.InstallationId, ct);
            if (customer is null || installation is null || installation.CustomerId != customer.Id)
                return Results.NotFound();

            var customerAccess = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("customer", customer.Id),
                VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersManage));
            var installationAccess = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("installation", installation.Id, customer.Id),
                VendorResourceCatalog.PolicyFor("installation", VendorPermissionCatalog.InstallationsManage));
            if (!customerAccess.Succeeded || !installationAccess.Succeeded)
                return Results.NotFound();

            var requestId = request.RequestId.ToString("D");
            var existing = await db.ProvisioningRequests.AsNoTracking()
                .SingleOrDefaultAsync(item => item.RequestId == requestId, ct);
            if (existing is not null)
            {
                // An already-committed request ID is answered from its STORED row before any rule of
                // the current build is applied to the new payload: a retry of the same request must
                // never be turned into a different record, and a validation rule that got stricter
                // after the original commit (the username shape, D-171 §5) must not break the replay.
                // The comparison uses the stored contract (payload + bound signed license), never the
                // live customer state, so an archived customer still replays exactly (D-171 §3.1).
                return await IsSameRequestAsync(
                    existing, request, customer, installation, licenseResolver, ct)
                    ? Results.Ok(ToResponse(existing))
                    : Results.Conflict(new { error = "provisioning_request_id_conflict" });
            }

            // New requests only: the current rules apply from here on.
            var validationError = VendorProvisioningRequestRules.Validate(request);
            if (validationError is not null)
                return Results.BadRequest(new { error = validationError });

            // A new provisioning request for an archived customer is refused outright (D-171 §3.1),
            // before the generic inactivity refusal, so the operator sees the real reason.
            if (await VendorLockInstallationConfirmation.ArchivedCustomerRefusalAsync(db, customer.Id, ct)
                is { } archiveRefusal)
                return Results.Conflict(new { error = archiveRefusal });
            if (!VendorProvisioningRequestRules.IsTargetActive(customer.Status, installation.Status))
                return Results.Conflict(new { error = "provisioning_target_inactive" });

            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            // The pre-transaction refusal above is only the quiet path. The customer lock is the same
            // one the archive takes, so an archive that commits first is always seen here, under a
            // fresh read inside this transaction (D-171 §3.1/§4); an archive that commits later is
            // answered by this request's own committed row, which stays replayable.
            await VendorRowLocks.CustomerAsync(db, customer.Id, ct);
            if (await VendorLockInstallationConfirmation.ArchivedCustomerRefusalAsync(db, customer.Id, ct)
                is { } concurrentArchiveRefusal)
                return Results.Conflict(new { error = concurrentArchiveRefusal });

            if (string.Equals(request.CompanyType?.Trim(), "subsidiary", StringComparison.Ordinal) &&
                !await VendorProvisioningParentReferenceRules.IsEligibleParentAsync(
                    db,
                    request.ParentCompanyReference,
                    customer.Id,
                    installation.Id,
                    request.RequestId,
                    customer.CustomerNumber,
                    installation.InstallationCode,
                    ct))
            {
                return Results.Conflict(new { error = "provisioning_parent_reference_invalid" });
            }

            var licenseBinding = await licenseResolver.ResolveLatestAsync(
                request.LicenseId, customer, installation, request.Subsystems, request.CompanyReference, ct);
            if (!licenseBinding.Succeeded)
                return Results.Json(new { error = licenseBinding.ErrorCode }, statusCode: licenseBinding.StatusCode);

            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();

            var now = timeProvider.GetUtcNow().ToUniversalTime();
            var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var payload = VendorProvisioningRequestRules.BuildPayload(
                request, requestId, customer.CustomerNumber, installation.InstallationCode,
                licenseBinding, now, nonce);
            var payloadJson = CustomerProvisioningCanonicalJson.Serialize(payload);
            var payloadHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payloadJson))).ToLowerInvariant();

            var item = new VendorProvisioningRequest
            {
                Id = Guid.NewGuid(),
                CustomerId = customer.Id,
                InstallationId = installation.Id,
                RequestId = requestId,
                Nonce = nonce,
                PayloadJson = payloadJson,
                PayloadSha256 = payloadHash,
                Status = "AwaitingSigner",
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };

            db.ProvisioningRequests.Add(item);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
            {
                VendorUniqueConflictLog.Log(context, "Faranou.Vendor.Host.Authorization.VendorProvisioningEndpoints", exception);
                await tx.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                var concurrent = await db.ProvisioningRequests.AsNoTracking()
                    .SingleOrDefaultAsync(value => value.RequestId == requestId, ct);
                if (concurrent is not null &&
                    await IsSameRequestAsync(concurrent, request, customer, installation, licenseResolver, ct))
                    return Results.Ok(ToResponse(concurrent));
                return Results.Conflict(new { error = "provisioning_request_id_conflict" });
            }

            await audit.AppendAsync(new VendorAuditWriteRequest(
                actor.Id,
                "vendor.provisioning.requested",
                nameof(VendorProvisioningRequest),
                item.Id.ToString("D"),
                System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")), ct);
            await tx.CommitAsync(ct);

            return Results.Created($"/api/vendor/provisioning-requests/{item.Id:D}", ToResponse(item));
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.CustomersManage));

        group.MapPost("/{id:guid}/approval-request", async (
            Guid id, CreateVendorProvisioningApprovalRequest request, HttpContext context,
            IAntiforgery antiforgery, IAuthorizationService authorization, VendorDbContext db,
            UserManager<VendorAdminUser> users, IVendorAuditWriter audit,
            TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            if (!VendorBusinessMutationRules.TryDecodeRowVersion(request.RowVersion, out var expectedResourceVersion))
                return Results.BadRequest(new { error = "invalid_provisioning_approval_request" });

            var item = await db.ProvisioningRequests.AsNoTracking()
                .SingleOrDefaultAsync(value => value.Id == id, ct);
            if (item is null) return Results.NotFound();

            var customerAccess = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("customer", item.CustomerId),
                VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersManage));
            var installationAccess = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("installation", item.InstallationId, item.CustomerId),
                VendorResourceCatalog.PolicyFor("installation", VendorPermissionCatalog.InstallationsManage));
            if (!customerAccess.Succeeded || !installationAccess.Succeeded)
                return Results.NotFound();

            if (item.Status != "AwaitingSigner")
                return Results.Conflict(new { error = "provisioning_request_not_awaiting_signer" });
            if (!item.RowVersion.AsSpan().SequenceEqual(expectedResourceVersion))
                return Results.Conflict(new { error = "stale_row_version" });

            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Approvals have no foreign key: lock the owner (customer deletion takes the same locks) and
            // check the target again, so a request can never be left waiting for a removed record.
            await VendorRowLocks.CustomerAsync(db, item.CustomerId, ct);
            await VendorRowLocks.InstallationAsync(db, item.InstallationId, ct);
            var current = await db.ProvisioningRequests.AsNoTracking()
                .SingleOrDefaultAsync(value => value.Id == id, ct);
            if (current is null) return Results.NotFound();
            if (current.Status != "AwaitingSigner")
                return Results.Conflict(new { error = "provisioning_request_not_awaiting_signer" });
            if (!current.RowVersion.AsSpan().SequenceEqual(expectedResourceVersion))
                return Results.Conflict(new { error = "stale_row_version" });
            var approval = new VendorApprovalRequest
            {
                Id = Guid.NewGuid(),
                ResourceType = "provisioning",
                ResourceId = item.Id,
                TargetStatus = "PendingDelivery",
                ExpectedResourceRowVersion = expectedResourceVersion,
                RequestedByUserId = actor.Id,
                RequestedAtUtc = timeProvider.GetUtcNow().ToUniversalTime(),
                Status = "Pending"
            };
            db.ApprovalRequests.Add(approval);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
            {
                VendorUniqueConflictLog.Log(context, "Faranou.Vendor.Host.Authorization.VendorProvisioningEndpoints", exception);
                return Results.Conflict(new { error = "approval_already_pending" });
            }

            await audit.AppendAsync(new VendorAuditWriteRequest(
                actor.Id, "vendor.provisioning.approval-requested", nameof(VendorProvisioningRequest),
                item.Id.ToString("D"), System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")), ct);
            await tx.CommitAsync(ct);

            return Results.Accepted($"/api/vendor/approvals/{approval.Id:D}", new
            {
                approval.Id, approval.ResourceType, approval.ResourceId, approval.TargetStatus,
                approval.RequestedAtUtc, approval.Status, RowVersion = Convert.ToBase64String(approval.RowVersion)
            });
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.ApprovalsRequest));

        group.MapPost("/{id:guid}/package/export", async (
            Guid id, HttpContext context, IAntiforgery antiforgery,
            IAuthorizationService authorization, VendorDbContext db,
            UserManager<VendorAdminUser> users, IVendorAuditWriter audit,
            VendorProvisioningLicenseResolver licenseResolver,
            TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });

            var item = await db.ProvisioningRequests
                .SingleOrDefaultAsync(value => value.Id == id, ct);
            if (item is null) return Results.NotFound();
            var customerAccess = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("customer", item.CustomerId),
                VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersRead));
            var installationAccess = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("installation", item.InstallationId, item.CustomerId),
                VendorResourceCatalog.PolicyFor("installation", VendorPermissionCatalog.InstallationsRead));
            if (!customerAccess.Succeeded || !installationAccess.Succeeded)
                return Results.NotFound();

            if (item.Status != "PendingDelivery" ||
                string.IsNullOrWhiteSpace(item.KeyId) ||
                string.IsNullOrWhiteSpace(item.Algorithm) ||
                string.IsNullOrWhiteSpace(item.SignatureBase64))
                return Results.Conflict(new { error = "provisioning_package_not_ready" });

            // Keep target status stable until delivery metadata and the audit event commit.
            // A request can be signed while active and then suspended before the package is exported.
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var target = await (
                from targetInstallation in db.Installations.AsNoTracking()
                join targetCustomer in db.Customers.AsNoTracking()
                    on targetInstallation.CustomerId equals targetCustomer.Id
                where targetInstallation.Id == item.InstallationId &&
                      targetInstallation.CustomerId == item.CustomerId
                select new
                {
                    CustomerStatus = targetCustomer.Status,
                    InstallationStatus = targetInstallation.Status
                }).SingleOrDefaultAsync(ct);

            if (target is null)
                return Results.NotFound();

            // Suspending or expiring a target still refuses the delivery of a stale signed package,
            // while an ARCHIVED customer does not: the request was accepted while it was active and
            // its signed package stays deliverable, so archiving never strands accepted work
            // (D-171 §3.1) and an archive racing this export is deterministic in both orders.
            if (!VendorProvisioningRequestRules.IsTargetDeliverable(target.CustomerStatus, target.InstallationStatus))
                return Results.Conflict(new { error = "provisioning_target_inactive" });

            var customer = await db.Customers.AsNoTracking()
                .SingleOrDefaultAsync(value => value.Id == item.CustomerId, ct);
            var installation = await db.Installations.AsNoTracking()
                .SingleOrDefaultAsync(value => value.Id == item.InstallationId, ct);
            if (customer is null || installation is null || installation.CustomerId != customer.Id)
                return Results.NotFound();

            CustomerProvisioningPayload? exportPayload;
            try
            {
                exportPayload = JsonSerializer.Deserialize<CustomerProvisioningPayload>(item.PayloadJson, PayloadJsonOptions);
            }
            catch (JsonException)
            {
                return Results.Conflict(new { error = "provisioning_license_binding_required" });
            }

            if (exportPayload is null ||
                exportPayload.SchemaVersion is not (CustomerProvisioningPackageValidator.CurrentPayloadSchemaVersion or
                    CustomerProvisioningPackageValidator.CompanyReferencePayloadSchemaVersion) ||
                !Guid.TryParseExact(exportPayload.LicenseId, "D", out var exportLicenseId) ||
                exportPayload.Sequence is not int)
                return Results.Conflict(new { error = "provisioning_license_binding_required" });

            var exportBinding = await licenseResolver.ResolveLatestAsync(
                exportLicenseId, customer, installation, exportPayload.Subsystems,
                exportPayload.CompanyReference, ct, allowArchivedTarget: true);
            if (!exportBinding.Succeeded)
                return Results.Json(new { error = exportBinding.ErrorCode }, statusCode: exportBinding.StatusCode);
            if (!VendorProvisioningLicenseBindingRules.MatchesCurrentBinding(exportPayload, exportBinding))
                return Results.Conflict(new { error = "provisioning_license_sequence_stale" });

            var now = timeProvider.GetUtcNow().ToUniversalTime();
            if (item.DeliveredAtUtc is null)
            {
                item.DeliveredAtUtc = now;
                item.UpdatedAtUtc = now;
                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateConcurrencyException)
                {
                    return Results.Conflict(new { error = "stale_provisioning_version" });
                }
            }

            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();

            await audit.AppendAsync(new VendorAuditWriteRequest(
                actor.Id,
                "vendor.provisioning.package-exported", nameof(VendorProvisioningRequest),
                item.Id.ToString("D"), System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")), ct);

            await tx.CommitAsync(ct);
            context.Response.Headers["Cache-Control"] = "no-store";
            context.Response.Headers["Pragma"] = "no-cache";
            return Results.Ok(new CustomerProvisioningPackage(
                CustomerProvisioningPackageValidator.CurrentFormatVersion,
                item.KeyId!, item.Algorithm!, item.PayloadJson, item.SignatureBase64!));
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.CustomersRead));

        group.MapGet("/eligible-licenses", async (
            Guid? customerId, Guid? installationId,
            HttpContext context, IAuthorizationService authorization,
            VendorDbContext db, VendorProvisioningLicenseResolver licenseResolver,
            CancellationToken ct) =>
        {
            if (customerId is null || customerId == Guid.Empty ||
                installationId is null || installationId == Guid.Empty)
                return Results.BadRequest(new { error = "provisioning_target_required" });

            var customerAccess = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("customer", customerId.Value),
                VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersRead));
            var installationAccess = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("installation", installationId.Value, customerId.Value),
                VendorResourceCatalog.PolicyFor("installation", VendorPermissionCatalog.InstallationsRead));
            if (!customerAccess.Succeeded || !installationAccess.Succeeded)
                return Results.NotFound();

            var customer = await db.Customers.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == customerId.Value && item.Status == "Active", ct);
            var installation = await db.Installations.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == installationId.Value &&
                    item.CustomerId == customerId.Value && item.Status == "Active", ct);
            if (customer is null || installation is null)
                return Results.NotFound();

            var licenses = await db.Licenses.AsNoTracking()
                .Where(item => item.CustomerId == customer.Id && item.Status == "Issued" &&
                    (item.InstallationId == null || item.InstallationId == installation.Id))
                .OrderBy(item => item.LicenseNumber)
                .Take(100)
                .ToListAsync(ct);

            var eligible = new List<EligibleProvisioningLicenseResponse>();
            var blocked = new List<BlockedProvisioningLicenseResponse>();
            foreach (var license in licenses)
            {
                var binding = await licenseResolver.ResolveLatestAsync(
                    license.Id, customer, installation, requestedSubsystems: null, ct);
                if (!binding.Succeeded)
                {
                    var publicReason = VendorProvisioningLicenseAvailabilityRules.GetOperatorVisibleBlockReason(
                        binding.ErrorCode);
                    if (publicReason is not null)
                    {
                        blocked.Add(new BlockedProvisioningLicenseResponse(
                            license.LicenseNumber, license.ProductCode, publicReason));
                    }

                    continue;
                }

                eligible.Add(new EligibleProvisioningLicenseResponse(
                    license.Id, license.LicenseNumber, license.ProductCode,
                    binding.Sequence, binding.Subsystems!));
            }

            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new { items = eligible, blockedItems = blocked });
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.CustomersRead));

        group.MapGet("/eligible-parents", async (
            Guid? customerId, Guid? installationId,
            HttpContext context, IAuthorizationService authorization, VendorDbContext db, CancellationToken ct) =>
        {
            if (customerId is null || customerId == Guid.Empty ||
                installationId is null || installationId == Guid.Empty)
                return Results.BadRequest(new { error = "provisioning_target_required" });

            var customerAccess = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("customer", customerId.Value),
                VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersRead));
            var installationAccess = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("installation", installationId.Value, customerId.Value),
                VendorResourceCatalog.PolicyFor("installation", VendorPermissionCatalog.InstallationsRead));
            if (!customerAccess.Succeeded || !installationAccess.Succeeded)
                return Results.NotFound();

            var target = await db.Installations.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == installationId.Value &&
                    item.CustomerId == customerId.Value && item.Status == "Active", ct);
            if (target is null) return Results.NotFound();

            var customer = await db.Customers.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == customerId.Value && item.Status == "Active", ct);
            if (customer is null) return Results.NotFound();

            var candidates = await db.ProvisioningRequests.AsNoTracking()
                .Where(item => item.CustomerId == customerId.Value &&
                    item.InstallationId == installationId.Value &&
                    item.Status == "Confirmed" &&
                    item.ConfirmedAtUtc != null &&
                    item.AcknowledgedAtUtc != null &&
                    item.AcknowledgementSha256 != null &&
                    (item.AcknowledgementResult == "Applied" || item.AcknowledgementResult == "AlreadyApplied"))
                .OrderByDescending(item => item.ConfirmedAtUtc)
                .Take(100)
                .Select(item => new { item.RequestId, item.PayloadJson, item.ConfirmedAtUtc })
                .ToListAsync(ct);

            var eligible = new List<EligibleProvisioningParentResponse>();
            foreach (var candidate in candidates)
            {
                try
                {
                    var payload = JsonSerializer.Deserialize<CustomerProvisioningPayload>(
                        candidate.PayloadJson, PayloadJsonOptions);
                    if (payload is null ||
                        payload.CompanyType is not ("parent" or "subsidiary") ||
                        !Guid.TryParseExact(payload.RequestId, "D", out var payloadId) ||
                        !Guid.TryParseExact(candidate.RequestId, "D", out var requestId) ||
                        payloadId != requestId ||
                        !string.Equals(payload.CustomerReference, customer.CustomerNumber, StringComparison.Ordinal) ||
                        !string.Equals(payload.InstallationId, target.InstallationCode, StringComparison.Ordinal) ||
                        !string.Equals(CustomerProvisioningCanonicalJson.Serialize(payload),
                            candidate.PayloadJson, StringComparison.Ordinal))
                        continue;

                    eligible.Add(new EligibleProvisioningParentResponse(
                        requestId.ToString("D"), payload.CompanyName, payload.CompanyType, candidate.ConfirmedAtUtc));
                }
                catch (JsonException)
                {
                    // Corrupt historical requests are excluded; never use a best-effort parent match.
                }
            }

            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new { items = eligible });
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.CustomersRead));

        group.MapGet("/", async (
            Guid? customerId, int? page, int? pageSize,
            HttpContext context, IAuthorizationService authorization, VendorDbContext db,
            UserManager<VendorAdminUser> users, CancellationToken ct) =>
        {
            if (customerId is null || customerId == Guid.Empty)
                return Results.BadRequest(new { error = "customer_id_required" });

            var access = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("customer", customerId.Value),
                VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersRead));
            if (!access.Succeeded) return Results.Forbid();

            context.Response.Headers.CacheControl = "no-store";
            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();

            var pagination = VendorPageRequest.Normalize(page, pageSize);
            var query = db.ProvisioningRequests.AsNoTracking()
                .Where(item => item.CustomerId == customerId.Value)
                .OrderByDescending(item => item.CreatedAtUtc).ThenBy(item => item.Id);
            var totalCount = await query.CountAsync(ct);
            var rows = await (from item in query.Skip(pagination.Skip).Take(pagination.PageSize)
                join approval in db.ApprovalRequests.AsNoTracking().Where(approval =>
                    approval.ResourceType == "provisioning" &&
                    approval.TargetStatus == "PendingDelivery" &&
                    approval.Status == "Pending")
                    on item.Id equals approval.ResourceId into pendingApprovals
                from approval in pendingApprovals.DefaultIfEmpty()
                select new
                {
                    Item = item,
                    ApprovalStatus = approval == null ? null : approval.Status,
                    PendingApprovalId = approval != null && approval.RequestedByUserId == actor.Id
                        ? (Guid?)approval.Id : null,
                    PendingApprovalRowVersion = approval != null && approval.RequestedByUserId == actor.Id
                        ? approval.RowVersion : null
                }).ToListAsync(ct);
            var items = rows.Select(row => new ProvisioningRequestResponse(
                row.Item.Id, row.Item.CustomerId, row.Item.InstallationId, row.Item.RequestId, row.Item.Status,
                row.Item.CreatedAtUtc, row.Item.UpdatedAtUtc, row.Item.ConfirmedAtUtc, row.Item.FailureCode,
                row.Item.PayloadSha256, Convert.ToBase64String(row.Item.RowVersion),
                row.ApprovalStatus, PendingApprovalId: row.PendingApprovalId,
                PendingApprovalRowVersion: row.PendingApprovalRowVersion is null
                    ? null : Convert.ToBase64String(row.PendingApprovalRowVersion))).ToArray();
            return Results.Ok(new VendorPageResponse<ProvisioningRequestResponse>(
                items, pagination.Page, pagination.PageSize, totalCount));
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.CustomersRead));

        group.MapGet("/{id:guid}", async (
            Guid id, HttpContext context, IAuthorizationService authorization, VendorDbContext db, CancellationToken ct) =>
        {
            var item = await db.ProvisioningRequests.AsNoTracking()
                .SingleOrDefaultAsync(value => value.Id == id, ct);
            if (item is null) return Results.NotFound();

            var customerAccess = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("customer", item.CustomerId),
                VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersRead));
            var installationAccess = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("installation", item.InstallationId, item.CustomerId),
                VendorResourceCatalog.PolicyFor("installation", VendorPermissionCatalog.InstallationsRead));
            if (!customerAccess.Succeeded || !installationAccess.Succeeded)
                return Results.NotFound();

            return Results.Ok(ToResponse(item));
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.CustomersRead));

        return endpoints;
    }

    private static async Task<bool> IsSameRequestAsync(
        VendorProvisioningRequest existing,
        CreateVendorProvisioningRequest request,
        VendorCustomer customer,
        VendorInstallation installation,
        VendorProvisioningLicenseResolver licenseResolver,
        CancellationToken cancellationToken)
    {
        try
        {
            var payload = JsonSerializer.Deserialize<CustomerProvisioningPayload>(existing.PayloadJson, PayloadJsonOptions);
            if (payload is null ||
                payload.SchemaVersion is not (CustomerProvisioningPackageValidator.CurrentPayloadSchemaVersion or
                    CustomerProvisioningPackageValidator.CompanyReferencePayloadSchemaVersion) ||
                payload.Sequence is not int sequence ||
                !Guid.TryParseExact(payload.LicenseId, "D", out var payloadLicenseId) ||
                payloadLicenseId != request.LicenseId)
                return false;

            // A replay is a read of an already-accepted exchange: it must not depend on the customer
            // still being active, otherwise archiving a customer would break its exact retries.
            var binding = await licenseResolver.ResolveSequenceAsync(
                request.LicenseId, sequence, customer, installation, request.Subsystems,
                request.CompanyReference, cancellationToken, allowArchivedTarget: true);
            return binding.Succeeded &&
                   VendorProvisioningRequestRules.MatchesExisting(
                       payload, request, customer.CustomerNumber, installation.InstallationCode, binding);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static ProvisioningRequestResponse ToResponse(VendorProvisioningRequest item) =>
        new(item.Id, item.CustomerId, item.InstallationId, item.RequestId, item.Status,
            item.CreatedAtUtc, item.UpdatedAtUtc, item.ConfirmedAtUtc, item.FailureCode,
            item.PayloadSha256, Convert.ToBase64String(item.RowVersion),
            AcknowledgementResult: item.AcknowledgementResult,
            AcknowledgedAtUtc: item.AcknowledgedAtUtc);

    private static bool IsUniqueConstraintViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException { Number: 2601 or 2627 })
                return true;
        }

        return false;
    }
}

public sealed record EligibleProvisioningLicenseResponse(
    Guid LicenseId, string LicenseNumber, string ProductCode, int Sequence, IReadOnlyList<string> Subsystems);

public sealed record EligibleProvisioningParentResponse(string RequestId, string CompanyName, string CompanyType, DateTimeOffset? ConfirmedAtUtc);

public sealed record ProvisioningRequestResponse(
    Guid Id,
    Guid CustomerId,
    Guid InstallationId,
    string RequestId,
    string Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? ConfirmedAtUtc,
    string? FailureCode,
    string PayloadSha256,
    string RowVersion,
    string? ApprovalStatus = null,
    string? AcknowledgementResult = null,
    DateTimeOffset? AcknowledgedAtUtc = null,
    Guid? PendingApprovalId = null,
    string? PendingApprovalRowVersion = null);

public sealed record CreateVendorProvisioningApprovalRequest(string? RowVersion);
