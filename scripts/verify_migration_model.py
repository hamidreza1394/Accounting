#!/usr/bin/env python3
"""Verifies the generated migrations and the model snapshot against the EF Core model.

The script replaces the checks that normally need the .NET SDK:

* ``dotnet ef migrations has-pending-model-changes`` is approximated by comparing the
  model that the snapshot describes with the model of the code base. It is the check
  whose failure produces the ``PendingModelChangesWarning`` of
  ``Migrator.MigrateAsync`` at runtime, and it compares exactly the facets that
  ``MigrationsModelDiffer`` compares.
* The published ``InitialCreate`` migration is verified against its own designer file: a
  published migration is historical, it must describe the schema as it was when it was
  written and not the schema of today.
* EVERY later migration is verified against the difference between the designer file of
  the migration before it and its own designer file: its 'Up' has to apply exactly that
  difference and its 'Down' exactly the reverse, no more and no less. An operation that
  the script does not verify is refused (fail-closed). The designer file of the newest
  migration and the snapshot are verified against the model of the code base.
* The C# syntax of every generated file is validated with tree-sitter.

Usage:
    python3 scripts/verify_migration_model.py --repo-root .
"""

from __future__ import annotations

import argparse
import itertools
import copy
import os
import re
import sys
from typing import Any

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import migration_model as mm  # noqa: E402
from ef_model import ModelExtractionError, derive_model  # noqa: E402
from migration_model import MigrationModelError  # noqa: E402

MIGRATIONS_DIRECTORY = os.path.join("Infrastructure", "Persistence", "Migrations")

# The chain of migrations is read from the directory, so a new migration is verified
# without editing this script. The first one must be the published 'InitialCreate'.
INITIAL_MIGRATION = "20251017120000_InitialCreate"
MIGRATION_FILE = re.compile(r"^(?P<name>\d{14}_\w+)\.cs$")
SNAPSHOT_FILE = "DatabaseContextModelSnapshot.cs"


class VerificationError(Exception):
    """Raised when the generated files do not match the model."""


# --------------------------------------------------------------------------------------
# Parsing of the migration files
# --------------------------------------------------------------------------------------


def parse_columns(body: str) -> list[dict[str, Any]]:
    """Reads the columns of a 'CreateTable' operation."""
    columns: list[dict[str, Any]] = []
    for match in re.finditer(r"(?P<property>\w+) = table\.Column<(?P<type>[\w\[\]\?]+)>\(", body):
        arguments, _ = mm.balanced_call(body, match.end() - 1)
        columns.append(
            {
                "name": match.group("property"),
                "clr_type": mm.CLR_TYPE_NAMES[match.group("type").rstrip("?")],
                "nullable": "nullable: true" in arguments,
                "type": re.search(r'type: "([^"]+)"', arguments).group(1),
                "max_length": mm.optional_int(re.search(r"maxLength: (\d+)", arguments)),
                "unicode": "unicode: false" not in arguments,
                "is_row_version": "rowVersion: true" in arguments,
                "collation": mm.optional_string(re.search(r'collation: "([^"]*)"', arguments)),
            }
        )
    return columns


def parse_create_tables(source: str) -> dict[str, dict[str, Any]]:
    """Reads the tables that a migration creates."""
    tables: dict[str, dict[str, Any]] = {}
    for match in re.finditer(
        r"migrationBuilder\.CreateTable\(\s*name: \"(?P<name>[^\"]+)\",(?P<body>.*?)\n\s*\}\);",
        source,
        re.DOTALL,
    ):
        body = match.group("body")
        foreign_keys = []
        for foreign_key in re.finditer(r"table\.ForeignKey\(", body):
            arguments, _ = mm.balanced_call(body, foreign_key.end() - 1)
            values = {}
            for argument in mm.split_arguments(arguments):
                key, _, value = argument.partition(":")
                values[key.strip()] = value.strip()
            foreign_keys.append(
                {
                    "name": re.search(r'"([^"]*)"', values.get("name", "")).group(1),
                    "columns": mm.parse_lambda_columns(
                        values.get("column", values.get("columns", ""))
                    ),
                }
            )
        tables[match.group("name")] = {
            "columns": parse_columns(body),
            "primary_key": mm.parse_lambda_call(body, "table.PrimaryKey"),
            "unique_constraints": [
                mm.parse_lambda_call(body, "table.UniqueConstraint", position)
                for position, _ in enumerate(
                    re.finditer(r"table\.UniqueConstraint\(", body)
                )
            ],
            "foreign_keys": foreign_keys,
        }
    return tables


