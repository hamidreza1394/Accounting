namespace Infrastructure.VendorCommands;

/// <summary>
/// Stable, non-sensitive outcome codes of the Vendor operational command consumer (D-131/D-134).
/// Every code a customer may report inside a signed acknowledgement (stage 3) must also be part of
/// the versioned allow-list of
/// <see cref="Faranou.Licensing.Contracts.VendorCommandAcknowledgementValidator" />; the codes
/// grouped as transport-level below never travel in an acknowledgement because no Vendor message
/// was authenticated or because no final outcome exists yet.
/// </summary>
public static class VendorCommandCodes
{
    // ---- transport-level codes (never an acknowledgement) ----

    /// <summary>
    /// The consumer is disabled or the installation identity is not configured, so no command may
    /// be read at all. Answered before the envelope is looked at.
    /// </summary>
    public const string ConsumerNotConfigured = "vendor_command_consumer_not_configured";

    /// <summary>
    /// The serialized consumer could not take its transaction lock in time, or deadlocked.
    /// Nothing was written and the delivery may be retried with the same envelope; no final
    /// outcome exists yet, so no rejection is stored and no acknowledgement is produced.
    /// </summary>
    public const string ConsumerBusy = "vendor_command_consumer_busy";

    /// <summary>
    /// A unique index rejected the insert after the checks passed, and the stored row could not be
    /// read back. Nothing was recorded; the delivery may be retried.
    /// </summary>
    public const string PersistenceConflict = "vendor_command_persistence_conflict";

    // ---- acknowledgement-safe codes (contract allow-list) ----

    public const string EnvelopeInvalid = "vendor_command_envelope_invalid";
    public const string SignatureInvalid = "vendor_command_signature_invalid";
    public const string TrustedKeyInvalid = "vendor_command_trusted_key_invalid";
    public const string PayloadInvalid = "vendor_command_payload_invalid";
    public const string PayloadNoncanonical = "vendor_command_payload_noncanonical";
    public const string Expired = "vendor_command_expired";
    public const string SequenceInvalid = "vendor_command_sequence_invalid";
    public const string ReplayDetected = "vendor_command_replay_detected";
    public const string BindingMismatch = "vendor_command_binding_mismatch";
    public const string ApplyFailed = "vendor_command_apply_failed";
    public const string InternalError = "vendor_command_internal_error";
}
