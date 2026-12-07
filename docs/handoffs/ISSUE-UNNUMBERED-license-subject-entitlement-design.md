# تحویل وظیفه — ISSUE-UNNUMBERED-license-subject-entitlement-design

- **Issue:** `UNNUMBERED`
- **Agent/مسئول:** Claude Code (Lead، بدون Subagent)
- **تاریخ:** 2026-12-07
- **وضعیت:** انجام‌شده برای PR مرحلهٔ اول (فقط طراحی، مستندات و آزمون قراردادی)؛ Runtime، Schema و Payload v3 عمداً در این PR نیستند

## هدف و معیارهای پذیرش
- [x] بررسی وضعیت واقعی مخزن و ثبت مغایرت‌ها با تفکیک تصمیم / سند / قرارداد / Runtime (سند طراحی §۲)
- [x] طراحی مدل License Subject و Entitlement (§۳)
- [x] تفاوت Dedicated و Cloud به‌صورت Policy صریح (§۴)
- [x] طراحی قرارداد Payload و سازگاری نسخه‌ها (§۵، §۶)
- [x] طرح Schema و Migration بدون جدول موازی (§۷)
- [x] ADR جدید D-137 با حفظ تاریخچهٔ تصمیم‌های قبلی
- [x] آزمون‌های قراردادی که رفتار فعلی لازم برای قواعد جدید را قفل می‌کنند
- [x] بدون تغییر Runtime Gate و رفتار دسترسی کاربران

## خلاصه تغییرات
- سند طراحی جدید، ADR D-137، تصمیم‌های OD-30..OD-33 (وضعیت فعلی: OD-30/31/32 `Accepted`؛ OD-33 `NeedsApproval`؛ OD-34 و OD-35 بعداً افزوده و باز)، ردیف INDEX و یادداشت‌های افزودنی در `LICENSING.md` و `LICENSING_DATA_MODEL.md` (بدون حذف متن قبلی).
- فایل آزمون `CommercialModelInvariantTests.cs` با ۱۰ متد (۱۴ مورد اجرایی).

## فایل‌های مهم تغییرکرده
- `docs/LICENSING_SUBJECT_ENTITLEMENT_DESIGN.md` — طراحی کامل (جدید)
- `docs/DECISIONS.md` — افزودن D-137 به انتها
- `docs/LICENSING_OPEN_DECISIONS.md` — OD-30..OD-33 (و OD-34، OD-35)
- `docs/LICENSING.md`، `docs/LICENSING_DATA_MODEL.md`، `docs/INDEX.md` — یادداشت و ارجاع افزودنی
- `tests/Licensing.Contracts.Tests/CommercialModelInvariantTests.cs` — آزمون قراردادی (جدید)

## تصمیم‌های فنی
- قواعد کسب‌وکار `Accepted` (دستور صریح مالک)؛ پیاده‌سازی Payload v3، Schema و Runtime همچنان NotImplemented.
- اصلاح مدل: entitlement خریداری‌شده در `subjects[]` نگهداری می‌شود؛ `companyEntitlements[]` فقط تخصیص زیرمجموعهٔ آن به Company واقعی است. Subject حقیقی بدون Company می‌تواند خرید معتبر داشته باشد و بعداً با Amendment امضاشده تخصیص دهد؛ Company صوری ساخته نمی‌شود.
- Dedicated فقط perpetual است؛ پایان پشتیبانی/Update مستقل هر ماژول نرم‌افزار را قفل نمی‌کند. Cloud فقط term است؛ `accessUntilUtc` هر ماژول مستقل اعمال می‌شود.
- فقط یک جدول جدید Vendor پیش‌بینی می‌شود؛ `CompanyEntitlementsDraftJson`، `VendorInstallation.DeploymentType` و Amendment موجود بازاستفاده می‌شوند. نیاز به Migration Customer تا بررسی resolver v3 قطعی فرض نمی‌شود.
- **انحراف مستند ثبت‌شده (G8):** ارجاع «D-094» برای قید «Trade شرکت‌محور» در کد/UI نادرست است؛ مبنا D-059 و قرارداد v2 است. اصلاح نشد.
- **اصلاحیهٔ بازبینی PR #906:** مدل اولیه حق خرید را فقط در `companyEntitlements` قرار می‌داد و خرید شخص حقیقی بدون Company را فقط ظاهراً پشتیبانی می‌کرد. این نقص با تفکیک entitlement Subject از allocation شرکت اصلاح شد؛ OD-30 و OD-32 نیز طبق تصمیم‌های موجود مالک Accepted شدند.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `dotnet test tests/Licensing.Contracts.Tests -c Release` پیش از تغییر | موفق | ۲۳۲ اجرا، ۲۳۲ موفق، ۰ شکست |
| `dotnet test tests/Licensing.Contracts.Tests -c Release` پس از تغییر | موفق | ۲۴۶ اجرا، ۲۴۶ موفق، ۰ شکست، ۰ رد‌شده (۱۴ مورد جدید) |
| جهش موقت در `EntitlementPolicyEngine.ResolveCompany` (تطبیق پیشوندی) | ۳ آزمون شکست خورد؛ منبع به حالت اول برگشت | شاهد اینکه آزمون‌های جدید پوچ نیستند |
| `python3 scripts/check_static_assets.py` | موفق | کد خروج 0؛ خروجی: `PASS: no remote CDN asset references found in application-owned pages, CSS, or JS.` |
| `git diff --check` | موفق | کد خروج 0 |
| `dotnet build Template.sln` و `dotnet test Template.sln` کامل | **اجرا نشد** | فقط پروژهٔ آزمون قرارداد تغییر کرد؛ Build/Test کامل و SQL Server را CI همین PR انجام می‌دهد |
| ClientApp (`npm ci`، `typecheck`، `test`، `build`) | **اجرا نشد** | هیچ فایل کلاینت تغییر نکرد |
| آزمون‌های SQL Server / E2E | **اجرا نشد** | Schema و Runtime تغییر نکرد |
| بازبین مستقل (Subagent) | **انجام نشد** | بازبینی diff توسط خود Lead انجام شد؛ بازبینی مستقل برای PR کد (v3) توصیه می‌شود |

