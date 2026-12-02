# نقشه نهایی تکمیل و آماده‌سازی عملیاتی پنل مرکزی فرانو (Vendor Control Plane)

**وضعیت سند:** نسخه بازبینی‌شده و تطبیق‌یافته با مبنای واقعی مخزن (`main @ ccb9382f6857407f2cfae35ec15ffbf6c3848446`)  
**مخزن هدف:** `hamidreza1394/Accounting` — صرفاً مرز مستقل `Vendor/**`، `Licensing.Contracts/**`، `tests/Vendor.Host.Tests/**`، `tests/vendor-ui/**` و مستندات Vendor  
**مرجع معماری:** `AGENTS.md`، `docs/DECISIONS.md` (`D-098` تا `D-129`)، `docs/SECURITY.md`، `docs/ROADMAP.md`

---

## ۱. خلاصه تطبیق Stage 0 با وضعیت واقعی `main`، شاخه‌ها و Issueها

### ۱.۱ PRهای ادغام‌شده روی `main` تا `ccb9382f6857407f2cfae35ec15ffbf6c3848446`

| PR | حوزه | وضعیت در `main` | شواهد در مخزن |
|---|---|---|---|
| `#850`–`#854`, `#858` | ویزارد پیوسته راه‌اندازی مشتری جدید (`CustomerSetupWizard`) و همگام‌سازی گام‌های ۵ تا ۸ | `Verified` | `VendorCustomerSetupEndpoints.cs`, `CustomerSetupWizard.tsx`, `CustomerSetupWizard.test.tsx`, `20261201064250_VendorCustomerSetupWizard` |
| `#859` | تقویم و انتخابگر تاریخ جلالی فارسی در `Vendor.Web` | `Verified` | `JalaliDateField.tsx`, `jalaliDayPicker.tsx`, `JalaliDateField.test.tsx` |
| `#860` | سیاست انقضای ۳۰ دقیقه‌ای عدم فعالیت نشست با تمدید لغزشی (`D-126`) | `Verified` | `VendorSessionPolicy.cs`, `sessionMonitor.ts`, `sessionMonitor.test.ts` |
| `#861` | پرونده مشتری و حریم خصوصی لاگ یکتایی (`D-127`) | `Verified` | `CustomerProfile.tsx`, `VendorLoggingPrivacy.cs`, `VendorUniqueConflictLog.cs` |
| `#862` | اسکریپت کمکی نصب `.NET 10 SDK` برای محیط توسعه ابری | `Implemented` | `scripts/dev/install-dotnet.sh` |
| `#865` | نسخه اولیه همین سند (`VENDOR_COMPLETION_MASTER_PLAN.md`) | `Implemented` | `docs/VENDOR_COMPLETION_MASTER_PLAN.md` |
| `#867` | API شاخص‌های تجمیعی داشبورد (`/api/vendor/metrics/overview`) | `Verified` | `VendorMetricsEndpoints.cs`, `VendorMetricsEndpointsTests.cs` |
| `#868` | تنظیم پیش‌فرض تست‌های یکپارچه (`SchemaUpdate:Mode=Off`) | `Verified` | `tests/Vendor.Host.Tests/VendorTestHostDefaults.cs` |
| `#870` | گارد وضعیت اسکیمای دیتابیس Vendor و اعمال کنترل‌شده Migrationهای افزایشی (`D-129`) | `Verified` | `VendorSchemaService.cs`, `VendorMigrationTarget.cs`, `SchemaUpdateNotice.tsx`, `SchemaUpdateNotice.test.tsx` |
| `#872`–`#874` | تغییرات دامنه Core/Trade مشتری (خارج از مرز Vendor) | `Verified` (عدم تداخل) | هیچ فایل مشترکی با `Vendor/**` یا `VendorDbContext` ندارند و در این مأموریت دستکاری نمی‌شوند |

### ۱.۲ شاخه‌های باز / ناتمام بررسی‌شده

