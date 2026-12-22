using Faranou.Vendor.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Faranou.Vendor.Host.Schema;

/// <summary>Process exit codes of the Vendor database commands (shared with the customer upgrade command).</summary>
public enum VendorDatabaseCommandOutcome
{
    Succeeded = 0,
    UsageError = 2,
    Failed = 1,
    Refused = 5,
    BackupRequired = 6,
    BackupFailed = 7,
    DatabaseUnavailable = 9,
    UpgradeRequired = 10,
    ReviewRequired = 11,
}

/// <summary>
/// The official operator commands that upgrade a Vendor database before a new version is activated.
/// <c>database-status</c> only reports. <c>upgrade-database</c> applies the migrations through
/// <see cref="VendorSchemaService"/> (same proof, risk and identity rules as D-129), after a backup decision.
/// A first installation needs <c>--initialize-empty</c> and a database without any table.
/// </summary>
public static class VendorDatabaseCommand
{
    public const string StatusCommand = "database-status";
    public const string UpgradeCommand = "upgrade-database";
    private const string BackupConfirmed = "--backup-confirmed";
    private const string BackupToPrefix = "--backup-to=";
    private const string InitializeEmpty = "--initialize-empty";
    private const string ExpectServerPrefix = "--expect-server=";
    private const string ExpectDatabasePrefix = "--expect-database=";
    public const string UseRecoveryTargetFlag = "--use-recovery-target";

    /// <summary>
    /// True only for the read-only <c>database-status</c> handoff command carrying <c>--use-recovery-target</c>,
    /// which asks Program.cs to bind <c>ConnectionStrings:VendorDb</c> to the saved recovery target in the protected store
    /// (instead of a conflicting explicit VendorDb) for that command process only.
    /// </summary>
    public static bool UsesRecoveryStoreTarget(IReadOnlyList<string> args) =>
        args.Count > 0 &&
        string.Equals(args[0], StatusCommand, StringComparison.Ordinal) &&
        args.Contains(UseRecoveryTargetFlag, StringComparer.Ordinal);

    public static bool IsRequested(IReadOnlyList<string> args) =>
        args.Count > 0 && args[0] is StatusCommand or UpgradeCommand;

    private static bool IsAllowedOption(string option, bool isStatusCommand) =>
        option is BackupConfirmed or InitializeEmpty
        || option.StartsWith(BackupToPrefix, StringComparison.Ordinal)
        || option.StartsWith(ExpectServerPrefix, StringComparison.Ordinal)
        || option.StartsWith(ExpectDatabasePrefix, StringComparison.Ordinal)
        || (isStatusCommand && string.Equals(option, UseRecoveryTargetFlag, StringComparison.Ordinal));

