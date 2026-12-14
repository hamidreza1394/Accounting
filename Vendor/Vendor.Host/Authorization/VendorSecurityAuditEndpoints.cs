using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using System.Text;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Server-side filtered/paginated Security Audit Dashboard, cryptographic hash-chain integrity
/// verification, and formula-safe UTF-8 CSV/Excel export on top of the canonical <see cref="VendorAuditEvent"/> store.
/// </summary>
public static class VendorSecurityAuditEndpoints
{
    private const int MaxExportRows = 5_000;

    public static IEndpointRouteBuilder MapVendorSecurityAuditEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints
            .MapGroup("/api/admin/audit")
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.AuditRead));

        group.MapGet("/events", async (
            int? page,
            int? pageSize,
            string? category,
            string? actionPrefix,
            Guid? actorUserId,
            string? subjectType,
            DateTimeOffset? fromUtc,
            DateTimeOffset? toUtc,
            string? search,
            HttpContext context,
            VendorDbContext db,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var safePage = Math.Max(1, page ?? 1);
            var safePageSize = Math.Clamp(pageSize ?? 25, 1, 100);

            var query = BuildFilteredQuery(
                db.AuditEvents.AsNoTracking(),
                category,
                actionPrefix,
                actorUserId,
                subjectType,
                fromUtc,
                toUtc,
                search);

            var totalCount = await query.CountAsync(cancellationToken);
            var rawItems = await query
                .OrderByDescending(item => item.OccurredAtUtc)
                .ThenByDescending(item => item.Id)
                .Skip((safePage - 1) * safePageSize)
                .Take(safePageSize)
                .ToListAsync(cancellationToken);

            var actorIds = rawItems
                .Where(item => item.ActorUserId.HasValue)
                .Select(item => item.ActorUserId!.Value)
                .Distinct()
                .ToArray();

            var actorNames = actorIds.Length == 0
                ? new Dictionary<Guid, string>()
                : await db.Users
                    .AsNoTracking()
                    .Where(user => actorIds.Contains(user.Id))
                    .ToDictionaryAsync(
                        user => user.Id,
                        user => user.UserName ?? user.Id.ToString("D"),
                        cancellationToken);

            var items = rawItems.Select(item => new
            {
                id = item.Id,
                occurredAtUtc = item.OccurredAtUtc,
                actorUserId = item.ActorUserId,
                actorUserName = item.ActorUserId.HasValue && actorNames.TryGetValue(item.ActorUserId.Value, out var name)
                    ? name
                    : item.ActorUserId.HasValue ? item.ActorUserId.Value.ToString("D") : "سیستم / ناشناس",
                actionCode = item.ActionCode,
                category = ClassifyCategory(item.ActionCode),
                subjectType = item.SubjectType,
                subjectId = item.SubjectId,
                correlationId = item.CorrelationId,
                previousHashPrefix = item.PreviousHash.Length >= 16 ? item.PreviousHash[..16] : item.PreviousHash,
                eventHashPrefix = item.EventHash.Length >= 16 ? item.EventHash[..16] : item.EventHash
            }).ToList();

            return Results.Ok(new
            {
                page = safePage,
                pageSize = safePageSize,
                totalCount,
                items
            });
        });

        group.MapGet("/integrity", async (
            HttpContext context,
            VendorDbContext db,
            VendorAuditCheckpointHealthState checkpointHealth,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var result = await VendorAuditChainVerifier.VerifyAsync(db, cancellationToken);
            var healthSnapshot = checkpointHealth.Snapshot();
            var checkpointSinkConfigured = context.RequestServices.GetService<IProductionVendorAuditCheckpointStore>() is not null;

            return Results.Ok(new
            {
                verifiedAtUtc = timeProvider.GetUtcNow().ToUniversalTime(),
                isValid = result.IsValid,
                eventCount = result.EventCount,
                headHashPrefix = result.HeadHash is { Length: >= 16 } ? result.HeadHash[..16] : result.HeadHash,
                failureCode = result.FailureCode,
                checkpointSinkConfigured,
                lastCheckpointVerifiedAtUtc = healthSnapshot.LastSuccessUtc,
                lastCheckpointFailureType = healthSnapshot.LastFailureType
            });
        });

        group.MapPost("/export", async (
            ExportAuditEventsRequest request,
            HttpContext context,
            IAntiforgery antiforgery,
            VendorDbContext db,
            IVendorAuditWriter auditWriter,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            }

            if (!Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId))
            {
                return Results.Unauthorized();
            }

            var correlationId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
            await auditWriter.AppendAsync(new VendorAuditWriteRequest(
                actorId,
                "vendor.audit.report.exported",
                "VendorAuditReport",
                "csv",
                correlationId), cancellationToken);

            var query = BuildFilteredQuery(
                db.AuditEvents.AsNoTracking(),
                request.Category,
                request.ActionPrefix,
                request.ActorUserId,
                request.SubjectType,
                request.FromUtc,
                request.ToUtc,
                request.Search);

            var rows = await query
                .OrderByDescending(item => item.OccurredAtUtc)
                .ThenByDescending(item => item.Id)
                .Take(MaxExportRows)
                .ToListAsync(cancellationToken);

            var actorIds = rows
                .Where(item => item.ActorUserId.HasValue)
                .Select(item => item.ActorUserId!.Value)
                .Distinct()
                .ToArray();

            var actorNames = actorIds.Length == 0
                ? new Dictionary<Guid, string>()
                : await db.Users
                    .AsNoTracking()
                    .Where(user => actorIds.Contains(user.Id))
                    .ToDictionaryAsync(
                        user => user.Id,
                        user => user.UserName ?? user.Id.ToString("D"),
                        cancellationToken);

            var csv = BuildFormulaSafeCsv(rows, actorNames);
            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray();
            var stamp = timeProvider.GetUtcNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

            return Results.File(
                bytes,
                contentType: "text/csv; charset=utf-8",
                fileDownloadName: $"vendor-security-audit-{stamp}.csv");
        }).RequireRateLimiting("vendor-auth");

        return endpoints;
    }

    public static string SanitizeCsvCell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var safe = value;
        if (safe[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            safe = "'" + safe;
        }

        if (safe.Contains('"', StringComparison.Ordinal) ||
            safe.Contains(',', StringComparison.Ordinal) ||
            safe.Contains('\n', StringComparison.Ordinal) ||
            safe.Contains('\r', StringComparison.Ordinal))
        {
            return $"\"{safe.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }

        return safe;
    }

    private static string BuildFormulaSafeCsv(
        IReadOnlyList<VendorAuditEvent> rows,
        IReadOnlyDictionary<Guid, string> actorNames)
    {
        var sb = new StringBuilder(rows.Count * 160 + 160);
        sb.AppendLine("OccurredAtUtc,Category,ActionCode,ActorUserName,ActorUserId,SubjectType,SubjectId,CorrelationId,EventHash");

        foreach (var row in rows)
        {
            var actorName = row.ActorUserId.HasValue && actorNames.TryGetValue(row.ActorUserId.Value, out var resolved)
                ? resolved
                : row.ActorUserId.HasValue ? row.ActorUserId.Value.ToString("D") : "System";

            sb.Append(SanitizeCsvCell(row.OccurredAtUtc.ToString("O", CultureInfo.InvariantCulture))).Append(',');
            sb.Append(SanitizeCsvCell(ClassifyCategory(row.ActionCode))).Append(',');
            sb.Append(SanitizeCsvCell(row.ActionCode)).Append(',');
            sb.Append(SanitizeCsvCell(actorName)).Append(',');
            sb.Append(SanitizeCsvCell(row.ActorUserId?.ToString("D"))).Append(',');
            sb.Append(SanitizeCsvCell(row.SubjectType)).Append(',');
            sb.Append(SanitizeCsvCell(row.SubjectId)).Append(',');
            sb.Append(SanitizeCsvCell(row.CorrelationId)).Append(',');
            sb.AppendLine(SanitizeCsvCell(row.EventHash));
        }

        return sb.ToString();
    }

    private static IQueryable<VendorAuditEvent> BuildFilteredQuery(
        IQueryable<VendorAuditEvent> query,
        string? category,
        string? actionPrefix,
        Guid? actorUserId,
        string? subjectType,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc,
        string? search)
    {
        if (!string.IsNullOrWhiteSpace(category))
        {
            var normalizedCategory = category.Trim().ToLowerInvariant();
            query = normalizedCategory switch
            {
                "authentication" => query.Where(item =>
                    item.ActionCode.StartsWith("vendor.auth.") ||
                    item.ActionCode.StartsWith("vendor.admin.") ||
                    item.ActionCode.StartsWith("vendor.role.") ||
                    item.ActionCode.StartsWith("admin.") ||
                    item.ActionCode.StartsWith("bootstrap.")),
                "smtp" => query.Where(item =>
                    item.ActionCode.StartsWith("vendor.smtp.") ||
                    item.ActionCode.StartsWith("smtp.")),
                "licensing" => query.Where(item =>
                    item.ActionCode.StartsWith("vendor.license.") ||
                    item.ActionCode.StartsWith("vendor.provisioning.") ||
                    item.ActionCode.StartsWith("vendor.revocation.") ||
                    item.ActionCode.StartsWith("license.") ||
                    item.ActionCode.StartsWith("provisioning.") ||
                    item.ActionCode.StartsWith("revocation.")),
                "approvals" => query.Where(item =>
                    item.ActionCode.StartsWith("vendor.approval.") ||
                    item.ActionCode.StartsWith("approval.")),
                "commercial" => query.Where(item =>
                    item.ActionCode.StartsWith("vendor.customer.") ||
                    item.ActionCode.StartsWith("vendor.contract.") ||
                    item.ActionCode.StartsWith("vendor.installation.") ||
                    item.ActionCode.StartsWith("vendor.sales.") ||
                    item.ActionCode.StartsWith("vendor.payment.") ||
                    item.ActionCode.StartsWith("customer.") ||
                    item.ActionCode.StartsWith("contract.") ||
                    item.ActionCode.StartsWith("installation.") ||
                    item.ActionCode.StartsWith("sales.") ||
                    item.ActionCode.StartsWith("payment.")),
                _ => query
            };
        }

        if (!string.IsNullOrWhiteSpace(actionPrefix))
        {
            var prefix = actionPrefix.Trim().ToLowerInvariant();
            if (prefix.Length <= 80)
            {
                query = query.Where(item => item.ActionCode.StartsWith(prefix));
            }
        }

        if (actorUserId.HasValue && actorUserId.Value != Guid.Empty)
        {
            query = query.Where(item => item.ActorUserId == actorUserId.Value);
        }

        if (!string.IsNullOrWhiteSpace(subjectType))
        {
            var cleanSubject = subjectType.Trim();
            if (cleanSubject.Length <= 80)
            {
                query = query.Where(item => item.SubjectType == cleanSubject);
            }
        }

        if (fromUtc.HasValue)
        {
            query = query.Where(item => item.OccurredAtUtc >= fromUtc.Value);
        }

        if (toUtc.HasValue)
        {
            query = query.Where(item => item.OccurredAtUtc <= toUtc.Value);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            if (term.Length <= 100)
            {
                query = query.Where(item =>
                    item.ActionCode.Contains(term) ||
                    (item.SubjectId != null && item.SubjectId.Contains(term)) ||
                    (item.CorrelationId != null && item.CorrelationId.Contains(term)));
            }
        }

        return query;
    }

    public static string ClassifyCategory(string actionCode)
    {
        if (actionCode.StartsWith("vendor.auth.", StringComparison.Ordinal) ||
            actionCode.StartsWith("vendor.admin.", StringComparison.Ordinal) ||
            actionCode.StartsWith("vendor.role.", StringComparison.Ordinal) ||
            actionCode.StartsWith("admin.", StringComparison.Ordinal) ||
            actionCode.StartsWith("bootstrap.", StringComparison.Ordinal))
        {
            return "authentication";
        }

        if (actionCode.StartsWith("vendor.smtp.", StringComparison.Ordinal) ||
            actionCode.StartsWith("smtp.", StringComparison.Ordinal))
        {
            return "smtp";
        }

        if (actionCode.StartsWith("vendor.approval.", StringComparison.Ordinal) ||
            actionCode.StartsWith("approval.", StringComparison.Ordinal))
        {
            return "approvals";
        }

        if (actionCode.StartsWith("vendor.license.", StringComparison.Ordinal) ||
            actionCode.StartsWith("vendor.provisioning.", StringComparison.Ordinal) ||
            actionCode.StartsWith("vendor.revocation.", StringComparison.Ordinal) ||
            actionCode.StartsWith("license.", StringComparison.Ordinal) ||
            actionCode.StartsWith("provisioning.", StringComparison.Ordinal) ||
            actionCode.StartsWith("revocation.", StringComparison.Ordinal))
        {
            return "licensing";
        }

        return "commercial";
    }

    public sealed record ExportAuditEventsRequest(
        string? Category,
        string? ActionPrefix,
        Guid? ActorUserId,
        string? SubjectType,
        DateTimeOffset? FromUtc,
        DateTimeOffset? ToUtc,
        string? Search);
}