# The operations that a migration may contain, per method. Everything else is refused
# (fail-closed): an operation that is not listed here is not verified, so it must not pass.
# The renames that a migration may contain, reviewed by hand and listed here (PR-2b). The key
# is the 14 digit id of the migration; the value lists the renamed columns and indexes as
# (table, old name, new name). A migration with a RenameColumn/RenameIndex that is not listed
# is refused, and a listed migration may contain nothing else (see 'verify_rename_step').
ALLOWED_RENAMES: dict[str, dict[str, list[tuple[str, str, str]]]] = {
    "20261202020000": {
        "columns": [
            ("CompanyEmployeeAssignments", "TenantId", "CompanyId"),
            ("CompanyEmployeePhotos", "TenantId", "CompanyId"),
            ("CompanyEmployees", "TenantId", "CompanyId"),
            ("CompanyMembershipRequests", "DestinationTenantId", "DestinationCompanyId"),
            ("CompanyOrganizationalUnits", "TenantId", "CompanyId"),
            ("CompanyPositions", "TenantId", "CompanyId"),
            ("CompanyRoles", "TenantId", "CompanyId"),
            ("FiscalPeriods", "TenantId", "CompanyId"),
            ("SecurityAuditEvents", "TenantId", "CompanyId"),
            ("UserCompanyMemberships", "TenantId", "CompanyId"),
        ],
        "indexes": [
            (
                "CompanyEmployeeAssignments",
                "IX_CompanyEmployeeAssignments_EmployeeId_TenantId",
                "IX_CompanyEmployeeAssignments_EmployeeId_CompanyId",
            ),
            (
                "CompanyEmployeeAssignments",
                "IX_CompanyEmployeeAssignments_ManagerEmployeeId_TenantId",
                "IX_CompanyEmployeeAssignments_ManagerEmployeeId_CompanyId",
            ),
            (
                "CompanyEmployeeAssignments",
                "IX_CompanyEmployeeAssignments_OrganizationalUnitId_TenantId",
                "IX_CompanyEmployeeAssignments_OrganizationalUnitId_CompanyId",
            ),
            (
                "CompanyEmployeeAssignments",
                "IX_CompanyEmployeeAssignments_PositionId_TenantId",
                "IX_CompanyEmployeeAssignments_PositionId_CompanyId",
            ),
            (
                "CompanyEmployeeAssignments",
                "IX_CompanyEmployeeAssignments_TenantId_EmployeeId",
                "IX_CompanyEmployeeAssignments_CompanyId_EmployeeId",
            ),
            (
                "CompanyEmployeeAssignments",
                "IX_CompanyEmployeeAssignments_TenantId_OrganizationalUnitId",
                "IX_CompanyEmployeeAssignments_CompanyId_OrganizationalUnitId",
            ),
            (
                "CompanyEmployeeAssignments",
                "IX_CompanyEmployeeAssignments_TenantId_PositionId",
                "IX_CompanyEmployeeAssignments_CompanyId_PositionId",
            ),
            (
                "CompanyEmployeePhotos",
                "IX_CompanyEmployeePhotos_EmployeeId_TenantId",
                "IX_CompanyEmployeePhotos_EmployeeId_CompanyId",
            ),
            (
                "CompanyEmployeePhotos",
                "IX_CompanyEmployeePhotos_TenantId",
                "IX_CompanyEmployeePhotos_CompanyId",
            ),
            (
                "CompanyEmployees",
                "IX_CompanyEmployees_TenantId_EmployeeNumber",
                "IX_CompanyEmployees_CompanyId_EmployeeNumber",
            ),
            (
                "CompanyEmployees",
                "IX_CompanyEmployees_UserCompanyMembershipId_TenantId",
                "IX_CompanyEmployees_UserCompanyMembershipId_CompanyId",
            ),
            (
                "CompanyMembershipRequests",
                "IX_CompanyMembershipRequests_ApprovedRoleId_DestinationTenantId",
                "IX_CompanyMembershipRequests_ApprovedRoleId_DestinationCompanyId",
            ),
            (
                "CompanyMembershipRequests",
                "IX_CompanyMembershipRequests_DestinationTenantId_Status_RequestedAtUtc",
                "IX_CompanyMembershipRequests_DestinationCompanyId_Status_RequestedAtUtc",
            ),
            (
                "CompanyMembershipRequests",
                "IX_CompanyMembershipRequests_UserId_DestinationTenantId",
                "IX_CompanyMembershipRequests_UserId_DestinationCompanyId",
            ),
            (
                "CompanyOrganizationalUnits",
                "IX_CompanyOrganizationalUnits_ParentUnitId_TenantId",
                "IX_CompanyOrganizationalUnits_ParentUnitId_CompanyId",
            ),
            (
                "CompanyOrganizationalUnits",
                "IX_CompanyOrganizationalUnits_TenantId_Code",
                "IX_CompanyOrganizationalUnits_CompanyId_Code",
            ),
            (
                "CompanyOrganizationalUnits",
                "IX_CompanyOrganizationalUnits_TenantId_ParentUnitId",
                "IX_CompanyOrganizationalUnits_CompanyId_ParentUnitId",
            ),
            (
                "CompanyPositions",
                "IX_CompanyPositions_TenantId_Code",
                "IX_CompanyPositions_CompanyId_Code",
            ),
            (
                "CompanyRoles",
                "IX_CompanyRoles_TenantId_Code",
                "IX_CompanyRoles_CompanyId_Code",
            ),
            (
                "FiscalPeriods",
                "IX_FiscalPeriods_TenantId_StartDate_EndDate",
                "IX_FiscalPeriods_CompanyId_StartDate_EndDate",
            ),
            (
                "FiscalPeriods",
                "IX_FiscalPeriods_TenantId_Status",
                "IX_FiscalPeriods_CompanyId_Status",
            ),
            (
                "SecurityAuditEvents",
                "IX_SecurityAuditEvents_TenantId_OccurredAtUtc",
                "IX_SecurityAuditEvents_CompanyId_OccurredAtUtc",
            ),
            (
                "UserCompanyMemberships",
                "IX_UserCompanyMemberships_RoleId_TenantId",
                "IX_UserCompanyMemberships_RoleId_CompanyId",
            ),
            (
                "UserCompanyMemberships",
                "IX_UserCompanyMemberships_TenantId_IsActive",
                "IX_UserCompanyMemberships_CompanyId_IsActive",
            ),
            (
                "UserCompanyMemberships",
                "IX_UserCompanyMemberships_UserId_TenantId",
                "IX_UserCompanyMemberships_UserId_CompanyId",
            ),
        ],
    },
}

UP_OPERATIONS = {
    "RenameColumn",
    "RenameIndex",
    "AddColumn",
    "AlterColumn",
    "CreateIndex",
    "DropIndex",
    "AddForeignKey",
    "AddUniqueConstraint",
}
DOWN_OPERATIONS = {
    "RenameColumn",
    "RenameIndex",
    "DropColumn",
    "AlterColumn",
    "CreateIndex",
    "DropIndex",
    "DropForeignKey",
}
# 'Sql' is compared with the reviewed statements by 'generate_migrations.py --check'. The
# table operations are verified by the migration that adds tables (see below) and are
# refused everywhere else.
TABLE_UP_OPERATIONS = {"CreateTable"}
TABLE_DOWN_OPERATIONS = {"DropTable", "DropUniqueConstraint"}

ADD_COLUMN_ARGUMENTS = {"name", "table", "type", "nullable", "maxLength", "unicode", "defaultValue", "rowVersion"}
ADD_FOREIGN_KEY_ARGUMENTS = {
    "name",
    "table",
    "column",
    "columns",
    "principalTable",
    "principalColumn",
    "principalColumns",
    "onDelete",
}
NAME_TABLE_ARGUMENTS = {"name", "table"}
RENAME_ARGUMENTS = {"name", "table", "newName"}
RENAME_KINDS = {"rename_column", "rename_index"}
UNIQUE_CONSTRAINT_ARGUMENTS = {"name", "table", "column", "columns"}
CREATE_INDEX_ARGUMENTS = {"name", "table", "column", "columns", "unique", "filter", "clustered"}
ALTER_COLUMN_ARGUMENTS = {
    "name",
    "table",
    "type",
    "nullable",
    "maxLength",
    "unicode",
    "oldClrType",
    "oldType",
    "oldNullable",
    "oldMaxLength",
    "oldUnicode",
    # EF Core writes the CLR default when a column is altered back to NOT NULL; the
    # exact value is verified separately by 'verify_alter_column_defaults'.
    "defaultValue",
}

# The value that EF Core writes as 'defaultValue' for a column that is added as NOT NULL.
CLR_DEFAULT_LITERALS = {
    "System.Guid": 'new Guid("00000000-0000-0000-0000-000000000000")',
    "System.Boolean": "false",
    "System.Int32": "0",
    "System.Int64": "0L",
    "System.Int16": "(short)0",
    "System.Byte": "(byte)0",
    "System.Decimal": "0m",
    "System.Double": "0.0",
    "System.Single": "0f",
    "System.String": '""',
    "System.DateTime": "new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified)",
}


