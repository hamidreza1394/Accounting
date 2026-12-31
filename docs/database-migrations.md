# Database management of the Farano (فرانو) application

This document describes how the schema of the database is managed, which
commands have to be used and how an existing database is upgraded.

## 1. The rules of the project

| Rule | Where it is implemented |
| --- | --- |
| The runtime never creates or drops the schema. | `Infrastructure/Persistence/DatabaseContext.cs` (there is no `EnsureCreated()` or `EnsureDeleted()`) |
| The schema is owned by versioned migrations that are committed to Git. | `Infrastructure/Persistence/Migrations/` |
| The design time tools know the context without the web host. | `Infrastructure/Persistence/DesignTimeDatabaseContextFactory.cs` |
| The production environment never applies the migrations on its own. | `Server/Program.cs` (`Database:ApplyMigrations` is `false` in `appsettings.json`) |
| The connection string never lives in the source code. | `Server/appsettings.json` (the `ConnectionStrings` section was removed), user secrets, environment variables |

The migrations use the `Data.Migrations` namespace, because the root namespace
of the persistence project is `Data` (`Infrastructure.Persistence.csproj`).

> **Vendor database (D-129, D-135).** The rules above describe the customer database. The standalone Vendor host
> applies safe pending Vendor migrations itself at start in Development, Staging and Production
> (`SchemaUpdate:Mode`, default `Auto`); sign-in answers 503 until the schema is current. If the runtime login has
> no DDL rights, set `FARANO_VENDOR_ConnectionStrings__VendorMigrationDb` to a login that may change the schema of
> the *same* Vendor database (the host proves that before any DDL). Destructive or raw-SQL migrations are never
> applied by the host.

## 2. The tools

| Tool | Version | Comment |
| --- | --- | --- |
| .NET SDK | 10.0.100 (`global.json`) | `rollForward: latestFeature` |
| EF Core | 10.0.13 | `Microsoft.EntityFrameworkCore.SqlServer`, `.Proxies`, `.Tools` and `.Design` are aligned |
| `dotnet-ef` | 10.0.13 | `dotnet tool install --global dotnet-ef --version 10.0.13` |

All EF Core packages of the solution are pinned in `Directory.Packages.props`
and are on the same version. A mixed version of the provider and of the design
package is not supported and would break the scaffolding of the migrations.

## 3. The commands of this solution

The persistence project does not reference the web project, therefore the
startup project has to be given explicitly.

```bash
# The context that is used by the tools.
export FARANO_CONNECTIONSTRING='Server=localhost;Database=Farano_Development;Trusted_Connection=True;TrustServerCertificate=True'

# A new migration after a change of the model.
dotnet ef migrations add <MigrationName> \
  --project Infrastructure/Persistence/Infrastructure.Persistence.csproj \
  --startup-project Server/Server.csproj \
  --output-dir Migrations

# The SQL script of the migrations (review it before it is executed).
dotnet ef migrations script --idempotent \
  --project Infrastructure/Persistence/Infrastructure.Persistence.csproj \
  --startup-project Server/Server.csproj \
  --output artifacts/migration.sql

# The SQL script of a single migration.
dotnet ef migrations script <FromMigration> <ToMigration> \
  --project Infrastructure/Persistence/Infrastructure.Persistence.csproj \
  --startup-project Server/Server.csproj

# Apply the migrations to a database.
dotnet ef database update \
  --project Infrastructure/Persistence/Infrastructure.Persistence.csproj \
  --startup-project Server/Server.csproj

# The state of the model and of the migrations.
dotnet ef migrations list \
  --project Infrastructure/Persistence/Infrastructure.Persistence.csproj \
  --startup-project Server/Server.csproj

# Fails when the model and the snapshot of the migrations differ.
dotnet ef migrations has-pending-model-changes \
  --project Infrastructure/Persistence/Infrastructure.Persistence.csproj \
  --startup-project Server/Server.csproj

# Remove the last migration (only while it was not applied).
dotnet ef migrations remove \
  --project Infrastructure/Persistence/Infrastructure.Persistence.csproj \
  --startup-project Server/Server.csproj
```

