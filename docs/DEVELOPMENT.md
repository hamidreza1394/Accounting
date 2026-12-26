# راهنمای توسعه محلی

## رابط React و shadcn/ui

استاندارد طراحی کامپوننت‌های جدید در `ClientApp`، shadcn/ui با RTL فارسی است؛ راهنمای کامل در [`UI_COMPONENTS.md`](UI_COMPONENTS.md) آمده است. `ClientApp/components.json` پیکربندی اولیه را ثبت می‌کند، اما به‌تنهایی وابستگی npm را نصب نمی‌کند. پیش از استفاده از کامپوننت‌ها باید مرحلهٔ نصب رسمی اجرا شود، `package.json` و `package-lock.json` هماهنگ بمانند و `npm ci`, `npm run typecheck`, `npm test`, `npm run build` و `npm run check:offline` سبز شوند. از اجرای `npx shadcn@latest` بدون بازبینی نسخه و diff در شاخهٔ کاری استفاده نکنید.

## پیش‌نیازها
- Visual Studio 2026 (نسخه 18.0 یا بالاتر) با workload مربوط به ASP.NET and web development و .NET 10 SDK نصب‌شده. برای بازکردن و هدف‌گذاری رسمی net10.0، Visual Studio 2022 کافی نیست.
- SQL Server متناسب با Connection String محیط محلی.
- Git؛ Python 3 فقط برای بررسی ممنوعیت CDN در اسکریپت CI.
- برای دریافت/به‌روزرسانی NuGet و LibMan در مرحله آماده‌سازی به اینترنت دسترسی لازم است؛ **اجرای برنامه پس از دریافت وابستگی‌ها نباید برای CSS/JS/فونت/آیکون به اینترنت خارجی نیاز داشته باشد**.

## تنظیم اتصال پایگاه داده
در اجرای اولیه، اگر Connection String از User Secrets، متغیر محیطی یا تنظیمات صریح برنامه ارائه نشده باشد، برنامه به صفحه `/DatabaseSetup` هدایت می‌شود. فرم اتصال SQL Server را آزمایش می‌کند، در صورت نیاز دیتابیس را می‌سازد و برای دیتابیس خالی Migrationهای EF Core را اجرا می‌کند.

- فایل تنظیمات محافظت‌شده (`database-connection.json`) در `LocalApplicationData/Farano/Settings` ذخیره می‌شود (ویندوز: `%LOCALAPPDATA%\\Farano\\Settings`)؛ با کلید `Farano:Settings:Directory` (متغیر `Farano__Settings__Directory`) قابل تغییر است (مسیر absolute، بیرون پوشه برنامه). مسیر دقیق روی صفحه نمایش داده می‌شود. فایل قدیمی `TarazAva` فقط خوانده و مهاجرت می‌شود؛ جزئیات و فرمان `--settings`: [`DATABASE_SETUP.md`](DATABASE_SETUP.md).
- Connection String در فایل به کمک ASP.NET Core Data Protection رمزنگاری می‌شود. کلیدهای Data Protection در پوشه `keys` نگه‌داری می‌شوند و در ویندوز با DPAPI محافظت می‌شوند.
- فایل `setup-token.txt` کد یک‌بارمصرف فرم را نگه می‌دارد. آن را فقط از روی همان سرور بخوانید و در اختیار دیگران قرار ندهید؛ پس از ذخیره موفق تنظیمات حذف می‌شود.
- پس از ذخیره تنظیمات، برنامه را متوقف و دوباره اجرا کنید. برای دیتابیس موجود، Migration خودکار انجام نمی‌شود تا schema قدیمی یا دیتابیس ایجادشده با `EnsureCreated()` ناخواسته تغییر نکند.
- در استقرار، پوشه داده و کلیدهای Data Protection باید با همان هویت سرویس قابل دسترس باشند. جابه‌جایی فایل تنظیمات به دستگاه دیگر بدون انتقال امن کلیدها امکان رمزگشایی را تضمین نمی‌کند.
- برای پیکربندی صریح/مدیریت‌شده، مقادیر `ConnectionStrings:ConnectionString` در User Secrets یا متغیر محیطی `ConnectionStrings__ConnectionString` بر فایل محلی مقدم هستند.

برای استفاده از User Secrets:
```powershell
dotnet user-secrets init --project Server/Server.csproj
dotnet user-secrets set "ConnectionStrings:ConnectionString" "Server=localhost;Database=Farano;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=False;" --project Server/Server.csproj
```

ورود مدیریتی فعلی هنوز legacy است و برای Production تأیید نمی‌شود؛ راهنمای `docs/SECURITY.md` را بخوانید. مقادیر `MasterUsername` و `MasterPassword` باید فقط در User Secrets/Environment/Secret Store تنظیم شوند و خالی‌بودن آن‌ها نباید با مقدار پیش‌فرض ناامن دور زده شود. (به‌روزرسانی 2026-10-21: گزینه `ActivationKeys` فعلاً بی‌اثر است چون Middleware به Pipeline متصل نیست — D-028؛ لایسنس آینده در `docs/LICENSING.md`.)

## متغیرهای محیطی تغییرنام‌یافته (2026-10-23)
- `TARAZAVA_CONNECTIONSTRING` ← `FARANO_CONNECTIONSTRING` (ابزار طراحی EF) و `TARAZAVA_TEST_CONNECTIONSTRING` ← `FARANO_TEST_CONNECTIONSTRING` (`scripts/apply_migrations_to_testdb.sh`). نام قدیمی هنوز به‌عنوان جایگزین خوانده می‌شود؛ نام جدید را به‌کار ببرید. دیتابیس پیش‌فرض ابزار طراحی `Farano` است.
- تست‌های SQL Server همچنان با `FARANOU_TEST_SQLSERVER` (املای Faranou) کنترل می‌شوند؛ املای نهایی Farano/Faranou `NeedsApproval` است (`DATABASE_SETUP.md` بخش ۱).

## Restore و اجرا
```powershell
dotnet restore Template.sln
dotnet build Template.sln --configuration Release
dotnet test Template.sln --configuration Release
dotnet run --project Server/Server.csproj
```

## کنترل مجوز تجاری در محیط Development (بدون Bypass)

