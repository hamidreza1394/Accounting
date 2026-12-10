using Microsoft.Data.SqlClient;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// The sweep of orphaned per-process test databases must never delete a database whose owner is still alive,
/// whatever its age and even when it has no open session. Ownership is a session-scoped application lock held by the
/// owner, so these tests use real databases on the real SQL Server and release a lease to model a dead owner.
/// </summary>
public sealed class IsolatedDatabaseOwnershipTests
{
	private static readonly TimeSpan AnyAge = TimeSpan.FromHours(-24); // makes every database "old enough": age is not the proof under test.

	[Fact]
	public async Task Sweep_NeverDropsLiveOwnerOrSessionedOrForeignDatabases_AndDropsOnlyOnceOwnerIsGone()
	{
		var server = Environment.GetEnvironmentVariable(IntegrationDatabase.SqlServerVariable);
		Assert.SkipWhen(string.IsNullOrWhiteSpace(server), "Requires FARANOU_TEST_SQLSERVER (a disposable SQL Server).");

		var builder = new SqlConnectionStringBuilder(server) { InitialCatalog = "master", Pooling = false };
		var master = builder.ConnectionString;
		var baseName = "FaranouTests_SweepProbe" + Guid.NewGuid().ToString("N")[..8];
		var live = baseName + "_i" + Guid.NewGuid().ToString("N");          // live owner: holds the lease, no session in the DB
		var dead = baseName + "_i" + Guid.NewGuid().ToString("N");          // owner exited: no lease, no session
		var sessioned = baseName + "_i" + Guid.NewGuid().ToString("N");     // no lease but someone is connected
		var notHex = baseName + "_i" + new string('z', 32);                 // right shape, not a GUID
		var other = baseName + "_other";                                    // not an isolated name at all
		var all = new[] { live, dead, sessioned, notHex, other };

		SqlConnection? liveLease = null;
		SqlConnection? sessionHolder = null;
		try
		{
			// The live owner takes its lease first, exactly as production code does, then creates its database.
			liveLease = IntegrationDatabase.AcquireLease(master, live);
			foreach (var name in all)
			{
				Execute(master, $"CREATE DATABASE {Quote(name)}");
			}

			sessionHolder = new SqlConnection(new SqlConnectionStringBuilder(master) { InitialCatalog = sessioned, Pooling = false }.ConnectionString);
			sessionHolder.Open();

			IntegrationDatabase.TrySweepOrphans(master, baseName, AnyAge);

			Assert.True(Exists(master, live), "a live owner's database (lease held, no session, old) must survive");
			Assert.True(Exists(master, sessioned), "a database with an open session must survive");
			Assert.True(Exists(master, notHex), "a name that is not <base>_i<32 hex> must survive");
			Assert.True(Exists(master, other), "a foreign database must survive");
			Assert.False(Exists(master, dead), "an ownerless, sessionless database must be swept");

			// The owner dies: SQL Server releases its session lock, the next sweep may remove the database.
			liveLease.Dispose();
			liveLease = null;
			IntegrationDatabase.TrySweepOrphans(master, baseName, AnyAge);
			Assert.False(Exists(master, live), "after the owner's session ended its database must be swept");
			Assert.True(Exists(master, sessioned));
			Assert.True(Exists(master, notHex));
			Assert.True(Exists(master, other));

			// The sweep never uses ROLLBACK IMMEDIATE: a sessioned database stays even when the lease is free.
			sessionHolder.Dispose();
			sessionHolder = null;
			IntegrationDatabase.TrySweepOrphans(master, baseName, AnyAge);
			Assert.False(Exists(master, sessioned), "once the last session ended the ownerless database is swept");
			Assert.True(Exists(master, notHex));
			Assert.True(Exists(master, other));
		}
		finally
		{
			liveLease?.Dispose();
			sessionHolder?.Dispose();
			SqlConnection.ClearAllPools();
			foreach (var name in all)
			{
				try
				{
					Execute(master, $"IF DB_ID(N'{name}') IS NOT NULL BEGIN ALTER DATABASE {Quote(name)} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {Quote(name)}; END");
				}
				catch (SqlException)
				{
					// Best-effort cleanup of this test's own probe databases.
				}
			}
		}

		await Task.CompletedTask;
	}

	[Fact]
	public void Lease_CannotBeTakenTwice_WhileTheFirstSessionLives()
	{
		var server = Environment.GetEnvironmentVariable(IntegrationDatabase.SqlServerVariable);
		Assert.SkipWhen(string.IsNullOrWhiteSpace(server), "Requires FARANOU_TEST_SQLSERVER (a disposable SQL Server).");

		var name = "FaranouTests_LeaseProbe" + Guid.NewGuid().ToString("N")[..8] + "_i" + Guid.NewGuid().ToString("N");
		using var first = IntegrationDatabase.AcquireLease(server!, name);
		Assert.Throws<InvalidOperationException>(() => IntegrationDatabase.AcquireLease(server!, name).Dispose());
	}

	private static string Quote(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";

	private static void Execute(string connectionString, string sql)
	{
		using var connection = new SqlConnection(connectionString);
		connection.Open();
		using var command = connection.CreateCommand();
		command.CommandText = sql;
		command.ExecuteNonQuery();
	}

	private static bool Exists(string connectionString, string name)
	{
		using var connection = new SqlConnection(connectionString);
		connection.Open();
		using var command = connection.CreateCommand();
		command.CommandText = "SELECT COUNT(*) FROM sys.databases WHERE name = @n";
		command.Parameters.AddWithValue("@n", name);
		return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 1;
	}
}
