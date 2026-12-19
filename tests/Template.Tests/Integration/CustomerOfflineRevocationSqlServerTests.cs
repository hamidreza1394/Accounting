using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Faranou.Licensing.Contracts;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// Exercises customer-only revocation persistence on isolated SQL Server databases.
/// The fake anchor tests protocol recovery; it is not evidence of TPM hardware assurance.
/// </summary>
public sealed class CustomerOfflineRevocationSqlServerTests
{
    private static bool SqlServerAvailable()
    {
        if (IntegrationDatabase.UsesSqlServer)
            return true;

        if (Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
            throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");

        return false;
    }

    private static Data.DatabaseContext CreateContext(string databaseName)
    {
        var builder = new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString)
        {
            InitialCatalog = databaseName,
        };

        return new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
            .UseSqlServer(builder.ConnectionString, sql => sql.MigrationsAssembly(typeof(Data.DatabaseContext).Assembly.FullName))
            .Options);
    }

    private static async Task WithDatabaseAsync(Func<string, Task> test)
    {
        var name = "FaranouTests_Revocation_" + Guid.NewGuid().ToString("N")[..12];
        try
        {
            await test(name);
        }
        finally
        {
            await using var cleanup = CreateContext(name);
            await cleanup.Database.EnsureDeletedAsync();
        }
    }

    [Theory]
    [InlineData(1)] // Consumer's initial state read.
    [InlineData(2)] // Store's preflight after a successful initial read.
    public async Task ApplyAsync_AnchorReadFailureDoesNotRetryOrCreatePendingState(int failingRead)
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithDatabaseAsync(async name =>
        {
            await using var database = CreateContext(name);
            await database.Database.MigrateAsync();

            using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var envelope = Sign(signingKey, Sample(DateTimeOffset.UtcNow, 1));
            var anchor = new FailingReadRollbackAnchor(failingRead);
            var consumer = CreateConsumer(
                database,
                anchor,
                envelope.KeyId,
                signingKey.ExportSubjectPublicKeyInfo());

            var result = await consumer.ApplyAsync(envelope);

            Assert.False(result.Success);
            Assert.Equal(OfflineRevocationApplyResult.AnchorUnavailableCode, result.ErrorCode);
            Assert.Equal(failingRead, anchor.ReadCalls);
            Assert.Equal(0, anchor.ExtendCalls);
            Assert.Empty(await database.CustomerOfflineRevocationStates.ToListAsync());
        });
    }

    [Fact]
    public async Task ApplyAsync_RejectsSnapshotThatExpiresDuringStorePrepareWait()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithDatabaseAsync(async name =>
        {
            await using var database = CreateContext(name);
            await database.Database.MigrateAsync();

            using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var now = DateTimeOffset.UtcNow;
            var clock = new MutableTimeProvider(now);
            var envelope = Sign(signingKey, Sample(now, 2) with { ExpiresAtUtc = now.AddMinutes(1) });
            var anchor = new AdvancingReadRollbackAnchor(clock, advanceOnRead: 3, advanceTo: now.AddMinutes(2));
            var consumer = CreateConsumer(
                database,
                anchor,
                envelope.KeyId,
                signingKey.ExportSubjectPublicKeyInfo(),
                clock);

            var result = await consumer.ApplyAsync(envelope);

            Assert.False(result.Success);
            Assert.Equal("offline_revocation_payload_invalid", result.ErrorCode);
            Assert.Equal(3, anchor.ReadCalls);
            Assert.Equal(0, anchor.ExtendCalls);
            Assert.Empty(await database.CustomerOfflineRevocationStates.ToListAsync());
            Assert.Empty(database.ChangeTracker.Entries<Domain.CustomerOfflineRevocationState>());
        });
    }

    [Fact]
    public async Task ApplyAsync_PersistsSnapshotAndDatabaseRollbackIsDetectedByAnchorMismatch()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithDatabaseAsync(async name =>
        {
            await using var database = CreateContext(name);
            await database.Database.MigrateAsync();

            using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var envelope = Sign(signingKey, Sample(DateTimeOffset.UtcNow, 1));
            var anchor = new FakeRollbackAnchor();
            var consumer = CreateConsumer(database, anchor, envelope.KeyId, signingKey.ExportSubjectPublicKeyInfo());

            var applied = await consumer.ApplyAsync(envelope);
            Assert.True(applied.Success, applied.ErrorCode);
            Assert.NotEqual(Data.TpmAnchoredOfflineRevocationStateStore.InitialAnchorDigest, anchor.Digest);

            var accepted = await consumer.CheckAsync("license-not-revoked");
            Assert.Equal(OfflineRevocationCheckStatus.NotRevoked, accepted.Status);

            var row = await database.CustomerOfflineRevocationStates.SingleAsync();
            Assert.Equal(1, row.Sequence);
            Assert.Equal(1, row.AnchorGeneration);
            Assert.Equal(anchor.Digest, row.AnchorDigest);

            // Simulate restoring an older customer DB backup while the TPM NV Extend value remains newer.
            row.Sequence = 0;
            row.SnapshotDigest = null;
            row.ExpiresAtUtc = null;
            row.RevokedLicenseIdsJson = "[]";
            row.PreviousAnchorDigest = Data.TpmAnchoredOfflineRevocationStateStore.InitialAnchorDigest;
            row.AnchorDigest = Data.TpmAnchoredOfflineRevocationStateStore.InitialAnchorDigest;
            row.AnchorGeneration = 0;
            row.AcceptedEnvelopeJson = null;
            row.PendingEnvelopeJson = null;
            row.PendingExpectedGeneration = null;
            row.PendingExpectedAnchorDigest = null;
            await database.SaveChangesAsync();

            var afterRestore = await consumer.CheckAsync("license-not-revoked");
            Assert.Equal(OfflineRevocationCheckStatus.Unavailable, afterRestore.Status);
            Assert.False(afterRestore.IsAvailable);
        });
    }

    [Fact]
    public async Task ApplyAsync_TwoIndependentDatabasesSharingOneAnchorCannotBootstrapAndDistinctAnchorPerDatabaseRestoresPairing()
    {
        // Reproduces the Development launcher scenario: two independent (fresh, migrated) customer
        // databases on one host. Sharing one anchor storage (the fixed default directory) refuses
        // the second bootstrap fail-closed; a distinct, stable anchor per installation bootstraps
        // and switching back preserves the original database–anchor pairing.
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithDatabaseAsync(async nameA =>
        {
            await using var databaseA = CreateContext(nameA);
            await databaseA.Database.MigrateAsync();

            using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var envelope = Sign(signingKey, Sample(DateTimeOffset.UtcNow, 1));
            var publicKey = signingKey.ExportSubjectPublicKeyInfo();
            var sharedAnchor = new FakeRollbackAnchor();
            var consumerA = CreateConsumer(databaseA, sharedAnchor, envelope.KeyId, publicKey);

            var appliedA = await consumerA.ApplyAsync(envelope);
            Assert.True(appliedA.Success, appliedA.ErrorCode);
            Assert.NotEqual(Data.TpmAnchoredOfflineRevocationStateStore.InitialAnchorDigest, sharedAnchor.Digest);

            var nameB = "FaranouTests_Revocation_" + Guid.NewGuid().ToString("N")[..12];
            try
            {
                await using var databaseB = CreateContext(nameB);
                await databaseB.Database.MigrateAsync();
                var consumerB = CreateConsumer(databaseB, sharedAnchor, envelope.KeyId, publicKey);

                // The shared anchor's noninitial digest never pairs with B's empty ledger.
                var checkB = await consumerB.CheckAsync("license-not-revoked");
                Assert.Equal(OfflineRevocationCheckStatus.Unavailable, checkB.Status);

                var appliedB = await consumerB.ApplyAsync(envelope);
                Assert.False(appliedB.Success);
                Assert.Empty(await databaseB.CustomerOfflineRevocationStates.ToListAsync());

                // A valid snapshot, correct migration order and retries do not repair the mismatch.
                var retry = await consumerB.ApplyAsync(envelope);
                Assert.False(retry.Success);
                Assert.Empty(await databaseB.CustomerOfflineRevocationStates.ToListAsync());

                // The remedy: B gets its own distinct, stable anchor storage and bootstraps.
                var ownAnchorB = new FakeRollbackAnchor();
                var consumerBOwn = CreateConsumer(databaseB, ownAnchorB, envelope.KeyId, publicKey);
                var appliedBOwn = await consumerBOwn.ApplyAsync(envelope);
                Assert.True(appliedBOwn.Success, appliedBOwn.ErrorCode);
                var acceptedB = await consumerBOwn.CheckAsync("license-not-revoked");
                Assert.Equal(OfflineRevocationCheckStatus.NotRevoked, acceptedB.Status);
            }
            finally
            {
                await using var cleanupB = CreateContext(nameB);
                await cleanupB.Database.EnsureDeletedAsync();
            }

            // Switching back to A with its original anchor storage keeps the pairing intact.
            var backToA = await consumerA.CheckAsync("license-not-revoked");
            Assert.Equal(OfflineRevocationCheckStatus.NotRevoked, backToA.Status);
        });
    }

    [Fact]
    public async Task ApplyAsync_ConcurrentSameSequenceAcrossContextsOnlyAcceptsOneSnapshot()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithDatabaseAsync(async name =>
        {
            await using var firstDatabase = CreateContext(name);
            await using var secondDatabase = CreateContext(name);
            await firstDatabase.Database.MigrateAsync();

            using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var envelope = Sign(signingKey, Sample(DateTimeOffset.UtcNow, 7));
            var publicKey = signingKey.ExportSubjectPublicKeyInfo();
            var anchor = new FakeRollbackAnchor();
            var first = CreateConsumer(firstDatabase, anchor, envelope.KeyId, publicKey);
            var second = CreateConsumer(secondDatabase, anchor, envelope.KeyId, publicKey);

            var results = await Task.WhenAll(first.ApplyAsync(envelope), second.ApplyAsync(envelope));

            Assert.Single(results, result => result.Success);
            Assert.Single(results, result => !result.Success);
            Assert.Equal(ExpectedAnchorDigest(envelope, 1), anchor.Digest);

            await using var verify = CreateContext(name);
            var state = await verify.CustomerOfflineRevocationStates.SingleAsync();
            Assert.Equal(7, state.Sequence);
            Assert.Equal(1, state.AnchorGeneration);
        });
    }

    [Fact]
    public async Task GetCurrentAsync_RecoversPendingSnapshotWhenCrashHappenedBeforeTpmExtend()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithDatabaseAsync(async name =>
        {
            await using var database = CreateContext(name);
            await database.Database.MigrateAsync();

            using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var envelope = Sign(signingKey, Sample(DateTimeOffset.UtcNow, 4));
            AddPendingRow(database, envelope);
            await database.SaveChangesAsync();

            var anchor = new FakeRollbackAnchor();
            var store = new Data.TpmAnchoredOfflineRevocationStateStore(
                database, anchor, new TestKeyResolver(envelope.KeyId, signingKey.ExportSubjectPublicKeyInfo()), TimeProvider.System);

            var state = await store.GetCurrentAsync();

            Assert.NotNull(state);
            Assert.Equal(4, state!.Sequence);
            Assert.Equal(1, state.AnchorGeneration);
            Assert.Equal(ExpectedAnchorDigest(envelope, 1), anchor.Digest);
            Assert.Contains("license-a", state.RevokedLicenseIds);
        });
    }

    [Fact]
    public async Task GetCurrentAsync_FinalizesPendingSnapshotWhenCrashHappenedAfterTpmExtend()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithDatabaseAsync(async name =>
        {
            await using var database = CreateContext(name);
            await database.Database.MigrateAsync();

            using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var envelope = Sign(signingKey, Sample(DateTimeOffset.UtcNow, 5));
            AddPendingRow(database, envelope);
            await database.SaveChangesAsync();

            var expectedDigest = ExpectedAnchorDigest(envelope, 1);
            var anchor = new FakeRollbackAnchor(expectedDigest);
            var store = new Data.TpmAnchoredOfflineRevocationStateStore(
                database, anchor, new TestKeyResolver(envelope.KeyId, signingKey.ExportSubjectPublicKeyInfo()), TimeProvider.System);

            var state = await store.GetCurrentAsync();

            Assert.NotNull(state);
            Assert.Equal(5, state!.Sequence);
            Assert.Equal(1, state.AnchorGeneration);
            Assert.Equal(expectedDigest, anchor.Digest);

            var recoveryAudit = await database.SecurityAuditEvents.SingleAsync(
                audit => audit.EventType == "OfflineRevocationSnapshotApplied" &&
                         audit.EntityType == "OfflineRevocation" &&
                         audit.EntityId == state.SnapshotDigest);
            Assert.Contains("\"recovered\":true", recoveryAudit.DetailsJson, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task GetCurrentAsync_WaitsForInFlightApplyBeforeRecoveringPendingAnchor()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithDatabaseAsync(async name =>
        {
            await using var firstDatabase = CreateContext(name);
            await using var secondDatabase = CreateContext(name);
            await firstDatabase.Database.MigrateAsync();

            using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var envelope = Sign(signingKey, Sample(DateTimeOffset.UtcNow, 9));
            var publicKey = signingKey.ExportSubjectPublicKeyInfo();
            var anchor = new BlockingRollbackAnchor();
            var consumer = CreateConsumer(firstDatabase, anchor, envelope.KeyId, publicKey);
            var store = new Data.TpmAnchoredOfflineRevocationStateStore(
                secondDatabase,
                anchor,
                new TestKeyResolver(envelope.KeyId, publicKey),
                TimeProvider.System);

            var applyTask = consumer.ApplyAsync(envelope);
            await anchor.ExtendStarted.WaitAsync(TimeSpan.FromSeconds(10));

            var readTask = store.GetCurrentAsync();
            try
            {
                await Task.Delay(250);
                Assert.False(readTask.IsCompleted);
                Assert.Equal(1, anchor.ExtendCalls);
            }
            finally
            {
                anchor.ReleaseExtend();
            }

            var applied = await applyTask;
            var current = await readTask;

            Assert.True(applied.Success, applied.ErrorCode);
            Assert.NotNull(current);
            Assert.Equal(9, current!.Sequence);
            Assert.Equal(ExpectedAnchorDigest(envelope, 1), anchor.Digest);
            Assert.Equal(1, anchor.ExtendCalls);
        });
    }

    private static void AddPendingRow(Data.DatabaseContext database, OfflineRevocationListEnvelope envelope)
    {
        database.CustomerOfflineRevocationStates.Add(new Domain.CustomerOfflineRevocationState
        {
            Sequence = 0,
            RevokedLicenseIdsJson = "[]",
            PreviousAnchorDigest = Data.TpmAnchoredOfflineRevocationStateStore.InitialAnchorDigest,
            AnchorDigest = Data.TpmAnchoredOfflineRevocationStateStore.InitialAnchorDigest,
            AnchorGeneration = 0,
            PendingEnvelopeJson = JsonSerializer.Serialize(envelope, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            PendingExpectedGeneration = 1,
            PendingExpectedAnchorDigest = ExpectedAnchorDigest(envelope, 1)
        });
    }

    private static OfflineRevocationConsumer CreateConsumer(
        Data.DatabaseContext database,
        IOfflineRevocationRollbackAnchor anchor,
        string keyId,
        byte[] publicKey,
        TimeProvider? timeProvider = null)
    {
        var clock = timeProvider ?? TimeProvider.System;
        var store = new Data.TpmAnchoredOfflineRevocationStateStore(
            database, anchor, new TestKeyResolver(keyId, publicKey), clock);
        return new OfflineRevocationConsumer(new TestKeyResolver(keyId, publicKey), store, clock);
    }

    private static OfflineRevocationList Sample(DateTimeOffset now, long sequence) =>
        new(1, "revocation-list-sql-test", sequence, now.AddMinutes(-1), now.AddDays(7), ["license-a"]);

    private static OfflineRevocationListEnvelope Sign(ECDsa key, OfflineRevocationList payload)
    {
        var json = OfflineRevocationListValidator.Serialize(payload);
        var signature = key.SignData(Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new OfflineRevocationListEnvelope(
            1, "revocation-key-sql-test", LicenseAlgorithms.EcdsaP256Sha256, json, Convert.ToBase64String(signature));
    }

    private static string SnapshotDigest(OfflineRevocationListEnvelope envelope) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(envelope.PayloadJson))).ToLowerInvariant();

    private static string ExpectedAnchorDigest(OfflineRevocationListEnvelope envelope, long generation) =>
        Data.TpmAnchoredOfflineRevocationStateStore.ComputeExpectedAnchorDigest(
            Data.TpmAnchoredOfflineRevocationStateStore.InitialAnchorDigest,
            generation,
            SnapshotDigest(envelope));

    private sealed class TestKeyResolver(string keyId, byte[] publicKey) : IOfflineRevocationKeyResolver
    {
        public bool TryResolve(string requestedKeyId, out ReadOnlyMemory<byte> trustedPublicKeySpki)
        {
            trustedPublicKeySpki = string.Equals(requestedKeyId, keyId, StringComparison.Ordinal)
                ? publicKey
                : ReadOnlyMemory<byte>.Empty;
            return !trustedPublicKeySpki.IsEmpty;
        }
    }

    private sealed class BlockingRollbackAnchor : IOfflineRevocationRollbackAnchor
    {
        private readonly FakeRollbackAnchor _inner = new();
        private readonly TaskCompletionSource<bool> _extendStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _releaseExtend =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _extendCalls;

        public Task ExtendStarted => _extendStarted.Task;
        public int ExtendCalls => Volatile.Read(ref _extendCalls);
        public string Digest => _inner.Digest;

        public Task<string> ReadDigestAsync(CancellationToken cancellationToken = default) =>
            _inner.ReadDigestAsync(cancellationToken);

        public async Task<string> ExtendAsync(
            string expectedCurrentDigest,
            ReadOnlyMemory<byte> extensionData,
            string expectedResultDigest,
            CancellationToken cancellationToken = default)
        {
            var call = Interlocked.Increment(ref _extendCalls);
            if (call == 1)
            {
                _extendStarted.TrySetResult(true);
                await _releaseExtend.Task.WaitAsync(cancellationToken);
            }

            return await _inner.ExtendAsync(
                expectedCurrentDigest,
                extensionData,
                expectedResultDigest,
                cancellationToken);
        }

        public void ReleaseExtend() => _releaseExtend.TrySetResult(true);
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void SetUtcNow(DateTimeOffset value) => _now = value;
    }

    private sealed class AdvancingReadRollbackAnchor(
        MutableTimeProvider clock,
        int advanceOnRead,
        DateTimeOffset advanceTo) : IOfflineRevocationRollbackAnchor
    {
        private readonly FakeRollbackAnchor _inner = new();
        private int _readCalls;
        private int _extendCalls;

        public int ReadCalls => Volatile.Read(ref _readCalls);
        public int ExtendCalls => Volatile.Read(ref _extendCalls);

        public Task<string> ReadDigestAsync(CancellationToken cancellationToken = default)
        {
            var call = Interlocked.Increment(ref _readCalls);
            if (call == advanceOnRead)
                clock.SetUtcNow(advanceTo);
            return _inner.ReadDigestAsync(cancellationToken);
        }

        public Task<string> ExtendAsync(
            string expectedCurrentDigest,
            ReadOnlyMemory<byte> extensionData,
            string expectedResultDigest,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _extendCalls);
            return _inner.ExtendAsync(expectedCurrentDigest, extensionData, expectedResultDigest, cancellationToken);
        }
    }

    private sealed class FailingReadRollbackAnchor(int failingRead) : IOfflineRevocationRollbackAnchor
    {
        private int _readCalls;
        private int _extendCalls;

        public int ReadCalls => Volatile.Read(ref _readCalls);
        public int ExtendCalls => Volatile.Read(ref _extendCalls);

        public Task<string> ReadDigestAsync(CancellationToken cancellationToken = default)
        {
            return Interlocked.Increment(ref _readCalls) == failingRead
                ? Task.FromException<string>(new OfflineRevocationRollbackAnchorUnavailableException())
                : Task.FromResult(Data.TpmAnchoredOfflineRevocationStateStore.InitialAnchorDigest);
        }

        public Task<string> ExtendAsync(
            string expectedCurrentDigest,
            ReadOnlyMemory<byte> extensionData,
            string expectedResultDigest,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _extendCalls);
            return Task.FromException<string>(new InvalidOperationException("Extend must not run after a failed preflight."));
        }
    }

    private sealed class FakeRollbackAnchor(string initialDigest = Data.TpmAnchoredOfflineRevocationStateStore.InitialAnchorDigest)
        : IOfflineRevocationRollbackAnchor
    {
        public string Digest { get; private set; } = initialDigest;

        public Task<string> ReadDigestAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Digest);

        public Task<string> ExtendAsync(
            string expectedCurrentDigest,
            ReadOnlyMemory<byte> extensionData,
            string expectedResultDigest,
            CancellationToken cancellationToken = default)
        {
            if (!string.Equals(Digest, expectedCurrentDigest, StringComparison.Ordinal))
            {
                throw new OfflineRevocationRollbackAnchorUnavailableException();
            }

            var current = Convert.FromHexString(Digest);
            var input = new byte[current.Length + extensionData.Length];
            Buffer.BlockCopy(current, 0, input, 0, current.Length);
            extensionData.CopyTo(input.AsMemory(current.Length));
            var actual = Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
            if (!string.Equals(actual, expectedResultDigest, StringComparison.Ordinal))
            {
                throw new OfflineRevocationRollbackAnchorUnavailableException();
            }

            Digest = actual;
            return Task.FromResult(Digest);
        }
    }
}
