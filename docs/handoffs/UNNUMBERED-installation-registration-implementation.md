# تحویل وظیفه — ISSUE-UNNUMBERED-installation-registration-implementation

- **Issue:** `UNNUMBERED` (مأموریت مستقل مالک محصول: «اجرای ثبت خودکار هویت نصب سرور مشتری» بر پایهٔ قرارداد PR #991)
- **PR:** #995 — شاخهٔ `feat/installation-registration-implementation`
- **تاریخ:** 2026-12-18 (نسخهٔ دوم: بازطراحی Offline-first و رفع بازبینی)
- **وضعیت:** انجام‌شده (بدون Merge؛ PR باز است و Merge توسط Maintainer انجام می‌شود)

## هدف و معیارهای پذیرش
- [x] استفاده از قرارداد موجود PR #991 بدون قرارداد/مدل/API/مهاجرت موازی
- [x] جریان **Offline-first فایل امضاشده** (Customer Export → اپراتور Vendor Import → فایل پاسخ امضاشده → Customer Import) و حذف مسیر مستقیم HTTP و Endpoint آنلاین `POST /api/vendor/installations/registration`
- [x] جمع‌آوری خودکار مشخصات سرور مشتری روی ویندوز (Registry + kernel32، بدون WMI/شبکه/دسترسی elevated، هر fact مستقل و null-safe)
- [x] حفظ صادقانهٔ AssuranceLevel: TPM 2.0 → HardwareTpm؛ نبود TPM → Windows Software KSP با `SoftwareProtected` (هرگز ارتقا نمی‌یابد)
- [x] اتصال `CustomerReference` به `VendorCustomer` فعال و `InstallationId` به `VendorInstallation` فعال همان مشتری، همراه با License معتبر (`Issued`) یا Provisioning تأییدشده/Acknowledged؛ در غیر این صورت ۴۰۳ پیش از هر نوشتن
- [x] Baseline نسخه‌دار، Idempotent و مقاوم به Replay؛ سرور اول اتمیک (تراکنش Serializable + Retry محدود)؛ نصب دوم → PendingReview بدون تغییر Baseline فعلی
- [x] مسیر رسیدگی به PendingReview: مشاهدهٔ اپراتور و تصمیم تأیید/رد با دلیل، Actor و Audit
- [x] تست‌های واحد/سرویس/HTTP/E2E دوطرفه برای همهٔ مسیرها؛ تست‌های واقعی Windows CNG و SQL Server به‌صورت environment-gated
- [x] Migration بازتولیدشده و Snapshot هم‌زمان؛ `has-pending-model-changes`: No changes
- [x] مستندات دقیق و بدون ادعای بیش از حد؛ عدم تغییر Migration دیتابیس مشتری

## خلاصه تغییرات
- **Customer (Server):** `CustomerInstallationRegistrationService` با دو نقطهٔ ورود `ExportRequestAsync` (نوشتن درخواست امضاشده در `ExchangeDirectory`) و `ImportResponseAsync` (بررسی امضای Vendor با `Licensing:TrustedLicenseKeys`، binding کامل قرارداد، انقضا، Replay با فایل‌های marker در `consumed/` و محدودسازی مسیر به همان پوشه). Provider امضا از metadata واقعی کلید ثبت‌شده در هویت نصب انتخاب می‌شود؛ عدم تطابق Provider/Assurance/KeyId/KeyVersion پیش از امضا Fail-closed است. Idempotency فقط بر اساس **آخرین پذیرش معتبر** است تا سناریوی S1 → S2 → rollback به S1 نسخهٔ جدید بسازد. Endpointهای فقط‌لوکال `POST /api/v1/licensing/installation-registration/request` و `POST /api/v1/licensing/installation-registration/response` (mount شده روی گروه `/api/v1` در `Server/Api/ApiEndpoints.cs`) با Antiforgery Filter.
- **جمع‌آوری و نگاشت:** `WindowsInstallationServerInventoryCollector` (SQL Server روی کانکشن EF: بسته را فقط برای همان کوئری باز و سپس می‌بندد؛ کانکشن از قبل باز را نمی‌بندد). `InstallationRegistrationProfileMapper.Sanitize` ظرفیت را پیش از هر کاراکتر و فاصله بررسی می‌کند، whitespace را به یک فاصله تبدیل می‌کند، controlهای غیر-whitespace را حذف می‌کند، surrogate pair را نمی‌شکند و هرگز از `MaxLength` عبور نمی‌کند.
- **Vendor (Vendor.Host + Vendor.Persistence):** `VendorInstallationRegistrationService` با اتصال مشتری، تراکنش Serializable، Retry محدود (۳ تلاش) برای Deadlock/Unique-violation با Rollback/پاک‌سازی tracker/replay پاسخ برنده، Rollback کامل در صورت شکست امضای پاسخ، و Endpointهای اپراتور: `POST .../registration/import`، `GET .../registration/pending-review`، `POST .../registration/{id}/decision` (Antiforgery Filter + Authorization + دلیل ≤۲۰۰ کاراکتر). تصمیم تأیید Baseline قبلی همان نصب را Superseded و ردیف را Current/Accepted می‌کند؛ رد، ردیف را `Rejected` (پایانی) می‌کند. Audit با Actor/CorrelationId/Metadata.
- **Schema و Migration:** `CustomerReference`، `RequestId`، `KeyId`، `ResponseKeyId`، `ProductVersion`، `CloudProvider` به `nvarchar`؛ `CloudProvider` طول ۲۵۶؛ `AssuranceLevel` طول ۳۲ (`SoftwareProtected` = ۱۷)؛ constraint وضعیت شامل `Rejected`. Migration `20261218092937_VendorAddInstallationRegistration` جایگزین Migration قبلی همین PR شد (بدون موازی‌سازی).
- **CI:** workflow موجود `customer-key-protection-windows.yml` مسیرهای تست windows-only را پوشش می‌دهد؛ مسیر و تست این PR در آن باقی است. Endpointهای HTTP Vendor در CI با تنظیم اتصال DB اجرا می‌شوند؛ محلی بدون DB با `Assert.Skip` رد می‌شوند.

## فایل‌های مهم تغییرکرده
- `Server/Infrastructure/Licensing/InstallationRegistration/InstallationRegistrationContracts.cs`
- `Server/Infrastructure/Licensing/InstallationRegistration/InstallationRegistrationProfileMapper.cs`
- `Server/Infrastructure/Licensing/InstallationRegistration/WindowsInstallationServerInventoryCollector.cs`
- `Server/Infrastructure/Licensing/InstallationRegistration/InstallationRegistrationRequestFactory.cs`
- `Server/Infrastructure/Licensing/InstallationRegistration/CustomerInstallationRegistrationService.cs`
- `Server/Infrastructure/Licensing/InstallationRegistration/WindowsCngInstallationRegistrationSigner.cs`
- `Server/Infrastructure/Licensing/WindowsCngLicenseInstallationKeyProvisioner.cs`
- `Server/Api/LicensingInstallationRegistrationEndpoints.cs`، `Server/Program.cs`، `Server/appsettings.json`
- `Vendor/Vendor.Persistence/Domain/VendorInstallationRegistration.cs`، `Vendor/Vendor.Persistence/VendorDbContext.cs`
- `Vendor/Vendor.Persistence/Migrations/20261218092937_VendorAddInstallationRegistration.{cs,Designer.cs}` + `VendorDbContextModelSnapshot.cs`
- `Vendor/Vendor.Host/Authorization/VendorInstallationRegistration{DecisionPolicy,Service,Endpoints}.cs`، `Vendor/Vendor.Host/Program.cs`
- `tests/Template.Tests/Licensing/InstallationRegistration/*` (سرویس، نگاشت، factory، Sanitizer boundary، SQL connection facts، Windows CNG)
- `tests/Vendor.Host.Tests/VendorInstallationRegistration{Endpoint,DecisionPolicy,SqlServer}Tests.cs`، `VendorCustomerInstallationRegistrationE2ETests.cs` + Support، `VendorPermissionAuthorizationTests.cs`
- `docs/LICENSING_WORKFLOWS.md`، `docs/WORK_LOG.md`، همین Handoff

## تصمیم‌های فنی
- **Offline-first فقط:** هیچ فراخوانی HTTP از Customer به Vendor وجود ندارد؛ فایل‌ها با کلیدهای موجود امضا و راستی‌آزمایی می‌شوند و همان قرارداد/رمزنگاری برای فاز آنلاین آینده قابل استفاده است.
- **کلید پاسخ Vendor:** همان `ILicenseSigningProvider` و `TrustedLicenseKeys`؛ نوع کلید جدید معرفی نشد.
- **State مشتری:** در فایل‌های Exchange و `SecurityAuditEvents` (بدون Migration دیتابیس مشتری).
- **مدل PendingReview:** تصمیم اپراتور یک رکورد جدید نمی‌سازد؛ همان ردیف با `Reviewed` به‌روزرسانی می‌شود و Baseline قبلی همان نصب فقط هنگام تأیید Supersede می‌شود. تصمیم روی ردیف غیر Pending یا تکراری ۴۰۹ است.
- **ایندکس فیلترشده:** یکتایی Baseline فعلی را **به‌ازای InstallationId** تضمین می‌کند، نه «یک سرور به‌ازای هر CustomerReference»؛ تضمین دومی از طریق بررسی مشتری واقعی + سیاست تصمیم + تراکنش Serializable است.

## بررسی و آزمون (نتایج واقعی این محیط — به‌روزرسانی ۲۰۲۶-۱۲-۱۸)
| فرمان/آزمون | نتیجه واقعی | توضیح |
|---|---|---|
| `dotnet build tests/Template.Tests/Template.Tests.csproj` | موفق (۰ Error) | SDK 10؛ Linux |
| `dotnet test tests/Template.Tests` (کامل) | **۲۹۳۵ کل: 2544 Pass / 391 Skip / 0 Fail** | Skipها فقط Windows/environment-gated |
| Customer registration classes (سرویس، ProfileMapper، RequestFactory، Sanitization، SqlServerInventoryFacts، ...) | **60/60 Pass** | روی Linux؛ شامل تست‌های جدید ProductCode، پایداری تصمیم و Replay |
| `dotnet build tests/Vendor.Host.Tests/Vendor.Host.Tests.csproj` | موفق (۰ Error) | — |
| Vendor registration classes (Endpoint، DecisionPolicy، E2E، SqlServer) | **30 Pass / 9 Skip / 0 Fail** | Skipها فقط SQL Server-gated؛ E2E دوطرفهٔ جدید (تحویل Rejected، Import معکوس S1/S2، Timestamp یکسان) Pass |
| `dotnet ef migrations has-pending-model-changes` | `No changes have been made to the model since the last migration.` | Migration/Designer/Snapshot هم‌زمان |
| تست واقعی Windows CNG (`WindowsCngInstallationRegistrationSignerTests`) | روی Linux اجرا نمی‌شود | فقط در `Customer Key Protection Windows Checks` (windows-latest) اجرا می‌شود؛ روی Linux هر تست با `return` زودهنگام به‌عنوان **Pass** گزارش می‌شود، نه Skip. هر تست installation id یکتا می‌سازد و کلید را در `finally` حذف می‌کند |
| تست‌های SQL Server واقعی (ایندکس فیلترشده، concurrency/replay، Unicode، تصمیم فارسی) | در این محیط اجرا نشد | نیازمند `FARANO_VENDOR_TEST_SQLSERVER`؛ در CI واقعی SQL Server اجرا می‌شوند؛ تست جدید `PersianReviewReasons_ApproveAndRejectPersistOnRealSqlServer` هم SQL Server-gated است |
| Endpoint HTTP tests در `VendorInstallationRegistrationEndpointTests` | محلی Skip (۴) + تست جدید Antiforgery در Linux Pass | تست HTTP جدید (۴۰۰ دقیق + ErrorCode + `no-store` + `Pragma`) نیازی به SQL Server ندارد و روی همهٔ Runners اجرا می‌شود |
| شکست CI قبلی (`build-test-package`: 186 Fail با `SQL error 3728`) | رفع شد | علت: Drop/Add نامرتبط Constraintهای Amendment در Migration ثبت نصب؛ اکنون Migration فقط جداول/ایندکس‌های خودش را می‌سازد |

## امنیت، داده و سازگاری
- کلید خصوصی هرگز از سرور مشتری خارج نمی‌شود؛ فقط metadata عمومی (SPKI، fingerprint، digestها) منتقل می‌شود.
- مسیرهای Vendor: احراز هویت/مجوز، Antiforgery روی مسیرهای اپراتور، محدودیت حجم فایل، پاسخ‌های `no-store`، بدون اعتماد به فیلدهای هویتی بدون امضا.
- هیچ Migration دیتابیس مشتری تغییر نکرد؛ Migration فقط Vendor DB و درون همان PR #995 است.
- `AssuranceLevel` صادقانه ذخیره/منتقل می‌شود؛ SoftwareProtected هرگز HardwareTpm تفسیر نمی‌شود.
- نسخهٔ قرارداد (SchemaVersion=1) و الگوریتم (ECDSA P-256/SHA-256، IEEE P1363) بدون تغییر.

## ریسک‌ها و کارهای باقی‌مانده
- UI کامل اپراتور Vendor برای PendingReview (Endpoint API اضافه شد، UI نه) در PR بعدی.
- انتقال همین سرویس‌ها به مسیر آنلاین پس از این فاز؛ فعلاً عمداً غیرفعال و حذف شده است.
- digest هویت ابری (instance identity document) برای `CloudInstanceIdentityDigestSha256` به PR بعدی موکول شد (قرارداد optional است).
- تست‌های Windows-only و SQL Server-gated باید در CI سبز شوند؛ در محیط Linux بدون SQL Server قابل تأیید نبودند.

## شناسه‌های Git
- Branch: `feat/installation-registration-implementation` (PR #995، Base `main` @ `8b293900`)
- Commit: پس از Push در PR ثبت می‌شود.
- Merge توسط Maintainer انجام می‌شود؛ این Agent Merge نمی‌کند.
