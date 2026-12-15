using System;
using System.Collections.Generic;

namespace Faranou.Vendor.Host.Errors;

/// <summary>
/// The stable catalog of Vendor control-plane error codes. Every code has one fixed meaning, one
/// Persian user message and one suggested action; the catalog never infers anything from exception
/// text. Codes that are class-driven (SQL numbers, exception types, structured statuses) are resolved
/// by <see cref="ErrorClassifier"/>; codes that belong to request-flow handling (schema gate,
/// forced password change) are resolved by the same writer so one response shape is served everywhere.
///
/// Retryability rules:
/// <list type="bullet">
/// <item>Transient network and database failures may be retried (<c>network_unreachable</c>,
/// <c>network_timeout</c>, <c>database_unavailable</c>, <c>database_timeout</c>,
/// <c>database_connection_closed</c>, <c>concurrency_conflict</c>, <c>email_delivery_failed</c>).</item>
/// <item>Everything else (authentication, permissions, configuration, file system, signing,
/// migration, validation) is not retryable: retrying never fixes the root cause.</item>
/// </list>
///
/// Runtime-identity rule (D-129): <c>database_permission_denied</c> and its siblings never
/// recommend granting the Runtime principal elevated rights. Only Setup/Migration identities create
/// or extend the database; the Runtime identity keeps least-privilege access.
/// </summary>
public static class ErrorCatalog
{
    // --- Client errors that are preserved with their framework status. ---
    public const string BadRequest = "bad_request";
    public const string InternalError = "internal_error";

    // --- Network. ---
    public const string NetworkUnavailable = "network_unreachable";
    public const string NetworkTimeout = "network_timeout";
    public const string NetworkTlsUntrusted = "network_tls_untrusted";

    // --- Database (SQL Server). ---
    public const string DatabaseUnavailable = "database_unavailable";
    public const string DatabaseTimeout = "database_timeout";
    public const string DatabaseConnectionClosed = "database_connection_closed";
    public const string DatabaseAuthenticationFailed = "database_authentication_failed";
    public const string DatabaseInstanceNotFound = "database_instance_not_found";
    public const string DatabaseAccessDenied = "database_access_denied";
    public const string DatabasePermissionDenied = "database_permission_denied";
    public const string DatabaseFileError = "database_file_error";
    public const string DatabaseDiskFull = "database_disk_full";
    public const string DatabaseError = "database_error";

    // --- Configuration / Windows / filesystem. ---
    public const string ConfigInvalid = "config_invalid";
    public const string WindowsPermissionDenied = "windows_permission_denied";
    public const string FileSystemError = "file_system_error";

    // --- Authn/authz. ---
    public const string AccessDenied = "access_denied";
    public const string AuthenticationFailed = "authentication_failed";
    public const string PasswordChangeRequired = "password_change_required";

    // --- Concurrency / uniqueness. ---
    public const string ConcurrencyConflict = "concurrency_conflict";
    public const string UniqueConstraintConflict = "unique_constraint_conflict";

    // --- Licensing / signature validation. ---
    public const string LicensingActivationFailed = "licensing_activation_failed";

    // --- Schema migration. ---
    public const string SchemaMigrationFailed = "schema_migration_failed";
    public const string SchemaUpdateRequired = "schema_update_required";
    public const string SchemaUpdateInProgress = "schema_update_in_progress";
    public const string SchemaReviewRequired = "schema_review_required";
    public const string SchemaStateUnsafe = "schema_state_unsafe";
    public const string SchemaUpdateFailed = "schema_update_failed";
    public const string DdlPermissionDenied = "ddl_permission_denied";

    // --- Installer / migration failure causes emitted by VendorSchemaService and the upgrade command. ---
    public const string MigrationTargetMismatch = "migration_target_mismatch";
    public const string MigrationTargetRejected = "migration_target_rejected";
    public const string MigrationTargetUnavailable = "migration_target_unavailable";
    public const string MigrationTargetUnproven = "migration_target_unproven";
    public const string MigrationVerificationFailed = "migration_verification_failed";
    public const string MigrationRuntimeNotUpdated = "migration_runtime_not_updated";
    public const string MigrationFailed = "migration_failed";
    public const string SchemaNotInitialized = "schema_not_initialized";
    public const string DatabaseNotProvenVendor = "database_not_proven_vendor";
    public const string DestructiveMigrationRequiresReview = "destructive_migration_requires_review";
    public const string SchemaStateUnavailable = "schema_state_unavailable";
    public const string BackupRequired = "backup_required";
    public const string BackupFailed = "backup_failed";

