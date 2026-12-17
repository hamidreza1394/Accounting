# ناوبری، مسیرها و چرخهٔ عمر Wizard در پنل فروشنده (Vendor.Web)

این سند قرارداد واقعی ناوبری `Vendor/Vendor.Web` را پس از اصلاح ۲۰۲۶-۱۲-۱۶ ثبت می‌کند.
منبع حقیقت، کد است: `src/lib/vendorRoutes.ts`، `src/lib/useVendorRoute.ts`، `src/App.tsx` و
`src/BusinessLists.tsx`.

## ۱) مشکل قبلی (بازتولیدشده)

پیش از این اصلاح، پوستهٔ پنل هیچ Route نداشت و فقط یک state به نام `activeSection` داشت:

- با کلیک روی آیتم سایدبار، عنوان و آیتم فعال تغییر می‌کرد اما URL ثابت می‌ماند؛ Refresh همیشه به
  «نمای کلی» برمی‌گشت و Back/Forward مرورگر کاری نمی‌کرد.
- `BusinessLists` یک نمونهٔ ثابت (بدون `key`) بود و state فرم‌های درون‌صفحه‌ای بین چهار صفحهٔ تجاری
  منتقل می‌شد. نتیجهٔ عملی: فرم «تنظیم راه‌اندازی مشتری» (ProvisioningForm) که در صفحهٔ
  «مشتریان تجاری» باز شده بود، پس از رفتن به «نصب‌ها» یا «مجوزها» همان‌جا روی صفحهٔ جدید می‌ماند —
  یعنی آیتم سایدبار عوض می‌شد ولی محتوای Wizard قبلی روی صفحه باقی می‌ماند.
- URL ناشناخته هیچ صفحه‌ای نداشت (پوستهٔ خالی) و صفحه‌های پشت مجوز (فروش و پرداخت، درخواست‌های
  تأیید، فرمان‌های عملیاتی، وضعیت چرخه، راه‌اندازی مشتری) تنها با پنهان‌شدن آیتم منو کنترل می‌شدند؛
  باز کردن مستقیم URL آن‌ها همان صفحه را رندر می‌کرد.

## ۲) قرارداد Routeها

مسیریابی **hash-based** است (`#/installations`): `Vendor.Web` به شکل فایل ایستا توسط
`Vendor.Host` سرو می‌شود و بازنویسی سمت سرور برای هر مسیر ندارد؛ Hash بدون تغییر Host، Deep Link،
Refresh و Back/Forward را ممکن می‌کند و وابستگی جدیدی هم لازم نیست.

| بخش (`VendorSection`) | URL | مجوز لازم (هم‌راستا با `RequireAuthorization` سرور) |
| --- | --- | --- |
| `overview` | `#/` | — (فقط برای نشست واردشده) |
| `customers` | `#/customers` | `vendor.customers.read` |
| `installations` | `#/installations` | `vendor.installations.read` |
| `licenses` | `#/licenses` | `vendor.licenses.read` |
| `contracts` | `#/contracts` | `vendor.contracts.read` |
| `sales` | `#/sales` | `vendor.payments.read` |
| `approvals` | `#/approvals` | `vendor.approvals.read` |
| `operationalCommands` | `#/operational-commands` | `vendor.operational-commands.read` |
| `readiness` | `#/readiness` | `vendor.customers.read` |
| `customerSetup` | `#/customer-setup?customerId=…&setupId=…` | `vendor.customers.read`؛ ساخت تازه (`#/customer-setup` بدون شناسه) هم `vendor.customers.manage` |
| `customerProfile` | `#/customer-profile?customerId=…` | `vendor.customers.read` |
| `security` | `#/security` | — (Self-service: `/api/auth/authenticators`، `/api/auth/passkeys` و `/api/auth/sessions` و تغییر گذرواژه فقط نیازمند نشست معتبر است؛ پنل‌های مدیریتی داخل صفحه با `vendor.administrators.manage` کنترل می‌شوند) |
| `securityOps` | `#/security-ops` | `vendor.audit.read` (`/api/admin/audit/*`, `/api/admin/system-readiness`) |

### ۲.۱) گروه‌های سایدبار (هفت گروه کاربردی)

