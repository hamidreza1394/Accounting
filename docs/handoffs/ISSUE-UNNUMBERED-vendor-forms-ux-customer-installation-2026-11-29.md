# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-forms-ux-customer-installation

- **Issue:** `UNNUMBERED` (مأموریت UX/UI فرم‌های تجاری Vendor؛ فایل‌های مالکیت‌شدهٔ این تحویل: CustomerForm و InstallationForm)
- **Agent/مسئول:** Arena Agent (LMArena)
- **تاریخ:** 2026-11-29
- **وضعیت:** انجام‌شده (بدون ادعای Merge؛ PR باز است)

## هدف و معیارهای پذیرش
- [x] ارتقای واقعی کیفیت دو فرم مشتری و نصب به سطح نرم‌افزار تجاری/سازمانی (فارسی RTL، shadcn/Tailwind موجود)، نه زیباسازی سطحی
- [x] حفظ کامل قراردادهای API، Antiforgery، RowVersion، Permission Checks، اعتبارسنجی سمت سرور و نگاشت خطاهای موجود
- [x] نمایش واضح الزامی‌ها، راهنمای فیلدها، حالت‌های Loading/Saving، جلوگیری از ارسال دوباره و پیام موفق/خطا
- [x] دسترس‌پذیری (aria-describedby، aria-busy، نقش‌های ARIA، حفظ native constraint validation بدون novalidate)
- [x] تست‌های واقعی اجراشده؛ هیچ ادعایی بدون اجرا ثبت نشده است

## خلاصه تغییرات
- بخش‌بندی سازمانی با fieldset/legend و توضیح کاربردی هر بخش در هر دو فرم.
- Callout کهربایی مرز کنترل‌پلین: این فرم‌ها فقط رکورد تجاری Vendor را می‌سازند و هیچ تغییری در دیتابیس حسابداری مشتری ایجاد نمی‌کنند؛ Provisioning مسیر مستقل خود را دارد (هم‌راستا با مرز دادهٔ ثبت‌شده در `Vendor/README.md`).
- حالت ویرایش نصب: نمایش فقط‌خواندنی وضعیت با واژگان مشترک فهرست نصب‌ها و یادداشت صریح اینکه تغییر وضعیت فقط از گردش تأیید فهرست انجام می‌شود؛ payload هرگز status نمی‌فرستد.
- Saving: Spinner در دکمهٔ ارسال + `aria-busy` روی فرم + Guard موجود جلوگیری از Mutation دوم.
- خطاها با آیکون AlertCircle و نگاشت دقیق کدهای خطای سرور (401/403/400/409/429/5xx) بدون افشای جزئیات داخلی.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Web/src/CustomerForm.tsx` — ارتقای UX/UI با حفظ قرارداد کامل (POST/PUT، rowVersion فقط در ویرایش، جریان antiforgery)
- `Vendor/Vendor.Web/src/InstallationForm.tsx` — ارتقای UX/UI با حفظ رفتار (customerId فقط در ایجاد، هرگز status، صفحه‌بندی مشتریان، گیت مجوز)
- `Vendor/Vendor.Web/src/CustomerForm.test.tsx` — ۶ تست اصلی عیناً حفظ شده + ۶ تست جدید (قرارداد، خطاها، double-submit، حفظ داده در ویرایش، a11y)
- `Vendor/Vendor.Web/src/InstallationForm.test.tsx` — ۴ تست اصلی عیناً حفظ شده + ۸ تست جدید شامل regression «status هرگز در payload فرستاده نمی‌شود»

## تصمیم‌های فنی
- تصمیم معماری جدیدی گرفته نشد. نشانگر الزامی به‌صورت sibling با `aria-hidden` کنار label رندر شد تا accessible name و کوئری‌های دقیق `getByLabelText` تست‌های موجود دست‌نخورده بماند.
- خروجی Build عمداً Commit نشده است: PR #812 هنوز در حال بازتولید دارایی‌های `wwwroot` است و Bundle باید پس از تثبیت آن PR بازسازی شود (طبق هماهنگی مأموریت، تغییر `wwwroot` در این PR ممنوع است).
- ورودی WORK_LOG در همین PR ثبت نشد (فایل 818KB است و چهار PR باز دیگر نیز به آن append می‌کنند؛ برای اجتناب از تعارض، متن آمادهٔ ورودی در توضیحات PR ارائه شده است) — انحراف مستندشده از AGENTS.md §5.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `npm ci` (Vendor/Vendor.Web، Node v24.22.3) | موفق | نصب کامل از lockfile؛ ۴ آسیب‌پذیری moderate از قبل موجود (audit) |
| `npm run typecheck` | موفق | `tsc --noEmit` خروج 0 |
| `npm test` | موفق | ۹۷/۹۷ تست در ۱۰ فایل (۱۰.۶۶s)؛ هشدار act() از قبل موجود در ContractForm.test.tsx |
| `npm run build` | موفق | typecheck + vite build در 431ms؛ خروجی فقط به‌صورت محلی بررسی شد و Commit نشد |
| اثبات نسبت Build با Source | موفق | بازگرداندن فقط ۴ فایل فرم، خروجی Build را دقیقاً با باندل پایه یکسان می‌کند؛ پس کل دلتای خروجی فقط ناشی از همین ۴ فایل است |
| `git diff --check` | موفق | بدون خطای whitespace |
| Secret Scan روی Diff | تمیز | فقط fixtureهای تست (csrf-*) در کد تست وجود دارد؛ هیچ Secret واقعی |
| dotnet build / dotnet test | اجرا نشده | بدون تغییر سمت سرور؛ در محیط اجرا SDK در دسترس نبود و مرز مأموریت فقط Vendor.Web است |

## امنیت، داده و سازگاری
- هیچ Endpoint، متد HTTP، شکل payload، جریان antiforgery، گیت مجوز یا اعتبارسنجی native حذف یا تضعیف نشده است (تست‌های قرارداد عیناً این را قفل می‌کنند).
- پیام‌های خطا کدهای سرور را نگاشت می‌کنند و جزئیات داخلی/trace را نمایش نمی‌دهند.
- بدون `Server/**`، بدون Customer و Migrationهای آن، بدون Secret/Connection String، بدون وابستگی یا فونت/CDN جدید.

## ریسک‌ها و کارهای باقی‌مانده
- Bundle سروِش‌شدهٔ `wwwroot` تا بازسازی پس از تثبیت #812 با Source هم‌خوان نخواهد بود (اثبات: دو بازسازی محلی با ابزار یکسان).
- `dotnet`/SQL Server/مرورگر واقعی در محیط اجرا در دسترس نبود؛ بازبینی بصری زنده اجرا نشده و به‌جای آن تست‌های jsdom رفتاری ارائه شده است.
- CI نهایی این PR باید روی HEAD پس از push تأیید شود؛ پیش از سبز شدن هیچ ادعای CI ثبت نمی‌شود.

## شناسه‌های Git
- Branch: `lmarena/vendor-customer-installation-forms` (از `main@150a27a409b2b4e051e5a2b0332867daf4190953`)
- Commits: `54e8b78` (CustomerForm)، `99b363a` (InstallationForm)، `50cadf7` (تست مشتری)، `4d8da49` (تست نصب)، + Commit مستندات
- Pull Request: لینک در توضیحات گزارش مأموریت؛ Merge نمی‌شود.
