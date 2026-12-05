using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;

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
    public const string ReviewRequiredCode = "schema_review_required";

    private const string UpdateRequiredMessage =
        "ساختار دیتابیس با نسخه برنامه هم‌خوان نیست و باید به‌روزرسانی شود. تا پایان به‌روزرسانی، بخش‌های داده در دسترس نیستند.";

    private const string UpdateInProgressMessage =
        "به‌روزرسانی خودکار دیتابیس در حال انجام است. چند لحظه بعد دوباره تلاش کنید.";

    private const string UpdateUnsafeMessage =
        "دیتابیس قابل اثبات به‌عنوان دیتابیس Vendor نیست؛ به‌روزرسانی خودکار انجام نمی‌شود. با مدیر سامانه تماس بگیرید.";

    private const string ReviewRequiredMessage =
        "به‌روزرسانی در انتظار شامل عملیاتی است که ممکن است داده را حذف یا بازنویسی کند؛ این تغییر هرگز خودکار یا از پنل اعمال نمی‌شود. مدیر پایگاه داده باید آن را بررسی و دستی اعمال کند. " +
        "برای دیدن دیتابیسی که برنامه می‌خواند و نام Migrationهای در انتظار، روی سرور فرمان database-status را اجرا کنید؛ این فرمان فقط گزارش می‌دهد و چیزی را تغییر نمی‌دهد.";

    private const string UpdateFailedMessage =
        "به‌روزرسانی خودکار دیتابیس ناموفق بود. لاگ سرور را بررسی کنید یا با مدیر سامانه تماس بگیرید.";

    private const string DdlPermissionMessage =
        "حساب اتصال برنامه مجوز تغییر ساختار دیتابیس ندارد. مدیر سامانه باید اتصال جداگانهٔ ConnectionStrings:VendorMigrationDb را با مجوز تغییر ساختار تنظیم و برنامه را دوباره اجرا کند.";

    private const string SignInNeedsUpdateMessage =
        "ورود ممکن نیست، چون ساختار دیتابیس از نسخهٔ برنامه عقب‌تر است. مدیر سامانه باید Migrationهای در انتظار را اعمال کند (حالت SchemaUpdate:Mode=Auto یا ابزار رسمی استقرار).";

    // SQL Server: 207 invalid column name, 208 invalid object name.
    private const int InvalidColumnError = 207;
    private const int InvalidObjectError = 208;

    /// <summary>
    /// Answers a clear 503 while the schema is behind, instead of a raw SQL exception. Data APIs are blocked in
    /// every active mode. Sign-in depends on identity tables, so in Auto mode it waits for the upgrade too. Everything
    /// else stays open (an administrator has to sign in to confirm, see the state, revoke a session or leave) and only
    /// a request that really hits a missing table or column, including while the session cookie is validated, gets
    /// the same clear answer.
    /// </summary>
    public static IApplicationBuilder UseVendorSchemaGuard(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var service = context.RequestServices.GetRequiredService<VendorSchemaService>();
            var path = context.Request.Path;
            var mode = service.Options.Mode;
            var blockedUntilCurrent = IsGuardedPath(path) ||
                (mode == VendorSchemaUpdateMode.Auto && IsSignInPath(path));

            if (mode == VendorSchemaUpdateMode.Off)
            {
                await next();
                return;
            }

            if (!blockedUntilCurrent)
            {
                // The database is only read when the request actually fails on a missing table or column.
                try
                {
                    await next();
                }
                catch (Exception exception) when (!context.Response.HasStarted && IsMissingSchema(exception))
                {
                    var behind = await service.GetStatusAsync(allowCached: false, context.RequestAborted);
                    if (behind.Pending.Count == 0)
                    {
                        throw;
                    }

                    context.RequestServices.GetRequiredService<ILoggerFactory>()
                        .CreateLogger(typeof(VendorSchemaEndpoints))
                        .LogError(
                            "درخواست به‌علت عقب‌بودن ساختار دیتابیس ناموفق بود؛ {Count} Migration در انتظار: {Pending}.",
                            behind.Pending.Count,
                            string.Join(", ", behind.Pending));
                    var (blockedCode, blockedMessage) = Explain(behind, service);
                    context.Response.Clear();
                    await WriteBlockedAsync(
                        context,
                        blockedCode,
                        blockedCode == UpdateRequiredCode &&
                            mode == VendorSchemaUpdateMode.Confirm &&
                            IsSignInPath(path)
                            ? SignInNeedsUpdateMessage
                            : blockedMessage);
                }

                return;
            }

            var status = await service.GetStatusAsync(allowCached: true, context.RequestAborted);
            if (status.State is VendorSchemaState.UpToDate or VendorSchemaState.Unavailable)
            {
                await next();
                return;
            }

            var (code, message) = Explain(status, service);
            await WriteBlockedAsync(context, code, message);
        });

    /// <summary>Stable code and Persian explanation for a database that is not current.</summary>
    private static (string Code, string Message) Explain(VendorSchemaStatus status, VendorSchemaService service)
    {
        var code = status.State switch
        {
            VendorSchemaState.Unsafe => UpdateUnsafeCode,
            VendorSchemaState.ReviewRequired => ReviewRequiredCode,
            _ => service.LastFailureCode is not null ? UpdateFailedCode : UpdateRequiredCode,
        };
        var message = code switch
        {
            UpdateUnsafeCode => UpdateUnsafeMessage,
            ReviewRequiredCode => ReviewRequiredMessage,
            UpdateFailedCode when service.LastFailureCode == VendorSchemaService.DdlPermissionDeniedCode =>
                DdlPermissionMessage,
            UpdateFailedCode => UpdateFailedMessage,
            _ when service.Options.Mode == VendorSchemaUpdateMode.Auto => UpdateInProgressMessage,
            _ => UpdateRequiredMessage,
        };
        return (code, message);
    }

    private static Task WriteBlockedAsync(HttpContext context, string code, string message)
    {
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.RetryAfter = "30";
        return context.Response.WriteAsJsonAsync(new { error = code, message }, context.RequestAborted);
    }

    private static bool IsMissingSchema(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException { Number: InvalidColumnError or InvalidObjectError })
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsGuardedPath(PathString path) =>
        path.StartsWithSegments("/api") &&
        !path.StartsWithSegments("/api/auth") &&
        !path.StartsWithSegments("/api/bootstrap") &&
        !path.StartsWithSegments("/api/system") &&
        // The Development database-setup tool must stay reachable on an empty database (state Unsafe):
        // it is the tool that creates the Vendor database in the first place.
        !path.StartsWithSegments("/api/development");

    /// <summary>
    /// Every authentication API except the ones a browser needs to show the sign-in page, revoke sessions and leave:
    /// new endpoints under <c>/api/auth</c> are therefore covered without being listed.
    /// </summary>
    internal static bool IsSignInPath(PathString path) =>
        path.StartsWithSegments("/api/auth") &&
        !path.StartsWithSegments("/api/auth/antiforgery") &&
        !path.StartsWithSegments("/api/auth/me") &&
        !path.StartsWithSegments("/api/auth/logout") &&
        !path.StartsWithSegments("/api/auth/sessions");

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
                        migrationCount = lastApply.Migrations.Count,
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

