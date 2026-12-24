using System.Data;
using System.Diagnostics;
using System.Text.Json.Serialization;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Domain;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Audited approval workflows for Vendor operations.
/// A request is only a proposal; the persisted resource is changed inside the decision transaction.
/// D-109 permits the same authorized operator to request and decide in Vendor v1.
/// </summary>
public static class VendorApprovalEndpoints
{
    public static IEndpointRouteBuilder MapVendorApprovalEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var approvals = endpoints.MapGroup("/api/vendor/approvals");

        // A requester may recover only their own pending operational approval. The source
        // resource permission is re-evaluated here; approval IDs are not treated as capabilities.
        //
        // The lookup exists because the server commits an approval before it answers: when that
        // answer is lost, re-posting would hit the unique pending index and the single-operator
        // workflow would dead-end. "customer" covers a customer status change (D-109), whose
        // requested status is the approval's own TargetStatus and therefore needs no extra filter.
        approvals.MapGet("/pending/{resourceType}/{resourceId:guid}", async (
            string resourceType, Guid resourceId, HttpContext context,
            IAuthorizationService authorization, VendorDbContext db,
            UserManager<VendorAdminUser> users, CancellationToken ct) =>
        {
            if (resourceId == Guid.Empty || resourceType is not ("license" or "provisioning" or "customer"))
                return Results.NotFound();

            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();

            if (resourceType == "license")
            {
                var access = await authorization.AuthorizeAsync(
                    context.User,
                    new VendorResourceDescriptor("license", resourceId),
                    VendorResourceCatalog.PolicyFor("license", VendorPermissionCatalog.LicensesIssue));
                if (!access.Succeeded) return Results.NotFound();
            }
            else if (resourceType == "customer")
            {
                // The same source permission `POST /status-change` requires, so an operator who may
                // request a status change may also recover the request they created.
                var access = await authorization.AuthorizeAsync(
                    context.User,
                    new VendorResourceDescriptor("customer", resourceId),
                    VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersManage));
                if (!access.Succeeded) return Results.NotFound();
            }
            else
            {
                var provisioning = await db.ProvisioningRequests.AsNoTracking()
                    .Where(item => item.Id == resourceId)
                    .Select(item => new { item.CustomerId, item.InstallationId })
                    .SingleOrDefaultAsync(ct);
                if (provisioning is null) return Results.NotFound();

                var customerAccess = await authorization.AuthorizeAsync(
                    context.User,
                    new VendorResourceDescriptor("customer", provisioning.CustomerId),
                    VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersManage));
                var installationAccess = await authorization.AuthorizeAsync(
                    context.User,
                    new VendorResourceDescriptor("installation", provisioning.InstallationId, provisioning.CustomerId),
                    VendorResourceCatalog.PolicyFor("installation", VendorPermissionCatalog.InstallationsManage));
                if (!customerAccess.Succeeded || !installationAccess.Succeeded)
                    return Results.NotFound();
            }

            // The lookup answers for the RESOURCE, not only for the caller: an operator must be able to
            // tell "nothing pending" (a new request is possible) from "somebody else is already
            // waiting" (a second request would only be rejected by the unique pending index). The
            // permission above is evaluated for the addressed customer first, so neither answer can be
            // used to probe a customer outside the operator's scope.
            var pendingQuery = db.ApprovalRequests.AsNoTracking()
                .Where(item => item.ResourceType == resourceType &&
                    item.ResourceId == resourceId &&
                    item.Status == "Pending");
            // License and provisioning approvals are identified by what they would issue; a customer
            // status approval is identified by the resource itself (at most one pending per
            // resource, the aggregate unique index guarantees it).
            if (resourceType != "customer")
            {
                var expectedTarget = resourceType == "license" ? "Issued" : "PendingDelivery";
                pendingQuery = pendingQuery.Where(item => item.TargetStatus == expectedTarget);
            }

            var pending = await pendingQuery
                .Select(item => new { item.Id, item.RowVersion, item.RequestedByUserId })
                .ToListAsync(ct);