| # | گروه | صفحه‌ها | مجوز گروه |
| --- | --- | --- | --- |
| ۱ | نمای کلی | `overview` | — |
| ۲ | مشتریان و راه‌اندازی | `customers`، `customerSetup`، `readiness` | `vendor.customers.read` |
| ۳ | نصب و مجوزها | `installations`، `licenses` | `vendor.installations.read` / `vendor.licenses.read` |
| ۴ | قرارداد و مالی | `contracts`، `sales` | `vendor.contracts.read` / `vendor.payments.read` |
| ۵ | عملیات و تأییدها | `operationalCommands`، `approvals` | `vendor.operational-commands.read` / `vendor.approvals.read` |
| ۶ | کاربران و دسترسی | `security` (امنیت حساب؛ پنل‌های مدیریتی داخلی با `vendor.administrators.manage`) | — |
| ۷ | ممیزی و پایداری | `securityOps` | `vendor.audit.read` |

قاعده: هر گروه فقط صفحه‌هایی را نشان می‌دهد که نشست مجوزشان را دارد؛ گروهی که هیچ صفحهٔ مجازی
ندارد **کاملاً حذف** می‌شود (نه غیرفعال و نه خاکستری). منبع این مدل `visibleNavGroups(permissions)`
در `src/lib/vendorRoutes.ts` است و پوسته هیچ فهرست موازی نگه نمی‌دارد.

نکتهٔ مهم (Self-service): صفحهٔ «امنیت و احراز هویت» عمدتاً امنیت **خود اپراتور** است (Authenticator،
Passkey، نشست‌ها، تغییر گذرواژه) و Endpointهای آن `/api/auth/*` هستند که فقط نشست معتبر می‌خواهند.
بنابراین این صفحه نباید پشت `vendor.administrators.manage` بسته شود؛ پنل‌های مدیریتیِ همان صفحه
(نقش‌ها، قفل حساب‌ها، SMTP، بازیابی مالک) داخل کامپوننت با همان مجوز کنترل می‌شوند.

آیتم «راه‌اندازی مشتری جدید» یک URL بدون شناسه (`#/customer-setup`) را باز می‌کند که یک Setup جدید
POST می‌کند؛ پس در سایدبار هم فقط با `vendor.customers.manage` نمایش داده می‌شود
(`canOpenSidebarDestination`). باز کردن یک Setup موجود با URL `?setupId=` همچنان با `read` مجاز است.
کاشی‌های داشبورد (`VendorLiveMetricsPanel`) هم همان مجوز مقصد را رعایت می‌کنند و کاشیِ بدون مجوز
غیرقابل کلیک است (نه اینکه کاربر را به صفحهٔ «دسترسی مجاز نیست» بفرستد).

**مجوز غایب = بسته، نه آزاد (برای صفحه‌هایی که مجوز می‌خواهند):** `VENDOR_SECTION_PERMISSIONS` روی
همهٔ صفحه‌ها کامل است؛ برای هر صفحه‌ای که فهرست مجوزش خالی نیست، `canOpenSection` با
`[]`/`undefined`/فهرست ناقص مقدار `false` برمی‌گرداند. دقیقاً دو صفحه فهرست مجوز خالی دارند و
عمداً برای **هر نشست احرازشده** باز می‌مانند: `overview` (فقط شمارش‌های عملیاتی) و `security`
(امنیت شخصی اپراتور روی `/api/auth/*`)؛ پنل‌های مدیریتی همان صفحه داخل کامپوننت با
`vendor.administrators.manage` بسته می‌شوند. این استثنا به‌معنای «مجوز خالی = دسترسی» نیست: صفحه‌های
داده‌ای مثل `customers`، `installations`، `licenses`، `contracts`، `sales`، `approvals`،
`operationalCommands` و `securityOps` با مجوز خالی بسته‌اند (پیش‌تر این صفحه‌ها بدون ورودی در نگاشت
«عمومی» تلقی می‌شدند و یک لینک Bookmark صفحه‌ای را رندر می‌کرد که همهٔ درخواست‌هایش از API با 403
برمی‌گشت). مرجع نهایی دسترسی همچنان خود API است.

قواعد:

1. URL منبع حقیقت است؛ `activeSection` از `route.section` مشتق می‌شود. هیچ state موازی برای «صفحهٔ
   فعال» وجود ندارد.