def expected_default_literal(column: dict[str, Any]) -> str | None:
    """The 'defaultValue' of an AddColumn: none for a nullable column, the CLR default else."""
    if column["nullable"] or column.get("is_row_version"):
        return None
    literal_value = CLR_DEFAULT_LITERALS.get(column["clr_type"])
    if literal_value is None:
        raise MigrationModelError(
            f"A NOT NULL column of the type '{column['clr_type']}' is added; its default "
            "value is not known to this script, so the migration has to be reviewed by hand."
        )
    return literal_value


def _call_arguments(arguments_text: str, kind: str, allowed: set[str]) -> dict[str, str]:
    """Parses 'name: value' arguments and refuses positional or unknown ones."""
    values: dict[str, str] = {}
    for argument in mm.split_arguments(arguments_text):
        key, separator, value = argument.partition(":")
        key = key.strip()
        if not separator or not re.fullmatch(r"\w+", key):
            raise VerificationError(f"'{kind}' has a positional or malformed argument: '{argument}'.")
        if key not in allowed:
            raise VerificationError(
                f"'{kind}' has the argument '{key}' that this script does not verify "
                "(fail-closed); write the migration with 'dotnet ef migrations add' and "
                "extend the verification."
            )
        if key in values:
            raise VerificationError(f"'{kind}' has the argument '{key}' twice.")
        values[key] = value.strip()
    return values


def split_migration_methods(source: str) -> tuple[str, str]:
    """Returns the text of the 'Up' and of the 'Down' method."""
    up_start = source.find("protected override void Up(")
    down_start = source.find("protected override void Down(")
    if up_start < 0 or down_start < 0 or down_start < up_start:
        raise VerificationError("The migration does not declare 'Up' followed by 'Down'.")
    return source[up_start:down_start], source[down_start:]


def parse_operations(
    source: str, section: str = "up", allow_table_operations: bool = False
) -> list[tuple[Any, ...]]:
    """Reads the operations of the 'Up' or the 'Down' method in the order of the file."""
    up_source, down_source = split_migration_methods(source)
    if section == "up":
        text, allowed, skipped = up_source, UP_OPERATIONS, {"Sql"}
        if allow_table_operations:
            skipped = skipped | TABLE_UP_OPERATIONS
    elif section == "down":
        text, allowed, skipped = down_source, DOWN_OPERATIONS, {"Sql"}
        if allow_table_operations:
            skipped = skipped | TABLE_DOWN_OPERATIONS
    else:  # pragma: no cover - programming error
        raise ValueError(section)

    operations: list[tuple[Any, ...]] = []
    for match in re.finditer(
        r"migrationBuilder\.(?P<kind>\w+)(?:<(?P<generic>[^>]*)>)?\(", text
    ):
        kind = match.group("kind")
        arguments_text, _ = mm.balanced_call(text, match.end() - 1)
        if kind in skipped:
            continue
        if kind not in allowed:
            raise VerificationError(
                f"The {section.capitalize()} method contains an operation that this script "
                f"does not verify: '{kind}'."
            )

        if kind in {"RenameColumn", "RenameIndex"}:
            arguments = _call_arguments(arguments_text, kind, RENAME_ARGUMENTS)
            if set(arguments) != RENAME_ARGUMENTS:
                raise VerificationError(f"'{kind}' needs the arguments name, table and newName.")
            operations.append(
                (
                    "rename_column" if kind == "RenameColumn" else "rename_index",
                    _string(arguments["table"]),
                    _string(arguments["name"]),
                    _string(arguments["newName"]),
                )
            )
        elif kind == "AddColumn":
            arguments = _call_arguments(arguments_text, kind, ADD_COLUMN_ARGUMENTS)
            operations.append(
                (
                    "add_column",
                    _string(arguments.get("table")),
                    _string(arguments.get("name")),
                    (match.group("generic") or "").rstrip("?"),
                    _string(arguments.get("type")),
                    arguments.get("nullable") == "true",
                    int(arguments["maxLength"]) if "maxLength" in arguments else None,
                    False if arguments.get("unicode") == "false" else None,
                    arguments.get("defaultValue"),
                    arguments.get("rowVersion") == "true",
                )
            )
        elif kind == "DropColumn":
            arguments = _call_arguments(arguments_text, kind, NAME_TABLE_ARGUMENTS)
            operations.append(
                ("drop_column", _string(arguments.get("table")), _string(arguments.get("name")))
            )
        elif kind == "DropForeignKey":
            arguments = _call_arguments(arguments_text, kind, NAME_TABLE_ARGUMENTS)
            operations.append(
                ("drop_foreign_key", _string(arguments.get("table")), _string(arguments.get("name")))
            )
        elif kind == "AddForeignKey":
            arguments = _call_arguments(arguments_text, kind, ADD_FOREIGN_KEY_ARGUMENTS)
            on_delete = arguments.get("onDelete", "")
            operations.append(
                (
                    "add_foreign_key",
                    _string(arguments.get("table")),
                    _string(arguments.get("name")),
                    tuple(mm.parse_literal_list(arguments.get("column") or arguments.get("columns") or "")),
                    _string(arguments.get("principalTable")),
                    tuple(
                        mm.parse_literal_list(
                            arguments.get("principalColumn") or arguments.get("principalColumns") or ""
                        )
                    ),
                    on_delete.replace("ReferentialAction.", ""),
                )
            )
        elif kind == "AddUniqueConstraint":
            arguments = _call_arguments(arguments_text, kind, UNIQUE_CONSTRAINT_ARGUMENTS)
            columns = arguments.get("column") or arguments.get("columns") or ""
            operations.append(
                (
                    "add_unique_constraint",
                    _string(arguments.get("table")),
                    _string(arguments.get("name")),
                    tuple(mm.parse_literal_list(columns)),
                )
            )
        elif kind == "DropIndex":
            arguments = _call_arguments(arguments_text, kind, NAME_TABLE_ARGUMENTS)
            operations.append(
                ("drop_index", _string(arguments.get("table")), _string(arguments.get("name")))
            )
        elif kind == "CreateIndex":
            arguments = _call_arguments(arguments_text, kind, CREATE_INDEX_ARGUMENTS)
            columns = arguments.get("column") or arguments.get("columns") or ""
            operations.append(
                (
                    "create_index",
                    _string(arguments.get("table")),
                    _string(arguments.get("name")),
                    tuple(mm.parse_literal_list(columns)),
                    arguments.get("unique") == "true",
                    _string(arguments.get("filter")),
                )
            )
        elif kind == "AlterColumn":
            arguments = _call_arguments(arguments_text, kind, ALTER_COLUMN_ARGUMENTS)
            operations.append(
                (
                    "alter_column",
                    _string(arguments.get("table")),
                    _string(arguments.get("name")),
                    _string(arguments.get("type")),
                    arguments.get("nullable") == "true",
                    _string(arguments.get("oldType")),
                    arguments.get("oldNullable") == "true",
                )
            )

    return operations


