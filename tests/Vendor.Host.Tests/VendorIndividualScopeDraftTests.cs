using System.Security.Cryptography;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence.Domain;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// PR-2 of D-141: Vendor drafts and builds a v3 payload for an individual customer without Company fields.
/// The server owns scopeReference; the Vendor v3 issuance gate stays closed. No database is needed.
/// </summary>
public sealed class VendorIndividualScopeDraftTests
{
    private static readonly DateTimeOffset ValidFrom = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset IssuedAt = new(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SupportUntil = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset CloudAccessEnd = new(2027, 6, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset CloudContractEnd = new(2027, 12, 31, 0, 0, 0, TimeSpan.Zero);
    private const string Legal = "subject-0001";
    private const string Individual = "subject-0002";
    private const string Individual2 = "subject-0003";

    private readonly Guid _customerId = Guid.NewGuid();

    private List<VendorLicenseSubject> Stored() =>
    [
        StoredSubject(Legal, LicenseSubjectKinds.Legal),
        StoredSubject(Individual, LicenseSubjectKinds.Individual),
        StoredSubject(Individual2, LicenseSubjectKinds.Individual)
    ];

    [Fact]
    public void IndividualOnlyDedicatedDraftAutoCreatesOneServerGeneratedScope()
    {
        var input = DedicatedIndividual(scopeMaxUsers: 4);

        Assert.True(Normalize([input], [], LicenseDeploymentModels.Dedicated, null, out var json, out var error), error);

        Assert.True(VendorLicenseCompanyDraft.TryParse(json, out var draft));
        Assert.Empty(draft!.Companies);
        var scope = Assert.Single(draft.Scopes!);
        Assert.True(Guid.TryParseExact(scope.ScopeReference, "D", out _));
        Assert.Equal(Individual, scope.SubjectReference);
        Assert.Equal(LicenseScopeKinds.Individual, scope.ScopeKind);
        Assert.Equal(4, scope.MaxUsers);
    }

    [Fact]
    public void IndividualOnlyCloudDraftNormalizes()
    {
        var input = CloudIndividual(scopeMaxUsers: 2);

        Assert.True(Normalize([input], [], LicenseDeploymentModels.Cloud, null, out var json, out var error,
            validUntil: CloudContractEnd), error);

        Assert.True(VendorLicenseCompanyDraft.TryParse(json, out var draft));
        Assert.Single(draft!.Scopes!);
    }

    [Fact]
    public void IndividualWithModulesAndNoAllocationNeedsMaxUsers()
    {
        Assert.False(Normalize([DedicatedIndividual(scopeMaxUsers: null)], [], LicenseDeploymentModels.Dedicated,
            null, out _, out var error));
        Assert.Equal("invalid_v3_scope_allocation", error);
    }

    [Fact]
    public void ScopesAreRejectedWhenTheCallerDoesNotEnableThem()
    {
        var scope = new VendorScopeDraftInput(Individual, null, "s", ["finance"], 3, []);
        Assert.False(VendorV3LicenseDraft.TryNormalize(
            [DedicatedIndividual(null)], [], _customerId, Stored(), LicenseDeploymentModels.Dedicated, 1,
            ValidFrom, null, null, null, out _, out var error, [scope], scopesEnabled: false));
        Assert.Equal("invalid_v3_scope_allocation", error);
    }

    [Fact]
    public void LegalDraftWithCompanyIsUnchangedAndHasNoScopes()
    {
        var legal = Subject(Legal, LicenseSubjectKinds.Legal, ["finance"], null);
        var company = new VendorCompanyDraftInput(null, "co", ["finance"], 5, [], Legal);

        Assert.True(Normalize([legal], [company], LicenseDeploymentModels.Dedicated, null, out var json, out var error), error);

        Assert.True(VendorLicenseCompanyDraft.TryParse(json, out var draft));
        Assert.Null(draft!.Scopes);
        Assert.DoesNotContain("scopes", json!, StringComparison.Ordinal);
        Assert.Single(draft.Companies);
    }

    [Fact]
    public void ScopeOnLegalSubjectIsRejected()
    {
        var legal = Subject(Legal, LicenseSubjectKinds.Legal, ["finance"], null);
        var company = new VendorCompanyDraftInput(null, "co", ["finance"], 5, [], Legal);
        var scope = new VendorScopeDraftInput(Legal, null, "s", ["finance"], 3, []);

        Assert.False(Normalize([legal], [company], LicenseDeploymentModels.Dedicated, null, out _, out var error, [scope]));
        Assert.Equal("invalid_v3_scope_allocation", error);
    }

    [Fact]
    public void ScopeOnUnknownOrForeignSubjectIsRejected()
    {
        var scope = new VendorScopeDraftInput("subject-9999", null, "s", ["finance"], 3, []);
        Assert.False(Normalize([DedicatedIndividual(null)], [], LicenseDeploymentModels.Dedicated, null,
            out _, out var error, [scope]));
        Assert.Equal("invalid_v3_scope_allocation", error);
    }

    [Fact]
    public void OperatorChosenOrUnknownScopeReferenceIsRejected()
    {
        var scope = new VendorScopeDraftInput(Individual, Guid.NewGuid().ToString("D"), "s", ["finance"], 3, []);
        Assert.False(Normalize([DedicatedIndividual(null)], [], LicenseDeploymentModels.Dedicated, null,
            out _, out var error, [scope]));
        Assert.Equal("scope_reference_unknown", error);
    }

    [Fact]
    public void DuplicateScopeReferenceIsRejected()
    {
        Assert.True(Normalize([DedicatedIndividual(3)], [], LicenseDeploymentModels.Dedicated, null, out var first, out _));
        VendorLicenseCompanyDraft.TryParse(first, out var draft);
        var reference = draft!.Scopes![0].ScopeReference;

        var duplicated = new[]
        {
            new VendorScopeDraftInput(Individual, reference, "s", ["finance"], 3, []),
            new VendorScopeDraftInput(Individual, reference, "s", ["finance"], 3, [])
        };
        Assert.False(Normalize([DedicatedIndividual(null)], [], LicenseDeploymentModels.Dedicated, first,
            out _, out var error, duplicated));
        // The same subject cannot hold two scopes (D-141 temporary limit) and the same reference cannot repeat.
        Assert.Contains(error, new[] { "invalid_v3_scope_allocation", "scope_reference_duplicate" });
    }

    [Fact]
    public void ScopeReferenceIsStableAcrossRedraftsAutoAndExplicit()
    {
        Assert.True(Normalize([DedicatedIndividual(3)], [], LicenseDeploymentModels.Dedicated, null, out var first, out _));
        VendorLicenseCompanyDraft.TryParse(first, out var firstDraft);
        var reference = firstDraft!.Scopes![0].ScopeReference;

        Assert.True(Normalize([DedicatedIndividual(7)], [], LicenseDeploymentModels.Dedicated, first, out var second, out var e1), e1);
        VendorLicenseCompanyDraft.TryParse(second, out var secondDraft);
        Assert.Equal(reference, secondDraft!.Scopes![0].ScopeReference);
        Assert.Equal(7, secondDraft.Scopes[0].MaxUsers);

        var explicitScope = new VendorScopeDraftInput(Individual, reference, "s", ["finance"], 9, []);
        Assert.True(Normalize([DedicatedIndividual(null)], [], LicenseDeploymentModels.Dedicated, second,
            out var third, out var e2, [explicitScope]), e2);
        VendorLicenseCompanyDraft.TryParse(third, out var thirdDraft);
        Assert.Equal(reference, thirdDraft!.Scopes![0].ScopeReference);

        var withoutReference = new VendorScopeDraftInput(Individual, null, "s", ["finance"], 9, []);
        Assert.True(Normalize([DedicatedIndividual(null)], [], LicenseDeploymentModels.Dedicated, third,
            out var fourth, out var e3, [withoutReference]), e3);
        VendorLicenseCompanyDraft.TryParse(fourth, out var fourthDraft);
        Assert.Equal(reference, fourthDraft!.Scopes![0].ScopeReference);
    }

    [Fact]
    public void OldDraftJsonWithoutScopesStillParses()
    {
        var old = $$"""{"companies":[],"formatVersion":3,"subjects":[{"subjectReference":"{{Legal}}","subjectKind":"legal"}]}""";
        Assert.True(VendorLicenseCompanyDraft.TryParse(old, out var draft));
        Assert.Null(draft!.Scopes);
        Assert.Null(VendorLicenseCompanyDraft.ScopesToResponse(old));
    }

    [Fact]
    public void ReduceKeepsOnlyScopeIdentity()
    {
        Assert.True(Normalize([DedicatedIndividual(3)], [], LicenseDeploymentModels.Dedicated, null, out var json, out _));
        VendorLicenseCompanyDraft.TryParse(json, out var draft);
        var reduced = VendorLicenseCompanyDraft.Reduce(json!);
        VendorLicenseCompanyDraft.TryParse(reduced, out var reducedDraft);
        var scope = Assert.Single(reducedDraft!.Scopes!);
        Assert.Equal(draft!.Scopes![0].ScopeReference, scope.ScopeReference);
        Assert.Null(scope.Modules);
        Assert.Null(scope.MaxUsers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IndividualDraftBuildsSignedPayloadThatPassesContractValidationAndScopePolicy(bool cloud)
    {
        var model = cloud ? LicenseDeploymentModels.Cloud : LicenseDeploymentModels.Dedicated;
        var input = cloud ? CloudIndividual(5) : DedicatedIndividual(5);
        Assert.True(Normalize([input], [], model, null, out var json, out var error,
            validUntil: cloud ? CloudContractEnd : null), error);

        var license = new VendorLicense
        {
            Id = Guid.NewGuid(), CustomerId = _customerId, InstallationId = Guid.NewGuid(),
            LicenseNumber = "LIC-V3-IND", ProductCode = "faranou-accounting", Status = "Draft",
            LicenseKind = cloud ? LicensePayload.KindTerm : LicensePayload.KindPerpetual, MaxCompanies = 1,
            SubsystemsJson = "[]", GraceDays = 0, LastIssuedSequence = 0, ValidFromUtc = ValidFrom,
            ValidUntilUtc = cloud ? CloudContractEnd : null, CompanyEntitlementsDraftJson = json
        };
        var installation = new VendorInstallation
        { InstallationCode = "INS-TEST-0001",
            Id = license.InstallationId!.Value, CustomerId = _customerId, Status = "Active",
            DeploymentType = cloud ? "Cloud" : "Dedicated"
        };
        Assert.True(VendorLicensePayloadBuilder.TryBuild(license, installation, IssuedAt, out var payload, out error, Stored()), error);

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var created = await new VendorLicenseEnvelopeFactory(new SigningProvider(key))
            .CreateAsync(payload!, TestContext.Current.CancellationToken);
        Assert.True(created.Succeeded, created.ErrorCode);

        Assert.True(CanonicalJson.TryParsePayload(created.Envelope!.PayloadJson, out var parsed, out var parseError), parseError);
        Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(parsed!));
        Assert.Empty(parsed!.CompanyEntitlements!);
        var scope = Assert.Single(parsed.ScopeEntitlements!)!;
        Assert.Equal(LicenseScopeKinds.Individual, scope.ScopeKind);
        Assert.Contains("\"scopeEntitlements\"", created.Envelope.PayloadJson, StringComparison.Ordinal);

        var now = cloud ? CloudAccessEnd.AddDays(-30) : IssuedAt.AddDays(1);
        var decision = EntitlementPolicyEngine.EvaluateScopeModuleV3(parsed!, scope.ScopeReference, "finance", now);
        Assert.True(decision.Allowed, decision.DenyCode);
    }

    [Fact]
    public void GateStillBlocksIndividualV3Draft()
    {
        Assert.True(Normalize([DedicatedIndividual(3)], [], LicenseDeploymentModels.Dedicated, null, out var json, out _));
        Assert.True(VendorLicenseCompanyDraft.IsV3(json));
        Assert.Equal("customer_enforcement_not_ready", VendorV3IssuanceGate.Validate(VendorLicenseCompanyDraft.IsV3(json)));
    }


    [Fact]
    public void ScopeReferenceCannotBeMovedToAnotherSubject()
    {
        Assert.True(Normalize([DedicatedIndividual(3)], [], LicenseDeploymentModels.Dedicated, null, out var first, out _));
        VendorLicenseCompanyDraft.TryParse(first, out var draft);
        var moved = new VendorScopeDraftInput(Individual2, draft!.Scopes![0].ScopeReference, "s", ["finance"], 3, []);
        var second = Subject(Individual2, LicenseSubjectKinds.Individual, ["finance"], null);

        Assert.False(Normalize([DedicatedIndividual(null), second], [], LicenseDeploymentModels.Dedicated, first,
            out _, out var error, [moved]));
        Assert.Equal("scope_reference_unknown", error);
    }

    [Fact]
    public void ScopeMaxUsersThatWouldBeIgnoredIsRejected()
    {
        // Legal subject.
        var legal = Subject(Legal, LicenseSubjectKinds.Legal, ["finance"], 3);
        var company = new VendorCompanyDraftInput(null, "co", ["finance"], 5, [], Legal);
        Assert.False(Normalize([legal], [company], LicenseDeploymentModels.Dedicated, null, out _, out var e1));
        Assert.Equal("invalid_v3_scope_allocation", e1);

        // Individual with only trade_import (no scope can be created).
        var tradeOnly = Subject(Individual, LicenseSubjectKinds.Individual, [LicenseSubsystemCodes.TradeImport], 3);
        Assert.False(Normalize([tradeOnly], [], LicenseDeploymentModels.Dedicated, null, out _, out var e2));
        Assert.Equal("invalid_v3_scope_allocation", e2);

        // Individual that already has a Company allocation.
        var withCompany = new VendorCompanyDraftInput(null, "co", ["finance"], 5, [], Individual);
        Assert.False(Normalize([DedicatedIndividual(3)], [withCompany], LicenseDeploymentModels.Dedicated, null,
            out _, out var e3));
        Assert.Equal("invalid_v3_scope_allocation", e3);

        // Individual that already has an explicit scope.
        var explicitScope = new VendorScopeDraftInput(Individual, null, "s", ["finance"], 3, []);
        Assert.False(Normalize([DedicatedIndividual(3)], [], LicenseDeploymentModels.Dedicated, null,
            out _, out var e4, [explicitScope]));
        Assert.Equal("invalid_v3_scope_allocation", e4);
    }

    [Fact]
    public void MaxUsersCeilingCoversCompaniesScopesAndAutoScopeLimits()
    {
        var company = new VendorCompanyDraftInput(null, "co", ["finance"], 10, [], Legal);
        var scope = new VendorScopeDraftInput(Individual, null, "s", ["finance"], 10, []);
        var subject = DedicatedIndividual(10);
        Assert.False(VendorV3LicenseDraft.ExceedsMaxUsersCeiling([company], [scope], [subject], 10));
        Assert.False(VendorV3LicenseDraft.ExceedsMaxUsersCeiling(null, null, null, 10));
        Assert.True(VendorV3LicenseDraft.ExceedsMaxUsersCeiling([company with { MaxUsers = 11 }], null, null, 10));
        Assert.True(VendorV3LicenseDraft.ExceedsMaxUsersCeiling(null, [scope with { MaxUsers = 11 }], null, 10));
        Assert.True(VendorV3LicenseDraft.ExceedsMaxUsersCeiling(null, null, [DedicatedIndividual(11)], 10));
    }

    [Fact]
    public void AutoScopeStripsTradeImportButKeepsOtherModulesAndFeatures()
    {
        var feature = new LicenseFeatureEntitlement("finance.budgeting", LicenseFeatureValueTypes.Enabled, Enabled: true);
        var input = new VendorSubjectDraftInput(
            Individual, LicenseSubjectKinds.Individual, Individual, ["finance", LicenseSubsystemCodes.TradeImport],
            new[] { "finance", LicenseSubsystemCodes.TradeImport }.Select(code => new VendorModuleTermInput(
                code, SupportUntilUtc: SupportUntil, SupportUntilSpecified: true, UpdatesUntilSpecified: true)).ToArray(),
            [feature], 4);

        Assert.True(Normalize([input], [], LicenseDeploymentModels.Dedicated, null, out var json, out var error), error);

        VendorLicenseCompanyDraft.TryParse(json, out var draft);
        var scope = Assert.Single(draft!.Scopes!);
        Assert.Equal(new[] { "finance" }, scope.Modules!.ToArray());
        Assert.Equal(["finance.budgeting"], scope.Features!.Select(item => item!.Code).ToArray());
        // The purchase itself keeps trade_import (it can still be allocated to a Company later).
        Assert.Contains(LicenseSubsystemCodes.TradeImport, draft.Subjects![0].Modules!);
    }

    [Fact]
    public void IndividualWithOnlyTradeImportCreatesNoScope()
    {
        var tradeOnly = Subject(Individual, LicenseSubjectKinds.Individual, [LicenseSubsystemCodes.TradeImport], null);

        Assert.True(Normalize([tradeOnly], [], LicenseDeploymentModels.Dedicated, null, out var json, out var error), error);

        VendorLicenseCompanyDraft.TryParse(json, out var draft);
        Assert.Null(draft!.Scopes);
    }

    [Fact]
    public void ScopesDoNotCountTowardMaxCompanies()
    {
        var legal = Subject(Legal, LicenseSubjectKinds.Legal, ["finance"], null);
        var company = new VendorCompanyDraftInput(null, "co", ["finance"], 5, [], Legal);
        // maxCompanies = 1 is already used by the legal Company; the two individual scopes must not exceed it.
        Assert.True(Normalize([legal, DedicatedIndividual(3),
                Subject(Individual2, LicenseSubjectKinds.Individual, ["finance"], 2)],
            [company], LicenseDeploymentModels.Dedicated, null, out var json, out var error), error);
        VendorLicenseCompanyDraft.TryParse(json, out var draft);
        Assert.Single(draft!.Companies);
        Assert.Equal(2, draft.Scopes!.Count);
    }

    [Fact]
    public void StoredScopeWithoutValidSubjectReferenceFailsParseInsteadOfThrowing()
    {
        var reference = Guid.NewGuid().ToString("D");
        var missing = $$"""{"companies":[],"formatVersion":3,"subjects":[],"scopes":[{"scopeReference":"{{reference}}","scopeKind":"individual"}]}""";
        Assert.False(VendorLicenseCompanyDraft.TryParse(missing, out _));
        var nullEntry = """{"companies":[],"formatVersion":3,"subjects":[],"scopes":[null]}""";
        Assert.False(VendorLicenseCompanyDraft.TryParse(nullEntry, out _));
    }

    [Fact]
    public void CreateFingerprintIsUnchangedWithoutScopesAndDiffersWithScopes()
    {
        var plan = new VendorLicensePlan
        {
            Code = "standard", DefaultMaxCompanies = 1, MaxCompaniesCeiling = 100,
            DefaultMaxUsers = 1, MaxUsersCeiling = 100
        };
        var entitlements = new NormalizedVendorLicenseEntitlements(LicensePayload.KindTerm, 1, [], "[]", 0);
        var subject = new VendorSubjectDraftInput(
            "subject-0002", LicenseSubjectKinds.Individual, "ind", ["finance"], [], []);
        var request = new CreateLicenseRequest(
            Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Guid.Parse("33333333-3333-3333-3333-333333333333"), null, "FARANOU-BASE", ValidFrom,
            new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), LicenseKind: LicensePayload.KindTerm,
            MaxCompanies: 1, Companies: [], FormatVersion: LicensePayload.SubjectEntitlementFormatVersion,
            Subjects: [subject]);
        string Hash(CreateLicenseRequest value) =>
            VendorBusinessEndpoints.ComputeCreateFingerprint(value, null, "FARANOU-BASE", plan, entitlements);

        // Pinned value computed by the pre-change code (HEAD 024e208b) for the same request.
        Assert.Equal("141454DD924AE9FB12CA6937703C752EC79B205856A3DC9E8F0AF140CC7A6EC1", Hash(request));
        Assert.Equal(Hash(request), Hash(request with { Scopes = [] }));
        var withScope = request with
        {
            Scopes = [new VendorScopeDraftInput("subject-0002", null, "s", ["finance"], 3, [])]
        };
        Assert.NotEqual(Hash(request), Hash(withScope));
        Assert.NotEqual(Hash(withScope), Hash(withScope with
        {
            Scopes = [new VendorScopeDraftInput("subject-0002", null, "s", ["finance"], 4, [])]
        }));
        Assert.NotEqual(Hash(request), Hash(request with { Subjects = [subject with { ScopeMaxUsers = 3 }] }));
    }

    [Fact]
    public void AmendmentKeepsCurrentScopesAndRejectsDroppingTheIndividualsModules()
    {
        var model = LicenseDeploymentModels.Dedicated;
        Assert.True(Normalize([DedicatedIndividual(5)], [], model, null, out var json, out var error), error);
        var license = new VendorLicense
        {
            Id = Guid.NewGuid(), CustomerId = _customerId, InstallationId = Guid.NewGuid(),
            LicenseNumber = "LIC-V3-IND", ProductCode = "faranou-accounting", Status = "Draft",
            LicenseKind = LicensePayload.KindPerpetual, MaxCompanies = 1, SubsystemsJson = "[]", GraceDays = 0,
            LastIssuedSequence = 1, ValidFromUtc = ValidFrom, CompanyEntitlementsDraftJson = json
        };
        var installation = new VendorInstallation
        { InstallationCode = "INS-TEST-0001",
            Id = license.InstallationId!.Value, CustomerId = _customerId, Status = "Active", DeploymentType = "Dedicated"
        };
        license.LastIssuedSequence = 0;
        Assert.True(VendorLicensePayloadBuilder.TryBuild(license, installation, IssuedAt, out var current, out error, Stored()), error);
        license.Status = "Issued";
        license.LastIssuedSequence = current!.Sequence;
        var customer = new VendorCustomer { Id = _customerId, Status = "Active" };
        var scopeReference = current.ScopeEntitlements!.Single()!.ScopeReference;

        // Amendment request without scopes: the signed scope is kept and the successor is valid.
        var inputs = current.Subjects!.Select(subject => new VendorSubjectDraftInput(
            subject!.SubjectReference, subject.SubjectKind, subject.SubjectReference, subject.Modules!.ToArray(),
            subject.ModuleTerms!.Select(term => new VendorModuleTermInput(
                term!.Code, term.AccessUntil.Value, term.SupportUntil.Value, term.UpdatesUntil.Value,
                term.AccessUntil.IsPresent, term.SupportUntil.IsPresent, term.UpdatesUntil.IsPresent)).ToArray(),
            subject.Features!.ToArray())).ToArray();
        Assert.True(VendorV3AmendmentDraft.TryCreate(model, 1, null, inputs, [], _customerId, Stored(), [],
            ValidFrom, out var snapshot, out error), error);
        Assert.True(VendorLicenseAmendmentPayloadBuilder.TryBuildV3Entitlements(
            current, license, installation, customer, snapshot!, current.Sequence, Stored(), IssuedAt.AddDays(1),
            out var amendment, out error), error);
        Assert.Equal(scopeReference, Assert.Single(amendment!.ScopeEntitlements!)!.ScopeReference);
        Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(amendment));
        Assert.True(LicenseRevisionRules.TryValidateSuccessor(current, amendment, out error), error);

        // Dropping the individual's purchased module is rejected: the kept scope would exceed the purchase.
        var dropped = inputs.Select(item => item with { Modules = [], ModuleTerms = [] }).ToArray();
        Assert.True(VendorV3AmendmentDraft.TryCreate(model, 1, null, dropped, [], _customerId, Stored(), [],
            ValidFrom, out var droppedSnapshot, out error), error);
        Assert.False(VendorLicenseAmendmentPayloadBuilder.TryBuildV3Entitlements(
            current, license, installation, customer, droppedSnapshot!, current.Sequence, Stored(), IssuedAt.AddDays(1),
            out _, out var droppedError));
        Assert.Equal("amendment_payload_invalid", droppedError);
    }

    [Fact]
    public void MaxCompaniesAmendmentBuilderRejectsAV3PayloadAndTheGateBlocksAnyV3Payload()
    {
        Assert.True(Normalize([DedicatedIndividual(5)], [], LicenseDeploymentModels.Dedicated, null, out var json, out var error), error);
        var license = new VendorLicense
        {
            Id = Guid.NewGuid(), CustomerId = _customerId, InstallationId = Guid.NewGuid(),
            LicenseNumber = "LIC-V3-IND", ProductCode = "faranou-accounting", Status = "Draft",
            LicenseKind = LicensePayload.KindPerpetual, MaxCompanies = 1, SubsystemsJson = "[]", GraceDays = 0,
            LastIssuedSequence = 0, ValidFromUtc = ValidFrom, CompanyEntitlementsDraftJson = json
        };
        var installation = new VendorInstallation
        { InstallationCode = "INS-TEST-0001",
            Id = license.InstallationId!.Value, CustomerId = _customerId, Status = "Active", DeploymentType = "Dedicated"
        };
        Assert.True(VendorLicensePayloadBuilder.TryBuild(license, installation, IssuedAt, out var current, out error, Stored()), error);
        license.Status = "Issued";
        license.LastIssuedSequence = current!.Sequence;

        Assert.False(VendorLicenseAmendmentPayloadBuilder.TryBuildMaxCompaniesIncrease(
            current, license, installation, new VendorCustomer { Id = _customerId, Status = "Active" }, 5,
            IssuedAt.AddDays(1), out var candidate, out error));
        Assert.Null(candidate);
        Assert.Equal("company_entitlements_require_payload_v2", error);
        // The issuance service evaluates the gate on the final payload format.
        Assert.Equal("customer_enforcement_not_ready",
            VendorV3IssuanceGate.Validate(current.FormatVersion == LicensePayload.SubjectEntitlementFormatVersion));
    }

    [Fact]
    public void AmendmentSnapshotWithScopesIsNotParsedYet()
    {
        Assert.True(Normalize([DedicatedIndividual(5)], [], LicenseDeploymentModels.Dedicated, null, out var json, out _));
        VendorLicenseCompanyDraft.TryParse(json, out var draft);
        var snapshot = System.Text.Json.JsonSerializer.Serialize(
            new VendorV3AmendmentSnapshot(LicenseDeploymentModels.Dedicated, 1, null, draft!),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
            {
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
            });
        Assert.False(VendorV3AmendmentDraft.TryParse(snapshot, out _));
    }

    private bool Normalize(
        IReadOnlyList<VendorSubjectDraftInput> subjects, IReadOnlyList<VendorCompanyDraftInput> companies,
        string model, string? existing, out string? json, out string? error,
        IReadOnlyList<VendorScopeDraftInput>? scopes = null, DateTimeOffset? validUntil = null) =>
        VendorV3LicenseDraft.TryNormalize(subjects, companies, _customerId, Stored(), model, 1, ValidFrom,
            validUntil, existing, null, out json, out error, scopes, scopesEnabled: true);

    private VendorLicenseSubject StoredSubject(string reference, string kind) => new()
    {
        Id = Guid.NewGuid(), CustomerId = _customerId, SubjectReference = reference,
        SubjectKind = kind, Descriptor = reference, Status = "Active", CreatedAtUtc = ValidFrom
    };

    private static VendorSubjectDraftInput DedicatedIndividual(int? scopeMaxUsers) =>
        Subject(Individual, LicenseSubjectKinds.Individual, ["finance"], scopeMaxUsers);

    private static VendorSubjectDraftInput CloudIndividual(int? scopeMaxUsers) => new(
        Individual, LicenseSubjectKinds.Individual, Individual, ["finance"],
        [new VendorModuleTermInput("finance", AccessUntilUtc: CloudAccessEnd, AccessUntilSpecified: true)],
        Array.Empty<LicenseFeatureEntitlement?>(), scopeMaxUsers);

    private static VendorSubjectDraftInput Subject(string reference, string kind, string[] modules, int? scopeMaxUsers) => new(
        reference, kind, reference, modules,
        modules.Select(code => new VendorModuleTermInput(code, SupportUntilUtc: SupportUntil,
            SupportUntilSpecified: true, UpdatesUntilSpecified: true)).ToArray(),
        Array.Empty<LicenseFeatureEntitlement?>(), scopeMaxUsers);

    private sealed class SigningProvider(ECDsa key) : ILicenseSigningProvider
    {
        public ValueTask<LicenseSigningResult> SignAsync(ReadOnlyMemory<byte> payload, CancellationToken ct = default) =>
            ValueTask.FromResult(LicenseSigningResult.Success("v3-test-kid", LicenseAlgorithms.EcdsaP256Sha256,
                key.SignData(payload.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
    }
}
