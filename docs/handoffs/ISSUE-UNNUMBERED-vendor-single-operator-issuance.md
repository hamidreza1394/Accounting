# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-single-operator-issuance

- **Issue:** UNNUMBERED (اصلاح انحراف از تصمیم موجود D-109)
- **Agent/مسئول:** ChatGPT
- **تاریخ:** 2026-12-11
- **وضعیت:** پیاده‌سازی انجام شد؛ PR #962 باز است و CI در حال اجراست

## هدف و معیارهای پذیرش
- [x] اپراتور مجاز Vendor بتواند درخواست صدور لایسنس را خودش تأیید کند؛ حساب دوم لازم نباشد.
- [x] ویزارد مرحلهٔ ۵ صدور لایسنس و مرحلهٔ ۷ Provisioning درخواست و تصمیم را در همان جریان انجام دهند.
- [x] تصمیم‌های پرداخت طبق D-108 همچنان Maker-Checker باقی بمانند.
- [x] امضا، Audit، Anti-forgery، RowVersion و مجوز منبعی سمت سرور حفظ شوند.

## خلاصه تغییرات
- D-109 در endpoint تصمیم برای درخواست‌کنندهٔ همان Approval عملیاتی اجرا شد؛ دسترسی منبعی قبلی همچنان الزامی است.
- مسیر Payment از self-approval مستثنا ماند.
- UI ویزارد مرحلهٔ ۵ و فرم مرحلهٔ ۷، درخواست را ثبت و بلافاصله با همان هویت تصمیم Approved را ثبت می‌کنند؛ صدور واقعی لایسنس و امضای بسته همچنان فقط در سرور انجام می‌شود.
- متن و مستندات دیگر کاربر را برای تأیید به صف جداگانه هدایت نمی‌کنند.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Host/Authorization/VendorApprovalEndpoints.cs` — اجرای D-109 و حفظ استثنای D-108.
- `Vendor/Vendor.Web/src/CustomerSetupWizard.tsx` — درخواست + تصمیم لایسنس در همان مرحله و متن مرحلهٔ Provisioning.
- `Vendor/Vendor.Web/src/ProvisioningForm.tsx` و تست آن — درخواست + تصمیم Provisioning در همان جریان.
- `Vendor/Vendor.Web/src/CustomerSetupWizard.test.tsx` و `ProvisioningForm.test.tsx` — تست دو Mutation بدون permission مجزای Reviewer.
- `Vendor/Vendor.Web/src/lib/customerSetup.ts` — اصلاح توضیح مرحلهٔ ۵.
- `tests/Vendor.Host.Tests/VendorIndividualScopeHttpTests.cs` — تست HTTP با همان هویت صادرکننده/تصمیم‌گیرنده.
- `docs/VENDOR_CUSTOMER_SETUP.md` و `docs/WORK_LOG.md` — هم‌راستاسازی قرارداد و سابقه.

## تصمیم‌های فنی
- تصمیم معماری جدیدی گرفته نشد؛ D-109 مرجع است. D-108 برای پرداخت بدون تغییر باقی ماند.
- هیچ Migration یا تغییر Schema انجام نشد.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| Vendor.Web typecheck و Vitest | اجرا نشده | باید در CI بررسی شود |
| Vendor.Host.Tests | اجرا نشده | تست SQL Server در CI لازم است |
| dotnet build/test | اجرا نشده | در این محیط اجرای محلی در دسترس نبود |
| diff review / git diff --check | نیازمند CI/PR | هنوز بررسی نهایی diff انجام نشده |

## امنیت، داده و سازگاری
- تصمیم‌گیری self فقط برای همان درخواست‌کننده و Approvalهای غیرپرداختی Vendor مجاز است.
- مجوز منبعی لایسنس/مشتری/نصب در مسیر موجود حفظ شده است.
- درخواست پرداخت همچنان نیازمند `vendor.approvals.review` و مجوز پرداخت مربوط است.
- Anti-forgery، RowVersion، تراکنش، Signer و Audit حذف نشده‌اند.

## ریسک‌ها و کارهای باقی‌مانده
- اجرای CI و بازبینی نهایی diff لازم است.
- در صورت شکست Signer، Approval نباید به‌صورت کاذب صادرشده گزارش شود؛ خطای سرور باید به کاربر نمایش داده شود.

## شناسه‌های Git
- Branch: `fix/vendor-single-operator-license-issuance`
- Commit: در Branch history
- Pull Request: #962 — https://github.com/hamidreza1394/Accounting/pull/962
