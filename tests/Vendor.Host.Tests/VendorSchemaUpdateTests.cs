using System.Text.Json;
using Faranou.Vendor.Host.Schema;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

public sealed class VendorSchemaUpdateTests
{
    private const string M1 = "20261128161909_VendorLicenseAmendmentDeliveryAcknowledgement";
    private const string M2 = "20261201064250_VendorCustomerSetupWizard";

    // ---- Pure decision rule -------------------------------------------------------------------------------

    [Fact]
    public void Evaluator_NoPending_IsUpToDate()
    {
        var status = VendorSchemaEvaluator.Evaluate([M1, M2], [M1, M2], []);
        Assert.Equal(VendorSchemaState.UpToDate, status.State);
        Assert.Empty(status.Pending);
    }

    [Fact]
    public void Evaluator_ProvenVendorDatabaseBehindModel_RequiresUpdate()
    {
        var status = VendorSchemaEvaluator.Evaluate([M1, M2], [M1], [M2]);
        Assert.Equal(VendorSchemaState.UpdateRequired, status.State);
        Assert.Equal([M2], status.Pending);
    }

    [Fact]
    public void Evaluator_NoMigrationHistory_IsUnsafe()
    {
        // An empty or foreign database must never be built up automatically by a running host.
        var status = VendorSchemaEvaluator.Evaluate([M1, M2], [], [M1, M2]);
        Assert.Equal(VendorSchemaState.Unsafe, status.State);
    }

    [Fact]
    public void Evaluator_UnknownAppliedMigration_IsUnsafe()
    {
        var status = VendorSchemaEvaluator.Evaluate([M1, M2], ["20990101000000_FromAnotherProduct"], [M1, M2]);
        Assert.Equal(VendorSchemaState.Unsafe, status.State);
    }

    // ---- Mode resolution ----------------------------------------------------------------------------------

    [Theory]
    [InlineData("Development", VendorSchemaUpdateMode.Confirm)]
    [InlineData("Production", VendorSchemaUpdateMode.Auto)]
    [InlineData("Staging", VendorSchemaUpdateMode.Auto)]
    [InlineData("Testing", VendorSchemaUpdateMode.Off)]
    public void Resolve_UsesEnvironmentDefault(string environmentName, VendorSchemaUpdateMode expected)
    {
        var options = VendorSchemaUpdateOptions.Resolve(new ConfigurationBuilder().Build(), Env(environmentName));
        Assert.Equal(expected, options.Mode);
    }

