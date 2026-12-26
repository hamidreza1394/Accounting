using Faranou.Vendor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Removing an eligible customer from the active customer list is an archive, never a destructive
/// delete (D-173). The customer row and every licensing, signing, provisioning, installation-
/// registration, operational-command, payment and audit record stay in place, so the Vendor keeps
/// the authority to revoke an issued lock later, to reconcile outstanding exchanges and to preserve
/// replay protection, identity rejections and history. The decision to refuse depends only on the
/// persisted installation-confirmation state: an installation confirmed by an authorized operator
/// from validated evidence makes the customer non-removable — even after the license is revoked or
/// the subscription expires. An issued lock alone never blocks the archive. The caller owns the
/// transaction; every refusal leaves it uncommitted.
/// </summary>
public static class VendorCustomerArchive
{
    /// <summary>The customer status that removes it from the normal active customer lists.</summary>
    public const string ArchivedStatus = "Archived";

    public const string ConfirmedInstallation = "customer_has_confirmed_installation";
    public const string AlreadyArchived = "customer_already_archived";
    public const string Records = "customer_has_records";

    /// <summary>
    /// Takes the row locks in the same order everything else uses (license, customer, installation),
    /// re-reads the persisted confirmation state AFTER the customer row is locked and refuses the
    /// archive when a confirmation is recorded. Because both this operation and the installation
    /// confirmation serialize on the same customer lock and re-read the state inside their
    /// transaction, a confirmation can never be lost under a concurrent archive and an archive can
    /// never commit after a committed confirmation (D-173 §4). The optimistic rowversion of the
    /// customer row is the second line of defense for anything the locks cannot see.
    /// </summary>
    /// <returns>NULL when the caller may set <see cref="ArchivedStatus"/>, else the refusal error code.</returns>
    public static async Task<string?> StageAsync(VendorDbContext db, Guid customerId, CancellationToken ct)
    {
        foreach (var licenseId in (await db.Licenses.AsNoTracking()
                     .Where(value => value.CustomerId == customerId)
                     .Select(value => value.Id).ToListAsync(ct)).Order())
            await VendorRowLocks.LicenseAsync(db, licenseId, ct);
        await VendorRowLocks.CustomerAsync(db, customerId, ct);
        foreach (var installationId in (await db.Installations.AsNoTracking()
                     .Where(value => value.CustomerId == customerId)
                     .Select(value => value.Id).ToListAsync(ct)).Order())
            await VendorRowLocks.InstallationAsync(db, installationId, ct);

        // The caller read the row before its transaction began; this fresh read decides.
        var state = await db.Customers.AsNoTracking()
            .Where(value => value.Id == customerId)
            .Select(value => new { value.Status, value.LockInstallationConfirmedAtUtc })
            .SingleOrDefaultAsync(ct);
        if (state is null)
            return Records;
        if (state.LockInstallationConfirmedAtUtc is not null)
            return ConfirmedInstallation;
        if (string.Equals(state.Status, ArchivedStatus, StringComparison.Ordinal))
            return AlreadyArchived;
        return null;
    }
}