| شاخه | کامیت سرشاخه | وضعیت واقعی | تصمیم مهندسی |
|---|---|---|---|
| `origin/feat/vendor-pr1-multi-authenticator` | `26a5bbd8` | `Incomplete` (غیرقابل کامپایل) | فقط ۳ فایل (`VendorTotpAuthenticator.cs`, `20261202160000_VendorTotpAuthenticators.cs`, `VendorTotpAuthenticatorEndpoints.cs`) ثبت شده؛ کلاس سرویس `VendorTotpAuthenticatorService`، نگاشت `VendorDbContext`، فایل‌های `Designer`/`ModelSnapshot`، اتصال به `/api/auth/totp/verify`، مدیریت Passkey، UI و تست‌ها وجود ندارند. بخش سالم اسکیما و قرارداد API حفظ و تکمیل می‌شود. |
| `origin/feat/vendor-multi-authenticator-security-ui` | `858c0486` | `Incomplete` | هم‌محتوا با پیش‌نویس ناتمام بالا (`15270907` + کامیت خالی) و فاقد سرویس، UI و تست است. |

### ۱.۳ تطبیق Issueهای باز و بسته مرتبط با Vendor

| Issue | عنوان / موضوع | وضعیت GitHub | وضعیت فنی واقعی در کد و عملیات |
|---|---|---|---|
| `#107` | ممیزی زنجیره‌ای و Checkpoint مستقل خارجی | `OPEN` | کد زنجیره هش (`VendorAuditWriter` + `VendorAuditChainVerifier`) و گارد Production (`VendorAuditCheckpointStartupGuard`) پیاده‌سازی شده؛ داشبورد گزارش/خروجی ممیزی در این مأموریت تکمیل می‌شود؛ اتصال به مخزن خارجی تغییرناپذیر در محیط واقعی `OperationalPending` است. |
| `#214` | لیست ابطال آفلاین امضاشده (Offline Revocation) | `OPEN` | مدل، صدور و امضا (`VendorOfflineRevocationEndpoints`, `VendorOfflineRevocationIssuanceService`) پیاده‌سازی شده؛ مراسم کلید و توزیع عملیاتی Production در وضعیت `OperationalPending` است. |
| `#228` | همگام‌سازی بسته Provisioning شرکت‌محور با مصرف‌کننده مشتری | `OPEN` | گیت سمت Vendor (`VendorProvisioningCompanyReferenceGate`, `CustomerConsumerReady = false`) به صورت قفل در کد حفظ می‌شود (`Blocked` تا تکمیل مصرف‌کننده سمت Customer در مأموریتی جداگانه). |
| `#235` | تکمیل چرخه تجاری، فروش، پرداخت و لایسنس Vendor | `OPEN` | هسته APIها و ویزارد مشتری (`#850`–`#858`) پیاده‌سازی شده؛ اتصال داشبورد به داده واقعی و تکمیل تجربه عملیاتی در این مأموریت انجام می‌شود. |
| `#236` | امضای سخت‌افزاری / Windows CNG و مراسم کلید Production | `OPEN` | پشتیبانی `Pkcs11SigningProvider` و `WindowsCngSigningProviders` با رفتار fail-closed پیاده‌سازی شده؛ اجرای واقعی Key Ceremony، ACL و تست بازیابی روی میزبان عملیاتی `OperationalPending` است. |
| `#392` | گیت نسخه ۵ Provisioning (`CustomerConsumerReady`) | `OPEN` | طبق فرمان معماری، قفل کد `CustomerConsumerReady = false` حفظ می‌شود (`Blocked` به دلیل مرز Customer). |
| `#393` | تحویل و دریافت ACK امضاشده Amendment لایسنس | `CLOSED` | `Verified` در `main` (`VendorLicenseAmendmentDeliveryService`, `20261128161909_VendorLicenseAmendmentDeliveryAcknowledgement`). |
| `#394` | آمادگی چرخه حیات مشتری (Lifecycle Readiness) | `OPEN` | `/api/vendor/customers/{id}/readiness` و صفحه `VendorLifecycleReadiness` موجود است و با تشخیص جامع آمادگی سامانه تکمیل می‌شود. |
| `#768` | استقرار سرویس ویندوزی، تنظیمات محیطی، پشتیبان‌گیری و بازیابی بحران Vendor | `OPEN` | نیازمند مستندسازی دقیق استقرار، متغیرهای محیطی، کلیدهای Data Protection، پشتیبان‌گیری و Runbookهای عملیاتی؛ اجرای روی سرور واقعی `OperationalPending` است. |

