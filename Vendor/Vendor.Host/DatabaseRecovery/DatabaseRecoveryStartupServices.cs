using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Schema;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Faranou.Vendor.Host.DatabaseRecovery;

/// <summary>
/// Resilient replacement (registered only in <c>Program.cs</c>; original tested class is untouched) of
/// <see cref="VendorAuditCheckpointStartupService"/>.
/// When SQL Server is unavailable at Production startup, checkpoint verification is deferred
/// (<see cref="VendorAuditCheckpointHealthState.MarkFailure(string)"/> is recorded so health checks honestly
/// report degraded checkpoint state while background verification and monitoring keep running),
/// and the host stays alive to serve the loopback database-recovery API.
/// Audit-chain integrity failures (<see cref="VendorAuditChainIntegrityException"/>) STILL fail closed and stop startup.
/// Runs the host's DI <see cref="VendorAuditCheckpointService"/> (so Production checkpoint store and VendorLoggingPrivacy apply).
/// </summary>
internal sealed class DatabaseRecoveryAuditCheckpointStartupService : IHostedService
{
    internal const string StartupFailureMessage =
        "Vendor Production cannot start because the independent audit checkpoint verification failed with a non-SQL error or integrity violation.";

    private readonly IHostEnvironment _environment;
    private readonly VendorAuditCheckpointHealthState _healthState;
    private readonly TimeProvider _timeProvider;
    private readonly Func<CancellationToken, Task> _checkpointOperation;
    private readonly ILogger<DatabaseRecoveryAuditCheckpointStartupService> _logger;

    public DatabaseRecoveryAuditCheckpointStartupService(
        IServiceScopeFactory scopeFactory,
        IHostEnvironment environment,
        VendorAuditCheckpointHealthState healthState,
        TimeProvider timeProvider,
        ILogger<DatabaseRecoveryAuditCheckpointStartupService> logger)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(healthState);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _environment = environment;
        _healthState = healthState;
        _timeProvider = timeProvider;
        _logger = logger;
        _checkpointOperation = ct => RunRealCheckpointAsync(scopeFactory, ct);
    }

    internal DatabaseRecoveryAuditCheckpointStartupService(
        IHostEnvironment environment,
        VendorAuditCheckpointHealthState healthState,
        TimeProvider timeProvider,
        Func<CancellationToken, Task> checkpointOperation,
        ILogger<DatabaseRecoveryAuditCheckpointStartupService> logger)
    {
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _healthState = healthState ?? throw new ArgumentNullException(nameof(healthState));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _checkpointOperation = checkpointOperation ?? throw new ArgumentNullException(nameof(checkpointOperation));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_environment.IsProduction())
        {
            return;
        }

        try
        {
            await _checkpointOperation(cancellationToken);
            _healthState.MarkSuccess(_timeProvider.GetUtcNow());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (VendorAuditChainIntegrityException integrityException)
        {
            // Tampering is NEVER treated as "database unavailable": fail closed.
            _healthState.MarkFailure(integrityException.GetType().Name);
            _logger.LogCritical(
                "اعتبارسنجی زنجیرهٔ Audit یا Checkpoint مستقل هنگام راه‌اندازی با خطای تمامیت مواجه شد ({ExceptionType}); راه‌اندازی متوقف می‌شود.",
                integrityException.GetType().Name);
            throw;
        }
        catch (Exception exception) when (ContainsSqlException(exception))
        {
            _healthState.MarkFailure(exception.GetType().Name);
            _logger.LogWarning(
                "دیتابیس هنگام راه‌اندازی در دسترس نبود ({ExceptionType}); بررسی Checkpoint Audit به زمانی که دیتابیس در دسترس باشد موکول شد و سرویس برای مسیرهای بازیابی فعال می‌ماند.",
                exception.GetType().Name);
        }
        catch (Exception exception)
        {
            _healthState.MarkFailure(exception.GetType().Name);
            _logger.LogCritical(
                "بررسی Checkpoint Audit هنگام راه‌اندازی با خطای غیرSQL مواجه شد ({ExceptionType}); راه‌اندازی امنیتی fail-closed است.",
                exception.GetType().Name);
            throw new InvalidOperationException(StartupFailureMessage);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    internal static bool ContainsSqlException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var pending = new Stack<Exception>();
        pending.Push(exception);
        var seen = 0;
        while (pending.Count > 0 && seen++ < 256)
        {
            var current = pending.Pop();
            if (current is SqlException)
            {
                return true;
            }

            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    pending.Push(inner);
                }
            }

            if (current.InnerException is { } innerException)
            {
                pending.Push(innerException);
            }
        }

        return false;
    }

    private static async Task RunRealCheckpointAsync(
        IServiceScopeFactory scopeFactory,
        CancellationToken cancellationToken)
    {
        // Same DI resolution as the original VendorAuditCheckpointStartupService (uses the DI VendorDbContext
        // — whose connection already includes recovery-saved VendorDb when configuration was blank — and the
        // Production IVendorAuditCheckpointStore, with VendorLoggingPrivacy filters active).
        await using var scope = scopeFactory.CreateAsyncScope();
        var checkpointService = scope.ServiceProvider.GetRequiredService<VendorAuditCheckpointService>();
        await checkpointService.CreateCheckpointAsync(cancellationToken);
    }
}

