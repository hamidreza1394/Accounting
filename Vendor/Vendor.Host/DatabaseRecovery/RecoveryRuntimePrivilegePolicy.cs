using Microsoft.Data.SqlClient;

namespace Faranou.Vendor.Host.DatabaseRecovery;

/// <summary>
/// Snapshot of the connected Runtime login's effective privileges: membership in privileged server/database roles,
/// effective server- and database-scope permissions via <c>sys.fn_my_permissions</c>, and elevated permissions granted
/// (non-DENY) at schema (<c>sys.database_permissions.class = 3</c>) or object/column (<c>class = 1</c>) scope in
/// <c>sys.database_permissions</c> to the current principal, <c>public</c>, or database roles the principal belongs to
/// (surfaced as permission names inside <see cref="DatabasePermissions"/>).
/// Contains only role and permission names (never object contents, secrets, or exception messages).
/// </summary>
internal sealed record RuntimePrivilegeProbe(
    IReadOnlyList<string> PrivilegedServerRoles,
    IReadOnlyList<string> PrivilegedDatabaseRoles,
    IReadOnlyList<string> DatabasePermissions,
    IReadOnlyList<string> ServerPermissions,
    bool IsDbDataReader,
    bool IsDbDataWriter)
{
    /// <summary>
    /// True when the Runtime principal owns (directly, via public, or via a database role it belongs to) any schema
    /// or object in the target database. Ownership is probed from sys.schemas/sys.objects because database-scope
    /// sys.fn_my_permissions and class IN (3,1) grants do not report ownership itself.
    /// </summary>
    public bool OwnsSchemaOrObject { get; init; }
}

/// <summary>
/// Least-privilege verification for a Runtime account saved by recovery (Issue #1026, D-145).
/// Goes beyond three role names:
/// - Refuses sysadmin/securityadmin/serveradmin (and other server management roles) plus
///   db_owner/db_ddladmin/db_securityadmin/db_accessadmin/db_backupoperator.
/// - Refuses effective DDL/control/backup permissions from sys.fn_my_permissions at database and server scope
///   (covers direct GRANTs, database roles and nested roles — sys.fn_my_permissions evaluates effective access).
/// - Refuses granted (non-DENY) elevated permissions at schema or object/column scope in sys.database_permissions
///   (CONTROL, ALTER, TAKE OWNERSHIP, ALTER ANY ..., CREATE ...) held by the current user, public, or roles they belong to.
/// - Requires positive data read AND write access (db_datareader or SELECT permission; db_datawriter or INSERT+UPDATE permissions).
///
/// Honest scope vs DBA script (documented in README/handoff and append-only ADR addendum):
/// What the probe PROVES is only the privilege boundary above for the connected Runtime login at enrollment time.
/// What the probe DOES NOT PROVE is that <c>dbo.VendorAuditEvents</c> is append-only (protected against UPDATE/DELETE by the
/// Runtime principal): plain <c>db_datawriter</c> (which the probe allows and requires for write access) already grants
/// INSERT and also UPDATE/DELETE on user tables including <c>dbo.VendorAuditEvents</c>. Append-only audit enforcement is
/// established ONLY by the DBA running <c>scripts/sql/vendor-audit-runtime-permissions.sql</c> once on the target DB via
/// sqlcmd AFTER <c>dbo.VendorAuditEvents</c> exists: it creates role <c>VendorAuditAppendOnly</c>, adds Runtime to it, grants
/// SELECT, INSERT on <c>dbo.VendorAuditEvents</c> and sets <c>DENY UPDATE, DELETE, ALTER</c> on that table to that role
/// (DENY overrides db_datawriter's implicit UPDATE/DELETE on the audit table; DENY rows are never treated as grants by the probe).
/// The probe neither runs nor requires that script. If audit INSERT into target DB is unavailable (e.g. a more restrictive
/// custom account lacking INSERT on the audit table, unreachable table, or DB_NAME mismatch), recovery audit writes honestly
/// report <c>auditRecorded=false</c> and use the local owner-only <c>.audit</c> fallback when that succeeds.
/// </summary>
internal static class RecoveryRuntimePrivilegePolicy
{
    private static readonly HashSet<string> ForbiddenDbPermissions = new(StringComparer.OrdinalIgnoreCase)
    {
        "CONTROL",
        "TAKE OWNERSHIP",
        "ALTER",
        "ALTER ANY SCHEMA",
        "BACKUP DATABASE",
        "BACKUP LOG",
        "CHECKPOINT",
        "IMPERSONATE",
        "IMPERSONATE ANY LOGIN"
    };

