using System.Net;
using Faranou.Vendor.Host.Errors;
using Faranou.Vendor.Host.Schema;
using Faranou.Vendor.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;

namespace Faranou.Vendor.Host.DatabaseRecovery;

internal interface IDatabaseRecoveryDiagnoser
{
    Task<DatabaseDiagnoseResponseDto> DiagnoseAsync(
        DatabaseDiagnoseRequest request,
        CancellationToken cancellationToken,
        bool trustConfiguredTarget = false);
}

/// <summary>
/// Four-stage, read-only diagnosis of SQL Server and Vendor migration state:
/// <c>network</c>, <c>authentication</c>, <c>database_access</c>, <c>schema_permissions</c>.
/// Uses raw <see cref="SqlConnection"/> and a standalone <see cref="DbContextOptionsBuilder{TContext}"/> with
/// <see cref="NullLoggerFactory.Instance"/> (never host DI <see cref="VendorDbContext"/>, never
/// <c>UseApplicationServiceProvider</c>, never <c>.LogTo</c>) so EF/SqlClient logging can never emit a SQL
/// <c>.Message</c>. Database existence/access is proven by opening <c>InitialCatalog = &lt;target&gt;</c>, never
/// by <c>DB_ID('name')</c> or enumerating <c>sys.databases</c> (which is restricted by <c>DENY VIEW ANY DATABASE</c>).
/// </summary>
internal sealed class DatabaseRecoveryDiagnoser(IConfiguration configuration) : IDatabaseRecoveryDiagnoser
{
    public const string NetworkStage = "network";
    public const string AuthenticationStage = "authentication";
    public const string DatabaseAccessStage = "database_access";
    public const string SchemaPermissionsStage = "schema_permissions";

    public const string StatusSucceeded = "succeeded";
    public const string StatusFailed = "failed";
    public const string StatusNotReached = "not_reached";

    private static readonly string[] StageOrder =
        [NetworkStage, AuthenticationStage, DatabaseAccessStage, SchemaPermissionsStage];

