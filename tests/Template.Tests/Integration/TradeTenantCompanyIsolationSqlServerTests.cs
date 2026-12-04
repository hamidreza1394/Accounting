using System.Security.Claims;
using Data;
using Domain;
using Faranou.Modules.Trade.Application.Authorization;
using Infrastructure.Tenancy;
using Infrastructure.Trade;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// M-4 of <c>docs/TRADE_S3_START_GATES.md</c>: the two-company/two-tenant isolation evidence that
/// <see cref="TradeMultiCompanyTenantIsolationTests"/> could only produce InMemory, now on real SQL
/// Server with the full Core schema (Tenants, <c>Companies.TenantId</c>, tenant-scoped users, D-118).
/// No Trade schema is touched: the adapter paths under test read only the Core database, so this pins
/// the runtime behavior the Trade migration will build on — D-092 fallback included — without any new
/// column, migration or backfill (TRADE_TENANT_COMPANY_MIGRATION_PLAN.md §۵ rules).
/// </summary>
/// <remarks>
/// Scenarios (matrix §۵.۲ of the migration plan, items 2, 3, 9, 10, 11 on the resolution layer):
/// backfilled sibling companies resolve distinct dual identifiers inside one tenant; a company of a
/// second tenant is unreachable for a tenant-scoped user (cookie forgery returns null, not data);
/// permission checks stay keyed by <see cref="TradeCompanyAccessContext.CompanyId"/> with the
/// fail-closed not-resolved-in-this-request rejection; and pre-backfill companies (TenantId = NULL)
/// keep the documented <c>TenantId = CompanyId</c> fallback without letting two tenantless companies
/// share an isolation boundary.
/// </remarks>
public sealed class TradeTenantCompanyIsolationSqlServerTests
{
    private static readonly DateOnly PeriodStart = new(2026, 3, 21);
    private static readonly DateOnly PeriodEnd = new(2027, 3, 20);

    private static bool SqlServerAvailable()
    {
        if (IntegrationDatabase.UsesSqlServer)
        {
            return true;
        }

        if (Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
        {
            throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");
        }

        return false;
    }

    private static string ConnectionFor(string databaseName) =>
        new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString!)
        {
            InitialCatalog = databaseName,
        }.ConnectionString;

    private static DatabaseContext CreateContext(string databaseName) =>
        new(new DbContextOptionsBuilder<DatabaseContext>()
            .UseSqlServer(ConnectionFor(databaseName), sql => sql.MigrationsAssembly(typeof(DatabaseContext).Assembly.FullName))
            .Options);

