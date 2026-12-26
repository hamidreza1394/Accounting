using System.Collections.Generic;

namespace Infrastructure.Errors;

/// <summary>
/// The stable catalog of error codes of the Customer API. Every code has one fixed meaning, one
/// Persian user message and one suggested action; the catalog never infers anything from exception
/// text. Codes that are class-driven (SQL numbers, exception types) are resolved by
/// <see cref="ErrorClassifier"/>; codes that belong to request-flow handling (trade codes, seat
/// decisions, schema gates) are not re-issued here.
///
/// Retryability rules:
/// <list type="bullet">
/// <item>Transient network and database failures may be retried (<c>network_unavailable</c>,
/// <c>network_timeout</c>, <c>database_unavailable</c>, <c>database_timeout</c>, <c>database_busy</c>,
/// <c>database_connection_closed</c>, <c>concurrency_conflict</c>).</item>
/// <item>Everything else (authentication, permissions, configuration, file system, disk full,
/// migration, validation) is not retryable: retrying never fixes the root cause.</item>
/// </list>
/// </summary>
public static class ErrorCatalog
{
    public const string BadRequest = "bad_request";
    public const string InternalError = "internal_error";
    public const string NetworkUnavailable = "network_unreachable";
    public const string NetworkTimeout = "network_timeout";
    public const string NetworkTlsUntrusted = "network_tls_untrusted";
    public const string DatabaseUnavailable = "database_unavailable";
    public const string DatabaseTimeout = "database_timeout";
    public const string DatabaseBusy = "database_busy";
    public const string DatabaseConnectionClosed = "database_connection_closed";
    public const string DatabaseAuthenticationFailed = "database_authentication_failed";
    public const string DatabaseInstanceNotFound = "database_instance_not_found";
    public const string DatabaseAccessDenied = "database_access_denied";
    public const string DatabasePermissionDenied = "database_permission_denied";
    public const string DatabaseFileError = "database_file_error";
    public const string DatabaseDiskFull = "database_disk_full";
    public const string DatabaseError = "database_error";
    public const string ConfigInvalid = "config_invalid";
    public const string WindowsPermissionDenied = "windows_permission_denied";
    public const string FileSystemError = "file_system_error";
    public const string AccessDenied = "access_denied";
    public const string AuthenticationFailed = "authentication_failed";
    public const string ConcurrencyConflict = "concurrency_conflict";
    public const string UniqueConstraintConflict = "unique_constraint_conflict";
    public const string LicensingActivationFailed = "licensing_activation_failed";
    public const string SchemaMigrationFailed = "schema_migration_failed";
    public const string BusinessValidationFailed = "business_validation_failed";

    // --- Installer / migration failure causes (--upgrade / --migrate / --schema-status). ---
    public const string MigrationLocked = "migration_locked";
    public const string SchemaStateUnsafe = "schema_state_unsafe";
    public const string MigrationTargetMismatch = "migration_target_mismatch";
    public const string MigrationTargetRejected = "migration_target_rejected";
    public const string BackupRequired = "backup_required";
    public const string BackupFailed = "backup_failed";
    public const string SchemaUpdateRequired = "schema_update_required";
    public const string TradeHistoryMissing = "trade_history_missing";

