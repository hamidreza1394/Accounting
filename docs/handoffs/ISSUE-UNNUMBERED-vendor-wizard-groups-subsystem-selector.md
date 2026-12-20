# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-wizard-groups-subsystem-selector

- **Issue:** UNNUMBERED (باقی‌ماندهٔ PR #992)
- **Agent/مسئول:** Claude Code
- **تاریخ:** 2026-12-20
- **وضعیت:** انجام‌شده؛ منتظر CI و بازبینی

## هدف و معیارهای پذیرش
- [x] گروه‌بندی بصری هشت مرحلهٔ واقعی Wizard در پنج گروه، بدون تغییر ترتیب، ذخیره‌سازی، API یا Provisioning.
- [x] وضعیت گروه فقط از وضعیت واقعی مراحل مشتق شود (بدون State موازی).
- [x] بررسی واقعی `LicenseSubsystemSelector` و تعیین تکلیف؛ بدون بازسازی قابلیت موجود.
- [ ] CI سبز روی SHA نهایی PR (در PR گزارش می‌شود).

## وضعیت اولیه (شواهد از `main@bb27539`)
| مورد | یافته |
|---|---|
| PR #905 | ادغام‌شده؛ Wizard هشت‌مرحله‌ای و حالت Quick/Advanced در `main` است. |
| PR #990، #993، #994، #1000، #1004، #1013 | همگی ادغام‌شده (تاریخ‌ها در PR)؛ مسیریابی، سایدبار با مجوز، تغییر وضعیت مشتری، Deep Link و خلاصهٔ وضعیت راه‌اندازی در `main` هستند. |
| PR #992 | هنوز Open است و بسته نشد؛ تصمیم با مالک است. |
| گروه‌بندی پنج‌گانه | در `main` وجود نداشت (فقط فهرست تخت هشت مرحله) → پیاده‌سازی شد. |
| `LicenseSubsystemSelector` | وجود دارد، در `LicenseForm` (لایسنس v1) مصرف می‌شود و روی `ModuleSelectionPanel` و کاتالوگ مشترک `LICENSE_MODULE_OPTIONS` بنا شده است؛ اعتبارسنجی کد زیرسیستم و قاعدهٔ Trade (D-059) در `LicenseForm`، و Backend مرجع نهایی است → کامل؛ فقط شکاف تست داشت. |

## خلاصه تغییرات
- **مراحل واقعی (`SETUP_STEPS`):** ۱ مشتری، ۲ قرارداد (اختیاری)، ۳ محصول و مجوز، ۴ نصب، ۵ بازبینی و صدور مجوز، ۶ تنظیمات Provisioning، ۷ درخواست فعال‌سازی، ۸ نصب مجوز و اتمام.
- **پنج گروه:** مشتری و قرارداد [۱،۲]؛ مجوز و نصب [۳،۴]؛ بازبینی و صدور [۵]؛ راه‌اندازی و فعال‌سازی [۶،۷]؛ نصب مجوز و اتمام [۸].
- توابع Pure در `lib/customerSetupGroups.ts`: `validateSetupGroups` (اجتماع گروه‌ها = مراحل واقعی)، `deriveStepState`، `deriveSetupGroups`. خروجی نمایشی «مرحلهٔ n از ۸ · گروه m از ۵» به سرصفحه افزوده شد.
- مرحلهٔ ردشده (فقط قرارداد با `contractSkipped`) هرگز «تأییدشده» حساب نمی‌شود؛ درصد پیشرفت همان قرارداد قبلی است. حالت Rejected در مدل نیست و ساخته نشد.
- ناوبر `CustomerSetupGroupNav`: `nav` + `ol`، دکمهٔ واقعی، `aria-current="step"` برای گروه جاری، وضعیت به‌صورت متن در نام دسترس‌پذیر، کلیک از همان `navGuard` و همان قاعدهٔ «قابل‌دسترسی» مراحل.
- `LicenseSubsystemSelector`: بدون تغییر کد؛ فقط تست.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Web/src/lib/customerSetupGroups.ts` (+ `.test.ts`) — منطق Pure و تست‌های قفل سازگاری.
- `Vendor/Vendor.Web/src/CustomerSetupGroupNav.tsx` (+ `.test.tsx`) — ناوبر و تست‌های دسترس‌پذیری/یکپارچه با Wizard.
- `Vendor/Vendor.Web/src/CustomerSetupWizard.tsx` — اتصال کم‌حجم (مشتق‌سازی، ناوبر، قاعدهٔ reachable مشترک).
- `Vendor/Vendor.Web/src/styles/index.css` — `.vw-setup-group*`.
- `Vendor/Vendor.Web/src/LicenseSubsystemSelector.test.tsx`، `LicenseForm.test.tsx` — تست‌های تکمیلی انتخاب.
- `Vendor/Vendor.Host/wwwroot/assets/*` — بستهٔ بازساخته (مطابق روال PRهای قبلی مثل #1013).
- `docs/VENDOR_CUSTOMER_SETUP.md`، `docs/WORK_LOG.md`، این handoff.

## تصمیم‌های فنی
- گروه‌بندی صرفاً نمایشی و مشتق است؛ هیچ ذخیره‌سازی یا قراردادی تغییر نکرد. تصمیم معماری جدیدی گرفته نشد.
- موارد Loading/Empty/Error/Retry/ذخیره/بازیابی برای Selector لازم نبود: فهرست زیرسیستم‌ها کاتالوگ ثابت مشترک (D-045) است نه پاسخ API؛ ذخیره و بازیابی همان `subsystems` در payload/پیش‌نویس `LicenseForm` است. API یا کاتالوگ موازی ساخته نشد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `npm run typecheck` (Vendor.Web) | موفق | |
| `npx vitest run` (Vendor.Web) | موفق | ۵۴ فایل، ۵۹۹ تست، ۰ شکست، ۰ Skip |
| `npm run build` | موفق | |
| بودجهٔ دارایی (CSS gzip) | موفق | ۱۷٬۸۰۶ از ۲۰٬۴۸۰ بایت |
| `node --test tests/vendor-ui/*.test.mjs` | موفق | ۲۹ + ۳۵ + ۲ تست |
| `python3 scripts/check_static_assets.py` | موفق | |
| مرورگر واقعی (دسکتاپ/موبایل) | اجرا نشد | رابط پشت احراز هویت/Backend است؛ پوشش فقط jsdom |
| CI | در PR گزارش می‌شود | |

## امنیت، داده و سازگاری
- Backend، Schema، Migration، API، احراز هویت و Licensing دست‌نخورده‌اند. UI مرجع مجوز نیست؛ انتخاب زیرسیستم Entitlement نمی‌دهد (تست: بدون درخواست شبکه، بدون feature، کد جعلی قبل از هر mutation رد می‌شود).

## بازبینی مستقل
- `code-reviewer` (فقط‌خواندنی): یافتهٔ Critical/High نداشت. اصلاح‌شده: کلیک روی گروه فعال بی‌اثر است (پرش به مرحلهٔ قبلی نداشته باشد)؛ نام دسترس‌پذیر با متن مرئی شروع می‌شود (Label in Name)؛ تست guard تغییرات ذخیره‌نشده، تست واقعی صفحه‌کلید، حذف تست ضعیف overflow.
- بازبینی امنیتی جداگانه اجرا نشد: تغییر فقط UI نمایشی است و Backend/احراز هویت/Licensing دست‌نخورده‌اند؛ تغییرات Selector فقط تست است.

## ریسک‌ها و کارهای باقی‌مانده
- ارتفاع نوار چسبندهٔ Wizard در موبایل (<۷۶۸px) با سه ردیف گروه بیشتر شده؛ فقط در مرورگر واقعی ۳۶۰×۶۴۰ قابل سنجش است (اجرا نشد).
- بررسی بصری واقعی در ۳۶۰/۷۶۸/۱۲۸۰ انجام نشد.
- PR #992 باز است؛ بستن آن پس از Merge این PR و تصمیم مالک.
