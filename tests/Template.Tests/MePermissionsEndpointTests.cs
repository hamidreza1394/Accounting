using System.Security.Claims;
using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Access;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Infrastructure.Security;
using Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Template.Tests;

public sealed class MePermissionsEndpointTests
{
    private const string InstallationId = "install-me-permissions-01";

    [Fact]
    public async Task SelectedCompanyReturnsCompanyBoundedPermissionsFromFreshDatabaseState()
    {
        await using var fixture = await Fixture.CreateAsync();
        var user = fixture.AddUser("operator", isAdmin: false);
        var session = fixture.AddSession(user);
        var companyA = fixture.AddCompany("A", "شرکت الف");
        var companyB = fixture.AddCompany("B", "شرکت ب");
        var roleA = fixture.AddCompanyRole("OPER", companyA);
        var roleB = fixture.AddCompanyRole("ADMIN", companyB);
        fixture.AddPermission(roleA, "users.list");
        fixture.AddPermission(roleA, "hr.employees.list");
        fixture.AddPermission(roleB, "users.delete");
        fixture.AddMembership(user, companyA, roleA);
        fixture.AddMembership(user, companyB, roleB);
        var periodA = fixture.AddFiscalPeriod(companyA);
        await fixture.Database.SaveChangesAsync();

        var httpContext = fixture.CreateContextWithSelection(user.Id, session.Id, companyA.Id, periodA.Id);
        var principal = CreatePrincipal(user.Id, session.Id, Constants.Role.Admin);

        var result = await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
            httpContext,
            principal,
            fixture.Database,
            fixture.CompanyAccess,
            fixture.WorkContext,
            fixture.ModuleActivation,
            cancellationToken: CancellationToken.None);

        var ok = Assert.IsType<Ok<Server.Api.MePermissionsResponse>>(result);
        Assert.False(ok.Value!.IsInstallationAdministrator);
        Assert.NotNull(ok.Value.Company);
        Assert.Equal(companyA.Id, ok.Value.Company!.Id);
        Assert.Equal(["hr.employees.list", "users.list"], ok.Value.Company.PermissionCodes);
        Assert.Empty(ok.Value.Company.EnabledModules!);
        Assert.Equal("no-store", httpContext.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task MissingOrInvalidWorkContextReturnsNullCompanyWithoutFallingBackToAnotherMembership()
    {
        await using var fixture = await Fixture.CreateAsync();
        var user = fixture.AddUser("admin", isAdmin: true);
        var session = fixture.AddSession(user);
        var company = fixture.AddCompany("A", "شرکت الف");
        var role = fixture.AddCompanyRole("ADMIN", company);
        fixture.AddPermission(role, "users.list");
        fixture.AddMembership(user, company, role);
        await fixture.Database.SaveChangesAsync();

        var httpContext = fixture.CreateHttpContext();
        var principal = CreatePrincipal(user.Id, session.Id, Constants.Role.User);

        var result = await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
            httpContext,
            principal,
            fixture.Database,
            fixture.CompanyAccess,
            fixture.WorkContext,
            fixture.ModuleActivation,
            cancellationToken: CancellationToken.None);

        var ok = Assert.IsType<Ok<Server.Api.MePermissionsResponse>>(result);
        Assert.True(ok.Value!.IsInstallationAdministrator);
        Assert.Null(ok.Value.Company);
    }

    [Fact]
    public async Task RevokedMembershipImmediatelyRemovesCompanyPermissionsWithoutSessionRefresh()
    {
        await using var fixture = await Fixture.CreateAsync();
        var user = fixture.AddUser("operator", isAdmin: false);
        var session = fixture.AddSession(user);
        var company = fixture.AddCompany("A", "شرکت الف");
        var role = fixture.AddCompanyRole("OPER", company);
        fixture.AddPermission(role, "users.list");
        var membership = fixture.AddMembership(user, company, role);
        var period = fixture.AddFiscalPeriod(company);
        await fixture.Database.SaveChangesAsync();

        var httpContext = fixture.CreateContextWithSelection(user.Id, session.Id, company.Id, period.Id);
        var principal = CreatePrincipal(user.Id, session.Id, Constants.Role.User);

        membership.IsActive = false;
        await fixture.Database.SaveChangesAsync();

        var result = await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
            httpContext,
            principal,
            fixture.Database,
            fixture.CompanyAccess,
            fixture.WorkContext,
            fixture.ModuleActivation,
            cancellationToken: CancellationToken.None);

