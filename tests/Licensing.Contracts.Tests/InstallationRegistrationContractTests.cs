using System.Security.Cryptography;
using System.Text;
using Faranou.Licensing.Contracts;
using Xunit;

namespace Licensing.Contracts.Tests;

public sealed class InstallationRegistrationContractTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ValidCustomerSignedRegistrationRequest_IsAccepted()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = SampleRequest(key);
        var valid = InstallationRegistrationContract.TryValidateAndVerifyRequest(
            SignRequest(key, request), Now, out var parsed, out var error);
        Assert.True(valid, error);
        Assert.NotNull(parsed);
        Assert.Equal(request.InstallationId, parsed!.InstallationId);
        Assert.Equal("SoftwareProtected", parsed.Identity.AssuranceLevel);
    }

    [Fact]
    public void TamperedRegistrationRequest_IsRejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignRequest(key, SampleRequest(key)) with { RequestJson = "tampered" };
        Assert.False(InstallationRegistrationContract.TryValidateAndVerifyRequest(
            envelope, Now, out var parsed, out var error));
        Assert.Null(parsed);
        Assert.Equal("installation_registration_payload_invalid", error);
    }

    [Fact]
    public void RegistrationRequestWithWrongKeyId_IsRejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignRequest(key, SampleRequest(key)) with { KeyId = "another-key-id" };
        Assert.False(InstallationRegistrationContract.TryValidateAndVerifyRequest(
            envelope, Now, out var parsed, out var error));
        Assert.Null(parsed);
        Assert.Equal("installation_registration_signature_invalid", error);
    }

    [Fact]
    public void CloudRegistrationWithoutProvider_IsRejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = SampleRequest(key) with
        {
            Hardware = SampleHardware() with { MachineKind = "Cloud", CloudProvider = null }
        };
        Assert.False(InstallationRegistrationContract.TryValidateAndVerifyRequest(
            SignRequest(key, request), Now, out var parsed, out var error));
        Assert.Null(parsed);
        Assert.Equal("installation_registration_payload_invalid", error);
    }

    [Fact]
    public void ValidVendorSignedResponse_IsAcceptedOnlyForOriginalRequest()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = SampleRequest(customerKey);
        var valid = InstallationRegistrationContract.TryValidateAndVerifyResponse(
            SignResponse(vendorKey, SampleResponse(request)), vendorKey.ExportSubjectPublicKeyInfo(),
            request, Now, out var parsed, out var error);
        Assert.True(valid, error);
        Assert.NotNull(parsed);
        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, parsed!.Decision);
    }

    [Fact]
    public void VendorResponseBoundToAnotherNonce_IsRejected()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = SampleRequest(customerKey);
        var response = SampleResponse(request) with
        {
            Nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        };
        Assert.False(InstallationRegistrationContract.TryValidateAndVerifyResponse(
            SignResponse(vendorKey, response), vendorKey.ExportSubjectPublicKeyInfo(),
            request, Now, out var parsed, out var error));
        Assert.Null(parsed);
        Assert.Equal("installation_registration_response_binding_mismatch", error);
    }

    [Fact]
    public void AcceptedResponseWithoutTheSignedBaselineVersion_IsRejected()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = SampleRequest(customerKey);
        var response = SampleResponse(request) with { BaselineVersion = null };
        Assert.False(InstallationRegistrationContract.TryValidateAndVerifyResponse(
            SignResponse(vendorKey, response), vendorKey.ExportSubjectPublicKeyInfo(),
            request, Now, out var parsed, out var error));
        Assert.Null(parsed);
        Assert.Equal("installation_registration_response_payload_invalid", error);
    }

    [Fact]
    public void AcceptedResponseWithBaselineVersionBelowOne_IsRejected()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = SampleRequest(customerKey);
        var response = SampleResponse(request) with { BaselineVersion = 0 };
        Assert.False(InstallationRegistrationContract.TryValidateAndVerifyResponse(
            SignResponse(vendorKey, response), vendorKey.ExportSubjectPublicKeyInfo(),
            request, Now, out var parsed, out var error));
        Assert.Null(parsed);
        Assert.Equal("installation_registration_response_payload_invalid", error);
    }

    [Fact]
    public void NonAcceptedDecision_MustNotCarryABaselineVersion()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = SampleRequest(customerKey);
        var pending = SampleResponse(request) with
        {
            Decision = InstallationRegistrationContract.DecisionPendingReview,
            VendorInstallationReference = null,
            ErrorCode = "installation_registration_second_server_pending_review",
            BaselineVersion = 2,
        };
        Assert.False(InstallationRegistrationContract.TryValidateAndVerifyResponse(
            SignResponse(vendorKey, pending), vendorKey.ExportSubjectPublicKeyInfo(),
            request, Now, out var parsed, out var error));
        Assert.Null(parsed);
        Assert.Equal("installation_registration_response_payload_invalid", error);

        var pendingWithoutVersion = pending with { BaselineVersion = null };
        var valid = InstallationRegistrationContract.TryValidateAndVerifyResponse(
            SignResponse(vendorKey, pendingWithoutVersion), vendorKey.ExportSubjectPublicKeyInfo(),
            request, Now, out var parsedPending, out var pendingError);
        Assert.True(valid, pendingError);
        Assert.Equal(InstallationRegistrationContract.DecisionPendingReview, parsedPending!.Decision);
        Assert.Null(parsedPending.BaselineVersion);
    }

    [Fact]
    public void ExpiredVendorResponse_IsRejected()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = SampleRequest(customerKey);
        var response = SampleResponse(request) with { ValidUntilUtc = Now.AddSeconds(-1) };
        Assert.False(InstallationRegistrationContract.TryValidateAndVerifyResponse(
            SignResponse(vendorKey, response), vendorKey.ExportSubjectPublicKeyInfo(),
            request, Now, out var parsed, out var error));
        Assert.Null(parsed);
        Assert.Equal("installation_registration_response_payload_invalid", error);
    }

    private static InstallationRegistrationRequestEnvelope SignRequest(
        ECDsa key, InstallationRegistrationRequest request)
    {
        var json = InstallationRegistrationContract.SerializeRequest(request);
        var signature = key.SignData(Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new(1, request.Identity.KeyId, LicenseAlgorithms.EcdsaP256Sha256,
            json, Convert.ToBase64String(signature));
    }

    private static InstallationRegistrationResponseEnvelope SignResponse(
        ECDsa key, InstallationRegistrationResponse response)
    {
        var json = InstallationRegistrationContract.SerializeResponse(response);
        var signature = key.SignData(Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new(1, "vendor-install-registration-key-1", LicenseAlgorithms.EcdsaP256Sha256,
            json, Convert.ToBase64String(signature));
    }

    private static InstallationRegistrationRequest SampleRequest(ECDsa key)
    {
        var publicKey = key.ExportSubjectPublicKeyInfo();
        return new(1, "request-0001", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            "customer-0001", "installation-0001", "FARANOU", "1.0.0", Now.AddMinutes(-1),
            new("license-install-key-0001", 1, "Microsoft Software Key Storage Provider",
                "SoftwareProtected", Convert.ToHexString(SHA256.HashData(publicKey)).ToLowerInvariant(),
                Convert.ToBase64String(publicKey), new string('a', 64)),
            SampleHardware(),
            new(1, "Windows", "Windows Server", "2022", "20348", "x64",
                "16.0.1000.6", "Standard", "10.0.0", "1.0.0"));
    }

    private static InstallationHardwareProfile SampleHardware() => new(
        1, "Dedicated", null, null, "GenuineIntel", "Xeon", 8,
        32L * 1024 * 1024 * 1024, "Dell Inc.", "PowerEdge", "Dell", "2.1.0",
        1L * 1024 * 1024 * 1024 * 1024);

    private static InstallationRegistrationResponse SampleResponse(InstallationRegistrationRequest request) => new(
        1, request.RequestId, request.Nonce, request.CustomerReference, request.InstallationId,
        "vendor-installation-0001",
        InstallationRegistrationContract.ComputeHardwareProfileSha256(request.Hardware),
        request.Identity.PublicKeyFingerprintSha256, InstallationRegistrationContract.DecisionAccepted,
        Now, Now.AddDays(7), null, BaselineVersion: 1);
}
