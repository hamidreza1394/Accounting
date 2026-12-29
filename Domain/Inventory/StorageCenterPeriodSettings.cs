namespace Domain;

/// <summary>
/// What a storage center was in one fiscal year. The center itself is the company-wide identity; each year keeps
/// its own values, and the values of a closed year never change (the database trigger refuses it).
/// </summary>
public sealed class StorageCenterPeriodSettings : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid FiscalPeriodId { get; set; }
	public Guid StorageCenterId { get; set; }
	public string Code { get; set; } = string.Empty;
	public string Name { get; set; } = string.Empty;
	public string NormalizedName { get; set; } = string.Empty;
	public StorageCenterStatus Status { get; set; } = StorageCenterStatus.Active;
	public string StatusReason { get; set; } = string.Empty;
	public Guid? RegionId { get; set; }

	/// <summary>The region title of that year; renaming a region later does not rewrite earlier years.</summary>
	public string RegionTitle { get; set; } = string.Empty;
	public string KeeperName { get; set; } = string.Empty;
	public string Phone { get; set; } = string.Empty;
	public string PostalCode { get; set; } = string.Empty;
	public string Address { get; set; } = string.Empty;
	public string TafsiliCode { get; set; } = string.Empty;
	public string TafsiliTitle { get; set; } = string.Empty;
	public string TafsiliSecondTitle { get; set; } = string.Empty;
	public string TafsiliClassification { get; set; } = string.Empty;
	public string TafsiliParentCode { get; set; } = string.Empty;
	public string TafsiliCurrency { get; set; } = string.Empty;

	/// <summary>Removed in this year: it neither blocks its code nor moves to the next year.</summary>
	public bool IsRemoved { get; set; }
	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
	public DateTime UpdatedAtUtc { get; set; }
	public Guid UpdatedByUserId { get; set; }
	public byte[] RowVersion { get; set; } = [];
}

/// <summary>A dock of a center in one fiscal year.</summary>
public sealed class StorageCenterDockPeriodSettings : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid FiscalPeriodId { get; set; }
	public Guid StorageCenterId { get; set; }
	public Guid DockId { get; set; }
	public string Name { get; set; } = string.Empty;
	public bool IsActive { get; set; } = true;
	public bool IsDefault { get; set; }
	public bool IsRemoved { get; set; }
	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
	public DateTime UpdatedAtUtc { get; set; }
	public Guid UpdatedByUserId { get; set; }
	public byte[] RowVersion { get; set; } = [];
}
