using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// Live SQL Server verification of <c>AddVendorOperationalCommandInbox</c> (D-134): upgrade from
/// the previous migration keeps existing rows, <c>Up</c>/<c>Down</c>/<c>Up</c> is reversible, the
/// signed identifiers are binary-collated, and the unique indexes and foreign keys are enforced by
/// the database. The schema is always built by the real migrations, on a disposable database.
/// </summary>
public sealed class VendorOperationalCommandInboxMigrationSqlServerTests
{
    private const string PreviousMigration = "20261202040000_AddCompanyModuleActivations";
    private const string InboxMigration = "20261204070514_AddVendorOperationalCommandInbox";
    private const string Table = "VendorOperationalCommandInbox";
    private const string Binary = "Latin1_General_BIN2";

    [Fact]
    public async Task TheMigrationUpgradesAnExistingDatabaseWithoutTouchingItsRowsAndIsReversible()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithDatabaseAsync(async databaseName =>
        {
            var tenantId = Guid.NewGuid();
            var companyId = Guid.NewGuid();
            await using (var before = CreateContext(databaseName))
            {
                await before.GetService<IMigrator>().MigrateAsync(
                    PreviousMigration, TestContext.Current.CancellationToken);
                Assert.Equal(0, await CountTablesAsync(before));
                await SeedOwnerAsync(before, tenantId, companyId);
            }

            await using (var upgrade = CreateContext(databaseName))
            {
                await upgrade.Database.MigrateAsync(TestContext.Current.CancellationToken);
                Assert.Contains(InboxMigration,
                    await upgrade.Database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken));
                Assert.Empty(await upgrade.Database.GetPendingMigrationsAsync(TestContext.Current.CancellationToken));
                Assert.False(upgrade.Database.HasPendingModelChanges());
                await AssertOwnerIsIntactAsync(upgrade, tenantId, companyId);

                upgrade.VendorOperationalCommandInbox.Add(Row(tenantId, companyId));
                await upgrade.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            await using (var down = CreateContext(databaseName))
            {
                await down.GetService<IMigrator>().MigrateAsync(PreviousMigration, TestContext.Current.CancellationToken);
                Assert.Equal(0, await CountTablesAsync(down));
                await AssertOwnerIsIntactAsync(down, tenantId, companyId);
            }

            await using (var again = CreateContext(databaseName))
            {
                await again.Database.MigrateAsync(TestContext.Current.CancellationToken);
                Assert.Equal(1, await CountTablesAsync(again));
                Assert.Equal(0, await again.VendorOperationalCommandInbox.CountAsync(TestContext.Current.CancellationToken));
            }
        });
    }

    [Fact]
    public async Task AnEmptyDatabaseGetsTheBinaryCollationsIndexesAndForeignKeys()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithDatabaseAsync(async databaseName =>
        {
            await using var database = CreateContext(databaseName);
            await database.Database.MigrateAsync(TestContext.Current.CancellationToken);

            var databaseCollation = (await QueryAsync(database,
                "SELECT CAST(DATABASEPROPERTYEX(DB_NAME(), 'Collation') AS nvarchar(200)) AS [Value]")).Single();
            Assert.NotEqual(Binary, databaseCollation);

            // name|type|characters|nullability|collation of every text column of the table.
            var columns = await QueryAsync(database,
                "SELECT CONCAT(c.[name] COLLATE DATABASE_DEFAULT, '|', t.[name] COLLATE DATABASE_DEFAULT, '|', IIF(t.[name] = 'nvarchar', c.max_length / 2, c.max_length), '|', " +
                "IIF(c.is_nullable = 1, 'NULL', 'NOT NULL'), '|', c.collation_name COLLATE DATABASE_DEFAULT) AS [Value] " +
                "FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id " +
                $"WHERE c.object_id = OBJECT_ID('{Table}') AND c.collation_name IS NOT NULL");
            Assert.Equal(
                new[]
                {
                    $"AcknowledgementEnvelopeJson|nvarchar|0|NULL|{databaseCollation}",
                    $"AcknowledgementResult|varchar|32|NULL|{databaseCollation}",
                    $"AcknowledgementSigningKeyId|varchar|128|NULL|{databaseCollation}",
                    $"Action|varchar|16|NOT NULL|{databaseCollation}",
                    $"CompanyReference|nvarchar|128|NULL|{Binary}",
                    $"CustomerReference|nvarchar|128|NOT NULL|{Binary}",
                    $"ExecutionErrorCode|varchar|64|NULL|{databaseCollation}",
                    $"InstallationId|nvarchar|128|NOT NULL|{Binary}",
                    $"LicenseId|nvarchar|128|NULL|{databaseCollation}",
                    $"Nonce|nvarchar|128|NOT NULL|{Binary}",
                    $"PayloadSha256|varchar|64|NOT NULL|{databaseCollation}",
                    $"ReasonCode|varchar|64|NOT NULL|{databaseCollation}",
                    $"ReasonNote|nvarchar|500|NULL|{databaseCollation}",
                    $"ReferenceDocument|nvarchar|200|NULL|{databaseCollation}",
                    $"State|varchar|24|NOT NULL|{databaseCollation}",
                    $"VendorKeyId|varchar|128|NOT NULL|{databaseCollation}",
                },
                columns.Order(StringComparer.Ordinal));

            var indexes = await QueryAsync(database,
                "SELECT CONCAT(i.[name] COLLATE DATABASE_DEFAULT, '|', IIF(i.is_unique = 1, 'unique', 'plain'), '|', " +
                "STRING_AGG(c.[name] COLLATE DATABASE_DEFAULT, ',') WITHIN GROUP (ORDER BY ic.key_ordinal)) AS [Value] " +
                "FROM sys.indexes i " +
                "JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id " +
                "JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id " +
                $"WHERE i.object_id = OBJECT_ID('{Table}') GROUP BY i.[name], i.is_unique");
            Assert.Equal(
                new[]
                {
                    $"IX_{Table}_CommandId|unique|CommandId",
                    $"IX_{Table}_CompanyId|plain|CompanyId",
                    $"IX_{Table}_InstallationId_Nonce|unique|InstallationId,Nonce",
                    $"IX_{Table}_InstallationId_Sequence|unique|InstallationId,Sequence",
                    $"IX_{Table}_TenantId_State|plain|TenantId,State",
                    $"PK_{Table}|unique|Id",
                },
                indexes.Order(StringComparer.Ordinal));

            var foreignKeys = await QueryAsync(database,
                "SELECT CONCAT([name] COLLATE DATABASE_DEFAULT, '|', delete_referential_action_desc COLLATE DATABASE_DEFAULT) AS [Value] " +
                $"FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID('{Table}')");
            Assert.Equal(
                new[] { $"FK_{Table}_Companies_CompanyId|NO_ACTION", $"FK_{Table}_Tenants_TenantId|NO_ACTION" },
                foreignKeys.Order(StringComparer.Ordinal));
        });
    }

    [Fact]
    public async Task TheDatabaseEnforcesTheUniqueInvariantsWithOrdinalComparison()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithDatabaseAsync(async databaseName =>
        {
            var tenantId = Guid.NewGuid();
            var companyId = Guid.NewGuid();
            await using var database = CreateContext(databaseName);
            await database.Database.MigrateAsync(TestContext.Current.CancellationToken);
            await SeedOwnerAsync(database, tenantId, companyId);

            // A Persian reference with a zero-width non-joiner must survive unchanged.
            var first = Row(tenantId, companyId);
            first.CustomerReference = "مشتری-می‌شود-Abc";
            database.VendorOperationalCommandInbox.Add(first);
            await database.SaveChangesAsync(TestContext.Current.CancellationToken);
            database.ChangeTracker.Clear();

            var stored = await database.VendorOperationalCommandInbox.AsNoTracking()
                .SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(first.CustomerReference, stored.CustomerReference);
            Assert.NotEmpty(stored.RowVersion);

            await AssertDuplicateAsync(database, "CommandId", row => row.CommandId = first.CommandId);
            await AssertDuplicateAsync(database, "InstallationId_Nonce", row => row.Nonce = first.Nonce);
            await AssertDuplicateAsync(database, "InstallationId_Sequence", row => row.Sequence = first.Sequence);

            // Values that differ only by case are different signed identities.
            var otherNonce = Row(tenantId, companyId);
            otherNonce.Sequence = 2;
            otherNonce.Nonce = first.Nonce.ToUpperInvariant();
            var otherInstallation = Row(tenantId, companyId);
            otherInstallation.InstallationId = first.InstallationId.ToUpperInvariant();
            otherInstallation.Nonce = first.Nonce;
            database.VendorOperationalCommandInbox.AddRange(otherNonce, otherInstallation);
            await database.SaveChangesAsync(TestContext.Current.CancellationToken);
            database.ChangeTracker.Clear();

            Assert.Equal(1, await database.VendorOperationalCommandInbox.CountAsync(
                item => item.Nonce == otherNonce.Nonce, TestContext.Current.CancellationToken));
            Assert.Equal(0, await database.VendorOperationalCommandInbox.CountAsync(
                item => item.CompanyReference == first.CompanyReference!.ToUpper(), TestContext.Current.CancellationToken));
            Assert.Equal(0, await database.VendorOperationalCommandInbox.CountAsync(
                item => item.CustomerReference == first.CustomerReference.Replace("Abc", "ABC"),
                TestContext.Current.CancellationToken));

            // Restrict: an owner referenced by an accepted command cannot be removed.
            var restricted = await Assert.ThrowsAsync<SqlException>(() => database.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM Companies WHERE Id = {companyId}", TestContext.Current.CancellationToken));
            Assert.Contains($"FK_{Table}_Companies_CompanyId", restricted.Message, StringComparison.Ordinal);
            database.VendorOperationalCommandInbox.Add(Row(Guid.NewGuid(), companyId, sequence: 9));
            var orphan = await Assert.ThrowsAsync<DbUpdateException>(
                () => database.SaveChangesAsync(TestContext.Current.CancellationToken));
            Assert.Contains($"FK_{Table}_Tenants_TenantId", orphan.InnerException!.Message, StringComparison.Ordinal);
        });
    }

    private static async Task AssertDuplicateAsync(
        Data.DatabaseContext database, string index, Action<VendorOperationalCommandInbox> duplicate)
    {
        var existing = await database.VendorOperationalCommandInbox.AsNoTracking()
            .SingleAsync(TestContext.Current.CancellationToken);
        var row = Row(existing.TenantId!.Value, existing.CompanyId!.Value, sequence: 5);
        duplicate(row);
        database.VendorOperationalCommandInbox.Add(row);
        var exception = await Assert.ThrowsAsync<DbUpdateException>(
            () => database.SaveChangesAsync(TestContext.Current.CancellationToken));
        var sql = Assert.IsType<SqlException>(exception.InnerException);
        Assert.Equal(2601, sql.Number);
        Assert.Contains($"IX_{Table}_{index}'", sql.Message, StringComparison.Ordinal);
        database.ChangeTracker.Clear();
    }

    private static VendorOperationalCommandInbox Row(Guid tenantId, Guid companyId, int sequence = 1) => new()
    {
        CommandId = Guid.NewGuid(),
        InstallationId = "installation-inbox-sql",
        CustomerReference = "customer-inbox-sql",
        CompanyReference = "company-inbox-sql",
        TenantId = tenantId,
        CompanyId = companyId,
        Sequence = sequence,
        Nonce = sequence == 1 ? "nonce-inbox-sql-abcdefghijklmnop" : "nonce-" + Guid.NewGuid().ToString("N"),
        Action = "lock",
        ReasonCode = "payment_overdue",
        VendorKeyId = "vendor-inbox-sql",
        IssuedAtUtc = new DateTime(2026, 12, 4, 8, 0, 0, DateTimeKind.Utc),
        ExpiresAtUtc = new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc),
        PayloadSha256 = new string('a', 64),
        ReceivedAtUtc = new DateTime(2026, 12, 4, 8, 1, 0, DateTimeKind.Utc),
    };

    private static async Task SeedOwnerAsync(Data.DatabaseContext database, Guid tenantId, Guid companyId)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO Tenants (Id, Ordering, InsertDateTime, Name, CustomerReference, IsActive, CreatedAtUtc) VALUES ({tenantId}, 1, SYSUTCDATETIME(), {"مشتری صندوق"}, {"cust-inbox"}, 1, SYSUTCDATETIME())",
            TestContext.Current.CancellationToken);
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO Companies (Id, Ordering, InsertDateTime, Name, TenantId, IsActive) VALUES ({companyId}, 1, SYSUTCDATETIME(), {"شرکت صندوق"}, {tenantId}, 1)",
            TestContext.Current.CancellationToken);
    }

    private static async Task AssertOwnerIsIntactAsync(Data.DatabaseContext database, Guid tenantId, Guid companyId)
    {
        Assert.Equal("مشتری صندوق", (await QueryAsync(database,
            $"SELECT Name AS [Value] FROM Tenants WHERE Id = '{tenantId:D}'")).Single());
        Assert.Equal("شرکت صندوق", (await QueryAsync(database,
            $"SELECT Name AS [Value] FROM Companies WHERE Id = '{companyId:D}' AND TenantId = '{tenantId:D}'")).Single());
    }

    private static async Task<int> CountTablesAsync(Data.DatabaseContext database) =>
        (await QueryAsync(database, $"SELECT [name] AS [Value] FROM sys.tables WHERE [name] = '{Table}'")).Count;

    // Only test-owned constants and GUIDs are ever composed into these statements.
    private static Task<List<string>> QueryAsync(Data.DatabaseContext database, string sql) =>
        database.Database.SqlQueryRaw<string>(sql).ToListAsync(TestContext.Current.CancellationToken);

    private static bool SqlServerAvailable()
    {
        if (IntegrationDatabase.UsesSqlServer)
            return true;
        if (Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
            throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");
        return false;
    }

    private static Data.DatabaseContext CreateContext(string databaseName) =>
        new(new DbContextOptionsBuilder<Data.DatabaseContext>()
            .UseSqlServer(
                new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString)
                {
                    InitialCatalog = databaseName,
                }.ConnectionString,
                sql => sql.MigrationsAssembly(typeof(Data.DatabaseContext).Assembly.FullName))
            .Options);

    private static async Task WithDatabaseAsync(Func<string, Task> test)
    {
        var name = "FaranouTests_VendorInbox_" + Guid.NewGuid().ToString("N")[..12];
        try
        {
            await test(name);
        }
        finally
        {
            await using var cleanup = CreateContext(name);
            await cleanup.Database.EnsureDeletedAsync();
        }
    }
}
