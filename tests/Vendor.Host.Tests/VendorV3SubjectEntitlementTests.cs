using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence.Domain;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Vendor control-plane coverage for D-137. These tests exercise the explicit v3 path without
/// enabling v3 in Customer runtime; production issuance remains behind VendorV3IssuanceGate.
/// </summary>
public sealed partial class VendorV3SubjectEntitlementTests
{
    private static readonly DateTimeOffset ValidFrom = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset IssuedAt = new(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SupportUntil = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private const string SubjectA = "subject-0001";
    private const string SubjectB = "subject-0002";
    private const string SubjectC = "subject-0003";
    private const string CompanyA = "company-0001";

    [Fact]
    public void DraftAllowsOneCompanyForLegalAndMultipleCompaniesForIndividualSubjects()
    {
        var fixture = CreateFixture();
        var inputs = FixtureInputs();

        var success = VendorV3LicenseDraft.TryNormalize(
            inputs.Subjects, inputs.Companies, fixture.CustomerId, fixture.Subjects,
            LicenseDeploymentModels.Dedicated, 3, ValidFrom, null, null, null,
            out var json, out var error);

        Assert.True(success, error);
        Assert.True(VendorLicenseCompanyDraft.TryParse(json, out var draft));
        Assert.Equal(3, draft!.FormatVersion);
        Assert.Equal(LicenseSubjectKinds.Legal, draft.Subjects![0].SubjectKind);
        Assert.Equal(LicenseSubjectKinds.Individual, draft.Subjects[1].SubjectKind);
        Assert.Equal(SubjectA, draft.Companies[0].SubjectReference);
        Assert.Equal(SubjectB, draft.Companies[1].SubjectReference);
        Assert.Equal(SubjectB, draft.Companies[2].SubjectReference);
        Assert.True(draft.Companies.All(company => Guid.TryParseExact(company.CompanyReference, "D", out _)));
    }

    [Fact]
    public void IndividualCanHaveAnExplicitEmptyPurchaseAndNoCompanyDraft()
    {
        var fixture = CreateFixture();
        var individual = Subject(SubjectB, LicenseSubjectKinds.Individual, []);
        Assert.True(VendorV3LicenseDraft.TryNormalize(
            [individual], [], fixture.CustomerId, fixture.Subjects,
            LicenseDeploymentModels.Dedicated, 3, ValidFrom, null, null, null,
            out var json, out var error), error);
        Assert.True(VendorLicenseCompanyDraft.TryParse(json, out var draft));
        Assert.Empty(draft!.Companies);
        Assert.Empty(draft.Subjects![0]!.Modules!);
        Assert.Empty(draft.Subjects[0]!.ModuleTerms!);
    }

    [Fact]
    public void DraftRejectsLegalSubjectWithoutCompanyOrWithTwoCompanies()
    {
        var fixture = CreateFixture();
        var inputs = FixtureInputs();
        var legalOnly = inputs with
        {
            Companies = inputs.Companies.Where(company => company.SubjectReference == SubjectA).ToArray()
        };

        var withoutLegalCompany = inputs with
        {
            Companies = inputs.Companies.Where(company => company.SubjectReference == SubjectB).ToArray()
        };
        Assert.False(VendorV3LicenseDraft.TryNormalize(
            withoutLegalCompany.Subjects, withoutLegalCompany.Companies, fixture.CustomerId, fixture.Subjects,
            LicenseDeploymentModels.Dedicated, 3, ValidFrom, null, null, null,
            out _, out _));

        var secondLegal = legalOnly.Companies[0] with { CompanyReference = null, Descriptor = "Second legal company" };
        var twoForLegal = legalOnly with { Companies = [legalOnly.Companies[0], secondLegal] };
        Assert.False(VendorV3LicenseDraft.TryNormalize(
            twoForLegal.Subjects, twoForLegal.Companies, fixture.CustomerId, fixture.Subjects,
            LicenseDeploymentModels.Dedicated, 3, ValidFrom, null, null, null,
            out _, out _));
    }

    [Fact]
    public void DraftRejectsForeignOrInactiveSubjectAndUnknownExistingCompanyReference()
    {
        var fixture = CreateFixture();
        var inputs = FixtureInputs();
        var foreign = new VendorLicenseSubject
        {
            Id = Guid.NewGuid(), CustomerId = Guid.NewGuid(), SubjectReference = SubjectA,
            SubjectKind = LicenseSubjectKinds.Legal, Descriptor = SubjectA, Status = "Active"
        };

        Assert.False(VendorV3LicenseDraft.TryNormalize(
            inputs.Subjects, inputs.Companies, fixture.CustomerId, [foreign, fixture.Subjects[1]],
            LicenseDeploymentModels.Dedicated, 3, ValidFrom, null, null, null,
            out _, out var subjectError));
        Assert.Equal("invalid_v3_subject", subjectError);

        fixture.Subjects[0].Status = "Inactive";
        Assert.False(VendorV3LicenseDraft.TryNormalize(
            inputs.Subjects, inputs.Companies, fixture.CustomerId, fixture.Subjects,
            LicenseDeploymentModels.Dedicated, 3, ValidFrom, null, null, null,
            out _, out subjectError));
        Assert.Equal("invalid_v3_subject", subjectError);

        fixture.Subjects[0].Status = "Active";
        var supplied = inputs.Companies[0] with { CompanyReference = CompanyA };
        Assert.False(VendorV3LicenseDraft.TryNormalize(
            inputs.Subjects, [supplied, .. inputs.Companies.Skip(1)], fixture.CustomerId, fixture.Subjects,
            LicenseDeploymentModels.Dedicated, 3, ValidFrom, null, null, Array.Empty<string>(),
            out _, out var companyError));
        Assert.Equal("company_reference_unknown", companyError);
    }

    [Fact]
    public void ExistingDraftKeepsKnownCompanyReferenceAndRejectsMovingItToAnotherSubject()
    {
        var fixture = CreateFixture();
        var inputs = FixtureInputs();
        Assert.True(VendorV3LicenseDraft.TryNormalize(
            inputs.Subjects, inputs.Companies, fixture.CustomerId, fixture.Subjects,
            LicenseDeploymentModels.Dedicated, 3, ValidFrom, null, null, null,
            out var firstJson, out _));
        Assert.True(VendorLicenseCompanyDraft.TryParse(firstJson, out var first));
        var reference = first!.Companies[0].CompanyReference;
        inputs = (inputs.Subjects, [inputs.Companies[0] with { CompanyReference = reference }, .. inputs.Companies.Skip(1)]);

        Assert.True(VendorV3LicenseDraft.TryNormalize(
            inputs.Subjects, [inputs.Companies[0] with { CompanyReference = reference }, .. inputs.Companies.Skip(1)],
            fixture.CustomerId, fixture.Subjects, LicenseDeploymentModels.Dedicated, 3,
            ValidFrom, null, firstJson, null, out var updatedJson, out var updateError), updateError);
        Assert.True(VendorLicenseCompanyDraft.TryParse(updatedJson, out var updated));
        Assert.Equal(reference, updated!.Companies[0].CompanyReference);

        Assert.False(VendorV3LicenseDraft.TryNormalize(
            inputs.Subjects, [inputs.Companies[0] with { CompanyReference = reference, SubjectReference = SubjectB },
                .. inputs.Companies.Skip(1)], fixture.CustomerId, fixture.Subjects,
            LicenseDeploymentModels.Dedicated, 3, ValidFrom, null, firstJson, null,
            out _, out var moveError));
        Assert.Equal("invalid_v3_license_draft", moveError);
    }

    [Fact]
    public void PayloadBuilderProducesStructurallyValidDedicatedV3FromPersistedSubjects()
    {
        var fixture = CreateFixture();
        var inputs = FixtureInputs();
        Assert.True(VendorV3LicenseDraft.TryNormalize(
            inputs.Subjects, inputs.Companies, fixture.CustomerId, fixture.Subjects,
            LicenseDeploymentModels.Dedicated, 3, ValidFrom, null, null, null,
            out var json, out var error), error);
        fixture.License.CompanyEntitlementsDraftJson = json;

        Assert.True(VendorLicensePayloadBuilder.TryBuild(
            fixture.License, fixture.Installation, IssuedAt, out var payload, out error, fixture.Subjects), error);

        Assert.Equal(LicensePayload.SubjectEntitlementFormatVersion, payload!.FormatVersion);
        Assert.Equal(LicenseDeploymentModels.Dedicated, payload.DeploymentModel);
        Assert.Equal(LicensePayload.KindPerpetual, payload.LicenseKind);
        Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(payload));
        Assert.Equal(3, payload.CompanyEntitlements!.Count);
        Assert.Equal(2, payload.Subjects!.Count);
        Assert.Equal(SubjectA, payload.CompanyEntitlements[0]!.SubjectReference);
    }

