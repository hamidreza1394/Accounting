# Handoff — تست رگرسیون: فعال‌سازی مشتری حقوقی فقط شرکت‌های دارای Package را می‌سازد

- Issue: 929 (D-142؛ `NeedsApproval`)
- شاخه: `claude/activation-main-company-only-test`
- تاریخ: 2026-12-10

## مسئله (شکاف تست در ممیزی)
مأموریت می‌گوید خرید نرم‌افزار نباید شرکت‌های زیرمجموعه را خودکار فعال کند. کد این را رعایت می‌کند (شرکت فقط از Package امضاشده ساخته می‌شود، `CustomerActivationService`)، ولی هیچ تستی آن را صریحاً اثبات نمی‌کرد.

## تغییر
فقط تست: `LegalCustomer_LicenseEntitlingSubsidiaries_ActivatesOnlyTheCompaniesWithAPackage` در `FirstActivationHttpTests`. لایسنس سه شرکت (اصلی + دو زیرمجموعه) را مجاز می‌کند، Bundle فقط Package شرکت اصلی دارد؛ انتظار: یک شرکت در پاسخ و یک ردیف `Companies` در DB. `SignLicense` پارامتر اختیاری `subsidiaryCompanyReferences` گرفت. هیچ کد محصولی، Migration یا Gate تغییر نکرد.

## تست (واقعی، SQL Server 2022 آزمایشی)
`FirstActivation*`: 25 اجرا، 25 موفق، 0 ناموفق، 0 Skip.
اجرا نشد: TPM/Windows واقعی، E2E مرورگر، کل Template.Tests.
