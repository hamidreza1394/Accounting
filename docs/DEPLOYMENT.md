# راهنمای استقرار Production

این سند تنظیماتی را که پیش از استقرار واقعی **باید** برای هر محیط تعیین شوند جمع می‌کند. مقادیر نمونه (`accounting.example.com`، `10.0.0.5`) فقط مثال هستند و تنظیم نهایی محسوب نمی‌شوند؛ پرسش‌های باز در پایان سند آمده‌اند.

## ۱. انتشار
```bash
scripts/publish.sh /srv/faranou/release-2026-10-20        # Linux
scripts/smoke-published-app.sh /srv/faranou/release-2026-10-20   # اختیاری: آزمون HTTP خروجی
```
```powershell
pwsh scripts/publish.ps1 -Output D:\Deploy\Faranou\release-2026-10-20   # Windows
```
- **بستهٔ مشتری (D-166):** کلیدهای عمومی فروشنده را با `--vendor-trust-file <public-keys.json>` (در PowerShell: `-VendorTrustFile`) همراه بسته کنید؛ بدون آن نصب تازه فقط با پیکربندی دستی کلیدها فعال می‌شود. هر بستهٔ ارتقا باید همهٔ kidهای قبلی را با همان مقدار داشته باشد.
- ترتیب ثابت: `npm ci` ← typecheck و تست کلاینت ← `npm run build` ← بررسی آفلاین ← `dotnet publish` (net10.0، Release) ← بررسی خروجی (`wwwroot/app/index.html`، JS، CSS، فونت و تصاویر).
- **محافظ پوشه خروجی:** مسیر پیش از هر حذف به مسیر مطلق و canonical تبدیل می‌شود. اسکریپت این مسیرها را رد می‌کند و چیزی حذف نمی‌کند: ریشه فایل‌سیستم/درایو، ریشه مخزن، پوشه خانه، پوشه جاری یا هر والد آن‌ها، هر مسیر داخل مخزن به‌جز `artifacts/<name>`، پیوند نمادین (یا مسیری زیر آن)، فایل، و پوشه غیرخالی که نشانگر `.faranou-publish-output` انتشار قبلی را ندارد. پیش‌فرض (`artifacts/publish`) همچنان کار می‌کند. Bash و PowerShell قواعد یکسان دارند و هر دو در CI تست می‌شوند (PowerShell روی Windows واقعی و روی Linux).

## ۲. `AllowedHosts`
- مقدار `*` در `appsettings.json` فقط برای توسعه مناسب است. در Production نام میزبان(های) واقعی را تنظیم کنید:
  - متغیر محیطی: `AllowedHosts=accounting.example.com` (چند نام با `;`)
  - یا `appsettings.Production.json`.
- درخواستی با سرآیند `Host` دیگر پاسخ 400 می‌گیرد (تست Integration). اگر `*` بماند، در شروع برنامه هشدار ثبت می‌شود.

## ۳. Reverse Proxy (`ReverseProxy`)
- به‌طور پیش‌فرض **به هیچ فرستنده‌ای اعتماد نمی‌شود**، حتی loopback. `X-Forwarded-For` و `X-Forwarded-Proto` نادیده گرفته می‌شوند.
- فقط آدرس یا شبکه Proxyهای واقعی را وارد کنید:
  ```json
  "ReverseProxy": { "KnownProxies": [ "10.0.0.5" ], "KnownNetworks": [ "10.0.1.0/24" ], "ForwardLimit": 1 }
  ```
  متغیر محیطی معادل: `ReverseProxy__KnownProxies__0=10.0.0.5`.
- مقدار نامعتبر (IP یا CIDR غلط، `ForwardLimit < 1`) برنامه را در شروع متوقف می‌کند تا اعتماد بی‌صدا تغییر نکند.
- `X-Forwarded-Host` هرگز پذیرفته نمی‌شود؛ میزبان فقط با `AllowedHosts` کنترل می‌شود.
- **رفتار پشت Proxy مورد اعتماد** (تست‌های `DeploymentConfigurationTests`):
  - آدرس واقعی کلاینت از `X-Forwarded-For` در Rate Limiting، `LoginLogs` و رویدادهای امنیتی استفاده می‌شود.
  - اگر TLS در Proxy خاتمه یابد و `X-Forwarded-Proto: https` برسد، HTTPS Redirection دوباره هدایت نمی‌کند و HSTS ارسال می‌شود. درخواست HTTP خود Proxy همچنان به HTTPS هدایت می‌شود.
  - سرآیند جعلی از فرستنده نامعتبر هیچ اثری ندارد و پارتیشن Rate Limiting جدید هم باز نمی‌کند.