---

## ۲. اصول تغییرناپذیر معماری و امنیتی در اجرای این برنامه

1. **ایزولاسیون کامل Vendor (`D-098`)**: هیچ تغییری در `Server/**`، دیتابیس برنامه مشتری، `CompanyModuleActivation`، منوها و مجوزهای Core یا ماژول بازرگانی مجاز نیست.
2. **حفظ قفل کد Provisioning v5 (`#228` / `#392`)**: مقدار `CustomerConsumerReady = false` در `VendorProvisioningCompanyReferenceGate` دست‌نخورده باقی می‌ماند و هیچ تنظیم پیکربندی به‌تنهایی اجازه دورزدن آن را ندارد.
3. **حفظ سیاست نشست ۳۰ دقیقه‌ای (`D-126`)**: انقضای عدم فعالیت ۳۰ دقیقه‌ای با تمدید لغزشی و هدر کاوشگر بدون تمدید (`X-Faranou-Session-Probe`) حفظ می‌شود و مدیریت نشست‌های فعال سمت سرور به شکل سازگار با آن اضافه می‌گردد.
4. **سازگاری با گارد اسکیمای دیتابیس (`D-129`)**: تمام Migrationهای جدید صرفاً افزایشی (`CreateTable` / `CreateIndex`)، برگشت‌پذیر (`Down`) و بدون تغییر مخرب یا SQL خام هستند تا `VendorMigrationInspector` آن‌ها را ایمن (`UpdateRequired`) طبقه‌بندی کند.
5. **یکتایی زنجیره ممیزی (`VendorAuditEvents`)**: هیچ جدول ممیزی موازی برای رویدادهای زنجیره‌ای ساخته نمی‌شود؛ تمام رویدادهای امنیتی، احراز هویت، قفل حساب، نشست، بازیابی و SMTP در همان `IVendorAuditWriter` ثبت می‌شوند و جداول عملیاتی (مانند سوابق قفل یا نشست‌ها) با `AuditEventId` به آن پیوند می‌خورند.
6. **عدم افشای رازها و حریم خصوصی (`D-127`)**: اسرار TOTP و رمز SMTP فقط با ASP.NET Core Data Protection ذخیره می‌شوند؛ OTP و کدهای بازیابی و کدهای اضطراری فقط به صورت هش نمک‌دار SHA-256 ذخیره می‌شوند؛ هیچ راز، توکن یا رمز عبوری در لاگ، `localStorage` یا `sessionStorage` قرار نمی‌گیرد.
7. **باندل آفلاین و بودجه حجمی دارایی‌ها**: فونت وزیرمتن، آیکون‌ها و تولید QR (`uqr`) کاملاً محلی‌اند؛ صفحات جدید با `React.lazy` تفکیک می‌شوند تا سقف فشرده `JS <= 100 KiB` و `CSS <= 20 KiB` در `Vendor.Host/wwwroot/assets` رعایت شود.

---

## ۳. جدول وضعیت بخش‌های ده‌گانه برنامه تکمیل Vendor

