using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Errors;
using Faranou.Vendor.Host.Schema;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Faranou.Vendor.Host.DatabaseRecovery;

/// <summary>
/// Pre-login database recovery API (<c>/api/system/database-recovery</c>) and MFA-admin recovery routes.
/// <para>
/// Handlers take <see cref="HttpContext"/> (no bound body / <see cref="IAntiforgery"/> parameter) so Minimal API
/// does not attach endpoint antiforgery metadata that would run inside <c>UseAntiforgery()</c> before our
/// guards. Instead each POST runs the strict order: loopback (IP + Host) -> X-Faranou-Setup-Challenge ->
/// exact Origin -> manual <see cref="IAntiforgery.ValidateRequestAsync(HttpContext)"/>, returning the canonical
/// 12-key ProblemDetails with <c>Cache-Control: no-store</c>.
/// </para>
/// </summary>
public static class DatabaseRecoveryEndpoints
{
    public const string BasePath = "/api/system/database-recovery";
    public const string ReadRatePolicy = "vendor-db-recovery-read";
    public const string MutateRatePolicy = "vendor-db-recovery-mutate";
    public const string AntiforgeryPath = BasePath + "/antiforgery";
    public const string StatusPath = BasePath + "/status";
    public const string DiagnosePath = BasePath + "/diagnose";
    public const string SaveConnectionPath = BasePath + "/connection/save";
    public const string PrepareMigrationPath = BasePath + "/migration-identity/prepare";
    public const string ApplyMigrationsPath = BasePath + "/migrations/apply";
    public const string AdminStatusPath = BasePath + "/admin/status";
    public const string AdminApplyPath = BasePath + "/admin/apply";
    public const string AdminDiagnosePath = BasePath + "/admin/diagnose";

