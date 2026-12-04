# طرح مهاجرت Tenant/Company در Trade — پیشنهاد فنی، بدون مجوز اجرا

- **تاریخ:** 2026-12-03
- **مبنای مخزن:** `main@be4c0b4`
- **وضعیت سند:** `Proposed` — پیشنهاد فنی Agent. این سند هیچ تصمیمی را `Accepted` نمی‌کند، ADR نیست، و مجوز Migration، Backfill، تغییر Schema، تغییر کد یا اجرا روی هر دیتابیس (شامل دیتابیس مشتری) نیست.
- **دامنه:** فقط جدول‌های Trade و مسیر دسترسی Trade. جدول‌های Core تابع ADR خودشان (D-091) هستند و در این سند تغییر نمی‌کنند.
- **مراجع:** D-087، D-089، D-090، D-091، D-092، D-094، D-095، D-096، D-105، D-119، D-120، D-121؛ `TRADE_S3_READINESS.md`؛ `TRADE_STATUS_MATRIX_2026-12-03.md`؛ `TRADE_S3_START_GATES.md`؛ `handoffs/ISSUE-UNNUMBERED-trade-tenant-migration-s3-gates-2026-12-03.md`.

---

## ۱. حقایق تأییدشده از سورس (۲۰۲۶-۱۲-۰۳)

این بخش جای «فرض» نیست؛ هر ردیف با فایل/خط در `main@8fa9cec` بررسی شده است.

### ۱.۱ Core: زیرساخت Tenant دیگر «ناموجود» نیست

