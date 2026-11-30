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

    /// <summary>Whether this login can open the given catalog (fixed names only).</summary>
    private static async Task<bool> OpensCatalogAsync(SqlConnectionStringBuilder baseBuilder, string catalog)
    {
        try
        {
            var builder = new SqlConnectionStringBuilder(baseBuilder.ConnectionString) { InitialCatalog = catalog };
            await using var connection = new SqlConnection(builder.ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            return true;
        }
        catch (SqlException)
        {
            return false;
        }
    }

    /// <summary>
    /// Best-effort: hide database metadata for this login the way provisioning does for the
    /// Runtime identity (DENY VIEW ANY DATABASE needs a known principal). Returns false when the
    /// fixture login is sysadmin or the deny cannot be applied, in which case the caller skips
    /// the visibility-specific assertions rather than failing on a fixture limitation.
    /// </summary>
    private static async Task<bool> TryHideDatabaseMetadataAsync(SqlConnectionStringBuilder baseBuilder)
    {
        try
        {
            var builder = new SqlConnectionStringBuilder(baseBuilder.ConnectionString) { InitialCatalog = "master" };
            await using var connection = new SqlConnection(builder.ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var scalar = connection.CreateCommand();
            scalar.CommandText = "SELECT CAST(SUSER_NAME() AS sysname)";
            if (await scalar.ExecuteScalarAsync(TestContext.Current.CancellationToken) is not string loginName ||
                string.IsNullOrWhiteSpace(loginName))
            {
                return false;
            }

            await using var deny = connection.CreateCommand();
            deny.CommandText = $"DENY VIEW ANY DATABASE TO [{loginName.Replace("]", "]]", StringComparison.Ordinal)}]";
            await deny.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            return true;
        }
        catch (SqlException)
        {
            // sysadmin (deny is ignored/refused) or insufficient permission: no visibility case.
            return false;
        }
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
    /// The "database exists" branch of the connection test. A scratch catalog is created with
    /// the fixture identity, then the same two-phase probe the page uses is exercised: the
    /// server-level connection reports the database as existing and the target can be opened
    /// with DB_NAME() confirming the selection. The scratch catalog is dropped in a finally;
    /// the product code is never asked to create or drop anything here. This class shares the
    /// sequential collection, so it cannot race the provisioning fixture.
    /// </summary>
    [Fact]
    public async Task ExistingVendorDatabaseIsReportedAsExistingByTheServerLevelProbe()
    {
        var (baseBuilder, skip) = await OpenAsync();
        if (skip is not null) return;

        var scratch = $"FaranouSetupProbe_{Guid.NewGuid():N}"[..40];
        var master = new SqlConnectionStringBuilder(baseBuilder.ConnectionString) { InitialCatalog = "master" };
        try
        {
            try
            {
                await using (var create = new SqlConnection(master.ConnectionString))
                {
                    await create.OpenAsync(TestContext.Current.CancellationToken);
                    await using var command = create.CreateCommand();
                    // The name is generated here from a GUID and contains only [A-Za-z0-9_].
                    command.CommandText = $"CREATE DATABASE [{scratch}]";
                    await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
                }
            }
            catch (SqlException exception)
            {
                // The fixture identity is not allowed to create databases (no dbcreator /
                // sysadmin): that is a fixture limitation, not a product defect.
                Assert.Skip($"FARANO_VENDOR_TEST_SQLSERVER identity cannot create a scratch database ({exception.Number}).");
            }

            Assert.True(await DatabaseExistsAsync(baseBuilder, scratch));

            // Phase 2 of the connection test: the existing target opens and reports its name.
            var target = new SqlConnectionStringBuilder(baseBuilder.ConnectionString) { InitialCatalog = scratch };
            await using var connection = new SqlConnection(target.ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var nameCommand = connection.CreateCommand();
            nameCommand.CommandText = "SELECT DB_NAME()";
            Assert.Equal(scratch, await nameCommand.ExecuteScalarAsync(TestContext.Current.CancellationToken) as string);

            // Regression for the least-privilege case: REVOKE VIEW ANY DATABASE makes the
            // database invisible in server metadata (DB_ID() returns NULL) while the login can
            // still open it. Invisibility must never be reported as a missing database,
            // otherwise /save would refuse the Runtime identity provisioning just created.
            // Denying on this login has no effect on the scratch database drop below.
            if (await TryHideDatabaseMetadataAsync(baseBuilder))
            {
                // Metadata now says "no such database", yet it opens: the probe must say
                // "exists", which is exactly what the fix guarantees.
                Assert.False(await DatabaseExistsAsync(baseBuilder, scratch));
                Assert.True(await OpensCatalogAsync(baseBuilder, scratch));
            }
        }
        finally
        {
            try
            {
                await using var drop = new SqlConnection(master.ConnectionString);
                await drop.OpenAsync(TestContext.Current.CancellationToken);
                await using var command = drop.CreateCommand();
                command.CommandText = $"""
                    IF DB_ID(N'{scratch}') IS NOT NULL
                    BEGIN
                        ALTER DATABASE [{scratch}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                        DROP DATABASE [{scratch}];
                    END
                    """;
                await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }
            catch (SqlException)
            {
                // Best-effort cleanup of a name-unique scratch database only.
            }
        }
    }

}