    private static readonly string[] AllForbiddenServerRoles =
    [
        "sysadmin", "securityadmin", "serveradmin", "setupadmin",
        "diskadmin", "dbcreator", "bulkadmin", "processadmin"
    ];

    private static readonly string[] AllForbiddenDbRoles =
    [
        "db_owner", "db_ddladmin", "db_securityadmin", "db_accessadmin", "db_backupoperator"
    ];

    public static string LeastPrivilegeGuidance =>
        "حساب Runtime باید کم‌اختیار باشد: بدون نقش‌های مدیریتی سرور (مثل sysadmin/securityadmin/serveradmin) و بدون نقش‌های db_owner، db_ddladmin، db_securityadmin، db_accessadmin و بدون مجوزهای DDL/CONTROL/CREATE (در سطح سرور، دیتابیس، اسکیما یا آبجکت‌ها/جدول‌ها)؛ فقط با دسترسی خواندن و نوشتن داده (نقش‌های db_datareader و db_datawriter). توجه: پروب فقط مرز مجوزهای بالا را اثبات می‌کند و خودش تضمین نمی‌کند که دسترسی Audit فقط‌افزودنی (append-only) شده است؛ append-only شدن واقعی جدول dbo.VendorAuditEvents فقط با اجرای یک‌بارهٔ اسکریپت DBA یعنی scripts/sql/vendor-audit-runtime-permissions.sql توسط DBA پس از ساخته‌شدن جدول Audit (که نقش VendorAuditAppendOnly را با GRANT SELECT, INSERT و DENY UPDATE, DELETE, ALTER می‌سازد) تأمین می‌شود.";

    public static async Task<RuntimePrivilegeProbe> InspectAsync(
        SqlConnection openConnection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(openConnection);
        await using var command = openConnection.CreateCommand();
        command.CommandTimeout = 15;
        command.CommandText = BuildProbeSql();

        var privilegedServerRoles = new List<string>();
        var privilegedDbRoles = new List<string>();
        var dbPermissions = new List<string>();
        var serverPermissions = new List<string>();
        var isReader = false;
        var isWriter = false;
        var ownsSchemaOrObject = false;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            if (reader.IsDBNull(0) || reader.IsDBNull(1))
            {
                continue;
            }

            var kind = reader.GetString(0);
            var name = reader.GetString(1);
            switch (kind)
            {
                case "p_server_role":
                    privilegedServerRoles.Add(name);
                    break;
                case "p_db_role":
                    privilegedDbRoles.Add(name);
                    break;
                case "db_perm":
                    dbPermissions.Add(name);
                    break;
                case "server_perm":
                    serverPermissions.Add(name);
                    break;
                case "reader":
                    isReader = true;
                    break;
                case "writer":
                    isWriter = true;
                    break;
                case "ownership":
                    ownsSchemaOrObject = true;
                    break;
            }
        }

