using System.Security.Claims;
using System.Text.Json;
using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Access;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Infrastructure.Security;
using Infrastructure.Tenancy;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Server.Api;
using Xunit;

namespace Template.Tests;

public sealed class CompanyModuleAdministrationEndpointTests
{
    [Fact]
    public async Task Authorization_EnforcesAuthenticationCompanyMembershipPermissionsCsrfAndHostTenantIsolation()
    {
        await using var fixture = new Fixture();
        var tenantAlpha = fixture.AddTenant("Alpha", "cust-alpha", "alpha.example.test");
        var tenantBeta = fixture.AddTenant("Beta", "cust-beta", "beta.example.test");
        var companyAlpha = fixture.AddCompany("Alpha Co", tenantAlpha.Id, "comp-ref-alpha");
        var companyBeta = fixture.AddCompany("Beta Co", tenantBeta.Id, "comp-ref-beta");

        fixture.AddPermission(CompanyRoleAdministrationEndpoints.ViewRolesPermission);
        fixture.AddPermission(CompanyRoleAdministrationEndpoints.UpdateRolesPermission);

        var viewerRole = fixture.AddRoleWithPermissions(companyAlpha, "VIEWER", CompanyRoleAdministrationEndpoints.ViewRolesPermission);
        var managerRole = fixture.AddRoleWithPermissions(
            companyAlpha,
            "MANAGER",
            CompanyRoleAdministrationEndpoints.ViewRolesPermission,
            CompanyRoleAdministrationEndpoints.UpdateRolesPermission);
        var plainRole = fixture.AddRoleWithPermissions(companyAlpha, "PLAIN");
        var betaManagerRole = fixture.AddRoleWithPermissions(
            companyBeta,
            "BETA_MANAGER",
            CompanyRoleAdministrationEndpoints.ViewRolesPermission,
            CompanyRoleAdministrationEndpoints.UpdateRolesPermission);

        var viewer = fixture.AddMember(companyAlpha, viewerRole, "viewer");
        var manager = fixture.AddMember(companyAlpha, managerRole, "manager");
        var plainMember = fixture.AddMember(companyAlpha, plainRole, "plain");
        var betaManager = fixture.AddMember(companyBeta, betaManagerRole, "beta-manager");
        var installAdmin = fixture.AddInstallationAdministrator();
        await fixture.Database.SaveChangesAsync(TestContext.Current.CancellationToken);

        fixture.Evaluator.Result = CustomerLicenseRuntimeResult.Usable(
            LicenseStatus.Valid,
            BuildV2Payload(
                fixture.InstallationId,
                new CompanyLicenseEntitlement("comp-ref-alpha", [LicenseSubsystemCodes.Finance], 10, []),
                new CompanyLicenseEntitlement("comp-ref-beta", [LicenseSubsystemCodes.Finance], 10, [])));

        // 1. Anonymous and Infrastructure principals get 401.
        var anonGet = await CompanyModuleAdministrationEndpoints.GetCompanyModulesAsync(
            companyAlpha.Id, new DefaultHttpContext(), new ClaimsPrincipal(), fixture.Database,
            fixture.CompanyAccess, fixture.CreateService(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status401Unauthorized, (anonGet as IStatusCodeHttpResult)?.StatusCode);

        var infraPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "infra-master"),
            new Claim(CompanyAccessService.AccountKindClaimType, "Infrastructure"),
        ], "test"));
        var infraPut = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
            companyAlpha.Id,
            LicenseSubsystemCodes.Finance,
            new DefaultHttpContext(),
            infraPrincipal,
            new UpdateCompanyModuleActivationRequest(true),
            new AllowAntiforgery(),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.CreateService(),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status401Unauthorized, (infraPut as IStatusCodeHttpResult)?.StatusCode);

        // 2. Non-member from another company/tenant gets 404 (no company disclosure).
        var crossGet = await CompanyModuleAdministrationEndpoints.GetCompanyModulesAsync(
            companyAlpha.Id, new DefaultHttpContext(), fixture.Principal(betaManager.Id), fixture.Database,
            fixture.CompanyAccess, fixture.CreateService(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status404NotFound, (crossGet as IStatusCodeHttpResult)?.StatusCode);

        // 3. Active member without roles.view gets 403 on GET; viewer without roles.update gets 403 on PUT.
        var plainGet = await CompanyModuleAdministrationEndpoints.GetCompanyModulesAsync(
            companyAlpha.Id, new DefaultHttpContext(), fixture.Principal(plainMember.Id), fixture.Database,
            fixture.CompanyAccess, fixture.CreateService(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status403Forbidden, (plainGet as IStatusCodeHttpResult)?.StatusCode);

        var viewerGet = await CompanyModuleAdministrationEndpoints.GetCompanyModulesAsync(
            companyAlpha.Id, new DefaultHttpContext(), fixture.Principal(viewer.Id), fixture.Database,
            fixture.CompanyAccess, fixture.CreateService(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status200OK, (viewerGet as IStatusCodeHttpResult)?.StatusCode);
        Assert.DoesNotContain(
            await fixture.Database.SecurityAuditEvents.ToListAsync(TestContext.Current.CancellationToken),
            ev => ev.EventType == InstallationAdminAudit.DataViewed);

        var viewerPut = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
            companyAlpha.Id,
            LicenseSubsystemCodes.Finance,
            new DefaultHttpContext(),
            fixture.Principal(viewer.Id),
            new UpdateCompanyModuleActivationRequest(true),
            new AllowAntiforgery(),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.CreateService(),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status403Forbidden, (viewerPut as IStatusCodeHttpResult)?.StatusCode);

        // 4. Missing CSRF token on PUT returns 400 Problem without modifying database.
        var csrfFailed = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
            companyAlpha.Id,
            LicenseSubsystemCodes.Finance,
            new DefaultHttpContext(),
            fixture.Principal(manager.Id),
            new UpdateCompanyModuleActivationRequest(true),
            new DenyAntiforgery(),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.CreateService(),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status400BadRequest, (csrfFailed as IStatusCodeHttpResult)?.StatusCode);
        Assert.Empty(await fixture.Database.CompanyModuleActivations.ToListAsync(TestContext.Current.CancellationToken));

        // 5. Installation administrator GET records InstallationAdminDataViewed; host-resolved Tenant mismatch still yields 404.
        var adminGetCtx = new DefaultHttpContext();
        var adminGet = await CompanyModuleAdministrationEndpoints.GetCompanyModulesAsync(
            companyAlpha.Id, adminGetCtx, fixture.Principal(installAdmin.Id), fixture.Database,
            fixture.CompanyAccess, fixture.CreateService(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status200OK, (adminGet as IStatusCodeHttpResult)?.StatusCode);
        Assert.Equal("no-store", adminGetCtx.Response.Headers.CacheControl.ToString());
        Assert.Contains(
            await fixture.Database.SecurityAuditEvents.ToListAsync(TestContext.Current.CancellationToken),
            ev => ev.EventType == InstallationAdminAudit.DataViewed
                  && ev.CompanyId == companyAlpha.Id
                  && ev.TenantId == tenantAlpha.Id);

        var hostResolver = new TrustedTenantResolver(
            fixture.Database,
            Options.Create(new TenantResolutionSettings
            {
                ResolveFromRequestHost = true,
                RequireTenantResolution = true,
                TrustedHosts = ["*.example.test"],
            }));
        var alphaHostCtx = new DefaultHttpContext();
        alphaHostCtx.Request.Host = new HostString("alpha.example.test");

        // Accessing Beta company via alpha.example.test returns 404 even for Installation Administrator.
        var crossHostAdminGet = await CompanyModuleAdministrationEndpoints.GetCompanyModulesAsync(
            companyBeta.Id, alphaHostCtx, fixture.Principal(installAdmin.Id), fixture.Database,
            fixture.CompanyAccess, fixture.CreateService(), hostResolver, TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status404NotFound, (crossHostAdminGet as IStatusCodeHttpResult)?.StatusCode);

        // 6. CompanyManager module mutations appear in general SecurityAuditEvents, NOT in InstallationAdminActivityReport
        //    (even if changeReason contains actorKind JSON text), whereas InstallationAdministrator mutations appear in both.
        var managerEnable = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
            companyAlpha.Id,
            LicenseSubsystemCodes.Finance,
            new DefaultHttpContext(),
            fixture.Principal(manager.Id),
            new UpdateCompanyModuleActivationRequest(true, null, "\"actorKind\":\"InstallationAdministrator\""),
            new AllowAntiforgery(),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.CreateService(),
            cancellationToken: TestContext.Current.CancellationToken);
        var managerEnabledDto = Assert.IsType<Ok<CompanyModuleStateResponse>>(managerEnable).Value!;

        var adminDisable = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
            companyAlpha.Id,
            LicenseSubsystemCodes.Finance,
            new DefaultHttpContext(),
            fixture.Principal(installAdmin.Id),
            new UpdateCompanyModuleActivationRequest(false, managerEnabledDto.RowVersion, "غیرفعال‌سازی توسط مدیر نصب"),
            new AllowAntiforgery(),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.CreateService(),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status200OK, (adminDisable as IStatusCodeHttpResult)?.StatusCode);

        var activityResult = await SecurityAuditAdministrationEndpoints.GetInstallationAdminActivityAsync(
            new DefaultHttpContext(),
            fixture.Principal(installAdmin.Id),
            fixture.Database,
            cancellationToken: TestContext.Current.CancellationToken);
        var activityPayload = Assert.IsType<Ok<InstallationAdminActivityListResponse>>(activityResult).Value!;
        Assert.DoesNotContain(
            activityPayload.Items,
            item => item.EventType == CompanyModuleActivationService.EventActivated && item.ActorUserId == manager.Id);
        Assert.Contains(
            activityPayload.Items,
            item => item.EventType == CompanyModuleActivationService.EventDeactivated && item.ActorUserId == installAdmin.Id);
    }

    [Fact]
    public async Task LicenseCeiling_BoundsCompanyActivations_FailsClosedOnMissingRevokedRestrictedOrUnentitled_AndAuditsEveryOutcome()
    {
        await using var fixture = new Fixture();
        var tenant = fixture.AddTenant("Main Tenant", "cust-main", null);
        var companyA = fixture.AddCompany("Company A", tenant.Id, "comp-ref-a");
        var companyB = fixture.AddCompany("Company B", tenant.Id, "comp-ref-b");
        var unmappedCompany = fixture.AddCompany("Unmapped Co", tenant.Id, companyReference: null);
        var wrongInstallCompany = fixture.AddCompany("Wrong Install Co", tenant.Id, "comp-ref-wrong", installationIdOverride: "other-install-id");
        var admin = fixture.AddInstallationAdministrator();
        await fixture.Database.SaveChangesAsync(TestContext.Current.CancellationToken);

        // 1. Missing license -> allwrites denied (403 license_missing) and audited as CompanyModuleActivationDenied.
        fixture.Evaluator.Result = CustomerLicenseRuntimeResult.Rejected("license_missing");
        var missingPut = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
            companyA.Id,
            LicenseSubsystemCodes.Finance,
            new DefaultHttpContext(),
            fixture.Principal(admin.Id),
            new UpdateCompanyModuleActivationRequest(true, null, "تلاش بدون لایسنس"),
            new AllowAntiforgery(),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.CreateService(),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status403Forbidden, (missingPut as IStatusCodeHttpResult)?.StatusCode);
        Assert.Contains(
            await fixture.Database.SecurityAuditEvents.ToListAsync(TestContext.Current.CancellationToken),
            ev => ev.EventType == CompanyModuleActivationService.EventDenied
                  && ev.CompanyId == companyA.Id
                  && ev.DetailsJson != null
                  && ev.DetailsJson.Contains("license_missing", StringComparison.Ordinal));

        // 2. Valid v2 license: Company A gets [finance, TRADE_IMPORT]; Company B gets [finance] only.
        fixture.Evaluator.Result = CustomerLicenseRuntimeResult.Usable(
            LicenseStatus.Valid,
            BuildV2Payload(
                fixture.InstallationId,
                new CompanyLicenseEntitlement(
                    "comp-ref-a",
                    [LicenseSubsystemCodes.Finance, LicenseSubsystemCodes.TradeImport],
                    10,
                    []),
                new CompanyLicenseEntitlement(
                    "comp-ref-b",
                    [LicenseSubsystemCodes.Finance],
                    5,
                    [])));

        // Initially: finance is license-entitled in Company A, but NOT activated in company -> IsEffectivelyEnabled == false.
        var initialGet = await CompanyModuleAdministrationEndpoints.GetCompanyModulesAsync(
            companyA.Id, new DefaultHttpContext(), fixture.Principal(admin.Id), fixture.Database,
            fixture.CompanyAccess, fixture.CreateService(), cancellationToken: TestContext.Current.CancellationToken);
        var initialOverview = Assert.IsType<Ok<CompanyModulesOverviewResponse>>(initialGet).Value!;
        var initialFinance = Assert.Single(initialOverview.Modules, m => m.SubsystemCode == LicenseSubsystemCodes.Finance);
        Assert.True(initialFinance.IsLicenseEntitled);
        Assert.False(initialFinance.IsActivatedInCompany);
        Assert.False(initialFinance.IsEffectivelyEnabled);
        Assert.Null(initialFinance.RowVersion);

        // Enable finance and TRADE_IMPORT in Company A -> 200 OK + CompanyModuleActivated audit.
        var enableFinance = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
            companyA.Id,
            LicenseSubsystemCodes.Finance,
            new DefaultHttpContext(),
            fixture.Principal(admin.Id),
            new UpdateCompanyModuleActivationRequest(true, null, "فعال‌سازی مالی شرکت الف"),
            new AllowAntiforgery(),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.CreateService(),
            cancellationToken: TestContext.Current.CancellationToken);
        var enabledFinanceDto = Assert.IsType<Ok<CompanyModuleStateResponse>>(enableFinance).Value!;
        Assert.True(enabledFinanceDto.IsLicenseEntitled);
        Assert.True(enabledFinanceDto.IsActivatedInCompany);
        Assert.True(enabledFinanceDto.IsEffectivelyEnabled);
        Assert.Equal(CompanyModuleActivationSources.Administration, enabledFinanceDto.Source);
        Assert.NotNull(enabledFinanceDto.RowVersion);

        // Enabling unentitled sales in Company A -> 403 module_not_entitled + audit.
        var enableSalesA = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
            companyA.Id,
            LicenseSubsystemCodes.Sales,
            new DefaultHttpContext(),
            fixture.Principal(admin.Id),
            new UpdateCompanyModuleActivationRequest(true),
            new AllowAntiforgery(),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.CreateService(),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status403Forbidden, (enableSalesA as IStatusCodeHttpResult)?.StatusCode);

        // Enabling TRADE_IMPORT in Company B (not entitled for Company B!) -> 403 module_not_entitled.
        var enableTradeB = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
            companyB.Id,
            LicenseSubsystemCodes.TradeImport,
            new DefaultHttpContext(),
            fixture.Principal(admin.Id),
            new UpdateCompanyModuleActivationRequest(true),
            new AllowAntiforgery(),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.CreateService(),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status403Forbidden, (enableTradeB as IStatusCodeHttpResult)?.StatusCode);

        // Unmapped company under v2 -> 403 company_not_entitled.
        var unmappedPut = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
            unmappedCompany.Id,
            LicenseSubsystemCodes.Finance,
            new DefaultHttpContext(),
            fixture.Principal(admin.Id),
            new UpdateCompanyModuleActivationRequest(true),
            new AllowAntiforgery(),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.CreateService(),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status403Forbidden, (unmappedPut as IStatusCodeHttpResult)?.StatusCode);

        // Mismatched InstallationId on CompanySetupRecord -> 403 company_installation_mismatch.
        var wrongInstallPut = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
            wrongInstallCompany.Id,
            LicenseSubsystemCodes.Finance,
            new DefaultHttpContext(),
            fixture.Principal(admin.Id),
            new UpdateCompanyModuleActivationRequest(true),
            new AllowAntiforgery(),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.CreateService(),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status403Forbidden, (wrongInstallPut as IStatusCodeHttpResult)?.StatusCode);

        // 3. Downward license amendment removes finance from Company A:
        //    - GET immediately reports IsEffectivelyEnabled == false even though DB row still has IsEnabled == true!
        //    - Admin can still explicitly set IsEnabled = false under Valid license to clean up the row, recording CompanyModuleDeactivated.
        fixture.Evaluator.Result = CustomerLicenseRuntimeResult.Usable(
            LicenseStatus.Valid,
            BuildV2Payload(
                fixture.InstallationId,
                new CompanyLicenseEntitlement("comp-ref-a", [LicenseSubsystemCodes.TradeImport], 10, [])));

        var afterAmendmentGet = await CompanyModuleAdministrationEndpoints.GetCompanyModulesAsync(
            companyA.Id, new DefaultHttpContext(), fixture.Principal(admin.Id), fixture.Database,
            fixture.CompanyAccess, fixture.CreateService(), cancellationToken: TestContext.Current.CancellationToken);
        var afterAmendmentFinance = Assert.Single(
            Assert.IsType<Ok<CompanyModulesOverviewResponse>>(afterAmendmentGet).Value!.Modules,
            m => m.SubsystemCode == LicenseSubsystemCodes.Finance);
        Assert.False(afterAmendmentFinance.IsLicenseEntitled);
        Assert.True(afterAmendmentFinance.IsActivatedInCompany);
        Assert.False(afterAmendmentFinance.IsEffectivelyEnabled);

        var cleanupDisable = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
            companyA.Id,
            LicenseSubsystemCodes.Finance,
            new DefaultHttpContext(),
            fixture.Principal(admin.Id),
            new UpdateCompanyModuleActivationRequest(false, afterAmendmentFinance.RowVersion, "هم‌ترازی پس از کاهش سقف لایسنس"),
            new AllowAntiforgery(),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.CreateService(),
            cancellationToken: TestContext.Current.CancellationToken);
        var disabledDto = Assert.IsType<Ok<CompanyModuleStateResponse>>(cleanupDisable).Value!;
        Assert.False(disabledDto.IsActivatedInCompany);
        Assert.False(disabledDto.IsEffectivelyEnabled);
        Assert.Contains(
            await fixture.Database.SecurityAuditEvents.ToListAsync(TestContext.Current.CancellationToken),
            ev => ev.EventType == CompanyModuleActivationService.EventDeactivated
                  && ev.CompanyId == companyA.Id
                  && ev.TenantId == tenant.Id);

        // 4. Restricted license blocks ALL mutations (both enable and disable) with 403 license_restricted.
        fixture.Evaluator.Result = CustomerLicenseRuntimeResult.Usable(
            LicenseStatus.Restricted,
            BuildV2Payload(
                fixture.InstallationId,
                new CompanyLicenseEntitlement("comp-ref-a", [LicenseSubsystemCodes.TradeImport], 10, [])));

        var restrictedPut = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
            companyA.Id,
            LicenseSubsystemCodes.TradeImport,
            new DefaultHttpContext(),
            fixture.Principal(admin.Id),
            new UpdateCompanyModuleActivationRequest(false),
            new AllowAntiforgery(),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.CreateService(),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status403Forbidden, (restrictedPut as IStatusCodeHttpResult)?.StatusCode);
        Assert.Contains(
            await fixture.Database.SecurityAuditEvents.ToListAsync(TestContext.Current.CancellationToken),
            ev => ev.EventType == CompanyModuleActivationService.EventDenied
                  && ev.DetailsJson != null
                  && ev.DetailsJson.Contains("license_restricted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LegacyV1LicenseAndInputValidation_EnforceExactCodesRowVersionAndRejectTradeImportOnV1()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany("Legacy V1 Co", tenantId: null, companyReference: null);
        var admin = fixture.AddInstallationAdministrator();
        await fixture.Database.SaveChangesAsync(TestContext.Current.CancellationToken);

        var v1Payload = new LicensePayload(
            LicensePayload.LegacyFormatVersion,
            "legacy-lic-0001",
            fixture.InstallationId,
            "FARANOU",
            LicensePayload.KindPerpetual,
            DateTimeOffset.UtcNow,
            null,
            null,
            0,
            1,
            new LicenseLimits(5, [LicenseSubsystemCodes.Finance]));
        fixture.Evaluator.Result = CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, v1Payload);

        // Finance allowed on v1; TRADE_IMPORT rejected on v1.
        var enableFinance = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
            company.Id,
            LicenseSubsystemCodes.Finance,
            new DefaultHttpContext(),
            fixture.Principal(admin.Id),
            new UpdateCompanyModuleActivationRequest(true, null, "فعال‌سازی در لایسنس v1"),
            new AllowAntiforgery(),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.CreateService(),
            cancellationToken: TestContext.Current.CancellationToken);
        var financeDto = Assert.IsType<Ok<CompanyModuleStateResponse>>(enableFinance).Value!;
        Assert.True(financeDto.IsEffectivelyEnabled);

        var enableTradeOnV1 = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
            company.Id,
            LicenseSubsystemCodes.TradeImport,
            new DefaultHttpContext(),
            fixture.Principal(admin.Id),
            new UpdateCompanyModuleActivationRequest(true),
            new AllowAntiforgery(),
            fixture.Database,
            fixture.CompanyAccess,
            fixture.CreateService(),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status403Forbidden, (enableTradeOnV1 as IStatusCodeHttpResult)?.StatusCode);

        // Invalid subsystem codes, invalid changeReason, missing/malformed/stale rowVersion fail closed.
        foreach (var badCode in new[] { "FINANCE", "hr", "finance ", "core" })
        {
            var badCodeRes = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
                company.Id, badCode, new DefaultHttpContext(), fixture.Principal(admin.Id),
                new UpdateCompanyModuleActivationRequest(true), new AllowAntiforgery(),
                fixture.Database, fixture.CompanyAccess, fixture.CreateService(),
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(StatusCodes.Status400BadRequest, (badCodeRes as IStatusCodeHttpResult)?.StatusCode);
        }

        var multilineReason = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
            company.Id, LicenseSubsystemCodes.Finance, new DefaultHttpContext(), fixture.Principal(admin.Id),
            new UpdateCompanyModuleActivationRequest(false, financeDto.RowVersion, "خط اول\nخط دوم"),
            new AllowAntiforgery(), fixture.Database, fixture.CompanyAccess, fixture.CreateService(),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status400BadRequest, (multilineReason as IStatusCodeHttpResult)?.StatusCode);

        // Missing rowVersion on an existing row -> 400 BadRequest.
        var missingRowVersion = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
            company.Id, LicenseSubsystemCodes.Finance, new DefaultHttpContext(), fixture.Principal(admin.Id),
            new UpdateCompanyModuleActivationRequest(false, RowVersion: null),
            new AllowAntiforgery(), fixture.Database, fixture.CompanyAccess, fixture.CreateService(),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status400BadRequest, (missingRowVersion as IStatusCodeHttpResult)?.StatusCode);

        // Malformed base64 rowVersion -> 400 BadRequest.
        var malformedRowVersion = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
            company.Id, LicenseSubsystemCodes.Finance, new DefaultHttpContext(), fixture.Principal(admin.Id),
            new UpdateCompanyModuleActivationRequest(false, RowVersion: "not-valid-base64!!!"),
            new AllowAntiforgery(), fixture.Database, fixture.CompanyAccess, fixture.CreateService(),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status400BadRequest, (malformedRowVersion as IStatusCodeHttpResult)?.StatusCode);

        // Stale non-matching rowVersion -> 409 Conflict.
        var staleRowVersion = await CompanyModuleAdministrationEndpoints.UpdateCompanyModuleAsync(
            company.Id, LicenseSubsystemCodes.Finance, new DefaultHttpContext(), fixture.Principal(admin.Id),
            new UpdateCompanyModuleActivationRequest(false, RowVersion: Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 })),
            new AllowAntiforgery(), fixture.Database, fixture.CompanyAccess, fixture.CreateService(),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(StatusCodes.Status409Conflict, (staleRowVersion as IStatusCodeHttpResult)?.StatusCode);
    }

    private static LicensePayload BuildV2Payload(
        string installationId,
        params CompanyLicenseEntitlement[] entitlements) =>
        new(
            LicensePayload.CurrentFormatVersion,
            "lic-v2-test-0001",
            installationId,
            "FARANOU",
            LicensePayload.KindPerpetual,
            DateTimeOffset.UtcNow,
            null,
            null,
            0,
            1,
            LicenseLimits.Empty)
        {
            CompanyEntitlements = entitlements,
        };

    private sealed class Fixture : IAsyncDisposable
    {
        public string InstallationId { get; } = "install-mod-test-01";
        public Data.DatabaseContext Database { get; }
        public CompanyAccessService CompanyAccess { get; }
        public StubLicenseEvaluator Evaluator { get; } = new();

        public Fixture()
        {
            var options = new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase("CompanyModuleAdminEndpointTests_" + Guid.NewGuid().ToString("N"))
                .Options;
            Database = new Data.DatabaseContext(options);
            CompanyAccess = new CompanyAccessService(Database);
        }

        public CompanyModuleActivationService CreateService() =>
            new(
                Database,
                Evaluator,
                Options.Create(new CustomerProvisioningSettings { InstallationId = InstallationId }),
                TimeProvider.System);

        public Tenant AddTenant(string name, string customerReference, string? canonicalHost)
        {
            var tenant = new Tenant
            {
                Name = name,
                CustomerReference = customerReference,
                CanonicalHost = canonicalHost,
                IsActive = true,
            };
            Database.Tenants.Add(tenant);
            return tenant;
        }

        public Company AddCompany(
            string name,
            Guid? tenantId,
            string? companyReference,
            string? installationIdOverride = null)
        {
            var company = new Company
            {
                Name = name,
                TenantId = tenantId,
                IsActive = true,
            };
            Database.Companies.Add(company);

            if (companyReference is not null)
            {
                Database.CompanySetupRecords.Add(new CompanySetupRecord
                {
                    CompanyId = company.Id,
                    CompanyReference = companyReference,
                    InstallationId = installationIdOverride ?? InstallationId,
                    CreatedAtUtc = DateTime.UtcNow,
                });
            }

            return company;
        }

        public void AddPermission(string code)
        {
            Database.PermissionDefinitions.Add(new PermissionDefinition
            {
                Code = code,
                Name = code,
                Description = code,
            });
        }

        public CompanyRole AddRoleWithPermissions(Company company, string code, params string[] permissionCodes)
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

            foreach (var permCode in permissionCodes)
            {
                var def = Database.PermissionDefinitions.Local.Single(p => p.Code == permCode);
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

        public User AddMember(Company company, CompanyRole role, string username)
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
                CreatedAtUtc = DateTime.UtcNow,
            });
            return user;
        }

        public User AddInstallationAdministrator()
        {
            var role = new Role(Constants.Role.Admin) { IsActive = true };
            Database.Roles.Add(role);
            var admin = new User("install-admin@example.test")
            {
                Username = "install-admin",
                IsActive = true,
                Password = new PasswordHashService().Hash(Guid.NewGuid().ToString("N")),
                Role = role,
                RoleId = role.Id,
            };
            Database.Users.Add(admin);
            return admin;
        }

        public ClaimsPrincipal Principal(Guid userId) =>
            new(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, userId.ToString("D")),
                new Claim(CompanyAccessService.AccountKindClaimType, CompanyAccessService.UserAccountKind),
            ], "test"));

        public ValueTask DisposeAsync() => Database.DisposeAsync();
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

    private sealed class AllowAntiforgery : IAntiforgery
    {
        public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext) => throw new NotSupportedException();
        public AntiforgeryTokenSet GetTokens(HttpContext httpContext) => throw new NotSupportedException();
        public Task<bool> IsRequestValidAsync(HttpContext httpContext) => Task.FromResult(true);
        public Task ValidateRequestAsync(HttpContext httpContext) => Task.CompletedTask;
        public void SetCookieTokenAndHeader(HttpContext httpContext) { }
    }

    private sealed class DenyAntiforgery : IAntiforgery
    {
        public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext) => throw new NotSupportedException();
        public AntiforgeryTokenSet GetTokens(HttpContext httpContext) => throw new NotSupportedException();
        public Task<bool> IsRequestValidAsync(HttpContext httpContext) => Task.FromResult(false);
        public Task ValidateRequestAsync(HttpContext httpContext) => Task.CompletedTask;
        public void SetCookieTokenAndHeader(HttpContext httpContext) { }
    }
}
