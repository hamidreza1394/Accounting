using System.Diagnostics;
using System.Text;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Phase 1 Vendor-side operational command issuance, listing, detail/history, offline export,
/// delivery marking, and superseding endpoints (D-131 / D-134).
/// Never allows manually marking a command <c>Applied</c> or <c>Acknowledged</c>; those outcomes
/// require a Phase 2 cryptographically verified Customer acknowledgement.
/// </summary>
public static class VendorOperationalCommandEndpoints
{
    public static IEndpointRouteBuilder MapVendorOperationalCommandEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/vendor/operational-commands");

        group.MapGet("/summary", async (
            HttpContext context,
            VendorDbContext db,
            IOperationalCommandSigningProvider signingProvider,
            OperationalCommandSigningTrustStore trustStore,
            TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var nowUtc = timeProvider.GetUtcNow().ToUniversalTime();

            var grouped = await db.OperationalCommands.AsNoTracking()
                .GroupBy(item => new
                {
                    item.Action,
                    EffectiveStatus =
                        (item.Status == VendorOperationalCommandStatuses.Issued ||
                         item.Status == VendorOperationalCommandStatuses.Delivered) &&
                        item.ExpiresAtUtc <= nowUtc
                            ? VendorOperationalCommandStatuses.Expired
                            : item.Status
                })
                .Select(g => new { g.Key.Action, g.Key.EffectiveStatus, Count = g.Count() })
                .ToListAsync(ct);

            var total = grouped.Sum(x => x.Count);
            var issued = grouped.Where(x => x.EffectiveStatus == VendorOperationalCommandStatuses.Issued).Sum(x => x.Count);
            var delivered = grouped.Where(x => x.EffectiveStatus == VendorOperationalCommandStatuses.Delivered).Sum(x => x.Count);
            var expired = grouped.Where(x => x.EffectiveStatus == VendorOperationalCommandStatuses.Expired).Sum(x => x.Count);
            var superseded = grouped.Where(x => x.EffectiveStatus == VendorOperationalCommandStatuses.Superseded).Sum(x => x.Count);
            var lockCount = grouped.Where(x => x.Action == "lock").Sum(x => x.Count);
            var unlockCount = grouped.Where(x => x.Action == "unlock").Sum(x => x.Count);
            var signerConfigured = signingProvider is not UnavailableOperationalCommandSigningProvider;
            var trustedKeyCount = trustStore.ActiveTrustedKeyCount;

            return Results.Ok(new OperationalCommandSummaryResponse(
                GeneratedAtUtc: nowUtc,
                TotalCount: total,
                IssuedCount: issued,
                DeliveredCount: delivered,
                ExpiredCount: expired,
                SupersededCount: superseded,
                LockCount: lockCount,
                UnlockCount: unlockCount,
                SignerConfigured: signerConfigured,
                TrustedKeyCount: trustedKeyCount,
                ReadyToIssue: signerConfigured && trustedKeyCount > 0));
        })
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.OperationalCommandsRead));

        group.MapGet("/", async (
            int? page,
            int? pageSize,
            string? search,
            string? status,
            string? action,
            Guid? customerId,
            Guid? installationId,
            DateTimeOffset? fromUtc,
            DateTimeOffset? toUtc,
            HttpContext context,
            VendorDbContext db,
            TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var pagination = VendorPageRequest.Normalize(page, pageSize);
            var nowUtc = timeProvider.GetUtcNow().ToUniversalTime();

            var query =
                from command in db.OperationalCommands.AsNoTracking()
                join customer in db.Customers.AsNoTracking() on command.CustomerId equals customer.Id
                join installation in db.Installations.AsNoTracking() on command.InstallationId equals installation.Id
                select new
                {
                    Command = command,
                    CustomerDisplayName = customer.DisplayName,
                    CustomerLegalName = customer.LegalName,
                    InstallationName = installation.Name
                };

            if (customerId.HasValue)
                query = query.Where(row => row.Command.CustomerId == customerId.Value);

            if (installationId.HasValue)
                query = query.Where(row => row.Command.InstallationId == installationId.Value);

            var cleanAction = action?.Trim();
            if (!string.IsNullOrWhiteSpace(cleanAction))
            {
                if (!VendorOperationalCommandRules.IsValidAction(cleanAction))
                    return Results.BadRequest(new { error = "invalid_action_filter" });
                query = query.Where(row => row.Command.Action == cleanAction);
            }

            var cleanStatus = status?.Trim();
            if (!string.IsNullOrWhiteSpace(cleanStatus))
            {
                query = cleanStatus switch
                {
                    VendorOperationalCommandStatuses.Issued => query.Where(row =>
                        row.Command.Status == VendorOperationalCommandStatuses.Issued &&
                        row.Command.ExpiresAtUtc > nowUtc),
                    VendorOperationalCommandStatuses.Delivered => query.Where(row =>
                        row.Command.Status == VendorOperationalCommandStatuses.Delivered &&
                        row.Command.ExpiresAtUtc > nowUtc),
                    VendorOperationalCommandStatuses.Expired => query.Where(row =>
                        row.Command.Status == VendorOperationalCommandStatuses.Expired ||
                        ((row.Command.Status == VendorOperationalCommandStatuses.Issued ||
                          row.Command.Status == VendorOperationalCommandStatuses.Delivered) &&
                         row.Command.ExpiresAtUtc <= nowUtc)),
                    VendorOperationalCommandStatuses.Superseded => query.Where(row =>
                        row.Command.Status == VendorOperationalCommandStatuses.Superseded),
                    _ => query.Where(_ => false)
                };
            }

            if (fromUtc.HasValue)
            {
                var startUtc = fromUtc.Value.ToUniversalTime();
                query = query.Where(row => row.Command.IssuedAtUtc >= startUtc);
            }

            if (toUtc.HasValue)
            {
                var endUtc = toUtc.Value.ToUniversalTime();
                query = query.Where(row => row.Command.IssuedAtUtc <= endUtc);
            }

            var cleanSearch = search?.Trim();
            if (!string.IsNullOrWhiteSpace(cleanSearch))
            {
                if (cleanSearch.Length > 128)
                    cleanSearch = cleanSearch[..128];

                query = query.Where(row =>
                    row.Command.CommandId.Contains(cleanSearch) ||
                    row.Command.CustomerReference.Contains(cleanSearch) ||
                    row.CustomerDisplayName.Contains(cleanSearch) ||
                    row.CustomerLegalName.Contains(cleanSearch) ||
                    row.Command.InstallationCode.Contains(cleanSearch) ||
                    row.InstallationName.Contains(cleanSearch) ||
                    (row.Command.CompanyReference != null && row.Command.CompanyReference.Contains(cleanSearch)) ||
                    row.Command.ReasonCode.Contains(cleanSearch) ||
                    (row.Command.ReferenceDocument != null && row.Command.ReferenceDocument.Contains(cleanSearch)));
            }

            var ordered = query
                .OrderByDescending(row => row.Command.IssuedAtUtc)
                .ThenByDescending(row => row.Command.Sequence)
                .ThenBy(row => row.Command.Id);

            var totalCount = await ordered.CountAsync(ct);
            var rows = await ordered.Skip(pagination.Skip).Take(pagination.PageSize).ToListAsync(ct);
            var items = rows.Select(row => OperationalCommandListItemResponse.From(
                row.Command,
                row.CustomerDisplayName,
                row.InstallationName,
                nowUtc)).ToArray();

            return Results.Ok(new VendorPageResponse<OperationalCommandListItemResponse>(
                items, pagination.Page, pagination.PageSize, totalCount));
        })
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.OperationalCommandsRead));

        group.MapGet("/targets", async (
            Guid? customerId,
            Guid? installationId,
            HttpContext context,
            VendorDbContext db,
            VendorOperationalCommandIssuanceService service,
            IOperationalCommandSigningProvider signingProvider,
            OperationalCommandSigningTrustStore trustStore,
            TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var nowUtc = timeProvider.GetUtcNow().ToUniversalTime();

            var customers = await db.Customers.AsNoTracking()
                .Where(item => item.Status == "Active" || item.Status == "Suspended")
                .OrderBy(item => item.CustomerNumber)
                .ThenBy(item => item.Id)
                .Select(item => new OperationalCommandCustomerOption(
                    item.Id,
                    item.CustomerNumber,
                    item.DisplayName,
                    item.LegalName,
                    item.Status))
                .ToListAsync(ct);

            List<OperationalCommandInstallationOption> installations = [];
            if (customerId.HasValue && customerId.Value != Guid.Empty)
            {
                installations = await db.Installations.AsNoTracking()
                    .Where(item =>
                        item.CustomerId == customerId.Value &&
                        (item.Status == "Active" || item.Status == "Suspended"))
                    .OrderBy(item => item.InstallationCode)
                    .ThenBy(item => item.Id)
                    .Select(item => new OperationalCommandInstallationOption(
                        item.Id,
                        item.CustomerId,
                        item.InstallationCode,
                        item.Name,
                        item.Environment,
                        item.Status))
                    .ToListAsync(ct);
            }

            List<OperationalCommandLicenseOption> licenses = [];
            IReadOnlyList<BoundInstallationCompanyOption> companies = [];
            List<OperationalCommandOpenWarning> openCommands = [];

            if (customerId.HasValue && customerId.Value != Guid.Empty &&
                installationId.HasValue && installationId.Value != Guid.Empty)
            {
                var ownsInstallation = installations.Any(item => item.Id == installationId.Value);
                if (ownsInstallation)
                {
                    licenses = await db.Licenses.AsNoTracking()
                        .Where(item =>
                            item.CustomerId == customerId.Value &&
                            item.InstallationId == installationId.Value &&
                            item.Status == "Issued" &&
                            item.LastIssuedSequence >= 1)
                        .OrderByDescending(item => item.LastIssuedSequence)
                        .ThenBy(item => item.LicenseNumber)
                        .Select(item => new OperationalCommandLicenseOption(
                            item.Id,
                            item.LicenseNumber,
                            item.ProductCode,
                            item.LastIssuedSequence,
                            item.Status))
                        .ToListAsync(ct);

                    companies = await service.ResolveBoundCompaniesAsync(
                        customerId.Value, installationId.Value, ct);

                    openCommands = await db.OperationalCommands.AsNoTracking()
                        .Where(item =>
                            item.InstallationId == installationId.Value &&
                            (item.Status == VendorOperationalCommandStatuses.Issued ||
                             item.Status == VendorOperationalCommandStatuses.Delivered) &&
                            item.ExpiresAtUtc > nowUtc)
                        .OrderByDescending(item => item.Sequence)
                        .Select(item => new OperationalCommandOpenWarning(
                            item.Id,
                            item.CommandId,
                            item.Sequence,
                            item.Action,
                            item.Status,
                            item.CompanyReference,
                            item.ExpiresAtUtc))
                        .ToListAsync(ct);
                }
            }

            var signerConfigured = signingProvider is not UnavailableOperationalCommandSigningProvider;
            var trustedKeyCount = trustStore.ActiveTrustedKeyCount;

            return Results.Ok(new OperationalCommandTargetsResponse(
                Customers: customers,
                Installations: installations,
                Licenses: licenses,
                Companies: companies,
                OpenCommands: openCommands,
                StandardReasonCodes: VendorOperationalCommandRules.StandardReasonCodes,
                DefaultLifetimeHours: VendorOperationalCommandRules.DefaultLifetimeHours,
                MaxLifetimeHours: VendorOperationalCommandRules.MaxLifetimeHours,
                SignerConfigured: signerConfigured,
                TrustedKeyCount: trustedKeyCount,
                ReadyToIssue: signerConfigured && trustedKeyCount > 0));
        })
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.OperationalCommandsIssue));

        group.MapGet("/{id:guid}", async (
            Guid id,
            HttpContext context,
            IAuthorizationService authorization,
            VendorDbContext db,
            TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var access = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("operationalCommand", id),
                VendorResourceCatalog.PolicyFor("operationalCommand", VendorPermissionCatalog.OperationalCommandsRead));
            if (!access.Succeeded) return Results.Forbid();

            var row = await (
                from command in db.OperationalCommands.AsNoTracking()
                join customer in db.Customers.AsNoTracking() on command.CustomerId equals customer.Id
                join installation in db.Installations.AsNoTracking() on command.InstallationId equals installation.Id
                where command.Id == id
                select new
                {
                    Command = command,
                    CustomerDisplayName = customer.DisplayName,
                    CustomerLegalName = customer.LegalName,
                    InstallationName = installation.Name
                }).SingleOrDefaultAsync(ct);

            if (row is null) return Results.NotFound();

            var history = await db.OperationalCommandHistories.AsNoTracking()
                .Where(item => item.OperationalCommandId == id)
                .OrderBy(item => item.OccurredAtUtc)
                .ThenBy(item => item.Id)
                .Select(item => new OperationalCommandHistoryItemResponse(
                    item.Id,
                    item.EventType,
                    item.FromStatus,
                    item.ToStatus,
                    item.ActorUserId,
                    item.ActorUserName,
                    item.Note,
                    item.CorrelationId,
                    item.OccurredAtUtc))
                .ToListAsync(ct);

            var nowUtc = timeProvider.GetUtcNow().ToUniversalTime();
            return Results.Ok(OperationalCommandDetailResponse.From(
                row.Command,
                row.CustomerDisplayName,
                row.CustomerLegalName,
                row.InstallationName,
                history,
                nowUtc));
        })
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.OperationalCommandsRead));

        group.MapPost("/", async (
            CreateVendorOperationalCommandRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            IAuthorizationService authorization,
            UserManager<VendorAdminUser> users,
            VendorOperationalCommandIssuanceService service,
            VendorDbContext db,
            TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });

            if (request is null || request.CustomerId == Guid.Empty || request.InstallationId == Guid.Empty)
                return Results.BadRequest(new { error = "invalid_command_target" });

            var access = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("installation", request.InstallationId, request.CustomerId),
                VendorResourceCatalog.PolicyFor("installation", VendorPermissionCatalog.OperationalCommandsIssue));
            if (!access.Succeeded) return Results.Forbid();

            var actor = await users.GetUserAsync(context.User);
            if (actor is null || string.IsNullOrWhiteSpace(actor.UserName))
                return Results.Forbid();

            var correlationId = Activity.Current?.TraceId.ToString();
            var result = await service.IssueAsync(request, actor.Id, actor.UserName, correlationId, ct);
            if (!result.Succeeded || result.Command is null)
                return Results.Json(new { error = result.ErrorCode ?? "operational_command_issue_failed" }, statusCode: result.StatusCode);

            var command = result.Command;
            var meta = await (
                from customer in db.Customers.AsNoTracking()
                join installation in db.Installations.AsNoTracking() on customer.Id equals installation.CustomerId
                where customer.Id == command.CustomerId && installation.Id == command.InstallationId
                select new { customer.DisplayName, customer.LegalName, InstallationName = installation.Name }
            ).SingleAsync(ct);

            var history = await db.OperationalCommandHistories.AsNoTracking()
                .Where(item => item.OperationalCommandId == command.Id)
                .OrderBy(item => item.OccurredAtUtc)
                .ThenBy(item => item.Id)
                .Select(item => new OperationalCommandHistoryItemResponse(
                    item.Id,
                    item.EventType,
                    item.FromStatus,
                    item.ToStatus,
                    item.ActorUserId,
                    item.ActorUserName,
                    item.Note,
                    item.CorrelationId,
                    item.OccurredAtUtc))
                .ToListAsync(ct);

            var nowUtc = timeProvider.GetUtcNow().ToUniversalTime();
            return Results.Created(
                $"/api/vendor/operational-commands/{command.Id:D}",
                OperationalCommandDetailResponse.From(
                    command,
                    meta.DisplayName,
                    meta.LegalName,
                    meta.InstallationName,
                    history,
                    nowUtc));
        })
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.OperationalCommandsIssue));

        group.MapPost("/{id:guid}/export", async (
            Guid id,
            HttpContext context,
            IAntiforgery antiforgery,
            IAuthorizationService authorization,
            UserManager<VendorAdminUser> users,
            VendorOperationalCommandIssuanceService service,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });

            var access = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("operationalCommand", id),
                VendorResourceCatalog.PolicyFor("operationalCommand", VendorPermissionCatalog.OperationalCommandsRead));
            if (!access.Succeeded) return Results.Forbid();

            var actor = await users.GetUserAsync(context.User);
            if (actor is null || string.IsNullOrWhiteSpace(actor.UserName))
                return Results.Forbid();

            var correlationId = Activity.Current?.TraceId.ToString();
            var result = await service.ExportEnvelopeAsync(id, actor.Id, actor.UserName, correlationId, ct);
            if (!result.Succeeded || result.EnvelopeJson is null || result.FileName is null)
                return Results.Json(new { error = result.ErrorCode ?? "operational_command_export_failed" }, statusCode: result.StatusCode);

            if (!string.IsNullOrWhiteSpace(result.PayloadSha256))
                context.Response.Headers["X-Faranou-Payload-Sha256"] = result.PayloadSha256;

            var bytes = Encoding.UTF8.GetBytes(result.EnvelopeJson);
            return Results.File(bytes, "application/json; charset=utf-8", result.FileName);
        })
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.OperationalCommandsRead));

        group.MapPost("/{id:guid}/deliver", async (
            Guid id,
            MarkOperationalCommandDeliveredRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            IAuthorizationService authorization,
            UserManager<VendorAdminUser> users,
            VendorOperationalCommandIssuanceService service,
            TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });

            var access = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("operationalCommand", id),
                VendorResourceCatalog.PolicyFor("operationalCommand", VendorPermissionCatalog.OperationalCommandsIssue));
            if (!access.Succeeded) return Results.Forbid();

            var actor = await users.GetUserAsync(context.User);
            if (actor is null || string.IsNullOrWhiteSpace(actor.UserName))
                return Results.Forbid();

            var correlationId = Activity.Current?.TraceId.ToString();
            var result = await service.MarkDeliveredAsync(id, request, actor.Id, actor.UserName, correlationId, ct);
            if (!result.Succeeded || result.Command is null)
                return Results.Json(new { error = result.ErrorCode ?? "operational_command_deliver_failed" }, statusCode: result.StatusCode);

            var nowUtc = timeProvider.GetUtcNow().ToUniversalTime();
            return Results.Ok(OperationalCommandTransitionResponse.From(result.Command, nowUtc));
        })
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.OperationalCommandsIssue));

        group.MapPost("/{id:guid}/supersede", async (
            Guid id,
            SupersedeOperationalCommandRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            IAuthorizationService authorization,
            UserManager<VendorAdminUser> users,
            VendorOperationalCommandIssuanceService service,
            TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });

            var access = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("operationalCommand", id),
                VendorResourceCatalog.PolicyFor("operationalCommand", VendorPermissionCatalog.OperationalCommandsIssue));
            if (!access.Succeeded) return Results.Forbid();

            var actor = await users.GetUserAsync(context.User);
            if (actor is null || string.IsNullOrWhiteSpace(actor.UserName))
                return Results.Forbid();

            var correlationId = Activity.Current?.TraceId.ToString();
            var result = await service.SupersedeAsync(id, request, actor.Id, actor.UserName, correlationId, ct);
            if (!result.Succeeded || result.Command is null)
                return Results.Json(new { error = result.ErrorCode ?? "operational_command_supersede_failed" }, statusCode: result.StatusCode);

            var nowUtc = timeProvider.GetUtcNow().ToUniversalTime();
            return Results.Ok(OperationalCommandTransitionResponse.From(result.Command, nowUtc));
        })
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.OperationalCommandsIssue));

        return endpoints;
    }
}

