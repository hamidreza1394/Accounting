using System.Data;
using System.Net;
using System.Text;
using System.Text.Json;
using Faranou.Vendor.Host.DatabaseRecovery;
using Faranou.Vendor.Host.Errors;
using Faranou.Vendor.Host.Schema;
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
/// SQL Server integration tests for the review round 1028 follow-up items (plus 1 non-SQL helper-policy unit test
/// SqlAvailabilityHelper_... that never skips). Ten SQL integration tests (the 7 RecoverySql_* methods above plus
/// RecoverySql_PrepareProvesSavedRuntimeIdentity..., RecoverySql_ApplyPostReloadFailure... and
/// RecoverySql_ExclusivityRequiresPrincipalVisibility...) run on real SQL Server whenever FARANO_VENDOR_TEST_SQLSERVER
/// is set (Vendor CI exports both variables). If FARANO_VENDOR_TEST_SQLSERVER is empty and SQL is required
/// (VendorSqlServerRequirement.IsRequired, set by Vendor CI), TryGetBaseConnection fails with Assert.Fail; if it is
/// empty and SQL is NOT required, TryGetBaseConnection throws an explicit dynamic-skip outcome so tests never report a fake Passed.
/// SQL tests are method-named RecoverySql_* and the unit test explicitly tests helper branches without SQL via
/// the pure overload TryGetBaseConnection(string?, bool, out string) and catches SkipException itself.
/// Hook tests run in VendorDevelopmentDatabaseSequential (DisableParallelization=true) and reset hooks in finally.
/// </summary>
[Collection("VendorDevelopmentDatabaseSequential")]
public sealed class DatabaseRecoveryReviewSqlServerTests
{
    private const string BaselineMigration = "20261206000000_VendorLicenseConfiguration";
    private const string SafeAfterBaseline1 = "20261208000000_VendorV3SubjectEntitlements";
    private const string Challenge = "sql-review-round-challenge-1028";
    private const string AntiforgeryHeader = "X-CSRF-TOKEN";
    private const string ChallengeHeader = "X-Faranou-Setup-Challenge";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task RecoverySql_PerDatabaseDefaultPrepareLogin_IsUniquePerDatabase_AndDoesNotRotateOtherDbLogin()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var saBuilder = new SqlConnectionStringBuilder(baseConnection);
        var server = saBuilder.DataSource;
        var saUser = saBuilder.UserID;
        var saPassword = saBuilder.Password;

