using Faranou.Modules.Trade.Domain.Parties;
using Faranou.Modules.Trade.Domain.Products;
using Faranou.Modules.Trade.Infrastructure.Persistence;
using Faranou.Modules.Trade.Infrastructure.Persistence.Entities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// S2-1 gate plus the S3 slice: the TradeDbContext migrations create the three legacy master-data
/// tables (Parties, PartyRoleAssignments, Products; D-081) and the S3-1/S3-2 tables
/// (TradeBusinessProfileVersions, TradeBusinessProfileIncoterms, ImportCases, ImportCaseItems,
/// ImportCaseItemChanges) in schema trade; PartyBankAccounts and ProductIdentifiers became physical tables
/// with the ownership separation migration.
/// </summary>
public sealed class TradeMasterDataMigrationTests
{
    private const string FakeConnection =
        "Server=localhost;Database=Trade_MigrationGate;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=True";

    private static readonly string[] ExpectedTables =
    [
        "ImportCaseItemChanges", "ImportCaseItems", "ImportCases",
        "Parties", "PartyBankAccounts", "PartyRoleAssignments", "ProductIdentifiers", "Products",
        "ProformaRevisionLines", "ProformaRevisionPaymentStages", "ProformaRevisions", "Proformas", "ProformaValidityChanges",
        "TradeBusinessProfileIncoterms", "TradeBusinessProfileVersions",
    ];

    private static readonly Type[] ExpectedModelEntities =
    [
        typeof(Party), typeof(PartyRoleAssignment), typeof(PartyBankAccount),
        typeof(Product), typeof(ProductIdentifier),
        typeof(TradeBusinessProfileVersionRow), typeof(TradeBusinessProfileIncotermRow),
        typeof(ImportCaseRow), typeof(ImportCaseItemRow), typeof(ImportCaseItemChangeRow),
        typeof(ProformaRow), typeof(ProformaRevisionRow), typeof(ProformaRevisionLineRow), typeof(ProformaRevisionPaymentStageRow),
    ];

    private static TradeDbContext CreateContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<TradeDbContext>();
        TradeDbContextOptionsConfiguration.ConfigureSqlServer(options, connectionString);
        return new TradeDbContext(options.Options);
    }

    [Fact]
    public void CreateScript_ContainsExactlyTheExpectedTables_AndModelContainsEveryEntity()
    {
        using var context = CreateContext(FakeConnection);

        var script = context.Database.GenerateCreateScript();

        var created = System.Text.RegularExpressions.Regex.Matches(script, @"CREATE TABLE \[trade\]\.\[(\w+)\]")
            .Select(match => match.Groups[1].Value).Order().ToArray();
        Assert.Equal(ExpectedTables, created);

        foreach (var clrType in ExpectedModelEntities)
            Assert.NotNull(context.Model.FindEntityType(clrType));
    }

    [Fact]
    public void MigrationScripts_ContainExactlyTheExpectedTables_WhenAllMigrationsRun()
    {
        using var context = CreateContext(FakeConnection);

        // Unlike GenerateCreateScript (built from the model), this renders the migrations' own Up()s.
        var script = context.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>()
            .GenerateScript();

        var created = System.Text.RegularExpressions.Regex.Matches(script, @"CREATE TABLE \[trade\]\.\[(\w+)\]")
            .Select(match => match.Groups[1].Value).Order().ToArray();
        Assert.Equal(ExpectedTables, created);
    }

    [Fact]
    public void Migration_SnapshotMatchesModel()
    {
        using var context = CreateContext(FakeConnection);

        Assert.False(context.Database.HasPendingModelChanges());
        Assert.Contains(context.Database.GetMigrations(), name => name.EndsWith("_InitialTradeMasterData"));
        Assert.Contains(context.Database.GetMigrations(), name => name.EndsWith("_AddTradeBusinessProfileAndImportCases"));
    }
}

public sealed class TradeMasterDataMigrationSqlServerTests
{
    private static bool SqlServerAvailable()
    {
        if (IntegrationDatabase.UsesSqlServer)
            return true;
        if (Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
            throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");
        return false;
    }

    private static string ConnectionFor(string databaseName) =>
        new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString!)
        {
            InitialCatalog = databaseName,
        }.ConnectionString;

    private static TradeDbContext CreateContext(string databaseName)
    {
        var options = new DbContextOptionsBuilder<TradeDbContext>();
        TradeDbContextOptionsConfiguration.ConfigureSqlServer(options, ConnectionFor(databaseName));
        return new TradeDbContext(options.Options);
    }

    private static async Task<List<string>> QueryStringsAsync(
        SqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
            result.Add(reader.GetString(0));
        return result;
    }

