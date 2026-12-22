using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Schema;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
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
/// Any SQL deferral (or blank Runtime CS in Production) also marks <see cref="DatabaseRecoveryAuditAdmissionState"/>
/// deferred so normal data routes stay at 503 until <see cref="DatabaseRecoveryAuditCheckpointRetryService"/> verifies.
/// Runs the host's DI <see cref="VendorAuditCheckpointService"/> (so Production checkpoint store and VendorLoggingPrivacy apply).
/// </summary>
internal sealed class DatabaseRecoveryAuditCheckpointStartupService : IHostedService
{
    internal const string StartupFailureMessage =
        "Vendor Production cannot start because the independent audit checkpoint verification failed with a non-SQL error or integrity violation.";
    internal const string MissingRuntimeHealthFailure = "MissingRuntimeConnection";
    private const string PersistenceMissingMarker = "Vendor persistence is not configured";

    private readonly IHostEnvironment _environment;
    private readonly VendorAuditCheckpointHealthState _healthState;
    private readonly TimeProvider _timeProvider;
    private readonly Func<CancellationToken, Task> _checkpointOperation;
    private readonly ILogger<DatabaseRecoveryAuditCheckpointStartupService> _logger;
    private readonly DatabaseRecoveryAuditAdmissionState? _admissionState;
    private readonly IConfiguration? _configuration;

    public DatabaseRecoveryAuditCheckpointStartupService(
        IServiceScopeFactory scopeFactory,
        IHostEnvironment environment,
        VendorAuditCheckpointHealthState healthState,
        TimeProvider timeProvider,
        ILogger<DatabaseRecoveryAuditCheckpointStartupService> logger,
        DatabaseRecoveryAuditAdmissionState admissionState,
        IConfiguration configuration)
        : this(
            environment,
            healthState,
            timeProvider,
            ct => RunRealCheckpointAsync(scopeFactory, ct),
            logger,
            admissionState,
            configuration)
    {
    }

    internal DatabaseRecoveryAuditCheckpointStartupService(
        IHostEnvironment environment,
        VendorAuditCheckpointHealthState healthState,
        TimeProvider timeProvider,
        Func<CancellationToken, Task> checkpointOperation,
        ILogger<DatabaseRecoveryAuditCheckpointStartupService> logger)
        : this(environment, healthState, timeProvider, checkpointOperation, logger, admissionState: null, configuration: null)
    {
    }

    internal DatabaseRecoveryAuditCheckpointStartupService(
        IHostEnvironment environment,
        VendorAuditCheckpointHealthState healthState,
        TimeProvider timeProvider,
        Func<CancellationToken, Task> checkpointOperation,
        ILogger<DatabaseRecoveryAuditCheckpointStartupService> logger,
        DatabaseRecoveryAuditAdmissionState? admissionState,
        IConfiguration? configuration)
    {
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _healthState = healthState ?? throw new ArgumentNullException(nameof(healthState));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _checkpointOperation = checkpointOperation ?? throw new ArgumentNullException(nameof(checkpointOperation));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _admissionState = admissionState;
        _configuration = configuration;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_environment.IsProduction())
        {
            return;
        }

        if (_configuration is not null && string.IsNullOrWhiteSpace(_configuration["ConnectionStrings:VendorDb"]))
        {
            // Narrow case ONLY: explicit Runtime connection string absent from configuration in this process.
            // Recovery endpoints are still available; checkpoint health is Unhealthy and normal data routes are
            // closed by the Production admission middleware until Runtime CS is configured and verified.
            _healthState.MarkFailure(MissingRuntimeHealthFailure);
            _admissionState?.MarkDeferred();
            _logger.LogWarning(
                "ConnectionStrings:VendorDb is not configured in this process; Production audit checkpoint is marked unhealthy, normal data routes stay closed with 503, and local database recovery stays reachable.");
            return;
        }

