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
    IReadOnlyDictionary<string, string> startupTrustedKeys,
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
        // A rejected PIN must never be presented to the token again (repeated wrong PINs lock it): no probe at all
        // until the process is restarted by the operator or the stored credentials change.
        if (status.Snapshot().LastErrorCode == "pin_rejected")
        {
            return false;
        }

        // The bootstrap run below resets the status; remember a startup revocation diagnosis so it can be kept.
        var startupFailure = status.Snapshot() is { LastErrorCode: "trust_key_revoked" } startup
            ? new DevelopmentSigningFailure(startup.LastErrorCode, startup.LastErrorMessageFa ?? string.Empty)
            : null;
        var healthy = await module.IsAvailableAsync(cancellationToken).ConfigureAwait(false);
        status.RecordHealth(healthy);
        if (!healthy && module is IPkcs11SigningModuleRecovery { LoginRejected: true })
        {
            status.RecordFailure(new DevelopmentSigningFailure(
                "pin_rejected",
                "PIN ذخیره‌شده توسط Token پذیرفته نشد؛ برای جلوگیری از قفل‌شدن Token تلاش خودکار متوقف شد."));
            return false;
        }

        if (healthy)
        {
            return true;
        }

        status.RecordRecoveryAttempt();
        var trustMismatch = false;
        var result = module is IPkcs11SigningModuleRecovery recovery
            ? await recovery.RunWithExclusiveConnectionAsync(
                async token =>
                {
                    var ensured = await bootstrap.EnsureAsync(allowInstall: false, token).ConfigureAwait(false);
                    if (ensured is { Succeeded: true, Options: not null })
                    {
                        // Signing is re-enabled only for keys whose public half is already published in the running
                        // host's trust stores (same KeyId AND same fingerprint); otherwise issued licenses would be
                        // rejected later as untrusted.
                        if (TrustMatches(ensured.PublicKeys))
                        {
                            // Applied while the signing module's operation gate is still held (no torn read).
                            Apply(liveOptions, ensured.Options);
                        }
                        else
                        {
                            trustMismatch = true;
                        }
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

        if (trustMismatch || (module is not IPkcs11SigningModuleRecovery && !TrustMatches(result.PublicKeys)))
        {
            // A startup revocation diagnosis stays visible: a restart alone cannot fix a revoked trust record.
            status.RecordFailure(startupFailure ?? new DevelopmentSigningFailure(
                "restart_required_for_trust",
                "Token بازیابی شد اما کلیدهای عمومی آن هنوز در Trust برنامهٔ در حال اجرا منتشر نشده یا اثر انگشتشان متفاوت است؛ امضا تا اجرای مجدد Vendor غیرفعال می‌ماند."));

            status.MarkRestartRequired();
            logger.LogWarning("Development signing recovery withheld: recovered public keys are not in the running trust.");
            return false;
        }

        if (module is not IPkcs11SigningModuleRecovery)
        {
            Apply(liveOptions, result.Options);
        }

        status.RecordReady(result.PublicKeys, null);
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

    private bool TrustMatches(IReadOnlyList<DevelopmentSigningPublicKey> keys) =>
        keys.Where(key => key.Active).All(key =>
            startupTrustedKeys.TryGetValue(key.KeyId, out var fingerprint) &&
            string.Equals(fingerprint, key.Sha256Fingerprint, StringComparison.OrdinalIgnoreCase));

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
