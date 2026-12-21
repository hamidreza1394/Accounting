using System.Text.Json;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Schema;

public enum VendorSchemaState
{
    /// <summary>Every migration in the compiled model is applied.</summary>
    UpToDate,

    /// <summary>The database is a proven Vendor database that is only behind the model.</summary>
    UpdateRequired,

    /// <summary>
    /// Migrations are pending but the database cannot be proven to be a Vendor database that is merely
    /// behind (no Vendor migration history, or it contains migrations this build does not know).
    /// Nothing is ever applied automatically in this state.
    /// </summary>
    Unsafe,

    /// <summary>
    /// A proven Vendor database that is behind the model, but at least one pending migration can delete or rewrite
    /// data (or runs raw SQL). It is never applied by the application, automatically or from the panel; an
    /// operator reviews and applies it manually (<c>dotnet ef migrations script</c> / <c>database update</c>).
    /// </summary>
    ReviewRequired,

    /// <summary>The state could not be read (database unreachable or provider without migrations).</summary>
    Unavailable,
}

public sealed record VendorSchemaStatus(
    VendorSchemaState State,
    IReadOnlyList<string> Pending,
    int AppliedCount)
{
    /// <summary>The subset of <see cref="Pending"/> that needs manual review (see <see cref="VendorSchemaState.ReviewRequired"/>).</summary>
    public IReadOnlyList<string> ReviewRequired { get; init; } = [];

    /// <summary>
    /// Only meaningful for <see cref="VendorSchemaState.Unavailable"/>: the failure will not go away by waiting
    /// (wrong password, missing database or permission, missing configuration). Retrying or restarting the host
    /// cannot fix it, so startup neither retries nor stops the host for it.
    /// </summary>
    public bool Permanent { get; init; }
}

public sealed record VendorSchemaLastApply(DateTimeOffset AtUtc, string Trigger, IReadOnlyList<string> Migrations);

public enum VendorSchemaApplyOutcome
{
    Applied,
    NothingToDo,
    Refused,
    Failed,
}

/// <param name="ErrorCode">Stable, non-sensitive code; never carries exception text or connection data.</param>
public sealed record VendorSchemaApplyResult(
    VendorSchemaApplyOutcome Outcome,
    IReadOnlyList<string> Migrations,
    string? ErrorCode = null,
    bool AuditRecorded = true);

/// <summary>Pure decision rule, unit-tested without a database.</summary>
public static class VendorSchemaEvaluator
{
    public static VendorSchemaStatus Evaluate(
        IReadOnlyCollection<string> knownMigrations,
        IReadOnlyCollection<string> appliedMigrations,
        IReadOnlyCollection<string> pendingMigrations,
        IReadOnlyCollection<string>? reviewRequiredMigrations = null)
    {
        ArgumentNullException.ThrowIfNull(knownMigrations);
        ArgumentNullException.ThrowIfNull(appliedMigrations);
        ArgumentNullException.ThrowIfNull(pendingMigrations);

        var pending = pendingMigrations.ToArray();
        if (pending.Length == 0)
        {
            return new VendorSchemaStatus(VendorSchemaState.UpToDate, [], appliedMigrations.Count);
        }

        var known = new HashSet<string>(knownMigrations, StringComparer.Ordinal);
        var hasHistory = appliedMigrations.Count > 0;
        var hasUnknownApplied = appliedMigrations.Any(id => !known.Contains(id));
        var review = reviewRequiredMigrations?.ToArray() ?? [];
        var state = !hasHistory || hasUnknownApplied
            ? VendorSchemaState.Unsafe
            : review.Length > 0 ? VendorSchemaState.ReviewRequired : VendorSchemaState.UpdateRequired;
        return new VendorSchemaStatus(state, pending, appliedMigrations.Count) { ReviewRequired = review };
    }
}

