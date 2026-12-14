# تحویل وظیفه — ممیزی مرحله صفر و اجرای مرحله دوم (Database Auto Upgrade) — Issue #768

- **Issue:** #768 (آمادگی استقرار Vendor) — مرحله صفر (ممیزی) + مرحله دوم (ارتقای دیتابیس، D-136)
- **Agent/مسئول:** Arena Agent (نشست `arena/c353c1ae-accounting`)
- **تاریخ:** 2026-12-05
- **شاخه:** `arena/c353c1ae-accounting` (از `main` = `abd9831386992b10f076c1a09663c4caf1dcc743`)
- **PR:** [#896](https://github.com/hamidreza1394/Accounting/pull/896) — مستقل؛ جایگزین PR #894 (که به‌دلیل تعارض مستندات با `main` قابل ادغام نبود). ادغام فقط با اجازهٔ مالک؛ پس از ادغام باید #894 بسته شود.
- **وضعیت:** `Implemented` + `Tested` (آزمون‌های واقعی همین شاخه)؛ اجرای روی **Windows Server واقعی** = `Pending Operational Verification`؛ آمادگی Production ادعا نمی‌شود.

> این سند فقط گزارش و شاهد است. مرجع تصمیم‌ها `docs/DECISIONS.md` (D-136) و مرجع عملیات `docs/DEPLOYMENT.md` §۸.۱ است.

---

## ۱) ممیزی مرحله صفر (وضعیت واقعی `origin/main`)

| مورد | وضعیت واقعی (خوانده‌شده از GitHub/کد، نه از مستندات) |
|---|---|
| `origin/main` | `abd9831386992b10f076c1a09663c4caf1dcc743` — «build(vendor): add secure Windows publish manifest (#893)» |
| PR #889 | `MERGED` در 2026-12-04T18:14:43Z (فرمان‌های عملیاتی، مرحله‌های ۱..۷) |
| PR #891 | `MERGED` در 2026-12-05T09:38:15Z (D-135؛ رفع `Invalid object name 'VendorTotpAuthenticators'`) |
| PR #893 | `MERGED` در 2026-12-05T09:58:51Z (Manifest و گارد مستقل انتشار Vendor) |
| PR #894 | `OPEN` / `CONFLICTING` (`mergeStateStatus=DIRTY`)، head `077d442324a6721286a7e476c8682d6a9aad01d1`، ۵۸ فایل، +۲۸۹۳/−۱۰۴؛ همهٔ ۱۹ بررسی CI آن سبز بود |
| تعارض #894 | فقط `docs/DECISIONS.md` و `docs/WORK_LOG.md` (نه کد). علت: شاخهٔ #894 شاخهٔ #891 را Merge کرده بود، در حالی که #891 با Squash به `main` رسید؛ پس بند D-135 دو بار ظاهر می‌شد |
| وابستگی #894 به #891 | تأیید شد و **برطرف‌شده**: پس از Merge، محتوای TOTP/D-135 عیناً همان `main` است و در Diff نهایی ظاهر نمی‌شود (۲٬۰۵۸ سطر افزوده، نه ۲٬۸۹۳) |
| PR #895 | `OPEN` (`feat/trade-import-case-api-ui`) — خارج از دامنهٔ این مرحله |

### Migrationهای Vendor و Customer (جداگانه)

| Context | Migrationها | آخرین Migration | Snapshot/مدل |
|---|---|---|---|
| Core (Customer) — `Infrastructure/Persistence/Migrations` | ۲۸ | `20261204160000_AddVendorOperationalCommandExecutionAndAck` | کنترل CI: `has-pending-model-changes` (Core) |
| Trade — `Modules/Trade/Trade.Infrastructure/Persistence/Migrations` | ۲ | `20261204055742_AddTradeBusinessProfileAndImportCases` | کنترل CI: مرحلهٔ تازهٔ `has-pending-model-changes (Trade)` که همین PR می‌آورد |
| Vendor — `Vendor/Vendor.Persistence/Migrations` | ۲۰ | `20261204150000_VendorOperationalCommandAcknowledgement` | کنترل CI: `run-vendor-ci-database-checks.sh ef-snapshot` |

- **D-136 هیچ Migration تازه‌ای ندارد** (تأیید با فهرست فایل‌های PR: هیچ مسیری زیر `Migrations/` نیست). هیچ Migration حذف/بازنویسی نشده است.
- Migration Runner موازی ساخته **نشده**: فرمان‌های تازه از `DatabaseMigrationHost` (Customer/Trade) و `VendorSchemaService` (Vendor، D-129) استفاده می‌کنند.
- کنترل مدل بدون Migration: Core از قبل داشت، Trade در همین PR افزوده می‌شود، Vendor از قبل در Vendor CI داشت (بند ۷ D-136 برای هر سه برقرار است).

### وضعیت واقعی قابلیت‌ها (از کد و تست)

| قابلیت | واژگان وضعیت | شاهد واقعی | شکاف |
|---|---|---|---|
| Windows Service | `Implemented` / `OperationalPending` | `Server/Program.cs:45` (`UseWindowsService`, `Farano Customer`)، `Vendor/Vendor.Host/Program.cs:255` (`Farano Vendor`)، `Vendor/deploy/windows/Deploy-VendorHost.ps1` (`sc.exe` create/config/failure) | EventLog Provider بسته نیست (`Directory.Packages.props` فقط `Microsoft.Extensions.Hosting.WindowsServices`)، `HostOptions.ShutdownTimeout` تعیین نشده، هیچ تست Lifecycle سرویس (SCM) وجود ندارد (`tests` هیچ ارجاعی به `ServiceController` ندارد) |
| Publish | `Implemented` / `Tested` (CI) | `scripts/publish.sh` + `scripts/publish.ps1` + گارد G2 Customer؛ `vendor-ci.yml` job `windows-vendor-publish` (Publish واقعی `win-x64` + گارد مستقل + Inventory) | نصب واقعی روی سرور = `OperationalPending`؛ Authenticode امضا نشده |
| Database Auto Upgrade (D-136) | `Implemented` / `Tested` (CI + SQL Server دورریختنی) | `Server/Infrastructure/Hosting/{DatabaseMigrationHost,CustomerDatabaseCommand,CustomerSchema,CustomerSchemaGate}.cs`، `Vendor/Vendor.Host/Schema/VendorDatabaseCommand.cs`، `deploy/Update-FaranoInstallation.ps1`، تست‌های `DatabaseUpgradeSqlServerTests` / `VendorDatabaseCommandTests` / `PendingModelChangesTests` / `scripts/tests/update-installation.tests.ps1` | اجرای Updater روی Windows Service/IIS واقعی، `app_offline.htm`، Restore خودکار و Health-check پس از استارت = `NotImplemented`/`OperationalPending` |
| Provisioning (CompanyReference v5) | `Implemented` (بسته به‌تصمیم) / `NotVerified` | `VendorProvisioningCompanyReferenceGate.CustomerConsumerReady = false` + تست معماری `VendorEntitlementEnforcementGuardTests` | تا اثبات Customer Consumer، عمداً بسته می‌ماند؛ بدون تصمیم مالک تغییر نمی‌کند |

---

## ۲) مرحله دوم — چه چیزی تغییر کرد

### ۲.۱) فرود آوردن D-136 روی `main` بدون بازنویسی کار نویسندهٔ قبلی
- Merge شاخهٔ `feat/database-auto-upgrade` (head `077d4423`) در شاخهٔ این Session.
- تعارض فقط در دو سند: بند تکراری **D-135** حذف شد (چون با #891 در `main` است) و فقط **D-136** نگه داشته شد؛ در `WORK_LOG.md` هر دو ورودی حفظ شد (ورودی‌های `main` + ورودی D-136).
- هیچ کد نویسنده بازنویسی نشد و هیچ فایل خارج از دامنه ویرایش نشد.

### ۲.۲) رفع تعارض واقعی بین #893 (گارد انتشار Vendor) و #894 (اسکریپت Updater در بسته)
D-136 بند ۶ می‌گوید Updater در هر دو بستهٔ Publish باشد؛ `Vendor.Host.csproj` فایل را به خروجی Vendor اضافه می‌کند، اما گارد مستقل #893 هیچ قاعده‌ای برای اسکریپت نداشت (نه `requiredFiles`، نه Allow-list) و هر `*.ps1` تازه می‌توانست بی‌صدا وارد بسته شود.

- `Vendor/deploy/windows/vendor-publish-policy.json`: کلید تازهٔ `allowedDeployScripts` = `["Update-FaranoInstallation.ps1"]`؛ افزودن همان فایل به `requiredFiles`؛ یک `notes` با دلیل.
- `Vendor/deploy/windows/verify_vendor_publish.py`: قاعدهٔ `unlisted_script` — هر `*.ps1/*.psm1/*.psd1/*.bat/*.cmd/*.vbs/*.sh` جز نام دقیق در ریشهٔ بسته رد می‌شود (نسخهٔ تودرتو هم رد می‌شود)؛ محتوای اسکریپت مجاز مثل بقیهٔ فایل‌ها اسکن Secret/PEM می‌شود؛ `allowedDeployScripts` کلید **اجباری** Policy است (Fail-Closed).
- آزمون تازه (۷ مورد): نبودِ اسکریپت، اسکریپت غیرمجاز، نسخهٔ تودرتو، `bat`/`sh` تزریق‌شده، اسکریپت حاوی کلید خصوصی، Policy بدون کلید، و تطابق Policy با فایل واقعی.

### ۲.۳) جلوگیری از «گم شدن بی‌صدا»ی دادهٔ زمان اجرا در Updater
- `deploy/Update-FaranoInstallation.ps1` پیش از این کل پوشه را جابه‌جا می‌کرد و فقط `appsettings.Production.json` را برمی‌گرداند؛ فایل‌هایی که ادمین/برنامه داخل `wwwroot` ساخته بود (مثلاً آپلودهای File Manager) در پوشهٔ `.previous-*` می‌ماندند اما هیچ هشداری داده نمی‌شد.
- اصلاح اولیه فقط هشدار می‌داد؛ رفتار نهایی (بند ۲.۶ و ۲.۷) **انتقال** دادهٔ اپراتور به نسخهٔ جدید است (پوشهٔ قبلی هم حذف نمی‌شود). ۴ بررسی تازه در `scripts/tests/update-installation.tests.ps1`.
- مستندات: `docs/DEPLOYMENT.md` §۸.۱ (بند «فایل‌های زمان اجرا داخل پوشهٔ نصب»).

### ۲.۴) تضمین حضور Updater در بستهٔ هر دو محصول در CI
- `vendor-ci.yml`: در بررسی بستهٔ Vendor روی Linux، `test -s "$out/Update-FaranoInstallation.ps1"` و `grep -q -- '--upgrade'`.
- `dotnet.yml` job `publish`: گام تازهٔ «Check the package ships the official install/upgrade script (D-136)».

### ۲.۵) مستندات
- `docs/VENDOR_PUBLISH_ARTIFACT.md`: فهرست فایل‌های الزامی، قاعدهٔ اسکریپت، شمار آزمون‌ها ۴۱ → ۴۸.
- `docs/DEPLOYMENT.md`، `docs/WORK_LOG.md`، `docs/INDEX.md` و همین سند.

---

## ۲.۶) اصلاح دوم: قرارداد اجرای تک‌مالک، قفل و انتقال دادهٔ اپراتور

پس از افزودن آزمون‌های رفتاری سخت‌گیرانه‌تر (commit `e66ffe89`)، Job `publish-scripts` با ۹ بررسی شکست خورد. علت ریشه‌ای هر مورد:

| بررسی شکست‌خورده | علت ریشه‌ای واقعی | اصلاح |
|---|---|---|
| second update: the upload/empty folder is carried over | Updater هیچ حافظه‌ای از محتوای بستهٔ نصب‌شده نداشت؛ بنابراین نمی‌توانست «دادهٔ اپراتور» را از «فایل بسته» تفکیک کند و فقط `appsettings.Production.json` را برمی‌گرداند | Manifest بستهٔ نصب‌شده (`<InstallDirectory>.package-manifest.json`، sha256 هر فایل) در پایان هر نصب موفق نوشته می‌شود؛ در نصب بعدی فایل‌های خارج از Manifest به نسخهٔ جدید منتقل می‌شوند (به‌همراه پوشه‌های خالی) |
| second update: the changed package file is reported | بدون Manifest، تغییر اپراتور روی فایل بسته قابل تشخیص نبود | مقایسهٔ sha256 فایل موجود با Manifest؛ فایل بسته برنده است و فهرست فایل‌های تغییرکرده گزارش می‌شود |
| second update: a retired package file is not brought back | نبود تفکیک «فایل بستهٔ قبلی» از «دادهٔ اپراتور» | فایل موجود در Manifest که بستهٔ جدید ندارد منتقل نمی‌شود |
| failed upgrade: the operator is told to start the service after a successful retry | پیام شکست فقط «دوباره اجرا کنید» بود و دستور عملی برای سرویس نداشت | پیام شکست (کدهای «ممکن است تغییر کرده باشد») اکنون دستور دقیق `Start-Service -Name '<ServiceName>'` را برای پس از تلاش موفق چاپ می‌کند |
| overlapping run: refused / nothing staged, run or changed | هیچ قفلی وجود نداشت؛ اجرای دوم می‌توانست هم‌زمان staging و سرویس را دست‌کاری کند | قفل انحصاری `<InstallDirectory>.update-lock` با `CreateNew` **پیش از هر تغییر**؛ در صورت وجود، اجرا با پیام روشن رد می‌شود و هیچ فایلی تغییر نمی‌کند |
| lock: held while the database is upgraded / released after activation | قفل وجود نداشت و مفهوم «مالک اجرا» تعریف نشده بود | قفل تا پایان ارتقا **و** فعال‌سازی نگه داشته می‌شود و در `finally` همان اجرا آزاد می‌شود |
| unstartable runtime: no staging folder or lock is left | پرچم `$started` پیش از فراخوانی Runtime ست می‌شد؛ اگر فراخوانی Exception می‌داد، مسیر پاک‌سازی اجرا نمی‌شد و staging/قفل باقی می‌ماند | فراخوانی در `try/catch` جدا؛ «اجرانشده» به‌صورت `$databaseTouched` مدل می‌شود؛ staging و قفل فقط در `finally` همان اجرا و فقط اگر خودش ساخته باشد پاک می‌شوند |

الزامات قراردادی که اکنون رعایت می‌شود: قفل قبل از هر تغییر، آزادسازی در پایان همان اجرا، رد اجرای هم‌زمان بدون دست‌کاری فایل/سرویس/قفل دیگری، فعال‌نشدن نسخهٔ جدید در شکست، بازگشت نسخهٔ قبلی فقط وقتی دیتابیس دست‌نخورده است، و پیام‌های عملیاتی دقیق.

## ۲.۷) بازبینی نهایی و اصلاحات پیش از ادغام (2026-12-05)

بازبینی مستقل فقط‌خواندنی (`security-reviewer` و `code-reviewer`) روی `922d2129..809cfc56`؛ مانع امنیتی نداشت. یافته‌ها و اصلاح‌ها:

- پرانتز جاافتاده در Stub آزمون Vendor (علت شکست `publish-scripts`).
- جابه‌جایی پوشه، قواعد دسترسی صریح Windows را از بین می‌برد (از جمله روی `appsettings.Production.json`)؛ اکنون روی نسخهٔ جدید اعمال می‌شود.
- نصب نخست زیر پوشهٔ والد ناموجود با پیام نادرست «قفل» شکست می‌خورد؛ قفل نیمه‌ساخته و staging نیمه‌کپی پاک می‌شوند.
- وضعیت سرویس زیر قفل خوانده می‌شود؛ شکست توقف سرویس هم به تلاش برای شروع دوباره می‌رسد.
- کد خروج ۳ Customer جزو «بدون تغییر دیتابیس»؛ پیمایش `wwwroot` وارد Link/Junction نمی‌شود و فایل‌های Deduplicated داده حساب می‌شوند؛ فایل اپراتور هم‌نام پوشهٔ بسته داخل آن نوشته نمی‌شود.
- پیام بازیابی شکست جابه‌جایی دقیق‌تر شد و staging در آن مسیر حفظ می‌شود.
- دو اصلاح .NET: فرمان ارتقا بدون خوانده‌شدن Schema با حساب برنامه موفق گزارش نمی‌کند؛ تصمیم Backup زیر قفل Migration دوباره سنجیده می‌شود. فرمان‌های `database-status`/`upgrade-database` Vendor دیتابیس جدیدتر از بسته را رد می‌کنند (دروازهٔ Runtime طبق D-129 تغییر نکرد).

**محدودیت‌های باقی‌مانده:** Windows PowerShell 5.1 آزموده نشده (CI فقط PowerShell 7)؛ در نخستین ارتقای نصب بدون Manifest فایل‌های بازنشسته هم منتقل می‌شوند؛ رقابت دو اجراکننده در تصمیم Backup آزمون مستقیم ندارد.

شواهد اجرای محلی روی `809cfc56`: `dotnet test Template.sln` روی SQL Server دورریختنی ۲۴۵۸ آزمون، ۲۴۴۸ موفق، ۱۰ ردشده، ۰ ناموفق. آزمون‌های Updater محلی اجرا نشد (PowerShell نیست)؛ نتیجهٔ نهایی از CI در توضیح PR ثبت می‌شود.

## ۳) آزمون و شاهد (واقعی، بدون شبیه‌سازی)

| فرمان/آزمون | نتیجهٔ واقعی | محیط |
|---|---|---|
| `python3 -m unittest discover -s Vendor/deploy/windows/tests` | **۴۸/۴۸ موفق** | همین Session (Python 3.11) |
| اسکن واقعی گارد روی `deploy/Update-FaranoInstallation.ps1` | ۰ تخلف (`_scan_file`) | همین Session |
| اعتبارسنجی YAML دو Workflow با پارسر واقعی (`yaml`) | `dotnet.yml` (۷ job) و `vendor-ci.yml` (۴ job) معتبر | همین Session (Node 22) |
| `dotnet build` / `dotnet test` | **اجرا نشد محلی** — SDK دات‌نت در این محیط نیست | شاهد معتبر فقط CI همین PR |
| `scripts/tests/update-installation.tests.ps1` | **اجرا نشد محلی** — PowerShell نیست | گام‌های CI (Linux و Windows) |

> قاعدهٔ مالک: سبز شدن CI به‌تنهایی «آمادگی Production» نیست. بنابراین هیچ قابلیتی در این مرحله `Verified` نشد.

### شاهد CI (اجرای واقعی PR #896 روی `head 057936fa`)

| Workflow | Job | نتیجه |
|---|---|---|
| `dotnet.yml` (run `47508440150`) | `build-and-test` | pass (7m59s) |
| همان | `e2e` | pass (6m38s) — شامل گام واقعی «Install and re-upgrade the published package with the shipped updater» |
| همان | `publish` | pass — شامل گام تازهٔ حضور `Update-FaranoInstallation.ps1` در بستهٔ Customer |
| همان | `publish-windows` / `publish-scripts` / `client` / `secret-scan` | pass |
| `vendor-ci.yml` (run `47508440097`) | `Windows publish artifact and publish guard` | pass — **گارد روی Artifact واقعی `win-x64` با قاعدهٔ تازهٔ `requiredFiles` + `unlisted_script` بسته را پذیرفت** |
| همان | `build-test-package` | pass (۷m۵۰s) — شامل `ef-snapshot` (`has-pending-model-changes` Vendor) و آزمون‌های گارد |
| همان | `Windows signer and setup HTTP matrix tests` / `checkpoint file-lock` (ubuntu و windows) | pass |
| CodeQL (۴ زبان) + Semgrep OSS + Semgrep scan | — | pass |
| CodeRabbit / Greptile | — | skipping (سهمیهٔ رایگان/غیرفعال) — بدون Review Thread |

در زمان گزارش: ۱۹ بررسی موفق، ۰ ناموفق، ۰ Review Thread، `mergeable=MERGEABLE`، `mergeStateStatus=CLEAN`. Downstream سرور واقعی همچنان `Pending Operational Verification` است.

## ۴) امنیت و Migration (بازبینی)

- **دروازهٔ Schema** پیش از License Gate و پیش از Routing است؛ در حالت `Unknown/Unavailable` عبور می‌دهد (Fail-open آگاهانه و مستند در D-136) و در `Empty/UpgradeRequired/NewerThanApplication/Foreign/Unverified` با `503` و پیام فارسی می‌بندد. `/health/schema` فقط شمارنده برمی‌گرداند و هیچ نام Migration/اتصالی افشا نمی‌کند.
- **هویت جدا**: `ConnectionStrings:MigrationConnectionString` / `FARANO_VENDOR_ConnectionStrings__VendorMigrationDb` تنها پس از اثبات رسیدن به همان دیتابیس پذیرفته می‌شود (SERVERPROPERTY + service_broker_guid). Runtime به `db_owner` ارتقا نمی‌یابد. رشتهٔ اتصال هرگز چاپ نمی‌شود (فقط server/database).
- **Backup الزامی** روی دیتابیس دارای داده؛ Backup با `COPY_ONLY, CHECKSUM` و بدون `INIT` (بازنویسی فایل موجود ممنوع).
- **بدون Migration تازه، بدون `EnsureCreated`، بدون DDL در Production هنگام Startup.**
- **گارد انتشار Vendor** تضعیف نشد؛ فقط Policy گسترش یافت و قاعدهٔ سخت‌گیرانه‌تر (اسکریپت) افزوده شد.

## ۵) موارد باقی‌مانده (بدون ادعای آمادگی)

1. اجرای Updater روی **Windows Service واقعی** و IIS (`app_offline.htm` ندارد) = `OperationalPending`.
2. Restore خودکار/`RESTORE VERIFYONLY` و Health-check پس از استارت در Updater = `NotImplemented`.
3. Backup در Vendor **بیرون** قفل Migration گرفته می‌شود؛ در زمان ارتقا باید نویسندهٔ دیگری متوقف باشد.
4. نصاب MSI و ثبت اولیهٔ سرویس Customer = `NotImplemented`.
5. EventLog Provider، `ShutdownTimeout` و تست‌های Lifecycle سرویس = `NotImplemented` (دامنهٔ مرحلهٔ ۲/۳ استقرار).
6. اجرای Migration نیازمند بازبینی (کد ۱۱) هنوز اسکریپت همراه بسته ندارد.
7. `CustomerSchemaGate` در حالت «دیتابیس غیرقابل‌اتصال» عبور می‌دهد؛ پایش این حالت با `/health/schema` و لاگ الزامی است.

## ۶) مرحلهٔ بعد

مرحله سوم (سخت‌سازی محیط/Host: گاردهای محیطی فقط `IsProduction()`، `UseHttpsRedirection`، `ASPNETCORE_ENVIRONMENT` سخت‌کدشده، EventLog و `ShutdownTimeout`) پس از ادغام این PR و با SHA تازهٔ `main` آغاز می‌شود.
