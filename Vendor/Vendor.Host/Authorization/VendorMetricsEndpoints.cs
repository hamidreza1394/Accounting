using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Read-only operational metrics for the Vendor control-plane dashboard. Every number is computed
/// from persisted Vendor DB rows through a fixed set of server-side grouped aggregates; no entity
/// rows are loaded into memory, no per-customer identity, payload content, hash or secret is returned,
/// and the response is no-store. Exposure follows the same boundary as the per-customer readiness
/// diagnostics (<c>vendor.customers.read</c>), which already surfaces per-customer payment-state
/// counts; this endpoint only reports aggregate counters and timestamps.
/// </summary>
public static class VendorMetricsEndpoints
{
    /// <summary>Window (inclusive end) that marks an issued term license as "expiring soon".</summary>
    public static readonly TimeSpan ExpiringSoonWindow = TimeSpan.FromDays(30);

    public static IEndpointRouteBuilder MapVendorMetricsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/vendor/metrics/overview", async (
            HttpContext context, VendorDbContext db, TimeProvider timeProvider, CancellationToken ct) =>
        {
            // Operational metrics are sensitive even though they contain aggregates only.
            // Set this before any database work so successful and failed handler responses are no-store.
            context.Response.Headers.CacheControl = "no-store";

            var now = timeProvider.GetUtcNow();
            var expiringSoonUpperBound = now.Add(ExpiringSoonWindow);

            var customerStats = await db.Customers.AsNoTracking()
                .GroupBy(item => item.Status)
                .Select(group => new { Status = group.Key, Count = group.Count() })
                .ToListAsync(ct);
            var customersTotal = customerStats.Sum(group => group.Count);
            var customersActive = customerStats
                .Where(group => group.Status == VendorCustomerStatus.Active)
                .Sum(group => group.Count);

            var installationStats = await db.Installations.AsNoTracking()
                .GroupBy(item => item.Status)
                .Select(group => new { Status = group.Key, Count = group.Count() })
                .ToListAsync(ct);
            var installationsActive = installationStats
                .Where(group => group.Status == VendorInstallationStatus.Active)
                .Sum(group => group.Count);

            // One grouped SQL query scans the license history once and classifies expiry in SQL.
            // Only the small set of status/kind/expiry buckets is materialized in application memory.
            var licenseStats = await db.Licenses.AsNoTracking()
                .GroupBy(item => new
                {
                    item.Status,
                    item.LicenseKind,
                    ExpiryBucket = item.ValidUntilUtc == null
                        ? 0
                        : item.ValidUntilUtc.Value <= now
                            ? 1
                            : item.ValidUntilUtc.Value <= expiringSoonUpperBound
                                ? 2
                                : 3
                })
                .Select(group => new
                {
                    group.Key.Status,
                    group.Key.LicenseKind,
                    group.Key.ExpiryBucket,
                    Count = group.Count()
                })
                .ToListAsync(ct);

            var licensesIssued = licenseStats
                .Where(group => group.Status == VendorLicenseStatus.Issued)
                .Sum(group => group.Count);
            var licensesDraft = licenseStats
                .Where(group => group.Status == VendorLicenseStatus.Draft)
                .Sum(group => group.Count);
            var licensesExpiringSoon = licenseStats
                .Where(group => group.Status == VendorLicenseStatus.Issued &&
                    group.LicenseKind == VendorLicenseKind.Term &&
                    group.ExpiryBucket == 2)
                .Sum(group => group.Count);
            var licensesExpired = licenseStats
                .Where(group => group.Status == VendorLicenseStatus.Issued &&
                    group.LicenseKind == VendorLicenseKind.Term &&
                    group.ExpiryBucket == 1)
                .Sum(group => group.Count);

            var provisioningStats = await db.ProvisioningRequests.AsNoTracking()
                .GroupBy(item => item.Status)
                .Select(group => new { Status = group.Key, Count = group.Count() })
                .ToListAsync(ct);
            var provisioningAwaitingSigner = provisioningStats
                .Where(group => group.Status == VendorProvisioningStatus.AwaitingSigner)
                .Sum(group => group.Count);
            var provisioningPendingDelivery = provisioningStats
                .Where(group => group.Status == VendorProvisioningStatus.PendingDelivery)
                .Sum(group => group.Count);
            var provisioningConfirmed = provisioningStats
                .Where(group => group.Status == VendorProvisioningStatus.Confirmed)
                .Sum(group => group.Count);
            var provisioningFailed = provisioningStats
                .Where(group => group.Status == VendorProvisioningStatus.Failed)
                .Sum(group => group.Count);

            var amendmentStats = await db.LicenseAmendmentRequests.AsNoTracking()
                .GroupBy(item => item.Status)
                .Select(group => new { Status = group.Key, Count = group.Count() })
                .ToListAsync(ct);
            var amendmentsIssued = amendmentStats
                .Where(group => group.Status == VendorLicenseAmendmentRequest.StatusIssued)
                .Sum(group => group.Count);
            var amendmentsDelivered = amendmentStats
                .Where(group => group.Status == VendorLicenseAmendmentRequest.StatusDelivered)
                .Sum(group => group.Count);

            var paymentsAwaitingDecision = await db.PaymentRecords.AsNoTracking()
                .CountAsync(item => item.Status == VendorPaymentRecord.StatusRecorded, ct);
            var approvalsPending = await db.ApprovalRequests.AsNoTracking()
                .CountAsync(item => item.Status == "Pending", ct);

            var lastAuditEventAtUtc = await db.AuditEvents.AsNoTracking()
                .OrderByDescending(item => item.OccurredAtUtc)
                .Select(item => (DateTimeOffset?)item.OccurredAtUtc)
                .FirstOrDefaultAsync(ct);

            return Results.Ok(new VendorMetricsOverviewResponse(
                GeneratedAtUtc: now,
                CustomersTotal: customersTotal,
                CustomersActive: customersActive,
                InstallationsActive: installationsActive,
                LicensesIssued: licensesIssued,
                LicensesDraft: licensesDraft,
                LicensesExpiringSoon: licensesExpiringSoon,
                LicensesExpired: licensesExpired,
                ProvisioningAwaitingSigner: provisioningAwaitingSigner,
                ProvisioningPendingDelivery: provisioningPendingDelivery,
                ProvisioningConfirmed: provisioningConfirmed,
                ProvisioningFailed: provisioningFailed,
                AmendmentsIssued: amendmentsIssued,
                AmendmentsDelivered: amendmentsDelivered,
                PaymentsAwaitingDecision: paymentsAwaitingDecision,
                ApprovalsPending: approvalsPending,
                LastAuditEventAtUtc: lastAuditEventAtUtc));
        })
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.CustomersRead));

        return endpoints;
    }
}