/// <summary>
/// Reads and applies Vendor EF Core migrations. Reading is side-effect free; applying is serialised in
/// process (across ALL instances including per-request recovery schema services), re-evaluates the state inside the lock,
/// refuses anything that is not a proven Vendor database and records an audit event. EF Core additionally takes its own database migration lock.
/// </summary>
public class VendorSchemaService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    VendorSchemaUpdateOptions options,
    TimeProvider timeProvider,
    ILogger<VendorSchemaService> logger) : IDisposable
{
    private static readonly TimeSpan StatusCacheLifetime = TimeSpan.FromSeconds(15);
    // Process-wide shared lock so pre-login recovery instances and the host singleton never evaluate pending migrations
    // or run DDL concurrently. Never disposed by instances because instances are short-lived while this lock is process-wide.
    private static readonly SemaphoreSlim ProcessApplyLock = new(1, 1);
    private readonly object _cacheLock = new();
    private VendorSchemaStatus? _cachedStatus;
    private DateTimeOffset _cachedAtUtc;
    private VendorSchemaLastApply? _lastApply;
    private string? _lastFailureCode;
    private long _generation;

    public VendorSchemaUpdateOptions Options => options;

    /// <summary>Process-wide gate shared with recovery store commits so wizard saves cannot commit mid-pre-DDL window.</summary>
    internal static SemaphoreSlim SchemaApplyDecisionLock => ProcessApplyLock;

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }

    /// <summary>Stable code of the most recent failed or refused apply; cleared by a successful apply.</summary>
    public string? LastFailureCode => Volatile.Read(ref _lastFailureCode);

    public VendorSchemaLastApply? LastApply => Volatile.Read(ref _lastApply);

    public async Task<VendorSchemaStatus> GetStatusAsync(bool allowCached, CancellationToken cancellationToken)
    {
        if (allowCached)
        {
            lock (_cacheLock)
            {
                if (_cachedStatus is not null && timeProvider.GetUtcNow() - _cachedAtUtc < StatusCacheLifetime)
                {
                    return _cachedStatus;
                }
            }
        }

        // A read that started before an apply finished must not be cached afterwards: it would keep answering
        // "update required" for the cache lifetime although the schema is already current.
        var generation = Interlocked.Read(ref _generation);
        var status = await ReadStatusAsync(cancellationToken);
        lock (_cacheLock)
        {
            if (generation == Interlocked.Read(ref _generation))
            {
                _cachedStatus = status;
                _cachedAtUtc = timeProvider.GetUtcNow();
            }
        }

        return status;
    }

    /// <summary>Seam for tests; production reads the real EF Core migration history.</summary>
    protected internal virtual async Task<VendorSchemaStatus> ReadStatusAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            return await VendorMigrationInspector.ReadStatusAsync(db, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Type only: SQL Server messages can quote object names and must not reach logs or clients.
            logger.LogWarning(
                "وضعیت Migration دیتابیس Vendor خوانده نشد ({ExceptionType}).",
                exception.GetType().Name);
            return new VendorSchemaStatus(VendorSchemaState.Unavailable, [], 0) { Permanent = IsPermanentFailure(exception) };
        }
    }

    public async Task<VendorSchemaApplyResult> ApplyAsync(
        string trigger,
        Guid? actorUserId,
        CancellationToken cancellationToken,
        Func<bool>? canStartMigration = null)
    {
        await ProcessApplyLock.WaitAsync(cancellationToken);
        try
        {
            if (canStartMigration is not null && !canStartMigration())
            {
                return new VendorSchemaApplyResult(VendorSchemaApplyOutcome.Refused, [], AuditCheckpointNotVerifiedCode);
            }

            var status = await GetStatusAsync(allowCached: false, cancellationToken);
            if (status.State == VendorSchemaState.UpToDate)
            {
                Volatile.Write(ref _lastFailureCode, null);
                return new VendorSchemaApplyResult(VendorSchemaApplyOutcome.NothingToDo, []);
            }

            if (status.State != VendorSchemaState.UpdateRequired)
            {
                return Refuse(RefusalCodeFor(status.State), status.State.ToString());
            }

            // The database the application reads is not necessarily the one the DDL login writes to. Everything
            // below happens on the connection that will run the DDL: identity first, then the migration history
            // and risk classification of that very database, then the DDL. Any doubt refuses; nothing is applied.
            var migrationConnection = configuration[VendorSchemaUpdateOptions.MigrationConnectionKey];
            var separateConnection = !string.IsNullOrWhiteSpace(migrationConnection);

            IVendorMigrationTarget target;
            try
            {
                target = await OpenMigrationTargetAsync(migrationConnection, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(
                    "اتصال Migration دیتابیس Vendor باز نشد ({ExceptionType}).",
                    exception.GetType().Name);
                return IsPermanentFailure(exception)
                    ? Refuse(MigrationTargetRejectedCode, "TargetRejected")
                    : Refuse(MigrationTargetUnavailableCode, "TargetUnavailable");
            }

            await using (target)
            {
                if (separateConnection)
                {
                    var runtimeIdentity = await ReadRuntimeIdentityAsync(cancellationToken);
                    var targetIdentity = await target.ReadIdentityAsync(cancellationToken);
                    if (runtimeIdentity is not { IsProven: true } || targetIdentity is not { IsProven: true })
                    {
                        return Refuse(MigrationTargetUnprovenCode, "IdentityUnreadable");
                    }

                    if (runtimeIdentity != targetIdentity)
                    {
                        // Names are deliberately not logged: they are connection details.
                        return Refuse(MigrationTargetMismatchCode, "IdentityMismatch");
                    }
                }

                VendorSchemaStatus targetStatus;
                try
                {
                    targetStatus = await target.ReadStatusAsync(cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogError(
                        "وضعیت Migration روی اتصال مقصد خوانده نشد ({ExceptionType}).",
                        exception.GetType().Name);
                    return Refuse(MigrationTargetUnavailableCode, "TargetStatusUnreadable");
                }

                if (targetStatus.State == VendorSchemaState.UpToDate)
                {
                    Invalidate();
                    Volatile.Write(ref _lastFailureCode, null);
                    return new VendorSchemaApplyResult(VendorSchemaApplyOutcome.NothingToDo, []);
                }

                if (targetStatus.State != VendorSchemaState.UpdateRequired)
                {
                    return Refuse(RefusalCodeFor(targetStatus.State), "Target" + targetStatus.State);
                }

                // Recovery overrides this to re-verify the reviewed store revision/target while still holding the
                // process-wide Apply lock and BEFORE any DDL runs. Default is a no-op for host callers.
                await CheckBeforeMigrationDdlAsync(cancellationToken);

                // Re-check admission right before MigrateAsync while still holding ProcessApplyLock. Once MigrateAsync starts,
                // it is never cancelled and runs to completion (MigrateAsync below takes no token).
                if (canStartMigration is not null && !canStartMigration())
                {
                    return new VendorSchemaApplyResult(VendorSchemaApplyOutcome.Refused, [], AuditCheckpointNotVerifiedCode);
                }

                var applied = targetStatus.Pending.ToArray();
                try
                {
                    await target.MigrateAsync();
                    var after = await target.ReadStatusAsync(CancellationToken.None);
                    if (after.State != VendorSchemaState.UpToDate)
                    {
                        throw new MigrationVerificationException();
                    }

                    // Identity is strong evidence, not a proof (a restored copy keeps its service-broker guid and a
                    // cloned host can keep its server name). The decisive check is the observable effect: the
                    // database the application itself reads must now be current. If it is not, the DDL went
                    // somewhere else and the result must not be reported as applied.
                    if (separateConnection)
                    {
                        Invalidate();
                        var runtimeAfter = await GetStatusAsync(allowCached: false, CancellationToken.None);
                        if (runtimeAfter.State is not (VendorSchemaState.UpToDate or VendorSchemaState.Unavailable))
                        {
                            throw new RuntimeNotUpdatedException();
                        }
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    var code = exception switch
                    {
                        MigrationVerificationException => "migration_verification_failed",
                        RuntimeNotUpdatedException => MigrationRuntimeNotUpdatedCode,
                        _ => IsPermissionDenied(exception) ? DdlPermissionDeniedCode : "migration_failed",
                    };
                    logger.LogError(
                        "اعمال Migration دیتابیس Vendor ناموفق بود ({Code}, {ExceptionType}).",
                        code,
                        exception.GetType().Name);
                    Invalidate();
                    Volatile.Write(ref _lastFailureCode, code);
                    return new VendorSchemaApplyResult(VendorSchemaApplyOutcome.Failed, [], code);
                }

                Invalidate();
                Volatile.Write(ref _lastFailureCode, null);
                Volatile.Write(ref _lastApply, new VendorSchemaLastApply(timeProvider.GetUtcNow(), trigger, applied));
                logger.LogWarning(
                    "دیتابیس Vendor به‌روزرسانی شد ({Trigger}): {Count} Migration اعمال شد.",
                    trigger,
                    applied.Length);

                var auditRecorded = await TryAuditAsync(actorUserId, applied[^1]);
                return new VendorSchemaApplyResult(VendorSchemaApplyOutcome.Applied, applied, null, auditRecorded);
            }
        }
        finally
        {
            ProcessApplyLock.Release();
        }
    }

    /// <summary>The migration ran but the history afterwards still shows pending migrations.</summary>
    private sealed class MigrationVerificationException : Exception;

    /// <summary>The migration target is current but the database the application reads is not.</summary>
    private sealed class RuntimeNotUpdatedException : Exception;

    public const string DdlPermissionDeniedCode = "ddl_permission_denied";
    public const string MigrationRuntimeNotUpdatedCode = "migration_runtime_not_updated";
    public const string MigrationTargetRejectedCode = "migration_target_rejected";

    private const int MigrationCommandTimeoutSeconds = 600;

    public const string MigrationTargetUnavailableCode = "migration_target_unavailable";
    public const string AuditCheckpointNotVerifiedCode = "audit_checkpoint_not_verified";
    public const string MigrationTargetUnprovenCode = "migration_target_unproven";
    public const string MigrationTargetMismatchCode = "migration_target_mismatch";

    private static string RefusalCodeFor(VendorSchemaState state) => state switch
    {
        VendorSchemaState.Unsafe => "database_not_proven_vendor",
        VendorSchemaState.ReviewRequired => "destructive_migration_requires_review",
        _ => "schema_state_unavailable",
    };

    private VendorSchemaApplyResult Refuse(string code, string reason)
    {
        logger.LogError("اعمال Migration رد شد؛ علت {Reason} ({Code}).", reason, code);
        Volatile.Write(ref _lastFailureCode, code);
        return new VendorSchemaApplyResult(VendorSchemaApplyOutcome.Refused, [], code);
    }

    /// <summary>
    /// Opens the database the DDL would run against. With a separate migration connection that is a context built
    /// from it (never the runtime connection); without one the runtime context is both the checked and the changed
    /// database by construction. Seam for tests.
    /// </summary>
    /// <summary>
    /// Hook run inside the process-wide Apply lock, after target status/identity checks and BEFORE any DDL (MigrateAsync).
    /// Default does nothing; pre-login recovery overrides it to refuse when the reviewed store revision/target changed.
    /// </summary>
    protected internal virtual Task CheckBeforeMigrationDdlAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    protected internal virtual async Task<IVendorMigrationTarget> OpenMigrationTargetAsync(
        string? migrationConnection,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(migrationConnection))
        {
            var scope = scopeFactory.CreateAsyncScope();
            try
            {
                var runtimeDb = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                return new ScopedTarget(
                    await EfVendorMigrationTarget.OpenAsync(runtimeDb, ownsContext: false, cancellationToken),
                    scope);
            }
            catch
            {
                await scope.DisposeAsync();
                throw;
            }
        }

        var builder = new DbContextOptionsBuilder<VendorDbContext>()
            .UseSqlServer(
                migrationConnection,
                // The default 30 s would abort an index build on a large table half way (the migration then rolls
                // back cleanly, but the update would never succeed); schema changes get a generous limit.
                sql => sql
                    .MigrationsAssembly(typeof(VendorDbContext).Assembly.FullName)
                    .CommandTimeout(MigrationCommandTimeoutSeconds));
        return await EfVendorMigrationTarget.OpenAsync(
            new VendorDbContext(builder.Options),
            ownsContext: true,
            cancellationToken);
    }

    /// <summary>Identity of the database the application itself (runtime login) is connected to. Seam for tests.</summary>
    protected internal virtual async Task<VendorDatabaseIdentity?> ReadRuntimeIdentityAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            return await EfVendorMigrationTarget.ReadIdentityAsync(db, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Keeps the DI scope that owns the runtime context alive for as long as the target is used.</summary>
    private sealed class ScopedTarget(IVendorMigrationTarget inner, AsyncServiceScope scope) : IVendorMigrationTarget
    {
        public Task<VendorDatabaseIdentity?> ReadIdentityAsync(CancellationToken cancellationToken) =>
            inner.ReadIdentityAsync(cancellationToken);

        public Task<VendorSchemaStatus> ReadStatusAsync(CancellationToken cancellationToken) =>
            inner.ReadStatusAsync(cancellationToken);

        public Task MigrateAsync() => inner.MigrateAsync();

        public async ValueTask DisposeAsync()
        {
            try
            {
                await inner.DisposeAsync();
            }
            finally
            {
                await scope.DisposeAsync();
            }
        }
    }

    private static readonly JsonSerializerOptions AuditJsonOptions = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string AuditJson(object value) => JsonSerializer.Serialize(value, AuditJsonOptions);

    /// <summary>
    /// Allow-listed audit metadata for a schema update. EF Core permits migration ids up to 150 characters while the audit
    /// <c>to</c> value is capped at 64: a longer id keeps its leading part in <c>to</c> and the full id (up to 200) in <c>reason</c>,
    /// so the audit event is never lost to a validation limit.
    /// </summary>
    internal static string BuildAuditMetadata(string lastMigrationId)
    {
        const int toLimit = 64;
        const int reasonLimit = 200;
        var shortId = lastMigrationId.Length <= toLimit ? lastMigrationId : lastMigrationId[..toLimit];
        var candidates = new List<string>();
        if (lastMigrationId.Length > toLimit)
        {
            candidates.Add(AuditJson(new
            {
                field = "schema",
                to = shortId,
                reason = lastMigrationId.Length <= reasonLimit ? lastMigrationId : lastMigrationId[..reasonLimit]
            }));
        }

        candidates.Add(AuditJson(new { field = "schema", to = shortId }));
        // The whole JSON document is capped (escaped non-ASCII characters count six characters each): fall back to
        // shorter shapes instead of losing the audit event to a validation limit.
        foreach (var candidate in candidates)
        {
            if (VendorAuditMetadata.TryNormalize(candidate, out _))
            {
                return candidate;
            }
        }

        return AuditJson(new { field = "schema" });
    }

    private async Task<bool> TryAuditAsync(Guid? actorUserId, string lastMigrationId)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var audit = scope.ServiceProvider.GetRequiredService<IVendorAuditWriter>();
            await audit.AppendAsync(
                // SubjectId must be an opaque GUID (the audit writer rejects anything else), so the last applied
                // migration id travels in the allow-listed metadata context instead.
                new VendorAuditWriteRequest(
                    actorUserId,
                    "vendor.schema.migrated",
                    "VendorSchema",
                    SubjectId: null,
                    MetadataJson: BuildAuditMetadata(lastMigrationId)),
                CancellationToken.None);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The schema change already committed and must not be reported as failed, but a missing audit
            // record is surfaced to the caller and the log instead of being swallowed.
            logger.LogError("ثبت رویداد Audit برای به‌روزرسانی دیتابیس ناموفق بود ({ExceptionType}).", exception.GetType().Name);
            return false;
        }
    }

    private void Invalidate()
    {
        lock (_cacheLock)
        {
            Interlocked.Increment(ref _generation);
            _cachedStatus = null;
        }
    }

    /// <summary>
    /// A failure that waiting cannot fix: login failed / password expired (18456, 18452, 18487, 18488), database
    /// missing or inaccessible (4060, 4064), permission denied (229, 230, 262, 297, 300, 15247), or a non-SQL error
    /// such as missing configuration. Network errors, timeouts and server-busy errors stay retryable.
    /// </summary>
    protected internal virtual bool IsPermanentFailure(Exception exception) => ClassifyPermanentFailure(exception);

    internal static bool ClassifyPermanentFailure(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql)
            {
                return sql.Number is 18456 or 18452 or 18487 or 18488 or 4060 or 4064
                    or 229 or 230 or 262 or 297 or 300 or 15247;
            }
        }

        return true;
    }

    /// <summary>SQL Server permission-denied errors 229, 230, 262, 297, 300 and 15247 indicate a login without DDL rights.</summary>
    internal static bool IsPermissionDenied(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException { Number: 229 or 230 or 262 or 297 or 300 or 15247 })
            {
                return true;
            }
        }

        return false;
    }
}
