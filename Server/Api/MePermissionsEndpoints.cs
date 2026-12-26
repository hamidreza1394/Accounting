using System.Security.Claims;
using Infrastructure.Access;
using Infrastructure.Tenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Server.Api;

/// <summary>
/// Returns the effective permissions and active module states for the company selected in the
/// current protected work context. This endpoint is a UI hint; authorization and module
/// availability are enforced independently on every server operation across all three layers.
/// </summary>
public static class MePermissionsEndpoints
{
    public static IEndpointRouteBuilder MapMePermissionsEndpoints(this IEndpointRouteBuilder api)
    {
        api.MapGet("/me/permissions", GetPermissionsAsync)
            .RequireAuthorization(policy => policy.RequireClaim(
                CompanyAccessService.AccountKindClaimType,
                CompanyAccessService.UserAccountKind));

        return api;
    }

    public static async Task<IResult> GetPermissionsAsync(
        HttpContext httpContext,
        ClaimsPrincipal principal,
        [FromServices] Data.DatabaseContext database,
        [FromServices] CompanyAccessService companyAccess,
        [FromServices] WorkContextService workContextService,
        [FromServices] CompanyModuleActivationService moduleActivationService,
        [FromServices] TrustedTenantResolver? tenantResolver = null,
        CancellationToken cancellationToken = default)
    {
        httpContext.Response.Headers.CacheControl = "no-store";
        httpContext.Response.Headers.Pragma = "no-cache";

        Guid? requiredTenantId = null;
        if (tenantResolver is not null)
        {
            var tenantResolution = await tenantResolver.ResolveAsync(httpContext, cancellationToken);
            if (tenantResolution.Outcome == TenantResolutionOutcome.Unresolved)
                return TypedResults.NotFound();

            if (tenantResolution.Outcome == TenantResolutionOutcome.Resolved)
                requiredTenantId = tenantResolution.TenantId;
        }

        var userId = CompanyAccessService.GetUserId(principal);
        if (userId is null)
            return TypedResults.Unauthorized();

        // Re-read the account and its installation role on every request. Neither an old role
        // claim nor a client-supplied company identifier is an authorization source.
        var account = await database.Users
            .AsNoTracking()
            .Where(user => user.Id == userId.Value && user.IsActive)
            .Select(user => new
            {
                IsInstallationAdministrator = user.Role != null &&
                    user.Role.IsActive &&
                    user.Role.Name == Constants.Role.Admin,
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (account is null)
            return TypedResults.Unauthorized();

        var sessionId = WorkContextCookie.GetSessionId(principal);
        var current = sessionId is null
            ? null
            : await workContextService.GetCurrentAsync(
                httpContext, userId.Value, sessionId.Value, cancellationToken);

        if (current is null ||
            (requiredTenantId is not null && current.Company.TenantId != requiredTenantId))
        {
            return TypedResults.Ok(new MePermissionsResponse(
                account.IsInstallationAdministrator,
                null));
        }

        var moduleQuery = await moduleActivationService.GetCompanyModulesAsync(
            current.Company.CompanyId,
            requiredTenantId,
            cancellationToken);

        if (moduleQuery.Status != CompanyModuleQueryStatus.Succeeded || moduleQuery.Snapshot is null)
        {
            return TypedResults.Ok(new MePermissionsResponse(
                account.IsInstallationAdministrator,
                null));
        }

        var modules = moduleQuery.Snapshot.Modules
            .Select(module => new MeCompanyModuleStatusResponse(
                module.SubsystemCode,
                module.IsLicenseEntitled,
                module.IsActivatedInCompany,
                module.IsEffectivelyEnabled,
                module.IsDevelopmentBypassAccessible))
            .ToArray();

        // D-169: the UI hint follows effective runtime access — license-effective enablement OR
        // the separate Development bypass access — while each row above keeps reporting the
        // persisted activation and the actual entitlement truthfully.
        var enabledModules = modules
            .Where(module => module.IsEffectivelyEnabled || module.IsDevelopmentBypassAccessible)
            .Select(module => module.SubsystemCode)
            .Order(StringComparer.Ordinal)
            .ToArray();

        var grantedPermissionCodes = await companyAccess.GetGrantedPermissionCodesAsync(
            userId.Value, current.Company.CompanyId, cancellationToken);

        var effectivePermissionCodes = CompanyModulePermissionClassifier.FilterEffectivePermissions(
            grantedPermissionCodes,
            enabledModules.ToHashSet(StringComparer.Ordinal));

        return TypedResults.Ok(new MePermissionsResponse(
            account.IsInstallationAdministrator,
            new MeCompanyPermissionsResponse(
                current.Company.CompanyId,
                effectivePermissionCodes,
                enabledModules,
                modules)));
    }
}

public sealed record MePermissionsResponse(
    bool IsInstallationAdministrator,
    MeCompanyPermissionsResponse? Company);

public sealed record MeCompanyPermissionsResponse(
    Guid Id,
    IReadOnlyList<string> PermissionCodes,
    IReadOnlyList<string>? EnabledModules = null,
    IReadOnlyList<MeCompanyModuleStatusResponse>? Modules = null);

/// <summary>
/// Non-sensitive per-module projection for the active work-context company. Intentionally omits
/// administrative metadata (<c>UpdatedByUserId</c>, <c>ChangeReason</c>, <c>RowVersion</c>, <c>DenyCode</c>).
/// D-169: <see cref="IsDevelopmentBypassAccessible"/> is effective Development runtime access,
/// separate from persisted activation (<see cref="IsActivatedInCompany"/>) and license-effective
/// enablement (<see cref="IsEffectivelyEnabled"/>).
/// </summary>
public sealed record MeCompanyModuleStatusResponse(
    string SubsystemCode,
    bool IsLicenseEntitled,
    bool IsActivatedInCompany,
    bool IsEffectivelyEnabled,
    bool IsDevelopmentBypassAccessible = false);
