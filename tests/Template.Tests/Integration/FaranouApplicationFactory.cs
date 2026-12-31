using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// Chooses the database of the HTTP integration tests.
/// </summary>
/// <remarks>
/// <para>
/// When <c>FARANOU_TEST_SQLSERVER</c> holds a SQL Server connection string (CI starts a SQL
/// Server container for it), the tests run against <b>real SQL Server</b>: the schema is created
/// by the project's EF Core migrations once per test run. For safety the database name must
/// start with <c>FaranouTests</c>, because it is dropped and re-created.
/// </para>
/// <para>
/// Without the variable the tests use the EF Core in-memory provider. That still exercises
/// the real middleware, authentication, authorization, anti-forgery, routing and rate limiting,
/// but it is <b>not equivalent to SQL Server</b> (no constraints, no SQL translation, no
/// migrations).
/// </para>
/// <para>
/// The application reads its connection string while the host is being built, so the value is
/// provided through the standard environment variable before the first host starts. All tests
/// therefore share one database and create their own, uniquely named data.
/// </para>
/// </remarks>
internal static class IntegrationDatabase
{
	public const string SqlServerVariable = "FARANOU_TEST_SQLSERVER";

	private const string InMemoryPlaceholder =
		"Server=in-memory.invalid;Database=FaranouInMemory;Integrated Security=false;User Id=unused;Password=unused";

	private static readonly SemaphoreSlim SchemaGate = new(1, 1);
	private static readonly object ProcessGate = new();
	private static bool schemaReady;
	private static bool processConfigured;

	/// <summary>
	/// When set to <c>1</c>, this test process uses its own database (<c>&lt;name&gt;_i&lt;32 hex&gt;</c>, a fresh GUID)
	/// instead of the one named by <see cref="SqlServerVariable"/>, and drops it on exit. Needed only
	/// to run several <c>dotnet test</c> processes at once against one SQL Server: the HTTP fixtures
	/// drop and re-create their database, so two processes sharing a name destroy each other's data.
	/// A GUID (not a process id) keeps names unique across machines and agents sharing one server.
	/// Inside one process the collections that do this are already serialized by xUnit.
	/// </summary>
	public const string IsolateVariable = "FARANOU_TEST_SQLSERVER_ISOLATE";

	private const string RequiredPrefix = "FaranouTests";
	private const string IsolatedMarker = "_i";
	private const int MaxDatabaseNameLength = 128;
	private const int IsolatedSuffixLength = 2 + 32;
	private static readonly TimeSpan OrphanAge = TimeSpan.FromHours(6);

	/// <summary>Session that holds this process's ownership lease for the whole life of the process.</summary>
	private static Microsoft.Data.SqlClient.SqlConnection? ownerLease;

	private static readonly Lazy<string?> EffectiveConnectionString = new(ResolveConnectionString);

	public static string? SqlServerConnectionString => EffectiveConnectionString.Value;

	private static string? ResolveConnectionString()
	{
		var configured = Environment.GetEnvironmentVariable(SqlServerVariable);
		if (string.IsNullOrWhiteSpace(configured) ||
			Environment.GetEnvironmentVariable(IsolateVariable) != "1")
		{
			return configured;
		}

		var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(configured);
		var baseName = builder.InitialCatalog;

		// A name that fails the safety prefix is returned unchanged so ConfigureProcess still rejects it.
		if (!baseName.StartsWith(RequiredPrefix, StringComparison.OrdinalIgnoreCase))
		{
			return configured;
		}

		if (baseName.Length + IsolatedSuffixLength > MaxDatabaseNameLength)
		{
			throw new InvalidOperationException(
				$"{SqlServerVariable} database name is too long to isolate: at most {MaxDatabaseNameLength - IsolatedSuffixLength} characters are allowed.");
		}

		// Best effort: remove isolated databases whose owner process is gone (see TrySweepOrphans) before creating ours.
		TrySweepOrphans(builder.ConnectionString, baseName, OrphanAge);

		builder.InitialCatalog = baseName + IsolatedMarker + Guid.NewGuid().ToString("N");
		var isolated = builder.ConnectionString;
		// The ownership lease is taken BEFORE the database exists, so there is no moment at which a live owner is unprotected.
		ownerLease = AcquireLease(builder.ConnectionString, builder.InitialCatalog);
		AppDomain.CurrentDomain.ProcessExit += (_, _) => TryDropIsolatedDatabase(isolated);
		return isolated;
	}

