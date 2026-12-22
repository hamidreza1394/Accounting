using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Errors;
using Faranou.Vendor.Host.Schema;
using Faranou.Vendor.Persistence;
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

    /// <summary>
    /// Serializes migration-identity Prepare per recovery store directory (cross-host/process-instance safe for this
    /// app instance) so two concurrent Prepares on the same ExpectedRevision cannot both run SQL provisioning before
    /// either commits its store revision. Revision and RuntimeConnection are ALWAYS re-read inside this lock.
    /// </summary>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> PrepareGates =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Test-only seam invoked after pre-login Apply finished and before post-Apply store reload.</summary>
    internal static Func<HttpContext, Task>? AfterPreLoginApplyBeforeStoreReloadForTests { get; set; }

    /// <summary>Test-only seam invoked inside pre-login Apply right before the pre-DDL recovery store recheck.</summary>
    internal static Func<HttpContext, Task>? BeforePreLoginMigrationDdlForTests { get; set; }

    private sealed class PreLoginApplySnapshotChangedException : Exception;

    private static SemaphoreSlim GetPrepareGate(IConfiguration configuration) =>
        PrepareGates.GetOrAdd(ResolvePrepareGateKey(configuration), static _ => new SemaphoreSlim(1, 1));

    /// <summary>
    /// Resolves the Prepare serialization key from the store directory path only. When store directory resolution fails,
    /// returns a fixed non-secret constant key — NEVER a connection string (which could contain a SQL password in static keys).
    /// </summary>
    internal static string ResolvePrepareGateKey(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        try
        {
            return Path.GetFullPath(DatabaseRecoveryStore.ResolveStoreDirectory(configuration));
        }
        catch (Exception)
        {
            return "__faranou_database_recovery_store_gate_fallback__";
        }
    }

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
            var storeUnreadable = false;
            try
            {
                saved = await store.LoadAsync(context.RequestAborted);
            }
            catch (DatabaseRecoveryStoreException storeEx)
            {
                readable = false;
                storeUnreadable = storeEx.Code == DatabaseRecoveryStore.UnreadableStoreCode;
                context.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("Faranou.Vendor.Host.DatabaseRecovery.Status")
                    .LogWarning("Recovery store status read failed ({ExceptionType}).", storeEx.GetType().Name);
            }

            await DatabaseRecoveryGuard.WriteJsonAsync(context, new
            {
                hasSavedConnection = !string.IsNullOrWhiteSpace(saved?.RuntimeConnection),
                hasSavedMigrationConnection = !string.IsNullOrWhiteSpace(saved?.MigrationConnection),
                updatedAtUtc = saved?.SavedAtUtc,
                readable,
                storeUnreadable,
                revision = saved is null ? 0L : DatabaseRecoveryStore.GetRevision(saved)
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
            RecoveryConnectionStrings.ApplyTlsPolicy(runtimeBuilder);

            // Prove a fresh, non-pooled connection to the target database and verify least privilege before saving.
            var proofBuilder = new SqlConnectionStringBuilder(runtimeBuilder.ConnectionString) { Pooling = false };
            RuntimePrivilegeProbe? probe = null;
            try
            {
                await using var connection = new SqlConnection(proofBuilder.ConnectionString);
                await connection.OpenAsync(context.RequestAborted);
                probe = await RecoveryRuntimePrivilegePolicy.InspectAsync(connection, context.RequestAborted);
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

            var privilegeCheck = RecoveryRuntimePrivilegePolicy.Evaluate(probe!);
            if (!privilegeCheck.Allowed)
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest,
                    privilegeCheck.MessageFa);
                return;
            }

            var store = context.RequestServices.GetRequiredService<IDatabaseRecoveryStore>();
            long savedRevision;
            try
            {
                // Passes null for migrationConnection so store keeps previous migration CS ONLY when same server/db;
                // when replacing an explicitly quarantined unreadable store, store drops the old migration CS.
                // Revision is returned atomically by SaveRuntimeConnectionAsync under _ioLock for THIS exact envelope.
                savedRevision = await RunWithSchemaApplyLockAsync(
                    () => store.SaveRuntimeConnectionAsync(
                        runtimeBuilder.ConnectionString,
                        migrationConnection: null,
                        context.RequestAborted,
                        replaceUnreadableStore: body.ReplaceUnreadableStore),
                    context.RequestAborted);
            }
            catch (DatabaseRecoveryStoreException storeEx)
            {
                if (storeEx.Code == DatabaseRecoveryStore.UnreadableStoreCode)
                {
                    await DatabaseRecoveryGuard.WriteRefusalAsync(
                        context, ErrorCatalog.ConfigInvalid, StatusCodes.Status409Conflict,
                        storeEx.SafeMessageFa + " برای جایگزینی صریح، گزینهٔ جایگزینی فایل غیرقابل‌خواندن را در ویزارد فعال کنید (ارسال ReplaceUnreadableStore=true همراه با ConfirmSave=true).");
                    return;
                }

                if (storeEx.Code == DatabaseRecoveryStore.RevisionConflictCode)
                {
                    await DatabaseRecoveryGuard.WriteRefusalAsync(
                        context, ErrorCatalog.ConfigInvalid, StatusCodes.Status409Conflict, storeEx.SafeMessageFa);
                    return;
                }

                var storeCode = storeEx.Code == DatabaseRecoveryStore.ConfigInvalidCode ? ErrorCatalog.ConfigInvalid : ErrorCatalog.FileSystemError;
                var storeStatus = storeEx.Code == DatabaseRecoveryStore.ConfigInvalidCode ? StatusCodes.Status400BadRequest : StatusCodes.Status500InternalServerError;
                await DatabaseRecoveryGuard.WriteRefusalAsync(context, storeCode, storeStatus, storeEx.SafeMessageFa);
                return;
            }

            // Audit is written ONLY into the very target database of this connection (verified by DB_NAME());
            // if the account lacks INSERT on VendorAuditEvents (for example before DBA grants), it falls back to local .audit.
            var (auditRecorded, localAuditRecorded) = await RecoveryAuditRecorder.TryRecordAsync(
                context, store, "connection-save", "saved", "vendor.database.recovery.saved",
                targetConnectionString: runtimeBuilder.ConnectionString);
            var quarantineNote = body.ReplaceUnreadableStore
                ? " اگر پروندهٔ قبلی غیرقابل‌خواندن بود، نسخهٔ آن با نام جایگزین در همان پوشه قرنطینه شد و اتصال Migration قبلی آن حذف شد."
                : string.Empty;
            var message = (auditRecorded
                ? "اتصال Runtime رمزنگاری‌شده ذخیره شد و رویداد آن در زنجیرهٔ Audit همان دیتابیس مقصد ثبت شد."
                : localAuditRecorded
                    ? "اتصال Runtime رمزنگاری‌شده ذخیره شد. ثبت Audit در دیتابیس مقصد انجام نشد (دسترسی INSERT روی جدول Audit یا دسترس بودن دیتابیس); رکورد محلی امنی بدون راز در پروندهٔ .audit نوشته شد (auditRecorded=false)."
                    : "اتصال Runtime رمزنگاری‌شده ذخیره شد، اما ثبت Audit (نه در دیتابیس مقصد و نه در پروندهٔ محلی) انجام نشد؛ لاگ سرور را بررسی کنید.") +
                 quarantineNote +
                 " توجه مهم پیکربندی: پیکربندی صریح ConnectionStrings:VendorDb همیشه برنده است؛ اگر در تنظیمات سرویس مقدار صریح VendorDb به مقصد دیگری ست شده باشد، فقط ذخیره و Restart کافی نیست و اپراتور باید آن مقدار صریح را به مقصد درست اصلاح کند یا عمداً خالی/حذف کند تا اتصال فایل بازیابی بارگذاری شود (اتصال Migration ذخیره‌شده هم فقط هنگامی بارگذاری می‌شود که VendorMigrationDb صریح خالی و مقصدش هم‌سرور/هم‌دیتابیس با Runtime فعلی باشد). برای استفادهٔ دائمی توسط نشست اصلی برنامه پس از هماهنگی پیکربندی، سرویس Vendor را یک بار راه‌اندازی مجدد کنید.";

            await DatabaseRecoveryGuard.WriteJsonAsync(context,
                new SaveRuntimeConnectionResponse(true, auditRecorded, localAuditRecorded, message, savedRevision));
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
                var isUnreadable = storeEx.Code == DatabaseRecoveryStore.UnreadableStoreCode;
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, isUnreadable ? ErrorCatalog.ConfigInvalid : ErrorCatalog.FileSystemError,
                    isUnreadable ? StatusCodes.Status409Conflict : StatusCodes.Status500InternalServerError,
                    storeEx.SafeMessageFa);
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
            var requestedTargetBuilder = new SqlConnectionStringBuilder { DataSource = server, InitialCatalog = database };
            if (!DatabaseRecoveryStore.TargetsSameDatabase(saved.RuntimeConnection, requestedTargetBuilder.ConnectionString))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest,
                    "مقصد انتخاب‌شده در این گام با سرور و دیتابیس اتصال Runtime ذخیره‌شده در گام ۲ یکسان نیست؛ همان سرور و دیتابیس را وارد کنید تا هویت Migration روی همان دیتابیس Vendor ساخته شود.");
                return;
            }

            // Capture revision and exact Runtime string BEFORE any SQL work (atomic commit precondition for store save).
            var capturedRuntimeConnection = saved.RuntimeConnection!;
            var capturedRevision = DatabaseRecoveryStore.GetRevision(saved);
            if (!body.ExpectedRevision.HasValue || body.ExpectedRevision.Value != capturedRevision)
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status409Conflict,
                    "آماده‌سازی هویت Migration به نسخهٔ ذخیره‌شدهٔ بازیابی (revision) فعلی و مقصد مرورشده گره خورده است؛ نسخهٔ ارسال‌شده (expectedRevision) ناقص یا قدیمی است یا پس از مرور شما تغییر کرده است. وضعیت بازیابی را تازه‌سازی و مقصد را دوباره مرور کنید؛ هیچ تغییر یا DDL در SQL اجرا نشد.");
                return;
            }

            var runtimeLoginForComparison = savedRuntime.IntegratedSecurity
                ? "IntegratedWindowsRuntimeIdentity"
                : savedRuntime.UserID;

            // Omitted MigrationUserName gets a deterministic per-database login (never a shared server-wide default),
            // so preparing database B never reuses/rotates the migration login of database A on the same SQL instance.
            var requestedMigrationUserName = string.IsNullOrWhiteSpace(body.MigrationUserName)
                ? Faranou.Vendor.Host.VendorDevelopmentMigrationIdentity.DeriveDatabaseScopedLoginName(database)
                : body.MigrationUserName;
            if (!Faranou.Vendor.Host.VendorDevelopmentMigrationIdentity.TryResolveLoginName(
                    requestedMigrationUserName, runtimeLoginForComparison, out var loginName, out var loginError))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest, loginError);
                return;
            }

            // ALSO bind against the EFFECTIVE configured Runtime login of this running process (ConnectionStrings:VendorDb —
            // explicit override or startup-loaded value that AddVendorPersistence uses), which can point to the same database
            // with a DIFFERENT login than the store's Runtime. Never grant db_ddladmin to the effective active Runtime login.
            if (MatchesEffectiveConfiguredRuntimeLogin(loginName, configuration["ConnectionStrings:VendorDb"]))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest,
                    "نام Login درخواستی Migration با نام کاربری اتصال Runtime موثر این فرایند (ConnectionStrings:VendorDb) یکسان است؛ حساب Runtime فعال سرویس باید کم‌اختیار و بدون نقش db_ddladmin باقی بماند و پیکربندی صریح ConnectionStrings:VendorDb همچنان این Login را انتخاب می‌کند. از نام Login مجزای دیگری برای Migration استفاده کنید؛ پیش از اتصال به SQL و پیش از هر تغییر متوقف شد و هیچ تغییر یا DDL در SQL اجرا نشد.");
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

            if (body.UseWindowsSetupAuth)
            {
                // HTTP recovery Prepare requires a named SQL DBA setup account: refuse Windows setup auth up front
                // so the Development integrated fallback in EnsureAsync can never be reached from this HTTP route
                // (keeping the Development caller's own fallback untouched). No SQL connection is attempted here.
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest,
                    "آماده‌سازی هویت Migration در پنل بازیابی فقط با احراز هویت SQL (setupUserName و setupPassword برای حساب مدیریتی DBA) انجام می‌شود و از احراز هویت ویندوزی (useWindowsSetupAuth) پشتیبانی نمی‌کند؛ این محدودیت از بازگشت ضمنی به هویت ویندوزی یکپارچه و اجرای DENY VIEW ANY DATABASE روی Login ساخته‌نشده جلوگیری می‌کند. پیش از اجرای هر دستور SQL متوقف شد؛ هیچ تغییر یا DDL در SQL اجرا نشد.");
                return;
            }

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

            var setupBuilder = RecoveryConnectionStrings.BuildSetupMaster(
                server, integratedSecurity: false, userName: body.SetupUserName, password: body.SetupPassword);

            // Serialize Prepare per recovery store directory, and RE-VERIFY revision + Runtime AFTER acquiring the lock
            // and BEFORE any SQL so a losing concurrent Prepare never touches SQL logins with a stale snapshot.
            var prepareGate = GetPrepareGate(configuration);
            await prepareGate.WaitAsync(context.RequestAborted);
            try
            {
                DatabaseRecoveryEnvelope? lockedSaved;
                try
                {
                    lockedSaved = await store.LoadAsync(context.RequestAborted);
                }
                catch (DatabaseRecoveryStoreException storeEx)
                {
                    var isUnreadable = storeEx.Code == DatabaseRecoveryStore.UnreadableStoreCode;
                    await DatabaseRecoveryGuard.WriteRefusalAsync(
                        context, isUnreadable ? ErrorCatalog.ConfigInvalid : ErrorCatalog.FileSystemError,
                        isUnreadable ? StatusCodes.Status409Conflict : StatusCodes.Status500InternalServerError,
                        storeEx.SafeMessageFa + " پیش از اجرای هر دستور SQL متوقف شد؛ هیچ تغییر یا DDL در SQL اجرا نشد.");
                    return;
                }

                if (lockedSaved is null ||
                    string.IsNullOrWhiteSpace(lockedSaved.RuntimeConnection) ||
                    DatabaseRecoveryStore.GetRevision(lockedSaved) != capturedRevision ||
                    !string.Equals(lockedSaved.RuntimeConnection, capturedRuntimeConnection, StringComparison.Ordinal) ||
                    !DatabaseRecoveryStore.TargetsSameDatabase(lockedSaved.RuntimeConnection, requestedTargetBuilder.ConnectionString))
                {
                    await DatabaseRecoveryGuard.WriteRefusalAsync(
                        context, ErrorCatalog.ConfigInvalid, StatusCodes.Status409Conflict,
                        "یک درخواست آماده‌سازی هم‌زمان دیگر (یا ذخیرهٔ دیگری) اتصال Runtime یا نسخهٔ مخزن بازیابی (revision) را پیش از شروع این عملیات تغییر داد. برای جلوگیری از تغییر گذرواژهٔ Login هم‌زمان بر پایهٔ تصویر قدیمی، این درخواست متوقف شد؛ هیچ تغییر یا DDL در SQL اجرا نشد. وضعیت بازیابی (/status) را تازه‌سازی کنید، مقصد فعلی را مرور کنید و تأییدهای تازه را بزنید.");
                    return;
                }

                // Real SQL identity proof BEFORE EnsureAsync (and therefore BEFORE any role grant / user DDL):
                // TargetsSameDatabase compares connection-string DataSource/InitialCatalog OrdinalIgnoreCase, which
                // cannot tell apart two distinct databases named VendorDb vs vendordb on a case-sensitive SQL collation.
                // Compare what SQL Server itself reports on each opened connection (ServerName, DB_NAME(), service_broker_guid).
                var targetIdentityBuilder = new SqlConnectionStringBuilder(setupBuilder.ConnectionString)
                {
                    InitialCatalog = database,
                    Pooling = false
                };
                var savedRuntimeIdentity = await ReadSqlConnectionIdentityAsync(
                    lockedSaved.RuntimeConnection!, context.RequestAborted);
                var targetSqlIdentity = await ReadSqlConnectionIdentityAsync(
                    targetIdentityBuilder.ConnectionString, context.RequestAborted);
                if (!MatchesProvenDatabaseIdentity(savedRuntimeIdentity, targetSqlIdentity))
                {
                    context.RequestServices.GetService<ILoggerFactory>()
                        ?.CreateLogger("Faranou.Vendor.Host.DatabaseRecovery.Prepare")
                        .LogWarning(
                            "Prepare refused before EnsureAsync: SQL database identity unproven or mismatched between saved Runtime and setup target (RuntimeProven={RuntimeProven}, TargetProven={TargetProven}).",
                            savedRuntimeIdentity is { IsProven: true }, targetSqlIdentity is { IsProven: true });
                    await DatabaseRecoveryGuard.WriteRefusalAsync(
                        context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest,
                        "هویت واقعی دیتابیس گزارش‌شده توسط خود SQL Server (service_broker_guid، DB_NAME و SERVERPROPERTY('ServerName')) برای اتصال Runtime ذخیره‌شده و دیتابیس مقصد مدیریتی پیش از اعطای هرگونه مجوز یکسان اثبات نشد؛ ممکن است نام‌ها فقط در بزرگی حروف تفاوت داشته باشند اما در collation حساس به بزرگی حروف دو دیتابیس متفاوت باشند یا یکی از دو اتصال باز نشود. هیچ تغییر یا DDL در SQL اجرا نشد و هیچ Login یا کاربر دیتابیسی ساخته یا تغییر نداد و مخزن بازیابی هم تغییر نکرد؛ اتصال Runtime گام ۲ و مقصد را اصلاح و دوباره مرور کنید.");
                    return;
                }

                string preparedMessage = "";
                long revisionAfterPrepare = 0;
                var sqlIdentityEnsured = false;
                try
                {
                    var configuredExplicitMigration = configuration[VendorSchemaUpdateOptions.MigrationConnectionKey];
                    // Track configuration origin via explicit non-secret flag written ONLY when ApplyAsync itself filled
                    // VendorMigrationDb from the .dat store (never infer origin from comparing connection-string strings!).
                    var loadedFromStoreIntoConfig = string.Equals(
                        configuration[DatabaseRecoveryStartupConfiguration.StoreLoadedMigrationSourceKey],
                        "true",
                        StringComparison.Ordinal);
                    var hasExternalExplicitMigration = !string.IsNullOrWhiteSpace(configuredExplicitMigration) &&
                        !loadedFromStoreIntoConfig;

                    // Existing product logic: DDL-capable identity ONLY on target DB, roles db_ddladmin + reader + writer,
                    // refuses sysadmin / db_owner / db_securityadmin / db_accessadmin, ownership marker, rollback of fresh login on failure.
                    // explicitMigrationConnectionString tells provisioner never to rotate a login whose winning explicit password lives in config.
                    var result = await Faranou.Vendor.Host.VendorDevelopmentMigrationIdentity.EnsureAsync(
                        setupBuilder,
                        database,
                        loginName,
                        string.IsNullOrEmpty(body.MigrationPassword) ? null : body.MigrationPassword,
                        context.RequestAborted,
                        savedConnectionString: lockedSaved.MigrationConnection,
                        explicitMigrationConnectionString: hasExternalExplicitMigration ? configuredExplicitMigration : null);
                    sqlIdentityEnsured = true;

                    // HTTP recovery never adopts an integrated Windows identity fallback as its migration credential;
                    // refuse before the login-specific DENY step so DENY VIEW ANY DATABASE is never run on a non-existent login.
                    if (result.UsesIntegratedSecurity)
                    {
                        await DatabaseRecoveryGuard.WriteRefusalAsync(
                            context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest,
                            "نتیجهٔ آماده‌سازی به جای Login اختصاصی SQL از هویت ویندوزی یکپارچه (احراز هویت ویندوزی) استفاده کرد؛ پنل بازیابی اتصال Migration مبتنی بر هویت یکپارچه ویندوز را نمی‌پذیرد و DENY VIEW ANY DATABASE روی Login داده‌شده اجرا نمی‌شود.");
                        return;
                    }

                    // Guarantee DENY VIEW ANY DATABASE only for a named SQL Login (runs only when !result.UsesIntegratedSecurity).
                    await EnsureDenyViewAnyDatabaseAsync(setupBuilder, loginName, context.RequestAborted);

                    // Persist ONLY the verified migration connection string (encrypted inside store); DBA credentials are never kept.
                    // Atomic under store _ioLock: rejects stale revision / changed Runtime / different target DB than current Runtime.
                    try
                    {
                        revisionAfterPrepare = await RunWithSchemaApplyLockAsync(
                            () => store.SaveMigrationConnectionAsync(
                                result.ConnectionString,
                                context.RequestAborted,
                                expectedRevision: capturedRevision,
                                expectedRuntimeConnection: capturedRuntimeConnection),
                            context.RequestAborted);
                    }
                    catch (DatabaseRecoveryStoreException storeEx)
                    {
                        // SQL succeeded but the encrypted store did not commit this connection: never report success and never
                        // claim the generated password was saved. Record reconciliation evidence bound to the ORIGINAL target.
                        var localAuditOk = await TryAppendReconciliationLocalAuditAsync(store, context);
                        var targetAuditOk = await RecoveryAuditRecorder.TryRecordTargetOnlyAsync(
                            context, capturedRuntimeConnection, "vendor.database.recovery.prepare");
                        var reconciliation = BuildPrepareReconciliationMessage(
                            storeEx, loginName, server, database, localAuditOk, targetAuditOk);
                        var isRevision = storeEx.Code == DatabaseRecoveryStore.RevisionConflictCode;
                        var code = storeEx.Code == DatabaseRecoveryStore.ConfigInvalidCode ? ErrorCatalog.ConfigInvalid
                            : isRevision ? ErrorCatalog.ConfigInvalid
                            : ErrorCatalog.FileSystemError;
                        var status = isRevision ? StatusCodes.Status409Conflict
                            : storeEx.Code == DatabaseRecoveryStore.ConfigInvalidCode ? StatusCodes.Status400BadRequest
                            : StatusCodes.Status500InternalServerError;
                        await DatabaseRecoveryGuard.WriteRefusalAsync(context, code, status, reconciliation);
                        return;
                    }

                    preparedMessage = result.Message + " اتصال Migration فقط در صورت هم‌مقصدی با Runtime فعلی و خالی بودن VendorMigrationDb صریح پس از Restart بارگذاری می‌شود.";
                }
                catch (OperationCanceledException) when (sqlIdentityEnsured)
                {
                    // Cancellation AFTER SQL side effects already happened (during DENY or store save): persist a local
                    // reconciliation record with an independent token (RequestAborted is already cancelled) and rethrow.
                    _ = await TryAppendReconciliationLocalAuditAsync(store, context);
                    _ = await RecoveryAuditRecorder.TryRecordTargetOnlyAsync(
                        context, capturedRuntimeConnection, "vendor.database.recovery.prepare");
                    throw;
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception) when (sqlIdentityEnsured &&
                                                  exception is SqlException or InvalidOperationException or TimeoutException)
                {
                    // Failures AFTER EnsureAsync succeeded (sqlIdentityEnsured=true) — such as EnsureDenyViewAnyDatabaseAsync
                    // (line ~603) or a non-store failure from SaveMigrationConnectionAsync — can leave a new login, roles
                    // or rotated password in SQL while the store credential was NOT saved. Route them through the SAME
                    // reconciliation record (.audit local + target-bound attempt) and guidance as store-save failures (#42).
                    // Failures BEFORE sqlIdentityEnsured (EnsureAsync itself failing) keep generic SQL failure handling below.
                    context.RequestServices.GetService<ILoggerFactory>()
                        ?.CreateLogger("Faranou.Vendor.Host.DatabaseRecovery.Prepare")
                        .LogWarning("Post-SQL step in migration identity prepare failed ({ExceptionType}); recording reconciliation state.", exception.GetType().Name);

                    var localAuditOk = await TryAppendReconciliationLocalAuditAsync(store, context);
                    var targetAuditOk = await RecoveryAuditRecorder.TryRecordTargetOnlyAsync(
                        context, capturedRuntimeConnection, "vendor.database.recovery.prepare");
                    var causeText = exception is InvalidOperationException
                        ? "خطای فنی در ذخیرهٔ نهایی اتصال پس از آماده‌شدن هویت SQL رخ داد"
                        : "اجرای دستور SQL پس از ساخت/آماده‌سازی هویت (مانند DENY VIEW ANY DATABASE) ناموفق بود";
                    var reconciliation = BuildPrepareReconciliationMessage(
                        causeText, loginName, server, database, localAuditOk, targetAuditOk);
                    await DatabaseRecoveryGuard.WriteRefusalAsync(
                        context, ErrorCatalog.FileSystemError, StatusCodes.Status500InternalServerError, reconciliation);
                    return;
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
                    context, store, "prepare-migration-identity", "succeeded", "vendor.database.recovery.migration",
                    targetConnectionString: capturedRuntimeConnection);

                await DatabaseRecoveryGuard.WriteJsonAsync(context, new PrepareMigrationIdentityResponse(
                    true,
                    preparedMessage.Length > 0
                        ? preparedMessage
                        : "هویت Migration مجزا روی همان دیتابیس Vendor با نقش‌های db_ddladmin، db_datareader و db_datawriter و محدودیت DENY VIEW ANY DATABASE آماده و اتصال آن رمزنگاری‌شده ذخیره شد؛ حساب Runtime تغییری نکرد.",
                    revisionAfterPrepare));
            }
            finally
            {
                prepareGate.Release();
            }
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

            var schemaOptions = context.RequestServices.GetRequiredService<VendorSchemaUpdateOptions>();
            if (schemaOptions.Mode == VendorSchemaUpdateMode.Off)
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.BadRequest, StatusCodes.Status400BadRequest,
                    "در حالت SchemaUpdate:Mode=Off اعمال Migration از مسیر بازیابی غیرفعال است و هیچ DDL اجرا نمی‌شود؛ این کنترل سمت سرور اعمال می‌شود (تنظیمات استقرار را تغییر ندهید مگر با تصمیم مسئول سیستم و فرایند رسمی DBA).");
                return;
            }

            if (schemaOptions.Mode == VendorSchemaUpdateMode.Confirm && !body.BackupAcknowledged)
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.BadRequest, StatusCodes.Status400BadRequest,
                    "در حالت SchemaUpdate:Mode=Confirm اعمال Migration علاوه بر تأیید صریح (confirmApplyMigrations) نیازمند تأیید پشتیبان‌گیری (backupAcknowledged=true) است؛ گواهی تهیهٔ پشتیبان را فعال کنید (همان قرارداد پنل استاندارد Schema).");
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
                var isUnreadable = storeEx.Code == DatabaseRecoveryStore.UnreadableStoreCode;
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, isUnreadable ? ErrorCatalog.ConfigInvalid : ErrorCatalog.FileSystemError,
                    isUnreadable ? StatusCodes.Status409Conflict : StatusCodes.Status500InternalServerError,
                    storeEx.SafeMessageFa);
                return;
            }

            if (string.IsNullOrWhiteSpace(saved?.RuntimeConnection) || string.IsNullOrWhiteSpace(saved.MigrationConnection))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest,
                    "برای اعمال Migration از این ویزارد باید ابتدا اتصال Runtime (گام ۲) و اتصال هویت Migration مجزا (گام ۳) در پوشهٔ رمزنگاری‌شده ذخیره شده باشند؛ DDL هرگز با حساب کم‌اختیار Runtime اجرا نمی‌شود.");
                return;
            }

            // Independently bind the request's reviewed target (Server + Database) to the stored Runtime/Migration
            // snapshot on the server (never trust React/browser state alone). Zero DDL on missing/mismatched target.
            if (string.IsNullOrWhiteSpace(body.Server) || string.IsNullOrWhiteSpace(body.Database))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest,
                    "برای اعمال Migration باید سرور (Server) و نام دیتابیس (Database) مقصد مرورشده در این ویزارد ارسال شوند تا با مقصد اتصال‌های ذخیره‌شده بررسی شوند؛ هیچ DDL اجرا نشد.");
                return;
            }

            var configuration = context.RequestServices.GetRequiredService<IConfiguration>();
            if (!RecoveryInputValidator.TryValidateTarget(
                    body.Server, body.Database, configuration, out var requestedServer, out var requestedDatabase, out var targetError))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest, targetError);
                return;
            }

            var requestedTargetConnection = new SqlConnectionStringBuilder
            {
                DataSource = requestedServer,
                InitialCatalog = requestedDatabase
            }.ConnectionString;

            if (!DatabaseRecoveryStore.TargetsSameDatabase(saved!.RuntimeConnection!, requestedTargetConnection) ||
                !DatabaseRecoveryStore.TargetsSameDatabase(saved.MigrationConnection!, requestedTargetConnection))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest,
                    "مقصد درخواستی (سرور و دیتابیس) با مقصد اتصال Runtime یا Migration ذخیره‌شده در استور بازیابی یکسان نیست؛ اعمال Migration فقط با مقصد مرورشده و اتصال‌های همان مقصد مجاز است. مقصد را دوباره عیب‌یابی و مرور کنید؛ هیچ DDL اجرا نشد.");
                return;
            }

            var currentRevision = DatabaseRecoveryStore.GetRevision(saved);
            if (!body.ExpectedRevision.HasValue || body.ExpectedRevision.Value != currentRevision)
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status409Conflict,
                    "تأیید اعمال Migration به نسخهٔ ذخیره‌شدهٔ بازیابی (revision) فعلی گره خورده است؛ نسخه ارسال‌شده ناقص است یا پس از مرور شما تغییر کرده است. وضعیت بازیابی (/status) را تازه‌سازی کنید، مقصد فعلی را دوباره ببینید و صریح تأیید کنید؛ هیچ DDL اجرا نشد.");
                return;
            }

            // Apply ONLY the exact connection strings from the verified snapshot captured BEFORE SQL ran — never a new
            // concurrent Runtime target saved mid-flight (service_broker_guid equality between these runtime and migration
            // CS is also verified before any DDL inside ApplyAsync).
            var applyRuntimeConnection = saved!.RuntimeConnection!;
            var applyMigrationConnection = saved.MigrationConnection!;
            var revisionBeforeApply = currentRevision;
            var applyResult = await RunPreLoginApplyAsync(
                context, applyRuntimeConnection, applyMigrationConnection, revisionBeforeApply, requestedServer, requestedDatabase);
            if (applyResult is null)
            {
                return;
            }

            if (AfterPreLoginApplyBeforeStoreReloadForTests is { } afterApplyHook)
            {
                await afterApplyHook(context);
            }

            // Recovery attempt audit is also bound to the SAME proven target database (Runtime CS of snapshot),
            // never to host DI's VendorDbContext. If neither TryAuditAsync nor this write reached target DB,
            // the local owner-only .audit fallback records it and auditRecorded stays false.
            var extraAuditNeeded = !applyResult.AuditRecorded || applyResult.Outcome != VendorSchemaApplyOutcome.Applied.ToString();
            bool localAuditRecorded = applyResult.LocalAuditRecorded;
            if (extraAuditNeeded)
            {
                var (extraDbAudit, localFallback) = await RecoveryAuditRecorder.TryRecordAsync(
                    context, store, "apply-migrations", applyResult.Outcome, "vendor.database.recovery.apply",
                    targetConnectionString: saved.RuntimeConnection);
                localAuditRecorded = localAuditRecorded || localFallback;
                applyResult = applyResult with { AuditRecorded = applyResult.AuditRecorded || extraDbAudit };
            }

            applyResult = applyResult with { LocalAuditRecorded = !applyResult.AuditRecorded && localAuditRecorded };

            var messageSuffix = applyResult.AuditRecorded
                ? " (ثبت Audit در همان دیتابیس مقصد تأییدشده انجام شد.)"
                : localAuditRecorded
                    ? " (توجه صادقانه: رویداد Audit در دیتابیس مقصد ثبت نشد؛ رکورد محلی امنی بدون راز در پروندهٔ .audit ثبت شد و auditRecorded=false گزارش می‌شود. برای تکمیل دسترسی‌های Audit توسط DBA بخش مجوزهای Audit در README را ببینید.)"
                    : " (توجه صادقانه: رویداد Audit نه در دیتابیس مقصد و نه در پروندهٔ محلی .audit ثبت نشد؛ auditRecorded=false است.)";

            // Reload the store AFTER Apply so a concurrent Runtime save during SQL DDL is never silently reported as
            // restart-ready. SQL Outcome stays truthful for the reviewed DB; RestartTargetUnchanged=false tells the UI
            // and operator that the destination a later restart loads was NOT certified by this Apply.
            bool restartTargetUnchanged = true;
            bool restartTargetReloadFailed = false;
            bool restartTargetMissing = false;
            long? currentRevisionAfterApply = revisionBeforeApply;
            string? restartServer = requestedServer;
            string? restartDatabase = requestedDatabase;
            string restartCheckNote;
            try
            {
                var latest = await store.LoadAsync(context.RequestAborted);
                currentRevisionAfterApply = latest is null ? null : DatabaseRecoveryStore.GetRevision(latest);
                restartTargetMissing = latest is null || string.IsNullOrWhiteSpace(latest.RuntimeConnection);
                restartTargetUnchanged = !restartTargetMissing &&
                    DatabaseRecoveryStore.GetRevision(latest!) == revisionBeforeApply &&
                    string.Equals(latest!.RuntimeConnection, applyRuntimeConnection, StringComparison.Ordinal);
                if (restartTargetMissing)
                {
                    currentRevisionAfterApply = null;
                    // No saved Runtime exists in the store anymore (#43): do NOT substitute reviewed target into
                    // RestartTargetServer/Database — those describe the CURRENT stored target for Restart, not the old one.
                    restartServer = null;
                    restartDatabase = null;
                }
                else
                {
                    var rb = new SqlConnectionStringBuilder(latest!.RuntimeConnection!);
                    restartServer = rb.DataSource;
                    restartDatabase = rb.InitialCatalog;
                }
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception reloadException)
            {
                context.RequestServices.GetService<ILoggerFactory>()
                    ?.CreateLogger("Faranou.Vendor.Host.DatabaseRecovery.Apply")
                    .LogWarning("Post-apply recovery store reload failed ({ExceptionType}).", reloadException.GetType().FullName);
                restartTargetUnchanged = false;
                restartTargetReloadFailed = true;
                currentRevisionAfterApply = null;
                restartServer = null;
                restartDatabase = null;
            }

            var appliedDbBuilder = new SqlConnectionStringBuilder(applyRuntimeConnection);
            if (restartTargetUnchanged)
            {
                restartCheckNote =
                    $" مقصد اتصال Runtime ذخیره‌شده پس از پایان Apply نیز دوباره خوانده و بررسی شد و همان مقصد مرورشده ({appliedDbBuilder.InitialCatalog} روی {appliedDbBuilder.DataSource}، نسخهٔ {currentRevisionAfterApply}) باقی مانده است.";
            }
            else if (restartTargetReloadFailed)
            {
                // Reload itself failed -> post-Restart target and current store revision are UNKNOWN (null in DTO),
                // never claim reviewed server/database from before the reload as the verified current store state.
                // Outcome and Migrations stay truthful for the reviewed SQL database only. Distinct from the branch
                // below where reload SUCCEEDED and reported a DIFFERENT stored target (RestartTarget* non-null).
                restartCheckNote =
                    $" نتیجهٔ SQL در Outcome (مثل Applied) فقط دربارهٔ دیتابیس مرورشدهٔ اولیه ({appliedDbBuilder.InitialCatalog} روی سرور {appliedDbBuilder.DataSource}) صادق است؛ Migrationهای این عملیات فقط روی همان مقصد مرورشده اجرا یا ارزیابی شدند و هیچ دیتابیس دیگری توسط این Apply تغییر نکرد. " +
                    $"اما بازخوانی مخزن بازیابی پس از پایان Apply شکست خورد؛ بنابراین مقصد فعلی ذخیره‌شده برای Restart (Restart target) و نسخهٔ فعلی مخزن (CurrentRevision) از وضعیت قابل خواندن نیستند و در پاسخ عمداً نامشخص (null) گزارش می‌شوند و RestartTargetUnchanged هم false است. " +
                    "تطابق مقصد فعلی ذخیره‌شده با مقصد مرورشده قابل اثبات نیست؛ قبل از اتکا به Restart سرویس اصلی یا هر اقدام جدید، وضعیت بازیابی را از مسیر فقط‌خواندنی (/status) تازه‌سازی کنید، مقصد Runtime فعلی در مخزن را بررسی و در صورت نیاز مراحل مرور را تکرار کنید (پاسخ مکرر Apply روی دیتابیس متفاوت مجاز نیست مگر با مرور تازهٔ همان مقصد). همچنین کلیدهای صریح ConnectionStrings:VendorDb و VendorMigrationDb در پیکربندی مقدار همیشه برنده را در ذهن داشته باشید.";
            }
            else if (restartTargetMissing)
            {
                // Distinct from changed-target and reload-exception branches (#43): LoadAsync succeeded and reported NO saved Runtime.
                restartCheckNote =
                    $" نتیجهٔ SQL در Outcome فقط دربارهٔ دیتابیس مرورشدهٔ اولیه ({appliedDbBuilder.InitialCatalog} روی سرور {appliedDbBuilder.DataSource}) صادق است و Migrationهای این عملیات فقط روی همان دیتابیس مرورشده ({appliedDbBuilder.InitialCatalog}) اجرا یا ارزیابی شدند. " +
                    $"اما در بازخوانی موفق مخزن بازیابی پس از پایان Apply هیچ اتصال Runtime ذخیره‌شده‌ای در مخزن بازیابی وجود ندارد (پروندهٔ مخزن حذف یا خالی شده است)؛ بنابراین مقصد فعلی ذخیره‌شده برای Restart (RestartTargetServer و RestartTargetDatabase) و نسخهٔ مخزن (CurrentRevision) در این حالت نامشخص (null) گزارش می‌شوند نه مقصد مرورشدهٔ قبلی. " +
                    "این حالت با «تغییر مقصد» متفاوت است چون هیچ مقصدی برای Runtime در مخزن ثبت نشده است و RestartTargetUnchanged هم false است. پیش از Restart سرویس اصلی باید اتصال Runtime مقصد درست را در گام ۲ ویزارد ثبت کنید (یا اتصال صریح ConnectionStrings:VendorDb را بررسی کنید).";
            }
            else
            {
                restartCheckNote =
                    $" هشدار مهم تغییر مقصد Restart در میانهٔ اجرای Apply: Migrationهای این عملیات فقط برای مقصد مرورشدهٔ اولیه (دیتابیس {appliedDbBuilder.InitialCatalog} روی سرور {appliedDbBuilder.DataSource}) اجرا یا ارزیابی شدند و هرگز به مقصد جدیدی نرفتند. " +
                    $"اما پس از اتمام Apply مشخص شد اتصال Runtime ذخیره‌شده در مخزن بازیابی (یا نسخهٔ revision آن یا قابلیت خواندن فایل آن برای اثبات تطابق) دیگر همان تصویر مرورشده نیست؛ مقصد فعلی ذخیره‌شده برای بارگذاری پس از Restart (Restart target) سرور «{restartServer}» و دیتابیس «{restartDatabase}» (نسخهٔ فعلی revision: {(currentRevisionAfterApply?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "نامشخص")}) است. " +
                    "نتیجهٔ SQL اعلام‌شده در Outcome (مثل Applied) فقط دربارهٔ دیتابیس مرورشدهٔ قبلی صادق است و هرگز نباید این وضعیت را به عنوان «آماده‌سازی دیتابیس مقصد جدید یا آمادگی برای Restart روی مقصد جدید» تفسیر کنید. " +
                    $"دیتابیس مقصد جدید «{restartDatabase}» روی «{restartServer}» توسط این Apply مورد بررسی/اعمال Migration قرار نگرفته است؛ قبل از Restart برای استفادهٔ سرویس اصلی، مقصد فعلی را در گام‌های ۲ تا ۴ ویزارد دوباره عیب‌یابی، ذخیره، مرور و (در صورت نیاز) روی همان مقصد جدید Apply کنید. همچنین کلیدهای صریح ConnectionStrings:VendorDb و VendorMigrationDb در پیکربندی مقدار همیشه برنده را در ذهن داشته باشید.";
            }

            await DatabaseRecoveryGuard.WriteJsonAsync(context, applyResult with
            {
                Message = applyResult.Message + messageSuffix + restartCheckNote,
                RestartTargetUnchanged = restartTargetUnchanged,
                CurrentRevision = currentRevisionAfterApply,
                RestartTargetServer = restartServer,
                RestartTargetDatabase = restartDatabase
            });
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
            var adminConfig = context.RequestServices.GetRequiredService<IConfiguration>();
            string? adminVendorServer = null;
            string? adminVendorDatabase = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(adminConfig["ConnectionStrings:VendorDb"]))
                {
                    var adminRtBuilder = new SqlConnectionStringBuilder(adminConfig["ConnectionStrings:VendorDb"]);
                    adminVendorServer = adminRtBuilder.DataSource;
                    adminVendorDatabase = adminRtBuilder.InitialCatalog;
                }
            }
            catch (ArgumentException)
            {
                // Fall back to generic configured-VendorDb guidance below without host/database names.
            }

            await DatabaseRecoveryGuard.WriteJsonAsync(context, MapApplyResult(
                result, fromPreLogin: false, reviewedServer: adminVendorServer, reviewedDatabase: adminVendorDatabase));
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

            var adminRequest = BuildAdminDiagnoseRequest(body, server, database, authMode, userName, password);
            if (!RecoveryInputValidator.TryValidateTrustedTarget(
                    adminRequest.Server, adminRequest.Database, out _, out _, out var trustedFormatError))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest, trustedFormatError);
                return;
            }

            if (!RecoveryInputValidator.TryValidateAuth(
                    adminRequest.AuthMode, adminRequest.UserName, out _, out var adminAuthError))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest, adminAuthError);
                return;
            }

            if (string.Equals(adminRequest.AuthMode, "sql", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrEmpty(adminRequest.Password))
            {
                await DatabaseRecoveryGuard.WriteRefusalAsync(
                    context, ErrorCatalog.ConfigInvalid, StatusCodes.Status400BadRequest,
                    "برای احراز هویت SQL گذرواژه لازم است؛ گذرواژه در تنظیمات اتصال یا در بدنهٔ درخواست مدیر موجود نیست.");
                return;
            }

            var diagnoser = context.RequestServices.GetRequiredService<IDatabaseRecoveryDiagnoser>();
            try
            {
                // trustConfiguredTarget: server/database come ONLY from trusted ConnectionStrings:VendorDb above,
                // never from body.Server/body.Database, and are NOT restricted to the pre-login local allowlist.
                // TLS validation for remote targets is still enforced inside RecoveryConnectionStrings.Build.
                var result = await diagnoser.DiagnoseAsync(
                    adminRequest,
                    context.RequestAborted,
                    trustConfiguredTarget: true);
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

    internal static DatabaseDiagnoseRequest BuildAdminDiagnoseRequest(
        DatabaseDiagnoseRequest? body,
        string configuredServer,
        string configuredDatabase,
        string authMode,
        string? userName,
        string? password)
    {
        ArgumentNullException.ThrowIfNull(configuredServer);
        ArgumentNullException.ThrowIfNull(configuredDatabase);
        // Deliberately ignore body?.Server and body?.Database: an MFA admin diagnosing the configured target
        // cannot redirect this check to an arbitrary host via request fields.
        _ = body;
        return new DatabaseDiagnoseRequest(configuredServer, configuredDatabase, authMode, userName, password, null);
    }

    private static string BuildPrepareReconciliationMessage(
        DatabaseRecoveryStoreException storeEx,
        string loginName,
        string server,
        string database,
        bool localAuditOk,
        bool targetAuditOk)
    {
        var cause = storeEx.Code == DatabaseRecoveryStore.RevisionConflictCode
            ? "اتصال Runtime ذخیره‌شده یا نسخهٔ مخزن (revision) در میانهٔ این مرحله تغییر کرده است"
            : storeEx.Code == DatabaseRecoveryStore.UnreadableStoreCode
                ? "پروندهٔ مخزن بازیابی در حال ذخیره غیرقابل‌خواندن تشخیص داده شد"
                : "نوشتن پروندهٔ رمزنگاری‌شدهٔ ذخیرهٔ بازیابی روی دیسک ناموفق بود";
        return BuildPrepareReconciliationMessage(cause, loginName, server, database, localAuditOk, targetAuditOk);
    }

    private static string BuildPrepareReconciliationMessage(
        string cause,
        string loginName,
        string server,
        string database,
        bool localAuditOk,
        bool targetAuditOk)
    {
        return
            $"عملیات SQL برای Login «{loginName}» روی سرور اصلی «{server}» و دیتابیس اصلی «{database}» در SQL Server انجام شد (و آثار سمت SQL آن ممکن است باقی بماند، از جمله ساخت Login یا چرخش گذرواژه و نقش‌ها)، اما ثبت نهایی اتصال Migration در مخزن رمزنگاری‌شدهٔ بازیابی نشد ({cause}). این وضعیت پنهان نمی‌شود. سرور مقصد اصلی: {server} | دیتابیس مقصد اصلی: {database} | Login: {loginName}. " +
            "اگر در این مرحله گذرواژهٔ تازه‌ای برای Login تولید یا چرخانده شده باشد، آن گذرواژه در پروندهٔ .dat ذخیره نشده است و گذرواژهٔ قبلی ممکن است دیگر معتبر نباشد؛ بنابراین نه فرض کنید ذخیرهٔ اتصال موفق بوده و نه فرض کنید گذرواژهٔ قبلی همچنان کار می‌کند. " +
            "راهنمای دقیق هماهنگی و بازیابی وضعیت (Reconciliation) روی مقصد اصلی: " +
            $"۱) DBA وضعیت Login «{loginName}» را در SQL Server روی همان سرور اصلی «{server}» (دیتابیس کاربری اصلی «{database}») با ابزارهای مدیریتی بررسی کند و مطمئن شود حساب Runtime قبلی هنوز به همین دیتابیس «{database}» متصل است؛ اگر گذرواژهٔ تازه تولیدشده ثبت نشده و گذرواژهٔ قبلی هم اعتبار ندارد، DBA باید گذرواژهٔ این Login را از طریق ابزار مدیریتی SQL روی همان سرور اصلی بازنشانی کند یا گذرواژهٔ شناخته‌شدهٔ جدید را داشته باشد. " +
            $"۲) ابتدا با بارگذاری وضعیت بازیابی (/status) بررسی کنید اتصال Runtime ذخیره‌شده در مخزن بازیابی هنوز به همان مقصد اصلی ({server} / {database}) اشاره دارد. فقط وقتی Runtime ذخیره‌شده همچنان همین مقصد اصلی «{server}» و «{database}» است، گام ۳ (prepare) را دوباره با نسخهٔ (revision) تازه از /status و با همان نام Login «{loginName}» (با گذرواژهٔ معتبر شناخته‌شده، یا بدون گذرواژهٔ ورودی فقط برای Login انحصاریِ همین دیتابیس تا چرخش امن رمزنگاری‌شده ذخیره شود) تکرار کنید تا اتصال Migration فقط روی مقصد اصلی «{server}» / «{database}» در مخزن ثبت شود. هرگز اثرات SQL این مرحله را به یک دیتابیس دیگری که ممکن است بعداً در گام ۲ ذخیره شده نسبت ندهید. " +
            " توجه مهم هماهنگی: تکرار یا موفقیت بازیابی روی مقصد جدید (سرور یا دیتابیس دیگری که بعداً در Runtime ذخیره شده) آثار SQL این مرحله را روی مقصد اصلی اصلاح نمی‌کند؛ DBA باید مستقیماً وضعیت Login و گذرواژهٔ آن را روی سرور و دیتابیس اصلی بالا اصلاح کند. " +
            $"برای بررسی فقط‌خواندنی وضعیت ساختار مقصد بازیابی ذخیره‌شده در مخزن از فرمان زیر استفاده کنید (گزینهٔ --use-recovery-target مقصد واقعی بازیابی را از مخزن می‌خواند نه Runtime صریح متفاوت محیط را؛ فقط وقتی Runtime مخزن همچنان همان مقصد اصلی است این فرمان آن را می‌خواند): {BuildDatabaseStatusCommand(server, database, useRecoveryStoreTarget: true)} " +
            (localAuditOk
                ? " یک رکورد محلی بدون راز با علامت نیازمند هماهنگی در پروندهٔ .audit بازیابی ثبت شد. "
                : " توجه: ثبت رکورد محلی .audit نیز ممکن نشد؛ لاگ سرور را بررسی کنید. ") +
            (targetAuditOk
                ? "تلاش ثبت Audit در دیتابیس مقصد اصلی نیز انجام و موفق شد."
                : "تلاش ثبت Audit در دیتابیس مقصد اصلی انجام شد ولی ثبت در دیتابیس مقصد تأیید نشد.") +
            " گذرواژه‌ها هرگز در این پیام یا در Audit نوشته نشده‌اند.";
    }

    private static async Task<bool> TryAppendReconciliationLocalAuditAsync(
        IDatabaseRecoveryStore store,
        HttpContext context)
    {
        try
        {
            // On post-SQL cancellation RequestAborted is already cancelled; use an uncancelled token so the reconciliation
            // breadcrumb is still attempted (only written AFTER SQL EnsureAsync ran, never for pre-SQL refusals).
            var token = context.RequestAborted.IsCancellationRequested ? CancellationToken.None : context.RequestAborted;
            await store.AppendLocalAuditAsync(
                new LocalRecoveryAuditEntry(
                    DateTimeOffset.UtcNow,
                    "prepare-migration-identity",
                    "sql-done-store-save-failed-reconcile-needed",
                    "local-fallback",
                    ApiErrorResponses.GetOrCreateCorrelationId(context),
                    "loopback-recovery"),
                token);
            return true;
        }
        catch (Exception exception)
        {
            // Type-only logging: never exception.Message (may carry paths, hostnames or other sensitive context).
            context.RequestServices.GetService<ILoggerFactory>()
                ?.CreateLogger("Faranou.Vendor.Host.DatabaseRecovery.Prepare")
                .LogWarning("Local reconciliation audit append failed ({ExceptionType}).", exception.GetType().FullName);
            return false;
        }
    }

    private static async Task<ApplyMigrationsResponse?> RunPreLoginApplyAsync(
        HttpContext context,
        string runtimeConnection,
        string migrationConnection,
        long expectedRevision,
        string reviewedServer,
        string reviewedDatabase)
    {
        var scopeFactory = context.RequestServices.GetRequiredService<IServiceScopeFactory>();
        var options = context.RequestServices.GetRequiredService<VendorSchemaUpdateOptions>();
        var timeProvider = context.RequestServices.GetRequiredService<TimeProvider>();
        var loggerFactory = context.RequestServices.GetRequiredService<ILoggerFactory>();
        var store = context.RequestServices.GetRequiredService<IDatabaseRecoveryStore>();

        try
        {
            using var service = new RecoveryVendorSchemaService(
                scopeFactory,
                runtimeConnection,
                migrationConnection,
                options,
                timeProvider,
                loggerFactory.CreateLogger<VendorSchemaService>(),
                beforeMigrationDdlAsync: ct => ReverifyPreDdlStoreSnapshotAsync(
                    context, store, runtimeConnection, expectedRevision, ct));

            var result = await service.ApplyAsync("database-recovery-panel", actorUserId: null, context.RequestAborted);
            return MapApplyResult(result, fromPreLogin: true, reviewedServer: reviewedServer, reviewedDatabase: reviewedDatabase);
        }
        catch (PreLoginApplySnapshotChangedException)
        {
            loggerFactory.CreateLogger("Faranou.Vendor.Host.DatabaseRecovery.Apply")
                .LogWarning("Pre-login Apply stopped before DDL because reviewed recovery revision/target changed or could not be proven.");
            _ = await TryAppendPreDdlRefusalLocalAuditAsync(store, context);
            _ = await RecoveryAuditRecorder.TryRecordTargetOnlyAsync(
                context, runtimeConnection, "vendor.database.recovery.apply.pre_ddl_snapshot_changed");
            await DatabaseRecoveryGuard.WriteRefusalAsync(
                context, ErrorCatalog.ConfigInvalid, StatusCodes.Status409Conflict,
                $"مقصد اتصال Runtime یا نسخهٔ مخزن بازیابی (revision) مرورشده در میانهٔ اعمال Migration تغییر کرد یا برای تطبیق قابل اثبات نیست؛ بنابراین عملیات پیش از هر DDL متوقف شد و هیچ Migration جدیدی روی دیتابیس مرورشده ({reviewedDatabase} روی {reviewedServer}) یا هیچ مقصد دیگری اجرا نشد. وضعیت بازیابی (/status) را تازه‌سازی کنید، مقصد فعلی را دوباره مرور کنید و تأییدهای تازه (و در حالت Confirm تأیید پشتیبان) را بزنید.");
            return null;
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

    private static async Task ReverifyPreDdlStoreSnapshotAsync(
        HttpContext context,
        IDatabaseRecoveryStore store,
        string expectedRuntimeConnection,
        long expectedRevision,
        CancellationToken cancellationToken)
    {
        if (BeforePreLoginMigrationDdlForTests is { } beforeHook)
        {
            await beforeHook(context);
        }

        DatabaseRecoveryEnvelope? latest;
        try
        {
            latest = await store.LoadAsync(cancellationToken);
        }
        catch (DatabaseRecoveryStoreException)
        {
            throw new PreLoginApplySnapshotChangedException();
        }

        if (latest is null ||
            string.IsNullOrWhiteSpace(latest.RuntimeConnection) ||
            DatabaseRecoveryStore.GetRevision(latest) != expectedRevision ||
            !string.Equals(latest.RuntimeConnection, expectedRuntimeConnection, StringComparison.Ordinal))
        {
            throw new PreLoginApplySnapshotChangedException();
        }
    }

    private static async Task<bool> TryAppendPreDdlRefusalLocalAuditAsync(IDatabaseRecoveryStore store, HttpContext context)
    {
        try
        {
            await store.AppendLocalAuditAsync(
                new LocalRecoveryAuditEntry(
                    DateTimeOffset.UtcNow,
                    "apply-migrations",
                    "refused-before-ddl-snapshot-changed",
                    "local-fallback",
                    ApiErrorResponses.GetOrCreateCorrelationId(context),
                    "loopback-recovery"),
                context.RequestAborted.IsCancellationRequested ? CancellationToken.None : context.RequestAborted);
            return true;
        }
        catch (Exception exception)
        {
            context.RequestServices.GetService<ILoggerFactory>()
                ?.CreateLogger("Faranou.Vendor.Host.DatabaseRecovery.Apply")
                .LogWarning("Pre-DDL refusal local audit append failed ({ExceptionType}).", exception.GetType().FullName);
            return false;
        }
    }

    /// <summary>
    /// True when <paramref name="loginName"/> equals the SQL login of the effective configured Runtime connection
    /// (<c>ConnectionStrings:VendorDb</c>) used by this running host — never allow such login to receive Migration DDL rights.
    /// </summary>
    internal static bool MatchesEffectiveConfiguredRuntimeLogin(string? loginName, string? configuredRuntimeConnection)
    {
        if (string.IsNullOrWhiteSpace(loginName) || string.IsNullOrWhiteSpace(configuredRuntimeConnection))
        {
            return false;
        }

        try
        {
            var configured = new SqlConnectionStringBuilder(configuredRuntimeConnection);
            return !configured.IntegratedSecurity &&
                   !string.IsNullOrWhiteSpace(configured.UserID) &&
                   string.Equals(loginName.Trim(), configured.UserID.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Builds a copy-pasteable read-only database-status command for bash/POSIX shells: only pre-login recovery handoff uses
    /// --use-recovery-target; admin guidance inspects configured VendorDb. Target values with spaces/backslashes/quotes are
    /// single-quoted with proper ''' escaping so the shell never splits or strips them.
    /// </summary>
    internal static string BuildDatabaseStatusCommand(string server, string database, bool useRecoveryStoreTarget) =>
        "dotnet run --project Vendor/Vendor.Host -- database-status" +
        (useRecoveryStoreTarget ? " --use-recovery-target" : string.Empty) +
        " --expect-server=" + QuotePosixShellArg(server) +
        " --expect-database=" + QuotePosixShellArg(database);

    private static string QuotePosixShellArg(string value)
    {
        if (!string.IsNullOrEmpty(value) && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
        {
            return value;
        }

        return "'" + value.Replace("'", @"'\''", StringComparison.Ordinal) + "'";
    }

    private static async Task<T> RunWithSchemaApplyLockAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        await VendorSchemaService.SchemaApplyDecisionLock.WaitAsync(cancellationToken);
        try
        {
            return await action();
        }
        finally
        {
            VendorSchemaService.SchemaApplyDecisionLock.Release();
        }
    }

    internal static ApplyMigrationsResponse MapApplyResult(
        VendorSchemaApplyResult result,
        bool fromPreLogin = false,
        string? reviewedServer = null,
        string? reviewedDatabase = null)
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
                        fromPreLogin
                            ? " برای بازبینی، پیش از تغییر، روی سرور فرمان فقط‌گزارش زیر را روی همان مقصد بازیابی اجرا کنید: " +
                              (!string.IsNullOrWhiteSpace(reviewedServer) && !string.IsNullOrWhiteSpace(reviewedDatabase)
                                  ? BuildDatabaseStatusCommand(reviewedServer, reviewedDatabase, useRecoveryStoreTarget: true)
                                  : "dotnet run --project Vendor/Vendor.Host -- database-status --use-recovery-target") +
                              " (گزینهٔ --use-recovery-target باعث می‌شود فرمان اتصال Runtime ذخیره‌شده در مخزن بازیابی را بخواند و بررسی کند، نه اتصال صریح متفاوت ConnectionStrings:VendorDb؛ با توقف Refused و کد خروج ۵ پیش از باز کردن هر اتصال SQL در صورت ناهماهنگی --expect-* و بدون گذاشتن رمز در خط فرمان. در Production باید پیش از اجرای فرمان یا Restart، مسیر کامل و قطعی (fully qualified) برای DataProtection:KeysDirectory تنظیم شده باشد، در غیر این صورت خود فرمان یا میزبان Production متوقف می‌شود.)"
                            : " برای بازبینی، پیش از تغییر، روی سرور فرمان فقط‌گزارش زیر را روی اتصال پیکربندی‌شدهٔ همین میزبان (ConnectionStrings:VendorDb) اجرا کنید: " +
                              (!string.IsNullOrWhiteSpace(reviewedServer) && !string.IsNullOrWhiteSpace(reviewedDatabase)
                                  ? BuildDatabaseStatusCommand(reviewedServer, reviewedDatabase, useRecoveryStoreTarget: false)
                                  : "dotnet run --project Vendor/Vendor.Host -- database-status") +
                              " (در این مسیر فرمان روی اتصال Runtime پیکربندی‌شدهٔ فعلی میزبان کار می‌کند، نه مخزن بازیابی؛ گارد --expect-* مقصد پیکربندی‌شده را پیش از هر اتصال SQL بررسی می‌کند و هیچ رمز یا رشتهٔ اتصال کاملی در خط فرمان قرار نمی‌گیرد.)",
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

    /// <summary>
    /// Compares identities reported by SQL Server itself (never connection-string names). Both must be proven
    /// (ServerName, DB_NAME() and service_broker_guid non-empty); ServerName and service_broker_guid compare
    /// case-insensitively while <c>DB_NAME()</c> compares Ordinal so case-only distinct DB names on a case-sensitive
    /// collation can never match. (On case-insensitive collation <c>DB_NAME()</c> returns the same stored catalog name
    /// for both connections.)
    /// </summary>
    internal static bool MatchesProvenDatabaseIdentity(VendorDatabaseIdentity? first, VendorDatabaseIdentity? second) =>
        first is { IsProven: true } &&
        second is { IsProven: true } &&
        string.Equals(first.ServerName, second.ServerName, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(first.DatabaseName, second.DatabaseName, StringComparison.Ordinal) &&
        string.Equals(first.BrokerGuid, second.BrokerGuid, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Opens a fresh standalone <see cref="VendorDbContext"/> on the exact explicit connection string and reads identity
    /// via EfVendorMigrationTarget.ReadIdentityAsync (same literal query
    /// <c>SERVERPROPERTY('ServerName')</c>, <c>DB_NAME()</c> and <c>service_broker_guid</c> for <c>DB_ID()</c> — works under
    /// <c>DENY VIEW ANY DATABASE</c>). Returns <c>null</c> (unproven) on any open/read failure except caller cancellation.
    /// </summary>
    private static async Task<VendorDatabaseIdentity?> ReadSqlConnectionIdentityAsync(
        string connectionString,
        CancellationToken cancellationToken)
    {
        try
        {
            var options = RecoveryDbContextOptions.Create(connectionString, commandTimeoutSeconds: 30);
            await using var db = new VendorDbContext(options);
            return await EfVendorMigrationTarget.ReadIdentityAsync(db, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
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
        string actionCode,
        string? targetConnectionString = null)
    {
        var correlationId = ApiErrorResponses.GetOrCreateCorrelationId(context);
        var loggerFactory = context.RequestServices.GetRequiredService<ILoggerFactory>();
        var logger = loggerFactory.CreateLogger("Faranou.Vendor.Host.DatabaseRecovery.Audit");
        var timeProvider = context.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;

        try
        {
            if (!string.IsNullOrWhiteSpace(targetConnectionString))
            {
                // Proven target-bound write on a standalone context over the recovery/migration target DB:
                // never resolves host DI IVendorAuditWriter (which writes to host's VendorDbContext DB).
                // Budget bounds initial append wait (never cancelling append's token for budget); a single shared
                // bounded grace window after budget covers late-completion drain and disposal together, and once
                // committed (in budget or during grace drain) it is never reported failed.
                var targetWriter = new TargetBoundAuditWriter(targetConnectionString, timeProvider);
                var committed = await RunTargetAuditWithBoundedCleanupAsync(
                    targetWriter,
                    token => targetWriter.AppendAsync(
                        new VendorAuditWriteRequest(
                            ActorUserId: null,
                            ActionCode: actionCode,
                            SubjectType: "DatabaseRecovery",
                            SubjectId: null,
                            CorrelationId: correlationId,
                            MetadataJson: null),
                        token),
                    TimeSpan.FromSeconds(10),
                    context.RequestAborted).ConfigureAwait(false);
                return (committed, false);
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            // Only used when caller has explicitly proven host DB IS the target DB; callers in recovery pass targetConnectionString.
            var scopeFactory = context.RequestServices.GetRequiredService<IServiceScopeFactory>();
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

    /// <summary>
    /// Runs a target-bound audit append AND disposal of its writer/context under a bounded budget:
    /// Budget expiry bounds how long we wait for initial completion via WaitAsync, but NEVER cancels appendAsync's
    /// token before reconciliation. If append has not finished within budget, ONE bounded post-budget grace window (2s)
    /// is shared by BOTH late-completion drain and disposal: first appendTask drains (without cancelling its token and
    /// without disposing writer/VendorDbContext mid-commit), then DisposeAsync runs within what remains of that same
    /// grace window (floored at 50ms so teardown is still attempted). Only if drain ends without RanToCompletion is
    /// cooperative cancellation signaled best-effort before disposal. Once appendAsync completed (or finishes RanToCompletion
    /// during drain), cleanup timeout/failure never reclassifies it as failed (so no duplicate local-fallback entry).
    /// If append failed before committing, disposal is still attempted once and bounded and the failure rethrown with its stack.
    /// External caller cancellationToken still cancels appendAsync's token and propagates OperationCanceledException.
    /// </summary>
    internal static async Task<bool> RunTargetAuditWithBoundedCleanupAsync(
        IAsyncDisposable writer,
        Func<CancellationToken, Task> appendAsync,
        TimeSpan budget,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(appendAsync);
        if (budget <= TimeSpan.Zero)
        {
            budget = TimeSpan.FromMilliseconds(200);
        }

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        // Linked ONLY to external caller cancellation: never CancelAfter(budget) and never cancelled by budget expiry
        // while append may be committing (that would roll back a token-honoring CommitAsync/SaveChangesAsync).
        using var appendCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        Task? appendTask = null;
        var committed = false;
        Exception? failure = null;
        try
        {
            // Budget bounds initial wait for append via WaitAsync while the Task reference is kept so a late-finishing
            // commit is reconciled in the bounded grace window below instead of being misreported as failed.
            appendTask = appendAsync(appendCts.Token);
            await appendTask.WaitAsync(budget, cancellationToken).ConfigureAwait(false);
            committed = true;
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        TimeSpan cleanupTimeout;
        if (committed)
        {
            // Remaining budget for cleanup (floored at 50ms so close is still attempted, capped at min(3s, budget)).
            var cleanupCap = budget < TimeSpan.FromSeconds(3) ? budget : TimeSpan.FromSeconds(3);
            var remainingTicks = Math.Max(
                Math.Min(TimeSpan.FromMilliseconds(50).Ticks, cleanupCap.Ticks),
                Math.Min(cleanupCap.Ticks, budget.Ticks - System.Diagnostics.Stopwatch.GetElapsedTime(started).Ticks));
            cleanupTimeout = TimeSpan.FromTicks(remainingTicks);
        }
        else
        {
            // Shared post-budget grace window: late-completion drain AND bounded disposal draw from ONE 2s envelope
            // (measured by elapsed Stopwatch ticks from graceStart), never a fresh 2s drain stacked on top of cleanup.
            // Keep writer undisposed and token uncancelled during drain so in-flight commit on VendorDbContext is not aborted.
            var graceWindowTicks = TimeSpan.FromSeconds(2).Ticks;
            var graceStart = System.Diagnostics.Stopwatch.GetTimestamp();
            if (appendTask is not null && !appendTask.IsCompleted && !cancellationToken.IsCancellationRequested)
            {
                var drainTicks = Math.Max(
                    TimeSpan.FromMilliseconds(1).Ticks,
                    graceWindowTicks - System.Diagnostics.Stopwatch.GetElapsedTime(graceStart).Ticks);
                try
                {
                    await appendTask.WaitAsync(TimeSpan.FromTicks(drainTicks), CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Drain is strictly bounded; keep original failure unless RanToCompletion is proven below.
                }
            }

            if (appendTask?.Status == TaskStatus.RanToCompletion)
            {
                committed = true;
                failure = null;
            }
            else if (appendTask is not null && !appendTask.IsCompleted && !cancellationToken.IsCancellationRequested)
            {
                // Only AFTER the shared grace drain window expired without commit do we best-effort signal cancellation.
                try
                {
                    appendCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Already disposed; cancellation was best-effort.
                }
            }

            var graceLeftTicks = Math.Max(
                TimeSpan.FromMilliseconds(50).Ticks,
                graceWindowTicks - System.Diagnostics.Stopwatch.GetElapsedTime(graceStart).Ticks);
            cleanupTimeout = TimeSpan.FromTicks(graceLeftTicks);
        }

        try
        {
            await writer.DisposeAsync().AsTask()
                .WaitAsync(cleanupTimeout, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Disposal is best-effort and strictly bounded; never let it override committed status or original write fault.
        }

        if (!committed && appendTask is not null && !appendTask.IsCompleted)
        {
            // Still hung past budget and shared grace drain (e.g. ignores cancellation): observe any eventual fault.
            _ = appendTask.ContinueWith(
                static t => { _ = t.Exception; },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        if (!committed && cancellationToken.IsCancellationRequested)
        {
            if (failure is OperationCanceledException)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }

            throw new OperationCanceledException(cancellationToken);
        }

        if (!committed && failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

        return committed;
    }

    public static async Task<bool> TryRecordTargetOnlyAsync(
        HttpContext context,
        string targetConnectionString,
        string actionCode)
    {
        try
        {
            // Independent 8-second budget (not cancelled by an already-cancelled RequestAborted after SQL side effects ran)
            // bounding initial AppendAsync wait without cancelling its token on budget timeout; late completion drain and
            // target context/writer disposal share ONE bounded 2s post-budget grace window after that budget.
            var timeProvider = context.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
            var writer = new TargetBoundAuditWriter(targetConnectionString, timeProvider);
            return await RunTargetAuditWithBoundedCleanupAsync(
                writer,
                token => writer.AppendAsync(
                    new VendorAuditWriteRequest(
                        ActorUserId: null,
                        ActionCode: actionCode,
                        SubjectType: "DatabaseRecovery",
                        SubjectId: null,
                        CorrelationId: ApiErrorResponses.GetOrCreateCorrelationId(context),
                        MetadataJson: null),
                    token),
                TimeSpan.FromSeconds(8),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // Type-only logging: never exception text (SQL exceptions can embed server/catalog identifiers).
            context.RequestServices.GetService<ILoggerFactory>()
                ?.CreateLogger("Faranou.Vendor.Host.DatabaseRecovery.Audit")
                .LogWarning("Target-bound reconciliation audit failed ({ExceptionType}).", exception.GetType().FullName);
            return false;
        }
    }
}