    [Fact]
    public void CloudTermPayloadAndRenewalKeepAccessWithinTheExtendedContract()
    {
        var fixture = CreateFixture();
        var contractEnd = new DateTimeOffset(2027, 12, 31, 0, 0, 0, TimeSpan.Zero);
        var accessEnd = new DateTimeOffset(2027, 6, 30, 0, 0, 0, TimeSpan.Zero);
        fixture.Installation.DeploymentType = "Cloud";
        fixture.License.LicenseKind = LicensePayload.KindTerm;
        fixture.License.ValidUntilUtc = contractEnd;
        fixture.License.MaxCompanies = 1;
        fixture.Subjects.RemoveAt(1);
        var subject = new VendorSubjectDraftInput(SubjectA, LicenseSubjectKinds.Legal, SubjectA,
            ["finance"], [new VendorModuleTermInput("finance", AccessUntilUtc: accessEnd, AccessUntilSpecified: true)],
            Array.Empty<LicenseFeatureEntitlement?>());
        Assert.True(VendorV3LicenseDraft.TryNormalize(
            [subject], [Company(null, SubjectA, 10)], fixture.CustomerId, fixture.Subjects,
            LicenseDeploymentModels.Cloud, 1, ValidFrom, contractEnd, null, null,
            out var json, out var draftError), draftError);
        fixture.License.CompanyEntitlementsDraftJson = json;
        Assert.True(VendorLicensePayloadBuilder.TryBuild(
            fixture.License, fixture.Installation, IssuedAt, out var payload, out var payloadError, fixture.Subjects), payloadError);
        Assert.Equal(LicenseDeploymentModels.Cloud, payload!.DeploymentModel);
        Assert.Equal(LicensePayload.KindTerm, payload.LicenseKind);
        Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(payload));

