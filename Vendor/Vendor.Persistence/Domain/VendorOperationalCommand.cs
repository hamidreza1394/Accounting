namespace Faranou.Vendor.Persistence.Domain;

/// <summary>Persisted status values for Vendor operational commands; aligned with <c>VendorMessageDeliveryState</c>.</summary>
public static class VendorOperationalCommandStatuses
{
    public const string Issued = "Issued";
    public const string Delivered = "Delivered";
    public const string Expired = "Expired";
    public const string Superseded = "Superseded";
    public const string Applied = "Applied";
    public const string Acknowledged = "Acknowledged";
    public const string Rejected = "Rejected";
    public const string Failed = "Failed";
}

/// <summary>Event types persisted in <see cref="VendorOperationalCommandHistory"/>.</summary>
public static class VendorOperationalCommandHistoryEvents
{
    public const string Issued = "Issued";
    public const string Exported = "Exported";
    public const string Delivered = "Delivered";
    public const string Superseded = "Superseded";
    public const string Expired = "Expired";
    public const string Applied = "Applied";
    public const string Acknowledged = "Acknowledged";
    public const string Rejected = "Rejected";
    public const string Failed = "Failed";
    public const string AcknowledgementRejected = "AcknowledgementRejected";
}

/// <summary>
/// Durable Vendor-side record of a signed operational command (lock/unlock) issued for a customer installation
/// (D-131 / D-134). Stores canonical payload, tamper-check digest, signed envelope, and truthful Vendor-side
/// delivery status only. Downloading or marking a command delivered never implies customer-side application.
/// </summary>
public sealed class VendorOperationalCommand
{
    public Guid Id { get; set; }
    public string CommandId { get; set; } = string.Empty;
    public Guid CustomerId { get; set; }
    public Guid InstallationId { get; set; }
    public Guid? LicenseId { get; set; }
    public string CustomerReference { get; set; } = string.Empty;
    public string InstallationCode { get; set; } = string.Empty;
    public string? CompanyReference { get; set; }
    public int? LicenseSequence { get; set; }
    public int Sequence { get; set; }
    public string Action { get; set; } = string.Empty;
    public string Status { get; set; } = VendorOperationalCommandStatuses.Issued;
    public string ReasonCode { get; set; } = string.Empty;
    public string? ReasonNote { get; set; }
    public string? ReferenceDocument { get; set; }
    public string Nonce { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = string.Empty;
    public string PayloadSha256 { get; set; } = string.Empty;
    public string KeyId { get; set; } = string.Empty;
    public string Algorithm { get; set; } = string.Empty;
    public string SignatureBase64 { get; set; } = string.Empty;
    public string EnvelopeJson { get; set; } = string.Empty;
    public Guid IssuedByUserId { get; set; }
    public string IssuedByUserName { get; set; } = string.Empty;
    public DateTimeOffset IssuedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public DateTimeOffset? LastExportedAtUtc { get; set; }
    public int ExportCount { get; set; }
    public DateTimeOffset? DeliveredAtUtc { get; set; }
    public DateTimeOffset? SupersededAtUtc { get; set; }
    public Guid? SupersededByCommandId { get; set; }
    public Guid? AcknowledgementId { get; set; }
    public string? AcknowledgementTenantId { get; set; }
    public string? AcknowledgementKeyId { get; set; }
    public string? AcknowledgementResult { get; set; }
    public string? AcknowledgementErrorCode { get; set; }
    public string? AcknowledgementDigest { get; set; }
    public string? AcknowledgementEnvelopeJson { get; set; }
    public DateTimeOffset? ProcessingStartedAtUtc { get; set; }
    public DateTimeOffset? ProcessingCompletedAtUtc { get; set; }
    public long? ProcessingMilliseconds { get; set; }
    public DateTimeOffset? AcknowledgedAtUtc { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = [];
}

/// <summary>
/// Immutable append-only lifecycle transition log for a <see cref="VendorOperationalCommand"/>.
/// </summary>
public sealed class VendorOperationalCommandHistory
{
    public Guid Id { get; set; }
    public Guid OperationalCommandId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string? FromStatus { get; set; }
    public string ToStatus { get; set; } = string.Empty;
    public Guid? ActorUserId { get; set; }
    public string? ActorUserName { get; set; }
    public string? Note { get; set; }
    public string? CorrelationId { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
}