    public static async Task<VendorDatabaseCommandOutcome> RunAsync(
        IServiceProvider services,
        IConfiguration configuration,
        IReadOnlyList<string> args,
        TextWriter output,
        CancellationToken cancellationToken = default,
        ILogger? logger = null)
    {
        var options = args.Skip(1).ToArray();
        var backupTo = options.FirstOrDefault(a => a.StartsWith(BackupToPrefix, StringComparison.Ordinal))?[BackupToPrefix.Length..];
        var isStatusCommand = args.Count > 0 && string.Equals(args[0], StatusCommand, StringComparison.Ordinal);
        if (!IsRequested(args) || options.Any(a => !IsAllowedOption(a, isStatusCommand)))
        {
            await output.WriteLineAsync($"Usage: {StatusCommand} [--use-recovery-target] | {UpgradeCommand} [{BackupToPrefix}<path on the SQL Server> | {BackupConfirmed}] [{InitializeEmpty}]");
            VendorInstallerFailure.Report(output, "[upgrade]", Faranou.Vendor.Host.Errors.ErrorCatalog.BadRequest, logger, "usage");
            return VendorDatabaseCommandOutcome.UsageError;
        }

        if (!IsWellFormed(configuration["ConnectionStrings:VendorDb"])
            || (configuration[VendorSchemaUpdateOptions.MigrationConnectionKey] is { Length: > 0 } configured && !IsWellFormed(configured)))
        {
            // The value is never echoed: it can carry a password.
            await output.WriteLineAsync("[upgrade] STOPPED: a database connection string is missing or malformed. Nothing was applied.");
            VendorInstallerFailure.Report(output, "[upgrade]", Faranou.Vendor.Host.Errors.ErrorCatalog.ConfigInvalid, logger, "connection");
            return VendorDatabaseCommandOutcome.DatabaseUnavailable;
        }

        // Only server and database names are printed. An expected target stops an operator account with its own
        // settings from upgrading a different database.
        var runtimeTarget = new SqlConnectionStringBuilder(configuration["ConnectionStrings:VendorDb"]);
        await output.WriteLineAsync($"[schema] target: server={runtimeTarget.DataSource} database={runtimeTarget.InitialCatalog}");
        if (!Matches(options, ExpectServerPrefix, runtimeTarget.DataSource) || !Matches(options, ExpectDatabasePrefix, runtimeTarget.InitialCatalog))
        {
            await output.WriteLineAsync("[upgrade] STOPPED: the configured connection is not the expected server and database. Nothing was applied.");
            VendorInstallerFailure.Report(output, "[upgrade]", Faranou.Vendor.Host.Errors.ErrorCatalog.MigrationTargetMismatch, logger);
            return VendorDatabaseCommandOutcome.Refused;
        }

        var schema = services.GetRequiredService<VendorSchemaService>();
        var migrationConnection = configuration[VendorSchemaUpdateOptions.MigrationConnectionKey];
        var ddlConnection = string.IsNullOrWhiteSpace(migrationConnection)
            ? configuration["ConnectionStrings:VendorDb"]!
            : migrationConnection;

        if (args[0] == UpgradeCommand && await IsEmptyAsync(ddlConnection, cancellationToken))
        {
            return await InitializeAsync(services, configuration, ddlConnection, options.Contains(InitializeEmpty), output, cancellationToken, logger);
        }

        var status = await schema.GetStatusAsync(allowCached: false, cancellationToken);
        // An older package sees nothing pending on a database a newer one upgraded; it must not be activated.
        if (status.State == VendorSchemaState.UpToDate
            && await UnknownAppliedAsync(services, cancellationToken) is { Length: > 0 } unknown)
        {
            await output.WriteLineAsync($"[upgrade] STOPPED: the database holds migrations this package does not know: {string.Join(", ", unknown)}. Install the newer version or restore the matching backup. Nothing was applied.");
            VendorInstallerFailure.Report(output, "[upgrade]", Faranou.Vendor.Host.Errors.ErrorCatalog.SchemaStateUnsafe, logger, "newer");
            return VendorDatabaseCommandOutcome.Refused;
        }

        await output.WriteLineAsync($"[schema] state: {status.State}. Applied: {status.AppliedCount}. Pending: {status.Pending.Count}.");
        if (status.Pending.Count > 0)
        {
            await output.WriteLineAsync($"[schema] pending: {string.Join(", ", status.Pending)}");
        }

        switch (status.State)
        {
            case VendorSchemaState.UpToDate:
                return VendorDatabaseCommandOutcome.Succeeded;
            case VendorSchemaState.Unavailable:
                VendorInstallerFailure.Report(output, "[upgrade]", Faranou.Vendor.Host.Errors.ErrorCatalog.SchemaStateUnavailable, logger, "status");
                return VendorDatabaseCommandOutcome.DatabaseUnavailable;
            case VendorSchemaState.Unsafe:
                await output.WriteLineAsync("[upgrade] STOPPED: this database cannot be proven to be a Vendor database that is only behind. Nothing was applied.");
                VendorInstallerFailure.Report(output, "[upgrade]", Faranou.Vendor.Host.Errors.ErrorCatalog.SchemaStateUnsafe, logger, "status");
                return VendorDatabaseCommandOutcome.Refused;
            case VendorSchemaState.ReviewRequired:
                await output.WriteLineAsync($"[upgrade] STOPPED: these migrations can change or delete data and need a reviewed manual run (docs/database-migrations.md): {string.Join(", ", status.ReviewRequired)}. Nothing was applied.");
                VendorInstallerFailure.Report(output, "[upgrade]", Faranou.Vendor.Host.Errors.ErrorCatalog.SchemaReviewRequired, logger, "status");
                return VendorDatabaseCommandOutcome.ReviewRequired;
        }

        if (args[0] == StatusCommand)
        {
            return VendorDatabaseCommandOutcome.UpgradeRequired;
        }

        if (string.IsNullOrWhiteSpace(backupTo) && !options.Contains(BackupConfirmed))
        {
            await output.WriteLineAsync($"[upgrade] STOPPED: give {BackupToPrefix}<path on the SQL Server> to take a backup now, or {BackupConfirmed} after verifying your own backup. Nothing was applied.");
            VendorInstallerFailure.Report(output, "[upgrade]", Faranou.Vendor.Host.Errors.ErrorCatalog.BackupRequired, logger, "backup");
            return VendorDatabaseCommandOutcome.BackupRequired;
        }

        // The backup must be of the database that will be changed.
        if (!string.IsNullOrWhiteSpace(backupTo) && !await ReachesApplicationDatabaseAsync(services, configuration, ddlConnection, cancellationToken))
        {
            await output.WriteLineAsync("[upgrade] STOPPED: the migration connection could not be proven to reach the application database. Nothing was applied.");
            VendorInstallerFailure.Report(output, "[upgrade]", Faranou.Vendor.Host.Errors.ErrorCatalog.MigrationTargetRejected, logger);
            return VendorDatabaseCommandOutcome.Refused;
        }

        if (!string.IsNullOrWhiteSpace(backupTo) && !await BackupAsync(ddlConnection, backupTo, output, cancellationToken, logger))
        {
            return VendorDatabaseCommandOutcome.BackupFailed;
        }

        var result = await schema.ApplyAsync("operator-command", actorUserId: null, cancellationToken);
        if (result.Outcome is VendorSchemaApplyOutcome.Applied or VendorSchemaApplyOutcome.NothingToDo)
        {
            await output.WriteLineAsync($"[upgrade] applied {result.Migrations.Count} migration(s): {string.Join(", ", result.Migrations)}");
            return VendorDatabaseCommandOutcome.Succeeded;
        }

        // The stable code is the stable code, never free text: the history is authoritative.
        var code = result.ErrorCode ?? Faranou.Vendor.Host.Errors.ErrorCatalog.MigrationFailed;
        VendorInstallerFailure.Report(output, "[upgrade]", code, logger, "apply");
        return result.Outcome == VendorSchemaApplyOutcome.Refused
            ? VendorDatabaseCommandOutcome.Refused
            : VendorDatabaseCommandOutcome.Failed;
    }

