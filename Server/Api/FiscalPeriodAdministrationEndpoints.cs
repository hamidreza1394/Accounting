using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Domain;
using Infrastructure.Access;
using Infrastructure.FiscalPeriods;
using Infrastructure.Security;
using Infrastructure.Tenancy;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Server.Api.Inventory;

namespace Server.Api;

public sealed record CreateFiscalPeriodRequest(string? Title, DateOnly? StartDate, DateOnly? EndDate);

public sealed record FiscalPeriodItemResponse(Guid Id, string Title, DateOnly StartDate, DateOnly EndDate, string Status);

public sealed record FiscalPeriodListResponse(
    IReadOnlyList<FiscalPeriodItemResponse> Periods,
    bool CanCreate,
    bool CanClose);

/// <summary>
/// Creating and closing the fiscal years of a company (D-066: a <see cref="FiscalPeriod" /> is the fiscal year).
/// Both run under the locks of <see cref="FiscalPeriodLock" />, so no write of the company's period data is in
/// flight while they work. Reopening a closed period is not offered yet.
/// </summary>
public static class FiscalPeriodAdministrationEndpoints
{
    public const string ViewPermission = "fiscal.periods.view";
    public const string CreatePermission = "fiscal.periods.create";
    public const string ClosePermission = "fiscal.periods.close";

    private const int MaxTitleLength = 100;
    public const int MaxPeriodMonths = 24;

    public static RouteGroupBuilder MapFiscalPeriodAdministrationEndpoints(this RouteGroupBuilder api)
    {
        var periods = api.MapGroup("/admin/companies/{companyId:guid}/fiscal-periods")
            .RequireAuthorization(policy => policy.RequireClaim(
                CompanyAccessService.AccountKindClaimType,
                CompanyAccessService.UserAccountKind))
            .RequireRateLimiting(RateLimitingPolicies.ApiSensitivePolicy);
        periods.AddEndpointFilter(new FiscalPeriodProblemFilter());

        periods.MapGet("", ListAsync);
        periods.MapPost("", CreateAsync);
        periods.MapPost("/{periodId:guid}/close", CloseAsync);
        return periods;
    }

