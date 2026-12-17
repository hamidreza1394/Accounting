# تحویل وظیفه — ISSUE-UNNUMBERED-installation-registration-implementation

- **Issue:** `UNNUMBERED` (مأموریت مستقل مالک محصول: «اجرای ثبت خودکار هویت نصب سرور مشتری» بر پایهٔ قرارداد PR #991)
- **Agent/مسئول:** Z.ai (GLM) — مأموریت موازی مستقل، بدون تماس با شاخه‌های Arena و PR #992/#993
- **تاریخ:** 2026-12-17
- **وضعیت:** انجام‌شده (بدون Merge؛ انتشار در شاخه مستقل و PR جداگانه برای بازبینی)

## هدف و معیارهای پذیرش
- [x] گسترش قرارداد موجود PR #991 به پیاده‌سازی واقعی، بدون قرارداد/مدل/API/مهاجرت موازی
- [x] جمع‌آوری خودکار مشخصات سرور مشتری (CPU، RAM، مادربرد، BIOS، OS/Build، SQL Server، .NET، Provider) روی ویندوز؛ بدون سریال خام، MAC، MachineGuid خام، رمز یا داده حسابداری
- [x] اجرای fallback تأییدشدهٔ D-099 (اصلاحیهٔ 2026-12-16): TPM 2.0 در دسترس → HardwareTpm؛ در نبود TPM ادامهٔ خودکار با Windows Software KSP و حفظ صادقانهٔ `SoftwareProtected`
- [x] ثبت Vendor با Baseline نسخه‌دار، Idempotent، امضاشده و مقاوم به Replay
- [x] ثبت سرور اول اتمیک؛ نصب دوم همان CustomerReference به بررسی اپراتور می‌رود و هرگز baseline فعلی را قفل یا حذف نمی‌کند
- [x] پوشش تست: Retry، Replay، تغییر کوچک نرم‌افزار، تغییر هویت سخت‌افزار/کلید، سناریوی بدون TPM، تست واقعی ویندوزی با Runner اختصاصی
- [x] Build و Test سبز روی محیط قابل‌دسترس؛ عدم تغییر Migration مشتری؛ گزارش صادقانهٔ اجرا نشده‌ها

## خلاصه تغییرات
- **Customer:** جمع‌آوری فکت‌ها از Registry + kernel32 (`WindowsInstallationServerInventoryCollector`؛ هر fact مستقل و null-safe) → نگاشت خالص به پروفایل‌های قرارداد (`InstallationRegistrationProfileMapper`) → ساخت و امضای درخواست (`InstallationRegistrationRequestFactory` + `WindowsCngLicenseInstallationKeyProvisioner.SignCanonicalPayload` به‌عنوان امضای payload کاننیکال با همان کلید non-exportable) → ارسال/راستی‌آزمایی پاسخ (`CustomerInstallationRegistrationService` با binding کامل قرارداد) → Endpoint فقط‌لوکال `POST /api/v1/licensing/installation-registration` (الگوی D-142: لوکال‌-only، rate-limited، antiforgery، خاموش به‌صورت پیش‌فرض با `Licensing:InstallationRegistration:Enabled`).
- **Vendor:** entity و جدول `VendorInstallationRegistrations` (Baseline نسخه‌دار؛ ایندکس یکتای فیلترشده `Status='Current'`) و `VendorInstallationRegistrationConsumedRequests` (RequestId = کلید idempotency؛ Nonce یکتا؛ پاسخ امضاشدهٔ ذخیره‌شده برای replay عیناً بازگردانده می‌شود)؛ سرویس `VendorInstallationRegistrationService` با تراکنش Serializable؛ سیاست خالص `VendorInstallationRegistrationDecisionPolicy`؛ Endpointهای `POST /api/vendor/installations/registration` (M2M، امضاآگاه، rate-limited) و `.../registration/import` (اپراتور، antiforgery + `vendor.installations.manage`)؛ پاسخ با `ILicenseSigningProvider` (همان anchor اعتماد مجوز) امضا می‌شود.
- **CI:** مسیرها و یک step تست واقعی ویندوزی جدید (`Template.Tests.Licensing.InstallationRegistration.*`) به `customer-key-protection-windows.yml` اضافه شد.

## فایل‌های مهم تغییرکرده
- `Server/Infrastructure/Licensing/InstallationRegistration/InstallationRegistrationContracts.cs` — Options، فکت‌ها، Interfaceهای Collector/Signer
- `Server/Infrastructure/Licensing/InstallationRegistration/WindowsInstallationServerInventoryCollector.cs` — جمع‌آوری واقعی ویندوز + خواندن نسخه/ویرایش SQL Server روی کانکشن موجود
- `Server/Infrastructure/Licensing/InstallationRegistration/InstallationRegistrationProfileMapper.cs` — نگاشت خالص، پاک‌سازی متن، نشان‌های Cloud
- `Server/Infrastructure/Licensing/InstallationRegistration/InstallationRegistrationRequestFactory.cs` — ساخت درخواست/Envelope قرارداد
- `Server/Infrastructure/Licensing/InstallationRegistration/CustomerInstallationRegistrationService.cs` — ارکستراسیون، راستی‌آزمایی پاسخ، Audit، idempotency
- `Server/Infrastructure/Licensing/InstallationRegistration/WindowsCngInstallationRegistrationSigner.cs` — امضای واقعی CNG (TPM یا Software KSP)
- `Server/Infrastructure/Licensing/WindowsCngLicenseInstallationKeyProvisioner.cs` — متد additive `SignCanonicalPayload` (بدون تغییر رفتار موجود)
- `Server/Api/LicensingInstallationRegistrationEndpoints.cs` + `Server/Api/ApiEndpoints.cs` + `Server/Program.cs` — سطح HTTP و DI
- `Vendor/Vendor.Persistence/Domain/VendorInstallationRegistration.cs` + `VendorDbContext.cs` — entity/جدول‌ها و قیود
- `Vendor/Vendor.Persistence/Migrations/20261217150326_VendorAddInstallationRegistration.{cs,Designer.cs}` + `VendorDbContextModelSnapshot.cs` — Migration Vendor
- `Vendor/Vendor.Host/Authorization/VendorInstallationRegistrationDecisionPolicy.cs` — سیاست خالص تصمیم
- `Vendor/Vendor.Host/Authorization/VendorInstallationRegistrationService.cs` — Processor امضا/replay/persist
- `Vendor/Vendor.Host/Authorization/VendorInstallationRegistrationEndpoints.cs` + `Vendor/Vendor.Host/Program.cs` — Endpointها، rate limiter، DI
- `tests/Template.Tests/Licensing/InstallationRegistration/*` — ۲۶ تست (نگاشت، factory، سرویس، ویندوز واقعی)
- `tests/Vendor.Host.Tests/VendorInstallationRegistrationDecisionPolicyTests.cs`، `VendorInstallationRegistrationEndpointTests.cs`، `VendorCustomerInstallationRegistrationE2ETests.cs` (+ Support) — ۱۶ تست Vendor شامل E2E دوطرفه
- `tests/Vendor.Host.Tests/Vendor.Host.Tests.csproj` — افزودن `Microsoft.EntityFrameworkCore.InMemory` فقط برای تست
- `tests/Vendor.Host.Tests/VendorPermissionAuthorizationTests.cs` — ثبت مسیر ناشناس جدید در allow-list منتورشده
- `.github/workflows/customer-key-protection-windows.yml` — مسیرها + step تست ویندوزی جدید
- `docs/LICENSING_WORKFLOWS.md`، `docs/WORK_LOG.md`، همین Handoff

## تصمیم‌های فنی
- **بدون قرارداد موازی:** شکل (shape) قرارداد PR #991 دست‌نخورده ماند؛ فقط مصرف‌کننده/تولیدکنندهٔ واقعی ساخته شد.
- **بدون WMI/وابستگی جدید runtime:** جمع‌آوری با Registry + kernel32 (هم‌سبک با Tpm2CapabilityProbe)؛ وابستگی جدید فقط `Microsoft.EntityFrameworkCore.InMemory` در پروژهٔ تست Vendor.
- **امضای پاسخ Vendor با `ILicenseSigningProvider`:** همان anchor اعتماد لایسنس؛ مشتری با `Licensing:TrustedLicenseKeys` راستی‌آزمایی می‌کند — نوع کلید جدید معرفی نشد.
- **State مشتری در Audit chain:** برای پرهیز از Migration دیتابیس مشتری (الزام تأیید صریح AGENTS.md §5.2)؛ Vendor مرجع حقیقت Baseline است.
- **سیاست تغییرات:** تغییر Software facts → نسخهٔ Accepted جدید (نسخه‌دار)؛ تغییر کلید/هویت سخت‌افزار → PendingReview بدون Supersede (هیچ Hard Lockی به‌وجود نمی‌آید؛ هم‌راستا با اصلاحیهٔ D-099).
- **شناسایی Cloud محافظه‌کارانه و بدون شبکه:** نشان‌های AWS/Azure/GCP از SystemInformation؛ Hyper-V محلی می‌تواند «Azure» برچسب بخورد (تقریب مستندشده، فقط اطلاعاتی؛ digest هویت ابری عمداً null و به PR بعدی موکول شد).

## بررسی و آزمون (نتایج واقعی)
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build Server/Server.csproj -c Release` | موفق | SDK 10.0.405؛ بدون warning جدید در فایل‌های این وظیفه |
| `dotnet build Vendor/Vendor.Host/Vendor.Host.csproj -c Release` | موفق | فقط warningهای از پیش موجود |
| `dotnet test tests/Template.Tests --filter-class "Template.Tests.Licensing.*"` | موفق | 135 کل: 121 Pass / 14 Skipped (تست‌های Windows-only روی Linux) |
| `dotnet test tests/Template.Tests -c Release` (کامل) | موفق | **2901** کل: 2510 Pass / 391 Skipped / 0 Failed |
| `dotnet test tests/Vendor.Host.Tests --filter FQN~InstallationRegistration` | موفق | **16/16** Pass (شامل ۵ E2E دوطرفه و سطح HTTP) |
| `dotnet test tests/Vendor.Host.Tests` (کامل، محلی بدون SQL Server) | 20 Fail | **همان ۲۰ تست** روی `main` خالص هم Fail است (SQL Server/SoftHSM-gated) — صفر رگرسیون (مقایسه با worktree `main` انجام شد) |
| `dotnet ef migrations has-pending-model-changes` | «No changes» | snapshot به‌روز؛ CI `ef-snapshot` معتبر خواهد بود |
| تست ویندوزی واقعی (`WindowsInstallationInventoryCollectorTests`، CNG signer) | روی Linux اجرا نشد | فقط در `customer-key-protection-windows` (windows-latest) اجرا می‌شود؛ روی Linux طبق طراحی Skip |

## امنیت، داده و سازگاری
- کلید خصوصی هرگز از سرور مشتری خارج نمی‌شود؛ فقط metadata عمومی (SPKI عمومی، fingerprint، digests) منتقل می‌شود.
- روی مسیر M2M هیچ خواندن/نوشتن DB پیش از راستی‌آزمایی امضا رخ نمی‌دهد؛ rate-limited و size-capped؛ پاسخ‌ها `no-store`.
- افزودنیِ Migration فقط Vendor DB است (الگوی PRهای قبلی Vendor)؛ **هیچ Migration دیتابیس مشتری تغییر نکرد.**
- `AssuranceLevel` صادقانه حمل و در Vendor ذخیره می‌شود؛ SoftwareProtected هرگز HardwareTpm تفسیر نمی‌شود.
- نسخهٔ قرارداد (SchemaVersion=1) و الگوریتم (ECDSA P-256/SHA-256، IEEE P1363) بدون تغییر.

## ریسک‌ها و کارهای باقی‌مانده
- مراجعهٔ PendingReview توسط اپراتور (endpoint/UI تصمیم‌گیری) در PR بعدی؛ تا آن زمان PendingReview فقط «ثبت برای بررسی» است و baseline فعلی را تغییر نمی‌دهد.
- اتصال CustomerReference به حساب واقعی مشتری (invitation/authorization) و UI Vendor هنوز اجرا نشده‌اند.
- جمع‌آوری هویت ابری (instance identity document) برای `CloudInstanceIdentityDigestSha256` به PR بعدی موکول شد (قرارداد optional است).
- اجرای CI واقعی (شامل SQL Server، SoftHSM، Windows runner) با Push این شاخه صادر می‌شود؛ نتیجهٔ CI در PR گزارش خواهد شد.
- Integration روی SQL Server واقعی برای ایندکس فیلترشدهٔ baseline در CI انجام می‌شود؛ محلی فقط InMemory بود.

## شناسه‌های Git
- Branch: `feat/installation-registration-implementation` (از `main` @ `f88a33b0` شامل PR #991)
- Commit: در بخش «شناسه‌های Git» گزارش نهایی در PR ثبت می‌شود
- Pull Request: پس از Push ایجاد می‌شود؛ Merge توسط Maintainer انجام خواهد شد (این Agent Merge نمی‌کند)