## امنیت، داده و سازگاری
- هیچ Schema، Migration، Backfill، API، Runtime یا داده‌ای تغییر نکرد؛ هیچ Subject به داده قدیمی نگاشت نشد.
- طرح v3 هیچ داده شخصی (نام، شناسهٔ ملی، کد ملی) را وارد Payload نمی‌کند.
- Envelope v3 روی نصب قدیمی fail-closed رد می‌شود؛ ترتیب Rollout (سند §۶) اجباری است.

## ریسک‌ها و کارهای باقی‌مانده (PR دوم به بعد)
- ترتیب هشت‌گامی مصوب (جایگزین فهرست سه‌PRی قبلی): (۱) Customer v3 Parser/Validator در `Licensing.Contracts` پشت فلگ خاموش (آزمون `PayloadFormatVersion3_IsNotSupportedYet...` همراه آن به‌روز شود؛ هماهنگ با `maxConcurrentSessions` در D-133)؛ (۲) Subject/Company Resolver و تعیین نیاز به Migration Customer؛ (۳) Module/Feature Runtime Enforcement؛ (۴) آزمون Dedicated/Cloud، تمدید و انقضا؛ (۵) انتشار و تأیید readiness هر Installation؛ (۶) Vendor v3 Builder/Amendment پشت Gate دوکلیدی و Migration `VendorLicenseSubjects`؛ (۷) E2E در Staging با مسیر صدور کنترل‌شدهٔ Staging و تأیید مالک؛ (۸) باز شدن Gate در Production. صدور v3 در Production پیش از گام ۷ ممنوع است.
- OD-30 و OD-32 طبق اصلاحیهٔ D-137 Accepted هستند؛ OD-31 `Accepted` است (تصمیم مالک)؛ فقط طراحی/پیاده‌سازی `AccountingScope` در Core `NotImplemented` و نیازمند ADR و ممیزی S3-0 است؛ OD-33 انتقال/تغییر Subject را باز نگه می‌دارد.
- PR کوچک جدا برای اصلاح ارجاع D-094 در کد/UI.
- شمارهٔ D-137 از انتهای `DECISIONS.md` در `main@2676ca6` گرفته شد؛ اگر PR دیگری هم‌زمان ADR اضافه کرده باشد، پیش از ادغام شماره بازبینی شود.

## شناسه‌های Git
- Branch اصلاحیه: `fix/license-subject-entitlement-model` (برای fast-forward به شاخهٔ PR #906 آماده شده است)
- Commit: در گزارش نهایی PR
- Pull Request: در گزارش نهایی


## اصلاحیهٔ بازبینی PR #906 (2026-12-07)

- مدل قبلی که subjects[] فقط هویت داشت و حق خرید در companyEntitlements[] باقی می‌ماند، رد شد؛ این مدل خرید Subject بدون Company را عملاً بی‌اثر می‌کرد.
- قرارداد هدف اکنون خرید را در subjects[].modules/features/moduleTerms و تخصیص را در companyEntitlements[].modules/features نگه می‌دارد.
- اعتبارسنجی باید تخصیص را زیرمجموعهٔ entitlement همان Subject ثابت کند؛ بدون تخصیص، عملیات Company-scoped ممنوع است.
- OD-30 و OD-32 با تصمیم‌های موجود مالک Accepted شدند؛ OD-31 `Accepted` است؛ فقط پیاده‌سازی Scope در Core `NotImplemented` است؛ OD-33 انتقال Subject باز است.
- هیچ Runtime، Migration یا Gate عملیاتی تغییر نکرده و v3 صادر نمی‌شود.
- اصلاح ترتیب Rollout: Customer باید قبل از بازشدن Gate Vendor، Parser/Validator و Enforcement واقعی Module/Feature را مستقر و در Staging تأیید کند؛ صدور v3 در Production پیش از آن ممنوع است (صدور کنترل‌شدهٔ Staging برای E2E استثنا است).

## یکپارچه‌سازی شاخهٔ PR و شاخهٔ follow-up (2026-12-07)
- **ورودی‌ها:** PR `0b1b722` و follow-up `3858ee8` (حفظ هر دو شاخه؛ بدون force-push).
- **تصمیم‌های مالک ثبت‌شده:** B10/OD-31 `Accepted`؛ `AccountingScope` فقط طراحی؛ Trade شرکت‌محور؛ OD-30/OD-32 `Accepted` (حفظ)؛ OD-33 `NeedsApproval`؛ OD-34 و OD-35 باز.
- **منتقل‌شده از follow-up:** §۳.۱ AccountingScope، §۵.۱ Amendment، قواعد تناظر، GAP-S1، فهرست D-094 (فقط ثبت برای PR مستقل)، کامنت آزمون. **منتقل نشد:** سقف استخر مقداری (حدس بود؛ شد OD-35)، فرض `finance` برای Individual، تنزل OD-32.
- **اصلاح‌شده در شاخهٔ PR:** تناقض «شخص حقیقی بدون عملیات تا تخصیص Company»، مثال `accessUntilUtc: null` در Dedicated، ادعای ابرمجموعه، ادعای «بدون Migration Customer»، Rollout به ترتیب هشت‌گامی.
- **بدون تغییر:** Runtime، Schema، Migration، API، Gate.