- اگر Proxy وجود ندارد، این بخش را خالی بگذارید. هشدار شروع برنامه فقط یادآوری است.

## ۴. HTTPS و HSTS
- `UseHttpsRedirection` و `UseHsts` بیرون از Development فعال‌اند. HSTS فقط روی پاسخ HTTPS و نه برای `localhost` ارسال می‌شود.
- Cookie احراز هویت در Production فقط `Secure` است؛ دسترسی کاربران باید از HTTPS باشد (مستقیم یا از Proxy مورد اعتماد).

## ۵. چندنمونه‌ای (Scale-out)
برنامه فعلاً برای **یک نمونه** طراحی و تست شده است. پیش از اجرای چند نمونه پشت Load Balancer:
- **Rate Limiting درون‌پردازه‌ای است:** هر نمونه شمارنده خودش را دارد و سقف واقعی تقریباً «سقف × تعداد نمونه‌ها» می‌شود. گزینه‌ها (هر کدام نیازمند ADR):
  1. محدودسازی در لایه Proxy یا Gateway (مثلاً `limit_req` در nginx یا قابلیت WAF) — ساده‌ترین؛
  2. Sticky Session بر اساس IP (دقت محدود)؛
  3. Limiter توزیع‌شده با Store مشترک (مثلاً Redis) — زیرساخت جدید.
  زیرساخت توزیع‌شده‌ای اضافه نشده است.
- **کلیدهای Data Protection باید مشترک باشند،** وگرنه Cookie و توکن Anti-forgery صادرشده در یک نمونه در نمونه دیگر نامعتبر است. با `PersistKeysToFileSystem` روی مسیر مشترک امن یا Store دیگر، همراه با محافظت کلید (مثلاً `ProtectKeysWithCertificate`) تنظیم شود. این تنظیم انجام نشده و برای استقرار تک‌نمونه لازم نیست.

## ۶. حساب زیرساختی (Master) و هش قدیمی
1. روی میزبان برنامه اجرا کنید: `dotnet Server.dll --create-master-credential`. نام کاربری و رمز دو بار پرسیده می‌شود و رمز نمایش داده نمی‌شود. فقط **هش** جدید (PBKDF2/PasswordHasher V3) و کلیدهای تنظیم چاپ می‌شوند. چیزی در Log یا دیسک نوشته نمی‌شود و سرور وب اجرا نمی‌شود.
2. هش را در Secret Store یا متغیر محیطی قرار دهید (`ApplicationSettings__MasterPassword`). آن را در Git یا `appsettings` قرار ندهید.
3. پس از اطمینان از ورود با مقدار جدید، `ApplicationSettings__AllowLegacyMasterPasswordHash=false` را تنظیم کنید. از این لحظه مقدار قدیمی SHA-256، حتی با رمز درست، پذیرفته نمی‌شود.
4. اثر: نشست‌های باز حساب Master در درخواست بعدی پایان می‌یابند (مهر اعتبارنامه عوض می‌شود) و باید دوباره وارد شد.

تا وقتی مقدار پیکربندی‌شده قالب قدیمی دارد، در **همه محیط‌ها** هنگام شروع برنامه هشدار ثبت می‌شود (بدون مقدار). برنامه حذف هش‌های قدیمی کاربران در `docs/SECURITY.md` آمده است.

## ۷. CSP و گزارش نقض
- `SecurityHeaders:EnforceRazorContentSecurityPolicy=true` (پیش‌فرض این نسخه): سیاست سخت‌گیرانه برای صفحات Razor اجباری است. استثنا: `RazorReportOnlyPathPrefixes` (پیش‌فرض `/Admin/PageManager` به‌دلیل TinyMCE).
- `SecurityHeaders:CspReportingEnabled=true` گزارش‌ها را در `POST /csp-report` فعال می‌کند. این Endpoint ناشناس است ولی فقط Media Typeهای گزارش CSP و حداکثر ۸KB را می‌پذیرد، با Rate Limit `CspReport` محدود است، چند فیلد پاک‌سازی‌شده را Log می‌کند و چیزی ذخیره یا بازتاب نمی‌دهد. پیش‌فرض خاموش است. برای فعال‌سازی، حجم Log و هشدارها را در نظر بگیرید.

## ۸. سایر تنظیمات
- `ConnectionStrings__ConnectionString`: از Secret Store یا Environment (بر فایل محلی مقدم است؛ بخش ۹).
- Migration: بخش ۸.۱.
- `RateLimiting:*`: سقف‌ها به ازای هر نمونه هستند (بخش ۵).

