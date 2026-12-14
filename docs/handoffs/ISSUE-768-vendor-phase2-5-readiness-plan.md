# آماده‌سازی فازهای ۲ تا ۵ — Issue #768 (تحلیل و اولویت‌بندی، فقط بررسی)

- **Issue:** [#768 — vendor: prepare repeatable local and remote deployment readiness](https://github.com/hamidreza1394/Accounting/issues/768)
- **Agent/مسئول:** Arena Agent (Lead)
- **تاریخ:** 2026-12-05
- **وضعیت:** **تحلیل و برنامه‌ریزی؛ هیچ تغییر کدی، Schema، Migration یا فایلی در این مرحله انجام نشده است.** فاز ۲ آغاز نشده است.
- **مبنا:** `main@2ec1eba` (Merge PR #890)؛ شاخهٔ این تحلیل `arena/b50e1171-accounting` روی همان SHA و بدون اختلاف با `origin/main` (۰ عقب / ۰ جلو).

> **قید صریح مالک (این مرحله):** تا تأیید مالک، PR #890 (که اکنون Merge شده است) و فاز ۲ دست‌کاری نمی‌شوند؛ هیچ Migration، `VendorDbContext`، Startup Migration، Migration Runner یا زیرساخت مشترک دیتابیس تغییر نمی‌کند؛ هیچ فایل یا شاخهٔ متعلق به Cloud یا Agent دیگر لمس نمی‌شود.

---

## ۱) وضعیت PR #890، شاخه و main

| مورد | وضعیت واقعی | شاهد |
|---|---|---|
| PR #890 (`fix(vendor): stabilize local development and startup`) | **MERGED** در `2026-12-05T07:22:53Z` توسط `hamidreza1394` | `gh pr view 890` |
| Merge commit | `2ec1eba35539b37fb8eb8626adf49c254f4842a3` | `git log --oneline origin/main -1` |
| `origin/main` | برابر همان merge commit؛ هیچ commit جدید دیگری پس از آن نیست | `git fetch origin main` + `git log origin/main -12` |
| شاخهٔ PR #890 (`arena/a84cbecc-accounting`) | هنوز روی Remote با HEAD `89f91f0` باقی است؛ محتوایش کامل در main ادغام شده | `git ls-remote --heads origin` |
| شاخهٔ فعلی این تحلیل | `arena/b50e1171-accounting`، پاک، ۰ عقب / ۰ جلو نسبت به `origin/main` | `git rev-list --left-right --count` |
| PRهای باز مرتبط با دامنهٔ Vendor | **#891** (`fix/vendor-totp-schema-signin`، D-135) — `MERGEABLE` ولی `BLOCKED` (منتظر تأیید مالک) و **#892** (Dependabot، `minimatch` در `ClientApp`) | `gh pr list --state open` |

**نتیجه:** فاز ۱ بسته است و مبنای کار، `main@2ec1eba` است. هیچ PR باز دیگری از این مأموریت وجود ندارد.

### ۱.۱) PR #891 — وابستگی مهم و غیرقابل‌نادیده (نه متعلق به این مأموریت)

| مورد | مقدار |
|---|---|
| عنوان | رفع خطای `Invalid object name 'VendorTotpAuthenticators'` در ورود TOTP (D-135) |
| وضعیت | `MERGEABLE` / `BLOCKED`؛ همهٔ Checkهای اجراشده سبز |
| فایل‌های لمس‌شده | `Vendor/Vendor.Host/Program.cs` (+3/−2)، `Schema/VendorSchemaEndpoints.cs` (+114/−20)، `Schema/VendorSchemaService.cs`، `Schema/VendorSchemaUpdateOptions.cs`، `wwwroot/**` (بازسازی)، `Vendor.Web/src/App.tsx`، `docs/DECISIONS.md` (**D-135**)، `docs/WORK_LOG.md`، `docs/database-migrations.md`، `tests/Vendor.Host.Tests/*` |

**تأثیر بر فازهای بعدی این مأموریت:**
- D-135 پیش‌فرض `SchemaUpdate:Mode` را در **Development** به `Auto` تغییر می‌دهد و محافظ Schema را **پیش از** `UseAuthentication` می‌گذارد؛ بنابراین ثبت D-129 (که Development را `Confirm` می‌دانست) **توسط D-135 اصلاح می‌شود**. فاز ۳ نباید این پیش‌فرض‌ها را دوباره تعریف یا بازنویسی کند.
- فایل `Program.cs` نقطهٔ تلاقی فاز ۲ و ۳ با این PR است (هرچند ناحیه‌های کد متفاوت‌اند).
- فایل `docs/WORK_LOG.md` نیز نقطهٔ تلاقی متنی است.

**تصمیم پیشنهادی:** فاز ۲ فقط **پس از** Merge شدن #891 شروع شود، یا اگر مالک بخواهد زودتر شروع شود، ردپای `Program.cs` در فاز ۲ به یک خط فراخوانی محدود بماند (بند ۴.۱).

---

## ۲) وضعیت واقعی فازهای ۲ تا ۵ (شاهد در کد، نه ادعا)

### فاز ۲ — Windows Service

| مورد | وضعیت واقعی | شاهد |
|---|---|---|
| Service lifetime | موجود: `UseWindowsService` با `ServiceName = "Farano Vendor"` | `Vendor/Vendor.Host/Program.cs` (بلافاصله پس از خروج از شاخهٔ setup-only) |
| ثبت/به‌روزرسانی سرویس + restart policy | موجود در اسکریپت (`sc.exe create/config/failure`) | `Vendor/deploy/windows/Deploy-VendorHost.ps1` |
| حساب سرویس پیش‌فرض | `NT SERVICE\Farano Vendor` (Virtual Account، حداقل مجوز؛ **نه Administrator**) | پارامتر `$ServiceAccount` در همان اسکریپت |
| ACL پوشهٔ کلید Data Protection | موجود: `/reset` + `/inheritance:r` + `/grant:r` فقط SYSTEM و حساب سرویس | توابع `Set-KeyDirectoryAcl`/`Assert-KeyDirectoryAcl` |
| **لاگ قابل پیگیری در حالت سرویس** | **ناقص و اثبات‌شده:** هیچ Provider لاگی پیکربندی نشده؛ بستهٔ `Microsoft.Extensions.Logging.EventLog` در `Directory.Packages.props` **وجود ندارد** و هیچ `AddEventLog`/`AddWindowsService` در کد نیست. خروجی Console زیر SCM دور ریخته می‌شود | `grep` روی `Directory.Packages.props` و `Vendor/Vendor.Host/**` |
| **Shutdown graceful قابل سنجش** | **ناقص:** `HostOptions.ShutdownTimeout` هیچ‌جا تنظیم نشده؛ رفتار پیش‌فرض است و در حین Migration پس‌زمینه (D-129) قابل پیش‌بینی/مشاهده نیست | `grep -rn "HostOptions\|ShutdownTimeout" Vendor/` |
| **چرخهٔ Upgrade/Stop/Start** | **ناقص:** اسکریپت هیچ `Copy-Item`/`robocopy`/`Stop-Service`/`Start-Service` ندارد؛ کپی فایل و ترتیب توقف/جایگزینی/شروع مستند و خودکار نیست | `grep -n "Copy-Item\|Stop-Service\|Start-Service"` روی اسکریپت |
| **تست Lifecycle** | **ناقص:** هیچ تستی به `ServiceName`/`WindowsService`/`IHostApplicationLifetime` اشاره نمی‌کند | `grep -rln "ServiceName\|WindowsService" tests/` → خالی |
| هویت سرویس/SQL grants | خارج از کد؛ مستند نشده و اجرا نشده | `docs/VENDOR_DEPLOYMENT_AND_OPERATIONS_RUNBOOK.md` |

### فاز ۳ — جداسازی Development/Staging/Production

| مورد | وضعیت واقعی | شاهد |
|---|---|---|
| گاردهای امنیتی | فقط `IsProduction()` را می‌سنجند: `AllowedHosts` (بدون `*`)، `DataProtection:KeysDirectory` (مسیر absolute)، `Passkey:ServerDomain` در AllowedHosts | `Program.cs` (خطوط ۱۰۸، ۳۷۸، ۳۸۵، ۵۷۰، ۶۰۲–۶۰۳، ۶۴۰، ۷۲۹) |
| HSTS | فقط Production | `Program.cs` (`app.UseHsts()`) |
| **HTTPS redirect** | **وجود ندارد** (`UseHttpsRedirection` هیچ‌جا نیست)؛ در Staging/Production تنها با `ASPNETCORE_URLS` یا Bind خارجی HTTPS می‌شود | `grep -rn "UseHttpsRedirection" Vendor/` → خالی |
| **Staging** | هیچ گارد Staging وجود ندارد؛ Staging عملاً با تنظیمات پیش‌فرض Development بالا می‌آید (fail-open در نبود تنظیمات امنیتی) | همان گاردهای `IsProduction()` |
| پیش‌فرض SchemaUpdate | Development/Production/Staging طبق D-129 (+ اصلاح D-135 در #891) | `Schema/VendorSchemaUpdateOptions.cs` |
| محیط در اسکریپت استقرار | `ASPNETCORE_ENVIRONMENT=Production` **hard-coded** است؛ مسیر Staging ندارد | `Deploy-VendorHost.ps1` |
| Secret Store | فقط Environment/User Secrets؛ Secret Store ویندوزی برای سرویس تعریف نشده | `docs/VENDOR_LOCAL_REMOTE_DEPLOYMENT_READINESS.md` |

### فاز ۴ — بستهٔ انتشار مستقل Vendor

| مورد | وضعیت واقعی | شاهد |
|---|---|---|
| Publish در CI | `dotnet publish` روی `ubuntu-latest` **بدون RID** → خروجی `linux-x64`؛ **هیچ Artifact ویندوزی Vendor وجود ندارد** | `.github/workflows/vendor-ci.yml` (گام «Publish standalone Vendor host») |
| بررسی محتوا | فقط: وجود `Faranou.Vendor.Host.dll`، `wwwroot/index.html`، JS/CSS، رد پسوندهای `*.pfx/*.p12/*.key` و مارکر PEM | همان Workflow |
| Manifest / Allow-list | **وجود ندارد.** فایل `scripts/lib/publish-assembly-allowlist.txt` گارد **Customer (G2/D-041)** است و باید مستقل بماند | `scripts/publish.sh`، `scripts/lib/PublishOutput.ps1` |
| تست اجرای Artifact در محیط پاک | وجود ندارد | — |
| راهنمای نصب/ارتقا/Rollback بسته | وجود ندارد (Runbook فقط سرویس را توصیف می‌کند) | `docs/VENDOR_DEPLOYMENT_AND_OPERATIONS_RUNBOOK.md` |
| گارد نشت کلید Vendor | فقط در سطح CI (پسوند/PEM)؛ بدون بررسی محتوای واقعی Artifact | همان Workflow |

### فاز ۵ — استقرار آزمایشی و Runbook

| مورد | وضعیت واقعی |
|---|---|
| Runbook عملیاتی | موجود اما **اجرا نشده**: `docs/VENDOR_DEPLOYMENT_AND_OPERATIONS_RUNBOOK.md` |
| اسکریپت استقرار | `-WhatIfPlan`/`-Install`/`-Verify` موجود؛ صریحاً «روی میزبان هدف تأیید نشده» |
| هویت سرویس (ساخت گروهِ سرویس/gMSA/Virtual Account + تخصیص) | مستند و خودکار **نیست** |
| SQL grants برای هویت Runtime و هویت Migration (D-129/D-135) | مستند و خودکار **نیست** |
| Certificate/HTTPS (نصب گواهی، SNI binding، اعتماد) | مستند **نیست** |
| Firewall | مستند **نیست** (`grep -i firewall` روی Runbook → خالی) |
| Backup/Restore و drill | فقط به‌عنوان «مسئولیت اپراتور» ذکر شده؛ روی هیچ محیطی اجرا نشده |
| ارتقا/Rollback سرویس | دستور گام‌به‌گام **نیست** |
| شواهد عملیاتی | هیچ موردی `Operationally Verified` نیست (`docs/VENDOR_OPERATIONAL_READINESS_CHECKLIST.md`) |

---

## ۳) تغییرات احتمالی Cloud در «Database Auto Upgrade» — تحلیل وابستگی

### ۳.۱) واقعیت فعلی

- **سمت Customer امروز ارتقای خودکار ندارد:** «Migration خودکار در هر بار شروع فعال نیست» و مسیر کنترل‌شده فقط `dotnet run --project Server -- --migrate` است (`docs/DATABASE.md`).
- **سمت Vendor ارتقای خودکار خودش را دارد:** `SchemaUpdate:Mode` + `VendorSchemaStartupService` + اثبات هویت مقصد (D-129؛ اصلاح D-135 در #891). این کاملاً مستقل از Customer است.
- در مخزن **هیچ کد یا ADR فعلی** با نام `DatabaseAutoUpgrade`/`AutoUpgrade` وجود ندارد؛ جست‌وجو فقط دو اشارهٔ متنی غیرمرتبط پیدا کرد.

### ۳.۲) وابستگی‌های ممکن و قواعد برخورد

| محور | اگر Cloud «ارتقای خودکار دیتابیس» را اضافه کند | اثر واقعی بر این مأموریت | قاعدهٔ الزامی |
|---|---|---|---|
| کد | اجزای Customer/Cloud در `Server/**`، `Infrastructure/Persistence/**` یا سرویس Startup سمت Customer | **هیچ وابستگی کدی مجاز نیست.** دو دیتابیس، دو Host، دو Migration history | D-041 G1: گراف `Server` نباید به `Vendor/**` برسد و برعکس؛ گارد G1 موجود باید سبز بماند |
| زیرساخت مشترک | احتمال تغییر `Directory.Packages.props` و/یا `.github/workflows/dotnet.yml` و `scripts/**` | تعارض متنی در PRهای فاز ۲/۳ (که به Package مرکزی نیاز دارند) | افزودن بسته فقط یک خط، در جای مرتب؛ هرگز بازچینش یا Upgrade نسخه‌های موجود |
| نام‌گذاری تنظیمات | ممکن است کلید جدیدی مثل `Database:AutoUpgrade` معرفی شود | خطر واقعی: خواندن اشتباه کلید مشتری در Vendor | کلیدهای Vendor فقط با پیشوند `FARANO_VENDOR_` و ریشهٔ `SchemaUpdate:*`؛ Vendor هرگز کلید بدون پیشوند یا کلید Customer را نمی‌خواند |
| تصمیمات | ADR جدید سمت Cloud در `docs/DECISIONS.md` | تعارض متنی در سند مشترک | فقط افزودن سطر/بخش جدید در انتهای سند؛ هرگز بازنویسی ADR موجود؛ D-129/D-135 مال Vendor است و دست‌کاری نمی‌شود |
| CI و زمان اجرا | Job/SQL container جدید یا تغییر ترتیب Jobها | احتمال افزایش زمان Vendor CI و شکنندگی Runner | هیچ Job یا فیلتر مسیری که مال Vendor است حذف/ضعیف نمی‌شود |
| معنای عملیاتی | ممکن است انتظار «همهٔ دیتابیس‌ها خودکار ارتقا یابند» ایجاد شود | خطر ادعای اشتباه آمادگی برای Vendor | در فاز ۵ صریح مستند شود که ارتقای Vendor مسیر مستقل D-129/D-135 دارد و ارتقای Customer (Cloud) تصمیم جدا است |
| Backward/Backup | Cloud ممکن است Backup اجباری/گواهی Backup اضافه کند | تعارض با تصمیم D-129 (که بررسی Backup را عمداً رد کرده) | هیچ تغییری در سیاست Backup Vendor بدون تصمیم صریح مالک |

### ۳.۳) اقدام کنترلی پیش از شروع فاز ۳ (و به‌طور سبک‌تر پیش از فاز ۲)

1. `git fetch origin main` و بررسی فایل‌های `Server/**`، `Infrastructure/**`، `Directory.Packages.props` برای هر نوع `AutoUpgrade`/`SchemaUpgrade` جدید.
2. اجرای `grep -rn "AutoUpgrade\|DatabaseAutoUpgrade" Vendor/` → باید **خالی** بماند.
3. اطمینان از سبز ماندن گارد G1 (`tests/Template.Tests`، آزمون وابستگی D-041) در همان PR.
4. اگر Cloud یک «Migration Runner مشترک» ارائه داد: **Vendor آن را مصرف نمی‌کند**؛ در PR ذکر شود که دلیل، مرز D-041 است و نه غفلت.

**نتیجهٔ تحلیل:** وابستگی **کدی صفر** است؛ وابستگی‌ها فقط «هم‌فایلی در اسناد/بسته‌های مرکزی» و «خطر معنایی» است. بنابراین فازهای Vendor می‌توانند بدون انتظار برای Cloud ادامه یابند، به شرط رعایت قواعد بالا و بررسی مجدد main پیش از هر PR.

---

## ۴) مستقل‌بودن کارها و ماتریس تلاقی فایل‌ها

### ۴.۱) ماتریس تلاقی (بر پایهٔ فایل، نه حدس)

| فاز | فایل‌های اصلی | تلاقی با #891 (باز) | تلاقی با Cloud/DB Upgrade | تلاقی با فازهای دیگر |
|---|---|---|---|---|
| ۲ Windows Service | `Vendor/Vendor.Host/Program.cs` (۱ نقطه)، فایل جدید `Hosting/*`، `Directory.Packages.props` (۱ خط)، `Vendor/deploy/windows/*.ps1`، Runbook سرویس، تست جدید | **متوسط** (هر دو `Program.cs` را لمس می‌کنند) | کم (فقط بستهٔ مرکزی) | با فاز ۳ در `Program.cs` بالا |
| ۳ محیط‌ها | `Program.cs` (گاردهای محیطی)، `Vendor/deploy/windows/*.ps1`، Runbook، تست‌های Configuration | **بالا** (D-135 همین ناحیه را تغییر می‌دهد) | متوسط (کلید/ADR/بسته) | با فاز ۲ در `Program.cs` |
| ۴ بستهٔ انتشار | فایل‌های جدید زیر `Vendor/deploy/windows/` (Manifest/Allow-list/گارد)، `.github/workflows/vendor-ci.yml`، تست گارد | **صفر** | کم | صفر |
| ۵ استقرار آزمایشی | فقط مستندات + اسکریپت‌های عملیاتی جدید | صفر | متوسط (ADR/DATABASE.md) | تابع ۲ و ۴ |

**فایل‌های ممنوعِ مشترک برای همهٔ فازها:** `Server/**`، `Customer/**` (هر مسیر معادل)، `Vendor/Vendor.Persistence/**` (DbContext/Snapshot/Migrations)، `Vendor/Vendor.Host/Schema/**` (سرویس/محافظ/Runner)، `scripts/lib/publish-output.sh` و `scripts/lib/publish-assembly-allowlist.txt` (گارد Customer)، `Licensing.Contracts/**`.

### ۴.۲) کارهای مستقل که می‌توانند بدون تداخل پیش بروند

| کار | مستقل است؟ | دلیل |
|---|---|---|
| فاز ۴ (Manifest + Allow-list + Publish ویندوزی + گارد) | **بله، کاملاً** | تنها فایل‌های جدید + `vendor-ci.yml`؛ هیچ تلاقی با #891 |
| فاز ۲ — بخش «لاگ سرویس» و «Shutdown قابل سنجش» | بله با تکنیک کم‌تلاقی | ثبت Provider و `HostOptions` در فایل جدید `Hosting/…` و فقط یک خط فراخوانی در `Program.cs` |
| فاز ۲ — بخش «چرخهٔ Upgrade/Stop/Start» در اسکریپت | بله | فقط `Deploy-VendorHost.ps1` |
| فاز ۵ — پیش‌نویس Runbook (بدون ادعای اجرا) | بله | فقط مستندات؛ اما تأییدیه نهایی تابع ۲ و ۴ |
| فاز ۳ | **نه** (به‌تنهایی) | تلاقی بالا با D-135/#891 در `Program.cs` و خطر بازتعریف تصمیم ثبت‌شده |

### ۴.۳) اولویت‌بندی پیشنهادی

| اولویت | کار | چرا این ترتیب |
|---|---|---|
| ۱ | **فاز ۲** (پس از Merge #891 یا با ردپای حداقلی) | ترتیب مالک؛ تنها فازِ لازم برای «سرویس پایدار»؛ ریسک باقی‌ماندهٔ واقعی (لاگ/Shutdown/Upgrade) |
| ۲ | **فاز ۴** (اگر مالک موازی‌کاری بخواهد) | تنها فازِ بدون تلاقی؛ خروجی آن (Artifact ویندوزی) پیش‌نیاز واقعی فاز ۵ است |
| ۳ | **فاز ۳** | باید بعد از تثبیت D-135 و بعد از بررسی مجدد main در برابر تغییرات Cloud باشد |
| ۴ | **فاز ۵** | تابع ۲+۳+۴ و نیازمند دسترسی میزبان واقعی |

**پیشنهاد مشخص:** اگر مالک تأیید کند، فاز ۲ و فاز ۴ می‌توانند به‌ترتیب PRهای مستقل و پشت‌سرهم (نه موازی روی یک شاخه) اجرا شوند؛ فاز ۳ پس از Merge #891؛ فاز ۵ در پایان.

---

## ۵) محدوده، وابستگی، ریسک و معیار پذیرش هر فاز

### فاز ۲ — تکمیل Windows Service

- **محدوده:** (۱) ثبت Provider لاگ مناسب سرویس (Event Log) با سطح‌بندی و **بدون هیچ Secret**؛ (۲) `HostOptions.ShutdownTimeout` صریح و قابل پیکربندی + لاگ رویدادهای `Started`/`Stopping`/`Stopped`؛ (۳) چرخهٔ استقرار/ارتقا در اسکریپت: توقف کنترل‌شده → جایگزینی فایل → شروع → بررسی سلامت، با جلوگیری از سرویس تکراری؛ (۴) `-Verify` گسترده (وضعیت سرویس، ACL، Health، لاگ)؛ (۵) تست‌های Lifecycle/تنظیمات.
- **خارج از محدوده:** هر تغییر در `Schema/**`، Migrationها، سیاست D-129/D-135، هویت سرویس واقعی (نیازمند میزبان).
- **وابستگی:** Merge #891 (یا ردپای یک‌خطی در `Program.cs`)؛ افزودن `Microsoft.Extensions.Logging.EventLog` به `Directory.Packages.props`.
- **ریسک‌ها:** (الف) ثبت لاگ پرحجم/دارای دادهٔ حساس → باید همان سیاست `VendorLoggingPrivacy` حفظ شود و هیچ Connection String/Token لاگ نشود؛ (ب) کوتاه‌بودن `ShutdownTimeout` در حین Migration → فقط مستند/پیکربندی می‌شود، رفتار Migration تغییر نمی‌کند؛ (پ) تعارض متنی `Program.cs` با #891؛ (ت) رفتار واقعی SCM فقط روی ویندوز قابل اثبات است.
- **معیار پذیرش:** تست‌های تنظیمات/لاگ سبز؛ `Deploy-VendorHost.ps1` با `-WhatIfPlan` بدون خطا Parse شود و گام‌های Upgrade بدون کپی مخرب طراحی شده باشد؛ Zero-secret در لاگ اثبات‌شده با تست؛ Runbook سرویس به‌روز؛ CI سبز؛ **نصب واقعی = Pending Operational Verification**.

### فاز ۳ — جداسازی محیط‌ها

- **محدوده:** گاردهای محیطی برای Staging هم اعمال شوند (`AllowedHosts` بدون `*`، `DataProtection:KeysDirectory` مطلق، دامنهٔ Passkey)؛ HSTS/HTTPS صریح یا Fail-Closed در Staging/Production؛ اعتبارسنجی Startup با پیام‌های اقدام‌پذیر و بدون افشا؛ انتخاب محیط در اسکریپت (به‌جای `Production` hard-code)؛ تست‌های منفی برای هر گارد.
- **خارج از محدوده:** تغییر پیش‌فرض‌های `SchemaUpdate:Mode` (D-129/D-135)، تصمیم Backup، تغییر Migration.
- **وابستگی:** Merge #891؛ بررسی مجدد main در برابر تغییرات Cloud (بند ۳.۳).
- **ریسک‌ها:** (الف) سخت‌گیری بیش از حد می‌تواند استقرار موجود Staging را بشکند → باید با تنظیم صریح قابل رفع و مستند باشد؛ (ب) تلاقی تصمیم با D-135؛ (پ) خطر «کپی‌کردن» کلیدهای Cloud به Vendor.
- **معیار پذیرش:** تست‌های Configuration (Staging ناقص → Startup Fail با پیام روشن؛ Staging کامل → بالا می‌آید)؛ هیچ پیش‌فرض ناامن (رمز/کلید پیش‌فرض، Signer نرم‌افزاری fallback) وجود ندارد؛ `Secret Scan` سبز؛ Runbook با جدول «متغیر لازم به‌ازای محیط».

### فاز ۴ — بستهٔ انتشار مستقل Vendor

- **محدوده:** Publish ویندوزی (`-r win-x64`، Framework-Dependent یا Self-Contained با تصمیم مستند)؛ **Manifest** فایل‌ها؛ **Allow-list مستقل Vendor** (جدا از G2 مشتری) با رد `Vendor.*` غیرمجاز و افزودنی‌های ناشناخته؛ گارد نشت Private Key/Secret در محتوای واقعی Artifact؛ تست اجرای Artifact در محیط پاک (Linux/Windows runner)؛ راهنمای نصب/ارتقا/Rollback بسته.
- **خارج از محدوده:** تغییر `scripts/lib/publish-assembly-allowlist.txt` (گارد Customer)، هر تغییر در گارد G2.
- **وابستگی:** صفر با #891 و Cloud.
- **ریسک‌ها:** (الف) Allow-list بیش‌ازحد سخت → شکست انتشارهای مشروع؛ راه‌حل: Manifest تولیدشده + بازبینی مالک؛ (ب) حجم/نوع Publish (Self-Contained) تصمیم مالک است؛ (پ) گارد جدید نباید جای گارد Customer را بگیرد.
- **معیار پذیرش:** Artifact ویندوزی ساخته و محتوایش با Manifest تطبیق داده شود؛ تست منفی (افزودن DLL ناشناخته/فایل کلید → گارد Fail)؛ اجرای Artifact در محیط پاک با `/health/live` 200 و صفحهٔ ورود؛ مستندات نصب/ارتقا/Rollback.

### فاز ۵ — استقرار آزمایشی و Runbook

- **محدوده:** دستور گام‌به‌گام: نصب، ساخت/تخصیص هویت سرویس، SQL grants (Runtime و Migration جدا)، Certificate/HTTPS، Firewall، اجرای Migration با هویت مناسب، اجرای Host، Health، Stop/Start/Restart، Log/Diagnostics، Backup/Restore، Upgrade/Rollback، Recovery.
- **وابستگی:** فاز ۲ و ۴ (خروجی واقعی) + دسترسی میزبان واقعی.
- **ریسک‌ها:** نبود Windows Server → هیچ ادعای اجرا؛ خطر «تست شبیه‌سازی‌شده به‌جای واقعی».
- **معیار پذیرش:** Runbook قابل اجرا و بدون مرحلهٔ مفقود؛ هر گام دارای شاهد مورد انتظار؛ موارد اجرانشده صریحاً `Pending Operational Verification`.

---

## ۶) فهرست انجماد (چیزی که در فازهای ۲..۵ تغییر نمی‌کند)

- `Vendor/Vendor.Persistence/**` — `VendorDbContext`، `Migrations/**`، `VendorDbContextModelSnapshot.cs`
- `Vendor/Vendor.Host/Schema/**` — `VendorSchemaService`، `VendorSchemaEndpoints` (Runner/محافظ)، `VendorMigrationTarget`، `VendorSchemaUpdateOptions`
- هر Migration، Startup Migration، Migration Runner، Connection String Factory، Catalog/Identity Schema
- `Server/**`، `Customer/**`، `Licensing.Contracts/**`
- `scripts/lib/publish-assembly-allowlist.txt`، `scripts/lib/publish-output.sh`، `scripts/publish.sh|ps1` (گارد Customer)
- فایل‌ها/شاخه‌های متعلق به Cloud و Agentهای دیگر (از جمله `fix/vendor-totp-schema-signin` = PR #891)

---

## ۷) موارد Pending Operational Verification (هیچ‌کدام در این مرحله تغییر وضعیت نمی‌دهند)

1. نصب واقعی سرویس `Farano Vendor` روی Windows Server و رفتار SCM (Start/Stop/Restart/Recovery).
2. اجرای واقعی Visual Studio 2026 + SQL Server + Credential Manager روی دستگاه مالک.
3. اعمال Migration با هویت DDL جدا (`VendorMigrationDb`) روی دیتابیس هدف؛ رفتار چندنمونه‌ای.
4. Certificate/HTTPS واقعی، SNI binding و Firewall روی میزبان هدف.
5. Backup/Restore و Drill واقعی؛ ارتقا و Rollback روی نسخهٔ قبلی.
6. Key Ceremony واقعی CNG و ACL/Trust روی میزبان هدف (#236/D-107).
7. آزمون دو میزبان/دو OS برای چرخهٔ لایسنس در Staging (#235).

---

## ۸) جمع‌بندی و پیشنهاد مرحله بعد

- PR #890 با موفقیت Merge شد؛ مبنای کار `main@2ec1eba` است.
- بخش عمدهٔ شکاف‌های فازهای ۲..۵ **در کد اثبات‌شدنی** است (لاگ سرویس، Shutdown، چرخهٔ Upgrade، گارد Staging، Artifact ویندوزی و Allow-list مستقل)، و بخش دیگر **فقط با میزبان واقعی** قابل بستن است.
- وابستگی به کار Cloud در «Database Auto Upgrade» **کدی نیست**؛ فقط هم‌فایلی در بسته‌های مرکزی/اسناد و خطر معنایی، با قواعد روشن در بند ۳.
- **تنها وابستگی واقعی و بازِ این مأموریت، PR #891 است** (ناحیهٔ `Program.cs` و تصمیم D-135)؛ پیشنهاد می‌شود فاز ۲ پس از Merge آن آغاز شود.

**پیشنهاد مرحله بعد (فقط همین یک مورد):** پس از تأیید مالک و Merge شدن #891، فاز ۲ با عنوان `fix(vendor): complete Windows service lifecycle` و محدودهٔ بند ۵ آغاز شود؛ اگر مالک ترجیح می‌دهد بدون انتظار پیش برویم، تنها گزینهٔ بدون تداخل، فاز ۴ است.

> این سند فقط تحلیل است. هیچ فایل کد، Schema، Migration یا فایل متعلق به Agent/Cloud دیگری تغییر نکرده و PR جدیدی باز نشده است.
