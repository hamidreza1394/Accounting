# بستهٔ انتشار مستقل Vendor (Windows) — ساخت، گارد و نصب

- **Issue مرتبط:** [#768](https://github.com/hamidreza1394/Accounting/issues/768) — فاز ۴
- **دامنه:** فقط بستهٔ **Vendor** (`Vendor.sln`) روی `win-x64`. این سند دربارهٔ بستهٔ مشتری (`Server`) نیست.
- **وضعیت:** `Implemented` (کد گارد + Policy + Job CI)؛ `Tested` با آزمون‌های واحد واقعی گارد (۴۸ آزمون) و Job ویندوزی CI؛ **نصب واقعی روی Windows Server = Pending Operational Verification**.

> **مرز گاردها:** گارد انتشار Customer (`scripts/lib/publish-assembly-allowlist.txt` + `scripts/lib/publish-output.sh`، D-041 G2) و گارد انتشار Vendor (`Vendor/deploy/windows/verify_vendor_publish.py` + `vendor-publish-policy.json`) **دو گارد مستقل** هستند. این سند و این PR هیچ‌کدام از فایل‌های گارد Customer را تغییر نمی‌دهند و گارد Customer جایگزین گارد Vendor نیست.

---

## ۱) بسته چه چیزی باید داشته باشد

| باید موجود باشد | توضیح |
|---|---|
| `Faranou.Vendor.Host.exe` + `Faranou.Vendor.Host.dll` | Entry point و اسمبلی Host (apphost ویندوزی) |
| `Faranou.Vendor.Host.deps.json` / `.runtimeconfig.json` | Graph وابستگی و تنظیمات Runtime — تنها JSON مجاز بسته |
| `Faranou.Vendor.Persistence.dll` | Persistence مستقل Vendor |
| `Faranou.Licensing.Contracts.dll` | تنها قرارداد مشترک مجاز (D-041) |
| `wwwroot/index.html` + `wwwroot/assets/*.js` + `wwwroot/assets/*.css` | UI فارسی/RTL با دارایی محلی |
| `Update-FaranoInstallation.ps1` | تنها اسکریپت مجاز بسته: نصب/ارتقای رسمی (D-136 بند ۶)؛ در `allowedDeployScripts` و `requiredFiles` نام‌برده شده است |
| اسمبلی‌های مجاز دیگر | فقط آن‌هایی که در `allowedAssemblies`/`allowedAssemblyPrefixes` آمده **و** `deps.json` به آن‌ها ارجاع می‌دهد |

## ۲) بسته چه چیزی نباید داشته باشد (همه Fail-Closed)

| ممنوع | نمونه/کد تخلف |
|---|---|
| اسمبلی مشتری یا ماژول‌های آن | `Server.dll`، `Application.dll`، `Domain.dll`، `Trade.*`، `Dtat*` → `denied_assembly` |
| اسمبلی/بستهٔ ناشناس | هر نامی که در Policy نیست → `unlisted_assembly` / `unlisted_dependency` |
| فایل دودویی تزریق‌شده یا تغییرنام‌داده‌شده | هر `*.dll` که `deps.json` به آن ارجاع نمی‌دهد → `unaccounted_assembly` |
| فایل اجرایی اضافه | هر `*.exe` جز Host → `denied_executable` |
| کلید/گواهی خصوصی | `*.pfx`، `*.p12`، `*.key`، `*.pem`، `*.snk` → `denied_extension`؛ **حتی اگر پسوندش عوض شود**: مارکر PEM در محتوای هر فایل (حتی DLL) → `content_private_key` |
| Secret/Connection String | الگوهای PEM، `AccountKey=`، `AKIA…`، `ghp_…`، `Password=`/`Server=…;Database=…` → `content_forbidden` / `content_configuration_secret` |
| نشانهٔ پیکربندی Customer | عبارت `FARANO_CUSTOMER_` یا `DefaultConnection` در هر فایل متنی → `content_forbidden` |
| فایل پیکربندی | `appsettings*.json`، `web.config`، `launchSettings.json`، `*.config` → `denied_json_file` / `denied_file_name` |
| اسکریپت اضافه یا تغییرنام‌داده‌شده | هر `*.ps1`/`*.psm1`/`*.psd1`/`*.bat`/`*.cmd`/`*.vbs`/`*.sh` جز نام‌های `allowedDeployScripts` → `unlisted_script` (نسخهٔ تودرتو هم رد می‌شود) |
| فایل توسعه/سورس | `*.cs`، `*.csproj`، `*.ts`، `*.tsx`، `*.map`، `node_modules/**`، `Properties/**`، `wwwroot` منبع Vite، `*.pdb`، `*.log`، `*.sql`، `*.bak` |
| کتابخانهٔ لینوکس/مک | `*.so`، `*.dylib` (بستهٔ ویندوزی باید فقط ویندوزی باشد) |
| دارایی خارجی در صفحه | `src="https://cdn…"` در HTML → `content_external_asset` |

---

## ۳) ساخت بسته (خروجی ویندوزی)

**نوع انتشار:** Framework-Dependent (`--self-contained false`) — اندازهٔ کوچک‌تر و وصله‌شدن Runtime توسط سیستم‌عامل. پیش‌نیاز میزبان: **ASP.NET Core Runtime 10 (Hosting Bundle)**. اگر Self-Contained لازم شد، باید اسمبلی‌های فریم‌ورک به‌صورت آگاهانه به Policy اضافه شوند (بخش ۶)؛ پیش‌فرض نیست.

### PowerShell (ویندوز)

```powershell
# از ریشهٔ مخزن
dotnet restore Vendor/Vendor.Host/Vendor.Host.csproj -r win-x64
dotnet publish Vendor/Vendor.Host/Vendor.Host.csproj `
    --configuration Release --no-restore `
    --runtime win-x64 --self-contained false -p:PublishReadyToRun=false `
    -p:DebugType=None -p:DebugSymbols=false -p:IsTransformWebConfigDisabled=true `
    --output artifacts/vendor-publish-win-x64

python Vendor/deploy/windows/verify_vendor_publish.py `
    --artifact artifacts/vendor-publish-win-x64 `
    --write-inventory artifacts/vendor-publish-inventory.json
```

### Bash (Linux/macOS — همان دستوری که CI اجرا می‌کند)

```bash
dotnet restore Vendor/Vendor.Host/Vendor.Host.csproj -r win-x64
dotnet publish Vendor/Vendor.Host/Vendor.Host.csproj \
  --configuration Release --no-restore \
  --runtime win-x64 --self-contained false -p:PublishReadyToRun=false \
  -p:DebugType=None -p:DebugSymbols=false -p:IsTransformWebConfigDisabled=true \
  --output artifacts/vendor-publish-win-x64

python3 Vendor/deploy/windows/verify_vendor_publish.py \
  --artifact artifacts/vendor-publish-win-x64 \
  --write-inventory artifacts/vendor-publish-inventory.json
```

- `artifacts/` در `.gitignore` است؛ بسته هرگز در Git ذخیره نمی‌شود.
- نشر با `-r win-x64` نیازمند **restore با همان RID** است؛ بدون آن `--no-restore` شکست می‌خورد.
- `-p:IsTransformWebConfigDisabled=true` عمدی است: Host به‌صورت Windows Service اجرا می‌شود نه IIS، پس `web.config` تولید نمی‌شود و Policy آن را هم رد می‌کند.
- `-p:DebugType=None -p:DebugSymbols=false` عمدی است: فایل `.pdb` در بستهٔ تحویل قرار نمی‌گیرد (مسیرهای ساخت و نام فایل‌های محلی افشا نمی‌شوند و Policy آن را رد می‌کند). این یعنی Stack Trace بدون شمارهٔ خط خواهد بود؛ برای عیب‌یابی، PDB را خارج از بستهٔ تحویل نگه دارید.
- پوشهٔ خروجی همیشه **پاک** باشد؛ باقی‌ماندهٔ نشر قبلی می‌تواند فایل اضافه وارد بسته کند (گارد آن را رد می‌کند، اما پاک‌سازی از ابتدا ساده‌تر است).

---

### ۳.۱) یافته‌های واقعی اولین اجرای CI (و تصمیم‌های ثبت‌شده)

اولین اجرای Job ویندوزی روی Artifact واقعی، دقیقاً چهار تخلف را گزارش داد و همه در Policy با دلیل مستند حل شدند:

| یافته | ماهیت | تصمیم |
|---|---|---|
| `web.config` | SDK وب هنگام Publish روی ویندوز آن را برای IIS تولید می‌کند | با `-p:IsTransformWebConfigDisabled=true` تولید نمی‌شود؛ قاعدهٔ ممنوعیت `web.config` در Policy حفظ شد |
| `msalruntime.dll` | Native runtime کتابخانهٔ MSAL که به‌صورت گذرا با `Microsoft.Data.SqlClient` می‌آید | به `allowedAssemblies` با نام دقیق اضافه شد (بدون Wildcard)؛ همچنان باید در `deps.json` ارجاع داشته باشد |
| `faranou.vendor.persistence.reference` | ورودی Reference Assembly که SDK در `deps.json` برای پروژه‌های first-party ثبت می‌کند | سه ورودی `.Reference` صریحاً نام‌گذاری شدند؛ هیچ Wildcard اضافه نشد |
| `faranou.licensing.contracts.reference` | همان مورد بالا | همان |

> نتیجه: هیچ قاعده‌ای در گارد حذف/تضعیف نشد؛ فقط Policy به‌صورت صریح و نام‌به‌نام گسترش یافت.

## ۴) اعتبارسنجی و شواهد انتشار

```bash
python3 Vendor/deploy/windows/verify_vendor_publish.py --artifact <dir> [--write-inventory <file>] [--expect-inventory <file>] [--quiet]
```

| کد خروج | معنا |
|---|---|
| `0` | بسته پذیرفته شد |
| `1` | یک یا چند تخلف Policy (پیام‌ها همراه با فهرست کامل فایل‌ها چاپ می‌شوند) |
| `2` | خطای استفاده/ورودی یا Policy نامعتبر |

- **Inventory**: فایل JSON شامل `path`، `size` و `sha256` هر فایل. برای شواهد انتشار و بازبینی مالک ذخیره می‌شود و در CI به‌صورت Artifact جداگانه آپلود می‌شود (هرگز داخل بسته قرار نمی‌گیرد).
- **بازبینی بستهٔ تحویل‌شده**: `--expect-inventory` هر فایل اضافه/حذف‌شده و هر تغییر محتوا را تشخیص می‌دهد (`inventory_extra_file`، `inventory_missing_file`، `inventory_hash_mismatch`).

### گارد چگونه دور زده نمی‌شود

1. **Deny قبل از Allow**: قواعد ممنوعه اول ارزیابی می‌شوند.
2. **نام کافی نیست**: اسمبلی با نام `Microsoft.*` هم باید در `deps.json` ارجاع داده شود؛ اسمبلی‌ای که در `deps.json` نیست (`unaccounted_assembly`) رد می‌شود. پس تغییرنام یک DLL مشتری به نام بی‌خطر، هم از سمت نام و هم از سمت `deps.json` شکست می‌خورد.
3. **پسوند کافی نیست**: مارکر کلید خصوصی در **همهٔ** فایل‌ها (شامل باینری) جست‌وجو می‌شود؛ `notes.txt` با محتوای کلید هم رد می‌شود.
4. **اسکریپت فقط با نام دقیق**: تنها `Update-FaranoInstallation.ps1` در ریشهٔ بسته مجاز است و در `requiredFiles` هم آمده؛ هر اسکریپت دیگر (حتی با نام مشابه در زیرپوشه) `unlisted_script` می‌گیرد. محتوای همان اسکریپت هم مثل بقیهٔ فایل‌ها اسکن Secret/PEM می‌شود.
5. **Policy قابل تضعیف در CI نیست**: هر تغییر Policy فقط با PR مستقل و دلیل نوشته‌شده ممکن است؛ گام گارد در CI از همان فایل Policy مخزن می‌خواند.

---

## ۵) CI

| Job | OS | کار |
|---|---|---|
| `Windows publish artifact and publish guard` (جدید) | `windows-latest` | آزمون واحد گارد → Restore با `win-x64` → Publish ویندوزی → گارد روی Artifact واقعی + نوشتن Inventory → آپلود بسته و Inventory **فقط از main** |
| `build-test-package` (موجود) | `ubuntu-latest` | آزمون واحد گارد (گام جدید) در کنار بررسی‌های قبلی؛ **گام‌های موجود حذف/تضعیف نشده‌اند** |

- در صورت شکست گارد، خطوط تخلف به‌صورت **Annotation** هم منتشر می‌شوند تا بدون دانلود کل Log قابل خواندن باشند.
- Artifact نگهداری ۷ روز دارد؛ این مرحله «Deploy» نیست و هیچ Secret/کلیدی مصرف نمی‌کند.

---

## ۶) تغییر Policy (روش مجاز)

1. فایل `Vendor/deploy/windows/vendor-publish-policy.json` را در PR جداگانه تغییر دهید.
2. دلیل افزودن هر اسمبلی/الگو را در توضیح PR و در `notes` فایل بنویسید.
3. گارد و آزمون‌های آن را اجرا کنید؛ آزمون منفی جدید برای هر افزودنی امنیتی لازم است. برای یک اسکریپت تازه، هم `allowedDeployScripts` و هم `requiredFiles` را با هم به‌روز کنید و آزمون «اسکریپت غیرمجاز رد می‌شود» را نگه دارید.
4. **تضعیف گارد برای سبز شدن CI ممنوع است**؛ اگر بسته واقعاً فایل جدیدی نیاز دارد، Policy گسترش می‌یابد، نه گارد.

---

## ۷) نصب، ارتقا و Rollback

روش کامل نصب سرویس در `docs/VENDOR_DEPLOYMENT_AND_OPERATIONS_RUNBOOK.md` و `Vendor/deploy/windows/Deploy-VendorHost.ps1` است. خلاصهٔ امن ارتقا:

1. `verify_vendor_publish.py --artifact <بستهٔ جدید> --write-inventory <inventory-جدید>` را روی ماشین ساخت اجرا کنید (قبل از انتقال به سرور).
2. **Backup دیتابیس Vendor** بگیرید (سیاست D-129: سامانه وجود Backup را بررسی نمی‌کند؛ این مسئولیت اپراتور است).
3. Updater داخل همین بسته (`Update-FaranoInstallation.ps1`) قفل `<InstallDirectory>.update-lock` را پیش از هر تغییر می‌گیرد، دادهٔ اپراتور زیر `wwwroot` را با Manifest بستهٔ نصب‌شده منتقل می‌کند و نسخهٔ جدید را فقط پس از ارتقای موفق فعال می‌کند؛ روش دستی زیر فقط برای Rollback/بازیابی است. نمونهٔ فرمان (جزئیات، کدهای خروج و محدودیت‌ها: `docs/DEPLOYMENT.md` §۸.۱):
   ```powershell
   .\Update-FaranoInstallation.ps1 -Product Vendor -PackageDirectory <بستهٔ جدید> -InstallDirectory 'C:\Program Files\Faranou\Vendor' `
       -DatabaseServer <server> -DatabaseName <db> -ServiceName 'Farano Vendor' -BackupConfirmed
   ```
4. سرویس را متوقف کنید: `Stop-Service -Name 'Farano Vendor'`.
5. پوشهٔ فعلی را به‌عنوان Rollback نگه دارید (مثلاً `Vendor-<نسخهٔ-قبلی>`) و بستهٔ جدید را در `C:\Program Files\Faranou\Vendor` جایگزین کنید.
6. سرویس را شروع کنید و `-Verify` اسکریپت استقرار را اجرا کنید (وضعیت سرویس + `/health/live` با هدر `Host` مجاز).
7. در صورت شکست: `Stop-Service`، بازگرداندن پوشهٔ قبلی، `Start-Service`، بررسی Health و در صورت نیاز Restore دیتابیس.
8. برای اثبات سالم‌بودن بستهٔ تحویل‌شده: `--expect-inventory <inventory-همان-نسخه>`.

---

## ۸) محدودیت‌ها و موارد باقی‌مانده

- **امضای Authenticode بسته (Code Signing)** پیاده نشده و خارج از دامنهٔ این فاز است؛ بسته فعلاً بدون امضای فایل تحویل می‌شود.
- **Self-Contained** به‌صورت پیش‌فرض پشتیبانی نمی‌شود؛ نیازمند افزودن آگاهانهٔ اسمبلی‌های فریم‌ورک به Policy است.
- **گارد محتوا محدودیت ذاتی دارد**: تحلیل معنایی کد ندارد؛ اسمبلی مخربی که هم در `deps.json` و هم در Policy مجاز باشد قابل تشخیص نیست. کاهش ریسک: Allow-list بسته + بازبینی PR + اسکن اسرار.
- **اجرای واقعی روی Windows Server** (نصب، سرویس، HTTPS، Firewall، Backup/Restore) هنوز `Pending Operational Verification` است.
- بستهٔ Linux (Job موجود) برای آزمون/CI است و بستهٔ تحویل ویندوز محسوب نمی‌شود.
