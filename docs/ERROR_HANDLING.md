# مدیریت خطای یکپارچه (فاز ۱ و ۲ + فاز ۳)

این سند معماری مدیریت خطای سامانهٔ مشتری (Customer Backend)، قرارداد پاسخ خطا، کاتالوگ کدها، سیاست ثبت لاگ و راهنمای افزودن خطای جدید را توضیح می‌دهد. این سند جایگزین مخزن شماره‌های خطای خاص راه‌اندازی (`DatabaseSetupErrorCatalog`) نمی‌شود؛ آن کاتالوگ همچنان برای صفحه راه‌اندازی دیتابیس در دسترس است. خطای سامانهٔ اصلی HTTP از کاتالوگ `Infrastructure.Errors.ErrorCatalog` و مدل طبقه‌بندی `ErrorClassifier` استفاده می‌کند.

## مسیرها (یک پاسخ‌دهنده، نه دو)

طبق قاعدهٔ «یک پاسخ خطا»، همهٔ خطاهای غیرمنتظره از یک مسیر می‌گذرند:

- `SafeRequestExceptionMiddleware` (ابتدا در pipeline): یک correlationId به‌صورت سرورتولید (GUID به فرم ۳۲ کاراکتر hex کوتاه) ایجاد می‌کند، سپس خطا را می‌گیرد و طبقه‌بندی می‌کند (`ErrorClassifier`). کد وضعیت پاسخ از همان طبقه‌بندی گرفته می‌شود — نه از یک مقدار ثابت ۵۰۰. اگر response از پیش آغاز شده باشد (`Response.HasStarted`)، با `Abort()` ادامه را می‌گیرد و هیچ بدنه‌ای نمی‌نویسد. اگر خطا مربوط به لغو کلاینت (`OperationCanceledException`/`IOException` با `RequestAborted`) باشد: اگر response آغاز نشده است، کد ۴۹۹ را می‌نویسد، وگرنه abort.
- مسیر API (`/api/*`): middleware ویژگی `IExceptionHandlerFeature` و فراخوانی `ApiEndpoints.WriteUnexpectedErrorAsync` را انجام می‌دهد؛ API فیلتر `ApiResponseFilter` نیز با watch کردن استثنائات هنگام اجرای endpoint پاسخ یکسان را می‌دهد. وقتی یک endpoint استثنایی پرتاب کند، فیلتر پیش از رسیدن خطا به middleware آن را می‌گیرد و به همین طریق پاسخ می‌دهد.
- مسیر صفحه: بدنهٔ متن ساده (`text/plain`) با پیام کلی و شناسهٔ پیگیری نوشته می‌شود؛ جزئیات فنی هرگز بیرون نیامده‌اند. وضعیت پاسخ طبق طبقه‌بندی (مانند 503 برای شبکه) نوشته می‌شود، نه فقط 500.
- هیچ منبهی پاسخ آغاز‌شده را دوباره نمی‌نویسد: `ApiErrorResponses`، فیلتر و مسیر handler همه با چک `Response.HasStarted`، هر اشترای روی پاسخ آغاز‌شده را بی‌اثر یا abort می‌کنند و هیچ بدنهٔ دومی نمی‌نویسند.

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

هدرها: `X-Correlation-Id` (همان `correlationId`)، `Cache-Control: no-store`، `Pragma: no-cache`. هیچ هدر قدیمیِ `Cache-Control`/`Retry-After` بازنویسی نمی‌شود — پیش از نوشتن پاسخ، هدر stale حذف و دوباره تنظیم می‌شود. در خطاهای قابل‌تلاش (retryable) با Status ≥ ۵۰۰، هدر `Retry-After: 30` هم فرستاده می‌شود؛ خطای غیرقابل‌تلاش (یا سطح کمتر از ۵۰۰) هیچ‌وقت `Retry-After` نگه نمی‌دارد.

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
| ۵۱۴۰۱ | `database_busy` (انتظار قفل برنامه‌ای به مهلت رسید؛ تراکنش برگشت خورده است — گذرا و retryable) |
| ۵۱۴۰۲ | `concurrency_conflict` (همان قفل برنامه‌ای به deadlock خورد و قربانی شد — گذرا و retryable، هم‌ردهٔ ۱۲۰۵) |
| ۲۶۰۱، ۲۶۲۷ | `unique_constraint_conflict` (تکراری — توضیح‌پذیر، غیرقابل Retry خودکار) |

