# ممیزی فاز ۰ تا ۵ — معماری Tenant/Company، امنیت جداسازی، مرز Vendor/Customer و آمادگی Trade

- **تاریخ:** 2026-12-02
- **شاخه کاری:** `arena/2079a6f6-accounting` (منشعب از `origin/main` در کامیت `fbdf9a2ee16833eb43746c01e53a24bf6e3222e2`)
- **چارچوب مرجع حقیقت (D-030):** کد فعلی مخزن ← اسناد `Accepted` در `docs/DECISIONS.md` (از جمله D-087 تا D-090، D-092، D-094، D-103 تا D-121، D-123 تا D-125) و طراحی مصوب PR #856 (`docs/PORT_OPERATIONS_LOGISTICS_DESIGN.md` §16.2) ← اسناد طراحی/Handoff دارای وضعیت `Proposed`.
- **حفاظت از جریان‌های فعال Vendor:** شاخه‌ها و فایل‌های PRهای باز Vendor (`#853`, `#865`, `#866`, `#867`, `#868`) کاملاً دست‌نخورده حفظ شده‌اند؛ این سند در فایل مستقل جدید ثبت شده تا هیچ تعارض Merge با اسناد مشترک در حال ویرایش در PRهای Vendor ایجاد نشود.

---

## ۱. دسته‌بندی ۷گانه وضعیت واقعی مخزن (Phase 0 Inventory)

