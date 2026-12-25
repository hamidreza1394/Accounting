using System.Text.Json;
using Faranou.Licensing.Contracts;
using Infrastructure.Provisioning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing;

/// <summary>
/// When neither configuration nor the binding file names this installation (a lost data directory), takes the ID
/// from the single current installed license, and only if that license still passes signature and installation
/// checks. It grants nothing by itself: the runtime evaluation and the local key proof still apply, so a database
/// copied to another machine stays unusable. CustomerReference and CustomerBoundaryId are not recoverable.
/// </summary>
/// <remarks>
/// The recovery shares the activation gate for its check-and-save and re-checks, under that gate, that there is
/// still neither a configured identity nor a binding: an activation that adopted an identity in the meantime is
/// never overwritten with the poorer recovered binding. While the database is not ready the attempt is repeated
/// with a bounded back-off until the host stops, so a database that comes up late still recovers the identity.
/// </remarks>
public sealed class InstallationIdentityRecoveryService(
    IServiceScopeFactory scopes,
    IOptions<CustomerProvisioningSettings> settings,
    IOptions<WindowsCngCustomerAcknowledgementSigningOptions> signing,
    IOptions<LicenseRuntimeGateOptions> gate,
    InstallationBindingStore binding,
    IActivationKeyProvisioner keys,
    IConfiguration configuration,
    ILogger<InstallationIdentityRecoveryService> logger) : IHostedService
{
    private readonly CancellationTokenSource _stopping = new();
    private Task _retries = Task.CompletedTask;

    /// <summary>
    /// Waits between background attempts while the database is not ready yet; the last delay is repeated until the
    /// host stops (bounded back-off, unbounded attempts).
    /// </summary>
    public IReadOnlyList<TimeSpan> RetryDelays { get; init; } =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];

    /// <summary>The background attempts, completed when there are none (or the host is stopping).</summary>
    public Task Retries => _retries;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Start-up waits for the first attempt only; it never depends on the outcome. The retries run on the
        // thread pool: a loop that never yields (an attempt that fails synchronously, a zero delay) must not keep
        // the host start-up on this call.
        if (!await TryRecoverAsync(cancellationToken))
            _retries = Task.Run(() => RetryAsync(_stopping.Token), CancellationToken.None);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.CancelAsync();
        await _retries.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private async Task RetryAsync(CancellationToken cancellationToken)
    {
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                var delay = RetryDelays.Count == 0
                    ? TimeSpan.FromSeconds(60)
                    : RetryDelays[Math.Min(attempt, RetryDelays.Count - 1)];
                await Task.Delay(delay, cancellationToken);
                if (await TryRecoverAsync(cancellationToken))
                    return;
            }
        }
        catch (OperationCanceledException)
        {
            // The host is stopping.
        }
    }

    /// <returns>False when the attempt failed and may work later; true when there is nothing left to try.</returns>
    private async Task<bool> TryRecoverAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!NeedsRecovery())
                return true;

            await using var scope = scopes.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<Data.DatabaseContext>();
            var current = await database.InstalledLicenses.AsNoTracking()
                .Where(item => item.State == Domain.InstalledLicense.StateCurrent)
                .Take(2)
                .ToListAsync(cancellationToken);
            if (current.Count != 1)
                return true;

            var envelope = JsonSerializer.Deserialize<LicenseEnvelope>(
                current[0].EnvelopeJson, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var installationId = current[0].InstallationId;
            if (envelope is null || !ActivatorUtilities.CreateInstance<LicenseEnvelopeValidator>(scope.ServiceProvider)
                    .Validate(envelope, installationId).Success)
            {
                logger.LogError("The installation identity was not recovered: the installed license does not verify.");
                return true;
            }

            // The same gate (this process) and SQL application lock (every process of this database) an activation
            // holds while it adopts an identity and saves the binding.
            await CustomerActivationService.ProcessGate.WaitAsync(cancellationToken);
            var sqlLockHeld = false;
            var connectionOpened = false;
            try
            {
                if (database.Database.IsSqlServer())
                {
                    await database.Database.OpenConnectionAsync(cancellationToken);
                    connectionOpened = true;
                    sqlLockHeld = await ActivationSqlLock.TryAcquireAsync(database, cancellationToken);
                    if (!sqlLockHeld)
                        return false; // an activation is running; try again later
                }

                binding.Reload();

                // Re-checked under the gate: an identity adopted meanwhile (configuration reload, a first activation
                // that saved a binding, a parallel recovery) is never replaced by the poorer recovered binding.
                if (!NeedsRecovery())
                    return true;

                var acknowledgement = await keys.EnsureAsync(
                    installationId, confirmSoftwareProviderRisk: false, createMissing: false, cancellationToken);
                var recovered = new InstallationBinding(
                    InstallationBinding.CurrentFormatVersion, installationId, string.Empty, Guid.Empty,
                    acknowledgement.AcknowledgementKeyId,
                    acknowledgement.AcknowledgementPublicKey,
                    acknowledgement.AcknowledgementProviderName);
                binding.Save(recovered, saved =>
                {
                    InstallationBindingOptionsSetup.Apply(settings.Value, saved);
                    InstallationBindingOptionsSetup.Apply(signing.Value, saved, configuration);
                });
            }
            finally
            {
                if (sqlLockHeld)
                    await ActivationSqlLock.ReleaseQuietlyAsync(database, logger);
                if (connectionOpened)
                    await database.Database.CloseConnectionAsync();
                CustomerActivationService.ProcessGate.Release();
            }

            logger.LogWarning(
                "The installation identity was recovered from the installed license. Restore the data directory backup " +
                "or set Provisioning:CustomerReference and Provisioning:CustomerBoundaryId before applying new packages.");
            return true;
        }
        catch (InstallationBindingUnavailableException)
        {
            // An existing but unreadable binding is the operator's to restore; it is never overwritten (fail closed).
            logger.LogError(
                "The installation identity was not recovered: installation-binding.json exists but cannot be read. Restore it from the data directory backup.");
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Start-up never depends on this; the installation simply stays without an identity (fail closed).
            logger.LogWarning("The installation identity recovery did not run. ExceptionType={ExceptionType}.",
                exception.GetType().FullName);
            return false;
        }
    }

    /// <summary>
    /// Only an installation with neither a configured identity nor any binding (readable or not: an unreadable file
    /// throws and is left alone) is recovered; Cloud never is.
    /// </summary>
    private bool NeedsRecovery() =>
        gate.Value.NormalisedDeploymentMode != LicenseDeploymentModes.Cloud &&
        string.IsNullOrWhiteSpace(settings.Value.InstallationId) &&
        binding.Current is null;
}
