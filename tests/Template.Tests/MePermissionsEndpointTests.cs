using System.Security.Claims;
using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Access;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Infrastructure.Security;
using Infrastructure.Tenancy;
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
using Xunit;

namespace Template.Tests;

public sealed class MePermissionsEndpointTests
{
    private const string InstallationId = "install-me-permissions-01";

    [Fact]
    public async Task ReturnsOnlyPermissionsForTheValidatedCompanyInTheCurrentSession()
    {
        await using var fixture = new Fixture();
        var user = fixture.AddUser("member");
        var companyA = fixture.AddCompany("شرکت الف");
        var companyB = fixture.AddCompany("شرکت ب");
        var roleA = fixture.AddCompanyRole(companyA, "ACCOUNTANT");
        var roleB = fixture.AddCompanyRole(companyB, "TRADE");
        fixture.AddPermission(roleA, "users.list");
        fixture.AddPermission(roleB, "trade.import");
        fixture.AddMembership(user, companyA, roleA);
        fixture.AddMembership(user, companyB, roleB);
        var periodA = fixture.AddFiscalPeriod(companyA);
        await fixture.Database.SaveChangesAsync();

        var sessionId = Guid.NewGuid();
        var httpContext = fixture.CreateContextWithSelection(user.Id, sessionId, companyA.Id, periodA.Id);
        // A forged query parameter is deliberately ignored: this endpoint has no companyId input.
        httpContext.Request.QueryString = new QueryString($"?companyId={companyB.Id}");

        var result = await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
            httpContext,
            Principal(user.Id, sessionId),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.WorkContext,
            fixture.ModuleActivation);