        var dbA = "FaranouDbOne" + Guid.NewGuid().ToString("N")[..20];
        var dbB = "FaranouDbTwo" + Guid.NewGuid().ToString("N")[..20];
        var rtA = "FaranouRtA" + Guid.NewGuid().ToString("N")[..12];
        var rtB = "FaranouRtB" + Guid.NewGuid().ToString("N")[..12];
        var rtPwA = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var rtPwB = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var hostRoot = NewTempDir("sql-review-perdb");
        SqlHttpHost? host = null;
        string? loginA = null;
        string? loginB = null;
        try
        {
            await CreateDatabaseAsync(baseConnection, dbA, ct);
            await CreateDatabaseAsync(baseConnection, dbB, ct);
            await CreateLoginAsync(baseConnection, rtA, rtPwA, ct);
            await CreateLoginAsync(baseConnection, rtB, rtPwB, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, dbA), rtA, ["db_datareader", "db_datawriter"], ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, dbB), rtB, ["db_datareader", "db_datawriter"], ct);

            host = CreateHttpHost(hostRoot, ConnectionFor(baseConnection, dbA));
            var store = host.Factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            using var client = host.Factory.CreateClient(ClientOptions());
            var (token, cookies) = await GetTokensAsync(client);

            loginA = VendorDevelopmentMigrationIdentity.DeriveDatabaseScopedLoginName(dbA);
            loginB = VendorDevelopmentMigrationIdentity.DeriveDatabaseScopedLoginName(dbB);
            Assert.StartsWith("FaranouVendorMigrator_", loginA);
            Assert.NotEqual(VendorDevelopmentMigrationIdentity.DefaultLoginName, loginA);
            Assert.NotEqual(loginA, loginB);

            // Seed Runtime on dbA directly through the store (keeps MutateRatePolicy budget for the Prepare calls).
            var rtCsA = BuildRuntimeCs(server, dbA, rtA, rtPwA);
            var revA = await store.SaveRuntimeConnectionAsync(rtCsA, null, ct);

            var pA = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, dbA, saUser, saPassword, false, null, null, true, ExpectedRevision: revA),
                token,
                cookies);
            Assert.True(pA.Status == HttpStatusCode.OK, $"Prepare on dbA failed: {(int)pA.Status} {pA.Raw}");

            Assert.Equal(1, await ServerPrincipalCountAsync(baseConnection, loginA, ct));
            Assert.True(await DenyViewAnyDatabaseCountAsync(baseConnection, loginA, ct) >= 1);
            var envA = await store.LoadAsync(ct);
            Assert.NotNull(envA?.MigrationConnection);
            var migBuilderA = new SqlConnectionStringBuilder(envA!.MigrationConnection!);
            Assert.True(string.Equals(loginA, migBuilderA.UserID, StringComparison.OrdinalIgnoreCase));
            Assert.True(string.Equals(dbA, migBuilderA.InitialCatalog, StringComparison.OrdinalIgnoreCase));
            Assert.False(string.IsNullOrEmpty(migBuilderA.Password));
            var migPwA = migBuilderA.Password;
            var savedMigCsA = envA.MigrationConnection!;

            // Now switch saved Runtime to dbB (still via store directly) and run Prepare with omitted login again.
            var rtCsB = BuildRuntimeCs(server, dbB, rtB, rtPwB);
            var revB = await store.SaveRuntimeConnectionAsync(rtCsB, null, ct);
            Assert.NotEqual(revA, revB);

            var pB = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, dbB, saUser, saPassword, false, null, null, true, ExpectedRevision: revB),
                token,
                cookies);
            Assert.True(pB.Status == HttpStatusCode.OK, $"Prepare on dbB failed: {(int)pB.Status} {pB.Raw}");

            Assert.Equal(1, await ServerPrincipalCountAsync(baseConnection, loginB, ct));
            var envB = await store.LoadAsync(ct);
            Assert.NotNull(envB?.MigrationConnection);
            var migBuilderB = new SqlConnectionStringBuilder(envB!.MigrationConnection!);
            Assert.True(string.Equals(loginB, migBuilderB.UserID, StringComparison.OrdinalIgnoreCase));
            Assert.True(string.Equals(dbB, migBuilderB.InitialCatalog, StringComparison.OrdinalIgnoreCase));

            // Isolation proof: dbB's Prepare did not touch dbA's Migration login credential and users are per database.
            Assert.Equal(0, await DbUserCountAsync(baseConnection, dbB, loginA, ct));
            Assert.Equal(0, await DbUserCountAsync(baseConnection, dbA, loginB, ct));
            using (var dbAConn = new SqlConnection(savedMigCsA))
            {
                await dbAConn.OpenAsync(ct);
            }
            Assert.True(migPwA.Length >= 8);
        }
        finally
        {
            if (host is not null) await host.DisposeAsync();
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, dbA);
            await DropDatabaseSafeAsync(baseConnection, dbB);
            await DropLoginSafeAsync(baseConnection, rtA);
            await DropLoginSafeAsync(baseConnection, rtB);
            if (loginA is not null) await DropLoginSafeAsync(baseConnection, loginA);
            if (loginB is not null) await DropLoginSafeAsync(baseConnection, loginB);
            TryDeleteDir(hostRoot);
        }
    }

    [Fact]
    public async Task RecoverySql_SharedMarkerLogin_WithoutPasswordProofRefused_EvenWhenExclusive_AndProvenPasswordReused()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var saBuilder = new SqlConnectionStringBuilder(baseConnection);
        var server = saBuilder.DataSource;
        var saUser = saBuilder.UserID;
        var saPassword = saBuilder.Password;

        var dbA = "FaranouDbOne" + Guid.NewGuid().ToString("N")[..20];
        var dbB = "FaranouDbTwo" + Guid.NewGuid().ToString("N")[..20];
        var rtA = "FaranouRtA" + Guid.NewGuid().ToString("N")[..12];
        var rtPwA = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var sharedLogin = "SharedProdMig" + Guid.NewGuid().ToString("N")[..12];
        var originalSharedPassword = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var hostRoot = NewTempDir("sql-review-shared-mig");
        SqlHttpHost? host = null;
        try
        {
            await CreateDatabaseAsync(baseConnection, dbA, ct);
            await CreateDatabaseAsync(baseConnection, dbB, ct);
            await CreateLoginAsync(baseConnection, rtA, rtPwA, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, dbA), rtA, ["db_datareader", "db_datawriter"], ct);

            // Create a product-owned login on dbA via the real identity provisioner (ownership marker + known password).
            var setupMaster = new SqlConnectionStringBuilder(MasterConnection(baseConnection)) { Pooling = false };
            var created = await VendorDevelopmentMigrationIdentity.EnsureAsync(
                setupMaster, dbA, sharedLogin, originalSharedPassword, ct);
            Assert.True(created.CreatedFreshLogin);
            Assert.Equal(sharedLogin, created.Username);
            Assert.True(await OwnershipMarkerCountAsync(baseConnection, sharedLogin, ct) >= 1);
            Assert.True(await CanConnectWithPasswordAsync(baseConnection, dbA, sharedLogin, originalSharedPassword, ct));

            // Map the SAME login SID as a user in dbB (another online database of another installation) with only db_datareader.
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, dbB), sharedLogin, ["db_datareader"], ct);
            Assert.Equal(1, await DbUserCountAsync(baseConnection, dbB, sharedLogin, ct));

            var modifyBefore = await ReadLoginModifyDateAsync(baseConnection, sharedLogin, ct);

            host = CreateHttpHost(hostRoot, ConnectionFor(baseConnection, dbA));
            var store = host.Factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            var rtCsA = BuildRuntimeCs(server, dbA, rtA, rtPwA);
            var revA = await store.SaveRuntimeConnectionAsync(rtCsA, null, ct);
            using var client = host.Factory.CreateClient(ClientOptions());
            var (token, cookies) = await GetTokensAsync(client);

            // 1) Non-exclusive marker-owned login, missing MigrationPassword and no saved Migration CS: refused before SQL grants.
            var refusedEx = await Assert.ThrowsAsync<VendorMigrationIdentityException>(() =>
                VendorDevelopmentMigrationIdentity.EnsureAsync(
                    setupMaster, dbA, sharedLogin, suppliedPassword: null, ct, savedConnectionString: null));
            Assert.Contains("گذرواژه", refusedEx.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(originalSharedPassword, refusedEx.Message, StringComparison.Ordinal);

            var refused = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, dbA, saUser, saPassword, false, sharedLogin, null, true, ExpectedRevision: revA),
                token,
                cookies);
            Assert.Equal(HttpStatusCode.BadRequest, refused.Status);
            Assert.Equal(ErrorCatalog.ConfigInvalid, ReadErrorCode(refused.Raw));
            Assert.Contains("گذرواژه", refused.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(originalSharedPassword, refused.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(saPassword, refused.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(rtPwA, refused.Raw, StringComparison.Ordinal);
            var envAfterRefusal = await store.LoadAsync(ct);
            Assert.NotNull(envAfterRefusal);
            Assert.Null(envAfterRefusal!.MigrationConnection);
            Assert.Equal(revA, DatabaseRecoveryStore.GetRevision(envAfterRefusal!));

            // Other database (dbB) mapping/roles and login password are completely untouched:
            Assert.Equal(modifyBefore, await ReadLoginModifyDateAsync(baseConnection, sharedLogin, ct));
            Assert.True(await CanConnectWithPasswordAsync(baseConnection, "master", sharedLogin, originalSharedPassword, ct));
            Assert.Equal(1, await DbUserCountAsync(baseConnection, dbB, sharedLogin, ct));
            Assert.True(await IsDatabaseRoleMemberInAsync(baseConnection, dbB, sharedLogin, "db_datareader", ct));
            Assert.False(await IsDatabaseRoleMemberInAsync(baseConnection, dbB, sharedLogin, "db_datawriter", ct));
            Assert.False(await IsDatabaseRoleMemberInAsync(baseConnection, dbB, sharedLogin, "db_ddladmin", ct));

            // 2) Remove the dbB user mapping so this login is now EXCLUSIVE to dbA AND still carries the product ownership marker.
            // Exclusivity + ownership marker must NEVER be enough to rotate its password without proving the current password.
            await ExecuteDbSqlAsync(ConnectionFor(baseConnection, dbB), "DROP USER " + QuoteIdent(sharedLogin) + ";", ct);
            Assert.Equal(0, await DbUserCountAsync(baseConnection, dbB, sharedLogin, ct));
            Assert.True(await VendorDevelopmentMigrationIdentity.IsLoginExclusiveToTargetDatabaseAsync(
                setupMaster, dbA, sharedLogin, ct));
            Assert.True(await OwnershipMarkerCountAsync(baseConnection, sharedLogin, ct) >= 1);

            var exclusiveNoProof = await Assert.ThrowsAsync<VendorMigrationIdentityException>(() =>
                VendorDevelopmentMigrationIdentity.EnsureAsync(
                    setupMaster, dbA, sharedLogin, suppliedPassword: null, ct, savedConnectionString: null));
            Assert.Contains("گذرواژه", exclusiveNoProof.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(originalSharedPassword, exclusiveNoProof.Message, StringComparison.Ordinal);
            Assert.Equal(modifyBefore, await ReadLoginModifyDateAsync(baseConnection, sharedLogin, ct));
            Assert.True(await CanConnectWithPasswordAsync(baseConnection, "master", sharedLogin, originalSharedPassword, ct));

            // Positive control A: a saved connection string with matching server, UserID and InitialCatalog whose password
            // passes real CanConnectAsync is reused verbatim WITHOUT changing the password.
            var matchingSavedCs = new SqlConnectionStringBuilder(MasterConnection(baseConnection))
            {
                InitialCatalog = dbA,
                IntegratedSecurity = false,
                UserID = sharedLogin,
                Password = originalSharedPassword,
                Pooling = false
            }.ConnectionString;
            var reusedFromSaved = await VendorDevelopmentMigrationIdentity.EnsureAsync(
                setupMaster, dbA, sharedLogin, suppliedPassword: null, ct, savedConnectionString: matchingSavedCs);
            Assert.False(reusedFromSaved.CreatedFreshLogin);
            Assert.Equal(originalSharedPassword, new SqlConnectionStringBuilder(reusedFromSaved.ConnectionString).Password);
            Assert.Equal(modifyBefore, await ReadLoginModifyDateAsync(baseConnection, sharedLogin, ct));

            // 3) Re-map in dbB again (non-exclusive once more): reuse with the proven supplied password succeeds and never
            // touches dbB's password, user mapping or roles.
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, dbB), sharedLogin, ["db_datareader"], ct);
            var reusedSupplied = await VendorDevelopmentMigrationIdentity.EnsureAsync(
                setupMaster, dbA, sharedLogin, originalSharedPassword, ct, savedConnectionString: null);
            Assert.False(reusedSupplied.CreatedFreshLogin);
            Assert.Equal(originalSharedPassword, new SqlConnectionStringBuilder(reusedSupplied.ConnectionString).Password);
            Assert.Equal(modifyBefore, await ReadLoginModifyDateAsync(baseConnection, sharedLogin, ct));

            Assert.True(await IsDatabaseRoleMemberInAsync(baseConnection, dbA, sharedLogin, "db_ddladmin", ct));
            Assert.True(await IsDatabaseRoleMemberInAsync(baseConnection, dbA, sharedLogin, "db_datareader", ct));
            Assert.True(await IsDatabaseRoleMemberInAsync(baseConnection, dbA, sharedLogin, "db_datawriter", ct));
            Assert.False(await IsDatabaseRoleMemberInAsync(baseConnection, dbA, sharedLogin, "db_owner", ct));

            Assert.Equal(1, await DbUserCountAsync(baseConnection, dbB, sharedLogin, ct));
            Assert.True(await IsDatabaseRoleMemberInAsync(baseConnection, dbB, sharedLogin, "db_datareader", ct));
            Assert.False(await IsDatabaseRoleMemberInAsync(baseConnection, dbB, sharedLogin, "db_datawriter", ct));
            Assert.False(await IsDatabaseRoleMemberInAsync(baseConnection, dbB, sharedLogin, "db_ddladmin", ct));
            Assert.True(await CanConnectWithPasswordAsync(baseConnection, dbB, sharedLogin, originalSharedPassword, ct));
        }
        finally
        {
            if (host is not null) await host.DisposeAsync();
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, dbA);
            await DropDatabaseSafeAsync(baseConnection, dbB);
            await DropLoginSafeAsync(baseConnection, rtA);
            await DropLoginSafeAsync(baseConnection, sharedLogin);
            TryDeleteDir(hostRoot);
        }
    }

    [Fact]
    public async Task RecoverySql_HttpPrepareWrongOrMissingPassword_RefusesWithoutRotationOrLeak_AndSavedPasswordReused()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var saBuilder = new SqlConnectionStringBuilder(baseConnection);
        var server = saBuilder.DataSource;
        var saUser = saBuilder.UserID;
        var saPassword = saBuilder.Password;

        var db = "FaranouPwHttp" + Guid.NewGuid().ToString("N")[..20];
        var rt = "FaranouRtHttp" + Guid.NewGuid().ToString("N")[..12];
        var migLogin = "HttpMigOwned" + Guid.NewGuid().ToString("N")[..10];
        var manualLogin = "HttpMigManual" + Guid.NewGuid().ToString("N")[..10];
        var rtPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var realMigPassword = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var manualRealPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var wrongHttpPw = "WrongHttpCanary_1028_" + Guid.NewGuid().ToString("N");
        var staleSavedPw = "StaleStoreCanary_1028_" + Guid.NewGuid().ToString("N");

        var hostRoot1 = NewTempDir("sql-pw-proof-http-1");
        var hostRoot2 = NewTempDir("sql-pw-proof-http-2");
        SqlHttpHost? host1 = null;
        SqlHttpHost? host2 = null;
        try
        {
            await CreateDatabaseAsync(baseConnection, db, ct);
            await CreateLoginAsync(baseConnection, rt, rtPw, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, db), rt, ["db_datareader", "db_datawriter"], ct);

            // Product-owned (marker) migration login created via EnsureAsync with a known current password.
            var setupMaster = new SqlConnectionStringBuilder(MasterConnection(baseConnection)) { Pooling = false };
            await VendorDevelopmentMigrationIdentity.EnsureAsync(setupMaster, db, migLogin, realMigPassword, ct);
            Assert.True(await OwnershipMarkerCountAsync(baseConnection, migLogin, ct) >= 1);
            var ownedPasswordHashBefore = await ReadLoginPasswordHashAsync(baseConnection, migLogin, ct);

            // Manual (non-product-owned) login not mapped in db at all -> refused wrong password must not create its db user either.
            await CreateLoginAsync(baseConnection, manualLogin, manualRealPw, ct);
            var manualPasswordHashBefore = await ReadLoginPasswordHashAsync(baseConnection, manualLogin, ct);

            // Stale saved Migration connection in store (matching server/UserID/InitialCatalog, wrong password).
            var staleMigCs = new SqlConnectionStringBuilder(BuildRuntimeCs(server, db, migLogin, staleSavedPw))
            {
                Pooling = false
            }.ConnectionString;

            // Host 1: store holds Runtime (rt on db) + stale Migration password for migLogin. Exactly 2 mutating POSTs (limit is 3/min).
            host1 = CreateHttpHost(hostRoot1, ConnectionFor(baseConnection, db));
            var store1 = host1.Factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            var rev0 = await store1.SaveRuntimeConnectionAsync(BuildRuntimeCs(server, db, rt, rtPw), staleMigCs, ct);
            using var client1 = host1.Factory.CreateClient(ClientOptions());
            var (token1, cookies1) = await GetTokensAsync(client1);

            // A) HTTP Prepare with WRONG MigrationPassword on marker-owned existing login -> 400 without rotation or leak.
            var wrongRes = await PostJsonAsync(
                client1,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, db, saUser, saPassword, false, migLogin, wrongHttpPw, true, ExpectedRevision: rev0),
                token1,
                cookies1);
            Assert.Equal(HttpStatusCode.BadRequest, wrongRes.Status);
            Assert.Equal(ErrorCatalog.ConfigInvalid, ReadErrorCode(wrongRes.Raw));
            Assert.Contains("گذرواژه", wrongRes.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(wrongHttpPw, wrongRes.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(staleSavedPw, wrongRes.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(realMigPassword, wrongRes.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(saPassword, wrongRes.Raw, StringComparison.Ordinal);
            // Failed password proof updates login policy counters (sysxlgns modify_date) on CHECK_POLICY = ON logins without
            // touching the password; unchanged salted password_hash proves non-rotation.
            Assert.Equal(ownedPasswordHashBefore, await ReadLoginPasswordHashAsync(baseConnection, migLogin, ct));
            Assert.True(await CanConnectWithPasswordAsync(baseConnection, db, migLogin, realMigPassword, ct));

            // B) HTTP Prepare with MISSING MigrationPassword and only a stale saved password in store -> saved password fails
            // real CanConnectAsync proof, so Prepare refuses (never rotates, never overwrites store, never leaks passwords).
            var missingRes = await PostJsonAsync(
                client1,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, db, saUser, saPassword, false, migLogin, null, true, ExpectedRevision: rev0),
                token1,
                cookies1);
            Assert.Equal(HttpStatusCode.BadRequest, missingRes.Status);
            Assert.Equal(ErrorCatalog.ConfigInvalid, ReadErrorCode(missingRes.Raw));
            Assert.Contains("گذرواژه", missingRes.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(wrongHttpPw, missingRes.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(staleSavedPw, missingRes.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(realMigPassword, missingRes.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(saPassword, missingRes.Raw, StringComparison.Ordinal);

            var envAfterBoth = await store1.LoadAsync(ct);
            Assert.NotNull(envAfterBoth);
            Assert.Equal(rev0, DatabaseRecoveryStore.GetRevision(envAfterBoth!));
            Assert.Equal(staleMigCs, envAfterBoth.MigrationConnection);
            Assert.Equal(ownedPasswordHashBefore, await ReadLoginPasswordHashAsync(baseConnection, migLogin, ct));
            Assert.True(await CanConnectWithPasswordAsync(baseConnection, db, migLogin, realMigPassword, ct));

            // C) Non-product-owned login with wrong supplied password: stops, never grants db user, message never echoes password;
            // then with its CORRECT current password: reused without ALTER LOGIN (password_hash & modify_date unchanged) and scoped roles only.
            var manualWrongEx = await Assert.ThrowsAsync<VendorMigrationIdentityException>(() =>
                VendorDevelopmentMigrationIdentity.EnsureAsync(
                    setupMaster, db, manualLogin, wrongHttpPw, ct, savedConnectionString: null));
            Assert.Contains("گذرواژه", manualWrongEx.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(wrongHttpPw, manualWrongEx.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(manualRealPw, manualWrongEx.Message, StringComparison.Ordinal);
            Assert.Equal(0, await DbUserCountAsync(baseConnection, db, manualLogin, ct));
            Assert.Equal(manualPasswordHashBefore, await ReadLoginPasswordHashAsync(baseConnection, manualLogin, ct));

            // Proven reuse creates manualLogin's database user on db (which touches login mapping metadata), so password_hash
            // (salted hash changes only on password set) rather than modify_date proves no ALTER LOGIN happened.
            var manualReused = await VendorDevelopmentMigrationIdentity.EnsureAsync(
                setupMaster, db, manualLogin, manualRealPw, ct, savedConnectionString: null);
            Assert.False(manualReused.CreatedFreshLogin);
            Assert.Equal(manualRealPw, new SqlConnectionStringBuilder(manualReused.ConnectionString).Password);
            Assert.Equal(manualPasswordHashBefore, await ReadLoginPasswordHashAsync(baseConnection, manualLogin, ct));
            Assert.True(await CanConnectWithPasswordAsync(baseConnection, db, manualLogin, manualRealPw, ct));
            Assert.Equal(1, await DbUserCountAsync(baseConnection, db, manualLogin, ct));
            Assert.True(await IsDatabaseRoleMemberInAsync(baseConnection, db, manualLogin, "db_ddladmin", ct));
            Assert.True(await IsDatabaseRoleMemberInAsync(baseConnection, db, manualLogin, "db_datareader", ct));
            Assert.True(await IsDatabaseRoleMemberInAsync(baseConnection, db, manualLogin, "db_datawriter", ct));
            Assert.False(await IsDatabaseRoleMemberInAsync(baseConnection, db, manualLogin, "db_owner", ct));

            // D) Host 2 positive HTTP control: store holds a saved Migration CS with the real current password.
            // Omitting MigrationPassword reuses that proven password over HTTP (HTTP 200), never rotates and never returns secrets.
            host2 = CreateHttpHost(hostRoot2, ConnectionFor(baseConnection, db));
            var store2 = host2.Factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            var validMigCs = new SqlConnectionStringBuilder(BuildRuntimeCs(server, db, migLogin, realMigPassword))
            {
                Pooling = false
            }.ConnectionString;
            var revOk = await store2.SaveRuntimeConnectionAsync(BuildRuntimeCs(server, db, rt, rtPw), validMigCs, ct);
            using var client2 = host2.Factory.CreateClient(ClientOptions());
            var (token2, cookies2) = await GetTokensAsync(client2);

            var okRes = await PostJsonAsync(
                client2,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, db, saUser, saPassword, false, migLogin, null, true, ExpectedRevision: revOk),
                token2,
                cookies2);
            Assert.True(okRes.Status == HttpStatusCode.OK, $"Prepare with proven saved password failed: {(int)okRes.Status}");
            Assert.DoesNotContain(realMigPassword, okRes.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(saPassword, okRes.Raw, StringComparison.Ordinal);

            var envOk = await store2.LoadAsync(ct);
            Assert.NotNull(envOk?.MigrationConnection);
            var storedOk = new SqlConnectionStringBuilder(envOk!.MigrationConnection!);
            Assert.True(string.Equals(migLogin, storedOk.UserID, StringComparison.OrdinalIgnoreCase));
            Assert.True(string.Equals(db, storedOk.InitialCatalog, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(realMigPassword, storedOk.Password);
            Assert.True(await CanConnectWithPasswordAsync(baseConnection, db, migLogin, realMigPassword, ct));
            Assert.Equal(ownedPasswordHashBefore, await ReadLoginPasswordHashAsync(baseConnection, migLogin, ct));
        }
        finally
        {
            if (host1 is not null) await host1.DisposeAsync();
            if (host2 is not null) await host2.DisposeAsync();
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, db);
            await DropLoginSafeAsync(baseConnection, rt);
            await DropLoginSafeAsync(baseConnection, migLogin);
            await DropLoginSafeAsync(baseConnection, manualLogin);
            TryDeleteDir(hostRoot1);
            TryDeleteDir(hostRoot2);
        }
    }

    [Fact]
    public async Task RecoverySql_SavedMigrationPasswordReuse_RequiresMatchingInitialCatalog()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var dbOne = "FaranouDbOne" + Guid.NewGuid().ToString("N")[..20];
        var dbTwo = "FaranouDbTwo" + Guid.NewGuid().ToString("N")[..20];
        var manualLogin = "ManualMig" + Guid.NewGuid().ToString("N")[..12];
        var knownPassword = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();

        try
        {
            await CreateDatabaseAsync(baseConnection, dbOne, ct);
            await CreateDatabaseAsync(baseConnection, dbTwo, ct);
            await CreateLoginAsync(baseConnection, manualLogin, knownPassword, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, dbTwo), manualLogin, Array.Empty<string>(), ct);

            var setupBuilder = new SqlConnectionStringBuilder(MasterConnection(baseConnection)) { Pooling = false };

            // Saved Migration CS has the correct login, password and server, but InitialCatalog is dbOne (NOT dbTwo).
            // The login is manually created (NO product ownership marker), so only saved password reuse could provide
            // the password; with InitialCatalog mismatch it must NOT be reused and EnsureAsync must refuse.
            var savedWrongCatalog = new SqlConnectionStringBuilder(ConnectionFor(baseConnection, dbOne))
            {
                IntegratedSecurity = false,
                UserID = manualLogin,
                Password = knownPassword,
                Pooling = false
            }.ConnectionString;

            var mismatchEx = await Assert.ThrowsAsync<VendorMigrationIdentityException>(() =>
                VendorDevelopmentMigrationIdentity.EnsureAsync(
                    setupBuilder, dbTwo, manualLogin, suppliedPassword: null, ct, savedConnectionString: savedWrongCatalog));
            Assert.Contains("گذرواژه", mismatchEx.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(knownPassword, mismatchEx.Message, StringComparison.Ordinal);

            // Matching InitialCatalog (dbTwo), same user and server -> saved password IS reused and works on dbTwo.
            var savedRightCatalog = new SqlConnectionStringBuilder(savedWrongCatalog)
            {
                InitialCatalog = dbTwo
            }.ConnectionString;
            var reused = await VendorDevelopmentMigrationIdentity.EnsureAsync(
                setupBuilder, dbTwo, manualLogin, suppliedPassword: null, ct, savedConnectionString: savedRightCatalog);
            var reusedBuilder = new SqlConnectionStringBuilder(reused.ConnectionString);
            Assert.True(string.Equals(manualLogin, reusedBuilder.UserID, StringComparison.OrdinalIgnoreCase));
            Assert.True(string.Equals(dbTwo, reusedBuilder.InitialCatalog, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(knownPassword, reusedBuilder.Password);
            using var testConn = new SqlConnection(reusedBuilder.ConnectionString);
            await testConn.OpenAsync(ct);
            Assert.Equal(dbTwo, testConn.Database);
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, dbOne);
            await DropDatabaseSafeAsync(baseConnection, dbTwo);
            await DropLoginSafeAsync(baseConnection, manualLogin);
        }
    }

    [Fact]
    public async Task RecoverySql_ConcurrentPrepareSameRevision_LoserGets409BeforeSqlWithZeroLoginCreated()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var saBuilder = new SqlConnectionStringBuilder(baseConnection);
        var server = saBuilder.DataSource;
        var saUser = saBuilder.UserID;
        var saPassword = saBuilder.Password;

        var db = "FaranouDbConc" + Guid.NewGuid().ToString("N")[..20];
        var rt = "FaranouRtConc" + Guid.NewGuid().ToString("N")[..12];
        var rtPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var candA = "MigCandA" + Guid.NewGuid().ToString("N")[..14];
        var candB = "MigCandB" + Guid.NewGuid().ToString("N")[..14];
        var hostRoot = NewTempDir("sql-review-conc-prep");
        SqlHttpHost? host = null;
        try
        {
            await CreateDatabaseAsync(baseConnection, db, ct);
            await CreateLoginAsync(baseConnection, rt, rtPw, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, db), rt, ["db_datareader", "db_datawriter"], ct);

            host = CreateHttpHost(hostRoot, ConnectionFor(baseConnection, db));
            var store = host.Factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            var rev = await store.SaveRuntimeConnectionAsync(BuildRuntimeCs(server, db, rt, rtPw), null, ct);
            using var client = host.Factory.CreateClient(ClientOptions());
            var (token, cookies) = await GetTokensAsync(client);

            // Two concurrent Prepares sharing the same store directory and the same reviewed revision.
            var t1 = PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, db, saUser, saPassword, false, candA, null, true, ExpectedRevision: rev),
                token,
                cookies);
            var t2 = PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, db, saUser, saPassword, false, candB, null, true, ExpectedRevision: rev),
                token,
                cookies);
            var results = await Task.WhenAll(t1, t2);

            Assert.Equal(1, results.Count(r => r.Status == HttpStatusCode.OK));
            Assert.Equal(1, results.Count(r => r.Status == HttpStatusCode.Conflict));
            var loser = Assert.Single(results, r => r.Status == HttpStatusCode.Conflict);
            Assert.Contains("هیچ تغییر یا DDL در SQL اجرا نشد.", loser.Raw, StringComparison.Ordinal);

            // SQL proof that loser did ZERO login DDL: exactly ONE candidate login exists and has its user in db.
            var countA = await ServerPrincipalCountAsync(baseConnection, candA, ct);
            var countB = await ServerPrincipalCountAsync(baseConnection, candB, ct);
            Assert.Equal(1, countA + countB);
            Assert.True((countA == 1 && countB == 0) || (countA == 0 && countB == 1));
            Assert.Equal(1, await DbUserCountAsync(baseConnection, db, countA == 1 ? candA : candB, ct));
            Assert.Equal(0, await DbUserCountAsync(baseConnection, db, countA == 0 ? candA : candB, ct));

            var after = await store.LoadAsync(ct);
            Assert.NotNull(after?.MigrationConnection);
            var savedMigUser = new SqlConnectionStringBuilder(after!.MigrationConnection!).UserID;
            Assert.True(string.Equals(countA == 1 ? candA : candB, savedMigUser, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (host is not null) await host.DisposeAsync();
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, db);
            await DropLoginSafeAsync(baseConnection, rt);
            await DropLoginSafeAsync(baseConnection, candA);
            await DropLoginSafeAsync(baseConnection, candB);
            TryDeleteDir(hostRoot);
        }
    }

    [Fact]
    public async Task RecoverySql_PrepareStoreFailureAfterSql_Returns500FileSystemError_ReconcilesOriginalTargetAndWritesLocalAudit()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var saBuilder = new SqlConnectionStringBuilder(baseConnection);
        var server = saBuilder.DataSource;
        var saUser = saBuilder.UserID;
        var saPassword = saBuilder.Password;

        var db = "FaranouDbStore" + Guid.NewGuid().ToString("N")[..18];
        var rt = "FaranouRtStore" + Guid.NewGuid().ToString("N")[..12];
        var rtPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var migLogin = "MigSqlDone" + Guid.NewGuid().ToString("N")[..14];
        var migPass = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var hostRoot = NewTempDir("sql-review-store-fail");
        var control = new MigrationSaveFaultControl();
        SqlHttpHost? host = null;
        try
        {
            await CreateDatabaseAsync(baseConnection, db, ct);
            await MigrateToBaselineAsync(ConnectionFor(baseConnection, db), ct);
            var baselineHistory = await MigrationHistoryCountAsync(baseConnection, db, ct);
            Assert.True(baselineHistory > 0);

            await CreateLoginAsync(baseConnection, rt, rtPw, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, db), rt, ["db_datareader", "db_datawriter"], ct);

            host = CreateHttpHost(hostRoot, ConnectionFor(baseConnection, db), configureTestServices: services =>
            {
                services.RemoveAll<IDatabaseRecoveryStore>();
                services.AddSingleton<IDatabaseRecoveryStore>(sp => new FaultInjectionStore(sp, control));
            });
            var store = host.Factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            var rtCs = BuildRuntimeCs(server, db, rt, rtPw);
            var rev = await store.SaveRuntimeConnectionAsync(rtCs, null, ct);
            using var client = host.Factory.CreateClient(ClientOptions());
            var (token, cookies) = await GetTokensAsync(client);

            // Fail ONLY SaveMigrationConnectionAsync AFTER SQL EnsureAsync has already created the login and roles.
            control.FailMigrationSave = true;
            var failed = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, db, saUser, saPassword, false, migLogin, migPass, true, ExpectedRevision: rev),
                token,
                cookies);

            Assert.Equal(HttpStatusCode.InternalServerError, failed.Status);
            Assert.Equal("file_system_error", JsonDocument.Parse(failed.Raw).RootElement.GetProperty("errorCode").GetString());
            Assert.Contains(db, failed.Raw, StringComparison.Ordinal);
            Assert.Contains(server, failed.Raw, StringComparison.Ordinal);
            Assert.Contains(migLogin, failed.Raw, StringComparison.Ordinal);
            Assert.Contains("Reconciliation", failed.Raw, StringComparison.Ordinal);
            Assert.Contains("database-status", failed.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(migPass, failed.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(saPassword, failed.Raw, StringComparison.Ordinal);

            // Store .dat did NOT commit the new Migration credential, while SQL login + password DID take effect.
            var after = await store.LoadAsync(ct);
            Assert.NotNull(after);
            Assert.Equal(rev, DatabaseRecoveryStore.GetRevision(after!));
            Assert.Null(after!.MigrationConnection);
            var datBytes = await File.ReadAllBytesAsync(
                Path.Combine(hostRoot, "store", DatabaseRecoveryStore.ProtectedFileName), ct);
            AssertBytesAbsent(datBytes, Encoding.UTF8.GetBytes(migPass));

            Assert.Equal(1, await ServerPrincipalCountAsync(baseConnection, migLogin, ct));
            Assert.True(await DenyViewAnyDatabaseCountAsync(baseConnection, migLogin, ct) >= 1);
            using (var migConn = new SqlConnection(SqlLoginConnection(ConnectionFor(baseConnection, db), migLogin, migPass)))
            {
                await migConn.OpenAsync(ct);
                await using var cmd = migConn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM dbo.__EFMigrationsHistory";
                Assert.True(Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) >= baselineHistory);
            }
            Assert.Equal(baselineHistory, await MigrationHistoryCountAsync(baseConnection, db, ct));

            // Local owner-only .audit reconciliation breadcrumb written with no secrets.
            var localAuditPath = Path.Combine(hostRoot, "store", DatabaseRecoveryStore.LocalAuditFileName);
            Assert.True(File.Exists(localAuditPath), "Expected local recovery-events.audit fallback file.");
            var auditText = await File.ReadAllTextAsync(localAuditPath, ct);
            Assert.Contains("sql-done-store-save-failed-reconcile-needed", auditText, StringComparison.Ordinal);
            Assert.Contains("prepare-migration-identity", auditText, StringComparison.Ordinal);
            Assert.DoesNotContain(migPass, auditText, StringComparison.Ordinal);
            Assert.DoesNotContain(saPassword, auditText, StringComparison.Ordinal);
            Assert.Contains("پروندهٔ .audit", failed.Raw, StringComparison.Ordinal);

            // Target-bound audit consistency (when reported successful, a row with that action code exists on db).
            if (failed.Raw.Contains("تلاش ثبت Audit در دیتابیس مقصد اصلی نیز انجام و موفق شد.", StringComparison.Ordinal))
            {
                Assert.True(await AuditActionCountAsync(ConnectionFor(baseConnection, db), "vendor.database.recovery.prepare", ct) >= 1);
            }
        }
        finally
        {
            if (host is not null) await host.DisposeAsync();
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, db);
            await DropLoginSafeAsync(baseConnection, rt);
            await DropLoginSafeAsync(baseConnection, migLogin);
            TryDeleteDir(hostRoot);
        }
    }

    [Fact]
    public async Task RecoverySql_ApplyReportsRestartTargetUnchangedFalse_WhenRuntimeSwitchesMidApply()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var saBuilder = new SqlConnectionStringBuilder(baseConnection);
        var server = saBuilder.DataSource;
        var saUser = saBuilder.UserID;
        var saPassword = saBuilder.Password;

        var dbA = "FaranouDbApply" + Guid.NewGuid().ToString("N")[..19];
        var emptyDb = "FaranouEmpty" + Guid.NewGuid().ToString("N")[..20];
        var rt = "FaranouRtApply" + Guid.NewGuid().ToString("N")[..11];
        var rtPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var migLogin = "MigApplyRev" + Guid.NewGuid().ToString("N")[..12];
        var migPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var storeRoot = NewTempDir("sql-review-restart-target");
        SqlHttpHost? host = null;
        try
        {
            await CreateDatabaseAsync(baseConnection, dbA, ct);
            await MigrateToBaselineAsync(ConnectionFor(baseConnection, dbA), ct);
            var baselineHistoryCount = await MigrationHistoryCountAsync(baseConnection, dbA, ct);
            Assert.True(baselineHistoryCount > 0);

            await CreateDatabaseAsync(baseConnection, emptyDb, ct); // Intentionally NO migrations: 0 user tables.

            await CreateLoginAsync(baseConnection, rt, rtPw, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, dbA), rt, ["db_datareader", "db_datawriter"], ct);

            host = CreateHttpHost(storeRoot, ConnectionFor(baseConnection, dbA));
            var store = host.Factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            var rtCsA = BuildRuntimeCs(server, dbA, rt, rtPw);
            var revAfterRuntime = await store.SaveRuntimeConnectionAsync(rtCsA, null, ct);
            using var client = host.Factory.CreateClient(ClientOptions());
            var (token, cookies) = await GetTokensAsync(client);

            var prep = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, dbA, saUser, saPassword, false, migLogin, migPw, true, ExpectedRevision: revAfterRuntime),
                token,
                cookies);
            Assert.True(prep.Status == HttpStatusCode.OK, $"Prepare failed before Apply: {(int)prep.Status} {prep.Raw}");
            var afterPrep = await store.LoadAsync(ct);
            Assert.NotNull(afterPrep?.MigrationConnection);
            var revisionBeforeApply = DatabaseRecoveryStore.GetRevision(afterPrep!);

            // Between Apply finishing on dbA and post-Apply store reload, saved Runtime target changes to emptyDb.
            var rtCsForEmpty = new SqlConnectionStringBuilder(rtCsA) { InitialCatalog = emptyDb }.ConnectionString;
            var hookCalls = 0;
            DatabaseRecoveryEndpoints.AfterPreLoginApplyBeforeStoreReloadForTests = async (HttpContext _) =>
            {
                Interlocked.Increment(ref hookCalls);
                await store.SaveRuntimeConnectionAsync(rtCsForEmpty, null, CancellationToken.None);
            };

            (HttpStatusCode Status, string Raw) apply;
            try
            {
                apply = await PostJsonAsync(
                    client,
                    DatabaseRecoveryEndpoints.ApplyMigrationsPath,
                    new ApplyMigrationsRequest(true, BackupAcknowledged: true, ExpectedRevision: revisionBeforeApply, Server: server, Database: dbA),
                    token,
                    cookies);
            }
            finally
            {
                DatabaseRecoveryEndpoints.AfterPreLoginApplyBeforeStoreReloadForTests = null;
            }

            Assert.True(apply.Status == HttpStatusCode.OK, $"Apply failed: {(int)apply.Status} {apply.Raw}");
            Assert.Equal(1, Volatile.Read(ref hookCalls));
            var dto = JsonSerializer.Deserialize<ApplyMigrationsResponse>(apply.Raw, JsonOptions)!;

            // Outcome still truthfully describes the reviewed database (dbA), NOT the new target; RestartTargetUnchanged=false.
            Assert.Equal(VendorSchemaApplyOutcome.Applied.ToString(), dto.Outcome);
            Assert.Contains(SafeAfterBaseline1, dto.Migrations);
            Assert.Null(dto.ErrorCode);
            Assert.False(dto.RestartTargetUnchanged);
            Assert.Equal(emptyDb, dto.RestartTargetDatabase);
            Assert.False(string.IsNullOrWhiteSpace(dto.RestartTargetServer));
            Assert.NotNull(dto.CurrentRevision);
            Assert.True(dto.CurrentRevision > revisionBeforeApply);
            Assert.Contains(emptyDb, dto.Message, StringComparison.Ordinal);
            Assert.Contains(dbA, dto.Message, StringComparison.Ordinal);
            Assert.Contains("تغییر مقصد", dto.Message, StringComparison.Ordinal);

            // Real SQL proof: dbA migration history advanced, emptyDb has ZERO user tables (never migrated!).
            Assert.True(await MigrationHistoryCountAsync(baseConnection, dbA, ct) > baselineHistoryCount);
            Assert.True(await UserTableCountAsync(baseConnection, dbA, ct) > 0);
            Assert.Equal(0, await UserTableCountAsync(baseConnection, emptyDb, ct));

            var latestEnv = await store.LoadAsync(ct);
            Assert.NotNull(latestEnv?.RuntimeConnection);
            Assert.Equal(emptyDb, new SqlConnectionStringBuilder(latestEnv!.RuntimeConnection!).InitialCatalog);
        }
        finally
        {
            DatabaseRecoveryEndpoints.AfterPreLoginApplyBeforeStoreReloadForTests = null;
            if (host is not null) await host.DisposeAsync();
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, dbA);
            await DropDatabaseSafeAsync(baseConnection, emptyDb);
            await DropLoginSafeAsync(baseConnection, rt);
            await DropLoginSafeAsync(baseConnection, migLogin);
            TryDeleteDir(storeRoot);
        }
    }

    [Fact]
    public async Task RecoverySql_RuntimePrivilegeProbe_RejectsSchemaAndObjectGrants_AllowsReaderWriter_AndDbaScriptMakesAuditAppendOnly()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var saBuilder = new SqlConnectionStringBuilder(baseConnection);
        var server = saBuilder.DataSource;

        var db = "FaranouDbPerm" + Guid.NewGuid().ToString("N")[..20];
        var rt = "FaranouRtPerm" + Guid.NewGuid().ToString("N")[..12];
        var rtPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var hostRoot = NewTempDir("sql-review-priv");
        SqlHttpHost? host = null;
        try
        {
            await CreateDatabaseAsync(baseConnection, db, ct);
            await MigrateToBaselineAsync(ConnectionFor(baseConnection, db), ct);
            await CreateLoginAsync(baseConnection, rt, rtPw, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, db), rt, ["db_datareader", "db_datawriter"], ct);

            host = CreateHttpHost(hostRoot, ConnectionFor(baseConnection, db));
            using var client = host.Factory.CreateClient(ClientOptions());
            var (token, cookies) = await GetTokensAsync(client);
            var dbCs = ConnectionFor(baseConnection, db);

            // 1) Least-privilege db_datareader + db_datawriter is accepted by HTTP /connection/save (200).
            var allowedSave = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.SaveConnectionPath,
                new SaveRuntimeConnectionRequest(server, db, "sql", rt, rtPw, true),
                token,
                cookies);
            Assert.True(allowedSave.Status == HttpStatusCode.OK, $"Least-privilege Runtime save refused: {(int)allowedSave.Status} {allowedSave.Raw}");

            // Honesty proof for LeastPrivilegeGuidance: BEFORE the DBA script, db_datawriter ALREADY lets Runtime
            // execute UPDATE on dbo.VendorAuditEvents (0 rows changed via WHERE 1=0 inside rolled-back transaction).
            using (var rtBefore = new SqlConnection(SqlLoginConnection(dbCs, rt, rtPw)))
            {
                await rtBefore.OpenAsync(ct);
                await using var cmd = rtBefore.CreateCommand();
                cmd.CommandText = """
                    SET XACT_ABORT OFF;
                    BEGIN TRANSACTION;
                    BEGIN TRY
                        UPDATE dbo.VendorAuditEvents SET [ActionCode] = [ActionCode] WHERE 1 = 0;
                        ROLLBACK TRANSACTION;
                    END TRY
                    BEGIN CATCH
                        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
                        THROW;
                    END CATCH;
                    """;
                await cmd.ExecuteNonQueryAsync(ct);
                var p0 = await RecoveryRuntimePrivilegePolicy.InspectAsync(rtBefore, ct);
                Assert.True(RecoveryRuntimePrivilegePolicy.Evaluate(p0).Allowed);
            }

            // 2) Schema-scoped ALTER ON SCHEMA::dbo granted DIRECTLY to rt (dp.class = 3, grantee = DATABASE_PRINCIPAL_ID(),
            //    always visible to rt itself in sys.database_permissions): NOT in fixed role list and NOT reported by
            //    fn_my_permissions(NULL, DATABASE) — caught by sys.database_permissions.
            await ExecuteDbSqlAsync(dbCs, $"""
                GRANT ALTER ON SCHEMA::dbo TO {QuoteIdent(rt)};
                """, ct);
            using (var rtSchema = new SqlConnection(SqlLoginConnection(dbCs, rt, rtPw)))
            {
                await rtSchema.OpenAsync(ct);
                var p1 = await RecoveryRuntimePrivilegePolicy.InspectAsync(rtSchema, ct);
                Assert.Contains(p1.DatabasePermissions, p => string.Equals(p, "ALTER", StringComparison.OrdinalIgnoreCase));
                Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(p1).Allowed);
            }

            var schemaRefused = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.SaveConnectionPath,
                new SaveRuntimeConnectionRequest(server, db, "sql", rt, rtPw, true),
                token,
                cookies);
            Assert.Equal(HttpStatusCode.BadRequest, schemaRefused.Status);
            Assert.Contains("config_invalid", schemaRefused.Raw, StringComparison.Ordinal);
            Assert.Contains("CONTROL/ALTER/CREATE", schemaRefused.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(rtPw, schemaRefused.Raw, StringComparison.Ordinal);

            // 3) Object-scoped CONTROL ON OBJECT::dbo.VendorAuditEvents granted DIRECTLY to user (dp.class = 1) -> also refused.
            await ExecuteDbSqlAsync(dbCs, $"""
                REVOKE ALTER ON SCHEMA::dbo FROM {QuoteIdent(rt)};
                GRANT CONTROL ON OBJECT::dbo.VendorAuditEvents TO {QuoteIdent(rt)};
                """, ct);
            using (var rtObj = new SqlConnection(SqlLoginConnection(dbCs, rt, rtPw)))
            {
                await rtObj.OpenAsync(ct);
                var p2 = await RecoveryRuntimePrivilegePolicy.InspectAsync(rtObj, ct);
                Assert.Contains(p2.DatabasePermissions, p => string.Equals(p, "CONTROL", StringComparison.OrdinalIgnoreCase));
                Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(p2).Allowed);
            }

            var objRefused = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.SaveConnectionPath,
                new SaveRuntimeConnectionRequest(server, db, "sql", rt, rtPw, true),
                token,
                cookies);
            Assert.Equal(HttpStatusCode.BadRequest, objRefused.Status);
            Assert.Contains("CONTROL/ALTER/CREATE", objRefused.Raw, StringComparison.Ordinal);

            // 4) Revoke elevated grants and apply DBA append-only grants/DENY from scripts/sql/vendor-audit-runtime-permissions.sql:
            //    Probe still allows Runtime (DENY rows are state='D', not G/W), but real UPDATE/DELETE on audit table now fail 229.
            await ExecuteDbSqlAsync(dbCs, $"""
                REVOKE CONTROL ON OBJECT::dbo.VendorAuditEvents FROM {QuoteIdent(rt)};
                IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'VendorAuditAppendOnly' AND type = 'R')
                    EXEC(N'CREATE ROLE [VendorAuditAppendOnly] AUTHORIZATION [dbo];');
                GRANT SELECT, INSERT ON OBJECT::dbo.VendorAuditEvents TO [VendorAuditAppendOnly];
                DENY UPDATE, DELETE, ALTER ON OBJECT::dbo.VendorAuditEvents TO [VendorAuditAppendOnly];
                """, ct);
            await EnsureRoleMembershipAsync(dbCs, "VendorAuditAppendOnly", rt, ct);

            using (var rtAfterDba = new SqlConnection(SqlLoginConnection(dbCs, rt, rtPw)))
            {
                await rtAfterDba.OpenAsync(ct);
                var p3 = await RecoveryRuntimePrivilegePolicy.InspectAsync(rtAfterDba, ct);
                var verdictAfterDba = RecoveryRuntimePrivilegePolicy.Evaluate(p3);
                Assert.True(verdictAfterDba.Allowed, $"Probe refused after DBA append-only script: {verdictAfterDba.MessageFa}");

                await using (var sel = rtAfterDba.CreateCommand())
                {
                    sel.CommandText = "SELECT COUNT(*) FROM dbo.VendorAuditEvents";
                    _ = await sel.ExecuteScalarAsync(ct);
                }

                var updEx = await Assert.ThrowsAsync<SqlException>(() => ExecNonQueryAsync(
                    rtAfterDba, "UPDATE dbo.VendorAuditEvents SET [ActionCode] = [ActionCode] WHERE 1 = 0;", ct));
                Assert.Equal(229, updEx.Number);

                var delEx = await Assert.ThrowsAsync<SqlException>(() => ExecNonQueryAsync(
                    rtAfterDba, "DELETE FROM dbo.VendorAuditEvents WHERE 1 = 0;", ct));
                Assert.Equal(229, delEx.Number);
            }
        }
        finally
        {
            if (host is not null) await host.DisposeAsync();
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, db);
            await DropLoginSafeAsync(baseConnection, rt);
            TryDeleteDir(hostRoot);
        }
    }

    [Fact]
    public void SqlAvailabilityHelper_ReportsSkipOrRequiredFailureInsteadOfSilentPass_WhenSqlMissing()
    {
        // Non-SQL unit test (never skips itself): exercises the explicit pure overload on TryGetBaseConnection
        // with literal arguments so environment variables are never read or mutated in this test.
        var presentCs = "Server=127.0.0.1;Database=UnitOnlyDb;User ID=sa;Connect Timeout=1";
        Assert.True(TryGetBaseConnection(presentCs, requiredMode: true, out var presentRequired));
        Assert.Equal(presentCs, presentRequired);
        Assert.True(TryGetBaseConnection(presentCs, requiredMode: false, out var presentOptional));
        Assert.Equal(presentCs, presentOptional);

        Exception? optionalMissingOutcome = null;
        try
        {
            _ = TryGetBaseConnection("  ", requiredMode: false, out _);
        }
        catch (Exception ex)
        {
            optionalMissingOutcome = ex;
        }
        Assert.NotNull(optionalMissingOutcome);
        Assert.IsType<Xunit.Sdk.SkipException>(optionalMissingOutcome);
        Assert.True(
            optionalMissingOutcome.Message.StartsWith("$XunitDynamicSkip$", StringComparison.Ordinal),
            "Missing optional SQL must throw an xUnit dynamic-skip exception marked with $XunitDynamicSkip$.");
        Assert.Contains("FARANO_VENDOR_TEST_SQLSERVER", optionalMissingOutcome.Message, StringComparison.Ordinal);

        Exception? requiredMissingOutcome = null;
        try
        {
            _ = TryGetBaseConnection(null, requiredMode: true, out _);
        }
        catch (Exception ex)
        {
            requiredMissingOutcome = ex;
        }
        Assert.NotNull(requiredMissingOutcome);
        Assert.IsType<Xunit.Sdk.FailException>(requiredMissingOutcome);
        Assert.True(
            !requiredMissingOutcome.Message.StartsWith("$XunitDynamicSkip$", StringComparison.Ordinal),
            "Missing required SQL must fail explicitly, never throw a skip exception.");
        Assert.Contains("FARANO_VENDOR_TEST_SQLSERVER", requiredMissingOutcome.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RecoverySql_PrepareProvesSavedRuntimeIdentityBeforeGrant_RefusesUnprovenRuntimeAndAllowsSameDb()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var saBuilder = new SqlConnectionStringBuilder(baseConnection);
        var server = saBuilder.DataSource;
        var saUser = saBuilder.UserID;
        var saPassword = saBuilder.Password;

        var db = "FaranouDbIdent" + Guid.NewGuid().ToString("N")[..16];
        var rt = "FaranouRtIdent" + Guid.NewGuid().ToString("N")[..12];
        var rtPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var wrongRtPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        Assert.NotEqual(rtPw, wrongRtPw);
        var migLogin = "MigIdentLogin" + Guid.NewGuid().ToString("N")[..14];
        var migPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var hostRoot = NewTempDir("sql-prepare-db-identity");
        SqlHttpHost? host = null;
        try
        {
            await CreateDatabaseAsync(baseConnection, db, ct);
            await CreateLoginAsync(baseConnection, rt, rtPw, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, db), rt, ["db_datareader", "db_datawriter"], ct);
            // Like a real hardened Runtime identity: DENY VIEW ANY DATABASE on the saved Runtime login.
            await ExecuteDbSqlAsync(MasterConnection(baseConnection), "DENY VIEW ANY DATABASE TO " + QuoteIdent(rt) + ";", ct);
            Assert.False(await CanConnectWithPasswordAsync(baseConnection, db, rt, wrongRtPw, ct));
            Assert.True(await CanConnectWithPasswordAsync(baseConnection, db, rt, rtPw, ct));

            host = CreateHttpHost(hostRoot, ConnectionFor(baseConnection, db));
            var store = host.Factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            // Saved Runtime has matching CS target strings (server + db) but credentials that cannot open db on SQL!
            // Store Save does not connect to SQL; old Prepare only compared CS names and ran EnsureAsync on DBA setup CS.
            var badRtCs = new SqlConnectionStringBuilder(BuildRuntimeCs(server, db, rt, wrongRtPw))
            {
                ConnectTimeout = 10,
                Pooling = false
            }.ConnectionString;
            var revBad = await store.SaveRuntimeConnectionAsync(badRtCs, null, ct);
            var beforeRefusalBytes = await File.ReadAllBytesAsync(
                Path.Combine(hostRoot, "store", DatabaseRecoveryStore.ProtectedFileName), ct);

            using var client = host.Factory.CreateClient(ClientOptions());
            var (token, cookies) = await GetTokensAsync(client);

            // bodyDb uses different letter casing from saved InitialCatalog so case-insensitive TargetsSameDatabase passes.
            var bodyDb = db.ToUpperInvariant();
            Assert.True(DatabaseRecoveryStore.TargetsSameDatabase(
                badRtCs, new SqlConnectionStringBuilder { DataSource = server, InitialCatalog = bodyDb }.ConnectionString));

            var refused = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, bodyDb, saUser, saPassword, false, migLogin, migPw, true, ExpectedRevision: revBad),
                token,
                cookies);
            Assert.Equal(HttpStatusCode.BadRequest, refused.Status);
            using (var doc = JsonDocument.Parse(refused.Raw))
            {
                Assert.Equal("config_invalid", doc.RootElement.GetProperty("errorCode").GetString());
                var msg = doc.RootElement.GetProperty("userMessage").GetString()!;
                Assert.Contains("service_broker_guid", msg, StringComparison.Ordinal);
                Assert.Contains("هیچ تغییر یا DDL در SQL اجرا نشد", msg, StringComparison.Ordinal);
            }
            Assert.DoesNotContain(migPw, refused.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(wrongRtPw, refused.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(saPassword, refused.Raw, StringComparison.Ordinal);

            // Zero SQL side effects: login never created, store .dat bytes and revision untouched.
            Assert.Equal(0, await ServerPrincipalCountAsync(baseConnection, migLogin, ct));
            Assert.Equal(beforeRefusalBytes, await File.ReadAllBytesAsync(
                Path.Combine(hostRoot, "store", DatabaseRecoveryStore.ProtectedFileName), ct));
            var afterRefusal = await store.LoadAsync(ct);
            Assert.NotNull(afterRefusal);
            Assert.Null(afterRefusal!.MigrationConnection);
            Assert.Equal(revBad, DatabaseRecoveryStore.GetRevision(afterRefusal));

            // Positive control: valid saved Runtime on the same real database (even with case-varied request Database name)
            // has the same service_broker_guid as the DBA target DB -> Prepare succeeds normally (2nd and last mutate POST).
            var goodRtCs = BuildRuntimeCs(server, db, rt, rtPw);
            var revGood = await store.SaveRuntimeConnectionAsync(goodRtCs, null, ct);
            var prepared = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, bodyDb, saUser, saPassword, false, migLogin, migPw, true, ExpectedRevision: revGood),
                token,
                cookies);
            Assert.True(prepared.Status == HttpStatusCode.OK, $"Prepare failed on matching real DB: {(int)prepared.Status} {prepared.Raw}");
            var afterPrepare = await store.LoadAsync(ct);
            Assert.NotNull(afterPrepare?.MigrationConnection);
            var migBuilder = new SqlConnectionStringBuilder(afterPrepare!.MigrationConnection!) { Pooling = false };
            Assert.True(string.Equals(migLogin, migBuilder.UserID, StringComparison.OrdinalIgnoreCase));
            Assert.True(string.Equals(db, migBuilder.InitialCatalog, StringComparison.OrdinalIgnoreCase));
            Assert.False(migBuilder.IntegratedSecurity);
            Assert.True(await DenyViewAnyDatabaseCountAsync(baseConnection, migLogin, ct) >= 1);
            Assert.True(await DbUserCountAsync(baseConnection, db, migLogin, ct) >= 1);
        }
        finally
        {
            if (host is not null) await host.DisposeAsync();
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, db);
            await DropLoginSafeAsync(baseConnection, rt);
            await DropLoginSafeAsync(baseConnection, migLogin);
            TryDeleteDir(hostRoot);
        }
    }

    [Fact]
    public async Task RecoverySql_ApplyPostReloadFailure_NullsRestartTargetFieldsAndKeepsReviewedDbOutcome()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var saBuilder = new SqlConnectionStringBuilder(baseConnection);
        var server = saBuilder.DataSource;
        var saUser = saBuilder.UserID;
        var saPassword = saBuilder.Password;

        var dbA = "FaranouDbRf" + Guid.NewGuid().ToString("N")[..20];
        var rt = "FaranouRtRf" + Guid.NewGuid().ToString("N")[..12];
        var rtPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var migLogin = "MigApplyRf" + Guid.NewGuid().ToString("N")[..14];
        var migPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var storeRoot = NewTempDir("sql-apply-reload-fail");
        var control = new MigrationSaveFaultControl();
        SqlHttpHost? host = null;
        try
        {
            await CreateDatabaseAsync(baseConnection, dbA, ct);
            await MigrateToBaselineAsync(ConnectionFor(baseConnection, dbA), ct);
            var baselineHistoryCount = await MigrationHistoryCountAsync(baseConnection, dbA, ct);
            Assert.True(baselineHistoryCount > 0);

            await CreateLoginAsync(baseConnection, rt, rtPw, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, dbA), rt, ["db_datareader", "db_datawriter"], ct);

            host = CreateHttpHost(storeRoot, ConnectionFor(baseConnection, dbA), configureTestServices: services =>
            {
                services.RemoveAll<IDatabaseRecoveryStore>();
                services.AddSingleton<IDatabaseRecoveryStore>(sp => new FaultInjectionStore(sp, control));
            });
            var store = host.Factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            var revRuntime = await store.SaveRuntimeConnectionAsync(BuildRuntimeCs(server, dbA, rt, rtPw), null, ct);
            using var client = host.Factory.CreateClient(ClientOptions());
            var (token, cookies) = await GetTokensAsync(client);

            // Prepare (mutate POST 1 of 2) saves the DDL-capable migration credential on dbA.
            var prep = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, dbA, saUser, saPassword, false, migLogin, migPw, true, ExpectedRevision: revRuntime),
                token,
                cookies);
            Assert.True(prep.Status == HttpStatusCode.OK, $"Prepare failed: {(int)prep.Status} {prep.Raw}");
            var afterPrep = await store.LoadAsync(ct);
            Assert.NotNull(afterPrep?.MigrationConnection);
            var revisionBeforeApply = DatabaseRecoveryStore.GetRevision(afterPrep!);

            // Fail ONLY post-Apply store.LoadAsync (hook runs after SQL Apply, right before post-Apply reload).
            var hookCalls = 0;
            DatabaseRecoveryEndpoints.AfterPreLoginApplyBeforeStoreReloadForTests = _ =>
            {
                Interlocked.Increment(ref hookCalls);
                control.FailLoad = true;
                return Task.CompletedTask;
            };

            (HttpStatusCode Status, string Raw) apply;
            try
            {
                apply = await PostJsonAsync(
                    client,
                    DatabaseRecoveryEndpoints.ApplyMigrationsPath,
                    new ApplyMigrationsRequest(true, BackupAcknowledged: true, ExpectedRevision: revisionBeforeApply, Server: server, Database: dbA),
                    token,
                    cookies);
            }
            finally
            {
                DatabaseRecoveryEndpoints.AfterPreLoginApplyBeforeStoreReloadForTests = null;
                control.FailLoad = false;
            }

            Assert.True(apply.Status == HttpStatusCode.OK, $"Apply failed: {(int)apply.Status} {apply.Raw}");
            Assert.Equal(1, Volatile.Read(ref hookCalls));
            var dto = JsonSerializer.Deserialize<ApplyMigrationsResponse>(apply.Raw, JsonOptions)!;
            Assert.Equal(VendorSchemaApplyOutcome.Applied.ToString(), dto.Outcome);
            Assert.Contains(SafeAfterBaseline1, dto.Migrations);
            Assert.Null(dto.ErrorCode);
            Assert.False(dto.RestartTargetUnchanged);
            Assert.Null(dto.CurrentRevision);
            Assert.Null(dto.RestartTargetServer);
            Assert.Null(dto.RestartTargetDatabase);
            Assert.Contains(dbA, dto.Message, StringComparison.Ordinal);
            Assert.Contains("مقصد فعلی ذخیره‌شده", dto.Message, StringComparison.Ordinal);
            Assert.Contains("قابل اثبات نیست", dto.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(migPw, apply.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(saPassword, apply.Raw, StringComparison.Ordinal);

            // SQL DDL did run on reviewed dbA, while store itself was NOT mutated during the failure window.
            Assert.True(await MigrationHistoryCountAsync(baseConnection, dbA, ct) > baselineHistoryCount);
            var storedNow = await store.LoadAsync(ct);
            Assert.NotNull(storedNow?.RuntimeConnection);
            Assert.Equal(revisionBeforeApply, DatabaseRecoveryStore.GetRevision(storedNow!));
            Assert.Equal(dbA, new SqlConnectionStringBuilder(storedNow!.RuntimeConnection!).InitialCatalog);
        }
        finally
        {
            DatabaseRecoveryEndpoints.AfterPreLoginApplyBeforeStoreReloadForTests = null;
            control.FailLoad = false;
            if (host is not null) await host.DisposeAsync();
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, dbA);
            await DropLoginSafeAsync(baseConnection, rt);
            await DropLoginSafeAsync(baseConnection, migLogin);
            TryDeleteDir(storeRoot);
        }
    }

    [Fact]
    public async Task RecoverySql_PreparePostSqlNonStoreSaveFailureReturnsReconciliationAndAudit()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var saBuilder = new SqlConnectionStringBuilder(baseConnection);
        var server = saBuilder.DataSource;
        var saUser = saBuilder.UserID;
        var saPassword = saBuilder.Password;

        var db = "FaranouDbRec" + Guid.NewGuid().ToString("N")[..20];
        var rt = "FaranouRtRec" + Guid.NewGuid().ToString("N")[..12];
        var migLogin = "FaranouMigRec" + Guid.NewGuid().ToString("N")[..12];
        var rtPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var migPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var storeRoot = NewTempDir("sql-prep-postsql-rec");
        var control = new MigrationSaveFaultControl();
        SqlHttpHost? host = null;
        try
        {
            await CreateDatabaseAsync(baseConnection, db, ct);
            await MigrateToBaselineAsync(ConnectionFor(baseConnection, db), ct);
            await CreateLoginAsync(baseConnection, rt, rtPw, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, db), rt, ["db_datareader", "db_datawriter"], ct);

            host = CreateHttpHost(storeRoot, ConnectionFor(baseConnection, db), configureTestServices: services =>
            {
                services.RemoveAll<IDatabaseRecoveryStore>();
                services.AddSingleton<IDatabaseRecoveryStore>(sp => new FaultInjectionStore(sp, control));
            });
            var store = host.Factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            var revRuntime = await store.SaveRuntimeConnectionAsync(BuildRuntimeCs(server, db, rt, rtPw), null, ct);
            using var client = host.Factory.CreateClient(ClientOptions());
            var (token, cookies) = await GetTokensAsync(client);

            // Fail SaveMigrationConnectionAsync with a NON-store exception (InvalidOperationException) AFTER EnsureAsync
            // and EnsureDenyViewAnyDatabaseAsync succeeded (sqlIdentityEnsured == true). Only 1 mutate POST used.
            control.FailMigrationSaveNonStore = true;
            var failed = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, db, saUser, saPassword, false, migLogin, migPw, true, ExpectedRevision: revRuntime),
                token,
                cookies);

            Assert.NotEqual(HttpStatusCode.OK, failed.Status);
            Assert.Contains("Reconciliation", failed.Raw, StringComparison.Ordinal);
            Assert.Contains("database-status", failed.Raw, StringComparison.Ordinal);
            Assert.Contains(db, failed.Raw, StringComparison.Ordinal);
            Assert.Contains(server, failed.Raw, StringComparison.Ordinal);
            Assert.Contains(migLogin, failed.Raw, StringComparison.Ordinal);
            Assert.Contains("پروندهٔ .audit", failed.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(migPw, failed.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(saPassword, failed.Raw, StringComparison.Ordinal);

            // SQL side effects exist, but encrypted store did NOT commit the new Migration credential:
            Assert.Equal(1, await ServerPrincipalCountAsync(baseConnection, migLogin, ct));
            Assert.True(await DenyViewAnyDatabaseCountAsync(baseConnection, migLogin, ct) >= 1);
            var after = await store.LoadAsync(ct);
            Assert.NotNull(after);
            Assert.Equal(revRuntime, DatabaseRecoveryStore.GetRevision(after!));
            Assert.Null(after!.MigrationConnection);

            var localAuditPath = Path.Combine(storeRoot, "store", DatabaseRecoveryStore.LocalAuditFileName);
            Assert.True(File.Exists(localAuditPath));
            var localAuditText = await File.ReadAllTextAsync(localAuditPath, ct);
            Assert.Contains("sql-done-store-save-failed-reconcile-needed", localAuditText, StringComparison.Ordinal);
            Assert.Contains("prepare-migration-identity", localAuditText, StringComparison.Ordinal);
            Assert.DoesNotContain(migPw, localAuditText, StringComparison.Ordinal);
        }
        finally
        {
            control.FailMigrationSaveNonStore = false;
            if (host is not null) await host.DisposeAsync();
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, db);
            await DropLoginSafeAsync(baseConnection, rt);
            await DropLoginSafeAsync(baseConnection, migLogin);
            TryDeleteDir(storeRoot);
        }
    }

    [Fact]
    public async Task RecoverySql_ApplyMissingStoreAfterReloadLeavesRestartTargetsNull()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var saBuilder = new SqlConnectionStringBuilder(baseConnection);
        var server = saBuilder.DataSource;
        var saUser = saBuilder.UserID;
        var saPassword = saBuilder.Password;

        var dbA = "FaranouDbMis" + Guid.NewGuid().ToString("N")[..20];
        var rt = "FaranouRtMis" + Guid.NewGuid().ToString("N")[..12];
        var rtPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var migLogin = "MigApplyMis" + Guid.NewGuid().ToString("N")[..14];
        var migPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var storeRoot = NewTempDir("sql-apply-missing-store");
        SqlHttpHost? host = null;
        try
        {
            await CreateDatabaseAsync(baseConnection, dbA, ct);
            await MigrateToBaselineAsync(ConnectionFor(baseConnection, dbA), ct);
            var baselineHistoryCount = await MigrationHistoryCountAsync(baseConnection, dbA, ct);
            Assert.True(baselineHistoryCount > 0);

            await CreateLoginAsync(baseConnection, rt, rtPw, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, dbA), rt, ["db_datareader", "db_datawriter"], ct);

            host = CreateHttpHost(storeRoot, ConnectionFor(baseConnection, dbA));
            var store = host.Factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            var revRuntime = await store.SaveRuntimeConnectionAsync(BuildRuntimeCs(server, dbA, rt, rtPw), null, ct);
            using var client = host.Factory.CreateClient(ClientOptions());
            var (token, cookies) = await GetTokensAsync(client);

            // Mutate POST 1 of 3 (PermitLimit = 3 per minute): save Migration credential.
            var prep = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, dbA, saUser, saPassword, false, migLogin, migPw, true, ExpectedRevision: revRuntime),
                token,
                cookies);
            Assert.True(prep.Status == HttpStatusCode.OK, $"Prepare failed: {(int)prep.Status} {prep.Raw}");
            var afterPrep = await store.LoadAsync(ct);
            Assert.NotNull(afterPrep?.MigrationConnection);
            var revisionBeforeApply = DatabaseRecoveryStore.GetRevision(afterPrep!);

            // Simulate the protected store envelope disappearing after SQL Apply succeeded so LoadAsync returns null
            // (FileNotFoundException path in ReadEnvelopeCoreAsync) rather than throwing:
            var datPath = Path.Combine(storeRoot, "store", DatabaseRecoveryStore.ProtectedFileName);
            var hookCalls = 0;
            DatabaseRecoveryEndpoints.AfterPreLoginApplyBeforeStoreReloadForTests = _ =>
            {
                hookCalls++;
                File.Delete(datPath);
                return Task.CompletedTask;
            };

            (HttpStatusCode Status, string Raw) apply;
            try
            {
                apply = await PostJsonAsync(
                    client,
                    DatabaseRecoveryEndpoints.ApplyMigrationsPath,
                    new ApplyMigrationsRequest(true, BackupAcknowledged: true, ExpectedRevision: revisionBeforeApply, Server: server, Database: dbA),
                    token,
                    cookies);
            }
            finally
            {
                DatabaseRecoveryEndpoints.AfterPreLoginApplyBeforeStoreReloadForTests = null;
            }

            Assert.Equal(HttpStatusCode.OK, apply.Status);
            Assert.Equal(1, hookCalls);
            var dto = JsonSerializer.Deserialize<ApplyMigrationsResponse>(apply.Raw, JsonOptions)!;
            Assert.Equal(VendorSchemaApplyOutcome.Applied.ToString(), dto.Outcome);
            Assert.Contains(SafeAfterBaseline1, dto.Migrations);
            Assert.Null(dto.ErrorCode);
            Assert.False(dto.RestartTargetUnchanged);
            Assert.Null(dto.RestartTargetServer);
            Assert.Null(dto.RestartTargetDatabase);
            Assert.Null(dto.CurrentRevision);
            Assert.Contains(dbA, dto.Message, StringComparison.Ordinal);
            Assert.True(dto.Message.Contains("هیچ اتصال Runtime", StringComparison.Ordinal), "expected missing-Runtime message, not changed-target claim");
            Assert.DoesNotContain(migPw, apply.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(saPassword, apply.Raw, StringComparison.Ordinal);

            var historyAfterApply1 = await MigrationHistoryCountAsync(baseConnection, dbA, ct);
            Assert.True(historyAfterApply1 > baselineHistoryCount);
            Assert.Null(await store.LoadAsync(ct));

            using (var statusResp = await client.GetAsync(DatabaseRecoveryEndpoints.StatusPath, ct))
            {
                Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
                using var statusJson = JsonDocument.Parse(await statusResp.Content.ReadAsStringAsync(ct));
                Assert.False(statusJson.RootElement.GetProperty("hasSavedConnection").GetBoolean());
            }

            // Mutate POST 3 of 3: Apply again without saved Runtime/Migration in store must refuse with zero new DDL.
            var apply2 = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.ApplyMigrationsPath,
                new ApplyMigrationsRequest(true, BackupAcknowledged: true, ExpectedRevision: revisionBeforeApply, Server: server, Database: dbA),
                token,
                cookies);
            Assert.Equal(HttpStatusCode.BadRequest, apply2.Status);
            Assert.Equal(historyAfterApply1, await MigrationHistoryCountAsync(baseConnection, dbA, ct));
        }
        finally
        {
            DatabaseRecoveryEndpoints.AfterPreLoginApplyBeforeStoreReloadForTests = null;
            if (host is not null) await host.DisposeAsync();
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, dbA);
            await DropLoginSafeAsync(baseConnection, rt);
            await DropLoginSafeAsync(baseConnection, migLogin);
            TryDeleteDir(storeRoot);
        }
    }

    [Fact]
    public async Task RecoverySql_RuntimePrivilegeProbeRefusesSchemaAndObjectOwnership()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;

        var db = "FaranouDbOwn" + Guid.NewGuid().ToString("N")[..20];
        var rt = "FaranouRtOwn" + Guid.NewGuid().ToString("N")[..12];
        var rtPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        try
        {
            await CreateDatabaseAsync(baseConnection, db, ct);
            await MigrateToBaselineAsync(ConnectionFor(baseConnection, db), ct);
            await CreateLoginAsync(baseConnection, rt, rtPw, ct);
            var dbCs = ConnectionFor(baseConnection, db);
            await AddDbUserWithRolesAsync(dbCs, rt, ["db_datareader", "db_datawriter"], ct);

            // 0) Positive control: plain reader/writer Runtime on clean Vendor DB is allowed.
            using (var cleanConn = new SqlConnection(SqlLoginConnection(dbCs, rt, rtPw)))
            {
                await cleanConn.OpenAsync(ct);
                var cleanProbe = await RecoveryRuntimePrivilegePolicy.InspectAsync(cleanConn, ct);
                Assert.True(RecoveryRuntimePrivilegePolicy.Evaluate(cleanProbe).Allowed);
            }

            // 1) Direct schema ownership by Runtime user (no db_owner/ddladmin/CONTROL grants):
            await ExecuteDbSqlAsync(dbCs, $"CREATE SCHEMA [schOwnDirect] AUTHORIZATION {QuoteIdent(rt)};", ct);
            using (var c1 = new SqlConnection(SqlLoginConnection(dbCs, rt, rtPw)))
            {
                await c1.OpenAsync(ct);
                var p1 = await RecoveryRuntimePrivilegePolicy.InspectAsync(c1, ct);
                Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(p1).Allowed);
            }
            await ExecuteDbSqlAsync(dbCs, "DROP SCHEMA [schOwnDirect];", ct);

            // 2) Schema owned by a custom database role of which Runtime is a member:
            await EnsureRoleMembershipAsync(dbCs, "roleOwnProbe", rt, ct);
            await ExecuteDbSqlAsync(dbCs, "CREATE SCHEMA [schOwnRole] AUTHORIZATION [roleOwnProbe];", ct);
            using (var c2 = new SqlConnection(SqlLoginConnection(dbCs, rt, rtPw)))
            {
                await c2.OpenAsync(ct);
                var p2 = await RecoveryRuntimePrivilegePolicy.InspectAsync(c2, ct);
                Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(p2).Allowed);
            }
            await ExecuteDbSqlAsync(dbCs, "DROP SCHEMA [schOwnRole];", ct);

            // 3) Explicit object ownership override (sys.objects.principal_id = Runtime principal) on a dbo-schema table:
            await ExecuteDbSqlAsync(dbCs, $"CREATE TABLE dbo.OwnProbeTable (id int NOT NULL); ALTER AUTHORIZATION ON OBJECT::dbo.OwnProbeTable TO {QuoteIdent(rt)};", ct);
            using (var c3 = new SqlConnection(SqlLoginConnection(dbCs, rt, rtPw)))
            {
                await c3.OpenAsync(ct);
                var p3 = await RecoveryRuntimePrivilegePolicy.InspectAsync(c3, ct);
                Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(p3).Allowed);
            }
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, db);
            await DropLoginSafeAsync(baseConnection, rt);
        }
    }

    [Fact]
    public async Task RecoverySql_RuntimePrivilegeProbeRefusesDatabasePrincipalImpersonate()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;

        var db = "FaranouDbImp" + Guid.NewGuid().ToString("N")[..20];
        var rt = "FaranouRtImp" + Guid.NewGuid().ToString("N")[..12];
        var rtPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        try
        {
            await CreateDatabaseAsync(baseConnection, db, ct);
            await MigrateToBaselineAsync(ConnectionFor(baseConnection, db), ct);
            await CreateLoginAsync(baseConnection, rt, rtPw, ct);
            var dbCs = ConnectionFor(baseConnection, db);
            await AddDbUserWithRolesAsync(dbCs, rt, ["db_datareader", "db_datawriter"], ct);

            using (var cleanConn = new SqlConnection(SqlLoginConnection(dbCs, rt, rtPw)))
            {
                await cleanConn.OpenAsync(ct);
                var cleanProbe = await RecoveryRuntimePrivilegePolicy.InspectAsync(cleanConn, ct);
                Assert.True(RecoveryRuntimePrivilegePolicy.Evaluate(cleanProbe).Allowed);
            }

            // 1) GRANT IMPERSONATE ON USER:: to rt directly (sys.database_permissions class = 4):
            await ExecuteDbSqlAsync(dbCs, $"CREATE USER [ddlImpTarget] WITHOUT LOGIN; ALTER ROLE [db_ddladmin] ADD MEMBER [ddlImpTarget]; GRANT IMPERSONATE ON USER::[ddlImpTarget] TO {QuoteIdent(rt)};", ct);
            using (var c1 = new SqlConnection(SqlLoginConnection(dbCs, rt, rtPw)))
            {
                await c1.OpenAsync(ct);
                var p1 = await RecoveryRuntimePrivilegePolicy.InspectAsync(c1, ct);
                Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(p1).Allowed);
            }

            // 2) IMPERSONATE granted to a database role of which rt is a member:
            await ExecuteDbSqlAsync(dbCs, $"REVOKE IMPERSONATE ON USER::[ddlImpTarget] FROM {QuoteIdent(rt)};", ct);
            await EnsureRoleMembershipAsync(dbCs, "roleImpProbe", rt, ct);
            await ExecuteDbSqlAsync(dbCs, "GRANT IMPERSONATE ON USER::[ddlImpTarget] TO [roleImpProbe];", ct);
            using (var c2 = new SqlConnection(SqlLoginConnection(dbCs, rt, rtPw)))
            {
                await c2.OpenAsync(ct);
                var p2 = await RecoveryRuntimePrivilegePolicy.InspectAsync(c2, ct);
                Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(p2).Allowed);
            }
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, db);
            await DropLoginSafeAsync(baseConnection, rt);
        }
    }

    [Fact]
    public async Task RecoverySql_ExplicitMigrationPasswordBoundToDataSourceFreshLogin()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var saBuilder = new SqlConnectionStringBuilder(baseConnection);
        var server = saBuilder.DataSource;
        var saUser = saBuilder.UserID;
        var saPassword = saBuilder.Password;

        var db = "FaranouDbDs" + Guid.NewGuid().ToString("N")[..20];
        var sameDsLogin = "MigSameDs" + Guid.NewGuid().ToString("N")[..12];
        var diffDsLogin = "MigDiffDs" + Guid.NewGuid().ToString("N")[..12];
        var sameDsPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var diffDsPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        try
        {
            await CreateDatabaseAsync(baseConnection, db, ct);
            var setupMaster = RecoveryConnectionStrings.BuildSetupMaster(server, false, saUser, saPassword);
            var setupDs = setupMaster.DataSource;
            var diffDs = setupDs.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase) ? "localhost" : "127.0.0.1";
            Assert.False(string.Equals(setupDs, diffDs, StringComparison.OrdinalIgnoreCase));

            // Positive control: explicit VendorMigrationDb on the SAME DataSource supplies the password for a fresh login.
            var explicitSameDs = new SqlConnectionStringBuilder
            {
                DataSource = setupDs,
                InitialCatalog = db,
                IntegratedSecurity = false,
                UserID = sameDsLogin,
                Password = sameDsPw,
                Encrypt = true,
                TrustServerCertificate = true,
                Pooling = false
            }.ConnectionString;
            var sameResult = await VendorDevelopmentMigrationIdentity.EnsureAsync(
                setupMaster, db, sameDsLogin, null, ct, savedConnectionString: null, explicitMigrationConnectionString: explicitSameDs);
            Assert.False(sameResult.UsesIntegratedSecurity);
            Assert.True(await CanConnectWithPasswordAsync(baseConnection, "master", sameDsLogin, sameDsPw, ct));

            // Threat case: explicit VendorMigrationDb points to a DIFFERENT DataSource string and shares only the login name.
            // Its password must NEVER be assigned to a fresh login created on setupBuilder's SQL Server, and no login is created.
            var explicitDiffDs = new SqlConnectionStringBuilder
            {
                DataSource = diffDs,
                InitialCatalog = db,
                IntegratedSecurity = false,
                UserID = diffDsLogin,
                Password = diffDsPw,
                Encrypt = true,
                TrustServerCertificate = true,
                Pooling = false
            }.ConnectionString;
            var refusedDiffDs = false;
            try
            {
                await VendorDevelopmentMigrationIdentity.EnsureAsync(
                    setupMaster, db, diffDsLogin, null, ct, savedConnectionString: null, explicitMigrationConnectionString: explicitDiffDs);
            }
            catch (VendorMigrationIdentityException)
            {
                refusedDiffDs = true;
            }

            Assert.True(refusedDiffDs);
            Assert.Equal(0, await ServerPrincipalCountAsync(baseConnection, diffDsLogin, ct));
            Assert.False(await CanConnectWithPasswordAsync(baseConnection, "master", diffDsLogin, diffDsPw, ct));
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, db);
            await DropLoginSafeAsync(baseConnection, sameDsLogin);
            await DropLoginSafeAsync(baseConnection, diffDsLogin);
        }
    }

    [Fact]
    public async Task RecoverySql_ExclusivityRequiresPrincipalVisibility_BeforeZeroCountIsTrusted()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;

        var dbA = "FaranouExclA" + Guid.NewGuid().ToString("N")[..18];
        var dbB = "FaranouExclB" + Guid.NewGuid().ToString("N")[..18];
        var mgrLogin = "ExclMgr_" + Guid.NewGuid().ToString("N")[..16];
        var mgrPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var sharedLogin = "SharedExcl_" + Guid.NewGuid().ToString("N")[..16];
        var sharedPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();

        var saMasterBuilder = new SqlConnectionStringBuilder(MasterConnection(baseConnection)) { Pooling = false };
        var mgrMasterBuilder = new SqlConnectionStringBuilder(MasterConnection(baseConnection))
        {
            IntegratedSecurity = false,
            UserID = mgrLogin,
            Password = mgrPw,
            Pooling = false
        };

        var preexistingOtherDbs = new List<string>();
        try
        {
            await CreateDatabaseAsync(baseConnection, dbA, ct);
            await CreateDatabaseAsync(baseConnection, dbB, ct);
            await CreateLoginAsync(baseConnection, mgrLogin, mgrPw, ct);
            await CreateLoginAsync(baseConnection, sharedLogin, sharedPw, ct);

            // Non-sysadmin mgrLogin with VIEW ANY DATABASE (server scope) and a public-only user in EVERY online
            // non-target user DB that exists at setup time (CONNECT access everywhere so old code can query without
            // 916, but lacking ALTER ANY USER and database VIEW DEFINITION in every non-target DB).
            await ExecuteDbSqlAsync(MasterConnection(baseConnection), "GRANT VIEW ANY DATABASE TO " + QuoteIdent(mgrLogin) + ";", ct);
            await using (var listConn = new SqlConnection(MasterConnection(baseConnection)))
            {
                await listConn.OpenAsync(ct);
                await using var listCmd = listConn.CreateCommand();
                listCmd.CommandText = "SELECT d.name FROM sys.databases d WHERE d.database_id > 4 AND d.state = 0 AND d.database_id <> DB_ID(@targetDb) ORDER BY d.database_id";
                listCmd.Parameters.Add(new SqlParameter("@targetDb", SqlDbType.NVarChar, 128) { Value = dbA });
                await using var reader = await listCmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    preexistingOtherDbs.Add(reader.GetString(0));
                }
            }
            Assert.Contains(dbB, preexistingOtherDbs);
            foreach (var otherDb in preexistingOtherDbs)
            {
                await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, otherDb), mgrLogin, Array.Empty<string>(), ct);
            }

            // Let mgrLogin resolve sharedLogin's server login SID (server-level LOGIN visibility is NOT database user visibility).
            await ExecuteDbSqlAsync(
                MasterConnection(baseConnection),
                "GRANT VIEW DEFINITION ON LOGIN::" + QuoteIdent(sharedLogin) + " TO " + QuoteIdent(mgrLogin) + ";",
                ct);

            // sharedLogin is mapped ONLY in target dbA right now (and must NOT prevent exclusivity when target excluded).
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, dbA), sharedLogin, Array.Empty<string>(), ct);
            Assert.Equal(1, await DbUserCountAsync(baseConnection, dbA, sharedLogin, ct));
            Assert.True(await VendorDevelopmentMigrationIdentity.IsLoginExclusiveToTargetDatabaseAsync(
                saMasterBuilder, dbA, sharedLogin, ct));

            // Map sharedLogin into dbB too: sysadmin control sees it and refuses; mgrLogin cannot see its row in dbB.
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, dbB), sharedLogin, Array.Empty<string>(), ct);
            Assert.Equal(1, await DbUserCountAsync(baseConnection, dbB, sharedLogin, ct));
            Assert.False(await VendorDevelopmentMigrationIdentity.IsLoginExclusiveToTargetDatabaseAsync(
                saMasterBuilder, dbA, sharedLogin, ct));

            var premiseWithMapping = await ReadMgrDbPrincipalPremiseAsync(baseConnection, dbB, mgrLogin, mgrPw, sharedLogin, ct);
            Assert.Equal(1, premiseWithMapping.SidResolved);
            Assert.Equal(0, premiseWithMapping.Sysadmin);
            Assert.Equal(0, premiseWithMapping.AlterAnyUser);
            Assert.Equal(0, premiseWithMapping.ViewDefinition);
            Assert.Equal(0L, premiseWithMapping.VisibleCount); // Hidden row proves zero-count is NOT proof of exclusivity!

            Assert.False(await VendorDevelopmentMigrationIdentity.IsLoginExclusiveToTargetDatabaseAsync(
                mgrMasterBuilder, dbA, sharedLogin, ct));

            // Remove dbB mapping: raw count is genuinely 0 for everyone, sa sees exclusive, yet mgrLogin STILL fails closed
            // because principal visibility is unproven in dbB and other non-target online user DBs.
            await ExecuteDbSqlAsync(ConnectionFor(baseConnection, dbB), "DROP USER " + QuoteIdent(sharedLogin) + ";", ct);
            Assert.Equal(0, await DbUserCountAsync(baseConnection, dbB, sharedLogin, ct));
            var premiseWithoutMapping = await ReadMgrDbPrincipalPremiseAsync(baseConnection, dbB, mgrLogin, mgrPw, sharedLogin, ct);
            Assert.Equal(0, premiseWithoutMapping.AlterAnyUser);
            Assert.Equal(0L, premiseWithoutMapping.VisibleCount);
            Assert.True(await VendorDevelopmentMigrationIdentity.IsLoginExclusiveToTargetDatabaseAsync(
                saMasterBuilder, dbA, sharedLogin, ct));
            Assert.False(await VendorDevelopmentMigrationIdentity.IsLoginExclusiveToTargetDatabaseAsync(
                mgrMasterBuilder, dbA, sharedLogin, ct));

            // Master enumeration gate (VIEW ANY DATABASE) is still retained.
            await ExecuteDbSqlAsync(MasterConnection(baseConnection), "DENY VIEW ANY DATABASE TO " + QuoteIdent(mgrLogin) + ";", ct);
            Assert.False(await VendorDevelopmentMigrationIdentity.IsLoginExclusiveToTargetDatabaseAsync(
                mgrMasterBuilder, dbA, sharedLogin, ct));
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, dbA);
            await DropDatabaseSafeAsync(baseConnection, dbB);
            foreach (var otherDb in preexistingOtherDbs)
            {
                if (!string.Equals(otherDb, dbB, StringComparison.Ordinal))
                {
                    await DropDbUserSafeAsync(baseConnection, otherDb, mgrLogin);
                }
            }
            SqlConnection.ClearAllPools();
            await DropLoginSafeAsync(baseConnection, mgrLogin);
            await DropLoginSafeAsync(baseConnection, sharedLogin);
        }
    }

    private static async Task<(int SidResolved, int Sysadmin, int AlterAnyUser, int ViewDefinition, long VisibleCount)> ReadMgrDbPrincipalPremiseAsync(
        string baseConnection, string databaseName, string mgrLogin, string mgrPw, string sharedLogin, CancellationToken ct)
    {
        var cs = new SqlConnectionStringBuilder(ConnectionFor(baseConnection, databaseName))
        {
            IntegratedSecurity = false,
            UserID = mgrLogin,
            Password = mgrPw,
            Pooling = false
        }.ConnectionString;
        await using var connection = new SqlConnection(cs);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 30;
        command.CommandText = """
            DECLARE @sid varbinary(85) = (SELECT sid FROM sys.server_principals WHERE name = @login AND type = 'S');
            SELECT
                CASE WHEN @sid IS NULL THEN -1 ELSE 1 END,
                CONVERT(int, IS_SRVROLEMEMBER('sysadmin')),
                ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'ALTER ANY USER'), -1),
                ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DEFINITION'), -1),
                CASE WHEN @sid IS NULL THEN CAST(-1 AS bigint)
                     ELSE (SELECT COUNT_BIG(*) FROM sys.database_principals WHERE sid = @sid) END;
            """;
        command.Parameters.Add(new SqlParameter("@login", SqlDbType.NVarChar, 128) { Value = sharedLogin });
        await using var reader = await command.ExecuteReaderAsync(ct);
        Assert.True(await reader.ReadAsync(ct));
        return (
            Convert.ToInt32(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToInt32(reader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToInt32(reader.GetValue(2), System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToInt32(reader.GetValue(3), System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToInt64(reader.GetValue(4), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task RecoverySql_PrepareRefusesEffectiveExplicitRuntimeLoginDifferentFromSavedRuntime_AndAllowsSeparateLogin()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var saBuilder = new SqlConnectionStringBuilder(baseConnection);
        var server = saBuilder.DataSource;
        var saUser = saBuilder.UserID;
        var saPassword = saBuilder.Password;

        var db = "FaranouEffRtDb" + Guid.NewGuid().ToString("N")[..19];
        var rtSaved = "FaranouRtSaved" + Guid.NewGuid().ToString("N")[..10];
        var rtExplicit = "FaranouRtEffX" + Guid.NewGuid().ToString("N")[..10];
        var migOkLogin = "FaranouMigSep" + Guid.NewGuid().ToString("N")[..10];
        var rtSavedPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var rtExplicitPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var migOkPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var storeRoot = NewTempDir("sql-effective-rt");
        SqlHttpHost? host = null;
        try
        {
            await CreateDatabaseAsync(baseConnection, db, ct);
            await MigrateToBaselineAsync(ConnectionFor(baseConnection, db), ct);
            await CreateLoginAsync(baseConnection, rtSaved, rtSavedPw, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, db), rtSaved, ["db_datareader", "db_datawriter"], ct);
            await CreateLoginAsync(baseConnection, rtExplicit, rtExplicitPw, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, db), rtExplicit, ["db_datareader", "db_datawriter"], ct);

            // Host effective ConnectionStrings:VendorDb points to rtExplicit on db, while .dat saved Runtime has rtSaved on the SAME db.
            var explicitHostRtCs = BuildRuntimeCs(server, db, rtExplicit, rtExplicitPw);
            host = CreateHttpHost(storeRoot, explicitHostRtCs);
            var store = host.Factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            var savedRtCs = BuildRuntimeCs(server, db, rtSaved, rtSavedPw);
            var revAfterSavedRuntime = await store.SaveRuntimeConnectionAsync(savedRtCs, null, ct);
            Assert.NotEqual(rtSaved, new SqlConnectionStringBuilder(explicitHostRtCs).UserID);

            using var client = host.Factory.CreateClient(ClientOptions());
            var (token, cookies) = await GetTokensAsync(client);

            // Attempt 1: MigrationUserName = effective explicit Runtime login -> must refuse 400 config_invalid BEFORE SQL/DDL.
            var refused = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, db, saUser, saPassword, false, rtExplicit, null, true, ExpectedRevision: revAfterSavedRuntime),
                token,
                cookies);
            Assert.Equal(HttpStatusCode.BadRequest, refused.Status);
            Assert.Equal(ErrorCatalog.ConfigInvalid, ReadErrorCode(refused.Raw));
            Assert.Contains("Runtime", refused.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(rtExplicitPw, refused.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(saPassword, refused.Raw, StringComparison.Ordinal);
            Assert.False(await IsDbRoleMemberAsync(ConnectionFor(baseConnection, db), "db_ddladmin", rtExplicit, ct));
            var storeAfterRefusal = await store.LoadAsync(ct);
            Assert.NotNull(storeAfterRefusal);
            Assert.Equal(revAfterSavedRuntime, DatabaseRecoveryStore.GetRevision(storeAfterRefusal!));
            Assert.Null(storeAfterRefusal!.MigrationConnection);
            Assert.Equal(0, await ServerPrincipalCountAsync(baseConnection, migOkLogin, ct));

            // Positive control: a separate SQL login on the same database can still be prepared normally.
            var allowed = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, db, saUser, saPassword, false, migOkLogin, migOkPw, true, ExpectedRevision: revAfterSavedRuntime),
                token,
                cookies);
            Assert.True(allowed.Status == HttpStatusCode.OK, $"Separate migration Prepare failed: {(int)allowed.Status} {allowed.Raw}");
            Assert.True(await IsDbRoleMemberAsync(ConnectionFor(baseConnection, db), "db_ddladmin", migOkLogin, ct));
            Assert.False(await IsDbRoleMemberAsync(ConnectionFor(baseConnection, db), "db_ddladmin", rtExplicit, ct));
            Assert.False(await IsDbRoleMemberAsync(ConnectionFor(baseConnection, db), "db_ddladmin", rtSaved, ct));
            Assert.True(await CanConnectWithPasswordAsync(baseConnection, db, migOkLogin, migOkPw, ct));
        }
        finally
        {
            if (host is not null) await host.DisposeAsync();
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, db);
            await DropLoginSafeAsync(baseConnection, rtSaved);
            await DropLoginSafeAsync(baseConnection, rtExplicit);
            await DropLoginSafeAsync(baseConnection, migOkLogin);
            TryDeleteDir(storeRoot);
        }
    }

    [Fact]
    public async Task RecoverySql_PrepareProtectsExplicitMigrationCredentialFromRotation_AndReusesWorkingExplicitPassword()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var saBuilder = new SqlConnectionStringBuilder(baseConnection);
        var server = saBuilder.DataSource;
        var saUser = saBuilder.UserID;
        var saPassword = saBuilder.Password;

        var db = "FaranouExpMigDb" + Guid.NewGuid().ToString("N")[..20];
        var rt = "FaranouRtExpM" + Guid.NewGuid().ToString("N")[..11];
        var migLogin = "FaranouMigExp" + Guid.NewGuid().ToString("N")[..11];
        var rtPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var initialMigPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var dbaSetPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var storeRoot = NewTempDir("sql-explicit-mig");
        SqlHttpHost? host = null;
        try
        {
            await CreateDatabaseAsync(baseConnection, db, ct);
            await MigrateToBaselineAsync(ConnectionFor(baseConnection, db), ct);
            await CreateLoginAsync(baseConnection, rt, rtPw, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, db), rt, ["db_datareader", "db_datawriter"], ct);

            var setupMaster = RecoveryConnectionStrings.BuildSetupMaster(server, false, saUser, saPassword);
            var ensured = await VendorDevelopmentMigrationIdentity.EnsureAsync(
                setupMaster, db, migLogin, initialMigPw, ct);
            Assert.False(ensured.UsesIntegratedSecurity);
            Assert.True(await CanConnectWithPasswordAsync(baseConnection, db, migLogin, initialMigPw, ct));

            // Explicit VendorMigrationDb bound to the SAME DataSource string as setup (#48): its password may be
            // reused (never rotated away) on this login. Different DataSource strings never leak the explicit password
            // (covered separately by RecoverySql_ExplicitMigrationPasswordBoundToDataSourceFreshLogin).
            var explicitMigCs = new SqlConnectionStringBuilder(ensured.ConnectionString)
            {
                DataSource = server,
                InitialCatalog = db,
                Pooling = false
            }.ConnectionString;
            Assert.Equal(initialMigPw, new SqlConnectionStringBuilder(explicitMigCs).Password);

            host = CreateHttpHost(
                storeRoot,
                ConnectionFor(baseConnection, db),
                extraConfiguration: new Dictionary<string, string?>
                {
                    [VendorSchemaUpdateOptions.MigrationConnectionKey] = explicitMigCs
                });
            var hostConfig = host.Factory.Services.GetRequiredService<IConfiguration>();
            Assert.Equal(explicitMigCs, hostConfig[VendorSchemaUpdateOptions.MigrationConnectionKey]);

            var store = host.Factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            var rtCs = BuildRuntimeCs(server, db, rt, rtPw);
            var revRt = await store.SaveRuntimeConnectionAsync(rtCs, null, ct);

            using var client = host.Factory.CreateClient(ClientOptions());
            var (token, cookies) = await GetTokensAsync(client);

            // Phase 1: store has NO saved Migration password, but explicit VendorMigrationDb works.
            // Prepare must reuse the working explicit password (never rotate it) and publish the same working password to store.
            var p1 = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, db, saUser, saPassword, false, migLogin, null, true, ExpectedRevision: revRt),
                token,
                cookies);
            Assert.True(p1.Status == HttpStatusCode.OK, $"Phase 1 Prepare failed: {(int)p1.Status} {p1.Raw}");
            Assert.True(await CanConnectWithPasswordAsync(baseConnection, "master", migLogin, initialMigPw, ct));
            var envAfterP1 = await store.LoadAsync(ct);
            Assert.NotNull(envAfterP1?.MigrationConnection);
            var storedMigB = new SqlConnectionStringBuilder(envAfterP1!.MigrationConnection!);
            Assert.Equal(migLogin, storedMigB.UserID);
            Assert.Equal(initialMigPw, storedMigB.Password);

            // Phase 2: DBA changes the SQL login password externally so BOTH explicit config and store password are now stale.
            await AlterLoginPasswordAsync(baseConnection, migLogin, dbaSetPw, ct);
            Assert.True(await CanConnectWithPasswordAsync(baseConnection, "master", migLogin, dbaSetPw, ct));
            Assert.False(await CanConnectWithPasswordAsync(baseConnection, "master", migLogin, initialMigPw, ct));

            // Now Prepare with omitted migrationPassword would want to rotate for marker-owned login, but explicit VendorMigrationDb
            // on this server uses this login -> rotation MUST be refused BEFORE ALTER LOGIN so the operator's config is not silently altered.
            var revBeforeP2 = DatabaseRecoveryStore.GetRevision(envAfterP1);
            var p2 = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, db, saUser, saPassword, false, migLogin, null, true, ExpectedRevision: revBeforeP2),
                token,
                cookies);
            Assert.Equal(HttpStatusCode.BadRequest, p2.Status);
            Assert.Equal(ErrorCatalog.ConfigInvalid, ReadErrorCode(p2.Raw));
            Assert.Contains("VendorMigrationDb", p2.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(dbaSetPw, p2.Raw, StringComparison.Ordinal);
            Assert.DoesNotContain(initialMigPw, p2.Raw, StringComparison.Ordinal);
            // Password in SQL was NOT rotated by our refused Prepare:
            Assert.True(await CanConnectWithPasswordAsync(baseConnection, "master", migLogin, dbaSetPw, ct));
            var envAfterP2 = await store.LoadAsync(ct);
            Assert.NotNull(envAfterP2);
            Assert.Equal(revBeforeP2, DatabaseRecoveryStore.GetRevision(envAfterP2!));
        }
        finally
        {
            if (host is not null) await host.DisposeAsync();
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, db);
            await DropLoginSafeAsync(baseConnection, rt);
            await DropLoginSafeAsync(baseConnection, migLogin);
            TryDeleteDir(storeRoot);
        }
    }

    [Fact]
    public async Task RecoverySql_ApplyRejectsConcurrentStoreRevisionChangeBeforeAnyDdl()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var saBuilder = new SqlConnectionStringBuilder(baseConnection);
        var server = saBuilder.DataSource;
        var saUser = saBuilder.UserID;
        var saPassword = saBuilder.Password;

        var dbA = "FaranouPreDdlA" + Guid.NewGuid().ToString("N")[..21];
        var rt = "FaranouRtPreDdl" + Guid.NewGuid().ToString("N")[..10];
        var migLogin = "FaranouMigPreD" + Guid.NewGuid().ToString("N")[..11];
        var rtPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var migPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var storeRoot = NewTempDir("sql-pre-ddl-guard");
        SqlHttpHost? host = null;
        var hookCalls = 0;
        try
        {
            await CreateDatabaseAsync(baseConnection, dbA, ct);
            await MigrateToBaselineAsync(ConnectionFor(baseConnection, dbA), ct);
            var baselineHistoryCount = await MigrationHistoryCountAsync(baseConnection, dbA, ct);
            Assert.True(baselineHistoryCount > 0);

            await CreateLoginAsync(baseConnection, rt, rtPw, ct);
            await AddDbUserWithRolesAsync(ConnectionFor(baseConnection, dbA), rt, ["db_datareader", "db_datawriter"], ct);

            host = CreateHttpHost(storeRoot, ConnectionFor(baseConnection, dbA), "Confirm");
            var store = host.Factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            var rtCsA = BuildRuntimeCs(server, dbA, rt, rtPw);
            var revAfterRuntime = await store.SaveRuntimeConnectionAsync(rtCsA, null, ct);
            using var client = host.Factory.CreateClient(ClientOptions());
            var (token, cookies) = await GetTokensAsync(client);

            var prep = await PostJsonAsync(
                client,
                DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(server, dbA, saUser, saPassword, false, migLogin, migPw, true, ExpectedRevision: revAfterRuntime),
                token,
                cookies);
            Assert.True(prep.Status == HttpStatusCode.OK, $"Prepare failed: {(int)prep.Status} {prep.Raw}");
            var afterPrep = await store.LoadAsync(ct);
            Assert.NotNull(afterPrep?.MigrationConnection);
            var revisionBeforeApply = DatabaseRecoveryStore.GetRevision(afterPrep!);

            // Hook runs INSIDE the Apply flow right before pre-DDL store recheck (after target status was read, before MigrateAsync):
            // a concurrent operator saves a new Runtime snapshot (bumping revision). Guard must refuse BEFORE MigrateAsync.
            var concurrentRtCs = new SqlConnectionStringBuilder(rtCsA) { ApplicationName = "ConcurrentWizardB" }.ConnectionString;
            DatabaseRecoveryEndpoints.BeforePreLoginMigrationDdlForTests = async _ =>
            {
                Interlocked.Increment(ref hookCalls);
                await store.SaveRuntimeConnectionAsync(concurrentRtCs, null, CancellationToken.None);
            };

            (HttpStatusCode Status, string Raw) apply;
            try
            {
                apply = await PostJsonAsync(
                    client,
                    DatabaseRecoveryEndpoints.ApplyMigrationsPath,
                    new ApplyMigrationsRequest(true, BackupAcknowledged: true, ExpectedRevision: revisionBeforeApply, Server: server, Database: dbA),
                    token,
                    cookies);
            }
            finally
            {
                DatabaseRecoveryEndpoints.BeforePreLoginMigrationDdlForTests = null;
            }

            Assert.Equal(1, Volatile.Read(ref hookCalls));
            Assert.Equal(HttpStatusCode.Conflict, apply.Status);
            Assert.Equal(ErrorCatalog.ConfigInvalid, ReadErrorCode(apply.Raw));

            // SQL Server proof: pre-DDL refusal prevented any new migration DDL on reviewed dbA.
            Assert.Equal(baselineHistoryCount, await MigrationHistoryCountAsync(baseConnection, dbA, ct));
            var finalEnv = await store.LoadAsync(ct);
            Assert.NotNull(finalEnv);
            Assert.Equal(concurrentRtCs, finalEnv!.RuntimeConnection);
            Assert.True(DatabaseRecoveryStore.GetRevision(finalEnv) > revisionBeforeApply);
        }
        finally
        {
            DatabaseRecoveryEndpoints.BeforePreLoginMigrationDdlForTests = null;
            if (host is not null) await host.DisposeAsync();
            SqlConnection.ClearAllPools();
            await DropDatabaseSafeAsync(baseConnection, dbA);
            await DropLoginSafeAsync(baseConnection, rt);
            await DropLoginSafeAsync(baseConnection, migLogin);
            TryDeleteDir(storeRoot);
        }
    }

    private static string? ReadErrorCode(string raw)
    {
        using var doc = JsonDocument.Parse(raw);
        return doc.RootElement.TryGetProperty("errorCode", out var prop) ? prop.GetString() : null;
    }

    private static async Task<bool> IsDbRoleMemberAsync(
        string dbConnection, string roleName, string loginName, CancellationToken ct)
    {
        await using var connection = new SqlConnection(dbConnection);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT CONVERT(int, ISNULL(IS_ROLEMEMBER(@role, @login), 0))";
        command.Parameters.Add(new SqlParameter("@role", SqlDbType.NVarChar, 128) { Value = roleName });
        command.Parameters.Add(new SqlParameter("@login", SqlDbType.NVarChar, 128) { Value = loginName });
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture) == 1;
    }

    private static async Task AlterLoginPasswordAsync(string baseConnection, string loginName, string newPassword, CancellationToken ct)
    {
        await using var connection = new SqlConnection(MasterConnection(baseConnection));
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 30;
        command.CommandText = """
            DECLARE @sql nvarchar(max) = N'ALTER LOGIN ' + QUOTENAME(@login)
                + N' WITH PASSWORD = N' + QUOTENAME(@password, '''');
            EXEC sys.sp_executesql @sql;
            """;
        command.Parameters.Add(new SqlParameter("@login", SqlDbType.NVarChar, 128) { Value = loginName });
        command.Parameters.Add(new SqlParameter("@password", SqlDbType.NVarChar, 256) { Value = newPassword });
        await command.ExecuteNonQueryAsync(ct);
    }

    // ----- SQL & HTTP helpers (SQL helpers report explicit Skip when SQL is optional and absent) -----

    private static bool TryGetBaseConnection(out string baseConnection) =>
        TryGetBaseConnection(
            Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER"),
            VendorSqlServerRequirement.IsRequired,
            out baseConnection);

    private static bool TryGetBaseConnection(string? connectionString, bool requiredMode, out string baseConnection)
    {
        baseConnection = connectionString ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(baseConnection)) return true;
        if (requiredMode)
        {
            Assert.Fail("FARANO_REQUIRE_VENDOR_SQLSERVER=1 requires FARANO_VENDOR_TEST_SQLSERVER for Issue #1026 recovery SQL tests.");
        }

        // Report an honest Skipped outcome when SQL is missing and optional — never return as a fake Passed.
        Assert.Skip("FARANO_VENDOR_TEST_SQLSERVER is not configured; SQL Server integration test skipped (not passed).");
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

    private static string BuildRuntimeCs(string server, string database, string login, string password) =>
        RecoveryConnectionStrings.Build(server, database, "sql", login, password, connectTimeoutSeconds: 15, pooling: false).ConnectionString;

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

    private static string QuoteIdent(string identifier) => "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]";

    private static async Task ExecNonQueryAsync(SqlConnection openConnection, string sql, CancellationToken ct)
    {
        await using var command = openConnection.CreateCommand();
        command.CommandTimeout = 60;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task ExecuteDbSqlAsync(string dbConnection, string sql, CancellationToken ct)
    {
        await using var connection = new SqlConnection(dbConnection);
        await connection.OpenAsync(ct);
        await ExecNonQueryAsync(connection, sql, ct);
    }

    private static async Task EnsureRoleMembershipAsync(string dbConnection, string roleName, string loginName, CancellationToken ct)
    {
        await using var connection = new SqlConnection(dbConnection);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = @role AND type = 'R')
            BEGIN
                DECLARE @createSql nvarchar(max) = N'CREATE ROLE ' + QUOTENAME(@role) + N' AUTHORIZATION [dbo];';
                EXEC sys.sp_executesql @createSql;
            END;
            IF IS_ROLEMEMBER(@role, @user) <> 1
                EXEC sys.sp_addrolemember @rolename = @role, @membername = @user;
            """;
        command.Parameters.Add(new SqlParameter("@role", SqlDbType.NVarChar, 128) { Value = roleName });
        command.Parameters.Add(new SqlParameter("@user", SqlDbType.NVarChar, 128) { Value = loginName });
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
        command.CommandText = "IF NOT EXISTS (SELECT 1 FROM sys.databases WHERE name = @db) BEGIN DECLARE @s nvarchar(max) = N'CREATE DATABASE ' + QUOTENAME(@db); EXEC sys.sp_executesql @s; END";
        command.Parameters.Add(new SqlParameter("@db", SqlDbType.NVarChar, 128) { Value = name });
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task CreateLoginAsync(string baseConnection, string login, string password, CancellationToken ct)
    {
        await using var connection = new SqlConnection(MasterConnection(baseConnection));
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = @login AND type = 'S') BEGIN DECLARE @sql nvarchar(max) = N'CREATE LOGIN ' + QUOTENAME(@login) + N' WITH PASS' + N'WORD = N' + QUOTENAME(@pw, '''') + N', CHECK_POLICY = ON'; EXEC sys.sp_executesql @sql; END";
        command.Parameters.Add(new SqlParameter("@login", SqlDbType.NVarChar, 128) { Value = login });
        command.Parameters.Add(new SqlParameter("@pw", SqlDbType.NVarChar, 256) { Value = password });
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task AddDbUserWithRolesAsync(string dbConnection, string login, string[] roles, CancellationToken ct)
    {
        await using var connection = new SqlConnection(dbConnection);
        await connection.OpenAsync(ct);
        await using (var createUser = connection.CreateCommand())
        {
            createUser.CommandText = "IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = @login) BEGIN DECLARE @sql nvarchar(max) = N'CREATE USER ' + QUOTENAME(@login) + N' FOR LOGIN ' + QUOTENAME(@login); EXEC sys.sp_executesql @sql; END";
            createUser.Parameters.Add(new SqlParameter("@login", SqlDbType.NVarChar, 128) { Value = login });
            await createUser.ExecuteNonQueryAsync(ct);
        }

        foreach (var role in roles)
        {
            await using var addRole = connection.CreateCommand();
            addRole.CommandText = "IF IS_ROLEMEMBER(@role, @login) <> 1 EXEC sys.sp_addrolemember @rolename = @role, @membername = @login;";
            addRole.Parameters.Add(new SqlParameter("@role", SqlDbType.NVarChar, 128) { Value = role });
            addRole.Parameters.Add(new SqlParameter("@login", SqlDbType.NVarChar, 128) { Value = login });
            await addRole.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task<bool> CanConnectWithPasswordAsync(
        string baseConnection, string catalog, string login, string password, CancellationToken ct)
    {
        try
        {
            var cs = new SqlConnectionStringBuilder(MasterConnection(baseConnection))
            {
                InitialCatalog = catalog,
                IntegratedSecurity = false,
                UserID = login,
                Password = password,
                Pooling = false
            }.ConnectionString;
            await using var connection = new SqlConnection(cs);
            await connection.OpenAsync(ct);
            return true;
        }
        catch (SqlException)
        {
            return false;
        }
    }

    private static async Task<long> AuditActionCountAsync(string dbConnection, string actionCode, CancellationToken ct)
    {
        await using var connection = new SqlConnection(dbConnection);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT_BIG(*) FROM [dbo].[VendorAuditEvents] WHERE [ActionCode] = @action";
        command.Parameters.Add(new SqlParameter("@action", SqlDbType.NVarChar, 100) { Value = actionCode });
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

    private static async Task<int> DbUserCountAsync(string baseConnection, string databaseName, string userName, CancellationToken ct)
    {
        await using var connection = new SqlConnection(ConnectionFor(baseConnection, databaseName));
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sys.database_principals WHERE name = @user AND type IN ('S','U')";
        command.Parameters.Add(new SqlParameter("@user", SqlDbType.NVarChar, 128) { Value = userName });
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<int> ServerPrincipalCountAsync(string baseConnection, string loginName, CancellationToken ct)
    {
        await using var connection = new SqlConnection(MasterConnection(baseConnection));
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sys.server_principals WHERE name = @login";
        command.Parameters.Add(new SqlParameter("@login", SqlDbType.NVarChar, 128) { Value = loginName });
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
        command.Parameters.Add(new SqlParameter("@login", SqlDbType.NVarChar, 128) { Value = loginName });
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

    private static async Task<DateTime> ReadLoginModifyDateAsync(string baseConnection, string loginName, CancellationToken ct)
    {
        await using var connection = new SqlConnection(MasterConnection(baseConnection));
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT modify_date FROM sys.server_principals WHERE name = @login AND type = 'S'";
        command.Parameters.Add(new SqlParameter("@login", SqlDbType.NVarChar, 128) { Value = loginName });
        return Assert.IsType<DateTime>(await command.ExecuteScalarAsync(ct));
    }

    private static async Task<string> ReadLoginPasswordHashAsync(string baseConnection, string loginName, CancellationToken ct)
    {
        await using var connection = new SqlConnection(MasterConnection(baseConnection));
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT CONVERT(nvarchar(max), password_hash, 1) FROM sys.sql_logins WHERE name = @login AND type = 'S'";
        command.Parameters.Add(new SqlParameter("@login", SqlDbType.NVarChar, 128) { Value = loginName });
        return Assert.IsType<string>(await command.ExecuteScalarAsync(ct));
    }

    private static async Task<bool> IsDatabaseRoleMemberInAsync(
        string baseConnection, string database, string loginName, string roleName, CancellationToken ct)
    {
        await using var connection = new SqlConnection(ConnectionFor(baseConnection, database));
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*)
            FROM sys.database_role_members drm
            JOIN sys.database_principals r ON r.principal_id = drm.role_principal_id
            JOIN sys.database_principals m ON m.principal_id = drm.member_principal_id
            WHERE r.name = @role AND m.name = @login
            """;
        command.Parameters.Add(new SqlParameter("@role", SqlDbType.NVarChar, 128) { Value = roleName });
        command.Parameters.Add(new SqlParameter("@login", SqlDbType.NVarChar, 128) { Value = loginName });
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    private static async Task<int> OwnershipMarkerCountAsync(string baseConnection, string loginName, CancellationToken ct)
    {
        await using var connection = new SqlConnection(MasterConnection(baseConnection));
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*)
            FROM sys.extended_properties ep
            WHERE ep.class = 0 AND ep.major_id = 0 AND ep.minor_id = 0
              AND ep.name LIKE N'FaranouVendorMig[_]%'
              AND CONVERT(nvarchar(200), ep.value) = CONVERT(nvarchar(200), (SELECT sp.sid FROM sys.server_principals sp WHERE sp.name = @login AND sp.type = 'S'), 1)
            """;
        command.Parameters.Add(new SqlParameter("@login", SqlDbType.NVarChar, 128) { Value = loginName });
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
            command.CommandText = "IF DB_ID(@db) IS NOT NULL BEGIN DECLARE @s nvarchar(max) = N'ALTER DATABASE ' + QUOTENAME(@db) + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE ' + QUOTENAME(@db); EXEC sys.sp_executesql @s; END";
            command.Parameters.Add(new SqlParameter("@db", SqlDbType.NVarChar, 128) { Value = name });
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
            command.CommandText = "IF EXISTS (SELECT 1 FROM sys.server_principals WHERE name = @login AND type = 'S') BEGIN DECLARE @sql nvarchar(max) = N'DROP LOGIN ' + QUOTENAME(@login); EXEC sys.sp_executesql @sql; END";
            command.Parameters.Add(new SqlParameter("@login", SqlDbType.NVarChar, 128) { Value = login });
            await command.ExecuteNonQueryAsync();
        }
        catch (SqlException)
        {
            // Best-effort cleanup only.
        }
    }

    private static async Task DropDbUserSafeAsync(string baseConnection, string databaseName, string userName)
    {
        try
        {
            await using var connection = new SqlConnection(ConnectionFor(baseConnection, databaseName));
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 30;
            command.CommandText = "IF EXISTS (SELECT 1 FROM sys.database_principals WHERE name = @u) BEGIN DECLARE @sql nvarchar(max) = N'DROP USER ' + QUOTENAME(@u); EXEC sys.sp_executesql @sql; END";
            command.Parameters.Add(new SqlParameter("@u", SqlDbType.NVarChar, 128) { Value = userName });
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
        Action<IServiceCollection>? configureTestServices = null,
        IDictionary<string, string?>? extraConfiguration = null)
    {
        var storeDir = Path.Combine(storeRoot, "store");
        var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(webHost =>
            {
                webHost.ConfigureAppConfiguration((_, configuration) =>
                {
                    var values = new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:VendorDb"] = hostDbConnection,
                        ["SchemaUpdate:Mode"] = schemaMode,
                        [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir,
                        ["DataProtection:KeysDirectory"] = Path.Combine(storeRoot, "dp-keys")
                    };
                    if (extraConfiguration is not null)
                    {
                        foreach (var pair in extraConfiguration)
                        {
                            values[pair.Key] = pair.Value;
                        }
                    }

                    configuration.AddInMemoryCollection(values);
                });
                webHost.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IHostedService>();
                    services.RemoveAll<IVendorAuditWriter>();
                    services.AddScoped<IVendorAuditWriter, UnavailableAuditWriter>();
                    services.RemoveAll<VendorDatabaseRecoveryChallenge>();
                    services.AddSingleton(new VendorDatabaseRecoveryChallenge(Challenge));
                    services.AddSingleton<IStartupFilter, LoopbackStartupFilter>();
                    configureTestServices?.Invoke(services);
                });
            });
        return new SqlHttpHost(factory);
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

    private sealed class MigrationSaveFaultControl
    {
        public bool FailMigrationSave;
        public bool FailMigrationSaveNonStore;
        public bool FailLoad;
    }

    private sealed class FaultInjectionStore(IServiceProvider services, MigrationSaveFaultControl control) : IDatabaseRecoveryStore
    {
        private readonly DatabaseRecoveryStore _inner = new(
            services.GetRequiredService<IDataProtectionProvider>(),
            services.GetRequiredService<IConfiguration>(),
            services.GetService<IWebHostEnvironment>()?.WebRootPath,
            services.GetService<IHostEnvironment>()?.ContentRootPath);

        public Task<long> SaveRuntimeConnectionAsync(
            string runtimeConnection, string? migrationConnection, CancellationToken cancellationToken, bool replaceUnreadableStore = false) =>
            _inner.SaveRuntimeConnectionAsync(runtimeConnection, migrationConnection, cancellationToken, replaceUnreadableStore);

        public Task<long> SaveMigrationConnectionAsync(
            string migrationConnection, CancellationToken cancellationToken, long? expectedRevision = null, string? expectedRuntimeConnection = null)
        {
            if (control.FailMigrationSave)
            {
                throw new DatabaseRecoveryStoreException(DatabaseRecoveryStore.FileSystemCode, "شبیه‌سازی خطای فایل سیستم برای تست.");
            }

            if (control.FailMigrationSaveNonStore)
            {
                throw new InvalidOperationException("Simulated non-store save failure after SQL migration identity succeeded.");
            }

            return _inner.SaveMigrationConnectionAsync(migrationConnection, cancellationToken, expectedRevision, expectedRuntimeConnection);
        }

        public Task<DatabaseRecoveryEnvelope?> LoadAsync(CancellationToken cancellationToken)
        {
            if (control.FailLoad)
            {
                throw new DatabaseRecoveryStoreException(DatabaseRecoveryStore.FileSystemCode, "شبیه‌سازی خطای بازخوانی استور پس از Apply برای تست.");
            }

            return _inner.LoadAsync(cancellationToken);
        }

        public Task AppendLocalAuditAsync(LocalRecoveryAuditEntry entry, CancellationToken cancellationToken) =>
            _inner.AppendLocalAuditAsync(entry, cancellationToken);
    }

    private sealed class UnavailableAuditWriter : IVendorAuditWriter
    {
        public Task<VendorAuditWriteResult> AppendAsync(VendorAuditWriteRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Simulated unreachable host DI Vendor audit store during recovery.");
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

    private sealed class SqlHttpHost(WebApplicationFactory<Program> factory) : IAsyncDisposable
    {
        public WebApplicationFactory<Program> Factory { get; } = factory;

        public async ValueTask DisposeAsync()
        {
            await Factory.DisposeAsync();
        }
    }
}