public sealed record OperationalCommandSummaryResponse(
    DateTimeOffset GeneratedAtUtc,
    int TotalCount,
    int IssuedCount,
    int DeliveredCount,
    int ExpiredCount,
    int SupersededCount,
    int LockCount,
    int UnlockCount,
    bool SignerConfigured,
    int TrustedKeyCount,
    bool ReadyToIssue);

public sealed record OperationalCommandListItemResponse(
    Guid Id,
    string CommandId,
    Guid CustomerId,
    string CustomerReference,
    string CustomerDisplayName,
    Guid InstallationId,
    string InstallationCode,
    string InstallationName,
    string? CompanyReference,
    Guid? LicenseId,
    int? LicenseSequence,
    int Sequence,
    string Action,
    string PersistedStatus,
    string EffectiveStatus,
    bool IsExpired,
    bool IsSuperseded,
    string ReasonCode,
    string? ReferenceDocument,
    string KeyId,
    string IssuedByUserName,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? LastExportedAtUtc,
    int ExportCount,
    DateTimeOffset? DeliveredAtUtc,
    DateTimeOffset? SupersededAtUtc,
    bool CanExport,
    bool CanMarkDelivered,
    bool CanSupersede,
    string RowVersion)
{
    public static OperationalCommandListItemResponse From(
        VendorOperationalCommand item,
        string customerDisplayName,
        string installationName,
        DateTimeOffset nowUtc)
    {
        var effectiveStatus = VendorOperationalCommandRules.ComputeEffectiveStatus(item.Status, item.ExpiresAtUtc, nowUtc);
        return new(
            Id: item.Id,
            CommandId: item.CommandId,
            CustomerId: item.CustomerId,
            CustomerReference: item.CustomerReference,
            CustomerDisplayName: customerDisplayName,
            InstallationId: item.InstallationId,
            InstallationCode: item.InstallationCode,
            InstallationName: installationName,
            CompanyReference: item.CompanyReference,
            LicenseId: item.LicenseId,
            LicenseSequence: item.LicenseSequence,
            Sequence: item.Sequence,
            Action: item.Action,
            PersistedStatus: item.Status,
            EffectiveStatus: effectiveStatus,
            IsExpired: string.Equals(effectiveStatus, VendorOperationalCommandStatuses.Expired, StringComparison.Ordinal),
            IsSuperseded: string.Equals(effectiveStatus, VendorOperationalCommandStatuses.Superseded, StringComparison.Ordinal),
            ReasonCode: item.ReasonCode,
            ReferenceDocument: item.ReferenceDocument,
            KeyId: item.KeyId,
            IssuedByUserName: item.IssuedByUserName,
            IssuedAtUtc: item.IssuedAtUtc,
            ExpiresAtUtc: item.ExpiresAtUtc,
            LastExportedAtUtc: item.LastExportedAtUtc,
            ExportCount: item.ExportCount,
            DeliveredAtUtc: item.DeliveredAtUtc,
            SupersededAtUtc: item.SupersededAtUtc,
            CanExport: VendorOperationalCommandRules.CanExport(effectiveStatus),
            CanMarkDelivered: VendorOperationalCommandRules.CanMarkDelivered(effectiveStatus),
            CanSupersede: VendorOperationalCommandRules.CanSupersede(effectiveStatus),
            RowVersion: Convert.ToBase64String(item.RowVersion));
    }
}