        var ok = Assert.IsType<Ok<Server.Api.MePermissionsResponse>>(result);
        Assert.Null(ok.Value!.Company);
    }

    [Fact]
    public async Task DeactivatingInstallationAdminRoleImmediatelyFlipsFlagEvenWithAdminClaim()
    {
        await using var fixture = await Fixture.CreateAsync();
        var user = fixture.AddUser("admin", isAdmin: true);
        var session = fixture.AddSession(user);
        await fixture.Database.SaveChangesAsync();

        var principal = CreatePrincipal(user.Id, session.Id, Constants.Role.Admin);

        var activeResult = await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
            fixture.CreateHttpContext(),
            principal,
            fixture.Database,
            fixture.CompanyAccess,
            fixture.WorkContext,
            fixture.ModuleActivation,
            cancellationToken: CancellationToken.None);
        Assert.True(Assert.IsType<Ok<Server.Api.MePermissionsResponse>>(activeResult).Value!.IsInstallationAdministrator);

        user.Role!.IsActive = false;
        await fixture.Database.SaveChangesAsync();

        var inactiveResult = await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
            fixture.CreateHttpContext(),
            principal,
            fixture.Database,
            fixture.CompanyAccess,
            fixture.WorkContext,
            fixture.ModuleActivation,
            cancellationToken: CancellationToken.None);
        Assert.False(Assert.IsType<Ok<Server.Api.MePermissionsResponse>>(inactiveResult).Value!.IsInstallationAdministrator);
    }

    [Fact]
    public async Task InactiveUserAccountReturnsUnauthorizedEvenWithPrincipal()
    {
        await using var fixture = await Fixture.CreateAsync();
        var user = fixture.AddUser("disabled", isAdmin: false, isActive: false);
        var session = fixture.AddSession(user);
        await fixture.Database.SaveChangesAsync();

        var result = await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
            fixture.CreateHttpContext(),
            CreatePrincipal(user.Id, session.Id, Constants.Role.User),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.WorkContext,
            fixture.ModuleActivation,
            cancellationToken: CancellationToken.None);

        Assert.IsType<UnauthorizedHttpResult>(result);
    }

    [Fact]
    public async Task ModuleGatedPermissionsAreFilteredByLicenseAndCompanyActivation_WithoutMutatingRoleGrants()
    {
        await using var fixture = await Fixture.CreateAsync();
        var user = fixture.AddUser("operator", isAdmin: false);
        var session = fixture.AddSession(user);
        var company = fixture.AddCompany("A", "شرکت الف");
        fixture.Database.CompanySetupRecords.Add(new CompanySetupRecord
        {
            CompanyId = company.Id,
            CompanyReference = "comp-ref-a",
            InstallationId = InstallationId,
            CreatedAtUtc = DateTime.UtcNow,
        });
        var role = fixture.AddCompanyRole("OPER", company);
        fixture.AddPermission(role, "users.list");
        fixture.AddPermission(role, "hr.employees.list");
        fixture.AddPermission(role, "finance.invoice.create");
        fixture.AddPermission(role, "sales.order.create");
        fixture.AddPermission(role, "trade.form.party.view");
        fixture.AddMembership(user, company, role);
        var period = fixture.AddFiscalPeriod(company);
        await fixture.Database.SaveChangesAsync();

        var principal = CreatePrincipal(user.Id, session.Id, Constants.Role.User);

        // 1. Unlicensed: only core permissions are surfaced; module-gated permissions are stripped.
        var unlicensed = Assert.IsType<Ok<Server.Api.MePermissionsResponse>>(
            await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
                fixture.CreateContextWithSelection(user.Id, session.Id, company.Id, period.Id),
                principal,
                fixture.Database,
                fixture.CompanyAccess,
                fixture.WorkContext,
                fixture.ModuleActivation,
                cancellationToken: CancellationToken.None));
        Assert.Equal(["hr.employees.list", "users.list"], unlicensed.Value!.Company!.PermissionCodes);
        Assert.Empty(unlicensed.Value.Company.EnabledModules!);

        // 2. License entitles [finance, TRADE_IMPORT], and only [finance] is enabled in CompanyModuleActivations.
        fixture.SetLicense("comp-ref-a", [CompanyModuleSubsystems.Finance, CompanyModuleSubsystems.TradeImport]);
        fixture.Database.CompanyModuleActivations.Add(new CompanyModuleActivation
        {
            Id = Guid.NewGuid(),
            CompanyId = company.Id,
            SubsystemCode = CompanyModuleSubsystems.Finance,
            IsEnabled = true,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
        });
        await fixture.Database.SaveChangesAsync();

        var financeOnly = Assert.IsType<Ok<Server.Api.MePermissionsResponse>>(
            await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
                fixture.CreateContextWithSelection(user.Id, session.Id, company.Id, period.Id),
                principal,
                fixture.Database,
                fixture.CompanyAccess,
                fixture.WorkContext,
                fixture.ModuleActivation,
                cancellationToken: CancellationToken.None));
        Assert.Equal(
            ["finance.invoice.create", "hr.employees.list", "users.list"],
            financeOnly.Value!.Company!.PermissionCodes);
        Assert.Equal([CompanyModuleSubsystems.Finance], financeOnly.Value.Company.EnabledModules);
        var tradeProjection = Assert.Single(
            financeOnly.Value.Company.Modules!,
            m => m.SubsystemCode == CompanyModuleSubsystems.TradeImport);
        Assert.True(tradeProjection.IsLicenseEntitled);
        Assert.False(tradeProjection.IsActivatedInCompany);
        Assert.False(tradeProjection.IsEffectivelyEnabled);

        // 3. Enabling TRADE_IMPORT immediately exposes trade.form.party.view while sales.order.create stays excluded.
        fixture.Database.CompanyModuleActivations.Add(new CompanyModuleActivation
        {
            Id = Guid.NewGuid(),
            CompanyId = company.Id,
            SubsystemCode = CompanyModuleSubsystems.TradeImport,
            IsEnabled = true,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
        });
        await fixture.Database.SaveChangesAsync();

        var financeAndTrade = Assert.IsType<Ok<Server.Api.MePermissionsResponse>>(
            await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
                fixture.CreateContextWithSelection(user.Id, session.Id, company.Id, period.Id),
                principal,
                fixture.Database,
                fixture.CompanyAccess,
                fixture.WorkContext,
                fixture.ModuleActivation,
                cancellationToken: CancellationToken.None));
        Assert.Equal(
            ["finance.invoice.create", "hr.employees.list", "trade.form.party.view", "users.list"],
            financeAndTrade.Value!.Company!.PermissionCodes);
        Assert.Equal(
            [CompanyModuleSubsystems.Finance, CompanyModuleSubsystems.TradeImport],
            financeAndTrade.Value.Company.EnabledModules);

        // Raw role grants on CompanyAccessService remain untouched (D-074 §1).
        var rawGranted = await fixture.CompanyAccess.GetGrantedPermissionCodesAsync(
            user.Id, company.Id, CancellationToken.None);
        Assert.Contains("sales.order.create", rawGranted);
    }

    [Fact]
    public async Task UnresolvedTenantHostReturnsNotFound()
    {
        await using var fixture = await Fixture.CreateAsync();
        var user = fixture.AddUser("operator", isAdmin: false);
        var session = fixture.AddSession(user);
        await fixture.Database.SaveChangesAsync();

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Tenancy:ResolveFromRequestHost"] = "true",
                ["Tenancy:TrustedHosts:0"] = "erp.example.test",
            })
            .Build();
        var resolver = new TrustedTenantResolver(fixture.Database, config);

        var httpContext = fixture.CreateHttpContext();
        httpContext.Request.Host = new HostString("unknown.example.test");

        var result = await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
            httpContext,
            CreatePrincipal(user.Id, session.Id, Constants.Role.User),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.WorkContext,
            fixture.ModuleActivation,
            resolver,
            CancellationToken.None);

        Assert.IsType<NotFound>(result);
        Assert.Equal("no-store", httpContext.Response.Headers.CacheControl.ToString());
    }

    private static ClaimsPrincipal CreatePrincipal(Guid userId, Guid sessionId, string claimedRole)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, userId.ToString("D")),
            new Claim(ClaimTypes.Name, "user"),
            new Claim(ClaimTypes.Role, claimedRole),
            new Claim(CompanyAccessService.AccountKindClaimType, CompanyAccessService.UserAccountKind),
            new Claim(UserSessionClaims.SessionId, sessionId.ToString("D")),
        ], CookieAuthenticationDefaults.AuthenticationScheme);

        return new ClaimsPrincipal(identity);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ServiceProvider _services;
        private readonly WorkContextCookie _cookie;
        private readonly MutableLicenseEvaluator _licenseEvaluator;

        private Fixture(
            Data.DatabaseContext database,
            CompanyAccessService companyAccess,
            WorkContextService workContext,
            CompanyModuleActivationService moduleActivation,
            MutableLicenseEvaluator licenseEvaluator,
            WorkContextCookie cookie,
            ServiceProvider services)
        {
            Database = database;
            CompanyAccess = companyAccess;
            WorkContext = workContext;
            ModuleActivation = moduleActivation;
            _licenseEvaluator = licenseEvaluator;
            _cookie = cookie;
            _services = services;
        }

        public Data.DatabaseContext Database { get; }
        public CompanyAccessService CompanyAccess { get; }
        public WorkContextService WorkContext { get; }
        public CompanyModuleActivationService ModuleActivation { get; }

        public static Task<Fixture> CreateAsync()
        {
            var dbOptions = new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase($"me-permissions-{Guid.NewGuid():N}")
                .Options;
            var database = new Data.DatabaseContext(dbOptions);
            var companyAccess = new CompanyAccessService(database);
            var cookie = new WorkContextCookie(
                DataProtectionProvider.Create("Template.Tests"),
                new TestHostEnvironment());
            var workContext = new WorkContextService(database, companyAccess, cookie);
            var licenseEvaluator = new MutableLicenseEvaluator();
            var moduleActivation = new CompanyModuleActivationService(
                database,
                licenseEvaluator,
                Options.Create(new CustomerProvisioningSettings { InstallationId = InstallationId }),
                TimeProvider.System,
                NullLogger<CompanyModuleActivationService>.Instance,
                Options.Create(new LicenseRuntimeGateOptions()));

            var serviceCollection = new ServiceCollection();
            serviceCollection.AddSingleton(database);
            serviceCollection.AddSingleton(companyAccess);
            serviceCollection.AddSingleton(workContext);
            serviceCollection.AddSingleton(moduleActivation);
            var services = serviceCollection.BuildServiceProvider();

            return Task.FromResult(new Fixture(
                database, companyAccess, workContext, moduleActivation, licenseEvaluator, cookie, services));
        }

        public void SetLicense(string companyReference, string[] entitledSubsystems)
        {
            var payload = new LicensePayload(
                LicensePayload.CurrentFormatVersion,
                "lic-me-perm-0001",
                InstallationId,
                "FARANOU",
                LicensePayload.KindPerpetual,
                DateTimeOffset.UtcNow,
                null,
                null,
                0,
                1,
                LicenseLimits.Empty)
            {
                CompanyEntitlements =
                [
                    new CompanyLicenseEntitlement(companyReference, entitledSubsystems, 10, []),
                ],
            };
            _licenseEvaluator.Result = CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, payload);
        }

        public User AddUser(string username, bool isAdmin, bool isActive = true)
        {
            var roleName = isAdmin ? Constants.Role.Admin : Constants.Role.User;
            var role = Database.Roles.Local.FirstOrDefault(existing => existing.Name == roleName)
                ?? new Role { Name = roleName, IsActive = true };
            if (!Database.Roles.Local.Contains(role))
                Database.Roles.Add(role);

            var user = new User
            {
                Username = username,
                Password = new PasswordHashService().Hash(Guid.NewGuid().ToString("N")),
                FullName = username,
                IsActive = isActive,
                Role = role,
                RoleId = role.Id,
            };
            Database.Users.Add(user);
            return user;
        }

        public UserSession AddSession(User user)
        {
            var session = new UserSession
            {
                UserId = user.Id,
                User = user,
                CreatedAt = DateTimeOffset.UtcNow,
                LastSeenAt = DateTimeOffset.UtcNow,
            };
            Database.UserSessions.Add(session);
            return session;
        }

        public Company AddCompany(string code, string name)
        {
            var company = new Company { Code = code, Name = name, IsActive = true };
            Database.Companies.Add(company);
            return company;
        }

        public CompanyRole AddCompanyRole(string code, Company company)
        {
            var role = new CompanyRole
            {
                CompanyId = company.Id,
                Code = code,
                Name = code,
                IsActive = true,
            };
            Database.CompanyRoles.Add(role);
            return role;
        }

        public void AddPermission(CompanyRole role, string code)
        {
            var permission = new PermissionDefinition { Code = code, Name = code };
            Database.PermissionDefinitions.Add(permission);
            Database.CompanyRolePermissions.Add(new CompanyRolePermission
            {
                Role = role,
                RoleId = role.Id,
                Permission = permission,
                PermissionId = permission.Id,
            });
        }

        public UserCompanyMembership AddMembership(User user, Company company, CompanyRole role)
        {
            var membership = new UserCompanyMembership
            {
                UserId = user.Id,
                CompanyId = company.Id,
                Company = company,
                RoleId = role.Id,
                Role = role,
                IsActive = true,
            };
            Database.UserCompanyMemberships.Add(membership);
            return membership;
        }

        public FiscalPeriod AddFiscalPeriod(Company company)
        {
            var period = new FiscalPeriod
            {
                CompanyId = company.Id,
                Company = company,
                Title = "سال مالی آزمون",
                StartDate = new DateOnly(2026, 1, 1),
                EndDate = new DateOnly(2026, 12, 31),
                Status = FiscalPeriodStatus.Open,
            };
            Database.FiscalPeriods.Add(period);
            return period;
        }

        public DefaultHttpContext CreateHttpContext() =>
            new() { RequestServices = _services };

        public DefaultHttpContext CreateContextWithSelection(
            Guid userId, Guid sessionId, Guid companyId, Guid fiscalPeriodId)
        {
            var issuingContext = CreateHttpContext();
            _cookie.Write(issuingContext, userId, sessionId, companyId, fiscalPeriodId);
            var cookiePair = issuingContext.Response.Headers.SetCookie.ToString().Split(';')[0];
            var requestContext = CreateHttpContext();
            requestContext.Request.Headers.Cookie = cookiePair;
            return requestContext;
        }

        public async ValueTask DisposeAsync()
        {
            await Database.DisposeAsync();
            await _services.DisposeAsync();
        }
    }

    private sealed class MutableLicenseEvaluator : ICustomerLicenseRuntimeEvaluator
    {
        public CustomerLicenseRuntimeResult Result { get; set; } =
            CustomerLicenseRuntimeResult.Rejected("license_missing");

        public Task<CustomerLicenseRuntimeResult> EvaluateCurrentAsync(
            string localInstallationId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result);
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Template.Tests";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