2. شناسه‌های `customerId` و `setupId` در URL می‌آیند تا Refresh یا لینک اشتراکی، همان مشتری را باز
   کند. این شناسه‌ها opaque هستند و اعتبار/مجوزشان همچنان در سرور بررسی می‌شود.
3. مسیر ناشناخته → صفحهٔ «صفحه یافت نشد» با دکمهٔ بازگشت (نه پوستهٔ خالی).
3.1. `useVendorRoute` شمارندهٔ `locationRevision` را فقط برای تغییرهایی زیاد می‌کند که خودِ پوسته
   انجام نداده است (Back/Forward، ویرایش دستی hash، لینک چسبانده‌شده). صفحه‌های مشتری با
   `locationRevision:customerViewKey` key می‌شوند؛ پس پرش به مشتری دیگر صفحهٔ تازه می‌سازد، اما
   نوشتن شناسهٔ همان رکوردِ روی صفحه در URL باعث Remount و از دست رفتن draft نمی‌شود.
3.2. Wizard راه‌اندازی پس از ساخت مشتری/Setup شناسه‌ها را با `history.replaceState` (بدون ورودی
   تاریخچه) در URL می‌نویسد تا Refresh همان راه‌اندازی را باز کند.
3.3. `canOpenRoute(route, permissions)` جای `canOpenSection` را در پوسته گرفته است: مجوز بخش + هدفِ
   آدرس. `#/customer-setup?setupId=…` (یا `?customerId=…`) با مجوز `read` باز و فقط‌خواندنی است، چون
   GET همان Setup فقط `read` می‌خواهد؛ مسیر بدون شناسه یک Setup تازه POST می‌کند و `manage` لازم
   دارد. سایر بخش‌ها همان قاعدهٔ قبلی را دارند.
4. مسیر پشت مجوز که نشست آن را ندارد → «دسترسی به این صفحه مجاز نیست» و هیچ درخواست داده‌ای انجام
   نمی‌شود. مجوزدهی نهایی همان است که API اعمال می‌کند؛ این لایه فقط رندر صفحه را می‌بندد.
5. `#/customer-profile` بدون `customerId` → «نشانی صفحه ناقص است».
6. `#recovery=reset&uid=…&token=…` لینک بازیابی گذرواژه است، نه Route پنل: پس از پاک‌شدن hash،
   روتر با یک رویداد `hashchange` همگام می‌شود تا پنل روی صفحهٔ «یافت نشد» نماند.

## ۳) چرخهٔ عمر فرم‌ها و Wizard

- هر صفحهٔ تجاری فقط فرم‌های خودش را رندر می‌کند؛ ردیف‌های فهرست با `dataSection` به همان صفحه
  محدود می‌شوند تا فریم اولِ صفحهٔ جدید، جدول صفحهٔ قبلی را نشان ندهد.
- فرم «تنظیم راه‌اندازی مشتری» فقط روی دو صفحه زنده می‌ماند: صفحه‌ای که از آن باز شده
  (`provisioningOriginSection`) و صفحهٔ پیش‌نیازی که خود فرم درخواست کرده (`retainedHopSection`).
  هر تغییر بخش دیگر از سایدبار، فرم را می‌بندد. این رفتار، هم باگ «ماندن Wizard روی صفحهٔ دیگر» را
  برمی‌دارد و هم حفظ draft در مسیر «رفتن به مدیریت نصب‌ها» را نگه می‌دارد. بازگشت به صفحهٔ مبدأ،
  «گردش تمام‌شده» را پاک می‌کند؛ پس بازدید بعدی از بخش پیش‌نیاز با سایدبار، فرم را باز نمی‌کند.
- نشانگر «در حال ثبت…» تغییر وضعیت نصب به درخواستِ خودش تعلق دارد و ریست بخش آن را آزاد نمی‌کند؛
  بنابراین درخواست دوم هم‌زمان با اولی آغاز نمی‌شود.
