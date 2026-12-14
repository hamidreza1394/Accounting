# مدیریت خطای یکپارچه در Vendor (فاز ۴)

این سند معماری مدیریت خطای سامانهٔ فروشنده (Vendor, `Vendor/`) را توضیح می‌دهد: کاتالوگ کدها، طبقه‌بندی، قرارداد پاسخ HTTP، لاگ، امنیت Runtime/Setup و رفتار Frontend. این سند جایگزین سند `docs/ERROR_HANDLING.md` (که همان مسیر Customer را مستند می‌کند) نمی‌شود؛ اصول مشترک است و کد پایین‌تر از آن پیروی می‌کند.

## کاتالوگ کدها

نسخهٔ پایدار در `Vendor/Vendor.Host/Errors/ErrorCatalog.cs`. هر کد دارای یک معنای ثابت، یک پیام فارسی، یک اقدام پیشنهادی و وضعیت قابل‌خطا به‌طور ساختاریافته (status، retryable) است. کدها هرگز از متن استثنا استنباط نمی‌شوند؛ نگاشت استثنائات به کاتالوگ فقط با نوع استثنا یا شماره خطاِ ساختاریافتهٔ SQL انجام می‌شود.

### نگاشت SQL Server (`SqlErrorClassifier.MapNumber`)

شماره + کلاس SQL را به کد پایدار نگاشت می‌کند (همان اعداد Customer؛ امضا مستقل از کدهای Vendor):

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
| ۲۶۰۱، ۲۶۲۷ | `unique_constraint_conflict` (خطای تکرار — غیرقابل Retry خودکار) |

شماره/کلاس نقشه‌نشده `null` را برمی‌گرداند؛ کد `database_error` از کد دیگر پیش‌تر در زنجیرهٔ exception نشده باشد (مثلاً `DbUpdateException` از این مقدار استفاده نخواهد کرد؛ نگاشت استثنا `DbUpdateException → database_error` با اولویت پایین‌تر اعمال می‌شود).

### نگاشت استثنائات (`ErrorClassifier`)

فقط نوع ساختار یافته؛ هرگز متن استثنا:

| نوع | کد | وضعیت |
| --- | --- | --- |
| `DevelopmentSigningTrustConflictException` | `signing_trust_conflict` | 409 |
| `DevelopmentSigningTrustRevokedException` | `signing_trust_revoked` | 409 |
| `DbUpdateConcurrencyException` | `concurrency_conflict` | 409 |
| `UnauthorizedAccessException` | `windows_permission_denied` | 500 |
| `SqlException` | (شماره SQL) | 409 (1205/2601/2627)، 500–503 |
| `CryptographicException` | `crypto_signing_failed` | 500 |
| `DevelopmentSigningDirectoryException` | `windows_permission_denied` | 500 |
| `OptionsValidationException` | `config_invalid` | 500 |
| `Pkcs11Exception` | `hardware_security_unavailable` | 503 |
| `HttpRequestException` (SecureConnectionError) | `network_tls_untrusted` | 500 |
| `HttpRequestException` (UserAuthenticationError) | `authentication_failed` | 500 |
| `HttpRequestException` (ناموجود یا سایر) | `network_unreachable` | 503 |
| `SocketException` (TimedOut) | `network_timeout` | 503 |
| `SocketException` (سایر) | `network_unreachable` | 503 |
| `AuthenticationException` | `authentication_failed` | 500 |
| `DbUpdateException` | `database_error` | 500 |
| `IOException` | `file_system_error` | 500 |
| `BadHttpRequestException` | `bad_request` (status فریم‌ورک) | 400–413 |
| هر نوع دیگر | `internal_error` | 500 |

