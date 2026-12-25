# تحویل وظیفه — ISSUE-UNNUMBERED-vendor-activation-bundle

- **Issue:** `UNNUMBERED`
- **Agent/مسئول:** Claude
- **تاریخ:** 2026-12-25
- **وضعیت:** پیاده‌سازی انجام شده؛ آزمون سرتاسری دستی باقی است

## هدف و معیارهای پذیرش
- [x] نصب سریع «فایل راه‌اندازی کامل» می‌دهد (لایسنس + فهرست ابطال + راه‌اندازی شرکت).
- [x] صفحهٔ فعال‌سازی مشتری بدون ورود اپراتور خطای روشن می‌دهد و فایل اشتباه را تشخیص می‌دهد.
- [ ] آزمایش دستی صدور تا فعال‌شدن روی نصب واقعی.

## خلاصه تغییرات
- صفحهٔ مشتری: دیگر به فرم اپراتور برنمی‌گردد؛ بسته‌بودن فعال‌سازی اعلام می‌شود؛ پیام مخصوص برای فایل قفل و فایل راه‌اندازی شرکت.
- Vendor: لایسنس شرکت‌محور در نصب سریع اختصاصی، «سقف کاربران»، دکمهٔ فایل کامل، فهرست ابطال پایه، رفع شفافیت منوی سه‌نقطه، پیام خطاهای فرم لایسنس.
- قفل کدی صدور v5 باز شد (D-167)؛ پرچم تنظیمات پیش‌فرض خاموش است.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Web/src/QuickInstall.tsx` و `lib/quickInstall.ts`
- `Vendor/Vendor.Host/Signing/VendorActivationBundleAssembler.cs`
- `Vendor/Vendor.Host/Authorization/VendorProvisioningCompanyReferenceGate.cs`
- `ClientApp/src/components/LicenseActivationPage.tsx` و `FirstActivationFlow.tsx`

## تنظیمات لازم برای آزمایش
- Vendor: `Provisioning:CompanyReferenceIssuance:Enabled=true` و `OfflineRevocation:SnapshotValidityDays` (۱ تا ۳۶۵) و کلیدهای امضا.
- مشتری: `Licensing:VendorTrustFile` (فایل `public-keys.json` امضای Development) و `Licensing:FirstActivation:Enabled=true`؛ صفحه روی خود سرور با localhost باز شود؛ پایگاه داده خالی.

## بررسی و آزمون
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build Template.sln -c Release` | موفق | بدون خطا |
| `Template.Tests` با SQL Server | 3177 موفق، 0 ناموفق، 30 رد شده از 3207 | |
| `Licensing.Contracts.Tests` | 493 موفق از 493 | |
| `Vendor.Host.Tests` با SQL Server | اجرای کامل: 1649 موفق، 2 ناموفق، 61 رد شده از 1712؛ آن دو با نام پایگاه دادهٔ درست دوباره اجرا و موفق شدند (6 از 6 در کلاس) | خطای اول از تنظیم محیط آزمون بود |
| Vendor.Web: typecheck، test، build | موفق؛ 719 از 719 | |
| ClientApp: typecheck، build، check:offline | موفق | |
| ClientApp: test | 1671 موفق، 3 ناموفق | همان 3 آزمون خروجی CSV ممیزی روی `main` دست‌نخورده هم ناموفق‌اند |
| `python3 scripts/check_static_assets.py` | موفق | |
| Windows، TPM، CNG، مرورگر، اجرای واقعی سرتاسری | اجرا نشده | |

## امنیت، داده و سازگاری
- قفل کدی صدور بستهٔ شرکت باز شده؛ بدون پرچم تنظیمات هیچ بسته‌ای صادر نمی‌شود. Migration ندارد.
- sequence فهرست ابطال ذخیره‌شده از 2 شروع می‌شود.

## ریسک‌ها و کارهای باقی‌مانده
- بستهٔ راه‌اندازی شرکت 24 ساعت اعتبار دارد.
- امضای تولیدی ابطال به HSM نیاز دارد؛ صدور v6 (مدیر محلی) در Vendor `NotImplemented`.
- لایسنس شرکت‌محور دکمهٔ «زیرسیستم‌ها» در فهرست ندارد و ستون آن «بدون زیرسیستم» است.
- فهرست لایسنس‌ها دکمهٔ فایل کامل ندارد.

## شناسه‌های Git
- Branch: `claude/activation-and-vendor-ui-fixes`

## به‌روزرسانی D-168 — استقلال کامل از سخت‌افزار (2026-12-25، ادامهٔ همین PR)

- **رفع بازمصرف sequence:** اسنپ‌شات کهنه یا غایب با توالی تازهٔ یکنوا از ledger تازهٔ `VendorOfflineRevocationLedgers` امضا و در همان ledger ثبت می‌شود (تخصیص مشترک با صدور ابطال، زیر یک قفل تراکنشی)؛ استفادهٔ تکراری همان پاکت را برمی‌گرداند و شکست امضا با rollback هیچ توالی باقی نمی‌گذارد. کف‌های D-167 ثابت‌اند (پایه = 1، ابطال ذخیره‌شده از 2). Migration فقط-افزودنی است.
- **امضای ابطال بدون HSM:** `WindowsCngOfflineRevocationSigningProvider` روی Software KSP با گواهی اختصاصی غیرقابل‌خروج؛ پیکربندی اختیاری `Signing:CertificateStore:OfflineRevocationKey` و مسیر خودکار `Signing:Automatic` گواهی چهارم را می‌سازد و Trust را منتشر می‌کند. بدون کلید پیکربندی‌شده، امضای ابطال مثل قبل Fail-Closed است. PKCS#11/HSM گزینهٔ اختیاری باقی است.
- **نصب بدون هیچ تیک رضایت:** نبود TPM در انتخاب خودکار، Software KSP را خودکار و با ثبت Audit انتخاب می‌کند (اصلاح D-166 با D-168)؛ فعال‌سازی با یک فایل و بدون هیچ فرمان یا تیک اضافه انجام می‌شود. پرچم رضایت فقط برای پیکربندی دستی Provider نرم‌افزاری است.
- **آزمون‌های تازه:** `VendorV3SubjectEntitlementTests.OfficialBundleSequenceLedger.cs` (سناریوهای کهنه/تکرار/شکست/ادامهٔ توالی روی SQL Server واقعی)، `WindowsCngOfflineRevocationSigningTests.cs` (قرارداد امضا و سیاست تفکیک کلید)، به‌روزرسانی آزمون‌های رضایت (`ActivationKeyConsentTests`، `FirstActivationIdentityAdoptionTests`، `KeyProtectionSourceContractTests`، `KeyProtectionWindowsRuntimeTests`).
- **محدودیت باقی‌مانده:** اجرای سرتاسری روی Windows با TPM غایب و HSM حاضر، و شواهد CI پلتفرم Windows، پس از push در CI تأیید می‌شوند؛ اجرای مرورگر نیز انجام نشده است.
