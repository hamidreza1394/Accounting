# آمادگی استقرار محلی و راه دور Vendor فرانو

- **Issue:** [#768](https://github.com/hamidreza1394/Accounting/issues/768)
- **مبنای بررسی:** main@110d797fe7a3a40466c7ff3aa520cfa73ff22536؛ بازبینی 2026-11-27 پس از Merge PR #800 (Issue #797)
- **وضعیت این سند:** نقشه اجرای مرحله‌ای؛ نه Runbook اجراشده و نه گواه Production readiness.
- **هدف:** اجرای مستقل Vendor در Visual Studio روی سیستم توسعه و استقرار آن روی Windows Server، با امکان تغییر endpoint بدون تغییر کد Customer.

## ۱) معماری مورد تأیید

Vendor یک Control Plane مستقل باقی می‌ماند و Customer Installation یک Data Plane مستقل است:

- Vendor مسئول مدیریت مشتری، Installation، سفارش/پرداخت، Provisioning، صدور و مدیریت License و API مرکزی است.
- Customer مسئول اجرای فرانو، نگهداری داده‌های عملیاتی، اعتبارسنجی License، Runtime Gate و اعمال Provisioning است.
- Vendor DB و Customer DB مستقل‌اند. Vendor نباید Connection String دیتابیس عملیاتی Customer را نگهداری کند یا مستقیماً به آن SQL بزند.
- برای V1 یک Vendor Host شامل API و Management UI کافی است؛ ایجاد Microservice، Message Broker یا سرویس ابری جدید بدون نیاز اثبات‌شده مجاز نیست.
- آدرس Vendor API در Customer باید تنظیم محیطی باشد. جابه‌جایی از localhost به IP/DNS نباید هویت Tenant، Installation، Customer یا License را تغییر دهد.

## ۲) وضعیت واقعی اجزای مرتبط در مبنای بررسی

| حوزه | وضعیت در main | پیامد برای استقرار |
|---|---|---|
| Solution مستقل | Vendor.sln در ریشه مخزن؛ Host در Vendor/Vendor.Host/Vendor.Host.csproj؛ PR #796/#799 خطاهای Solution و Configuration را اصلاح کردند | پایه اجرای مستقل و CI تأیید شده؛ اجرای واقعی در Visual Studio هنوز باید روی دستگاه توسعه اثبات شود |
| جداسازی Vendor/Customer | مرز پروژه و دیتابیس مستقل در معماری وجود دارد | در Staging باید دو دیتابیس مستقل با دو Connection String مجزا ساخته شوند |
| Native Windows Service hosting (#768/#787) | PR #787 برای دو Host نام‌های مستقل `Farano Vendor` و `Farano Customer` را اضافه کرد؛ CLI/Key Ceremony console-only است؛ CI پس از Merge #787 برابر ۲۰/۲۰ و main@110d797 پس از #800 برابر ۱۶/۱۶ موفق | **Not Verified عملیاتی** — نصب واقعی سرویس، هویت سرویس، ACL و اتصال SQL روی میزبان هدف اجرا نشده است |
| CNG مرکزی | Provider ویندوزی CNG/Certificate Store برای License و Provisioning پیاده شده و با Signing:CertificateStore:Enabled opt-in می‌شود | کلید واقعی، ACL هویت سرویس و Key Ceremony روی میزبان هدف هنوز عملیاتی تأیید نشده‌اند |
| PKCS#11 | مسیر مجزای D-055/D-056 برای دامنه‌هایی که D-107 supersede نکرده باقی است | PKCS#11/HSM پیش‌نیاز signer مرکزی License/Provisioning در Vendor V1 نیست |
| Publish guard (D-041/G2) | PR #771 گارد و نرمال‌سازی مسیر Windows را وارد main کرد؛ PR #787 سه dependency دقیق Windows Service را به allow-list افزود | پذیرش مالک و ممیزی دستی artifact هدف هنوز انجام نشده است |
| Deployment workflow (D-041/G5) | workflow مسیرمحدود Vendor CI وجود دارد؛ استقرار مقصد واقعی انتخاب/پیکربندی نشده | Staging deploy باید مستقل از CI و بدون signing key در CI طراحی شود |
| Provisioning v5 | Customer verifier، CompanyReference mapping و Apply اتمیک در کد موجود است؛ Gate Vendor همچنان fail-closed و بسته است | وجود Consumer به معنی مجازبودن صدور v5 یا بازکردن Gate نیست |
| Bootstrap | Enrollment موجود است؛ Bootstrap مستقل TenantOwner/Dedicated/Offline طبق D-110 هنوز NotImplemented است | این دو را یکی نگیریم؛ پیش از استفاده از این مسیر باید D-110 تکمیل شود |
| Trust و ACK | پایه verifier/ACK وجود دارد؛ توزیع/چرخش Trust و آزمون دو میزبان روی شبکه واقعی باقی است (#235) | یکپارچگی بین Vendor و Customer هنوز Operationally Verified نیست |
| Runtime Gate | پیاده‌سازی شده ولی Licensing:RuntimeGate:Enabled پیش‌فرض خاموش است | فقط در Staging ایزوله و پس از تکمیل پیش‌نیازها قابل آزمایش کنترل‌شده است |
| Audit Production | قرارداد و startup guard fail-closed موجود؛ sink مستقل Production provision نشده (#107) | Production readiness قابل ادعا نیست |
| Database routing | Routing foundation وجود دارد، اما اتصال کامل به مسیر عملیاتی DbContext در وضعیت بررسی‌شده اثبات نشده | Staging اول با توپولوژی فعال فعلی و یک DB برای هر Installation انجام شود؛ پشتیبانی عملیاتی همه توپولوژی‌ها ادعا نشود |

منابع وضعیت: docs/DECISIONS.md (D-041، D-055 تا D-058، D-107، D-110 تا D-113)، docs/LICENSING.md، docs/SECURITY.md، docs/VENDOR_OPERATIONAL_READINESS_CHECKLIST.md و Issueهای #107/#228/#235/#236/#392/#396.

## ۳) پروفایل‌های استقرار

### A. Local Development

- اجرای Vendor.sln در Visual Studio 2026 نسخه 18.0 یا بالاتر و .NET 10 SDK؛ مسیر Host اجرایی Vendor/Vendor.Host/Vendor.Host.csproj است.
- اجرای مستقیم Host از ریشه مخزن پس از تنظیمات: dotnet run --project Vendor/Vendor.Host/Vendor.Host.csproj.
- PR #787 پشتیبانی Native Windows Service را با `UseWindowsService` و ServiceName برابر `Farano Vendor` اضافه کرده است؛ هنگام اجرای تعاملی در Visual Studio/Console رفتار توسعه حفظ می‌شود و فرمان‌های CLI/Key Ceremony پیش از فعال‌سازی Service lifetime خاتمه می‌یابند. این تغییر سرویس را نصب نمی‌کند و حساب سرویس/ACL نمی‌سازد.
- برای آماده‌سازی UI مستقل Vendor، دستورات تأییدشده CI عبارت‌اند از: در Vendor/Vendor.Web اجرای npm ci، npm run typecheck، npm test و npm run build؛ سپس از ریشه مخزن اجرای dotnet publish Vendor/Vendor.Host/Vendor.Host.csproj --configuration Release --output <absolute-output-path>. مسیر خروجی باید خارج از سورس و مجزا از Customer publish باشد.
- خروجی Vendor باید حداقل Faranou.Vendor.Host.dll، wwwroot/index.html و bundleهای JS/CSS در wwwroot/assets داشته باشد. **به‌روزرسانی فاز ۴ (2026-12-05):** بستهٔ ویندوزی (`win-x64`) علاوه بر بررسی قبلی، با گارد مستقل Vendor (`Vendor/deploy/windows/verify_vendor_publish.py` + `vendor-publish-policy.json`) در برابر Allow-list اسمبلی، ارجاع اجباری در `deps.json`، پسوند/مسیرهای ممنوع و الگوهای Secret/کلید خصوصی اعتبارسنجی می‌شود (Job `windows-vendor-publish`). این گارد مستقل از گارد انتشار Customer (D-041 G2) است و جایگزین آن نیست. جزئیات: `docs/VENDOR_PUBLISH_ARTIFACT.md`.
- اجرای Host منتشرشده از پوشه خروجی: dotnet Faranou.Vendor.Host.dll. فرمان bootstrap-admin برای ساخت اولین اپراتور Vendor یک فرمان تعاملی و یک‌بارمصرف است؛ FARANO_VENDOR_Bootstrap__Secret باید از Secret Store/Environment و حداقل ۳۲ بایت باشد. این فرمان فقط مدیر Vendor را می‌سازد و به Bootstrap مدیر Customer طبق D-110 ارتباطی ندارد.
- Host فقط از Configuration با پیشوند FARANO_VENDOR_ استفاده می‌کند. کلید اتصال Vendor DB برابر ConnectionStrings:VendorDb و نام متغیر محیطی آن FARANO_VENDOR_ConnectionStrings__VendorDb است؛ هیچ مقدار پیش‌فرض یا fallback به Customer DB وجود ندارد.
- در Production، FARANO_VENDOR_DataProtection__KeysDirectory باید به مسیر absolute و پایدار با ACL محدود به هویت سرویس اشاره کند و FARANO_VENDOR_AllowedHosts باید فهرست صریح میزبان‌های مجاز باشد؛ wildcard پذیرفته نیست. تنظیمات و کلیدهای Data Protection بین Staging و Production مشترک نشوند.
- **به‌روزرسانی D-129 (2026-12-02):** اعمال Migrationهای **افزودنی** Vendor از طریق محافظ Schema انجام می‌شود: Development با تأیید مدیر در پنل، Production/Staging خودکار هنگام راه‌اندازی (کنترل با `FARANO_VENDOR_SchemaUpdate__Mode` و اتصال اختیاری `FARANO_VENDOR_ConnectionStrings__VendorMigrationDb` برای کاربر دارای حق DDL). پیش از هر DDL هویت دیتابیس مقصد (نام سرور، نام دیتابیس و `service_broker_guid` از خود SQL Server) با دیتابیس Runtime مقایسه می‌شود؛ هر عدم تطابق یا هویت اثبات‌نشده بدون هیچ DDL رد می‌شود. دیتابیس خالی/بیگانه (`Unsafe`) و Migration مخرب یا دارای SQL خام (`ReviewRequired`) هرگز خودکار یا از پنل اعمال نمی‌شود و باید توسط مدیر پایگاه داده دستی بررسی و اجرا شود. اگر در Auto دیتابیس برای کل بودجهٔ تلاش مجدد (حدود دو دقیقه) در دسترس نباشد، Host با کد خروج غیرصفر متوقف می‌شود تا سرویس‌دهنده آن را دوباره راه‌اندازی کند؛ برای سرویس‌های Production بازیابی خودکار سرویس را فعال کنید. **Backup:** سامانه وجود Backup را بررسی نمی‌کند؛ پیش از ارتقای Production خودتان Backup بگیرید. Migration دیتابیس مشتری مشمول این تغییر نیست. جزئیات: D-129 در `docs/DECISIONS.md`.
- بررسی Migrationهای Vendor با فرمان مستندشده انجام می‌شود: dotnet ef migrations list --project Vendor/Vendor.Persistence/Vendor.Persistence.csproj --startup-project Vendor/Vendor.Persistence/Vendor.Persistence.csproj --context VendorDbContext. فرمان دستی EF فقط برای دیتابیس توسعه‌ای Vendor و برای Migrationهای وضعیت `ReviewRequired` (مخرب/SQL خام) توسط مدیر پایگاه داده و پس از Backup و بازبینی است؛ Migrationهای افزودنی Production/Staging طبق D-129 خودکار اعمال می‌شوند. روی DB اصلی Customer هرگز اجرا نشود.
- نمونه تنظیم موقت PowerShell (فقط placeholder؛ مقدار واقعی را در محیط خود وارد کنید): $env:FARANO_VENDOR_ConnectionStrings__VendorDb = '<Vendor-only SQL Server connection string>'. مقدار واقعی را در Git یا گزارش ثبت نکنید.
- **User Secrets (Development):** پروژه `Vendor.Host` دارای `UserSecretsId` است، بنابراین `dotnet user-secrets set "ConnectionStrings:VendorDb" "<Vendor-only connection string>" --project Vendor/Vendor.Host/Vendor.Host.csproj` برای اجرای محلی بدون قرار دادن مقدار در مخزن کار می‌کند. Environment بر User Secrets اولویت دارد و User Secrets فقط در Development خوانده می‌شود. جزئیات: `docs/VENDOR_DEVELOPMENT_SETUP_RUNBOOK.md` بخش ۱.۱.
- اگر Development بدون اتصال Vendor DB روی غیر-Windows اجرا شود (یا روی Windows بدون `DevelopmentSetup:Enabled`)، Host پیش از `AddVendorPersistence` یک پیام اقدام‌پذیر ASCII چاپ می‌کند و سپس مانند قبل متوقف می‌شود؛ این تشخیص فقط Development است و Staging/Production را تغییر نمی‌دهد.
- اجرای Customer در پردازه/پورت مستقل؛ برای آزمون integration حداقل دو process مستقل لازم است.
- استفاده از دو دیتابیس آزمایشی مستقل، مثلاً FaranoVendor_Dev و FaranoCustomer_Dev؛ نام‌ها نمونه‌اند و باید با محیط واقعی هماهنگ شوند.
- برای EF Core نیز همان FARANO_VENDOR_ConnectionStrings__VendorDb باید فقط به Vendor DB اشاره کند. ابزار EF را دستی فقط روی دیتابیس توسعه‌ای Vendor یا برای Migrationهای `ReviewRequired` (پس از Backup و بازبینی مدیر پایگاه داده) اجرا کنید؛ بقیهٔ Migrationهای Vendor طبق D-129 توسط محافظ Schema اعمال می‌شوند. Migration مشتری Issue/مسیر مستقل خودش را دارد.
- در این مرحله از کلید و داده Production استفاده نشود.

- پروفایل Visual Studio `Vendor.Host` مرورگر را به `https://localhost:5001/` می‌فرستد. در نبود اتصال، setup-only mode ریشه را به `/development/database-setup` هدایت می‌کند؛ با اتصال ذخیره‌شده یا پیکربندی‌شده، UI عادی از ریشه باز می‌شود. نیازی به تغییر دستی launch URL بین دو حالت نیست.
- در نبود اتصال، Host سبک setup بدون Persistence/Identity بالا می‌آید. فرم Development پس از آزمون، Provisioning هفت‌مرحله‌ای Vendor DB و ایجاد هویت Runtime کم‌اختیار را اجرا می‌کند و اتصال Runtime را در Windows Credential Manager همان کاربر ذخیره می‌کند. Environment/Configuration صریح بر Credential Manager اولویت دارد.
- صفحه و APIهای setup loopback-only هستند. در setup-only mode، Host صریحاً روی `https://localhost:5001` bind می‌شود؛ در full-host mode، endpointها پشت FallbackPolicy و cookieهای auth/antiforgery با `SecurePolicy.Always` هستند. POST/DELETE و عملیات Provisioning با console challenge، Origin، antiforgery و rate limit محافظت می‌شوند. صفحه رمز را در browser storage پایدار نمی‌کند.
- پس از Provisioning دیتابیس، حساب مدیر Vendor هنوز وجود ندارد. اولین مدیر با فرمان تعاملی یک‌بارمصرف `bootstrap-admin` ساخته می‌شود؛ این فرمان اتصال ذخیره‌شده Credential Manager را می‌خواند، مگر آنکه تنظیم صریح وجود داشته باشد. Username، email، password و TOTP enrollment در کنسول تعاملی انجام می‌شوند؛ هیچ مدیر seed یا endpoint ثبت‌نام عمومی وجود ندارد.
- فرمان bootstrap باید در Visual Studio Terminal یا PowerShell تعاملی اجرا شود؛ پنجره Output یا ورودی/خروجی redirect‌شده پشتیبانی نمی‌شود. نمونهٔ فرمان و پاک‌سازی راز در Vendor README و فرم setup آمده است.
- در full-host mode، درخواست دستی `/development/database-setup` پیش از ورود مدیر می‌تواند HTTP 401 بدهد؛ این رفتار امنیتی است، نه نشانهٔ خرابی دیتابیس. آدرس عادی `/` صفحه ورود را نشان می‌دهد.
- صفحه setup از assetهای embedded محلی و UI اصلی از Vendor.Web React/TypeScript/Tailwind با bundle محلی استفاده می‌کند؛ CDN و منابع runtime خارجی اضافه نمی‌شوند.
- PR #800 (Issue #797) در main ادغام شده است؛ PR جاری Issue #814 این تجربه و runbook را تکمیل می‌کند. اجرای عملیاتی روی Windows Credential Manager و SQL Server دستگاه مالک همچنان فقط با اجرای واقعی همان محیط قابل تأیید است.

### B. Staging روی Windows Server

- Host مستقل Vendor روی Windows Server یا Windows VM اختصاصی اجرا شود.
- در صورت انتخاب Windows Service، نصب/ثبت سرویس و هویت آن باید توسط اپراتور روی میزبان هدف انجام شود؛ PR #787 فقط Host lifetime و نام سرویس را فراهم می‌کند. نام سرویس Vendor برابر `Farano Vendor` است؛ نام Customer برابر `Farano Customer`. هیچ حساب مشترک یا دسترسی پیش‌فرض اضافه نشده است.
- بررسی read-only Migrationهای Customer در `PendingDatabaseMigrationCheckService` پس از `ApplicationStarted` اجرا می‌شود تا ثبت در SCM را معطل نکند؛ این سرویس Migration را اعمال نمی‌کند.
- Vendor DB و Customer DB از نظر نام، دسترسی، credential و backup جدا باشند.
- Endpoint عمومی فقط با HTTPS و گواهی معتبر استفاده شود؛ IP عمومی به گواهی دارای IP SAN نیاز دارد. Endpoint خصوصی فقط روی LAN/VPN مورد اعتماد با CA معتبر داخلی.
- SQL Server به اینترنت عمومی باز نشود؛ فقط Hostهای مجاز به آن دسترسی داشته باشند.
- Signing key آزمایشی Staging روی همان میزبان/هویت سرویس و در Certificate Store طبق D-107 آماده شود؛ private key فقط non-exportable MachineKey باشد.
- CNG فقط پس از اجرای Key Ceremony و بررسی ACL/Health روی میزبان هدف فعال شود. نبود گواهی/کلید یا خطای Provider باید fail-closed بماند.
- Customer endpoint از تنظیمات قابل تغییر باشد؛ تغییر endpoint نباید به تغییر Tenant/Installation binding منجر شود.
- در ابتدا دو process مستقل و دو دیتابیس SQL Server مستقل روی یک میزبان قابل قبول است؛ اما این نتیجه جای آزمون دو میزبان/دو OS و شبکه واقعی را نمی‌گیرد.

### C. Production

Production فقط پس از بسته‌شدن شواهد زیر قابل ارزیابی است:

- Key Ceremony و ACL سرویس CNG، Trust Store، rotation/overlap، revocation و recovery طبق #236.
- Trust distribution/rotation، consumer readiness و signed ACK در Customer طبق #235.
- Bootstrap اختصاصی TenantOwner طبق D-110/#392.
- Activation/Runtime Gate و online/offline sync طبق #396/#394.
- Delivery/ACK/Applied tracking برای Amendment طبق #393/#394 و تصمیم قراردادی مصوب.
- Production Audit Sink مستقل با identity/failure-domain جدا، retention، alerting و recovery drill طبق #107.
- Publish allow-list کامل، artifact inspection و استقرار تکرارپذیر طبق D-041/G2/G5.
- آزمون واقعی دو میزبان، partition/retry، restore/recovery و سناریوهای منفی امنیتی.

## ۴) قرارداد تنظیمات و Endpoint

اصل الزامی: Customer باید فقط به یک آدرس API قابل پیکربندی متصل شود؛ آدرس نباید در کد یا Build ثابت شود.

- مقدار endpoint در Configuration Provider محیط قرار می‌گیرد؛ secrets و connection strings از User Secrets/Environment/Secret Store خوانده می‌شوند.
- Local، Staging و Production باید configuration و trust material مجزا داشته باشند.
- تغییر Host/IP/DNS صرفاً تغییر محل اتصال است و نباید InstallationId، Tenant identity، LicenseId یا public-key binding را بازتولید کند.
- اعتبارسنجی TLS نباید خاموش شود؛ HTTP عمومی، گواهی self-signed بدون trust توزیع‌شده و اعتماد به Host/X-Forwarded-Host برای Tenant resolution ممنوع است.
- قبل از افزودن کلید تنظیمات یا API جدید، کد فعلی Customer transport در #394 و قرارداد D-112/D-113 باید بررسی شود تا تنظیم تکراری یا پروتکل دوم ساخته نشود.

D-112 و D-113 تصمیم‌های پذیرفته‌شده‌اند، اما قرارداد کامل Provisioning/Endpoint و گردش‌کار تغییر Endpoint هنوز باید در کد اثبات شود.

## ۵) ترتیب اجرای کار

1. **Local host baseline:** بررسی کامل پروژه‌های Vendor.sln، launch settings، config، migrationها و تست‌ها؛ Build/Run/Debug از Visual Studio.
2. **Vendor staging database:** ساخت دیتابیس جدا و اجرای migrationهای Vendor فقط روی آن؛ ثبت مسیر backup/restore.
3. **Customer staging database:** نصب Customer مستقل با DB جدا و topology فعال فعلی؛ عدم استفاده از DB واقعی.
4. **CNG Staging ceremony:** ساخت کلید آزمایشی واقعی روی Windows، ACL سرویس، ثبت public trust material در Customer و تست امضا/اعتبارسنجی.
5. **Signed lifecycle:** ایجاد مشتری/Installation، صدور بسته واقعی Staging، دریافت و اعتبارسنجی Customer، ACK امضاشده و مشاهده وضعیت از پنل Vendor.
6. **Negative tests:** امضای نامعتبر، کلید ناشناخته، Customer/Installation اشتباه، payload دستکاری‌شده، انقضا، replay، ACK تکراری/ناسازگار، signer unavailable، TLS failure و قطع شبکه.
7. **Remote host:** تکرار همان Runbook روی Windows Server دوم یا VM؛ سپس آزمون واقعی بین دو میزبان.
8. **Production review:** فقط پس از شواهد مستقل #107/#235/#236/#392/#393/#394/#396 و تأیید مالک.

## ۶) گاردهای امنیتی غیرقابل مذاکره

- private signing key هرگز وارد Git، CI، customer package، Vendor DB، Customer DB، log یا backup عادی نمی‌شود.
- CI فقط build/test/publish validation انجام می‌دهد؛ امضای License/Provisioning با Production key در CI ممنوع است.
- Staging و Production از نظر DB، keys، trust، endpoint و مشتری‌ها کاملاً جدا هستند.
- هیچ Gate یا fail-closed control برای سبزکردن تست غیرفعال نمی‌شود.
- هیچ Customer migration روی دیتابیس عملیاتی اجرا نمی‌شود؛ Migrationهای Customer فقط از Issue/PR مستقل و با backup/rollback plan.
- Signing:CertificateStore:Enabled opt-in است؛ صرف داشتن configuration به معنی آمادگی کلید یا مجوز فعال‌سازی نیست.
- Signing:Pkcs11:Enabled را با CNG signer مرکزی یکی نکنید؛ D-107 فقط مسیر مرکزی License/Provisioning/Amendment را پوشش می‌دهد.
- لاگ‌ها فقط metadata امن، status و correlation ID را نگه می‌دارند؛ secret، token، private key و payload حساس log نمی‌شوند.

## ۷) محدودیت‌های فعلی و معیار اعلام آمادگی

| سطح | معیار اعلام |
|---|---|
| Local runnable | Vendor از Visual Studio اجرا و دیباگ شده، با DB توسعه‌ای مستقل و بدون secret در repository |
| Staging deployable | Publish مستقل و allow-list معتبر، Host ویندوزی، تنظیمات جدا، CNG ceremony و تست واقعی API |
| Customer integrated | Customer مجوز واقعی امضاشده را با trust مستقل اعتبارسنجی و ACK امضاشده برمی‌گرداند |
| Operationally verified | آزمون دو میزبان، rotation/recovery، قطع شبکه و negative cases با شواهد قابل بازتولید |
| Production ready | علاوه بر موارد بالا، Audit sink مستقل، alerting، backup/restore، امنیت میزبان و تأیید نهایی مالک |

در تاریخ این سند، هیچ‌یک از سطوح Local runnable، Staging deployable، Customer integrated یا Operationally verified به‌عنوان اجرای عملی روی میزبان هدف اثبات نشده‌اند. این سند نقشه راه و معیار پذیرش است و نباید به‌عنوان گزارش اجرای موفق استفاده شود.