`۵۱۴۰۱` و `۵۱۴۰۲` شمارهٔ خطای خودِ این کد‌بیس هستند، نه SQL Server: `sp_getapplock` در `UnitEndpoints` (کپی یک‌بارهٔ واحدها در نخستین نوشتن دوره؛ قفل قبل از هر خواندنِ ردیف‌ها گرفته می‌شود و اگر دوره از قبل مقدار گرفته باشد بی‌درنگ آزاد می‌شود) انتظارش را جدا می‌کند: مهلت ۱۵ ثانیه که تمام شود `THROW 51401` است و چون تراکنش کامل برگشته و هیچ چیز نوشته نشده، پاسخ 503 `database_busy` با `Retry-After` است؛ باختِ انتظار به deadlock هم `THROW 51402` است که هم‌ردهٔ 1205 به `concurrency_conflict` می‌رود. هر دو شماره در فیلتر بازآغازِ نوشتن‌های واحد کل درخواست را از ابتدا (تراکنش تازه و همهٔ بررسی‌ها) تا دو بار دوباره اجرا می‌کنند؛ اگر بعد از آن هم نتیجه نگرفت، پاسخ همان کد است.

### نگاشت استثنائات (`ErrorClassifier`)

| استثنا | کد |
| --- | --- |
| `BadHttpRequestException` | `bad_request` (وضعیتِ framework حفظ می‌شود؛ بدون لاگ خطا) |
| `DbUpdateConcurrencyException` | `concurrency_conflict` |
| `UnauthorizedAccessException` | `windows_permission_denied` |
| `SqlException` | برگرفته از عدد SQL (بالا) یا `database_error` |
| `OptionsValidationException` | `config_invalid` |
| `HttpRequestException` (`SecureConnectionError`) | `network_tls_untrusted` |
| `HttpRequestException` (`UserAuthenticationError`) | `authentication_failed` |
| `HttpRequestException` (سایر موارد، از جمله `NameResolutionError` و `ConnectionError`) | `network_unreachable` |
| `SocketException` (با `SocketErrorCode == TimedOut`) | `network_timeout` |
| `SocketException` (سایر) | `network_unreachable` |
| `AuthenticationException` (هر متن) | `authentication_failed` |
| `DbUpdateException` | `database_error` |
| `IOException` | `file_system_error` |
| `TimeoutException` (عاریتِ ساده، بدون مدرک ساختاری) | `internal_error` |
| همه موارد دیگر | `internal_error` |

استاندارد طبقه‌بندی — «ساختاری، نه متن» (Structural evidence only):

- TLS فقط زمانی `network_tls_untrusted` می‌شود که مدرک ساختاری حمل شود: `HttpRequestException` با `HttpRequestError.SecureConnectionError`. متن پیام `AuthenticationException` (هر قدر هم حاوی کلمه TLS باشد) تکیه‌گاهی برای TLS نیست؛ `AuthenticationException` همیشه `authentication_failed` است.
- `TimeoutException` عاریتِ ساده هیچ مدرک ساختاری دربارهٔ اینکه چه چیزی منقضی شد (شبکه، دیتابیس، فایل‌سیستم، عملیات داخلی) حمل نمی‌کند و هرگز `network_timeout` نمی‌شود — به مسیر ناشناخته (`internal_error`) می‌رود. زمان‌بندی شبکه تنها از `SocketException` با `SocketErrorCode == TimedOut` یا `HttpRequestException` با یک کد ساختاری شناخته‌شده ثابت می‌شود. این طبقه‌بندی از طریق زنجیرهٔ `InnerException` نیز جستجو می‌شود.
- خطاهای DNS و اتصال (`NameResolutionError`، `ConnectionError`، `ConnectionRefused`) هرگز به TLS یا دیتابیس نگاشت نمی‌شوند؛ `network_unreachable` هستند و retryable.
- `HttpRequestException` با `UserAuthenticationError` احراز هویت کاربر است، نه TLS یا شبکه؛ `authentication_failed` می‌شود.

