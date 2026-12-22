using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Schema;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Faranou.Vendor.Host.DatabaseRecovery;

/// <summary>
/// Controls admission of normal Vendor data routes in Production while an independent audit-checkpoint
/// verification is deferred (or while ConnectionStrings:VendorDb is not configured at all).
/// D-129's schema guard (<c>IsGuardedPath</c>) keeps its existing <c>Unavailable</c> pass-through semantics;
/// this separate recovery-admission gate holds normal data routes closed with 503 (<c>no-store</c>,
/// 12-key <c>problem+json</c>) until audit verification succeeds on the Production deferred path.
/// Loopback recovery endpoints (/api/system/database-recovery/**), other /api/system/*, /api/auth/*,
/// /api/bootstrap/*, health endpoints and static/login shell routes stay reachable.
/// </summary>
public sealed class DatabaseRecoveryAuditAdmissionState
{
    private readonly object _sync = new();
    private bool _requiresAuditVerification;
    private bool _integrityFailureSeen;

    public bool RequiresAuditVerification
    {
        get { lock (_sync) return _requiresAuditVerification; }
    }

    public bool HasIntegrityFailure
    {
        get { lock (_sync) return _integrityFailureSeen; }
    }

    public void MarkDeferred()
    {
        lock (_sync)
        {
            _requiresAuditVerification = true;
        }
    }

    public void MarkVerified()
    {
        lock (_sync)
        {
            if (!_integrityFailureSeen)
            {
                _requiresAuditVerification = false;
            }
        }
    }

    public void MarkIntegrityFailure()
    {
        lock (_sync)
        {
            _integrityFailureSeen = true;
            _requiresAuditVerification = true;
        }
    }

    public bool IsNormalTrafficBlocked(string? configuredRuntimeConnection) =>
        string.IsNullOrWhiteSpace(configuredRuntimeConnection) || RequiresAuditVerification;
}

public static class DatabaseRecoveryAuditAdmissionMiddleware
{
    /// <summary>
    /// During Production deferred/latched audit verification ONLY recovery endpoints under
    /// <see cref="DatabaseRecoveryEndpoints.BasePath"/> and non-<c>/api</c> paths (SPA login/recovery shell and
    /// <c>/health/*</c> probes which truthfully report Unhealthy checkpoint state) stay reachable.
    /// ALL other <c>/api/**</c> paths — including <c>/api/auth/*</c>, <c>/api/bootstrap/*</c>, <c>/api/system/schema</c>,
    /// <c>/api/development/*</c> and normal business/admin APIs — are held closed with 503 until checkpoint verification succeeds.
    /// </summary>
    internal static bool IsRecoveryOrShellPath(PathString path) =>
        path.StartsWithSegments(DatabaseRecoveryEndpoints.BasePath, StringComparison.OrdinalIgnoreCase) ||
        !path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase);

    public static IApplicationBuilder UseDatabaseRecoveryAuditAdmission(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var environment = context.RequestServices.GetRequiredService<IHostEnvironment>();
            if (!environment.IsProduction() || IsRecoveryOrShellPath(context.Request.Path))
            {
                await next(context);
                return;
            }

            var configuration = context.RequestServices.GetRequiredService<IConfiguration>();
            var state = context.RequestServices.GetRequiredService<DatabaseRecoveryAuditAdmissionState>();
            if (!state.IsNormalTrafficBlocked(configuration["ConnectionStrings:VendorDb"]))
            {
                await next(context);
                return;
            }

            var message = string.IsNullOrWhiteSpace(configuration["ConnectionStrings:VendorDb"])
                ? "اتصال دیتابیس Runtime در تنظیمات این سرویس پیکربندی یا بارگذاری نشده است؛ تا بازیابی اتصال و راه‌اندازی مجدد سرویس، همهٔ APIهای عادی داده و ورود (به جز مسیرهای بازیابی) در Production مسدود هستند (fail-closed). اپراتور محلی می‌تواند از https://localhost/api/system/database-recovery (ویزارد بازیابی) برای ثبت اتصال استفاده کند و سپس سرویس را راه‌اندازی مجدد کند."
                : "اعتبارسنجی مستقل زنجیرهٔ Audit و Checkpoint پس از اتصال دیتابیس هنوز با موفقیت کامل نشده است؛ تا تأیید موفق Checkpoint مستقل Audit، همهٔ مسیرهای عادی برنامه (داده، ورود /api/auth و اولیه‌سازی /api/bootstrap و سایر APIهای غیربازیابی) در Production با وضعیت fail-closed مسدود می‌مانند. مسیرهای بازیابی زیر /api/system/database-recovery و وضعیت سلامت در دسترس باقی می‌مانند.";
            await DatabaseRecoveryGuard.WriteRefusalAsync(
                context, Faranou.Vendor.Host.Errors.ErrorCatalog.DatabaseUnavailable,
                StatusCodes.Status503ServiceUnavailable, message);
        });
}

