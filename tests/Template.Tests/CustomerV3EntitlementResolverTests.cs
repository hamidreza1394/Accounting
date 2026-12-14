using Faranou.Licensing.Contracts;
using Infrastructure.Provisioning;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Template.Tests;

/// <summary>
/// D-137 stage 2: the resolver evaluates a stored payload v3 only through the server-side
/// <see cref="Domain.CompanySetupRecord"/> mapping and the pure Policy. v3 is still rejected by the
/// existing resolver entry points, structural Runtime validation and the supported-version check.
/// </summary>
public sealed class CustomerV3EntitlementResolverTests
{
    private const string InstallationId = "installation-0001";
    private const string LicenseId = "lic-00000003";
    private const string SubjectA = "subject-0001";
    private const string SubjectB = "subject-0002";
    private const string CompanyRefA = "company-0001";
    private const string CompanyRefB = "company-0002";
    private static readonly DateTimeOffset Issued = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ContractEnd = new(2027, 12, 31, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset FinanceEnd = new(2027, 6, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2027, 1, 15, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task V3License_WithMappedCompany_AllowsAllocatedModuleAndFeature()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany(CompanyRefA);
        fixture.AddInstalled(DedicatedPayload());
        await fixture.Database.SaveChangesAsync();

        var module = await CustomerCompanyEntitlementResolver.EvaluateCompanyModuleV3Async(
            fixture.Database, InstallationId, LicenseId, company.Id, LicenseSubsystemCodes.Finance, Now, default);
        var feature = await CustomerCompanyEntitlementResolver.EvaluateCompanyFeatureV3Async(
            fixture.Database, InstallationId, LicenseId, company.Id, "finance.budgeting", Now, null, default);

        Assert.True(module.Allowed, module.DenyCode);
        Assert.True(feature.Allowed, feature.DenyCode);
    }

    [Fact]
    public async Task V3License_CompaniesOfDifferentSubjects_CannotUseEachOthersRights()
    {
        await using var fixture = new Fixture();
        var companyA = fixture.AddCompany(CompanyRefA);
        var companyB = fixture.AddCompany(CompanyRefB);
        fixture.AddInstalled(DedicatedPayload());
        await fixture.Database.SaveChangesAsync();

        var bUsesFinance = await CustomerCompanyEntitlementResolver.EvaluateCompanyModuleV3Async(
            fixture.Database, InstallationId, LicenseId, companyB.Id, LicenseSubsystemCodes.Finance, Now, default);
        var aUsesInventory = await CustomerCompanyEntitlementResolver.EvaluateCompanyModuleV3Async(
            fixture.Database, InstallationId, LicenseId, companyA.Id, LicenseSubsystemCodes.Inventory, Now, default);
        var bUsesInventory = await CustomerCompanyEntitlementResolver.EvaluateCompanyModuleV3Async(
            fixture.Database, InstallationId, LicenseId, companyB.Id, LicenseSubsystemCodes.Inventory, Now, default);

        Assert.False(bUsesFinance.Allowed);
        Assert.Equal(LicensePayloadV3ErrorCodes.ModuleNotAllocatedToCompany, bUsesFinance.DenyCode);
        Assert.False(aUsesInventory.Allowed);
        Assert.True(bUsesInventory.Allowed, bUsesInventory.DenyCode);
    }

    [Fact]
    public async Task V3License_CloudModuleExpiry_IsEvaluatedPerModule()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany(CompanyRefA);
        fixture.AddInstalled(CloudPayload());
        await fixture.Database.SaveChangesAsync();

        var before = await CustomerCompanyEntitlementResolver.EvaluateCompanyModuleV3Async(
            fixture.Database, InstallationId, LicenseId, company.Id, LicenseSubsystemCodes.Finance, FinanceEnd.AddDays(-1), default);
        var after = await CustomerCompanyEntitlementResolver.EvaluateCompanyModuleV3Async(
            fixture.Database, InstallationId, LicenseId, company.Id, LicenseSubsystemCodes.Finance, FinanceEnd.AddDays(1), default);

        Assert.True(before.Allowed, before.DenyCode);
        Assert.False(after.Allowed);
        Assert.Equal(LicensePayloadV3ErrorCodes.ModuleSubscriptionExpired, after.DenyCode);
    }

