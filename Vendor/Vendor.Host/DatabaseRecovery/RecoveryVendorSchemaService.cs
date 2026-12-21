using Faranou.Vendor.Host.Schema;
using Faranou.Vendor.Persistence;
using Microsoft.Extensions.Logging;

namespace Faranou.Vendor.Host.DatabaseRecovery;

/// <summary>
/// Specialized <see cref="VendorSchemaService"/> for the pre-login recovery flow. It reuses the EXACT
/// allow-list, refusal codes (<c>database_not_proven_vendor</c>, <c>destructive_migration_requires_review</c>),
/// target identity checks and audit logic of <see cref="VendorSchemaService.ApplyAsync"/> — never bypasses them —
/// but reads/migrates ONLY through fresh standalone <see cref="VendorDbContext"/> instances built with explicit
/// connection strings (the saved Runtime CS and saved Migration CS) and <see cref="NullLoggerFactory.Instance"/>:
/// <list type="bullet">
/// <item>Never resolves <see cref="VendorDbContext"/> from host DI (which uses UseApplicationServiceProvider and host EF logging).</item>
/// <item>Never touches live global <see cref="ConfigurationManager"/> values during a request; passes an isolated in-memory configuration only for reading <c>VendorMigrationDb</c> inside ApplyAsync.</item>
/// <item>Uses <c>MigrationsAssembly(typeof(VendorDbContext).Assembly.FullName)</c> and <c>CommandTimeout(600)</c> for DDL.</item>
/// <item>Binds the base class's migration audit (<c>TryAuditAsync</c>) to the proven target connection via
/// <see cref="TargetAuditScopeFactory"/> so <c>AuditRecorded=true</c> is only reported when the audit row is
/// written in the very database the recovery/migration target reaches (never in a different host-configured DB).</item>
/// </list>
/// </summary>
public sealed class RecoveryVendorSchemaService : VendorSchemaService
{
    public const int MigrationCommandTimeoutSeconds = 600;

    private readonly string _runtimeConnection;
    private readonly string? _migrationConnection;
    private readonly ILogger<VendorSchemaService> _logger;
    private readonly Func<CancellationToken, Task>? _beforeMigrationDdlAsync;

    public RecoveryVendorSchemaService(
        IServiceScopeFactory scopeFactory,
        string runtimeConnection,
        string? migrationConnection,
        VendorSchemaUpdateOptions options,
        TimeProvider timeProvider,
        ILogger<VendorSchemaService> logger,
        Func<CancellationToken, Task>? beforeMigrationDdlAsync = null)
        : base(
            new TargetAuditScopeFactory(
                scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory)),
                string.IsNullOrWhiteSpace(migrationConnection) ? runtimeConnection : migrationConnection,
                timeProvider ?? throw new ArgumentNullException(nameof(timeProvider))),
            BuildIsolatedConfiguration(runtimeConnection, migrationConnection),
            options,
            timeProvider,
            logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeConnection);
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _runtimeConnection = runtimeConnection;
        _migrationConnection = migrationConnection;
        _logger = logger;
        _beforeMigrationDdlAsync = beforeMigrationDdlAsync;
    }

    protected internal override Task CheckBeforeMigrationDdlAsync(CancellationToken cancellationToken) =>
        _beforeMigrationDdlAsync is null ? Task.CompletedTask : _beforeMigrationDdlAsync(cancellationToken);

    /// <summary>
    /// Read-only schema status on the explicit saved Runtime CS using standalone EF options (never host DI).
    /// </summary>
    protected internal override async Task<VendorSchemaStatus> ReadStatusAsync(CancellationToken cancellationToken)
    {
        try
        {
            var options = RecoveryDbContextOptions.Create(_runtimeConnection, commandTimeoutSeconds: 30);
            await using var db = new VendorDbContext(options);
            return await VendorMigrationInspector.ReadStatusAsync(db, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(
                "وضعیت Migration دیتابیس Vendor از اتصال بازیابی خوانده نشد ({ExceptionType}).",
                exception.GetType().Name);
            return new VendorSchemaStatus(VendorSchemaState.Unavailable, [], 0)
            {
                Permanent = IsPermanentFailure(exception)
            };
        }
    }

    /// <summary>
    /// Opens the migration connection (saved migration identity, never Runtime unless caller explicitly
    /// supplied none) on a fresh standalone context with <c>CommandTimeout(600)</c> and NullLoggerFactory.
    /// </summary>
    protected internal override Task<IVendorMigrationTarget> OpenMigrationTargetAsync(
        string? migrationConnection,
        CancellationToken cancellationToken)
    {
        var effectiveMigration = !string.IsNullOrWhiteSpace(_migrationConnection)
            ? _migrationConnection
            : (!string.IsNullOrWhiteSpace(migrationConnection) ? migrationConnection : null);

        var connectionString = effectiveMigration ?? _runtimeConnection;
        return OpenTargetCoreAsync(connectionString, cancellationToken);
    }

    private static async Task<IVendorMigrationTarget> OpenTargetCoreAsync(
        string connectionString,
        CancellationToken cancellationToken)
    {
        var options = RecoveryDbContextOptions.Create(connectionString, MigrationCommandTimeoutSeconds);
        return await EfVendorMigrationTarget.OpenAsync(
            new VendorDbContext(options), ownsContext: true, cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Identity reported by SQL Server on the explicit saved Runtime CS (compared inside base ApplyAsync with
    /// migration target identity — server name, DB_NAME() and service_broker_guid must all match).
    /// </summary>
    protected internal override async Task<VendorDatabaseIdentity?> ReadRuntimeIdentityAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            var options = RecoveryDbContextOptions.Create(_runtimeConnection, commandTimeoutSeconds: 30);
            await using var db = new VendorDbContext(options);
            return await EfVendorMigrationTarget.ReadIdentityAsync(db, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(
                "هویت اتصال Runtime بازیابی خوانده نشد ({ExceptionType}).",
                exception.GetType().Name);
            return null;
        }
    }

    private static IConfiguration BuildIsolatedConfiguration(string runtimeConnection, string? migrationConnection)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["ConnectionStrings:VendorDb"] = runtimeConnection
        };
        if (!string.IsNullOrWhiteSpace(migrationConnection))
        {
            values[VendorSchemaUpdateOptions.MigrationConnectionKey] = migrationConnection;
        }

        return new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();
    }
}