## ۸.۱. ارتقای دیتابیس هنگام نصب و به‌روزرسانی (D-136)
Migrationها داخل بستهٔ Publish هستند. **Customer** در Production هنگام شروع هیچ DDL اجرا نمی‌کند و تا Schema سازگار نشود `503` می‌دهد (`GET /health/schema`). **Vendor** تابع D-129 است: مقدار `SchemaUpdate:Mode` (در نبود تنظیم، `Auto`) تعیین می‌کند هنگام شروع Migrationهای افزایشی اعمال شوند یا نه؛ پیش از فعال‌سازی نسخهٔ جدید از مسیر رسمی زیر استفاده کنید تا تصمیم Backup پیش از تغییر گرفته شود.

مسیر رسمی (PowerShell، از پوشهٔ بستهٔ جدید):
```powershell
.\Update-FaranoInstallation.ps1 -Product Customer -PackageDirectory D:\release\farano -InstallDirectory 'C:\Farano\app' -ServiceName 'Farano Customer' -DatabaseServer 'SQL01' -DatabaseName 'Farano' -BackupTo 'D:\Backup\farano-before-upgrade.bak'
.\Update-FaranoInstallation.ps1 -Product Vendor -PackageDirectory D:\release\vendor -InstallDirectory 'C:\Farano\vendor' -ServiceName 'Farano Vendor' -DatabaseServer 'SQL01' -DatabaseName 'FaranoVendor' -BackupTo 'D:\Backup\vendor-before-upgrade.bak'
```
`-DatabaseServer` و `-DatabaseName` باید عیناً مانند Connection String نصب باشند؛ فرمان مقصد دیگر را رد می‌کند (کد ۵). `-ServiceName` یا `-NoServiceControl` (پس از توقف دستی همهٔ نمونه‌ها، مانند IIS) الزامی است. `web.config` بسته جایگزین می‌شود و تغییرات خود را باید از پوشهٔ قبلی برگردانید. Updater پشتیبانی کامل IIS (`app_offline.htm`) ندارد. نصب اول Vendor روی دیتابیس خالی: `-InitializeEmpty`. اگر خود Backup گرفته و راستی‌آزمایی کرده‌اید: `-BackupConfirmed`. مسیر Backup روی SQL Server است و فایل موجود بازنویسی نمی‌شود.

فرمان مستقیم: `dotnet Server.dll --schema-status`، `dotnet Server.dll --upgrade [--backup-to=… | --backup-confirmed] [--include-trade]`؛ Vendor: `database-status`، `upgrade-database [… ] [--initialize-empty]` (در Production به `FARANO_VENDOR_DataProtection__KeysDirectory` نیز نیاز دارد).

| کد خروج | معنا | دیتابیس تغییر کرده؟ |
|---|---|---|
| 0 | موفق / به‌روز | — |
| 1 | شکست | ممکن است؛ سرویس را فعال نکنید |
| 5 | دیتابیس رد شد | خیر |
| 6 | تصمیم Backup داده نشد | خیر |
| 7 | Backup ناموفق | خیر |
| 8 | اتصال Migration به همان دیتابیس اثبات نشد (Customer) | خیر |
| 9 | دیتابیس/تنظیم در دسترس نیست | خیر |
| 10 | ارتقا لازم است (`status`) | خیر |
| 11 | Vendor: Migration نیازمند بازبینی دستی | خیر |

سایر کدهای غیرصفر Customer (۱ تا ۴) را «ممکن است تغییر کرده باشد» بگیرید.

**خروجی فرمان‌های ارتقا (Customer و Vendor):** هر شکست فرمان ارتقای دیتابیس یک «بلوک شکست» چاپ می‌کند: کد پایدار snake_case (از کاتالوگ خطای مشترک، مثلاً `migration_locked`، `backup_required`، `schema_update_required`)، پیام فارسی ثابت کاربر، «اقدام پیشنهادی» فارسی ثابت و شناسهٔ پیگیری ۳۲-hex تولید‌شده توسط سرور. بدنهٔ گزارش هرگز متن استثنا، رشته اتصال یا رمز را نمی‌نویسد؛ لاگ نیز فقط یک خطی با `FailureId`، کد و مرحلهٔ شکست (بدون متن استثنا یا جزئیات) می‌نویسد. «اقدام پیشنهادی» هرگز حساب Runtime را به `db_owner`/`db_ddladmin` ارتقا نمی‌دهد — ساخت دیتابیس فقط در Setup و با حساب Migration جدا انجام می‌شود.

