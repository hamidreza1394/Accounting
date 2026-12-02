# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-completion-master-plan

- **Issue:** UNNUMBERED (مأموریت تکمیل Vendor فرانو — مرحلهٔ صفر؛ مرتبط با #107، #214، #228، #235، #236، #391، #392، #393، #394، #396، #401)
- **Agent/مسئول:** Senior Engineering Agent (مأموریت Vendor)
- **تاریخ:** 2026-12-02
- **وضعیت:** انجام‌شده (فقط مستندات)

## هدف و معیارهای پذیرش
- [ ] سند وضعیت `docs/VENDOR_COMPLETION_MASTER_PLAN.md` ایجاد شود شامل: وضعیت فعلی، قابلیت‌های تکمیل‌شده، کارهای باقی‌مانده، وابستگی‌ها، ریسک‌ها، مراحل اجرا و معیار پذیرش هر مرحله.
- [ ] همهٔ Issueهای مشخص‌شدهٔ مأموریت (#107، #214، #228، #235، #236، #391، #392، #393، #394، #396، #401) بررسی و وضعیت دقیق هرکدام ثبت شود.
- [ ] Baseline واقعی Build/Test/Publish ثبت شود.
- [ ] هیچ ادعای «Verified» بدون اجرای واقعی ثبت نشود (D-030).

## خلاصه تغییرات
- افزودن `docs/VENDOR_COMPLETION_MASTER_PLAN.md`: ماتریس قابلیت‌ها با شاهد PR/Issue، نقشهٔ مراحل ۰–۱۴ مأموریت، ریسک‌ها، محدودیت‌های محیطی و اصول ثابت.
- ثبت در `docs/INDEX.md` و ورودی در `docs/WORK_LOG.md`.
- هیچ کد، Schema، Migration، API یا UI تغییر نکرد.

## فایل‌های مهم تغییرکرده
- `docs/VENDOR_COMPLETION_MASTER_PLAN.md` — سند جدید (خروجی مرحله صفر).
- `docs/INDEX.md` — ردیف ثبت سند.
- `docs/WORK_LOG.md` — ورودی تاریخ‌دار در انتهای سابقه.

## تصمیم‌های فنی
- تصمیم معماری جدیدی گرفته نشد؛ سند فقط وضعیت واقعی کد در `main@fbdf9a2e` و Issueها/PRهای مرتبط را مستند می‌کند.
- فعال‌سازی Gate صدور Provisioning v5 به تصمیم مالک ارجاع شد و در مأموریت باز نمی‌شود.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `dotnet restore Vendor.sln` | موفق | بدون خطا |
| `dotnet build Vendor.sln --no-restore -c Release` | موفق | 0 Error؛ 2139 Warning عمدتاً CA/IDE در فایل‌های Migration تولیدی |
| `dotnet test Vendor.sln --no-build -c Release` | موفق (هم‌ارز CI) | 761 کل → 631 موفق، 130 Skip گیت‌دار SQL Server، 0 شکست — با `FARANO_VENDOR_ConnectionStrings__VendorDb` آزمایشی و بدون `FARANO_REQUIRE_*` |
| همان تست بدون متغیرهای محیطی | 15 شکست HTTP (500 به‌جای 401/404) | رفتار مورد انتظار در محیط بدون SQL Server؛ در CI با container پوشش داده می‌شود؛ مستند در بخش ۳ و ۷ سند |
| `npm ci && npm test` در `Vendor/Vendor.Web` | موفق | 18 فایل، 152 تست |
| `dotnet publish Vendor.Host -c Release` | موفق | خروجی بدون فایل `.pfx/.key` |
| `python3 scripts/check_static_assets.py` | اجرا نشده | مرتبط با ClientApp اصلی است، نه Vendor.Web؛ در مراحل UI اجرا می‌شود |
| تست‌های SQL Server/E2E | اجرا نشده در این محیط | Docker در sandbox در دسترس نیست؛ مرجع = CI مخزن (سبز روی main) |

## امنیت، داده و سازگاری
- تغییر فقط مستندات است؛ اثر امنیتی ندارد. هیچ Secret/Token/کلیدی ساخته یا ثبت نشد. هیچ Migration مشتری یا `Server/**` تغییر نکرد.

## ریسک‌ها و کارهای باقی‌مانده
- تداخل بالقوه با PR باز #853؛ مراحل بعدی باید پس از merge آن روی Base جدید ادامه یابند.
- موارد Operational Pending (Key Ceremony، دو میزبان، Audit Sink واقعی، اجرای Migration مشتری، Recovery Drill) در سند فهرست شدند؛ این مأموریت آن‌ها را اجرا نمی‌کند.

## شناسه‌های Git
- Branch: `docs/vendor-completion-master-plan`
- Commit: (پس از Push ثبت می‌شود)
- Pull Request: (پس از ایجاد PR ثبت می‌شود)
