# Handoff — Import واقعی V3 روی Customer با دیتابیس و Restart

- Issue: 929 (مأموریت Vendor — اولویت ۱: Import با دیتابیس)
- شاخه: `claude/vendor-v3-customer-import-sql` (روی شاخهٔ PR #952؛ وابسته به آن، چون از Helperهای همان استفاده می‌کند)
- تاریخ: 2026-12-10
- وضعیت: `Implemented` (تست)؛ Gate صدور V3 همچنان بسته.

## هدف
اثبات اینکه پاکت V3 واقعی Vendor روی Customer نصب، در دیتابیس ماندگار، پس از Restart بازیابی و تکرار/کاهش Sequence رد می‌شود؛ و پاکت نامعتبر هیچ دسترسی نمی‌سازد.

## تغییر
فقط تست: `tests/Vendor.Host.Tests/VendorV3SubjectEntitlementTests.CustomerImport.cs` (کد تولیدی تغییر نکرده).
- دیتابیس موقت `FaranouTests_V3Import_<guid>` از `FARANOU_TEST_SQLSERVER` ساخته و با Migration واقعی Customer بالا می‌آید و در پایان حذف می‌شود.
- واقعی: `ConfigurationLicenseTrustStore` (اعتماد از کلید عمومی)، `LicenseEnvelopeValidator`، `RevocationAwareLicenseEnvelopeValidator`، `CustomerLicenseImportService` (تراکنش Serializable + App-lock)، `CustomerLicenseRuntimeEvaluator`، `EntitlementPolicyEngine`.
- جایگزین (سخت‌افزاری، صریحاً اعلام): اثبات هویت Windows CNG (همیشه Valid) و حالت ضد-Rollback مبتنی بر TPM (لیست ابطال جاری و خالی در حافظه).
- Restart = نمونهٔ تازهٔ DbContext، Validator و Service روی همان دیتابیس.

## تست‌ها
1. نصب → Restart → ردیف `Current` با payload v3؛ Runtime قابل‌استفاده؛ `finance` مجاز و `sales` ممنوع؛ Import مجدد `AlreadyInstalled` بدون ردیف اضافه.
2. Sequence ماندگار: seq2 نصب؛ پس از Restart، seq1 (Downgrade) و seq2 دوم با امضای متفاوت (Replay) با `license_sequence_replay_or_downgrade` رد؛ seq3 نسخهٔ قبلی را `Superseded` می‌کند.
3. رد بدون اثر: دست‌کاری payload، دست‌کاری امضا، ماژول خریداری‌نشده (re-sign)، Installation دیگر، کلید نامعتبر، Mode اشتباه، enforcement خاموش؛ تعداد `InstalledLicenses` صفر و Runtime همچنان `license_missing`.
4. Cloud: قبل از شروع اعتبار رد (بدون ردیف)؛ پس از پایان قرارداد نصب با وضعیت `Restricted` و همهٔ ماژول‌ها ممنوع، پس از Restart هم.
5. سازگاری: پاکت قدیمی (غیر v3) با enforcement روشن و خاموش نصب و Runtime قابل‌استفاده.

## نتیجهٔ واقعی (SQL Server 2022 آزمایشی)
| مجموعه | اجرا | موفق | ناموفق | اجرا نشد |
|---|---|---|---|---|
| `CustomerImport_*` | 5 | 5 | 0 | 0 |
| کل `VendorV3SubjectEntitlementTests` | 33 | 33 | 0 | 0 |

اجرا نشد: کل `Vendor.Host.Tests` و `Template.Tests` (محلی)، Windows CNG واقعی، TPM سخت‌افزاری، مسیر HTTP/Host Customer برای Import (این تست‌ها Service لایهٔ Import را مستقیم صدا می‌زنند، نه Endpoint)، تست Individual Scope (`IndividualScopeNotSupported`، OD-31/D-141).

## ریسک و باقی‌مانده
- بدون `FARANOU_TEST_SQLSERVER` تست‌ها Skip می‌شوند و در حالت `FARANOU_REQUIRE_SQLSERVER=1` شکست می‌خورند.
- مسیر Endpoint/Host واقعی و Windows/TPM سخت‌افزاری باقی‌مانده‌اند.
