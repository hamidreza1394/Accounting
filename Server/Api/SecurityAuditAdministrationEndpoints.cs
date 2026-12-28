using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Server.Api;

/// <summary>
/// Read-only, installation-wide security audit reporting for installation administrators.
/// Sensitive event payloads and network metadata are deliberately excluded from the contract.
/// </summary>
public static class SecurityAuditAdministrationEndpoints
{
    private const int MaxPage = 100_000;
    private const int MaxPageSize = 100;
    private const int MaxEventTypeLength = 120;
    private const int MaxExportRows = 10_000;
    private static readonly TimeSpan MaxExportRange = TimeSpan.FromDays(31);
    private static readonly IReadOnlyDictionary<string, string> EventTypeLabels =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["LoginSucceeded"] = "ورود موفق",
            ["LoginFailed"] = "ورود ناموفق",
            ["LoginDeniedInactive"] = "رد ورود حساب غیرفعال",
            ["LoginDeniedEnrollmentPending"] = "رد ورود تا تکمیل ثبت‌نام",
            ["LogoutSucceeded"] = "خروج موفق",
            ["UserSessionRevoked"] = "ابطال نشست کاربر",
            ["UserSessionsRevokedOthers"] = "ابطال سایر نشست‌های کاربر",
            ["AdminUserSessionRevoked"] = "ابطال نشست کاربر توسط مدیر نصب",
            ["AdminUserSessionsRevoked"] = "ابطال نشست‌های کاربر توسط مدیر نصب",
            ["PasswordChanged"] = "تغییر رمز عبور",
            ["UserCreated"] = "ایجاد کاربر",
            ["UserUpdated"] = "ویرایش کاربر",
            ["CompanyRoleCreated"] = "ایجاد نقش شرکت",
            ["CompanyRoleUpdated"] = "ویرایش نقش شرکت",
            ["CompanyModuleActivated"] = "فعال‌سازی ماژول شرکت",
            ["CompanyModuleDeactivated"] = "غیرفعال‌سازی ماژول شرکت",
            ["CompanyModuleActivationDenied"] = "رد تغییر ماژول خارج از سقف مجوز",
            ["ModulesActivatedByLicense"] = "فعال‌سازی ماژول با ورود مجوز",
            ["UserCompanyRoleAssigned"] = "تخصیص نقش به کاربر",
            ["WorkContextSelectionDenied"] = "رد انتخاب زمینه کاری",
            ["CorporateGroupAccessDenied"] = "رد دسترسی گروه شرکتی",
            ["CustomerBoundaryProvisioned"] = "ثبت مرز مشتری",
            ["CustomerBoundaryProvisionRejected"] = "رد ثبت مرز مشتری",
            ["ProvisioningApplied"] = "اعمال بسته تأمین",
            ["ProvisioningRejected"] = "رد بسته تأمین",
            ["ProvisioningEnrollmentTokenReissued"] = "صدور مجدد کد ثبت‌نام",
            ["ProvisioningEnrollmentFailed"] = "شکست ثبت‌نام",
            ["ProvisioningEnrollmentCompleted"] = "تکمیل ثبت‌نام",
            ["CompanyMembershipRequested"] = "درخواست عضویت شرکت",
            ["CompanyMembershipApproved"] = "تأیید عضویت شرکت",
            ["CompanyMembershipRejected"] = "رد درخواست عضویت شرکت",
            ["SecurityAuditExported"] = "خروجی گزارش امنیتی",
            ["FiscalPeriodCreated"] = "ایجاد سال مالی",
            ["FiscalPeriodClosed"] = "بستن سال مالی",
            ["LicenseImported"] = "ورود مجوز",
            ["InstallationIdentityEnrolled"] = "ثبت هویت نصب",
            ["VendorCommandRecorded"] = "ثبت فرمان عملیاتی فروشنده (اعمال‌نشده)",
        };

    public static void MapSecurityAuditAdministrationEndpoints(this IEndpointRouteBuilder api)
    {
        api.MapGet("/admin/security/audit-events", GetAuditEventsAsync)
            .RequireAuthorization(policy => policy.RequireClaim(
                Infrastructure.Tenancy.CompanyAccessService.AccountKindClaimType,
                Infrastructure.Tenancy.CompanyAccessService.UserAccountKind))
            .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);

        api.MapGet("/admin/security/audit-event-types", GetAuditEventTypesAsync)
            .RequireAuthorization(policy => policy.RequireClaim(
                Infrastructure.Tenancy.CompanyAccessService.AccountKindClaimType,
                Infrastructure.Tenancy.CompanyAccessService.UserAccountKind))
            .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);

        api.MapGet("/admin/companies", GetAdminCompaniesAsync)
            .RequireAuthorization(policy => policy.RequireClaim(
                Infrastructure.Tenancy.CompanyAccessService.AccountKindClaimType,
                Infrastructure.Tenancy.CompanyAccessService.UserAccountKind))
            .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);

        api.MapGet("/admin/security/installation-admin-activity", GetInstallationAdminActivityAsync)
            .RequireAuthorization(policy => policy.RequireClaim(
                Infrastructure.Tenancy.CompanyAccessService.AccountKindClaimType,
                Infrastructure.Tenancy.CompanyAccessService.UserAccountKind))
            .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);

        api.MapPost("/admin/security/audit-events/export", ExportAuditEventsAsync)
            .RequireAuthorization(policy => policy.RequireClaim(
                Infrastructure.Tenancy.CompanyAccessService.AccountKindClaimType,
                Infrastructure.Tenancy.CompanyAccessService.UserAccountKind))
            .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
    }

    public static async Task<IResult> GetAuditEventsAsync(
        HttpContext httpContext,
        ClaimsPrincipal principal,
        Data.DatabaseContext database,
        string? eventType = null,
        Guid? userId = null,
        Guid? companyId = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        string? sort = "occurredAt",
        bool descending = true,
        int page = 1,
        int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        SetNoStore(httpContext);

        var authorization = await UserAdministrationEndpoints.AuthorizeInstallationAdministratorAsync(
            principal, database, cancellationToken);
        if (authorization is not null)
            return authorization;

        eventType = string.IsNullOrWhiteSpace(eventType) ? null : eventType.Trim();
        sort = string.IsNullOrWhiteSpace(sort) ? "occurredAt" : sort.Trim();
        if (eventType?.Length > MaxEventTypeLength ||
            userId == Guid.Empty ||
            companyId == Guid.Empty ||
            sort is not ("occurredAt" or "eventType") ||
            (fromUtc.HasValue && toUtc.HasValue && fromUtc.Value > toUtc.Value))
        {
            return TypedResults.BadRequest(new { error = "فیلترهای گزارش امنیتی معتبر نیستند." });
        }

        page = Math.Clamp(page, 1, MaxPage);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

        IQueryable<Domain.SecurityAuditEvent> query = database.SecurityAuditEvents.AsNoTracking();
        if (eventType is not null)
            query = query.Where(item => item.EventType == eventType);
        if (userId.HasValue)
            query = query.Where(item => item.UserId == userId.Value);
        if (companyId.HasValue)
            query = query.Where(item => item.CompanyId == companyId.Value);
        if (fromUtc.HasValue)
        {
            var from = fromUtc.Value.UtcDateTime;
            query = query.Where(item => item.OccurredAtUtc >= from);
        }
        if (toUtc.HasValue)
        {
            var to = toUtc.Value.UtcDateTime;
            query = query.Where(item => item.OccurredAtUtc <= to);
        }

        var totalCount = await query.CountAsync(cancellationToken);
        IOrderedQueryable<Domain.SecurityAuditEvent> orderedQuery = sort switch
        {
            "occurredAt" => descending
                ? query.OrderByDescending(item => item.OccurredAtUtc)
                : query.OrderBy(item => item.OccurredAtUtc),
            "eventType" => descending
                ? query.OrderByDescending(item => item.EventType)
                : query.OrderBy(item => item.EventType),
            _ => throw new InvalidOperationException("The audit sort key was not allowlisted."),
        };
        var rows = await orderedQuery
            .ThenByDescending(item => item.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(item => new AuditEventRow(
                item.Id,
                item.UserId,
                item.CompanyId,
                item.EventType,
                item.EntityType,
                item.EntityId,
                item.OccurredAtUtc,
                item.CorrelationId))
            .ToListAsync(cancellationToken);

        var actorIds = rows.Where(item => item.UserId.HasValue)
            .Select(item => item.UserId!.Value)
            .Distinct()
            .ToArray();
        var actors = await database.Users.AsNoTracking()
            .Where(user => actorIds.Contains(user.Id))
            .Select(user => new ActorRow(user.Id, user.Username, user.FirstName, user.LastName))
            .ToDictionaryAsync(user => user.Id, cancellationToken);

        var companyIds = rows.Where(item => item.CompanyId.HasValue)
            .Select(item => item.CompanyId!.Value)
            .Distinct()
            .ToArray();
        var companies = await database.Companies.AsNoTracking()
            .Where(company => companyIds.Contains(company.Id))
            .Select(company => new CompanyRow(company.Id, company.Name))
            .ToDictionaryAsync(company => company.Id, cancellationToken);

        var items = rows.Select(item =>
        {
            actors.TryGetValue(item.UserId.GetValueOrDefault(), out var actor);
            companies.TryGetValue(item.CompanyId.GetValueOrDefault(), out var company);
            var actorName = actor is null ? null : $"{actor.FirstName} {actor.LastName}".Trim();
            if (string.IsNullOrWhiteSpace(actorName))
                actorName = null;

            return new SecurityAuditEventItemResponse(
                item.Id,
                item.UserId,
                actor?.Username,
                actorName,
                item.CompanyId,
                company?.Name,
                item.EventType,
                item.EntityType,
                item.EntityId,
                DateTime.SpecifyKind(item.OccurredAtUtc, DateTimeKind.Utc),
                item.CorrelationId);
        }).ToArray();

        await Infrastructure.Security.InstallationAdminAudit.RecordAccessAsync(
            database, principal, httpContext.Connection.RemoteIpAddress?.ToString(), "SecurityAuditEvents",
            isSearch: eventType is not null || userId.HasValue || companyId.HasValue || fromUtc.HasValue || toUtc.HasValue,
            filters: new { eventType, userId, companyId, fromUtc, toUtc, sort, descending, page, pageSize },
            resultCount: items.Length, entityId: null, cancellationToken);

        return TypedResults.Ok(new SecurityAuditEventListResponse(items, totalCount, page, pageSize));
    }

    /// <summary>
    /// D-088 independent report: what the installation administrator viewed, searched and changed.
    /// Read-only; viewing the report is itself recorded.
    /// </summary>
    public static async Task<IResult> GetInstallationAdminActivityAsync(
        HttpContext httpContext,
        ClaimsPrincipal principal,
        Data.DatabaseContext database,
        Guid? actorId = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null,
        int page = 1,
        int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        SetNoStore(httpContext);

        var authorization = await UserAdministrationEndpoints.AuthorizeInstallationAdministratorAsync(
            principal, database, cancellationToken);
        if (authorization is not null)
            return authorization;

        if (actorId == Guid.Empty || (fromUtc.HasValue && toUtc.HasValue && fromUtc.Value > toUtc.Value))
            return TypedResults.BadRequest(new { error = "فیلترهای گزارش فعالیت مدیر نصب معتبر نیستند." });

        page = Math.Clamp(page, 1, MaxPage);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

        var types = Infrastructure.Security.InstallationAdminAudit.ReportEventTypes;
        var dualActorTypes = Infrastructure.Security.InstallationAdminAudit.ActorFilteredReportEventTypes;
        var adminActorMarker = Infrastructure.Security.InstallationAdminAudit.InstallationAdministratorActorMarker;
        IQueryable<Domain.SecurityAuditEvent> query = database.SecurityAuditEvents.AsNoTracking()
            .Where(item =>
                types.Contains(item.EventType) &&
                (!dualActorTypes.Contains(item.EventType) ||
                 (item.DetailsJson != null && item.DetailsJson.Contains(adminActorMarker))));
        if (actorId.HasValue)
            query = query.Where(item => item.UserId == actorId.Value);
        if (fromUtc.HasValue)
        {
            var from = fromUtc.Value.UtcDateTime;
            query = query.Where(item => item.OccurredAtUtc >= from);
        }
        if (toUtc.HasValue)
        {
            var to = toUtc.Value.UtcDateTime;
            query = query.Where(item => item.OccurredAtUtc <= to);
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(item => item.OccurredAtUtc)
            .ThenByDescending(item => item.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(item => new
            {
                item.Id, item.UserId, item.CompanyId, item.EventType, item.EntityType,
                item.EntityId, item.OccurredAtUtc, item.CorrelationId, item.DetailsJson,
            })
            .ToListAsync(cancellationToken);

        var actorIds = rows.Where(row => row.UserId.HasValue).Select(row => row.UserId!.Value).Distinct().ToArray();
        var actors = await database.Users.AsNoTracking()
            .Where(user => actorIds.Contains(user.Id))
            .Select(user => new { user.Id, user.Username })
            .ToDictionaryAsync(user => user.Id, user => user.Username, cancellationToken);

        var items = rows.Select(row => new InstallationAdminActivityItemResponse(
            row.Id,
            row.UserId,
            row.UserId.HasValue && actors.TryGetValue(row.UserId.Value, out var username) ? username : null,
            row.CompanyId,
            row.EventType,
            row.EntityType,
            row.EntityId,
            DateTime.SpecifyKind(row.OccurredAtUtc, DateTimeKind.Utc),
            row.CorrelationId,
            row.DetailsJson)).ToArray();

        await Infrastructure.Security.InstallationAdminAudit.RecordAccessAsync(
            database, principal, httpContext.Connection.RemoteIpAddress?.ToString(), "InstallationAdminActivityReport",
            isSearch: actorId.HasValue || fromUtc.HasValue || toUtc.HasValue,
            filters: new { actorId, fromUtc, toUtc, page, pageSize },
            resultCount: items.Length, entityId: null, cancellationToken);

        return TypedResults.Ok(new InstallationAdminActivityListResponse(items, totalCount, page, pageSize));
    }


    public static async Task<IResult> GetAuditEventTypesAsync(
        HttpContext httpContext,
        ClaimsPrincipal principal,
        Data.DatabaseContext database,
        CancellationToken cancellationToken = default)
    {
        SetNoStore(httpContext);
        var authorization = await UserAdministrationEndpoints.AuthorizeInstallationAdministratorAsync(
            principal, database, cancellationToken);
        if (authorization is not null)
            return authorization;

        var observedCodes = await database.SecurityAuditEvents.AsNoTracking()
            .Select(item => item.EventType)
            .Distinct()
            .ToListAsync(cancellationToken);
        var codes = EventTypeLabels.Keys
            .Union(observedCodes, StringComparer.Ordinal)
            .OrderBy(code => code, StringComparer.Ordinal)
            .Select(code => new SecurityAuditEventTypeResponse(
                code,
                EventTypeLabels.TryGetValue(code, out var label) ? label : code))
            .ToArray();

        return TypedResults.Ok(codes);
    }

    public static async Task<IResult> GetAdminCompaniesAsync(
        HttpContext httpContext,
        ClaimsPrincipal principal,
        Data.DatabaseContext database,
        string? search = null,
        int page = 1,
        int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        SetNoStore(httpContext);
        var authorization = await UserAdministrationEndpoints.AuthorizeInstallationAdministratorAsync(
            principal, database, cancellationToken);
        if (authorization is not null)
            return authorization;

        search = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        if (search?.Length > MaxEventTypeLength)
            return TypedResults.BadRequest(new { error = "عبارت جستجوی شرکت معتبر نیست." });

        page = Math.Clamp(page, 1, MaxPage);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        var query = database.Companies.AsNoTracking();
        if (search is not null)
            query = query.Where(company => company.Name.Contains(search));

        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderBy(company => company.Name)
            .ThenBy(company => company.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(company => new SecurityAuditCompanyItemResponse(
                company.Id, company.Name, company.IsActive))
            .ToListAsync(cancellationToken);

        await Infrastructure.Security.InstallationAdminAudit.RecordAccessAsync(
            database, principal, httpContext.Connection.RemoteIpAddress?.ToString(), "Companies", isSearch: search is not null,
            filters: new { search, page, pageSize }, resultCount: items.Count, entityId: null, cancellationToken);

        return TypedResults.Ok(new SecurityAuditCompanyListResponse(items, totalCount, page, pageSize));
    }

    /// <summary>
    /// Exports a bounded, safe projection of audit events. Network addresses and event payloads
    /// are deliberately excluded, and spreadsheet formula cells are neutralized.
    /// </summary>
    public static async Task<IResult> ExportAuditEventsAsync(
        HttpContext httpContext,
        ClaimsPrincipal principal,
        [FromBody] SecurityAuditExportRequest request,
        [FromServices] IAntiforgery antiforgery,
        Data.DatabaseContext database,
        CancellationToken cancellationToken = default)
    {
        SetNoStore(httpContext);

        var authorization = await UserAdministrationEndpoints.AuthorizeInstallationAdministratorAsync(
            principal, database, cancellationToken);
        if (authorization is not null)
            return authorization;
        if (!await antiforgery.IsRequestValidAsync(httpContext))
            return TypedResults.Problem(title: "درخواست نامعتبر است.", statusCode: StatusCodes.Status400BadRequest);

        var eventType = string.IsNullOrWhiteSpace(request.EventType) ? null : request.EventType.Trim();
        var userId = request.UserId;
        var companyId = request.CompanyId;
        var fromUtc = request.FromUtc;
        var toUtc = request.ToUtc;
        if (eventType?.Length > MaxEventTypeLength ||
            userId == Guid.Empty ||
            companyId == Guid.Empty ||
            !fromUtc.HasValue ||
            !toUtc.HasValue ||
            fromUtc.Value.UtcDateTime > toUtc.Value.UtcDateTime ||
            toUtc.Value.UtcDateTime - fromUtc.Value.UtcDateTime > MaxExportRange)
        {
            return TypedResults.BadRequest(new
            {
                error = "برای خروجی، بازه زمانی معتبر حداکثر ۳۱ روز و فیلترهای معتبر الزامی است.",
            });
        }

        IQueryable<Domain.SecurityAuditEvent> query = database.SecurityAuditEvents.AsNoTracking();
        if (eventType is not null)
            query = query.Where(item => item.EventType == eventType);
        if (userId.HasValue)
            query = query.Where(item => item.UserId == userId.Value);
        if (companyId.HasValue)
            query = query.Where(item => item.CompanyId == companyId.Value);

        var from = fromUtc.Value.UtcDateTime;
        var to = toUtc.Value.UtcDateTime;
        query = query.Where(item => item.OccurredAtUtc >= from && item.OccurredAtUtc <= to);

        var rows = await query
            .OrderByDescending(item => item.OccurredAtUtc)
            .ThenByDescending(item => item.Id)
            .Take(MaxExportRows + 1)
            .Select(item => new AuditEventRow(
                item.Id,
                item.UserId,
                item.CompanyId,
                item.EventType,
                item.EntityType,
                item.EntityId,
                item.OccurredAtUtc,
                item.CorrelationId))
            .ToListAsync(cancellationToken);

        if (rows.Count > MaxExportRows)
        {
            return TypedResults.Json(
                new { error = "تعداد رکوردهای خروجی بیش از حد مجاز است؛ بازه یا فیلترها را محدود کنید." },
                statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        var actorIds = rows.Where(item => item.UserId.HasValue)
            .Select(item => item.UserId!.Value)
            .Distinct()
            .ToArray();
        var actors = await database.Users.AsNoTracking()
            .Where(user => actorIds.Contains(user.Id))
            .Select(user => new ActorRow(user.Id, user.Username, user.FirstName, user.LastName))
            .ToDictionaryAsync(user => user.Id, cancellationToken);

        var companyIds = rows.Where(item => item.CompanyId.HasValue)
            .Select(item => item.CompanyId!.Value)
            .Distinct()
            .ToArray();
        var companies = await database.Companies.AsNoTracking()
            .Where(company => companyIds.Contains(company.Id))
            .Select(company => new CompanyRow(company.Id, company.Name))
            .ToDictionaryAsync(company => company.Id, cancellationToken);

        var csv = new StringBuilder();
        csv.Append("Id,UserId,ActorUsername,ActorDisplayName,CompanyId,CompanyName,EventType,EntityType,EntityId,OccurredAtUtc,CorrelationId\r\n");
        foreach (var item in rows)
        {
            actors.TryGetValue(item.UserId.GetValueOrDefault(), out var actor);
            companies.TryGetValue(item.CompanyId.GetValueOrDefault(), out var company);
            var actorName = actor is null ? null : $"{actor.FirstName} {actor.LastName}".Trim();
            if (string.IsNullOrWhiteSpace(actorName))
                actorName = null;

            var occurredAtUtc = DateTime.SpecifyKind(item.OccurredAtUtc, DateTimeKind.Utc)
                .ToString("O", CultureInfo.InvariantCulture);
            csv.Append(item.Id.ToString("D")).Append(',')
                .Append(CsvCell(item.UserId?.ToString("D"))).Append(',')
                .Append(CsvCell(actor?.Username)).Append(',')
                .Append(CsvCell(actorName)).Append(',')
                .Append(CsvCell(item.CompanyId?.ToString("D"))).Append(',')
                .Append(CsvCell(company?.Name)).Append(',')
                .Append(CsvCell(item.EventType)).Append(',')
                .Append(CsvCell(item.EntityType)).Append(',')
                .Append(CsvCell(item.EntityId)).Append(',')
                .Append(occurredAtUtc).Append(',')
                .Append(CsvCell(item.CorrelationId))
                .Append("\r\n");
        }

        if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId))
            return TypedResults.Forbid();

        database.SecurityAuditEvents.Add(new Domain.SecurityAuditEvent
        {
            UserId = actorId,
            EventType = "SecurityAuditExported",
            EntityType = "SecurityAuditEvent",
            OccurredAtUtc = DateTime.UtcNow,
            CorrelationId = httpContext.TraceIdentifier.Length <= 100
                ? httpContext.TraceIdentifier
                : httpContext.TraceIdentifier[..100],
            DetailsJson = JsonSerializer.Serialize(new
            {
                eventType,
                userId,
                companyId,
                fromUtc = fromUtc.Value,
                toUtc = toUtc.Value,
                rowCount = rows.Count,
            }),
        });
        await database.SaveChangesAsync(cancellationToken);

        var preamble = Encoding.UTF8.GetPreamble();
        var content = Encoding.UTF8.GetBytes(csv.ToString());
        var bytes = new byte[preamble.Length + content.Length];
        Buffer.BlockCopy(preamble, 0, bytes, 0, preamble.Length);
        Buffer.BlockCopy(content, 0, bytes, preamble.Length, content.Length);

        var fileName = $"security-audit-events-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv";
        return TypedResults.File(bytes, "text/csv; charset=utf-8", fileName);
    }

    private static string CsvCell(string? value)
    {
        if (value is null)
            return "\"\"";

        var startsWithControlCharacter = value[0] is '\t' or '\r' or '\n';
        var startsWithFormula = value.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@';
        if (startsWithControlCharacter || startsWithFormula)
            value = "'" + value;

        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static void SetNoStore(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
    }

    private sealed record AuditEventRow(
        Guid Id,
        Guid? UserId,
        Guid? CompanyId,
        string EventType,
        string? EntityType,
        string? EntityId,
        DateTime OccurredAtUtc,
        string? CorrelationId);

    private sealed record ActorRow(Guid Id, string? Username, string? FirstName, string? LastName);
    private sealed record CompanyRow(Guid Id, string Name);
}

public sealed record SecurityAuditEventTypeResponse(string Code, string Label);
public sealed record SecurityAuditCompanyItemResponse(Guid Id, string Name, bool IsActive);
public sealed record SecurityAuditCompanyListResponse(
    IReadOnlyList<SecurityAuditCompanyItemResponse> Items,
    int TotalCount,
    int Page,
    int PageSize);

public sealed record SecurityAuditExportRequest(
    string? EventType,
    Guid? UserId,
    Guid? CompanyId,
    DateTimeOffset? FromUtc,
    DateTimeOffset? ToUtc);

public sealed record InstallationAdminActivityItemResponse(
    Guid Id,
    Guid? ActorUserId,
    string? ActorUsername,
    Guid? CompanyId,
    string EventType,
    string? EntityType,
    string? EntityId,
    DateTime OccurredAtUtc,
    string? CorrelationId,
    string? DetailsJson);

public sealed record InstallationAdminActivityListResponse(
    IReadOnlyList<InstallationAdminActivityItemResponse> Items,
    int TotalCount,
    int Page,
    int PageSize);

public sealed record SecurityAuditEventListResponse(
    IReadOnlyList<SecurityAuditEventItemResponse> Items,
    int TotalCount,
    int Page,
    int PageSize);

/// <summary>
/// Safe administrative projection. IpAddress and DetailsJson are intentionally not exposed.
/// </summary>
public sealed record SecurityAuditEventItemResponse(
    Guid Id,
    Guid? UserId,
    string? ActorUsername,
    string? ActorDisplayName,
    Guid? CompanyId,
    string? CompanyName,
    string EventType,
    string? EntityType,
    string? EntityId,
    DateTime OccurredAtUtc,
    string? CorrelationId);
