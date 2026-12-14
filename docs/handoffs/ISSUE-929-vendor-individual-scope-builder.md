# تحویل: Draft و Builder فردی در Vendor با Scope خودکار (PR-2 از D-141)

- Issue: 929 (گام ۳ — تعمیم Scope). شاخه: `claude/vendor-individual-scope-builder` (پایه: `claude/v3-scope-entitlements-contract`، PR #938).
- وضعیت (D-030): Draft/Builder = `Implemented`؛ صدور v3 = `Blocked` (Gate بسته)؛ Runtime مشتری = `NotImplemented`.

## خلاصه
- اپراتور فقط Subject حقیقی (`individual`)، ماژول/Feature، مدل Dedicated/Cloud و سقف کاربر (`ScopeMaxUsers`) را می‌دهد؛ Scope به‌صورت خودکار با `scopeReference` GUID سمت سرور ساخته می‌شود، بدون فیلد Company/Tenant و بدون ورود دستی شناسهٔ Scope.
- مرجع Scope در بازنویسی Draft ثابت می‌ماند؛ مرجع انتخابی اپراتور → `scope_reference_unknown`، تکراری → `scope_reference_duplicate`، سایر تخلفات → `invalid_v3_scope_allocation`.
- Scope روی Subject حقوقی رد می‌شود؛ `trade_import` از Scope حذف می‌شود (Trade فقط Company-only)؛ Scope در `maxCompanies` شمرده نمی‌شود (قرارداد هنوز `maxCompanies >= 1` می‌خواهد).
- Scope داخل `CompanyEntitlementsDraftJson` ذخیره می‌شود (فیلد اختیاری `scopes`)؛ Draftهای قدیمی بدون آن parse می‌شوند. بدون Migration.
- `VendorLicensePayloadBuilder` و Builder اصلاحیه، `scopeEntitlements` را در Payload v3 قرار می‌دهند؛ Fingerprint فقط در حضور Scope تغییر می‌کند.
- `VendorV3IssuanceGate` بسته ماند: صدور v3 همچنان `customer_enforcement_not_ready`.

## تست‌ها (نتیجهٔ واقعی، اجرای مستقل Lead)
- Build `Vendor/Vendor.Host` و `tests/Vendor.Host.Tests`: ۰ خطا.
- فیلتر مرتبط (`VendorIndividualScopeDraftTests` + تست‌های v3/Draft/Fingerprint): اجرا ۷۵، موفق ۷۵، ناموفق ۰ (بعد از اصلاح یافته‌های بازبینی؛ قبلاً ۶۶/۶۶).
- `Licensing.Contracts.Tests`: ۴۳۹/۴۳۹ (گزارش Agent، بدون تغییر).
- کل `Vendor.Host.Tests` بدون env کامل: ۹۴۸ موفق، ۱۷ ناموفق (تست‌های راه‌اندازی Host/ConnectionStrings)، ۱۸۸ رد‌شده؛ با مقایسهٔ baseline تأیید نشده که مرتبط نیستند → در CI بررسی می‌شود. تست‌های HTTP/SQL برای endpointهای create/update با `scopes` اجرا نشد/نوشته نشد.

## بازبینی مستقل
`code-reviewer`: بدون Critical/High. M1 (جابه‌جایی `scopeReference` بین Subjectها)، M2 (نادیده‌گرفتن بی‌صدای `ScopeMaxUsers`) و L1 (اعتبارسنجی `SubjectReference` در `TryParse`) اصلاح و تست شد؛ سقف `MaxUsersCeiling` به `VendorV3LicenseDraft.ExceedsMaxUsersCeiling` منتقل و تست واحد شد. L2: Draft فقط-فرد با ماژول غیرتجاری اکنون بدون `scopeMaxUsers` رد می‌شود (تغییر رفتار؛ Gate بسته است). L3: مرجع Scope فقط تا وقتی Subject در Draft می‌ماند پایدار است. L4 (dedupe شاخه‌های Fingerprint) عمداً انجام نشد تا Hash قبلی بایت‌به‌بایت حفظ شود. `security-reviewer` اجرا نشد (Gate بسته، بدون اثر Customer).

## محدودیت تست
تست HTTP/SQL برای endpointهای create/update با `scopes` وجود ندارد؛ هیچ Feature با `RequiredModule=TRADE_IMPORT` در کاتالوگ نیست پس شاخهٔ `RequiresTrade` فقط از طریق ماژول تست شد.

## بازبینی امنیتی مستقل (`security-reviewer`) و تعیین تکلیف
بدون Critical/High. تعیین تکلیف:
- L1 (دلیل و کارت ممیزی برای تغییر سقف کاربر Scope): اصلاح شد؛ `limit_change_reason_required` و کارت `vendor.license.limits-updated` با `field=scopeMaxUsers`.
- L2 (`scopes` روی Draft غیر v3 بی‌صدا حذف می‌شد): اکنون 400 `invalid_v3_scope_allocation`.
- L4 (تصادم شناسه‌ها): در قرارداد (#938) اصلاح شد و با merge وارد این شاخه می‌شود.
- L5 (Gate بر نوع درخواست): Gate روی `FormatVersion` نهایی Payload هم اعمال می‌شود؛ `TryBuildMaxCompaniesIncrease` برای Payload v3 `company_entitlements_require_payload_v2` می‌دهد (به‌جای guard `== 2` تا v1 نشکند).
- I1: snapshot اصلاحیه با `Scopes != null` رد می‌شود تا PR بعدی عمداً بازش کند.
- **L3 (سقف تعداد Scopeهای فردی در Plan) باز می‌ماند:** نیازمند تصمیم مالک OD-34؛ سیاست تجاری ساخته نشد.
- **M1 (حاکمیتی):** D-141 هنوز `Proposed/NeedsApproval` است و فقط در #937 وجود دارد؛ شکل قرارداد پس از امضای اولین Payload دارای Scope عملاً یک‌طرفه می‌شود. باز کردن `VendorV3IssuanceGate` منوط به تأیید D-141 و بسته‌شدن OD-34/OD-35 است.

## کار باقی‌مانده / ریسک
- ورودی Scope در مسیر Amendment (PR جداگانه)؛ UI سریع فردی؛ Migration M1/M2 (نیازمند تأیید مالک)؛ Runtime مشتری (PR-4/5).