/// <summary>
/// Resilient replacement (registered only in <c>Program.cs</c>; <see cref="VendorSchemaStartupService"/> itself is
/// unchanged so its unit tests still cover its tested defaults) of schema startup.
/// Delegates to <see cref="VendorSchemaStartup.EnforceAsync"/>: normal <c>Auto</c> migration still runs when the
/// database is reachable, <c>Confirm</c>/<c>Off</c> stay lazy, <c>Unsafe</c>/<c>ReviewRequired</c> stay refused,
/// and instead of <c>StopHost()</c> when <c>Unavailable</c> persists, this service logs Persian guidance and keeps the
/// host running while the schema guard still answers 503 on guarded routes and the recovery API stays reachable.
/// </summary>
internal sealed class DatabaseRecoverySchemaStartupService : BackgroundService
{
    private readonly VendorSchemaService? _fixedService;
    private readonly Func<CancellationToken, Task<VendorSchemaService?>>? _serviceFactory;
    private readonly ILogger<DatabaseRecoverySchemaStartupService> _logger;
    private readonly VendorSchemaStartupPolicy? _policy;
    private readonly Func<TimeSpan, CancellationToken, Task>? _delay;

    public DatabaseRecoverySchemaStartupService(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        VendorSchemaUpdateOptions options,
        TimeProvider timeProvider,
        IDatabaseRecoveryStore store,
        ILogger<VendorSchemaService> schemaLogger,
        ILogger<DatabaseRecoverySchemaStartupService> logger)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(schemaLogger);

        _logger = logger;
        _serviceFactory = async ct =>
        {
            string? runtimeConnection = configuration["ConnectionStrings:VendorDb"];
            string? migrationConnection = configuration[VendorSchemaUpdateOptions.MigrationConnectionKey];
            // Explicit operator configuration always wins; saved store only fills keys that are still blank.
            if (string.IsNullOrWhiteSpace(runtimeConnection) || string.IsNullOrWhiteSpace(migrationConnection))
            {
                try
                {
                    var saved = await store.LoadAsync(ct);
                    if (string.IsNullOrWhiteSpace(runtimeConnection) && !string.IsNullOrWhiteSpace(saved?.RuntimeConnection))
                    {
                        runtimeConnection = saved.RuntimeConnection;
                    }

                    if (string.IsNullOrWhiteSpace(migrationConnection) && !string.IsNullOrWhiteSpace(saved?.MigrationConnection) &&
                        DatabaseRecoveryStore.TargetsSameDatabase(runtimeConnection ?? saved.RuntimeConnection ?? string.Empty, saved.MigrationConnection))
                    {
                        migrationConnection = saved.MigrationConnection;
                    }
                }
                catch (DatabaseRecoveryStoreException)
                {
                    // Fall back to startup configuration connection strings.
                }
            }

            if (string.IsNullOrWhiteSpace(runtimeConnection))
            {
                return null;
            }

            return new RecoveryVendorSchemaService(
                scopeFactory,
                runtimeConnection,
                migrationConnection,
                options,
                timeProvider,
                schemaLogger);
        };
    }

    internal DatabaseRecoverySchemaStartupService(
        VendorSchemaService service,
        ILogger<DatabaseRecoverySchemaStartupService> logger,
        VendorSchemaStartupPolicy? policy = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _fixedService = service ?? throw new ArgumentNullException(nameof(service));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _policy = policy;
        _delay = delay;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => RunAsync(stoppingToken);

    internal async Task RunAsync(CancellationToken stoppingToken)
    {
        try
        {
            VendorSchemaStartupResult result;
            if (_fixedService is not null)
            {
                result = await VendorSchemaStartup.EnforceAsync(_fixedService, _logger, stoppingToken, _policy, _delay);
            }
            else
            {
                var owned = await _serviceFactory!(stoppingToken);
                if (owned is null)
                {
                    _logger.LogWarning(
                        "هیچ اتصال Runtime دیتابیس Vendor پیکربندی یا ذخیره نشده است؛ سرویس فعال می‌ماند تا اپراتور از پنل بازیابی محلی (loopback) اتصال را ذخیره کند.");
                    return;
                }

                try
                {
                    result = await VendorSchemaStartup.EnforceAsync(owned, _logger, stoppingToken, _policy, _delay);
                }
                finally
                {
                    owned.Dispose();
                }
            }

            switch (result)
            {
                case VendorSchemaStartupResult.Unavailable:
                    _logger.LogWarning(
                        "دیتابیس Vendor پس از تلاش‌های راه‌اندازی همچنان در دسترس نیست؛ سرویس فعال می‌ماند تا مسیرهای بازیابی اتصال دیتابیس (فقط localhost و با کد کنسول) در دسترس بمانند. محافظ Schema برای مسیرهای داده همچنان وضعیت عدم آمادگی را گزارش می‌کند.");
                    break;
                case VendorSchemaStartupResult.Misconfigured:
                    _logger.LogWarning(
                        "اتصال دیتابیس Vendor به علت خطای احراز هویت یا دسترسی قابل استفاده نیست؛ سرویس فعال می‌ماند تا اپراتور از مسیر بازیابی اتصال دیتابیس (loopback) اتصال صحیح را ذخیره کند.");
                    break;
                case VendorSchemaStartupResult.Blocked:
                    _logger.LogWarning(
                        "دیتابیس Vendor نیازمند بازبینی دستی یا بررسی اصالت است و هرگز خودکار به‌روزرسانی نمی‌شود؛ سرویس فعال باقی می‌ماند.");
                    break;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is stopping; migrations themselves never cancel once started (EnforceAsync contract).
        }
        catch (Exception exception)
        {
            // Type only: never log SQL or exception message.
            _logger.LogError(
                "اجرای محافظ Schema بازیابی هنگام راه‌اندازی ناموفق بود ({ExceptionType}).",
                exception.GetType().Name);
        }
    }
}
