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

اجرا‌نشده: ClientApp؛ Windows. `Vendor.Host.Tests`: در گزارش جداگانه. L4: Issue #936.

## بازبینی
`security-reviewer`: H1 (Evaluator داخل تراکنش) → اصلاح و تست؛ L1 (Log کد ردّ) و L2 (Assert کد خطا) → اصلاح. L3 (پذیرش وضعیت Restricted برای Provisioning؛ مثل رفتار قبلی) و L4 (`VendorOperationalCommandConsumer` فقط وجود ردیف را می‌سنجد، پیش‌موجود) → خارج دامنه، باقی.

## تست Integration با Evaluator و State Store واقعی (افزوده)
`CustomerCompanyBoundProvisioningSqlServerTests.RealEvaluatorChain_*` روی SQL Server واقعی: `CustomerLicenseRuntimeEvaluator` + `RevocationAwareLicenseEnvelopeValidator` + `LicenseEnvelopeValidator` با امضای ECDSA واقعی + `OfflineRevocationConsumer` + `TpmAnchoredOfflineRevocationStateStore` روی همان DbContext (فقط Anchor سخت‌افزاری شبیه‌سازی شده است). ۶ اجرا، ۶ موفق: مسیر سالم شرکت می‌سازد؛ Payload دست‌کاری‌شده، کلید نامعتبر، Installation نامنطبق، لایسنس ابطال‌شده و نبود Snapshot ابطال همگی با `provisioning_license_not_installed` و بدون اثر جانبی رد می‌شوند. این تست‌ها اثبات می‌کنند Evaluator پیش از تراکنش درست کار می‌کند.

## رفتار Restricted در Provisioning (مستندسازی؛ بدون تغییر سیاست)
- Evaluator وضعیت‌های `Valid`، `ExpiringSoon` و `Restricted` را قابل‌استفاده می‌داند؛ بنابراین Provisioning شرکت جدید با لایسنس Restricted رد نمی‌شود، به‌شرط معتبر بودن امضا، Binding، ابطال و Entitlement (شامل بررسی زمانی ماژول‌ها).
- این همان رفتار قبل از #934 است؛ تغییری در سیاست داده نشد. سیاست قطعی «Restricted و ساخت Company/ماژول جدید» (D-059/D-098) تصمیم مالک است. تا آن زمان رفتار فعلی حفظ می‌شود و مجوز اضافه‌ای ایجاد نشده است. اگر مالک بخواهد Restricted فقط‌خواندنی باشد، تغییر در `SelectValidatedCompanyLicense` یا فیلتر Status لازم است.

## ریسک/باقی‌مانده
- Production به Anchor TPM و Snapshot ابطال پیکربندی‌شده نیاز دارد، وگرنه Fail-closed است (پیش‌نیاز استقرار).
- تصمیم مالک دربارهٔ L3؛ Issue جدا برای L4.
