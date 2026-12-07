using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Template.Tests;

/// <summary>
/// D-137 stage 4 (Customer): the signed amendment acknowledgement reflects the real import
/// result, is byte-identical on retry, binds the exact delivered digest, and never claims
/// anything for local/transient failures. Keys are generated per test run; none are committed.
/// </summary>
public sealed class CustomerLicenseAmendmentAcknowledgementServiceTests
{
    private const string InstallationId = "install-123";
    private const string CustomerReference = "customer-ref-0001";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly string RequestId = Guid.Parse("11111111-2222-3333-4444-555555555555").ToString("D");
    private static readonly string Nonce = new('a', 64);

    [Fact]
    public async Task AppliedImport_ProducesVerifiableAppliedAcknowledgementBoundToTheExactDigest()
    {
        using var fx = new Fixture();
        var (envelope, payload) = CreateEnvelope(1);
        fx.Validator.Add(envelope, LicenseValidationResult.Ok(LicenseStatus.Valid, payload));

        var result = await fx.Service.ProcessAsync(
            fx.Packet(envelope), Raw(envelope), InstallationId, null, default);

        Assert.True(result.Acknowledged, result.NotAcknowledgedCode);
        var ack = Verify(fx, result, envelope);
        Assert.Equal("Applied", ack.Result);
        Assert.Null(ack.ErrorCode);
        Assert.Equal(RequestId, ack.RequestId);
        Assert.Equal(Nonce, ack.Nonce);
        Assert.Equal(CustomerReference, ack.CustomerReference);
        Assert.Equal(InstallationId, ack.InstallationId);
        Assert.Equal(Digest(envelope), ack.PayloadSha256);
        Assert.Equal(1, await fx.Database.InstalledLicenses.CountAsync());
    }

    [Fact]
    public async Task RetryAndReacknowledge_ProduceByteIdenticalCanonicalAcknowledgement()
    {
        using var fx = new Fixture();
        var (envelope, payload) = CreateEnvelope(1);
        fx.Validator.Add(envelope, LicenseValidationResult.Ok(LicenseStatus.Valid, payload));
        var packet = fx.Packet(envelope);

        var first = await fx.Service.ProcessAsync(packet, Raw(envelope), InstallationId, null, default);
        await Task.Delay(30);
        var second = await fx.Service.ProcessAsync(packet, Raw(envelope), InstallationId, null, default);
        var third = await fx.Service.ReacknowledgeAppliedAsync(packet, InstallationId, default);

        Assert.True(first.Acknowledged && second.Acknowledged && third.Acknowledged);
        Assert.Equal(first.Acknowledgement!.AcknowledgementJson, second.Acknowledgement!.AcknowledgementJson);
        Assert.Equal(first.Acknowledgement.AcknowledgementJson, third.Acknowledgement!.AcknowledgementJson);
        Assert.Equal(1, await fx.Database.InstalledLicenses.CountAsync());
    }

    [Fact]
    public async Task SequenceDowngrade_IsAcknowledgedAsRejectedWithStableCode_AndNeverAsApplied()
    {
        using var fx = new Fixture();
        var (newer, newerPayload) = CreateEnvelope(2);
        var (older, olderPayload) = CreateEnvelope(1);
        fx.Validator.Add(newer, LicenseValidationResult.Ok(LicenseStatus.Valid, newerPayload));
        fx.Validator.Add(older, LicenseValidationResult.Ok(LicenseStatus.Valid, olderPayload));
        await fx.Service.ProcessAsync(fx.Packet(newer), Raw(newer), InstallationId, null, default);

        var result = await fx.Service.ProcessAsync(fx.Packet(older), Raw(older), InstallationId, null, default);

        Assert.True(result.Acknowledged);
        var ack = Verify(fx, result, older);
        Assert.Equal("Rejected", ack.Result);
        Assert.Equal("license_sequence_replay_or_downgrade", ack.ErrorCode);
        Assert.Equal(1, await fx.Database.InstalledLicenses.CountAsync());
        Assert.Equal(2, (await fx.Database.InstalledLicenses.SingleAsync()).Sequence);
    }

