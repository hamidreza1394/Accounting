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
/// expose customer APIs.
/// </summary>
/// <remarks>
/// D-169 adds one temporary, Development-only <i>effective-access</i> switch
/// (<see cref="DevelopmentTestBypass"/>). It is deliberately not a license state: it never makes
/// <see cref="LicenseRuntimeStateService"/> report a missing/invalid license as
/// <see cref="LicenseRuntimeState.Active"/>, never fabricates a validated payload and never
/// changes seat enforcement, persisted module activation or the activation state machine. Only
/// the runtime gates that decide whether a Development request may run consult it. Startup
/// validation (see <c>AddLicenseRuntimeGate</c>) rejects it outside Development, and the default
/// configuration keeps it off.
/// </remarks>
public sealed class LicenseRuntimeGateOptions
{
    public const string SectionName = "Licensing:RuntimeGate";
    public const string DeploymentModeSectionName = "Licensing:DeploymentMode";

    public bool Enabled { get; set; }

    /// <summary>
    /// TEMPORARY (D-169, remove when the Vendor-side customer lock is finished): in Development
    /// only, lets the runtime gates admit requests without a usable installed license so the
    /// customer host can be tested. This is effective Development access, not license validity:
    /// the reported license state stays the actual installed-license state, a validated payload
    /// is never fabricated, seat limits still come from the real payload, persisted module
    /// activations are still reported and written truthfully, and the first-activation phase
    /// machine still decides from the actual state. Validated at startup to be Development-only.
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
