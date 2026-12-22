using Faranou.Vendor.Host.Authentication;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

public sealed class VendorPermissionAuthorizationTests
{
    [Fact]
    public void CatalogHasUniqueVersionedPermissionIdentifiers()
    {
        Assert.True(VendorPermissionCatalog.Version > 0);
        Assert.NotEmpty(VendorPermissionCatalog.All);
        Assert.Equal(
            VendorPermissionCatalog.All.Count,
            VendorPermissionCatalog.All.Distinct(StringComparer.Ordinal).Count());
        Assert.All(VendorPermissionCatalog.All, permission =>
        {
            Assert.StartsWith("vendor.", permission, StringComparison.Ordinal);
            Assert.True(VendorPermissionCatalog.Contains(permission));
        });
    }

    [Fact]
    public void UnknownPermissionIsNotPartOfTheCatalog()
    {
        Assert.False(VendorPermissionCatalog.Contains("vendor.superuser"));
        Assert.False(VendorPermissionCatalog.Contains("Vendor.Licenses.Issue"));
    }

    [Fact]
    public async Task NamedPermissionPolicyRequiresMfaAdministratorAndPermission()
    {
        var options = new AuthorizationOptions();
        VendorAuthorizationPolicies.Configure(options);
        var provider = new VendorPermissionPolicyProvider(Options.Create(options));

        var policy = await provider.GetPolicyAsync(
            VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesIssue));

