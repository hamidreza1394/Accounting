namespace Domain;

/// <summary>The kind of a tax identifier of goods and services; the zero value is the default.</summary>
public enum InventoryTaxIdKind
{
	PrivateDomestic = 0,
	PrivateImported = 1,
	PrivateService = 2,
	PublicDomestic = 3,
	PublicImported = 4,
	PublicService = 5,
}

public enum InventoryTaxIdStatus
{
	Active = 0,
	Suspended = 1,
	Inactive = 2,
}

/// <summary>
/// An official 13-digit tax identifier of a good or service, with its VAT rate and validity dates. It belongs to a
/// company, not to a fiscal period: the identifier is issued outside the books and keeps its meaning across years.
/// </summary>
public sealed class InventoryTaxId : Seedwork.Entity
{
	public const int CodeLength = 13;
	public const int MaxTitle = 300;
	public const int MaxReason = 500;

	/// <summary>Takes the id chosen by the client, so a create whose answer was lost is recognised when repeated.</summary>
	public void SetId(Guid id) => Id = id;

	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public string Code { get; set; } = string.Empty;
	public string Title { get; set; } = string.Empty;
	public InventoryTaxIdKind Kind { get; set; }

	/// <summary>Value added tax in percent, 0 to 100; zero means exempt.</summary>
	public decimal VatRate { get; set; }
	public InventoryTaxIdStatus Status { get; set; }
	public string StatusReason { get; set; } = string.Empty;
	public DateOnly? IssuedOn { get; set; }
	public DateOnly? EffectiveOn { get; set; }
	public DateOnly? ExpiresOn { get; set; }
	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
	public DateTime UpdatedAtUtc { get; set; }
	public Guid UpdatedByUserId { get; set; }
	public byte[] RowVersion { get; set; } = [];
}
