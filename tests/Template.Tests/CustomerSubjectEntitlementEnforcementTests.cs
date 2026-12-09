using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Faranou.Licensing.Contracts;
using Infrastructure.Access;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Customer runtime enforcement of licence payload FormatVersion 3 (Subject -> Company -> Module/Feature),
/// behind Licensing:SubjectEntitlementEnforcement:Enabled (default OFF). Envelopes are signed with keys
/// generated at test time through the real <see cref="LicenseEnvelopeValidator"/> chain; the offline-revocation
/// stage is not part of these tests (it is covered by its own suite).
/// </summary>
public sealed class CustomerSubjectEntitlementEnforcementTests
{
    private const string InstallationId = "installation-0001";
    private const string Kid = "v3-enforcement-key";
    private const string SubjectA = "subject-0001";
    private const string SubjectB = "subject-0002";
    private const string CompanyRefA = "company-0001";
    private const string CompanyRefB = "company-0002";
    private const string Finance = LicenseSubsystemCodes.Finance;
    private const string Sales = LicenseSubsystemCodes.Sales;
    private const string Inventory = LicenseSubsystemCodes.Inventory;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset Issued = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2027, 1, 15, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset FinanceEnd = new(2027, 6, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ContractEnd = new(2027, 12, 31, 0, 0, 0, TimeSpan.Zero);

    // ------------------------------------------------------------------ import

    [Fact]
    public async Task Import_FlagOff_RejectsV3WithTheHistoricalCode_AndPersistsNothing()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, enabled: false, mode: "Dedicated");
        var envelope = fixture.Sign(Dedicated());

        var result = await fixture.ImportAsync(envelope);

