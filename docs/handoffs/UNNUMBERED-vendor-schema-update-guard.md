# تحویل وظیفه — UNNUMBERED-vendor-schema-update-guard

- **Issue:** `UNNUMBERED` (درخواست مستقیم مالک؛ شمارهٔ جعلی ساخته نشد)
- **Agent/مسئول:** Claude (Claude Code)
- **تاریخ:** 2026-12-02
- **وضعیت:** انجام‌شده در کد؛ مسیر اعمال روی SQL Server واقعی **اجرا نشده** (ناقص از نظر اثبات)

## هدف و معیارهای پذیرش
- [x] وقتی دیتابیس Vendor از مدل عقب است، به‌جای خطای خام `Invalid column name` پیام واضح فارسی نمایش داده شود.
- [x] Development: پیام + پرسش تأیید (با گواهی Backup) و اعمال فقط پس از تأیید مدیر مجاز.
- [x] Production/Staging: اعمال خودکار هنگام راه‌اندازی + اعلان «به‌صورت خودکار به‌روزرسانی شد» یا علت شکست.
- [x] دیتابیس خالی/بیگانه هرگز خودکار تغییر نکند.
- [ ] اثبات روی SQL Server واقعی (اجرا نشد؛ Docker در محیط موجود نبود).

## خلاصه تغییرات
- سرویس `VendorSchemaService` (خواندن وضعیت، اعمال سریال‌شده، Audit) و قاعدهٔ خالص `VendorSchemaEvaluator`.
- `VendorSchemaUpdateOptions`: حالت‌های `Off|Confirm|Auto` با پیش‌فرض محیطی؛ مقدار نامعتبر = خطا.
- Endpointهای `GET /api/system/schema` و `POST /api/system/schema/apply`؛ میان‌افزار `UseVendorSchemaGuard` (503 با کد پایدار).
- `VendorSchemaStartupService` (BackgroundService) هنگام راه‌اندازی (فقط Auto).
- پنل: `SchemaUpdateNotice` + پیام 503 در `commonStatusMessage`.
- بازسازی bundle ردیابی‌شدهٔ `Vendor.Host/wwwroot` طبق قاعدهٔ مستند (WORK_LOG #851). **توجه:** bundle قبلی نسبت به `main` کهنه بود؛ خروجی جدید شامل کامپوننت‌های قبلی (مثل CustomerSetupWizard) هم هست.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Host/Schema/*` (جدید) — سرویس، گزینه‌ها، endpoint، محافظ و `VendorSchemaStartupService` (اجرای Auto در پس‌زمینه).
- `Vendor/Vendor.Host/Program.cs` — ثبت سرویس، HostedService، محافظ و endpointها.
- `Vendor/Vendor.Web/src/SchemaUpdateNotice.tsx` (+ تست)، `App.tsx`، `lib/vendorApi.ts`، `App.test.tsx` (افزودن پاسخ وضعیت Schema به صف fetch چون پوسته اکنون یک درخواست جدید می‌زند).
- `tests/Vendor.Host.Tests/VendorSchemaUpdateTests.cs` — ۴۳ تست.
- `docs/DECISIONS.md` (D-129)، `docs/VENDOR_LOCAL_REMOTE_DEPLOYMENT_READINESS.md`.
- `Vendor/Vendor.Host/wwwroot/**` — خروجی build.

## بازبینی مستقل
- بازبین مستقل (`feature-dev:code-reviewer`، فقط‌خواندنی؛ بدون shell، تست‌ها و بخشی از فایل‌ها را نخوانده) ۲ یافتهٔ مهم و چند یافتهٔ جزئی داد. اصلاح‌شده: مسدودشدن ابزار راه‌اندازی Development زیر `/api/development` (یافتهٔ ۷؛ در کد تأیید شد)، نوشتن کش کهنه پس از اعمال (۳)، افشای شناسهٔ Migration به همهٔ مدیران (۶)، اجرای Auto پیش از `app.Run()` و خطر مهلت سرویس ویندوز/ترتیب Audit (۲ و ۵). پذیرفته‌شده و ثبت‌شده در D-129: ۱ (Identity در Confirm)، ۴ (پیش‌فرض Development در تست‌ها؛ اجرا نشده)، ۸.

## تصمیم‌های فنی
- ADR **D-129**. انحراف صریح از سند قبلی (Migration فقط روی DB توسعه‌ای) با تصمیم مالک؛ Migration دیتابیس مشتری مستثنا است.
- شکست Auto، Host را متوقف نمی‌کند (محافظ 503 + پیام فارسی) تا اپراتور خطای خام نبیند.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build Vendor.Host` و `Vendor.Host.Tests` (Release) | موفق | 0 خطا |
| `VendorSchemaUpdateTests` (۴۳ تست) | موفق: ۴۳/۴۳ | واحد/میان‌افزار با Stub؛ بدون SQL Server. تست «کش کهنه» با حذف موقت اصلاح، شکست خورد (mutation check) و پس از بازگرداندن موفق شد |
| کل `Vendor.Host.Tests` پس از تغییر (اجرای نهایی) | ۹۵۴ کل، ۷۹۴ موفق، ۱۴۵ رد‌شده، **۱۵ ناموفق** | همان ۱۵ تست ناموفقِ baseline (`diff` یکسان) |
| کل `Vendor.Host.Tests` روی baseline (بدون تغییر من) | ۹۱۱ کل، ۷۵۱ موفق، ۱۴۵ رد‌شده، **۱۵ ناموفق** | مجموعهٔ ناموفق‌ها با `diff` یکسان؛ همگی `InternalServerError` در این محیط (علت ریشه‌ای بررسی نشد) |
| `npm run typecheck` (Vendor.Web) | موفق | |
| `vitest run` (Vendor.Web) | موفق: ۲۸۶/۲۸۶ | شامل ۸ تست جدید |
| `npm run build` (Vendor.Web) | موفق | خروجی در wwwroot |
| `python3 scripts/check_static_assets.py` | موفق | |
| `git diff --check` | موفق | |

### اجرا نشد
- تست‌های SQL Server (۱۴۵ رد‌شده؛ نیازمند SQL Server) و `MigrateAsync` واقعی؛ Docker در محیط نبود.
- رفتار چندنمونه‌ای (قفل Migration EF Core) و اتصال `VendorMigrationDb`.
- `Template.sln`، E2E، `ClientApp`، CI و Semgrep.
- مرورگر واقعی/Visual Studio (UI فقط با Vitest دیده شد).

## امنیت، داده و سازگاری
- اعمال فقط با MFA + `vendor.administrators.manage` + Anti-forgery + تأیید صریح (Confirm).
- پاسخ‌ها و لاگ‌ها متن استثنا/Connection String ندارند (فقط کد پایدار و نوع استثنا).
- Migration `20261201064250` صرفاً افزودنی است (۳۱ ستون nullable، یک جدول، Indexها و CHECKهای NULL-پذیر)؛ این از خواندن کد است نه اجرا.

## ریسک‌ها و کارهای باقی‌مانده
- اثبات روی SQL Server واقعی (پیش از ادغام توصیه می‌شود در CI/Docker).
- Production با کاربر Runtime کم‌اختیار بدون `VendorMigrationDb` پیام `ddl_permission_denied` می‌دهد؛ اپراتور باید اتصال Migration را تنظیم کند.
- بازسازی bundle تغییرات قدیمی‌تر را هم وارد می‌کند؛ مالک باید حجم diff در `wwwroot` را بداند.
- ۱۵ تست ناموفقِ از قبل موجود در این محیط جداگانه بررسی شوند.

## شناسه‌های Git
- Branch: `feature/vendor-schema-update-guard`
- Commit: `5d4af7a` (آخرین commit کد/مستندات پیش از این به‌روزرسانی شناسه)
- Pull Request: #870
