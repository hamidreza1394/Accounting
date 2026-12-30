#!/usr/bin/env python3
"""Generates the EF Core migration, its designer file and the model snapshot.

The generator works on the model that ``scripts/ef_model.py`` extracts from the
domain model, the entity configurations and the ``DatabaseContext``. The output
follows the code shape of the EF Core 10 generators
(``CSharpMigrationsGenerator``, ``CSharpSnapshotGenerator`` and
``CSharpMigrationOperationGenerator``).

It writes the model snapshot and the files of the newest migration. The files of the
published ``InitialCreate`` migration are historical and are never rewritten, exactly
like EF Core leaves an applied migration alone.

Usage:
    python3 scripts/generate_migrations.py --repo-root . [--check]

``--check`` only verifies that the committed files are up to date. When it reports that
the model snapshot is out of date, the model has changed and the most recent migration
has to describe that change. Add the new migration to this script (a new pair of
``CURRENT_MIGRATION_*`` constants) and let it regenerate the files; with a .NET SDK
available you can also verify the result with ``dotnet ef migrations
has-pending-model-changes``.
"""

from __future__ import annotations

import argparse
import difflib
import re
import os
import sys
from typing import Any

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import migration_model as mm  # noqa: E402
from ef_model import ModelExtractionError, derive_model  # noqa: E402
from migration_model import MigrationModelError, value_generated_on_add  # noqa: E402

MIGRATION_ID = "20251017120000"
MIGRATION_NAME = "InitialCreate"
MIGRATION_CLASS = "InitialCreate"
MIGRATION_NAMESPACE = "Data.Migrations"
CONTEXT_TYPE = "Data.DatabaseContext"
SNAPSHOT_CLASS = "DatabaseContextModelSnapshot"
MIGRATIONS_DIRECTORY = os.path.join("Infrastructure", "Persistence", "Migrations")

# The migration that came before the current one. It is published history: it describes
# the schema as it was when it was applied and it is never rewritten, exactly like
# 'InitialCreate'. Its designer file is the starting point of the difference that the
# current migration has to apply. ('AlignSchemaWithModel' and 'WidenUserPasswordHash'
# are published history as well.)
DELTA_MIGRATION_ID = "20261230093612"
DELTA_MIGRATION_NAME = "AddInventoryGoodsGroups"

# The most recent migration. Its operations are computed from the difference between
# the model of the migration before it (DELTA_MIGRATION_*) and the model of the code
# base, so the files can not drift apart from the snapshot. DELTA_MIGRATION_* is
# published history and is never rewritten, exactly like 'InitialCreate'.
CURRENT_MIGRATION_ID = "20261230152644"
CURRENT_MIGRATION_NAME = "AddInventoryBarcodePatterns"
CURRENT_MIGRATION_CLASS = "AddInventoryBarcodePatterns"

# The target model artifacts use EF Core's generated snapshot format because SQL Server
# rowversion metadata is provider-specific. Keep them stable; verify_migration_model.py
# checks the full migration chain and the runtime model, including the rowversion facet.
CURRENT_MIGRATION_WRITTEN_BY_EF_TOOLS = True

# Statements that have to run before the structural operations of the current
# migration. A human decision, therefore written down instead of computed.
CURRENT_MIGRATION_PRELUDE: list[str] = []

# The permission catalog entries of the corporate group model (D-034): (id, code, name).
# Fixed identifiers, inserted only when the code does not exist yet, so the statement is
# idempotent and never overwrites a row that an administrator already has.
CORPORATE_GROUP_PERMISSIONS: list[tuple[str, str, str]] = [
    ("0b6d2f3e-5d0a-4c1e-9a51-2c7c0e3f1a01", "corporate-groups.view", "مشاهده گروه شرکتی"),
    ("0b6d2f3e-5d0a-4c1e-9a51-2c7c0e3f1a02", "corporate-groups.manage", "مدیریت گروه شرکتی و پروفایل تلفیق"),
    ("0b6d2f3e-5d0a-4c1e-9a51-2c7c0e3f1a03", "corporate-groups.members.manage", "مدیریت عضویت شرکت در گروه"),
    ("0b6d2f3e-5d0a-4c1e-9a51-2c7c0e3f1a04", "corporate-groups.ownership.manage", "ثبت روابط مالکیت و کنترل"),
    ("0b6d2f3e-5d0a-4c1e-9a51-2c7c0e3f1a05", "reporting.group-aggregate.view", "اجرای گزارش تجمیعی گروه"),
    ("0b6d2f3e-5d0a-4c1e-9a51-2c7c0e3f1a06", "reporting.group-consolidated.run", "اجرای گزارش تلفیقی گروه"),
    ("0b6d2f3e-5d0a-4c1e-9a51-2c7c0e3f1a07", "consolidation.adjustments.approve", "تأیید تعدیلات تلفیقی"),
    ("0b6d2f3e-5d0a-4c1e-9a51-2c7c0e3f1a08", "reporting.group.export", "دریافت خروجی گزارش گروه"),
]

# Statements that run after the structural operations of 'AddCorporateGroups', in Up.
# A human decision, therefore written down instead of computed, like the prelude: the
# CHECK constraints of the new tables (not part of the model that the guards know) and
# the idempotent permission catalog rows.
ADD_CORPORATE_GROUPS_EPILOGUE: list[str] = [
    "ALTER TABLE [CorporateGroupMembers] ADD CONSTRAINT [CK_CorporateGroupMembers_ValidPeriod] CHECK ([ValidTo] IS NULL OR [ValidTo] >= [ValidFrom]);",
    "ALTER TABLE [CorporateGroupMembers] ADD CONSTRAINT [CK_CorporateGroupMembers_MemberRole] CHECK ([MemberRole] BETWEEN 1 AND 5);",
    "ALTER TABLE [OwnershipRelationships] ADD CONSTRAINT [CK_OwnershipRelationships_DistinctCompanies] CHECK ([ParentCompanyId] <> [SubsidiaryCompanyId]);",
    "ALTER TABLE [OwnershipRelationships] ADD CONSTRAINT [CK_OwnershipRelationships_OwnershipPercentage] CHECK ([OwnershipPercentage] >= 0 AND [OwnershipPercentage] <= 100);",
    "ALTER TABLE [OwnershipRelationships] ADD CONSTRAINT [CK_OwnershipRelationships_VotingPercentage] CHECK ([VotingPercentage] >= 0 AND [VotingPercentage] <= 100);",
    "ALTER TABLE [OwnershipRelationships] ADD CONSTRAINT [CK_OwnershipRelationships_ControlBasis] CHECK ([ControlBasis] BETWEEN 1 AND 4);",
    "ALTER TABLE [OwnershipRelationships] ADD CONSTRAINT [CK_OwnershipRelationships_ValidPeriod] CHECK ([ValidTo] IS NULL OR [ValidTo] >= [ValidFrom]);",
    "ALTER TABLE [ConsolidationProfiles] ADD CONSTRAINT [CK_ConsolidationProfiles_ReportingCurrencyCode] CHECK (LEN([ReportingCurrencyCode]) = 3 AND [ReportingCurrencyCode] COLLATE Latin1_General_BIN NOT LIKE '%[^A-Z]%');",
    "ALTER TABLE [ConsolidationRuns] ADD CONSTRAINT [CK_ConsolidationRuns_Period] CHECK ([PeriodEnd] >= [PeriodStart]);",
    "ALTER TABLE [ConsolidationRuns] ADD CONSTRAINT [CK_ConsolidationRuns_ProfileOfConsolidated] CHECK ([Kind] <> 2 OR [ConsolidationProfileId] IS NOT NULL);",
    "ALTER TABLE [ConsolidationRuns] ADD CONSTRAINT [CK_ConsolidationRuns_Kind] CHECK ([Kind] BETWEEN 1 AND 2);",
    "ALTER TABLE [ConsolidationRuns] ADD CONSTRAINT [CK_ConsolidationRuns_Status] CHECK ([Status] BETWEEN 1 AND 5);",
    "ALTER TABLE [ConsolidationProfiles] ADD CONSTRAINT [CK_ConsolidationProfiles_AccountingFramework] CHECK ([AccountingFramework] BETWEEN 1 AND 2);",
    "ALTER TABLE [ConsolidationProfiles] ADD CONSTRAINT [CK_ConsolidationProfiles_FiscalPeriodMappingPolicy] CHECK ([FiscalPeriodMappingPolicy] = 1);",
    "ALTER TABLE [ConsolidationRunCompanies] ADD CONSTRAINT [CK_ConsolidationRunCompanies_MemberRole] CHECK ([MemberRole] BETWEEN 1 AND 5);",
] + [
    (
        f"IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = '{code}') "
        f"INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) "
        f"VALUES ('{identifier}', '{code}', N'{name}', NULL, 10000, SYSDATETIME());"
    )
    for identifier, code, name in CORPORATE_GROUP_PERMISSIONS
]

# Statements that run first in Down. Only the catalog rows that no role uses are removed;
# a row that an administrator assigned to a role stays (its data is not ours to drop).
ADD_CORPORATE_GROUPS_DOWN_PRELUDE: list[str] = [
    "DELETE FROM [PermissionDefinitions] WHERE [Id] IN ("
    + ", ".join(f"'{identifier}'" for identifier, _, _ in CORPORATE_GROUP_PERMISSIONS)
    + ") AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);",
]

# The company-scoped role-administration and group-directory permission catalog rows
# (D-071): fixed identifiers, inserted only when the code does not exist yet, so the
# statement is idempotent and never overwrites a row that an administrator already has.
COMPANY_ROLE_ADMINISTRATION_PERMISSIONS: list[tuple[str, str, str]] = [
    ("f47a2026-1104-4d00-8000-000000000001", "roles.view", "مشاهده گروه‌های دسترسی شرکت"),
    ("f47a2026-1104-4d00-8000-000000000002", "roles.create", "ایجاد گروه دسترسی در شرکت"),
    ("f47a2026-1104-4d00-8000-000000000003", "roles.update", "ویرایش گروه دسترسی شرکت"),
    ("f47a2026-1104-4d00-8000-000000000004", "roles.assign", "تخصیص نقش به اعضای شرکت"),
    ("f47a2026-1104-4d00-8000-000000000005", "corporate-groups.directory.view", "مشاهده دفترچه کاربران هم‌گروه"),
]

COMPANY_ROLE_ADMINISTRATION_DESCRIPTIONS: dict[str, str] = {
    "roles.view": "اجازه مشاهده گروه‌های دسترسی، مجوزها و اعضای همان شرکت؛ بدون دسترسی به شرکت‌های دیگر.",
    "roles.create": "اجازه ایجاد گروه دسترسی جدید در همان شرکت؛ فقط با مجوزهایی که خود کاربر حق واگذاری آن‌ها را دارد (سقف تفویض).",
    "roles.update": "اجازه ویرایش عنوان، وضعیت و مجوزهای گروه‌های دسترسی همان شرکت؛ فقط با مجوزهایی که خود کاربر حق واگذاری آن‌ها را دارد (سقف تفویض).",
    "roles.assign": "اجازه تخصیص و انتقال نقش اعضای فعال همان شرکت؛ فقط با گروه‌هایی که مجوزهای آن‌ها در سقف تفویض کاربر است.",
    "corporate-groups.directory.view": "اجازه مشاهده فهرست فقط-خواندنی و محدود کاربران شرکت‌های عضو همان گروه شرکتی؛ بدون اطلاعات تماس، نقش، مجوز یا داده امنیتی.",
}


def _seed_permission_statements() -> list[str]:
    return [
        (
            f"IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = '{code}') "
            f"INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) "
            f"VALUES ('{identifier}', '{code}', N'{name}', N'{COMPANY_ROLE_ADMINISTRATION_DESCRIPTIONS[code]}', {21001 + index}, SYSDATETIME());"
        )
        for index, (identifier, code, name) in enumerate(COMPANY_ROLE_ADMINISTRATION_PERMISSIONS, start=1)
    ]


def _unseed_permission_statements() -> list[str]:
    return [
        (
            f"DELETE FROM [PermissionDefinitions] WHERE [Id] = '{identifier}' AND [Code] = '{code}' "
            f"AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);"
        )
        for identifier, code, _ in COMPANY_ROLE_ADMINISTRATION_PERMISSIONS
    ]


# The company-scoped HR permission catalog rows (S2, D-072): fixed identifiers, inserted
# only when the code does not exist yet, so the statement is idempotent and never
# overwrites a row that an administrator already has. No role receives these codes
# automatically; granting runs through CompanyRolePermissions and the delegation ceiling.
HR_ORGANIZATIONAL_STRUCTURE_PERMISSIONS: list[tuple[str, str, str]] = [
    ("f47a2026-1105-4d00-8000-000000000001", "hr.employees.list", "فهرست کارکنان شرکت"),
    ("f47a2026-1105-4d00-8000-000000000002", "hr.employees.view", "مشاهده جزئیات کارمند"),
    ("f47a2026-1105-4d00-8000-000000000003", "hr.employees.create", "ثبت کارمند جدید"),
    ("f47a2026-1105-4d00-8000-000000000004", "hr.employees.update", "ویرایش و خاتمه همکاری کارمند"),
    ("f47a2026-1105-4d00-8000-000000000005", "hr.employees.user-link.manage", "اتصال کارمند به حساب کاربری"),
    ("f47a2026-1105-4d00-8000-000000000006", "hr.organizational-units.list", "مشاهده واحدهای سازمانی"),
    ("f47a2026-1105-4d00-8000-000000000007", "hr.organizational-units.create", "ایجاد واحد سازمانی"),
    ("f47a2026-1105-4d00-8000-000000000008", "hr.organizational-units.update", "ویرایش و غیرفعال‌سازی واحد سازمانی"),
    ("f47a2026-1105-4d00-8000-000000000009", "hr.positions.list", "مشاهده سمت‌های سازمانی"),
    ("f47a2026-1105-4d00-8000-000000000010", "hr.positions.create", "ایجاد سمت سازمانی"),
    ("f47a2026-1105-4d00-8000-000000000011", "hr.positions.update", "ویرایش و غیرفعال‌سازی سمت سازمانی"),
    ("f47a2026-1105-4d00-8000-000000000012", "hr.assignments.manage", "مدیریت انتساب سازمانی"),
]

