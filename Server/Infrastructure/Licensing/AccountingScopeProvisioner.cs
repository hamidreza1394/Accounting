using Domain;

namespace Infrastructure.Licensing;

/// <summary>Result of provisioning one scope. <see cref="ErrorCode"/> is stable (<c>scope_binding_conflict</c> for any rebind).</summary>
public sealed record ScopeProvisioningResult(ScopeBindOutcome Outcome, string? ErrorCode)
{
	public bool Succeeded => Outcome is ScopeBindOutcome.Created or ScopeBindOutcome.AlreadyBound;
}

/// <summary>
/// PORT (D-141 PR-5 reconciler target): turns a license-proven scope into a stored scope. The only accepted input is
/// a <see cref="ValidatedScopeLicense"/> (it cannot be built from a database row or client value) plus the
/// server-resolved Tenant. Same (ScopeReference, SubjectReference, InstallationId) is idempotent; any conflicting
/// rebind returns <c>scope_binding_conflict</c> and changes nothing. It is NOT registered in DI in this branch
/// because no <see cref="IAccountingScopeStore"/> implementation exists.
/// </summary>
public interface IAccountingScopeProvisioner
{
	Task<ScopeProvisioningResult> EnsureProvisionedAsync(
		ValidatedScopeLicense license, Guid tenantId, CancellationToken cancellationToken = default);
}

/// <summary>Storage-free implementation of the idempotency/conflict rules over <see cref="IAccountingScopeStore"/>.
/// The durable bind additionally enforces the current-InstallationIdentity invariant AT the store's write boundary
/// (<see cref="ScopeBindOutcome.IdentityNotCurrent"/>): this orchestrator never re-checks the identity itself and
/// therefore cannot introduce a gap between a check it owns and the stored binding.</summary>
public sealed class AccountingScopeProvisioner(IAccountingScopeStore store) : IAccountingScopeProvisioner
{
	public async Task<ScopeProvisioningResult> EnsureProvisionedAsync(
		ValidatedScopeLicense license, Guid tenantId, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(license);

		if (tenantId == Guid.Empty)
			return Conflict();

		var incoming = license.Binding;
		var collision = ScopeBindingGuard.EvaluateReferenceUniqueness(incoming, license.OtherKindReferences());
		if (!collision.Allowed)
			return Conflict();

		var existing = await store.FindByReferenceAsync(incoming.ScopeReference, cancellationToken).ConfigureAwait(false);
		if (existing is not null &&
			!string.Equals(existing.InstallationId, license.InstallationId, StringComparison.Ordinal))
			return Conflict();

		var decision = ScopeBindingGuard.EvaluateBinding(existing?.Binding, incoming, existing?.TenantId, tenantId);
		if (!decision.Allowed)
			return Conflict();

		if (decision.AlreadyBound)
			return new ScopeProvisioningResult(ScopeBindOutcome.AlreadyBound, null);

		var bound = await store.TryBindAsync(
			new StoredAccountingScope(incoming, license.InstallationId, tenantId), cancellationToken).ConfigureAwait(false);
		return new ScopeProvisioningResult(bound.Outcome, bound.ErrorCode);
	}

	private static ScopeProvisioningResult Conflict() =>
		new(ScopeBindOutcome.Conflict, ScopeBindingGuard.ConflictCode);
}
