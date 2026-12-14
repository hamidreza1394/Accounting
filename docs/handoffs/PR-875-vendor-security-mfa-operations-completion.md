# تحویل وظیفه — PR #875: تکمیل جامع امنیت، احراز هویت چنددستگاهی، عملیات امنیتی، داشبورد زنده و مستندات عملیاتی Vendor

- **Branch / PR:** `arena/5d54e1fb-accounting` / [PR #875](https://github.com/hamidreza1394/Accounting/pull/875)
- **پایهٔ انشعاب:** `main@ccb9382f6857407f2cfae35ec15ffbf6c3848446`
- **تاریخ:** 2026-12-02
- **ایزولاسیون دامنه:** صرفاً زیرسامانهٔ مستقل Vendor (`Vendor/**`، `tests/Vendor.Host.Tests/**` و مستندات Vendor)؛ **صفر تغییر** در `Server/**`، دیتابیس برنامهٔ مشتری، `CompanyModuleActivation`، ماژول بازرگانی یا PR #870؛ حفظ قفل کدی `CustomerConsumerReady = false` در بستهٔ راه‌اندازی نسخهٔ ۵ (`#392`) و سیاست ۳۰ دقیقه عدم فعالیت نشست (`D-126`).

---

## ۱. معیارهای پذیرش تکمیل‌شده در کد و رابط کاربری فارسی/RTL

- [x] **بخش ۱ — Multi-Authenticator (چند گوشی مستقل)، مدیریت Passkey و پوشش پیش‌فرض راز (`PR-1`):**
  - جدول و مهاجرت افزایشی و برگشت‌پذیر `20261202160000_VendorTotpAuthenticators` با رمزنگاری کلید توسط Data Protection (`Faranou.Vendor.TotpSecret.v1`).
  - مهاجرت خودکار، غیرمخرب و بدون قفل‌شدن کلید میراثی `AuthenticatorKey` همراه با ثبت `VendorMultiTotpTokenProvider` تا کشف عامل دوم برای حساب‌های بدون ایمیل تأییدشده (از جمله مدیران راه‌اندازی‌شده با CLI) بدون وقفه ادامه یابد.
  - جلوگیری از Replay کد ۶ رقمی در همان بازهٔ ۳۰ ثانیه‌ای (`LastVerifiedTimeStep`) و قفل تراکنشی `sp_getapplock` برای منع حذف آخرین عامل معتبر بین TOTP و Passkey.
  - پوشش پیش‌فرض کلید متنی در `TotpQrCode` با نمایش موقت حداکثر ۱۵ ثانیه و پاک‌سازی فوری هنگام تغییر مسیر یا خروج، و صفحهٔ کامل «امنیت حساب و دستگاه‌های احراز هویت» (`VendorSecurityCenter.tsx`).
- [x] **بخش ۲ — قفل پیش‌روندهٔ حساب، پایش نرخ Anti-DoS و پنل بازگشایی مجاز (`PR-2`):**
  - جدول `VendorAccountLockoutEvents` در مهاجرت برگشت‌پذیر `20261202180000_VendorSecurityOperationsTables`.
  - پلکان قفل پیش‌رونده (`۱۵ دقیقه -> ۳۰ دقیقه -> ۲ ساعت -> ۱۲ ساعت`) بدون صفرشدن شمارندهٔ شکست پس از بررسی صرف گذرواژه (حفظ شمارنده تا موفقیت واقعی عامل دوم MFA).
  - صفحه و API مدیریتی `/api/admin/security/lockouts` با مجوز `vendor.administrators.manage` و ثبت اجباری دلیل بازگشایی در `VendorAuditEvents`.
- [x] **بخش ۳ — بازیابی ایمیلی ۱۰ دقیقه‌ای نمک‌زده و بازیابی اضطراری مستقل مالک (`PR-3`):**
  - کد یک‌بارمصرف ۶ رقمی ایمیلی با اعتبار ۱۰ دقیقه، هش نمک‌دار SHA-256، سقف تلاش، فاصلهٔ ارسال مجدد، پاسخ ضد Enumeration و حفظ کامل الزام MFA.
  - کیت بازیابی اضطراری یک‌بارمصرف مالک در پنل (`/api/admin/security/owner-recovery/{status,issue,revoke}`) + فرمان تعاملی کنسول محلی سرور (`Vendor.Host issue-owner-recovery`) با رد آرگومان خط فرمان و ورودی/خروجی Redirect‌شده، و محافظت در برابر ابطال ناخواستهٔ کلید ۱۰۰ بیتی مالک توسط حدس‌های غیرمجاز بیرونی.
- [x] **بخش ۴ — داشبورد گزارش‌های امنیتی، سلامت زنجیرهٔ هش و خروجی امن CSV (`PR-4`):**
  - استفادهٔ انحصاری از جدول رسمی `VendorAuditEvents`، فیلتر سمت سرور هماهنگ با پیشوندهای `vendor.*` (`/api/admin/audit/events`)، راستی‌آزمایی زنجیرهٔ هش (`/api/admin/audit/integrity`) و خروجی CSV ضد Formula Injection (`/api/admin/audit/export`).
- [x] **بخش ۵ — پیکربندی رمزنگاری‌شدهٔ SMTP و لاگ تحویل بدون راز (`PR-5`):**
  - جدول `VendorSmtpConfigurations` با رمزنگاری Data Protection (`Faranou.Vendor.SmtpSecret.v1`)، حفظ خودکار رمز پیکربندی پایه در اولین ذخیره، ارتقای واقعی `STARTTLS` + بررسی گواهی TLS در تست اتصال، پشتیبانی کامل ارسال روی پورت ۴۶۵ (`ImplicitTls` / SMTPS) و لاگ تحویل بدون راز (`VendorEmailDeliveryLogs`).
- [x] **بخش ۶ — مدیریت نشست‌های فعال سمت سرور (`PR-6`):**
  - جدول `VendorAdminSessions` هم‌گام با سیاست ۳۰ دقیقه عدم فعالیت (`D-126`) و هدر کاوشگر `X-Faranou-Session-Probe`، حفظ ادعاهای `amr` و `sid` در تمام بازصدورهای کوکی (`RefreshSignInPreservingClaimsAsync`)، و ابطال تکی یا دسته‌جمعی سایر نشست‌ها.
- [x] **بخش ۷ تا ۱۰ — داشبورد زنده با دادهٔ واقعی، تشخیص آمادگی زیرساخت و راهنمای استقرار (`PR-7` تا `PR-10`):**
  - اتصال نمای کلی داشبورد به `/api/vendor/metrics/overview` (`#867`) در `VendorLiveMetricsPanel.tsx` با نمودارهای برداری سبک SVG فارسی/RTL و تفکیک سیاست پشتیبانی استقرارهای اختصاصی از مجوزهای ابری.
  - تشخیص صادقانه و Fail-Closed زیرساخت در `/api/admin/system-readiness` (تحت مجوز `vendor.audit.read`) و تدوین راهنمای جامع سرویس ویندوز و بازیابی بحران در `docs/VENDOR_DEPLOYMENT_AND_OPERATIONS_RUNBOOK.md` (`#768`).

---

## ۲. یافته‌های بازبینی مستقل (Greptile Security / Code Review) که در همین PR برطرف شدند

تمامی ۹ یافتهٔ بازبینی خودکار روی PR #875 با کد واقعی و تست رگرسیون برطرف شدند:
1. ثبت `VendorMultiTotpTokenProvider` برای حفظ کشف عامل دوم پس از حذف `AuthenticatorKey` میراثی در حساب‌های `EmailConfirmed = false` (+ تست رگرسیون ورود مجدد در `VendorMultiAuthenticatorTests`).
2. افزودن `VendorSessionPolicy.RefreshSignInPreservingClaimsAsync` تا هنگام افزودن/حذف TOTP ادعای نشست `sid` و `amr` حفظ شود و نشست از دید ابطال سرور خارج نگردد.
3. حذف صفرشدن زودهنگام `AccessFailedCount` در مرحلهٔ رمز عبور و انتقال آن صرفاً به پس از موفقیت عامل دوم (TOTP، Passkey یا کد بازیابی).
4. جلوگیری از سوزاندن کلیدهای اضطراری ۱۰۰ بیتی مالک توسط حدس‌های نامعتبر ناشناس در `/api/auth/recovery/owner-emergency/complete` (+ تست رگرسیون در `VendorSecurityOperationsSuiteTests`).
5. پیاده‌سازی ارسال واقعی روی `ImplicitTls` (پورت ۴۶۵ / SMTPS) با `SslStream`.
6. اجرای واقعی دستور `STARTTLS` و دست‌دادن TLS در تست اتصال SMTP پیش از اعلام موفقیت.
7. حفظ رمز عبور پیکربندی fallback هنگام ایجاد اولین رکورد دیتابیسی در `PUT /api/admin/smtp`.
8. تطبیق دقیق دسته‌بندی‌ها و فیلترهای ممیزی با پیشوندهای رسمی `vendor.license.*`، `vendor.approval.*` و `vendor.customer.*` (+ تست واحد).
9. ثبت امن دسته‌بندی خطاها با `ILogger<T>` (بدون افشای هیچ راز یا گذرواژه‌ای) در بلوک‌های `catch` مطابق `AGENTS.md`.

---

## ۳. نتایج راستی‌آزمایی و محدودیت محیط Sandbox

| آزمون / بررسی | نتیجه | توضیح |
|---|---|---|
| `npm run typecheck` (`Vendor.Web`) | موفق (۰ خطا) | با `exactOptionalPropertyTypes: true` |
| `npm test` (`vitest run`) | **۲۷/۲۷ فایل، ۳۲۱/۳۲۱ تست سبز** | پوشش کامل رندر RTL فارسی، تعامل فرم‌ها، خطاها، بازیابی، عملیات امنیتی و داشبورد زنده |
| `node --test tests/vendor-ui/*.mjs` | **۶۶/۶۶ تست سبز** | بدون هیچ رگرسیون چیدمان یا وضعیت |
| بیلد تولیدی و بودجهٔ Gzip (`Vendor.Host/wwwroot`) | موفق | `index-N2W3ZDHA.js = 94,102 B <= 102,400 B` و `index-CpHeEbNz.css = 15,734 B <= 20,480 B` |
| تصاویر مرورگر واقعی در Sandbox محلی | اجرا نشد در Sandbox | باینری مرورگر Chromium/Firefox در این Sandbox نصب نیست؛ صحت DOM، RTL و تعاملات از طریق ۳۲۱ تست Vitest + ۶۶ تست `vendor-ui` تأیید شده است |
| GitHub Actions (`Vendor CI`، `.NET CI`، `Semgrep`، `CodeQL`) | اجرا روی PR #875 | کامپایل `.NET 10.0.402`، تست‌های SoftHSM2 PKCS#11، SQL Server 2022، Windows CNG، اسکن اسرار Gitleaks، Semgrep و CodeQL |
