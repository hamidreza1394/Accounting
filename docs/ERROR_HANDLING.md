# مدیریت خطای یکپارچه (Phase 1)

این سند معماری مدیریت خطای سامانهٔ مشتری (Customer Backend)، قرارداد پاسخ خطا، کاتالوگ کدها، سیاست ثبت لاگ و راهنمای افزودن خطای جدید را توضیح می‌دهد. این سند جایگزین مخزن شماره‌های خطای خاص راه‌اندازی (`DatabaseSetupErrorCatalog`) نمی‌شود؛ آن کاتالوگ همچنان برای صفحه راه‌اندازی دیتابیس در دسترس است. خطای سامانهٔ اصلی HTTP از کاتالوگ `Infrastructure.Errors.ErrorCatalog` و مدل طبقه‌بندی `ErrorClassifier` استفاده می‌کند.

## مسیرها (یک پاسخ‌دهنده، نه دو)

طبق قاعدهٔ «یک پاسخ خطا»، همهٔ خطاهای غیرمنتظره از یک مسیر می‌گذرند:

- `SafeRequestExceptionMiddleware` (ابتدا در pipeline): یک correlationId به‌صورت سرورتولید (GUID به فرم ۳۲ کاراکتر hex کوتاه) ایجاد می‌کند، سپس خطا را می‌گیرد. اگر response از پیش آغاز شده باشد (`Response.HasStarted`)، با `Abort()` ادامه را می‌گیرد و هیچ بدنه‌ای نمی‌نویسد. اگر خطا مربوط به لغو کلاینت (`OperationCanceledException`/`IOException` با `RequestAborted`) باشد: اگر response آغاز نشده است، کد ۴۹۹ را می‌نویسد، وگرنه abort.
- مسیر API (`/api/*`): middleware ویژگی `IExceptionHandlerFeature` و فراخوانی `ApiEndpoints.WriteUnexpectedErrorAsync` را انجام می‌دهد؛ API فیلتر `ApiResponseFilter` نیز با watch کردن استثنائات هنگام اجرای endpoint پاسخ یکسان را می‌دهد. وقتی یک endpoint استثنایی پرتاب کند، فیلتر پیش از رسیدن خطا به middleware آن را می‌گیرد و به همین طریق پاسخ می‌دهد.
- مسیر صفحه: بدنهٔ متن ساده (`text/plain`) با پیام کلی و شناسهٔ پیگیری نوشته می‌شود؛ جزئیات فنی هرگز بیرون نیامده‌اند.

هیچ مسیری `UseGlobalException` یا middleware دوم ندارد؛ `GlobalExceptionHandlerMiddleware`، `ActivationKeysHandlerMiddleware` و `CultureCookieHandlerMiddleware.cs.bak` حذف شدند (قدیمی‌ترین `GlobalExceptionHandlerMiddleware` D-028: dead code، به pipeline متصل نبود).

## قرارداد پاسخ (RFC 9457-style با فیلدهای پایدار)

بدنه JSON با سیمفکی content type `application/problem+json` و فیلدهای زیر (camelCase):

| فیلد | نوع | معنا |
| --- | --- | --- |
| `title` | string (فارسی) | پیام کاربرپسند — هرگز شامل متن استثنا نیست |
| `detail` | string | `errorCode` پایدار |
| `status` | int | کد HTTP وضعیت |
| `errorCode` | string (snake_case) | کد پایدار خطا |
| `category` | string (snake_case) | دستهٔ پایدار (`database`، `network`، ...) |
| `severity` | string (low/medium/high/critical) | شدت عملیاتی |
| `userMessage` | string (فارسی) | همان پیام کاربرپسند |
| `suggestedAction` | string (فارسی) | اقدام عملیاتی پیشنهادی |
| `correlationId` | string (۳۲ hex) | شناسهٔ مشترکِ پاسخ و لاگ |
| `isRetryable` | bool | فقط در خطاهای گذرا (شبکه/دیتابیس/تداخل) |
| `timestamp` | string (ISO 8601 UTC) | زمان تولید پاسخ |
| `source` | string | مقدار ثابت `Server` |

هدرها: `X-Correlation-Id` (همان `correlationId`)، `Cache-Control: no-store`، `Pragma: no-cache`. در خطاهای قابل‌تلاش (retryable) با Status ≥ ۵۰۰، هدر `Retry-After: 30` هم فرستاده می‌شود.

## کاتالوگ کدها

نسخه‌های پایدار (ثابت) در `ErrorCatalog`؛ هیچ کدی از متن استثنا استنباط نمی‌شود. `ErrorCategoryNames` و `ErrorSeverityNames` کدهای wire را پایدار حفظ می‌کنند.

### نگاشت SQL Server (همان اعداد `DatabaseSetupErrorCatalog`)

`SqlErrorClassifier.MapNumber`: شماره+کلاس SQL را به کد پایدار نگاشت می‌کند:

