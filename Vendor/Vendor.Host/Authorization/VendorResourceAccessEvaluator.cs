using System.Security.Claims;
using Faranou.Vendor.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Resolves resource ownership from persisted Vendor records. Route-supplied parent IDs are used only
/// as a consistency check against the database, never as proof of ownership.
/// </summary>
public sealed class VendorResourceAccessEvaluator(
    VendorDbContext db) : IVendorResourceAccessEvaluator
{
    public async Task<bool> HasAccessAsync(
        ClaimsPrincipal principal,
        VendorResourceDescriptor resource,
        string permission,
        CancellationToken cancellationToken)
    {
        if (principal.Identity?.IsAuthenticated != true ||
            !VendorResourceCatalog.Supports(resource.ResourceType, permission) ||
            resource.ResourceId == Guid.Empty)
        {
            return false;
        }

        return resource.ResourceType switch
        {
            "customer" => await db.Customers.AsNoTracking().AnyAsync(
                item => item.Id == resource.ResourceId,
                cancellationToken),
            "installation" => await db.Installations.AsNoTracking().AnyAsync(
                item => item.Id == resource.ResourceId &&
                    // When a parent customer is asserted, it must match the persisted installation
                    // and the parent customer row itself must exist: an installation whose parent
                    // customer row is missing has no valid parent relation to authorize.
                    (!resource.ParentResourceId.HasValue ||
                        (item.CustomerId == resource.ParentResourceId.Value &&
                         db.Customers.Any(customer => customer.Id == item.CustomerId))),
                cancellationToken),
            "contract" => await db.Contracts.AsNoTracking().AnyAsync(
                item => item.Id == resource.ResourceId &&
                    (!resource.ParentResourceId.HasValue || item.CustomerId == resource.ParentResourceId.Value),
                cancellationToken),
            "license" => await db.Licenses.AsNoTracking().AnyAsync(
                item => item.Id == resource.ResourceId &&
                    (!resource.ParentResourceId.HasValue || item.CustomerId == resource.ParentResourceId.Value) &&
                    (!item.ContractId.HasValue || db.Contracts.Any(contract =>
                        contract.Id == item.ContractId.Value && contract.CustomerId == item.CustomerId)) &&
                    (!item.InstallationId.HasValue || db.Installations.Any(installation =>
                        installation.Id == item.InstallationId.Value && installation.CustomerId == item.CustomerId)),
                cancellationToken),
            "salesOrderPayment" => await db.PaymentRecords.AsNoTracking().AnyAsync(
                item => item.Id == resource.ResourceId &&
                    (!resource.ParentResourceId.HasValue || item.Order.CustomerId == resource.ParentResourceId.Value),
                cancellationToken),
            "licenseAmendment" => await db.LicenseAmendmentRequests.AsNoTracking().AnyAsync(
                item => item.Id == resource.ResourceId &&
                    (!resource.ParentResourceId.HasValue || item.CustomerId == resource.ParentResourceId.Value) &&
                    db.Licenses.Any(license => license.Id == item.LicenseId &&
                        license.CustomerId == item.CustomerId &&
                        license.InstallationId.HasValue &&
                        db.Installations.Any(installation =>
                            installation.Id == license.InstallationId.Value &&
                            installation.CustomerId == item.CustomerId)),
                cancellationToken),
            "operationalCommand" => await db.OperationalCommands.AsNoTracking().AnyAsync(
                item => item.Id == resource.ResourceId &&
                    (!resource.ParentResourceId.HasValue || item.CustomerId == resource.ParentResourceId.Value) &&
                    db.Installations.Any(installation =>
                        installation.Id == item.InstallationId && installation.CustomerId == item.CustomerId),
                cancellationToken),
            _ => false
        };
    }
}