	private static bool IsIsolatedName(string name, string baseName) =>
		name.StartsWith(RequiredPrefix, StringComparison.OrdinalIgnoreCase) &&
		name.Length == baseName.Length + IsolatedSuffixLength &&
		name.StartsWith(baseName + IsolatedMarker, StringComparison.Ordinal) &&
		name.AsSpan(baseName.Length + IsolatedMarker.Length).IndexOfAnyExcept("0123456789abcdef") < 0;

	private static void TryDropIsolatedDatabase(string connectionString)
	{
		try
		{
			var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString);
			var name = builder.InitialCatalog;
			// Defence in depth: only a database this class created (prefix + _i + 32 hex) is ever dropped here.
			if (name.Length < IsolatedSuffixLength ||
				!IsIsolatedName(name, name[..^IsolatedSuffixLength]))
			{
				return;
			}

			builder.InitialCatalog = "master";
			Microsoft.Data.SqlClient.SqlConnection.ClearAllPools();
			DropDatabase(builder.ConnectionString, name);
			ownerLease?.Dispose();
			ownerLease = null;
		}
		catch (Exception)
		{
			// Best-effort cleanup of a disposable test database; leftovers are swept by a later run.
		}
	}

	private static string LeaseResource(string databaseName) => "faranou-test-db:" + databaseName;

	/// <summary>
	/// Ownership proof for an isolated database. A session-scoped application lock in <c>master</c> is held on a dedicated,
	/// non-pooled connection for as long as the owning process lives. SQL Server releases it the moment that session ends,
	/// including on a crash or kill, so "the lock can be taken" means "the owner is gone". A live owner with no open
	/// session in its own database, or one that is simply old, still holds the lock and is never touched.
	/// </summary>
	internal static Microsoft.Data.SqlClient.SqlConnection AcquireLease(string connectionString, string databaseName)
	{
		var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString)
		{
			InitialCatalog = "master",
			Pooling = false
		};
		var connection = new Microsoft.Data.SqlClient.SqlConnection(builder.ConnectionString);
		try
		{
			connection.Open();
			if (!TryTakeLease(connection, databaseName))
			{
				throw new InvalidOperationException($"Could not take the ownership lease for the test database '{databaseName}'.");
			}

			return connection;
		}
		catch
		{
			connection.Dispose();
			throw;
		}
	}

	private static bool TryTakeLease(Microsoft.Data.SqlClient.SqlConnection connection, string databaseName)
	{
		using var command = connection.CreateCommand();
		command.CommandText =
			"DECLARE @r int; EXEC @r = sp_getapplock @Resource = @res, @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 0; SELECT @r;";
		command.Parameters.AddWithValue("@res", LeaseResource(databaseName));
		return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) >= 0;
	}

	/// <summary>
	/// Drops isolated databases whose owner is provably gone: the name is exactly <c>baseName_i&lt;32 hex&gt;</c>, the database is
	/// older than <paramref name="minimumAge"/> (an extra guard, never proof), has no session, <b>and</b> its ownership lease
	/// can be taken (nobody holds it). The drop itself has no ROLLBACK IMMEDIATE, so a session that appears meanwhile makes it fail.
	/// </summary>
	internal static void TrySweepOrphans(string connectionString, string baseName, TimeSpan minimumAge)
	{
		try
		{
			var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString)
			{
				InitialCatalog = "master"
			};
			var names = new List<string>();
			using (var connection = new Microsoft.Data.SqlClient.SqlConnection(builder.ConnectionString))
			{
				connection.Open();
				using var command = connection.CreateCommand();
				// Neither age nor the absence of a session proves the owner exited (a live process can be idle or paused);
				// the lease check in the loop below is the ownership proof. These two conditions only narrow the candidates.
				command.CommandText =
					"SELECT d.name FROM sys.databases d WHERE d.name LIKE @pattern ESCAPE '\\' AND d.create_date < @cutoff " +
					"AND NOT EXISTS (SELECT 1 FROM sys.dm_exec_sessions s WHERE s.database_id = d.database_id)";
				command.Parameters.AddWithValue("@pattern", EscapeLike(baseName) + "\\_i%");
				command.Parameters.AddWithValue("@cutoff", DateTime.UtcNow - minimumAge);
				using var reader = command.ExecuteReader();
				while (reader.Read())
				{
					var name = reader.GetString(0);
					if (IsIsolatedName(name, baseName))
					{
						names.Add(name);
					}
				}
			}

			foreach (var name in names)
			{
				try
				{
					// Fresh non-pooled session per candidate: its lock is released as soon as it is disposed.
					var probeBuilder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(builder.ConnectionString) { Pooling = false };
					using var probe = new Microsoft.Data.SqlClient.SqlConnection(probeBuilder.ConnectionString);
					probe.Open();
					if (!TryTakeLease(probe, name))
					{
						continue; // A live owner holds the lease.
					}

					DropDatabase(builder.ConnectionString, name, forceDisconnect: false);
				}
				catch (Exception)
				{
					// Someone connected meanwhile or the drop was refused: leave it, never fail the run.
				}
			}
		}
		catch (Exception)
		{
			// Best effort: a failed sweep must never fail the test run.
		}
	}

	private static string EscapeLike(string value) =>
		value.Replace("\\", "\\\\", StringComparison.Ordinal)
			.Replace("%", "\\%", StringComparison.Ordinal)
			.Replace("_", "\\_", StringComparison.Ordinal)
			.Replace("[", "\\[", StringComparison.Ordinal);

	private static void DropDatabase(string masterConnectionString, string name, bool forceDisconnect = true)
	{
		using var connection = new Microsoft.Data.SqlClient.SqlConnection(masterConnectionString);
		connection.Open();
		using var command = connection.CreateCommand();
		// nvarchar(max): QUOTENAME doubles every ']', so a 128-character name can need far more than 400 characters.
		command.CommandText =
			"IF DB_ID(@name) IS NOT NULL BEGIN DECLARE @sql nvarchar(max) = CASE WHEN @force = 1 THEN N'ALTER DATABASE ' + QUOTENAME(@name) + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE; ' ELSE N'' END + N'DROP DATABASE ' + QUOTENAME(@name); EXEC sp_executesql @sql; END";
		command.Parameters.AddWithValue("@name", name);
		command.Parameters.AddWithValue("@force", forceDisconnect ? 1 : 0);
		command.ExecuteNonQuery();
	}

	public static bool UsesSqlServer => !string.IsNullOrWhiteSpace(SqlServerConnectionString);

	public static string ProviderDescription => UsesSqlServer ? "SQL Server" : "EF Core InMemory (not SQL Server)";

	public static void ConfigureProcess()
	{
		lock (ProcessGate)
		{
			if (processConfigured)
			{
				return;
			}

			if (UsesSqlServer)
			{
				var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(SqlServerConnectionString);

				if (!builder.InitialCatalog.StartsWith("FaranouTests", StringComparison.OrdinalIgnoreCase))
				{
					throw new InvalidOperationException(
						$"{SqlServerVariable} must name a disposable database whose name starts with 'FaranouTests'; it is dropped by the tests.");
				}
			}

			Environment.SetEnvironmentVariable(
				"ConnectionStrings__ConnectionString",
				UsesSqlServer ? SqlServerConnectionString : InMemoryPlaceholder);

			processConfigured = true;
		}
	}

	public static async Task EnsureSchemaAsync(IServiceProvider services)
	{
		if (!UsesSqlServer)
		{
			return;
		}

		await SchemaGate.WaitAsync();

		try
		{
			if (schemaReady)
			{
				return;
			}

			using var scope = services.CreateScope();
			var database = scope.ServiceProvider.GetRequiredService<Data.DatabaseContext>().Database;

			await database.EnsureDeletedAsync();
			await database.MigrateAsync();

			// Trade owns its own schema and migration history in the same physical database.
			await scope.ServiceProvider
				.GetRequiredService<Faranou.Modules.Trade.Infrastructure.Persistence.TradeDbContext>()
				.Database.MigrateAsync();

			schemaReady = true;
		}
		finally
		{
			SchemaGate.Release();
		}
	}
}

