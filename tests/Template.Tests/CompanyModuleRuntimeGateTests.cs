using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Access;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Infrastructure.Security;
using Infrastructure.Tenancy;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Template.Tests;

public sealed class CompanyModuleRuntimeGateTests
{
    private const string InstallationId = "install-runtime-gate-01";

    [Theory]
    [InlineData("finance.invoice.create", true, CompanyModuleSubsystems.Finance)]
    [InlineData("sales.order.list", true, CompanyModuleSubsystems.Sales)]
    [InlineData("inventory.warehouse.view", true, CompanyModuleSubsystems.Inventory)]
    [InlineData("treasury.cheque.issue", true, CompanyModuleSubsystems.Treasury)]
    [InlineData("trade.form.party.view", true, CompanyModuleSubsystems.TradeImport)]
    [InlineData("users.list", false, null)]
    [InlineData("roles.update", false, null)]
    [InlineData("hr.employees.list", false, null)]
    [InlineData("corporate-groups.view", false, null)]
    [InlineData("consolidation.run", false, null)]
    [InlineData("reporting.balance-sheet", false, null)]
    [InlineData("", false, null)]
    public void Classifier_MapsEntitledSubsystemsAndLeavesCorePermissionsUngated(
        string permissionCode,
        bool expectedGated,
        string? expectedSubsystem)
    {
        var gated = CompanyModulePermissionClassifier.TryGetGoverningSubsystem(permissionCode, out var subsystem);
        Assert.Equal(expectedGated, gated);
        Assert.Equal(expectedSubsystem, subsystem);
    }

    [Fact]
    public void RequireCompanyModule_ValidatesSubsystemAndPermissionPrefixAtStartup()
    {
        var builder = new FakeEndpointConventionBuilder();

        Assert.Throws<InvalidOperationException>(() =>
            builder.RequireCompanyModule("unknown_module", "finance.invoice.view", CompanyModuleAccessIntent.Read));

        Assert.Throws<InvalidOperationException>(() =>
            builder.RequireCompanyModule(
                CompanyModuleSubsystems.Finance,
                "sales.order.view",
                CompanyModuleAccessIntent.Read));

        Assert.Throws<InvalidOperationException>(() =>
            builder.RequireCompanyModule(
                CompanyModuleSubsystems.Finance,
                "users.list",
                CompanyModuleAccessIntent.Read));

        Assert.Throws<InvalidOperationException>(() =>
            builder.RequireCompanyModule(
                CompanyModuleSubsystems.Finance,
                "finance.invoice.view",
                CompanyModuleAccessIntent.Read,
                periodIndependent: true));
    }

