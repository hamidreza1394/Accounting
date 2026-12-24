namespace Domain;

public enum InventoryRegionType
{
	Country = 1,
	Province = 2,
	County = 3,
	City = 4,
}

/// <summary>A node of the region tree a storage center can belong to.</summary>
public sealed class InventoryRegion : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid? ParentId { get; set; }
	public string Name { get; set; } = string.Empty;
	public InventoryRegionType Type { get; set; } = InventoryRegionType.City;
	public string Code { get; set; } = string.Empty;
	public string SecondName { get; set; } = string.Empty;
	public string Abbreviation { get; set; } = string.Empty;
	public string PhonePrefix { get; set; } = string.Empty;
	public string AssetCode { get; set; } = string.Empty;
	public byte[] RowVersion { get; set; } = [];
}

public enum StorageCenterStatus
{
	Active = 1,
	Suspended = 2,
	Inactive = 3,
}

/// <summary>A place that keeps goods. It is company master data; warehouses are linked to it.</summary>
public sealed class StorageCenter : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public string Code { get; set; } = string.Empty;
	public string Name { get; set; } = string.Empty;

	/// <summary>Name with unified Persian letters and spaces, so two spellings of one name are one name.</summary>
	public string NormalizedName { get; set; } = string.Empty;
	public StorageCenterStatus Status { get; set; } = StorageCenterStatus.Active;
	public string StatusReason { get; set; } = string.Empty;
	public Guid? RegionId { get; set; }
	public string KeeperName { get; set; } = string.Empty;
	public string Phone { get; set; } = string.Empty;
	public string PostalCode { get; set; } = string.Empty;
	public string Address { get; set; } = string.Empty;

	/// <summary>Optional analytic-account information. Accounting is not built yet, so these are plain values.</summary>
	public string TafsiliCode { get; set; } = string.Empty;
	public string TafsiliTitle { get; set; } = string.Empty;
	public string TafsiliSecondTitle { get; set; } = string.Empty;
	public string TafsiliClassification { get; set; } = string.Empty;
	public string TafsiliParentCode { get; set; } = string.Empty;
	public string TafsiliCurrency { get; set; } = string.Empty;

	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
	public DateTime UpdatedAtUtc { get; set; }
	public Guid UpdatedByUserId { get; set; }
	public byte[] RowVersion { get; set; } = [];

	public ICollection<StorageCenterDock> Docks { get; set; } = new List<StorageCenterDock>();
	public ICollection<StorageCenterNote> Notes { get; set; } = new List<StorageCenterNote>();
	public ICollection<StorageCenterMessage> Messages { get; set; } = new List<StorageCenterMessage>();
	public ICollection<StorageCenterAttachment> Attachments { get; set; } = new List<StorageCenterAttachment>();
}

public sealed class StorageCenterDock : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid CenterId { get; set; }
	public StorageCenter? Center { get; set; }
	public string Name { get; set; } = string.Empty;
	public bool IsActive { get; set; } = true;
	public bool IsDefault { get; set; }
	public ICollection<StorageCenterDockWarehouse> Warehouses { get; set; } = new List<StorageCenterDockWarehouse>();
}

/// <summary>A dock serving a warehouse of the same center.</summary>
public sealed class StorageCenterDockWarehouse : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid DockId { get; set; }
	public StorageCenterDock? Dock { get; set; }
	public Guid WarehouseId { get; set; }
}

public sealed class StorageCenterNote : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid CenterId { get; set; }
	public StorageCenter? Center { get; set; }
	public string Title { get; set; } = string.Empty;
	public string Text { get; set; } = string.Empty;
	public bool IsPinned { get; set; }
	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
}

/// <summary>A line of the conversation about a center; once sent it is never changed.</summary>
public sealed class StorageCenterMessage : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid CenterId { get; set; }
	public StorageCenter? Center { get; set; }
	public string Text { get; set; } = string.Empty;
	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
}

public sealed class StorageCenterAttachment : Seedwork.Entity
{
	/// <summary>Takes the id chosen for the upload, so a retry of the same upload is recognised.</summary>
	public void SetId(Guid id) => Id = id;

	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid CenterId { get; set; }
	public StorageCenter? Center { get; set; }
	public string FileName { get; set; } = string.Empty;
	public int Size { get; set; }
	public byte[] Content { get; set; } = [];
	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
}

/// <summary>
/// The minimum a warehouse needs so that it can belong to a storage center; the full warehouse form is a later step.
/// A warehouse holds at most one center, so it can never belong to two.
/// </summary>
public sealed class Warehouse : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public string Code { get; set; } = string.Empty;
	public string Name { get; set; } = string.Empty;
	public string NormalizedName { get; set; } = string.Empty;
	public Guid? StorageCenterId { get; set; }
	public byte[] RowVersion { get; set; } = [];
}
