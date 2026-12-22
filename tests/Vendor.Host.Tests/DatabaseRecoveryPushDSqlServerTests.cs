using System.Net;
using System.Text;
using System.Text.Json;
using Faranou.Vendor.Host.DatabaseRecovery;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Real SQL Server regression test for PR #1028 Push D (fixed-role built-in schema ownership false-positive on
/// clean db_datareader + db_datawriter Runtime accounts vs real user/custom-role/object ownership).
/// Runs on SQL Server 2022 in Vendor CI (FARANO_VENDOR_TEST_SQLSERVER plus FARANO_REQUIRE_VENDOR_SQLSERVER=1,
/// where a missing connection fails via VendorSqlServerRequirement.IsRequired instead of skipping).
/// </summary>
[Collection("VendorDevelopmentDatabaseSequential")]
public sealed class DatabaseRecoveryPushDSqlServerTests
{
    private const string BaselineMigration = "20261206000000_VendorLicenseConfiguration";
    private const string Challenge = "pushd-ownership-probe-challenge";
    private const string AntiforgeryHeader = "X-CSRF-TOKEN";
    private const string ChallengeHeader = "X-Faranou-Setup-Challenge";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task RecoverySql_FixedRoleBuiltInSchemasAreNotRuntimeOwnership()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var saBuilder = new SqlConnectionStringBuilder(baseConnection);
        var server = saBuilder.DataSource;
        var dbName = "FaranouPdDb" + Guid.NewGuid().ToString("N")[..20];
        var emptyDbName = "FaranouPdEmpty" + Guid.NewGuid().ToString("N")[..16];
        var rtLogin = "FaranouPdRt" + Guid.NewGuid().ToString("N")[..15];
        var rtPassword = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var hostRoot = NewTempDir("pd-own");
        PdSqlHttpHost? host = null;

        try
        {
            await CreateDatabaseAsync(baseConnection, dbName, ct);
            await MigrateToBaselineAsync(ConnectionFor(baseConnection, dbName), ct);
            await CreateDatabaseAsync(baseConnection, emptyDbName, ct);
            await CreateLoginAsync(baseConnection, rtLogin, rtPassword, ct);
            var dbCs = ConnectionFor(baseConnection, dbName);
            await AddDbUserWithRolesAsync(dbCs, rtLogin, ["db_datareader", "db_datawriter"], ct);

            // 1) On the real target DB, rt owns zero schemas directly (sys.schemas is visible to public):
            using (var directProbeConn = new SqlConnection(SqlLoginConnection(dbCs, rtLogin, rtPassword)))
            {
                await directProbeConn.OpenAsync(ct);
                Assert.Equal(0, await CountOwnSchemasAsync(directProbeConn, ct));

                var probe = await RecoveryRuntimePrivilegePolicy.InspectAsync(directProbeConn, ct);
                Assert.False(probe.OwnsSchemaOrObject);
                Assert.True(RecoveryRuntimePrivilegePolicy.Evaluate(probe).Allowed);
            }

            // 2) Real HTTP /connection/save with plain db_datareader + db_datawriter returns 200 (not 400):
            host = CreatePdHttpHost(hostRoot, ConnectionFor(baseConnection, emptyDbName));
            using var client = host.Factory.CreateClient(ClientOptions());
            var (token, cookies) = await GetTokensAsync(client);
            var rtSave = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.SaveConnectionPath,
                new SaveRuntimeConnectionRequest(server, dbName, "sql", rtLogin, rtPassword, true),
                token,
                cookies);
            Assert.Equal(HttpStatusCode.OK, rtSave.Status);

            var store = host.Factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            var envelope = await store.LoadAsync(ct);
            Assert.NotNull(envelope);
            Assert.Contains(rtLogin, envelope!.RuntimeConnection, StringComparison.Ordinal);