HR_ORGANIZATIONAL_STRUCTURE_DESCRIPTIONS: dict[str, str] = {
    "hr.employees.list": "اجازه مشاهده فهرست کارکنان همان شرکت؛ بدون داده تماس، نقش، مجوز یا داده امنیتی کاربران.",
    "hr.employees.view": "اجازه مشاهده جزئیات یک کارمند و انتساب سازمانی او در همان شرکت.",
    "hr.employees.create": "اجازه ثبت رکورد پرسنلی جدید در همان شرکت؛ کارمند می‌تواند بدون حساب ورود ثبت شود و هیچ مجوزی ایجاد نمی‌کند.",
    "hr.employees.update": "اجازه ویرایش اطلاعات پایه و وضعیت اشتغال کارمندان همان شرکت؛ خاتمه همکاری عضویت یا نشست کاربر را ابطال نمی‌کند.",
    "hr.employees.user-link.manage": "اجازه اتصال یا جداسازی کارمند به عضویت فعال همان شرکت؛ این اتصال هیچ مجوز یا عضویت جدیدی ایجاد نمی‌کند.",
    "hr.organizational-units.list": "اجازه مشاهده فهرست و درخت واحدهای سازمانی همان شرکت.",
    "hr.organizational-units.create": "اجازه ایجاد واحد سازمانی در همان شرکت؛ واحد والد باید متعلق به همان شرکت باشد.",
    "hr.organizational-units.update": "اجازه ویرایش یا غیرفعال‌سازی واحدهای همان شرکت؛ واحد دارای فرزند یا انتساب فعال غیرفعال نمی‌شود.",
    "hr.positions.list": "اجازه مشاهده فهرست سمت‌های سازمانی همان شرکت.",
    "hr.positions.create": "اجازه ایجاد سمت سازمانی در همان شرکت؛ سمت هیچ مجوزی ایجاد نمی‌کند.",
    "hr.positions.update": "اجازه ویرایش یا غیرفعال‌سازی سمت‌های همان شرکت؛ سمت دارای انتساب فعال غیرفعال نمی‌شود.",
    "hr.assignments.manage": "اجازه شروع، پایان و تغییر انتساب کارمندان به واحد، سمت و مدیر در همان شرکت؛ انتساب هیچ مجوز عملیاتی ایجاد نمی‌کند.",
}


def _seed_hr_permission_statements() -> list[str]:
    return [
        (
            f"IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = '{code}') "
            f"INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) "
            f"VALUES ('{identifier}', '{code}', N'{name}', N'{HR_ORGANIZATIONAL_STRUCTURE_DESCRIPTIONS[code]}', {22001 + index}, SYSDATETIME());"
        )
        for index, (identifier, code, name) in enumerate(HR_ORGANIZATIONAL_STRUCTURE_PERMISSIONS, start=0)
    ]


def _unseed_hr_permission_statements() -> list[str]:
    identifiers = ", ".join(f"'{identifier}'" for identifier, _, _ in HR_ORGANIZATIONAL_STRUCTURE_PERMISSIONS)
    return [
        (
            f"DELETE FROM [PermissionDefinitions] WHERE [Id] IN ({identifiers}) "
            f"AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);"
        )
    ]


# The reviewed CHECK constraints of the HR tables (D-072): the employment/assignment state
# machines and the effective windows that the model guards know only at the application
# layer. A human decision, therefore written down instead of computed.
HR_ORGANIZATIONAL_STRUCTURE_CONSTRAINTS: list[str] = [
    "ALTER TABLE [CompanyOrganizationalUnits] ADD CONSTRAINT [CK_CompanyOrganizationalUnits_Period] CHECK ([ValidToUtc] IS NULL OR [ValidFromUtc] IS NULL OR [ValidToUtc] >= [ValidFromUtc]);",
    "ALTER TABLE [CompanyEmployees] ADD CONSTRAINT [CK_CompanyEmployees_EmploymentStatus] CHECK ([EmploymentStatus] BETWEEN 1 AND 3);",
    "ALTER TABLE [CompanyEmployees] ADD CONSTRAINT [CK_CompanyEmployees_Termination] CHECK (([EmploymentStatus] = 3 AND [TerminatedOnUtc] IS NOT NULL) OR ([EmploymentStatus] <> 3 AND [TerminatedOnUtc] IS NULL));",
    "ALTER TABLE [CompanyEmployeeAssignments] ADD CONSTRAINT [CK_CompanyEmployeeAssignments_Status] CHECK ([Status] BETWEEN 1 AND 2);",
    "ALTER TABLE [CompanyEmployeeAssignments] ADD CONSTRAINT [CK_CompanyEmployeeAssignments_Period] CHECK ([EndOnUtc] IS NULL OR [EndOnUtc] >= [StartOnUtc]);",
    "ALTER TABLE [CompanyEmployeeAssignments] ADD CONSTRAINT [CK_CompanyEmployeeAssignments_SelfManager] CHECK ([ManagerEmployeeId] IS NULL OR [ManagerEmployeeId] <> [EmployeeId]);",
]


