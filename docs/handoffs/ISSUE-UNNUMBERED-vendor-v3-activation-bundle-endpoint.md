# Handoff — Endpoint رسمی ساخت Activation Bundle (Vendor V3)

- Issue: UNNUMBERED
- شاخه: `claude/vendor-v3-activation-bundle-endpoint` (روی شاخهٔ #957؛ وابسته به #953/#955/#956/#957)

## خلاصه
Endpoint رسمی `POST /api/vendor/licenses/{licenseId}/activation-bundle/export` برای اپراتور مجاز Vendor اضافه شد. Endpoint فقط `VendorActivationBundleAssembler` را صدا می‌زند (خواندن و راستی‌آزمایی؛ بدون صدور جدید).

## کنترل‌ها
- Permission: `vendor.licenses.issue` موجود؛ Permission تازه ساخته نشد. Maker-Checker دو نفره وجود ندارد.
- کنترل منبع: license (`LicensesIssue`)، customer (`CustomersRead`)، installation (`InstallationsRead`)؛ شکست = 404 تا وجود منبع فاش نشود.
- Anti-forgery الزامی؛ پاسخ `no-store` و `Content-Disposition: attachment`.
- Audit: `vendor.activation-bundle.assembled` (موفق، آخرین مرحله؛ شکست Audit یعنی Bundle برگردانده نمی‌شود) و `vendor.activation-bundle.refused` (best-effort).
- Idempotency/همروندی: خروجی برای ورودی یکسان بایت‌به‌بایت یکسان است؛ ۴ درخواست هم‌زمان خروجی یکسان دادند.
- `VendorV3IssuanceGate` و `CustomerConsumerReady` بسته ماندند.

## تست (واقعی: SQL Server 2022 + Vendor Host + Customer Host روی HTTP)
- `BundleEndpoint_AuthorizedOperatorExportsTheOfficialBundle_UnauthorizedOperatorsLearnNothing_AndTheRealCustomerHostActivates`: anonymous→401؛ reader→403؛ بدون دسترسی customer→404؛ بدون antiforgery→400؛ ورودی نامعتبر→400؛ package/license ناشناس→404؛ موفق→200 و Bundle با Customer Host واقعی فعال شد.
- کل کلاس `VendorV3SubjectEntitlementTests`: اجرا 49، موفق 49، ناموفق 0، اجرا‌نشده 0.
- نکته: محدودکنندهٔ ورود Vendor (۵ تلاش در دقیقه برای هر IP) تضعیف نشد؛ تست پیش از ورود اپراتور مجاز ۶۲ ثانیه صبر می‌کند.

## اجرا نشد / محدودیت
- تست Windows CNG، kill واقعی process، Backup/Restore، Cloud: اجرا نشد.
- صدور V3 از مسیر Approval واقعی به‌دلیل بسته‌بودن `VendorV3IssuanceGate` ممکن نیست؛ Seed مستقیم Stand-in است و گواه Production نیست.

## ریسک‌ها / باقی‌مانده
- CI این PR هنوز بررسی نشده است.