            // 3) Ownership by a USER-DEFINED (non-fixed) role of which rt is a member is still detected and refused:
            await EnsurePdCustomRoleMembershipAsync(dbCs, "pdCustomOwnerRole", rtLogin, ct);
            await ExecuteDbSqlAsync(dbCs, "CREATE SCHEMA [pdRoleOwnedSch] AUTHORIZATION [pdCustomOwnerRole];", ct);
            using (var roleConn = new SqlConnection(SqlLoginConnection(dbCs, rtLogin, rtPassword)))
            {
                await roleConn.OpenAsync(ct);
                var roleProbe = await RecoveryRuntimePrivilegePolicy.InspectAsync(roleConn, ct);
                Assert.True(roleProbe.OwnsSchemaOrObject);
                Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(roleProbe).Allowed);
            }
            await ExecuteDbSqlAsync(dbCs, "DROP SCHEMA [pdRoleOwnedSch];", ct);

            // 4) Direct schema ownership by rt itself is still detected and refused:
            await ExecuteDbSqlAsync(dbCs, $"CREATE SCHEMA [pdDirectSch] AUTHORIZATION {QuoteIdent(rtLogin)};", ct);
            using (var userOwnerConn = new SqlConnection(SqlLoginConnection(dbCs, rtLogin, rtPassword)))
            {
                await userOwnerConn.OpenAsync(ct);
                var directOwnerProbe = await RecoveryRuntimePrivilegePolicy.InspectAsync(userOwnerConn, ct);
                Assert.True(directOwnerProbe.OwnsSchemaOrObject);
                Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(directOwnerProbe).Allowed);
            }
        }
        finally
        {
            if (host is not null) await host.DisposeAsync();
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, dbName);
            await DropDatabaseSafeAsync(baseConnection, emptyDbName);
            await DropLoginSafeAsync(baseConnection, rtLogin);
            TryDeleteDir(hostRoot);
        }
    }

    [Fact]
    public async Task RecoverySql_FixedRoleExplicitObjectOwnershipAndPublicBoundarySixCasesAndDenyViewAnyDatabase()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var saBuilder = new SqlConnectionStringBuilder(baseConnection);
        var server = saBuilder.DataSource;
        var saUser = saBuilder.UserID;
        var saPassword = saBuilder.Password;
        var dbName = "FaranouPd2Db" + Guid.NewGuid().ToString("N")[..20];
        var emptyDbName = "FaranouPd2Empty" + Guid.NewGuid().ToString("N")[..14];
        var rtLogin = "FaranouPd2Rt" + Guid.NewGuid().ToString("N")[..14];
        var migLogin = "FaranouPd2Mig" + Guid.NewGuid().ToString("N")[..14];
        var rtPassword = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var hostRoot = NewTempDir("pd2-own6");
        PdSqlHttpHost? host = null;

        try
        {
            await CreateDatabaseAsync(baseConnection, dbName, ct);
            var dbCs = ConnectionFor(baseConnection, dbName);
            await MigrateToBaselineAsync(dbCs, ct);
            await CreateDatabaseAsync(baseConnection, emptyDbName, ct);
            await CreateLoginAsync(baseConnection, rtLogin, rtPassword, ct);
            await AddDbUserWithRolesAsync(dbCs, rtLogin, ["db_datareader", "db_datawriter"], ct);

            host = CreatePdHttpHost(hostRoot, ConnectionFor(baseConnection, emptyDbName));
            using var client = host.Factory.CreateClient(ClientOptions());
            var (token, cookies) = await GetTokensAsync(client);
            var rtConnection = SqlLoginConnection(dbCs, rtLogin, rtPassword);
            var store = host.Factory.Services.GetRequiredService<IDatabaseRecoveryStore>();

            // NOTE on MutateRatePolicy budget: /connection/save and /migration-identity/prepare share
            // vendor-db-recovery-mutate (PermitLimit = 3 per 1 minute per IP). This test issues EXACTLY THREE
            // requests on MutateRatePolicy endpoints in total (Case 1 Save, Case 4 Save, final Prepare), so it
            // can never be rejected with HTTP 429. Cases 2, 3, 5 and 6 assert least-privilege refusal/probe via
            // real InspectAsync on the Runtime login's own SQL connection and Evaluate (same code path that
            // /connection/save runs right before saving).

            // Case 1 (clean Runtime): db_datareader + db_datawriter only -> OwnsSchemaOrObject=false, Allowed=true, /connection/save = 200 (Mutate 1/3).
            var cleanProbe = await PdInspectAsRuntimeAsync(dbCs, rtLogin, rtPassword, ct);
            Assert.True(cleanProbe.IsDbDataReader);
            Assert.True(cleanProbe.IsDbDataWriter);
            Assert.False(cleanProbe.OwnsSchemaOrObject);
            Assert.True(RecoveryRuntimePrivilegePolicy.Evaluate(cleanProbe).Allowed);
            Assert.Equal(HttpStatusCode.OK, await PdSaveRuntimeHttpStatusAsync(client, server, dbName, rtLogin, rtPassword, token, cookies));
            var envelopeAfterClean = await store.LoadAsync(ct);
            Assert.NotNull(envelopeAfterClean);
            Assert.False(string.IsNullOrWhiteSpace(envelopeAfterClean!.RuntimeConnection));
            var revisionAfterClean = DatabaseRecoveryStore.GetRevision(envelopeAfterClean);

            // Case 2 (direct object ownership by the Runtime user itself -> COALESCE(..., ...) = DATABASE_PRINCIPAL_ID()):
            await ExecuteDbSqlAsync(dbCs, "CREATE TABLE dbo.PdDirectOwnTbl (id int NOT NULL);", ct);
            await ExecuteDbSqlAsync(dbCs, $"ALTER AUTHORIZATION ON OBJECT::dbo.PdDirectOwnTbl TO {QuoteIdent(rtLogin)};", ct);
            Assert.Equal(1, await PdScalarIntAsync(
                dbCs,
                "SELECT COUNT(*) FROM sys.objects WHERE name = N'PdDirectOwnTbl' AND principal_id IS NOT NULL;",
                ct));
            var directProbe = await PdInspectAsRuntimeAsync(dbCs, rtLogin, rtPassword, ct);
            Assert.True(directProbe.OwnsSchemaOrObject);
            Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(directProbe).Allowed);
            await ExecuteDbSqlAsync(dbCs, "DROP TABLE dbo.PdDirectOwnTbl;", ct);
            Assert.False((await PdInspectAsRuntimeAsync(dbCs, rtLogin, rtPassword, ct)).OwnsSchemaOrObject);

            // Case 3 (ownership by a custom user-defined role of which Runtime is a member, zero extra grants on role):
            await EnsurePdCustomRoleMembershipAsync(dbCs, "pd2CustOwnRole", rtLogin, ct);
            await ExecuteDbSqlAsync(dbCs, "CREATE TABLE dbo.PdCustOwnTbl (id int NOT NULL);", ct);
            await ExecuteDbSqlAsync(dbCs, "ALTER AUTHORIZATION ON OBJECT::dbo.PdCustOwnTbl TO [pd2CustOwnRole];", ct);
            await ExecuteDbSqlAsync(dbCs, "CREATE SCHEMA [pd2CustOwnSch] AUTHORIZATION [pd2CustOwnRole];", ct);
            var customRoleProbe = await PdInspectAsRuntimeAsync(dbCs, rtLogin, rtPassword, ct);
            Assert.True(customRoleProbe.OwnsSchemaOrObject);
            Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(customRoleProbe).Allowed);
            await ExecuteDbSqlAsync(dbCs, "DROP TABLE dbo.PdCustOwnTbl;", ct);
            await ExecuteDbSqlAsync(dbCs, "DROP SCHEMA [pd2CustOwnSch];", ct);
            var afterCustomCleanup = await PdInspectAsRuntimeAsync(dbCs, rtLogin, rtPassword, ct);
            Assert.False(afterCustomCleanup.OwnsSchemaOrObject);
            Assert.True(RecoveryRuntimePrivilegePolicy.Evaluate(afterCustomCleanup).Allowed);

            // Case 4 (CORE NEW2): object in built-in self-named schema [db_datareader] (os.name = 'db_datareader')
            // with an EXPLICIT o.principal_id (= db_datareader principal_id, IS NOT NULL, NOT schema-owner fallback)
            // while op.is_fixed_role = 1 and os.name = op.name. Runtime belongs to db_datareader (IS_MEMBER = 1).
            await ExecuteDbSqlAsync(dbCs, "CREATE TABLE [db_datareader].[PdFixedExplicitTbl] (id int NOT NULL);", ct);
            await ExecuteDbSqlAsync(dbCs, "ALTER AUTHORIZATION ON OBJECT::[db_datareader].[PdFixedExplicitTbl] TO [dbo];", ct);
            await ExecuteDbSqlAsync(dbCs, "ALTER AUTHORIZATION ON OBJECT::[db_datareader].[PdFixedExplicitTbl] TO [db_datareader];", ct);
            Assert.Equal(1, await PdScalarIntAsync(
                dbCs,
                "SELECT COUNT(*) FROM sys.objects AS o INNER JOIN sys.schemas AS s ON s.schema_id = o.schema_id " +
                "INNER JOIN sys.database_principals AS p ON p.principal_id = o.principal_id " +
                "WHERE s.name = N'db_datareader' AND o.name = N'PdFixedExplicitTbl' AND o.principal_id IS NOT NULL " +
                "AND p.name = N'db_datareader' AND p.is_fixed_role = 1;",
                ct));
            // Also prove Runtime session itself sees the explicit o.principal_id row in sys.objects:
            Assert.Equal(1, await PdScalarIntAsync(
                rtConnection,
                "SELECT COUNT(*) FROM sys.objects WHERE name = N'PdFixedExplicitTbl' AND principal_id IS NOT NULL;",
                ct));
            var fixedProbe = await PdInspectAsRuntimeAsync(dbCs, rtLogin, rtPassword, ct);
            var fixedSaveStatus = await PdSaveRuntimeHttpStatusAsync(client, server, dbName, rtLogin, rtPassword, token, cookies);
            // Mutate 2/3: on the overbroad policy this returns 200 OK instead of 400 BadRequest.
            Assert.Equal(HttpStatusCode.BadRequest, fixedSaveStatus);
            Assert.True(fixedProbe.OwnsSchemaOrObject);
            Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(fixedProbe).Allowed);
            var fixedEnvelope = await store.LoadAsync(ct);
            Assert.NotNull(fixedEnvelope);
            Assert.Equal(revisionAfterClean, DatabaseRecoveryStore.GetRevision(fixedEnvelope!));
            await ExecuteDbSqlAsync(dbCs, "DROP TABLE [db_datareader].[PdFixedExplicitTbl];", ct);
            Assert.False((await PdInspectAsRuntimeAsync(dbCs, rtLogin, rtPassword, ct)).OwnsSchemaOrObject);

            // Case 5a (schema-owner fallback preserved): plain table in [db_datareader] with o.principal_id NULL
            // is owned via schema-owner fallback only -> built-in self-named fixed-role schema exclusion keeps it clean.
            await ExecuteDbSqlAsync(dbCs, "CREATE TABLE [db_datareader].[PdFixedFallbackTbl] (id int NOT NULL);", ct);
            Assert.Equal(1, await PdScalarIntAsync(
                dbCs,
                "SELECT COUNT(*) FROM sys.objects WHERE name = N'PdFixedFallbackTbl' AND principal_id IS NULL;",
                ct));
            var fallbackProbe = await PdInspectAsRuntimeAsync(dbCs, rtLogin, rtPassword, ct);
            Assert.False(fallbackProbe.OwnsSchemaOrObject);
            Assert.True(RecoveryRuntimePrivilegePolicy.Evaluate(fallbackProbe).Allowed);

            // Case 5b (custom-named schema owned by fixed role db_datareader is NOT exempt): os.name != op.name -> flagged.
            await ExecuteDbSqlAsync(dbCs, "CREATE SCHEMA [pdFixedCustomSch] AUTHORIZATION [db_datareader];", ct);
            var fixedCustomSchProbe = await PdInspectAsRuntimeAsync(dbCs, rtLogin, rtPassword, ct);
            Assert.True(fixedCustomSchProbe.OwnsSchemaOrObject);
            Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(fixedCustomSchProbe).Allowed);
            await ExecuteDbSqlAsync(dbCs, "DROP SCHEMA [pdFixedCustomSch];", ct);
            await ExecuteDbSqlAsync(dbCs, "DROP TABLE [db_datareader].[PdFixedFallbackTbl];", ct);
            Assert.False((await PdInspectAsRuntimeAsync(dbCs, rtLogin, rtPassword, ct)).OwnsSchemaOrObject);

            // Case 6 (public): public role membership is 1 for every user; public has principal_id=0 and is_fixed_role=0;
            // clean DB is not flagged, and an (empty) schema owned by public (s.principal_id = 0) IS flagged.
            Assert.Equal(1, await PdScalarIntAsync(rtConnection, "SELECT IS_MEMBER(N'public');", ct));
            Assert.Equal(1, await PdScalarIntAsync(
                dbCs,
                "SELECT COUNT(*) FROM sys.database_principals WHERE name = N'public' AND principal_id = 0 AND is_fixed_role = 0;",
                ct));
            await ExecuteDbSqlAsync(dbCs, "CREATE SCHEMA [pdPublicOwnSch] AUTHORIZATION [dbo];", ct);
            await ExecuteDbSqlAsync(dbCs, "ALTER AUTHORIZATION ON SCHEMA::[pdPublicOwnSch] TO [public];", ct);
            Assert.Equal(1, await PdScalarIntAsync(
                dbCs,
                "SELECT COUNT(*) FROM sys.schemas WHERE name = N'pdPublicOwnSch' AND principal_id = 0;",
                ct));
            var publicOwnProbe = await PdInspectAsRuntimeAsync(dbCs, rtLogin, rtPassword, ct);
            Assert.True(publicOwnProbe.OwnsSchemaOrObject);
            Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(publicOwnProbe).Allowed);
            await ExecuteDbSqlAsync(dbCs, "ALTER AUTHORIZATION ON SCHEMA::[pdPublicOwnSch] TO [dbo];", ct);
            await ExecuteDbSqlAsync(dbCs, "DROP SCHEMA [pdPublicOwnSch];", ct);
            var cleanBeforePrepare = await PdInspectAsRuntimeAsync(dbCs, rtLogin, rtPassword, ct);
            Assert.False(cleanBeforePrepare.OwnsSchemaOrObject);
            Assert.True(RecoveryRuntimePrivilegePolicy.Evaluate(cleanBeforePrepare).Allowed);

            // Deny VIEW ANY DATABASE and exact Migration roles preserved on clean target after Prepare (Mutate 3/3):
            var envelopeBeforePrepare = await store.LoadAsync(ct);
            Assert.NotNull(envelopeBeforePrepare);
            Assert.Equal(revisionAfterClean, DatabaseRecoveryStore.GetRevision(envelopeBeforePrepare!));

            var prepare = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(
                    server, dbName, saUser, saPassword, false, migLogin, null, true, ExpectedRevision: revisionAfterClean),
                token,
                cookies);
            Assert.True(prepare.Status == HttpStatusCode.OK, $"Prepare failed with {(int)prepare.Status}: {prepare.Raw}");

            Assert.Equal(1, await PdRoleMemberCountAsync(dbCs, migLogin, "db_ddladmin", ct));
            Assert.Equal(1, await PdRoleMemberCountAsync(dbCs, migLogin, "db_datareader", ct));
            Assert.Equal(1, await PdRoleMemberCountAsync(dbCs, migLogin, "db_datawriter", ct));
            Assert.Equal(0, await PdRoleMemberCountAsync(dbCs, migLogin, "db_owner", ct));
            Assert.True(await PdDenyViewAnyDatabaseCountAsync(baseConnection, migLogin, ct) >= 1);
        }
        finally
        {
            if (host is not null) await host.DisposeAsync();
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, dbName);
            await DropDatabaseSafeAsync(baseConnection, emptyDbName);
            await DropLoginSafeAsync(baseConnection, rtLogin);
            await DropLoginSafeAsync(baseConnection, migLogin);
            TryDeleteDir(hostRoot);
        }
    }

    private static async Task<int> CountOwnSchemasAsync(SqlConnection openConnection, CancellationToken ct)
    {
        await using var command = openConnection.CreateCommand();
        command.CommandText = "SELECT COUNT(1) FROM sys.schemas WHERE principal_id = DATABASE_PRINCIPAL_ID();";
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct));
    }

    private static async Task<RuntimePrivilegeProbe> PdInspectAsRuntimeAsync(
        string dbConnection, string rtLogin, string rtPassword, CancellationToken ct)
    {
        await using var connection = new SqlConnection(SqlLoginConnection(dbConnection, rtLogin, rtPassword));
        await connection.OpenAsync(ct);
        return await RecoveryRuntimePrivilegePolicy.InspectAsync(connection, ct);
    }

    private static async Task<int> PdScalarIntAsync(string connectionString, string sql, CancellationToken ct)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 60;
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct));
    }

    private static async Task<HttpStatusCode> PdSaveRuntimeHttpStatusAsync(
        HttpClient client,
        string server,
        string dbName,
        string rtLogin,
        string rtPassword,
        string token,
        List<string> cookies)
    {
        var result = await PostJsonAsync(
            client,
            DatabaseRecoveryEndpoints.SaveConnectionPath,
            new SaveRuntimeConnectionRequest(server, dbName, "sql", rtLogin, rtPassword, true),
            token,
            cookies);
        return result.Status;
    }

    private static async Task<int> PdRoleMemberCountAsync(
        string dbConnection, string userName, string roleName, CancellationToken ct)
    {
        await using var connection = new SqlConnection(dbConnection);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 60;
        command.CommandText =
            "SELECT COUNT(*) FROM sys.database_role_members rm " +
            "INNER JOIN sys.database_principals r ON rm.role_principal_id = r.principal_id " +
            "INNER JOIN sys.database_principals m ON rm.member_principal_id = m.principal_id " +
            "WHERE m.name = @user AND r.name = @role";
        command.Parameters.Add("@user", System.Data.SqlDbType.NVarChar, 128).Value = userName;
        command.Parameters.Add("@role", System.Data.SqlDbType.NVarChar, 128).Value = roleName;
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct));
    }

    private static async Task<int> PdDenyViewAnyDatabaseCountAsync(string baseConnection, string loginName, CancellationToken ct)
    {
        await using var connection = new SqlConnection(MasterConnection(baseConnection));
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 60;
        command.CommandText =
            "SELECT COUNT(*) FROM sys.server_permissions sp " +
            "INNER JOIN sys.server_principals p ON sp.grantee_principal_id = p.principal_id " +
            "WHERE p.name = @login AND sp.permission_name = N'VIEW ANY DATABASE' AND sp.state = N'D'";
        command.Parameters.Add("@login", System.Data.SqlDbType.NVarChar, 128).Value = loginName;
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct));
    }

    private static bool TryGetBaseConnection(out string baseConnection)
    {
        baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER") ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(baseConnection)) return true;
        if (VendorSqlServerRequirement.IsRequired)
        {
            Assert.Fail("FARANO_REQUIRE_VENDOR_SQLSERVER=1 requires FARANO_VENDOR_TEST_SQLSERVER.");
        }

        Assert.Skip("FARANO_VENDOR_TEST_SQLSERVER is not configured; SQL Server integration test skipped.");
        return false;
    }

    private static WebApplicationFactoryClientOptions ClientOptions() => new()
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false
    };

    private static string ConnectionFor(string baseConnection, string database)
    {
        var builder = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = database, Pooling = false };
        return builder.ConnectionString;
    }

    private static string MasterConnection(string baseConnection) => ConnectionFor(baseConnection, "master");

    private static string SqlLoginConnection(string dbConnection, string userId, string password)
    {
        var b = new SqlConnectionStringBuilder(dbConnection)
        {
            IntegratedSecurity = false,
            UserID = userId,
            Password = password,
            Pooling = false
        };
        return b.ConnectionString;
    }

    private static string QuoteIdent(string identifier) => "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]";

    private static async Task ExecuteDbSqlAsync(string dbConnection, string sql, CancellationToken ct)
    {
        await using var connection = new SqlConnection(dbConnection);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 60;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task EnsurePdCustomRoleMembershipAsync(
        string dbConnection, string roleName, string loginName, CancellationToken ct)
    {
        await using var connection = new SqlConnection(dbConnection);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 60;
        command.CommandText = """
            IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = @role AND type = 'R')
            BEGIN
                DECLARE @createSql nvarchar(max) = N'CREATE ROLE ' + QUOTENAME(@role) + N' AUTHORIZATION [dbo];';
                EXEC sys.sp_executesql @createSql;
            END;
            IF IS_ROLEMEMBER(@role, @userName) <> 1
                EXEC sys.sp_addrolemember @rolename = @role, @membername = @userName;
            """;
        command.Parameters.Add(new SqlParameter("@role", System.Data.SqlDbType.NVarChar, 128) { Value = roleName });
        command.Parameters.Add(new SqlParameter("@userName", System.Data.SqlDbType.NVarChar, 128) { Value = loginName });
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task MigrateToBaselineAsync(string connectionString, CancellationToken ct)
    {
        await using var db = new VendorDbContext(RecoveryDbContextOptions.Create(connectionString, 600));
        var migrator = ((IInfrastructure<IServiceProvider>)db.Database).Instance.GetRequiredService<IMigrator>();
        await migrator.MigrateAsync(BaselineMigration, ct);
    }

    private static async Task CreateDatabaseAsync(string baseConnection, string name, CancellationToken ct)
    {
        await using var connection = new SqlConnection(MasterConnection(baseConnection));
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 60;
        command.CommandText = "IF DB_ID(@db) IS NULL BEGIN DECLARE @s nvarchar(max) = N'CREATE DATABASE ' + QUOTENAME(@db); EXEC sys.sp_executesql @s; END";
        command.Parameters.Add(new SqlParameter("@db", System.Data.SqlDbType.NVarChar, 128) { Value = name });
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task CreateLoginAsync(string baseConnection, string login, string password, CancellationToken ct)
    {
        await using var connection = new SqlConnection(MasterConnection(baseConnection));
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 60;
        command.CommandText = "IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = @login AND type = 'S') BEGIN DECLARE @sql nvarchar(max) = N'CREATE LOGIN ' + QUOTENAME(@login) + N' WITH PASS' + N'WORD = N' + QUOTENAME(@pw, '''') + N', CHECK_POLICY = ON'; EXEC sys.sp_executesql @sql; END";
        command.Parameters.Add(new SqlParameter("@login", System.Data.SqlDbType.NVarChar, 128) { Value = login });
        command.Parameters.Add(new SqlParameter("@pw", System.Data.SqlDbType.NVarChar, 256) { Value = password });
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task AddDbUserWithRolesAsync(string dbConnection, string login, string[] roles, CancellationToken ct)
    {
        await using var connection = new SqlConnection(dbConnection);
        await connection.OpenAsync(ct);
        await using (var createUser = connection.CreateCommand())
        {
            createUser.CommandTimeout = 60;
            createUser.CommandText = "IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = @login) BEGIN DECLARE @sql nvarchar(max) = N'CREATE USER ' + QUOTENAME(@login) + N' FOR LOGIN ' + QUOTENAME(@login); EXEC sys.sp_executesql @sql; END";
            createUser.Parameters.Add(new SqlParameter("@login", System.Data.SqlDbType.NVarChar, 128) { Value = login });
            await createUser.ExecuteNonQueryAsync(ct);
        }

        foreach (var role in roles)
        {
            await using var addRole = connection.CreateCommand();
            addRole.CommandTimeout = 60;
            addRole.CommandText = "IF IS_ROLEMEMBER(@role, @login) <> 1 EXEC sys.sp_addrolemember @rolename = @role, @membername = @login;";
            addRole.Parameters.Add(new SqlParameter("@role", System.Data.SqlDbType.NVarChar, 128) { Value = role });
            addRole.Parameters.Add(new SqlParameter("@login", System.Data.SqlDbType.NVarChar, 128) { Value = login });
            await addRole.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task DropDatabaseSafeAsync(string baseConnection, string name)
    {
        try
        {
            await using var connection = new SqlConnection(MasterConnection(baseConnection));
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 60;
            command.CommandText = "IF DB_ID(@db) IS NOT NULL BEGIN DECLARE @s nvarchar(max) = N'ALTER DATABASE ' + QUOTENAME(@db) + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE ' + QUOTENAME(@db); EXEC sys.sp_executesql @s; END";
            command.Parameters.Add(new SqlParameter("@db", System.Data.SqlDbType.NVarChar, 128) { Value = name });
            await command.ExecuteNonQueryAsync();
        }
        catch (SqlException)
        {
            // Best-effort cleanup.
        }
    }

    private static async Task DropLoginSafeAsync(string baseConnection, string login)
    {
        try
        {
            await using var connection = new SqlConnection(MasterConnection(baseConnection));
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 60;
            command.CommandText = "IF EXISTS (SELECT 1 FROM sys.server_principals WHERE name = @login AND type = 'S') BEGIN DECLARE @sql nvarchar(max) = N'DROP LOGIN ' + QUOTENAME(@login); EXEC sys.sp_executesql @sql; END";
            command.Parameters.Add(new SqlParameter("@login", System.Data.SqlDbType.NVarChar, 128) { Value = login });
            await command.ExecuteNonQueryAsync();
        }
        catch (SqlException)
        {
            // Best-effort cleanup.
        }
    }

    private static PdSqlHttpHost CreatePdHttpHost(string storeRoot, string hostDbConnection)
    {
        var storeDir = Path.Combine(storeRoot, "store");
        var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(webHost =>
            {
                webHost.ConfigureAppConfiguration((_, configuration) =>
                {
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:VendorDb"] = hostDbConnection,
                        ["SchemaUpdate:Mode"] = "Confirm",
                        [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir,
                        ["DataProtection:KeysDirectory"] = Path.Combine(storeRoot, "dp-keys")
                    });
                });
                webHost.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IHostedService>();
                    services.RemoveAll<IVendorAuditWriter>();
                    services.AddScoped<IVendorAuditWriter, PdUnavailableAuditWriter>();
                    services.RemoveAll<VendorDatabaseRecoveryChallenge>();
                    services.AddSingleton(new VendorDatabaseRecoveryChallenge(Challenge));
                    services.AddSingleton<IStartupFilter, PdLoopbackStartupFilter>();
                });
            });
        return new PdSqlHttpHost(factory);
    }

    private static async Task<(string Token, List<string> Cookies)> GetTokensAsync(HttpClient client)
    {
        using var response = await client.GetAsync(DatabaseRecoveryEndpoints.AntiforgeryPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var token = doc.RootElement.GetProperty("requestToken").GetString()!;
        var cookies = new List<string>();
        foreach (var header in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
        {
            cookies.Add(header.Split(';')[0].Trim());
        }

        return (token, cookies);
    }

    private static async Task<(HttpStatusCode Status, string Raw)> PostJsonAsync<T>(
        HttpClient client, string path, T body, string token, List<string> cookies)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation(ChallengeHeader, Challenge);
        request.Headers.TryAddWithoutValidation(AntiforgeryHeader, token);
        request.Headers.TryAddWithoutValidation("Origin", "https://localhost");
        request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies));
        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static string NewTempDir(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), $"faranou-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    private sealed class PdUnavailableAuditWriter : IVendorAuditWriter
    {
        public Task<VendorAuditWriteResult> AppendAsync(VendorAuditWriteRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Simulated unreachable host DI Vendor audit writer.");
    }

    private sealed class PdLoopbackStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                app.Use(async (context, nextMiddleware) =>
                {
                    context.Connection.RemoteIpAddress ??= IPAddress.Loopback;
                    context.Connection.LocalIpAddress ??= IPAddress.Loopback;
                    await nextMiddleware(context);
                });
                next(app);
            };
    }

    private sealed class PdSqlHttpHost(WebApplicationFactory<Program> factory) : IAsyncDisposable
    {
        public WebApplicationFactory<Program> Factory { get; } = factory;

        public async ValueTask DisposeAsync()
        {
            await Factory.DisposeAsync();
        }
    }
}
