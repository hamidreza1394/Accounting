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
}

/// <summary>
/// Item definition is not built yet, so no item can exist. The phase that adds items must replace this
/// registration in the same change. Saving the settings runs in one transaction under an application lock per company
/// (<c>inventory-settings:{tenant}:{company}</c>); adding an item or variant must take the same lock, otherwise the
/// lock check and the save are not atomic with it.
/// </summary>
public sealed class NoInventoryItemRegistry : IInventoryItemRegistry
{
	public Task<bool> HasItemsAsync(Guid tenantId, Guid companyId, Guid fiscalPeriodId, CancellationToken cancellationToken) =>
		Task.FromResult(false);

	public Task<IReadOnlySet<Guid>> GetUsedAttributeKeysAsync(Guid tenantId, Guid companyId, Guid fiscalPeriodId, CancellationToken cancellationToken) =>
		Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());
}