/// <summary>
/// Hosts the real application (Program.cs: middleware, cookie authentication, authorization,
/// anti-forgery, rate limiting, routing, Razor Pages and the API) in memory.
/// </summary>
public class FaranouApplicationFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
	static FaranouApplicationFactory()
	{
		IntegrationDatabase.ConfigureProcess();
	}

	private readonly string inMemoryDatabaseName = $"faranou-it-{Guid.NewGuid():N}";

	/// <summary>Configuration overrides; generous rate limits so ordinary tests are never throttled.</summary>
	protected virtual IDictionary<string, string?> Settings => new Dictionary<string, string?>
	{
		["RateLimiting:Api:PermitLimit"] = "100000",
		["RateLimiting:ApiSensitive:PermitLimit"] = "100000",
		["RateLimiting:Login:PermitLimit"] = "100000",
		["ApplicationSettings:MasterUsername"] = "faranou-test-master",
		["ApplicationSettings:MasterPassword"] = System.Convert.ToBase64String(
			System.Security.Cryptography.SHA256.HashData(
				System.Text.Encoding.UTF8.GetBytes("Faranou-Test-Master-Password-1"))),
		["ApplicationSettings:AllowLegacyMasterPasswordHash"] = "true",
	};

	/// <summary>
	/// Ordinary HTTP integration suites isolate authentication, tenancy and business endpoints from
	/// license evaluation with an Active state fixture; the Runtime Gate middleware remains enabled.
	/// Focused licensing suites opt out and exercise persisted license evaluation and gate decisions.
	/// </summary>
	protected virtual bool UseActiveLicenseStateFixture => true;

	protected virtual void ConfigureServices(IServiceCollection services)
	{
	}

	protected override void ConfigureWebHost(IWebHostBuilder builder)
	{
		builder.UseEnvironment("Testing");
		builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(Settings));

		builder.ConfigureTestServices(services =>
		{
			if (!IntegrationDatabase.UsesSqlServer)
			{
				services.RemoveAll<DbContextOptions<Data.DatabaseContext>>();
				services.RemoveAll<IDbContextOptionsConfiguration<Data.DatabaseContext>>();
				services.AddDbContext<Data.DatabaseContext>(options =>
					options.UseInMemoryDatabase(inMemoryDatabaseName));
			}

			if (UseActiveLicenseStateFixture)
			{
				services.RemoveAll<Infrastructure.Licensing.ILicenseRuntimeStateService>();
				services.AddSingleton<Infrastructure.Licensing.ILicenseRuntimeStateService>(
					new TestActiveLicenseRuntimeStateService());
			}

			ConfigureServices(services);
		});
	}

	public virtual async ValueTask InitializeAsync()
	{
		await IntegrationDatabase.EnsureSchemaAsync(Services);
	}

	private sealed class TestActiveLicenseRuntimeStateService : Infrastructure.Licensing.ILicenseRuntimeStateService
	{
		public Task<Infrastructure.Licensing.LicenseRuntimeStateSnapshot> ResolveAsync(CancellationToken cancellationToken = default) =>
			Task.FromResult(new Infrastructure.Licensing.LicenseRuntimeStateSnapshot(
				Infrastructure.Licensing.LicenseRuntimeState.Active,
				Infrastructure.Licensing.LicenseDeploymentModes.Dedicated,
				Status: null,
				ErrorCode: null,
				ValidatedPayload: null,
				ResolvedAtUtc: DateTimeOffset.UtcNow));
	}

	/// <summary>A browser-like client: HTTPS, cookies kept, redirects not followed.</summary>
	public HttpClient CreateBrowser()
	{
		return CreateClient(new WebApplicationFactoryClientOptions
		{
			BaseAddress = new Uri("https://localhost"),
			AllowAutoRedirect = false,
			HandleCookies = true,
		});
	}

	public async Task<T> WithDatabaseAsync<T>(Func<Data.DatabaseContext, Task<T>> action)
	{
		using var scope = Services.CreateScope();
		var databaseContext = scope.ServiceProvider.GetRequiredService<Data.DatabaseContext>();
		return await action(databaseContext);
	}

	public Task WithDatabaseAsync(Func<Data.DatabaseContext, Task> action)
	{
		return WithDatabaseAsync(async databaseContext =>
		{
			await action(databaseContext);
			return true;
		});
	}
}

