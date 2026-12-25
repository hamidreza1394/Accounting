# Runbook اولین چرخهٔ لایسنس Staging — صدور، تحویل و اعمال (Issue #228/#394/#396/#401؛ D-107)

- **دامنه:** یک Customer آزمایشی، یک Installation، یک Company، یک License با یک entitlement شرکت‌محور `TRADE_IMPORT`، دو دیتابیس مستقل Vendor/Customer. فقط Staging؛ **هیچ ادعای Production readiness ندارد**.
- **وضعیت:** تا اجرای واقعی روی میزبان Windows هدف، همهٔ گام‌ها `Not Run` است. هیچ گیت امنیتی در این Runbook باز نمی‌شود؛ گیت‌هایی که بازکردنشان تصمیم مالک است صریحاً علامت خورده‌اند.
- **پیش‌شرط قطعی Runtime Gate (به‌روزرسانی‌شده در PR #966):** `Licensing:RuntimeGate:Enabled` دیگر اختیاری نیست و **باید `true` باشد**؛ `AddLicenseRuntimeGate` مقدار `false` را در همهٔ محیط‌ها (از جمله Development/Staging) در Startup رد می‌کند و Host بالا نمی‌آید. پس هیچ «خاموش‌کردن Gate برای چرخهٔ اول» وجود ندارد. به‌جای آن، چرخهٔ اول روی یک Installation **بدون مجوز** و **با Gate روشن** اجرا می‌شود: همهٔ مسیرها با `503 license_required` بسته‌اند به‌جز `/api/v1/licensing`، `/api/v1/provisioning`، `/DatabaseSetup`، `/licensing/activation`، `/licensing/operational-commands`، `/error`، logout و **ورود بازیابی اپراتور** یعنی `GET/POST /Account/Login?ReturnUrl=/licensing/activation`. برای این ورود باید حساب Infrastructure از قبل Provision شده باشد (اپراتور، نه مشتری)؛ همان صفحه تا نصب مجوز معتبر هیچ حساب دیگری را نمی‌پذیرد و هیچ نشست شرکتی صادر نمی‌کند. مقدار مؤثر Gate را در منبع پیکربندی واقعی سرویس تأیید و شاهد آن را پس از Restart ثبت کنید.
- **وضعیت وابستگی:** گام 5 (صادرات پاکت) با PR **#781** (`agent/license-envelope-export`) و commit `b458a09ad918c1d3fa5c38bb909e25a9d6974978` در `main` ادغام شده است؛ endpoint در کد موجود است، اما اجرای واقعی export در Staging هنوز `Not Run` است.
- **مراجع اجباری:** [Runbook Key Ceremony CNG (#236/D-107)](ISSUE-236-CNG-KEY-CEREMONY-ROTATION.md) و [LOCALHOST_WINDOWS_TEST_GUIDE.md](../LOCALHOST_WINDOWS_TEST_GUIDE.md)؛ این سند جایگزین آن‌ها نیست.

## 0) محیط هدف و قواعد ثابت

| مؤلفه | میزبانی | ممنوعیت |
|---|---|---|
| Vendor Host (API + UI) | Windows Server یا ویندوز توسعه (دسترسی Administrator برای CNG MachineKey) | اتصال به Customer DB؛ کلید خصوصی در Git/Log/بستهٔ مشتری |
| Vendor SQL Server DB | نمونهٔ مستقل | اشتراک فایل/نمونه با Customer DB |
| Customer Host (Server.dll) | **آزمایش اول:** پردازه/سرویس دوم روی همان Windows Server؛ **مرحلهٔ بعد:** Windows Server مستقل مشتری | اتصال به Vendor DB؛ دریافت هر مادهٔ خصوصی |
| Customer SQL Server DB | نمونهٔ مستقل | — |

- کل فرآیند بین دو مرز مستقل با **فایل پاکت** انجام می‌شود؛ Vendor هرگز مستقیم به Customer نمی‌نویسد.
- **توپولوژی اجرای اولیه طبق تصمیم مالک:** یک Windows Server با دو پردازه/سرویس Vendor و Customer، هویت سرویس و تنظیمات مستقل و دو دیتابیس جدا. این آزمایش استقلال سخت‌افزار/سیستم‌عامل یا دو میزبان را اثبات نمی‌کند؛ پشتیبانی و آزمون روی دو Windows Server مستقل در مرحلهٔ بعد الزامی است.
- برگهٔ ثبت شواهد و نتایج هر اجرا: [`FIRST-STAGING-LICENSE-CYCLE-EVIDENCE.md`](FIRST-STAGING-LICENSE-CYCLE-EVIDENCE.md).
- پیکربندی Vendor فقط با متغیرهای محیطی `FARANO_VENDOR_*` (User Secrets/Secret Store)؛ هیچ secret در فایل مخزن.

## 1) آماده‌سازی Vendor DB و اجرا

```powershell
# 1.1 — نصب ابزار Migration (فقط یک بار)
dotnet tool install -g dotnet-ef

# 1.2 — ساخت DB Vendor خالی (در SSMS یا sqlcmd): FaranoVendorStaging
# 1.3 — تنظیمات (PowerShell session سرویس؛ در استقرار واقعی از Secret Store/Environment سرویس):
$env:FARANO_VENDOR_ConnectionStrings__VendorDb = "Server=.;Database=FaranoVendorStaging;Trusted_Connection=True;TrustServerCertificate=True"
$env:FARANO_VENDOR_DataProtection__KeysDirectory = "D:\FaranoVendorData\dpkeys"   # Production الزامی؛ جدا و بکاپ‌گیری سرویسی
$env:FARANO_VENDOR_AllowedHosts = "staging-vendor.example.internal"               # بدون wildcard (D-041)
# FARANO_VENDOR_Bootstrap__Secret فقط برای bootstrap اولیه؛ ≥32 بایت؛ پس از bootstrap حذف شود.

# 1.4 — اعمال Migrationهای Vendor
dotnet ef database update --project Vendor/Vendor.Persistence --startup-project Vendor/Vendor.Host

# 1.5 — Vendor را هنوز اجرا نکنید؛ ابتدا §3 را کامل کنید تا Signing و Trust در محیط پردازهٔ Vendor تنظیم شده باشند.
```

- اگر DB خالی بماند یا Connection String نباشد، startup fail-closed می‌شود (رفتار صحیح).

## 2) مدیر اول Vendor

```powershell
dotnet Vendor.Host.dll bootstrap-admin   # تعاملی؛ رمز فقط در terminal؛ در تاریخچهٔ shell ذخیره نشود
```

- ورود از Vendor.Web، ثبت TOTP؛ رمز بار دوم پرسیده نمی‌شود. Bootstrap مستقل TenantOwner (D-110) `NotImplemented` است و **پیش‌نیاز این آزمایش محدود نیست** (مدیر Vendor ≠ مدیر Tenant مشتری).

## 3) کلید امضای Staging (D-107) — خلاصه؛ جزئیات در Runbook #236

1. با Administrator دو گواهی ECDSA P-256 `NonExportable` در `Cert:\LocalMachine\My` بسازید (دستورهای دقیق: Runbook #236 §3؛ Subjectهای مجزا برای License و Provisioning).
2. ACL مادهٔ خصوصی فقط برای هویت سرویس Vendor (§4 همان Runbook) — هویت کاربر تعاملی جدا است.
3. SPKI عمومی هر دو کلید را با هویت سرویس Vendor روی همان میزبان استخراج کنید (فرمان فقط-خواندنی؛ هیچ مادهٔ خصوصی چاپ نمی‌شود):

```powershell
dotnet Vendor.Host.dll --signing-certificate export-public
```

4. Trust Store و فعال‌سازی امضا (متغیرهای §5 Runbook #236). نام‌های دارای خط تیره در PowerShell باید با `${env:...}` نوشته شوند:

```powershell
$env:FARANO_VENDOR_Signing__CertificateStore__Enabled = "true"
$env:FARANO_VENDOR_Signing__CertificateStore__AssuranceLevel = "SoftwareProtected"
$env:FARANO_VENDOR_Signing__CertificateStore__StoreLocation = "LocalMachine"
$env:FARANO_VENDOR_Signing__CertificateStore__License__KeyId = "vendor-license-v1"
$env:FARANO_VENDOR_Signing__CertificateStore__License__Thumbprint = "<THUMBPRINT-LICENSE>"
$env:FARANO_VENDOR_Signing__CertificateStore__Provisioning__KeyId = "vendor-provisioning-v1"
$env:FARANO_VENDOR_Signing__CertificateStore__Provisioning__Thumbprint = "<THUMBPRINT-PROVISIONING>"
${env:FARANO_VENDOR_Licensing__TrustedSigningKeys__vendor-license-v1__PublicKeySubjectPublicKeyInfoBase64} = "<SPKI-License>"
$env:FARANO_VENDOR_ProvisioningSigningTrust__Keys__0__KeyId = "vendor-provisioning-v1"
$env:FARANO_VENDOR_ProvisioningSigningTrust__Keys__0__PublicKeySubjectPublicKeyInfoBase64 = "<SPKI-Provisioning>"
```

5. آزمون‌های پذیرش گام کلید (همه باید ثبت شوند): امضای موفق با هویت سرویس، Verify با SPKI، Restart سرویس و امضای مجدد، رد امضا با حساب غیرمجاز، رد امضا با کلید حذف‌شده (fail-closed 503).
6. **پیش از شروع Vendor:** برای اجرای تعاملی، متغیرهای بالا را در همان PowerShell session تنظیم کنید و سپس در همان session اجرا کنید؛ پردازه فقط محیط زمان شروع را به ارث می‌برد. برای Windows Service یا service wrapper، همین مقادیر را در محیط/Secret Store همان سرویس ثبت کنید و سرویس را پس از تغییر تنظیمات Restart کنید؛ تنظیمات session کاربر به سرویس در حال اجرا منتقل نمی‌شود.

```powershell
dotnet run --project Vendor/Vendor.Host
```

7. **کلید Staging از کلید Production مجزا است** (KeyId/Thumbprint/گواهی جدا).

## 4) تعریف Customer آزمایشی، Installation و لایسنس شرکت‌محور

1. در Vendor.Web: ایجاد Customer (شمارهٔ آزمایشی، مثلاً `STG-001`) → ایجاد Installation (`Environment=Staging`، کد یکتا) → یادداشت `InstallationId`.
2. ایجاد لایسنس شرکت‌محور (v2): فرم لایسنس → `LicenseKind=perpetual` → `MaxCompanies=1` → در بخش شرکت‌ها یک Company با CompanyReference تولیدشدهٔ سرور (Guid) و ماژول `TRADE_IMPORT` و `MaxUsers=1` — CompanyId محلی مشتری هرگز به‌جای CompanyReference استفاده نمی‌شود. (معادل API: `POST /api/vendor/licenses` با آرایهٔ `companies`؛ بدون `subsystems`.)
3. درخواست تأیید و تصمیم تأیید: طبق D-109 همان اپراتور مجاز می‌تواند Maker و Checker باشد (Vendor V1).
4. نتیجهٔ موفق: `Status=Issued`، `LastIssuedSequence=1` و ردیف امضاشده در `VendorSignedLicenseEnvelopes`. هر شکست امضا یا Audit ⇒ هیچ‌چیز ثبت نمی‌شود (تراکنش واحد).

## 5) تحویل پاکت به مشتری (اکنون در main پس از Merge PR #781)

```powershell
# 5.1 — استخراج پاکت (دقیقاً JSON ذخیره‌شده؛ فقط-خواندنی؛ Audit ثبت می‌شود)
Invoke-RestMethod -Method Get -Uri "https://<vendor-host>/api/vendor/licenses/<LICENSE-ID>/envelope/export" `
  -WebSession $vendorSession -OutFile license-envelope.json

# 5.2 — کنترل ساختاری فایل (payloadJson، signatureBase64، kid، algorithm، formatVersion=1)
$env = Get-Content license-envelope.json | ConvertFrom-Json
$env.kid; $env.algorithm   # انتظار: vendor-license-v1 / ECDSA-P256-SHA256
```

- کدهای fail-closed ممکن: `409 license_envelope_not_ready | license_envelope_missing | license_envelope_invalid | license_envelope_signature_invalid | license_envelope_not_currently_valid` و `503 license_envelope_signing_key_untrusted`.
- **هیچ ویرایشی در فایل مجاز نیست**؛ امضا روی بایت‌های payload است و import مشتری همان بایت‌ها را اعتبارسنجی می‌کند.

## 6) سمت Customer — اعتماد، ثبت هویت، import

> گام‌های این بخش Customer-side است و در main موجود است اما **تا امروز روی DB مشتری واقعی اجرا نشده**؛ اجرای واقعی، تصمیم و تأیید مالک می‌خواهد (گیت‌های D-041).

1. **Trust Store لایسنس مشتری** — همان SPKI Vendor، مستقل از Trust ACK و revocation. مقدار باید مستقیماً روی خود کلید `{kid}` قرار گیرد؛ resolver فقط مقدار مستقیم همین مسیر را می‌خواند و ساختار تو در تو باعث `kid_unknown` می‌شود. این مقدار را در **پیکربندی مؤثر سرویس Customer** ثبت کن، نه فقط در PowerShell اپراتور:

```powershell
# نمونه نام متغیر محیطی؛ باید در Environment/Secret Store همان سرویس ثبت شود:
${env:Licensing__TrustedLicenseKeys__vendor-license-v1} = "<Base64 SPKI-License>"
# نادرست: Licensing__TrustedLicenseKeys__vendor-license-v1__PublicKeySubjectPublicKeyInfoBase64
```

2. **Migrationهای Customer** را روی DB مشتری، پیش از ارسال هر snapshot، اجرا کن (از جمله `20261116070805_AddCompanySetupRecords` برای binding شرکت‌محور #392):

```powershell
dotnet Server.dll --migrate   # یا --migrate --include-trade برای Trade؛ Core اول، شکست Core مانع Trade
```

3. **Trust مستقل revocation و تهیه snapshot امضاشده** — کلید عمومی این بخش با کلید امضای License متفاوت است. مقدار مستقیم کلید را در پیکربندی مؤثر سرویس Customer ثبت کن:

```powershell
# نمونه نام متغیر محیطی؛ در Environment/Secret Store سرویس Customer نیز ثبت شود:
${env:Licensing__OfflineRevocation__TrustedKeys__<keyId>} = "<Base64 SPKI OfflineRevocation>"
```

   Vendor آخرین snapshot تأییدشده را از مسیر زیر صادر می‌کند؛ این مسیر از Vendor session، مجوز `LicensesRead` و antiforgery استفاده می‌کند:

```text
POST /api/vendor/offline-revocations/latest/export
```

   فایل خروجی باید همان پاکت snapshot امضاشده باشد که Customer می‌پذیرد. امضای snapshot از signer مستقل revocation در Vendor می‌آید؛ کلید License یا Provisioning جایگزین آن نیست. Provider پیش‌فرض Vendor برای این purpose برابر `UnavailableOfflineRevocationSigningProvider` و fail-closed است. اگر signer اختصاصی revocation در محیط Vendor پیکربندی/آماده نیست، یا endpoint پاکت معتبر تحویل نمی‌دهد، **چرخه در همین مرحله متوقف و Blocked است**؛ از پاکت ساختگی، کلید آزمایشی نامرتبط یا امضای License به‌عنوان جایگزین استفاده نکن. امضای Production این snapshot طبق D-055 به HSM واقعی و کلید مستقل نیاز دارد.

   **محل Anchor ابطال آفلاین به Installation مقید است:** وضعیت ابطال پذیرفته‌شده به یک Anchor محلی مقید می‌شود (پیش‌فرض: فایل DPAPI در `%ProgramData%\Faranou\Customer\KeyProtection`؛ override با `Licensing:KeyProtection:KeyStorageDirectory` در پیکربندی مؤثر سرویس Customer). این مسیر را **پیش از اعمال اولین Snapshot** برای هر Installation مستقل تعیین و پایدار نگه دار؛ یک مسیر Anchor را بین دو Installation (دو دیتابیس) مستقل به اشتراک نگذار و پس از پذیرش Snapshot، مسیر یا فایل Anchor را تغییر/جابه‌جا/حذف نکن. Anchor ناسازگار، Snapshot معتبر را با `offline_revocation_anchor_unavailable` یا `offline_revocation_state_unavailable` رد می‌کند؛ این رفتار عمدی fail-closed است. **تفکیک Anchor مبتنی بر TPM:** اگر `Licensing:OfflineRevocation:Tpm` پیکربندی شده باشد، سرور به‌جای این دایرکتوری از NV Index مبتنی بر TPM استفاده می‌کند (`Tpm2NvExtendRollbackAnchor`؛ NV خارج از باند در مراسم TPM تأمین می‌شود) و آن‌گاه هر Installation باید NV Index تأمین‌شدهٔ **مجزای خودش** را داشته باشد؛ به‌اشتراک‌گذاری یک NV Index بین دو Installation دقیقاً همان ردِ fail-closed را می‌سازد. راهنمای دایرکتوری جداگانه فقط برای Anchorهای DPAPI است. جزئیات: [`DEVELOPMENT.md`](../DEVELOPMENT.md) (بخش کنترل مجوز در Development).

4. **ساخت کلید هویت نصب و آماده‌سازی سرویس Customer**:

   InstallationId ثبت‌شده در Vendor را هم در محیط فرمان و هم در پیکربندی مؤثر سرویس Customer زیر `Provisioning:InstallationId` تنظیم کن. Provider مورد استفاده برای ساخت کلید نیز باید در هر دو محل یکسان باشد. پس از ثبت Trust لایسنس، Trust revocation، InstallationId و تنظیمات Provider، سرویس Customer را Restart کن تا تنظیمات و ثبت‌نام Provider واقعاً بارگذاری شوند.

```powershell
${env:Provisioning__InstallationId} = "<InstallationId ثبت‌شده>"
# همین مقدار باید در پیکربندی سرویس Customer نیز ثبت شده باشد.
```

   **انتخاب مسیر باید پیش از ساخت کلید انجام شود، نه بعد از یک شکست.** دو هویت درگیرند: فرمان `create` با **حساب اپراتور** و enrollment با **حساب اجرای سرویس Customer** اجرا می‌شود و هر دو باید به یک Provider برسند؛ پیش از انتخاب مسیر A، دسترسی TPM را برای **هر دو حساب** بررسی کن. مسیر A فقط وقتی درست است که **هر دو** حساب TPM قابل‌استفاده داشته باشند. حتی TPM فیزیکی هم می‌تواند دو مسیر را از هم جدا کند — به دو جهت: اگر اپراتور بتواند کلید TPM بسازد ولی حساب سرویس به TPM دسترسی نداشته باشد، مسیر A کلید TPM می‌سازد ولی enrollment به‌صورت خودکار Software KSP را انتخاب می‌کند؛ اگر حساب سرویس TPM قابل‌استفاده داشته باشد ولی حساب اپراتور نداشته باشد، مسیر A با fallback خودکار کلید نرم‌افزاری می‌سازد ولی enrollment دنبال کلید TPM می‌گردد؛ نتیجه در هر دو حالت `installation_identity_key_unavailable` است و retry کلیدِ ساخته‌نشده را نمی‌سازد. در هر یک از این حالت‌ها، مسیر B را **قبل از ساخت کلید** انتخاب کن (پیکربندی صریح Software KSP، انتخاب Provider هر دو سمت را قطعی و یکسان می‌کند). روی میزبانی که vTPM قابل‌استفاده دارد، **مسیر B الزامی است**: در مسیر A فرمان خودکار می‌تواند روی همان vTPM کلید TPM بسازد و موفق گزارش شود، ولی enrollment با سیاست پیش‌فرض `AllowVirtualTpm=false` کلید مجازی را رد می‌کند و دنبال کلید نرم‌افزاری می‌گردد (ساخت خودکار کلید و enrollment می‌توانند روی این میزبان‌ها Providerهای متفاوتی انتخاب کنند). سیاست `AllowVirtualTpm` تغییر نمی‌کند؛ این الزام فقط انتخابِ آگاهانهٔ مسیر پیش از ساخت کلید است.

   **یکی از دو مسیر زیر را انتخاب کن و فقط همان را اجرا کن**؛ اجرای هر دو باعث خطا روی کلید موجود می‌شود.

   **مسیر A — انتخاب خودکار (پیش‌فرض):**

```powershell
dotnet Server.dll --license-installation-key create
# TPM اول امتحان می‌شود. اگر TPM قابل‌استفاده نباشد، فرمان با کد
# software_provider_explicit_consent_required و ReasonCode متوقف می‌شود و هیچ کلیدی نمی‌سازد (D-166).
# کلید نرم‌افزاری هرگز خودکار ساخته نمی‌شود؛ فقط با رضایت صریح (مسیر B، یا همین فرمان با
# پرچم --confirm-software-provider-risk که پس از شکست TPM، Software KSP را با ثبت رضایت می‌سازد).
```

   **مسیر B — انتخاب صریح Software KSP** (برای میزبان vTPM با `AllowVirtualTpm=false` یا انتخاب آگاهانهٔ اپراتور):

```powershell
${env:Licensing__KeyProtection__AutoSelectProvider} = "false"
${env:Licensing__InstallationIdentity__WindowsCng__ProviderName} = "Microsoft Software Key Storage Provider"
dotnet Server.dll --license-installation-key create --confirm-software-provider-risk
```

   تنظیمات مسیر B باید در پیکربندی سرویس Customer هم ثبت و سرویس دوباره Restart شود. در هر دو مسیر، فرمان کلید موجود را overwrite نمی‌کند و باید با همان InstallationId و Provider مورد استفادهٔ سرویس اجرا شود.

5. **اعمال snapshot، enrollment و import** — پس از Migration و Restart سرویس با Trustهای مؤثر:

   ابتدا با حساب Infrastructure وارد شو. **بلافاصله پس از ورود و پیش از هر POST**، فرمان antiforgery را صدا بزن:

```text
GET /api/v1/provisioning/enrollment/antiforgery
```

   پاسخ این GET کوکی antiforgery را در همان نشست ثبت می‌کند و `{headerName, requestToken}` برمی‌گرداند. سپس پاکت snapshot دریافتی از Vendor را با **کوکی نشست و کوکی antiforgeryِ همان پاسخ GET** و هدر `headerName` حاوی `requestToken` اعمال کن؛ بدون توکن معتبر، endpoint snapshot درخواست را با `400` رد می‌کند و چرخه پیش از import متوقف می‌ماند:

```text
POST /api/v1/licensing/offline-revocation
body: {"envelopeJson": "<پاکت snapshot امضاشده از Vendor>"}
```

   پاسخ موفق و پذیرش snapshot را بررسی و ثبت کن. اگر اعمال snapshot شکست خورد، **import لایسنس را ادامه نده**؛ علت را رفع و snapshot را پس از احراز پیش‌نیازها دوباره اعمال کن.

   سپس enrollment یک‌بارمصرف هویت نصب را با همان نشست Infrastructure انجام بده:

```text
GET  /api/v1/provisioning/enrollment/antiforgery
POST /api/v1/licensing/installation-identity/enroll
body: {"confirmSoftwareProviderRisk": true/false}
```

   پاسخ GET شامل کوکی antiforgery و `{headerName, requestToken}` است؛ در POST، هر دو کوکی نشست و antiforgery و هدر `headerName` با مقدار `requestToken` الزامی‌اند. مقدار `confirmSoftwareProviderRisk` فقط برای مسیر صریح نرم‌افزاری `true` است.

   در پایان، پاکت لایسنس را با همان نشست Infrastructure و antiforgery وارد کن:

```text
POST /api/v1/licensing/import
body: {"envelopeJson": "<پاکت لایسنس امضاشده>"}
```

- import فقط پس از پذیرش اعتبارسنج revocation-aware و عبور از وضعیت‌های مجاز (`Valid/ExpiringSoon/Restricted`) ثبت پایدار می‌کند؛ replay و envelope دستکاری‌شده رد می‌شود.
5. **نگاشت CompanyReference** به Company محلی مسیر #392 است؛ import مادهٔ mapping نمی‌سازد و نباید از آن حدس زده شود.

## 7) Runtime Gate (الزامی؛ دیگر «فعال‌سازی جداگانه» نیست)

**در PR #966 این بخش تغییر ماهیت داد.** Gate دیگر خاموش‌شدنی نیست: `Enabled=false` در Startup استثنا می‌دهد و Host بالا نمی‌آید. بنابراین چرخهٔ اول Staging با Gate روشن اجرا می‌شود و مسیر کار از «خاموش‌کردن Gate» به «عبور از ورود بازیابی اپراتور» تغییر کرده است.

```powershell
# در محیط اجرایی خود سرویس Customer (Service/Service Wrapper یا Secret Store همان سرویس) ثبت شود
$env:Licensing__RuntimeGate__Enabled = "true"
$env:Licensing__DeploymentMode = "Dedicated"
```

- این دو مقدار باید در **محیط اجرایی خود سرویس Customer** ثبت شوند؛ `$env:` در PowerShell فقط session جاری را تغییر می‌دهد و سرویسِ از قبل اجراشده آن را دریافت نمی‌کند. پس از ثبت، سرویس را Restart و مقدار مؤثر را تأیید کنید. `DeploymentMode` یکی از `Dedicated` یا `Cloud` است و مقدار دیگر در Startup رد می‌شود.
- **وضعیت چرخهٔ اول:** Gate در تمام چرخه روشن است. تا وقتی مجوز معتبر نصب نشده، درخواست ورود عادی `503 license_required` می‌گیرد؛ این رفتار مورد انتظار است.
- **مسیر مجاز ورود در حالت بدون مجوز:** `GET /Account/Login?ReturnUrl=/licensing/activation` → ورود با حساب Infrastructure → Redirect به `/licensing/activation` → نصب مجوز از همان صفحه یا از مسیر Provisioning. تلاش ورود حساب شرکتی از مسیر بازیابی، پس از اعتبارسنجی رمز با صفحهٔ HTML و وضعیت `403` رد می‌شود و متن `InfrastructureRecoveryOnlyMessage` را نمایش می‌دهد؛ پس از نصب مجوز معتبر، ورود عادی باز می‌شود.
- **بدون Bypass:** هیچ راه Development/Staging برای دور زدن Gate وجود ندارد؛ پیکربندی قدیمی `DevelopmentLicenseBypass:EnableTrade` نیز در 2026-12-18 حذف شده و هیچ استثنای مخصوص Development باقی نمانده است.
- کنترل وضعیت پس از نصب مجوز: `GET /api/v1/licensing/status` — فقط از payload امضاشده.

## 8) Restart و پایداری

1. سرویس Customer را Restart کنید (و در صورت امکان میزبان را).
2. انتظار: ورود عادی بدون import مجدد؛ وضعیت از state پایدار + اعتبارسنجی مجدد runtime می‌آید؛ قطع اینترنت لایسنس Dedicated را باطل نمی‌کند.
3. سرویس Vendor را هم Restart کنید و امضای آزمایشی دوم بگیرید (بخش 3) — امضا بدون تعامل دستی.

## 9) ماتریس منفی (هر مورد با شاهد ثبت شود)

| سناریو | نقطهٔ دفاع | انتظار |
|---|---|---|
| دستکاری PayloadJson در فایل | import مشتری (hash/امضا) | رد fail-closed |
| امضا با کلید دیگر + kid همان | import مشتری | رد (signature_invalid) |
| KeyId ناشناخته/ابطال‌شده در Trust | export Vendor (503) و import مشتری | رد دو طرف |
| InstallationId ناسازگار | binding در Validate هر دو طرف | رد |
| **آزمون زوجی Company A/B** | entitlement resolution مشتری | resolver برای Company A با mapping معتبر و entitlement `TRADE_IMPORT` نتیجهٔ entitled و برای Company B بدون entitlement متناظر نتیجهٔ not-entitled بدهد؛ هر دو نتیجه با هم ثبت شوند. این فقط آزمون entitlement resolution است و مجوز اجرای عملیات Trade نیست؛ `DenyAllTradeModuleEntitlement` بدون تصمیم صریح مالک حفظ می‌شود. آزمون تا تأیید تکمیل mapping موضوع #392 و enforcement موضوع #391 **Not Run / Blocked** است؛ بسته‌شدن Issue #391 به‌تنهایی شاهد اجرای enforcement نیست. پس از فراهم‌شدن هر دو پیش‌نیاز، اجرای آزمون و ثبت نتیجه با تأیید مالک انجام شود. |
| Sequence قدیمی / Replay | state پایدار مشتری + idempotency | رد/بی‌اثر |
| لایسنس منقضی | ارزیابی زمان | `Invalid`؛ import رد |
| پاکت بدون `TRADE_IMPORT` | entitlement gate | Trade باز نمی‌شود؛ `DenyAllTradeModuleEntitlement` دست نمی‌خورد |
| کلید CNG حذف/ACL سلب | Vendor signing | 503 fail-closed + Audit |
| Restart با state خراب | startup guard مشتری | fail-closed |

## 10) ثبت شواهد (الزام)

برای هر گام: تاریخ، دستور، خروجی خلاصه، نام فایل شاهد. تا ثبت واقعی، هیچ گامی «Verified» گزارش نمی‌شود. گام‌های عمداً خارج از این آزمایش: Bootstrap مستقل TenantOwner (D-110)، Amendment ACK/Applied tracking (#393/#394)، sink مستقل Production Audit (#107)، trust distribution/rotation دو میزبان (#235)، و بستن Gate v5 دوکلیدی.

## 11) مراجع

- `docs/runbooks/ISSUE-236-CNG-KEY-CEREMONY-ROTATION.md` (کلید)، `docs/LOCALHOST_WINDOWS_TEST_GUIDE.md` (تست محلی)، `docs/VENDOR_OPERATIONAL_READINESS_CHECKLIST.md` (وضعیت گیت‌ها)، `docs/handoffs/ISSUE-394-vendor-license-envelope-export.md` (قرارداد export)، `docs/handoffs/ISSUE-UNNUMBERED-vendor-to-customer-first-license-cycle-handoff.md` (تقسیم کار Customer)، `docs/handoffs/ISSUE-401-trade-entitlement-handoff.md` (Trade).