- Wizard راه‌اندازی مشتری صفحهٔ مستقل `#/customer-setup` است و با تغییر بخش، unmount می‌شود.
- گارد «تغییرات ذخیره‌نشده» حالا هر سه راه خروج را می‌پوشاند: کلیک سایدبار/پرش سایدبار (از طریق
  `navigate`) و Back/Forward مرورگر یا ویرایش دستی hash (از طریق `sync`). اگر فرمی کثیف باشد،
  `useVendorRoute({ shouldDeferExternalChange })` گذار مرورگر را «پارک» می‌کند
  (`pendingExternal`)، همان دیالوگ واحد پوسته نمایش داده می‌شود (یک‌بار برای هر گذار، نه هر رندر)، گذار
  پارک‌شده با یک گذار پاکِ بعدی جایگزین می‌شود و اگر خودش ناپدید شود (مثلاً Forward) دیالوگ بسته می‌شود،
  و «ماندن و بررسی»
  (`rejectPending`) آدرس را با `history.replaceState` به مسیر رندرشده برمی‌گرداند؛ «ادامه» فقط آدرس
  درخواست‌شده را اعمال می‌کند.
- فرم «تنظیم راه‌اندازی مشتری» در رجیستری تغییرات ذخیره‌نشده ثبت می‌شود
  (`useUnsavedChanges(draftDirty, 'provisioning-draft-<customerId>')`). قاعده در
  `isProvisioningDraftDirty` (در `src/lib/provisioningValidation.ts`) است: `touched`، هر مقدار غیرخالی
  (نام شرکت، مدیر، ایمیل، ارجاع شرکت مادر)، `companyType !== 'independent'` و `fiscalTitleEdited`.
  زیرسیستم‌ها به‌تنهایی Draft نیستند، چون فرم آن‌ها را از لایسنس انتخاب‌شده پر می‌کند و تغییر کاربر با
  `markTouched('subsystems')` ثبت می‌شود.
- Wizard راه‌اندازی اگر هدف آدرس دقیقاً همان Setup بارگذاری‌شده باشد، دوباره Bootstrap نمی‌شود؛ این
  همان لحظه‌ای است که پوسته شناسه‌های تازه‌ساخته را در URL می‌نویسد. علاوه بر آن، هر پاسخ GET/فهرست
  فقط وقتی اعمال می‌شود که `setupEpochRef` تغییر نکرده باشد، تا پاسخ دیررس، پیشرفت تازه‌تر (ذخیره یا
  لینک) را بازنویسی نکند.
- ثبت hop پیش‌نیاز فقط پس از پذیرش گارد انجام می‌شود: `onNavigateSection(section, { onAccepted })`
  و `retainedHopSection` داخل `onAccepted` تنظیم می‌شود؛ پس «ماندن» هیچ hop نیمه‌کاره‌ای جا نمی‌گذارد.

## ۴) تست‌های نگهبان

| فایل | پوشش |
| --- | --- |
| `src/App.navigation.test.tsx` | تغییر محتوا و URL با کلیک منو، Deep Link، Refresh، 404، مسیر پشت مجوز، Back/Forward، **Guard شدن Back مرورگر (لغو → بازگشت آدرس، تأیید → اعمال)**، **Setup موجود با مجوز read و رد مسیر ساخت تازه**، **حفظ نشانگر درخواست وضعیت در جابه‌جایی بخش‌ها**، جدا شدن Wizard از بخش‌های دیگر، حفظ draft فقط در hop مجاز، یکتا بودن URL هر آیتم منو، نبود `console.error` واقعی (هشدارهای `act()` خودِ Test Harness مستثناست) |
| `src/lib/useVendorRoute.test.tsx` | یک‌بار رندر شدن هر گذار مرورگر (dedupe `popstate`+`hashchange`)، نشمردن ناوبری خود پوسته در `locationRevision`، `replace` بدون ورودی تاریخچه، پارک/پذیرش/رد گذار مرورگر، پاک شدن گذار پارک‌شده با ناوبری پوسته، **جانشینی گذار پارک‌شده با گذار پاکِ بعدی** |
| `src/App.browserGuardLoop.test.tsx` | نبود حلقهٔ به‌روزرسانی («Maximum update depth exceeded») و یک دیالوگ برای هر گذار پارک‌شده |
| `src/App.provisioningDraft.test.tsx` | هشدار Draft فرم Provisioning (تایپ بدون blur)، حفظ مقادیر با «ماندن»، رفتن با «ادامه»، نبود هشدار برای فرم پاک |
| `src/CustomerSetupWizard.bootstrap.test.tsx` | Bootstrap نشدن پس از انتشار شناسه‌ها، حفظ پیشرفت/RowVersion، بارگذاری هدف واقعاً جدید، نادیده‌گرفتن پاسخ دیررس هدف رهاشده |
| `src/lib/vendorRoutes.test.ts` | Parse/Build همهٔ مسیرها، Round-trip، مسیر ناشناخته، شناسه‌های opaque، گیت مجوز، لینک ناقص، تشخیص fragment بازیابی |
| `src/App.test.tsx` (موجود) | سرریز رفتار قبلی: حفظ فرم در hop پیش‌نیاز، هشدار تغییرات ذخیره‌نشده، حالت‌های API |

