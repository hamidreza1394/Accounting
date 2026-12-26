using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Persisted <c>LockInstallationConfirmed</c> state (D-169). Customer creation, lock issuance and
/// installation confirmation are three different facts and are never inferred from each other:
/// creation registers the customer, issuance generates and delivers a signed license lock (it does
/// not mean the software was installed), and only the explicit confirmation below records that the
/// customer software was actually installed and activated from validated evidence. Only this
/// persisted confirmation makes a customer non-removable from the active customer list.
/// </summary>
public static class VendorLockInstallationConfirmation
{
    public const string AuditConfirmed = "vendor.customer.installation-confirmed";

    public const string EvidenceMissing = "installation_evidence_missing";
    public const string CustomerArchived = "customer_archived";

    /// <summary>The registration decision recorded by the installation-registration service.</summary>
    private const string Accepted = "Accepted";

    /// <summary>
    /// Valid installation evidence is an ACCEPTED installation-registration baseline: a signed
    /// <c>InstallationRegistrationRequestEnvelope</c> whose signature and trust chain, customer and
    /// installation identity binding, request/response correlation, replay protection and expected
    /// installation state were all validated by the registration service when it was imported, and
    /// whose acceptance was persistently recorded. A request file, a preliminary response, a
    /// PendingReview row (still waiting for an operator decision) and a Rejected baseline prove
    /// nothing; only an accepted baseline (the live one or one superseded by a newer accepted
    /// version) is evidence. The confirmation operation never creates evidence of its own.
    /// </summary>
    public static bool IsAcceptedEvidence(VendorInstallationRegistration registration) =>
        string.Equals(registration.Decision, Accepted, StringComparison.Ordinal) &&
        (string.Equals(registration.Status, VendorInstallationRegistrationStatuses.Current, StringComparison.Ordinal) ||
         string.Equals(registration.Status, VendorInstallationRegistrationStatuses.Superseded, StringComparison.Ordinal));

    /// <summary>
    /// The evidence row for one customer: the newest accepted baseline that names the customer's
    /// number or one of the customer's installation codes. NULL when no accepted baseline exists —
    /// there is nothing to confirm and the operator action must not be offered.
    /// </summary>
    public static Task<VendorInstallationRegistration?> LatestEvidenceAsync(
        VendorDbContext db, string customerNumber, IReadOnlyList<string> installationCodes, CancellationToken ct)
    {
        var query = db.InstallationRegistrations.AsNoTracking()
            .Where(value => (value.CustomerReference == customerNumber ||
                             installationCodes.Contains(value.InstallationId)) &&
                value.Decision == Accepted &&
                (value.Status == VendorInstallationRegistrationStatuses.Current ||
                 value.Status == VendorInstallationRegistrationStatuses.Superseded))
            .OrderByDescending(value => value.RegisteredAtUtc)
            .ThenByDescending(value => value.BaselineVersion);
        return query.FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// Whether the customer already carries a persisted confirmation. Cheap enough for the customer
    /// list; the timestamp is the single source of the confirmed state.
    /// </summary>
    public static bool IsConfirmed(VendorCustomer customer) => customer.LockInstallationConfirmedAtUtc is not null;

    /// <summary>
    /// Refusal code when the target customer is archived, else NULL. Callers run it inside their own
    /// transaction (ideally after the customer row lock), so a committed archive is always seen.
    /// </summary>
    public static async Task<string?> ArchivedCustomerRefusalAsync(
        VendorDbContext db, Guid customerId, CancellationToken ct)
    {
        var status = await db.Customers.AsNoTracking()
            .Where(value => value.Id == customerId)
            .Select(value => value.Status)
            .SingleOrDefaultAsync(ct);
        return string.Equals(status, VendorCustomerArchive.ArchivedStatus, StringComparison.Ordinal)
            ? CustomerArchived
            : null;
    }
}
