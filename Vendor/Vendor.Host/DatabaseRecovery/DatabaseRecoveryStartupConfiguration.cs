using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Faranou.Vendor.Host.DatabaseRecovery;

/// <summary>
/// Loads the Data Protection-protected saved recovery connection strings at host startup BEFORE
/// <c>AddVendorPersistence</c> (and before the Development "setup-only" fallback check) so that a recovered
/// Runtime connection (and a matching saved migration connection when <c>VendorMigrationDb</c> is blank) is used by the
/// whole host after restart. It also runs in <c>Program.cs</c> for maintenance database commands
/// (<c>database-status</c> / <c>upgrade-database</c>) so an operator whose explicit Runtime key is blank can inspect
/// the exact saved recovery target without placing a connection string on the command line.
/// Explicit configuration ALWAYS wins for <c>ConnectionStrings:VendorDb</c>, and an explicit
/// <c>ConnectionStrings:VendorMigrationDb</c> is never overwritten. A saved Migration connection is only filled when it
/// targets the same server/database as the effective Runtime connection.
/// Data Protection keys resolution mirrors <c>Program.cs</c>: any non-blank <c>DataProtection:KeysDirectory</c>
/// (relative or absolute outside Production) is normalized with <see cref="Path.GetFullPath(string)"/>; Production
/// requires a fully qualified directory.
/// Never logs exception messages or connection strings; never throws for an unreadable store so startup still
/// reaches the recovery surface.
/// </summary>
public static class DatabaseRecoveryStartupConfiguration
{
    /// <summary>
    /// Non-secret marker ("true") written ONLY inside the same in-memory values dictionary that fills
    /// ConnectionStrings:VendorMigrationDb from the protected .dat store (never written for external explicit config,
    /// even if the explicit value text happens to equal the store string).
    /// </summary>
    internal const string StoreLoadedMigrationSourceKey = "DatabaseRecovery:StoreLoadedMigrationSource";

    public static async Task ApplyAsync(
        IConfigurationBuilder configurationBuilder,
        IConfiguration currentConfiguration,
        CancellationToken cancellationToken = default,
        IHostEnvironment? environment = null)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        ArgumentNullException.ThrowIfNull(currentConfiguration);

        var explicitRuntime = currentConfiguration["ConnectionStrings:VendorDb"];
        var hasExplicitRuntime = !string.IsNullOrWhiteSpace(explicitRuntime);
        var explicitMigration = currentConfiguration[Faranou.Vendor.Host.Schema.VendorSchemaUpdateOptions.MigrationConnectionKey];
        var hasExplicitMigration = !string.IsNullOrWhiteSpace(explicitMigration);

        // Explicit operator values ALWAYS win and are re-asserted BEFORE any fallible recovery work (Data Protection
        // setup, store file reads, decryption/Unprotect) onto configurationBuilder as well — so callers passing
        // separate IConfigurationBuilder vs IConfiguration never lose explicit VendorDb / VendorMigrationDb even
        // when loading fails. ReassertExplicit only writes non-blank explicit keys and never blanks stored values.
        ReassertExplicit(configurationBuilder, explicitRuntime, explicitMigration);

        try
        {
            if (hasExplicitRuntime && hasExplicitMigration)
            {
                ReassertExplicit(configurationBuilder, explicitRuntime, explicitMigration);
                return;
            }

            var services = new ServiceCollection();
            services.AddLogging();
            var dataProtection = services.AddDataProtection()
                .SetApplicationName("Faranou.Vendor.ControlPlane");

            var keyDirectory = currentConfiguration["DataProtection:KeysDirectory"];
            // Only THIS loader returns without throwing here; the Production web host and database-status/upgrade-database
            // commands in Program.cs still reject missing or relative DataProtection:KeysDirectory and refuse to start.
            if (environment?.IsProduction() == true &&
                (string.IsNullOrWhiteSpace(keyDirectory) || !Path.IsPathFullyQualified(keyDirectory)))
            {
                Console.Error.WriteLine(
                    "Vendor database recovery saved connections were not loaded: DataProtection:KeysDirectory must be a fully qualified persistent path in Production. Set FARANO_VENDOR_DataProtection__KeysDirectory before restarting Vendor or running database-status.");
                ReassertExplicit(configurationBuilder, explicitRuntime, explicitMigration);
                return;
            }

            if (!string.IsNullOrWhiteSpace(keyDirectory))
            {
                var fullKeyDirectory = Path.GetFullPath(keyDirectory);
                Directory.CreateDirectory(fullKeyDirectory);
                dataProtection.PersistKeysToFileSystem(new DirectoryInfo(fullKeyDirectory));
            }

            await using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            var protectorProvider = scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>();
            var store = new DatabaseRecoveryStore(
                protectorProvider,
                currentConfiguration,
                (environment as IWebHostEnvironment)?.WebRootPath,
                environment?.ContentRootPath);
            var saved = await store.LoadAsync(cancellationToken).ConfigureAwait(false);

            string? effectiveRuntime = hasExplicitRuntime ? explicitRuntime : saved?.RuntimeConnection;
            if (string.IsNullOrWhiteSpace(effectiveRuntime))
            {
                // Nothing to load from recovery; keep whatever explicit value exists.
                ReassertExplicit(configurationBuilder, explicitRuntime, explicitMigration);
                return;
            }

            var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            if (!hasExplicitRuntime && !string.IsNullOrWhiteSpace(saved?.RuntimeConnection))
            {
                values["ConnectionStrings:VendorDb"] = saved.RuntimeConnection;
            }

            if (!hasExplicitMigration &&
                !string.IsNullOrWhiteSpace(saved?.MigrationConnection) &&
                DatabaseRecoveryStore.TargetsSameDatabase(effectiveRuntime, saved.MigrationConnection))
            {
                values[Faranou.Vendor.Host.Schema.VendorSchemaUpdateOptions.MigrationConnectionKey] =
                    saved.MigrationConnection;
                values[StoreLoadedMigrationSourceKey] = "true";
            }

            // Always carry explicit Runtime/Migration keys onto configurationBuilder as well (callers that pass a
            // separate IConfigurationBuilder vs IConfiguration, like Program's ConfigurationManager or tests, must
            // see explicit values preserved and never blanked by this in-memory source).
            ReassertExplicit(configurationBuilder, explicitRuntime, explicitMigration);
            if (values.Count > 0)
            {
                configurationBuilder.AddInMemoryCollection(values);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Defensive guarantee on store corruption, Data Protection failure or file read error.
            ReassertExplicit(configurationBuilder, explicitRuntime, explicitMigration);
            Console.Error.WriteLine(
                $"Vendor database recovery saved connections could not be loaded at startup ({exception.GetType().Name}); startup continues.");
        }
    }