public sealed record OperationalCommandDetailResponse(
    Guid Id,
    string CommandId,
    Guid CustomerId,
    string CustomerReference,
    string CustomerDisplayName,
    string CustomerLegalName,
    Guid InstallationId,
    string InstallationCode,
    string InstallationName,
    string? CompanyReference,
    Guid? LicenseId,
    int? LicenseSequence,
    int Sequence,
    string Action,
    string PersistedStatus,
    string EffectiveStatus,
    bool IsExpired,
    bool IsSuperseded,
    string ReasonCode,
    string? ReasonNote,
    string? ReferenceDocument,
    string PayloadSha256,
    string KeyId,
    string Algorithm,
    Guid IssuedByUserId,
    string IssuedByUserName,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? LastExportedAtUtc,
    int ExportCount,
    DateTimeOffset? DeliveredAtUtc,
    DateTimeOffset? SupersededAtUtc,
    Guid? SupersededByCommandId,
    bool CanExport,
    bool CanMarkDelivered,
    bool CanSupersede,
    string RowVersion,
    IReadOnlyList<OperationalCommandHistoryItemResponse> History)
{
    public static OperationalCommandDetailResponse From(
        VendorOperationalCommand item,
        string customerDisplayName,
        string customerLegalName,
        string installationName,
        IReadOnlyList<OperationalCommandHistoryItemResponse> history,
        DateTimeOffset nowUtc)
    {
        var effectiveStatus = VendorOperationalCommandRules.ComputeEffectiveStatus(item.Status, item.ExpiresAtUtc, nowUtc);
        return new(
            Id: item.Id,
            CommandId: item.CommandId,
            CustomerId: item.CustomerId,
            CustomerReference: item.CustomerReference,
            CustomerDisplayName: customerDisplayName,
            CustomerLegalName: customerLegalName,
            InstallationId: item.InstallationId,
            InstallationCode: item.InstallationCode,
            InstallationName: installationName,
            CompanyReference: item.CompanyReference,
            LicenseId: item.LicenseId,
            LicenseSequence: item.LicenseSequence,
            Sequence: item.Sequence,
            Action: item.Action,
            PersistedStatus: item.Status,
            EffectiveStatus: effectiveStatus,
            IsExpired: string.Equals(effectiveStatus, VendorOperationalCommandStatuses.Expired, StringComparison.Ordinal),
            IsSuperseded: string.Equals(effectiveStatus, VendorOperationalCommandStatuses.Superseded, StringComparison.Ordinal),
            ReasonCode: item.ReasonCode,
            ReasonNote: item.ReasonNote,
            ReferenceDocument: item.ReferenceDocument,
            PayloadSha256: item.PayloadSha256,
            KeyId: item.KeyId,
            Algorithm: item.Algorithm,
            IssuedByUserId: item.IssuedByUserId,
            IssuedByUserName: item.IssuedByUserName,
            IssuedAtUtc: item.IssuedAtUtc,
            ExpiresAtUtc: item.ExpiresAtUtc,
            LastExportedAtUtc: item.LastExportedAtUtc,
            ExportCount: item.ExportCount,
            DeliveredAtUtc: item.DeliveredAtUtc,
            SupersededAtUtc: item.SupersededAtUtc,
            SupersededByCommandId: item.SupersededByCommandId,
            CanExport: VendorOperationalCommandRules.CanExport(effectiveStatus),
            CanMarkDelivered: VendorOperationalCommandRules.CanMarkDelivered(effectiveStatus),
            CanSupersede: VendorOperationalCommandRules.CanSupersede(effectiveStatus),
            RowVersion: Convert.ToBase64String(item.RowVersion),
            History: history);
    }
}

