namespace Domain;

/// <summary>A scope as persisted: the immutable binding plus the Installation and Tenant that own it.</summary>
public sealed record StoredAccountingScope(AccountingScopeBinding Binding, string InstallationId, Guid TenantId);

public enum ScopeBindOutcome
{
	/// <summary>A new scope row was created.</summary>
	Created = 1,

	/// <summary>The identical (ScopeReference, SubjectReference, InstallationId) already existed: no change.</summary>
	AlreadyBound = 2,

	/// <summary>A different binding already owns the reference: nothing was written.</summary>
	Conflict = 3,
}

public sealed record ScopeBindResult(ScopeBindOutcome Outcome, string? ErrorCode)
{
	public static ScopeBindResult Created() => new(ScopeBindOutcome.Created, null);

	public static ScopeBindResult AlreadyBound() => new(ScopeBindOutcome.AlreadyBound, null);

	public static ScopeBindResult Conflict() => new(ScopeBindOutcome.Conflict, ScopeBindingGuard.ConflictCode);
}

/// <summary>
/// PORT (design only, D-141 A2): persistence of accounting scopes. NO implementation exists in this branch and none
/// may touch tables until the owner approves migrations M1/M2.
/// <para>
/// Idempotency contract the persistence PR must implement:
/// (1) The same (ScopeReference, SubjectReference, InstallationId) always resolves to the same single scope row
///     (<see cref="ScopeBindOutcome.AlreadyBound"/>), however many times install/amendment/retry runs.
/// (2) A request with the same ScopeReference but another SubjectReference, Kind, Installation or Tenant is
///     <see cref="ScopeBindOutcome.Conflict"/> with <see cref="ScopeBindingGuard.ConflictCode"/> and writes nothing.
/// (3) Uniqueness is enforced by the database (unique index on ScopeReference), so two concurrent installs cannot
///     create two rows; the loser observes AlreadyBound or Conflict, never an exception to the caller.
/// (4) The Tenant id is server-resolved (D-087); an Individual scope without a Tenant is refused.
/// </para>
/// </summary>
public interface IAccountingScopeStore
{
	Task<StoredAccountingScope?> FindByReferenceAsync(string scopeReference, CancellationToken cancellationToken = default);

	Task<ScopeBindResult> TryBindAsync(StoredAccountingScope scope, CancellationToken cancellationToken = default);
}