        return new RuntimePrivilegeProbe(
            privilegedServerRoles,
            privilegedDbRoles,
            dbPermissions,
            serverPermissions,
            isReader,
            isWriter)
        {
            OwnsSchemaOrObject = ownsSchemaOrObject
        };
    }

    public static (bool Allowed, string? MessageFa) Evaluate(RuntimePrivilegeProbe probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        var serverRoles = probe.PrivilegedServerRoles.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dbRoles = probe.PrivilegedDatabaseRoles.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dbPerms = probe.DatabasePermissions.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var serverPerms = probe.ServerPermissions.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var offendingLabels = new List<string>();
        foreach (var role in AllForbiddenServerRoles)
        {
            if (serverRoles.Contains(role)) offendingLabels.Add(role);
        }

        foreach (var role in AllForbiddenDbRoles)
        {
            if (dbRoles.Contains(role)) offendingLabels.Add(role);
        }

        var hasForbiddenDbPermission = dbPerms.Any(IsForbiddenDbPermission);
        var hasForbiddenServerPermission = serverPerms.Any(IsForbiddenServerPermission);
        if (hasForbiddenDbPermission)
        {
            offendingLabels.Add("CONTROL/ALTER/CREATE (database)");
        }

        if (hasForbiddenServerPermission)
        {
            offendingLabels.Add("CONTROL/ALTER ANY (server)");
        }

        if (probe.OwnsSchemaOrObject)
        {
            offendingLabels.Add("مالکیت اسکیما یا آبجکت (Schema/Object Ownership)");
        }

        var hasRead = probe.IsDbDataReader || dbPerms.Contains("SELECT");
        var hasWrite = probe.IsDbDataWriter || (dbPerms.Contains("INSERT") && dbPerms.Contains("UPDATE"));

        if (offendingLabels.Count > 0)
        {
            return (false,
                $"این حساب مجوز بیش از حد Runtime دارد ({string.Join("، ", offendingLabels.Distinct(StringComparer.OrdinalIgnoreCase))}) و نمی‌تواند به‌عنوان حساب Runtime ذخیره شود (شامل هر نقش از sysadmin، db_owner، db_ddladmin، db_securityadmin، db_accessadmin و همچنین securityadmin/serveradmin یا GRANTهای مستقیم/نقش‌های تو در تو با DDL یا CONTROL). " + LeastPrivilegeGuidance);
        }

        if (!hasRead || !hasWrite)
        {
            return (false,
                "حداقل دسترسی خواندن و نوشتن داده برای این حساب Runtime اثبات نشد (هم خواندن و هم نوشتن لازم است). " + LeastPrivilegeGuidance);
        }

        return (true, null);
    }

    internal static string BuildProbeSql()
    {
        var serverRoleValues = string.Join(", ", AllForbiddenServerRoles.Select(r => $"(N'{r}')"));
        var dbRoleValues = string.Join(", ", AllForbiddenDbRoles.Select(r => $"(N'{r}')"));

        // Every identifier/role name is a fixed literal above; no user-supplied string is concatenated.
        return $"""
            SELECT N'p_server_role' AS kind, v.role_name AS name
            FROM (VALUES {serverRoleValues}) AS v(role_name)
            WHERE IS_SRVROLEMEMBER(v.role_name) = 1
            UNION ALL
            SELECT N'p_db_role', v.role_name
            FROM (VALUES {dbRoleValues}) AS v(role_name)
            WHERE IS_MEMBER(v.role_name) = 1
            UNION ALL
            SELECT N'db_perm', CONVERT(nvarchar(128), p.permission_name)
            FROM sys.fn_my_permissions(NULL, N'DATABASE') AS p
            UNION ALL
            SELECT N'server_perm', CONVERT(nvarchar(128), p.permission_name)
            FROM sys.fn_my_permissions(NULL, N'SERVER') AS p
            UNION ALL
            -- Elevated schema (class=3) and object/column (class=1) grants that sys.fn_my_permissions(NULL, N'DATABASE')
            -- does not report: CONTROL / ALTER / TAKE OWNERSHIP / ALTER ANY ... / CREATE ... granted (G or W, never DENY)
            -- to this database user directly, to public, or to a role it belongs to. Fixed literals only; no user input.
            -- COLLATE DATABASE_DEFAULT keeps column 2 aligned with the other UNION ALL branches even though
            -- sys.database_permissions.permission_name carries a system collation different from the database collation.
            SELECT DISTINCT N'db_perm', CONVERT(nvarchar(128), dp.permission_name) COLLATE DATABASE_DEFAULT
            FROM sys.database_permissions AS dp
            INNER JOIN sys.database_principals AS g ON g.principal_id = dp.grantee_principal_id
            WHERE dp.class IN (3, 1)
              AND dp.state IN (N'G', N'W')
              AND (dp.permission_name IN (N'CONTROL', N'ALTER', N'TAKE OWNERSHIP')
                   OR dp.permission_name LIKE N'ALTER ANY %'
                   OR dp.permission_name LIKE N'CREATE %')
              AND (dp.grantee_principal_id = DATABASE_PRINCIPAL_ID()
                   OR g.name = N'public'
                   OR (g.type IN (N'R', N'A') AND IS_MEMBER(g.name) = 1))
            UNION ALL
            -- Database-principal IMPERSONATE grants (dp.class = 4, never DENY): IMPERSONATE ON USER::<ddl-user>
            -- lets Runtime EXECUTE AS a higher-privileged user and perform DDL even without db_ddladmin itself.
            -- Reported as a DatabasePermissions name so Evaluate's IsForbiddenDbPermission refuses it.
            SELECT N'db_perm', CONVERT(nvarchar(128), dp.permission_name) COLLATE DATABASE_DEFAULT
            FROM sys.database_permissions AS dp
            INNER JOIN sys.database_principals AS g ON g.principal_id = dp.grantee_principal_id
            WHERE dp.class = 4
              AND dp.state IN (N'G', N'W')
              AND dp.permission_name = N'IMPERSONATE'
              AND (dp.grantee_principal_id = DATABASE_PRINCIPAL_ID()
                   OR g.name = N'public'
                   OR (g.type IN (N'R', N'A') AND IS_MEMBER(g.name) = 1))
            UNION ALL
            -- Schema ownership (sys.schemas is visible to public) by this user, public, or a role it belongs to:
            -- an owner can ALTER/DROP any object in that schema without explicit ALTER/CONTROL grants.
            -- IMPORTANT: SQL Server ships built-in self-owned schemas named exactly like each fixed database role
            -- (db_owner ... db_datareader ... db_datawriter, s.name = op.name and op.is_fixed_role = 1) whose
            -- s.principal_id equals the role's own principal_id. Those built-in fixed-role schemas belong to the
            -- fixed role itself and confer NO ownership on db_datareader/db_datawriter members; only built-in
            -- fixed-role schemas sharing their name with that fixed role are excluded (NOT (is_fixed_role = 1 AND s.name = op.name)),
            -- so custom schemas owned by this user, public, or a role (even a fixed role on a custom-named schema, or non-built-in name) are still flagged.
            SELECT N'ownership', N'schema'
            FROM sys.schemas AS s
            WHERE s.principal_id = DATABASE_PRINCIPAL_ID()
               OR EXISTS (
                   SELECT 1
                   FROM sys.database_principals AS op
                   WHERE op.principal_id = s.principal_id
                     AND NOT (op.is_fixed_role = 1 AND s.name = op.name)
                     AND (op.name = N'public'
                          OR (op.type IN (N'R', N'A') AND IS_MEMBER(op.name) = 1)))
            UNION ALL
            -- Explicit object ownership override (sys.objects.principal_id) or effective schema-owner fallback:
            -- an object owned by Runtime/public/its role lets Runtime bypass least-privilege enforcement.
            -- Same narrow exclusion ONLY for schema-owner fallback (o.principal_id IS NULL) to a built-in self-owned schema
            -- of a fixed role (os.name = op.name and op.is_fixed_role = 1): objects with an explicit o.principal_id owner
            -- (even when explicitly owned by that fixed role inside its namesake schema) are NOT excluded; direct ownership by
            -- current user and public/custom roles are kept below.
            SELECT N'ownership', N'object'
            FROM sys.objects AS o
            INNER JOIN sys.schemas AS os ON os.schema_id = o.schema_id
            WHERE o.is_ms_shipped = 0
              AND (COALESCE(o.principal_id, os.principal_id) = DATABASE_PRINCIPAL_ID()
                   OR EXISTS (
                       SELECT 1
                       FROM sys.database_principals AS op
                       WHERE op.principal_id = COALESCE(o.principal_id, os.principal_id)
                         AND NOT (op.is_fixed_role = 1 AND os.name = op.name AND o.principal_id IS NULL)
                         AND (op.name = N'public'
                              OR (op.type IN (N'R', N'A') AND IS_MEMBER(op.name) = 1))))
            UNION ALL
            SELECT N'reader', N'db_datareader' WHERE IS_MEMBER('db_datareader') = 1
            UNION ALL
            SELECT N'writer', N'db_datawriter' WHERE IS_MEMBER('db_datawriter') = 1;
            """;
    }

    private static bool IsForbiddenDbPermission(string permission)
    {
        var p = permission.Trim();
        return ForbiddenDbPermissions.Contains(p) ||
               p.StartsWith("CREATE ", StringComparison.OrdinalIgnoreCase) ||
               p.StartsWith("ALTER ANY ", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsForbiddenServerPermission(string permission)
    {
        var p = permission.Trim();
        // Server-scope elevated admin/DDL/impersonation/backup/restore grants (direct GRANTs not covered by the role checks
        // or fn_my_permissions role-permission membership). Default public server grants such as CONNECT SQL and
        // VIEW ANY DATABASE do NOT start with these prefixes and remain allowed for least-privilege Runtime.
        return p.StartsWith("CONTROL", StringComparison.OrdinalIgnoreCase) ||
               p.StartsWith("ALTER ANY ", StringComparison.OrdinalIgnoreCase) ||
               p.StartsWith("CREATE ", StringComparison.OrdinalIgnoreCase) ||
               p.StartsWith("IMPERSONATE ", StringComparison.OrdinalIgnoreCase) ||
               p.StartsWith("BACKUP ", StringComparison.OrdinalIgnoreCase) ||
               p.StartsWith("RESTORE ", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(p, "ALTER SERVER ROLE", StringComparison.OrdinalIgnoreCase);
    }
}
