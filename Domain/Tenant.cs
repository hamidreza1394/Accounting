namespace Domain;

/// <summary>
/// Top-level customer ownership, security, and lifecycle boundary (D-087, D-089).
/// One tenant owns one or more legal/operational companies (<see cref="Company"/>) and
/// tenant-scoped customer user identities (<see cref="User"/>, D-118).
/// </summary>
public sealed class Tenant : Seedwork.Entity
{
    public Tenant()
    {
    }

    public Tenant(Guid id)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Tenant identifier must not be empty.", nameof(id));
        }

        Id = id;
    }

    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Optional 1:1 vendor-issued customer reference resolved during signed customer
    /// provisioning (D-089). Never inferred from <see cref="Company.CustomerBoundaryId"/>.
    /// </summary>
    public string? CustomerReference { get; set; }

    /// <summary>
    /// Optional verified canonical host (lowercase ASCII) used for server-side tenant
    /// resolution in shared deployments (D-103, D-118).
    /// </summary>
    public string? CanonicalHost { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public byte[] RowVersion { get; set; } = [];

    public ICollection<Company> Companies { get; set; } = new List<Company>();

    public ICollection<User> Users { get; set; } = new List<User>();
}
