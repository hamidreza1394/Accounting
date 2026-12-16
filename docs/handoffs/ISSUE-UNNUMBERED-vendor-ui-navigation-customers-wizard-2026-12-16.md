# تحویل وظیفه — ارتقای ناوبری، فهرست مشتریان، تعلیق/فعال‌سازی D-109 و ویزارد راه‌اندازی Vendor

- **Issue:** `UNNUMBERED`
- **تاریخ:** 2026-12-16
- **شاخه:** `arena/c8ec3125-accounting` (بر پایهٔ `203430722659fa25cbb2c64be3b10cc9b32e4a77`)
- **وضعیت:** انجام‌شده در شاخه و آمادهٔ بررسی؛ بدون Merge؛ PR #991 دست‌نخورده باقی ماند.

## خلاصه تغییرات (فقط `Vendor/Vendor.Web` + خروجی build در `Vendor/Vendor.Host/wwwroot` + مستندات)
هیچ تغییر Backend، Migration، Schema، API یا وابستگی npm جدیدی اضافه نشد و تمام قراردادهای D-127 و D-109 و ساختار دوپنلی `LicenseSubsystemSelector` حفظ شدند.

1. **مسیریابی مرکزی و سایدبار گروه‌بندی‌شده (`src/lib/vendorRoutes.ts`، `src/App.tsx`):**
   - تعریف تک‌منبع مسیرهای واقعی موجود (`overview`، `customers`، `customerSetup`، `customerProfile`، `readiness`، `installations`، `licenses`، `contracts`، `sales`، `approvals`، `operationalCommands`، `security`، `securityOps`) بدون هیچ مسیر ساختگی.
   - همگام‌سازی Hash URL (`#/...`) با دکمه‌های Back/Forward مرورگر، deep link (مثل `#/customers/{id}` و `#/customer-setup?setupId=...`)، بقای مسیر پس از Refresh و محافظ `useUnsavedNavigationGuard` بدون حلقهٔ بی‌نهایت هنگام انصراف.
   - نادیده‌گرفتن fragmentهای غیرمسیری (مثل `#recovery=reset&...`) تا جریان بازیابی حساب دست‌نخورده بماند.
   - گروه‌بندی سایدبار در ۵ حوزهٔ کاری (داشبورد، مشتریان و راه‌اندازی، محصول و مجوزدهی، مالی و عملیات، امنیت و ممیزی)، پنهان‌سازی گروه‌های خالی بر اساس مجوز، برجسته‌سازی `customers` در زمان نمایش پروندهٔ مشتری، بستن کشوی موبایل با `Escape` و نمایش مسیر (Breadcrumb) در `topbar`.
   - پاک‌سازی Hash به `#/` هنگام خروج از حساب.

2. **بازطراحی فهرست مشتریان و گردش تعلیق/فعال‌سازی D-109 (`src/BusinessLists.tsx`، `src/components/RowActionsMenu.tsx`، `src/components/CustomerStatusDialog.tsx`، `src/CustomerProfile.tsx`):**
   - دریافت وضعیت راه‌اندازی مشتریان با حداکثر ۱ تا ۲ درخواست جمعی محدود (`GET /api/vendor/customer-setups?page=1&pageSize=100` و در صورت `hasNextPage` یک درخواست اضافه با `status=InProgress`) — بدون هیچ درخواست N+1 به ازای هر ردیف و با رفتار fail-soft هنگام ۴۰۳/۴۰۴.
   - نمایش مستقل وضعیت مشتری (`Active`/`Suspended`)، وضعیت راه‌اندازی، نوار پیشرفت واقعی (`progressPercent(verifiedSteps)`)، آخرین مرحلهٔ تأییدشده در سرور، وضعیت نرم‌افزار (`softwareStatus`) و حفظ ستون `فضای کاری (مشتق از حساب مشتری)`.
   - نوار ابزار جست‌وجو، فیلتر وضعیت مشتری، فیلتر وضعیت راه‌اندازی و مرتب‌سازی روی صفحهٔ جاری، همراه با یادداشت صادقانه هنگام `totalCount > items.length`.
   - دکمهٔ اصلی وضعیت‌محور («ادامه راه‌اندازی» / «شروع راه‌اندازی»)، دکمهٔ مستقیم «پرونده» و منوی سه‌نقطهٔ دسترس‌پذیر با کیبورد (`RowActionsMenu`) شامل ویرایش، راه‌اندازی اولیه و تعلیق/فعال‌سازی مجدد (بدون حذف مشتری).
   - دیالوگ تأیید `CustomerStatusDialog` (قابل دسترسی از فهرست مشتریان و پروندهٔ مشتری) بر پایهٔ `POST /api/vendor/approvals/status-change` و `POST /api/vendor/approvals/{id}/decision` مطابق D-109: نمایش پیامدها، گزینهٔ «ثبت در صف تأیید» یا «ثبت و تأیید نهایی»، جلوگیری از ایجاد درخواست تکراری در صورت شکست مرحلهٔ تصمیم و نمایش توضیح خطاهای ۴۰۹/۴۰۳.
   - هم‌راستاسازی پیام ثبت تغییر وضعیت نصب در `BusinessLists.tsx` و پیام ۴۰۳ در `VendorApprovals.tsx` با قرارداد تک‌اپراتور D-109.

