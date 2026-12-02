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

    /// <summary>The state could not be read (database unreachable or provider without migrations).</summary>
    Unavailable,
}

public sealed record VendorSchemaStatus(
    VendorSchemaState State,
    IReadOnlyList<string> Pending,
    int AppliedCount);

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
        IReadOnlyCollection<string> pendingMigrations)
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
        var state = hasHistory && !hasUnknownApplied ? VendorSchemaState.UpdateRequired : VendorSchemaState.Unsafe;
        return new VendorSchemaStatus(state, pending, appliedMigrations.Count);
    }
}

/// <summary>
/// Reads and applies Vendor EF Core migrations. Reading is side-effect free; applying is serialised in
/// process, re-evaluates the state inside the lock, refuses anything that is not a proven Vendor database
/// and records an audit event. EF Core additionally takes its own database migration lock.
/// </summary>
public class VendorSchemaService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    VendorSchemaUpdateOptions options,
    TimeProvider timeProvider,
    ILogger<VendorSchemaService> logger) : IDisposable
{
    private static readonly TimeSpan StatusCacheLifetime = TimeSpan.FromSeconds(15);
    private readonly SemaphoreSlim _applyLock = new(1, 1);
    private readonly object _cacheLock = new();
    private VendorSchemaStatus? _cachedStatus;
    private DateTimeOffset _cachedAtUtc;
    private VendorSchemaLastApply? _lastApply;
    private string? _lastFailureCode;
    private long _generation;

    public VendorSchemaUpdateOptions Options => options;

    public void Dispose() => _applyLock.Dispose();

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
            var known = db.Database.GetMigrations().ToArray();
            var applied = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).ToArray();
            var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToArray();
            return VendorSchemaEvaluator.Evaluate(known, applied, pending);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Type only: SQL Server messages can quote object names and must not reach logs or clients.
            logger.LogWarning(
                "وضعیت Migration دیتابیس Vendor خوانده نشد ({ExceptionType}).",
                exception.GetType().Name);
            return new VendorSchemaStatus(VendorSchemaState.Unavailable, [], 0);
        }
    }

    public async Task<VendorSchemaApplyResult> ApplyAsync(
        string trigger,
        Guid? actorUserId,
        CancellationToken cancellationToken)
    {
        await _applyLock.WaitAsync(cancellationToken);
        try
        {
            var status = await GetStatusAsync(allowCached: false, cancellationToken);
            if (status.State == VendorSchemaState.UpToDate)
            {
                return new VendorSchemaApplyResult(VendorSchemaApplyOutcome.NothingToDo, []);
            }

            if (status.State != VendorSchemaState.UpdateRequired)
            {
                var code = status.State == VendorSchemaState.Unsafe ? "database_not_proven_vendor" : "schema_state_unavailable";
                logger.LogError("اعمال Migration رد شد؛ وضعیت دیتابیس {State} است.", status.State);
                Volatile.Write(ref _lastFailureCode, code);
                return new VendorSchemaApplyResult(VendorSchemaApplyOutcome.Refused, [], code);
            }

            try
            {
                await RunMigrationsAsync(configuration[VendorSchemaUpdateOptions.MigrationConnectionKey]);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                var code = IsPermissionDenied(exception) ? "ddl_permission_denied" : "migration_failed";
                logger.LogError(
                    "اعمال Migration دیتابیس Vendor ناموفق بود ({Code}, {ExceptionType}).",
                    code,
                    exception.GetType().Name);
                Invalidate();
                Volatile.Write(ref _lastFailureCode, code);
                return new VendorSchemaApplyResult(VendorSchemaApplyOutcome.Failed, [], code);
            }

            Invalidate();
            var applied = status.Pending.ToArray();
            Volatile.Write(ref _lastFailureCode, null);
            Volatile.Write(ref _lastApply, new VendorSchemaLastApply(timeProvider.GetUtcNow(), trigger, applied));
            logger.LogWarning(
                "دیتابیس Vendor به‌روزرسانی شد ({Trigger}): {Count} Migration اعمال شد.",
                trigger,
                applied.Length);

            var auditRecorded = await TryAuditAsync(actorUserId, applied[^1]);
            return new VendorSchemaApplyResult(VendorSchemaApplyOutcome.Applied, applied, null, auditRecorded);
        }
        finally
        {
            _applyLock.Release();
        }
    }

    /// <summary>
    /// Applies the migrations. Cancellation is deliberately not propagated: a cancelled request must not stop
    /// the pipeline half way and leave a partially applied schema (same rule as the Development setup tool).
    /// </summary>
    protected internal virtual async Task RunMigrationsAsync(string? migrationConnection)
    {
        if (string.IsNullOrWhiteSpace(migrationConnection))
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            await db.Database.MigrateAsync(CancellationToken.None);
            return;
        }

        var builder = new DbContextOptionsBuilder<VendorDbContext>()
            .UseSqlServer(
                migrationConnection,
                sql => sql.MigrationsAssembly(typeof(VendorDbContext).Assembly.FullName));
        await using var migrationDb = new VendorDbContext(builder.Options);
        await migrationDb.Database.MigrateAsync(CancellationToken.None);
    }

    private async Task<bool> TryAuditAsync(Guid? actorUserId, string lastMigrationId)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var audit = scope.ServiceProvider.GetRequiredService<IVendorAuditWriter>();
            await audit.AppendAsync(
                new VendorAuditWriteRequest(actorUserId, "vendor.schema.migrated", "VendorSchema", lastMigrationId),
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