`src/test/setup.ts` پس از هر تست hash را به `/` برمی‌گرداند تا مسیر یک تست به تست بعدی سرریز نکند.

## ۵) محدودیت‌های شناخته‌شده

- مسیریابی فعلی hash-based است، نه history-based؛ چون `Vendor.Host` برای مسیرهای SPA بازنویسی
  ندارد. مهاجرت به history-based نیازمند بازنویسی سمت Host است و در این دامنه انجام نشد.
- منوی سایدبار همچنان به‌صورت شرطی با `permissions` ساخته می‌شود؛ جدول Route و منو از یک منبع
  (همان آرایهٔ `items` در `App.tsx` + `VENDOR_SECTION_PATHS`) تغذیه می‌شوند اما یک گارد ماشینی
  که عدم انحراف این دو را تضمین کند در این تغییر اضافه نشد.

## ۴) مدیریت مشتری با یک اپراتور مجاز (بدون زنجیرهٔ تأیید تکراری)

- **گارد نسل عملیات (Operation Generation):** هر بار باز شدن یا بسته‌شدن دیالوگ وضعیت مشتری یک
  نسل تازه می‌گیرد (`statusGenerationRef` در `BusinessLists`). هر پاسخ سرور همراه با شناسهٔ مشتری و
  شمارهٔ نسل همان چرخه به میزبان برمی‌گردد و فقط وقتی اعمال می‌شود که هم شناسه و هم نسل هنوز معتبر
  باشند؛ پس پاسخ دیررس یک چرخهٔ بسته‌شده (حتی برای همان مشتری) نمی‌تواند دیالوگ تازه را ببندد،
  پیام تازه را بازنویسی کند یا وضعیت `busy` چرخهٔ جاری را تغییر دهد. گارد فقط بر `customerId`
  کافی نیست، چون دو بار باز کردن دیالوگ همان مشتری شناسهٔ یکسانی دارد.
- **تعلیق/فعال‌سازی مشتری** از منوی ردیف (`components/RowActionsMenu.tsx`) با
  `components/CustomerStatusDialog.tsx` انجام می‌شود: `POST /api/vendor/approvals/status-change`
  سپس `POST /api/vendor/approvals/{id}/decision`. طبق D-109 همان اپراتور مجاز (دارای
  `vendor.approvals.request` و `vendor.customers.manage`) می‌تواند درخواست خودش را تصمیم بگیرد.
  حالت‌های واقعی به‌صورت جداگانه گزارش می‌شوند:
  1. تصمیم انجام نشد ولی Approval هنوز `Pending` است → شناسه و RowVersion همان Approval نگه داشته
     می‌شود و دکمهٔ «تصمیم دوباره همین درخواست» همان تصمیم را تکرار می‌کند (نه ثبت درخواست دوم که
     با `approval_already_pending` رد می‌شد).
  2. سرور `approval_resource_stale` / `approval_already_decided` (یا `404`) داد → این پاسخ‌ها فقط
     **پس از Commit** برمی‌گردند (Approval به `Stale` رفته یا اپراتور دیگری تصمیم گرفته است)؛ پس
     تصمیم دیگر ممکن نیست، هرگز «در انتظار تصمیم» گزارش نمی‌شود، Approval نگه‌داشته‌شده پاک می‌شود،
     فهرست تازه می‌شود و پیام «درخواست قبلی بسته شد» نمایش داده می‌شود.
  2.1. `stale_approval_version` و `stale_approval_or_resource_version` **پایانی نیستند**: این کدها از
     `DbUpdateConcurrencyException` و پیش از `tx.CommitAsync` برمی‌گردند، یعنی تراکنش Rollback شده و
     Approval هنوز `Pending` است (شاید با RowVersion تازه). UI آن‌ها را تطبیق می‌دهد: با
     `pending/customer` همان Approval با نسخهٔ تازه دوباره خوانده و تصمیم‌گیری تکرار می‌شود.
  3. پاسخ تصمیم از دست رفت (خطای شبکه) → با
     `GET /api/vendor/approvals/pending/customer/{id}` تطبیق داده می‌شود: اگر Approval هنوز
     `Pending` باشد همان تصمیم قابل تکرار است، و اگر دیگر Pending نباشد «نتیجه نامشخص است» گزارش
     می‌شود (هرگز ادعا نمی‌شود «هیچ تغییری رخ نداد») و فهرست از سرور تازه می‌شود.
