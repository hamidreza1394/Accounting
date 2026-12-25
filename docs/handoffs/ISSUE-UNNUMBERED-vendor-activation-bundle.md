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
- صفحهٔ مشتری: فعال‌سازی بدون ورود فقط در پنجرهٔ نخست و فقط برای مرورگر محلی باز می‌شود؛ مرورگر غیرمحلی راهنمای «روی خود سرور» را کنار صفحهٔ اپراتور می‌بیند (وضعیت مجوز، پیوند ورود و ایمپورت احرازشده از دست نمی‌رود)؛ پیام مخصوص برای فایل قفل و فایل راه‌اندازی شرکت.
- Vendor: لایسنس شرکت‌محور در نصب سریع اختصاصی، «سقف کاربران» (پس از رد قطعی اعتبارسنجی لایسنس قابل ویرایش می‌ماند)، دکمهٔ فایل کامل، فهرست ابطال پایه، رفع شفافیت منوی سه‌نقطه، پیام خطاهای فرم لایسنس.
- قفل کدی صدور v5 باز شد (D-167)؛ پرچم تنظیمات پیش‌فرض خاموش است.

## فایل‌های مهم تغییرکرده
- `Vendor/Vendor.Web/src/QuickInstall.tsx` و `lib/quickInstall.ts`
- `Vendor/Vendor.Host/Signing/VendorActivationBundleAssembler.cs`
- `Vendor/Vendor.Host/Authorization/VendorProvisioningCompanyReferenceGate.cs`
- `ClientApp/src/components/LicenseActivationPage.tsx` و `FirstActivationFlow.tsx`

## تنظیمات لازم برای آزمایش
- Vendor: `Provisioning:CompanyReferenceIssuance:Enabled=true` و `OfflineRevocation:SnapshotValidityDays` (۱ تا ۳۶۵) و کلیدهای امضا.
- مشتری: `Licensing:VendorTrustFile` و `Licensing:FirstActivation:Enabled=true`؛ صفحه روی خود سرور با localhost باز شود؛ پایگاه داده خالی.
- **تبدیل اجباری manifest امضای Development به فرمت Trust (CodeRabbit):** فایل `public-keys.json` مسیر Development شکل `{schemaVersion: 1, keys: [{purpose, keyId, publicKeySubjectPublicKeyInfoBase64, sha256Fingerprint, active}]}` دارد و پارسر `VendorTrustFile` آن را **نمی‌پذیرد**؛ اگر مستقیماً به `Licensing:VendorTrustFile` داده شود، شروع برنامهٔ مشتری با «vendor trust file was refused: unknown format» متوقف می‌شود. پیش از پیکربندی، یک `vendor-trust.json` با فرمت سخت‌گیرانهٔ سرور بسازید: `formatVersion` دقیقاً `1` و سه شیء غیرخالی `licenseKeys`، `provisioningKeys` و `revocationKeys`؛ برای هر کاربرد، مقدار `publicKeySubjectPublicKeyInfoBase64` کلید `active` همان Purpose در manifest را با همان `keyId` کپی کنید (Purposeهای Development: `license` ← `licenseKeys`، `provisioning` ← `provisioningKeys`، `offline-revocation` ← `revocationKeys`). اعتبارسنجی همان است که `scripts/lib/VendorTrustFile.ps1` و `check-vendor-trust-file.mjs` اجرا می‌کنند؛ سپس مسیر فایل ساخته‌شده را به `Licensing:VendorTrustFile` بدهید یا با `publish.ps1 -VendorTrustFile` بسته کنید. اعتماد هرگز از خود فایل فعال‌سازی گرفته نمی‌شود.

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
- قفل کدی صدور بستهٔ شرکت باز شده؛ بدون پرچم تنظیمات هیچ بسته‌ای صادر نمی‌شود.
- Migration فقط-افزودنی `VendorOfflineRevocationLedgers` (جدول تک‌ردیفی شمارندهٔ توالی؛ هیچ جدول یا ایندکس موجود تغییر نمی‌کند؛ ارتقا از اسکیمای قبلی و نصب تمیز هر دو پوشش داده شده‌اند).
- sequence فهرست ابطال ذخیره‌شده از 2 شروع می‌شود؛ فهرست پایهٔ بستهٔ فعال‌سازی = 1 (D-167/D-168).

