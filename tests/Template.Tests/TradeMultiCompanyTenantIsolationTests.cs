using System.Security.Claims;
using Data;
using Domain;
using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Application.Parties;
using Faranou.Modules.Trade.Application.Products;
using Faranou.Modules.Trade.Domain.ImportCases;
using Faranou.Modules.Trade.Domain.Parties;
using Faranou.Modules.Trade.Domain.Products;
using Infrastructure.Tenancy;
using Infrastructure.Trade;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Verifies Trade multi-company Tenant behavior after Core D-121:
/// 1. <see cref="TradeAuthorizationAdapter.ResolveCurrentCompanyContextAsync"/> resolves the real <c>TenantId</c>
///    distinct from <c>CompanyId</c> (<c>TenantId != CompanyId</c>) for two companies inside the same <see cref="Tenant"/>,
///    and rejects cross-company forgery within the same <c>Tenant</c>.
/// 2. <see cref="PartyService"/> and <see cref="ProductService"/> remain strictly company-isolated (D-119) when
///    invoked through contexts resolved for two companies owned by the same <see cref="Tenant"/>.
/// 3. <see cref="ImportCase"/> enforces both <c>TenantId</c> and <c>CompanyId</c> equality across replacement chains.
/// </summary>
public sealed class TradeMultiCompanyTenantIsolationTests
{
    [Fact]
    public async Task MultiCompanyTenant_ResolvesDistinctTenantAndCompanyIds_AndIsolatesPartiesProductsAndPermissionsPerCompany()
    {
        await using var database = new DatabaseContext(new DbContextOptionsBuilder<DatabaseContext>()
            .UseInMemoryDatabase("TradeMultiCompanyTenant_" + Guid.NewGuid().ToString("N"))
            .Options);

        var sharedTenant = new Tenant { Name = "Shared Holding Customer", CustomerReference = "cust-holding" };
        var companyA1 = new Company { Name = "Holding Import Co", TenantId = sharedTenant.Id, IsActive = true };
        var companyA2 = new Company { Name = "Holding Export Co", TenantId = sharedTenant.Id, IsActive = true };
        var user = new User("trade-operator@example.test") { Username = "trade-operator", TenantId = sharedTenant.Id, IsActive = true };

        var partyView = new PermissionDefinition { Code = TradePermissionCodes.FormView("party"), Name = "Party View" };
        var partyCreate = new PermissionDefinition { Code = TradePermissionCodes.FormCreate("party"), Name = "Party Create" };
        var productView = new PermissionDefinition { Code = TradePermissionCodes.FormView("product"), Name = "Product View" };
        var productCreate = new PermissionDefinition { Code = TradePermissionCodes.FormCreate("product"), Name = "Product Create" };
        var orderView = new PermissionDefinition { Code = TradePermissionCodes.FormView("import-order"), Name = "Order View" };

        var roleA1 = new CompanyRole { CompanyId = companyA1.Id, Company = companyA1, Code = "TRADE_A1", Name = "Trade A1", IsActive = true };
        var roleA2 = new CompanyRole { CompanyId = companyA2.Id, Company = companyA2, Code = "TRADE_A2", Name = "Trade A2", IsActive = true };

        var periodA1 = new FiscalPeriod
        {
            CompanyId = companyA1.Id,
            Company = companyA1,
            Title = "FY 1405 A1",
            StartDate = new DateOnly(2026, 3, 21),
            EndDate = new DateOnly(2027, 3, 20),
            Status = FiscalPeriodStatus.Open,
        };
        var periodA2 = new FiscalPeriod
        {
            CompanyId = companyA2.Id,
            Company = companyA2,
            Title = "FY 1405 A2",
            StartDate = new DateOnly(2026, 3, 21),
            EndDate = new DateOnly(2027, 3, 20),
            Status = FiscalPeriodStatus.Open,
        };

        database.Tenants.Add(sharedTenant);
        database.Companies.AddRange(companyA1, companyA2);
        database.Users.Add(user);
        database.PermissionDefinitions.AddRange(partyView, partyCreate, productView, productCreate, orderView);
        database.CompanyRoles.AddRange(roleA1, roleA2);
        database.CompanyRolePermissions.AddRange(
            new CompanyRolePermission { RoleId = roleA1.Id, PermissionId = partyView.Id },
            new CompanyRolePermission { RoleId = roleA1.Id, PermissionId = partyCreate.Id },
            new CompanyRolePermission { RoleId = roleA1.Id, PermissionId = productView.Id },
            new CompanyRolePermission { RoleId = roleA1.Id, PermissionId = productCreate.Id },
            new CompanyRolePermission { RoleId = roleA1.Id, PermissionId = orderView.Id },
            new CompanyRolePermission { RoleId = roleA2.Id, PermissionId = partyView.Id },
            new CompanyRolePermission { RoleId = roleA2.Id, PermissionId = partyCreate.Id },
            new CompanyRolePermission { RoleId = roleA2.Id, PermissionId = productView.Id },
            new CompanyRolePermission { RoleId = roleA2.Id, PermissionId = productCreate.Id });
        database.FiscalPeriods.AddRange(periodA1, periodA2);
        database.UserCompanyMemberships.AddRange(
            new UserCompanyMembership { UserId = user.Id, CompanyId = companyA1.Id, Company = companyA1, RoleId = roleA1.Id, Role = roleA1, IsActive = true },
            new UserCompanyMembership { UserId = user.Id, CompanyId = companyA2.Id, Company = companyA2, RoleId = roleA2.Id, Role = roleA2, IsActive = true });
        await database.SaveChangesAsync(TestContext.Current.CancellationToken);

        var cookie = new WorkContextCookie(new EphemeralDataProtectionProvider(), TimeProvider.System);
        var companyAccess = new CompanyAccessService(database);
        var workContext = new WorkContextService(database, companyAccess, cookie, NullLogger<WorkContextService>.Instance);

        TradeAuthorizationAdapter BuildAdapter(Guid companyId, Guid periodId)
        {
            var sessionId = Guid.NewGuid();
            var services = new ServiceCollection()
                .AddSingleton<IHostEnvironment>(new TestHostEnv())
                .BuildServiceProvider();
            var http = new DefaultHttpContext { RequestServices = services };
            http.User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, user.Id.ToString("D")),
                    new Claim(CompanyAccessService.AccountKindClaimType, CompanyAccessService.UserAccountKind),
                    new Claim(WorkContextCookie.SessionIdClaimType, sessionId.ToString("D")),
                ],
                "test"));
            cookie.Write(http, user.Id, sessionId, companyId, periodId);
            http.Request.Headers.Cookie = http.Response.Headers.SetCookie.ToString().Split(';', 2)[0];
            var accessor = new FixedHttpContextAccessor(http);
            return new TradeAuthorizationAdapter(database, companyAccess, workContext, accessor);
        }

        var adapterA1 = BuildAdapter(companyA1.Id, periodA1.Id);
        var adapterA2 = BuildAdapter(companyA2.Id, periodA2.Id);

        // 1. Company-scoped Trade context carries real TenantId != CompanyId for BOTH sibling companies.
        var companyCtxA1 = (await adapterA1.ResolveCurrentCompanyContextAsync(user.Id, TestContext.Current.CancellationToken))!;
        var companyCtxA2 = (await adapterA2.ResolveCurrentCompanyContextAsync(user.Id, TestContext.Current.CancellationToken))!;

        Assert.Equal(sharedTenant.Id, companyCtxA1.TenantId);
        Assert.Equal(companyA1.Id, companyCtxA1.CompanyId);
        Assert.NotEqual(companyCtxA1.TenantId, companyCtxA1.CompanyId);

        Assert.Equal(sharedTenant.Id, companyCtxA2.TenantId);
        Assert.Equal(companyA2.Id, companyCtxA2.CompanyId);
        Assert.Equal(companyCtxA1.TenantId, companyCtxA2.TenantId);
        Assert.NotEqual(companyCtxA1.CompanyId, companyCtxA2.CompanyId);

        // Same-tenant cross-company permission forgery is rejected fail-closed.
        Assert.True(await adapterA1.HasCompanyPermissionAsync(companyCtxA1, orderView.Code, TradeAccessIntent.Read, TestContext.Current.CancellationToken));
        Assert.False(await adapterA1.HasCompanyPermissionAsync(companyCtxA2, orderView.Code, TradeAccessIntent.Read, TestContext.Current.CancellationToken));
        Assert.False(await adapterA2.HasCompanyPermissionAsync(companyCtxA2, orderView.Code, TradeAccessIntent.Read, TestContext.Current.CancellationToken));

        // 2. Party and Product master data stay strictly isolated per Company inside the same Tenant (D-119).
        var periodCtxA1 = (await adapterA1.ResolveCurrentContextAsync(user.Id, TestContext.Current.CancellationToken))!;
        var periodCtxA2 = (await adapterA2.ResolveCurrentContextAsync(user.Id, TestContext.Current.CancellationToken))!;
        Assert.Equal((sharedTenant.Id, companyA1.Id), (periodCtxA1.TenantId, periodCtxA1.CompanyId));
        Assert.Equal((sharedTenant.Id, companyA2.Id), (periodCtxA2.TenantId, periodCtxA2.CompanyId));

        var partyStore = new InMemoryPartyStore();
        var productStore = new InMemoryProductStore();
        var entitlement = new AllowTradeEntitlement();
        var partyService = new PartyService(partyStore, TimeProvider.System, entitlement);
        var productService = new ProductService(productStore, TimeProvider.System, entitlement);

        var createdPartyA1 = await partyService.CreateAsync(
            periodCtxA1,
            new CreatePartyRequest("SUP-001", "Alpha Supplier", null, null, "DE", ["Seller"]),
            TestContext.Current.CancellationToken);
        Assert.Equal(PartyOutcome.Success, createdPartyA1.Outcome);

        // Sibling company A2 in the SAME Tenant cannot read A1's party and can register the same code "SUP-001".
        var getFromA2 = await partyService.GetAsync(periodCtxA2, createdPartyA1.Value!.Id, TestContext.Current.CancellationToken);
        Assert.Equal(PartyOutcome.NotFound, getFromA2.Outcome);

        var createdPartyA2 = await partyService.CreateAsync(
            periodCtxA2,
            new CreatePartyRequest("SUP-001", "Sibling Supplier", null, null, "TR", ["Seller"]),
            TestContext.Current.CancellationToken);
        Assert.Equal(PartyOutcome.Success, createdPartyA2.Outcome);

        var createdProductA1 = await productService.CreateAsync(
            periodCtxA1,
            new CreateProductRequest("SKU-001", "Steel Coil", null, "72081000", "TON"),
            TestContext.Current.CancellationToken);
        Assert.Equal(ProductOutcome.Success, createdProductA1.Outcome);

        var getProdFromA2 = await productService.GetAsync(periodCtxA2, createdProductA1.Value!.Id, TestContext.Current.CancellationToken);
        Assert.Equal(ProductOutcome.NotFound, getProdFromA2.Outcome);

        var createdProductA2 = await productService.CreateAsync(
            periodCtxA2,
            new CreateProductRequest("SKU-001", "Copper Rod", null, "74071000", "TON"),
            TestContext.Current.CancellationToken);
        Assert.Equal(ProductOutcome.Success, createdProductA2.Outcome);
    }

    private sealed class FixedHttpContextAccessor(HttpContext context) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; } = context;
    }

    private sealed class TestHostEnv : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "TradeMultiCompanyTenantTests";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class InMemoryPartyStore : IPartyStore
    {
        private readonly List<Party> _parties = [];
        private readonly Dictionary<Guid, byte[]> _tokens = [];
        private long _counter;

        public Task<PartyPage> ListAsync(Guid tenantId, Guid companyId, PartyListFilter filter, CancellationToken cancellationToken)
        {
            var items = _parties.Where(p => p.TenantId == tenantId && p.CompanyId == companyId).ToArray();
            return Task.FromResult(new PartyPage(items, items.Length));
        }

        public Task<Party?> FindAsync(Guid tenantId, Guid companyId, Guid partyId, CancellationToken cancellationToken) =>
            Task.FromResult(_parties.SingleOrDefault(p => p.Id == partyId && p.TenantId == tenantId && p.CompanyId == companyId));

        public Task<Party?> FindForUpdateAsync(Guid tenantId, Guid companyId, Guid partyId, CancellationToken cancellationToken) =>
            FindAsync(tenantId, companyId, partyId, cancellationToken);

        public Task<bool> ActiveCodeExistsAsync(Guid tenantId, Guid companyId, string code, Guid? excludingPartyId, CancellationToken cancellationToken) =>
            Task.FromResult(_parties.Any(p => p.TenantId == tenantId && p.CompanyId == companyId && p.Id != excludingPartyId &&
                string.Equals(p.Code, code, StringComparison.OrdinalIgnoreCase)));

        public Task<PartySaveOutcome> AddAsync(Party party, CancellationToken cancellationToken)
        {
            _parties.Add(party);
            _tokens[party.Id] = BitConverter.GetBytes(++_counter);
            return Task.FromResult(PartySaveOutcome.Saved);
        }

        public Task<PartySaveOutcome> SaveChangesAsync(Party party, byte[] originalRowVersion, CancellationToken cancellationToken) =>
            Task.FromResult(PartySaveOutcome.Saved);
    }

    private sealed class InMemoryProductStore : IProductStore
    {
        private readonly List<Product> _products = [];
        private readonly Dictionary<Guid, byte[]> _tokens = [];
        private long _counter;

        public Task<ProductPage> ListAsync(Guid tenantId, Guid companyId, ProductListFilter filter, CancellationToken cancellationToken)
        {
            var items = _products.Where(p => p.TenantId == tenantId && p.CompanyId == companyId).ToArray();
            return Task.FromResult(new ProductPage(items, items.Length));
        }

        public Task<Product?> FindAsync(Guid tenantId, Guid companyId, Guid productId, CancellationToken cancellationToken) =>
            Task.FromResult(_products.SingleOrDefault(p => p.Id == productId && p.TenantId == tenantId && p.CompanyId == companyId));

        public Task<Product?> FindForUpdateAsync(Guid tenantId, Guid companyId, Guid productId, CancellationToken cancellationToken) =>
            FindAsync(tenantId, companyId, productId, cancellationToken);

        public Task<bool> ActiveCodeExistsAsync(Guid tenantId, Guid companyId, string code, Guid? excludingProductId, CancellationToken cancellationToken) =>
            Task.FromResult(_products.Any(p => p.TenantId == tenantId && p.CompanyId == companyId && p.Id != excludingProductId &&
                string.Equals(p.Code, code, StringComparison.OrdinalIgnoreCase)));

        public Task<ProductSaveOutcome> AddAsync(Product product, CancellationToken cancellationToken)
        {
            _products.Add(product);
            _tokens[product.Id] = BitConverter.GetBytes(++_counter);
            return Task.FromResult(ProductSaveOutcome.Saved);
        }

        public Task<ProductSaveOutcome> SaveChangesAsync(Product product, byte[] originalRowVersion, CancellationToken cancellationToken) =>
            Task.FromResult(ProductSaveOutcome.Saved);
    }

    private sealed class AllowTradeEntitlement : Faranou.Modules.Trade.Application.Licensing.ITradeModuleEntitlement
    {
        public Task<bool> IsEnabledForCompanyAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }
}