        fixture.License.Status = "Issued";
        fixture.License.LastIssuedSequence = payload.Sequence;
        var renewedContract = contractEnd.AddYears(1);
        var renewedAccess = accessEnd.AddYears(1);
        var renewedSubject = subject with
        {
            ModuleTerms = [new VendorModuleTermInput("finance", AccessUntilUtc: renewedAccess, AccessUntilSpecified: true)]
        };
        var company = Company(payload.CompanyEntitlements![0]!.CompanyReference, SubjectA, 10);
        Assert.True(VendorV3AmendmentDraft.TryCreate(
            LicenseDeploymentModels.Cloud, 1, renewedContract, [renewedSubject], [company],
            fixture.CustomerId, fixture.Subjects, [company.CompanyReference!], ValidFrom,
            out var snapshot, out var snapshotError), snapshotError);
        Assert.True(VendorLicenseAmendmentPayloadBuilder.TryBuildV3Entitlements(
            payload, fixture.License, fixture.Installation, fixture.Customer, snapshot, payload.Sequence,
            fixture.Subjects, IssuedAt.AddDays(1), out var amendment, out var amendmentError), amendmentError);
        Assert.Equal(renewedContract, amendment!.ExpiresAtUtc);
        Assert.Equal(renewedAccess, amendment.Subjects![0]!.ModuleTerms![0]!.AccessUntil.Value);
        Assert.True(LicenseRevisionRules.TryValidateSuccessor(payload, amendment, out var successorError), successorError);
    }

    [Fact]
    public void PayloadBuilderFailsClosedWithoutPersistedSubjectEvidenceOrMatchingDeployment()
    {
        var fixture = CreateFixture();
        var inputs = FixtureInputs();
        Assert.True(VendorV3LicenseDraft.TryNormalize(
            inputs.Subjects, inputs.Companies, fixture.CustomerId, fixture.Subjects,
            LicenseDeploymentModels.Dedicated, 3, ValidFrom, null, null, null,
            out var json, out _));
        fixture.License.CompanyEntitlementsDraftJson = json;

        Assert.False(VendorLicensePayloadBuilder.TryBuild(
            fixture.License, fixture.Installation, IssuedAt, out _, out var missingError));
        Assert.Equal("license_v3_subjects_required", missingError);

        fixture.Installation.DeploymentType = "Cloud";
        Assert.False(VendorLicensePayloadBuilder.TryBuild(
            fixture.License, fixture.Installation, IssuedAt, out _, out var deploymentError, fixture.Subjects));
        Assert.Equal("license_deployment_model_invalid", deploymentError);
    }

    [Fact]
    public void AmendmentAddsCompaniesAndNewRightsWhilePreservingExistingAllocations()
    {
        var fixture = CreateIssuedFixture();
        var current = fixture.Payload!;
        var newSubject = Subject(SubjectC, LicenseSubjectKinds.Legal, ["finance"]);
        fixture.Subjects.Add(StoredSubject(fixture.CustomerId, SubjectC, LicenseSubjectKinds.Legal));
        var currentInputs = InputsFromPayload(current);
        var originalCompanies = current.CompanyEntitlements!.Select(company => Company(
            company!.CompanyReference, company.SubjectReference!, company.MaxUsers)).ToArray();
        var companies = new[] { originalCompanies[0] with { MaxUsers = 10 } }
            .Concat(originalCompanies.Skip(1))
            .Append(Company(null, SubjectB, 2))
            .Append(Company(null, SubjectC, 4)).ToArray();
        Assert.True(VendorV3AmendmentDraft.TryCreate(
            LicenseDeploymentModels.Dedicated, 5, null, currentInputs.Append(newSubject).ToArray(), companies,
            fixture.CustomerId, fixture.Subjects, current.CompanyEntitlements!.Select(company => company!.CompanyReference!).ToArray(),
            ValidFrom, out var snapshot, out var snapshotError), snapshotError);

        Assert.True(VendorLicenseAmendmentPayloadBuilder.TryBuildV3Entitlements(
            current, fixture.License, fixture.Installation, fixture.Customer, snapshot, current.Sequence,
            fixture.Subjects, IssuedAt.AddDays(1), out var amendment, out var error), error);

        Assert.Equal(current.Sequence + 1, amendment!.Sequence);
        Assert.Equal(5, amendment.Limits.MaxCompanies);
        Assert.Equal(3, amendment.Subjects!.Count);
        Assert.Equal(5, amendment.CompanyEntitlements!.Count);
        Assert.Equal(current.CompanyEntitlements![0]!.CompanyReference, amendment.CompanyEntitlements[0]!.CompanyReference);
        Assert.Equal(SubjectA, amendment.CompanyEntitlements[0]!.SubjectReference);
        Assert.Equal(10, amendment.CompanyEntitlements[0]!.MaxUsers);
        Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(amendment));
        Assert.True(LicenseRevisionRules.TryValidateSuccessor(current, amendment, out var successorError), successorError);
    }

    [Fact]
    public void AmendmentRejectsRemovalMovementReductionShorteningAndSecondLegalCompany()
    {
        var fixture = CreateIssuedFixture();
        var current = fixture.Payload!;
        var subjects = current.Subjects!.Select(subject => new VendorSubjectDraftInput(
            subject!.SubjectReference, subject.SubjectKind, subject.SubjectReference,
            subject.Modules!.ToArray(), subject.ModuleTerms!.Select(term => new VendorModuleTermInput(
                term!.Code, SupportUntilUtc: term.SupportUntil.Value,
                SupportUntilSpecified: term.SupportUntil.IsPresent,
                UpdatesUntilSpecified: term.UpdatesUntil.IsPresent)).ToArray(),
            subject.Features!.ToArray())).ToArray();
        var originalCompanies = current.CompanyEntitlements!.Select(company => Company(
            company!.CompanyReference, company.SubjectReference!, company.MaxUsers)).ToArray();

        var reduced = new[] { originalCompanies[0] with { MaxUsers = 1 } }
            .Concat(originalCompanies.Skip(1)).ToArray();
        Assert.True(VendorV3AmendmentDraft.TryCreate(
            LicenseDeploymentModels.Dedicated, 3, null, subjects, reduced,
            fixture.CustomerId, fixture.Subjects, originalCompanies.Select(company => company.CompanyReference!).ToArray(),
            ValidFrom, out var reducedSnapshot, out _));
        Assert.False(VendorLicenseAmendmentPayloadBuilder.TryBuildV3Entitlements(
            current, fixture.License, fixture.Installation, fixture.Customer, reducedSnapshot, current.Sequence,
            fixture.Subjects, IssuedAt.AddDays(1), out _, out var reducedError));
        Assert.Equal("amendment_payload_invalid", reducedError);

        var moved = new[] { originalCompanies[0] with { SubjectReference = SubjectB } }
            .Concat(originalCompanies.Skip(1)).ToArray();
        var duplicate = new[]
            {
                originalCompanies[0],
                originalCompanies[0] with { CompanyReference = null, Descriptor = "second" }
            }.Concat(originalCompanies.Skip(1)).ToArray();
        var structurallyInvalid = new[]
        {
            originalCompanies.Skip(1).ToArray(), moved, duplicate
        };
        foreach (var companies in structurallyInvalid)
            Assert.False(VendorV3AmendmentDraft.TryCreate(
                LicenseDeploymentModels.Dedicated, 3, null, subjects, companies,
                fixture.CustomerId, fixture.Subjects, originalCompanies.Select(company => company.CompanyReference!).ToArray(),
                ValidFrom, out _, out _));

        var shortened = subjects.Select(subject => subject with
        {
            ModuleTerms = subject.ModuleTerms!.Select(term => term.Code == "finance"
                ? term with { SupportUntilUtc = SupportUntil.AddDays(-1) }
                : term).ToArray()
        }).ToArray();
        Assert.True(VendorV3AmendmentDraft.TryCreate(
            LicenseDeploymentModels.Dedicated, 3, null, shortened, originalCompanies,
            fixture.CustomerId, fixture.Subjects, originalCompanies.Select(company => company.CompanyReference!).ToArray(),
            ValidFrom, out var shortenedSnapshot, out _));
        Assert.False(VendorLicenseAmendmentPayloadBuilder.TryBuildV3Entitlements(
            current, fixture.License, fixture.Installation, fixture.Customer, shortenedSnapshot, current.Sequence,
            fixture.Subjects, IssuedAt.AddDays(1), out _, out var shortenedError));
        Assert.Equal("amendment_payload_invalid", shortenedError);
    }

    [Fact]
    public async Task V3EnvelopeIsVendorInspectableButCustomerRuntimeRemainsClosed()
    {
        var fixture = CreateFixture();
        var inputs = FixtureInputs();
        Assert.True(VendorV3LicenseDraft.TryNormalize(
            inputs.Subjects, inputs.Companies, fixture.CustomerId, fixture.Subjects,
            LicenseDeploymentModels.Dedicated, 3, ValidFrom, null, null, null,
            out var json, out _));
        fixture.License.CompanyEntitlementsDraftJson = json;
        Assert.True(VendorLicensePayloadBuilder.TryBuild(
            fixture.License, fixture.Installation, IssuedAt, out var payload, out _, fixture.Subjects));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var factory = new VendorLicenseEnvelopeFactory(new SigningProvider(key));

        var created = await factory.CreateAsync(payload!, TestContext.Current.CancellationToken);

        Assert.True(created.Succeeded, created.ErrorCode);
        var inspector = new VendorLicenseEnvelopeInspector(new FixedTimeProvider(IssuedAt.AddHours(1)));
        var inspected = inspector.Validate(created.Envelope!, fixture.Installation.InstallationCode, key.ExportSubjectPublicKeyInfo());
        Assert.True(inspected.Success, inspected.ErrorCode);
        Assert.Equal(LicensePayload.SubjectEntitlementFormatVersion, inspected.Payload!.FormatVersion);

        var runtime = new LicenseEnvelopeValidator(
            new StaticTrustedKeyResolver([new TrustedPublicKey(created.Envelope!.Kid, created.Envelope.Algorithm, key.ExportSubjectPublicKeyInfo())]),
            new EcdsaP256Sha256Verifier(), new LicenseEvaluator(new FixedTimeProvider(IssuedAt.AddHours(1))));
        Assert.False(runtime.Validate(created.Envelope, fixture.Installation.InstallationCode).Success);

        var tampered = created.Envelope with { PayloadJson = created.Envelope.PayloadJson.Replace("subject-0001", "subject-9999", StringComparison.Ordinal) };
        Assert.False(inspector.Validate(tampered, fixture.Installation.InstallationCode, key.ExportSubjectPublicKeyInfo()).Success);
    }

    [Fact]
    public async Task ExpiredSignedCloudTermCanBeVerifiedAsRenewalBaseWithoutWeakeningIdentityChecks()
    {
        var fixture = CreateFixture();
        var expires = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var accessUntil = expires.AddDays(-1);
        fixture.Installation.DeploymentType = "Cloud";
        fixture.License.LicenseKind = LicensePayload.KindTerm;
        fixture.License.ValidUntilUtc = expires;
        fixture.License.MaxCompanies = 1;
        fixture.Subjects.RemoveAt(1);
        var subject = new VendorSubjectDraftInput(SubjectA, LicenseSubjectKinds.Legal, SubjectA,
            ["finance"], [new VendorModuleTermInput("finance", AccessUntilUtc: accessUntil, AccessUntilSpecified: true)],
            Array.Empty<LicenseFeatureEntitlement?>());
        Assert.True(VendorV3LicenseDraft.TryNormalize(
            [subject], [Company(null, SubjectA, 10)], fixture.CustomerId, fixture.Subjects,
            LicenseDeploymentModels.Cloud, 1, ValidFrom, expires, null, null, out var json, out var draftError), draftError);
        fixture.License.CompanyEntitlementsDraftJson = json;
        Assert.True(VendorLicensePayloadBuilder.TryBuild(
            fixture.License, fixture.Installation, IssuedAt, out var payload, out var payloadError, fixture.Subjects), payloadError);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var factory = new VendorLicenseEnvelopeFactory(new SigningProvider(key));
        var created = await factory.CreateAsync(payload!, TestContext.Current.CancellationToken);
        Assert.True(created.Succeeded, created.ErrorCode);
        var publicKey = key.ExportSubjectPublicKeyInfo();
        var inspector = new VendorLicenseEnvelopeInspector(new FixedTimeProvider(expires.AddDays(1)));

        var current = inspector.Validate(created.Envelope!, fixture.Installation.InstallationCode, publicKey);
        Assert.False(current.Success);
        Assert.Equal(LicenseStatus.Restricted, current.Status);
        var renewalBase = inspector.Validate(
            created.Envelope!, fixture.Installation.InstallationCode, publicKey, allowExpiredTerm: true);
        Assert.True(renewalBase.Success, renewalBase.ErrorCode);
        // Compare signed canonical bytes, not record equality: nested collections are deserialized
        // into new instances and record equality would compare those references.
        Assert.Equal(created.Envelope!.PayloadJson, CanonicalJson.SerializePayload(renewalBase.Payload!));
        Assert.Equal(CanonicalJson.SerializePayload(payload!), CanonicalJson.SerializePayload(renewalBase.Payload!));

        var tampered = created.Envelope! with
        {
            PayloadJson = created.Envelope.PayloadJson.Replace(SubjectA, "subject-9999", StringComparison.Ordinal)
        };
        Assert.False(inspector.Validate(
            tampered, fixture.Installation.InstallationCode, publicKey, allowExpiredTerm: true).Success);
        Assert.False(inspector.Validate(
            created.Envelope, Guid.NewGuid().ToString("D"), publicKey, allowExpiredTerm: true).Success);
    }

    [Theory]
    [InlineData(VendorLicenseAmendmentRequest.KindV3Entitlements, "Cloud", "2027-01-01T00:00:00+00:00", true)]
    [InlineData(VendorLicenseAmendmentRequest.KindV3Entitlements, "Dedicated", "2027-01-01T00:00:00+00:00", false)]
    [InlineData(VendorLicenseAmendmentRequest.KindV3Entitlements, "Cloud", "2025-01-01T00:00:00+00:00", false)]
    [InlineData(VendorLicenseAmendmentRequest.KindV3Entitlements, "Cloud", null, false)]
    [InlineData(VendorLicenseAmendmentRequest.KindSupportUpdates, "Cloud", "2027-01-01T00:00:00+00:00", false)]
    [InlineData(VendorLicenseAmendmentRequest.KindMaxCompanies, "Cloud", "2027-01-01T00:00:00+00:00", false)]
    public void ExpiredBaseExceptionRequiresCloudV3TermExtension(
        string kind, string deploymentType, string? validUntil, bool expected)
    {
        var now = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset? validUntilUtc = validUntil is null
            ? null
            : DateTimeOffset.Parse(validUntil, CultureInfo.InvariantCulture);
        var snapshotJson = JsonSerializer.Serialize(new
        {
            deploymentModel = deploymentType.ToLowerInvariant(),
            maxCompanies = 1,
            validUntilUtc = validUntilUtc,
            draft = new { formatVersion = 3, subjects = Array.Empty<object>(), companies = Array.Empty<object>() }
        });
        var request = new VendorLicenseAmendmentRequest
        {
            Kind = kind,
            RequestedEntitlementsJson = snapshotJson
        };
        Assert.Equal(expected, VendorLicenseAmendmentIssuanceService.IsCloudRenewalRequest(request, now));

        var installation = new VendorInstallation { InstallationCode = "INS-TEST-0001", DeploymentType = deploymentType };
        var body = new CreateVendorLicenseAmendmentRequest(
            Guid.NewGuid(), Guid.NewGuid(), kind, null, null, null, null, null, null,
            new VendorV3AmendmentEntitlements(1, validUntilUtc, [], []));
        Assert.Equal(expected, VendorLicenseAmendmentIssuanceService.IsCloudRenewalRequest(body, installation, now));
    }

    [Fact]
    public void IssuanceGateIsIndependentOfConfigurationAndBlocksOnlyV3()
    {
        Assert.Null(VendorV3IssuanceGate.Validate(false));
        Assert.Equal("customer_enforcement_not_ready", VendorV3IssuanceGate.Validate(true));
    }

    private static Fixture CreateFixture()
    {
        var customerId = Guid.NewGuid();
        var installation = new VendorInstallation
        { InstallationCode = "INS-TEST-0001",
            Id = Guid.NewGuid(), CustomerId = customerId, Status = "Active", DeploymentType = "Dedicated"
        };
        var subjects = new[]
        {
            StoredSubject(customerId, SubjectA, LicenseSubjectKinds.Legal),
            StoredSubject(customerId, SubjectB, LicenseSubjectKinds.Individual)
        };
        var license = new VendorLicense
        {
            Id = Guid.NewGuid(), CustomerId = customerId, InstallationId = installation.Id,
            LicenseNumber = "LIC-V3-0001", ProductCode = "faranou-accounting", Status = "Draft",
            LicenseKind = LicensePayload.KindPerpetual, MaxCompanies = 3, SubsystemsJson = "[]",
            GraceDays = 0, LastIssuedSequence = 0, ValidFromUtc = ValidFrom
        };
        var customer = new VendorCustomer { Id = customerId, Status = "Active" };
        return new Fixture(customerId, customer, license, installation, subjects.ToList());
    }

    private static Fixture CreateIssuedFixture()
    {
        var fixture = CreateFixture();
        var inputs = FixtureInputs();
        Assert.True(VendorV3LicenseDraft.TryNormalize(
            inputs.Subjects, inputs.Companies, fixture.CustomerId, fixture.Subjects,
            LicenseDeploymentModels.Dedicated, 3, ValidFrom, null, null, null,
            out var json, out _));
        fixture.License.CompanyEntitlementsDraftJson = json;
        Assert.True(VendorLicensePayloadBuilder.TryBuild(
            fixture.License, fixture.Installation, IssuedAt, out var payload, out _, fixture.Subjects));
        fixture.License.Status = "Issued";
        fixture.License.LastIssuedSequence = payload!.Sequence;
        return fixture with { Payload = payload };
    }

    private static VendorLicenseSubject StoredSubject(Guid customerId, string reference, string kind) => new()
    {
        Id = Guid.NewGuid(), CustomerId = customerId, SubjectReference = reference,
        SubjectKind = kind, Descriptor = reference, Status = "Active", CreatedAtUtc = ValidFrom
    };

    private static (VendorSubjectDraftInput[] Subjects, VendorCompanyDraftInput[] Companies) FixtureInputs() =>
    (
        [Subject(SubjectA, LicenseSubjectKinds.Legal, ["finance"]), Subject(SubjectB, LicenseSubjectKinds.Individual, ["finance"])],
        [Company(null, SubjectA, 10), Company(null, SubjectB, 3), Company(null, SubjectB, 2)]
    );

    private static VendorSubjectDraftInput[] InputsFromPayload(LicensePayload payload) =>
        payload.Subjects!.Select(subject => new VendorSubjectDraftInput(
            subject!.SubjectReference, subject.SubjectKind, subject.SubjectReference,
            subject.Modules!.ToArray(), subject.ModuleTerms!.Select(term => new VendorModuleTermInput(
                term!.Code, term.AccessUntil.Value, term.SupportUntil.Value, term.UpdatesUntil.Value,
                term.AccessUntil.IsPresent, term.SupportUntil.IsPresent, term.UpdatesUntil.IsPresent)).ToArray(),
            subject.Features!.ToArray())).ToArray();

    private static VendorSubjectDraftInput Subject(string reference, string kind, string[] modules) => new(
        reference, kind, reference, modules,
        modules.Select(code => new VendorModuleTermInput(code, SupportUntilUtc: SupportUntil,
            SupportUntilSpecified: true, UpdatesUntilSpecified: true)).ToArray(),
        Array.Empty<LicenseFeatureEntitlement?>());

    private static VendorCompanyDraftInput Company(string? reference, string subject, int maxUsers) =>
        new(reference, $"{subject}-{reference ?? "new"}", ["finance"], maxUsers, Array.Empty<LicenseFeatureEntitlement?>(), subject);

    private sealed record Fixture(
        Guid CustomerId, VendorCustomer Customer, VendorLicense License, VendorInstallation Installation,
        List<VendorLicenseSubject> Subjects, LicensePayload? Payload = null);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class SigningProvider(ECDsa key) : ILicenseSigningProvider
    {
        public ValueTask<LicenseSigningResult> SignAsync(ReadOnlyMemory<byte> payload, CancellationToken ct = default) =>
            ValueTask.FromResult(LicenseSigningResult.Success("v3-test-kid", LicenseAlgorithms.EcdsaP256Sha256,
                key.SignData(payload.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
    }
}