# The hand-written SQL belongs to one migration. It is keyed by the migration id, so it can
# never be emitted into the next migration when the CURRENT_MIGRATION_* constants move on.
#
# Every migration of the directory is checked against this registry by '--check': a
# migration that is not listed must contain no raw SQL at all (fail-closed), and a listed one
# must contain exactly the listed statements. 'AlignSchemaWithModel' is pinned as it was
# published: it repairs NULL titles before the column becomes NOT NULL.
HAND_WRITTEN_SQL: dict[str, tuple[list[str], list[str]]] = {
    # AddWarehousePeriodSettings: the guard of the four warehouse period tables and the move of current values.
    "20261229095353": (
        [
            "EXEC(N'CREATE TRIGGER [TR_WarehousePeriodSettings_Guard] ON [WarehousePeriodSettings] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF UPDATE([Id]) AND EXISTS (SELECT 1 FROM deleted) THROW 51414, ''A row cannot move to another fiscal period.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[FiscalPeriodId] <> d.[FiscalPeriodId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT [FiscalPeriodId] FROM inserted UNION SELECT [FiscalPeriodId] FROM deleted; DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN [Warehouses] AS w ON w.[Id] = i.[WarehouseId] WHERE w.[TenantId] <> i.[TenantId] OR w.[CompanyId] <> i.[CompanyId]) THROW 51415, ''The row does not belong to the owner of its record.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN [InventoryWarehouseTypes] AS t ON t.[Id] = i.[CustomTypeId] WHERE t.[TenantId] <> i.[TenantId] OR t.[CompanyId] <> i.[CompanyId]) THROW 51415, ''The row does not belong to the owner of its record.'', 1; END');",
            "EXEC(N'CREATE TRIGGER [TR_WarehouseCenterPeriodAssignments_Guard] ON [WarehouseCenterPeriodAssignments] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF UPDATE([Id]) AND EXISTS (SELECT 1 FROM deleted) THROW 51414, ''A row cannot move to another fiscal period.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[FiscalPeriodId] <> d.[FiscalPeriodId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT [FiscalPeriodId] FROM inserted UNION SELECT [FiscalPeriodId] FROM deleted; DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN [Warehouses] AS w ON w.[Id] = i.[WarehouseId] WHERE w.[TenantId] <> i.[TenantId] OR w.[CompanyId] <> i.[CompanyId]) THROW 51415, ''The row does not belong to the owner of its record.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN [StorageCenters] AS c ON c.[Id] = i.[StorageCenterId] WHERE c.[TenantId] <> i.[TenantId] OR c.[CompanyId] <> i.[CompanyId]) THROW 51415, ''The row does not belong to the owner of its record.'', 1; END');",
            "EXEC(N'CREATE TRIGGER [TR_WarehouseItemPeriodSettings_Guard] ON [WarehouseItemPeriodSettings] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF UPDATE([Id]) AND EXISTS (SELECT 1 FROM deleted) THROW 51414, ''A row cannot move to another fiscal period.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[FiscalPeriodId] <> d.[FiscalPeriodId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT [FiscalPeriodId] FROM inserted UNION SELECT [FiscalPeriodId] FROM deleted; DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN [Warehouses] AS w ON w.[Id] = i.[WarehouseId] WHERE w.[TenantId] <> i.[TenantId] OR w.[CompanyId] <> i.[CompanyId]) THROW 51415, ''The row does not belong to the owner of its record.'', 1; END');",
            "EXEC(N'CREATE TRIGGER [TR_StorageCenterDockWarehousePeriodLinks_Guard] ON [StorageCenterDockWarehousePeriodLinks] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF UPDATE([Id]) AND EXISTS (SELECT 1 FROM deleted) THROW 51414, ''A row cannot move to another fiscal period.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[FiscalPeriodId] <> d.[FiscalPeriodId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT [FiscalPeriodId] FROM inserted UNION SELECT [FiscalPeriodId] FROM deleted; DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN [Warehouses] AS w ON w.[Id] = i.[WarehouseId] WHERE w.[TenantId] <> i.[TenantId] OR w.[CompanyId] <> i.[CompanyId]) THROW 51415, ''The row does not belong to the owner of its record.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN [StorageCenterDocks] AS d ON d.[Id] = i.[DockId] WHERE d.[TenantId] <> i.[TenantId] OR d.[CompanyId] <> i.[CompanyId] OR d.[CenterId] <> i.[StorageCenterId]) THROW 51415, ''The row does not belong to the owner of its record.'', 1; END');",
            "INSERT INTO [WarehousePeriodSettings] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [WarehouseId], [Code], [Name], [NormalizedName], [Status], [StatusReason], [Type], [CustomTypeId], [CustomTypeTitle], [StockControl], [NegativeStock], [BlocksSales], [TafsiliCode], [TafsiliTitle], [IsRemoved], [CreatedAtUtc], [CreatedByUserId], [UpdatedAtUtc], [UpdatedByUserId], [Ordering], [InsertDateTime]) SELECT NEWID(), w.[TenantId], w.[CompanyId], p.[Id], w.[Id], w.[Code], w.[Name], w.[NormalizedName], w.[Status], w.[StatusReason], w.[Type], w.[CustomTypeId], COALESCE(t.[Name], ''), w.[StockControl], w.[NegativeStock], w.[BlocksSales], w.[TafsiliCode], w.[TafsiliTitle], 0, w.[CreatedAtUtc], w.[CreatedByUserId], w.[UpdatedAtUtc], w.[UpdatedByUserId], w.[Ordering], SYSDATETIME() FROM [Warehouses] AS w CROSS APPLY (SELECT TOP (1) f.[Id] FROM [FiscalPeriods] AS f WHERE f.[CompanyId] = w.[CompanyId] AND f.[Status] = 1 ORDER BY f.[StartDate] DESC, f.[EndDate] DESC, f.[Id] DESC) AS p LEFT JOIN [InventoryWarehouseTypes] AS t ON t.[Id] = w.[CustomTypeId] AND t.[CompanyId] = w.[CompanyId] WHERE NOT EXISTS (SELECT 1 FROM [WarehousePeriodSettings] AS s WHERE s.[WarehouseId] = w.[Id]);",
            "INSERT INTO [StorageCenterPeriodSettings] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [StorageCenterId], [Code], [Name], [NormalizedName], [Status], [StatusReason], [RegionId], [RegionTitle], [KeeperName], [Phone], [PostalCode], [Address], [TafsiliCode], [TafsiliTitle], [TafsiliSecondTitle], [TafsiliClassification], [TafsiliParentCode], [TafsiliCurrency], [IsRemoved], [CreatedAtUtc], [CreatedByUserId], [UpdatedAtUtc], [UpdatedByUserId], [Ordering], [InsertDateTime]) SELECT NEWID(), c.[TenantId], c.[CompanyId], p.[Id], c.[Id], c.[Code], c.[Name], c.[NormalizedName], c.[Status], c.[StatusReason], c.[RegionId], COALESCE(r.[Name], ''), c.[KeeperName], c.[Phone], c.[PostalCode], c.[Address], c.[TafsiliCode], c.[TafsiliTitle], c.[TafsiliSecondTitle], c.[TafsiliClassification], c.[TafsiliParentCode], c.[TafsiliCurrency], 0, c.[CreatedAtUtc], c.[CreatedByUserId], c.[UpdatedAtUtc], c.[UpdatedByUserId], c.[Ordering], SYSDATETIME() FROM [StorageCenters] AS c CROSS APPLY (SELECT TOP (1) f.[Id] FROM [FiscalPeriods] AS f WHERE f.[CompanyId] = c.[CompanyId] AND f.[Status] = 1 ORDER BY f.[StartDate] DESC, f.[EndDate] DESC, f.[Id] DESC) AS p LEFT JOIN [InventoryRegions] AS r ON r.[Id] = c.[RegionId] AND r.[CompanyId] = c.[CompanyId] WHERE NOT EXISTS (SELECT 1 FROM [StorageCenterPeriodSettings] AS s WHERE s.[StorageCenterId] = c.[Id]);",
            "INSERT INTO [StorageCenterDockPeriodSettings] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [StorageCenterId], [DockId], [Name], [IsActive], [IsDefault], [IsRemoved], [CreatedAtUtc], [CreatedByUserId], [UpdatedAtUtc], [UpdatedByUserId], [Ordering], [InsertDateTime]) SELECT NEWID(), d.[TenantId], d.[CompanyId], s.[FiscalPeriodId], d.[CenterId], d.[Id], d.[Name], d.[IsActive], d.[IsDefault], 0, s.[CreatedAtUtc], s.[CreatedByUserId], s.[UpdatedAtUtc], s.[UpdatedByUserId], d.[Ordering], SYSDATETIME() FROM [StorageCenterDocks] AS d INNER JOIN [StorageCenterPeriodSettings] AS s ON s.[StorageCenterId] = d.[CenterId] AND s.[CompanyId] = d.[CompanyId] INNER JOIN [FiscalPeriods] AS f ON f.[Id] = s.[FiscalPeriodId] AND f.[Status] = 1 WHERE NOT EXISTS (SELECT 1 FROM [StorageCenterDockPeriodSettings] AS x WHERE x.[DockId] = d.[Id]) AND (SELECT COUNT(*) FROM [StorageCenterPeriodSettings] AS n WHERE n.[StorageCenterId] = d.[CenterId]) = 1;",
            "DECLARE @Copied TABLE ([StorageCenterId] uniqueidentifier NOT NULL, [FiscalPeriodId] uniqueidentifier NOT NULL, [SourcePeriodId] uniqueidentifier NOT NULL); INSERT INTO @Copied SELECT c.[Id], p.[Id], e.[FiscalPeriodId] FROM [StorageCenters] AS c CROSS APPLY (SELECT TOP (1) f.[Id], f.[StartDate] FROM [FiscalPeriods] AS f WHERE f.[CompanyId] = c.[CompanyId] AND f.[Status] = 1 ORDER BY f.[StartDate] DESC, f.[EndDate] DESC, f.[Id] DESC) AS p CROSS APPLY (SELECT TOP (1) s.[FiscalPeriodId], s.[IsRemoved] FROM [StorageCenterPeriodSettings] AS s INNER JOIN [FiscalPeriods] AS y ON y.[Id] = s.[FiscalPeriodId] WHERE s.[StorageCenterId] = c.[Id] AND y.[StartDate] < p.[StartDate] ORDER BY y.[StartDate] DESC, y.[Id] DESC) AS e WHERE e.[IsRemoved] = 0 AND EXISTS (SELECT 1 FROM [Warehouses] AS w WHERE w.[StorageCenterId] = c.[Id]) AND NOT EXISTS (SELECT 1 FROM [StorageCenterPeriodSettings] AS n WHERE n.[StorageCenterId] = c.[Id] AND n.[FiscalPeriodId] = p.[Id]); INSERT INTO [StorageCenterPeriodSettings] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [StorageCenterId], [Code], [Name], [NormalizedName], [Status], [StatusReason], [RegionId], [RegionTitle], [KeeperName], [Phone], [PostalCode], [Address], [TafsiliCode], [TafsiliTitle], [TafsiliSecondTitle], [TafsiliClassification], [TafsiliParentCode], [TafsiliCurrency], [IsRemoved], [CreatedAtUtc], [CreatedByUserId], [UpdatedAtUtc], [UpdatedByUserId], [Ordering], [InsertDateTime]) SELECT NEWID(), e.[TenantId], e.[CompanyId], p.[Id], e.[StorageCenterId], e.[Code], e.[Name], e.[NormalizedName], e.[Status], e.[StatusReason], e.[RegionId], e.[RegionTitle], e.[KeeperName], e.[Phone], e.[PostalCode], e.[Address], e.[TafsiliCode], e.[TafsiliTitle], e.[TafsiliSecondTitle], e.[TafsiliClassification], e.[TafsiliParentCode], e.[TafsiliCurrency], e.[IsRemoved], e.[CreatedAtUtc], e.[CreatedByUserId], e.[UpdatedAtUtc], e.[UpdatedByUserId], e.[Ordering], SYSDATETIME() FROM @Copied AS p0 INNER JOIN [StorageCenterPeriodSettings] AS e ON e.[StorageCenterId] = p0.[StorageCenterId] AND e.[FiscalPeriodId] = p0.[SourcePeriodId] CROSS APPLY (SELECT p0.[FiscalPeriodId] AS [Id]) AS p; INSERT INTO [StorageCenterDockPeriodSettings] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [StorageCenterId], [DockId], [Name], [IsActive], [IsDefault], [IsRemoved], [CreatedAtUtc], [CreatedByUserId], [UpdatedAtUtc], [UpdatedByUserId], [Ordering], [InsertDateTime]) SELECT NEWID(), d.[TenantId], d.[CompanyId], p0.[FiscalPeriodId], d.[StorageCenterId], d.[DockId], d.[Name], d.[IsActive], d.[IsDefault], d.[IsRemoved], d.[CreatedAtUtc], d.[CreatedByUserId], d.[UpdatedAtUtc], d.[UpdatedByUserId], d.[Ordering], SYSDATETIME() FROM @Copied AS p0 INNER JOIN [StorageCenterDockPeriodSettings] AS d ON d.[StorageCenterId] = p0.[StorageCenterId] AND d.[FiscalPeriodId] = p0.[SourcePeriodId];",
            "INSERT INTO [WarehouseCenterPeriodAssignments] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [WarehouseId], [StorageCenterId], [Ordering], [InsertDateTime]) SELECT NEWID(), s.[TenantId], s.[CompanyId], s.[FiscalPeriodId], s.[WarehouseId], w.[StorageCenterId], s.[Ordering], SYSDATETIME() FROM [WarehousePeriodSettings] AS s INNER JOIN [Warehouses] AS w ON w.[Id] = s.[WarehouseId] AND w.[CompanyId] = s.[CompanyId] INNER JOIN [StorageCenterPeriodSettings] AS c ON c.[FiscalPeriodId] = s.[FiscalPeriodId] AND c.[StorageCenterId] = w.[StorageCenterId] INNER JOIN [FiscalPeriods] AS f ON f.[Id] = s.[FiscalPeriodId] AND f.[Status] = 1 WHERE NOT EXISTS (SELECT 1 FROM [WarehouseCenterPeriodAssignments] AS x WHERE x.[WarehouseId] = s.[WarehouseId]) AND (SELECT COUNT(*) FROM [WarehousePeriodSettings] AS n WHERE n.[WarehouseId] = s.[WarehouseId]) = 1;",
            "INSERT INTO [WarehouseItemPeriodSettings] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [WarehouseId], [ProductId], [Location], [MinQuantity], [MaxQuantity], [Ordering], [InsertDateTime]) SELECT NEWID(), m.[TenantId], m.[CompanyId], s.[FiscalPeriodId], m.[WarehouseId], m.[ProductId], m.[Location], m.[MinQuantity], m.[MaxQuantity], m.[Ordering], SYSDATETIME() FROM [WarehouseItems] AS m INNER JOIN [WarehousePeriodSettings] AS s ON s.[WarehouseId] = m.[WarehouseId] AND s.[CompanyId] = m.[CompanyId] INNER JOIN [FiscalPeriods] AS f ON f.[Id] = s.[FiscalPeriodId] AND f.[Status] = 1 WHERE NOT EXISTS (SELECT 1 FROM [WarehouseItemPeriodSettings] AS x WHERE x.[WarehouseId] = m.[WarehouseId] AND x.[ProductId] = m.[ProductId]) AND (SELECT COUNT(*) FROM [WarehousePeriodSettings] AS n WHERE n.[WarehouseId] = m.[WarehouseId]) = 1;",
            "INSERT INTO [StorageCenterDockPeriodSettings] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [StorageCenterId], [DockId], [Name], [IsActive], [IsDefault], [IsRemoved], [CreatedAtUtc], [CreatedByUserId], [UpdatedAtUtc], [UpdatedByUserId], [Ordering], [InsertDateTime]) SELECT NEWID(), e.[TenantId], e.[CompanyId], t.[FiscalPeriodId], e.[StorageCenterId], e.[DockId], e.[Name], e.[IsActive], 0, 0, e.[CreatedAtUtc], e.[CreatedByUserId], e.[UpdatedAtUtc], e.[UpdatedByUserId], e.[Ordering], SYSDATETIME() FROM (SELECT DISTINCT a.[FiscalPeriodId], a.[StorageCenterId], l.[DockId], y.[StartDate] FROM [WarehouseCenterPeriodAssignments] AS a INNER JOIN [StorageCenterDockWarehouses] AS l ON l.[WarehouseId] = a.[WarehouseId] AND l.[CompanyId] = a.[CompanyId] INNER JOIN [FiscalPeriods] AS y ON y.[Id] = a.[FiscalPeriodId] AND y.[Status] = 1) AS t CROSS APPLY (SELECT TOP (1) s.* FROM [StorageCenterDockPeriodSettings] AS s INNER JOIN [FiscalPeriods] AS f ON f.[Id] = s.[FiscalPeriodId] WHERE s.[DockId] = t.[DockId] AND s.[StorageCenterId] = t.[StorageCenterId] AND f.[StartDate] < t.[StartDate] ORDER BY f.[StartDate] DESC, f.[Id] DESC) AS e WHERE e.[IsRemoved] = 0 AND NOT EXISTS (SELECT 1 FROM [StorageCenterDockPeriodSettings] AS x WHERE x.[DockId] = t.[DockId] AND x.[FiscalPeriodId] = t.[FiscalPeriodId]);",
            "INSERT INTO [StorageCenterDockWarehousePeriodLinks] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [WarehouseId], [StorageCenterId], [DockId], [Ordering], [InsertDateTime]) SELECT NEWID(), a.[TenantId], a.[CompanyId], a.[FiscalPeriodId], a.[WarehouseId], a.[StorageCenterId], l.[DockId], l.[Ordering], SYSDATETIME() FROM [StorageCenterDockWarehouses] AS l INNER JOIN [StorageCenterDocks] AS d ON d.[Id] = l.[DockId] AND d.[CompanyId] = l.[CompanyId] INNER JOIN [WarehouseCenterPeriodAssignments] AS a ON a.[WarehouseId] = l.[WarehouseId] AND a.[StorageCenterId] = d.[CenterId] INNER JOIN [StorageCenterDockPeriodSettings] AS s ON s.[FiscalPeriodId] = a.[FiscalPeriodId] AND s.[DockId] = l.[DockId] INNER JOIN [FiscalPeriods] AS f ON f.[Id] = a.[FiscalPeriodId] AND f.[Status] = 1 WHERE NOT EXISTS (SELECT 1 FROM [StorageCenterDockWarehousePeriodLinks] AS x WHERE x.[DockId] = l.[DockId] AND x.[WarehouseId] = l.[WarehouseId]) AND (SELECT COUNT(*) FROM [WarehouseCenterPeriodAssignments] AS n WHERE n.[WarehouseId] = a.[WarehouseId]) = 1;",
        ],
        [],
    ),
    # AddStorageCenterPeriodSettings: the closed-period and ownership guard of the two new period tables.
    "20261229041926": (
        [
            "EXEC(N'CREATE TRIGGER [TR_StorageCenterPeriodSettings_Guard] ON [StorageCenterPeriodSettings] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF UPDATE([Id]) AND EXISTS (SELECT 1 FROM deleted) THROW 51414, ''A row cannot move to another fiscal period.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[FiscalPeriodId] <> d.[FiscalPeriodId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT [FiscalPeriodId] FROM inserted UNION SELECT [FiscalPeriodId] FROM deleted; DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN [StorageCenters] AS c ON c.[Id] = i.[StorageCenterId] WHERE c.[TenantId] <> i.[TenantId] OR c.[CompanyId] <> i.[CompanyId]) THROW 51415, ''The row does not belong to the owner of its record.'', 1; END');",
            "EXEC(N'CREATE TRIGGER [TR_StorageCenterDockPeriodSettings_Guard] ON [StorageCenterDockPeriodSettings] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF UPDATE([Id]) AND EXISTS (SELECT 1 FROM deleted) THROW 51414, ''A row cannot move to another fiscal period.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[FiscalPeriodId] <> d.[FiscalPeriodId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT [FiscalPeriodId] FROM inserted UNION SELECT [FiscalPeriodId] FROM deleted; DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN [StorageCenterDocks] AS d ON d.[Id] = i.[DockId] WHERE d.[TenantId] <> i.[TenantId] OR d.[CompanyId] <> i.[CompanyId] OR d.[CenterId] <> i.[StorageCenterId]) THROW 51415, ''The row does not belong to the owner of its record.'', 1; END');",
            "INSERT INTO [StorageCenterPeriodSettings] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [StorageCenterId], [Code], [Name], [NormalizedName], [Status], [StatusReason], [RegionId], [RegionTitle], [KeeperName], [Phone], [PostalCode], [Address], [TafsiliCode], [TafsiliTitle], [TafsiliSecondTitle], [TafsiliClassification], [TafsiliParentCode], [TafsiliCurrency], [IsRemoved], [CreatedAtUtc], [CreatedByUserId], [UpdatedAtUtc], [UpdatedByUserId], [Ordering], [InsertDateTime]) SELECT NEWID(), c.[TenantId], c.[CompanyId], p.[Id], c.[Id], c.[Code], c.[Name], c.[NormalizedName], c.[Status], c.[StatusReason], c.[RegionId], COALESCE(r.[Name], ''), c.[KeeperName], c.[Phone], c.[PostalCode], c.[Address], c.[TafsiliCode], c.[TafsiliTitle], c.[TafsiliSecondTitle], c.[TafsiliClassification], c.[TafsiliParentCode], c.[TafsiliCurrency], 0, c.[CreatedAtUtc], c.[CreatedByUserId], c.[UpdatedAtUtc], c.[UpdatedByUserId], c.[Ordering], SYSDATETIME() FROM [StorageCenters] AS c CROSS APPLY (SELECT TOP (1) f.[Id] FROM [FiscalPeriods] AS f WHERE f.[CompanyId] = c.[CompanyId] AND f.[Status] = 1 ORDER BY f.[StartDate] DESC, f.[EndDate] DESC, f.[Id] DESC) AS p LEFT JOIN [InventoryRegions] AS r ON r.[Id] = c.[RegionId] AND r.[CompanyId] = c.[CompanyId] WHERE NOT EXISTS (SELECT 1 FROM [StorageCenterPeriodSettings] AS s WHERE s.[StorageCenterId] = c.[Id]);",
            "INSERT INTO [StorageCenterDockPeriodSettings] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [StorageCenterId], [DockId], [Name], [IsActive], [IsDefault], [IsRemoved], [CreatedAtUtc], [CreatedByUserId], [UpdatedAtUtc], [UpdatedByUserId], [Ordering], [InsertDateTime]) SELECT NEWID(), d.[TenantId], d.[CompanyId], s.[FiscalPeriodId], d.[CenterId], d.[Id], d.[Name], d.[IsActive], d.[IsDefault], 0, s.[CreatedAtUtc], s.[CreatedByUserId], s.[UpdatedAtUtc], s.[UpdatedByUserId], d.[Ordering], SYSDATETIME() FROM [StorageCenterDocks] AS d INNER JOIN [StorageCenterPeriodSettings] AS s ON s.[StorageCenterId] = d.[CenterId] AND s.[CompanyId] = d.[CompanyId] INNER JOIN [FiscalPeriods] AS f ON f.[Id] = s.[FiscalPeriodId] AND f.[Status] = 1 WHERE NOT EXISTS (SELECT 1 FROM [StorageCenterDockPeriodSettings] AS x WHERE x.[DockId] = d.[Id]) AND (SELECT COUNT(*) FROM [StorageCenterPeriodSettings] AS n WHERE n.[StorageCenterId] = d.[CenterId]) = 1;",
        ],
        [],
    ),
    "20261227190518": (
        [
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'fiscal.periods.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1227-4d00-8000-000000000001', 'fiscal.periods.view', N'مشاهده سال\u200cهای مالی', N'اجازه مشاهده فهرست سال\u200cهای مالی شرکت.', 30019, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'fiscal.periods.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1227-4d00-8000-000000000002', 'fiscal.periods.create', N'ایجاد سال مالی', N'اجازه ایجاد سال مالی جدید.', 30020, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'fiscal.periods.close') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1227-4d00-8000-000000000003', 'fiscal.periods.close', N'بستن سال مالی', N'اجازه بستن سال مالی باز؛ پس از بستن فقط خواندنی است.', 30021, SYSDATETIME());",
            "EXEC(N'CREATE TRIGGER [TR_FiscalPeriods_Guard] ON [FiscalPeriods] AFTER UPDATE AS BEGIN SET NOCOUNT ON; IF UPDATE([Id]) THROW 51414, ''The id of a fiscal period cannot change.'', 1; BEGIN TRY IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE (i.[Status] <> d.[Status] OR i.[StartDate] <> d.[StartDate] OR i.[EndDate] <> d.[EndDate] OR i.[CompanyId] <> d.[CompanyId] OR (CASE WHEN i.[TenantId] = d.[TenantId] THEN 0 WHEN d.[TenantId] IS NULL AND i.[TenantId] IS NOT NULL AND EXISTS (SELECT 1 FROM [Companies] AS c WHERE c.[Id] = i.[CompanyId] AND c.[TenantId] = i.[TenantId]) THEN 0 ELSE 1 END) = 1) AND APPLOCK_MODE(''public'', N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), i.[Id])), ''Transaction'') <> ''Exclusive'') THROW 51413, ''Changing a fiscal period needs its exclusive lock.'', 1; END TRY BEGIN CATCH IF ERROR_NUMBER() = 3918 THROW 51413, ''Changing a fiscal period needs its exclusive lock.'', 1; THROW; END CATCH; END');",
            "EXEC(N'CREATE TRIGGER [TR_InventoryCodingSettings_FiscalPeriodGuard] ON [InventoryCodingSettings] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[FiscalPeriodId] <> d.[FiscalPeriodId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT [FiscalPeriodId] FROM inserted UNION SELECT [FiscalPeriodId] FROM deleted; DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; END');",
            "EXEC(N'CREATE TRIGGER [TR_UnitOfMeasureVersions_FiscalPeriodGuard] ON [UnitOfMeasureVersions] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[FiscalPeriodId] <> d.[FiscalPeriodId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT [FiscalPeriodId] FROM inserted UNION SELECT [FiscalPeriodId] FROM deleted; DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; END');",
            "EXEC(N'CREATE TRIGGER [TR_InventoryCodingLayers_FiscalPeriodGuard] ON [InventoryCodingLayers] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[SettingsId] <> d.[SettingsId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT s.[FiscalPeriodId] FROM [InventoryCodingSettings] AS s WHERE s.[Id] IN (SELECT [SettingsId] FROM inserted UNION SELECT [SettingsId] FROM deleted); DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; END');",
            "EXEC(N'CREATE TRIGGER [TR_InventoryItemAttributes_FiscalPeriodGuard] ON [InventoryItemAttributes] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[SettingsId] <> d.[SettingsId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT s.[FiscalPeriodId] FROM [InventoryCodingSettings] AS s WHERE s.[Id] IN (SELECT [SettingsId] FROM inserted UNION SELECT [SettingsId] FROM deleted); DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; END');",
            "EXEC(N'CREATE TRIGGER [TR_InventoryAttributeValues_FiscalPeriodGuard] ON [InventoryAttributeValues] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[AttributeId] <> d.[AttributeId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT DISTINCT s.[FiscalPeriodId] FROM [InventoryItemAttributes] AS a INNER JOIN [InventoryCodingSettings] AS s ON s.[Id] = a.[SettingsId] WHERE a.[Id] IN (SELECT [AttributeId] FROM inserted UNION SELECT [AttributeId] FROM deleted); DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; END');",
            "EXEC(N'CREATE TRIGGER [TR_InventoryAttributeTreeLevels_FiscalPeriodGuard] ON [InventoryAttributeTreeLevels] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[AttributeId] <> d.[AttributeId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT DISTINCT s.[FiscalPeriodId] FROM [InventoryItemAttributes] AS a INNER JOIN [InventoryCodingSettings] AS s ON s.[Id] = a.[SettingsId] WHERE a.[Id] IN (SELECT [AttributeId] FROM inserted UNION SELECT [AttributeId] FROM deleted); DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; END');",
            "EXEC(N'CREATE TRIGGER [TR_UnitOfMeasureNotes_FiscalPeriodGuard] ON [UnitOfMeasureNotes] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[UnitOfMeasureVersionId] <> d.[UnitOfMeasureVersionId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT DISTINCT s.[FiscalPeriodId] FROM [UnitOfMeasureVersions] AS s WHERE s.[Id] IN (SELECT [UnitOfMeasureVersionId] FROM inserted UNION SELECT [UnitOfMeasureVersionId] FROM deleted); DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; END');",
            "EXEC(N'CREATE TRIGGER [TR_UnitOfMeasureMessages_FiscalPeriodGuard] ON [UnitOfMeasureMessages] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[UnitOfMeasureVersionId] <> d.[UnitOfMeasureVersionId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT DISTINCT s.[FiscalPeriodId] FROM [UnitOfMeasureVersions] AS s WHERE s.[Id] IN (SELECT [UnitOfMeasureVersionId] FROM inserted UNION SELECT [UnitOfMeasureVersionId] FROM deleted); DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; END');",
            "EXEC(N'CREATE TRIGGER [TR_UnitOfMeasureAttachments_FiscalPeriodGuard] ON [UnitOfMeasureAttachments] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[UnitOfMeasureVersionId] <> d.[UnitOfMeasureVersionId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT DISTINCT s.[FiscalPeriodId] FROM [UnitOfMeasureVersions] AS s WHERE s.[Id] IN (SELECT [UnitOfMeasureVersionId] FROM inserted UNION SELECT [UnitOfMeasureVersionId] FROM deleted); DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; END');",
            "EXEC(N'CREATE TRIGGER [TR_UnitOfMeasureUploads_FiscalPeriodGuard] ON [UnitOfMeasureUploads] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[UnitOfMeasureVersionId] <> d.[UnitOfMeasureVersionId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT DISTINCT s.[FiscalPeriodId] FROM [UnitOfMeasureVersions] AS s WHERE s.[Id] IN (SELECT [UnitOfMeasureVersionId] FROM inserted UNION SELECT [UnitOfMeasureVersionId] FROM deleted); DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; END');",
        ],
        [
            'DROP TRIGGER IF EXISTS [TR_FiscalPeriods_Guard];',
            'DROP TRIGGER IF EXISTS [TR_InventoryCodingSettings_FiscalPeriodGuard];',
            'DROP TRIGGER IF EXISTS [TR_UnitOfMeasureVersions_FiscalPeriodGuard];',
            'DROP TRIGGER IF EXISTS [TR_InventoryCodingLayers_FiscalPeriodGuard];',
            'DROP TRIGGER IF EXISTS [TR_InventoryItemAttributes_FiscalPeriodGuard];',
            'DROP TRIGGER IF EXISTS [TR_InventoryAttributeValues_FiscalPeriodGuard];',
            'DROP TRIGGER IF EXISTS [TR_InventoryAttributeTreeLevels_FiscalPeriodGuard];',
            'DROP TRIGGER IF EXISTS [TR_UnitOfMeasureNotes_FiscalPeriodGuard];',
            'DROP TRIGGER IF EXISTS [TR_UnitOfMeasureMessages_FiscalPeriodGuard];',
            'DROP TRIGGER IF EXISTS [TR_UnitOfMeasureAttachments_FiscalPeriodGuard];',
            'DROP TRIGGER IF EXISTS [TR_UnitOfMeasureUploads_FiscalPeriodGuard];',
            "DELETE FROM [PermissionDefinitions] WHERE [Id] IN ('f47a2026-1227-4d00-8000-000000000001', 'f47a2026-1227-4d00-8000-000000000002', 'f47a2026-1227-4d00-8000-000000000003') AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);",
        ],
    ),
    "20261225124524": (
        [
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.units.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1225-4d00-8000-000000000001', 'inventory.units.view', N'مشاهده واحدهای سنجش', N'اجازه مشاهده فهرست، جزئیات، سوابق و خروجی Excel واحدهای سنجش.', 30014, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.units.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1225-4d00-8000-000000000002', 'inventory.units.create', N'تعریف واحد سنجش', N'اجازه تعریف واحد سنجش و دریافت آن از Excel.', 30015, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.units.edit') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1225-4d00-8000-000000000003', 'inventory.units.edit', N'ویرایش واحد سنجش', N'اجازه ویرایش واحد سنجش و پیوست‌ها.', 30016, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.units.deactivate') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1225-4d00-8000-000000000004', 'inventory.units.deactivate', N'تغییر وضعیت واحد سنجش', N'اجازه فعال، معلق یا غیرفعال کردن واحد سنجش.', 30017, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.units.delete') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1225-4d00-8000-000000000005', 'inventory.units.delete', N'حذف واحد سنجش', N'اجازه حذف واحد سنجش استفاده‌نشده.', 30018, SYSDATETIME());",
        ],
        [
            "DELETE FROM [PermissionDefinitions] WHERE [Id] IN ('f47a2026-1225-4d00-8000-000000000001', 'f47a2026-1225-4d00-8000-000000000002', 'f47a2026-1225-4d00-8000-000000000003', 'f47a2026-1225-4d00-8000-000000000004', 'f47a2026-1225-4d00-8000-000000000005') AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);",
        ],
    ),
    "20261224071244": (
        [
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.warehouses.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1224-4d00-8000-000000000001', 'inventory.warehouses.view', N'مشاهده انبارها', N'اجازه مشاهده فهرست، جزئیات، سوابق و خروجی Excel انبارها.', 30009, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.warehouses.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1224-4d00-8000-000000000002', 'inventory.warehouses.create', N'تعریف انبار', N'اجازه تعریف انبار، نوع انبار و دریافت انبار از Excel.', 30010, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.warehouses.edit') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1224-4d00-8000-000000000003', 'inventory.warehouses.edit', N'ویرایش انبار', N'اجازه ویرایش انبار، کالاهای انبار و پیوست‌ها.', 30011, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.warehouses.deactivate') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1224-4d00-8000-000000000004', 'inventory.warehouses.deactivate', N'تغییر وضعیت انبار', N'اجازه فعال، معلق یا غیرفعال کردن انبار.', 30012, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.warehouses.delete') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1224-4d00-8000-000000000005', 'inventory.warehouses.delete', N'حذف انبار', N'اجازه حذف انبار استفاده‌نشده.', 30013, SYSDATETIME());",
        ],
        [
            "DELETE FROM [PermissionDefinitions] WHERE [Id] IN ('f47a2026-1224-4d00-8000-000000000001', 'f47a2026-1224-4d00-8000-000000000002', 'f47a2026-1224-4d00-8000-000000000003', 'f47a2026-1224-4d00-8000-000000000004', 'f47a2026-1224-4d00-8000-000000000005') AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);",
        ],
    ),
    "20261223175339": (
        [
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.storage-centers.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1223-4d00-8000-000000000001', 'inventory.storage-centers.view', N'مشاهده مراکز نگهداری کالا', N'اجازه مشاهده فهرست، جزئیات و سوابق مراکز نگهداری، بخش‌ها و انبارها.', 30004, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.storage-centers.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1223-4d00-8000-000000000002', 'inventory.storage-centers.create', N'تعریف مرکز نگهداری کالا', N'اجازه تعریف مرکز نگهداری، بخش و انبار.', 30005, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.storage-centers.edit') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1223-4d00-8000-000000000003', 'inventory.storage-centers.edit', N'ویرایش مرکز نگهداری کالا', N'اجازه ویرایش مرکز نگهداری، بخش و انبار.', 30006, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.storage-centers.deactivate') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1223-4d00-8000-000000000004', 'inventory.storage-centers.deactivate', N'تغییر وضعیت مرکز نگهداری کالا', N'اجازه فعال، معلق یا غیرفعال کردن مرکز نگهداری.', 30007, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.storage-centers.delete') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1223-4d00-8000-000000000005', 'inventory.storage-centers.delete', N'حذف مرکز نگهداری کالا', N'اجازه حذف مرکز نگهداری و بخش استفاده‌نشده.', 30008, SYSDATETIME());",
        ],
        [
            "DELETE FROM [PermissionDefinitions] WHERE [Id] IN ('f47a2026-1223-4d00-8000-000000000001', 'f47a2026-1223-4d00-8000-000000000002', 'f47a2026-1223-4d00-8000-000000000003', 'f47a2026-1223-4d00-8000-000000000004', 'f47a2026-1223-4d00-8000-000000000005') AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);",
        ],
    ),
    "20261222170452": (
        [
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.settings.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1222-4d00-8000-000000000001', 'inventory.settings.view', N'مشاهده تنظیمات انبار و کالا', N'اجازه مشاهده تنظیمات کدینگ کالا، ویژگی‌ها و کد انبار در دوره مالی.', 30001, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.settings.edit') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1222-4d00-8000-000000000002', 'inventory.settings.edit', N'ویرایش تنظیمات انبار و کالا', N'اجازه ویرایش تنظیمات کدینگ کالا، ویژگی‌ها و کد انبار در دوره مالی.', 30002, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.settings.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1222-4d00-8000-000000000003', 'inventory.settings.create', N'ایجاد تنظیمات انبار و کالا', N'اجازه نخستین ثبت تنظیمات کدینگ کالا، ویژگی‌ها و کد انبار در دوره مالی.', 30003, SYSDATETIME());",
        ],
        [
            "DELETE FROM [PermissionDefinitions] WHERE [Id] IN ('f47a2026-1222-4d00-8000-000000000001', 'f47a2026-1222-4d00-8000-000000000002', 'f47a2026-1222-4d00-8000-000000000003') AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);",
        ],
    ),
    "20261219122401": (
        [
            "ALTER TABLE [AccountingScopes] ADD CONSTRAINT [CK_AccountingScopes_Kind] CHECK ([Kind] IN (1, 2));",
            "ALTER TABLE [AccountingScopes] ADD CONSTRAINT [CK_AccountingScopes_References] CHECK ([ScopeReference] <> '' AND [SubjectReference] <> '' AND [InstallationId] <> '' AND DATALENGTH([ScopeReference]) = DATALENGTH(RTRIM([ScopeReference])) AND DATALENGTH([SubjectReference]) = DATALENGTH(RTRIM([SubjectReference])) AND DATALENGTH([InstallationId]) = DATALENGTH(RTRIM([InstallationId])));",
        ],
        [
            "IF EXISTS (SELECT 1 FROM [AccountingScopes] WHERE [Kind] = 2) THROW 51000, 'Rollback blocked: export or retain Individual accounting scope bindings before dropping AccountingScopes (D-141).', 1;",
        ],
    ),
    "20261017090000": (
        ["UPDATE [PostCategory] SET [Title] = N'' WHERE [Title] IS NULL;"],
        [],
    ),
    "20261022150943": (ADD_CORPORATE_GROUPS_EPILOGUE, ADD_CORPORATE_GROUPS_DOWN_PRELUDE),
    # MakeUserEmailAddressOptional: Down must not collapse every missing e-mail to '' (the
    # unique index it recreates would then fail), so each NULL gets a distinct placeholder first.
    "20261109151857": (
        [],
        ["UPDATE [Users] SET [EmailAddress] = CONCAT('no-email-', CONVERT(varchar(36), [Id]), '@invalid.local') WHERE [EmailAddress] IS NULL;"],
    ),
    "20261031130000": (
        [
            "ALTER TABLE [InstallationIdentities] ADD CONSTRAINT [CK_InstallationIdentities_AssuranceLevel] CHECK (([AssuranceLevel] = 'HardwareTpm' AND [ProviderName] = 'Microsoft Platform Crypto Provider') OR ([AssuranceLevel] = 'SoftwareProtected' AND [ProviderName] = 'Microsoft Software Key Storage Provider'));",
            "ALTER TABLE [InstallationIdentities] ADD CONSTRAINT [CK_InstallationIdentities_State] CHECK ([State] IN ('Current', 'Retired', 'ReactivationRequired'));",
            "ALTER TABLE [InstallationIdentities] ADD CONSTRAINT [CK_InstallationIdentities_SoftwareConsent] CHECK (([AssuranceLevel] <> 'SoftwareProtected' OR ([SoftwareProviderRiskAcceptedAtUtc] IS NOT NULL AND [SoftwareProviderRiskAcceptedBy] IS NOT NULL)) AND ([AssuranceLevel] <> 'HardwareTpm' OR ([SoftwareProviderRiskAcceptedAtUtc] IS NULL AND [SoftwareProviderRiskAcceptedBy] IS NULL)));",
            "ALTER TABLE [InstalledLicenses] ADD CONSTRAINT [CK_InstalledLicenses_PositiveSequence] CHECK ([Sequence] > 0);",
            "ALTER TABLE [InstalledLicenses] ADD CONSTRAINT [CK_InstalledLicenses_PositiveFormatVersion] CHECK ([FormatVersion] > 0);",
            "ALTER TABLE [InstalledLicenses] ADD CONSTRAINT [CK_InstalledLicenses_State] CHECK ([State] IN ('Current', 'Superseded'));",
        ],
        [],
    ),
    "20261031140000": (
        [
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.party.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000001', 'trade.form.party.view', N'مشاهده طرف حساب', N'اجازه مشاهده طرف حساب در ماژول بازرگانی خارجی.', 20000, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.party.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000002', 'trade.form.party.create', N'ایجاد طرف حساب', N'اجازه ایجاد طرف حساب در ماژول بازرگانی خارجی.', 20001, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.party.update') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000003', 'trade.form.party.update', N'ویرایش طرف حساب', N'اجازه ویرایش طرف حساب در ماژول بازرگانی خارجی.', 20002, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.party.delete') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000004', 'trade.form.party.delete', N'حذف طرف حساب', N'اجازه حذف طرف حساب در ماژول بازرگانی خارجی، مشروط به قواعد چرخه عمر.', 20003, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.party.export') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000005', 'trade.form.party.export', N'خروجی طرف حساب', N'اجازه خروجی طرف حساب در ماژول بازرگانی خارجی.', 20004, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.product.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000006', 'trade.form.product.view', N'مشاهده کالا', N'اجازه مشاهده کالا در ماژول بازرگانی خارجی.', 20005, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.product.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000007', 'trade.form.product.create', N'ایجاد کالا', N'اجازه ایجاد کالا در ماژول بازرگانی خارجی.', 20006, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.product.update') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000008', 'trade.form.product.update', N'ویرایش کالا', N'اجازه ویرایش کالا در ماژول بازرگانی خارجی.', 20007, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.product.delete') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000009', 'trade.form.product.delete', N'حذف کالا', N'اجازه حذف کالا در ماژول بازرگانی خارجی، مشروط به قواعد چرخه عمر.', 20008, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.product.export') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000010', 'trade.form.product.export', N'خروجی کالا', N'اجازه خروجی کالا در ماژول بازرگانی خارجی.', 20009, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.purchase-request.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000011', 'trade.form.purchase-request.view', N'مشاهده درخواست خرید', N'اجازه مشاهده درخواست خرید در ماژول بازرگانی خارجی.', 20010, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.purchase-request.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000012', 'trade.form.purchase-request.create', N'ایجاد درخواست خرید', N'اجازه ایجاد درخواست خرید در ماژول بازرگانی خارجی.', 20011, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.purchase-request.update') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000013', 'trade.form.purchase-request.update', N'ویرایش درخواست خرید', N'اجازه ویرایش درخواست خرید در ماژول بازرگانی خارجی.', 20012, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.purchase-request.approve') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000014', 'trade.form.purchase-request.approve', N'تأیید درخواست خرید', N'اجازه تأیید درخواست خرید در ماژول بازرگانی خارجی.', 20013, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.purchase-request.delete') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000015', 'trade.form.purchase-request.delete', N'حذف درخواست خرید', N'اجازه حذف درخواست خرید در ماژول بازرگانی خارجی، مشروط به قواعد چرخه عمر.', 20014, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.purchase-request.export') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000016', 'trade.form.purchase-request.export', N'خروجی درخواست خرید', N'اجازه خروجی درخواست خرید در ماژول بازرگانی خارجی.', 20015, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.supplier-inquiry.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000017', 'trade.form.supplier-inquiry.view', N'مشاهده استعلام و پیشنهاد تأمین‌کننده', N'اجازه مشاهده استعلام و پیشنهاد تأمین‌کننده در ماژول بازرگانی خارجی.', 20016, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.supplier-inquiry.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000018', 'trade.form.supplier-inquiry.create', N'ایجاد استعلام و پیشنهاد تأمین‌کننده', N'اجازه ایجاد استعلام و پیشنهاد تأمین‌کننده در ماژول بازرگانی خارجی.', 20017, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.supplier-inquiry.update') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000019', 'trade.form.supplier-inquiry.update', N'ویرایش استعلام و پیشنهاد تأمین‌کننده', N'اجازه ویرایش استعلام و پیشنهاد تأمین‌کننده در ماژول بازرگانی خارجی.', 20018, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.supplier-inquiry.approve') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000020', 'trade.form.supplier-inquiry.approve', N'تأیید استعلام و پیشنهاد تأمین‌کننده', N'اجازه تأیید استعلام و پیشنهاد تأمین‌کننده در ماژول بازرگانی خارجی.', 20019, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.supplier-inquiry.delete') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000021', 'trade.form.supplier-inquiry.delete', N'حذف استعلام و پیشنهاد تأمین‌کننده', N'اجازه حذف استعلام و پیشنهاد تأمین‌کننده در ماژول بازرگانی خارجی، مشروط به قواعد چرخه عمر.', 20020, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.supplier-inquiry.export') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000022', 'trade.form.supplier-inquiry.export', N'خروجی استعلام و پیشنهاد تأمین‌کننده', N'اجازه خروجی استعلام و پیشنهاد تأمین‌کننده در ماژول بازرگانی خارجی.', 20021, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.quotation-comparison.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000023', 'trade.form.quotation-comparison.view', N'مشاهده مقایسه پیشنهادها', N'اجازه مشاهده مقایسه پیشنهادها در ماژول بازرگانی خارجی.', 20022, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.quotation-comparison.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000024', 'trade.form.quotation-comparison.create', N'ایجاد مقایسه پیشنهادها', N'اجازه ایجاد مقایسه پیشنهادها در ماژول بازرگانی خارجی.', 20023, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.quotation-comparison.approve') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000025', 'trade.form.quotation-comparison.approve', N'تأیید مقایسه پیشنهادها', N'اجازه تأیید مقایسه پیشنهادها در ماژول بازرگانی خارجی.', 20024, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.quotation-comparison.export') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000026', 'trade.form.quotation-comparison.export', N'خروجی مقایسه پیشنهادها', N'اجازه خروجی مقایسه پیشنهادها در ماژول بازرگانی خارجی.', 20025, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.proforma.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000027', 'trade.form.proforma.view', N'مشاهده پیش‌فاکتور', N'اجازه مشاهده پیش‌فاکتور در ماژول بازرگانی خارجی.', 20026, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.proforma.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000028', 'trade.form.proforma.create', N'ایجاد پیش‌فاکتور', N'اجازه ایجاد پیش‌فاکتور در ماژول بازرگانی خارجی.', 20027, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.proforma.update') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000029', 'trade.form.proforma.update', N'ویرایش پیش‌فاکتور', N'اجازه ویرایش پیش‌فاکتور در ماژول بازرگانی خارجی.', 20028, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.proforma.approve') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000030', 'trade.form.proforma.approve', N'تأیید پیش‌فاکتور', N'اجازه تأیید پیش‌فاکتور در ماژول بازرگانی خارجی.', 20029, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.proforma.delete') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000031', 'trade.form.proforma.delete', N'حذف پیش‌فاکتور', N'اجازه حذف پیش‌فاکتور در ماژول بازرگانی خارجی، مشروط به قواعد چرخه عمر.', 20030, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.proforma.export') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000032', 'trade.form.proforma.export', N'خروجی پیش‌فاکتور', N'اجازه خروجی پیش‌فاکتور در ماژول بازرگانی خارجی.', 20031, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.contract.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000033', 'trade.form.contract.view', N'مشاهده قرارداد', N'اجازه مشاهده قرارداد در ماژول بازرگانی خارجی.', 20032, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.contract.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000034', 'trade.form.contract.create', N'ایجاد قرارداد', N'اجازه ایجاد قرارداد در ماژول بازرگانی خارجی.', 20033, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.contract.update') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000035', 'trade.form.contract.update', N'ویرایش قرارداد', N'اجازه ویرایش قرارداد در ماژول بازرگانی خارجی.', 20034, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.contract.approve') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000036', 'trade.form.contract.approve', N'تأیید قرارداد', N'اجازه تأیید قرارداد در ماژول بازرگانی خارجی.', 20035, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.contract.delete') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000037', 'trade.form.contract.delete', N'حذف قرارداد', N'اجازه حذف قرارداد در ماژول بازرگانی خارجی، مشروط به قواعد چرخه عمر.', 20036, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.contract.export') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000038', 'trade.form.contract.export', N'خروجی قرارداد', N'اجازه خروجی قرارداد در ماژول بازرگانی خارجی.', 20037, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.import-case.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000039', 'trade.form.import-case.view', N'مشاهده پرونده واردات', N'اجازه مشاهده پرونده واردات در ماژول بازرگانی خارجی.', 20038, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.import-case.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000040', 'trade.form.import-case.create', N'ایجاد پرونده واردات', N'اجازه ایجاد پرونده واردات در ماژول بازرگانی خارجی.', 20039, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.import-case.update') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000041', 'trade.form.import-case.update', N'ویرایش پرونده واردات', N'اجازه ویرایش پرونده واردات در ماژول بازرگانی خارجی.', 20040, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.import-case.approve') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000042', 'trade.form.import-case.approve', N'تأیید پرونده واردات', N'اجازه تأیید پرونده واردات در ماژول بازرگانی خارجی.', 20041, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.import-case.close') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000043', 'trade.form.import-case.close', N'بستن پرونده واردات', N'اجازه بستن پرونده واردات در ماژول بازرگانی خارجی پس از بررسی قواعد چرخه عمر.', 20042, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.import-case.export') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000044', 'trade.form.import-case.export', N'خروجی پرونده واردات', N'اجازه خروجی پرونده واردات در ماژول بازرگانی خارجی.', 20043, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.reports.company.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000045', 'trade.reports.company.view', N'مشاهده گزارش بازرگانی شرکت', N'اجازه مشاهده گزارش‌های عملیاتی بازرگانی در شرکت جاری.', 20044, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.reports.multicompany.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000046', 'trade.reports.multicompany.view', N'مشاهده گزارش عملیاتی چندشرکتی بازرگانی', N'اجازه مشاهده گزارش عملیاتی در تمام شرکت‌ها و دوره‌های مجاز؛ دسترسی به همه محدوده باید یکجا تأیید شود.', 20045, SYSDATETIME());",
        ],
        ["DELETE FROM [PermissionDefinitions] WHERE (([Id] = 'f47a2026-1031-4d00-8000-000000000001' AND [Code] = 'trade.form.party.view') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000002' AND [Code] = 'trade.form.party.create') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000003' AND [Code] = 'trade.form.party.update') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000004' AND [Code] = 'trade.form.party.delete') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000005' AND [Code] = 'trade.form.party.export') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000006' AND [Code] = 'trade.form.product.view') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000007' AND [Code] = 'trade.form.product.create') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000008' AND [Code] = 'trade.form.product.update') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000009' AND [Code] = 'trade.form.product.delete') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000010' AND [Code] = 'trade.form.product.export') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000011' AND [Code] = 'trade.form.purchase-request.view') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000012' AND [Code] = 'trade.form.purchase-request.create') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000013' AND [Code] = 'trade.form.purchase-request.update') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000014' AND [Code] = 'trade.form.purchase-request.approve') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000015' AND [Code] = 'trade.form.purchase-request.delete') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000016' AND [Code] = 'trade.form.purchase-request.export') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000017' AND [Code] = 'trade.form.supplier-inquiry.view') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000018' AND [Code] = 'trade.form.supplier-inquiry.create') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000019' AND [Code] = 'trade.form.supplier-inquiry.update') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000020' AND [Code] = 'trade.form.supplier-inquiry.approve') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000021' AND [Code] = 'trade.form.supplier-inquiry.delete') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000022' AND [Code] = 'trade.form.supplier-inquiry.export') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000023' AND [Code] = 'trade.form.quotation-comparison.view') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000024' AND [Code] = 'trade.form.quotation-comparison.create') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000025' AND [Code] = 'trade.form.quotation-comparison.approve') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000026' AND [Code] = 'trade.form.quotation-comparison.export') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000027' AND [Code] = 'trade.form.proforma.view') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000028' AND [Code] = 'trade.form.proforma.create') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000029' AND [Code] = 'trade.form.proforma.update') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000030' AND [Code] = 'trade.form.proforma.approve') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000031' AND [Code] = 'trade.form.proforma.delete') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000032' AND [Code] = 'trade.form.proforma.export') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000033' AND [Code] = 'trade.form.contract.view') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000034' AND [Code] = 'trade.form.contract.create') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000035' AND [Code] = 'trade.form.contract.update') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000036' AND [Code] = 'trade.form.contract.approve') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000037' AND [Code] = 'trade.form.contract.delete') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000038' AND [Code] = 'trade.form.contract.export') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000039' AND [Code] = 'trade.form.import-case.view') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000040' AND [Code] = 'trade.form.import-case.create') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000041' AND [Code] = 'trade.form.import-case.update') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000042' AND [Code] = 'trade.form.import-case.approve') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000043' AND [Code] = 'trade.form.import-case.close') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000044' AND [Code] = 'trade.form.import-case.export') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000045' AND [Code] = 'trade.reports.company.view') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000046' AND [Code] = 'trade.reports.multicompany.view')) AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);"],
    ),
    "20261103111108": (
        [
            "ALTER TABLE [CompanyMembershipRequests] ADD CONSTRAINT [CK_CompanyMembershipRequests_Status] CHECK ([Status] IN ('Pending', 'Approved', 'Rejected'));",
            "ALTER TABLE [CompanyMembershipRequests] ADD CONSTRAINT [CK_CompanyMembershipRequests_DecisionState] CHECK (([Status] = 'Pending' AND [DecidedByUserId] IS NULL AND [DecidedAtUtc] IS NULL AND [ApprovedRoleId] IS NULL) OR ([Status] = 'Approved' AND [DecidedByUserId] IS NOT NULL AND [DecidedByUserId] <> [UserId] AND [DecidedAtUtc] IS NOT NULL AND [ApprovedRoleId] IS NOT NULL) OR ([Status] = 'Rejected' AND [DecidedByUserId] IS NOT NULL AND [DecidedAtUtc] IS NOT NULL AND [ApprovedRoleId] IS NULL));",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'users.membership.approve') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1103-4d00-8000-000000000001', 'users.membership.approve', N'تأیید درخواست عضویت در شرکت', N'اجازه مشاهده و تعیین تکلیف درخواست عضویت در شرکت مقصد.', 21000, SYSDATETIME());",
        ],
        [
            "IF EXISTS (SELECT 1 FROM [CompanyMembershipRequests]) THROW 51000, 'Rollback blocked: export or retain membership request history before dropping CompanyMembershipRequests.', 1;",
            "DELETE FROM [PermissionDefinitions] WHERE [Id] = 'f47a2026-1103-4d00-8000-000000000001' AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);",
        ],
    ),
    "20261103141500": (
        [
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'users.list') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1103-4d00-8000-000000000002', 'users.list', N'مشاهده کاربران شرکت', N'اجازه مشاهده فهرست کاربران دارای عضویت در همین شرکت؛ بدون دسترسی به سایر شرکت‌ها یا اطلاعات امنیتی.', 21001, SYSDATETIME());",
        ],
        [
            "DELETE FROM [PermissionDefinitions] WHERE [Id] = 'f47a2026-1103-4d00-8000-000000000002' AND [Code] = 'users.list' AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);",
        ],
    ),
    "20261104174711": (_seed_permission_statements(), _unseed_permission_statements()),
    "20261104200301": (
        HR_ORGANIZATIONAL_STRUCTURE_CONSTRAINTS + _seed_hr_permission_statements(),
        _unseed_hr_permission_statements(),
    ),
    # D-078: company-scoped permission for creating a user for (or adding an existing
    # account to) the route company. Data-only and idempotent; no role receives the
    # code automatically.
    "20261110120000": (
        [
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'users.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1103-4d00-8000-000000000003', 'users.create', N'ایجاد کاربر برای شرکت', N'اجازه ایجاد حساب کاربری جدید یا افزودن حساب موجود به همین شرکت؛ عضویت همان شرکت فعال می‌شود اما هیچ نقش، مجوز یا دسترسی سال/دوره‌ای تخصیص نمی‌یابد (D-078).', 21007, SYSDATETIME());",
        ],
        [
            "DELETE FROM [PermissionDefinitions] WHERE [Id] = 'f47a2026-1103-4d00-8000-000000000003' AND [Code] = 'users.create' AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);",
        ],
    ),
    # AddCompanySetupRecords (Issue #392): the vendor-signed CompanyReference must compare
    # binary (vendor review L-2). The re-collation runs before the unique index is built, so
    # the index inherits the binary collation; Down drops the whole table.
    "20261116070805": (
        [
            "ALTER TABLE [CompanySetupRecords] ALTER COLUMN [CompanyReference] nvarchar(450) COLLATE Latin1_General_BIN2 NOT NULL;",
        ],
        [],
    ),
    # AddCompanyModuleActivations: binary-collated CHECK constraints with byte-length
    # trailing-space guards enforce exact canonical subsystem and provenance codes at the
    # SQL Server engine level; Down drops the table.
    "20261202040000": (
        [
            "ALTER TABLE [CompanyModuleActivations] ADD CONSTRAINT [CK_CompanyModuleActivations_SubsystemCode] CHECK ([SubsystemCode] COLLATE Latin1_General_BIN2 IN ('finance', 'sales', 'inventory', 'treasury', 'TRADE_IMPORT') AND DATALENGTH([SubsystemCode]) = DATALENGTH(RTRIM([SubsystemCode])));",
            "ALTER TABLE [CompanyModuleActivations] ADD CONSTRAINT [CK_CompanyModuleActivations_Source] CHECK ([Source] COLLATE Latin1_General_BIN2 IN ('Provisioning', 'Administration') AND DATALENGTH([Source]) = DATALENGTH(RTRIM([Source])));",
            "ALTER TABLE [CompanyModuleActivations] ADD CONSTRAINT [CK_CompanyModuleActivations_Timestamps] CHECK ([UpdatedAtUtc] >= [CreatedAtUtc]);",
        ],
        [],
    ),
    # AddVendorOperationalCommandInbox (D-134 item 5): the signed identifiers compare
    # binary (vendor review L-2). The columns are re-collated right after CreateTable and
    # before the indexes are built, so no index has to be dropped; Down drops the table.
    "20261204070514": (
        [
            "ALTER TABLE [VendorOperationalCommandInbox] ALTER COLUMN [InstallationId] nvarchar(128) COLLATE Latin1_General_BIN2 NOT NULL;",
            "ALTER TABLE [VendorOperationalCommandInbox] ALTER COLUMN [CustomerReference] nvarchar(128) COLLATE Latin1_General_BIN2 NOT NULL;",
            "ALTER TABLE [VendorOperationalCommandInbox] ALTER COLUMN [CompanyReference] nvarchar(128) COLLATE Latin1_General_BIN2 NULL;",
            "ALTER TABLE [VendorOperationalCommandInbox] ALTER COLUMN [Nonce] nvarchar(128) COLLATE Latin1_General_BIN2 NOT NULL;",
        ],
        [],
    ),
    # SeedTradeBusinessProfilePermissions (S3-1): the business-profile permission
    # catalog rows (view and publish) are data-only and idempotent; no role receives
    # them automatically. Down removes only rows that no role references.
    "20261204120000": (
        [
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.business-profile.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000047', 'trade.form.business-profile.view', N'مشاهده پروفایل فعالیت بازرگانی', N'اجازه مشاهده پروفایل فعالیت بازرگانی و تاریخچهٔ نسخه‌های آن در ماژول بازرگانی خارجی.', 20046, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'trade.form.business-profile.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1031-4d00-8000-000000000048', 'trade.form.business-profile.create', N'انتشار نسخهٔ پروفایل فعالیت بازرگانی', N'اجازه انتشار نسخهٔ جدید پروفایل فعالیت بازرگانی در ماژول بازرگانی خارجی؛ نسخهٔ منتشرشده تغییرناپذیر است.', 20047, SYSDATETIME());",
        ],
        [
            "DELETE FROM [PermissionDefinitions] WHERE (([Id] = 'f47a2026-1031-4d00-8000-000000000047' AND [Code] = 'trade.form.business-profile.view') OR ([Id] = 'f47a2026-1031-4d00-8000-000000000048' AND [Code] = 'trade.form.business-profile.create')) AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);",
        ],
    ),
    "20261230064531": (
        [
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.tax-ids.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000001', 'inventory.tax-ids.view', N'مشاهده شناسه‌های مالیاتی', N'اجازه مشاهده فهرست، جزئیات، سوابق و خروجی Excel شناسه‌های مالیاتی.', 30022, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.tax-ids.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000002', 'inventory.tax-ids.create', N'تعریف شناسه مالیاتی', N'اجازه تعریف شناسه مالیاتی و دریافت آن از Excel.', 30023, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.tax-ids.edit') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000003', 'inventory.tax-ids.edit', N'ویرایش شناسه مالیاتی', N'اجازه ویرایش شناسه مالیاتی.', 30024, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.tax-ids.deactivate') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000004', 'inventory.tax-ids.deactivate', N'تغییر وضعیت شناسه مالیاتی', N'اجازه فعال، معلق یا غیرفعال کردن شناسه مالیاتی.', 30025, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.tax-ids.delete') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000005', 'inventory.tax-ids.delete', N'حذف شناسه مالیاتی', N'اجازه حذف شناسه مالیاتی استفاده‌نشده.', 30026, SYSDATETIME());",
        ],
        [
            "DELETE FROM [PermissionDefinitions] WHERE [Id] IN ('f47a2026-1230-4d00-8000-000000000001', 'f47a2026-1230-4d00-8000-000000000002', 'f47a2026-1230-4d00-8000-000000000003', 'f47a2026-1230-4d00-8000-000000000004', 'f47a2026-1230-4d00-8000-000000000005') AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);",
        ],
    ),
    "20261230074033": (
        [
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.attributes.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000011', 'inventory.attributes.view', N'مشاهده ویژگی‌های کالا', N'اجازه مشاهده مقدارهای ویژگی و سوابق آن‌ها.', 30027, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.attributes.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000012', 'inventory.attributes.create', N'تعریف ویژگی کالا', N'اجازه تعریف مقدار ویژگی.', 30028, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.attributes.edit') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000013', 'inventory.attributes.edit', N'ویرایش ویژگی کالا', N'اجازه ویرایش مقدار ویژگی.', 30029, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.attributes.deactivate') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000014', 'inventory.attributes.deactivate', N'تغییر وضعیت ویژگی کالا', N'اجازه فعال، معلق یا غیرفعال کردن مقدار ویژگی.', 30030, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.attributes.delete') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000015', 'inventory.attributes.delete', N'حذف ویژگی کالا', N'اجازه حذف مقدار ویژگی استفاده‌نشده.', 30031, SYSDATETIME());",
        ],
        [
            "DELETE FROM [PermissionDefinitions] WHERE [Id] IN ('f47a2026-1230-4d00-8000-000000000011', 'f47a2026-1230-4d00-8000-000000000012', 'f47a2026-1230-4d00-8000-000000000013', 'f47a2026-1230-4d00-8000-000000000014', 'f47a2026-1230-4d00-8000-000000000015') AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);",
        ],
    ),
    "20261230093612": (
        [
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.goods.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000021', 'inventory.goods.view', N'مشاهده کالا', N'اجازه مشاهده کالاها، گروه‌های کالا و سوابق آن‌ها.', 30032, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.goods.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000022', 'inventory.goods.create', N'تعریف کالا', N'اجازه تعریف کالا و گروه کالا.', 30033, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.goods.edit') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000023', 'inventory.goods.edit', N'ویرایش کالا', N'اجازه ویرایش کالا و گروه کالا.', 30034, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.goods.deactivate') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000024', 'inventory.goods.deactivate', N'تغییر وضعیت کالا', N'اجازه فعال یا غیرفعال کردن کالا و گروه کالا.', 30035, SYSDATETIME());",
            "IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.goods.delete') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000025', 'inventory.goods.delete', N'حذف کالا', N'اجازه حذف کالا و گروه کالای استفاده‌نشده.', 30036, SYSDATETIME());",
            "EXEC(N'CREATE TRIGGER [TR_InventoryGoodsGroups_FiscalPeriodGuard] ON [InventoryGoodsGroups] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[FiscalPeriodId] <> d.[FiscalPeriodId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT [FiscalPeriodId] FROM inserted UNION SELECT [FiscalPeriodId] FROM deleted; DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; END');",
        ],
        [
            "DROP TRIGGER IF EXISTS [TR_InventoryGoodsGroups_FiscalPeriodGuard];",
            "DELETE FROM [PermissionDefinitions] WHERE [Id] IN ('f47a2026-1230-4d00-8000-000000000021', 'f47a2026-1230-4d00-8000-000000000022', 'f47a2026-1230-4d00-8000-000000000023', 'f47a2026-1230-4d00-8000-000000000024', 'f47a2026-1230-4d00-8000-000000000025') AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);",
        ],
    ),
    "20261230103332": (
        [
            "EXEC(N'CREATE TRIGGER [TR_InventoryGoodsItems_FiscalPeriodGuard] ON [InventoryGoodsItems] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[FiscalPeriodId] <> d.[FiscalPeriodId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT [FiscalPeriodId] FROM inserted UNION SELECT [FiscalPeriodId] FROM deleted; DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; END');",
        ],
        [
            "DROP TRIGGER IF EXISTS [TR_InventoryGoodsItems_FiscalPeriodGuard];",
        ],
    ),
}
CURRENT_MIGRATION_EPILOGUE, CURRENT_MIGRATION_DOWN_PRELUDE = HAND_WRITTEN_SQL.get(
    CURRENT_MIGRATION_ID, ([], [])
)

