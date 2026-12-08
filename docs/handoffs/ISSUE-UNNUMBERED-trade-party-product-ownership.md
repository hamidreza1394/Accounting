# UNNUMBERED — اعمال مالکیت `TenantId`/`CompanyId` در `Party` و `Product` (P0)

## هدف و معیارهای پذیرش
داده‌های پایهٔ Trade دو شناسهٔ مستقل `TenantId` و `CompanyId` داشته باشند، دسترسی فقط از Context سمت سرور تعیین شود، عضویت در یک Tenant به شرکت دیگر دسترسی ندهد، و تبدیل دادهٔ موجود بدون حدس و بدون حذف انجام شود. تصمیم‌های مالک (۲۰۲۶-۱۲-۰۸) در D-140 ثبت شده‌اند. گزارش تحلیل پیش از تصمیم: `ISSUE-UNNUMBERED-trade-party-product-ownership-stage1.md`.

## خلاصه تغییرات
- `TradeEntity`، `Party`، `Product`، `PartyRoleAssignment`، `PartyBankAccount` و `ProductIdentifier` هر دو شناسه را دارند.
- Storeها هر Query را با هر دو شناسه محدود می‌کنند. شرکت بدون Tenant هیچ Context در Trade نمی‌گیرد (`409 trade_context_required`).
- یکتایی در سطح Company: کد، نقش، IBAN، (بانک، شماره حساب)، GTIN و IRC.
- جدول‌های `PartyBankAccounts` و `ProductIdentifiers` ساخته می‌شوند (بدون API یا UI).

## فایل‌های مهم تغییرکرده
`Modules/Trade/**`، `Server/Infrastructure/Trade/TradeAuthorizationAdapter.cs`، تست‌های `tests/Template.Tests/**`، مستندات (`DECISIONS`، `DATABASE`، `DEPLOYMENT`، `TRADE_MODULE`، `TRADE_STATUS_MATRIX`، `AGENTS.md`).

## تصمیم‌های فنی
- Migration `20261208155008_SeparateTenantAndCompanyOwnership` افزایشی است؛ Migrationهای قبلی بازنویسی نشدند چون ممکن است روی دیتابیس Development اعمال شده باشند.
- ترتیب: پیش‌بررسی (۵۱۲۰۰ تا ۵۱۲۰۳)، تغییر نام `TenantId` قدیمی به `CompanyId`، backfill از `dbo.Companies.TenantId` و کنترل پس از آن (۵۱۲۰۴)، `NOT NULL` بدون مقدار پیش‌فرض، سپس کلیدها و Indexها.
- `Down` اگر جدول‌های تازه داده داشته باشند متوقف می‌شود (۵۱۲۰۵).
- خواندن Core از داخل این Migration استثنای یک‌بارهٔ D-090 است؛ وابستگی زمان اجرای تازه‌ای ساخته نشد.

## بررسی و آزمون
- اجراشده: `dotnet build Template.sln -c Release` (۰ خطا)؛ `dotnet test Template.sln -c Release` با SQL Server 2022 آزمایشی و `FARANOU_REQUIRE_SQLSERVER=1`: اجرا ۲۸۴۹، موفق ۲۸۳۹، ناموفق ۰، اجرانشده ۱۰ (۸ تست `WindowsCng*` و ۲ تست مجوز فایل `DatabaseSettingsStore`). `has-pending-model-changes`: بدون تغییر. این اعداد از اجرای کامل پس از اعمال یافته‌های بازبینی است.
- پوشش SQL Server: دیتابیس خالی، چند شرکت در یک Tenant، چند Tenant، حالت‌های توقف، حفظ تعداد و مالکیت ردیف‌ها.
- اجرانشده محلی: `npm` در `ClientApp`، `scripts/check_static_assets.py`، E2E، Windows.
- در یک اجرای فیلترشده ۴ تست `InstallationAdminAuditHttpTests` با «دیتابیس آزمایشی در حال استفاده» شکست خوردند و در اجرای کامل نهایی موفق شدند؛ علت ریشه‌ای بررسی نشد.

## امنیت، داده و سازگاری
هیچ دیتابیس مشتری یا Production وجود ندارد و تغییر داده نشد. روی دیتابیس مشتری: Backup معتبر، Restore آزموده‌شده، Query پیش‌بررسی و مجوز جداگانه لازم است.

## ریسک‌ها و کارهای باقی‌مانده
- دیتابیس Development دارای دادهٔ Trade برای شرکتِ بدون Tenant در ۵۱۲۰۲ متوقف می‌شود؛ رفع با `--backfill-tenants` (D-092). شرکت بدون Tenant به Trade دسترسی ندارد.
- دیتابیس زوج ناسازگار `(TenantId, CompanyId)` را در ردیف ریشه رد نمی‌کند (بدون FK به Core).
- ارجاع کالا و فروشنده در `ImportCase`/`Proforma` همچنان Snapshot بدون FK است.
- اختلاف پیشین و نامرتبط: `ProformaValidityChanges.Sequence` در دیتابیس `DEFAULT 0` دارد که در مدل نیست.

- ۵۱۲۰۳ برای دادهٔ نوشته‌شده با Fallback قدیمی با Backfill رفع نمی‌شود؛ راه بازیابی در `docs/DEPLOYMENT.md`.
- پیام UI برای شرکت بدون Tenant هنوز عمومی است (`trade_context_required`)؛ کد خطای جدا تغییر قرارداد API است و انجام نشد.

## بازبینی مستقل
`architect`، `security-reviewer` و `code-reviewer`: بدون مورد مسدودکننده. دو مورد مهم (بازیابی ۵۱۲۰۳ و پیش‌بررسی ناقص) در مستندات و تست رفع شد؛ نام پارامتر Entitlement به `companyId` اصلاح شد.

## شناسه‌های Git
شاخه `claude/trade-party-product-ownership-stage1`، PR #924.
