using System.Net;
using System.Security.Claims;
using Faranou.Vendor.Host.Authentication;
using Faranou.Vendor.Host.Signing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Text.Json;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.DatabaseRecovery;
using Faranou.Vendor.Host.Errors;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Thread [GvF8y] regression tests: integrity failures from ANY checkpoint worker (periodic background service,
/// retry service or startup service) latch Production normal-traffic admission closed until an authorized restart
/// after database remediation. No test here is skipped and none needs a real SQL Server instance.
/// </summary>
public sealed class DatabaseRecoveryCheckpointLatchTests
{
    private static readonly string[] TwelveProblemKeys =
    [
        "title", "status", "detail", "errorCode", "category", "severity",
        "userMessage", "suggestedAction", "correlationId", "isRetryable", "timestamp", "source"
    ];

    [Fact]
    public async Task PeriodicWorker_IntegrityFailure_LatchesAdmissionClosedAndLaterRetrySuccessCannotReopen()
    {
        var root = NewTempDir("bg-integrity");
        try
        {
            var runtimeCs = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder
            {
                DataSource = "localhost,1",
                InitialCatalog = "VendorLatchDb",
                UserID = "vendor_rt",
                Password = "NeverLoggedLatchPw1!",
                Encrypt = true,
                TrustServerCertificate = true
            }.ConnectionString;

            var cfg = BuildConfig(runtimeCs, root);
            var health = new VendorAuditCheckpointHealthState();
            var admission = new DatabaseRecoveryAuditAdmissionState();
            var prodEnv = new TestHostEnvironment(Environments.Production, Path.Combine(root, "content"));

            // Simulate startup SQL outage deferral so retry service is actively watching admission.
            admission.MarkDeferred();
            Assert.True(admission.RequiresAuditVerification);
            Assert.False(admission.HasIntegrityFailure);

            var periodicWorker = new VendorAuditCheckpointBackgroundService(
                health,
                TimeProvider.System,
                NullLogger<VendorAuditCheckpointBackgroundService>.Instance,
                admission,
                _ => throw new VendorAuditChainIntegrityException("background-worker-chain-fork"));

            var retryService = new DatabaseRecoveryAuditCheckpointRetryService(
                scopeFactory: null!, health, TimeProvider.System, cfg, admission,
                NullLogger<DatabaseRecoveryAuditCheckpointRetryService>.Instance,
                TimeSpan.FromMinutes(5),
                _ => Task.CompletedTask);

            await periodicWorker.RunOnceAsync(TestContext.Current.CancellationToken);

            Assert.True(admission.HasIntegrityFailure);
            Assert.True(admission.RequiresAuditVerification);
            Assert.True(admission.IsNormalTrafficBlocked(runtimeCs));
            Assert.Equal(typeof(VendorAuditChainIntegrityException).Name, health.Snapshot().LastFailureType);

            // Once integrity latched, retry guards (ShouldAttemptNow / RunOnceAsync) stop further recovery attempts,
            // and direct MarkVerified stays a no-op.
            Assert.False(retryService.ShouldAttemptNow());
            await retryService.RunOnceAsync(TestContext.Current.CancellationToken);
            Assert.True(admission.RequiresAuditVerification);
            Assert.True(admission.HasIntegrityFailure);
            admission.MarkVerified();
            Assert.True(admission.RequiresAuditVerification);

            await using var app = await StartAdmissionHostAsync(prodEnv, cfg, admission);
            using var client = app.GetTestClient();

            await AssertNormalRouteBlocked503Async(client);
            using (var recoveryStatus = await client.GetAsync(DatabaseRecoveryEndpoints.StatusPath))
            {
                Assert.Equal(HttpStatusCode.OK, recoveryStatus.StatusCode);
            }

            // Further successful retry cycles cannot reopen normal data routes; only a new process (restart) resets state.
            await retryService.RunOnceAsync(TestContext.Current.CancellationToken);
            await AssertNormalRouteBlocked503Async(client);

            // Simulate authorized host restart after DB remediation: a fresh process-scoped admission state has no latch.
            var restartedAdmission = new DatabaseRecoveryAuditAdmissionState();
            Assert.False(restartedAdmission.HasIntegrityFailure);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task IntegrityDuringInflightRetry_CannotBeClearedByRetryMarkVerified_RaceSafe()
    {
        // Case A: Retry begins BEFORE background worker detects integrity failure; retry finishes AFTER.
        for (var iteration = 0; iteration < 5; iteration++)
        {
            var admission = new DatabaseRecoveryAuditAdmissionState();
            var health = new VendorAuditCheckpointHealthState();
            var cfg = BuildConfig("Server=localhost,1;Initial Catalog=VendorDb;User Id=rt;Password=Pw1!Canary;TrustServerCertificate=True", Path.GetTempPath());
            admission.MarkDeferred();

            var probeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseProbe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var retryService = new DatabaseRecoveryAuditCheckpointRetryService(
                null!, health, TimeProvider.System, cfg, admission,
                NullLogger<DatabaseRecoveryAuditCheckpointRetryService>.Instance,
                TimeSpan.FromMinutes(5),
                async _ =>
                {
                    probeStarted.TrySetResult();
                    await releaseProbe.Task;
                });

            var periodicWorker = new VendorAuditCheckpointBackgroundService(
                health,
                TimeProvider.System,
                NullLogger<VendorAuditCheckpointBackgroundService>.Instance,
                admission,
                _ => throw new VendorAuditChainIntegrityException("fork-while-retry-inflight"));

            var retryTask = retryService.RunOnceAsync(TestContext.Current.CancellationToken);
            await probeStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            await periodicWorker.RunOnceAsync(TestContext.Current.CancellationToken);
            Assert.True(admission.HasIntegrityFailure);

            releaseProbe.TrySetResult();
            await retryTask.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            Assert.True(admission.HasIntegrityFailure);
            Assert.True(admission.RequiresAuditVerification);
            Assert.True(admission.IsNormalTrafficBlocked("Server=localhost,1;Database=VendorDb"));
        }

        // Case B: Reverse interleaving — retry marks verified first, then background worker reports integrity failure.
        {
            var admission = new DatabaseRecoveryAuditAdmissionState();
            var health = new VendorAuditCheckpointHealthState();
            admission.MarkDeferred();
            admission.MarkVerified();
            Assert.False(admission.RequiresAuditVerification); // Open only while NOT integrity-failed.

            var periodicWorker = new VendorAuditCheckpointBackgroundService(
                health, TimeProvider.System,
                NullLogger<VendorAuditCheckpointBackgroundService>.Instance, admission,
                _ => throw new VendorAuditChainIntegrityException("late-detected-fork"));
            await periodicWorker.RunOnceAsync(TestContext.Current.CancellationToken);

            Assert.True(admission.HasIntegrityFailure);
            Assert.True(admission.RequiresAuditVerification);
            admission.MarkVerified();
            Assert.True(admission.RequiresAuditVerification);
        }
    }

    [Fact]
    public async Task ConcurrentWorkersIntegritySqlAndRetry_NeverOpenUnsafeAdmission_AfterIntegrityDetected()
    {
        for (var round = 0; round < 20; round++)
        {
            var admission = new DatabaseRecoveryAuditAdmissionState();
            var health = new VendorAuditCheckpointHealthState();
            admission.MarkDeferred();
            admission.MarkVerified(); // Start open so racing MarkVerified attempts really execute.

            var integrityWorker = new VendorAuditCheckpointBackgroundService(
                health, TimeProvider.System, NullLogger<VendorAuditCheckpointBackgroundService>.Instance, admission,
                async _ =>
                {
                    await Task.Yield();
                    throw new VendorAuditChainIntegrityException("concurrent-tamper");
                });

            var sqlWorker = new VendorAuditCheckpointBackgroundService(
                health, TimeProvider.System, NullLogger<VendorAuditCheckpointBackgroundService>.Instance, admission,
                async _ =>
                {
                    await Task.Yield();
                    throw DatabaseRecoveryUnitTests.CreateSqlException(53, "sql transient outage");
                });

            var retryService = new DatabaseRecoveryAuditCheckpointRetryService(
                null!, health, TimeProvider.System,
                BuildConfig("Server=localhost;Database=VendorDb;Integrated Security=True", Path.GetTempPath()),
                admission, NullLogger<DatabaseRecoveryAuditCheckpointRetryService>.Instance,
                TimeSpan.FromMinutes(5), _ => Task.CompletedTask);

            var tasks = new List<Task>();
            for (var i = 0; i < 8; i++)
            {
                tasks.Add(integrityWorker.RunOnceAsync(CancellationToken.None));
                tasks.Add(sqlWorker.RunOnceAsync(CancellationToken.None));
                tasks.Add(retryService.RunOnceAsync(CancellationToken.None));
            }

            await Task.WhenAll(tasks);

            Assert.True(admission.HasIntegrityFailure);
            Assert.True(admission.RequiresAuditVerification);
            Assert.True(admission.IsNormalTrafficBlocked("Server=localhost;Database=VendorDb"));

            // Subsequent healthy background checks and retry checks cannot clear the sticky latch.
            var healthyWorker = new VendorAuditCheckpointBackgroundService(
                health, TimeProvider.System, NullLogger<VendorAuditCheckpointBackgroundService>.Instance, admission,
                _ => Task.CompletedTask);
            await healthyWorker.RunOnceAsync(TestContext.Current.CancellationToken);
            admission.MarkVerified();
            Assert.True(admission.HasIntegrityFailure);
            Assert.True(admission.RequiresAuditVerification);
        }
    }

    [Fact]
    public async Task PeriodicWorker_TransientSqlErrors_DeferAndAllowLaterRetryOpen_WithoutIntegrityLatch()
    {
        var root = NewTempDir("bg-sql-defer");
        try
        {
            var runtimeCs = "Server=localhost,1;Initial Catalog=VendorSqlDeferDb;Integrated Security=True;TrustServerCertificate=True";
            var cfg = BuildConfig(runtimeCs, root);
            var health = new VendorAuditCheckpointHealthState();
            var admission = new DatabaseRecoveryAuditAdmissionState();
            var prodEnv = new TestHostEnvironment(Environments.Production, Path.Combine(root, "content"));

            Exception[] sqlVariants =
            [
                DatabaseRecoveryUnitTests.CreateSqlException(53, "raw sql canary message must never leak"),
                new AggregateException(DatabaseRecoveryUnitTests.CreateSqlException(64, "inner sql canary")),
                new InvalidOperationException("wrapper", DatabaseRecoveryUnitTests.CreateSqlException(10053, "inner2"))
            ];

            var sqlIndex = 0;
            var sqlDown = true;
            var backgroundWorker = new VendorAuditCheckpointBackgroundService(
                health, TimeProvider.System, NullLogger<VendorAuditCheckpointBackgroundService>.Instance, admission,
                _ =>
                {
                    if (sqlDown)
                    {
                        return Task.FromException(sqlVariants[sqlIndex++ % sqlVariants.Length]);
                    }
                    return Task.CompletedTask;
                });

            await using var app = await StartAdmissionHostAsync(prodEnv, cfg, admission);
            using var client = app.GetTestClient();

            for (var i = 0; i < 3; i++)
            {
                await backgroundWorker.RunOnceAsync(TestContext.Current.CancellationToken);
                Assert.False(admission.HasIntegrityFailure); // Normal SQL exception NEVER latches integrity failure.
                Assert.True(admission.RequiresAuditVerification); // Deferred -> still fail-closed for traffic.
                Assert.False(string.IsNullOrWhiteSpace(health.Snapshot().LastFailureType));
                Assert.NotEqual(typeof(VendorAuditChainIntegrityException).Name, health.Snapshot().LastFailureType);
            }

            await AssertNormalRouteBlocked503Async(client);

            // SQL Server recovers: retry verification succeeds and opens admission because integrity latch was NOT set.
            sqlDown = false;
            await backgroundWorker.RunOnceAsync(TestContext.Current.CancellationToken);
            Assert.False(admission.HasIntegrityFailure);

            var retryService = new DatabaseRecoveryAuditCheckpointRetryService(
                null!, health, TimeProvider.System, cfg, admission,
                NullLogger<DatabaseRecoveryAuditCheckpointRetryService>.Instance,
                TimeSpan.FromMinutes(5), _ => Task.CompletedTask);
            Assert.True(retryService.ShouldAttemptNow());
            await retryService.RunOnceAsync(TestContext.Current.CancellationToken);

            Assert.False(admission.RequiresAuditVerification);
            Assert.False(admission.HasIntegrityFailure);
            using var openResponse = await client.GetAsync("/api/customers");
            Assert.Equal(HttpStatusCode.OK, openResponse.StatusCode);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task PeriodicWorker_BenignBehindCheckpointSkew_ReReadsFreshSqlSnapshotAndNeverLatches()
    {
        var root = NewTempDir("bg-behind-recheck");
        try
        {
            var runtimeCs = "Server=localhost,1;Initial Catalog=VendorRecheckDb;Integrated Security=True;TrustServerCertificate=True";
            var cfg = BuildConfig(runtimeCs, root);
            var health = new VendorAuditCheckpointHealthState();
            var admission = new DatabaseRecoveryAuditAdmissionState();
            var prodEnv = new TestHostEnvironment(Environments.Production, Path.Combine(root, "content"));

            var attempts = 0;
            var worker = new VendorAuditCheckpointBackgroundService(
                health, TimeProvider.System, NullLogger<VendorAuditCheckpointBackgroundService>.Instance, admission,
                _ =>
                {
                    attempts++;
                    if (attempts == 1)
                    {
                        // Simulates TOCTOU: SQL read saw N events, then another writer advanced checkpoint store to N+1.
                        throw new VendorAuditChainIntegrityException("audit-database-behind-checkpoint");
                    }

                    // Fresh SQL read on second attempt now sees N+1 events and matching checkpoint.
                    return Task.CompletedTask;
                });

            await using var app = await StartAdmissionHostAsync(prodEnv, cfg, admission);
            using var client = app.GetTestClient();

            await worker.RunOnceAsync(TestContext.Current.CancellationToken);

            Assert.Equal(2, attempts);
            Assert.False(admission.HasIntegrityFailure);
            Assert.False(admission.RequiresAuditVerification);
            Assert.False(admission.IsNormalTrafficBlocked(runtimeCs));
            Assert.Null(health.Snapshot().LastFailureType);

            using var okResponse = await client.GetAsync("/api/customers");
            Assert.Equal(HttpStatusCode.OK, okResponse.StatusCode);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task PeriodicWorker_PersistentBehindCheckpointAfterFreshRecheck_StillLatchesIntegrityClosed()
    {
        var root = NewTempDir("bg-behind-persist");
        try
        {
            var runtimeCs = "Server=localhost,1;Initial Catalog=VendorPersistDb;Integrated Security=True;TrustServerCertificate=True";
            var cfg = BuildConfig(runtimeCs, root);
            var health = new VendorAuditCheckpointHealthState();
            var admission = new DatabaseRecoveryAuditAdmissionState();
            var prodEnv = new TestHostEnvironment(Environments.Production, Path.Combine(root, "content"));

            var attempts = 0;
            var worker = new VendorAuditCheckpointBackgroundService(
                health, TimeProvider.System, NullLogger<VendorAuditCheckpointBackgroundService>.Instance, admission,
                _ =>
                {
                    Interlocked.Increment(ref attempts);
                    throw new VendorAuditChainIntegrityException("audit-database-behind-checkpoint");
                });

            await using var app = await StartAdmissionHostAsync(prodEnv, cfg, admission);
            using var client = app.GetTestClient();

            await worker.RunOnceAsync(TestContext.Current.CancellationToken);

            Assert.Equal(2, attempts);
            Assert.True(admission.HasIntegrityFailure);
            Assert.True(admission.RequiresAuditVerification);
            Assert.Equal(typeof(VendorAuditChainIntegrityException).Name, health.Snapshot().LastFailureType);
            await AssertNormalRouteBlocked503Async(client);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task PeriodicWorker_OtherChainIntegrityFailureCodes_LatchImmediatelyWithoutRetryAndKeepProductionClosed()
    {
        var root = NewTempDir("bg-real-chain-latch");
        try
        {
            var runtimeCs = "Server=localhost,1;Initial Catalog=VendorChainTamperDb;Integrated Security=True;TrustServerCertificate=True";
            var cfg = BuildConfig(runtimeCs, root);
            var health = new VendorAuditCheckpointHealthState();
            var admission = new DatabaseRecoveryAuditAdmissionState();
            var prodEnv = new TestHostEnvironment(Environments.Production, Path.Combine(root, "content"));

            string[] realChainFailures =
            [
                "checkpoint-head-not-in-current-chain",
                "invalid-independent-checkpoint",
                "hash-chain-mismatch"
            ];
            foreach (var code in realChainFailures)
            {
                var localAdmission = new DatabaseRecoveryAuditAdmissionState();
                var localHealth = new VendorAuditCheckpointHealthState();
                var attempts = 0;
                var worker = new VendorAuditCheckpointBackgroundService(
                    localHealth, TimeProvider.System, NullLogger<VendorAuditCheckpointBackgroundService>.Instance, localAdmission,
                    _ =>
                    {
                        attempts++;
                        throw new VendorAuditChainIntegrityException(code);
                    });

                await worker.RunOnceAsync(TestContext.Current.CancellationToken);

                Assert.Equal(1, attempts); // NO retry on real chain divergence codes!
                Assert.True(localAdmission.HasIntegrityFailure);
                Assert.True(localAdmission.RequiresAuditVerification);
                localAdmission.MarkVerified();
                Assert.True(localAdmission.RequiresAuditVerification);
            }

            admission.MarkIntegrityFailure();
            await using var app = await StartAdmissionHostAsync(prodEnv, cfg, admission);
            using var client = app.GetTestClient();
            await AssertNormalRouteBlocked503Async(client);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task RecheckDuringSqlOutage_DefersWithoutLatch_AndRetryServiceAppliesSameFreshRecheckPolicy()
    {
        // Part A: Second-pass SQL Server outage during periodic worker re-read -> MarkDeferred, NO integrity latch.
        var root = NewTempDir("bg-recheck-sql-down");
        try
        {
            var runtimeCs = "Server=localhost,1;Initial Catalog=VendorSqlRecheckDb;Integrated Security=True;TrustServerCertificate=True";
            var cfg = BuildConfig(runtimeCs, root);
            var health = new VendorAuditCheckpointHealthState();
            var admission = new DatabaseRecoveryAuditAdmissionState();
            var attempts = 0;
            var sqlError = DatabaseRecoveryUnitTests.CreateSqlException(53, "sql server offline during recheck");
            var worker = new VendorAuditCheckpointBackgroundService(
                health, TimeProvider.System, NullLogger<VendorAuditCheckpointBackgroundService>.Instance, admission,
                _ =>
                {
                    attempts++;
                    if (attempts == 1)
                    {
                        throw new VendorAuditChainIntegrityException("audit-database-behind-checkpoint");
                    }

                    return Task.FromException(sqlError);
                });

            await worker.RunOnceAsync(TestContext.Current.CancellationToken);

            Assert.Equal(2, attempts);
            Assert.False(admission.HasIntegrityFailure);
            Assert.True(admission.RequiresAuditVerification); // Deferred due to SQL outage, not tampered chain.

            // Part B: Retry service uses the exact same policy — benign skew re-reads and clears deferral on fresh read.
            var retryAdmission = new DatabaseRecoveryAuditAdmissionState();
            retryAdmission.MarkDeferred();
            var retryHealth = new VendorAuditCheckpointHealthState();
            var retryAttempts = 0;
            var retryService = new DatabaseRecoveryAuditCheckpointRetryService(
                null!, retryHealth, TimeProvider.System, cfg, retryAdmission,
                NullLogger<DatabaseRecoveryAuditCheckpointRetryService>.Instance,
                TimeSpan.FromMinutes(5),
                _ =>
                {
                    retryAttempts++;
                    if (retryAttempts == 1)
                    {
                        throw new VendorAuditChainIntegrityException("audit-database-behind-checkpoint");
                    }

                    return Task.CompletedTask;
                });

            await retryService.RunOnceAsync(TestContext.Current.CancellationToken);

            Assert.Equal(2, retryAttempts);
            Assert.False(retryAdmission.HasIntegrityFailure);
            Assert.False(retryAdmission.RequiresAuditVerification);

            // Part C: Retry service also latches permanently when fresh re-read still reports audit-database-behind-checkpoint.
            var strictAdmission = new DatabaseRecoveryAuditAdmissionState();
            strictAdmission.MarkDeferred();
            var strictHealth = new VendorAuditCheckpointHealthState();
            var strictAttempts = 0;
            var strictRetry = new DatabaseRecoveryAuditCheckpointRetryService(
                null!, strictHealth, TimeProvider.System, cfg, strictAdmission,
                NullLogger<DatabaseRecoveryAuditCheckpointRetryService>.Instance,
                TimeSpan.FromMinutes(5),
                _ =>
                {
                    strictAttempts++;
                    throw new VendorAuditChainIntegrityException("audit-database-behind-checkpoint");
                });

            await strictRetry.RunOnceAsync(TestContext.Current.CancellationToken);

            Assert.Equal(2, strictAttempts);
            Assert.True(strictAdmission.HasIntegrityFailure);
            Assert.True(strictAdmission.RequiresAuditVerification);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task HealthStateIntegrityLatch_KeepsFailureVisibleAfterLaterHealthyTicksAndReadinessSnapshot()
    {
        var health = new VendorAuditCheckpointHealthState();
        var admission = new DatabaseRecoveryAuditAdmissionState();
        admission.MarkDeferred();

        // Integrity failure occurs (via periodic worker latching both admission and health state).
        var tamperWorker = new VendorAuditCheckpointBackgroundService(
            health, TimeProvider.System, NullLogger<VendorAuditCheckpointBackgroundService>.Instance, admission,
            _ => throw new VendorAuditChainIntegrityException("checkpoint-head-not-in-current-chain"));
        await tamperWorker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.True(admission.HasIntegrityFailure);
        Assert.Equal(typeof(VendorAuditChainIntegrityException).Name, health.Snapshot().LastFailureType);

        // Later periodic ticks succeed (e.g., transient chain read after restart attempt without process restart):
        // health state stays latched in its own lock so readiness/health never report healthy while routes return 503.
        var healthyWorker = new VendorAuditCheckpointBackgroundService(
            health, TimeProvider.System, NullLogger<VendorAuditCheckpointBackgroundService>.Instance, admission,
            _ => Task.CompletedTask);
        await healthyWorker.RunOnceAsync(TestContext.Current.CancellationToken);
        health.MarkSuccess(DateTimeOffset.UtcNow.AddMinutes(5));
        admission.MarkVerified();

        Assert.True(admission.HasIntegrityFailure);
        Assert.True(admission.RequiresAuditVerification);
        Assert.True(admission.IsNormalTrafficBlocked("Server=localhost;Database=VendorDb"));
        Assert.Equal(typeof(VendorAuditChainIntegrityException).Name, health.Snapshot().LastFailureType);

        // Non-latching MarkFailure / MarkSuccess behaviour remains normal on an untouched health state.
        var normalHealth = new VendorAuditCheckpointHealthState();
        normalHealth.MarkFailure("TransientSqlError");
        Assert.NotNull(normalHealth.Snapshot().LastFailureType);
        normalHealth.MarkSuccess(DateTimeOffset.UtcNow);
        Assert.Null(normalHealth.Snapshot().LastFailureType);
    }

    [Fact]
    public async Task RetryService_NeverRunsProbesOnceIntegrityFailureLatched_EvenIfCalledDirectly()
    {
        var root = NewTempDir("retry-stops-on-latch");
        try
        {
            var runtimeCs = "Server=localhost,1;Initial Catalog=VendorRetryLatchDb;Integrated Security=True;TrustServerCertificate=True";
            var cfg = BuildConfig(runtimeCs, root);
            var health = new VendorAuditCheckpointHealthState();
            var admission = new DatabaseRecoveryAuditAdmissionState();
            admission.MarkDeferred();

            var probes = 0;
            var retryService = new DatabaseRecoveryAuditCheckpointRetryService(
                null!, health, TimeProvider.System, cfg, admission,
                NullLogger<DatabaseRecoveryAuditCheckpointRetryService>.Instance,
                TimeSpan.FromMinutes(5),
                _ =>
                {
                    probes++;
                    return Task.CompletedTask;
                });

            Assert.True(retryService.ShouldAttemptNow());

            admission.MarkIntegrityFailure();
            Assert.False(retryService.ShouldAttemptNow());
            await retryService.RunOnceAsync(TestContext.Current.CancellationToken);

            Assert.Equal(0, probes); // Zero SQL/table scans after integrity latch!
            Assert.True(admission.RequiresAuditVerification);
            Assert.True(admission.HasIntegrityFailure);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void HostedServiceRegistrationInProgramOrderResolvesAdmissionSingleton()
    {
        // Mirrors Program.cs: AddHostedService<VendorAuditCheckpointBackgroundService>() appears BEFORE
        // AddSingleton<DatabaseRecoveryAuditAdmissionState>() in the service collection.
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<VendorAuditCheckpointHealthState>();
        services.Configure<VendorAuditCheckpointOptions>(_ => { });
        services.AddHostedService<VendorAuditCheckpointBackgroundService>();
        services.AddSingleton<DatabaseRecoveryAuditAdmissionState>();

        using var provider = services.BuildServiceProvider();
        var admission = provider.GetRequiredService<DatabaseRecoveryAuditAdmissionState>();
        var hosted = Assert.Single(provider.GetServices<IHostedService>().OfType<VendorAuditCheckpointBackgroundService>());
        Assert.NotNull(hosted);
        Assert.Same(admission, provider.GetRequiredService<DatabaseRecoveryAuditAdmissionState>());
    }

    [Fact]
    public async Task AuditCheckpointHealthCheck_RemainsUnhealthyAfterIntegrityLatch_EvenAfterLaterSuccessAndMarkVerified()
    {
        var health = new VendorAuditCheckpointHealthState();
        var admission = new DatabaseRecoveryAuditAdmissionState();
        var healthCheck = new VendorAuditCheckpointHealthCheck(
            health, Options.Create(new VendorAuditCheckpointOptions()), TimeProvider.System);
        var context = new HealthCheckContext();

        // Before any integrity failure, healthy verification is reported Healthy and a transient failure clears on success.
        health.MarkSuccess(DateTimeOffset.UtcNow);
        Assert.Equal(HealthStatus.Healthy, (await healthCheck.CheckHealthAsync(context)).Status);

        health.MarkFailure("SqlTimeoutTransient");
        Assert.Equal(HealthStatus.Unhealthy, (await healthCheck.CheckHealthAsync(context)).Status);
        health.MarkSuccess(DateTimeOffset.UtcNow);
        Assert.Equal(HealthStatus.Healthy, (await healthCheck.CheckHealthAsync(context)).Status);

        // Integrity latch closes BOTH admission and health state inside their own locks.
        health.MarkIntegrityFailure(typeof(VendorAuditChainIntegrityException).Name);
        admission.MarkIntegrityFailure();

        // Later successful verifications / MarkSuccess / MarkVerified cannot clear latched failure state.
        health.MarkSuccess(DateTimeOffset.UtcNow.AddMinutes(1));
        admission.MarkVerified();

        Assert.True(admission.HasIntegrityFailure);
        Assert.True(admission.RequiresAuditVerification);
        Assert.True(admission.IsNormalTrafficBlocked("Server=localhost;Database=VendorDb;Integrated Security=true"));
        Assert.NotNull(health.Snapshot().LastFailureType);
        Assert.Equal(HealthStatus.Unhealthy, (await healthCheck.CheckHealthAsync(context)).Status);
    }

    [Fact]
    public async Task SystemReadinessEndpoint_ReportsNotHealthyAndAuditSinkDegradedAfterIntegrityLatch()
    {
        var root = NewTempDir("readiness-latch");
        try
        {
            var runtimeCs = "Server=localhost;Initial Catalog=VendorReadinessDb;Integrated Security=True;Encrypt=True;TrustServerCertificate=True";
            var cfg = BuildConfig(runtimeCs, root);
            var health = new VendorAuditCheckpointHealthState();
            var admission = new DatabaseRecoveryAuditAdmissionState();
            admission.MarkDeferred();

            // 1) Health check + real /api/admin/system-readiness JSON after integrity latch (and later MarkSuccess/MarkVerified).
            //    (UseDatabaseRecoveryAuditAdmission is intentionally not mounted on this probe host because its purpose
            //     is blocking guarded /api/* routes — including /api/admin/* — with 503; that middleware is asserted below.)
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = Environments.Production,
                ApplicationName = typeof(DatabaseRecoveryCheckpointLatchTests).Assembly.GetName().Name,
                ContentRootPath = Path.GetTempPath()
            });
            builder.WebHost.UseTestServer();
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddConfiguration(cfg);

            builder.Services.AddLogging();
            builder.Services.AddRouting();
            builder.Services.AddOptions();
            builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
            builder.Services.AddSingleton(health);
            builder.Services.AddSingleton(admission);
            builder.Services.Configure<VendorAuditCheckpointOptions>(_ => { });
            builder.Services.AddHealthChecks().AddCheck<VendorAuditCheckpointHealthCheck>(
                "vendor-audit-checkpoint",
                tags: new[] { "audit-checkpoint", "ready" });

            builder.Services.AddSingleton<ILicenseSigningProvider, UnavailableLicenseSigningProvider>();
            builder.Services.AddSingleton<IProvisioningSigningProvider, UnavailableProvisioningSigningProvider>();
            builder.Services.AddSingleton<IOfflineRevocationSigningProvider, UnavailableOfflineRevocationSigningProvider>();
            builder.Services.AddSingleton<IOperationalCommandSigningProvider, UnavailableOperationalCommandSigningProvider>();
            builder.Services.AddSingleton(new OperationalCommandSigningTrustStore(Array.Empty<OperationalCommandSigningTrustedKeyOptions>()));
            builder.Services.AddSingleton(VendorProvisioningCompanyReferenceGate.Disabled);
            builder.Services.AddSingleton<IVendorEmailSender, UnconfiguredVendorEmailSender>();

            builder.Services.AddAuthentication("ReadinessTest")
                .AddScheme<AuthenticationSchemeOptions, ReadinessAllowAllAuthHandler>("ReadinessTest", _ => { });
            builder.Services.AddAuthorization(options =>
            {
                options.AddPolicy(
                    VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.AuditRead),
                    policy => policy.RequireAuthenticatedUser());
            });

            await using var reportApp = builder.Build();
            reportApp.UseRouting();
            reportApp.UseAuthentication();
            reportApp.UseAuthorization();
            reportApp.MapVendorSystemReadinessEndpoints();
            await reportApp.StartAsync();

            using var client = reportApp.GetTestClient();

            health.MarkSuccess(DateTimeOffset.UtcNow);
            admission.MarkVerified();
            using (var healthyResp = await client.GetAsync("/api/admin/system-readiness"))
            {
                Assert.Equal(HttpStatusCode.OK, healthyResp.StatusCode);
                using var healthyDoc = JsonDocument.Parse(await healthyResp.Content.ReadAsStringAsync());
                Assert.Equal("Healthy", healthyDoc.RootElement.GetProperty("overallHealth").GetString());
            }

            health.MarkIntegrityFailure(typeof(VendorAuditChainIntegrityException).Name);
            admission.MarkIntegrityFailure();
            health.MarkSuccess(DateTimeOffset.UtcNow.AddMinutes(1));
            admission.MarkVerified();

            using var response = await client.GetAsync("/api/admin/system-readiness");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("Unhealthy", doc.RootElement.GetProperty("overallHealth").GetString());
            Assert.NotEqual("Healthy", doc.RootElement.GetProperty("overallHealth").GetString());
            var sink = Assert.Single(
                doc.RootElement.GetProperty("subsystems").EnumerateArray(),
                s => s.GetProperty("code").GetString() == "audit_checkpoint_sink");
            Assert.Equal("Degraded", sink.GetProperty("status").GetString());
            Assert.NotEqual("Ready", sink.GetProperty("status").GetString());
            Assert.NotEqual("OperationalPending", sink.GetProperty("status").GetString());

            // 2) Production admission middleware on the same latched admission state blocks guarded normal routes (503)
            //    while recovery endpoints under /api/system stay reachable.
            await using var guardApp = await StartAdmissionHostAsync(
                new TestHostEnvironment(Environments.Production, Path.Combine(root, "content")), cfg, admission);
            using var guardClient = guardApp.GetTestClient();
            await AssertNormalRouteBlocked503Async(guardClient);
            using var statusResp = await guardClient.GetAsync(DatabaseRecoveryEndpoints.StatusPath);
            Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task RetryLoop_StopsProbingAfterIntegrityLatch_WhileConcurrentPeriodicSuccessCannotRestoreHealth()
    {
        var root = NewTempDir("loop-latch-concurrency");
        try
        {
            var runtimeCs = "Server=localhost;Initial Catalog=VendorLoopLatchDb;Integrated Security=True;TrustServerCertificate=True";
            var cfg = BuildConfig(runtimeCs, root);
            var health = new VendorAuditCheckpointHealthState();
            var admission = new DatabaseRecoveryAuditAdmissionState();
            admission.MarkDeferred();
            var healthCheck = new VendorAuditCheckpointHealthCheck(
                health, Options.Create(new VendorAuditCheckpointOptions()), TimeProvider.System);

            // mode: 0 = transient SQL outage, 1 = checkpoint verification succeeds, 2 = chain integrity failure.
            var mode = 0;
            var retryProbes = 0;

            Task SharedProbeAsync(CancellationToken ct)
            {
                return Volatile.Read(ref mode) switch
                {
                    0 => Task.FromException(DatabaseRecoveryUnitTests.CreateSqlException(53, "transient SQL outage canary")),
                    2 => Task.FromException(new VendorAuditChainIntegrityException("checkpoint-head-not-in-current-chain")),
                    _ => Task.CompletedTask
                };
            }

            var periodicWorker = new VendorAuditCheckpointBackgroundService(
                health, TimeProvider.System, NullLogger<VendorAuditCheckpointBackgroundService>.Instance, admission,
                async ct => { await SharedProbeAsync(ct); });
            var retryService = new DatabaseRecoveryAuditCheckpointRetryService(
                null!, health, TimeProvider.System, cfg, admission,
                NullLogger<DatabaseRecoveryAuditCheckpointRetryService>.Instance,
                TimeSpan.FromMilliseconds(25),
                async ct =>
                {
                    Interlocked.Increment(ref retryProbes);
                    await SharedProbeAsync(ct);
                });

            // Phase 1: transient SQL failures NEVER latch integrity and later success recovers health & admission.
            Volatile.Write(ref mode, 0);
            await retryService.RunOnceAsync(TestContext.Current.CancellationToken);
            await periodicWorker.RunOnceAsync(TestContext.Current.CancellationToken);
            Assert.False(admission.HasIntegrityFailure);
            Assert.True(admission.RequiresAuditVerification);
            Assert.Equal(HealthStatus.Unhealthy, (await healthCheck.CheckHealthAsync(new HealthCheckContext())).Status);

            Volatile.Write(ref mode, 1);
            await retryService.RunOnceAsync(TestContext.Current.CancellationToken);
            Assert.False(admission.HasIntegrityFailure);
            Assert.False(admission.RequiresAuditVerification);
            Assert.Equal(HealthStatus.Healthy, (await healthCheck.CheckHealthAsync(new HealthCheckContext())).Status);

            // Phase 2: re-arm deferral, run retry loop and periodic ticks CONCURRENTLY with transient SQL errors (no latch),
            // then inject integrity failure -> latch both health & admission, then switch probes to succeed forever.
            admission.MarkDeferred();
            Volatile.Write(ref mode, 0);
            using var loopCts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            var retryLoop = retryService.RunLoopAsync(loopCts.Token);
            var periodicLoop = Task.Run(async () =>
            {
                while (!loopCts.IsCancellationRequested)
                {
                    await periodicWorker.RunOnceAsync(loopCts.Token);
                    try
                    {
                        await Task.Delay(30, loopCts.Token);
                    }
                    catch (OperationCanceledException) when (loopCts.IsCancellationRequested)
                    {
                        return;
                    }
                }
            }, loopCts.Token);

            try
            {
                await Task.Delay(160, loopCts.Token);
                Assert.False(admission.HasIntegrityFailure); // transient SQL failures never latch

                Volatile.Write(ref mode, 2);
                var latchDeadline = DateTime.UtcNow.AddSeconds(10);
                while (!admission.HasIntegrityFailure && DateTime.UtcNow < latchDeadline)
                {
                    await Task.Delay(20, TestContext.Current.CancellationToken);
                }

                Assert.True(admission.HasIntegrityFailure);
                Assert.True(admission.RequiresAuditVerification);
                Assert.False(retryService.ShouldAttemptNow());
                Assert.NotNull(health.Snapshot().LastFailureType);

                // Switch probes to succeed: concurrent periodic ticks keep calling MarkSuccess repeatedly!
                Volatile.Write(ref mode, 1);
                health.MarkSuccess(DateTimeOffset.UtcNow);
                admission.MarkVerified();
                // Absorb any straggler probe already inside ExecuteCheckpointOperationOnceAsync before latch.
                await Task.Delay(80, TestContext.Current.CancellationToken);
                var probesAtLatch = Volatile.Read(ref retryProbes);
                await Task.Delay(250, TestContext.Current.CancellationToken);

                Assert.Equal(probesAtLatch, Volatile.Read(ref retryProbes)); // zero retries after latch!
                Assert.False(retryService.ShouldAttemptNow());
                Assert.True(admission.HasIntegrityFailure);
                Assert.True(admission.RequiresAuditVerification);
                Assert.NotNull(health.Snapshot().LastFailureType);
                Assert.Equal(HealthStatus.Unhealthy, (await healthCheck.CheckHealthAsync(new HealthCheckContext())).Status);

                await using var guardHost = await StartAdmissionHostAsync(
                    new TestHostEnvironment(Environments.Production, Path.Combine(root, "content")), cfg, admission);
                using var httpClient = guardHost.GetTestClient();
                await AssertNormalRouteBlocked503Async(httpClient);
            }
            finally
            {
                loopCts.Cancel();
                try { await Task.WhenAll(retryLoop, periodicLoop); }
                catch (OperationCanceledException) { }
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    public sealed class ReadinessAllowAllAuthHandler(
        Microsoft.Extensions.Options.IOptionsMonitor<AuthenticationSchemeOptions> options,
        Microsoft.Extensions.Logging.ILoggerFactory logger,
        System.Text.Encodings.Web.UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString("N"))], "ReadinessTest");
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), "ReadinessTest");
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

    private static IConfiguration BuildConfig(string runtimeCs, string root) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:VendorDb"] = runtimeCs,
            [DatabaseRecoveryStore.StoreDirectoryConfigKey] = Path.Combine(root, "store-" + Guid.NewGuid().ToString("N"))
        }).Build();

    private static async Task<WebApplication> StartAdmissionHostAsync(
        IHostEnvironment environment,
        IConfiguration configuration,
        DatabaseRecoveryAuditAdmissionState admission)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = environment.EnvironmentName,
            ApplicationName = typeof(DatabaseRecoveryCheckpointLatchTests).Assembly.GetName().Name,
            ContentRootPath = Path.GetTempPath()
        });
        builder.WebHost.UseTestServer();
        builder.WebHost.UseSetting("ContentRoot", Path.GetTempPath());
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddConfiguration(configuration);
        builder.Services.AddLogging();
        builder.Services.AddRouting();
        builder.Services.AddSingleton(admission);

        var app = builder.Build();
        app.UseDatabaseRecoveryAuditAdmission();
        app.MapGet("/api/customers", () => Results.Ok(new { ok = true }));
        app.MapGet(DatabaseRecoveryEndpoints.StatusPath, () => Results.Ok(new { revision = 1 }));
        await app.StartAsync();
        return app;
    }

    private static async Task AssertNormalRouteBlocked503Async(HttpClient client)
    {
        using var response = await client.GetAsync("/api/customers");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Contains("application/problem+json", response.Content.Headers.ContentType?.ToString(), StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var keys = doc.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        Assert.True(keys.SetEquals(TwelveProblemKeys));
        Assert.Equal(ErrorCatalog.DatabaseUnavailable, doc.RootElement.GetProperty("errorCode").GetString());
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