**هویت‌ها:** حساب Runtime در Customer فقط `db_datareader` و `db_datawriter`. هیچ `suggestedAction` نمایش‌داده‌شده به کاربر — از جمله کدهای کاتالوگ خطا (`database_permission_denied` و نامشابه) — نباید کاربر را به اعطای `db_owner` یا `CREATE DATABASE` به حساب Runtime راهنمایی کند؛ ساخت دیتابیس تازه فقط در Setup و با حساب DBA یا حساب ارتقای (Migration) مستقل انجام می‌شود (بند «افزودن خطای جدید» در `docs/ERROR_HANDLING.md`). در Vendor علاوه بر آن جدول ممیزی باید فقط‌افزودنی بماند (`SELECT` و `INSERT` روی `VendorAuditEvents`): نقش `VendorAuditAppendOnly` با `scripts/sql/vendor-audit-runtime-permissions.sql` اعمال شود (`runbooks/vendor-audit-checkpoint-recovery.md`)؛ `db_datawriter` به‌تنهایی کافی نیست. حساب ارتقا (`ConnectionStrings__MigrationConnectionString`؛ Vendor: `FARANO_VENDOR_ConnectionStrings__VendorMigrationDb`) `db_ddladmin`، `db_datareader`، `db_datawriter`، `db_backupoperator` و فقط در محیط اجرای Updater. ساخت دیتابیس تازه مجوز `CREATE DATABASE` یا ساخت قبلی دیتابیس خالی توسط DBA می‌خواهد.

**تنظیمات:** Updater با حساب اپراتور اجرا می‌شود؛ فایل محلی تنظیمات وابسته به حساب است. اتصال را در `appsettings.Production.json` (که حفظ می‌شود)، Environment، یا با `Farano__Settings__Directory` و حساب سازگار بدهید.

**نصب اول Customer با حساب ارتقای جدا:** DBA باید ابتدا دیتابیس خالی را بسازد؛ در غیر این صورت کد ۸ برمی‌گردد.

**دروازه:** دیتابیسی که پاسخ می‌دهد ولی Schema آن خوانده نمی‌شود (مثلاً هنگام ارتقا) `503`/`unverified` می‌دهد؛ وضعیت سازگار هر ۳۰ ثانیه دوباره خوانده می‌شود. با وجود این، همهٔ نمونه‌ها را پیش از ارتقا متوقف کنید.

**محدودیت Backup در Vendor:** پیش از قفل Migration گرفته می‌شود؛ هنگام ارتقا نویسندهٔ دیگری فعال نباشد.

**پس از شکست:** نسخهٔ جدید فعال نمی‌شود. یا علت را رفع و دوباره اجرا کنید، یا Backup را Restore و نسخهٔ قبلی را راه بیندازید. Restore خودکار نیست.

**قفل و اجرای هم‌زمان:** Updater پیش از هر تغییری فایل `<InstallDirectory>.update-lock` را انحصاری می‌سازد (`CreateNew`)، تا پایان ارتقای دیتابیس **و** فعال‌سازی نسخه نگه می‌دارد و در پایان همان اجرا آزاد می‌کند. اجرای دوم با پیام روشن رد می‌شود و هیچ فایل، سرویس یا قفلِ اجرای دیگر را تغییر نمی‌دهد؛ پاک‌سازی staging و lock هم فقط متعلق به همان اجراست.

**دادهٔ اپراتور داخل `wwwroot`:** Updater فایل‌های اپراتور (آپلودها، فایل‌های تولیدشده و پوشه‌های خالی) را با مقایسه با Manifest بستهٔ نصب‌شده (`<InstallDirectory>.package-manifest.json`، شامل sha256 هر فایل بسته) شناسایی و به نسخهٔ جدید منتقل می‌کند. قواعد: فایل بسته همیشه برنده است؛ فایل بسته‌ای که اپراتور تغییر داده گزارش می‌شود و نسخهٔ بسته جایگزین آن می‌شود؛ فایل بازنشسته‌شدهٔ بستهٔ قبلی بازنمی‌گردد؛ پوشهٔ قبلی (`<InstallDirectory>.previous-<timestamp>`) هرگز حذف نمی‌شود. اگر Manifest در دسترس نباشد، هر فایلی که بستهٔ جدید ندارد «دادهٔ اپراتور» شمرده و منتقل می‌شود (محافظه‌کارانه و بدون حذف).

**در شکست:** نسخهٔ جدید فعال نمی‌شود. اگر فایل اجرایی Runtime اصلاً اجرا نشود، یا فرمان با کدی برگردد که «بدون تغییر دیتابیس» را تضمین می‌کند (Customer: ۳ و ۵ تا ۹؛ Vendor: ۲، ۵ تا ۷، ۹ و ۱۱)، نسخهٔ قبلی دوباره شروع می‌شود و staging و قفل پاک می‌شوند؛ در هر شکست دیگر، سرویس عمداً متوقف می‌ماند و پیام خروجی دستور دقیق `Start-Service -Name '<ServiceName>'` را برای **پس از تلاش موفق** چاپ می‌کند.

