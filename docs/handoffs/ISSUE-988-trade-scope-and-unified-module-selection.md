# Issue #988 — تصحیح دامنهٔ Entitlement Trade (D-094) و انتخاب یکپارچهٔ ماژول v1/v2/v3

- **تاریخ:** 2026-12-16
- **شاخه:** `arena/639d7ae1-accounting` ← `main` (base `c790ed3`)
- **پیگیری:** Issue #988
- **دامنه:** اصلاح ارجاع‌های نادرست D-094 (فقط متن/کامنت/تست؛ بدون تغییر قرارداد، Schema، Migration، امضا یا enforcement) + بازطراحی انتخاب ماژول/قابلیت در UI لایسنس Vendor با یک کامپوننت مشترک.

## ۱) تصحیح دامنهٔ Trade — حذف قید نادرست D-094

**ریشه:** قید «`TRADE_IMPORT` فقط شرکت‌محور» مبنایش **D-059 + قرارداد v2/v3** است. D-094 فقط سیاست opt-in اجرای Migration Trade (`--migrate --include-trade`) است و هیچ ربطی به مالکیت/دامنهٔ entitlement ندارد (فهرست کامل ارجاع‌های نادرست: `LICENSING_SUBJECT_ENTITLEMENT_DESIGN.md` بخش ۹).

**تغییرات (رفتار تغییر نکرد؛ error code `trade_requires_company_scope` دست‌نخورده ماند):**

| فایل | تغییر |
|---|---|
| `Licensing.Contracts/LicenseSubsystemCodes.cs` | کامنت: مبنا D-059 + قرارداد v2/v3، نه D-094 |
| `Licensing.Contracts/CustomerProvisioningPackageValidator.cs` | کامنت‌ها |
| `Vendor/Vendor.Host/Authorization/VendorBusinessEndpoints.cs` | پیام `reason` + کامنت: «company-level entitlement (D-059 and the v2/v3 license contracts) … never as an installation-level subsystem» |
| `Vendor/Vendor.Web/src/lib/subsystemCatalog.ts` | توضیح `TRADE_IMPORT` در UI + کامنت |
| `Vendor/Vendor.Web/src/LicenseForm.tsx` | ثابت `TRADE_COMPANY_SCOPE_MESSAGE` (فارسی، مبنا D-059 و قرارداد v2/v3) + کامنت‌ها؛ متن قدیمی «فقط در حالت شرکت‌محور (D-094)» حذف شد |
| `tests/Licensing.Contracts.Tests/CustomerProvisioningPackageValidatorTests.cs` | کامنت + assertion روی `reason` (شامل D-059، نه D-094) |
| `tests/Vendor.Host.Tests/VendorLicenseConfigurationHttpIntegrationTests.cs` | assertionهای `reason` به‌روز شد |

**آزمون‌های جدید (CI):**

- `tests/Licensing.Contracts.Tests/TradeEntitlementScopeContractTests.cs` — قواعد دامنهٔ Trade: v1 رد با `module_code_unknown`؛ v2 تخصیص per-company بدون ارث‌بری بین شرکت‌های خواهر/هلدینگ و بدون entitlement سطح Tenant؛ v3 تخصیص صریح شرکت‌ها (`ModuleNotAllocatedToCompany`/`SubjectNotEntitled`/`TradeRequiresCompanyScope`) + اعتبارسنجی `(TenantId, CompanyId)`.
- `tests/Vendor.Host.Tests/TradeEntitlementProvisioningParityTests.cs` — هم‌معنایی runtime↔provisioning (نبود زیرسیستم در بستهٔ provisioning هرگز به «not entitled» تفسیر نمی‌شود؛ نشت entitlement بین شرکت‌ها نیست).

پوشش موجود (بدون تکرار): `VendorProvisioningCompanyReferenceRulesTests`، `CompanyModuleTradeEntitlementTests`، `EntitlementPolicyEngineTests`، `EntitlementPolicyV3Tests`، `ScopeEntitlementContractTests`، `TradeMultiCompanyTenantIsolationTests`.

## ۲) انتخاب یکپارچهٔ ماژول v1/v2/v3 (UI)

**ریشه:** انتخابگر مدرن (کارت زیرسیستم + پنل قابلیت‌های مستقل) فقط در v1 بود؛ در v2/v3 انتخاب ماژول داخل کارت‌های خالی شرکت/Subject پنهان بود و کاتالوگ‌ها/قواعد در `CompanyEntitlementsEditor`/`SubjectEntitlementsEditor` تکرار شده بودند.

**راه‌حل (بدون تغییر قرارداد API):** کامپوننت مشترک جدید `Vendor/Vendor.Web/src/components/license/ModuleSelectionPanel.tsx` (تنها پیاده‌سازی انتخابگر):