    // --- Crypto / signing / hardware security. ---
    public const string CryptoSigningFailed = "crypto_signing_failed";
    public const string SigningTrustConflict = "signing_trust_conflict";
    public const string SigningTrustRevoked = "signing_trust_revoked";
    public const string HardwareSecurityUnavailable = "hardware_security_unavailable";

    // --- Business validation / email transport. ---
    public const string BusinessValidationFailed = "business_validation_failed";
    public const string EmailDeliveryFailed = "email_delivery_failed";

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
            "وضعیت مجوزهای حساب Runtime را با مدیر دیتابیس بررسی کنید؛ حساب Runtime در Vendor فقط مجوزهای زمان اجرا را دارد (دسترسی به جداول عملیاتی و فقط‌افزودنی به جدول ممیزی) و نباید به db_owner، db_ddladmin یا CREATE DATABASE ارتقا یابد؛ ساخت دیتابیس تازه فقط در Setup و توسط DBA یا حساب Migration مستقل انجام می‌شود؛ این فعالیت هرگز به حساب Runtime داده نمی‌شود."),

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

        (PasswordChangeRequired, ErrorCategory.AuthenticationAuthorization, ErrorSeverity.Medium, 403, false,
            "پیش از ادامه، تغییر رمز عبور الزامی است.",
            "رمز عبور فعلی را تغییر دهید تا دسترسی مدیریت فعال شود."),

        (ConcurrencyConflict, ErrorCategory.Concurrency, ErrorSeverity.Medium, 409, true,
            "دادهٔ مورد نظر هم‌زمان تغییر کرد. لطفاً دوباره تلاش کنید.",
            "داده را دوباره بارگذاری کنید و دوباره تلاش کنید."),

        (UniqueConstraintConflict, ErrorCategory.Concurrency, ErrorSeverity.Medium, 409, false,
            "دادهٔ مشابه از قبل وجود دارد.",
            "دادهٔ موجود را بررسی کنید؛ اگر درخواست تکراری است آن را اصلاح یا لغو کنید و دوباره تلاش نکنید."),

        (LicensingActivationFailed, ErrorCategory.Licensing, ErrorSeverity.High, 500, false,
            "فعال‌سازی یا لایسنس ناموفق بود.",
            "مدیر لایسنس بسته را به‌روزرسانی و فعال‌سازی را از سر گیرد."),

        (SchemaMigrationFailed, ErrorCategory.SchemaMigration, ErrorSeverity.Critical, 500, false,
            "Migration دیتابیس ناموفق بود.",
            "مدیر دیتابیس Migrationهای در انتظار را بررسی و اعمال کند."),

        (SchemaUpdateRequired, ErrorCategory.SchemaMigration, ErrorSeverity.Medium, 503, false,
            "ساختار دیتابیس با نسخه برنامه هم‌خوان نیست و باید به‌روزرسانی شود. تا پایان به‌روزرسانی، بخش‌های داده در دسترس نیستند.",
            "مدیر دیتابیس Migrationهای در انتظار را اعمال کرده و وضعیت را دوباره بررسی کند."),

        (SchemaUpdateInProgress, ErrorCategory.SchemaMigration, ErrorSeverity.Medium, 503, true,
            "به‌روزرسانی خودکار دیتابیس در حال انجام است. چند لحظه بعد دوباره تلاش کنید.",
            "چند لحظه دیگر دوباره تلاش کنید؛ وضعیت و لاگ سرور را هم بررسی کنید."),

        (SchemaReviewRequired, ErrorCategory.SchemaMigration, ErrorSeverity.Critical, 503, false,
            "به‌روزرسانی در انتظار شامل عملیاتی است که ممکن است داده را حذف یا بازنویسی کند؛ این تغییر هرگز خودکار یا از پنل اعمال نمی‌شود. مدیر پایگاه داده باید آن را بررسی و دستی اعمال کند. برای دیدن دیتابیسی که برنامه می‌خواند و نام Migrationهای در انتظار، روی سرور فرمان database-status را اجرا کنید؛ این فرمان فقط گزارش می‌دهد و چیزی را تغییر نمی‌دهد.",
            "مدیر پایگاه داده این Migration را بررسی کرده و به‌صورت دستی اعمال کند؛ از حالت خودکار استفاده نکنید."),

        (SchemaStateUnsafe, ErrorCategory.SchemaMigration, ErrorSeverity.Critical, 503, false,
            "دیتابیس قابل اثبات به‌عنوان دیتابیس Vendor نیست؛ به‌روزرسانی خودکار انجام نمی‌شود. با مدیر سامانه تماس بگیرید.",
            "مدیر سامانه دیتابیس را بررسی کند؛ برنامه نمی‌تواند این دیتابیس را به‌عنوان دیتابیس Vendor تأیید کند."),

        (SchemaUpdateFailed, ErrorCategory.SchemaMigration, ErrorSeverity.High, 503, false,
            "به‌روزرسانی خودکار دیتابیس ناموفق بود. لاگ سرور را بررسی کنید یا با مدیر سامانه تماس بگیرید.",
            "مدیر سامانه لاگ سرور را بررسی کرده و Migrationهای در انتظار را دستی اعمال کند."),

        (DdlPermissionDenied, ErrorCategory.SchemaMigration, ErrorSeverity.High, 503, false,
            "حساب اتصال برنامه مجوز تغییر ساختار دیتابیس ندارد. مدیر سامانه باید اتصال جداگانهٔ ConnectionStrings:VendorMigrationDb را با مجوز تغییر ساختار تنظیم و برنامه را دوباره اجرا کند.",
            "مدیر سامانه اتصال جداگانهٔ Migration را برای حساب DBA آماده کند؛ حساب Runtime هرگز به db_owner یا db_ddladmin ارتقا نمی‌یابد."),

        (MigrationTargetMismatch, ErrorCategory.SchemaMigration, ErrorSeverity.High, 500, false,
            "مقصد اتصال دیتابیس برنامه با سرور یا دیتابیس مورد انتظار یکسان نیست، یا اتصال Migration به مقصد دیگری اشاره می‌کند.",
            "سرور و نام دیتابیس مورد انتظار را با اتصال VendorDb مقایسه کنید؛ اگر اتصال Migration جداگانه تنظیم شده است، مقصد آن را نیز با اتصال Runtime یکسان کنید. هویت Migration باید جدا از Runtime باقی بماند."),

        (MigrationTargetRejected, ErrorCategory.SchemaMigration, ErrorSeverity.High, 500, false,
            "اتصال Migration قابل اثبات نیست و وضعیت آن خوانده نمی‌شود.",
            "سرور، نام اتصال، مجوزهای هویت Migration و وضعیت دیتابیس هدف را بررسی کنید."),

        (MigrationTargetUnavailable, ErrorCategory.SchemaMigration, ErrorSeverity.High, 503, false,
            "اتصال Migration در دسترس نیست.",
            "وضعیت سرویس SQL Server، شبکه و اتصال Migration را بررسی کنید و دوباره تلاش کنید."),

        (MigrationTargetUnproven, ErrorCategory.SchemaMigration, ErrorSeverity.High, 500, false,
            "هویت اتصال Runtime و Migration قابل تأیید نیست.",
            "اتصال Migration را بررسی کنید؛ نام و نوع دو اتصال را مقایسه کنید و لاگ برنامه را ببینید."),

        (MigrationVerificationFailed, ErrorCategory.SchemaMigration, ErrorSeverity.Critical, 500, false,
            "پس از اجرا Migration دوباره بررسی نشد.",
            "لاگ سرور را بررسی کنید و Migrationهای در انتظار را دستی اعمال کنید."),

        (MigrationRuntimeNotUpdated, ErrorCategory.SchemaMigration, ErrorSeverity.High, 500, false,
            "Migration روی مقصد اعمال شد اما آنچه برنامه می‌خواند به‌روز نشد.",
            "اتصال مقصد و اتصال برنامه را مقایسه کنید؛ ممکن است دو اتصال به دو دیتابیس متفاوت اشاره کنند."),

        (MigrationFailed, ErrorCategory.SchemaMigration, ErrorSeverity.Critical, 500, false,
            "اعمال Migration ناموفق بود.",
            "لاگ سرور را بررسی کنید و Migrationهای در انتظار را دستی اعمال کنید."),

        (DatabaseNotProvenVendor, ErrorCategory.SchemaMigration, ErrorSeverity.High, 500, false,
            "دیتابیس قابل اثبات به‌عنوان دیتابیس Vendor نیست.",
            "مدیر سامانه دیتابیس را بررسی کند؛ برنامه نمی‌تواند این دیتابیس را به‌عنوان دیتابیس Vendor تأیید کند."),

        (DestructiveMigrationRequiresReview, ErrorCategory.SchemaMigration, ErrorSeverity.Critical, 503, false,
            "Migrationهای در انتظار می‌توانند داده را حذف یا بازنویسی کنند و به‌صورت خودکار اعمال نمی‌شوند.",
            "مدیر پایگاه داده این Migrationها را بررسی و به‌صورت دستی اعمال کند؛ از حالت خودکار استفاده نکنید."),

        (SchemaStateUnavailable, ErrorCategory.SchemaMigration, ErrorSeverity.High, 503, false,
            "وضعیت ساختار دیتابیس قابل خواندن نیست.",
            "وضعیت سرویس SQL Server، شبکه و اتصال را بررسی کنید."),

        (SchemaNotInitialized, ErrorCategory.SchemaMigration, ErrorSeverity.High, 500, false,
            "دیتابیس خالی است و برای اولین نصب، --initialize-empty را فعال کنید.",
            "برای اولین نصب روی یک دیتابیس خالی --initialize-empty را بدهید؛ در غیر این صورت نام سرور و دیتابیس را بررسی کنید."),

        (BackupRequired, ErrorCategory.SchemaMigration, ErrorSeverity.High, 500, false,
            "دیتابیس داده دارد و بدون بکاپ به‌روزرسانی نمی‌شود.",
            "بکاپ جداگانه بگیرید (--backup-to) یا پس از تأیید دستی --backup-confirmed را بدهید."),

        (BackupFailed, ErrorCategory.SchemaMigration, ErrorSeverity.High, 500, false,
            "بکاپ دیتابیس ناموفق بود.",
            "فضای آزاد بکاپ، مجوز نوشتن روی سرور SQL Server و مسیر خروجی بکاپ را بررسی کنید و دوباره تلاش کنید."),

        (CryptoSigningFailed, ErrorCategory.CryptoSigning, ErrorSeverity.High, 500, false,
            "عملیات رمزگذاری یا امضای برنامه ناموفق بود.",
            "کلیدهای امضا و مسیرهای رمزنگاری را بررسی کنید؛ لاگ سرور را ببینید."),

        (SigningTrustConflict, ErrorCategory.CryptoSigning, ErrorSeverity.High, 409, false,
            "کلید امضای فعال با اعتماد فعلی سازگار نیست.",
            "مدیر کلیدهای امضا اعتمادسازی را بررسی و اصلاح کند."),

        (SigningTrustRevoked, ErrorCategory.CryptoSigning, ErrorSeverity.High, 409, false,
            "کلید امضای فعال لغو شده است.",
            "مدیر کلیدهای امضا اعتمادنامه را به‌روزرسانی کند."),

        (HardwareSecurityUnavailable, ErrorCategory.HardwareSecurity, ErrorSeverity.High, 503, false,
            "سرویس امنیت سخت‌افزاری برای امضا در دسترس نیست.",
            "модول سخت‌افزار، token و وضعیت PIN را بررسی کنید؛ اگر سخت‌افزار در دسترس نیست، اجازه امضای نرم‌افزاری صریح بدهید."),

        (BusinessValidationFailed, ErrorCategory.BusinessValidation, ErrorSeverity.Medium, 400, false,
            "اعتبارسنجی ورودی خطا دارد.",
            "لطفاً فرم ورودی را بررسی کنید و دوباره تلاش کنید."),

        (EmailDeliveryFailed, ErrorCategory.Network, ErrorSeverity.High, 503, true,
            "ارسال ایمیل ناموفق بود.",
            "وضعیت سرور SMTP و دسترسی شبکه را بررسی کنید؛ چند لحظه بعد دوباره تلاش کنید."),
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
                "Vendor");
        }

        throw new KeyNotFoundException($"Unknown error code: {code}");
    }
}
