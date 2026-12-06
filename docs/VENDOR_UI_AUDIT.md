# ممیزی رابط کاربری Vendor (Vendor.Web) — مبنای استانداردسازی UI

> **مبنا:** `main@1b551b455997f47ea29729b6eb29e9ce73dfb9c0` (۶ دسامبر ۲۰۲۶).
> **دامنه:** فقط `Vendor/Vendor.Web`. هیچ کد Backend، Migration یا Core بررسی یا تغییر داده نشده است.
> **وضعیت پایه (اجرای واقعی):** `npm ci` + `npm run typecheck` موفق؛ `npx vitest run` در `Vendor/Vendor.Web`: ۲۸ فایل، ۳۲۸ تست، همه passed.
> **هم‌پوشانی با کار جاری:** PR #898 (شاخهٔ `arena/26356e0b-accounting`) و PR #899 (انباشته روی #898) فایل‌های زیر را در Vendor.Web تغییر می‌دهند و این ممیزی/PRها **به آن‌ها دست نمی‌زنند** تا #898 تثبیت شود:
> `CompanyEntitlementsEditor.tsx`، `CustomerSetupWizard.tsx` (+test)، `LicenseForm.tsx` (+test)، `ProvisioningForm.states.test.tsx`، `lib/subsystemCatalog.ts` (+test).

**واژگان ستون وضعیت:** `کامل` / `ناقص` / `ندارد` / `نیاز به Backend`.

## ۱. ساختار فعلی (شواهد از کد)