    [Fact]
    public async Task PostSignaturePolicyFailure_IsReportedOnlyAsGenericValidationFailure()
    {
        using var fx = new Fixture();
        var (envelope, _) = CreateEnvelope(1);
        fx.Validator.Add(envelope, LicenseValidationResult.Fail("payload_structure_invalid"));

        var result = await fx.Service.ProcessAsync(
            fx.Packet(envelope), Raw(envelope), InstallationId, null, default);

        Assert.True(result.Acknowledged);
        var ack = Verify(fx, result, envelope);
        Assert.Equal("Rejected", ack.Result);
        Assert.Equal("license_validation_failed", ack.ErrorCode);
        Assert.DoesNotContain("payload_structure_invalid", result.Acknowledgement!.AcknowledgementJson, StringComparison.Ordinal);
        Assert.Empty(fx.Database.InstalledLicenses);
    }

    [Fact]
    public async Task DigestMismatch_MalformedPacket_AndUnknownCustomer_ProduceNoAcknowledgementAndNoImport()
    {
        using var fx = new Fixture();
        var (envelope, payload) = CreateEnvelope(1);
        fx.Validator.Add(envelope, LicenseValidationResult.Ok(LicenseStatus.Valid, payload));
        var good = fx.Packet(envelope);

        var wrongDigest = await fx.Service.ProcessAsync(
            good with { PayloadSha256 = new string('0', 64) }, Raw(envelope), InstallationId, null, default);
        var badNonce = await fx.Service.ProcessAsync(
            good with { Nonce = "NOT-HEX" }, Raw(envelope), InstallationId, null, default);
        var badRequest = await fx.Service.ProcessAsync(
            good with { RequestId = "not-a-guid" }, Raw(envelope), InstallationId, null, default);
        var unknownCustomer = await fx.Service.ProcessAsync(
            good with { CustomerReference = "someone-else" }, Raw(envelope), InstallationId, null, default);

        Assert.All(new[] { wrongDigest, badNonce, badRequest, unknownCustomer }, r => Assert.False(r.Acknowledged));
        Assert.Equal("amendment_payload_digest_mismatch", wrongDigest.NotAcknowledgedCode);
        Assert.Equal("amendment_packet_invalid", badNonce.NotAcknowledgedCode);
        Assert.Equal("amendment_packet_invalid", badRequest.NotAcknowledgedCode);
        Assert.Equal("amendment_customer_reference_unverified", unknownCustomer.NotAcknowledgedCode);
        Assert.Empty(fx.Database.InstalledLicenses);
    }

    [Fact]
    public async Task TransientImportFailure_ProducesNoAcknowledgement()
    {
        using var fx = new Fixture(identityProof: InstallationIdentityProofStatus.InstallationChanged);
        var (envelope, payload) = CreateEnvelope(1);
        fx.Validator.Add(envelope, LicenseValidationResult.Ok(LicenseStatus.Valid, payload));

        var result = await fx.Service.ProcessAsync(
            fx.Packet(envelope), Raw(envelope), InstallationId, null, default);

        Assert.False(result.Acknowledged);
        Assert.Equal("amendment_not_processed", result.NotAcknowledgedCode);
        Assert.Empty(fx.Database.InstalledLicenses);
    }

    [Fact]
    public async Task SignerUnavailable_StillImports_ButNoAckUntilRetry()
    {
        using var fx = new Fixture();
        var (envelope, payload) = CreateEnvelope(1);
        fx.Validator.Add(envelope, LicenseValidationResult.Ok(LicenseStatus.Valid, payload));
        fx.Signer.Available = false;

        var first = await fx.Service.ProcessAsync(fx.Packet(envelope), Raw(envelope), InstallationId, null, default);
        fx.Signer.Available = true;
        var retry = await fx.Service.ReacknowledgeAppliedAsync(fx.Packet(envelope), InstallationId, default);

        Assert.False(first.Acknowledged);
        Assert.Equal("amendment_ack_signer_unavailable", first.NotAcknowledgedCode);
        Assert.True(retry.Acknowledged);
        Assert.Equal("Applied", Verify(fx, retry, envelope).Result);
    }

