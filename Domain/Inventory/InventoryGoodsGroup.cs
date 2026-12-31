namespace Domain;

/// <summary>
/// A group of the layered goods coding (main group, sub group, class …) in one fiscal period (D-182). Links use
/// <see cref="StableKey"/>, which is the same in every period, so a change of code never breaks them.
/// </summary>
public sealed class InventoryGoodsGroup : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid FiscalPeriodId { get; set; }
	public Guid StableKey { get; set; }

	/// <summary>The stable key of the group one layer up; <see cref="Guid.Empty"/> in the first layer.</summary>
	public Guid ParentKey { get; set; }

	/// <summary>Zero-based coding layer of the group.</summary>
	public int Level { get; set; }
	public string Code { get; set; } = string.Empty;

	/// <summary>The code while the group exists, so codes stay unique per parent; freed when it is removed.</summary>
	public string CodeKey { get; set; } = string.Empty;
	public string Title { get; set; } = string.Empty;
	public string NormalizedTitle { get; set; } = string.Empty;
	public string LatinTitle { get; set; } = string.Empty;

	/// <summary>Goods are defined directly under this group and it has no sub groups.</summary>
	public bool IsLastLayer { get; set; }

	/// <summary>The user said it will have sub groups, so having none does not make it a last layer again.</summary>
	public bool KeepsSubGroups { get; set; }
	public bool IsActive { get; set; }

	/// <summary>Deleted in this period. The row stays, so an earlier period does not bring the group back.</summary>
	public bool IsRemoved { get; set; }
	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
	public DateTime UpdatedAtUtc { get; set; }
	public Guid UpdatedByUserId { get; set; }
	public byte[] RowVersion { get; set; } = [];
}