    /// <param name="trustConfiguredTarget">
    /// True ONLY for the MFA-admin endpoint whose target is taken from trusted server configuration
    /// (<c>ConnectionStrings:VendorDb</c>): skips the public pre-login Development host allow-list (so an explicitly
    /// configured remote SQL Server is not refused with <c>config_invalid</c>) while still running basic server/database
    /// format checks, authentication-mode/user checks, and remote TLS certificate validation. Request-supplied
    /// Server/Database never reach this flag because <c>AdminDiagnosePath</c> builds the request itself.
    /// </param>
    public async Task<DatabaseDiagnoseResponseDto> DiagnoseAsync(
        DatabaseDiagnoseRequest request,
        CancellationToken cancellationToken,
        bool trustConfiguredTarget = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        var stages = new List<RecoveryStageDto>(4);

        string server;
        string database;
        string? validationError;
        bool targetValid;
        if (trustConfiguredTarget)
        {
            targetValid = RecoveryInputValidator.TryValidateTrustedTarget(
                request.Server, request.Database, out server, out database, out validationError);
        }
        else
        {
            targetValid = RecoveryInputValidator.TryValidateTarget(
                request.Server, request.Database, configuration, out server, out database, out validationError);
        }
        var authValid = RecoveryInputValidator.TryValidateAuth(
            request.AuthMode, request.UserName, out var authMode, out var authError);
        if (!targetValid || !authValid)
        {
            // Handlers validate BEFORE calling DiagnoseAsync; keep diagnoser fail-closed for direct callers too.
            var message = validationError ?? authError ?? "ورودی آزمون نامعتبر است.";
            foreach (var stage in StageOrder)
            {
                stages.Add(new RecoveryStageDto(stage, StatusFailed, ErrorCatalog.ConfigInvalid, message));
            }

            return new DatabaseDiagnoseResponseDto(stages, null);
        }

        var masterBuilder = RecoveryConnectionStrings.Build(
            server,
            "master",
            authMode!,
            request.UserName,
            request.Password,
            connectTimeoutSeconds: 10,
            pooling: false);

        // Stage 1 (network) + Stage 2 (authentication) share ONE real open of master so a single probe answers both:
        // if master refuses with SQL 18456, the server answered on the network (network=succeeded, auth=failed).
        try
        {
            await using (var masterConnection = new SqlConnection(masterBuilder.ConnectionString))
            {
                await masterConnection.OpenAsync(cancellationToken);
                stages.Add(new RecoveryStageDto(
                    NetworkStage,
                    StatusSucceeded,
                    "ok",
                    "ارتباط شبکه با سرور SQL Server برقرار است و نمونهٔ دیتابیس به بستهٔ شبکه پاسخ داده است."));
                stages.Add(new RecoveryStageDto(
                    AuthenticationStage,
                    StatusSucceeded,
                    "ok",
                    "احراز هویت با SQL Server موفق بود و ورود به پایگاه سیستمی master تأیید شد."));

                // Stage 3 (database_access): real open on InitialCatalog=<target> (works under DENY VIEW ANY DATABASE).
                var targetBuilder = RecoveryConnectionStrings.Build(
                    server,
                    database!,
                    authMode!,
                    request.UserName,
                    request.Password,
                    connectTimeoutSeconds: 15,
                    pooling: false);
                try
                {
                    await using (var targetConnection = new SqlConnection(targetBuilder.ConnectionString))
                    {
                        await targetConnection.OpenAsync(cancellationToken);
                        stages.Add(new RecoveryStageDto(
                            DatabaseAccessStage,
                            StatusSucceeded,
                            "ok",
                            "اتصال مستقیم به دیتابیس هدف برقرار شد و دسترسی کاربر به این دیتابیس تأیید شد."));
                    }

                    // Stage 4 (schema_permissions): read-only migration inspector on standalone context.
                    var (stage4, summary) = await ProbeSchemaAsync(targetBuilder.ConnectionString, cancellationToken);
                    stages.Add(stage4);
                    return new DatabaseDiagnoseResponseDto(stages, summary);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    // Authentication ALREADY succeeded on master above. If opening InitialCatalog=<target> fails
                    // with login-failed 18456 (SQL Server uses 18456 with state 38 for missing/unaccessible InitialCatalog
                    // during TDS LOGIN7) or 4060/4064/916, it is a DATABASE ACCESS failure, never an auth failure.
                    var targetFailure = SqlFailureDiagnosis.Classify(exception, preferDdlPermissionCode: false);
                    var targetCode = targetFailure.Code is
                        ErrorCatalog.DatabaseAuthenticationFailed or
                        ErrorCatalog.DatabasePermissionDenied or
                        ErrorCatalog.DatabaseAccessDenied
                        ? ErrorCatalog.DatabaseAccessDenied
                        : targetFailure.Code;
                    var targetMessage = targetCode == ErrorCatalog.DatabaseAccessDenied
                        ? "دیتابیس هدف وجود ندارد، آفلاین است یا این حساب اجازهٔ ورود به آن را ندارد. نام دیتابیس و دسترسی حساب را بررسی کنید."
                        : targetFailure.UserMessage;
                    stages.Add(new RecoveryStageDto(DatabaseAccessStage, StatusFailed, targetCode, targetMessage));
                    stages.Add(NotReached(SchemaPermissionsStage, "به علت عدم دسترسی به دیتابیس هدف بررسی ساختار اجرا نشد."));
                    return new DatabaseDiagnoseResponseDto(stages, null);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            var failure = SqlFailureDiagnosis.Classify(exception);
            if (SqlFailureDiagnosis.IsNetworkStageFailure(failure))
            {
                stages.Add(new RecoveryStageDto(
                    NetworkStage,
                    StatusFailed,
                    failure.Code,
                    NetworkFailureMessage(failure.Code)));
                stages.Add(NotReached(AuthenticationStage, "به علت ناموفق بودن ارتباط شبکه با سرور SQL احراز هویت اجرا نشد."));
                stages.Add(NotReached(DatabaseAccessStage, "به علت ناموفق بودن اتصال شبکه، اتصال به دیتابیس هدف اجرا نشد."));
                stages.Add(NotReached(SchemaPermissionsStage, "به علت ناموفق بودن اتصال شبکه، بررسی ساختار دیتابیس اجرا نشد."));
                return new DatabaseDiagnoseResponseDto(stages, null);
            }

            // SQL Server answered the TCP/TDS handshake (for example login failed 18456 or TLS negotiation reached server).
            stages.Add(new RecoveryStageDto(
                NetworkStage,
                StatusSucceeded,
                "ok",
                "سرور SQL Server روی شبکه در دسترس است و پاسخ داده است، اما نشست ورود کامل نشد."));
            stages.Add(BuildFailureStage(
                AuthenticationStage,
                exception,
                preferDdl: false,
                accessMessage: failure.UserMessage));
            stages.Add(NotReached(DatabaseAccessStage, "به علت ناموفق بودن احراز هویت SQL، بررسی دسترسی به دیتابیس هدف اجرا نشد."));
            stages.Add(NotReached(SchemaPermissionsStage, "به علت ناموفق بودن احراز هویت SQL، بررسی ساختار دیتابیس اجرا نشد."));
            return new DatabaseDiagnoseResponseDto(stages, null);
        }
    }

    /// <summary>Read-only check of migration history and DDL role membership using NullLoggerFactory standalone EF.</summary>
    internal static async Task<(RecoveryStageDto Stage, RecoverySchemaSummaryDto? Summary)> ProbeSchemaAsync(
        string connectionString,
        CancellationToken cancellationToken)
    {
        var dbOptions = RecoveryDbContextOptions.Create(connectionString, commandTimeoutSeconds: 30);
        await using var db = new VendorDbContext(dbOptions);
        try
        {
            // Explicit open first so connection failures map cleanly and never leak through EF logs.
            await db.Database.OpenConnectionAsync(cancellationToken);
            try
            {
                var status = await VendorMigrationInspector.ReadStatusAsync(db, cancellationToken);
                var summary = new RecoverySchemaSummaryDto(
                    status.State.ToString(),
                    status.AppliedCount,
                    status.Pending.Count,
                    status.ReviewRequired.Count);

                bool ddlCapable;
                await using (var roleCommand = db.Database.GetDbConnection().CreateCommand())
                {
                    roleCommand.CommandText =
                        "SELECT CAST(CASE WHEN IS_SRVROLEMEMBER('sysadmin') = 1 OR IS_MEMBER('db_owner') = 1 OR IS_MEMBER('db_ddladmin') = 1 THEN 1 ELSE 0 END AS bit)";
                    await using var reader = await roleCommand.ExecuteReaderAsync(cancellationToken);
                    var read = await reader.ReadAsync(cancellationToken);
                    ddlCapable = read && !reader.IsDBNull(0) && reader.GetBoolean(0);
                }

                switch (status.State)
                {
                    case VendorSchemaState.UpToDate:
                        return (new RecoveryStageDto(
                            SchemaPermissionsStage,
                            StatusSucceeded,
                            "ok",
                            ddlCapable
                                ? "ساختار دیتابیس کامل و هم‌خوان با نسخهٔ برنامه است؛ هویت آزموده‌شده دارای مجوز تغییر ساختار (مناسب هویت Migration) نیز هست. این مجوز هرگز به حساب Runtime داده نمی‌شود."
                                : "ساختار دیتابیس کامل و هم‌خوان با نسخهٔ برنامه است و دسترسی خواندنی تاریخچه Migration تأیید شد.",
                            DdlCapable: ddlCapable), summary);

                    case VendorSchemaState.UpdateRequired:
                        var count = status.Pending.Count;
                        return (new RecoveryStageDto(
                            SchemaPermissionsStage,
                            StatusFailed,
                            ErrorCatalog.SchemaUpdateRequired,
                            ddlCapable
                                ? $"ساختار دیتابیس از نسخهٔ برنامه عقب‌تر است ({count} Migration در انتظار) و هویت آزموده‌شده مجوز DDL دارد؛ می‌توانید در گام ۳ یا پس از آماده‌سازی هویت Migration در گام ۴ اعمال را اجرا کنید."
                                : $"ساختار دیتابیس از نسخهٔ برنامه عقب‌تر است ({count} Migration در انتظار) و هویت آزموده‌شده مجوز DDL ندارد. برای اعمال Migration در گام ۳ یک هویت Migration مجزا (db_ddladmin + db_datareader + db_datawriter) آماده کنید؛ حساب Runtime باید کم‌اختیار باقی بماند.",
                            DdlCapable: ddlCapable), summary);

                    case VendorSchemaState.ReviewRequired:
                        return (new RecoveryStageDto(
                            SchemaPermissionsStage,
                            StatusFailed,
                            ErrorCatalog.SchemaReviewRequired,
                            ErrorCatalog.Resolve(ErrorCatalog.SchemaReviewRequired).UserMessage,
                            DdlCapable: ddlCapable), summary);

                    case VendorSchemaState.Unsafe:
                        return (new RecoveryStageDto(
                            SchemaPermissionsStage,
                            StatusFailed,
                            ErrorCatalog.SchemaStateUnsafe,
                            "این دیتابیس خالی است یا سابقهٔ Migration قابل اعتماد Vendor ندارد (وضعیت Unsafe). بازیابی اتصال هرگز دیتابیس خالی یا تأییدنشده را مقداردهی اولیه نمی‌کند و درخواست اعمال Migration را رد می‌کند. نصب اولیه یا ساخت دیتابیس تازه فقط با فرایند رسمی Setup یا توسط مدیر دیتابیس (DBA) انجام می‌شود.",
                            DdlCapable: ddlCapable), summary);

                    default:
                        return (new RecoveryStageDto(
                            SchemaPermissionsStage,
                            StatusFailed,
                            ErrorCatalog.SchemaStateUnavailable,
                            ErrorCatalog.Resolve(ErrorCatalog.SchemaStateUnavailable).UserMessage,
                            DdlCapable: ddlCapable), summary);
                }
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            var failure = SqlFailureDiagnosis.Classify(exception, preferDdlPermissionCode: true);
            var code = failure.Code == ErrorCatalog.DatabaseError
                ? ErrorCatalog.SchemaStateUnavailable
                : failure.Code;
            var message = failure.Code switch
            {
                ErrorCatalog.DatabasePermissionDenied or ErrorCatalog.DdlPermissionDenied =>
                    "مجوز خواندن ساختار/تاریخچه Migration یا اجرای دسترسی لازم روی این دیتابیس برای هویت آزموده‌شده کافی نیست. حساب Runtime فقط به db_datareader و db_datawriter (و نقش فقط‌افزودنی Audit برای لاگ امنیتی) نیاز دارد و برای تغییر ساختار باید هویت Migration مجزا استفاده شود.",
                ErrorCatalog.SchemaStateUnavailable or ErrorCatalog.DatabaseError =>
                    "وضعیت ساختار دیتابیس به دلیل خطای دیتابیس یا محدودیت دسترسی خوانده نشد.",
                _ => failure.UserMessage
            };
            return (new RecoveryStageDto(
                SchemaPermissionsStage,
                StatusFailed,
                code,
                message,
                DdlCapable: null), new RecoverySchemaSummaryDto("Unavailable", 0, 0, 0));
        }
    }

    private static RecoveryStageDto BuildFailureStage(
        string stage,
        Exception exception,
        bool preferDdl,
        string accessMessage)
    {
        var failure = SqlFailureDiagnosis.Classify(exception, preferDdl);
        return new RecoveryStageDto(
            stage,
            StatusFailed,
            failure.Code,
            failure.Code switch
            {
                ErrorCatalog.DatabaseAccessDenied => accessMessage,
                ErrorCatalog.DatabasePermissionDenied =>
                    "مجوز لازم روی دیتابیس یا آبجکت‌های آن برای این حساب وجود ندارد؛ دسترسی لازم را از مدیر دیتابیس درخواست کنید.",
                _ => failure.UserMessage
            });
    }

    private static RecoveryStageDto NotReached(string stage, string message) =>
        new(stage, StatusNotReached, "not_reached", message);

    private static string NetworkFailureMessage(string code) => code switch
    {
        ErrorCatalog.DatabaseInstanceNotFound =>
            "نمونهٔ SQL Server پیدا نشد؛ نام سرور/نمونه (مانند localhost\\SQLEXPRESS) و سرویس SQL Server Browser را بررسی کنید.",
        ErrorCatalog.DatabaseTimeout or ErrorCatalog.NetworkTimeout =>
            "مهلت اتصال شبکه به سرور SQL به پایان رسید؛ روشن بودن سرور، پورت SQL و تنظیمات فایروال را بررسی کنید.",
        ErrorCatalog.DatabaseConnectionClosed =>
            "ارتباط با SQL Server در حین برقراری نشست بسته شد؛ سرویس SQL Server و فایروال را بررسی کنید.",
        _ => "به سرور یا نمونهٔ SQL Server در شبکه متصل نشد (دسترسی شبکه، نام سرور، پورت یا اجرای سرویس SQL Server را بررسی کنید).",
    };
}

internal static class RecoveryConnectionStrings
{
    public static SqlConnectionStringBuilder Build(
        string server,
        string database,
        string authMode,
        string? userName,
        string? password,
        int connectTimeoutSeconds,
        bool pooling) =>
        new()
        {
            DataSource = server.Trim(),
            InitialCatalog = database,
            IntegratedSecurity = string.Equals(authMode, "integrated", StringComparison.OrdinalIgnoreCase),
            UserID = string.Equals(authMode, "integrated", StringComparison.OrdinalIgnoreCase) ? string.Empty : userName?.Trim() ?? string.Empty,
            Password = string.Equals(authMode, "integrated", StringComparison.OrdinalIgnoreCase) ? string.Empty : password ?? string.Empty,
            Encrypt = true,
            TrustServerCertificate = IsLocalDataSource(server),
            ConnectTimeout = connectTimeoutSeconds,
            Pooling = pooling,
            PersistSecurityInfo = false,
            ApplicationName = "Faranou Vendor Database Recovery",
            MultipleActiveResultSets = false,
            ConnectRetryCount = 0
        };

    /// <summary>
    /// Enforces recovery TLS policy on any outbound SqlClient builder (diagnose, runtime, and DBA setup):
    /// Encrypt=true everywhere; TrustServerCertificate=true ONLY for explicit local SQL targets
    /// (localhost, loopback IPs, ., (local), (localdb), including instance/port suffixes) so self-signed local
    /// CI/dev SQL instances work; TrustServerCertificate=false for every non-local/remote target.
    /// </summary>
    public static void ApplyTlsPolicy(SqlConnectionStringBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Encrypt = true;
        builder.TrustServerCertificate = IsLocalDataSource(builder.DataSource);
    }

    /// <summary>Builds a fresh master-scoped DBA setup builder with the shared recovery TLS policy.</summary>
    public static SqlConnectionStringBuilder BuildSetupMaster(
        string server,
        bool integratedSecurity,
        string? userName,
        string? password)
    {
        var isIntegrated = integratedSecurity;
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = server.Trim(),
            InitialCatalog = "master",
            IntegratedSecurity = isIntegrated,
            UserID = isIntegrated ? string.Empty : userName?.Trim() ?? string.Empty,
            Password = isIntegrated ? string.Empty : password ?? string.Empty,
            Pooling = false,
            ConnectTimeout = 15,
            PersistSecurityInfo = false,
            ConnectRetryCount = 0,
            ApplicationName = "Faranou Vendor Database Recovery Setup"
        };
        ApplyTlsPolicy(builder);
        return builder;
    }

    public static bool IsLocalDataSource(string? dataSource)
    {
        if (string.IsNullOrWhiteSpace(dataSource))
        {
            return false;
        }

        var value = dataSource.Trim();
        if (value.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
        {
            value = value[4..].TrimStart();
        }

        // Bare IPv6 literals (e.g. "::1" or "::1,1433") must not be split at their first ':' separator.
        if (!value.StartsWith("[", StringComparison.Ordinal) && value.IndexOf(':') >= 0)
        {
            var commaIndex = value.IndexOf(',');
            var ipCandidate = commaIndex > 0 ? value[..commaIndex].Trim() : value.Trim();
            if (IPAddress.TryParse(ipCandidate, out var bareAddress))
            {
                return IPAddress.IsLoopback(bareAddress);
            }
        }

        string hostPart;
        if (value.StartsWith("[", StringComparison.Ordinal))
        {
            var close = value.IndexOf(']');
            hostPart = close > 0 ? value[1..close] : value.Trim('[', ']');
        }
        else
        {
            var cut = value.IndexOfAny(new[] { '\\', ',', ':' });
            hostPart = (cut >= 0 ? value[..cut] : value).Trim();
        }

        hostPart = hostPart.Trim().TrimEnd('\\').ToLowerInvariant();
        if (hostPart is "localhost" or "." or "(local)" or "(localdb)")
        {
            return true;
        }

        return IPAddress.TryParse(hostPart, out var address) && IPAddress.IsLoopback(address);
    }

    /// <summary>Safe diagnostic log helper: type name only, never exception text.</summary>
    public static void LogTypeOnly(ILogger logger, Exception exception)
    {
        logger.LogWarning("Database recovery operation failed ({ExceptionType}).", exception.GetType().FullName);
    }
}

internal static class RecoveryDbContextOptions
{
    public static DbContextOptions<VendorDbContext> Create(string connectionString, int commandTimeoutSeconds)
    {
        // Enforce the shared recovery TLS policy on EVERY standalone context (status, identity, DDL and target audit):
        // Encrypt=true always, TrustServerCertificate=true ONLY on local loopback targets and false on remote targets.
        var tlsBuilder = new SqlConnectionStringBuilder(connectionString);
        RecoveryConnectionStrings.ApplyTlsPolicy(tlsBuilder);

        // Standalone options: no UseApplicationServiceProvider (so host EF logging/interceptors never run),
        // explicit NullLoggerFactory (so even EF's internal factory cannot emit SQL exception text), and explicit
        // MigrationsAssembly/CommandTimeout as required by Issue #1026.
        return new DbContextOptionsBuilder<VendorDbContext>()
            .UseLoggerFactory(NullLoggerFactory.Instance)
            .UseSqlServer(tlsBuilder.ConnectionString, sql => sql
                .MigrationsAssembly(typeof(VendorDbContext).Assembly.FullName)
                .CommandTimeout(commandTimeoutSeconds))
            .Options;
    }
}

/// <summary>Shared server/database/auth validation for pre-login endpoints (never echoes input values).</summary>
internal static class RecoveryInputValidator
{
    public static bool TryValidateTarget(
        string? server,
        string? database,
        IConfiguration configuration,
        out string validatedServer,
        out string validatedDatabase,
        out string? errorMessageFa)
    {
        validatedServer = string.Empty;
        validatedDatabase = string.Empty;

        if (!Faranou.Vendor.Host.VendorDevelopmentDatabaseSafety.VendorSqlServerTarget.IsAllowed(
                server, GetAllowedSqlHosts(configuration), out _))
        {
            errorMessageFa = "مقصد انتخاب‌شده مجاز نیست؛ فقط SQL Serverهای محلی (localhost و loopback) یا میزبان‌هایی که به‌صورت صریح در تنظیمات AllowedSqlHosts تعریف شده‌اند قابل آزمون و ذخیره هستند.";
            return false;
        }

        if (!Faranou.Vendor.Host.VendorDevelopmentDatabaseSafety.VendorDatabaseName.TryValidate(
                database, out var dbName, out _))
        {
            errorMessageFa = "نام دیتابیس معتبر نیست؛ فقط حروف، اعداد، «_»، «-» و «.» (غیر از نام‌های سیستمی SQL و بدون نقطه یا فاصله در ابتدا و انتها) مجازند و حداکثر ۱۲۳ نویسه می‌تواند باشد.";
            return false;
        }

        validatedServer = server!.Trim();
        validatedDatabase = dbName!;
        errorMessageFa = null;
        return true;
    }

    /// <summary>
    /// Format-only target validation for the trusted configured admin diagnosis target (never applies the
    /// pre-login local/AllowedSqlHosts allow-list). SqlConnectionStringBuilder assigns typed properties, so
    /// these strings never become raw connection-string fragments.
    /// </summary>
    public static bool TryValidateTrustedTarget(
        string? server,
        string? database,
        out string validatedServer,
        out string validatedDatabase,
        out string? errorMessageFa)
    {
        validatedServer = string.Empty;
        validatedDatabase = string.Empty;

        var trimmedServer = server?.Trim() ?? string.Empty;
        if (trimmedServer.Length is < 1 or > 256 || string.IsNullOrEmpty(server) || string.IsNullOrWhiteSpace(server) ||
            trimmedServer.Contains(';') || trimmedServer.Any(ch => char.IsControl(ch) || char.IsSurrogate(ch)))
        {
            errorMessageFa = "نام سرور پیکربندی‌شده در تنظیمات اتصال معتبر نیست (خالی، شامل «;» یا کاراکتر کنترلی، یا طولانی‌تر از حد مجاز).";
            return false;
        }

        var trimmedDb = database?.Trim() ?? string.Empty;
        if (trimmedDb.Length is < 1 or > 128 || string.IsNullOrEmpty(database) || string.IsNullOrWhiteSpace(database) ||
            trimmedDb.Contains(';') || trimmedDb.Any(ch => char.IsControl(ch) || char.IsSurrogate(ch)))
        {
            errorMessageFa = "نام دیتابیس (Initial Catalog) پیکربندی‌شده در تنظیمات اتصال معتبر نیست (خالی، شامل «;» یا کاراکتر کنترلی، یا بیش از ۱۲۸ نویسه).";
            return false;
        }

        validatedServer = trimmedServer;
        validatedDatabase = trimmedDb;
        errorMessageFa = null;
        return true;
    }

    public static bool TryValidateAuth(
        string? authMode,
        string? userName,
        out string normalizedAuthMode,
        out string? errorMessageFa)
    {
        normalizedAuthMode = string.Empty;
        if (string.Equals(authMode, "integrated", StringComparison.OrdinalIgnoreCase))
        {
            normalizedAuthMode = "integrated";
            errorMessageFa = null;
            return true;
        }

        if (!string.Equals(authMode, "sql", StringComparison.OrdinalIgnoreCase))
        {
            errorMessageFa = "نوع احراز هویت باید sql یا integrated باشد.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(userName) || userName.Trim().Length > 128 ||
            userName.Any(ch => char.IsControl(ch) || char.IsSurrogate(ch)))
        {
            errorMessageFa = "برای احراز هویت SQL نام کاربری (Login) معتبر وارد کنید.";
            return false;
        }

        normalizedAuthMode = "sql";
        errorMessageFa = null;
        return true;
    }

    public static bool TryValidatePassword(string? password, out string? errorMessageFa)
    {
        if (string.IsNullOrEmpty(password) || password.Length > 256 ||
            password.Any(ch => char.IsControl(ch)))
        {
            errorMessageFa = "گذرواژه وارد کنید (حداکثر ۲۵۶ نویسه و بدون نویسهٔ کنترلی/خط جدید).";
            return false;
        }

        errorMessageFa = null;
        return true;
    }

    public static string[] GetAllowedSqlHosts(IConfiguration configuration)
    {
        var raw = Environment.GetEnvironmentVariable("FARANO_VENDOR_Development__Provisioning__AllowedSqlHosts")
                  ?? configuration["Faranou:Development:Provisioning:AllowedSqlHosts"];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        return raw.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