/// <summary>
/// Bounded background verifier that runs ONLY while Production audit-checkpoint verification is still deferred
/// (after a startup SQL outage). It runs the real DI <see cref="VendorAuditCheckpointService"/> (same VendorDbContext
/// and IProductionVendorAuditCheckpointStore) and clears <see cref="DatabaseRecoveryAuditAdmissionState"/>
/// only after a successful verified checkpoint. Integrity errors and unexpected non-SQL failures keep normal
/// data traffic blocked (integrity failures are sticky until restart). Sleeping when nothing is deferred means
/// this service adds zero query load in the healthy steady state.
/// </summary>
internal sealed class DatabaseRecoveryAuditCheckpointRetryService : BackgroundService
{
    private readonly IServiceScopeFactory? _scopeFactory;
    private readonly VendorAuditCheckpointHealthState _healthState;
    private readonly TimeProvider _timeProvider;
    private readonly IConfiguration? _configuration;
    private readonly DatabaseRecoveryAuditAdmissionState _admissionState;
    private readonly ILogger<DatabaseRecoveryAuditCheckpointRetryService> _logger;
    private readonly TimeSpan _interval;
    private readonly Func<CancellationToken, Task>? _checkpointOperation;

    public DatabaseRecoveryAuditCheckpointRetryService(
        IServiceScopeFactory scopeFactory,
        VendorAuditCheckpointHealthState healthState,
        TimeProvider timeProvider,
        IConfiguration configuration,
        DatabaseRecoveryAuditAdmissionState admissionState,
        ILogger<DatabaseRecoveryAuditCheckpointRetryService> logger)
        : this(scopeFactory, healthState, timeProvider, configuration, admissionState, logger, TimeSpan.FromSeconds(5), null)
    {
    }

    internal DatabaseRecoveryAuditCheckpointRetryService(
        IServiceScopeFactory? scopeFactory,
        VendorAuditCheckpointHealthState healthState,
        TimeProvider timeProvider,
        IConfiguration? configuration,
        DatabaseRecoveryAuditAdmissionState admissionState,
        ILogger<DatabaseRecoveryAuditCheckpointRetryService> logger,
        TimeSpan interval,
        Func<CancellationToken, Task>? checkpointOperation)
    {
        _scopeFactory = scopeFactory;
        _healthState = healthState;
        _timeProvider = timeProvider;
        _configuration = configuration;
        _admissionState = admissionState;
        _logger = logger;
        _interval = interval > TimeSpan.Zero ? interval : TimeSpan.FromSeconds(5);
        _checkpointOperation = checkpointOperation;
    }

    internal bool ShouldAttemptNow() =>
        !_admissionState.HasIntegrityFailure &&
        _admissionState.RequiresAuditVerification &&
        !string.IsNullOrWhiteSpace(_configuration?["ConnectionStrings:VendorDb"]);

    /// <summary>One non-throwing verification attempt used by ExecuteAsync and unit tests.</summary>
    internal async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        if (_admissionState.HasIntegrityFailure || !_admissionState.RequiresAuditVerification)
        {
            // Once integrity is latched, no further retries can reopen admission (only authorized restart after remediation).
            return;
        }

        if (string.IsNullOrWhiteSpace(_configuration?["ConnectionStrings:VendorDb"]))
        {
            // No Runtime CS configured yet in this process: data routes are already closed by the gate
            // because ConnectionStrings:VendorDb is blank; after recovery save + restart startup re-verifies.
            _healthState.MarkFailure("MissingRuntimeConnection");
            return;
        }

        try
        {
            await VendorAuditCheckpointIntegrityGuard.ExecuteWithSnapshotRecheckAsync(
                ExecuteCheckpointOperationOnceAsync,
                cancellationToken).ConfigureAwait(false);

            _healthState.MarkSuccess(_timeProvider.GetUtcNow());
            _admissionState.MarkVerified();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (VendorAuditChainIntegrityException integrityException)
        {
            _healthState.MarkIntegrityFailure(integrityException.GetType().Name);
            _admissionState.MarkIntegrityFailure();
            _logger.LogCritical(
                "Integrity failure while verifying deferred Production audit chain ({ExceptionType}); normal data admission remains closed.",
                integrityException.GetType().Name);
        }
        catch (Exception exception) when (DatabaseRecoveryAuditCheckpointStartupService.ContainsSqlException(exception))
        {
            _healthState.MarkFailure(exception.GetType().Name);
            _admissionState.MarkDeferred();
            _logger.LogWarning(
                "SQL Server is still unavailable during deferred audit-checkpoint verification ({ExceptionType}); normal data admission stays closed.",
                exception.GetType().Name);
        }
        catch (Exception exception)
        {
            _healthState.MarkFailure(exception.GetType().Name);
            _admissionState.MarkDeferred();
            _logger.LogError(
                "Non-SQL error during deferred audit-checkpoint verification ({ExceptionType}); normal data admission stays closed (fail-closed).",
                exception.GetType().Name);
        }
    }

    private async Task ExecuteCheckpointOperationOnceAsync(CancellationToken cancellationToken)
    {
        if (_checkpointOperation is not null)
        {
            await _checkpointOperation(cancellationToken).ConfigureAwait(false);
            return;
        }

        await using var scope = _scopeFactory!.CreateAsyncScope();
        var checkpointService = scope.ServiceProvider.GetRequiredService<VendorAuditCheckpointService>();
        await checkpointService.CreateCheckpointAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => RunLoopAsync(stoppingToken);

    internal async Task RunLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (ShouldAttemptNow())
            {
                await RunOnceAsync(stoppingToken);
            }

            try
            {
                await Task.Delay(_interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }
}
