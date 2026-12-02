using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Read-only operational metrics for the Vendor control-plane dashboard. Every number is computed
/// from persisted Vendor DB rows with bounded, index-friendly aggregate queries; nothing is sampled
/// from the client, no per-customer identity, payload content, hash or secret is returned, and the
/// response is no-store. Exposure follows the same boundary as the per-customer readiness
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
            VendorDbContext db, TimeProvider timeProvider, CancellationToken ct) =>
        {
            var now = timeProvider.GetUtcNow();
            var expiringSoonUpperBound = now.Add(ExpiringSoonWindow);

            var customersTotal = await db.Customers.AsNoTracking().CountAsync(ct);
            var customersActive = await db.Customers.AsNoTracking()
                .CountAsync(item => item.Status == VendorCustomerStatus.Active, ct);
            var installationsActive = await db.Installations.AsNoTracking()
                .CountAsync(item => item.Status == VendorInstallationStatus.Active, ct);

            var licensesIssued = await db.Licenses.AsNoTracking()
                .CountAsync(item => item.Status == VendorLicenseStatus.Issued, ct);
            var licensesDraft = await db.Licenses.AsNoTracking()
                .CountAsync(item => item.Status == VendorLicenseStatus.Draft, ct);
            var licensesExpiringSoon = await db.Licenses.AsNoTracking()
                .CountAsync(item => item.Status == VendorLicenseStatus.Issued &&
                    item.LicenseKind == VendorLicenseKind.Term &&
                    item.ValidUntilUtc != null &&
                    item.ValidUntilUtc.Value > now &&
                    item.ValidUntilUtc.Value <= expiringSoonUpperBound, ct);
            var licensesExpired = await db.Licenses.AsNoTracking()
                .CountAsync(item => item.Status == VendorLicenseStatus.Issued &&
                    item.LicenseKind == VendorLicenseKind.Term &&
                    item.ValidUntilUtc != null &&
                    item.ValidUntilUtc.Value <= now, ct);

            var provisioningAwaitingSigner = await db.ProvisioningRequests.AsNoTracking()
                .CountAsync(item => item.Status == VendorProvisioningStatus.AwaitingSigner, ct);
            var provisioningPendingDelivery = await db.ProvisioningRequests.AsNoTracking()
                .CountAsync(item => item.Status == VendorProvisioningStatus.PendingDelivery, ct);
            var provisioningConfirmed = await db.ProvisioningRequests.AsNoTracking()
                .CountAsync(item => item.Status == VendorProvisioningStatus.Confirmed, ct);
            var provisioningFailed = await db.ProvisioningRequests.AsNoTracking()
                .CountAsync(item => item.Status == VendorProvisioningStatus.Failed, ct);

            var amendmentsIssued = await db.LicenseAmendmentRequests.AsNoTracking()
                .CountAsync(item => item.Status == VendorLicenseAmendmentRequest.StatusIssued, ct);
            var amendmentsDelivered = await db.LicenseAmendmentRequests.AsNoTracking()
                .CountAsync(item => item.Status == VendorLicenseAmendmentRequest.StatusDelivered, ct);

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