> **استثنای موقت D-169 (PR #1054، تا تکمیل قفل سمت Vendor):** کلید `Licensing:RuntimeGate:DevelopmentTestBypass` یک دسترسی مؤثرِ صرفاً Development است، نه «لایسنس معتبر». پیش‌فرض آن در `appsettings.json` برابر `false` است و در دو پروفایل `Server/Properties/launchSettings.json` برای اجرای محلی روشن شده؛ روشن‌بودنش خارج از `Development` در شروع برنامه با خطای صریح رد می‌شود. با کلید روشن: گیت زمان‌اجرا و گیت ماژول/فیچرِ شرکت در Development عبور می‌کنند و ورود حساب شرکت (با اعتبارسنجی واقعی رمز، عضویت و نقش) ممکن است؛ قفل عملیاتی Vendor همچنان اعمال می‌شود. اما وضعیت واقعی لایسنس نصب‌شده هیچ‌جا جعل نمی‌شود: `GET /api/v1/licensing/status` همان `Unlicensed`/`Invalid`/`Restricted` واقعی را با payload واقعی (در صورت وجود) گزارش می‌کند و پرچم جدا‌ی `developmentTestBypassEnabled` فقط دسترسی مؤثر Development را نشان می‌دهد؛ سقف صندلی‌ها (`MaxUsers`) — در صورت روشن‌بودن enforcement صندلی (`Licensing:SeatEnforcement:Enabled`، opt-in و پیش‌فرض خاموش) — از payload واقعی خوانده می‌شود و با نبود لایسنس معتبر fail-closed می‌ماند (نه صندلی نامحدود)؛ وضعیت ماندگار فعال‌سازی ماژول‌ها همان ردیف ذخیره‌شده گزارش می‌شود (`isActivatedInCompany`/`isEffectivelyEnabled` واقعی‌اند و دسترسی bypass جدا در `isDevelopmentBypassAccessible` می‌آید) و نوشتن فعال‌سازی همچنان به لایسنس واقعی مقید است؛ ماشین وضعیت فعال‌سازی اولیه هم از وضعیت واقعی می‌خواند (`RecoveryRequired` همچنان `RecoveryRequired` است).
>
> **روشن/خاموش‌کردن و راه‌اندازها:** ادغام در `main` به‌تنهایی قفل را برنمی‌گرداند، چون `launchSettings.json` روی `main` هم کلید را روشن دارد؛ برای تست خودِ قفل باید مقدار مؤثر را صریحاً `false` کنید و برنامه را از نو راه بیندازید. `scripts/Start-TradeDevelopment.ps1` سرور را با `--no-launch-profile` اجرا می‌کند، پس `launchSettings.json` را نمی‌خواند و کلید را هم خودش تنظیم نمی‌کند: مقدار مؤثر آن اجرای راه‌انداز، متغیر محیطی ارث‌برده‌شدهٔ همان نشست است (تنظیم‌نشده یعنی `false`). برای تست بدون لایسنس با این راه‌انداز در همان نشست PowerShell پیش از اجرا `$env:Licensing__RuntimeGate__DevelopmentTestBypass = "true"` و برای تست قفل `$env:Licensing__RuntimeGate__DevelopmentTestBypass = "false"` (یا حذف متغیر) را بگذارید. جزئیات و محدوده در سند تحویل D-169 و ADR ‏D-169 در `DECISIONS.md` آمده است.

با کلید D-169 خاموش، هیچ Bypass لایسنسی برای محیط Development وجود ندارد: پیکربندی قدیمی `DevelopmentLicenseBypass:EnableTrade`، سرویس و اعتبارسنج آن، شاخهٔ مربوط در `LicenseRuntimeGateMiddleware`، فیلد `developmentBypass` در `GET /api/v1/trade/capabilities` و بنر «حالت توسعه» در صفحات بازرگانی حذف شده‌اند. در این حالت در **همهٔ** محیط‌ها از جمله Development:

- `Licensing:RuntimeGate:Enabled` دیگر اختیاری نیست و باید `true` باشد؛ مقدار `false` در شروع باعث توقف host می‌شود. اگر مجوزی نصب نباشد، همهٔ مسیرها به‌جز `/api/v1/licensing`، `/api/v1/provisioning`، `/DatabaseSetup`، صفحهٔ فعال‌سازی و **ورود بازیابی اپراتور** (`GET/POST /Account/Login?ReturnUrl=/licensing/activation`) با `503 license_required` بسته می‌شوند؛ همان صفحه هم تا نصب مجوز فقط حساب Infrastructure را می‌پذیرد و هیچ نشست شرکتی صادر نمی‌کند.
- ماژول بازرگانی خارجی (Trade) مثل هر ماژول دیگری از Entitlement واقعی لایسنس و رکورد فعال‌سازی شرکت عبور می‌کند؛ کلید تنظیمات قدیمی `DevelopmentLicenseBypass:EnableTrade` اگر جایی مانده باشد خوانده نمی‌شود و اثری ندارد (شواهد: `tests/Template.Tests/Integration/TradeDevelopmentNoBypassHttpTests.cs`).
- برای توسعهٔ روزمرهٔ Trade به پایگاه‌داده‌ای نیاز است که یک مجوز معتبر با Entitlement مربوط به Trade روی آن نصب شده باشد؛ بدون آن، مسیرهای Trade هم مانند بقیهٔ مسیرها `503 license_required` برمی‌گردانند (رفتار عمدیِ بدون bypass). راه‌انداز `Start-TradeDevelopment.ps1` فقط دیتابیس و پیکربندی را آماده می‌کند و مجوز نصب نمی‌کند؛ اسکریپت نصبِ آمادهٔ مجوز ویژهٔ Development هم وجود ندارد. **پیش‌نیاز سخت‌افزاری/سیستم‌عاملی:** مراحل ساخت کلید و enrollment فقط روی **Windows** ممکن است (Windows CNG)؛ روی Linux این مسیر اجرا نمی‌شود و Trade را فعال نمی‌کند. پیش‌نیازهای نصب مجوز روی یک دیتابیس تازه، به این ترتیب است: (۱) Migrationهای Customer را روی دیتابیس هدف اجرا و موفقیت آن‌ها را تأیید کن. فرمان مستقل `dotnet Server.dll --migrate` اتصال را از پیکربندی معمولی **خودش** می‌خواند (متغیر محیطی `ConnectionStrings__ConnectionString`، سپس User Secrets و در نبود آن‌ها فایل تنظیمات محلی `database-connection.json`)، نه از متغیرهای پردازهٔ سروری که راه‌انداز بالا آورده؛ راه‌انداز فقط اتصال پردازهٔ سرور خودش را تنظیم می‌کند. پس پیش از اجرا، در همان نشست فرمان، اتصال را صریحاً روی دیتابیس Development انتخاب‌شده تنظیم و با دو فلگ انتظار، اجرا را به همان هدف قفل کن:

```powershell
$env:ConnectionStrings__ConnectionString = "Server=localhost\SQLSERVER2025;Database=Farano_TradeDev;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=true;"
dotnet Server.dll --migrate --expect-server="localhost\SQLSERVER2025" --expect-database="Farano_TradeDev"
# در صورت نیاز Trade: --migrate --include-trade با همین دو فلگ
```

فرمان ابتدا `target: server=... database=...` را چاپ می‌کند؛ `--expect-server` و `--expect-database` مقدار واقعی اتصال را با همین دو مقدار مورد انتظار مقایسه می‌کنند و در هر مغایرت با پیام «the configured connection is not the expected server and database» متوقف می‌شوند و هیچ چیز اعمال نمی‌شود. بدون این دو فلگ، فرمان روی هر دیتابیس Farano‌ای که در پیکربندی مؤثر باشد اجرا می‌شود؛ اگر آن پیکربندی به دیتابیس دیگری با Migrationهای معوق اشاره کند، **همان** دیتابیس مهاجرت می‌شود، نه دیتابیس Development انتخابی. (کلید `ConnectionStrings:MigrationConnectionString` فقط DDL را جابه‌جا می‌کند و فرمان تأیید می‌کند که به همان دیتابیس اپلیکیشن می‌رسد.) اعمال Snapshot پیش از Migration معتبر نیست، چون ذخیرهٔ وضعیت ابطال به جدول‌های Customer نیاز دارد. (۲) در **پیکربندی مؤثر همان سرویس Customer**، `Provisioning:InstallationId`، کلید Trust لایسنس به‌صورت مقدار مستقیم روی همان kid یعنی `Licensing:TrustedLicenseKeys:{kid}=<Base64 SPKI>` و کلید Trust مستقل ابطال یعنی `Licensing:OfflineRevocation:TrustedKeys:{keyId}=<Base64 SPKI>` را ثبت کن؛ متغیر محیطی نشست PowerShell به‌تنهایی تنظیم سرویس Windows نیست. (۳) سرویس Customer را پس از ثبت InstallationId و هر دو Trust کلید Restart کن؛ این Restart باید **پیش از** اعمال Snapshot باشد تا InstallationId و rollback anchor در پردازهٔ در حال اجرا در دسترس باشند. (۴) آخرین Snapshot امضاشدهٔ معتبر را از Vendor، از مسیر `POST /api/vendor/offline-revocations/latest/export` با دسترسی و antiforgery لازم دریافت کن و با حساب Infrastructure و نشست/antiforgery به `POST /api/v1/licensing/offline-revocation` بفرست؛ پاسخ موفق و پذیرش Snapshot را بررسی کن. اگر signer اختصاصی revocation در Vendor آماده نیست یا پاکت معتبر دریافت نمی‌شود، چرخه متوقف و Blocked است؛ از کلید License/Provisioning یا پاکت ساختگی استفاده نکن. (۵) کلید هویت نصب را پیش از enrollment با همان InstallationId و Provider سرویس بساز: `dotnet Server.dll --license-installation-key create`. **پیش از اجرای فرمان، انتخاب Provider را با دسترسی واقعی هر دو هویت به TPM نهایی کن** — فرمان با حساب اپراتور و enrollment با حساب اجرای سرویس Customer اجرا می‌شود و هر دو باید به یک Provider برسند؛ مسیر خودکار فقط وقتی درست است که **هر دو** حساب TPM قابل‌استفاده داشته باشند، وگرنه (و همیشه روی میزبان با vTPM قابل‌استفاده) انتخاب صریح Software KSP را قبل از ساخت کلید انجام بده — در غیر این صورت فرمان می‌تواند کلیدی بسازد که enrollment از Provider دیگر دنبالش می‌گردد و نتیجه `installation_identity_key_unavailable` می‌شود و retry کلیدِ ساخته‌نشده را نمی‌سازد (جزئیات و دو مسیر: runbook). با تنظیم پیش‌فرض `Licensing:KeyProtection:AutoSelectProvider=true`، TPM اول امتحان می‌شود و در نبود TPM قابل‌استفاده فرمان با `software_provider_explicit_consent_required` و ReasonCode در `stderr` متوقف می‌شود و کلیدی نمی‌سازد (D-166)؛ کلید نرم‌افزاری فقط با `--confirm-software-provider-risk` ساخته می‌شود (همان فرمان با پرچم پس از شکست TPM، یا انتخاب **صریح** Software KSP با `AutoSelectProvider=false` در هر دو سمت) و رضایت و `selectionReason` ثبت و گزارش می‌شوند. اگر InstallationId یا Provider را پس از Restart تغییر دادی، سرویس را دوباره Restart کن. (۶) با حساب Infrastructure وارد شو، `GET /api/v1/provisioning/enrollment/antiforgery` را بزن و هر دو کوکی نشست و antiforgery را نگه دار؛ سپس `POST /api/v1/licensing/installation-identity/enroll` را با همان کوکی‌ها، هدر `headerName` حاوی `requestToken` و بدنهٔ JSON شامل `confirmSoftwareProviderRisk` ارسال کن. (۷) در صفحهٔ `/licensing/activation` پاکت را نصب کن؛ این صفحه `POST /api/v1/licensing/import` را با فیلد `envelopeJson` فراخوانی می‌کند. مسیر `POST /licensing/activation` با فیلد `bundleJson` مربوط به FirstActivation است و در Development پیش‌فرض غیرفعال است: `Licensing:FirstActivation:Enabled=false`. جزئیات گام‌به‌گام و الزامات Vendor signer در [runbook چرخهٔ اول لایسنس](runbooks/FIRST-STAGING-LICENSE-CYCLE.md) آمده است. پوشش `TradeLicensedRuntimeHttpTests` در تست‌ها از evaluator جایگزینِ fixture استفاده می‌کند و معادل نصب مجوز واقعی نیست.

**Anchor ابطال آفلاین هر Installation مستقل جداست — پیش از اولین Snapshot تعیینش کن.** هر دیتابیس Development مستقل، یک Installation مستقل است و وضعیت ابطال آفلاین آن به یک Anchor محلی مقید می‌شود. با پیکربندی پیش‌فرض و در نبود TPM NV صریح (`Licensing:OfflineRevocation:Tpm`)، این Anchor فایل `offline-revocation-anchor.bin` در مسیر ثابت `%ProgramData%\Faranou\Customer\KeyProtection` است که با Windows DPAPI به InstallationId و حساب ویندوزِ پردازه مقید شده؛ مسیر جایگزین با `Licensing:KeyProtection:KeyStorageDirectory` (مسیر absolute) در پیکربندی مؤثر همان پردازه‌ای که Snapshot را اعمال می‌کند تنظیم می‌شود. **تفکیک Anchor مبتنی بر TPM:** اگر `Licensing:OfflineRevocation:Tpm` پیکربندی شده باشد، سرور به‌جای این دایرکتوری از NV Index مبتنی بر TPM استفاده می‌کند (`Tpm2NvExtendRollbackAnchor` که index را از `NvIndexOffset` می‌خواند و NV خارج از باند در مراسم TPM تأمین می‌شود) و `KeyStorageDirectory` در این حالت Anchor را جدا نمی‌کند؛ هر Installation باید NV Index تأمین‌شدهٔ **مجزای خودش** را داشته باشد — به‌اشتراک‌گذاری یک `NvIndexOffset` بین دو Installation دقیقاً همان ردِ fail-closed bootstrap را می‌سازد. راهنمای دایرکتوری جداگانه فقط برای Anchorهای DPAPI است. **هرگز یک مسیر Anchor را بین دو Installation مستقل به اشتراک نگذار:** وقتی دیتابیس A یک Snapshot پذیرفته، دیتابیس B تازه و مهاجرتشده با همان مسیر bootstrap نمی‌شود — با InstallationId متفاوت، وضعیت محافظت‌شدهٔ A با DPAPI باز نمی‌شود (`offline_revocation_anchor_unavailable`) و با InstallationId یکسان، digest غیرصفرِ Anchor با ledger خالی B جفت نمی‌شود و Snapshot با `offline_revocation_state_unavailable` (HTTP 503) رد می‌شود؛ Snapshot معتبر، ترتیب درست Migration، نشست مجاز و تلاش مجدد این ناسازگاری را ترمیم نمی‌کنند (رفتار عمدی fail-closed برای کشف rollback است و هیچ مسیر بازنشانی وجود ندارد). پس برای هر Installation مستقل، **پیش از اولین Snapshot**، یک مسیر پایدار و مجزا تعیین کن (مثلاً `Licensing__KeyProtection__KeyStorageDirectory` جداگانه در پیکربندی سرویس/پردازهٔ همان دیتابیس)، هنگام جابه‌جایی بین دیتابیس‌های Development جفت‌سازی دیتابیس↔Anchor را حفظ کن و پس از پذیرش Snapshot، مسیر یا فایل Anchor را تغییر/جابه‌جا/حذف نکن. رفتار واقعی در `DpapiProtectedRollbackAnchor` (مسیر پیش‌فرض و override) و `TpmAnchoredOfflineRevocationStateStore` (ردِ جفت‌سازی ناسازگار) پیاده‌سازی شده و با تست «دو دیتابیس مستقل با Anchor مشترک» پوشش داده شده است.

نکته: برای فعال‌سازی اولیهٔ خودکار جدول‌های Trade هنگام اجرای Visual Studio، `Database:ApplyTradeMigrations=true` (همراه `Database:ApplyMigrations=true`) در `appsettings.Development.json` روشن است (D-138)؛ این گزینه فقط در Development اثر دارد و ربطی به کنترل مجوز ندارد. پس از فعال‌سازی Trade، هر اجرای `--upgrade`، Migrationهای معوق Trade را نیز اعمال می‌کند.

## راه‌انداز خودکار محیط Development برای تست بازرگانی خارجی (Windows)

برای اینکه توسعه‌دهنده بدون اجرای دستی مجموعه‌ای از دستورات PowerShell محیط را آماده و Trade را اجرا کند، دو فایل وجود دارد: `Start-TradeDevelopment.bat` (دوبار کلیک یا اجرا از Command Prompt) و `scripts/Start-TradeDevelopment.ps1`. کتابخانهٔ توابع در `scripts/lib/TradeDevelopment.ps1` و متن پیام‌ها (انگلیسی و فارسی) در `scripts/lib/TradeDevelopment.messages.txt` است.

```powershell
Start-TradeDevelopment.bat                 # آماده‌سازی کامل و اجرای سرور
Start-TradeDevelopment.bat -CheckOnly      # فقط بررسی پیش‌نیازها، SQL Server و وضعیت دیتابیس؛ چیزی ساخته/نصب/Build نمی‌شود
Start-TradeDevelopment.bat -NoRun          # دیتابیس، ClientApp و Build آماده می‌شود ولی سرور اجرا نمی‌شود
```

**مراحل (به ترتیب):**
1. اگر `ASPNETCORE_ENVIRONMENT` یا `DOTNET_ENVIRONMENT` روی مقداری جز `Development` تنظیم شده باشد، اجرا با کد ۱۳ متوقف می‌شود؛ ابزار محیط دیگر را بی‌صدا تغییر نمی‌دهد.
2. نام دیتابیس و سرور پیش از هر اتصال بررسی می‌شود (پایین را ببینید).
3. پیش‌نیازها: `dotnet --version` در ریشهٔ مخزن (خود dotnet قاعدهٔ `global.json` و `rollForward` را اعمال می‌کند؛ نسخهٔ پیش‌انتشار یا قدیمی‌تر از `global.json` رد می‌شود)، Node.js مطابق `engines` در `ClientApp/package.json` (فعلاً ≥ 22.12) و npm.
4. SQL Server: اولین نمونهٔ قابل‌دسترس از `localhost`، `.\SQLEXPRESS`، `localhost\SQLSERVER2025`، `(localdb)\MSSQLLocalDB` (یا مقدار `FARANO_DEV_SQLSERVER` / `-ServerInstance`) با Windows Authentication. برای SQL Login، رشتهٔ اتصال کامل را در متغیر محیطی `FARANO_DEV_CONNECTIONSTRING` بدهید (نه در خط فرمان، که برای دیگران دیده می‌شود).
5. دیتابیس مستقل Development (پیش‌فرض `Farano_TradeDev`) ساخته یا شناسایی می‌شود و با Extended Property به نام `Farano.DevDatabase` علامت می‌خورد.
6. گواهی HTTPS توسعه فقط بررسی می‌شود (بخش HTTPS پایین).
7. `ClientApp`: `npm ci` فقط وقتی `node_modules` نیست یا `package-lock.json` از آخرین نصب این ابزار تغییر کرده است؛ سپس `npm run build`. بعد `dotnet build Server/Server.csproj` (با `-p:FaranouSkipClientAppBuild=true` چون ClientApp همین‌جا ساخته شد).
8. سرور با `dotnet run --no-build --no-launch-profile` در پوشهٔ `Server` اجرا می‌شود. وقتی پیام `Application started` دیده شد، آدرس برنامه دوباره چاپ و (مگر با `-NoBrowser`) مرورگر باز می‌شود. آدرس‌ها از `Server/Properties/launchSettings.json` خوانده می‌شود (پیش‌فرض `https://localhost:7301` و `http://localhost:7300`).

**تنظیمات Development-only:** دو کلید زیر فقط به‌صورت متغیر محیطی همان فرایند سرور تنظیم می‌شوند و در پایان کار برمی‌گردند؛ هیچ فایلی (از جمله `appsettings*.json`) تغییر نمی‌کند: `Database__ApplyMigrations=true`، `Database__ApplyTradeMigrations=true`. همراه آن‌ها `ASPNETCORE_ENVIRONMENT=Development` و رشتهٔ اتصال دیتابیس Development تنظیم می‌شود. چون متغیر محیطی بر User Secrets و appsettings اولویت دارد، حتی اگر User Secrets شما به دیتابیس اصلی اشاره کند، سرورِ این ابزار از دیتابیس Development استفاده می‌کند. قفل Production، `Licensing:RuntimeGate` و تنظیمات واقعی Licensing تغییر نمی‌کنند؛ هیچ متغیر محیطی یا کلید تنظیماتی نمی‌تواند Runtime Lock یا Entitlement را دور بزند.

**قواعد ایمنی دیتابیس (کد خروج ۱۴ و ۱۵):**
- نام دیتابیس باید با `_Dev`، `_TradeDev` یا `_Development` تمام شود؛ بنابراین `Farano`، `TarazAvaDb` و دیتابیس‌های سیستمی هرگز پذیرفته نمی‌شوند.
- فقط SQL Server محلی پذیرفته می‌شود، مگر با `-AllowRemoteSqlServer` (قاعدهٔ نام دیتابیس همچنان اعمال می‌شود).
- دیتابیس موجود فقط وقتی استفاده می‌شود که علامت `Farano.DevDatabase` داشته باشد یا بدون جدول کاربر باشد. دیتابیس موجودِ بدون علامت و دارای جدول، دست‌نخورده می‌ماند و اجرا با کد ۱۵ متوقف می‌شود؛ فقط اگر مطمئن هستید دیتابیس توسعهٔ خودتان است از `-AdoptExistingDatabase` استفاده کنید (فقط علامت اضافه می‌شود).
- ابزار هرگز `DROP`، `TRUNCATE`، `Reset` یا ساخت مجدد انجام نمی‌دهد و `node_modules` را هم جز در صورت نبود/تغییر قفل بازنویسی نمی‌کند؛ اجرای مجدد امن است و Migrationها فقط اگر معوق باشند اعمال می‌شوند.
- هیچ رمز پیش‌فرض یا Connection String در فایل‌ها نیست؛ رشتهٔ اتصال و هر مقدار `Password=` در Log و کنسول پوشانده می‌شود.

**HTTPS:** ابزار با `dotnet dev-certs https --check` وجود گواهی و با `--check --trust` اعتماد به آن را فقط تشخیص می‌دهد. اگر گواهی مورد اعتماد نباشد پیام روشن می‌دهد و فقط با تأیید شما (`-TrustDevCertificate` یا پاسخ `y` به پرسش تعاملی، فقط روی Windows) `dotnet dev-certs https --trust` را اجرا می‌کند که فقط اعتماد اضافه می‌کند؛ هیچ گواهی‌ای پاک (`--clean`) و هیچ تنظیم امنیتی‌ای تضعیف نمی‌شود. اگر اصلاً گواهی نباشد، فقط آدرس HTTP سرو می‌شود. اشغال‌بودن درگاه‌ها نیز هشدار داده می‌شود.

**Log و خطاها:** هر اجرا یک فایل `artifacts/dev-logs/trade-dev-<زمان>.log` می‌سازد (پوشهٔ `artifacts/` در Git نادیده گرفته می‌شود) و پیام خطا به انگلیسی و فارسی چاپ می‌شود. کدهای خروج: ۰ موفق، ۱۰ .NET SDK، ۱۱ Node/npm، ۱۲ اتصال SQL Server، ۱۳ محیط غیر Development، ۱۴ هدف دیتابیس ناامن، ۱۵ دیتابیس بیگانه، ۱۶ شکست `dotnet build`، ۱۷ شکست ClientApp، ۱۹ شکست سرور، ۲۰ پارامتر یا رشتهٔ اتصال نامعتبر.

**ورود به برنامه:** رمز پیش‌فرض وجود ندارد. حساب مدیر توسعهٔ خودتان را با `dotnet user-secrets` (`ApplicationSettings:MasterUsername` و `ApplicationSettings:MasterPassword`، طبق بخش «تنظیم اتصال پایگاه داده» همین سند) تنظیم کنید. ابزار هیچ کاربر، Company یا Tenant نمی‌سازد؛ دسترسی Trade همچنان به Company دارای Tenant و عضویت و مجوز نقش نیاز دارد (D-140)، و آماده‌شدن این داده‌ها خارج از دامنهٔ این ابزار است.

**ملاحظات:** فایل `.bat` ابتدا `powershell.exe` (Windows PowerShell 5.1، که کتابخانهٔ SQL لازم را همیشه دارد) و در نبود آن `pwsh.exe` را با `-ExecutionPolicy Bypass` فقط برای همان یک فرایند اجرا می‌کند؛ سیاست اجرای ماشین یا کاربر تغییر نمی‌کند. تست‌های ابزار: `pwsh -NoProfile -File scripts/tests/trade-development.tests.ps1` (با `FARANOU_TEST_SQLSERVER`، مثلاً از `scripts/dev/test-sqlserver.sh`، تست‌های SQL Server هم اجرا می‌شوند؛ بدون آن «اجرا نشد» گزارش می‌شوند) و در CI در Job `build-and-test` روی SQL Server واقعی اجرا می‌شوند. **وضعیت اثبات:** اجرای کامل ابزار (SQL Server 2022 در Docker، `npm ci`، Build، Migration هستهٔ برنامه و Trade، بالاآمدن سرور و اجرای مجدد) روی Linux با PowerShell 7 دیده شده است؛ اجرا روی Windows (Windows PowerShell 5.1، فایل `.bat`، Visual Studio 2026، `dotnet dev-certs https --trust` و Windows Authentication) اجرا نشده و Not Verified است.

## اجرای محلی React در Visual Studio

مسیر `/app/` از خروجی ساخته‌شدهٔ React در `Server/wwwroot/app` سرو می‌شود؛ این پوشه عمداً در Git نادیده گرفته شده است. برای جلوگیری از 404 در اجرای F5:

- در Build عادی پروژهٔ Server از داخل Visual Studio، MSBuild به‌صورت افزایشی ClientApp را Build می‌کند؛ در اولین اجرا، اگر `ClientApp/node_modules` موجود نباشد، `npm ci` اجرا می‌شود. پیش‌نیاز: Node.js و npm در PATH باشند و برای نصب اولیه بسته‌ها دسترسی به رجیستری npm وجود داشته باشد.
- برای اجرای خط فرمان، ابتدا از ریشهٔ مخزن اجرا کنید: `cd ClientApp`, سپس `npm ci` (در اولین بار) و `npm run build`؛ بعد Server را اجرا کنید. گردش انتشار همچنان باید از `scripts/publish.ps1` یا `scripts/publish.sh` استفاده کند.
- خروجی تولیدی را به Git اضافه نکنید. اجرای برنامه پس از Build همچنان محلی است و به CDN خارجی وابسته نیست.
- اگر عمداً فقط Server را Build می‌کنید و نمی‌خواهید ClientApp در Visual Studio ساخته شود، از property `FaranouSkipClientAppBuild=true` استفاده کنید؛ در این حالت باید خروجی React را جداگانه بسازید.

## کتابخانه‌های مرورگر
`Server/libman.json` مرجع نسخه LibMan است و فایل‌های مورد استفاده مرورگر داخل `Server/wwwroot/lib/` نگهداری می‌شوند. پس از تغییر نسخه، فایل‌های محلی را واقعاً به‌روزرسانی و UI را تست کنید:

```powershell
libman restore --config Server/libman.json
python scripts/check_static_assets.py
```

دستور `libman restore` به منبع دانلود وابسته است؛ پس از دریافت فایل‌ها، اجرای برنامه در حالت عادی نباید به CDN نیاز داشته باشد. فایل‌های vendored را بدون بررسی مجوز، نسخه و اثر UI جایگزین نکنید.

## EF Core migrations
در حال حاضر Migrationهای رسمی و فرایند استقرار دیتابیس باید پیش از استفاده محصولی بررسی و تثبیت شوند. Migration را بدون بازبینی مدل، SQL تولیدی، محیط هدف و نسخه پشتیبان روی دیتابیس واقعی اجرا نکنید. دستورهای مرجع پس از تثبیت فرایند:

```powershell
dotnet ef migrations list --project Infrastructure/Persistence/Infrastructure.Persistence.csproj --startup-project Server/Server.csproj
# افزودن migration فقط پس از تغییر مدل و بررسی وضعیت موجود:
# dotnet ef migrations add <DescriptiveName> --project Infrastructure/Persistence/Infrastructure.Persistence.csproj --startup-project Server/Server.csproj
```

## EF Core tooling for Trade

`TradeDbContext` از همان دیتابیس فیزیکی حسابداری استفاده می‌کند، اما schema و migration history مستقل دارد. ابزار EF را با پروژه Infrastructure اجرا کنید؛ Factory طراحی از متغیر `FARANO_TRADE_CONNECTIONSTRING` (اولویت اول)، سپس `FARANO_CONNECTIONSTRING`، `TARAZAVA_CONNECTIONSTRING` یا `ConnectionStrings__ConnectionString` استفاده می‌کند و در نبود آن‌ها فقط یک مقدار LocalDB مخصوص توسعه برمی‌گزیند. برای هر دستور متصل‌شونده به دیتابیس، اتصال آزمایشی/توسعه را صریح تنظیم کنید. هیچ دستور Migration را روی دیتابیس مشتری اجرا نکنید مگر پس از Issue و تأیید جداگانه.

```powershell
dotnet ef migrations list --project Modules/Trade/Trade.Infrastructure/Trade.Infrastructure.csproj --startup-project Server/Server.csproj --context Faranou.Modules.Trade.Infrastructure.Persistence.TradeDbContext
```

## نکته نسخه پلتفرم
هدف فعلی پروژه .NET 10 LTS است. Visual Studio 2026 نسخه 18.0 یا بالاتر برای هدف‌گذاری رسمی net10.0 لازم است. پیش از ادغام تغییرات، Restore/Build/Test در CI و روی دستگاه توسعه باید موفق باشند.


## تنظیم اتصال SQL Server برای محیط‌های مختلف

- مقدار توسعه محلی در `Server/appsettings.json` فقط از Windows Integrated Authentication استفاده می‌کند و رمز دیتابیس در Git ذخیره نمی‌شود.
- برای جایگزینی اتصال در دستگاه توسعه، از User Secrets استفاده کنید.
- برای سرور مشتری یا فضای ابری، متغیر محیطی `ConnectionStrings__ConnectionString` را در تنظیمات سرویس میزبانی تنظیم کنید؛ این مقدار بر appsettings پیش‌فرض اولویت دارد.
- برای SQL Login در محیط عملیاتی، رمز را فقط از Secret Store/Environment امن تزریق کنید؛ آن را در appsettings یا Git commit نکنید.
- تغییر Connection String فقط محل SQL Server را عوض می‌کند؛ قبل از استقرار باید Schema از طریق Migration بازبینی‌شده اعمال شود. Migration و انتقال داده هنوز بخشی از این تغییر نیست.

نمونه متغیر محیطی PowerShell برای نشست فعلی:

```powershell
$env:ConnectionStrings__ConnectionString = "Server=localhost\SQLSERVER2025;Database=Farano;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=true;"
```

## .NET 10 و Visual Studio

- مخزن به `.NET 10 LTS` و EF Core 10 ارتقا داده شده است.
- برای توسعه رسمی `net10.0` از Visual Studio 2026 نسخه 18.0 یا بالاتر استفاده کنید. نصب SDK به‌تنهایی پشتیبانی هدف‌گذاری net10.0 را به Visual Studio 2022 اضافه نمی‌کند.
- پس از نصب، از Developer PowerShell اجرا کنید: `dotnet --info`, `dotnet restore Template.sln`, `dotnet build Template.sln --configuration Release`, `dotnet test Template.sln --configuration Release`.


## Claude Code Cloud: SDK و SQL Server آزمایشی (2026-10-23)

**علت نبودن `dotnet`:** تصویر پایهٔ جلسه‌های Claude Code Cloud (Ubuntu 24.04) فقط ابزارهای از پیش‌نصب‌شدهٔ خودش را دارد و .NET SDK در آن نیست؛ مستندات رسمی Anthropic صریحاً می‌گوید ابزارهای بیرون از آن فهرست، حتی اگر رجیستری‌شان در فهرست مجاز شبکه باشد، با «Setup script» نصب می‌شوند. دامنه‌های `builds.dotnet.microsoft.com`، `api.nuget.org`، `mcr.microsoft.com` و Docker Hub در سطح شبکهٔ پیش‌فرض (Trusted) مجازند؛ مانع شبکه نیست. Docker نصب است ولی daemon پیش‌فرض بالا نمی‌آید.

**راه‌حل قابل تکرار در مخزن (بدون مسیر شخصی):**
- `scripts/dev/install-dotnet.sh`: نسخهٔ SDK را از `global.json` (`sdk.version` + `rollForward`) می‌خواند، تازه‌ترین SDK پایدار پذیرفته‌شده را از `releases.json` رسمی Microsoft پیدا می‌کند، SHA-512 را با مقدار منتشرشده تطبیق می‌دهد (ناسازگاری = توقف بدون نصب؛ این کنترل «یکپارچگی نسبت به فراداده منتشرشده» است، نه امضای دیجیتال: اعتماد به HTTPS با `builds.dotnet.microsoft.com` است و فقط همان میزبان با https پذیرفته می‌شود) و در `/usr/share/dotnet` (root) یا `~/.dotnet` نصب می‌کند و `dotnet` را به `/usr/local/bin` پیوند می‌دهد. ایدمپوتنت است؛ `--check` فقط نسخهٔ لازم را گزارش می‌کند (کد خروج ۳ = نصب نیست). با `global.json` فعلی (۱۰٫۰٫۱۰۰، `latestFeature`) در 2026-10-23 نسخهٔ `10.0.402` نصب شد؛ همان نسخه‌ای که `actions/setup-dotnet` با `10.0.x` در CI می‌گیرد.
- `scripts/dev/cloud-session-start.sh` + Hook `SessionStart` در `.claude/settings.json`: فقط وقتی `CLAUDE_CODE_REMOTE=true` است اسکریپت بالا را اجرا می‌کند (محلی هیچ کاری نمی‌کند) و هرگز جلسه را خراب نمی‌کند؛ خطا را روی stderr می‌نویسد.
- **سریع‌تر و کش‌شده (اختیاری، دستی توسط مالک حساب):** Setup script پیکربندی خود Environment است و در مخزن ذخیره نمی‌شود. در تنظیمات Environment همین دو خط را بگذارید؛ نصب یک‌بار انجام و در کش (حدود ۷ روز) نگه داشته می‌شود:
  ```bash
  #!/bin/bash
  bash scripts/dev/install-dotnet.sh || true
  ```
  (در آزمایش این محیط نصب سرد حدود ۹ ثانیه طول کشید؛ مهلت ۲۴۰ثانیه‌ای curl زیر حد ۳۰۰ثانیه‌ای Hook و حد تقریبی ۵ دقیقهٔ کش می‌ماند. نصب نیمه‌کاره با فایل نشانهٔ `.faranou-complete` تشخیص داده و در اجرای بعدی ترمیم می‌شود.) بدون این کار Hook همین نصب را در شروع هر جلسه ایدمپوتنت انجام می‌دهد.
- پس از آماده‌سازی: `dotnet --info`، `dotnet --list-sdks`.

**SQL Server واقعی (نه SQLite) برای تست‌های یکپارچه و E2E:** `scripts/dev/test-sqlserver.sh up|env|down`. کانتینر `mcr.microsoft.com/mssql/server:2022-latest` (برچسب متحرک، مثل CI) فقط روی `127.0.0.1:14333`، رمز `sa` تصادفی در فایل با مجوز ۶۰۰ بیرون از مخزن؛ اگر daemon بالا نباشد و کاربر root باشد `dockerd` را بالا می‌آورد؛ تست‌های xUnit دیتابیس‌های خودشان (`FaranouTests_CG_*`) را می‌سازند و حذف می‌کنند؛ دیتابیس E2E (`FaranouE2E`) را `--migrate` می‌سازد و تا `down` در همین سرور موقت می‌ماند. «ایزوله» یعنی نمونهٔ جدا و یک‌بارمصرف روی localhost، نه ایزولهٔ شبکه‌ای از کانتینرهای دیگر همان میزبان Docker؛ اسکریپت فقط کانتینری را حذف می‌کند که خودش با برچسب `faranou.test-sqlserver=1` ساخته است. رمز در `docker inspect` و فهرست پردازش‌های همان ماشین دیده می‌شود (رمز یک‌بارمصرف است)؛ خروجی `up`/`env` را حتماً در متغیر بگیرید و چاپ نکنید.

**Hook و مجوزها:** Hook `SessionStart` بیرون از `permissions.ask/deny` اجرا می‌شود و کد مخزن را در شروع جلسه اجرا می‌کند (در Cloud با دسترسی root). برای همین فقط وقتی `CLAUDE_CODE_REMOTE=true` است اسکریپت شروع می‌شود و تغییر `scripts/dev/*` و `.claude/*` باید مثل پیکربندی اجرایی بازبینی شود. پیشنهاد (نیازمند تصمیم مسئول مخزن، در این PR اعمال نشد): فایل `CODEOWNERS` برای `.claude/**` و `scripts/dev/**` و بازبینی اجباری.

```bash
scripts/dev/install-dotnet.sh
out="$(scripts/dev/test-sqlserver.sh up)" && eval "$out"   # FARANOU_TEST_SQLSERVER، FARANOU_REQUIRE_SQLSERVER، FARANOU_E2E_SQL
dotnet restore Template.sln
dotnet build Template.sln --no-restore --configuration Release
dotnet test Template.sln --no-build --configuration Release
# E2E (Node 22.12+؛ در CI Node 24): انتشار در مسیر موقت خارج از مخزن، Migration، Seed، Playwright
export FARANOU_E2E_PUBLISH="$(mktemp -d)/faranou-publish"
scripts/publish.sh "$FARANOU_E2E_PUBLISH"
ConnectionStrings__ConnectionString="$FARANOU_E2E_SQL" dotnet "$FARANOU_E2E_PUBLISH/Server.dll" --migrate
(cd tests/e2e && npm ci && npm run seed && npx playwright test)
scripts/dev/test-sqlserver.sh down
```
هیچ رمز یا Connection String ثابت در Git نیست. این اسکریپت‌ها جایگزین Job های CI نیستند؛ CI همچنان با Service Container همان تست‌ها را روی PR اجرا می‌کند.

## کلاینت React (`ClientApp`)
پیش‌نیاز: Node.js 22.12+ (CI: Node 24 / npm 11).

```powershell
cd ClientApp
npm ci
npm run build      # خروجی در Server/wwwroot/app؛ سپس سرور را اجرا و /app را باز کنید
npm run dev        # توسعه: http://localhost:5173/app/ ؛ /api و /Account به https://localhost:5001 پروکسی می‌شوند
```
- آدرس سرور برای پروکسی: متغیر `FARANOU_SERVER_URL`.
- خروجی Build در Git ثبت نمی‌شود (`.gitignore`)؛ در انتشار ابتدا `npm ci && npm run build` و سپس `dotnet publish` اجرا شود. اگر Build کلاینت انجام نشده باشد، `/app` پاسخ 404 می‌دهد و بقیه برنامه کار می‌کند.
- ورود از صفحه Razor `/Account/Login` انجام می‌شود؛ پس از ورود، `/app` یا پیوند «داشبورد جدید (پیش‌نمایش)» در صفحه اصلی را باز کنید.


## انتشار (Production)
```bash
scripts/publish.sh artifacts/publish          # Linux/macOS/CI
scripts/smoke-published-app.sh artifacts/publish   # اختیاری: آزمون HTTP خروجی
```
```powershell
pwsh scripts/publish.ps1 -Output artifacts\publish   # Windows (همان مراحل)
```
- ترتیب ثابت: `npm ci` ← typecheck/تست کلاینت ← `npm run build` ← بررسی آفلاین ← `dotnet publish` ← بررسی وجود `wwwroot/app/index.html`، JS، CSS، فونت و تصاویر در خروجی.
- `dotnet publish` مستقیم بدون Build کلاینت خطا می‌دهد (D-016).
- **توسعه محلی:** `npm run dev` (Vite + پروکسی به سرور) یا یک‌بار `npm run build` و سپس `dotnet run`؛ **Production:** فقط اسکریپت انتشار.
- تنظیمات جدید قابل تغییر در `appsettings`/Environment: `RateLimiting:*` و `SecurityHeaders:EnforceRazorContentSecurityPolicy`.


## سامانهٔ مرکزی Vendor: CI و بستهٔ مستقل
- تغییرات `Vendor/**`، `Vendor.sln`، تست‌های Vendor، `Licensing.Contracts` و تنظیمات SDK/NuGet در workflow مستقل `.github/workflows/vendor-ci.yml` بررسی می‌شوند؛ این کار از workflow کامل محصول مشتری جداست.
- خروجی Publish Vendor از push به `main` به‌شکل GitHub Actions artifact با مهلت نگهداری ۷ روز منتشر می‌شود. این artifact **استقرار Production نیست**؛ هنوز محیط‌های deploy، نام دامنه/TLS، secret store و رویهٔ release باید در مرحلهٔ جدا تعیین شوند.
- Workflow هیچ credential استقرار یا کلید امضایی ندارد و عملیات Sign لایسنس در GitHub Actions انجام نمی‌شود.
- `.github/CODEOWNERS` مسیرهای Vendor و قرارداد مشترک را به مالک فعلی مخزن ارجاع می‌دهد؛ این فایل به‌تنهایی بازبینی اجباری ایجاد نمی‌کند. تنظیم `Require review from Code Owners` و حداقل یک reviewer واجد دسترسی غیر از نویسنده باید در Branch protection بررسی و در تنظیمات مخزن اعمال شود.


## پیکربندی persistence سامانهٔ Vendor
- Host مستقل از متغیر با پیشوند `FARANO_VENDOR_` استفاده می‌کند. کلید اتصال دیتابیس `ConnectionStrings:VendorDb` است و نام متغیر محیطی آن `FARANO_VENDOR_ConnectionStrings__VendorDb` می‌باشد؛ هیچ مقدار پیش‌فرض یا اتصال به دیتابیس مشتری وجود ندارد.
- `/health/live` فقط liveness است و اتصال دیتابیس را بررسی نمی‌کند. هر مسیر/سرویسی که `VendorDbContext` را resolve کند در نبود connection string با خطای تنظیمات عمومی fail-closed می‌شود؛ مقدار connection string نباید در log ثبت شود.
- برای ابزارهای EF Core نیز همین متغیر باید به یک **دیتابیس مخصوص Vendor** اشاره کند. کارخانهٔ طراحی عمداً اتصال پیش‌فرض (local/customer) ندارد.
- در محیط توسعه، پس از تنظیم متغیر امن، فهرست Migrationها را با فرمان زیر بررسی کنید:
  `dotnet ef migrations list --project Vendor/Vendor.Persistence/Vendor.Persistence.csproj --startup-project Vendor/Vendor.Persistence/Vendor.Persistence.csproj --context VendorDbContext`
- پیش از اعمال در محیط Production، SQL script قابل بازبینی تولید و مرحله‌بندی deployment/backup طبق راهنمای عملیات اجرا شود؛ Migrationهای Vendor هیچ‌گاه روی دیتابیس مشتری اجرا نمی‌شوند.


## نسخهٔ SDK در CI
- برای reproducibility، `.github/workflows/dotnet.yml` فعلاً از SDK `10.0.402` استفاده می‌کند؛ این نسخه در workflow مستقل Vendor نصب و آزموده شد، در حالی‌که انتخاب خودکار `10.0.x` در 2026-10-25 به دانلود `10.0.403` و `10.0.14` با HTTP 409 برخورد کرد (Issue #108).
- این pin جایگزین ارتقای امنیتی معمول نیست: هنگام انتشار و دسترس‌پذیری پایدار SDK patch جدید، با Issue/PR جدا، `dotnet-version` و `global.json` را هماهنگ و همهٔ تست‌های CI را اجرا کنید. صرف سبزشدن Setup کافی نیست.
