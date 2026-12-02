using Faranou.Vendor.Host.Schema;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// D-129 P1 on a real SQL Server: the database whose state is checked must be the database whose schema is
/// changed. A migration connection that reaches another database must never run DDL there, and the identity
/// query itself (server, database, service-broker guid) must work for a normal login.
/// </summary>
public sealed class VendorSchemaMigrationTargetSqlServerTests
{
    // The migration that precedes the newest one of this build: a database stopped here is "only behind".
    // Derived from the compiled model so adding a migration later does not silently break these tests.
    private static string PreviousMigration { get; } = PreviousMigrationOfThisBuild();

    private static string PreviousMigrationOfThisBuild()
    {
        using var db = new VendorDbContext(new DbContextOptionsBuilder<VendorDbContext>()
            .UseSqlServer("Server=unused;Database=unused;Trusted_Connection=True;TrustServerCertificate=True")
            .Options);
        var migrations = db.Database.GetMigrations().ToArray();
        return migrations[^2];
    }

    [Fact]
    public async Task Identity_IsStableForOneDatabaseAndDiffersBetweenDatabases()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var nameA = NewName();
        var nameB = NewName();
        await CreateDatabaseAsync(baseConnection, nameA, ct);
        await CreateDatabaseAsync(baseConnection, nameB, ct);
        try
        {
            await using var first = Context(baseConnection, nameA);
            await using var second = Context(baseConnection, nameA, "different-app-name");
            await using var other = Context(baseConnection, nameB);

            var a1 = await EfVendorMigrationTarget.ReadIdentityAsync(first, ct);
            var a2 = await EfVendorMigrationTarget.ReadIdentityAsync(second, ct);
            var b = await EfVendorMigrationTarget.ReadIdentityAsync(other, ct);

            Assert.NotNull(a1);
            Assert.True(a1.IsProven);
            Assert.Equal(nameA, a1.DatabaseName);
            // A different connection string text (here only the application name) still reaches the same database.
            Assert.Equal(a1, a2);
            Assert.NotNull(b);
            Assert.NotEqual(a1, b);
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, nameA);
            await DropDatabaseAsync(baseConnection, nameB);
        }
    }

    [Fact]
    public async Task Apply_MigrationConnectionPointsAtAnotherDatabase_ChangesNothingThere()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var vendorName = NewName();
        var elsewhereName = NewName();
        await CreateDatabaseAsync(baseConnection, vendorName, ct);
        await CreateDatabaseAsync(baseConnection, elsewhereName, ct);
        try
        {
            await using (var vendor = Context(baseConnection, vendorName))
            {
                // The runtime database is a proven Vendor database that is only one migration behind.
                await vendor.GetService<IMigrator>().MigrateAsync(PreviousMigration, ct);
            }

            using var service = Service(
                runtimeConnection: Connection(baseConnection, vendorName),
                migrationConnection: Connection(baseConnection, elsewhereName));

            var status = await service.GetStatusAsync(allowCached: false, ct);
            Assert.Equal(VendorSchemaState.UpdateRequired, status.State);

            var result = await service.ApplyAsync("test", null, ct);

            Assert.Equal(VendorSchemaApplyOutcome.Refused, result.Outcome);
            Assert.Equal("migration_target_mismatch", result.ErrorCode);
            Assert.Equal(0, await CountTablesAsync(baseConnection, elsewhereName, ct));
            await using var after = Context(baseConnection, vendorName);
            Assert.Equal(PreviousMigration, (await after.Database.GetAppliedMigrationsAsync(ct)).Last());
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, vendorName);
            await DropDatabaseAsync(baseConnection, elsewhereName);
        }
    }

    [Fact]
    public async Task Apply_SeparateConnectionToTheSameDatabase_Applies()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var name = NewName();
        await CreateDatabaseAsync(baseConnection, name, ct);
        try
        {
            await using (var vendor = Context(baseConnection, name))
            {
                await vendor.GetService<IMigrator>().MigrateAsync(PreviousMigration, ct);
            }

            // Different connection string text (the DDL login normally differs); same database.
            using var service = Service(
                runtimeConnection: Connection(baseConnection, name),
                migrationConnection: Connection(baseConnection, name, "ddl-login-stand-in"));

            var result = await service.ApplyAsync("test", null, ct);

            Assert.Equal(VendorSchemaApplyOutcome.Applied, result.Outcome);
            Assert.True(result.AuditRecorded);
            var after = await service.GetStatusAsync(allowCached: false, ct);
            Assert.Equal(VendorSchemaState.UpToDate, after.State);
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, name);
        }
    }

    [Fact]
    public async Task Apply_EmptyDatabase_IsNeverMigrated()
    {
        if (!TryGetBaseConnection(out var baseConnection)) return;
        var ct = TestContext.Current.CancellationToken;
        var name = NewName();
        await CreateDatabaseAsync(baseConnection, name, ct);
        try
        {
            using var service = Service(runtimeConnection: Connection(baseConnection, name), migrationConnection: null);

            var status = await service.GetStatusAsync(allowCached: false, ct);
            var result = await service.ApplyAsync("test", null, ct);

            Assert.Equal(VendorSchemaState.Unsafe, status.State);
            Assert.Equal(VendorSchemaApplyOutcome.Refused, result.Outcome);
            Assert.Equal("database_not_proven_vendor", result.ErrorCode);
            Assert.Equal(0, await CountTablesAsync(baseConnection, name, ct));
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, name);
        }
    }

    private static bool TryGetBaseConnection(out string baseConnection)
    {
        baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER") ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(baseConnection)) return true;

        if (string.Equals(Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER"), "1", StringComparison.Ordinal))
            Assert.Fail("CI requires FARANO_VENDOR_TEST_SQLSERVER for Vendor schema migration target integration tests.");
        Assert.Skip("A disposable SQL Server connection is required for Vendor schema migration target integration tests.");
        return false;
    }

    private static string NewName() => "FaranouSchemaTarget_" + Guid.NewGuid().ToString("N");

    private static string Connection(string baseConnection, string database, string? applicationName = null)
    {
        var builder = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = database };
        if (applicationName is not null) builder.ApplicationName = applicationName;
        return builder.ConnectionString;
    }

    private static VendorDbContext Context(string baseConnection, string database, string? applicationName = null) =>
        new(new DbContextOptionsBuilder<VendorDbContext>()
            .UseSqlServer(
                Connection(baseConnection, database, applicationName),
                sql => sql.MigrationsAssembly(typeof(VendorDbContext).Assembly.FullName))
            .Options);

    private static VendorSchemaService Service(string runtimeConnection, string? migrationConnection)
    {
        var services = new ServiceCollection()
            .AddDbContext<VendorDbContext>(options => options.UseSqlServer(
                runtimeConnection,
                sql => sql.MigrationsAssembly(typeof(VendorDbContext).Assembly.FullName)))
            .AddSingleton<IVendorAuditWriter>(new NoopAuditWriter())
            .BuildServiceProvider();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(migrationConnection is null
                ? []
                : [new KeyValuePair<string, string?>(VendorSchemaUpdateOptions.MigrationConnectionKey, migrationConnection)])
            .Build();
        return new VendorSchemaService(
            services.GetRequiredService<IServiceScopeFactory>(),
            configuration,
            new VendorSchemaUpdateOptions(VendorSchemaUpdateMode.Confirm),
            TimeProvider.System,
            NullLogger<VendorSchemaService>.Instance);
    }

    // ساخت/حذف دیتابیس باید روی master انجام شود؛ دیتابیس پیش‌فرض رشتهٔ اتصال CI ممکن است وجود نداشته باشد.
    private static string MasterConnection(string baseConnection) =>
        new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" }.ConnectionString;

    private static async Task CreateDatabaseAsync(string baseConnection, string name, CancellationToken ct)
    {
        await using var connection = new SqlConnection(MasterConnection(baseConnection));
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE DATABASE [{name}]";
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task DropDatabaseAsync(string baseConnection, string name)
    {
        await using var connection = new SqlConnection(MasterConnection(baseConnection));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]";
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<int> CountTablesAsync(string baseConnection, string name, CancellationToken ct)
    {
        await using var connection = new SqlConnection(Connection(baseConnection, name));
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sys.tables";
        return (int)(await command.ExecuteScalarAsync(ct))!;
    }

    private sealed class NoopAuditWriter : IVendorAuditWriter
    {
        public Task<VendorAuditWriteResult> AppendAsync(VendorAuditWriteRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new VendorAuditWriteResult(Guid.NewGuid(), "h", "p"));
    }
}