The connection string of the tools is read, in this order, from
`FARANO_CONNECTIONSTRING` (the previous name `TARAZAVA_CONNECTIONSTRING` is still read as a
fallback), from `ConnectionStrings__ConnectionString` and
finally from the local database of the developer machine. The fallback of the
design time factory is only used when none of them is set.

## 4. The procedures per environment

### Development

`Server/appsettings.Development.json` contains the connection string of the
local database and `Database:ApplyMigrations` is `true`. The server applies
the pending migrations when it starts in the development environment (D-136). The
migrations can also be applied manually with `dotnet ef database update`.

### Test

`scripts/apply_migrations_to_testdb.sh` applies the migrations to an isolated
test database and verifies the result. The script refuses to run against a
database whose name does not contain `test`, `dev` or `scratch`, so that a
production or a customer database can not be touched by accident.

```bash
FARANO_TEST_CONNECTIONSTRING='Server=localhost;Database=Farano_Test;...' \
  scripts/apply_migrations_to_testdb.sh
```

The previous variable name `TARAZAVA_TEST_CONNECTIONSTRING` is still read as a
fallback (order: `FARANO_TEST_CONNECTIONSTRING`, `TARAZAVA_TEST_CONNECTIONSTRING`,
`ConnectionStrings__ConnectionString`). Use the new name.

### Production (D-136)

* The application never applies migrations at startup. While the database is
  behind, newer than the application or foreign, requests get `503` and
  `/health/schema` reports the state.
* The migrations are compiled into the published package. The upgrade runs
  before the new version is activated: `Update-FaranoInstallation.ps1`, or
  `dotnet Server.dll --upgrade` (Vendor: `upgrade-database`). `dotnet ef` is
  not needed on the customer machine. See `DEPLOYMENT.md` section 8.1.
* The connection strings come from the environment variables of the host or
  from the secret store of the platform.

## 5. The upgrade of a database that was created with `EnsureCreated()`

The databases that were created by the previous version of the application do
not contain the table `__EFMigrationsHistory`, because `EnsureCreated()` does
not write it. Such a database must **not** receive the `InitialCreate`
migration, the tables already exist and the `CreateTable` statements would fail.

The upgrade has three steps.

1. **Verify the schema.** Compare the existing tables with the model:

   ```bash
   dotnet ef migrations script 0 20251017120000_InitialCreate \
     --project Infrastructure/Persistence/Infrastructure.Persistence.csproj \
     --startup-project Server/Server.csproj \
     --output artifacts/initial-create.sql
   ```

   Review the script and check the existing schema against it (the tables, the
   columns, the types, the indexes and the foreign keys). The differences that
   are found are applied with a dedicated migration (for example
   `AddMissingColumn`) and **not** by editing the `InitialCreate` migration.

2. **Write the baseline.** Insert the history row of the `InitialCreate`
   migration, so that EF Core considers the existing schema as applied:

   ```sql
   IF OBJECT_ID(N'__EFMigrationsHistory', N'U') IS NULL
   BEGIN
       CREATE TABLE [__EFMigrationsHistory] (
           [MigrationId]    nvarchar(150)  NOT NULL,
           [ProductVersion] nvarchar(32)   NOT NULL,
           CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
       );
   END;

   INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
   SELECT N'20251017120000_InitialCreate', N'10.0.13'
   WHERE NOT EXISTS (
       SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'20251017120000_InitialCreate');
   ```

   The script is in `scripts/baseline-existing-database.sql`.

3. **Apply the following migrations.**

   ```bash
   dotnet ef database update \
     --project Infrastructure/Persistence/Infrastructure.Persistence.csproj \
     --startup-project Server/Server.csproj
   ```

   The result must be verified with `dotnet ef migrations list` and with
   `dotnet ef migrations has-pending-model-changes`.

## 6. The model

