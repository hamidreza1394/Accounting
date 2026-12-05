using Faranou.Modules.Trade.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Template.Tests;

/// <summary>
/// An entity change without its migration must not be releasable: every <see cref="DbContext"/> shipped in the
/// customer package is checked against its snapshot. No database connection is opened.
/// </summary>
public sealed class PendingModelChangesTests
{
	private const string Unused = "Server=unused.invalid;Database=unused;Integrated Security=false;User Id=u;Password=u";

	private static Data.DatabaseContext Core() =>
		new(new DbContextOptionsBuilder<Data.DatabaseContext>()
			.UseSqlServer(Unused, sql => sql.MigrationsAssembly(typeof(Data.DatabaseContext).Assembly.FullName))
			.Options);

	private static TradeDbContext Trade()
	{
		var options = new DbContextOptionsBuilder<TradeDbContext>();
		TradeDbContextOptionsConfiguration.ConfigureSqlServer(options, Unused);
		return new TradeDbContext(options.Options);
	}

	[Fact]
	public void Core_HasNoModelChangeWithoutAMigration()
	{
		using var context = Core();
		Assert.False(context.Database.HasPendingModelChanges());
	}

	[Fact]
	public void Trade_HasNoModelChangeWithoutAMigration()
	{
		using var context = Trade();
		Assert.False(context.Database.HasPendingModelChanges());
	}

	/// <summary>A new context must be added to the upgrade command and to these checks.</summary>
	[Fact]
	public void EveryShippedDbContext_IsCoveredByTheUpgradeAndTheseChecks()
	{
		var contexts = new[]
			{
				typeof(global::Program).Assembly,
				typeof(Data.DatabaseContext).Assembly,
				typeof(TradeDbContext).Assembly,
			}
			.SelectMany(assembly => assembly.GetTypes())
			.Where(type => !type.IsAbstract && typeof(DbContext).IsAssignableFrom(type))
			.Select(type => type.Name)
			.Order(StringComparer.Ordinal);

		Assert.Equal(["DatabaseContext", "TradeDbContext"], contexts);
	}
}
