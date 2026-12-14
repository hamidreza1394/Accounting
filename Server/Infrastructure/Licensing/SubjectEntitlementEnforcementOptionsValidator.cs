using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing;

/// <summary>
/// Startup validation of the v3 switch (D-137). Turning <c>Licensing:SubjectEntitlementEnforcement:Enabled</c> on is a
/// deliberate deployment decision, so the host refuses to start unless the surrounding configuration is explicit:
/// the license-first runtime gate is enabled and <c>Licensing:DeploymentMode</c> is set to exactly Dedicated or Cloud
/// (no implicit default). With the switch off (the default) this validator imposes nothing, so v1/v2 hosts and
/// development hosts are unaffected.
/// </summary>
public sealed class SubjectEntitlementEnforcementOptionsValidator : IValidateOptions<SubjectEntitlementEnforcementOptions>
{
    private readonly IOptions<LicenseRuntimeGateOptions> _gate;
    private readonly bool _deploymentModeConfigured;

    public SubjectEntitlementEnforcementOptionsValidator(
        IOptions<LicenseRuntimeGateOptions> gate,
        bool deploymentModeConfigured)
    {
        _gate = gate;
        _deploymentModeConfigured = deploymentModeConfigured;
    }

    public ValidateOptionsResult Validate(string? name, SubjectEntitlementEnforcementOptions options)
    {
        if (!options.Enabled)
            return ValidateOptionsResult.Success;

        var failures = new List<string>();
        var gate = _gate.Value;
        if (!gate.Enabled)
            failures.Add("Licensing:SubjectEntitlementEnforcement requires Licensing:RuntimeGate:Enabled=true.");

        if (!_deploymentModeConfigured)
            failures.Add("Licensing:SubjectEntitlementEnforcement requires an explicit Licensing:DeploymentMode (Dedicated or Cloud).");
        else if (!string.Equals(gate.DeploymentMode, LicenseDeploymentModes.Dedicated, StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(gate.DeploymentMode, LicenseDeploymentModes.Cloud, StringComparison.OrdinalIgnoreCase))
            failures.Add("Licensing:DeploymentMode must be either Dedicated or Cloud.");

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