## ریسک‌ها و کارهای باقی‌مانده
- بستهٔ راه‌اندازی شرکت 24 ساعت اعتبار دارد.
- امضای ابطال Production روی Windows CNG Software KSP طبق D-168 انجام می‌شود: گواهی نسخه‌دار را بسازید (`--offline-revocation-key-id`)، Thumbprint و KeyId را در `Signing:CertificateStore:OfflineRevocationKey` بگذارید و SPKI عمومی را در `OfflineRevocationSigningTrust:Keys` ثبت کنید؛ HSM همچنان گزینهٔ اختیاری قوی‌تر است. صدور v6 (مدیر محلی) در Vendor `NotImplemented`.
- نویسندهٔ Vendor قدیمی‌تر از D-168 در برابر پیشروی توالی توسط ledger کور است؛ اجرای هم‌زمان دو نسخهٔ Vendor روی یک پایگاه داده پشتیبانی نمی‌شود و ارتقا باید یک‌پارچه انجام شود (نویسندهٔ قدیمی جدول ledger را نمی‌بیند و می‌تواند sequence تکراری بسازد؛ سمت مشتری چنین فایلی را anti-replay رد می‌کند و هیچ کنترلی ضعیف نمی‌شود). بازگرداندن Schema به نسخهٔ قبل از ledger نیز همین اثر را دارد.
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

## دور دوم بازبینی (2026-12-25) — رفع یافته‌های CodeRabbit / CodeAnt / Sourcery

