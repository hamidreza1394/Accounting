using System;

namespace Infrastructure.Provisioning;

/// <summary>
/// Customer-installation identity and independently provisioned Vendor public-key trust.
/// These values are deployment configuration, never read from an untrusted package.
/// </summary>
public sealed class CustomerProvisioningSettings
{
    public const string SectionName = "Provisioning";

    public string CustomerReference { get; set; } = string.Empty;
    public string InstallationId { get; set; } = string.Empty;
    public Guid CustomerBoundaryId { get; set; }

    // Set only when the value came from installation-binding.json rather than configuration (never bound).
    public bool InstallationIdFromBinding { get; internal set; }
    public bool CustomerReferenceFromBinding { get; internal set; }
    public bool CustomerBoundaryIdFromBinding { get; internal set; }

    /// <summary>
    /// When <c>true</c> (Shared multi-tenant installation), signed packages for any registered
    /// <see cref="Domain.Tenant.CustomerReference" /> bound to this <see cref="InstallationId" />
    /// may be imported; unregistered customer references fail closed with <c>provisioning_tenant_not_found</c> (D-089).
    /// </summary>
    public bool AllowAnyCustomerReference { get; set; }

    /// <summary>
    /// When <c>true</c> (or whenever at least one <see cref="Domain.Tenant" /> row exists in the
    /// database), package import requires a registered active <see cref="Domain.Tenant" /> matching
    /// <c>CustomerReference</c> and fails closed with <c>provisioning_tenant_not_found</c> otherwise (D-089).
    /// </summary>
    public bool RequireRegisteredTenant { get; set; }
}
