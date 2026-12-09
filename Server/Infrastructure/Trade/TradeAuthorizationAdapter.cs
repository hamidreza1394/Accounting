using Faranou.Modules.Trade.Application.Authorization;
using Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Trade;

/// <summary>
/// Enforces Trade permissions through the existing company-role permission catalog and the
/// already-validated Core work context. It deliberately owns no period or permission storage.
/// </summary>
public sealed class TradeAuthorizationAdapter(
    Data.DatabaseContext databaseContext,
    CompanyAccessService companyAccessService,
    WorkContextService workContextService,
    IHttpContextAccessor httpContextAccessor) : ITradeAuthorization
{
    private const string TradePermissionPrefix = "trade.";
    // A private object key (not a string) so no other code can read or overwrite the resolved context.
    private static readonly object ResolvedContextItemKey = new();
    // A separate private key for the company-scoped context, so one kind of context never authorizes the other.
    private static readonly object ResolvedCompanyContextItemKey = new();

    public async Task<TradeAccessContext?> ResolveCurrentContextAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty)
        {
            return null;
        }

        var httpContext = GetAuthenticatedContext(userId);
        var sessionId = WorkContextCookie.GetSessionId(httpContext?.User);
        if (httpContext is null || sessionId is null)
        {
            return null;
        }

        var current = await workContextService.GetCurrentAsync(
            httpContext, userId, sessionId.Value, cancellationToken);
        // Trade ownership needs a real tenant (D-120). A company that has none yet (pre D-092 backfill) is denied:
        // the company id is never used in place of the tenant id.
        if (current?.Company.TenantId is not { } tenantId)
        {
            return null;
        }

        // Trade is Company-only (D-059/D-141): the scope-kind veto applies before any permission is evaluated,
        // so no role permission or entitlement can open Trade for a non-Company scope.
        if (!OwnershipScope.FromVerifiedContext(current).AllowsTrade)
        {
            return null;
        }

        var resolved = new TradeAccessContext(
            userId, tenantId, current.Company.CompanyId, current.FiscalPeriod.Id, current.AllowsWrites);
        httpContext.Items[ResolvedContextItemKey] = resolved;
        return resolved;
    }

    public async Task<TradeCompanyAccessContext?> ResolveCurrentCompanyContextAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty)
        {
            return null;
        }

        var httpContext = GetAuthenticatedContext(userId);
        var sessionId = WorkContextCookie.GetSessionId(httpContext?.User);
        if (httpContext is null || sessionId is null)
        {
            return null;
        }

        var current = await workContextService.GetCurrentAsync(
            httpContext, userId, sessionId.Value, cancellationToken);
        if (current?.Company.TenantId is not { } tenantId)
        {
            return null;
        }

        // Trade is Company-only (D-059/D-141): the scope-kind veto applies before any permission is evaluated,
        // so no role permission or entitlement can open Trade for a non-Company scope.
        if (!OwnershipScope.FromVerifiedContext(current).AllowsTrade)
        {
            return null;
        }

        // Both identifiers come from the verified work context, each from its own property.
        var resolved = new TradeCompanyAccessContext(userId, tenantId, current.Company.CompanyId);
        httpContext.Items[ResolvedCompanyContextItemKey] = resolved;
        return resolved;
    }

    public async Task<bool> HasCompanyPermissionAsync(
        TradeCompanyAccessContext context,
        string permissionCode,
        TradeAccessIntent accessIntent,
        CancellationToken cancellationToken = default)
    {
        if (!IsResolvedCompanyContextInThisRequest(context) ||
            !IsValidRequest(context.UserId, permissionCode, accessIntent))
        {
            return false;
        }

        return await companyAccessService.HasPermissionAsync(
            context.UserId, context.CompanyId, permissionCode, cancellationToken);
    }

    public async Task<bool> HasPermissionAsync(
        TradeAccessContext context,
        string permissionCode,
        TradeAccessIntent accessIntent,
        CancellationToken cancellationToken = default,
        bool periodIndependent = false)
    {
        if (!IsResolvedInThisRequest(context) ||
            !IsValidRequest(context.UserId, permissionCode, accessIntent) ||
            (accessIntent == TradeAccessIntent.Write && !context.AllowsWrites && !periodIndependent))
        {
            return false;
        }

        return await companyAccessService.HasPermissionAsync(
            context.UserId, context.CompanyId, permissionCode, cancellationToken);
    }

    public async Task<IReadOnlyList<string>> GetGrantedTradePermissionsAsync(
        TradeAccessContext context,
        CancellationToken cancellationToken = default)
    {
        if (!IsResolvedInThisRequest(context))
        {
            return [];
        }

        return await companyAccessService.GetGrantedPermissionCodesAsync(
            context.UserId, context.CompanyId, TradePermissionPrefix, cancellationToken);
    }

    private bool IsResolvedInThisRequest(TradeAccessContext? context)
    {
        return context is not null &&
            httpContextAccessor.HttpContext?.Items.TryGetValue(ResolvedContextItemKey, out var stored) == true &&
            ReferenceEquals(stored, context);
    }

    private bool IsResolvedCompanyContextInThisRequest(TradeCompanyAccessContext? context)
    {
        return context is not null &&
            httpContextAccessor.HttpContext?.Items.TryGetValue(ResolvedCompanyContextItemKey, out var stored) == true &&
            ReferenceEquals(stored, context);
    }

    public async Task<bool> HasPermissionForAllCompanyPeriodsAsync(
        Guid userId,
        IReadOnlyCollection<TradePeriodScope> scopes,
        string permissionCode,
        TradeAccessIntent accessIntent,
        CancellationToken cancellationToken = default)
    {
        if (!IsValidRequest(userId, permissionCode, accessIntent) ||
            scopes is null ||
            scopes.Count == 0)
        {
            return false;
        }

        var requestedScopes = scopes.Distinct().ToArray();
        if (requestedScopes.Any(scope =>
                scope is null || scope.CompanyId == Guid.Empty || scope.FiscalPeriodId == Guid.Empty))
        {
            return false;
        }

        var httpContext = GetAuthenticatedContext(userId);
        if (httpContext is null || WorkContextCookie.GetSessionId(httpContext.User) is null)
        {
            return false;
        }

        var companyIds = requestedScopes.Select(scope => scope.CompanyId).Distinct().ToArray();
        var periodIds = requestedScopes.Select(scope => scope.FiscalPeriodId).Distinct().ToArray();

        var grantedCompanies = await companyAccessService.GetCompaniesWithPermissionAsync(
            userId, companyIds, permissionCode, cancellationToken);

        if (companyIds.Any(companyId => !grantedCompanies.Contains(companyId)))
        {
            return false;
        }

		// IDs are queried only within the companies for which the role permission was verified.
        // Pair matching below prevents a valid period ID from being replayed under another company.
        var periods = await databaseContext.FiscalPeriods
            .AsNoTracking()
            .Where(period => companyIds.Contains(period.CompanyId) && periodIds.Contains(period.Id))
            .Select(period => new { period.Id, period.CompanyId, period.Status })
            .ToListAsync(cancellationToken);

        return requestedScopes.All(scope =>
        {
            var period = periods.FirstOrDefault(item =>
                item.Id == scope.FiscalPeriodId && item.CompanyId == scope.CompanyId);

            if (period is null || !FiscalPeriodSelectionPolicy.IsSelectable(period.Status))
            {
                return false;
            }

            return accessIntent != TradeAccessIntent.Write ||
                FiscalPeriodSelectionPolicy.GetAccessMode(period.Status) == WorkAccessMode.ReadWrite;
        });
    }

    private HttpContext? GetAuthenticatedContext(Guid requestedUserId)
    {
        var httpContext = httpContextAccessor.HttpContext;
        var authenticatedUserId = CompanyAccessService.GetUserId(httpContext?.User);

        return authenticatedUserId == requestedUserId ? httpContext : null;
    }

    private static bool IsValidRequest(
        Guid userId,
        string permissionCode,
        TradeAccessIntent accessIntent)
    {
        return userId != Guid.Empty &&
            !string.IsNullOrWhiteSpace(permissionCode) &&
            accessIntent is TradeAccessIntent.Read or TradeAccessIntent.Write &&
            TradePermissionCodes.IsAccessIntentCompatible(permissionCode, accessIntent);
    }
}
