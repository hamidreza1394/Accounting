using System.Net;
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

            // Even though admission already required verification, MarkVerified on retry or direct call stays a no-op.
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
