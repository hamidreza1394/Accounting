using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Faranou.Licensing.Contracts;

public sealed record InstallationRegistrationRequest(
    int SchemaVersion, string RequestId, string Nonce, string CustomerReference,
    string InstallationId, string ProductCode, string ProductVersion, DateTimeOffset CreatedAtUtc,
    InstallationIdentityPublicMetadata Identity, InstallationHardwareProfile Hardware,
    InstallationSoftwareProfile Software);

/// <summary>Public metadata only. The installation private key is never part of a request.</summary>
public sealed record InstallationIdentityPublicMetadata(
    string KeyId, int KeyVersion, string ProviderName, string AssuranceLevel,
    string PublicKeyFingerprintSha256, string PublicKeySubjectPublicKeyInfoBase64,
    string OsInstallationMarkerDigestSha256);

/// <summary>Minimal comparison facts. Raw serials, MACs, MachineGuid, secrets and business data are excluded.</summary>
public sealed record InstallationHardwareProfile(
    int SchemaVersion, string MachineKind, string? CloudProvider, string? CloudInstanceIdentityDigestSha256,
    string? CpuVendor, string? CpuModel, int? LogicalProcessorCount, long? PhysicalMemoryBytes,
    string? MotherboardManufacturer, string? MotherboardProduct, string? BiosVendor, string? BiosVersion,
    long? SystemDiskCapacityBytes);

public sealed record InstallationSoftwareProfile(
    int SchemaVersion, string OperatingSystemFamily, string OperatingSystemName,
    string OperatingSystemVersion, string? OperatingSystemBuild, string Architecture,
    string? SqlServerProductVersion, string? SqlServerEdition, string DotNetRuntimeVersion,
    string FaranouProductVersion);

public sealed record InstallationRegistrationRequestEnvelope(
    int FormatVersion, string KeyId, string Algorithm, string RequestJson, string SignatureBase64);

public sealed record InstallationRegistrationResponse(
    int SchemaVersion, string RequestId, string Nonce, string CustomerReference, string InstallationId,
    string? VendorInstallationReference, string HardwareProfileSha256, string PublicKeyFingerprintSha256,
    string Decision, DateTimeOffset IssuedAtUtc, DateTimeOffset? ValidUntilUtc, string? ErrorCode,
    int? BaselineVersion);

public sealed record InstallationRegistrationResponseEnvelope(
    int FormatVersion, string KeyId, string Algorithm, string ResponseJson, string SignatureBase64);

