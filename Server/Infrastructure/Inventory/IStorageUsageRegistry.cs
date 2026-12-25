namespace Infrastructure.Inventory;

/// <summary>
/// Whether stock or stock documents refer to a warehouse. It decides whether a warehouse may be unlinked and whether
/// a center may be deactivated or deleted.
/// </summary>
public interface IStorageUsageRegistry
{
	/// <summary>The warehouses among <paramref name="warehouseIds"/> that have stock or documents.</summary>
	Task<IReadOnlySet<Guid>> GetUsedWarehousesAsync(Guid tenantId, Guid companyId, IReadOnlyCollection<Guid> warehouseIds, CancellationToken cancellationToken);
}

/// <summary>
/// Stock and stock documents are not built yet, so no warehouse can be in use. The phase that adds them must replace
/// this registration in the same change and serialize adding a document with changing a center.
/// </summary>
public sealed class NoStorageUsageRegistry : IStorageUsageRegistry
{
	public Task<IReadOnlySet<Guid>> GetUsedWarehousesAsync(Guid tenantId, Guid companyId, IReadOnlyCollection<Guid> warehouseIds, CancellationToken cancellationToken) =>
		Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());
}