def _string(value: str | None) -> str | None:
    if value is None:
        return None
    match = re.match(r'"(.*)"$', value)
    return match.group(1) if match else value


def signatures_of(operations: list[dict[str, Any]]) -> list[tuple[Any, ...]]:
    """Renders the computed operations as the signatures that 'parse_operations' reads."""
    signatures: list[tuple[Any, ...]] = []
    for operation in operations:
        if operation["kind"] == "drop_index":
            signatures.append(
                (
                    "drop_index",
                    operation["table"],
                    mm.index_name(operation["table"], operation["index"]),
                )
            )
        elif operation["kind"] == "add_unique_constraint":
            signatures.append(
                (
                    "add_unique_constraint",
                    operation["table"],
                    operation.get("name")
                    or "AK_{}_{}".format(operation["table"], "_".join(operation["columns"])),
                    tuple(operation["columns"]),
                )
            )
        elif operation["kind"] == "create_index":
            index = operation["index"]
            signatures.append(
                (
                    "create_index",
                    operation["table"],
                    mm.index_name(operation["table"], index),
                    tuple(index["columns"]),
                    bool(index["unique"]),
                    index["filter"] or None,
                )
            )
        elif operation["kind"] == "add_column":
            column = operation["column"]
            signatures.append(
                (
                    "add_column",
                    operation["table"],
                    operation["name"],
                    mm.clr_type_name(column["clr_type"]),
                    column["column_type"],
                    bool(column["nullable"]),
                    column["max_length"],
                    False if column.get("unicode") is False else None,
                    expected_default_literal(column),
                    bool(column.get("is_row_version")),
                )
            )
        elif operation["kind"] == "drop_column":
            signatures.append(("drop_column", operation["table"], operation["name"]))
        elif operation["kind"] == "add_foreign_key":
            signatures.append(
                (
                    "add_foreign_key",
                    operation["table"],
                    operation["name"],
                    tuple(operation["columns"]),
                    operation["principal_table"],
                    tuple(operation["principal_columns"]),
                    operation["on_delete"],
                )
            )
        elif operation["kind"] == "drop_foreign_key":
            signatures.append(("drop_foreign_key", operation["table"], operation["name"]))
        else:
            column = operation["column"]
            old_column = operation["old_column"]
            signatures.append(
                (
                    "alter_column",
                    operation["table"],
                    operation["name"],
                    column["column_type"],
                    bool(column["nullable"]),
                    old_column["column_type"],
                    bool(old_column["nullable"]),
                )
            )
    return signatures


# --------------------------------------------------------------------------------------
# The checks
# --------------------------------------------------------------------------------------


def verify_model_against_generated(
    model: dict[str, Any], generated: dict[str, Any], description: str
) -> list[str]:
    """Compares the model of the code base with a generated snapshot or designer file."""
    problems: list[str] = []
    expected = mm.normalize_derived_model(model)

    if set(expected["entities"]) != set(generated["entities"]):
        problems.append(
            f"The entity types of the {description} differ from the model: "
            f"missing {sorted(set(expected['entities']) - set(generated['entities'])) or 'none'}, "
            f"unknown {sorted(set(generated['entities']) - set(expected['entities'])) or 'none'}."
        )
        return problems

    for clr_name in sorted(expected["entities"]):
        wanted = expected["entities"][clr_name]
        described = generated["entities"][clr_name]

        if described["table"] != wanted["table"]:
            problems.append(
                f"The table of '{clr_name}' is '{described['table']}' in the {description} "
                f"but '{wanted['table']}' in the model."
            )
        if described["primary_key"] != wanted["primary_key"]:
            problems.append(
                f"The primary key of '{clr_name}' is {described['primary_key']} in the "
                f"{description} but {wanted['primary_key']} in the model."
            )
        if described["alternate_keys"] != wanted["alternate_keys"]:
            problems.append(
                f"The alternate keys of '{clr_name}' differ between the {description} and "
                "the model."
            )

        if described.get("primary_key_name") != wanted.get("primary_key_name"):
            problems.append(
                f"The primary key name of '{clr_name}' is '{described.get('primary_key_name')}' "
                f"in the {description} but '{wanted.get('primary_key_name')}' in the model."
            )
        wanted_key_names = dict(
            zip(map(tuple, wanted["alternate_keys"]), wanted.get("alternate_key_names") or [])
        )
        described_key_names = dict(
            zip(map(tuple, described["alternate_keys"]), described.get("alternate_key_names") or [])
        )
        for key in sorted(set(wanted_key_names) & set(described_key_names)):
            if wanted_key_names[key] != described_key_names[key]:
                problems.append(
                    f"The alternate key name of {list(key)} of '{clr_name}' is "
                    f"'{described_key_names[key]}' in the {description} but "
                    f"'{wanted_key_names[key]}' in the model."
                )

        wanted_columns = {column["name"]: column for column in wanted["columns"]}
        described_columns = {column["name"]: column for column in described["columns"]}
        for name in sorted(set(wanted_columns) - set(described_columns)):
            problems.append(f"The property '{clr_name}.{name}' is missing in the {description}.")
        for name in sorted(set(described_columns) - set(wanted_columns)):
            problems.append(f"The property '{clr_name}.{name}' of the {description} is unknown.")
        for name in sorted(set(wanted_columns) & set(described_columns)):
            column = wanted_columns[name]
            actual = described_columns[name]
            for facet in (
                "clr_type",
                "nullable",
                "max_length",
                "unicode",
                "value_generated",
                "column_type",
                "is_row_version",
                "collation",
            ):
                if column[facet] != actual[facet]:
                    problems.append(
                        f"The {facet} of '{clr_name}.{name}' is '{actual[facet]}' in the "
                        f"{description} but '{column[facet]}' in the model."
                    )

        wanted_indexes = {
            tuple(index["columns"]): index for index in wanted["indexes"]
        }
        described_indexes = {
            tuple(index["columns"]): index for index in described["indexes"]
        }
        for key in sorted(set(wanted_indexes) - set(described_indexes)):
            problems.append(f"The index {key} of '{clr_name}' is missing in the {description}.")
        for key in sorted(set(described_indexes) - set(wanted_indexes)):
            problems.append(f"The index {key} of '{clr_name}' of the {description} is unknown.")
        for key in sorted(set(wanted_indexes) & set(described_indexes)):
            index = wanted_indexes[key]
            actual = described_indexes[key]
            if index.get("name") != actual.get("name"):
                problems.append(
                    f"The name of the index {key} of '{clr_name}' is '{actual.get('name')}' in "
                    f"the {description} but '{index.get('name')}' in the model."
                )
            for facet in ("unique", "filter", "clustered"):
                if (index[facet] or None) != (actual[facet] or None):
                    problems.append(
                        f"The {facet} of the index {key} of '{clr_name}' is "
                        f"'{actual[facet]}' in the {description} but '{index[facet]}' in "
                        "the model."
                    )

    if mm._normalize_relationships(expected["relationships"]) != mm._normalize_relationships(
        generated["relationships"]
    ):
        problems.append(
            f"The relationships of the {description} differ from the model."
        )
    else:
        wanted_names = {
            mm._relationship_key(item): item.get("name") for item in expected["relationships"]
        }
        for item in generated["relationships"]:
            wanted_name = wanted_names.get(mm._relationship_key(item))
            if item.get("name") != wanted_name:
                problems.append(
                    f"The foreign key name of {item['dependent']} {item['columns']} is "
                    f"'{item.get('name')}' in the {description} but '{wanted_name}' in the model."
                )

    return problems


