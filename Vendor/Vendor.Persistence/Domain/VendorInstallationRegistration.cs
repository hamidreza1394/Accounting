namespace Faranou.Vendor.Persistence.Domain;

/// <summary>Row states of the versioned installation registration baseline.</summary>
public static class VendorInstallationRegistrationStatuses
{
    /// <summary>The authoritative accepted baseline of this installation (at most one per installation).</summary>
    public const string Current = "Current";

    /// <summary>A baseline version replaced by a newer accepted version of the same installation.</summary>
    public const string Superseded = "Superseded";

    /// <summary>A recorded change that waits for an authorized operator decision; it never supersedes the current baseline.</summary>
    public const string PendingReview = "PendingReview";

    /// <summary>A pending review explicitly rejected by an authorized operator; history is preserved.</summary>
    public const string Rejected = "Rejected";
}

/// <summary>
/// Vendor-side versioned baseline of one customer server installation identity, registered from a
/// signed <c>InstallationRegistrationRequestEnvelope</c> (PR #991 contract). It stores public,
/// secret-free metadata only: no private key, no serial number, no MAC address, no MachineGuid,
/// no connection string and no business data. The <c>AssuranceLevel</c> is carried honestly —
/// a <c>SoftwareProtected</c> installation is never recorded as <c>HardwareTpm</c>.
/// </summary>
public sealed class VendorInstallationRegistration
{
    public Guid Id { get; set; }

    /// <summary>Opaque customer reference from the request; the link to a real customer account is a separate authorization layer.</summary>
    public string CustomerReference { get; set; } = string.Empty;

    public string InstallationId { get; set; } = string.Empty;

    /// <summary>Version of this baseline for the installation; versions increase only with accepted updates.</summary>
    public int BaselineVersion { get; set; }

    /// <summary><see cref="VendorInstallationRegistrationStatuses"/>.</summary>
    public string Status { get; set; } = VendorInstallationRegistrationStatuses.Current;

    /// <summary><c>Accepted</c>, <c>PendingReview</c> or <c>Rejected</c> (PR #991 decisions).</summary>
    public string Decision { get; set; } = string.Empty;

    public string? ErrorCode { get; set; }

    /// <summary>Stable opaque reference generated on first acceptance and kept across accepted baseline updates.</summary>
    public string? VendorInstallationReference { get; set; }

    public string KeyId { get; set; } = string.Empty;

    public int KeyVersion { get; set; }

    /// <summary>SHA-256 of the installation public key SPKI (hex, lowercase).</summary>
    public string PublicKeyFingerprintSha256 { get; set; } = string.Empty;

    /// <summary><c>HardwareTpm</c> or <c>SoftwareProtected</c>; never upgraded by the Vendor.</summary>
    public string AssuranceLevel { get; set; } = string.Empty;

    public string ProviderName { get; set; } = string.Empty;

    /// <summary><c>Dedicated</c> or <c>Cloud</c>.</summary>
    public string MachineKind { get; set; } = string.Empty;

    public string? CloudProvider { get; set; }

    /// <summary>Canonical hardware profile JSON exactly as signed by the customer.</summary>
    public string HardwareProfileJson { get; set; } = string.Empty;

    /// <summary>SHA-256 over the canonical hardware profile JSON (hex, lowercase).</summary>
    public string HardwareProfileSha256 { get; set; } = string.Empty;

    /// <summary>Canonical software profile JSON exactly as signed by the customer.</summary>
    public string SoftwareProfileJson { get; set; } = string.Empty;

    public string ProductCode { get; set; } = string.Empty;

    public string ProductVersion { get; set; } = string.Empty;

    /// <summary>Request identifier of the exchange that produced this row (also stored in the consumed-requests registry).</summary>
    public string RequestId { get; set; } = string.Empty;

    public DateTimeOffset RegisteredAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public byte[] RowVersion { get; set; } = [];
}

/// <summary>
/// Registry of every consumed registration request. It is the replay-protection memory of the
/// Vendor: the same <c>RequestId</c> always replays the exact stored signed response (idempotent
/// retries), and a <c>RequestId</c> or <c>Nonce</c> reused with different content is a conflict.
/// </summary>
public sealed class VendorInstallationRegistrationConsumedRequest
{
    /// <summary>Primary key; the contract request identifier.</summary>
    public string RequestId { get; set; } = string.Empty;

    /// <summary>The contract nonce (32 random bytes, base64); unique across all consumed requests.</summary>
    public string Nonce { get; set; } = string.Empty;

    /// <summary>SHA-256 of the canonical request JSON; equal hashes prove byte-identical retries.</summary>
    public string RequestJsonSha256 { get; set; } = string.Empty;

    public string InstallationId { get; set; } = string.Empty;

    public string CustomerReference { get; set; } = string.Empty;

    /// <summary>Decision recorded in the stored response.</summary>
    public string Decision { get; set; } = string.Empty;

    /// <summary>The exact signed response JSON returned to identical retries.</summary>
    public string ResponseJson { get; set; } = string.Empty;

    public string SignatureBase64 { get; set; } = string.Empty;

    public string ResponseKeyId { get; set; } = string.Empty;

    public DateTimeOffset ConsumedAtUtc { get; set; }
}
