# تحویل: قرارداد `scopeEntitlements` در Payload v3 (PR-1 از D-141)

- Issue: 929 (مأموریت Vendor/Licensing، گام ۳ — تعمیم Scope)
- شاخه: `claude/v3-scope-entitlements-contract` (پایه: `claude/customer-v3-runtime-enforcement`)
- وضعیت (D-030): قرارداد = `Implemented`؛ Runtime سمت Customer برای AccountingScope = `NotImplemented`.

## خلاصه
- عضو اختیاری `scopeEntitlements` به Payload v3 اضافه شد: هر Scope از دقیقاً یک Subject از نوع `individual` مالک می‌شود، ماژول/Feature/`maxUsers` دارد، در `limits.maxCompanies` شمرده نمی‌شود و Trade فقط Company-only می‌ماند (D-059).
- `EntitlementPolicyEngine`: `EvaluateScopeV3` / `EvaluateScopeModuleV3` / `EvaluateScopeFeatureV3`؛ Dedicated دائمی، Cloud با `accessUntil` مستقل هر ماژول؛ کد خطای اختصاصی `module_not_allocated_to_scope`.
- اعتبارسنجی: `scope_reference_conflicts_company` اگر `scopeReference` با هر `companyReference` برابر باشد (جلوگیری از confused deputy).
- `LicenseRevisionRules`: قواعد جانشینی (کاهش ماژول/مدت) برای Scope هم اعمال می‌شود.

## Guard موقت (نه تصمیم دائمی محصول؛ OD-31 / D-141)
`LicenseEnvelopeValidator` هر Payload بدون `companyEntitlements` را با `individual_scope_not_supported` رد می‌کند، چون Runtime سمت Customer برای AccountingScope هنوز وجود ندارد و نصب چنین Payloadی کل Installation را بدون Scope قابل‌استفاده «Active» می‌کرد (یافتهٔ M1 بازبینی). این Guard فقط همراه PR-4/PR-5 برداشته می‌شود. Gate صدور Vendor و فلگ V3 بسته/خاموش می‌مانند.

## بدون Migration و بدون تغییر رفتار Production
فقط `Licensing.Contracts` و تست‌ها؛ Payload v1/v2 و مسیر Company دست‌نخورده.

## تست‌ها (نتیجهٔ واقعی)
- `dotnet test tests/Licensing.Contracts.Tests -c Release`: اجرا ۴۳۹، موفق ۴۳۹، ناموفق ۰، نادیده ۰.
- Build در Release: `Server` و `Vendor/Vendor.Host` با ۰ خطا.
- اجرا نشد: `Template.Tests` و `Vendor.Host.Tests` (تغییر فقط در قرارداد؛ CI روی PR اجرا می‌کند).

## بازبینی
`code-reviewer` مستقل: یافتهٔ M1 (guard) و L1/L2 اعمال شد؛ L3 (رد `scopeEntitlements` در v1/v2) باقی می‌ماند.

## بازبینی امنیتی مستقل (یافتهٔ L4)
`scopeReference` اکنون بدون حساسیت به حروف با هر `companyReference` و `subjectReference` سنجیده می‌شود (`scope_reference_conflicts_company` / `scope_reference_conflicts_subject`) و تکراری‌بودن Scopeها هم Case-insensitive است؛ دلیل: الگوی شناسه حساس به حروف است ولی دیتابیس مشتری ممکن است Case-insensitive مقایسه کند (confused deputy در Runtime آینده). تست: `Licensing.Contracts.Tests` اجرا ۴۴۲، موفق ۴۴۲، ناموفق ۰.

## ریسک و کار باقی‌مانده
PR-2 (Builder Vendor)، PR-3 (Migration M1/M2 — نیازمند تأیید مالک)، PR-4/PR-5 (Runtime و Reconciler Customer)، PR-6..PR-8.
