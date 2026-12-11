# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-single-operator-issuance

- **Issue:** UNNUMBERED (اصلاح انحراف از تصمیم موجود D-109)
- **Agent/مسئول:** ChatGPT
- **تاریخ:** 2026-12-11
- **وضعیت:** پیاده‌سازی انجام شد؛ PR #962 باز است و CI در حال اجراست

## هدف و معیارهای پذیرش
- [x] اپراتور مجاز Vendor بتواند درخواست صدور لایسنس را خودش تأیید کند؛ حساب دوم لازم نباشد.
- [x] ویزارد مرحلهٔ ۵ صدور لایسنس و مرحلهٔ ۷ Provisioning درخواست و تصمیم را در همان جریان انجام دهند.
- [x] گردش پرداخت مستقل و مجوز منبعی `vendor.payments.verify` حفظ شود؛ طبق D-109 همان اپراتور مجاز در صورت داشتن مجوزهای لازم می‌تواند درخواست و تصمیم را انجام دهد و الزام هویت دوم وجود ندارد.
- [x] امضا، Audit، Anti-forgery، RowVersion و مجوز منبعی سمت سرور حفظ شوند.

## خلاصه تغییرات
- D-109 در endpoint تصمیم برای درخواست‌کنندهٔ همان Approval عملیاتی اجرا شد؛ دسترسی منبعی قبلی همچنان الزامی است.
- مسیر Payment از نظر منبع و مجوز از صدور مستقل ماند؛ اما D-109 الزام Reviewer با هویت دوم را برای Vendor v1 حذف می‌کند. اپراتور دارای مجوزهای لازم می‌تواند همان درخواست پرداخت را نیز تأیید کند.
- UI ویزارد مرحلهٔ ۵ و فرم مرحلهٔ ۷، درخواست را ثبت و بلافاصله با همان هویت تصمیم Approved را ثبت می‌کنند؛ صدور واقعی لایسنس و امضای بسته همچنان فقط در سرور انجام می‌شود.
- متن و مستندات دیگر کاربر را برای تأیید به صف جداگانه هدایت نمی‌کنند.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Host/Authorization/VendorApprovalEndpoints.cs` — اجرای D-109، بازیابی Approval در انتظار برای درخواست‌کننده و حفظ استقلال مجوز/چرخهٔ Payment بدون الزام هویت دوم.
- `Vendor/Vendor.Web/src/CustomerSetupWizard.tsx` — درخواست + تصمیم لایسنس در همان مرحله و متن مرحلهٔ Provisioning.
- `Vendor/Vendor.Web/src/ProvisioningForm.tsx` و تست آن — درخواست + تصمیم Provisioning در همان جریان.
- `Vendor/Vendor.Web/src/CustomerSetupWizard.test.tsx` و `ProvisioningForm.test.tsx` — تست دو Mutation بدون permission مجزای Reviewer.
- `Vendor/Vendor.Web/src/lib/customerSetup.ts` — اصلاح توضیح مرحلهٔ ۵.
- `tests/Vendor.Host.Tests/VendorCustomerMutationHttpIntegrationTests.cs` — تست HTTP بازیابی Approvalهای license و provisioning با همان هویت درخواست‌کننده.
- `docs/VENDOR_CUSTOMER_SETUP.md` و `docs/WORK_LOG.md` — هم‌راستاسازی قرارداد و سابقه.

## تصمیم‌های فنی
- تصمیم معماری جدیدی گرفته نشد؛ D-109 مرجع است. استقلال تجاری و مجوز منبعی Payment در D-108 باقی است؛ الزام Reviewer با هویت دوم طبق D-109 برای Vendor v1 معتبر نیست.
- هیچ Migration یا تغییر Schema انجام نشد.
- شناسه و RowVersion Approval فقط پس از مجوزدهی منبعی و فقط برای همان درخواست‌کننده برگردانده می‌شود؛ شناسه به‌تنهایی مجوز تصمیم نیست.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| Vendor.Web typecheck و Vitest | در انتظار CI جدید | تست‌های بازیابی و عدم تطبیق نصب افزوده شدند |
| Vendor.Host.Tests | در انتظار CI جدید | تست HTTP endpoint بازیابی و پاسخ فهرست Provisioning افزوده شد |
| dotnet build/test | در انتظار CI جدید | اجرای CI لازم است |
| diff review / git diff --check | در انتظار CI جدید | Merge فقط پس از سبزشدن کامل CI |

## امنیت، داده و سازگاری
- تصمیم‌گیری self فقط برای همان درخواست‌کننده و در صورت داشتن مجوز منبعی لازم مجاز است؛ Payment نیز طبق D-109 می‌تواند با همان هویت انجام شود، اما چرخه و مجوز آن مستقل است.
- مجوز منبعی لایسنس/مشتری/نصب در مسیر موجود حفظ شده است.
- Payment همچنان نیازمند مجوز منبعی `vendor.payments.verify` و کنترل‌های دسترسی جاری است؛ وجود Reviewer انسانی دوم الزام ندارد.
- Anti-forgery، RowVersion، تراکنش، Signer و Audit حذف نشده‌اند.

## ریسک‌ها و کارهای باقی‌مانده
- اجرای CI و بازبینی نهایی diff لازم است.
- GET `/api/vendor/approvals/pending/{resourceType}/{resourceId}` فقط Approval در انتظار متعلق به همان درخواست‌کننده را پس از احراز مجوز منبع برمی‌گرداند.
- فهرست Provisioning شناسه و RowVersion Approval در انتظار را فقط برای درخواست‌کنندهٔ آن برمی‌گرداند تا تصمیم پس از refresh قابل ادامه باشد.
- در صورت شکست Signer، Approval نباید به‌صورت کاذب صادرشده گزارش شود؛ خطای سرور باید به کاربر نمایش داده شود.

## شناسه‌های Git
- Branch: `fix/vendor-single-operator-license-issuance`
- Commit: در Branch history
- Pull Request: #962 — https://github.com/hamidreza1394/Accounting/pull/962