def verify_initial_migration(migration_source: str, designer: dict[str, Any]) -> list[str]:
    """The published migration must create the schema of its own designer file."""
    problems: list[str] = []
    migration = parse_create_tables(migration_source)
    tables = {
        entity["table"]: entity for entity in designer["entities"].values()
    }

    for table in sorted(set(tables) - set(migration)):
        problems.append(f"The table '{table}' of the designer file is not created.")
    for table in sorted(set(migration) - set(tables)):
        problems.append(f"The migration creates the unknown table '{table}'.")

    for table in sorted(set(tables) & set(migration)):
        entity = tables[table]
        created = migration[table]

        wanted_columns = {column["name"]: column for column in entity["columns"]}
        actual_columns = {column["name"]: column for column in created["columns"]}
        for name in sorted(set(wanted_columns) - set(actual_columns)):
            problems.append(f"The column '{table}.{name}' is not created by the migration.")
        for name in sorted(set(actual_columns) - set(wanted_columns)):
            problems.append(f"The migration creates the unknown column '{table}.{name}'.")
        for name in sorted(set(wanted_columns) & set(actual_columns)):
            column = wanted_columns[name]
            actual = actual_columns[name]
            if column["column_type"] != actual["type"]:
                problems.append(
                    f"The type of '{table}.{name}' is '{actual['type']}' in the migration "
                    f"but '{column['column_type']}' in the designer file."
                )
            if bool(column["nullable"]) != bool(actual["nullable"]):
                problems.append(
                    f"The nullability of '{table}.{name}' differs between the migration "
                    "and the designer file."
                )
            if column["max_length"] != actual["max_length"]:
                problems.append(
                    f"The maximum length of '{table}.{name}' differs between the migration "
                    "and the designer file."
                )
            if column["clr_type"] != actual["clr_type"]:
                problems.append(
                    f"The provider type of '{table}.{name}' differs between the migration "
                    "and the designer file."
                )
            if bool(column.get("is_row_version")) != bool(actual.get("is_row_version")):
                problems.append(
                    f"The rowversion facet of '{table}.{name}' differs between the migration "
                    "and the designer file."
                )
            if (column.get("collation") or None) != (actual.get("collation") or None):
                problems.append(
                    f"The collation of '{table}.{name}' differs between the migration "
                    f"('{actual.get('collation')}') and the designer file ('{column.get('collation')}')."
                )

        if created["primary_key"] != entity["primary_key"]:
            problems.append(
                f"The primary key of '{table}' is {created['primary_key']} in the "
                f"migration but {entity['primary_key']} in the designer file."
            )
        for alternate_key in entity["alternate_keys"]:
            if alternate_key not in created["unique_constraints"]:
                problems.append(
                    f"The alternate key {alternate_key} of '{table}' is missing in the "
                    "migration."
                )

    created_indexes = {
        (index["table"], tuple(index["columns"])): index
        for index in parse_create_indexes(migration_source)
    }
    wanted_indexes = {
        (entity["table"], tuple(index["columns"])): index
        for entity in designer["entities"].values()
        for index in entity["indexes"]
    }
    for key in sorted(set(wanted_indexes) - set(created_indexes)):
        problems.append(f"The index '{key[0]}.{key[1]}' is missing in the migration.")
    for key in sorted(set(created_indexes) - set(wanted_indexes)):
        problems.append(f"The index '{key[0]}.{key[1]}' of the migration is unknown.")
    for key in sorted(set(wanted_indexes) & set(created_indexes)):
        index = wanted_indexes[key]
        actual = created_indexes[key]
        if bool(index["unique"]) != bool(actual["unique"]):
            problems.append(f"The uniqueness of the index '{key[0]}.{key[1]}' differs.")
        if (index["filter"] or None) != (actual["filter"] or None):
            problems.append(
                f"The filter of the index '{key[0]}.{key[1]}' is '{actual['filter']}' in "
                f"the migration but '{index['filter']}' in the designer file."
            )

    return problems


