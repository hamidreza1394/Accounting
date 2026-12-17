# Handoff — اصلاح ناوبری و Routing پنل فروشنده (بخش سوم مأموریت)

- تاریخ: ۲۰۲۶-۱۲-۱۶
- شاخه: `arena/3887300a-accounting` (مبنا: `main` @ `bc3476c1`)
- Issue: `UNNUMBERED` (شمارهٔ Issue واقعی اعلام نشده است؛ شماره جعلی ساخته نشد)
- دامنهٔ این PR: **فقط بخش سوم (Routing و Sidebar) و تست‌های رگرسیون آن**
- اجازهٔ Merge/Push به `main`: داده نشده؛ این PR فقط آمادهٔ بررسی است.

## ۱) نتیجهٔ بررسی اولیه (واقعیت مخزن)

| بررسی | یافته |
| --- | --- |
| `main` | `bc3476c1` — «fix(licensing): Trade entitlement scope (D-094→D-059)…» (#988/#989) |
| PRهای مرتبط | #988/#989 (Trade scope + انتخاب یکپارچهٔ ماژول) در `main`؛ PR باز جدیدی مربوط به این مأموریت نبود |
| Routing در `Vendor.Web` | هیچ Router نبود؛ فقط state `activeSection` در `App.tsx` (≈۲۰۴۰ خط) |
| Sidebar | `items` در `App.tsx`؛ کلیک فقط `setActiveSection` را صدا می‌زد؛ URL تغییر نمی‌کرد |
| Wizard مشتری | `CustomerSetupWizard` (صفحهٔ مستقل در همان state) و `ProvisioningForm` (فرم درون‌صفحه‌ای `BusinessLists`) |
| `ProvisioningForm` | رندر بدون قید بخش: `provisioningCustomer && canKeepProvisioningFormMounted && …` — علت مستقیم باگ گزارش‌شده |
| `BusinessLists` | یک نمونهٔ ثابت بدون `key`؛ state فرم‌ها و ردیف‌های فهرست بین چهار صفحه منتقل می‌شد |

## ۲) علت ریشه‌ای باگ «عنوان منو عوض می‌شود ولی محتوای Wizard می‌ماند»

1. `BusinessLists` در `App.tsx` بدون `key` و بدون قید بخشِ فرم رندر می‌شد؛ `canKeepProvisioningFormMounted`
   فقط مجوزها را می‌دید، نه `section`. پس فرمِ بازشده در «مشتریان تجاری» روی «نصب‌ها»/«مجوزها» هم
   رندر می‌شد.
2. ردیف‌های فهرست (`data`) نیز تا پایان درخواست صفحهٔ جدید، جدول صفحهٔ قبلی را نشان می‌دادند
   (پرش/نمایش هم‌زمان دو صفحه).
3. چون URL وجود نداشت، Refresh و Back/Forward و Deep Link هیچ‌کدام صفحهٔ جاری را بازیابی نمی‌کردند و
   صفحه‌های پشت مجوز فقط با پنهان‌کردن آیتم منو کنترل می‌شدند.

## ۳) تغییرات (فایل‌ها)

| فایل | تغییر |
| --- | --- |
| `Vendor/Vendor.Web/src/lib/vendorRoutes.ts` | **جدید.** جدول Routeها (`VENDOR_SECTION_PATHS`)، `parseVendorHash`، `buildVendorHash`، گیت مجوز بخش‌ها (`VENDOR_SECTION_PERMISSIONS`، `canOpenSection`)، `isBusinessSection`، `isIncompleteTarget`، `isRecoveryFragment` |
| `Vendor/Vendor.Web/src/lib/useVendorRoute.ts` | **جدید.** هوک روتر: خواندن hash، گوش‌دادن به `hashchange`/`popstate`، `navigate` که هم state و هم تاریخچه را به‌روز می‌کند |
| `Vendor/Vendor.Web/src/VendorRouteStates.tsx` | **جدید.** سه صفحهٔ وضعیت فارسی RTL: «صفحه یافت نشد»، «دسترسی به این صفحه مجاز نیست»، «نشانی صفحه ناقص است» (heading واقعی + دکمهٔ بازگشت) |
| `Vendor/Vendor.Web/src/App.tsx` | حذف state `activeSection` و مشتق‌کردن آن از URL؛ جایگزینی `setActiveSection` با `goToSection` (نوشتن hash)؛ شناسه‌های مشتری از URL؛ شاخه‌های 404/403/لینک ناقص؛ همگام‌سازی روتر پس از پاک‌شدن fragment بازیابی؛ `isBusinessSection` برای شاخهٔ فهرست‌های تجاری |
| `Vendor/Vendor.Web/src/BusinessLists.tsx` | رندر فرم راه‌اندازی فقط روی صفحهٔ مبدأ و صفحهٔ hop درخواستی خودِ فرم (`provisioningOriginSection`/`retainedHopSection`)؛ بستن همهٔ فرم‌ها و ریست state در تغییر بخش؛ محدودکردن ردیف‌ها به `dataSection`؛ `listLoading` جداگانه تا خطای API به‌جای spinner جاودان نمایش داده شود |
| `Vendor/Vendor.Web/src/test/setup.ts` | ریست hash پس از هر تست (جلوگیری از سرریز Route بین تست‌ها) |
| `Vendor/Vendor.Web/src/App.navigation.test.tsx` | **جدید.** ۱۴ تست (نگاه کنید به بخش ۵) |
| `Vendor/Vendor.Web/src/lib/vendorRoutes.test.ts` | **جدید.** ۸ تست واحد برای جدول Route و گیت مجوز |
| `Vendor/Vendor.Host/wwwroot/**` | بازسازی خروجی Vite طبق رویهٔ مخزن (دارایی‌های Build در Git نگه داشته می‌شوند) |
| `docs/VENDOR_UI_NAVIGATION.md` | **جدید.** قرارداد Route/مجوز/چرخهٔ عمر Wizard |
| `docs/INDEX.md`، `docs/WORK_LOG.md` | ثبت همین تحویل |

هیچ Migration، Entity، جدول، Endpoint، قرارداد API، تنظیم امنیتی یا رفتار Backend تغییر نکرد.

## ۴) منطق معماری

- **URL به‌جای state**: یک منبع حقیقت برای صفحهٔ جاری؛ سایدبار، دکمه‌های درون‌صفحه، Refresh، لینک
  اشتراکی و Back/Forward همه از همان مسیر می‌گذرند. این الزام «هیچ صفحه‌ای با تغییر Active
  Sidebar قابل دسترسی نباشد» را برمی‌آورد.
- **Hash-based**: `Vendor.Host` مسیرهای SPA را بازنویسی نمی‌کند؛ Hash بدون تغییر سمت سرور و بدون
  وابستگی جدید همان قابلیت‌ها را می‌دهد.
- **گیت مجوز در پوسته + کنترل واقعی در API**: فهرست `VENDOR_SECTION_PERMISSIONS` فقط رندر صفحه را
  می‌بندد؛ مرجع امنیت همان `RequireAuthorization`/`VendorResourceCatalog` سمت سرور است و تغییری
  نکرد.
- **بازماندن فرم فقط با دلیل**: فرم راه‌اندازی مشتری روی صفحهٔ مبدأ و صفحهٔ پیش‌نیازی که خودش
  درخواست کرده می‌ماند؛ در هر صفحهٔ دیگر بسته می‌شود. Draft در مسیر «رفتن به مدیریت نصب‌ها» حفظ
  می‌شود و روی صفحه‌های نامرتبط نمایش داده نمی‌شود.

## ۵) شواهد اجرا (واقعی، همین محیط)

| دستور | نتیجه |
| --- | --- |
| `npm ci` (Vendor.Web) | موفق |
| `npm run typecheck` | موفق (بدون خطا) |
| `npx vitest run` (کل مجموعه) | **461/461 موفق** (۴۳ فایل)؛ پیش از تغییر ۴۴۲/۴۴۲ |
| `src/App.navigation.test.tsx` | ۱۴/۱۴ موفق؛ **پیش از اصلاح هر ۹ تست اولیه شکست می‌خورد** (بازتولید باگ) |
| `src/lib/vendorRoutes.test.ts` | ۹/۹ موفق |
| `npm run build` | موفق؛ بدون هشدار `INEFFECTIVE_DYNAMIC_IMPORT` |
| بودجهٔ دارایی‌ها | JS gzip ۹۶٫۱۰۴ بایت (سقف CI ۱۰۲٫۴۰۰)؛ CSS gzip ۱۷٫۴۶۱ بایت (سقف ۲۰٫۴۸۰) |

بازتولید باگ پیش از اصلاح (نمونهٔ پیام تست):

```
AssertionError: expected '' to be '#/customers'
```

یعنی URL با کلیک منو تغییر نمی‌کرد. تست «فرم راه‌اندازی روی صفحهٔ نامرتبط» نیز پیش از اصلاح به‌دلیل
رندر `ProvisioningForm` روی صفحهٔ «نصب‌ها» شکست می‌خورد.

## ۵.۱) یافته‌های CodeRabbit و اصلاح آن‌ها (دور دوم)

سه یافتهٔ معتبر روی PR #990 گزارش شد؛ هر سه با تست بازتولید و سپس اصلاح شدند:

| یافته | حکم | اصلاح |
| --- | --- | --- |
| **Major** — با تغییر فقط `customerId` در URL، صفحهٔ مشتری Remount نمی‌شد و فرم ویرایش (state مشتری A) با شناسه/RowVersion مشتری B ذخیره می‌شد | معتبر | `locationRevision` در `useVendorRoute` (شمارش فقط تغییرهای غیرخودِ پوسته) + key صفحه‌ها = `locationRevision:customerViewKey`. تست: «mounts a fresh page when the URL jumps to another customer» — پیش از اصلاح draft باقی می‌ماند |
| **Minor** — پس از customers → hop نصب‌ها → customers، `retainedHopSection` باقی می‌ماند و بازدید بعدی از نصب‌ها با سایدبار فرم را باز می‌کرد | معتبر | بازگشت به صفحهٔ مبدأ، hop را پاک می‌کند. تست: «does not re-open the setup form on a later sidebar visit…» |
| **Minor** — ریست بخش، نشانگر «در حال ثبت…» درخواست در جریان را آزاد می‌کرد و اجازهٔ شروع درخواست دوم را می‌داد | معتبر | `setStatusBusyId(null)` از ریست بخش حذف شد؛ نشانگر با `finally` درخواست خودش پاک می‌شود |
| **Minor** — پس از ساخت مشتری/Setup، URL به‌روز نمی‌شد و Refresh ویزارد خالی باز می‌کرد | معتبر | `onTargetResolved` در Wizard + `history.replaceState` در پوسته (بدون ورودی تاریخچه و بدون Remount). تست: «writes the created setup ids into the URL without remounting the wizard» |

تفکیک «اصلاح‌شده» از «با تست بازتولید پوشش‌داده‌شده» (یافتهٔ دور دوم): سه یافتهٔ اول (Remount با تغییر
هدف URL، انقضای hop، به‌روزرسانی URL پس از ساخت) هر یک تست بازتولید دارند که در برابر کد پیش از اصلاح
Fail می‌شود. یافتهٔ چهارم (`statusBusyId`) **در همان دور اصلاح شد اما تست اختصاصی نداشت**؛ در دور سوم
تست نگهبان `keeps tracking an in-flight installation status change across sections` به آن اضافه شد. آن
تست روی سرِ شاخهٔ فعلی (که اصلاح را دارد) سبز است؛ چون اصلاح پیش از نگارش تست کامیت شده بود، «Fail پیش از
اصلاح» برای همین تست در این دور بازتولید نشد و ادعا نمی‌شود.

## ۵.۲) وضعیت CI روی همین PR (اجراهای واقعی GitHub Actions)

| Check | نتیجه |
| --- | --- |
| `build-test-package` (Vendor CI: syntax/state/layout، `npm ci`، typecheck، **Test Vendor UI**، `npm audit`، build، بودجهٔ دارایی، `dotnet build Vendor.sln`، SoftHSM2، SQL Server واقعی، `dotnet test`، EF model snapshot، publish guard) | **pass** (۱۳m۳s) |
| `build-and-test` (.NET CI) | **pass** (۱۰m۴۲s) |
| `e2e` | **pass** (۷m۵۸s) |
| `client` (ClientApp) | **pass** |
| `Windows signer and setup HTTP matrix tests` / `Windows publish artifact and publish guard` / `windows-latest`+`ubuntu-latest` checkpoint | **pass** |
| `CodeQL` (actions/csharp/js/python)، `Semgrep`، `secret-scan` | **pass** |
| `CodeRabbit` | **pass** (یافته‌هایش در ۵.۱ اعمال شد) |

نکتهٔ `e2e` (۲۰۲۶-۱۲-۱۶، commit `docs`-only): یک‌بار در مرحلهٔ `Publish` با خطای
`ClientApp/src/components/LicenseActivationPage.test.tsx` («مجوز با موفقیت فعال شد» یافت نشد) شکست
خورد، در حالی که همان کد `ClientApp` روی commit قبلیِ همین شاخه `e2e` را سبز گذرانده بود و این PR هیچ
فایلی در `ClientApp` تغییر نمی‌دهد؛ بنابراین شکست گذرا/محیطی است، نه ناشی از این تغییر. این مورد
به‌عنوان Flaky ثبت می‌شود و ادعای سبزی دائمی برای آن نمی‌شود.

نکتهٔ CI: اجرای اولِ `Test Vendor UI` با وجود سبز بودن محلی شکست خورد؛ علت، سقف ۵ ثانیه‌ای هر تست و
۱ ثانیه‌ای Query کتابخانه در برابر اجرای موازی فایل‌ها روی Runner دو‌هسته‌ای بود. با
`testTimeout/hookTimeout=20s` و `asyncUtilTimeout=5s` این ناپایداری برطرف شد و اجرای بعدی سبز شد.

شفاف‌سازی دربارهٔ ادعای Console (یافتهٔ دور سوم): ادعای «هیچ خطای Console» **باریک‌تر** شد، نه حذف. تست
`gives every sidebar item its own URL and logs no console error…` پیش‌تر هر `console.error` را رد
می‌کرد؛ اکنون پیام‌های `not wrapped in act` و `ReactDOMTestUtils` (هشدارهای خودِ Test Harness، نه پوسته)
مستثنا می‌شوند و هر خطای دیگر همچنان Fail می‌کند. این یک ادعای محدودتر است و همان‌طور گزارش می‌شود.

## ۵.۳) یافته‌های CodeRabbit — دور سوم (۹ Thread باز)

جدول زیر هر Thread باز را با حکم، اصلاح و شاهد اجرایی فهرست می‌کند. «بازتولید» یعنی تست در برابر کد
پیش از اصلاح Fail و پس از اصلاح Pass شده است.

روش بازتولید (برای بازبینی بعدی): فایل‌های **مبدأ** از commit پیش از اصلاح بازگردانی می‌شوند و
فایل‌های تست دست‌نخورده می‌مانند:

```
git checkout 4d7dbbf -- Vendor/Vendor.Web/src/App.tsx \
    Vendor/Vendor.Web/src/BusinessLists.tsx Vendor/Vendor.Web/src/CustomerSetupWizard.tsx \
    Vendor/Vendor.Web/src/ProvisioningForm.tsx Vendor/Vendor.Web/src/lib/useVendorRoute.ts \
    Vendor/Vendor.Web/src/lib/vendorRoutes.ts
npx vitest run src/App.navigation.test.tsx src/App.provisioningDraft.test.tsx \
    src/CustomerSetupWizard.bootstrap.test.tsx src/lib/useVendorRoute.test.tsx
# سپس بازگردانی اصلاح با `git checkout a7d5065 --` روی همان فایل‌ها
```

`HEAD` برای این کار مناسب نیست، چون خودش اصلاح را دارد. با این روش ۱۴ تست Fail شد.

| Thread | یافته | حکم | اصلاح | شاهد |
| --- | --- | --- | --- | --- |
| `4943422569` | پس از ساخت مشتری/Setup، URL به‌روز نمی‌شد | از قبل اصلاح‌شده (کامیت `4ae858a`) | `onTargetResolved` + `history.replaceState` | تست «writes the created setup ids into the URL without remounting the wizard» |
| `4943422622` | Back/Forward مرورگر بدون Unsaved-Guard اجرا می‌شد | معتبر | `shouldDeferExternalChange` + `pendingExternal`/`acceptPending`/`rejectPending`؛ دیالوگ واحد پوسته؛ `cancelNavigation` آدرس را برمی‌گرداند | تست‌های «guards a browser Back…» و «applies the guarded browser Back…» + ۷ تست `useVendorRoute.test.tsx` (بازتولید) |
| `4943422632` | اپراتور با مجوز `read` نمی‌توانست Setup موجود را باز کند | معتبر | `customerSetup: ['vendor.customers.read']` + `canOpenRoute` (ساخت تازه = `manage`) | تست «opens an existing setup read-only but requires manage…» + دو تست `vendorRoutes.test.ts` (بازتولید) |
| `4944411273` | Handoff ادعا می‌کرد هر چهار اصلاح تست بازتولید دارند | معتبر | بخش ۵.۱ اصلاح شد؛ تفکیک «اصلاح‌شده» و «پوشش‌داده‌شده» اضافه شد | همین سند |
| `4944411289` | ادعای «هیچ ادعای تستی ضعیف نشد» نادرست بود (استثنای `act`) | معتبر | بخش ۵.۲ اصلاح شد و ادعای Console صریحاً «باریک‌تر» توصیف شد | همین سند |
| `4944411306` | فرم Provisioning نسبت به Draft هشدار نمی‌داد | معتبر | `draftDirty` + `useUnsavedChanges(draftDirty, 'provisioning-draft-<customerId>')`؛ شرط شامل مقدارها (نه فقط `touched`) | `App.provisioningDraft.test.tsx` (۲ تست، اولی پیش از اصلاح Fail) |
| `4944411321` | hop فقط پس از پذیرش Guard ثبت شود | معتبر | `onNavigateSection(section, { onAccepted })`؛ `retainedHopSection` داخل `onAccepted` | «keeps the setup form mounted only for the prerequisite hop it started» + تست محافظت‌نشده در `App.navigation.test.tsx` |
| `4944411337` | پس از انتشار idهای Setup، Wizard دوباره Bootstrap می‌شد و GET قدیمی می‌توانست پیشرفت جدید را بازنویسی کند | معتبر | Bootstrap وقتی هدف برابر Setup بارگذاری‌شده است رد می‌شود + `setupEpochRef` (پاسخ دیررس اعمال نمی‌شود) | `CustomerSetupWizard.bootstrap.test.tsx`: ۱ تست بازتولید + ۲ تست نگهبان |
| `4944411348` | `popstate` و `hashchange` هر دو یک گذار را می‌شمارند (Remount/دوبار رندر) | معتبر | یک `sync()` مشترک + مقایسه با `appliedHrefRef`/`appliedHashRef` | تست «renders one browser transition once…» (بازتولید) |

نتیجهٔ اجرا در پایان این دور: `npx vitest run` → **۴۶ فایل / ۴۸۲ تست موفق**؛ `npm run typecheck` بدون
خطا؛ `npm run build` موفق؛ بودجهٔ JS gzip ۹۶٫۶۴۹ بایت (سقف ۱۰۲٫۴۰۰) و CSS gzip ۱۷٫۴۶۱ بایت
(سقف ۲۰٫۴۸۰).

## ۵.۴) یافته‌های CodeRabbit — دور چهارم (۶ Thread روی commit `a7d5065`)

| Thread | یافته | حکم | اصلاح | شاهد |
| --- | --- | --- | --- | --- |
| `4945409730` | دستور بازتولید در همین سند `HEAD` را بازگردانی می‌کرد که خودش اصلاح را دارد | معتبر (مستندات) | بخش ۵.۳ با commit پیش از اصلاح (`4d7dbbf`) و فهرست صریح فایل‌های مبدأ بازنویسی شد | همین سند |
| `4945409754` | اگر اپراتور پس از Back دکمهٔ Forward را بزند، گذار پارک‌شده حذف می‌شود اما دیالوگ باز می‌ماند و «ادامه» هیچ کاری نمی‌کند | معتبر | `externalDialogRef` + افکت: ناپدیدشدن `pendingExternal` دیالوگِ همان گذار را می‌بندد (دیالوگ ناوبری داخلی دست‌نخورده می‌ماند) | تست «closes the navigation prompt when the parked transition disappears» (پیش از اصلاح Fail) |
| `4945409770` | افکت Guard به شیء `navGuard` (که هر رندر بازساخته می‌شود) وابسته بود؛ در گذار پارک‌شده، هر رندر اکشن را دوباره ثبت می‌کرد | معتبر | `guard`/`cancel` (callbackهای پایدار) از هوک جدا شدند و افکت به همان‌ها وابسته است | تست «arms the parked transition once instead of on every render» — پیش از اصلاح ۹۳ خطای Console شامل «Maximum update depth exceeded»؛ پس از اصلاح صفر |
| `4945409780` | گذار پاک می‌توانست مقصد پارک‌شدهٔ قدیمی را باقی بگذارد و بعداً مقصد تازه را با آدرس قدیمی رندر کند | معتبر | در شاخهٔ اعمال بدون تأخیر، `dropPending()` پیش از `apply` صدا زده می‌شود | تست «lets a later clean transition supersede a parked one» (پیش از اصلاح Fail) |
| `4945409791` | تغییر «نوع شرکت» در فرم Provisioning نه `touched` می‌شد نه در شرط کثیف‌بودن دیده می‌شد | معتبر | شرط به `isProvisioningDraftDirty` منتقل شد و `companyType !== 'independent'` را شامل می‌شود (مقدار اولیه همچنان پاک است) | تست واحد «counts a changed company type…» |
| `4945409804` | زیرسیستم‌های خودکارِ لایسنس (بدون دخالت کاربر) فرم را کثیف می‌کردند و هشدار بی‌مورد می‌دادند | معتبر | `subsystems.length > 0` از شرط حذف شد؛ تغییر کاربر با `markTouched('subsystems')` پوشش داده می‌شود | تست واحد «does not treat license-driven subsystem defaults as an edit» |

نکتهٔ صداقت: دو تست واحد مربوط به شرط کثیف‌بودن، تابع تازهٔ `isProvisioningDraftDirty` را می‌سنجند؛ شرط
پیشین به‌صورت inline داخل کامپوننت بود و قابل فراخوانی مستقیم نبود، بنابراین «Fail پیش از اصلاح» برای این
دو تست به‌صورت رفتاری بازتولید نشده است و ادعا نمی‌شود.

اجرای نهایی این دور: `npx vitest run` → **۴۷ فایل / ۴۸۹ تست موفق**؛ `tsc --noEmit` پاک؛ `npm run build`
موفق؛ JS gzip ۹۶٬۶۹۲ بایت (سقف ۱۰۲٬۴۰۰)؛ CSS gzip ۱۷٬۵۹ کیلوبایت؛ `check_static_assets.py` PASS.

## ۶) موارد اجرانشده اما بدون Merge

- Merge به `main` و Deploy انجام نشد (نیازمند اجازهٔ مالک؛ طبق بخش ۱۱.۶ درخواست اجازه شده است).
- E2E مرورگری به‌صورت محلی اجرا نشد؛ نتیجهٔ `e2e` در CI سبز است.
- `tests/vendor-ui` (node) محلی اجرا نشد؛ همان مراحل در CI (`build-test-package`) سبزند.

## ۷) بخش‌های ۲، ۴ و ۵ مأموریت — وضعیت صادقانه

این بخش‌ها در این تحویل **پیاده‌سازی نشده‌اند** و ادعای انجام آن‌ها نمی‌شود. دلیل، محدودیت محیط است،
نه تصمیم معماری:

- `dotnet` در این سندباکس نصب نیست (`dotnet: command not found`) و دانلود SDK هم بسته است
  (`builds.dotnet.microsoft.com` و `api.nuget.org` از طرف پروکسی رد می‌شوند، TLS شکست می‌خورد).
  بنابراین هیچ Build/Test/typecheck برای C# ممکن نبود.
- بخش دوم (Automatic Vendor Signing Bootstrap) به Windows CNG/KSP، Certificate Store ماشین، ACL
  هویت سرویس ویندوز و آزمون واقعی امضا نیاز دارد؛ حتی با SDK هم در Linux قابل تأیید نیست.
- قواعد این مأموریت (و `AGENTS.md`) نگارش کد C# بدون Build/Test را و ادعای «موفق» را ممنوع می‌کند؛
  بنابراین کد تأییدنشده تولید نشد.

### ۷.۱ تحلیل کد برای بخش چهارم (نصب مشتری و انتخاب لایسنس)

مسیر واقعی فهرست لایسنس در Wizard:

1. Frontend: `ProvisioningForm.tsx` → `GET /api/vendor/provisioning-requests/eligible-licenses?customerId=…&installationId=…`
   و پیام «برای این نصب لایسنس معتبری پیدا نشد» فقط وقتی نمایش داده می‌شود که هم `items` و هم
   `blockedItems` خالی باشند (`ProvisioningForm.tsx` ~۷۶۵ و ~۸۳۱).
2. Endpoint: `Vendor/Vendor.Host/Authorization/VendorProvisioningEndpoints.cs` (~۴۷۲). فیلتر پرس‌وجو:

```csharp
.Where(item => item.CustomerId == customer.Id && item.Status == "Issued" &&
    (item.InstallationId == null || item.InstallationId == installation.Id))
```

3. سپس برای هر ردیف `VendorProvisioningLicenseResolver.ResolveLatestAsync` اجرا می‌شود؛ اگر Binding
   رد شود، ردیف در `blockedItems` می‌رود (پیام متفاوتی در UI) و «لایسنس معتبری پیدا نشد» نمایش
   داده نمی‌شود.

نتیجهٔ دقیق: پیام مشاهده‌شده یعنی **پرس‌وجو صفر ردیف برگرداند**، نه اینکه resolver رد کرده باشد.
سه شرط ممکن است صفر شدن را توضیح دهد و بدون دادهٔ واقعی Vendor DB نمی‌توان میان آن‌ها قطعی داوری کرد:

- `Status` لایسنس `"Issued"` نیست (پیش‌نویس یا در انتظار تأیید/امضا)؛ مقدار `"Issued"` فقط پس از
  تأیید در `VendorLicenseIssuanceService.cs` (~۱۰۲) ست می‌شود.
- `License.InstallationId` به نصب دیگری از همان مشتری اشاره می‌کند (نصب جدیدی که در مرحلهٔ ۲ ویزارد
  ساخته شده) و شرط `item.InstallationId == installation.Id` رد می‌شود.
- `CustomerId` درخواست با مشتری لایسنس یکی نیست.

اصلاح درست نیازمند یکی از این دو است و هر دو نیاز به اجرای Backend/داده دارند: (الف) پیام‌های
تشخیصی دقیق‌تر و قابل‌اقدام از سرور (کد خطای پایدار + دلیل هر ردیف ردشده)، (ب) بازبینی قاعدهٔ
Binding نصب برای لایسنس‌های `InstallationId == null` و نصب‌های چندگانه. هیچ‌کدام بدون Build/Test
سرویس‌های Vendor قابل تحویل نیست.

### ۷.۲ تحلیل کد برای بخش پنجم (Trade / `TRADE_IMPORT`)

- `Server/Infrastructure/Trade/CompanyModuleTradeEntitlement.cs`،
  `Server/Infrastructure/Access/CompanyModuleRuntimeGate.cs`،
  `Server/Infrastructure/Access/ModuleEnforcementPolicy.cs` و پیاده‌سازی موجود، ارزیابی را
  Company-محور انجام می‌دهند (مطابق D-059 و قرارداد v2/v3؛ D-094 فقط سیاست Migration است — همان
  تصحیحی که در #988 انجام شد).
- حالت A (مشتری حقیقی بدون Company) در Runtime فعلی Scope فردی ندارد؛ افزودن آن تغییر معماری و
  Migration/تصمیم مالک می‌خواهد و طبق `AGENTS.md` بخش ۵.۲ بدون Issue/تأیید صریح مجاز نیست.
- در این PR هیچ تغییری در Gate، Policy، entitlement یا مسیرهای Trade انجام نشد؛ نه `True` شد و نه
  حذف. تعریف ماتریس سه‌حالته و تست‌های Isolation آن (بخش ۵.۱ و ۷) نیازمند اجرای `dotnet test` است.

### ۷.۳ تحلیل کد برای بخش دوم (Signing Bootstrap)

- امروز مسیر آماده‌سازی، CLI است: `WindowsCngSigningCertificateCommand` /
  `WindowsCngSigningCertificateCreation` (ساخت گواهی، خروجی Public Key، دستورهای بعدی) و Provider
  پیش‌فرض در `Program.cs` (~۳۲۷) `UnavailableLicenseSigningProvider` است؛ یعنی تا وقتی کلید و Trust
  ثبت نشده باشد، تأیید لایسنس با همان پیام «Signing Provider is not ready» رد می‌شود.
- یک `AutomaticVendorSigningBootstrap` واقعی باید: سه Purpose مستقل بسازد (License/Provisioning/
  OperationalCommand)، Idempotent باشد، Trust را از کلید عمومی متناظر ثبت کند، Health Check واقعی
  (امضا+Verify+دسترسی+انقضا) داشته باشد، در Bootstrap اولیهٔ Production با هویت اپراتور و Audit
  انجام شود و UI وضعیت داشته باشد. این کار به Windows CNG/KSP و آزمون روی ویندوز نیاز دارد و در
  این محیط نه Build می‌شود و نه Test؛ بنابراین صرفاً مستند شد تا در PR مستقل با محیط ویندوزی و
  Issue مشخص انجام شود.

## ۸) ریسک‌ها و کارهای باقی‌مانده

1. مسیرهای Hash-based (`#/…`) با لینک‌های قدیمی بدون hash سازگارند (به نمای کلی می‌روند) اما لینک
   عمیق فقط با hash کار می‌کند.
2. نشست‌هایی که `permissions` ندارند، برای بخش‌های پشت مجوز صفحهٔ «دسترسی مجاز نیست» می‌بینند؛ این
   رفتار عمدی و هم‌راستا با پنهان‌بودن آیتم منو است.
3. گارد ماشینی «منو ↔ جدول Route» اضافه نشد؛ تست «هر آیتم منو یک URL یکتا» بخشی از آن را پوشش می‌دهد.
4. بخش‌های ۲، ۴ و ۵ مأموریت باز است و به محیط ویندوزی/.NET و تصمیم مالک (Scope فردی Trade) نیاز دارد.
