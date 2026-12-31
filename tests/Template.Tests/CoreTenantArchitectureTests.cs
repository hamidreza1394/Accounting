using System.Security.Claims;
using Data;
using Domain;
using Infrastructure.CorporateGroups;
using Infrastructure.Security;
using Infrastructure.Settings;
using Infrastructure.Tenancy;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Comprehensive Core tests for the first-class <see cref="Tenant"/> boundary (D-087, D-088, D-089, D-092, D-103, D-118, D-121):
/// multi-company tenants, server-side tenant resolution, per-tenant authentication &amp; lockout, session validation,
/// cross-tenant membership/corporate-group isolation, automatic company-to-tenant synchronization, operator manifest
/// backfill (dry-run, apply, fail-closed violations, append-only audit guard), and fail-closed unconfigured Google OAuth.
/// </summary>
public sealed class CoreTenantArchitectureTests
{
    private static DatabaseContext CreateInMemoryDatabase() =>
        new(new DbContextOptionsBuilder<DatabaseContext>()
            .UseInMemoryDatabase("CoreTenantArchitecture_" + Guid.NewGuid().ToString("N"))
            .Options);

    private static ClaimsPrincipal BuildAuthenticatedPrincipal(
        Guid userId,
        Guid sessionId,
        string? storedPasswordHash = null,
        string? roleName = null)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString("D")),
            new(CompanyAccessService.AccountKindClaimType, CompanyAccessService.UserAccountKind),
            new(WorkContextCookie.SessionIdClaimType, sessionId.ToString("D")),
            new(SessionValidator.CredentialStampClaimType, SessionValidator.ComputeCredentialStamp(storedPasswordHash)),
        };
        if (!string.IsNullOrWhiteSpace(roleName))
        {
            claims.Add(new Claim(ClaimTypes.Role, roleName));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
    }

    [Fact]
    public async Task MultiCompanyTenant_ResolvesTrueTenantAndCompanyScopes_AndIsolatesCrossCompanyAndCrossTenant()
    {
        await using var db = CreateInMemoryDatabase();

        var tenantA = new Tenant { Name = "Tenant Alpha", CustomerReference = "cust-alpha", CanonicalHost = "alpha.faranou.local" };
        var tenantB = new Tenant { Name = "Tenant Beta", CustomerReference = "cust-beta", CanonicalHost = "beta.faranou.local" };
        var boundaryA = Guid.NewGuid();
        var boundaryB = Guid.NewGuid();

        var companyA1 = new Company { Name = "Alpha Trading", TenantId = tenantA.Id, CustomerBoundaryId = boundaryA, IsActive = true };
        var companyA2 = new Company { Name = "Alpha Logistics", TenantId = tenantA.Id, CustomerBoundaryId = boundaryA, IsActive = true };
        var companyB1 = new Company { Name = "Beta Trading", TenantId = tenantB.Id, CustomerBoundaryId = boundaryB, IsActive = true };

        var userA = new User("alice@alpha.example.test") { Username = "alice", TenantId = tenantA.Id, IsActive = true };
        db.Tenants.AddRange(tenantA, tenantB);
        db.Companies.AddRange(companyA1, companyA2, companyB1);
        db.Users.Add(userA);

        var roleA1 = new CompanyRole { CompanyId = companyA1.Id, Company = companyA1, Code = "ADMIN", Name = "Admin", IsActive = true };
        var periodA1 = new FiscalPeriod
        {
            CompanyId = companyA1.Id,
            Company = companyA1,
            Title = "FY 1405",
            StartDate = new DateOnly(2026, 3, 21),
            EndDate = new DateOnly(2027, 3, 20),
            Status = FiscalPeriodStatus.Open,
        };
        db.CompanyRoles.Add(roleA1);
        db.FiscalPeriods.Add(periodA1);
        db.UserCompanyMemberships.Add(new UserCompanyMembership
        {
            UserId = userA.Id,
            CompanyId = companyA1.Id,
            Company = companyA1,
            RoleId = roleA1.Id,
            Role = roleA1,
            IsActive = true,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        // DatabaseContext automatically stamps TenantId from Company.TenantId on newly added company-owned rows.
        Assert.Equal(tenantA.Id, roleA1.TenantId);
        Assert.Equal(tenantA.Id, periodA1.TenantId);
        Assert.Equal(tenantA.Id, (await db.UserCompanyMemberships.SingleAsync(TestContext.Current.CancellationToken)).TenantId);

        var accessService = new CompanyAccessService(db);
        var accessible = await accessService.GetAccessibleCompaniesAsync(userA.Id, TestContext.Current.CancellationToken);
        var companyAccess = Assert.Single(accessible);
        Assert.Equal(companyA1.Id, companyAccess.CompanyId);
        Assert.Equal(tenantA.Id, companyAccess.TenantId);
        Assert.NotEqual(companyAccess.TenantId, companyAccess.CompanyId);

        var scope = OwnershipScope.FromVerifiedCompany(companyAccess);
        Assert.Equal(tenantA.Id, scope.Tenant.Value);
        Assert.Equal(companyA1.Id, scope.Company.Value);
        Assert.NotEqual(scope.Tenant.Value, scope.Company.Value);

        // Same-tenant sibling company without membership and cross-tenant company are both denied.
        Assert.Null(await accessService.FindAccessibleCompanyAsync(userA.Id, companyA2.Id, TestContext.Current.CancellationToken));
        Assert.Null(await accessService.FindAccessibleCompanyAsync(userA.Id, companyB1.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DatabaseContext_SyncAddedCompanyOwnedTenantIds_FailsClosedOnExplicitTenantMismatch()
    {
        await using var db = CreateInMemoryDatabase();

        var tenantA = new Tenant { Name = "Tenant A", CustomerReference = "ref-a" };
        var tenantB = new Tenant { Name = "Tenant B", CustomerReference = "ref-b" };
        var companyA = new Company { Name = "Company A", TenantId = tenantA.Id, IsActive = true };

        db.Tenants.AddRange(tenantA, tenantB);
        db.Companies.Add(companyA);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        db.CompanyRoles.Add(new CompanyRole
        {
            CompanyId = companyA.Id,
            TenantId = tenantB.Id,
            Code = "MISMATCH",
            Name = "Mismatch",
            IsActive = true,
        });

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => db.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DatabaseContext_InventoryListLayout_FailsClosedOnTenantOfAnotherCompany()
    {
        await using var db = CreateInMemoryDatabase();

        var tenantA = new Tenant { Name = "Tenant A", CustomerReference = "ref-a" };
        var tenantB = new Tenant { Name = "Tenant B", CustomerReference = "ref-b" };
        var companyA = new Company { Name = "Company A", TenantId = tenantA.Id, IsActive = true };

        db.Tenants.AddRange(tenantA, tenantB);
        db.Companies.Add(companyA);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        db.InventoryListLayouts.Add(new InventoryListLayout
        {
            CompanyId = companyA.Id,
            TenantId = tenantB.Id,
            UserId = Guid.NewGuid(),
            FormKey = "units",
            Content = "{}",
        });

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => db.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TrustedTenantResolver_ResolvesConfiguredOrCanonicalHost_AndFailsClosedOnUnknownOrInactiveHost()
    {
        await using var db = CreateInMemoryDatabase();
        var activeTenant = new Tenant
        {
            Name = "Active Customer",
            CustomerReference = "cust-active",
            CanonicalHost = "alpha.example.test",
            IsActive = true,
        };
        var inactiveTenant = new Tenant
        {
            Name = "Suspended Customer",
            CustomerReference = "cust-suspended",
            CanonicalHost = "suspended.example.test",
            IsActive = false,
        };
        db.Tenants.AddRange(activeTenant, inactiveTenant);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var dedicatedResolver = new TrustedTenantResolver(
            db,
            Options.Create(new TenantResolutionSettings { ConfiguredTenantId = activeTenant.Id }));
        var dedicated = await dedicatedResolver.ResolveAsync(httpContext: null, TestContext.Current.CancellationToken);
        Assert.Equal(TenantResolutionOutcome.Resolved, dedicated.Outcome);
        Assert.Equal(activeTenant.Id, dedicated.TenantId);
        Assert.Equal("cust-active", dedicated.CustomerReference);

        var hostResolver = new TrustedTenantResolver(
            db,
            Options.Create(new TenantResolutionSettings
            {
                ResolveFromRequestHost = true,
                RequireTenantResolution = true,
                TrustedHosts = ["*.example.test"],
            }));

        // Host resolution without a concrete host allowlist (or with wildcard AllowedHosts = "*") fails closed.
        var unguardedResolver = new TrustedTenantResolver(
            db,
            Options.Create(new TenantResolutionSettings
            {
                ResolveFromRequestHost = true,
                RequireTenantResolution = true,
            }),
            new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["AllowedHosts"] = "*" })
                .Build());

        var validHttp = new DefaultHttpContext();
        validHttp.Request.Host = new HostString("ALPHA.EXAMPLE.TEST.", 8443);
        validHttp.Request.Headers["X-Forwarded-Host"] = "attacker.example.test";
        validHttp.Request.Headers["X-Tenant-Id"] = inactiveTenant.Id.ToString("D");

        var resolvedHost = await hostResolver.ResolveAsync(validHttp, TestContext.Current.CancellationToken);
        Assert.Equal(TenantResolutionOutcome.Resolved, resolvedHost.Outcome);
        Assert.Equal(activeTenant.Id, resolvedHost.TenantId);

        var unguardedResult = await unguardedResolver.ResolveAsync(validHttp, TestContext.Current.CancellationToken);
        Assert.Equal(TenantResolutionOutcome.Unresolved, unguardedResult.Outcome);
        Assert.Null(unguardedResult.TenantId);

        var unknownHttp = new DefaultHttpContext();
        unknownHttp.Request.Host = new HostString("unknown.example.test");
        var unresolved = await hostResolver.ResolveAsync(unknownHttp, TestContext.Current.CancellationToken);
        Assert.Equal(TenantResolutionOutcome.Unresolved, unresolved.Outcome);
        Assert.Null(unresolved.TenantId);

        var suspendedHttp = new DefaultHttpContext();
        suspendedHttp.Request.Host = new HostString("suspended.example.test");
        var suspended = await hostResolver.ResolveAsync(suspendedHttp, TestContext.Current.CancellationToken);
        Assert.Equal(TenantResolutionOutcome.Unresolved, suspended.Outcome);
        Assert.Null(suspended.TenantId);

        // Even when RequireTenantResolution is false, a spoofed/disallowed Host header fails closed (Unresolved).
        var optionalHostResolver = new TrustedTenantResolver(
            db,
            Options.Create(new TenantResolutionSettings
            {
                ResolveFromRequestHost = true,
                RequireTenantResolution = false,
                TrustedHosts = ["*.example.test"],
            }));
        var spoofedHttp = new DefaultHttpContext();
        spoofedHttp.Request.Host = new HostString("evil.attacker.invalid");
        var spoofedResult = await optionalHostResolver.ResolveAsync(spoofedHttp, TestContext.Current.CancellationToken);
        Assert.Equal(TenantResolutionOutcome.Unresolved, spoofedResult.Outcome);
        Assert.Null(spoofedResult.TenantId);

        // Malformed empty-label host ("alpha..example.test") and leading-hyphen allowlist labels ("*.-example.test") fail closed.
        var malformedLabelHttp = new DefaultHttpContext();
        malformedLabelHttp.Request.Host = new HostString("alpha..example.test");
        Assert.Equal(TenantResolutionOutcome.Unresolved,
            (await optionalHostResolver.ResolveAsync(malformedLabelHttp, TestContext.Current.CancellationToken)).Outcome);
        Assert.False(TenantResolutionSettings.IsValidHostAllowlistPattern("*.-example.test"));
        Assert.False(TenantResolutionSettings.IsValidHostAllowlistPattern("*." + new string('a', 64) + ".test"));

        // Single-label TLD wildcards ("*.com") and mutually exclusive ConfiguredTenantId + ResolveFromRequestHost fail closed.
        var tldWildcardResolver = new TrustedTenantResolver(
            db,
            Options.Create(new TenantResolutionSettings
            {
                ResolveFromRequestHost = true,
                TrustedHosts = ["*.test"],
            }));
        Assert.Equal(TenantResolutionOutcome.Unresolved,
            (await tldWildcardResolver.ResolveAsync(validHttp, TestContext.Current.CancellationToken)).Outcome);

        var conflictingModeResolver = new TrustedTenantResolver(
            db,
            Options.Create(new TenantResolutionSettings
            {
                ConfiguredTenantId = activeTenant.Id,
                ResolveFromRequestHost = true,
                TrustedHosts = ["*.example.test"],
            }));
        Assert.Equal(TenantResolutionOutcome.Unresolved,
            (await conflictingModeResolver.ResolveAsync(validHttp, TestContext.Current.CancellationToken)).Outcome);
    }

    [Fact]
    public async Task AuthenticationAndLockout_IsolateSameUsernameAcrossTenants_AndSessionValidatorRejectsCrossTenantCookie()
    {
        await using var db = CreateInMemoryDatabase();
        var hasher = new PasswordHashService();

        var tenantA = new Tenant { Name = "Tenant A", CustomerReference = "cust-a", CanonicalHost = "a.example.test" };
        var tenantB = new Tenant { Name = "Tenant B", CustomerReference = "cust-b", CanonicalHost = "b.example.test" };
        var userA = new User("shared-admin@a.example.test")
        {
            Username = "shared-admin",
            TenantId = tenantA.Id,
            Password = hasher.Hash("Correct-Alpha-Pass-1!"),
            IsActive = true,
        };
        var userB = new User("shared-admin@b.example.test")
        {
            Username = "shared-admin",
            TenantId = tenantB.Id,
            Password = hasher.Hash("Correct-Beta-Pass-2!"),
            IsActive = true,
        };
        db.Tenants.AddRange(tenantA, tenantB);
        db.Users.AddRange(userA, userB);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var resolver = new TrustedTenantResolver(
            db,
            Options.Create(new TenantResolutionSettings
            {
                ResolveFromRequestHost = true,
                RequireTenantResolution = true,
                TrustedHosts = ["*.example.test"],
            }));

        var accessor = new HttpContextAccessor();
        var auth = new Infrastructure.Security.AuthenticationService(
            db,
            NullLogger.Instance,
            new ApplicationSettings(),
            hasher,
            resolver,
            accessor);

        // Unresolved host fails closed without authenticating either tenant account.
        var unknownCtx = new DefaultHttpContext();
        unknownCtx.Request.Host = new HostString("unknown.example.test");
        accessor.HttpContext = unknownCtx;
        var unknownAttempt = await auth.AuthenticateAsync("shared-admin", "Correct-Alpha-Pass-1!", "127.0.0.1");
        Assert.Equal(LoginOutcome.InvalidCredentials, unknownAttempt.Outcome);

        // Lock out "shared-admin" in Tenant A with 5 wrong attempts.
        var ctxA = new DefaultHttpContext();
        ctxA.Request.Host = new HostString("a.example.test");
        accessor.HttpContext = ctxA;
        for (var attempt = 0; attempt < Infrastructure.Security.AuthenticationService.MaxFailedAttempts; attempt++)
        {
            var failed = await auth.AuthenticateAsync("shared-admin", "Wrong-Password", "127.0.0.1");
            Assert.Equal(LoginOutcome.InvalidCredentials, failed.Outcome);
        }

        var lockedInA = await auth.AuthenticateAsync("shared-admin", "Correct-Alpha-Pass-1!", "127.0.0.1");
        Assert.Equal(LoginOutcome.TemporarilyLocked, lockedInA.Outcome);

        // Tenant B's "shared-admin" is completely unaffected by Tenant A's failed attempts and signs in cleanly.
        var ctxB = new DefaultHttpContext();
        ctxB.Request.Host = new HostString("b.example.test");
        accessor.HttpContext = ctxB;
        var succeededInB = await auth.AuthenticateAsync("shared-admin", "Correct-Beta-Pass-2!", "127.0.0.1");
        Assert.Equal(LoginOutcome.Succeeded, succeededInB.Outcome);
        Assert.Equal(userB.Id, succeededInB.User!.Id);

        // SessionValidator accepts Tenant B's session on b.example.test, and rejects the exact same cookie on a.example.test.
        var session = new UserSession
        {
            UserId = userB.Id,
            CreatedAtUtc = DateTime.UtcNow,
            LastSeenAtUtc = DateTime.UtcNow,
        };
        db.UserSessions.Add(session);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var principalB = BuildAuthenticatedPrincipal(userB.Id, session.Id, userB.Password);

        var servicesB = new ServiceCollection()
            .AddSingleton(db)
            .AddSingleton(resolver)
            .AddSingleton<IHttpContextAccessor>(new HttpContextAccessor { HttpContext = ctxB })
            .BuildServiceProvider();
        Assert.True(await SessionValidator.IsSessionValidAsync(principalB, servicesB, TestContext.Current.CancellationToken));

        var servicesOnHostA = new ServiceCollection()
            .AddSingleton(db)
            .AddSingleton(resolver)
            .AddSingleton<IHttpContextAccessor>(new HttpContextAccessor { HttpContext = ctxA })
            .BuildServiceProvider();
        Assert.False(await SessionValidator.IsSessionValidAsync(principalB, servicesOnHostA, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MembershipRequestsAndCorporateGroups_RejectCrossTenantOperations_EvenWhenCustomerBoundaryMatches()
    {
        await using var db = CreateInMemoryDatabase();
        var sharedBoundary = Guid.NewGuid();
        var tenantA = new Tenant { Name = "Tenant A", CustomerReference = "cust-a" };
        var tenantB = new Tenant { Name = "Tenant B", CustomerReference = "cust-b" };

        var companyA = new Company { Name = "Company A", TenantId = tenantA.Id, CustomerBoundaryId = sharedBoundary, IsActive = true };
        var companyB = new Company { Name = "Company B", TenantId = tenantB.Id, CustomerBoundaryId = sharedBoundary, IsActive = true };

        var viewGroupPerm = new PermissionDefinition { Code = CorporateGroupPermissions.View, Name = "View Groups" };
        var manageGroupPerm = new PermissionDefinition { Code = CorporateGroupPermissions.Manage, Name = "Manage Groups" };
        var manageMembersPerm = new PermissionDefinition { Code = CorporateGroupPermissions.ManageMembers, Name = "Manage Members" };
        db.PermissionDefinitions.AddRange(viewGroupPerm, manageGroupPerm, manageMembersPerm);

        var userA = new User("user-a@example.test") { Username = "user-a", TenantId = tenantA.Id, IsActive = true };
        var roleA = new CompanyRole { CompanyId = companyA.Id, Company = companyA, Code = "MGR_A", Name = "Manager A", IsActive = true };
        var roleB = new CompanyRole { CompanyId = companyB.Id, Company = companyB, Code = "MGR_B", Name = "Manager B", IsActive = true };
        db.Tenants.AddRange(tenantA, tenantB);
        db.Companies.AddRange(companyA, companyB);
        db.Users.Add(userA);
        db.CompanyRoles.AddRange(roleA, roleB);
        db.CompanyRolePermissions.AddRange(
            new CompanyRolePermission { RoleId = roleA.Id, PermissionId = viewGroupPerm.Id },
            new CompanyRolePermission { RoleId = roleA.Id, PermissionId = manageGroupPerm.Id },
            new CompanyRolePermission { RoleId = roleA.Id, PermissionId = manageMembersPerm.Id },
            new CompanyRolePermission { RoleId = roleB.Id, PermissionId = viewGroupPerm.Id },
            new CompanyRolePermission { RoleId = roleB.Id, PermissionId = manageMembersPerm.Id });
        db.UserCompanyMemberships.Add(new UserCompanyMembership
        {
            UserId = userA.Id,
            CompanyId = companyA.Id,
            Company = companyA,
            RoleId = roleA.Id,
            Role = roleA,
            IsActive = true,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var access = new CompanyAccessService(db);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, userA.Id.ToString("D")),
                new Claim(CompanyAccessService.AccountKindClaimType, CompanyAccessService.UserAccountKind),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme));

        // 1. Cross-Tenant membership request is rejected even though CustomerBoundaryId was forced equal.
        var crossTenantRequest = await Server.Api.CompanyMembershipRequestEndpoints.RequestMembershipAsync(
            new DefaultHttpContext(),
            principal,
            new Server.Api.CreateCompanyMembershipRequestRequest(companyB.Id),
            new PassThroughAntiforgery(),
            db,
            access,
            TimeProvider.System,
            TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status404NotFound, (crossTenantRequest as IStatusCodeHttpResult)?.StatusCode);
        Assert.Empty(await db.CompanyMembershipRequests.ToListAsync(TestContext.Current.CancellationToken));

        // 2. CorporateGroupService rejects adding a cross-Tenant company to a Tenant A group.
        db.UserCompanyMemberships.Add(new UserCompanyMembership
        {
            UserId = userA.Id,
            CompanyId = companyB.Id,
            Company = companyB,
            RoleId = roleB.Id,
            Role = roleB,
            IsActive = true,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var groupService = new CorporateGroupService(db, access, TimeProvider.System);
        var createdGroup = await groupService.CreateGroupAsync(
            userA.Id, companyA.Id, "GRP-A", "Alpha Group", TestContext.Current.CancellationToken);
        Assert.True(createdGroup.Succeeded);

        var crossTenantMember = await groupService.AddMemberAsync(
            userA.Id,
            createdGroup.Value,
            companyB.Id,
            CorporateGroupMemberRole.Subsidiary,
            new DateOnly(2026, 3, 21),
            null,
            TestContext.Current.CancellationToken);
        Assert.False(crossTenantMember.Succeeded);
        Assert.Equal(CorporateGroupOutcome.NotFound, crossTenantMember.Outcome);

        // 3. A tenantless account (User.TenantId == null) never gains CompanyAccess to a Tenant-owned company (D-118 §5, §11).
        var tenantlessUser = new User("tenantless@example.test") { Username = "tenantless", TenantId = null, IsActive = true };
        db.Users.Add(tenantlessUser);
        db.UserCompanyMemberships.Add(new UserCompanyMembership
        {
            UserId = tenantlessUser.Id,
            CompanyId = companyA.Id,
            Company = companyA,
            RoleId = roleA.Id,
            Role = roleA,
            IsActive = true,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        Assert.Empty(await access.GetAccessibleCompaniesAsync(tenantlessUser.Id, TestContext.Current.CancellationToken));
        Assert.Null(await access.FindAccessibleCompanyAsync(tenantlessUser.Id, companyA.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TenantManifestBackfillService_SupportsDryRunAndApply_PreservesAuditImmutability_AndFailsClosedOnViolations()
    {
        await using var db = CreateInMemoryDatabase();

        var installAdminRole = new Role(Constants.Role.Admin) { IsActive = true };
        var installAdmin = new User("ops-lead@faranou.test")
        {
            Username = "ops-lead",
            Role = installAdminRole,
            RoleId = installAdminRole.Id,
            IsActive = true,
        };

        var company1 = new Company { Name = "Holding Co", IsActive = true };
        var company2 = new Company { Name = "Subsidiary Co", IsActive = true };
        var user1 = new User("holding-user@example.test") { Username = "holding-user", IsActive = true };

        var role1 = new CompanyRole { CompanyId = company1.Id, Company = company1, Code = "ADMIN", Name = "Admin", IsActive = true };
        var period1 = new FiscalPeriod
        {
            CompanyId = company1.Id,
            Company = company1,
            Title = "FY 1405",
            StartDate = new DateOnly(2026, 3, 21),
            EndDate = new DateOnly(2027, 3, 20),
            Status = FiscalPeriodStatus.Open,
        };
        var audit1 = new SecurityAuditEvent
        {
            UserId = user1.Id,
            CompanyId = company1.Id,
            EventType = "CompanyRoleCreated",
            OccurredAtUtc = DateTime.UtcNow,
        };

        db.Roles.Add(installAdminRole);
        db.Companies.AddRange(company1, company2);
        db.Users.AddRange(installAdmin, user1);
        db.CompanyRoles.Add(role1);
        db.FiscalPeriods.Add(period1);
        db.UserCompanyMemberships.Add(new UserCompanyMembership
        {
            UserId = user1.Id,
            CompanyId = company1.Id,
            Company = company1,
            RoleId = role1.Id,
            Role = role1,
            IsActive = true,
        });
        db.OwnershipRelationships.Add(new OwnershipRelationship
        {
            ParentCompanyId = company1.Id,
            SubsidiaryCompanyId = company2.Id,
            OwnershipPercentage = 100m,
            VotingPercentage = 100m,
            ControlBasis = ControlBasis.Control,
            ValidFrom = new DateOnly(2026, 1, 1),
            CreatedAtUtc = DateTime.UtcNow,
        });
        db.SecurityAuditEvents.Add(audit1);
        var photo = new CompanyEmployeePhoto { CompanyId = company1.Id, EmployeeId = Guid.NewGuid(), ContentType = "image/png", Content = [1] };
        db.CompanyEmployeePhotos.Add(photo);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        // The command runs on its own context, which tracks no photo.
        db.Entry(photo).State = EntityState.Detached;

        var service = new TenantManifestBackfillService(db, TimeProvider.System);

        // 1. Fail-closed if manifest splits Parent and Subsidiary across two Tenants.
        var splitBase = new TenantBackfillManifest(
        [
            new TenantBackfillManifestEntry(Guid.NewGuid(), "T1", "cust-1", "t1.example.test", [company1.Id]),
            new TenantBackfillManifestEntry(Guid.NewGuid(), "T2", "cust-2", "t2.example.test", [company2.Id]),
        ]);
        var invalidSplitManifest = splitBase with
        {
            ApprovedBy = installAdmin.Username,
            ExpectedSha256 = TenantManifestBackfillService.ComputeManifestSha256(splitBase),
        };
        var splitResult = await service.ExecuteAsync(invalidSplitManifest, apply: true, TestContext.Current.CancellationToken);
        Assert.False(splitResult.Succeeded);
        Assert.Equal("cross_tenant_company_ownership", splitResult.ErrorCode);
        Assert.Null((await db.Companies.FindAsync([company1.Id], TestContext.Current.CancellationToken))!.TenantId);

        // 2. Dry-run reports exact counts without mutating stored rows; apply without ExpectedSha256,
        // without ApprovedBy, or with an unverified free-text ApprovedBy is rejected fail-closed (D-092).
        var targetTenantId = Guid.NewGuid();
        var unapprovedManifest = new TenantBackfillManifest(
        [
            new TenantBackfillManifestEntry(
                targetTenantId,
                "Customer One",
                "cust-one",
                "one.example.test",
                [company1.Id, company2.Id]),
        ]);

        var dryRun = await service.ExecuteAsync(unapprovedManifest, apply: false, TestContext.Current.CancellationToken);
        Assert.True(dryRun.Succeeded);
        Assert.True(dryRun.DryRun);
        Assert.Equal(1, dryRun.TenantsCreated);
        Assert.Equal(2, dryRun.CompaniesBackfilled);
        Assert.Equal(1, dryRun.UsersBackfilled);
        Assert.Empty(await db.Tenants.ToListAsync(TestContext.Current.CancellationToken));
        Assert.Null((await db.Companies.FindAsync([company1.Id], TestContext.Current.CancellationToken))!.TenantId);

        var expectedDigest = TenantManifestBackfillService.ComputeManifestSha256(unapprovedManifest);

        var missingDigestApply = await service.ExecuteAsync(
            unapprovedManifest with { ApprovedBy = installAdmin.Username },
            apply: true,
            TestContext.Current.CancellationToken);
        Assert.False(missingDigestApply.Succeeded);
        Assert.Equal("manifest_digest_required", missingDigestApply.ErrorCode);

        var malformedDigestApply = await service.ExecuteAsync(
            unapprovedManifest with { ApprovedBy = installAdmin.Username, ExpectedSha256 = "not-a-sha256" },
            apply: true,
            TestContext.Current.CancellationToken);
        Assert.False(malformedDigestApply.Succeeded);
        Assert.Equal("manifest_digest_invalid", malformedDigestApply.ErrorCode);

        var wrongDigestApply = await service.ExecuteAsync(
            unapprovedManifest with { ApprovedBy = installAdmin.Username, ExpectedSha256 = new string('a', 64) },
            apply: true,
            TestContext.Current.CancellationToken);
        Assert.False(wrongDigestApply.Succeeded);
        Assert.Equal("manifest_digest_mismatch", wrongDigestApply.ErrorCode);

        var unapprovedApply = await service.ExecuteAsync(
            unapprovedManifest with { ExpectedSha256 = expectedDigest },
            apply: true,
            TestContext.Current.CancellationToken);
        Assert.False(unapprovedApply.Succeeded);
        Assert.Equal("manifest_approver_required", unapprovedApply.ErrorCode);

        var unverifiedStringApprover = await service.ExecuteAsync(
            unapprovedManifest with { ApprovedBy = "arbitrary-free-text-approver", ExpectedSha256 = expectedDigest },
            apply: true,
            TestContext.Current.CancellationToken);
        Assert.False(unverifiedStringApprover.Succeeded);
        Assert.Equal("manifest_approver_unverified", unverifiedStringApprover.ErrorCode);

        var nonAdminApprover = await service.ExecuteAsync(
            unapprovedManifest with { ApprovedBy = user1.Username, ExpectedSha256 = expectedDigest },
            apply: true,
            TestContext.Current.CancellationToken);
        Assert.False(nonAdminApprover.Succeeded);
        Assert.Equal("manifest_approver_unverified", nonAdminApprover.ErrorCode);

        // CLI --apply requires --expected-sha256 on the command line even if ExpectedSha256 is inside the JSON file.
        var tempManifestFile = Path.Combine(Path.GetTempPath(), $"tenant-manifest-{Guid.NewGuid():N}.json");
        try
        {
            var selfAttestedJson = System.Text.Json.JsonSerializer.Serialize(unapprovedManifest with
            {
                ApprovedBy = installAdmin.Username,
                ExpectedSha256 = expectedDigest,
            });
            await File.WriteAllTextAsync(tempManifestFile, selfAttestedJson, TestContext.Current.CancellationToken);
            using var cliOut = new StringWriter();
            using var cliErr = new StringWriter();
            var cliExit = await TenantBackfillCommand.RunAsync(
                ["--backfill-tenants", "--manifest", tempManifestFile, "--apply"],
                service,
                cliOut,
                cliErr,
                TestContext.Current.CancellationToken);
            Assert.Equal(1, cliExit);
            Assert.Contains("manifest_digest_required", cliErr.ToString(), StringComparison.Ordinal);
            Assert.Empty(await db.Tenants.ToListAsync(TestContext.Current.CancellationToken));
        }
        finally
        {
            if (File.Exists(tempManifestFile))
                File.Delete(tempManifestFile);
        }

        var validManifest = unapprovedManifest with
        {
            ApprovedBy = installAdmin.Username,
            ExpectedSha256 = expectedDigest,
        };

        // 3. Apply stamps TenantId across all rows including null-TenantId SecurityAuditEvents and records verified approver UserId.
        var applied = await service.ExecuteAsync(validManifest, apply: true, TestContext.Current.CancellationToken);
        Assert.True(applied.Succeeded);
        Assert.False(applied.DryRun);
        Assert.Equal(targetTenantId, (await db.Tenants.SingleAsync(TestContext.Current.CancellationToken)).Id);
        Assert.Equal(targetTenantId, (await db.Companies.FindAsync([company1.Id], TestContext.Current.CancellationToken))!.TenantId);
        Assert.Equal(targetTenantId, (await db.Companies.FindAsync([company2.Id], TestContext.Current.CancellationToken))!.TenantId);
        Assert.Equal(targetTenantId, (await db.Users.FindAsync([user1.Id], TestContext.Current.CancellationToken))!.TenantId);
        Assert.Equal(targetTenantId, (await db.CompanyRoles.FindAsync([role1.Id], TestContext.Current.CancellationToken))!.TenantId);
        Assert.Equal(targetTenantId, (await db.FiscalPeriods.FindAsync([period1.Id], TestContext.Current.CancellationToken))!.TenantId);
        Assert.Equal(targetTenantId, (await db.SecurityAuditEvents.FindAsync([audit1.Id], TestContext.Current.CancellationToken))!.TenantId);

        var stamped = await db.CompanyEmployeePhotos.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal((photo.Id, targetTenantId), (stamped.Id, stamped.TenantId!.Value));
        Assert.Equal([1], stamped.Content);

        var backfillAudit = await db.SecurityAuditEvents
            .SingleAsync(item => item.EventType == "TenantManifestBackfillApplied", TestContext.Current.CancellationToken);
        Assert.Equal(installAdmin.Id, backfillAudit.UserId);
        Assert.Equal(expectedDigest, backfillAudit.EntityId);

        // 4. D-088 append-only audit guard remains strictly enforced outside BeginAuditTenantBackfillScope().
        audit1.EventType = "TamperedEvent";
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => db.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TenantAdministrationEndpoints_EnforceOperatorAuthorization_AndRegisterNormalizedTenant()
    {
        await using var db = CreateInMemoryDatabase();
        var adminRole = new Role(Constants.Role.Admin) { IsActive = true };
        var adminUser = new User("install-admin@example.test") { Username = "install-admin", Role = adminRole, RoleId = adminRole.Id, IsActive = true };
        var regularUser = new User("regular-user@example.test") { Username = "regular-user", IsActive = true };
        db.Roles.Add(adminRole);
        db.Users.AddRange(adminUser, regularUser);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var regularPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, regularUser.Id.ToString("D")),
                new Claim("AccountKind", "User"),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme));
        var forbidden = await Server.Api.TenantAdministrationEndpoints.RegisterTenantAsync(
            new DefaultHttpContext(),
            regularPrincipal,
            new Server.Api.RegisterTenantRequest("Tenant X", "cust-x", "x.example.test"),
            new PassThroughAntiforgery(),
            db,
            TimeProvider.System,
            TestContext.Current.CancellationToken);
        Assert.IsType<ForbidHttpResult>(forbidden);

        var adminPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, adminUser.Id.ToString("D")),
                new Claim("AccountKind", "User"),
                new Claim(ClaimTypes.Role, Constants.Role.Admin),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme));
        var created = await Server.Api.TenantAdministrationEndpoints.RegisterTenantAsync(
            new DefaultHttpContext(),
            adminPrincipal,
            new Server.Api.RegisterTenantRequest("Tenant X", "cust-x", "X.EXAMPLE.TEST."),
            new PassThroughAntiforgery(),
            db,
            TimeProvider.System,
            TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status201Created, (created as IStatusCodeHttpResult)?.StatusCode);

        var stored = await db.Tenants.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal("cust-x", stored.CustomerReference);
        Assert.Equal("x.example.test", stored.CanonicalHost);
    }

    [Fact]
    public async Task GooglePages_Return404FailClosed_WhenGoogleAuthenticationSchemeIsNotRegistered()
    {
        var services = new ServiceCollection()
            .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie()
            .Services
            .BuildServiceProvider();
        var schemeProvider = services.GetRequiredService<IAuthenticationSchemeProvider>();

        var loginModel = new Server.Pages.Google.LoginModel(schemeProvider);
        var responseModel = new Server.Pages.Google.ResponseModel(schemeProvider);

        Assert.IsType<NotFoundResult>(await loginModel.OnGet());
        Assert.IsType<NotFoundResult>(await responseModel.OnGet());
    }

    private sealed class PassThroughAntiforgery : IAntiforgery
    {
        public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext) => new("req", "cookie", "field", "header");
        public AntiforgeryTokenSet GetTokens(HttpContext httpContext) => new("req", "cookie", "field", "header");
        public Task<bool> IsRequestValidAsync(HttpContext httpContext) => Task.FromResult(true);
        public void SetCookieTokenAndHeader(HttpContext httpContext) { }
        public Task ValidateRequestAsync(HttpContext httpContext) => Task.CompletedTask;
    }
}