    [Fact]
    public async Task UntrustedSigningKey_ProducesNoAcknowledgement()
    {
        using var fx = new Fixture();
        var (envelope, payload) = CreateEnvelope(1);
        fx.Validator.Add(envelope, LicenseValidationResult.Ok(LicenseStatus.Valid, payload));
        fx.Trust.Trusted = false;

        var result = await fx.Service.ProcessAsync(fx.Packet(envelope), Raw(envelope), InstallationId, null, default);

        Assert.False(result.Acknowledged);
        Assert.Equal("amendment_ack_signer_key_untrusted", result.NotAcknowledgedCode);
    }

    [Fact]
    public async Task Reacknowledge_WithNothingInstalled_DoesNotClaimApplied()
    {
        using var fx = new Fixture();
        var (envelope, _) = CreateEnvelope(1);

        var result = await fx.Service.ReacknowledgeAppliedAsync(fx.Packet(envelope), InstallationId, default);
        var otherInstallation = await fx.Service.ReacknowledgeAppliedAsync(fx.Packet(envelope), "other-install", default);

        Assert.False(result.Acknowledged);
        Assert.Equal("amendment_not_installed", result.NotAcknowledgedCode);
        Assert.False(otherInstallation.Acknowledged);
    }

    [Theory]
    [InlineData("signature_invalid")]
    [InlineData("kid_unknown")]
    [InlineData("kid_retired")]
    [InlineData("algorithm_not_allowed")]
    [InlineData("evaluation_invalid")]
    [InlineData("payload_not_canonical")]
    [InlineData("offline_revocation_unavailable")]
    public async Task IntegrityOrLocalConfigurationFailures_ProduceNoAcknowledgement(string validatorCode)
    {
        using var fx = new Fixture();
        var (envelope, _) = CreateEnvelope(1);
        fx.Validator.Add(envelope, LicenseValidationResult.Fail(validatorCode));

        var result = await fx.Service.ProcessAsync(fx.Packet(envelope), Raw(envelope), InstallationId, null, default);

        Assert.False(result.Acknowledged);
        Assert.Equal("amendment_not_processed", result.NotAcknowledgedCode);
        Assert.Empty(fx.Database.InstalledLicenses);
    }

    [Fact]
    public async Task AlreadyAppliedAmendment_RetriedAfterANewerOne_IsAcknowledgedAsAppliedNotRejected()
    {
        using var fx = new Fixture();
        var (a, aPayload) = CreateEnvelope(2);
        var (b, bPayload) = CreateEnvelope(3);
        fx.Validator.Add(a, LicenseValidationResult.Ok(LicenseStatus.Valid, aPayload));
        fx.Validator.Add(b, LicenseValidationResult.Ok(LicenseStatus.Valid, bPayload));
        await fx.Service.ProcessAsync(fx.Packet(a), Raw(a), InstallationId, null, default);
        await fx.Service.ProcessAsync(fx.Packet(b), Raw(b), InstallationId, null, default);

        var retryOfA = await fx.Service.ProcessAsync(fx.Packet(a), Raw(a), InstallationId, null, default);

        Assert.True(retryOfA.Acknowledged);
        Assert.Equal("Applied", Verify(fx, retryOfA, a).Result);
    }