    [Fact]
    public async Task UnmappedCompany_IsDenied_EvenWhenAReferenceExistsInTheLicense()
    {
        await using var fixture = new Fixture();
        var unmapped = new Domain.Company { Name = "شرکت بدون نگاشت", IsActive = true };
        fixture.Database.Add(unmapped);
        fixture.AddInstalled(DedicatedPayload());
        await fixture.Database.SaveChangesAsync();

        var decision = await CustomerCompanyEntitlementResolver.EvaluateCompanyModuleV3Async(
            fixture.Database, InstallationId, LicenseId, unmapped.Id, LicenseSubsystemCodes.Finance, Now, default);

        Assert.False(decision.Allowed);
        Assert.Equal("company_not_entitled", decision.DenyCode);
    }

    [Fact]
    public async Task MappingOfAnotherInstallation_IsDenied()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany(CompanyRefA, installationId: "installation-other");
        fixture.AddInstalled(DedicatedPayload());
        await fixture.Database.SaveChangesAsync();

        var decision = await CustomerCompanyEntitlementResolver.EvaluateCompanyModuleV3Async(
            fixture.Database, InstallationId, LicenseId, company.Id, LicenseSubsystemCodes.Finance, Now, default);

        Assert.False(decision.Allowed);
        Assert.Equal("company_not_entitled", decision.DenyCode);
    }

    [Fact]
    public async Task MappedReferenceMissingFromLicense_IsDenied()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany("company-not-in-license");
        fixture.AddInstalled(DedicatedPayload());
        await fixture.Database.SaveChangesAsync();

        var decision = await CustomerCompanyEntitlementResolver.EvaluateCompanyModuleV3Async(
            fixture.Database, InstallationId, LicenseId, company.Id, LicenseSubsystemCodes.Finance, Now, default);

        Assert.False(decision.Allowed);
        Assert.Equal("company_not_entitled", decision.DenyCode);
    }

    [Fact]
    public async Task SupersededLicense_AndUnknownLicenseId_AreDenied()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany(CompanyRefA);
        fixture.AddInstalled(DedicatedPayload(), state: Domain.InstalledLicense.StateSuperseded);
        await fixture.Database.SaveChangesAsync();

        var superseded = await CustomerCompanyEntitlementResolver.EvaluateCompanyModuleV3Async(
            fixture.Database, InstallationId, LicenseId, company.Id, LicenseSubsystemCodes.Finance, Now, default);
        var missing = await CustomerCompanyEntitlementResolver.EvaluateCompanyModuleV3Async(
            fixture.Database, InstallationId, "lic-unknown", company.Id, LicenseSubsystemCodes.Finance, Now, default);

        Assert.Equal("license_invalid", superseded.DenyCode);
        Assert.Equal("license_invalid", missing.DenyCode);
    }

    [Fact]
    public async Task StructurallyInvalidV3_IsDenied()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany(CompanyRefA);
        // Company allocated from a Subject that does not exist: structurally invalid (company_subject_unknown).
        var invalid = DedicatedPayload() with
        {
            CompanyEntitlements = new CompanyLicenseEntitlement?[]
            {
                new(CompanyRefA, [LicenseSubsystemCodes.Finance], 25, []) { SubjectReference = "subject-ghost" }
            }
        };
        fixture.AddInstalled(invalid);
        await fixture.Database.SaveChangesAsync();

        var decision = await CustomerCompanyEntitlementResolver.EvaluateCompanyModuleV3Async(
            fixture.Database, InstallationId, LicenseId, company.Id, LicenseSubsystemCodes.Finance, Now, default);

        Assert.False(decision.Allowed);
        Assert.Equal("license_invalid", decision.DenyCode);
    }

    [Fact]
    public async Task LicenseInstalledForAnotherInstallation_OrWithMismatchedPayloadBinding_IsDenied()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany(CompanyRefA);
        // Row says this installation, but the signed payload is bound to another one.
        fixture.AddInstalled(DedicatedPayload() with { InstallationId = "installation-other" });
        await fixture.Database.SaveChangesAsync();

        var mismatch = await CustomerCompanyEntitlementResolver.EvaluateCompanyModuleV3Async(
            fixture.Database, InstallationId, LicenseId, company.Id, LicenseSubsystemCodes.Finance, Now, default);
        var otherInstallation = await CustomerCompanyEntitlementResolver.EvaluateCompanyModuleV3Async(
            fixture.Database, "installation-other", LicenseId, company.Id, LicenseSubsystemCodes.Finance, Now, default);

        Assert.Equal("license_invalid", mismatch.DenyCode);
        Assert.False(otherInstallation.Allowed);
    }

    [Fact]
    public async Task Feature_ThroughResolver_FollowsModuleExpiryAndCountLimit()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany(CompanyRefA);
        fixture.AddInstalled(CloudPayload());
        await fixture.Database.SaveChangesAsync();

        var active = await CustomerCompanyEntitlementResolver.EvaluateCompanyFeatureV3Async(
            fixture.Database, InstallationId, LicenseId, company.Id, "finance.budgeting", FinanceEnd.AddDays(-1), null, default);
        var expired = await CustomerCompanyEntitlementResolver.EvaluateCompanyFeatureV3Async(
            fixture.Database, InstallationId, LicenseId, company.Id, "finance.budgeting", FinanceEnd.AddDays(1), null, default);
        var notAllocated = await CustomerCompanyEntitlementResolver.EvaluateCompanyFeatureV3Async(
            fixture.Database, InstallationId, LicenseId, company.Id, "inventory.warehouses", Now, 1, default);

        Assert.True(active.Allowed, active.DenyCode);
        Assert.Equal(LicensePayloadV3ErrorCodes.ModuleSubscriptionExpired, expired.DenyCode);
        Assert.False(notAllocated.Allowed);
    }

    [Fact]
    public async Task V3License_StaysRejectedByExistingResolverEntryPointsAndRuntimeValidation()
    {
        await using var fixture = new Fixture();
        fixture.AddInstalled(DedicatedPayload());
        await fixture.Database.SaveChangesAsync();
        var payload = DedicatedPayload();

        var viaV2Resolver = await CustomerCompanyEntitlementResolver.ResolveCurrentLicensePayloadAsync(
            fixture.Database, InstallationId, LicenseId, default);
        var viaLegacyResolver = await CustomerCompanyEntitlementResolver.ResolveCurrentLegacyLicensePayloadAsync(
            fixture.Database, InstallationId, default);

        Assert.Null(viaV2Resolver);
        Assert.Null(viaLegacyResolver);
        Assert.False(LicensePayload.IsSupportedFormatVersion(payload.FormatVersion));
        Assert.NotEmpty(StructuralValidation.ValidatePayload(payload));
        Assert.False(CustomerCompanyEntitlementResolver.AreSubsystemsEntitled(
            payload, CompanyRefA, [LicenseSubsystemCodes.Finance]));
    }

    [Fact]
    public async Task V2License_IsStillResolvedByTheExistingResolver_AndNotByTheV3Path()
    {
        await using var fixture = new Fixture();
        var company = fixture.AddCompany(CompanyRefA);
        var v2 = new LicensePayload(2, "lic-00000002", InstallationId, "faranou-accounting", LicensePayload.KindTerm,
            Issued, null, ContractEnd, 30, 1, new LicenseLimits(3, Array.Empty<string>()))
        {
            CompanyEntitlements = new CompanyLicenseEntitlement?[] { new(CompanyRefA, [LicenseSubsystemCodes.Finance], 5, []) }
        };
        fixture.AddInstalled(v2, licenseId: "lic-00000002");
        await fixture.Database.SaveChangesAsync();

        var resolved = await CustomerCompanyEntitlementResolver.ResolveCurrentLicensePayloadAsync(
            fixture.Database, InstallationId, "lic-00000002", default);
        var v3Path = await CustomerCompanyEntitlementResolver.EvaluateCompanyModuleV3Async(
            fixture.Database, InstallationId, "lic-00000002", company.Id, LicenseSubsystemCodes.Finance, Now, default);

        Assert.NotNull(resolved);
        Assert.True(CustomerCompanyEntitlementResolver.AreSubsystemsEntitled(resolved, CompanyRefA, [LicenseSubsystemCodes.Finance]));
        Assert.False(v3Path.Allowed);
        Assert.Equal("license_invalid", v3Path.DenyCode);
    }

    // ---------- fixtures ----------

    private static LicensePayload DedicatedPayload() => Build(
        LicenseDeploymentModels.Dedicated, LicensePayload.KindPerpetual, null,
        [
            new LicenseSubjectEntitlement(SubjectA, LicenseSubjectKinds.Legal, [LicenseSubsystemCodes.Finance],
                [DedicatedTerm(LicenseSubsystemCodes.Finance)], [Budgeting()]),
            new LicenseSubjectEntitlement(SubjectB, LicenseSubjectKinds.Individual, [LicenseSubsystemCodes.Inventory],
                [DedicatedTerm(LicenseSubsystemCodes.Inventory)], Array.Empty<LicenseFeatureEntitlement?>())
        ]);

    private static LicensePayload CloudPayload() => Build(
        LicenseDeploymentModels.Cloud, LicensePayload.KindTerm, ContractEnd,
        [
            new LicenseSubjectEntitlement(SubjectA, LicenseSubjectKinds.Legal, [LicenseSubsystemCodes.Finance],
                [new LicenseModuleTerm(LicenseSubsystemCodes.Finance) { AccessUntil = LicenseOptionalDate.At(FinanceEnd) }], [Budgeting()]),
            new LicenseSubjectEntitlement(SubjectB, LicenseSubjectKinds.Individual, [LicenseSubsystemCodes.Inventory],
                [new LicenseModuleTerm(LicenseSubsystemCodes.Inventory) { AccessUntil = LicenseOptionalDate.At(ContractEnd) }],
                Array.Empty<LicenseFeatureEntitlement?>())
        ]);

    private static LicensePayload Build(string deployment, string kind, DateTimeOffset? expires, LicenseSubjectEntitlement?[] subjects)
        => new(3, LicenseId, InstallationId, "faranou-accounting", kind, Issued, Issued, expires, 0, 1,
            new LicenseLimits(3, Array.Empty<string>()))
        {
            DeploymentModel = deployment,
            Subjects = subjects,
            CompanyEntitlements = new CompanyLicenseEntitlement?[]
            {
                new(CompanyRefA, [LicenseSubsystemCodes.Finance], 25, new LicenseFeatureEntitlement?[] { Budgeting() }) { SubjectReference = SubjectA },
                new(CompanyRefB, [LicenseSubsystemCodes.Inventory], 5, Array.Empty<LicenseFeatureEntitlement?>()) { SubjectReference = SubjectB }
            }
        };

    private static LicenseFeatureEntitlement Budgeting() =>
        new("finance.budgeting", LicenseFeatureValueTypes.Enabled, Enabled: true);

    private static LicenseModuleTerm DedicatedTerm(string code) => new(code)
    {
        SupportUntil = LicenseOptionalDate.Null,
        UpdatesUntil = LicenseOptionalDate.Null
    };

    private sealed class Fixture : IAsyncDisposable
    {
        public Fixture()
        {
            Database = new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options);
        }

        public Data.DatabaseContext Database { get; }

        public Domain.Company AddCompany(string reference, string installationId = InstallationId)
        {
            var company = new Domain.Company { Name = "شرکت آزمون", IsActive = true };
            Database.Add(company);
            Database.CompanySetupRecords.Add(new Domain.CompanySetupRecord
            {
                CompanyId = company.Id,
                CompanyReference = reference,
                InstallationId = installationId,
                CreatedAtUtc = DateTime.UtcNow,
            });
            return company;
        }

        public void AddInstalled(
            LicensePayload payload,
            string? licenseId = null,
            string state = Domain.InstalledLicense.StateCurrent)
        {
            Database.InstalledLicenses.Add(new Domain.InstalledLicense
            {
                InstallationIdentityId = Guid.NewGuid(),
                InstallationId = InstallationId,
                LicenseId = licenseId ?? LicenseId,
                Sequence = 1,
                FormatVersion = payload.FormatVersion,
                Kid = "kid-test",
                Algorithm = "ES256",
                PayloadJson = CanonicalJson.SerializePayload(payload),
                SignatureBase64 = "AA==",
                EnvelopeJson = "{}",
                PayloadDigest = "digest",
                State = state,
            });
        }

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }
}