/// <summary>Status literals used by the metrics aggregations; mirrors the persisted columns.</summary>
public static class VendorCustomerStatus
{
    public const string Active = "Active";
}

public static class VendorInstallationStatus
{
    public const string Active = "Active";
}

public static class VendorLicenseStatus
{
    public const string Draft = "Draft";
    public const string Issued = "Issued";
}

public static class VendorLicenseKind
{
    public const string Term = "term";
    public const string Perpetual = "perpetual";
}

public static class VendorProvisioningStatus
{
    public const string AwaitingSigner = "AwaitingSigner";
    public const string PendingDelivery = "PendingDelivery";
    public const string Confirmed = "Confirmed";
    public const string Failed = "Failed";
}

public sealed record VendorMetricsOverviewResponse(
    DateTimeOffset GeneratedAtUtc,
    int CustomersTotal,
    int CustomersActive,
    int InstallationsActive,
    int LicensesIssued,
    int LicensesDraft,
    int LicensesExpiringSoon,
    int LicensesExpired,
    int ProvisioningAwaitingSigner,
    int ProvisioningPendingDelivery,
    int ProvisioningConfirmed,
    int ProvisioningFailed,
    int AmendmentsIssued,
    int AmendmentsDelivered,
    int PaymentsAwaitingDecision,
    int ApprovalsPending,
    DateTimeOffset? LastAuditEventAtUtc);
