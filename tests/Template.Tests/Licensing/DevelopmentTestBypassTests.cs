using System.Security.Claims;
using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using CompanySeatService = Infrastructure.Licensing.CompanySeatEnforcementService;

namespace Template.Tests.Licensing;

/// <summary>
/// D-169 regression suite for the temporary Development-only test bypass. The invariant under
/// test is the separation the original PR #1054 implementation got wrong: the bypass is
/// effective Development runtime access only — it never turns a missing/invalid/expired
/// installed license into <see cref="LicenseRuntimeState.Active"/>, never fabricates or
/// discards a validated payload, and never reaches seat enforcement, persisted module
/// activation or the first-activation phase machine.
/// </summary>
public sealed class DevelopmentTestBypassTests
{
    private const string InstallationId = "installation-bypass-01";
    private const string CompanyReference = "company-ref-bypass-01";

    // ------------------------------------------------------------------ startup guard

    private static LicenseRuntimeGateOptions ResolveGateOptions(bool isDevelopment, string? bypass)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Licensing:RuntimeGate:Enabled"] = "true",
            ["Licensing:RuntimeGate:DevelopmentTestBypass"] = bypass
        }).Build();
        var services = new ServiceCollection();
        services.AddLicenseRuntimeGate(configuration, isDevelopment);
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<LicenseRuntimeGateOptions>>().Value;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DefaultConfiguration_NeverEnablesBypass(bool isDevelopment) =>
        Assert.False(ResolveGateOptions(isDevelopment, bypass: null).DevelopmentTestBypass);

    [Fact]
    public void Development_WithBypassEnabled_IsAccepted() =>
        Assert.True(ResolveGateOptions(isDevelopment: true, bypass: "true").DevelopmentTestBypass);

    [Fact]
    public void Development_WithBypassDisabled_IsAccepted() =>
        Assert.False(ResolveGateOptions(isDevelopment: true, bypass: "false").DevelopmentTestBypass);

    [Fact]
    public void Production_WithBypassEnabled_FailsStartupValidation()
    {
        var exception = Assert.Throws<OptionsValidationException>(
            () => ResolveGateOptions(isDevelopment: false, bypass: "true"));
        Assert.Contains("DevelopmentTestBypass", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Development", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NonDevelopmentEnvironment_WithBypassEnabled_FailsStartupValidation() =>
        // Program.cs passes `builder.Environment.IsDevelopment()`; every other environment
        // (Staging, Production, ...) therefore reaches this same rejected=false branch.
        Assert.Throws<OptionsValidationException>(
            () => ResolveGateOptions(isDevelopment: false, bypass: "true"));

    [Fact]
    public void SingleArgumentRegistration_WithoutDevelopmentEvidence_FailsClosed() =>
        Assert.Throws<OptionsValidationException>(() =>
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Licensing:RuntimeGate:Enabled"] = "true",
                ["Licensing:RuntimeGate:DevelopmentTestBypass"] = "true"
            }).Build();
            var services = new ServiceCollection();
            services.AddLicenseRuntimeGate(configuration);
            using var provider = services.BuildServiceProvider();
            _ = provider.GetRequiredService<IOptions<LicenseRuntimeGateOptions>>().Value;
        });

    // ------------------------------------------------------------------ actual license state

    private sealed class FakeEvaluator(CustomerLicenseRuntimeResult result) : ICustomerLicenseRuntimeEvaluator
    {
        public int CallCount { get; private set; }

        public Task<CustomerLicenseRuntimeResult> EvaluateCurrentAsync(
            string localInstallationId,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(result);
        }
    }

    private static LicensePayload Payload(int maxUsers = 10) => new(
        LicensePayload.CurrentFormatVersion,
        "license-bypass-01",
        InstallationId,
        "faranou",
        LicensePayload.KindPerpetual,
        DateTimeOffset.UtcNow.AddDays(-1),
        null,
        null,
        LicensePayload.DefaultGraceDays,
        1,
        new LicenseLimits(5, Array.Empty<string>()))
    {
        CompanyEntitlements =
        [
            new CompanyLicenseEntitlement(
                CompanyReference,
                new[] { LicenseSubsystemCodes.Finance },
                maxUsers,
                Array.Empty<LicenseFeatureEntitlement?>()),
        ],
    };

    private static LicenseRuntimeStateService CreateStateService(
        FakeEvaluator evaluator,
        bool bypass,
        string installationId = InstallationId) =>
        new(
            evaluator,
            Options.Create(new CustomerProvisioningSettings { InstallationId = installationId }),
            Options.Create(new LicenseRuntimeGateOptions
            {
                Enabled = true,
                DeploymentMode = LicenseDeploymentModes.Dedicated,
                DevelopmentTestBypass = bypass
            }));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingLicense_StaysUnlicensed_WithOrWithoutBypass(bool bypass)
    {
        var evaluator = new FakeEvaluator(CustomerLicenseRuntimeResult.Rejected("license_missing"));

        var snapshot = await CreateStateService(evaluator, bypass).ResolveAsync();

        Assert.Equal(LicenseRuntimeState.Unlicensed, snapshot.State);
        Assert.Equal("license_missing", snapshot.ErrorCode);
        Assert.Null(snapshot.ValidatedPayload);
        Assert.Equal(bypass, snapshot.DevelopmentTestBypassEnabled);
        Assert.Equal(bypass, snapshot.HasDevelopmentRuntimeAccess);
        // The bypass must not short-circuit the real evaluation.
        Assert.Equal(1, evaluator.CallCount);
    }

    public static TheoryData<string, LicenseRuntimeState> InvalidLicenses =>
        new()
        {
            { "signature_invalid", LicenseRuntimeState.Invalid },
            { "license_revoked", LicenseRuntimeState.Invalid },
            { "installation_mismatch", LicenseRuntimeState.Invalid },
        };

    [Theory]
    [MemberData(nameof(InvalidLicenses))]
    public async Task InvalidLicense_StaysInvalid_WithBypass(string errorCode, LicenseRuntimeState expected)
    {
        var evaluator = new FakeEvaluator(CustomerLicenseRuntimeResult.Rejected(errorCode));

        var snapshot = await CreateStateService(evaluator, bypass: true).ResolveAsync();

        Assert.Equal(expected, snapshot.State);
        Assert.Equal(errorCode, snapshot.ErrorCode);
        Assert.Null(snapshot.ValidatedPayload);
        Assert.True(snapshot.DevelopmentTestBypassEnabled);
    }

    [Fact]
    public async Task ExpiredLicense_StaysRestrictedAndKeepsPayload_WithBypass()
    {
        var payload = Payload();
        var evaluator = new FakeEvaluator(CustomerLicenseRuntimeResult.Usable(LicenseStatus.Restricted, payload));

        var snapshot = await CreateStateService(evaluator, bypass: true).ResolveAsync();

        Assert.Equal(LicenseRuntimeState.Restricted, snapshot.State);
        Assert.Equal(LicenseStatus.Restricted, snapshot.Status);
        Assert.Same(payload, snapshot.ValidatedPayload);
        Assert.True(snapshot.DevelopmentTestBypassEnabled);
    }

    [Fact]
    public async Task ValidLicense_StaysActiveAndKeepsPayload_BothWithAndWithoutBypass()
    {
        var payload = Payload();

        var withBypass = await CreateStateService(
            new FakeEvaluator(CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, payload)),
            bypass: true).ResolveAsync();
        var withoutBypass = await CreateStateService(
            new FakeEvaluator(CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, payload)),
            bypass: false).ResolveAsync();

        Assert.Equal(LicenseRuntimeState.Active, withBypass.State);
        Assert.Same(payload, withBypass.ValidatedPayload);
        Assert.True(withBypass.DevelopmentTestBypassEnabled);
        Assert.Equal(LicenseRuntimeState.Active, withoutBypass.State);
        Assert.Same(payload, withoutBypass.ValidatedPayload);
        Assert.False(withoutBypass.DevelopmentTestBypassEnabled);
    }

    [Fact]
    public async Task MissingInstallationIdentity_StaysUnlicensedWithoutCallingEvaluator_WithBypass()
    {
        var evaluator = new FakeEvaluator(CustomerLicenseRuntimeResult.Rejected("license_missing"));

        var snapshot = await CreateStateService(evaluator, bypass: true, installationId: "").ResolveAsync();

        Assert.Equal(LicenseRuntimeState.Unlicensed, snapshot.State);
        Assert.Null(snapshot.ValidatedPayload);
        Assert.True(snapshot.DevelopmentTestBypassEnabled);
        Assert.Equal(0, evaluator.CallCount);
    }

    // ------------------------------------------------------------------ runtime gate middleware

    private sealed class StubStateService(LicenseRuntimeStateSnapshot snapshot) : ILicenseRuntimeStateService
    {
        public Task<LicenseRuntimeStateSnapshot> ResolveAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(snapshot);
    }

    private static LicenseRuntimeStateSnapshot Snapshot(
        LicenseRuntimeState state,
        string? errorCode = null,
        LicensePayload? payload = null,
        bool bypass = false) =>
        new(state,
            LicenseDeploymentModes.Dedicated,
            state is LicenseRuntimeState.Active ? LicenseStatus.Valid : null,
            errorCode,
            payload,
            DateTimeOffset.UtcNow,
            bypass);

    private static async Task<(bool NextCalled, HttpContext Context)> InvokeGateAsync(
        LicenseRuntimeStateSnapshot snapshot,
        bool gateBypass,
        string method = "GET",
        string path = "/api/v1/report")
    {
        var nextCalled = false;
        var middleware = new LicenseRuntimeGateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();

        var services = new ServiceCollection();
        services.AddSingleton<ILicenseRuntimeStateService>(new StubStateService(snapshot));
        services.AddSingleton(Options.Create(new LicenseRuntimeGateOptions
        {
            Enabled = true,
            DeploymentMode = LicenseDeploymentModes.Dedicated,
            DevelopmentTestBypass = gateBypass
        }));
        services.AddSingleton<Microsoft.Extensions.Logging.ILogger<LicenseRuntimeGateMiddleware>>(
            NullLogger<LicenseRuntimeGateMiddleware>.Instance);
        context.RequestServices = services.BuildServiceProvider();

        await middleware.InvokeAsync(context);
        return (nextCalled, context);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    public async Task Gate_DevelopmentBypassAdmitsNormalRequests_WithoutUsableLicense(string method)
    {
        var snapshot = Snapshot(LicenseRuntimeState.Unlicensed, "license_missing", bypass: true);

        var (nextCalled, context) = await InvokeGateAsync(snapshot, gateBypass: true, method: method);

        Assert.True(nextCalled);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task Gate_DevelopmentBypassAdmitsRequest_WithInvalidLicense()
    {
        var snapshot = Snapshot(LicenseRuntimeState.Invalid, "signature_invalid", bypass: true);

        var (nextCalled, _) = await InvokeGateAsync(snapshot, gateBypass: true);

        Assert.True(nextCalled);
    }

    [Fact]
    public async Task Gate_WithoutBypass_UnlicensedRequestStaysDenied()
    {
        var snapshot = Snapshot(LicenseRuntimeState.Unlicensed, "license_missing");

        var (nextCalled, context) = await InvokeGateAsync(snapshot, gateBypass: false);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
    }

    // ------------------------------------------------------------------ seat enforcement (real state service)

    private sealed class SeatFixture : IAsyncDisposable
    {
        public SeatFixture()
        {
            Database = new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options);
        }

        public Data.DatabaseContext Database { get; }

        public Company AddCompany()
        {
            var company = new Company { Name = "شرکت آزمون", IsActive = true };
            Database.Add(company);
            return company;
        }

        public User AddInstallationAdmin()
        {
            var role = new Role(Constants.Role.Admin) { IsActive = true };
            var admin = new User("admin@example.test")
            {
                Username = "admin",
                IsActive = true,
                Role = role,
                Password = "private-password",
            };
            Database.AddRange(role, admin);
            return admin;
        }

        public void AddMember(Company company, string username)
        {
            var user = new User($"{username}@example.test")
            {
                Username = username,
                IsActive = true,
                Password = "private-password",
            };
            Database.Add(user);
            Database.UserCompanyMemberships.Add(new UserCompanyMembership
            {
                UserId = user.Id,
                CompanyId = company.Id,
                Company = company,
                IsActive = true,
            });
        }

        public void AddMapping(Company company) =>
            Database.CompanySetupRecords.Add(new CompanySetupRecord
            {
                CompanyId = company.Id,
                CompanyReference = CompanyReference,
                InstallationId = InstallationId,
                CreatedAtUtc = DateTime.UtcNow,
            });

        public CompanySeatEnforcementService CreateSeatService(
            CustomerLicenseRuntimeResult evaluatorResult,
            bool bypass,
            bool enforcementEnabled = true) =>
            new(
                Database,
                CreateStateService(new FakeEvaluator(evaluatorResult), bypass),
                Options.Create(new CompanySeatEnforcementOptions { Enabled = enforcementEnabled }));

        public DefaultHttpContext HttpContextWithSeatService(
            CustomerLicenseRuntimeResult evaluatorResult,
            bool bypass)
        {
            var services = new ServiceCollection();
            services.AddSingleton<IOptions<CompanySeatEnforcementOptions>>(
                Options.Create(new CompanySeatEnforcementOptions { Enabled = true }));
            services.AddScoped<ICompanySeatEnforcementService>(_ => CreateSeatService(evaluatorResult, bypass));
            return new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        }

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }

    [Fact]
    public async Task Seats_ValidLicenseWithBypass_UnderCapStillAllows()
    {
        await using var fixture = new SeatFixture();
        var company = fixture.AddCompany();
        fixture.AddMember(company, "member-1");
        fixture.AddMapping(company);
        await fixture.Database.SaveChangesAsync();
        var service = fixture.CreateSeatService(
            CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, Payload(maxUsers: 2)),
            bypass: true);

        var decision = await service.EvaluateAsync(company.Id);

        Assert.True(decision.Allowed, decision.DenyCode);
        Assert.True(decision.Enforced);
        Assert.Equal(2, decision.MaxUsers);
        Assert.Equal(1, decision.ActiveUsers);
    }

    [Fact]
    public async Task Seats_ValidLicenseWithBypass_AtCapStillDeniesReservation()
    {
        await using var fixture = new SeatFixture();
        var company = fixture.AddCompany();
        fixture.AddMember(company, "member-1");
        fixture.AddMapping(company);
        await fixture.Database.SaveChangesAsync();
        var service = fixture.CreateSeatService(
            CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, Payload(maxUsers: 1)),
            bypass: true);

        await using var reservation = await service.ReserveAsync(company.Id);

        Assert.False(reservation.Decision.Allowed);
        Assert.Equal(CompanySeatService.DenyCapacityExceeded, reservation.Decision.DenyCode);
        Assert.Equal(1, reservation.Decision.MaxUsers);
        Assert.Equal(1, reservation.Decision.ActiveUsers);
    }

    [Theory]
    [MemberData(nameof(InvalidLicenses))]
    public async Task Seats_MissingOrInvalidLicenseWithBypass_DeniesFailClosed(string errorCode, LicenseRuntimeState _)
    {
        await using var fixture = new SeatFixture();
        var company = fixture.AddCompany();
        fixture.AddMapping(company);
        await fixture.Database.SaveChangesAsync();
        var service = fixture.CreateSeatService(
            CustomerLicenseRuntimeResult.Rejected(errorCode),
            bypass: true);

        var decision = await service.EvaluateAsync(company.Id);

        // No fabricated payload and no silent unlimited seats: the actual license decides.
        Assert.False(decision.Allowed);
        Assert.True(decision.Enforced);
        Assert.Equal(CompanySeatService.DenyLicenseNotActive, decision.DenyCode);
    }

    [Fact]
    public async Task Seats_MissingLicenseWithBypass_IsDeniedNotGrantedUnlimited()
    {
        await using var fixture = new SeatFixture();
        var company = fixture.AddCompany();
        fixture.AddMapping(company);
        await fixture.Database.SaveChangesAsync();
        var service = fixture.CreateSeatService(
            CustomerLicenseRuntimeResult.Rejected("license_missing"),
            bypass: true);

        var decision = await service.EvaluateAsync(company.Id);

        Assert.False(decision.Allowed);
        Assert.Equal(CompanySeatService.DenyLicenseNotActive, decision.DenyCode);
        Assert.Null(decision.MaxUsers);
    }

    [Fact]
    public async Task Seats_EnforcementDisabled_KeepsItsPreExistingOptInBypassSemantics()
    {
        await using var fixture = new SeatFixture();
        var company = fixture.AddCompany();
        fixture.AddMapping(company);
        await fixture.Database.SaveChangesAsync();
        var service = fixture.CreateSeatService(
            CustomerLicenseRuntimeResult.Rejected("license_missing"),
            bypass: true,
            enforcementEnabled: false);

        var decision = await service.EvaluateAsync(company.Id);

        // The pre-existing rollout switch, not D-169: unenforced decisions stay unenforced.
        Assert.True(decision.Allowed);
        Assert.False(decision.Enforced);
    }

    private sealed class AllowAntiforgery : IAntiforgery
    {
        public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext) => throw new NotSupportedException();
        public AntiforgeryTokenSet GetTokens(HttpContext httpContext) => throw new NotSupportedException();
        public Task<bool> IsRequestValidAsync(HttpContext httpContext) => Task.FromResult(true);
        public Task ValidateRequestAsync(HttpContext httpContext) => Task.CompletedTask;
        public void SetCookieTokenAndHeader(HttpContext httpContext) { }
    }

    private static ClaimsPrincipal Principal(Guid userId) => new(new ClaimsIdentity(
    [
        new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
        new Claim("AccountKind", "User"),
    ], "test"));

    [Fact]
    public async Task UserCreation_ValidLicenseAtSeatCapWithBypass_IsStillBlockedByRealEndpoint()
    {
        await using var fixture = new SeatFixture();
        var company = fixture.AddCompany();
        var admin = fixture.AddInstallationAdmin();
        fixture.AddMember(company, "member-1");
        fixture.AddMapping(company);
        await fixture.Database.SaveChangesAsync();

        var context = fixture.HttpContextWithSeatService(
            CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, Payload(maxUsers: 1)),
            bypass: true);
        var result = await Server.Api.CompanyUserProvisioningEndpoints.CreateUserForCompanyAsync(
            company.Id,
            context,
            Principal(admin.Id),
            new Server.Api.CreateUserRequest(
                "new.member",
                "کاربر",
                "شرکت",
                "new.member@example.test",
                null,
                "A-Long-Unique-Phrase-1406!",
                "A-Long-Unique-Phrase-1406!",
                true),
            new AllowAntiforgery(),
            fixture.Database,
            new Infrastructure.Security.PasswordHashService(),
            new Infrastructure.Tenancy.CompanyAccessService(fixture.Database),
            TimeProvider.System,
            default);

        Assert.Equal(StatusCodes.Status409Conflict, (result as Microsoft.AspNetCore.Http.IStatusCodeHttpResult)?.StatusCode);
        Assert.False(await fixture.Database.Users.AnyAsync(user => user.Username == "new.member"));
        Assert.Equal(1, await fixture.Database.UserCompanyMemberships.CountAsync(item => item.CompanyId == company.Id));
    }

    [Fact]
    public async Task UserCreation_ValidLicenseUnderSeatCapWithBypass_StillCreatesUser()
    {
        await using var fixture = new SeatFixture();
        var company = fixture.AddCompany();
        var admin = fixture.AddInstallationAdmin();
        fixture.AddMember(company, "member-1");
        fixture.AddMapping(company);
        await fixture.Database.SaveChangesAsync();

        var context = fixture.HttpContextWithSeatService(
            CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, Payload(maxUsers: 2)),
            bypass: true);
        var result = await Server.Api.CompanyUserProvisioningEndpoints.CreateUserForCompanyAsync(
            company.Id,
            context,
            Principal(admin.Id),
            new Server.Api.CreateUserRequest(
                "new.member",
                "کاربر",
                "شرکت",
                "new.member@example.test",
                null,
                "A-Long-Unique-Phrase-1406!",
                "A-Long-Unique-Phrase-1406!",
                true),
            new AllowAntiforgery(),
            fixture.Database,
            new Infrastructure.Security.PasswordHashService(),
            new Infrastructure.Tenancy.CompanyAccessService(fixture.Database),
            TimeProvider.System,
            default);

        var created = Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.Created<Server.Api.CompanyUserProvisionedResponse>>(result);
        Assert.True(created.Value!.UserCreated);
        Assert.Equal(2, await fixture.Database.UserCompanyMemberships.CountAsync(item => item.CompanyId == company.Id));
    }

    // ------------------------------------------------------------------ first-activation phase

    private static CustomerActivationService CreateActivationService(
        Data.DatabaseContext database,
        LicenseRuntimeStateSnapshot snapshot) =>
        new(
            database,
            Options.Create(new CustomerProvisioningSettings { InstallationId = InstallationId }),
            Options.Create(new LicenseRuntimeGateOptions { Enabled = true, DevelopmentTestBypass = true }),
            Options.Create(new WindowsCngLicenseInstallationKeyOptions()),
            new StubStateService(snapshot),
            // ComputePhaseAsync exercises only the database and the runtime-state snapshot; the
            // remaining collaborators are never touched on that path.
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            TimeProvider.System,
            NullLogger<CustomerActivationService>.Instance,
            null!,
            null!,
            Options.Create(new WindowsCngCustomerAcknowledgementSigningOptions()),
            null!,
            Options.Create(new Infrastructure.Licensing.KeyProtection.KeyProtectionOptions()));

    private static async Task<Data.DatabaseContext> DatabaseWithCurrentLicenseAsync()
    {
        var database = new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        database.InstalledLicenses.Add(new InstalledLicense
        {
            InstallationId = InstallationId,
            LicenseId = "license-bypass-01",
            Sequence = 1,
            FormatVersion = LicensePayload.CurrentFormatVersion,
            Kid = "test-key",
            Algorithm = LicenseAlgorithms.EcdsaP256Sha256,
            State = InstalledLicense.StateCurrent,
        });
        await database.SaveChangesAsync();
        return database;
    }

    [Theory]
    [InlineData(LicenseRuntimeState.Unlicensed, "license_missing")]
    [InlineData(LicenseRuntimeState.Invalid, "signature_invalid")]
    [InlineData(LicenseRuntimeState.Restricted, null)]
    public async Task ActivationPhase_CurrentLicenseThatIsNotActuallyActive_StaysRecoveryRequired_WithBypass(
        LicenseRuntimeState state,
        string? errorCode)
    {
        await using var database = await DatabaseWithCurrentLicenseAsync();
        var snapshot = Snapshot(state, errorCode, bypass: true);
        var service = CreateActivationService(database, snapshot);

        var phase = await service.ComputePhaseAsync(InstallationId, default);

        // The original #1054 defect reported BootstrapPending here because the synthetic state
        // was Active; the real phase machine must keep RecoveryRequired under the bypass.
        Assert.Equal(ActivationPhase.RecoveryRequired, phase);
    }

    [Fact]
    public async Task ActivationPhase_CurrentActuallyActiveLicense_StaysBootstrapPending()
    {
        await using var database = await DatabaseWithCurrentLicenseAsync();
        var snapshot = Snapshot(LicenseRuntimeState.Active, payload: Payload(), bypass: true);
        var service = CreateActivationService(database, snapshot);

        var phase = await service.ComputePhaseAsync(InstallationId, default);

        Assert.Equal(ActivationPhase.BootstrapPending, phase);
    }
}
