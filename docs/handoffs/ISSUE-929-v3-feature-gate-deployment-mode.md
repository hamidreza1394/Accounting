# تحویل وظیفه — ISSUE-929-v3-feature-gate-deployment-mode

- **Issue:** [#929](https://github.com/hamidreza1394/Accounting/issues/929) — مرحله ۲
- **تاریخ:** 2026-12-09
- **وضعیت:** `Implemented`؛ `Verified` فقط در حد تست‌های زیر؛ **Real Environment Verified ندارد**.
- **پایه:** شاخهٔ #933 (به فلگ `Licensing:SubjectEntitlementEnforcement` وابسته است)؛ مستقل از #934.

## تغییر
- `SubjectEntitlementEnforcementOptionsValidator` + `ValidateOnStart`: اگر `Licensing:SubjectEntitlementEnforcement:Enabled=true` باشد، میزبان شروع نمی‌شود مگر `Licensing:RuntimeGate:Enabled=true` و `Licensing:DeploymentMode` صریح و دقیقاً `Dedicated` یا `Cloud` باشد (بدون پیش‌فرض ضمنی).
- با فلگ خاموش (پیش‌فرض، و در هیچ `appsettings` روشن نیست) هیچ الزامی اعمال نمی‌شود؛ v1/v2 و Development بدون تغییر.
- عدم تطابق `deploymentModel` قفل با میزبان از #933 (`deployment_model_mismatch`) Fail-closed است؛ این PR فقط راه‌اندازی را سخت می‌کند.
- Gate صدور Vendor (`VendorV3IssuanceGate`، `customer_enforcement_not_ready`) دست‌نخورده و بسته است.
- بدون Migration، بدون تغییر Vendor/ClientApp.

## تست (واقعی)
| بررسی | اجرا | موفق | ناموفق |
|---|---|---|---|
| زیرمجموعهٔ SubjectEntitlement/RuntimeGate/DeploymentMode | 50 | 50 | 0 |
| زیرمجموعهٔ Provisioning/Seat/CompanyModule/RuntimeGate/SubjectEntitlement روی SQL Server | 218 | 214 (4 Skip) | 0 |

شامل: نبود DeploymentMode ⇒ عدم شروع؛ بدون RuntimeGate ⇒ عدم شروع؛ حالت نامعتبر ⇒ عدم شروع؛ Dedicated و Cloud مستقل پذیرفته می‌شوند؛ فلگ خاموش ⇒ بدون الزام.
اجرا‌نشده تا زمان نگارش: `Template.Tests` کامل (در حال اجرا؛ نتیجه در گزارش نهایی PR)، Windows/نصب واقعی.

## ریسک
هر استقرار که فلگ را روشن کند باید همزمان Gate و DeploymentMode را تنظیم کند، وگرنه شروع نمی‌شود (عمدی).
