using System.Collections.Concurrent;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Faranou.Vendor.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

[assembly: HostingStartup(typeof(Faranou.Vendor.Host.Tests.VendorLoggingPrivacyHostWiringTests.ProductionCheckpointStoreHostingStartup))]

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Proves the real <c>Program.cs</c> wiring of <see cref="VendorLoggingPrivacy"/>: the whole Vendor host is booted
/// in each environment and the logging pipeline it built is exercised. D-127: a SQL Server unique-violation message
/// quotes the duplicate key value, so in Production the two EF Core categories that carry it must be silent.
/// </summary>
public sealed class VendorLoggingPrivacyHostWiringTests
{
    private const string Sentinel = "SENTINEL-NATIONAL-CODE-0084575948";

    [Theory]
    [InlineData("Production", true)]
    [InlineData("Staging", false)]
    [InlineData("Development", false)]
    public async Task HostBuiltByProgramSilencesSensitiveEfCategoriesOnlyInProduction(string environmentName, bool suppressed)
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
                webHost.UseSetting("ConnectionStrings:VendorDb", connection)))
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
                webHost.UseSetting("DataProtection:KeysDirectory", keysDirectory);
                webHost.UseSetting("AllowedHosts", "localhost");
                webHost.UseSetting("IdentityPasskeys:ServerDomain", "localhost");
                // Only this host opts in: the hosting startup registers the fake store before Program.cs's
                // Production audit-checkpoint guard counts registrations (no real provider exists in the repo).
                webHost.UseSetting(WebHostDefaults.HostingStartupAssembliesKey,
                    typeof(VendorLoggingPrivacyHostWiringTests).Assembly.GetName().Name);
                webHost.ConfigureTestServices(services =>
                {
                    services.AddLogging(logging => logging.AddProvider(logs));
                });
            });

            // Resolving the logger factory boots the real host and therefore runs Program.cs.
            var loggerFactory = factory.Services.GetRequiredService<ILoggerFactory>();
            foreach (var category in VendorLoggingPrivacy.SuppressedEfCategories)
                loggerFactory.CreateLogger(category).LogError(new InvalidOperationException(Sentinel), "{Value}", Sentinel);
            loggerFactory.CreateLogger("Microsoft.EntityFrameworkCore.Infrastructure").LogError("{Value}", Sentinel);

            var sentinelEntries = logs.Entries.Where(entry => entry.Contains(Sentinel, StringComparison.Ordinal)).ToArray();
            foreach (var category in VendorLoggingPrivacy.SuppressedEfCategories)
            {
                var seen = sentinelEntries.Any(entry => entry.StartsWith(category + "|", StringComparison.Ordinal));
                Assert.Equal(!suppressed, seen);
            }

            // The filter is narrow: an unrelated EF category is still logged in every environment.
            Assert.Contains(sentinelEntries, entry =>
                entry.StartsWith("Microsoft.EntityFrameworkCore.Infrastructure|", StringComparison.Ordinal));
        }
        finally
        {
            await ExecuteAsync(baseConnection,
                $"IF DB_ID(N'{databaseName}') IS NOT NULL BEGIN ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}]; END",
                CancellationToken.None);
            if (Directory.Exists(keysDirectory)) Directory.Delete(keysDirectory, recursive: true);
        }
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
                entries.Enqueue($"{category}|{logLevel}|{formatter(state, exception)}|{exception}");
        }
    }
}
