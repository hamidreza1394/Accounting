namespace Faranou.Vendor.Persistence.Domain;

/// <summary>
/// Singleton ledger of the global offline-revocation sequence. Every snapshot issuance path — the
/// approval-backed revocation workflow and the activation-bundle assembler — allocates the next
/// sequence through this one row under the same transaction-owned application lock, so a sequence
/// that was ever committed (stored snapshot or bundle-carried snapshot) can never be handed out
/// again and the next issuance always continues above the last committed one.
///
/// The row also remembers the most recently issued envelope so a repeated activation-bundle
/// assembly reuses the identical snapshot (idempotent re-assembly) instead of consuming a new
/// sequence for unchanged revocation state. The immutable <see cref="VendorSignedRevocationSnapshot"/>
/// table keeps recording every approval-backed revocation exactly as before; this ledger adds the
/// missing, mutable "what was already issued" counter without touching that table's per-approval,
/// per-license and per-sequence uniqueness guarantees.
///
/// There is at most one row per database (seeded by migration); a missing row is recreated with the
/// <c>0</c> counter, and the next allocation still takes the maximum of the stored snapshots and the
/// ledger, so a recreated row can never cause a sequence reuse.
/// </summary>
public sealed class VendorOfflineRevocationLedger
{
    /// <summary>Sentinel identity of the single ledger row.</summary>
    public static readonly Guid SingletonId = Guid.Parse("4E5A1B7C-9D42-4E8F-B3A1-2C6D8F0E5A71");

    public Guid Id { get; set; }

    /// <summary>Highest sequence ever committed by any issuance path. Monotonic; starts at 0 (nothing issued).</summary>
    public long LastIssuedSequence { get; set; }

    /// <summary>Envelope of the most recently issued snapshot (canonical JSON), or null when none was issued yet.</summary>
    public string? LastEnvelopeJson { get; set; }

    /// <summary>SHA-256 of the last envelope's canonical payload; binds <see cref="LastEnvelopeJson"/> to its payload.</summary>
    public string? LastEnvelopePayloadSha256 { get; set; }

    public string? LastEnvelopeKeyId { get; set; }

    public string? LastEnvelopeAlgorithm { get; set; }

    public DateTimeOffset? LastEnvelopeIssuedAtUtc { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public byte[] RowVersion { get; set; } = [];
}
