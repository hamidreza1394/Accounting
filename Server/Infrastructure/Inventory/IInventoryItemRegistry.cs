namespace Infrastructure.Inventory;

/// <summary>
/// What the settings locks of D-155 depend on: the coding structure is locked from the first item of a company
/// and fiscal period on, and each attribute once an item variant uses it.
/// </summary>
public interface IInventoryItemRegistry
{
	Task<bool> HasItemsAsync(Guid tenantId, Guid companyId, Guid fiscalPeriodId, CancellationToken cancellationToken);

	/// <summary>Stable keys of the attributes used by at least one item variant.</summary>
	Task<IReadOnlySet<Guid>> GetUsedAttributeKeysAsync(Guid tenantId, Guid companyId, Guid fiscalPeriodId, CancellationToken cancellationToken);

	/// <summary>Stable keys of the attribute values chosen on at least one item.</summary>
	Task<IReadOnlySet<Guid>> GetUsedAttributeValueKeysAsync(Guid tenantId, Guid companyId, Guid fiscalPeriodId, CancellationToken cancellationToken);
}
