# تحویل وظیفه — ISSUE-929-customer-v3-runtime-enforcement

- **Issue:** [#929](https://github.com/hamidreza1394/Accounting/issues/929) (مأموریت تکمیل نهایی Vendor)
- **تاریخ:** 2026-12-09
- **وضعیت:** `Implemented` (پشت فلگ خاموش)؛ `Verified` فقط در حد تست‌های ذکرشده؛ **Real Environment Verified ندارد**.

## هدف
اجرای گام‌های ۱ تا ۴ از §۶ طرح D-137 در سمت Customer: پذیرش و Enforcement Payload نسخهٔ ۳ (Subject→Company→Module) بدون تغییر v1/v2، بدون Migration و بدون باز کردن Gate صدور Vendor.

## تغییر
- گزینه: `Licensing:SubjectEntitlementEnforcement:Enabled` (`SubjectEntitlementEnforcementOptions`، پیش‌فرض `false`) و `SubjectEntitlementEnforcementPolicy` در Contracts.
- `LicenseEnvelopeValidator`: مسیر v3 فقط با فلگ روشن؛ ترتیب: امضا/kid/trust/Binding → `ValidatePayloadV3` → `deploymentModel` ↔ `Licensing:DeploymentMode` (نبود تنظیم صریح = `deployment_model_mismatch`) → canonical → تخصیص Company (`individual_scope_not_supported`) → ارزیابی زمانی (`LicenseEvaluator.EvaluateSubjectEntitlement`).
- دفاع در عمق مستقل از validator در `CustomerLicenseImportService` و `CustomerLicenseRuntimeEvaluator` (فلگ خاموش ⇒ v3 رد/Invalid).
- Call siteها: `CompanyModuleActivationService` (Policy خالص v3 و انقضای Cloud هر ماژول)، `CompanySeatEnforcementService` (سقف per-Company، معنای v2)، `CustomerProvisioningApplyService` (فقط Payload اعتبارسنجی‌شدهٔ evaluator؛ evaluator فقط وقتی ردیف نصب‌شده v3 باشد صدا زده می‌شود).
- بدون تغییر: `VendorV3IssuanceGate` و `customer_enforcement_not_ready`، Migration، EF، ClientApp.

## تصمیم‌های مالک که هنوز باز است (Fail-closed پیاده شد)
- OD-31/OD-34: Subject از نوع individual بدون Company ⇒ بدون دسترسی؛ `AccountingScope` ساخته نشد.
- OD-35: سقف کاربر per-Company می‌ماند؛ استخر روی Subject تصمیم نگرفته شد.
- D-133: `MaxConcurrentSessions` اعمال نمی‌شود.

## تست (واقعی)
| بررسی | اجرا | موفق | ناموفق | اجرا نشد |
|---|---|---|---|---|
| `Licensing.Contracts.Tests` | 404 | 404 | 0 | 0 |
| `Template.Tests` (نهایی، پس از اصلاحات بازبینی) | 2521 | 2193 | 0 | 328 (SQL Server) |
| گروه v3 و Provisioning پس از اصلاحات بازبینی | 166 | 131 | 0 | 35 (SQL Server) |
- اجرا نشد: تست‌های SQL Server (328)، `tests/Vendor.Host.Tests` با `dotnet test` (ناهمخوانی رانر `global.json`)، E2E مرورگر، Staging دو-میزبانه. اتمیک‌بودن Seat روی SQL Server واقعی برای v3 اجرا نشد.

## بازبینی مستقل
- `security-reviewer` (opus): بدون Critical/High/Medium؛ ۵ Low. اصلاح‌شده: نبود `DeploymentMode` صریح ⇒ fail-closed؛ کامنت‌های کهنهٔ Contracts/Resolver؛ هشدار روی متدهای عمومی v3 که ردیف DB را بدون امضا می‌خوانند. باقی‌مانده (Issue جدا): اعمال `LicenseRevisionRules.TryValidateSuccessor` در Import سمت Customer (برای v2 هم صدق می‌کند)، Provisioning v1/v2 که هنوز ردیف DB را بدون امضا می‌خواند، و حذف/Internal کردن سه متد v3 مستقیم-DB.
- `code-reviewer` (sonnet): سه Medium اصلاح شد (تست انتخاب Payload v3 در Provisioning، گیت‌کردن فراخوانی evaluator، مستندات). Low باقی‌مانده: اجرای تکراری `ValidatePayloadV3`، `AddCustomerLicenseRuntimeEvaluator` بدون configuration فلگ را خاموش نگه می‌دارد، پوشش Cloud+Restricted در `GetCompanyModulesAsync`.

## ریسک و کارهای باقی‌مانده
- نصب‌های قدیمی Envelope v3 را رد می‌کنند؛ پیش از باز شدن Gate باید Customer مستقر و Readiness هر Installation ثبت شود (گام‌های ۵ تا ۸ طرح). Feature gate زمان‌اجرا برای v3 (مثل v2) وصل نیست.
- Amendment سمت Customer برای v3 تست نشده است.
- این PR هیچ Production Readiness یا نصب واقعی قفل را اثبات نمی‌کند.
