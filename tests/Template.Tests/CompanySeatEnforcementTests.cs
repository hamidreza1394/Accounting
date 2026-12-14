using System.Security.Claims;
using Faranou.Licensing.Contracts;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests;

/// <summary>
/// D-059 §2/§5: the signed per-company MaxUsers entitlement is enforced server-side with a
/// block-new policy. Existing members are never deactivated when the cap is lowered; only new
/// or reactivated memberships are refused until usage is back under the cap.
/// </summary>
public sealed class CompanySeatEnforcementTests
{
    private const string InstallationId = "installation-0001";
    private const string CompanyReference = "company-ref-0001";

    [Fact]
    public async Task DisabledEnforcement_BypassesWithoutReadingLicenseState()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        var service = fixture.CreateService(enabled: false, payload: Payload(maxUsers: 1));

        var decision = await service.EvaluateAsync(company.Id);

        Assert.True(decision.Allowed);
        Assert.False(decision.Enforced);
        Assert.Null(decision.DenyCode);
    }

    [Fact]
    public void PayloadFixture_IsStructurallyValid()
    {
        // The stub returns the payload as already validated, so the fixture itself must satisfy the
        // real validator: no installation-wide subsystems in v2, non-null company features, MaxUsers >= 1.
        Assert.Empty(StructuralValidation.ValidatePayload(Payload(maxUsers: 1)));
        Assert.Empty(StructuralValidation.ValidatePayload(Payload(maxUsers: 1, withEntitlements: false)));
    }

    [Fact]
    public async Task UnderCap_AllowsNewSeat()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        fixture.AddMember(company, "member-1");
        fixture.AddMapping(company);
        await fixture.Database.SaveChangesAsync();
        var service = fixture.CreateService(enabled: true, payload: Payload(maxUsers: 2));

        var decision = await service.EvaluateAsync(company.Id);

        Assert.True(decision.Allowed, decision.DenyCode);
        Assert.True(decision.Enforced);
        Assert.Equal(2, decision.MaxUsers);
        Assert.Equal(1, decision.ActiveUsers);
    }

    [Fact]
    public async Task AtCap_DeniesNewSeatWithCapacityCode()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        fixture.AddMember(company, "member-1");
        fixture.AddMapping(company);
        await fixture.Database.SaveChangesAsync();
        var service = fixture.CreateService(enabled: true, payload: Payload(maxUsers: 1));

        var decision = await service.EvaluateAsync(company.Id);

        Assert.False(decision.Allowed);
        Assert.Equal(Infrastructure.Licensing.CompanySeatEnforcementService.DenyCapacityExceeded, decision.DenyCode);
        Assert.Equal(1, decision.MaxUsers);
        Assert.Equal(1, decision.ActiveUsers);
    }

    [Fact]
    public async Task SystemicAccounts_DoNotConsumeSeats()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        fixture.AddMember(company, "service-account", systemic: true);
        fixture.AddMapping(company);
        await fixture.Database.SaveChangesAsync();
        var service = fixture.CreateService(enabled: true, payload: Payload(maxUsers: 1));

        var decision = await service.EvaluateAsync(company.Id);

        Assert.True(decision.Allowed, decision.DenyCode);
        Assert.Equal(0, decision.ActiveUsers);
    }

    [Fact]
    public async Task InactiveMembership_DoesNotConsumeSeat()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        fixture.AddMember(company, "member-1", membershipActive: false);
        fixture.AddMapping(company);
        await fixture.Database.SaveChangesAsync();
        var service = fixture.CreateService(enabled: true, payload: Payload(maxUsers: 1));

        var decision = await service.EvaluateAsync(company.Id);

        Assert.True(decision.Allowed, decision.DenyCode);
        Assert.Equal(0, decision.ActiveUsers);
    }

    [Fact]
    public async Task LoweredCap_BlocksNewSeatsWithoutTouchingExistingMembers()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        var first = fixture.AddMember(company, "member-1");
        var second = fixture.AddMember(company, "member-2");
        fixture.AddMapping(company);
        await fixture.Database.SaveChangesAsync();
        // The cap was lowered from 2 to 1 after both memberships already existed.
        var service = fixture.CreateService(enabled: true, payload: Payload(maxUsers: 1));

        var decision = await service.EvaluateAsync(company.Id);

        Assert.False(decision.Allowed);
        Assert.Equal(Infrastructure.Licensing.CompanySeatEnforcementService.DenyCapacityExceeded, decision.DenyCode);
        Assert.Equal(1, decision.MaxUsers);
        Assert.Equal(2, decision.ActiveUsers);
        var memberships = await fixture.Database.UserCompanyMemberships.AsNoTracking()
            .Where(item => item.CompanyId == company.Id)
            .ToListAsync();
        Assert.Equal(2, memberships.Count);
        Assert.All(memberships, item => Assert.True(item.IsActive));
        Assert.Contains(memberships, item => item.Id == first.Id);
        Assert.Contains(memberships, item => item.Id == second.Id);
    }

    [Theory]
    [InlineData(Infrastructure.Licensing.LicenseRuntimeState.Restricted)]
    [InlineData(Infrastructure.Licensing.LicenseRuntimeState.Unlicensed)]
    [InlineData(Infrastructure.Licensing.LicenseRuntimeState.Invalid)]
    public async Task NonActiveLicenseState_DeniesNewSeat(Infrastructure.Licensing.LicenseRuntimeState state)
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        fixture.AddMapping(company);
        await fixture.Database.SaveChangesAsync();
        var service = fixture.CreateService(enabled: true, payload: Payload(maxUsers: 10), state: state);

        var decision = await service.EvaluateAsync(company.Id);

        Assert.False(decision.Allowed);
        Assert.Equal(Infrastructure.Licensing.CompanySeatEnforcementService.DenyLicenseNotActive, decision.DenyCode);
    }

    [Fact]
    public async Task CompanyWithoutSignedMapping_IsDeniedFailClosed()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        await fixture.Database.SaveChangesAsync();
        var service = fixture.CreateService(enabled: true, payload: Payload(maxUsers: 10));

        var decision = await service.EvaluateAsync(company.Id);

        Assert.False(decision.Allowed);
        Assert.Equal(Infrastructure.Licensing.CompanySeatEnforcementService.DenyCompanyNotProvisioned, decision.DenyCode);
    }

    [Fact]
    public async Task MappingOfAnotherInstallation_IsDeniedFailClosed()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        fixture.AddMapping(company, installationId: "installation-other");
        await fixture.Database.SaveChangesAsync();
        var service = fixture.CreateService(enabled: true, payload: Payload(maxUsers: 10));

        var decision = await service.EvaluateAsync(company.Id);

        Assert.False(decision.Allowed);
        Assert.Equal(Infrastructure.Licensing.CompanySeatEnforcementService.DenyCompanyNotProvisioned, decision.DenyCode);
    }

    [Fact]
    public async Task PayloadWithoutCompanyEntitlements_IsDeniedFailClosed()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        fixture.AddMapping(company);
        await fixture.Database.SaveChangesAsync();
        var service = fixture.CreateService(enabled: true, payload: Payload(maxUsers: 10, withEntitlements: false));

        var decision = await service.EvaluateAsync(company.Id);

        Assert.False(decision.Allowed);
        Assert.Equal(Infrastructure.Licensing.CompanySeatEnforcementService.DenyEntitlementMissing, decision.DenyCode);
    }

    [Fact]
    public async Task Reservation_AgreesWithEvaluation_AndCanBeCommitted()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        fixture.AddMember(company, "member-1");
        fixture.AddMapping(company);
        await fixture.Database.SaveChangesAsync();
        var service = fixture.CreateService(enabled: true, payload: Payload(maxUsers: 2));

        await using var reservation = await service.ReserveAsync(company.Id);
        Assert.True(reservation.Decision.Allowed, reservation.Decision.DenyCode);
        await reservation.CommitAsync(default);
    }

    [Fact]
    public async Task ProvisionEndpoint_DeniesNewUserWhenSeatCapIsReached()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        var admin = fixture.AddInstallationAdmin();
        fixture.AddMember(company, "member-1");
        fixture.AddMapping(company);
        await fixture.Database.SaveChangesAsync();

        var context = fixture.HttpContextWithSeatEnforcement(Payload(maxUsers: 1));
        var result = await Server.Api.CompanyUserProvisioningEndpoints.CreateUserForCompanyAsync(
            company.Id, context, Principal(admin.Id), fixture.NewCreateRequest("new.member"),
            new AllowAntiforgery(), fixture.Database, new Infrastructure.Security.PasswordHashService(),
            new Infrastructure.Tenancy.CompanyAccessService(fixture.Database), TimeProvider.System, default);

        Assert.Equal(StatusCodes.Status409Conflict, (result as IStatusCodeHttpResult)?.StatusCode);
        Assert.False(await fixture.Database.Users.AnyAsync(user => user.Username == "new.member"));
        Assert.Equal(1, await fixture.Database.UserCompanyMemberships.CountAsync(item => item.CompanyId == company.Id));
    }

    [Fact]
    public async Task ProvisionEndpoint_AllowsNewUserUnderSeatCap()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        var admin = fixture.AddInstallationAdmin();
        fixture.AddMember(company, "member-1");
        fixture.AddMapping(company);
        await fixture.Database.SaveChangesAsync();

        var context = fixture.HttpContextWithSeatEnforcement(Payload(maxUsers: 2));
        var result = await Server.Api.CompanyUserProvisioningEndpoints.CreateUserForCompanyAsync(
            company.Id, context, Principal(admin.Id), fixture.NewCreateRequest("new.member"),
            new AllowAntiforgery(), fixture.Database, new Infrastructure.Security.PasswordHashService(),
            new Infrastructure.Tenancy.CompanyAccessService(fixture.Database), TimeProvider.System, default);

        var created = Assert.IsType<Created<Server.Api.CompanyUserProvisionedResponse>>(result);
        Assert.True(created.Value!.UserCreated);
        Assert.Equal(2, await fixture.Database.UserCompanyMemberships.CountAsync(item => item.CompanyId == company.Id));
    }

    [Fact]
    public async Task ProvisionEndpoint_FailsClosedWhenEnforcementIsEnabledButServiceIsMissing()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        var admin = fixture.AddInstallationAdmin();
        await fixture.Database.SaveChangesAsync();

        var services = new ServiceCollection();
        services.AddSingleton<IOptions<Infrastructure.Licensing.CompanySeatEnforcementOptions>>(
            Options.Create(new Infrastructure.Licensing.CompanySeatEnforcementOptions { Enabled = true }));
        var context = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };

        var result = await Server.Api.CompanyUserProvisioningEndpoints.CreateUserForCompanyAsync(
            company.Id, context, Principal(admin.Id), fixture.NewCreateRequest("new.member"),
            new AllowAntiforgery(), fixture.Database, new Infrastructure.Security.PasswordHashService(),
            new Infrastructure.Tenancy.CompanyAccessService(fixture.Database), TimeProvider.System, default);

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, (result as IStatusCodeHttpResult)?.StatusCode);
        Assert.False(await fixture.Database.Users.AnyAsync(user => user.Username == "new.member"));
    }

    [Fact]
    public async Task ProvisioningReservation_AllowsTheFirstSeatOfAnEntitledCompany()
    {
        await using var fixture = new Fixture();
        // The signed mapping is created by the very transaction that reserves the seat, so the
        // package's own (already verified) reference and installation binding are supplied.
        var company = fixture.AddCompany();
        var service = fixture.CreateService(enabled: true, payload: Payload(maxUsers: 2));

        await using var reservation = await service.ReserveForProvisioningAsync(
            company.Id, CompanyReference, InstallationId);

        Assert.True(reservation.Decision.Allowed, reservation.Decision.DenyCode);
        Assert.True(reservation.Decision.Enforced);
        Assert.Equal(2, reservation.Decision.MaxUsers);
        Assert.Equal(0, reservation.Decision.ActiveUsers);
    }

    [Fact]
    public async Task ProvisioningReservation_BypassesWhenEnforcementIsDisabled()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        var service = fixture.CreateService(enabled: false, payload: Payload(maxUsers: 1));

        await using var reservation = await service.ReserveForProvisioningAsync(
            company.Id, CompanyReference, InstallationId);

        Assert.True(reservation.Decision.Allowed);
        Assert.False(reservation.Decision.Enforced);
        Assert.Null(reservation.Decision.DenyCode);
    }

    [Fact]
    public async Task ProvisioningReservation_DeniesAPackageWithoutCompanyReference()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        var service = fixture.CreateService(enabled: true, payload: Payload(maxUsers: 10));

        await using var reservation = await service.ReserveForProvisioningAsync(
            company.Id, null, InstallationId);

        Assert.False(reservation.Decision.Allowed);
        Assert.Equal(Infrastructure.Licensing.CompanySeatEnforcementService.DenyCompanyNotProvisioned, reservation.Decision.DenyCode);
    }

    [Fact]
    public async Task ProvisioningReservation_DeniesAnEmptyCompanyId()
    {
        await using var fixture = new Fixture();
        var service = fixture.CreateService(enabled: true, payload: Payload(maxUsers: 10));

        await using var reservation = await service.ReserveForProvisioningAsync(
            Guid.Empty, CompanyReference, InstallationId);

        Assert.False(reservation.Decision.Allowed);
        Assert.Equal(Infrastructure.Licensing.CompanySeatEnforcementService.DenyCompanyNotProvisioned, reservation.Decision.DenyCode);
    }

    [Fact]
    public async Task ProvisioningReservation_DeniesAPackageBoundToAnotherInstallation()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        var service = fixture.CreateService(enabled: true, payload: Payload(maxUsers: 10));

        await using var reservation = await service.ReserveForProvisioningAsync(
            company.Id, CompanyReference, "installation-other");

        Assert.False(reservation.Decision.Allowed);
        Assert.Equal(Infrastructure.Licensing.CompanySeatEnforcementService.DenyCompanyNotProvisioned, reservation.Decision.DenyCode);
    }

    [Fact]
    public async Task ProvisioningReservation_DeniesAReferenceWithoutEntitlement()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        var service = fixture.CreateService(enabled: true, payload: Payload(maxUsers: 10));

        await using var reservation = await service.ReserveForProvisioningAsync(
            company.Id, "company-ref-not-entitled", InstallationId);

        Assert.False(reservation.Decision.Allowed);
        Assert.Equal(Infrastructure.Licensing.CompanySeatEnforcementService.DenyEntitlementMissing, reservation.Decision.DenyCode);
    }

    [Theory]
    [InlineData(Infrastructure.Licensing.LicenseRuntimeState.Restricted)]
    [InlineData(Infrastructure.Licensing.LicenseRuntimeState.Unlicensed)]
    [InlineData(Infrastructure.Licensing.LicenseRuntimeState.Invalid)]
    public async Task ProvisioningReservation_DeniesWhenTheLicenseIsNotActive(
        Infrastructure.Licensing.LicenseRuntimeState state)
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        var service = fixture.CreateService(enabled: true, payload: Payload(maxUsers: 10), state: state);

        await using var reservation = await service.ReserveForProvisioningAsync(
            company.Id, CompanyReference, InstallationId);

        Assert.False(reservation.Decision.Allowed);
        Assert.Equal(Infrastructure.Licensing.CompanySeatEnforcementService.DenyLicenseNotActive, reservation.Decision.DenyCode);
    }

    [Fact]
    public async Task ProvisioningReservation_CountsExistingSeatsAndDeniesTheLastOneTaken()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        fixture.AddMember(company, "member-1");
        await fixture.Database.SaveChangesAsync();
        var service = fixture.CreateService(enabled: true, payload: Payload(maxUsers: 1));

        await using var reservation = await service.ReserveForProvisioningAsync(
            company.Id, CompanyReference, InstallationId);

        Assert.False(reservation.Decision.Allowed);
        Assert.Equal(Infrastructure.Licensing.CompanySeatEnforcementService.DenyCapacityExceeded, reservation.Decision.DenyCode);
        Assert.Equal(1, reservation.Decision.ActiveUsers);
    }

    [Fact]
    public async Task ProvisioningReservation_NeverTrustsAPersistedMappingOverTheSignedPackage()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany();
        // A persisted mapping for the entitled reference must not make an unentitled package
        // reference pass: the decision uses the values of the verified package only.
        fixture.AddMapping(company);
        await fixture.Database.SaveChangesAsync();
        var service = fixture.CreateService(enabled: true, payload: Payload(maxUsers: 10));

        await using var reservation = await service.ReserveForProvisioningAsync(
            company.Id, "company-ref-not-entitled", InstallationId);

        Assert.False(reservation.Decision.Allowed);
        Assert.Equal(Infrastructure.Licensing.CompanySeatEnforcementService.DenyEntitlementMissing, reservation.Decision.DenyCode);
    }

    private static LicensePayload Payload(
        int maxUsers,
        bool withEntitlements = true,
        string installationId = InstallationId) => new(
        LicensePayload.CurrentFormatVersion,
        "license-0001",
        installationId,
        "faranou",
        LicensePayload.KindPerpetual,
        DateTimeOffset.UtcNow.AddDays(-1),
        null,
        null,
        LicensePayload.DefaultGraceDays,
        1,
        new LicenseLimits(5, Array.Empty<string>()))
    {
        CompanyEntitlements = withEntitlements
            ? new CompanyLicenseEntitlement?[]
            {
                // Payload v2 carries no installation-wide subsystems and always a non-null feature list.
                new(CompanyReference, new[] { LicenseSubsystemCodes.Finance }, maxUsers,
                    Array.Empty<LicenseFeatureEntitlement?>()),
            }
            : Array.Empty<CompanyLicenseEntitlement?>(),
    };

    private static ClaimsPrincipal Principal(Guid userId) => new(new ClaimsIdentity(
    [
        new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
        new Claim("AccountKind", "User"),
    ], "test"));

    private sealed class AllowAntiforgery : IAntiforgery
    {
        public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext) => throw new NotSupportedException();
        public AntiforgeryTokenSet GetTokens(HttpContext httpContext) => throw new NotSupportedException();
        public Task<bool> IsRequestValidAsync(HttpContext httpContext) => Task.FromResult(true);
        public Task ValidateRequestAsync(HttpContext httpContext) => Task.CompletedTask;
        public void SetCookieTokenAndHeader(HttpContext httpContext) { }
    }

    private sealed class StubLicenseState(Infrastructure.Licensing.LicenseRuntimeStateSnapshot snapshot)
        : Infrastructure.Licensing.ILicenseRuntimeStateService
    {
        public Task<Infrastructure.Licensing.LicenseRuntimeStateSnapshot> ResolveAsync(
            CancellationToken cancellationToken = default) => Task.FromResult(snapshot);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public Fixture()
        {
            Database = new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options);
        }

        public Data.DatabaseContext Database { get; }

        public Domain.Company AddCompany()
        {
            var company = new Domain.Company { Name = "شرکت آزمون", IsActive = true };
            Database.Add(company);
            return company;
        }

        public Domain.User AddInstallationAdmin()
        {
            var role = new Domain.Role(Constants.Role.Admin) { IsActive = true };
            var admin = new Domain.User("admin@example.test")
            {
                Username = "admin",
                IsActive = true,
                Role = role,
                Password = "private-password",
            };
            Database.AddRange(role, admin);
            return admin;
        }

        public Domain.UserCompanyMembership AddMember(
            Domain.Company company,
            string username,
            bool systemic = false,
            bool membershipActive = true)
        {
            var user = new Domain.User($"{username}@example.test")
            {
                Username = username,
                IsActive = true,
                IsSystemic = systemic,
                Password = "private-password",
            };
            Database.Add(user);
            var membership = new Domain.UserCompanyMembership
            {
                UserId = user.Id,
                CompanyId = company.Id,
                Company = company,
                IsActive = membershipActive,
            };
            Database.UserCompanyMemberships.Add(membership);
            return membership;
        }

        public void AddMapping(Domain.Company company, string installationId = InstallationId) =>
            Database.CompanySetupRecords.Add(new Domain.CompanySetupRecord
            {
                CompanyId = company.Id,
                CompanyReference = CompanyReference,
                InstallationId = installationId,
                CreatedAtUtc = DateTime.UtcNow,
            });

        public Server.Api.CreateUserRequest NewCreateRequest(string username) => new(
            username, "کاربر", "شرکت", $"{username}@example.test", null,
            "A-Long-Unique-Phrase-1406!", "A-Long-Unique-Phrase-1406!", true);

        public Infrastructure.Licensing.ICompanySeatEnforcementService CreateService(
            bool enabled,
            LicensePayload? payload,
            Infrastructure.Licensing.LicenseRuntimeState state =
                Infrastructure.Licensing.LicenseRuntimeState.Active) =>
            new Infrastructure.Licensing.CompanySeatEnforcementService(
                Database,
                new StubLicenseState(new Infrastructure.Licensing.LicenseRuntimeStateSnapshot(
                    state,
                    Infrastructure.Licensing.LicenseDeploymentModes.Dedicated,
                    LicenseStatus.Valid,
                    null,
                    payload,
                    DateTimeOffset.UtcNow)),
                Options.Create(new Infrastructure.Licensing.CompanySeatEnforcementOptions { Enabled = enabled }));

        public DefaultHttpContext HttpContextWithSeatEnforcement(LicensePayload payload)
        {
            var services = new ServiceCollection();
            var options = new Infrastructure.Licensing.CompanySeatEnforcementOptions { Enabled = true };
            services.AddSingleton<IOptions<Infrastructure.Licensing.CompanySeatEnforcementOptions>>(
                Options.Create(options));
            services.AddScoped<Infrastructure.Licensing.ICompanySeatEnforcementService>(_ =>
                new Infrastructure.Licensing.CompanySeatEnforcementService(
                    Database,
                    new StubLicenseState(new Infrastructure.Licensing.LicenseRuntimeStateSnapshot(
                        Infrastructure.Licensing.LicenseRuntimeState.Active,
                        Infrastructure.Licensing.LicenseDeploymentModes.Dedicated,
                        LicenseStatus.Valid,
                        null,
                        payload,
                        DateTimeOffset.UtcNow)),
                    Options.Create(options)));
            return new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        }

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }
}