    [Fact]
    public async Task ThreeLayerEnforcement_MiddlewareEndpointFilterAndServiceGuardEnforceFailClosedIndependently()
    {
        await using var fixture = new GateFixture();
        var tenantA = fixture.AddTenant("Tenant A", "cust-a", "a.example.test");
        var tenantB = fixture.AddTenant("Tenant B", "cust-b", "b.example.test");
        var companyA = fixture.AddCompany("Co A", tenantA.Id, "comp-ref-a");
        var companyB = fixture.AddCompany("Co B", tenantB.Id, "comp-ref-b");
        var openPeriodA = fixture.AddFiscalPeriod(companyA, FiscalPeriodStatus.Open);
        var closedPeriodA = fixture.AddFiscalPeriod(companyA, FiscalPeriodStatus.Closed);
        fixture.AddPermission("finance.invoice.view");
        fixture.AddPermission("finance.invoice.create");
        var viewOnlyRole = fixture.AddRole(companyA, "FIN-VIEW", "finance.invoice.view");
        var fullRole = fixture.AddRole(companyA, "FIN-FULL", "finance.invoice.view", "finance.invoice.create");
        var viewUser = fixture.AddUser(companyA, viewOnlyRole, "fin-viewer");
        var fullUser = fixture.AddUser(companyA, fullRole, "fin-writer");
        var viewSession = fixture.AddSession(viewUser);
        var fullSession = fixture.AddSession(fullUser);
        await fixture.Database.SaveChangesAsync(TestContext.Current.CancellationToken);

        var readMetadata = new CompanyModuleEndpointMetadata(
            CompanyModuleSubsystems.Finance,
            "finance.invoice.view",
            CompanyModuleAccessIntent.Read);
        var writeMetadata = new CompanyModuleEndpointMetadata(
            CompanyModuleSubsystems.Finance,
            "finance.invoice.create",
            CompanyModuleAccessIntent.Write);

        // --- LAYER 1 (Middleware) ---
        // 1a. Unresolved tenant host -> 404 before authentication or module checks.
        var unknownHostCtx = fixture.CreateHttpContext(
            HttpMethods.Get, "unknown.example.test", readMetadata, principal: null);
        Assert.Equal(StatusCodes.Status404NotFound, await fixture.InvokeMiddlewareAsync(unknownHostCtx));
        Assert.Equal("no-store", unknownHostCtx.Response.Headers.CacheControl.ToString());

        // 1b. Unauthenticated on valid tenant host -> 401.
        var anonCtx = fixture.CreateHttpContext(
            HttpMethods.Get, "a.example.test", readMetadata, principal: null);
        Assert.Equal(StatusCodes.Status401Unauthorized, await fixture.InvokeMiddlewareAsync(anonCtx));

        // 1c. Write without JSON Content-Type -> 415; with bad CSRF -> 400.
        var badMediaCtx = fixture.CreateHttpContext(
            HttpMethods.Post, "a.example.test", writeMetadata,
            fixture.CreatePrincipal(fullUser.Id, fullSession.Id),
            companyA.Id, openPeriodA.Id, contentType: "text/plain", hasBody: true);
        Assert.Equal(StatusCodes.Status415UnsupportedMediaType, await fixture.InvokeMiddlewareAsync(badMediaCtx));

        fixture.AllowCsrf = false;
        var badCsrfCtx = fixture.CreateHttpContext(
            HttpMethods.Post, "a.example.test", writeMetadata,
            fixture.CreatePrincipal(fullUser.Id, fullSession.Id),
            companyA.Id, openPeriodA.Id, contentType: "application/json", hasBody: true);
        Assert.Equal(StatusCodes.Status400BadRequest, await fixture.InvokeMiddlewareAsync(badCsrfCtx));
        fixture.AllowCsrf = true;

        // 1d. Missing work context -> 409 module_context_required; closed period on write -> 409 module_period_read_only.
        var noContextCtx = fixture.CreateHttpContext(
            HttpMethods.Get, "a.example.test", readMetadata,
            fixture.CreatePrincipal(fullUser.Id, fullSession.Id));
        Assert.Equal(StatusCodes.Status409Conflict, await fixture.InvokeMiddlewareAsync(noContextCtx));

        var closedWriteCtx = fixture.CreateHttpContext(
            HttpMethods.Post, "a.example.test", writeMetadata,
            fixture.CreatePrincipal(fullUser.Id, fullSession.Id),
            companyA.Id, closedPeriodA.Id, contentType: "application/json", hasBody: true);
        Assert.Equal(StatusCodes.Status409Conflict, await fixture.InvokeMiddlewareAsync(closedWriteCtx));

        // 1e. Unlicensed or not-yet-activated module -> 403 module_unavailable at Layer 1 even with full RBAC grant.
        var unlicensedCtx = fixture.CreateHttpContext(
            HttpMethods.Get, "a.example.test", readMetadata,
            fixture.CreatePrincipal(fullUser.Id, fullSession.Id),
            companyA.Id, openPeriodA.Id);
        Assert.Equal(StatusCodes.Status403Forbidden, await fixture.InvokeMiddlewareAsync(unlicensedCtx));
        Assert.Contains("module_unavailable", ReadBody(unlicensedCtx));

        fixture.SetValidLicense("comp-ref-a", [CompanyModuleSubsystems.Finance]);
        var notActivatedCtx = fixture.CreateHttpContext(
            HttpMethods.Get, "a.example.test", readMetadata,
            fixture.CreatePrincipal(fullUser.Id, fullSession.Id),
            companyA.Id, openPeriodA.Id);
        Assert.Equal(StatusCodes.Status403Forbidden, await fixture.InvokeMiddlewareAsync(notActivatedCtx));

        // Enable finance in CompanyModuleActivations -> Layer 1 succeeds and populates VerifiedContext!
        var activation = new CompanyModuleActivation
        {
            Id = Guid.NewGuid(),
            CompanyId = companyA.Id,
            TenantId = tenantA.Id,
            SubsystemCode = CompanyModuleSubsystems.Finance,
            IsEnabled = true,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
        };
        fixture.Database.CompanyModuleActivations.Add(activation);
        await fixture.Database.SaveChangesAsync(TestContext.Current.CancellationToken);

        // --- LAYER 2 (Endpoint Filter) ---
        // 2a. User has finance.invoice.view but NOT finance.invoice.create -> Layer 1 passes, Layer 2 denies 403 module_forbidden!
        var rbacDeniedCtx = fixture.CreateHttpContext(
            HttpMethods.Post, "a.example.test", writeMetadata,
            fixture.CreatePrincipal(viewUser.Id, viewSession.Id),
            companyA.Id, openPeriodA.Id, contentType: "application/json", hasBody: true);
        Assert.Equal(StatusCodes.Status403Forbidden, await fixture.InvokeMiddlewarePlusFilterAsync(rbacDeniedCtx));
        Assert.Contains("module_forbidden", ReadBody(rbacDeniedCtx));

        // 2b. Direct Layer 2 invocation WITHOUT Layer 1 middleware still re-verifies module availability fail-closed!
        activation.IsEnabled = false;
        await fixture.Database.SaveChangesAsync(TestContext.Current.CancellationToken);
        var bypassedMiddlewareCtx = fixture.CreateHttpContext(
            HttpMethods.Get, "a.example.test", readMetadata,
            fixture.CreatePrincipal(fullUser.Id, fullSession.Id),
            companyA.Id, openPeriodA.Id);
        Assert.Equal(StatusCodes.Status403Forbidden, await fixture.InvokeFilterDirectlyAsync(bypassedMiddlewareCtx));
        Assert.Contains("module_unavailable", ReadBody(bypassedMiddlewareCtx));

        // 2c. Re-enable finance -> full pipeline succeeds (200 OK) and exposes verified context to handler.
        activation.IsEnabled = true;
        await fixture.Database.SaveChangesAsync(TestContext.Current.CancellationToken);
        var allowedCtx = fixture.CreateHttpContext(
            HttpMethods.Post, "a.example.test", writeMetadata,
            fixture.CreatePrincipal(fullUser.Id, fullSession.Id),
            companyA.Id, openPeriodA.Id, contentType: "application/json", hasBody: true);
        Assert.Equal(StatusCodes.Status200OK, await fixture.InvokeMiddlewarePlusFilterAsync(allowedCtx));
        var verified = CompanyModuleEndpointFilter.GetVerifiedContext(allowedCtx);
        Assert.Equal(companyA.Id, verified.CompanyId);
        Assert.Equal(CompanyModuleSubsystems.Finance, verified.SubsystemCode);

        // --- LAYER 3 (Application/Domain Service Guard) ---
        var guard = fixture.CreateServiceGuard("a.example.test");
        var allowedService = await guard.AuthorizeAsync(
            fullUser.Id, companyA.Id, CompanyModuleSubsystems.Finance, "finance.invoice.create",
            CompanyModuleAccessIntent.Write, TestContext.Current.CancellationToken);
        Assert.Equal(CompanyModuleServiceOutcome.Allowed, allowedService.Outcome);

        // Cross-tenant company B denied as CompanyNotFound.
        var crossTenantService = await guard.AuthorizeAsync(
            fullUser.Id, companyB.Id, CompanyModuleSubsystems.Finance, "finance.invoice.view",
            CompanyModuleAccessIntent.Read, TestContext.Current.CancellationToken);
        Assert.Equal(CompanyModuleServiceOutcome.CompanyNotFound, crossTenantService.Outcome);

        // Permission mismatch (view-only user attempting write) -> Forbidden.
        var forbiddenService = await guard.AuthorizeAsync(
            viewUser.Id, companyA.Id, CompanyModuleSubsystems.Finance, "finance.invoice.create",
            CompanyModuleAccessIntent.Write, TestContext.Current.CancellationToken);
        Assert.Equal(CompanyModuleServiceOutcome.Forbidden, forbiddenService.Outcome);

        // Deactivating module -> Layer 3 immediately returns ModuleUnavailable even with no HTTP middleware/filter!
        activation.IsEnabled = false;
        await fixture.Database.SaveChangesAsync(TestContext.Current.CancellationToken);
        var disabledService = await guard.AuthorizeAsync(
            fullUser.Id, companyA.Id, CompanyModuleSubsystems.Finance, "finance.invoice.view",
            CompanyModuleAccessIntent.Read, TestContext.Current.CancellationToken);
        Assert.Equal(CompanyModuleServiceOutcome.ModuleUnavailable, disabledService.Outcome);
    }

