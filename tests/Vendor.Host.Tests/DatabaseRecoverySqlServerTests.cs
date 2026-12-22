using System.Net;
using System.Text.Json;
using System.Text;
using Faranou.Vendor.Host.DatabaseRecovery;
using Faranou.Vendor.Host.Errors;
using Faranou.Vendor.Host.Schema;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Real SQL Server coverage for Issue #1026 (runs in Vendor CI where FARANO_VENDOR_TEST_SQLSERVER is set;
/// never skips in CI thanks to the FARANO_REQUIRE_VENDOR_SQLSERVER discipline).
/// Proves: real four-stage diagnosis separating 18456 auth failure from network and real InitialCatalog open
/// (not sys.databases enumeration), refusal to save sysadmin/db_ddladmin as Runtime, least-privilege Runtime save
/// with .dat/.audit hygiene, separate migration identity on the same DB (db_ddladmin+db_datareader+db_datawriter,
/// DENY VIEW ANY DATABASE, no db_owner/server roles), service_broker_guid identity proof under DENY VIEW ANY DATABASE,
/// step-4 safe apply from baseline 20261206000000_VendorLicenseConfiguration, refusal of empty (Unsafe) DBs, and
/// that Runtime never gains DDL and migration login never gets db_owner.
/// </summary>
public sealed class DatabaseRecoverySqlServerTests
{
    private const string BaselineMigration = "20261206000000_VendorLicenseConfiguration";
    private const string SafeAfterBaseline1 = "20261208000000_VendorV3SubjectEntitlements";
    private const string SafeAfterBaseline2 = "20261218092937_VendorAddInstallationRegistration";
    private const string Challenge = "sql-integration-challenge-1026-xyz";
    private const string AntiforgeryHeader = "X-CSRF-TOKEN";
    private const string ChallengeHeader = "X-Faranou-Setup-Challenge";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Diagnose_AndSaveRuntime_OnRealSqlServer_SeparateStagesAndLeastPrivilege()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var saBuilder = new SqlConnectionStringBuilder(baseConnection);
        var server = saBuilder.DataSource;
        var saUser = saBuilder.UserID;
        var saPassword = saBuilder.Password;

        var dbName = "FaranouRecDb" + Guid.NewGuid().ToString("N")[..20];
        var rtLogin = "FaranouRt" + Guid.NewGuid().ToString("N")[..16];
        var rtPassword = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var ddlLogin = "FaranouDdl" + Guid.NewGuid().ToString("N")[..16];
        var ddlPassword = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var extraLogin = "FaranouRta" + Guid.NewGuid().ToString("N")[..16];
        var extraPassword = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var hostRoot = NewTempDir("sql-http-a");
        var extraRootDir = NewTempDir("sql-http-a-extra");
        var replHostRoot = NewTempDir("sql-http-a-repl");
        SqlHttpHost? host = null;
        SqlHttpHost? extraHost = null;
        SqlHttpHost? replaceHost = null;

        try
        {
            await CreateDatabaseAsync(baseConnection, dbName, ct);
            await MigrateToBaselineAsync(ConnectionFor(baseConnection, dbName), ct);

            await CreateLoginAsync(baseConnection, rtLogin, rtPassword, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, dbName), rtLogin, ["db_datareader", "db_datawriter"], ct);