internal sealed record SeededUser(Guid Id, string Username, string Password);

internal sealed record SeededCompany(Guid Id, string Name, Guid RoleId);

/// <summary>Uniquely named test data, so tests can share one database.</summary>
internal static class TestData
{
	private static readonly Infrastructure.Security.PasswordHashService Hasher = new();

	public static string Unique(string prefix) => prefix + Guid.NewGuid().ToString("N")[..16];

	public static async Task<SeededUser> AddUserAsync(Data.DatabaseContext database, bool isActive = true)
	{
		var username = Unique("it");
		var password = $"Pw-{Guid.NewGuid():N}";

		var user = new Domain.User(emailAddress: $"{username}@example.test")
		{
			Username = username,
			Password = Hasher.Hash(password: password),
			IsActive = isActive,
		};

		database.Users.Add(user);
		await database.SaveChangesAsync();

		return new SeededUser(user.Id, username, password);
	}

	public static async Task<SeededCompany> AddCompanyAsync(
		Data.DatabaseContext database, string name, bool isActive = true, bool roleIsActive = true)
	{
		var company = new Domain.Company { Name = name, IsActive = isActive };
		var role = new Domain.CompanyRole
		{
			CompanyId = company.Id,
			Company = company,
			Code = "accountant",
			Name = "حسابدار",
			IsActive = roleIsActive,
		};

		database.Companies.Add(company);
		database.CompanyRoles.Add(role);
		await database.SaveChangesAsync();

		return new SeededCompany(company.Id, name, role.Id);
	}

