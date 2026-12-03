using System;

namespace Domain;

/// <summary>
/// Durable inbox of the signed Vendor operational commands (lock/unlock) this customer
/// installation accepted (D-131). A row exists only for a command whose signature was verified
/// over the exact payload bytes, whose payload is structurally valid and canonical, that is
/// addressed to this installation and that passed every consumer binding, replay and ordering
/// rule. The row carries the idempotency, replay and ordering state of the consumer; it is
/// evidence of what was received and never a source of authority.
/// </summary>
/// <remarks>
/// The raw signed payload is not stored: its SHA-256 plus the bounded, non-secret fields of the
/// command are enough to replay the outcome and to audit the decision. The unique indexes on
/// <see cref="CommandId"/>, on (<see cref="InstallationId"/>, <see cref="Nonce"/>) and on
/// (<see cref="InstallationId"/>, <see cref="Sequence"/>) are the database-level guarantee
/// against a duplicate delivery, a replayed nonce and a reused sequence. A refused command is
/// never stored, so it never consumes a sequence.
/// </remarks>
public sealed class VendorOperationalCommandInbox : Seedwork.Entity
{
    // The name mirrors Faranou.Licensing.Contracts.VendorMessageDeliveryState. The online endpoint
    // imports, authenticates, validates and records in one serialized transaction, so it writes the
    // single terminal outcome Applied directly; a refused command is never stored (D-134).
    public const string StateApplied = "Applied";

    /// <summary>Vendor command identifier; the idempotency key of the command.</summary>
    public Guid CommandId { get; set; }

    /// <summary>Installation the signed command is bound to.</summary>
    public string InstallationId { get; set; } = string.Empty;

    /// <summary>Vendor-issued customer reference of the signed command.</summary>
    public string CustomerReference { get; set; } = string.Empty;

    /// <summary>Optional company scope of the signed command; null means the whole installation.</summary>
    public string? CompanyReference { get; set; }

    /// <summary>Tenant resolved on this installation from the signed customer reference.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>Company resolved from the signed company reference through the signed setup record.</summary>
    public Guid? CompanyId { get; set; }

    /// <summary>Monotonic command sequence of the installation.</summary>
    public int Sequence { get; set; }

    /// <summary>Replay nonce of the signed command.</summary>
    public string Nonce { get; set; } = string.Empty;

    /// <summary>"lock" or "unlock".</summary>
    public string Action { get; set; } = string.Empty;

    public string ReasonCode { get; set; } = string.Empty;

    public string? ReasonNote { get; set; }

    public string? ReferenceDocument { get; set; }

    /// <summary>Optional license the Vendor decided the command against.</summary>
    public string? LicenseId { get; set; }

    public int? LicenseSequence { get; set; }

    /// <summary>Key identifier of the trusted Vendor key that signed the command (the issuer).</summary>
    public string VendorKeyId { get; set; } = string.Empty;

    public DateTime IssuedAtUtc { get; set; }

    public DateTime ExpiresAtUtc { get; set; }

    /// <summary>Lowercase SHA-256 hex of the exact signed payload bytes.</summary>
    public string PayloadSha256 { get; set; } = string.Empty;

    /// <summary>Delivery state of the command on this installation.</summary>
    public string State { get; set; } = StateApplied;

    public DateTime ReceivedAtUtc { get; set; }

    public DateTime? AppliedAtUtc { get; set; }

    public byte[] RowVersion { get; set; } = Array.Empty<byte>();
}
