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

## کار باقی‌مانده / ریسک
- ورودی Scope در مسیر Amendment (PR جداگانه)؛ UI سریع فردی؛ Migration M1/M2 (نیازمند تأیید مالک)؛ Runtime مشتری (PR-4/5).
