using Faranou.Modules.Trade.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Hosting;

/// <summary>
/// The operator commands of the published server:
/// <list type="bullet">
/// <item><c>--upgrade [--backup-to=&lt;path on the SQL Server&gt; | --backup-confirmed] [--include-trade]</c>: the
/// official upgrade run before a new version is activated. An activated Trade module is upgraded with the Core.</item>
/// <item><c>--migrate [--include-trade]</c>: applies migrations only (unchanged contract).</item>
/// <item><c>--schema-status</c>: reports, changes nothing.</item>
/// </list>
/// <c>--expect-server=</c> and <c>--expect-database=</c> refuse a connection that names another target, so an
/// operator account with its own settings cannot upgrade a different database.
/// DDL runs on <c>ConnectionStrings:MigrationConnectionString</c> when configured (it must reach the same
/// database as the application), otherwise on the application connection. The exit code is the outcome.
/// </summary>
public static class CustomerDatabaseCommand
{
	public const string MigrationConnectionName = "MigrationConnectionString";
	public const string UpgradeArgument = "--upgrade";
	private const string MigrateArgument = "--migrate";
	private const string StatusArgument = "--schema-status";
	private const string IncludeTradeArgument = "--include-trade";
	private const string BackupConfirmedArgument = "--backup-confirmed";
	private const string BackupToPrefix = "--backup-to=";
	private const string ExpectServerPrefix = "--expect-server=";
	private const string ExpectDatabasePrefix = "--expect-database=";
	private static readonly TimeSpan SchemaCommandTimeout = TimeSpan.FromMinutes(30);

	public static bool IsCommand(string[] args) =>
		Has(args, UpgradeArgument) || Has(args, MigrateArgument) || Has(args, StatusArgument);

	public static async Task<DatabaseMigrationOutcome> RunAsync(
		string[] args, string runtimeConnection, string? migrationConnection, TextWriter output, CancellationToken cancellationToken = default,
		ILogger? logger = null)
	{
		if (!IsExpectedTarget(args, runtimeConnection, output, logger))
		{
			return DatabaseMigrationOutcome.DatabaseRefused;
		}

		if (Has(args, StatusArgument))
		{
			return await ReportStatusAsync(runtimeConnection, output, cancellationToken);
		}

		var ddlConnection = runtimeConnection;
		if (!string.IsNullOrWhiteSpace(migrationConnection))
		{
			var runtime = await ReadIdentityAsync(runtimeConnection, cancellationToken);
			var migration = await ReadIdentityAsync(migrationConnection, cancellationToken);
			if (runtime is null || runtime != migration)
			{
				output.WriteLine("[migrate] STOPPED: the migration connection could not be proven to reach the application database. Nothing was applied.");
				InstallerFailure.Report(output, "[migrate]", Infrastructure.Errors.ErrorCatalog.MigrationTargetRejected, logger);
				return DatabaseMigrationOutcome.MigrationTargetRejected;
			}

			ddlConnection = migrationConnection;
		}

		await using var core = CreateCore(ddlConnection);
		await using var trade = CreateTrade(ddlConnection);
		var report = await CustomerSchemaInspector.InspectAsync(core, trade, cancellationToken);
		switch (report.State)
		{
			case CustomerSchemaState.Unavailable or CustomerSchemaState.Unverified:
				output.WriteLine("[migrate] FAILED: the database state cannot be read. Nothing was applied.");
				InstallerFailure.Report(output, "[migrate]", Infrastructure.Errors.ErrorCatalog.DatabaseUnavailable, logger);
				return DatabaseMigrationOutcome.DatabaseUnavailable;
			case CustomerSchemaState.Foreign or CustomerSchemaState.NewerThanApplication:
				output.WriteLine($"[migrate] STOPPED: {Explain(report.State)} Nothing was applied.");
				InstallerFailure.Report(output, "[migrate]", Infrastructure.Errors.ErrorCatalog.SchemaStateUnsafe, logger);
				return DatabaseMigrationOutcome.DatabaseRefused;
		}

		var upgrade = Has(args, UpgradeArgument);
		var includeTrade = Has(args, IncludeTradeArgument) || (upgrade && report.TradeActivated);
		Func<CancellationToken, Task<DatabaseMigrationOutcome?>>? beforeApply = null;
		if (upgrade)
		{
			var changes = report.State != CustomerSchemaState.Compatible
				|| (includeTrade && (!report.TradeActivated || report.TradePending.Count > 0));
			if (!changes)
			{
				output.WriteLine("[migrate] The database already matches this version; nothing was applied.");
				// Success is only what the application login itself can read.
				return await ReportStatusAsync(runtimeConnection, output, cancellationToken);
			}

			// Decided under the migration lock: another run can fill an empty database before this one gets it.
			beforeApply = token => RequireBackupAsync(args, ddlConnection, output, token, logger);
		}

		core.Database.SetCommandTimeout(SchemaCommandTimeout);
		trade.Database.SetCommandTimeout(SchemaCommandTimeout);
		var host = new DatabaseMigrationHost(
			ddlConnection, new EfContextMigrationRunner("Core", core), new TradeMigrationRunner(trade), output, logger)
		{
			BeforeApply = beforeApply,
		};
		var outcome = await host.RunAsync(includeTrade, cancellationToken);
		if (outcome != DatabaseMigrationOutcome.Succeeded || !upgrade)
		{
			return outcome;
		}

		// The proof is what the application itself reads, not what the migration connection reports.
		var after = await ReportStatusAsync(runtimeConnection, output, cancellationToken);
		if (after == DatabaseMigrationOutcome.Succeeded)
		{
			return after;
		}

		InstallerFailure.Report(output, "[migrate]", Infrastructure.Errors.ErrorCatalog.SchemaMigrationFailed, logger, "Core");
		return DatabaseMigrationOutcome.CoreFailed;
	}

