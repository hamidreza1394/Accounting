# تحویل وظیفه — ISSUE-768-vendor-phase1-local-stabilization

- **Issue:** [#768 — vendor: prepare repeatable local and remote deployment readiness](https://github.com/hamidreza1394/Accounting/issues/768)
- **Agent/مسئول:** Arena Agent (Lead)
- **تاریخ:** 2026-12-05
- **وضعیت:** Implemented / CI-Verified (Vendor CI و .NET CI سبز روی `4adea9f`)؛ اجرای واقعی Visual Studio 2026 روی Windows همچنان Pending Operational Verification

## هدف و معیارهای پذیرش

- [x] بررسی واقعی وضعیت Vendor (ساختار، DI، Migration، Health، Windows Service، Publish، تنظیمات محیطی) و ثبت Gap Analysis
- [x] فعال‌سازی User Secrets برای `Vendor.Host` (افزودن `UserSecretsId`)
- [x] تشخیص fail-fast اقدام‌پذیر برای Development بدون اتصال دیتابیس (تفکیک Windows/غیر-Windows)
- [x] راهنمای اجرای محلی از صفر (پیش‌نیازها، Restore/Build/Run/Debug، User Secrets، تأیید Health)
- [x] تأیید CI روی HEAD نهایی (Vendor CI و .NET CI کامل سبز؛ تنها Build/Test محلی به‌دلیل نبود SDK در Sandbox اجرا نشد)
- [ ] اجرای واقعی Visual Studio روی دستگاه مالک (Pending Operational Verification)

## خلاصه تغییرات

- افزودن `<UserSecretsId>` به `Vendor/Vendor.Host/Vendor.Host.csproj` تا `dotnet user-secrets` برای Vendor کار کند (برابری با `Server`).
- افزودن تشخیص Development در `Vendor/Vendor.Host/Program.cs` پیش از `AddVendorPersistence`: در نبود اتصال، پیام اقدام‌پذیر چاپ می‌شود (فرم Setup فقط Windows است؛ در غیر-Windows باید Environment/User Secrets بدهید؛ روی Windows بدون `DevelopmentSetup:Enabled` باید Environment/User Secrets بدهید یا با پروفایل Visual Studio اجرا کنید). هیچ Connection String یا Password در پیام نیست؛ پیام‌ها ASCII هستند (قرارداد تست موجود).
- افزودن سه تست در `VendorLocalStartupConfigurationTests`: تشخیص اقدام‌پذیر و غیرحساس، وجود `UserSecretsId`، و Binding پروفایل Visual Studio روی `https://localhost:5001` با `ASPNETCORE_ENVIRONMENT=Development`.
- به‌روزرسانی `docs/VENDOR_DEVELOPMENT_SETUP_RUNBOOK.md`: بخش ۰ (پیش‌نیازها، اجرای از صفر، اجرای خط فرمان، User Secrets) و بخش ۱.۱.
- تصمیم معماری جدیدی گرفته نشد؛ هیچ Migration، جدول، کلاس یا سرویس تکراری ساخته نشد؛ هیچ Gate یا fail-closed تضعیف نشد؛ هیچ تغییری در `Customer/**`، `Server/**` یا قراردادهای Customer Provisioning ایجاد نشد.

## فایل‌های مهم تغییرکرده

- `Vendor/Vendor.Host/Vendor.Host.csproj` — افزودن `UserSecretsId` برای User Secrets محلی.
- `Vendor/Vendor.Host/Program.cs` — تشخیص fail-fast اقدام‌پذیر برای Development بدون اتصال (فقط Development؛ بدون اثر بر Staging/Production).
- `tests/Vendor.Host.Tests/VendorLocalStartupConfigurationTests.cs` — سه تست جدید (تشخیص، UserSecretsId، Binding HTTPS پروفایل).
- `docs/VENDOR_DEVELOPMENT_SETUP_RUNBOOK.md` — راهنمای اجرای از صفر و User Secrets.
- `docs/handoffs/ISSUE-768-vendor-phase1-local-stabilization.md` — این گزارش.
- `docs/WORK_LOG.md` — ثبت مرحله.
- `docs/INDEX.md` — افزودن سطر handoff.

## تصمیم‌های فنی

- تصمیم معماری جدیدی گرفته نشد. `UserSecretsId` فقط در Development خوانده می‌شود و جایگزین Secret Store در Staging/Production نیست؛ Environment همچنان بر User Secrets اولویت دارد.
- تشخیص جدید فقط در Development و فقط وقتی اتصال خالی است اجرا می‌شود؛ در Staging/Production رفتار دقیقاً مثل قبل است (خطای موجود `AddVendorPersistence`).
- پیام‌های کنسول ASCII ماندند تا تست `VendorConsolePromptsAndMessagesContainAsciiOnly` سبز بماند.
- گاردهای Staging (`AllowedHosts`، `DataProtection:KeysDirectory`، `Passkey:ServerDomain` فقط `IsProduction()` را چک می‌کنند) عمداً در این PR تغییر نکردند؛ مربوط به فاز ۳ است و در Gap Analysis ثبت شده است.
- گارد انتشار Vendor (Allow-list مستقل) عمداً در این PR ساخته نشد؛ مربوط به فاز ۴ است. گارد Customer (G2/D-041) به‌عنوان گارد Vendor معرفی نشد.

## بررسی و آزمون

| فرمان/آزمون | نتیجه واقعی | توضیح/کد خروج |
|---|---|---|
| `git diff --check` | موفق | بدون خطای whitespace |
| `dotnet restore/build/test` محلی | اجرا نشده | SDK در Sandbox نصب نیست و دانلود آن به‌دلیل محدودیت شبکه (`TLS/SSL connection has been closed`) ناموفق بود؛ نتیجه معتبر فقط از CI همان PR |
| `dotnet test` با فیلتر `VendorLocalStartupConfigurationTests` | اجرا نشده | همان محدودیت SDK؛ تست‌ها برای CI آماده‌اند |
| بررسی دستی `Program.cs` (ASCII بودن پیام‌ها) | موفق | هر سه پیام جدید ASCII هستند و هیچ `Password=` ندارند |
| بررسی دستی `Vendor.Host.csproj` (XML) | موفق | `UserSecretsId` داخل `PropertyGroup` موجود است |

## امنیت، داده و سازگاری

- هیچ Secret، Connection String، Private Key یا Password در Git، Log یا Artifact قرار نگرفت؛ `UserSecretsId` فقط یک شناسه است و مقدار User Secrets خارج از مخزن ذخیره می‌شود.
- هیچ Migration، Schema، جدول یا قرارداد API تغییر نکرد؛ `has-pending-model-changes` تحت تأثیر نیست.
- هیچ Gate (v5، Runtime، Signing) تغییر نکرد؛ Signer پیش‌فرض همچنان Unavailable/fail-closed است.
- هیچ تغییر در `Customer/**`، `Server/**` یا Provisioning ایجاد نشد.
- تشخیص جدید هیچ اطلاعات حساسی چاپ نمی‌کند و فقط در Development فعال است.

## ریسک‌ها و کارهای باقی‌مانده

- CI روی HEAD نهایی باید سبز شود (Vendor CI + .NET CI)؛ تا آن زمان وضعیت `Implemented / Not Verified` است.
- اجرای واقعی Visual Studio 2026 روی دستگاه مالک (Windows + SQL Server + Credential Manager) هنوز انجام نشده — Pending Operational Verification.
- فاز ۲ (Windows Service lifecycle): بررسی Worker/Host lifecycle، Shutdown graceful، Recovery، Service Identity و Least Privilege در کد؛ نصب واقعی روی Windows Server همچنان Pending Operational Verification.
- فاز ۳ (Staging): گاردهای `IsProduction()` باید به `IsProduction() || IsStaging()` گسترش یابند؛ `UseHttpsRedirection` و Binding صریح HTTPS برای Staging/Production؛ Fail-Closed در نبود تنظیمات امنیتی.
- فاز ۴ (بسته انتشار Vendor): Manifest/Allow-list مستقل برای خروجی واقعی Publish Vendor (جدا از G2 مشتری) + تست اجرای Artifact در محیط پاک.
- فاز ۵ (Runbook عملیاتی): نصب روی Windows Server، Grantهای SQL، Certificate/HTTPS، Firewall، Backup/Restore، ارتقا/Rollback — همه نیازمند دسترسی محیط واقعی.

## شناسه‌های Git

- Branch: `arena/a84cbecc-accounting`
- Commit: `4adea9f` (اصلاح دو مورد CodeRabbit) و `a1c1519` (پیاده‌سازی اصلی)؛ commit به‌روزرسانی همین گزارش پس از آن‌ها ثبت شد.
- Pull Request: [#890](https://github.com/hamidreza1394/Accounting/pull/890) — Mergeable/CLEAN؛ بدون Merge تا تأیید مالک.
