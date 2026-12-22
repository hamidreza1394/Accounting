using Faranou.Vendor.Host.DatabaseRecovery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Thread [GvF83] regression tests: SaveRuntimeConnectionAsync and SaveMigrationConnectionAsync return
/// the exact Revision of the envelope committed by that same atomic _ioLock operation (never another
/// concurrent writer's revision read through a separate LoadAsync). None of these tests is skipped.
/// </summary>
public sealed class DatabaseRecoveryStoreRevisionTests
{
    [Fact]
    public async Task StoreSaves_ReturnExactRevisionOfEnvelopeTheyWrote_AndRejectStaleExpectedRevision()
    {
        var root = NewTempDir("store-rev-exact");
        try
        {
            using var dp = BuildDataProtection(Path.Combine(root, "keys"));
            var store = CreateStore(dp, Path.Combine(root, "store"));
            var ct = TestContext.Current.CancellationToken;

            var rtA = Connection("localhost", "RevisionDb", "runtime_user_a", "RuntimePw_1026!Aa");
            var rev1 = await store.SaveRuntimeConnectionAsync(rtA, migrationConnection: null, ct);
            Assert.True(rev1 > 0);
            var loaded1 = await store.LoadAsync(ct);
            Assert.NotNull(loaded1);
            Assert.Equal(rev1, DatabaseRecoveryStore.GetRevision(loaded1!));
            Assert.Equal(rtA, loaded1!.RuntimeConnection);

            var migA = Connection("localhost", "RevisionDb", "migration_user_a", "MigrationPw_1026!Bb");
            var rev2 = await store.SaveMigrationConnectionAsync(migA, ct);
            Assert.True(rev2 > rev1);
            var loaded2 = await store.LoadAsync(ct);
            Assert.Equal(rev2, DatabaseRecoveryStore.GetRevision(loaded2!));
            Assert.Equal(migA, loaded2!.MigrationConnection);
            Assert.Equal(rtA, loaded2.RuntimeConnection);

            var rtA2 = Connection("localhost", "RevisionDb", "runtime_user_a2", "RuntimePw_1026!Cc");
            var rev3 = await store.SaveRuntimeConnectionAsync(rtA2, migrationConnection: null, cancellationToken: ct);
            Assert.True(rev3 > rev2);
            var loaded3 = await store.LoadAsync(ct);
            Assert.Equal(rev3, DatabaseRecoveryStore.GetRevision(loaded3!));
            Assert.Equal(rtA2, loaded3!.RuntimeConnection);
            Assert.Equal(migA, loaded3.MigrationConnection); // Same target DB -> migration connection preserved.

            // Explicit expectedRevision succeeds with returned committed revision, then stale expectedRevision fails.
            var migB = Connection("localhost", "RevisionDb", "migration_user_b", "MigrationPw_1026!Dd");
            var rev4 = await store.SaveMigrationConnectionAsync(migB, ct, expectedRevision: rev3);
            Assert.True(rev4 > rev3);
            Assert.Equal(rev4, DatabaseRecoveryStore.GetRevision((await store.LoadAsync(ct))!));

            var stale = await Assert.ThrowsAsync<DatabaseRecoveryStoreException>(() =>
                store.SaveMigrationConnectionAsync(migA, ct, expectedRevision: rev3));
            Assert.Equal(DatabaseRecoveryStore.RevisionConflictCode, stale.Code);
            Assert.Equal(rev4, DatabaseRecoveryStore.GetRevision((await store.LoadAsync(ct))!));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ConcurrentRuntimeSaves_NeverReportEachOthersRevision_AndMaxRevisionIsFinalEnvelope()
    {
        var root = NewTempDir("store-rev-concurrent");
        try
        {
            using var dp = BuildDataProtection(Path.Combine(root, "keys"));
            // Singleton store instance, matching DI registration in Program.cs (one shared _ioLock).
            var store = CreateStore(dp, Path.Combine(root, "store"));
            var ct = TestContext.Current.CancellationToken;

            const int writers = 24;
            using var startGate = new SemaphoreSlim(0, writers);
            var tasks = Enumerable.Range(0, writers).Select(async i =>
            {
                var cs = Connection("localhost", "ConcurrentRevDb", $"rt_writer_{i:D2}", $"ConcurrentPw!_{i}Aa");
                await startGate.WaitAsync(ct);
                var returned = await store.SaveRuntimeConnectionAsync(cs, migrationConnection: null, ct);
                return (Connection: cs, Revision: returned);
            }).ToArray();

            for (var i = 0; i < writers; i++) startGate.Release();
            var results = await Task.WhenAll(tasks);

            // Each task received the exact revision generated for ITS envelope under _ioLock:
            // NextRevision is strictly increasing inside _ioLock, so all 24 revisions must be distinct positive values.
            Assert.Equal(writers, results.Select(r => r.Revision).Distinct().Count());
            Assert.All(results, r => Assert.True(r.Revision > 0));

            var finalEnvelope = await store.LoadAsync(ct);
            Assert.NotNull(finalEnvelope);
            var lastCommitted = results.MaxBy(r => r.Revision)!;
            Assert.Equal(lastCommitted.Revision, DatabaseRecoveryStore.GetRevision(finalEnvelope!));
            Assert.Equal(lastCommitted.Connection, finalEnvelope!.RuntimeConnection);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task FirstWriterBlockedInsideLock_ReturnsOwnRevision_NotQueuedSecondWritersRevision()
    {
        var root = NewTempDir("store-rev-lockwindow");
        try
        {
            using var dp = BuildDataProtection(Path.Combine(root, "keys"));
            var store = CreateStore(dp, Path.Combine(root, "store"));
            var ct = TestContext.Current.CancellationToken;

            var firstInsideWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var hookCount = 0;

            store.AfterWriteBeforeVerifyForTests = async (_, _) =>
            {
                if (Interlocked.Increment(ref hookCount) == 1)
                {
                    firstInsideWrite.TrySetResult();
                    await releaseFirst.Task;
                }
            };

            var rtFirst = Connection("localhost", "LockWindowDb", "first_writer", "FirstPw!1026");
            var rtSecond = Connection("localhost", "LockWindowDb", "second_writer", "SecondPw!1026");

            var firstTask = store.SaveRuntimeConnectionAsync(rtFirst, migrationConnection: null, ct);
            await firstInsideWrite.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);

            var secondTask = store.SaveRuntimeConnectionAsync(rtSecond, migrationConnection: null, ct);
            // First writer still holds _ioLock inside WriteEnvelopeCoreAsync -> second cannot commit yet.
            await Task.Delay(60, ct);
            Assert.False(secondTask.IsCompleted);

            releaseFirst.TrySetResult();
            var revFirst = await firstTask.WaitAsync(TimeSpan.FromSeconds(10), ct);
            var revSecond = await secondTask.WaitAsync(TimeSpan.FromSeconds(10), ct);

            Assert.True(revFirst > 0);
            Assert.True(revSecond > revFirst);

            var loaded = await store.LoadAsync(ct);
            Assert.Equal(revSecond, DatabaseRecoveryStore.GetRevision(loaded!));
            Assert.Equal(rtSecond, loaded!.RuntimeConnection);
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static DatabaseRecoveryStore CreateStore(ServiceProvider services, string storeDir)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir
        }).Build();
        return new DatabaseRecoveryStore(services.GetRequiredService<IDataProtectionProvider>(), config);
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
}
