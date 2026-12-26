using System.Security.Claims;
using Infrastructure.Access;
using Infrastructure.Security;
using Infrastructure.Tenancy;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Server.Api;

public sealed record UpdateCompanyModuleActivationRequest(
    bool IsEnabled,
    string? RowVersion = null,
    string? ChangeReason = null);

public sealed record CompanyModuleStateResponse(
    string SubsystemCode,
    string Title,
    string EntitlementScope,
    bool IsLicenseEntitled,
    string? LicenseDenyCode,
    bool IsActivatedInCompany,
    bool IsEffectivelyEnabled,
    string? Source,
    DateTime? UpdatedAtUtc,
    Guid? UpdatedByUserId,
    string? ChangeReason,
    string? RowVersion,
    // D-169: effective Development runtime access, separate from the persisted activation
    // (IsActivatedInCompany) and license-effective enablement (IsEffectivelyEnabled) above.
    bool IsDevelopmentBypassAccessible = false);

public sealed record CompanyModulesOverviewResponse(
    Guid CompanyId,
    Guid? TenantId,
    string? CompanyReference,
    bool LicenseUsable,
    string? LicenseStatus,
    string? LicenseErrorCode,
    IReadOnlyList<CompanyModuleStateResponse> Modules,
    // D-169: LicenseUsable above stays the actual license result; this flag says only whether
    // effective Development runtime access is open on this host.
    bool DevelopmentTestBypassEnabled = false);

/// <summary>
/// Company-scoped administration endpoints for viewing and toggling per-company module activations
/// bounded by the installation's validated license ceiling.
/// </summary>
public static class CompanyModuleAdministrationEndpoints
{
    public static RouteGroupBuilder MapCompanyModuleAdministrationEndpoints(this RouteGroupBuilder api)
    {
        var modules = api.MapGroup("/admin/companies/{companyId:guid}/modules")
            .RequireAuthorization(policy => policy.RequireClaim(
                CompanyAccessService.AccountKindClaimType,
                CompanyAccessService.UserAccountKind))
            .RequireRateLimiting(RateLimitingPolicies.ApiSensitivePolicy);

        modules.MapGet("", GetCompanyModulesAsync);
        modules.MapPut("/{subsystemCode}", UpdateCompanyModuleAsync);

        return modules;
    }

    public static async Task<IResult> GetCompanyModulesAsync(
        Guid companyId,
        HttpContext httpContext,
        ClaimsPrincipal principal,
        Data.DatabaseContext database,
        [FromServices] CompanyAccessService companyAccess,
        [FromServices] CompanyModuleActivationService moduleService,
        [FromServices] TrustedTenantResolver? tenantResolver = null,
        CancellationToken cancellationToken = default)
    {
        SetNoStore(httpContext);

        var (tenantFailure, requiredTenantId) = await ResolveRequiredTenantAsync(
            httpContext, tenantResolver, cancellationToken);
        if (tenantFailure is not null)
            return tenantFailure;

        var (authFailure, scope) = await AuthorizeCompanyModuleScopeAsync(
            database,
            companyAccess,
            principal,
            companyId,
            CompanyRoleAdministrationEndpoints.ViewRolesPermission,
            cancellationToken);
        if (authFailure is not null)
            return authFailure;

        var result = await moduleService.GetCompanyModulesAsync(
            companyId, requiredTenantId, cancellationToken);
        if (result.Status == CompanyModuleQueryStatus.CompanyNotFound || result.Snapshot is null)
            return TypedResults.NotFound();

        if (scope!.IsInstallationAdministrator)
        {
            await InstallationAdminAudit.RecordAccessAsync(
                database,
                principal,
                AuthenticationService.GetAuditIP(httpContext.Connection.RemoteIpAddress?.ToString()),
                "CompanyModuleActivations",
                isSearch: false,
                filters: null,
                resultCount: result.Snapshot.Modules.Count,
                entityId: companyId.ToString("D"),
                cancellationToken,
                companyId: companyId);
        }

        return TypedResults.Ok(MapSnapshot(result.Snapshot));
    }

