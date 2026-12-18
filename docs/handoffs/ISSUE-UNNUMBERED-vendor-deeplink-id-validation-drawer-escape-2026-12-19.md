# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-deeplink-id-validation-drawer-escape

- **Issue:** UNNUMBERED (مأموریت اجرایی PR-1 مالک)
- **Agent/مسئول:** Z.ai (GLM) به دستور مالک مخزن
- **تاریخ:** 2026-12-19
- **وضعیت:** انجام‌شده — منتظر بررسی و CI؛ **Merge ممنوع است** (فقط Ready for Review)

## هدف و معیارهای پذیرش

- [x] فقط دو بهبود مستقل از PR #992 روی **آخرین main** پیاده شد: (۱) اعتبارسنجی شناسه‌های opaque در Deep Linkهای فعلی، (۲) بستن Drawer موبایل با Escape.
- [x] منطق `isSafeOpaqueId`/`safeDecode` PR #992 با قرارداد URL فعلی main تطبیق داده شد (شناسه‌ها query param اند، نه segment مسیر؛ هیچ مسیر جدیدی از نسخهٔ قدیمی وارد نشد).
- [x] شناسهٔ بیش از حد مجاز، دارای کاراکتر کنترلی، دارای جداکنندهٔ ساختاری و حاصل encoding معیوب رد می‌شود؛ هیچ ورودی مالformed باعث Crash نمی‌شود.
- [x] ورودی ناایمن به وضعیت `notFound` (صفحهٔ «صفحه یافت نشد») هدایت می‌شود؛ شناسه‌های معتبر فعلی بدون تغییر معنا/رفتار به API می‌رسند؛ لینک بدون شناسه همان رفتار «نشانی ناقص» قبلی را دارد.
- [x] Escape فقط وقتی Drawer باز است آن را می‌بندد؛ با Drawer بسته هیچ رفتاری ندارد؛ Listener در بستن Drawer و Unmount پاک می‌شود؛ رفتار دسکتاپ، ناوبری، دسترس‌پذیری و فوکوس فعلی تغییر نکرد.
- [x] ساختار هفت گروه سایدبار و نقشه مجوز #993، رفتار URL-backed و قرارداد #990 حفظ شد؛ هیچ مسیری محدودتر/گسترده‌تر نشد.
- [x] تست‌های جدید کنار تست‌های فعلی اضافه شدند و هر ۸ سناریوی مأموریت پوشش داده شد.
- [x] بدون تغییر PR #992، بدون کامیت روی main، بدون API/Entity/Migration/Backend جدید، بدون تغییر Licensing/TPM/Installer/Authentication، بدون حذف/Skip تست، بدون Reset/Rebase/Force Push.

## خلاصه تغییرات