| شماره | کد |
| --- | --- |
| ۱۸۴۵۶، ۱۸۴۵۲، ۱۸۴۷۰، ۱۸۴۸۷، ۱۸۴۸۸ | `database_authentication_failed` |
| ۵۳، ۲، ۱۰۰۶۰، ۱۱۰۰۱، -۱ | `database_unavailable` |
| ۲۶، ۴۰ | `database_instance_not_found` |
| -۲، ۲۵۸ | `database_timeout` |
| ۲۳۳، ۱۰۰۵۴ | `database_connection_closed` |
| ۴۰۶۰، ۹۱۶ | `database_access_denied` |
| ۲۶۲، ۲۲۹، ۱۵۲۴۷ | `database_permission_denied` |
| ۵۱۷۰، ۵۱۳۳، ۵۱۲۰، ۱۸۰۲ | `database_file_error` |
| ۱۱۰۵، ۹۰۰۲ | `database_disk_full` |
| ۰ (کلاس ≥ ۲۰) | `database_unavailable` |
| ۱۲۰۵ | `concurrency_conflict` (deadlock — گذرا و retryable) |
| ۲۶۰۱، ۲۶۲۷ | `unique_constraint_conflict` (تکراری — توضیح‌پذیر، غیرقابل Retry خودکار) |

### نگاشت استثنائات (`ErrorClassifier`)

| استثنا | کد |
| --- | --- |
| `BadHttpRequestException` | `bad_request` (وضعیتِ framework حفظ می‌شود؛ بدون لاگ خطا) |
| `DbUpdateConcurrencyException` | `concurrency_conflict` |
| `UnauthorizedAccessException` | `windows_permission_denied` |
| `SqlException` | برگرفته از عدد SQL (بالا) یا `database_error` |
| `OptionsValidationException` | `config_invalid` |
| `HttpRequestException`/`SocketException` | `network_unreachable` |
| `TimeoutException` | `network_timeout` |
| `AuthenticationException` + پیام اعتماد/گواهی/handshake/TLS | `network_tls_untrusted` |
| `AuthenticationException` (سایر) | `authentication_failed` |
| `DbUpdateException` | `database_error` |
| `IOException` | `file_system_error` |
| همه موارد دیگر | `internal_error` |

### کدهای رزرو‌شده ولی غیر‌متصل فعلی

`access_denied` (بدون exception type نگاشت‌شونده؛ مسیر مجوز در این فاز بر‌اساس framework و code پایدار باقی می‌ماند)، `licensing_activation_failed`، `schema_migration_failed` و `business_validation_failed` در کاتالوگ باقی می‌مانند تا قرارداد نهایی تحویل داده شود. هیچ‌کدام از آن‌ها در `ErrorClassifier` تولید نمی‌شوند؛ تا یک failure path معنایی برای این کدها مشخص شود (فاز بعدی)، آن‌ها فقط در کاتالوگ و تست کاتالوگ حضور دارند.

### قواعد retry

فقط خطاهای گذرا retryable: `network_unreachable`، `network_timeout`، `database_unavailable`، `database_timeout`، `database_connection_closed`، `concurrency_conflict` (deadlock). موارد دیگر **قابل‌تلاش نیستند**: `unique_constraint_conflict` (تکراری)، احراز هویت، مجوز، پیکربندی، فایل‌سیستم، دیسک پر، مهاجرت، اعتبارسنجی.

## سیاست لاگ و حریم خصوصی (لاگ‌گر Safe)

- هیچ exception объекта، متن استثنا، path، route metadata، TraceIdentifier، header کلاینت یا پیام ورودی در لاگ نوشته نمی‌شود.
- لاگ فقط: `FailureId=<correlationId>` + `Method` + `ExceptionType` (Type FullName). `Exception` از لاگ داده نمی‌شود.
- خطاهای `bad_request` (پیکربندی/بدنه) در pipeline **بدون لاگ** باقی می‌مانند.
- هدر `X-Correlation-Id` پاسخ با `FailureId` لاگ یکسان است. لاگ مراکز پشتیبانی، correlationId را برای ردگیری دستی استفاده می‌کنند.
- پاسخ خطا هرگز cached نیست (`Cache-Control: no-store` + `Pragma: no-cache`).
- `PendingDatabaseMigrationCheckService` لاگ قبلی با exception object رد می‌شود؛ تنها `ExceptionType={FullName}` ثبت می‌شود (پیام کامل ممکن است SQL text را حمل کند).

## افزودن خطای جدید (راهنمای توسعه‌دهنده)

1. کد پایدار snake_case جدید را به `ErrorCatalog` اضافه کنید (پیام فارسی + suggestedAction + وضعیت + retryability در جدول یکه). اگر دستهٔ جدیدی است، `ErrorCategory` را گسترش دهید و `ErrorCategoryNames.Code()`/`FromCode()` را هم‌زمان آپدیت کنید — کدهای wire از متن استنباط نمی‌شوند و هرگز تغییر نکنند.
2. نگاشت آن را در `SqlErrorClassifier.MapNumber` برای شمارهٔ SQL (یا `ErrorClassifier` برای استثنای نوع‌دار) اضافه کنید. هیچ mapping سفارشیِ ساده‌ای از پیام استثنا اضافه نکنید.
3. تست‌های مربوطه را در `ErrorContractTests.cs` گسترش دهید (ارسال → خطا → body → لاگ).
4. تست‌های فعلی (`ApiUnexpectedErrorHandlerTests`، `SafeExceptionLoggingTests`، `SafeRequestExceptionPipelineTests`، `PendingDatabaseMigrationCheckServiceTests`) را بدون تعطیلی نگه دارید.

## آزمون‌های Phase 1

`ErrorContractTests.cs`: correlation-id مشترک پاسخ/لاگ، ساختار ProblemDetails، نگاشت SQL، مجوز Windows≠دیتابیس، شبکه≠پیکربندی، خطای ناشناخته بدون افشای داخلی، retryability، لغو کلاینت/۴۹۹، صفحه غیر API. تست‌های موجود Customer + Integration باید همچنان پاس شوند.