    private static readonly (string Code, ErrorCategory Category, ErrorSeverity Severity, int Status,
        bool IsRetryable, string UserMessage, string SuggestedAction)[] Table =
    [
        (BadRequest, ErrorCategory.BusinessValidation, ErrorSeverity.Low, 400, false,
            "درخواست نامعتبر است.",
            "لطفاً فرم ورودی را بررسی و دوباره تلاش کنید."),

        (InternalError, ErrorCategory.UnexpectedInternal, ErrorSeverity.High, 500, false,
            "خطای غیرمنتظره‌ای در سرور رخ داد. لطفاً دوباره تلاش کنید.",
            "شناسهٔ پیگیری را به پشتیبان ارائه دهید تا بررسی شود."),

        (NetworkUnavailable, ErrorCategory.Network, ErrorSeverity.High, 503, true,
            "ارتباط شبکه با سرویس مورد نظر برقرار نشد.",
            "چند لحظه بعد دوباره تلاش کنید؛ اگر ادامه یافت با مدیر سیستم تماس بگیرید."),

        (NetworkTimeout, ErrorCategory.Network, ErrorSeverity.High, 503, true,
            "اتصال شبکه با مهلت مشخص نگرفت.",
            "چند لحظه بعد دوباره تلاش کنید؛ اگر ادامه یافت با مدیر سیستم تماس بگیرید."),

        (NetworkTlsUntrusted, ErrorCategory.Network, ErrorSeverity.High, 500, false,
            "گواهی TLS سرور قابل اعتماد نیست.",
            "مدیر سیستم گواهی سرور را بررسی کند؛ در محیط پشت فورواردر نیز تنظیم هدرهای پروکسی را کنترل کنید."),

        (DatabaseUnavailable, ErrorCategory.Database, ErrorSeverity.High, 503, true,
            "دسترسی به دیتابیس برقرار نشد.",
            "چند لحظه بعد دوباره تلاش کنید؛ اگر ادامه یافت وضعیت سرویس SQL Server و شبکه را بررسی کنید."),

        (DatabaseTimeout, ErrorCategory.Database, ErrorSeverity.High, 503, true,
            "مهلت اتصال به دیتابیس به پایان رسید.",
            "شبکه، بار سرور و مهلت اتصال را بررسی کنید و دوباره تلاش کنید."),

        (DatabaseBusy, ErrorCategory.Database, ErrorSeverity.Medium, 503, true,
            "دیتابیس در حال انجام درخواست دیگری روی همین داده است.",
            "چند لحظه بعد دوباره تلاش کنید؛ اگر ادامه یافت، درخواست‌های هم‌زمان را کم کنید."),

        (DatabaseConnectionClosed, ErrorCategory.Database, ErrorSeverity.High, 503, true,
            "اتصال به دیتابیس قطع شد.",
            "نسخه‌های TLS، فایروال و تنظیمات سرور را بررسی کنید و دوباره تلاش کنید."),

        (DatabaseAuthenticationFailed, ErrorCategory.Database, ErrorSeverity.High, 500, false,
            "ورود به دیتابیس ناموفق بود.",
            "نام کاربری و رمز ورود دیتابیس، و وضعیت حساب‌ها را از سوی مدیر سیستم بررسی کنید."),

        (DatabaseInstanceNotFound, ErrorCategory.Database, ErrorSeverity.High, 503, false,
            "نمونه (Instance) دیتابیس پیدا نشد.",
            "نام نمونه را بررسی کنید (مثلاً .\\SQLEXPRESS) و سرویس SQL Server یا پورت مورد نظر را کنترل کنید."),

        (DatabaseAccessDenied, ErrorCategory.Database, ErrorSeverity.High, 500, false,
            "این حساب اجازه دسترسی به دیتابیس انتخابی را ندارد.",
            "مجوز کاربر دیتابیس را از مدیر دیتابیس درخواست کنید یا نام دیتابیس را اصلاح کنید."),

        (DatabasePermissionDenied, ErrorCategory.Database, ErrorSeverity.High, 500, false,
            "مجوز لازم برای این عملیات وجود ندارد.",
            "وضعیت مجوزهای حساب Runtime که فقط مجوزهای زمان اجرا (db_datareader و db_datawriter) را دارد را با مدیر دیتابیس بررسی کنید؛ حساب Runtime نباید اختیار مدیریت دیتابیس داشته باشد. ساخت دیتابیس تازه فقط در Setup و توسط DBA یا حساب Migration مستقل انجام می‌شود؛ این فعالیت هیچ‌گاه به حساب Runtime داده نمی‌شود."),

        (DatabaseFileError, ErrorCategory.Database, ErrorSeverity.High, 500, false,
            "دیتابیس نتوانست فایل‌های خود را بسازد یا باز کند.",
            "مجوز پوشهٔ داده‌های SQL Server و نام فایل‌های موجود را بررسی کنید؛ برنامه هیچ فایل داده‌ای حذف نمی‌کند."),

        (DatabaseDiskFull, ErrorCategory.Database, ErrorSeverity.Critical, 500, false,
            "فضای دیسک یا لاگ دیتابیس پر است.",
            "فضای آزاد کنید و دوباره تلاش کنید؛ دیتابیس ناقص حذف نمی‌شود و تلاش دوباره امن است."),

        (DatabaseError, ErrorCategory.Database, ErrorSeverity.High, 500, false,
            "خطای دیتابیس رخ داد.",
            "شناسهٔ پیگیری را به پشتیبان ارائه دهید تا بررسی شود."),

        (ConfigInvalid, ErrorCategory.Configuration, ErrorSeverity.High, 500, false,
            "پیکربندی برنامه نامعتبر است.",
            "مدیر سیستم تنظیمات برنامه را بررسی کند (appsettings، User Secrets، Environment Variables)."),

        (WindowsPermissionDenied, ErrorCategory.WindowsPermissions, ErrorSeverity.High, 500, false,
            "مجوز ویندوز برای این عملیات رد شد.",
            "مجوز حساب اجرای برنامه را بررسی کنید؛ درایوهای شبکه و پوشهٔ داده را از نزدیک کنترل کنید."),

        (FileSystemError, ErrorCategory.FileSystem, ErrorSeverity.High, 500, false,
            "خواندن یا نوشتن فایل ناموفق بود.",
            "فضای دیسک، مجوز فایل و مسیر را بررسی کنید."),

        (AccessDenied, ErrorCategory.AuthenticationAuthorization, ErrorSeverity.Medium, 403, false,
            "مجوز لازم برای این عملیات یافت نشد.",
            "مدیر سیستم مجوز کاربر را بررسی کند."),

        (AuthenticationFailed, ErrorCategory.AuthenticationAuthorization, ErrorSeverity.High, 500, false,
            "احراز هویت ناموفق بود.",
            "مدیر سیستم و سرپرست احراز هویت را بررسی کنند."),

        (ConcurrencyConflict, ErrorCategory.Concurrency, ErrorSeverity.Medium, 409, true,
            "دادهٔ مورد نظر هم‌زمان تغییر کرد. لطفاً دوباره تلاش کنید.",
            "داده را دوباره بارگذاری کنید و دوباره تلاش کنید."),

        (UniqueConstraintConflict, ErrorCategory.Concurrency, ErrorSeverity.Medium, 409, false,
            "دادهٔ مشابه از قبل وجود دارد.",
            "دادهٔ موجود را بررسی کنید؛ اگر درخواست تکراری است آن را اصلاح یا لغو کنید و دوباره تلاش نکنید."),

        (LicensingActivationFailed, ErrorCategory.LicensingActivation, ErrorSeverity.High, 500, false,
            "فعال‌سازی یا لایسنس ناموفق بود.",
            "مدیر لایسنس بسته را به‌روزرسانی و فعال‌سازی را از سر گیرد."),

        (SchemaMigrationFailed, ErrorCategory.SchemaMigration, ErrorSeverity.Critical, 500, false,
            "Migration دیتابیس ناموفق بود.",
            "مدیر دیتابیس Migrationهای در انتظار را بررسی و اعمال کند."),

        (MigrationLocked, ErrorCategory.SchemaMigration, ErrorSeverity.High, 503, true,
            "قفل به‌روزرسانی دیتابیس در دسترس نیست.",
            "چند لحظه بعد دوباره تلاش کنید؛ اگر ادامه یافت با مدیر سیستم تماس بگیرید تا فرآیند دیگر که قفل را نگه داشته است متوقف شود."),

        (SchemaStateUnsafe, ErrorCategory.SchemaMigration, ErrorSeverity.High, 500, false,
            "دیتابیس قابل اثبات به‌عنوان دیتابیس فرانو نیست یا نسخه آن جدیدتر از برنامه است.",
            "نسخه برنامه و نسخه دیتابیس را مقایسه کنید؛ اگر دیتابیس به‌دست نسخه جدیدتر به‌روز شده است، برنامه را نیز ارتقا دهید؛ در غیر این صورت نام سرور و دیتابیس را بررسی کنید."),

        (MigrationTargetMismatch, ErrorCategory.SchemaMigration, ErrorSeverity.High, 500, false,
            "اتصال به دیتابیس مورد انتظار نیست.",
            "مقدار سرور و دیتابیس اتصال فعلی را با --expect-server/--expect-database تطبیق دهید؛ هیچ تغییری روی هدف ناسازگار اعمال نمی‌شود."),

        (MigrationTargetRejected, ErrorCategory.SchemaMigration, ErrorSeverity.High, 500, false,
            "اتصال Migration قابل اثبات به‌عنوان همان دیتابیس برنامه نیست.",
            "اتصال Migration (ConnectionStrings__MigrationConnectionString) را بررسی کنید؛ باید همان دیتابیس برنامه را مشغول کند و هرگز حساب Runtime نباشد."),

        (BackupRequired, ErrorCategory.SchemaMigration, ErrorSeverity.High, 500, false,
            "دیتابیس داده دارد و بدون بکاپ به‌روزرسانی نمی‌شود.",
            "بکاپ جداگانه بگیرید (--backup-to) یا پس از تأیید دستی --backup-confirmed را بدهید."),

        (BackupFailed, ErrorCategory.SchemaMigration, ErrorSeverity.High, 500, false,
            "بکاپ دیتابیس ناموفق بود.",
            "فضای آزاد بکاپ، مجوز نوشتن روی سرور SQL Server و مسیر خروجی بکاپ را بررسی کنید و دوباره تلاش کنید."),

        (SchemaUpdateRequired, ErrorCategory.SchemaMigration, ErrorSeverity.Medium, 503, false,
            "ساختار دیتابیس با نسخه برنامه هم‌خوان نیست و باید به‌روزرسانی شود.",
            "مدیر دیتابیس Migrationهای در انتظار را اعمال کند و بعد وضعیت را دوباره بررسی کند."),

        (TradeHistoryMissing, ErrorCategory.SchemaMigration, ErrorSeverity.High, 500, false,
            "جداول تراکنش بدون تاریخچه Migration هستند.",
            "تاریخچه موجود را بررسی کنید؛ اگر ناقص است، اصل Migrationهای موجود بر پایهٔ docs/DATABASE.md را دنبال کنید و سپس فرمان را دوباره اجرا کنید."),

        (BusinessValidationFailed, ErrorCategory.BusinessValidation, ErrorSeverity.Medium, 400, false,
            "اعتبارسنجی ورودی خطا دارد.",
            "لطفاً فرم ورودی را بررسی کنید و دوباره تلاش کنید."),
    ];