# The version of the Entity Framework Core packages of the solution. It is written into the
# "ProductVersion" annotation of the model snapshot, exactly like the EF Core tools do.
PRODUCT_VERSION = "10.0.16"

INDENT = "    "

# The delete behaviors of the model and the referential actions of the migration.
DELETE_BEHAVIOR_TO_REFERENTIAL_ACTION = {
    "Cascade": "Cascade",
    "Restrict": "Restrict",
    "NoAction": "NoAction",
    "SetNull": "SetNull",
    "SetDefault": "SetDefault",
    "ClientSetNull": None,
    "ClientCascade": None,
    "ClientNoAction": None,
}


class GenerationError(Exception):
    """Raised when the model cannot be turned into a migration."""


# --------------------------------------------------------------------------------------
# Helpers
# --------------------------------------------------------------------------------------


def literal(value: str) -> str:
    """Renders a C# string literal."""
    escaped = value.replace("\\", "\\\\").replace('"', '\\"')
    return f'"{escaped}"'


def lambda_expression(columns: list[str]) -> str:
    """Renders the lambda of the migration operations, for example 'x => x.Id'."""
    if len(columns) == 1:
        return f"x => x.{columns[0]}"
    return "x => new { " + ", ".join(f"x.{column}" for column in columns) + " }"