    private static string ReadBody(HttpContext context)
    {
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8, leaveOpen: true);
        return reader.ReadToEnd();
    }

    private sealed class FakeEndpointConventionBuilder : IEndpointConventionBuilder
    {
        public List<Action<EndpointBuilder>> Conventions { get; } = [];
        public void Add(Action<EndpointBuilder> convention) => Conventions.Add(convention);
    }

    private sealed class GateFixture : IAsyncDisposable
    {
        private readonly ServiceProvider _services;
        private readonly WorkContextCookie _cookie;
        private readonly StubLicenseEvaluator _evaluator = new();
        private readonly ConfigurableAntiforgery _antiforgery = new();
        private readonly TrustedTenantResolver _tenantResolver;

        public Data.DatabaseContext Database { get; }
        public CompanyAccessService CompanyAccess { get; }
        public WorkContextService WorkContext { get; }
        public CompanyModuleActivationService ModuleActivation { get; }

        public bool AllowCsrf
        {
            get => _antiforgery.Allow;
            set => _antiforgery.Allow = value;
        }

        public GateFixture()
        {
            Database = new Data.DatabaseContext(
                new DbContextOptionsBuilder<Data.DatabaseContext>()
                    .UseInMemoryDatabase("RuntimeGateTests_" + Guid.NewGuid().ToString("N"))
                    .Options);
            CompanyAccess = new CompanyAccessService(Database);
            _cookie = new WorkContextCookie(
                DataProtectionProvider.Create("RuntimeGateTests"),
                new StubHostEnvironment());
            WorkContext = new WorkContextService(Database, CompanyAccess, _cookie);
            ModuleActivation = new CompanyModuleActivationService(
                Database,
                _evaluator,
                Options.Create(new CustomerProvisioningSettings { InstallationId = InstallationId }),
                TimeProvider.System,
                NullLogger<CompanyModuleActivationService>.Instance,
                Options.Create(new LicenseRuntimeGateOptions()));

            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Tenancy:ResolveFromRequestHost"] = "true",
                    ["Tenancy:TrustedHosts:0"] = "a.example.test",
                    ["Tenancy:TrustedHosts:1"] = "b.example.test",
                })
                .Build();
            _tenantResolver = new TrustedTenantResolver(Database, config);

            var sc = new ServiceCollection();
            sc.AddLogging();
            sc.AddSingleton(Database);
            sc.AddSingleton<IAntiforgery>(_antiforgery);
            sc.AddSingleton(CompanyAccess);
            sc.AddSingleton(WorkContext);
            sc.AddSingleton(ModuleActivation);
            sc.AddSingleton(_tenantResolver);
            sc.AddSingleton<CompanyModuleEndpointFilter>();
            _services = sc.BuildServiceProvider();
        }

        public void SetValidLicense(string companyReference, string[] subsystems)
        {
            var payload = new LicensePayload(
                LicensePayload.CurrentFormatVersion,
                "lic-gate-0001",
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
                    new CompanyLicenseEntitlement(companyReference, subsystems, 10, []),
                ],
            };
            _evaluator.Result = CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, payload);
        }

        public CompanyModuleServiceGuard CreateServiceGuard(string host)
        {
            var http = new DefaultHttpContext { Request = { Host = new HostString(host) } };
            return new CompanyModuleServiceGuard(
                ModuleActivation,
                CompanyAccess,
                _tenantResolver,
                new HttpContextAccessor { HttpContext = http });
        }

        public DefaultHttpContext CreateHttpContext(
            string method,
            string host,
            CompanyModuleEndpointMetadata metadata,
            ClaimsPrincipal? principal,
            Guid? selectedCompanyId = null,
            Guid? selectedPeriodId = null,
            string? contentType = null,
            bool hasBody = false)
        {
            var ctx = new DefaultHttpContext
            {
                RequestServices = _services,
                Response = { Body = new MemoryStream() },
            };
            ctx.Request.Method = method;
            ctx.Request.Host = new HostString(host);
            if (contentType is not null)
                ctx.Request.ContentType = contentType;
            if (hasBody)
                ctx.Request.ContentLength = 2;
            if (principal is not null)
                ctx.User = principal;

            if (principal is not null && selectedCompanyId is not null && selectedPeriodId is not null)
            {
                var userId = CompanyAccessService.GetUserId(principal)!.Value;
                var sessionId = WorkContextCookie.GetSessionId(principal)!.Value;
                var cookieCarrier = new DefaultHttpContext();
                _cookie.Write(cookieCarrier, userId, sessionId, selectedCompanyId.Value, selectedPeriodId.Value);
                ctx.Request.Headers.Cookie = cookieCarrier.Response.Headers.SetCookie.ToString().Split(';')[0];
            }

            ctx.SetEndpoint(new Endpoint(
                _ => Task.CompletedTask,
                new EndpointMetadataCollection(new CompanyModuleGateMarker(), metadata),
                "TestModuleEndpoint"));
            return ctx;
        }

        public async Task<int> InvokeMiddlewareAsync(HttpContext context)
        {
            var middleware = new CompanyModuleGateMiddleware(ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status200OK;
                return Task.CompletedTask;
            });
            await middleware.InvokeAsync(context);
            return context.Response.StatusCode;
        }

        public async Task<int> InvokeMiddlewarePlusFilterAsync(HttpContext context)
        {
            var filter = _services.GetRequiredService<CompanyModuleEndpointFilter>();
            var middleware = new CompanyModuleGateMiddleware(async ctx =>
            {
                var result = await filter.InvokeAsync(
                    new DefaultEndpointFilterInvocationContext(ctx),
                    _ => ValueTask.FromResult<object?>(TypedResults.Ok()));
                if (result is IResult httpResult)
                    await httpResult.ExecuteAsync(ctx);
            });
            await middleware.InvokeAsync(context);
            return context.Response.StatusCode;
        }

        public async Task<int> InvokeFilterDirectlyAsync(HttpContext context)
        {
            var filter = _services.GetRequiredService<CompanyModuleEndpointFilter>();
            var result = await filter.InvokeAsync(
                new DefaultEndpointFilterInvocationContext(context),
                _ => ValueTask.FromResult<object?>(TypedResults.Ok()));
            if (result is IResult httpResult)
                await httpResult.ExecuteAsync(context);
            return context.Response.StatusCode;
        }

        public ClaimsPrincipal CreatePrincipal(Guid userId, Guid sessionId) =>
            new(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, userId.ToString("D")),
                new Claim(CompanyAccessService.AccountKindClaimType, CompanyAccessService.UserAccountKind),
                new Claim(UserSessionClaims.SessionId, sessionId.ToString("D")),
            ], CookieAuthenticationDefaults.AuthenticationScheme));

        public Tenant AddTenant(string name, string customerRef, string host)
        {
            var tenant = new Tenant { Name = name, CustomerReference = customerRef, CanonicalHost = host, IsActive = true };
            Database.Tenants.Add(tenant);
            return tenant;
        }

        public Company AddCompany(string name, Guid tenantId, string companyRef)
        {
            var company = new Company { Name = name, TenantId = tenantId, IsActive = true };
            Database.Companies.Add(company);
            Database.CompanySetupRecords.Add(new CompanySetupRecord
            {
                CompanyId = company.Id,
                CompanyReference = companyRef,
                InstallationId = InstallationId,
                CreatedAtUtc = DateTime.UtcNow,
            });
            return company;
        }

        public FiscalPeriod AddFiscalPeriod(Company company, FiscalPeriodStatus status)
        {
            var period = new FiscalPeriod
            {
                CompanyId = company.Id,
                Company = company,
                Title = status.ToString(),
                StartDate = new DateOnly(2026, 1, 1),
                EndDate = new DateOnly(2026, 12, 31),
                Status = status,
            };
            Database.FiscalPeriods.Add(period);
            return period;
        }

        public void AddPermission(string code) =>
            Database.PermissionDefinitions.Add(new PermissionDefinition { Code = code, Name = code });

        public CompanyRole AddRole(Company company, string code, params string[] permissions)
        {
            var role = new CompanyRole
            {
                CompanyId = company.Id,
                TenantId = company.TenantId,
                Code = code,
                Name = code,
                IsActive = true,
            };
            Database.CompanyRoles.Add(role);
            foreach (var perm in permissions)
            {
                var def = Database.PermissionDefinitions.Local.Single(p => p.Code == perm);
                Database.CompanyRolePermissions.Add(new CompanyRolePermission
                {
                    Role = role,
                    RoleId = role.Id,
                    Permission = def,
                    PermissionId = def.Id,
                });
            }
            return role;
        }

        public User AddUser(Company company, CompanyRole role, string username)
        {
            var user = new User($"{username}@example.test")
            {
                Username = username,
                TenantId = company.TenantId,
                IsActive = true,
                Password = new PasswordHashService().Hash(Guid.NewGuid().ToString("N")),
            };
            Database.Users.Add(user);
            Database.UserCompanyMemberships.Add(new UserCompanyMembership
            {
                UserId = user.Id,
                CompanyId = company.Id,
                TenantId = company.TenantId,
                Role = role,
                RoleId = role.Id,
                IsActive = true,
            });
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

        public async ValueTask DisposeAsync()
        {
            await Database.DisposeAsync();
            await _services.DisposeAsync();
        }
    }

    private sealed class StubLicenseEvaluator : ICustomerLicenseRuntimeEvaluator
    {
        public CustomerLicenseRuntimeResult Result { get; set; } =
            CustomerLicenseRuntimeResult.Rejected("license_missing");

        public Task<CustomerLicenseRuntimeResult> EvaluateCurrentAsync(
            string localInstallationId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result);
    }

    private sealed class ConfigurableAntiforgery : IAntiforgery
    {
        public bool Allow { get; set; } = true;
        public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext) => throw new NotSupportedException();
        public AntiforgeryTokenSet GetTokens(HttpContext httpContext) => throw new NotSupportedException();
        public Task<bool> IsRequestValidAsync(HttpContext httpContext) => Task.FromResult(Allow);
        public Task ValidateRequestAsync(HttpContext httpContext) => Task.CompletedTask;
        public void SetCookieTokenAndHeader(HttpContext httpContext) { }
    }

    private sealed class StubHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Template.Tests";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
