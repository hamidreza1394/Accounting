using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;

namespace Faranou.Vendor.Host.Schema;

/// <summary>
/// Schema-update surface for the Vendor panel. The status is readable by any signed-in administrator so the
/// panel can explain why data pages are unavailable; applying a migration needs the administrator-management
/// permission, an anti-forgery token, an explicit confirmation and only works in Confirm mode.
/// </summary>
public static class VendorSchemaEndpoints
{
    public const string UpdateRequiredCode = "schema_update_required";
    public const string UpdateUnsafeCode = "schema_state_unsafe";
    public const string UpdateFailedCode = "schema_update_failed";

    private const string UpdateRequiredMessage =
        "ساختار دیتابیس با نسخه برنامه هم‌خوان نیست و باید به‌روزرسانی شود. تا پایان به‌روزرسانی، بخش‌های داده در دسترس نیستند.";

    private const string UpdateInProgressMessage =
        "به‌روزرسانی خودکار دیتابیس در حال انجام است. چند لحظه بعد دوباره تلاش کنید.";

    private const string UpdateUnsafeMessage =
        "دیتابیس قابل اثبات به‌عنوان دیتابیس Vendor نیست؛ به‌روزرسانی خودکار انجام نمی‌شود. با مدیر سامانه تماس بگیرید.";

    private const string UpdateFailedMessage =
        "به‌روزرسانی خودکار دیتابیس ناموفق بود. لاگ سرور را بررسی کنید یا با مدیر سامانه تماس بگیرید.";

    /// <summary>Blocks data APIs with a clear 503 while the schema is behind, instead of a raw SQL exception.</summary>
    public static IApplicationBuilder UseVendorSchemaGuard(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var service = context.RequestServices.GetRequiredService<VendorSchemaService>();
            if (service.Options.Mode == VendorSchemaUpdateMode.Off || !IsGuardedPath(context.Request.Path))
            {
                await next();
                return;
            }

            var status = await service.GetStatusAsync(allowCached: true, context.RequestAborted);
            if (status.State is VendorSchemaState.UpToDate or VendorSchemaState.Unavailable)
            {
                await next();
                return;
            }

            var code = status.State == VendorSchemaState.Unsafe
                ? UpdateUnsafeCode
                : service.LastFailureCode is not null ? UpdateFailedCode : UpdateRequiredCode;
            var message = code switch
            {
                UpdateUnsafeCode => UpdateUnsafeMessage,
                UpdateFailedCode => UpdateFailedMessage,
                _ when service.Options.Mode == VendorSchemaUpdateMode.Auto => UpdateInProgressMessage,
                _ => UpdateRequiredMessage,
            };
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.RetryAfter = "30";
            await context.Response.WriteAsJsonAsync(new { error = code, message }, context.RequestAborted);
        });

    internal static bool IsGuardedPath(PathString path) =>
        path.StartsWithSegments("/api") &&
        !path.StartsWithSegments("/api/auth") &&
        !path.StartsWithSegments("/api/bootstrap") &&
        !path.StartsWithSegments("/api/system") &&
        // The Development database-setup tool must stay reachable on an empty database (state Unsafe):
        // it is the tool that creates the Vendor database in the first place.
        !path.StartsWithSegments("/api/development");

    public static IEndpointRouteBuilder MapVendorSchemaEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/system/schema");

        group.MapGet("/", async (
            HttpContext context, IAuthorizationService authorization, VendorSchemaService service,
            CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var status = await service.GetStatusAsync(allowCached: false, ct);
            var canManage = (await authorization.AuthorizeAsync(
                context.User,
                VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.AdministratorsManage))).Succeeded;
            var lastApply = service.LastApply;
            return Results.Ok(new
            {
                mode = service.Options.Mode.ToString(),
                state = status.State.ToString(),
                // Migration identifiers are only needed by the administrator who can apply them.
                pending = canManage ? status.Pending : [],
                pendingCount = status.Pending.Count,
                canApply = canManage &&
                    service.Options.Mode == VendorSchemaUpdateMode.Confirm &&
                    status.State == VendorSchemaState.UpdateRequired,
                failureCode = service.LastFailureCode,
                lastApply = lastApply is null
                    ? null
                    : new
                    {
                        atUtc = lastApply.AtUtc,
                        trigger = lastApply.Trigger,
                        migrations = canManage ? lastApply.Migrations : [],
                    },
            });
        }).RequireAuthorization();

        group.MapPost("/apply", async (
            SchemaApplyRequest request, HttpContext context, IAntiforgery antiforgery,
            UserManager<VendorAdminUser> users, VendorSchemaService service, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            if (service.Options.Mode != VendorSchemaUpdateMode.Confirm)
                return Results.Conflict(new { error = "schema_update_not_allowed" });
            if (request is not { Confirmed: true, BackupAcknowledged: true })
                return Results.BadRequest(new { error = "confirmation_required" });

            var actor = await users.GetUserAsync(context.User);
            if (actor is null || !actor.IsEnabled) return Results.Forbid();

            var result = await service.ApplyAsync("admin-confirm", actor.Id, ct);
            return result.Outcome switch
            {
                VendorSchemaApplyOutcome.Applied or VendorSchemaApplyOutcome.NothingToDo => Results.Ok(new
                {
                    outcome = result.Outcome.ToString(),
                    migrations = result.Migrations,
                    auditRecorded = result.AuditRecorded,
                }),
                VendorSchemaApplyOutcome.Refused => Results.Conflict(new { error = result.ErrorCode }),
                _ => Results.Json(new { error = result.ErrorCode }, statusCode: StatusCodes.Status500InternalServerError),
            };
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.AdministratorsManage));

        return endpoints;
    }
}

