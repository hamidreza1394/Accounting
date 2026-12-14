# Handoff: نصب، پیکربندی و پایلوت ایزوله KendoReact Free (D-050)

- **شماره و عنوان Issue:** بدون Issue شماره‌دار — راه‌اندازی و پایلوت KendoReact Free در `ClientApp` طبق تصمیم معماری `D-050`
- **شاخه (Branch):** `arena/8447e820-accounting`
- **وضعیت:** آمادهٔ بررسی PR (بدون ادغام خودکار در `main`)
- **تاریخ:** `2026-11-29`

## خلاصهٔ کار انجام‌شده
1. بررسی کامل مستندات رسمی Progress KendoReact Free (`free-vs-premium`، `grid/getting-started`) و متن رسمی EULA (`Rev. TMPLT18MAY2026DEVTOOLS04SEP2026`، بند `3.11 Freemium Products and Features`) و راستی‌آزمایی مرز دقیق قابلیت‌های رایگان در کد بستهٔ `@progress/kendo-react-grid@17.0.0`.
2. نصب نسخه‌های دقیق و سازگار با `react@19.3.1` و `typescript@7.0.2` در `ClientApp`:
   - `@progress/kendo-react-grid@17.0.0`
   - `@progress/kendo-react-intl@17.0.0`
   - `@progress/kendo-theme-default@14.10.1` (`Apache-2.0`)
3. پیکربندی کاملاً آفلاین و بدون هیچ CDN خارجی:
   - بومی‌سازی کامل فارسی (`fa-IR`) و ثبت داده‌های CLDR محلی `fa` در `ClientApp/src/lib/kendo/kendoSetup.ts`
   - هماهنگ‌سازی متغیرهای CSS تم کندو (`--kendo-color-*` و `--kendo-font-family`) با توکن‌های طراحی فرانو (`navy`، `teal`، `gold`، `ink`، `line` و فونت محلی `Vazirmatn`) در `ClientApp/src/styles/kendo-farano.css`
   - ایجاد مرز مشترک `FaranoKendoProvider` با بارگذاری تنبل استایل‌ها تا باندل اصلی برنامه (`index.js` و `index.css`) دست‌نخورده بماند.
4. پیاده‌سازی صفحهٔ نمونهٔ عملی و ایزولهٔ `KendoGridPilotPage` با داده‌های ساختگی (بدون دست زدن به منطق حسابداری، API، دیتابیس یا مایگریشن‌ها) شامل نمایش داده، مرتب‌سازی تک‌ستونی، فیلتر ردیفی، جستجوی سراسری، صفحه‌بندی عددی، انتخاب تک‌ردیفی، خروجی CSV و چیدمان کامل RTL/فارسی.

## فایل‌های تغییرکرده یا اضافه‌شده
- `ClientApp/package.json` و `ClientApp/package-lock.json`
- `ClientApp/src/lib/kendo/kendoSetup.ts`
- `ClientApp/src/styles/kendo-farano.css`
- `ClientApp/src/components/kendo/FaranoKendoProvider.tsx`
- `ClientApp/src/features/kendoPilot/copy.ts`
- `ClientApp/src/features/kendoPilot/sampleData.ts`
- `ClientApp/src/features/kendoPilot/KendoGridPilotPage.tsx`
- `ClientApp/src/features/kendoPilot/KendoGridPilotPage.test.tsx`
- `ClientApp/src/components/AppRoutes.tsx` (ثبت مسیر تنبل `/ui/kendo-grid-pilot`)
- `ClientApp/src/Root.tsx` (ثبت مسیر توسعهٔ `/dev/kendo-grid-pilot` فقط در `import.meta.env.DEV`)
- `ClientApp/src/test/setup.ts` (پشتیبانی ایمن `document.elementFromPoint` در `jsdom`)
- `ClientApp/README.md`، `docs/UI_LIBRARIES.md` و `THIRD_PARTY_NOTICES.md`

## تست‌ها و بررسی‌های اجراشده
- `npm ci` در `ClientApp` — موفق
- `npm run typecheck` (`tsc --noEmit` با TypeScript `7.0.2`) — موفق (صفر خطا)
- `npx vitest run` — تمامی ۶ تست جدید پایلوت کندو + تست‌های یکپارچگی مسیرها (`menuRouteConsistency`، `Root`، `shadcn-components`) پاس شدند (تنها ۳ تست قدیمی `securityAudit` در محیط Node 22 به‌دلیل ناسازگاری از پیش موجود `undici Response(jsdom Blob)` که در Node 24 CI رخ نمی‌دهد، بدون تغییر باقی مانده‌اند)
- `npm run build` و `npm run check:offline` — موفق (`93` منبع محلی، صفر منبع خارجی)
- `npm audit --omit=dev` — `0 vulnerabilities`
- `python3 scripts/check_static_assets.py` و `node --test tests/e2e/tests/*.test.mjs` — موفق

## یادداشت هماهنگی با ایجنت‌های هم‌زمان
برای جلوگیری از تداخل Merge با PRهای باز هم‌زمان (`#815` و `#826` تا `#834`)، فایل‌های مشترک پرترافیک `docs/WORK_LOG.md` و `docs/INDEX.md` ویرایش نشدند و گزارش در این فایل Handoff مستقل ثبت شد.
