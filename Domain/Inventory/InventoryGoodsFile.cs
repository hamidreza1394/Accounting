namespace Domain;

/// <summary>
/// A picture or attachment of a goods item. It belongs to the item's stable key, so every fiscal period shows the same
/// files. The bytes live in the file store; a removed row stays without them as the receipt of its upload.
/// </summary>
public sealed class InventoryGoodsFile : Seedwork.Entity
{
	/// <summary>Takes the id chosen for the upload, so a retry of the same upload is recognised.</summary>
	public void SetId(Guid id) => Id = id;

	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid GoodsKey { get; set; }

	/// <summary>Empty for the item itself; otherwise the value ids of one combination, sorted and joined by commas.</summary>
	public string CombinationKey { get; set; } = string.Empty;

	public bool IsImage { get; set; }
	public bool IsPrimary { get; set; }
	public string FileName { get; set; } = string.Empty;
	public int Size { get; set; }
	public Guid? StoredFileId { get; set; }
	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
}
