# ماتریس وضعیت واقعی Trade و ثبت تناقض‌ها (TRADE_STATUS_MATRIX)

- **تاریخ:** 2026-11-29
- **مبنای مخزن:** `main@9809baf1544628fae94c0a12a4798bb058dff3fe` (آخرین Merge: #816، Vendor)
- **وضعیت سند:** فقط مستندات. هیچ کد، Entity، Schema، Migration، Backfill، API یا UI تغییر نکرده است. این سند هیچ `Proposed`، `Open` یا `NeedsApproval` را `Accepted` نمی‌کند و مجوز شروع T1، Schema یا Migration نیست.
- **روش:** هر خانه با شاهد کد یا تست در همان SHA پر شده است. وجود فایل یا نام کلاس به‌تنهایی «Implemented» حساب نشده است. «Tested» یعنی تست خودکار مربوط در مخزن هست؛ نتیجهٔ اجرای این گذر در بخش ۷ آمده است.
- **واژگان خانه‌ها:** `Implemented`، `Tested`، `Partially Implemented`، `NotImplemented`، `Blocked`، `NeedsApproval` (طبق مأموریت 2026-11-29). در ستون طراحی، `Accepted` یعنی ADR مصوب موجود است.
- **مرتبط:** `TRADE_S3_READINESS.md` (گیت‌ها)، `handoffs/ISSUE-UNNUMBERED-trade-proforma-domain-design.md` (ابهام‌های A/N)، `TRADE_OPEN_DECISIONS.md` (OD-001..OD-022).

---

## ۱. بررسی کار موازی پیش از شروع

| بررسی | نتیجه |
|---|---|
| PRهای باز (GitHub REST، 2026-11-29) | #811، #812، #813، #815؛ هر چهار **Vendor**. هیچ PR باز Trade وجود ندارد. |
| فایل‌های Trade در PRهای باز | هیچ‌کدام `Modules/Trade/**`، `Server/Api/Trade/**`، `ClientApp/src/features/trade/**` یا سند `TRADE_*` را تغییر نمی‌دهند. |
| فایل‌های مشترک | #811 و #815 فایل‌های `INDEX.md`، `PROJECT_STATUS.md` و `WORK_LOG.md` را تغییر می‌دهند و #813 فایل `WORK_LOG.md` را. این PR در آن سه فایل فقط افزودن محلی و انتهایی انجام می‌دهد؛ تعارض احتمالی فقط متنی است و حلش «نگه‌داشتن هر دو بخش» است. |
| آخرین PRهای ادغام‌شدهٔ Trade | #788، #789، #790، #791، #792 (همه 2026-11-25). پس از آن فقط Vendor ادغام شده است (#793 تا #816). |

---

## ۲. ماتریس چهارلایه

ستون‌ها: **(۱) طراحی و تصمیم** / **(۲) Domain/Application** / **(۳) Persistence/API** / **(۴) UI/Integration Test**.

### ۲.۱ زیرساخت ماژول و دسترسی

| قابلیت | (۱) طراحی | (۲) Domain/App | (۳) Persistence/API | (۴) UI/Integration |
|---|---|---|---|---|
| مرز ماژول، `TradeDbContext`، schema `trade` | Accepted (D-061، D-062) | Implemented، Tested (`TradeModuleFoundationTests`) | Implemented؛ Migration Host با `--include-trade` (#665)؛ تست SQL Server `DatabaseMigrationHostSqlServerTests` | — |
| کاتالوگ مجوز | Accepted (D-063) | Implemented، Tested (`TradePermissionCatalogTests`) | Migration داده‌ای Seed موجود؛ Tested روی SQL Server (`TradePermissionCatalogSqlServerTests`)؛ اجرا روی DB مشتری: **NotImplemented** | صفحه‌های نقش/مجوز Core |
| `TradeAccessGate` و Endpoint `/capabilities` | Accepted (D-063، D-074) | Implemented، Tested | Implemented | `TradeAccess.tsx`؛ Vitest |
| Entitlement `TRADE_IMPORT` | Accepted (D-059) | `DenyAllTradeModuleEntitlement`: Implemented، Tested | **Blocked** (#401، #392) | — |
| `TradeCompanyAccessContext` (N-5a-type فاز ۱) | Accepted (#791) | Implemented، Tested (`TradeCompanyAccessContextTests`، `TradeCompanyAccessGateTests`) | Partially Implemented: Adapter آن را با Tenant واقعی `Company.TenantId` می‌سازد و شرکت بدون Tenant رد می‌شود (D-140) | NotImplemented |
| منبع معتبر Resolve شرکت (N-5b) | **NeedsApproval** | NotImplemented | Blocked | — |

### ۲.۲ داده‌های پایه (S2)

| قابلیت | (۱) طراحی | (۲) Domain/App | (۳) Persistence/API | (۴) UI/Integration |
|---|---|---|---|---|
| Party | Accepted (D-084، D-119، D-140) | Implemented، Tested | Implemented: تفکیک `TenantId`/`CompanyId` (D-140)، API `GET/POST/PUT /api/v1/trade/parties`؛ تست SQL Server | Implemented (`/trade/parties`)؛ Vitest. E2E: NotImplemented |
| `PartyBankAccount` | Accepted (D-119، D-140) | Implemented | جدول با AK/FK مرکب و یکتایی Company؛ تست SQL Server. API: NotImplemented | NotImplemented |
| Product | Accepted (D-119، D-140)؛ نوشتن مستقل از دوره: D-085 **NeedsApproval** | Implemented، Tested | Implemented: تفکیک D-140، API `GET/POST/PUT /api/v1/trade/products`؛ تست SQL Server | Implemented (`/trade/products`)؛ Vitest. E2E: NotImplemented |
| `ProductIdentifier` | Accepted (D-119، D-140) | Implemented | جدول با AK/FK مرکب و یکتایی Company؛ تست SQL Server. API: NotImplemented | NotImplemented |
| جداسازی Company و Tenant در Party/Product | Accepted (D-119، D-140) | Implemented، Tested | Tested روی SQL Server آزمایشی (دو Company و دو Tenant) | — |
| داده‌های مرجع (کشور، ارز، واحد، Incoterms 2020، روش پرداخت) | Accepted (D-081) | Implemented، Tested (`TradeReferenceDataTests`): ۱۱ قاعدهٔ ICC 2020 و پنج روش TT، LC، DP، DA، OPEN_ACCOUNT | API فقط برای `countries` و `units`. Endpoint برای Incoterm، ارز و روش پرداخت: NotImplemented | — |

### ۲.۳ بلوک‌های Domain خالص (بدون Schema)

| قابلیت | (۱) طراحی | (۲) Domain/App | (۳) Persistence/API | (۴) UI/Integration |
|---|---|---|---|---|
| `TradeDocumentNumber` | Accepted برای یکتایی در Company (D-086)؛ قواعد Unicode/case: NeedsApproval | Implemented، Tested | NotImplemented (Blocked: بدون جدول) | — |
| واحد و Snapshot مقدار (`TradeUnitConversion`، `TradeQuantitySnapshot`، `TradeRoundingPolicy`) | Accepted (Issue #397) | Implemented، Tested | Blocked | — |
| `PaymentPlanCalculator` | قرارداد #710: Accepted؛ الگوریتم تخصیص، نمایش درصد مؤثر و MinorUnits ریال: **NeedsApproval** | Implemented، Tested (۵۴ تست invariant و رفتاری) | Blocked | — |
| `ProformaChangeClassifier` | D-116 بند ۳ Accepted؛ فهرست فیلدهای «شرایط تجاری» (A-3): Accepted (D-139) | Implemented، Tested | Blocked | — |
| `ProformaValidityExtendedEvent` | D-116 بند ۲ Accepted؛ کاهش تاریخ (A-2): Accepted (D-139)؛ تأیید دوم: Accepted (D-123 بند ۴)، پیاده‌سازی NotImplemented | Implemented، Tested | Blocked | — |

### ۲.۴ هستهٔ S3

| قابلیت | (۱) طراحی | (۲) Domain/App | (۳) Persistence/API | (۴) UI/Integration |
|---|---|---|---|---|
| S3-1 `TradeBusinessProfile` | Accepted برای وجود و محتوای کلی (D-086 بند ۱)؛ نسخه‌گذاری و فیلدهای دقیق: NeedsApproval | NotImplemented | **Blocked** (D-121، G0، G4، G5) | NotImplemented |
| S3-2 `ImportCase` | Accepted: یکتایی در Company، استقلال از دوره، پرونده جایگزین (D-086، D-080 P-1)؛ OnHold (OD-001): NeedsApproval | NotImplemented | **Blocked** | NotImplemented |
| S3-3 Proforma Aggregate، Revision، Line | Accepted (D-116، D-104، D-123، D-139) | Implemented، Tested (به‌روزرسانی 2026-12-08) | Implemented در شاخهٔ PR #922، تست‌شده روی SQL Server آزمایشی | Implemented در شاخهٔ PR #922 (بدون E2E با سرور واقعی) |
| S3-3 Payment Schedule روی Revision | Accepted بخشی | Partially Implemented (فقط محاسبه، بدون Due Date) | Blocked | NotImplemented |
| S3-4 `OrderRegistration` | Accepted (D-104، D-086 بند ۴)؛ آستانهٔ Maker-Checker (OD-010): NeedsApproval | NotImplemented | **Blocked** | NotImplemented |
| S3-5 اسناد و Maker-Checker | Accepted بخشی (D-086)؛ ذخیره‌ساز فایل: NotImplemented | NotImplemented | **Blocked** | NotImplemented |

### ۲.۵ S4، Excel و انتقال تاریخی

| قابلیت | (۱) طراحی | (۲) | (۳) | (۴) |
|---|---|---|---|---|
| Vessel/Voyage، Bill of Lading، تخصیص تناژ، Customs Declaration، Port Warehouse Receipt، Permit، Forex Commitment، Cost Allocation، گزارش‌ها | طراحی در V3.2؛ ODهای باز: OD-006..OD-019 | NotImplemented | NotImplemented | NotImplemented |
| Excel Import و ۶۵۷ پروندهٔ تاریخی | D-106 **Proposed**؛ به تعویق تا پس از هستهٔ S3 | NotImplemented | NotImplemented | NotImplemented |

### ۲.۶ زیرساخت Tenant/Company (پیش‌نیاز هر جدول جدید)

| قابلیت | (۱) طراحی | (۲) | (۳) | (۴) |
|---|---|---|---|---|
| Entity و جدول `Tenant` در Core (D-121 گام ۱) | Accepted (D-087، D-121)؛ D-092 و D-094: Proposed | NotImplemented | **Blocked** (G0، G4، G5) | — |
| Rename فیزیکی `TenantId→CompanyId` و ستون واقعی `TenantId` در Trade (D-120) | Accepted | NotImplemented | **Blocked** (پس از گام ۱ تا ۳ Core) | — |
| T1 اتمیک (O-3 گزینهٔ A) | Accepted برای محتوا؛ **مجوز شروع ندارد** | NotImplemented | Blocked | — |
| Tenant Routing از دامنه | Accepted (D-103، D-112) | NotImplemented | NotImplemented | — |

---

## ۳. وضعیت گیت‌ها (بدون تغییر نسبت به 2026-11-24)

| گیت | وضعیت | شاهد |
|---|---|---|
| G0 | باز | D-092، D-094 در `DECISIONS.md` هنوز `Proposed` |
| G1، G2 | بسته | #656، #660 |
| G3 | Verified روی SQL Server؛ **مجوز Migration نیست** | handoff 2026-11-24 |
| G4 | باز (باقی‌مانده) | OD-4، OD-5، OD-10، OD-12، OD-18 |
| G5 | باز | Backup، Recovery و Manifest برای هیچ نصب هدفی ثبت نشده |
| G6 | باز | SP-1..SP-9 وابسته به Core Tenant |

نتیجه: **S3-0 بسته نیست** و هیچ PR از نوع C، D، E، F، G، I، J، K یا L (طبق شماره‌گذاری مأموریت) مجاز نیست. فقط مستندات و Domain خالص بدون EF (N-4 گزینهٔ ۱) مجازند.

---

## ۴. ثبت تناقض‌ها: مأموریت 2026-11-29 در برابر مخزن

مأموریت 2026-11-29 برخی قواعد را «تصمیم‌های مهمی که باید حفظ شوند» یا «قواعد تصویب‌شدهٔ مالک» نامیده است، در حالی که مخزن آن‌ها را **ثبت نکرده** یا **باز** ثبت کرده است. همان مأموریت دستور می‌دهد تناقض ثبت شود و بدون تصمیم مالک حل نشود. پس هیچ‌کدام در این PR به ADR تبدیل نشد.

| # | قاعدهٔ متن مأموریت | وضعیت در مخزن | پیامد |
|---|---|---|---|
| C-1 | `ValidUntil` تا پایان همان روز معتبر است | ثبت نشده؛ «پایان روز» در هیچ ADR نیست. منطقهٔ زمانی مرجع (مثلاً `Asia/Tehran` یا منطقهٔ شرکت) نیز تعیین نشده | ثبت ADR + تعیین منطقهٔ زمانی |
| C-2 | `Expired` ذخیره نمی‌شود و از تاریخ اعتبار مشتق می‌شود | فقط پیشنهاد طراحی (`proforma-domain-design` §۴)؛ P-4 در D-080 و D-116 **باز** | ثبت ADR |
| C-3 | Proforma منقضی برای OrderRegistration جدید قابل استفاده نیست، مگر با تأیید دوم و دلیل | P-4 **باز** | ثبت ADR |
| C-4 | تمدید اعتبار تأیید دوم می‌خواهد | ثبت نشده؛ `ProformaValidityExtendedEvent` فعلاً Actor واحد دارد | ثبت ADR؛ سپس افزودن تأییدکننده به رویداد *(منسوخ از 2026-11-29: D-123 بند ۴ Accepted؛ تأییدکنندهٔ دوم و دلیل الزامی در #819 پیاده شد)* |
| C-5 | Proforma منقضی در شمارش «Proformaهای جاری» حساب نمی‌شود | ثبت نشده؛ تعریف «جاری» پس از D-086 باز است (N-1) | ثبت ADR |
| C-6 | تغییر فروشنده = Proforma جدید در همان ImportCase | N-9 **باز**؛ V3.2 فروشنده را روی سرتیتر گذاشته؛ D-086 بند ۳.۶ تغییر فروشنده را «تابع پروفایل» می‌داند | ثبت ADR؛ رابطه با سیاست پروفایل روشن شود |
| C-7 | Proforma در هر Revision فقط یک ارز دارد | ثبت نشده | ثبت ADR |
| C-8 | Incoterm از کاتالوگ ICC 2020؛ شرکت می‌تواند `AllowedIncoterms` محدودتری داشته باشد | کاتالوگ موجود است؛ `AllowedIncoterms` ثبت نشده | ثبت ADR |
| C-9 | Due Date: تاریخ مشخص، تعداد روز پس از رویداد، یا رویداد کنترل‌شده | ثبت نشده؛ فهرست «رویدادهای کنترل‌شده» هیچ‌جا تعریف نشده | ثبت ADR + فهرست رویدادها |
| C-10 | پروندهٔ جایگزین فقط با دلیل و مدرک قابل ردیابی | D-080 P-1 پرونده جدید با `ReplacesImportCaseId` را مصوب کرده؛ الزام «مدرک» ثبت نشده | ثبت ADR |
| C-11 | Maker-Checker برای تغییرات حساس | D-086 پایه را دارد؛ آستانه‌ها (OD-010) **باز** | بدون تغییر |
| C-12 | محدودیت OrderRegistration جاری و تنظیمات پایهٔ حمل و اسناد در پروفایل | D-086 بند ۱ فقط تعداد کالا، Proforma جاری و سیاست فروشنده را نام می‌برد | ثبت ADR |
| C-13 | `Modules/Trade/README.md`: «رکوردها `TenantId` و `FiscalPeriodId` نگه می‌دارند» | با D-086 بند ۷ (استقلال پرونده از دوره) و D-120 (تفکیک دو شناسه) ناسازگار | در این PR یادداشت تاریخ‌دار افزوده شد؛ متن قبلی حفظ شد |

> **به‌روزرسانی 2026-11-29 (همان روز):** مالک در پاسخ به پرسش صریح، ثبت C-1 تا C-10 و C-12 را به‌عنوان تصمیم مصوب تأیید کرد و منطقهٔ زمانی را `Asia/Tehran` تعیین کرد. این بندها در **D-123** (`Accepted`، `NotImplemented`) ثبت شدند. فهرست رویدادهای کنترل‌شدهٔ سررسید، کاهش تاریخ (A-2)، محل `ValidUntil` (A-1)، نقش تأییدکنندهٔ دوم و قالب مدرک همچنان باز هستند. C-11 بدون تغییر است و C-13 با یادداشت README حل شد. جدول بالا به‌عنوان رکورد تاریخی حفظ شد.

### ۴.۱ وضعیت جاری خانه‌های متأثر از D-123

خانه‌های بخش ۲ رکورد `main@9809baf` هستند. پس از D-123 این‌ها جایگزین آن خانه‌ها می‌شوند:

| ردیف بخش ۲ | خانهٔ قبلی | وضعیت جاری |
|---|---|---|
| S3-1 `TradeBusinessProfile` (طراحی) | نسخه‌گذاری و فیلدهای دقیق: NeedsApproval | Accepted: سقف کالا، Proforma جاری، OrderRegistration جاری، سیاست فروشنده، تنظیمات پایهٔ حمل و اسناد و `ProfileVersion` (D-086 بند ۱، D-123 بند ۱۱). جزئیات فیلدهای حمل و اسناد: NeedsApproval |
| S3-2 `ImportCase` (طراحی) | — | پروندهٔ جایگزین با دلیل و مدرک: Accepted (D-123 بند ۱۰). قالب مدرک: NeedsApproval |
| S3-3 Proforma (طراحی) | A-1، N-9، P-4، P-5: NeedsApproval | N-9، P-4 و «تمدید Proforma منقضی نسبت به سقف جاری پرونده»: **بسته** (D-123؛ آخری با بند ۱۲، گزینهٔ A، 2026-11-29). A-1، A-2، A-3 و P-5: **بسته** (D-139، 2026-12-07) |
| `ProformaValidityExtendedEvent` (طراحی) | تأیید دوم: NeedsApproval | تأیید دوم: Accepted (D-123 بند ۴). A-2: Accepted (D-139). نقش تأییدکننده: NeedsApproval |
| Payment Schedule (طراحی) | — | سه نوع سررسید: Accepted (D-123 بند ۹). فهرست رویدادها: NeedsApproval |

بخش ۶ (کارهای بعدی): بند ۱ انجام شد (D-123) و بند ۲ اکنون مجاز است.

مسیر پیشنهادی (تاریخی): اگر مالک تأیید کند که C-1 تا C-10 و C-12 تصمیم مصوب‌اند، یک ADR با شمارهٔ بعدی واقعی (طبق انتهای `DECISIONS.md`) همان متن را ثبت می‌کند. این همان الگوی D-116 است که تصمیم‌های اعلام‌شده در متن مأموریت را ثبت کرد. تا آن زمان این موارد `NeedsApproval` هستند و هیچ تست یا کدی آن‌ها را قانون کسب‌وکار فرض نمی‌کند.

---

## ۵. یافته‌های امنیت و جداسازی

| # | یافته | شاهد | شدت و وضعیت |
|---|---|---|---|
| S-1 | Context بازرگانی Tenant را از `Company.TenantId` می‌گیرد؛ شرکت بدون Tenant رد می‌شود | `TradeAuthorizationAdapter.cs` | رفع‌شده (D-140) |
| S-2 | تفکیک ستون‌های Party/Product | `TenantCompanyOwnershipContractTests` | رفع‌شده (D-140) |
| S-3 | Entitlement در همه محیط‌ها fail-closed است | `DenyAllTradeModuleEntitlement` | عمدی؛ تا #401 و #392 |
| S-4 | تست‌های امنیتی ویژهٔ Trade (CSRF، Forged Identifier، Cross-Company روی HTTP) | `TradePartyHttpTests` بخشی از این‌ها را برای Party پوشش می‌دهد؛ برای Product مسیر HTTP روی SQL Server جدا دیده نشد | بررسی کامل‌تر در PR تست مستقل *(به‌روزرسانی 2026-11-29: Product با #820 و Party با `TradePartyHttpSecurityTests` تکمیل شد؛ هر دو روی SQL Server واقعی)* |

---

## ۶. کارهای مجاز بعدی (بدون گیت)

به ترتیب و بدون وابستگی به Schema:

1. ثبت ADR برای C-1..C-12 **پس از تأیید مالک** (فقط مستندات).
2. Domain خالص (N-4 گزینهٔ ۱) فقط برای قواعدی که ADR مصوب دارند، مثلاً Value Object اعتبار Proforma (C-1، C-2) یا سیاست Incoterm مجاز شرکت (C-8). تا ADR ثبت نشده، شروع نمی‌شود.
3. تکمیل تست‌های امنیتی موجود Party/Product (S-4) بدون تغییر رفتار.
4. Endpoint فقط‌خواندنی برای Incoterm، ارز و روش پرداخت: این کار `Server/**` را تغییر می‌دهد و طبق مأموریت PR مستقل با توجیه لازم دارد؛ فعلاً پیشنهاد است.

---

## ۷. آزمون‌ها در این گذر

برای پشتوانهٔ ستون «Tested»، روی همین SHA و بدون هیچ تغییر کدی اجرا شد:

| فرمان | نتیجهٔ واقعی |
|---|---|
| `dotnet restore Template.sln` و `dotnet build Template.sln --no-restore -c Release` (SDK 10.0.404) | موفق؛ ۰ خطا، ۳۸۲۳ هشدار |
| `dotnet test --project tests/Template.Tests --no-build -c Release --filter-class "*Trade*"` | ۴۹۱ تست: ۴۶۵ موفق، ۰ ناموفق، ۲۶ Skip |

- **۲۶ Skip:** تست‌های SQL Server (مثلاً `TradeProductStoreSqlServerTests`، `TradePartyHttpTests`، `TradeMasterDataMigrationSqlServerTests`، `TradePermissionCatalogSqlServerTests`). در این محیط SQL Server در دسترس نبود و این تست‌ها **اجرا نشدند**. ادعای «Tested روی SQL Server» در جدول‌ها فقط به وجود این تست‌ها و اجرای قبلی آن‌ها در CI و handoffهای مربوط ارجاع می‌دهد، نه به این گذر.
- **اجرا نشد:** مجموعهٔ کامل .NET، ClientApp (typecheck، Vitest، build) و E2E، چون این PR فقط مستندات است.

---

## ۸. به‌روزرسانی 2026-11-29 (PR-B؛ Domain خالص D-123)

جدول‌های بالا وضعیت `main@9809baf` هستند و حفظ شدند. PR-B این ردیف‌ها را به لایهٔ (۲) افزود (Implemented و Tested؛ لایهٔ (۳) و (۴) همچنان Blocked یا NotImplemented):

| قابلیت | (۱) طراحی | (۲) Domain/App |
|---|---|---|
| اعتبار مشتق و پایان روز تهران (`TradeBusinessCalendar`، `ProformaValidity`) | Accepted (D-123 بندهای ۱، ۲، ۵) | Implemented، Tested |
| شرط ثبت‌سفارش از Proforma منقضی (`ProformaOrderRegistrationEligibility`) | Accepted (D-123 بند ۳) | Implemented، Tested |
| تأیید دوم (`TradeSecondApproval`)؛ تأییدکننده در `ProformaValidityExtendedEvent` | Accepted (D-123 بندهای ۳، ۴)؛ نقش تأییدکننده: NeedsApproval | Implemented، Tested |
| `CompanyIncotermPolicy` | Accepted (D-123 بند ۸) | Implemented، Tested |
| `PaymentDueTerm` | Accepted (D-123 بند ۹)؛ فهرست رویدادها: NeedsApproval | Implemented، Tested (فقط قالب کد رویداد) |
| دلیل الزامی تمدید (`ProformaValidityExtendedEvent.ReasonMissing`) | Accepted (D-123 بند ۱۲) | Implemented، Tested |
| کنترل سقف Proformaهای جاری پرونده هنگام تمدید | Accepted (D-123 بند ۱۲) | **NotImplemented**: به شمارش Proformaهای پرونده در Application/Persistence نیاز دارد؛ این PR فقط `IsCurrentByValidity` را می‌دهد |

جزئیات: `handoffs/ISSUE-UNNUMBERED-trade-d123-proforma-validity-domain.md`.

---

## ۹. به‌روزرسانی 2026-11-29 (Domain خالص سقف Proformaهای جاری پرونده؛ مبنا `main@e20e02e1`)

ردیف «کنترل سقف Proformaهای جاری پرونده هنگام تمدید» در بخش ۸ برای لایهٔ (۲) جایگزین می‌شود. متن بخش ۸ حفظ شد.

| قابلیت | (۱) طراحی | (۲) Domain/App | (۳) Persistence/API |
|---|---|---|---|
| سقف Proformaهای جاری پرونده و تمدید Proforma منقضی (`ImportCaseCurrentProformaCap`) | Accepted (D-086 بند ۱ و ۳.۱، D-123 بندهای ۵ و ۱۲) | Implemented، Tested (تصمیم خالص fail-closed؛ معیارهای ۷ و ۸ D-123) | **Blocked**: خواندن سقف از نسخهٔ پروفایل پرونده، شمارش تراکنشی و کنترل هم‌زمانی (معیار ۹) به Persistence S3-3 نیاز دارد |

جزئیات: `handoffs/ISSUE-UNNUMBERED-trade-d123-current-proforma-cap-domain.md`.

## ۱۰. به‌روزرسانی 2026-11-29 (Domain خالص ImportCase؛ مبنا `main@372b4378`)

ردیف «S3-2 `ImportCase`» بخش ۲.۴ برای لایهٔ (۲) جایگزین می‌شود؛ لایهٔ (۳) و (۴) همچنان Blocked و NotImplemented هستند.

| قابلیت | (۱) طراحی | (۲) Domain/App |
|---|---|---|
| `ImportCase`، کالاهای پرونده با Snapshot کالا، تاریخچهٔ append-only تغییر کالا، قفل کالا پس از ثبت‌سفارش، پروندهٔ جایگزین با دلیل و مدرک | Accepted (D-086 بندهای ۱، ۴ و ۷، D-080 P-1، D-123 بندهای ۱۰ و ۱۱)؛ وضعیت پرونده و بستن (OD-001..OD-004) و قالب مدرک: NeedsApproval | Implemented، Tested (`Trade.Domain/ImportCases`؛ بدون EF) |

جزئیات: `handoffs/ISSUE-UNNUMBERED-trade-import-case-domain.md`.

## ۱۱. به‌روزرسانی 2026-11-29 (Domain خالص Proforma و Revision؛ مبنا `main@372b4378`)

ردیف «S3-3 Proforma Aggregate، Revision، Line» بخش ۲.۴ برای لایهٔ (۲) از NotImplemented به Partially Implemented می‌رسد؛ لایهٔ (۳) و (۴) Blocked و NotImplemented می‌مانند.

| قابلیت | (۱) طراحی | (۲) Domain/App |
|---|---|---|
| `Proforma` با Revisionهای تغییرناپذیر، فروشنده و پروندهٔ ثابت، یک ارز در هر Revision، Incoterm از فهرست شرکت، سقف خطوط، HS Code متفاوت در خطوط | Accepted (D-104، D-116 بندهای ۱ و ۳، D-123 بندهای ۶، ۷ و ۸) | Implemented، Tested (`Trade.Domain/Proformas/Proforma.cs`؛ کنترل مالکیت TenantId/CompanyId پرونده و فروشنده) |
| وضعیت‌ها (N-1) | NeedsApproval | NotImplemented (عمداً) |

جزئیات: `handoffs/ISSUE-UNNUMBERED-trade-proforma-revision-domain.md`.

## ۱۲. به‌روزرسانی 2026-11-29 (Domain خالص OrderRegistration؛ پایه: شاخهٔ #829)

| مورد | تصمیم | وضعیت |
|---|---|---|
| `OrderRegistration`: یک‌به‌یک با Proforma، برابری TenantId/CompanyId با ImportCase و Proforma، Proforma متعلق به همان پرونده | Accepted (D-086، D-104، D-087، D-119) | Implemented، Tested (`Trade.Domain/OrderRegistrations`) |
| Proforma منقضی فقط با تأیید دوم برای همان درخواست‌دهنده و دلیل | Accepted (D-123 بند ۳) | Implemented، Tested |
| قفل کالاهای ImportCase پس از ثبت‌سفارش | Accepted (D-086) | Implemented، Tested |
| اصلاحیه با حفظ شماره و تاریخچهٔ append-only؛ ابطال نهایی؛ شمارهٔ ابطال‌شده هرگز مصرف‌پذیر نیست (Ledger ابطال‌شده‌ها را «مصرف‌شده» می‌شمارد) | Accepted | Implemented، Tested |
| آستانه‌های تأیید OD-010، فیلدهای قابل‌اصلاح، اثر ابطال بر Proforma/قفل، چرخهٔ وضعیت | NeedsApproval | NotImplemented (عمداً) |
| یکتایی شماره و یک‌به‌یک در پایگاه‌داده | Accepted | Blocked (Persistence: G0، G4، G5) |

## ۱۳. به‌روزرسانی 2026-11-29 (سقف ثبت‌سفارش‌های جاری پرونده؛ پایه: شاخهٔ #830)

| مورد | تصمیم | وضعیت |
|---|---|---|
| `ImportCaseCurrentOrderRegistrationCap`: پذیرش یک ثبت‌سفارش دیگر فقط وقتی سقف و فهرست ثبت‌سفارش‌های پرونده معلوم و تعداد جاری کمتر از سقف باشد؛ fail-closed؛ سقف صفر یعنی هیچ؛ مقدار پیش‌فرض در کد نیست (مقدار فعالیت فعلی ۱ داده‌ٔ پروفایل است) | Accepted (D-086 بند ۴.۱، D-123 بند ۱۱) | Implemented، Tested (`Trade.Domain/OrderRegistrations`) |
| «جاری» = غیر `Cancelled` (D-080 بند ۷)؛ ثبت‌سفارش ابطال‌شده شمرده نمی‌شود، شمارهٔ آن هرگز دوباره استفاده نمی‌شود و پروندهٔ دارای آن ثبت‌سفارش جدید نمی‌گیرد (P-1: ثبت مجدد در پروندهٔ جدید) | Accepted | Implemented، Tested |
| ثبت‌سفارش پرونده/شرکت دیگر شمرده یا نادیده گرفته نمی‌شود؛ رد می‌شود | Accepted (D-087، D-119) | Implemented، Tested |
| قاعدهٔ مشترک سقف (`CurrentCountCap`) برای سقف Proforma و ثبت‌سفارش؛ منطق تکراری نیست | — | Implemented، Tested |
| شمارش ثبت‌سفارش «منقضی/بسته/اصلاح‌شده» و ثبت مجدد در همان پرونده پس از ابطال وقتی سقف > ۱ است | NeedsApproval | NotImplemented (عمداً) |
| خواندن سقف از نسخهٔ پروفایل پرونده و بارگذاری ثبت‌سفارش‌های پرونده | — | Blocked (Persistence) |

## ۱۴. به‌روزرسانی 2026-11-29 (ثبت مجدد پس از ابطال ثبت‌سفارش؛ پایه: شاخهٔ #831)

| مورد | تصمیم | وضعیت |
|---|---|---|
| `OrderRegistration.TryCreateReplacement`: رکورد مستقل جدید با شمارهٔ تازه در `ImportCase` جایگزین؛ `ReplacesOrderRegistrationId` به رکورد ابطال‌شده؛ فقط ثبت‌سفارش ابطال‌شدهٔ همان Tenant/Company؛ پرونده باید `ReplacesImportCaseId` همان پروندهٔ ثبت‌سفارش ابطال‌شده باشد؛ رکورد و پروندهٔ قبلی بدون تغییر | Accepted (D-080 بند ۷ و P-1، D-086 بند ۴.۴) | Implemented، Tested (`Trade.Domain/OrderRegistrations`) |
| ثبت مجدد در همان پرونده وقتی سقف > ۱ | NeedsApproval (بستهٔ تصمیم #833، مورد ۲) | NotImplemented (عمداً؛ رد می‌شود) |

## ۱۵. به‌روزرسانی 2026-11-29 (Domain خالص نسخهٔ پروفایل فعالیت؛ مبنا `main@ce0f89bc`)

ردیف «S3-1 `TradeBusinessProfile`» فقط برای محتوای Accepted از NotImplemented به Partially Implemented می‌رسد؛ Persistence همچنان Blocked است.

| مورد | تصمیم | وضعیت |
|---|---|---|
| `TradeBusinessProfile`: نسخهٔ تغییرناپذیر پروفایل هر Company با `ProfileVersion`، سقف کالا در پرونده و در Proforma، سقف Proforma جاری، امکان تغییر فروشنده، سقف ثبت‌سفارش جاری؛ نسخهٔ بعدی = قبلی + ۱ برای همان Tenant/Company؛ بدون مقدار پیش‌فرض در کد | Accepted (D-086 بند ۱، D-123 بند ۱۱) | Implemented، Tested (`Trade.Domain/Profiles`) |
| cardinalityهای حمل، بارنامه، اظهارنامه و قبض انبار؛ سازوکار دقیق نسخه‌گذاری و فرم تغییر پروفایل؛ پذیرفتن سقف ۰ برای دو سقف «جاری» | NeedsApproval | NotImplemented (عمداً) |
| ذخیره و خواندن پروفایل، ثبت نسخه در ImportCase | — | Blocked (Persistence) |

## ۱۶. به‌روزرسانی 2026-11-29 (بررسی یکپارچگی پرونده؛ پایه: شاخهٔ #834)

| مورد | تصمیم | وضعیت |
|---|---|---|
| `ImportCaseIntegrity.Verify(پرونده، پروفرم‌ها، ثبت‌سفارش‌ها)`: بررسی فقط‌خواندنی مالکیت Tenant/Company، تعلق به پرونده، یکتایی، یک‌به‌یک بودن Proforma↔OrderRegistration (با ابطال‌شده)، یکتایی شمارهٔ نرمال‌شده و سازگاری قفل کالا با اولین ثبت‌سفارش؛ همهٔ تخلف‌ها را برمی‌گرداند و ورودی ناقص را fail-closed `InputsMissing` می‌کند | D-080، D-104، D-123 | Implemented (Domain خالص، بدون Persistence) |
| مقایسهٔ تعداد با سقف (پروفایل کاهش‌یافته ممکن است پرونده را بالای سقف بگذارد؛ D-124)، سقف Proforma جاری (A-1)، قواعد وضعیت پرونده (OD-001..004) | OpenDecision | NotImplemented (عمداً بررسی نمی‌شود) |

## ۱۷. به‌روزرسانی 2026-12-04 (Persistence S3-1 و S3-2؛ PR اول مأموریت مالک)

مبنای این به‌روزرسانی: شاخهٔ `feat/trade-s3-persistence-profile-case` از `main@19bd07ab`. مالک در مأموریت 2026-12-04 صراحتاً «Persistence برای BusinessProfile و ImportCase» را به‌عنوان PR اول تعیین کرد؛ این ورودی فقط همان برش را ثبت می‌کند و هیچ گیت (G0/G4/G5/G6)، OD یا ADR دیگری را بسته اعلام نمی‌کند. اجرای Migration روی هر نصب عملیاتی همچنان ممنوع است (G5).

| مورد | وضعیت | شاهد |
|---|---|---|
| جدول‌های جدید `trade.TradeBusinessProfileVersions`، `trade.TradeBusinessProfileIncoterms`، `trade.ImportCases`، `trade.ImportCaseItems`، `trade.ImportCaseItemChanges` | Implemented (Migration `20261204055742_AddTradeBusinessProfileAndImportCases`) | Migration + Snapshot در `Trade.Infrastructure/Persistence/Migrations` |
| دو شناسهٔ مستقل `TenantId`/`CompanyId` از ابتدا، بدون FK به Core (D-087، D-090، D-120 بند «جدول‌های جدید») | Implemented | `LegacyTenantIdEntityContractTests.TheS3TradeEntities_...`، `TradeS3PersistenceModelTests` |
| FK مرکب فرزند→ریشه شامل مالک، `Restrict`؛ AK مرکب روی ریشه‌ها؛ Unique Index یکتایی نسخه/شماره/ردیف/توالی؛ CHECK سقف‌ها، کد Incoterm، حضور زمان قفل و انسجام پروندهٔ جایگزین | Implemented | `TradeS3PersistenceModelTests` + تست SQL Server |
| Store پروفایل (افزودن نسخهٔ تغییرناپذیر، FindActive/FindVersion/ListVersions، نقشهٔ `CompanyIncotermPolicy`، fail-closed روی ناسازگاری کاتالوگ) | Implemented، Tested (`ITradeBusinessProfileStore`) | `TradeS3PersistenceSqlServerTests` (روی SQL Server در CI) |
| Store پرونده (ایجاد، List/Find/FindForUpdate، تغییر کالا با دلیل، قفل پس از ثبت‌سفارش، RowVersion ریشه، Guard فقط-درج تاریخچه، حذف نرم ردیف کالا بدون استفادهٔ مجدد از شماره) | Implemented، Tested (`IImportCaseStore`) | `TradeS3PersistenceSqlServerTests` + `TradeImportCaseRehydrateTests` |
| `ImportCase.TryRehydrate` بازسازی از ردیف‌ها با حفظ شمارهٔ ردیف‌های حذف‌شده و fail-closed روی دادهٔ ناسازگار | Implemented، Tested | `TradeImportCaseRehydrateTests` |
| تست SQL Server واقعی (Migration Up/Down/Up، یکتایی، ایزولاسیون دو-Company/دو-Tenant، Snapshot کالا، هم‌زمانی RowVersion، CHECK constraintها، FK مرکب) | Implemented؛ نتیجهٔ اجرا فقط با شاهد CI معتبر است | `TradeS3PersistenceSqlServerTests` (CI با `FARANOU_REQUIRE_SQLSERVER=1`) |
| API و UI پروفایل/پرونده؛ قرار داد write در حالت `Restricted` (OD-4)؛ سقف Proforma/ثبت‌سفارش روی این جدول‌ها (S3-3/S3-4) | NotImplemented (PRهای بعدی) | — |
| جدول‌های legacy Trade (`Parties`، `Products`، `PartyRoleAssignments`) و Rename TenantId→CompanyId (D-120/D-122، D-095) | بدون تغییر (مسیر جدا) | — |

## ۱۸. به‌روزرسانی 2026-12-04 (پایهٔ اجرای چندمرحله‌ای مأموریت مالک؛ مبنا `main@e9e27c89`)

مأموریت مالک در 2026-12-04 تکمیل مرحله‌ای ماژول Trade را با یک Branch و یک PR مستقل برای هر مرحله تعیین کرد و PR اول آن (Persistence S3-1/S3-2، #884) در `main` ادغام شده است. این بخش وضعیت واقعی را روی مبنا ثبت می‌کند تا مراحل بعدی بدون کشف دوباره شروع شوند. هیچ گیت یا OD با این بخش بسته نمی‌شود و هیچ خانهٔ قبلی بازنویسی نمی‌شود.

### ۱۸.۱ ماتریس قابلیت‌ها روی مبنا (چهار لایه)

| بلوک | (۱) طراحی | (۲) Domain/App | (۳) Persistence/API | (۴) UI |
|---|---|---|---|---|
| زیرساخت ماژول، Gate، کاتالوگ مجوز (بخش ۲.۱) | Accepted | Implemented، Tested | Implemented | Implemented (`TradeAccess.tsx`) |
| Party/Product/Reference (بخش ۲.۲) | Accepted (تفکیک D-120 برای legacy: NotImplemented) | Implemented، Tested | Implemented (API Tested روی SQL Server) | Implemented (بدون E2E) |
| بلوک‌های Domain خالص (بخش ۲.۳) | بخشی Accepted | Implemented، Tested | Blocked (بدون جدول) | NotImplemented |
| S3-1 پروفایل فعالیت | Accepted برای محتوای D-086/D-123؛ فیلدهای حمل/اسناد: NeedsApproval | Implemented، Tested | **Persistence Implemented، Tested (#884)**؛ **API: NotImplemented** | **NotImplemented** |
| S3-2 پرونده و کالاها | Accepted (به‌جز OnHold/قالب مدرک: NeedsApproval) | Implemented، Tested | **Persistence Implemented، Tested (#884)**؛ **API: NotImplemented** | **NotImplemented** |
| S3-3 Proforma و Revision | Accepted (D-139)؛ تأیید دوم باز | **Implemented، Tested** | **Implemented، Tested** روی SQL Server آزمایشی (شاخهٔ PR #922) | **Implemented** (بدون E2E با سرور واقعی) |
| S3-4 ثبت‌سفارش | Accepted (به‌جز OD-010) | Implemented، Tested (Domain) | Blocked (به S3-3 وابسته است) | NotImplemented |
| S3-5 اسناد/Maker-Checker | بخشی Accepted؛ ذخیره‌ساز فایل: تصمیم‌نشده | فرادادهٔ خالص | Blocked | NotImplemented |
| S4 حمل و لجستیک | طراحی در V3.2؛ OD-006: باز | فقط `PortOperations` محاسباتی | NotImplemented | NotImplemented |
| گمرک، ارز، هزینه، گزارش | OD-018 و سایر ODها: باز | NotImplemented | NotImplemented | NotImplemented |

### ۱۸.۲ نقشهٔ وابستگی و ترتیب اجرای PRهای مأموریت

| مرحله مأموریت | محدوده | پیش‌نیاز | وضعیت مجاز/متوقف روی مبنا |
|---|---|---|---|
| ۰ | همین PR مستندات | — | مجاز (انجام شد) |
| ۱ | API+UI پروفایل فعالیت روی Storeهای #884 | فایل‌های همین مخزن؛ مجوز جدید فرم `business-profile` (کاتالوگ + Seed جدا) | مجاز؛ هیچ OD مسدودکننده ندارد |
| ۲ | API+UI پرونده و کالاها روی Storeهای #884 | مرحلهٔ ۱ (خواندن سقف و نسخهٔ پروفایل فعال) | مجاز؛ OD-001..OD-004 فقط «وضعیت/بستن پرونده» را می‌بندد و در این مرحله پیاده نمی‌شود |
| ۳ | Persistence/API Proforma | A-1 (محل `ValidUntil`) و A-3 برای Schema؛ معیار ۹ D-123 برای شمارش تراکنشی | **مجاز شد** (A-1/A-2/A-3/P-5 در D-139 بسته شد)؛ Domain/Persistence/API/UI در شاخهٔ S3-3 انجام شد؛ تست Integration و کنترل هم‌زمانی سقف (معیار ۹) انجام شد (2026-12-08)؛ تأیید دوم باز |
| ۴ | ثبت‌سفارش | مرحلهٔ ۳ + OD-010 (آستانهٔ Maker-Checker) | **Blocked** تا مرحلهٔ ۳؛ ابطال/شماره و قفل کالا طبق Domain مصوب فقط پس از آن |
| ۵ | اسناد، مجوزها، Maker-Checker | ذخیره‌ساز فایل (تصمیم‌نشده) و OD-019 | **Blocked** برای فایل و فهرست مجوزها؛ تأیید دوم فقط برای کاربردهای مصوب D-123 |
| ۶ | اتصال Core و Entitlement | OD-4 (قرارداد write در `Restricted`) و N-5b (انتخاب شرکت بدون دوره) | بخشی مجاز (مستندسازی و تست‌های منفی موجود)؛ رفتار جدید write منوط به OD-4 |
| ۷ | حمل و لجستیک (S4) | تکمیل و تثبیت S3؛ OD-006 | **Blocked** تا تثبیت S3 و تصمیم OD-006 |
| ۸ | گمرک، ارز، هزینه‌ها، گزارش‌ها | OD-018 (مبنای تسهیم) و طراحی مدل‌ها | **Blocked** برای تسهیم هزینه؛ گزارش‌های بلوک‌های تکمیل‌شده بعد از مراحل ۱ تا ۴ قابل ساخت‌اند |

### ۱۸.۳ ریسک‌های فنی و امنیتی ثبت‌شده برای مراحل بعدی

1. **قرارداد API و مجوز تازه:** افزودن فرم `business-profile` به کاتالوگ، یک Seed داده‌ای جدید در Core می‌خواهد؛ باید الگوی `SeedTradePermissionCatalog` (INSERT با `IF NOT EXISTS`) تکرار شود و هیچ نقشی به‌طور پیش‌فرض مجوز نگیرد.
2. **شمارش و سقف:** API ایجاد پرونده باید نسخهٔ فعال پروفایل را از Store بخواند؛ نبود پروفایل باید fail-closed رد شود (ساخت پرونده بدون پروفایل «حدس مقدار» است و با D-124 بند ۲ ناسازگار است).
3. **Tenant/Company:** هر Endpoint تازه باید زوج `TenantId/CompanyId` را فقط از `TradeCompanyAccessContext` بگیرد و تست منفی Cross-Company/Cross-Tenant داشته باشد؛ Global Query Filter وجود ندارد و نباید به آن اتکا شود.
4. **مبالغ و ارز:** از `decimal` با Precision مشخص استفاده شود؛ هیچ محاسبهٔ مالی سمت کلاینت ملاک نیست.
5. **UI:** برگ تازهٔ منو باید هم‌زمان Route، گارد `TradeRouteGuard`، کاتالوگ `MENU_FORM_CATALOG.md` و گارد ماشینی آن را به‌روز کند؛ placeholder صادق حفظ شود.

## ۱۹. به‌روزرسانی 2026-12-04 (S3-1: API و UI پروفایل فعالیت؛ مبنا: شاخهٔ `feat/trade-business-profile-api-ui` از `main@e9e27c89`)

ردیف «S3-1 پروفایل فعالیت» بخش ۱۸ برای لایه‌های (۳) و (۴) جایگزین می‌شود؛ لایه‌های (۱) و (۲) بدون تغییر می‌مانند. این ورودی هیچ گیت یا OD را نمی‌بندد و اجرای Migration روی نصب عملیاتی همچنان ممنوع است (G5).

| مورد | وضعیت | شاهد |
|---|---|---|
| Endpointهای پروفایل: `GET /trade/profile`، `GET /trade/profile/versions`، `GET /trade/profile/versions/{version}`، `POST /trade/profile/versions` | Implemented | `Server/Api/Trade/TradeBusinessProfileEndpoints.cs` |
| مصرف رسمی مسیر شرکت‌محور N-5a: `TradeAccessFilter` درخواست‌های `CompanyScoped` را با `TradeAccessGate.AuthorizeCompanyScopedAsync` (با گزینهٔ مجوزهای اضافی خواندن) مجوز می‌کند و `TradeCompanyAccessContext` حل‌شده را فقط از طریق کلید آیتم خصوصی به Handler می‌دهد | Implemented؛ tripwire معماری آگاهانه به‌روز شد | `TradeAccessFilter.cs`، `TradeOperationMetadata.cs`، `TradePartyEndpointArchitectureTests.OnlyTheTradeAccessFilterConsumesTheCompanyScopedGate` |
| `TradeBusinessProfileService` (اعتبارسنجی، انتشار نسخهٔ بعدی، خطای تکرار نسخه، کنترل Entitlement در مرز سرویس) | Implemented، Tested (۱۵ تست واحد) | `Trade.Application/Profiles/TradeBusinessProfileService.cs`، `TradeBusinessProfileServiceTests` |
| فرم جدید کاتالوگ مجوز `business-profile` (فقط view و create؛ نسخهٔ تغییرناپذیر) + Seed داده‌ای ایدمپوتنت با Down امن | Implemented | `TradePermissionCatalog.cs`، Migration `20261204120000_SeedTradeBusinessProfilePermissions` (+Designer مطابق Snapshot)؛ تست کاتالوگ ۴۸ کد |
| UI صفحهٔ «تنظیمات بازرگانی» در `/trade/settings/profile`: نسخهٔ جاری، تاریخچه، انتشار نسخهٔ جدید با نمایش تغییرها پیش از تأیید، حالت‌های Loading/Empty/Error/Permission | Implemented، Tested (۸ تست Vitest) | `BusinessProfilePage.tsx`، `tradeRoutes.tsx`، `AppSidebar.tsx`، گارد `menuRouteConsistency.test.tsx` |
| تست‌های HTTP (401/403/400/415/404؛ انتشار و ایزولاسیون دو-Company) | Implemented؛ نتیجهٔ اجرای SQL Server فقط با شاهد CI معتبر است | `TradeBusinessProfileHttpTests` (4 پاس محلی، 4 Skip بدون SQL Server) |
| API/UI پرونده (S3-2)، سقف‌های Proforma/ثبت‌سفارش روی این جدول‌ها، قرار داد write در `Restricted` (OD-4) | NotImplemented (مراحل بعدی) | — |

## ۲۰. به‌روزرسانی 2026-12-05 (S3-2: API و UI پروندهٔ واردات؛ مبنا: شاخهٔ `feat/trade-import-case-api-ui` از `main@2ec1eba`)

ردیف «S3-2 پروندهٔ واردات» بخش ۱۸ برای لایه‌های (۳) و (۴) جایگزین می‌شود؛ لایه‌های (۱) طراحی و (۲) Domain (از #792/#834) و Persistence (از #884) بدون تغییر می‌مانند. این ورودی هیچ گیت یا OD را نمی‌بندد؛ OD-001..OD-004 (وضعیت پرونده و بستن چرخه‌ها)، OD-4 (قرارداد write در `Restricted`) و G5 (اجرا روی نصب عملیاتی) باز می‌مانند. هیچ Migration جدیدی لازم نشد و هیچ جدولی تغییر نکرد.

| مورد | وضعیت | شاهد |
|---|---|---|
| Endpointهای پرونده: `GET /trade/import-cases`، `GET /trade/import-cases/{id}`، `POST /trade/import-cases`، `POST /trade/import-cases/{id}/items`، `PUT /trade/import-cases/{id}/items/{line}`، `DELETE /trade/import-cases/{id}/items/{line}`؛ همه شرکت‌محور (بدون دورهٔ مالی، D-086 بند ۷) با `RequireCompanyScopedTradePermission` | Implemented | `Server/Api/Trade/TradeImportCaseEndpoints.cs`، `TradeEndpoints.cs` |
| `ImportCaseService` با هفت Use Case (List، Get، Create، AddItem، ReplaceItem، RemoveItem، CreateReplacement): سقف و نسخهٔ پروفایل فقط از `ITradeBusinessProfileStore.FindActiveAsync` (نبود → 409 `trade_profile_unavailable`، هیچ سقف پیش‌فرضی اختراع نشده)، Snapshot کالا فقط از `IProductStore.FindAsync` سرور-رزولوشن، تغییرها فقط با متد دامنه + دلیل، `FindForUpdateAsync` + RowVersion برای همهٔ تغییرها | Implemented، Tested (۲۷ تست واحد) | `Trade.Application/ImportCases/ImportCaseService.cs`، `ImportCaseDtos.cs`، `TradeImportCaseServiceTests` |
| خطاهای استاندارد: `trade_import_case_number_duplicate` → 409، `trade_items_locked` → 409، `trade_profile_unavailable` → 409، `trade_concurrency_conflict` → 409، اعتبارسنجی 400 بدون بازگشت مقدار رد‌شده، 404 برای پرونده/ردیف متعلق به شرکت دیگر یا ناموجود | Implemented، Tested | `TradeImportCaseEndpoints.Map`، `TradeImportCaseHttpTests` |
| تست‌های HTTP (401/403/400 بدون CSRF/415؛ ایجاد با پروفایل فعال، رد بدون پروفایل، شمارهٔ تکراری، گردش Add/Replace/Remove با تاریخچه، رد بدون دلیل، کالای ناشناس بدون echo، ایزولاسیون دو-Company، قفل کالا، 404 ردیف) | Implemented؛ ۴ پاس محلی، ۸ سناریوی SQL Server فقط در CI با `FARANOU_REQUIRE_SQLSERVER=1` (run اول CI: ۷ پاس و ۱ خطای انتظارِ تست که اصلاح شد؛ شاهد نهایی run روی commit اصلاحی) | `TradeImportCaseHttpTests` |
| UI سه صفحهٔ فارسی RTL: فهرست `/trade/import-cases` (جست‌وجوی سمت‌سرور، صفحه‌بندی، وضعیت قفل)، ایجاد `/trade/import-cases/new` (انتخاب کالا از نتایج واقعی API با سقف نمایش‌داده‌شده، بخش مجزای پروندهٔ جایگزین با انتخاب پروندهٔ مبدأ از نتایج واقعی، خلاصه و تأیید پیش از ثبت، جلوگیری از ارسال دوباره)، جزئیات `/trade/import-cases/{id}` (جدول کالاها، افزودن/اصلاح/حذف با دلیل در دیالوگ، تاریخچهٔ append-only با `AuditTimeline`، بنر قفل، حالت‌های Loading/Empty/Error/Permission) | Implemented، Tested (۲۰ تست Vitest) | `ImportCasesPage.tsx`، `ImportCaseCreatePage.tsx`، `ImportCaseDetailPage.tsx`، `tradeRoutes.tsx`، `AppSidebar.tsx`، `importCaseClient.test.ts` |
| مجوزها: کدهای موجود `trade.form.import-case.view/create/update` (بدون کد تازه و بدون Migration مجوز)؛ تغییرات کالا با update + الزام اضافی view؛ هیچ نقشی پیش‌فرض مجوز نگرفت | Implemented | `TradePermissionCodes.Form*("import-case")`، `TradePermissionCatalogTests` |
| Snapshot کالا با CompanyId شرکتِ پرونده و resolved کالا با کلید Company: نویسندهٔ Product (مسیر period-bound) سطرها را با شناسهٔ شرکت در ستون Tenant می‌نویسد (D-059/D-060، پیش از backfill D-092)؛ سرویس پرونده با `context.CompanyId` می‌خواند و تست واحد با تنانت ≠ شرکت آن را می‌بندد؛ Snapshot مالکیت را از Context سرور می‌گیرد و هیچ شناسهٔ شرکت/تنانت کلاینت معتبر فرض نمی‌شود؛ پس از برش D-119/D-120 مرجع کالا شرکت‌محور صریح می‌شود | Implemented، Tested؛ محدودیت Master Data Documented | توضیح در `ImportCaseService` remarks، handoff S3-2 |
| API/UI سقف‌های Proforma و ثبت‌سفارش روی این جدول‌ها (S3-3/S3-4)، ردیف‌های قفل به قید FK کامل پس از Persistence ثبت‌سفارش | NotImplemented (مراحل بعدی؛ خارج از محدودهٔ این PR) | — |

> **2026-12-08 (D-140):** ردیف‌های قدیمی‌ترِ این سند دربارهٔ Legacy بودن Party/Product، نبود `Tenant` یا Blocked بودن T1 تاریخی‌اند. اجرای دیتابیس مشتری همچنان مجوز جدا می‌خواهد.

---

## وضعیت جاری S3 — 2026-12-08 (مبنا: `main@6bb2593a` و شاخهٔ تثبیت S3-3)

این جدول بر ردیف‌های تاریخی بالا مقدم است. «Persistence/API» یعنی کد موجود در مخزن، نه مجوز اجرا روی دیتابیس مشتری.

| مرحله | Domain | Application | Persistence/API | UI |
|---|---|---|---|---|
| S3-1 پروفایل فعالیت | Implemented، Tested | Implemented، Tested | Implemented، Tested | Implemented، Tested |
| S3-2 پرونده و کالاها | Implemented، Tested | Implemented، Tested | Implemented، Tested | Implemented، Tested |
| S3-3 Proforma و Revision | Implemented، Tested | Implemented، Tested | Implemented، Tested | Implemented، Tested |
| S3-3 تأیید دوم (درخواست و صندوق تأیید) | فقط `TradeSecondApproval` | NotImplemented | NotImplemented | NotImplemented |
| S3-4 ثبت‌سفارش | Implemented، Tested | NotImplemented | **Blocked** (OD-010، مجوز `order-registration`، مجوز Migration) | NotImplemented |
| S3-5 فایل‌ها و Maker-Checker | NotImplemented (فقط فرادادهٔ خالص مجاز است) | NotImplemented | **Blocked** (ذخیره‌ساز فایل) | NotImplemented |

شکاف‌ها و تصمیم‌های لازم:
- **تمدید اعتبار در Draft:** D-123 بند ۴ تأیید دوم می‌خواهد و D-139 A-2 فقط مسیر پس از نهایی‌شدن را از آن جدا کرده است. کد فعلی تمدید Draft را بدون تأیید دوم و با ثبت تاریخچه انجام می‌دهد. تصمیم مالک لازم است.
- **فروشندهٔ غیرفعال:** API برای Proforma تازه آن را می‌پذیرد (UI نشان نمی‌دهد). قاعدهٔ غیرفعال‌سازی D-083 هنوز `Proposed` است.
- **مجوز `order-registration`:** در کاتالوگ نیست. مجموعهٔ اقدام‌ها (view، create، update، approve، close) فقط پیشنهاد است و ثبت آن Migration Seed در Core می‌خواهد.
