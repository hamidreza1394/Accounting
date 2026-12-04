# اصلاح و به‌روزرسانی ماتریس وضعیت Trade — ۲۰۲۶-۱۲-۰۳

- **مبنای مخزن:** `main@be4c0b4`
- **وضعیت سند:** فقط مستندات و بازبینی. هیچ کد، Schema، Migration، Backfill یا API تغییر نکرد؛ هیچ تستی در این گذر اجرا نشد؛ هیچ تصمیمی `Accepted` نشد.
- **رابطه با `TRADE_STATUS_MATRIX.md`:** بخش‌های ۱ تا ۱۶ آن سند رکورد تاریخی `main@9809baf` و به‌روزرسانی‌های بعدی‌اند و **حذف یا بازنویسی نشدند**. این سند فقط خانه‌هایی را جایگزین می‌کند که کد امروز با آن‌ها نمی‌خواند. پیشنهاد برای نگه‌داری: این بخش‌ها به‌عنوان «بخش ۱۷» به انتهای `TRADE_STATUS_MATRIX.md` منتقل شود (فایل اصلی در این PR دست‌نخورده مانده است).
- **مراجع:** `TRADE_S3_READINESS.md`، `TRADE_S3_EXECUTION_DESIGN.md`، `TRADE_TENANT_COMPANY_MIGRATION_PLAN.md`، `TRADE_S3_START_GATES.md`، `LICENSING_OPEN_DECISIONS.md`، `DECISIONS.md`.

---

## ۱. اصلاح خانه‌های کهنه

