namespace Domain;

/// <summary>
/// What a warehouse was in one fiscal year (D-179). The warehouse itself is the company-wide identity; each year keeps
/// its own values, and the values of a closed year never change (the database trigger refuses it).
/// </summary>
public sealed class WarehousePeriodSettings : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid FiscalPeriodId { get; set; }
	public Guid WarehouseId { get; set; }
	public string Code { get; set; } = string.Empty;
	public string Name { get; set; } = string.Empty;
	public string NormalizedName { get; set; } = string.Empty;
	public WarehouseStatus Status { get; set; }
	public string StatusReason { get; set; } = string.Empty;
	public WarehouseType Type { get; set; }
	public Guid? CustomTypeId { get; set; }

	/// <summary>The custom type title of that year; renaming a type later does not rewrite earlier years.</summary>
	public string CustomTypeTitle { get; set; } = string.Empty;
	public WarehouseStockControl StockControl { get; set; }
	public WarehouseNegativeStockPolicy NegativeStock { get; set; }
	public bool BlocksSales { get; set; }
	public string TafsiliCode { get; set; } = string.Empty;
	public string TafsiliTitle { get; set; } = string.Empty;

	/// <summary>Removed in this year: it neither blocks its code nor moves to the next year.</summary>
	public bool IsRemoved { get; set; }
	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
	public DateTime UpdatedAtUtc { get; set; }
	public Guid UpdatedByUserId { get; set; }
	public byte[] RowVersion { get; set; } = [];
}

/// <summary>The storage center of a warehouse in one fiscal year. No row means it has none that year.</summary>
public sealed class WarehouseCenterPeriodAssignment : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid FiscalPeriodId { get; set; }
	public Guid WarehouseId { get; set; }
	public Guid StorageCenterId { get; set; }
}

/// <summary>A product kept in a warehouse in one fiscal year (D-090: no foreign key to the Trade product).</summary>
public sealed class WarehouseItemPeriodSettings : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid FiscalPeriodId { get; set; }
	public Guid WarehouseId { get; set; }
	public Guid ProductId { get; set; }
	public string Location { get; set; } = string.Empty;
	public decimal? MinQuantity { get; set; }
	public decimal? MaxQuantity { get; set; }
}

/// <summary>A dock of a center serving a warehouse in one fiscal year.</summary>
public sealed class StorageCenterDockWarehousePeriodLink : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid FiscalPeriodId { get; set; }
	public Guid WarehouseId { get; set; }
	public Guid StorageCenterId { get; set; }
	public Guid DockId { get; set; }
}