public sealed record OperationalCommandHistoryItemResponse(
    Guid Id,
    string EventType,
    string? FromStatus,
    string ToStatus,
    Guid? ActorUserId,
    string? ActorUserName,
    string? Note,
    string? CorrelationId,
    DateTimeOffset OccurredAtUtc);

public sealed record OperationalCommandTransitionResponse(
    Guid Id,
    string CommandId,
    string PersistedStatus,
    string EffectiveStatus,
    DateTimeOffset? DeliveredAtUtc,
    DateTimeOffset? SupersededAtUtc,
    bool CanExport,
    bool CanMarkDelivered,
    bool CanSupersede,
    string RowVersion)
{
    public static OperationalCommandTransitionResponse From(VendorOperationalCommand item, DateTimeOffset nowUtc)
    {
        var effectiveStatus = VendorOperationalCommandRules.ComputeEffectiveStatus(item.Status, item.ExpiresAtUtc, nowUtc);
        return new(
            item.Id,
            item.CommandId,
            item.Status,
            effectiveStatus,
            item.DeliveredAtUtc,
            item.SupersededAtUtc,
            VendorOperationalCommandRules.CanExport(effectiveStatus),
            VendorOperationalCommandRules.CanMarkDelivered(effectiveStatus),
            VendorOperationalCommandRules.CanSupersede(effectiveStatus),
            Convert.ToBase64String(item.RowVersion));
    }
}