- **انقضای اسنپ‌شات قابل بازیابی شد (CodeRabbit):** اسنپ‌شات خوش‌ساخت و درست‌امضا که فقط از `ExpiresAtUtc` گذشته، با کد `activation_bundle_revocation_snapshot_expired` از «خراب/نامعتبر» جدا می‌شود و به مسیر جایگزینی (بازاستفادهٔ پاکت تازه‌تر یا امضای تازه زیر قفل مشترک) می‌رود؛ امضای نامعتبر و Payload خراب همچنان fail-closed است — هم در مسیر ذخیره‌شده و هم در مسیر ledger.
- **بازخوانی ledger زیر قفل تخصیص (CodeRabbit):** دو صدور هم‌زمان دیگر برای یک وضعیت تغییریافته دو توالی مصرف نمی‌کنند؛ پس از گرفتن قفل، ledger دوباره خوانده و پاکت تازهٔ آن مستقیماً بازاستفاده می‌شود.
- **انتظار امضای محدود (CodeRabbit):** امضای اسنپ‌شات در سازندهٔ فایل فعال‌سازی مثل مسیر صدور ابطال با `WaitAsync(15s)` محدود می‌شود؛ در Timeout با rollback خارج می‌شود و قفل توالی برای بقیه آزاد می‌ماند (عملیات امضای بومی لغو نمی‌شود، فقط نتیجه‌اش دور ریخته می‌شود).
- **ماژول CNG واقعی Purpose ابطال را می‌پذیرد (CodeRabbit):** `ValidateRequestedKey` کلید `OfflineRevocationKey` را هم قبول می‌کند و پراب purpose-محور `IsKeyAvailableAsync` به قرارداد ماژول اضافه شد؛ آزمون Windows واقعی (ساخت گواهی با `--offline-revocation-key-id` از CLI، امضا، راستی‌آزمایی با Trust مستقل، تفکیک کلیدها، و «گواهی غایب هرگز Ready نمی‌شود») افزوده شد.
- **آمادگی ابطال مستقل از سلامت امضای اصلی (CodeRabbit):** زیرسیستم `offline_revocation_signing` حالا خود گواهی ابطال، کلید خصوصی و تعداد کلیدهای فعال Trust را جداگانه بررسی می‌کند و پیام دقیق برای «کلید هست ولی Trust ثبت نشده» / «گواهی غیرقابل‌استفاده» می‌دهد؛ کلید ابطال نشسته/خراب، سلامت امضای اصلی را خراب نمی‌کند.
- **CLI گواهی ابطال (CodeRabbit):** `--offline-revocation-key-id` در `create-self-signed` پارس و به سازنده ارسال می‌شود؛ آزمون پارش روی هر دو پلتفرم.
- **رضایت Provider (CodeAnt/CodeRabbit):** پیش‌بررسی رضایت در `CustomerInstallationIdentityEnrollmentService` فقط وقتی اعمال می‌شود که انتخاب خودکار خاموش باشد؛ در انتخاب خودکار نردبان مرکزی همان سیاست D-168 را اجرا می‌کند و رد قبلی، فعال‌سازی بدون TPM را می‌شکست. در کِریمونی کلید، همان رضایت مؤثر (پرچم یا fallback خودکار پس از شکست TPM) هم به بررسی رد و هم به `Create` می‌رسد.
- **صفحهٔ فعال‌سازی مشتری (CodeRabbit):** `localClient:false` به‌تنهایی صفحهٔ اپراتور را حذف نمی‌کند؛ مرورگر غیرمحلی همان صفحهٔ اپراتور را با یادداشت «فعال‌سازی فقط روی خود سرور» می‌بیند؛ جریان ناشناس فقط برای مرورگر محلی در پنجرهٔ unlicensed/bootstrap_pending باز می‌شود. متن‌های صفحه در ماژول هم‌جوار `licenseMessages.ts` است (UI-02) و آزمون پیام بسته‌بودن، متن دقیق را می‌سنجد.
- **سقف کاربران نصب سریع (CodeRabbit):** ورودی سقف کاربران فقط تا رد قطعی اعتبارسنجی لایسنس قفل می‌ماند و پس از آن قابل ویرایش است تا تلاش بعدی مقدار اصلاح‌شده را بفرستد؛ آزمون رگرسیون افزوده شد. نوع نسخه در fieldset مستقل با قفل روی وجود نصب.
- **پیام فرم لایسنس (CodeRabbit):** پیام `installation_license_exists` اکنون می‌گوید ویرایش فقط برای پیش‌نویس ممکن است.
- **ساعت آزمون‌های ledger (CodeRabbit):** آزمون‌های توالی با ساعت کنترل‌شدهٔ ثابت مشترک بین مصنوع‌های seed و سازندهٔ فایل اجرا می‌شوند و با پیشرفت ساعت واقعی نه شکست می‌خورند و نه معنی‌شان عوض می‌شود (اسنپ‌شات کهنه نسبت به مجوز، اما در ساعت کنترل‌شده نشکن).
- **نشتی امضا در شکست Audit (Sourcery):** آزمون حالا تأیید می‌کند نتیجهٔ دورریخته هیچ بایت امضایی ندارد.
- **نردبان واقعی در سناریوی بدون TPM (Sourcery):** آزمون فعال‌سازی بدون TPM علاوه بر مسیر HTTP، هستهٔ تصمیم واقعی `ResolveProvider` را در هر دو شاخهٔ خودکار/دستی می‌سنجد.
- **مستندات:** سند handoff و `KEY_PROTECTION_AUTO_SELECTION.md` اصلاح شدند (تبدیل `public-keys.json` به `vendor-trust.json`، محل ثبت `SoftwareProviderRiskAcceptedAtUtc`، Migration واقعی، امضای ابطال نرم‌افزاری به‌جای HSM).