public sealed record SchemaApplyRequest(bool Confirmed, bool BackupAcknowledged);

/// <summary>Startup policy. Auto applies in the background right after start; the others only report.</summary>
public static class VendorSchemaStartup
{
    public static async Task EnforceAsync(VendorSchemaService service, ILogger logger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(logger);

        // Only Auto does work at startup. Confirm/Off stay lazy: the schema guard and the status endpoint read the
        // state on demand, so a development host never waits on a database round trip before it starts listening.
        if (service.Options.Mode != VendorSchemaUpdateMode.Auto) return;

        var status = await service.GetStatusAsync(allowCached: false, cancellationToken);
        if (status.State == VendorSchemaState.UpdateRequired)
        {
            // The outcome is also kept on the service: a failure does not stop the host, it makes the schema
            // guard answer 503 with a clear message instead of raw SQL errors.
            var result = await service.ApplyAsync("startup-auto", null, cancellationToken);
            logger.LogWarning("نتیجه به‌روزرسانی خودکار دیتابیس Vendor: {Outcome} ({Code}).", result.Outcome, result.ErrorCode);
            return;
        }

        if (status.State == VendorSchemaState.Unsafe)
        {
            logger.LogWarning(
                "دیتابیس Vendor با مدل برنامه هم‌خوان نیست و قابل اثبات به‌عنوان Vendor نیست؛ {Count} Migration در انتظار.",
                status.Pending.Count);
        }
    }
}

/// <summary>
/// Runs the Auto policy after the host started. Doing it in the background (instead of before <c>app.Run()</c>)
/// keeps a long migration from exceeding the Windows service start timeout; until it finishes the schema guard
/// answers data APIs with a clear 503. It also runs after the audit-checkpoint startup services.
/// </summary>
public sealed class VendorSchemaStartupService(
    VendorSchemaService service,
    ILogger<VendorSchemaStartupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await VendorSchemaStartup.EnforceAsync(service, logger, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is stopping; MigrateAsync itself is never cancelled once started.
        }
        catch (Exception exception)
        {
            // Never take the host down: the guard reports the state to operators instead.
            logger.LogError("اجرای محافظ Schema هنگام راه‌اندازی ناموفق بود ({ExceptionType}).", exception.GetType().Name);
        }
    }
}