def verify_migration_with_added_tables(
    model: dict[str, Any],
    previous_designer: dict[str, Any],
    snapshot: dict[str, Any],
    newest_designer: dict[str, Any],
    migration_source: str,
) -> list[str]:
    """Verifies a migration that adds tables; such a migration is written with 'dotnet ef'.

    * The new tables (columns, keys, alternate keys, indexes) must be created exactly as the
      designer file describes them, and with exactly the foreign keys of the model.
    * Every other operation must be the difference of the tables that already existed
      (column/index changes and added alternate keys), no more and no less.
    """
    problems: list[str] = []
    operations, added_entities, added_relationships = (
        mm.compute_operations_with_added_tables(previous_designer, snapshot)
    )
    added_tables = {entity["table"] for entity in added_entities}

    # The new tables against the designer file of the migration.
    new_tables_designer = {
        "entities": {
            name: entity
            for name, entity in newest_designer["entities"].items()
            if entity["table"] in added_tables
        }
    }
    created = parse_create_tables(migration_source)
    unexpected = sorted(set(created) - added_tables)
    for table in unexpected:
        problems.append(f"The migration creates the table '{table}' that already existed.")
    # The indexes of the tables that already existed are verified as operations below.
    chunks = re.split(r"(?=migrationBuilder\.)", migration_source)
    filtered_source = "".join(
        chunk
        for chunk in chunks
        if not chunk.startswith("migrationBuilder.CreateIndex(")
        or re.search(r'table: "([^"]+)"', chunk).group(1) in added_tables
    )
    problems.extend(verify_initial_migration(filtered_source, new_tables_designer))

    # The foreign keys of the new tables against the model of the code base.
    wanted_foreign_keys = sorted(
        foreign_key.get("name")
        or "FK_{}_{}_{}".format(
            foreign_key["dependent"],
            foreign_key["principal_table"],
            "_".join(foreign_key["columns"]),
        )
        for foreign_key in model["foreign_keys"]
        if foreign_key["dependent"] in added_tables
    )
    actual_foreign_keys = sorted(
        foreign_key["name"]
        for table in added_tables & set(created)
        for foreign_key in created[table]["foreign_keys"]
    )
    if wanted_foreign_keys != actual_foreign_keys:
        problems.append(
            "The foreign keys of the new tables differ from the model.\n"
            f"  created: {actual_foreign_keys}\n  wanted:  {wanted_foreign_keys}"
        )
    if added_relationships != len(wanted_foreign_keys):
        problems.append(
            f"{added_relationships} relationship(s) were added to the model but the new "
            f"tables declare {len(wanted_foreign_keys)} foreign key(s); a relationship of "
            "an existing table changed."
        )

    # Down undoes Up: it drops every new table and every alternate key that Up added to an
    # existing table (the raw SQL of Down is checked by 'generate_migrations.py --check').
    down_start = migration_source.find("protected override void Down(")
    down_source = migration_source[down_start:] if down_start >= 0 else ""
    dropped_tables = set(re.findall(r'migrationBuilder\.DropTable\(\s*name: "([^"]+)"', down_source))
    if dropped_tables != added_tables:
        problems.append(
            "Down does not drop exactly the new tables.\n"
            f"  dropped: {sorted(dropped_tables)}\n  wanted:  {sorted(added_tables)}"
        )
    for operation in operations:
        if operation["kind"] == "add_unique_constraint":
            name = operation.get("name") or "AK_{}_{}".format(
                operation["table"], "_".join(operation["columns"])
            )
            if f'name: "{name}"' not in down_source or "DropUniqueConstraint(" not in down_source:
                problems.append(f"Down does not drop the unique constraint '{name}'.")

    # The operations on the tables that already existed.
    expected = sorted(signatures_of(operations))
    actual = sorted(
        signature
        for signature in parse_operations(migration_source, "up", allow_table_operations=True)
        if not (signature[0] == "create_index" and signature[1] in added_tables)
    )
    if actual != expected:
        problems.append(
            "The operations of the migration on the existing tables differ from the "
            f"difference of the models.\n  applied:   {actual}\n  expected:  {expected}"
        )

    # Down: apart from the tables and keys checked above, exactly the reverse operations.
    reversible = [
        operation for operation in operations if operation["kind"] != "add_unique_constraint"
    ]
    expected_down = signatures_of(mm.reverse_operations(reversible))
    actual_down = [
        signature
        for signature in parse_operations(migration_source, "down", allow_table_operations=True)
        if not (signature[0] == "drop_index" and signature[1] in added_tables)
    ]
    if _foreign_key_drops_sorted(actual_down) != _foreign_key_drops_sorted(expected_down):
        problems.append(
            "The Down method does not reverse the operations on the existing tables.\n"
            f"  applied:   {actual_down}\n  expected:  {expected_down}"
        )
    return problems


def parse_create_indexes(source: str) -> list[dict[str, Any]]:
    """Reads the 'CreateIndex' operations of a migration."""
    indexes: list[dict[str, Any]] = []
    for match in re.finditer(r"migrationBuilder\.CreateIndex\(", source):
        arguments, _ = mm.balanced_call(source, match.end() - 1)
        columns = re.search(r"column(?:s)?: ([^\n]+)", arguments).group(1)
        indexes.append(
            {
                "name": re.search(r'name: "([^"]*)"', arguments).group(1),
                "table": re.search(r'table: "([^"]*)"', arguments).group(1),
                "columns": mm.parse_literal_list(columns),
                "unique": "unique: true" in arguments,
                "filter": mm.optional_string(re.search(r'filter: "([^"]*)"', arguments)),
            }
        )
    return indexes


def verify_syntax(paths: list[str]) -> list[str]:
    """Validates the C# syntax of the given files with tree-sitter."""
    try:
        import tree_sitter
        import tree_sitter_c_sharp
    except ImportError:  # pragma: no cover - the parser is optional
        return ["tree-sitter is not installed, the C# syntax was not validated."]

    language = tree_sitter.Language(tree_sitter_c_sharp.language())
    parser = tree_sitter.Parser(language)
    problems: list[str] = []
    for path in paths:
        with open(path, "rb") as file:
            tree = parser.parse(file.read())
        errors = []
        stack = [tree.root_node]
        while stack:
            node = stack.pop()
            if node.type == "ERROR" or node.is_missing:
                errors.append((node.start_point, node.end_point, node.type))
            stack.extend(node.children)
        for start, end, node_type in errors:
            problems.append(
                f"{path}:{start.row + 1}:{start.column + 1}: a C# syntax error "
                f"({node_type}) was found."
            )
    return problems


def designer_foreign_keys(designer: dict[str, Any]) -> dict[str, Any]:
    """The foreign keys that a designer file describes, in the shape of the derived model."""
    entities = designer["entities"]
    return {
        "foreign_keys": [
            {
                "dependent": entities[relationship["dependent"]]["table"],
                "principal_table": entities[relationship["principal"]]["table"],
                "columns": list(relationship["columns"]),
            }
            for relationship in designer["relationships"]
        ]
    }


def migration_chain(directory: str) -> list[str]:
    """The names of all migrations in the order in which EF Core applies them."""
    return sorted(
        match.group("name")
        for file_name in os.listdir(directory)
        if (match := MIGRATION_FILE.match(file_name))
    )