**شناسهٔ پیگیری هر اجرا (Correlation ID):** Updater در ابتدای هر اجرا یک شناسهٔ ۳۲-کاراکتری از هگزادسیمال (32 lowercase hex characters) تولید می‌کند و در **هر مسیر شکست** — اعتبارسنجی `-ServiceName`/`-NoServiceControl`، عدم وجود EntryPoint، تداخل پوشهٔ بسته و نصب، پوشهٔ نصب نامعتبر، قفل گیرگرفته یا قابل بازنشسته شدن، اجرای Command، شکست staging/swap، یا `dotnet` غیرقابل اجرا — پیش از توقف یا خروج، «TrackingId: <شناسهٔ ۳۲-hex>» چاپ می‌کند. این شناسه فقط برای گزارش‌دهی به پشتیبانی و ارجاع خطا است؛ هرگز در Manifest بسته (`<InstallDirectory>.package-manifest.json`) یا قفل (`<InstallDirectory>.update-lock`) نوشته نمی‌شود و هیچ دادهٔ تشخیصی دیگری را معادل خود نمی‌کند.

**مجوزهای Windows:** قواعد دسترسی صریح (و قطع وراثت) پوشهٔ نصب، `appsettings.Production.json` و پوشه‌های `wwwroot` روی نسخهٔ جدید اعمال می‌شود. **محدودیت Manifest:** در نخستین ارتقای نصبی که Manifest ندارد، فایل‌های بازنشستهٔ بستهٔ قبلی (از جمله Bundleهای قدیمی) نیز منتقل می‌شوند و باقی می‌مانند؛ پس از آن ارتقا فهرست هشدار/انتقال را بازبینی کنید. حساب ارتقای Schema را فقط به‌صورت Environment حساب اجراکنندهٔ Updater بدهید، نه در فایل تنظیمات.

**هنوز موجود نیست:** نصاب MSI و ثبت اولیهٔ سرویس Customer، بررسی سلامت پس از شروع در Updater، Restore/`RESTORE VERIFYONLY` خودکار، شاهد اجرای Updater روی سرویس واقعی Windows.

**ارتقای مالکیت داده‌های Trade (D-140، Migration `20261208155008_SeparateTenantAndCompanyOwnership`):** اگر جدول‌های Trade داده دارند، هر شرکتِ صاحب داده باید `Companies.TenantId` داشته باشد؛ وگرنه Migration پیش از هر تغییر Schema یا داده با خطای ۵۱۲۰۰ تا ۵۱۲۰۳ متوقف می‌شود (مثلاً ۵۱۲۰۲: شرکت بدون Tenant). نگاشت Tenant فقط با Manifest بازبینی‌شدهٔ D-092 انجام می‌شود: `dotnet Server.dll --backfill-tenants --manifest <path>` (اجرای آزمایشی)، سپس با `--apply` و `--expected-sha256`. روی دیتابیس مشتری، پیش از اجرا Backup معتبر، Restore آزموده‌شده، ثبت خروجی Query پیش‌بررسی زیر و مجوز جداگانهٔ مالک لازم است.

### پیش‌بررسی و بازیابی Migration `20261208155008` (D-140)
Query فقط‌خواندنی زیر معادل پیش‌بررسی Migration است و پیش از ارتقا اجرا و خروجی آن ثبت می‌شود (اگر `dbo.Companies.TenantId` وجود ندارد، خود Query خطا می‌دهد؛ معادل ۵۱۲۰۰). خروجی خالی یعنی مانعی نیست.

```sql
SELECT s.Source, s.CompanyId,
       CASE WHEN c.Id IS NULL THEN '51201/51203 unknown company'
            WHEN c.TenantId IS NULL THEN '51202/51203 company without tenant'
            ELSE '51203 tenant mismatch' END AS Problem,
       COUNT(*) AS [RowCount]
FROM (SELECT 'Parties' AS Source, TenantId AS CompanyId, CAST(NULL AS uniqueidentifier) AS TenantId FROM trade.Parties
      UNION ALL SELECT 'Products', TenantId, NULL FROM trade.Products
      UNION ALL SELECT 'PartyRoleAssignments', TenantId, NULL FROM trade.PartyRoleAssignments
      UNION ALL SELECT 'ImportCases', CompanyId, TenantId FROM trade.ImportCases
      UNION ALL SELECT 'TradeBusinessProfileVersions', CompanyId, TenantId FROM trade.TradeBusinessProfileVersions) AS s
LEFT JOIN dbo.Companies AS c ON c.Id = s.CompanyId
WHERE c.Id IS NULL OR c.TenantId IS NULL OR (s.TenantId IS NOT NULL AND s.TenantId <> c.TenantId)
GROUP BY s.Source, s.CompanyId, c.Id, c.TenantId;
```