    public static async Task<IResult> ListAsync(
        Guid companyId,
        HttpContext httpContext,
        ClaimsPrincipal principal,
        Data.DatabaseContext database,
        [FromServices] CompanyAccessService companyAccess,
        [FromServices] TrustedTenantResolver? tenantResolver = null,
        CancellationToken cancellationToken = default)
    {
        httpContext.Response.Headers.CacheControl = "no-store";
        var (failure, actor) = await AuthorizeAsync(
            httpContext, principal, database, companyAccess, tenantResolver, companyId, ViewPermission, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        var periods = await database.FiscalPeriods.AsNoTracking()
            .Where(x => x.CompanyId == companyId)
            .OrderByDescending(x => x.StartDate)
            .ToListAsync(cancellationToken);
        if (actor!.IsInstallationAdministrator)
        {
            await InstallationAdminAudit.RecordAccessAsync(
                database, principal,
                AuthenticationService.GetAuditIP(httpContext.Connection.RemoteIpAddress?.ToString()),
                "FiscalPeriods", isSearch: false, filters: null, resultCount: periods.Count,
                entityId: companyId.ToString("D"), cancellationToken, companyId: companyId);
        }

        return TypedResults.Ok(new FiscalPeriodListResponse(
            periods.Select(ToItem).ToArray(),
            actor.IsInstallationAdministrator
                || await companyAccess.HasPermissionAsync(actor.UserId, companyId, CreatePermission, cancellationToken),
            actor.IsInstallationAdministrator
                || await companyAccess.HasPermissionAsync(actor.UserId, companyId, ClosePermission, cancellationToken)));
    }

    public static async Task<IResult> CreateAsync(
        Guid companyId,
        HttpContext httpContext,
        ClaimsPrincipal principal,
        [FromBody] CreateFiscalPeriodRequest? request,
        [FromServices] IAntiforgery antiforgery,
        Data.DatabaseContext database,
        [FromServices] CompanyAccessService companyAccess,
        [FromServices] TimeProvider timeProvider,
        [FromServices] TrustedTenantResolver? tenantResolver = null,
        CancellationToken cancellationToken = default)
    {
        httpContext.Response.Headers.CacheControl = "no-store";
        var (failure, actor) = await AuthorizeAsync(
            httpContext, principal, database, companyAccess, tenantResolver, companyId, CreatePermission, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        if (!await antiforgery.IsRequestValidAsync(httpContext))
        {
            return Problem(StatusCodes.Status400BadRequest, "antiforgery_invalid", "درخواست نامعتبر است.");
        }

        var title = request?.Title?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > MaxTitleLength
            || request!.StartDate is not { } start || request.EndDate is not { } end || end <= start)
        {
            return Problem(StatusCodes.Status400BadRequest, "fiscal_period_invalid",
                "عنوان (حداکثر ۱۰۰ نویسه)، تاریخ شروع و تاریخ پایان بعد از آن لازم است.");
        }

        // There is no edit or delete of a year yet, so a mistyped end date would block every later one.
        // The first test keeps AddMonths inside the range of DateOnly.
        if (start < DateOnly.MaxValue.AddMonths(-MaxPeriodMonths) && end > start.AddMonths(MaxPeriodMonths))
        {
            return Problem(StatusCodes.Status400BadRequest, "fiscal_period_too_long", "طول سال مالی نمی‌تواند بیش از ۲۴ ماه باشد.");
        }

        await using var transaction = await BeginAsync(database, cancellationToken);
        await FiscalPeriodLock.LockCompanyAsync(database, companyId, cancellationToken);
        var existing = await database.FiscalPeriods.AsNoTracking()
            .Where(x => x.CompanyId == companyId)
            .OrderBy(x => x.StartDate).ThenBy(x => x.EndDate)
            .ToListAsync(cancellationToken);
        await FiscalPeriodLock.LockPeriodsAsync(database, existing.Select(x => x.Id), cancellationToken);

        if (existing.Count >= ApiEndpoints.MaxFiscalPeriods)
        {
            return Problem(StatusCodes.Status409Conflict, "fiscal_period_limit", "تعداد دوره‌های مالی این شرکت به سقف رسیده است.");
        }

        // A new year only follows the existing ones: no overlap, and no invented history before them.
        var lastEnd = existing.Count > 0 ? existing.Max(x => x.EndDate) : (DateOnly?)null;
        if (lastEnd is { } lastStoredEnd && start <= lastStoredEnd)
        {
            return Problem(StatusCodes.Status409Conflict, "fiscal_period_overlap",
                "تاریخ شروع سال مالی جدید باید بعد از پایان آخرین سال مالی باشد.");
        }

        // The calendar stays unbroken: there is no edit and no delete of a year, so a year skipped now could never be
        // inserted later, and the dates between the two would belong to no period at all.
        if (lastEnd is { } previousEnd
            && (previousEnd == DateOnly.MaxValue || start != previousEnd.AddDays(1)))
        {
            return Problem(StatusCodes.Status409Conflict, "fiscal_period_gap",
                "سال مالی تازه باید از روز بعدِ پایان آخرین سال مالی شروع شود؛ فاصلهٔ خالی بعداً پر نمی‌شود.");
        }

        var tenantId = await database.Companies.AsNoTracking()
            .Where(x => x.Id == companyId).Select(x => x.TenantId).SingleAsync(cancellationToken);
        var period = new FiscalPeriod
        {
            TenantId = tenantId,
            CompanyId = companyId,
            Title = title,
            StartDate = start,
            EndDate = end,
            Status = FiscalPeriodStatus.Open,
        };
        database.FiscalPeriods.Add(period);
        await database.SaveChangesAsync(cancellationToken);
        await SnapshotAsync(httpContext, database, tenantId, period, actor!.UserId, timeProvider, cancellationToken);
        Audit(database, httpContext, actor, tenantId, period, "FiscalPeriodCreated", existing.LastOrDefault()?.Id, timeProvider);
        await database.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return TypedResults.Ok(ToItem(period));
    }

    public static async Task<IResult> CloseAsync(
        Guid companyId,
        Guid periodId,
        HttpContext httpContext,
        ClaimsPrincipal principal,
        [FromServices] IAntiforgery antiforgery,
        Data.DatabaseContext database,
        [FromServices] CompanyAccessService companyAccess,
        [FromServices] TimeProvider timeProvider,
        [FromServices] TrustedTenantResolver? tenantResolver = null,
        CancellationToken cancellationToken = default)
    {
        httpContext.Response.Headers.CacheControl = "no-store";
        var (failure, actor) = await AuthorizeAsync(
            httpContext, principal, database, companyAccess, tenantResolver, companyId, ClosePermission, cancellationToken);
        if (failure is not null)
        {
            return failure;
        }

        if (!await antiforgery.IsRequestValidAsync(httpContext))
        {
            return Problem(StatusCodes.Status400BadRequest, "antiforgery_invalid", "درخواست نامعتبر است.");
        }

        await using var transaction = await BeginAsync(database, cancellationToken);
        await FiscalPeriodLock.LockCompanyAsync(database, companyId, cancellationToken);
        var existing = await database.FiscalPeriods.AsNoTracking()
            .Where(x => x.CompanyId == companyId)
            .OrderBy(x => x.StartDate).ThenBy(x => x.EndDate)
            .Select(x => new { x.Id, x.StartDate, x.Status })
            .ToListAsync(cancellationToken);
        if (existing.FirstOrDefault(x => x.Id == periodId) is not { } target)
        {
            return TypedResults.NotFound();
        }

        // The earlier periods are the sources of the snapshot, so they are held too.
        // Years close in order. While an earlier one is open, what a later one inherits from it could still change.
        if (existing.Any(x => x.StartDate < target.StartDate && x.Status == FiscalPeriodStatus.Open))
        {
            return Problem(StatusCodes.Status409Conflict, "fiscal_period_earlier_open",
                "ابتدا سال مالی باز قبلی را ببندید.");
        }

        await FiscalPeriodLock.LockPeriodsAsync(
            database, existing.Where(x => x.StartDate <= target.StartDate).Select(x => x.Id), cancellationToken);
        var period = await database.FiscalPeriods
            .SingleAsync(x => x.Id == periodId && x.CompanyId == companyId, cancellationToken);
        if (period.Status != FiscalPeriodStatus.Open)
        {
            return Problem(StatusCodes.Status409Conflict, "fiscal_period_not_open", "این سال مالی باز نیست.");
        }

        var tenantId = await database.Companies.AsNoTracking()
            .Where(x => x.Id == companyId).Select(x => x.TenantId).SingleAsync(cancellationToken);
        // Written while the period is still open: what it showed by inheritance becomes its own, frozen data.
        await SnapshotAsync(httpContext, database, tenantId, period, actor!.UserId, timeProvider, cancellationToken);
        period.Status = FiscalPeriodStatus.Closed;
        Audit(database, httpContext, actor!, tenantId, period, "FiscalPeriodClosed", null, timeProvider);
        await database.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return TypedResults.Ok(ToItem(period));
    }

    /// <summary>Everything a period takes over from earlier ones, in one transaction and in this order.</summary>
    private static async Task SnapshotAsync(
        HttpContext httpContext, Data.DatabaseContext database, Guid? tenantId, FiscalPeriod period, Guid userId,
        TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        // Period data belongs to a tenant; a company without one has none yet.
        if (tenantId is not { } tenant)
        {
            return;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await StorageCenterEndpoints.SnapshotUnitsAsync(
            database, httpContext, tenant, period.CompanyId, period.Id, userId, now, cancellationToken);
        await StorageCenterEndpoints.SnapshotCentersAsync(
            database, tenant, period.CompanyId, period.Id, userId, cancellationToken);
        await StorageCenterEndpoints.SnapshotWarehousesAsync(
            database, tenant, period.CompanyId, period.Id, userId, cancellationToken);
        await InventorySettingsEndpoints.SnapshotAsync(
            database, tenant, period.CompanyId, period.Id, period.StartDate, userId, now, cancellationToken);
        await StorageCenterEndpoints.SnapshotGoodsGroupsAsync(
            database, tenant, period.CompanyId, period.Id, userId, now, cancellationToken);
        await StorageCenterEndpoints.SnapshotGoodsItemsAsync(
            database, tenant, period.CompanyId, period.Id, userId, now, cancellationToken);
    }

    private static async Task<(IResult? Failure, Actor? Actor)> AuthorizeAsync(
        HttpContext httpContext,
        ClaimsPrincipal principal,
        Data.DatabaseContext database,
        CompanyAccessService companyAccess,
        TrustedTenantResolver? tenantResolver,
        Guid companyId,
        string permission,
        CancellationToken cancellationToken)
    {
        Guid? requiredTenantId = null;
        if (tenantResolver is not null)
        {
            var resolved = await tenantResolver.ResolveAsync(httpContext, cancellationToken);
            if (resolved.Outcome == TenantResolutionOutcome.Resolved)
            {
                requiredTenantId = resolved.TenantId;
            }
            else if (resolved.Outcome != TenantResolutionOutcome.NotConfigured)
            {
                return (TypedResults.NotFound(), null);
            }
        }

        if (CompanyAccessService.GetUserId(principal) is not { } userId)
        {
            return (TypedResults.Unauthorized(), null);
        }

        var installationAdministrator = await UserAdministrationEndpoints.IsInstallationAdministratorAsync(
            userId, database, cancellationToken);
        if (!installationAdministrator
            && await companyAccess.FindAccessibleCompanyAsync(userId, companyId, cancellationToken) is null)
        {
            return (TypedResults.NotFound(), null);
        }

        if (!await database.Companies.AsNoTracking().AnyAsync(
                x => x.Id == companyId && (requiredTenantId == null || x.TenantId == requiredTenantId), cancellationToken))
        {
            return (TypedResults.NotFound(), null);
        }

        if (!installationAdministrator
            && !await companyAccess.HasPermissionAsync(userId, companyId, permission, cancellationToken))
        {
            return (Problem(StatusCodes.Status403Forbidden, "permission_denied", "شما مجاز به این عملیات در این شرکت نیستید."), null);
        }

        return (null, new Actor(userId, installationAdministrator));
    }

    private static async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> BeginAsync(
        Data.DatabaseContext database, CancellationToken cancellationToken) =>
        database.Database.IsRelational()
            ? await database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;

    private static void Audit(
        Data.DatabaseContext database, HttpContext httpContext, Actor actor, Guid? tenantId, FiscalPeriod period,
        string eventType, Guid? previousPeriodId, TimeProvider timeProvider) =>
        database.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            UserId = actor.UserId,
            TenantId = tenantId,
            CompanyId = period.CompanyId,
            EventType = eventType,
            EntityType = nameof(FiscalPeriod),
            EntityId = period.Id.ToString(),
            OccurredAtUtc = timeProvider.GetUtcNow().UtcDateTime,
            CorrelationId = System.Diagnostics.Activity.Current?.Id,
            IpAddress = httpContext.Connection.RemoteIpAddress?.ToString(),
            DetailsJson = JsonSerializer.Serialize(new
            {
                actorKind = actor.IsInstallationAdministrator ? "InstallationAdministrator" : "CompanyMember",
                period.Title,
                period.StartDate,
                period.EndDate,
                // Where the settings of the new year came from.
                previousPeriodId,
            }),
        });

    private static FiscalPeriodItemResponse ToItem(FiscalPeriod period) => new(
        period.Id, period.Title, period.StartDate, period.EndDate,
        period.Status switch
        {
            FiscalPeriodStatus.Open => "open",
            FiscalPeriodStatus.Closed => "closed",
            _ => "archived",
        });

    private static IResult Problem(int status, string code, string title) =>
        TypedResults.Problem(statusCode: status, title: title,
            extensions: new Dictionary<string, object?> { ["code"] = code });

    private sealed record Actor(Guid UserId, bool IsInstallationAdministrator);
}
