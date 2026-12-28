namespace Domain;

// The zero value of every enum here is the default, so warehouses that existed before the column keep a valid value.
public enum WarehouseStatus
{
	Active = 0,
	Suspended = 1,
	Inactive = 2,
}

public enum WarehouseType
{
	Product = 0,
	RawMaterial = 1,
	Parts = 2,
	Consignment = 3,
	Returns = 4,
	Waste = 5,
	Quarantine = 6,
	Service = 7,
	Mobile = 8,
}

public enum WarehouseStockControl
{
	FollowSettings = 0,
	Controlled = 1,
	NotControlled = 2,
}

/// <summary>What a later stock document does when stock would go below zero. It is stored now and enforced with documents.</summary>
public enum WarehouseNegativeStockPolicy
{
	FollowSettings = 0,
	Block = 1,
	Warn = 2,
	Allow = 3,
}

/// <summary>Company master data. A warehouse holds at most one storage center, so it can never belong to two.</summary>
public sealed class Warehouse : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public string Code { get; set; } = string.Empty;
	public string Name { get; set; } = string.Empty;
	public string NormalizedName { get; set; } = string.Empty;
	public Guid? StorageCenterId { get; set; }
	public WarehouseStatus Status { get; set; }
	public string StatusReason { get; set; } = string.Empty;
	public WarehouseType Type { get; set; }

	/// <summary>A type the company added itself; when set it replaces <see cref="Type"/>.</summary>
	public Guid? CustomTypeId { get; set; }
	public string Gln { get; set; } = string.Empty;
	public string ExternalCode { get; set; } = string.Empty;
	public DateOnly? StartDate { get; set; }
	public WarehouseStockControl StockControl { get; set; }
	public WarehouseNegativeStockPolicy NegativeStock { get; set; }

	/// <summary>Stock here is not offered for sale (quarantine, waste and the like).</summary>
	public bool BlocksSales { get; set; }
	public string TafsiliCode { get; set; } = string.Empty;
	public string TafsiliTitle { get; set; } = string.Empty;
	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
	public DateTime UpdatedAtUtc { get; set; }
	public Guid UpdatedByUserId { get; set; }
	public byte[] RowVersion { get; set; } = [];
}

public sealed class InventoryWarehouseType : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public string Name { get; set; } = string.Empty;
	public string NormalizedName { get; set; } = string.Empty;
}

/// <summary>
/// A product kept in a warehouse. Products belong to the Trade module, so the product is referenced by id only
/// (D-090: no foreign key between Core and Trade) and is checked against the same company when it is added.
/// </summary>
public sealed class WarehouseItem : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid WarehouseId { get; set; }
	public Guid ProductId { get; set; }
	public string Location { get; set; } = string.Empty;
	public decimal? MinQuantity { get; set; }
	public decimal? MaxQuantity { get; set; }
}

public sealed class WarehouseNote : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid WarehouseId { get; set; }
	public string Title { get; set; } = string.Empty;
	public string Text { get; set; } = string.Empty;
	public bool IsPinned { get; set; }
	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
}

/// <summary>A line of the conversation about a warehouse; once sent it is never changed.</summary>
public sealed class WarehouseMessage : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid WarehouseId { get; set; }
	public string Text { get; set; } = string.Empty;
	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
}

public sealed class WarehouseAttachment : Seedwork.Entity
{
	/// <summary>Takes the id chosen for the upload, so a retry of the same upload is recognised.</summary>
	public void SetId(Guid id) => Id = id;

	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid WarehouseId { get; set; }
	public string FileName { get; set; } = string.Empty;
	public int Size { get; set; }
	/// <summary>Empty when the bytes are in the file store (<see cref="StoredFileId"/>).</summary>
	public byte[] Content { get; set; } = [];
	public Guid? StoredFileId { get; set; }
	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
}
