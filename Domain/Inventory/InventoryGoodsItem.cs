namespace Domain;

/// <summary>A goods or service of one fiscal period. <see cref="StableKey"/> is the same in every period.</summary>
public sealed class InventoryGoodsItem : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid FiscalPeriodId { get; set; }
	public Guid StableKey { get; set; }

	/// <summary>Stable key of the goods group (the last coding layer) the item is defined under.</summary>
	public Guid GroupKey { get; set; }

	/// <summary>The row number inside the group; empty when the period codes items without one.</summary>
	public string Serial { get; set; } = string.Empty;

	/// <summary>What keeps the code unique: the serial, or the row id once the item is removed.</summary>
	public string SerialKey { get; set; } = string.Empty;

	public string Title { get; set; } = string.Empty;
	public string NormalizedTitle { get; set; } = string.Empty;
	public string LatinTitle { get; set; } = string.Empty;

	/// <summary>The code of the same item in earlier or outside software; optional, never repeated.</summary>
	public string ExternalCode { get; set; } = string.Empty;

	public string TechnicalNumber { get; set; } = string.Empty;
	public InventoryGoodsKind Kind { get; set; }
	public Guid UnitId { get; set; }
	public Guid NatureId { get; set; }
	public InventoryValuationMethod Valuation { get; set; }
	public Guid? ValueClassId { get; set; }
	public InventoryReserveLevel ReserveLevel { get; set; }
	public Guid? TaxId { get; set; }
	public string TaxTitle { get; set; } = string.Empty;
	public Guid? TaxGroupId { get; set; }

	public bool CanBuy { get; set; }
	public bool CanSell { get; set; }
	public bool CanMake { get; set; }
	public bool IsNonStock { get; set; }

	public bool HasSerialNumbers { get; set; }
	public bool HasExpiryDate { get; set; }
	public bool ReservesByFactor { get; set; }
	public bool HoldsOnReceipt { get; set; }
	public bool HoldsOnIssue { get; set; }

	public string TechnicalSpec { get; set; } = string.Empty;
	public Guid? MakerId { get; set; }
	public string OtherSpec { get; set; } = string.Empty;
	public decimal? Length { get; set; }
	public decimal? Width { get; set; }
	public decimal? Height { get; set; }
	public decimal? Weight { get; set; }
	public string Extra1 { get; set; } = string.Empty;
	public string Extra2 { get; set; } = string.Empty;
	public string Description { get; set; } = string.Empty;

	/// <summary>Attributes and combinations, as <see cref="InventoryGoodsVariants"/> writes them.</summary>
	public string Variants { get; set; } = string.Empty;

	/// <summary>Further units, warehouses, factors and policy, as <see cref="InventoryGoodsStock"/> writes them.</summary>
	public string Stock { get; set; } = string.Empty;

	public InventoryGoodsStatus Status { get; set; }
	public string StatusReason { get; set; } = string.Empty;

	/// <summary>Deleted in this period only; the row stays so that the deletion is not inherited back.</summary>
	public bool IsRemoved { get; set; }

	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
	public DateTime UpdatedAtUtc { get; set; }
	public Guid UpdatedByUserId { get; set; }
	public byte[] RowVersion { get; set; } = [];
}

/// <summary>One entry of a user-kept list the goods form picks from. It belongs to the company, not to a period.</summary>
public sealed class InventoryGoodsLookup : Seedwork.Entity
{
	public void SetId(Guid id) => Id = id;

	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public InventoryGoodsLookupKind Kind { get; set; }
	public string Title { get; set; } = string.Empty;
	public string NormalizedTitle { get; set; } = string.Empty;

	/// <summary>A barcode pattern, as <see cref="InventoryBarcodePattern"/> writes it; empty for other lists.</summary>
	public string Definition { get; set; } = string.Empty;

	public bool IsActive { get; set; }
	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
	public DateTime UpdatedAtUtc { get; set; }
	public Guid UpdatedByUserId { get; set; }
	public byte[] RowVersion { get; set; } = [];
}

public enum InventoryGoodsKind
{
	Goods = 0,
	Service = 1,
}

public enum InventoryValuationMethod
{
	Average = 0,
	FirstInFirstOut = 1,
	SpecificIdentification = 2,
	Standard = 3,
}

public enum InventoryReserveLevel
{
	Warehouse = 0,
	StorageCenter = 1,
	None = 2,
}

public enum InventoryGoodsStatus
{
	Active = 0,
	Suspended = 1,
	Inactive = 2,
}

public enum InventoryGoodsLookupKind
{
	Nature = 0,
	TaxGroup = 1,
	ValueClass = 2,
	Maker = 3,
	ControlFactor = 4,
	BarcodePattern = 5,
	Currency = 6,
	Grouping = 7,
}