    [Fact]
    public async Task InstalledPayload_WithTamperedSignature_IsNotAcknowledged()
    {
        using var fx = new Fixture();
        var (envelope, payload) = CreateEnvelope(1);
        fx.Validator.Add(envelope, LicenseValidationResult.Ok(LicenseStatus.Valid, payload));
        await fx.Service.ProcessAsync(fx.Packet(envelope), Raw(envelope), InstallationId, null, default);
        var tampered = envelope with { SignatureBase64 = "dGFtcGVyZWQ=" };
        fx.Validator.Add(tampered, LicenseValidationResult.Fail("signature_invalid"));

        var result = await fx.Service.ProcessAsync(fx.Packet(envelope), Raw(tampered), InstallationId, null, default);

        Assert.False(result.Acknowledged);
        Assert.Equal("amendment_not_processed", result.NotAcknowledgedCode);
    }

    [Fact]
    public async Task RealVersion3Payload_IsRejectedByTheProductionSupportRule_AndNeverApplied()
    {
        using var fx = new Fixture();
        var v3Json = "{\"formatVersion\":3,\"licenseId\":\"lic-00000003\",\"installationId\":\"install-123\",\"productCode\":\"faranou-accounting\",\"licenseKind\":\"perpetual\",\"deploymentModel\":\"dedicated\",\"issuedAtUtc\":\"2026-01-01T00:00:00.0000000+00:00\",\"notBeforeUtc\":\"2026-01-01T00:00:00.0000000+00:00\",\"graceDays\":0,\"sequence\":1,\"limits\":{\"maxCompanies\":3,\"subsystems\":[]},\"subjects\":[{\"subjectReference\":\"subject-0002\",\"subjectKind\":\"individual\",\"modules\":[],\"moduleTerms\":[],\"features\":[]}],\"companyEntitlements\":[]}";
        Assert.True(CanonicalJson.TryParseCanonicalPayloadV3(v3Json, out var parsed, out var parseError), parseError);
        var envelope = new LicenseEnvelope(1, "license-key-1", "ECDSA-P256-SHA256", v3Json, "c2lnbmF0dXJl");
        // Mirrors the production validator rule that follows signature verification.
        fx.Validator.Add(envelope, LicensePayload.IsSupportedFormatVersion(parsed!.FormatVersion)
            ? LicenseValidationResult.Ok(LicenseStatus.Valid, parsed)
            : LicenseValidationResult.Fail("payload_structure_invalid"));

        var result = await fx.Service.ProcessAsync(fx.Packet(envelope), Raw(envelope), InstallationId, null, default);

        Assert.Equal(3, parsed.FormatVersion);
        Assert.Equal("Rejected", Verify(fx, result, envelope).Result);
        Assert.Empty(fx.Database.InstalledLicenses);
    }

    [Fact]
    public async Task OversizedEnvelope_IsRefusedBeforeHashing()
    {
        using var fx = new Fixture();
        var (envelope, _) = CreateEnvelope(1);

        var result = await fx.Service.ProcessAsync(
            fx.Packet(envelope), new string('x', 300_001), InstallationId, null, default);

        Assert.False(result.Acknowledged);
        Assert.Equal("amendment_payload_digest_mismatch", result.NotAcknowledgedCode);
    }

    private static CustomerProvisioningAcknowledgement Verify(
        Fixture fx, CustomerLicenseAmendmentAckResult result, LicenseEnvelope envelope)
    {
        Assert.True(CustomerProvisioningAcknowledgementValidator.TryValidateAndVerify(
            result.Acknowledgement, fx.Signer.PublicKey, RequestId, Nonce, Digest(envelope),
            CustomerReference, InstallationId, DateTimeOffset.UtcNow, out var ack, out var error), error);
        return ack!;
    }

    private static string Raw(LicenseEnvelope envelope) => JsonSerializer.Serialize(envelope, JsonOptions);