| شناسه بخش | عنوان قابلیت | وضعیت پیش از شروع این شاخه در `main` | وضعیت هدف در کد مخزن | وابستگی عملیاتی بیرونی |
|---|---|---|---|---|
| **بخش ۱ (PR-1)** | Multi-Authenticator (چند گوشی مستقل)، مدیریت کامل Passkey، کدهای بازیابی و UI امنیت حساب | `Incomplete` (پیش‌نویس ناتمام در شاخه فرعی) | `Implemented` + تست واحد/یکپارچه/UI | ندارد |
| **بخش ۲ (PR-2)** | قفل پیش‌رونده حساب، محدودسازی نرخ ضد DoS، تاریخچه قفل/بازگشایی و پنل مدیریت قفل‌ها | `Incomplete` (فقط Lockout پایه Identity بدون تاریخچه و پنل) | `Implemented` + تست واحد/یکپارچه/UI | ندارد |
| **بخش ۳ (PR-3)** | بازیابی با کد یک‌بارمصرف ایمیلی (۱۰ دقیقه‌ای هش‌شده) + بازیابی اضطراری حساب اصلی بدون Backdoor | `Incomplete` (فقط لینک بازنشانی رمز بدون OTP و بدون کیت اضطراری) | `Implemented` + تست واحد/یکپارچه/UI | ارسال واقعی ایمیل منوط به تنظیم SMTP معتبر در محیط است |
| **بخش ۴ (PR-4)** | پوشش کامل رویدادهای امنیتی در `VendorAuditEvents`، داشبورد گزارش ممیزی، راستی‌آزمایی زنجیره و خروجی CSV/Excel | `Incomplete` (هسته ثبت زنجیره‌ای موجود، فاقد API/UI گزارش و خروجی) | `Implemented` + تست واحد/یکپارچه/UI | Checkpoint خارجی Production (`#107`): `OperationalPending` |
| **بخش ۵ (PR-5)** | تنظیمات رمزنگاری‌شده SMTP در پنل، تست اتصال، ارسال ایمیل آزمایشی، تاریخچه ارسال و اعلان‌های امنیتی | `Incomplete` (فقط خواندن ایستا از `IConfiguration` بدون UI و تست اتصال) | `Implemented` + تست واحد/یکپارچه/UI | سرور SMTP سازمانی در Production: `OperationalPending` |
| **بخش ۶ (PR-6)** | مدیریت نشست‌های فعال سمت سرور، نمایش دستگاه/مرورگر/IP، خاتمه تکی و خاتمه سایر نشست‌ها | `NotImplemented` (فقط کوکی لغزشی ۳۰ دقیقه‌ای بدون جدول نشست) | `Implemented` + تست واحد/یکپارچه/UI | ندارد |
| **بخش ۷ (PR-7)** | اتصال داشبورد مدیریتی React به داده واقعی `/api/vendor/metrics/overview`، نمودارها و تفکیک سیاست اختصاصی/ابری | `Incomplete` (بک‌اند `#867` آماده؛ UI هنوز کارت‌های متنی ایستا دارد) | `Implemented` + تست واحد/یکپارچه/UI | ندارد |
| **بخش ۸ (PR-8)** | ممیزی و تکمیل فرم‌های تجاری و صفحه تشخیص آمادگی سامانه بدون بازسازی ویزارد `#858` | `Implemented` (بخش عمده در `#850`–`#861` ادغام شده؛ نیازمند تکمیل تشخیص آمادگی سامانه) | `Implemented` + تست واحد/یکپارچه/UI | ندارد |
| **بخش ۹ (PR-9)** | تشخیص وضعیت واقعی Signer (`#236`)، Offline Revocation (`#214`) و Audit Checkpoint (`#107`) در پنل و تست‌های fail-closed | `Implemented` در کد؛ مراسم عملیاتی باز | کد و تشخیص سلامت `Implemented`؛ مراسم کلید `OperationalPending` | HSM / Windows CNG Key Ceremony و مخزن Checkpoint خارجی: `OperationalPending` |
| **بخش ۱۰ (PR-10)** | Runbook استقرار سرویس ویندوزی، متغیرهای محیطی، حفاظت کلیدها، پشتیبان‌گیری و بازیابی بحران (`#768`) | `Incomplete` | مستندات عملیاتی و اسکریپت/فرمان بازیابی `Implemented` | تست بارگذاری و بازیابی روی سرور Production واقعی: `OperationalPending` |

---

## ۴. جزئیات فنی طراحی بخش‌های اجرایی