| مورد | شاهد | وضعیت |
|---|---|---|
| جدول و Entity `Tenants` | `Domain/Tenant.cs`، `Infrastructure/Persistence/Configurations/TenantConfiguration.cs`، مهاجرت `20261202010000_CreateTenants` | **Implemented** (PR #869) |
| `Companies.TenantId` واقعی و **Nullable** با FK به `Tenants` | `Domain/Company.cs:15`، `Infrastructure/Persistence/Configurations/CompanyConfiguration.cs:17` | **Implemented** |
| Rename ستون‌های legacy Core به `CompanyId` | مهاجرت `20261202020000_RenameCoreLegacyTenantColumns` (شامل `CompanyRoles`، `FiscalPeriods`، `SecurityAuditEvents`، `UserCompanyMemberships`، `CompanyMembershipRequests.DestinationCompanyId` و…) | **Implemented** |
| مالکیت Tenant روی ردیف‌های فرزند Core | مهاجرت `20261202030000_AddCoreTenantOwnership` | **Implemented** |
| فرمان اپراتوری Backfill با Manifest | `Server/Infrastructure/Tenancy/TenantManifestBackfillService.cs` (`TenantBackfillCommand`، `--backfill-tenants`، `--manifest`، `--apply`، `--approved-by`، `--expected-sha256`) | **Implemented**؛ مطابق D-092: پیش‌فرض dry-run، `--apply` بدون `--expected-sha256` رد می‌شود، تراکنش `Serializable` + `sp_getapplock`، توقف روی Company بدون `TenantId`/تعلق دوتایی/عبور از مرز Tenant |
| پوشش Backfill | همان فایل: `Companies`، `Users`، `UserCompanyMemberships`، `CompanyMembershipRequests`، `FiscalPeriods`، `CompanyRoles`، `CompanyModuleActivations`، `SecurityAuditEvents`، `CompanyOrganizationalUnits`، `CompanyPositions`، `CompanyEmployees`، `CompanyEmployeeAssignments`، `CompanyEmployeePhotos` | **جدول‌های Trade در پوشش نیستند** (در بخش ۳ به آن پرداخته می‌شود) |

نتیجهٔ مستند: بندهای ۱ تا ۳ D-121 («زیرساخت Tenant در Core»، «رابطهٔ معتبر Company→Tenant»، «نگاشت Company→Tenant برای داده‌های موجود») از نظر **کد و Schema** پیاده شده‌اند. جملهٔ «Entity یا جدول `Tenant` در Core وجود ندارد» در بخش «وضعیت واقعی Core (از سورس، 2026-11-23)» D-121 یک **عکس لحظه‌ای تاریخی** است و با کد امروز نمی‌خواند؛ وضعیت تصمیم D-121 تغییر نکرده و این سند آن را تغییر نمی‌دهد.

### ۱.۲ Trade: هنوز مدل تک‌شناسهٔ legacy

| مورد | شاهد | وضعیت |
|---|---|---|
| `TradeEntity.TenantId` که در واقع `Company.Id` است | `Modules/Trade/Trade.Domain/Common/TradeEntity.cs` (توضیح Property: «The existing Accounting Company.Id») | **Legacy، D-120 NotImplemented** |
| سه جدول فیزیکی و یک مهاجرت | `Modules/Trade/Trade.Infrastructure/Persistence/Migrations/20261113072823_InitialTradeMasterData` → `trade.Parties`، `trade.PartyRoleAssignments`، `trade.Products` | بدون تغییر از S2 |
| `PartyBankAccounts` و `ProductIdentifiers` | `PartyBankAccountConfiguration.cs`، `ProductIdentifierConfiguration.cs` با `ExcludeFromMigrations()` | جدول فیزیکی ندارند؛ طبق D-120 باید مستقیم با شکل نهایی ساخته شوند و Rename لازم ندارند |
| AK و نام قیدهای وابسته به نام قدیمی | `TradeEntityConfiguration.cs:13` → `HasAlternateKey(e => new { e.TenantId, e.Id })` (نام پیش‌فرض EF: `AK_Parties_TenantId_Id` و مشابه)؛ `UX_Parties_Tenant_Code_Active`، `UX_Products_Tenant_Code_Active`، `UX_PartyRoleAssignments_Tenant_Party_Role_Active`، `FK_PartyRoleAssignments_Parties_TenantId_PartyId` | نام‌ها هنوز معنای «Tenant = Company» را حمل می‌کنند؛ تکلیف آن‌ها تابع D-095 (باز) است |
| قفل معنای legacy در تست | `tests/Template.Tests/LegacyTenantIdEntityContractTests.cs` | وجود دارد؛ با D-120 باید در همان PR مهاجرت جایگزین شود، نه حذف بی‌جایگزین |

### ۱.۳ Runtime: دو Context موازی با معنای متفاوت

| مسیر | شاهد | Tenant یعنی چه؟ | مصرف‌کننده |
|---|---|---|---|
| `TradeAccessContext` | `Server/Infrastructure/Trade/TradeAuthorizationAdapter.cs:47` → `new TradeAccessContext(userId, current.Company.CompanyId, …)` | **`TenantId` = `Company.Id`** (legacy) | `PartyService`، `ProductService`، `TradePartyEndpoints`، `TradeProductEndpoints`، `PartyStore`، `ProductStore` — یعنی همهٔ مسیرهای عملیاتی امروز |
| `TradeCompanyAccessContext` | همان فایل، `ResolveCurrentCompanyContextAsync` → `ownership.Tenant.Value` و `ownership.Company.Value` | دو شناسهٔ مستقل (Core Tenant واقعی) | طبق جست‌وجوی کد، **هیچ Endpoint یا Store عملیاتی** آن را مصرف نمی‌کند؛ فقط Interface/Adapter/تست |
| Entitlement | `Server/Infrastructure/Trade/CompanyModuleTradeEntitlement.cs` (PR #874) | Company-scoped | `PartyService` و `ProductService` از طریق `ITradeModuleEntitlement` |

نتیجهٔ امنیتی: جداسازی امروز **Company-scoped** است و درست کار می‌کند، اما «جداسازی Tenant» نیست. ادعای «Trade اکنون دو شناسه دارد» نادرست است: دو Context وجود دارد، ولی مسیر عملیاتی همچنان تک‌شناسه است.

### ۱.۴ تست‌های موجود مرتبط

| تست | پوشش | محدودیت مهم |
|---|---|---|
| `TradeMasterDataMigrationSqlServerTests` | شکل مهاجرت اولیه Trade (`GenerateCreateScript`، سه جدول، Exclude بودن دو Entity) | Migration جدید را پوشش نمی‌دهد |
| `TradePartyHttpTests`، `TradeProductHttpTests`، `TradePartyHttpSecurityTests`، `TradeProductHttpSecurityTests` | HTTP و امنیت روی SQL Server واقعی | فقط در محدودهٔ Legacy (یک شناسه) |
| `TradeMultiCompanyTenantIsolationTests` | دو Company در یک Tenant، تفکیک Tenant/Company در Adapter و Store | **InMemory**؛ شاهد SQL Server نیست |
| `CoreTenantMigrationSqlServerTests`، `DatabaseMigrationHostSqlServerTests` | مهاجرت Core و Host | Trade Tenant migration را پوشش نمی‌دهند |
| `LegacyTenantIdEntityContractTests` | قفل معنای `TenantId = Company.Id` | با مهاجرت باید هم‌زمان بازنویسی شود |

---

## ۲. هدف مدل (D-120، بدون تغییر)

1. `TenantId` و `CompanyId` دو شناسهٔ مستقل‌اند و هیچ‌گاه دو نام برای یک مقدار نیستند.
2. ستون فیزیکی قدیمی `trade.*.TenantId` (که `Company.Id` نگه می‌دارد) واقعاً به `CompanyId` تغییر نام می‌دهد.
3. `TenantId` واقعی جداگانه افزوده و **فقط** از نگاشت معتبر Company→Tenant مقدار می‌گیرد (حدس، نام گروه، `CustomerBoundaryId` و Claimهای Provisioning ممنوع؛ D-087/D-089/D-092).
4. `HasColumnName("TenantId")` برای پنهان‌کردن معنای قدیمی ممنوع است.
5. رکورد بدون نگاشت معتبر ⇒ توقف، نه مقدار پیش‌فرض.
6. Trade هیچ FK مستقیم به جدول‌های Core نمی‌گیرد (D-090).
7. Party و Product Company-owned هستند و عضویت دو شرکت در یک Tenant دسترسی متقابل نمی‌سازد (D-119).

---

## ۳. تعارض‌ها و تصمیم‌های بازی که پیش از Schema باید بسته شوند

| # | موضوع | وضعیت مستند | چرا قبل از Schema لازم است |
|---|---|---|---|
| X-1 | **نام فیزیکی قیدها پس از Rename** | D-095 `Proposed` (گزینه‌های الف/ب/ج)؛ D-120 بند «نام قیدها تابع D-095 است» | Rename ستون، نام `UX_*_Tenant_*`/`AK_*_TenantId_*`/`FK_*_TenantId_*` را بی‌معنا می‌کند؛ افزودن قیدهای Tenant واقعی روی همان جدول‌ها می‌تواند به تعارض نام SQL Server (خطای 1913) برسد — همان تجربهٔ PR-D #675. EF Core عملیات «Rename Constraint» ندارد و Guard موجود فقط `RenameColumn`/`RenameIndex` را می‌پذیرد. **بدون انتخاب گزینه، متن Migration قابل نوشتن نیست.** |
| X-2 | **منبع نگاشت Company→Tenant برای Trade** | D-121 «باز می‌ماند»: سازوکار رساندن نگاشت معتبر به Trade بدون وابستگی Trade به Core | تنها منبع معتبر امروز `Companies.TenantId` است. سه گزینه در بخش ۴ (گزینه‌های A/B/C). خواندن جدول Core در **زمان مهاجرت/Backfill** با «وابستگی Runtime» یکی نیست، ولی این تفسیر D-090 نیاز به تأیید مالک دارد. |
| X-3 | **وضعیت میانی Nullable در برابر مهاجرت اتمیک** | D-121 بند ۵: پرهیز از وضعیت میانی نامعتبر؛ D-120: یک گذار با Up/Down واقعی | اگر `TenantId` موقتاً Nullable بماند، قید مرکب `(TenantId, CompanyId)` با NULL اعمال نمی‌شود؛ یعنی در پنجرهٔ گذار «اعمال مرز» وجود ندارد و باید در کد fail-closed شود. |
| X-4 | **رفتار با Company دارای `TenantId = NULL`** | D-092: رکورد بدون نگاشت ⇒ توقف؛ D-121: سیاست رکوردهای بدون نگاشت باز | Backfill موجود Core دقیقاً همین حالت را Fail می‌کند (`manifest_unmapped_company`). برای Trade باید صریح شود: توقف کامل مهاجرت، یا عبور با `TenantId = NULL` و منع دسترسی. |
| X-5 | **دامنهٔ یکتایی کد/شناسه** | D-119 بند ۴: دامنهٔ یکتایی هر فیلد **باز** (پیش‌فرض Company) | نام و ستون‌های Unique Index (کد Party، کد Product، IBAN، GTIN، IRC) به این تصمیم وابسته‌اند. |
| X-6 | **گیت‌های لازم برای شروع Schema/Persistence** | G0/G4/G5 باز؛ جزئیات در `TRADE_S3_START_GATES.md` | ساخت جدول جدید Trade (S3-1) به G0/G4/D-095 گره خورده است؛ G5 **فقط** مانع اجرای Migration/Backfill روی نصب هدف است، نه ساخت جدول جدید. اگر مالک حداقل زیرمجموعه را تعیین نکند، هر PR Persistence مسدود می‌ماند. |
| X-7 | **جایگزینی `LegacyTenantIdEntityContractTests`** | تست فعلی معنای legacy را قفل می‌کند | در PR مهاجرت باید با تست معنای جدید جایگزین شود؛ حذف بدون جایگزین ممنوع است. |

---

## ۴. طرح انتقال پیشنهادی (فقط پیشنهاد؛ هیچ مرحله‌ای اجرا نشده است)

### ۴.۱ گزینه‌های منبع نگاشت (X-2)

| گزینه | توضیح | مزیت | ریسک/هزینه |
|---|---|---|---|
| **A (پیشنهاد)** | Backfill در زمان مهاجرت، `Companies.TenantId` را از همان دیتابیس می‌خواند؛ هیچ FK و هیچ خواندن Runtime در Trade ساخته نمی‌شود | تنها منبع معتبر، بدون Manifest دستی اضافه، هم‌راستا با D-092 (نگاشت از رابطهٔ معتبر) | نیاز به تفسیر صریح D-090 برای «خواندن فقط‌زمان‌مهاجرت»؛ در استقرار چنددیتابیسی (D-117) باید تکلیف روشن شود |
| **B** | Manifest مخصوص Trade با همان قرارداد D-092 (Hash، ApprovedBy، dry-run، توقف) | کاملاً بی‌وابسته به Core در زمان اجرا | دو Manifest موازی برای یک نگاشت؛ ریسک ناهم‌خوانی بین Core و Trade؛ هزینهٔ عملیاتی بیشتر |
| **C** | جدول نگاشت در schema `trade` که اپراتور پر می‌کند | بدون خواندن Core | نگاشت سوم و منبع حقیقت چهارم؛ توصیه نمی‌شود |

### ۴.۲ گزینه‌های ترتیب (X-3)

| گزینه | شکل | مزیت | ریسک |
|---|---|---|---|
| **A (پیشنهاد)** | یک PR اتمیک (کد + یک Migration با Rename + افزودن `TenantId` + Backfill + `NOT NULL` + قیود) | وضعیت میانی نامعتبر ساخته نمی‌شود (D-121 بند ۵)، Snapshot و مدل هم‌زمان می‌مانند، `Down` تنها یک معکوس دارد | Migration بزرگ‌تر و ریسک اجرایی بالاتر؛ نیاز به توقف همهٔ نمونه‌ها (D-096) و Backup تأییدشده (G5) |
| B | دو فاز: Expand (Rename + `TenantId` Nullable) سپس Contract (`NOT NULL` + قیود) | هر Migration کوچک‌تر و قابل بازبینی‌تر (D-091 این را پیشنهاد می‌کند) | در پنجرهٔ گذار هیچ اعمال مرز در دیتابیس نیست و کد باید fail-closed باشد؛ دو Migration پشت‌سرهم |

هیچ‌کدام تأیید نشده است. D-120 «Up و Down واقعی» و D-121 «پرهیز از وضعیت میانی» را الزام می‌کنند؛ تفسیر عملی آن‌ها تصمیم مالک است.

### ۴.۳ مراحل پیشنهادی گزینهٔ A

**P0 — Preflight فقط‌خواندنی (بدون تغییر دادهٔ عملیاتی):**
اجرای پرس‌وجوهای زیر روی نسخهٔ آزمایشی/Backup، پیش از هر تغییری. **هیچ شناسهٔ واقعی مشتری، CompanyId یا نگاشت مالکیت ردیف‌ها نباید در فایل، گزارش، PR یا پیوست شواهد ذخیره شود.** برای اثبات دقیق نگاشت ردیف‌به‌ردیف، فقط از دادهٔ مصنوعی در تست‌ها استفاده شود؛ در نصب واقعی، مقایسه در حافظه/جدول موقت محافظت‌شده و داخل همان محیط انجام و فقط شمارش مغایرت‌ها (بدون شناسه‌ها و مقادیر مالکیت) گزارش شود.

```sql
-- ۱) Companyهای بدون Tenant (باید صفر باشد، وگرنه مهاجرت متوقف می‌شود)
SELECT COUNT(*) FROM dbo.Companies WHERE TenantId IS NULL;

-- ۲) ردیف‌های Trade که Company آن‌ها وجود ندارد (یتیم)
SELECT 'Parties' AS T, COUNT(*) FROM trade.Parties p
  LEFT JOIN dbo.Companies c ON c.Id = p.TenantId WHERE c.Id IS NULL
UNION ALL
SELECT 'Products', COUNT(*) FROM trade.Products p
  LEFT JOIN dbo.Companies c ON c.Id = p.TenantId WHERE c.Id IS NULL
UNION ALL
SELECT 'PartyRoleAssignments', COUNT(*) FROM trade.PartyRoleAssignments a
  LEFT JOIN dbo.Companies c ON c.Id = a.TenantId WHERE c.Id IS NULL;

-- ۳) شمارش ردیف‌ها برای اثبات «حفظ اطلاعات» پس از مهاجرت
SELECT 'Parties' AS T, COUNT(*) FROM trade.Parties
UNION ALL SELECT 'Products', COUNT(*) FROM trade.Products
UNION ALL SELECT 'PartyRoleAssignments', COUNT(*) FROM trade.PartyRoleAssignments;

-- ۴) اثر انگشت ستون‌های کلیدی برای مقایسه قبل/بعد (هر سه جدول فیزیکی)
SELECT 'Parties' AS T, CHECKSUM_AGG(BINARY_CHECKSUM(Id, TenantId, Code)) FROM trade.Parties
UNION ALL SELECT 'Products', CHECKSUM_AGG(BINARY_CHECKSUM(Id, TenantId, Code)) FROM trade.Products
UNION ALL SELECT 'PartyRoleAssignments', CHECKSUM_AGG(BINARY_CHECKSUM(Id, TenantId, PartyId)) FROM trade.PartyRoleAssignments;

-- ۵) مقایسهٔ دقیق Id → CompanyId در هر سه جدول در محیط کنترل‌شده انجام شود.
--    برای دادهٔ واقعی، نگاشت ردیف‌ها را Export/Save/Attach نکنید؛ فقط تعداد مغایرت‌ها گزارش شود.
--    آزمون جابه‌جایی مالکیت بین Companyها با دادهٔ مصنوعی و بدون دادهٔ مشتری انجام شود.
```

**P1 — کد (در همان PR، پیش از Migration):**
- `TradeEntity`: افزودن `CompanyId` و `TenantId` جدا؛ مقدار اولیه فقط از Context سمت سرور.
- Configurationها: `CompanyId`/`TenantId` صریح، AK مرکب، FK مرکب فرزند→والد، Unique Index با دامنهٔ مصوب (X-5)، بدون `HasColumnName`.
- Storeها/Serviceها/Endpoints: عبور از `TradeCompanyAccessContext` (دو شناسه) به‌جای `TradeAccessContext` تک‌شناسه؛ فیلتر همهٔ Queryها با `CompanyId` و اعتبارسنجی `TenantId`.
- `TradeAuthorizationAdapter.ResolveCurrentContextAsync`: یا حذف/جایگزینی، یا صریحاً به Context دوشناسه تبدیل شود (امروز `Company.Id` را در فیلد `TenantId` می‌گذارد).
- `LegacyTenantIdEntityContractTests`: جایگزینی با تست قرارداد جدید.

**P2 — Migration (`Up`):** برای هر سه جدول فیزیکی، به ترتیب امن:
1. Rename فیزیکی `TenantId` → `CompanyId`.
2. افزودن `TenantId` جدید (Nullable در همان Migration، پیش از Backfill).
3. Backfill در همان تراکنش: `UPDATE trade.X SET TenantId = c.TenantId FROM … JOIN dbo.Companies c ON c.Id = trade.X.CompanyId`؛ صفر ردیف باقی‌مانده اجباری است، وگرنه `THROW` و Rollback کامل.
4. `ALTER COLUMN TenantId uniqueidentifier NOT NULL`.
5. قیود نهایی: AK مرکب، FK مرکب، Unique Index با دامنهٔ مصوب، و نام‌گذاری طبق تصمیم D-095.
6. `PartyBankAccounts` و `ProductIdentifiers`: اگر در همان PR فیزیکی می‌شوند، مستقیماً با شکل نهایی ساخته شوند (بدون Rename).

**P3 — `Down`:** معکوس دقیق P2 (حذف قیود جدید، حذف `TenantId`، Rename `CompanyId` → `TenantId`). محدودیت صادقانه: پس از Cutover و ورود دادهٔ جدید، `Down` اطلاعات مالکیت Tenant را از دست می‌دهد؛ Roll-forward یا بازیابی Backup ترجیح دارد (D-091).

**P4 — شاهد اجرا:** خروجی P0 تکرار می‌شود، اما **با ستون‌های درستِ پس از مهاجرت**: مقدار مالکیت قدیمی اکنون در `CompanyId` است و `TenantId` معنای جدید دارد. تکرار عین P0 (که `TenantId` را به‌عنوان Company تفسیر می‌کرد) شمارش یتیم و Checksum را اشتباه محاسبه می‌کند.

```sql
-- ۱) هیچ رکورد بدون Tenant نمانده باشد (باید صفر باشد)
SELECT 'Parties' AS T, COUNT(*) FROM trade.Parties WHERE TenantId IS NULL
UNION ALL SELECT 'Products', COUNT(*) FROM trade.Products WHERE TenantId IS NULL
UNION ALL SELECT 'PartyRoleAssignments', COUNT(*) FROM trade.PartyRoleAssignments WHERE TenantId IS NULL;

-- ۲) یتیمی مالکیت قدیمی: CompanyId باید در dbo.Companies وجود داشته باشد (باید صفر باشد)
SELECT 'Parties' AS T, COUNT(*) FROM trade.Parties p
  LEFT JOIN dbo.Companies c ON c.Id = p.CompanyId WHERE c.Id IS NULL
UNION ALL SELECT 'Products', COUNT(*) FROM trade.Products p
  LEFT JOIN dbo.Companies c ON c.Id = p.CompanyId WHERE c.Id IS NULL
UNION ALL SELECT 'PartyRoleAssignments', COUNT(*) FROM trade.PartyRoleAssignments a
  LEFT JOIN dbo.Companies c ON c.Id = a.CompanyId WHERE c.Id IS NULL;

-- ۳) ناسازگاری Tenant: TenantId هر رکورد باید برابر TenantId همان Company باشد (باید صفر باشد)
SELECT 'Parties' AS T, COUNT(*) FROM trade.Parties p
  JOIN dbo.Companies c ON c.Id = p.CompanyId WHERE c.TenantId IS NULL OR p.TenantId <> c.TenantId
UNION ALL SELECT 'Products', COUNT(*) FROM trade.Products p
  JOIN dbo.Companies c ON c.Id = p.CompanyId WHERE c.TenantId IS NULL OR p.TenantId <> c.TenantId
UNION ALL SELECT 'PartyRoleAssignments', COUNT(*) FROM trade.PartyRoleAssignments a
  JOIN dbo.Companies c ON c.Id = a.CompanyId WHERE c.TenantId IS NULL OR a.TenantId <> c.TenantId;

-- ۴) شمارش و اثر انگشت: همان ستون‌های مالکیت قدیمی، اکنون با نام CompanyId
SELECT 'Parties' AS T, COUNT(*) FROM trade.Parties
UNION ALL SELECT 'Products', COUNT(*) FROM trade.Products
UNION ALL SELECT 'PartyRoleAssignments', COUNT(*) FROM trade.PartyRoleAssignments;

SELECT 'Parties' AS T, CHECKSUM_AGG(BINARY_CHECKSUM(Id, CompanyId, Code)) FROM trade.Parties
UNION ALL SELECT 'Products', CHECKSUM_AGG(BINARY_CHECKSUM(Id, CompanyId, Code)) FROM trade.Products
UNION ALL SELECT 'PartyRoleAssignments', CHECKSUM_AGG(BINARY_CHECKSUM(Id, CompanyId, PartyId)) FROM trade.PartyRoleAssignments;

-- ۵) نگاشت ردیف‌به‌ردیف: SELECT Id, CompanyId FROM هر جدول ORDER BY Id
```

شمارش ردیف‌ها و `CHECKSUM_AGG` روی `CompanyId` باید با P0 یکسان باشد؛ مقایسهٔ دقیق `Id → CompanyId` نیز برای هر سه جدول باید صفر مغایرت بدهد. در سه بررسی اول، علاوه بر یتیمی Company، `Companies.TenantId IS NULL` نیز مغایرت محسوب می‌شود.

**مقایسهٔ ردیف‌به‌ردیف اجباری است، نه اختیاری:** برای هر سه جدول (`Parties`، `Products`، `PartyRoleAssignments`) زوج `Id → CompanyId` پس از مهاجرت باید دقیقاً با مقدار قدیمی `Id → TenantId` پیش از مهاجرت برابر باشد؛ این کار جابه‌جایی مالکیت میان Companyهای یک Tenant را نیز آشکار می‌کند. در نصب واقعی، Snapshot فقط در حافظه یا جدول موقت محدوددسترسی در همان محیط نگه‌داری و پس از مقایسه حذف شود؛ **هیچ شناسه یا نگاشت واقعی در فایل/گزارش/پیوست ثبت نشود**. فقط شمارش مغایرت‌ها (باید صفر باشد) و نتیجهٔ قبولی/ردی گزارش شود. این الزام برای دادهٔ مصنوعی نیز در تست SQL Server پوشش داده شود.

### ۴.۴ نکتهٔ فنی الزامی

با `TenantId` Nullable، قید مرکب `(TenantId, CompanyId)` و FK مرکب **اعمال نمی‌شوند** (SQL Server ردیف با NULL را از بررسی FK معاف می‌کند). تا آن لحظه، جلوگیری از دسترسی به ردیف ناقص باید در کد (fail-closed) باشد.

**آنچه قید مرکب اثبات نمی‌کند (اصلاح مهم):** FK مرکب فرزند→والد فقط رابطهٔ ردیف فرزند با ردیف والد را تضمین می‌کند. **حتی پس از `NOT NULL`** هیچ قید دیتابیسی در این طرح ثابت نمی‌کند که زوج `(TenantId, CompanyId)` یک **ردیف ریشه** با نگاشت معتبر `Companies.TenantId` می‌خواند؛ زیرا طبق X-2 و D-090 این طرح هیچ FK مستقیمی از Trade به `Companies` نمی‌سازد. پس «اعمال مرز Tenant» یک قید Schema نیست و سه لایه دارد:

1. **زمان نوشتن (کنترل اصلی):** مقدار `TenantId`/`CompanyId` فقط از Context سمت سرور (`TradeCompanyAccessContext` و منبع نگاشت مصوب در X-2) پر می‌شود، نه از ورودی کلاینت؛ و Store/Service هر دو شناسه را صریح در Query اعمال می‌کند.
2. **زمان مهاجرت:** Backfill از `Companies.TenantId` با `THROW` روی هر ردیف بدون نگاشت (بخش ۴.۳).
3. **بعد از مهاجرت:** کوئری‌های P4 **شاهد وارسی** هستند، نه ابزار اعمال؛ تکرار دوره‌ای آن‌ها یک کنترل نظارتی است، نه محدودیت دیتابیس.

اگر مالک اعمال اجباری در سطح دیتابیس بخواهد (قید `CHECK` با نگاشت تکراری، Trigger یا FK کنترل‌شده به Core)، این یک تصمیم جدید و نیازمند تأیید است و باید در X-2 ثبت شود؛ این سند چنین چیزی را فرض نکرده است. همین نبود قید دیتابیسی، دلیل ترجیح گزینهٔ A در بخش ۴.۲ است (پنجرهٔ گذار کوتاه‌تر و کنترل سمت سرور).

---

## ۵. طرح تست SQL Server برای مهاجرت آینده

### ۵.۱ قواعد اجرا

- فقط با `FARANOU_TEST_SQLSERVER` (املای `Faranou`) و روی نمونهٔ دوریختنی؛ نام دیتابیس باید با `FaranouTests` شروع شود (تست‌ها خودشان می‌سازند و حذف می‌کنند). `FARANOU_REQUIRE_SQLSERVER=1` نبود SQL Server را به شکست تبدیل می‌کند.
- InMemory جایگزین اثبات Migration نیست (بدون Constraint، بدون ترجمهٔ SQL، بدون FK).
- محل پیشنهادی: `tests/Template.Tests/Integration/`، هم‌الگوی `TradeMasterDataMigrationSqlServerTests` (مهاجرت واقعی روی دیتابیس خالی) و `CoreTenantMigrationSqlServerTests` (اثبات Schema/Data).
- برای ساخت «وضعیت legacy» نباید مدل را دستکاری کرد؛ مسیر درست: اجرای `InitialTradeMasterData`، درج ردیف‌های legacy با SQL خام، سپس اجرای مهاجرت جدید.

### ۵.۲ ماتریس سناریوها

| # | سناریو | نوع آزمون | معیار قبولی |
|---|---|---|---|
| ۱ | یک Tenant با یک Company | Migration + Data | هر ردیف Trade `TenantId` برابر Tenant آن Company و `CompanyId` برابر Company دارد |
| ۲ | یک Tenant با چند Company | Migration + Store | دو Company هم‌Tenant دادهٔ یکدیگر را نمی‌بینند؛ `TenantId` هر دو یکی، `CompanyId` متفاوت |
| ۳ | چند Tenant مستقل | Migration + HTTP | هیچ کوئری/Endpoint دادهٔ Tenant دیگر را برنمی‌گرداند |
| ۴ | دادهٔ legacy با `TenantId = Company.Id` | Migration (seed با SQL خام) | پس از مهاجرت `CompanyId` همان مقدار قبلی و `TenantId` مقدار Core است |
| ۵ | Backfill صحیح از Company | Migration | صفر ردیف با `TenantId IS NULL`؛ شمارش‌ها برابر P0 |
| ۶ | رکورد با `CompanyId` نامعتبر | Migration | Migration با خطا متوقف می‌شود؛ هیچ ردیفی تغییر نمی‌کند (Rollback کامل) |
| ۷ | رکورد یتیم (Company حذف‌شده) | Migration | توقف؛ پیام شامل شناسهٔ ردیف و بدون دادهٔ حساس |
| ۸ | توقف هنگام کشف دادهٔ ناسازگار | Migration | `Up` غیرموفق؛ Schema و داده دست‌نخورده؛ اجرای مجدد پس از اصلاح داده موفق |
| ۹ | منع دسترسی به ردیف با `TenantId` ناقص | Store + HTTP | 404/403 طبق قرارداد؛ نه 500؛ داده در پاسخ ظاهر نمی‌شود |
| ۱۰ | عدم نشت میان Tenantها | HTTP دو-Tenant | Cross-tenant منفی؛ فهرست/جست‌وجو/به‌روزرسانی همگی محدود |
| ۱۱ | عدم دسترسی Company به دادهٔ Company دیگر در یک Tenant | HTTP | شناسهٔ جعلی Company دیگر ⇒ 404 خالی |
| ۱۲ | حفظ اطلاعات پس از مهاجرت | Migration | شمارش ردیف‌ها و `CHECKSUM_AGG` قبل/بعد یکسان، به‌شرط آنکه در P4 روی `CompanyId` محاسبه شود؛ هم‌زمان `TenantId` با `Companies.TenantId` مقایسه و صفر ناسازگاری گزارش شود |
| ۱۳ | اجرای مجدد ابزار Backfill مجاز | Command/Service | no-op؛ `TenantsCreated=0`، `rowsBackfilled=0`، بدون خطا و بدون تغییر داده |

### ۵.۳ چیزهایی که این طرح اثبات نمی‌کند

- رفتار روی دادهٔ واقعی مشتری (هیچ شاهدی از نصب هدف وجود ندارد؛ G5).
- مدت توقف و هم‌زمانی چند نمونه (نیازمند محیط و Runbook؛ D-096).
- درستی دسترسی در حالت لایسنس `Restricted` (وابسته به OD-4؛ `TRADE_S3_START_GATES.md`).

---

## ۶. وضعیت محیط اجرا (واقعیت، نه ادعا)

| مورد | نتیجهٔ بررسی در این محیط |
|---|---|
| Docker / Podman | **در محیط اجرای محلی این گذر نصب نیست** (`command -v docker` و `podman` خالی؛ `/var/run/docker.sock` وجود ندارد) |
| SQL Server محلی | در دسترس نیست |
| `FARANOU_TEST_SQLSERVER` | در محیط محلی تنظیم نشده؛ تست‌های SQL Server محلی Skip می‌شوند |
| شاهد CI مرتبط | PR #883 دو آزمون `TradeTenantCompanyIsolationSqlServerTests` را روی SQL Server 2022 با `FARANOU_REQUIRE_SQLSERVER=1` اجرا کرده است؛ این فقط لایهٔ حل مالکیت/مجوز را پوشش می‌دهد، نه Migration یا جداول Trade |
| نتیجه | **هیچ تست Migration واقعی Trade در این گذر اجرا نشد.** آزمون M-4 در CI روی SQL Server انجام شده، اما اثبات Migration آینده Trade همچنان باقی است. |

### ۶.۱ دستورالعمل آماده‌سازی محیط (اجرای آینده، جدا از این PR)

1. یک میزبان با Docker (یا CI که Service Container دارد) فراهم شود؛ هیچ اتصالی به دیتابیس مشتری/Production مجاز نیست.
2. `out="$(scripts/dev/test-sqlserver.sh up)" && eval "$out"` — اسکریپت فقط روی `127.0.0.1` و پورت `14333` گوش می‌دهد، رمز `sa` تصادفی می‌سازد و در فایل mode-600 بیرون از مخزن نگه می‌دارد؛ خروجی آن را بدون `eval` چاپ نکنید (رمز در متن ابزار ثبت می‌شود).
3. `FARANOU_REQUIRE_SQLSERVER=1` برای اینکه نبود SQL Server به‌جای Skip، شکست باشد.
4. `dotnet test tests/Template.Tests --filter-class "*TradeMasterDataMigrationSqlServerTests*"` سپس کلاس‌های جدید مهاجرت.
5. `scripts/dev/test-sqlserver.sh down` در پایان؛ دیتابیس‌های `FaranouTests_*` دوریختنی‌اند و نام آن‌ها نباید با هیچ دیتابیس عملیاتی هم‌پوشانی داشته باشد.
6. رمز و Connection String در Repository، Log، پیام PR یا transcript ابزار نوشته نمی‌شود.

---

## ۷. آنچه این سند مجاز نمی‌کند

- هیچ Entity، ستون، جدول، Index، Constraint، Migration یا Backfill.
- هیچ تغییر در `Modules/Trade/**`، `Server/Api/Trade/**`، `ClientApp/**` یا جدول‌های Core.
- هیچ اجرای فرمان `--backfill-tenants` یا `--migrate --include-trade` روی هیچ دیتابیسی.
- هیچ ارتقای وضعیت `Proposed` به `Accepted`.
- هیچ ادعای «Migration اثبات‌شده» بدون اجرای واقعی روی SQL Server آزمایشی.

---

## ۸. پرسش‌های مالک (بدون پاسخ، هیچ مرحله‌ای شروع نمی‌شود)

| # | پرسش | گزینه‌ها | پیشنهاد (غیرقطعی) |
|---|---|---|---|
| Q-1 | منبع نگاشت Company→Tenant برای Trade | A: خواندن `Companies.TenantId` فقط در زمان مهاجرت/Backfill؛ B: Manifest مستقل Trade؛ C: جدول نگاشت در schema `trade` | A + ثبت تفسیر D-090 در ADR |
| Q-2 | ترتیب Migration | A: اتمیک؛ B: Expand/Contract دو فازی | A (هم‌راستا با D-121 بند ۵) |
| Q-3 | Company با `TenantId = NULL` هنگام مهاجرت | توقف کامل / عبور با NULL و منع دسترسی | توقف کامل (هم‌راستا با D-092) |
| Q-4 | نام قیدها (D-095) | الف: حفظ نام قدیمی؛ ب: Rename در Migration مستقل با `sp_rename`؛ ج: حفظ دائمی نام فیزیکی + نام منطقی `CompanyId` | نیازمند انتخاب صریح؛ بدون آن Migration نوشته نمی‌شود |
| Q-5 | دامنهٔ یکتایی کد Party/Product و IBAN/GTIN/IRC | Company / Tenant | Company (پیش‌فرض D-119) |
| Q-6 | جایگزینی `LegacyTenantIdEntityContractTests` | حذف + تست جدید در همان PR / نگه‌داشتن تا پایان گذار | حذف + تست قرارداد دوشناسه در همان PR |
| Q-7 | گیت‌های لازم برای شروع Persistence | حداقل زیرمجموعهٔ پیشنهادی در `TRADE_S3_START_GATES.md` | همان حداقل، با تأیید صریح |