	public static async Task AddMembershipAsync(
		Data.DatabaseContext database, SeededUser user, SeededCompany company, bool isActive = true)
	{
		database.UserCompanyMemberships.Add(new Domain.UserCompanyMembership
		{
			UserId = user.Id,
			CompanyId = company.Id,
			RoleId = company.RoleId,
			IsActive = isActive,
		});

		await database.SaveChangesAsync();
	}

	/// <summary>
	/// Changes a period's status the only way the database accepts: inside a transaction holding its exclusive
	/// fiscal period locks (the trigger of FiscalPeriods refuses anything else).
	/// </summary>
	public static async Task SetPeriodStatusAsync(
		Data.DatabaseContext database, Guid periodId, Domain.FiscalPeriodStatus status)
	{
		var period = await database.FiscalPeriods.SingleAsync(x => x.Id == periodId);
		await using var transaction = database.Database.IsRelational()
			? await database.Database.BeginTransactionAsync()
			: null;
		await Infrastructure.FiscalPeriods.FiscalPeriodLock.LockCompanyAsync(database, period.CompanyId, CancellationToken.None);
		await Infrastructure.FiscalPeriods.FiscalPeriodLock.LockPeriodsAsync(database, [periodId], CancellationToken.None);
		period.Status = status;
		await database.SaveChangesAsync();
		if (transaction is not null)
		{
			await transaction.CommitAsync();
		}
	}

	public static async Task<Guid> AddFiscalPeriodAsync(
		Data.DatabaseContext database,
		SeededCompany company,
		string title,
		DateOnly start,
		DateOnly end,
		Domain.FiscalPeriodStatus status = Domain.FiscalPeriodStatus.Open)
	{
		var period = new Domain.FiscalPeriod
		{
			CompanyId = company.Id,
			Title = title,
			StartDate = start,
			EndDate = end,
			Status = status,
		};

		database.FiscalPeriods.Add(period);

		await database.SaveChangesAsync();

		return period.Id;
	}
}

/// <summary>Drives the real Razor sign-in form, including its anti-forgery token.</summary>
internal static partial class Browser
{
	[GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
	private static partial Regex TokenInHiddenField();

	[GeneratedRegex("type=\"hidden\" name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
	private static partial Regex TokenInHiddenFieldAlternateOrder();

	public static async Task<string> ReadFormTokenAsync(HttpClient client, string path)
	{
		var response = await client.GetAsync(path);
		var html = await response.Content.ReadAsStringAsync();

		Assert.True(response.IsSuccessStatusCode, $"GET {path} returned {(int)response.StatusCode}.");

		var match = TokenInHiddenField().Match(html);

		if (!match.Success)
		{
			match = TokenInHiddenFieldAlternateOrder().Match(html);
		}

		Assert.True(match.Success, $"No anti-forgery token found on {path}.");

		return System.Net.WebUtility.HtmlDecode(match.Groups[1].Value);
	}

	public static async Task<HttpResponseMessage> PostLoginAsync(
		HttpClient client, string username, string password, bool rememberMe = false, string? returnUrl = null)
	{
		var token = await ReadFormTokenAsync(client, "/Account/Login");

		var fields = new List<KeyValuePair<string, string>>
		{
			new("ViewModel.Username", username),
			new("ViewModel.Password", password),
			new("ViewModel.RememberMe", rememberMe ? "true" : "false"),
			new("__RequestVerificationToken", token),
		};

		if (returnUrl is not null)
		{
			fields.Add(new("ReturnUrl", returnUrl));
		}

		return await client.PostAsync("/Account/Login", new FormUrlEncodedContent(fields));
	}

	public static async Task SignInAsync(HttpClient client, SeededUser user)
	{
		var response = await PostLoginAsync(client, user.Username, user.Password);

		Assert.Equal(System.Net.HttpStatusCode.Redirect, response.StatusCode);
	}
}
