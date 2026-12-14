using System.Diagnostics;
using System.Text;
using Faranou.Licensing.Contracts;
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
/// Vendor-side operational command lifecycle endpoints (D-131 / D-134): issuance, KPI/reporting
/// summary, filtering/sorting/pagination, detail &amp; timeline, tamper-evident audit viewer,
/// offline signed command export, delivery marking, superseding, and cryptographically verified
/// Customer acknowledgement intake (M2M callback and operator offline import).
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

            // 1. Bounded SQL aggregate for KPI status & action counts (never materializes raw command rows).
            var statusActionBuckets = await db.OperationalCommands.AsNoTracking()
                .GroupBy(c => new { c.Status, c.Action })
                .Select(g => new
                {
                    g.Key.Status,
                    g.Key.Action,
                    Count = g.Count(),
                    ExpiredOpenCount = g.Sum(x =>
                        (x.Status == VendorOperationalCommandStatuses.Issued ||
                         x.Status == VendorOperationalCommandStatuses.Delivered) &&
                        x.ExpiresAtUtc <= nowUtc
                            ? 1
                            : 0)
                })
                .ToListAsync(ct);

            var total = statusActionBuckets.Sum(x => x.Count);
            var issued = statusActionBuckets
                .Where(x => x.Status == VendorOperationalCommandStatuses.Issued)
                .Sum(x => x.Count - x.ExpiredOpenCount);
            var delivered = statusActionBuckets
                .Where(x => x.Status == VendorOperationalCommandStatuses.Delivered)
                .Sum(x => x.Count - x.ExpiredOpenCount);
            var expired = statusActionBuckets.Sum(x =>
                x.Status == VendorOperationalCommandStatuses.Expired ? x.Count : x.ExpiredOpenCount);
            var superseded = statusActionBuckets
                .Where(x => x.Status == VendorOperationalCommandStatuses.Superseded)
                .Sum(x => x.Count);
            var applied = statusActionBuckets
                .Where(x => x.Status == VendorOperationalCommandStatuses.Applied ||
                            x.Status == VendorOperationalCommandStatuses.Acknowledged)
                .Sum(x => x.Count);
            var failed = statusActionBuckets
                .Where(x => x.Status == VendorOperationalCommandStatuses.Failed)
                .Sum(x => x.Count);
            var rejected = statusActionBuckets
                .Where(x => x.Status == VendorOperationalCommandStatuses.Rejected)
                .Sum(x => x.Count);
            var lockCount = statusActionBuckets.Where(x => x.Action == "lock").Sum(x => x.Count);
            var unlockCount = statusActionBuckets.Where(x => x.Action == "unlock").Sum(x => x.Count);
            var signerConfigured = signingProvider is not UnavailableOperationalCommandSigningProvider;
            var trustedKeyCount = trustStore.ActiveTrustedKeyCount;

            if (total == 0)
            {
                return Results.Ok(new OperationalCommandSummaryResponse(
                    GeneratedAtUtc: nowUtc,
                    TotalCount: 0,
                    IssuedCount: 0,
                    DeliveredCount: 0,
                    ExpiredCount: 0,
                    SupersededCount: 0,
                    LockCount: 0,
                    UnlockCount: 0,
                    SignerConfigured: signerConfigured,
                    TrustedKeyCount: trustedKeyCount,
                    ReadyToIssue: signerConfigured && trustedKeyCount > 0,
                    AppliedCount: 0,
                    FailedCount: 0,
                    RejectedCount: 0,
                    AverageExecutionMilliseconds: null,
                    AverageDeliveryLatencySeconds: null,
                    AverageAckLatencySeconds: null,
                    FailureReasons: Array.Empty<OperationalCommandFailureReasonReportItem>(),
                    InstallationStatuses: Array.Empty<OperationalCommandInstallationStatusReportItem>(),
                    CompanyStatuses: Array.Empty<OperationalCommandCompanyStatusReportItem>()));
            }

            // 2. Bounded SQL scalar averages for execution & delivery/ACK latency metrics.
            double? avgExecutionMs = null;
            var rawAvgExecMs = await db.OperationalCommands.AsNoTracking()
                .Where(c => c.ProcessingMilliseconds != null)
                .Select(c => (double?)c.ProcessingMilliseconds)
                .AverageAsync(ct);
            if (rawAvgExecMs.HasValue)
            {
                avgExecutionMs = Math.Round(rawAvgExecMs.Value, 2);
            }

            double? avgDeliveryLatencySec = null;
            var rawAvgDeliverySec = await db.OperationalCommands.AsNoTracking()
                .Where(c => c.DeliveredAtUtc != null)
                .Select(c => c.DeliveredAtUtc >= c.IssuedAtUtc
                    ? (double?)EF.Functions.DateDiffSecond(c.IssuedAtUtc, c.DeliveredAtUtc!.Value)
                    : 0.0)
                .AverageAsync(ct);
            if (rawAvgDeliverySec.HasValue)
            {
                avgDeliveryLatencySec = Math.Round(rawAvgDeliverySec.Value, 2);
            }

            double? avgAckLatencySec = null;
            var rawAvgAckSec = await db.OperationalCommands.AsNoTracking()
                .Where(c => c.AcknowledgedAtUtc != null)
                .Select(c => c.AcknowledgedAtUtc >= c.IssuedAtUtc
                    ? (double?)EF.Functions.DateDiffSecond(c.IssuedAtUtc, c.AcknowledgedAtUtc!.Value)
                    : 0.0)
                .AverageAsync(ct);
            if (rawAvgAckSec.HasValue)
            {
                avgAckLatencySec = Math.Round(rawAvgAckSec.Value, 2);
            }

            // 3. Top-12 failure reasons computed directly in SQL (project anonymous type before ORDER BY).
            var failureReasonRows = await db.OperationalCommands.AsNoTracking()
                .Where(c => c.AcknowledgementErrorCode != null && c.AcknowledgementErrorCode != "")
                .GroupBy(c => c.AcknowledgementErrorCode!)
                .Select(g => new { ErrorCode = g.Key, Count = g.Count() })
                .OrderByDescending(x => x.Count)
                .ThenBy(x => x.ErrorCode)
                .Take(12)
                .ToListAsync(ct);
            var failureReasons = failureReasonRows
                .Select(x => new OperationalCommandFailureReasonReportItem(x.ErrorCode, x.Count))
                .ToList();

            // 4. Top-20 installation status rollups computed in SQL.
            var topInstallAggs = await db.OperationalCommands.AsNoTracking()
                .GroupBy(c => c.InstallationId)
                .Select(g => new
                {
                    InstallationId = g.Key,
                    TotalCommands = g.Count(),
                    AppliedCommands = g.Sum(x =>
                        x.Status == VendorOperationalCommandStatuses.Applied ||
                        x.Status == VendorOperationalCommandStatuses.Acknowledged
                            ? 1
                            : 0),
                    PendingCommands = g.Sum(x =>
                        (x.Status == VendorOperationalCommandStatuses.Issued ||
                         x.Status == VendorOperationalCommandStatuses.Delivered) &&
                        x.ExpiresAtUtc > nowUtc
                            ? 1
                            : 0),
                    FailedCommands = g.Sum(x =>
                        x.Status == VendorOperationalCommandStatuses.Failed ||
                        x.Status == VendorOperationalCommandStatuses.Rejected
                            ? 1
                            : 0),
                    LastCommandAtUtc = g.Max(x => x.IssuedAtUtc)
                })
                .OrderByDescending(x => x.LastCommandAtUtc)
                .Take(20)
                .ToListAsync(ct);

            // 5. Top-20 company status rollups computed in SQL.
            var topCompanyAggs = await db.OperationalCommands.AsNoTracking()
                .Where(c => c.CompanyReference != null && c.CompanyReference != "")
                .GroupBy(c => new { c.InstallationId, CompanyReference = c.CompanyReference! })
                .Select(g => new
                {
                    g.Key.InstallationId,
                    g.Key.CompanyReference,
                    TotalCommands = g.Count(),
                    AppliedCommands = g.Sum(x =>
                        x.Status == VendorOperationalCommandStatuses.Applied ||
                        x.Status == VendorOperationalCommandStatuses.Acknowledged
                            ? 1
                            : 0),
                    LastCommandAtUtc = g.Max(x => x.IssuedAtUtc)
                })
                .OrderByDescending(x => x.LastCommandAtUtc)
                .Take(20)
                .ToListAsync(ct);

            // Fetch metadata & latest applied commands ONLY for the <=40 top installations.
            var relevantInstallationIds = topInstallAggs.Select(x => x.InstallationId)
                .Union(topCompanyAggs.Select(x => x.InstallationId))
                .Distinct()
                .ToList();

            var installMeta = relevantInstallationIds.Count == 0
                ? new Dictionary<Guid, (string Code, string Name, string CustomerDisplayName)>()
                : (await (
                    from inst in db.Installations.AsNoTracking()
                    join cust in db.Customers.AsNoTracking() on inst.CustomerId equals cust.Id
                    where relevantInstallationIds.Contains(inst.Id)
                    select new { inst.Id, inst.InstallationCode, inst.Name, cust.DisplayName })
                    .ToListAsync(ct))
                    .ToDictionary(x => x.Id, x => (Code: x.InstallationCode, Name: x.Name, CustomerDisplayName: x.DisplayName));

            var latestWideAppliedByInstall = new Dictionary<Guid, (int Sequence, string Action)>();
            if (relevantInstallationIds.Count > 0)
            {
                var latestWideSeqs = await db.OperationalCommands.AsNoTracking()
                    .Where(c =>
                        relevantInstallationIds.Contains(c.InstallationId) &&
                        c.CompanyReference == null &&
                        (c.Status == VendorOperationalCommandStatuses.Applied ||
                         c.Status == VendorOperationalCommandStatuses.Acknowledged))
                    .GroupBy(c => c.InstallationId)
                    .Select(g => new { InstallationId = g.Key, MaxSequence = g.Max(x => x.Sequence) })
                    .ToListAsync(ct);

                if (latestWideSeqs.Count > 0)
                {
                    var wideInstIds = latestWideSeqs.Select(x => x.InstallationId).ToList();
                    var wideMaxSeqs = latestWideSeqs.Select(x => x.MaxSequence).Distinct().ToList();
                    var wideSeqMap = latestWideSeqs.ToDictionary(x => x.InstallationId, x => x.MaxSequence);
                    var wideCandidates = await db.OperationalCommands.AsNoTracking()
                        .Where(c =>
                            wideInstIds.Contains(c.InstallationId) &&
                            c.CompanyReference == null &&
                            wideMaxSeqs.Contains(c.Sequence) &&
                            (c.Status == VendorOperationalCommandStatuses.Applied ||
                             c.Status == VendorOperationalCommandStatuses.Acknowledged))
                        .Select(c => new { c.InstallationId, c.Sequence, c.Action })
                        .ToListAsync(ct);
                    foreach (var row in wideCandidates)
                    {
                        if (wideSeqMap.TryGetValue(row.InstallationId, out var maxSeq) && row.Sequence == maxSeq)
                        {
                            latestWideAppliedByInstall[row.InstallationId] = (row.Sequence, row.Action);
                        }
                    }
                }
            }

            var latestCompanyApplied = new Dictionary<(Guid InstallationId, string CompanyReference), (int Sequence, string Action)>();
            var companyRefsNeeded = topCompanyAggs.Select(x => x.CompanyReference).Distinct(StringComparer.Ordinal).ToList();
            if (relevantInstallationIds.Count > 0 && companyRefsNeeded.Count > 0)
            {
                var latestCompSeqs = await db.OperationalCommands.AsNoTracking()
                    .Where(c =>
                        relevantInstallationIds.Contains(c.InstallationId) &&
                        c.CompanyReference != null &&
                        companyRefsNeeded.Contains(c.CompanyReference) &&
                        (c.Status == VendorOperationalCommandStatuses.Applied ||
                         c.Status == VendorOperationalCommandStatuses.Acknowledged))
                    .GroupBy(c => new { c.InstallationId, CompanyReference = c.CompanyReference! })
                    .Select(g => new { g.Key.InstallationId, g.Key.CompanyReference, MaxSequence = g.Max(x => x.Sequence) })
                    .ToListAsync(ct);

                if (latestCompSeqs.Count > 0)
                {
                    var compInstIds = latestCompSeqs.Select(x => x.InstallationId).Distinct().ToList();
                    var compMaxSeqs = latestCompSeqs.Select(x => x.MaxSequence).Distinct().ToList();
                    var compSeqMap = latestCompSeqs.ToDictionary(x => (x.InstallationId, x.CompanyReference), x => x.MaxSequence);
                    var compCandidates = await db.OperationalCommands.AsNoTracking()
                        .Where(c =>
                            compInstIds.Contains(c.InstallationId) &&
                            c.CompanyReference != null &&
                            companyRefsNeeded.Contains(c.CompanyReference) &&
                            compMaxSeqs.Contains(c.Sequence) &&
                            (c.Status == VendorOperationalCommandStatuses.Applied ||
                             c.Status == VendorOperationalCommandStatuses.Acknowledged))
                        .Select(c => new { c.InstallationId, CompanyReference = c.CompanyReference!, c.Sequence, c.Action })
                        .ToListAsync(ct);
                    foreach (var row in compCandidates)
                    {
                        var key = (row.InstallationId, row.CompanyReference);
                        if (compSeqMap.TryGetValue(key, out var maxSeq) && row.Sequence == maxSeq)
                        {
                            latestCompanyApplied[key] = (row.Sequence, row.Action);
                        }
                    }
                }
            }

            var installationStatuses = topInstallAggs.Select(agg =>
            {
                var meta = installMeta.TryGetValue(agg.InstallationId, out var m)
                    ? m
                    : (Code: "-", Name: "-", CustomerDisplayName: "-");
                var effectiveControlState = latestWideAppliedByInstall.TryGetValue(agg.InstallationId, out var wide)
                    ? (string.Equals(wide.Action, "lock", StringComparison.Ordinal) ? "Locked" : "Unlocked")
                    : "Active";

                return new OperationalCommandInstallationStatusReportItem(
                    InstallationId: agg.InstallationId,
                    InstallationCode: meta.Code,
                    InstallationName: meta.Name,
                    CustomerDisplayName: meta.CustomerDisplayName,
                    EffectiveControlState: effectiveControlState,
                    TotalCommands: agg.TotalCommands,
                    AppliedCommands: agg.AppliedCommands,
                    PendingCommands: agg.PendingCommands,
                    FailedCommands: agg.FailedCommands,
                    LastCommandAtUtc: agg.LastCommandAtUtc);
            }).ToList();

            // Company control state considers BOTH the latest applied company-scoped command AND
            // the latest applied installation-wide command, matching CustomerOperationalControlStateService:
            // whichever has the higher sequence governs the effective state.
            var companyStatuses = topCompanyAggs.Select(agg =>
            {
                var meta = installMeta.TryGetValue(agg.InstallationId, out var m)
                    ? m
                    : (Code: "-", Name: "-", CustomerDisplayName: "-");
                var hasCompany = latestCompanyApplied.TryGetValue((agg.InstallationId, agg.CompanyReference), out var comp);
                var hasWide = latestWideAppliedByInstall.TryGetValue(agg.InstallationId, out var wide);

                string controlState;
                if (hasCompany && hasWide)
                {
                    var governingAction = wide.Sequence > comp.Sequence ? wide.Action : comp.Action;
                    controlState = string.Equals(governingAction, "lock", StringComparison.Ordinal) ? "Locked" : "Unlocked";
                }
                else if (hasCompany)
                {
                    controlState = string.Equals(comp.Action, "lock", StringComparison.Ordinal) ? "Locked" : "Unlocked";
                }
                else if (hasWide)
                {
                    controlState = string.Equals(wide.Action, "lock", StringComparison.Ordinal) ? "Locked" : "Unlocked";
                }
                else
                {
                    controlState = "Active";
                }

                return new OperationalCommandCompanyStatusReportItem(
                    InstallationId: agg.InstallationId,
                    InstallationCode: meta.Code,
                    CustomerDisplayName: meta.CustomerDisplayName,
                    CompanyReference: agg.CompanyReference,
                    EffectiveControlState: controlState,
                    TotalCommands: agg.TotalCommands,
                    AppliedCommands: agg.AppliedCommands,
                    LastCommandAtUtc: agg.LastCommandAtUtc);
            }).ToList();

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
                ReadyToIssue: signerConfigured && trustedKeyCount > 0,
                AppliedCount: applied,
                FailedCount: failed,
                RejectedCount: rejected,
                AverageExecutionMilliseconds: avgExecutionMs,
                AverageDeliveryLatencySeconds: avgDeliveryLatencySec,
                AverageAckLatencySeconds: avgAckLatencySec,
                FailureReasons: failureReasons,
                InstallationStatuses: installationStatuses,
                CompanyStatuses: companyStatuses));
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
            string? companyReference,
            DateTimeOffset? fromUtc,
            DateTimeOffset? toUtc,
            string? sortBy,
            string? sortDir,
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

            var cleanCompany = companyReference?.Trim();
            if (!string.IsNullOrWhiteSpace(cleanCompany))
            {
                if (string.Equals(cleanCompany, "__installation__", StringComparison.Ordinal))
                    query = query.Where(row => row.Command.CompanyReference == null);
                else
                    query = query.Where(row => row.Command.CompanyReference != null && row.Command.CompanyReference.Contains(cleanCompany));
            }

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
                    VendorOperationalCommandStatuses.Applied => query.Where(row =>
                        row.Command.Status == VendorOperationalCommandStatuses.Applied ||
                        row.Command.Status == VendorOperationalCommandStatuses.Acknowledged),
                    VendorOperationalCommandStatuses.Acknowledged => query.Where(row =>
                        row.Command.Status == VendorOperationalCommandStatuses.Applied ||
                        row.Command.Status == VendorOperationalCommandStatuses.Acknowledged),
                    VendorOperationalCommandStatuses.Failed => query.Where(row =>
                        row.Command.Status == VendorOperationalCommandStatuses.Failed),
                    VendorOperationalCommandStatuses.Rejected => query.Where(row =>
                        row.Command.Status == VendorOperationalCommandStatuses.Rejected),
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

            var asc = string.Equals(sortDir?.Trim(), "asc", StringComparison.OrdinalIgnoreCase);
            var ordered = (sortBy?.Trim().ToLowerInvariant(), asc) switch
            {
                ("sequence", true) => query.OrderBy(row => row.Command.Sequence).ThenBy(row => row.Command.Id),
                ("sequence", false) => query.OrderByDescending(row => row.Command.Sequence).ThenBy(row => row.Command.Id),
                ("expiresatutc", true) => query.OrderBy(row => row.Command.ExpiresAtUtc).ThenBy(row => row.Command.Id),
                ("expiresatutc", false) => query.OrderByDescending(row => row.Command.ExpiresAtUtc).ThenBy(row => row.Command.Id),
                ("status", true) => query.OrderBy(row => row.Command.Status).ThenByDescending(row => row.Command.IssuedAtUtc),
                ("status", false) => query.OrderByDescending(row => row.Command.Status).ThenByDescending(row => row.Command.IssuedAtUtc),
                ("issuedatutc", true) => query.OrderBy(row => row.Command.IssuedAtUtc).ThenBy(row => row.Command.Sequence),
                _ => query.OrderByDescending(row => row.Command.IssuedAtUtc).ThenByDescending(row => row.Command.Sequence).ThenBy(row => row.Command.Id)
            };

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

        // Stage 4 M2M Customer signed ACK intake (v1 + v2). Authenticated strictly via ECDSA P-256
        // signature against ProvisioningAcknowledgementTrustStore scoped to (CustomerReference, InstallationCode).
        group.MapPost("/{id:guid}/acknowledgement", async (
            Guid id,
            VendorCommandAcknowledgementEnvelope envelope,
            HttpContext context,
            VendorOperationalCommandAcknowledgementService ackService,
            TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var correlationId = Activity.Current?.TraceId.ToString();
            var result = await ackService.ProcessAsync(
                id,
                envelope,
                operatorUserId: null,
                operatorUserName: null,
                correlationId,
                ct);

            if (!result.Succeeded || result.Command is null)
                return Results.Json(
                    new { error = result.ErrorCode ?? "operational_command_acknowledgement_failed" },
                    statusCode: result.StatusCode);

            var nowUtc = timeProvider.GetUtcNow().ToUniversalTime();
            return Results.Ok(OperationalCommandAcknowledgementResponse.From(result.Command, result.Replayed, nowUtc));
        })
            .AllowAnonymous()
            .RequireRateLimiting("provisioning-acknowledgement");

        // Stage 4 operator offline/air-gapped ACK import (same strict cryptographic verification).
        group.MapPost("/{id:guid}/acknowledgement/import", async (
            Guid id,
            VendorCommandAcknowledgementEnvelope envelope,
            HttpContext context,
            IAntiforgery antiforgery,
            IAuthorizationService authorization,
            UserManager<VendorAdminUser> users,
            VendorOperationalCommandAcknowledgementService ackService,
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
            var result = await ackService.ProcessAsync(
                id,
                envelope,
                actor.Id,
                actor.UserName,
                correlationId,
                ct);

            if (!result.Succeeded || result.Command is null)
                return Results.Json(
                    new { error = result.ErrorCode ?? "operational_command_acknowledgement_failed" },
                    statusCode: result.StatusCode);

            var nowUtc = timeProvider.GetUtcNow().ToUniversalTime();
            return Results.Ok(OperationalCommandAcknowledgementResponse.From(result.Command, result.Replayed, nowUtc));
        })
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.OperationalCommandsIssue));

        // Stage 4/5 tamper-evident audit viewer for a single operational command.
        group.MapGet("/{id:guid}/audit", async (
            Guid id,
            HttpContext context,
            IAuthorizationService authorization,
            VendorDbContext db,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var access = await authorization.AuthorizeAsync(
                context.User,
                new VendorResourceDescriptor("operationalCommand", id),
                VendorResourceCatalog.PolicyFor("operationalCommand", VendorPermissionCatalog.OperationalCommandsRead));
            if (!access.Succeeded) return Results.Forbid();

            var exists = await db.OperationalCommands.AsNoTracking().AnyAsync(item => item.Id == id, ct);
            if (!exists)
                return Results.NotFound(new { error = "operational_command_not_found" });

            var subjectId = id.ToString("D");
            var events = await db.AuditEvents.AsNoTracking()
                .Where(item =>
                    item.SubjectType == nameof(VendorOperationalCommand) &&
                    item.SubjectId == subjectId)
                .OrderByDescending(item => item.OccurredAtUtc)
                .Take(100)
                .Select(item => new OperationalCommandAuditEventResponse(
                    item.Id,
                    item.ActionCode,
                    item.ActorUserId,
                    item.CorrelationId,
                    item.EventHash,
                    item.PreviousHash,
                    item.OccurredAtUtc))
                .ToListAsync(ct);

            return Results.Ok(new { items = events });
        })
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.OperationalCommandsRead));

        return endpoints;
    }
}

