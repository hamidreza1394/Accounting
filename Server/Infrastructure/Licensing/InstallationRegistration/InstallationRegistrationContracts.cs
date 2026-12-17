using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing.InstallationRegistration;

/// <summary>
/// Configuration of the automatic pre-activation installation registration to the Vendor
/// (Licensing:InstallationRegistration). The feature is fail-closed: it is off until the
/// deployment explicitly enables it and configures the trusted Vendor address.
/// </summary>
public sealed class InstallationRegistrationOptions
{
    public const string SectionName = "Licensing:InstallationRegistration";

    /// <summary>Master switch. When false, registration is never submitted and the local surface answers 404.</summary>
    public bool Enabled { get; set; }

    /// <summary>HTTPS base address of the Vendor control plane, for example <c>https://vendor.example.com</c>.</summary>
    public string? VendorBaseUrl { get; set; }

    /// <summary>Vendor intake path of the signed installation registration envelope.</summary>
    public string RequestPath { get; set; } = "/api/vendor/installations/registration";

    /// <summary>Stable product code carried in every registration request (contract identifier characters only).</summary>
    public string ProductCode { get; set; } = "Faranou.CustomerServer";

    /// <summary>Client timeout for the registration round-trip in seconds; bounded so activation never hangs.</summary>
    public int HttpTimeoutSeconds { get; set; } = 20;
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

/// <summary>Outcome of one automatic registration attempt.</summary>
public sealed record CustomerInstallationRegistrationOutcome(
    bool Succeeded,
    bool AlreadyRegistered,
    string? Decision,
    string? VendorInstallationReference,
    string? AssuranceLevel,
    string? ErrorCode);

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
