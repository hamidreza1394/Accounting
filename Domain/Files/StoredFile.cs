namespace Domain;

/// <summary>
/// The description of one file kept outside the database (see the file store). The bytes are on disk under
/// <see cref="RelativePath"/>; this row is the only way to reach them, and it is always scoped by tenant and company.
/// </summary>
public sealed class StoredFile : Seedwork.Entity
{
	/// <summary>The id is also the name of the file on disk, so it is chosen before the file is written.</summary>
	public void SetId(Guid id) => Id = id;

	public Guid TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public string RelativePath { get; set; } = string.Empty;
	public string OriginalName { get; set; } = string.Empty;
	public string ContentType { get; set; } = string.Empty;
	public int Size { get; set; }
	public string Sha256 { get; set; } = string.Empty;
	public DateTime CreatedAtUtc { get; set; }
	public Guid CreatedByUserId { get; set; }

	/// <summary>Set when the last reference was removed; the file stays on disk until <see cref="PurgeAfterUtc"/>.</summary>
	public DateTime? DeletedAtUtc { get; set; }
	public DateTime? PurgeAfterUtc { get; set; }
}