- **حفظ Approval پذیرفته‌شده (فراتر از یک چرخه):** شناسه و RowVersion در state دیالوگ نمی‌مانند؛
  میزبان (`BusinessLists`) آن‌ها را به‌ازای هر `customerId` نگه می‌دارد (`statusApprovals`). پس
  بستن دیالوگ، خروج از صفحه یا تصمیم‌گیری ناتمام، Approval را از بین نمی‌برد: باز کردن دوبارهٔ همان
  مشتری همان درخواست را ادامه می‌دهد و **درخواست دوم ساخته نمی‌شود** (ایندکس یکتای Pending در
  `VendorApprovalRequests` هم آن را رد می‌کرد). این state فقط در حافظه است؛ در `localStorage` ذخیره
  نمی‌شود و پس از Refresh با همان Endpoint تطبیق بازیابی می‌شود.
- **بازیابی درخواستی که پاسخش گم شده:** پاسخ `POST /status-change` ممکن است نرسد، درحالی‌که رکورد
  `Pending` در سرور ثبت شده است. کلاینت پیش از هر تلاش دوباره،
  `GET /api/vendor/approvals/pending/customer/{customerId}` را صدا می‌زند و همان Approval را ادامه
  می‌دهد. این Endpoint فقط Approval درخواست‌کنندهٔ جاری برای همان مشتری را برمی‌گرداند
  (`RequestedByUserId`)، مجوز منبع (`vendor.customers.manage` با همان Resource Descriptor) را
  دوباره در سرور بررسی می‌کند، `Cache-Control: no-store` می‌دهد و تصویر تأییدیه‌های مشتریان دیگر یا
  اپراتورهای دیگر را افشا نمی‌کند. اگر چنین Approvalی پیدا نشود، UI ادعا نمی‌کند «ثبت انجام نشد»:
  درخواست ممکن است پیش از Lookup توسط اپراتور دیگری تعیین تکلیف شده باشد، پس نتیجه «قطعی نیست»
  گزارش و فهرست از سرور تازه می‌شود (ایندکس یکتای Pending هم از ثبت Approval تکراری جلوگیری می‌کند).
  اگر Approval با حساب جاری قابل بازیابی نباشد (مثلاً درخواست اپراتور دیگر)، UI همان را صریح می‌گوید و
  مسیر تأییدیه‌ها را پیشنهاد می‌کند.
- **تازه‌سازی فهرست مستقل از نسل دیالوگ:** موفقیت واقعی تصمیم، حتی وقتی پاسخش به یک Generation
  بسته‌شده تعلق دارد، فهرست مشتریان را باطل می‌کند (`onCustomerChanged` → `invalidateCustomerRows`)
  تا ردیف روی صفحه وضعیت قدیمی را نشان ندهد؛ اما همان پاسخ قدیمی دیالوگ تازه را نمی‌بندد و notice
  آن را بازنویسی نمی‌کند.
- **صدور مجوز در Wizard**: گام ۵ همان اپراتور مجاز را استفاده می‌کند
  (`/api/vendor/licenses/{id}/approval-request` + `/api/vendor/approvals/{id}/decision` با
  توضیح «تأیید صدور ... توسط همان اپراتور مجاز»).
- **Provisioning**: `ProvisioningForm` درخواست و تصمیم را پشت سر هم انجام می‌دهد؛ کارشناس مجاز
  با یک ورود، بدون رفتن به صفحهٔ تأییدها، بستهٔ امضاشده را می‌گیرد.
- **مواردی که عمداً تأیید انسانی می‌مانند** و در UI هم صریح‌اند: موافقت مشتری برای ساخت حساب
  اختصاصی SQL، عملیات مخرب/غیرقابل بازگشت روی داده، و انتقال/بازیابی سرور هنگام تغییر اساسی هویت
  نصب (با شواهد و تصمیم یک اپراتور مجاز، بدون تأیید نفر دوم). این‌ها در API همین Repository تحت
  کنترل همان فرایندها هستند و UI آن‌ها را شبیه‌سازی نمی‌کند.

