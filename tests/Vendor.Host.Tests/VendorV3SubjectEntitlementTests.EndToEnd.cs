using System.Security.Cryptography;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Signing;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// D-137 evidence: a v3 payload built and signed by the real Vendor path (draft normalizer, payload builder,
/// envelope factory) is carried across a JSON boundary and judged by the real Customer validator with the
/// Customer policy enabled. The Customer side uses only the envelope and a trusted public key; no Vendor
/// persistence type takes part in validation. The Vendor issuance gate stays closed throughout.
/// The signing key is generated per test; nothing here is a real secret.
/// </summary>
public sealed partial class VendorV3SubjectEntitlementTests
{
    private static readonly DateTimeOffset CustomerNow = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
    private const string Kid = "v3-test-kid";

    private sealed record IssuedV3(LicenseEnvelope Envelope, LicensePayload Payload, ECDsa Key, string InstallationId);

    private static async Task<IssuedV3> IssueDedicatedAsync()
    {
        var fixture = CreateFixture();
        fixture.Subjects.RemoveAt(1);
        fixture.License.MaxCompanies = 1;
        Assert.True(VendorV3LicenseDraft.TryNormalize(
            [Subject(SubjectA, LicenseSubjectKinds.Legal, ["finance"])], [Company(null, SubjectA, 10)],
            fixture.CustomerId, fixture.Subjects, LicenseDeploymentModels.Dedicated, 1, ValidFrom, null, null, null,
            out var json, out var error), error);
        fixture.License.CompanyEntitlementsDraftJson = json;
        Assert.True(VendorLicensePayloadBuilder.TryBuild(
            fixture.License, fixture.Installation, IssuedAt, out var payload, out error, fixture.Subjects), error);
        return await SignAsync(payload!, fixture.Installation.Id.ToString("D"));
    }

    private static async Task<IssuedV3> IssueCloudAsync(DateTimeOffset financeEnd, DateTimeOffset salesEnd, DateTimeOffset contractEnd)
    {
        var fixture = CreateFixture();
        fixture.Installation.DeploymentType = "Cloud";
        fixture.License.LicenseKind = LicensePayload.KindTerm;
        fixture.License.ValidUntilUtc = contractEnd;
        fixture.License.MaxCompanies = 1;
        fixture.Subjects.RemoveAt(1);
        var subject = new VendorSubjectDraftInput(SubjectA, LicenseSubjectKinds.Legal, SubjectA, ["finance", "sales"],
            [
                new VendorModuleTermInput("finance", AccessUntilUtc: financeEnd, AccessUntilSpecified: true),
                new VendorModuleTermInput("sales", AccessUntilUtc: salesEnd, AccessUntilSpecified: true)
            ],
            Array.Empty<LicenseFeatureEntitlement?>());
        var company = new VendorCompanyDraftInput(null, "c", ["finance", "sales"], 10,
            Array.Empty<LicenseFeatureEntitlement?>(), SubjectA);
        Assert.True(VendorV3LicenseDraft.TryNormalize(
            [subject], [company], fixture.CustomerId, fixture.Subjects, LicenseDeploymentModels.Cloud, 1,
            ValidFrom, contractEnd, null, null, out var json, out var error), error);
        fixture.License.CompanyEntitlementsDraftJson = json;
        Assert.True(VendorLicensePayloadBuilder.TryBuild(
            fixture.License, fixture.Installation, IssuedAt, out var payload, out error, fixture.Subjects), error);
        return await SignAsync(payload!, fixture.Installation.Id.ToString("D"));
    }

