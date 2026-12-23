using Faranou.Vendor.Persistence;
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

    /// <summary>Keeps the customer row (its existence and status) unchanged until the transaction ends.</summary>
    public static Task CustomerAsync(VendorDbContext db, Guid id, CancellationToken cancellationToken) =>
        db.Customers.FromSql($"SELECT * FROM VendorCustomers WITH (UPDLOCK, ROWLOCK, HOLDLOCK) WHERE Id = {id}")
            .AsNoTracking().Select(item => item.Id).ToListAsync(cancellationToken);
}
