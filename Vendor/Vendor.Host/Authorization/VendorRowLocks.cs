using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Row locks held until the caller's transaction ends, for rules that span rows and have no database
/// constraint. The caller must already have opened the transaction.
/// </summary>
public static class VendorRowLocks
{
    /// <summary>Serializes everything that decides which license an installation carries.</summary>
    public static Task InstallationAsync(VendorDbContext db, Guid id, CancellationToken cancellationToken) =>
        db.Installations.FromSql($"SELECT * FROM VendorInstallations WITH (UPDLOCK, ROWLOCK, HOLDLOCK) WHERE Id = {id}")
            .AsNoTracking().Select(item => item.Id).ToListAsync(cancellationToken);

    /// <summary>
    /// Serializes signing with new requests about the same license. Taken first: the order everywhere is
    /// license, customer, installation, then approvals, so holders cannot wait for each other in a circle.
    /// </summary>
    public static Task LicenseAsync(VendorDbContext db, Guid id, CancellationToken cancellationToken) =>
        db.Licenses.FromSql($"SELECT * FROM VendorLicenses WITH (UPDLOCK, ROWLOCK, HOLDLOCK) WHERE Id = {id}")
            .AsNoTracking().Select(item => item.Id).ToListAsync(cancellationToken);

    /// <summary>
    /// Whether an open setup still selects this license and installation, keeping that selection unchanged
    /// until the transaction ends. Taken after the license lock.
    /// </summary>
    public static Task<bool> SetupStillSelectsAsync(
        VendorDbContext db, Guid setupId, Guid licenseId, Guid? installationId, CancellationToken cancellationToken) =>
        db.CustomerSetups.FromSql($"SELECT * FROM VendorCustomerSetups WITH (UPDLOCK, ROWLOCK, HOLDLOCK) WHERE Id = {setupId}")
            .AsNoTracking().AnyAsync(item => item.Status == VendorCustomerSetup.StatusInProgress &&
                item.LicenseId == licenseId && item.InstallationId == installationId, cancellationToken);

    /// <summary>
    /// Whether the customer's open setup (at most one, by a filtered unique index) selects this license with a
    /// different installation; the row stays locked until the transaction ends. Completed and cancelled setups
    /// are history and never count.
    /// </summary>
    public static async Task<bool> OpenSetupSelectsOtherInstallationAsync(
        VendorDbContext db, Guid customerId, Guid licenseId, Guid? installationId, CancellationToken cancellationToken)
    {
        var open = await db.CustomerSetups.FromSql(
                $"SELECT * FROM VendorCustomerSetups WITH (UPDLOCK, ROWLOCK, HOLDLOCK) WHERE CustomerId = {customerId} AND Status = N'InProgress'")
            .AsNoTracking().Select(item => new { item.LicenseId, item.InstallationId }).ToListAsync(cancellationToken);
        return open.Any(item => item.LicenseId == licenseId && item.InstallationId != null &&
            item.InstallationId != installationId);
    }

    /// <summary>Keeps the customer row (its existence and status) unchanged until the transaction ends.</summary>
    public static Task CustomerAsync(VendorDbContext db, Guid id, CancellationToken cancellationToken) =>
        db.Customers.FromSql($"SELECT * FROM VendorCustomers WITH (UPDLOCK, ROWLOCK, HOLDLOCK) WHERE Id = {id}")
            .AsNoTracking().Select(item => item.Id).ToListAsync(cancellationToken);
}
