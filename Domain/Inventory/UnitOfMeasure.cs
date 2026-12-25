namespace Domain;

// The zero value of each enum is the default.
public enum UnitOfMeasureStatus
{
	Active = 0,
	Suspended = 1,
	Inactive = 2,
}

/// <summary>What a unit measures.</summary>
public enum UnitOfMeasureDimension
{
	Count = 0,
	Weight = 1,
	Volume = 2,
	Length = 3,
	Time = 4,
	Energy = 5,
	Temperature = 6,
	Pressure = 7,
	Frequency = 8,
}

/// <summary>A unit goods are counted or measured in, defined per company and fiscal period.</summary>
public sealed class UnitOfMeasure : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid FiscalPeriodId { get; set; }

	/// <summary>A running number inside the company and period, given by the server.</summary>
	public int Code { get; set; }
	public string Name { get; set; } = string.Empty;
	public string NormalizedName { get; set; } = string.Empty;
	public string ShortName { get; set; } = string.Empty;
	public UnitOfMeasureDimension Dimension { get; set; }
	public UnitOfMeasureStatus Status { get; set; }
	public string StatusReason { get; set; } = string.Empty;
	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
	public DateTime UpdatedAtUtc { get; set; }
	public Guid UpdatedByUserId { get; set; }
	public byte[] RowVersion { get; set; } = [];
}

public sealed class UnitOfMeasureNote : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid UnitOfMeasureId { get; set; }
	public string Title { get; set; } = string.Empty;
	public string Text { get; set; } = string.Empty;
	public bool IsPinned { get; set; }
	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
}

/// <summary>A line of the conversation about a unit; once sent it is never changed.</summary>
public sealed class UnitOfMeasureMessage : Seedwork.Entity
{
	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid UnitOfMeasureId { get; set; }
	public string Text { get; set; } = string.Empty;
	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
}

public sealed class UnitOfMeasureAttachment : Seedwork.Entity
{
	/// <summary>Takes the id chosen for the upload, so a retry of the same upload is recognised.</summary>
	public void SetId(Guid id) => Id = id;

	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Guid UnitOfMeasureId { get; set; }
	public string FileName { get; set; } = string.Empty;
	public int Size { get; set; }
	public byte[] Content { get; set; } = [];
	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }
}
