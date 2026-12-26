namespace Faranou.Vendor.Persistence.Domain;

/// <summary>Customer record owned by the Vendor control plane, separate from customer accounting databases.</summary>
public sealed class VendorCustomer
{
    public Guid Id { get; set; }
    public string CustomerNumber { get; set; } = string.Empty;
    public string LegalName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Status { get; set; } = "Active";
    /// <summary>
    /// Persisted <c>LockInstallationConfirmed</c> state (D-169): NULL while installation is unconfirmed,
    /// a timestamp once an authorized operator confirmed it from validated evidence. Customer creation
    /// and lock issuance never set it; only the explicit confirmation operation does. While NULL the
    /// customer can still be removed from the active customer list; once set, archival is refused — even
    /// after the license is later revoked or the subscription expires.
    /// </summary>
    public DateTimeOffset? LockInstallationConfirmedAtUtc { get; set; }
    /// <summary>The opaque installation identity of the evidence the confirmation was based on.</summary>
    public string? LockInstallationConfirmedInstallationId { get; set; }
    /// <summary>The accepted installation-registration baseline row the confirmation was based on.</summary>
    public Guid? LockInstallationConfirmedRegistrationId { get; set; }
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
    public ICollection<VendorLicenseSubject> LicenseSubjects { get; } = new List<VendorLicenseSubject>();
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
    /// <summary>
    /// Plan the license was issued under (options-driven <c>Licensing</c> section); NULL for legacy
    /// rows, resolved to the default plan at validation time. Owns the maxCompanies ceiling.
    /// </summary>
    public string? PlanCode { get; set; }
    /// <summary>
    /// Optional client-supplied create key (D-phase license form): a repeated create request with the
    /// same key returns this license instead of creating a second one. NULL for rows created without
    /// a key; uniqueness is arbitrated by a filtered unique index, not by application checks alone.
    /// </summary>
    public string? IdempotencyKey { get; set; }
    /// <summary>
    /// SHA-256 of the canonical normalized create inputs, stored only alongside a key. Replays are
    /// decided against this immutable record so a later license edit can never poison (or hide) the
    /// original create's idempotent replay. NULL for rows created without a key.
    /// </summary>
    public string? IdempotencyFingerprint { get; set; }
    public string Status { get; set; } = "Draft";
    public string LicenseKind { get; set; } = "perpetual";
    public int? MaxCompanies { get; set; }
    public string SubsystemsJson { get; set; } = "[]";
    /// <summary>
    /// Unissued entitlement input: NULL is legacy v1; a company draft is v2; a Subject draft is v3.
    /// After issuance it is reduced in the same transaction to references, kinds and descriptors only;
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
