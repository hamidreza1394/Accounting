namespace Domain;

/// <summary>
/// The kind of an accounting scope, the owner of accounting data (D-141, proposed). Pure value: no table or EF
/// mapping exists yet. <c>0</c> is deliberately not a member, so a default or unmapped value is never a valid kind
/// and every guard fails closed on it.
/// </summary>
public enum AccountingScopeKind
{
	/// <summary>A legal/operating <see cref="Company"/> (the only kind that may use Trade, D-059).</summary>
	Company = 1,

	/// <summary>A real person working directly, without any Company (B10/OD-31). It is not a Tenant and not a Company.</summary>
	Individual = 2,
}
