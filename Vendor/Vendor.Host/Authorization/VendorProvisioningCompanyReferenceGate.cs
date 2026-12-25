using Microsoft.Extensions.Configuration;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Gate for company-bound provisioning schema v5 issuance. The Customer consumer verifies v5 and maps
/// CompanyReference to a local Company (#392, PR #684/#686), so the code interlock is open by owner decision
/// (2026-12-25). The deployment flag stays default off, the same opt-in style as <c>Signing:Pkcs11:Enabled</c>.
/// </summary>
public sealed class VendorProvisioningCompanyReferenceGate
{
    public const string ConfigurationKey = "Provisioning:CompanyReferenceIssuance:Enabled";

    /// <summary>Code-level interlock; configuration alone cannot enable v5 issuance while this is false.</summary>
    public static bool CustomerConsumerReady => true;

    public static VendorProvisioningCompanyReferenceGate Disabled { get; } = new(enabled: false);

    /// <summary>Direct construction is for tests and internal wiring; production uses <see cref="FromConfiguration"/>.</summary>
    public VendorProvisioningCompanyReferenceGate(bool enabled) => IsEnabled = enabled;

    public bool IsEnabled { get; }

    /// <summary>Only an explicit, parseable <c>true</c> opts in, and only when the Customer consumer is ready.</summary>
    public static VendorProvisioningCompanyReferenceGate FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var requested = bool.TryParse(configuration[ConfigurationKey], out var parsed) && parsed;
        return new VendorProvisioningCompanyReferenceGate(requested && CustomerConsumerReady);
    }
}