The model is described by the domain model (`Domain/`), by the entity
configurations (`Infrastructure/Persistence/Configurations/`) and by the
conventions of the context (`Infrastructure/Persistence/Conventions/`).

* The legacy models (`Role`, `User`, `Page`, `LoginLog`, `MenuItem`,
  `Permission`, `PageCategory`, `ApplicationHandler`, `PostCategory`) and the
  multi tenant models (`Company`, `CompanyRole`, `CompanyRolePermission`,
  `PermissionDefinition`, `UserCompanyMembership`, `FiscalPeriod`,
  `SecurityAuditEvent`) live side by side. The `InitialCreate` migration
  contains **all** of them.
* The money is never stored as `float` or `real`, the amounts use `decimal`.
* **Historical schema, not the D-087 target:** in the current company-scoped model, `TenantId` is used as the foreign key to `Companies.Id`; it therefore carries the Company identifier rather than an independent Tenant identifier. `CompanyRole` has the alternate key `(Id, TenantId)` and `UserCompanyMembership` references it with `(RoleId, TenantId)`, preventing a membership from referencing a role belonging to another current Company.
* **D-087 target:** `Tenant` and `Company` are separate identities. A tenant-owned row carries `TenantId`; a company-owned row carries both `TenantId` and `CompanyId`. Company/Tenant consistency must be enforced by composite foreign keys or equivalent database constraints, and authorization must resolve both scopes from trusted server-side context. Shared and Dedicated deployments use the same logical schema contract; Dedicated DB does not remove TenantId.
* **Current database enforcement limits:** there is no SQL Server row-level security and no global query filter. Existing composite foreign keys protect only relationships explicitly modeled; they do not automatically scope arbitrary queries. Application authorization and explicit query predicates remain required. Do not describe D-087 as implemented until schema, backfill, queries and migrations are changed and verified through the approved S3-0 plan.
* Besides the 24 indexes that the configurations declare with `.HasIndex(...)`,
  the model has 8 more indexes that no configuration writes down. The EF Core
  `ForeignKeyIndexConvention` creates an index for every foreign key whose
  columns are not already the leading columns of a key or of another index. Any
  tool that derives the model from the configuration files has to apply the same
  rule, otherwise the snapshot misses those indexes and
  `has-pending-model-changes` fails: `IX_CompanyRolePermissions_PermissionId`,
  `IX_LoginLogs_UserId`, `IX_MenuItems_ParentId`, `IX_Pages_CreatorUserId`,
  `IX_Pages_PageCategoryId`, `IX_Permissions_ApplicationHandlerId`,
  `IX_UserCompanyMemberships_RoleId_TenantId` and `IX_Users_RoleId`.

## 7. The migrations of this repository

| Migration | What it does |
| --- | --- |
| `20251017120000_InitialCreate` | Creates every table of the model. Published and immutable. |
| `20261017090000_AlignSchemaWithModel` | Brings the schema of `InitialCreate` in line with the model of the code base. |

`20261017090000_AlignSchemaWithModel` exists because the snapshot that was
committed with `InitialCreate` described a model that differs from the model of
the code base (see the deviations below). It applies exactly that difference:

1. `DropIndex` on `IX_PostCategory_ParentId_Title`. SQL Server refuses
   `ALTER COLUMN` on a column that participates in an index (error 5074), so the
   index is dropped first; note that `MigrationsModelDiffer` yields the column
   operations of a table before its index operations.
2. `AlterColumn` on `PostCategory.Title`: `nvarchar(50) NULL` becomes
   `nvarchar(50) NOT NULL`, because `PostCategoryConfiguration` calls
   `.IsRequired()`. Rows that were written with a `NULL` title before this
   migration are set to an empty string first, otherwise the `ALTER` fails.
3. `CreateIndex` on `IX_PostCategory_ParentId_Title` with the filter
   `[ParentId] IS NOT NULL`. The `SqlServerIndexConvention` drops the
   `[Title] IS NOT NULL` part as soon as `Title` is no longer nullable.