- `LICENSE_MODULE_OPTIONS` (۶ ماژول تجاری + آیکون + توضیح)، `FEATURE_CATALOG` (۵ قابلیت مستقل)، `FeatureDraft`/`emptyFeatureDraft`/`catalogEntry` — کاتالوگ واحد برای همهٔ مدل‌ها.
- `ModuleSelectionPanel` — کارت‌های زیرسیستم (انتخاب‌شده/انتخاب‌نشده، توضیح، دلیل غیرفعال)، شمارنده، حالت خالی، نمای «قابلیت‌های مستقل» با سلسله‌مراتب یکسان.
- `CapabilityControls` — افزودن/حذف/ویرایش قابلیت‌ها (enabled toggle / سقف max_count) با نام‌های دسترس‌پذیر یکتای `… — شرکت N` / `… — Subject N`.

**مصرف‌کننده‌ها:**

- **v1** (`LicenseSubsystemSelector.tsx`): wrapper نازک روی همان کامپوننت؛ DOM/آزمون‌های قبلی (`LicenseSubsystemSelector.test.tsx`) بدون تغییر پاس می‌شوند.
- **v2** (`CompanyEntitlementsEditor.tsx`): کارت‌های مدرن + پنل قابلیت داخل هر کارت شرکت؛ حالت خالی با یک دکمهٔ «افزودن شرکت»؛ انتخاب ماژول بلافاصله بعد از افزودن شرکت.
- **v3** (`SubjectEntitlementsEditor.tsx`): ماژول‌های خریداری‌شدهٔ Subject + قابلیت‌ها در کارت Subject؛ تخصیص شرکت‌ها با وضعیت خریداری‌شده/در دسترس (ماژول خریداری‌نشده توسط Subject مالک غیرفعال + دلیل فارسی)؛ حذف ماژول خرید از Subject، همان ماژول/قابلیت‌ها را از شرکت‌های تخصیص‌یافته هم حذف می‌کند (تخصیص هرگز از خرید بیشتر نمی‌شود).

**قواعد مالکیت حفظ‌شده (بدون تغییر قرارداد):** مالکیت v1 = Installation (subsystems[])، v2 = Company (`companies[].modules` per company)، v3 = Subject (خرید `subjects[].modules`) + تخصیص صریح Company (`companies[].subjectReference`)؛ payloadهای v1/v2/v3، draft restoration، validation و امضای لایسنس دست‌نخورده‌اند؛ Trade فقط برای شرکت خریدار واجد شرایط (v2 مستقیم، v3 با خرید Subject + تخصیص شرکت)؛ هیچ entitlement سطح نصب/Tenant برای v2/v3 و هیچ ارث‌بری بین شرکت‌ها/Subjectها نیست. تغییر مدل (v1↔v2↔v3) انتخاب‌های هر بخش را نگه می‌دارد (draft سراسری فرم تغییر نکرد).

## ۳) نتایج تست (2026-12-16، sandbox)

| مجموعه | نتیجه |
|---|---|
| `Vendor/Vendor.Web` typecheck | پاک |
| `Vendor/Vendor.Web` `npm test` | **442/442 موفق** (۴۱ فایل) — شامل `LicenseSubsystemSelector.test.tsx` (۴، بدون تغییر)، `LicenseForm.test.tsx` (۳۷)، `CompanyEntitlementsEditor.test.tsx` (۷ جدید)، `SubjectEntitlementsEditor.test.tsx` (۵ جدید) |
| `tests/vendor-ui` (node) | 66/66 موفق (`setup-layout` 29، `setup-state` 35، `subsystem-catalog-contract` 2) |
| `Vendor/Vendor.Web` `npm run build` | موفق (بازسازی `Vendor.Host/wwwroot` در همان commit) |
| .NET (`Licensing.Contracts.Tests`، `Vendor.Host.Tests`، …) | **اجرا نشد — بدون SDK در sandbox** (نصب‌کننده TLS شکست می‌خورد)؛ فقط CI |
| `git diff --check` | پاک |

**آزمون‌های جدید UI (Regression):** رندر v1/v2/v3؛ کارت‌های مدرن بلافاصله بعد از افزودن شرکت/Subject؛ جداسازی دو شرکت و دو Subject؛ persistence ماژول و قابلیت (enabled + max_count) در payload؛ محدودیت Trade (v2 قابل انتخاب per company؛ v3 تخصیص فقط از خرید Subject و حذف خودکار هنگام حذف خرید)؛ حذف ماژول = حذف قابلیت‌هایش؛ پیام جایگزین D-059 به‌جای D-094 در مسیر v1 (بدون درخواست شبکه).

## ۴) خارج از دامنه (عمدی)

- هیچ تغییر Schema/Migration/EF/امضا/کلید/activation/DeploymentType؛ error code `trade_requires_company_scope` و همهٔ کدهای خطا بدون تغییر.
- `VendorV3LicenseDraft.cs` فیلتر `code != TradeImport` برای Scopeهای Individual خودکار — **عمداً دست‌نخورده** (D-059/D-141: Subject حقیقی بدون شرکت، Trade نمی‌خرد).
- اسناد تاریخی (`WORK_LOG.md` خط ~4589، handoff PR #898) بازنویسی نشدند؛ تصحیح‌ها append-only ثبت شد.
- اجرای E2E/CI و merge انجام نشده است.
