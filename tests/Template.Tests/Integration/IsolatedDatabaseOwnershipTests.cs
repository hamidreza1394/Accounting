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

	/// <summary>
	/// How long the test waits for a release to become visible to the server. Closing a connection is immediate on the
	/// client, but SQL Server destroys that session (and releases its session-scoped application lock, or its row in
	/// sys.dm_exec_sessions) on its own schedule, so a sweep right after the close is still looking at the old state.
	/// </summary>
	private static readonly TimeSpan ReleaseConvergence = TimeSpan.FromSeconds(30);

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
			SweepUntilGone(master, baseName, live);
			Assert.False(Exists(master, live), "after the owner's session ended its database must be swept");
			Assert.True(Exists(master, sessioned));
			Assert.True(Exists(master, notHex));
			Assert.True(Exists(master, other));

			// The sweep never uses ROLLBACK IMMEDIATE: a sessioned database stays even when the lease is free.
			sessionHolder.Dispose();
			sessionHolder = null;
			SweepUntilGone(master, baseName, sessioned);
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

	private const string HolderDatabaseVariable = "FARANOU_OWNERSHIP_HOLDER_DB";
	private const string HolderReadyFileVariable = "FARANOU_OWNERSHIP_HOLDER_READY";

	/// <summary>
	/// Child side of <see cref="Sweep_NeverDropsTheDatabaseOfARealLiveProcess_EvenWhenItIsSuspended_AndSweepsItOnceTheProcessIsKilled"/>.
	/// It does nothing unless the parent test started this process with the holder variables, so a normal run skips it.
	/// It behaves exactly like an isolated test process: takes the ownership lease first, then creates its database, then keeps
	/// NO session in that database while it idles.
	/// </summary>
	[Fact]
	public void OwnershipHolderChildProcess()
	{
		var database = Environment.GetEnvironmentVariable(HolderDatabaseVariable);
		var readyFile = Environment.GetEnvironmentVariable(HolderReadyFileVariable);
		Assert.SkipWhen(string.IsNullOrEmpty(database) || string.IsNullOrEmpty(readyFile), "Only runs as the child of the live-process regression test.");

		var master = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(IntegrationDatabase.SqlServerVariable)) { InitialCatalog = "master", Pooling = false }.ConnectionString;
		using var lease = IntegrationDatabase.AcquireLease(master, database!);
		Execute(master, $"CREATE DATABASE {Quote(database!)}");
		File.WriteAllText(readyFile!, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
		Thread.Sleep(TimeSpan.FromMinutes(10)); // Hard cap; the parent kills this process long before.
	}

	[Fact]
	public void Sweep_NeverDropsTheDatabaseOfARealLiveProcess_EvenWhenItIsSuspended_AndSweepsItOnceTheProcessIsKilled()
	{
		var server = Environment.GetEnvironmentVariable(IntegrationDatabase.SqlServerVariable);
		Assert.SkipWhen(string.IsNullOrWhiteSpace(server), "Requires FARANOU_TEST_SQLSERVER (a disposable SQL Server).");
		Assert.SkipUnless(OperatingSystem.IsLinux(), "Uses SIGSTOP/SIGKILL on a real child process.");
		Assert.SkipWhen(Environment.GetEnvironmentVariable(HolderDatabaseVariable) is not null, "This is the holder child.");

		var master = new SqlConnectionStringBuilder(server) { InitialCatalog = "master", Pooling = false }.ConnectionString;
		var baseName = "FaranouTests_PausedProbe" + Guid.NewGuid().ToString("N")[..8];
		var database = baseName + "_i" + Guid.NewGuid().ToString("N");
		var readyFile = Path.Combine(Path.GetTempPath(), "faranou-holder-" + Guid.NewGuid().ToString("N"));
		var dll = typeof(IsolatedDatabaseOwnershipTests).Assembly.Location;

		var info = new System.Diagnostics.ProcessStartInfo("dotnet")
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false
		};
		info.ArgumentList.Add(dll);
		info.ArgumentList.Add("-method");
		info.ArgumentList.Add("*OwnershipHolderChildProcess*");
		info.Environment[HolderDatabaseVariable] = database;
		info.Environment[HolderReadyFileVariable] = readyFile;
		using var child = System.Diagnostics.Process.Start(info)!;
		child.OutputDataReceived += (_, _) => { };
		child.ErrorDataReceived += (_, _) => { };
		child.BeginOutputReadLine();
		child.BeginErrorReadLine();

		try
		{
			WaitUntil(() => File.Exists(readyFile) || child.HasExited, TimeSpan.FromMinutes(2));
			Assert.True(File.Exists(readyFile), "The holder process did not become ready.");
			Assert.True(Exists(master, database));
			Assert.Equal(0, SessionsIn(master, database)); // a live owner with NO open session in its own database

			// Suspend the whole process: it is alive but cannot run anything (a debugger break, a stopped container...).
			Signal("STOP", child.Id);
			Thread.Sleep(TimeSpan.FromSeconds(3));
			for (var attempt = 0; attempt < 3; attempt++)
			{
				IntegrationDatabase.TrySweepOrphans(master, baseName, AnyAge);
				Assert.True(Exists(master, database), "a suspended LIVE process must keep its database");
				Thread.Sleep(TimeSpan.FromSeconds(2));
			}

			// Real process death (SIGKILL works on a stopped process): SQL Server releases the session lock itself.
			child.Kill(entireProcessTree: true);
			child.WaitForExit();
			WaitUntil(() =>
			{
				IntegrationDatabase.TrySweepOrphans(master, baseName, AnyAge);
				return !Exists(master, database);
			}, TimeSpan.FromSeconds(60));
			Assert.False(Exists(master, database), "after the owner process died the orphan must be swept");
		}
		finally
		{
			if (!child.HasExited)
			{
				child.Kill(entireProcessTree: true);
				child.WaitForExit();
			}

			SqlConnection.ClearAllPools();
			try
			{
				Execute(master, $"IF DB_ID(N'{database}') IS NOT NULL BEGIN ALTER DATABASE {Quote(database)} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {Quote(database)}; END");
			}
			catch (SqlException)
			{
				// Best-effort cleanup of this test's own probe database.
			}

			try { File.Delete(readyFile); } catch (IOException) { }
		}
	}

	/// <summary>
	/// Sweeps until the database is gone, then returns; it waits at most <see cref="ReleaseConvergence"/>.
	/// The sweeper itself must never wait or retry: it treats "the ownership lease can be taken" as proof that the owner
	/// exited, and skipping a database whose session the server has not reaped yet is exactly the safe answer. Only the
	/// test waits, and it waits for the server to publish the release it was asked to perform — the same convergence the
	/// killed-process test above waits for. The assertion that follows stays a single hard statement.
	/// </summary>
	private static void SweepUntilGone(string master, string baseName, string database) =>
		WaitUntil(() =>
		{
			IntegrationDatabase.TrySweepOrphans(master, baseName, AnyAge);
			return !Exists(master, database);
		}, ReleaseConvergence);

	private static void WaitUntil(Func<bool> condition, TimeSpan timeout)
	{
		var deadline = DateTime.UtcNow + timeout;
		while (DateTime.UtcNow < deadline && !condition())
		{
			Thread.Sleep(250);
		}
	}

	private static void Signal(string signal, int processId)
	{
		using var kill = System.Diagnostics.Process.Start("kill", ["-" + signal, processId.ToString(System.Globalization.CultureInfo.InvariantCulture)])!;
		kill.WaitForExit();
		Assert.Equal(0, kill.ExitCode);
	}

	private static int SessionsIn(string connectionString, string database)
	{
		using var connection = new SqlConnection(connectionString);
		connection.Open();
		using var command = connection.CreateCommand();
		command.CommandText = "SELECT COUNT(*) FROM sys.dm_exec_sessions s JOIN sys.databases d ON d.database_id = s.database_id WHERE d.name = @n";
		command.Parameters.AddWithValue("@n", database);
		return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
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
