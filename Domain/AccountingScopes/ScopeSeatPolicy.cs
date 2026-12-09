namespace Domain;

/// <summary>
/// Port: how many active members a scope currently has. Interface only: the persistence PR (D-141 M1/M2) supplies
/// the implementation over scope-owned memberships. The scope is identified by its binding, never by a client id.
/// </summary>
public interface IScopeMembershipCounter
{
	Task<int> CountActiveMembersAsync(AccountingScopeBinding scope, CancellationToken cancellationToken = default);
}

/// <summary>Result of one seat decision. A denial always carries a stable <see cref="DenyCode"/>.</summary>
public sealed record ScopeSeatDecision(bool Allowed, string? DenyCode, int? MaxUsers, int ActiveUsers)
{
	public static ScopeSeatDecision Allow(int maxUsers, int activeUsers) => new(true, null, maxUsers, activeUsers);

	public static ScopeSeatDecision Deny(string code, int? maxUsers, int activeUsers) => new(false, code, maxUsers, activeUsers);
}

/// <summary>
/// Seat cap (MaxUsers) of one scope, taken from the signed allocation of the validated license (block-new, like the
/// Company seat policy). The cap is per scope; no Subject-wide pool exists (OD-35 is open). MaxConcurrentSessions is
/// independent (D-133) and never consulted here.
/// </summary>
public static class ScopeSeatPolicy
{
	public const string CapacityExceeded = "scope_seat_capacity_exceeded";
	public const string LimitInvalid = "scope_seat_limit_invalid";
	public const string CountInvalid = "scope_seat_count_invalid";

	/// <summary>Pure decision: one more member is allowed only while <paramref name="activeUsers"/> is below the cap.</summary>
	public static ScopeSeatDecision Decide(int maxUsers, int activeUsers)
	{
		if (maxUsers < 1)
			return ScopeSeatDecision.Deny(LimitInvalid, maxUsers, activeUsers);

		if (activeUsers < 0)
			return ScopeSeatDecision.Deny(CountInvalid, maxUsers, activeUsers);

		return activeUsers >= maxUsers
			? ScopeSeatDecision.Deny(CapacityExceeded, maxUsers, activeUsers)
			: ScopeSeatDecision.Allow(maxUsers, activeUsers);
	}

	/// <summary>Same decision over the count supplied by the port. The count is read only when the cap itself is valid.</summary>
	public static async Task<ScopeSeatDecision> DecideAsync(
		AccountingScopeBinding scope,
		int maxUsers,
		IScopeMembershipCounter counter,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(scope);
		ArgumentNullException.ThrowIfNull(counter);

		if (maxUsers < 1)
			return ScopeSeatDecision.Deny(LimitInvalid, maxUsers, 0);

		var active = await counter.CountActiveMembersAsync(scope, cancellationToken).ConfigureAwait(false);
		return Decide(maxUsers, active);
	}
}
