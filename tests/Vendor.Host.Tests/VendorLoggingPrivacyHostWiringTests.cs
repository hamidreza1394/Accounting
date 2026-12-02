using System.Collections.Concurrent;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

[assembly: HostingStartup(typeof(Faranou.Vendor.Host.Tests.VendorLoggingPrivacyHostWiringTests.ProductionCheckpointStoreHostingStartup))]

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Proves the real <c>Program.cs</c> wiring of <see cref="VendorLoggingPrivacy"/>: the whole Vendor host is booted
/// in each environment and the logging pipeline it built is exercised. D-127: a SQL Server unique-violation message
/// quotes the duplicate key value, so in Production and Staging EF Core must never emit the two events that carry it,
/// even when a provider-specific logging rule asks for Trace. Development keeps the normal behavior.
/// </summary>
public sealed class VendorLoggingPrivacyHostWiringTests
{
    private const string NationalCode = "0084575948";
    private const string OtherNationalCode = "0084575949";

    [Theory]
    [InlineData("Production", true)]
    [InlineData("Staging", true)]
    [InlineData("Development", false)]
    public async Task HostBuiltByProgramNeverEmitsSensitiveEfEventsInProductionAndStaging(string environmentName, bool suppressed)
    {
        var ct = TestContext.Current.CancellationToken;
        var baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
        if (string.IsNullOrWhiteSpace(baseConnection))
        {
            if (string.Equals(Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER"), "1", StringComparison.Ordinal))
                Assert.Fail("CI requires FARANO_VENDOR_TEST_SQLSERVER for the Vendor logging wiring test.");
            Assert.Skip("A disposable SQL Server connection is required for the Vendor logging wiring test.");
            return;
        }

        var databaseName = "FaranouVendorLogWiring_" + Guid.NewGuid().ToString("N");
        var connection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        var keysDirectory = Path.Combine(Path.GetTempPath(), "faranou-vendor-log-wiring-" + Guid.NewGuid().ToString("N"));
        await ExecuteAsync(baseConnection, $"CREATE DATABASE [{databaseName}]", ct);
        try
        {
            // Production start-up verifies the audit chain, so the schema must exist first.
            await using (var migrationHost = new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
                webHost.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                    new Dictionary<string, string?> { ["ConnectionStrings:VendorDb"] = connection }))))
            {
                await using var scope = migrationHost.Services.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<VendorDbContext>().Database.MigrateAsync(ct);
            }

            var logs = new CapturingProvider();
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
            {
                webHost.UseEnvironment(environmentName);
                // UseSetting is visible to Program.cs while it builds; Production start-up guards (not under test
                // here) read these values before ConfigureAppConfiguration would be applied.
                webHost.UseSetting("ConnectionStrings:VendorDb", connection);
                // The FARANO_VENDOR_ environment variables CI sets are added by Program.cs after UseSetting and would
                // win; this source is applied last, so the test never touches a shared database.
                webHost.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                    new Dictionary<string, string?> { ["ConnectionStrings:VendorDb"] = connection }));
                webHost.UseSetting("DataProtection:KeysDirectory", keysDirectory);
                webHost.UseSetting("AllowedHosts", "localhost");
                webHost.UseSetting("IdentityPasskeys:ServerDomain", "localhost");
                // Only this host opts in: the hosting startup registers the fake store before Program.cs's
                // Production audit-checkpoint guard counts registrations (no real provider exists in the repo).
                webHost.UseSetting(WebHostDefaults.HostingStartupAssembliesKey,
                    typeof(VendorLoggingPrivacyHostWiringTests).Assembly.GetName().Name);
                webHost.ConfigureTestServices(services =>
                {
                    services.AddLogging(logging =>
                    {
                        logging.SetMinimumLevel(LogLevel.Trace);
                        logging.AddProvider(logs);
                        // Hostile configuration: a provider-specific rule outranks any category rule without a provider.
                        logging.AddFilter<CapturingProvider>("Microsoft.EntityFrameworkCore", LogLevel.Trace);
                    });
                });
            });

            // Two real unique violations on the host's own VendorDbContext (resolving it boots the real host and
            // therefore Program.cs). SQL Server quotes the duplicate NationalCode in both error texts:
            //  1. a SaveChanges insert -> EF Core would log SaveChangesFailed;
            //  2. a raw UPDATE whose command itself fails -> EF Core would log CommandError.
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                db.Customers.Add(NewCustomer("PRIV-0001", NationalCode));
                db.Customers.Add(NewCustomer("PRIV-0002", OtherNationalCode));
                await db.SaveChangesAsync(ct);
                db.Customers.Add(NewCustomer("PRIV-0003", NationalCode));
                var saveFailure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(ct));
                // Sanity: the database really did quote the value, so the assertions below can fail.
                Assert.Contains(NationalCode, saveFailure.InnerException!.Message, StringComparison.Ordinal);
            }

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var commandFailure = await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlAsync(
                    $"UPDATE [VendorCustomers] SET [NationalCode] = {NationalCode} WHERE [CustomerNumber] = {"PRIV-0002"}", ct));
                Assert.Contains(NationalCode, commandFailure.Message, StringComparison.Ordinal);
            }

            var entries = logs.Entries;
            Assert.Equal(!suppressed, entries.Any(entry => entry.Contains(".SaveChangesFailed|", StringComparison.Ordinal)));
            Assert.Equal(!suppressed, entries.Any(entry => entry.Contains(".CommandError|", StringComparison.Ordinal)));
            Assert.Equal(!suppressed, entries.Any(entry => entry.Contains(NationalCode, StringComparison.Ordinal)));

            // The reduction is narrow: other EF Core entries (the successful and the failed commands' executing
            // entries, same category) are still written in every environment.
            Assert.Contains(entries, entry => entry.Contains(".CommandExecuted|", StringComparison.Ordinal));
            Assert.Contains(entries, entry => entry.StartsWith("Microsoft.EntityFrameworkCore.Database.Command|", StringComparison.Ordinal));
        }
        finally
        {
            await ExecuteAsync(baseConnection,
                $"IF DB_ID(N'{databaseName}') IS NOT NULL BEGIN ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}]; END",
                CancellationToken.None);
            if (Directory.Exists(keysDirectory)) Directory.Delete(keysDirectory, recursive: true);
        }
    }

    private static VendorCustomer NewCustomer(string number, string nationalCode)
    {
        var now = DateTimeOffset.UtcNow;
        return new VendorCustomer
        {
            Id = Guid.NewGuid(), CustomerNumber = number, LegalName = number, DisplayName = number,
            CustomerType = "Individual", NationalCode = nationalCode, Status = "Active", CreatedAtUtc = now, UpdatedAtUtc = now
        };
    }

    private static async Task ExecuteAsync(string connectionString, string sql, CancellationToken ct)
    {
        var admin = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" }.ConnectionString;
        await using var connection = new SqlConnection(admin);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Activated per host through the hosting-startup setting; inert for every other test host.</summary>
    public sealed class ProductionCheckpointStoreHostingStartup : IHostingStartup
    {
        public void Configure(IWebHostBuilder builder) =>
            builder.ConfigureServices(services =>
                services.AddSingleton<IProductionVendorAuditCheckpointStore, InMemoryProductionStore>());
    }

    private sealed class InMemoryProductionStore : IProductionVendorAuditCheckpointStore
    {
        private readonly List<VendorAuditCheckpoint> _history = [];

        public Task<VendorAuditCheckpoint?> ReadLatestAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_history.LastOrDefault());

        public Task AppendAsync(VendorAuditCheckpoint checkpoint, CancellationToken cancellationToken = default)
        {
            _history.Add(checkpoint);
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _entries = new();

        public string[] Entries => _entries.ToArray();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, _entries);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(string category, ConcurrentQueue<string> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) =>
                entries.Enqueue($"{category}|{logLevel}|{eventId.Name}|{formatter(state, exception)}|{exception}");
        }
    }
}
