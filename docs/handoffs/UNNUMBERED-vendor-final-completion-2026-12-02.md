# Handoff — تکمیل نهایی Vendor: ممیزی فاز صفر و سخت‌سازی امنیتی (۲۰۲۶-۱۲-۰۲)

> **شاخه:** `arena/a549a8ae-accounting` — مبنا: `main@d75c0283449363a00161957118a047b4af817ee4`
> **دامنهٔ تغییر:** `Vendor/**`، `tests/Vendor.Host.Tests/**`، `docs/**`. هیچ فایلی از `Server/**`، `ClientApp/**`، ماژول‌های Accounting/Trade/Inventory/Sales تغییر نکرده است.
> **وضعیت اجرا:** Build/Test محلی .NET و SQL Server در محیط این مأموریت در دسترس نبود (`dotnet` نصب نیست و نصب SDK از شبکهٔ مجاز این محیط ممکن نشد). نتیجهٔ معتبر فقط از GitHub Actions همان PR قابل استناد است و در انتهای همین سند با شناسهٔ اجرای واقعی ثبت می‌شود.

---

## ۱. ممیزی فاز صفر

- اسناد الزامی خوانده شد: `AGENTS.md`، `CLAUDE.md`، `docs/INDEX.md`، `docs/PROJECT_STATUS.md`، `docs/DECISIONS.md` (بخش Vendor/Licensing)، `docs/ROADMAP.md`، `docs/SECURITY.md`، `docs/TESTING.md`، `docs/DATABASE.md`، `VENDOR_COMPLETION_MASTER_PLAN.md`، `VENDOR_DEPLOYMENT_AND_OPERATIONS_RUNBOOK.md`، `VENDOR_OPERATIONAL_READINESS_CHECKLIST.md` و Handoff PR #875.
- ماتریس وضعیت قابلیت‌ها (۷ ستون درخواستی) در `docs/VENDOR_CAPABILITY_STATUS_MATRIX.md` ثبت شد.
- Issueهای باز بررسی‌شده و وضعیت واقعی: `#107`، `#214`، `#228`، `#235`، `#236`، `#364`، `#384`، `#389`، `#392`، `#394`، `#396`، `#401`، `#768`. هیچ‌کدام در این PR بسته نمی‌شوند، چون پیش‌نیازهای بیرونی (Customer consumer، HSM، مراسم کلید، مخزن مستقل Audit) فراهم نشده است.
- قفل‌های امنیتی عمدی که **باز نشدند:** `VendorProvisioningCompanyReferenceGate.CustomerConsumerReady = false` (#228/#392) و الزام HSM واقعی برای امضای اسنپ‌شات ابطال آفلاین طبق D-055، مستقل از D-107.

## ۲. نقص‌های واقعی یافته‌شده در `main` و اقدام انجام‌شده

۱۳ یافتهٔ بازبینی `coderabbitai` روی PR #875 (که با resolve شدن Threadها در `main` باقی مانده بودند) تک‌به‌تک با کد فعلی تطبیق داده شد. ۱۱ یافته واقعی بود و رفع شد؛ ۲ مورد با دلیل ثبت‌شده تعویق افتاد.

| # | یافته | وضعیت |
|---|---|---|
| ۱ | Drop دیتابیس مشترک `FaranouVendorMultiAuthTests` در هر اجرا | **رفع شد** — نام یکتا بر پایهٔ `Guid`، ساخت بدون Drop، پاک‌سازی فقط دیتابیس همان اجرا |
| ۲ | همان مشکل در `FaranouVendorOpsTests` | **رفع شد** — همان الگو + پارامتر نام دیتابیس در هر دو Helper |
| ۳ | ادامهٔ ورود با وجود شکست `ResetAccessFailedCountAsync` | **رفع شد** — TOTP و Passkey؛ پاسخ عمومی `401` |
| ۴ | مصرف کد TOTP معتبر هنگام شکست صدور نشست | **تعویق با دلیل** — D-130؛ هیچ کوکی صادر نمی‌شود و محافظت Replay حفظ می‌شود |
| ۵ | ماندن ردیف نشست بدون رویداد ممیزی | **رفع شد** — `IssueAuditedSessionAsync` تراکنشی برای TOTP و Passkey |
| ۶ | ثبت Passkey جدا از رویداد ممیزی | **رفع شد** — تراکنش واحد، rollback در شکست |
| ۷ | پاک‌نشدن کوکی مرورگر هنگام شکست ابطال نشست | **رفع شد** — try/catch با لاگ Warning و خروج همیشه انجام می‌شود |
| ۸ | پذیرش OTP منقضی‌شده در انتظار قفل بازیابی | **رفع شد** — بازخوانی ساعت پس از گرفتن قفل |
| ۹ | کوکی Bootstrap بدون ردیف نشست (غیرقابل ابطال) | **رفع شد** — صدور `VendorAdminSession` + Claim `sid` |
| ۱۰ | بازنویسی تنظیمات SMTP توسط فرم قدیمی (RowVersion تهی) | **رفع شد** — `RowVersion` تهی فقط «ایجاد»، در غیر این صورت `409 concurrency_conflict` |
| ۱۱ | انتقال گذرواژهٔ Fallback SMTP به میزبان/حساب دیگر | **رفع شد** — فقط با میزبان و نام کاربری یکسان (`VendorSmtpFallbackCredentialScopeTests`) |
| ۱۲ | `IsConfigured` همگام روی SQL | **تعویق با دلیل** — D-130؛ ۱۲ نقطهٔ فراخوانی همگام، ریسک دسترس‌پذیری نه افشا |
| ۱۳ | خواندن پرچم 2FA خارج از قفل MFA | **رفع شد** — بازخوانی مقدار دیتابیس زیر قفل و فعال‌سازی فقط در صورت `false` |

فایل‌های تغییر‌یافتهٔ کد:

- `Vendor/Vendor.Host/Authentication/VendorAuthenticationEndpoints.cs`
- `Vendor/Vendor.Host/Authentication/VendorEmergencyRecoveryEndpoints.cs`
- `Vendor/Vendor.Host/Authentication/VendorSmtpEndpoints.cs`
- `Vendor/Vendor.Host/Authentication/VendorTotpAuthenticatorService.cs`
- `Vendor/Vendor.Host/Bootstrap/VendorBootstrapEndpoints.cs`
- `tests/Vendor.Host.Tests/VendorMultiAuthenticatorTests.cs`
- `tests/Vendor.Host.Tests/VendorSecurityOperationsSuiteTests.cs`
- `tests/Vendor.Host.Tests/VendorSmtpFallbackCredentialScopeTests.cs` (جدید)

## ۳. استقرار Windows Server (`#768`)

- `Vendor/deploy/windows/Deploy-VendorHost.ps1`: اسکریپت تکرارپذیر `-WhatIfPlan` / `-Install` / `-Verify` (پوشهٔ کلید، ACL انحصاری، ثبت/به‌روزرسانی سرویس با restart policy، پیش‌نیازهای محیطی، بررسی `/health` و ACL ارثی).
- بخش ۲.۰ به `docs/VENDOR_DEPLOYMENT_AND_OPERATIONS_RUNBOOK.md` افزوده شد.
- **اجرا نشده:** هیچ اجرای واقعی روی Windows Server؛ وضعیت `Operational Pending` / `Not Verified on target host`.

## ۴. شواهد و آنچه اجرا نشد

**اجرا نشد (به‌صراحت):** Build/Test .NET، SQL Server، Windows، Playwright/Chromium، و هیچ اسکریپت استقرار. در نتیجه هیچ ادعای «سبز» یا درصد تکمیل در این سند نیست.

**قابل اجرا در این محیط و انجام‌شده:** بازبینی ایستای کد و تطبیق هر یافته با سورس؛ به‌روزرسانی مستندات؛ افزودن تست واحد جدید.

**مرجع تأیید:** نتیجهٔ واقعی Workflowهای `Vendor CI` و `.NET CI` روی Head همین PR باید پیش از Merge بررسی شود؛ تا آن زمان وضعیت این تغییرات `Implemented / Not Verified` است.

## ۵. کار باقی‌مانده (خارج از دامنهٔ این PR)

1. مصرف‌کنندهٔ Provisioning سمت مشتری و آزمون دو میزبان (#235، #228، #392) — نیازمند تغییر در `Server/**` و تصمیم مالک.
2. مراسم کلید واقعی Production (#236/D-107) و تأمین HSM برای ابطال آفلاین (#214/D-055).
3. مخزن مستقل Audit Checkpoint، retention و archive طبق D-070 (#107).
4. اجرای واقعی نصب/بازیابی ویندوز و ثبت صورت‌جلسهٔ `#768`.
5. تبدیل `IVendorEmailSender.IsConfigured` به API ناهمگام (D-130، تعویق‌یافته).
6. صف پیام نسخه‌دار برای همگام‌سازی آنلاین/آفلاین (#394) — امروز فقط Amendment/ACK و اسنپ‌شات ابطال پیاده شده است.
