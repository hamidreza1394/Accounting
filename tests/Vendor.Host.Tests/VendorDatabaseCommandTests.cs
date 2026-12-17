using System.Text;
using Faranou.Vendor.Host.Schema;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>The official Vendor upgrade command on real throw-away SQL Server databases.</summary>
public sealed partial class VendorMultiAuthenticatorTests
{
    private const string BeforeTotpMigration = "20261201064250";

    private static async Task<(VendorDatabaseCommandOutcome Outcome, string Output)> RunDatabaseCommandAsync(
        TemporaryDatabase database, string[] args, string? runtimeConnection = null, string? migrationConnection = null)
    {
        await using var host = database.CreateHost(TimeProvider.System, "Off", runtimeConnection, migrationConnection);
        using var output = new StringWriter();
        var outcome = await VendorDatabaseCommand.RunAsync(
            host.Services, host.Services.GetRequiredService<IConfiguration>(), args, output, TestContext.Current.CancellationToken);
        return (outcome, output.ToString());
    }

    private static async Task MigrateVendorToAsync(TemporaryDatabase database, string prefix)
    {
        await using var db = database.CreateContext();
        var target = db.Database.GetMigrations().Single(id => id.StartsWith(prefix, StringComparison.Ordinal));
        await db.GetService<IMigrator>().MigrateAsync(target, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task UpgradeCommand_ReportsFirst_NeedsABackupDecision_ThenUpgradesAnOldVendorDatabase()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await TemporaryDatabase.CreateAsync(ct);
        await MigrateVendorToAsync(database, BeforeTotpMigration);

        var status = await RunDatabaseCommandAsync(database, ["database-status"]);
        var undecided = await RunDatabaseCommandAsync(database, ["upgrade-database"]);
        Assert.Equal(VendorDatabaseCommandOutcome.UpgradeRequired, status.Outcome);
        Assert.Contains("20261202160000_VendorTotpAuthenticators", status.Output);
        Assert.Equal(VendorDatabaseCommandOutcome.BackupRequired, undecided.Outcome);
        Assert.False(await database.TableExistsAsync("VendorTotpAuthenticators", ct));

        var upgraded = await RunDatabaseCommandAsync(database, ["upgrade-database", "--backup-confirmed"]);
        var again = await RunDatabaseCommandAsync(database, ["upgrade-database"]);

        Assert.True(upgraded.Outcome == VendorDatabaseCommandOutcome.Succeeded, upgraded.Output);
        Assert.True(await database.TableExistsAsync("VendorTotpAuthenticators", ct));
        Assert.True(again.Outcome == VendorDatabaseCommandOutcome.Succeeded, again.Output);
        await using var db = database.CreateContext();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(ct));
    }

    [Fact]
    public async Task UpgradeCommand_TakesNoBackup_WhenTheMigrationConnectionReachesAnotherDatabase()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await TemporaryDatabase.CreateAsync(ct);
        await using var other = await TemporaryDatabase.CreateAsync(ct);
        await MigrateVendorToAsync(database, BeforeTotpMigration);
        await MigrateVendorToAsync(other, BeforeTotpMigration);

        var result = await RunDatabaseCommandAsync(
            database, ["upgrade-database", "--backup-to=farano-must-not-exist.bak"], migrationConnection: other.ConnectionString);

