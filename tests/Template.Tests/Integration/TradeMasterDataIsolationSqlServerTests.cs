using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Application.Licensing;
using Faranou.Modules.Trade.Application.Parties;
using Faranou.Modules.Trade.Application.Products;
using Faranou.Modules.Trade.Domain.Parties;
using Faranou.Modules.Trade.Domain.Products;
using Faranou.Modules.Trade.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// Tenant and company isolation of Party/Product on real SQL Server through the real services and stores, plus the
/// per-company unique indexes and the composite (TenantId, CompanyId, Id) foreign keys.
/// </summary>
public sealed class TradeMasterDataIsolationSqlServerTests
{
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid TenantOne = Guid.NewGuid();
    private static readonly Guid TenantTwo = Guid.NewGuid();
    private static readonly TradeAccessContext A1 = Context(TenantOne, Guid.NewGuid());
    private static readonly TradeAccessContext A2 = Context(TenantOne, Guid.NewGuid());
    private static readonly TradeAccessContext B1 = Context(TenantTwo, Guid.NewGuid());
    private static readonly TradeAccessContext WrongTenant = Context(TenantTwo, A1.CompanyId);
    private static readonly DateTime Now = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    private static TradeAccessContext Context(Guid tenant, Guid company) => new(User, tenant, company, Guid.NewGuid(), true);

