namespace Faranou.Vendor.Persistence.Domain;

/// <summary>
/// Progress of the Vendor customer setup wizard (D-127). It records only the user's current step and
/// links to existing records; it never activates, issues or changes any license, installation or
/// provisioning state. Step completion is always recomputed from persisted evidence.
/// </summary>
public sealed class VendorCustomerSetup
{
    public const string StatusInProgress = "InProgress";
    public const string StatusCompleted = "Completed";
    public const string StatusCancelled = "Cancelled";

    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public string Status { get; set; } = StatusInProgress;
    public int CurrentStep { get; set; } = 1;
    /// <summary>The user explicitly chose "no contract" for step 2.</summary>
    public bool ContractSkipped { get; set; }
    public Guid? ContractId { get; set; }
    public Guid? LicenseId { get; set; }
    public Guid? InstallationId { get; set; }
    public Guid? ProvisioningRequestId { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = [];
}
