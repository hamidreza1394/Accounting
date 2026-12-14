# تحویل وظیفه — ISSUE-UNNUMBERED-company-module-activations-schema

- **Issue:** `UNNUMBERED` (گام ۲ نقشهٔ راه معماری و امنیت پس از PR #869 / PR #871)
- **Agent/مسئول:** Arena Agent Mode
- **تاریخ:** 2026-12-02
- **وضعیت:** انجام‌شده (در انتظار تأیید نهایی CI روی آخرین commit PR #872)

## هدف و معیارهای پذیرش
- [x] افزودن موجودیت دامنهٔ `CompanyModuleActivation` و قواعد خالص fail-closed (`CompanyModuleSubsystems`، `CompanyModuleActivationSources`، `CompanyModuleActivationRules`) هم‌تراز با کدهای دقیق `LicenseSubsystemCodes` (`finance`, `sales`, `inventory`, `treasury`, `TRADE_IMPORT`) بدون وابستگی `Domain` به `Licensing.Contracts` یا `Server`.
- [x] نگاشت EF Core در `CompanyModuleActivationConfiguration` و `DatabaseContext` شامل `HasKey(Id)`، ایندکس یکتای `(CompanyId, SubsystemCode)`، ایندکس `(CompanyId, IsEnabled)`، ایندکس `(TenantId)`، `RowVersion`، کلیدهای خارجی `DeleteBehavior.Restrict` به `Companies` و `Tenants`، همگام‌سازی خودکار `TenantId` در `SyncAddedCompanyOwnedTenantIds` و نگهبان `EnsureCompanyModuleActivationsAreValid` (شامل بررسی تطابق `TenantId` با `Company.TenantId` در هر دو مسیر `Added` و `Modified`).
- [x] افزودن مهاجرت افزایشی و کاملاً بازگشت‌پذیر `20261202040000_AddCompanyModuleActivations` همراه قیدهای `CHECK` سطح SQL Server با `COLLATE Latin1_General_BIN2` و جلوگیری از فاصلهٔ انتهایی (`DATALENGTH = DATALENGTH(RTRIM(...))`).
- [x] اتصال جدول `CompanyModuleActivations` به بررسی `child_row_tenant_mismatch` و Backfill کنترل‌شده در `TenantManifestBackfillService` (D-092).
- [x] پوشش تست واحد مدل/نگهبان‌ها و تست یکپارچگی زندهٔ SQL Server برای چرخهٔ `Up`/`Down`/`Up`، قیدهای `CHECK` و ایندکس یکتا، `DeleteBehavior.Restrict` مستقل روی `Companies` و `Tenants`، خوش‌بینی `RowVersion` و Backfill؛ بدون تغییر در `DenyAllTradeModuleEntitlement`.

## خلاصه تغییرات
- ایجاد مدل دامنهٔ `CompanyModuleActivation` و مجموعهٔ ناوبری `Company.ModuleActivations` برای جداسازی صریح لایهٔ «فعال‌سازی زیرسیستم در سطح هر شرکت» از «سقف لایسنس مشتری» و «مجوز نقش کاربر».
- افزودن پیکربندی EF Core و نگهبان‌های زمان ذخیره در `DatabaseContext` که تغییر ستون‌های هویتی (`CompanyId`, `SubsystemCode`, `CreatedAtUtc`)، تغییر مجدد `TenantId` پرشده و ثبت/به‌روزرسانی هرگونه `TenantId` ناهمسان با شرکت مالک (حتی هنگام پر کردن مقدار قبلی `null`) را رد می‌کنند.
- تولید و راستی‌آزمایی مهاجرت Core شمارهٔ ۲۵ (`20261202040000_AddCompanyModuleActivations`) و به‌روزرسانی `DatabaseContextModelSnapshot.cs` و `scripts/generate_migrations.py`.
- تکمیل `TenantManifestBackfillService` برای شناسایی تعارض و پر کردن `TenantId` ردیف‌های قدیمی `CompanyModuleActivations`.
- به‌روزرسانی تست‌های قراردادی مدل (`DatabaseModelTests`, `LegacyTenantIdEntityContractTests`) و افزودن `CompanyModuleActivationModelTests` و `CompanyModuleActivationsSqlServerTests`.

## فایل‌های مهم تغییرکرده
- `Domain/CompanyModuleActivation.cs` — موجودیت دامنه، ثابت‌های زیرسیستم/منشأ و قواعد اعتبارسنجی خالص.
- `Domain/Company.cs` — افزودن ناوبری `ModuleActivations`.
- `Infrastructure/Persistence/Configurations/CompanyModuleActivationConfiguration.cs` — پیکربندی جدول، ستون‌های ASCII، ایندکس‌ها، `RowVersion` و کلیدهای خارجی `Restrict`.
- `Infrastructure/Persistence/DatabaseContext.cs` — افزودن `DbSet<CompanyModuleActivation>`، همگام‌سازی خودکار `TenantId` و اعتبارسنجی مالکیت شرکت در `Added`/`Modified`.
- `Infrastructure/Persistence/Migrations/20261202040000_AddCompanyModuleActivations.cs` و `.Designer.cs` و `DatabaseContextModelSnapshot.cs` — مهاجرت بازگشت‌پذیر جدول `CompanyModuleActivations` و قیدهای `CHECK`.
- `scripts/generate_migrations.py` — ثبت فراداده و SQL بازبینی‌شدهٔ مهاجرت `20261202040000`.
- `Server/Infrastructure/Tenancy/TenantManifestBackfillService.cs` — بررسی عدم تطابق و Backfill ستون `TenantId` برای `CompanyModuleActivations`.
- `tests/Template.Tests/DatabaseModelTests.cs` و `tests/Template.Tests/LegacyTenantIdEntityContractTests.cs` — به‌روزرسانی فهرست قطعی جداول، توکن‌های هم‌زمانی و ستون‌های `TenantId`/`CompanyId`.
- `tests/Template.Tests/CompanyModuleActivationModelTests.cs` — تست‌های واحد هم‌ترازی کدهای زیرسیستم، قواعد دامنه، نگهبان‌های `SaveChanges` و Backfill.
- `tests/Template.Tests/Integration/CoreTenantMigrationSqlServerTests.cs` و `tests/Template.Tests/Integration/CompanyModuleActivationsSqlServerTests.cs` — تست‌های زندهٔ SQL Server برای مهاجرت، قیدها (شامل فاصلهٔ انتهایی)، کلید خارجی ایزولهٔ `Tenants`، هم‌زمانی `RowVersion` و بازگشت‌پذیری `Down`/`Up`.

## تصمیم‌های فنی
- تصمیم معماری (ADR) جدیدی ثبت نشد؛ پیاده‌سازی در چارچوب تصمیم‌های مصوب D-075، D-087، D-092، D-121 و D-129 (مرز جداگانهٔ دیتابیس مشتری با `--migrate` صریح) انجام شد.
- **راهنمای بازگشت مهاجرت (Rollback Notes):** مهاجرت `20261202040000_AddCompanyModuleActivations` صرفاً افزایشی است و هیچ جدول یا ستون موجودی را تغییر نمی‌دهد. متد `Down` جدول `CompanyModuleActivations` (به‌همراه ایندکس‌ها، کلیدهای خارجی و قیدهای `CHECK` وابسته) را به‌طور کامل حذف می‌کند و دیتابیس را به وضعیت دقیق `20261202030000_AddCoreTenantOwnership` برمی‌گرداند. پیش از اجرای بازگشت در محیطی که دادهٔ فعال‌سازی ثبت شده است باید از جدول `CompanyModuleActivations` نسخهٔ پشتیبان تهیه شود، زیرا حذف جدول داده‌های ثبت‌شده در آن را پاک می‌کند.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `/tmp/mig-venv/bin/python scripts/generate_migrations.py --repo-root . --check` | موفق | `0` — تطابق کامل مدل EF، Snapshot و مهاجرت تولیدشده |
| `/tmp/mig-venv/bin/python scripts/verify_migration_model.py --repo-root .` | موفق | `0` — بررسی کامل ۲۵ مهاجرت در هر دو مسیر `Up` و `Down` |
| `/tmp/mig-venv/bin/pytest scripts/tests/ -q` | موفق | `0` — `104 passed, 23 subtests passed` |
| `python3 scripts/check_static_assets.py` | موفق | `0` — بدون دارایی خارجی یا نقض آفلاین |
| `dotnet build` / `dotnet test` (محلی) | اجرا نشده در Sandbox | ابزار `dotnet` در این محیط نصب نیست؛ کامپایل، تست‌های واحد، تست‌های زندهٔ SQL Server و E2E در GitHub Actions CI روی PR #872 اجرا می‌شوند (در اجرای نخست CI روی `1edfae0`، ۲٬۱۹۹ تست شامل تست‌های جدید SQL Server سبز شدند و تنها تست فهرست قراردادی `LegacyTenantIdEntityContractTests` نیاز به به‌روزرسانی داشت که در commit اصلاحی برطرف شد). |

## امنیت، داده و سازگاری
- هیچ تغییری در `DenyAllTradeModuleEntitlement` یا مرز خالص `Licensing.Contracts` ایجاد نشد.
- قیدهای `CHECK` سطح SQL Server با `Latin1_General_BIN2` و کنترل طول بایت بدون فاصلهٔ انتهایی (`DATALENGTH = DATALENGTH(RTRIM(...))`) از درج مقادیر غیرمتعارف یا دارای فاصلهٔ انتهایی حتی از مسیر SQL خام جلوگیری می‌کنند.
- نگهبان `DatabaseContext` تضمین می‌کند ردیف‌های `CompanyModuleActivation` نتوانند در زمان ایجاد یا هنگام پر شدن `TenantId` از حالت `null` به مستأجر دیگری غیر از `Company.TenantId` منتسب شوند.

## ریسک‌ها و کارهای باقی‌مانده
- سرویس دامنه/کاربردی `CompanyModuleActivationService` و Endpointهای مدیریتی/Provisioning مقید به سقف لایسنس و ثبت `SecurityAuditEvent` در PR ۳ پیاده‌سازی می‌شوند.
- اعمال سه‌لایه در API و `/api/v1/me/permissions` در PR ۴، اتصال رابط کاربری React در PR ۵، مجموعه تست ایزولاسیون ۱۰ سناریویی در PR ۶ و مستند کامل `docs/TENANT_BACKFILL_RUNBOOK.md` در PR ۷ طبق نقشهٔ راه انجام خواهند شد.

## شناسه‌های Git
- Branch: `arena/26739c41-accounting`
- Pull Request: `#872`