            // Explicit, type-safe lookup contract so the client never has to guess:
            //   200 { status: "Pending", id, rowVersion } -> this operator's own pending approval
            //   200 { status: "PendingElsewhere" }         -> somebody else holds the pending approval
            //   200 { status: "None" }                     -> nothing is pending for this resource
            //   404                                        -> resource absent or not addressable
            //                                                by this operator (never leaks which)
            // `id`/`rowVersion` are only ever present on the `Pending` answer, so neither the foreign
            // operator nor the request itself is disclosed. Anything else (403, 5xx, transport) is
            // "unknown" for the client: it must not create a second request then, only re-check.
            context.Response.Headers.CacheControl = "no-store";
            var own = pending.FirstOrDefault(item => item.RequestedByUserId == actor.Id);
            if (own is not null)
                return Results.Ok(PendingVendorApprovalResponse.Pending(
                    own.Id, Convert.ToBase64String(own.RowVersion)));
            if (pending.Count > 0)
                return Results.Ok(PendingVendorApprovalResponse.PendingElsewhere());
            return Results.Ok(PendingVendorApprovalResponse.None());
        }).RequireAuthorization();

        approvals.MapGet("/", async (
            int? page, int? pageSize, string? status, HttpContext context,
            IAuthorizationService authorization, VendorDbContext db, CancellationToken ct) =>
        {
            if (status is not null && status is not ("Pending" or "Approved" or "Rejected" or "Stale"))
                return Results.BadRequest(new { error = "invalid_approval_status" });

            var paging = VendorPageRequest.Normalize(page, pageSize);
            IQueryable<VendorApprovalRequest> query = db.ApprovalRequests.AsNoTracking();
            if (status is not null) query = query.Where(item => item.Status == status);
            query = query.Where(item => item.ResourceType != "licenseAmendment" ||
                db.LicenseAmendmentRequests.Any(amendment => amendment.Id == item.ResourceId));
            query = query.OrderByDescending(item => item.RequestedAtUtc).ThenBy(item => item.Id);
            var totalCount = await query.CountAsync(ct);
            // The queue is readable with vendor.approvals.read, but amendment details are part of
            // the resource-authorized review workflow. Resolve the source CustomerId from SQL and
            // authorize the concrete amendment with vendor.approvals.review + vendor.licenses.issue;
            // vendor.licenses.read is deliberately not required. Unauthorized/out-of-scope rows keep
            // their queue metadata but receive no amendment snapshot or review details.
            var rows = await (from item in query.Skip(paging.Skip).Take(paging.PageSize)
                    join amendment in db.LicenseAmendmentRequests.AsNoTracking()
                        on new { item.ResourceId, item.ResourceType }
                        equals new { ResourceId = amendment.Id, ResourceType = "licenseAmendment" } into amendments
                    from amendment in amendments.DefaultIfEmpty()
                    select new
                    {
                        item.Id, item.ResourceType, item.ResourceId, item.TargetStatus,
                        item.RequestedByUserId, item.RequestedAtUtc, item.Status,
                        item.ReviewedByUserId, item.ReviewedAtUtc, item.ReviewComment, item.RowVersion,
                        CustomerId = (Guid?)amendment.CustomerId,
                        amendment.RequestedMaxCompanies, amendment.RequestedSupportUntilUtc,
                        amendment.RequestedUpdatesUntilUtc, amendment.BaseSequence, amendment.Reason,
                        amendment.RequestedEntitlementsJson
                    })
                .ToListAsync(ct);
            var canReview = (await authorization.AuthorizeAsync(
                context.User, null, VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.ApprovalsReview))).Succeeded;
            var canIssue = canReview && (await authorization.AuthorizeAsync(
                context.User, null, VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesIssue))).Succeeded;
            var customerNames = await ResolveCustomerNamesAsync(
                db, authorization, context.User, rows.Select(row => (row.ResourceType, row.ResourceId)).ToList(), ct);
            var items = new List<VendorApprovalResponse>(rows.Count);
            foreach (var row in rows)
            {
                var canReadAmendment = false;
                if (canIssue && row.ResourceType == "licenseAmendment" && row.CustomerId is { } customerId)
                {
                    var access = await authorization.AuthorizeAsync(
                        context.User,
                        new VendorResourceDescriptor("licenseAmendment", row.ResourceId, customerId),
                        VendorResourceCatalog.PolicyFor("licenseAmendment", VendorPermissionCatalog.LicensesIssue));
                    canReadAmendment = access.Succeeded;
                }

                items.Add(new VendorApprovalResponse(
                    row.Id, row.ResourceType, row.ResourceId, row.TargetStatus,
                    row.RequestedByUserId, row.RequestedAtUtc, row.Status,
                    row.ReviewedByUserId, row.ReviewedAtUtc, row.ReviewComment,
                    Convert.ToBase64String(row.RowVersion),
                    canReadAmendment ? row.RequestedMaxCompanies : null,
                    canReadAmendment ? row.RequestedSupportUntilUtc : null,
                    canReadAmendment ? row.RequestedUpdatesUntilUtc : null,
                    canReadAmendment ? row.BaseSequence : null,
                    canReadAmendment ? row.Reason : null,
                    canReadAmendment ? row.RequestedEntitlementsJson : null,
                    customerNames.GetValueOrDefault(row.ResourceId)));
            }
            return Results.Ok(new VendorPageResponse<VendorApprovalResponse>(
                items, paging.Page, paging.PageSize, totalCount));
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.ApprovalsRead));

        approvals.MapPost("/status-change", async (
            CreateVendorApprovalRequest request, HttpContext context, IAntiforgery antiforgery,
            IAuthorizationService authorization, VendorDbContext db,
            UserManager<VendorAdminUser> users, IVendorAuditWriter audit, TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            if (request.ResourceId == Guid.Empty ||
                request.ResourceType is not ("customer" or "installation") ||
                !VendorBusinessMutationRules.TryDecodeRowVersion(request.RowVersion, out var expectedResourceVersion))
                return Results.BadRequest(new { error = "invalid_approval_request" });

            var managePermission = PermissionFor(request.ResourceType);
            var access = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor(request.ResourceType, request.ResourceId),
                VendorResourceCatalog.PolicyFor(request.ResourceType, managePermission));
            if (!access.Succeeded) return Results.Forbid();

            string? currentStatus;
            byte[] currentVersion;
            if (request.ResourceType == "customer")
            {
                var resource = await db.Customers.AsNoTracking()
                    .Where(item => item.Id == request.ResourceId)
                    .Select(item => new { item.Status, item.RowVersion })
                    .SingleOrDefaultAsync(ct);
                if (resource is null) return Results.NotFound();
                currentStatus = resource.Status;
                currentVersion = resource.RowVersion;
            }
            else
            {
                var resource = await db.Installations.AsNoTracking()
                    .Where(item => item.Id == request.ResourceId)
                    .Select(item => new { item.Status, item.RowVersion })
                    .SingleOrDefaultAsync(ct);
                if (resource is null) return Results.NotFound();
                currentStatus = resource.Status;
                currentVersion = resource.RowVersion;
            }

            if (!currentVersion.AsSpan().SequenceEqual(expectedResourceVersion))
                return Results.Conflict(new { error = "stale_row_version" });
            if (!VendorBusinessMutationRules.IsOperationalStatusTransitionAllowed(currentStatus, request.TargetStatus))
                return Results.Conflict(new { error = "invalid_status_transition" });

            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (request.ResourceType == "customer")
            {
                // The customer may have been deleted since it was read; its approval could never be decided.
                await VendorRowLocks.CustomerAsync(db, request.ResourceId, ct);
                if (!await db.Customers.AnyAsync(item => item.Id == request.ResourceId, ct)) return Results.NotFound();
            }
            else
            {
                // Customer deletion holds this lock while it checks for pending approvals and removes the installation.
                await VendorRowLocks.InstallationAsync(db, request.ResourceId, ct);
                if (!await db.Installations.AnyAsync(item => item.Id == request.ResourceId, ct)) return Results.NotFound();
            }
            var approval = new VendorApprovalRequest
            {
                Id = Guid.NewGuid(),
                ResourceType = request.ResourceType,
                ResourceId = request.ResourceId,
                TargetStatus = request.TargetStatus!,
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
                VendorUniqueConflictLog.Log(context, "Faranou.Vendor.Host.Authorization.VendorApprovalEndpoints", exception);
                return Results.Conflict(new { error = "approval_already_pending" });
            }

            await audit.AppendAsync(new VendorAuditWriteRequest(
                actor.Id, "vendor.approval.requested", nameof(VendorApprovalRequest),
                approval.Id.ToString("D"), CorrelationId()), ct);
            await tx.CommitAsync(ct);

            return Results.Accepted($"/api/vendor/approvals/{approval.Id:D}",
                ToResponse(approval));
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.ApprovalsRequest));

        approvals.MapPost("/{id:guid}/decision", async (
            Guid id, DecideVendorApprovalRequest request, HttpContext context,
            IAntiforgery antiforgery, IAuthorizationService authorization,
            VendorDbContext db, UserManager<VendorAdminUser> users,
            IVendorAuditWriter audit, VendorLicenseIssuanceService licenseIssuance,
            VendorProvisioningIssuanceService provisioningIssuance,
            VendorOfflineRevocationIssuanceService offlineRevocationIssuance,
            VendorPaymentVerificationService paymentVerification,
            VendorLicenseAmendmentIssuanceService amendmentIssuanceService,
            TimeProvider timeProvider, CancellationToken ct) =>
        {
            // Evaluated first, from the authenticated principal only: no request-controlled value gates this check.
            var canReview = (await authorization.AuthorizeAsync(
                context.User, null, VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.ApprovalsReview))).Succeeded;
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            if (!VendorBusinessMutationRules.TryDecodeRowVersion(request.RowVersion, out var expectedApprovalVersion) ||
                request.Decision is not ("Approved" or "Rejected") ||
                request.Comment?.Length > 500)
                return Results.BadRequest(new { error = "invalid_approval_decision" });

            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();

            var target = await db.ApprovalRequests.AsNoTracking()
                .Where(item => item.Id == id)
                .Select(item => new { item.ResourceType, item.ResourceId })
                .SingleOrDefaultAsync(ct);
            if (target is null) return Results.NotFound();
            var resourceType = target.ResourceType;

            // Provisioning issuance must hold a serializable view of the license row and its latest
            // signed sequence until the package signature and approval decision commit together.
            await using var tx = await db.Database.BeginTransactionAsync(
                resourceType == "provisioning" ? IsolationLevel.Serializable : IsolationLevel.ReadCommitted, ct);
            // Same order as customer deletion (customer, then approvals), so the two cannot deadlock.
            if (resourceType == "customer") await VendorRowLocks.CustomerAsync(db, target.ResourceId, ct);
            else if (resourceType == "license") await VendorRowLocks.LicenseAsync(db, target.ResourceId, ct);
            else if (resourceType == "installation") await VendorRowLocks.InstallationAsync(db, target.ResourceId, ct);
            else if (resourceType == "licenseAmendment")
            {
                // An amendment signs too: neither its license nor the owner may change until it commits.
                var owner = await (from amendment in db.LicenseAmendmentRequests.AsNoTracking()
                                   where amendment.Id == target.ResourceId
                                   join license in db.Licenses.AsNoTracking() on amendment.LicenseId equals license.Id
                                   select new { license.Id, license.CustomerId, license.InstallationId }).SingleOrDefaultAsync(ct);
                if (owner is not null)
                {
                    await VendorRowLocks.LicenseAsync(db, owner.Id, ct);
                    await VendorRowLocks.CustomerAsync(db, owner.CustomerId, ct);
                    if (owner.InstallationId is { } installationId)
                        await VendorRowLocks.InstallationAsync(db, installationId, ct);
                }
            }
            var approval = await db.ApprovalRequests.SingleOrDefaultAsync(item => item.Id == id, ct);
            if (approval is null) return Results.NotFound();
            if (approval.ResourceType is not ("customer" or "installation" or "license" or "provisioning" or "salesOrderPayment" or "licenseAmendment"))
                return Results.NotFound();

            // D-109: one authorized Vendor operator may request and decide their own V1
            // approval. Payment remains a separate business workflow with its own source
            // permission (D-108); it does not require a second human identity.
            var canSelfApprove = approval.RequestedByUserId == actor.Id;
            if (!canReview && !canSelfApprove)
                return Results.Forbid();

            // The resource authorization below still enforces the active-admin/MFA base policy
            // and the exact source permission before any decision can mutate state.
            VendorProvisioningRequest? provisioning = null;
            if (approval.ResourceType == "provisioning")
            {
                provisioning = await db.ProvisioningRequests.SingleOrDefaultAsync(
                    item => item.Id == approval.ResourceId, ct);
                if (provisioning is null) return Results.NotFound();

                var customerAccess = await authorization.AuthorizeAsync(
                    context.User,
                    new VendorResourceDescriptor("customer", provisioning.CustomerId),
                    VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersManage));
                var installationAccess = await authorization.AuthorizeAsync(
                    context.User,
                    new VendorResourceDescriptor("installation", provisioning.InstallationId, provisioning.CustomerId),
                    VendorResourceCatalog.PolicyFor("installation", VendorPermissionCatalog.InstallationsManage));
                if (!customerAccess.Succeeded || !installationAccess.Succeeded)
                    return Results.NotFound();
            }
            else
            {
                var managePermission = PermissionFor(approval.ResourceType);
                var access = await authorization.AuthorizeAsync(
                    context.User,
                    new VendorResourceDescriptor(approval.ResourceType, approval.ResourceId),
                    VendorResourceCatalog.PolicyFor(approval.ResourceType, managePermission));
                if (!access.Succeeded) return Results.NotFound();
            }

            // Do not reveal approval state or row-version validity until its target resource is authorized.
            if (!approval.RowVersion.AsSpan().SequenceEqual(expectedApprovalVersion))
                return Results.Conflict(new { error = "stale_approval_version" });
            if (approval.Status != "Pending")
                return Results.Conflict(new { error = "approval_already_decided" });
            if (provisioning is not null)
            {
                if (request.Decision == "Approved")
                {
                    var issuance = await provisioningIssuance.IssueApprovedAsync(
                        approval, actor.Id, expectedApprovalVersion,
                        request.Comment, CorrelationId(), ct);
                    if (!issuance.Succeeded)
                        return Results.Json(new { error = issuance.ErrorCode }, statusCode: issuance.StatusCode);

                    await tx.CommitAsync(ct);
                    return Results.Ok(ToResponse(approval));
                }

                if (!provisioning.RowVersion.AsSpan().SequenceEqual(approval.ExpectedResourceRowVersion) ||
                    provisioning.Status != "AwaitingSigner")
                    return Results.Conflict(new { error = "provisioning_request_stale" });

                var rejectedAt = timeProvider.GetUtcNow().ToUniversalTime();
                db.Entry(provisioning).Property(item => item.RowVersion).OriginalValue =
                    approval.ExpectedResourceRowVersion;
                provisioning.Status = "Failed";
                provisioning.FailureCode = "provisioning_rejected";
                provisioning.UpdatedAtUtc = rejectedAt;
                approval.Status = "Rejected";
                approval.ReviewedByUserId = actor.Id;
                approval.ReviewedAtUtc = rejectedAt;
                approval.ReviewComment = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim();
                db.Entry(approval).Property(item => item.RowVersion).OriginalValue = expectedApprovalVersion;
                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateConcurrencyException)
                {
                    return Results.Conflict(new { error = "stale_approval_or_provisioning_version" });
                }

                await audit.AppendAsync(new VendorAuditWriteRequest(
                    actor.Id, "vendor.approval.rejected", nameof(VendorApprovalRequest),
                    approval.Id.ToString("D"), CorrelationId()), ct);
                await audit.AppendAsync(new VendorAuditWriteRequest(
                    actor.Id, "vendor.provisioning.rejected", nameof(VendorProvisioningRequest),
                    provisioning.Id.ToString("D"), CorrelationId()), ct);
                await tx.CommitAsync(ct);
                return Results.Ok(ToResponse(approval));
            }

            // Issuance writes the signed envelope, sequence, license state, approval decision and
            // audit events inside this request's single Vendor database transaction.
            if (approval.ResourceType == "license" && request.Decision == "Approved")
            {
                if (approval.TargetStatus == "Issued")
                {
                    // Signing is irreversible: no open setup may select another installation for this license,
                    // whoever decides (wizard or approvals queue).
                    var signed = await db.Licenses.AsNoTracking().Where(item => item.Id == approval.ResourceId)
                        .Select(item => new { item.CustomerId, item.InstallationId }).SingleOrDefaultAsync(ct);
                    if (signed is not null)
                    {
                        // Lock order: license (held), customer, installation, setup.
                        await VendorRowLocks.CustomerAsync(db, signed.CustomerId, ct);
                        if (signed.InstallationId is { } signedInstallationId)
                            await VendorRowLocks.InstallationAsync(db, signedInstallationId, ct);
                        if (await VendorRowLocks.OpenSetupSelectsOtherInstallationAsync(
                                db, signed.CustomerId, approval.ResourceId, signed.InstallationId, ct))
                            return Results.Conflict(new { error = "setup_selection_changed" });
                    }
                    // The wizard is stricter: its own setup must still be open and select exactly this pair.
                    if (request.SetupId is { } setupId &&
                        !await VendorRowLocks.SetupStillSelectsAsync(db, setupId, approval.ResourceId, signed?.InstallationId, ct))
                        return Results.Conflict(new { error = "setup_selection_changed" });
                    var issuance = await licenseIssuance.IssueApprovedAsync(
                        approval, actor.Id, expectedApprovalVersion,
                        request.Comment, CorrelationId(), ct);
                    if (!issuance.Succeeded)
                        return Results.Json(new { error = issuance.ErrorCode }, statusCode: issuance.StatusCode);

                    await tx.CommitAsync(ct);
                    return Results.Ok(ToResponse(approval));
                }

                if (approval.TargetStatus == "Revoked")
                {
                    var revocation = await offlineRevocationIssuance.RevokeApprovedAsync(
                        approval, actor.Id, expectedApprovalVersion,
                        request.Comment, CorrelationId(), ct);
                    if (!revocation.Succeeded)
                        return Results.Json(new { error = revocation.ErrorCode }, statusCode: revocation.StatusCode);

                    await tx.CommitAsync(ct);
                    return Results.Ok(ToResponse(approval));
                }

                return Results.Conflict(new { error = "unsupported_license_approval_target" });
            }

            // Payment verification is a separate approval workflow (D-108): it requires its
            // own source permission and updates only payment state. D-109 permits the same
            // authorized operator to request and decide it; it never touches license issuance.
            if (approval.ResourceType == "salesOrderPayment" && request.Decision == "Approved")
            {
                var verification = await paymentVerification.DecideApprovedAsync(
                    approval, actor.Id, expectedApprovalVersion,
                    request.Comment, CorrelationId(), ct);
                if (!verification.Succeeded)
                    return Results.Json(new { error = verification.ErrorCode }, statusCode: verification.StatusCode);

                await tx.CommitAsync(ct);
                return Results.Ok(ToResponse(approval));
            }

            // Amendment issuance reuses the fail-closed license signing pipeline (D-108/D-109):
            // the candidate is rebuilt from the latest signature-verified envelope and signed as
            // the next sequence of the same license. Payment state is never consulted here.
            if (approval.ResourceType == "licenseAmendment" && request.Decision == "Approved")
            {
                var amendmentIssuance = await amendmentIssuanceService.IssueApprovedAsync(
                    approval, actor.Id, expectedApprovalVersion,
                    request.Comment, CorrelationId(), ct);
                if (!amendmentIssuance.Succeeded)
                    return Results.Json(new { error = amendmentIssuance.ErrorCode }, statusCode: amendmentIssuance.StatusCode);

                await tx.CommitAsync(ct);
                return Results.Ok(ToResponse(approval));
            }

            if (approval.ResourceType == "licenseAmendment" && request.Decision == "Rejected")
            {
                var amendmentRejection = await amendmentIssuanceService.RejectApprovedAsync(
                    approval, actor.Id, expectedApprovalVersion,
                    request.Comment, CorrelationId(), ct);
                if (!amendmentRejection.Succeeded)
                    return Results.Json(new { error = amendmentRejection.ErrorCode }, statusCode: amendmentRejection.StatusCode);

                await tx.CommitAsync(ct);
                return Results.Ok(ToResponse(approval));
            }

            var now = timeProvider.GetUtcNow().ToUniversalTime();
            var comment = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim();
            if (request.Decision == "Approved" && approval.ResourceType != "license")
            {
                var resourceIsCurrent = false;
                if (approval.ResourceType == "customer")
                {
                    var customer = await db.Customers.SingleOrDefaultAsync(item => item.Id == approval.ResourceId, ct);
                    if (customer is not null &&
                        customer.RowVersion.AsSpan().SequenceEqual(approval.ExpectedResourceRowVersion) &&
                        VendorBusinessMutationRules.IsOperationalStatusTransitionAllowed(customer.Status, approval.TargetStatus))
                    {
                        db.Entry(customer).Property(item => item.RowVersion).OriginalValue = approval.ExpectedResourceRowVersion;
                        customer.Status = approval.TargetStatus;
                        customer.UpdatedAtUtc = now;
                        resourceIsCurrent = true;
                    }
                }
                else if (approval.ResourceType == "installation")
                {
                    var installation = await db.Installations.SingleOrDefaultAsync(item => item.Id == approval.ResourceId, ct);
                    if (installation is not null &&
                        installation.RowVersion.AsSpan().SequenceEqual(approval.ExpectedResourceRowVersion) &&
                        VendorBusinessMutationRules.IsOperationalStatusTransitionAllowed(installation.Status, approval.TargetStatus))
                    {
                        db.Entry(installation).Property(item => item.RowVersion).OriginalValue = approval.ExpectedResourceRowVersion;
                        installation.Status = approval.TargetStatus;
                        resourceIsCurrent = true;
                    }
                }

                if (!resourceIsCurrent)
                {
                    approval.Status = "Stale";
                    approval.ReviewedByUserId = actor.Id;
                    approval.ReviewedAtUtc = now;
                    approval.ReviewComment = comment;
                    db.Entry(approval).Property(item => item.RowVersion).OriginalValue = expectedApprovalVersion;
                    try
                    {
                        await db.SaveChangesAsync(ct);
                    }
                    catch (DbUpdateConcurrencyException)
                    {
                        return Results.Conflict(new { error = "stale_approval_version" });
                    }
                    await audit.AppendAsync(new VendorAuditWriteRequest(
                        actor.Id, "vendor.approval.stale", nameof(VendorApprovalRequest),
                        approval.Id.ToString("D"), CorrelationId()), ct);
                    await tx.CommitAsync(ct);
                    return Results.Conflict(new { error = "approval_resource_stale" });
                }
            }

            approval.Status = request.Decision;
            approval.ReviewedByUserId = actor.Id;
            approval.ReviewedAtUtc = now;
            approval.ReviewComment = comment;
            db.Entry(approval).Property(item => item.RowVersion).OriginalValue = expectedApprovalVersion;
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict(new { error = "stale_approval_or_resource_version" });
            }

            await audit.AppendAsync(new VendorAuditWriteRequest(
                actor.Id,
                request.Decision == "Approved" ? "vendor.approval.approved" : "vendor.approval.rejected",
                nameof(VendorApprovalRequest), approval.Id.ToString("D"), CorrelationId()), ct);
            if (request.Decision == "Approved")
            {
                await audit.AppendAsync(new VendorAuditWriteRequest(
                    actor.Id,
                    approval.ResourceType == "customer"
                        ? "vendor.customer.status-changed"
                        : "vendor.installation.status-changed",
                    approval.ResourceType == "customer" ? nameof(VendorCustomer) : nameof(VendorInstallation),
                    approval.ResourceId.ToString("D"), CorrelationId()), ct);
            }
            await tx.CommitAsync(ct);
            return Results.Ok(ToResponse(approval));
        }).RequireAuthorization();

        var licenses = endpoints.MapGroup("/api/vendor/licenses");
        licenses.MapPost("/{id:guid}/approval-request", async (
            Guid id, CreateVendorLicenseApprovalRequest request, HttpContext context,
            IAntiforgery antiforgery, IAuthorizationService authorization, VendorDbContext db,
            UserManager<VendorAdminUser> users, IVendorAuditWriter audit, TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            if (request.Action is not ("issue" or "revoke") ||
                !VendorBusinessMutationRules.TryDecodeRowVersion(request.RowVersion, out var expectedResourceVersion))
                return Results.BadRequest(new { error = "invalid_license_approval_request" });

            var access = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("license", id),
                VendorResourceCatalog.PolicyFor("license", VendorPermissionCatalog.LicensesIssue));
            if (!access.Succeeded) return Results.Forbid();

            var license = await db.Licenses.AsNoTracking()
                .Where(item => item.Id == id)
                .Select(item => new { item.Id, item.Status, item.RowVersion, item.InstallationId })
                .SingleOrDefaultAsync(ct);
            if (license is null) return Results.NotFound();
            if (!license.RowVersion.AsSpan().SequenceEqual(expectedResourceVersion))
                return Results.Conflict(new { error = "stale_row_version" });

            var targetStatus = request.Action == "issue" ? "Issued" : "Revoked";
            var sourceStatusIsAllowed = request.Action == "issue"
                ? license.Status == "Draft"
                : license.Status == "Issued";
            if (!sourceStatusIsAllowed)
                return Results.Conflict(new { error = "invalid_license_transition" });

            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // A subsystem change may have re-signed the license since it was read; its approval could never be decided.
            await VendorRowLocks.LicenseAsync(db, id, ct);
            if (!await db.Licenses.AnyAsync(item => item.Id == id && item.RowVersion == expectedResourceVersion, ct))
                return Results.Conflict(new { error = "stale_row_version" });
            if (request.SetupId is { } setupId &&
                !await VendorRowLocks.SetupStillSelectsAsync(db, setupId, id, license.InstallationId, ct))
                return Results.Conflict(new { error = "setup_selection_changed" });
            var approval = new VendorApprovalRequest
            {
                Id = Guid.NewGuid(),
                ResourceType = "license",
                ResourceId = id,
                TargetStatus = targetStatus,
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
                VendorUniqueConflictLog.Log(context, "Faranou.Vendor.Host.Authorization.VendorApprovalEndpoints", exception);
                return Results.Conflict(new { error = "approval_already_pending" });
            }

            await audit.AppendAsync(new VendorAuditWriteRequest(
                actor.Id, "vendor.license.approval-requested", nameof(VendorLicense),
                id.ToString("D"), CorrelationId()), ct);
            await tx.CommitAsync(ct);

            return Results.Accepted($"/api/vendor/approvals/{approval.Id:D}", ToResponse(approval));
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesIssue));

        return endpoints;
    }

    /// <summary>
    /// Customer display name per approval resource, so a reviewer can tell whose request it is. A name is
    /// returned only when the caller may read that customer.
    /// </summary>
    private static async Task<Dictionary<Guid, string>> ResolveCustomerNamesAsync(
        VendorDbContext db, IAuthorizationService authorization, System.Security.Claims.ClaimsPrincipal user,
        IReadOnlyCollection<(string Type, Guid Id)> resources, CancellationToken ct)
    {
        // Distinct: one resource can have several approvals in its history on the same page.
        Guid[] IdsOf(string type) => resources.Where(item => item.Type == type).Select(item => item.Id).Distinct().ToArray();
        var customers = IdsOf("customer");
        var installations = IdsOf("installation");
        var licenses = IdsOf("license");
        var payments = IdsOf("salesOrderPayment");
        var amendments = IdsOf("licenseAmendment");
        var provisioning = IdsOf("provisioning");

        var owners = customers.ToDictionary(id => id, id => id);
        void Add(IEnumerable<KeyValuePair<Guid, Guid>> pairs)
        {
            foreach (var pair in pairs) owners[pair.Key] = pair.Value;
        }
        Add(await db.Installations.AsNoTracking().Where(item => installations.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, item => item.CustomerId, ct));
        Add(await db.Licenses.AsNoTracking().Where(item => licenses.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, item => item.CustomerId, ct));
        Add(await db.PaymentRecords.AsNoTracking().Where(item => payments.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, item => item.Order.CustomerId, ct));
        Add(await db.LicenseAmendmentRequests.AsNoTracking().Where(item => amendments.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, item => item.CustomerId, ct));
        Add(await db.ProvisioningRequests.AsNoTracking().Where(item => provisioning.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, item => item.CustomerId, ct));

        var allowed = new List<Guid>();
        foreach (var customerId in owners.Values.Distinct())
        {
            var access = await authorization.AuthorizeAsync(user,
                new VendorResourceDescriptor("customer", customerId),
                VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersRead));
            if (access.Succeeded) allowed.Add(customerId);
        }
        var names = await db.Customers.AsNoTracking().Where(item => allowed.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, item => item.DisplayName, ct);
        return owners.Where(pair => names.ContainsKey(pair.Value))
            .ToDictionary(pair => pair.Key, pair => names[pair.Value]);
    }

    private static string PermissionFor(string resourceType) => resourceType switch
    {
        "customer" => VendorPermissionCatalog.CustomersManage,
        "installation" => VendorPermissionCatalog.InstallationsManage,
        "license" => VendorPermissionCatalog.LicensesIssue,
        "provisioning" => VendorPermissionCatalog.CustomersManage,
        "salesOrderPayment" => VendorPermissionCatalog.PaymentsVerify,
        "licenseAmendment" => VendorPermissionCatalog.LicensesIssue,
        _ => throw new ArgumentOutOfRangeException(nameof(resourceType))
    };

    private static string CorrelationId() =>
        Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");

    private static bool IsUniqueConstraintViolation(DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: 2601 or 2627 };

    private static VendorApprovalResponse ToResponse(VendorApprovalRequest item) =>
        new(item.Id, item.ResourceType, item.ResourceId, item.TargetStatus,
            item.RequestedByUserId, item.RequestedAtUtc, item.Status,
            item.ReviewedByUserId, item.ReviewedAtUtc, item.ReviewComment,
            Convert.ToBase64String(item.RowVersion));
}

