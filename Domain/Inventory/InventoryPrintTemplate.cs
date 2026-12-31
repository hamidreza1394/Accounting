namespace Domain;

/// <summary>
/// The shared print layouts of one inventory form in one company (D-175). Presentation settings only: no record is
/// stored here, and they do not belong to a fiscal period.
/// </summary>
public sealed class InventoryPrintTemplate : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }

	/// <summary>One of <c>storage-centers</c>, <c>warehouses</c>, <c>units</c> or <c>tax-ids</c>.</summary>
	public string Kind { get; set; } = string.Empty;

	/// <summary>The layouts, the default one and the logo, as JSON the server has checked.</summary>
	public string Content { get; set; } = string.Empty;

	public DateTime UpdatedAtUtc { get; set; }
	public Guid UpdatedByUserId { get; set; }
	public byte[] RowVersion { get; set; } = [];
}