    private static async Task WithDisposableDatabaseAsync(Func<string, Task> body)
    {
        TenantMigrationSqlServerValidationTests.Target.Validate(IntegrationDatabase.SqlServerConnectionString!);
        var databaseName = "FaranouTests_TradeTenantIso_" + Guid.NewGuid().ToString("N")[..12];

        var masterBuilder = new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString)
        {
            InitialCatalog = "master",
        };
        await using (var master = new SqlConnection(masterBuilder.ConnectionString))
        {
            await master.OpenAsync(TestContext.Current.CancellationToken);
            await using var create = new SqlCommand($"CREATE DATABASE [{databaseName}];", master);
            await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        try
        {
            await body(databaseName);
        }
        finally
        {
            await using var master = new SqlConnection(masterBuilder.ConnectionString);
            await master.OpenAsync(TestContext.Current.CancellationToken);
            await using var drop = new SqlCommand(
                "IF DB_ID(@name) IS NOT NULL BEGIN " +
                "ALTER DATABASE [" + databaseName + "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; " +
                "DROP DATABASE [" + databaseName + "]; END",
                master);
            drop.Parameters.AddWithValue("@name", databaseName);
            await drop.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task BackfilledSiblingCompanies_ResolveDistinctDualIdentifiers_AndRejectSameTenantAndCrossTenantForgery()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithDisposableDatabaseAsync(async databaseName =>
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var partyView = TradePermissionCodes.FormView("party");
            var orderView = TradePermissionCodes.FormView("import-order");

            await using (var setup = CreateContext(databaseName))
            {
                await setup.Database.MigrateAsync(cancellationToken);

                var tenantA = new Tenant { Name = "Holding Customer A", CustomerReference = "ref-trade-iso-a" };
                var tenantB = new Tenant { Name = "Independent Customer B", CustomerReference = "ref-trade-iso-b" };
                await setup.Tenants.AddRangeAsync([tenantA, tenantB], cancellationToken);
                await setup.SaveChangesAsync(cancellationToken);

                var companyA1 = new Company { Name = "Holding Import Co", TenantId = tenantA.Id, IsActive = true };
                var companyA2 = new Company { Name = "Holding Export Co", TenantId = tenantA.Id, IsActive = true };
                var companyB1 = new Company { Name = "Independent Import Co", TenantId = tenantB.Id, IsActive = true };
                var roleA1 = new CompanyRole { CompanyId = companyA1.Id, Company = companyA1, Code = "TRADE_A1", Name = "Trade A1", IsActive = true };
                var roleA2 = new CompanyRole { CompanyId = companyA2.Id, Company = companyA2, Code = "TRADE_A2", Name = "Trade A2", IsActive = true };
                var roleB1 = new CompanyRole { CompanyId = companyB1.Id, Company = companyB1, Code = "TRADE_B1", Name = "Trade B1", IsActive = true };

                // The migration-seeded Trade catalog (20261031140000_SeedTradePermissionCatalog) already
                // carries 'trade.form.party.view' on a migrated SQL Server database; inserting it again
                // would violate IX_PermissionDefinitions_Code. The seeded definition is reused, and only
                // catalog-absent codes (import-order) are added by this test.
                var partyViewPermission = await setup.PermissionDefinitions
                    .SingleAsync(permission => permission.Code == partyView, cancellationToken);
                var orderViewPermission = new PermissionDefinition { Code = orderView, Name = orderView };
                var userA = new User("iso-a@example.test") { Username = "iso-a", TenantId = tenantA.Id, IsActive = true };
                var userB = new User("iso-b@example.test") { Username = "iso-b", TenantId = tenantB.Id, IsActive = true };

                setup.Companies.AddRange([companyA1, companyA2, companyB1]);
                setup.CompanyRoles.AddRange([roleA1, roleA2, roleB1]);
                setup.PermissionDefinitions.Add(orderViewPermission);
                setup.Users.AddRange([userA, userB]);
                await setup.SaveChangesAsync(cancellationToken);

                setup.CompanyRolePermissions.AddRange(
                    new CompanyRolePermission { RoleId = roleA1.Id, PermissionId = partyViewPermission.Id },
                    new CompanyRolePermission { RoleId = roleA1.Id, PermissionId = orderViewPermission.Id },
                    new CompanyRolePermission { RoleId = roleA2.Id, PermissionId = partyViewPermission.Id },
                    new CompanyRolePermission { RoleId = roleB1.Id, PermissionId = partyViewPermission.Id });
                setup.UserCompanyMemberships.AddRange(
                    new UserCompanyMembership { UserId = userA.Id, CompanyId = companyA1.Id, Company = companyA1, RoleId = roleA1.Id, Role = roleA1, IsActive = true },
                    new UserCompanyMembership { UserId = userA.Id, CompanyId = companyA2.Id, Company = companyA2, RoleId = roleA2.Id, Role = roleA2, IsActive = true },
                    new UserCompanyMembership { UserId = userB.Id, CompanyId = companyB1.Id, Company = companyB1, RoleId = roleB1.Id, Role = roleB1, IsActive = true });
                var periodA1 = new FiscalPeriod { CompanyId = companyA1.Id, Company = companyA1, Title = "FY A1", StartDate = PeriodStart, EndDate = PeriodEnd, Status = FiscalPeriodStatus.Open };
                var periodA2 = new FiscalPeriod { CompanyId = companyA2.Id, Company = companyA2, Title = "FY A2", StartDate = PeriodStart, EndDate = PeriodEnd, Status = FiscalPeriodStatus.Open };
                var periodB1 = new FiscalPeriod { CompanyId = companyB1.Id, Company = companyB1, Title = "FY B1", StartDate = PeriodStart, EndDate = PeriodEnd, Status = FiscalPeriodStatus.Open };
                setup.FiscalPeriods.AddRange([periodA1, periodA2, periodB1]);
                await setup.SaveChangesAsync(cancellationToken);

                var adapterA1 = BuildAdapter(setup, userA.Id, companyA1.Id, periodA1.Id);
                var adapterA2 = BuildAdapter(setup, userA.Id, companyA2.Id, periodA2.Id);
                var adapterB1 = BuildAdapter(setup, userB.Id, companyB1.Id, periodB1.Id);

                var contextA1 = (await adapterA1.ResolveCurrentCompanyContextAsync(userA.Id, cancellationToken))!;
                var contextA2 = (await adapterA2.ResolveCurrentCompanyContextAsync(userA.Id, cancellationToken))!;
                var contextB1 = (await adapterB1.ResolveCurrentCompanyContextAsync(userB.Id, cancellationToken))!;

                Assert.Equal(tenantA.Id, contextA1.TenantId);
                Assert.Equal(companyA1.Id, contextA1.CompanyId);
                Assert.NotEqual(contextA1.TenantId, contextA1.CompanyId);
                Assert.Equal(tenantA.Id, contextA2.TenantId);
                Assert.Equal(companyA2.Id, contextA2.CompanyId);
                Assert.Equal(contextA1.TenantId, contextA2.TenantId);
                Assert.NotEqual(contextA1.CompanyId, contextA2.CompanyId);
                Assert.Equal(tenantB.Id, contextB1.TenantId);
                Assert.Equal(companyB1.Id, contextB1.CompanyId);
                Assert.NotEqual(contextA1.TenantId, contextB1.TenantId);

                Assert.True(await adapterA1.HasCompanyPermissionAsync(contextA1, orderView, TradeAccessIntent.Read, cancellationToken));
                Assert.False(await adapterA2.HasCompanyPermissionAsync(contextA2, orderView, TradeAccessIntent.Read, cancellationToken));
                Assert.False(await adapterA2.HasCompanyPermissionAsync(contextA1, orderView, TradeAccessIntent.Read, cancellationToken));

                var forgedAdapter = BuildAdapter(setup, userA.Id, companyB1.Id, periodB1.Id);
                Assert.Null(await forgedAdapter.ResolveCurrentCompanyContextAsync(userA.Id, cancellationToken));
            }
        });
    }

