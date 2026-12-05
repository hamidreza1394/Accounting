using Faranou.Modules.Trade.Infrastructure.Persistence;
using Infrastructure.DatabaseSetup;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Hosting;

/// <summary>Whether the database can serve this build of the application.</summary>
public enum CustomerSchemaState
{
	Compatible,
	/// <summary>The database does not exist (or the login cannot open it).</summary>
	Missing,
	/// <summary>The database exists and holds no table.</summary>
	Empty,
	/// <summary>A Farano database that is behind this build.</summary>
	UpgradeRequired,
	/// <summary>Migrations unknown to this build are applied; an older build must not serve or change it.</summary>
	NewerThanApplication,
	/// <summary>Tables without a Farano migration history: another product or a legacy schema.</summary>
	Foreign,
	/// <summary>The server or database could not be reached.</summary>
	Unavailable,
	/// <summary>The database answered the login but its schema could not be read (for example a running upgrade holds it).</summary>
	Unverified,
}

public sealed record CustomerSchemaReport(CustomerSchemaState State)
{
	public IReadOnlyList<string> CorePending { get; init; } = [];

	/// <summary>The Trade history has rows: an operator activated the module on this database (D-094).</summary>
	public bool TradeActivated { get; init; }

	public IReadOnlyList<string> TradePending { get; init; } = [];

	/// <summary>Trade tables without history; reported, and refused only when a Trade migration is requested.</summary>
	public bool TradeInconsistent { get; init; }
}

/// <summary>Reads the schema state of the Core and Trade contexts. It never changes anything.</summary>
public static class CustomerSchemaInspector
{
	public static async Task<CustomerSchemaReport> InspectAsync(
		Data.DatabaseContext core, TradeDbContext trade, CancellationToken cancellationToken)
	{
		// Only a relational database has a schema to compare (the in-memory test provider has none).
		if (!core.Database.IsRelational())
		{
			return new CustomerSchemaReport(CustomerSchemaState.Compatible);
		}

		var reached = false;
		try
		{
			// Not pooled: a failed login to a database that does not exist yet must not poison the pool.
			var target = new SqlConnectionStringBuilder(core.Database.GetConnectionString()) { Pooling = false };
			bool historyExists;
			int userTables;
			var applied = new List<string>();
			await using (var connection = new SqlConnection(target.ConnectionString))
			{
				try
				{
					await connection.OpenAsync(cancellationToken);
					reached = true;
				}
				catch (SqlException exception) when (exception.Number == 4060)
				{
					return new CustomerSchemaReport(CustomerSchemaState.Missing) { CorePending = core.Database.GetMigrations().ToList() };
				}

				await using (var probe = new SqlCommand(
					"SELECT CASE WHEN OBJECT_ID(N'[dbo].[__EFMigrationsHistory]', N'U') IS NULL THEN 0 ELSE 1 END, " +
					"(SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped = 0 AND name <> N'__EFMigrationsHistory');", connection))
				await using (var reader = await probe.ExecuteReaderAsync(cancellationToken))
				{
					await reader.ReadAsync(cancellationToken);
					historyExists = reader.GetInt32(0) == 1;
					userTables = reader.GetInt32(1);
				}

				if (historyExists)
				{
					await using var history = new SqlCommand("SELECT [MigrationId] FROM [dbo].[__EFMigrationsHistory];", connection);
					await using var rows = await history.ExecuteReaderAsync(cancellationToken);
					while (await rows.ReadAsync(cancellationToken))
					{
						applied.Add(rows.GetString(0));
					}
				}
			}

			var known = core.Database.GetMigrations().ToList();
			var state = DatabaseConnectionSetupService.ClassifyDatabaseState(historyExists, userTables, applied, known) switch
			{
				DatabaseSetupDatabaseState.UpToDate => CustomerSchemaState.Compatible,
				DatabaseSetupDatabaseState.PartiallyMigrated => CustomerSchemaState.UpgradeRequired,
				DatabaseSetupDatabaseState.Empty => CustomerSchemaState.Empty,
				DatabaseSetupDatabaseState.NewerThanApplication => CustomerSchemaState.NewerThanApplication,
				_ => CustomerSchemaState.Foreign,
			};
			var report = new CustomerSchemaReport(state)
			{
				CorePending = known.Except(applied, StringComparer.Ordinal).ToList(),
			};
			if (state is not (CustomerSchemaState.Compatible or CustomerSchemaState.UpgradeRequired))
			{
				return report;
			}

			if (await new TradeMigrationRunner(trade).CheckPreconditionAsync(cancellationToken) is not null)
			{
				return report with { TradeInconsistent = true };
			}

			var tradeApplied = (await trade.Database.GetAppliedMigrationsAsync(cancellationToken)).ToList();
			if (tradeApplied.Count == 0)
			{
				return report;
			}

			var tradeKnown = trade.Database.GetMigrations().ToList();
			var tradePending = tradeKnown.Except(tradeApplied, StringComparer.Ordinal).ToList();
			var newer = tradeApplied.Except(tradeKnown, StringComparer.Ordinal).Any();
			return report with
			{
				State = newer ? CustomerSchemaState.NewerThanApplication
					: tradePending.Count > 0 ? CustomerSchemaState.UpgradeRequired
					: state,
				TradeActivated = true,
				TradePending = tradePending,
			};
		}
		catch (Exception exception) when (exception is not OutOfMemoryException && (reached || !cancellationToken.IsCancellationRequested))
		{
			return new CustomerSchemaReport(reached ? CustomerSchemaState.Unverified : CustomerSchemaState.Unavailable);
		}
	}
}