        Assert.NotNull(policy);
        Assert.Contains(policy!.Requirements, requirement => requirement is DenyAnonymousAuthorizationRequirement);
        Assert.Contains(policy.Requirements, requirement => requirement is VendorAdminAccessRequirement);
        Assert.Contains(
            policy.Requirements,
            requirement => requirement is VendorPermissionRequirement permission &&
                           permission.Permission == VendorPermissionCatalog.LicensesIssue);
    }

    [Fact]
    public async Task UnknownNamedPermissionStillCreatesDenyByDefaultRequirement()
    {
        var provider = new VendorPermissionPolicyProvider(Options.Create(new AuthorizationOptions()));

        var policy = await provider.GetPolicyAsync(VendorPermissionCatalog.PolicyFor("vendor.unregistered.permission"));

        Assert.NotNull(policy);
        Assert.Contains(
            policy!.Requirements,
            requirement => requirement is VendorPermissionRequirement permission &&
                           !VendorPermissionCatalog.Contains(permission.Permission));
    }

    [Fact]
    public async Task EveryVendorApiEndpointDeclaresExplicitAccessMetadata()
    {
        await using var factory = new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>();
        var dataSource = factory.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>();
        var apiEndpoints = dataSource.Endpoints
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) == true)
            .ToArray();

        Assert.NotEmpty(apiEndpoints);

        var unclassified = apiEndpoints
            .Where(endpoint =>
                endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null &&
                !endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Any())
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .ToArray();
        Assert.Empty(unclassified);

        var publicApiPaths = apiEndpoints
            .Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(endpoint => endpoint.RoutePattern.RawText!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var approvedPublicPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "/api/auth/antiforgery",
            "/api/auth/password",
            "/api/auth/totp/verify",
            "/api/auth/passkey/options",
            "/api/auth/passkey/sign-in",
            "/api/auth/logout",
            // Pre-authentication account recovery & MFA recovery-code verification:
            // antiforgery-protected, rate-limited, generic anti-enumeration responses,
            // and MFA/two-factor challenge cookie verification.
            "/api/auth/recovery/capabilities",
            "/api/auth/recovery/username",
            "/api/auth/recovery/password/request",
            "/api/auth/recovery/password/confirm",
            "/api/auth/recovery/email-otp/request",
            "/api/auth/recovery/email-otp/complete",
            "/api/auth/recovery/owner-emergency/complete",
            "/api/auth/recovery-code/verify",
            // First-run graphical Central Admin bootstrap (D-047):
            // gated by loopback/operator-secret policy, SQL Server sp_getapplock,
            // antiforgery, rate limiting, and permanent 409 lock after first enabled admin.
            "/api/bootstrap/status",
            "/api/bootstrap/check-username",
            "/api/bootstrap/account",
            "/api/bootstrap/verify-mfa",
            "/api/bootstrap/complete",
            "/api/vendor/provisioning-requests/{requestId}/acknowledgement",
            // Machine-to-machine amendment acknowledgement intake (#393, S-B decision):
            // authenticated only by a deployment-trusted customer signature over the canonical
            // envelope, with first-wins persistence and rate limiting.
            "/api/vendor/license-amendment-requests/{id:guid}/acknowledgement",
            // Machine-to-machine operational command acknowledgement intake (D-131, Stage 4):
            // authenticated only by a deployment-trusted customer signature bound to the exact
            // (CustomerReference, InstallationCode) pair, with replay protection and rate limiting.
            "/api/vendor/operational-commands/{id:guid}/acknowledgement",
            // بازیابی اتصال دیتابیس پیش از ورود (Issue #1026, D-145):
            // AllowAnonymous در سطح endpoint با این شش مسیر دقیق است، ولی هر یک درون handler با loopback (IP+Host)
            // و برای متدهای POST با چالش کنسول X-Faranou-Setup-Challenge، Origin دقیق، CSRF و تأیید صریح محافظت می‌شود.
            // سه مسیر /admin/status و /admin/apply و /admin/diagnose عمداً در این فهرست نیستند و با سیاست vendor.administrators.manage محافظت می‌شوند.
            "/api/system/database-recovery/antiforgery",
            "/api/system/database-recovery/status",
            "/api/system/database-recovery/diagnose",
            "/api/system/database-recovery/connection/save",
            "/api/system/database-recovery/migration-identity/prepare",
            "/api/system/database-recovery/migrations/apply"
        };

        Assert.Subset(approvedPublicPaths, publicApiPaths);
        Assert.Subset(publicApiPaths, approvedPublicPaths);
    }

    [Fact]
    public async Task EveryProtectedVendorApiEndpointRetainsActiveMfaAdministratorBaseline()
    {
        await using var factory = new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>();
        var dataSource = factory.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>();
        var policyProvider = factory.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        var protectedEndpoints = dataSource.Endpoints
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Where(endpoint =>
                endpoint.RoutePattern.RawText?.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) == true &&
                endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null)
            .ToArray();

        Assert.NotEmpty(protectedEndpoints);
        foreach (var endpoint in protectedEndpoints)
        {
            var authorizeData = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
            Assert.NotEmpty(authorizeData);

            var effectivePolicy = await AuthorizationPolicy.CombineAsync(policyProvider, authorizeData);
            Assert.NotNull(effectivePolicy);
            Assert.Contains(
                effectivePolicy!.Requirements,
                requirement => requirement is VendorAdminAccessRequirement);
        }
    }

    [Fact]
    public async Task EveryVendorAdminManagementEndpointRequiresAdministratorManagementPermission()
    {
        await using var factory = new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>();
        var dataSource = factory.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>();
        var policyProvider = factory.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        var adminEndpoints = dataSource.Endpoints
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith("/api/admin/", StringComparison.OrdinalIgnoreCase) == true)
            .ToArray();

        Assert.NotEmpty(adminEndpoints);
        foreach (var endpoint in adminEndpoints)
        {
            var rawPath = endpoint.RoutePattern.RawText ?? string.Empty;
            var expectedPermission =
                rawPath.StartsWith("/api/admin/audit/", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rawPath, "/api/admin/system-readiness", StringComparison.OrdinalIgnoreCase)
                    ? VendorPermissionCatalog.AuditRead
                    : VendorPermissionCatalog.AdministratorsManage;

            var authorizeData = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
            Assert.NotEmpty(authorizeData);
            var policy = await AuthorizationPolicy.CombineAsync(policyProvider, authorizeData);
            Assert.NotNull(policy);
            Assert.Contains(policy!.Requirements, requirement =>
                requirement is VendorPermissionRequirement permission &&
                permission.Permission == expectedPermission);
            Assert.Contains(policy.Requirements, requirement => requirement is VendorAdminAccessRequirement);
        }
    }

    [Fact]
    public async Task ResourceEvaluatorDeniesUnauthenticatedPrincipalWithoutQueryingDatabase()
    {
        var options = new DbContextOptionsBuilder<VendorDbContext>()
            .UseSqlServer("Server=localhost;Database=VendorTest;User Id=invalid;Password=invalid;TrustServerCertificate=True")
            .Options;
        await using var db = new VendorDbContext(options);
        var evaluator = new VendorResourceAccessEvaluator(db);
        var principal = new ClaimsPrincipal(new ClaimsIdentity());

        var allowed = await evaluator.HasAccessAsync(
            principal,
            new VendorResourceDescriptor("customer", Guid.NewGuid()),
            VendorPermissionCatalog.CustomersRead,
            CancellationToken.None);

        Assert.False(allowed);
    }

    [Fact]
    public async Task ResourceEvaluatorDeniesUnsupportedResourceTypeBeforeDatabaseAccess()
    {
        var options = new DbContextOptionsBuilder<VendorDbContext>()
            .UseSqlServer("Server=localhost;Database=VendorTest;User Id=invalid;Password=invalid;TrustServerCertificate=True")
            .Options;
        await using var db = new VendorDbContext(options);
        var evaluator = new VendorResourceAccessEvaluator(db);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString("D"))
        }, "test"));

        var allowed = await evaluator.HasAccessAsync(
            principal,
            new VendorResourceDescriptor("unknown-resource", Guid.NewGuid()),
            VendorPermissionCatalog.CustomersRead,
            CancellationToken.None);

        Assert.False(allowed);
    }

    [Fact]
    public async Task ResourcePolicyCombinesMfaPermissionAndResourceBoundaryRequirements()
    {
        var provider = new VendorPermissionPolicyProvider(Options.Create(new AuthorizationOptions()));

        var policy = await provider.GetPolicyAsync(
            VendorResourceCatalog.PolicyFor("license", VendorPermissionCatalog.LicensesIssue));

        Assert.NotNull(policy);
        Assert.Contains(policy!.Requirements, requirement => requirement is VendorAdminAccessRequirement);
        Assert.Contains(policy.Requirements, requirement =>
            requirement is VendorPermissionRequirement permission &&
            permission.Permission == VendorPermissionCatalog.LicensesIssue);
        Assert.Contains(policy.Requirements, requirement =>
            requirement is VendorResourcePermissionRequirement resource &&
            resource.ResourceType == "license" &&
            resource.Permission == VendorPermissionCatalog.LicensesIssue);
    }

    [Fact]
    public async Task CustomerStatusRecoveryIsAuthorizedByTheSourcePermissionOfTheWorkflow()
    {
        // GET /api/vendor/approvals/pending/customer/{id} recovers a customer status approval, so it
        // re-evaluates `vendor.customers.manage` with the customer resource boundary — the same policy
        // POST /api/vendor/approvals/status-change is authorized with. An approval id is therefore not
        // a capability: a session without the claim fails a requirement of this policy, and the
        // endpoint also scopes the lookup to the requesting operator.
        var provider = new VendorPermissionPolicyProvider(Options.Create(new AuthorizationOptions()));

        var policy = await provider.GetPolicyAsync(
            VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersManage));

        Assert.NotNull(policy);
        Assert.True(VendorResourceCatalog.Supports("customer", VendorPermissionCatalog.CustomersManage));
        Assert.Contains(policy!.Requirements, requirement => requirement is VendorAdminAccessRequirement);
        Assert.Contains(policy.Requirements, requirement =>
            requirement is VendorPermissionRequirement permission &&
            permission.Permission == VendorPermissionCatalog.CustomersManage);
        Assert.Contains(policy.Requirements, requirement =>
            requirement is VendorResourcePermissionRequirement resource &&
            resource.ResourceType == "customer" &&
            resource.Permission == VendorPermissionCatalog.CustomersManage);
    }

    [Fact]
    public void ResourceCatalogAllowsOnlyKnownResourceAndPermissionPairs()
    {
        Assert.True(VendorResourceCatalog.Supports("customer", VendorPermissionCatalog.CustomersRead));
        Assert.True(VendorResourceCatalog.Supports("license", VendorPermissionCatalog.LicensesIssue));
        Assert.False(VendorResourceCatalog.Supports("customer", VendorPermissionCatalog.LicensesIssue));
        Assert.False(VendorResourceCatalog.Supports("tenant", VendorPermissionCatalog.CustomersRead));
        Assert.False(VendorResourceCatalog.Supports("customer", "vendor.superuser"));
        Assert.False(VendorResourceCatalog.Supports(null, VendorPermissionCatalog.CustomersRead));
    }

    [Fact]
    public async Task MissingResourceAdapterDeniesAllResourceAccess()
    {
        var evaluator = new DenyAllVendorResourceAccessEvaluator();
        var result = await evaluator.HasAccessAsync(
            new System.Security.Claims.ClaimsPrincipal(),
            new VendorResourceDescriptor("customer", Guid.NewGuid()),
            VendorPermissionCatalog.CustomersRead,
            CancellationToken.None);

        Assert.False(result);
    }

    [Fact]
    public async Task NonPermissionPoliciesDelegateToDefaultProvider()
    {
        var options = new AuthorizationOptions();
        options.AddPolicy("ExistingCustomPolicy", policy => policy.RequireClaim("scope", "test"));
        var provider = new VendorPermissionPolicyProvider(Options.Create(options));

        var policy = await provider.GetPolicyAsync("ExistingCustomPolicy");

        Assert.NotNull(policy);
        Assert.Contains(
            policy!.Requirements,
            requirement => requirement is ClaimsAuthorizationRequirement claims &&
                           claims.ClaimType == "scope");
    }
}
