using Microsoft.Data.SqlClient;

namespace Faranou.Vendor.Host.DatabaseRecovery;

/// <summary>
/// Snapshot of the connected Runtime login's effective privileges (membership including nested database roles,
/// and effective permissions via <c>sys.fn_my_permissions</c> which also includes direct grants and role-inherited grants).
/// Contains only static role and permission names (never secrets, never exception messages).
/// </summary>
internal sealed record RuntimePrivilegeProbe(
    IReadOnlyList<string> PrivilegedServerRoles,
    IReadOnlyList<string> PrivilegedDatabaseRoles,
    IReadOnlyList<string> DatabasePermissions,
    IReadOnlyList<string> ServerPermissions,
    bool IsDbDataReader,
    bool IsDbDataWriter);

/// <summary>
/// Least-privilege verification for a Runtime account saved by recovery (Issue #1026, D-145).
/// Goes beyond three role names:
/// - Refuses sysadmin/securityadmin/serveradmin (and other server management roles) plus
///   db_owner/db_ddladmin/db_securityadmin/db_accessadmin/db_backupoperator.
/// - Refuses effective DDL/control/backup permissions from sys.fn_my_permissions at database and server scope
///   (covers direct GRANTs, database roles and nested roles — sys.fn_my_permissions evaluates effective access).
/// - Requires positive data read AND write access (db_datareader or SELECT permission; db_datawriter or INSERT+UPDATE permissions).
///
/// Honest scope/limitation (documented in D-145 addendum and Vendor/README.md):
/// This proves effective privileges readable by SQL Server's own metadata functions for the connected principal.
/// It does not execute schema changes and does not require the optional DBA script
/// <c>scripts/sql/vendor-audit-runtime-permissions.sql</c> to have already run: until a DBA runs that script once,
/// audit writes can use the local owner-only .audit fallback with auditRecorded=false (D-145 risk #3).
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
        "حساب Runtime باید کم‌اختیار باشد: بدون نقش‌های مدیریتی سرور (مثل sysadmin/securityadmin/serveradmin) و بدون نقش‌های db_owner، db_ddladmin، db_securityadmin، db_accessadmin و بدون مجوزهای DDL/CONTROL/CREATE؛ فقط با دسترسی خواندن و نوشتن داده (نقش‌های db_datareader و db_datawriter و طبق نیاز اجرای یک‌بارهٔ DBA از اسکریپت scripts/sql/vendor-audit-runtime-permissions.sql نقش فقط‌افزودنی Audit برای VendorAuditAppendOnly).";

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
            }
        }

        return new RuntimePrivilegeProbe(
            privilegedServerRoles,
            privilegedDbRoles,
            dbPermissions,
            serverPermissions,
            isReader,
            isWriter);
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
        return p.StartsWith("CONTROL", StringComparison.OrdinalIgnoreCase) ||
               p.StartsWith("ALTER ANY ", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(p, "ALTER SERVER ROLE", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(p, "CREATE LOGIN", StringComparison.OrdinalIgnoreCase);
    }
}