    private sealed class Enabled : ITradeModuleEntitlement
    {
        public Task<bool> IsEnabledForCompanyAsync(Guid tenantId, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task WithDatabaseAsync(Func<ServiceProvider, Task> body)
    {
        Assert.SkipUnless(TradePartyTestSupport.SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var connection = new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString!)
        {
            InitialCatalog = "FaranouTests_TradeIso_" + Guid.NewGuid().ToString("N")[..12],
        }.ConnectionString;
        var services = new ServiceCollection();
        services.AddTradePersistence(connection);
        await using var provider = services.BuildServiceProvider();
        try
        {
            await InScope(provider, async s => { await s.GetRequiredService<TradeDbContext>().Database.MigrateAsync(Ct); return true; });
            await body(provider);
        }
        finally
        {
            await InScope(provider, s => s.GetRequiredService<TradeDbContext>().Database.EnsureDeletedAsync(Ct));
        }
    }

    private static async Task<T> InScope<T>(ServiceProvider provider, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = provider.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static Task<T> Parties<T>(ServiceProvider provider, Func<PartyService, Task<T>> action) =>
        InScope(provider, s => action(new PartyService(s.GetRequiredService<IPartyStore>(), TimeProvider.System, new Enabled())));

    private static Task<T> Products<T>(ServiceProvider provider, Func<ProductService, Task<T>> action) =>
        InScope(provider, s => action(new ProductService(s.GetRequiredService<IProductStore>(), TimeProvider.System, new Enabled())));

    private static CreatePartyRequest NewParty(string code) => new(code, "Legal " + code, null, null, null, ["Seller"]);

    private static CreateProductRequest NewProduct(string code) => new(code, "Name " + code, null, null, "TON");

    [Fact]
    public Task Party_AnotherCompanyOrTenantCannotListReadOrUpdate() => WithDatabaseAsync(async provider =>
    {
        var created = (await Parties(provider, s => s.CreateAsync(A1, NewParty("ISO-1"), Ct))).Value!;
        Task<string> State() => InScope(provider, async s =>
        {
            var db = s.GetRequiredService<TradeDbContext>();
            var row = await db.Parties.AsNoTracking().SingleAsync(item => item.Id == created.Id, Ct);
            return $"{row.TenantId}|{row.CompanyId}|{row.Code}|{row.LegalName}|{Convert.ToBase64String(row.RowVersion)}|{await db.PartyRoleAssignments.CountAsync(Ct)}";
        });
        var before = await State();
        Assert.StartsWith($"{TenantOne}|{A1.CompanyId}|ISO-1|", before);

        foreach (var foreign in new[] { A2, B1, WrongTenant })
        {
            var list = await Parties(provider, s => s.ListAsync(foreign, new PartyListQuery(null, null, null, 1, 20), Ct));
            Assert.Equal(PartyOutcome.Success, list.Outcome);
            Assert.Empty(list.Value!.Items);
            Assert.Equal(0, list.Value.TotalCount);
            Assert.Equal(PartyOutcome.NotFound, (await Parties(provider, s => s.GetAsync(foreign, created.Id, Ct))).Outcome);
            var update = await Parties(provider, s => s.UpdateAsync(
                foreign, created.Id, new UpdatePartyRequest("HIJACK", "Hijack", null, null, null, ["Carrier"], created.RowVersion), Ct));
            Assert.Equal(PartyOutcome.NotFound, update.Outcome);
        }

        Assert.Equal(before, await State());
        Assert.Equal(PartyOutcome.Success, (await Parties(provider, s => s.GetAsync(A1, created.Id, Ct))).Outcome);
    });

    [Fact]
    public Task Product_AnotherCompanyOrTenantCannotListReadOrUpdate() => WithDatabaseAsync(async provider =>
    {
        var created = (await Products(provider, s => s.CreateAsync(A1, NewProduct("ISO-1"), Ct))).Value!;
        Task<string> State() => InScope(provider, async s =>
        {
            var row = await s.GetRequiredService<TradeDbContext>().Products.AsNoTracking().SingleAsync(item => item.Id == created.Id, Ct);
            return $"{row.TenantId}|{row.CompanyId}|{row.Code}|{row.Name}|{Convert.ToBase64String(row.RowVersion)}";
        });
        var before = await State();
        Assert.StartsWith($"{TenantOne}|{A1.CompanyId}|ISO-1|", before);

        foreach (var foreign in new[] { A2, B1, WrongTenant })
        {
            var list = await Products(provider, s => s.ListAsync(foreign, new ProductListQuery(null, null, null, 1, 20), Ct));
            Assert.Equal(ProductOutcome.Success, list.Outcome);
            Assert.Empty(list.Value!.Items);
            Assert.Equal(0, list.Value.TotalCount);
            Assert.Equal(ProductOutcome.NotFound, (await Products(provider, s => s.GetAsync(foreign, created.Id, Ct))).Outcome);
            var update = await Products(provider, s => s.UpdateAsync(
                foreign, created.Id, new UpdateProductRequest("HIJACK", "Hijack", null, null, "TON", created.RowVersion), Ct));
            Assert.Equal(ProductOutcome.NotFound, update.Outcome);
        }

        Assert.Equal(before, await State());
        Assert.Equal(ProductOutcome.Success, (await Products(provider, s => s.GetAsync(A1, created.Id, Ct))).Outcome);
    });

    [Fact]
    public Task PartyAndProductCodes_AreUniqueInsideOneCompanyAndFreeAcrossCompanies() => WithDatabaseAsync(async provider =>
    {
        foreach (var context in new[] { A1, A2, B1 })
        {
            Assert.Equal(PartyOutcome.Success, (await Parties(provider, s => s.CreateAsync(context, NewParty("SAME"), Ct))).Outcome);
            Assert.Equal(ProductOutcome.Success, (await Products(provider, s => s.CreateAsync(context, NewProduct("SAME"), Ct))).Outcome);
        }

        Assert.Equal(PartyOutcome.DuplicateCode, (await Parties(provider, s => s.CreateAsync(A1, NewParty("same"), Ct))).Outcome);
        Assert.Equal(ProductOutcome.DuplicateCode, (await Products(provider, s => s.CreateAsync(A1, NewProduct("same"), Ct))).Outcome);

        // The database enforces it too (the pre-check bypassed).
        Assert.Equal(PartySaveOutcome.DuplicateCode, await InScope(provider, s => s.GetRequiredService<IPartyStore>()
            .AddAsync(new Party(A1.TenantId, A1.CompanyId, "SAME", "x", User, Now), Ct)));
        Assert.Equal(ProductSaveOutcome.DuplicateCode, await InScope(provider, s => s.GetRequiredService<IProductStore>()
            .AddAsync(new Product(A1.TenantId, A1.CompanyId, "SAME", "x", User, Now), Ct)));
    });

    private static Party PartyWithAccount(TradeAccessContext owner, string code, string bank, string account, string? iban)
    {
        var party = new Party(owner.TenantId, owner.CompanyId, code, "x", User, Now);
        party.AddBankAccount(bank, account, iban, "Holder", User, Now);
        return party;
    }

    private static Product ProductWithIdentifier(TradeAccessContext owner, string code, string? gtin, string? irc, Guid? supplier = null)
    {
        var product = new Product(owner.TenantId, owner.CompanyId, code, "x", User, Now);
        product.AddIdentifier(supplier, "SRC", "US", "T", gtin, irc, new DateOnly(2027, 1, 1), false, User, Now);
        return product;
    }

    private static Task<bool> Save(ServiceProvider provider, object entity) => InScope(provider, async s =>
    {
        var db = s.GetRequiredService<TradeDbContext>();
        db.Add(entity);
        await db.SaveChangesAsync(Ct);
        return true;
    });

    private static async Task AssertUniqueViolation(ServiceProvider provider, object entity, string index)
    {
        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => Save(provider, entity));
        var sql = Assert.IsType<SqlException>(failure.InnerException);
        Assert.Contains(sql.Number, new[] { 2601, 2627 });
        Assert.Contains(index, sql.Message);
    }

    [Fact]
    public Task IbanAndBankAccount_AreUniqueInsideOneCompanyAndFreeAcrossCompanies() => WithDatabaseAsync(async provider =>
    {
        const string iban = "TR120000000000000000000001";
        var index = 0;
        foreach (var owner in new[] { A1, A2, B1 })
            Assert.True(await Save(provider, PartyWithAccount(owner, $"P-{index++}", "Bank", "100", iban)));

        await AssertUniqueViolation(provider, PartyWithAccount(A1, "P-IBAN", "Other bank", "999", iban), "UX_PartyBankAccounts_Company_Iban_Active");
        await AssertUniqueViolation(provider, PartyWithAccount(A1, "P-ACC", "Bank", "100", null), "UX_PartyBankAccounts_Company_Bank_Account_Active");
    });

    [Fact]
    public Task GtinAndIrc_AreUniqueInsideOneCompanyAndFreeAcrossCompanies() => WithDatabaseAsync(async provider =>
    {
        const string gtin = "00012345678905";
        const string irc = "0012345678901234";
        var index = 0;
        foreach (var owner in new[] { A1, A2, B1 })
            Assert.True(await Save(provider, ProductWithIdentifier(owner, $"PR-{index++}", gtin, irc)));

        await AssertUniqueViolation(provider, ProductWithIdentifier(A1, "PR-GTIN", gtin, null), "UX_ProductIdentifiers_Company_GTIN_Active");
        await AssertUniqueViolation(provider, ProductWithIdentifier(A1, "PR-IRC", null, irc), "UX_ProductIdentifiers_Company_IRC_Active");
    });

    [Fact]
    public Task CompositeForeignKeys_RejectChildrenAndSupplierLinksCrossingCompanyOrTenant() => WithDatabaseAsync(async provider =>
    {
        var party = PartyWithAccount(A1, "P-1", "Bank", "100", null);
        party.AddRole(PartyRole.Seller, User, Now);
        await Save(provider, party);
        await Save(provider, ProductWithIdentifier(A1, "PR-1", "00012345678905", null, party.Id));
        var sibling = new Party(A2.TenantId, A2.CompanyId, "S-2", "x", User, Now);
        await Save(provider, sibling);
        var foreignTenantParty = new Party(B1.TenantId, B1.CompanyId, "S-3", "x", User, Now);
        await Save(provider, foreignTenantParty);

        async Task Rejected(FormattableString sql, string foreignKey)
        {
            var failure = await Assert.ThrowsAsync<SqlException>(() => InScope(provider, s =>
                s.GetRequiredService<TradeDbContext>().Database.ExecuteSqlAsync(sql, Ct)));
            Assert.Equal(547, failure.Number);
            Assert.Contains(foreignKey, failure.Message);
        }

        const string roleFk = "FK_PartyRoleAssignments_Parties_TenantId_CompanyId_PartyId";
        const string bankFk = "FK_PartyBankAccounts_Parties_TenantId_CompanyId_PartyId";
        const string productFk = "FK_ProductIdentifiers_Products_TenantId_CompanyId_ProductId";
        const string supplierFk = "FK_ProductIdentifiers_Parties_TenantId_CompanyId_SupplierPartyId";
        await Rejected($"UPDATE trade.PartyRoleAssignments SET CompanyId = {A2.CompanyId}", roleFk);
        await Rejected($"UPDATE trade.PartyRoleAssignments SET TenantId = {TenantTwo}", roleFk);
        await Rejected($"UPDATE trade.PartyBankAccounts SET CompanyId = {A2.CompanyId}", bankFk);
        await Rejected($"UPDATE trade.PartyBankAccounts SET TenantId = {TenantTwo}", bankFk);
        await Rejected($"UPDATE trade.PartyBankAccounts SET PartyId = {sibling.Id}", bankFk);
        await Rejected($"UPDATE trade.ProductIdentifiers SET SupplierPartyId = {sibling.Id}", supplierFk);
        await Rejected($"UPDATE trade.ProductIdentifiers SET SupplierPartyId = {foreignTenantParty.Id}", supplierFk);
        // Without a supplier link only the product key can reject the move.
        await InScope(provider, s => s.GetRequiredService<TradeDbContext>().Database
            .ExecuteSqlAsync($"UPDATE trade.ProductIdentifiers SET SupplierPartyId = NULL", Ct));
        await Rejected($"UPDATE trade.ProductIdentifiers SET CompanyId = {A2.CompanyId}", productFk);
        await Rejected($"UPDATE trade.ProductIdentifiers SET TenantId = {TenantTwo}", productFk);
    });
}