    public static IEndpointRouteBuilder MapDatabaseRecoveryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // 1. GET /antiforgery (pre-login read: loopback only)
        endpoints.MapGet(AntiforgeryPath, async Task (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!DatabaseRecoveryGuard.IsLoopback(context))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.AccessDenied, StatusCodes.Status403Forbidden,
                    "صدور توکن ضدجعل بازیابی فقط از رایانهٔ محلی (localhost یا آی‌پی loopback) مجاز است.");
                return;
            }

            var tokens = context.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(context);
            await DatabaseRecoveryGuard.WriteJsonAsync(context, new { requestToken = tokens.RequestToken });
        })
        .AllowAnonymous()
        .RequireRateLimiting(ReadRatePolicy);

        // 2. GET /status (pre-login read: loopback only; returns booleans/timestamp only, never CS/login/server)
        endpoints.MapGet(StatusPath, async Task (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!DatabaseRecoveryGuard.IsLoopback(context))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.AccessDenied, StatusCodes.Status403Forbidden,
                    "مشاهدهٔ وضعیت ذخیرهٔ بازیابی فقط از رایانهٔ محلی مجاز است.");
                return;
            }

            var store = context.RequestServices.GetRequiredService<IDatabaseRecoveryStore>();
            DatabaseRecoveryEnvelope? saved = null;
            var readable = true;
            try
            {
                saved = await store.LoadAsync(context.RequestAborted);
            }
            catch (DatabaseRecoveryStoreException storeEx)
            {
                readable = false;
                context.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("Faranou.Vendor.Host.DatabaseRecovery.Status")
                    .LogWarning("Recovery store status read failed ({ExceptionType}).", storeEx.GetType().Name);
            }

            await DatabaseRecoveryGuard.WriteJsonAsync(context, new
            {
                hasSavedConnection = !string.IsNullOrWhiteSpace(saved?.RuntimeConnection),
                hasSavedMigrationConnection = !string.IsNullOrWhiteSpace(saved?.MigrationConnection),
                updatedAtUtc = saved?.SavedAtUtc,
                readable
            });
        })
        .AllowAnonymous()
        .RequireRateLimiting(ReadRatePolicy);

        // 3. POST /diagnose (read-only four-stage probe: mutate guard applies as a POST)
        endpoints.MapPost(DiagnosePath, async Task (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!await DatabaseRecoveryGuard.TryAuthorizePreLoginAsync(context))
            {
                return;
            }

            var body = await DatabaseRecoveryGuard.ReadJsonAsync<DatabaseDiagnoseRequest>(context);
            if (body is null)
            {
                await DatabaseRecoveryGuard.WriteBadBodyAsync(context);
                return;
            }

            var configuration = context.RequestServices.GetRequiredService<IConfiguration>();
            if (!RecoveryInputValidator.TryValidateTarget(
                    body.Server, body.Database, configuration, out _, out _, out var targetError))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest, targetError);
                return;
            }

            if (!RecoveryInputValidator.TryValidateAuth(
                    body.AuthMode, body.UserName, out _, out var authError))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest, authError);
                return;
            }

            var diagnoser = context.RequestServices.GetRequiredService<IDatabaseRecoveryDiagnoser>();
            try
            {
                var result = await diagnoser.DiagnoseAsync(body, context.RequestAborted);
                await DatabaseRecoveryGuard.WriteJsonAsync(context, result);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                context.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("Faranou.Vendor.Host.DatabaseRecovery.Diagnose")
                    .LogWarning("Database recovery diagnose failed ({ExceptionType}).", exception.GetType().FullName);
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.DatabaseUnavailable, StatusCodes.Status503ServiceUnavailable,
                    "عیب‌یابی دیتابیس کامل نشد؛ وضعیت سرویس SQL Server و شبکه را بررسی کنید.");
            }
        })
        .AllowAnonymous()
        .RequireRateLimiting(ReadRatePolicy)
        .DisableAntiforgery();

        // 4. POST /connection/save (least-privilege Runtime only; DP encrypted; atomic; audit + .audit fallback)
        endpoints.MapPost(SaveConnectionPath, async Task (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!await DatabaseRecoveryGuard.TryAuthorizePreLoginAsync(context))
            {
                return;
            }

            var body = await DatabaseRecoveryGuard.ReadJsonAsync<SaveRuntimeConnectionRequest>(context);
            if (body is null)
            {
                await DatabaseRecoveryGuard.WriteBadBodyAsync(context);
                return;
            }

            if (!body.ConfirmSave)
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.BadRequest, StatusCodes.Status400BadRequest,
                    "ذخیرهٔ اتصال Runtime فقط پس از تأیید صریح شما انجام می‌شود؛ کادر تأیید ذخیره اتصال را فعال کنید.");
                return;
            }

            var configuration = context.RequestServices.GetRequiredService<IConfiguration>();
            if (!RecoveryInputValidator.TryValidateTarget(
                    body.Server, body.Database, configuration, out var server, out var database, out var targetError))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest, targetError);
                return;
            }

            if (!RecoveryInputValidator.TryValidateAuth(
                    body.AuthMode, body.UserName, out var authMode, out var authError))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest, authError);
                return;
            }

            if (authMode == "sql" && !RecoveryInputValidator.TryValidatePassword(body.Password, out var passwordError))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest, passwordError);
                return;
            }

            var runtimeBuilder = RecoveryConnectionStrings.Build(
                server, database, authMode, body.UserName, body.Password,
                connectTimeoutSeconds: 10, pooling: true);

            // Prove a fresh, non-pooled connection to the target database and verify least privilege before saving.
            var proofBuilder = new SqlConnectionStringBuilder(runtimeBuilder.ConnectionString) { Pooling = false };
            int sysadmin = 0, dbOwner = 0, ddlAdmin = 0;
            try
            {
                await using var connection = new SqlConnection(proofBuilder.ConnectionString);
                await connection.OpenAsync(context.RequestAborted);
                await using var command = connection.CreateCommand();
                command.CommandTimeout = 10;
                command.CommandText =
                    "SELECT CAST(IS_SRVROLEMEMBER('sysadmin') AS int), CAST(IS_MEMBER('db_owner') AS int), CAST(IS_MEMBER('db_ddladmin') AS int)";
                await using var reader = await command.ExecuteReaderAsync(context.RequestAborted);
                if (await reader.ReadAsync(context.RequestAborted))
                {
                    sysadmin = Convert.ToInt32(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture);
                    dbOwner = Convert.ToInt32(reader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture);
                    ddlAdmin = Convert.ToInt32(reader.GetValue(2), System.Globalization.CultureInfo.InvariantCulture);
                }
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                var failure = SqlFailureDiagnosis.Classify(exception);
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, failure.Code, failure.Status,
                    failure.Code switch
                    {
                        ErrorCatalog.DatabaseAccessDenied => "اتصال به دیتابیس هدف برقرار نشد؛ مطمئن شوید نام دیتابیس درست است و حساب Runtime به آن دسترسی دارد.",
                        ErrorCatalog.DatabasePermissionDenied => "حساب اتصال Runtime برای خواندن ساختار دیتابیس هدف مجوز کافی ندارد.",
                        _ => failure.UserMessage
                    });
                return;
            }

            if (sysadmin == 1 || dbOwner == 1 || ddlAdmin == 1)
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest,
                    "این حساب مجوز مدیریتی (sysadmin، db_owner یا db_ddladmin) دارد و نمی‌تواند به‌عنوان حساب Runtime ذخیره شود. حساب Runtime باید فقط دارای نقش‌های کم‌اختیار db_datareader و db_datawriter (و دسترسی فقط‌افزودنی به لاگ Audit با نقش VendorAuditAppendOnly) باشد؛ مجوز تغییر ساختار DDL فقط روی هویت Migration جداگانه در گام ۳ قرار می‌گیرد.");
                return;
            }

            var store = context.RequestServices.GetRequiredService<IDatabaseRecoveryStore>();
            try
            {
                // Passes null for migrationConnection so store keeps previous migration CS ONLY when same server/db.
                await store.SaveRuntimeConnectionAsync(
                    runtimeBuilder.ConnectionString, migrationConnection: null, context.RequestAborted);
            }
            catch (DatabaseRecoveryStoreException storeEx)
            {
                var storeCode = storeEx.Code == "config_invalid" ? ErrorCatalog.ConfigInvalid : ErrorCatalog.FileSystemError;
                var storeStatus = storeEx.Code == "config_invalid" ? StatusCodes.Status400BadRequest : StatusCodes.Status500InternalServerError;
                await DatabaseRecoveryGuard.WriteRefusalAsync(context, storeCode, storeStatus, storeEx.SafeMessageFa);
                return;
            }

            var (auditRecorded, localAuditRecorded) = await RecoveryAuditRecorder.TryRecordAsync(
                context, store, "connection-save", "saved", "vendor.database.recovery.saved");
            var message = (auditRecorded
                ? "اتصال Runtime رمزنگاری‌شده ذخیره شد و رویداد آن در زنجیرهٔ Audit دیتابیس ثبت شد."
                : localAuditRecorded
                    ? "اتصال Runtime رمزنگاری‌شده ذخیره شد. ثبت Audit در دیتابیس در دسترس نبود؛ رکورد محلی امنی بدون راز در پروندهٔ .audit کنار فایل بازیابی نوشته شد."
                    : "اتصال Runtime رمزنگاری‌شده ذخیره شد، اما ثبت Audit (نه در دیتابیس و نه در پروندهٔ محلی) انجام نشد؛ لاگ سرور را بررسی کنید.") +
                 " برای استفادهٔ دائمی این اتصال جدید توسط نشست اصلی برنامه، پس از اتمام گام ۴ سرویس Vendor را یک بار راه‌اندازی مجدد کنید.";

            await DatabaseRecoveryGuard.WriteJsonAsync(context,
                new SaveRuntimeConnectionResponse(true, auditRecorded, localAuditRecorded, message));
        })
        .AllowAnonymous()
        .RequireRateLimiting(MutateRatePolicy)
        .DisableAntiforgery();

        // 5. POST /migration-identity/prepare (separate migration login via existing EnsureAsync)
        endpoints.MapPost(PrepareMigrationPath, async Task (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!await DatabaseRecoveryGuard.TryAuthorizePreLoginAsync(context))
            {
                return;
            }

            var body = await DatabaseRecoveryGuard.ReadJsonAsync<PrepareMigrationIdentityRequest>(context);
            if (body is null)
            {
                await DatabaseRecoveryGuard.WriteBadBodyAsync(context);
                return;
            }

            if (!body.ConfirmPrepareMigrationIdentity)
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.BadRequest, StatusCodes.Status400BadRequest,
                    "ساخت یا آماده‌سازی هویت Migration فقط پس از تأیید صریح شما انجام می‌شود؛ کادر تأیید را فعال کنید.");
                return;
            }

            var configuration = context.RequestServices.GetRequiredService<IConfiguration>();
            if (!RecoveryInputValidator.TryValidateTarget(
                    body.Server, body.Database, configuration, out var server, out var database, out var targetError))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest, targetError);
                return;
            }

            var store = context.RequestServices.GetRequiredService<IDatabaseRecoveryStore>();
            DatabaseRecoveryEnvelope? saved;
            try
            {
                saved = await store.LoadAsync(context.RequestAborted);
            }
            catch (DatabaseRecoveryStoreException storeEx)
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.FileSystemError, StatusCodes.Status500InternalServerError, storeEx.SafeMessageFa);
                return;
            }

            if (string.IsNullOrWhiteSpace(saved?.RuntimeConnection))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest,
                    "ابتدا در گام ۲ اتصال Runtime را ذخیره کنید؛ هویت Migration جداگانه برای همان دیتابیس و متفاوت از کاربر Runtime ساخته می‌شود.");
                return;
            }

            var savedRuntime = new SqlConnectionStringBuilder(saved.RuntimeConnection);
            if (!string.Equals(savedRuntime.DataSource, server, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(savedRuntime.InitialCatalog, database, StringComparison.OrdinalIgnoreCase))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest,
                    "مقصد انتخاب‌شده در این گام با سرور و دیتابیس اتصال Runtime ذخیره‌شده در گام ۲ یکسان نیست؛ همان سرور و دیتابیس را وارد کنید تا هویت Migration روی همان دیتابیس Vendor ساخته شود.");
                return;
            }

            var runtimeLoginForComparison = savedRuntime.IntegratedSecurity
                ? "IntegratedWindowsRuntimeIdentity"
                : savedRuntime.UserID;
            if (!Faranou.Vendor.Host.VendorDevelopmentMigrationIdentity.TryResolveLoginName(
                    body.MigrationUserName, runtimeLoginForComparison, out var loginName, out var loginError))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest, loginError);
                return;
            }

            if (!string.IsNullOrEmpty(body.MigrationPassword))
            {
                if (!RecoveryInputValidator.TryValidatePassword(body.MigrationPassword, out var migrationPasswordError) ||
                    string.Equals(body.MigrationPassword, loginName, StringComparison.OrdinalIgnoreCase))
                {
                    await DatabaseRecoveryGuard.WriteRefusalAsync(
                        context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest,
                        string.Equals(body.MigrationPassword, loginName, StringComparison.OrdinalIgnoreCase)
                            ? "گذرواژهٔ هویت Migration نباید برابر نام Login آن باشد."
                            : migrationPasswordError);
                    return;
                }
            }

            SqlConnectionStringBuilder setupBuilder;
            if (body.UseWindowsSetupAuth)
            {
                setupBuilder = new SqlConnectionStringBuilder
                {
                    DataSource = server,
                    InitialCatalog = "master",
                    IntegratedSecurity = true,
                    Encrypt = true,
                    TrustServerCertificate = true,
                    Pooling = false,
                    ConnectTimeout = 15,
                    PersistSecurityInfo = false,
                    ConnectRetryCount = 0,
                    ApplicationName = "Faranou Vendor Database Recovery Setup"
                };
            }
            else
            {
                if (!RecoveryInputValidator.TryValidateAuth(
                        "sql", body.SetupUserName, out _, out var setupUserError))
                {
                    await DatabaseRecoveryGuard.WriteRefusalAsync(
                        context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest, setupUserError);
                    return;
                }

                if (!RecoveryInputValidator.TryValidatePassword(body.SetupPassword, out var setupPasswordError))
                {
                    await DatabaseRecoveryGuard.WriteRefusalAsync(
                        context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest,
                        string.IsNullOrEmpty(body.SetupPassword)
                            ? "برای اتصال مدیریتی DBA با نام کاربری SQL، گذرواژهٔ DBA الزامی است (گذرواژه هرگز ذخیره نمی‌شود)."
                            : setupPasswordError);
                    return;
                }

                setupBuilder = new SqlConnectionStringBuilder
                {
                    DataSource = server,
                    InitialCatalog = "master",
                    IntegratedSecurity = false,
                    UserID = body.SetupUserName!.Trim(),
                    Password = body.SetupPassword!,
                    Encrypt = true,
                    TrustServerCertificate = true,
                    Pooling = false,
                    ConnectTimeout = 15,
                    PersistSecurityInfo = false,
                    ConnectRetryCount = 0,
                    ApplicationName = "Faranou Vendor Database Recovery Setup"
                };
            }

            try
            {
                // Existing product logic: DDL-capable identity ONLY on target DB, roles db_ddladmin + reader + writer,
                // refuses sysadmin / db_owner / db_securityadmin / db_accessadmin, ownership marker, rollback of fresh login on failure.
                var result = await Faranou.Vendor.Host.VendorDevelopmentMigrationIdentity.EnsureAsync(
                    setupBuilder,
                    database,
                    loginName,
                    string.IsNullOrEmpty(body.MigrationPassword) ? null : body.MigrationPassword,
                    context.RequestAborted,
                    savedConnectionString: saved.MigrationConnection);

                // Guarantee DENY VIEW ANY DATABASE also for reused (not freshly created) logins, using master-scoped DBA connection.
                await EnsureDenyViewAnyDatabaseAsync(setupBuilder, loginName, context.RequestAborted);

                // Persist ONLY the verified migration connection string (encrypted inside store); DBA credentials are never kept.
                await store.SaveMigrationConnectionAsync(result.ConnectionString, context.RequestAborted);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                throw;
            }
            catch (Faranou.Vendor.Host.VendorMigrationIdentityException identityEx)
            {
                // Curated Persian product message (contains at most the validated login identifier, never passwords or CS).
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest, identityEx.Message);
                return;
            }
            catch (DatabaseRecoveryStoreException storeEx)
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.FileSystemError, StatusCodes.Status500InternalServerError, storeEx.SafeMessageFa);
                return;
            }
            catch (Exception exception) when (exception is SqlException or InvalidOperationException or TimeoutException)
            {
                context.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("Faranou.Vendor.Host.DatabaseRecovery.Prepare")
                    .LogWarning("Preparing migration identity failed ({ExceptionType}).", exception.GetType().Name);
                var failure = SqlFailureDiagnosis.Classify(exception, preferDdlPermissionCode: true);
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, failure.Code, failure.Status,
                    failure.Code switch
                    {
                        ErrorCatalog.DatabaseAuthenticationFailed => "ورود به SQL Server با حساب DBA ارائه‌شده ناموفق بود؛ نام کاربری یا گذرواژهٔ DBA را بررسی کنید.",
                        ErrorCatalog.DatabaseAccessDenied => "حساب DBA به master یا دیتابیس هدف دسترسی ندارد.",
                        ErrorCatalog.DatabasePermissionDenied or ErrorCatalog.DdlPermissionDenied =>
                            "حساب DBA مجوز لازم برای ساخت/مدیریت Login، کاربر دیتابیس و اعطای نقش‌های Migration ندارد.",
                        ErrorCatalog.DatabaseUnavailable => "اتصال به سرور SQL Server برقرار نشد؛ وضعیت شبکه و سرویس SQL را بررسی کنید.",
                        _ => "آماده‌سازی هویت Migration روی دیتابیس هدف کامل نشد؛ لاگ سرور را با نوع خطا بررسی کنید."
                    });
                return;
            }

            _ = await RecoveryAuditRecorder.TryRecordAsync(
                context, store, "prepare-migration-identity", "succeeded", "vendor.database.recovery.migration");

            await DatabaseRecoveryGuard.WriteJsonAsync(context, new PrepareMigrationIdentityResponse(
                true,
                "هویت Migration مجزا روی همان دیتابیس Vendor با نقش‌های db_ddladmin، db_datareader و db_datawriter و محدودیت DENY VIEW ANY DATABASE آماده و اتصال آن رمزنگاری‌شده ذخیره شد؛ حساب Runtime تغییری نکرد."));
        })
        .AllowAnonymous()
        .RequireRateLimiting(MutateRatePolicy)
        .DisableAntiforgery();

        // 6. POST /migrations/apply (official VendorSchemaService.ApplyAsync allow-list, separate migration CS required)
        endpoints.MapPost(ApplyMigrationsPath, async Task (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!await DatabaseRecoveryGuard.TryAuthorizePreLoginAsync(context))
            {
                return;
            }

            var body = await DatabaseRecoveryGuard.ReadJsonAsync<ApplyMigrationsRequest>(context);
            if (body is null)
            {
                await DatabaseRecoveryGuard.WriteBadBodyAsync(context);
                return;
            }

            if (!body.ConfirmApplyMigrations)
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.BadRequest, StatusCodes.Status400BadRequest,
                    "اعمال Migration فقط با گزینهٔ تأیید صریح فعال انجام می‌شود.");
                return;
            }

            var store = context.RequestServices.GetRequiredService<IDatabaseRecoveryStore>();
            DatabaseRecoveryEnvelope? saved;
            try
            {
                saved = await store.LoadAsync(context.RequestAborted);
            }
            catch (DatabaseRecoveryStoreException storeEx)
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.FileSystemError, StatusCodes.Status500InternalServerError, storeEx.SafeMessageFa);
                return;
            }

            if (string.IsNullOrWhiteSpace(saved?.RuntimeConnection) || string.IsNullOrWhiteSpace(saved.MigrationConnection))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest,
                    "برای اعمال Migration از این ویزارد باید ابتدا اتصال Runtime (گام ۲) و اتصال هویت Migration مجزا (گام ۳) در پوشهٔ رمزنگاری‌شده ذخیره شده باشند؛ DDL هرگز با حساب کم‌اختیار Runtime اجرا نمی‌شود.");
                return;
            }

            var applyResult = await RunPreLoginApplyAsync(context, saved.RuntimeConnection, saved.MigrationConnection);
            if (applyResult is null)
            {
                return;
            }

            _ = await RecoveryAuditRecorder.TryRecordAsync(
                context, store, "apply-migrations", applyResult.Outcome, "vendor.database.recovery.apply");

            await DatabaseRecoveryGuard.WriteJsonAsync(context, applyResult);
        })
        .AllowAnonymous()
        .RequireRateLimiting(MutateRatePolicy)
        .DisableAntiforgery();

        // MFA-admin endpoints — NOT public (RequireAuthorization with AdministratorsManage policy).
        endpoints.MapGet(AdminStatusPath, async Task (
            HttpContext context,
            VendorSchemaService service) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var status = await service.GetStatusAsync(allowCached: false, context.RequestAborted);
            await DatabaseRecoveryGuard.WriteJsonAsync(context, new
            {
                mode = service.Options.Mode.ToString(),
                state = status.State.ToString(),
                pendingCount = status.Pending.Count,
                pending = status.Pending,
                reviewRequired = status.ReviewRequired,
                canApplyInConfirmMode = service.Options.Mode == VendorSchemaUpdateMode.Confirm &&
                                        status.State == VendorSchemaState.UpdateRequired,
                failureCode = service.LastFailureCode
            });
        })
        .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.AdministratorsManage))
        .DisableAntiforgery();

        endpoints.MapPost(AdminApplyPath, async Task (
            HttpContext context,
            VendorSchemaService service) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var antiforgery = context.RequestServices.GetRequiredService<IAntiforgery>();
            try
            {
                await antiforgery.ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.BadRequest, StatusCodes.Status400BadRequest,
                    "توکن ضدجعل درخواست مدیر معتبر نیست؛ توکن CSRF را تازه‌سازی کنید.");
                return;
            }

            var body = await DatabaseRecoveryGuard.ReadJsonAsync<AdminApplyMigrationsRequest>(context);
            if (body is null)
            {
                await DatabaseRecoveryGuard.WriteBadBodyAsync(context);
                return;
            }

            if (service.Options.Mode != VendorSchemaUpdateMode.Confirm)
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.BadRequest, StatusCodes.Status409Conflict,
                    "اعمال Migration از مسیر مدیر فقط در حالت SchemaUpdate:Mode=Confirm مجاز است (همان قاعدهٔ مسیر استاندارد پنل Schema). در حالت Auto به‌روزرسانی‌های امن در راه‌اندازی یا مسیر استاندارد انجام می‌شوند.");
                return;
            }

            if (!body.Confirmed || !body.BackupAcknowledged)
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.BadRequest, StatusCodes.Status400BadRequest,
                    "اعمال از مدیر نیازمند تأیید صریح (confirmed) و تأیید پشتیبان‌گیری (backupAcknowledged) است.");
                return;
            }

            Guid? actorUserId = Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
                ? id
                : null;
            var result = await service.ApplyAsync("database-recovery-admin", actorUserId, context.RequestAborted);
            await DatabaseRecoveryGuard.WriteJsonAsync(context, MapApplyResult(result));
        })
        .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.AdministratorsManage))
        .DisableAntiforgery();

        endpoints.MapPost(AdminDiagnosePath, async Task (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var antiforgery = context.RequestServices.GetRequiredService<IAntiforgery>();
            try
            {
                await antiforgery.ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.BadRequest, StatusCodes.Status400BadRequest,
                    "توکن ضدجعل درخواست مدیر معتبر نیست؛ توکن CSRF را تازه‌سازی کنید.");
                return;
            }

            // Reads target server/database ONLY from current configuration (never from public recovery store).
            var configuration = context.RequestServices.GetRequiredService<IConfiguration>();
            var configuredCs = configuration.GetConnectionString("VendorDb");
            string server = string.Empty;
            string database = string.Empty;
            var currentIntegrated = false;
            string? currentUser = null;
            string? currentPassword = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(configuredCs))
                {
                    var builder = new SqlConnectionStringBuilder(configuredCs);
                    server = builder.DataSource;
                    database = builder.InitialCatalog;
                    currentIntegrated = builder.IntegratedSecurity;
                    currentUser = builder.UserID;
                    currentPassword = builder.Password;
                }
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                // Fall through to Persian refusal below.
            }

            DatabaseDiagnoseRequest? body = null;
            if (context.Request.ContentType?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true)
            {
                body = await DatabaseRecoveryGuard.ReadJsonAsync<DatabaseDiagnoseRequest>(context);
            }

            var useIntegrated = body?.AuthMode?.Equals("integrated", StringComparison.OrdinalIgnoreCase) == true ||
                (string.IsNullOrWhiteSpace(body?.AuthMode) && currentIntegrated);
            var authMode = useIntegrated ? "integrated" : (string.IsNullOrWhiteSpace(body?.AuthMode) ? "sql" : body.AuthMode);
            var userName = useIntegrated ? null : (string.IsNullOrWhiteSpace(body?.UserName) ? currentUser : body.UserName);
            var password = useIntegrated ? null : (!string.IsNullOrEmpty(body?.Password) ? body!.Password : currentPassword);

            if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(database))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest,
                    "اتصال دیتابیس فعلی در تنظیمات سرور پیکربندی نشده است.");
                return;
            }

            var diagnoser = context.RequestServices.GetRequiredService<IDatabaseRecoveryDiagnoser>();
            try
            {
                var result = await diagnoser.DiagnoseAsync(
                    new DatabaseDiagnoseRequest(server, database, authMode, userName, password, null),
                    context.RequestAborted);
                await DatabaseRecoveryGuard.WriteJsonAsync(context, result);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                context.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("Faranou.Vendor.Host.DatabaseRecovery.AdminDiagnose")
                    .LogWarning("Admin recovery diagnose failed ({ExceptionType}).", exception.GetType().FullName);
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.DatabaseUnavailable, StatusCodes.Status503ServiceUnavailable,
                    "آزمون اتصال به دیتابیس فعلی ناموفق بود؛ وضعیت سرویس SQL Server را بررسی کنید.");
            }
        })
        .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.AdministratorsManage))
        .DisableAntiforgery();

        return endpoints;
    }

    private static async Task<ApplyMigrationsResponse?> RunPreLoginApplyAsync(
        HttpContext context,
        string runtimeConnection,
        string migrationConnection)
    {
        var scopeFactory = context.RequestServices.GetRequiredService<IServiceScopeFactory>();
        var options = context.RequestServices.GetRequiredService<VendorSchemaUpdateOptions>();
        var timeProvider = context.RequestServices.GetRequiredService<TimeProvider>();
        var loggerFactory = context.RequestServices.GetRequiredService<ILoggerFactory>();

        try
        {
            using var service = new RecoveryVendorSchemaService(
                scopeFactory,
                runtimeConnection,
                migrationConnection,
                options,
                timeProvider,
                loggerFactory.CreateLogger<VendorSchemaService>());

            var result = await service.ApplyAsync("database-recovery-panel", actorUserId: null, context.RequestAborted);
            return MapApplyResult(result, fromPreLogin: true);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            loggerFactory.CreateLogger("Faranou.Vendor.Host.DatabaseRecovery.Apply")
                .LogError("Pre-login migration apply failed unexpectedly ({ExceptionType}).", exception.GetType().Name);
            await DatabaseRecoveryGuard.WriteRefusalAsync(
                context, ErrorCatalog.SchemaUpdateFailed, StatusCodes.Status503ServiceUnavailable,
                "اجرای به‌روزرسانی دیتابیس به علت خطای پیش‌بینی‌نشده متوقف شد؛ هیچ متن خطای خام دیتابیس در پاسخ قرار نمی‌گیرد. لاگ سرور را بررسی کنید.");
            return null;
        }
    }

    private static ApplyMigrationsResponse MapApplyResult(VendorSchemaApplyResult result, bool fromPreLogin = false)
    {
        switch (result.Outcome)
        {
            case VendorSchemaApplyOutcome.Applied:
                return new ApplyMigrationsResponse(
                    result.Outcome.ToString(),
                    result.Migrations,
                    null,
                    result.AuditRecorded,
                    "Migrationهای مجاز با موفقیت روی مقصد تأییدشده اعمال شدند و ساختار دیتابیس به نسخهٔ برنامه رسید." +
                    (fromPreLogin ? " برای استفادهٔ دائمی اتصال ذخیره‌شده توسط کل سرویس، سرویس Vendor را یک بار راه‌اندازی مجدد کنید." : string.Empty));

            case VendorSchemaApplyOutcome.NothingToDo:
                return new ApplyMigrationsResponse(
                    result.Outcome.ToString(),
                    result.Migrations,
                    null,
                    result.AuditRecorded,
                    "ساختار دیتابیس از قبل به‌روز است و هیچ Migration معلقی اعمال نشد.");

            case VendorSchemaApplyOutcome.Refused:
            {
                var failure = SqlFailureDiagnosis.FromApplyResult(result.ErrorCode);
                var extra = result.ErrorCode switch
                {
                    ErrorCatalog.DatabaseNotProvenVendor =>
                        " این دیتابیس خالی یا تأییدنشده است و مسیر خودکار/بازیابی هرگز دیتابیس خالی را مقداردهی اولیه نمی‌کند.",
                    ErrorCatalog.DestructiveMigrationRequiresReview =>
                        " برای بازبینی، پیش از تغییر، روی سرور فرمان فقط‌گزارش database-status را اجرا کنید.",
                    _ => string.Empty
                };
                return new ApplyMigrationsResponse(
                    result.Outcome.ToString(),
                    result.Migrations,
                    result.ErrorCode,
                    result.AuditRecorded,
                    failure.UserMessage + extra);
            }

            default:
            {
                var failure = SqlFailureDiagnosis.FromApplyResult(result.ErrorCode);
                return new ApplyMigrationsResponse(
                    result.Outcome.ToString(),
                    result.Migrations,
                    result.ErrorCode,
                    result.AuditRecorded,
                    failure.UserMessage);
            }
        }
    }

    private static async Task EnsureDenyViewAnyDatabaseAsync(
        SqlConnectionStringBuilder setupBuilder,
        string loginName,
        CancellationToken cancellationToken)
    {
        var masterBuilder = new SqlConnectionStringBuilder(setupBuilder.ConnectionString)
        {
            InitialCatalog = "master",
            Pooling = false
        };
        await using var connection = new SqlConnection(masterBuilder.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "DECLARE @sql nvarchar(max) = N'DENY VIEW ANY DATABASE TO ' + QUOTENAME(@login); EXEC sys.sp_executesql @sql;";
        command.Parameters.Add(new SqlParameter("@login", System.Data.SqlDbType.NVarChar, 128) { Value = loginName });
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

/// <summary>
/// Pre-<c>UseAuthentication</c> and pre-<c>UseRateLimiter</c> boundary for all <c>/api/system/database-recovery*</c> routes:
/// registers <c>Cache-Control: no-store</c> via <c>OnStarting</c> (so 429/401/403/500 answers are also non-cacheable) and
/// strips ONLY Identity session cookies from non-admin pre-login requests so cookie validation / SecurityStamp /
/// VendorAdminSession queries never touch a dead SQL Server on this surface. Antiforgery cookies are kept.
/// </summary>
public static class DatabaseRecoveryPipeline
{
    public static IApplicationBuilder UseDatabaseRecoveryPreAuthenticationBoundary(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments(DatabaseRecoveryEndpoints.BasePath, StringComparison.OrdinalIgnoreCase))
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers.CacheControl = "no-store";
                    context.Response.Headers.Pragma = "no-cache";
                    return Task.CompletedTask;
                });

                var isAdminRoute = context.Request.Path.StartsWithSegments(
                    DatabaseRecoveryEndpoints.BasePath + "/admin", StringComparison.OrdinalIgnoreCase);
                if (!isAdminRoute)
                {
                    StripIdentityCookies(context);
                }
            }

            await next(context);
        });

    private static void StripIdentityCookies(HttpContext context)
    {
        if (!context.Request.Headers.TryGetValue("Cookie", out var cookieHeader) || cookieHeader.Count == 0)
        {
            return;
        }

        var retained = new List<string>();
        foreach (var raw in cookieHeader)
        {
            if (string.IsNullOrEmpty(raw))
            {
                continue;
            }

            foreach (var part in raw.Split(';'))
            {
                var trimmed = part.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                var separator = trimmed.IndexOf('=');
                var name = separator > 0 ? trimmed[..separator].Trim() : trimmed;
                if (name is "__Host-Faranou.Vendor.Auth" or "__Host-Faranou.Vendor.TwoFactor" or "__Host-Faranou.Vendor.RememberMfa")
                {
                    continue;
                }

                retained.Add(trimmed);
            }
        }

        if (retained.Count == 0)
        {
            context.Request.Headers.Remove("Cookie");
        }
        else
        {
            context.Request.Headers["Cookie"] = string.Join("; ", retained);
        }
    }
}

