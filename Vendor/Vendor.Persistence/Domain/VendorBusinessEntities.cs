namespace Faranou.Vendor.Persistence.Domain;

/// <summary>Customer record owned by the Vendor control plane, separate from customer accounting databases.</summary>
public sealed class VendorCustomer
{
    public Guid Id { get; set; }
    public string CustomerNumber { get; set; } = string.Empty;
    public string LegalName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Status { get; set; } = "Active";
    /// <summary><c>Individual</c> or <c>Legal</c>; NULL only for rows created before D-127 ("unknown").</summary>
    public string? CustomerType { get; set; }
    /// <summary>Legal-entity national identifier (11 digits); personal/identifying data, never logged or audited.</summary>
    public string? NationalId { get; set; }
    public string? RegistrationNumber { get; set; }
    public string? EconomicCode { get; set; }
    /// <summary>Individual national code (10 digits with checksum); personal data, never logged or audited.</summary>
    public string? NationalCode { get; set; }
    public string? ContactName { get; set; }
    public string? ContactTitle { get; set; }
    public string? Phone { get; set; }
    public string? Mobile { get; set; }
    public string? Email { get; set; }
    public string? FinanceEmail { get; set; }
    public string? SupportEmail { get; set; }
    public string? Country { get; set; }
    public string? Province { get; set; }
    public string? City { get; set; }
    public string? Address { get; set; }
    public string? PostalCode { get; set; }
    public string? SitePhone { get; set; }
    public string? Notes { get; set; }
    public string? ReferralSource { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public ICollection<VendorInstallation> Installations { get; } = new List<VendorInstallation>();
    public ICollection<VendorContract> Contracts { get; } = new List<VendorContract>();
    public ICollection<VendorLicense> Licenses { get; } = new List<VendorLicense>();
}

/// <summary>Metadata for an installation; it never stores or opens the customer's database connection.</summary>
public sealed class VendorInstallation
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public VendorCustomer Customer { get; set; } = null!;
    public string InstallationCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Environment { get; set; } = "Production";
    public string Status { get; set; } = "Active";
    /// <summary><c>Dedicated</c> or <c>Cloud</c>; NULL only for rows created before D-127.</summary>
    public string? DeploymentType { get; set; }
    public string? Domain { get; set; }
    public string? Hostname { get; set; }
    public string? OperatingSystem { get; set; }
    public string? ProductVersion { get; set; }
    public string? Edition { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? LastSeenAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public ICollection<VendorLicense> Licenses { get; } = new List<VendorLicense>();
}

/// <summary>Commercial contract metadata; it does not imply payment or legal approval.</summary>
public sealed class VendorContract
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public VendorCustomer Customer { get; set; } = null!;
    public string ContractNumber { get; set; } = string.Empty;
    public string Status { get; set; } = "Draft";
    public DateTimeOffset StartsAtUtc { get; set; }
    public DateTimeOffset? EndsAtUtc { get; set; }
    public string CurrencyCode { get; set; } = "EUR";
    public string? Title { get; set; }
    /// <summary><c>Sale</c>, <c>Subscription</c>, <c>Support</c> or <c>Other</c>.</summary>
    public string? ContractType { get; set; }
    public DateTimeOffset? SignedAtUtc { get; set; }
    public decimal? Amount { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public ICollection<VendorLicense> Licenses { get; } = new List<VendorLicense>();
}

/// <summary>License entitlement metadata only; cryptographic license issuance is a separate phase.</summary>
public sealed class VendorLicense
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public VendorCustomer Customer { get; set; } = null!;
    public Guid? ContractId { get; set; }
    public VendorContract? Contract { get; set; }
    public Guid? InstallationId { get; set; }
    public VendorInstallation? Installation { get; set; }
    public string LicenseNumber { get; set; } = string.Empty;
    public string ProductCode { get; set; } = string.Empty;
    public string Status { get; set; } = "Draft";
    public string LicenseKind { get; set; } = "perpetual";
    public int? MaxCompanies { get; set; }

    /// <summary>
    /// License-level user limit seeded from the product plan (D-127 phase 2). For company-scoped (v2)
    /// drafts it is also the default/cap of each draft company's own MaxUsers. Customer-side enforcement
    /// is the existing seat flow (D-132); this column adds no duplicate seat table.
    /// </summary>
    public int? MaxUsers { get; set; }

    /// <summary>Internal vendor-side notes; never exported to the customer or into any signed payload.</summary>
    public string? InternalNotes { get; set; }
    public string SubsystemsJson { get; set; } = "[]";
    /// <summary>
    /// Unissued company-scoped (payload v2) input. NULL means the legacy installation-level v1 path.
    /// After issuance it is reduced in the same transaction to CompanyReference and Descriptor only;
    /// the signed envelope is the source of truth for entitlements. Never an ownership basis.
    /// </summary>
    public string? CompanyEntitlementsDraftJson { get; set; }
    public int GraceDays { get; set; } = 30;
    public int LastIssuedSequence { get; set; }
    public DateTimeOffset ValidFromUtc { get; set; }
    public DateTimeOffset? ValidUntilUtc { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = [];
}