**timeout ≠ cancellation:** یک `TimeoutException` bare هیچ‌وقت به‌عنوان خطای شبکه گزارش نمی‌شود؛ تنها سوکت/transport زمان‌سنجی‌شده که نشانه ساختاریافته دارد، `network_timeout` را طبقه‌بندی می‌کند. Cancellation (`OperationCanceledException`) در سطح middleware با مسیر ۴۹۹/abort مدیریت می‌شود — اما فقط درصورتی‌که `RequestAborted` هماهنگ شده باشد (کلاینت اتصال را قطع کرده باشد)؛ یک `OperationCanceledException` که RequestAborted آن نشانه‌گیری نشده باشد به همان مسیر طبقه‌بندی می‌رسد و با `internal_error` برگشت می‌کند. این تمایز برای تشخیص خطا در حوادث عملیاتی مهم است.

**یک exception `PlatformNotSupportedException` نیز هیچ‌وقت به سخت‌افزار یا امضا نسبت داده نمی‌شود**، چون نگاشتی معتبر ندارد؛ آن با `internal_error` طبقه‌بندی می‌شود؛ علتش قابل حدس نیست.

**TLS ≠ احراز هویت:** `HttpRequestException` با `SecureConnectionError` به `network_tls_untrusted` طبقه‌بندی می‌شود؛ `UserAuthenticationError` به `authentication_failed`. یک TLS نامعتبر هرگز به‌عنوان auth شکست طبقه‌بندی نمی‌شود و خطاهای احراز هویت هرگز به‌عنوان TLS نیستند.

**مجوز ویندوز ≠ مجوز دیتابیس:** `UnauthorizedAccessException` (یا `DevelopmentSigningDirectoryException`) به `windows_permission_denied` طبقه‌بندی می‌شود و به هیچ‌وجه با `database_permission_denied` مخلوط نمی‌شود.

**خطاهای ناشناخته هرگز هیچ علت ساختیافته‌ای را به خود نمی‌گیرند** — بازگشت به `internal_error` (شامل خطاهایی با متن اشتباه در بدنه)، و هرگز به کد موجود طبقه‌بندی نمی‌شوند.

## قرارداد پاسخ (RFC 9457-style)

همهٔ خطاهای غیرمنتظره از `VendorSafeRequestExceptionMiddleware` و `ApiErrorResponses.WriteProblemAsync` می‌گذرند. بدنه JSON با سیمفکی `application/problem+json`:

| فیلد | معنا |
| --- | --- |
| `title` / `userMessage` | پیام فارسی — مقدار ثابت از کاتالوگ (یا messageOverride با تمایز مسیر) |
| `status` | کد HTTP وضعیت |
| `detail` / `errorCode` | کد پایدار snake_case |
| `category` / `severity` | دستهٔ پایدار و شدت عملیاتی |
| `suggestedAction` | اقدام عملیاتی پیشنهادی (فارسی) |
| `correlationId` | ۳۲ hex — سازگارِ هدر و لاگ |
| `isRetryable` | فقط در خطاهای گذرا (شبکه/دیتابیس/تداخل) |
| `timestamp` | ISO 8601 UTC |
| `source` | مقدار ثابت `Vendor` |

هدرها: `X-Correlation-Id`، `Cache-Control: no-store`، `Pragma: no-cache`. `Retry-After: 30` فقط برای خطاهای retryable با Status ≥ ۵۰۰ فرستاده می‌شود؛ خطاهای غیرقابل‌تکرار (یا سطح کمتر از ۵۰۰) هیچ‌وقت آن را نخواهیم گرفت. بدنه هرگز exception، stack trace، connection string، SQL یا token/secret را منتقل نمی‌کند — فقط پیام کامپیوترشده (fixed Persian).

**مسیری غیر-API** (صفحه): پیام کلی متن ساده با شناسهٔ پیگیری؛ هیچ استثنایی در آن نیست.

**نسخهٔ override:** `WriteProblemAsync` `messageOverride` پذیرفته می‌شود (مثلاً sign-in در حالت 503 با `signInNeedsUpdateMessage`). این override هرگز کد یا category را تغییر نمی‌دهد؛ فقط پیام فارسی را جایگزین می‌کند — catalog همچنان منبع حقیقت است.

## عکس‌العمل‌های موجود در مسیر API (schema guard)

`/api/system/schema` و گارد `/api/*` نشانگر دیتابیس عقب‌افتاده هستند. در هر وضعیت مشخص، کد پایدار و پیام فارسی:

