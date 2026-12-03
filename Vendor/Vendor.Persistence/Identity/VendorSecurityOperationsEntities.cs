namespace Faranou.Vendor.Persistence.Identity;

/// <summary>
/// Persisted record of a Vendor administrator account lockout and its eventual unlock or expiry.
/// Stores only privacy-safe masked client metadata and links to the canonical hash-chained audit event.
/// </summary>
public sealed class VendorAccountLockoutEvent
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public string UserNameSnapshot { get; set; } = string.Empty;

    public string ReasonCode { get; set; } = string.Empty;

    public string AuthMethod { get; set; } = string.Empty;

    public int FailedAttemptCount { get; set; }

    public int ProgressiveLevel { get; set; } = 1;

    public DateTimeOffset StartedAtUtc { get; set; }

    public DateTimeOffset EndsAtUtc { get; set; }

    public int DurationSeconds { get; set; }

    public string? ClientIpMasked { get; set; }

    public string? DeviceSummary { get; set; }

    public DateTimeOffset? UnlockedAtUtc { get; set; }

    public Guid? UnlockedByUserId { get; set; }

    public string? UnlockMethod { get; set; }

    public string? UnlockReason { get; set; }

    public Guid? AuditEventId { get; set; }

    public byte[] RowVersion { get; set; } = [];
}

/// <summary>
/// Server-side session record for an MFA-authenticated Vendor administrator.
/// Bound to the <c>sid</c> claim in <c>__Host-Faranou.Vendor.Auth</c> while preserving the 30-minute
/// sliding idle timeout policy (D-126).
/// </summary>
public sealed class VendorAdminSession
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public string AuthMethod { get; set; } = string.Empty;

    public string? ClientIpMasked { get; set; }

    public string? BrowserSummary { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset LastSeenAtUtc { get; set; }

    public DateTimeOffset ExpiresAtUtc { get; set; }

    public DateTimeOffset? RevokedAtUtc { get; set; }

    public Guid? RevokedByUserId { get; set; }

    public string? RevokeReason { get; set; }

    public byte[] RowVersion { get; set; } = [];
}

/// <summary>
/// Salted SHA-256 one-time recovery challenge for Email OTP recovery (10-minute lifetime)
/// or independent Emergency Owner Recovery (panel kit or server CLI issuance).
/// Plaintext codes are never persisted.
/// </summary>
public sealed class VendorRecoveryChallenge
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public string Channel { get; set; } = string.Empty;

    public string CodeHashSha256 { get; set; } = string.Empty;

    public string CodeSaltHex { get; set; } = string.Empty;

    public DateTimeOffset IssuedAtUtc { get; set; }

    public DateTimeOffset ExpiresAtUtc { get; set; }

    public int AttemptCount { get; set; }

    public int MaxAttempts { get; set; } = 5;

    public DateTimeOffset? ConsumedAtUtc { get; set; }

    public DateTimeOffset? RevokedAtUtc { get; set; }

    public string? ClientIpMasked { get; set; }

    public Guid? AuditEventId { get; set; }

    public byte[] RowVersion { get; set; } = [];
}

/// <summary>
/// Singleton-keyed SMTP delivery configuration for the Vendor control plane.
/// <see cref="ProtectedPassword"/> is encrypted at rest using ASP.NET Core Data Protection
/// (<c>Faranou.Vendor.SmtpSecret.v1</c>) and never returned in API responses or logs.
/// </summary>
public sealed class VendorSmtpConfiguration
{
    public Guid Id { get; set; }

    public string ConfigKey { get; set; } = "primary";

    public bool Enabled { get; set; }

    public string SmtpHost { get; set; } = string.Empty;

    public int SmtpPort { get; set; } = 587;

    public string SecurityMode { get; set; } = "StartTls";

    public string? UserName { get; set; }

    public string? ProtectedPassword { get; set; }

    public string FromAddress { get; set; } = string.Empty;

    public string FromDisplayName { get; set; } = "Faranou Vendor Control Plane";

    public int TimeoutSeconds { get; set; } = 15;

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public Guid? UpdatedByUserId { get; set; }

    public byte[] RowVersion { get; set; } = [];
}

/// <summary>
/// Secret-free diagnostic and delivery log for SMTP connection tests, test emails,
/// recovery messages, and security notifications. Recipient addresses are always masked.
/// </summary>
public sealed class VendorEmailDeliveryLog
{
    public Guid Id { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public string Category { get; set; } = string.Empty;

    public string RecipientMasked { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public int DurationMs { get; set; }

    public string? ErrorCode { get; set; }

    public Guid? TriggeredByUserId { get; set; }

    public string? CorrelationId { get; set; }
}