### کدهای رزرو‌شده ولی غیر‌متصل فعلی

`access_denied` (بدون exception type نگاشت‌شونده؛ مسیر مجوز در این فاز بر‌اساس framework و code پایدار باقی می‌ماند)، `licensing_activation_failed`، `schema_migration_failed` و `business_validation_failed` در کاتالوگ باقی می‌مانند تا قرارداد نهایی تحویل داده شود. هیچ‌کدام از آن‌ها در `ErrorClassifier` تولید نمی‌شوند؛ تا یک failure path معنایی برای این کدها مشخص شود (فاز بعدی)، آن‌ها فقط در کاتالوگ و تست کاتالوگ حضور دارند.

### قواعد retry

فقط خطاهای گذرا retryable: `network_unreachable`، `network_timeout`، `database_unavailable`، `database_timeout`، `database_busy` (انتظار قفل برنامه‌ای)، `database_connection_closed`، `concurrency_conflict` (deadlock). موارد دیگر **قابل‌تلاش نیستند**: `unique_constraint_conflict` (تکراری)، احراز هویت، مجوز، پیکربندی، فایل‌سیستم، دیسک پر، مهاجرت، اعتبارسنجی.

## سیاست لاگ و حریم خصوصی (لاگ‌گر Safe)

- هیچ exception объекта، متن استثنا، path، route metadata، TraceIdentifier، header کلاینت یا پیام ورودی در لاگ نوشته نمی‌شود.
- لاگ فقط: `FailureId=<correlationId>` + `Method` + `ExceptionType` (Type FullName). `Exception` از لاگ داده نمی‌شود.
- خطاهای `bad_request` (پیکربندی/بدنه) در pipeline **بدون لاگ** باقی می‌مانند.
- هدر `X-Correlation-Id` پاسخ با `FailureId` لاگ یکسان است. لاگ مراکز پشتیبانی، correlationId را برای ردگیری دستی استفاده می‌کنند.
- پاسخ خطا هرگز cached نیست (`Cache-Control: no-store` + `Pragma: no-cache`).
- `PendingDatabaseMigrationCheckService` لاگ قبلی با exception object رد می‌شود؛ تنها `ExceptionType={FullName}` ثبت می‌شود (پیام کامل ممکن است SQL text را حمل کند).

## افزودن خطای جدید (راهنمای توسعه‌دهنده)

1. کد پایدار snake_case جدید را به `ErrorCatalog` اضافه کنید (پیام فارسی + suggestedAction + وضعیت + retryability در جدول یکه). اگر دستهٔ جدیدی است، `ErrorCategory` را گسترش دهید و `ErrorCategoryNames.Code()`/`FromCode()` را هم‌زمان آپدیت کنید — کدهای wire از متن استنباط نمی‌شوند و هرگز تغییر نکنند.
2. **طرح تمهید (suggestedAction) زیر محدودیت امنیت Runtime است:** هیچ `suggestedAction` نباید کاربر را به اعطای `db_owner` یا `CREATE DATABASE` به حساب Runtime راهنمایی کند. حساب Runtime فقط `db_datareader` و `db_datawriter` دارد؛ ساخت دیتابیس تازه فقط در Setup و با حساب DBA یا حساب ارتقای (Migration) مستقل انجام می‌شود. چنین پیشنهاد ناایمن قابل بازگشت نیست و با تست Regression پایین (`DatabasePermissionDenied_SuggestionIsRuntimeSafe_AndSetupOnly`) مسدود می‌شود.
3. نگاشت آن را در `SqlErrorClassifier.MapNumber` برای شمارهٔ SQL (یا `ErrorClassifier` برای استثنای نوع‌دار) اضافه کنید. هیچ mapping سفارشیِ ساده‌ای از پیام استثنا اضافه نکنید.
4. تست‌های مربوطه را در `ErrorContractTests.cs` گسترش دهید (ارسال → خطا → body → لاگ).
5. تست‌های فعلی (`ApiUnexpectedErrorHandlerTests`، `SafeExceptionLoggingTests`، `SafeRequestExceptionPipelineTests`، `PendingDatabaseMigrationCheckServiceTests`) را بدون تعطیلی نگه دارید.

