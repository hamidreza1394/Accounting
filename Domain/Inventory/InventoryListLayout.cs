namespace Domain;

/// <summary>
/// The column order and the hidden columns one user chose for one inventory list in one company. Presentation
/// settings only: no business record is stored here and it does not belong to a fiscal period.
/// </summary>
public sealed class InventoryListLayout : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid UserId { get; set; }

	/// <summary>One of <c>storage-centers</c>, <c>warehouses</c>, <c>units</c> or <c>tax-ids</c>.</summary>
	public string FormKey { get; set; } = string.Empty;

	/// <summary>The order and the hidden columns, as JSON the server has checked.</summary>
	public string Content { get; set; } = string.Empty;

	public DateTime UpdatedAtUtc { get; set; }
}