def array_literal(values: list[str]) -> str:
    """Renders a C# array literal, for example 'new[] { "Id", "TenantId" }'."""
    return "new[] { " + ", ".join(literal(value) for value in values) + " }"


def clr_type_name(clr_type: str) -> str:
    """Renders the short name of a CLR type, as the EF Core code generator does."""
    return {
        "System.Guid": "Guid",
        "System.DateTime": "DateTime",
        "System.String": "string",
        "System.Boolean": "bool",
        "System.Int32": "int",
        "System.Int64": "long",
        "System.Int16": "short",
        "System.Byte": "byte",
        "System.Byte[]": "byte[]",
        "System.Single": "float",
        "System.Double": "double",
        "System.Decimal": "decimal",
    }.get(clr_type, clr_type.split(".")[-1])


def table_order(entities: list[dict[str, Any]]) -> list[dict[str, Any]]:
    """Sorts the tables so that a principal table is created before its dependent.

    EF Core uses a breadth first topological sort (Kahn's algorithm) over the
    foreign keys of the tables that are created by the migration. The same
    algorithm is implemented here, the model order is used as the tie breaker.
    """
    by_table = {entity["table"]: entity for entity in entities}
    successors: dict[str, list[str]] = {entity["table"]: [] for entity in entities}
    predecessors: dict[str, int] = {entity["table"]: 0 for entity in entities}

    for entity in entities:
        for foreign_key in entity["foreign_keys"]:
            principal = foreign_key["principal_table"]
            dependent = foreign_key["dependent"]
            if principal == dependent or principal not in by_table:
                continue
            successors[principal].append(dependent)
            predecessors[dependent] += 1

    queue = [entity["table"] for entity in entities if predecessors[entity["table"]] == 0]
    ordered: list[str] = []
    while queue:
        table = queue.pop(0)
        ordered.append(table)
        for successor in successors[table]:
            predecessors[successor] -= 1
            if predecessors[successor] == 0:
                queue.append(successor)

    if len(ordered) != len(entities):
        raise GenerationError("The foreign keys of the model contain a cycle.")

    return [by_table[table] for table in ordered]