public sealed record CreateVendorApprovalRequest(
    string? ResourceType, Guid ResourceId, string? TargetStatus, string? RowVersion);

public sealed record DecideVendorApprovalRequest(
    string? Decision, string? RowVersion, string? Comment, Guid? SetupId = null);

public sealed record CreateVendorLicenseApprovalRequest(string? Action, string? RowVersion, Guid? SetupId = null);
/// <summary>
/// Answer of the pending-approval lookup. `Id` and `RowVersion` exist only on the `Pending` answer and
/// are omitted from the payload otherwise (never `00000000-…` and never an empty string), so a client
/// cannot mistake "somebody else is waiting" or "nothing is pending" for a decidable approval.
/// </summary>
public sealed record PendingVendorApprovalResponse(
    string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? Id = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RowVersion = null)
{
    /// <summary>The caller's own pending approval; the only answer that carries the decision inputs.</summary>
    public static PendingVendorApprovalResponse Pending(Guid id, string rowVersion) =>
        new("Pending", id, rowVersion);

    /// <summary>Another operator holds the pending approval of this resource. No identity is disclosed.</summary>
    public static PendingVendorApprovalResponse PendingElsewhere() => new("PendingElsewhere");

    /// <summary>Nothing is pending for this resource: a new request may be created.</summary>
    public static PendingVendorApprovalResponse None() => new("None");
}

public sealed record VendorApprovalResponse(
    Guid Id, string ResourceType, Guid ResourceId, string TargetStatus,
    Guid RequestedByUserId, DateTimeOffset RequestedAtUtc, string Status,
    Guid? ReviewedByUserId, DateTimeOffset? ReviewedAtUtc, string? ReviewComment,
    string RowVersion, int? RequestedMaxCompanies = null,
    DateTimeOffset? RequestedSupportUntilUtc = null, DateTimeOffset? RequestedUpdatesUntilUtc = null,
    int? BaseSequence = null, string? Reason = null, string? RequestedEntitlementsJson = null,
    string? CustomerName = null);
