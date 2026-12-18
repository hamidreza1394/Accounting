using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing.InstallationRegistration;

/// <summary>
/// Configuration of the offline-first installation registration to the Vendor
/// (Licensing:InstallationRegistration). The feature is fail-closed: it is off until the
/// deployment explicitly enables it and configures a local exchange directory. No HTTP endpoint
/// or Vendor URL is used in this phase: the signed request and the signed response travel as files.
/// </summary>
public sealed class InstallationRegistrationOptions
{
    public const string SectionName = "Licensing:InstallationRegistration";

    /// <summary>Master switch. When false, registration is never exported/imported and the local surface answers 404.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Local directory used for the offline exchange: exported signed requests are written here,
    /// the operator drops the signed Vendor response here, and consumed markers are kept under
    /// <c>consumed/</c>. Must be a fully qualified path owned by the server account.
    /// </summary>
    public string? ExchangeDirectory { get; set; }

    /// <summary>
    /// How long an exported request stays acceptable for import of a matching response.
    /// </summary>
    public int RequestValidityHours { get; set; } = 168;

    /// <summary>
    /// Set by the host when a configured reverse proxy suppresses the master switch: a same-host
    /// forwarder defeats the loopback-only control, so the feature stays off (fail-closed),
    /// exactly like the first-activation surface (M-1).
    /// </summary>
    public bool SuppressedByReverseProxy { get; set; }

    /// <summary>Upper bound of a response envelope file accepted from the exchange directory.</summary>
    public int MaxResponseFileBytes { get; set; } = 64 * 1024;
}

/// <summary>
/// The raw, secret-free facts collected on this customer server. Values are exactly as observed;
/// sanitization and contract shaping happen in the pure profile mapper. Raw serial numbers, MAC
/// addresses, MachineGuid and any business data are deliberately absent.
/// </summary>
public sealed record InstallationServerInventoryFacts(
    bool IsWindows,
    string? MachineManufacturer,
    string? MachineModel,
    string? CpuVendor,
    string? CpuModel,
    int? LogicalProcessorCount,
    long? PhysicalMemoryBytes,
    string? MotherboardManufacturer,
    string? MotherboardProduct,
    string? BiosVendor,
    string? BiosVersion,
    long? SystemDiskCapacityBytes,
    string OperatingSystemName,
    string OperatingSystemVersion,
    string? OperatingSystemBuild,
    string Architecture,
    string DotNetRuntimeVersion,
    string? SqlServerProductVersion,
    string? SqlServerEdition);

/// <summary>
/// Collects the real server inventory facts of the local machine. Implementations must never
/// read secrets, never send anything by themselves and must fail fast on unsupported platforms.
/// </summary>
public interface IInstallationServerInventoryCollector
{
    InstallationServerInventoryFacts Collect(CancellationToken cancellationToken = default);
}

/// <summary>
/// Non-Windows collector: the customer server runs on Windows (the contract OperatingSystemFamily
/// requires <c>Windows</c>), so collection on any other platform fails closed with a distinct
/// platform error, exactly like the Windows CNG key providers.
/// </summary>
public sealed class NonWindowsInstallationServerInventoryCollector : IInstallationServerInventoryCollector
{
    public static readonly NonWindowsInstallationServerInventoryCollector Instance = new();

    public InstallationServerInventoryFacts Collect(CancellationToken cancellationToken = default) =>
        throw new PlatformNotSupportedException("Customer server inventory collection requires Windows.");
}

/// <summary>Outcome of one offline-first registration step (request export or response import).</summary>
public sealed record CustomerInstallationRegistrationOutcome(
    bool Succeeded,
    bool AlreadyRegistered,
    string? Decision,
    string? VendorInstallationReference,
    string? AssuranceLevel,
    string? ErrorCode,
    string? RequestId = null,
    string? FilePath = null);

/// <summary>Signs the exact UTF-8 bytes of the canonical registration request with the enrolled installation key.</summary>
public interface IInstallationRegistrationSigner
{
    /// <summary>
    /// Signs canonical licensing payload bytes with the already-enrolled installation identity key.
    /// Implementations never create, replace or export a private key and must throw a distinct
    /// exception when the key is unavailable.
    /// </summary>
    byte[] SignCanonicalRequest(
        string installationId,
        WindowsCngLicenseInstallationKeyOptions options,
        ReadOnlyMemory<byte> canonicalRequestBytes,
        bool softwareProviderRiskConsentRecorded);
}
