namespace Domain;

/// <summary>Why a scope binding was refused. All of them surface as <see cref="ScopeBindingGuard.ConflictCode"/>.</summary>
public enum ScopeBindingConflictReason
{
	SubjectTransfer = 1,
	KindChange = 2,
	ReferenceUsedByOtherKind = 3,
	TenantMismatch = 4,
}

/// <summary>Outcome of a binding check. <see cref="AlreadyBound"/> means an identical binding exists (idempotent no-op).</summary>
public sealed record ScopeBindingDecision(bool Allowed, bool AlreadyBound, ScopeBindingConflictReason? Reason)
{
	public string? Code => Allowed ? null : ScopeBindingGuard.ConflictCode;

	public static ScopeBindingDecision New() => new(true, false, null);

	public static ScopeBindingDecision Existing() => new(true, true, null);

	public static ScopeBindingDecision Conflict(ScopeBindingConflictReason reason) => new(false, false, reason);
}

/// <summary>
/// Confused-deputy guard for scope bindings (D-141 item 4/6; pure, no storage). A scope reference, once bound, can
/// never be moved to another Subject, change kind, be reused as a Company reference of the same installation, or
/// appear under another Tenant. The only accepted repeat is the identical binding (idempotent provisioning).
/// Every uncertain input is a conflict (fail-closed).
/// </summary>
public static class ScopeBindingGuard
{
	/// <summary>Stable error code of every refused (re)binding.</summary>
	public const string ConflictCode = "scope_binding_conflict";

	/// <summary>
	/// Stable error code for a binding refused because the InstallationIdentity is no longer
	/// <see cref="InstallationIdentity.StateCurrent"/> at the durable write boundary (retired or
	/// reactivation required). Unlike a conflict, the same request CAN succeed later: only a valid,
	/// current identity can own a scope binding (re-activation makes the installation bindable again).
	/// </summary>
	public const string IdentityNotCurrentCode = "installation_identity_not_current";

	/// <summary>
	/// Decides whether <paramref name="incoming"/> may be bound given what is already stored for the same scope
	/// reference (<paramref name="existing"/>, null when none). Tenant ids come from the server (never the client);
	/// when both are known they must be equal.
	/// </summary>
	public static ScopeBindingDecision EvaluateBinding(
		AccountingScopeBinding? existing,
		AccountingScopeBinding incoming,
		Guid? existingTenantId = null,
		Guid? incomingTenantId = null)
	{
		ArgumentNullException.ThrowIfNull(incoming);

		if (existing is null)
			return ScopeBindingDecision.New();

		if (!string.Equals(existing.ScopeReference, incoming.ScopeReference, StringComparison.Ordinal))
			return ScopeBindingDecision.Conflict(ScopeBindingConflictReason.ReferenceUsedByOtherKind);

		if (existing.Kind != incoming.Kind)
			return ScopeBindingDecision.Conflict(ScopeBindingConflictReason.KindChange);

		if (!string.Equals(existing.SubjectReference, incoming.SubjectReference, StringComparison.Ordinal))
			return ScopeBindingDecision.Conflict(ScopeBindingConflictReason.SubjectTransfer);

		if (existingTenantId is { } stored && incomingTenantId is { } requested && stored != requested)
			return ScopeBindingDecision.Conflict(ScopeBindingConflictReason.TenantMismatch);

		return ScopeBindingDecision.Existing();
	}

	/// <summary>
	/// A scope reference must not collide (case-insensitively, like the payload validation) with any reference of
	/// another kind: Company references or Subject references of the same license.
	/// </summary>
	public static ScopeBindingDecision EvaluateReferenceUniqueness(
		AccountingScopeBinding incoming,
		IEnumerable<string?> otherKindReferences)
	{
		ArgumentNullException.ThrowIfNull(incoming);
		ArgumentNullException.ThrowIfNull(otherKindReferences);

		foreach (var other in otherKindReferences)
		{
			if (string.Equals(other, incoming.ScopeReference, StringComparison.OrdinalIgnoreCase))
				return ScopeBindingDecision.Conflict(ScopeBindingConflictReason.ReferenceUsedByOtherKind);
		}

		return ScopeBindingDecision.New();
	}
}
