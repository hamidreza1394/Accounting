namespace Domain;

/// <summary>
/// Trade is Company-only (D-059, D-141 item 4). This guard is a veto: it is combined with, and can never be
/// widened by, any generic entitlement, role permission or module activation. An Individual (or unknown) scope is
/// denied even when every other check says allowed.
/// </summary>
public static class TradeScopeGuard
{
	public const string DenyCode = "trade_requires_company_scope";

	public static bool IsTradeAllowed(AccountingScopeKind kind) => kind == AccountingScopeKind.Company;

	/// <summary>
	/// Final Trade decision: <paramref name="genericAllowed"/> (entitlement/permission/activation outcome) can only
	/// narrow the result, never override the kind veto.
	/// </summary>
	public static bool IsTradeAllowed(AccountingScopeKind kind, bool genericAllowed)
		=> genericAllowed && IsTradeAllowed(kind);
}