| کد | وضعیت | پیام |
| --- | --- | --- |
| `schema_update_required` | 503 | Confirm: «ساختار دیتابیس با نسخه برنامه هم‌خوان نیست...»؛ Auto: «به‌روزرسانی خودکار دیتابیس در حال انجام است...» |
| `schema_review_required` | 503 | «به‌روزرسانی در انتظار شامل عملیاتی است که ممکن است داده را حذف یا بازنویسی کند...» |
| `schema_state_unsafe` | 503 | «دیتابیس قابل اثبات... نیست...» |
| `schema_update_failed` | 503 | «به‌روزرسانی خودکار دیتابیس ناموفق بود...»؛ شامل override پیام «حساب اتصال برنامه مجوز تغییر ساختار ندارد...» وقتی علت شکست `ddl_permission_denied` باشد |

کدهای `schema_update_in_progress` و `ddl_permission_denied` کاتالوگ‌بندی شده‌اند اما در پاسخ گارد پایدار به کار نمی‌روند: حالت Auto پاسخ را با کد `schema_update_required` و پیام «به‌روزرسانی خودکار ... در حال انجام است...» می‌فرستد، و override پیام مجوز DDL با کد پایدار `schema_update_failed` فرستاده می‌شود. کدها هرگز با هم جابجا نمی‌شوند.

حالت Auto بدون خطای ثبت‌شده (Migration در جریان همگام‌سازی است) یک استثنای محدود است: پاسخ کد پایدار `schema_update_required` را حفظ می‌کند، اما retryability، suggestedAction و Retry-After: 30 از `schema_update_in_progress` حمل می‌شود، چون Migration می‌تواند بدون اقدام اپراتور به‌پایان برسد و گارد را باز کند — بازگشت به همان وضعیت (retry) مسیر بازیابی صحیح است. Confirm-mode، وضعیت Unsafe/ReviewRequired و هر به‌روزرسانی ناموفق همچنان non-retryable می‌مانند (`retryable: false`)؛ Retry-After فقط برای خطاهای retryable با Status ≥ ۵۰۰ فرستاده می‌شود.

## لاگ

`SafeExceptionLogging.LogRequestFailure` فقط شناسهٔ مستقل (correlation id)، متد استاندارد شده و نوع استثنا (full name) را لاگ می‌کند. متن استثنا، stack trace، مسیر، route metadata، `TraceIdentifier` یا header caller (مثلاً چیزی قابل تنظیم توسط کلاینت) هرگز لاگ نمی‌شود. شناسهٔ لاگ همان خروجی مشترک (`X-Correlation-Id` + بدنه) است؛ پشتیبانی می‌تواند پیام پرس‌وجو را با خطای لاگ ارتباط دهد.

## امنیتی هرزگی

- عدم افشای جزئیات: بدنه همیشه حاوی پیام ثابتِ کاتالوگ و فیلدهای پایدار است — هرگز متن استثنا یا stack trace.
- correlation id: ساختار ۳۲ hex — با اعتبارسنجی، caller-controlled ارزش ثابت نشده و هرگز در لاگ caller-values استفاده شده‌اند.
- Runtime identity غیر از Setup/Migration: `database_permission_denied` پیشنهاد می‌دهد بررسی دسترسی Runtime را با مدیر دیتابیس داشته باشید؛ به هیچ‌وجه ارتقای مجوز Runtime به `db_owner`/`db_ddladmin`/`CREATE DATABASE` توصیه نمی‌شود. ساخت یا توسعهٔ دیتابیس فقط در Setup/Migration توسط حساب مستقل مجاز است (D-129).
- امنیت cookie، anti-forgery و sign-in موجود؛ APIهای تنظیم شد با enforce مشترک.

## رفتار Frontend (فاز ۵)

`Vendor/Vendor.Web/src/lib/vendorApi.ts`:

- `getJson`/`sendJson` فقط برای خطای ۵xx، متن فارسی درجهٔ‌اوی (`userMessage`) را نمایش می‌دهند — هیچ‌وقت متن خام استثنا یا پاسخ سرور را نشان نمی‌دهد.
- برای خطای ۴xx، map نمایش خطا در page override می‌شود (هر صفحه پیام خاص خود را دارد)؛ کد پایدار (`errorCode`) همواره از بدنهٔ پایدار خوانده می‌شود.
- `VendorApiError.correlationId` از بدنهٔ contracts فقط پس از اعتبارسنجی ۳۲ hex استفاده می‌شود و در متن خطای > ۴۰۰ نمایش داده می‌شود.
- `App.tsx` login 503 schema check: با `schema_update_required`/`schema_review_required` و Persian message واقعی (نه کد raw) پشتیبانی می‌شود.

## تست‌های واحد (فاز ۶)

`VendorErrorHandlingTests` (جدید) — کاتالوگ منطبق بر تمامی کدها؛ نگاشت استثنائات نوع-only؛ timeout ≠ cancellation؛ TLS ≠ auth؛ مجوز ویندوز ≠ دیتابیس؛ `SqlErrorClassifier` روی شماره+کلاس بدون ساخته `SqlException`؛ correlationId با اعتبارسنجی و نبود junk؛ قرارداد پاس‌برگ با سرآیندهای ایمنی؛ لاگ فقط داده‌های ایمن. تست‌های Endpoint-مربوط فاز ۲ با `errorCode` و `userMessage` از حالت `error`/`message` تغییر یافته‌اند (`VendorSchemaUpdateTests`، `VendorSchemaGuardHostWiringTests`، `VendorTotpSchemaUpgradeSignInTests`، `VendorAuthenticationSecurityTests`).

تعیین‌کنندهٔ مسیر باید نگه دارد: تست‌های `VendorCustomer*HttpIntegrationTests`، `VendorMultiAuthenticatorTests`، `VendorIndividualScopeHttpTests`، `VendorLicenseEnvelopeExportHttpIntegrationTests` و `VendorCustomerProvisioningDualHostE2ETests` هنوز به پاسخ‌های سنتی endpointها (`{ error: ... }`) ارجاع می‌دهند؛ endpointها عمدی طور سنتی باقی مانده‌اند — Phase 2 تنها «مسیرهای** داخلی exception‌برگیر و گارد schema» را به قرارداد منتقل کرد. وقتی این endpointها به کامپیوتر خطا منتقل شوند، این تست‌ها باید با آن‌هم از `error` به `errorCode`/`userMessage` منتقل شوند.

در تست‌های HTTP با `DefaultHttpContext`، هر تستی که بدنه را می‌خواند باید `Response.Body` را به `MemoryStream` قابل‌خواندن/Seek اختصاص دهد؛ مقدار پیش‌فرض `Stream.Null` در ASP.NET Core 10 دادهٔ نوشته‌شده را نگه نمی‌دارد.

Frontend تست‌های contract `vendorApi.test.ts` (جدید) — `errorCodeOf`، `userMessageOf`، `correlationIdOf`، `getJson`/`sendJson` روی ۴xx/۵xx.

## مستندات مرتبط

- `docs/ERROR_HANDLING.md` — معماری مشترک Customer (نفس مسیر/قرارداد، نمونهٔ reference).
- `docs/SECURITY.md` — وضعیت امنیت هر دو سامانه.
- `docs/TESTING.md` — وضعیت تست (فاز ۶).
- `docs/DEPLOYMENT.md` — استقرار با قرارداد خطایVendor.
- `docs/INDEX.md` — راهنمای عادی.

### Regression در پاسخ Schema Guard (PR #971)

در حالت `Auto`، پاسخ مسدودکنندهٔ ورود از همان قرارداد مرکزی `application/problem+json` استفاده می‌کند. تست `VendorSchemaGuardHostWiringTests.AutoMode_BlocksSignInUntilTheSchemaIsCurrent` باید `errorCode` ساختاریافته را از JSON بخواند؛ جست‌وجوی رشته در کل بدنه قرارداد قدیمی (`error`) را فرض می‌کند و با بدنهٔ جدید (`detail`/`errorCode`) شکست کاذب می‌دهد. تست همچنان Status=503 را جداگانه الزام می‌کند.