public sealed record OperationalCommandFailureReasonReportItem(
    string ErrorCode,
    int Count);

public sealed record OperationalCommandInstallationStatusReportItem(
    Guid InstallationId,
    string InstallationCode,
    string InstallationName,
    string CustomerDisplayName,
    string EffectiveControlState,
    int TotalCommands,
    int AppliedCommands,
    int PendingCommands,
    int FailedCommands,
    DateTimeOffset LastCommandAtUtc);

public sealed record OperationalCommandCompanyStatusReportItem(
    Guid InstallationId,
    string InstallationCode,
    string CustomerDisplayName,
    string CompanyReference,
    string EffectiveControlState,
    int TotalCommands,
    int AppliedCommands,
    DateTimeOffset LastCommandAtUtc);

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
    bool ReadyToIssue,
    int AppliedCount = 0,
    int FailedCount = 0,
    int RejectedCount = 0,
    double? AverageExecutionMilliseconds = null,
    double? AverageDeliveryLatencySeconds = null,
    double? AverageAckLatencySeconds = null,
    IReadOnlyList<OperationalCommandFailureReasonReportItem>? FailureReasons = null,
    IReadOnlyList<OperationalCommandInstallationStatusReportItem>? InstallationStatuses = null,
    IReadOnlyList<OperationalCommandCompanyStatusReportItem>? CompanyStatuses = null);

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
    string RowVersion,
    Guid? AcknowledgementId = null,
    string? AcknowledgementResult = null,
    string? AcknowledgementErrorCode = null,
    long? ProcessingMilliseconds = null,
    DateTimeOffset? AcknowledgedAtUtc = null,
    bool CanImportAcknowledgement = false)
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
            RowVersion: Convert.ToBase64String(item.RowVersion),
            AcknowledgementId: item.AcknowledgementId,
            AcknowledgementResult: item.AcknowledgementResult,
            AcknowledgementErrorCode: item.AcknowledgementErrorCode,
            ProcessingMilliseconds: item.ProcessingMilliseconds,
            AcknowledgedAtUtc: item.AcknowledgedAtUtc,
            CanImportAcknowledgement: VendorOperationalCommandRules.CanImportAcknowledgement(item.Status));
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
    IReadOnlyList<OperationalCommandHistoryItemResponse> History,
    Guid? AcknowledgementId = null,
    string? AcknowledgementTenantId = null,
    string? AcknowledgementKeyId = null,
    string? AcknowledgementResult = null,
    string? AcknowledgementErrorCode = null,
    DateTimeOffset? ProcessingStartedAtUtc = null,
    DateTimeOffset? ProcessingCompletedAtUtc = null,
    long? ProcessingMilliseconds = null,
    DateTimeOffset? AcknowledgedAtUtc = null,
    bool HasSignedAcknowledgement = false,
    bool CanImportAcknowledgement = false)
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
            History: history,
            AcknowledgementId: item.AcknowledgementId,
            AcknowledgementTenantId: item.AcknowledgementTenantId,
            AcknowledgementKeyId: item.AcknowledgementKeyId,
            AcknowledgementResult: item.AcknowledgementResult,
            AcknowledgementErrorCode: item.AcknowledgementErrorCode,
            ProcessingStartedAtUtc: item.ProcessingStartedAtUtc,
            ProcessingCompletedAtUtc: item.ProcessingCompletedAtUtc,
            ProcessingMilliseconds: item.ProcessingMilliseconds,
            AcknowledgedAtUtc: item.AcknowledgedAtUtc,
            HasSignedAcknowledgement: !string.IsNullOrWhiteSpace(item.AcknowledgementEnvelopeJson),
            CanImportAcknowledgement: VendorOperationalCommandRules.CanImportAcknowledgement(item.Status));
    }
}

