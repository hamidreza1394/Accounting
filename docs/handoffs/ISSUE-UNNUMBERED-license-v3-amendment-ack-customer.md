# تحویل وظیفه — ISSUE-UNNUMBERED-license-v3-amendment-ack-customer

- **Issue:** UNNUMBERED (مرحلهٔ ۴ D-137، بخش Customer)
- **تاریخ:** 2026-12-07
- **وضعیت:** پیاده‌سازی‌شده (سمت Customer). `Verified` فقط پس از CI سبز. بخش Vendor (Builder/Amendment v3) در PR جدا است و در این PR نیست.

## هدف
تولید ACK امضاشدهٔ Customer برای Amendment لایسنس، متصل به نتیجهٔ واقعی Import. Vendor از قبل تحویل/ACK برای Amendment v1/v2 را دارد (`VendorLicenseAmendmentEndpoints`)؛ این PR تولیدکنندهٔ سمت Customer را اضافه می‌کند. هیچ پروتکل امضای دوم ساخته نشد: همان `CustomerProvisioningAcknowledgement`، Signer و Trust Store موجود استفاده می‌شوند. **بدون Migration** (وضعیت = ردیف موجود `InstalledLicenses`).

## رفتار
- `CustomerLicenseAmendmentAcknowledgementService.ProcessAsync`: اعتبارسنجی بسته (GUID، nonce و digest به‌صورت hex حروف کوچک ۶۴ کاراکتری، سقف طول Envelope)، تطبیق digest بستهٔ Vendor با `PayloadJson` واقعی، تأیید `CustomerReference` در Tenantهای محلی، سپس Import از مسیر موجود.
- **Applied** فقط اگر ردیف `InstalledLicenses` با همان `InstallationId` و `PayloadDigest` وجود داشته باشد؛ زمان پردازش = `ImportedAtUtc` ذخیره‌شده، پس Retry بایت‌به‌بایت یکسان است (Vendor فقط ACK اول را می‌پذیرد و digest متفاوت را Conflict می‌داند).
- **Rejected** فقط برای نتیجه‌های سیاستی پایدار پس از تأیید امضا: `license_status_policy_unapproved`، `license_id_change_requires_reactivation`، `license_sequence_replay_or_downgrade`، `license_revoked` و `payload_structure_invalid` (شامل v3 تا زمانی که Runtime آن را رد می‌کند) با کدهای مجاز Vendor. قبل از Rejected بررسی می‌شود که Payload همان از قبل نصب نشده باشد (آنگاه Applied).
- بدون ACK (قابل Retry، Vendor در Delivered می‌ماند): بستهٔ ناقص، Digest نامطابق، Reference ناشناخته، خطای امضا/Key/تنظیمات محلی (`signature_invalid`، `kid_*`، `evaluation_invalid`، `offline_revocation_unavailable`…)، تعارض/Concurrency دیتابیس، Signer در دسترس نیست یا Key غیرمعتمد.
- Endpoint: `POST /api/v1/licensing/amendments/process` (Infrastructure، Anti-forgery، Rate limit، no-store)؛ `InstallationId` از تنظیمات سرور، بدنهٔ درخواست هیچ شناسهٔ Installation/Tenant/Company ندارد.
- v3 همچنان در Runtime فعال نیست: Import آن را رد می‌کند و ACK هرگز Applied نمی‌شود. ACK موفق = «Amendment نصب شد»، نه «Enforcement سیاست v3 فعال است».

## محدودیت‌ها و ریسک‌های ثبت‌شده
- Rejected بدون زمان ذخیره‌شده است؛ ACK مجدد امضاشده ممکن است با ACK گم‌شدهٔ اول متفاوت باشد و Vendor Conflict بدهد (اولی برنده). پایدارسازی نیازمند ذخیرهٔ وضعیت (Migration) است و در این PR انجام نشد.
- `CustomerReference` فقط به وجود در Tenantهای نصب محلی تطبیق داده می‌شود؛ Payload لایسنس آن را ندارد.
- ACK دامنهٔ جدا از ACK Provisioning ندارد (همان Schema/Key)؛ جداسازی نیازمند نسخهٔ بعدی Schema است.
- `ReacknowledgeAppliedAsync` هنوز به Endpoint وصل نشده است.
- Cross-tenant/Company: Amendment سطح Installation است؛ تطبیق Company در Resolver (مرحلهٔ ۲) انجام می‌شود.

## بازبینی امنیتی مستقل (`security-reviewer`)
HIGH-1 (تبدیل خطای گذرای دیتابیس به Rejected نهایی) و MEDIUM-1/2 (Rejected کاذب برای Amendment نصب‌شده؛ Rejected از دست‌کاری امضا/پیکربندی محلی) پذیرفته و اصلاح شد؛ MEDIUM-3 و LOW-1/2 در بالا مستند شد؛ LOW-3/4 با تست و بررسی طول اصلاح شد.

## رسیدگی به CodeRabbit
(۱) Endpoint اکنون Principal اصلی Infrastructure بدون Claim شناسهٔ کاربر را می‌پذیرد (Actor ممنوع‌نیست، فقط اختیاری در Audit). (۲) بازگشت به Applied برای Payload نصب‌شده فقط پس از نتیجهٔ سیاستی پایدار (پس از تأیید امضا) انجام می‌شود؛ امضای دست‌کاری‌شده ACK نمی‌گیرد. (۳) تست v3 با Payload واقعی v3 و قاعدهٔ پشتیبانی تولیدی `IsSupportedFormatVersion` بازنویسی شد.

## آزمون (نتایج واقعی)
- `CustomerLicenseAmendmentAcknowledgementServiceTests`: 20 از 20 موفق (پس از رسیدگی به CodeRabbit)؛ جهش عمدی (زمان Applied و نگاشت Rejected) ۲ تست را قرمز کرد.
- `CustomerLicenseImportServiceTests` 8/8، `CompanyScopedEndpointGateInventoryTests` 5/5، `LicenseRuntimeGateTests` 11/11.
- اجرای کامل `Template.Tests` روی SQL Server آزمایشی: نتیجه در بخش PR/CI ثبت می‌شود؛ `Vendor.Host.Tests` و `Licensing.Contracts.Tests` اجرا نشد (بدون تغییر).
