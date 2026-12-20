> **سیاست جاری تأیید Vendor (D-109، 2026-11-19):** نسخه اول تک‌اپراتوره است؛ همان مدیر مجاز می‌تواند درخواست را ثبت و تأیید کند. این سیاست در PR #724 پیاده و در main ادغام شده است؛ PR #723 منبع تصمیم/راهنمای اولیه بود و merge نشده است. MFA، RBAC، Audit، کنترل RowVersion/concurrency و fail-closed حفظ می‌شوند.

# سامانهٔ مرکزی فروشندهٔ فرانو

## وضعیت جاری Vendor — 2026-11-26

- **main و CI:** `main@bb8ac69440419e9d9c0a38e353e19796e5677d27`؛ هر ۱۶ Check Run موفق‌اند: .NET CI (۷ Job)، Vendor CI (۴ Job)، Semgrep (۱ Job) و CodeQL (۴ تحلیل). PR #793 که وضعیت Windows Service را مستند کرد، با همین SHA ادغام شده است.
- **فروش/پرداخت و Amendment (#393):** چرخه سفارش/پرداخت/مطالبات در PR #722، UI فارسی RTL در #738 و درخواست Amendment/Approval/Signing/sequence+1 نصب‌محور در #739 در main هستند. Payment از Issuance مستقل است (D-108). Company-scoped Module/Feature/UserSeat تا binding معتبر #392 مسدود است؛ Delivery/ACK/Applied tracking اختصاصی Amendment تا تصویب قرارداد S-B شروع نمی‌شود.
- **Provisioning و CompanyReference (#228/#392):** intent، signing/export، ACK intake سمت Vendor و mapping/Apply در کد وجود دارند؛ Gate صدور v5 همچنان fail-closed و default-off است. Bootstrap مستقل TenantOwner، اجرای Migration مشتری روی Staging و Restore/Clone عملیاتی انجام نشده‌اند.
- **Signer مرکزی (#236):** Windows CNG/Certificate Store با MachineKey غیرقابل‌استخراج و AssuranceLevel=SoftwareProtected طبق D-107 و Runbook در main هستند. Key Ceremony واقعی، ACL سرویس، Trust Store، rotation/overlap و recovery روی میزبان هدف هنوز Not Verified است. D-055/D-057 برای offline revocation و Customer anti-rollback جدا هستند.
- **Approval (#214، D-109):** self-approval اپراتور مجاز در Vendor V1 پذیرفته شده؛ الزام دو کاربر متفاوت وجود ندارد. Permission، MFA، RowVersion، Audit و fail-closed حفظ می‌شوند.
- **Customer consumer (#235):** verifier/Apply/ACK پایه وجود دارد؛ trust distribution/rotation، readiness/audit پایدار، retry/error semantics و آزمون Staging دو میزبان/دو OS باقی‌اند و باید در PR مستقل Customer-side انجام شوند.
- **Audit checkpoint (#107):** hash-chain، قرارداد sink، Development/Test file store و Production startup guard fail-closed موجودند؛ sink مستقل Production با failure domain/identity جدا، retention/immutability و recovery drill هنوز انتخاب و provision نشده است.
- **Windows Service / Deployment (#768):** PR #787 Native Windows Service lifetime را برای `Farano Vendor` و `Farano Customer` اضافه کرد؛ PR #793 مستندات را هم‌تراز کرد. CI پس از Merge هر دو موفق است؛ نصب واقعی سرویس، هویت/ACL، SQL grants، HTTP smoke و Staging هنوز Not Verified هستند.
- **Production readiness:** Not Ready تا تکمیل #392، آزمون عملیاتی CNG، trust/rotation در #235، sink مستقل #107 و sync/recovery #394. هیچ KMS/HSM، credential یا کلید واقعی فرض یا در repo/log ثبت نشده است.

---

---


## Snapshot تاریخی — وضعیت Vendor (2026-10-28، پس از PR #226)

- **UI و CRUD تجاری:** مدیریت مشتری، نصب، قرارداد Draft و metadata لایسنس به API واقعی Vendor متصل است؛ کنترل‌های سمت سرور شامل permission/resource authorization، antiforgery، RowVersion و audit هستند.
- **Maker-checker و صدور لایسنس:** PRهای #217–#224 در main ادغام شده‌اند. پاکت امضاشده، key ID، الگوریتم، هش payload و sequence در دیتابیس Vendor ذخیره می‌شوند؛ وضعیت لایسنس، تصمیم approval و رویدادهای audit در تراکنش واحد ثبت می‌شوند. تست SQL Server برای صدور موفق، rollback در شکست audit، تعارض sequence و رقابت هم‌زمان وجود دارد.
- **Signer تولیدی هنوز موجود نیست:** `UnavailableLicenseSigningProvider` پیش‌فرض fail-closed است. تأیید صدور تا زمان پیکربندی KMS/HSM یا سرویس امضای امن، به‌درستی با 503 متوقف می‌شود. هیچ کلید خصوصی در repo/CI/artifact/customer install قرار نمی‌گیرد.
- **ابطال آفلاین هنوز پیاده‌سازی نشده:** تغییر Status در Vendor به‌تنهایی لایسنس صادرشدهٔ آفلاین را باطل نمی‌کند. پروتکل امضاشدهٔ ابطال و اعتبارسنجی در مصرف‌کنندهٔ لایسنس، مانع جداگانهٔ انتشار است.
- **آزمون E2E و امنیت:** PR #226 مشکل race در navigation آزمون Playwright ورود را رفع کرد؛ .NET CI شامل Browser tests روی SQL Server، publish Linux/Windows، build/test، secret scan و تست‌های کلاینت موفق است.
- **Audit:** زنجیرهٔ hash و کنترل‌های نسخه‌بندی موجودند؛ checkpoint مستقل immutable با credential جدا، runbook، backup/restore و کنترل عملیاتی هنوز Production blocker هستند.
- **مرز داده:** پنل Vendor فقط control-plane تجاری خودش را مدیریت می‌کند. ایجاد شرکت حسابداری، دیتابیس یا اعتبارنامهٔ مشتری از این فرم‌ها انجام نمی‌شود و نیازمند معماری provisioning مستقل است.

این پوشه میزبان مستقل سامانهٔ فروشنده است و از برنامهٔ حسابداری مشتری جدا نگه داشته می‌شود.

> بندهای زیر سابقهٔ توسعه‌اند؛ برای وضعیت تأییدشدهٔ فعلی به بخش بالای همین سند رجوع کنید.

## وضعیت

- **پوستهٔ اولیهٔ Vendor UI در PR #127 ادغام شده است؛ این به معنی آمادگی Production نیست.** شاخهٔ `feat/issue-128-vendor-passkey-mfa-ui` اکنون ورود Passkey/WebAuthn، ثبت Passkey و راه‌اندازی/تأیید TOTP را به endpointهای موجود متصل می‌کند؛ این پیگیری هنوز CI تازه و بازبینی مرورگری لازم دارد. UI مستقل React/TypeScript strict/Vite/Tailwind با lockfile مستقل و assetهای محلی در `Vendor.Host/wwwroot` ساخته می‌شود. فهرست‌ها و عملیات مشتری/نصب/قرارداد Draft/metadata لایسنس Draft به API واقعی متصل‌اند؛ ویرایش metadata قرارداد و لایسنس فقط در Draft مجاز است. هیچ آمار تجاری ساختگی نمایش داده نمی‌شود.

- اسکلت اولیهٔ Host روی `net10.0` ایجاد شده است.
- `/health/live` فقط زنده‌بودن فرایند وب را اعلام می‌کند؛ وضعیت دیتابیس یا جزئیات عملیاتی را افشا نمی‌کند.
- لایهٔ persistence مستقل (`VendorDbContext`، جداول Identity مجزا، `VendorAuditEvents` و Migration اولیه) در PR #102 ادغام شده است؛ CI آن PR هماهنگی مدل/Snapshot را بررسی کرده است. Issue #117 پوشش تکمیلی اجرای Migration روی SQL Server واقعی و ثبت storeهای Identity را اضافه می‌کند. تا سبز شدن CI آن PR، اجرای Migration روی SQL Server در تست اختصاصی `NotVerified` است.
- APIهای MFA/passkey/TOTP و گارد عمومی دسترسی در Host وجود دارند. اجبار تغییر گذرواژهٔ اولیه در PR #160 و زیرساخت RBAC/گارد منبع‌محور در PR #162 ادغام شده‌اند. PR #164 ادغام شده است: موجودیت‌های VendorCustomer، VendorInstallation، VendorContract و VendorLicense، Migration مستقل Vendor، APIهای فهرست/جزئیات و ایجاد رکوردها، ممیزی تراکنشی عملیات ایجاد و evaluator منبع‌محور مبتنی بر رکورد پایدار در main قرار دارند. صفحه‌بندی bounded برای endpointهای فهرست در main قرار دارد. Issue #168 لبه‌های offset/ترتیب را اصلاح می‌کند و Issue #169 اتصال فهرست‌های تجاری به UI واقعی را در حال انجام دارد؛ هیچ‌کدام تا CI سبز Verified محسوب نمی‌شوند. Issue #171 شاخهٔ ویرایش امن با RowVersion و انتقال محدود وضعیت مشتری/نصب را پیاده‌سازی می‌کند؛ تا CI سبز و ادغام، این قابلیت Verified نیست. UI تجاری در PR #170 است و CI آن سبز شده اما هنوز Draft باقی مانده (تبدیل به Ready در اتصال GitHub با خطای مجوز رد شد). آزمون‌های کامل cross-resource، checkpoint مستقل، maker-checker، صدور امضای لایسنس و KMS/HSM هنوز کامل نیستند.
- این اسکلت برای Production آماده نیست.

## توسعه و آزمون

از ریشهٔ مخزن:

```bash
dotnet restore Vendor.sln
dotnet build Vendor.sln --no-restore --configuration Release
dotnet test Vendor.sln --configuration Release
dotnet run --project Vendor/Vendor.Host/Vendor.Host.csproj
```

پس از اجرا، مسیر `/health/live` باید HTTP 200 برگرداند.

## استقرار ابری و سرور اختصاصی

Host عمداً به ارائه‌دهندهٔ ابری خاصی وابسته نیست. در هر دو محیط:

- تنظیمات عملیاتی از Configuration Providers و متغیرهای محیطی/Secret Store محیط استقرار تأمین شوند.
- TLS باید در Host یا reverse proxy مورد اعتماد و مستندشده برقرار باشد.
- فقط proxyهای شناخته‌شده در صورت نیاز پیکربندی شوند؛ این اسکلت فعلاً forwarded headers را فعال نمی‌کند.
- حساب سرویس با حداقل مجوز اجرا شود و دسترسی شبکه/دیتابیس تا زمان طراحی مرحلهٔ بعدی باز نشود.
- کلید خصوصی امضا در این برنامه/مخزن قرار نمی‌گیرد؛ Production باید در مرحلهٔ مجزا با KMS/HSM و مجوز فقط‌امضا fail-closed شود.
- از انتشار عمومی endpointهای مدیریتی یا health checkهای جزئیات‌دار خودداری شود.

## مرز امنیتی

`Vendor.sln` مستقل است. برنامهٔ مشتری نباید به پروژه‌های Vendor ارجاع دهد؛ تنها قرارداد مشترک مجاز در مراحل بعدی `Licensing.Contracts` است. دیتابیس مشتری و Migrationهای آن خارج از این Solution باقی می‌مانند.


## CI و بستهٔ build
- `.github/workflows/vendor-ci.yml` به تغییرات Vendor/Contracts و تنظیمات build واکنش نشان می‌دهد و Restore/Build/Test مستقل را اجرا می‌کند.
- فقط push به `main` artifact خروجی `dotnet publish` را تولید می‌کند؛ artifact موقت ۷ روز نگه داشته می‌شود. این مرحله Deploy واقعی نیست و هیچ credential یا کلید امضایی استفاده نمی‌کند.
- workflow مستقل Vendor جایگزین گاردهای مشتری نیست؛ انتشار مشتری همچنان توسط `.github/workflows/dotnet.yml` و اسکریپت‌های publish اعتبارسنجی می‌شود.


## اتصال دیتابیس Vendor
- متغیر محیطی: `FARANO_VENDOR_ConnectionStrings__VendorDb` (به یک دیتابیس مستقل Vendor). `AddVendorPersistence` در مرحلهٔ Issue #117، DbContext و storeهای Identity را از همین اتصال ثبت می‌کند؛ هیچ fallback به تنظیم اتصال برنامهٔ مشتری مجاز نیست.
- هیچ connection string پیش‌فرض، seed مدیر، ثبت‌نام عمومی یا endpoint مدیریتی ناشناس وجود ندارد.

### فرم محلی Development و اجرای Visual Studio (Issues #797, #802, #814)
- پروفایل Visual Studio پروژه `Vendor.Host` مرورگر را به `https://localhost:5001/` می‌فرستد. اگر اتصال ذخیره‌شده یا پیکربندی‌شده موجود نباشد، Host در setup-only mode ریشه را به `/development/database-setup` هدایت می‌کند؛ اگر اتصال موجود باشد، UI عادی Vendor از ریشه سرو می‌شود. بنابراین یک launch URL برای هر دو وضعیت کافی است و نباید پروفایل را دستی بین دو مسیر تغییر داد.
- فرم setup فقط در Windows + Development + پرچم صریح launch profile فعال است. صفحه/APIها loopback-only هستند. عملیات تغییردهنده همچنان به console challenge همان پردازه، Origin، antiforgery و rate limit نیاز دارند.
- فرم Windows Integrated یا SQL Login را می‌پذیرد، ورودی سرور/instance و دیتابیس را اعتبارسنجی می‌کند، ابتدا اتصال را می‌آزماید و با Provisioning هفت‌مرحله‌ای دیتابیس Vendor را ایجاد/بررسی، Migrationهای Vendor را اعمال و هویت Runtime کم‌اختیار را ایجاد و تأیید می‌کند. این عملیات فقط Vendor DB را هدف می‌گیرد؛ Customer DB را لمس نمی‌کند.
- اتصال Runtime پس از Provisioning در Windows Credential Manager همان کاربر ذخیره می‌شود. تنظیم صریح Environment/Configuration بر مقدار ذخیره‌شده اولویت دارد و UI این منبع را نشان می‌دهد؛ Save/Delete در صورت وجود منبع صریح غیرفعال است.
- در صورت اشغال پورت 5001، ابتدا اجرای قبلی Vendor را از همان Visual Studio با Stop ببندید. اگر پردازه از ترمینال دیگری باقی مانده است، PID و نام پردازه را با `Get-NetTCPConnection -LocalPort 5001 -State Listen` و `Get-Process -Id <PID>` بررسی کنید؛ فقط پس از شناسایی، همان پردازه را متوقف کنید. از بستن تصادفی پردازه‌ها خودداری کنید.
- خطای 401 روی مسیر setup پس از آماده‌شدن دیتابیس به معنی خرابی دیتابیس نیست: در full-host mode مسیر setup پشت سیاست احراز هویت مدیر قرار دارد. از ریشه `/` وارد UI عادی شوید؛ launch profile نیز اکنون همین مسیر را باز می‌کند.
- اگر صفحه setup با 401 باز شد، پروفایل قدیمی یا URL دستی هنوز روی مسیر setup است. آدرس ریشه را باز کنید و پروفایل جدید را پس از دریافت این تغییرات Build/Reload کنید.
- فرم از دارایی‌های محلی embedded استفاده می‌کند؛ UI اصلی Vendor در `Vendor/Vendor.Web` با React/TypeScript/Tailwind و bundle محلی ساخته می‌شود. هیچ CDN یا وابستگی runtime خارجی مجاز نیست.

### ایجاد اولین مدیر Vendor (one-time bootstrap)
- هیچ نام کاربری/ایمیل یا گذرواژه seed/default وجود ندارد. دیتابیس آماده‌شده به‌تنهایی حساب مدیر ایجاد نمی‌کند.
- **مسیر اصلی (ویزارد گرافیکی تحت وب):** پس از Restart کردن `Vendor.Host`، کافی است ریشهٔ `/` را در مرورگر باز کنید. در نبود مدیر فعال، ویزارد گرافیکی ۴ مرحله‌ای «راه‌اندازی اولیه فرانو» بدون نیاز به دستورات PowerShell باز می‌شود (تعریف حساب مدیر مرکزی، اسکن QR محلی TOTP، دریافت ۸ کد بازیابی یک‌بارمصرف و قفل خودکار دائمی پس از تکمیل). در محیط‌های شبکه‌ای و Production تنظیم `FARANO_VENDOR_Bootstrap__Secret` (حداقل ۳۲ بایت) روی سرور پیش‌نیاز اجرای ویزارد است.
- **مسیر خط فرمان نگه‌داری (سرورهای بدون مرورگر):** در ترمینال تعاملی PowerShell از ریشه مخزن نیز می‌توانید فرمان زیر را اجرا کنید:
  ```powershell
  $bootstrapSecret = Read-Host 'Choose a one-time bootstrap secret (at least 32 characters)' -AsSecureString
  $env:FARANO_VENDOR_Bootstrap__Secret = [Net.NetworkCredential]::new('', $bootstrapSecret).Password
  try { dotnet run --project .\Vendor\Vendor.Host\Vendor.Host.csproj -- bootstrap-admin } finally { Remove-Item Env:FARANO_VENDOR_Bootstrap__Secret -ErrorAction SilentlyContinue; Remove-Variable bootstrapSecret -ErrorAction SilentlyContinue }
  ```
- فرمان به‌صورت خودکار اتصال موجود در Windows Credential Manager کاربر جاری را می‌خواند، مگر آنکه Environment/Configuration اتصال صریح‌تری ارائه کند. در غیر این صورت `FARANO_VENDOR_ConnectionStrings__VendorDb` را از محیط امن تنظیم کنید.
- `Read-Host -AsSecureString` راز یک‌بارمصرف را بدون نمایش از شما می‌گیرد و فقط در متغیر محیطی همان ترمینال قرار می‌دهد؛ این روش در Windows PowerShell 5.1 و PowerShell 7 کار می‌کند. نخستین پرسش `bootstrap-admin` یعنی `Enter the one-time bootstrap secret:` همین راز را دوباره به‌صورت مخفی می‌خواهد؛ همان مقدار را تایپ کنید. پس از پایان فرمان، متغیر محیطی و متغیر PowerShell پاک می‌شوند.
- راز bootstrap حداقل ۳۲ بایت است (۳۲ نویسهٔ انگلیسی یا بیشتر)، به‌صورت آرگومان command دریافت نمی‌شود، چاپ یا Log نمی‌شود و نباید در فایل، چت یا گزارش ثبت شود. نام کاربری، ایمیل و گذرواژه (با تکرار) به‌صورت تعاملی گرفته می‌شوند؛ گذرواژه مخفی است. URI TOTP فقط در کنسول تعاملی نمایش داده می‌شود و باید در authenticator مورد اعتماد ثبت و با کد جاری تأیید شود.
- پس از تأیید TOTP، حساب فعال و نقش اولیه `Vendor.SuperAdmin` با مجوزهای کاتالوگ به آن اختصاص داده می‌شود؛ `MustChangePassword=true` است و نخستین ورود باید گذرواژه را تغییر دهد. هیچ endpoint ثبت‌نام عمومی وجود ندارد.
- فرمان فقط با SQL Server و ترمینال تعاملی کار می‌کند. پنجره Output ویژوال استودیو یا ورودی/خروجی redirect‌شده مناسب نیست؛ از Visual Studio Terminal یا PowerShell استفاده کنید.
- اگر اجرای bootstrap در مرحلهٔ MFA قطع شود، حساب pending غیرفعال می‌ماند و اجرای مجدد با همان نام کاربری و گذرواژه می‌تواند enrollment را بازیابی کند. پس از تکمیل موفق، اجرای مجدد fail-closed است.

## احراز هویت Vendor — Issue #103 (شاخهٔ در حال بازبینی)
- APIهای پایهٔ password→TOTP، passkey sign-in/enrollment، TOTP setup/confirmation، session/me و logout با ASP.NET Core Identity 10 در شاخه پیاده‌سازی شده‌اند؛ تا CI سبز و ادغام، Production-verified نیستند.
- password-only برای حساب فاقد MFA رد می‌شود؛ کوکی موقت TOTP به‌تنهایی مجوز دسترسی به APIهای محافظت‌شده نیست.
- Passkey assertion قبل از صدور نشست بررسی می‌شود؛ مدیر باید فعال باشد و شمارندهٔ credential به‌روزشده ذخیره شود.
- کوکی‌ها host-only با پیشوند __Host-، Secure، HttpOnly، SameSite=Strict و عمر کوتاه‌اند. همهٔ POSTهای auth ضدجعل درخواست دارند و تلاش‌های credential بر اساس IP محدود می‌شوند.
- Production به مسیر پایدار و مستقل Data Protection و دامنهٔ صریح passkey نیاز دارد؛ AllowedHosts wildcard ممنوع است.
- bootstrap نخستین مدیر به‌صورت فرمان تعاملی یک‌بارمصرف `bootstrap-admin` پیاده‌سازی شده است؛ UI ورود و MFA نیز در Vendor.Web موجود است. RBAC ریزدانه، maker-checker برای جریان‌های مشخص و سرویس checkpoint ممیزی همچنان مسیرهای تکمیلی مستقل دارند.


## Migration ثبت‌شده برای Passkey
- Migration `20261026045412_VendorAddPasskeySupport` و تغییرات `VendorDbContextModelSnapshot` اکنون در source ثبت شده‌اند؛ workflow دیگر Migration تولید نمی‌کند و فقط `dotnet ef migrations has-pending-model-changes` را اجرا می‌کند.
## زنجیرهٔ ممیزی Vendor — Issue #105
- شاخهٔ کاری `security/issue-105-vendor-audit-chain` سرویس `IVendorAuditWriter` و verifier را اضافه می‌کند؛ تا ادغام PR و CI موفق، این قابلیت در وضعیت `NotVerified` است.
- Writer فقط شناسه‌های محدود و متادیتای allow-listed می‌پذیرد؛ `MetadataJson` آزاد عمداً از درخواست حذف شده است. زمان از `TimeProvider` می‌آید و canonical hash نسخه‌دار SHA-256 روی فیلدهای ثابت و `PreviousHash` محاسبه می‌شود.
- append با `sp_getapplock` در تراکنش SQL Server سریال می‌شود تا چند نمونهٔ Host یک شاخهٔ واحد بسازند. verifier ریشهٔ چندگانه، والد گمشده، fork، چرخه، رخداد جداشده و تغییر محتوا را گزارش می‌کند.
- **محدودیت امنیتی:** زنجیره در همان دیتابیس مانع DBA دارای مجوز بازنویسی نمی‌شود. مجوز SQL مخصوص درج، اعتبارسنجی دوره‌ای و checkpoint/export مستقل به مقصدی با مجوز جداگانه همچنان قبل از استفادهٔ Production لازم‌اند.
- هیچ endpointی هنوز این writer را صدا نمی‌زند؛ wiring به Host پس از تکمیل مسیر ورود/MFA و bootstrap، در PR مستقل انجام می‌شود.

## رابط مستقل Vendor — Issue #126

- پروژه UI مستقل: Vendor/Vendor.Web؛ dependencyها و package-lock.json مستقل از ClientApp هستند. کامپوننت‌های shadcn/ui به‌صورت source-owned در خود پروژه Vendor نگهداری می‌شوند.
- توسعه محلی: از Vendor/Vendor.Web اجرا کنید: npm ci، سپس npm run dev. برای proxy به Host، مقدار FARANO_VENDOR_SERVER_URL را به آدرس HTTPS واقعی Host تنظیم کنید.
- Build: npm run typecheck، npm test و npm run build. خروجی build مستقیماً به Vendor/Vendor.Host/wwwroot نوشته می‌شود و در publish مستقل Host بسته‌بندی می‌شود.
- هیچ CSS/JS/font/icon از CDN بارگیری نمی‌شود. فعلاً فونت‌های سیستم استفاده می‌شوند تا Host مستقل به دارایی‌های مشتری وابسته نباشد.
- ورود از endpointهای /api/auth/antiforgery، /api/auth/password، /api/auth/totp/verify، /api/auth/me و /api/auth/logout استفاده می‌کند. توکن CSRF فقط در حافظه نگهداری می‌شود؛ credential یا توکن در Web Storage ذخیره نمی‌شود.
- Host فایل‌های استاتیک و SPA routeهای UI را سرو می‌کند، اما مسیرهای ناشناخته /api/* و /health/* به صفحه SPA بازنویسی نمی‌شوند.
- این UI به معنی تکمیل bootstrap، RBAC، maker-checker، audit checkpoint یا آمادگی Production نیست. قبل از فعال‌سازی عملیات تجاری، Issueهای امنیتی وابسته و APIهای واقعی باید تکمیل شوند.


### Vendor UI performance guardrails
- خروجی تولیدی Vite به‌صورت local bundle سرو می‌شود؛ CSS/JS/font/icon از CDN خارجی بارگیری نمی‌شود.
- فایل‌های hashدار `wwwroot/assets` با `Cache-Control: public,max-age=31536000,immutable` کش می‌شوند؛ `index.html` با `no-store` سرو می‌شود تا نسخه‌های جدید فوراً به assetهای hashدار جدید اشاره کنند.
- Vendor CI سقف gzip برای bundle اصلی JavaScript برابر 100 KiB و CSS برابر 20 KiB را کنترل می‌کند. اندازهٔ مشاهده‌شده در build قبلی 90.03 KiB JS و 7.29 KiB CSS بود؛ گارد تازه باید در CI بعدی تأیید شود.
- این اعداد اندازهٔ فایل هستند و جایگزین اندازه‌گیری Lighthouse، Core Web Vitals یا تست شبکه در مرورگر واقعی نیستند.


### پیگیری Issue #128 — احراز هویت و CI
- رابط passkey از WebAuthn بومی مرورگر و endpointهای موجود Host استفاده می‌کند؛ تبدیل Base64URL و serialization در UI انجام می‌شود و اعتبارسنجی نهایی همچنان مسئولیت سرور است.
- ثبت Passkey و راه‌اندازی/تأیید TOTP به نشست MFA معتبر نیاز دارند. کلید مشترک TOTP فقط در state صفحه نگه‌داری می‌شود و پس از تأیید یا لغو پاک می‌شود؛ پاسخ‌های auth/enrollment با `no-store` سرو می‌شوند.
- UI برای مرورگر ناسازگار/اتصال غیرامن پیام روشن می‌دهد؛ هیچ وابستگی runtime خارجی اضافه نشده است.
- Vendor CI در main روی run 40279335977 شکست خورد: تست SPA مسیر مشتری را اشتباهاً 404 انتظار داشت و connection string تست با نام دیتابیس مورد انتظار تست احراز هویت هم‌خوان نبود. Issue #128 هر دو را اصلاح می‌کند بدون حذف یا تضعیف تست.
- وضعیت این تغییرات تا اجرای Vendor CI روی PR #128: **Implemented in branch / Not yet Verified**.


## Issue #130 — استاندارد RTL فارسی و کمبوباکس قابل مدیریت
- فایل `Vendor/Vendor.Web/index.html` از قبل `lang="fa"` و `dir="rtl"` داشت؛ این مبنا حفظ شد.
- استایل Vendor اکنون جهت/تراز فارسی را صریح می‌کند و برای کنترل‌های جهت‌دار از خواص منطقی CSS استفاده می‌کند. نام کاربری با `dir="auto"` برای متن فارسی/لاتین و رمز عبور و OTP با جهت LTR تعریف می‌شوند تا تایپ فنی به‌هم نریزد.
- کامپوننت `ManagedSelect` برای فرم‌های Vendor اضافه شد: انتخاب اولین گزینه معتبر به‌صورت پیش‌فرض، امکان مقدار کنترل‌شده، label و پیام خطای دسترس‌پذیر، و نمایش «افزودن گزینه» فقط با `canManageOptions` و callback صریح.
- این کامپوننت خودش گزینه‌ها را ذخیره نمی‌کند؛ مجوز باید از API سمت سرور بیاید و callback باید به endpoint واقعی متصل شود. هیچ API یا CRUD تجاری جعلی در این مرحله اضافه نشده است.
- مرز معماری: شرکت‌های حسابداری (از جمله مستقل/مادر/زیرمجموعه) متعلق به دیتابیس نصب مشتری‌اند، نه دیتابیس تجاری Vendor. Vendor مشتری تجاری، نصب و مجوز را مدیریت می‌کند. ایجاد شرکت حسابداری از پنل مرکزی بدون طرح provisioning مستقل و تأییدشده انجام نمی‌شود.
- تست‌های جدید برای جهت RTL، پیش‌فرض اولین گزینه، تغییر انتخاب، پنهان بودن مدیریت گزینه بدون مجوز و پیام خطا اضافه شده‌اند.
- اعتبارسنجی محلی در این محیط اجرا نشد؛ وضعیت تا نتیجه Vendor CI روی PR **Implemented / Not yet Verified** است.


## بازبینی پس از ادغام‌ها — ثبت Identity
- در `main` یک ثبت `AddIdentityCore<VendorAdminUser>` در `Vendor.Persistence/DependencyInjection.cs` و ثبت دوم در `Vendor.Host/Program.cs` مشاهده شد. شاخهٔ `fix/vendor-identity-registration-single-source` ثبت تکراری Host را حذف کرده و تنظیمات Identity و providerهای لازم را در Persistence متمرکز می‌کند.
- تا اجرای Vendor CI و integration testهای SQL Server، این اصلاح **Not verified** است؛ Production-ready اعلام نمی‌شود.

- **اصلاح migration Passkey:** بازبینی پس از merge نشان داد فایل Designer migration مربوط به Passkey در `main` وجود نداشت؛ PR #132 آن را اضافه کرده و تست SQL Server را برای اعمال migration و وجود جدول Passkey گسترش می‌دهد. تا Vendor CI سبز نشود، این اصلاح تأییدشده نیست.

## راه‌اندازی امن اولین مدیر Vendor — Issue #113
- دستور `bootstrap-admin` یک حالت command-mode است؛ هیچ endpoint عمومی برای ساخت مدیر اضافه نشده است و در این حالت HTTP Host اجرا نمی‌شود.
- پیش‌نیازها: دیتابیس مستقل Vendor از قبل با Migrationهای Vendor آماده باشد؛ `FARANO_VENDOR_ConnectionStrings__VendorDb` و راز تصادفی یک‌باره `FARANO_VENDOR_Bootstrap__Secret` از Secret Store/Environment تأمین شوند. راز باید حداقل ۳۲ بایت باشد و هرگز به‌عنوان آرگومان command یا در فایل tracked قرار نگیرد.
- فرمان: `dotnet Faranou.Vendor.Host.dll bootstrap-admin` (از پوشهٔ انتشار Vendor). راز bootstrap و گذرواژه با ورودی مخفی دریافت می‌شوند؛ نام کاربری و ایمیل تعاملی هستند. URI حاوی TOTP فقط در کنسول تعاملی نمایش داده می‌شود.
- حساب ابتدا غیرفعال ساخته می‌شود. تنها پس از ثبت کلید authenticator و تأیید کد واقعی TOTP، `TwoFactorEnabled` و `IsEnabled` فعال می‌شوند. pending account به نشست مدیریتی دسترسی ندارد.
- SQL Server application lock عملیات bootstrap را بین چند فرایند سریال می‌کند. اگر فرایند هنگام ثبت TOTP قطع شود، حساب pending باقی می‌ماند؛ اجرای مجدد با همان نام کاربری و گذرواژه می‌تواند enrollment را بازیابی کند. بعد از تکمیل موفق، اجرای مجدد fail-closed است.
- رویدادهای pending-created، TOTP-rejected و completed به زنجیرهٔ ممیزی Vendor افزوده می‌شوند. راز bootstrap، گذرواژه و کد TOTP در audit/log نوشته نمی‌شوند.
- این مرحله به‌تنهایی سامانه را Production-ready نمی‌کند: RBAC ریزدانه، maker-checker، checkpoint مستقل ممیزی، تغییر اجباری گذرواژه (در صورت نیاز)، مدیریت مشتری/قرارداد/لایسنس و KMS/HSM هنوز مسیرهای مستقل دارند. هیچ Migration یا دیتابیس مشتری تغییر نمی‌کند.


### قرارداد صفحه‌بندی APIهای فهرست (Issue #165)
- endpointهای فهرست مشتری، نصب، قرارداد و لایسنس از `page` و `pageSize` پشتیبانی می‌کنند؛ پیش‌فرض صفحه 1 و اندازه 25 است و اندازه صفحه حداکثر 100 خواهد بود.
- پاسخ صفحه‌بندی شامل `items`, `page`, `pageSize`, `totalCount`, `totalPages`, `hasPreviousPage` و `hasNextPage` است. مصرف‌کننده‌ها باید پاسخ را به‌عنوان envelope صفحه‌بندی بخوانند، نه آرایه خام.
- وضعیت: قرارداد صفحه‌بندی در main موجود است؛ اصلاحات مرزی در PR #168 و اتصال UI در Issue #169 جداگانه در حال بررسی‌اند. این تغییرها Migration دیتابیس مشتری ایجاد نمی‌کنند.


## Audit chain lookup indexes (Issue #202)
- Migration 20261027190000_VendorAuditChainIndexes adds IX_VendorAuditEvents_PreviousHash and unique IX_VendorAuditEvents_EventHash for Vendor-only audit chain lookups. PR #203 merged this migration after the SQL Server integration suite and EF pending-model-change guard passed in Vendor CI and .NET CI.


## متادیتای حق لایسنس — پیگیری تکمیلی

- شاخهٔ `feat/vendor-license-entitlements` فیلدهای `LicenseKind`، `MaxCompanies`، `SubsystemsJson`، `GraceDays` و `LastIssuedSequence` را به مدل مستقل Vendor اضافه می‌کند. Migration فقط جدول `VendorLicenses` در دیتابیس Vendor را تغییر می‌دهد و هیچ جدول یا Migration حسابداری مشتری را لمس نمی‌کند.
- نوع `term` الزاماً تاریخ پایان دارد؛ نوع `perpetual` تاریخ پایان ندارد. این سازگاری در اعتبارسنجی API و Check Constraint دیتابیس اعمال می‌شود. سقف شرکت، بازهٔ مهلت ارفاق و فهرست زیرسیستم‌های مجاز نیز اعتبارسنجی می‌شوند.
- UI فارسی RTL اطلاعات خریداری‌شده را در فهرست و فرم نمایش می‌دهد؛ فرم ویرایش مقدارهای موجود را بازیابی می‌کند و API هم ورودی را مستقل از اعتبارسنجی مرورگر بررسی می‌کند.
- این قابلیت صرفاً **مدیریت metadata و entitlement** است؛ به‌تنهایی لایسنس رمزنگاری‌شده صادر نمی‌کند، امضای دیجیتال نمی‌سازد، فایل فعال‌سازی آفلاین تولید نمی‌کند و به مشتری اجازهٔ اجرا نمی‌دهد. قبل از Production همچنان سرویس امضای KMS/HSM، صدور/ابطال کنترل‌شده، Maker-Checker برای لایسنس، تست فعال‌سازی آفلاین و checkpoint مستقل ممیزی لازم است.
- وضعیت CI باید از runهای جاری شاخه بررسی شود؛ افزودن migration به سورس، جایگزین اجرای واقعی SQL Server و تأیید `dotnet ef migrations has-pending-model-changes` نیست.

## Maker-Checker تغییر وضعیت مشتری/نصب — Issue #201
- PR #207 ادغام شده و CI کامل Vendor/.NET سبز است. endpointهای مستقیم قدیمی با `approval_required` پاسخ می‌دهند؛ ثبت درخواست، تصمیم مدیر مستقل، منع self-approval، RowVersion و Audit تراکنشی در API پیاده‌سازی شده‌اند.
- صف تأیید فارسی RTL صفحه‌بندی server-side دارد. این کار فقط تغییر وضعیت مشتری/نصب را پوشش می‌دهد؛ Maker-Checker صدور/ابطال لایسنس تا تکمیل سرویس امضا همچنان باقی است.
- شواهد: [Vendor CI 40570240409](https://github.com/hamidreza1394/Accounting/actions/runs/40570240409)، [.NET CI 40570240205](https://github.com/hamidreza1394/Accounting/actions/runs/40570240205).


### Licensing v1 signing pipeline status
- `VendorLicensePayloadBuilder` validates Vendor license and active-installation metadata before creating a deterministic contract payload.
- `VendorLicenseEnvelopeFactory` (PR #220) passes exact canonical payload bytes to the injected `ILicenseSigningProvider`, checks provider metadata, and constructs a structurally valid envelope. It does not persist or issue the license.
- The production approval endpoint remains fail-closed until durable Vendor-only envelope persistence, transactional sequence/state changes, approval integration and a configured production KMS/HSM or remote signer are implemented and verified. Never ship a private key or add a software-key fallback.

## Customer provisioning status (Issue #228)

The customer setup form records a versioned provisioning request in the separate Vendor database. It collects the company setup, initial administrator username, target installation, and purchased subsystem selection. It does not collect or persist a customer password.

Requests currently remain `AwaitingSigner`. This is deliberate: until a production signing provider and a trusted customer-side consumer are configured, no signed package is delivered and the UI must not claim that a customer company or administrator has been created. The API persists an idempotent request ID, unique nonce, canonical payload/hash, audit event, and status metadata in the Vendor database only.

Production completion still requires a trusted key source outside Git, signing and one-time delivery, an idempotent customer-side consumer with atomic nonce claiming, signed acknowledgement, and recovery/retry tests for cloud, dedicated-server, and offline installations. Those capabilities are not implemented by the current Vendor UI/API slice.

## Provisioning issuance workflow (Issue #236)

Provisioning requests can now be submitted to the existing two-person approval workflow. The reviewer must be a different Vendor administrator from the requester. Approval calls the dedicated `IProvisioningSigningProvider` with the exact canonical payload bytes and stores the signing metadata with the approval decision in one Vendor database transaction. Provisioning and license issuance have separate provider registrations and must use distinct signing keys. The package export endpoint is an antiforgery-protected POST available only for `PendingDelivery` requests. It checks customer and installation read authorization, records an audit event in the same transaction as the first export timestamp, and uses `Cache-Control: no-store`. The UI exposes the two-person approval action and downloads the exported signed JSON package for offline transfer.

The default provider remains `UnavailableLicenseSigningProvider`, so issuance fails closed with a generic 503 unless the opt-in PKCS#11 adapter is explicitly configured against a real hardware token. The adapter does not generate keys or make private key material exportable. With the current zero HSM budget, leave `Signing:Pkcs11:Enabled` unset/false; Production signing stays unavailable. A trusted customer-side consumer and signed acknowledgement are tracked separately in #235.


## Production audit checkpoint readiness (Issue #107)

The Vendor host fails startup in the Production environment unless an explicit `IProductionVendorAuditCheckpointStore` adapter is registered. Before the host becomes ready, a hosted startup probe verifies the complete local audit chain against the independent checkpoint store and appends a new checkpoint when the chain has advanced. A required read/append/provider failure aborts startup with a generic message; provider exception text is not exposed. When the latest checkpoint already covers the current chain, startup verifies the read path without forcing a redundant append; write permission is exercised when an initial or advancing checkpoint must be appended. A hash chain stored only in the same Vendor SQL Server database is not an independent checkpoint.

Until a real provider is selected and configured with separate credentials and appropriate append-only/immutability retention, the Vendor control plane is **not production-ready** and must not be launched with a fake store, local-file fallback, or Vendor-database fallback. Development and tests can run without the provider.


### Dedicated provisioning signer boundary (Issue #233)

Provisioning issuance now depends on `IProvisioningSigningProvider`, registered separately from `ILicenseSigningProvider`. The default `UnavailableProvisioningSigningProvider` fails closed. This interface separation prevents accidental reuse of the license-signing provider/key, but does not itself implement a production signer. A dedicated external KMS/HSM or protected signing service, trusted key ID/rotation configuration, signature verification, recovery runbook, and operational tests remain required before provisioning can be enabled in Production.


## Vendor PKCS#11 signing adapter — Issue #236 (D-055 Accepted)

The Vendor Host now contains an opt-in PKCS#11 ECDSA P-256 adapter behind the existing `ILicenseSigningProvider`, `IProvisioningSigningProvider`, and `IOfflineRevocationSigningProvider` interfaces. License, provisioning/package, and offline-revocation signing use three separate versioned KeyIds and distinct PKCS#11 private-key objects. The adapter signs the SHA-256 digest of the exact canonical payload using `CKM_ECDSA`, requires a 64-byte IEEE P1363 result, and verifies that the private-key object is sensitive, non-extractable, always-sensitive, never-extractable, sign-enabled, and configured for the P-256 curve. It never generates or exports private keys.

Enablement is opt-in through `FARANO_VENDOR_Signing__Pkcs11__Enabled=true`. Configure the module path, token label, explicit assurance level (`Software` or `Hardware`), license KeyId, provisioning KeyId, offline-revocation KeyId, and PIN through deployment environment/secret injection; never place the PIN in tracked settings. Hardware assurance additionally requires the approved token manufacturer/model allowlist. KeyIds must be unique and versioned. The HSM Key Ceremony must create private-key objects with both CKA_LABEL and CKA_ID set to the exact KeyId, then register their public keys in the corresponding Vendor/customer trust stores before issuance is enabled.

Configuration names include `FARANO_VENDOR_Signing__Pkcs11__AssuranceLevel` (`Software` or `Hardware`), `FARANO_VENDOR_Signing__Pkcs11__AcceptSoftwareKeyRisk` (Production only), `FARANO_VENDOR_Signing__Pkcs11__ModulePath`, `...__TokenLabel`, `...__ApprovedTokenManufacturer`, `...__ApprovedTokenModel`, `...__LicenseKey__KeyId`, `...__ProvisioningKey__KeyId`, `...__OfflineRevocationKey__KeyId`, and `...__UserPin`. Supply the PIN only through the deployment secret/environment mechanism; do not add it to `appsettings*.json`, repository variables, or the package.

With `AssuranceLevel=Software`, a software PKCS#11 token (including SoftHSM) is accepted in Development and Staging. Production rejects Software assurance unless `AcceptSoftwareKeyRisk=true` is explicitly set; every such Production startup writes a metadata-only audit event before serving. With `AssuranceLevel=Hardware`, the selected slot must report the hardware-slot flag and its manufacturer/model must exactly match the deployment allowlist. The assurance level is logged at startup and exposed in `/health/signing`. Missing/unknown assurance values fail closed. The default adapter remains disabled/unavailable; do not enable Production signing without completing the approved key ceremony and trust-store configuration. `/health/signing` reports 503 when the provider is disabled or unavailable. Every signing attempt appends a metadata-only Vendor audit action containing purpose, versioned public KeyId, and result; payload bytes and private material are never audited. Audit failure discards the signature and fails closed.

The module serializes token login/session operations because PKCS#11 login state is token-scoped. If the target HSM supports safe parallel sessions, concurrency tuning must be validated against that specific hardware before changing this guard.


## Issue #107 — Production audit checkpoint operations

- Production startup requires exactly one IProductionVendorAuditCheckpointStore; no local file, Vendor SQL or fake fallback is permitted.
- Startup verifies the complete audit chain against the independent checkpoint before the host becomes ready.
- A background service re-verifies/advances the checkpoint every 300 seconds by default. Configure AuditCheckpoint:IntervalSeconds (30–3600) and AuditCheckpoint:MaximumStalenessSeconds (at least two intervals, default 900).
- Production exposes /health/audit-checkpoint with only sanitized Healthy/Unhealthy status. External monitoring must alert on Unhealthy, timeout or non-200.
- scripts/sql/vendor-audit-runtime-permissions.sql configures the runtime principal as append-only on dbo.VendorAuditEvents while keeping migration credentials separate. Run only after DBA review.
- The independent provider, its credential boundary, retention/immutability policy, notification receiver and restore drill remain deployment blockers. Do not claim Production audit readiness until they are selected and evidenced.

## اتصال Migration در Development و عیب‌یابی `ddl_permission_denied`

**معماری:** Runtime عمداً کم‌اختیار است (`db_datareader` + `db_datawriter`). به‌روزرسانی Schema با یک هویت **جداگانه** انجام می‌شود که از کلید `ConnectionStrings:VendorMigrationDb` خوانده می‌شود. در فرم Development (Windows) هنگام «راه‌اندازی کامل» این هویت خودکار ساخته و ذخیره می‌شود؛ کاربر نیازی به User Secrets، Connection String یا متغیر محیطی ندارد.

**رفتار فرم (مرحلهٔ «هویت Runtime» که اکنون Runtime و Migration را با هم تأمین می‌کند):**
- **SQL Authentication (مثلاً `sa`) یا Windows Authentication:** حساب فرم فقط برای ساخت دیتابیس، Migration اولیه و ساخت هویت‌ها استفاده می‌شود و **ذخیره نمی‌شود**. یک Login اختصاصی (پیش‌فرض `FaranouVendorMigrator`) با `db_ddladmin` + `db_datareader` + `db_datawriter` **فقط روی همین دیتابیس** ساخته می‌شود (بدون نقش/مجوز سطح سرور، بدون `db_owner`/`sysadmin`، با `DENY VIEW ANY DATABASE`)، با یک آزمون واقعی DDL که همیشه Rollback می‌شود تأیید می‌گردد، و اتصال آن در Windows Credential Manager (هدف جدا: `Faranou.Vendor.Development.VendorMigrationDb`) ذخیره می‌شود.
- **حساب اختصاصی Migration:** نام و گذرواژه را در بخش «حساب Migration» وارد کنید. گذرواژه با یک اتصال واقعی اثبات می‌شود، گذرواژهٔ Login موجود هرگز تغییر نمی‌کند، عضو `sysadmin` پذیرفته نمی‌شود و فقط همان مجوزهای دیتابیس Vendor به آن داده می‌شود.
- **Windows Authentication بدون مجوز ساخت Login:** اگر هویت ویندوزی فرم نتواند Login بسازد، همان هویت (بدون رمز ذخیره‌شده) پس از اثبات DDL استفاده می‌شود؛ فرض نمی‌شود هویت اجراکنندهٔ Visual Studio همان هویت نهایی پردازه باشد: اگر Vendor با حساب دیگری اجرا شود و مجوز نداشته باشد، به‌روزرسانی با پیام روشن متوقف می‌شود.
- اجرای مجدد فرم: اتصال ذخیره‌شده دوباره استفاده می‌شود؛ اگر گم یا نامعتبر بود فقط گذرواژهٔ Loginی که **همین برنامه ساخته** (نشانهٔ مالکیت در `master` مقید به SID) چرخانده می‌شود. Loginی که برنامه نساخته بدون اثبات گذرواژه تغییر نمی‌کند.
- هنگام اجرا، Vendor اتصال ذخیره‌شدهٔ Migration را به `ConnectionStrings:VendorMigrationDb` تزریق می‌کند (مگر پیکربندی صریح وجود داشته باشد)؛ Migration معلق فقط وقتی `SchemaUpdate:Mode=Auto` باشد (پیش‌فرض Development/Staging/Production) به‌صورت خودکار و با هم‌زمانی امن اعمال می‌شود؛ در حالت `Confirm`/`Off` و برای Migrationهای نیازمند بازبینی (مثل `VendorLicenseAmendmentDeliveryAcknowledgement`) هرگز خودکار اعمال نمی‌شود و هویت سرور/دیتابیس/Service Broker پیش از اجرا با Runtime مقایسه می‌شود.

**نصب موجود (فقط Runtime ذخیره‌شده):** اگر Build جدید Migration تازه آورد و اتصال Migration ذخیره نشده بود، Vendor در Development به‌جای خطای بن‌بست ورود، یک‌بار Host مخصوص Setup را اجرا می‌کند. Endpointهای این Host برای بازیابی بدون ورود کاربر باز هستند، اما فقط از طریق چالش کنسول و کنترل‌های حفاظتی محلی قابل استفاده‌اند؛ بنابراین نشست فعال مدیر لازم نیست و اپراتورِ خارج‌شده از حساب نیز می‌تواند بازیابی را انجام دهد. سرور و دیتابیس را دقیقاً مطابق اتصال Runtime ذخیره‌شده وارد کنید (مقصد متفاوت باعث می‌شود گذرواژهٔ ذخیره‌شده استفاده نشود)؛ گذرواژهٔ Runtime ذخیره‌شده خودکار استفاده می‌شود و هویت Migration ساخته می‌شود. اگر پیکربندی صریح ConnectionStrings:VendorMigrationDb وجود دارد، همان اتصال صریح اولویت دارد و مسیر خودکار Credential Manager جایگزین آن نمی‌شود. (این مسیر بازیابی محلی فقط روی Windows فعال است؛ در محیط‌های دیگر اتصال Migration را از مسیر پیکربندی صریح زیر تأمین کنید.)

**پیکربندی صریح (Linux، Staging، Production یا وقتی `ConnectionStrings:VendorDb` از Environment/Configuration می‌آید):** چیزی در Credential Manager ذخیره نمی‌شود؛ اتصال DDL همان دیتابیس را خودتان تأمین کنید: در Development: `dotnet user-secrets set "ConnectionStrings:VendorMigrationDb" "<اتصال DDL>" --project Vendor/Vendor.Host`؛ در Linux/Staging/Production فقط متغیر محیطی `FARANO_VENDOR_ConnectionStrings__VendorMigrationDb` (نه در `launchSettings.json` و نه در Git).

**نکتهٔ Audit (اصلاح‌شده):** رویداد `vendor.schema.migrated` پیش‌تر به‌دلیل پاس‌دادن نام Migration به‌عنوان `SubjectId` (که باید GUID باشد) با `ArgumentException` شکست می‌خورد؛ اکنون `SubjectId` تهی است و نام Migration در `MetadataJson` (`field=schema`, `to=<id>`؛ برای شناسهٔ بلندتر از ۶۴ نویسه، شناسهٔ کامل در `reason`) ثبت می‌شود.

## عیب‌یابی «دیتابیس آماده نیست» (`schema_review_required`)

وضعیت آمادگی فقط از `dbo.__EFMigrationsHistory` دیتابیسِ اتصال Runtime و مقایسه با Migrationهای همان Build خوانده می‌شود (Cache درون‌حافظه‌ای حداکثر ۱۵ ثانیه). حذف و ساخت مجدد دیتابیس وضعیت ذخیره‌شدهٔ دیگری باقی نمی‌گذارد. اگر پس از راه‌اندازی کامل این هشدار دیده شد، برنامه احتمالاً دیتابیس دیگری را می‌خواند یا راه‌اندازی کامل نشده است.

1. Vendor را متوقف کنید و از ریشهٔ مخزن فرمان فقط‌گزارش را اجرا کنید: `dotnet run --project Vendor/Vendor.Host -- database-status`. خط `[schema] target:` سرور و دیتابیس واقعی و خط‌های بعد وضعیت و نام Migrationها را نشان می‌دهند.
2. اگر سرور یا دیتابیس همان مقصد فرم نیست، منبع اتصال را اصلاح کنید. ترتیب تقدم: `FARANO_VENDOR_ConnectionStrings__VendorDb` یا User Secrets / پیکربندی صریح، سپس مقدار ذخیره‌شده در Windows Credential Manager. تغییر اتصال پس از اجرای مجدد Vendor اعمال می‌شود.
3. اگر مقصد درست است، Migration پرریسک فقط پس از بازبینی، پشتیبان‌گیری و تأیید صریح مالک دیتابیس اعمال می‌شود. `upgrade-database` آن را رد می‌کند. روش دستی Vendor: `FARANO_VENDOR_ConnectionStrings__VendorDb` را در همان ترمینال روی اتصالِ دارای مجوز DDL به **همان** دیتابیس تنظیم کنید و از ریشهٔ مخزن اجرا کنید:
   `dotnet ef database update --project Vendor/Vendor.Persistence --startup-project Vendor/Vendor.Host --context VendorDbContext`
   سپس متغیر را پاک و `database-status` را دوباره اجرا کنید. فرمان `database-status` چیزی را تغییر نمی‌دهد.
   **هشدار:** اسکریپت خروجی `dotnet ef migrations script` برای عبور از `20261128161909_VendorLicenseAmendmentDeliveryAcknowledgement` با خطای `Invalid column name 'IssuedSequence'` شکست می‌خورد (آزموده‌شده با `sqlcmd` روی SQL Server 2022).


## بازیابی گرافیکی اتصال دیتابیس پیش از ورود (Issue #1026 / D-145)

وقتی SQL Server خاموش است، اتصال رد می‌شود، نام کاربری یا گذرواژهٔ اتصال نامعتبر است یا ساختار دیتابیس (Schema) عقب مانده است، مدیرِ هنوز واردنشده هم می‌تواند از روی **همان سرور (Loopback)** علت را پیدا و اتصال را ترمیم کند:
- در **Production** فرایند Vendor به علت عدم دسترسی دیتابیس در شروع متوقف نمی‌شود و مسیرهای بازیابی زنده می‌مانند.
- وقتی یکی از درخواست‌های آغازین پنل (`GET /api/auth/me` یا `GET /api/bootstrap/status` که `response.ok` برابر `false` هستند) یا تلاش ورود در مرحلهٔ گذرواژه (`stepMode === "password"`) با پاسخ **HTTP ۵xx** و خطای ساختاری دیتابیس (`errorCode` یا `code` با پیشوندهای `database_`، `schema_`، `migration_`، `ddl_`، `network_`، `connection_` و `destructive_` — به‌جز سه کد قدیمی پایین) شکست بخورد، تابع `parseDatabaseFailure` در `src/recovery/failureInfo.ts` آن را به پنل غنی فارسی **«دیتابیس یا اتصال آن آماده نیست»** می‌رساند (با نمایش `userMessage` و `suggestedAction` کاتالوگ — یا متن پیش‌فرض فارسی امن در صورت خالی بودنشان — و نمایش `code` و `correlationId` فقط درون تگ `<code dir="ltr">`؛ شناسهٔ پیگیری از بدنهٔ پاسخ یا هدر `X-Correlation-Id` خوانده می‌شود). متن خام `detail` یا متن SQL هرگز در این پنل خوانده نمی‌شود و نمایش این پنل هم فقط در شرط `stepMode === "password"` انجام می‌شود. ویزارد (`DatabaseRecoveryWizard`) به‌صورت Lazy بارگذاری می‌شود و با دکمهٔ **«باز کردن ویزارد بازیابی اتصال دیتابیس»** درون همین پنل باز می‌شود (و با «بازگشت به صفحهٔ ورود» یا «بستن ویزارد و بازگشت به ورود» در خود ویزارد بسته می‌شود). این ویزارد ۴ گام دارد: عیب‌یابی چهارمرحله‌ای، ثبت اتصال کم‌اختیار Runtime، آماده‌سازی هویت مجزای Migration و اعمال Migrationهای مجاز.
- **سازگاری با هشدار قدیمی Schema و تست‌های موجود (`App.test.tsx`):** سه کد قدیمی `schema_review_required`، `schema_update_required` و `schema_update_in_progress` در فهرست کنارگذاشته‌های `LEGACY_SCHEMA_CODES` در `failureInfo.ts` هستند و هر پاسخی هم که به جای فیلدهای `errorCode`/`code` فقط فیلد قدیمی `error` دارد (`{ "error": "schema_review_required" }` و ...) پانل جدید را فعال نمی‌کند (`parseDatabaseFailure` برای آن‌ها `null` برمی‌گرداند). بنابراین این خطاها طبق قرارداد قبلی و بدون تغییر متن با همان `InlineAlert` و هشدار «دیتابیس آماده نیست» و متن کاتالوگ نمایش داده می‌شوند و **فایل `src/App.test.tsx` با ۲۳ تست خود دست‌نخورده باقی می‌ماند**.

### فقط روی سرور (`localhost` / Loopback) و نکتهٔ کوکی‌های `__Host-` و `https://localhost`
- پایهٔ مسیرها `/api/system/database-recovery` است (`BasePath`). مسیرهای پیش از ورود **فقط** از Loopback باز می‌شوند و هم آی‌پی اتصال (`RemoteIpAddress`) و هم نام/آی‌پی میزبان درخواست (`Host` برابر `localhost` یا یک آی‌پی loopback مثل `127.0.0.1` یا `::1`) باید محلی باشند. اگر همین مسیرها با نام دامنهٔ عمومی، IP بیرونی یا آدرس غیرمحلی فراخوانی شوند، ۴۰۳ با کد `access_denied` می‌گیرید.
- **آدرس را `https://localhost` باز کنید (نه `http://` و نه نام دامنه):**
  - کوکی ضدجعل این مسیر با نام `__Host-Faranou.Vendor.AntiForgery` (پیشوند `__Host-` و ویژگی‌های `Secure` و `SameSite=Strict` و `Path=/`) صادر می‌شود. مرورگر کوکی‌های `__Host-` را **فقط روی اتصال `https://`** ذخیره و در درخواست‌های بعدی ارسال می‌کند. اگر ویزارد را روی `http://localhost` یا آدرس IP غیر HTTPS باز کنید، کوکی `__Host-` ذخیره/ارسال نمی‌شود و درخواست‌های `POST` با خطای ضدجعل (۴۰۰) متوقف می‌شوند.
  - کوکی احراز هویت مدیر (`__Host-Faranou.Vendor.Auth`) هم `Secure` است و برای نشست مدیر همین نیاز به HTTPS برقرار است. مسیرهای ادمینی `admin/*` بدون نشست ادمین و MFA پاسخ ۴۰۱/۴۰۳ می‌دهند (نه ۲xx).
  - در صورت استفاده از Reverse Proxy جلوی سرویس (مثل IIS یا Nginx روی Windows/Linux) اگر سرویس به ترتیب درخواستی `Forwarded Headers` برگرفته از `127.0.0.1` را به کلاینت بیرونی اختصاص دهد، درخواست «Loopback» شمرده نخواهد شد؛ برای استفادهٔ پیش از ورود بهتر است مرورگر روی خود سرور مستقیماً به HTTPS پورت سرویس یا درگاه محلی متصل شود و `Origin` مرورگر همان `https://localhost` (با همان پورت در صورت نیاز) باشد.

### کد چالش پروسه (`X-Faranou-Setup-Challenge`)
- هدر لازم برای هر ۴ درخواست `POST` پیش از ورود: `X-Faranou-Setup-Challenge`.
- مقدار آن یک کد تصادفی **مخصوص همین پروسهٔ در حال اجرا** است که:
  - فقط یک‌بار و فقط به `Console` مستقیم همین پروسه چاپ می‌شود (با بنر «بازیابی اتصال دیتابیس Vendor») — **نه** از طریق `ILogger` (پس در سینک لاگ‌های فایلی/Windows Event Log این بنر نوشته نمی‌شود، مگر اینکه خود اپراتور لاگ کنسول سرویس را نگه داشته باشد)، **نه** در فایل ذخیره‌سازی و **نه** در هیچ پاسخ HTTP.
  - در حافظه فقط هش SHA-256 نگه داشته می‌شود و مقایسه‌اش با مقایسهٔ زمان ثابت (`FixedTimeEquals`) است. اعتبار آن در همان پروسه ۱۲ ساعت است و با هر Restart پروسه یک کد جدید ساخته و چاپ می‌شود.
  - اگر اپراتور کنسول محلی پروسه را ندارد (مثلاً سرویس ویندوز روی ماشین ریموت اجرا می‌شود)، باید به کنسول فرایندِ روی **خود همان سرور** دسترسی داشته باشد؛ این کد دقیقاً برای آن است که فردی که به پوستهٔ کنسول سرور دسترسی دارد، بتواند دیتابیس را ترمیم کند (نه هر کاربر ناشناس روی اینترنت).

### ترتیب چک‌های هر `POST` پیش از ورود و سهمیهٔ نرخ (۱۰ و ۳)
چهار `POST` پیش از ورود (`diagnose`، `connection/save`، `migration-identity/prepare` و `migrations/apply`) ترتیب چک زیر را **دقیقاً در همین ترتیب** طی می‌کنند و هر رد شدن با بدنهٔ ۱۲کلیدی استاندارد (`application/problem+json`، شامل `errorCode` و `userMessage` فارسی و `suggestedAction` و `correlationId`) می‌آید:
1. **Loopback** (IP و `Host` محلی؛ در غیر این صورت ۴۰۳ `access_denied`).
2. **چالش کنسول** `X-Faranou-Setup-Challenge` (در صورت نبودن یا اشتباه بودن ۴۰۳ با کد `access_denied` و متنی شامل «کد امنیتی بازیابی»). اگر هم چالش و هم `Origin` غلط باشند، ابتدا خطای چالش برمی‌گردد.
3. **تطابق دقیق و تکی `Origin`** (پروتکل و نام میزبان و پورت مؤثر دقیق درخواست؛ اگر پورت در `Host` پورت پیش‌فرض `443` باشد یا در URL `Origin` پورت ننوشته شود در منطق مقایسه به پورت مؤثر تبدیل می‌شود، اما نام پورت اشتباه یا وجود مسیر اضافی در `Origin` یا چند مقدار در هدر رد می‌شود): خطای آن ۴۰۳ و متن فارسی حاوی «Origin» است.
4. **توکن ضدجعل CSRF** از طریق هدر `X-CSRF-TOKEN` (با کوکی `__Host-Faranou.Vendor.AntiForgery` در همان مرورگر): در صورت نقص یا انقضا ۴۰۰ با کد `bad_request` و متن حاوی «توکن امنیتی ضدجعل» برمی‌گردد (اعتبارسنجی به‌صورت دستی درون Handler است و برای همین به میان‌افزار پیش‌فرض `DisableAntiforgery()` داده شده تا پاسخ خام بدهد).
   - برای دریافت توکن: یک `GET` به `https://localhost` + مسیر `/api/system/database-recovery/antiforgery` بزنید؛ فیلد JSON برگشتی `requestToken` است. این مسیر `GET` (و `GET .../status`) فقط نیاز به Loopback دارد (چالش کنسول و `Origin` نمی‌خواهند) تا بتواند اولین توکن ضدجعل را صادر کند.

**سقف نرخ برای هر آدرس IP (پنجرهٔ ثابت ۱ دقیقه، بدون صف):**
- **۱۰ درخواست در دقیقه** برای مسیرهای سیاست خواندنی (`ReadRatePolicy`): یعنی `GET /antiforgery`، `GET /status` و `POST /diagnose` (هر سه مسیر همین یک پارتینیشن مشترک ۱۰ تایی به ازای IP را تقسیم می‌کنند؛ پس اگر در تست دستی `curl` مدام `/status` یا `/antiforgery` را صدا زده‌اید، این هم شمارش می‌شود).
- **۳ درخواست در دقیقه** برای هر سه مسیر تغییردهنده (`connection/save` و `migration-identity/prepare` و `migrations/apply`) با یک پارتینیشن مشترک به نام IP (یعنی جمع این سه مسیر حداکثر ۳ بار در یک دقیقه، نه ۳ بار جدا برای هر مسیر!). حتی اگر درخواست به علت نبود توکن CSRF رد شود، پس از عبور از Middleware نرخ شمارش خورده است. درخواست چهارم در آن دقیقه با ۴۲۹ (`Too Many Requests`) و هدر `Cache-Control: no-store` رد می‌شود.

همهٔ پاسخ‌های زیر `BasePath` (حتی ۴۰۱ و ۴۲۹ و خطاهای داخلی) به واسطهٔ Middleware مرز پیش از احراز هویت (`UseDatabaseRecoveryPreAuthenticationBoundary`) همیشه `Cache-Control: no-store` (و `Pragma: no-cache` در `OnStarting`) دارند. همین مرز در مسیرهای **غیر `admin`** فقط کوکی‌های نشست ادمین (`__Host-Faranou.Vendor.Auth`، `__Host-Faranou.Vendor.TwoFactor` و `__Host-Faranou.Vendor.RememberMfa`) را از درخواست جدا می‌کند تا وقتی SQL خاموش است اعتبارسنج نشست به دیتابیس مراجعه نکند؛ کوکی ضدجعل حذف نمی‌شود.

### نقاط پایانی و قراردادهای کوتاه
- `GET`ها و `POST`های پیش از ورود (`AllowAnonymous` — فقط همین ۶ مورد):
  - `GET /api/system/database-recovery/antiforgery` → `{ "requestToken": "..." }` (کوکی `__Host-` را هم ست می‌کند).
  - `GET /api/system/database-recovery/status` → فقط ۴ فیلد غیرحساس: `hasSavedConnection`، `hasSavedMigrationConnection`، `updatedAtUtc` و `readable` (اگر فایل `.dat` خراب/غیرقابل خوانش باشد `readable=false` می‌گیرد و در پیام‌های لاگ فقط نوع خطا چاپ می‌شود). هیچ Login، نام سرور، دیتابیس یا رشتهٔ اتصال در این پاسخ نیست.
  - `POST /api/system/database-recovery/diagnose` → اجرای چهار مرحله و بازگرداندن لیست `stages` و خلاصهٔ `schema` (در پاسخ موفق عیب‌یابی وضعیت HTTP برابر ۲۰۰ است حتی اگر یک یا چند مرحله وضعیت `failed` داشته باشند؛ وضعیت هر مرحله در خود `stages[].status` است). اگر بدنهٔ JSON نامعتبر یا فیلدهای هدف نامعتبر باشند ۴۰۰ `bad_request` یا ۴۰۰ `config_invalid` می‌دهد.
  - `POST /api/system/database-recovery/connection/save` → بدنهٔ JSON مطابق `SaveRuntimeConnectionRequest` (`server`، `database`، `authMode` (`"sql"` یا `"integrated"`)، `userName`، `password` و `confirmSave: true` — بدون `confirmSave` پاسخ ۴۰۰ می‌دهد). پاسخ موفق `{ success, auditRecorded, localAuditRecorded, message }` است (رشتهٔ اتصال یا گذرواژه برنمی‌گردد).
  - `POST /api/system/database-recovery/migration-identity/prepare` → بدنهٔ `PrepareMigrationIdentityRequest` با فیلدهای `server`، `database`، `setupUserName`، `setupPassword`، `useWindowsSetupAuth`، `migrationUserName`، `migrationPassword` (اختیاری: اگر خالی/null باشد گذرواژهٔ قوی تصادفی ساخته می‌شود) و `confirmPrepareMigrationIdentity: true`.
  - `POST /api/system/database-recovery/migrations/apply` → بدنهٔ `{ "confirmApplyMigrations": true }` و پاسخ `ApplyMigrationsResponse` با فیلدهای `outcome` (`Applied`، `NothingToDo`، `Refused` یا `Failed` — نام enum به شکل رشته‌ای)، `migrations` (فهرست شناسه‌های Migration)، `errorCode` (تهی در موفقیت) و `auditRecorded` و `message` فارسی.
- سه مسیر مخصوص مدیر (`/admin/*` — نیازمند سیاست `AdministratorsManage` شامل نشست معتبر ادمین و `VendorAdminAccessRequirement` و مجوز `AdministratorsManage`؛ برای کاربر ناشناس پاسخ ۴۰۱ و برای کاربر بدون مجوز ۴۰۳ با `no-store` می‌دهند):
  - `GET /api/system/database-recovery/admin/status` (`AdminStatusPath`) → وضعیت Schema از سرویس `VendorSchemaService` اصلی برنامه (`mode`، `state`، `pendingCount`، `pending`، `reviewRequired`، `canApplyInConfirmMode` و `failureCode`).
  - `POST /api/system/database-recovery/admin/apply` (`AdminApplyPath`) → توکن ضدجعل داخل Handler همین مسیر هم بررسی می‌شود (و در صورت نقص ۴۰۰ می‌دهد)؛ **فقط وقتی `SchemaUpdate:Mode` برابر `Confirm` باشد مجاز است** (وگرنه ۴۰۹ با کد `bad_request`) و هم `confirmed` و هم `backupAcknowledged` در بدنهٔ JSON باید `true` باشند. اعمال با `VendorSchemaService` اصلی میزبان و ثبت `actorUserId` مدیر انجام می‌شود.
  - `POST /api/system/database-recovery/admin/diagnose` (`AdminDiagnosePath`) → توکن ضدجعل همین مسیر هم در Handler چک می‌شود. **سرور و دیتابیس عیب‌یابی فقط از `ConnectionStrings:VendorDb` فعلیِ پیکربندی سرور خوانده می‌شوند** (نه از فایل بازیابی و نه از فیلدهای `server`/`database` بدنهٔ درخواست). فقط در صورت دلخواه بودن اعتبارنامهٔ آزمایشی می‌توان در بدنهٔ JSON `authMode` (`sql`/`integrated`) و `userName`/`password` فرستاد؛ در غیر این صورت از نام کاربری/گذرواژه یا احراز ویندوزی همان پیکربندی فعلی استفاده می‌شود. بنابراین مدیر نمی‌تواند از طریق این مسیر اتصال به یک سرور دلخواه دیگر را از طریق Host فرمان بدهد (SSRF-like abuse به میزبان‌های دیگر ممکن نیست).

### گام ۱ — مراحل عیب‌یابی چیست و چطور علت را از هم جدا می‌کنند؟
چهار مرحله دقیقاً با نام‌های `network`، `authentication`، `database_access` و `schema_permissions` و وضعیت‌های `succeeded`، `failed` و `not_reached` برمی‌گردند:
- **مرحلهٔ اول و دوم (`network` و `authentication`):** با باز کردن اتصال به دیتابیس سیستمی `master` روی سرور هدف سنجیده می‌شوند.
  - اگر اتصال به سرور اصلاً برقرار نشود (سرویس SQL Server خاموش باشد، پورت پاسخ ندهد یا Timeout شود — مثلاً `localhost,1` که پورت بسته است) مرحلهٔ `network` با وضعیت `failed` و کدی با پیشوند `database_` (مثل `database_unavailable` یا `database_timeout` یا `database_instance_not_found`) شکست می‌خورد و هر سه مرحلهٔ بعد `not_reached` هستند.
  - اگر سرور SQL روی شبکه پاسخ داد اما گذرواژه یا نام کاربری ورود را رد کرد (`SqlException.Number` یا یکی از `Errors[*].Number` برابر ۱۸۴۵۶) مرحلهٔ `network` **`succeeded`** و مرحلهٔ `authentication` با کد `database_authentication_failed` و وضعیت `failed` ثبت می‌شود و دو مرحلهٔ بعد `not_reached` می‌گیرند.
- **مرحلهٔ سوم (`database_access`) — اثبات باز شدن خودِ دیتابیس هدف:** وقتی مرحلهٔ احراز هویت روی `master` قبلاً موفق بوده است، برای سنجش دسترسی به دیتابیس Vendor **فقط** یک اتصال تازه و بدون Pooling (`Pooling=false`) با `InitialCatalog` برابر نام دیتابیس هدف باز می‌شود (`OpenAsync`). از `DB_ID('...')` یا شمارش `sys.databases` برای «اثبات وجود و دسترسی» استفاده نمی‌شود (به این دلیل دیتابیس مقصد جاری به خودی خود در `sys.databases` دیده می‌شود، اما ما اثبات را به باز شدن واقعی کانال دیتابیس نسبت می‌دهیم و دسترسی را فقط به همان دیتابیس می‌سنجیم).
  - اگر این باز کردن مستقیم با شکست مواجه شود (دیتابیس ناموجود یا آفلاین، یا خطاهای ۴۰۶۰/۴۰۶۴/۹۱۶، یا خطای ۱۸۴۵۶ با State 38 که SQL Server برای InitialCatalog ناموجود/غیرمجاز برمی‌گرداند)، مرحلهٔ سوم `failed` با کد `database_access_denied` (نه `database_authentication_failed`) می‌شود و مرحلهٔ چهارم `not_reached` است و `schema` در پاسخ `null` است.
- **مرحلهٔ چهارم (`schema_permissions`):** از طریق `DbContext` مستقل و بدون لاگر SQL (`NullLoggerFactory` و بدون `UseApplicationServiceProvider`) وضعیت Migrationها با `VendorMigrationInspector.ReadStatusAsync` خوانده می‌شود (این خواندن side-effect ندارد و جدولی نمی‌سازد) و خلاصه‌ای با `state` (`"UpToDate"`/`"UpdateRequired"`/`"ReviewRequired"`/`"Unsafe"`) و `appliedCount` و `pendingCount` و `reviewRequiredCount` در فیلد `schema` پاسخ برمی‌گردد. فیلد `ddlCapable` در این مرحله فقط یک **گزارش فقط‌خواندنی** است (آیا `IS_SRVROLEMEMBER('sysadmin')` یا `IS_MEMBER('db_owner')` یا `IS_MEMBER('db_ddladmin')` برابر ۱ است) و هیچ عمل DDL یا اعمال Migration در عیب‌یابی اجرا نمی‌شود. وضعیت خودِ مرحله و کد آن در ۴ حالت عبارتند از:
  - `UpToDate` → `status: "succeeded"` و `code: "ok"` (`schema` غیرتهی با `state: "UpToDate"`).
  - `UpdateRequired` → `status: "failed"` و `code: "schema_update_required"` (`schema` غیرتهی با `state: "UpdateRequired"` و شمارش‌های واقعی؛ `ddlCapable` برای حساب Runtime کم‌اختیار برابر `false` است). دلیل `failed` بودن فقط «هم‌خوان نبودن ساختار با برنامه و عقب بودن دیتابیس» است، نه شکست شبکه یا ورود — `message` فارسی این را با متن شفاف توضیح می‌دهد («ساختار دیتابیس از نسخهٔ برنامه عقب‌تر است (...)») و در ویزارد کارت مرحله شمارش/پیام فارسی و برچسب `توانایی تغییر ساختار (DDL): ندارد (کم‌اختیار)` و خط پایینی `وضعیت کلی Schema: دارای Migration معلق (وضعیت UpdateRequired)` را نشان می‌دهد.
  - `ReviewRequired` → `status: "failed"` و `code: "schema_review_required"` (`schema` غیرتهی با `reviewRequiredCount` بزرگ‌تر از صفر). (همچنین `Unsafe` → `status: "failed"` و `code: "schema_state_unsafe"` با `schema` دارای `state: "Unsafe"`.)
  - اگر خواندن ساختار/مجوز هم خطا بدهد، مرحله با `status: "failed"` و کد خطای طبقه‌بندی‌شده (یا `schema_state_unavailable` برای کد عمومی) برمی‌گردد و خلاصهٔ `schema` دارای `state: "Unavailable"` است. در کل پاسخ HTTP مسیر `/diagnose` در هر این حالت‌ها **۲۰۰** است و تشخیص مراحل در `stages` دیده می‌شود.
- **مقصد مجاز در ورودی‌ها:** برای مسیرهای پیش از ورود سرور باید در فهرست میزبان‌های مجاز باشد (به‌طور پیش‌فرض سرورهای محلی/Loopback مثل `localhost`، `127.0.0.1`، `::1`، `(local)`، `.` و نام خود ماشین همچنین نام آی‌پی یا میزبانِ هم‌نام دستگاه خودش و هم میزبان‌های صریحاً مشخص‌شده در کلید `Faranou:Development:Provisioning:AllowedSqlHosts` پیکربندی یا متغیر محیطی `FARANO_VENDOR_Development__Provisioning__AllowedSqlHosts` هستند — مطابق منطق مشترک `VendorDevelopmentDatabaseSetup.GetAllowedSqlHosts` و `VendorSqlServerTarget.IsAllowed` که وابستگی به محیط اجرایی ندارد و مقادیر پورت را در بازهٔ ۱ تا ۶۵۵۳۵ می‌پذیرد؛ آی‌پی‌های غیر Loopback فقط با تطابق دقیق و بدون Wildcard در همان فهرست مجاز می‌شوند) و نام دیتابیس باید از نظر قواعد `VendorDatabaseName` معتبر و غیرسیستمی باشد (`master`، `model`، `msdb` و `tempdb` رد می‌شوند). این مقیدسازی جلوی سوءاستفاده از برنامه به‌عنوان پراکنده‌کنندهٔ اسکن پورت شبکه را می‌گیرد.
- **حفظ اسرار در طبقه‌بندی خطا:** تشخیص علت فقط با عددهای ساختاری `SqlException.Number` و `Errors[*].Number` (در تمام زنجیرهٔ `InnerException`) و ویژگی‌های `Class`/`State` و کدهای `Win32Exception` و `SocketException` انجام می‌شود. هیچ متن پیام استثنا (`.Message`) یا `.ToString()` یا Connection String در پاسخ HTTP یا متن لاگ برنامه نوشته نمی‌شود.

### گام ۲ — ثبت اتصال Runtime کم‌اختیار و ذخیره‌سازی Data Protection
- **حداقل دسترسی اجباری:** پیش از ذخیره، یک اتصال واقعی و بدون Pooling روی `InitialCatalog` دیتابیس هدف باز می‌شود و سه مقدار `IS_SRVROLEMEMBER('sysadmin')`، `IS_MEMBER('db_owner')` و `IS_MEMBER('db_ddladmin')` پرسیده می‌شود. اگر هر کدام برابر ۱ باشد (حتی اگر حساب فقط `db_ddladmin` باشد و خواندن/نوشتن نداشته باشد) ذخیره با ۴۰۰ رد می‌شود و متن خطا هر ۳ نام `sysadmin`، `db_owner` و `db_ddladmin` و نقش‌های مجاز `db_datareader` و `db_datawriter` را می‌آورد. حساب Runtime فقط باید نقش‌های `db_datareader` و `db_datawriter` را داشته باشد (و طبق اسکریپت مستقل `scripts/sql/vendor-audit-runtime-permissions.sql` که فقط پس از تأیید DBA باید یک بار اجرا شود، دسترسی فقط‌افزودنی به جدول Audit با نقش متناسب `VendorAuditAppendOnly` را هم دریافت می‌کند). پنل بازیابی خودش این اسکریپت یا مجوز سرور را اجرا نمی‌کند.
- **پوشهٔ ذخیره کجاست؟**
  - مسیر پوشه از کلید پیکربندی `DatabaseRecovery:StoreDirectory` خوانده می‌شود؛ اگر این کلید ست شده باشد **باید یک مسیر کاملاً کامل (Fully Qualified) باشد** (مثل `C:\ProgramData\Faranou\Vendor\RecoveryStore` در Windows یا `/var/lib/faranou/recovery-store` در Linux)، وگرنه رد می‌شود. اگر تنظیم نشده باشد مسیر پیش‌فرض `<LocalApplicationData>/Faranou/Vendor/DatabaseRecovery` استفاده می‌شود (یعنی برای کاربری که پروسهٔ Host با آن اجرا می‌شود).
  - این پوشه **نباید** داخل پوشهٔ `wwwroot` و نه داخل پوشهٔ `ContentRootPath` (پوشهٔ اجرای برنامه) باشد (حتی مسیرهای زیرمجموعهٔ این دو هم با خطا رد می‌شوند). بنابراین هیچ سرویس استاتیکی آن را به مرورگر سرو نمی‌کند. (متغیر محیطی متناظر `FARANO_VENDOR_DatabaseRecovery__StoreDirectory` است.)
- **فایل `.dat` رمزنگاری‌شده و بدون `.json` و مجوزهای دقیق:**
  - فایل فقط `connection-settings.dat` است (`ProtectedFileName`؛ با مجوز `0600` روی Unix — فقط خواندن/نوشتن مالک — و پوشهٔ آن با `0700`). همچنین ابزار داخلی `DevelopmentSigningDirectories.CreateOwnerOnly` هم برای حفظ دسترسی فقط‌مالک پوشه به کار می‌رود. فایل موقت نوشتن هم در همان پوشه ساخته و `0600` می‌شود تا در لحظهٔ جایگزینی (`File.Move` اتمیک) فایلی با مجوز باز روی دیسک نباشد. هیچ فایل `.json` ساخته نمی‌شود.
  - رمزنگاری با **ASP.NET Core Data Protection** و ApplicationName ثابت `Faranou.Vendor.ControlPlane` (همان ApplicationName که `Program.cs` تنظیم کرده است) و هدف محافظت (`ProtectorPurpose`) برابر `Faranou.Vendor.DatabaseRecovery.ConnectionStrings.v1` است. حتی اگر شخصی فایل `.dat` را از روی دیسک بردارد، فقط با همان کلیدهای Data Protection سرویس (مسیر `DataProtection:KeysDirectory` یا پیش‌فرض همان کاربر سرویس) قابل رمزگشایی است. اگر اتصال تازه روی همان کاربر سرویس Host اجرا نشود (مثلاً اپراتور آن را با حساب شخصی خودش در یک پروسهٔ تستی ذخیره کرده باشد)، کاربر سرویس اصلی کلیدهای Data Protection متفاوتی خواهد داشت و فایل را نمی‌تواند بخواند (`readable=false` در `status`). فایل را با همان کاربری که سرویس اصلی با آن اجرا می‌شود و همان `DataProtection:KeysDirectory` بنویسید.
  - **تأیید پس از نوشتن و بازگشت خودکار (Rollback):** بلافاصله پس از جایگزینی اتمیک فایل، فایل از روی دیسک خوانده و با Data Protection رمزگشایی می‌شود و بایت‌های متن باز حاصل با بایت‌های اصلی مورد نظر (با مقایسهٔ Fixed-Time) سنجیده می‌شوند. اگر حتی یک بایت اختلاف داشته باشد (مثلاً خطای سخت‌افزاری/دیسک یا تداخل خارجی بین نوشتن و خوانش) بایت‌های قبلی فایل بازنویسی می‌شوند و عمل با استثنای کنترل‌شدهٔ `DatabaseRecoveryStoreException` (دارای کد امن و پیام فارسی از پیش آماده و بدون متن استثنای اصلی) به فرایند بالادست اعلام می‌شود.
- **هم‌مقصدی اتصال Migration با اتصال Runtime:** در همان فایل `.dat` دو قسمت اتصال (`RuntimeConnection` و `MigrationConnection`) در یک محفظهٔ رمزنگاری‌شده نگهداری می‌شوند. هنگام ذخیرهٔ اتصال Runtime جدید، اتصال Migration قبلی فقط وقتی باقی می‌ماند که هم سرور (با نرمال‌سازی `localhost`/`(local)`/`.\` مطابق منطق `TargetsSameDatabase` و مقایسهٔ غیرحساس به بزرگی حروف) و هم `InitialCatalog` دیتابیس یکی باشد (`Application Name` مهم نیست، ولی آی‌پی دیگر مثل `127.0.0.2` با `localhost` برابر شمرده نمی‌شود). اگر دیتابیس یا سرور را عوض کنید، اتصال Migration قدیمی پاک می‌شود تا اتصال DDL هرگز به سرور قبلی یا اشتباه برود.
- **ثبت Audit وقتی دیتابیس دسترس نیست (صادقانه و بدون اخفای خطا):**
  - در پاسخ ذخیرهٔ Runtime فیلد `auditRecorded` نشان می‌دهد آیا رویداد در زنجیرهٔ Audit دیتابیس ثبت شده است (`IVendorAuditWriter`) یا خیر. اگر دیتابیس خاموش باشد یا نوشتن Audit در آن به هر دلیلی خطا بدهد، ذخیرهٔ اتصال باطل نمی‌شود؛ `auditRecorded` برابر `false` و `localAuditRecorded` برابر `true` است و یک خط با ساختار ثابت ۶تایی و بدون هیچ فیلد متن آزاد (`atUtc`، `step`، `outcome`، `code`، `correlationId`، `actorKind`) به فایل جایگزین محلی `recovery-events.audit` (همان پوشه، مجوز `0600`، پسوند `.audit`، فرمت JSONL تک‌خطی) اضافه می‌شود.
  - گذرواژه‌ها فقط در حافظهٔ پروسه و در بایت‌های رمزنگاری‌شدهٔ `.dat` قرار می‌گیرند؛ هیچ‌گاه در `.audit` یا متن پاسخ HTTP یا `localStorage`/`sessionStorage` مرورگر ذخیره نمی‌شوند.
- **تقدم پیکربندی صریح روی اتصال ذخیره‌شده و نیاز به Restart:**
  - هنگام راه‌اندازی پروسهٔ وب Host (و نه دستورهای نگهداری) متد `DatabaseRecoveryStartupConfiguration.ApplyAsync` پیش از ثبت `VendorDbContext` در DI اجرا می‌شود و **فقط زمانی که `ConnectionStrings:VendorDb` در پیکربندی فعلی خالی باشد** مقادیر ذخیره‌شده را می‌خواند. بنابراین متغیر محیطی `FARANO_VENDOR_ConnectionStrings__VendorDb` یا User Secrets یا تنظیم صریح در فایل پیکربندی **همیشه برنده است** و هرگز توسط فایل `.dat` بازنویسی نمی‌شود. کلید اتصال Migration (`ConnectionStrings:VendorMigrationDb` یا متغیر `FARANO_VENDOR_ConnectionStrings__VendorMigrationDb`) هم فقط وقتی از استور پر می‌شود که خالی باشد و هم‌مقصد با Runtime باشد.
  - اتصال Runtime ذخیره‌شده در همان درخواست فعلی بلافاصله همهٔ `VendorDbContext`های DI فعلی را عوض نمی‌کند (زیرا این `DbContext`ها هنگام ساخت از `ConnectionStrings` پیکربندی استفاده کرده‌اند)؛ پس از اتمام مراحل بازیابی **یک بار سرویس Vendor را Restart** کنید تا نشست اصلی برنامه روی اتصال جدید قرار بگیرد (پیام موفقیت هر دو مرحله در پنل همین نکته را یادآور می‌شود).

### گام ۳ — آماده‌سازی هویت Migration جداگانه (کپی اعتبارنامهٔ DBA فقط در حافظه)
- **پیش‌نیاز سخت:** قبل از این گام باید اتصال Runtime در گام ۲ ذخیره شده باشد؛ وگرنه ۴۰۰ `config_invalid` با متنی که به «گام ۲» اشاره می‌کند برمی‌گردد. همچنین سرور و دیتابیس واردشده در این مرحله باید دقیقاً (مقایسهٔ نام سرور و نام دیتابیس ذخیره‌شده در گام ۲، نه صرفاً یکی از آن‌ها) با همان مقصد اتصال Runtime ذخیره‌شده یکی باشند.
- اعتبارنامهٔ مدیریتی (`SetupUserName` و `SetupPassword`، یا حالت ویندوزی `useWindowsSetupAuth: true` که به `setupBuilder` با `IntegratedSecurity=true` تبدیل می‌شود) فقط برای همین فراخوانی و درون حافظه در `SqlConnectionStringBuilder` روی `master` استفاده می‌شود. این اتصال DBA در هیچ فایلی ذخیره نمی‌شود، در خروجی HTTP برنمی‌گردد و در لاگ متنی استثنا چاپ نمی‌شود.
- ساخت هویت با تابع رسمی موجود `VendorDevelopmentMigrationIdentity.EnsureAsync` انجام می‌شود (همان تابعی که فرم راه‌اندازی Development هم استفاده می‌کند؛ لطفاً این را با حالت Development که فقط در Windows فعال است اشتباه نگیرید: اینجا مسیر اصلی محصول استفاده شده است و در Production و Linux هم کار می‌کند به شرطی که SQL Server به صورت محلی در دسترس باشد):
  - **نام هویت Migration (`migrationUserName`):** باید با نام Login حساب Runtime ذخیره‌شده **متفاوت** باشد (مقایسه با `OrdinalIgnoreCase`؛ اگر کاربر نام ندهد پیش‌فرض `FaranouVendorMigrator` است). بررسی نام با `VendorRuntimeLoginName.TryValidate` انجام می‌شود: باید **۳ تا ۱۲۸ نویسه** باشد، با حرف انگلیسی شروع شود و بقیهٔ نویسه‌های آن حروف لاتین یا ارقام انگلیسی یا `_` باشند و نام‌های رزرو `sa`، `dbo`، `guest`، `sys`، `public` و `information_schema` برای `migrationUserName` پذیرفته نمی‌شوند. (توجه به تفکیک نقش‌ها: این محدودیت فقط روی نام `migrationUserName` است؛ نام حساب DBA یعنی `setupUserName` می‌تواند `sa` باشد و در SQL test نیز `SetupUserName` همان `sa` CI است. در گام ۲ هم `sa` به علت عضویت در `sysadmin` رد می‌شود نه به علت نامش؛ `TryValidateAuth` در گام‌های ۱ و ۲ فقط نام کاربری غیرخالی حداکثر ۱۲۸ نویسه بدون نویسهٔ کنترلی/سوروگیت را بررسی می‌کند.)
  - **گذرواژهٔ دلخواه `migrationPassword`:** می‌توانید آن را خالی/null بگذارید تا خودِ سرور با `VendorRuntimePassword.Generate()` یک رمز قوی تصادفی ۳۲ نویسه‌ای بسازد. اگر پر کنید، در بررسی ورودی ویزارد باید **حداکثر ۲۵۶ نویسه** و **بدون هیچ نویسهٔ کنترلی** (از جمله خط جدید و Tab) و **غیر مساوی خود نام Login** (مقایسهٔ بدون حساسیت به بزرگی حروف) باشد؛ همچنین در لحظهٔ ساخت Login در SQL Server قواعد خط‌مشی پیچیدگی/طول رمز SQL Server (`CHECK_POLICY`) هم اعمال می‌شود و خطاهای ساخت/مجوز Login بدون افشای متن SQL با پیام امن پاسخ داده می‌شوند.
  - نقش‌های اعطاشده فقط `db_ddladmin`، `db_datareader` و `db_datawriter` **فقط روی همین یک دیتابیس Vendor** هستند. هیچ نقشی در سطح سرور یا `db_owner`/`sysadmin`/`db_securityadmin`/`db_accessadmin` نمی‌گیرد (اگر Login موجود از قبل این مجوزهای سطح سرور یا نقش‌های زیاد را داشت، `EnsureAsync` آن را با پیام فارسی `VendorMigrationIdentityException` رد می‌کند).
  - دسترسی سطح سرور `DENY VIEW ANY DATABASE` هم هنگام ساخت Login جدید و هم (در متد تکمیلی `EnsureDenyViewAnyDatabaseAsync` روی `master` با دستور پارامتری `QUOTENAME(@login)` و `sp_executesql`) پس از `EnsureAsync` برای Login استفاده‌شدهٔ قبلی نیز تضمین می‌شود تا نام دیتابیس‌های دیگر سرور لو نرود.
  - گذرواژهٔ Login موجود برنامه‌ساز نیست یا گذرواژهٔ اشتباه داده شد، هرگز با اجرای بی‌قید تغییر نمی‌کند: ابتدا اتصال واقعی با گذرواژهٔ داده‌شده یا ذخیره‌شدهٔ قبلی اثبات می‌شود؛ چرخش خودکار فقط برای Loginهایی که دارای علامت مالکیت برنامه و SID خودشان هستند و رمزشان گم شده مجاز است. رفتن به روال برنامه `EnsureAsync` همچنین شامل «راستی‌آزمایی تغییرات DDL در تراکنش Rollback‌شده» (`ProbeDdlAsync`) است و اگر شکست خورده باشد فقط Loginهای ساخته‌شده در همین فراخوانی (`createdFresh`) حذف (Rollback) می‌شوند و Loginهای از پیش موجود هرگز حذف نمی‌شوند.
  - خطاهای منطقی هویت (`VendorMigrationIdentityException` با متن فارسی از پیش ساختهٔ برنامه) با وضعیت ۴۰۰ و کد `config_invalid` برمی‌گردند؛ خطاهای SQL هم با شماره‌های خطا (بدون متن SQL) طبقه‌بندی می‌شوند (مثلاً خطای ۱۸۴۵۶ در گام ۳ همان `database_authentication_failed` ورود حساب DBA است، چون گام ۳ یک درخواست تازه از کاربر است).
  - خروجی فقط اتصال **هویت Migration** روی خود دیتابیس هدف را با `SaveMigrationConnectionAsync` در همان فایل `.dat` رمزنگاری‌شده ذخیره می‌کند؛ اتصال Runtime دست‌نخورده باقی می‌ماند و در متن پاسخ هیچ اتصال یا رمز یا نام Login جدیدی (به شکل فیلد راز) منتشر نمی‌شود (پیام فارسی عمومی موفقیت برمی‌گردد).

### گام ۴ — اعمال Migration فقط از فهرست مجاز و مرز `ApplyAsync`
- برای اعمال از مسیر بازیابی پیش از ورود، باید **هر دو** اتصال Runtime و اتصال Migration در فایل ذخیره شده باشند و `confirmApplyMigrations: true` داده شود. پنل هرگز اجازه نمی‌دهد عمل DDL با حساب کم‌اختیار Runtime انجام شود. متد اعمال از `RecoveryVendorSchemaService` (زیرکلاس رسمی `VendorSchemaService`) استفاده می‌کند و منطق تصمیم‌گیری، فهرست مجاز، بررسی یکی بودن هویت و متد `ApplyAsync` پایه دقیقاً همان کد رسمی محصول است (هیچ منطق `EnsureCreated` یا DDL دستی یا اجرای اسکریپت SQL خام در این کلاس نیست).
- جزئیات ایزوله بودن `DbContext` در این گام: `RecoveryVendorSchemaService` `ReadStatusAsync` و `OpenMigrationTargetAsync` و `ReadRuntimeIdentityAsync` را بازنویسی کرده است تا اتصال را از `_runtimeConnection` و `_migrationConnection` صریحِ ذخیره‌شده در همان لحظه بسازد و **هرگز `VendorDbContext` را از DI برنامه که به پیکربندی یا Connection Pool قدیمی وابسته است نگیرد** و با `NullLoggerFactory.Instance` و بدون `UseApplicationServiceProvider` کار کند تا گزارش EF با متن خطا در لاگ Host هم نشت نکند و `CommandTimeout` برای اتصال Migration برابر **۶۰۰ ثانیه** (و برای خوانش وضعیت ۳۰ ثانیه) باشد و `MigrationsAssembly` دقیقاً مجموعهٔ `VendorDbContext` باشد.
- پیش از اجرای DDL، پایهٔ `VendorSchemaService.ApplyAsync` چون اتصال Migration جداگانه (`separateConnection`) داده شده، هویت دیتابیس Runtime (`ReadRuntimeIdentityAsync`) را با هویت اتصال DDL (`target.ReadIdentityAsync`) از نظر **`ServerName` (`SERVERPROPERTY('ServerName')`) و نام دیتابیس (`DB_NAME()`) و `service_broker_guid` (`sys.databases.service_broker_guid`)** مقایسه می‌کند. فقط وقتی هر سه یکی باشند و وضعیت `UpdateRequired` باشد Migrationهای معلق اعمال می‌شوند. خواندن `service_broker_guid` ردیف دیتابیسِ جاری اتصال در `sys.databases` (`WHERE database_id = DB_ID()`) طبق مستندات رسمی SQL Server برای اتصال جاری همیشه مجاز است و با `DENY VIEW ANY DATABASE` هم کار می‌کند (اما نمی‌توان با آن دیتابیس‌های دیگر را دید).
- **دو مورد که هرگز اعمال نمی‌شوند:**
  - دیتابیس خالی یا تأییدنشده (`VendorSchemaState.Unsafe`): `GetStatusAsync` حالت `Unsafe` برمی‌گرداند و `ApplyAsync` بلافاصله با `VendorSchemaApplyOutcome.Refused` و کد `database_not_proven_vendor` و بدون باز کردن حتی اتصال Migration و بدون ساخت هیچ جدولی رد می‌کند. مقداردهی اولیهٔ دیتابیس خالی از مسیر پنل بازیابی انجام نمی‌شود.
  - دیتابیس نیازمند بازبینی انسانی (`VendorSchemaState.ReviewRequired` — شامل Migrationهای دارای SQL دستی یا تغییر مخرب یا خارج از فهرست امن افزودن جدول/ستون): با کد پایدار `destructive_migration_requires_review` رد می‌شود و متن پیشنهادی `message` هم اشاره می‌کند که فرمان فقط‌گزارش `database-status` را روی سرور اجرا کنید. در حالت `Unsafe` دیگر کد رد (`database_not_proven_vendor`) ثبت می‌شود و هیچ حلقهٔ تکرار بی‌پایان هم وجود ندارد.

### عیب‌یابی دستی با `database-status` و `dotnet ef` — چه کسی چه چیزی را اجرا می‌کند؟
هیچ یک از فرمان‌های ترمینال پایین توسط خودِ پنل بازیابی یا وب‌سرور اجرا نمی‌شوند؛ همگی فقط برای اجرای دستی اپراتور/DBA روی کنسول سرور هستند:

1. **فرمان فقط‌گزارش `database-status` برای دیدن مقصد و وضعیت پیش از هر اقدام:**
   - از ریشهٔ مخزن: `dotnet run --project Vendor/Vendor.Host -- database-status`
   - در بستهٔ نصب Publish روی سرور (در پوشهٔ نصب و با دسترسی خواندن تنظیمات سرویس): می‌توانید `FARANO_VENDOR_ConnectionStrings__VendorDb` و `FARANO_VENDOR_DataProtection__KeysDirectory` را در همان جلسهٔ PowerShell/Bash تنظیم کنید و فرمان `dotnet Faranou.Vendor.Host.dll database-status` را اجرا کنید (باینری اجرایی Publish `Faranou.Vendor.Host` است).
   - این فرمان **فقط خواندنی** است: چیزی در دیتابیس نمی‌سازد و Migration اعمال نمی‌کند و در خط `[schema] target:` سرور و دیتابیس واقعیِ هدف و در خطوط بعدی وضعیت و نام Migrationهای معلق/نیازمند بازبینی را چاپ می‌کند. پیش از هر تغییر دستی اول این فرمان را اجرا کنید تا مطمئن شوید کدام دیتابیس تغییر می‌کند.
   - **نکتهٔ دقیق دربارهٔ منبع اتصال `database-status`:** دستورهای نگهداری (`database-status` و `upgrade-database`) در `Program.cs` در بلاک `maintenanceCommandRequested` اجرا می‌شوند که **پیش از** بارگذاری فایل رمزنگاری‌شدهٔ بازیابی (`.dat`) `return` می‌کند. یعنی `database-status` به شکل خودکار `connection-settings.dat` را نمی‌خواند؛ اتصال را از پیکربندی معمولی می‌خواند (ترتیب تقدم `FARANO_VENDOR_ConnectionStrings__VendorDb` یا User Secrets/پیکربندی صریح و سپس، فقط در محیط Development، مقدار Windows Credential Manager فرم Development که در بخش قبلی این README آمده). اگر اتصالِ ترمیم‌شده فقط در `.dat` ذخیره شده و هنوز در متغیرهای محیطی سرویس نیست، برای اجرای `database-status` اتصال را در متغیر محیطی `FARANO_VENDOR_ConnectionStrings__VendorDb` همان ترمینال قرار دهید (رشتهٔ اتصال را در هیچ پروندهٔ Git/ترمینال به اشتراک گذاشتهٔ تاریخچهٔ متن باز ذخیره نکنید؛ استفاده از متغیر محیطی موقت همان سشن مناسب‌تر است).

2. **فرمان `dotnet ef database update` — فقط برای اجرای دستی توسط DBA و خارج از پنل بازیابی:**
   - فرمان کامل دقیق از ریشهٔ مخزن عبارت است از:
     `dotnet ef database update --project Vendor/Vendor.Persistence --startup-project Vendor/Vendor.Host --context VendorDbContext`
   - پنل بازیابی (چه گام ۴ و چه گام ۱) **هرگز این فرمان را فراخوانی نمی‌کند** و دیتابیس خالی `Unsafe` را نیز با آن در UI ساخته نمی‌شود؛ گام ۴ پنل صرفاً `VendorSchemaService.ApplyAsync` را روی هویت Migration و فقط برای Migrationهای مجاز و دیتابیسی که قبلاً اصالت Vendor را ثابت کرده و در وضعیت `UpdateRequired` است اجرا می‌کند.
   - این فرمان `dotnet ef database update` برای اجرای توسط DBA در ترمینال است: (الف) در نصب اولیهٔ یک دیتابیس تازه و تأییدشده که توسط DBA آماده شده است، یا (ب) مطابق روش دستی همین README در بخش «عیب‌یابی «دیتابیس آماده نیست» (`schema_review_required`)» برای عبور از وضعیت `ReviewRequired` **فقط پس از بازبینی کامل Migration، پشتیبان‌گیری کامل و تأیید صریح مالک دیتابیس**. در آن روش دستی DBA باید متغیر `FARANO_VENDOR_ConnectionStrings__VendorDb` را در همان ترمینال روی اتصال **دارای مجوز DDL** و دقیقاً به **همان** دیتابیس (سرور و نام دیتابیس خوانده‌شده از `database-status`) تنظیم کند و سپس `dotnet ef` را اجرا کند و پس از اتمام متغیر موقت را از جلسه پاک کند و دوباره `database-status` بگیرد تا تأیید شود Schema به `UpToDate` رسیده است. اجرای `upgrade-database` و خودِ پنل وضعیت `ReviewRequired` را رد می‌کنند و آن را دور نمی‌زنند.

3. **هشدار مهم شناسهٔ `20261128161909` (`20261128161909_VendorLicenseAmendmentDeliveryAcknowledgement`) — ریسک اسکریپت و اجرای غیرتراکنشی:**
   - این Migration شامل دستورهای SQL دستی (`migrationBuilder.Sql` برای `LegacyIssuedSequenceBackfillSql` مربوط به ستون/شمارهٔ `IssuedSequence` و `DowngradePolicySql` در متد `Down`) است؛ به همین دلیل در `VendorMigrationInspector` جزء Migrationهای نیازمند بازبینی (`ReviewRequired`) دسته‌بندی می‌شود و `ApplyAsync` (در هر ۳ مسیر پنل، مدیر و شروع خودکار Auto) هرگز آن را اعمال نمی‌کند.
   - **مشکل گزارش‌شده و آزموده‌شدهٔ `IssuedSequence`:** تولید اسکریپت خروجی با `dotnet ef migrations script` برای بازه‌ای که این Migration (`20261128161909`) در آن قرار دارد، طبق گزارش روی SQL Server ۲۰۲۲ در بخش «عیب‌یابی `schema_review_required`» بالاتر در همین README، با اجرای `sqlcmd` به خطای `Invalid column name 'IssuedSequence'` می‌خورد (زیرا اسکریپت تولیدی ترتیب تفکیک دستورهای شرطی/بستگیِ استفاده از ستون `IssuedSequence` را در همان Migration/بچ به شکلی می‌سازد که در `sqlcmd` ستون هنوز در متادیتای دستور خوانده‌شده وجود ندارد یا شرط گارد اسکریپت آن را نگه نمی‌دارد — بنابراین این مسیر «اسکریپت تولیدی» قابل اتکا نیست).
   - **ماهیت غیرتراکنشی اجرای اسکریپت در `sqlcmd`:** اسکریپت استاندارد تولیدشده برای `sqlcmd` در یک تراکنش واحد پوششی «همه یا هیچ» (`BEGIN TRAN` … `COMMIT` برای کل کل عملیات `ReviewRequired` و به‌خصوص دستورهای SQL دستی) بسته‌بندی نمی‌شود؛ دستورهای T-SQL در SQL Server در سطح Batch یا با تراکنش‌های پیش‌فرض خودشان اجرا می‌شوند و `sqlcmd` نیز به‌طور پیش‌فرض یک تراکنش واحد برای کل فایل اسکریپت باز نمی‌کند. اگر `sqlcmd` با یا بدون گزینهٔ `-b` در میانهٔ دستورهای یک Migration دستی متوقف شود، بخش‌هایی از دستورهای قبلی **اعمال‌شده و Commit‌شده روی دیتابیس باقی می‌مانند** و جدول تاریخچهٔ `__EFMigrationsHistory` هم ممکن است هنوز به‌روز نشده باشد (یعنی دیتابیس بین دو نسخه گیر کرده و نیازمند مداخلهٔ دستی دقیق DBA می‌شود).
   - بنابراین برای `20261128161909` هرگز از پنل بازیابی، `ApplyAsync` یا اجرای کور اسکریپت تولیدی استفاده نکنید. هر بازبینی و اقدام دستی خارج از پنل و توسط DBA باید با **پشتیبان کامل و تست‌شدهٔ قابل بازیابی پیش از هر تغییر**، اجرای **گام‌به‌گام و با کنترل دستی تراکنش‌های صریح T-SQL (`SET XACT_ABORT ON` و بررسی دقیق مکان نقاط تراکنش مناسب دستورات DDL/حذف‌سازی توسط خود DBA)** و سنجش خروجی هر مرحله و با فرمان `database-status` پیش و بعد انجام شود. پنل بازیابی فقط این حالت را شناسایی و توقف می‌کند، نه اعمال می‌کند.

### چطور سرویس در Production روی دیتابیسِ خاموش زنده می‌ماند و تمامیت Audit حفظ می‌شود؟
- در `Program.cs` دو سرویس شروع استاندارد قبلی (`VendorAuditCheckpointStartupService` و `VendorSchemaStartupService`) خودشان هیچ تغییری نکرده‌اند (تست‌های واحد قدیمی که مستقیماً آن دو کلاس را می‌سازند دست‌نخورده روی همان کلاس‌های قبلی اجرا می‌شوند)، اما به‌جای آن‌ها در DI دو سرویس مخصوص ثبت شده‌اند:
  - `DatabaseRecoveryAuditCheckpointStartupService`: در هر محیطی غیر از **Production** کاری نمی‌کند (`StartAsync` فوراً برمی‌گردد) و در محیط Development هم دیتابیس را در مرحلهٔ `StartAsync` چک نمی‌کند. در Production:
    - عمل بررسی واقعی را دقیقاً مانند سرویس استاندارد قبلی با فراخوانی `scope.ServiceProvider.GetRequiredService<VendorAuditCheckpointService>().CreateCheckpointAsync(ct)` در یک DI Scope تازه انجام می‌دهد (یعنی همان `VendorDbContext` مدیریت‌شدهٔ محصول با فیلترهای حریم خصوصی `VendorLoggingPrivacy` و همان `IVendorAuditCheckpointStore` ثبت‌شده در Production DI — از جمله پیادهٔ معتبر تست سرویس‌وایرینگ). اتصال این `VendorDbContext` هم همان `ConnectionStrings:VendorDb` پیکربندی است که `ApplyAsync` پیش از ثبت Persistence در صورت خالی بودن از `.dat` در آن پر کرده است.
    - اگر خطا شامل `VendorAuditChainIntegrityException` باشد (تغییر تمامیت یا انحراف/بازگشت زنجیرهٔ Audit یا خطای پیوست checkpoint مستقل): وضعیت سلامت را با `MarkFailure` علامت می‌زند و **همان استثنا را دوباره پرتاب می‌کند تا Host متوقف شود (fail-closed و بدون استثنا)**.
    - اگر خطای **SQL Server** باشد (`SqlException` در خود استثنا، در زنجیرهٔ `InnerException` یا به‌صورت بازگشتی میان اعضای `AggregateException.InnerExceptions` — متد `ContainsSqlException` تا سقف بازدید ایمن این گراف از استثناها را می‌گردد): فقط با `MarkFailure` (با نام نوع استثنا، نه `.Message`) وضعیت سلامت checkpoint را غیرسالم ثبت می‌کند و `StartAsync` بدون پرتاب استثنا پایان می‌یابد. بنابراین فرایند Vendor زنده می‌ماند تا پنل بازیابی روی localhost باز بماند و مسیرهای داده نیز توسط محافظ Schema محافظت شوند. (توجه: سرویس پس‌زمینهٔ پریودیک `VendorAuditCheckpointBackgroundService` موجود هم طبق کد خودش وضعیت را به‌روز می‌کند و هنگام دسترس نبودن DB وضعیت Unhealthy checkpoint را گزارش می‌کند و هیچ وعدهٔ «سالم» دروغی به `/health/audit-checkpoint` نداده می‌شود.)
    - هر استثنای **غیرSQL دیگر** (مثلاً خطای منطقی ناشناخته یا استثنای فایل/سخت‌افزار بدون `SqlException`): با `MarkFailure` و سپس پرتاب `InvalidOperationException` با متن ایستای `StartupFailureMessage` (بدون متن استثنای اصلی) **راه‌اندازی را متوقف می‌کند** (fail-closed).
  - `DatabaseRecoverySchemaStartupService` (یک `BackgroundService` که متد داخلی `RunAsync` را اجرا می‌کند): دقیقاً از تابع رسمی `VendorSchemaStartup.EnforceAsync` استفاده می‌کند:
    - حالت `SchemaUpdate:Mode=Auto` (پیش‌فرض Development/Staging/Production طبق بخش قبلی) وقتی دیتابیس در دسترس باشد، همان رفتار قبلیِ به‌روزرسانی خودکار Migrationهای مجاز را دارد (`UpToDate` → اتمام، `UpdateRequired` → اعمال با `ApplyAsync` و فقط در صورت `MigrationTargetUnavailable` retry طبق سیاست `VendorSchemaStartupPolicy`، `Unsafe` یا `ReviewRequired` → رد و توقف بدون اعمال). `Confirm` و `Off` نیز تنبل می‌مانند و در استارت کاری نمی‌کنند.
    - وقتی وضعیت `Unavailable` حتی پس از اتمام تلاش‌ها یا `Misconfigured` (وضعیت `Unavailable` با `Permanent: true` مثل رد ورود یا نبود دیتابیس) برگردد، برخلاف سرویس قبلی `VendorSchemaStartupService` که `StopHost()` و `Environment.ExitCode = 1` را صدا می‌زد، اینجا فقط یک پیام هشدار فارسی لاگ می‌شود و **فرایند سالم می‌ماند**. مسیرهای دادهٔ `/api/...` که در محافظ Schema (`IsGuardedPath`) هستند وقتی Schema در وضعیت `UpdateRequired`، `ReviewRequired` یا `Unsafe` باشد با ۵۰۳ و کدهای `schema_*` پاسخ می‌گیرند (در وضعیت `Unavailable` و `UpToDate` خودِ محافظ Schema عبور می‌دهد `await next()` و رفتار استاندارد محصول لازم‌الاجرا می‌ماند — مسیرهای پیش از ورود `/api/system/database-recovery/**` هم در فهرست مسیرهای محافظت‌شدهٔ `IsGuardedPath` نیستند و `/health/live` هم باز است).
    - جزئیات بارگذاری اتصال ذخیره‌شده در سرویس Schema شروع هم بر «تقدم پیکربندی صریح» تکیه دارد: در سازندهٔ اصلی DI اول `ConnectionStrings:VendorDb` و کلید اتصال Migration (`ConnectionStrings:VendorMigrationDb`، همان `VendorSchemaUpdateOptions.MigrationConnectionKey`) از پیکربندی خوانده می‌شوند (و `Program.cs` خط ~۲۰۰ پیش از ساخت `IConfiguration` فایل `.dat` را فقط در صورت خالی بودن کلیدهای پیکربندی در آن قرار داده است)؛ فقط اگر کلیدی همچنان خالی باشد به سراغ استور `.dat` می‌رود.

### مسیرهای مدیریتی پیش از ورود در تست‌های خودکار و عملیات روزمره — یادآوری سریع
- در Production وقتی اتصال پیکربندی‌شده اشتباه باشد، به جای حلقهٔ Restart شدن مدام سرویس توسط Windows Service Recovery یا systemd بخاطر `StopHost` در بررسی Schema، پروسه بالا می‌ماند تا اپراتور با ورود محلی به `https://localhost` (کد چالش کنسول + توکن CSRF) اتصال درست را در گام ۲ ثبت کند و سپس سرویس را یک بار Restart کند.
- اگر سرویس با کاربر سرویس ویندوز اجرا می‌شود و اپراتور `.dat` را روی دیسک دستی کپی کرده است (توصیه نمی‌شود — همیشه از ذخیرهٔ پنل استفاده کنید)، مجوزهای ACL و مجوز کاربر رمزگشای کلیدهای Data Protection باید برای همان کاربر سرویس باشد؛ کپی کردن `.dat` بین دو کامپیوتر یا دو کاربر ویندوز مختلف کار نمی‌کند.

## امضای نرم‌افزاری Windows CNG (مسیر بدون سخت‌افزار — D-107) — Runbook عملیاتی

این مسیرِ توصیه‌شده برای صدور مجوز و فرمان Lock/Unlock بدون خرید HSM، بدون نصب SoftHSM2 و بدون هرگونه دانلود/نصب خودکار است. Vendor در این حالت مثل یک نرم‌افزار مدیریتی معمولی اجرا می‌شود: ورود به پنل، ثبت مشتری و Installation به هیچ Signing Provider وابسته نیست؛ فقط عملیات نیازمند امضا تا آماده‌شدن کلیدها با پیام `license_issuance_unavailable` (HTTP 503) مسدود می‌شود. اجرای عادی Vendor هرگز دانلود، `msiexec`، پنجرهٔ Windows Installer یا UAC اجرا نمی‌کند.

**معماری:** سه گواهی ECDSA P-256 جداگانه برای Purposeهای License، Provisioning و OperationalCommand (فرمان Lock/Unlock). کلید خصوصی هر گواهی در Windows CNG Software KSP (`MicrosoftSoftwareKeyStorageProvider`) با سیاست خروجی `None` (غیرقابل‌استخراج) و پایدار بین اجراها نگه داشته می‌شود و هیچ‌گاه در UI/Log/دیتابیس/JSON ظاهر نمی‌شود. هر عملیات امضا رویداد Audit ثبت می‌کند و شکست Audit امضا را باطل می‌کند. کلیدهای عمومی در Trust Storeهای **مستقل** ثبت می‌شوند — در سمت Vendor: `Licensing:TrustedSigningKeys` برای مجوز، `ProvisioningSigningTrust:Keys` برای بستهٔ Provisioning و `OperationalCommandSigningTrust:Keys` برای فرمان Lock/Unlock؛ در سمت Customer: `Licensing:TrustedLicenseKeys`، `Provisioning:TrustedVendorKeys` و `Provisioning:TrustedVendorCommandKeys` (بخش‌های ۷ و ۸). Trust مربوط به فرمان عملیاتی با Trust مربوط به ProvisioningAcknowledgement (ACK مشتری) ربطی ندارد و نباید با آن اشتباه گرفته شود. **ثبت یک کلید در Vendor به‌تنهایی آن را در Customer Trusted نمی‌کند:** Customer فقط به پیکربندی مستقل خودش اعتماد دارد و بدون آن، Apply انجام نمی‌شود.

خروجی JSON دستور `create-self-signed` شامل سه فهرست آماده است: `trustEntries` (بخش‌های Trust سمت Vendor)، `customerTrustEntries` (بخش‌های Trust سمت Customer با همان کلید عمومی) و `nextSteps` (ترتیب دقیق مراحل بالا).

### ۱) اجرای Vendor بدون Signing (اولین اجرا)

پروفایل استاندارد `Vendor.Host` را اجرا کنید (یا بدون هیچ تنظیم Signing). ورود به پنل، ثبت مشتری و ثبت Installation کار می‌کند؛ عملیات صدور مجوز و Lock/Unlock با 503 مسدود است و `/health/signing` وضعیت `vendor-signing-provider` را Unhealthy نشان می‌دهد. هیچ مرحلهٔ نصب یا سخت‌افزاری لازم نیست.

### ۲) ساخت کلیدهای CNG (Key Ceremony)

روی همان ویندوز، یک‌بار دستور زیر را اجرا کنید:

```
dotnet Vendor.Host.dll --signing-certificate create-self-signed --license-key-id vendor-license-v1 --provisioning-key-id vendor-provisioning-v1 --operational-command-key-id vendor-operational-v1 --store-location CurrentUser
```

- برای Production از `--store-location LocalMachine` با اجرای Administrator استفاده کنید (سیاست D-107 در Production فقط `LocalMachine`/MachineKey را می‌پذیرد؛ اجرای Production با `CurrentUser` راه‌اندازی را متوقف می‌کند).
- الگوی KeyId: `حروف کوچک/عدد/خط تیره` + پسوند نسخه مثل `-v1` (مثال: `vendor-license-v1`). هر سه Purpose باید KeyId متمایز داشته باشند.
- دستور **Idempotent** است: کلید موجود با همان نام دوباره ساخته نمی‌شود و اجرای مجدد چیزی را تغییر نمی‌دهد.
- خروجی JSON کامل است و فقط کلید عمومی دارد؛ هیچ Secret یا Private Key در آن نیست. فیلدهای آن:
  - `storeLocation`، `storeName`، `assuranceLevel` (`SoftwareProtected`)؛
  - `certificates[]`: `purpose`، `keyId`، `thumbprint`، `subject`، بازهٔ اعتبار (`notBeforeUtc`/`notAfterUtc`) و `publicKeySubjectPublicKeyInfoBase64`؛
  - `environmentVariables`: فهرست دقیق و آمادهٔ تنظیم متغیرها (نیازی به حدس زدن نام متغیر نیست)؛
  - `settings`: بخش کامل `Signing:CertificateStore` برای قرار دادن در منبع پیکربندی امن؛
  - `trustEntries`: بخش‌های Trust سمت Vendor برای هر Purpose؛
  - `customerTrustEntries`: بخش‌های Trust سمت Customer برای هر Purpose؛
  - `nextSteps`: ترتیب اجرای مراحل بالا.

اگر گواهی یا کلید موجود برای یک Purpose شرایط D-107 را نداشته باشد، دستور با ExitCode 1 و کد دقیق خطا (مثل `certificate_validity_window_invalid`، `certificate_key_exportable`، `certificate_does_not_match_private_key`) متوقف می‌شود و **هیچ کلید یا گواهی‌ای را جایگزین، حذف یا بازتولید نمی‌کند**؛ پیام خروجی دو مسیر بازیابی را از هم تفکیک می‌کند (حالت A: تمدید گواهی با همان KeyId؛ حالت B: کلید ناسازگار → KeyId نسخهٔ جدید) — جزئیات در بخش ۱۴.

### ۳) تنظیم Vendor (ثبت تنظیمات هر Purpose)

مقادیر `environmentVariables` خروجی را دقیقاً تنظیم کنید (یا بخش `settings` را در منبع پیکربندی امن بگذارید یا پروفایل `Vendor.Host.SoftwareSigning` را با مقادیر واقعی تکمیل کنید):

```
FARANO_VENDOR_Signing__CertificateStore__Enabled=true
FARANO_VENDOR_Signing__CertificateStore__AssuranceLevel=SoftwareProtected
FARANO_VENDOR_Signing__CertificateStore__StoreLocation=CurrentUser        # Production: LocalMachine
FARANO_VENDOR_Signing__CertificateStore__StoreName=My
FARANO_VENDOR_Signing__CertificateStore__LicenseKey__KeyId=vendor-license-v1
FARANO_VENDOR_Signing__CertificateStore__LicenseKey__Thumbprint=<اثر انگشت License>
FARANO_VENDOR_Signing__CertificateStore__ProvisioningKey__KeyId=vendor-provisioning-v1
FARANO_VENDOR_Signing__CertificateStore__ProvisioningKey__Thumbprint=<اثر انگشت Provisioning>
FARANO_VENDOR_Signing__CertificateStore__OperationalCommandKey__KeyId=vendor-operational-v1
FARANO_VENDOR_Signing__CertificateStore__OperationalCommandKey__Thumbprint=<اثر انگشت OperationalCommand>
```

بدون `OperationalCommandKey`، صدور مجوز کار می‌کند اما فرمان Lock/Unlock با 503 مسدود می‌ماند (Provider کلید دیگری را برای امضای فرمان قرض نمی‌گیرد و Unavailable می‌ماند).

### ۴) ثبت Vendor Trust

مقادیر `trustEntries` خروجی را در Trust Store متناظر همان Purpose بگذارید:

- License → `Licensing:TrustedSigningKeys:<KeyId>` با فیلد `PublicKeySubjectPublicKeyInfoBase64` (+ اختیاری `Revoked` — فقط برای ابطال عمدی، بخش ۱۶).
- Provisioning → آرایهٔ `ProvisioningSigningTrust:Keys` با فیلدهای `KeyId` و `PublicKeySubjectPublicKeyInfoBase64`.
- OperationalCommand → آرایهٔ `OperationalCommandSigningTrust:Keys` با فیلدهای `KeyId` و `PublicKeySubjectPublicKeyInfoBase64`.

این سه Trust Store مستقل‌اند؛ هیچ کلیدی را بین بخش‌ها جابه‌جا نکنید. Trust مربوط به ACK مشتری (`ProvisioningAcknowledgementTrust:Keys`، مقید به جفت `CustomerReference`/`InstallationCode`) هم مستقل است و به کلید OperationalCommand ربطی ندارد.

### ۵) خروجی Public Key (export-public)

کلید عمومی هر Purpose فعال را بعداً می‌توانید دوباره بگیرید:

```
dotnet Vendor.Host.dll --signing-certificate export-public
```

این دستور همهٔ Purposeهای تنظیم‌شده شامل OperationalCommand را خروجی می‌دهد، برای هر گواهی اعتبارسنجی ساختاری و کلید را انجام می‌دهد و فقط Material عمومی (SPKI، اثر انگشت، KeyId، Purpose) چاپ می‌کند؛ کلید خصوصی هرگز خروجی داده نمی‌شود. خروجی همان `create-self-signed` نیز برای همین منظور کافی است.

### ۶) انتقال احرازشدهٔ کلید عمومی به Customer

Trust را Customer مستقل ثبت می‌کند؛ بنابراین کلید عمومی باید از Vendor به نصب Customer منتقل و آنجا ثبت شود. قواعد الزامی:

- **فقط کلید عمومی منتقل شود.** کلید خصوصی هرگز از Windows CNG/KSP خارج نمی‌شود، در خروجی JSON نیست و نباید در هیچ فایل، پیام یا Logی ظاهر شود.
- **کانال احرازشده و مورد اعتماد:** انتقال از طریق کانال مدیریتی احرازشدهٔ بین دو تیم (مثلاً فایل امضا/رمزنگاری‌شده روی کانال انتقال مورد توافق، یا تحویل حضوری/کنترل‌شده) انجام شود؛ **هرگز از یک Endpoint عمومی و بدون احراز هویت** و هیچ‌گاه از مسیر اتصال مستقیم Vendor به دیتابیس Customer استفاده نشود — چنین اتصالی اصلاً وجود ندارد و نباید ساخته شود.
- **بررسی یکپارچگی و اصالت:** پیش از ثبت، اثر انگشت SHA-256 بایت‌های دقیق SPKI را در یک مسیر جداگانه (out-of-band) با فرستنده تطبیق دهید و سپس مقدار Base64 را عیناً کپی کنید؛ هر مغایرت = متوقف شدن.
- **برچسب‌دار بودن:** هر مقدار همراه `KeyId` و `Purpose` خودش منتقل می‌شود (فیلدهای `keyId`/`purpose`/`section` در `customerTrustEntries`)؛ کلید Provisioning و کلید OperationalCommand را هرگز با هم عوض نکنید — هر کدام در بخش متناظر خودش ثبت می‌شود.
- **استفاده از خروجی رسمی:** فهرست `customerTrustEntries` خروجی `create-self-signed` (یا خروجی `export-public`) مبنای انتقال است؛ نام بخش‌ها و مقدارها را دستی ننویسید و حدس نزنید.

### ۷) ثبت Customer Trust (Provisioning و License)

در پیکربندی **نصب Customer** (فایل تنظیمات/متغیرهای محیطی خودِ Customer — نه Vendor) مقادیر بخش `customerTrustEntries` را ثبت کنید:

- **بستهٔ Provisioning:** `Provisioning:TrustedVendorKeys:<KeyId>` = مقدار Base64 همان `publicKeySubjectPublicKeyInfoBase64` بخش provisioning. نوع داده: رشتهٔ Base64 حاوی SubjectPublicKeyInfo یک کلید ECDSA P-256 (حداکثر ۱۰۲۴ بایت) — ساختار از `CustomerProvisioningTrustStore.cs` (`ConfigurationCustomerProvisioningTrustStore`) خوانده می‌شود. `KeyId` داخل پکیج فقط Hint جستجوست و هیچ مادهٔ کلیدی از پکیج پذیرفته نمی‌شود. بدون این ثبت، بسته با خطای `provisioning_trusted_key_unknown` قبل از Apply رد می‌شود.
- **مجوز:** `Licensing:TrustedLicenseKeys:<kid>` = همان SPKI بخش license (از `ConfigurationLicenseTrustStore`). **هشدار بازنشستگی:** `Licensing:RetiredLicenseKeys:<kid>=true` یک توقف فوری است — اعتبارسنجی همان کلید با خطای `kid_retired` رد می‌شود و نصاب Customer در اعتبارسنجی بعدی، پاکت‌های نصب‌شده با آن کلید را نیز رد می‌کند؛ تا زمانی که مجوزهای تاریخی باید معتبر بمانند این پرچم را unset یا `false` بگذارید و فقط پس از خروج کامل از چرخه (بخش ۱۶) فعالش کنید.

هر دو مسیر Trust مستقل‌اند: ثبت در Vendor هیچ‌کدام را در Customer فعال نمی‌کند و Customer بدون Trust معتبر، Apply یا تأیید مجوز انجام نمی‌دهد.

### ۸) ثبت Customer Trust فرمان OperationalCommand

همان فرستهٔ انتقالی، بخش مربوط به فرمان را در پیکربندی Customer ثبت کنید:

- `Provisioning:TrustedVendorCommandKeys:<KeyId>` = Base64 SPKI کلید operational-command (ساختار در `CustomerVendorCommandTrustStore.cs`).
- ابطال عمدی: `Provisioning:RevokedVendorCommandKeys:<KeyId>=true` (رفتار fail-closed؛ مقدار نامعتبر boolean هم به‌عنوان خطا و هرگز Trust فعال تفسیر نمی‌شود).
- بدون ثبت یا با کلید باطل/ناشناخته، فرمان با خطای `vendor_command_trusted_key_invalid` رد می‌شود.
- این بخش عمداً از `Provisioning:TrustedVendorKeys` جداست: کلید ثبت‌شده برای بستهٔ Provisioning هرگز جایگزین Trust فرمان نمی‌شود و بالعکس.

### ۹) Restart و بررسی Health Check

Vendor را یک‌بار Restart کنید تا تنظیمات و Trust جدید خوانده شود، سپس:

- `/health/signing` باید 200 و `vendor-signing-provider` Healthy باشد؛
- در Development، تب «عملیات امنیتی» وضعیت امضا را نشان می‌دهد.

### ۱۰) صدور License

پس از ثبت تنظیمات (بخش ۳) و Trust در هر دو سمت (بخش‌های ۴ و ۷)، مسیر صدور مجوز فعال می‌شود: ثبت مشتری/Installation → درخواست → تأیید → ساخت پاکت با کلید License → تحویل فایل JSON مجوز. رفتار خطا:

- بدون Provider آماده → `license_issuance_unavailable` (HTTP 503)؛
- کلید امضای مجوز در Trust Vendor ثبت نشده/باطل شده باشد → `license_envelope_signing_key_untrusted` (HTTP 503)؛
- نصب Customer پاکت را با `Licensing:TrustedLicenseKeys` خودش مستقل تأیید می‌کند؛ اگر Trust مجوز در Customer ناقص باشد، تأیید آن‌طرفی fail-closed است.

### ۱۱) Provisioning

مسیر بستهٔ Provisioning: ثبت درخواست → تصمیم تأیید (طبق D-109 یک اپراتور مجاز Vendor می‌تواند درخواست خودش را نیز تصویب کند — تأیید دوم الزامی نیست؛ مجوزهای منبع و سیاست فعال‌سازی/MFA پیش از هر تصمیمی همچنان اعمال می‌شود) → امضا با کلید Provisioning در Vendor → خروجی فایل JSON بسته (POST مخصوص با antiforgery و `Cache-Control: no-store`) → انتقال بسته به Customer (همان قواعد انتقال امن) → بررسی مستقل در Customer: کلید ناشناخته → `provisioning_trusted_key_unknown`، امضای خراب/جابه‌جا → `provisioning_signature_invalid`، مغایرت مشتری/نصب → `provisioning_customer_mismatch` / `provisioning_installation_mismatch`. فقط پس از Verify موفق، Apply انجام می‌شود و ACK امضا می‌شود؛ طرف Vendor ACK را با `ProvisioningAcknowledgementTrust:Keys` (مقید به همان جفت مشتری/نصب) تأیید می‌کند.

### ۱۲) Lock/Unlock

فرمان Lock/Unlock فقط با سه Purpose آماده می‌شود. پیش‌نیازهای واقعی (صرف وجود کلید در گزارش یا Healthy شدن Health Check کافی نیست):

1. `OperationalCommandKey` در تنظیمات Vendor ثبت شده باشد (بدون آن، Provider بدون کلید اختصاصی `Unavailable` است؛ کلیدهای License/Provisioning قرض گرفته نمی‌شوند)؛
2. کلید عمومی فرمان در `OperationalCommandSigningTrust:Keys` (Vendor) و `Provisioning:TrustedVendorCommandKeys` (Customer) ثبت شده باشد؛
3. `/health/signing` Healthy باشد؛
4. یک امضای واقعی فرمان Lock تولید و توسط Customer مستقل Verify و ACK شده باشد.

در پیکربندی دو Purpose (فقط License و Provisioning)، Lock/Unlock در دسترس نیست و نباید «آماده» اعلام شود؛ صدور مجوز و Provisioning کار می‌کنند. حالت سه Purpose پس از کامل شدن شرط‌های بالا Ready می‌شود و وضعیت واقعی اجرا از ACK مشتری نمایش داده می‌شود.

### ۱۳) چرخش (Rotation) با حفظ اعتبار تاریخی

چرخش عادی هرگز دادهٔ تاریخی را باطل نمی‌کند. برای هر Purpose از License، Provisioning و OperationalCommand (هر کدام در Trust Store خودش؛ ACK جداگانه در انتهای همین بخش انجام می‌شود):

1. یک KeyId نسخهٔ جدید بسازید (مثلاً `vendor-license-v1` → `vendor-license-v2`).
2. با همان دستور `create-self-signed` و KeyId جدید، کلید/گواهی جدید بسازید (این دستور فقط Purposeهای License، Provisioning و OperationalCommand را می‌سازد — نه ACK).
3. کلید عمومی جدید را **به همان Trust Storeهای همان Purpose** اضافه کنید (Vendor و Customer).
4. **کلید عمومی قبلی را حفظ کنید: نه حذف، نه `Revoked=true`.** تا زمانی که مجوزها، بسته‌ها یا فرمان‌های امضاشده با کلید قبلی باید معتبر بمانند، Trust قبلی باید ثبت باشد (کلید Revoked بلافاصله همهٔ آن داده‌ها را رد می‌کند — رفتار fail-closed عمدی است).
5. مقادیر `KeyId`/`Thumbprint` تنظیمات را به مقادیر جدید تغییر دهید.
6. فقط پس از سیاست رسمی خروج کلید از چرخه (هیچ دادهٔ تاریخی‌ای دیگر نیاز به اعتبارسنجی با کلید قبلی ندارد)، دربارهٔ حذف یا بازنشستگی تصمیم بگیرید. `Revoked=true` فقط برای compromise یا ابطال امنیتی عمدی است، نه گام چرخش (بخش ۱۶).

سمت Customer نیز همین قاعده حاکم است: کلید قبلی provisioning در `Provisioning:TrustedVendorKeys`، کلید قبلی فرمان در `Provisioning:TrustedVendorCommandKeys` و کلید قبلی مجوز در `Licensing:TrustedLicenseKeys` باقی می‌مانند (بازنشستگی مجوز با `Licensing:RetiredLicenseKeys` فقط پس از پایان کامل نیاز تاریخی انجام می‌شود — فعال‌سازی آن اعتبارسنجی را با `kid_retired` متوقف می‌کند؛ بخش ۷).

**چرخش ACK جداگانه انجام می‌شود — نه با `create-self-signed`:** در سمت Customer ابتدا `KeyVersion` جدید را در تنظیمات ACK تنظیم کنید، سپس `Server --provisioning-ack-key create` را اجرا کنید (همین دستور، کلید/گواهی ACK را با نام نسخه‌دار می‌سازد و کلید موجود را جایگزین نمی‌کند). کلید عمومی جدید خروجی را در Vendor در `ProvisioningAcknowledgementTrust:Keys` (با همان جفت `CustomerReference`/`InstallationCode`) و در Customer در `Provisioning:TrustedAcknowledgementKeys:<KeyId>` ثبت کنید و کلید قبلی را برای داده‌های تاریخی حفظ کنید. **سپس حتماً Restart کنید:** سرویس Vendor را پس از ثبت trust جدید (trust به‌صورت singleton در startup بارگذاری می‌شود) و سرویس Customer را پس از تنظیم `KeyVersion` جدید (گزینه‌های امضاکنندهٔ ACK در startup نگه داشته می‌شوند) Restart کنید — بدون این Restartها همان امضاکنندهٔ قبلی فعال می‌ماند یا Vendor ACK امضاشده با کلید جدید را رد می‌کند. هیچ Trust مشترک یا انتقال ناخواسته بین Purposeها ایجاد نکنید.

### ۱۴) Recovery (بازیابی) — دو سناریوی کاملاً جدا

**حالت A — کلید خصوصی سالم و مطابق D-107، فقط گواهی نامعتبر** (منقضی/خارج از بازه، Key Usage ناقص):

1. گواهی نامعتبر را از Certificate Store حذف کنید.
2. `create-self-signed` را با **همان KeyId** دوباره اجرا کنید.
3. گواهی جدید روی همان کلید ساخته می‌شود؛ **کلید عمومی، KeyId و Trust قبلی بدون تغییر می‌مانند.**
4. **Thumbprint جدید را اعمال کنید:** خروجی دستور موفق، `Thumbprint` هر Purpose را چاپ می‌کند؛ آن را در تنظیمات Vendor (مثلاً `Signing:CertificateStore:LicenseKey:Thumbprint` یا متغیر محیطی `FARANO_VENDOR_Signing__CertificateStore__LicenseKey__Thumbprint` و معادل‌های `ProvisioningKey`/`OperationalCommandKey`) به‌روز و سرویس را Restart کنید — تنظیمات با thumbprint قدیمی به گواهی حذف‌شده اشاره می‌کند و تا اعمال آن `/health/signing` Unhealthy و امضا 503 می‌ماند.

**حالت B — کلید خصوصی ناسازگار یا مفقود** (`certificate_key_exportable`، `certificate_key_provider_unsupported`، کلید غیر CNG، غیر P-256، `certificate_key_not_machine_key` در Production، `certificate_does_not_match_private_key`، یا کلید ازدست‌رفته/بازسازی‌شده):

1. **این KeyId را دوباره استفاده نکنید** — حذف گواهی مشکلی را حل نمی‌کند و اجرای بعدی همان کلید ناسازگار را باز می‌کند.
2. برای همان Purpose یک KeyId نسخهٔ جدید بسازید (مثلاً `vendor-provisioning-v1` → `vendor-provisioning-v2`).
3. `KeyId`/`Thumbprint` تنظیمات را به‌روز کنید و کلید عمومی جدید را در Trust متناظر Vendor و Customer ثبت کنید.
4. کلید عمومی قبلی را تا زمان نیاز تاریخی حفظ کنید (بخش ۱۳)؛ فقط اگر کلید قبلی عمداً compromised شده، طبق بخش ۱۶ Revoked کنید.

پیام خطای ExitCode 1 دستور `create-self-signed` این دو حالت را با برچسب‌های «حالت A» و «حالت B» از هم تفکیک می‌کند و هیچ جایگزینی خودکار یا حذف مخفیانهٔ کلید انجام نمی‌دهد. اگر کلید خصوصی وجود نداشته باشد، `EnsureCertificate` با همان نام یک کلید تازه می‌سازد — بنابراین **هرگز پس از فقدان احتمالی کلید، با KeyId قبلی اجرا نکنید**؛ همیشه مسیر KeyId جدید (حالت B) را بروید.

### ۱۵) انتقال از CurrentUser به LocalMachine (Store Migration)

این مهاجرت است، نه چرخش: دو Store دو محل ذخیرهٔ مستقل‌اند و **کلید خصوصی غیرقابل‌استخراج از CurrentUser به LocalMachine کپی، منتقل یا Export نمی‌شود — هیچ راهکاری برای این کار وجود ندارد و نباید ادعا شود.**

1. روی میزبان Production، دستور `create-self-signed` را با `--store-location LocalMachine` (اجرای Administrator) اجرا کنید.
2. برای **هر Purpose از KeyId نسخهٔ جدید** استفاده کنید: `vendor-license-v1` → `vendor-license-v2`، `vendor-provisioning-v1` → `vendor-provisioning-v2`، `vendor-operational-v1` → `vendor-operational-v2`. KeyId قبلی را با Store جدید بازاستفاده نکنید.
3. کلیدهای خصوصی جدید به‌صورت MachineKey ساخته می‌شوند (الزام D-107 در Production).
4. کلیدهای عمومی جدید را از خروجی همان اجرا (یا `export-public`) بگیرید.
5. Trust جدید را به **Vendor و Customer** منتقل و ثبت کنید (بخش‌های ۴ تا ۸).
6. مقادیر `KeyId`/`Thumbprint` تنظیمات Vendor را به مقادیر جدید تغییر دهید.
7. **Trust عمومی کلیدهای قبلی را در هر دو سمت حفظ کنید** تا داده‌های تاریخی قابل اعتبارسنجی بمانند.
8. کلیدهای قدیمی فقط طبق سیاست Rotation (بخش ۱۳) بازنشسته شوند.

`CurrentUser` در Production همچنان توسط سیاست D-107 رد و راه‌اندازی متوقف می‌شود؛ هویت اجرای Windows Service باید به کلیدهای MachineKey دسترسی داشته باشد و `/health/signing` پس از Restart باید Healthy شود.

### ۱۶) Revocation (ابطال عمدی — جدا از چرخش)

Revocation فقط برای مواردی است که عمداً دیگر نمی‌خواهیم به کلید اعتماد کنیم: compromise، سرقت احتمالی یا ابطال امنیتی. **Revocation گام چرخش نیست** و بلافاصله اعتبارسنجی همهٔ داده‌های امضاشده با آن کلید را متوقف می‌کند (رفتار fail-closed عمدی).

- Vendor — مجوز: `Licensing:TrustedSigningKeys:<KeyId>:Revoked=true` → صدور/اعتبارسنجی با آن کلید با `license_envelope_signing_key_untrusted` (HTTP 503) متوقف می‌شود.
- Customer — فرمان: `Provisioning:RevokedVendorCommandKeys:<KeyId>=true` → `vendor_command_trusted_key_invalid`.
- Customer — ACK: `Provisioning:RevokedAcknowledgementKeys:<KeyId>=true`.
- مقدار نامعتبر boolean در هر پرچم Revoked یک خطای پیکربندی است و هرگز به‌عنوان Trust فعال خوانده نمی‌شود.

برای خروج تدریجی و بدون شکستن تاریخچه از Rotation (بخش ۱۳) استفاده کنید، نه Revocation.

### ۱۷) محدودیت‌های SoftwareProtected (شفاف)

سطح تضمین این مسیر `SoftwareProtected` است و **معادل TPM یا HSM نیست**: کلید در پروفایل کاربر/سیستم ویندوز نگهداری می‌شود و یک Administrator محلی می‌تواند بدون استخراج کلید، در حساب Vendor امضا بزند. بنابراین میزبان Vendor باید اختصاصی و از نظر مدیریتی محدود باشد؛ در Production این انتخاب با رویداد Audit (`vendor.signing.assurance.software-protected-selected`) ثبت و در لاگ هشدار داده می‌شود. Offline Revocation در این مسیر عمداً پشتیبانی نمی‌شود و طبق D-055 به HSM واقعی Production تعلق دارد؛ عملیات عادی ثبت مشتری، صدور مجوز و Lock/Unlock بدون این قابلیت کامل است.

**رفتار خطا:** پیکربندی ناقص یا نامعتبر Signing (به‌جز استثنای fatal تداخل دو Provider که در فهرست fatal همین بند می‌آید) هیچ‌گاه Vendor را Crash نمی‌کند و مانع ورود به پنل نمی‌شود؛ سرویس راه‌اندازی خطا را با LogLevel Critical ثبت می‌کند، Health Check همان Provider را Unhealthy نشان می‌دهد و تنها عملیات امضا با 503 مسدود می‌شود. سه وضعیت از هم تفکیک‌اند: Provider غیرفعال (اجرای عادی)، تنظیم ناقص (Unhealthy + 503)، و نقض سیاست امنیتی (توقف راه‌اندازی): SoftHSM در Production، شناسه‌های Development خارج از Development، در مسیر CNG اجرای Production با Store غیر از `LocalMachine` و فعال شدن هر دو Provider همزمان (`Signing:Pkcs11:Enabled` و `Signing:CertificateStore:Enabled` هر دو true باشند — در startup با `InvalidOperationException` throw می‌شود و ورود به پنل را مسدود می‌کند) و پیکربندی Development signing با `StateDirectory` یا `ModulePath` نسبی (که `DevelopmentSigningOptions.Validate()` در startup با `InvalidOperationException` رد می‌کند)، همه fatal هستند و با Catch عمومی دور زده نمی‌شوند.

**خطاهای رایج و پیام قابل اقدام:**

| نشانه | علت | اقدام |
| --- | --- | --- |
| `license_issuance_unavailable` (HTTP 503) | هیچ Provider امضا فعال/آماده نیست | تنظیمات بخش ۳ و Trust بخش‌های ۴ و ۷ را کامل و Vendor را Restart کنید |
| `license_envelope_signing_key_untrusted` (HTTP 503) | کلید امضای مجوز در `Licensing:TrustedSigningKeys` ثبت نشده یا `Revoked=true` است | ثبت/بازیابی Trust مجوز (بخش‌های ۴ و ۱۳)؛ Revocation فقط عمدی باشد (بخش ۱۶) |
| `provisioning_trusted_key_unknown` | کلید بسته در `Provisioning:TrustedVendorKeys` Customer ثبت نشده است | بخش ۷ را کامل کنید (ثبت در Vendor به‌تنهایی کافی نیست) |
| `vendor_command_trusted_key_invalid` | کلید فرمان در `Provisioning:TrustedVendorCommandKeys` Customer ثبت نشده/باطل است | بخش ۸ را کامل کنید |
| `/health/signing` Unhealthy با CNG فعال | گواهی با Thumbprint تنظیم‌شده در Store نیست یا ساختارش نامعتبر است | خروجی `create-self-signed` را با تنظیمات مقایسه کنید؛ برای گواهی نامعتبر حالت A و برای کلید ناسازگار حالت B (بخش ۱۴) |
| توقف راه‌اندازی با «LocalMachine (MachineKey) certificate store» | Production با `StoreLocation=CurrentUser` | مهاجرت بخش ۱۵ را با KeyId نسخهٔ جدید اجرا کنید |
| توقف راه‌اندازی با پیام SoftHSM/Development artefact | نقض سیاست محیطی | تنظیمات Development را از Production حذف کنید |
| `certificate_does_not_match_private_key` هنگام create-self-signed | جفت کلید/گواهی ناسازگار است | **حالت B (بخش ۱۴): KeyId نسخهٔ جدید** — حذف گواهی کافی نیست |
| Lock/Unlock با 503 ولی صدور مجوز کار می‌کند | `OperationalCommandKey` یا Trust فرمان در یکی از دو سمت ثبت نشده | بخش‌های ۸ و ۱۲ را کامل کنید |
| پس از Restart امضا کار نمی‌کند و Unhealthy است | کلید/گواهی در دسترس هویت سرویس نیست | دسترسی هویت سرویس به Store و کلید را بررسی کنید؛ برای LocalMachine حساب سرویس را بررسی کنید |
## امضای خودکار Development (SoftHSM2 / PKCS#11) — سناریوی اختیاری

این زیرساخت دیگر بخشی از مسیر پیش‌فرض نیست: پروفایل استاندارد `Vendor.Host` در `launchSettings.json` امضای Development را فعال نمی‌کند، اجرای Vendor هرگز چیزی دانلود نمی‌کند، `msiexec` را اجرا نمی‌کند و پنجرهٔ Windows Installer/UAC نشان نمی‌دهد. برای استفاده، پروفایل `Vendor.Host.SoftHsmSigning` را انتخاب کنید یا `FARANO_VENDOR_DevelopmentSigning__Enabled=true` تنظیم کنید؛ نصب خودکار SoftHSM2 فقط با `DevelopmentSigning:AutoInstall=true` (پیش‌فرض: `false`) و با تأیید صریح UAC انجام می‌شود. ورود به پنل و ثبت مشتری به این سناریو وابسته نیست.

**علت خطا:** پیام `license_issuance_unavailable` (HTTP 503) یعنی هیچ Signing Provider فعال نبود؛ Approval بدون تغییر `Pending` می‌ماند و پس از آماده‌شدن امضا دوباره قابل تأیید است.

**چه چیزی خودکار است (فقط Development، فقط با فعال‌سازی صریح):**
1. شناسایی SoftHSM2؛ و تنها اگر `DevelopmentSigning:AutoInstall=true` صریحاً تنظیم شده باشد، MSI پین‌شدهٔ `disig/SoftHSM2-for-Windows v2.5.0` دانلود، SHA-256 آن (`F9215D8F3965327519B09483AC29FF2A90306DA95239859489F69E44185C599C`، محاسبه‌شده 2026-12-11) تأیید و با `msiexec` اجرا می‌شود؛ تنها تعامل کاربر، تأیید پنجرهٔ UAC ویندوز است. اگر رد شود، پیام فارسی دقیق (`install_declined`) نمایش داده و هیچ تغییری در سیستم اعمال نمی‌شود. روی Linux/macOS نصب خودکار انجام نمی‌شود (`install_unsupported_platform`) و باید `softhsm2` نصب باشد.
2. ساخت Token پایدار و سه کلید مستقل (`license-dev-v1`، `provisioning-dev-v1`، `offline-revocation-dev-v1`)؛ اجرای مجدد چیزی تکرار نمی‌کند.
3. انتشار کلیدهای عمومی در Trust Storeها و بازیابی خودکار پس از Restart یا قطع اتصال.

**مسیرها:** پوشهٔ وضعیت `%LOCALAPPDATA%\Faranou\Vendor\Signing\Development` (Linux: `$XDG_DATA_HOME` یا `~/.local/share/Faranou/Vendor/Signing/Development`) شامل `tokens/`، `softhsm2.conf`، `state.json` (تاریخچهٔ غیرمحرمانهٔ ساخت Token/کلید)، `public-keys.json`، `bootstrap.lock`. PIN فقط در Windows Credential Manager (هدف `Faranou.Vendor.Development.Signing.<hash>`) یا فایل `pins.json` با مجوز 0600 روی غیر Windows. هیچ کلید خصوصی یا PIN در Git/appsettings/Log/CI نیست.

**تنظیمات/متغیرها:** `FARANO_VENDOR_DevelopmentSigning__Enabled=true` (فقط در پروفایل اختیاری `Vendor.Host.SoftHsmSigning`)؛ اختیاری: `DevelopmentSigning:AutoInstall` (پیش‌فرض `false`)، `StateDirectory`، `ModulePath`، `UtilityPath`، `RecoveryIntervalSeconds`. اگر `Signing:Pkcs11:Enabled` یا `Signing:CertificateStore:Enabled` صریحاً تنظیم شده باشد، همان مقدم است و Bootstrap اجرا نمی‌شود.

**دستورهای مدیریتی (Development):** `dotnet run --project Vendor/Vendor.Host -- --development-signing status` (فقط کلیدهای عمومی چاپ می‌شود) و `-- --development-signing rotate [license|provisioning|offline-revocation]` برای چرخش کلید؛ کلید قدیمی در Trust می‌ماند تا لایسنس‌های قبلی معتبر بمانند. پس از چرخش، Vendor را یک‌بار Restart کنید تا Trust جدید بارگذاری شود (پنل `restartRequired` را نشان می‌دهد).

**پایش و عیب‌یابی:** تب «عملیات امنیتی ← آمادگی سامانه» زیرسیستم `signing_infrastructure` (ابزار، Token، کلیدها، اتصال PKCS#11، آخرین سلامت/خطا، بازیابی، اثر انگشت کلیدها) را نشان می‌دهد و سلامت `vendor-signing-provider` در Health Check ثبت می‌شود. کدهای خطا: `module_not_found`، `install_declined`، `install_failed`، `token_init_failed`، `env_not_applied`، `pin_unavailable` (Token موجود ولی PIN ذخیره نیست؛ Token دوباره مقداردهی نمی‌شود؛ ابتدا PIN را از Credential Manager/`pins.json` یا پشتیبان بازگردانید؛ حذف فقط پوشهٔ `tokens` راه‌حل نیست)، `token_lost` (state.json هست ولی Token نیست؛ کلید جایگزین ساخته نمی‌شود: پوشهٔ tokens را از پشتیبان بازگردانید)، `committed_key_missing` (کلید منتشرشده روی Token موجود نیست؛ هرگز با همان KeyId بازتولید نمی‌شود؛ Token را بازیابی کنید یا بازنشانی کامل عمدی انجام دهید)، `trust_key_revoked` (کلید فعال در پیکربندی Trust باطل‌شده است؛ صدور غیرفعال می‌ماند)، `state_directory_not_private` (پوشهٔ وضعیت/Token برای حساب‌های دیگر قابل‌خواندن یا نوشتن است؛ مجوز را به مالک تنها محدود کنید: Unix حالت `0700`، Windows ACL فقط کاربر/Administrators/SYSTEM)، `state_missing_manifest_present` (public-keys.json منتشر شده ولی state.json نیست؛ هیچ کلیدی ساخته نمی‌شود، state.json را از پشتیبان برگردانید)، `publication_inconsistent` (انتشار و بازگردانی manifest هر دو ناموفق؛ state.json مرجع معتبر است و اجرای بعدی Vendor، public-keys.json را از آن بازتولید می‌کند؛ فایل‌ها را دستی ویرایش نکنید)، `pin_rejected` (برای PIN کاربر یا SO؛ همان PIN در همان فرایند دوباره امتحان نمی‌شود)، `publication_failed` (انتشار `public-keys.json`/`state.json` ناموفق بود؛ نسخهٔ قبلی فعال و بدون تغییر می‌ماند)، `restart_required_for_trust` (Token پس از شکست راه‌اندازی بازیابی شد ولی کلیدهایش در Trust برنامهٔ در حال اجرا نیست؛ Vendor را دوباره اجرا کنید)، `trust_conflict` (برای یک KeyId پیکربندی Trust کلید عمومی متفاوتی دارد)، `pin_rejected` (تلاش مجدد نمی‌شود)، `lock_timeout`، `key_validation_failed`، `duplicate_key_objects`. **بازیابی عادی (بدون از دست رفتن کلیدها):** ابتدا PIN یا پشتیبان Token را بازگردانید؛ Token موجود هرگز دوباره مقداردهی نمی‌شود و PIN موجود عوض نمی‌شود. اگر فرایند بین `C_InitToken` و `C_InitPIN` متوقف شده باشد، اجرای بعدی با PIN ذخیره‌شده و `TokenFlags.UserPinInitialized` تشخیص می‌دهد و فقط `InitPin` را کامل می‌کند.

**محدودیت PIN ردشده:** پس از `pin_rejected`، PIN همان مقدار در همان فرایند دوباره به Token داده نمی‌شود (جلوگیری از قفل‌شدن Token). این حافظه **فقط در حافظهٔ همان فرایند** است. اصلاح PIN ذخیره‌شده تا Restart برنامه اثر زنده ندارد؛ پس از اصلاح، Vendor را دوباره اجرا کنید. بازیابی با PIN معتبر پس از قطع اتصال بدون این محدودیت کار می‌کند.

**بازنشانی کامل (هشدار: مخرب و عمدی):** فقط وقتی PIN و پشتیبان Token در دسترس نیست و از دست رفتن کلیدها پذیرفته است: پوشهٔ وضعیت و ورودی Credential Manager را حذف و Vendor را اجرا کنید. کلیدهای جدید ساخته می‌شود و لایسنس‌های قبلی Development دیگر معتبر نخواهند بود. این مسیر بازیابی عادی نیست و خودکار اجرا نمی‌شود.

**Staging/Production:** SoftHSM در Production **رد می‌شود** (`Pkcs11SigningEnvironmentPolicy`). Production برای مسیر PKCS#11 با HSM/KMS واقعی و `Signing:Pkcs11:*` پیکربندی می‌شود (Offline Revocation همیشه HSM است، D-055؛ برای License/Provisioning امضاکنندهٔ CNG پذیرفته‌شدهٔ D-107 همچنان مجاز است؛ پذیرش D-107 شامل OperationalCommand نیست)؛ Staging Token و کلید جدا (بدون پیشوند `FaranouVendorDev` و بدون `-dev-v`) می‌خواهد.
