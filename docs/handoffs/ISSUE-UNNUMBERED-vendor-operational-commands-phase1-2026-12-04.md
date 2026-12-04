# Handoff — فاز ۱: صدور و مدیریت فرمان‌های عملیاتی فروشنده (Vendor Operational Commands)

- **تاریخ:** 2026-12-04
- **شاخه:** `arena/a1a05c8d-accounting` (مبنا: `main@e9e27c894f6a267a18be4f89d19186f6c324db28`)
- **وضعیت:** `Implemented` — آمادهٔ بررسی CI روی GitHub Actions (تست‌های `Vendor.Web` و گاردهای دارایی محلی سبز؛ `.NET SDK` و SQL Server در محیط محلی در دسترس نبودند و در `Vendor CI` اجرا می‌شوند)
- **تصمیم‌های مرجع:** D-107، D-129، D-131، D-134

## ۱. خلاصهٔ دامنهٔ پیاده‌سازی‌شده (فاز ۱)

- **قرارداد و جداسازی کامل:** استفادهٔ مستقیم از قرارداد مصوب `Licensing.Contracts/VendorOperationalCommand.cs` بدون تغییر `Server/**` و بدون دست‌کاری مصرف‌کنندهٔ مشتری (PR #882).
- **Persistence & Migration (افزایشی، سازگار با D-129):**
  - `Vendor/Vendor.Persistence/Domain/VendorOperationalCommand.cs` (`VendorOperationalCommand` و `VendorOperationalCommandHistory`)
  - `Vendor/Vendor.Persistence/VendorDbContext.cs`
  - `Vendor/Vendor.Persistence/Migrations/20261204120000_VendorOperationalCommands.cs` (+ `.Designer.cs` + `VendorDbContextModelSnapshot.cs`)
  - ایندکس‌های یکتا روی `CommandId`، `(InstallationId, Sequence)` و `(InstallationId, Nonce)`، `RowVersion`، Check Constraints و FKهای `Restrict`.
- **مرز امضا و Trust Store مستقل:**
  - `Vendor/Vendor.Host/Signing/OperationalCommandSigningProvider.cs` (`IOperationalCommandSigningProvider`، `UnavailableOperationalCommandSigningProvider` به‌صورت Fail-Closed، `OperationalCommandSigningTrustStore` با `OperationalCommandSigningTrust:Keys`، `VendorOperationalCommandEnvelopeFactory`)
  - پشتیبانی اختیاری `OperationalCommandKey` در `Pkcs11SigningProvider.cs`، `WindowsCngSigningOptions.cs`، `WindowsCngSigningProviders.cs` و `WindowsCngCertificateStoreSigningModule.cs` (سازگاری کامل رو به عقب با تنظیمات و تست‌های موجود)
  - گزارش آمادگی صادقانهٔ `operational_command_signing` در `VendorSystemReadinessEndpoints.cs`
- **قواعد دامنه، سرویس صدور/چرخهٔ عمر و APIها:**
  - `Vendor/Vendor.Host/Authorization/VendorPermissionCatalog.cs` (`vendor.operational-commands.read`, `vendor.operational-commands.issue`)
  - `Vendor/Vendor.Host/Authorization/VendorResourceAuthorization.cs` و `VendorResourceAccessEvaluator.cs` (پشتیبانی `operationalCommand` و `installation`)
  - `Vendor/Vendor.Host/Authorization/VendorOperationalCommandRules.cs`
  - `Vendor/Vendor.Host/Signing/VendorOperationalCommandIssuanceService.cs` (تخصیص یکنواخت `Sequence` تحت `SERIALIZABLE` + `sp_getapplock`، اعتبارسنجی مالکیت Customer/Installation/License/CompanyReference، تشخیص تداخل/تکرار با گزینهٔ صریح `SupersedeOpenCommands`، راستی‌آزمایی امضا پس از صدور و پیش از خروجی، ثبت تراکنشی `IVendorAuditWriter`)
  - `Vendor/Vendor.Host/Authorization/VendorOperationalCommandEndpoints.cs` و ثبت در `Vendor/Vendor.Host/Program.cs`
- **رابط کاربری فارسی RTL مستقل (`Vendor/Vendor.Web`):**
  - `Vendor/Vendor.Web/src/VendorOperationalCommands.tsx` (Lazy-loaded از `App.tsx`)
  - کارت‌های شاخص KPI، جستجو، فیلتر وضعیت/نوع فرمان/بازه تاریخ شمسی (`JalaliDateField`)، جدول با صفحه‌بندی سمت سرور، مودال جزئیات و تاریخچهٔ تغییر وضعیت با هشدارهای انقضا/جایگزینی و صداقت وضعیت، ویزارد ۳مرحله‌ای صدور با پیش‌نمایش و تأیید حساس و محافظت ضددوباره‌ارسال، و دانلود فایل JSON امضاشده برای تحویل آفلاین.
  - بروزرسانی `Vendor/Vendor.Host/wwwroot` از خروجی `vite build`.

## ۲. تست‌ها و نتایج واقعی

- **تست‌های جدید .NET:**
  - `tests/Vendor.Host.Tests/VendorOperationalCommandUnitTests.cs`
  - `tests/Vendor.Host.Tests/VendorOperationalCommandSqlServerIntegrationTests.cs`
- **تست‌های جدید UI (`Vendor.Web`):**
  - `Vendor/Vendor.Web/src/VendorOperationalCommands.test.tsx` (۴ آزمون کامل)
- **اجرای محلی (در این محیط بدون .NET SDK و SQL Server):**
  - `Vendor.Web`: `npm run typecheck` → PASS
  - `Vendor.Web`: `npm test` → **28/28 فایل، 325/325 آزمون PASS**
  - `Vendor.Web`: `npm run build` → PASS (`index-*.js` = **94,475 B gzip** <= 102,400 B؛ `index-*.css` = **16,056 B gzip** <= 20,480 B)
  - `python3 scripts/check_static_assets.py` → PASS
- **اجرا نشده در محلی (منتظر CI):** `dotnet build`/`dotnet test`، `VendorModelSnapshotTests`، `dotnet ef migrations has-pending-model-changes`، تست‌های SQL Server 2022 و Windows CNG (همگی در `Vendor CI` اجرا خواهند شد).

## ۳. گام‌های فاز بعدی (خارج از دامنهٔ فاز ۱)

- **فاز ۲:** پذیرش و راستی‌آزمایی ACK امضاشدهٔ مشتری روی فرمان‌های عملیاتی (`VendorCommandAcknowledgement`) با Trust Store مستقل Customer ACK، گذار واقعی به `Acknowledged`/`Rejected`، و اجرای واقعی اثر `lock`/`unlock` سمت مشتری (Stage 2).
- **عملیاتی (Production):** اجرای Key Ceremony برای کلید اختصاصی `OperationalCommandKey` و ثبت کلید عمومی در `OperationalCommandSigningTrust:Keys` (سمت Vendor) و `Provisioning:TrustedVendorCommandKeys` (سمت Customer).