| بخش | وضعیت | شاهد | PR هدف |
|---|---|---|---|
| Layout اصلی (`.workspace` → `aside.sidebar` + `section.main-area`) | ناقص | `App.tsx` ~۱۴۹۵؛ `.main-area` فقط `margin-right: 258px`؛ اسکرول روی `body` است نه ناحیهٔ محتوا | PR-A |
| Header اصلی (`.topbar`) | ناقص | `styles/index.css:1034` ارتفاع ۷۸px، **بدون `position: sticky`**؛ هنگام اسکرول بالا می‌رود. در ≤۸۲۰px ارتفاع ۷۰px | PR-A |
| عنوان و مسیر صفحه در Header | ناقص | فقط «پنل فروشنده / عنوان بخش» (`top-title`)؛ مسیر چندسطحی (breadcrumb) ندارد | PR-A |
| Sidebar | ناقص | `position: fixed`، عرض ثابت ۲۵۸px، حالت Active/Hover دارد؛ **قابلیت جمع‌شدن دسکتاپ ندارد**؛ موبایل با `translateX` + `scrim` کار می‌کند (≤۸۲۰px) | PR-A |
| فضای Sidebar در Tablet/پنجرهٔ کوچک | ناقص | فقط دو حالت: ۲۵۸px یا کشویی؛ حالت میانی (آیکن‌فقط) وجود ندارد | PR-A |
| Wizard Header (متمایز از Header اصلی) | ناقص | `CustomerSetupWizard` و `VendorOnboardingWizard` هر کدام عنوان خود را درون محتوا می‌چینند؛ مؤلفهٔ مشترک وجود ندارد | PR-B (جز #898) |
| Stepper | ناقص | `vw-setup-step` در `CustomerSetupWizard.tsx:363` با `aria-current="step"` و برچسب فارسی؛ `.fn-stepper-nav` **Sticky نیست**، در ≤۱۱۸۰px به ۲ ستون و در ≤۴۲۰px به ۱ ستون می‌شود (ارتفاع زیاد در موبایل) | PR-B (پس از #898) |
| Footer عملیات ثابت | **ندارد** | دکمه‌های فرم‌ها درون جریان محتوا هستند (`LicenseForm.tsx:611` و همتایان)؛ `dashboard-footer` فقط پانویس داشبورد است | PR-B |
| ذخیرهٔ پیش‌نویس در فرم‌ها | ناقص | پیش‌نویس به‌معنای «وضعیت `Draft` رکورد در Backend» است (لایسنس/قرارداد)؛ ذخیرهٔ خودکار فیلدهای نیمه‌کاره **وجود ندارد** و طبق مأموریت فقط در صورت سازگاری با معماری Draft مجاز است | PR-C/D (تصمیم لازم) |

## ۲. مؤلفه‌ها و رفتارها

| قابلیت | وضعیت | شاهد |
|---|---|---|
| Input/Select/تاریخ | کامل | `components/ui/form-primitives.tsx`، `SelectField.tsx`، `forms/managed-select.tsx`، `forms/vendor-field.tsx` |
| تقویم شمسی یکپارچه | کامل | `JalaliDateField.tsx` + `lib/jalali.ts` (استفادهٔ Contract/License/Provisioning/Sales/Commands) |
| Dialog / Drawer | ناقص | Dialog در چند صفحه (`CustomerProfile`، `BusinessLists`، `SecurityOperations`…) ad hoc؛ Drawer مشترک ندارد؛ مؤلفهٔ `@base-ui` Dialog یکپارچه ثبت نشده |
| Notification / Toast | ناقص | `InlineAlert` با `role=alert/status` (۱۰ فایل)؛ Toast سراسری وجود ندارد |
| Validation Inline | ناقص | `lib/provisioningValidation.ts` و پیام‌های فیلد در Provisioning/Customer؛ بقیهٔ فرم‌ها فقط خطای سطح فرم |
| Loading/Error/Empty/Success | ناقص | الگو در `BusinessLists`/`SchemaUpdateNotice` هست؛ استاندارد مشترک (مؤلفه) نیست |
| Unsaved Changes Guard | **کامل (PR-C) با استثنای ثبت‌شده** | `lib/unsavedChanges.ts` + `UnsavedChangesDialog`/`useUnsavedNavigationGuard`: هشدار خروج صفحه (`beforeunload`) + جابه‌جایی مراحل/بخش‌ها با دیالوگ «ماندن و بررسی»؛ حفظ draft میان مراحل (`CustomerSetupWizard` stepDrafts). استثنا: فرم‌های ویرایشِ موجود مقادیر را میان مراحل نگه نمی‌دارند (گارد با پیام صادقانه هشدار می‌دهد)؛ ویرایش‌های `ProvisioningForm` (گام ۶–۸ ویزارد) dirty ثبت نمی‌کنند (محدودهٔ PR-F) |
| جلوگیری از Duplicate Submit | کامل (الگو `busy`) | `disabled={busy}` در فرم‌ها؛ Idempotency-Key سمت Backend: نیاز به بررسی قرارداد در PR-D |
| RowVersion/ETag | کامل | `rowVersion` در Customer/Contract/Installation/License/Sales/Approvals |
| Progressive Disclosure «اطلاعات تکمیلی» | **کامل (PR-C)** | `components/forms/disclosure-section.tsx` در Customer/Contract/Installation (`customer-more`/`contract-more`/`installation-more`)؛ فیلدهای اجباری/حقوقی بیرون بخش؛ بازشدن خودکار روی خطای فیلد پنهان |
| Auto-fill (شمارهٔ لایسنس، Product Code، MaxCompanies/MaxUsers، Subsystems) | ناقص / **نیاز به Backend** | بخشی از آن دقیقاً دامنهٔ #898 است (`VendorProductCatalog`، `VendorLicensingOptions`)؛ تا تثبیت #898 متوقف |
| Focus Management / صفحه‌کلید | ناقص | `aria-current`، `aria-live` و تست axe (`axe-core` در devDependencies) وجود دارد؛ انتقال Focus پس از خطا/تغییر مرحله یکنواخت نیست |
| RTL | کامل | `:root{direction:rtl}`، `dir="rtl"` در Workspace؛ فونت محلی Vazirmatn |
| سیستم رنگ/Typography | کامل | متغیرهای `--primary: #163554` و… در `styles/index.css:13`؛ سرمه‌ای + سفید + تأکید طلایی |
| Responsive | ناقص | breakpointها: ۱۱۸۰، ۸۲۰، ۶۴۰، ۴۲۰ (+۹۶۰/۷۲۰ برای صفحهٔ خوش‌آمد)؛ اسکرین‌شات‌های واقعی هنوز گرفته نشده است |
| ارتفاع `100dvh` / `safe-area` | ناقص | `100dvh` در چند محل؛ `safe-area-inset` و رفتار صفحه‌کلید موبایل برای Footer آینده تعریف نشده |

## ۳. تست‌های موجود UI

۲۸ فایل تست Vitest/Testing Library/axe با ۳۲۸ تست (همه passed در اجرای پایه). پوشش Layout (Header/Sidebar) محدود به `App.test.tsx`/`VendorOperationsAndDashboard.test.tsx` است؛ تست رفتار sticky/جمع‌شدن/Footer ثابت وجود ندارد (jsdom رفتار Layout را نمی‌سنجد → نیاز به Visual QA مرورگری).

## ۴. فاصله‌ها نسبت به مأموریت

۱. Header sticky ندارد. ۲. Sidebar جمع‌شونده دسکتاپ ندارد. ۳. Footer عملیات ثابت و رزرو فضا ندارد. ۴. Stepper Sticky/کم‌ارتفاع نیست. ۵. «اطلاعات تکمیلی» (Progressive Disclosure) و Unsaved Guard وجود ندارند **(در PR-C انجام شد)**. ۶. Auto-fill بخشی در #898 در جریان است. ۷. Visual QA قبل/بعد انجام نشده **(PR-A/B/C انجام شد؛ برای فرم‌های باقی‌مانده در مراحل بعد)**.

## ۵. ترتیب اجرای مرحله‌ای و وابستگی به #898

| PR | محدوده | تداخل با #898/#899 | وضعیت |
|---|---|---|---|
| PR-A | Layout، Header sticky، Sidebar جمع‌شونده — فقط `App.tsx` (بخش shell) و `styles/index.css` | ندارد | قابل شروع |
| PR-B | مؤلفهٔ مشترک Wizard Header/Stepper Sticky/Footer ثابت | `CustomerSetupWizard.tsx` در #898 تغییر کرده → فقط مؤلفهٔ جدید مشترک ساخته می‌شود؛ اتصال به ویزارد پس از تثبیت #898 | بخشی قابل شروع |
| PR-C | `DisclosureSection` + Unsaved Guard | فقط مؤلفهٔ جدید؛ اتصال به `LicenseForm` پس از #898 | **انجام‌شده (این جلسه؛ اتصال حداقلیِ touched/قفل به `LicenseForm` بدون تغییر چیدمان)** |
| PR-D | Auto-fill محصول/لایسنس | **دقیقاً دامنهٔ #898** | متوقف تا تثبیت #898 |
| PR-E | فرم مشتری و راه‌اندازی اولیه | `CustomerForm.tsx`، `auth/VendorOnboardingWizard.tsx` (خارج از #898) | پس از PR-B/C |
| PR-F | فعال‌سازی و صفحات مدیریتی | `ProvisioningForm.tsx` (فقط test آن در #898) | پس از PR-B/C |
| PR-G | Responsive، Accessibility، Visual QA | وابسته به همه | آخر |

## ۶. محدودیت‌های محیط ممیزی

`dotnet` و SQL Server در این محیط نیست؛ تست‌های Backend اجرا نشده‌اند و ادعایی دربارهٔ آن‌ها نمی‌شود. `google-chrome` و Playwright (Python) در دسترس است؛ Visual QA با Mock کردن API انجام می‌شود، نه با Vendor.Host واقعی.
