using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// D-127: the two EF Core events that can quote a duplicate key value (<c>SaveChangesFailed</c>, <c>CommandError</c>)
/// are stopped at the source in Production and Staging and untouched elsewhere. These tests need no database; the
/// end-to-end proofs with a real SQL Server unique violation and a conflicting provider-specific logging rule are
/// <c>VendorLoggingPrivacyHostWiringTests</c> and
/// <c>VendorCustomerSetupHttpIntegrationTests.DuplicateIdentifierRacesKeepValuesOutOfEveryLogLevelInStagingEvenWithProviderSpecificRule</c>.
/// </summary>
public sealed class VendorLoggingPrivacyTests
{
    [Theory]
    [InlineData("Production", true)]
    [InlineData("Staging", true)]
    [InlineData("UAT", true)]
    [InlineData("PreProd", true)]
    [InlineData("Development", false)]
    [InlineData("Testing", false)]
    public void SuppressionFailsClosedExceptInDevelopmentAndTesting(string environmentName, bool expected) =>
        Assert.Equal(expected, VendorLoggingPrivacy.ShouldSuppressSensitiveEfLogging(new FakeEnvironment(environmentName)));

    [Fact]
    public void SuppressedEventsAreExactlyTheTwoSensitiveOnes() =>
        Assert.Equal(
            [CoreEventId.SaveChangesFailed, RelationalEventId.CommandError],
            VendorLoggingPrivacy.SuppressedEfEvents);

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void ProductionAndStagingIgnoreBothSensitiveEventsInTheDbContextOptions(string environmentName)
    {
        var warnings = BuildWarnings(environmentName);

        foreach (var eventId in VendorLoggingPrivacy.SuppressedEfEvents)
            Assert.Equal(WarningBehavior.Ignore, warnings.GetBehavior(eventId));
    }

    [Fact]
    public void ProductionKeepsOtherEfEventsEnabled()
    {
        var warnings = BuildWarnings("Production");

        // Neighbours of the two sensitive events (same categories) and an unrelated category stay at their defaults.
        foreach (var eventId in new[]
                 {
                     CoreEventId.SaveChangesStarting, CoreEventId.SaveChangesCompleted, CoreEventId.OptimisticConcurrencyException,
                     RelationalEventId.CommandExecuted, RelationalEventId.CommandExecuting, RelationalEventId.ConnectionError,
                     RelationalEventId.TransactionError
                 })
            Assert.NotEqual(WarningBehavior.Ignore, warnings.GetBehavior(eventId));
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public void OtherEnvironmentsKeepNormalEfEvents(string environmentName)
    {
        var warnings = BuildWarnings(environmentName);

        foreach (var eventId in VendorLoggingPrivacy.SuppressedEfEvents)
            Assert.NotEqual(WarningBehavior.Ignore, warnings.GetBehavior(eventId));
    }

    [Fact]
    public void SuppressionIsNotAFilterSoNoLoggingRuleCanReEnableIt()
    {
        // A logging rule is irrelevant: the behaviour lives in the DbContext options, not in the logging builder.
        var services = new ServiceCollection();
        services.AddLogging(logging =>
        {
            logging.SetMinimumLevel(LogLevel.Trace);
            logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Trace);
            logging.AddFilter<ProbeProvider>("Microsoft.EntityFrameworkCore", LogLevel.Trace);
        });
        AddPersistence(services, "Staging");

        using var provider = services.BuildServiceProvider();
        var warnings = provider.GetRequiredService<DbContextOptions<VendorDbContext>>()
            .FindExtension<CoreOptionsExtension>()!.WarningsConfiguration;
        foreach (var eventId in VendorLoggingPrivacy.SuppressedEfEvents)
            Assert.Equal(WarningBehavior.Ignore, warnings.GetBehavior(eventId));
    }

    private static WarningsConfiguration BuildWarnings(string environmentName)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        AddPersistence(services, environmentName);
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<DbContextOptions<VendorDbContext>>()
            .FindExtension<CoreOptionsExtension>()!.WarningsConfiguration;
    }

    private static void AddPersistence(IServiceCollection services, string environmentName)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:VendorDb"] =
                    "Server=localhost;Database=VendorLoggingPrivacyOptions;User Id=invalid;Password=invalid;TrustServerCertificate=True"
            })
            .Build();
        // Same order as Program.cs: the privacy wiring is applied from the host environment, persistence is added after.
        VendorLoggingPrivacy.ConfigureSensitiveEfLogging(services, new FakeEnvironment(environmentName));
        services.AddVendorPersistence(configuration);
    }

    private sealed class ProbeProvider : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => throw new NotSupportedException();

        public void Dispose()
        {
        }
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "Vendor.Host.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