### ۴.۱ بخش ۱: احراز هویت چنددستگاهی (Multi-Authenticator)، Passkey و کدهای بازیابی
- جدول افزایشی `VendorTotpAuthenticators` با کلید مستقل برای هر گوشی (`ProtectedSecret` محافظت‌شده با هدف `Faranou.Vendor.TotpSecret.v1`)، نام دستگاه یکتا به ازای هر کاربر فعال، `LastVerifiedTimeStep` برای جلوگیری از Replay کد ۶ رقمی در همان بازه ۳۰ ثانیه‌ای، `CreatedAtUtc`، `LastUsedAtUtc` و `RowVersion`.
- مهاجرت خودکار، غیرمخرب و Idempotent کلید قدیمی Identity (`AuthenticatorKey`) به رکورد «Authenticator اصلی» در اولین دسترسی مدیریتی یا اولین ورود TOTP بدون قفل‌شدن حساب یا باطل‌شدن نشست.
- جلوگیری تراکنشی (`sp_getapplock` + `RowVersion`) از حذف آخرین عامل معتبر احراز هویت دومرحله‌ای (مجموع Authenticatorهای فعال + Passkeyهای ثبت‌شده هرگز به صفر نمی‌رسد).
- نمایش QR فقط در لحظه ثبت دستگاه جدید؛ مخفی‌بودن پیش‌فرض کلید متنی؛ نمایش موقت حداکثر ۱۵ ثانیه با پنهان‌سازی خودکار و پاک‌سازی فوری هنگام تغییر مسیر یا بستن پنجره.
- مدیریت کامل Passkeyها (`/api/auth/passkeys`): فهرست، ثبت، تغییر نام و لغو امن با بررسی آخرین عامل معتبر.

### ۴.۲ بخش ۲: قفل پیش‌رونده حساب و محافظت در برابر حملات
- جدول افزایشی `VendorAccountLockoutEvents` برای ثبت دقیق هر رخداد قفل و بازگشایی (دلیل، روش احراز هویت، تعداد تلاش ناموفق، سطح پیش‌رونده، زمان شروع و پایان، مدت قفل، IP ماسک‌شده، خلاصه مرورگر/دستگاه، مدیر بازگشایی‌کننده، علت بازگشایی و `AuditEventId`).
- پلکان قفل پیش‌رونده بر اساس سابقه قفل‌های اخیر حساب (`۱۵ دقیقه -> ۳۰ دقیقه -> ۲ ساعت -> ۱۲ ساعت`) روی تلاش‌های ناموفق رمز عبور و MFA، همراه با محدودسازی نرخ هم به ازای IP مبدأ و هم به ازای شناسه حساب هدف برای جلوگیری از DoS هدفمند.
- API و صفحه مدیریتی «مدیریت امنیت و قفل حساب‌ها» با مجوز `vendor.administrators.manage` و ثبت اجباری علت بازگشایی در زنجیره ممیزی.

### ۴.۳ بخش ۳: بازیابی ایمیلی (Email OTP) و بازیابی اضطراری مالک سامانه (Emergency Owner Recovery)
- جدول افزایشی `VendorRecoveryChallenges` برای نگهداری چالش‌های یک‌بارمصرف هش‌شده (SHA-256 به همراه Salt تصادفی مستقل برای هر چالش).
- کد ۶ رقمی ایمیلی با اعتبار دقیق ۱۰ دقیقه، سقف ۵ تلاش ناموفق، فاصله ارسال مجدد ۶۰ ثانیه‌ای، پاسخ یکنواخت ضد Enumeration و حفظ کامل الزام MFA پس از تغییر رمز عبور.
- بازیابی اضطراری حساب اصلی (`Vendor.SuperAdmin`) بدون هیچ راز ثابت یا Backdoor:
  1. صدور و ابطال کیت بازیابی اضطراری یک‌بارمصرف توسط خود مدیر ارشد احرازهویت‌شده در پنل (ذخیره صرفاً به صورت هش نمک‌دار و نمایش فقط یک‌بار هنگام صدور).
  2. فرمان کنسولی تعاملی محلی سرور (`issue-owner-recovery`) با رد آرگومان خط فرمان و رد ورودی/خروجی Redirect‌شده برای صدور کد اضطراری کوتاه‌مدت (۳۰ دقیقه‌ای، یک‌بارمصرف و نمک‌زده) در شرایط از دست رفتن هم‌زمان تمام ابزارهای MFA، همراه با ابطال تمام نشست‌های قبلی و ثبت رویداد ممیزی زنجیره‌ای.