- **۵۱۲۰۳ که پس از `--backfill-tenants` باقی بماند:** پرونده یا پروفایل پیش از D-140 با Fallback (`TenantId = CompanyId`) نوشته شده است و Backfill به جدول‌های Trade دست نمی‌زند. در Development دیتابیس از نو ساخته یا از نسخهٔ سالم Restore شود. برای دادهٔ مشتری اصلاح جداگانه با Issue و تأیید صریح مالک لازم است. `TenantId` را برای دورزدن خطا برابر `CompanyId` نگیرید.
- **اثر شکست:** تا ارتقای Trade موفق نشود، دروازهٔ Schema نسخهٔ جدید کل برنامه (از جمله Core) را می‌بندد. این تغییر Migration تازهٔ Core ندارد، پس بازگرداندن Binary قبلی راه بازگشت است.
- مسیر پشتیبانی‌شده `--upgrade` است. اجرای دستی SQL script آزموده نشده و دست‌کم باید در اولین خطا متوقف شود (`sqlcmd -b`).
- شرکتِ بدون Tenant در Trade پاسخ `409 trade_context_required` می‌گیرد، حتی در نصب تازه؛ پیش از فعال‌کردن Trade نگاشت Tenant انجام شود.
- `Companies.TenantId` شرکتی که دادهٔ Trade دارد نباید تغییر کند، مگر با اصلاح دادهٔ جداگانه و تأییدشده.

## ۹. محل نگهداری تنظیمات اتصال پایگاه داده (فرانو)
وضعیت: `Implemented` در شاخه `feature/database-setup-redesign` (ادغام‌نشده)، D-036 `NeedsApproval`؛ **اجرا نشده روی Windows (DPAPI، Windows Service، IIS، UNC، `HardenWindowsAcl`)**؛ روی Linux (SDK 10.0.402، SQL Server 2022 واقعی) تست و E2E اجرا شده است (`DATABASE_SETUP.md` بخش ۱۲). جزئیات: [`DATABASE_SETUP.md`](DATABASE_SETUP.md).
- اگر `ConnectionStrings__ConnectionString` تعیین شده باشد (ابر/کانتینر/Secret Store)، فایل محلی هرگز ساخته یا خوانده نمی‌شود؛ برای ابر/کانتینر همین روش را بگیرید و فایل محلی پایدار فرض نکنید.
- در غیر این صورت پوشه تنظیمات: `Farano__Settings__Directory` (absolute، بیرون پوشه برنامه) یا `LocalApplicationData/Farano/Settings`. فایل‌ها: `database-connection.json`، `keys/`، `backups/` (۱۰ نسخه آخر)، `migration.json`، `setup-token.txt`، `.lock`. این پوشه با پوشه Publish جدا است و با به‌روزرسانی برنامه پاک نمی‌شود. فایل‌های `.mdf/.ldf` SQL Server را برنامه نمی‌سازد یا حذف نمی‌کند.
- **Windows Service:** با `LocalSystem` پروفایل `systemprofile` به‌کار می‌رود؛ حساب اختصاصی/مجازی ترجیح دارد و مسیر را صریح بدهید. DPAPI وابسته به حساب است؛ تغییر حساب سرویس فایل را `Undecryptable` می‌کند.
- **IIS:** «Load User Profile» را برای App Pool فعال کنید یا Connection String را از Configuration بدهید؛ هویت App Pool باید روی پوشه تنظیمات Write داشته باشد.
- **پوشه اشتراکی سرور مشتری:** UNC در کد پذیرفته می‌شود (بدون هشدار کد)؛ ACL محدود وظیفه اپراتور است. کلیدها فقط روی همان ماشین و همان حساب رمزگشایی می‌شوند.
- **چند نصب زیر یک حساب:** برای هر نصب مسیر جدا با `Farano__Settings__Directory`.
- **ارتقا از TarazAva:** نصب قدیمی فایل `LocalApplicationData/TarazAva/Database/database-settings.json` را دارد؛ شروع جدید آن را فقط می‌خواند و مهاجرت می‌کند (فایل قدیمی دست‌نخورده می‌ماند). وضعیت و تصمیم: `dotnet Server.dll --settings status` و `--settings migrate [--replace-current|--keep-current]`. پیش از ارتقا فایل و پوشه `keys` قدیمی را پشتیبان بگیرید و همان حساب ویندوز قبلی را برای اولین اجرا به‌کار ببرید.
- **فرمان `--settings`:** با همان حساب سرویس اجرا شود؛ `status` ممکن است با چرخش کلید در `keys/` بنویسد. صفحه راه‌اندازی تا پایان Setup/Blocked مسیر پوشه سرور را نشان می‌دهد؛ فقط روی شبکه مورد اعتماد در دسترس بگذارید.
- **Windows:** `HardenWindowsAcl` دسترسی پوشه را به کاربر جاری، SYSTEM و Administrators محدود می‌کند (اجرا نشده؛ شکست = هشدار `WindowsAclNotApplied`).
- **ریسک:** `AddDataProtection` سراسری تنظیم نشده؛ برای چندنمونه بخش ۵ باید جداگانه حل شود.

