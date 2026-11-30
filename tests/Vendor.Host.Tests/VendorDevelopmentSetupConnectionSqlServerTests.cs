using Microsoft.Data.SqlClient;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Real SQL Server regression tests for the setup connection test ("آزمون اتصال").
/// These reproduce the exact field failure: a correct server and correct credentials but a
/// Vendor database that does not exist yet. The old implementation connected to the target
/// database directly; SQL Server answered error 4060 ("Cannot open database requested by the
/// login") and the page reported "database unavailable", which read as a credentials or
/// server problem. The connection test must prove server reachability against the server
/// catalog and report a missing database as a normal pre-provisioning state.
/// Runs only when FARANO_VENDOR_TEST_SQLSERVER points at a disposable local SQL Server; if
/// FARANO_REQUIRE_VENDOR_SQLSERVER=1 the absence of a server fails instead of skipping.
/// </summary>
[Collection("VendorDevelopmentDatabaseSequential")]
public sealed class VendorDevelopmentSetupConnectionSqlServerTests
{
    private static async Task<(SqlConnectionStringBuilder Base, string? Skip)> OpenAsync()
    {
        var baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
        if (string.IsNullOrWhiteSpace(baseConnection))
        {
            const string message = "Set FARANO_VENDOR_TEST_SQLSERVER to a disposable local SQL Server.";
            if (Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER") == "1")
            {
                Assert.Fail(message);
            }

            Assert.Skip(message);
            return (null!, message);
        }

        // The CI value names a test catalog that the ephemeral server never creates, so the
        // base builder carries authentication only: every probe below chooses its own catalog,
        // exactly like the existing provisioning fixture does.
        var builder = new SqlConnectionStringBuilder(baseConnection)
        {
            ConnectTimeout = 15,
            Pooling = false
        };
        return (builder, null);
    }

    private static async Task<bool> DatabaseExistsAsync(SqlConnectionStringBuilder baseBuilder, string name)
    {
        var master = new SqlConnectionStringBuilder(baseBuilder.ConnectionString) { InitialCatalog = "master" };
        await using var connection = new SqlConnection(master.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sys.databases WHERE name = @name";
        command.Parameters.Add(new SqlParameter("@name", System.Data.SqlDbType.NVarChar, 128) { Value = name });
        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken) is int count && count > 0;
    }

    /// <summary>
    /// Reproduces the reported bug: the database is absent, so the direct-to-database
    /// connection fails with SQL error 4060 while the server-level connection succeeds.
    /// </summary>
    [Fact]
    public async Task DirectDatabaseConnectionFailsWith4060WhileTheServerLevelConnectionSucceeds()
    {
        var (baseBuilder, skip) = await OpenAsync();
        if (skip is not null) return;

        var missingDatabase = $"FaranouSetupMissing_{Guid.NewGuid():N}"[..40];
        Assert.False(await DatabaseExistsAsync(baseBuilder, missingDatabase));

        // The old code path, kept here as the executable proof of the root cause.
        var direct = new SqlConnectionStringBuilder(baseBuilder.ConnectionString) { InitialCatalog = missingDatabase };
        var directError = await Assert.ThrowsAsync<SqlException>(async () =>
        {
            await using var connection = new SqlConnection(direct.ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
        });
        Assert.Equal(4060, directError.Number);
        Assert.Equal("DatabaseNotAccessible", VendorDevelopmentDatabaseProvisioning.ClassifySqlError(directError).Code);

        // The new code path: the same identity, server-level, sees a healthy server and a
        // database that simply has not been created yet. This mirrors
        // VendorDevelopmentDatabaseSetup.BuildServerConnectionString, which always targets the
        // server catalog instead of the not-yet-created Vendor database.
        var serverLevel = new SqlConnectionStringBuilder(baseBuilder.ConnectionString) { InitialCatalog = "master" };
        await using (var connection = new SqlConnection(serverLevel.ConnectionString))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT DB_ID(@name)";
            command.Parameters.Add(new SqlParameter("@name", System.Data.SqlDbType.NVarChar, 128) { Value = missingDatabase });
            var databaseId = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
            Assert.True(databaseId is null or DBNull);
        }
    }

    [Fact]
    public async Task InvalidSqlPasswordClassifiesAsAuthenticationFailureNotAsUnavailableDatabase()
    {
        var (baseBuilder, skip) = await OpenAsync();
        if (skip is not null) return;
        if (string.IsNullOrWhiteSpace(baseBuilder.UserID))
        {
            // Windows-authenticated test server: a wrong password cannot be exercised.
            Assert.Skip("FARANO_VENDOR_TEST_SQLSERVER uses Windows authentication.");
        }

        var wrong = new SqlConnectionStringBuilder(baseBuilder.ConnectionString)
        {
            Password = $"{baseBuilder.Password}-definitely-wrong",
            InitialCatalog = "master"
        };
        var error = await Assert.ThrowsAsync<SqlException>(async () =>
        {
            await using var connection = new SqlConnection(wrong.ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
        });
        Assert.Equal(18456, error.Number);
        Assert.Equal("AuthenticationFailed", VendorDevelopmentDatabaseProvisioning.ClassifySqlError(error).Code);
    }

    /// <summary>
    /// The "database exists" branch of the connection test: a catalog the fixture login can
    /// actually open is reported as existing, so the page knows it can go straight to the
    /// inspection/provisioning steps instead of creating the database again.
    /// </summary>
    [Fact]
    public async Task ExistingVendorDatabaseIsReportedAsExistingByTheServerLevelProbe()
    {
        var (baseBuilder, skip) = await OpenAsync();
        if (skip is not null) return;

        var existing = await OpenExistingCatalogAsync(baseBuilder);
        if (existing is null) return;

        Assert.True(await DatabaseExistsAsync(baseBuilder, existing));
        var master = new SqlConnectionStringBuilder(baseBuilder.ConnectionString) { InitialCatalog = "master" };
        await using var connection = new SqlConnection(master.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT DB_ID(@name)";
        command.Parameters.Add(new SqlParameter("@name", System.Data.SqlDbType.NVarChar, 128) { Value = existing });
        Assert.True(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken) is int);
    }

    /// <summary>
    /// Finds a catalog this login can open on the test server, using only the fixed catalog
    /// names SQL Server itself provides (never user-supplied input). Returns null when the
    /// fixture login is not mapped into any of them, in which case the caller skips instead
    /// of failing: that is a fixture limitation, not a product defect.
    /// </summary>
    private static async Task<string?> OpenExistingCatalogAsync(SqlConnectionStringBuilder baseBuilder)
    {
        foreach (var candidate in new[] { "master", "tempdb" })
        {
            try
            {
                var builder = new SqlConnectionStringBuilder(baseBuilder.ConnectionString) { InitialCatalog = candidate };
                await using var connection = new SqlConnection(builder.ConnectionString);
                await connection.OpenAsync(TestContext.Current.CancellationToken);
                return candidate;
            }
            catch (SqlException)
            {
                // Try the next fixed catalog.
            }
        }

        Assert.Skip("FARANO_VENDOR_TEST_SQLSERVER login is not mapped into a server catalog.");
        return null;
    }
}