        Assert.False(result.Success);
        Assert.Equal("payload_structure_invalid", result.ErrorCode);
        Assert.Empty(fixture.Database.InstalledLicenses);
    }

    [Fact]
    public async Task Import_FlagOff_RejectsV3EvenWhenTheInjectedValidatorWouldAccept()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, enabled: false, mode: "Dedicated");
        var payload = Dedicated();
        var envelope = fixture.Sign(payload);
        fixture.OverrideValidator = new AcceptingValidator(payload);

        var result = await fixture.ImportAsync(envelope);

        Assert.False(result.Success);
        Assert.Equal("payload_structure_invalid", result.ErrorCode);
        Assert.Empty(fixture.Database.InstalledLicenses);
    }

    [Theory]
    [InlineData("Dedicated")]
    [InlineData("Cloud")]
    public async Task Import_FlagOn_AcceptsValidDedicatedAndCloudV3(string mode)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, enabled: true, mode: mode);
        var payload = mode == "Cloud" ? Cloud() : Dedicated();

        var result = await fixture.ImportAsync(fixture.Sign(payload));

        Assert.True(result.Success, result.ErrorCode);
        var installed = await fixture.Database.InstalledLicenses.SingleAsync();
        Assert.Contains("\"formatVersion\":3", installed.PayloadJson, StringComparison.Ordinal);
        Assert.Equal(Domain.InstalledLicense.StateCurrent, installed.State);
    }

    [Fact]
    public async Task Import_FlagOn_V2StillAcceptedThroughTheSameChain()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, enabled: true, mode: "Dedicated");
        var v2 = new LicensePayload(2, "lic-00000002", InstallationId, "faranou-accounting", LicensePayload.KindTerm,
            Issued, null, ContractEnd, 30, 1, new LicenseLimits(3, Array.Empty<string>()))
        {
            CompanyEntitlements = new CompanyLicenseEntitlement?[]
            {
                new(CompanyRefA, [Finance], 5, Array.Empty<LicenseFeatureEntitlement?>())
            }
        };

        var result = await fixture.ImportAsync(fixture.Sign(v2));

        Assert.True(result.Success, result.ErrorCode);
    }

    [Fact]
    public async Task Import_FlagOn_DeploymentModelMismatch_FailsClosedWithStableCode()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, enabled: true, mode: "Dedicated");

        var result = await fixture.ImportAsync(fixture.Sign(Cloud()));

        Assert.False(result.Success);
        Assert.Equal("deployment_model_mismatch", result.ErrorCode);
        Assert.Empty(fixture.Database.InstalledLicenses);
    }

    [Fact]
    public async Task Import_FlagOn_RejectsTamperedPayloadAndEnvelopeForAnotherInstallation()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, enabled: true, mode: "Dedicated");
        var good = fixture.Sign(Dedicated());
        var tampered = good with
        {
            PayloadJson = good.PayloadJson.Replace("\"maxUsers\":25", "\"maxUsers\":9999", StringComparison.Ordinal)
        };
        var otherInstallation = fixture.Sign(Dedicated() with { InstallationId = "installation-9999" });

        var tamperedResult = await fixture.ImportAsync(tampered);
        var otherResult = await fixture.ImportAsync(otherInstallation);

        Assert.Equal("signature_invalid", tamperedResult.ErrorCode);
        Assert.Equal("evaluation_invalid", otherResult.ErrorCode);
        Assert.Empty(fixture.Database.InstalledLicenses);
    }

    [Fact]
    public async Task Import_FlagOn_RejectsLowerAndEqualSequenceReplayAndKeepsTheCurrentLicense()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, enabled: true, mode: "Dedicated");
        var second = await fixture.ImportAsync(fixture.Sign(Dedicated() with { Sequence = 2 }));
        var lower = await fixture.ImportAsync(fixture.Sign(Dedicated() with { Sequence = 1 }));
        var equalDifferent = await fixture.ImportAsync(fixture.Sign(
            Dedicated() with { Sequence = 2, ProductCode = "faranou-accounting-x" }));

        Assert.True(second.Success, second.ErrorCode);
        Assert.Equal("license_sequence_replay_or_downgrade", lower.ErrorCode);
        Assert.Equal("license_sequence_replay_or_downgrade", equalDifferent.ErrorCode);
        var current = await fixture.Database.InstalledLicenses.SingleAsync();
        Assert.Equal(2, current.Sequence);
    }

    [Fact]
    public async Task Import_FlagOn_RejectsCompanyWithSubjectNotInPayload_AndPayloadWithoutAnyCompanyAllocation()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var fixture = new Fixture(key, enabled: true, mode: "Dedicated");
        var unknownSubject = Dedicated() with
        {
            CompanyEntitlements = new CompanyLicenseEntitlement?[]
            {
                new(CompanyRefA, [Finance], 25, Array.Empty<LicenseFeatureEntitlement?>()) { SubjectReference = "subject-unknown" }
            }
        };
        var individualWithoutCompany = Dedicated() with
        {
            Subjects = new LicenseSubjectEntitlement?[]
            {
                new(SubjectB, LicenseSubjectKinds.Individual, [Finance], [DedicatedTerm(Finance)],
                    Array.Empty<LicenseFeatureEntitlement?>())
            },
            CompanyEntitlements = Array.Empty<CompanyLicenseEntitlement?>()
        };

        var unknown = await fixture.ImportAsync(fixture.Sign(unknownSubject));
        var individual = await fixture.ImportAsync(fixture.Sign(individualWithoutCompany));

        Assert.Equal("payload_v3_structure_invalid", unknown.ErrorCode);
        Assert.Equal("individual_scope_not_supported", individual.ErrorCode);
        Assert.Empty(fixture.Database.InstalledLicenses);
    }

    // ------------------------------------------------------------------ runtime evaluator + gate

    [Fact]
    public async Task Runtime_FlagOff_InstalledV3IsNotUsable_AndBecomesUsableOnlyWhenEnabled()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var enabled = new Fixture(key, enabled: true, mode: "Dedicated");
        var envelope = enabled.Sign(Dedicated());
        Assert.True((await enabled.ImportAsync(envelope)).Success);

        var usable = await enabled.EvaluateAsync();
        // Same database, same signed row, switch turned off (rollback): fail closed.
        var rolledBack = enabled.WithFlag(false);
        var rejected = await rolledBack.EvaluateAsync();
        var rejectedByStubValidator = await rolledBack.WithValidator(new AcceptingValidator(Dedicated())).EvaluateAsync();

        Assert.True(usable.IsUsable, usable.ErrorCode);
        Assert.Equal(LicenseStatus.Valid, usable.Status);
        Assert.False(rejected.IsUsable);
        Assert.Equal("payload_structure_invalid", rejected.ErrorCode);
        Assert.Null(rejected.ValidatedPayload);
        Assert.False(rejectedByStubValidator.IsUsable);
        Assert.Equal("payload_structure_invalid", rejectedByStubValidator.ErrorCode);
    }

    [Fact]
    public async Task Gate_FlagOff_InstalledV3Fails503_FlagOnCloudContractExpiryRestrictsAndDedicatedPasses()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var dedicated = new Fixture(key, enabled: true, mode: "Dedicated");
        Assert.True((await dedicated.ImportAsync(dedicated.Sign(Dedicated()))).Success);
        await using var cloud = new Fixture(key, enabled: true, mode: "Cloud");
        Assert.True((await cloud.ImportAsync(cloud.Sign(Cloud()))).Success);

        var off = await InvokeGateAsync(dedicated.WithFlag(false), "GET", "/api/v1/companies");
        var dedicatedOn = await InvokeGateAsync(dedicated, "POST", "/api/v1/companies");
        var cloudActive = await InvokeGateAsync(cloud, "POST", "/api/v1/companies");
        var cloudExpired = await InvokeGateAsync(cloud.AtTime(ContractEnd.AddDays(1)), "GET", "/api/v1/companies");

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, off.StatusCode);
        Assert.Contains("license_invalid", off.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status200OK, dedicatedOn.StatusCode);
        Assert.Equal(StatusCodes.Status200OK, cloudActive.StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, cloudExpired.StatusCode);
        Assert.Contains("license_cloud_expired", cloudExpired.Body, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ module enforcement

    [Fact]
    public async Task ModuleAccess_Cloud_ExpiredModuleDeniedOthersOfTheSameSubjectKeepWorking_AndNoInheritance()
    {
        await using var fixture = new ModuleFixture(Now);
        var companyA = fixture.AddCompany(CompanyRefA, [Finance, Sales]);
        var companyB = fixture.AddCompany(CompanyRefB, [Inventory]);
        await fixture.Database.SaveChangesAsync();
        fixture.Evaluator.Result = CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, CloudTwoSubjects());

        var before = await fixture.Service.EvaluateModuleAccessAsync(companyA.Id, Finance, false);
        fixture.Time.Now = FinanceEnd;
        var financeAtBoundary = await fixture.Service.EvaluateModuleAccessAsync(companyA.Id, Finance, false);
        fixture.Time.Now = FinanceEnd.AddDays(1);
        var financeAfter = await fixture.Service.EvaluateModuleAccessAsync(companyA.Id, Finance, false);
        var salesAfter = await fixture.Service.EvaluateModuleAccessAsync(companyA.Id, Sales, false);
        var otherSubjectFinance = await fixture.Service.EvaluateModuleAccessAsync(companyB.Id, Finance, false);
        var otherSubjectOwn = await fixture.Service.EvaluateModuleAccessAsync(companyB.Id, Inventory, false);
        var companyAInventory = await fixture.Service.EvaluateModuleAccessAsync(companyA.Id, Inventory, false);

        Assert.True(before.Allowed, before.DenyCode);
        Assert.Equal(LicensePayloadV3ErrorCodes.ModuleSubscriptionExpired, financeAtBoundary.DenyCode);
        Assert.Equal(LicensePayloadV3ErrorCodes.ModuleSubscriptionExpired, financeAfter.DenyCode);
        Assert.True(salesAfter.Allowed, salesAfter.DenyCode);
        Assert.Equal(LicensePayloadV3ErrorCodes.ModuleNotAllocatedToCompany, otherSubjectFinance.DenyCode);
        Assert.True(otherSubjectOwn.Allowed, otherSubjectOwn.DenyCode);
        Assert.Equal(LicensePayloadV3ErrorCodes.ModuleNotAllocatedToCompany, companyAInventory.DenyCode);
    }

    [Fact]
    public async Task ModuleAccess_Dedicated_ExpiredSupportNeverBlocks_AndUnmappedCompanyIsDenied()
    {
        await using var fixture = new ModuleFixture(new DateTimeOffset(2045, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var mapped = fixture.AddCompany(CompanyRefA, [Finance, Sales]);
        var unmapped = new Domain.Company { Name = "شرکت بدون نگاشت", IsActive = true };
        var wrongInstallation = fixture.AddCompany(CompanyRefA, [Finance], installationId: "installation-9999", suffix: "x");
        fixture.Database.Add(unmapped);
        await fixture.Database.SaveChangesAsync();
        fixture.Evaluator.Result = CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, Dedicated());

        var allowed = await fixture.Service.EvaluateModuleAccessAsync(mapped.Id, Finance, false);
        var unmappedResult = await fixture.Service.EvaluateModuleAccessAsync(unmapped.Id, Finance, false);
        var mismatch = await fixture.Service.EvaluateModuleAccessAsync(wrongInstallation.Id, Finance, false);

        Assert.True(allowed.Allowed, allowed.DenyCode);
        Assert.Equal("company_not_entitled", unmappedResult.DenyCode);
        Assert.Equal("company_installation_mismatch", mismatch.DenyCode);
    }

    [Fact]
    public async Task ModuleAccess_V3PayloadWithoutTheCompanyAllocationOrWithUnknownSubject_IsDenied()
    {
        await using var fixture = new ModuleFixture(Now);
        var company = fixture.AddCompany("company-9999", [Finance]);
        await fixture.Database.SaveChangesAsync();
        fixture.Evaluator.Result = CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, Dedicated());

        var notInPayload = await fixture.Service.EvaluateModuleAccessAsync(company.Id, Finance, false);

        // Defence in depth: even a payload that bypassed validation cannot grant through a missing Subject.
        var orphan = Dedicated() with
        {
            Subjects = new LicenseSubjectEntitlement?[] { Dedicated().Subjects![0]! with { SubjectReference = "subject-other" } }
        };
        var mapped = fixture.AddCompany(CompanyRefA, [Finance], suffix: "y");
        await fixture.Database.SaveChangesAsync();
        fixture.Evaluator.Result = CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, orphan);
        var orphanResult = await fixture.Service.EvaluateModuleAccessAsync(mapped.Id, Finance, false);

        Assert.Equal("company_not_entitled", notInPayload.DenyCode);
        Assert.Equal(LicensePayloadV3ErrorCodes.SubjectNotEntitled, orphanResult.DenyCode);
    }

    [Fact]
    public void Policy_ModuleAllocatedToCompanyButNotPurchasedBySubject_IsDeniedAndFeatureNeedsAllocation()
    {
        var notPurchased = Dedicated() with
        {
            CompanyEntitlements = new CompanyLicenseEntitlement?[]
            {
                new(CompanyRefA, [Finance, Inventory], 25, Array.Empty<LicenseFeatureEntitlement?>()) { SubjectReference = SubjectA }
            }
        };

        Assert.Equal(LicensePayloadV3ErrorCodes.SubjectNotEntitled,
            EntitlementPolicyEngine.EvaluateModuleV3(notPurchased, CompanyRefA, Inventory, Now).DenyCode);
        Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(notPurchased, CompanyRefA, Finance, Now).Allowed);
        Assert.False(EntitlementPolicyEngine.EvaluateModuleV3(notPurchased, "company-unknown", Finance, Now).Allowed);
    }

    [Fact]
    public void Provisioning_AreSubsystemsEntitled_V3UsesPerModulePeriodsAndNeverGuessesTheTime()
    {
        var cloud = CloudTwoSubjects();

        Assert.True(CustomerCompanyEntitlementResolver.AreSubsystemsEntitled(cloud, CompanyRefA, [Finance, Sales], Now));
        Assert.False(CustomerCompanyEntitlementResolver.AreSubsystemsEntitled(cloud, CompanyRefA, [Finance, Sales], FinanceEnd));
        Assert.True(CustomerCompanyEntitlementResolver.AreSubsystemsEntitled(cloud, CompanyRefA, [Sales], FinanceEnd));
        Assert.False(CustomerCompanyEntitlementResolver.AreSubsystemsEntitled(cloud, CompanyRefA, [Inventory], Now));
        Assert.False(CustomerCompanyEntitlementResolver.AreSubsystemsEntitled(cloud, CompanyRefA, [Finance]));
    }

    // ------------------------------------------------------------------ seats

    [Fact]
    public async Task Seats_V3_UsesThePerCompanyCapOfTheAllocation_AndDeniesUnallocatedCompanies()
    {
        await using var fixture = new SeatFixture();
        var company = fixture.AddCompany(CompanyRefA);
        var other = fixture.AddCompany(CompanyRefB);
        var unlisted = fixture.AddCompany("company-9999");
        var payload = Dedicated() with
        {
            CompanyEntitlements = new CompanyLicenseEntitlement?[]
            {
                new(CompanyRefA, [Finance], 2, Array.Empty<LicenseFeatureEntitlement?>()) { SubjectReference = SubjectA },
                new(CompanyRefB, [Finance], 1, Array.Empty<LicenseFeatureEntitlement?>()) { SubjectReference = "subject-unknown" }
            },
            // MaxConcurrentSessions is independent of MaxUsers and is never enforced (D-133).
            MaxConcurrentSessions = 1
        };
        fixture.AddMember(company, "user-one");
        await fixture.Database.SaveChangesAsync();
        var service = fixture.Service(payload);

        var underCap = await service.EvaluateAsync(company.Id);
        fixture.AddMember(company, "user-two");
        await fixture.Database.SaveChangesAsync();
        var atCap = await service.EvaluateAsync(company.Id);
        var unknownSubject = await service.EvaluateAsync(other.Id);
        var notInPayload = await service.EvaluateAsync(unlisted.Id);

        Assert.True(underCap.Allowed, underCap.DenyCode);
        Assert.Equal(2, underCap.MaxUsers);
        Assert.False(atCap.Allowed);
        Assert.Equal(CompanySeatEnforcementService.DenyCapacityExceeded, atCap.DenyCode);
        Assert.Equal(CompanySeatEnforcementService.DenyEntitlementMissing, unknownSubject.DenyCode);
        Assert.Equal(CompanySeatEnforcementService.DenyEntitlementMissing, notInPayload.DenyCode);
    }

    [Fact]
    public void Wiring_OptionDefaultsToOff_AndPolicyIsBuiltFromOptionsAndConfiguredDeploymentMode()
    {
        Assert.False(new SubjectEntitlementEnforcementOptions().Enabled);
        Assert.False(SubjectEntitlementEnforcementOptions.IsEnabled(null));
        Assert.Equal("Licensing:SubjectEntitlementEnforcement", SubjectEntitlementEnforcementOptions.SectionName);

        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Licensing:SubjectEntitlementEnforcement:Enabled"] = "true",
                ["Licensing:RuntimeGate:Enabled"] = "true",
                ["Licensing:DeploymentMode"] = "cloud"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLicenseRuntimeGate(configuration);
        services.AddCustomerLicenseRuntimeEvaluator(configuration);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var policy = scope.ServiceProvider.GetRequiredService<SubjectEntitlementEnforcementPolicy>();
        Assert.True(policy.Enabled);
        Assert.Equal(LicenseDeploymentModes.Cloud, policy.ExpectedDeploymentModel);

        var defaults = new ServiceCollection();
        defaults.AddCustomerLicenseRuntimeEvaluator();
        using var defaultProvider = defaults.BuildServiceProvider();
        using var defaultScope = defaultProvider.CreateScope();
        var off = defaultScope.ServiceProvider.GetRequiredService<SubjectEntitlementEnforcementPolicy>();
        Assert.False(off.Enabled);
    }

    // ------------------------------------------------------------------ gate helper

    private static async Task<(int StatusCode, string Body)> InvokeGateAsync(Fixture fixture, string method, string path)
    {
        var gateOptions = new LicenseRuntimeGateOptions { Enabled = true, DeploymentMode = fixture.Mode };
        var stateService = new LicenseRuntimeStateService(
            fixture.CreateEvaluator(),
            Options.Create(new CustomerProvisioningSettings { InstallationId = InstallationId }),
            Options.Create(gateOptions));
        var services = new ServiceCollection();
        services.AddSingleton<ILicenseRuntimeStateService>(stateService);
        services.AddSingleton(Options.Create(gateOptions));
        services.AddSingleton<Microsoft.Extensions.Logging.ILogger<LicenseRuntimeGateMiddleware>>(
            NullLogger<LicenseRuntimeGateMiddleware>.Instance);
        var context = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        context.Request.Method = method;
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();

        await new LicenseRuntimeGateMiddleware(_ => Task.CompletedTask).InvokeAsync(context);

        context.Response.Body.Position = 0;
        var body = await new StreamReader(context.Response.Body).ReadToEndAsync();
        return (context.Response.StatusCode, body);
    }

    // ------------------------------------------------------------------ payload builders

    private static LicenseModuleTerm DedicatedTerm(string code, DateTimeOffset? supportEnd = null) => new(code)
    {
        SupportUntil = supportEnd is { } end ? LicenseOptionalDate.At(end) : LicenseOptionalDate.Null,
        UpdatesUntil = LicenseOptionalDate.Null
    };

    private static LicensePayload Dedicated() => new(
        3, "lic-00000003", InstallationId, "faranou-accounting", LicensePayload.KindPerpetual,
        Issued, Issued, null, 0, 1, new LicenseLimits(3, Array.Empty<string>()))
    {
        DeploymentModel = LicenseDeploymentModels.Dedicated,
        Subjects = new LicenseSubjectEntitlement?[]
        {
            new(SubjectA, LicenseSubjectKinds.Legal, [Finance, Sales],
                [DedicatedTerm(Finance, new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero)), DedicatedTerm(Sales)],
                Array.Empty<LicenseFeatureEntitlement?>())
        },
        CompanyEntitlements = new CompanyLicenseEntitlement?[]
        {
            new(CompanyRefA, [Finance, Sales], 25, Array.Empty<LicenseFeatureEntitlement?>()) { SubjectReference = SubjectA }
        }
    };

    private static LicensePayload Cloud() => Dedicated() with
    {
        LicenseKind = LicensePayload.KindTerm,
        ExpiresAtUtc = ContractEnd,
        DeploymentModel = LicenseDeploymentModels.Cloud,
        Subjects = new LicenseSubjectEntitlement?[]
        {
            new(SubjectA, LicenseSubjectKinds.Legal, [Finance, Sales],
                [
                    new LicenseModuleTerm(Finance) { AccessUntil = LicenseOptionalDate.At(FinanceEnd) },
                    new LicenseModuleTerm(Sales) { AccessUntil = LicenseOptionalDate.At(ContractEnd) }
                ],
                Array.Empty<LicenseFeatureEntitlement?>())
        }
    };

    private static LicensePayload CloudTwoSubjects() => Cloud() with
    {
        Subjects = new LicenseSubjectEntitlement?[]
        {
            Cloud().Subjects![0],
            new(SubjectB, LicenseSubjectKinds.Legal, [Inventory],
                [new LicenseModuleTerm(Inventory) { AccessUntil = LicenseOptionalDate.At(ContractEnd) }],
                Array.Empty<LicenseFeatureEntitlement?>())
        },
        CompanyEntitlements = new CompanyLicenseEntitlement?[]
        {
            new(CompanyRefA, [Finance, Sales], 25, Array.Empty<LicenseFeatureEntitlement?>()) { SubjectReference = SubjectA },
            new(CompanyRefB, [Inventory], 5, Array.Empty<LicenseFeatureEntitlement?>()) { SubjectReference = SubjectB }
        }
    };

    // ------------------------------------------------------------------ fixtures

    private sealed class MutableTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class AcceptingValidator(LicensePayload payload) : ICustomerLicenseEnvelopeValidator
    {
        public Task<LicenseValidationResult> ValidateAsync(
            LicenseEnvelope envelope, string localInstallationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(LicenseValidationResult.Ok(LicenseStatus.Valid, payload));
    }

    private sealed class ChainValidator(LicenseEnvelopeValidator inner) : ICustomerLicenseEnvelopeValidator
    {
        public Task<LicenseValidationResult> ValidateAsync(
            LicenseEnvelope envelope, string localInstallationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(inner.Validate(envelope, localInstallationId));
    }

    private sealed class ValidIdentityProof : IInstallationIdentityProofVerifier
    {
        public Task<InstallationIdentityProofStatus> VerifyAsync(
            Domain.InstallationIdentity identity, CancellationToken cancellationToken = default) =>
            Task.FromResult(InstallationIdentityProofStatus.Valid);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ECDsa _key;
        private readonly bool _enabled;
        private readonly MutableTime _time = new(Now);
        private readonly Fixture? _root;
        private ICustomerLicenseEnvelopeValidator? _validatorOverride;

        public Fixture(ECDsa key, bool enabled, string mode)
        {
            _key = key;
            _enabled = enabled;
            Mode = mode;
            Database = new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                .Options);
            Database.InstallationIdentities.Add(new Domain.InstallationIdentity
            {
                InstallationId = InstallationId,
                KeyId = "key-123",
                KeyVersion = 1,
                ProviderName = "Microsoft Platform Crypto Provider",
                AssuranceLevel = Domain.InstallationIdentity.AssuranceHardwareTpm,
                OsInstallationMarkerDigest = new string('a', 64),
                PublicKeyFingerprint = new string('b', 64),
                PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(new byte[] { 1, 2, 3 }),
                State = Domain.InstallationIdentity.StateCurrent
            });
            Database.SaveChanges();
        }

        private Fixture(Fixture root, bool enabled, DateTimeOffset now, ICustomerLicenseEnvelopeValidator? validator)
        {
            _root = root;
            _key = root._key;
            _enabled = enabled;
            Mode = root.Mode;
            Database = root.Database;
            _time = new MutableTime(now);
            _validatorOverride = validator;
        }

        public string Mode { get; }

        public Data.DatabaseContext Database { get; }

        public ICustomerLicenseEnvelopeValidator OverrideValidator
        {
            set => _validatorOverride = value;
        }

        /// <summary>Same database and key, different switch value (simulates a rollback or a later enablement).</summary>
        public Fixture WithFlag(bool enabled) => new(_root ?? this, enabled, _time.Now, _validatorOverride);

        public Fixture AtTime(DateTimeOffset now) => new(_root ?? this, _enabled, now, _validatorOverride);

        public Fixture WithValidator(ICustomerLicenseEnvelopeValidator validator) =>
            new(_root ?? this, _enabled, _time.Now, validator);

        public LicenseEnvelope Sign(LicensePayload payload)
        {
            var json = CanonicalJson.SerializePayload(payload);
            var signature = _key.SignData(
                Encoding.UTF8.GetBytes(json),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return new LicenseEnvelope(
                LicenseAlgorithms.CurrentFormatVersion, Kid, LicenseAlgorithms.EcdsaP256Sha256, json,
                Convert.ToBase64String(signature));
        }

        private ICustomerLicenseEnvelopeValidator Validator() =>
            _validatorOverride ?? new ChainValidator(new LicenseEnvelopeValidator(
                new StaticTrustedKeyResolver(
                    [new TrustedPublicKey(Kid, LicenseAlgorithms.EcdsaP256Sha256, _key.ExportSubjectPublicKeyInfo())]),
                new EcdsaP256Sha256Verifier(),
                new LicenseEvaluator(_time),
                new SubjectEntitlementEnforcementPolicy(_enabled, Mode)));

        private IOptions<SubjectEntitlementEnforcementOptions> Flag() =>
            Options.Create(new SubjectEntitlementEnforcementOptions { Enabled = _enabled });

        public Task<CustomerLicenseImportResult> ImportAsync(LicenseEnvelope envelope) =>
            new CustomerLicenseImportService(
                Database, Validator(), new ValidIdentityProof(), _time,
                NullLogger<CustomerLicenseImportService>.Instance, Flag())
                .ImportAsync(JsonSerializer.Serialize(envelope, JsonOptions), InstallationId, null);

        public ICustomerLicenseRuntimeEvaluator CreateEvaluator() =>
            new CustomerLicenseRuntimeEvaluator(
                Database, Validator(), NullLogger<CustomerLicenseRuntimeEvaluator>.Instance, Flag());

        public Task<CustomerLicenseRuntimeResult> EvaluateAsync() => CreateEvaluator().EvaluateCurrentAsync(InstallationId);

        public ValueTask DisposeAsync() => _root is null ? Database.DisposeAsync() : ValueTask.CompletedTask;
    }

    private sealed class StubEvaluator : ICustomerLicenseRuntimeEvaluator
    {
        public CustomerLicenseRuntimeResult Result { get; set; } = CustomerLicenseRuntimeResult.Rejected("license_missing");

        public Task<CustomerLicenseRuntimeResult> EvaluateCurrentAsync(
            string localInstallationId, CancellationToken cancellationToken = default) => Task.FromResult(Result);
    }

    private sealed class ModuleFixture : IAsyncDisposable
    {
        public ModuleFixture(DateTimeOffset now)
        {
            Time = new MutableTime(now);
            Database = new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                .Options);
            Service = new CompanyModuleActivationService(
                Database,
                Evaluator,
                Options.Create(new CustomerProvisioningSettings { InstallationId = InstallationId }),
                Time,
                NullLogger<CompanyModuleActivationService>.Instance,
                Options.Create(new LicenseRuntimeGateOptions()));
        }

        public MutableTime Time { get; }

        public Data.DatabaseContext Database { get; }

        public StubEvaluator Evaluator { get; } = new();

        public CompanyModuleActivationService Service { get; }

        public Domain.Company AddCompany(
            string reference, string[] activatedModules, string installationId = InstallationId, string suffix = "")
        {
            var company = new Domain.Company { Name = "شرکت آزمون " + suffix, IsActive = true };
            Database.Add(company);
            Database.CompanySetupRecords.Add(new Domain.CompanySetupRecord
            {
                CompanyId = company.Id,
                CompanyReference = reference,
                InstallationId = installationId,
                CreatedAtUtc = DateTime.UtcNow,
            });
            foreach (var module in activatedModules)
            {
                Database.CompanyModuleActivations.Add(new Domain.CompanyModuleActivation
                {
                    CompanyId = company.Id,
                    SubsystemCode = module,
                    IsEnabled = true,
                    Source = Domain.CompanyModuleActivationSources.Provisioning,
                    CreatedAtUtc = DateTime.UtcNow,
                    UpdatedAtUtc = DateTime.UtcNow,
                });
            }

            return company;
        }

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }

    private sealed class SeatFixture : IAsyncDisposable
    {
        public SeatFixture()
        {
            Database = new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                .Options);
        }

        public Data.DatabaseContext Database { get; }

        public Domain.Company AddCompany(string reference)
        {
            var company = new Domain.Company { Name = "شرکت آزمون", IsActive = true };
            Database.Add(company);
            Database.CompanySetupRecords.Add(new Domain.CompanySetupRecord
            {
                CompanyId = company.Id,
                CompanyReference = reference,
                InstallationId = InstallationId,
                CreatedAtUtc = DateTime.UtcNow,
            });
            return company;
        }

        public void AddMember(Domain.Company company, string username)
        {
            var user = new Domain.User($"{username}@example.test")
            {
                Username = username,
                IsActive = true,
                Password = "placeholder-not-a-secret",
            };
            Database.Add(user);
            Database.UserCompanyMemberships.Add(new Domain.UserCompanyMembership
            {
                UserId = user.Id,
                CompanyId = company.Id,
                Company = company,
                IsActive = true,
            });
        }

        public ICompanySeatEnforcementService Service(LicensePayload payload) =>
            new CompanySeatEnforcementService(
                Database,
                new FixedState(new LicenseRuntimeStateSnapshot(
                    LicenseRuntimeState.Active, LicenseDeploymentModes.Dedicated, LicenseStatus.Valid, null, payload, Now)),
                Options.Create(new CompanySeatEnforcementOptions { Enabled = true }));

        public ValueTask DisposeAsync() => Database.DisposeAsync();

        private sealed class FixedState(LicenseRuntimeStateSnapshot snapshot) : ILicenseRuntimeStateService
        {
            public Task<LicenseRuntimeStateSnapshot> ResolveAsync(CancellationToken cancellationToken = default) =>
                Task.FromResult(snapshot);
        }
    }
}