4. Eight `CreateIndex` operations for the indexes that the
   `ForeignKeyIndexConvention` implies and that no configuration writes down:
   `IX_CompanyRolePermissions_PermissionId`, `IX_LoginLogs_UserId`,
   `IX_MenuItems_ParentId`, `IX_Pages_CreatorUserId`,
   `IX_Pages_PageCategoryId`, `IX_Permissions_ApplicationHandlerId`,
   `IX_UserCompanyMemberships_RoleId_TenantId` and `IX_Users_RoleId`. They are
   missing from the database as well, because `InitialCreate` was generated from
   the same model that did not know the convention.

`Down` reverses the steps.

The operations of the migration are not written down anywhere by hand:
`scripts/generate_migrations.py` computes them from the difference between the
model of the `InitialCreate` designer file and the model of the code base, so
that they can not drift apart from the snapshot.

## 8. The checks of this repository

| Check | Command | What it verifies |
| --- | --- | --- |
| The model of the code base | `python3 scripts/ef_model.py --repo-root .` | The tables, the columns, the types, the keys, the indexes and the foreign keys of the model |
| The generated migrations | `python3 scripts/generate_migrations.py --repo-root . --check` | The committed model snapshot and the files of the newest migration are up to date |
| The migration and the model | `python3 scripts/verify_migration_model.py --repo-root .` | The snapshot describes the model of the code base (the equivalent of `has-pending-model-changes`), the published migration matches its own designer file, the newest migration applies exactly the difference between the two, and the C# syntax of all generated files is valid |
| The model tests | `dotnet test` | The tables, the keys, the foreign keys, the indexes and the types of the model, and `Database.HasPendingModelChanges()` |
| The official check | `dotnet ef migrations has-pending-model-changes --project Infrastructure/Persistence/Infrastructure.Persistence.csproj --startup-project Server/Server.csproj` | The comparison that `MigrateAsync` makes at runtime. It throws `PendingModelChangesWarning` when the snapshot and the model differ. |

The last four checks also run in `.github/workflows/dotnet.yml`. The workflow
passes `--configuration Release --no-build` to `dotnet ef`, because `--no-build`
reuses the output of the build step and would otherwise look for a Debug build
that does not exist.

`scripts/verify_migration_model.py` needs `tree-sitter` and
`tree-sitter-c-sharp` for the C# syntax check; without them it reports that the
syntax was not validated and fails.

`scripts/generate_migrations.py` writes the model snapshot and the files of the
newest migration in the format of the EF Core generators. It exists because the
migrations of this repository were written without a .NET SDK. It is a
re-implementation of parts of EF Core and **not** a replacement for
`dotnet ef migrations add`: whenever a deviation between the two was found, the
model of the application won and the script was corrected. Replace it with
`dotnet ef migrations add` as soon as the SDK is available.

### The deviations that were found and corrected

The script is the reason why `/DatabaseSetup` failed with
`PendingModelChangesWarning`: the snapshot it had written described a model that
differs from the model of the code base.

