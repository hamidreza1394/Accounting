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
- سند طراحی جدید، ADR D-137، چهار تصمیم باز OD-30..OD-33، ردیف INDEX و یادداشت‌های افزودنی در `LICENSING.md` و `LICENSING_DATA_MODEL.md` (بدون حذف متن قبلی).
- فایل آزمون `CommercialModelInvariantTests.cs` با ۱۰ متد (۱۴ مورد اجرایی).

## فایل‌های مهم تغییرکرده
- `docs/LICENSING_SUBJECT_ENTITLEMENT_DESIGN.md` — طراحی کامل (جدید)
- `docs/DECISIONS.md` — افزودن D-137 به انتها
- `docs/LICENSING_OPEN_DECISIONS.md` — OD-30..OD-33
- `docs/LICENSING.md`، `docs/LICENSING_DATA_MODEL.md`، `docs/INDEX.md` — یادداشت و ارجاع افزودنی
- `tests/Licensing.Contracts.Tests/CommercialModelInvariantTests.cs` — آزمون قراردادی (جدید)

## تصمیم‌های فنی
- قواعد کسب‌وکار `Accepted` (دستور صریح مالک)؛ قرارداد v3، Schema و Policy `Proposed`.
- Payload v3 افزایشی و ابرمجموعهٔ v2؛ بازنویسی حول Subject و دو خط محصول جدا ردّ شد (دلیل در D-137).
- فقط یک جدول جدید Vendor پیش‌بینی شد؛ `CompanyEntitlementsDraftJson`، `VendorInstallation.DeploymentType` و Amendment موجود بازاستفاده می‌شوند.
- **انحراف مستند ثبت‌شده (G8):** ارجاع «D-094» برای قید «Trade شرکت‌محور» در کد/UI نادرست است؛ مبنا D-059 و قرارداد v2 است. اصلاح نشد.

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
- PR دوم: افزودن v3 به `Licensing.Contracts` (Parser، Validator، Policy خالص) و مصرف در Customer پشت فلگ خاموش؛ به‌روزرسانی آزمون `PayloadFormatVersion3_IsNotSupportedYet...` همراه آن.
- PR سوم: صدور v3 در Vendor پشت Gate دوکلیدی و Migration `VendorLicenseSubjects`.
- PR چهارم: اتصال Runtime Gate/Module Activation به Policy.
- تأیید OD-30..OD-33 و ADR جدا برای واحد حسابداری شخص حقیقی در Core (OD-31).
- PR کوچک جدا برای اصلاح ارجاع D-094 در کد/UI.
- شمارهٔ D-137 از انتهای `DECISIONS.md` در `main@2676ca6` گرفته شد؛ اگر PR دیگری هم‌زمان ADR اضافه کرده باشد، پیش از ادغام شماره بازبینی شود.

## شناسه‌های Git
- Branch: `arena/license-subject-entitlement-model-pr1`
- Commit: در گزارش نهایی PR
- Pull Request: در گزارش نهایی

## اصلاحیهٔ 2026-12-07 (ادامهٔ PR #906؛ فقط مستندات)
- **تصمیم مالک:** شخص حقیقی بدون Company (B10، OD-31 `Accepted`)؛ مدل هدف `AccountingScope` (طراحی، `NotImplemented`)؛ OD-30 به invariant ذیل B5/B6 تبدیل شد؛ OD-34 افزوده شد؛ Trade شرکت‌محور ماند (D-059).
- **رفع بازبینی‌ها:** حق خریداری‌شده روی Subject؛ حذف fallback پشتیبانی؛ قاعدهٔ Amendment v3؛ Rollout هفت‌گامی (Enforcement Customer پیش از صدور Vendor)؛ معیار پذیرش و روش تأیید D-137؛ ثبت نتیجهٔ `check_static_assets.py`؛ جداسازی ادعای «عدم حذف داده» از آزمون‌ها.
- **ارجاع D-094:** مکان‌های نادرست در کد/UI/آزمون فهرست شد (سند طراحی §۹)؛ طبق قید PR اصلاح نشد.
- **Runtime/Schema/API/Gate:** بدون تغییر. شماره D-137: `main` همچنان `2676ca6` و آخرین ADR آن D-136 است؛ تعارضی نیست.
- **بازبینی مستقل (`architect`، فقط خواندنی):** ۵ یافتهٔ مهم و ۵ جزئی؛ همه رسیدگی شد: تعارض OD-34 با B10 (`finance` برای Individual مجاز)، سقف مقداری استخر (I1b) و ممنوعیت هر کاهش در Amendment، قاعدهٔ fail-closed Customer برای v3 بدون Enforcement فعال، شاهد OD-30، پیوست الف برای متن تاریخی نسخهٔ اول، اصلاح ادعای ابرمجموعه، `moduleTerms` کهنه، ابهام I6 و §۳.۱، و استثنای WORK_LOG در §۹. نتیجهٔ تأیید OD-30 به‌عنوان تفسیر Lead نیاز به تأیید نهایی مالک دارد.