/// <summary>Shared guard primitives (loopback IP+Host, challenge, exact Origin, antiforgery, 12-key writer).</summary>
internal static class DatabaseRecoveryGuard
{
    public static bool IsLoopback(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var host = context.Request.Host.Host;
        var isLocalHost = string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                         (IPAddress.TryParse(host.Trim('[', ']'), out var hostAddress) && IPAddress.IsLoopback(hostAddress));
        if (!isLocalHost)
        {
            return false;
        }

        if (context.Connection.RemoteIpAddress is not { } remoteIp || !IPAddress.IsLoopback(remoteIp))
        {
            return false;
        }

        if (context.Connection.LocalIpAddress is { } localIp && !IPAddress.IsLoopback(localIp))
        {
            return false;
        }

        return true;
    }

    public static bool HasExactOrigin(HttpContext context)
    {
        var values = context.Request.Headers["Origin"];
        if (values.Count != 1)
        {
            return false;
        }

        var origin = values[0];
        if (string.IsNullOrWhiteSpace(origin) || string.Equals(origin, "null", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, context.Request.Scheme, StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            (uri.AbsolutePath.Length > 0 && !string.Equals(uri.AbsolutePath, "/", StringComparison.Ordinal)) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        var uriHost = uri.Host.Trim('[', ']');
        var requestHost = context.Request.Host.Host.Trim('[', ']');
        if (!string.Equals(uriHost, requestHost, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var uriPort = uri.IsDefaultPort ? DefaultPort(uri.Scheme) : uri.Port;
        var requestPort = context.Request.Host.Port ?? DefaultPort(context.Request.Scheme);
        return uriPort == requestPort;
    }

    public static async Task<bool> TryAuthorizePreLoginAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";

        if (!IsLoopback(context))
        {
            await WriteRefusalAsync(
                context, ErrorCatalog.AccessDenied, StatusCodes.Status403Forbidden,
                "مسیرهای بازیابی اتصال پیش از ورود فقط از رایانهٔ محلی (loopback و نام localhost) در دسترس هستند.");
            return false;
        }

        var challenge = context.RequestServices.GetRequiredService<VendorDatabaseRecoveryChallenge>();
        if (!challenge.TryValidate(context.Request.Headers[VendorDatabaseRecoveryChallenge.HeaderName]))
        {
            await WriteRefusalAsync(
                context, ErrorCatalog.AccessDenied, StatusCodes.Status403Forbidden,
                "کد امنیتی بازیابی (X-Faranou-Setup-Challenge) نامعتبر، ناقص یا منقضی است؛ کد فعلی را از کنسول همان فرایند اجراشوندهٔ Vendor در رایانهٔ سرور بخوانید.");
            return false;
        }

        if (!HasExactOrigin(context))
        {
            await WriteRefusalAsync(
                context, ErrorCatalog.AccessDenied, StatusCodes.Status403Forbidden,
                "سرآیند Origin درخواست با مبدأ دقیق همین نشست (همان پروتکل، نام میزبان و پورت) تطابق ندارد.");
            return false;
        }

        var antiforgery = context.RequestServices.GetRequiredService<IAntiforgery>();
        try
        {
            await antiforgery.ValidateRequestAsync(context);
        }
        catch (AntiforgeryValidationException)
        {
            await WriteRefusalAsync(
                context, ErrorCatalog.BadRequest, StatusCodes.Status400BadRequest,
                "توکن امنیتی ضدجعل (CSRF) معتبر نیست؛ ابتدا از مسیر GET /api/system/database-recovery/antiforgery توکن تازه بگیرید و دوباره تلاش کنید.");
            return false;
        }

        return true;
    }

    public static async Task<T?> ReadJsonAsync<T>(HttpContext context) where T : class
    {
        try
        {
            return await context.Request.ReadFromJsonAsync<T>(
                ApiErrorResponses.JsonOptions, context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is JsonException or BadHttpRequestException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    public static Task WriteBadBodyAsync(HttpContext context) =>
        WriteRefusalAsync(
            context, ErrorCatalog.BadRequest, StatusCodes.Status400BadRequest,
            "ساختار JSON ارسال‌شده در بدنهٔ درخواست معتبر نیست یا فیلدهای آن به شکل مورد انتظار نیست.");

    public static async Task WriteRefusalAsync(
        HttpContext context, string catalogCode, int status, string? messageFa = null)
    {
        context.Response.Headers.CacheControl = "no-store";
        var classification = ErrorCatalog.Resolve(catalogCode, status);
        var correlationId = ApiErrorResponses.GetOrCreateCorrelationId(context);
        await ApiErrorResponses.WriteProblemAsync(context, classification, correlationId, messageFa);
    }

    public static async Task WriteJsonAsync<T>(HttpContext context, T payload, int status = StatusCodes.Status200OK)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";
        await JsonSerializer.SerializeAsync(context.Response.Body, payload, ApiErrorResponses.JsonOptions, context.RequestAborted);
    }

    private static int DefaultPort(string scheme) =>
        string.Equals(scheme, "https", StringComparison.OrdinalIgnoreCase) ? 443 :
        string.Equals(scheme, "http", StringComparison.OrdinalIgnoreCase) ? 80 : -1;
}

/// <summary>
/// Best-effort DB audit via <see cref="IVendorAuditWriter"/> (bounded by a short timeout so a half-open SQL Server never
/// hangs the HTTP request); if it fails, appends a fixed-shape, secret-free line to the local <c>.audit</c> file.
/// Only exception type names reach logs.
/// </summary>
internal static class RecoveryAuditRecorder
{
    public static async Task<(bool AuditRecorded, bool LocalAuditRecorded)> TryRecordAsync(
        HttpContext context,
        IDatabaseRecoveryStore store,
        string stepName,
        string outcome,
        string actionCode)
    {
        var correlationId = ApiErrorResponses.GetOrCreateCorrelationId(context);
        var scopeFactory = context.RequestServices.GetRequiredService<IServiceScopeFactory>();
        var loggerFactory = context.RequestServices.GetRequiredService<ILoggerFactory>();
        var logger = loggerFactory.CreateLogger("Faranou.Vendor.Host.DatabaseRecovery.Audit");

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            await using var scope = scopeFactory.CreateAsyncScope();
            var auditWriter = scope.ServiceProvider.GetRequiredService<IVendorAuditWriter>();
            await auditWriter.AppendAsync(
                new VendorAuditWriteRequest(
                    ActorUserId: null,
                    ActionCode: actionCode,
                    SubjectType: "DatabaseRecovery",
                    SubjectId: null,
                    CorrelationId: correlationId,
                    MetadataJson: null),
                timeout.Token);
            return (true, false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                "Vendor audit writer unavailable during local recovery ({ExceptionType}); recording local secret-free audit entry.",
                exception.GetType().FullName);
        }

        try
        {
            await store.AppendLocalAuditAsync(
                new LocalRecoveryAuditEntry(
                    DateTimeOffset.UtcNow,
                    stepName,
                    outcome,
                    "local-fallback",
                    correlationId,
                    "loopback-recovery"),
                context.RequestAborted);
            return (false, true);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception localException)
        {
            logger.LogError(
                "Local .audit fallback also failed during database recovery ({ExceptionType}).",
                localException.GetType().FullName);
            return (false, false);
        }
    }
}
