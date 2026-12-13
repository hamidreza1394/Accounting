# تحویل وظیفه — ISSUE-967-fixed-workspace-header-scroll

- **Issue:** https://github.com/hamidreza1394/Accounting/issues/967
- **Agent/مسئول:** ChatGPT
- **تاریخ:** 2026-12-12
- **وضعیت:** پیاده‌سازی اولیه؛ منتظر CI و بررسی مرورگر واقعی

## هدف و معیارهای پذیرش
- [x] Header و Workspace Tab Strip خارج از ناحیه اسکرول محتوای اصلی قرار گیرند.
- [x] فقط ناحیه محتوای اصلی اسکرول عمودی داشته باشد.
- [x] Sidebar دسکتاپ در ارتفاع ناحیه کاری باقی بماند و منوی آن اسکرول داخلی داشته باشد.
- [x] Drawer موبایل همچنان با ارتفاع واقعی هدر باز شود.
- [x] بازیابی اسکرول تب‌ها با scroll container جدید سازگار شود.
- [x] تست ساختاری برای جدایی Header از ناحیه اسکرول اضافه شود.
- [ ] typecheck، تست‌ها، build و check:offline در CI سبز شوند.
- [ ] رفتار در مرورگر واقعی در اندازه‌های دسکتاپ، تبلت و موبایل بررسی شود.

## خلاصه تغییرات
- قاب اصلی workspace به flex column تمام‌ارتفاع viewport تبدیل شد.
- Header و Tab Strip در ردیف‌های ثابت قاب باقی می‌مانند؛ body ارتفاع باقیمانده را می‌گیرد و overflow آن بسته است.
- ناحیه main به scroll container مستقل تبدیل شد.
- بازیابی موقعیت تب از window.scrollY به main.scrollTop تغییر کرد؛ fallback برای خارج از shell حفظ شد.
- هیچ API، منطق دامنه، دیتابیس، Migration یا تنظیمات لایسنس تغییر نکرد.

## فایل‌های مهم تغییرکرده
- `ClientApp/src/components/AppShell.tsx` — کلاس layout viewport به ریشه shell افزوده شد.
- `ClientApp/src/components/AppShell.test.tsx` — تست ساختاری Header و scroll body.
- `ClientApp/src/components/shell/WorkspaceTabs.tsx` — ثبت و بازیابی موقعیت اسکرول از scroll container.
- `ClientApp/src/styles/index.css` — قوانین viewport layout، اسکرول محتوا و sidebar.
- `docs/WORK_LOG.md` — ثبت تاریخچه وظیفه.
- `docs/handoffs/ISSUE-967-fixed-workspace-header-scroll.md` — این گزارش.

## تصمیم‌های فنی
- به‌جای اتکا به sticky در سندی که scroll owner آن مبهم است، یک scroll owner مشخص برای محتوای اصلی تعریف شد.
- Header و Tab Strip در flow پوسته باقی می‌مانند و با اسکرول محتوای صفحه جابه‌جا نمی‌شوند.
- اسکرول داخلی Sidebar از قبل وجود داشت و حفظ شد؛ drawer موبایل همچنان fixed است.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| بررسی ساختار و CSS موجود | بررسی شد | GitHub main در SHA مبنا خوانده شد |
| تست AppShell جدید | نوشته شد؛ اجرا نشده | منتظر CI |
| `npm run typecheck` | اجرا نشده | در این محیط runner محلی مخزن در دسترس نبود |
| `npm test` | اجرا نشده | منتظر GitHub Actions |
| `npm run build` | اجرا نشده | منتظر GitHub Actions |
| `npm run check:offline` | اجرا نشده | منتظر GitHub Actions |
| مرورگر واقعی / screenshots | اجرا نشده | باید پس از CI بررسی شود |

## امنیت، داده و سازگاری
- بدون تغییر API، احراز هویت، مجوزها، داده یا Migration.
- بدون وابستگی جدید و بدون دارایی CDN.
- رفتار scroll restoration و navigation باید در CI/browser QA تأیید شود.

## ریسک‌ها و کارهای باقی‌مانده
- چون scroll container از window به main منتقل شده، همه مسیرهای tab activation و restore باید در تست واقعی مرورگر بررسی شوند.
- اندازه ارتفاع هدر در breakpoints با ResizeObserver فعلی حفظ شده؛ نیاز به تأیید بصری دارد.
- PR تا سبزشدن CI و مرورگر QA Draft باقی بماند.

## شناسه‌های Git
- Branch: `fix/ui-fixed-workspace-header-scroll`
- Commit: در زمان ایجاد handoff تعیین می‌شود.
- Pull Request: در زمان ایجاد ثبت می‌شود.