	private static async Task<DatabaseMigrationOutcome> ReportStatusAsync(string connection, TextWriter output, CancellationToken cancellationToken)
	{
		await using var core = CreateCore(connection);
		await using var trade = CreateTrade(connection);
		var report = await CustomerSchemaInspector.InspectAsync(core, trade, cancellationToken);
		output.WriteLine($"[schema] state: {report.State}. Required Core version: {core.Database.GetMigrations().Last()}.");
		if (report.CorePending.Count > 0)
		{
			output.WriteLine($"[schema] Core pending ({report.CorePending.Count}): {string.Join(", ", report.CorePending)}");
		}

		output.WriteLine(report.TradeInconsistent ? "[schema] Trade: tables without history (see docs/DATABASE.md)."
			: !report.TradeActivated ? "[schema] Trade: not activated."
			: report.TradePending.Count == 0 ? "[schema] Trade: up to date."
			: $"[schema] Trade pending ({report.TradePending.Count}): {string.Join(", ", report.TradePending)}");

		return report.State switch
		{
			CustomerSchemaState.Compatible => DatabaseMigrationOutcome.Succeeded,
			CustomerSchemaState.Unavailable or CustomerSchemaState.Unverified => DatabaseMigrationOutcome.DatabaseUnavailable,
			CustomerSchemaState.Foreign or CustomerSchemaState.NewerThanApplication => DatabaseMigrationOutcome.DatabaseRefused,
			_ => DatabaseMigrationOutcome.UpgradeRequired,
		};
	}

	// Only server and database names are printed; they are not secrets, the rest of the string can be.
	private static bool IsExpectedTarget(string[] args, string runtimeConnection, TextWriter output, ILogger? logger)
	{
		string server, database;
		try
		{
			var target = new SqlConnectionStringBuilder(runtimeConnection);
			(server, database) = (target.DataSource, target.InitialCatalog);
		}
		catch (Exception exception) when (exception is ArgumentException or FormatException or KeyNotFoundException)
		{
			// The state reading reports it as unavailable; an expected target cannot be proven.
			return !args.Any(a => a.StartsWith("--expect-", StringComparison.OrdinalIgnoreCase));
		}

		output.WriteLine($"[schema] target: server={server} database={database}");
		if (Matches(args, ExpectServerPrefix, server) && Matches(args, ExpectDatabasePrefix, database))
		{
			return true;
		}

		output.WriteLine("[migrate] STOPPED: the configured connection is not the expected server and database. Nothing was applied.");
		InstallerFailure.Report(output, "[migrate]", Infrastructure.Errors.ErrorCatalog.MigrationTargetMismatch, logger);
		return false;
	}

