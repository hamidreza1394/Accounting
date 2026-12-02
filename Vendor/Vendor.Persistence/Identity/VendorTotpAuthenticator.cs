using System.ComponentModel.DataAnnotations;

namespace Faranou.Vendor.Persistence.Identity;

/// <summary>
/// Independent TOTP authenticator device for a Vendor administrator.
/// Each device has its own secret so a lost phone can be revoked without
/// invalidating other registered devices. The legacy Identity AuthenticatorKey
/// is migrated into a row named "Authenticator اصلی" on first use of the new
/// management APIs (application code, never plaintext in Migration).
/// </summary>
public sealed class VendorTotpAuthenticator
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    /// <summary>User-visible label, e.g. "گوشی اصلی", "پشتیبان". Max 100 chars.</summary>
    [MaxLength(100)]
    public string DeviceName { get; set; } = string.Empty;

    /// <summary>
    /// Base32 TOTP secret, protected at rest by ASP.NET Data Protection
    /// (purpose: Faranou.Vendor.TotpSecret.v1). Never log or return after setup.
    /// </summary>
    [MaxLength(512)]
    public string ProtectedSecret { get; set; } = string.Empty;

    public bool IsEnabled { get; set; } = true;

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset? LastUsedAtUtc { get; set; }

    /// <summary>Optimistic concurrency token.</summary>
    [Timestamp]
    public byte[]? RowVersion { get; set; }

    public VendorAdminUser? User { get; set; }
}
