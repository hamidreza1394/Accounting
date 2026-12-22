using System.Net;
using System.Text;
using System.Text.Json;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.DatabaseRecovery;
using Faranou.Vendor.Host.Errors;
using Faranou.Vendor.Host.Schema;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Regression coverage for Issue #1026 CodeRabbit follow-up (all inline, architectural and review-only findings).
/// Every test in this class runs on any machine WITHOUT SQL Server and WITHOUT dotnet-specific skips:
/// zero runtime skip assertions exist in this class. Real SQL Server coverage for the connection/probe paths lives in
/// DatabaseRecoverySqlServerTests (where CI mandates execution via FARANO_REQUIRE_VENDOR_SQLSERVER=1).
/// </summary>
public sealed class DatabaseRecoveryReviewFixTests
{
    private const string FixedChallenge = "review-fix-challenge-1026";
    private static readonly string[] SixStatusFields =
        ["hasSavedConnection", "hasSavedMigrationConnection", "updatedAtUtc", "readable", "storeUnreadable", "revision"];

    [Fact]
    public async Task HttpStatus_ReturnsSixFieldsAndReportsStoreUnreadableOnlyForUnreadablePayload()
    {
        var root = NewTempDir("http-status");
        try
        {
            await using var factory = CreateProgramFactory(root);
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false
            });

            using (var emptyStatus = await client.GetAsync(DatabaseRecoveryEndpoints.StatusPath))
            {
                Assert.Equal(HttpStatusCode.OK, emptyStatus.StatusCode);
                using var doc = JsonDocument.Parse(await emptyStatus.Content.ReadAsStringAsync());
                AssertStatusShape(doc.RootElement, readable: true, storeUnreadable: false, expectedRevision: 0);
            }

            var store = factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            var rtCs = LocalConnection("localhost", "RecoveryDbOne");
            await store.SaveRuntimeConnectionAsync(rtCs, migrationConnection: null, TestContext.Current.CancellationToken);

            using (var savedStatus = await client.GetAsync(DatabaseRecoveryEndpoints.StatusPath))
            {
                Assert.Equal(HttpStatusCode.OK, savedStatus.StatusCode);
                using var doc = JsonDocument.Parse(await savedStatus.Content.ReadAsStringAsync());
                var rev = doc.RootElement.GetProperty("revision").GetInt64();
                Assert.True(rev > 0);
                AssertStatusShape(doc.RootElement, readable: true, storeUnreadable: false, expectedRevision: rev);
                Assert.True(doc.RootElement.GetProperty("hasSavedConnection").GetBoolean());
            }

            var storeDir = Path.Combine(root, "store");
            var dataFile = Path.Combine(storeDir, DatabaseRecoveryStore.ProtectedFileName);
            var corruptBytes = Encoding.UTF8.GetBytes("garbage-unreadable-ciphertext-bytes");
            await File.WriteAllBytesAsync(dataFile, corruptBytes);

            using (var unreadableStatus = await client.GetAsync(DatabaseRecoveryEndpoints.StatusPath))
            {
                Assert.Equal(HttpStatusCode.OK, unreadableStatus.StatusCode);
                using var doc = JsonDocument.Parse(await unreadableStatus.Content.ReadAsStringAsync());
                AssertStatusShape(doc.RootElement, readable: false, storeUnreadable: true, expectedRevision: 0);
            }

            var ex = await Assert.ThrowsAsync<DatabaseRecoveryStoreException>(() =>
                store.LoadAsync(TestContext.Current.CancellationToken));
            Assert.Equal(DatabaseRecoveryStore.UnreadableStoreCode, ex.Code);
            Assert.Equal(corruptBytes, await File.ReadAllBytesAsync(dataFile));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Store_QuarantinesUnreadableOnlyWhenExplicitlyApproved_AndDropsOldMigration()
    {
        var root = NewTempDir("store-quarantine");
        try
        {
            var storeDir = Path.Combine(root, "store");
            var keyDir = Path.Combine(root, "keys");
            Directory.CreateDirectory(keyDir);
            using var dp = BuildDataProtection(keyDir);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir
            }).Build();
            var store = new DatabaseRecoveryStore(dp.GetRequiredService<IDataProtectionProvider>(), config);

            var rtA = LocalConnection("localhost", "FirstDb");
            var migA = LocalConnection("localhost", "FirstDb");
            await store.SaveRuntimeConnectionAsync(rtA, null, TestContext.Current.CancellationToken);
            await store.SaveMigrationConnectionAsync(migA, TestContext.Current.CancellationToken);
            Assert.NotNull((await store.LoadAsync(TestContext.Current.CancellationToken))?.MigrationConnection);

            var corruptBytes = Encoding.UTF8.GetBytes("corrupted-dp-blob-original-bytes");
            var dataFile = Path.Combine(storeDir, DatabaseRecoveryStore.ProtectedFileName);
            await File.WriteAllBytesAsync(dataFile, corruptBytes);

            var rtB = LocalConnection("localhost", "SecondDb");
            var defaultRefusal = await Assert.ThrowsAsync<DatabaseRecoveryStoreException>(() =>
                store.SaveRuntimeConnectionAsync(rtB, null, TestContext.Current.CancellationToken));
            Assert.Equal(DatabaseRecoveryStore.UnreadableStoreCode, defaultRefusal.Code);
            Assert.Equal(corruptBytes, await File.ReadAllBytesAsync(dataFile));
            Assert.Empty(Directory.GetFiles(storeDir, "connection-settings.unreadable-*.dat"));

            // Explicit replacement quarantines exact bytes (owner-only .dat, never .json) and drops old Migration.
            await store.SaveRuntimeConnectionAsync(
                rtB, migrationConnection: null, TestContext.Current.CancellationToken, replaceUnreadableStore: true);

