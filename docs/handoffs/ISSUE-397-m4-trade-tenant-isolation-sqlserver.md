# تحویل وظیفه — ISSUE-397-m4-trade-tenant-isolation-sqlserver

- **Issue:** #397 (ماژول بازرگانی خارجی؛ مورد M-4 از `docs/TRADE_S3_START_GATES.md`)
- **Agent/مسئول:** ZCode agent (GLM / z.ai) به‌نیابت از مأموریت مالک
- **تاریخ:** 2026-12-03
- **وضعیت:** انجام‌شده در محدودهٔ مجاز — «آزمون» اجرای SQL Server فقط با CI (این محیط SQL Server ندارد)
- **مبنای مخزن:** `main@e5b073cb` (PR #880)

## هدف و معیارهای پذیرش

مورد **M-4** (`TRADE_S3_START_GATES.md` §۳): «اجرای آزمون دو-Company/دو-Tenant روی SQL Server واقعی (بدون Schema جدید)» — مرحلهٔ ۳ جدول خروجی `TRADE_S3_READINESS.md` §۵ و سناریوهای ردیف‌های ۲، ۳، ۹، ۱۰ و ۱۱ ماتریس §۵.۲ طرح مهاجرت، در **لایهٔ حل مالکیت و مجوز**.

- [x] تست روی SQL Server واقعی نوشته شود؛ بدون هرگونه تغییر Schema/Entity/Migration در Trade و Core.
- [x] حل دو شناسهٔ مستقل Tenant/Company برای دو Company هم‌Tenant روی مدل واقعی Core (Tenants + `Companies.TenantId`) اثبات شود.
- [x] رد fail-closed جعل هم‌Tenant (کلید مجوز = CompanyId) و جعل بین‌Tenant (کاربر tenant-scoped، D-118) اثبات شود.
- [x] رفتار Fallback مستند D-092 برای Company فاقد نگاشت (TenantId = CompanyId) و عدم اشتراک مرز ایزولاسیون بین دو Company بی‌نگاشت اثبات شود.
- [x] هیچ تصمیم `Proposed` به `Accepted` ارتقا نیابد و هیچ ادعایی فراتر از اجرای واقعی ثبت نشود.

## خلاصه تغییرات

- کلاس تست جدید `TradeTenantCompanyIsolationSqlServerTests` با **دو آزمون**:
  1. `BackfilledSiblingCompanies_ResolveDistinctDualIdentifiers_AndRejectSameTenantAndCrossTenantForgery` — Tenant A با دو Company هم‌Tenant، Tenant B با یک Company؛ کاربران tenant-scoped (D-118). اثبات روی پایگاه دادهٔ واقعی با Migrations کامل Core: `ResolveCurrentCompanyContextAsync` زوج‌های مستقل (TenantA, A1)/(TenantA, A2)/(TenantB, B1) را می‌سازد؛ `HasCompanyPermissionAsync` با کلید CompanyId اجازهٔ A1 را به Context هم‌Tenant-but-دیگر و به Context درخواست دیگر نمی‌دهد؛ و Cookie Context کاربر Tenant-A متصل به Company تِنانت-B در `WorkContextService` به `null` می‌رسد (پایان‌یافته، نه داده).
  2. `PreBackfillTenantlessCompanies_FallBackToLegacyTenantIdentity_AndStayFailClosedAcrossCompanies` — پنجرهٔ گذار D-092: دو Company با `TenantId = NULL` و کاربر بدون Tenant؛ Fallback مستند `TenantId = CompanyId` در `OwnershipScope.FromVerifiedCompany` و بقاِ مرز ایزولاسیون بین دو Company بی‌نگاشت (`TenantId` دو Context برابر Company خودشان است)؛ Context درخواست دیگر even با عضویت فعال، fail-closed رد می‌شود.
- ساختار تست‌ها از الگوی موجود `CoreTenantMigrationSqlServerTests` (ساخت/حذف پایگاه دادهٔ `FaranouTests_*` فقط روی هدف آزمون تأییدشده) و `TradeMultiCompanyTenantIsolationTests` (ساخت Adapter با `WorkContextCookie` واقعی) گرفته شده است؛ هیچ الگوی جدیدی معرفی نشد.
- قاعدهٔ Skip طبق قرارداد مخزن: بدون `FARANOU_TEST_SQLSERVER` با پیام صریح Skip؛ با `FARANOU_REQUIRE_SQLSERVER=1` و نبود SQL Server، شکست (CI همین شرط را دارد).

## فایل‌های مهم تغییرکرده

- `tests/Template.Tests/Integration/TradeTenantCompanyIsolationSqlServerTests.cs` — جدید؛ دو آزمون M-4 روی SQL Server واقعی.
- `docs/WORK_LOG.md` — ثبت این تحویل (افزودن در انتهای فایل).
- `docs/TRADE_TENANT_COMPANY_AUDIT.md` — به‌روزرسانی ردیف پوشش تست دو-Tenant در §۸ (شاهد جدید، بدون بازنویسی سابقه).
- `docs/TRADE_MODULE.md` — افزودن شاهد جدید به بند ۶ (محدودهٔ ادعای امنیتی).

## تصمیم‌های فنی

- تصمیم معماری جدیدی گرفته نشد؛ گیت‌ها باز ماندند (G0/G4/G5/G6) و هیچ ADR/OD تغییر نکرد.
- انتخاب «لایهٔ حل مالکیت و مجوز» به‌جای «Storeهای Trade» برای M-4: Storeهای Party/Product همچنان معنای legacy تک‌شناسه دارند و ایزولاسیون آن‌ها همچنان Company-scoped است تا مهاجرت D-120.
- ادعای تاریخی `ResolveCurrentContextAsync` (قرارداد legacy: فیلد `TenantId` = Company.Id) عمداً در این تست قفل نشد تا سطح تستِ مهاجرت آینده (D-120/Q-6) بزرگ‌تر نشود؛ قفل آن در `LegacyTenantIdEntityContractTests` باقی است.

## بررسی و آزمون

| فرمان/آزمون | نتیجهٔ واقعی | توضیح |
|---|---|---|
| `dotnet build Template.sln --no-restore --configuration Release` | موفق | 0 Error (SDK 10.0.404) |
| `dotnet test Template.sln --no-build --configuration Release` | ۲۳۳۶ کل، ۰ ناموفق، ۲۱۸۶ موفق، ۱۵۰ Skip | دو آزمون جدید صریحاً Skip شدند؛ SQL Server در این محیط تنظیم نشده بود |
| اعتبارسنجی منطق با Provider حافظه‌ای (موقت و بازگشت‌پذیر) | ۲/۲ موفق | تغییر موقت محلی پس از بررسی بازگردانده شد |
| اجرای دو آزمون روی SQL Server 2022 واقعی | **اجرا نشد** | Docker و SQL Server در این محیط موجود نبود؛ باید در CI با `FARANOU_TEST_SQLSERVER` و `FARANOU_REQUIRE_SQLSERVER=1` اجرا شود |

## یافتهٔ CI و رفع آن (به‌روزرسانی ۲۰۲۶-۱۲-۰۳)

اجرای CI روی کامیت `116e756` (run `47125671069`، job `build-and-test`) **هر دو آزمون را روی SQL Server 2022 واقعی اجرا کرد و هر دو شکست خوردند**؛ نتیجهٔ واقعی: ۲۳۳۶ کل، ۲ ناموفق، ۲۳۲۶ موفق، ۸ Skip. خطای هر دو یکسان بود:

> `SqlException: Cannot insert duplicate key row in object 'dbo.PermissionDefinitions' with unique index 'IX_PermissionDefinitions_Code'. The duplicate key value is (trade.form.party.view).`

**علت ریشه‌ای:** مهاجرت `20261031140000_SeedTradePermissionCatalog` کد `trade.form.party.view` را با Id ثابت (`f47a2026-…0001`) در `PermissionDefinitions` می‌کارد و پس از `MigrateAsync` روی پایگاه تازه این ردیف از قبل موجود است؛ آزمون‌ها همان Code را دوباره درج می‌کردند و در SQL Server به شاخص یکتای `IX_PermissionDefinitions_Code` برخورد می‌کردند. این خطا فقط در SQL Server آشکار می‌شود: بدون SQL Server دو آزمون Skip می‌شوند و اعتبارسنجی موقت با Provider حافظه‌ای نه Migration اجرا می‌کند نه شاخص یکتا را اعمال می‌کند.

**رفع (فقط تغییر در همین فایل تست؛ بدون هیچ تغییر تولیدی):** هر دو آزمون اکنون تعریفِ `trade.form.party.view` را از دادهٔ کاتالوگِ مهاجرت‌شده **بازیابی** می‌کنند (`PermissionDefinitions.SingleAsync(Code == …)`) و تنها کدی را درج می‌کنند که در کاتالوگ نیست (`trade.form.import-order.view`). معنای آزمون‌ها (نقش‌ها، مجوزها، رفتار fail-closed و Fallback D-092) بدون تغییر مانده است.

**اعتبارسنجی رفع در این محیط (بدون SQL Server):** `dotnet build Template.sln --no-restore -c Release` با ۰ خطا و `dotnet test Template.sln --no-build -c Release` با **۲۳۳۶ کل، ۰ ناموفق، ۲۱۸۴ موفق، ۱۵۲ Skip** (SDK 10.0.404؛ دو آزمون M-4 مطابق قرارداد بدون SQL Server صریحاً Skip شدند؛ تفاوت جزئی شمارش Skip نسبت به اجرای قبلی، وابسته به محیط است). اثبات نهایی اجرای SQL Server فقط CI این PR است.

## امنیت، داده و سازگاری

- بدون تغییر قرارداد API، مجوز، Entitlement یا Migration؛ فقط تست.
- پایگاه‌های آزمون `FaranouTests_TradeTenantIso_*` فقط روی هدف آزمون تأییدشده ساخته/حذف می‌شوند (`TenantMigrationSqlServerValidationTests.Target.Validate`).
- بدون Secret، بدون Log حساس، بدون دادهٔ واقعی.

## ریسک‌ها و کارهای باقی‌مانده

- تا اجرای CI، درستی ترجمهٔ SQL و Migrations این دو آزمون اثبات‌نشده است.
- موارد G0، G4 (OD-4/OD-5/OD-10، D-095)، G5 و G6 و پاسخ‌های Q-1..Q-7 طرح مهاجرت همچنان باز‌اند؛ کارهای وابسته به آن‌ها مسدود است.
- در PR مهاجرت Trade (طبق D-120 و D-121 گام ۴)، این کلاس باید در کنار جایگزینی `LegacyTenantIdEntityContractTests` بازبینی و در صورت تغییر قرارداد به‌روز شود.

## شناسه‌های Git

- Branch: `test/trade-tenant-company-isolation-sqlserver`
- Commitها: `116e756` (آزمون اولیه) و کامیت رفع خطای CI پس از ثبت PR.
- Pull Request: #883 — پیوند در WORK_LOG و گزارش نهایی مأموریت
