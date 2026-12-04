using System;

namespace Domain;

/// <summary>
/// Durable inbox of the signed Vendor operational commands (lock/unlock) this customer
/// installation accepted and recorded (D-131). Recording is not applying. A row exists only for a command whose signature was verified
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
    // The names mirror Faranou.Licensing.Contracts.VendorMessageDeliveryState. Stage 1 imports,
    // authenticates, validates and records in one serialized transaction, so a stored row is
    // Validated: no lock or unlock has been executed. A refused command is never stored (D-134).
    public const string StateValidated = "Validated";

    // Reserved for stage 2, which may set it (together with AppliedAtUtc) only in the transaction
    // that executes the real lock or unlock effect. Nothing in stage 1 writes it.
    public const string StateApplied = "Applied";

    /// <summary>Stage 2 execution failed transiently and may be safely retried before expiry.</summary>
    public const string StateFailed = "Failed";

    /// <summary>A previously recorded Validated command expired before it could be applied.</summary>
    public const string StateExpired = "Expired";

    /// <summary>An older unapplied Validated command was superseded by a newer overlapping command.</summary>
    public const string StateSuperseded = "Superseded";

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
    public string State { get; set; } = StateValidated;

    public DateTime ReceivedAtUtc { get; set; }

    /// <summary>Time the effect of the command was executed; null until stage 2 executes it.</summary>
    public DateTime? AppliedAtUtc { get; set; }

    /// <summary>Stage 2/3 real processing start timestamp (UTC).</summary>
    public DateTime? ProcessingStartedAtUtc { get; set; }

    /// <summary>Stage 2/3 real processing completion timestamp (UTC).</summary>
    public DateTime? ProcessingCompletedAtUtc { get; set; }

    /// <summary>Real elapsed processing duration in milliseconds.</summary>
    public int? ProcessingMilliseconds { get; set; }

    /// <summary>Allow-listed failure code when stage 2 execution fails.</summary>
    public string? ExecutionErrorCode { get; set; }

    /// <summary>Unique identifier of the signed ACK v2 generated for this command.</summary>
    public Guid? AcknowledgementId { get; set; }

    /// <summary>Customer signing key identifier used to sign the ACK envelope.</summary>
    public string? AcknowledgementSigningKeyId { get; set; }

    /// <summary>Signed ACK result (Applied, AlreadyApplied, Rejected, Failed, Expired).</summary>
    public string? AcknowledgementResult { get; set; }

    /// <summary>Stored signed ACK envelope JSON for idempotent retry and offline export.</summary>
    public string? AcknowledgementEnvelopeJson { get; set; }

    public byte[] RowVersion { get; set; } = Array.Empty<byte>();
}
