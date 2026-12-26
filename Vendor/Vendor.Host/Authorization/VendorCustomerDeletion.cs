using System.Security.Claims;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// A customer is removed together with its records, including an issued lock (D-169). It is kept when a
/// payment, a signed contract, a pending approval or an immutable revocation snapshot exists.
/// The caller owns the transaction; every refusal leaves it uncommitted.
/// </summary>
public static class VendorCustomerDeletion
{
    public const string RevocationRecord = "customer_has_revocation_record";
    public const string Payments = "customer_has_payments";
    public const string PendingApproval = "customer_has_pending_approval";
    public const string Records = "customer_has_records";
    public const string SignedContract = "customer_has_signed_contract";

    /// <summary>
    /// Marks the customer and its unfinished records for deletion, or returns the refusal. Row locks are taken
    /// in the order issuance uses (license, customer, installation, then approvals) and everything is read after
    /// them, so a license cannot be signed between the check and the delete.
    /// </summary>
    public static async Task<(IResult? Refusal, IReadOnlyList<(string Type, Guid Id)> Removed)> StageAsync(
        VendorDbContext db, IAuthorizationService authorization, ClaimsPrincipal user, VendorCustomer customer,
        CancellationToken ct)
    {
        var id = customer.Id;
        var lockedLicenses = await db.Licenses.AsNoTracking().Where(value => value.CustomerId == id)
            .Select(value => value.Id).ToListAsync(ct);
        foreach (var licenseId in lockedLicenses.Order())
            await VendorRowLocks.LicenseAsync(db, licenseId, ct);
        await VendorRowLocks.CustomerAsync(db, id, ct);
        foreach (var installationId in (await db.Installations.AsNoTracking().Where(value => value.CustomerId == id)
                     .Select(value => value.Id).ToListAsync(ct)).Order())
            await VendorRowLocks.InstallationAsync(db, installationId, ct);

        var licenses = await db.Licenses.Where(value => value.CustomerId == id).ToListAsync(ct);
        // A license created after the locks were chosen is not covered by them; the operator retries.
        if (licenses.Any(value => !lockedLicenses.Contains(value.Id))) return Refuse(Records);
        var installations = await db.Installations.Where(value => value.CustomerId == id).ToListAsync(ct);
        var contracts = await db.Contracts.Where(value => value.CustomerId == id).ToListAsync(ct);
        var subjects = await db.LicenseSubjects.Where(value => value.CustomerId == id).ToListAsync(ct);
        var setups = await db.CustomerSetups.Where(value => value.CustomerId == id).ToListAsync(ct);
        var orders = await db.SalesOrders.Include(value => value.Lines).Where(value => value.CustomerId == id)
            .ToListAsync(ct);
        var licenseIds = licenses.Select(value => value.Id).ToList();
        var installationIds = installations.Select(value => value.Id).ToList();
        var provisioning = await db.ProvisioningRequests
            .Where(value => value.CustomerId == id || installationIds.Contains(value.InstallationId))
            .ToListAsync(ct);

        // Signed revocation snapshots are immutable in the database and belong to a global sequence.
        if (await db.SignedRevocationSnapshots.AnyAsync(value => licenseIds.Contains(value.TriggeringLicenseId), ct))
            return Refuse(RevocationRecord);

        if (await db.PaymentRecords.AnyAsync(value => value.Order.CustomerId == id, ct))
            return Refuse(Payments);

        // A signed contract is a business record, not an unfinished one.
        if (contracts.Any(value => value.SignedAtUtc is not null))
            return Refuse(SignedContract);

        var envelopes = await db.SignedLicenseEnvelopes
            .Where(value => licenseIds.Contains(value.LicenseId)).ToListAsync(ct);
        var amendments = await db.LicenseAmendmentRequests
            .Where(value => value.CustomerId == id || licenseIds.Contains(value.LicenseId)).ToListAsync(ct);
        var commands = await db.OperationalCommands
            .Where(value => value.CustomerId == id || installationIds.Contains(value.InstallationId)).ToListAsync(ct);
        var commandIds = commands.Select(value => value.Id).ToList();
        var histories = await db.OperationalCommandHistories
            .Where(value => commandIds.Contains(value.OperationalCommandId)).ToListAsync(ct);
        var installationCodes = installations.Select(value => value.InstallationCode).ToList();
        // The consumed-request ledger is kept: it is what stops an old registration file from being replayed.
        var registrations = await db.InstallationRegistrations
            .Where(value => value.CustomerReference == customer.CustomerNumber ||
                            installationCodes.Contains(value.InstallationId))
            .ToListAsync(ct);

        // Approvals have no foreign key: a pending one for any owned record could never be decided afterwards.
        var owned = licenseIds.Concat(installationIds)
            .Concat(contracts.Select(value => value.Id))
            .Concat(subjects.Select(value => value.Id))
            .Concat(orders.Select(value => value.Id))
            .Concat(provisioning.Select(value => value.Id))
            .Concat(amendments.Select(value => value.Id))
            .Concat(commands.Select(value => value.Id))
            .Append(id).ToList();
        if (await db.ApprovalRequests.AnyAsync(
                value => value.Status == "Pending" && owned.Contains(value.ResourceId), ct))
            return Refuse(PendingApproval);

        // Removing a dependent record needs the same permission that manages it; customers.manage alone is not enough.
        var required = new (bool Present, string Permission)[]
        {
            (licenses.Count > 0 || subjects.Count > 0, VendorPermissionCatalog.LicensesManage),
            (installations.Count > 0 || provisioning.Count > 0 || commands.Count > 0 || registrations.Count > 0,
                VendorPermissionCatalog.InstallationsManage),
            (commands.Count > 0, VendorPermissionCatalog.OperationalCommandsIssue),
            (contracts.Count > 0, VendorPermissionCatalog.ContractsManage),
            (orders.Count > 0 || amendments.Count > 0, VendorPermissionCatalog.PaymentsManage)
        };
        foreach (var (present, permission) in required)
        {
            if (present && !(await authorization.AuthorizeAsync(
                    user, null, VendorPermissionCatalog.PolicyFor(permission))).Succeeded)
                return (Results.Forbid(), []);
        }

        var removed = installationIds.Select(value => (nameof(VendorInstallation), value))
            .Concat(licenseIds.Select(value => (nameof(VendorLicense), value)))
            .Concat(subjects.Select(value => (nameof(VendorLicenseSubject), value.Id)))
            .Concat(contracts.Select(value => (nameof(VendorContract), value.Id)))
            .Concat(orders.Select(value => (nameof(VendorSalesOrder), value.Id)))
            .Concat(provisioning.Select(value => (nameof(VendorProvisioningRequest), value.Id)))
            .Concat(setups.Select(value => (nameof(VendorCustomerSetup), value.Id)))
            .Concat(envelopes.Select(value => (nameof(VendorSignedLicenseEnvelope), value.Id)))
            .Concat(amendments.Select(value => (nameof(VendorLicenseAmendmentRequest), value.Id)))
            .Concat(commands.Select(value => (nameof(VendorOperationalCommand), value.Id)))
            .Concat(registrations.Select(value => (nameof(VendorInstallationRegistration), value.Id)))
            .ToList();

        db.CustomerSetups.RemoveRange(setups);
        db.OperationalCommandHistories.RemoveRange(histories);
        db.OperationalCommands.RemoveRange(commands);
        db.LicenseAmendmentRequests.RemoveRange(amendments);
        db.SignedLicenseEnvelopes.RemoveRange(envelopes);
        db.InstallationRegistrations.RemoveRange(registrations);
        db.ProvisioningRequests.RemoveRange(provisioning);
        db.SalesOrders.RemoveRange(orders);
        db.Licenses.RemoveRange(licenses);
        db.LicenseSubjects.RemoveRange(subjects);
        db.Installations.RemoveRange(installations);
        db.Contracts.RemoveRange(contracts);
        db.Customers.Remove(customer);
        return (null, removed);
    }

    /// <summary>
    /// Registrations carry the customer number instead of a foreign key. They are checked again after the delete:
    /// a registration that read the customer just before it holds that row, so the delete waits for it to commit.
    /// </summary>
    public static async Task<bool> HasRegistrationAsync(
        VendorDbContext db, string customerNumber, IReadOnlyList<string> installationCodes, CancellationToken ct) =>
        await db.InstallationRegistrations.AnyAsync(value =>
            value.CustomerReference == customerNumber || installationCodes.Contains(value.InstallationId), ct);

    private static (IResult?, IReadOnlyList<(string, Guid)>) Refuse(string error) =>
        (Results.Conflict(new { error }), []);
}