def apply_renames(model: dict[str, Any], entry: dict[str, list[tuple[str, str, str]]]) -> dict[str, Any]:
    """The model that results from the reviewed renames of an allowlist entry, nothing else.

    A renamed column is renamed everywhere the model refers to it (keys, indexes, foreign
    keys on both sides). The NAMES of the keys, indexes and foreign keys stay as they are:
    they are the pins of PR-2a, so the rename is not read as a drop and re-creation of a
    constraint. Only the indexes that the allowlist names are renamed.
    """
    unknown = set(entry) - {"columns", "indexes"}
    if unknown:
        raise MigrationModelError(f"The allowlist entry has the unknown keys {sorted(unknown)}.")
    result = copy.deepcopy(model)

    def entity_of(table: str) -> dict[str, Any]:
        found = [item for item in result["entities"].values() if item["table"] == table]
        if len(found) != 1:
            raise MigrationModelError(f"The allowlisted rename names the unknown table '{table}'.")
        return found[0]

    for table, old, new in entry.get("columns", []):
        entity = entity_of(table)
        names = [column["name"] for column in entity["columns"]]
        if old == new or old not in names:
            raise MigrationModelError(f"The column '{table}.{old}' to rename does not exist.")
        if new in names:
            raise MigrationModelError(f"The column '{table}.{new}' already exists.")
        swap = lambda columns: [new if column == old else column for column in columns]  # noqa: E731
        for column in entity["columns"]:
            if column["name"] == old:
                column["name"] = new
        entity["primary_key"] = swap(entity["primary_key"])
        entity["alternate_keys"] = [swap(key) for key in entity["alternate_keys"]]
        for index in entity["indexes"]:
            index["columns"] = swap(index["columns"])
        for relationship in result["relationships"]:
            if result["entities"][relationship["dependent"]] is entity:
                relationship["columns"] = swap(relationship["columns"])
            principal_columns = relationship["principal_columns"]
            if principal_columns and result["entities"][relationship["principal"]] is entity:
                relationship["principal_columns"] = swap(principal_columns)

    for table, old, new in entry.get("indexes", []):
        entity = entity_of(table)
        taken = {index["name"].casefold() for index in entity["indexes"]}
        taken |= {name.casefold() for name in entity["alternate_key_names"]}
        if entity["primary_key_name"]:
            taken.add(entity["primary_key_name"].casefold())
        target = [index for index in entity["indexes"] if index["name"] == old]
        if old == new or len(target) != 1:
            raise MigrationModelError(f"The index '{table}.{old}' to rename does not exist.")
        if new.casefold() in taken:
            raise MigrationModelError(f"The name '{new}' is already used in '{table}'.")
        target[0]["name"] = new
    return result


def name_differences(expected: dict[str, Any], actual: dict[str, Any]) -> list[str]:
    """The keys, indexes and foreign keys whose NAME differs between two models."""
    problems: list[str] = []
    hint = (
        "a rename keeps every constraint name through an explicit pin (HasName, "
        "HasDatabaseName, HasConstraintName) or lists an index rename in the allowlist"
    )
    for clr_name, wanted in expected["entities"].items():
        described = actual["entities"].get(clr_name)
        if described is None:
            continue
        table = wanted["table"]
        if wanted.get("primary_key_name") != described.get("primary_key_name"):
            problems.append(
                f"The primary key name of '{table}' changes from '{wanted.get('primary_key_name')}' "
                f"to '{described.get('primary_key_name')}'; {hint}."
            )
        wanted_keys = dict(zip(map(tuple, wanted["alternate_keys"]), wanted["alternate_key_names"]))
        described_keys = dict(zip(map(tuple, described["alternate_keys"]), described["alternate_key_names"]))
        for key in sorted(set(wanted_keys) & set(described_keys)):
            if wanted_keys[key] != described_keys[key]:
                problems.append(
                    f"The alternate key name of '{table}' {list(key)} changes from "
                    f"'{wanted_keys[key]}' to '{described_keys[key]}'; {hint}."
                )
        wanted_indexes = {tuple(index["columns"]): index["name"] for index in wanted["indexes"]}
        for index in described["indexes"]:
            before = wanted_indexes.get(tuple(index["columns"]))
            if before is not None and before != index["name"]:
                problems.append(
                    f"The index name of '{table}' {index['columns']} changes from '{before}' to "
                    f"'{index['name']}'; {hint}."
                )
    wanted_foreign_keys = {mm._relationship_structure_key(item): item["name"] for item in expected["relationships"]}
    for item in actual["relationships"]:
        before = wanted_foreign_keys.get(mm._relationship_structure_key(item))
        if before is not None and before != item["name"]:
            problems.append(
                f"The foreign key name changes from '{before}' to '{item['name']}'; {hint}."
            )
    return problems


def verify_rename_step(
    migration_id: str,
    previous_designer: dict[str, Any],
    designer: dict[str, Any],
    up: list[tuple[Any, ...]],
    down: list[tuple[Any, ...]],
    entry: dict[str, list[tuple[str, str, str]]] | None,
) -> list[str]:
    """Verifies a migration that renames columns or indexes (fail-closed, PR-2b)."""
    if entry is None:
        return [
            f"The migration contains RenameColumn/RenameIndex but {migration_id} is not on the "
            "reviewed ALLOWED_RENAMES allowlist of verify_migration_model.py."
        ]
    problems: list[str] = []
    expected_up = [("rename_column", *item) for item in entry.get("columns", [])] + [
        ("rename_index", *item) for item in entry.get("indexes", [])
    ]
    if up != expected_up:
        problems.append(
            "Up must contain exactly the allowlisted renames and nothing else (a rename can "
            "not be combined with other operations).\n"
            f"  applied:   {up}\n  expected:  {expected_up}"
        )
    expected_down = [(kind, table, new, old) for kind, table, old, new in reversed(expected_up)]
    if down != expected_down:
        problems.append(
            "Down is not the exact reverse of the allowlisted renames of Up.\n"
            f"  applied:   {down}\n  expected:  {expected_down}"
        )
    expected_model = apply_renames(previous_designer, entry)
    differences = name_differences(expected_model, designer)
    problems.extend(differences)
    if not differences:
        remaining = mm.compute_operations(expected_model, designer)
        if remaining:
            problems.append(
                "The model changes by more than the allowlisted renames: "
                f"{signatures_of(remaining)}"
            )
    return problems


def _foreign_key_drops_sorted(signatures: list[tuple[Any, ...]]) -> list[tuple[Any, ...]]:
    """Adjacent 'DropForeignKey' calls are independent of each other; EF does not order them
    as the reverse of Up. Only the order within such a run is ignored: a run that moved behind
    a dropped index or column still differs."""
    result: list[tuple[Any, ...]] = []
    for is_drop, run in itertools.groupby(signatures, key=lambda item: item[0] == "drop_foreign_key"):
        result.extend(sorted(run) if is_drop else run)
    return result