    private static readonly Dictionary<string, (string Code, ErrorCategory Category, ErrorSeverity Severity, int Status,
        bool IsRetryable, string UserMessage, string SuggestedAction)> Catalog =
        new Dictionary<string, (string Code, ErrorCategory Category, ErrorSeverity Severity, int Status,
            bool IsRetryable, string UserMessage, string SuggestedAction)>(Table.Length);

    static ErrorCatalog()
    {
        foreach (var row in Table)
        {
            Catalog[row.Code] = row;
        }
    }

    /// <summary>
    /// Resolves one stable code to a fully populated classification.
    /// </summary>
    /// <param name="code">Stable snake_case code.</param>
    /// <param name="statusOverride">Optional framework-owned status (e.g. BadHttpRequestException).</param>
    /// <exception cref="KeyNotFoundException">Thrown when the code is not in the catalog.</exception>
    public static ErrorClassification Resolve(string code, int? statusOverride = null)
    {
        if (Catalog.TryGetValue(code, out var row))
        {
            return new ErrorClassification(
                row.Code,
                row.Category,
                row.Severity,
                statusOverride ?? row.Status,
                row.IsRetryable,
                row.UserMessage,
                row.SuggestedAction,
                "Server");
        }

        throw new KeyNotFoundException($"Unknown error code: {code}");
    }
}