## قرارداد فرانت‌اند (فاز ۳ — یک ماژول مشترک، نه سه مپ جدا)

صفحات مشتری (صفحات pre-sign-in و first activation) یک ماژول مشترک دارند: `ClientApp/src/api/errorContract.ts`. هر صفحه فقط نگاشت کد پایدار به راهنمای فارسی خودش را در مپ اختصاصی نگه می‌دارد؛ همهٔ خواندن و تفسیر بدنهٔ پاسخ و ترجمهٔ شکست اتصال از این ماژول عبور می‌کند. قاعده‌ها:

- **بدنهٔ ۵xx هرگز نمایش داده نمی‌شود.** `parseCustomerError` برای ۵xx فقط کد پایدار (`detail`/`errorCode` به قالب snake_case) را بیرون می‌دهد؛ متن خام (`title`، `error`، پیام استثنا) هرگز برای ۵xx نمایش داده نمی‌شود و پیام ثابت صفحه نمایش داده می‌شود. این قاعدهٔ فاز ۲ است و در `client.ts` برای صفحات authenticated هم پابرجا مانده است.
- **بدنهٔ ۴xx فقط فیلدهای پایدار بیرون داده می‌شوند**: کد پایدار (`detail` یا `errorCode` با قالب `^[a-z][a-z0-9_]{2,63}$`)، شناسهٔ پیگیری سرور-تولید (۳۲ کاراکتر hex؛ مقادیر مشتری‌کنترل هرگز استفاده نمی‌شوند)، برچسب `isRetryable` (فقط boolean واقعی)، و متن فارسی سرور (`userMessage`/`title`) به عنوان fallback پس از مپ کد صفحه.
- **کدهای پایدار هرگز به‌عنوان متن نمایش داده نمی‌شوند**: نه `detail` خام، نه `error`، نه `title` جعلی چیزی به کاربر نشان داده نمی‌شود؛ فقط پیام فارسی مپ‌شده یا متن سرور-تولید امن.
- **شکست اتصال هرگز خروجی مرورگر را ننمایاند**: `TypeError` در `fetch` همیشه به پیام فارسی `خطای ارتباط با سرور.` ترجمه می‌شود؛ متن خطای مرورگر هرگز در UI ظاهر نمی‌شود.
- **هیچ تصمیم امنیتی در فرانت‌اند نیست**: این ماژول اجازه احراز هویت یا مجوز نداده و هیچ چیزی دربارهٔ مجوز جمع‌آوری نمی‌کند؛ تمام پروسهٔ مجوز سمت سرور پابرجا مانده است.
- صفحهٔ `ProvisioningEnrollmentPage` پیش از این `detail` خام را به کاربر نشان می‌داد؛ پس از این فاز با مپ پایدار `enrollment_*` و fallback `title`/پیام ثابت صفحه نمایش داده می‌شود. قاعدهٔ اولویت FirstActivationFlow (مپ کد اولویت دارد؛ سپس 404/429/503؛ سپس fallback) و منطق LicenseActivationPage (ترجیح سطح وضعیت: 401/403 → 503 → مپ کد → 409) دست‌نخورده مانده‌اند.
- پاسخ خطای handled در `ApiEndpoints.CompleteProvisioningEnrollmentAsync` هم‌اکنون همان بستهٔ پایدار مسیر مرکزی را می‌فرستد — با `ApiErrorResponses.BuildBody` و `ErrorClassification` مشترک: کد پایدار (`detail`/`errorCode`)، شناسهٔ پیگیری سرور-تولید (۳۲ hex؛ `X-Correlation-Id` هدر هم‌مهاجرِ همان مقدار)، متن فارسی ثابت صفحه، عمل-اصلاحِ فارسی ثابت (`suggestedAction`؛ با جدول مشخص به‌جای استنتاج)، `category`/`severity`/`timestamp`/`source`، و `isRetryable` (ثبت‌های busy/rate-limited قابل‌تلاش؛ expired/invalid دائمی) — نه پاسخ توصیف (`Problem`) بدون شناسهٔ پیگیری.