| ردیف در `TRADE_STATUS_MATRIX.md` | ادعای قبلی | وضعیت واقعی ۲۰۲۶-۱۲-۰۳ | شاهد |
|---|---|---|---|
| §۲.۱ Entitlement `TRADE_IMPORT` | «`DenyAllTradeModuleEntitlement`: Implemented؛ Persistence/API **Blocked** (#401، #392)» | **جایگزین شد**: `CompanyModuleTradeEntitlement` با ارزیابی بلادرنگ از `CompanyModuleActivationService` و `TrustedTenantResolver`؛ Fail-closed بدون Context یا با Intent نوشتن؛ بدون کش | `Server/Infrastructure/Trade/CompanyModuleTradeEntitlement.cs` (PR #874) |
| §۲.۶ «Entity و جدول `Tenant` در Core» | «NotImplemented؛ **Blocked**» | **Implemented**: `Domain/Tenant.cs`، `TenantConfiguration` با `ToTable("Tenants")`، و مهاجرت‌های Core | `20261202010000_CreateTenants` (PR #869) |
| §۲.۶ Rename Core | «NotImplemented» | **Implemented برای Core**: ستون‌های legacy Core به `CompanyId` تغییر نام یافتند و مالکیت Tenant افزوده شد | `20261202020000_RenameCoreLegacyTenantColumns`، `20261202030000_AddCoreTenantOwnership` |
| §۴ «Backfill» | «Manifest/Backfill آماده یا اجرا نشده» | **ابزار Implemented**: `Server.dll --backfill-tenants --manifest <path> [--apply --expected-sha256 <64-hex> --approved-by <id>]`؛ dry-run پیش‌فرض، تراکنش `Serializable` + `sp_getapplock`، توقف fail-closed روی Company بدون `TenantId`/تعلق دوتایی/عبور از مرز Tenant. **هیچ Manifest تأییدشده‌ای اجرا نشده و جدول‌های Trade در پوشش آن نیستند** | `Server/Infrastructure/Tenancy/TenantManifestBackfillService.cs` (PR #869/#871) |
| §۲.۲ «داده‌های مرجع» | «Endpoint برای Incoterm، ارز و روش پرداخت: NotImplemented» | **اصلاح**: هر سه Endpoint موجودند (کشورها، واحدها، ارزها، Incoterms، روش‌های پرداخت) | `Server/Api/Trade/TradeReferenceEndpoints.cs` |
| §۲.۱ `TradeCompanyAccessContext` | «هیچ Endpoint عملیاتی آن را مصرف نمی‌کند» | **هنوز درست است**؛ افزوده می‌شود که این Context اکنون Tenant و Company واقعی را از Ownership می‌گیرد | `TradeAuthorizationAdapter.cs:78` |
| §۳ G4 | «OD-12 باز» | OD-12/D-091 برای **Core** عمدتاً پیاده شد؛ برای Trade تغییری نکرده و D-095 همچنان `Proposed` است. G4 همچنان **باز** | `TRADE_S3_START_GATES.md` §۲ |
| §۲.۴، §۲.۶ و §۵ | «تفکیک D-120: NotImplemented؛ S-1: Tenant در عمل همان Company» | **بدون تغییر**: `TradeEntity.TenantId` هنوز `Company.Id` است و سه جدول فیزیکی فقط یک ستون شناسه دارند | `TradeEntity.cs`، `20261113072823_InitialTradeMasterData` |

---

## ۲. ماتریس چهارلایهٔ اصلاح‌شده (فقط خانه‌های تغییرکرده)

| قابلیت | (۱) طراحی | (۲) Domain/App | (۳) Persistence/API | (۴) UI/تست |
|---|---|---|---|---|
| Entitlement `TRADE_IMPORT` | Accepted (D-059) | Implemented | **Implemented**: `CompanyModuleTradeEntitlement`؛ تست HTTP موجود است، اما اجرای اختصاصی آن روی SQL Server در شواهد این گذر ثبت نشده (بخش دادهٔ Trade فقط با `IntegrationDatabase.UsesSqlServer` اجرا می‌شود) | — |
| زیرساخت Tenant در Core | Accepted (D-087، D-121) | Implemented | **Implemented**: `Tenants`، `Companies.TenantId`، سه مهاجرت Core، فرمان Backfill؛ تست SQL Server موجود است، اما اجرای موفق اختصاصی آن در شواهد این گذر ثبت نشده | — |
| تفکیک Tenant/Company در Trade (D-120) | Accepted | Partially: `TradeCompanyAccessContext` آماده، `TradeEntity` تک‌شناسه | **NotImplemented** (یک مهاجرت اولیه، بدون `CompanyId`) | — |
| جداسازی دو Company در Party/Product | Accepted (D-119) | Tested (Store جعلی و InMemory) | Tested روی SQL Server (HTTP) در محدودهٔ **تک‌شناسه** | — |
| جداسازی دو **Tenant** | Accepted (D-087) | `TradeMultiCompanyTenantIsolationTests` (InMemory) + `TradeTenantCompanyIsolationSqlServerTests` (PR #883) | **حل زوج Tenant/Company و مرز مجوز روی SQL Server 2022 در CI تأیید شد**؛ جداسازی داده در جداول Trade هنوز NotVerified است، چون Schema فعلی Trade همچنان تک‌شناسه است | — |
| S3-1…S3-5 Persistence | بخشی Accepted | Domain خالص Implemented | **Blocked** (G0، G4، D-095)؛ G5 فقط مانع اجرای Migration/Backfill روی نصب هدف است، نه ساخت جدول جدید | **Blocked** |

---

## ۳. یافتهٔ جدید: دو Context موازی با معنای متفاوت Tenant

| مسیر | مقدار `Tenant` | مصرف‌کننده | ارزیابی |
|---|---|---|---|
| `TradeAccessContext` | `Company.Id` (legacy) | `PartyService`، `ProductService`، `TradePartyEndpoints`، `TradeProductEndpoints`، `PartyStore`، `ProductStore` | همهٔ مسیرهای عملیاتی امروز. جداسازی **Company-scoped** درست است؛ «جداسازی Tenant» نیست |
| `TradeCompanyAccessContext` | Tenant واقعی از `Ownership.Tenant` | فقط Interface/Adapter/تست | آمادهٔ گذار؛ بدون مصرف عملیاتی |

شاهد: `Server/Infrastructure/Trade/TradeAuthorizationAdapter.cs:47` و `:78`؛ جست‌وجوی کد هیچ Endpoint/Store عملیاتی که `TradeCompanyAccessContext` را مصرف کند پیدا نکرد.

نتیجه: عبارت «Trade اکنون دو شناسه دارد» **نادرست** است و نباید در گزارش‌ها تکرار شود. تفکیک D-120 در لایهٔ دسترسی آماده است ولی فعال نشده؛ این یک «انحراف پیاده‌سازی» ثبت‌شده است و در PR مهاجرت باید هم‌زمان با Schema اصلاح شود.

---

## ۴. وضعیت تست‌ها (بدون ادعای اجرا در این گذر)

| تست | پوشش | محدودیت |
|---|---|---|
| `TradeMultiCompanyTenantIsolationTests` | دو Company در یک Tenant؛ تفکیک Context و ایزوله‌بودن Party/Product/ImportCase | **InMemory**؛ شاهد SQL Server نیست |
| `TradeTenantCompanyIsolationSqlServerTests` (PR #883) | حل زوج مستقل Tenant/Company برای Companyهای هم‌Tenant و Tenant دوم؛ رد جعل Context/Cookie و fallback D-092 | **SQL Server 2022 در CI** با `FARANOU_REQUIRE_SQLSERVER=1`؛ لایهٔ حل مالکیت/مجوز را می‌سنجد، نه Migration یا جداول داده‌ای Trade |
| `TradePartyHttpTests`، `TradeProductHttpTests`، `TradePartyHttpSecurityTests`، `TradeProductHttpSecurityTests` | تست‌های داده‌محور فقط با `FARANOU_TEST_SQLSERVER` اجرا می‌شوند؛ اجرای SQL Server در این گذر ثبت نشده | فقط مدل تک‌شناسه |
| `TradeLicensedRuntimeHttpTests` | تست HTTP فعال‌سازی/لغو entitlement؛ شاخهٔ ایجاد و خواندن دادهٔ Trade فقط در صورت `IntegrationDatabase.UsesSqlServer` اجرا می‌شود | اجرای اختصاصی شاخهٔ SQL Server در این گذر ثبت نشده؛ تست موجود بودن به‌معنای اجرای موفق نیست |
| `TradeProformaReferenceHttpTests` | بررسی HTTP و محتوای مرجع روی InMemory؛ جدول Trade را نمی‌خواند | شاهد رفتار relational یا SQL Server نیست |
| `TradeMasterDataMigrationSqlServerTests` | Migration اولیه: سه جدول، دو Entity خارج از Migration | Migration جدید Tenant/Company را پوشش نمی‌دهد |
| `LegacyTenantIdEntityContractTests` | قفل معنای `TenantId = Company.Id` | با D-120 باید جایگزین شود، نه حذف |
| `DatabaseMigrationHostSqlServerTests`، `CoreTenantMigrationSqlServerTests` | Host و مهاجرت Core؛ تست‌های SQL Server در مخزن موجودند | اجرای SQL Server اختصاصی در این گذر ثبت نشده؛ Trade Tenant migration را پوشش نمی‌دهند |

**اجرا نشد:** در این محیط Docker و SQL Server موجود نیست و `FARANOU_TEST_SQLSERVER` تنظیم نشده است؛ هیچ کلاس تستی اجرا نشد و هیچ نتیجه‌ای ادعا نمی‌شود.

---

## ۵. گیت‌ها (بدون تغییر وضعیت)

| گیت | وضعیت ۲۰۲۶-۱۲-۰۳ | توضیح |
|---|---|---|
| G0 | **باز** | تأیید صریح طرح S3-0h؛ OD-6/6a، OD-13 و OD-17 Accepted شده‌اند |
| G4 | **باز** | OD-4، OD-5، OD-10؛ D-091 برای Trade؛ D-095 |
| G5 | **باز** | Runbook بازیابی، تمرین Restore و Manifest بایگانی‌شده برای نصب هدف وجود ندارد |
| G6 | **باز** | فقط Tenant دوم در استقرار Shared را متوقف می‌کند |

حداقل زیرمجموعهٔ لازم برای شروع S3-1/S3-2 و تصمیم‌های نیازمند مالک: `TRADE_S3_START_GATES.md`.