    [Fact]
    public void Resolve_ExplicitConfigurationOverridesDefault()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["SchemaUpdate:Mode"] = "off" })
            .Build();
        Assert.Equal(VendorSchemaUpdateMode.Off, VendorSchemaUpdateOptions.Resolve(configuration, Env("Production")).Mode);
    }

    [Theory]
    [InlineData("Maybe")]
    [InlineData("7")]
    public void Resolve_InvalidValue_FailsClosed(string value)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["SchemaUpdate:Mode"] = value })
            .Build();
        Assert.Throws<InvalidOperationException>(() => VendorSchemaUpdateOptions.Resolve(configuration, Env("Production")));
    }

    // ---- Guard --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("/api/vendor/customers", true)]
    [InlineData("/api/vendor/metrics/overview", true)]
    [InlineData("/api/auth/password", false)]
    [InlineData("/api/auth/me", false)]
    [InlineData("/api/bootstrap/status", false)]
    [InlineData("/api/system/schema", false)]
    [InlineData("/api/development/database-setup/status", false)]
    [InlineData("/API/Auth/Password", false)]
    [InlineData("/health/live", false)]
    [InlineData("/", false)]
    public void Guard_OnlyCoversDataApis(string path, bool guarded)
    {
        Assert.Equal(guarded, VendorSchemaEndpoints.IsGuardedPath(path));
    }

    [Fact]
    public async Task Guard_UpdateRequired_Answers503WithStableCode()
    {
        var service = Service(VendorSchemaUpdateMode.Confirm, Status(VendorSchemaState.UpdateRequired, M2));
        var (reached, context, body) = await RunGuardAsync(service, "/api/vendor/customers");

        Assert.False(reached);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        Assert.Equal("schema_update_required", body.GetProperty("error").GetString());
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task Guard_Unsafe_Answers503WithUnsafeCode()
    {
        var service = Service(VendorSchemaUpdateMode.Auto, Status(VendorSchemaState.Unsafe, M1, M2));
        var (reached, context, body) = await RunGuardAsync(service, "/api/vendor/customers");

        Assert.False(reached);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        Assert.Equal("schema_state_unsafe", body.GetProperty("error").GetString());
    }

    [Theory]
    [InlineData(VendorSchemaState.UpToDate)]
    [InlineData(VendorSchemaState.Unavailable)]
    public async Task Guard_UpToDateOrUnreadable_PassesThrough(VendorSchemaState state)
    {
        var service = Service(VendorSchemaUpdateMode.Confirm, Status(state));
        var (reached, context, _) = await RunGuardAsync(service, "/api/vendor/customers");

        Assert.True(reached);
        Assert.NotEqual(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
    }

    [Fact]
    public async Task Guard_AuthAndSystemPaths_AreNeverBlocked()
    {
        var service = Service(VendorSchemaUpdateMode.Confirm, Status(VendorSchemaState.UpdateRequired, M2));
        foreach (var path in new[] { "/api/auth/password", "/api/system/schema", "/api/bootstrap/status" })
        {
            var (reached, _, _) = await RunGuardAsync(service, path);
            Assert.True(reached, path);
        }

        Assert.Equal(0, service.ReadCount);
    }

    [Fact]
    public async Task Guard_OffMode_NeverReadsTheDatabase()
    {
        var service = Service(VendorSchemaUpdateMode.Off, Status(VendorSchemaState.UpdateRequired, M2));
        var (reached, _, _) = await RunGuardAsync(service, "/api/vendor/customers");

        Assert.True(reached);
        Assert.Equal(0, service.ReadCount);
    }

    [Fact]
    public async Task Guard_CachesStatusBetweenRequests()
    {
        var service = Service(VendorSchemaUpdateMode.Confirm, Status(VendorSchemaState.UpToDate));
        await RunGuardAsync(service, "/api/vendor/customers");
        await RunGuardAsync(service, "/api/vendor/customers");

        Assert.Equal(1, service.ReadCount);
    }

    [Fact]
    public async Task Guard_AutoModeWhileMigrating_SaysUpdateIsInProgress()
    {
        var service = Service(VendorSchemaUpdateMode.Auto, Status(VendorSchemaState.UpdateRequired, M2));
        var (reached, context, body) = await RunGuardAsync(service, "/api/vendor/customers");

        Assert.False(reached);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        Assert.Contains("در حال انجام", body.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cache_StaleReadStartedBeforeApply_IsNotCachedAfterwards()
    {
        var service = Service(
            VendorSchemaUpdateMode.Confirm,
            Status(VendorSchemaState.UpdateRequired, M2),
            Status(VendorSchemaState.UpToDate));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.FirstReadGate = gate.Task;

        // A guard request reads "update required" and is still in flight while the migration completes.
        var staleRead = service.GetStatusAsync(allowCached: true, CancellationToken.None);
        var applied = await service.ApplyAsync("admin-confirm", null, CancellationToken.None);
        gate.SetResult();
        var stale = await staleRead;

        Assert.Equal(VendorSchemaApplyOutcome.Applied, applied.Outcome);
        Assert.Equal(VendorSchemaState.UpdateRequired, stale.State);
        var fresh = await service.GetStatusAsync(allowCached: true, CancellationToken.None);
        Assert.Equal(VendorSchemaState.UpToDate, fresh.State);
    }

    // ---- Apply --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Apply_UpToDate_DoesNothing()
    {
        var service = Service(VendorSchemaUpdateMode.Confirm, Status(VendorSchemaState.UpToDate));
        var result = await service.ApplyAsync("test", null, CancellationToken.None);

        Assert.Equal(VendorSchemaApplyOutcome.NothingToDo, result.Outcome);
        Assert.Equal(0, service.MigrateCount);
    }

    [Theory]
    [InlineData(VendorSchemaState.Unsafe, "database_not_proven_vendor")]
    [InlineData(VendorSchemaState.Unavailable, "schema_state_unavailable")]
    public async Task Apply_NotProvenVendorDatabase_IsRefusedWithoutDdl(VendorSchemaState state, string code)
    {
        var service = Service(VendorSchemaUpdateMode.Auto, Status(state, M1, M2));
        var result = await service.ApplyAsync("test", null, CancellationToken.None);

        Assert.Equal(VendorSchemaApplyOutcome.Refused, result.Outcome);
        Assert.Equal(code, result.ErrorCode);
        Assert.Equal(0, service.MigrateCount);
        Assert.Equal(code, service.LastFailureCode);
    }

    [Fact]
    public async Task Apply_UpdateRequired_AppliesOnceRecordsAuditAndClearsFailure()
    {
        var audit = new RecordingAuditWriter();
        var service = Service(
            VendorSchemaUpdateMode.Confirm,
            audit,
            Status(VendorSchemaState.UpdateRequired, M2),
            Status(VendorSchemaState.UpToDate));
        var actor = Guid.NewGuid();

        var result = await service.ApplyAsync("admin-confirm", actor, CancellationToken.None);

        Assert.Equal(VendorSchemaApplyOutcome.Applied, result.Outcome);
        Assert.Equal([M2], result.Migrations);
        Assert.True(result.AuditRecorded);
        Assert.Equal(1, service.MigrateCount);
        var request = Assert.Single(audit.Requests);
        Assert.Equal("vendor.schema.migrated", request.ActionCode);
        Assert.Equal(actor, request.ActorUserId);
        Assert.Equal(M2, request.SubjectId);
        Assert.Null(service.LastFailureCode);
        Assert.NotNull(service.LastApply);
        Assert.Equal("admin-confirm", service.LastApply!.Trigger);
    }

    [Fact]
    public void Apply_AuditActionCode_MatchesTheAuditWriterNamingRule()
    {
        // Mirrors VendorAuditWriter.ActionCodePattern (internal to Vendor.Persistence): lowercase, dot/dash separated.
        var pattern = new System.Text.RegularExpressions.Regex("^[a-z][a-z0-9]*(?:[.-][a-z0-9]+)*$");
        Assert.Matches(pattern, "vendor.schema.migrated");
    }

    [Fact]
    public async Task Apply_MigrationThrows_ReportsStableCodeAndLeavesNoLastApply()
    {
        var service = Service(VendorSchemaUpdateMode.Confirm, Status(VendorSchemaState.UpdateRequired, M2));
        service.MigrateException = new InvalidOperationException("secret object name must not leak");

        var result = await service.ApplyAsync("admin-confirm", Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(VendorSchemaApplyOutcome.Failed, result.Outcome);
        Assert.Equal("migration_failed", result.ErrorCode);
        Assert.DoesNotContain("secret", result.ErrorCode, StringComparison.Ordinal);
        Assert.Null(service.LastApply);
        Assert.Equal("migration_failed", service.LastFailureCode);
    }

    [Fact]
    public async Task Apply_AuditFailure_StillReportsAppliedButFlagsMissingAudit()
    {
        var audit = new RecordingAuditWriter { Throw = true };
        var service = Service(
            VendorSchemaUpdateMode.Confirm,
            audit,
            Status(VendorSchemaState.UpdateRequired, M2),
            Status(VendorSchemaState.UpToDate));

        var result = await service.ApplyAsync("admin-confirm", Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(VendorSchemaApplyOutcome.Applied, result.Outcome);
        Assert.False(result.AuditRecorded);
    }

    [Fact]
    public async Task Apply_ConcurrentCalls_RunMigrationsOnlyOnce()
    {
        var service = Service(
            VendorSchemaUpdateMode.Confirm,
            Status(VendorSchemaState.UpdateRequired, M2),
            Status(VendorSchemaState.UpToDate));
        service.MigrateDelay = TimeSpan.FromMilliseconds(100);

        var results = await Task.WhenAll(
            service.ApplyAsync("a", null, CancellationToken.None),
            service.ApplyAsync("b", null, CancellationToken.None));

        Assert.Equal(1, service.MigrateCount);
        Assert.Contains(results, item => item.Outcome == VendorSchemaApplyOutcome.Applied);
        Assert.Contains(results, item => item.Outcome == VendorSchemaApplyOutcome.NothingToDo);
    }

    // ---- Startup ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Startup_Auto_AppliesPendingMigrations()
    {
        var service = Service(
            VendorSchemaUpdateMode.Auto,
            Status(VendorSchemaState.UpdateRequired, M2),
            Status(VendorSchemaState.UpToDate));

        await VendorSchemaStartup.EnforceAsync(service, NullLogger.Instance, CancellationToken.None);

        Assert.Equal(1, service.MigrateCount);
        Assert.Equal("startup-auto", service.LastApply!.Trigger);
    }

    [Theory]
    [InlineData(VendorSchemaUpdateMode.Confirm)]
    [InlineData(VendorSchemaUpdateMode.Off)]
    public async Task Startup_ConfirmAndOff_NeverTouchTheDatabase(VendorSchemaUpdateMode mode)
    {
        var service = Service(mode, Status(VendorSchemaState.UpdateRequired, M2));

        await VendorSchemaStartup.EnforceAsync(service, NullLogger.Instance, CancellationToken.None);

        Assert.Equal(0, service.ReadCount);
        Assert.Equal(0, service.MigrateCount);
    }

    [Fact]
    public async Task Startup_Auto_FailureDoesNotStopTheHostAndGuardExplainsIt()
    {
        var service = Service(VendorSchemaUpdateMode.Auto, Status(VendorSchemaState.UpdateRequired, M2));
        service.MigrateException = new InvalidOperationException("boom");

        await VendorSchemaStartup.EnforceAsync(service, NullLogger.Instance, CancellationToken.None);
        var (reached, context, body) = await RunGuardAsync(service, "/api/vendor/customers");

        Assert.False(reached);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        Assert.Equal("schema_update_failed", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task StartupService_Auto_AppliesInBackgroundAndNeverThrows()
    {
        var service = Service(
            VendorSchemaUpdateMode.Auto,
            Status(VendorSchemaState.UpdateRequired, M2),
            Status(VendorSchemaState.UpToDate));
        using var hosted = new VendorSchemaStartupService(service, NullLogger<VendorSchemaStartupService>.Instance);

        await hosted.StartAsync(CancellationToken.None);
        await hosted.ExecuteTask!;
        await hosted.StopAsync(CancellationToken.None);

        Assert.Equal(1, service.MigrateCount);
        Assert.Equal("startup-auto", service.LastApply!.Trigger);
    }

    // ---- Helpers ------------------------------------------------------------------------------------------

    private static VendorSchemaStatus Status(VendorSchemaState state, params string[] pending) =>
        new(state, pending, 1);

    private static TestSchemaService Service(VendorSchemaUpdateMode mode, params VendorSchemaStatus[] statuses) =>
        Service(mode, new RecordingAuditWriter(), statuses);

    private static TestSchemaService Service(
        VendorSchemaUpdateMode mode, RecordingAuditWriter audit, params VendorSchemaStatus[] statuses)
    {
        var services = new ServiceCollection().AddSingleton<IVendorAuditWriter>(audit).BuildServiceProvider();
        return new TestSchemaService(
            services.GetRequiredService<IServiceScopeFactory>(),
            new VendorSchemaUpdateOptions(mode),
            statuses);
    }

    private static async Task<(bool Reached, HttpContext Context, JsonElement Body)> RunGuardAsync(
        VendorSchemaService service, string path)
    {
        var services = new ServiceCollection().AddSingleton(service).BuildServiceProvider();
        var app = new ApplicationBuilder(services);
        app.UseVendorSchemaGuard();
        var reached = false;
        app.Run(_ =>
        {
            reached = true;
            return Task.CompletedTask;
        });

        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();
        await app.Build()(context);

        context.Response.Body.Position = 0;
        var text = await new StreamReader(context.Response.Body).ReadToEndAsync();
        var body = string.IsNullOrWhiteSpace(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
        return (reached, context, body);
    }

    private static IHostEnvironment Env(string name) => new TestEnvironment { EnvironmentName = name };

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = string.Empty;
        public string ApplicationName { get; set; } = "Test";
        public string ContentRootPath { get; set; } = string.Empty;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private sealed class RecordingAuditWriter : IVendorAuditWriter
    {
        public List<VendorAuditWriteRequest> Requests { get; } = [];
        public bool Throw { get; set; }

        public Task<VendorAuditWriteResult> AppendAsync(VendorAuditWriteRequest request, CancellationToken cancellationToken = default)
        {
            if (Throw) throw new InvalidOperationException("audit down");
            Requests.Add(request);
            return Task.FromResult(new VendorAuditWriteResult(Guid.NewGuid(), "h", "p"));
        }
    }

    private sealed class TestSchemaService(
        IServiceScopeFactory scopeFactory,
        VendorSchemaUpdateOptions options,
        IReadOnlyList<VendorSchemaStatus> statuses)
        : VendorSchemaService(
            scopeFactory,
            new ConfigurationBuilder().Build(),
            options,
            TimeProvider.System,
            NullLogger<VendorSchemaService>.Instance)
    {
        private int _readCount;
        private int _migrateCount;

        public int ReadCount => Volatile.Read(ref _readCount);
        public int MigrateCount => Volatile.Read(ref _migrateCount);
        public Exception? MigrateException { get; set; }
        public TimeSpan MigrateDelay { get; set; }

        /// <summary>When set, only the first read waits for it (after choosing its answer), simulating a slow query.</summary>
        public Task? FirstReadGate { get; set; }

        protected internal override async Task<VendorSchemaStatus> ReadStatusAsync(CancellationToken cancellationToken)
        {
            // After a successful migrate the stub moves to the next scripted status (normally UpToDate).
            // A real database only changes after a migration ran, never merely because it was read again.
            var index = MigrateCount > 0 ? statuses.Count - 1 : 0;
            var isFirstRead = Interlocked.Increment(ref _readCount) == 1;
            var answer = statuses[index];
            if (isFirstRead && FirstReadGate is not null) await FirstReadGate;
            return answer;
        }

        protected internal override async Task RunMigrationsAsync(string? migrationConnection)
        {
            if (MigrateDelay > TimeSpan.Zero) await Task.Delay(MigrateDelay);
            if (MigrateException is not null) throw MigrateException;
            Interlocked.Increment(ref _migrateCount);
        }
    }
}
