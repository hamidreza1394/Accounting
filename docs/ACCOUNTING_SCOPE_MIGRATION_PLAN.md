# طرح Migration برای D-141 گزینه A2 (AccountingScope): M1 `AddAccountingScopes` و M2 `RepointScopeOwnedForeignKeys`

> وضعیت سند: فقط طراحی (`Proposed` / `NeedsApproval`). هیچ Migration، تغییر Schema، Build، `dotnet ef`، تست یا اجرای SQL انجام نشده است. همهٔ ارجاع‌ها «فایل:خط» از خواندن مستقیم کد در checkout فعلی (شاخهٔ `claude/vendor-individual-scope-builder`، HEAD `bc9bbe9d`) و متن D-141 / `ACCOUNTING_SCOPE_AUDIT.md` از `origin/claude/adr-accounting-scope` (`5e72e646`) است. هرجا راستی‌آزمایی نشده «بررسی نشد» نوشته شده است. هر پیشنهاد افزون بر متن D-141 با برچسب **[توصیه]** مشخص شده و تصمیم مالک است.

## 0) خلاصهٔ اجرایی

- مسیر: ایجاد جدول `AccountingScopes` (M1، افزایشی) و سپس انتقال FK پنج مالک (`UserCompanyMemberships`، `FiscalPeriods`، `CompanyRoles`، `CompanyModuleActivations`، `Users.DefaultCompanyId`) از `Companies` به `AccountingScopes` (M2). نام فیزیکی ستون‌ها (`CompanyId`، `DefaultCompanyId`) تغییر نمی‌کند (D-005).
- یافتهٔ مهم ابزار: Migrationهای این مخزن با `scripts/generate_migrations.py` + `scripts/verify_migration_model.py` تولید/راستی‌آزمایی می‌شوند و CI آن‌ها را اجرا می‌کند (`.github/workflows/dotnet.yml:145,155,161`). فقط «جدیدترین» Migration از روی اختلاف Designer قبلی و مدل کد تولید می‌شود (`generate_migrations.py` سرآیند ماژول و ثابت‌های `DELTA_MIGRATION_*`/`CURRENT_MIGRATION_*`، فعلاً `CURRENT_MIGRATION_ID = "20261204160000"`). SQL دستی (CHECK، Backfill، THROW) باید در `HAND_WRITTEN_SQL` همان اسکریپت Pin شود؛ Migration دارای `migrationBuilder.Sql` بدون ورودی در آن رجیستری رد می‌شود (`generate_migrations.py` تابع `check_reviewed_sql`، حدود خط 1085 به بعد). پس M1 و M2 باید دو PR پشت‌سرهم باشند، نه یک PR (بخش ۷).
- ریسک بزرگ پنهان: `DatabaseContext.SaveChanges` امروز `TenantId` ردیف‌های مالک‌دار را فقط از `Companies` می‌خواند (`Infrastructure/Persistence/DatabaseContext.cs:200-320`)؛ برای Individual (بدون ردیف Companies) هیچ کنترلی روی TenantId اعمال نمی‌شود، مگر در PR-3/PR-4 اصلاح شود.
- ریسک بزرگ دوم (وضعیت به‌روز پس از ادغام #944): `TradeAuthorizationAdapter` علاوه بر `Company.TenantId` اکنون در هر دو Resolver با `OwnershipScope.FromVerifiedContext(current).AllowsTrade` نوع Scope را می‌سنجد و برای Individual `null` برمی‌گرداند (`Server/Infrastructure/Trade/TradeAuthorizationAdapter.cs`)؛ این Guard فقط با InMemory/SQL تست‌شده و جایگزین بازبینی PR-3b/PR-4 نیست. پس از تغییر FK/Navigation (PR-3b) باید دوباره راستی‌آزمایی شود.
- هیچ مقدار واقعی تعداد ردیف یا زمان اجرا اندازه‌گیری نشده؛ SQL Server واقعی در این کار در دسترس/اجرا نشد.

---

## 1) وضعیت فعلی (Schema واقعی)

منابع: `Infrastructure/Persistence/Configurations/*.cs`، `Infrastructure/Persistence/Migrations/DatabaseContextModelSnapshot.cs` (2930 خط)، Migrationهای `20261202010000`..`20261202040000`، `20261023190000`. آخرین Migration در پوشه (فهرست فایل، نه `dotnet ef migrations list`): `20261204160000_AddVendorOperationalCommandExecutionAndAck`.

### 1.1 `Companies` (snapshot خطوط 72-114؛ `CompanyConfiguration.cs`)
| ستون | نوع | قید |
|---|---|---|
| `Id` | uniqueidentifier | PK `PK_Companies`، بدون Identity (`Entity.Id` با `DatabaseGenerated.None`، `Domain/SeedWork/Entity.cs`) |
| `Name` | nvarchar(200) | NOT NULL |
| `NationalId` | varchar(20) | NULL، Index یکتای فیلتردار `[NationalId] IS NOT NULL` |
| `CustomerBoundaryId` | uniqueidentifier | NULL، `IX_Companies_CustomerBoundaryId` |
| `TenantId` | uniqueidentifier | **NULL** (D-140/D-092)، `IX_Companies_TenantId`، `FK_Companies_Tenants_TenantId` → `Tenants(Id)` Restrict (`20261202030000`) |
| `IsActive` | bit | `IX_Companies_IsActive` |
| `Ordering` int، `InsertDateTime` datetime2 | | از `Seedwork.Entity` |

بدون CHECK. در `Companies` هیچ ستون Kind/Scope وجود ندارد.

### 1.2 `Tenants` (snapshot 1832-1882؛ `TenantConfiguration.cs`)
`Id` PK؛ `Name` nvarchar(200)؛ `CustomerReference` varchar(128) NULL (Index یکتای فیلتردار `IS NOT NULL`)؛ `CanonicalHost` varchar(253) NULL (یکتای فیلتردار)؛ `IsActive` (`IX_Tenants_IsActive`)؛ `CreatedAtUtc`؛ `RowVersion`؛ `Ordering`؛ `InsertDateTime`.

### 1.3 پنج جدول مالک Scope

| جدول | ستون مالک | FK فعلی به Companies (نام فیزیکی) | ON DELETE | کلید/Index مرتبط |
|---|---|---|---|---|
| `UserCompanyMemberships` | `CompanyId` NOT NULL | `FK_UserCompanyMemberships_Companies_TenantId` (`UserCompanyMembershipConfiguration.cs:19-22`) | Restrict | AK `AK_UserCompanyMemberships_Id_TenantId` (Id, CompanyId)؛ یکتا (UserId, CompanyId)؛ (CompanyId, IsActive)؛ (RoleId, CompanyId)؛ `IX_..._TenantId`؛ FK مرکب `FK_UserCompanyMemberships_CompanyRoles_RoleId_TenantId` ((RoleId, CompanyId)→CompanyRoles AK، Restrict، RoleId اختیاری)؛ FK به Tenants. **`UserId` هیچ FK به Users ندارد** (`docs/DATABASE.md:81`) |
| `FiscalPeriods` | `CompanyId` NOT NULL | `FK_FiscalPeriods_Companies_TenantId` (`FiscalPeriodConfiguration.cs:19-22`) | Restrict | AK `AK_FiscalPeriods_Id_TenantId` (Id, CompanyId)؛ یکتا (CompanyId, StartDate, EndDate)؛ (CompanyId, Status)؛ `Title` nvarchar(100)؛ `StartDate/EndDate` ستون `Date`؛ `Status` int. AK توسط FK مرکب `ConsolidationRunCompanies(FiscalPeriodId, CompanyId)` و `ProvisioningRequestClaims(FiscalPeriodId, CompanyId)` استفاده می‌شود |
| `CompanyRoles` | `CompanyId` NOT NULL | `FK_CompanyRoles_Companies_TenantId` (`CompanyRoleConfiguration.cs:17-20`) | Restrict | AK `AK_CompanyRoles_Id_TenantId`؛ یکتا (CompanyId, Code)؛ `Code` varchar(80)، `Name` nvarchar(120). AK مرجع FK مرکب Memberships و `CompanyMembershipRequests(ApprovedRoleId, DestinationCompanyId)`؛ `CompanyRolePermissions(RoleId)` Cascade و بدون ستون Company |
| `CompanyModuleActivations` | `CompanyId` NOT NULL | `FK_CompanyModuleActivations_Companies_CompanyId` (نام پیش‌فرض EF، `20261202040000...cs`، `CompanyModuleActivationConfiguration.cs:33-36`) | Restrict | یکتا (CompanyId, SubsystemCode)؛ (CompanyId, IsEnabled)؛ CHECKهای `CK_CompanyModuleActivations_SubsystemCode/Source/Timestamps` (SQL دستی با `COLLATE Latin1_General_BIN2` + `DATALENGTH(x)=DATALENGTH(RTRIM(x))`) |
| `Users.DefaultCompanyId` | nullable | `FK_Users_Companies_DefaultCompanyId` (`20261023190000_AddUserDefaultCompany.cs`؛ `UserConfiguration.cs:62-69`) | **SetNull** | `IX_Users_DefaultCompanyId` |

هر پنج جدول ستون `TenantId` nullable با FK به `Tenants` (Restrict) دارند (برای Users: `FK_Users_Tenants_TenantId`؛ `20261202030000_AddCoreTenantOwnership.cs`).

### 1.3.1 رابطهٔ CompanyId و TenantId امروز
- `CompanyId` = `Companies.Id`. `TenantId` در ردیف‌های مالک‌دار nullable است و تنها اتصال آن به Company این است که `DatabaseContext.SyncAddedCompanyOwnedTenantIds` (خط 200) و `ApplySyncedTenantIds` (خط 295) در `SaveChanges` برای ردیف‌های **Added**، `TenantId` را از `Companies.TenantId` پر یا با آن مقایسه می‌کنند (خطای `InvalidOperationException` در ناسازگاری). **هیچ FK مرکب/CHECK در دیتابیس سازگاری (CompanyId، TenantId) را تضمین نمی‌کند** (در حالی که `docs/DATABASE.md:25` آن را برای مدل هدف می‌خواهد).
- `TryGetCompanyIdOfOwnedEntity` (`DatabaseContext.cs:393`) فهرست انواع مالک را دارد (FiscalPeriod، CompanyRole، CompanyModuleActivation، UserCompanyMembership، CompanyMembershipRequest، SecurityAuditEvent، چهار جدول HR).
- `CompanyAccessService.QueryActiveMemberships` (`Server/Infrastructure/Tenancy/CompanyAccessService.cs:324-349`) Tenant را با `membership.Company.TenantId == user.TenantId` (یا هر دو null در مسیر legacy) تطبیق می‌دهد.
- `OwnershipScope.FromVerifiedCompany` (`OwnershipScope.cs:75-81`): `tenantId = access.TenantId ?? access.CompanyId` (fallback D-092).
- حالت D-140: Core ستون‌های جدا دارد؛ `Company.TenantId` nullable؛ Trade برای شرکت بی‌Tenant دسترسی نمی‌دهد (`TradeAuthorizationAdapter.cs:41-46`).

### 1.4 جدول‌های دیگر با ارجاع به Company (برای بخش ۴)
از snapshot خطوط 2255-2800 و configها: `CompanyEmployees`، `CompanyEmployeeAssignments`، `CompanyOrganizationalUnits`، `CompanyPositions` (هر چهار FK به Companies + FK مرکب با AK خودشان، نام‌های `..._Companies_TenantId`)؛ `CompanyEmployeePhotos` (ستون `CompanyId`، فقط FK مرکب به Employees)؛ `CompanyMembershipRequests` (`DestinationCompanyId` → Companies، نام `..._DestinationTenantId`)؛ `CompanySetupRecords` (`CompanyId` یکتا، FK Restrict)؛ `ProvisioningRequestClaims` (`ParentCompanyId` FK؛ `CompanyId` فقط از طریق FK مرکب `(FiscalPeriodId, CompanyId)`)؛ `CorporateGroups.OwnerCompanyId`؛ `CorporateGroupMembers.CompanyId`؛ `OwnershipRelationships` (Parent/Subsidiary)؛ `ConsolidationRunCompanies` (`CompanyId` FK + FK مرکب به FiscalPeriods)؛ `VendorOperationalCommandInbox.CompanyId` (nullable، FK Restrict)؛ `SecurityAuditEvents.CompanyId` (nullable، **بدون FK**؛ snapshot فقط FK به Tenants دارد، یعنی مورد «بررسی‌نشدهٔ» ممیزی اینجا از snapshot روشن شد).

---

## 2) مدل هدف

### 2.1 جدول `AccountingScopes`

قراردادهای مخزن که رعایت می‌شوند: رشتهٔ کد/مرجع `varchar(n)` با `IsUnicode(false)` (مثل `Tenants.CustomerReference`، `CompanyRoles.Code`)؛ نام نمایشی `nvarchar`؛ CHECK به‌صورت SQL دستی با `COLLATE Latin1_General_BIN2` و مقایسهٔ `DATALENGTH`/`RTRIM` (الگوی `20261202040000`)؛ ستون‌های پایهٔ `Ordering`/`InsertDateTime` از `Seedwork.Entity`؛ `RowVersion` برای جدول‌های قابل ویرایش؛ نام Index پیش‌فرض EF (`IX_<Table>_<Cols>`)؛ Collation دیتابیس پیش‌فرض است و فقط ستون‌های مرجع امضاشده BIN2 می‌شوند (سابقه: `CompanySetupRecords.CompanyReference` BIN2، `20261116070805...cs:41`).

| ستون | نوع | Null | توضیح |
|---|---|---|---|
| `Id` | uniqueidentifier | NO | PK `PK_AccountingScopes`. Company: برابر `Companies.Id`. Individual: Guid تولیدشدهٔ سرور |
| `Kind` | varchar(16) | NO | `'Company'` یا `'Individual'`، هم‌خوان با `LicenseScopeKinds.Individual = "individual"` در `Licensing.Contracts` (حروف کوچک در قرارداد، PascalCase در DB؛ نگاشت یک‌جا در کد) |
| `CompanyId` | uniqueidentifier | YES | FK `FK_AccountingScopes_Companies_CompanyId` → `Companies(Id)` Restrict؛ فقط برای Kind=Company |
| `TenantId` | uniqueidentifier | YES | FK → `Tenants(Id)` Restrict؛ `IX_AccountingScopes_TenantId` |
| `ScopeReference` | varchar(128) COLLATE Latin1_General_BIN2 | YES | فقط Individual؛ مرجع Vendor-generated (الگوی قرارداد `^[A-Za-z0-9._-]{8,128}$`، `Licensing.Contracts/StructuralValidation.cs:8` و `LicenseInputLimits.MaxIdChars=128`) |
| `InstallationId` | varchar(128) | YES | **[توصیه]** فقط Individual (جایگزین نقش `CompanySetupRecords.InstallationId` که Company-only می‌ماند)؛ در D-141 نیست، نیازمند تأیید صریح |
| `DisplayName` | nvarchar(200) | YES | **[توصیه]** فقط Individual، اختیاری و غیرحاوی PII اجباری |
| `IsActive` | bit | NO | برای Company باید 1 باشد (منبع حقیقت `Companies.IsActive`) |
| `CreatedAtUtc` | datetime2 | NO | |
| `RowVersion` | rowversion | NO | |
| `Ordering` int، `InsertDateTime` datetime2 | | NO | |

**انتخاب بدون آینهٔ داده (no-mirror) [توصیه]:** برای Kind=Company ستون‌های `TenantId`/`IsActive`/نام روی `AccountingScopes` کپی نمی‌شوند و منبع حقیقت `Companies` می‌ماند؛ در غیر این صورت هر نویسندهٔ `Companies.TenantId` (Backfill D-092 در `TenantManifestBackfillService`، Provisioning، `TenantAdministrationEndpoints`، `CustomerBoundaryEndpoints`) باید هم‌زمان آینه را به‌روز کند و رانش (drift) ممکن است. Tenant مؤثر: `COALESCE(scope.TenantId, scope.Company.TenantId)` که باید در یک نقطهٔ واحد (متد/Extension) بیان شود. **هزینه:** FK مرکب `(CompanyId, TenantId) → AccountingScopes(Id, TenantId)` برای هم‌تعلقی Tenant در دیتابیس در این PR ممکن نیست (امروز هم وجود ندارد)؛ سخت‌سازی بعدی نیازمند ADR جدا و آینه است. این یک تصمیم مالک است (بخش ۸، OD-A).

### 2.2 CHECKها (SQL دستی؛ Pin در `HAND_WRITTEN_SQL`)
```sql
-- الگو: همان الگوی 20261202040000 (BIN2 + عدم فاصلهٔ انتهایی)
ALTER TABLE [AccountingScopes] ADD CONSTRAINT [CK_AccountingScopes_Kind]
  CHECK ([Kind] COLLATE Latin1_General_BIN2 IN ('Company','Individual')
         AND DATALENGTH([Kind]) = DATALENGTH(RTRIM([Kind])));
ALTER TABLE [AccountingScopes] ADD CONSTRAINT [CK_AccountingScopes_CompanyShape]
  CHECK ([Kind] COLLATE Latin1_General_BIN2 <> 'Company'
         OR ([CompanyId] IS NOT NULL AND [CompanyId] = [Id] AND [TenantId] IS NULL AND [ScopeReference] IS NULL
             AND [DisplayName] IS NULL
             AND [InstallationId] IS NULL AND [IsActive] = 1));
ALTER TABLE [AccountingScopes] ADD CONSTRAINT [CK_AccountingScopes_IndividualShape]
  CHECK ([Kind] COLLATE Latin1_General_BIN2 <> 'Individual'
         OR ([CompanyId] IS NULL AND [TenantId] IS NOT NULL AND [ScopeReference] IS NOT NULL));
ALTER TABLE [AccountingScopes] ADD CONSTRAINT [CK_AccountingScopes_ScopeReferenceFormat]
  CHECK ([ScopeReference] IS NULL
         OR (DATALENGTH([ScopeReference]) BETWEEN 8 AND 128
             AND DATALENGTH([ScopeReference]) = DATALENGTH(RTRIM([ScopeReference]))
             AND [ScopeReference] COLLATE Latin1_General_BIN2 NOT LIKE '%[^A-Za-z0-9._-]%'));
```
این‌ها همان خواستهٔ D-141 را پوشش می‌دهند: Individual ⇒ TenantId NOT NULL؛ Kind=Company ⇒ `CompanyId = Id` (یعنی `Id` برابر `Companies.Id` به‌کمک FK به Companies)؛ Individual هرگز ردیف Companies ندارد چون `CompanyId` آن NULL است. **محدودیت صادقانه:** CHECK بین‌جدولی ممکن نیست؛ اینکه ردیف `Companies` با همان Guid یک Scope نوع Individual وجود نداشته باشد (برخورد عمدی Guid) در دیتابیس تضمین نمی‌شود. سخت‌سازی احتمالی: ستون ثابت `Companies.ScopeKind` و FK مرکب `(Id, ScopeKind)`؛ [توصیه] فعلاً انجام نشود (ستون جدید روی Companies و لمس تمام مسیرهای ساخت Company).

### 2.3 Indexهای یکتا و کمکی
- `IX_AccountingScopes_ScopeReference` یکتا، فیلتر `[ScopeReference] IS NOT NULL` (سراسری، حتی در Shared بین Tenantها).
- `IX_AccountingScopes_TenantId_ScopeReference` یکتا، همان فیلتر (مسیر Lookup درون Tenant). صادقانه: به‌دلیل یکتایی سراسری قید جدیدی نمی‌افزاید و فقط Index جست‌وجو و بیان قرارداد است.
- `IX_AccountingScopes_TenantId` (FK Tenants) و `IX_AccountingScopes_CompanyId` (FK Companies؛ پیش‌فرض EF).
- فیلتر Index به شیوهٔ مخزن (`HasFilter("[X] IS NOT NULL")` مثل `CompanyConfiguration.cs:15`)؛ ابزار Python `HasFilter` را پشتیبانی می‌کند (`ef_model.py:432,668`).

### 2.4 ارتباط Company با ردیف Scope
- جهت: `AccountingScopes.CompanyId → Companies.Id` (نه برعکس) و `Scope.Id == Company.Id`. جدول `Companies` **بی‌تغییر** می‌ماند.
- ناوردا (invariant) «هر Company دقیقاً یک Scope دارد» با FK در دیتابیس بیان نمی‌شود (FK برعکس نیست)؛ تضمین سه‌لایه: (۱) Hook در `SaveChanges` که برای هر Company با وضعیت Added ردیف Scope می‌سازد (کنار `SyncAddedCompanyOwnedTenantIds`)؛ (۲) پیش‌کنترل M2؛ (۳) Query یکپارچگی در آزمون و رویهٔ اپراتور. اگر Scope ساخته نشود، FK ردیف‌های مالک شکست می‌خورد و سامانه Fail-closed می‌ماند.
- گزینهٔ ردشده: FK از `Companies.Id` به `AccountingScopes.Id` (Company زیرنوع). مزیت: تضمین ناوردا در دیتابیس. هزینه: تغییر `Companies` و ترتیب درج (Scope پیش از Company) در همهٔ مسیرهای ساخت Company و در ده‌ها آزمون؛ در ADR نیامده.

### 2.5 انتقال FK هر جدول (M2)
| جدول | FK قدیمی (حذف) | FK جدید | ON DELETE |
|---|---|---|---|
| UserCompanyMemberships | `FK_UserCompanyMemberships_Companies_TenantId` | `FK_UserCompanyMemberships_AccountingScopes_CompanyId` (CompanyId→AccountingScopes.Id) | Restrict (یکسان) |
| FiscalPeriods | `FK_FiscalPeriods_Companies_TenantId` | `FK_FiscalPeriods_AccountingScopes_CompanyId` | Restrict |
| CompanyRoles | `FK_CompanyRoles_Companies_TenantId` | `FK_CompanyRoles_AccountingScopes_CompanyId` | Restrict |
| CompanyModuleActivations | `FK_CompanyModuleActivations_Companies_CompanyId` | `FK_CompanyModuleActivations_AccountingScopes_CompanyId` | Restrict |
| Users.DefaultCompanyId | `FK_Users_Companies_DefaultCompanyId` | `FK_Users_AccountingScopes_DefaultCompanyId` | **SetNull** (یکسان) |

**[توصیه]** نام‌های جدید صادق‌اند (نام قدیمی `..._Companies_TenantId` دو بار گمراه‌کننده است). جایگزین: حفظ نام قدیمی برای کاهش تغییر Pin. اگر نام عوض شود، گاردهای Pin (`scripts/tests/test_migration_guard_pinned_mappings.py`) و آزمون `CoreTenantMigrationSqlServerTests.cs:96-116` (فهرست نام‌های Pin، فقط تا `AddCompanyModuleActivations` اجرا می‌شود، خط 201؛ اینکه آزمون به Head می‌رسد یا نه، بررسی نشد) باید بازبینی شود. بدون تغییر می‌مانند: همهٔ AKها، Indexها، ستون‌های TenantId و FKهای مرکب `(RoleId, CompanyId)` و غیره (به AK جدول‌های خودشان اشاره دارند، نه Companies).

---

## 3) M1 و M2 گام‌به‌گام

پیش‌شرط مشترک: Backup معتبر + Restore آزموده‌شده + مجوز جدا برای هر دیتابیس مشتری (D-121، D-136)؛ توقف همهٔ نمونه‌های برنامه تا پایان M2 (کلاس «Schema ناسازگار»، D-091/`DECISIONS.md:2625` سیاست اپراتور؛ Production خودکار Migrate نمی‌کند، `DATABASE.md` بخش Migration Host). در **Development** با `Database:ApplyMigrations=true` (D-136 بند ۳) Migrationها هنگام شروع برنامه خودکار اعمال می‌شوند؛ هر توسعه‌دهنده باید بداند.

### 3.1 M1 `AddAccountingScopes` (Up)
1. `CreateTable AccountingScopes` با PK، FK به Tenants و Companies (Restrict).
2. `CreateIndex` ها (بخش 2.3).
3. `Sql` ×۴ برای CHECKها (Pin در `HAND_WRITTEN_SQL`).
4. Backfill قطعی و Idempotent:
```sql
INSERT INTO [AccountingScopes]
  ([Id],[Kind],[CompanyId],[TenantId],[ScopeReference],[InstallationId],[DisplayName],
   [IsActive],[CreatedAtUtc],[Ordering],[InsertDateTime])
SELECT c.[Id], 'Company', c.[Id], NULL, NULL, NULL, NULL,
       1, SYSUTCDATETIME(), c.[Ordering], c.[InsertDateTime]
FROM [Companies] c
WHERE NOT EXISTS (SELECT 1 FROM [AccountingScopes] s WHERE s.[Id] = c.[Id]);
```
قطعی بودن: شناسه‌ها از `Companies.Id` مشتق می‌شوند (بدون `NEWID()`)، ترتیب بی‌اثر؛ تنها مقدار غیرقطعی `CreatedAtUtc` است (زمان اجرا؛ `Companies` ستون UTC ندارد و `InsertDateTime` ساعت محلی سرور است، رجوع `DatabaseContext.cs` توضیح خط‌های UTC).
5. «پیش‌کنترل برابری شمار» در M1 عملاً **پس‌کنترل** است (پیش از درج برابری بی‌معناست):
```sql
IF (SELECT COUNT_BIG(*) FROM [Companies])
   <> (SELECT COUNT_BIG(*) FROM [AccountingScopes] WHERE [Kind] = 'Company')
   THROW 51301, 'AddAccountingScopes stopped: Company scope backfill count mismatch.', 1;
```
(بازهٔ `THROW 51300..51309` برای M1 و `51310..51329` برای M2؛ D-140 از 51200-51205 استفاده کرده و `ProformaStore` از 51000/51002؛ [توصیه] همین بازه‌ها.)
6. تراکنش: EF Core به‌صورت پیش‌فرض هر Migration را در یک تراکنش SQL Server اجرا می‌کند (DDL در SQL Server تراکنشی است)؛ اتکای D-140 به `THROW` برای توقف همین رفتار را فرض می‌کند؛ **روی SQL Server واقعی در این کار راستی‌آزمایی نشد**. هر `migrationBuilder.Sql` یک Batch جداست، پس جدول تازه‌ساخته در Batch بعدی قابل استفاده است.
7. قفل و آنلاین: ساخت جدول و ایندکس روی جدول تازه، بدون Scan جدول‌های موجود؛ FK به `Companies`/`Tenants` قفل Schema کوتاه روی آن‌ها می‌گیرد (بررسی نشد روی SQL Server). Backfill = یک Scan از `Companies` (تعداد شرکت‌ها معمولاً کوچک؛ **تعداد واقعی بررسی/اندازه‌گیری نشد**). زمان مورد انتظار: ثانیه‌ای؛ هیچ پنجرهٔ آنلاین ویژه لازم نیست.
8. Idempotency: History جدول `__EFMigrationsHistory` از اجرای دوباره جلوگیری می‌کند؛ SQL Backfill با `NOT EXISTS` اگر بیرون Migration دوباره اجرا شود (اسکریپت `--idempotent`) تکرار نمی‌سازد.
9. `Down` M1: پیش‌کنترل `IF EXISTS (SELECT 1 FROM [AccountingScopes] WHERE [Kind] <> 'Company') THROW 51302, ...`؛ سپس `DropTable`. (M2 باید پیش از آن Down شده باشد؛ ترتیب Migrator این را تحمیل می‌کند.)
10. کد همراه M1 (همان PR): Entity `Domain/AccountingScope.cs`، `AccountingScopeConfiguration.cs`، `DbSet<AccountingScope>`، Hook ساخت Scope برای Company جدید (وگرنه شرکت‌های ساخته‌شده پس از M1 Scope ندارند و M2 شکست می‌خورد). **بدون** تغییر FKهای پنج جدول.

### 3.2 M2 `RepointScopeOwnedForeignKeys` (Up)
ترتیب DDL:
1. Backfill تکمیلی (همان `INSERT … WHERE NOT EXISTS` بخش 3.1) برای شرکت‌های ساخته‌شده بین M1 و M2.
2. پیش‌کنترل‌ها (هر کدام `THROW` و عدم تغییر):
   - 51310: شمار Companies ≠ شمار Scope نوع Company.
   - 51311: Company بدون Scope (`NOT EXISTS`).
   - 51312: ردیف یتیم در هر پنج جدول: `EXISTS (SELECT 1 FROM [UserCompanyMemberships] m WHERE NOT EXISTS (SELECT 1 FROM [AccountingScopes] s WHERE s.[Id] = m.[CompanyId]))` و مشابه برای `FiscalPeriods`، `CompanyRoles`، `CompanyModuleActivations`، و برای `Users` فقط `DefaultCompanyId IS NOT NULL`.
3. برای هر جدول: `AddForeignKey` جدید → سپس `DropForeignKey` قدیمی [توصیه: افزودن پیش از حذف؛ با نام‌های متفاوت ممکن است و در صورت شکست، کل تراکنش برمی‌گردد]. ترتیب بین جدول‌ها بی‌اثر است زیرا FKهای مرکب به AKهای ثابت اشاره دارند.
4. Index یا AK جدیدی ساخته/حذف نمی‌شود.
- قفل: `ALTER TABLE ... ADD CONSTRAINT FOREIGN KEY` (پیش‌فرض EF، `WITH CHECK`) هر جدول فرزند را یک بار برای اعتبارسنجی می‌خواند و قفل Schema ناسازگار با نویسنده‌ها می‌گیرد؛ NOCHECK ممنوع است چون FK «untrusted» می‌شود. هزینه O(تعداد ردیف جدول فرزند) با یک Seek روی PK `AccountingScopes`. عدد 50 در `WorkContextService.cs` فقط سقف گزینه‌های نمایشی است (`Take(50)` پس از بارگذاری) و کران تعداد ردیف‌های ذخیره‌شده نیست؛ پس برآورد زمان قفل باید از شمارش واقعی هر جدول (`SELECT COUNT(*)`) روی دیتابیس هدف گرفته شود. زمان واقعی **اندازه‌گیری نشد** و هیچ عددی به‌عنوان تضمین ارائه نمی‌شود.
- Idempotency: History + پیش‌کنترل‌ها + Backfill `NOT EXISTS`.
- `Down` M2: پیش‌کنترل `IF EXISTS (SELECT 1 FROM [AccountingScopes] WHERE [Kind] <> 'Company') THROW 51320, ...`؛ اگر هیچ Individual نباشد، FKهای قدیمی (با همان نام و رفتار ON DELETE) دوباره به `Companies` افزوده می‌شوند (معتبر است چون Scope Company با Company هم‌شناسه است).
- Dedicated در برابر Shared: توالی و SQL یکسان. Dedicated: معمولاً یک Tenant (یا هنوز بدون ردیف Tenants پیش از Backfill D-092 — M1/M2 به Tenants وابسته نیستند). Shared: چند Tenant در یک DB؛ ScopeReference سراسری یکتاست تا دو Tenant یک مرجع را ادعا نکنند؛ اجرا فقط یک بار با `Server.dll --migrate`/`--upgrade` و `sp_getapplock` (`DatabaseMigrationHost.cs:262`)؛ Trade (`TradeDbContext`، تاریخچهٔ جدا) دست نمی‌خورد و ترتیب D-121 (اول Core) حفظ می‌شود.

### 3.2.1 رویهٔ Down/Rollback برای اپراتور (تعریف‌نشده؛ پیش‌نیاز تأیید)
`DatabaseMigrationHost.MigrateAsync` فقط به جلو Migration می‌زند و در مخزن مسیر مستندشده‌ای برای اجرای `Down` وجود ندارد؛ این طرح **فرمان یا Target Migration قطعی اختراع نمی‌کند**. پیش از تأیید M1/M2 باید این رویه با تأیید مالک مکتوب و روی دیتابیس آزمایشی اجرا و تأیید شود:
1. Target Migration هر بازگشت: برای M2 ⇒ Migration قبل از `<ts>_RepointScopeOwnedForeignKeys`؛ برای M1 ⇒ Migration قبل از `<ts>_AddAccountingScopes`؛ شناسهٔ دقیق پس از تولید Migrationها ثبت شود.
2. ترتیب: توقف سرویس/Binary جدید ⇒ Backup تازه ⇒ اجرای Down مربوط (ابتدا M2 سپس M1) ⇒ استقرار Binary قبلی که Schema قبلی را می‌شناسد ⇒ Smoke Test.
3. Binary: نسخهٔ پیش از PR-3a/PR-3b (نه Binary جدید با Schema قدیمی).
4. اگر هر Individual وجود دارد، Down عمداً رد می‌شود و فقط Restore از Backup (بخش ۳.۳) ممکن است.

### 3.3 نقطهٔ بدون بازگشت
پس از درج اولین Scope نوع Individual، `Down` هر دو Migration عمداً رد می‌شود (51302/51320). بازگشت فقط Restore از Backup است.
- حد نقطهٔ بازیابی: Restore به لحظهٔ Backup پیش از Migration برمی‌گردد و هر تغییر ثبت‌شده پس از آن (از جمله Scopeها، کاربران و داده‌های مالی) از دست می‌رود. تصمیم Restore فقط با تأیید صریح مالک مخزن/محصول و پس از ثبت زمان Backup و برآورد داده‌های پس از آن گرفته می‌شود.

---

## 4) سازگاری

### 4.1 قواعد CompanyId/TenantId (AGENTS.md بخش 5.3)
- Scope Company: `TenantId` از `Companies.TenantId` (nullable تا Backfill)، `CompanyId = Scope.Id`.
- Scope Individual: `TenantId` الزامی (CHECK)، **بدون Company**. `OwnershipScope.FromVerifiedCompany` نباید هرگز Individual را بپذیرد؛ fallback `TenantId ?? CompanyId` (`OwnershipScope.cs:79`) برای Individual ممنوع و CHECK مانع TenantId تهی است. [توصیه] نوع جدا (`ScopeOwnership`) به‌جای قرار دادن Scope.Id در `CompanyScope`.
- CustomerBoundaryId/گروه/مالکیت هرگز Tenant یا Scope را تعیین نمی‌کنند.
- شرکت بی‌Tenant (D-092): همچنان Scope Kind=Company با Tenant مؤثر NULL؛ مسیر legacy `CompanyAccessService` (`TenantId == null` در خط 346) فقط برای کاربر بی‌Tenant. Individual وجود TenantId کاربر و Scope را اجباری می‌کند و هیچ‌گاه به مسیر legacy نمی‌رسد.

### 4.2 طبقه‌بندی جدول‌های دارای CompanyId/ارجاع Company
| جدول | حکم | دلیل |
|---|---|---|
| UserCompanyMemberships، FiscalPeriods، CompanyRoles، CompanyModuleActivations، Users.DefaultCompanyId | **Repoint (M2)** | D-141 بند 3 |
| CompanyRolePermissions | بی‌تغییر | فقط به `CompanyRoles.Id` (Cascade) |
| CompanyEmployees، CompanyEmployeeAssignments، CompanyOrganizationalUnits، CompanyPositions، CompanyEmployeePhotos | **Company-only** | HR؛ FK مستقیم/مرکب به Companies؛ تا تصمیم OD-34. حفاظت ضمنی: Individual در Companies نیست پس ردیف HR ندارد |
| CompanyMembershipRequests | Company-only | `DestinationCompanyId→Companies`؛ درخواست عضویت فقط برای شرکت |
| CompanySetupRecords | Company-only | نگاشت `CompanyReference`/`InstallationId`؛ Individual نیاز به نگاشت جدا دارد (`AccountingScopes.ScopeReference/InstallationId` [توصیه]) |
| ProvisioningRequestClaims | Company-only | `ParentCompanyId` FK؛ ستون `CompanyId` بدون FK مستقیم (فقط مرکب با FiscalPeriods AK) ⇒ برای Individual در PR-5 باید صراحتاً تصمیم گرفته شود |
| CorporateGroups، CorporateGroupMembers، OwnershipRelationships، ConsolidationRuns/Profiles/RunCompanies | Company-only | مفهوم گروه/تلفیق؛ `ConsolidationRunCompanies` علاوه بر FK به Companies FK مرکب به `FiscalPeriods` دارد ⇒ دورهٔ Individual هرگز قابل ارجاع نیست |
| VendorOperationalCommandInbox.CompanyId | Company-only | FK Restrict به Companies؛ فرمان Vendor برای Scope فردی شکاف طراحی است |
| SecurityAuditEvents.CompanyId | بدون FK؛ **تصمیم لازم** | برای رویداد Individual یا NULL بماند یا Scope.Id بگیرد؛ [توصیه] NULL + ستون/نوع جدا در PR بعدی تا CompanyId معنی دوگانه نگیرد |
| Trade (`trade.*`) | بدون Migration و Company-only | `TradeDbContext` جدا، بدون FK به Core (D-090/D-140)؛ `TenantId` و `CompanyId` غیر nullable |
| Users.TenantId و سایر Tenant-owned | بی‌تغییر | |

### 4.3 D-005
نام‌های فیزیکی `CompanyId`/`DefaultCompanyId` ثابت می‌مانند؛ فقط Navigation در C# (`Company` → `Scope`) و نام FK تغییر می‌کند. قرارداد JSON فعلی (`companyId` در 53 فایل غیرتستی `ClientApp/src` طبق شمارش من با `grep -rlE companyId`؛ ممیزی عدد 60 را گفته است) در PR-3 تغییر نمی‌کند؛ معنی `companyId` برای Individual (Scope.Id) تصمیم PR-4/PR-6 است.

---

## 5) ماتریس اثر (شمارش = تعداد خطوط تطبیق با `UserCompanyMemberships|.FiscalPeriods|.CompanyRoles|.CompanyModuleActivations|DefaultCompanyId|.Company.(TenantId|IsActive|Name|NationalId)|.Companies` در `Server` و `DatabaseContext.cs`؛ عدد تقریبی نشانهٔ سطح تماس است)

ریسک: **H** = مسیر مجوز/Tenant؛ **M** = تغییر داده؛ **L** = خواندنی/Company-only.

| دسته | فایل (شمارش) | ریسک | اقدام لازم |
|---|---|---|---|
| مجوز | `Server/Infrastructure/Tenancy/CompanyAccessService.cs` (8؛ خطوط 324-349، 353-367) | **H** | Join به Scope؛ `ScopeKind` در `CompanyAccess`؛ Tenant مؤثر COALESCE؛ Guard نوع |
| مجوز | `OwnershipScope.cs` (75-81) | **H** | رد Individual در `FromVerifiedCompany` |
| مجوز | `Trade/TradeAuthorizationAdapter.cs` (3؛ خطوط 43، 72) و `Server/Api/Trade/TradeAccessFilter.cs` | **H** | Guard `Kind==Company` صریح (امروز فقط `TenantId != null`) |
| مجوز | `WorkContextService.cs` (4)، `WorkContextEndpoints.cs` (10؛ `DefaultCompanyId` خط 67، 124) | **H** | دورهٔ مالی Scope؛ پیش‌فرض Scope |
| مجوز | `DelegationCeilingService.cs` (4؛ `membership.Company.IsActive` خطوط 115، 180) | **H** | `Scope` + IsActive مؤثر |
| مجوز | `CompanyModuleRuntimeGate.cs` (2؛ Tenant در خطوط 470-479)، `LicenseRuntimeGateMiddleware.cs`، `SessionValidator.cs`، `AuthenticationService.cs` (4)، `MePermissionsEndpoints.cs` | **H** | بازبینی؛ Gate ماژول براساس Scope |
| لایهٔ داده | `DatabaseContext.cs` (خطوط 200-320، 323-390، 393+) | **H** | `Sync...TenantIds` فقط از Companies می‌خواند؛ باید Scope را هم بخواند، وگرنه Individual کنترل نمی‌شود؛ `EnsureCompanyModuleActivationsAreValid` وابسته به `companyTenants` |
| Provisioning | `CustomerProvisioningApplyService.cs` (14؛ ساخت Company خط 296، Period 437، Role 447، Membership 471، Activations 562، `SaveChangesAsync` 591، تراکنش 140) | **H/M** | ساخت Scope هم‌زمان (PR-3: Hook؛ PR-5: مسیر Individual)؛ Tenant ثبت‌شده الزامی (خطوط 199-212) |
| Provisioning | `CustomerCompanyEntitlementResolver.cs` (CompanySetupRecords خط 170)، `CustomerProvisioningParentClaimResolver.cs`، `VendorOperationalCommandConsumer.cs` | M | Company-only؛ Resolver Scope در PR-5 |
| صندلی/لایسنس | `CompanySeatEnforcementService.cs` (`CountActiveSeatsAsync` خط 256، نگاشت `CompanySetupRecords` خط 193، قفل `faranou.seat.{companyId}`) | **H** | Scope.Id در شمارش/قفل؛ مرجع سقف Individual از `ScopeReference` (OD-35) |
| ماژول | `CompanyModuleActivationService.cs` (5؛ `CompanySetupRecords` خط 646)، `CompanyModuleAdministrationEndpoints.cs` | M/H | ماژول‌های مجاز Individual (OD-34)، `TRADE_IMPORT` رد برای Individual |
| Backfill | `TenantManifestBackfillService.cs` (7؛ خطوط 308، 326، 522، 543، 564) | **H** | Individual نباید جزو Manifest/Backfill شود؛ Guard |
| مدیریت | `CompanyRoleAdministrationEndpoints.cs` (17)، `CompanyMembershipRequestEndpoints.cs` (16)، `CompanyUserProvisioningEndpoints.cs` (6)، `CompanyUserDirectoryEndpoints.cs` (2)، `UserAdministrationEndpoints.cs` (4)، `AdminUserSessionEndpoints.cs`، `TenantAdministrationEndpoints.cs` (1)، `CustomerBoundaryEndpoints.cs` (3)، `ApiEndpoints.cs` (1) | M | بازبینی هر Join به `Company`؛ نقش/عضویت Individual |
| گزارش/Export | `SecurityAuditAdministrationEndpoints.cs` (3؛ تنها Endpoint دارای Export در `Server/Api` طبق grep ساده)، `InstallationAdminAudit.cs` | L/M | `SecurityAuditEvents.CompanyId` بدون FK |
| گروه | `CorporateGroupService.cs` (10)، `CorporateGroupDirectoryEndpoints.cs` (6) | L | Company-only؛ Join به Companies خودبه‌خود Individual را حذف می‌کند؛ آزمون منفی |
| HR | `HrOrganizationalStructureEndpoints.cs` (2)، `HrEmployeePhotoEndpoints.cs` | L | Company-only |
| Job | تنها `BackgroundService/IHostedService` یافت‌شده: `PendingDatabaseMigrationCheckService`، `ConfigurationDatabaseTargetRegistry` | L | Jobی که این جدول‌ها را بخواند یافت نشد (grep ساده؛ بررسی عمیق نشد) |
| Vendor | `Vendor/Vendor.Host/*` (`Companies` در پروژه Vendor) | — | DB و مدل Vendor جدا؛ برخورد نام؛ بررسی عمیق نشد |
| آزمون | 59 فایل در `tests/` به این جدول‌ها اشاره می‌کنند | M | تغییر Navigation و ساخت Scope در Fixtureها؛ آزمون‌های SQL خام درج Company به Scope نیاز دارند |
| کلاینت | 53 فایل غیرتستی `ClientApp/src` با `companyId` | L (PR-3) | بدون تغییر قرارداد در PR-3 |

تغییر Navigation: چون FK به `AccountingScopes` می‌رود، Navigation `Company` روی پنج Entity نمی‌تواند هم‌زمان به `Companies` ارجاع دهد (FK دوم Individual را مسدود می‌کند). پس در PR-3b باید `Company` → `Scope` (و `Scope.Company?` برای Kind=Company) تغییر کند و همهٔ `membership.Company.X` به `membership.Scope...` تبدیل شود؛ این بزرگ‌ترین بخش کار C# است.

---

## 6) بازگشت و ریسک

### 6.1 Down و داده
| وضعیت | M2 Down | M1 Down |
|---|---|---|
| فقط Scope Company | FKها به Companies برمی‌گردند؛ بدون از دست رفتن داده | جدول حذف می‌شود؛ از دست رفتن داده ندارد (Backfill قابل بازتولید) |
| وجود حداقل یک Individual | `THROW 51320` و بدون تغییر | `THROW 51302` و بدون تغییر |
- از دست رفتن داده فقط اگر Down اجباری با دور زدن پیش‌کنترل (دستی) انجام شود؛ ممنوع.
- یتیم (Orphan): پیش‌کنترل 51312 جلوی M2 را می‌گیرد؛ راه‌حل دستی: بررسی و اصلاح با تأیید مالک، نه حذف خودکار. `UserCompanyMemberships.UserId` بدون FK است و یتیم‌های آن با M1/M2 تغییر نمی‌کنند (ریسک موجود).
- Migration منتشرشده بازنویسی نمی‌شود (AGENTS.md بخش 3؛ D-140 بند 7)؛ اصلاح فقط با Migration جدید. بازنویسی M1 فقط در شاخهٔ منتشرنشده و با تصمیم مستند.
- رانش Snapshot: انتظار پس از هر PR: `dotnet ef migrations has-pending-model-changes` (Core) باید «No changes have been made to the model since the last migration» بدهد، `generate_migrations.py --check` و `verify_migration_model.py` و `has-pending-model-changes` برای Trade (`dotnet.yml:145,155,161,163`) سبز بمانند. **خروجی واقعی فعلی در این کار گرفته نشد** (دستور بود `dotnet ef`/Build اجرا نشود)؛ `migrations list` فعلی فقط از فهرست فایل پوشه خوانده شد.
- ریسک ابزار: ابزار Python باید برای `CreateTable` + `HasFilter` + FK Rename + THROW تنظیم شود؛ ثابت‌های `CURRENT_MIGRATION_*` و `HAND_WRITTEN_SQL` باید در هر PR جلو بروند؛ M1 پس از ادغام «تاریخ منتشرشده» می‌شود و M2 با `DELTA_MIGRATION_ID=M1` ساخته می‌شود (نتیجه‌گیری از سرآیند ابزار؛ اجرا نشد).
- ریسک پنجرهٔ ناسازگاری: نمونهٔ قدیمی (بدون Hook) پس از M2 اگر Company بسازد، Scope ندارد و FK شکست می‌خورد (Fail-closed ولی خطا). باید همهٔ نمونه‌ها پیش از M2 متوقف شوند.
- ریسک Development: ارتقای خودکار `Database:ApplyMigrations=true`.

### 6.2 برنامهٔ آزمون روی SQL Server واقعی (همه «اجرا نشد»؛ فقط روی DB آزمایشی ایزوله، `FARANOU_TEST_SQLSERVER`/`scripts/dev/test-sqlserver.sh up`؛ الگوی `IMigrator.MigrateAsync(target)` در `CoreTenantMigrationSqlServerTests.cs:149-201`)
1. Backfill: Seed چند Company (با/بدون Tenant) در `20261204160000`، Migrate به M1؛ برابری شمار و Id، `Kind='Company'`، `TenantId IS NULL`.
2. CHECK/Index منفی: Individual بدون Tenant؛ Company با TenantId/ScopeReference؛ ScopeReference کوتاه/نویسهٔ نامعتبر/فاصلهٔ انتهایی؛ ScopeReference تکراری بین دو Tenant (رد)؛ چند ردیف با ScopeReference تهی (مجاز).
3. Idempotency: اجرای دوبارهٔ SQL Backfill؛ `MigrateAsync` دوم بدون اثر؛ اسکریپت `dotnet ef migrations script --idempotent`.
4. M2: `sys.foreign_keys` — پنج FK جدید به `AccountingScopes`، `delete_referential_action_desc` (NO_ACTION×4، SET_NULL×1)، `is_not_trusted=0`، نبود FKهای قدیمی، `object_id` ثابت AKها (مثل آزمون Pin).
5. منفی: درج Membership با CompanyId ناموجود (خطای 547)؛ Individual↔Individual و Individual↔Company: کاربر Tenant دیگر نباید دسترسی ببیند (سطح سرویس پس از PR-4)؛ ناهمخوانی TenantId ردیف مالک با Scope (DB آن را نمی‌گیرد؛ Guard `SaveChanges` باید `InvalidOperationException` بدهد).
6. Individual بدون ردیف Companies: ساخت Scope + Role + FiscalPeriod + Membership + Activation + User(DefaultCompanyId=Scope.Id)؛ `COUNT(*) FROM Companies` بی‌تغییر.
7. پیش‌کنترل‌های M2: غیرفعال‌کردن FK و درج یتیم ⇒ 51312 و دیتابیس بدون تغییر (Rollback)؛ Company بدون Scope ⇒ Top-up موفق.
8. Down: بدون Individual (موفق، FKهای قدیمی با ON DELETE یکسان) و با Individual (51320/51302 و داده سالم).
9. Shared (دو Tenant) و Dedicated (یک Tenant) روی یک مجموعهٔ آزمون.
10. Regression: `CompanyModuleActivationsSqlServerTests`، `CustomerProvisioning*SqlServerTests`، `CompanySetupRecordsSqlServerTests`، `TradeOwnershipMigrationSqlServerTests`، `TradeTenantCompanyIsolationSqlServerTests`، `DatabaseUpgradeSqlServerTests`، `PendingModelChangesTests`.
11. گاردهای Python: `scripts/tests/test_migration_*.py`، `generate_migrations.py --check`، `verify_migration_model.py`.

---

## 7) ترتیب انتشار و PRها (PR-3 به دو PR شکسته می‌شود **[توصیه]**)

دلیل: M1 افزایشی و کاملاً قابل بازگشت است و با ابزار تک‌Migration مخزن سازگار؛ M2 به‌همراه تغییر Navigation بزرگ و پرریسک است.

| PR | محتوا | مالک فایل (Agent) | دروازه |
|---|---|---|---|
| **PR-3a** | M1: `Domain/AccountingScope.cs`، `AccountingScopeConfiguration.cs`، `DatabaseContext.cs` (DbSet + Hook ساخت Scope برای Company جدید)، `Migrations/<ts>_AddAccountingScopes.{cs,Designer.cs}` + Snapshot، `scripts/generate_migrations.py` (+`scripts/tests`)، آزمون `AccountingScopesMigrationSqlServerTests.cs`، مستندات | `database-engineer` (Schema/Migration/اسکریپت)، `qa-engineer` (آزمون)، `documentation-engineer`؛ بازبینی: `code-reviewer` + `architect` + `security-reviewer` | G1، G2 |
| **PR-3b** | M2: پنج Configuration، پنج Entity و `Company.cs` (Navigation)، `<ts>_RepointScopeOwnedForeignKeys`، Snapshot، اصلاح مکانیکی تمام Joinهای `Company`→`Scope` در Server/آزمون‌ها (در همین PR باید `TenantId` مؤثر Company و وضعیت فعال بودن آن از رابطهٔ `Scope.Company` حفظ شود، چون `Scope.TenantId` برای Scope نوع Company همیشه NULL و `Scope.IsActive` همیشه 1 است؛ این بررسی‌ها به PR-4 موکول نمی‌شود)، به‌روزرسانی Pinها | `database-engineer` (Migration/Config)، سپس `backend-developer` (Navigation در Server)، `qa-engineer`؛ فایل مشترک نباید هم‌زمان ویرایش شود | G3، G4 |
| PR-4 | `CompanyAccessService` scope-aware، `OwnershipScope`/`ScopeOwnership`، Guard Trade، Seat/Gate، اصلاح `DatabaseContext.Sync...` برای Scope (طبق ADR) | `backend-developer`؛ بازبینی امنیتی اجباری | OD-34/OD-35 |
| PR-5.. | Reconciler Provisioning، دورهٔ مالی سلف‌سرویس، کلاینت، `MaxConcurrentSessions`، E2E | طبق ADR | |

### دروازه‌های تأیید مالک (فهرست کوتاه)
1. G1: A2 «Company صوری» نیست و D-141 `Accepted` شود.
2. G2: Schema M1 (شامل انحراف‌های توصیه‌شده: بدون آینه، ستون‌های `InstallationId`/`DisplayName`، نام‌گذاری، بازهٔ THROW).
3. G3: Schema M2 و تغییر Navigation/نام FK؛ پس از اثبات M1 روی SQL Server آزمایشی.
4. G4: اعمال روی هر دیتابیس غیرآزمایشی/مشتری: Backup معتبر، Restore آزموده‌شده، توقف نمونه‌ها، مجوز جدا (D-121، D-136).
5. G5: OD-34 و OD-35 پیش از PR-4/PR-5؛ D-093 پیش از هر Individual در Cloud.
6. مجوز اجرای `dotnet ef`/SQL Server آزمایشی ایزوله (نه دیتابیس واقعی).

---

## 8) پرسش‌ها و ریسک‌های باز (هر «پیش‌فرض» یک **توصیه** است، نه تصمیم)

| مورد | توصیهٔ پیش‌فرض |
|---|---|
| OD-A: آینه یا بدون آینه برای Tenant/IsActive Scope-Company | بدون آینه؛ Tenant مؤثر `COALESCE`؛ FK مرکب Tenant در ADR جدا |
| OD-34: ماژول‌ها/سقف Individual | `TRADE_IMPORT` همیشه رد؛ بقیه فقط با تخصیص امضاشده؛ سقف per-Scope؛ بدون CHECK DB (بین‌جدولی) و با Guard در `CompanyModuleActivationService` |
| OD-35: استخر یا per-Scope | per-Scope مطابق v2 (`CompanySeatEnforcementService.Decide` همین را می‌کند)؛ قفل `faranou.seat.{scopeId}` |
| D-093 Cloud Tenant | Dedicated اول؛ Cloud پس از Accepted شدن D-093 |
| Tenant برای Individual | الزام Tenant ثبت‌شده با `CustomerReference` (D-089)؛ در Dedicated بدون Tenant، Provisioning Individual رد شود (`CustomerProvisioningApplyService.cs:199-212` امروز بدون Tenant هم اجازه می‌دهد؛ برای Individual نباید) |
| اولین مدیر Individual | همان مسیر Enrollment امضاشدهٔ Company (کاربر با رمز تصادفی غیرقابل‌استفاده و توکن Enrollment؛ `CustomerProvisioningApplyService.cs:459-470`) با نقش سیستمی جدا مثل `scope-admin`؛ مدیر نصب به‌صورت خودکار مدیر Scope نشود |
| یک سرویس مجوز یا جدا | یک نقطهٔ تصمیم (`CompanyAccessService` scope-aware طبق D-141 بند 4) + Resolverهای Entitlement جدا (Company در برابر Scope)، چون کلید Entitlement فرق دارد |
| نگاشت `InstallationId` Scope | ستون روی `AccountingScopes` (توصیه) یا جدول `ScopeSetupRecords` در PR-5؛ نیازمند تصمیم |
| معنی `SecurityAuditEvents.CompanyId` برای Individual | NULL + ستون/نوع Scope جدا (PR بعدی) |
| ریسک آزمون‌ها | حجم تغییر Fixtureها زیاد است؛ ساخت Scope در Helperهای آزمون مشترک |

---

## 9) بررسی نشد / اجرا نشد
- `dotnet ef migrations list` و `has-pending-model-changes`: **اجرا نشد** (محدودیت وظیفه). Build/Test/Python guards: اجرا نشد.
- هیچ SQL Server (شامل Docker آزمایشی) استفاده نشد؛ رفتار قفل، زمان، تراکنشی‌بودن Migration، `WITH CHECK` پیش‌فرض EF، رفتار ترتیب درج EF با Hook: بررسی نشد (فرض‌های مستند‌شده).
- تعداد ردیف واقعی جدول‌ها و زمان اجرا: ناشناخته.
- آزمون‌های Pin‌شده نام FK (`CoreTenantMigrationSqlServerTests`): نیاز به بازبینی دقیق هنگام تغییر نام.
- تأثیر روی `Vendor/*` و Export/Jobهای عمیق‌تر: فقط grep سطحی.
- `docs/DATABASE.md:75-83` (بخش «ویژگی‌های واقعی Schema») با نام‌های Tenant legacy قدیمی است و با Snapshot فعلی هم‌خوان نیست؛ باید در PR-3a اصلاح شود.