            await CreateLoginAsync(baseConnection, ddlLogin, ddlPassword, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, dbName), ddlLogin, ["db_ddladmin"], ct);

            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
            var diagnoser = new DatabaseRecoveryDiagnoser(configuration);

            // A1: network unreachable -> network failed, the other three not_reached.
            var netFailure = await diagnoser.DiagnoseAsync(
                new DatabaseDiagnoseRequest("localhost,1", dbName, "sql", "nobody_login", "SomeRandomPw-12345!", null), ct);
            Assert.Equal("network", netFailure.Stages[0].Stage);
            Assert.Equal("failed", netFailure.Stages[0].Status);
            Assert.StartsWith("database_", netFailure.Stages[0].Code, StringComparison.Ordinal);
            Assert.All(netFailure.Stages.Skip(1), stage => Assert.Equal("not_reached", stage.Status));

            // A2: wrong password (SQL 18456 on master) -> network succeeded, authentication failed; never leaks error text.
            var wrongPassword = "WrongAuthPw-" + Guid.NewGuid().ToString("N");
            var authFailure = await diagnoser.DiagnoseAsync(
                new DatabaseDiagnoseRequest(server, dbName, "sql", saUser, wrongPassword, null), ct);
            Assert.Equal("succeeded", authFailure.Stages[0].Status);
            Assert.Equal("authentication", authFailure.Stages[1].Stage);
            Assert.Equal("failed", authFailure.Stages[1].Status);
            Assert.Equal(ErrorCatalog.DatabaseAuthenticationFailed, authFailure.Stages[1].Code);
            Assert.Equal("not_reached", authFailure.Stages[2].Status);
            Assert.Equal("not_reached", authFailure.Stages[3].Status);
            var authJson = JsonSerializer.Serialize(authFailure);
            Assert.DoesNotContain(wrongPassword, authJson, StringComparison.Ordinal);
            Assert.DoesNotContain("Login failed", authJson, StringComparison.OrdinalIgnoreCase);

            // A3: correct credentials, non-existent target DB -> DB access tested by real open on InitialCatalog=<target>.
            var missingDbName = "FaranouMissing" + Guid.NewGuid().ToString("N")[..12];
            var dbAccessFailure = await diagnoser.DiagnoseAsync(
                new DatabaseDiagnoseRequest(server, missingDbName, "sql", saUser, saPassword, null), ct);
            Assert.Equal("succeeded", dbAccessFailure.Stages[0].Status);
            Assert.Equal("succeeded", dbAccessFailure.Stages[1].Status);
            Assert.Equal("database_access", dbAccessFailure.Stages[2].Stage);
            Assert.Equal("failed", dbAccessFailure.Stages[2].Status);
            Assert.Equal(ErrorCatalog.DatabaseAccessDenied, dbAccessFailure.Stages[2].Code);
            Assert.Equal("not_reached", dbAccessFailure.Stages[3].Status);

            // A4: least-privilege runtime account (db_datareader+db_datawriter only) reaches DB and reads schema status
            // while DdlCapable stays false (schema_permissions reports pending migrations and need for separate DDL identity).
            var leastPrivDiag = await diagnoser.DiagnoseAsync(
                new DatabaseDiagnoseRequest(server, dbName, "sql", rtLogin, rtPassword, null), ct);
            Assert.Equal("succeeded", leastPrivDiag.Stages[0].Status);
            Assert.Equal("succeeded", leastPrivDiag.Stages[1].Status);
            Assert.Equal("succeeded", leastPrivDiag.Stages[2].Status);
            var schemaStage = leastPrivDiag.Stages[3];
            Assert.Equal("schema_permissions", schemaStage.Stage);
            Assert.Equal(false, schemaStage.DdlCapable);
            Assert.NotNull(leastPrivDiag.Schema);
            Assert.Equal("UpdateRequired", leastPrivDiag.Schema!.State);
            Assert.True(leastPrivDiag.Schema.PendingCount >= 1);
            Assert.Equal(0, leastPrivDiag.Schema.ReviewRequiredCount);

            // B) HTTP pre-login /connection/save: refuses sysadmin (sa), refuses db_ddladmin-only account, accepts least-priv Runtime.
            host = CreateHttpHost(hostRoot, ConnectionFor(baseConnection, dbName));
            using var client = host.Factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false
            });
            var (token, cookies) = await GetTokensAsync(client);

            var saSave = await PostJsonAsync(client, DatabaseRecoveryEndpoints.SaveConnectionPath,
                new SaveRuntimeConnectionRequest(server, dbName, "sql", saUser, saPassword, true), token, cookies);
            Assert.Equal(400, (int)saSave.Status);

            var ddlSave = await PostJsonAsync(client, DatabaseRecoveryEndpoints.SaveConnectionPath,
                new SaveRuntimeConnectionRequest(server, dbName, "sql", ddlLogin, ddlPassword, true), token, cookies);
            Assert.Equal(400, (int)ddlSave.Status);
            Assert.Contains("db_ddladmin", ddlSave.Raw, StringComparison.Ordinal);
            Assert.Contains("db_datareader", ddlSave.Raw, StringComparison.Ordinal);

            var rtSave = await PostJsonAsync(client, DatabaseRecoveryEndpoints.SaveConnectionPath,
                new SaveRuntimeConnectionRequest(server, dbName, "sql", rtLogin, rtPassword, true), token, cookies);
            Assert.Equal(200, (int)rtSave.Status);
            var saveDto = JsonSerializer.Deserialize<SaveRuntimeConnectionResponse>(rtSave.Raw, JsonOptions)!;
            Assert.True(saveDto.Success);
            // Target-bound audit (review_1 arch 3): audit is written ONLY into the proven target DB using the
            // runtime connection (never host DI IVendorAuditWriter, which was replaced with an unavailable fake).
            // If target insert is permitted, AuditRecorded=true and a row exists in dbo.VendorAuditEvents on dbName;
            // otherwise local .audit fallback is used and auditRecorded stays false.
            Assert.True(saveDto.AuditRecorded != saveDto.LocalAuditRecorded, $"Unexpected audit flags: {rtSave.Raw}");
            Assert.DoesNotContain(rtPassword, rtSave.Raw, StringComparison.Ordinal);

            var storeDir = Path.Combine(hostRoot, "store");
            var dataFile = Path.Combine(storeDir, DatabaseRecoveryStore.ProtectedFileName);
            Assert.True(File.Exists(dataFile));
            Assert.Empty(Directory.GetFiles(storeDir, "*.json", SearchOption.AllDirectories));

            if (saveDto.AuditRecorded)
            {
                Assert.True(await AuditActionCountAsync(ConnectionFor(baseConnection, dbName), "vendor.database.recovery.saved", ct) >= 1);
            }

            if (saveDto.LocalAuditRecorded)
            {
                var auditFile = Path.Combine(storeDir, DatabaseRecoveryStore.LocalAuditFileName);
                Assert.True(File.Exists(auditFile));
                var auditText = await File.ReadAllTextAsync(auditFile, ct);
                Assert.DoesNotContain(rtPassword, auditText, StringComparison.Ordinal);
                Assert.DoesNotContain(saPassword, auditText, StringComparison.Ordinal);
                Assert.DoesNotContain(ddlPassword, auditText, StringComparison.Ordinal);
                if (!OperatingSystem.IsWindows())
                {
                    Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(auditFile));
                }
            }

            // Extended least-privilege policy proof (review_0 arch 6): InspectAsync on real SQL login.
            await using (var rtProbeConn = new SqlConnection(SqlLoginConnection(ConnectionFor(baseConnection, dbName), rtLogin, rtPassword)))
            {
                await rtProbeConn.OpenAsync(ct);
                var probe = await RecoveryRuntimePrivilegePolicy.InspectAsync(rtProbeConn, ct);
                Assert.True(probe.IsDbDataReader);
                Assert.True(probe.IsDbDataWriter);
                Assert.True(RecoveryRuntimePrivilegePolicy.Evaluate(probe).Allowed);
            }

            // Beyond three-role check: db_datareader + db_datawriter PLUS a direct GRANT CREATE TABLE must be refused (HTTP 400).
            await CreateLoginAsync(baseConnection, extraLogin, extraPassword, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, dbName), extraLogin, ["db_datareader", "db_datawriter"], ct);
            extraHost = CreateHttpHost(extraRootDir, ConnectionFor(baseConnection, dbName));
            using (var extraClient = extraHost.Factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false
            }))
            {
                var (xToken, xCookies) = await GetTokensAsync(extraClient);
                // First verify clean reader+writer extraLogin IS accepted by HTTP save (mutate 1).
                var cleanExtraSave = await PostJsonAsync(extraClient, DatabaseRecoveryEndpoints.SaveConnectionPath,
                    new SaveRuntimeConnectionRequest(server, dbName, "sql", extraLogin, extraPassword, true), xToken, xCookies);
                Assert.Equal(200, (int)cleanExtraSave.Status);

                // Now grant direct DDL (CREATE TABLE) via DBA -> must be refused even though db_datareader/db_datawriter are present (mutate 2).
                var quotedUser = extraLogin.Replace("]", "]]", StringComparison.Ordinal);
                await using (var grantConn = new SqlConnection(ConnectionFor(baseConnection, dbName)))
                {
                    await grantConn.OpenAsync(ct);
                    await using var grantCmd = grantConn.CreateCommand();
                    grantCmd.CommandText = $"GRANT CREATE TABLE TO [{quotedUser}];";
                    await grantCmd.ExecuteNonQueryAsync(ct);
                }

                var directDdlSave = await PostJsonAsync(extraClient, DatabaseRecoveryEndpoints.SaveConnectionPath,
                    new SaveRuntimeConnectionRequest(server, dbName, "sql", extraLogin, extraPassword, true), xToken, xCookies);
                Assert.Equal(400, (int)directDdlSave.Status);
                Assert.Contains("CONTROL/ALTER/CREATE", directDdlSave.Raw, StringComparison.Ordinal);
                Assert.DoesNotContain(extraPassword, directDdlSave.Raw, StringComparison.Ordinal);
            }

            // Explicit unreadable-store replacement flow over HTTP (thread [5]) on a dedicated host with fresh rate budget.
            try
            {
                var replStoreDir = Path.Combine(replHostRoot, "store");
                Directory.CreateDirectory(replStoreDir);
                var replDataFile = Path.Combine(replStoreDir, DatabaseRecoveryStore.ProtectedFileName);
                var badBytes = Encoding.UTF8.GetBytes("not-decryptable-old-dp-payload-1026");
                await File.WriteAllBytesAsync(replDataFile, badBytes);

                replaceHost = CreateHttpHost(replHostRoot, ConnectionFor(baseConnection, dbName));
                using var replClient = replaceHost.Factory.CreateClient(new WebApplicationFactoryClientOptions
                {
                    BaseAddress = new Uri("https://localhost"),
                    AllowAutoRedirect = false
                });
                var (rToken, rCookies) = await GetTokensAsync(replClient);

                using (var st = await replClient.GetAsync(DatabaseRecoveryEndpoints.StatusPath))
                {
                    Assert.Equal(HttpStatusCode.OK, st.StatusCode);
                    using var sd = JsonDocument.Parse(await st.Content.ReadAsStringAsync(ct));
                    Assert.False(sd.RootElement.GetProperty("readable").GetBoolean());
                    Assert.True(sd.RootElement.GetProperty("storeUnreadable").GetBoolean());
                    Assert.False(sd.RootElement.GetProperty("hasSavedConnection").GetBoolean());
                }

                // Without explicit replace flag: 409 Conflict (store_unreadable) and original unreadable file preserved.
                var noReplace = await PostJsonAsync(replClient, DatabaseRecoveryEndpoints.SaveConnectionPath,
                    new SaveRuntimeConnectionRequest(server, dbName, "sql", rtLogin, rtPassword, true), rToken, rCookies);
                Assert.Equal(HttpStatusCode.Conflict, noReplace.Status);
                Assert.Equal(badBytes, await File.ReadAllBytesAsync(replDataFile, ct));

                // With explicit ReplaceUnreadableStore=true: 200 OK, unreadable bytes quarantined to .dat copy (0600).
                var withReplace = await PostJsonAsync(replClient, DatabaseRecoveryEndpoints.SaveConnectionPath,
                    new SaveRuntimeConnectionRequest(server, dbName, "sql", rtLogin, rtPassword, true, ReplaceUnreadableStore: true),
                    rToken, rCookies);
                Assert.True((int)withReplace.Status == 200, $"Replace save failed {(int)withReplace.Status}: {withReplace.Raw}");
                Assert.Single(Directory.GetFiles(replStoreDir, "connection-settings.unreadable-*.dat"));
                Assert.DoesNotContain(rtPassword, withReplace.Raw, StringComparison.Ordinal);
                AssertBytesAbsent(await File.ReadAllBytesAsync(replDataFile, ct), Encoding.UTF8.GetBytes(rtPassword));
            }
            finally
            {
                // Disposed in outer finally via replaceHost; directory cleaned after dispose too.
            }

            var decrypted = await host.Factory.Services.GetRequiredService<IDatabaseRecoveryStore>().LoadAsync(ct);
            Assert.NotNull(decrypted?.RuntimeConnection);
            var savedBuilder = new SqlConnectionStringBuilder(decrypted!.RuntimeConnection);
            Assert.Equal(dbName, savedBuilder.InitialCatalog);
            Assert.Equal(rtLogin, savedBuilder.UserID);
            Assert.False(string.IsNullOrEmpty(savedBuilder.Password));
            AssertBytesAbsent(await File.ReadAllBytesAsync(dataFile, ct), Encoding.UTF8.GetBytes(rtPassword));

            Assert.Equal(0, await RoleMemberCountAsync(ConnectionFor(baseConnection, dbName), rtLogin, "db_ddladmin", ct));
            Assert.Equal(1, await RoleMemberCountAsync(ConnectionFor(baseConnection, dbName), rtLogin, "db_datareader", ct));

            savedBuilder.Pooling = false;
            await using var reopened = new SqlConnection(savedBuilder.ConnectionString);
            await reopened.OpenAsync(ct);
            Assert.Equal(System.Data.ConnectionState.Open, reopened.State);
        }
        finally
        {
            if (host is not null)
            {
                await host.DisposeAsync();
            }

            if (extraHost is not null)
            {
                await extraHost.DisposeAsync();
            }

            if (replaceHost is not null)
            {
                await replaceHost.DisposeAsync();
            }

            TryDeleteDir(hostRoot);
            TryDeleteDir(extraRootDir);
            TryDeleteDir(replHostRoot);
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, dbName);
            await DropLoginSafeAsync(baseConnection, rtLogin);
            await DropLoginSafeAsync(baseConnection, ddlLogin);
            await DropLoginSafeAsync(baseConnection, extraLogin);
        }
    }

    [Fact]
    public async Task PrepareMigration_AndApplySafeSteps_DenyViewAnyDatabase_RefuseUnsafeEmptyDatabase()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var saBuilder = new SqlConnectionStringBuilder(baseConnection);
        var server = saBuilder.DataSource;
        var saUser = saBuilder.UserID;
        var saPassword = saBuilder.Password;

        var dbName = "FaranouMigDb" + Guid.NewGuid().ToString("N")[..20];
        var emptyDbName = "FaranouEmptyDb" + Guid.NewGuid().ToString("N")[..20];
        var rtLogin = "FaranouRtB" + Guid.NewGuid().ToString("N")[..15];
        var rtPassword = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var migLogin = "FaranouMigUser" + Guid.NewGuid().ToString("N")[..14];
        var hostRoot = NewTempDir("sql-http-b");
        SqlHttpHost? host = null;

        try
        {
            await CreateDatabaseAsync(baseConnection, dbName, ct);
            await MigrateToBaselineAsync(ConnectionFor(baseConnection, dbName), ct);

            await CreateDatabaseAsync(baseConnection, emptyDbName, ct); // Intentionally NO migrations: Unsafe.

            await CreateLoginAsync(baseConnection, rtLogin, rtPassword, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, dbName), rtLogin, ["db_datareader", "db_datawriter"], ct);

            // Host's own DI VendorDbContext points to emptyDbName (a DIFFERENT database with zero tables!),
            // while saved recovery Runtime/Migration pair targets dbName (review_1 arch 3 proof).
            host = CreateHttpHost(hostRoot, ConnectionFor(baseConnection, emptyDbName), VendorSchemaUpdateMode.Confirm.ToString());
            using var client = host.Factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false
            });
            var (token, cookies) = await GetTokensAsync(client);

            // 1) Save least-privilege Runtime first (mutate 1 of 3).
            var rtSave = await PostJsonAsync(client, DatabaseRecoveryEndpoints.SaveConnectionPath,
                new SaveRuntimeConnectionRequest(server, dbName, "sql", rtLogin, rtPassword, true), token, cookies);
            Assert.Equal(200, (int)rtSave.Status);

            var rtSaveDto = JsonSerializer.Deserialize<SaveRuntimeConnectionResponse>(rtSave.Raw, JsonOptions)!;
            Assert.True(rtSaveDto.Revision.HasValue && rtSaveDto.Revision.Value > 0);
            var revAfterRtSave = rtSaveDto.Revision.Value;
            var store = host.Factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            var envelopeAfterRtSave = await store.LoadAsync(ct);
            Assert.NotNull(envelopeAfterRtSave);
            // C (GvF83): /connection/save response revision equals the exact envelope revision committed by that save.
            Assert.Equal(revAfterRtSave, DatabaseRecoveryStore.GetRevision(envelopeAfterRtSave!));

            // 2) Prepare separate Migration identity on the SAME target DB via temp master/DBA connection (mutate 2 of 3).
            // migrationPassword left null -> product generates a random VendorRuntimePassword for the fresh login.
            // B (GvF9E): Prepare is bound to expectedRevision + target reviewed by the operator.
            var prepare = await PostJsonAsync(client, DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, dbName, saUser, saPassword, false, migLogin, null, true, ExpectedRevision: revAfterRtSave), token, cookies);
            Assert.True((int)prepare.Status == 200, $"Prepare failed with {(int)prepare.Status}: {prepare.Raw}");
            var prepareDto = JsonSerializer.Deserialize<PrepareMigrationIdentityResponse>(prepare.Raw, JsonOptions)!;
            Assert.True(prepareDto.Success);
            Assert.DoesNotContain(saPassword, prepare.Raw, StringComparison.Ordinal);

            var envelope = await store.LoadAsync(ct);
            Assert.NotNull(envelope);
            Assert.True(prepareDto.Revision.HasValue);
            Assert.Equal(DatabaseRecoveryStore.GetRevision(envelope!), prepareDto.Revision.Value);
            Assert.Equal(rtLogin, new SqlConnectionStringBuilder(envelope!.RuntimeConnection!).UserID); // Runtime unchanged
            Assert.False(string.IsNullOrWhiteSpace(envelope.MigrationConnection));

            var migBuilder = new SqlConnectionStringBuilder(envelope.MigrationConnection!) { Pooling = false };
            Assert.Equal(migLogin, migBuilder.UserID);
            Assert.Equal(dbName, migBuilder.InitialCatalog);
            Assert.False(migBuilder.IntegratedSecurity);
            Assert.False(string.IsNullOrEmpty(migBuilder.Password));
            var migPassword = migBuilder.Password;

            Assert.Equal(1, await RoleMemberCountAsync(ConnectionFor(baseConnection, dbName), migLogin, "db_ddladmin", ct));
            Assert.Equal(1, await RoleMemberCountAsync(ConnectionFor(baseConnection, dbName), migLogin, "db_datareader", ct));
            Assert.Equal(1, await RoleMemberCountAsync(ConnectionFor(baseConnection, dbName), migLogin, "db_datawriter", ct));
            Assert.Equal(0, await RoleMemberCountAsync(ConnectionFor(baseConnection, dbName), migLogin, "db_owner", ct));
            Assert.Equal(0, await ServerRoleCountAsync(baseConnection, migLogin, ct));
            Assert.True(await DenyViewAnyDatabaseCountAsync(baseConnection, migLogin, ct) >= 1);

            // Prove EfVendorMigrationTarget.ReadIdentityAsync (service_broker_guid) STILL proves the target under DENY VIEW ANY DATABASE.
            var rtIdentityDbBuilder = new SqlConnectionStringBuilder(envelope.RuntimeConnection!) { Pooling = false };
            await using (var migDbContext = new VendorDbContext(RecoveryDbContextOptions.Create(migBuilder.ConnectionString, 30)))
            {
                var migIdentity = await EfVendorMigrationTarget.ReadIdentityAsync(migDbContext, ct);
                Assert.NotNull(migIdentity);
                Assert.True(migIdentity!.IsProven);
                Assert.Equal(dbName, migIdentity.DatabaseName);

                await using var rtDbContext = new VendorDbContext(RecoveryDbContextOptions.Create(rtIdentityDbBuilder.ConnectionString, 30));
                var rtIdentity = await EfVendorMigrationTarget.ReadIdentityAsync(rtDbContext, ct);
                Assert.NotNull(rtIdentity);
                Assert.Equal(rtIdentity, migIdentity);
            }

            // Empty (Unsafe) DB refusal via RecoveryVendorSchemaService — applies NOTHING and creates zero tables.
            using (var unsafeService = new RecoveryVendorSchemaService(
                host.Factory.Services.GetRequiredService<IServiceScopeFactory>(),
                ConnectionFor(baseConnection, emptyDbName),
                ConnectionFor(baseConnection, emptyDbName),
                new VendorSchemaUpdateOptions(VendorSchemaUpdateMode.Confirm),
                TimeProvider.System,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<VendorSchemaService>.Instance))
            {
                var unsafeStatus = await unsafeService.GetStatusAsync(allowCached: false, ct);
                Assert.Equal(VendorSchemaState.Unsafe, unsafeStatus.State);
                var refused = await unsafeService.ApplyAsync("test-unsafe", null, ct);
                Assert.Equal(VendorSchemaApplyOutcome.Refused, refused.Outcome);
                Assert.Equal(ErrorCatalog.DatabaseNotProvenVendor, refused.ErrorCode);
            }

            Assert.Equal(0, await UserTableCountAsync(baseConnection, emptyDbName, ct));

            long revBeforeApply;
            using (var stBefore = await client.GetAsync(DatabaseRecoveryEndpoints.StatusPath))
            {
                Assert.Equal(HttpStatusCode.OK, stBefore.StatusCode);
                using var docBefore = JsonDocument.Parse(await stBefore.Content.ReadAsStringAsync(ct));
                Assert.Equal(6, docBefore.RootElement.EnumerateObject().Count());
                Assert.True(docBefore.RootElement.GetProperty("hasSavedConnection").GetBoolean());
                Assert.True(docBefore.RootElement.GetProperty("hasSavedMigrationConnection").GetBoolean());
                Assert.False(docBefore.RootElement.GetProperty("storeUnreadable").GetBoolean());
                revBeforeApply = docBefore.RootElement.GetProperty("revision").GetInt64();
                Assert.True(revBeforeApply > 0);
                Assert.Equal(prepareDto.Revision, revBeforeApply);
            }

            var baselineMigrationsCount = await MigrationHistoryCountAsync(baseConnection, dbName, ct);
            Assert.True(baselineMigrationsCount > 0);

            // Mode=Off gate (review_0 arch 1): server refuses with 400 bad_request even with confirm & backup flags; 0 migrations run.
            var offHostRoot = NewTempDir("sql-http-b-off");
            var confirmGatesRoot = NewTempDir("sql-http-b-cg");
            SqlHttpHost? offHost = null;
            SqlHttpHost? gatesHost = null;
            try
            {
                offHost = CreateHttpHost(offHostRoot, ConnectionFor(baseConnection, emptyDbName), VendorSchemaUpdateMode.Off.ToString(), sharedStoreRoot: hostRoot);
                using var offClient = offHost.Factory.CreateClient(new WebApplicationFactoryClientOptions
                {
                    BaseAddress = new Uri("https://localhost"),
                    AllowAutoRedirect = false
                });
                var (offTok, offCk) = await GetTokensAsync(offClient);
                var offApply = await PostJsonAsync(offClient, DatabaseRecoveryEndpoints.ApplyMigrationsPath,
                    new ApplyMigrationsRequest(true, BackupAcknowledged: true, ExpectedRevision: revBeforeApply, Server: server, Database: dbName), offTok, offCk);
                Assert.Equal(HttpStatusCode.BadRequest, offApply.Status);
                Assert.Contains("Mode=Off", offApply.Raw, StringComparison.Ordinal);
                Assert.Equal(baselineMigrationsCount, await MigrationHistoryCountAsync(baseConnection, dbName, ct));

                // Mode=Confirm backup-ack gate + ExpectedRevision binding (review_0 arch 1 & 2), fresh budget on gatesHost.
                gatesHost = CreateHttpHost(confirmGatesRoot, ConnectionFor(baseConnection, emptyDbName), VendorSchemaUpdateMode.Confirm.ToString(), sharedStoreRoot: hostRoot);
                using var gatesClient = gatesHost.Factory.CreateClient(new WebApplicationFactoryClientOptions
                {
                    BaseAddress = new Uri("https://localhost"),
                    AllowAutoRedirect = false
                });
                var (gTok, gCk) = await GetTokensAsync(gatesClient);
                var noBackup = await PostJsonAsync(gatesClient, DatabaseRecoveryEndpoints.ApplyMigrationsPath,
                    new ApplyMigrationsRequest(true, BackupAcknowledged: false, ExpectedRevision: revBeforeApply, Server: server, Database: dbName), gTok, gCk);
                Assert.Equal(HttpStatusCode.BadRequest, noBackup.Status);
                Assert.Contains("پشتیبان‌گیری", noBackup.Raw, StringComparison.Ordinal);

                var staleRevision = await PostJsonAsync(gatesClient, DatabaseRecoveryEndpoints.ApplyMigrationsPath,
                    new ApplyMigrationsRequest(true, BackupAcknowledged: true, ExpectedRevision: revBeforeApply + 99999, Server: server, Database: dbName), gTok, gCk);
                Assert.Equal(HttpStatusCode.Conflict, staleRevision.Status);

                // Stale Prepare expectedRevision is refused with 409 BEFORE any SQL runs (thread [6] / review_0 arch 5).
                var stalePrepare = await PostJsonAsync(gatesClient, DatabaseRecoveryEndpoints.PrepareMigrationPath,
                    new PrepareMigrationIdentityRequest(server, dbName, null, null, true, null, null, true, ExpectedRevision: revBeforeApply + 88888),
                    gTok, gCk);
                Assert.Equal(HttpStatusCode.Conflict, stalePrepare.Status);
                Assert.Equal(baselineMigrationsCount, await MigrationHistoryCountAsync(baseConnection, dbName, ct));
            }
            finally
            {
                if (offHost is not null) await offHost.DisposeAsync();
                if (gatesHost is not null) await gatesHost.DisposeAsync();
                TryDeleteDir(offHostRoot);
                TryDeleteDir(confirmGatesRoot);
            }

            // B (GvF9E): Server independently checks target and snapshot revision — target change between Prepare and
            // Apply or missing ExpectedRevision refuses with zero DDL and zero created logins, leaving store untouched.
            var targetGateRoot = NewTempDir("sql-http-b-target-gates");
            SqlHttpHost? targetGateHost = null;
            try
            {
                targetGateHost = CreateHttpHost(targetGateRoot, ConnectionFor(baseConnection, emptyDbName), VendorSchemaUpdateMode.Confirm.ToString(), sharedStoreRoot: hostRoot);
                using var tgClient = targetGateHost.Factory.CreateClient(new WebApplicationFactoryClientOptions
                {
                    BaseAddress = new Uri("https://localhost"),
                    AllowAutoRedirect = false
                });
                var (tgTok, tgCk) = await GetTokensAsync(tgClient);

                // 1 of 3 mutate budget: target changed between Prepare and Apply (different database on same server).
                var wrongTargetApply = await PostJsonAsync(tgClient, DatabaseRecoveryEndpoints.ApplyMigrationsPath,
                    new ApplyMigrationsRequest(true, BackupAcknowledged: true, ExpectedRevision: revBeforeApply, Server: server, Database: emptyDbName), tgTok, tgCk);
                Assert.Equal(HttpStatusCode.BadRequest, wrongTargetApply.Status);
                Assert.Contains("هیچ DDL اجرا نشد", wrongTargetApply.Raw, StringComparison.Ordinal);

                // 2 of 3: Prepare target differs from saved Runtime DB.
                var wrongTargetPrepare = await PostJsonAsync(tgClient, DatabaseRecoveryEndpoints.PrepareMigrationPath,
                    new PrepareMigrationIdentityRequest(server, emptyDbName, saUser, saPassword, false, "MustNeverLoginTgt", null, true, ExpectedRevision: revBeforeApply), tgTok, tgCk);
                Assert.Equal(HttpStatusCode.BadRequest, wrongTargetPrepare.Status);

                // 3 of 3: Prepare without snapshot ExpectedRevision on the real matching target -> 409 BEFORE SQL DDL.
                var noRevisionPrepareLogin = "FaranouNoSnap" + Guid.NewGuid().ToString("N")[..14];
                var missingRevPrepare = await PostJsonAsync(tgClient, DatabaseRecoveryEndpoints.PrepareMigrationPath,
                    new PrepareMigrationIdentityRequest(server, dbName, saUser, saPassword, false, noRevisionPrepareLogin, null, true, ExpectedRevision: null), tgTok, tgCk);
                Assert.Equal(HttpStatusCode.Conflict, missingRevPrepare.Status);

                // Real SQL Server proof: zero user tables on the other DB, history unchanged on dbName, zero new SQL logins!
                Assert.Equal(0, await UserTableCountAsync(baseConnection, emptyDbName, ct));
                Assert.Equal(baselineMigrationsCount, await MigrationHistoryCountAsync(baseConnection, dbName, ct));
                Assert.Equal(0, await ServerPrincipalCountAsync(baseConnection, noRevisionPrepareLogin, ct));
                Assert.Equal(0, await ServerPrincipalCountAsync(baseConnection, "MustNeverLoginTgt", ct));

                var storeAfterRefusals = await host.Factory.Services.GetRequiredService<IDatabaseRecoveryStore>().LoadAsync(ct);
                Assert.NotNull(storeAfterRefusals);
                Assert.Equal(revBeforeApply, DatabaseRecoveryStore.GetRevision(storeAfterRefusals!));
            }
            finally
            {
                if (targetGateHost is not null) await targetGateHost.DisposeAsync();
                TryDeleteDir(targetGateRoot);
            }

            // 3) Apply pending SAFE migrations via VendorSchemaService.ApplyAsync with saved separate Migration CS (mutate 3 of 3).
            var apply = await PostJsonAsync(client, DatabaseRecoveryEndpoints.ApplyMigrationsPath,
                new ApplyMigrationsRequest(true, BackupAcknowledged: true, ExpectedRevision: revBeforeApply, Server: server, Database: dbName), token, cookies);
            Assert.True((int)apply.Status == 200, $"Apply failed with {(int)apply.Status}: {apply.Raw}");
            var applyDto = JsonSerializer.Deserialize<ApplyMigrationsResponse>(apply.Raw, JsonOptions)!;
            Assert.Equal(VendorSchemaApplyOutcome.Applied.ToString(), applyDto.Outcome);
            Assert.Contains(SafeAfterBaseline1, applyDto.Migrations);
            Assert.Contains(SafeAfterBaseline2, applyDto.Migrations);
            Assert.Null(applyDto.ErrorCode);
            Assert.False(string.IsNullOrWhiteSpace(applyDto.Message));

            // Item 10 proof: audit for migrations applied on dbName IS recorded in dbName (via migration connection on target DB),
            // while host DI VendorDbContext points to emptyDbName (no tables at all -> still zero tables afterwards!).
            Assert.True(applyDto.AuditRecorded);
            Assert.True(await AuditActionCountAsync(ConnectionFor(baseConnection, dbName), "vendor.schema.migrated", ct) >= 1);
            Assert.Equal(0, await UserTableCountAsync(baseConnection, emptyDbName, ct));

            // After step 4: Runtime is still NOT db_ddladmin, migration login still NOT db_owner and still DENY VIEW ANY DATABASE.
            Assert.Equal(0, await RoleMemberCountAsync(ConnectionFor(baseConnection, dbName), rtLogin, "db_ddladmin", ct));
            Assert.Equal(0, await RoleMemberCountAsync(ConnectionFor(baseConnection, dbName), migLogin, "db_owner", ct));
            Assert.True(await DenyViewAnyDatabaseCountAsync(baseConnection, migLogin, ct) >= 1);

            // Raw secrets never present in encrypted .dat or local .audit file.
            var storeDir = Path.Combine(hostRoot, "store");
            var dataBytes = await File.ReadAllBytesAsync(Path.Combine(storeDir, DatabaseRecoveryStore.ProtectedFileName), ct);
            AssertBytesAbsent(dataBytes, Encoding.UTF8.GetBytes(saPassword));
            AssertBytesAbsent(dataBytes, Encoding.UTF8.GetBytes(migPassword));
            AssertBytesAbsent(dataBytes, Encoding.UTF8.GetBytes(rtPassword));
            var auditPath = Path.Combine(storeDir, DatabaseRecoveryStore.LocalAuditFileName);
            if (File.Exists(auditPath))
            {
                var auditBytes = await File.ReadAllBytesAsync(auditPath, ct);
                AssertBytesAbsent(auditBytes, Encoding.UTF8.GetBytes(saPassword));
                AssertBytesAbsent(auditBytes, Encoding.UTF8.GetBytes(migPassword));
            }
        }
        finally
        {
            if (host is not null)
            {
                await host.DisposeAsync();
            }

            TryDeleteDir(hostRoot);
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, dbName);
            await DropDatabaseSafeAsync(baseConnection, emptyDbName);
            await DropLoginSafeAsync(baseConnection, rtLogin);
            await DropLoginSafeAsync(baseConnection, migLogin);
        }
    }

    private static bool TryGetBaseConnection(out string baseConnection)
    {
        baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER") ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(baseConnection)) return true;
        if (string.Equals(Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER"), "1", StringComparison.Ordinal))
        {
            Assert.Fail("FARANO_REQUIRE_VENDOR_SQLSERVER=1 requires FARANO_VENDOR_TEST_SQLSERVER for Issue #1026 recovery SQL tests.");
        }

        Assert.Skip("FARANO_VENDOR_TEST_SQLSERVER is required for database recovery SQL Server integration tests.");
        return false;
    }

    private static string ConnectionFor(string baseConnection, string database)
    {
        var builder = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = database, Pooling = false };
        return builder.ConnectionString;
    }

    private static string MasterConnection(string baseConnection) => ConnectionFor(baseConnection, "master");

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
        command.CommandText = "DECLARE @sql nvarchar(max) = N'CREATE DATABASE ' + QUOTENAME(@db); EXEC sys.sp_executesql @sql;";
        command.Parameters.Add("@db", System.Data.SqlDbType.NVarChar, 128).Value = name;
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task CreateLoginAsync(string baseConnection, string login, string password, CancellationToken ct)
    {
        await using var connection = new SqlConnection(MasterConnection(baseConnection));
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "DECLARE @sql nvarchar(max) = N'CREATE LOGIN ' + QUOTENAME(@login) + N' WITH PASS' + N'WORD = N' + QUOTENAME(@pw, ''''); EXEC sys.sp_executesql @sql;";
        command.Parameters.Add("@login", System.Data.SqlDbType.NVarChar, 128).Value = login;
        command.Parameters.Add("@pw", System.Data.SqlDbType.NVarChar, 256).Value = password;
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task AddDbUserWithRolesAsync(string dbConnection, string login, string[] roles, CancellationToken ct)
    {
        await using var connection = new SqlConnection(dbConnection);
        await connection.OpenAsync(ct);
        await using (var createUser = connection.CreateCommand())
        {
            createUser.CommandText = "DECLARE @sql nvarchar(max) = N'CREATE USER ' + QUOTENAME(@login) + N' FOR LOGIN ' + QUOTENAME(@login); EXEC sys.sp_executesql @sql;";
            createUser.Parameters.Add("@login", System.Data.SqlDbType.NVarChar, 128).Value = login;
            await createUser.ExecuteNonQueryAsync(ct);
        }

        foreach (var role in roles)
        {
            await using var addRole = connection.CreateCommand();
            addRole.CommandText = "EXEC sys.sp_addrolemember @rolename = @role, @membername = @login;";
            addRole.Parameters.Add("@role", System.Data.SqlDbType.NVarChar, 128).Value = role;
            addRole.Parameters.Add("@login", System.Data.SqlDbType.NVarChar, 128).Value = login;
            await addRole.ExecuteNonQueryAsync(ct);
        }
    }

    private static string SqlLoginConnection(string dbConnection, string userId, string pw)
    {
        var b = new SqlConnectionStringBuilder(dbConnection)
        {
            IntegratedSecurity = false,
            UserID = userId,
            Password = pw,
            Pooling = false
        };
        return b.ConnectionString;
    }

    private static async Task<long> AuditActionCountAsync(string dbConnection, string actionCode, CancellationToken ct)
    {
        await using var connection = new SqlConnection(dbConnection);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT_BIG(*) FROM [dbo].[VendorAuditEvents] WHERE [ActionCode] = @action";
        command.Parameters.Add("@action", System.Data.SqlDbType.NVarChar, 100).Value = actionCode;
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<int> MigrationHistoryCountAsync(string baseConnection, string databaseName, CancellationToken ct)
    {
        await using var connection = new SqlConnection(ConnectionFor(baseConnection, databaseName));
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM [dbo].[__EFMigrationsHistory]";
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<int> RoleMemberCountAsync(string dbConnection, string userName, string roleName, CancellationToken ct)
    {
        await using var connection = new SqlConnection(dbConnection);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sys.database_role_members rm " +
            "INNER JOIN sys.database_principals r ON rm.role_principal_id = r.principal_id " +
            "INNER JOIN sys.database_principals m ON rm.member_principal_id = m.principal_id " +
            "WHERE m.name = @user AND r.name = @role";
        command.Parameters.Add("@user", System.Data.SqlDbType.NVarChar, 128).Value = userName;
        command.Parameters.Add("@role", System.Data.SqlDbType.NVarChar, 128).Value = roleName;
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<int> ServerRoleCountAsync(string baseConnection, string loginName, CancellationToken ct)
    {
        await using var connection = new SqlConnection(MasterConnection(baseConnection));
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sys.server_role_members srm " +
            "INNER JOIN sys.server_principals p ON srm.member_principal_id = p.principal_id " +
            "WHERE p.name = @login";
        command.Parameters.Add("@login", System.Data.SqlDbType.NVarChar, 128).Value = loginName;
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<int> ServerPrincipalCountAsync(string baseConnection, string loginName, CancellationToken ct)
    {
        await using var connection = new SqlConnection(MasterConnection(baseConnection));
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sys.server_principals WHERE name = @login";
        command.Parameters.Add("@login", System.Data.SqlDbType.NVarChar, 128).Value = loginName;
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<int> DenyViewAnyDatabaseCountAsync(string baseConnection, string loginName, CancellationToken ct)
    {
        await using var connection = new SqlConnection(MasterConnection(baseConnection));
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sys.server_permissions sp " +
            "INNER JOIN sys.server_principals p ON sp.grantee_principal_id = p.principal_id " +
            "WHERE p.name = @login AND sp.permission_name = N'VIEW ANY DATABASE' AND sp.state = N'D'";
        command.Parameters.Add("@login", System.Data.SqlDbType.NVarChar, 128).Value = loginName;
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<int> UserTableCountAsync(string baseConnection, string databaseName, CancellationToken ct)
    {
        await using var connection = new SqlConnection(ConnectionFor(baseConnection, databaseName));
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped = 0";
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task DropDatabaseSafeAsync(string baseConnection, string name)
    {
        try
        {
            await using var connection = new SqlConnection(MasterConnection(baseConnection));
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 60;
            var quoted = name.Replace("]", "]]", StringComparison.Ordinal);
            command.CommandText = $"ALTER DATABASE [{quoted}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{quoted}]";
            await command.ExecuteNonQueryAsync();
        }
        catch (SqlException)
        {
            // Best-effort cleanup only.
        }
    }

    private static async Task DropLoginSafeAsync(string baseConnection, string login)
    {
        try
        {
            await using var connection = new SqlConnection(MasterConnection(baseConnection));
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "DECLARE @sql nvarchar(max) = N'DROP LOGIN ' + QUOTENAME(@login); EXEC sys.sp_executesql @sql;";
            command.Parameters.Add("@login", System.Data.SqlDbType.NVarChar, 128).Value = login;
            await command.ExecuteNonQueryAsync();
        }
        catch (SqlException)
        {
            // Best-effort cleanup only.
        }
    }

    private static SqlHttpHost CreateHttpHost(
        string storeRoot,
        string hostDbConnection,
        string schemaMode = "Confirm",
        string? sharedStoreRoot = null)
    {
        var effectiveStoreRoot = sharedStoreRoot ?? storeRoot;
        var storeDir = Path.Combine(effectiveStoreRoot, "store");
        var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(webHost =>
            {
                webHost.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:VendorDb"] = hostDbConnection,
                        ["SchemaUpdate:Mode"] = schemaMode,
                        [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir,
                        ["DataProtection:KeysDirectory"] = Path.Combine(effectiveStoreRoot, "dp-keys")
                    }));
                webHost.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IHostedService>();
                    services.RemoveAll<IVendorAuditWriter>();
                    services.AddScoped<IVendorAuditWriter, UnavailableAuditWriter>();
                    services.RemoveAll<VendorDatabaseRecoveryChallenge>();
                    services.AddSingleton(new VendorDatabaseRecoveryChallenge(Challenge));
                    services.AddSingleton<IStartupFilter, LoopbackStartupFilter>();
                });
            });
        return new SqlHttpHost(factory);
    }

    private static async Task<(string Token, List<string> Cookies)> GetTokensAsync(HttpClient client)
    {
        using var response = await client.GetAsync(DatabaseRecoveryEndpoints.AntiforgeryPath);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var token = doc.RootElement.GetProperty("requestToken").GetString()!;
        var cookies = new List<string>();
        foreach (var header in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
        {
            cookies.Add(header.Split(';')[0].Trim());
        }

        return (token, cookies);
    }

    private static async Task<(System.Net.HttpStatusCode Status, string Raw)> PostJsonAsync<T>(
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
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static void AssertBytesAbsent(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0) return;
        for (var i = 0; i <= haystack.Length - needle.Length; i++)
        {
            var found = true;
            for (var j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j])
                {
                    found = false;
                    break;
                }
            }

            Assert.False(found, "Protected recovery store leaked a plaintext secret byte sequence.");
        }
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

    private sealed class UnavailableAuditWriter : IVendorAuditWriter
    {
        public Task<VendorAuditWriteResult> AppendAsync(VendorAuditWriteRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Simulated unreachable Vendor audit store during recovery.");
    }

    private sealed class SqlHttpHost(WebApplicationFactory<Program> factory) : IAsyncDisposable
    {
        public WebApplicationFactory<Program> Factory { get; } = factory;

        public async ValueTask DisposeAsync()
        {
            await Factory.DisposeAsync();
        }
    }

    private sealed class LoopbackStartupFilter : IStartupFilter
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
}
