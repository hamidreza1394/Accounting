# تحویل وظیفه — ISSUE-963-vendor-license-subsystem-selection

- **Issue:** [#963](https://github.com/hamidreza1394/Accounting/issues/963)
- **Agent/مسئول:** ChatGPT
- **تاریخ:** 2026-12-11
- **وضعیت:** پیاده‌سازی اولیه انجام‌شده؛ نیازمند CI و بازبینی بصری

## هدف و معیارهای پذیرش
- [x] بازطراحی انتخاب زیرسیستم‌ها در فرم لایسنس Vendor با چیدمان دو ستونه و فارسی RTL.
- [x] حفظ شش عنوان و کد wire موجود: `finance`, `sales`, `inventory`, `treasury`, `payroll`, `TRADE_IMPORT`.
- [x] انتخاب هر زیرسیستم با checkbox مستقل و نمایش قابلیت‌های مرتبط با انتخاب فعال.
- [x] قابلیت‌های آینده صرفاً placeholder غیرتعاملی باشند و هیچ entitlement/قیمت/مجوزی به payload اضافه نکنند.
- [x] حفظ رفتار فعلی payload، اعتبارسنجی Trade طبق D-094 و حالت‌های read-only/busy.
- [x] عدم تغییر CompanyScoped/SubjectScoped entitlement editors، API، Schema یا Migration.
- [ ] اجرای typecheck، تست‌های Vendor.Web، build و check:offline در CI.

## خلاصه تغییرات
- بخش قدیمی فهرست سادهٔ checkbox در LicenseForm با کامپوننت دو ستونه جایگزین شد.
- پنل سمت راست فهرست شش زیرسیستم و انتخاب مستقل را نشان می‌دهد.
- پنل سمت چپ بر اساس زیرسیستم انتخاب‌شده سه جایگاه نمایشی قابلیت آینده را نشان می‌دهد.
- placeholderها عمداً غیرفعال‌اند و متن روشن می‌کند که فعلاً هیچ قابلیت یا مجوز مستقلی ثبت نمی‌شود.
- کدهای زیرسیستم از یک کاتالوگ مشترک در همان کامپوننت تأمین می‌شوند و برای اعتبارسنجی payload نیز استفاده می‌شوند.
- تست‌ها حفظ نام‌ها، تعامل انتخاب، تغییر پنل قابلیت، وضعیت disabled و نبود فیلد features در payload را پوشش می‌دهند.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Web/src/LicenseSubsystemSelector.tsx` — کامپوننت انتخاب و پیش‌نمایش دو ستونه.
- `Vendor/Vendor.Web/src/LicenseSubsystemSelector.test.tsx` — تست مستقل رفتار انتخاب و placeholderها.
- `Vendor/Vendor.Web/src/LicenseForm.tsx` — اتصال کامپوننت به فرم لایسنس و حفظ قرارداد payload.
- `Vendor/Vendor.Web/src/LicenseForm.test.tsx` — تست یکپارچهٔ نمایش قابلیت‌های آینده و عدم ارسال features.

## تصمیم‌های فنی
- قابلیت‌های مستقل هنوز به‌عنوان entitlement تجاری قابل خرید پیاده‌سازی نشده‌اند؛ بنابراین UI فقط جایگاه آینده را نمایش می‌دهد.
- هیچ کد قابلیت، قیمت، قفل یا مجوزی ساخته یا ارسال نمی‌شود.
- CompanyScoped و SubjectScoped همچنان از editorهای قبلی خود استفاده می‌کنند.
- قاعدهٔ D-094 برای `TRADE_IMPORT` در لایسنس سطح نصب دست‌نخورده باقی مانده است.
- تصمیم معماری جدیدی گرفته نشد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `npm run typecheck` | اجرا نشده | در محیط فعلی runtime محلی Vendor.Web در دسترس نبود؛ CI باید اجرا کند. |
| `npm test -- LicenseSubsystemSelector.test.tsx` | اجرا نشده | تست جدید ثبت شده؛ اجرای CI لازم است. |
| `npm test -- LicenseForm.test.tsx` | اجرا نشده | تست یکپارچه به‌روزرسانی شده؛ اجرای CI لازم است. |
| `npm run build` | اجرا نشده | منتظر CI. |
| `npm run check:offline` | اجرا نشده | دارایی یا وابستگی خارجی جدیدی اضافه نشده است؛ بررسی ماشینی همچنان لازم است. |
| `git diff --check` | اجرا نشده | تغییرات از طریق GitHub Contents API ثبت شده‌اند؛ بررسی CI/بازبینی diff لازم است. |

## امنیت، داده و سازگاری
- Backend، API، مجوزهای سرور، Schema و Migration تغییر نکرده‌اند.
- انتخاب زیرسیستم فقط همان آرایهٔ فعلی `subsystems` را به فرم می‌دهد.
- placeholderهای قابلیت هیچ کنترل خرید/فعال‌سازی ندارند و به payload اضافه نمی‌شوند.
- احراز هویت، Anti-forgery و اعتبارسنجی موجود بدون تغییر باقی مانده‌اند.

## ریسک‌ها و کارهای باقی‌مانده
- بررسی responsive و screenshot واقعی در عرض‌های ۳۶۰، ۷۶۸ و ۱۲۸۰ و مرورگر Windows اجرا نشده است.
- اجرای کامل تست‌ها و build باید از CI گرفته شود.
- بعداً برای قابلیت‌های واقعی، کاتالوگ entitlement سمت سرور، قرارداد امضاشده، قفل runtime و تست‌های منفی لازم است؛ این کار خارج از دامنهٔ این Issue است.

## شناسه‌های Git
- **Branch:** `feat/vendor-license-subsystem-selection-963`
- **Commit پیاده‌سازی نهایی:** `a82dd9d` (به‌همراه commitهای تست و مستندات پیشین در همین Branch)
- **Pull Request:** [#964](https://github.com/hamidreza1394/Accounting/pull/964) — CI در انتظار نتیجه.
