namespace Domain;

/// <summary>
/// A customer company and the tenant boundary for accounting data.
/// </summary>
public sealed class Company : Seedwork.Entity,
    Dtat.Seedwork.Abstractions.IEntityHasIsActive
{
    public string Name { get; set; } = string.Empty;
    public string? NationalId { get; set; }
    /// <summary>
    /// Owning customer tenant (D-087, D-089). Nullable until the approved D-092 manifest
    /// backfill assigns legacy companies; never derived from <see cref="CustomerBoundaryId"/>.
    /// </summary>
    public Guid? TenantId { get; set; }
    public Tenant? Tenant { get; set; }
    /// <summary>Opaque, operator-provisioned customer boundary; null means not provisioned and must fail closed for group relationships.</summary>
    public Guid? CustomerBoundaryId { get; set; }
    public bool IsActive { get; set; } = true;
    public ICollection<UserCompanyMembership> Memberships { get; set; } = new List<UserCompanyMembership>();
    public ICollection<CompanyMembershipRequest> MembershipRequestsAsDestination { get; set; } = new List<CompanyMembershipRequest>();
    public ICollection<FiscalPeriod> FiscalPeriods { get; set; } = new List<FiscalPeriod>();
    public ICollection<CompanyRole> Roles { get; set; } = new List<CompanyRole>();
    public ICollection<CompanyModuleActivation> ModuleActivations { get; set; } = new List<CompanyModuleActivation>();

    // Navigations of the corporate group model (D-033). They add no column to Companies;
    // a group membership or an ownership grants no access to the company data (D-034).
    public ICollection<CorporateGroup> AdministeredGroups { get; set; } = new List<CorporateGroup>();
    public ICollection<CorporateGroupMember> GroupMemberships { get; set; } = new List<CorporateGroupMember>();
    public ICollection<OwnershipRelationship> OwnedCompanies { get; set; } = new List<OwnershipRelationship>();
    public ICollection<OwnershipRelationship> Owners { get; set; } = new List<OwnershipRelationship>();
    public ICollection<ConsolidationRunCompany> ConsolidationRuns { get; set; } = new List<ConsolidationRunCompany>();

    // Navigations of the company-scoped organizational structure (S2, D-072). They add no
    // column to Companies; HR data never grants a permission or an access (D-064).
    public ICollection<CompanyOrganizationalUnit> OrganizationalUnits { get; set; } = new List<CompanyOrganizationalUnit>();
    public ICollection<CompanyPosition> Positions { get; set; } = new List<CompanyPosition>();
    public ICollection<CompanyEmployee> Employees { get; set; } = new List<CompanyEmployee>();
    public ICollection<CompanyEmployeeAssignment> EmployeeAssignments { get; set; } = new List<CompanyEmployeeAssignment>();
}