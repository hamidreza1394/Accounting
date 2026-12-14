using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Faranou.Vendor.Host.Authentication;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Regression for the production report "Invalid object name 'VendorTotpAuthenticators'" at TOTP sign-in:
/// a Vendor database that predates <c>20261202160000_VendorTotpAuthenticators</c>, opened by a host that uses
/// the default Development schema policy. Needs a real SQL Server.
/// </summary>
public sealed partial class VendorMultiAuthenticatorTests
{
    private const string LastMigrationBeforeTotp = "20261201064250_VendorCustomerSetupWizard";
    private const string TotpMigration = "20261202160000_VendorTotpAuthenticators";
    private const string UpgradePassword = "Secure-Vendor#2026";

    [Fact]
    public async Task TotpSignInOnDatabaseFromBeforeTheTotpMigrationUpgradesItAndKeepsTheExistingAuthenticator()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var database = await TemporaryDatabase.CreateAsync(cancellationToken);
        var secret = await database.SeedAdministratorAsync(LastMigrationBeforeTotp, "upgrade.admin", cancellationToken);
        Assert.False(await database.TableExistsAsync("VendorTotpAuthenticators", cancellationToken));

        var clock = new AdjustableClock(DateTimeOffset.UtcNow);
        // SchemaUpdate:Mode is blank on purpose: the environment default must be what a developer gets.
        await using var factory = database.CreateHost(clock, schemaMode: string.Empty);
        using var client = CreateTlsClient(factory);
        await WaitUntilSignInIsOpenAsync(client, cancellationToken);

        var session = await SignInWithTotpAsync(
            client, "upgrade.admin", UpgradePassword,
            VendorTotpAuthenticatorService.GenerateCodeForStep(secret, clock.GetUtcNow()),
            cancellationToken, "192.0.2.31");