            var quarantined = Assert.Single(Directory.GetFiles(storeDir, "connection-settings.unreadable-*.dat"));
            Assert.EndsWith(".dat", quarantined, StringComparison.Ordinal);
            Assert.Equal(corruptBytes, await File.ReadAllBytesAsync(quarantined));
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(quarantined));
            }

            Assert.Empty(Directory.GetFiles(storeDir, "*.json", SearchOption.AllDirectories));
            var replaced = await store.LoadAsync(TestContext.Current.CancellationToken);
            Assert.Equal(rtB, replaced?.RuntimeConnection);
            Assert.Null(replaced?.MigrationConnection);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Store_FileSystemAndConfigErrorsAreNotUnreadableAndNeverQuarantinedEvenWithReplaceTrue()
    {
        var root = NewTempDir("store-io");
        try
        {
            using var dp = BuildDataProtection(Path.Combine(root, "keys"));
            var provider = dp.GetRequiredService<IDataProtectionProvider>();

            // Case A: StoreDirectory path points to an existing FILE -> directory creation fails with IOException
            // for both root and non-root accounts (no chmod/permission assumptions).
            var fileInsteadOfDir = Path.Combine(root, "not-a-directory.dat");
            await File.WriteAllBytesAsync(fileInsteadOfDir, Encoding.UTF8.GetBytes("sentinel"));
            var ioConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = fileInsteadOfDir
            }).Build();
            var ioStore = new DatabaseRecoveryStore(provider, ioConfig);

            var loadEx = await Assert.ThrowsAsync<DatabaseRecoveryStoreException>(() =>
                ioStore.LoadAsync(TestContext.Current.CancellationToken));
            Assert.Equal(DatabaseRecoveryStore.FileSystemCode, loadEx.Code);
            Assert.NotEqual(DatabaseRecoveryStore.UnreadableStoreCode, loadEx.Code);

            var saveEx = await Assert.ThrowsAsync<DatabaseRecoveryStoreException>(() =>
                ioStore.SaveRuntimeConnectionAsync(
                    LocalConnection("localhost", "AnyDb"), null,
                    TestContext.Current.CancellationToken, replaceUnreadableStore: true));
            Assert.Equal(DatabaseRecoveryStore.FileSystemCode, saveEx.Code);
            Assert.NotEqual(DatabaseRecoveryStore.UnreadableStoreCode, saveEx.Code);
            Assert.Equal("sentinel", Encoding.UTF8.GetString(await File.ReadAllBytesAsync(fileInsteadOfDir)));
            Assert.Empty(Directory.GetFiles(root, "*.unreadable-*.dat", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(root, "*.json", SearchOption.AllDirectories));
            Assert.False(File.Exists(Path.Combine(fileInsteadOfDir, DatabaseRecoveryStore.ProtectedFileName)));

            // Case B: relative StoreDirectory is config_invalid and is NEVER treated as an unreadable store.
            var badConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = "relative-store-dir"
            }).Build();
            var badStore = new DatabaseRecoveryStore(provider, badConfig);
            var cfgEx = await Assert.ThrowsAsync<DatabaseRecoveryStoreException>(() =>
                badStore.SaveRuntimeConnectionAsync(
                    LocalConnection("localhost", "AnyDb"), null,
                    TestContext.Current.CancellationToken, replaceUnreadableStore: true));
            Assert.Equal(DatabaseRecoveryStore.ConfigInvalidCode, cfgEx.Code);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Store_MissingFileOnlyReadsNull_WhileDirectoryAtConnectionSettingsPathThrowsFileSystemErrorAndNeverQuarantines()
    {
        var root = NewTempDir("store-file-vs-dir");
        try
        {
            using var dp = BuildDataProtection(Path.Combine(root, "keys"));
            var provider = dp.GetRequiredService<IDataProtectionProvider>();
            var storeDir = Path.Combine(root, "store");
            var store = new DatabaseRecoveryStore(
                provider,
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir
                }).Build());
            var ct = TestContext.Current.CancellationToken;

            // Genuinely absent connection-settings.dat (FileNotFoundException) IS "nothing saved yet" (null).
            Assert.Null(await store.LoadAsync(ct));

            // Replace the missing file path with a DIRECTORY named connection-settings.dat. Opening a directory for
            // reading/writing fails with IOException / UnauthorizedAccessException (never FileNotFoundException).
            var datPath = Path.Combine(storeDir, DatabaseRecoveryStore.ProtectedFileName);
            Directory.CreateDirectory(datPath);

            var loadEx = await Assert.ThrowsAsync<DatabaseRecoveryStoreException>(() => store.LoadAsync(ct));
            Assert.Equal(DatabaseRecoveryStore.FileSystemCode, loadEx.Code);
            Assert.NotEqual(DatabaseRecoveryStore.UnreadableStoreCode, loadEx.Code);

            var saveEx = await Assert.ThrowsAsync<DatabaseRecoveryStoreException>(() =>
                store.SaveRuntimeConnectionAsync(LocalConnection("localhost", "AnyDb"), null, ct, replaceUnreadableStore: true));
            Assert.Equal(DatabaseRecoveryStore.FileSystemCode, saveEx.Code);

            Assert.True(Directory.Exists(datPath));
            Assert.Empty(Directory.GetFiles(storeDir, "*.unreadable-*.dat", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(storeDir, "*.json", SearchOption.AllDirectories));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Store_FirstWriteFailureRollsBackToMissingAndLoadReturnsNullWithoutFileNotFoundExceptionCrash()
    {
        var root = NewTempDir("store-rollback-missing");
        try
        {
            using var dp = BuildDataProtection(Path.Combine(root, "keys"));
            var provider = dp.GetRequiredService<IDataProtectionProvider>();
            var storeDir = Path.Combine(root, "store");
            var store = new DatabaseRecoveryStore(
                provider,
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir
                }).Build());
            var ct = TestContext.Current.CancellationToken;
            Assert.Null(await store.LoadAsync(ct));

            // First write fails after File.Move (previousBytes was null from FileNotFoundException): rollback deletes
            // the new target file; a subsequent LoadAsync must again see missing-file (null), not file_system_error.
            store.AfterWriteBeforeVerifyForTests = static (_, _) =>
                throw new IOException("simulated-first-write-verify-failure");
            try
            {
                var ex = await Assert.ThrowsAsync<DatabaseRecoveryStoreException>(() =>
                    store.SaveRuntimeConnectionAsync(LocalConnection("localhost", "AnyDb"), null, ct));
                Assert.Equal(DatabaseRecoveryStore.FileSystemCode, ex.Code);
            }
            finally
            {
                store.AfterWriteBeforeVerifyForTests = null;
            }

            Assert.False(File.Exists(Path.Combine(storeDir, DatabaseRecoveryStore.ProtectedFileName)));
            Assert.Null(await store.LoadAsync(ct));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Store_SaveMigration_EnforcesSameDatabase_ExpectedRevision_AndExpectedRuntimeUnderLock()
    {
        var root = NewTempDir("store-mig-lock");
        try
        {
            var storeDir = Path.Combine(root, "store");
            using var dp = BuildDataProtection(Path.Combine(root, "keys"));
            var store = new DatabaseRecoveryStore(
                dp.GetRequiredService<IDataProtectionProvider>(),
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir
                }).Build());

            // Migration without prior saved Runtime is rejected.
            var noRtEx = await Assert.ThrowsAsync<DatabaseRecoveryStoreException>(() =>
                store.SaveMigrationConnectionAsync(
                    LocalConnection("localhost", "DbA"), TestContext.Current.CancellationToken));
            Assert.Equal(DatabaseRecoveryStore.RevisionConflictCode, noRtEx.Code);

            var rt1 = LocalConnection("localhost", "DbA");
            await store.SaveRuntimeConnectionAsync(rt1, null, TestContext.Current.CancellationToken);
            var snap1 = (await store.LoadAsync(TestContext.Current.CancellationToken))!;
            var rev1 = DatabaseRecoveryStore.GetRevision(snap1);

            // Different target DB than Runtime -> refused under _ioLock (thread [6]).
            var otherDbEx = await Assert.ThrowsAsync<DatabaseRecoveryStoreException>(() =>
                store.SaveMigrationConnectionAsync(
                    LocalConnection("localhost", "DbOther"), TestContext.Current.CancellationToken));
            Assert.Equal(DatabaseRecoveryStore.RevisionConflictCode, otherDbEx.Code);

            // Race simulation: another operator saves a new Runtime on the SAME server/DB while Prepare is in SQL
            // (TargetsSameDatabase ignores Application Name; Runtime CS text and revision both change).
            var rt2 = LocalConnection("localhost", "DbA") + ";Application Name=ConcurrentWizardTwo;";
            await store.SaveRuntimeConnectionAsync(rt2, null, TestContext.Current.CancellationToken);
            var afterRt2 = (await store.LoadAsync(TestContext.Current.CancellationToken))!;
            Assert.True(DatabaseRecoveryStore.GetRevision(afterRt2) > rev1);

            var stalePrepareEx = await Assert.ThrowsAsync<DatabaseRecoveryStoreException>(() =>
                store.SaveMigrationConnectionAsync(
                    LocalConnection("localhost", "DbA"),
                    TestContext.Current.CancellationToken,
                    expectedRevision: rev1,
                    expectedRuntimeConnection: rt1));
            Assert.Equal(DatabaseRecoveryStore.RevisionConflictCode, stalePrepareEx.Code);
            Assert.Null((await store.LoadAsync(TestContext.Current.CancellationToken))?.MigrationConnection);

            // Fresh attempt bound to current snapshot succeeds and bumps revision.
            var current = (await store.LoadAsync(TestContext.Current.CancellationToken))!;
            var revCurrent = DatabaseRecoveryStore.GetRevision(current);
            var goodMig = LocalConnection("localhost", "DbA");
            await store.SaveMigrationConnectionAsync(
                goodMig, TestContext.Current.CancellationToken, expectedRevision: revCurrent, expectedRuntimeConnection: rt2);
            var saved = (await store.LoadAsync(TestContext.Current.CancellationToken))!;
            Assert.Equal(goodMig, saved.MigrationConnection);
            Assert.True(DatabaseRecoveryStore.GetRevision(saved) > revCurrent);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task StartupConfiguration_ResolvesRelativeKeyDir_AndFillsMatchingSavedMigrationWithExplicitRuntime()
    {
        var root = NewTempDir("startup-keys-rel");
        // Relative key directory resolved via Path.GetFullPath from current working directory (same as Program.cs).
        var relativeKeyDir = "rec-rel-keys-" + Guid.NewGuid().ToString("N");
        var fullKeyDir = Path.GetFullPath(relativeKeyDir);
        try
        {
            var storeDir = Path.Combine(root, "store");
            Directory.CreateDirectory(fullKeyDir);
            using var dp = BuildDataProtection(fullKeyDir);
            var savedRt = LocalConnection("localhost", "SharedTargetDb");
            var savedMig = LocalConnection("localhost", "SharedTargetDb");
            var writerStore = new DatabaseRecoveryStore(
                dp.GetRequiredService<IDataProtectionProvider>(),
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir
                }).Build());
            await writerStore.SaveRuntimeConnectionAsync(savedRt, null, TestContext.Current.CancellationToken);
            await writerStore.SaveMigrationConnectionAsync(savedMig, TestContext.Current.CancellationToken);

            // 1) Relative DataProtection:KeysDirectory outside Production + blank VendorDb -> loads saved Runtime.
            var cm1 = new ConfigurationManager();
            cm1.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir,
                ["DataProtection:KeysDirectory"] = relativeKeyDir,
                ["ConnectionStrings:VendorDb"] = ""
            });
            await DatabaseRecoveryStartupConfiguration.ApplyAsync(
                cm1, cm1, TestContext.Current.CancellationToken,
                new TestHostEnvironment(Environments.Staging, Path.Combine(root, "nonprod-content")));
            Assert.Equal(savedRt, cm1["ConnectionStrings:VendorDb"]);
            Assert.Equal(savedMig, cm1["ConnectionStrings:VendorMigrationDb"]);

            // 2) Explicit Runtime on SAME target DB + saved Migration on that same DB -> Runtime stays explicit,
            //    while blank VendorMigrationDb IS filled from store (thread [12] / review_1 arch 2).
            var explicitRt = LocalConnection("localhost", "SharedTargetDb");
            var cm2 = new ConfigurationManager();
            cm2.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir,
                ["DataProtection:KeysDirectory"] = relativeKeyDir,
                ["ConnectionStrings:VendorDb"] = explicitRt
            });
            await DatabaseRecoveryStartupConfiguration.ApplyAsync(
                cm2, cm2, TestContext.Current.CancellationToken,
                new TestHostEnvironment(Environments.Staging, Path.Combine(root, "nonprod-content")));
            Assert.Equal(explicitRt, cm2["ConnectionStrings:VendorDb"]);
            Assert.Equal(savedMig, cm2["ConnectionStrings:VendorMigrationDb"]);

            // 3) Explicit Runtime on a DIFFERENT server/DB -> VendorDb kept, saved Migration NOT attached.
            var otherExplicitRt = LocalConnection("sql-remote.other-corp.test", "OtherDb");
            var cm3 = new ConfigurationManager();
            cm3.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir,
                ["DataProtection:KeysDirectory"] = relativeKeyDir,
                ["ConnectionStrings:VendorDb"] = otherExplicitRt
            });
            await DatabaseRecoveryStartupConfiguration.ApplyAsync(
                cm3, cm3, TestContext.Current.CancellationToken,
                new TestHostEnvironment(Environments.Staging, Path.Combine(root, "nonprod-content")));
            Assert.Equal(otherExplicitRt, cm3["ConnectionStrings:VendorDb"]);
            Assert.True(string.IsNullOrWhiteSpace(cm3["ConnectionStrings:VendorMigrationDb"]));

            // 4) Explicit VendorMigrationDb is never overwritten by store even when Runtime key is blank.
            var explicitMig = LocalConnection("localhost", "SharedTargetDb");
            var cm4 = new ConfigurationManager();
            cm4.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir,
                ["DataProtection:KeysDirectory"] = relativeKeyDir,
                ["ConnectionStrings:VendorDb"] = "",
                [VendorSchemaUpdateOptions.MigrationConnectionKey] = explicitMig
            });
            await DatabaseRecoveryStartupConfiguration.ApplyAsync(
                cm4, cm4, TestContext.Current.CancellationToken,
                new TestHostEnvironment(Environments.Development, Path.Combine(root, "nonprod-content")));
            Assert.Equal(explicitMig, cm4[VendorSchemaUpdateOptions.MigrationConnectionKey]);
        }
        finally
        {
            TryDelete(root);
            TryDelete(fullKeyDir);
        }
    }

    [Theory]
    [InlineData("localhost", true)]
    [InlineData("localhost,1433", true)]
    [InlineData("localhost\\SQLEXPRESS", true)]
    [InlineData("tcp:localhost,1433", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("tcp:127.0.0.1,1433", true)]
    [InlineData("127.0.0.2,1433", true)]
    [InlineData("::1", true)]
    [InlineData("[::1],1433", true)]
    [InlineData(".", true)]
    [InlineData("(local)", true)]
    [InlineData("(localdb)\\MSSQLLocalDB", true)]
    [InlineData("sql-db.internal.customer.example", false)]
    [InlineData("remote-localhost.example.com", false)]
    [InlineData("sql.localhost.attacker.test", false)]
    [InlineData("192.168.10.44", false)]
    [InlineData("10.20.30.40,1433", false)]
    [InlineData("172.16.0.9", false)]
    public void TlsPolicy_ValidatesServerCertificateForRemoteTargetsOnly_BypassingLocalLoopback(string server, bool isLocal)
    {
        Assert.Equal(isLocal, RecoveryConnectionStrings.IsLocalDataSource(server));
        Assert.False(RecoveryConnectionStrings.IsLocalDataSource(string.Empty));
        Assert.False(RecoveryConnectionStrings.IsLocalDataSource("   "));
        Assert.False(RecoveryConnectionStrings.IsLocalDataSource(null));

        var built = RecoveryConnectionStrings.Build(server, "VendorDb", "sql", "rt_u", null, 5, pooling: false);
        Assert.True(built.Encrypt);
        Assert.Equal(isLocal, built.TrustServerCertificate);
        // Persisting and re-reading (what /connection/save and EnsureAsync publish) keeps TLS policy.
        var roundTrip = new SqlConnectionStringBuilder(built.ConnectionString);
        Assert.Equal(isLocal, roundTrip.TrustServerCertificate);
        Assert.True(roundTrip.Encrypt);

        var dba = RecoveryConnectionStrings.BuildSetupMaster(server, integratedSecurity: false, userName: "setup_dba", password: "pw-value");
        Assert.True(dba.Encrypt);
        Assert.Equal(isLocal, dba.TrustServerCertificate);
        Assert.False(dba.Pooling);
        Assert.Equal("master", dba.InitialCatalog);

        RecoveryConnectionStrings.ApplyTlsPolicy(dba);
        Assert.Equal(isLocal, dba.TrustServerCertificate);
    }

    [Fact]
    public async Task AdminDiagnose_IgnoresRequestServer_UsesTrustedTargetWithoutPublicAllowlist_ButKeepsFormatValidation()
    {
        var body = new DatabaseDiagnoseRequest("evil-external.example", "OtherDatabase", "sql", "body_user", "pw_b", null);
        var built = DatabaseRecoveryEndpoints.BuildAdminDiagnoseRequest(
            body, "configured-sql.customer.corp", "ConfiguredVendorDb", "sql", "configured_user", "pw_cfg");

        Assert.Equal("configured-sql.customer.corp", built.Server);
        Assert.Equal("ConfiguredVendorDb", built.Database);
        Assert.Equal("configured_user", built.UserName);
        Assert.Equal("pw_cfg", built.Password);

        // Public pre-login allowlist rejects that remote host; trusted-target path accepts its format.
        Assert.False(RecoveryInputValidator.TryValidateTarget(
            built.Server, built.Database, new ConfigurationBuilder().Build(), out _, out _, out _));
        Assert.True(RecoveryInputValidator.TryValidateTrustedTarget(
            built.Server, built.Database, out var vs, out var vd, out var err));
        Assert.Equal("configured-sql.customer.corp", vs);
        Assert.Equal("ConfiguredVendorDb", vd);
        Assert.Null(err);

        // Format validation is still enforced on trusted target.
        Assert.False(RecoveryInputValidator.TryValidateTrustedTarget("sql;DROP", "VendorDb", out _, out _, out _));
        Assert.False(RecoveryInputValidator.TryValidateTrustedTarget("remote.test", "Db;DROP", out _, out _, out _));
        Assert.False(RecoveryInputValidator.TryValidateTrustedTarget("bad\nhost", "VendorDb", out _, out _, out _));
        Assert.False(RecoveryInputValidator.TryValidateTrustedTarget(new string('a', 300), "VendorDb", out _, out _, out _));
        Assert.False(RecoveryInputValidator.TryValidateTrustedTarget("sql.internal", new string('b', 129), out _, out _, out _));
        Assert.False(RecoveryInputValidator.TryValidateTrustedTarget("", "VendorDb", out _, out _, out _));

        // Diagnoser called with trustConfiguredTarget:false rejects non-allowlisted host with 4 config_invalid stages,
        // while trustConfiguredTarget:true passes target validation and reaches network stage.
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        var diagnoser = new DatabaseRecoveryDiagnoser(config);
        var publicRequest = new DatabaseDiagnoseRequest("unresolvable-host-1026.invalid", "ConfiguredVendorDb", "sql", "admin_login", "pw123x", null);
        var publicResult = await diagnoser.DiagnoseAsync(publicRequest, TestContext.Current.CancellationToken, trustConfiguredTarget: false);
        Assert.All(publicResult.Stages, s => Assert.Equal(ErrorCatalog.ConfigInvalid, s.Code));
        Assert.All(publicResult.Stages, s => Assert.Equal("failed", s.Status));

        var trustedResult = await diagnoser.DiagnoseAsync(publicRequest, TestContext.Current.CancellationToken, trustConfiguredTarget: true);
        Assert.Equal("network", trustedResult.Stages[0].Stage);
        Assert.Equal("failed", trustedResult.Stages[0].Status);
        Assert.NotEqual(ErrorCatalog.ConfigInvalid, trustedResult.Stages[0].Code);
        Assert.All(trustedResult.Stages.Skip(1), s => Assert.Equal("not_reached", s.Status));
    }

    [Fact]
    public void RuntimePrivilegePolicy_RejectsPrivilegedRolesAndDirectDdlOrControlGrants_AndRequiresReadWrite()
    {
        var clean = new RuntimePrivilegeProbe(
            PrivilegedServerRoles: [],
            PrivilegedDatabaseRoles: [],
            DatabasePermissions: ["SELECT", "INSERT", "UPDATE"],
            ServerPermissions: [],
            IsDbDataReader: true,
            IsDbDataWriter: true);
        Assert.True(RecoveryRuntimePrivilegePolicy.Evaluate(clean).Allowed);

        // Every forbidden role category that used to slip past sysadmin/db_owner/db_ddladmin check:
        foreach (var badDbRole in new[] { "db_securityadmin", "db_accessadmin", "db_backupoperator" })
        {
            var p = clean with { PrivilegedDatabaseRoles = [badDbRole] };
            var verdict = RecoveryRuntimePrivilegePolicy.Evaluate(p);
            Assert.False(verdict.Allowed);
            Assert.Contains(badDbRole, verdict.MessageFa, StringComparison.Ordinal);
            Assert.Contains("db_datareader", verdict.MessageFa, StringComparison.Ordinal);
        }

        foreach (var badServerRole in new[] { "securityadmin", "serveradmin", "diskadmin", "bulkadmin" })
        {
            var p = clean with { PrivilegedServerRoles = [badServerRole] };
            Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(p).Allowed);
        }

        // Direct GRANT of DDL or CONTROL without membership in any forbidden database role (architecture finding 6).
        // Each permission under test is isolated in DatabasePermissions (no shared CREATE TABLE) with clean reader/writer kept.
        foreach (var badPerm in new[] { "CREATE TABLE", "CREATE PROCEDURE", "ALTER", "ALTER ANY SCHEMA", "CONTROL", "TAKE OWNERSHIP", "BACKUP DATABASE" })
        {
            var p = clean with { DatabasePermissions = ["SELECT", badPerm] };
            Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(p).Allowed, $"Forbidden DB permission not refused independently: {badPerm}");
        }

        // Each forbidden server permission is isolated too (real sys.fn_builtin_permissions SERVER names that policy forbids):
        foreach (var badServerPerm in new[] { "CONTROL SERVER", "ALTER ANY LOGIN", "ALTER ANY SERVER ROLE", "CREATE ANY DATABASE", "CREATE ENDPOINT", "IMPERSONATE ANY LOGIN" })
        {
            var p = clean with { ServerPermissions = ["CONNECT SQL", "VIEW ANY DATABASE", badServerPerm] };
            Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(p).Allowed, $"Forbidden server permission not refused independently: {badServerPerm}");
        }

        Assert.True(RecoveryRuntimePrivilegePolicy.Evaluate(clean with { ServerPermissions = ["CONNECT SQL", "VIEW ANY DATABASE"] }).Allowed);

        // ALTER ANY LOGIN / CONTROL SERVER / CREATE LOGIN at server scope refused too.
        Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(clean with { ServerPermissions = ["ALTER ANY LOGIN"] }).Allowed);
        Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(clean with { ServerPermissions = ["CONTROL SERVER"] }).Allowed);
        Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(clean with { ServerPermissions = ["CREATE LOGIN"] }).Allowed);

        // Missing data-write is refused with least-privilege guidance; reader+writer with only direct SELECT/INSERT/UPDATE passes.
        var noWrite = clean with { IsDbDataWriter = false, DatabasePermissions = ["SELECT"] };
        var noWriteVerdict = RecoveryRuntimePrivilegePolicy.Evaluate(noWrite);
        Assert.False(noWriteVerdict.Allowed);
        Assert.Contains("db_datawriter", noWriteVerdict.MessageFa, StringComparison.Ordinal);

        var grantsOnly = clean with { IsDbDataReader = false, IsDbDataWriter = false };
        Assert.True(RecoveryRuntimePrivilegePolicy.Evaluate(grantsOnly).Allowed);

        Assert.Contains("IS_SRVROLEMEMBER", RecoveryRuntimePrivilegePolicy.BuildProbeSql(), StringComparison.Ordinal);
        Assert.Contains("sys.fn_my_permissions", RecoveryRuntimePrivilegePolicy.BuildProbeSql(), StringComparison.Ordinal);
    }

    [Fact]
    public void RuntimePrivilegeProbe_QueriesSchemaAndObjectPermissions_AndRejectsElevatedGrantsWithoutBreakingReaderWriter()
    {
        var sql = RecoveryRuntimePrivilegePolicy.BuildProbeSql();
        Assert.Contains("IS_SRVROLEMEMBER", sql, StringComparison.Ordinal);
        Assert.Contains("sys.fn_my_permissions", sql, StringComparison.Ordinal);
        Assert.Contains("sys.database_permissions", sql, StringComparison.Ordinal);
        Assert.Contains("dp.class IN (3, 1)", sql, StringComparison.Ordinal);
        Assert.Contains("dp.state IN (N'G', N'W')", sql, StringComparison.Ordinal);
        Assert.Contains("DATABASE_PRINCIPAL_ID()", sql, StringComparison.Ordinal);
        Assert.Contains("N'CONTROL'", sql, StringComparison.Ordinal);
        Assert.Contains("N'TAKE OWNERSHIP'", sql, StringComparison.Ordinal);

        // Plain db_datareader + db_datawriter probe rows (DatabasePermissions SELECT/INSERT/UPDATE, reader/writer flags)
        // remain allowed without requiring DENY UPDATE on the audit table or VendorAuditAppendOnly membership.
        var clean = new RuntimePrivilegeProbe([], [], ["SELECT", "INSERT", "UPDATE"], [], true, true);
        Assert.True(RecoveryRuntimePrivilegePolicy.Evaluate(clean).Allowed);

        // Elevated schema/object grants surfaced into DatabasePermissions are refused even when data read/write is fine.
        foreach (var elevated in new[] { "CONTROL", "ALTER", "TAKE OWNERSHIP", "ALTER ANY SCHEMA", "CREATE TABLE", "CREATE PROCEDURE" })
        {
            var probe = clean with { DatabasePermissions = ["SELECT", "INSERT", "UPDATE", elevated] };
            var verdict = RecoveryRuntimePrivilegePolicy.Evaluate(probe);
            Assert.False(verdict.Allowed);
            Assert.Contains("CONTROL/ALTER/CREATE", verdict.MessageFa, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ProductionAdmission_AndCheckpointStartup_KeepBlankVendorDbHostUp_DataClosed_AndRecoveryOpen()
    {
        var root = NewTempDir("prod-blank-adm");
        try
        {
            var storeDir = Path.Combine(root, "store");
            var keysDir = Path.Combine(root, "keys");
            var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:VendorDb"] = "",
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir
            }).Build();
            using var dp = BuildDataProtection(keysDir);
            var store = new DatabaseRecoveryStore(dp.GetRequiredService<IDataProtectionProvider>(), cfg);

            var health = new VendorAuditCheckpointHealthState();
            var admission = new DatabaseRecoveryAuditAdmissionState();
            var prodEnv = new TestHostEnvironment(Environments.Production, Path.Combine(root, "content"));
            var startup = new DatabaseRecoveryAuditCheckpointStartupService(
                prodEnv, health, TimeProvider.System,
                _ => throw new InvalidOperationException("checkpoint operation must not run for blank Runtime CS"),
                NullLogger<DatabaseRecoveryAuditCheckpointStartupService>.Instance,
                admission, cfg);

            // Must NOT abort startup for missing Runtime CS (thread [11]).
            await startup.StartAsync(TestContext.Current.CancellationToken);
            Assert.NotNull(health.Snapshot().LastFailureType);
            Assert.Equal(DatabaseRecoveryAuditCheckpointStartupService.MissingRuntimeHealthFailure, health.Snapshot().LastFailureType);
            Assert.True(admission.RequiresAuditVerification);

            await using var app = await StartAdmissionHostAsync(prodEnv, cfg, store, admission);
            using var client = app.GetTestClient();

            await AssertBusinessBlockedAsync(client);
            using var recoveryStatus = await client.GetAsync(DatabaseRecoveryEndpoints.StatusPath);
            Assert.Equal(HttpStatusCode.OK, recoveryStatus.StatusCode); // Real admission gate passes /api/system/* through.
            using var authMe = await client.GetAsync("/api/auth/me");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, authMe.StatusCode); // Normal /api/auth/* stays closed until independent checkpoint verified.

            // Integrity errors still fail closed on startup (never downgraded to recovery deferral).
            var nonBlankCfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:VendorDb"] = LocalConnection("127.0.0.1,1", "NonBlankProdDb")
            }).Build();
            var integrityAdmission = new DatabaseRecoveryAuditAdmissionState();
            var integrityStartup = new DatabaseRecoveryAuditCheckpointStartupService(
                prodEnv, new VendorAuditCheckpointHealthState(), TimeProvider.System,
                _ => throw new VendorAuditChainIntegrityException("chain-fork-detected"),
                NullLogger<DatabaseRecoveryAuditCheckpointStartupService>.Instance,
                integrityAdmission, nonBlankCfg);
            await Assert.ThrowsAsync<VendorAuditChainIntegrityException>(() =>
                integrityStartup.StartAsync(TestContext.Current.CancellationToken));
            Assert.True(integrityAdmission.HasIntegrityFailure);
            Assert.True(integrityAdmission.RequiresAuditVerification);
            integrityAdmission.MarkVerified(); // Must be a no-op once integrity failure was seen.
            Assert.True(integrityAdmission.RequiresAuditVerification);

            // Non-SQL unexpected errors still fail closed with stable, secret-free StartupFailureMessage.
            var nonSqlStartup = new DatabaseRecoveryAuditCheckpointStartupService(
                prodEnv, new VendorAuditCheckpointHealthState(), TimeProvider.System,
                _ => throw new InvalidOperationException("xyz-canary-7"),
                NullLogger<DatabaseRecoveryAuditCheckpointStartupService>.Instance,
                new DatabaseRecoveryAuditAdmissionState(), nonBlankCfg);
            var nonSqlEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                nonSqlStartup.StartAsync(TestContext.Current.CancellationToken));
            Assert.Equal(DatabaseRecoveryAuditCheckpointStartupService.StartupFailureMessage, nonSqlEx.Message);
            Assert.DoesNotContain("xyz-canary-7", nonSqlEx.Message, StringComparison.Ordinal);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ProductionAdmission_HoldsNormalTrafficAfterSqlOutageUntilPostReconnectAuditCheckpointVerified()
    {
        var root = NewTempDir("prod-outage-adm");
        try
        {
            var runtimeCs = LocalConnection("127.0.0.1,1433", "VendorProdDb");
            var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:VendorDb"] = runtimeCs,
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = Path.Combine(root, "store")
            }).Build();
            using var dp = BuildDataProtection(Path.Combine(root, "keys"));
            var store = new DatabaseRecoveryStore(dp.GetRequiredService<IDataProtectionProvider>(), cfg);
            var health = new VendorAuditCheckpointHealthState();
            var admission = new DatabaseRecoveryAuditAdmissionState();
            var prodEnv = new TestHostEnvironment(Environments.Production, Path.Combine(root, "content"));

            // Startup sees SQL Server unavailable -> checkpoint deferred (no exception, host stays up), admission closed.
            await new DatabaseRecoveryAuditCheckpointStartupService(
                prodEnv, health, TimeProvider.System,
                _ => throw DatabaseRecoveryUnitTests.CreateSqlException(53, "raw sql canary message that must never leak"),
                NullLogger<DatabaseRecoveryAuditCheckpointStartupService>.Instance,
                admission, cfg).StartAsync(TestContext.Current.CancellationToken);
            Assert.True(admission.RequiresAuditVerification);

            var verifyCalls = 0;
            var sqlStillDown = true;
            Task CheckpointProbe(CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                verifyCalls++;
                if (sqlStillDown)
                {
                    throw new AggregateException(DatabaseRecoveryUnitTests.CreateSqlException(53, "still offline"));
                }

                return Task.CompletedTask;
            }

            var retryService = new DatabaseRecoveryAuditCheckpointRetryService(
                scopeFactory: null, health, TimeProvider.System, cfg, admission,
                NullLogger<DatabaseRecoveryAuditCheckpointRetryService>.Instance,
                TimeSpan.FromMinutes(5), CheckpointProbe);

            Assert.True(retryService.ShouldAttemptNow());

            await using var app = await StartAdmissionHostAsync(prodEnv, cfg, store, admission);
            using var client = app.GetTestClient();

            // Deferred at startup -> business closed (503 database_unavailable, 12 keys, no-store), recovery reachable.
            await AssertBusinessBlockedAsync(client);
            using (var r = await client.GetAsync(DatabaseRecoveryEndpoints.StatusPath))
            {
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            }

            // SQL still down at first background attempt -> stays closed.
            await retryService.RunOnceAsync(TestContext.Current.CancellationToken);
            Assert.Equal(1, verifyCalls);
            await AssertBusinessBlockedAsync(client);

            // SQL Server comes back AND audit chain/checkpoint verifies -> admission opens automatically (review arch #3).
            sqlStillDown = false;
            await retryService.RunOnceAsync(TestContext.Current.CancellationToken);
            Assert.Equal(2, verifyCalls);
            Assert.False(admission.RequiresAuditVerification);
            Assert.Null(health.Snapshot().LastFailureType);
            using (var openBusiness = await client.GetAsync("/api/customers"))
            {
                Assert.Equal(HttpStatusCode.OK, openBusiness.StatusCode);
            }

            // Integrity tampering detected during a later deferred verification keeps admission closed permanently.
            var tamperAdmission = new DatabaseRecoveryAuditAdmissionState();
            var tamperRetry = new DatabaseRecoveryAuditCheckpointRetryService(
                null, new VendorAuditCheckpointHealthState(), TimeProvider.System, cfg, tamperAdmission,
                NullLogger<DatabaseRecoveryAuditCheckpointRetryService>.Instance,
                TimeSpan.FromMinutes(5),
                _ => throw new VendorAuditChainIntegrityException("chain-fork-detected"));
            tamperAdmission.MarkDeferred();
            await tamperRetry.RunOnceAsync(TestContext.Current.CancellationToken);
            Assert.True(tamperAdmission.HasIntegrityFailure);
            Assert.True(tamperAdmission.RequiresAuditVerification);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task RecoveryAudit_FallsBackToLocalAudit_WhenTargetConnectionFails_HonestlyReportingAuditRecordedFalse()
    {
        var root = NewTempDir("audit-local-fb");
        try
        {
            using var dp = BuildDataProtection(Path.Combine(root, "keys"));
            var storeDir = Path.Combine(root, "store");
            var store = new DatabaseRecoveryStore(
                dp.GetRequiredService<IDataProtectionProvider>(),
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir
                }).Build());

            var services = new ServiceCollection().AddLogging().BuildServiceProvider();
            var ctx = new DefaultHttpContext
            {
                RequestServices = services,
                Response = { Body = new MemoryStream() }
            };

            // 127.0.0.1 port 1 refuses TCP immediately (no SQL Server listening) -> target audit fails without hanging.
            var unreachableTargetBuilder = new SqlConnectionStringBuilder
            {
                DataSource = "127.0.0.1,1",
                InitialCatalog = "UnreachableTargetDb",
                IntegratedSecurity = true,
                Encrypt = true,
                TrustServerCertificate = true,
                Pooling = false,
                ConnectTimeout = 2
            };
            var targetCs = unreachableTargetBuilder.ConnectionString;

            var result = await RecoveryAuditRecorder.TryRecordAsync(
                ctx, store, "apply-migrations", "Applied", "vendor.database.recovery.apply",
                targetConnectionString: targetCs);
            Assert.False(result.AuditRecorded);
            Assert.True(result.LocalAuditRecorded);

            var auditFile = Path.Combine(storeDir, DatabaseRecoveryStore.LocalAuditFileName);
            Assert.True(File.Exists(auditFile));
            var auditText = await File.ReadAllTextAsync(auditFile);
            Assert.DoesNotContain(targetCs, auditText, StringComparison.Ordinal);
            Assert.DoesNotContain("UnreachableTargetDb", auditText, StringComparison.Ordinal);
            Assert.DoesNotContain("canary", auditText, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith(".audit", auditFile, StringComparison.Ordinal);
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(auditFile));
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void TargetAuditScopeFactory_BindsIVendorAuditWriterToTarget_AndNeverResolvesHostAuditWriter()
    {
        var hostAuditResolved = false;
        var markerTimeProvider = TimeProvider.System;
        using var innerProvider = BuildServiceProviderWithHostTrap(
            markerTimeProvider,
            () =>
            {
                hostAuditResolved = true;
                throw new InvalidOperationException("Host DI IVendorAuditWriter must never be resolved by recovery apply.");
            });

        var innerScopeFactory = innerProvider.GetRequiredService<IServiceScopeFactory>();
        var targetFactory = new TargetAuditScopeFactory(
            innerScopeFactory,
            LocalConnection("localhost", "TargetOnlyDb"),
            TimeProvider.System);

        using (var scope = targetFactory.CreateScope())
        {
            var audit = scope.ServiceProvider.GetRequiredService<IVendorAuditWriter>();
            Assert.NotNull(audit);
            Assert.IsType<TargetBoundAuditWriter>(audit);
            Assert.False(hostAuditResolved);
            // Non-audit services delegate to inner scope untouched.
            Assert.Same(markerTimeProvider, scope.ServiceProvider.GetRequiredService<TimeProvider>());
        }

        Assert.False(hostAuditResolved);
        Assert.True(VendorSchemaEndpoints.IsGuardedPath("/api/customers"));
        Assert.False(VendorSchemaEndpoints.IsGuardedPath(DatabaseRecoveryEndpoints.StatusPath));
    }

    [Fact]
    public async Task DatabaseStatusHandoff_UsesSavedRecoveryTarget_AndStopsOnExplicitMismatchWithoutTouchingSql()
    {
        var root = NewTempDir("db-status-handoff");
        try
        {
            var keyDir = Path.Combine(root, "keys");
            var storeDir = Path.Combine(root, "store");
            Directory.CreateDirectory(keyDir);
            using var dp = BuildDataProtection(keyDir);
            var writerCfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir
            }).Build();
            var store = new DatabaseRecoveryStore(dp.GetRequiredService<IDataProtectionProvider>(), writerCfg);
            var savedRt = LocalConnection("localhost", "RecoveredStatusDb");
            await store.SaveRuntimeConnectionAsync(savedRt, null, TestContext.Current.CancellationToken);

            var cm = new ConfigurationManager();
            cm.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir,
                ["DataProtection:KeysDirectory"] = keyDir,
                ["ConnectionStrings:VendorDb"] = ""
            });
            await DatabaseRecoveryStartupConfiguration.ApplyAsync(
                cm, cm, TestContext.Current.CancellationToken,
                new TestHostEnvironment(Environments.Staging, Path.Combine(root, "content")));
            Assert.Equal(savedRt, cm["ConnectionStrings:VendorDb"]);

            // Saved target is inherited when VendorDb was blank; mismatched --expect-* stops with Refused before SQL opens.
            using (var sp = new ServiceCollection().BuildServiceProvider())
            {
                var sw = new StringWriter();
                var outcome = await VendorDatabaseCommand.RunAsync(
                    sp, cm,
                    ["database-status", "--expect-server=other-server.internal", "--expect-database=DifferentDb"],
                    sw, TestContext.Current.CancellationToken, NullLogger.Instance);
                Assert.Equal(VendorDatabaseCommandOutcome.Refused, outcome);
                var output = sw.ToString();
                Assert.Contains("server=localhost", output, StringComparison.Ordinal);
                Assert.Contains("database=RecoveredStatusDb", output, StringComparison.Ordinal);
            }

            // When explicit VendorDb points to a different DB, the mismatch is detected (never silently inspects wrong DB).
            var cmExplicit = new ConfigurationManager();
            var otherExplicit = LocalConnection("operator-explicit-db.test", "ExplicitDb");
            cmExplicit.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir,
                ["DataProtection:KeysDirectory"] = keyDir,
                ["ConnectionStrings:VendorDb"] = otherExplicit
            });
            await DatabaseRecoveryStartupConfiguration.ApplyAsync(
                cmExplicit, cmExplicit, TestContext.Current.CancellationToken,
                new TestHostEnvironment(Environments.Staging, Path.Combine(root, "content")));
            Assert.Equal(otherExplicit, cmExplicit["ConnectionStrings:VendorDb"]);
        }
        finally
        {
            TryDelete(root);
        }
    }

    // ===================== helpers =====================

    private static void AssertStatusShape(JsonElement root, bool readable, bool storeUnreadable, long expectedRevision)
    {
        Assert.Equal(SixStatusFields.Length, root.EnumerateObject().Count());
        foreach (var name in SixStatusFields)
        {
            Assert.True(root.TryGetProperty(name, out _), $"Missing status field {name}");
        }

        Assert.Equal(readable, root.GetProperty("readable").GetBoolean());
        Assert.Equal(storeUnreadable, root.GetProperty("storeUnreadable").GetBoolean());
        Assert.Equal(expectedRevision, root.GetProperty("revision").GetInt64());
    }

    private static async Task AssertBusinessBlockedAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/customers");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.StartsWith("application/problem+json", response.Content.Headers.ContentType?.ToString(), StringComparison.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(ErrorCatalog.DatabaseUnavailable, doc.RootElement.GetProperty("errorCode").GetString());
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("userMessage").GetString()));
        Assert.DoesNotContain("raw sql canary", doc.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<WebApplication> StartAdmissionHostAsync(
        IHostEnvironment environment,
        IConfiguration configuration,
        IDatabaseRecoveryStore store,
        DatabaseRecoveryAuditAdmissionState admission)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = environment.EnvironmentName,
            ApplicationName = typeof(DatabaseRecoveryReviewFixTests).Assembly.GetName().Name,
            ContentRootPath = Path.GetTempPath()
        });
        builder.WebHost.UseTestServer();
        builder.WebHost.UseSetting("ContentRoot", Path.GetTempPath());
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddConfiguration(configuration);
        builder.Services.AddLogging();
        builder.Services.AddRouting();
        builder.Services.AddSingleton(admission);
        builder.Services.AddSingleton(store);

        var app = builder.Build();
        app.UseDatabaseRecoveryAuditAdmission();
        app.MapGet("/api/customers", () => Results.Ok(new { ok = true }));
        app.MapGet("/api/auth/me", () => Results.Ok(new { auth = true }));
        app.MapGet(DatabaseRecoveryEndpoints.StatusPath, () => Results.Ok(new
        {
            hasSavedConnection = false,
            hasSavedMigrationConnection = false,
            updatedAtUtc = (DateTimeOffset?)null,
            readable = true,
            storeUnreadable = false,
            revision = 0L
        }));
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    private static WebApplicationFactory<Program> CreateProgramFactory(string root)
    {
        var storeDir = Path.Combine(root, "store");
        var keysDir = Path.Combine(root, "dp-keys");
        return new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
        {
            webHost.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:VendorDb"] = LocalConnection("localhost,1", "StartupNoConnectDb"),
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir,
                ["DataProtection:KeysDirectory"] = keysDir,
                ["SchemaUpdate:Mode"] = "Confirm"
            }));
            webHost.ConfigureTestServices(services =>
            {
                services.RemoveAll<IHostedService>();
                services.RemoveAll<VendorDatabaseRecoveryChallenge>();
                services.AddSingleton(new VendorDatabaseRecoveryChallenge(FixedChallenge));
                services.AddSingleton<IStartupFilter, LoopbackStartupFilter>();
            });
        });
    }

    private sealed class LoopbackStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                app.Use(async (context, nextMiddleware) =>
                {
                    context.Connection.RemoteIpAddress = IPAddress.Loopback;
                    context.Connection.LocalIpAddress = IPAddress.Loopback;
                    await nextMiddleware(context);
                });
                next(app);
            };
    }

    private static ServiceProvider BuildServiceProviderWithHostTrap(TimeProvider timeProvider, Func<IVendorAuditWriter> trapFactory)
    {
        var sc = new ServiceCollection();
        sc.AddSingleton(timeProvider);
        sc.AddScoped<IVendorAuditWriter>(_ => trapFactory());
        return sc.BuildServiceProvider();
    }

    private static string LocalConnection(string server, string database)
    {
        return new SqlConnectionStringBuilder
        {
            DataSource = server,
            InitialCatalog = database,
            IntegratedSecurity = true,
            Encrypt = true,
            TrustServerCertificate = true,
            Pooling = false,
            ConnectTimeout = 5
        }.ConnectionString;
    }

    private static ServiceProvider BuildDataProtection(string keysDir)
    {
        Directory.CreateDirectory(keysDir);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection()
            .SetApplicationName("Faranou.Vendor.ControlPlane")
            .PersistKeysToFileSystem(new DirectoryInfo(keysDir));
        return services.BuildServiceProvider();
    }

    private static string NewTempDir(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), $"faranou-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best-effort temp cleanup.
        }
    }

    private sealed class TestHostEnvironment(string environmentName, string contentRoot) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Vendor.Host.Tests";
        public string ContentRootPath { get; set; } = contentRoot;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