    /// <summary>
    /// Loads the Runtime (and matching saved Migration) from the protected recovery store for the read-only
    /// <c>database-status --use-recovery-target</c> handoff, overriding even a different explicit VendorDb in THIS command
    /// process only (nothing on disk or in OS environment variables is modified). Never falls back silently to another target:
    /// returns <c>false</c> when the store has no saved Runtime or the Production key directory is missing/relative, and lets
    /// <see cref="DatabaseRecoveryStoreException"/> propagate for unreadable/corrupt store so callers stop before opening SQL.
    /// </summary>
    public static async Task<bool> ApplyRecoveryStoreTargetAsync(
        ConfigurationManager configurationManager,
        CancellationToken cancellationToken = default,
        IHostEnvironment? environment = null)
    {
        ArgumentNullException.ThrowIfNull(configurationManager);

        var keyDirectory = configurationManager["DataProtection:KeysDirectory"];
        if (environment?.IsProduction() == true &&
            (string.IsNullOrWhiteSpace(keyDirectory) || !Path.IsPathFullyQualified(keyDirectory)))
        {
            Console.Error.WriteLine(
                "Recovery store target was not loaded: DataProtection:KeysDirectory must be a fully qualified persistent path in Production. Set FARANO_VENDOR_DataProtection__KeysDirectory.");
            return false;
        }

        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            var dataProtection = services.AddDataProtection()
                .SetApplicationName("Faranou.Vendor.ControlPlane");
            if (!string.IsNullOrWhiteSpace(keyDirectory))
            {
                var fullKeyDirectory = Path.GetFullPath(keyDirectory);
                Directory.CreateDirectory(fullKeyDirectory);
                dataProtection.PersistKeysToFileSystem(new DirectoryInfo(fullKeyDirectory));
            }

            await using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            var protectorProvider = scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>();
            var store = new DatabaseRecoveryStore(
                protectorProvider,
                configurationManager,
                (environment as IWebHostEnvironment)?.WebRootPath,
                environment?.ContentRootPath);
            var saved = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(saved?.RuntimeConnection))
            {
                return false;
            }

            var runtimeConnection = saved.RuntimeConnection;
            var migrationConnection = !string.IsNullOrWhiteSpace(saved.MigrationConnection) &&
                                      DatabaseRecoveryStore.TargetsSameDatabase(runtimeConnection, saved.MigrationConnection)
                ? saved.MigrationConnection
                : null;

            configurationManager["ConnectionStrings:VendorDb"] = runtimeConnection;
            configurationManager[Faranou.Vendor.Host.Schema.VendorSchemaUpdateOptions.MigrationConnectionKey] = migrationConnection;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Key directory path names an existing regular file, is not writable, or denied by ACL -> controlled false outcome.
            Console.Error.WriteLine(
                "Recovery store target was not loaded because the Data Protection key directory could not be created or accessed (type " + exception.GetType().Name + ").");
            return false;
        }
    }

    private static void ReassertExplicit(
        IConfigurationBuilder configurationBuilder,
        string? explicitRuntime,
        string? explicitMigration)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(explicitRuntime))
        {
            values["ConnectionStrings:VendorDb"] = explicitRuntime;
        }

        if (!string.IsNullOrWhiteSpace(explicitMigration))
        {
            values[Faranou.Vendor.Host.Schema.VendorSchemaUpdateOptions.MigrationConnectionKey] = explicitMigration;
        }

        configurationBuilder.AddInMemoryCollection(values);
    }
}