def verify_step(
    name: str,
    previous_designer: dict[str, Any],
    designer: dict[str, Any],
    source: str,
    allowed_renames: dict[str, dict[str, list[tuple[str, str, str]]]] | None = None,
) -> list[str]:
    """Verifies one migration against the models of its own and of the previous designer."""
    added_tables = set(designer["entities"]) - set(previous_designer["entities"])
    if added_tables:
        return verify_migration_with_added_tables(
            designer_foreign_keys(designer), previous_designer, designer, designer, source
        )

    allowlist = ALLOWED_RENAMES if allowed_renames is None else allowed_renames
    entry = allowlist.get(name[:14])
    up_operations = parse_operations(source, "up")
    down_operations = parse_operations(source, "down")
    if entry is not None or any(
        operation[0] in RENAME_KINDS for operation in up_operations + down_operations
    ):
        return verify_rename_step(
            name[:14], previous_designer, designer, up_operations, down_operations, entry
        )

    problems: list[str] = []
    created = parse_create_tables(source)
    if created:
        problems.append(
            f"The migration creates the tables {sorted(created)} but its designer file "
            "adds no entity type."
        )
    operations = mm.compute_operations(previous_designer, designer)
    expected_up = signatures_of(operations)
    actual_up = parse_operations(source, "up")
    if actual_up != expected_up:
        problems.append(
            "The operations of Up differ from the difference between the designer file of "
            f"the previous migration and its own.\n  applied:   {actual_up}\n"
            f"  expected:  {expected_up}"
        )
    expected_down = signatures_of(mm.reverse_operations(operations))
    actual_down = parse_operations(source, "down")
    if actual_down != expected_down:
        problems.append(
            "The operations of Down are not the reverse of Up.\n"
            f"  applied:   {actual_down}\n  expected:  {expected_down}"
        )
    problems.extend(verify_alter_column_defaults(source, operations))
    return problems


def verify_alter_column_defaults(
    migration_source: str, operations: list[dict[str, Any]]
) -> list[str]:
    """Verifies the 'defaultValue' argument of every 'AlterColumn' (fail-closed).

    EF Core writes the CLR default when a column is altered back to NOT NULL. The value is
    accepted only when it is exactly the CLR default of the target column of that step —
    any other default would silently fill existing rows with data the model does not know.
    """
    problems: list[str] = []
    up_source, down_source = split_migration_methods(migration_source)
    for section, section_source, wanted in (
        ("Up", up_source, operations),
        ("Down", down_source, mm.reverse_operations(operations)),
    ):
        for match in re.finditer(r"migrationBuilder\.AlterColumn\(", section_source):
            arguments, _ = mm.balanced_call(section_source, match.end() - 1)
            parsed = _call_arguments(arguments, "AlterColumn", ALTER_COLUMN_ARGUMENTS)
            default = parsed.get("defaultValue")
            if default is None:
                continue
            table = _string(parsed.get("table"))
            column_name = _string(parsed.get("name"))
            target = next(
                (
                    operation["column"]
                    for operation in wanted
                    if operation["kind"] == "alter_column"
                    and operation["table"] == table
                    and operation["name"] == column_name
                ),
                None,
            )
            if target is None:
                problems.append(
                    f"{section} alters '{table}.{column_name}' with 'defaultValue' but "
                    "the model difference of this step does not alter that column."
                )
            elif target["nullable"]:
                problems.append(
                    f"{section} of '{table}.{column_name}' writes 'defaultValue' "
                    "although the target column is nullable."
                )
            elif default != expected_default_literal(target):
                problems.append(
                    f"{section} of '{table}.{column_name}' writes an unexpected "
                    f"'defaultValue': {default}."
                )
    return problems


def verify(repository_root: str) -> list[str]:
    """Runs every check and returns the problems that were found."""
    directory = os.path.join(repository_root, MIGRATIONS_DIRECTORY)
    chain = migration_chain(directory)
    snapshot_path = os.path.join(directory, SNAPSHOT_FILE)

    problems: list[str] = []
    if len(chain) < 2 or chain[0] != INITIAL_MIGRATION:
        return [
            f"The chain of migrations must start with '{INITIAL_MIGRATION}' and have a "
            f"successor; found {chain}."
        ]
    paths = [snapshot_path]
    for name in chain:
        paths += [os.path.join(directory, f"{name}.cs"), os.path.join(directory, f"{name}.Designer.cs")]
    for path in paths:
        if not os.path.exists(path):
            problems.append(f"{path} is missing.")
    if problems:
        return problems

    for migration_id in sorted(ALLOWED_RENAMES):
        if migration_id not in {name[:14] for name in chain}:
            problems.append(
                f"The ALLOWED_RENAMES allowlist lists the migration {migration_id} but no such "
                "migration exists (a stale allowlist entry)."
            )
    if problems:
        return problems

    model = derive_model(repository_root)
    snapshot = mm.parse_generated_model(mm.read_text(snapshot_path))
    designers = {
        name: mm.parse_generated_model(mm.read_text(os.path.join(directory, f"{name}.Designer.cs")))
        for name in chain
    }
    sources = {name: mm.read_text(os.path.join(directory, f"{name}.cs")) for name in chain}
    newest = chain[-1]

    # 1. The snapshot has to describe the model of the code base. This is the check that
    #    'dotnet ef migrations has-pending-model-changes' performs.
    problems.extend(verify_model_against_generated(model, snapshot, "model snapshot"))

    # 2. The designer file of the newest migration describes the model after that
    #    migration, which is the model of the snapshot.
    problems.extend(
        verify_model_against_generated(
            model, designers[newest], "designer file of the newest migration"
        )
    )

    # 3. The published migration creates the schema of its own designer file.
    problems.extend(
        f"{chain[0]}: {problem}"
        for problem in verify_initial_migration(sources[chain[0]], designers[chain[0]])
    )

    # 4. EVERY later migration applies exactly the difference between the designer file of
    #    the migration before it and its own designer file, and Down reverses it.
    for previous, name in zip(chain, chain[1:]):
        try:
            step_problems = verify_step(name, designers[previous], designers[name], sources[name])
        except (MigrationModelError, VerificationError) as error:
            step_problems = [f"cannot be verified (fail-closed): {error}"]
        problems.extend(f"{name}: {problem}" for problem in step_problems)

    return problems


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo-root", default=".")
    arguments = parser.parse_args(argv)

    directory = os.path.join(arguments.repo_root, MIGRATIONS_DIRECTORY)
    syntax_paths = [os.path.join(directory, SNAPSHOT_FILE)]
    for name in migration_chain(directory):
        syntax_paths += [
            os.path.join(directory, f"{name}.cs"),
            os.path.join(directory, f"{name}.Designer.cs"),
        ]
    syntax_problems = verify_syntax([path for path in syntax_paths if os.path.exists(path)])
    problems = verify(arguments.repo_root)

    for problem in syntax_problems + problems:
        print(f"error: {problem}", file=sys.stderr)

    if syntax_problems or problems:
        print(
            f"The verification failed with {len(syntax_problems) + len(problems)} problem(s).",
            file=sys.stderr,
        )
        return 1

    print("The C# syntax of the generated files is valid.")
    print(
        "The model snapshot and all migrations match the EF Core model of the code base "
        f"({len(migration_chain(directory))} migrations verified, Up and Down)."
    )
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main(sys.argv[1:]))
    except (ModelExtractionError, VerificationError, MigrationModelError) as error:
        print(f"error: {error}", file=sys.stderr)
        sys.exit(2)
