namespace Domain;

/// <summary>
/// Persisted accounting scope (D-141 A2, owner-approved via the 2026-12-19 mission order): the owner of
/// accounting data. <see cref="AccountingScopeKind.Company"/> mirrors an existing Companies row by contract
/// (its ScopeReference is the CompanyReference of the signed provisioning mapping); <see cref="AccountingScopeKind.Individual"/>
/// has NO Companies row, a mandatory server-resolved TenantId (D-087) and the Vendor-signed opaque references.
/// A binding is immutable once stored — reference, subject and kind never change (<see cref="ScopeBindingGuard"/>);
/// the unique index on ScopeReference makes two concurrent installs resolve to one row.
/// </summary>
public sealed class AccountingScope : Seedwork.Entity
{
	public string ScopeReference { get; set; } = null!;

	public string SubjectReference { get; set; } = null!;

	public AccountingScopeKind Kind { get; set; }

	public string InstallationId { get; set; } = null!;

	public Guid TenantId { get; set; }

	public DateTime CreatedAtUtc { get; set; }

	public byte[] RowVersion { get; set; } = [];
}
