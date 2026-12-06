# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-form-footer-stepper

- **Issue:** UNNUMBERED (مأموریت استانداردسازی UI Vendor؛ PR-B)
- **Agent/مسئول:** Claude
- **تاریخ:** 2026-12-06
- **وضعیت:** ناقص-عمدی (بخش وابسته به #898 پس از تثبیت آن)

## هدف و معیارهای پذیرش
- [x] Footer عملیات ثابت و مشترک برای فرم‌های Customer، Contract و Installation
- [x] Footer روی آخرین فیلد قرار نمی‌گیرد؛ فضای آن رزرو می‌شود
- [x] Stepper فرم راه‌اندازی زیر Header ثابت می‌ماند، کم‌ارتفاع است و در موبایل جمع می‌شود
- [x] وضعیت خطا کنار دکمه‌های عملیات نمایش داده می‌شود
- [ ] Wizard Header و Stepper ثابت `CustomerSetupWizard` — منتظر #898

## خلاصه تغییرات
- `.fn-form-actions` به استایل مشترک منتقل شد: `position: sticky; bottom: 0`، `z-index: 10`، `safe-area-inset-bottom`، `scroll-margin` برای فیلدهای فوکوس‌شده زیر Header و Footer.
- `ContractForm`، `CustomerForm`، `InstallationForm`: ردیف دکمه‌ها به `.fn-form-actions` تبدیل شد، پیام خطا درون آن قرار گرفت و `Card` با `overflow-visible` رندر می‌شود.
- `.fn-steps` (ProvisioningSteps): `sticky` زیر `--topbar-h`، پس‌زمینهٔ مات، `scroll-margin-top` برای عنوان بخش‌ها، حالت فشردهٔ موبایل با حفظ نام قابل‌دسترس (sr-only).
- هیچ مؤلفهٔ، API، Backend، Migration یا وابستگی جدیدی افزوده نشد؛ الگوهای موجود استاندارد شدند.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Web/src/styles/index.css` — Footer مشترک و scroll-margin
- `Vendor/Vendor.Web/src/components/provisioning/provisioning.css` — Stepper ثابت (و حذف نسخهٔ محلی Footer)
- `Vendor/Vendor.Web/src/{Contract,Customer,Installation}Form.tsx` و تست‌های آن‌ها
- `docs/WORK_LOG.md` و این فایل

## تصمیم‌های فنی
- `z-index` Footer از ۲۰ به ۱۰ کاهش یافت چون با Sidebar/کشوی موبایل هم‌سطح بود و در موبایل می‌توانست روی کشو بیفتد.
- `overflow-visible` روی `Card` فرم‌ها لازم است؛ `overflow-hidden` پیش‌فرض کارت `sticky` را کاملاً از کار می‌انداخت (در QA واقعی دیده شد: Footer در ابتدای صفحه زیر fold می‌ماند).
- `:has()` برای `scroll-margin` فرم‌هایی که Footer دارند؛ پشتیبانی در مرورگرهای فعلی (Chrome/Edge/Safari/Firefox) برقرار است و در نبود آن فقط این حاشیهٔ تکمیلی اعمال نمی‌شود.
- تصمیم معماری جدید (ADR) گرفته نشد. خروجی build در `Vendor.Host/wwwroot` Commit نشد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `npm run typecheck` (Vendor.Web) | موفق | |
| `npx vitest run` | موفق | ۲۸ فایل، ۳۳۲ تست (۳۲۹ پایه + ۳ جدید) |
| `npm run build` | موفق | |
| `node --test tests/vendor-ui/*.test.mjs` | موفق | ۲۹ + ۳۵ + ۲ |
| بودجهٔ Asset | موفق | CSS gzip ۱۶٬۴۴۲/۲۰٬۴۸۰؛ JS gzip ۹۴٬۸۵۱/۱۰۲٬۴۰۰ |
| Visual QA (Chrome + Playwright، API ماک‌شده) | موفق | فرم مشتری/قرارداد/نصب: ۵ اندازه (۱۹۲۰×۱۰۸۰، ۱۳۶۶×۷۶۸، ۱۰۲۴×۷۶۸، ۷۶۸×۱۰۲۴، ۳۹۰×۸۴۴): Footer روی `bottom=vh`، آخرین فیلد پوشانده نمی‌شود، بدون Horizontal Overflow. فرم راه‌اندازی: ۳ اندازه: Stepper پس از اسکرول روی `top=Header`، ارتفاع ۸۳–۸۵px (موبایل قبل ۱۳۸px) |
| `dotnet build/test`، SQL Server، E2E Vendor.Host | **اجرا نشد** | `dotnet` در محیط نیست؛ تغییر فقط Frontend |
| Visual QA فرم لایسنس و ویزارد مشتری | **اجرا نشد** | در محدودهٔ #898 |
| Lint | **اجرا نشد** | اسکریپت `lint` در `Vendor.Web/package.json` تعریف نشده است |

## امنیت، داده و سازگاری
- بدون تغییر در احراز هویت، مجوزها، API یا دیتابیس. رفتار ارسال، `rowVersion` و ضد ارسال تکراری فرم‌ها دست‌نخورده است (تست‌های موجود پاس).

## ریسک‌ها و کارهای باقی‌مانده
- Footer فرم راه‌اندازی در موبایل تا سه ردیف می‌شود (دکمه‌های ثانویه «تازه‌سازی/بستن»)؛ الگوی قبلی ProvisioningForm است و در PR-C بازبینی می‌شود.
- Wizard Header/Stepper ثابت برای `CustomerSetupWizard` و Footer `LicenseForm` پس از تثبیت #898.
- QA با API ماک‌شده بود، نه Vendor.Host واقعی.

## شناسه‌های Git
- Branch: `feat/vendor-wizard-stepper-footer`
- Base: `main@c43d6a0693f1df5870080cddacec4db1d092ac89`
