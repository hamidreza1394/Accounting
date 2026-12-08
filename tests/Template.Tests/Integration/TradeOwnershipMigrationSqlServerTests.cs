using Data;
using Domain;
using Faranou.Modules.Trade.Application.Proformas;
using Faranou.Modules.Trade.Domain.ImportCases;
using Faranou.Modules.Trade.Domain.Profiles;
using Faranou.Modules.Trade.Application.ImportCases;
using Faranou.Modules.Trade.Application.Profiles;
using Faranou.Modules.Trade.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// The SeparateTenantAndCompanyOwnership Trade migration on real SQL Server: empty database, legacy data backfill,
/// every stop condition (nothing changed), downgrade/upgrade, and equality of the migrated schema with the model.
/// </summary>
public sealed class TradeOwnershipMigrationSqlServerTests
{
    private const string Previous = "20261208135049_AddProformaValidityChangeSequence";
    private const string Ownership = "_SeparateTenantAndCompanyOwnership";
    private static readonly DateTime Now = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    private sealed class Db(string connectionString) : IAsyncDisposable
    {
        public string ConnectionString { get; } = connectionString;

        public TradeDbContext Trade()
        {
            var options = new DbContextOptionsBuilder<TradeDbContext>();
            TradeDbContextOptionsConfiguration.ConfigureSqlServer(options, ConnectionString);
            return new TradeDbContext(options.Options);
        }

        public DatabaseContext Core() =>
            new(new DbContextOptionsBuilder<DatabaseContext>()
                .UseSqlServer(ConnectionString, sql => sql.MigrationsAssembly(typeof(DatabaseContext).Assembly.FullName))
                .Options);

        public async Task MigrateToAsync(string? target = null)
        {
            await using var trade = Trade();
            await trade.GetService<IMigrator>().MigrateAsync(target, TestContext.Current.CancellationToken);
        }

        public async Task SqlAsync(string sql, params (string Name, object Value)[] parameters)
        {
            await using var connection = new SqlConnection(ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new SqlCommand(sql, connection);
            foreach (var (name, value) in parameters)
                command.Parameters.AddWithValue(name, value);
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        /// <summary>Every row as "column|column|..." text, in a stable order.</summary>
        public async Task<List<string>> RowsAsync(string sql)
        {
            await using var connection = new SqlConnection(ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new SqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            var rows = new List<string>();
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
                rows.Add(string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(i =>
                    reader.GetValue(i) switch { byte[] bytes => Convert.ToHexString(bytes), var value => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) })));
            rows.Sort(StringComparer.Ordinal);
            return rows;
        }

        public async Task<List<string>> SchemaAsync() =>
        [
            .. await RowsAsync("""
                SELECT 'column', t.name, c.name, ty.name, c.max_length, c.precision, c.scale, c.is_nullable,
                       c.collation_name, ISNULL(d.definition, '')
                FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id
                JOIN sys.types ty ON ty.user_type_id = c.user_type_id
                LEFT JOIN sys.default_constraints d ON d.object_id = c.default_object_id
                WHERE t.schema_id = SCHEMA_ID('trade')
                """),
            .. await RowsAsync("""
                SELECT 'index', t.name, i.name, i.type_desc, i.is_unique, i.is_primary_key, i.is_unique_constraint,
                       ISNULL(i.filter_definition, ''),
                       (SELECT STRING_AGG(CONCAT(c.name, ':', ic.is_descending_key, ':', ic.is_included_column), ',')
                               WITHIN GROUP (ORDER BY ic.key_ordinal, c.name)
                        FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                        WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id)
                FROM sys.indexes i JOIN sys.tables t ON t.object_id = i.object_id
                WHERE t.schema_id = SCHEMA_ID('trade') AND i.name IS NOT NULL
                """),
            .. await RowsAsync("""
                SELECT 'fk', t.name, f.name, OBJECT_SCHEMA_NAME(f.referenced_object_id), OBJECT_NAME(f.referenced_object_id),
                       f.delete_referential_action_desc, f.update_referential_action_desc, f.is_disabled, f.is_not_trusted,
                       (SELECT STRING_AGG(CONCAT(COL_NAME(k.parent_object_id, k.parent_column_id), '>',
                                                 COL_NAME(k.referenced_object_id, k.referenced_column_id)), ',')
                               WITHIN GROUP (ORDER BY k.constraint_column_id)
                        FROM sys.foreign_key_columns k WHERE k.constraint_object_id = f.object_id)
                FROM sys.foreign_keys f JOIN sys.tables t ON t.object_id = f.parent_object_id
                WHERE t.schema_id = SCHEMA_ID('trade')
                """),
            .. await RowsAsync("""
                SELECT 'check', t.name, k.name, k.definition FROM sys.check_constraints k
                JOIN sys.tables t ON t.object_id = k.parent_object_id WHERE t.schema_id = SCHEMA_ID('trade')
                """),
        ];

        /// <summary>All legacy master data, including the row version, so any write is visible.</summary>
        public async Task<List<string>> LegacyDataAsync() =>
        [
            .. await RowsAsync("SELECT 'party', * FROM trade.Parties"),
            .. await RowsAsync("SELECT 'product', * FROM trade.Products"),
            .. await RowsAsync("SELECT 'role', * FROM trade.PartyRoleAssignments"),
            .. await RowsAsync("SELECT 'case', * FROM trade.ImportCases"),
            .. await RowsAsync("SELECT 'profile', * FROM trade.TradeBusinessProfileVersions"),
        ];

        public async ValueTask DisposeAsync()
        {
            await using var trade = Trade();
            await trade.Database.EnsureDeletedAsync(TestContext.Current.CancellationToken);
        }
    }

    private static Db NewDatabase()
    {
        Assert.SkipUnless(TradePartyTestSupport.SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        return new Db(new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString!)
        {
            InitialCatalog = "FaranouTests_TradeOwn_" + Guid.NewGuid().ToString("N")[..12],
        }.ConnectionString);
    }

    private static async Task<Guid> InsertPartyAsync(Db db, Guid companyId, string code, bool withRole = true)
    {
        var id = Guid.NewGuid();
        await db.SqlAsync(
            "INSERT trade.Parties (Id, Code, LegalName, IsActive, TenantId, CreatedAtUtc, CreatedByUserId, IsDeleted) " +
            "VALUES (@id, @code, N'x', 1, @company, SYSUTCDATETIME(), NEWID(), 0)",
            ("@id", id), ("@code", code), ("@company", companyId));
        if (withRole)
        {
            await db.SqlAsync(
                "INSERT trade.PartyRoleAssignments (Id, PartyId, Role, TenantId, CreatedAtUtc, CreatedByUserId, IsDeleted) " +
                "VALUES (NEWID(), @party, 'Seller', @company, SYSUTCDATETIME(), NEWID(), 0)",
                ("@party", id), ("@company", companyId));
        }

        return id;
    }

    private static Task InsertProductAsync(Db db, Guid companyId, string code) => db.SqlAsync(
        "INSERT trade.Products (Id, Code, Name, BaseUnitCode, IsActive, TenantId, CreatedAtUtc, CreatedByUserId, IsDeleted) " +
        "VALUES (NEWID(), @code, N'x', 'TON', 1, @company, SYSUTCDATETIME(), NEWID(), 0)",
        ("@code", code), ("@company", companyId));

    /// <summary>Writes a business profile (and optionally an import case) through the real stores; their tables are unchanged by this migration.</summary>
    private static async Task AddS3RowsAsync(Db db, Guid tenantId, Guid companyId, bool withImportCase)
    {
        var ct = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTradePersistence(db.ConnectionString);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        Assert.True(TradeBusinessProfile.TryCreate(tenantId, companyId, 1, 5, 50, 1, true, 1, out var profile, out _));
        Assert.True(CompanyIncotermPolicy.TryCreate(["FOB"], out var incoterms, out _));
        await scope.ServiceProvider.GetRequiredService<ITradeBusinessProfileStore>().AddAsync(profile!, incoterms!, Guid.NewGuid(), Now, ct);
        if (withImportCase)
        {
            Assert.True(ImportCase.TryCreate(Guid.NewGuid(), tenantId, companyId, "1405-1", 1, 5, [], Guid.NewGuid(), Now, out var importCase, out _));
            await scope.ServiceProvider.GetRequiredService<IImportCaseStore>().AddAsync(importCase!, ct);
        }
    }

    private static Task CreateMinimalCompaniesAsync(Db db) =>
        db.SqlAsync("CREATE TABLE dbo.Companies (Id uniqueidentifier NOT NULL PRIMARY KEY, TenantId uniqueidentifier NULL)");

    private static Task AddMinimalCompanyAsync(Db db, Guid companyId, Guid? tenantId) => db.SqlAsync(
        "INSERT dbo.Companies (Id, TenantId) VALUES (@id, @tenant)",
        ("@id", companyId), ("@tenant", (object?)tenantId ?? DBNull.Value));

    private static async Task AssertStopsUnchangedAsync(Db db, int errorNumber)
    {
        var ct = TestContext.Current.CancellationToken;
        var schema = await db.SchemaAsync();
        var data = await db.LegacyDataAsync();
        Assert.NotEmpty(data);

        var failure = await Assert.ThrowsAsync<SqlException>(() => db.MigrateToAsync());

        Assert.Equal(errorNumber, failure.Number);
        Assert.Equal(schema, await db.SchemaAsync());
        Assert.Equal(data, await db.LegacyDataAsync());
        Assert.Empty(await db.RowsAsync(
            "SELECT 1 FROM sys.columns WHERE name = 'CompanyId' AND object_id IN " +
            "(OBJECT_ID('trade.Parties'), OBJECT_ID('trade.Products'), OBJECT_ID('trade.PartyRoleAssignments'))"));
        await using var trade = db.Trade();
        var applied = (await trade.Database.GetAppliedMigrationsAsync(ct)).ToArray();
        Assert.Equal(Previous, applied[^1]);
        Assert.DoesNotContain(applied, name => name.EndsWith(Ownership, StringComparison.Ordinal));
    }

    [Fact]
    public async Task EmptyDatabaseWithoutCore_AppliesEveryTradeMigration()
    {
        await using var db = NewDatabase();

        await db.MigrateToAsync();

        await using var trade = db.Trade();
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(trade.Database.GetMigrations(), await trade.Database.GetAppliedMigrationsAsync(ct));
        Assert.Contains(trade.Database.GetMigrations(), name => name.EndsWith(Ownership, StringComparison.Ordinal));
        Assert.Empty(await trade.Database.GetPendingMigrationsAsync(ct));
    }

    private sealed record Legacy(Dictionary<Guid, Guid> TenantByCompany);

    /// <summary>Real Core schema; two companies of one tenant and one of another, with legacy TenantId = company id.</summary>
    private static async Task<Legacy> SeedLegacyAsync(Db db)
    {
        var ct = TestContext.Current.CancellationToken;
        var tenantA = new Tenant { Name = "Tenant A", CustomerReference = "own-mig-a" };
        var tenantB = new Tenant { Name = "Tenant B", CustomerReference = "own-mig-b" };
        Company[] companies =
        [
            new() { Name = "A1", TenantId = tenantA.Id, IsActive = true },
            new() { Name = "A2", TenantId = tenantA.Id, IsActive = true },
            new() { Name = "B1", TenantId = tenantB.Id, IsActive = true },
        ];
        await using (var core = db.Core())
        {
            await core.Database.MigrateAsync(ct);
            core.Tenants.AddRange(tenantA, tenantB);
            core.Companies.AddRange(companies);
            await core.SaveChangesAsync(ct);
        }

        await db.MigrateToAsync(Previous);
        foreach (var company in companies)
        {
            // The same codes in every company stay valid under per-company uniqueness.
            await InsertPartyAsync(db, company.Id, "P-1");
            await InsertPartyAsync(db, company.Id, "P-2");
            await InsertProductAsync(db, company.Id, "PR-1");
        }

        await AddS3RowsAsync(db, tenantA.Id, companies[0].Id, withImportCase: true);
        return new Legacy(companies.ToDictionary(c => c.Id, c => c.TenantId!.Value));
    }

    private static string[] OwnershipQueries(string columns) =>
    [
        $"SELECT 'party', Id, {columns} FROM trade.Parties",
        $"SELECT 'product', Id, {columns} FROM trade.Products",
        $"SELECT 'role', Id, {columns} FROM trade.PartyRoleAssignments",
    ];

    private static async Task<List<string>> ReadAsync(Db db, string columns)
    {
        var rows = new List<string>();
        foreach (var query in OwnershipQueries(columns))
            rows.AddRange(await db.RowsAsync(query));
        return rows;
    }

    private static List<string> Expected(IEnumerable<string> legacyRows, Legacy legacy) =>
        legacyRows.Select(row => row.Split('|'))
            .Select(parts => $"{parts[0]}|{parts[1]}|{legacy.TenantByCompany[Guid.Parse(parts[2])]}|{parts[2]}")
            .ToList();

    [Fact]
    public async Task LegacyData_IsBackfilledWithTheTenantOfEachCompany_AndIdsAreUnchanged()
    {
        await using var db = NewDatabase();
        var legacy = await SeedLegacyAsync(db);
        var before = await ReadAsync(db, "TenantId");
        Assert.Equal(15, before.Count);
        var s3 = await db.RowsAsync("SELECT TenantId, CompanyId, Id FROM trade.ImportCases");

        await db.MigrateToAsync();

        Assert.Equal(Expected(before, legacy), await ReadAsync(db, "TenantId, CompanyId"));
        Assert.Equal(s3, await db.RowsAsync("SELECT TenantId, CompanyId, Id FROM trade.ImportCases"));
        Assert.All(await ReadAsync(db, "TenantId, CompanyId"), row => Assert.NotEqual(row.Split('|')[2], row.Split('|')[3]));
    }

    [Fact]
    public async Task DowngradeThenUpgradeOnData_PreservesOwnership()
    {
        await using var db = NewDatabase();
        await SeedLegacyAsync(db);
        var original = await ReadAsync(db, "TenantId");
        await db.MigrateToAsync();
        var migrated = await ReadAsync(db, "TenantId, CompanyId");
        var schema = await db.SchemaAsync();

        await db.MigrateToAsync(Previous);
        Assert.Equal(original, await ReadAsync(db, "TenantId"));

        await db.MigrateToAsync();
        Assert.Equal(migrated, await ReadAsync(db, "TenantId, CompanyId"));
        Assert.Equal(schema, await db.SchemaAsync());
    }

    [Theory]
    [InlineData("PartyBankAccounts")]
    [InlineData("ProductIdentifiers")]
    public async Task Downgrade_IsRefusedWhileTheNewTablesHoldRows(string table)
    {
        await using var db = NewDatabase();
        await db.MigrateToAsync();
        var ct = TestContext.Current.CancellationToken;
        var (tenant, company, user) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using (var trade = db.Trade())
        {
            if (table == "PartyBankAccounts")
            {
                var party = new Faranou.Modules.Trade.Domain.Parties.Party(tenant, company, "P-1", "x", user, Now);
                party.AddBankAccount("Bank", "1", null, "Holder", user, Now);
                trade.Add(party);
            }
            else
            {
                var product = new Faranou.Modules.Trade.Domain.Products.Product(tenant, company, "PR-1", "x", user, Now);
                product.AddIdentifier(null, "SRC", "US", "T", "00012345678905", null, new DateOnly(2027, 1, 1), false, user, Now);
                trade.Add(product);
            }

            await trade.SaveChangesAsync(ct);
        }

        var schema = await db.SchemaAsync();

        var failure = await Assert.ThrowsAsync<SqlException>(() => db.MigrateToAsync(Previous));

        Assert.Equal(51205, failure.Number);
        Assert.Equal(schema, await db.SchemaAsync());
        Assert.Single(await db.RowsAsync($"SELECT Id FROM trade.{table}"));
        await using var check = db.Trade();
        Assert.Empty(await check.Database.GetPendingMigrationsAsync(ct));
    }

    [Theory]
    [InlineData("party")]
    [InlineData("product")]
    public async Task Stops51201_WhenARowRefersToAnUnknownCompany(string kind)
    {
        await using var db = NewDatabase();
        await db.MigrateToAsync(Previous);
        await CreateMinimalCompaniesAsync(db);
        var known = Guid.NewGuid();
        await AddMinimalCompanyAsync(db, known, Guid.NewGuid());
        await InsertPartyAsync(db, known, "OK-1");
        if (kind == "party")
            await InsertPartyAsync(db, Guid.NewGuid(), "ORPHAN");
        else
            await InsertProductAsync(db, Guid.NewGuid(), "ORPHAN");

        await AssertStopsUnchangedAsync(db, 51201);
    }

    [Theory]
    [InlineData("party")]
    [InlineData("product")]
    public async Task Stops51202_WhenACompanyWithTradeRowsHasNoTenant(string kind)
    {
        await using var db = NewDatabase();
        await db.MigrateToAsync(Previous);
        await CreateMinimalCompaniesAsync(db);
        var (withTenant, without) = (Guid.NewGuid(), Guid.NewGuid());
        await AddMinimalCompanyAsync(db, withTenant, Guid.NewGuid());
        await AddMinimalCompanyAsync(db, without, null);
        await InsertPartyAsync(db, withTenant, "OK-1");
        if (kind == "party")
            await InsertPartyAsync(db, without, "NO-TENANT");
        else
            await InsertProductAsync(db, without, "NO-TENANT");

        await AssertStopsUnchangedAsync(db, 51202);
    }

    [Theory]
    [InlineData("missing-table")]
    [InlineData("missing-column")]
    [InlineData("only-s3-rows")]
    public async Task Stops51200_WhenCoreCompaniesAreNotAvailable(string kind)
    {
        await using var db = NewDatabase();
        await db.MigrateToAsync(Previous);
        if (kind == "missing-column")
            await db.SqlAsync("CREATE TABLE dbo.Companies (Id uniqueidentifier NOT NULL PRIMARY KEY)");
        if (kind == "only-s3-rows")
            await AddS3RowsAsync(db, Guid.NewGuid(), Guid.NewGuid(), withImportCase: false);
        else
            await InsertPartyAsync(db, Guid.NewGuid(), "P-1");

        await AssertStopsUnchangedAsync(db, 51200);
    }

    [Theory]
    [InlineData("other-tenant", false)]
    [InlineData("other-tenant", true)]
    [InlineData("unknown-company", false)]
    [InlineData("tenantless-company", false)]
    // Written by the pre-D-140 fallback (tenant = company), then the company was mapped to a real tenant.
    [InlineData("legacy-fallback", true)]
    public async Task Stops51203_WhenAnImportCaseOrProfileDoesNotMatchTheTenantOfItsCompany(string kind, bool withImportCase)
    {
        await using var db = NewDatabase();
        await db.MigrateToAsync(Previous);
        await CreateMinimalCompaniesAsync(db);
        var (company, tenant) = (Guid.NewGuid(), Guid.NewGuid());
        if (kind != "unknown-company")
            await AddMinimalCompanyAsync(db, company, kind == "tenantless-company" ? null : tenant);
        await AddS3RowsAsync(db, kind == "legacy-fallback" ? company : Guid.NewGuid(), company, withImportCase);

        await AssertStopsUnchangedAsync(db, 51203);
    }

    [Fact]
    public async Task MigratedSchema_EqualsTheSchemaCreatedFromTheModel()
    {
        await using var migrated = NewDatabase();
        await using var fromModel = NewDatabase();
        await migrated.MigrateToAsync();
        await using (var trade = fromModel.Trade())
            await trade.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

        var expected = await fromModel.SchemaAsync();
        var actual = await migrated.SchemaAsync();

        Assert.Contains(expected, row => row.StartsWith("fk|ProductIdentifiers|", StringComparison.Ordinal));
        // The one known difference comes from the earlier AddProformaValidityChangeSequence migration, which left a
        // DEFAULT 0 that the model does not declare. It is pinned exactly; any other difference fails.
        const string sequence = "column|ProformaValidityChanges|Sequence|int|4|10|0|False||";
        Assert.Contains(sequence, expected);
        Assert.Contains(sequence + "((0))", actual);
        actual = actual.Select(row => row == sequence + "((0))" ? sequence : row).ToList();
        Assert.Empty(expected.Except(actual));
        Assert.Empty(actual.Except(expected));
        Assert.Equal(expected.Count, actual.Count);
    }
}