### ۱.۱ ادغام‌شده در `main` (`Merged`)
| حوزه | پیاده‌سازی موجود در `main` | شواهد فایل / PR |
|---|---|---|
| هسته دسترسی و زمینه کاری | `Company`, `FiscalPeriod`, `User`, `UserCompanyMembership`, `CompanyRole`, `CompanyRolePermission`, `CompanyMembershipRequest`, `SecurityAuditEvent`, `WorkContextService`, `CompanyAccessService`, `DelegationCeilingService`, `OwnershipScope` | `Domain/*`, `Server/Infrastructure/Tenancy/*` |
| منابع انسانی (S2) | `CompanyOrganizationalUnit`, `CompanyPosition`, `CompanyEmployee`, `CompanyEmployeeAssignment`, `CompanyEmployeePhoto`, `HrRules` با کلیدهای مرکب هم‌شرکت | `Domain/Hr/*`, `Server/Api/Hr*.cs` |
| گروه‌های شرکتی و تلفیق | `CorporateGroup`, `CorporateGroupMember`, `OwnershipRelationship`, `ConsolidationProfile`, `ConsolidationRun`, `ConsolidationRunCompany` با `CompanyId` واقعی | `Domain/CorporateGroups/*`, `Server/Infrastructure/CorporateGroups/*` |
| 라이سنس، هویت نصب و Provisioning v1–v5 | `InstallationIdentity`, `InstalledLicense`, `CustomerOfflineRevocationState`, `ProvisioningRequestClaim`, `CompanySetupRecord`, `LicenseRuntimeGate` (D-059, D-060, D-098) | `Licensing.Contracts/*`, `Server/Infrastructure/Licensing/*`, `Server/Infrastructure/Provisioning/*` |
| توپولوژی دیتابیس | `IDatabaseTargetRegistry`, `ConfigurationDatabaseTargetRegistry`, `DatabaseScope(TenantId, CompanyId, FiscalPeriodId)` (D-111..D-115) | `Server/Infrastructure/DatabaseTopology/*` |
| Migration Host و سیاست Opt-in برای Trade | `DatabaseMigrationHost` با پشتیبانی از `--migrate` (فقط Core) و `--migrate --include-trade` (گزینه H2 طبق D-094) + قفل `sp_getapplock` و کدهای خروج تفکیک‌شده `0..4` | `Server/Infrastructure/Hosting/DatabaseMigrationHost.cs` (#665, #857) |
| Guardهای پایتونی مدل و Rename | استخراج AST با `tree-sitter-c-sharp`، پشتیبانی از Pin نام قیدها (`HasName`, `HasConstraintName`, `HasDatabaseName`) و اعتبارسنجی مهاجرت‌های Rename-only (`ALLOWED_RENAMES`) + ۱۰۴ تست واحد/Mutation | `scripts/ef_model.py`, `scripts/migration_model.py`, `scripts/generate_migrations.py`, `scripts/verify_migration_model.py`, `scripts/tests/*` |
| شواهد SQL Server برای Rename با Pin | اثبات حفظ هویت قیدهای AK/FK هنگام `sp_rename` ستون و خطای 1913 در صورت عدم تفکیک نام ایندکس‌ها | `tests/Template.Tests/RenameMigrationSqlServerTests.cs`, `TenantMigrationSqlServerValidationTests.cs` (#675) |
| زیرساخت و داده‌های پایه Trade | `TradeDbContext` با Schema `trade` و جدول تاریخچه مستقل `__TradeMigrationsHistory`، مهاجرت `20261113072823_InitialTradeMasterData` برای `Parties`, `Products`, `PartyRoleAssignments` | `Modules/Trade/Trade.Infrastructure/*` |
| دامنه خالص بازرگانی (S3-1A/1B/1C/2A/2B) | `TradeBusinessProfile`, `ImportCase`, `Proforma`, `ProformaRevision`, `ProformaValidity` (`Asia/Tehran`), `OrderRegistration`, `ImportCaseCurrentOrderRegistrationCap`, `PaymentPlanCalculator`, `TradeSecondApproval`, `TradeUnitConversion`, `TradeCompanyAccessContext` | `Modules/Trade/Trade.Domain/*`, `Modules/Trade/Trade.Application/*` (#849 و PRهای قبلی) |
| تصمیم‌های معماری اخیر | پذیرش D-092 (مرجعیت Manifest برای Backfill) و D-094 (سیاست H2 برای Migration ماژول Trade) در #857؛ طراحی عملیات بندری و ضرایب تعدیل دستی سهسطحی تعرفه (§16.2) در #856 | `docs/DECISIONS.md`, `docs/PORT_OPERATIONS_LOGISTICS_DESIGN.md` (#856, #857) |

### ۱.۲ PRهای باز (`Open PRs`)
| PR | عنوان / مالک جریان | فایل‌های درگیر | وضعیت حفاظت |
|---|---|---|---|
| `#853` | Vendor Customer 360 workspace | `Vendor/UI/**`, `tests/Vendor.Host.Tests/**`, `docs/INDEX.md`, `docs/PROJECT_STATUS.md`, `docs/UI_COMPONENTS.md` | **محافظت‌شده — بدون تغییر** |
| `#865` | Vendor license renewal amendments (#393) | `Vendor/**`, `tests/Vendor.Host.Tests/**`, `docs/{DECISIONS,PROJECT_STATUS,SECURITY,WORK_LOG}.md` | **محافظت‌شده — بدون تغییر** |
| `#866` | Vendor support contract tracking | `Vendor/**`, `tests/Vendor.Host.Tests/**` | **محافظت‌شده — بدون تغییر** |
| `#867` | Vendor CRM interaction logs | `Vendor/**`, `tests/Vendor.Host.Tests/**` | **محافظت‌شده — بدون تغییر** |
| `#868` | Vendor CI workflow step (`vendor-tests.sh`) | `.github/workflows/dotnet.yml`, `scripts/dev/vendor-tests.sh`, `docs/TESTING.md` | **محافظت‌شده — بدون تغییر** |
| `#846`, `#847` | Dependabot (`System.IdentityModel.Tokens.Jwt`, `brace-expansion`) | بسته‌های وابستگی | خارج از دامنه |

### ۱.۳ تغییرات محلی Commit‌نشده (`Local Uncommitted Work`)
- در ابتدای مأموریت، درخت کاری روی `fbdf9a2ee16833eb43746c01e53a24bf6e3222e2` کاملاً تمیز بود (`git status --short` خالی، بدون `stash`).

### ۱.۴ مستند و تأییدشده اما پیاده‌نشده در کد (`Documented & Approved, Not Yet Implemented` — هدف پیاده‌سازی این شاخه)
1. **موجودیت و جدول واقعی `Tenant` در Core (`D-087`, `D-089`, `D-121` گام ۱):** ایجاد `Domain.Tenant`، جدول `Tenants`، نگاشت ۱:۱ اختیاری `CustomerReference` و `CanonicalHost` تأییدشده سمت سرور (`D-103`)، و API ثبت/مشاهده Tenant برای مدیر نصب همراه با ممیزی `D-088`.
2. **تغییر نام فیزیکی ستون‌های legacy `TenantId` در Core به `CompanyId` (`D-120`, `D-091` جهت نام‌گذاری، الزام فاز ۱ بند ۲):** تغییر نام واقعی ستون‌های فیزیکی در هر ۱۰ جدول Core (`FiscalPeriods`, `CompanyRoles`, `UserCompanyMemberships`, `CompanyMembershipRequests.DestinationTenantId -> DestinationCompanyId`, `SecurityAuditEvents`, و ۵ جدول HR) و ایندکس‌های آن‌ها بدون استفاده از `HasColumnName("TenantId")` و با Pin کردن نام قیدهای AK/FK موجود برای حفظ یکپارچگی SQL Server.
3. **افزودن ستون مستقل `TenantId` واقعی در Core (`D-087`, `D-118`, `D-121` گام ۲):** افزودن `TenantId` مستقل (`Guid?` پیش از اجرای Backfill روی دیتابیس مشتری تا هیچ داده حدسی ساخته نشود) روی `Companies`, `Users` و ۱۰ جدول عملیاتی/ممیزی Core با کلید خارجی `DeleteBehavior.Restrict` به `Tenants`.
4. **هویت کاربر در سطح Tenant (`D-118`):** یکتایی نام کاربری در سطح `(TenantId, Username)` همراه با حفظ سازگاری رکوردهای قبل از Backfill (`TenantId IS NULL`)، حفظ یکتایی سراسری فعلی Email/CellPhone طبق بند ۱۰ `D-118`، کلید قفل حساب (`Lockout`) مقید به Tenant و Username، و Resolve کردن Tenant از زمینه معتبر سمت سرور (`D-103`/`D-118`).
5. **ابزار اپراتوری Backfill مبتنی بر Manifest تأییدشده (`D-092`, `D-121` گام ۳):** سرویس و فرمان `--backfill-tenants --manifest <path> [--apply]` با پیش‌فرض `--dry-run`، بررسی SHA-256، ثبت تأییدکننده، قفل `sp_getapplock` و تراکنش `Serializable`، توقف Fail-Closed روی هر رکورد بدون نگاشت یا کاربر چند-Tenantی، و ثبت `SecurityAuditEvent`.
6. **اتصال Provisioning مشتری به Tenant (`D-089`):** بازیابی Tenant فعال بر اساس `CustomerReference` امضاشده بسته Provisioning (Fail-Closed در صورت فعال بودن مدیریت Tenant و نبود رکورد منطبق، بدون ساخت خودکار Tenant) و استقلال کامل از `CustomerBoundaryId`.
7. **اصلاح نقاط آسیب‌پذیر جداسازی در لایه API و احراز هویت (فاز ۲):** بستن امکان پیوست کاربر فرامرزی/فرا-Tenant و افشای مشخصات کاربر در `CompanyUserProvisioningEndpoints`، اعمال هم‌زمان مرز `TenantId` و `CustomerBoundaryId` در `CompanyMembershipRequestEndpoints` و `CorporateGroupService`، کنترل تعلق `DefaultCompanyId` به همان Tenant، و مسدودسازی Fail-Closed صفحات قدیمی `/Google/Login` و `/Google/Response`.
8. **دامنه خالص عملیات بندری و ضریب تعدیل دستی سهسطحی تعرفه (`#856` §16.2، فاز ۵):** پیاده‌سازی مدل خالص `PortTariffSchedule`, `PortTariffAdjustmentCoefficient` و `PortTariffCalculator` در `Trade.Domain` با اولویت سهسطحی بدون ضرب ضمنی، محاسبات `decimal`، کنترل عدم هم‌پوشانی، گردش کار Maker/Checker (`TradeSecondApproval`)، تفکیک ریال/تومان و عدم فعال‌سازی خودکار بند مقرراتی تأییدنشده ۲۰۰٪ (§16.1).

### ۱.۵ کاملاً ناموجود در کد قبلی (`Missing Completely` پیش از این شاخه)
- موجودیت `Domain.Tenant` و جدول `Tenants` در Core.
- سرویس Resolve سمت سرور برای Tenant (`TrustedTenantResolver`) و فرمان/سرویس اجرایی Backfill مبتنی بر Manifest (`D-092`).
- پیاده‌سازی کد دامنه برای ضرایب تعدیل دستی تعرفه بندری (`PORT_OPERATIONS_LOGISTICS_DESIGN.md` §16.2).

### ۱.۶ مسدود به تصمیم باز مالک محصول (`Blocked by Unresolved Owner Decisions`)
| شناسه | موضوع تصمیم باز | اثر و نحوه رعایت در این شاخه |
|---|---|---|
| `D-121` گام ۴ + `O-1` + `O-2` + `O-3` | زمان‌بندی مهاجرت فیزیکی Schema ماژول Trade (`T1`)، دامنه یکتایی به تفکیک فیلدهای `IBAN`/`GTIN`/`IRC` در جداول آتی `PartyBankAccounts` و `ProductIdentifiers`، و سیاست رکوردهای بی‌پاسخ Trade در Backfill | طبق حکم صریح `D-121` (`Accepted`)، Trade پیش از تکمیل و استقرار گام‌های ۱ تا ۳ Core تغییر Schema نمی‌گیرد و طبق `O-3` تغییر `TradeAccessContext` هم‌زمان با `T1` خواهد بود. جداسازی Company-level در Trade همین امروز برقرار و با تست‌های صریح بین دو شرکت هم-Tenant اثبات شده است. |
| `D-095` | سرنوشت نهایی نام فیزیکی قیدهای AK/FK قدیمی پس از Pin (حفظ دائمی نام Pinشده در مقابل تغییر نام دستی با `sp_rename` در PR مستقل پس از پایان مهاجرت) | ستون‌ها و ایندکس‌ها واقعاً به `CompanyId` تغییر نام می‌یابند؛ نام قیدهای AK/FK موجود Pin شده‌اند تا یکپارچگی SQL Server حفظ شود و در صورت انتخاب گزینه (ب) توسط مالک در آینده، تغییر نام قید بدون دست‌زدن به داده‌ها ممکن است. |
| `D-093` و `D-096` | بهره‌برداری عملیاتی Shared چند-Tenant زیر بار هم‌زمان و انتخاب نهایی Runbook چندنمونه‌ای | کد و مدل داده برای جداسازی دو Tenant آماده و تست شده است؛ فعال‌سازی بهره‌برداری مشترک تابع گیت عملیاتی G6 و تصمیم مالک است. |
| `D-118` بند ۱۰ و پرسش باز | دامنه یکتایی `EmailAddress`/`CellPhoneNumber` (فعلاً سراسری) و سیاست تفکیک دستی کاربران قدیمی دارای عضویت در دو Tenant متفاوت | ایندکس‌های Email/Mobile بدون تغییر بی‌صدا حفظ شده‌اند و ابزار Backfill در صورت برخورد با کاربر دارای عضویت در دو Tenant متفاوت، به شکل Fail-Closed متوقف می‌شود و گزارش دقیق می‌دهد. |
| `D-083`، `D-106`، `N-5b`، و بندهای باز Trade (`A-1..A-3`, `P-5`, §16.1 افزایش ۲۰۰٪) | حذف/غیرفعال‌سازی داده پایه Trade، نگاشت ورود اکسل تاریخی، منبع انتخاب شرکت بدون دوره مالی، و ابهام مقرراتی ۲۰۰٪ سازمان بنادر | بدون حدس در کد؛ بند ۲۰۰٪ در موتور محاسبه به شکل صریح در وضعیت `IncompleteUnconfirmedRegulatoryIncrease` مسدود می‌ماند تا مرجع رسمی ثبت شود. |

### ۱.۷ وابسته به جریان‌های فعال Vendor (`Dependent on Active Vendor Work`)
- صدور مستقیم شناسه‌های پایدار `TenantId` و `CompanyId` درون نسخه آتی قرارداد امضاشده Provisioning (`SchemaVersion >= 6` در `Licensing.Contracts` و `Vendor.Licensing`) وابسته به اتمام جریان‌های فعال تیم Vendor روی PRهای `#853`, `#865`, `#866`, `#867`, `#868` است. در سمت Customer، هم ثبت صریح `Tenant` با شناسه پایدار و هم اتصال `CustomerReference -> Tenant` طبق `D-089` پیاده‌سازی شده است.

---

## ۲. ماتریس مالکیت تأییدشده موجودیت‌ها و سرویس‌ها (Phase 1 Entity Ownership Matrix)

| موجودیت / مؤلفه | جدول فیزیکی | کلید مالکیت پیش از اصلاح | کلید مالکیت پس از اصلاح در این شاخه | دامنه مالکیت واقعی | توضیحات و تضمین‌های یکپارچگی |
|---|---|---|---|---|---|
| `Tenant` | `dbo.Tenants` | *(وجود نداشت)* | `Id` (PK) | **ریشه Tenant** (`D-087`, `D-089`) | دارای `CustomerReference` یکتای فیلترشده، `CanonicalHost` یکتای فیلترشده، `IsActive` و `RowVersion` |
| `Company` | `dbo.Companies` | فقط `Id` و `CustomerBoundaryId?` | `Id` (PK)، `TenantId?` (FK به `Tenants`)، `CustomerBoundaryId?` مستقل | **متعلق به دقیقاً یک Tenant** (پس از Backfill) | یک Tenant شامل ۱..N شرکت؛ `CustomerBoundaryId` هرگز جایگزین `TenantId` نیست |
| `FiscalPeriod` | `dbo.FiscalPeriods` | `TenantId` *(نگه‌دارنده `Company.Id`)* | `CompanyId` (FK به `Companies`) + `TenantId?` (FK به `Tenants`) | **Company-owned** (`D-087` بند ۵) | ایجاد یا تعویض دوره مالی هرگز هویت `CompanyId` یا `TenantId` را تغییر نمی‌دهد؛ AK مرکب `(Id, CompanyId)` |
| `User` | `dbo.Users` | سراسری در کل نصب | `TenantId?` (FK به `Tenants`) + `DefaultCompanyId?` | **Tenant-scoped** (`D-118`) | یکتایی `(TenantId, Username)` برای کاربران Tenant؛ `DefaultCompanyId` صرفاً ترجیح UI است و هیچ مجوزی نمی‌دهد |
| `UserSession` | `dbo.UserSessions` | `UserId` | `UserId` (مشتق از `User.TenantId`) | **مقید به Tenant صاحب User** (`D-118` بند ۶) | بدون ستون تکراری؛ در `SessionValidator` سازگاری `User.TenantId` با زمینه Tenant بررسی می‌شود |
| `LoginLog` | `dbo.LoginLogs` | `UserId` | `UserId` (مشتق از `User.TenantId`) | **مقید به User** (`D-118` بند ۱۲) | گزارش‌گیری از مسیر رابطه معتبر `User` فیلتر می‌شود |
| `UserCompanyMembership` | `dbo.UserCompanyMemberships` | `TenantId` *(نگه‌دارنده `Company.Id`)* | `CompanyId` + `TenantId?` | **Company-owned** (`D-065`, `D-118`) | مجزا از هویت `User`؛ یکتای `(UserId, CompanyId)`؛ FK مرکب `(RoleId, CompanyId) -> CompanyRoles(Id, CompanyId)` |
| `CompanyRole` | `dbo.CompanyRoles` | `TenantId` *(نگه‌دارنده `Company.Id`)* | `CompanyId` + `TenantId?` | **Company-owned** | کد نقش یکتا در سطح `(CompanyId, Code)`؛ AK مرکب `(Id, CompanyId)` |
| `CompanyMembershipRequest` | `dbo.CompanyMembershipRequests` | `DestinationTenantId` *(نگه‌دارنده `Company.Id`)* | `DestinationCompanyId` + `TenantId?` | **Company-targeted / Tenant-bounded** | ثبت و تأیید درخواست مستلزم هم‌Tenant بودن کاربر و شرکت مقصد و رعایت مرز `CustomerBoundaryId` است |
| `CompanyOrganizationalUnit` | `dbo.CompanyOrganizationalUnits` | `TenantId` *(نگه‌دارنده `Company.Id`)* | `CompanyId` + `TenantId?` | **Company-owned** (`D-072`) | درخت واحد سازمانی درون یک شرکت با FK مرکب `(ParentUnitId, CompanyId)`؛ هرگز مجوز ایجاد نمی‌کند (`D-064`) |
| `CompanyPosition` | `dbo.CompanyPositions` | `TenantId` *(نگه‌دارنده `Company.Id`)* | `CompanyId` + `TenantId?` | **Company-owned** (`D-072`) | کد سمت یکتا در `(CompanyId, Code)`؛ صرفاً داده HR |
| `CompanyEmployee` | `dbo.CompanyEmployees` | `TenantId` *(نگه‌دارنده `Company.Id`)* | `CompanyId` + `TenantId?` | **Company-owned** (`D-072`) | کد پرسنلی یکتا در `(CompanyId, EmployeeNumber)`؛ پیوند اختیاری به عضویت همان شرکت |
| `CompanyEmployeeAssignment` | `dbo.CompanyEmployeeAssignments` | `TenantId` *(نگه‌دارنده `Company.Id`)* | `CompanyId` + `TenantId?` | **Company-owned** (`D-072`) | تاریخچه انتساب با ۴ کلید خارجی مرکب هم‌شرکت |
| `CompanyEmployeePhoto` | `dbo.CompanyEmployeePhotos` | `TenantId` *(نگه‌دارنده `Company.Id`)* | `CompanyId` + `TenantId?` | **Company-owned** | بایت‌های تصویر خارج از `wwwroot` با FK مرکب `(EmployeeId, CompanyId)` |
| `SecurityAuditEvent` | `dbo.SecurityAuditEvents` | `TenantId?` *(نگه‌دارنده `Company.Id`)* | `CompanyId?` + `TenantId?` | **ترکیبی (رویداد سیستمی / Tenant / Company)** | Append-only در `DatabaseContext`؛ هر دو `null` یعنی رویداد سطح نصب/سیستم |
| `CustomerBoundaryId` | ستون روی `dbo.Companies` | `Guid?` | `Guid?` (مستقل از `TenantId`) | **برچسب مرزبندی اپراتوری گروه مشتری** | هرگز برای استنتاج یا Backfill مقدار `TenantId` به کار نمی‌رود (`D-087`, `D-089`) |
| `WorkContextService` / `CompanyAccessService` | حافظه درخواست + کوکی امضاشده نشست | `OwnershipScope.FromLegacyCompany` | `OwnershipScope.FromTenantCompany(tenantId, companyId)` (در صورت تخصیص `Company.TenantId`) | **مرجع سرور برای زمینه فعال** | تعویض شرکت/دوره همیشه عضویت زنده، نقش فعال، سقف تفویض و هم‌خوانی Tenant را سمت سرور بررسی می‌کند |
| `Trade.Party`, `PartyRoleAssignment`, `PartyBankAccount` | `trade.Parties`, `trade.PartyRoleAssignments` *(بانک `ExcludeFromMigrations`)* | `TradeEntity.TenantId` *(نگه‌دارنده `Company.Id`)* | مقید به `Company.Id` در مسیر Host (مهاجرت فیزیکی `T1` پس از گام ۱–۳ Core طبق `D-121`) | **Company-owned بدون اشتراک خودکار** (`D-119`) | دو شرکت درون یک Tenant هرگز اشخاص یکدیگر را نمی‌بینند |
| `Trade.Product`, `ProductIdentifier` | `trade.Products` *(شناسه‌ها `ExcludeFromMigrations`)* | `TradeEntity.TenantId` *(نگه‌دارنده `Company.Id`)* | مقید به `Company.Id` در مسیر Host (مهاجرت فیزیکی `T1` پس از گام ۱–۳ Core طبق `D-121`) | **Company-owned بدون اشتراک خودکار** (`D-119`) | دو شرکت درون یک Tenant هرگز کالاهای یکدیگر را نمی‌بینند |
| `ImportCase`, `Proforma`, `OrderRegistration`, `TradeBusinessProfile`, `PortTariff*` | دامنه خالص (`Trade.Domain`) | `(TenantId, CompanyId)` تفکیک‌شده | `(TenantId, CompanyId)` تفکیک‌شده از `OwnershipScope` | **Company-owned در مرز Tenant** (`D-086`, `D-116`, `D-123`, `#856`) | مستقل از `FiscalPeriod`؛ بررسی هم‌خوانی هر دو شناسه در تمام ریشه‌های Aggregate |

---

## ۳. یافته‌های امنیت و جداسازی Tenant/Company (Phase 2 Security Audit)

1. **یافته بحرانی ۱ — پیوست کاربر فرامرزی/فرا-Tenant و افشای مشخصات در `POST /api/v1/companies/{companyId}/users` (`Server/Api/CompanyUserProvisioningEndpoints.cs`):**
   - **وضعیت پیش از اصلاح:** جستجوی `existingUser` صرفاً با `Username` در کل جدول `Users` انجام می‌شد و بدون بررسی برابری `TenantId` یا سازگاری `CustomerBoundaryId`، کاربر موجود را به `companyId` متصل می‌کرد (`UserCreated: false`) و شناسه و مشخصات فردی او را در فهرست کاربران شرکت مقصد قابل رؤیت می‌ساخت (ناقض `D-037`, `D-087`, `D-118`).
   - **اصلاح انجام‌شده:** جستجوی نام کاربری به همان `TenantId` شرکت محدود شد؛ پیوست کاربر موجود مستلزم هم‌Tenant بودن و رعایت مرز `CustomerBoundaryId` است و در صورت عدم انطباق، بدون افشای وجود یا شناسه کاربر رد می‌شود؛ کاربران جدید با `TenantId = company.TenantId` ساخته می‌شوند.
2. **یافته ۲ — صفحات قدیمی `/Google/Login` و `/Google/Response` (`Server/Pages/Google/*.cshtml.cs`):**
   - **وضعیت پیش از اصلاح:** بدون ثبت Authentication Handler برای Google در `Program.cs`، فراخوانی مستقیم مسیر عمومی `/Google/Login` استثنای کنترل‌نشده ایجاد می‌کرد و `/Google/Response` به Scheme پیش‌فرض اشتباه اشاره داشت.
   - **اصلاح انجام‌شده:** هر دو صفحه در غیاب پیکربندی معتبر به شکل Fail-Closed کد `404 NotFound` برمی‌گردانند.
3. **یافته ۳ — تکمیل کنترل مرز `TenantId` در تغییر `DefaultCompanyId`، درخواست عضویت و گروه‌های شرکتی:**
   - در `WorkContextEndpoints.SetDefaultCompanyAsync`، `CompanyMembershipRequestEndpoints` و `CorporateGroupService` علاوه بر عضویت فعال و مرز `CustomerBoundaryId`، سازگاری `TenantId` نیز به شکل Fail-Closed اعمال شد.
4. **ممیزی Global Query Filter و Raw SQL:**
   - در کل مخزن صفر مورد `HasQueryFilter`، صفر مورد `IgnoreQueryFilters` و صفر مورد `HasColumnName` وجود دارد؛ جداسازی مبتنی بر فیلتر صریح سمت سرور + قیدهای کلید مرکب دیتابیس است (`D-013`, `D-087`).
   - تنها ۴ فراخوانی SQL مستقیم در سمت Customer وجود دارد (`TpmAnchoredOfflineRevocationStateStore.cs`, `CustomerInstallationIdentityEnrollmentService.cs`, `CustomerLicenseImportService.cs`, `CustomerProvisioningApplyService.cs`) که همگی از پارامترهای تایپ‌شده یا `sp_getapplock` استفاده می‌کنند و عاری از تزریق رشته هستند.

---

## ۴. یکپارچگی دیتابیس، مهاجرت‌ها و بازگشت‌پذیری (Phase 3 Database & Migration Integrity)

1. **زنجیره سه‌مرحله‌ای مهاجرت Core (منطبق با محدودیت‌های Guard مخزن و SQL Server):**
   - `20261202010000_CreateTenants`: ایجاد جدول `dbo.Tenants` با ایندکس‌های یکتای فیلترشده روی `CustomerReference` و `CanonicalHost`.
   - `20261202020000_RenameCoreLegacyTenantColumns`: تغییر نام فیزیکی تک‌منظوره (`RenameColumn` و `RenameIndex`) برای هر ۱۰ ستون legacy به `CompanyId` / `DestinationCompanyId` با حفظ نام Pinشده قیدهای AK/FK تا هیچ کلید خارجی مرکبی Drop/Add نشود.
   - `20261202030000_AddCoreTenantOwnership`: افزودن ستون‌های مستقل `TenantId` (`nullable` پیش از اجرای Backfill)، ایندکس‌های جستجو، ایندکس یکتای فیلترشده `(TenantId, Username)` روی `Users` و کلیدهای خارجی `Restrict` به `dbo.Tenants`.
2. **سیاست Rollback و Recovery:**
   - پیش از اجرای فرمان اپراتوری `--backfill-tenants --apply`، متد `Down` هر سه مهاجرت کاملاً معکوس‌پذیر است.
   - طبق `D-092` و `S3-0h §6.5`، پس از تخصیص واقعی `TenantId` با Manifest تأییدشده در محیط عملیاتی، نگاشت منبع حقیقت است و نباید با `Down` پاک شود؛ بازیابی در محیط عملیاتی بر پایه Backup پیش از اجرا یا Roll-forward با Manifest اصلاحی حسابرسی‌شده انجام می‌شود.
3. **حفظ قاعده Opt-in برای Trade (`D-094`):**
   - `Server.dll --migrate` همچنان صرفاً `DatabaseContext` (Core) را مهاجرت می‌دهد و جداول `trade.*` تنها با پرچم صریح `--include-trade` اعمال می‌شوند.

---

## ۵. بررسی مرز Vendor و Customer (Phase 4 Boundary Verification)

- تست معماری `VendorIsolationTests` تأیید می‌کند که گراف ارجاع پروژه‌های `Server` هیچ وابستگی مستقیم یا باواسطه‌ای به پروژه‌های زیر `Vendor/` ندارد و `Licensing.Contracts` یک پروژه قرارداد خالص و بدون وابستگی به وب، EF Core یا Vendor است.
- هیچ اتصال دیتابیس مشترک یا دسترسی مستقیم از Customer به دیتابیس Vendor وجود ندارد؛ تبادل صرفاً از مسیر بسته‌های امضاشده آفلاین/کنترل‌شده (`CustomerProvisioningPackage`, `SignedLicenseEnvelope`) انجام می‌شود.
- `CustomerBoundaryId` روی `Company` کاملاً از `TenantId` جدا نگه داشته شده و هیچ کدی `TenantId` را از `CustomerBoundaryId` استنتاج نمی‌کند.

---

## ۶. آمادگی معماری Trade و عملیات بندری (Phase 5 Trade Readiness)

- **مالکیت Company برای `Party` و `Product` (`D-119`):** کامنت‌های قدیمی اصلاح شد و تست‌های جداسازی هم-Tenant اثبات می‌کنند که دو شرکت متعلق به یک Tenant مشترک، کاتالوگ `Party` و `Product` کاملاً مجزا دارند.
- **زمینه `(TenantId, CompanyId)` در دامنه S3:** با ارتقای `OwnershipScope` در `CompanyAccessService`، آداپتور `TradeAuthorizationAdapter.ResolveCurrentCompanyContextAsync` شناسه‌های متمایز `TenantId` و `CompanyId` را به `TradeCompanyAccessContext` تحویل می‌دهد و تعویض `FiscalPeriod` هرگز هویت شرکت را تغییر نمی‌دهد.
- **قواعد دامنه خالص موجود و تأییدشده (`D-123`):** انقضای پیش‌فاکتور بر مبنای تقویم `Asia/Tehran`، تفکیک ثبت‌کننده و تأییدکننده (`TradeSecondApproval`)، هویت فروشنده، تک‌ارزی بودن پیش‌فاکتور، قواعد Incoterms 2020 و برنامه پرداخت در `Trade.Domain` پیاده‌سازی و پایدارند.
- **عملیات بندری و ضریب تعدیل دستی تعرفه (`#856` §16.2):** موتور دامنه خالص `PortTariffCalculator`، `PortTariffSchedule` و `PortTariffAdjustmentCoefficient` در `Modules/Trade/Trade.Domain/PortOperations` مطابق سیاست Manual-first V1 پیاده‌سازی شد.
