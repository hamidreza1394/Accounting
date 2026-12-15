# راهنمای استقرار عملیاتی، سرویس ویندوز و بازیابی بحران Vendor Control Plane (`#768`)

> **دامنه سند:** زیرسامانهٔ مستقل فروشنده (`Vendor.Host` / `Vendor.Persistence` / `Vendor.Web`).  
> این سند صرفاً به زیرساخت مرکزی فروشنده مربوط است و هیچ اشتراکی با دیتابیس یا سرویس استقرار مشتریان (`Server/**`) ندارد.

---

## ۱. توپولوژی امنیتی و مرزهای جداسازی

1. **جداسازی کامل دیتابیس و تنظیمات:** سرویس `Farano Vendor` فقط متغیرهای محیطی با پیشوند `FARANO_VENDOR_` را می‌خواند و هرگز به `ConnectionStrings` یا کلیدهای سامانهٔ مشتری دسترسی ندارد.
2. **دو هویت مجزای SQL Server (طبق D-129):**
   - `FARANO_VENDOR_ConnectionStrings__VendorDb` (کاربر Runtime کمینهٔ دسترسی: فقط `SELECT`, `INSERT`, `UPDATE`, `DELETE` روی جداول عملیاتی و فقط `SELECT`, `INSERT` روی `VendorAuditEvents` — بدون `db_ddladmin` یا `db_owner`).
   - `FARANO_VENDOR_ConnectionStrings__VendorMigrationDb` (کاربر اختصاصی مهاجرت برای اجرای کنترل‌شدهٔ مهاجرت‌های افزایشی پس از اثبات `service_broker_guid`).
3. **کوکی‌ها و ضدجعل (`__Host-`):** تمام کوکی‌های نشست (`__Host-Faranou.Vendor.Auth`)، چالش MFA (`__Host-Faranou.Vendor.TwoFactor`) و CSRF (`__Host-Faranou.Vendor.AntiForgery`) نیازمند HTTPS واقعی، `Secure=true` و `SameSite=Strict` هستند.
4. **محدودسازی صریح `AllowedHosts`:** در محیط `Production` مقدار `*` باعث توقف عمدی سرویس هنگام راه‌اندازی می‌شود؛ فهرست دامنه‌های مجاز باید صریح تنظیم شود.

---

## ۲. نصب و اجرای سرویس ویندوز (`Farano Vendor`)

`Vendor.Host` به‌صورت بومی از `UseWindowsService(options => options.ServiceName = "Farano Vendor")` پشتیبانی می‌کند.

### ۲.۰. اسکریپت تکرارپذیر نصب/بررسی (`Vendor/deploy/windows/Deploy-VendorHost.ps1`)

| حالت | کار انجام‌شده |
|---|---|
| `-WhatIfPlan` (پیش‌فرض) | فقط گزارش اقدامات؛ تغییر سیستم نمی‌دهد |
| `-Install` | ساخت پوشهٔ کلیدها، بازسازی DACL با `icacls /reset /T` + `/inheritance:r /T` + `/grant:r` (فقط SYSTEM و حساب سرویس)، ثبت یا به‌روزرسانی سرویس (از جمله `obj=`) و restart policy |
| `-Verify` | بررسی وجود `Faranou.Vendor.Host.exe`، نبود ACL ارثی و Principal غیرمجاز روی پوشه **و فایل‌های** کلیدها، برابری حساب سرویس با حساب مجاز، وضعیت `Running` و پاسخ `/health/live` با هدر `Host` مطابق `AllowedHosts` |

- اسکریپت هیچ Secret، Connection String یا Migration/Bootstrap/Key Ceremony را اجرا نمی‌کند و مسیر کلیدها را داخل پوشهٔ برنامه رد می‌کند.
- **وضعیت صادقانه:** این اسکریپت در مخزن `Implemented` است اما روی هیچ میزبان واقعی Windows Server اجرا و تأیید نشده است (`Not Verified on target host`). اجرای آن بخشی از صورت‌جلسهٔ عملیاتی `#768` است.

### ۲.۱. ایجاد پوشهٔ کلیدهای Data Protection با ACL محدود

کلیدهای رمزنگاری اسرار TOTP (`Faranou.Vendor.TotpSecret.v1`)، گذرواژهٔ SMTP (`Faranou.Vendor.SmtpSecret.v1`) و کوکی‌های احراز هویت در این مسیر نگهداری می‌شوند:

```powershell
$KeyDir = "C:\ProgramData\Faranou\Vendor\DataProtectionKeys"
New-Item -ItemType Directory -Path $KeyDir -Force | Out-Null

# بازسازی DACL: /reset تمام ACEهای صریح (از جمله BUILTIN\Users) را حذف می‌کند،
# /inheritance:r ارث‌بری را قطع می‌کند و /T همین کار را روی فایل‌های کلید هم انجام می‌دهد.
icacls $KeyDir /reset /T
icacls $KeyDir /inheritance:r /T
icacls $KeyDir /grant:r "NT AUTHORITY\SYSTEM:(OI)(CI)F" "NT SERVICE\Farano Vendor:(OI)(CI)F"
```

