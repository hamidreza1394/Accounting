# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-provisioning-form

- **Issue:** `UNNUMBERED`. منبع کار دستور اجرایی مالک (2026-12-01) برای «اصلاح اساسی و ارتقای حرفه‌ای فرم تنظیم راه‌اندازی مشتری در Vendor» است.
- **Agent/مسئول:** Claude Code (Lead) به‌همراه بازبین‌های مستقل فقط‌خواندنی (`pr-review-toolkit:code-reviewer`).
- **تاریخ:** 2026-12-01
- **وضعیت:** پیاده‌سازی در سه PR و CI سبز است، اما بازبینی مستقل #852 چند نقص حل‌نشده پیدا کرده؛ زنجیره هنوز Merge-ready نیست.

## هدف و معیارهای پذیرش
- [x] تقویم شمسی واقعی برای تاریخ شروع و پایان: ارقام فارسی، انتخاب سریع ماه و سال، ماه قبل و بعد، «امروز»، کبیسهٔ درست و جلوگیری از بازهٔ نامعتبر.
- [x] پایان دوره به‌طور خودکار «یک سال بعد منهای یک روز» محاسبه شود. با تغییر شروع دوباره محاسبه شود. ویرایش دستی با اعتبارسنجی ممکن باشد. عنوان از سال شمسی ساخته شود. هیچ ۱۴۰۵ یا ۲۰۲۶ ثابتی در کد نباشد.
- [x] قرارداد API و ذخیرهٔ ISO میلادی بدون تغییر بماند.
- [ ] کارت زیرسیستم‌ها با چهار وضعیت مجاز، «در لایسنس نیست»، نامشخص و غیرقابل راه‌اندازی. حالت‌های بارگذاری و خطا با «تلاش دوباره» پوشش داده شوند. انتخاب همه و لغو همه و شمارش‌ها اضافه شوند. انتخاب پس از refresh ناموفق همان لایسنس نیز باید حفظ شود. کد ناشناخته یا `TRADE_IMPORT` بی‌صدا حذف نشود.
- [x] پیام جدا برای «نصب فعال ندارد» و «لایسنس معتبر ندارد»، هرکدام با پیوند به بخش مربوط.
- [ ] بازطراحی در چهار بخش، فهرست مراحل، Select حرفه‌ای، خطای inline کنار Selectها و checkboxها، فهرست موارد ناقص، دکمهٔ ذخیره‌ای که بی‌توضیح غیرفعال نمی‌شود، جلوگیری از ثبت دوباره، مرور پیش از ثبت و حفظ داده هنگام خطا و تغییر بخش.
- [x] هیچ تستی حذف یا تضعیف نشود. تست‌های تازه برای همهٔ موارد بالا اضافه شوند.

