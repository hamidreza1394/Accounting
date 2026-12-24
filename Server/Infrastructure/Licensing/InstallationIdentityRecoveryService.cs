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

    /// <summary>Waits between background attempts while the database is not ready yet.</summary>
    public IReadOnlyList<TimeSpan> RetryDelays { get; init; } =
        [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];

    /// <summary>The background attempts, completed when there are none.</summary>
    public Task Retries => _retries;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Start-up waits for the first attempt only; it never depends on the outcome.
        if (!await TryRecoverAsync(cancellationToken))
            _retries = RetryAsync(_stopping.Token);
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
            foreach (var delay in RetryDelays)
            {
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
            if (gate.Value.NormalisedDeploymentMode == LicenseDeploymentModes.Cloud ||
                !string.IsNullOrWhiteSpace(settings.Value.InstallationId))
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

            var acknowledgement = keys.Ensure(installationId, confirmSoftwareProviderRisk: false, createMissing: false);
            var recovered = new InstallationBinding(
                InstallationBinding.CurrentFormatVersion, installationId, string.Empty, Guid.Empty,
                acknowledgement.AcknowledgementKeyId,
                acknowledgement.AcknowledgementPublicKey,
                acknowledgement.AcknowledgementProviderName);
            binding.Save(recovered);
            InstallationBindingOptionsSetup.Apply(settings.Value, recovered);
            InstallationBindingOptionsSetup.Apply(signing.Value, recovered, configuration);
            logger.LogWarning(
                "The installation identity was recovered from the installed license. Restore the data directory backup " +
                "or set Provisioning:CustomerReference and Provisioning:CustomerBoundaryId before applying new packages.");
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
}