## آزمون‌های فاز ۱ و ۲

`ErrorContractTests.cs`: correlation-id مشترک پاسخ/لاگ، ساختار ProblemDetails، نگاشت SQL، مجوز Windows≠دیتابیس، شبکه≠پیکربندی، خطای ناشناخته بدون افشای داخلی، TLS≠ساختار (نه متن)، `TimeoutException` عاریتِ ساده (`internal_error`)، socket timed-out (`network_timeout`)، تست پاسخ HTTP آغازشده (no-op)، هدر stale حذف، `Retry-After` (فقط ۵xx قابل‌تلاش)، retryability، لغو کلاینت/۴۹۹، صفحه غیر API. تست‌های موجود Customer + Integration (`SafeRequestExceptionPipelineTests`، `ApiUnexpectedErrorHandlerTests`، `SafeExceptionLoggingTests`) باید همچنان پاس شوند. فاز ۲: تغییر وضعیت پاسخ بر حسب طبقه‌بندی (نه ۵۰۰ ثابت)، حذف `Retry-After` stale، پاسخ‌های هیچ‌مقدار دوم روی پاسخ آغازشده.

---

## بخش Vendor (فاز ۴)

مسیر خطای Vendor (`Vendor/`) مستقل از این سند است اما اصول و قرارداد آن را به اشتراک می‌گذارد:

- کاتالوگ پایدار: `Vendor/Vendor.Host/Errors/ErrorCatalog.cs` (با کدهای جدید `schema_update_in_progress`، `ddl_permission_denied` و `schema_review_required` با پیام فارسی مبتنی بر وضعیت دیتابیس؛ `schema_update_required` کاتالوگ غیرقابل‌تلاش است (`retryable=false`)، اما پاسخ گارد در حالت Auto بدون خطای ثبت‌شده همان کد پایدار را با retryability/suggestedAction و `Retry-After: 30` از `schema_update_in_progress` حمل می‌کند — Migration می‌تواند بدون اقدام اپراتور به‌پایان برسد؛ Confirm-mode و به‌روزرسانی ناموفق همچنان non-retryable می‌مانند).
- طبقه‌بندی با نوعِ استثنا و شماره SQL فقط (`ErrorClassifier`، `SqlErrorClassifier`) — بدون keyword-search متن استثنا، بدون حدس timeout، جداکردن TLS ≠ auth، Windows permissions ≠ DB permissions.
- قرارداد پاسخ: `Vendor/Vendor.Host/Errors/ApiErrorResponses.cs` — RFC 9457-style با فیلدهای `title`/`detail`/`errorCode`/`category`/`severity`/`userMessage`/`suggestedAction`/`correlationId`/`isRetryable`/`timestamp`/`source`. هدر `X-Correlation-Id`، `Cache-Control: no-store`، `Pragma: no-cache`؛ `Retry-After` فقط برای retryable ≥ ۵۰۰.
- Middleware: `VendorSafeRequestExceptionMiddleware` (499/abort برای لغو کلاینت؛ هیچ بدنه دوم؛ هیچ لاگ پرریسک).
- Runtime identity غير از Setup/Migration: `database_permission_denied` هرگز ارتقای Runtime به db_owner/db_ddladmin/CREATE DATABASE را پیشنهاد نمی‌دهد.
- Frontend (فاز ۵): `Vendor/Vendor.Web/src/lib/vendorApi.ts`، `App.tsx` و فرم‌ها — فقط `errorCode`/`userMessage` پایدار خوانده می‌شود؛ correlationId پس از اعتبارسنجی نمایش داده می‌شود؛ هیچ‌وقت متن خام سرور نشان داده نمی‌شود.

جزئیات کامل: [`VENDOR_ERROR_HANDLING.md`](VENDOR_ERROR_HANDLING.md).