## خلاصه تغییرات
- **PR اول ([#852](https://github.com/hamidreza1394/Accounting/pull/852)) — منطق:**
  - `lib/jalali.ts`، `lib/fiscalPeriod.ts`، `lib/subsystemCatalog.ts`، `lib/provisioningValidation.ts`
  - `JalaliDateField` و `SubsystemPicker`
  - وضعیت‌های پیش‌نیاز، نگهبان هم‌خوانی کاتالوگ در CI، ADR D-125
- **PR دوم ([#853](https://github.com/hamidreza1394/Accounting/pull/853)) — بازطراحی:**
  - `SelectField` و `FormSection`/`ProvisioningSteps`
  - چهار بخش، کارت زیرسیستم با آیکون، ثبت دومرحله‌ای، نوار اقدام چسبان
- **PR سوم ([#854](https://github.com/hamidreza1394/Accounting/pull/854)) — QA و مستندات:**
  - نام listbox از برچسب فیلد گرفته می‌شود.
  - typeahead با تکرار حرف بین گزینه‌های هم‌حرف می‌چرخد.
  - برچسب زیرسیستم در فهرست‌های Vendor (`BusinessLists`) به کاتالوگ مشترک وصل شد. «خزانه» به «خزانه‌داری» یکسان شد.
  - مستندات: این فایل، WORK_LOG، UI_COMPONENTS و D-125.

## علت ریشه‌ای مشکلات گزارش‌شده
1. **تاریخ:** فیلد `input type=date` مرورگر بود و میلادی نمایش می‌داد.
2. **زیرسیستم‌های خالی:** زیرسیستم‌ها از لایسنس نصب انتخاب‌شده خوانده می‌شوند. مشتری نصب فعال یا لایسنس معتبر نداشت و فرم این را توضیح نمی‌داد. فهرست چهار کد hardcode بود و کدهای دیگر بی‌صدا حذف می‌شدند.
3. **انتخاب گم‌شده:** تازه‌سازی انتخاب زیرسیستم را از بین می‌برد. دکمهٔ ذخیره بدون توضیح غیرفعال می‌شد.
4. **سال ثابت:** سال ۱۴۰۵ hardcode بود و دوره مالی محاسبه نمی‌شد.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Web/src/ProvisioningForm.tsx` — منطق، وضعیت‌ها، چهار بخش، مرور و نوار اقدام.
- `Vendor/Vendor.Web/src/lib/{jalali,fiscalPeriod,subsystemCatalog,provisioningValidation}.ts` — توابع خالص با تست.
- `Vendor/Vendor.Web/src/components/ui/{JalaliDateField,jalaliDayPicker,SelectField}.tsx` — کنترل‌های مشترک.
- `Vendor/Vendor.Web/src/components/provisioning/{SubsystemPicker,FormSection}.tsx`، `provisioning.css`.
- `Vendor/Vendor.Web/src/BusinessLists.tsx`، `App.tsx` — پیوند به بخش‌های نصب و لایسنس، و برچسب مشترک زیرسیستم.
- `tests/vendor-ui/subsystem-catalog-contract.test.mjs` و `.github/workflows/vendor-ci.yml` — نگهبان هم‌خوانی کاتالوگ با `LicenseSubsystemCodes.cs`.
- `Vendor/Vendor.Web/package.json`/`package-lock.json` — `react-day-picker@9.14.0` و `date-fns-jalali@4.1.0-0` با نسخهٔ دقیق (MIT).
- `Vendor/Vendor.Host/wwwroot` — بازسازی خروجی در هر PR.
- `docs/DECISIONS.md` (D-125)، `docs/UI_COMPONENTS.md`، `docs/WORK_LOG.md`، این فایل.

## تصمیم‌های فنی
- D-125: تقویم جلالی با DateLib نام‌دار، و کاتالوگ زیرسیستم به‌عنوان آینهٔ قرارداد سرور. سرور مرجع نهایی است.
- `SelectField` و پنجرهٔ تقویم بدون floating-ui ساخته شدند تا حجم باندل کم بماند (اعداد اندازه‌گیری‌شده در D-125).
- ثبت دومرحله‌ای با مرور، و فعال شدن دکمهٔ تأیید با ۴۰۰ میلی‌ثانیه تأخیر برای جلوگیری از دور زدن مرور با دوبار کلیک.
- کلاینت هرگز از سرور سخت‌گیرتر نیست. مثلاً ایمیل intranet بدون نقطه پذیرفته می‌شود.

## بررسی و آزمون
اعداد زیر نتیجهٔ واقعی آخرین اجرا روی شاخهٔ PR سوم است:

| فرمان/آزمون | نتیجهٔ واقعی | توضیح |
|---|---|---|
| `npm run typecheck` | موفق | بدون خطا |
| `npx vitest run` | موفق | ۱۹ فایل؛ ۱۶۱ اجرا، ۱۶۱ موفق، ۰ ناموفق (پیش از کار ۹۳) |
| `node --test tests/vendor-ui/*.test.mjs` | موفق | ۲۹ + ۳۵ + ۲ |
| `npm run build` | موفق | gzip: صفحهٔ اول JS حدود ۹۰ KiB و CSS حدود ۱۴ KiB (بودجه ۱۰۰ و ۲۰)؛ chunk فرم JS حدود ۴۲ KiB و CSS حدود ۳ KiB |
| `npm audit --omit=dev --audit-level=high` (دستور CI) | موفق | ۰ آسیب‌پذیری در وابستگی‌های زمان اجرا |
| `python3 scripts/check_static_assets.py` | موفق | PASS |
| `git diff --check` | موفق | |
| مرورگر واقعی (Chrome و Playwright، API شبیه‌سازی‌شده) | موفق | عرض‌های ۳۶۰، ۷۶۸ و ۱۲۸۰ بدون اسکرول افقی؛ Select، تقویم، مرور، «نصب فعال ندارد» و نوار چسبان بررسی شد |
| `dotnet build` / `dotnet test` | **اجرا نشده** | SDK در این محیط نیست. کد سرور تغییر نکرده و CI مرجع است |
| E2E با Backend و SQL Server واقعی | **اجرا نشده** | محیط Backend در دسترس نبود |

## امنیت، داده و سازگاری
- **بدون تغییر:** API، Schema، Migration و کد سرور. بدنهٔ POST فیلدبه‌فیلد همان قبلی است.
- **حریم داده:** رمز عبور در فرم وجود ندارد. داده‌ای در storage مرورگر ذخیره و Log نمی‌شود. پیام‌های خطا عمومی‌اند و جزئیات داخلی نمایش داده نمی‌شود (5xx).
- **کنترل‌های سرور:** CSRF (`X-CSRF-TOKEN`) و `requestId` idempotent سرور دست‌نخورده‌اند. تکراری بودن حساب و راه‌اندازی دوباره همچنان سمت سرور کنترل می‌شود و در این کار تغییری نکرد.
- **بررسی دستی امنیت روی diff:** هیچ `localStorage`، `sessionStorage`، `console`، `innerHTML`، `dangerouslySetInnerHTML`، `eval`، `any` یا URL خارجی اضافه نشده است.

## ریسک‌ها و کارهای باقی‌مانده
- `npm audit` کامل (شامل devDependencies) روی همین lockfile پنج advisory نشان می‌دهد: `cross-spawn` (critical) و `minimatch`/`ts-morph`/`shadcn` (moderate). همه وابستگی توسعه‌اند و از این کار نیامده‌اند. نیاز به Issue مستقل دارند.
- `LicenseForm.tsx` فهرست کدهای زیرسیستم خودش را برای صدور لایسنس دارد. به دلیل دامنهٔ متفاوت (صدور، نه راه‌اندازی) به کاتالوگ وصل نشد. پیشنهاد: Issue مستقل.
- PR دوم روی PR اول stack است. پس از ادغام #852، base آن باید `main` شود. PR سوم هم روی #853 stack است.
- `aria-required` روی trigger تقویم (role=button) معتبر نیست. اثرش جزئی است، چون پیام خطا و فهرست موارد ناقص آن را پوشش می‌دهند.

## بازبینی و تقسیم کار
| مرحله | Agent | نتیجه | توکن |
|---|---|---|---|
| بازبینی PR اول | `pr-review-toolkit:code-reviewer` (فقط‌خواندنی) | ۰ Critical و ۲ Important (ثبت حین بارگذاری لایسنس، ایمیل سخت‌گیرتر از سرور)؛ هر دو با تست اصلاح شدند | ۱۰۷٬۲۹۷ |
| بازبینی PR دوم | `pr-review-toolkit:code-reviewer` (فقط‌خواندنی) | ۲ Important (نوار چسبان، دور زدن مرور با دوبار کلیک)؛ هر دو اصلاح و در مرورگر یا تست تأیید شدند | ۱۲۹٬۴۴۳ |
| بازبینی PR سوم | `pr-review-toolkit:code-reviewer` (فقط‌خواندنی) | ۱ Important در مستندات (ارجاع شکسته به شمارهٔ PR سوم) که اصلاح شد؛ در کد یافتهٔ مهمی نبود | ۹۹٬۰۲۹ |

- **پیاده‌سازی:** خود Lead انجام داد. کار یک برش عمودی تک‌لایه (فقط کلاینت Vendor) بود و تقسیم آن بین چند پیاده‌ساز صرفه نداشت.
- **Agentهای اختصاصی مخزن (`security-reviewer` و `architect`):** در فهرست Agent این جلسه **در دسترس نبودند**. بازبینی امنیتی به‌صورت چک‌لیست دستی انجام شد. ریسک کار پایین است، چون Schema، احراز هویت و Tenancy تغییری نکرده‌اند.

## بازبینی مستقل پس از CI — 2026-12-01

CI روی HEAD هر سه PR سبز است، اما CI سبز به‌تنهایی Merge readiness را ثابت نمی‌کند.

### یافته‌های تأییدشده در PR #852 (هنوز حل‌نشده)
1. خطای validation مربوط به installation، license و parentCompanyReference فقط در summary است و کنار Selectها نمایش داده نمی‌شود.
2. checkboxهای قابل انتخاب در SubsystemPicker هنگام وجود خطا `aria-invalid` ندارند و `errorId` به `aria-describedby` آن‌ها وصل نیست.
3. JalaliDateField با disabled شدن، تقویم باز را نمی‌بندد و handler انتخاب روز نیز disabled را دوباره بررسی نمی‌کند.
4. کنترل عنوان دوره مالی U+0080–U+009F را رد نمی‌کند، در حالی که validator سرور آن‌ها را control character می‌داند.
5. regex کلاینت و `type=email` مرورگر quoted local-part را رد می‌کنند، در حالی که `MailAddress` سرور آن را می‌پذیرد؛ نوع input و validator باید هم‌راستا شوند.
6. هنگام شکست موقت refresh لایسنس، `subsystemLicenseRef` پاک می‌شود و retry همان لایسنس انتخاب دستی زیرسیستم را به default برمی‌گرداند.

### یافتهٔ state-loss در ناوبری
میان‌بر «رفتن به مدیریت نصب‌ها» از داخل فرم، `onNavigateSection('installations')` را فراخوانی می‌کند. App مقدار `activeSection` را تغییر می‌دهد و `BusinessLists` را unmount می‌کند؛ چون state فرم داخل همان کامپوننت است، draft ناتمام از بین می‌رود. باید draft حفظ/بازیابی شود یا پیش از ترک فرم هشدار/تأیید صریح نمایش داده شود و تست regression اضافه شود.

این موارد در کامنت PR #852 ثبت شده‌اند. تا اصلاح سورس، تست regression و بازسازی assetهای commit‌شده، #852 و PRهای stacked #853/#854 Merge-ready نیستند.

### وضعیت CI و محدودیت
- #852: ۲۱/۲۱ Check Run موفق؛ شش thread حل‌نشده.
- #853: ۱۵/۱۵ Check Run موفق؛ stacked روی #852.
- #854: ۱۵/۱۵ Check Run موفق؛ stacked روی #853.
- dotnet build/test محلی در این محیط اجرا نشده؛ نتیجهٔ CI GitHub ملاک است. هیچ تست محلی جدیدی در این بازبینی ادعا نمی‌شود.

## شناسه‌های Git
- **Branch:**
  - `feat/vendor-provisioning-jalali-subsystems`
  - `feat/vendor-provisioning-form-redesign`
  - `chore/vendor-provisioning-qa-docs`
- **Pull Request:** #852، #853، #854