## ۱۰. دسترسی پوشهٔ فایل‌ها (الزامی)
**دسترسی نوشتن روی پوشهٔ فایل‌ها (`FileStorage:RootPath`) باید فقط برای حساب سرویس اجرای برنامه باشد.** به‌جز `SYSTEM` و `Administrators` (در Linux: `root`) هیچ کاربر یا گروه دیگری نباید بتواند در آن یا زیرپوشه‌هایش بنویسد.

- **دلیل:** برنامه پیوند (symlink/junction) داخل پوشه را دنبال نمی‌کند، ولی بین بررسی مسیر و نوشتن فاصلهٔ کوتاهی هست (TOCTOU). حسابی که در پوشه دسترسی نوشتن دارد می‌تواند از آن سوءاستفاده کند. مالک پروژه در 2026-12-29 این ریسک باقی‌مانده را با همین شرط پذیرفت (PR #1067).
- **Windows با مسیر پیش‌فرض:** پوشه زیر `DataPath` نصاب است و `Install-FaranouCustomer.ps1` دسترسی آن درخت را به `SYSTEM`، `Administrators` و حساب سرویس محدود می‌کند. بررسی: `icacls "<پوشه>"`.
- **مسیر سفارشی، IIS یا UNC:** نصاب آن را تنظیم نمی‌کند؛ اپراتور باید همین محدودیت را اعمال کند.
- **Linux:** مالک پوشه حساب سرویس باشد و `chmod 700`.

## پرسش‌های باز (نیازمند تصمیم مسئول)
1. نام دامنه نهایی (برای `AllowedHosts`) و اینکه آیا چند نام لازم است.
2. وجود Reverse Proxy یا Load Balancer، آدرس و شبکه آن، و محل خاتمه TLS.
3. تعداد نمونه‌های برنامه (برای Rate Limiting و کلیدهای Data Protection).
4. سیستم‌عامل و میزبان (IIS، Windows Service، Linux/systemd، Container) و محل امن کلیدهای Data Protection.
5. فعال‌سازی گزارش CSP و مقصد Logها.
6. زمان‌بندی کنارگذاشتن هش‌های SHA-256 کاربران (پیشنهاد ۹۰ روز) و Master.


## استقرار تجاری و لایسنس (طرح؛ `NotImplemented`) — 2026-10-21
- دو مدل استقرار: ابری (در اختیار فروشنده) و نصب اختصاصی (ممکن است کاملاً آفلاین) — D-021. فعلاً هیچ مکانیزم لایسنس در برنامه یا بسته Publish نیست.
- سامانه فروشنده و سرویس صدور هرگز در بسته مشتری منتشر نمی‌شوند؛ کلید خصوصی صدور در Secret Store/HSM فروشنده است.
- نصب‌های دارای Activation قدیمی: Middleware از 2026-10-17 غیرفعال (کد مرده)؛ وجود چنین نصب Productionی **نامشخص** است (D-028).
- مسیر پشتیبان/بازیابی نصب اختصاصی باید کلید نصب و لایسنس‌های واردشده را شامل شود (D-027).
- دامنه، Proxy و تعداد نمونه Production همچنان تعیین‌نشده‌اند (پرسش‌های باز بالا).


## ظرفیت کاربران هم‌زمان و استقرار ابری (Issue #49، 2026-10-22)

- ظرفیت 100 کاربر هم‌زمان هنوز `NotVerified` است؛ تعداد نمونه، منابع میزبان، نسخه/منابع SQL Server و الگوی واقعی بار پیش از تخمین ظرفیت باید مشخص شوند.
- شروع با یک میزبان برنامه و SQL Server مناسب می‌تواند برای staging baseline کافی باشد، اما تصمیم نهایی با اندازه‌گیری است. چند نمونه Web بدون بررسی state و خرابی مشترک، تضمین دسترس‌پذیری نیست.
- تنظیمات `RateLimiting:*` فعلی به‌ازای هر نمونه‌اند. هنگام scale-out اثر تجمعی آن‌ها باید محاسبه شود؛ تغییر به limiter توزیع‌شده فقط با نیاز و طراحی امنیتی روشن.
- برای چند نمونه، Data Protection keys باید در محل امن مشترک و پایدار مدیریت شوند؛ Cookie/session، فایل‌های موقت، health/readiness، graceful shutdown، reverse proxy و TLS termination را قبل از rollout بررسی کنید.
- اجرای load/stress/soak فقط در محیط مجاز و ایزوله، با داده مصنوعی، سقف هزینه و شرط توقف. هرگز آزمون سنگین را روی Production بدون تأیید صریح اجرا نکنید.
- جزئیات معیارهای بار و گزارش نتایج: `docs/CLOUD_CONCURRENCY_READINESS.md`.


## Vendor license-envelope public trust configuration (D-054)

The Vendor host verifies license envelopes before using their entitlements for provisioning. Configure public verification keys separately from the external private signing provider:

```json
{
  "Licensing": {
    "TrustedSigningKeys": {
      "license-key-2026-01": {
        "PublicKeySubjectPublicKeyInfoBase64": "<ECDSA-P256-SPKI-public-key-base64>",
        "Revoked": false
      }
    }
  }
}
```

- The example is a shape only; never commit production key material to the repository.
- Supply this configuration through the deployment's protected configuration provider. Do not place private key material in this section.
- An empty trust set, unknown key ID, revoked key, malformed SPKI or signature mismatch fails closed and makes that license ineligible for new provisioning.
- This trust set is distinct from ProvisioningSigningTrust and ProvisioningAcknowledgementTrust. Each signing boundary has its own key ID and public trust configuration.
- During rotation, deploy the new public key before the external signer begins using its key ID. Retain old public keys for historical envelopes until the approved retirement/revocation date.
- A fully offline customer cannot learn about later Vendor revocation or a newer sequence after a signed provisioning package has already been exported; this limitation is recorded in D-054.


## خطای Vendor —  رفتار استقرار

- **هدرها:** هر پاسخ error از Vendor `X-Correlation-Id`، `Cache-Control: no-store`، و `Pragma: no-cache` را ارسال می‌کند. `Retry-After: 30` فقط برای خطاهای retryable با Status ≥ ۵۰۰ ارسال می‌شود؛ خطاهای غیرقابل‌تکرار هیچ‌وقت آن را نگه نمی‌دارند (این یک سیگنال مؤدبانه به client است، نه یک تایم اوت).
- **هیچ جزئیات استثنایی در پاسخ:** بدنهٔ error همیشه پیام فارسی از کاتالوگ + فیلدهای پایدار است (`title`/`detail`/`errorCode`/`category`/`severity`/`userMessage`/`suggestedAction`/`correlationId`/`isRetryable`/`timestamp`/`source`)؛ نه exception، stack trace، connection string، SQL text، token یا secret. فایل‌های runtime/check در لاگ؛ جزئیات فقط در خطای لاگ (correlation id + Method + exception type + بدون متن exception).
- **حساب runtime غیر Setup/Migration:** Runtime identity هیچ‌وقت db_owner / db_ddladmin / CREATE DATABASE ندارد و به آن ارتقا نمی‌یابد. ساخت/تکمیل دیتابیس فقط با حساب مستقل Setup/Migration (`VendorMigrationDb`) انجام می‌شود. راهنمای 503 `ddl_permission_denied` فقط این تمایز را یادآوری می‌کند.
- **Frontend:** فرم‌ها فقط پیام curated server (userMessage) نمایش می‌دهند؛ correlationId پس از اعتبارسنجی و برای 4xx/5xx نشان داده می‌شود.

### محدودیت‌های `DataPath` در نصاب ویندوز

نصاب مالکیت و مجوزهای کل درخت داده را بازنویسی می‌کند (`icacls /T`)، پس این مسیرها را پیش از هر تغییری رد می‌کند: ریشهٔ درایو یا share، مسیر device، پوشه‌ای که برنامه داخل آن است، خود پوشه‌های مشترک (`Windows`، `Program Files`، `ProgramData`، `Users`، `Public`، پروفایل کاربر) و هر مسیر داخل `Windows`. پوشهٔ اختصاصی زیر آن‌ها (مثل `ProgramData\Faranou\Customer`) مجاز است.

اگر نصبِ موجود از قبل یکی از این چیدمان‌ها را داشته باشد، به‌روزرسانی متوقف می‌شود و چیزی تغییر نمی‌کند. در این حالت دادن `-DataPath` دیگر کافی نیست؛ داده باید با یک رویهٔ جداگانه و بازبینی‌شده منتقل و `Licensing:DataDirectory` اصلاح شود.

محدودیت‌های شناخته‌شده: پوشه‌های مشترک سطح پایین‌تر، اشتراک مدیریتی (`\\host\C$`) و junction در پوشهٔ والد تشخیص داده نمی‌شوند.
