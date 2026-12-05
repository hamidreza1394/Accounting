# تحویل وظیفه — UNNUMBERED-vendor-totp-schema-signin

- **Issue:** `UNNUMBERED` (گزارش مالک: `Invalid object name 'VendorTotpAuthenticators'` هنگام تأیید TOTP)
- **Agent/مسئول:** Claude
- **تاریخ:** 2026-12-05
- **وضعیت:** انجام‌شده (اتصال واقعی دستگاه مالک بررسی نشد)

## هدف و معیارهای پذیرش
- [x] بازتولید و تعیین علت ریشه‌ای
- [x] ورود TOTP روی دیتابیس تازه و ارتقایافته
- [x] خطای روشن به‌جای استثنای خام SQL، بدون Migration یا جدول تازه و بدون افزایش دسترسی Runtime

## علت ریشه‌ای (با شاهد)
- `VendorTotpAuthenticator` ← `ToTable("VendorTotpAuthenticators")` و Migration `20261202160000_VendorTotpAuthenticators` همان جدول را در Schema پیش‌فرض می‌سازد؛ Migration در اسمبلی `Vendor.Persistence` است.
- پیش‌فرض D-129 در Development `Confirm` بود: Migration فقط پس از ورود مدیر. مسیر `/api/auth/*` از محافظ معاف بود و `totp/verify` در `EnsureLegacyMigratedAsync` به جدول تازه کوئری می‌زند (وابستگی افزوده‌شده در PR #875).
- بازتولید: دیتابیس آزمایشی تا `20261201064250` + Host با تنظیم پیش‌فرض Development ← همان `SqlException`.
- Startup هیچ Migrationی در `Confirm` اجرا نمی‌کند؛ ابزار راه‌اندازی Development لاگین Runtime فقط `db_datareader`/`db_datawriter` می‌سازد.
- **بررسی نشد:** Connection String و `__EFMigrationsHistory` دستگاه مالک (دسترسی وجود نداشت). کوئری فقط‌خواندنی برای تأیید:
  ```sql
  SELECT @@SERVERNAME, DB_NAME();
  SELECT MigrationId FROM dbo.__EFMigrationsHistory ORDER BY MigrationId;
  SELECT OBJECT_ID(N'dbo.VendorTotpAuthenticators');
  ```

## خلاصه تغییرات
- D-135: پیش‌فرض `Auto` در Development؛ بستن ورود تا ارتقا در `Auto`؛ ترجمهٔ خطای 207/208 به `503` در `Confirm`؛ پیام مستقل `ddl_permission_denied`.
- پنل: نمایش پیام سرور برای کدهای `schema_*` در صفحهٔ ورود؛ بازسازی `wwwroot`.

## اقدام لازم در محیط مالک
- اگر لاگین اتصال برنامه DDL ندارد: متغیر `FARANO_VENDOR_ConnectionStrings__VendorMigrationDb` را به همان سرور و دیتابیس Vendor با هویتی دارای حق تغییر ساختار تنظیم و برنامه را دوباره اجرا کنید.
- کلید TOTP نمایش‌داده‌شده در تصویر Debugger ارسالی را افشاشده بدانید: پس از ورود، Authenticator تازه ثبت و قبلی حذف شود.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| تست‌های جدید پیش از اصلاح | ناموفق (مورد انتظار) | ۱۱ شکست از ۱۲۹ |
| همان مجموعه پس از اصلاح اولیه | ۱۲۸ موفق / ۱ ناموفق | خواندن غیرضروری وضعیت در `Confirm`؛ اصلاح شد |
| `dotnet test` پروژهٔ `Vendor.Host.Tests` کامل (SQL Server 2022 در Docker) | ۱۰۵۶ موفق، ۶ ناموفق، ۱۹ ردشده از ۱۰۸۱ | ۶ شکست: نام کاتالوگ/`localhost` موردنیاز تست‌ها در محیط محلی |
| تکرار ۶ مورد با کاتالوگ‌های مطابق CI | موفق | `VDB` مطابق `run-vendor-ci-database-checks.sh` |
| `Vendor.Web`: `npm run typecheck`، `npm test`، `npm run build` | موفق (۳۲۷/۳۲۷) | |
| Windows CNG، Windows Credential Manager، SoftHSM، دستگاه مالک | اجرا نشده | محیط Linux بدون این قابلیت‌ها |

## امنیت، داده و سازگاری
- بدون Migration/Schema تازه، بدون حذف داده، بدون تغییر مجوز Runtime. محافظ سخت‌گیرتر شده است (ورود در `Auto`).

## ریسک‌ها و کارهای باقی‌مانده
- ریسک‌های D-135. ابزار خط فرمان رسمی Migration و ارتقای دیتابیس مشتری در PR جداگانه.
- بازبینی مستقل فقط‌خواندنی (`pr-review-toolkit:code-reviewer`، opus، حدود ۱۲۸هزار توکن، یک رفت‌وبرگشت): دو یافتهٔ مهم (`/api/auth/me` بدون محافظ به جدول تازه نیاز داشت؛ `sessions` ناخواسته مسدود بود). هر دو با تست ناموفق تأیید و اصلاح شدند.

## شناسه‌های Git
- Branch: `fix/vendor-totp-schema-signin`
- Pull Request: در توضیحات PR
