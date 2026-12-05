using Faranou.Vendor.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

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

    public static bool IsRequested(IReadOnlyList<string> args) =>
        args.Count > 0 && args[0] is StatusCommand or UpgradeCommand;

    public static async Task<VendorDatabaseCommandOutcome> RunAsync(
        IServiceProvider services,
        IConfiguration configuration,
        IReadOnlyList<string> args,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        var options = args.Skip(1).ToArray();
        var backupTo = options.FirstOrDefault(a => a.StartsWith(BackupToPrefix, StringComparison.Ordinal))?[BackupToPrefix.Length..];
        if (!IsRequested(args) || options.Any(a => a is not (BackupConfirmed or InitializeEmpty) && !a.StartsWith(BackupToPrefix, StringComparison.Ordinal)))
        {
            await output.WriteLineAsync($"Usage: {StatusCommand} | {UpgradeCommand} [{BackupToPrefix}<path on the SQL Server> | {BackupConfirmed}] [{InitializeEmpty}]");
            return VendorDatabaseCommandOutcome.UsageError;
        }

        if (!IsWellFormed(configuration["ConnectionStrings:VendorDb"])
            || (configuration[VendorSchemaUpdateOptions.MigrationConnectionKey] is { Length: > 0 } configured && !IsWellFormed(configured)))
        {
            // The value is never echoed: it can carry a password.
            await output.WriteLineAsync("[upgrade] STOPPED: a database connection string is missing or malformed. Nothing was applied.");
            return VendorDatabaseCommandOutcome.DatabaseUnavailable;
        }

        var schema = services.GetRequiredService<VendorSchemaService>();
        var migrationConnection = configuration[VendorSchemaUpdateOptions.MigrationConnectionKey];
        var ddlConnection = string.IsNullOrWhiteSpace(migrationConnection)
            ? configuration["ConnectionStrings:VendorDb"]!
            : migrationConnection;

        if (args[0] == UpgradeCommand && await IsEmptyAsync(ddlConnection, cancellationToken))
        {
            return await InitializeAsync(services, configuration, ddlConnection, options.Contains(InitializeEmpty), output, cancellationToken);
        }

        var status = await schema.GetStatusAsync(allowCached: false, cancellationToken);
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
                return VendorDatabaseCommandOutcome.DatabaseUnavailable;
            case VendorSchemaState.Unsafe:
                await output.WriteLineAsync("[upgrade] STOPPED: this database cannot be proven to be a Vendor database that is only behind. Nothing was applied.");
                return VendorDatabaseCommandOutcome.Refused;
            case VendorSchemaState.ReviewRequired:
                await output.WriteLineAsync($"[upgrade] STOPPED: these migrations can change or delete data and need a reviewed manual run (docs/database-migrations.md): {string.Join(", ", status.ReviewRequired)}. Nothing was applied.");
                return VendorDatabaseCommandOutcome.ReviewRequired;
        }

        if (args[0] == StatusCommand)
        {
            return VendorDatabaseCommandOutcome.UpgradeRequired;
        }

        if (string.IsNullOrWhiteSpace(backupTo) && !options.Contains(BackupConfirmed))
        {
            await output.WriteLineAsync($"[upgrade] STOPPED: give {BackupToPrefix}<path on the SQL Server> to take a backup now, or {BackupConfirmed} after verifying your own backup. Nothing was applied.");
            return VendorDatabaseCommandOutcome.BackupRequired;
        }

        if (!string.IsNullOrWhiteSpace(backupTo) && !await BackupAsync(ddlConnection, backupTo, output, cancellationToken))
        {
            return VendorDatabaseCommandOutcome.BackupFailed;
        }

        var result = await schema.ApplyAsync("operator-command", actorUserId: null, cancellationToken);
        if (result.Outcome is VendorSchemaApplyOutcome.Applied or VendorSchemaApplyOutcome.NothingToDo)
        {
            await output.WriteLineAsync($"[upgrade] applied {result.Migrations.Count} migration(s): {string.Join(", ", result.Migrations)}");
            return VendorDatabaseCommandOutcome.Succeeded;
        }

        await output.WriteLineAsync($"[upgrade] FAILED ({result.ErrorCode}). The history shows what was applied; see the log.");
        return result.Outcome == VendorSchemaApplyOutcome.Refused
            ? VendorDatabaseCommandOutcome.Refused
            : VendorDatabaseCommandOutcome.Failed;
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
        IServiceProvider services, IConfiguration configuration, string ddlConnection, bool requested, TextWriter output, CancellationToken cancellationToken)
    {
        if (!requested)
        {
            await output.WriteLineAsync($"[upgrade] STOPPED: the database is empty or missing. For a first installation add {InitializeEmpty}; otherwise check the configured server and database.");
            return VendorDatabaseCommandOutcome.Refused;
        }

        var db = new VendorDbContext(new DbContextOptionsBuilder<VendorDbContext>()
            .UseSqlServer(ddlConnection, sql => sql.MigrationsAssembly(typeof(VendorDbContext).Assembly.FullName).CommandTimeout(1800))
            .Options);
        await using (db)
        {
            // With a separate migration login the empty database must be the one the application will read.
            if (!string.Equals(ddlConnection, configuration["ConnectionStrings:VendorDb"], StringComparison.Ordinal))
            {
                await using var scope = services.CreateAsyncScope();
                var target = await EfVendorMigrationTarget.ReadIdentityAsync(db, cancellationToken);
                var runtime = await EfVendorMigrationTarget.ReadIdentityAsync(scope.ServiceProvider.GetRequiredService<VendorDbContext>(), cancellationToken);
                if (target is null || target != runtime)
                {
                    await output.WriteLineAsync("[upgrade] STOPPED: the migration connection could not be proven to reach the application database. Nothing was applied.");
                    return VendorDatabaseCommandOutcome.Refused;
                }
            }

            try
            {
                await db.Database.MigrateAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await output.WriteLineAsync($"[upgrade] FAILED ({exception.GetType().Name}{(exception is SqlException sql ? $", SQL error {sql.Number}" : string.Empty)}).");
                return VendorDatabaseCommandOutcome.Failed;
            }

            await output.WriteLineAsync($"[upgrade] new database initialised with {db.Database.GetMigrations().Count()} migration(s).");
            return VendorDatabaseCommandOutcome.Succeeded;
        }
    }

    private static async Task<bool> BackupAsync(string connectionString, string path, TextWriter output, CancellationToken cancellationToken)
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
            await output.WriteLineAsync($"[upgrade] FAILED: the backup could not be taken (SQL error {exception.Number}). Nothing was applied.");
            return false;
        }
    }
}
