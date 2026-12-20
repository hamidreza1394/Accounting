using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Faranou.Vendor.Host.DatabaseRecovery;

/// <summary>
/// Loads the Data Protection-protected saved recovery connection strings at host startup BEFORE
/// <c>AddVendorPersistence</c> (and before the Development "setup-only" fallback check) so that a recovered
/// Runtime connection (and matching migration connection) is used by the whole host after restart.
/// Reuses the exact same Data Protection application name and keys directory configured in <c>Program.cs</c>
/// by building a small temporary, self-contained service provider (disposed immediately afterwards).
/// Never logs exception messages or connection strings; never throws for an unreadable store so startup still
/// reaches the recovery surface.
/// </summary>
public static class DatabaseRecoveryStartupConfiguration
{
    public static async Task ApplyAsync(
        IConfigurationBuilder configurationBuilder,
        IConfiguration currentConfiguration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        ArgumentNullException.ThrowIfNull(currentConfiguration);

        // Explicit operator configuration (environment, User Secrets, JSON) ALWAYS wins:
        // recovery-saved values only fill an empty VendorDb connection string and never override.
        var explicitRuntime = currentConfiguration["ConnectionStrings:VendorDb"];
        if (!string.IsNullOrWhiteSpace(explicitRuntime))
        {
            configurationBuilder.AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["ConnectionStrings:VendorDb"] = explicitRuntime
            });
            return;
        }

        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            var dataProtection = services.AddDataProtection()
                .SetApplicationName("Faranou.Vendor.ControlPlane");

            var keyDirectory = currentConfiguration["DataProtection:KeysDirectory"];
            if (!string.IsNullOrWhiteSpace(keyDirectory) && Path.IsPathFullyQualified(keyDirectory))
            {
                dataProtection.PersistKeysToFileSystem(new DirectoryInfo(Path.GetFullPath(keyDirectory)));
            }

            await using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            var protectorProvider = scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>();
            var store = new DatabaseRecoveryStore(protectorProvider, currentConfiguration);
            var saved = await store.LoadAsync(cancellationToken).ConfigureAwait(false);

            if (saved is null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(saved.RuntimeConnection))
            {
                return;
            }

            configurationBuilder.AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["ConnectionStrings:VendorDb"] = saved.RuntimeConnection
            });

            if (!string.IsNullOrWhiteSpace(saved.MigrationConnection) &&
                string.IsNullOrWhiteSpace(currentConfiguration[Faranou.Vendor.Host.Schema.VendorSchemaUpdateOptions.MigrationConnectionKey]) &&
                DatabaseRecoveryStore.TargetsSameDatabase(saved.RuntimeConnection, saved.MigrationConnection))
            {
                configurationBuilder.AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                {
                    [Faranou.Vendor.Host.Schema.VendorSchemaUpdateOptions.MigrationConnectionKey] = saved.MigrationConnection
                });
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Console.Error.WriteLine(
                $"Vendor database recovery saved connections could not be loaded at startup ({exception.GetType().Name}); startup continues.");
        }
    }
}
