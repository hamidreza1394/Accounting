# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-ui-shell-standard

- **Issue:** UNNUMBERED (مأموریت استانداردسازی UI Vendor؛ PR-A)
- **Agent/مسئول:** Claude
- **تاریخ:** 2026-12-06
- **وضعیت:** انجام‌شده (منتظر CI و بازبینی)

## هدف و معیارهای پذیرش
- [x] Header اصلی ثابت، جمع‌وجور و غیرمتحرک هنگام Scroll
- [x] Sidebar قابل جمع‌شدن/بازشدن در دسکتاپ و تبلت؛ کشوی موبایل بدون تغییر رفتار
- [x] عدم Horizontal Overflow در ۱۹۲۰×۱۰۸۰، ۱۳۶۶×۷۶۸، ۱۰۲۴×۷۶۸، ۷۶۸×۱۰۲۴، ۳۹۰×۸۴۴
- [x] بدون تغییر در فایل‌های PR #898/#899

## خلاصه تغییرات
- `.topbar` sticky با ارتفاع ۶۴px (موبایل ۶۰px)؛ `.workspace` با متغیرهای `--sidebar-w` (۲۵۸/۷۲px) و `--topbar-h`.
- دکمهٔ جمع‌کردن نوار کناری در Header (فقط ≥۸۲۱px) با `aria-expanded` و `aria-controls`.
- برچسب منو در `span.nav-label`؛ در حالت جمع‌شده با CSS پنهان و `title` تنظیم می‌شود.
- انتخاب کاربر در `localStorage` (`vendor.nav.collapsed`)، همه دسترسی‌ها با `try/catch`.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Web/src/App.tsx` — state جمع‌شدن، markup دکمه و برچسب‌ها
- `Vendor/Vendor.Web/src/styles/index.css` — sticky، متغیرها، حالت جمع‌شده، قواعد موبایل
- `Vendor/Vendor.Web/src/App.test.tsx` — تست جدید جمع‌شدن/ماندگاری/نام قابل‌دسترس
- `docs/WORK_LOG.md` و این فایل

## تصمیم‌های فنی
- تصمیم معماری جدیدی گرفته نشد. اسکرول روی `body` ماند و Header با `sticky` ثابت شد (ریسک کمتر از تبدیل به ظرف اسکرول مستقل). `localStorage` فقط برای ترجیح نمایش غیرحساس است (قاعدهٔ «بدون توکن/داده حساس در Local Storage» رعایت شد).
- خروجی build در `Vendor/Vendor.Host/wwwroot` در این PR Commit نشد؛ CI خودش build می‌کند و hashهای تولیدی بین PRها Conflict می‌سازند.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `npm ci` در `Vendor/Vendor.Web` | موفق | |
| `npm run typecheck` | موفق | |
| `npx vitest run` | موفق | ۲۸ فایل، ۳۲۹ تست (۳۲۸ پایه + ۱ جدید) |
| `npm run build` | موفق | |
| `node --test tests/vendor-ui/*.test.mjs` | موفق | ۲۹ + ۳۵ + ۲ |
| بودجهٔ Asset (CSS ≤ ۲۰KiB gzip، JS ≤ ۱۰۰KiB gzip) | موفق | هر سه CSS با هم ۱۹٬۶۴۷ بایت؛ JS اصلی ۹۴٬۸۵۶ بایت (CI هر فایل را جدا می‌سنجد) |
| Visual QA (Chrome + Playwright، API ماک‌شده) | موفق | ۵ اندازه؛ `topbar.top=0` پس از اسکرول؛ بدون Overflow. یک خطای هم‌پوشانی دکمه/عنوان در QA یافت و اصلاح شد |
| `dotnet build/test`، SQL Server، E2E Vendor.Host | **اجرا نشد** | `dotnet` در محیط نیست؛ تغییر فقط Frontend است |

## امنیت، داده و سازگاری
- بدون تغییر در احراز هویت، مجوزها، API، دیتابیس یا Migration. UI مرز امنیتی نیست؛ منو همچنان از `permissions` سمت سرور مشتق می‌شود.

## ریسک‌ها و کارهای باقی‌مانده
- Visual QA با API ماک‌شده انجام شد، نه Vendor.Host واقعی. صفحات فرم هنوز بررسی بصری نشده‌اند (PR-G).
- پیش‌نیاز بعدی: PR-B (Wizard/Stepper/Footer ثابت) و PR-C مؤلفه‌های جدید می‌سازند؛ اتصال به `CustomerSetupWizard`/`LicenseForm` پس از تثبیت #898.

## شناسه‌های Git
- Branch: `feat/vendor-ui-shell-standard`
- Base: `main@1b551b455997f47ea29729b6eb29e9ce73dfb9c0`