### ۲.۲. ثبت سرویس ویندوز با حساب اختصاصی کم‌دسترسی

```powershell
sc.exe create "Farano Vendor" binPath= "C:\Program Files\Faranou\Vendor\Faranou.Vendor.Host.exe" start= delayed-auto obj= "NT SERVICE\Farano Vendor"
sc.exe failure "Farano Vendor" reset= 86400 actions= restart/5000/restart/15000/restart/60000
```

### ۲.۳. متغیرهای الزامی محیط `Production`

| متغیر محیطی | مقدار نمونه / الزام |
|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Production` |
| `FARANO_VENDOR_AllowedHosts` | `vendor.internal.faranou.ir` (بدون `*`) |
| `FARANO_VENDOR_DataProtection__KeysDirectory` | `C:\ProgramData\Faranou\Vendor\DataProtectionKeys` |
| `FARANO_VENDOR_ConnectionStrings__VendorDb` | رشته اتصال کم‌دسترسی Runtime |
| `FARANO_VENDOR_ConnectionStrings__VendorMigrationDb` | رشته اتصال اختصاصی Migration |
| `FARANO_VENDOR_SchemaUpdate__Mode` | `Auto` (پیش‌فرض در Development/Staging/Production طبق D-135) یا `Confirm` با تنظیم صریح |
| `FARANO_VENDOR_AuditCheckpoint__FilePath` | مسیر ذخیره‌گاه مستقل/Append-Only برای Checkpoint زنجیره Audit (`#107`) |

---

### ۲.۴. ارتقای دیتابیس Vendor پیش از فعال‌سازی نسخه (D-136)
از پوشهٔ بستهٔ جدید `Update-FaranoInstallation.ps1 -Product Vendor …` را اجرا کنید (یا فرمان‌های `database-status` و `upgrade-database`). مثال، کدهای خروج و مجوزها: `DEPLOYMENT.md` بخش ۸.۱. کد ۱۱ یعنی Migration نیازمند اسکریپت بازبینی‌شده است (`database-migrations.md`). در نصب اول با حساب Migration جدا، DBA باید ابتدا دیتابیس خالی را بسازد و هر دو حساب را به آن دسترسی دهد. دیتابیسی که Migration ناشناخته برای بسته دارد (ارتقایافته با نسخهٔ جدیدتر) با کد ۵ رد می‌شود.

هر اجرا یک شناسهٔ پیگیری ۳۲-hex در آغاز تولید می‌کند و در هر مسیر شکست اسکریپت «TrackingId: <شناسه>» چاپ می‌کند؛ این شناسه فقط برای گزارش‌دهی به پشتیبانی است و هرگز در Manifest بسته یا قفل نوشته نمی‌شود (جزئیات: `DEPLOYMENT.md` §۸.۱).

## ۳. راه‌اندازی اولیه و بازیابی اضطراری مالک (بدون کلید ثابت یا Backdoor)

### ۳.۱. راه‌اندازی اولیه اولین مدیر ارشد (`bootstrap-admin`)
در ترمینال تعاملی محلی روی سرور (بدون آرگومان خط فرمان و بدون تغییر مسیر ورودی/خروجی):

```powershell
& "C:\Program Files\Faranou\Vendor\Faranou.Vendor.Host.exe" bootstrap-admin
```

### ۳.۲. بازیابی اضطراری مالک (`issue-owner-recovery`)
در صورتی که حساب مالک (`Vendor.SuperAdmin`) قفل شده، سرویس ایمیل در دسترس نباشد و کلید اضطراری از پیش صادرشده نیز در اختیار نباشد، اپراتور مجاز دارای دسترسی کنسول محلی سرور می‌تواند کلید یک‌بارمصرف ۳۰ دقیقه‌ای صادر کند:

```powershell
& "C:\Program Files\Faranou\Vendor\Faranou.Vendor.Host.exe" issue-owner-recovery
```

- این دستور هرگز آرگومان خط فرمان یا ورودی/خروجی Redirect‌شده را نمی‌پذیرد.
- کلید تولیدشده (`OWNR-XXXX-...`) فقط به‌صورت هش نمک‌زدهٔ SHA-256 در جدول `VendorRecoveryChallenges` ذخیره شده و رخداد `vendor.auth.recovery.owner-cli.issued` در زنجیرهٔ هش `VendorAuditEvents` ثبت می‌گردد.
- مالک سپس در صفحهٔ ورود پنل -> «بازیابی دسترسی حساب مدیر» -> زبانهٔ «بازیابی اضطراری مالک» گذرواژه را بازنشانی کرده و در صورت فقدان هم‌زمان همهٔ گوشی‌های Authenticator، یک مجموعه کد بازیابی یک‌بارمصرف MFA جدید دریافت می‌کند (بدون غیرفعال‌سازی MFA).

---

## ۴. پشتیبان‌گیری، بازیابی بحران (DR Drill) و سلامت زنجیره ممیزی