public sealed record OperationalCommandAcknowledgementResponse(
    Guid Id,
    string CommandId,
    string PersistedStatus,
    string EffectiveStatus,
    bool Replayed,
    Guid? AcknowledgementId,
    string? AcknowledgementTenantId,
    string? AcknowledgementKeyId,
    string? AcknowledgementResult,
    string? AcknowledgementErrorCode,
    DateTimeOffset? ProcessingStartedAtUtc,
    DateTimeOffset? ProcessingCompletedAtUtc,
    long? ProcessingMilliseconds,
    DateTimeOffset? AcknowledgedAtUtc,
    string RowVersion)
{
    public static OperationalCommandAcknowledgementResponse From(
        VendorOperationalCommand item,
        bool replayed,
        DateTimeOffset nowUtc)
    {
        var effectiveStatus = VendorOperationalCommandRules.ComputeEffectiveStatus(item.Status, item.ExpiresAtUtc, nowUtc);
        return new(
            item.Id,
            item.CommandId,
            item.Status,
            effectiveStatus,
            replayed,
            item.AcknowledgementId,
            item.AcknowledgementTenantId,
            item.AcknowledgementKeyId,
            item.AcknowledgementResult,
            item.AcknowledgementErrorCode,
            item.ProcessingStartedAtUtc,
            item.ProcessingCompletedAtUtc,
            item.ProcessingMilliseconds,
            item.AcknowledgedAtUtc,
            Convert.ToBase64String(item.RowVersion));
    }
}

public sealed record OperationalCommandAuditEventResponse(
    Guid Id,
    string ActionCode,
    Guid? ActorUserId,
    string? CorrelationId,
    string EventHash,
    string PreviousHash,
    DateTimeOffset OccurredAtUtc);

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