        try
        {
            await _checkpointOperation(cancellationToken);
            _healthState.MarkSuccess(_timeProvider.GetUtcNow());
            _admissionState?.MarkVerified();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (VendorAuditChainIntegrityException integrityException)
        {
            // Tampering is NEVER treated as "database unavailable": fail closed.
            _healthState.MarkFailure(integrityException.GetType().Name);
            _admissionState?.MarkIntegrityFailure();
            _logger.LogCritical(
                "اعتبارسنجی زنجیرهٔ Audit یا Checkpoint مستقل هنگام راه‌اندازی با خطای تمامیت مواجه شد ({ExceptionType}); راه‌اندازی متوقف می‌شود.",
                integrityException.GetType().Name);
            throw;
        }
        catch (InvalidOperationException exception) when (IsMissingRuntimePersistenceException(exception))
        {
            // Narrow guard for missing Runtime options callback throwing during scope/DBContext resolution.
            // Never catches VendorAuditChainIntegrityException (checked explicitly) or errors when Runtime CS is set.
            _healthState.MarkFailure(MissingRuntimeHealthFailure);
            _admissionState?.MarkDeferred();
            _logger.LogWarning(
                "Runtime persistence options reported a missing Vendor connection string; checkpoint health stays unhealthy and normal data routes remain closed until recovery.");
        }
        catch (Exception exception) when (ContainsSqlException(exception))
        {
            _healthState.MarkFailure(exception.GetType().Name);
            _admissionState?.MarkDeferred();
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

    private bool IsMissingRuntimePersistenceException(InvalidOperationException exception)
    {
        if (exception is VendorAuditChainIntegrityException ||
            string.IsNullOrWhiteSpace(_configuration?["ConnectionStrings:VendorDb"]) == false ||
            ContainsSqlException(exception))
        {
            return false;
        }

        return exception.Message.Contains(PersistenceMissingMarker, StringComparison.Ordinal);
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
/// Delegates to <see cref="VendorSchemaStartup.EnforceAsync"/> on the <b>same DI singleton</b> <see cref="VendorSchemaService"/>
/// that the schema guard and schema endpoints resolve (so <c>LastFailureCode</c> and the 15s status cache stay consistent):
/// normal <c>Auto</c> migration still runs when the database is reachable, <c>Confirm</c>/<c>Off</c> stay lazy,
/// <c>Unsafe</c>/<c>ReviewRequired</c> stay refused, and instead of <c>StopHost()</c> when <c>Unavailable</c> persists,
/// this service logs Persian guidance and keeps the host running while the schema guard still answers 503 on guarded routes
/// and the recovery API stays reachable. Any saved recovery connections were already loaded into configuration by
/// <see cref="DatabaseRecoveryStartupConfiguration.ApplyAsync"/> before persistence registration, so the DI service uses them.
/// </summary>
internal sealed class DatabaseRecoverySchemaStartupService : BackgroundService
{
    private readonly VendorSchemaService _service;
    private readonly ILogger<DatabaseRecoverySchemaStartupService> _logger;
    private readonly VendorSchemaStartupPolicy? _policy;
    private readonly Func<TimeSpan, CancellationToken, Task>? _delay;
    private readonly DatabaseRecoveryAuditAdmissionState? _admissionState;

    public DatabaseRecoverySchemaStartupService(
        VendorSchemaService service,
        ILogger<DatabaseRecoverySchemaStartupService> logger,
        DatabaseRecoveryAuditAdmissionState? admissionState = null)
        : this(service, logger, policy: null, delay: null, admissionState: admissionState)
    {
    }

    internal DatabaseRecoverySchemaStartupService(
        VendorSchemaService service,
        ILogger<DatabaseRecoverySchemaStartupService> logger,
        VendorSchemaStartupPolicy? policy = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        DatabaseRecoveryAuditAdmissionState? admissionState = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _policy = policy;
        _delay = delay;
        _admissionState = admissionState;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => RunAsync(stoppingToken);

    internal async Task RunAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Background normal work gate (Issue #1026 review): never run normal startup migrations (Auto mode) while
            // independent audit-checkpoint verification is deferred or integrity-latched; recovery endpoints keep running.
            // Loop (#49): when admission becomes deferred during the loop (so EnforceAsync returns DeferredByAdmission),
            // do NOT abandon pending Auto work — wait for admission to clear and call EnforceAsync again. Return without
            // retry ONLY when admission has an integrity failure, there is no admission state, or the host is stopping.
            while (!stoppingToken.IsCancellationRequested)
            {
                if (_admissionState is not null && _admissionState.RequiresAuditVerification)
                {
                    _logger.LogWarning(
                        "اجرای خودکار Schema در راه‌اندازی تا تأیید موفق Checkpoint مستقل Audit به تأخیر می‌افتد؛ تا آن زمان هیچ Migration خودکار عادی در پس‌زمینه اجرا نمی‌شود.");
                    while (_admissionState.RequiresAuditVerification &&
                           !_admissionState.HasIntegrityFailure &&
                           !stoppingToken.IsCancellationRequested)
                    {
                        if (_delay is not null)
                        {
                            await _delay(TimeSpan.FromSeconds(2), stoppingToken).ConfigureAwait(false);
                        }
                        else
                        {
                            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken).ConfigureAwait(false);
                        }
                    }

                    if (_admissionState.HasIntegrityFailure)
                    {
                        _logger.LogError(
                            "اجرای Migration عادی در راه‌اندازی به علت لچ خطای تمامیت Audit متوقف شد؛ تا رفع مشکل توسط DBA و راه‌اندازی مجدد مجاز هیچ DDL عادی اجرا نمی‌شود.");
                        return;
                    }

                    if (stoppingToken.IsCancellationRequested)
                    {
                        return;
                    }
                }

                var result = await VendorSchemaStartup.EnforceAsync(
                    _service,
                    _logger,
                    stoppingToken,
                    _policy,
                    _delay,
                    canStartMigration: () => _admissionState is null ||
                        (!_admissionState.RequiresAuditVerification && !_admissionState.HasIntegrityFailure));
                switch (result)
                {
                    case VendorSchemaStartupResult.Unavailable:
                        _logger.LogWarning(
                            "دیتابیس Vendor پس از تلاش‌های راه‌اندازی همچنان در دسترس نیست؛ سرویس فعال می‌ماند تا مسیرهای بازیابی اتصال دیتابیس (فقط localhost و با کد کنسول) در دسترس بمانند. محافظ Schema برای مسیرهای داده همچنان وضعیت عدم آمادگی را گزارش می‌کند.");
                        return;
                    case VendorSchemaStartupResult.Misconfigured:
                        _logger.LogWarning(
                            "اتصال دیتابیس Vendor به علت خطای احراز هویت یا دسترسی قابل استفاده نیست؛ سرویس فعال می‌ماند تا اپراتور از مسیر بازیابی اتصال دیتابیس (loopback) اتصال صحیح را ذخیره کند.");
                        return;
                    case VendorSchemaStartupResult.Blocked:
                        _logger.LogWarning(
                            "دیتابیس Vendor نیازمند بازبینی دستی یا بررسی اصالت است و هرگز خودکار به‌روزرسانی نمی‌شود؛ سرویس فعال باقی می‌ماند.");
                        return;
                    case VendorSchemaStartupResult.DeferredByAdmission:
                        if (_admissionState is null || _admissionState.HasIntegrityFailure)
                        {
                            _logger.LogError(
                                "اجرای Migration عادی به علت لچ خطای تمامیت Audit پس از تعليق متوقف شد؛ تا رفع مشکل توسط DBA و راه‌اندازی مجدد مجاز هیچ DDL عادی اجرا نمی‌شود.");
                            return;
                        }

                        _logger.LogWarning(
                            "اجرای خودکار Migration در پس‌زمینه به علت تعليق بررسی Checkpoint مستقل پیش از شروع DDL متوقف شد؛ هیچ DDL جدیدی آغاز نشد و درخواست Migration باقی‌مانده تا تأیید موفق Checkpoint حفظ می‌شود تا پس از باز شدن پذیرش دوباره اجرا شود.");
                        continue;
                    default:
                        return;
                }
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
