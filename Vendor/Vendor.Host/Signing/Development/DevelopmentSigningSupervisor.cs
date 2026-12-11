using Faranou.Vendor.Persistence.Auditing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Faranou.Vendor.Host.Signing.Development;

/// <summary>
/// Development-only watchdog. It probes the signing module and, when the token, module or connection broke
/// (token folder moved, library handle stale, host restarted mid-install), re-runs the idempotent bootstrap
/// without a second installer prompt. A rejected PIN is never retried because that could lock the token.
/// </summary>
public sealed class DevelopmentSigningSupervisor(
    DevelopmentSigningBootstrap bootstrap,
    IPkcs11SigningModule module,
    Pkcs11SigningOptions liveOptions,
    DevelopmentSigningStatus status,
    DevelopmentSigningOptions options,
    ISet<string> startupTrustedKeyIds,
    DevelopmentSigningResult? startupResult,
    IServiceScopeFactory? scopeFactory,
    ILogger<DevelopmentSigningSupervisor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Durable audit of what the startup bootstrap created (the database is not available before host start).
        await AuditResultAsync(startupResult, "vendor.signing.development.bootstrap-completed", stoppingToken).ConfigureAwait(false);
        var interval = TimeSpan.FromSeconds(options.RecoveryIntervalSeconds);
        var attempt = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(attempt == 0 ? interval : Backoff(interval, attempt), stoppingToken).ConfigureAwait(false);
                if (await RunOnceAsync(stoppingToken).ConfigureAwait(false))
                {
                    attempt = 0;
                }
                else
                {
                    attempt = Math.Min(attempt + 1, 10);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not AccessViolationException)
            {
                attempt = Math.Min(attempt + 1, 10);
                logger.LogWarning("Development signing supervisor iteration failed. FailureType={FailureType}.", exception.GetType().Name);
            }
        }
    }

    /// <summary>One probe/recovery cycle. Returns true when signing is healthy afterwards.</summary>
    public async Task<bool> RunOnceAsync(CancellationToken cancellationToken)
    {
        var healthy = await module.IsAvailableAsync(cancellationToken).ConfigureAwait(false);
        status.RecordHealth(healthy);
        if (healthy)
        {
            return true;
        }

        if (status.Snapshot().LastErrorCode == "pin_rejected")
        {
            return false;
        }

        status.RecordRecoveryAttempt();
        var result = module is IPkcs11SigningModuleRecovery recovery
            ? await recovery.RunWithExclusiveConnectionAsync(
                async token =>
                {
                    var ensured = await bootstrap.EnsureAsync(allowInstall: false, token).ConfigureAwait(false);
                    if (ensured is { Succeeded: true, Options: not null })
                    {
                        // Applied while the signing module's operation gate is still held (no torn read).
                        Apply(liveOptions, ensured.Options);
                    }

                    return ensured;
                },
                cancellationToken).ConfigureAwait(false)
            : await bootstrap.EnsureAsync(allowInstall: false, cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded || result.Options is null)
        {
            logger.LogWarning(
                "Development signing recovery did not succeed. FailureCode={FailureCode}.",
                result.Failure?.Code ?? "unknown");
            return false;
        }

        if (module is not IPkcs11SigningModuleRecovery)
        {
            Apply(liveOptions, result.Options);
        }

        status.RecordReady(result.PublicKeys, startupTrustedKeyIds);
        await AuditResultAsync(result, "vendor.signing.development.recovered", cancellationToken).ConfigureAwait(false);
        var recovered = await module.IsAvailableAsync(cancellationToken).ConfigureAwait(false);
        status.RecordHealth(recovered);
        logger.LogInformation("Development signing recovery finished. Healthy={Healthy}.", recovered);
        return recovered;
    }

    private async Task AuditResultAsync(DevelopmentSigningResult? result, string actionCode, CancellationToken cancellationToken)
    {
        if (result is not { Succeeded: true } || scopeFactory is null)
        {
            return;
        }

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var writer = scope.ServiceProvider.GetService<IVendorAuditWriter>();
            if (writer is null)
            {
                return;
            }

            await writer.AppendAsync(
                new VendorAuditWriteRequest(null, actionCode, "signing_infrastructure"), cancellationToken).ConfigureAwait(false);
            if (result.TokenCreated)
            {
                await writer.AppendAsync(
                    new VendorAuditWriteRequest(null, "vendor.signing.development.token-created", "signing_token"), cancellationToken)
                    .ConfigureAwait(false);
            }

            foreach (var keyId in result.CreatedKeyIds)
            {
                await writer.AppendAsync(
                    new VendorAuditWriteRequest(null, "vendor.signing.development.key-created", "signing_key", keyId), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException and not AccessViolationException)
        {
            // Audit is best effort in Development; Production signing audit remains mandatory and separate.
            logger.LogWarning("Development signing audit append failed. FailureType={FailureType}.", exception.GetType().Name);
        }
    }

    private static TimeSpan Backoff(TimeSpan interval, int attempt) =>
        TimeSpan.FromSeconds(Math.Min(300, interval.TotalSeconds * Math.Pow(2, attempt)));

    /// <summary>Updates the live options instance in place (the signing module holds a reference to it).</summary>
    public static void Apply(Pkcs11SigningOptions target, Pkcs11SigningOptions source)
    {
        target.ModulePath = source.ModulePath;
        target.TokenLabel = source.TokenLabel;
        target.UserPin = source.UserPin;
        target.AssuranceLevel = source.AssuranceLevel;
        target.LicenseKey = source.LicenseKey;
        target.ProvisioningKey = source.ProvisioningKey;
        target.OfflineRevocationKey = source.OfflineRevocationKey;
    }
}
