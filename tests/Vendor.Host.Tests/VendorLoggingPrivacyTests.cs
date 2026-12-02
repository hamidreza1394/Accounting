using System.Collections.Concurrent;
using Faranou.Vendor.Host.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// D-127: the EF Core categories that can quote a duplicate key value are silent in Production at every level and
/// untouched elsewhere. These tests need no database; the end-to-end proof with a real SQL Server unique violation is
/// <c>VendorCustomerSetupHttpIntegrationTests.DuplicateIdentifierRacesKeepValuesOutOfEveryLogLevelInProduction</c>.
/// </summary>
public sealed class VendorLoggingPrivacyTests
{
    private const string Sentinel = "duplicate key value is (0084575948)";

    [Theory]
    [InlineData("Production", true)]
    [InlineData("Development", false)]
    [InlineData("Testing", false)]
    [InlineData("Staging", false)]
    public void SuppressionAppliesOnlyToProduction(string environmentName, bool expected) =>
        Assert.Equal(expected, VendorLoggingPrivacy.ShouldSuppressSensitiveEfLogging(new FakeEnvironment(environmentName)));

    [Theory]
    [InlineData(LogLevel.Trace)]
    [InlineData(LogLevel.Debug)]
    [InlineData(LogLevel.Information)]
    [InlineData(LogLevel.Warning)]
    [InlineData(LogLevel.Error)]
    [InlineData(LogLevel.Critical)]
    public void ProductionSilencesBothSensitiveEfCategoriesAtEveryLevel(LogLevel level)
    {
        var provider = new CapturingProvider();
        using var services = Build("Production", provider);
        var factory = services.GetRequiredService<ILoggerFactory>();

        foreach (var category in VendorLoggingPrivacy.SuppressedEfCategories)
            factory.CreateLogger(category).Log(level, new InvalidOperationException(Sentinel), "{Message}", Sentinel);

        Assert.Empty(provider.Entries);
    }

    [Fact]
    public void ProductionKeepsOtherEfAndApplicationCategories()
    {
        var provider = new CapturingProvider();
        using var services = Build("Production", provider);
        var factory = services.GetRequiredService<ILoggerFactory>();

        factory.CreateLogger("Microsoft.EntityFrameworkCore.Database.Transaction").LogError("tx failed");
        factory.CreateLogger("Microsoft.EntityFrameworkCore.Infrastructure").LogError("infra failed");
        factory.CreateLogger("Faranou.Vendor.Host.Authorization.VendorBusinessEndpoints").LogInformation("handled");

        Assert.Equal(3, provider.Entries.Length);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public void NonProductionEnvironmentsKeepNormalEfLogging(string environmentName)
    {
        var provider = new CapturingProvider();
        using var services = Build(environmentName, provider);
        var factory = services.GetRequiredService<ILoggerFactory>();

        foreach (var category in VendorLoggingPrivacy.SuppressedEfCategories)
            factory.CreateLogger(category).LogError(new InvalidOperationException(Sentinel), "failed");

        Assert.Equal(VendorLoggingPrivacy.SuppressedEfCategories.Count, provider.Entries.Length);
    }

    private static ServiceProvider Build(string environmentName, CapturingProvider provider)
    {
        var services = new ServiceCollection();
        services.AddLogging(logging =>
        {
            logging.SetMinimumLevel(LogLevel.Trace);
            logging.AddProvider(provider);
            VendorLoggingPrivacy.ConfigureSensitiveEfLogging(logging, new FakeEnvironment(environmentName));
        });
        return services.BuildServiceProvider();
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

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "Vendor.Host.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
