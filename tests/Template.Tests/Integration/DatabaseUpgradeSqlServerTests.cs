using Faranou.Modules.Trade.Infrastructure.Persistence;
using Infrastructure.Hosting;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// The official customer upgrade (<c>Server.dll --upgrade</c>) and the runtime schema gate, on real throw-away
/// SQL Server databases. "Old version" databases are built by migrating to an earlier published migration.
/// </summary>
public sealed class DatabaseUpgradeSqlServerTests
{
	/// <summary>Last Core migration of the "old version" used by the upgrade scenarios.</summary>
	private const string BeforeDefaultCompany = "20261022150943_AddCorporateGroups";
	private const string BeforeCompanySetupRecords = "20261110130000_MakeCompanyMembershipRoleOptional";
	private const string FirstTradeMigration = "20261113072823_InitialTradeMasterData";

	private static CancellationToken Ct => TestContext.Current.CancellationToken;

	private static void RequireSqlServer()
	{
		if (!IntegrationDatabase.UsesSqlServer && Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
			throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");
		Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
	}

	private static string ConnectionFor(string database) =>
		new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString!) { InitialCatalog = database }.ConnectionString;

	private static Data.DatabaseContext Core(string connection) =>
		new(new DbContextOptionsBuilder<Data.DatabaseContext>()
			.UseSqlServer(connection, sql => sql.MigrationsAssembly(typeof(Data.DatabaseContext).Assembly.FullName))
			.Options);

	private static TradeDbContext Trade(string connection)
	{
		var options = new DbContextOptionsBuilder<TradeDbContext>();
		TradeDbContextOptionsConfiguration.ConfigureSqlServer(options, connection);
		return new TradeDbContext(options.Options);
	}

	private static async Task ExecuteAsync(string connection, string sql)
	{
		await using var c = new SqlConnection(connection);
		await c.OpenAsync(Ct);
		await using var command = new SqlCommand(sql, c);
		await command.ExecuteNonQueryAsync(Ct);
	}