    [Fact]
    public async Task PreBackfillTenantlessCompanies_FallBackToLegacyTenantIdentity_AndStayFailClosedAcrossCompanies()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithDisposableDatabaseAsync(async databaseName =>
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var partyView = TradePermissionCodes.FormView("party");

            await using (var setup = CreateContext(databaseName))
            {
                await setup.Database.MigrateAsync(cancellationToken);

                var companyC1 = new Company { Name = "Legacy Import Co", TenantId = null, IsActive = true };
                var companyC2 = new Company { Name = "Legacy Export Co", TenantId = null, IsActive = true };
                var roleC1 = new CompanyRole { CompanyId = companyC1.Id, Company = companyC1, Code = "TRADE_C1", Name = "Trade C1", IsActive = true };
                var roleC2 = new CompanyRole { CompanyId = companyC2.Id, Company = companyC2, Code = "TRADE_C2", Name = "Trade C2", IsActive = true };
                // Reuse the migration-seeded 'trade.form.party.view' definition (20261031140000): a second
                // insert of the same code would violate IX_PermissionDefinitions_Code on real SQL Server.
                var permission = await setup.PermissionDefinitions
                    .SingleAsync(item => item.Code == partyView, cancellationToken);
                var user = new User("iso-legacy@example.test") { Username = "iso-legacy", TenantId = null, IsActive = true };

                setup.Companies.AddRange([companyC1, companyC2]);
                setup.CompanyRoles.AddRange([roleC1, roleC2]);
                setup.Users.Add(user);
                await setup.SaveChangesAsync(cancellationToken);

                setup.CompanyRolePermissions.AddRange(
                    new CompanyRolePermission { RoleId = roleC1.Id, PermissionId = permission.Id },
                    new CompanyRolePermission { RoleId = roleC2.Id, PermissionId = permission.Id });
                setup.UserCompanyMemberships.AddRange(
                    new UserCompanyMembership { UserId = user.Id, CompanyId = companyC1.Id, Company = companyC1, RoleId = roleC1.Id, Role = roleC1, IsActive = true },
                    new UserCompanyMembership { UserId = user.Id, CompanyId = companyC2.Id, Company = companyC2, RoleId = roleC2.Id, Role = roleC2, IsActive = true });
                var periodC1 = new FiscalPeriod { CompanyId = companyC1.Id, Company = companyC1, Title = "FY C1", StartDate = PeriodStart, EndDate = PeriodEnd, Status = FiscalPeriodStatus.Open };
                var periodC2 = new FiscalPeriod { CompanyId = companyC2.Id, Company = companyC2, Title = "FY C2", StartDate = PeriodStart, EndDate = PeriodEnd, Status = FiscalPeriodStatus.Open };
                setup.FiscalPeriods.AddRange([periodC1, periodC2]);
                await setup.SaveChangesAsync(cancellationToken);

                var adapterC1 = BuildAdapter(setup, user.Id, companyC1.Id, periodC1.Id);
                var adapterC2 = BuildAdapter(setup, user.Id, companyC2.Id, periodC2.Id);
                var contextC1 = (await adapterC1.ResolveCurrentCompanyContextAsync(user.Id, cancellationToken))!;
                var contextC2 = (await adapterC2.ResolveCurrentCompanyContextAsync(user.Id, cancellationToken))!;

                Assert.Equal(companyC1.Id, contextC1.TenantId);
                Assert.Equal(companyC1.Id, contextC1.CompanyId);
                Assert.Equal(companyC2.Id, contextC2.TenantId);
                Assert.Equal(companyC2.Id, contextC2.CompanyId);
                Assert.NotEqual(contextC1.TenantId, contextC2.TenantId);

                Assert.True(await adapterC1.HasCompanyPermissionAsync(contextC1, partyView, TradeAccessIntent.Read, cancellationToken));
                Assert.True(await adapterC2.HasCompanyPermissionAsync(contextC2, partyView, TradeAccessIntent.Read, cancellationToken));
                Assert.False(await adapterC2.HasCompanyPermissionAsync(contextC1, partyView, TradeAccessIntent.Read, cancellationToken));
            }
        });
    }

    private static TradeAuthorizationAdapter BuildAdapter(DatabaseContext database, Guid userId, Guid companyId, Guid periodId)
    {
        var cookie = new WorkContextCookie(new EphemeralDataProtectionProvider(), TimeProvider.System);
        var companyAccess = new CompanyAccessService(database);
        var workContext = new WorkContextService(database, companyAccess, cookie, NullLogger<WorkContextService>.Instance);
        var sessionId = Guid.NewGuid();
        var services = new ServiceCollection()
            .AddSingleton<IHostEnvironment>(new TestHostEnv())
            .BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        http.User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, userId.ToString("D")),
                new Claim(CompanyAccessService.AccountKindClaimType, CompanyAccessService.UserAccountKind),
                new Claim(WorkContextCookie.SessionIdClaimType, sessionId.ToString("D")),
            ],
            "test"));
        cookie.Write(http, userId, sessionId, companyId, periodId);
        http.Request.Headers.Cookie = http.Response.Headers.SetCookie.ToString().Split(';', 2)[0];
        var accessor = new FixedHttpContextAccessor(http);
        return new TradeAuthorizationAdapter(database, companyAccess, workContext, accessor);
    }

    private sealed class FixedHttpContextAccessor(HttpContext context) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; } = context;
    }

    private sealed class TestHostEnv : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "TradeTenantCompanyIsolationSqlServerTests";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