public enum VendorSchemaStartupResult
{
    /// <summary>Mode is not Auto: nothing is read or applied at startup.</summary>
    Skipped,
    UpToDate,
    Applied,
    /// <summary>Not applied: the apply failed or was refused; the guard keeps explaining it.</summary>
    NotApplied,
    /// <summary>Unsafe (not provably Vendor) or ReviewRequired: never auto-applied, by design.</summary>
    Blocked,
    /// <summary>The database stayed unreachable for the whole retry budget.</summary>
    Unavailable,
    /// <summary>
    /// The database cannot be used because of a permanent problem (login rejected, database or permission missing,
    /// missing configuration). Neither retrying nor restarting helps, so nothing is retried and the host is not stopped.
    /// </summary>
    Misconfigured,
}

/// <summary>Bounded exponential backoff used when the database is unreachable at startup.</summary>
public sealed record VendorSchemaStartupPolicy(int MaxAttempts, TimeSpan InitialDelay, TimeSpan MaxDelay)
{
    /// <summary>Six attempts over roughly two minutes (5s, 10s, 20s, 40s, 60s between them).</summary>
    public static VendorSchemaStartupPolicy Default { get; } =
        new(6, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60));

    internal TimeSpan DelayBefore(int attempt)
    {
        var ticks = InitialDelay.Ticks * (1L << Math.Min(attempt - 1, 20));
        return TimeSpan.FromTicks(Math.Min(ticks, MaxDelay.Ticks));
    }
}