    private static string Digest(LicenseEnvelope envelope) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(envelope.PayloadJson))).ToLowerInvariant();

    private static (LicenseEnvelope Envelope, LicensePayload Payload) CreateEnvelope(int sequence)
    {
        var payload = new LicensePayload(
            1, "license-123", InstallationId, "FARANOU", LicensePayload.KindPerpetual,
            DateTimeOffset.UtcNow, null, null, 0, sequence, LicenseLimits.Empty);
        var json = JsonSerializer.Serialize(payload, JsonOptions);
        return (new LicenseEnvelope(1, "license-key-1", "ECDSA-P256-SHA256", json, "c2lnbmF0dXJl"), payload);
    }

    private sealed class Fixture : IDisposable
    {
        public Fixture(InstallationIdentityProofStatus identityProof = InstallationIdentityProofStatus.Valid)
        {
            Database = new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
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
            Database.Tenants.Add(new Domain.Tenant { Name = "T", CustomerReference = CustomerReference });
            Database.SaveChanges();

            Signer = new TestSigner();
            Trust = new TestTrust(Signer);
            var import = new CustomerLicenseImportService(
                Database, Validator, new FixedProof(identityProof), TimeProvider.System,
                NullLogger<CustomerLicenseImportService>.Instance);
            Service = new CustomerLicenseAmendmentAcknowledgementService(
                Database, import, Signer, Trust, TimeProvider.System,
                NullLogger<CustomerLicenseAmendmentAcknowledgementService>.Instance);
        }

        public Data.DatabaseContext Database { get; }
        public ScriptedValidator Validator { get; } = new();
        public TestSigner Signer { get; }
        public TestTrust Trust { get; }
        public CustomerLicenseAmendmentAcknowledgementService Service { get; }

        public CustomerLicenseAmendmentPacket Packet(LicenseEnvelope envelope) =>
            new(RequestId, Nonce, Digest(envelope), CustomerReference);

        public void Dispose()
        {
            Database.Dispose();
            Signer.Dispose();
        }
    }

    private sealed class FixedProof(InstallationIdentityProofStatus status) : IInstallationIdentityProofVerifier
    {
        public Task<InstallationIdentityProofStatus> VerifyAsync(
            Domain.InstallationIdentity identity, CancellationToken cancellationToken = default) =>
            Task.FromResult(status);
    }

    private sealed class ScriptedValidator : ICustomerLicenseEnvelopeValidator
    {
        private readonly Dictionary<string, LicenseValidationResult> _results = new();

        public void Add(LicenseEnvelope envelope, LicenseValidationResult result) =>
            _results[envelope.PayloadJson + "\\0" + envelope.SignatureBase64] = result;

        public Task<LicenseValidationResult> ValidateAsync(
            LicenseEnvelope envelope, string localInstallationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_results[envelope.PayloadJson + "\\0" + envelope.SignatureBase64]);
    }

    private sealed class TestSigner : ICustomerProvisioningAcknowledgementSigningProvider, IDisposable
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public bool Available { get; set; } = true;
        public byte[] PublicKey => _key.ExportSubjectPublicKeyInfo();

        public Task<CustomerProvisioningAcknowledgementSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalAcknowledgementUtf8, CancellationToken cancellationToken)
        {
            if (!Available)
                return Task.FromResult(new CustomerProvisioningAcknowledgementSigningResult(
                    false, null, null, "provisioning_acknowledgement_signer_unavailable"));
            var signature = _key.SignData(
                canonicalAcknowledgementUtf8.Span, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return Task.FromResult(new CustomerProvisioningAcknowledgementSigningResult(
                true, "ack-key-1", Convert.ToBase64String(signature), null));
        }

        public void Dispose() => _key.Dispose();
    }

    private sealed class TestTrust(TestSigner signer) : ICustomerProvisioningAcknowledgementTrustStore
    {
        public bool Trusted { get; set; } = true;

        public bool TryGetPublicKey(string? keyId, out byte[] subjectPublicKeyInfo)
        {
            subjectPublicKeyInfo = Trusted && keyId == "ack-key-1" ? signer.PublicKey : [];
            return subjectPublicKeyInfo.Length > 0;
        }
    }
}
