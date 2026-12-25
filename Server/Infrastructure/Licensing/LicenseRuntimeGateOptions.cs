namespace Infrastructure.Licensing;

/// <summary>
/// Deployment modes of the customer host (D-098). Dedicated/Offline keeps the accepted
/// Restricted behaviour (read/export/recovery stay reachable); Cloud blocks normal user
/// operations on expiry while renewal/recovery paths stay reachable for authorized operators.
/// </summary>
public static class LicenseDeploymentModes
{
    public const string Dedicated = "Dedicated";
    public const string Cloud = "Cloud";
}

/// <summary>
/// Configuration of the license-first runtime gate (D-060 §startup gate, Issue #396).
/// The customer host requires Enabled=true at startup regardless of Environment or configuration
/// provider. Database Setup is separately constrained by the pre-database middleware and does not
/// expose customer APIs; no Development-specific licensing bypass is provided.
/// </summary>
public sealed class LicenseRuntimeGateOptions
{
    public const string SectionName = "Licensing:RuntimeGate";
    public const string DeploymentModeSectionName = "Licensing:DeploymentMode";

    public bool Enabled { get; set; }

    /// <summary>
    /// TEMPORARY (branch-only, do not merge): treats the installation as licensed so the customer host can be
    /// tested while Vendor-side licensing is unfinished. Startup rejects it outside Development.
    /// </summary>
    public bool DevelopmentTestBypass { get; set; }

    /// <summary>Deployment mode from <see cref="LicenseDeploymentModes"/>; decides expiry behaviour.</summary>
    public string DeploymentMode { get; set; } = LicenseDeploymentModes.Dedicated;

    public void Validate()
    {
        if (!string.Equals(DeploymentMode, LicenseDeploymentModes.Dedicated, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(DeploymentMode, LicenseDeploymentModes.Cloud, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Licensing:DeploymentMode must be either Dedicated or Cloud.");
        }
    }

    /// <summary>Normalised deployment mode for decisions and the status endpoint.</summary>
    public string NormalisedDeploymentMode =>
        string.Equals(DeploymentMode, LicenseDeploymentModes.Cloud, StringComparison.OrdinalIgnoreCase)
            ? LicenseDeploymentModes.Cloud
            : LicenseDeploymentModes.Dedicated;
}

/// <summary>
/// Runtime license state of this installation. D-060/D-026/D-098: Unlicensed keeps only the
/// activation/recovery paths reachable; Active grants normal operations; Restricted follows the
/// deployment-specific expiry policy; Invalid is fail-closed and needs a corrected license.
/// </summary>
public enum LicenseRuntimeState
{
    Active = 0,
    Restricted = 1,
    Unlicensed = 2,
    Invalid = 3
}