| Deviation of the script | What EF Core 10.0.13 really does | Effect on `has-pending-model-changes` |
| --- | --- | --- |
| Only the indexes that a configuration declares with `.HasIndex(...)` were collected, so the eight indexes that the foreign keys imply were missing from the snapshot. | `ForeignKeyIndexConvention.CreateIndex` adds an index for every foreign key whose columns are not already the leading columns of a key or of another index (`AreIndexedBy`). No configuration ever writes those indexes down. | **Yes — this was the whole warning.** `MigrationsModelDiffer` reported exactly eight `CreateIndexOperation`s: `IX_CompanyRolePermissions_PermissionId`, `IX_LoginLogs_UserId`, `IX_MenuItems_ParentId`, `IX_Pages_CreatorUserId`, `IX_Pages_PageCategoryId`, `IX_Permissions_ApplicationHandlerId`, `IX_UserCompanyMemberships_RoleId_TenantId` and `IX_Users_RoleId`. |
| `.IsRequired()` without an argument was ignored, so `PostCategory.Title` was written as nullable although `PostCategoryConfiguration` requires it. | `PropertyBuilder.IsRequired(bool required = true)` defaults to `true`. | **Yes.** `MigrationsModelDiffer.ColumnStructureEquals` compares `IsNullable`, so an `AlterColumnOperation` is produced. |
| Because `Title` was nullable, the automatic filter of the unique index kept `[Title] IS NOT NULL`. | `SqlServerIndexConvention` recomputes the filter of a unique, non-clustered index when the nullability of one of its columns changes. | **Yes.** `IndexStructureEquals` compares `Filter`; an index whose filter differs is dropped and created again. |
| Only `.IsUnicode(false)` was written into the snapshot. | `CSharpSnapshotGenerator.GenerateFluentApiForIsUnicode` writes the annotation whenever it is present, `.IsUnicode(true)` included. | No. `IsUnicode` is compared while *matching* columns, but it is not part of the `AlterColumnOperation` trigger, because a real change of it always changes the store type (`varchar` ↔ `nvarchar`). |
| `.ValueGeneratedOnAdd()` was written for every `Guid` primary key. | `Seedwork.Entity.Id` carries `[DatabaseGenerated(DatabaseGeneratedOption.None)]`, which the `DatabaseGeneratedAttributeConvention` applies with `ConfigurationSource.DataAnnotation`; the `ValueGenerationConvention` uses `ConfigurationSource.Convention` and can not override it, so the value generation is `Never`. | No. `ColumnStructureEquals` does not compare `ValueGenerated`. |

The two rows in the middle are snapshot fidelity only: they do not produce a
migration operation, but they made the committed snapshot different from the
snapshot that `dotnet ef migrations add` would have written.

## `WidenUserPasswordHash` — Issue #30 (2026-10-19)

- `Up`: `Users.Password` `varchar(44)` → `varchar(255)` (`unicode: false`, nullable).
  No row is modified; an existing Base64 SHA-256 digest stays valid and is replaced by the
  sign-in flow after the next successful login.
- `Down`: returns the column to `varchar(44)`, which truncates an 84-character credential
  and makes it unusable. Give every account that already signed in with the new format a
  new credential before rolling back.
- Not applied to a SQL Server instance in this environment; `dotnet ef database update`
  (or `dotnet run --project Server -- --migrate`) must be run on a test database before
  deployment.

The files were produced by `scripts/generate_migrations.py`, because CI enforces that
script (`--check` and `verify_migration_model.py`). Three changes to the tooling were
needed and are part of this migration:

| Change | Why |
| --- | --- |
| `generate_migrations.py`: the generated migration is now described by `CURRENT_MIGRATION_*` and its operations are the difference between the **previous** migration and the model. | The script always rewrote `AlignSchemaWithModel`, which is published history. A new change has to land in a new migration, not in an applied one. |
| `generate_migrations.py`: `generate_delta_migration` / `generate_delta_designer` take the migration id, name, class and prelude as parameters. | The two functions were hard-wired to the delta migration. |
| `migration_model.py`: `_column_operations` compares the facets **by value** instead of by truthiness. | `bool("varchar(44)") == bool("varchar(255)")` is `True`, so a pure length change was invisible and the generator produced an empty migration. EF Core's `MigrationsModelDiffer.ColumnStructureEquals` compares the store type string, so the value comparison is the correct one. |
| `verify_migration_model.py`: the newest migration is verified against the designer of the migration **before it**. | It compared the newest migration with the difference from `InitialCreate`, which is only correct while there are two migrations. |

Checks that were run locally after the change: `generate_migrations.py --check`,
`verify_migration_model.py` (needs `tree-sitter` and `tree-sitter-c-sharp`) and
`dotnet ef migrations has-pending-model-changes` — all three pass.

## `AddCorporateGroups` — corporate groups (D-033, 2026-10-22)

