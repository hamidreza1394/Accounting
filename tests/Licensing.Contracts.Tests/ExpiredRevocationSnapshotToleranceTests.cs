using System.Security.Cryptography;
using System.Text;
using Faranou.Licensing.Contracts;
using Xunit;

namespace Licensing.Contracts.Tests;

/// <summary>Only a perpetual license signed as Dedicated outlives its revocation snapshot.</summary>
public sealed class ExpiredRevocationSnapshotToleranceTests
{
    private const string Installation = "installation-0001";
    private const string LicenseId = "lic-00000003";
    private const string LicenseKid = "license-kid";
    private const string RevocationKid = "revocation-kid";
    private static readonly DateTimeOffset Issued = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task PerpetualDedicated_StaysValidWithAnExpiredSnapshot_ButKnownRevocationStillBlocks()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        var valid = await Pipeline(key, Expired()).ValidateAsync(Sign(Dedicated(), key), Installation);
        var revoked = await Pipeline(key, Expired(LicenseId)).ValidateAsync(Sign(Dedicated(), key), Installation);
        var missing = await Pipeline(key, null).ValidateAsync(Sign(Dedicated(), key), Installation);

        Assert.True(valid.Success, valid.ErrorCode);
        Assert.Equal("license_revoked", revoked.ErrorCode);
        Assert.Equal("offline_revocation_unavailable", missing.ErrorCode);
    }

    [Fact]
    public async Task PerpetualV2SignedDedicated_AlsoStaysValid_UntilRevoked()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payload = new LicensePayload(2, LicenseId, Installation, "faranou-accounting", LicensePayload.KindPerpetual,
            Issued, null, null, 0, 1, new LicenseLimits(3, Array.Empty<string>()))
        {
            DeploymentModel = LicenseDeploymentModels.Dedicated,
            CompanyEntitlements = new CompanyLicenseEntitlement?[]
            {
                new("company-0001", [LicenseSubsystemCodes.Finance], 5, Array.Empty<LicenseFeatureEntitlement?>())
            }
        };

        var valid = await Pipeline(key, Expired()).ValidateAsync(Sign(payload, key), Installation);
        var revoked = await Pipeline(key, Expired(LicenseId)).ValidateAsync(Sign(payload, key), Installation);

        Assert.True(valid.Success, valid.ErrorCode);
        Assert.Equal("license_revoked", revoked.ErrorCode);
        Assert.False(ExpiredRevocationSnapshotTolerance.AppliesTo(
            payload with { DeploymentModel = LicenseDeploymentModels.Cloud }));
    }

    [Theory]
    [InlineData("v1-perpetual")]
    [InlineData("v2-perpetual")]
    [InlineData("v3-cloud-term")]
    public async Task EveryOtherLicense_IsStillBlockedByAnExpiredSnapshot(string kind)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var v1 = new LicensePayload(1, LicenseId, Installation, "faranou-accounting", LicensePayload.KindPerpetual,
            Issued, null, null, 0, 1, new LicenseLimits(3, [LicenseSubsystemCodes.Finance]));
        var payload = kind switch
        {
            "v1-perpetual" => v1,
            "v2-perpetual" => v1 with
            {
                FormatVersion = 2,
                Limits = new LicenseLimits(3, Array.Empty<string>()),
                CompanyEntitlements = new CompanyLicenseEntitlement?[]
                {
                    new("company-0001", [LicenseSubsystemCodes.Finance], 5, Array.Empty<LicenseFeatureEntitlement?>())
                }
            },
            _ => Cloud()
        };

        var result = await Pipeline(key, Expired(), kind == "v3-cloud-term" ? "Cloud" : "Dedicated")
            .ValidateAsync(Sign(payload, key), Installation);

        Assert.False(ExpiredRevocationSnapshotTolerance.AppliesTo(payload));
        Assert.Equal("offline_revocation_unavailable", result.ErrorCode);
    }

    [Fact]
    public void AllowingExpired_RelaxesOnlyTheExpiry()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow;
        var envelope = SignSnapshot(key, now.AddDays(-10), now.AddDays(-1));

        Assert.False(OfflineRevocationListValidator.TryValidateAndVerify(
            envelope, key.ExportSubjectPublicKeyInfo(), now, 0, out _, out _));
        Assert.True(OfflineRevocationListValidator.TryValidateAndVerifyAllowingExpired(
            envelope, key.ExportSubjectPublicKeyInfo(), now, 0, out var list, out _));
        Assert.Equal(1, list!.Sequence);
        Assert.False(OfflineRevocationListValidator.TryValidateAndVerifyAllowingExpired(
            envelope, other.ExportSubjectPublicKeyInfo(), now, 0, out _, out var signatureError));
        Assert.Equal("offline_revocation_signature_invalid", signatureError);
        Assert.False(OfflineRevocationListValidator.TryValidateAndVerifyAllowingExpired(
            envelope, key.ExportSubjectPublicKeyInfo(), now, 1, out _, out _));
        Assert.False(OfflineRevocationListValidator.TryValidateAndVerifyAllowingExpired(
            SignSnapshot(key, now.AddDays(1), now.AddDays(2)), key.ExportSubjectPublicKeyInfo(), now, 0, out _, out _));
    }

    private static OfflineRevocationListEnvelope SignSnapshot(ECDsa key, DateTimeOffset issued, DateTimeOffset expires)
    {
        var json = OfflineRevocationListValidator.Serialize(
            new OfflineRevocationList(1, "list-0001", 1, issued, expires, []));
        var signature = key.SignData(Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new OfflineRevocationListEnvelope(
            1, RevocationKid, LicenseAlgorithms.EcdsaP256Sha256, json, Convert.ToBase64String(signature));
    }

    private static OfflineRevocationState Expired(params string[] revoked) => new(
        4, new string('a', 64), DateTimeOffset.UtcNow.AddDays(-1),
        new HashSet<string>(revoked, StringComparer.Ordinal));

    private static RevocationAwareLicenseEnvelopeValidator Pipeline(
        ECDsa key, OfflineRevocationState? state, string deploymentMode = "Dedicated") =>
        new(
            new LicenseEnvelopeValidator(
                new StaticTrustedKeyResolver(
                    [new TrustedPublicKey(LicenseKid, LicenseAlgorithms.EcdsaP256Sha256, key.ExportSubjectPublicKeyInfo())]),
                new EcdsaP256Sha256Verifier(),
                new LicenseEvaluator(TimeProvider.System),
                new SubjectEntitlementEnforcementPolicy(true, deploymentMode)),
            new OfflineRevocationConsumer(new NoKeys(), new FixedState(state), TimeProvider.System));

    private static LicenseEnvelope Sign(LicensePayload payload, ECDsa key)
    {
        var json = CanonicalJson.SerializePayload(payload);
        var signature = key.SignData(Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new LicenseEnvelope(LicenseAlgorithms.CurrentFormatVersion, LicenseKid,
            LicenseAlgorithms.EcdsaP256Sha256, json, Convert.ToBase64String(signature));
    }

    private static LicensePayload Dedicated() =>
        V3(LicenseDeploymentModels.Dedicated, LicensePayload.KindPerpetual, null, new LicenseModuleTerm(LicenseSubsystemCodes.Finance)
        {
            SupportUntil = LicenseOptionalDate.Null,
            UpdatesUntil = LicenseOptionalDate.Null
        });

    private static LicensePayload Cloud()
    {
        var until = DateTimeOffset.UtcNow.AddYears(1);
        until = new DateTimeOffset(until.Year, until.Month, until.Day, 0, 0, 0, TimeSpan.Zero);
        return V3(LicenseDeploymentModels.Cloud, LicensePayload.KindTerm, until,
            new LicenseModuleTerm(LicenseSubsystemCodes.Finance) { AccessUntil = LicenseOptionalDate.At(until) });
    }

    private static LicensePayload V3(string deployment, string kind, DateTimeOffset? expires, LicenseModuleTerm term) =>
        new(3, LicenseId, Installation, "faranou-accounting", kind, Issued, Issued, expires, 0, 1,
            new LicenseLimits(3, Array.Empty<string>()))
        {
            DeploymentModel = deployment,
            Subjects =
            [
                new LicenseSubjectEntitlement("subject-0001", LicenseSubjectKinds.Legal,
                    [LicenseSubsystemCodes.Finance], [term], [])
            ],
            CompanyEntitlements = new CompanyLicenseEntitlement?[]
            {
                new("company-0001", [LicenseSubsystemCodes.Finance], 5, Array.Empty<LicenseFeatureEntitlement?>())
                {
                    SubjectReference = "subject-0001"
                }
            }
        };

    private sealed class NoKeys : IOfflineRevocationKeyResolver
    {
        public bool TryResolve(string keyId, out ReadOnlyMemory<byte> trustedPublicKeySpki)
        {
            trustedPublicKeySpki = default;
            return false;
        }
    }

    private sealed class FixedState(OfflineRevocationState? state) : IOfflineRevocationStateStore
    {
        public Task<OfflineRevocationState?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(state);

        public Task<bool> TryApplyAsync(OfflineRevocationList list, OfflineRevocationListEnvelope envelope,
            string snapshotDigest, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }
}
