namespace Faranou.Vendor.Persistence.Identity;

/// <summary>
/// Independent TOTP authenticator device for a Vendor administrator.
/// Each device holds its own Base32 secret protected at rest by ASP.NET Core Data Protection
/// (purpose: <c>Faranou.Vendor.TotpSecret.v1</c>), allowing a lost or replaced phone to be
/// revoked without invalidating other registered authenticators. Legacy ASP.NET Identity
/// <c>AuthenticatorKey</c> tokens are migrated idempotently by application code on first access
/// or verification so no plaintext secret ever enters SQL migrations.
/// </summary>
public sealed class VendorTotpAuthenticator
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    /// <summary>User-visible label (e.g. "گوشی اصلی", "گوشی پشتیبان"). Max 100 chars.</summary>
    public string DeviceName { get; set; } = string.Empty;

    /// <summary>
    /// Base32 TOTP secret encrypted at rest via ASP.NET Core Data Protection
    /// (<c>Faranou.Vendor.TotpSecret.v1</c>). Returned once during enrollment; never logged.
    /// </summary>
    public string ProtectedSecret { get; set; } = string.Empty;

    /// <summary>
    /// False while enrollment is awaiting first 6-digit code confirmation; true once confirmed.
    /// </summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Last accepted RFC 6238 30-second time step for this device to prevent OTP replay within the same window.
    /// </summary>
    public long? LastVerifiedTimeStep { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset? LastUsedAtUtc { get; set; }

    public byte[] RowVersion { get; set; } = [];
}