3. **بهبود ویزارد راه‌اندازی (`src/CustomerSetupWizard.tsx`، `src/lib/customerSetup.ts`):**
   - نمایش ۵ مرحلهٔ کلان اجرایی (`SETUP_STAGES`) روی همان ۸ مرحلهٔ واقعی و تأییدشدهٔ D-127 بدون حذف هیچ دکمهٔ مرحله‌ای یا تغییر فرمول `progressPercent`.
   - تفکیک بصری و دسترس‌پذیری وضعیت مراحل (`verified`، `current`، `needs-fix`، `skipped`، `remaining`) و نمایش هشدار برگشت اعتبار مرحلهٔ حیاتی با دکمهٔ پرش مستقیم به مرحلهٔ ناقص (بدون تکرار وقتی همان پیام در خطای پایین نمایش داده می‌شود).
   - نمایش یادداشت صادقانه دربارهٔ محدودیت نگهداری درون‌حافظه‌ای پیش‌نویس‌های ذخیره‌نشده.
   - اتصال خودکار یک‌کلیک (`PUT /api/vendor/licenses/{id}` با حفظ تمام فیلدها و `RowVersion`) فقط برای لایسنس پیش‌نویس v1/v2 بدون نصبِ متصل؛ لایسنس متصل به نصب دیگر یا v3 هرگز بی‌صدا بازنویسی نمی‌شود.
   - افزودن خلاصهٔ تجاری در مرحلهٔ بازبینی و صدور (محصول، نوع/سقف شرکت، قرارداد، زیرسیستم‌ها)، لینک به «عملیات امنیتی و ممیزی» در خطای امضا و توضیح شفاف محدودیت‌های غیرقابل‌خودکارسازی (TPM/KSP/هویت سخت‌افزاری، سرویس امضا fail-closed، دروازهٔ شرکت‌محور v2/v5 و پاسخ امضاشدهٔ مشتری در مرحلهٔ ۸).

4. **پرداخت ظریف `LicenseSubsystemSelector.tsx`:**
   - حفظ دقیق چیدمان دوپنلی RTL (راست: ۶ زیرسیستم قابل انتخاب؛ چپ: ۳ جایگاه غیرتعاملی قابلیت‌های آینده)، یکسان‌سازی هدر با `bg-primary` و افزودن یادداشت صادقانه برای `payroll` (هنوز آمادهٔ Provisioning نیست) و `TRADE_IMPORT` (مطابق D-094 فقط شرکت‌محور).

