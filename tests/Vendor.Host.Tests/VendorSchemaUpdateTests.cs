using System.Text.Json;
using Faranou.Vendor.Host.Schema;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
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
    [InlineData("Development", VendorSchemaUpdateMode.Auto)]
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
        Assert.Equal("schema_update_required", body.GetProperty("errorCode").GetString());
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task Guard_Unsafe_Answers503WithUnsafeCode()
    {
        var service = Service(VendorSchemaUpdateMode.Auto, Status(VendorSchemaState.Unsafe, M1, M2));
        var (reached, context, body) = await RunGuardAsync(service, "/api/vendor/customers");

        Assert.False(reached);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        Assert.Equal("schema_state_unsafe", body.GetProperty("errorCode").GetString());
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
        Assert.Contains("در حال انجام", body.GetProperty("userMessage").GetString(), StringComparison.Ordinal);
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
    [InlineData(VendorSchemaState.ReviewRequired, "destructive_migration_requires_review")]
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
        // The real audit writer only accepts a GUID SubjectId and allow-listed metadata; the migration id must not
        // be sent as SubjectId (it made every schema-update audit append fail with ArgumentException).
        Assert.Null(request.SubjectId);
        Assert.True(Faranou.Vendor.Persistence.Auditing.VendorAuditMetadata.TryNormalize(request.MetadataJson, out var normalized));
        using (var metadata = System.Text.Json.JsonDocument.Parse(normalized!))
        {
            Assert.Equal("schema", metadata.RootElement.GetProperty("field").GetString());
            Assert.Equal(M2, metadata.RootElement.GetProperty("to").GetString());
        }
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
        Assert.Equal("schema_update_failed", body.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task StartupService_Auto_AppliesInBackgroundAndNeverThrows()
    {
        var service = Service(
            VendorSchemaUpdateMode.Auto,
            Status(VendorSchemaState.UpdateRequired, M2),
            Status(VendorSchemaState.UpToDate));
        using var hosted = new RecordingStartupService(service);

        await hosted.StartAsync(CancellationToken.None);
        await hosted.ExecuteTask!;
        await hosted.StopAsync(CancellationToken.None);

        Assert.Equal(1, service.MigrateCount);
        Assert.Equal("startup-auto", service.LastApply!.Trigger);
    }

    // ---- P1: the database that is checked is exactly the database that is changed ------------------------

    [Fact]
    public async Task Apply_MigrationConnectionReachesAnotherDatabase_IsRefusedWithoutDdl()
    {
        // The runtime login reads a proven Vendor database that is merely behind, but the DDL login is pointed at a
        // different database (for example the Customer database). Nothing may be executed there.
        var service = ServiceWithMigrationConnection(
            VendorSchemaUpdateMode.Auto, Status(VendorSchemaState.UpdateRequired, M2), Status(VendorSchemaState.UpToDate));
        service.RuntimeIdentity = IdentityA;
        service.TargetIdentity = IdentityB;

        var result = await service.ApplyAsync("test", null, CancellationToken.None);

        Assert.Equal(VendorSchemaApplyOutcome.Refused, result.Outcome);
        Assert.Equal("migration_target_mismatch", result.ErrorCode);
        Assert.Equal(0, service.MigrateCount);
        Assert.Equal(0, service.TargetReadCount);
        Assert.True(service.TargetDisposed);
        Assert.Null(service.LastApply);
        Assert.Equal("migration_target_mismatch", service.LastFailureCode);
    }

    [Theory]
    [InlineData("SQL01", "FaranoVendor", "99999999-9999-9999-9999-999999999999")] // same name, different database (alias/proxy)
    [InlineData("SQL02", "FaranoVendor", "11111111-1111-1111-1111-111111111111")] // other server, copied database
    [InlineData("SQL01", "FaranoVendor2", "11111111-1111-1111-1111-111111111111")] // other database on the same server
    public async Task Apply_AnyPartOfTheIdentityDiffering_IsRefusedWithoutDdl(string server, string database, string broker)
    {
        var service = ServiceWithMigrationConnection(
            VendorSchemaUpdateMode.Confirm, Status(VendorSchemaState.UpdateRequired, M2), Status(VendorSchemaState.UpToDate));
        service.TargetIdentity = new VendorDatabaseIdentity(server, database, broker);

        var result = await service.ApplyAsync("test", null, CancellationToken.None);

        Assert.Equal("migration_target_mismatch", result.ErrorCode);
        Assert.Equal(0, service.MigrateCount);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Apply_IdentityNotProvable_IsRefusedWithoutDdl(bool runtimeReadable, bool targetReadable)
    {
        var service = ServiceWithMigrationConnection(
            VendorSchemaUpdateMode.Confirm, Status(VendorSchemaState.UpdateRequired, M2), Status(VendorSchemaState.UpToDate));
        service.RuntimeIdentity = runtimeReadable ? IdentityA : null;
        service.TargetIdentity = targetReadable ? IdentityA : null;

        var result = await service.ApplyAsync("test", null, CancellationToken.None);

        Assert.Equal(VendorSchemaApplyOutcome.Refused, result.Outcome);
        Assert.Equal("migration_target_unproven", result.ErrorCode);
        Assert.Equal(0, service.MigrateCount);
    }

    [Fact]
    public async Task Apply_PartiallyReadIdentity_IsNeverProven()
    {
        // An identity with a blank part is treated as unreadable by the type itself.
        Assert.False(new VendorDatabaseIdentity("SQL01", "FaranoVendor", "").IsProven);
        Assert.False(new VendorDatabaseIdentity("", "FaranoVendor", "g").IsProven);
        Assert.False(new VendorDatabaseIdentity("SQL01", " ", "g").IsProven);
        Assert.True(IdentityA.IsProven);

        var service = ServiceWithMigrationConnection(
            VendorSchemaUpdateMode.Confirm, Status(VendorSchemaState.UpdateRequired, M2), Status(VendorSchemaState.UpToDate));
        service.RuntimeIdentity = new VendorDatabaseIdentity("SQL01", "FaranoVendor", "");
        service.TargetIdentity = new VendorDatabaseIdentity("SQL01", "FaranoVendor", "");

        var result = await service.ApplyAsync("test", null, CancellationToken.None);

        Assert.Equal("migration_target_unproven", result.ErrorCode);
        Assert.Equal(0, service.MigrateCount);
    }

    [Fact]
    public async Task Apply_MigrationConnectionTemporarilyUnreachable_IsRefusedWithoutDdlAsRetryable()
    {
        var service = ServiceWithMigrationConnection(
            VendorSchemaUpdateMode.Confirm, Status(VendorSchemaState.UpdateRequired, M2), Status(VendorSchemaState.UpToDate));
        service.OpenTargetException = new TransientTestException();

        var result = await service.ApplyAsync("test", null, CancellationToken.None);

        Assert.Equal("migration_target_unavailable", result.ErrorCode);
        Assert.Equal(0, service.MigrateCount);
    }

    [Fact]
    public async Task Apply_MigrationConnectionRejected_IsRefusedWithoutDdlAndNotLeakingDetails()
    {
        var service = ServiceWithMigrationConnection(
            VendorSchemaUpdateMode.Confirm, Status(VendorSchemaState.UpdateRequired, M2), Status(VendorSchemaState.UpToDate));
        service.OpenTargetException = new InvalidOperationException("login failed for user 'ddl'");

        var result = await service.ApplyAsync("test", null, CancellationToken.None);

        Assert.Equal("migration_target_rejected", result.ErrorCode);
        Assert.Equal(0, service.MigrateCount);
        Assert.DoesNotContain("ddl", result.ErrorCode ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Apply_RuntimeDatabaseStillBehindAfterMigrate_IsNeverReportedAsApplied()
    {
        // Identities matched (for example a cloned host with a restored copy) but the database the application
        // reads is still behind: the DDL went elsewhere, so the result is a failure, not "applied".
        var service = ServiceWithMigrationConnection(
            VendorSchemaUpdateMode.Confirm, Status(VendorSchemaState.UpdateRequired, M2), Status(VendorSchemaState.UpToDate));
        service.RuntimeStatusAfterMigrate = Status(VendorSchemaState.UpdateRequired, M2);

        var result = await service.ApplyAsync("test", null, CancellationToken.None);

        Assert.Equal(VendorSchemaApplyOutcome.Failed, result.Outcome);
        Assert.Equal("migration_runtime_not_updated", result.ErrorCode);
        Assert.Null(service.LastApply);
        Assert.Equal("migration_runtime_not_updated", service.LastFailureCode);
    }

    [Fact]
    public async Task Apply_RuntimeUnreadableAfterMigrate_DoesNotTurnASuccessIntoAFailure()
    {
        var service = ServiceWithMigrationConnection(
            VendorSchemaUpdateMode.Confirm, Status(VendorSchemaState.UpdateRequired, M2), Status(VendorSchemaState.UpToDate));
        service.RuntimeStatusAfterMigrate = Status(VendorSchemaState.Unavailable);

        var result = await service.ApplyAsync("test", null, CancellationToken.None);

        Assert.Equal(VendorSchemaApplyOutcome.Applied, result.Outcome);
    }

    [Fact]
    public async Task Apply_SuccessfulNothingToDo_ClearsAStaleFailureCode()
    {
        var service = Service(VendorSchemaUpdateMode.Confirm, Status(VendorSchemaState.Unsafe, M1, M2));
        service.ReadScript = new Queue<VendorSchemaStatus>([Status(VendorSchemaState.Unsafe, M1, M2), Status(VendorSchemaState.UpToDate)]);

        await service.ApplyAsync("test", null, CancellationToken.None);
        Assert.Equal("database_not_proven_vendor", service.LastFailureCode);

        var second = await service.ApplyAsync("test", null, CancellationToken.None);

        Assert.Equal(VendorSchemaApplyOutcome.NothingToDo, second.Outcome);
        Assert.Null(service.LastFailureCode);
    }

    [Fact]
    public void PermanentFailureClassification_NonSqlErrorsAreConfigurationProblems()
    {
        Assert.True(VendorSchemaService.ClassifyPermanentFailure(new InvalidOperationException("not configured")));
        Assert.True(VendorSchemaService.ClassifyPermanentFailure(new AggregateException(new ArgumentException("bad"))));
    }

    [Fact]
    public async Task Apply_TargetHistoryIsNotAProvenVendorDatabase_IsRefusedEvenWhenRuntimeLooksFine()
    {
        // Identity matches, but the history read on the DDL connection itself is not Vendor's: the safety check is
        // evaluated on the real migration target, not only on what the runtime login saw.
        var service = ServiceWithMigrationConnection(
            VendorSchemaUpdateMode.Auto, Status(VendorSchemaState.UpdateRequired, M2), Status(VendorSchemaState.UpToDate));
        service.TargetStatusOverride = Status(VendorSchemaState.Unsafe, M1, M2);

        var result = await service.ApplyAsync("test", null, CancellationToken.None);

        Assert.Equal("database_not_proven_vendor", result.ErrorCode);
        Assert.Equal(0, service.MigrateCount);
    }

    [Fact]
    public async Task Apply_TargetHasDestructivePendingMigration_IsRefusedWithoutDdl()
    {
        var service = ServiceWithMigrationConnection(
            VendorSchemaUpdateMode.Auto, Status(VendorSchemaState.UpdateRequired, M2), Status(VendorSchemaState.UpToDate));
        service.TargetStatusOverride = Status(VendorSchemaState.ReviewRequired, M2);

        var result = await service.ApplyAsync("test", null, CancellationToken.None);

        Assert.Equal("destructive_migration_requires_review", result.ErrorCode);
        Assert.Equal(0, service.MigrateCount);
    }

    [Fact]
    public async Task Apply_SameDatabaseThroughSeparateConnection_Applies()
    {
        var service = ServiceWithMigrationConnection(
            VendorSchemaUpdateMode.Confirm, Status(VendorSchemaState.UpdateRequired, M2), Status(VendorSchemaState.UpToDate));

        var result = await service.ApplyAsync("admin-confirm", Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(VendorSchemaApplyOutcome.Applied, result.Outcome);
        Assert.Equal(1, service.MigrateCount);
        Assert.True(service.TargetOpened);
        Assert.True(service.TargetDisposed);
        Assert.Equal([M2], result.Migrations);
    }

    [Fact]
    public async Task Apply_HistoryStillBehindAfterMigrate_IsReportedAsFailedVerification()
    {
        // A migration run that "succeeds" but leaves pending migrations must not be reported as applied.
        var service = Service(
            VendorSchemaUpdateMode.Confirm,
            Status(VendorSchemaState.UpdateRequired, M2));

        var result = await service.ApplyAsync("test", null, CancellationToken.None);

        Assert.Equal(VendorSchemaApplyOutcome.Failed, result.Outcome);
        Assert.Equal("migration_verification_failed", result.ErrorCode);
        Assert.Null(service.LastApply);
    }

    // ---- Destructive / opaque migrations are never applied by the application ------------------------------

    [Fact]
    public void Evaluator_PendingMigrationNeedingReview_IsReviewRequiredNotUpdateRequired()
    {
        var status = VendorSchemaEvaluator.Evaluate([M1, M2], [M1], [M2], [M2]);

        Assert.Equal(VendorSchemaState.ReviewRequired, status.State);
        Assert.Equal([M2], status.ReviewRequired);
    }

    [Fact]
    public void Evaluator_ReviewRequiredNeverOverridesTheNotProvenVendorRule()
    {
        // No history: Unsafe wins, so the panel never suggests a manual script for a foreign database.
        var status = VendorSchemaEvaluator.Evaluate([M1, M2], [], [M1, M2], [M2]);

        Assert.Equal(VendorSchemaState.Unsafe, status.State);
    }

    [Fact]
    public async Task Guard_ReviewRequired_Answers503WithReviewCode()
    {
        var service = Service(VendorSchemaUpdateMode.Auto, Status(VendorSchemaState.ReviewRequired, M2));

        var (reached, context, body) = await RunGuardAsync(service, "/api/vendor/customers");

        Assert.False(reached);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        Assert.Equal("schema_review_required", body.GetProperty("errorCode").GetString());
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task Guard_ReviewRequired_PointsToTheReadOnlyStatusCommandWithoutNamingMigrations()
    {
        var service = Service(VendorSchemaUpdateMode.Auto, Status(VendorSchemaState.ReviewRequired, M2));

        var (reached, _, body) = await RunGuardAsync(service, "/api/auth/password");

        Assert.False(reached);
        var message = body.GetProperty("userMessage").GetString();
        Assert.Contains("database-status", message, StringComparison.Ordinal);
        // The sign-in page is anonymous: migration ids are never part of its answer.
        Assert.DoesNotContain(M2, body.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Startup_Auto_ReviewRequiredLogsTheBlockingMigrationsAndTheStatusCommand()
    {
        var status = Status(VendorSchemaState.ReviewRequired, M1, M2) with { ReviewRequired = [M2] };
        var service = Service(VendorSchemaUpdateMode.Auto, status);
        var logger = new MessageLogger();

        await VendorSchemaStartup.EnforceAsync(service, logger, CancellationToken.None);

        var message = Assert.Single(logger.Messages);
        Assert.Contains($"{M1}, {M2}", message, StringComparison.Ordinal);
        Assert.Contains($"[{M2}]", message, StringComparison.Ordinal);
        Assert.Contains("database-status", message, StringComparison.Ordinal);
        Assert.Equal(0, service.MigrateCount);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(150)]
    public void AuditMetadataForAnyEfMigrationIdLengthIsAcceptedByTheAuditWriterRules(int length)
    {
        var migrationId = "20261208000000_" + new string('A', length - 15 > 0 ? length - 15 : 1);
        migrationId = migrationId.Length > length ? migrationId[..length] : migrationId;

        var metadata = VendorSchemaService.BuildAuditMetadata(migrationId);

        Assert.True(Faranou.Vendor.Persistence.Auditing.VendorAuditMetadata.TryNormalize(metadata, out var normalized));
        using var document = System.Text.Json.JsonDocument.Parse(normalized!);
        Assert.Equal("schema", document.RootElement.GetProperty("field").GetString());
        Assert.StartsWith(migrationId[..Math.Min(64, migrationId.Length)], document.RootElement.GetProperty("to").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(40)]
    [InlineData(64)]
    [InlineData(100)]
    [InlineData(150)]
    public void AuditMetadataKeepsTheFullPersianMigrationIdUnescapedWithinTheJsonCap(int length)
    {
        var migrationId = "20261208000000_" + new string('\u0641', length - 15);

        var metadata = VendorSchemaService.BuildAuditMetadata(migrationId);

        Assert.True(Faranou.Vendor.Persistence.Auditing.VendorAuditMetadata.TryNormalize(metadata, out var normalized), metadata);
        Assert.True(normalized!.Length <= 500);
        Assert.Contains('\u0641', normalized);
        using var document = System.Text.Json.JsonDocument.Parse(normalized);
        var root = document.RootElement;
        Assert.Equal("schema", root.GetProperty("field").GetString());
        var full = length <= 64 ? root.GetProperty("to").GetString() : root.GetProperty("reason").GetString();
        Assert.Equal(migrationId, full);
    }

    [Theory]
    [InlineData("Server=localhost;Database=V", "Server=localhost;Database=V;User ID=m;Password=x", true)]
    [InlineData("Server=LOCALHOST;Database=v", "Server=localhost;Database=V;Integrated Security=True", true)]
    [InlineData("Server=localhost;Database=V", "Server=other;Database=V;User ID=m;Password=x", false)]
    [InlineData("Server=localhost;Database=V", "Server=localhost;Database=W;User ID=m;Password=x", false)]
    [InlineData("", "Server=localhost;Database=V;User ID=m;Password=x", false)]
    public void SavedMigrationConnectionIsOnlyUsedForTheSameServerAndDatabase(string runtime, string migration, bool expected) =>
        Assert.Equal(expected, Program.TargetsSameDatabase(runtime, migration));

    private sealed class MessageLogger : ILogger
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }

    [Fact]
    public async Task Startup_Auto_ReviewRequiredIsNeverApplied()
    {
        var service = Service(VendorSchemaUpdateMode.Auto, Status(VendorSchemaState.ReviewRequired, M2));

        var result = await VendorSchemaStartup.EnforceAsync(service, NullLogger.Instance, CancellationToken.None);

        Assert.Equal(VendorSchemaStartupResult.Blocked, result);
        Assert.Equal(0, service.MigrateCount);
        Assert.False(service.TargetOpened);
    }

    [Theory]
    [InlineData(typeof(DropTableOperation), true)]
    [InlineData(typeof(DropColumnOperation), true)]
    [InlineData(typeof(DropSchemaOperation), true)]
    [InlineData(typeof(AlterColumnOperation), true)]
    [InlineData(typeof(DeleteDataOperation), true)]
    [InlineData(typeof(UpdateDataOperation), true)]
    [InlineData(typeof(SqlOperation), true)]
    [InlineData(typeof(RenameTableOperation), true)]
    [InlineData(typeof(RenameColumnOperation), true)]
    [InlineData(typeof(AlterTableOperation), true)]
    [InlineData(typeof(AlterDatabaseOperation), true)]
    [InlineData(typeof(DropSequenceOperation), true)]
    [InlineData(typeof(AlterSequenceOperation), true)]
    [InlineData(typeof(RestartSequenceOperation), true)]
    [InlineData(typeof(AddColumnOperation), false)]
    [InlineData(typeof(CreateTableOperation), false)]
    [InlineData(typeof(CreateIndexOperation), false)]
    [InlineData(typeof(DropIndexOperation), false)]
    [InlineData(typeof(AddForeignKeyOperation), false)]
    [InlineData(typeof(AddCheckConstraintOperation), false)]
    [InlineData(typeof(InsertDataOperation), false)]
    public void Classifier_AppliesOnlyKnownAdditiveOperations_EverythingElseNeedsReview(Type operationType, bool risky)
    {
        var operation = (MigrationOperation)Activator.CreateInstance(operationType)!;

        Assert.Equal(risky, VendorMigrationInspector.IsRisky(operation));
    }

    [Fact]
    public void Classifier_ComputedColumnSqlIsOpaqueAndNeedsReview_ButAPlainColumnIsFine()
    {
        Assert.True(VendorMigrationInspector.IsRisky(new AddColumnOperation { Name = "C", Table = "T", ClrType = typeof(int), ComputedColumnSql = "[A]+[B]" }));
        Assert.False(VendorMigrationInspector.IsRisky(new AddColumnOperation { Name = "C", Table = "T", ClrType = typeof(int), IsNullable = true }));
    }

    [Fact]
    public void Classifier_AnOperationTypeTheListDoesNotKnowFailsClosed()
    {
        Assert.True(VendorMigrationInspector.IsRisky(new UnknownCustomOperation()));
    }

    private sealed class UnknownCustomOperation : MigrationOperation;

    [Fact]
    public void Classifier_RealMigrationsOfThisBuild_AreLoadedAndTheLatestAdditiveOneIsNotFlagged()
    {
        // No connection is opened: only the compiled migration assembly is inspected.
        var options = new DbContextOptionsBuilder<VendorDbContext>()
            .UseSqlServer("Server=unused;Database=unused;Trusted_Connection=True;TrustServerCertificate=True")
            .Options;
        using var db = new VendorDbContext(options);

        var flagged = VendorMigrationInspector.FindReviewRequired(db, [M2]);
        var unknown = VendorMigrationInspector.FindReviewRequired(db, ["29990101000000_NotInThisBuild"]);

        Assert.Empty(flagged);
        Assert.Equal(["29990101000000_NotInThisBuild"], unknown);
    }

    // ---- Auto startup: temporary database outage ---------------------------------------------------------

    [Fact]
    public async Task Startup_Auto_RetriesWithBackoffWhileTheDatabaseIsUnavailableThenApplies()
    {
        var service = Service(
            VendorSchemaUpdateMode.Auto,
            Status(VendorSchemaState.UpdateRequired, M2),
            Status(VendorSchemaState.UpToDate));
        service.ReadScript = new Queue<VendorSchemaStatus>(
        [
            Status(VendorSchemaState.Unavailable),
            Status(VendorSchemaState.Unavailable),
            Status(VendorSchemaState.UpdateRequired, M2),
        ]);
        var waits = new List<TimeSpan>();

        var result = await VendorSchemaStartup.EnforceAsync(
            service,
            NullLogger.Instance,
            CancellationToken.None,
            new VendorSchemaStartupPolicy(6, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60)),
            (wait, _) =>
            {
                waits.Add(wait);
                return Task.CompletedTask;
            });

        Assert.Equal(VendorSchemaStartupResult.Applied, result);
        Assert.Equal(1, service.MigrateCount);
        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)], waits);
    }

    [Fact]
    public async Task Startup_Auto_GivesUpAfterTheBoundedBudgetWithoutEverMigrating()
    {
        var service = Service(VendorSchemaUpdateMode.Auto, Status(VendorSchemaState.Unavailable));
        var waits = new List<TimeSpan>();

        var result = await VendorSchemaStartup.EnforceAsync(
            service,
            NullLogger.Instance,
            CancellationToken.None,
            new VendorSchemaStartupPolicy(6, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60)),
            (wait, _) =>
            {
                waits.Add(wait);
                return Task.CompletedTask;
            });

        Assert.Equal(VendorSchemaStartupResult.Unavailable, result);
        Assert.Equal(0, service.MigrateCount);
        Assert.Equal(6, service.ReadCount);
        Assert.Equal(
            [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(60)],
            waits);
    }

    [Fact]
    public async Task Startup_Auto_PermanentMisconfiguration_IsNotRetried()
    {
        var service = Service(VendorSchemaUpdateMode.Auto, new VendorSchemaStatus(VendorSchemaState.Unavailable, [], 0) { Permanent = true });
        var waited = false;

        var result = await VendorSchemaStartup.EnforceAsync(
            service, NullLogger.Instance, CancellationToken.None,
            new VendorSchemaStartupPolicy(6, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60)),
            (_, _) =>
            {
                waited = true;
                return Task.CompletedTask;
            });

        Assert.Equal(VendorSchemaStartupResult.Misconfigured, result);
        Assert.False(waited);
        Assert.Equal(1, service.ReadCount);
        Assert.Equal(0, service.MigrateCount);
    }

    [Fact]
    public async Task StartupService_PermanentMisconfiguration_DoesNotRestartLoopTheHost()
    {
        var service = Service(VendorSchemaUpdateMode.Auto, new VendorSchemaStatus(VendorSchemaState.Unavailable, [], 0) { Permanent = true });
        using var hosted = new RecordingStartupService(service);

        await hosted.StartAsync(CancellationToken.None);
        await hosted.ExecuteTask!;

        Assert.Equal(0, hosted.StopCount);
    }

    [Fact]
    public async Task Startup_Auto_UnsafeDatabaseIsNeverRetriedOrMigrated()
    {
        var service = Service(VendorSchemaUpdateMode.Auto, Status(VendorSchemaState.Unsafe, M1, M2));
        var waited = false;

        var result = await VendorSchemaStartup.EnforceAsync(
            service, NullLogger.Instance, CancellationToken.None,
            new VendorSchemaStartupPolicy(6, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60)),
            (_, _) =>
            {
                waited = true;
                return Task.CompletedTask;
            });

        Assert.Equal(VendorSchemaStartupResult.Blocked, result);
        Assert.False(waited);
        Assert.Equal(0, service.MigrateCount);
        Assert.False(service.TargetOpened);
    }

    [Fact]
    public async Task Startup_Auto_RefusalForSafetyReasonsIsNotRetried()
    {
        var service = ServiceWithMigrationConnection(
            VendorSchemaUpdateMode.Auto, Status(VendorSchemaState.UpdateRequired, M2), Status(VendorSchemaState.UpToDate));
        service.TargetIdentity = IdentityB;
        var waited = false;

        var result = await VendorSchemaStartup.EnforceAsync(
            service, NullLogger.Instance, CancellationToken.None,
            new VendorSchemaStartupPolicy(6, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60)),
            (_, _) =>
            {
                waited = true;
                return Task.CompletedTask;
            });

        Assert.Equal(VendorSchemaStartupResult.NotApplied, result);
        Assert.False(waited);
        Assert.Equal(0, service.MigrateCount);
    }

    [Fact]
    public void StartupPolicy_DelayIsExponentialAndCapped()
    {
        var policy = new VendorSchemaStartupPolicy(10, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60));

        Assert.Equal(TimeSpan.FromSeconds(5), policy.DelayBefore(1));
        Assert.Equal(TimeSpan.FromSeconds(20), policy.DelayBefore(3));
        Assert.Equal(TimeSpan.FromSeconds(60), policy.DelayBefore(5));
        Assert.Equal(TimeSpan.FromSeconds(60), policy.DelayBefore(50));
    }

    [Fact]
    public async Task StartupService_AutoDatabaseNeverComesBack_StopsTheHostSoASupervisorRestartsIt()
    {
        var service = Service(VendorSchemaUpdateMode.Auto, Status(VendorSchemaState.Unavailable));
        using var hosted = new RecordingStartupService(service);

        await hosted.StartAsync(CancellationToken.None);
        await hosted.ExecuteTask!;

        Assert.Equal(1, hosted.StopCount);
        Assert.Equal(0, service.MigrateCount);
    }

    [Theory]
    [InlineData(VendorSchemaState.UpToDate)]
    [InlineData(VendorSchemaState.Unsafe)]
    [InlineData(VendorSchemaState.ReviewRequired)]
    public async Task StartupService_OtherOutcomes_DoNotStopTheHost(VendorSchemaState state)
    {
        var service = Service(VendorSchemaUpdateMode.Auto, Status(state, M2));
        using var hosted = new RecordingStartupService(service);

        await hosted.StartAsync(CancellationToken.None);
        await hosted.ExecuteTask!;

        Assert.Equal(0, hosted.StopCount);
    }

    [Fact]
    public async Task StartupService_ConfirmAndOff_NeverStopTheHost()
    {
        var service = Service(VendorSchemaUpdateMode.Confirm, Status(VendorSchemaState.Unavailable));
        using var hosted = new RecordingStartupService(service);

        await hosted.StartAsync(CancellationToken.None);
        await hosted.ExecuteTask!;

        Assert.Equal(0, hosted.StopCount);
        Assert.Equal(0, service.ReadCount);
    }

    // ---- Helpers ------------------------------------------------------------------------------------------

    private static VendorSchemaStatus Status(VendorSchemaState state, params string[] pending) =>
        new(state, pending, 1);

    private static TestSchemaService Service(VendorSchemaUpdateMode mode, params VendorSchemaStatus[] statuses) =>
        Service(mode, new RecordingAuditWriter(), statuses);

    private const string SeparateMigrationConnection = "Server=ddl-host;Database=Elsewhere;User Id=ddl;Password=placeholder";

    /// <summary>A service whose DDL login uses its own connection string (<c>VendorMigrationDb</c>).</summary>
    private static TestSchemaService ServiceWithMigrationConnection(VendorSchemaUpdateMode mode, params VendorSchemaStatus[] statuses)
    {
        var services = new ServiceCollection().AddSingleton<IVendorAuditWriter>(new RecordingAuditWriter()).BuildServiceProvider();
        return new TestSchemaService(
            services.GetRequiredService<IServiceScopeFactory>(),
            new VendorSchemaUpdateOptions(mode),
            statuses,
            SeparateMigrationConnection);
    }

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

    private static readonly VendorDatabaseIdentity IdentityA = new("SQL01", "FaranoVendor", "11111111-1111-1111-1111-111111111111");
    private static readonly VendorDatabaseIdentity IdentityB = new("SQL01", "FaranoCustomer", "22222222-2222-2222-2222-222222222222");

    private sealed class RecordingStartupService(VendorSchemaService service, VendorSchemaStartupPolicy? policy = null)
        : VendorSchemaStartupService(
            service,
            new StubLifetime(),
            NullLogger<VendorSchemaStartupService>.Instance,
            policy ?? new VendorSchemaStartupPolicy(3, TimeSpan.Zero, TimeSpan.Zero),
            static (_, _) => Task.CompletedTask)
    {
        public int StopCount { get; private set; }

        protected override void StopHost() => StopCount++;
    }

    private sealed class TransientTestException : Exception;

    private sealed class StubLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }

    private sealed class FakeTarget(TestSchemaService owner) : IVendorMigrationTarget
    {
        public Task<VendorDatabaseIdentity?> ReadIdentityAsync(CancellationToken cancellationToken) =>
            Task.FromResult(owner.TargetIdentity);

        public Task<VendorSchemaStatus> ReadStatusAsync(CancellationToken cancellationToken)
        {
            owner.TargetReadCount++;
            if (owner.TargetStatusOverride is not null && owner.MigrateCount == 0) return Task.FromResult(owner.TargetStatusOverride);
            return Task.FromResult(owner.CurrentStatus());
        }

        public async Task MigrateAsync()
        {
            if (owner.MigrateDelay > TimeSpan.Zero) await Task.Delay(owner.MigrateDelay);
            if (owner.MigrateException is not null) throw owner.MigrateException;
            Interlocked.Increment(ref owner.MigrateCounter);
        }

        public ValueTask DisposeAsync()
        {
            owner.TargetDisposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TestSchemaService(
        IServiceScopeFactory scopeFactory,
        VendorSchemaUpdateOptions options,
        IReadOnlyList<VendorSchemaStatus> statuses,
        string? migrationConnection = null)
        : VendorSchemaService(
            scopeFactory,
            new ConfigurationBuilder()
                .AddInMemoryCollection(migrationConnection is null
                    ? []
                    : [new KeyValuePair<string, string?>(VendorSchemaUpdateOptions.MigrationConnectionKey, migrationConnection)])
                .Build(),
            options,
            TimeProvider.System,
            NullLogger<VendorSchemaService>.Instance)
    {
        private int _readCount;
        internal int MigrateCounter;

        public int ReadCount => Volatile.Read(ref _readCount);
        public int MigrateCount => Volatile.Read(ref MigrateCounter);
        public int TargetReadCount { get; set; }
        public bool TargetOpened { get; private set; }
        public bool TargetDisposed { get; set; }
        public Exception? MigrateException { get; set; }
        public Exception? OpenTargetException { get; set; }
        public TimeSpan MigrateDelay { get; set; }

        /// <summary>Identity of the database the application reads; <c>null</c> = unreadable.</summary>
        public VendorDatabaseIdentity? RuntimeIdentity { get; set; } = IdentityA;

        /// <summary>Identity of the database the DDL connection reaches; <c>null</c> = unreadable.</summary>
        public VendorDatabaseIdentity? TargetIdentity { get; set; } = IdentityA;

        /// <summary>Status of the database the DDL connection reaches, when it differs from what the application reads.</summary>
        public VendorSchemaStatus? TargetStatusOverride { get; set; }

        /// <summary>What the application's own (runtime) connection reads after a migration ran; default = the last scripted status.</summary>
        public VendorSchemaStatus? RuntimeStatusAfterMigrate { get; set; }

        protected internal override bool IsPermanentFailure(Exception exception) =>
            exception is not TransientTestException && base.IsPermanentFailure(exception);

        /// <summary>When set, the runtime reads consume this script in order (last item repeats) instead of the migrate-based rule.</summary>
        public Queue<VendorSchemaStatus>? ReadScript { get; set; }

        /// <summary>When set, only the first read waits for it (after choosing its answer), simulating a slow query.</summary>
        public Task? FirstReadGate { get; set; }

        internal VendorSchemaStatus CurrentStatus() => statuses[MigrateCount > 0 ? statuses.Count - 1 : 0];

        protected internal override async Task<VendorSchemaStatus> ReadStatusAsync(CancellationToken cancellationToken)
        {
            // After a successful migrate the stub moves to the next scripted status (normally UpToDate).
            // A real database only changes after a migration ran, never merely because it was read again.
            var isFirstRead = Interlocked.Increment(ref _readCount) == 1;
            VendorSchemaStatus answer;
            if (ReadScript is { Count: > 0 })
            {
                answer = ReadScript.Count > 1 ? ReadScript.Dequeue() : ReadScript.Peek();
            }
            else if (RuntimeStatusAfterMigrate is not null && MigrateCount > 0)
            {
                answer = RuntimeStatusAfterMigrate;
            }
            else
            {
                answer = CurrentStatus();
            }

            if (isFirstRead && FirstReadGate is not null) await FirstReadGate;
            return answer;
        }

        protected internal override Task<VendorDatabaseIdentity?> ReadRuntimeIdentityAsync(CancellationToken cancellationToken) =>
            Task.FromResult(RuntimeIdentity);

        protected internal override Task<IVendorMigrationTarget> OpenMigrationTargetAsync(
            string? migrationConnection, CancellationToken cancellationToken)
        {
            if (OpenTargetException is not null) throw OpenTargetException;
            TargetOpened = true;
            return Task.FromResult<IVendorMigrationTarget>(new FakeTarget(this));
        }
    }
}
