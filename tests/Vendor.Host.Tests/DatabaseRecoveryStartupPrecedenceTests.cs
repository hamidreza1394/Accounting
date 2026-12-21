using System.Text;
using Faranou.Vendor.Host.DatabaseRecovery;
using Faranou.Vendor.Host.Schema;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Thread [GvF85] regression tests: DatabaseRecoveryStartupConfiguration.ApplyAsync keeps explicit
/// ConnectionStrings:VendorDb and ConnectionStrings:VendorMigrationDb on a separate configurationBuilder
/// even when the recovery store is corrupt, unreadable or Data Protection setup fails — and still loads a
/// matching saved Migration connection for a healthy store when VendorMigrationDb is not explicit.
/// None of these tests is skipped and none touches SQL Server.
/// </summary>
public sealed class DatabaseRecoveryStartupPrecedenceTests
{
    [Fact]
    public async Task CorruptStore_WithExplicitRuntimeOnSeparateBuilder_KeepsExplicitRuntime()
    {
        var root = NewTempDir("explicit-rt-corrupt");
        try
        {
            var storeDir = Path.Combine(root, "store");
            var keysDir = Path.Combine(root, "keys");
            await SeedHealthyStoreAsync(storeDir, keysDir, "localhost", "StoreDbCorrupt1");
            var corruptBytes = Encoding.UTF8.GetBytes("garbage-unreadable-ciphertext-corrupt-1");
            await File.WriteAllBytesAsync(Path.Combine(storeDir, DatabaseRecoveryStore.ProtectedFileName), corruptBytes);

            var explicitRt = Connection("localhost", "OperatorExplicitDb1", "operator_rt_explicit", "ExplicitPw_1026!Aa");
            var current = BuildCurrentConfig(storeDir, keysDir, explicitRt, explicitMigration: null);
            var builderOut = new ConfigurationBuilder(); // Separate builder, just like DatabaseRecoveryUnitTests.cs:484-490.

            await DatabaseRecoveryStartupConfiguration.ApplyAsync(
                builderOut, current, TestContext.Current.CancellationToken,
                new TestHostEnvironment(Environments.Staging, Path.Combine(root, "content")));

            var output = builderOut.Build();
            Assert.Equal(explicitRt, output["ConnectionStrings:VendorDb"]);
            Assert.True(string.IsNullOrWhiteSpace(output[VendorSchemaUpdateOptions.MigrationConnectionKey]));
            // Corrupt store was NOT auto-quarantined or replaced.
            Assert.Equal(corruptBytes, await File.ReadAllBytesAsync(Path.Combine(storeDir, DatabaseRecoveryStore.ProtectedFileName)));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task CorruptStore_WithExplicitMigration_KeepsExplicitMigration()
    {
        var root = NewTempDir("explicit-mig-corrupt");
        try
        {
            var storeDir = Path.Combine(root, "store");
            var keysDir = Path.Combine(root, "keys");
            await SeedHealthyStoreAsync(storeDir, keysDir, "localhost", "StoreDbCorrupt2");
            await File.WriteAllBytesAsync(
                Path.Combine(storeDir, DatabaseRecoveryStore.ProtectedFileName),
                Encoding.UTF8.GetBytes("garbage-unreadable-ciphertext-corrupt-2"));

            var explicitMig = Connection("localhost", "OperatorMigDb2", "operator_mig_explicit", "ExplicitMigPw_1026!Bb");

            // Case A: explicit Migration only (blank Runtime) -> reaches LoadAsync, fails with store_unreadable, explicit Migration survives.
            var currentMigOnly = BuildCurrentConfig(storeDir, keysDir, vendorDb: "", explicitMigration: explicitMig);
            var builderMig = new ConfigurationBuilder();
            await DatabaseRecoveryStartupConfiguration.ApplyAsync(
                builderMig, currentMigOnly, TestContext.Current.CancellationToken,
                new TestHostEnvironment(Environments.Staging, Path.Combine(root, "content")));
            var outMig = builderMig.Build();
            Assert.Equal(explicitMig, outMig[VendorSchemaUpdateOptions.MigrationConnectionKey]);
            Assert.True(string.IsNullOrWhiteSpace(outMig["ConnectionStrings:VendorDb"]));

            // Case B: both explicit values present -> both survive untouched.
            var explicitRt = Connection("localhost", "OperatorExplicitDb2", "operator_rt_explicit", "ExplicitPw_1026!Cc");
            var currentBoth = BuildCurrentConfig(storeDir, keysDir, explicitRt, explicitMig);
            var builderBoth = new ConfigurationBuilder();
            await DatabaseRecoveryStartupConfiguration.ApplyAsync(
                builderBoth, currentBoth, TestContext.Current.CancellationToken,
                new TestHostEnvironment(Environments.Staging, Path.Combine(root, "content")));
            var outBoth = builderBoth.Build();
            Assert.Equal(explicitRt, outBoth["ConnectionStrings:VendorDb"]);
            Assert.Equal(explicitMig, outBoth[VendorSchemaUpdateOptions.MigrationConnectionKey]);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task UnreadableStore_FileReadError_WithBothExplicit_KeepsBothExplicitValues()
    {
        var root = NewTempDir("explicit-both-fileerr");
        try
        {
            // StoreDirectory points to an existing FILE -> LoadAsync fails with file_system_error for root and non-root.
            var fileAsStoreDir = Path.Combine(root, "not-a-store-directory.dat");
            await File.WriteAllBytesAsync(fileAsStoreDir, Encoding.UTF8.GetBytes("sentinel-bytes-not-dir"));
            var keysDir = Path.Combine(root, "keys");

            var explicitRt = Connection("localhost", "ExplicitBothRtDb", "explicit_rt_both", "ExplicitRt_1026!Dd");
            var explicitMig = Connection("localhost", "ExplicitBothRtDb", "explicit_mig_both", "ExplicitMig_1026!Ee");

            // Case A: VendorDb explicit, VendorMigrationDb blank -> runs LoadAsync, hits catch with file_system_error.
            var currentRtOnly = BuildCurrentConfig(fileAsStoreDir, keysDir, explicitRt, explicitMigration: null);
            var builderRt = new ConfigurationBuilder();
            await DatabaseRecoveryStartupConfiguration.ApplyAsync(
                builderRt, currentRtOnly, TestContext.Current.CancellationToken,
                new TestHostEnvironment(Environments.Staging, Path.Combine(root, "content")));
            Assert.Equal(explicitRt, builderRt.Build()["ConnectionStrings:VendorDb"]);

            // Case B: both explicit -> both preserved on separate builder.
            var currentBoth = BuildCurrentConfig(fileAsStoreDir, keysDir, explicitRt, explicitMig);
            var builderBoth = new ConfigurationBuilder();
            await DatabaseRecoveryStartupConfiguration.ApplyAsync(
                builderBoth, currentBoth, TestContext.Current.CancellationToken,
                new TestHostEnvironment(Environments.Staging, Path.Combine(root, "content")));
            Assert.Equal(explicitRt, builderBoth.Build()["ConnectionStrings:VendorDb"]);
            Assert.Equal(explicitMig, builderBoth.Build()[VendorSchemaUpdateOptions.MigrationConnectionKey]);

            // Sentinel file never touched.
            Assert.Equal("sentinel-bytes-not-dir", await File.ReadAllTextAsync(fileAsStoreDir));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task DataProtectionDirectoryFailure_WithExplicitRuntimeOrMigration_KeepsExplicitValues()
    {
        var root = NewTempDir("dp-dir-failure");
        try
        {
            // DataProtection:KeysDirectory points to a regular file -> Directory.CreateDirectory throws inside try.
            var badKeyPath = Path.Combine(root, "keys-path-is-a-file.bin");
            await File.WriteAllBytesAsync(badKeyPath, Encoding.UTF8.GetBytes("key-dir-collision"));
            var storeDir = Path.Combine(root, "store");

            var explicitRt = Connection("localhost", "DpFailRtDb", "dp_fail_rt", "DpFailRt_1026!Ff");
            var explicitMig = Connection("localhost", "DpFailMigDb", "dp_fail_mig", "DpFailMig_1026!Gg");

            var currentRt = BuildCurrentConfig(storeDir, badKeyPath, explicitRt, explicitMigration: "");
            var builderRt = new ConfigurationBuilder();
            await DatabaseRecoveryStartupConfiguration.ApplyAsync(
                builderRt, currentRt, TestContext.Current.CancellationToken,
                new TestHostEnvironment(Environments.Staging, Path.Combine(root, "content")));
            Assert.Equal(explicitRt, builderRt.Build()["ConnectionStrings:VendorDb"]);

            var currentMig = BuildCurrentConfig(storeDir, badKeyPath, vendorDb: "", explicitMigration: explicitMig);
            var builderMig = new ConfigurationBuilder();
            await DatabaseRecoveryStartupConfiguration.ApplyAsync(
                builderMig, currentMig, TestContext.Current.CancellationToken,
                new TestHostEnvironment(Environments.Staging, Path.Combine(root, "content")));
            Assert.Equal(explicitMig, builderMig.Build()[VendorSchemaUpdateOptions.MigrationConnectionKey]);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task HealthyStore_WithExplicitRuntimeAndSameTargetSavedMigration_LoadsMatchingMigrationAndKeepsPrecedence()
    {
        var root = NewTempDir("explicit-rt-healthy-mig");
        try
        {
            var storeDir = Path.Combine(root, "store");
            var keysDir = Path.Combine(root, "keys");
            var (savedRt, savedMig) = await SeedHealthyStoreAsync(storeDir, keysDir, "localhost", "SharedHealthyDb");

            // Explicit Runtime on the SAME server/database as saved (different Runtime login) + blank explicit Migration.
            var explicitRt = Connection("localhost", "SharedHealthyDb", "operator_rt_same_target", "OperatorRt_1026!Hh");
            var current = BuildCurrentConfig(storeDir, keysDir, explicitRt, explicitMigration: "");
            var builderOut = new ConfigurationBuilder();

            await DatabaseRecoveryStartupConfiguration.ApplyAsync(
                builderOut, current, TestContext.Current.CancellationToken,
                new TestHostEnvironment(Environments.Staging, Path.Combine(root, "content")));

            var output = builderOut.Build();
            Assert.Equal(explicitRt, output["ConnectionStrings:VendorDb"]); // Explicit Runtime NEVER replaced by savedRt.
            Assert.NotEqual(savedRt, output["ConnectionStrings:VendorDb"]);
            Assert.Equal(savedMig, output[VendorSchemaUpdateOptions.MigrationConnectionKey]); // Matching saved Migration filled!

            // Precedence check: explicit VendorMigrationDb is NEVER overwritten even by a same-target saved Migration.
            var explicitMigOverride = Connection("localhost", "SharedHealthyDb", "operator_explicit_mig", "OperatorMig_1026!Ii");
            var currentExplicitMig = BuildCurrentConfig(storeDir, keysDir, vendorDb: "", explicitMigration: explicitMigOverride);
            var builderExplicitMig = new ConfigurationBuilder();
            await DatabaseRecoveryStartupConfiguration.ApplyAsync(
                builderExplicitMig, currentExplicitMig, TestContext.Current.CancellationToken,
                new TestHostEnvironment(Environments.Staging, Path.Combine(root, "content")));
            Assert.Equal(explicitMigOverride, builderExplicitMig.Build()[VendorSchemaUpdateOptions.MigrationConnectionKey]);
            Assert.Equal(savedRt, builderExplicitMig.Build()["ConnectionStrings:VendorDb"]); // Blank VendorDb still filled from store!
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static async Task<(string SavedRuntime, string SavedMigration)> SeedHealthyStoreAsync(
        string storeDir, string keysDir, string server, string database)
    {
        using var dp = BuildDataProtection(keysDir);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir,
            ["DataProtection:KeysDirectory"] = keysDir
        }).Build();
        var writerStore = new DatabaseRecoveryStore(dp.GetRequiredService<IDataProtectionProvider>(), config);
        var savedRt = Connection(server, database, "saved_rt_user", "SavedRtPw_1026!Mm");
        var savedMig = Connection(server, database, "saved_mig_user", "SavedMigPw_1026!Nn");
        await writerStore.SaveRuntimeConnectionAsync(savedRt, migrationConnection: null, CancellationToken.None);
        await writerStore.SaveMigrationConnectionAsync(savedMig, CancellationToken.None);
        return (savedRt, savedMig);
    }

    private static IConfiguration BuildCurrentConfig(
        string storeDir, string keysDir, string? vendorDb, string? explicitMigration)
    {
        var values = new Dictionary<string, string?>
        {
            [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir,
            ["DataProtection:KeysDirectory"] = keysDir
        };
        if (vendorDb is not null)
        {
            values["ConnectionStrings:VendorDb"] = vendorDb;
        }

        if (explicitMigration is not null)
        {
            values[VendorSchemaUpdateOptions.MigrationConnectionKey] = explicitMigration;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static string Connection(string server, string database, string user, string password) =>
        new SqlConnectionStringBuilder
        {
            DataSource = server,
            InitialCatalog = database,
            UserID = user,
            Password = password,
            Encrypt = true,
            TrustServerCertificate = true,
            Pooling = false,
            ConnectTimeout = 5
        }.ConnectionString;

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
            // Best-effort cleanup.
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
