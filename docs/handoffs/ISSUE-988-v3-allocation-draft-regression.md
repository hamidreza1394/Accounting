# Issue #988 — حفظ Draft تخصیص Company در ویرایش v3

- تاریخ: 2026-12-16
- شاخه: `arena/639d7ae1-accounting`
- محدوده: اصلاح سه یافتهٔ Review در انتخاب ماژول v1/v2/v3؛ بدون تغییر قرارداد wire، Schema، Migration، signer یا Runtime enforcement.

## علت
هنگام تغییر Subject مالک یک Company، و نیز هنگام برداشتن خرید ماژول از Subject، کد UI ماژول‌ها و قابلیت‌های تخصیص‌یافته را بی‌صدا از draft حذف می‌کرد. همچنین checkbox ماژول انتخاب‌شده اما غیرمجاز، به‌طور کامل disabled می‌شد و اپراتور امکان حذف صریح آن را نداشت.

## اصلاح
- تغییر Subject مالک دیگر ماژول‌ها/قابلیت‌های draft را حذف نمی‌کند.
- برداشتن خرید از Subject، allocation و capability شرکت را برای بازیابی در draft نگه می‌دارد.
- ماژول checked ولی خارج از خرید Subject قابل deselect است؛ ماژول unchecked و خارج از خرید همچنان قابل انتخاب نیست.
- `buildCompanyPayload(companies, true, subjects)` اکنون subset بودن تمام ماژول‌های Company نسبت به خرید Subject مالک را اعتبارسنجی می‌کند؛ در صورت ناسازگاری، ارسال v3 متوقف می‌شود.
- مسیر submit در `LicenseForm`، Subjectها را به اعتبارسنجی v3 می‌دهد.

## Regression coverage
- تغییر مالک Company، draft را حفظ می‌کند و allocation خارج از خرید مالک را برای حذف صریح در دسترس می‌گذارد.
- حذف خرید Subject، allocation را نگه می‌دارد ولی payload را رد می‌کند؛ خرید مجدد allocation را بدون ورود مجدد داده معتبر می‌کند.
- checkbox checked/unavailable قابل deselect است.

## فایل‌ها
- `CompanyEntitlementsEditor.tsx`
- `ModuleSelectionPanel.tsx`
- `SubjectEntitlementsEditor.tsx`
- `LicenseForm.tsx`
- دو فایل تست Company/Subject

## اعتبارسنجی
- CI روی SHA نهایی شاخه هنوز باید اجرا و بررسی شود؛ نتیجهٔ تست در این handoff پیشاپیش ادعا نمی‌شود.
- .NET/SQL Server و تست عملیاتی در این تغییر اجرا نشده‌اند.
- هیچ customer-side consumer، `Server/**` یا customer DB migration تغییر نکرده است.
- PR #989 طبق توضیح مالک «بدون مجوز صریح ادغام نشود»؛ این اصلاحات Merge انجام نمی‌دهند.