### ۴.۴ بخش ۴: ممیزی امنیتی، راستی‌آزمایی زنجیره و خروجی گزارش‌ها
- استفاده انحصاری از `VendorAuditEvents` و تکمیل ثبت رویداد برای تمام عملیات ورود موفق/ناموفق، MFA، Passkey، قفل/بازگشایی، نشست‌ها، بازیابی و تنظیمات SMTP.
- APIهای صفحه‌بندی و فیلتر سمت سرور (`/api/admin/audit/events`)، بررسی سلامت زنجیره هش (`/api/admin/audit/integrity`) و خروجی CSV/Excel ایمن‌شده در برابر CSV Formula Injection (`/api/admin/audit/export`) تحت مجوز `vendor.audit.read`.

### ۴.۵ بخش ۵: تنظیمات رمزنگاری‌شده SMTP و اعلان‌های امنیتی
- جداول افزایشی `VendorSmtpConfigurations` (ذخیره رمز عبور با Data Protection هدف `Faranou.Vendor.SmtpSecret.v1`) و `VendorEmailDeliveryLogs` (ثبت وضعیت ارسال و خطاها بدون ذخیره بدنه حساس یا رمزها، با ایمیل مقصد ماسک‌شده).
- پشتیبانی از تست اتصال شبکه/TLS، ارسال ایمیل آزمایشی، تفکیک حالت توسعه از Production (منع ارسال بدون TLS در Production) و ارسال اعلان‌های امنیتی بدون داده حساس هنگام تغییر رمز، افزودن/حذف ابزار MFA، قفل حساب و بازیابی اضطراری.

### ۴.۶ بخش ۶: مدیریت نشست‌های فعال سمت سرور
- جدول افزایشی `VendorAdminSessions` با شناسه تصادفی `SessionId` در ادعای `"sid"` کوکی احراز هویت، حفظ کامل انقضای ۳۰ دقیقه‌ای عدم فعالیت (`D-126`)، به‌روزرسانی کنترل‌شده `LastSeenAtUtc` (حداکثر هر ۱ دقیقه هم‌گام با `RenewalThreshold` و بدون اثر از هدر کاوشگر `X-Faranou-Session-Probe`)، امکان خاتمه تکی هر نشست، خاتمه تمام نشست‌های دیگر و ابطال خودکار نشست‌های دیگر هنگام تغییر یا بازنشانی رمز عبور.

### ۴.۷ بخش ۷ تا ۱۰: داشبورد داده واقعی، تشخیص آمادگی عملیاتی و مستندات استقرار
- اتصال کامل نمای کلی داشبورد به `/api/vendor/metrics/overview` به همراه تفکیک نصب‌های اختصاصی (لایسنس دائمی + هشدار انقضای پشتیبانی سالانه بدون توقف سامانه مشتری) و ابری (انقضای اشتراک)، نمودارهای برداری سبک RTL بدون وابستگی سنگین و حالت‌های Loading / Empty / Error / Retry.
- ارائه تشخیص زنده آمادگی زیرساخت Vendor (`/api/admin/system-readiness`) برای دیتابیس، امضاکننده‌های لایسنس/Provisioning/ابطال آفلاین، زنجیره ممیزی، گیت قفل‌شده نسخه ۵ (`CustomerConsumerReady=false`) و سرویس ایمیل.
- تدوین Runbook جامع استقرار و بازیابی بحران (`docs/VENDOR_DEPLOYMENT_AND_OPERATIONS_RUNBOOK.md`) با اعلام صریح موارد `OperationalPending`.