1. **اقلام حیاتی نسخهٔ پشتیبان (هر دو مورد با هم الزامی است):**
   - نسخهٔ پشتیبان کامل و تراکنشی دیتابیس SQL Server فروشنده (`VendorDb`).
   - نسخهٔ پشتیبان رمزنگاری‌شدهٔ پوشهٔ `DataProtection:KeysDirectory` (بدون این کلیدها، اسرار `VendorTotpAuthenticators` و `VendorSmtpConfigurations` پس از بازیابی قابل رمزگشایی نخواهند بود).
   - فایل‌های Checkpoint مستقل زنجیرهٔ ممیزی (`AuditCheckpoint:FilePath`).
2. **آزمون دوره‌ای بازیابی (Restore Drill):**
   - بازیابی دیتابیس در محیط ایزولهٔ تست بازیابی.
   - فراخوانی `GET /health/live` (با هدر `Host` مطابق `AllowedHosts`، چون فیلتر Host روی Health هم اعمال می‌شود) و نیز (با نشست دارای مجوز `vendor.audit.read`) فراخوانی `GET /api/admin/audit/integrity` و `GET /api/admin/system-readiness` و اطمینان از `isValid: true` بودن کل زنجیرهٔ هش SHA-256.

---

## ۴.۱. بستهٔ انتشار ویندوزی Vendor و گارد آن (فاز ۴ از Issue #768)

نصب سرویس بدون یک بستهٔ قابل‌بازبینی انجام نمی‌شود. بستهٔ ویندوزی با `dotnet publish --runtime win-x64 --self-contained false` ساخته می‌شود و **پیش از هر انتقال به سرور** باید با گارد مستقل Vendor اعتبارسنجی شود:

```powershell
python Vendor/deploy/windows/verify_vendor_publish.py --artifact artifacts/vendor-publish-win-x64 --write-inventory artifacts/vendor-publish-inventory.json
```

- گارد مستقل از گارد انتشار Customer است (D-041 G2) و Allow-list/مانیفست خودش را از `Vendor/deploy/windows/vendor-publish-policy.json` می‌خواند.
- کد خروج `0` یعنی بسته پذیرفته شده؛ `1` یعنی تخلف Policy (کلید خصوصی، اسمبلی مشتری/ناشناس، فایل پیکربندی/توسعه، Secret در محتوا) و `2` یعنی خطای Policy/ورودی. هیچ‌گاه با تضعیف گارد رفع نشود.
- فایل Inventory (sha256 هر فایل) شاهد انتشار است؛ برای بازبینی بستهٔ تحویل‌شده از `--expect-inventory` استفاده کنید.
- ترتیب امن ارتقا: پشتیبان دیتابیس → توقف سرویس → نگه‌داشتن پوشهٔ قبلی برای Rollback → جایگزینی بسته → شروع سرویس → `Deploy-VendorHost.ps1 -Verify`.
- جزئیات کامل (محتوای مجاز/ممنوع، دستورهای Bash/PowerShell، کدهای تخلف، محدودیت‌ها): [`VENDOR_PUBLISH_ARTIFACT.md`](VENDOR_PUBLISH_ARTIFACT.md).

---

## ۵. وضعیت صادقانهٔ پیش‌نیازهای سخت‌افزاری و مراسم کلید (`OperationalPending`)

موارد زیر نیازمند سخت‌افزار واقعی و عملیات محیط مقصد هستند و در کد به‌صورت **Fail-Closed** پیاده‌سازی شده‌اند (در صفحهٔ «آمادگی عملیاتی زیرساخت» نیز تا زمان تأمین واقعی با وضعیت `OperationalPending` یا `GateClosedByPolicy` گزارش می‌شوند):

- **امضای نهایی Production و Key Ceremony (`#236` / D-107):** ماژول PKCS#11 و امضاکنندهٔ Windows CNG (`MachineKey` غیرقابل‌استخراج) در کد آماده و تست‌شده‌اند؛ اجرای واقعی مراسم تولید کلید، تنظیم ACL گواهی ماشین، ثبت کلید عمومی در Trust Store و آزمون چرخش گواهی باید روی سرور عملیاتی مقصد انجام و صورت‌جلسه شود.
- **امضای اسنپ‌شات ابطال آفلاین (`#214` / D-055):** طبق سیاست امنیتی D-055 صرفاً با HSM سخت‌افزاری PKCS#11 مجاز است و بدون HSM در حالت `UnavailableOfflineRevocationSigningProvider` بسته می‌ماند.
- **مقصد مستقل Audit Checkpoint در Production (`#107`):** نیازمند تخصیص مسیر ذخیره‌سازی با دامنهٔ خطای مجزا و دسترسی Append-Only برای حساب سرویس در محیط عملیاتی است.
- **دروازهٔ مرجع شرکت در بستهٔ راه‌اندازی نسخهٔ ۵ (`#392`):** قفل کدی `CustomerConsumerReady = false` بسته نگه داشته شده است تا پیش از آمادگی کامل مصرف‌کنندهٔ سمت مشتری بستهٔ نسخهٔ ۵ صادر نشود.