/// <summary>Startup policy. Auto applies in the background right after start; the others only report.</summary>
public static class VendorSchemaStartup
{
    public static async Task<VendorSchemaStartupResult> EnforceAsync(
        VendorSchemaService service,
        ILogger logger,
        CancellationToken cancellationToken,
        VendorSchemaStartupPolicy? policy = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(logger);

        // Only Auto does work at startup. Confirm/Off stay lazy: the schema guard and the status endpoint read the
        // state on demand, so a development host never waits on a database round trip before it starts listening.
        if (service.Options.Mode != VendorSchemaUpdateMode.Auto) return VendorSchemaStartupResult.Skipped;

        policy ??= VendorSchemaStartupPolicy.Default;
        delay ??= Task.Delay;
        for (var attempt = 1; ; attempt++)
        {
            var status = await service.GetStatusAsync(allowCached: false, cancellationToken);
            if (status is { State: VendorSchemaState.Unavailable, Permanent: true })
            {
                return VendorSchemaStartupResult.Misconfigured;
            }

            switch (status.State)
            {
                case VendorSchemaState.UpToDate:
                    return VendorSchemaStartupResult.UpToDate;

                case VendorSchemaState.UpdateRequired:
                {
                    // The outcome is also kept on the service: a failure does not stop the host, it makes the
                    // schema guard answer 503 with a clear message instead of raw SQL errors.
                    var result = await service.ApplyAsync("startup-auto", null, cancellationToken);
                    logger.LogWarning("نتیجه به‌روزرسانی خودکار دیتابیس Vendor: {Outcome} ({Code}).", result.Outcome, result.ErrorCode);
                    if (result.Outcome is VendorSchemaApplyOutcome.Applied or VendorSchemaApplyOutcome.NothingToDo)
                    {
                        return VendorSchemaStartupResult.Applied;
                    }

                    // Only "could not reach the target" is retried; a refusal for safety reasons or a failed
                    // migration is final and is never repeated blindly.
                    if (result.ErrorCode is not (VendorSchemaService.MigrationTargetUnavailableCode or "schema_state_unavailable"))
                    {
                        return VendorSchemaStartupResult.NotApplied;
                    }

                    break;
                }

                case VendorSchemaState.Unsafe:
                case VendorSchemaState.ReviewRequired:
                    // Migration ids are build metadata, not connection data; server and database names stay out
                    // of the log and are printed only by the operator command.
                    logger.LogWarning(
                        "دیتابیس Vendor خودکار به‌روزرسانی نمی‌شود ({State})؛ {Count} Migration در انتظار: {Pending}. " +
                        "نیازمند بازبینی دستی: [{ReviewRequired}]. برای دیدن سرور و دیتابیس هدف بدون هیچ تغییری فرمان database-status را اجرا کنید.",
                        status.State,
                        status.Pending.Count,
                        string.Join(", ", status.Pending),
                        string.Join(", ", status.ReviewRequired));
                    return VendorSchemaStartupResult.Blocked;
            }

            if (attempt >= policy.MaxAttempts)
            {
                return VendorSchemaStartupResult.Unavailable;
            }

            var wait = policy.DelayBefore(attempt);
            logger.LogWarning(
                "دیتابیس Vendor در دسترس نیست؛ تلاش {Attempt} از {Max} و تلاش مجدد پس از {Seconds} ثانیه.",
                attempt,
                policy.MaxAttempts,
                (int)wait.TotalSeconds);
            await delay(wait, cancellationToken);
        }
    }
}

/// <summary>
/// Runs the Auto policy after the host started. Doing it in the background (instead of before <c>app.Run()</c>)
/// keeps a long migration from exceeding the Windows service start timeout; until it finishes the schema guard
/// answers data APIs with a clear 503. If the database stays unreachable for the whole retry budget the host is
/// stopped with a non-zero exit code so a supervisor (Windows service recovery, systemd, IIS) restarts it and the
/// check is retried; a host that stays up without ever migrating would fail every request later with raw SQL errors.
/// </summary>
public class VendorSchemaStartupService(
    VendorSchemaService service,
    IHostApplicationLifetime lifetime,
    ILogger<VendorSchemaStartupService> logger,
    VendorSchemaStartupPolicy? policy = null,
    Func<TimeSpan, CancellationToken, Task>? delay = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var result = await VendorSchemaStartup.EnforceAsync(service, logger, stoppingToken, policy, delay);
            if (result == VendorSchemaStartupResult.Misconfigured)
            {
                // Restarting cannot fix a rejected login or a missing database; staying up keeps health checks and
                // the logs readable for the operator instead of a restart loop.
                logger.LogCritical(
                    "دیتابیس Vendor به‌علت مشکل دائمی پیکربندی/دسترسی قابل استفاده نیست (ورود، دیتابیس یا مجوز)؛ تلاش مجدد یا راه‌اندازی مجدد کمکی نمی‌کند. پیکربندی اتصال را اصلاح کنید.");
            }
            else if (result == VendorSchemaStartupResult.Unavailable)
            {
                logger.LogCritical(
                    "دیتابیس Vendor پس از تلاش‌های مکرر در دسترس نبود؛ برنامه برای راه‌اندازی مجدد توسط سرویس‌دهنده متوقف می‌شود.");
                StopHost();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is stopping; MigrateAsync itself is never cancelled once started.
        }
        catch (Exception exception)
        {
            // An unexpected failure must not silently leave a host without any schema handling: report it, and
            // let the guard describe the state. (Unreachable database is handled above, not here.)
            logger.LogError("اجرای محافظ Schema هنگام راه‌اندازی ناموفق بود ({ExceptionType}).", exception.GetType().Name);
        }
    }

    /// <summary>Seam for tests: stopping the host must not change the exit code of the test process.</summary>
    protected virtual void StopHost()
    {
        Environment.ExitCode = 1;
        lifetime.StopApplication();
    }
}