        Assert.False(string.IsNullOrWhiteSpace(session));
        Assert.True(await database.TableExistsAsync("VendorTotpAuthenticators", cancellationToken));
        Assert.Contains(TotpMigration, await database.AppliedMigrationsAsync(cancellationToken));
        using var devices = await GetJsonAsync(client, "/api/auth/authenticators", session, cancellationToken);
        Assert.Equal(
            VendorTotpAuthenticatorService.DefaultLegacyDeviceName,
            devices.RootElement.GetProperty("devices")[0].GetProperty("deviceName").GetString());
    }

    [Theory]
    [InlineData(null)]                     // fresh installation: every migration applied before first start
    [InlineData(LastMigrationBeforeTotp)]  // upgraded installation: the host applies the rest at start
    public async Task TotpServiceWorksOnFreshAndUpgradedDatabases(string? startingMigration)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var database = await TemporaryDatabase.CreateAsync(cancellationToken);
        var secret = await database.SeedAdministratorAsync(startingMigration, "path.admin", cancellationToken);
        var clock = new AdjustableClock(DateTimeOffset.UtcNow);
        await using var factory = database.CreateHost(clock, schemaMode: string.Empty);
        using var client = CreateTlsClient(factory);
        await WaitUntilSignInIsOpenAsync(client, cancellationToken);

        // Invalid code: refused as a wrong code (401), never a server error.
        var valid = VendorTotpAuthenticatorService.GenerateCodeForStep(secret, clock.GetUtcNow());
        var invalid = ((int.Parse(valid, CultureInfo.InvariantCulture) + 500_000) % 1_000_000)
            .ToString("D6", CultureInfo.InvariantCulture);
        await AssertTotpRejectedAsync(client, "path.admin", UpgradePassword, invalid, cancellationToken, "192.0.2.41");

        var session = await SignInWithTotpAsync(client, "path.admin", UpgradePassword, valid, cancellationToken, "192.0.2.42");

        // Register a second authenticator and read it back.
        string newSecret;
        Guid pendingId;
        using (var setup = await SendMutatingAsync(
            client, HttpMethod.Post, "/api/auth/authenticators/setup", new { deviceName = "گوشی دوم" }, session, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
            using var body = JsonDocument.Parse(await setup.Content.ReadAsStringAsync(cancellationToken));
            pendingId = body.RootElement.GetProperty("pendingId").GetGuid();
            newSecret = body.RootElement.GetProperty("sharedKey").GetString()!;
        }

        using (var confirm = await SendMutatingAsync(
            client, HttpMethod.Post, "/api/auth/authenticators/confirm",
            new { pendingId, code = VendorTotpAuthenticatorService.GenerateCodeForStep(newSecret, clock.GetUtcNow()) },
            session, cancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
            session = LastCookieOrExisting(confirm, "__Host-Faranou.Vendor.Auth=", session);
        }

        using var devices = await GetJsonAsync(client, "/api/auth/authenticators", session, cancellationToken);
        Assert.Contains(
            devices.RootElement.GetProperty("devices").EnumerateArray(),
            item => item.GetProperty("deviceName").GetString() == "گوشی دوم");

        clock.Advance(TimeSpan.FromSeconds(35));
        _ = await SignInWithTotpAsync(
            client, "path.admin", UpgradePassword,
            VendorTotpAuthenticatorService.GenerateCodeForStep(newSecret, clock.GetUtcNow()), cancellationToken, "192.0.2.43");
    }

    [Fact]
    public async Task UpgradedDatabaseMatchesTheEfMappingAndMigratingAgainChangesNothing()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var database = await TemporaryDatabase.CreateAsync(cancellationToken);
        _ = await database.SeedAdministratorAsync(LastMigrationBeforeTotp, "again.admin", cancellationToken);

        await using (var db = database.CreateContext())
        {
            await db.Database.MigrateAsync(cancellationToken);
        }

        var history = await database.AppliedMigrationsAsync(cancellationToken);
        await using (var db = database.CreateContext())
        {
            var entity = db.Model.FindEntityType(typeof(VendorTotpAuthenticator))!;
            Assert.Equal("VendorTotpAuthenticators", entity.GetTableName());
            Assert.Null(entity.GetSchema());
            var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
            var mapped = entity.GetProperties().Select(p => p.GetColumnName(table)!).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(mapped, await database.ColumnsAsync(entity.GetTableName()!, cancellationToken));

            await db.Database.MigrateAsync(cancellationToken); // second run
            Assert.Empty(await db.Database.GetPendingMigrationsAsync(cancellationToken));
            Assert.Equal(1, await db.Users.CountAsync(cancellationToken));
        }

        Assert.Equal(history, await database.AppliedMigrationsAsync(cancellationToken));
        Assert.Single(history, id => id == TotpMigration);
    }

    [Fact]
    public async Task RuntimeLoginWithoutDdlGetsAClearRefusalAtSignInUntilAMigrationConnectionIsConfigured()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var database = await TemporaryDatabase.CreateAsync(cancellationToken);
        var secret = await database.SeedAdministratorAsync(LastMigrationBeforeTotp, "limited.admin", cancellationToken);
        await using var runtime = await database.CreateReaderWriterLoginAsync(cancellationToken);
        var clock = new AdjustableClock(DateTimeOffset.UtcNow);

        await using (var blocked = database.CreateHost(clock, string.Empty, runtime.ConnectionString))
        {
            using var client = CreateTlsClient(blocked);
            var message = await WaitForSignInRefusalAsync(client, "schema_update_failed", cancellationToken);
            Assert.Contains("VendorMigrationDb", message, StringComparison.Ordinal);
            Assert.False(await database.TableExistsAsync("VendorTotpAuthenticators", cancellationToken));
        }

        await using var upgraded = database.CreateHost(
            clock, string.Empty, runtime.ConnectionString, migrationConnection: database.ConnectionString);
        using var second = CreateTlsClient(upgraded);
        await WaitUntilSignInIsOpenAsync(second, cancellationToken);
        _ = await SignInWithTotpAsync(
            second, "limited.admin", UpgradePassword,
            VendorTotpAuthenticatorService.GenerateCodeForStep(secret, clock.GetUtcNow()), cancellationToken, "192.0.2.51");
    }

    [Fact]
    public async Task ConfirmModeAnswersAClear503InsteadOfARawSqlErrorWhenTotpNeedsTheMissingTable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var database = await TemporaryDatabase.CreateAsync(cancellationToken);
        var secret = await database.SeedAdministratorAsync(LastMigrationBeforeTotp, "confirm.admin", cancellationToken);
        var clock = new AdjustableClock(DateTimeOffset.UtcNow);
        await using var factory = database.CreateHost(clock, schemaMode: "Confirm");
        using var client = CreateTlsClient(factory);

        using var response = await PostTotpAsync(
            client, "confirm.admin", UpgradePassword,
            VendorTotpAuthenticatorService.GenerateCodeForStep(secret, clock.GetUtcNow()), cancellationToken, "192.0.2.61");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal("schema_update_required", body.RootElement.GetProperty("errorCode").GetString());
        Assert.False(await database.TableExistsAsync("VendorTotpAuthenticators", cancellationToken));
    }

    [Theory]
    [InlineData("Confirm")]
    [InlineData("Auto")]
    public async Task SignedInProfileReadAnswersAClear503WhenItNeedsTheMissingTable(string mode)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var database = await TemporaryDatabase.CreateAsync(cancellationToken);
        var secret = await database.SeedAdministratorAsync(null, "profile.admin", cancellationToken);
        var clock = new AdjustableClock(DateTimeOffset.UtcNow);
        await using var factory = database.CreateHost(clock, schemaMode: "Off");
        using var client = CreateTlsClient(factory);
        var session = await SignInWithTotpAsync(
            client, "profile.admin", UpgradePassword,
            VendorTotpAuthenticatorService.GenerateCodeForStep(secret, clock.GetUtcNow()), cancellationToken, "192.0.2.71");

        // This disposable database goes back to the older schema under a signed-in administrator.
        await using (var db = database.CreateContext())
        {
            await db.GetService<IMigrator>().MigrateAsync(LastMigrationBeforeTotp, cancellationToken);
        }

        // A host in an active mode that has not upgraded yet: in Auto the runtime login has no DDL rights.
        await using var runtime = await database.CreateReaderWriterLoginAsync(cancellationToken);
        await using var behind = database.CreateHost(clock, mode, runtime.ConnectionString);
        using var second = CreateTlsClient(behind);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        request.Headers.TryAddWithoutValidation("Cookie", session);
        using var response = await second.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        Assert.StartsWith("schema_", body.RootElement.GetProperty("errorCode").GetString(), StringComparison.Ordinal);
    }

    private static async Task<string> WaitForSignInRefusalAsync(
        HttpClient client, string expectedCode, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow.AddMinutes(1);
        while (true)
        {
            using var response = await ProbeSignInAsync(client, cancellationToken);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (body.RootElement.GetProperty("errorCode").GetString() == expectedCode)
            {
                return body.RootElement.GetProperty("userMessage").GetString()!;
            }

            Assert.True(DateTimeOffset.UtcNow < deadline, $"sign-in never reported {expectedCode}");
            await Task.Delay(TimeSpan.FromSeconds(7), cancellationToken);
        }
    }

    private static async Task<HttpResponseMessage> ProbeSignInAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var (csrf, cookie) = await GetAntiforgeryAsync(client, null, cancellationToken);
        using var probe = new HttpRequestMessage(HttpMethod.Post, "/api/auth/password")
        {
            Content = JsonContent.Create(new { userName = "nobody", password = "not-a-password" })
        };
        probe.Headers.Add("X-CSRF-TOKEN", csrf);
        probe.Headers.Add("X-Test-Client-Ip", "198.51.100.9");
        probe.Headers.TryAddWithoutValidation("Cookie", cookie);
        return await client.SendAsync(probe, cancellationToken);
    }

    private static HttpClient CreateTlsClient(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false
        });

    /// <summary>The Auto policy upgrades in the background; sign-in answers 503 until it has finished.</summary>
    private static async Task WaitUntilSignInIsOpenAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow.AddMinutes(2);
        while (true)
        {
            using var response = await ProbeSignInAsync(client, cancellationToken);
            if (response.StatusCode != HttpStatusCode.ServiceUnavailable)
            {
                return;
            }

            Assert.True(DateTimeOffset.UtcNow < deadline, "sign-in stayed unavailable for two minutes");
            await Task.Delay(TimeSpan.FromSeconds(7), cancellationToken);
        }
    }

    /// <summary>One uniquely named database per test, dropped when the test ends.</summary>
    private sealed class TemporaryDatabase : IAsyncDisposable
    {
        private readonly string _serverConnection;
        private readonly string _name;

        private TemporaryDatabase(string serverConnection, string name)
        {
            _serverConnection = serverConnection;
            _name = name;
            ConnectionString = new SqlConnectionStringBuilder(serverConnection) { InitialCatalog = name }.ConnectionString;
        }

        public string ConnectionString { get; }

        public static async Task<TemporaryDatabase> CreateAsync(CancellationToken cancellationToken)
        {
            var configured = Environment.GetEnvironmentVariable("FARANO_VENDOR_ConnectionStrings__VendorDb");
            if (string.IsNullOrWhiteSpace(configured))
            {
                const string reason = "FARANO_VENDOR_ConnectionStrings__VendorDb is not set; this test needs a real SQL Server.";
                Assert.False(
                    Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER") == "1", reason);
                Assert.Skip(reason);
            }

            var name = $"FaranouVendorTotpUpgrade_{Guid.NewGuid():N}";
            await CreateDatabaseAsync(configured, name, cancellationToken);
            return new TemporaryDatabase(configured, name);
        }

        public VendorDbContext CreateContext() => new(
            new DbContextOptionsBuilder<VendorDbContext>()
                .UseSqlServer(ConnectionString, sql => sql.MigrationsAssembly(typeof(VendorDbContext).Assembly.FullName))
                .Options);

        public WebApplicationFactory<Program> CreateHost(
            TimeProvider clock, string schemaMode, string? runtimeConnection = null, string? migrationConnection = null) =>
            new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(Environments.Development);
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:VendorDb"] = runtimeConnection ?? ConnectionString,
                        ["ConnectionStrings:VendorMigrationDb"] = migrationConnection,
                        ["SchemaUpdate:Mode"] = schemaMode
                    }));
                builder.ConfigureTestServices(services =>
                {
                    services.AddSingleton(clock);
                    services.AddSingleton<IStartupFilter, TestClientIpStartupFilter>();
                });
            });

        /// <summary>
        /// Migrates to <paramref name="targetMigration"/> (null = latest) and creates an administrator whose
        /// second factor is the legacy Identity AuthenticatorKey, as installations had before the TOTP table.
        /// Returns the shared secret.
        /// </summary>
        public async Task<string> SeedAdministratorAsync(
            string? targetMigration, string userName, CancellationToken cancellationToken)
        {
            await using (var db = CreateContext())
            {
                await db.GetService<IMigrator>().MigrateAsync(targetMigration, cancellationToken);
            }

            // Mode Off: seeding must not upgrade the database it is preparing.
            await using var host = CreateHost(TimeProvider.System, schemaMode: "Off");
            await using var scope = host.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
            var user = new VendorAdminUser
            {
                UserName = userName,
                Email = $"{userName}@faranou.example",
                EmailConfirmed = false,
                IsEnabled = true,
                MustChangePassword = false,
                CreatedAtUtc = DateTimeOffset.UtcNow
            };
            Assert.True((await users.CreateAsync(user, UpgradePassword)).Succeeded);
            Assert.True((await users.ResetAuthenticatorKeyAsync(user)).Succeeded);
            Assert.True((await users.SetTwoFactorEnabledAsync(user, true)).Succeeded);
            return (await users.GetAuthenticatorKeyAsync(user))!;
        }

        public async Task<bool> TableExistsAsync(string table, CancellationToken cancellationToken)
        {
            await using var connection = new SqlConnection(ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT OBJECT_ID(@name, N'U')";
            command.Parameters.AddWithValue("@name", $"dbo.{table}");
            return await command.ExecuteScalarAsync(cancellationToken) is int;
        }

        public async Task<IReadOnlyList<string>> AppliedMigrationsAsync(CancellationToken cancellationToken)
        {
            await using var db = CreateContext();
            return (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).ToArray();
        }

        public async Task<IReadOnlyList<string>> ColumnsAsync(string table, CancellationToken cancellationToken)
        {
            await using var connection = new SqlConnection(ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT name FROM sys.columns WHERE object_id = OBJECT_ID(@name, N'U')";
            command.Parameters.AddWithValue("@name", $"dbo.{table}");
            var columns = new List<string>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                columns.Add(reader.GetString(0));
            }

            return columns.Order(StringComparer.Ordinal).ToArray();
        }

        /// <summary>A least-privilege runtime login, as the Development setup tool creates it.</summary>
        public async Task<TemporaryLogin> CreateReaderWriterLoginAsync(CancellationToken cancellationToken)
        {
            var login = $"faranou_rt_{Guid.NewGuid():N}";
            var password = $"Rt!{Guid.NewGuid():N}aA1";
            // login/password are generated above, never input; DDL statements cannot take parameters.
            await ExecuteAsync(
                $"CREATE LOGIN [{login}] WITH PASSWORD = N'{password}'; CREATE USER [{login}] FOR LOGIN [{login}]; " +
                $"ALTER ROLE db_datareader ADD MEMBER [{login}]; ALTER ROLE db_datawriter ADD MEMBER [{login}];",
                cancellationToken);
            var connection = new SqlConnectionStringBuilder(ConnectionString)
            {
                IntegratedSecurity = false,
                UserID = login,
                Password = password
            }.ConnectionString;
            return new TemporaryLogin(this, login, connection);
        }

        private async Task ExecuteAsync(string sql, CancellationToken cancellationToken)
        {
            await using var connection = new SqlConnection(ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        public sealed class TemporaryLogin(TemporaryDatabase database, string name, string connectionString)
            : IAsyncDisposable
        {
            public string ConnectionString { get; } = connectionString;

            public async ValueTask DisposeAsync()
            {
                SqlConnection.ClearAllPools();
                await database.ExecuteAsync(
                    $"DROP USER [{name}]; USE [master]; DROP LOGIN [{name}];", CancellationToken.None);
            }
        }

        public async ValueTask DisposeAsync()
        {
            SqlConnection.ClearAllPools();
            await DropDatabaseAsync(_serverConnection, _name, CancellationToken.None);
        }
    }
}