## آزمون‌ها و بررسی‌های اجراشده (واقعی)
| فرمان / بررسی | نتیجه |
|---|---|
| `cd Vendor/Vendor.Web && npm run typecheck` | PASS (۰ خطا) |
| `cd Vendor/Vendor.Web && npm test` (اجرای کامل) | ۴۳۹ از ۴۴۰ پاس؛ پس از اصلاح انتخاب‌گر `findByRole('alert')` به `findByText(...)` در `CustomerStatusDialog.test.tsx` (به‌خاطر وجود دو `InlineAlert` هم‌زمان)، اجرای مجدد `npx vitest run src/components/CustomerStatusDialog.test.tsx` ۳ از ۳ پاس (مجموع ۴۴۰/۴۴۰). هشدارهای `act(...)` پیشین در تست‌های `LicenseForm`/`ContractForm`/`InstallationForm` بدون تغییر باقی ماندند. |
| `node --test tests/vendor-ui/setup-state.test.mjs tests/vendor-ui/setup-layout.test.mjs tests/vendor-ui/subsystem-catalog-contract.test.mjs` | ۶۶/۶۶ PASS |
| `cd Vendor/Vendor.Web && npm run build` | PASS (`991ms`) |
| بررسی بودجهٔ gzip در `Vendor/Vendor.Host/wwwroot/assets` | بزرگ‌ترین JS: `index-BRb-L2R3.js` برابر `96,726` بایت gzip (سقف `102,400`؛ حاشیه `5,674` بایت). بزرگ‌ترین CSS: `index-DJawB0cn.css` برابر `17,703` بایت gzip (سقف `20,480`؛ حاشیه `2,777` بایت). |
| `python3 scripts/check_static_assets.py` | PASS |
| `cd Vendor/Vendor.Web && npm audit --omit=dev --audit-level=high` | `found 0 vulnerabilities` |
| `git diff --check` | PASS |

### آزمون‌های جدید اضافه‌شده
- `src/lib/vendorRoutes.test.ts` (۴ تست)
- `src/components/CustomerStatusDialog.test.tsx` (۳ تست)
- `src/BusinessLists.customers.test.tsx` (۲ تست)
- `src/App.navigation.test.tsx` (۳ تست)
- `src/CustomerSetupWizard.stages.test.tsx` (۲ تست)

### آزمون‌های موجود به‌روزرسانی‌شده (مطابق تغییر واقعی رفتار)
- `src/App.test.tsx`: پاک‌سازی `window.history.replaceState` در `afterEach`، هم‌راستاسازی پیام نصب با D-109، و بازکردن منوی سه‌نقطه قبل از کلیک روی «ویرایش مشتری» / «تنظیم راه‌اندازی مشتری».
- `src/CustomerProfile.test.tsx`: به‌روزرسانی برچسب دکمهٔ وضعیت‌محور «شروع راه‌اندازی مشتری نمونه».

## موارد بررسی‌نشده (Not Verified در این محیط)
- `dotnet build` / `dotnet test` / SQL Server / SoftHSM2 (SDK دات‌نت و SQL Server در محیط نصب نیستند؛ در CI گیت‌هاب اجرا می‌شوند).
- بررسی تصویری و اسکرین‌شات با مرورگر واقعی / Playwright (Chromium/Chrome/Playwright در محیط نصب نیستند).

## محدودیت‌های واقعی Backend و دامنهٔ باقی‌مانده
- `GET /api/vendor/customers/` هنوز پارامترهای جست‌وجو، فیلتر وضعیت و مرتب‌سازی سراسری و فیلدهای شمارش نصب/لایسنس و آخرین فعالیت عمومی برنمی‌گرداند؛ فیلترهای فعلی روی صفحهٔ جاری اعمال می‌شوند.
- اگر تعداد کل راه‌اندازی‌ها بیش از ۱۰۰ باشد، وضعیت‌های قدیمی‌تر از ۱۰۰ مورد اخیر و ۱۰۰ مورد باز ممکن است در جدول فهرست نیایند و کاربر از پروندهٔ مشتری راهنمایی می‌شود.
- عملیات حذف مشتری در Backend وجود ندارد و در UI نیز ارائه نمی‌شود.
- `POST /api/vendor/approvals/status-change` فیلد `reason` ندارد؛ دلیل/توضیح در فیلد `comment` مرحلهٔ `POST /{id}/decision` ثبت می‌شود.
- مراحل نیازمند مصنوعات رمزنگاری یا سمت مشتری (TPM/KSP/هویت سخت‌افزاری، امضای HSM، Gate شرکت‌محور v2/v5 و فایل ACK امضاشدهٔ مشتری) خودکار یا شبیه‌سازی نمی‌شوند.
- تب «تاریخچه و Audit» و عملیات تمدید/ابطال لایسنس از پروندهٔ مشتری خارج از دامنهٔ این نسخه هستند.
