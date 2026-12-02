# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-completion-master-plan

- **Issue:** UNNUMBERED (سند مأموریت تکمیل Vendor — بدون Issue اختصاصی؛ شماره جعلی نساخته شد)
- **Agent/مسئول:** Senior Engineering Agent (مأموریت تکمیل Vendor فرانو)
- **تاریخ:** 2026-12-02
- **وضعیت:** انجام‌شده (فقط مستندات)

## هدف و معیارهای پذیرش
- [x] سند `docs/VENDOR_COMPLETION_MASTER_PLAN.md` با: وضعیت فعلی، قابلیت‌های تکمیل‌شده، کارهای باقی‌مانده، وابستگی‌ها، ریسک‌ها، مراحل اجرا و معیار پذیرش هر مرحله.
- [x] بررسی همهٔ Issueهای مشخص‌شدهٔ مأموریت (#107، #214، #228، #235، #236، #391، #392، #393، #394، #396، #401) و PRهای باز/ادغام‌شدهٔ مرتبط.
- [x] ثبت شواهد واقعی Build/Test/Publish روی main@fbdf9a2e (بدون ادعای جعلی؛ شکست‌های محیطی با منشأ مستند شدند).
- [x] ثبت مرز تلاقی با PR باز #853 تا هیچ مرحله‌ای کارهای آن را دوباره‌سازی نکند.

## خلاصه تغییرات
- افزودن `docs/VENDOR_COMPLETION_MASTER_PLAN.md` (سند Master Plan مرحلهٔ صفر).
- افزودن این handoff، یک ردیف در `docs/INDEX.md` و یک ورودی در `docs/WORK_LOG.md`.
- هیچ کد، Schema، Migration، API یا UI تغییر نکرد.

## فایل‌های مهم تغییرکرده
- `docs/VENDOR_COMPLETION_MASTER_PLAN.md` — سند جدید.
- `docs/INDEX.md` — ردیف ثبت سند جدید.
- `docs/WORK_LOG.md` — ورودی تاریخ‌دار در انتهای سابقه (سابقهٔ قبلی دست نخورد).

## تصمیم‌های فنی
- تصمیم معماری جدیدی گرفته نشد؛ سند فقط وضعیت واقعی کد در main و Issueها/PRها را مستند می‌کند.
- بازکردن Gate صدور Provisioning v5 (`CustomerConsumerReady=false` + پیکربندی پیش‌فرض خاموش) به تصمیم مالک ارجاع شد و در این مأموریت باز نمی‌شود.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `dotnet restore Vendor.sln` | موفق | بدون خطا |
| `dotnet build Vendor.sln --no-restore -c Release` | موفق | 0 Error؛ 2139 Warning عمدتاً CA1861/IDE در Migrationهای تولیدی |
| `dotnet test Vendor.sln --no-build -c Release` (بدون env) | 14 شکست محیطی | همگی `InvalidOperationException: Vendor persistence is not configured…FARANO_VENDOR_ConnectionStrings__VendorDb`؛ در CI تنظیم می‌شود |
| همان تست با env هم‌ارز CI | موفق | **761 کل → 631 موفق، 130 Skip گیت‌دار SQL Server/Windows/PKCS#11، 0 شکست** |
| `npm ci && npm test` در Vendor/Vendor.Web | موفق | 18 فایل، 152/152 |
| `dotnet publish Vendor.Host -c Release` | موفق | خروجی بدون فایل `.pfx/.key` |
| `python3 scripts/check_static_assets.py` | اجرا نشده | متعلق به ClientApp اصلی است نه Vendor.Web |
| تست‌های SQL Server/E2E | اجرا نشده در این محیط | Docker در sandbox نیست؛ مرجع = CI مخزن (سبز) |

## امنیت، داده و سازگاری
- فقط مستندات؛ اثر امنیتی ندارد. هیچ Secret/Token/کلید در مخزن یا Log ثبت نشد. هیچ تغییر `Server/**` یا Migration مشتری انجام نشد. Gate v5 دست نخورد.

## ریسک‌ها و کارهای باقی‌مانده
- تداخل بالقوه با PR باز #853 (۹ فایل Host، ۴۰ فایل Web، سندهای مشترک) — در بخش ۶ سند ثبت شد.
- موارد Operational Pending (Key Ceremony، دو میزبان، Audit Sink واقعی، اجرای Migration مشتری، Recovery Drill) در سند فهرست شدند؛ این مأموریت آن‌ها را اجرا نمی‌کند.

## شناسه‌های Git
- Branch: `docs/vendor-completion-master-plan`
- Commit: ثبت پس از Push (در PR درج می‌شود)
- Pull Request: پیوند در WORK_LOG و توضیحات PR