def default_index_name(entity: dict[str, Any], index: dict[str, Any]) -> str:
    """The name EF Core derives for an index: 'IX_{table}_{columns}'."""
    return "IX_{}_{}".format(entity["table"], "_".join(index["columns"]))


def default_primary_key_name(entity: dict[str, Any]) -> str:
    """The name EF Core derives for a primary key: 'PK_{table}'."""
    return f"PK_{entity['table']}"


def default_alternate_key_name(entity: dict[str, Any], columns: list[str]) -> str:
    """The name EF Core derives for an alternate key: 'AK_{table}_{columns}'."""
    return "AK_{}_{}".format(entity["table"], "_".join(columns))


def default_foreign_key_name(foreign_key: dict[str, Any]) -> str:
    """The name EF Core derives for a foreign key: 'FK_{dependent}_{principal}_{columns}'."""
    return "FK_{}_{}_{}".format(
        foreign_key["dependent"],
        foreign_key["principal_table"],
        "_".join(foreign_key["columns"]),
    )


# The names below are the names of the model: a name pinned in the configuration
# (HasName, HasDatabaseName, HasConstraintName) or else the derived default.


def index_name(entity: dict[str, Any], index: dict[str, Any]) -> str:
    return index.get("name") or default_index_name(entity, index)


def primary_key_name(entity: dict[str, Any]) -> str:
    return entity.get("primary_key_name") or default_primary_key_name(entity)


def alternate_key_name(entity: dict[str, Any], columns: list[str]) -> str:
    for key, name in zip(entity["alternate_keys"], entity.get("alternate_key_names") or []):
        if list(key) == list(columns) and name:
            return name
    return default_alternate_key_name(entity, columns)


def foreign_key_name(foreign_key: dict[str, Any]) -> str:
    return foreign_key.get("name") or default_foreign_key_name(foreign_key)


# --------------------------------------------------------------------------------------
# The migration
# --------------------------------------------------------------------------------------


