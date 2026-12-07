using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Infrastructure.Hosting;

/// <summary>
/// Decides whether the Development startup upgrade runs and which arguments it passes to
/// <see cref="CustomerDatabaseCommand" />. It never applies outside Development (D-136).
/// </summary>
public static class DevelopmentStartupUpgrade
{
	public const string ApplyMigrationsKey = "Database:ApplyMigrations";
	public const string ApplyTradeMigrationsKey = "Database:ApplyTradeMigrations";

	public static bool IsEnabled(IConfiguration configuration, IHostEnvironment environment) =>
		environment.IsDevelopment() && IsTrue(configuration[ApplyMigrationsKey]);

	/// <summary>The Trade schema is created and upgraded with the Core only when explicitly opted in.</summary>
	public static string[] BuildArguments(IConfiguration configuration, IHostEnvironment environment)
	{
		var includeTrade = environment.IsDevelopment() && IsTrue(configuration[ApplyTradeMigrationsKey]);
		return includeTrade
			? [CustomerDatabaseCommand.UpgradeArgument, "--backup-confirmed", "--include-trade"]
			: [CustomerDatabaseCommand.UpgradeArgument, "--backup-confirmed"];
	}

	private static bool IsTrue(string? value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
}