    private static async Task<int> InsertAsync(
        SqlConnection connection, string table, Guid tenantId, Guid companyId, string code, bool deleted,
        CancellationToken cancellationToken)
    {
        var columns = table == "Parties"
            ? "Id, Code, LegalName, IsActive, TenantId, CompanyId, CreatedAtUtc, CreatedByUserId, IsDeleted"
            : "Id, Code, Name, BaseUnitCode, IsActive, TenantId, CompanyId, CreatedAtUtc, CreatedByUserId, IsDeleted";
        var values = table == "Parties"
            ? "@id, @code, N'x', 1, @tenant, @company, SYSUTCDATETIME(), @user, @deleted"
            : "@id, @code, N'x', 'TON', 1, @tenant, @company, SYSUTCDATETIME(), @user, @deleted";
        await using var command = new SqlCommand(
            $"INSERT INTO [trade].[{table}] ({columns}) VALUES ({values})", connection);
        command.Parameters.AddWithValue("@id", Guid.NewGuid());
        command.Parameters.AddWithValue("@code", code);
        command.Parameters.AddWithValue("@tenant", tenantId);
        command.Parameters.AddWithValue("@company", companyId);
        command.Parameters.AddWithValue("@user", Guid.NewGuid());
        command.Parameters.AddWithValue("@deleted", deleted);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    [Fact]
    public async Task Migrations_CreateTheTradeTables_FilteredUniqueIndexes_AndRejectActiveDuplicates()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        var name = "FaranouTests_TradeS21_" + Guid.NewGuid().ToString("N")[..12];
        var cancellationToken = TestContext.Current.CancellationToken;
        try
        {
            await using (var database = CreateContext(name))
            {
                await database.Database.MigrateAsync(cancellationToken);
                Assert.Contains(
                    await database.Database.GetAppliedMigrationsAsync(cancellationToken),
                    applied => applied.EndsWith("_InitialTradeMasterData"));
                Assert.Contains(
                    await database.Database.GetAppliedMigrationsAsync(cancellationToken),
                    applied => applied.EndsWith("_AddTradeBusinessProfileAndImportCases"));
            }

            await using var connection = new SqlConnection(ConnectionFor(name));
            await connection.OpenAsync(cancellationToken);

            var tables = await QueryStringsAsync(connection,
                "SELECT t.name FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id " +
                "WHERE s.name = 'trade' ORDER BY t.name", cancellationToken);
            Assert.Equal(
            [
                "ImportCaseItemChanges", "ImportCaseItems", "ImportCases",
                "Parties", "PartyBankAccounts", "PartyRoleAssignments", "ProductIdentifiers", "Products",
        "ProformaRevisionLines", "ProformaRevisionPaymentStages", "ProformaRevisions", "Proformas", "ProformaValidityChanges",
                "TradeBusinessProfileIncoterms", "TradeBusinessProfileVersions",
            ], tables);

            var history = await QueryStringsAsync(connection,
                "SELECT t.name FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id " +
                "WHERE s.name = 'dbo' AND t.name = '__TradeMigrationsHistory'", cancellationToken);
            Assert.Single(history);

            var indexes = await QueryStringsAsync(connection,
                "SELECT name FROM sys.indexes " +
                "WHERE is_unique = 1 AND is_primary_key = 0 AND is_unique_constraint = 0 " +
                "AND name LIKE 'UX[_]%' ORDER BY name", cancellationToken);
            Assert.Equal(
            [
                "UX_ImportCaseItemChanges_Tenant_Company_Case_Sequence",
                "UX_ImportCaseItems_Tenant_Company_Case_Line",
                "UX_ImportCases_Tenant_Company_Number",
                "UX_Parties_Company_Code_Active",
                "UX_PartyBankAccounts_Company_Bank_Account_Active",
                "UX_PartyBankAccounts_Company_Iban_Active",
                "UX_PartyRoleAssignments_Company_Party_Role_Active",
                "UX_ProductIdentifiers_Company_GTIN_Active",
                "UX_ProductIdentifiers_Company_IRC_Active",
                "UX_Products_Company_Code_Active",
                "UX_ProformaRevisionLines_Tenant_Company_Revision_Line",
                "UX_ProformaRevisionPaymentStages_Tenant_Company_Revision_Stage",
                "UX_ProformaRevisions_Tenant_Company_Proforma_Number",
                "UX_Proformas_Tenant_Company_Number",
                "UX_ProformaValidityChanges_Tenant_Company_Proforma_Sequence",
                "UX_TradeBusinessProfileIncoterms_Tenant_Company_Profile_Code",
                "UX_TradeBusinessProfileVersions_Tenant_Company_Version",
            ], indexes);

            var fks = await QueryStringsAsync(connection,
                "SELECT name FROM sys.foreign_keys WHERE name LIKE 'FK[_]Party%' OR name LIKE 'FK[_]ProductIdentifiers%' " +
                "OR name LIKE 'FK[_]ImportCase%' OR name LIKE 'FK[_]TradeBusinessProfile%'", cancellationToken);
            Assert.Equal(7, fks.Count);
            Assert.Contains("FK_PartyRoleAssignments_Parties_TenantId_CompanyId_PartyId", fks);
            Assert.Contains("FK_PartyBankAccounts_Parties_TenantId_CompanyId_PartyId", fks);
            Assert.Contains("FK_ProductIdentifiers_Products_TenantId_CompanyId_ProductId", fks);
            Assert.Contains("FK_ProductIdentifiers_Parties_TenantId_CompanyId_SupplierPartyId", fks);

            var tenant = Guid.NewGuid();
            var company = Guid.NewGuid();
            foreach (var table in new[] { "Parties", "Products" })
            {
                Assert.Equal(1, await InsertAsync(connection, table, tenant, company, "C1", false, cancellationToken));

                // Another company of the same tenant, and another tenant, may reuse the code.
                Assert.Equal(1, await InsertAsync(connection, table, tenant, Guid.NewGuid(), "C1", false, cancellationToken));
                Assert.Equal(1, await InsertAsync(connection, table, Guid.NewGuid(), Guid.NewGuid(), "C1", false, cancellationToken));

                // A second active row with the same (CompanyId, Code) is rejected (unique index violation).
                var duplicate = await Assert.ThrowsAsync<SqlException>(() =>
                    InsertAsync(connection, table, tenant, company, "C1", false, cancellationToken));
                Assert.Contains(duplicate.Errors.Cast<SqlError>(), error => error.Number is 2601 or 2627);

                // A soft-deleted duplicate is allowed.
                Assert.Equal(1, await InsertAsync(connection, table, tenant, company, "C1", true, cancellationToken));
            }
        }
        finally
        {
            await using var cleanup = CreateContext(name);
            await cleanup.Database.EnsureDeletedAsync(cancellationToken);
        }
    }
}
