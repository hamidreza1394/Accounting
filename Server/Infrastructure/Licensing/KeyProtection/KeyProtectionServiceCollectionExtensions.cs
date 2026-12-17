using Data;
using Infrastructure.Provisioning;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing.KeyProtection;

/// <summary>
/// DI registration for the automatic local key-protection selection. The runtime gate, the
/// license trust stores and the activation flow are untouched; this only adds the probe, the
/// central selector, the diagnostics reporter and (when enabled) the automatic provider choice.
/// </summary>
public static class KeyProtectionServiceCollectionExtensions
{
    public static IServiceCollection AddKeyProtection(
        this IServiceCollection services,
        Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<KeyProtectionOptions>()
            .Bind(configuration.GetSection(KeyProtectionOptions.SectionName));
        services.AddSingleton<KeyProtectionProviderSelector>();
        services.TryAddSingleton<ITpm2CapabilityProbe>(serviceProvider =>
            OperatingSystem.IsWindows()
                ? new WindowsTpm2CapabilityProbe()
                : NonWindowsTpm2CapabilityProbe.Instance);
        services.TryAddSingleton<IKeyProtectionRuntimeProber>(serviceProvider =>
            OperatingSystem.IsWindows()
                ? new WindowsKeyProtectionRuntimeProber()
                : NonWindowsKeyProtectionRuntimeProber.Instance);
        services.AddHostedService<KeyProtectionDiagnosticsHostedService>();
        return services;
    }
}

/// <summary>
/// Writes the secret-free key-protection status report to the diagnostics log at every service
/// start (selected method, TPM state/version/capabilities, fallback reason, DPAPI/CNG status,
/// service-account access status and the key/license validation result). The report runs in the
/// background so a slow TPM probe can never delay service startup, and it never throws.
/// </summary>
public sealed class KeyProtectionDiagnosticsHostedService(
    IKeyProtectionRuntimeProber prober,
    IOptions<KeyProtectionOptions> keyProtectionOptions,
    IOptions<CustomerProvisioningSettings> provisioningSettings,
    IServiceScopeFactory scopeFactory,
    ILogger<KeyProtectionDiagnosticsHostedService> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Fire-and-forget: diagnostics must never change startup behaviour or timing.
        _ = Task.Run(async () =>
        {
            try
            {
                await WriteReportAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                logger.LogWarning(
                    "Key protection diagnostics could not be completed. ExceptionType={ExceptionType}.",
                    exception.GetType().Name);
            }
        }, cancellationToken);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task WriteReportAsync(CancellationToken cancellationToken)
    {
        var installationId = provisioningSettings.Value.InstallationId;
        if (string.IsNullOrWhiteSpace(installationId))
        {
            logger.LogInformation(
                "Key protection diagnostics: no Provisioning:InstallationId is configured; the key-protection selection runs when an installation identity exists.");
            return;
        }

        var storageDirectory = DpapiProtectedRollbackAnchor.ResolveStorageDirectory(
            keyProtectionOptions.Value.KeyStorageDirectory, null);
        var providers = KeyProtectionProviderCatalog.CreateProviders(prober, installationId, storageDirectory);
        var (tpm, dpapi, cng, serviceAccount) =
            await KeyProtectionProviderCatalog.ProbeAllAsync(providers, cancellationToken);

        var selection = new KeyProtectionProviderSelector().Select(
            tpm, dpapi, cng, serviceAccount,
            keyProtectionOptions.Value.AllowVirtualTpm,
            DateTimeOffset.UtcNow);

        logger.LogInformation(
            "Key protection selection: {Selection}; Tpm={TpmReport}; Dpapi={DpapiReport}; Cng={CngReport}; ServiceAccount={ServiceAccountReport}. No key material or secret is included in this report.",
            selection.ToString(), tpm.ToString(), dpapi.ToString(), cng.ToString(), serviceAccount.ToString());

        // Best-effort key + license validation result (database may not exist on first-run setup).
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var stateService = scope.ServiceProvider.GetService<ILicenseRuntimeStateService>();
            if (stateService is not null)
            {
                var snapshot = await stateService.ResolveAsync(cancellationToken);
                logger.LogInformation(
                    "Licensing runtime state at startup (key-protection diagnostics): {Snapshot}.",
                    snapshot.ToString());
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException and
            not OutOfMemoryException and not StackOverflowException)
        {
            logger.LogInformation(
                "The licensing runtime state could not be resolved for the key-protection report (expected on first-run setup). ExceptionType={ExceptionType}.",
                exception.GetType().Name);
        }
    }
}