	private static async Task<string> ScalarAsync(string connection, string sql)
	{
		await using var c = new SqlConnection(connection);
		await c.OpenAsync(Ct);
		await using var command = new SqlCommand(sql, c);
		return Convert.ToString(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
	}

	private static async Task<string> BackupPathAsync(string connection, string database) =>
		await ScalarAsync(ConnectionFor("master"), "SELECT CONVERT(nvarchar(400), SERVERPROPERTY('InstanceDefaultBackupPath'))") is var folder
			? folder.TrimEnd('/', '\\') + "/" + database + ".bak"
			: string.Empty;

	private static async Task WithDatabaseAsync(Func<string, string, Task> body)
	{
		var name = "FaranouTests_UPG_" + Guid.NewGuid().ToString("N")[..12];
		var connection = ConnectionFor(name);
		try
		{
			await body(connection, name);
		}
		finally
		{
			SqlConnection.ClearAllPools();
			await using var cleanup = Core(connection);
			await cleanup.Database.EnsureDeletedAsync(CancellationToken.None);
		}
	}

	private static async Task MigrateCoreToAsync(string connection, string target)
	{
		await using var core = Core(connection);
		await core.GetService<IMigrator>().MigrateAsync(target, Ct);
	}

	private static async Task<(DatabaseMigrationOutcome Outcome, string Output)> RunAsync(
		string[] args, string connection, string? migrationConnection = null)
	{
		using var output = new StringWriter();
		var outcome = await CustomerDatabaseCommand.RunAsync(args, connection, migrationConnection, output, Ct);
		return (outcome, output.ToString());
	}

	private static async Task<CustomerSchemaReport> InspectAsync(string connection)
	{
		await using var core = Core(connection);
		await using var trade = Trade(connection);
		return await CustomerSchemaInspector.InspectAsync(core, trade, Ct);
	}

	private static Task<string> CoreHistory(string connection) =>
		ScalarAsync(connection, "SELECT STRING_AGG(CONVERT(nvarchar(max), MigrationId), ',') WITHIN GROUP (ORDER BY MigrationId) FROM dbo.__EFMigrationsHistory");

	private static IReadOnlyList<string> KnownCore(string connection)
	{
		using var core = Core(connection);
		return core.Database.GetMigrations().ToList();
	}

	/// <summary>A company with a fiscal period, written with the columns of the old schema.</summary>
	private static async Task<Guid> SeedOperationalDataAsync(string connection)
	{
		var company = Guid.NewGuid();
		await InsertAsync(connection, "dbo", "Companies", new() { ["Id"] = company, ["Name"] = "شرکت آزمایشی ارتقا" });
		await InsertAsync(connection, "dbo", "FiscalPeriods", new()
		{
			["Id"] = Guid.NewGuid(),
			["TenantId"] = company,
			["Title"] = "سال مالی ۱۴۰۵",
			["StartDate"] = new DateTime(2026, 3, 21),
			["EndDate"] = new DateTime(2027, 3, 20),
		});
		return company;
	}

	/// <summary>Inserts one row, filling every other required column with a neutral value of its type.</summary>
	private static async Task InsertAsync(string connection, string schema, string table, Dictionary<string, object> values)
	{
		await using var c = new SqlConnection(connection);
		await c.OpenAsync(Ct);
		var required = new List<(string Name, string Type)>();
		await using (var probe = new SqlCommand(
			"SELECT col.name, TYPE_NAME(col.system_type_id) FROM sys.columns col " +
			"WHERE col.object_id = OBJECT_ID(@table) AND col.is_nullable = 0 AND col.is_computed = 0 " +
			"AND col.default_object_id = 0 AND TYPE_NAME(col.system_type_id) <> 'timestamp'", c))
		{
			probe.Parameters.AddWithValue("@table", $"{schema}.{table}");
			await using var reader = await probe.ExecuteReaderAsync(Ct);
			while (await reader.ReadAsync(Ct))
				required.Add((reader.GetString(0), reader.GetString(1)));
		}

		foreach (var (name, type) in required)
		{
			values.TryAdd(name, type switch
			{
				"uniqueidentifier" => Guid.NewGuid(),
				"bit" => true,
				"int" or "bigint" or "smallint" or "tinyint" or "decimal" => 1,
				"datetime2" or "date" or "datetime" => new DateTime(2026, 1, 1),
				_ => "x",
			});
		}

		var columns = values.Keys.ToList();
		await using var insert = new SqlCommand(
			$"INSERT INTO [{schema}].[{table}] ({string.Join(",", columns.Select(n => $"[{n}]"))}) " +
			$"VALUES ({string.Join(",", columns.Select((_, i) => $"@p{i}"))})", c);
		for (var i = 0; i < columns.Count; i++)
			insert.Parameters.AddWithValue($"@p{i}", values[columns[i]]);
		await insert.ExecuteNonQueryAsync(Ct);
	}

	// 1 + 5: first installation on an empty database, then a rerun.
	[Fact]
	public async Task FirstInstall_BuildsTheSchemaWithoutABackup_AndARerunChangesNothing()
	{
		RequireSqlServer();
		await WithDatabaseAsync(async (connection, _) =>
		{
			var (outcome, output) = await RunAsync(["--upgrade"], connection);

			Assert.True(outcome == DatabaseMigrationOutcome.Succeeded, output);
			var history = await CoreHistory(connection);
			Assert.Equal(string.Join(",", KnownCore(connection)), history);
			Assert.Equal(CustomerSchemaState.Compatible, (await InspectAsync(connection)).State);
			// Trade is activated only on explicit request (D-094).
			Assert.Equal(string.Empty, await ScalarAsync(connection, "SELECT OBJECT_ID(N'dbo.__TradeMigrationsHistory')"));

			var (again, second) = await RunAsync(["--upgrade"], connection);
			Assert.True(again == DatabaseMigrationOutcome.Succeeded, second);
			Assert.Equal(history, await CoreHistory(connection));
		});
	}

	// 2, 3, 4, 8, 9: an old database with company and fiscal data is upgraded; new column and table appear.
	[Theory]
	[InlineData(BeforeDefaultCompany)]
	[InlineData(BeforeCompanySetupRecords)]
	public async Task OldDatabaseWithData_IsUpgradedWithBackup_AndKeepsEveryRow(string oldVersion)
	{
		RequireSqlServer();
		await WithDatabaseAsync(async (connection, name) =>
		{
			await MigrateCoreToAsync(connection, oldVersion);
			var company = await SeedOperationalDataAsync(connection);
			Assert.Equal(string.Empty, await ScalarAsync(connection, "SELECT OBJECT_ID(N'dbo.CompanySetupRecords')"));
			Assert.Equal(CustomerSchemaState.UpgradeRequired, (await InspectAsync(connection)).State);

			var backup = await BackupPathAsync(connection, name);
			var (outcome, output) = await RunAsync(["--upgrade", $"--backup-to={backup}"], connection);

			Assert.True(outcome == DatabaseMigrationOutcome.Succeeded, output);
			Assert.Equal("1", await ScalarAsync(ConnectionFor("master"),
				$"SELECT COUNT(*) FROM msdb.dbo.backupset WHERE database_name = N'{name}' AND is_copy_only = 1 AND has_backup_checksums = 1"));
			Assert.NotEqual(string.Empty, await ScalarAsync(connection, "SELECT COL_LENGTH(N'dbo.Users', N'DefaultCompanyId')"));
			Assert.NotEqual(string.Empty, await ScalarAsync(connection, "SELECT OBJECT_ID(N'dbo.CompanySetupRecords')"));
			Assert.Equal(string.Join(",", KnownCore(connection)), await CoreHistory(connection));
			Assert.Equal("شرکت آزمایشی ارتقا", await ScalarAsync(connection, $"SELECT Name FROM dbo.Companies WHERE Id = '{company}'"));
			// The fiscal period survived the later rename of its legacy TenantId column with the same value.
			Assert.Equal("سال مالی ۱۴۰۵", await ScalarAsync(connection, $"SELECT Title FROM dbo.FiscalPeriods WHERE CompanyId = '{company}'"));
		});
	}

	// 2, 9: an activated Trade module is upgraded with the Core without asking again.
	[Fact]
	public async Task ActivatedTradeModule_IsUpgradedTogetherWithCore_AndKeepsItsRows()
	{
		RequireSqlServer();
		await WithDatabaseAsync(async (connection, _) =>
		{
			await MigrateCoreToAsync(connection, BeforeCompanySetupRecords);
			await using (var trade = Trade(connection))
				await trade.GetService<IMigrator>().MigrateAsync(FirstTradeMigration, Ct);
			var company = await SeedOperationalDataAsync(connection);
			var party = Guid.NewGuid();
			await InsertAsync(connection, "trade", "Parties", new() { ["Id"] = party, ["TenantId"] = company, ["Code"] = "P-1", ["LegalName"] = "تأمین‌کننده" });

			// The company has no tenant yet (D-092 backfill not run): the Trade ownership migration must stop.
			var (blocked, blockedOutput) = await RunAsync(["--upgrade", "--backup-confirmed"], connection);

			Assert.Equal(DatabaseMigrationOutcome.TradeFailed, blocked);
			Assert.Contains("51202", blockedOutput);
			Assert.Equal(company.ToString(), await ScalarAsync(connection, $"SELECT LOWER(CONVERT(varchar(36), TenantId)) FROM trade.Parties WHERE Id = '{party}'"));

			var tenant = Guid.NewGuid();
			await InsertAsync(connection, "dbo", "Tenants", new() { ["Id"] = tenant, ["Name"] = "مشتری" });
			await ExecuteAsync(connection, $"UPDATE dbo.Companies SET TenantId = '{tenant}' WHERE Id = '{company}'");

			var (outcome, output) = await RunAsync(["--upgrade", "--backup-confirmed"], connection);

			Assert.True(outcome == DatabaseMigrationOutcome.Succeeded, output);
			var report = await InspectAsync(connection);
			Assert.Equal(CustomerSchemaState.Compatible, report.State);
			Assert.True(report.TradeActivated);
			Assert.Equal("تأمین‌کننده", await ScalarAsync(connection, $"SELECT LegalName FROM trade.Parties WHERE Id = '{party}'"));
			Assert.Equal("1", await ScalarAsync(connection,
				$"SELECT COUNT(*) FROM trade.Parties WHERE Id = '{party}' AND TenantId = '{tenant}' AND CompanyId = '{company}'"));
		});
	}

	[Fact]
	public async Task OldDatabaseWithoutABackupDecision_IsRefused_AndNothingChanges()
	{
		RequireSqlServer();
		await WithDatabaseAsync(async (connection, _) =>
		{
			await MigrateCoreToAsync(connection, BeforeDefaultCompany);
			var history = await CoreHistory(connection);

			var (outcome, _) = await RunAsync(["--upgrade"], connection);
			var (failedBackup, _) = await RunAsync(["--upgrade", "--backup-to=/no/such/folder/x.bak"], connection);

			Assert.Equal(DatabaseMigrationOutcome.BackupRequired, outcome);
			Assert.Equal(DatabaseMigrationOutcome.BackupFailed, failedBackup);
			Assert.Equal(history, await CoreHistory(connection));
		});
	}

	// 6: two upgrades at the same time.
	[Fact]
	public async Task TwoConcurrentUpgrades_ApplyEveryMigrationExactlyOnce()
	{
		RequireSqlServer();
		await WithDatabaseAsync(async (connection, _) =>
		{
			await MigrateCoreToAsync(connection, BeforeDefaultCompany);

			var runs = await Task.WhenAll(
				Task.Run(() => RunAsync(["--upgrade", "--backup-confirmed"], connection)),
				Task.Run(() => RunAsync(["--upgrade", "--backup-confirmed"], connection)));

			Assert.Contains(runs, r => r.Outcome == DatabaseMigrationOutcome.Succeeded);
			Assert.All(runs, r => Assert.True(
				r.Outcome is DatabaseMigrationOutcome.Succeeded or DatabaseMigrationOutcome.LockNotAcquired, r.Output));
			Assert.Equal(string.Join(",", KnownCore(connection)), await CoreHistory(connection));
		});
	}

	// 7: a failing migration stops the upgrade, names the step and keeps the data; the application stays closed.
	[Fact]
	public async Task FailingMigration_IsReportedByName_KeepsData_AndTheApplicationStaysClosed()
	{
		RequireSqlServer();
		await WithDatabaseAsync(async (connection, _) =>
		{
			await MigrateCoreToAsync(connection, BeforeCompanySetupRecords);
			var company = await SeedOperationalDataAsync(connection);
			await ExecuteAsync(connection, "CREATE TABLE dbo.CompanySetupRecords (Blocker int NOT NULL)");

			var (outcome, output) = await RunAsync(["--upgrade", "--backup-confirmed"], connection);

			Assert.Equal(DatabaseMigrationOutcome.CoreFailed, outcome);
			Assert.Contains("failed at 20261116070805_AddCompanySetupRecords", output);
			Assert.Equal("1", await ScalarAsync(connection, $"SELECT COUNT(*) FROM dbo.Companies WHERE Id = '{company}'"));

			await using var app = new UpgradeGateFactory(connection);
			using var client = app.CreateBrowser();
			var page = await client.GetAsync("/Account/Login", Ct);
			var api = await client.GetAsync("/api/v1/session", Ct);
			var health = await client.GetAsync("/health/schema", Ct);
			Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, page.StatusCode);
			Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, api.StatusCode);
			Assert.Contains("schema_upgrade_required", await api.Content.ReadAsStringAsync(Ct));
			Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, health.StatusCode);
			Assert.DoesNotContain("Password", await health.Content.ReadAsStringAsync(Ct));
		});
	}

	[Fact]
	public async Task UpgradedDatabase_OpensTheApplication_AndHealthReportsCompatible()
	{
		RequireSqlServer();
		await WithDatabaseAsync(async (connection, _) =>
		{
			var (outcome, output) = await RunAsync(["--upgrade"], connection);
			Assert.True(outcome == DatabaseMigrationOutcome.Succeeded, output);

			await using var app = new UpgradeGateFactory(connection);
			using var client = app.CreateBrowser();

			Assert.Equal(System.Net.HttpStatusCode.OK, (await client.GetAsync("/Account/Login", Ct)).StatusCode);
			var health = await client.GetAsync("/health/schema", Ct);
			Assert.Equal(System.Net.HttpStatusCode.OK, health.StatusCode);
			Assert.Contains("compatible", await health.Content.ReadAsStringAsync(Ct));
		});
	}

	// 10: the runtime login cannot change the schema; the dedicated migration login can.
	[Fact]
	public async Task RuntimeLoginCannotUpgrade_ADedicatedMigrationLoginCan_WithoutDbOwner()
	{
		RequireSqlServer();
		await WithDatabaseAsync(async (connection, name) =>
		{
			await MigrateCoreToAsync(connection, BeforeDefaultCompany);
			var history = await CoreHistory(connection);
			await using var runtime = await LoginAsync(connection, name, "db_datareader", "db_datawriter");
			await using var migrator = await LoginAsync(connection, name, "db_datareader", "db_datawriter", "db_ddladmin", "db_backupoperator");

			var (refused, refusedOutput) = await RunAsync(["--upgrade", "--backup-confirmed"], runtime.Connection);
			Assert.Equal(DatabaseMigrationOutcome.CoreFailed, refused);
			Assert.Equal(history, await CoreHistory(connection));
			Assert.DoesNotContain(runtime.Password, refusedOutput);

			var backup = await BackupPathAsync(connection, name);
			var (outcome, output) = await RunAsync(["--upgrade", $"--backup-to={backup}"], runtime.Connection, migrator.Connection);

			Assert.True(outcome == DatabaseMigrationOutcome.Succeeded, output);
			Assert.Equal(CustomerSchemaState.Compatible, (await InspectAsync(runtime.Connection)).State);
			Assert.DoesNotContain(migrator.Password, output);
		});
	}

	// 12: a database that is not this application's database is never changed.
	[Theory]
	[InlineData("CREATE TABLE dbo.SomebodyElse (Id int)")]
	[InlineData("CREATE TABLE dbo.__EFMigrationsHistory (MigrationId nvarchar(150) PRIMARY KEY, ProductVersion nvarchar(32)); INSERT dbo.__EFMigrationsHistory VALUES (N'20990101000000_OtherProduct', N'10.0.0')")]
	public async Task ForeignDatabase_IsRefused_AndLeftUntouched(string setup)
	{
		RequireSqlServer();
		await WithDatabaseAsync(async (connection, name) =>
		{
			await ExecuteAsync(ConnectionFor("master"), $"CREATE DATABASE [{name}]");
			await ExecuteAsync(connection, setup);
			var tables = await ScalarAsync(connection, "SELECT COUNT(*) FROM sys.tables");

			foreach (var command in new[] { "--upgrade", "--migrate" })
			{
				var (outcome, output) = await RunAsync([command, "--backup-confirmed"], connection);
				Assert.True(outcome == DatabaseMigrationOutcome.DatabaseRefused, output);
			}

			Assert.Equal(tables, await ScalarAsync(connection, "SELECT COUNT(*) FROM sys.tables"));
			Assert.Equal(CustomerSchemaState.Foreign, (await InspectAsync(connection)).State);
		});
	}

	[Fact]
	public async Task DatabaseNewerThanTheApplication_IsRefused()
	{
		RequireSqlServer();
		await WithDatabaseAsync(async (connection, _) =>
		{
			await RunAsync(["--upgrade"], connection);
			await ExecuteAsync(connection, "INSERT dbo.__EFMigrationsHistory VALUES (N'20990101000000_FromTheFuture', N'10.0.0')");

			var (outcome, output) = await RunAsync(["--upgrade", "--backup-confirmed"], connection);

			Assert.True(outcome == DatabaseMigrationOutcome.DatabaseRefused, output);
			Assert.Equal(CustomerSchemaState.NewerThanApplication, (await InspectAsync(connection)).State);
		});
	}

	[Fact]
	public async Task MigrationConnectionOfAnotherDatabase_IsRejected_AndNeitherDatabaseChanges()
	{
		RequireSqlServer();
		await WithDatabaseAsync(async (runtime, _) =>
			await WithDatabaseAsync(async (other, _) =>
			{
				await MigrateCoreToAsync(runtime, BeforeDefaultCompany);
				await MigrateCoreToAsync(other, BeforeDefaultCompany);
				var before = (await CoreHistory(runtime), await CoreHistory(other));

				var (outcome, output) = await RunAsync(["--upgrade", "--backup-confirmed"], runtime, other);

				Assert.True(outcome == DatabaseMigrationOutcome.MigrationTargetRejected, output);
				Assert.Equal(before, (await CoreHistory(runtime), await CoreHistory(other)));
			}));
	}

	[Fact]
	public async Task SchemaStatus_ReportsPendingMigrationsWithoutChangingAnything()
	{
		RequireSqlServer();
		await WithDatabaseAsync(async (connection, _) =>
		{
			await MigrateCoreToAsync(connection, BeforeCompanySetupRecords);
			var history = await CoreHistory(connection);

			var (outcome, output) = await RunAsync(["--schema-status"], connection);

			Assert.Equal(DatabaseMigrationOutcome.UpgradeRequired, outcome);
			Assert.Contains("20261116070805_AddCompanySetupRecords", output);
			Assert.Equal(history, await CoreHistory(connection));
		});
	}

	private sealed class Login(string name, string password, string connection) : IAsyncDisposable
	{
		public string Password { get; } = password;
		public string Connection { get; } = connection;

		public async ValueTask DisposeAsync()
		{
			SqlConnection.ClearAllPools();
			await using var c = new SqlConnection(ConnectionFor("master"));
			await c.OpenAsync();
			await using var command = new SqlCommand($"DROP LOGIN [{name}]", c);
			await command.ExecuteNonQueryAsync();
		}
	}

	private static async Task<Login> LoginAsync(string connection, string database, params string[] roles)
	{
		var name = "upg_" + Guid.NewGuid().ToString("N")[..12];
		var password = "Aa1!" + Guid.NewGuid().ToString("N");
		await ExecuteAsync(ConnectionFor("master"), $"CREATE LOGIN [{name}] WITH PASSWORD = '{password}'");
		await ExecuteAsync(connection, $"CREATE USER [{name}] FOR LOGIN [{name}]; " +
			string.Concat(roles.Select(role => $"ALTER ROLE [{role}] ADD MEMBER [{name}]; ")));
		var builder = new SqlConnectionStringBuilder(ConnectionFor(database)) { UserID = name, Password = password, IntegratedSecurity = false };
		return new Login(name, password, builder.ConnectionString);
	}

	// Review finding: a migration in progress holds schema locks; the gate must not open because it cannot look.
	[Fact]
	public async Task Gate_StaysClosed_WhenTheServerAnswersButTheSchemaCannotBeRead()
	{
		RequireSqlServer();
		await WithDatabaseAsync(async (connection, _) =>
		{
			await MigrateCoreToAsync(connection, BeforeDefaultCompany);
			await using var blocker = new Microsoft.Data.SqlClient.SqlConnection(connection);
			await blocker.OpenAsync(Ct);
			await using var transaction = (Microsoft.Data.SqlClient.SqlTransaction)await blocker.BeginTransactionAsync(Ct);
			await using (var alter = new Microsoft.Data.SqlClient.SqlCommand(
				"ALTER TABLE dbo.__EFMigrationsHistory ADD GateProbeLock int NULL;", blocker, transaction))
			{
				await alter.ExecuteNonQueryAsync(Ct);
			}

			await using var app = new UpgradeGateFactory(connection);
			using var client = app.CreateBrowser();

			Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/Account/Login", Ct)).StatusCode);
			Assert.Contains("unverified", await (await client.GetAsync("/health/schema", Ct)).Content.ReadAsStringAsync(Ct));
			await transaction.RollbackAsync(Ct);
		});
	}

	// Review finding: another node or a manual deployment can change the schema under a running process.
	[Fact]
	public async Task Gate_LooksAgain_AndClosesWhenARunningDatabaseBecomesNewer()
	{
		RequireSqlServer();
		await WithDatabaseAsync(async (connection, _) =>
		{
			var (outcome, output) = await RunAsync(["--upgrade"], connection);
			Assert.True(outcome == DatabaseMigrationOutcome.Succeeded, output);
			var clock = new SteppingClock();
			await using var app = new UpgradeGateFactory(connection, clock);
			var gate = app.Services.GetRequiredService<CustomerSchemaGate>();
			Assert.Equal(CustomerSchemaState.Compatible, (await gate.GetAsync(Ct)).State);

			await ScalarAsync(connection, "INSERT dbo.__EFMigrationsHistory (MigrationId, ProductVersion) VALUES (N'99999999999999_FromANewerBuild', N'10.0.0'); SELECT 1");
			clock.Advance(TimeSpan.FromMinutes(1));

			Assert.Equal(CustomerSchemaState.NewerThanApplication, (await gate.GetAsync(Ct)).State);
		});
	}

	[Fact]
	public async Task Upgrade_RefusesADatabaseOtherThanTheExpectedOne()
	{
		RequireSqlServer();
		await WithDatabaseAsync(async (connection, name) =>
		{
			await MigrateCoreToAsync(connection, BeforeDefaultCompany);
			var history = await CoreHistory(connection);
			var server = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connection).DataSource;

			var (refused, refusedOutput) = await RunAsync(
				["--upgrade", "--backup-confirmed", $"--expect-server={server}", "--expect-database=SomeOtherDatabase"], connection);
			Assert.Equal(DatabaseMigrationOutcome.DatabaseRefused, refused);
			Assert.Contains(name, refusedOutput);
			Assert.Equal(history, await CoreHistory(connection));

			var (outcome, output) = await RunAsync(
				["--upgrade", "--backup-confirmed", $"--expect-server={server}", $"--expect-database={name}"], connection);
			Assert.True(outcome == DatabaseMigrationOutcome.Succeeded, output);
		});
	}

	// Review finding: "nothing to apply" proved through the migration login says nothing about the application login.
	[Fact]
	public async Task NothingToApply_IsNotSuccess_WhenTheApplicationLoginCannotReadTheSchema()
	{
		RequireSqlServer();
		await WithDatabaseAsync(async (connection, name) =>
		{
			var (installed, installOutput) = await RunAsync(["--upgrade"], connection);
			Assert.True(installed == DatabaseMigrationOutcome.Succeeded, installOutput);
			await using var runtime = await LoginAsync(connection, name, "db_datareader", "db_datawriter");
			var user = new SqlConnectionStringBuilder(runtime.Connection).UserID;
			await ExecuteAsync(connection, $"DENY SELECT ON dbo.__EFMigrationsHistory TO [{user}]");

			var (outcome, output) = await RunAsync(["--upgrade"], runtime.Connection, connection);

			Assert.True(outcome == DatabaseMigrationOutcome.DatabaseUnavailable, output);

			await ExecuteAsync(connection, $"REVOKE SELECT ON dbo.__EFMigrationsHistory TO [{user}]");
			var (readable, readableOutput) = await RunAsync(["--upgrade"], runtime.Connection, connection);
			Assert.True(readable == DatabaseMigrationOutcome.Succeeded, readableOutput);
		});
	}

	private sealed class SteppingClock : TimeProvider
	{
		private DateTimeOffset _now = DateTimeOffset.UtcNow;

		public override DateTimeOffset GetUtcNow() => _now;

		public void Advance(TimeSpan by) => _now += by;
	}

	private sealed class UpgradeGateFactory(string connection, TimeProvider? clock = null) : FaranouApplicationFactory
	{
		protected override void ConfigureServices(IServiceCollection services)
		{
			if (clock is not null)
			{
				services.AddSingleton(clock);
			}

			services.RemoveAll<DbContextOptions<Data.DatabaseContext>>();
			services.RemoveAll<IDbContextOptionsConfiguration<Data.DatabaseContext>>();
			services.AddDbContext<Data.DatabaseContext>(options => options.UseSqlServer(
				connection, sql => sql.MigrationsAssembly(typeof(Data.DatabaseContext).Assembly.FullName)));
			services.RemoveAll<DbContextOptions<TradeDbContext>>();
			services.RemoveAll<IDbContextOptionsConfiguration<TradeDbContext>>();
			services.AddDbContext<TradeDbContext>(options => TradeDbContextOptionsConfiguration.ConfigureSqlServer(options, connection));
		}
	}
}