        var response = Assert.IsType<Ok<Server.Api.MePermissionsResponse>>(result).Value!;
        Assert.False(response.IsInstallationAdministrator);
        Assert.Equal(companyA.Id, response.Company!.Id);
        Assert.Equal(["users.list"], response.Company.PermissionCodes);
        Assert.DoesNotContain("trade.import", response.Company.PermissionCodes);
        Assert.Empty(response.Company.EnabledModules!);
        Assert.Equal("no-store", httpContext.Response.Headers.CacheControl.ToString());
        Assert.Equal("no-cache", httpContext.Response.Headers.Pragma.ToString());
    }

    [Fact]
    public async Task ReturnsNullCompanyWhenThereIsNoSelectedOrAccessibleCompany()
    {
        await using var fixture = new Fixture();
        var user = fixture.AddUser("without-company");
        await fixture.Database.SaveChangesAsync();

        var result = await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
            fixture.CreateHttpContext(),
            Principal(user.Id, Guid.NewGuid()),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.WorkContext,
            fixture.ModuleActivation);

        var response = Assert.IsType<Ok<Server.Api.MePermissionsResponse>>(result).Value!;
        Assert.False(response.IsInstallationAdministrator);
        Assert.Null(response.Company);
    }

    [Theory]
    [InlineData("membership")]
    [InlineData("role")]
    public async Task InvalidatedMembershipOrRoleImmediatelyRemovesCompanyPermissions(string invalidation)
    {
        await using var fixture = new Fixture();
        var user = fixture.AddUser("member");
        var company = fixture.AddCompany("شرکت الف");
        var role = fixture.AddCompanyRole(company, "ACCOUNTANT");
        fixture.AddPermission(role, "users.list");
        var membership = fixture.AddMembership(user, company, role);
        var period = fixture.AddFiscalPeriod(company);
        await fixture.Database.SaveChangesAsync();

        var sessionId = Guid.NewGuid();
        var httpContext = fixture.CreateContextWithSelection(user.Id, sessionId, company.Id, period.Id);
        if (invalidation == "membership")
            membership.IsActive = false;
        else
            role.IsActive = false;
        await fixture.Database.SaveChangesAsync();

        var result = await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
            httpContext,
            Principal(user.Id, sessionId),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.WorkContext,
            fixture.ModuleActivation);

        var response = Assert.IsType<Ok<Server.Api.MePermissionsResponse>>(result).Value!;
        Assert.Null(response.Company);
    }

    [Fact]
    public async Task InstallationAdministratorFlagComesFromTheActiveDatabaseRole()
    {
        await using var fixture = new Fixture();
        var adminRole = new Role(Constants.Role.Admin) { IsActive = true };
        var user = fixture.AddUser("installer", role: adminRole);
        await fixture.Database.SaveChangesAsync();

        var activeResult = await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
            fixture.CreateHttpContext(),
            Principal(user.Id, Guid.NewGuid()),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.WorkContext,
            fixture.ModuleActivation);
        Assert.True(Assert.IsType<Ok<Server.Api.MePermissionsResponse>>(activeResult).Value!.IsInstallationAdministrator);

        adminRole.IsActive = false;
        await fixture.Database.SaveChangesAsync();
        var inactiveResult = await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
            fixture.CreateHttpContext(),
            Principal(user.Id, Guid.NewGuid()),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.WorkContext,
            fixture.ModuleActivation);
        Assert.False(Assert.IsType<Ok<Server.Api.MePermissionsResponse>>(inactiveResult).Value!.IsInstallationAdministrator);
    }

    [Fact]
    public async Task ReportsDevelopmentLicenseBypassHintOnlyWhenTheResolvedBypassIsActive()
    {
        await using var fixture = new Fixture();
        var user = fixture.AddUser("member");
        var company = fixture.AddCompany("شرکت الف");
        var role = fixture.AddCompanyRole(company, "TRADE");
        fixture.AddPermission(role, "trade.import");
        fixture.AddMembership(user, company, role);
        var period = fixture.AddFiscalPeriod(company);
        await fixture.Database.SaveChangesAsync();

        var sessionId = Guid.NewGuid();

        var inactive = await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
            fixture.CreateContextWithSelection(user.Id, sessionId, company.Id, period.Id),
            Principal(user.Id, sessionId),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.WorkContext,
            fixture.ModuleActivation,
            developmentLicenseBypass: InertBypass());

        var inactiveResponse = Assert.IsType<Ok<Server.Api.MePermissionsResponse>>(inactive).Value!;
        Assert.False(inactiveResponse.IsDevelopmentLicenseBypassActive);
        Assert.DoesNotContain(
            Domain.CompanyModuleSubsystems.TradeImport,
            inactiveResponse.Company!.EnabledModules!);

        // The real host injects the same resolved bypass singleton into the service and the
        // endpoint; the fixture mirrors that wiring for the active half of the test.
        fixture.UseActiveTradeModuleBypass();

        var active = await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
            fixture.CreateContextWithSelection(user.Id, sessionId, company.Id, period.Id),
            Principal(user.Id, sessionId),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.WorkContext,
            fixture.ModuleActivation,
            developmentLicenseBypass: ActiveBypass());

        var activeResponse = Assert.IsType<Ok<Server.Api.MePermissionsResponse>>(active).Value!;
        Assert.True(activeResponse.IsDevelopmentLicenseBypassActive);
        // The hint follows what the runtime gates allow in Development: the Trade module counts
        // as enabled, so trade.* codes of the role stay effective and the menus can render.
        Assert.Contains(Domain.CompanyModuleSubsystems.TradeImport, activeResponse.Company!.EnabledModules!);
        Assert.Contains("trade.import", activeResponse.Company!.PermissionCodes);
    }

    private static Infrastructure.Licensing.DevelopmentLicenseBypass InertBypass() =>
        new(new TestHostEnvironment { EnvironmentName = Environments.Production },
            Options.Create(new Infrastructure.Licensing.DevelopmentLicenseBypassOptions()));

    private static Infrastructure.Licensing.DevelopmentLicenseBypass ActiveBypass() =>
        new(new TestHostEnvironment(),
            Options.Create(new Infrastructure.Licensing.DevelopmentLicenseBypassOptions { EnableTrade = true }));

    [Fact]
    public async Task RejectsPrincipalWithoutAValidCompanyUserIdentity()
    {
        await using var fixture = new Fixture();
        var result = await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
            fixture.CreateHttpContext(),
            new ClaimsPrincipal(new ClaimsIdentity()),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.WorkContext,
            fixture.ModuleActivation);

        Assert.Equal(StatusCodes.Status401Unauthorized, (result as IStatusCodeHttpResult)?.StatusCode);
    }

    [Fact]
    public async Task ModuleGatedPermissionsAreFilteredByLicenseAndCompanyActivation_WithoutMutatingRoleGrants()
    {
        await using var fixture = new Fixture();
        var user = fixture.AddUser("operator");
        var sessionId = Guid.NewGuid();
        var company = fixture.AddCompany("شرکت الف");
        fixture.Database.CompanySetupRecords.Add(new CompanySetupRecord
        {
            CompanyId = company.Id,
            CompanyReference = "comp-ref-a",
            InstallationId = InstallationId,
            CreatedAtUtc = DateTime.UtcNow,
        });
        var role = fixture.AddCompanyRole(company, "OPER");
        fixture.AddPermission(role, "users.list");
        fixture.AddPermission(role, "hr.employees.list");
        fixture.AddPermission(role, "finance.invoice.create");
        fixture.AddPermission(role, "sales.order.create");
        fixture.AddPermission(role, "trade.form.party.view");
        fixture.AddMembership(user, company, role);
        var period = fixture.AddFiscalPeriod(company);
        await fixture.Database.SaveChangesAsync();

        var principal = Principal(user.Id, sessionId);

        // 1. Unlicensed: only core permissions are surfaced; module-gated permissions are stripped.
        var unlicensed = Assert.IsType<Ok<Server.Api.MePermissionsResponse>>(
            await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
                fixture.CreateContextWithSelection(user.Id, sessionId, company.Id, period.Id),
                principal,
                fixture.Database,
                fixture.CompanyAccess,
                fixture.WorkContext,
                fixture.ModuleActivation));
        Assert.Equal(["hr.employees.list", "users.list"], unlicensed.Value!.Company!.PermissionCodes);
        Assert.Empty(unlicensed.Value.Company.EnabledModules!);

        // 2. License entitles [finance, TRADE_IMPORT], and only [finance] is enabled in CompanyModuleActivations.
        fixture.SetLicense("comp-ref-a", [CompanyModuleSubsystems.Finance, CompanyModuleSubsystems.TradeImport]);
        var now = DateTime.UtcNow;
        fixture.Database.CompanyModuleActivations.Add(new CompanyModuleActivation
        {
            CompanyId = company.Id,
            SubsystemCode = CompanyModuleSubsystems.Finance,
            IsEnabled = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        });
        await fixture.Database.SaveChangesAsync();

        var financeOnly = Assert.IsType<Ok<Server.Api.MePermissionsResponse>>(
            await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
                fixture.CreateContextWithSelection(user.Id, sessionId, company.Id, period.Id),
                principal,
                fixture.Database,
                fixture.CompanyAccess,
                fixture.WorkContext,
                fixture.ModuleActivation));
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
            CompanyId = company.Id,
            SubsystemCode = CompanyModuleSubsystems.TradeImport,
            IsEnabled = true,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        });
        await fixture.Database.SaveChangesAsync();

        var financeAndTrade = Assert.IsType<Ok<Server.Api.MePermissionsResponse>>(
            await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
                fixture.CreateContextWithSelection(user.Id, sessionId, company.Id, period.Id),
                principal,
                fixture.Database,
                fixture.CompanyAccess,
                fixture.WorkContext,
                fixture.ModuleActivation));
        Assert.Equal(
            ["finance.invoice.create", "hr.employees.list", "trade.form.party.view", "users.list"],
            financeAndTrade.Value!.Company!.PermissionCodes);
        Assert.Equal(
            [CompanyModuleSubsystems.TradeImport, CompanyModuleSubsystems.Finance],
            financeAndTrade.Value.Company.EnabledModules);

        // Raw role grants on CompanyAccessService remain untouched (D-074 §1).
        var rawGranted = await fixture.CompanyAccess.GetGrantedPermissionCodesAsync(
            user.Id, company.Id, CancellationToken.None);
        Assert.Contains("sales.order.create", rawGranted);
    }

    [Fact]
    public async Task UnresolvedTenantHostReturnsNotFound()
    {
        await using var fixture = new Fixture();
        var user = fixture.AddUser("operator");
        await fixture.Database.SaveChangesAsync();

        var resolver = new TrustedTenantResolver(
            fixture.Database,
            Options.Create(new TenantResolutionSettings
            {
                ResolveFromRequestHost = true,
                TrustedHosts = ["erp.example.test"],
            }));

        var httpContext = fixture.CreateHttpContext();
        httpContext.Request.Host = new HostString("unknown.example.test");

        var result = await Server.Api.MePermissionsEndpoints.GetPermissionsAsync(
            httpContext,
            Principal(user.Id, Guid.NewGuid()),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.WorkContext,
            fixture.ModuleActivation,
            resolver,
            CancellationToken.None);

        Assert.Equal(StatusCodes.Status404NotFound, (result as IStatusCodeHttpResult)?.StatusCode);
        Assert.Equal("no-store", httpContext.Response.Headers.CacheControl.ToString());
    }

    private static ClaimsPrincipal Principal(Guid userId, Guid sessionId) => new(new ClaimsIdentity(
    [
        new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
        new Claim(CompanyAccessService.AccountKindClaimType, CompanyAccessService.UserAccountKind),
        new Claim(WorkContextCookie.SessionIdClaimType, sessionId.ToString()),
    ], "test"));

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ServiceProvider _services;
        private readonly WorkContextCookie _cookie;
        private readonly MutableLicenseEvaluator _licenseEvaluator;

        public Fixture()
        {
            Database = new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options);
            CompanyAccess = new CompanyAccessService(Database);
            _services = new ServiceCollection()
                .AddSingleton<IHostEnvironment>(new TestHostEnvironment())
                .BuildServiceProvider();
            _cookie = new WorkContextCookie(
                new EphemeralDataProtectionProvider(), TimeProvider.System);
            WorkContext = new WorkContextService(
                Database, CompanyAccess, _cookie, NullLogger<WorkContextService>.Instance);
            _licenseEvaluator = new MutableLicenseEvaluator();
            ModuleActivation = new CompanyModuleActivationService(
                Database,
                _licenseEvaluator,
                Options.Create(new CustomerProvisioningSettings { InstallationId = InstallationId }),
                TimeProvider.System,
                NullLogger<CompanyModuleActivationService>.Instance,
                Options.Create(new LicenseRuntimeGateOptions()));
        }

        public Data.DatabaseContext Database { get; }
        public CompanyAccessService CompanyAccess { get; }
        public WorkContextService WorkContext { get; }
        public CompanyModuleActivationService ModuleActivation { get; private set; }

        /// <summary>
        /// Rebuilds the module activation service with an ACTIVE Development Trade bypass, the
        /// same singleton wiring the real host uses (endpoint + service share one instance).
        /// </summary>
        public void UseActiveTradeModuleBypass()
        {
            ModuleActivation = new CompanyModuleActivationService(
                Database,
                _licenseEvaluator,
                Options.Create(new CustomerProvisioningSettings { InstallationId = InstallationId }),
                TimeProvider.System,
                NullLogger<CompanyModuleActivationService>.Instance,
                Options.Create(new LicenseRuntimeGateOptions()),
                ActiveBypass());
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

        public User AddUser(string username, Role? role = null)
        {
            var user = new User($"{username}@example.test")
            {
                Username = username,
                IsActive = true,
                Password = new PasswordHashService().Hash(Guid.NewGuid().ToString("N")),
                Role = role,
            };
            Database.Users.Add(user);
            return user;
        }

        public Company AddCompany(string name)
        {
            var company = new Company { Name = name, IsActive = true };
            Database.Companies.Add(company);
            return company;
        }

        public CompanyRole AddCompanyRole(Company company, string code)
        {
            var role = new CompanyRole
            {
                CompanyId = company.Id,
                Company = company,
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