Migration `20261022150943_AddCorporateGroups`, branch `feature/corporate-groups-consolidation`.
Tables, keys and rules: [`CORPORATE_GROUPS_DATA_MODEL.md`](CORPORATE_GROUPS_DATA_MODEL.md).

- **Additive only.** Up creates `CorporateGroups`, `CorporateGroupMembers`,
  `OwnershipRelationships`, `ConsolidationProfiles`, `ConsolidationRuns` and
  `ConsolidationRunCompanies` with their indexes, adds the unique constraint
  `AK_FiscalPeriods_Id_TenantId` to the existing `FiscalPeriods` table (always satisfied,
  because `Id` is the primary key; it builds one unique index), adds fifteen CHECK constraints (periods, percentages, distinct companies, currency code and the ranges of every enum column)
  to the new tables and inserts eight `PermissionDefinitions` rows with
  `IF NOT EXISTS (... WHERE [Code] = ...)`. No `DROP`, no `ALTER COLUMN`, no update of
  existing rows. Every foreign key is `ON DELETE NO ACTION`.
- **Down** first deletes only those eight catalog rows (by their fixed ids) that no company
  role uses, then drops the new tables and the unique constraint. A catalog row that an
  administrator assigned to a role, or created with the same code before the migration,
  is kept.
- **How the files were made.** The Python generator can not render `CreateTable`
  (`compute_operations` refuses added tables). The migration was therefore written with
  `dotnet ef migrations add AddCorporateGroups`, the hand-written SQL (`CURRENT_MIGRATION_EPILOGUE`
  and `CURRENT_MIGRATION_DOWN_PRELUDE` in `scripts/generate_migrations.py`) was added to it,
  and the designer file and the model snapshot were written by the generator. Changes to
  the tooling:

| Change | Why |
| --- | --- |
| `generate_migrations.py`: `CURRENT_MIGRATION_WRITTEN_BY_EF_TOOLS = True` — the generator still writes and byte-checks the designer file and the snapshot; for the migration itself `--check` verifies that every hand-written SQL statement is present. Set it back to `False` for the next migration that only alters columns/indexes. | A migration that adds tables can not be generated by the emulator. |
| `generate_migrations.py`: `CURRENT_MIGRATION_EPILOGUE` / `CURRENT_MIGRATION_DOWN_PRELUDE`. | SQL that is not part of the EF model (CHECK constraints, idempotent catalog rows) has to be written down, like the existing prelude. |
| `migration_model.py`: `compute_operations_with_added_tables`. | Computes the operations on the tables that already existed (including added alternate keys) and refuses dropped tables, removed keys and changed relationships of existing tables. |
| `verify_migration_model.py`: `verify_migration_with_added_tables`. | The new tables are verified against the designer file (columns, types, nullability, keys, alternate keys, indexes) and their foreign keys against the model; every other operation must be the computed difference. A mutation test (removed FK, removed `AddUniqueConstraint`, changed decimal type) was rejected by it. |
| `ef_model.py`: an explicit `HasColumnType(...)` wins over the CLR type mapping. | The emulator silently mapped `decimal(9,6)` to `decimal(18, 2)`. |

Checks run in this environment (.NET SDK 10.0.402, SQL Server 2022 container):
`generate_migrations.py --check`, `verify_migration_model.py` and
`dotnet ef migrations has-pending-model-changes` pass; `dotnet ef migrations script
WidenUserPasswordHash AddCorporateGroups` was reviewed; `scripts/apply_migrations_to_testdb.sh`
applied all migrations to a scratch database and the second run applied nothing;
`CorporateGroupSqlServerTests` upgrades a database that already holds companies, fiscal
periods, memberships and a catalog row with one of the new codes, checks the data is kept,
runs Down and Up again. **Not applied to any customer or production database.**


## 6. Data-only catalog migrations