1. **Deep Link Validation** — در `parseVendorHash` هر `customerId`/`setupId` ارائه‌شده (فقط روی
   `customerProfile`/`customerSetup`، مطابق قرارداد فعلی) با `isSafeOpaqueId` بررسی می‌شود:
   حداکثر ۱۲۸ نویسه، بدون کاراکتر کنترلی C0 و DEL، بدون جداکننده‌های ساختاری URL
   (`/`، `\`، `?`، `#`)، بدون `%` و بدون `U+FFFD` (اثر encoding معیوب). شناسهٔ ناایمن **کل لینک**
   را به `notFound` می‌فرستد؛ حذف بی‌صدا نکردیم چون معنای لینک و حتی گیت مجوز آن را عوض می‌کرد
   (لینک Setup موجود به لینک ساخت Setup تازه تبدیل می‌شد و مجوز لازم از `read` به `manage`
   تغییر می‌کرد). Decode با `URLSearchParams` انجام می‌شود که حتی روی sequenceهای معیوب هرگز
   نمی‌اندازد (تطبیق قاعدهٔ `safeDecode` PR #992 با این قرارداد) و به‌عنوان لایهٔ دفاعی دوم،
   هر استثنای پیش‌بینی‌نشدهٔ parse هم به `notFound` تخلیه می‌شود.
2. **Escape برای Drawer موبایل** — یک `useEffect` در `App.tsx` فقط وقتی `navOpen` است یک
   `keydown` listener روی window متصل می‌کند و با `Escape` غیرمصرف‌شده (`defaultPrevented`
   نشده باشد) Drawer را می‌بندد. با Drawer بسته هیچ Listener وجود ندارد؛ Listener در هر بستن و
   در Unmount پاک می‌شود؛ فوکوس و رفتار دسکتاپ دست‌نخورده ماند.
3. **Build رسمی** — خروجی `Vendor/Vendor.Host/wwwroot` صرفاً با `npm run build` رسمی بازتولید شد
   (تغییر hash همهٔ chunkها طبیعی است: هر chunkی که به نام chunk شاخص ارجاع می‌دهد با تغییر
   `App.tsx` زنجیره‌ای عوض می‌شود).

## فایل‌های مهم تغییرکرده

- `Vendor/Vendor.Web/src/lib/vendorRoutes.ts` — افزودن `MAX_OPAQUE_ID_LENGTH`،
  `UNSAFE_OPAQUE_ID_PATTERN`، تابع عمومی `isSafeOpaqueId`، اعتبارسنجی شناسه‌ها در
  `parseVendorHash` (با wrapper تخلیهٔ امن به `notFound`).
- `Vendor/Vendor.Web/src/App.tsx` — فقط افزودن `useEffect` گوش‌دهٔ Escape برای Drawer موبایل.
- `Vendor/Vendor.Web/src/lib/vendorRoutes.test.ts` — ۷ تست جدید اعتبارسنجی شناسه (پذیرش، طول،
  کاراکتر کنترلی، جداکننده، encoding معیوب، پایداری URLهای فعلی، مرز `isSafeOpaqueId`).
- `Vendor/Vendor.Web/src/App.sidebarDrawerEscape.test.tsx` — فایل جدید؛ ۳ تست Drawer
  (Escape با Drawer باز/بسته، پاک‌شدن Listener پس از Unmount).
- `Vendor/Vendor.Host/wwwroot/index.html` و `wwwroot/assets/*.js` — فقط خروجی `npm run build`.
- `docs/VENDOR_UI_NAVIGATION.md` — مستندسازی قواعد اعتبارسنجی شناسه و سه راه بستن Drawer.
- `docs/WORK_LOG.md` — ثبت گزارش این وظیفه در انتهای سابقه.

## تصمیم‌های فنی

- **سیاست رد شدن: کل لینک → `notFound`** (رفتار امن معادل موجود)، نه drop کردن شناسهٔ ناایمن:
  drop بی‌صدا معنای لینک را تغییر می‌داد و در حالت Setup، گیت مجوز را جابه‌جا می‌کرد.
- **deny-list نه allow-list:** الگوی رد، همان سخت‌سازی استخراج‌شده از PR #992 است + دو افزودنی
  مخصوص این قرارداد (`%` برای encoding دوباره/معیوب و `U+FFFD` برای sequence معیوب). قالب
  شناسه حدس زده نمی‌شود تا شناسهٔ سالمِ فعلی هرگز رد نشود؛ مرجع نهایی وجود/مجوز شناسه سرور است.
- **بدون تغییر `buildVendorHash`:** نوشتن شناسه‌های تولیدشده توسط خود پوسته (پاسخ سرور، GUID)
  دست‌نخورده ماند؛ اگر روزی مقدار ناایمنی از داخل به URL نوشته شود، همان parse آن را fail-closed
  به «یافت نشد» می‌برد.
- **`event.defaultPrevented` در Escape:** اگر دیالوگی (مثل Guard تغییرات ذخیره‌نشده) همین کلید را
  مصرف کرده باشد، Drawer درگیر آن نمی‌شود تا مالکیت کلید حفظ شود.

## بررسی و آزمون

| فرمان/آزمون | نتیجه واقعی | توضیح |
| --- | --- | --- |
| `npm run typecheck` (tsc --noEmit) | موفق | ۰ خطا |
| `npx vitest run` (کل Vendor.Web) | موفق | **۵۲ فایل / ۵۴۷ تست** — ۰ شکست، ۰ skip (baseline قبل از تغییر: ۵۱ فایل / ۵۳۷ تست) |
| `npx vitest run src/lib/vendorRoutes.test.ts src/App.sidebarDrawerEscape.test.tsx` | موفق | ۲۴ + ۳ تست؛ ۱۰ تست جدید این PR |
| `npm run build` (شامل typecheck) | موفق | خروجی در `Vendor/Vendor.Host/wwwroot` |
| بودجهٔ gzip دارایی‌ها | موفق | بزرگ‌ترین JS: `index-BeNyS42s.js` = **۹۷٬۹۱۵** بایت ≤ ۱۰۲٬۴۰۰؛ CSS: `index-sReTTnin.css` = **۱۷٬۶۰۸** بایت ≤ ۲۰٬۴۸۰ |
| `python3 scripts/check_static_assets.py` | موفق | PASS — بدون ارجاع CDN |
| `git diff --check` | موفق | پاک |
| `dotnet build` / `dotnet test` | اجرا نشده | SDK و NuGet در این محیط در دسترس نیست؛ این PR هیچ فایل `.cs` یا Migration تغییر نمی‌دهد و وضعیت .NET فقط از CI همین PR گزارش می‌شود |
| تست‌های node `tests/vendor-ui/*` | اجرا نشده | فایل‌های `Development/StaticFiles` و تست‌های آن در این PR تغییر نکرده‌اند (CI کامل را اجرا می‌کند) |

- **بازتولید شکست قبل از اصلاح:** تست‌های `parseVendorHash` برای شناسهٔ ناایمن روی baseline
  اصلی `notFound: false` می‌گرفتند (شناسهٔ ناایمن به صفحهٔ هدف می‌رسید) و تست Escape روی
  baseline اصلی شکست می‌خورد (Drawer با Escape بسته نمی‌شد) — رفتار جدید عمداً این‌ها را می‌بندد.

## امنیت، داده و سازگاری

- این تغییر فقط سمت کلاینت است: هیچ API، Entity، Migration، Endpoint، تنظیم امنیتی یا وابستگی
  npm جدیدی اضافه نشد؛ `package.json`/`package-lock.json` تغییر نکرده است.
- ورودی مخرب/معیوب در Deep Link دیگر به صفحات هدف نمی‌رسد و هیچ decode/regex جدیدی
  نمی‌تواند پوسته را بیندازد؛ شناسهٔ سالم عیناً مثل قبل به API می‌رسد و مجوز نهایی همان
  `RequireAuthorization` سمت سرور است.
- هیچ تغییری در Licensing، TPM، Installer، احراز هویت یا نقشهٔ مجوز #993 داده نشد.

## ریسک‌ها و کارهای باقی‌مانده

- ریسک شناخته‌شده: کمیتهٔ محدود `notFound` برای شناسه‌های حاوی `%`؛ شناسه‌های واقعی سرور
  (GUID) چنین نویسه‌ای ندارند و برای شناسهٔ آیندهٔ متفاوت، گسترش `isSafeOpaqueId` در همان
  تابع متمرکز است.
- وضعیت .NET، CodeQL و بررسی‌های Windows در CI همین PR سبز شد (همهٔ ۲۲ چک: ۲۱ success و ۱ skip موردانتظار `tpm-device-adapter` با فیلتر مسیر)؛ جزییات در کامنت نتایج CI روی PR.
- Pullfrog بدون یافتهٔ بازدارنده (success + approval) و CodeRabbit بدون کامنت باز در زمان Ready for Review.

## شناسه‌های Git

- Branch: `feat/vendor-deeplink-validation-drawer-escape` (از آخرین main: `c871959`)
- Commit (کد و تست و Build): `cba62b6` (`cba62b6e6f7e7eb8b968e69a6593f24a35230e0d`)
- Commit (مستندات): `c066610` (`c06661002a92bba0b1c77e58b58458e286163475`) + کامیت تکمیل شناسه‌ها روی همین شاخه
- Pull Request: #1000 — https://github.com/hamidreza1394/Accounting/pull/1000 (Draft تا سبز شدن CI؛ سپس Ready for Review؛ Merge با مالک)