def generate_create_table(entity: dict[str, Any], lines: list[str]) -> None:
    """Renders the 'CreateTable' operation of a table."""
    lines.append(f'{INDENT * 3}migrationBuilder.CreateTable(')
    lines.append(f'{INDENT * 4}name: {literal(entity["table"])},')
    lines.append(f"{INDENT * 4}columns: table => new")
    lines.append(f"{INDENT * 4}{{")
    for column in entity["columns"]:
        arguments = [f'type: {literal(column["store_type"])}']
        if column["unicode"] is False:
            arguments.append("unicode: false")
        if column["max_length"] is not None:
            arguments.append(f'maxLength: {column["max_length"]}')
        arguments.append(f'nullable: {"true" if column["nullable"] else "false"}')
        lines.append(
            f'{INDENT * 5}{column["name"]} = table.Column<{clr_type_name(column["provider_clr_type"])}>'
            f"({', '.join(arguments)}),"
        )
    lines.append(f"{INDENT * 4}}},")
    lines.append(f"{INDENT * 4}constraints: table =>")
    lines.append(f"{INDENT * 4}{{")
    if entity["primary_key"]:
        lines.append(
            f'{INDENT * 5}table.PrimaryKey({literal(primary_key_name(entity))}, '
            f"{lambda_expression(entity['primary_key'])});"
        )
    for alternate_key in entity["alternate_keys"]:
        lines.append(
            f'{INDENT * 5}table.UniqueConstraint({literal(alternate_key_name(entity, alternate_key))}, '
            f"{lambda_expression(alternate_key)});"
        )
    for foreign_key in entity["foreign_keys"]:
        lines.append(f"{INDENT * 5}table.ForeignKey(")
        column_argument = (
            "column" if len(foreign_key["columns"]) == 1 else "columns"
        )
        arguments = [
            f'name: {literal(foreign_key_name(foreign_key))}',
            f'{column_argument}: {lambda_expression(foreign_key["columns"])}',
            f'principalTable: {literal(foreign_key["principal_table"])}',
        ]
        # EF Core 10 expects the name of the principal column, not a lambda.
        if len(foreign_key["principal_columns"]) == 1:
            arguments.append(
                f'principalColumn: {literal(foreign_key["principal_columns"][0])}'
            )
        else:
            arguments.append(
                f'principalColumns: {array_literal(foreign_key["principal_columns"])}'
            )
        referential_action = DELETE_BEHAVIOR_TO_REFERENTIAL_ACTION.get(
            foreign_key["on_delete"]
        )
        if referential_action is not None:
            arguments.append(f"onDelete: ReferentialAction.{referential_action}")
        lines.append(f"{INDENT * 6}{arguments[0]},")
        for argument in arguments[1:]:
            lines.append(f"{INDENT * 6}{argument},")
        lines[-1] = lines[-1][: -1] + ");"
    lines.append(f"{INDENT * 4}}});")


def generate_create_index(entity: dict[str, Any], index: dict[str, Any], lines: list[str]) -> None:
    """Renders the 'CreateIndex' operation of an index."""
    lines.append(f"{INDENT * 3}migrationBuilder.CreateIndex(")
    arguments = [
        f'name: {literal(index_name(entity, index))}',
        f'table: {literal(entity["table"])}',
    ]
    if len(index["columns"]) == 1:
        arguments.append(f'column: {literal(index["columns"][0])}')
    else:
        arguments.append(f'columns: {array_literal(index["columns"])}')
    if index["unique"]:
        arguments.append("unique: true")
    if index["filter"]:
        arguments.append(f'filter: {literal(index["filter"])}')
    lines.append(f"{INDENT * 4}{arguments[0]},")
    for argument in arguments[1:]:
        lines.append(f"{INDENT * 4}{argument},")
    lines[-1] = lines[-1][: -1] + ")"
    if index.get("clustered") is False:
        lines.append(f'{INDENT * 4}.Annotation("SqlServer:Clustered", false);')
    else:
        lines[-1] = lines[-1] + ";"


def generate_migration(entities: list[dict[str, Any]]) -> str:
    """Renders the migration file with its 'Up' and 'Down' operations.

    Historical: this is the generator that produced the published
    ``20251017120000_InitialCreate`` migration. It is kept so that the published file
    stays reviewable against the model it was generated from; ``build_files`` no longer
    calls it, because a published migration is never rewritten.
    """
    ordered = table_order(entities)

    lines: list[str] = []
    lines.append("using System;")
    lines.append("using Microsoft.EntityFrameworkCore.Migrations;")
    lines.append("")
    lines.append("#nullable disable")
    lines.append("")
    lines.append(f"namespace {MIGRATION_NAMESPACE}")
    lines.append("{")
    lines.append(f"{INDENT}/// <inheritdoc />")
    lines.append(f"{INDENT}public partial class {MIGRATION_CLASS} : Migration")
    lines.append(f"{INDENT}{{")
    lines.append(f"{INDENT * 2}/// <inheritdoc />")
    lines.append(f"{INDENT * 2}protected override void Up(MigrationBuilder migrationBuilder)")
    lines.append(f"{INDENT * 2}{{")
    for entity in ordered:
        generate_create_table(entity, lines)
        lines.append("")
    for entity in ordered:
        for index in entity["indexes"]:
            generate_create_index(entity, index, lines)
            lines.append("")
    if lines[-1] == "":
        lines.pop()
    lines.append(f"{INDENT * 2}}}")
    lines.append("")
    lines.append(f"{INDENT * 2}/// <inheritdoc />")
    lines.append(f"{INDENT * 2}protected override void Down(MigrationBuilder migrationBuilder)")
    lines.append(f"{INDENT * 2}{{")
    for entity in reversed(ordered):
        lines.append(f"{INDENT * 3}migrationBuilder.DropTable(")
        lines.append(f"{INDENT * 4}name: {literal(entity['table'])});")
        if entity is not ordered[0]:
            lines.append("")
    lines.append(f"{INDENT * 2}}}")
    lines.append(f"{INDENT}}}")
    lines.append("}")
    return "\n".join(lines) + "\n"


# --------------------------------------------------------------------------------------
# The model
# --------------------------------------------------------------------------------------


def pinned_name_call(method: str, name: str, default: str) -> str:
    """The call that writes a constraint or index name into the model.

    EF Core writes a name only when it differs from the name it derives, so a pin that
    repeats the derived name leaves the snapshot unchanged.
    """
    if name == default:
        return ""
    return f".{method}({literal(name)})"


def generate_model(entity_types: list[dict[str, Any]], indent: str) -> list[str]:
    """Renders the model of the snapshot and of the designer file.

    The shape follows the 'CSharpSnapshotGenerator' of EF Core 10.
    """
    lines: list[str] = []

    lines.append(f'{indent}modelBuilder.HasAnnotation("ProductVersion", "{PRODUCT_VERSION}");')

    for entity in entity_types:
        lines.append("")
        lines.append(f'{indent}modelBuilder.Entity({literal(entity["clr_name"])}, b =>')
        lines.append(f"{indent}{{")
        first = True
        for column in entity["columns"]:
            if not first:
                lines.append("")
            first = False
            provider_type = clr_type_name(column["snapshot_clr_type"])
            if column["nullable"] and provider_type not in {"string", "object"}:
                # A nullable value type is rendered with the nullable annotation.
                provider_type = f"{provider_type}?"
            lines.append(f'{indent}{INDENT}b.Property<{provider_type}>({literal(column["name"])})')
            if column["nullable"] is False and provider_type in {
                "string",
                "object",
                "byte[]",
            }:
                lines.append(f"{indent}{INDENT * 2}.IsRequired()")
            if column.get("is_row_version"):
                lines.append(f"{indent}{INDENT * 2}.IsRowVersion()")
            elif value_generated_on_add(entity, column):
                lines.append(f"{indent}{INDENT * 2}.ValueGeneratedOnAdd()")
            if column["max_length"] is not None:
                lines.append(f"{indent}{INDENT * 2}.HasMaxLength({column['max_length']})")
            if column["unicode"] is not None:
                # 'CSharpSnapshotGenerator.GenerateFluentApiForIsUnicode' writes the
                # annotation whenever it is present, so '.IsUnicode(true)' belongs into the
                # snapshot as well. Without it the snapshot model reports 'IsUnicode == null'
                # while the model of the code base reports 'true'.
                lines.append(
                    f"{indent}{INDENT * 2}.IsUnicode({'true' if column['unicode'] else 'false'})"
                )
            column_type = column["snapshot_column_type"] or column["store_type"]
            lines.append(f"{indent}{INDENT * 2}.HasColumnType({literal(column_type)})")
            lines[-1] = lines[-1] + ";"

        if entity["primary_key"]:
            lines.append("")
            lines.append(
                f"{indent}{INDENT}b.HasKey("
                + ", ".join(literal(column) for column in entity["primary_key"])
                + ")"
                + pinned_name_call("HasName", primary_key_name(entity), default_primary_key_name(entity))
                + ";"
            )
        for alternate_key in entity["alternate_keys"]:
            lines.append("")
            lines.append(
                f"{indent}{INDENT}b.HasAlternateKey("
                + ", ".join(literal(column) for column in alternate_key)
                + ")"
                + pinned_name_call(
                    "HasName",
                    alternate_key_name(entity, alternate_key),
                    default_alternate_key_name(entity, alternate_key),
                )
                + ";"
            )
        for index in entity["indexes"]:
            lines.append("")
            lines.append(
                f"{indent}{INDENT}b.HasIndex("
                + ", ".join(literal(column) for column in index["columns"])
                + ")"
            )
            if index["unique"]:
                lines.append(f"{indent}{INDENT * 2}.IsUnique()")
            pinned = pinned_name_call(
                "HasDatabaseName", index_name(entity, index), default_index_name(entity, index)
            )
            if pinned:
                lines.append(f"{indent}{INDENT * 2}{pinned.lstrip()}")
            if index.get("clustered") is False:
                lines.append(
                    f'{indent}{INDENT * 2}.HasAnnotation("SqlServer:Clustered", false)'
                )
            if index["filter"]:
                lines.append(f"{indent}{INDENT * 2}.HasFilter({literal(index['filter'])})")
            lines[-1] = lines[-1] + ";"

        lines.append("")
        if entity["triggers"]:
            # The EF Core form of a table with triggers, and the annotation it adds for SQL Server.
            lines.append(f'{indent}{INDENT}b.ToTable({literal(entity["table"])}, null, t =>')
            lines.append(f"{indent}{INDENT * 2}{{")
            for trigger in entity["triggers"]:
                lines.append(f"{indent}{INDENT * 3}t.HasTrigger({literal(trigger)});")
            lines.append(f"{indent}{INDENT * 2}}});")
            lines.append("")
            lines.append(f'{indent}{INDENT}b.HasAnnotation("SqlServer:UseSqlOutputClause", false);')
        else:
            lines.append(f'{indent}{INDENT}b.ToTable({literal(entity["table"])});')
        lines.append(f"{indent}}});")

    # The relationships of the dependent entities.
    for entity in entity_types:
        if not entity["foreign_keys"]:
            continue
        lines.append("")
        lines.append(f'{indent}modelBuilder.Entity({literal(entity["clr_name"])}, b =>')
        lines.append(f"{indent}{{")
        ordered_foreign_keys = entity["foreign_keys"]
        for foreign_key in ordered_foreign_keys:
            principal = f'{literal(foreign_key["principal_entity"])}'
            if foreign_key["dependent_navigation"]:
                principal += f', {literal(foreign_key["dependent_navigation"])}'
            else:
                # A relationship without a navigation on the dependent side.
                principal += ", null"
            if foreign_key is not ordered_foreign_keys[0]:
                lines.append("")
            lines.append(f"{indent}{INDENT}b.HasOne({principal})")
            if foreign_key["principal_navigation"]:
                lines.append(
                    f"{indent}{INDENT * 2}.WithMany({literal(foreign_key['principal_navigation'])})"
                )
            else:
                lines.append(f"{indent}{INDENT * 2}.WithMany()")
            lines.append(
                f"{indent}{INDENT * 2}.HasForeignKey("
                + ", ".join(literal(column) for column in foreign_key["columns"])
                + ")"
            )
            pinned = pinned_name_call(
                "HasConstraintName",
                foreign_key_name(foreign_key),
                default_foreign_key_name(foreign_key),
            )
            if pinned:
                lines.append(f"{indent}{INDENT * 2}{pinned.lstrip()}")
            principal_key = foreign_key["principal_columns"]
            principal_primary_key = next(
                (
                    candidate["primary_key"]
                    for candidate in entity_types
                    if candidate["clr_name"] == foreign_key["principal_entity"]
                ),
                None,
            )
            if principal_key != principal_primary_key:
                lines.append(
                    f"{indent}{INDENT * 2}.HasPrincipalKey("
                    + ", ".join(literal(column) for column in principal_key)
                    + ")"
                )
            if foreign_key["on_delete"] != "ClientSetNull":
                lines.append(
                    f"{indent}{INDENT * 2}.OnDelete(DeleteBehavior.{foreign_key['on_delete']})"
                )
            if foreign_key["required"]:
                lines.append(f"{indent}{INDENT * 2}.IsRequired()")
            lines[-1] = lines[-1] + ";"
        lines.append(f"{indent}}});")

    # The navigations of the principal entities.
    principal_navigations: dict[str, list[str]] = {}
    for entity in entity_types:
        for foreign_key in entity["foreign_keys"]:
            navigation = foreign_key["principal_navigation"]
            if not navigation:
                continue
            principal_navigations.setdefault(foreign_key["principal_entity"], []).append(
                navigation
            )

    for entity in entity_types:
        navigations = principal_navigations.get(entity["clr_name"], [])
        if not navigations:
            continue
        lines.append("")
        lines.append(f'{indent}modelBuilder.Entity({literal(entity["clr_name"])}, b =>')
        lines.append(f"{indent}{{")
        for navigation in navigations:
            lines.append(f'{indent}{INDENT}b.Navigation({literal(navigation)});')
        lines.append(f"{indent}}});")

    return lines


def generate_snapshot(entity_types: list[dict[str, Any]]) -> str:
    """Renders the model snapshot file."""
    lines: list[str] = []
    lines.append("// <auto-generated />")
    lines.append("using System;")
    lines.append("using Data;")
    lines.append("using Microsoft.EntityFrameworkCore;")
    lines.append("using Microsoft.EntityFrameworkCore.Infrastructure;")
    lines.append("using Microsoft.EntityFrameworkCore.Storage.ValueConversion;")
    lines.append("")
    lines.append("#nullable disable")
    lines.append("")
    lines.append(f"namespace {MIGRATION_NAMESPACE}")
    lines.append("{")
    lines.append(f"{INDENT}[DbContext(typeof({CONTEXT_TYPE}))]")
    lines.append(f"{INDENT}partial class {SNAPSHOT_CLASS} : ModelSnapshot")
    lines.append(f"{INDENT}{{")
    lines.append(f"{INDENT * 2}protected override void BuildModel(ModelBuilder modelBuilder)")
    lines.append(f"{INDENT * 2}{{")
    lines.append(f"{INDENT * 3}#pragma warning disable 612, 618")
    lines.extend(generate_model(entity_types, INDENT * 3))
    lines.append(f"{INDENT * 3}#pragma warning restore 612, 618")
    lines.append(f"{INDENT * 2}}}")
    lines.append(f"{INDENT}}}")
    lines.append("}")
    return "\n".join(lines) + "\n"