	private static bool Matches(string[] args, string prefix, string actual) =>
		args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) is not { } expected
		|| string.Equals(expected[prefix.Length..], actual, StringComparison.OrdinalIgnoreCase);

	private static string Explain(CustomerSchemaState state) => state == CustomerSchemaState.NewerThanApplication
		? "the database was upgraded by a newer version of Farano. Install that version or restore the matching backup."
		: "this is not a Farano database (tables without a Farano migration history). Check the configured server and database.";

	private static async Task<DatabaseMigrationOutcome?> RequireBackupAsync(
		string[] args, string ddlConnection, TextWriter output, CancellationToken cancellationToken, ILogger? logger = null)
	{
		await using var core = CreateCore(ddlConnection);
		await using var trade = CreateTrade(ddlConnection);
		var report = await CustomerSchemaInspector.InspectAsync(core, trade, cancellationToken);
		switch (report.State)
		{
			case CustomerSchemaState.Empty or CustomerSchemaState.Missing:
				return null;
			case CustomerSchemaState.Unavailable or CustomerSchemaState.Unverified:
				output.WriteLine("[migrate] FAILED: the database state cannot be read. Nothing was applied.");
				InstallerFailure.Report(output, "[migrate]", Infrastructure.Errors.ErrorCatalog.DatabaseUnavailable, logger);
				return DatabaseMigrationOutcome.DatabaseUnavailable;
			case CustomerSchemaState.Foreign or CustomerSchemaState.NewerThanApplication:
				output.WriteLine($"[migrate] STOPPED: {Explain(report.State)} Nothing was applied.");
				InstallerFailure.Report(output, "[migrate]", Infrastructure.Errors.ErrorCatalog.SchemaStateUnsafe, logger);
				return DatabaseMigrationOutcome.DatabaseRefused;
		}

		var backupTo = args.FirstOrDefault(a => a.StartsWith(BackupToPrefix, StringComparison.OrdinalIgnoreCase))?[BackupToPrefix.Length..];
		if (!string.IsNullOrWhiteSpace(backupTo))
		{
			return await BackupAsync(ddlConnection, backupTo, output, cancellationToken, logger);
		}

		if (Has(args, BackupConfirmedArgument))
		{
			return null;
		}

		output.WriteLine($"[migrate] STOPPED: the database holds data. Give {BackupToPrefix}<path on the SQL Server> to take a backup now, or {BackupConfirmedArgument} after verifying your own backup. Nothing was applied.");
		InstallerFailure.Report(output, "[migrate]", Infrastructure.Errors.ErrorCatalog.BackupRequired, logger);
		return DatabaseMigrationOutcome.BackupRequired;
	}

	private static async Task<DatabaseMigrationOutcome?> BackupAsync(
		string connectionString, string path, TextWriter output, CancellationToken cancellationToken, ILogger? logger = null)
	{
		try
		{
			await using var connection = new SqlConnection(connectionString);
			await connection.OpenAsync(cancellationToken);
			// COPY_ONLY keeps the customer's own backup chain intact; without INIT an existing file is never overwritten.
			await using var command = new SqlCommand(
				"DECLARE @database sysname = DB_NAME(); BACKUP DATABASE @database TO DISK = @path WITH COPY_ONLY, CHECKSUM;", connection)
			{ CommandTimeout = 0 };
			command.Parameters.AddWithValue("@path", path);
			await command.ExecuteNonQueryAsync(cancellationToken);
			output.WriteLine("[migrate] Backup taken (copy-only, with checksum).");
			return null;
		}
		catch (SqlException exception)
		{
			// The SQL error number is structured data: it never includes exception text or secrets.
			output.WriteLine("[migrate] FAILED: the backup could not be taken. Nothing was applied.");
			InstallerFailure.Report(output, "[migrate]", Infrastructure.Errors.ErrorCatalog.BackupFailed, logger, $"SQL error {exception.Number}");
			return DatabaseMigrationOutcome.BackupFailed;
		}
	}

	private sealed record Identity(string Server, string Database, Guid Broker);

	private static async Task<Identity?> ReadIdentityAsync(string connectionString, CancellationToken cancellationToken)
	{
		try
		{
			await using var connection = new SqlConnection(new SqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
			await connection.OpenAsync(cancellationToken);
			await using var command = new SqlCommand(
				"SELECT CONVERT(nvarchar(256), SERVERPROPERTY('ServerName')), DB_NAME(), (SELECT service_broker_guid FROM sys.databases WHERE database_id = DB_ID())", connection);
			await using var reader = await command.ExecuteReaderAsync(cancellationToken);
			return await reader.ReadAsync(cancellationToken) && !reader.IsDBNull(0) && !reader.IsDBNull(2)
				? new Identity(reader.GetString(0), reader.GetString(1), reader.GetGuid(2))
				: null;
		}
		catch (Exception exception) when (exception is SqlException or ArgumentException or InvalidOperationException)
		{
			return null;
		}
	}

	private static Data.DatabaseContext CreateCore(string connection) =>
		new(new DbContextOptionsBuilder<Data.DatabaseContext>()
			.UseSqlServer(connection, sql => sql.MigrationsAssembly(typeof(Data.DatabaseContext).Assembly.FullName))
			.Options);

	private static TradeDbContext CreateTrade(string connection)
	{
		var options = new DbContextOptionsBuilder<TradeDbContext>();
		TradeDbContextOptionsConfiguration.ConfigureSqlServer(options, connection);
		return new TradeDbContext(options.Options);
	}

	private static bool Has(string[] args, string argument) =>
		args.Any(value => string.Equals(value, argument, StringComparison.OrdinalIgnoreCase));
}
