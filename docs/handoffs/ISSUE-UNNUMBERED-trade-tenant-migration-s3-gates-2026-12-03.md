# Handoff — آماده‌سازی مهاجرت Tenant/Company و گیت‌های شروع S3 در Trade (۲۰۲۶-۱۲-۰۳)

- **Issue:** UNNUMBERED (هیچ Issue اختصاصی برای این بازبینی باز نشده است؛ شمارهٔ جعلی ساخته نشد)
- **PR:** [#879](https://github.com/hamidreza1394/Accounting/pull/879) — `docs/trade-tenant-migration-s3-gates`
- **مبنا:** `main@8fa9cec`
- **نوع کار:** فقط مستندات. صفر تغییر در کد، Schema، Migration، Backfill، API و UI.

---

## ۱. وضعیت PR #878 (اصلاح تست ناپایدار)

| مورد | نتیجه |
|---|---|
| وضعیت | **Merged** (Squash) — `merged: true`، merge commit `8fa9cec` |
| Required Checks (Ruleset 27182756) | `secret-scan` ✅، `client` ✅، `build-and-test` ✅، `publish-scripts` ✅ |
| Review موردنیاز | `required_approving_review_count: 0`؛ فایل تغییرکرده (`tests/Template.Tests/...`) در `CODEOWNERS` نیست ⇒ Code-Owner Review لازم نبود |
| بررسی‌های غیرالزامی | CodeQL ✅، Semgrep ✅، e2e ✅، publish ✅؛ `publish-windows` در زمان Merge هنوز `in_progress` بود و Required نیست |
| Diff | ۱ فایل، `+23/−0`، فقط تست؛ بدون تغییر production و بدون تضعیف assertion |

توجه: این Merge **تکمیل Trade نیست**. فقط ناپایداری `SafeExceptionRealApplicationTests` را برطرف می‌کند.

---

## ۲. محیط اجرا (بدون ادعای اجرا)

| مورد | واقعیت |
|---|---|
| Docker / Podman | نصب نیست؛ `/var/run/docker.sock` وجود ندارد |
| SQL Server | در دسترس نیست |
| `FARANOU_TEST_SQLSERVER` | تنظیم نشده ⇒ تست‌های SQL Server پروژه Skip می‌شوند |
| نتیجه | **هیچ تست SQL Server، Migration یا Backfill در این گذر اجرا نشد.** ادعای «Tested» فقط به وجود تست‌ها در مخزن و اجرای قبلی آن‌ها در CI/handoffها اشاره دارد |

دستورالعمل آماده‌سازی: `docs/TRADE_TENANT_COMPANY_MIGRATION_PLAN.md` §۶.1 (اسکریپت `scripts/dev/test-sqlserver.sh`، نام دیتابیس `FaranouTests*`، `FARANOU_REQUIRE_SQLSERVER=1`، ممنوعیت نوشتن Secret).

---

## ۳. D-120 — برای اجرا چه لازم است

`D-120` = `Accepted` برای **جهت معماری**، `NotImplemented` برای **پیاده‌سازی**؛ خود ADR می‌گوید «هیچ Migration، Schema، Backfill یا تغییر کد مجاز یا انجام‌شده نیست» و «اجرای هر Migration مجوز جدا و شواهد SQL Server آزمایشی می‌خواهد».

پیش‌نیازهای اجرایی (همه باز):

1. **مجوز اجرایی جدا** از مالک (D-120 بند ۶، D-091 «مهاجرت، Downtime و Rollback»).
2. **انتخاب D-095** (نام قیدها) — بدون آن متن Migration قابل نوشتن نیست.
3. **تصمیم منبع نگاشت Company→Tenant** (خواندن `Companies.TenantId` در زمان مهاجرت یا Manifest مستقل) — D-121 این را صریحاً باز گذاشته.
4. **انتخاب ترتیب** اتمیک یا Expand/Contract (D-121 بند ۵ در برابر D-091).
5. **SQL Server آزمایشی + Backup تأییدشده (G5)** برای اثبات `Up`/`Down` و Backfill.
6. **جایگزینی `LegacyTenantIdEntityContractTests`** در همان PR (حذف بدون جایگزین ممنوع).

آنچه تغییر کرده است: بندهای ۱ تا ۳ D-121 در **Core** پیاده شده‌اند (`Tenants`، `Companies.TenantId` Nullable + FK، Rename Core، فرمان `--backfill-tenants`؛ #869/#871). جدول‌های Trade در پوشش Backfill موجود **نیستند**.

---

## ۴. D-095 — وضعیت

- **وضعیت ADR:** `Proposed`؛ `NotImplemented`. هیچ تغییری در آن ثبت نشد.
- **مسأله:** پس از Rename ستون `TenantId`→`CompanyId`، نام قیدهای `UX_*_Tenant_*`، `AK_*_TenantId_Id` و `FK_*_TenantId_*` بی‌معنا می‌شوند؛ افزودن قیدهای Tenant واقعی روی همان جدول می‌تواند به تعارض نام (خطای 1913) برسد (تجربهٔ PR-D #675).
- **محدودیت فنی:** EF Core عملیات «Rename Constraint» ندارد؛ Guard موجود فقط `RenameColumn`/`RenameIndex` را می‌پذیرد؛ گزینهٔ «ب» نیازمند `sp_rename` دستی، ورودی `HAND_WRITTEN_SQL`، گسترش Guard و آزمون SQL Server است.
- **پیشنهاد سند (غیرقطعی):** قاعدهٔ یکسان برای **قیدهای جدید** (`FK_<Table>_<Ref>_<Cols>`، `UX_<Table>_<Cols>`، `CK_<Table>_<Rule>`) + عدم تغییر انبوه نام‌های موجود + نام‌های صریح و متفاوت برای قیدهای Tenant واقعی. ثبت آن در `docs/DATABASE.md` نیازمند تأیید مالک است.

---

## ۵. G4 و G5 — مانع دقیق

| گیت | مانع | حداقل اقدام | نیاز به مالک |
|---|---|---|---|
| G0 | طرح S3-0h تأیید نشده | تأیید/رد صریح طرح | بله |
| G4 | OD-4 (عملیات مجاز در `Restricted`)، OD-5 (سیاست ساعت)، OD-10 (نصب‌های قدیمی)، D-091 برای Trade، D-095 | تصمیم هر مورد یا تعیین حداقل زیرمجموعه | بله |
| G5 | نبود Runbook بازیابی، تمرین Restore و Manifest بایگانی‌شده برای نصب هدف | Backup + Runbook + تمرین + مجوز عملیاتی | بله |
| G6 | SP-1..SP-9 | فقط Tenant دوم در Shared را متوقف می‌کند | بله |

**تفکیک مهم:** G5 مانع **نوشتن کد/ساخت جدول جدید** نیست؛ مانع **اجرای Migration/Backfill روی نصب هدف** است.

---

## ۶. حداقل تصمیمات لازم برای شروع S3

1. تأیید طرح S3-0h (G0).
2. انتخاب گزینهٔ D-095.
3. تصمیم OD-4 برای قرارداد خواندن/نوشتن در حالت `Restricted`.
4. تصمیم منبع نگاشت Company→Tenant برای جدول‌های جدید Trade.
5. (کار Agent، مجاز و بدون گیت) اجرای آزمون دو-Company/دو-Tenant روی SQL Server واقعی.

مواردی که **نمی‌بندند** شروع S3-1/S3-2: G5، G6، OD-5، OD-10، OD-001..OD-004، OD-010.

---

## ۷. یافته‌های جدید این بازبینی

1. **دو Context موازی:** `TradeAccessContext` (با `TenantId = Company.Id`) در همهٔ مسیرهای عملیاتی؛ `TradeCompanyAccessContext` (Tenant واقعی) بدون مصرف عملیاتی. ادعای «Trade اکنون دو شناسه دارد» نادرست است.
2. **Entitlement واقعی شد:** `CompanyModuleTradeEntitlement` (#874) جای `DenyAllTradeModuleEntitlement`؛ ردیف ماتریس قبلی کهنه بود.
3. **Core Tenant پیاده شده:** جملهٔ «Tenant در Core وجود ندارد» در D-121 عکس لحظه‌ای ۲۰۲۶-۱۱-۲۳ است، نه وضعیت امروز.
4. **جداسازی Tenant روی SQL Server اثبات نشده:** `TradeMultiCompanyTenantIsolationTests` فقط InMemory است.

---

## ۸. تحویل اسناد — چگونه و با چه شاهدی

`git push` در این محیط اعتبارنامه ندارد؛ بنابراین ثبت تحویل از مسیر API یکپارچه‌سازی GitHub انجام شد، بدون بازنویسی کامل فایل:

- `docs/WORK_LOG.md`: ورودی این وظیفه فقط **به انتهای فایل افزوده شد** (۹ خط، commit `3dc1148`)؛ پیشوند فایل پیش از افزودن بایت‌به‌بایت با نسخهٔ قبلی یکسان ماند (`cmp` روی `head -c` اندازهٔ فایل قبلی).
- `docs/INDEX.md`: سه ردیف این PR بعد از ردیف `TRADE_S3_EXECUTION_DESIGN.md` افزوده شد (همان commit).
- ابزار موقت اعمال این افزودن (`.github/workflows/docs-delivery-records.yml` و دو قطعهٔ متنی اولیه زیر `docs/handoffs/attachments/`) در commit `ce20cb8` حذف شد. فایل جداگانهٔ `worklog-entry-pr879-2026-12-03.md` که بعداً در commit `77a9c5f` اضافه شده بود، در اصلاح نهایی این PR حذف شد؛ بنابراین نسخهٔ نهایی diff فاقد Workflow و پیوست موقت است.
- یافتهٔ Greptile دربارهٔ P4 و سناریوی ۱۲ معتبر بود و در commit `dde2e58` اصلاح شد (متن کوئری‌ها در `TRADE_TENANT_COMPANY_MIGRATION_PLAN.md` §۴.۳).

---

## ۹. پیوست — ردیف‌های INDEX و متن ورودی WORK_LOG (پیش‌نویس)

### ۹.۱ ردیف‌های `docs/INDEX.md` (بعد از ردیف `TRADE_S3_EXECUTION_DESIGN.md`)

```markdown
| [TRADE_TENANT_COMPANY_MIGRATION_PLAN.md](TRADE_TENANT_COMPANY_MIGRATION_PLAN.md) | طرح `Proposed` مهاجرت Tenant/Company در Trade روی `main@8fa9cec`: حقایق Core (Tenants، `Companies.TenantId`، فرمان Backfill)، مراحل P0–P4، طرح تست SQL Server (۱۳ سناریو)، وضعیت محیط و پرسش‌های باز مالک؛ بدون مجوز Schema/Migration/Backfill (2026-12-03) |
| [TRADE_S3_START_GATES.md](TRADE_S3_START_GATES.md) | ماتریس G0/G4/G5/G6، تحلیل هر مورد G4، حداقل زیرمجموعهٔ لازم برای شروع S3-1/S3-2، مانع هر قابلیت و تصمیم‌های نیازمند مالک؛ فقط تحلیل (2026-12-03) |
| [TRADE_STATUS_MATRIX_2026-12-03.md](TRADE_STATUS_MATRIX_2026-12-03.md) | اصلاح تاریخ‌دار خانه‌های کهنهٔ ماتریس وضعیت Trade روی `main@8fa9cec` (Entitlement، Core Tenant، Backfill، دو-Context)؛ فایل اصلی دست‌نخورده (2026-12-03) |
```

### ۹.۲ ورودی `docs/WORK_LOG.md`

پیش‌نویس اولیه؛ متن نهاییِ افزوده‌شده در انتهای `docs/WORK_LOG.md` است (commit `3dc1148`).

```markdown
## 2026-12-03 — آماده‌سازی مهاجرت Tenant/Company در Trade و ماتریس گیت‌های S3 (فقط مستندات)
- **دامنه:** `main@8fa9cec`؛ بدون تغییر در `Modules/Trade/**`، `Server/**`، `ClientApp/**`، Schema، Migration، Backfill یا API. هیچ ADR/OD جدیدی ثبت و هیچ `Proposed` به `Accepted` ارتقا نیافت.
- **انجام‌شده:** سه سند `TRADE_TENANT_COMPANY_MIGRATION_PLAN.md`، `TRADE_S3_START_GATES.md` و `TRADE_STATUS_MATRIX_2026-12-03.md`؛ ثبت یافتهٔ دو-Context و اصلاح ردیف‌های کهنه (Entitlement واقعی #874، Core Tenant #869، فرمان `--backfill-tenants`).
- **PR مرتبط:** #878 (اصلاح تست ناپایدار) با تأیید مالک پس از سبزی چهار Check لازم Squash Merge شد (`8fa9cec`)؛ تکمیل Trade نیست.
- **محدودیت:** Docker/SQL Server و `FARANOU_TEST_SQLSERVER` در این محیط نیست؛ هیچ تست SQL Server یا Migration اجرا نشد.
- **Branch/PR:** `docs/trade-tenant-migration-s3-gates` / PR #879 (بدون Merge).
```


## ۱۰. پیگیری بازبینی نهایی — ۲۰۲۶-۱۲-۰۴

- گیت G5 اکنون تهیه و بایگانی Manifest مختص هر نصب هدف را در کنار Backup، Runbook، تمرین Restore و مجوز عملیاتی لازم می‌داند؛ این موارد فقط پیش از اجرای Migration/Backfill روی همان نصب الزامی‌اند.
- OD-10 از inventory داده‌های Legacy جدا شد؛ انتخاب Off/Observe/Enforce به‌تنهایی وجود یا نبود دادهٔ قدیمی را ثابت نمی‌کند.
- گیت‌های S3-1/S3-2 صریحاً OD-4 و آزمون M-4 را منعکس می‌کنند.
- ماتریس تست‌ها اصلاح شد: وجود کلاس تست به‌معنای اجرای موفق SQL Server نیست؛ شاخهٔ SQL Server در `TradeLicensedRuntimeHttpTests` شرطی است و `TradeProformaReferenceHttpTests` روی InMemory اجرا می‌شود و جدول Trade را نمی‌خواند.
- در طرح مهاجرت، شناسه‌ها و نگاشت مالکیت مشتری واقعی در فایل/گزارش ذخیره نمی‌شوند؛ مقایسهٔ دقیق در حافظه یا جدول موقت محدوددسترسی انجام و فقط شمارش مغایرت‌ها گزارش می‌شود. آزمون جابه‌جایی مالکیت باید با دادهٔ مصنوعی انجام شود.
- P4 برای هر سه جدول `Parties`، `Products` و `PartyRoleAssignments`، علاوه بر اختلاف Tenant، `Companies.TenantId IS NULL` را نیز مغایرت می‌شمارد. توضیح کنترل root pair نیز تصریح می‌کند که FK مرکب پیشنهادی آن را enforce نمی‌کند.
- **اعتبارسنجی:** فقط تغییر مستندات؛ هیچ تست SQL Server یا Migration اجرا نشد. آخرین CI باید پس از آخرین commit تأیید شود.


## ۱۱. به‌روزرسانی مبنای مخزن پس از PR #883 — ۲۰۲۶-۱۲-۰۴

- شاخهٔ `main` از مبنای تاریخی `8fa9cec` به `be4c0b4` (پس از ادغام PR #883) جلو رفته است؛ سه سند اصلی و ردیف INDEX با این مبنا بازبینی شدند.
- **M-4 اکنون انجام‌شده است:** `TradeTenantCompanyIsolationSqlServerTests` در PR #883 روی SQL Server 2022 در CI با `FARANOU_REQUIRE_SQLSERVER=1` اجرا شده است. این شاهد، زوج Tenant/Company و مرز حل مالکیت/مجوز را بررسی می‌کند؛ اثبات Migration یا ایزولاسیون داده در جداول Trade نیست.
- بنابراین M-4 دیگر مانع شروع S3-1/S3-2 نیست؛ پس از ایجاد Schema دوشناسه‌ای Trade، تست‌های Migration/Store/HTTP داده‌محور اختصاصی همچنان الزامی‌اند.
- محیط محلی این گذر SQL Server ندارد؛ هیچ Migration یا تست Migration واقعی Trade اجرا نشده است.