def generate_designer(entity_types: list[dict[str, Any]]) -> str:
    """Renders the designer file of the migration."""
    lines: list[str] = []
    lines.append("// <auto-generated />")
    lines.append("using System;")
    lines.append("using Data;")
    lines.append("using Microsoft.EntityFrameworkCore;")
    lines.append("using Microsoft.EntityFrameworkCore.Infrastructure;")
    lines.append("using Microsoft.EntityFrameworkCore.Migrations;")
    lines.append("using Microsoft.EntityFrameworkCore.Storage.ValueConversion;")
    lines.append("")
    lines.append("#nullable disable")
    lines.append("")
    lines.append(f"namespace {MIGRATION_NAMESPACE}")
    lines.append("{")
    lines.append(f"{INDENT}[DbContext(typeof({CONTEXT_TYPE}))]")
    lines.append(f"{INDENT}[Migration({literal(MIGRATION_ID + '_' + MIGRATION_NAME)})]")
    lines.append(f"{INDENT}partial class {MIGRATION_CLASS}")
    lines.append(f"{INDENT}{{")
    lines.append(f"{INDENT * 2}/// <inheritdoc />")
    lines.append(f"{INDENT * 2}protected override void BuildTargetModel(ModelBuilder modelBuilder)")
    lines.append(f"{INDENT * 2}{{")
    lines.append(f"{INDENT * 3}#pragma warning disable 612, 618")
    lines.extend(generate_model(entity_types, INDENT * 3))
    lines.append(f"{INDENT * 3}#pragma warning restore 612, 618")
    lines.append(f"{INDENT * 2}}}")
    lines.append(f"{INDENT}}}")
    lines.append("}")
    return "\n".join(lines) + "\n"


# --------------------------------------------------------------------------------------
# Entry point
# --------------------------------------------------------------------------------------


def generate_migration(
    operations: list[dict[str, Any]],
    migration_class: str,
    prelude: list[str],
    epilogue: list[str] | None = None,
    down_prelude: list[str] | None = None,
) -> str:
    """Renders a migration that applies the difference of the two models."""
    lines: list[str] = []
    lines.append("using System;")
    lines.append("using Microsoft.EntityFrameworkCore.Migrations;")
    lines.append("")
    lines.append("#nullable disable")
    lines.append("")
    lines.append(f"namespace {MIGRATION_NAMESPACE}")
    lines.append("{")
    lines.append(f"{INDENT}/// <inheritdoc />")
    lines.append(f"{INDENT}public partial class {migration_class} : Migration")
    lines.append(f"{INDENT}{{")
    lines.append(f"{INDENT * 2}/// <inheritdoc />")
    lines.append(f"{INDENT * 2}protected override void Up(MigrationBuilder migrationBuilder)")
    lines.append(f"{INDENT * 2}{{")
    for statement in prelude:
        lines.append(f"{INDENT * 3}migrationBuilder.Sql({literal(statement)});")
        lines.append("")
    lines.extend(mm.render_up(operations, INDENT * 3))
    for statement in epilogue or []:
        lines.append("")
        lines.append(f"{INDENT * 3}migrationBuilder.Sql({literal(statement)});")
    lines.append(f"{INDENT * 2}}}")
    lines.append("")
    lines.append(f"{INDENT * 2}/// <inheritdoc />")
    lines.append(f"{INDENT * 2}protected override void Down(MigrationBuilder migrationBuilder)")
    lines.append(f"{INDENT * 2}{{")
    for statement in down_prelude or []:
        lines.append(f"{INDENT * 3}migrationBuilder.Sql({literal(statement)});")
        lines.append("")
    lines.extend(mm.render_up(mm.reverse_operations(operations), INDENT * 3))
    lines.append(f"{INDENT * 2}}}")
    lines.append(f"{INDENT}}}")
    lines.append("}")
    return "\n".join(lines) + "\n"


def generate_migration_designer(
    entity_types: list[dict[str, Any]],
    migration_id: str,
    migration_name: str,
    migration_class: str,
) -> str:
    """Renders the designer file of a migration that applies a model difference."""
    lines: list[str] = []
    lines.append("// <auto-generated />")
    lines.append("using System;")
    lines.append("using Data;")
    lines.append("using Microsoft.EntityFrameworkCore;")
    lines.append("using Microsoft.EntityFrameworkCore.Infrastructure;")
    lines.append("using Microsoft.EntityFrameworkCore.Migrations;")
    lines.append("using Microsoft.EntityFrameworkCore.Storage.ValueConversion;")
    lines.append("")
    lines.append("#nullable disable")
    lines.append("")
    lines.append(f"namespace {MIGRATION_NAMESPACE}")
    lines.append("{")
    lines.append(f"{INDENT}[DbContext(typeof({CONTEXT_TYPE}))]")
    lines.append(f"{INDENT}[Migration({literal(migration_id + '_' + migration_name)})]")
    lines.append(f"{INDENT}partial class {migration_class}")
    lines.append(f"{INDENT}{{")
    lines.append(f"{INDENT * 2}/// <inheritdoc />")
    lines.append(f"{INDENT * 2}protected override void BuildTargetModel(ModelBuilder modelBuilder)")
    lines.append(f"{INDENT * 2}{{")
    lines.append(f"{INDENT * 3}#pragma warning disable 612, 618")
    lines.extend(generate_model(entity_types, INDENT * 3))
    lines.append(f"{INDENT * 3}#pragma warning restore 612, 618")
    lines.append(f"{INDENT * 2}}}")
    lines.append(f"{INDENT}}}")
    lines.append("}")
    return "\n".join(lines) + "\n"


def compute_operations_from_previous_migration(repository_root: str) -> list[dict[str, Any]]:
    """Computes the operations of the most recent migration.

    Every migration that came before is published: it describes the schema as it was when
    it was applied and it is never rewritten. The difference is therefore computed
    between the model of the designer file of the previous migration and the model of the
    code base, which is exactly the comparison that 'dotnet ef
    migrations has-pending-model-changes' makes between the model snapshot and the model.
    """
    model = derive_model(repository_root)
    current = mm.normalize_derived_model(model)
    designer_path = os.path.join(
        repository_root,
        MIGRATIONS_DIRECTORY,
        f"{DELTA_MIGRATION_ID}_{DELTA_MIGRATION_NAME}.Designer.cs",
    )
    published = mm.parse_generated_model(mm.read_text(designer_path))
    return mm.compute_operations(published, current)


def build_files(repository_root: str) -> dict[str, str]:
    """Builds the content of every generated file.

    The files of the published 'InitialCreate' migration are *not* part of the result.
    They are historical: like EF Core, this generator only writes the model snapshot and
    the files of the newest migration.
    """
    model = derive_model(repository_root)
    entities = model["entities"]

    # EF Core discovers the entity types of the DbSet properties first and the
    # entity types that are only known by a configuration afterwards.
    db_set_order = model.get("db_set_order", [])
    order = {clr_name: index for index, clr_name in enumerate(db_set_order)}
    entity_types = sorted(
        entities,
        key=lambda entity: (order.get(entity["clr_name"], len(order)), entity["clr_name"]),
    )

    # Only the files of the most recent migration and the model snapshot are generated.
    # The files of the migrations that came before it are published history.
    files: dict[str, str] = {}
    if not CURRENT_MIGRATION_WRITTEN_BY_EF_TOOLS:
        files[f"{CURRENT_MIGRATION_ID}_{CURRENT_MIGRATION_NAME}.cs"] = generate_migration(
            compute_operations_from_previous_migration(repository_root),
            CURRENT_MIGRATION_CLASS,
            CURRENT_MIGRATION_PRELUDE,
            CURRENT_MIGRATION_EPILOGUE,
            CURRENT_MIGRATION_DOWN_PRELUDE,
        )
    return files | {
        f"{CURRENT_MIGRATION_ID}_{CURRENT_MIGRATION_NAME}.Designer.cs": generate_migration_designer(
            entity_types,
            CURRENT_MIGRATION_ID,
            CURRENT_MIGRATION_NAME,
            CURRENT_MIGRATION_CLASS,
        ),
        f"{SNAPSHOT_CLASS}.cs": generate_snapshot(entity_types),
    }


MIGRATION_SOURCE_FILE = re.compile(r"^(?P<id>\d{14})_(?P<name>\w+)\.cs$")
RAW_SQL_CALL = re.compile(r"migrationBuilder\s*\.\s*Sql\s*\(")
REVIEWED_SQL_CALL = re.compile(r'migrationBuilder\.Sql\("(?:[^"\\]|\\.)*"\);')


def check_reviewed_sql(directory: str) -> list[str]:
    """Every migration of the directory contains exactly its reviewed raw SQL, nothing else.

    * A migration without an entry in 'HAND_WRITTEN_SQL' must not contain raw SQL.
    * The statements of a listed migration must be exactly the reviewed ones, in the right
      method and order; a call in any other form (verbatim, interpolated, with extra
      arguments) is refused because it can not be compared.
    * The newest migration of the directory must be the one of 'CURRENT_MIGRATION_*', so the
      constants can not silently fall behind a new migration.
    """
    problems: list[str] = []
    migrations: dict[str, str] = {}
    for file_name in sorted(os.listdir(directory)):
        match = MIGRATION_SOURCE_FILE.match(file_name)
        if match:
            migrations[match.group("id")] = file_name

    if not migrations:
        return ["No migration was found."]
    newest = max(migrations)
    if newest != CURRENT_MIGRATION_ID:
        problems.append(
            f"The newest migration is {migrations[newest]} but CURRENT_MIGRATION_* names "
            f"{CURRENT_MIGRATION_ID}_{CURRENT_MIGRATION_NAME}; advance the constants "
            "(and verify_migration_model.py reads the chain from the directory)."
        )
    for migration_id in sorted(set(HAND_WRITTEN_SQL) - set(migrations)):
        problems.append(
            f"HAND_WRITTEN_SQL lists the migration {migration_id} but its file is missing."
        )

    for migration_id, file_name in sorted(migrations.items()):
        with open(os.path.join(directory, file_name), encoding="utf-8") as file:
            source = file.read()
        down_start = source.find("protected override void Down(")
        if down_start < 0:
            problems.append(f"{file_name}: the migration declares no Down method.")
            continue
        up_wanted, down_wanted = HAND_WRITTEN_SQL.get(migration_id, ([], []))
        if migration_id == CURRENT_MIGRATION_ID:
            up_wanted = CURRENT_MIGRATION_PRELUDE + list(up_wanted)
        sections = {
            "Up": (source[:down_start], up_wanted),
            "Down": (source[down_start:], down_wanted),
        }
        for method, (body, wanted) in sections.items():
            found = [match.group(0) for match in REVIEWED_SQL_CALL.finditer(body)]
            calls = len(RAW_SQL_CALL.findall(body))
            expected = [f"migrationBuilder.Sql({literal(statement)});" for statement in wanted]
            if calls != len(found):
                problems.append(
                    f"{file_name}: {method} contains a raw SQL call in a form that can not be "
                    "compared with the reviewed statements (fail-closed)."
                )
            elif found != expected:
                problems.append(
                    f"{file_name}: the SQL statements of {method} differ from the reviewed "
                    "list: a statement is missing, added, altered or out of order (found "
                    f"{len(found)}, expected {len(expected)})."
                )
    return problems


def check_declared_triggers(repository_root: str) -> list[str]:
    """A trigger the model declares (HasTrigger) must be created by reviewed SQL of a migration.

    EF Core creates no trigger itself, so a declaration alone would promise a guard the
    database does not have.
    """
    entities = derive_model(repository_root)["entities"]
    declared = sorted((entity["table"], name) for entity in entities for name in entity["triggers"])
    snapshot = os.path.join(repository_root, MIGRATIONS_DIRECTORY, f"{SNAPSHOT_CLASS}.cs")
    recorded, table = [], None
    with open(snapshot, encoding="utf-8-sig") as handle:
        # A trigger belongs to the table of the ToTable call it is declared in.
        for match in re.finditer(r'\.ToTable\("(\w+)"|\.HasTrigger\("(\w+)"\)', handle.read()):
            if match.group(1):
                table = match.group(1)
            else:
                recorded.append((table, match.group(2)))
    mismatch = [] if sorted(recorded) == declared else [
        "The triggers of the model snapshot differ from the ones the configurations declare: "
        f"{sorted(set(recorded) ^ set(declared))}."
    ]
    # The other direction: a trigger the reviewed SQL leaves in the database must stay declared,
    # or EF Core writes with an OUTPUT clause that SQL Server refuses on that table.
    active = set()
    for migration in sorted(HAND_WRITTEN_SQL):
        for statement in HAND_WRITTEN_SQL[migration][0]:
            dropped = set(re.findall(r"DROP TRIGGER (?:IF EXISTS )?\[(\w+)\]", statement))
            active = {pair for pair in active if pair[1] not in dropped}
            active.update((table, name) for name, table in re.findall(r"CREATE TRIGGER \[(\w+)\] ON \[(\w+)\]", statement))
    undeclared = [
        f"The reviewed SQL leaves the trigger '{name}' on '{table}', but no configuration declares it."
        for table, name in sorted(active - set(declared))
    ]
    return mismatch + undeclared + [
        f"The model declares the trigger '{name}' of '{table}', but no reviewed SQL creates it."
        for table, name in declared
        if (table, name) not in active
    ]


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo-root", default=".")
    parser.add_argument(
        "--check",
        action="store_true",
        help="Only verify that the committed files are up to date.",
    )
    arguments = parser.parse_args(argv)

    files = build_files(arguments.repo_root)
    directory = os.path.join(arguments.repo_root, MIGRATIONS_DIRECTORY)

    if arguments.check:
        problems = []
        for name, content in files.items():
            path = os.path.join(directory, name)
            if not os.path.exists(path):
                problems.append(f"{name} is missing.")
                continue

            # This data-only migration leaves the last EF-generated designer and snapshot
            # unchanged. The Python generator intentionally does not rewrite those
            # artifacts; verify_migration_model.py and dotnet ef
            # migrations has-pending-model-changes verify them against the runtime model.
            if CURRENT_MIGRATION_WRITTEN_BY_EF_TOOLS and name in {
                f"{CURRENT_MIGRATION_ID}_{CURRENT_MIGRATION_NAME}.Designer.cs",
                f"{SNAPSHOT_CLASS}.cs",
            }:
                continue

            with open(path, encoding="utf-8") as file:
                committed = file.read()
            if committed != content:
                problems.append(f"{name} is out of date.")
                diff = difflib.unified_diff(
                    committed.splitlines(),
                    content.splitlines(),
                    fromfile=f"committed/{name}",
                    tofile=f"generated/{name}",
                    lineterm="",
                )
                for line in diff:
                    print(line, file=sys.stderr)
        problems.extend(check_reviewed_sql(directory))
        problems.extend(check_declared_triggers(arguments.repo_root))
        if problems:
            for problem in problems:
                print(f"error: {problem}", file=sys.stderr)
            return 1
        print("The generated migrations are up to date.")
        return 0

    os.makedirs(directory, exist_ok=True)
    for name, content in files.items():
        path = os.path.join(directory, name)
        with open(path, "w", encoding="utf-8", newline="\n") as file:
            file.write(content)
        print(f"wrote {path}")
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main(sys.argv[1:]))
    except (ModelExtractionError, GenerationError, MigrationModelError) as error:
        print(f"error: {error}", file=sys.stderr)
        sys.exit(2)