A data-only migration still belongs to the versioned EF migration chain. For the initial Trade permission catalog, `20261031140000_SeedTradePermissionCatalog` adds rows to the existing `PermissionDefinitions` table without changing the EF model or creating a new table. Its `Up` and `Down` SQL are pinned in `scripts/generate_migrations.py` under `HAND_WRITTEN_SQL`; `generate_migrations.py --check` rejects unreviewed SQL or a mismatch in statement order. `verify_migration_model.py` verifies that the migration has no unreviewed schema operations and that its designer matches the current model.

The migration is additive and idempotent by permission Code. It never overwrites an existing catalog row or grants permissions to roles. `Down` deletes only the fixed IDs inserted by this migration and only when no `CompanyRolePermissions` row references them. This is a rollback safeguard, not permission to apply or roll back the migration on a customer database without an independently reviewed deployment plan.


### Data-only permission catalog migrations

A migration that only adds a PermissionDefinitions row does not change the EF model. Keep the last EF-generated designer and DatabaseContextModelSnapshot unchanged, advance DELTA_MIGRATION_* and CURRENT_MIGRATION_*, and pin the exact idempotent Up/Down SQL in HAND_WRITTEN_SQL. The migration class is handwritten; generate_migrations.py checks its SQL, while verify_migration_model.py and dotnet ef migrations has-pending-model-changes verify the unchanged target model. Down must delete only the exact seeded ID/code and only when no CompanyRolePermissions row references it.


### Data-only permission catalog migrations

A migration that only adds a PermissionDefinitions row does not change the EF model. Keep the last EF-generated designer and DatabaseContextModelSnapshot unchanged, advance DELTA_MIGRATION_* and CURRENT_MIGRATION_*, and pin the exact idempotent Up/Down SQL in HAND_WRITTEN_SQL. The migration class is handwritten; generate_migrations.py checks its SQL, while verify_migration_model.py and dotnet ef migrations has-pending-model-changes verify the unchanged target model. Down must delete only the exact seeded ID/code and only when no CompanyRolePermissions row references it.


## 7. SQL Server RowVersion برای گروه دسترسی و عضویت (Issue #496)

Migration 20261103160000_AddCompanyRoleMembershipRowVersions به‌صورت افزایشی ستون RowVersion از نوع SQL Server rowversion را به CompanyRoles و UserCompanyMemberships اضافه می‌کند. SQL Server برای ردیف‌های موجود نیز token تولید می‌کند؛ Migration هیچ داده‌ای را بازنویسی یا حذف نمی‌کند. Down فقط ستون‌های RowVersion را حذف می‌کند.

مدل EF این دو property را با IsRowVersion پیکربندی می‌کند تا UPDATE/DELETE با مقدار اصلی token شرطی باشد و DbUpdateConcurrencyException تولید شود. endpointهای ویرایش نقش، انتساب تکی عضو و انتقال گروهی اعضا این exception را به 409 تبدیل می‌کنند. انتقال گروهی و Audit آن در یک SaveChanges باقی می‌مانند تا تعارض، تمام batch و رویدادهای Audit همان درخواست را rollback کند.

Guardهای scripts/migration_model.py و scripts/verify_migration_model.py باید facet مربوط به RowVersion و پارامتر rowVersion:true در AddColumn را مقایسه کنند؛ هر دو تست tooling در scripts/tests/test_migration_tooling.py پوشش داده شده‌اند. تست SQL Server در CompanyRoleMembersSqlServerTests ابتدا داده موجود می‌سازد، Migration را Down/Up می‌کند، tokenهای 8 بایتی و یکتا را بررسی می‌کند و سپس رقابت writerها را در سه endpoint آزمایش می‌کند.

این Migration هنوز فقط در PR است و تا سبز شدن CI و تأیید SQL Server integration test، وضعیت آن Verified یا آماده استقرار محسوب نمی‌شود.

## `AddFiscalPeriodGuards` — محافظ دورهٔ مالی (D-176، 2026-12-27)