        Assert.Equal(VendorDatabaseCommandOutcome.Refused, result.Outcome);
        Assert.DoesNotContain("Backup taken", result.Output);
        Assert.False(await database.TableExistsAsync("VendorTotpAuthenticators", ct));
        Assert.False(await other.TableExistsAsync("VendorTotpAuthenticators", ct));
    }

    [Fact]
    public async Task UpgradeCommand_RefusesADatabaseOtherThanTheExpectedOne()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await TemporaryDatabase.CreateAsync(ct);
        await MigrateVendorToAsync(database, BeforeTotpMigration);
        var server = new SqlConnectionStringBuilder(database.ConnectionString).DataSource;

        var result = await RunDatabaseCommandAsync(
            database, ["upgrade-database", "--backup-confirmed", $"--expect-server={server}", "--expect-database=SomeOtherDatabase"]);

        Assert.Equal(VendorDatabaseCommandOutcome.Refused, result.Outcome);
        Assert.False(await database.TableExistsAsync("VendorTotpAuthenticators", ct));
    }

    [Theory]
    [InlineData("database-status")]
    [InlineData("upgrade-database")]
    public async Task DatabaseCommands_ReportAMalformedConnectionString_InsteadOfCrashing(string command)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await TemporaryDatabase.CreateAsync(ct);
        const string malformed = "Server=x;Password=not-to-be-printed;Encrypt=TrueDatabase=y";

        var result = await RunDatabaseCommandAsync(database, [command], runtimeConnection: malformed);

        Assert.Equal(VendorDatabaseCommandOutcome.DatabaseUnavailable, result.Outcome);
        Assert.DoesNotContain("not-to-be-printed", result.Output);
    }

    [Fact]
    public async Task UpgradeCommand_InitialisesAnEmptyDatabaseOnlyWhenAsked_AndNeverAForeignOne()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await TemporaryDatabase.CreateAsync(ct);

        var unasked = await RunDatabaseCommandAsync(database, ["upgrade-database"]);
        Assert.Equal(VendorDatabaseCommandOutcome.Refused, unasked.Outcome);
        var installed = await RunDatabaseCommandAsync(database, ["upgrade-database", "--initialize-empty"]);
        Assert.True(installed.Outcome == VendorDatabaseCommandOutcome.Succeeded, installed.Output);
        Assert.True(await database.TableExistsAsync("VendorTotpAuthenticators", ct));

        await using var foreign = await TemporaryDatabase.CreateAsync(ct);
        await using (var connection = new SqlConnection(foreign.ConnectionString))
        {
            await connection.OpenAsync(ct);
            await using var command = new SqlCommand("CREATE TABLE dbo.SomebodyElse (Id int)", connection);
            await command.ExecuteNonQueryAsync(ct);
        }

        var refused = await RunDatabaseCommandAsync(foreign, ["upgrade-database", "--initialize-empty", "--backup-confirmed"]);
        Assert.Equal(VendorDatabaseCommandOutcome.Refused, refused.Outcome);
        Assert.False(await foreign.TableExistsAsync("VendorTotpAuthenticators", ct));
    }

    [Fact]
    public async Task UpgradeCommand_WithoutDdlRightsFails_AndSucceedsThroughTheMigrationConnection()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await TemporaryDatabase.CreateAsync(ct);
        await MigrateVendorToAsync(database, BeforeTotpMigration);
        await using var runtime = await database.CreateReaderWriterLoginAsync(ct);

        var refused = await RunDatabaseCommandAsync(database, ["upgrade-database", "--backup-confirmed"], runtime.ConnectionString);
        Assert.NotEqual(VendorDatabaseCommandOutcome.Succeeded, refused.Outcome);
        Assert.False(await database.TableExistsAsync("VendorTotpAuthenticators", ct));

        var upgraded = await RunDatabaseCommandAsync(database, ["upgrade-database", "--backup-confirmed"], runtime.ConnectionString, database.ConnectionString);

        Assert.True(upgraded.Outcome == VendorDatabaseCommandOutcome.Succeeded, upgraded.Output);
        Assert.DoesNotContain("Password", upgraded.Output, StringComparison.OrdinalIgnoreCase);
    }

    // Review finding: a database upgraded by a newer build has nothing "pending" for an older one.
    [Theory]
    [InlineData("database-status")]
    [InlineData("upgrade-database")]
    public async Task DatabaseCommands_RefuseADatabaseNewerThanThePackage(string command)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await TemporaryDatabase.CreateAsync(ct);
        var installed = await RunDatabaseCommandAsync(database, ["upgrade-database", "--initialize-empty"]);
        Assert.True(installed.Outcome == VendorDatabaseCommandOutcome.Succeeded, installed.Output);
        await using (var connection = new SqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync(ct);
            await using var insert = new SqlCommand(
                "INSERT dbo.__EFMigrationsHistory (MigrationId, ProductVersion) VALUES (N'99999999999999_FromANewerBuild', N'10.0.0')", connection);
            await insert.ExecuteNonQueryAsync(ct);
        }

        var result = await RunDatabaseCommandAsync(database, [command, "--backup-confirmed"]);

        Assert.True(result.Outcome == VendorDatabaseCommandOutcome.Refused, result.Output);
        Assert.Contains("99999999999999_FromANewerBuild", result.Output);
    }

    [Fact]
    public async Task FirstInstallWithASeparateMigrationLogin_SaysTheDatabaseMustAlreadyExist()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await TemporaryDatabase.CreateAsync(ct);
        var missing = new SqlConnectionStringBuilder(database.ConnectionString) { InitialCatalog = "FaranouVendorNeverCreated" }.ConnectionString;
        var migrator = new SqlConnectionStringBuilder(missing) { ApplicationName = "ddl-login-stand-in" }.ConnectionString;

        var result = await RunDatabaseCommandAsync(database, ["upgrade-database", "--initialize-empty"], missing, migrator);

        Assert.Equal(VendorDatabaseCommandOutcome.Refused, result.Outcome);
        Assert.Contains("must already exist", result.Output);
    }

    [Fact]
    public void VendorModel_HasNoChangeWithoutAMigration()
    {
        using var db = new Faranou.Vendor.Persistence.VendorDbContext(
            new DbContextOptionsBuilder<Faranou.Vendor.Persistence.VendorDbContext>()
                .UseSqlServer("Server=unused.invalid;Database=unused;User Id=u;Password=u",
                    sql => sql.MigrationsAssembly(typeof(Faranou.Vendor.Persistence.VendorDbContext).Assembly.FullName))
                .Options);

        Assert.False(db.Database.HasPendingModelChanges());
    }
}