    private static async Task<IssuedV3> SignAsync(LicensePayload payload, string installationId)
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var created = await new VendorLicenseEnvelopeFactory(new SigningProvider(key))
            .CreateAsync(payload, TestContext.Current.CancellationToken);
        Assert.True(created.Succeeded, created.ErrorCode);
        return new IssuedV3(created.Envelope!, payload, key, installationId);
    }

    /// <summary>The envelope as the Customer receives it: serialized and parsed again, nothing shared in memory.</summary>
    private static LicenseEnvelope Transport(LicenseEnvelope envelope) =>
        JsonSerializer.Deserialize<LicenseEnvelope>(JsonSerializer.Serialize(envelope))!;

    private static LicenseEnvelopeValidator CustomerValidator(
        ECDsa key, string mode, DateTimeOffset now, bool enforcement = true, string kid = Kid) =>
        new(new StaticTrustedKeyResolver([new TrustedPublicKey(kid, LicenseAlgorithms.EcdsaP256Sha256, key.ExportSubjectPublicKeyInfo())]),
            new EcdsaP256Sha256Verifier(), new LicenseEvaluator(new FixedTimeProvider(now)),
            new SubjectEntitlementEnforcementPolicy(enforcement, mode));

    private static LicenseEnvelope Resign(LicensePayload payload, ECDsa key, string? json = null)
    {
        var text = json ?? CanonicalJson.SerializePayload(payload);
        var signature = key.SignData(System.Text.Encoding.UTF8.GetBytes(text), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new LicenseEnvelope(LicenseAlgorithms.CurrentFormatVersion, Kid, LicenseAlgorithms.EcdsaP256Sha256,
            text, Convert.ToBase64String(signature));
    }

    [Fact]
    public async Task EndToEnd_Dedicated_CustomerAcceptsVendorEnvelope_AndGrantsOnlyWhatWasPurchased()
    {
        var vendor = await IssueDedicatedAsync();
        using var key = vendor.Key;
        var received = Transport(vendor.Envelope);
        var companyRef = vendor.Payload.CompanyEntitlements![0]!.CompanyReference!;

        var result = CustomerValidator(key, "Dedicated", CustomerNow).Validate(received, vendor.InstallationId);

        Assert.True(result.Success, result.ErrorCode);
        Assert.Equal(LicenseStatus.Valid, result.Status);
        Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(result.Payload!, companyRef, "finance", CustomerNow).Allowed);
        Assert.False(EntitlementPolicyEngine.EvaluateModuleV3(result.Payload!, companyRef, "sales", CustomerNow).Allowed);
        Assert.False(EntitlementPolicyEngine.EvaluateModuleV3(result.Payload!, "company-other", "finance", CustomerNow).Allowed);
    }

    [Fact]
    public async Task EndToEnd_Dedicated_SupportExpiry_DoesNotRemovePerpetualUseRight()
    {
        var vendor = await IssueDedicatedAsync();
        using var key = vendor.Key;
        var companyRef = vendor.Payload.CompanyEntitlements![0]!.CompanyReference!;
        var afterSupport = SupportUntil.AddYears(3);

        var result = CustomerValidator(key, "Dedicated", afterSupport).Validate(Transport(vendor.Envelope), vendor.InstallationId);

        Assert.True(result.Success, result.ErrorCode);
        Assert.Equal(LicenseStatus.Valid, result.Status);
        Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(result.Payload!, companyRef, "finance", afterSupport).Allowed);
    }

    [Fact]
    public async Task EndToEnd_CustomerWithEnforcementOffOrWrongMode_RejectsTheSameEnvelope()
    {
        var vendor = await IssueDedicatedAsync();
        using var key = vendor.Key;
        var received = Transport(vendor.Envelope);

        Assert.False(CustomerValidator(key, "Dedicated", CustomerNow, enforcement: false).Validate(received, vendor.InstallationId).Success);
        var wrongMode = CustomerValidator(key, "Cloud", CustomerNow).Validate(received, vendor.InstallationId);
        Assert.False(wrongMode.Success);
        Assert.Equal(LicensePayloadV3ErrorCodes.DeploymentModelMismatch, wrongMode.ErrorCode);
    }

    [Fact]
    public async Task EndToEnd_TamperedPayloadSignatureUnknownKeyAndOtherInstallation_AreRejected()
    {
        var vendor = await IssueDedicatedAsync();
        using var key = vendor.Key;
        var validator = CustomerValidator(key, "Dedicated", CustomerNow);
        var received = Transport(vendor.Envelope);

        var payloadTampered = received with { PayloadJson = received.PayloadJson.Replace("\"finance\"", "\"sales\"", StringComparison.Ordinal) };
        Assert.Equal("signature_invalid", validator.Validate(payloadTampered, vendor.InstallationId).ErrorCode);

        var signature = Convert.FromBase64String(received.SignatureBase64);
        signature[0] ^= 0x01;
        var signatureTampered = received with { SignatureBase64 = Convert.ToBase64String(signature) };
        Assert.Equal("signature_invalid", validator.Validate(signatureTampered, vendor.InstallationId).ErrorCode);

        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Equal("signature_invalid", CustomerValidator(otherKey, "Dedicated", CustomerNow).Validate(received, vendor.InstallationId).ErrorCode);
        Assert.Equal("kid_unknown", CustomerValidator(key, "Dedicated", CustomerNow, kid: "another-kid").Validate(received, vendor.InstallationId).ErrorCode);

        var otherInstallation = validator.Validate(received, Guid.NewGuid().ToString("D"));
        Assert.False(otherInstallation.Success);
        Assert.Equal("evaluation_invalid", otherInstallation.ErrorCode);
    }

    [Fact]
    public async Task EndToEnd_ValidlySignedButInvalidContracts_AreRejectedByTheCustomer()
    {
        var vendor = await IssueDedicatedAsync();
        using var key = vendor.Key;
        var validator = CustomerValidator(key, "Dedicated", CustomerNow);

        // Unsupported format version, signed by the trusted key.
        var badVersion = vendor.Payload with { FormatVersion = 99 };
        Assert.False(validator.Validate(Resign(badVersion, key, CanonicalJson.SerializePayload(vendor.Payload).Replace(
            $"\"formatVersion\":{LicensePayload.SubjectEntitlementFormatVersion}", "\"formatVersion\":99", StringComparison.Ordinal)),
            vendor.InstallationId).Success);

        // Company allocated a module its Subject never purchased (entitlement not purchased).
        var company = vendor.Payload.CompanyEntitlements![0]! with { Modules = ["finance", "sales"] };
        var unpurchased = vendor.Payload with { CompanyEntitlements = [company] };
        var unpurchasedResult = validator.Validate(Resign(unpurchased, key), vendor.InstallationId);
        Assert.False(unpurchasedResult.Success);
        Assert.Equal(LicensePayloadV3ErrorCodes.PayloadV3StructureInvalid, unpurchasedResult.ErrorCode);

        // Valid signature over non-canonical JSON is not accepted.
        var nonCanonical = Resign(vendor.Payload, key, " " + CanonicalJson.SerializePayload(vendor.Payload));
        Assert.False(validator.Validate(nonCanonical, vendor.InstallationId).Success);
    }

    [Fact]
    public async Task EndToEnd_VendorRefusesToIssueAnEntitlementTheSubjectDidNotBuy()
    {
        var fixture = CreateFixture();
        fixture.Subjects.RemoveAt(1);
        var greedy = new VendorCompanyDraftInput(null, "c", ["finance", "sales"], 10,
            Array.Empty<LicenseFeatureEntitlement?>(), SubjectA);

        Assert.False(VendorV3LicenseDraft.TryNormalize(
            [Subject(SubjectA, LicenseSubjectKinds.Legal, ["finance"])], [greedy], fixture.CustomerId, fixture.Subjects,
            LicenseDeploymentModels.Dedicated, 1, ValidFrom, null, null, null, out _, out _));
    }

    [Fact]
    public async Task EndToEnd_Cloud_ExpiringOneModule_BlocksOnlyThatModule_AndContractEndRestricts()
    {
        var financeEnd = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
        var salesEnd = new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);
        var contractEnd = new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var vendor = await IssueCloudAsync(financeEnd, salesEnd, contractEnd);
        using var key = vendor.Key;
        var companyRef = vendor.Payload.CompanyEntitlements![0]!.CompanyReference!;
        var received = Transport(vendor.Envelope);

        var between = financeEnd.AddDays(1);
        var mid = CustomerValidator(key, "Cloud", between).Validate(received, vendor.InstallationId);
        Assert.True(mid.Success, mid.ErrorCode);
        Assert.False(EntitlementPolicyEngine.EvaluateModuleV3(mid.Payload!, companyRef, "finance", between).Allowed);
        Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(mid.Payload!, companyRef, "sales", between).Allowed);

        var afterContract = contractEnd.AddDays(1);
        var ended = CustomerValidator(key, "Cloud", afterContract).Validate(received, vendor.InstallationId);
        Assert.Equal(LicenseStatus.Restricted, ended.Status);

        var beforeValidity = CustomerValidator(key, "Cloud", ValidFrom.AddDays(-1)).Validate(received, vendor.InstallationId);
        Assert.False(beforeValidity.Success);
        Assert.Equal("evaluation_invalid", beforeValidity.ErrorCode);
    }

    [Fact]
    public async Task EndToEnd_ReplayDowngradeAndContractChange_AreRejectedAsSuccessors()
    {
        var vendor = await IssueDedicatedAsync();
        using var key = vendor.Key;
        var current = vendor.Payload with { Sequence = 5 };

        // Positive control: the same content one sequence higher is a legitimate successor, so the rejections
        // below are caused by the replayed sequence, the downgrade or the changed identity, not by a bad base.
        Assert.True(LicenseRevisionRules.TryValidateSuccessor(current, current with { Sequence = 6 }, out var controlError), controlError);
        Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, current with { Sequence = 5 }, out _));
        Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, current with { Sequence = 4 }, out _));
        Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, current with { FormatVersion = 2, Sequence = 6 }, out _));
        Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, current with { LicenseId = "lic-other-0001", Sequence = 6 }, out _));
        Assert.False(LicenseRevisionRules.TryValidateSuccessor(current, current with { InstallationId = Guid.NewGuid().ToString("D"), Sequence = 6 }, out _));
    }

    [Fact]
    public async Task EndToEnd_IssuanceGateStaysClosedForV3_AndLegacyIssuanceIsUnaffected()
    {
        var vendor = await IssueDedicatedAsync();
        using var key = vendor.Key;
        Assert.Equal(LicensePayload.SubjectEntitlementFormatVersion, vendor.Payload.FormatVersion);
        Assert.Equal(VendorV3IssuanceGate.NotReadyCode, VendorV3IssuanceGate.Validate(isV3Draft: true));
        Assert.Null(VendorV3IssuanceGate.Validate(isV3Draft: false));
    }
}