    public static async Task<IResult> UpdateCompanyModuleAsync(
        Guid companyId,
        string subsystemCode,
        HttpContext httpContext,
        ClaimsPrincipal principal,
        [FromBody] UpdateCompanyModuleActivationRequest? request,
        [FromServices] IAntiforgery antiforgery,
        Data.DatabaseContext database,
        [FromServices] CompanyAccessService companyAccess,
        [FromServices] CompanyModuleActivationService moduleService,
        [FromServices] TrustedTenantResolver? tenantResolver = null,
        CancellationToken cancellationToken = default)
    {
        SetNoStore(httpContext);

        var (tenantFailure, requiredTenantId) = await ResolveRequiredTenantAsync(
            httpContext, tenantResolver, cancellationToken);
        if (tenantFailure is not null)
            return tenantFailure;

        var (authFailure, scope) = await AuthorizeCompanyModuleScopeAsync(
            database,
            companyAccess,
            principal,
            companyId,
            CompanyRoleAdministrationEndpoints.UpdateRolesPermission,
            cancellationToken);
        if (authFailure is not null)
            return authFailure;

        if (!await antiforgery.IsRequestValidAsync(httpContext))
            return TypedResults.Problem(title: "درخواست نامعتبر است.", statusCode: StatusCodes.Status400BadRequest);

        if (request is null)
            return TypedResults.BadRequest(new { error = "بدنه درخواست الزامی است.", code = "request_body_required" });

        var mutation = await moduleService.SetModuleActivationAsync(
            new SetCompanyModuleActivationCommand(
                companyId,
                requiredTenantId,
                subsystemCode,
                request.IsEnabled,
                request.RowVersion,
                request.ChangeReason,
                scope!.UserId,
                scope.IsInstallationAdministrator,
                httpContext.Connection.RemoteIpAddress?.ToString()),
            cancellationToken);

        return mutation.Status switch
        {
            CompanyModuleMutationStatus.Succeeded => TypedResults.Ok(MapItem(mutation.Module!)),
            CompanyModuleMutationStatus.CompanyNotFound => TypedResults.NotFound(),
            CompanyModuleMutationStatus.InvalidSubsystemCode
                or CompanyModuleMutationStatus.InvalidChangeReason
                or CompanyModuleMutationStatus.InvalidRowVersion =>
                TypedResults.BadRequest(new { error = mutation.ErrorMessage, code = mutation.ErrorCode }),
            CompanyModuleMutationStatus.DeniedByLicenseCeiling =>
                TypedResults.Json(
                    new { error = mutation.ErrorMessage, code = mutation.ErrorCode },
                    statusCode: StatusCodes.Status403Forbidden),
            CompanyModuleMutationStatus.ConcurrencyConflict =>
                TypedResults.Conflict(new { error = mutation.ErrorMessage, code = mutation.ErrorCode }),
            _ => TypedResults.StatusCode(StatusCodes.Status500InternalServerError),
        };
    }

    private static async Task<(IResult? Failure, Guid? RequiredTenantId)> ResolveRequiredTenantAsync(
        HttpContext httpContext,
        TrustedTenantResolver? tenantResolver,
        CancellationToken cancellationToken)
    {
        if (tenantResolver is null)
            return (null, null);

        var resolved = await tenantResolver.ResolveAsync(httpContext, cancellationToken);
        return resolved.Outcome switch
        {
            TenantResolutionOutcome.NotConfigured => (null, null),
            TenantResolutionOutcome.Resolved => (null, resolved.TenantId),
            _ => (TypedResults.NotFound(), null),
        };
    }

    private static async Task<(IResult? Failure, ActorScope? Scope)> AuthorizeCompanyModuleScopeAsync(
        Data.DatabaseContext database,
        CompanyAccessService companyAccess,
        ClaimsPrincipal principal,
        Guid companyId,
        string permissionCode,
        CancellationToken cancellationToken)
    {
        var userId = CompanyAccessService.GetUserId(principal);
        if (userId is null)
            return (TypedResults.Unauthorized(), null);

        if (await UserAdministrationEndpoints.IsInstallationAdministratorAsync(
                userId.Value, database, cancellationToken))
        {
            return (null, new ActorScope(userId.Value, true));
        }

        var access = await companyAccess.FindAccessibleCompanyAsync(userId.Value, companyId, cancellationToken);
        if (access is null)
            return (TypedResults.NotFound(), null);

        if (!await companyAccess.HasPermissionAsync(userId.Value, companyId, permissionCode, cancellationToken))
        {
            return (TypedResults.Json(
                new { error = "شما مجاز به این عملیات در این شرکت نیستید.", code = "permission_denied" },
                statusCode: StatusCodes.Status403Forbidden), null);
        }

        return (null, new ActorScope(userId.Value, false));
    }

    private static CompanyModulesOverviewResponse MapSnapshot(CompanyModulesSnapshot snapshot) =>
        new(
            snapshot.CompanyId,
            snapshot.TenantId,
            snapshot.CompanyReference,
            snapshot.LicenseUsable,
            snapshot.LicenseStatus,
            snapshot.LicenseErrorCode,
            snapshot.Modules.Select(MapItem).ToArray(),
            snapshot.DevelopmentTestBypassEnabled);

    private static CompanyModuleStateResponse MapItem(CompanyModuleStateItem item) =>
        new(
            item.SubsystemCode,
            item.Title,
            item.EntitlementScope,
            item.IsLicenseEntitled,
            item.LicenseDenyCode,
            item.IsActivatedInCompany,
            item.IsEffectivelyEnabled,
            item.Source,
            item.UpdatedAtUtc,
            item.UpdatedByUserId,
            item.ChangeReason,
            item.RowVersion,
            item.IsDevelopmentBypassAccessible);

    private static void SetNoStore(HttpContext httpContext)
    {
        httpContext.Response.Headers.CacheControl = "no-store";
    }

    private sealed record ActorScope(Guid UserId, bool IsInstallationAdministrator);
}
