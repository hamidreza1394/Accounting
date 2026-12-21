using Faranou.Vendor.Host.DatabaseRecovery;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Periodically verifies the full chain and advances the independent checkpoint.
/// Failures are visible through the audit-checkpoint health endpoint and never trigger a local fallback.
/// Every integrity failure (<see cref="VendorAuditChainIntegrityException"/>) from this worker also calls
/// <see cref="DatabaseRecoveryAuditAdmissionState.MarkIntegrityFailure"/> on the shared singleton admission state,
/// so the Production fail-closed latch stays closed until an authorized restart after database remediation and
/// can never be reopened by an overlapping <see cref="DatabaseRecoveryAuditCheckpointRetryService"/> verification.
/// Ordinary SQL availability failures are treated as deferral/retry, never as chain tampering.
/// </summary>
public sealed class VendorAuditCheckpointBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory? _scopeFactory;
    private readonly IOptions<VendorAuditCheckpointOptions>? _options;
    private readonly VendorAuditCheckpointHealthState _healthState;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<VendorAuditCheckpointBackgroundService> _logger;
    private readonly DatabaseRecoveryAuditAdmissionState? _admissionState;
    private readonly Func<CancellationToken, Task>? _checkpointOperation;

    public VendorAuditCheckpointBackgroundService(
        IServiceScopeFactory scopeFactory,
        IOptions<VendorAuditCheckpointOptions> options,
        VendorAuditCheckpointHealthState healthState,
        TimeProvider timeProvider,
        ILogger<VendorAuditCheckpointBackgroundService> logger,
        DatabaseRecoveryAuditAdmissionState admissionState)
        : this(healthState, timeProvider, logger, admissionState, scopeFactory: scopeFactory, options: options, checkpointOperation: null)
    {
    }

    internal VendorAuditCheckpointBackgroundService(
        VendorAuditCheckpointHealthState healthState,
        TimeProvider timeProvider,
        ILogger<VendorAuditCheckpointBackgroundService> logger,
        DatabaseRecoveryAuditAdmissionState? admissionState,
        IServiceScopeFactory? scopeFactory,
        IOptions<VendorAuditCheckpointOptions>? options,
        Func<CancellationToken, Task>? checkpointOperation)
    {
        _healthState = healthState ?? throw new ArgumentNullException(nameof(healthState));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _admissionState = admissionState;
        _scopeFactory = scopeFactory;
        _options = options;
        _checkpointOperation = checkpointOperation;
    }

    internal VendorAuditCheckpointBackgroundService(
        VendorAuditCheckpointHealthState healthState,
        TimeProvider timeProvider,
        ILogger<VendorAuditCheckpointBackgroundService> logger,
        DatabaseRecoveryAuditAdmissionState admissionState,
        Func<CancellationToken, Task> checkpointOperation)
        : this(healthState, timeProvider, logger, admissionState, scopeFactory: null, options: null, checkpointOperation: checkpointOperation)
    {
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = _options?.Value ?? new VendorAuditCheckpointOptions();
        settings.Validate();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(settings.IntervalSeconds));

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal host shutdown.
        }
    }

    /// <summary>Runs one periodic checkpoint tick; internal seam shared by ExecuteAsync and unit tests.</summary>
    internal async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_checkpointOperation is not null)
            {
                await _checkpointOperation(cancellationToken);
            }
            else
            {
                await using var scope = _scopeFactory!.CreateAsyncScope();
                var checkpointService = scope.ServiceProvider.GetRequiredService<VendorAuditCheckpointService>();
                await checkpointService.CreateCheckpointAsync(cancellationToken);
            }

            _healthState.MarkSuccess(_timeProvider.GetUtcNow());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (VendorAuditChainIntegrityException integrityException)
        {
            // Chain tampering from ANY checkpoint worker latches normal-traffic admission closed (sticky until restart).
            _healthState.MarkFailure(integrityException.GetType().Name);
            _admissionState?.MarkIntegrityFailure();
            _logger.LogCritical(
                "Vendor audit checkpoint integrity failure ({ExceptionType}); recovery admission latch closed until authorized restart.",
                integrityException.GetType().Name);
        }
        catch (Exception exception) when (DatabaseRecoveryAuditCheckpointStartupService.ContainsSqlException(exception))
        {
            // Normal SQL Server outage/unavailability -> defer & retry, never latch chain integrity failure.
            _healthState.MarkFailure(exception.GetType().Name);
            _admissionState?.MarkDeferred();
            _logger.LogWarning(
                "Vendor audit checkpoint deferred because SQL Server is unavailable ({ExceptionType}); retrying without integrity latch.",
                exception.GetType().Name);
        }
        catch (Exception exception)
        {
            _healthState.MarkFailure(exception.GetType().Name);
            _logger.LogCritical(
                "Vendor audit checkpoint verification/advance failed. FailureType={FailureType}.",
                exception.GetType().Name);
        }
    }
}
