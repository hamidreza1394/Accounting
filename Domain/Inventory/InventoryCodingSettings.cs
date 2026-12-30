namespace Domain;

/// <summary>
/// Item and warehouse coding settings of one company in one fiscal period (D-155). These are settings only:
/// items, warehouses and storage centres are defined in later phases.
/// </summary>
public sealed class InventoryCodingSettings : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid FiscalPeriodId { get; set; }

	/// <summary>One of <c>-</c>, <c>.</c>, <c>/</c> or empty.</summary>
	public string Separator { get; set; } = "-";
	public bool AutoCode { get; set; } = true;
	public bool ItemSerialEnabled { get; set; } = true;
	public InventoryCodeKind ItemSerialKind { get; set; } = InventoryCodeKind.Numeric;
	public int ItemSerialLength { get; set; } = 4;
	public int WarehouseCodeLength { get; set; } = 2;
	public int StorageCenterCodeLength { get; set; } = 2;

	public bool AllowManualCode { get; set; }
	public bool UniqueName { get; set; } = true;
	public bool UniqueLatinName { get; set; }
	public bool AllowRenameWithTransactions { get; set; } = true;
	public bool LastLayerOnly { get; set; } = true;

	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
	public DateTime UpdatedAtUtc { get; set; }
	public Guid UpdatedByUserId { get; set; }
	public byte[] RowVersion { get; set; } = [];

	public ICollection<InventoryCodingLayer> Layers { get; set; } = new List<InventoryCodingLayer>();
	public ICollection<InventoryAttributeDefinition> Attributes { get; set; } = new List<InventoryAttributeDefinition>();
}

public enum InventoryCodeKind
{
	Numeric = 1,
	Alpha = 2,
	AlphaNumeric = 3,
}

/// <summary>Ownership and ordering of the child rows of the settings.</summary>
public interface IInventorySettingsChild
{
	Guid Id { get; }
	Guid TenantId { get; set; }
	Guid CompanyId { get; set; }

	/// <summary>Identity of the row across fiscal periods; kept when settings are carried over.</summary>
	Guid StableKey { get; set; }
	int Ordinal { get; set; }
	string Title { get; set; }
}

public sealed class InventoryCodingLayer : Seedwork.Entity, IInventorySettingsChild
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid StableKey { get; set; }
	public int Ordinal { get; set; }
	public string Title { get; set; } = string.Empty;
	public Guid SettingsId { get; set; }
	public InventoryCodingSettings? Settings { get; set; }
	public InventoryCodeKind Kind { get; set; }
	public int Length { get; set; }
}

public sealed class InventoryAttributeDefinition : Seedwork.Entity, IInventorySettingsChild
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid StableKey { get; set; }
	public int Ordinal { get; set; }
	public string Title { get; set; } = string.Empty;
	public Guid SettingsId { get; set; }
	public InventoryCodingSettings? Settings { get; set; }
	public InventoryCodeKind Kind { get; set; }
	public int Length { get; set; }
	public bool IsTree { get; set; }
	public ICollection<InventoryAttributeValue> Values { get; set; } = new List<InventoryAttributeValue>();
	public ICollection<InventoryAttributeTreeLevel> Levels { get; set; } = new List<InventoryAttributeTreeLevel>();
}

public sealed class InventoryAttributeValue : Seedwork.Entity, IInventorySettingsChild
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid StableKey { get; set; }
	public int Ordinal { get; set; }
	public string Title { get; set; } = string.Empty;
	public Guid AttributeId { get; set; }
	public InventoryAttributeDefinition? Definition { get; set; }
	public string Code { get; set; } = string.Empty;

	/// <summary>The value one level up in a tree attribute; null at the first level and in a flat attribute.</summary>
	public Guid? ParentId { get; set; }
	public string LatinTitle { get; set; } = string.Empty;
	public string ExternalCode { get; set; } = string.Empty;
	public InventoryAttributeValueStatus Status { get; set; }

	/// <summary>A group only holds other values. The default (false) is a last-layer value that goods can use.</summary>
	public bool IsGroup { get; set; }

	/// <summary>The user marked it as a group by hand, so removing its last child does not turn it back.</summary>
	public bool GroupByUser { get; set; }
	public string Note { get; set; } = string.Empty;
}

public enum InventoryAttributeValueStatus
{
	Active = 0,
	Suspended = 1,
	Inactive = 2,
}

public sealed class InventoryAttributeTreeLevel : Seedwork.Entity, IInventorySettingsChild
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid StableKey { get; set; }
	public int Ordinal { get; set; }
	public string Title { get; set; } = string.Empty;
	public Guid AttributeId { get; set; }
	public InventoryAttributeDefinition? Definition { get; set; }
	public InventoryCodeKind Kind { get; set; }
	public int Length { get; set; }
}
