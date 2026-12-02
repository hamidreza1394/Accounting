# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-completion-master-plan

- **Issue:** UNNUMBERED (مأموریت «تکمیل Vendor فرانو» — مرحلهٔ صفر؛ Issue اختصاصی جدا ندارد؛ Issueهای مرتبط: #107، #214، #228، #235، #236، #391، #392، #393، #394، #396، #401)
- **Agent/مسئول:** Senior Engineering Agent (مأموریت Vendor)
- **تاریخ:** 2026-12-02
- **وضعیت:** انجام‌شده (فقط مستندات + شواهد Baseline)

## هدف و معیارهای پذیرش
- [x] سند وضعیت `docs/VENDOR_COMPLETION_MASTER_PLAN.md` با وضعیت فعلی، قابلیت‌های تکمیل‌شده، کارهای باقی‌مانده، وابستگی‌ها، ریسک‌ها، مراحل اجرا و معیار پذیرش هر مرحله.
- [x] بررسی Issueهای خواسته‌شده (#107، #214، #228، #235، #236، #391، #392، #393، #394، #396، #401) و PRهای باز/ادغام‌شدهٔ مرتبط.
- [x] ثبت شواهد واقعی Build/Test/Publish روی `main@fbdf9a2e` (بخش ۳ سند).
- [x] مشخص‌کردن خط تلاقی با PR باز #853 و ممنوع‌کردن دوباره‌کاری.
- [x] ثبت موارد PendingOwnerDecision / PendingOwnerOperations به‌جای ادعای تکمیل.

## خلاصه تغییرات
- افزودن `docs/VENDOR_COMPLETION_MASTER_PLAN.md` (سند Master Plan مرحلهٔ صفر).
- افزودن این Handoff، یک ردیف در `docs/INDEX.md` و یک ورودی در `docs/WORK_LOG.md`.
- هیچ کد، Schema، Migration، API یا UI تغییر نکرد.

## فایل‌های مهم تغییرکرده
- `docs/VENDOR_COMPLETION_MASTER_PLAN.md` — سند جدید.
- `docs/INDEX.md` — ردیف سند جدید در فهرست.
- `docs/WORK_LOG.md` — ورودی تاریخ‌دار پایین سابقه.
- `docs/handoffs/ISSUE-UNNUMBERED-vendor-completion-master-plan.md` — همین فایل.

## تصمیم‌های فنی
- تصمیم معماری جدیدی گرفته نشد. ماتریس وضعیت فقط از کد در main، Issueها و PRها استخراج شد؛ بازکردن Gate v5، اجرای Migration مشتری، Key Ceremony، Audit Sink مستقل و drillهای عملیاتی به مالک ارجاع شد.

## بررسی و آزمون (واقعی، در محیط Linux بدون Docker)
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `scripts/dev/install-dotnet.sh` | موفق | SDK 10.0.404 طبق `global.json` |
| `dotnet build Vendor.sln --configuration Release` | موفق، 0 خطا | هشدارهای CA1861/IDE0011 موجود و در سند مستند شد |
| `dotnet test Vendor.sln --configuration Release` | 761 کل: 631 موفق، 130 Skip، 0 شکست | Skipها: SQL Server Integration (بدون Docker)، Windows CNG، PKCS#11/SoftHSM؛ CI همان‌ها را اجرا می‌کند |
| `npm ci && npm test` در `Vendor/Vendor.Web` | موفق، 152/152 | Vitest |
| `dotnet publish Vendor/Vendor.Host` | موفق | بدون فایل `.pfx/.p12/.key` و بدون نشانگر PRIVATE KEY |
| `git diff --check` | موفق | بدون whitespace error |
| تست‌های SQL Server/E2E | اجرا نشده در این محیط | Docker موجود نیست؛ الزام در CI با `FARANO_REQUIRE_VENDOR_SQLSERVER=1` برقرار است |

## امنیت، داده و سازگاری
- فقط مستندات؛ اثر امنیتی صفر. هیچ Secret/Token/کلید در فایل یا لاگ ثبت نشد. شمارهٔ PR/Commit بدون جعل، فقط پس از ایجاد واقعی درج می‌شود.

## ریسک‌ها و کارهای باقی‌مانده
- تداخل احتمالی PR باز #853 با main (Base قدیمی) و با هر کار موازی روی `App.tsx`/`Program.cs`/`VendorDbContext`/فرم‌ها — در سند ثبت شد.
- موارد PendingOwnerDecision و PendingOwnerOperations در بخش‌های ۴ و ۶ سند Master Plan فهرست شده‌اند.

## شناسه‌های Git
- Branch: `docs/vendor-completion-master-plan`
- Commit: به‌هنگام Push ثبت می‌شود (تک‌Commit مستندات).
- Pull Request: پیوند PR در توضیحات PR و WORK_LOG درج می‌شود.