public sealed record OperationalCommandTargetsResponse(
    IReadOnlyList<OperationalCommandCustomerOption> Customers,
    IReadOnlyList<OperationalCommandInstallationOption> Installations,
    IReadOnlyList<OperationalCommandLicenseOption> Licenses,
    IReadOnlyList<BoundInstallationCompanyOption> Companies,
    IReadOnlyList<OperationalCommandOpenWarning> OpenCommands,
    IReadOnlyList<string> StandardReasonCodes,
    int DefaultLifetimeHours,
    int MaxLifetimeHours,
    bool SignerConfigured,
    int TrustedKeyCount,
    bool ReadyToIssue);

public sealed record OperationalCommandCustomerOption(
    Guid Id,
    string CustomerNumber,
    string DisplayName,
    string LegalName,
    string Status);

public sealed record OperationalCommandInstallationOption(
    Guid Id,
    Guid CustomerId,
    string InstallationCode,
    string Name,
    string Environment,
    string Status);

public sealed record OperationalCommandLicenseOption(
    Guid Id,
    string LicenseNumber,
    string ProductCode,
    int LastIssuedSequence,
    string Status);

public sealed record OperationalCommandOpenWarning(
    Guid Id,
    string CommandId,
    int Sequence,
    string Action,
    string Status,
    string? CompanyReference,
    DateTimeOffset ExpiresAtUtc);