/// <summary>
/// Strict canonical contracts for the first Customer-to-Vendor installation registration exchange.
/// ECDSA P-256/SHA-256 signatures use IEEE P1363 encoding, consistent with existing licensing envelopes.
/// </summary>
public static class InstallationRegistrationContract
{
    public const int CurrentSchemaVersion = 1;
    public const int MaxRequestJsonChars = 48 * 1024;
    public const int MaxResponseJsonChars = 8 * 1024;
    public const int MaxHardwareTextChars = 256;
    public const int MaxSoftwareTextChars = 128;
    public const string DecisionAccepted = "Accepted";
    public const string DecisionPendingReview = "PendingReview";
    public const string DecisionRejected = "Rejected";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 12,
        WriteIndented = false
    };

    public static string SerializeRequest(InstallationRegistrationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return JsonSerializer.Serialize(request, JsonOptions);
    }

    public static string SerializeResponse(InstallationRegistrationResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return JsonSerializer.Serialize(response, JsonOptions);
    }

    public static string ComputeHardwareProfileSha256(InstallationHardwareProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(profile, JsonOptions)))).ToLowerInvariant();
    }

    public static bool TryValidateAndVerifyRequest(
        InstallationRegistrationRequestEnvelope? envelope, DateTimeOffset nowUtc,
        out InstallationRegistrationRequest? request, out string errorCode)
    {
        request = null;
        errorCode = "installation_registration_request_invalid";
        if (envelope is null || envelope.FormatVersion != CurrentSchemaVersion ||
            !HasBounded(envelope.KeyId, 128) || envelope.Algorithm != LicenseAlgorithms.EcdsaP256Sha256 ||
            string.IsNullOrEmpty(envelope.RequestJson) || envelope.RequestJson.Length > MaxRequestJsonChars ||
            string.IsNullOrEmpty(envelope.SignatureBase64))
        {
            errorCode = "installation_registration_envelope_invalid";
            return false;
        }

        byte[] signature;
        try { signature = Convert.FromBase64String(envelope.SignatureBase64); }
        catch (FormatException)
        {
            errorCode = "installation_registration_signature_invalid";
            return false;
        }
        if (signature.Length != 64)
        {
            errorCode = "installation_registration_signature_invalid";
            return false;
        }

        try
        {
            request = JsonSerializer.Deserialize<InstallationRegistrationRequest>(envelope.RequestJson, JsonOptions);
        }
        catch (JsonException)
        {
            errorCode = "installation_registration_payload_invalid";
            return false;
        }

        if (request is null || !string.Equals(SerializeRequest(request), envelope.RequestJson, StringComparison.Ordinal) ||
            !ValidateRequest(request, nowUtc))
        {
            request = null;
            errorCode = "installation_registration_payload_invalid";
            return false;
        }

        try
        {
            var publicKey = Convert.FromBase64String(request.Identity.PublicKeySubjectPublicKeyInfoBase64);
            using var verifier = ECDsa.Create();
            verifier.ImportSubjectPublicKeyInfo(publicKey, out var bytesRead);
            var fingerprint = Convert.ToHexString(SHA256.HashData(publicKey)).ToLowerInvariant();
            if (bytesRead != publicKey.Length || verifier.KeySize != 256 ||
                !string.Equals(fingerprint, request.Identity.PublicKeyFingerprintSha256, StringComparison.Ordinal) ||
                !string.Equals(envelope.KeyId, request.Identity.KeyId, StringComparison.Ordinal) ||
                !verifier.VerifyData(Encoding.UTF8.GetBytes(envelope.RequestJson), signature,
                    HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            {
                request = null;
                errorCode = "installation_registration_signature_invalid";
                return false;
            }
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or ArgumentException)
        {
            request = null;
            errorCode = "installation_registration_public_key_invalid";
            return false;
        }

        errorCode = string.Empty;
        return true;
    }

    public static bool TryValidateAndVerifyResponse(
        InstallationRegistrationResponseEnvelope? envelope,
        ReadOnlySpan<byte> trustedVendorPublicKeySubjectPublicKeyInfo,
        InstallationRegistrationRequest expectedRequest, DateTimeOffset nowUtc,
        out InstallationRegistrationResponse? response, out string errorCode)
    {
        ArgumentNullException.ThrowIfNull(expectedRequest);
        response = null;
        errorCode = "installation_registration_response_invalid";
        if (envelope is null || envelope.FormatVersion != CurrentSchemaVersion ||
            !HasBounded(envelope.KeyId, 128) || envelope.Algorithm != LicenseAlgorithms.EcdsaP256Sha256 ||
            string.IsNullOrEmpty(envelope.ResponseJson) || envelope.ResponseJson.Length > MaxResponseJsonChars ||
            string.IsNullOrEmpty(envelope.SignatureBase64) ||
            trustedVendorPublicKeySubjectPublicKeyInfo.IsEmpty ||
            trustedVendorPublicKeySubjectPublicKeyInfo.Length > LicenseInputLimits.MaxPublicKeyBytes)
        {
            errorCode = "installation_registration_response_envelope_invalid";
            return false;
        }

        byte[] signature;
        try { signature = Convert.FromBase64String(envelope.SignatureBase64); }
        catch (FormatException)
        {
            errorCode = "installation_registration_response_signature_invalid";
            return false;
        }
        if (signature.Length != 64)
        {
            errorCode = "installation_registration_response_signature_invalid";
            return false;
        }

        try
        {
            using var verifier = ECDsa.Create();
            verifier.ImportSubjectPublicKeyInfo(trustedVendorPublicKeySubjectPublicKeyInfo, out var bytesRead);
            if (bytesRead != trustedVendorPublicKeySubjectPublicKeyInfo.Length || verifier.KeySize != 256 ||
                !verifier.VerifyData(Encoding.UTF8.GetBytes(envelope.ResponseJson), signature,
                    HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            {
                errorCode = "installation_registration_response_signature_invalid";
                return false;
            }
        }
        catch (CryptographicException)
        {
            errorCode = "installation_registration_vendor_key_invalid";
            return false;
        }

        try { response = JsonSerializer.Deserialize<InstallationRegistrationResponse>(envelope.ResponseJson, JsonOptions); }
        catch (JsonException)
        {
            errorCode = "installation_registration_response_payload_invalid";
            return false;
        }

        if (response is null || !string.Equals(SerializeResponse(response), envelope.ResponseJson, StringComparison.Ordinal) ||
            response.SchemaVersion != CurrentSchemaVersion ||
            !HasBounded(response.RequestId, 128) || !HasBounded(response.Nonce, 128) ||
            !HasBounded(response.CustomerReference, 128) || !HasBounded(response.InstallationId, 128) ||
            (response.VendorInstallationReference is not null && !HasBounded(response.VendorInstallationReference, 128)) ||
            (response.Decision == DecisionAccepted && !HasBounded(response.VendorInstallationReference, 128)) ||
            !IsSha256(response.HardwareProfileSha256) || !IsSha256(response.PublicKeyFingerprintSha256) ||
            response.Decision is not (DecisionAccepted or DecisionPendingReview or DecisionRejected) ||
            // The Vendor-signed baseline version is the authoritative ordering fact of the
            // installation registration history: every Accepted decision carries it, so an old
            // response can never displace a newer baseline on the Customer. Non-accepted
            // decisions never mutate the baseline and carry no version.
            (response.Decision == DecisionAccepted && response.BaselineVersion is not >= 1) ||
            (response.Decision != DecisionAccepted && response.BaselineVersion is not null) ||
            response.IssuedAtUtc == default || response.IssuedAtUtc > nowUtc.AddMinutes(2) ||
            (response.ValidUntilUtc is { } expiry && (expiry <= response.IssuedAtUtc || expiry <= nowUtc)) ||
            response.ErrorCode is { Length: > 128 } ||
            (response.Decision == DecisionRejected && string.IsNullOrWhiteSpace(response.ErrorCode)))
        {
            response = null;
            errorCode = "installation_registration_response_payload_invalid";
            return false;
        }

        if (!string.Equals(response.RequestId, expectedRequest.RequestId, StringComparison.Ordinal) ||
            !string.Equals(response.Nonce, expectedRequest.Nonce, StringComparison.Ordinal) ||
            !string.Equals(response.CustomerReference, expectedRequest.CustomerReference, StringComparison.Ordinal) ||
            !string.Equals(response.InstallationId, expectedRequest.InstallationId, StringComparison.Ordinal) ||
            !string.Equals(response.HardwareProfileSha256, ComputeHardwareProfileSha256(expectedRequest.Hardware), StringComparison.Ordinal) ||
            !string.Equals(response.PublicKeyFingerprintSha256, expectedRequest.Identity.PublicKeyFingerprintSha256, StringComparison.Ordinal))
        {
            response = null;
            errorCode = "installation_registration_response_binding_mismatch";
            return false;
        }

        errorCode = string.Empty;
        return true;
    }

    private static bool ValidateRequest(InstallationRegistrationRequest request, DateTimeOffset nowUtc)
    {
        if (request.SchemaVersion != CurrentSchemaVersion ||
            !HasBounded(request.RequestId, 128) || !IsBase64Length(request.Nonce, 32) ||
            !HasBounded(request.CustomerReference, 128) || !HasIdentifier(request.InstallationId, 128) ||
            !HasIdentifier(request.ProductCode, LicenseInputLimits.MaxCodeChars) ||
            !HasBounded(request.ProductVersion, MaxSoftwareTextChars) ||
            request.CreatedAtUtc == default || request.CreatedAtUtc > nowUtc.AddMinutes(5) ||
            request.Identity is null || !HasBounded(request.Identity.KeyId, 128) ||
            request.Identity.KeyVersion < 1 ||
            request.Identity.AssuranceLevel is not ("HardwareTpm" or "SoftwareProtected") ||
            !IsSha256(request.Identity.PublicKeyFingerprintSha256) ||
            !IsSha256(request.Identity.OsInstallationMarkerDigestSha256) ||
            !IsBase64Bounded(request.Identity.PublicKeySubjectPublicKeyInfoBase64, LicenseInputLimits.MaxPublicKeyBytes) ||
            request.Hardware is null || request.Hardware.SchemaVersion != CurrentSchemaVersion ||
            request.Hardware.MachineKind is not ("Dedicated" or "Cloud") ||
            !OptionalText(request.Hardware.CloudProvider, MaxHardwareTextChars) ||
            !OptionalSha256(request.Hardware.CloudInstanceIdentityDigestSha256) ||
            !OptionalText(request.Hardware.CpuVendor, MaxHardwareTextChars) ||
            !OptionalText(request.Hardware.CpuModel, MaxHardwareTextChars) ||
            !OptionalRange(request.Hardware.LogicalProcessorCount, 1, 4096) ||
            !OptionalRange(request.Hardware.PhysicalMemoryBytes, 1, 16L * 1024 * 1024 * 1024 * 1024) ||
            !OptionalText(request.Hardware.MotherboardManufacturer, MaxHardwareTextChars) ||
            !OptionalText(request.Hardware.MotherboardProduct, MaxHardwareTextChars) ||
            !OptionalText(request.Hardware.BiosVendor, MaxHardwareTextChars) ||
            !OptionalText(request.Hardware.BiosVersion, MaxHardwareTextChars) ||
            !OptionalRange(request.Hardware.SystemDiskCapacityBytes, 1, 1024L * 1024 * 1024 * 1024 * 1024) ||
            request.Software is null || request.Software.SchemaVersion != CurrentSchemaVersion ||
            request.Software.OperatingSystemFamily != "Windows" ||
            !HasBounded(request.Software.OperatingSystemName, MaxSoftwareTextChars) ||
            !HasBounded(request.Software.OperatingSystemVersion, MaxSoftwareTextChars) ||
            !OptionalText(request.Software.OperatingSystemBuild, MaxSoftwareTextChars) ||
            !HasBounded(request.Software.Architecture, 32) ||
            !OptionalText(request.Software.SqlServerProductVersion, MaxSoftwareTextChars) ||
            !OptionalText(request.Software.SqlServerEdition, MaxSoftwareTextChars) ||
            !HasBounded(request.Software.DotNetRuntimeVersion, MaxSoftwareTextChars) ||
            !HasBounded(request.Software.FaranouProductVersion, MaxSoftwareTextChars))
            return false;

        if (request.Identity.AssuranceLevel == "HardwareTpm" &&
            request.Identity.ProviderName != "Microsoft Platform Crypto Provider")
            return false;
        if (request.Identity.AssuranceLevel == "SoftwareProtected" &&
            request.Identity.ProviderName != "Microsoft Software Key Storage Provider")
            return false;
        if (request.Hardware.MachineKind == "Cloud" &&
            string.IsNullOrWhiteSpace(request.Hardware.CloudProvider))
            return false;
        return request.Hardware.MachineKind != "Dedicated" ||
            request.Hardware.CpuModel is not null || request.Hardware.MotherboardProduct is not null;
    }

    private static bool HasBounded(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength &&
        value == value.Trim() && !value.Any(char.IsControl);

    private static bool HasIdentifier(string? value, int maxLength) =>
        HasBounded(value, maxLength) && value!.All(c =>
            c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-');

    private static bool OptionalText(string? value, int maxLength) => value is null || HasBounded(value, maxLength);
    private static bool OptionalSha256(string? value) => value is null || IsSha256(value);
    private static bool IsSha256(string? value) => value is { Length: 64 } &&
        value.All(Uri.IsHexDigit) && value == value.ToLowerInvariant();

    private static bool IsBase64Length(string? value, int expectedBytes) =>
        IsBase64Bounded(value, expectedBytes) && Convert.FromBase64String(value!).Length == expectedBytes;

    private static bool IsBase64Bounded(string? value, int maxBytes)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > ((maxBytes + 2) / 3) * 4 + 4)
            return false;
        try { return Convert.FromBase64String(value).Length <= maxBytes; }
        catch (FormatException) { return false; }
    }

    private static bool OptionalRange(int? value, int min, int max) => value is null || (value >= min && value <= max);
    private static bool OptionalRange(long? value, long min, long max) => value is null || (value >= min && value <= max);
}