    private static async Task<string[]> UnknownAppliedAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
        var known = db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        return (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).Where(id => !known.Contains(id)).ToArray();
    }

    private static bool Matches(IEnumerable<string> options, string prefix, string actual) =>
        options.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.Ordinal)) is not { } expected
        || string.Equals(expected[prefix.Length..], actual, StringComparison.OrdinalIgnoreCase);

    /// <summary>With a separate migration login, both logins must see the same server and database.</summary>
    private static async Task<bool> ReachesApplicationDatabaseAsync(
        IServiceProvider services, IConfiguration configuration, string ddlConnection, CancellationToken cancellationToken)
    {
        if (string.Equals(ddlConnection, configuration["ConnectionStrings:VendorDb"], StringComparison.Ordinal))
        {
            return true;
        }

        await using var migration = new VendorDbContext(new DbContextOptionsBuilder<VendorDbContext>().UseSqlServer(ddlConnection).Options);
        await using var scope = services.CreateAsyncScope();
        var target = await EfVendorMigrationTarget.ReadIdentityAsync(migration, cancellationToken);
        var runtime = await EfVendorMigrationTarget.ReadIdentityAsync(scope.ServiceProvider.GetRequiredService<VendorDbContext>(), cancellationToken);
        return target is not null && target == runtime;
    }

    private static bool IsWellFormed(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return false;
        }

        try
        {
            _ = new SqlConnectionStringBuilder(connectionString);
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or KeyNotFoundException)
        {
            return false;
        }
    }

    /// <summary>A database that does not exist yet, or exists without any table.</summary>
    private static async Task<bool> IsEmptyAsync(string connectionString, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = new SqlConnection(new SqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new SqlCommand("SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped = 0;", connection);
            return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture) == 0;
        }
        catch (SqlException exception)
        {
            return exception.Number == 4060;
        }
    }

    private static async Task<VendorDatabaseCommandOutcome> InitializeAsync(
        IServiceProvider services, IConfiguration configuration, string ddlConnection, bool requested, TextWriter output, CancellationToken cancellationToken, ILogger? logger = null)
    {
        if (!requested)
        {
            await output.WriteLineAsync($"[upgrade] STOPPED: the database is empty or missing. For a first installation add {InitializeEmpty}; otherwise check the configured server and database.");
            VendorInstallerFailure.Report(output, "[upgrade]", Faranou.Vendor.Host.Errors.ErrorCatalog.SchemaNotInitialized, logger);
            return VendorDatabaseCommandOutcome.Refused;
        }

        var db = new VendorDbContext(new DbContextOptionsBuilder<VendorDbContext>()
            .UseSqlServer(ddlConnection, sql => sql.MigrationsAssembly(typeof(VendorDbContext).Assembly.FullName).CommandTimeout(1800))
            .Options);
        await using (db)
        {
            if (!await ReachesApplicationDatabaseAsync(services, configuration, ddlConnection, cancellationToken))
            {
                await output.WriteLineAsync("[upgrade] STOPPED: the migration connection could not be proven to reach the application database. Nothing was applied. With a separate migration login the empty database must already exist (created by the DBA) and both logins must have access to it.");
                VendorInstallerFailure.Report(output, "[upgrade]", Faranou.Vendor.Host.Errors.ErrorCatalog.MigrationTargetRejected, logger);
                return VendorDatabaseCommandOutcome.Refused;
            }

            try
            {
                await db.Database.MigrateAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger?.LogWarning("Vendor database initialization failed. FailureType={FailureType}.", exception.GetType().Name);
                var detail = exception is SqlException sql ? $"SQL error {sql.Number}" : null;
                VendorInstallerFailure.Report(output, "[upgrade]", Faranou.Vendor.Host.Errors.ErrorCatalog.MigrationFailed, logger, detail);
                return VendorDatabaseCommandOutcome.Failed;
            }

            await output.WriteLineAsync($"[upgrade] new database initialised with {db.Database.GetMigrations().Count()} migration(s).");
            return VendorDatabaseCommandOutcome.Succeeded;
        }
    }

    private static async Task<bool> BackupAsync(string connectionString, string path, TextWriter output, CancellationToken cancellationToken, ILogger? logger = null)
    {
        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            // COPY_ONLY keeps the existing backup chain intact; without INIT an existing file is never overwritten.
            await using var command = new SqlCommand(
                "DECLARE @database sysname = DB_NAME(); BACKUP DATABASE @database TO DISK = @path WITH COPY_ONLY, CHECKSUM;", connection)
            { CommandTimeout = 0 };
            command.Parameters.AddWithValue("@path", path);
            await command.ExecuteNonQueryAsync(cancellationToken);
            await output.WriteLineAsync("[upgrade] Backup taken (copy-only, with checksum).");
            return true;
        }
        catch (SqlException exception)
        {
            // The SQL error number is structured data only; no exception text is printed.
            await output.WriteLineAsync("[upgrade] FAILED: the backup could not be taken. Nothing was applied.");
            VendorInstallerFailure.Report(output, "[upgrade]", Faranou.Vendor.Host.Errors.ErrorCatalog.BackupFailed, logger, $"SQL error {exception.Number}");
            return false;
        }
    }
}
