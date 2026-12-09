# تحویل وظیفه — ISSUE-929-provisioning-signature-fix

- **Issue:** [#929](https://github.com/hamidreza1394/Accounting/issues/929) (مأموریت تکمیل نهایی Vendor) — مرحله ۱
- **تاریخ:** 2026-12-09
- **وضعیت:** `Implemented`؛ `Verified` فقط در حد تست‌های زیر؛ **Real Environment Verified ندارد**.
- **پایه:** شاخهٔ PR #933 (`claude/customer-v3-runtime-enforcement`)؛ PR انباشته‌ای ساخته نشد.

## مسئله
`CustomerProvisioningApplyService` مسیر شرکت‌محور را از روی ردیف `InstalledLicense` در دیتابیس (بدون بررسی امضا، Trust، Binding و Revocation) می‌خواند؛ ردیف دست‌کاری‌شده یا جعلی می‌توانست حق Provisioning بدهد.

## تغییر
- لایسنس در مسیر شرکت‌محور و مسیر قدیمی فقط از `ICustomerLicenseRuntimeEvaluator` گرفته می‌شود (`CustomerCompanyEntitlementResolver.SelectValidatedCompanyLicense`: Payload نسخهٔ ۲ یا ۳ با `LicenseId` و `InstallationId` منطبق و Evaluation قابل‌استفاده).
- بدون Evaluator یا با ردّ Evaluator: Fail-closed (`provisioning_license_not_installed`؛ در مسیر قدیمی صفر ماژول). کد ردّ Evaluator Log می‌شود (بدون داده حساس).
- Resolverهای مبتنی بر ردیف دیتابیس `internal` شدند (فقط تست)؛ هیچ فراخوانی در `Server/` ندارند.
- Evaluator یک بار **پیش از** تراکنش Serializable صدا زده می‌شود؛ زیرا Evaluator واقعی (State Store ابطال) روی همان `DbContext` تراکنش خودش را باز می‌کند و فراخوانی داخل تراکنش در Production باعث ردّ همهٔ بسته‌ها می‌شد (یافتهٔ H1 بازبین امنیتی).
- تست: `RowBackedLicenseEvaluator` (فقط تست) برای Harnessهای SQL؛ تست‌های Regression: بدون Evaluator ردیف جعلی پذیرفته نمی‌شود، ردّ Evaluator چیزی نمی‌سازد، Evaluator پیش از تراکنش صدا زده می‌شود، v1 در مسیر شرکت‌محور پذیرفته نمی‌شود.
- بدون Migration، بدون تغییر Vendor/ClientApp/قرارداد.

## تست (واقعی)
| بررسی | اجرا | موفق | ناموفق | اجرا نشد |
|---|---|---|---|---|
| `Template.Tests` کامل (SQL Server واقعی) پیش از اصلاح H1 | 2524 | 2514 | 0 | 10 (Skip) |
| `Licensing.Contracts.Tests` | 404 | 404 | 0 | 0 |
| زیرمجموعهٔ Provisioning/CompanyModule/Seat/V3 پس از اصلاح H1 | 202 | 198 | 0 | 4 (Skip) |

اجرا‌نشده: اجرای کامل مجدد `Template.Tests` پس از اصلاح H1؛ تست Integration با Evaluator و State Store واقعی (Anchor آزمایشی)؛ `Vendor.Host.Tests`؛ ClientApp؛ Windows.

## بازبینی
`security-reviewer`: H1 (Evaluator داخل تراکنش) → اصلاح و تست؛ L1 (Log کد ردّ) و L2 (Assert کد خطا) → اصلاح. L3 (پذیرش وضعیت Restricted برای Provisioning؛ مثل رفتار قبلی) و L4 (`VendorOperationalCommandConsumer` فقط وجود ردیف را می‌سنجد، پیش‌موجود) → خارج دامنه، باقی.

## ریسک/باقی‌مانده
- Production به Anchor TPM و Snapshot ابطال پیکربندی‌شده نیاز دارد، وگرنه Fail-closed است (پیش‌نیاز استقرار).
- تصمیم مالک دربارهٔ L3؛ Issue جدا برای L4.
