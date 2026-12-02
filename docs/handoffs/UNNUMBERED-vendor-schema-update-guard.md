# تحویل وظیفه — UNNUMBERED-vendor-schema-update-guard

- **Issue:** `UNNUMBERED` (درخواست مستقیم مالک؛ شمارهٔ جعلی ساخته نشد)
- **Agent/مسئول:** Claude (Claude Code)
- **تاریخ:** 2026-12-02
- **وضعیت:** انجام‌شده در کد و تست‌های واحد/Pipeline؛ مسیر اعمال روی SQL Server واقعی در این محیط **اجرا نشد** (Docker/SQL Server در دسترس نبود)؛ تست‌های آن نوشته شده و فقط در CI اجرا می‌شوند.

## هدف و معیارهای پذیرش
- [x] وقتی دیتابیس Vendor از مدل عقب است، به‌جای خطای خام `Invalid column name` پیام واضح فارسی نمایش داده شود.
- [x] Development: پیام + پرسش تأیید (با گواهی Backup) و اعمال فقط پس از تأیید مدیر مجاز.
- [x] Production/Staging: اعمال خودکار هنگام راه‌اندازی + اعلان «به‌صورت خودکار به‌روزرسانی شد» یا علت شکست.
- [x] دیتابیس خالی/بیگانه هرگز خودکار تغییر نکند.
- [x] (P1 بازبینی PR #870) دیتابیسِ بررسی‌شده همان دیتابیسِ Migrate‌شده باشد؛ اثبات از هویت گزارش‌شدهٔ SQL Server روی همان اتصال؛ عدم تطابق/اثبات‌نشدن ← بدون DDL.
- [x] Migration مخرب/ناشناخته (`ReviewRequired`) هرگز خودکار یا از پنل اعمال نشود (allow-list).
- [x] قطعی موقت SQL Server در Auto: Backoff محدود و سپس توقف کنترل‌شدهٔ Host؛ خطای دائمی پیکربندی: بدون تکرار و بدون توقف.
- [x] UI: Polling محدود/لغو در Unmount، هشدار `auditRecorded=false`، شمارندهٔ مستقل از مجوز، متن Off، `JalaliDateField` (تاریخ نامعتبر `''` نمی‌فرستد و Save را می‌بندد).
- [ ] اثبات روی SQL Server واقعی (اجرا نشد؛ Docker در محیط موجود نبود).

## خلاصه تغییرات
- سرویس `VendorSchemaService` (خواندن وضعیت، اعمال سریال‌شده، Audit) و قاعدهٔ خالص `VendorSchemaEvaluator` (حالت جدید `ReviewRequired`).
- `VendorMigrationTarget.cs` (جدید): `VendorDatabaseIdentity` (ServerName + DB_NAME + service_broker_guid)، `IVendorMigrationTarget`/`EfVendorMigrationTarget` (هویت، وضعیت و DDL روی یک اتصال باز) و `VendorMigrationInspector` (طبقه‌بندی allow-list).
- جریان `ApplyAsync`: وضعیت Runtime ← باز کردن مقصد ← مقایسهٔ هویت (فقط با اتصال جدا) ← وضعیت/ریسک روی خود مقصد ← `MigrateAsync` ← خواندن مجدد وضعیت مقصد ← اثر قابل مشاهده روی دیتابیس Runtime.
- Startup: `VendorSchemaStartup.EnforceAsync` با `VendorSchemaStartupPolicy` (۶ تلاش، ۵..۶۰ ثانیه)؛ `VendorSchemaStartupService` در پایان بودجه Host را با کد خروج ۱ متوقف می‌کند (به‌جز خطای دائمی).
- تست‌های Host: `VendorTestHostDefaults` (پیش‌فرض `SchemaUpdate:Mode=Off` برای Hostهای تست نامرتبط)، `VendorSchemaGuardHostWiringTests` (Pipeline واقعی Program).
- `VendorSchemaUpdateOptions`: حالت‌های `Off|Confirm|Auto` با پیش‌فرض محیطی؛ مقدار نامعتبر = خطا.
- Endpointهای `GET /api/system/schema` و `POST /api/system/schema/apply`؛ میان‌افزار `UseVendorSchemaGuard` (503 با کد پایدار).
- `VendorSchemaStartupService` (BackgroundService) هنگام راه‌اندازی (فقط Auto).
- پنل: `SchemaUpdateNotice` + پیام 503 در `commonStatusMessage`.
- بازسازی bundle ردیابی‌شدهٔ `Vendor.Host/wwwroot` طبق قاعدهٔ مستند (WORK_LOG #851). **توجه:** bundle قبلی نسبت به `main` کهنه بود؛ خروجی جدید شامل کامپوننت‌های قبلی (مثل CustomerSetupWizard) هم هست.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Host/Schema/*` (جدید) — سرویس، گزینه‌ها، endpoint، محافظ و `VendorSchemaStartupService` (اجرای Auto در پس‌زمینه).
- `Vendor/Vendor.Host/Program.cs` — ثبت سرویس، HostedService، محافظ و endpointها.
- `Vendor/Vendor.Web/src/SchemaUpdateNotice.tsx` (+ تست)، `App.tsx`، `lib/vendorApi.ts`، `App.test.tsx` (افزودن پاسخ وضعیت Schema به صف fetch چون پوسته اکنون یک درخواست جدید می‌زند).
- `tests/Vendor.Host.Tests/VendorSchemaUpdateTests.cs` (۱۰۲ تست)، `VendorSchemaGuardHostWiringTests.cs`، `VendorSchemaMigrationTargetSqlServerTests.cs` (SQL Server واقعی؛ در CI)، `VendorTestHostDefaults.cs`.
- `Vendor/Vendor.Web/src/components/ui/JalaliDateField.tsx` و فرم‌های مصرف‌کننده (`ContractForm`، `LicenseForm`، `ProvisioningForm`، `VendorSales`) + تست‌ها.
- `docs/DECISIONS.md` (D-129)، `docs/VENDOR_LOCAL_REMOTE_DEPLOYMENT_READINESS.md`.
- `Vendor/Vendor.Host/wwwroot/**` — خروجی build.

## بازبینی مستقل
- **بازبینی بیرونی PR #870 (Greptile/CodeRabbit/مالک):** همه با کد تطبیق داده شد؛ P1 (مقصد Migration)، Retry هنگام Unavailable، بازخوانی UI، هشدار Audit، شمارندهٔ غیرمدیر، متن Off، `JalaliDateField` و تناقض مستندات اصلاح شد. هیچ‌کدام صرفاً «resolve» نشد.
- **CI قرمز واقعی کشف‌شده:** `Vendor CI/build-test-package` روی SHA قبلی ۱۱ تست را شکست داد (`503` محافظ به‌جای 401/404/400)؛ علت: Hostهای تست Development ⇒ `Confirm` و دیتابیس تست بدون تاریخچهٔ Migration ⇒ `Unsafe`. ادعای قبلی «۱۵ شکست baseline» فقط در محیط محلی صادق بود (علت واقعی محلی: نبود `FARANO_VENDOR_ConnectionStrings__VendorDb`/`DataProtection__KeysDirectory`؛ با همین متغیرها همان تست‌ها محلی هم پاس می‌شوند). رفع: `VendorTestHostDefaults`.
- **بازبین‌های مستقل فقط‌خواندنی (سطح حساس):** `security-reviewer` (opus)، `architect` (opus)، `code-reviewer`. یافتهٔ Critical/High/Blocker نبود. پذیرفته‌شده و اصلاح‌شده: حلقهٔ راه‌اندازی مجدد برای خطای دائمی (`Permanent`، `migration_target_rejected`)، اثر قابل مشاهده پس از Migration (`migration_runtime_not_updated`)، allow-list به‌جای deny-list، `CommandTimeout` ۶۰۰ ثانیه، پاک‌شدن `failureCode` کهنه، ریست پیش‌نویس نامعتبر هنگام `disabled` (قفل‌شدن Save)، Clamp ماه تقویم، تست‌های ضعیف/کد مرده، شناسهٔ Migration سخت‌کد در تست SQL. پذیرفته و در ADR ثبت‌شده: ترتیب Hosted Serviceها (Audit-checkpoint پیش از Schema)، Audit تکراری چندنمونه‌ای، مسیر بازیابی Auto.
- **ردشده با دلیل:** «شکست verification کد `migration_failed` می‌دهد» — نادرست؛ تست `Apply_HistoryStillBehindAfterMigrate_IsReportedAsFailedVerification` کد `migration_verification_failed` را تأیید می‌کند. «`Unavailable` در UI دیده نمی‌شود» — عمدی (fail-open طبق D-129).

## تصمیم‌های فنی
- ADR **D-129**. انحراف صریح از سند قبلی (Migration فقط روی DB توسعه‌ای) با تصمیم مالک؛ Migration دیتابیس مشتری مستثنا است.
- شکست Auto، Host را متوقف نمی‌کند (محافظ 503 + پیام فارسی) تا اپراتور خطای خام نبیند.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build Vendor.Host.Tests` (Release) | موفق | 0 خطا؛ CA1816 که پدید آمد رفع شد |
| `VendorSchemaUpdateTests` + `VendorSchemaGuardHostWiringTests` + `VendorSchemaMigrationTargetSqlServerTests` | ۱۱۰ موفق، ۰ ناموفق، ۴ رد‌شده | ۴ مورد SQL Server است و در این محیط اجرا نشد |
| کل `Vendor.Host.Tests` با متغیرهای شبیه CI | ۱۰۲۵ کل، **۸۷۶ موفق، ۰ ناموفق**، ۱۴۹ رد‌شده | رد‌شده‌ها: SQL Server و ویژهٔ Windows |
| کل `Vendor.Host.Tests` بدون آن متغیرها | ۱۵ ناموفق (همان مجموعهٔ قبلی) | علت: نبود `FARANO_VENDOR_ConnectionStrings__VendorDb` و `DataProtection__KeysDirectory`؛ با متغیرها پاس می‌شوند. ربطی به این تغییر ندارد |
| Mutation: حذف مقایسهٔ هویت | ۵ تست شکست خوردند | سپس بازگردانده شد |
| Mutation: حذف بررسی اثر روی دیتابیس Runtime | ۱ تست شکست خورد | سپس بازگردانده شد |
| `npm run typecheck` (Vendor.Web) | موفق | |
| `vitest run` (Vendor.Web) | **۳۱۶/۳۱۶** در ۲۵ فایل | |
| `npm run build` + بازسازی `wwwroot` | موفق | |
| `python3 scripts/check_static_assets.py` | موفق | |
| `git diff --check` | موفق | |
| CI روی `fe323fa` (`Vendor CI / build-test-package`) | `Vendor.Host.Tests`: ۱۰۲۵ کل، ۱۰۰۷ موفق، ۰ ناموفق، ۱۸ رد‌شده | شامل ۴ تست SQL Server واقعی `VendorSchemaMigrationTargetSqlServerTests`. دور اول این ۴ تست شکست خورد (اتصال به دیتابیس پیش‌فرض ناموجود CI)؛ کمکی‌های ساخت/حذف روی `master` اصلاح شد، کنترلی ضعیف نشد. Semgrep OSS دور اول به‌خاطر الگوی `csharp-sqli` روی `CommandText` قرمز بود؛ literal مستقیم شد |
| بازبینی CodeRabbit روی `3a9b581` | سه نکتهٔ معتبر | Polling پس از `failureCode` متوقف نمی‌ماند/پایان بودجه بی‌پیام بود؛ تقویم برای `max` قبل از ۱۹۹۰ پیام «بدون روز» می‌داد؛ ADR بخش «مراجع» نداشت. هر سه اصلاح شد (تست‌ها اضافه شد) |

### اجرا نشد
- تست‌های SQL Server (۱۴۹ رد‌شده) از جمله `VendorSchemaMigrationTargetSqlServerTests` و `MigrateAsync`/پرس‌وجوی هویت واقعی؛ Docker/SQL Server در محیط نبود. **نتیجهٔ این‌ها «اثبات‌نشده» است تا CI اجرا شود.**
- رفتار چندنمونه‌ای (قفل Migration EF Core)، اتصال واقعی `VendorMigrationDb` با لاگین جدا، کاربر DDL واقعی؛ مرورگر واقعی (UI فقط با Vitest دیده شد).
- `Template.sln`، E2E، `ClientApp`، CI و Semgrep.
- مرورگر واقعی/Visual Studio (UI فقط با Vitest دیده شد).

## امنیت، داده و سازگاری
- اعمال فقط با MFA + `vendor.administrators.manage` + Anti-forgery + تأیید صریح (Confirm).
- پاسخ‌ها و لاگ‌ها متن استثنا/Connection String ندارند (فقط کد پایدار و نوع استثنا).
- Migration `20261201064250` صرفاً افزودنی است (۳۱ ستون nullable، یک جدول، Indexها و CHECKهای NULL-پذیر)؛ این از خواندن کد است نه اجرا.

## ریسک‌ها و کارهای باقی‌مانده
- اثبات روی SQL Server واقعی فقط از CI انتظار می‌رود (پرس‌وجوی هویت، `MigrateAsync` با اتصال جدا).
- **Backup:** سامانه وجود Backup را بررسی نمی‌کند؛ تیک Confirm فقط اظهار اپراتور است؛ در Auto هیچ گواهی‌ای نیست (ADR D-129، ریسک الف).
- Migration مخرب/SQL خام/Rename دستی است (`ReviewRequired`)؛ Migrationی روی جدول‌های Audit/Checkpoint با Auto اعمال نمی‌شود (ترتیب Hosted Serviceها).
- Production با کاربر Runtime کم‌اختیار و بدون `VendorMigrationDb` پیام `ddl_permission_denied` می‌دهد.
- در پیکربندی دائماً غلط، Host بالا می‌ماند ولی بدون Migration؛ لاگ `Critical` ثبت می‌شود.
- بازسازی bundle تغییرات قدیمی‌تر را هم وارد می‌کند؛ حجم diff در `wwwroot` بزرگ است.

## شناسه‌های Git
- Branch: `feature/vendor-schema-update-guard`
- Commit: `5d4af7a` (آخرین commit کد/مستندات پیش از این به‌روزرسانی شناسه)
- Pull Request: #870
