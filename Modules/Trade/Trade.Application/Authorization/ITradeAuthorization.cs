namespace Faranou.Modules.Trade.Application.Authorization;

/// <summary>
/// Host-provided authorization port. The adapter must resolve active membership through
/// CompanyAccessService, validate the shared FiscalPeriod belongs to the company, and never
/// trust tenant/user identifiers supplied by an untrusted client.
/// </summary>
/// <remarks>
/// Period selection and period lifecycle are shared with Accounting through WorkContext and
/// FiscalPeriodSelectionPolicy. This port adds Trade operation permissions to that verified
/// context; it does not create a second period-access system. The adapter enforces WorkContext.AllowsWrites so a closed period cannot be modified even when a Trade write permission is granted, except operations explicitly marked period-independent (D-084, Party master data), which the gate alone may request.
/// </remarks>
public interface ITradeAuthorization
{
    /// <summary>
    /// Resolves the server-validated context of the current request (session, active membership and
    /// fiscal period are re-validated against the database). Returns null when the user is empty,
    /// is not the authenticated principal, has no sign-in session or has no valid context.
    /// The returned instance is the only one <see cref="HasPermissionAsync" /> and
    /// <see cref="GetGrantedTradePermissionsAsync" /> accept.
    /// </summary>
    Task<TradeAccessContext?> ResolveCurrentContextAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Fails closed unless <paramref name="context" /> is the exact instance resolved for this request,
    /// the permission matches the intent, a Write intent is allowed by the period, and the company role holds the permission.
    /// This is a user-permission check only; the commercial entitlement is checked by TradeAccessGate.
    /// <paramref name="periodIndependent" /> (default false) lets a Write intent skip the closed-period block; only the
    /// gate passes true, for operations that declare themselves company-scoped master data (D-063 item 3, D-119).
    /// </summary>
    Task<bool> HasPermissionAsync(
        TradeAccessContext context,
        string permissionCode,
        TradeAccessIntent accessIntent,
        CancellationToken cancellationToken = default,
        bool periodIndependent = false);

    /// <summary>
    /// Resolves the tenant and company of the current request for operations that belong to no fiscal period
    /// (N-5a-type). The same session, authenticated-user and active-membership checks apply as for
    /// <see cref="ResolveCurrentContextAsync" />; the pair comes from the server-side ownership of the verified
    /// work context. Returns null when the user is empty, is not the authenticated principal, has no sign-in
    /// session or has no valid context. The returned instance is the only one
    /// <see cref="HasCompanyPermissionAsync" /> accepts.
    /// </summary>
    Task<TradeCompanyAccessContext?> ResolveCurrentCompanyContextAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Fails closed unless <paramref name="context" /> is the exact instance resolved for this request, the
    /// permission matches the intent and the company role holds the permission. There is no period check.
    /// This is a user-permission check only; the commercial entitlement is checked by TradeAccessGate.
    /// </summary>
    Task<bool> HasCompanyPermissionAsync(
        TradeCompanyAccessContext context,
        string permissionCode,
        TradeAccessIntent accessIntent,
        CancellationToken cancellationToken = default);

    /// <summary>Granted <c>trade.*</c> codes of the resolved context; empty for a forged or foreign context.</summary>
    Task<IReadOnlyList<string>> GetGrantedTradePermissionsAsync(
        TradeAccessContext context,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// True only when every distinct company/period pair in the requested scope is authorized.
    /// Empty scopes fail closed; partial authorization is not a successful report scope.
    /// </summary>
    /// <remarks>
    /// NOT entitlement-aware: it checks user permission and period state only. It must not be
    /// exposed by any endpoint until an entitlement-aware multi-company path exists.
    /// </remarks>
    Task<bool> HasPermissionForAllCompanyPeriodsAsync(
        Guid userId,
        IReadOnlyCollection<TradePeriodScope> scopes,
        string permissionCode,
        TradeAccessIntent accessIntent,
        CancellationToken cancellationToken = default);
}
