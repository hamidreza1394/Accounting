using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Server.Api;

public sealed record RegisterTenantRequest(
    string Name,
    string CustomerReference,
    string? CanonicalHost,
    Guid? TenantId = null);

public sealed record TenantSummaryResponse(
    Guid Id,
    string Name,
    string? CustomerReference,
    string? CanonicalHost,
    bool IsActive,
    DateTime CreatedAtUtc,
    int CompanyCount);

/// <summary>
/// Explicit installation-operator Tenant registration and inspection endpoints (D-088, D-089).
/// Provisioning packages never auto-create a <see cref="Domain.Tenant" />; an operator registers
/// the Tenant explicitly before importing the customer's first provisioning package.
/// </summary>
public static class TenantAdministrationEndpoints
{
    public static RouteGroupBuilder MapTenantAdministrationEndpoints(this RouteGroupBuilder api)
    {
        var tenants = api.MapGroup("/admin/tenants");

        tenants.MapGet("", ListTenantsAsync)
            .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
        tenants.MapPost("", RegisterTenantAsync)
            .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);

        return tenants;
    }

    public static async Task<IResult> ListTenantsAsync(
        HttpContext httpContext,
        ClaimsPrincipal principal,
        Data.DatabaseContext database,
        CancellationToken cancellationToken)
    {
        var authFailure = await AuthorizeOperatorOrInstallationAdminAsync(principal, database, cancellationToken);
        if (authFailure is not null)
            return authFailure;

        var items = await database.Tenants
            .AsNoTracking()
            .OrderBy(tenant => tenant.Name)
            .ThenBy(tenant => tenant.Id)
            .Select(tenant => new TenantSummaryResponse(
                tenant.Id,
                tenant.Name,
                tenant.CustomerReference,
                tenant.CanonicalHost,
                tenant.IsActive,
                DateTime.SpecifyKind(tenant.CreatedAtUtc, DateTimeKind.Utc),
                tenant.Companies.Count))
            .ToListAsync(cancellationToken);

        await Infrastructure.Security.InstallationAdminAudit.RecordAccessAsync(
            database,
            principal,
            httpContext.Connection.RemoteIpAddress?.ToString(),
            "Tenant",
            isSearch: false,
            filters: null,
            resultCount: items.Count,
            entityId: null,
            cancellationToken);

        httpContext.Response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(items);
    }

    public static async Task<IResult> RegisterTenantAsync(
        HttpContext httpContext,
        ClaimsPrincipal principal,
        [FromBody] RegisterTenantRequest? request,
        [FromServices] IAntiforgery antiforgery,
        Data.DatabaseContext database,
        [FromServices] TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var authFailure = await AuthorizeOperatorOrInstallationAdminAsync(principal, database, cancellationToken);
        if (authFailure is not null)
            return authFailure;

        if (!await antiforgery.IsRequestValidAsync(httpContext))
            return TypedResults.Problem(title: "درخواست نامعتبر است.", statusCode: StatusCodes.Status400BadRequest);

        if (request is null ||
            string.IsNullOrWhiteSpace(request.Name) ||
            request.Name.Trim().Length > 200 ||
            string.IsNullOrWhiteSpace(request.CustomerReference) ||
            request.CustomerReference.Trim().Length > 128 ||
            request.CustomerReference.Any(char.IsControl))
        {
            return TypedResults.BadRequest(new { error = "نام مستأجر و شناسه مرجع مشتری الزامی و دارای محدودیت طول است." });
        }

        string? normalizedHost = null;
        if (!string.IsNullOrWhiteSpace(request.CanonicalHost))
        {
            normalizedHost = Infrastructure.Tenancy.TrustedTenantResolver.NormalizeHost(request.CanonicalHost);
            if (normalizedHost is null)
                return TypedResults.BadRequest(new { error = "دامنه متعارف مستأجر معتبر نیست." });
        }

        if (request.TenantId == Guid.Empty)
            return TypedResults.BadRequest(new { error = "شناسه مستأجر معتبر نیست." });

        var normalizedRef = request.CustomerReference.Trim();
        var duplicate = await database.Tenants.AsNoTracking().AnyAsync(tenant =>
            (request.TenantId.HasValue && tenant.Id == request.TenantId.Value) ||
            tenant.CustomerReference == normalizedRef ||
            (normalizedHost != null && tenant.CanonicalHost == normalizedHost),
            cancellationToken);
        if (duplicate)
            return TypedResults.Conflict(new { error = "مستأجر با این شناسه، مرجع مشتری یا دامنه قبلاً ثبت شده است." });

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var tenant = request.TenantId is { } explicitId
            ? new Domain.Tenant(explicitId)
            : new Domain.Tenant();
        tenant.Name = request.Name.Trim();
        tenant.CustomerReference = normalizedRef;
        tenant.CanonicalHost = normalizedHost;
        tenant.IsActive = true;
        tenant.CreatedAtUtc = now;

        var actorUserId = Infrastructure.Tenancy.CompanyAccessService.GetUserId(principal);
        database.Tenants.Add(tenant);
        database.SecurityAuditEvents.Add(new Domain.SecurityAuditEvent
        {
            UserId = actorUserId,
            TenantId = tenant.Id,
            CompanyId = null,
            EventType = "TenantRegistered",
            EntityType = "Tenant",
            EntityId = tenant.Id.ToString("D"),
            OccurredAtUtc = now,
            IpAddress = Infrastructure.Security.AuthenticationService.GetAuditIP(
                httpContext.Connection.RemoteIpAddress?.ToString()),
            CorrelationId = System.Diagnostics.Activity.Current?.Id,
            DetailsJson = JsonSerializer.Serialize(new
            {
                tenant.CustomerReference,
                tenant.CanonicalHost,
                actorKind = actorUserId.HasValue ? "InstallationAdministrator" : "Infrastructure",
            }),
        });

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            return TypedResults.Conflict(new { error = "مستأجر با این شناسه، مرجع مشتری یا دامنه قبلاً ثبت شده است." });
        }

        httpContext.Response.Headers.CacheControl = "no-store";
        return TypedResults.Created(
            $"/api/v1/admin/tenants/{tenant.Id:D}",
            new TenantSummaryResponse(
                tenant.Id,
                tenant.Name,
                tenant.CustomerReference,
                tenant.CanonicalHost,
                tenant.IsActive,
                DateTime.SpecifyKind(tenant.CreatedAtUtc, DateTimeKind.Utc),
                0));
    }

    private static async Task<IResult?> AuthorizeOperatorOrInstallationAdminAsync(
        ClaimsPrincipal principal,
        Data.DatabaseContext database,
        CancellationToken cancellationToken)
    {
        if (principal.Identity?.IsAuthenticated != true)
            return TypedResults.Unauthorized();

        var accountKind = principal.FindFirst(Infrastructure.Tenancy.CompanyAccessService.AccountKindClaimType)?.Value;
        if (string.Equals(accountKind, "Infrastructure", StringComparison.Ordinal))
            return null;

        var userId = Infrastructure.Tenancy.CompanyAccessService.GetUserId(principal);
        if (userId is null)
            return TypedResults.Forbid();

        var isAdmin = await UserAdministrationEndpoints.IsInstallationAdministratorAsync(
            userId.Value,
            database,
            cancellationToken);

        return isAdmin ? null : TypedResults.Forbid();
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: 2601 or 2627 };
}