## ۵) محدودیت‌های واقعی (شبیه‌سازی نشده)

1. **جست‌وجوی فهرست‌ها سمت سرور نیست**: Endpointهای فهرست Vendor فقط `page/pageSize/customerId`
   دارند. جست‌وجوی UI روی رکوردهای همان صفحه کار می‌کند و در همان‌جا هم نوشته شده است.
2. **حذف مشتری وجود ندارد**: API فروشنده فقط فعال/تعلیق می‌کند؛ دکمهٔ «حذف» ساخته نشده است.
3. **راه‌اندازی دیتابیس/مهاجرت مشتری سمت مشتری است**: Vendor.Web فقط مجوز، نصب، Provisioning و
   نتیجهٔ تأییدشده را می‌بیند. هیچ مرحله‌ای از Migration یا Provisioning سمت مشتری در مرورگر
   فروشنده شبیه‌سازی یا ادعا نمی‌شود؛ وضعیت واقعی همان است که با بستهٔ امضاشده برمی‌گردد.
4. **Payment verification** همچنان گردش‌کار مستقل با مجوز منبع خود (`vendor.payments.verify`) است
   (D-108) و در این UI حذف نشده است.

## ۶) شواهد تست

- `src/lib/vendorRoutes.test.ts` — کامل‌بودن نگاشت مجوز، بسته‌بودن در حالت بدون مجوز، هفت گروه و
  حذف گروه خالی، هایلایت والد برای پروندهٔ مشتری.
- `src/App.navGroups.test.tsx` — رندر هفت گروه با مجوز کامل، حذف گروه بدون مجوز، فقط «نمای کلی»
  برای نشست بدون Claim، رد Deep Link با نمایش مجوز غایب.
- `src/components/CustomerStatusDialog.test.tsx` — درخواست+تصمیم یک‌اپراتوره، تکرار همان Approval،
  بسته‌شدن Stale، بازیابی پس از پاسخ گم‌شدهٔ ساخت (`pending/customer`)، «قابل بازیابی نیست» برای
  Approval اپراتور دیگر، تطبیق تصمیم گم‌شده (Pending → تکرار، ناموجود → نتیجه نامشخص + تازه‌سازی
  فهرست) و گارد Generation.
- `src/BusinessLists.customers.test.tsx` — ادامهٔ Approval پس از بستن دیالوگ و باز کردن دوبارهٔ همان
  مشتری بدون درخواست دوم، جدایی کامل دو مشتری، تازه‌شدن فهرست وقتی تصمیم موفق به یک چرخهٔ بسته‌شده
  تعلق دارد، و بازگشت فوکوس به دکمهٔ عملیات ردیف.
- `Vendor/Vendor.Host.Tests/VendorCustomerMutationHttpIntegrationTests` — روی SQL Server واقعی:
  بازیابی `pending/customer/{id}` توسط درخواست‌کننده، `no-store`، 404 برای مشتری دیگر، 404 برای
  اپراتور دیگر (شناسهٔ Approval قابلیت نیست) و 404 پس از تصمیم‌گیری. ورود تعاملی اپراتور سوم در همین
  تست انجام نمی‌شود، چون سقف واقعی `vendor-auth-attempt` (۵ تلاش در دقیقه) یک کنترل تولیدی است؛ بُعد
  مجوز در `VendorPermissionAuthorizationTests` (همان Policy منبع: `customer` +
  `vendor.customers.manage`) و در `VendorBusinessMutationAuthorizationIntegrationTests` (۴۰۱ برای
  نشست ناشناس) پوشش داده می‌شود.
- `src/BusinessLists.customers.test.tsx` — منوی ردیف، گیت `vendor.approvals.request`، دیالوگ
  یک‌اپراتوره، جست‌وجوی صفحه‌محور، پنهان‌بودن همهٔ عملیات نوشتن برای نشست فقط‌خواندنی.
- `src/components/CustomerStatusDialog.test.tsx` — زنجیرهٔ request→decision، پیام صادقانهٔ صف
  تأیید در صورت رد تصمیم، پیام `approval_already_pending`، متن فعال‌سازی مجدد.