Migration `20261227190518_AddFiscalPeriodGuards` سه ردیف مجوز `fiscal.periods.*` و یازده Trigger می‌سازد و هیچ جدول یا ستونی را تغییر نمی‌دهد. Triggerها در Configurationها با `HasTrigger` اعلام شده‌اند (برای این‌که EF از `OUTPUT` بدون `INTO` استفاده نکند) و SQL آن‌ها در `HAND_WRITTEN_SQL` ثبت است؛ `generate_migrations.py --check` برابری Triggerهای اعلام‌شده و ساخته‌شده را بررسی می‌کند.

- اثر بر دادهٔ موجود: ندارد. از این پس هر تغییر در تنظیمات و ویژگی‌های کدگذاری و نسخه، یادداشت، پیام، پیوست و بارگذاریِ واحد سنجشِ دورهٔ بسته (مراکز و انبارها هنوز دوره‌ای نیستند و Trigger ندارند)، حتی با SQL مستقیم، رد می‌شود و تغییر `FiscalPeriods.Status` بدون قفل Exclusive ممکن نیست.
- اصلاح دستی پایگاه داده: اسکریپت اصلاحی باید درون تراکنش، ابتدا قفل شرکت و سپس قفل دوره را Exclusive بگیرد.
- اعمال و بازگشت فقط در پنجرهٔ توقف: نسخهٔ قدیمی برنامه Trigger را نمی‌شناسد و با `OUTPUT` بدون `INTO` می‌نویسد که SQL Server آن را روی جدول دارای Trigger رد می‌کند (خطای ۳۳۴). پس هنگام اعمال، نمونهٔ قدیمی نباید در حال سرویس باشد.
- بازگشت: برنامه متوقف شود، **ابتدا `Down`** و سپس نسخهٔ قبلی برنامه اجرا شود. `Down` (حذف Triggerها، و حذف مجوزهای fiscal.periods فقط اگر به هیچ نقشی اعطا نشده باشند). پیش از اعمال پشتیبان بگیرید.
- رخدادهای حسابرسی پس از بازگشت: `FiscalPeriodCreated`، `FiscalPeriodClosed` و ردیف‌های `FiscalPeriods` در `SecurityAuditEvents` (گزارش عمومی امنیت) هستند و `Down` آن‌ها را **حذف نمی‌کند**؛ پس از بازگشت هم در گزارش ممیزی می‌مانند، ولی صفحهٔ «سال‌های مالی» در نسخهٔ قدیمی وجود ندارد و مجوزهای `fiscal.periods.*` (اگر به نقشی داده نشده باشند) حذف می‌شوند؛ با حذف مجوزها، دسترسی به آن صفحه در نسخهٔ تازه هم بسته می‌شود. رخدادها با `EntityId` و `DetailsJson` (عنوان، تاریخ شروع و پایان، و دورهٔ مبدأ) کامل‌اند، پس دفتر ممیزی با بازگشت از دست نمی‌رود؛ فقط گزارش اختصاصی «سال مالی» تا اعمال دوبارهٔ Migration در دسترس نیست.
- مالکیت (TenantId): Trigger جدول `FiscalPeriods` تغییر `TenantId` را مثل `CompanyId` و وضعیت و تاریخ‌ها قفل‌دار می‌کند، با یک استثنا: پر کردن `TenantId` از `NULL` به همان Tenant شرکت (مسیر Backfill مانیفست D-092) بدون قفل مجاز است تا Backfill از کار نیفتد؛ هر مقدار دیگر، حتی `NULL` کردنِ مقدار موجود، قفل Exclusive می‌خواهد (خطای ۵۱۴۱۳).

## `ReuseRemovedUnitCodes` — استفادهٔ دوباره از کد واحد حذف‌شده (2026-12-28)
- فقط ایندکس یکتای `(CompanyId, FiscalPeriodId, Code)` در `UnitOfMeasureVersions` فیلتر `[IsRemoved] = 0` می‌گیرد.
- بازگشت (`Down`) اگر کدی پس از حذف دوباره استفاده شده باشد شکست می‌خورد، چون ایندکس بدون فیلتر تکراری را نمی‌پذیرد؛ پیش از بازگشت باید تعیین تکلیف شود.
