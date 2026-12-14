using Infrastructure.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Template.Tests;

public sealed class DevelopmentStartupUpgradeTests
{
	[Theory]
	[InlineData("Development", "true", "true", true, true)]
	[InlineData("Development", "true", "false", true, false)]
	[InlineData("Development", "true", null, true, false)]
	[InlineData("Development", "false", "true", false, false)]
	[InlineData("Production", "true", "true", false, false)]
	[InlineData("Staging", "true", "true", false, false)]
	public void Startup_upgrade_and_trade_flag_only_apply_in_Development(
		string environmentName, string? applyMigrations, string? applyTrade, bool expectedEnabled, bool expectedTrade)
	{
		var values = new Dictionary<string, string?>
		{
			[DevelopmentStartupUpgrade.ApplyMigrationsKey] = applyMigrations,
			[DevelopmentStartupUpgrade.ApplyTradeMigrationsKey] = applyTrade,
		};
		var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
		var environment = new FakeEnvironment(environmentName);

		Assert.Equal(expectedEnabled, DevelopmentStartupUpgrade.IsEnabled(configuration, environment));
		var args = DevelopmentStartupUpgrade.BuildArguments(configuration, environment);
		Assert.Contains(CustomerDatabaseCommand.UpgradeArgument, args);
		Assert.Equal(expectedTrade, args.Contains("--include-trade"));
	}

	private sealed class FakeEnvironment(string name) : IHostEnvironment
	{
		public string EnvironmentName { get; set; } = name;
		public string ApplicationName { get; set; } = "Test";
		public string ContentRootPath { get; set; } = "/";
		public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
	}
}
