namespace Domain;

/// <summary>
/// Immutable fact "this opaque scope reference belongs to this license Subject and has this kind".
/// References are the Vendor-signed opaque values from the validated license payload; they are compared
/// ordinally and never trimmed or case-folded here. No client value may create a binding (D-013): the only
/// caller is the server code that derived the values from a signature-validated payload.
/// </summary>
public sealed record AccountingScopeBinding
{
	public AccountingScopeBinding(string scopeReference, string subjectReference, AccountingScopeKind kind)
	{
		if (string.IsNullOrWhiteSpace(scopeReference))
			throw new ArgumentException("A scope binding needs a scope reference.", nameof(scopeReference));

		if (string.IsNullOrWhiteSpace(subjectReference))
			throw new ArgumentException("A scope binding needs a subject reference.", nameof(subjectReference));

		if (!Enum.IsDefined(kind))
			throw new ArgumentOutOfRangeException(nameof(kind), "A scope binding needs a defined kind.");

		ScopeReference = scopeReference;
		SubjectReference = subjectReference;
		Kind = kind;
	}

	public string ScopeReference { get; }

	public string SubjectReference { get; }

	public AccountingScopeKind Kind { get; }
}
