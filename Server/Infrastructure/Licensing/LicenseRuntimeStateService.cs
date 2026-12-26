using Infrastructure.Provisioning;
using Faranou.Licensing.Contracts;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing;

/// <summary>
/// Server-side projection of the currently installed license state. The validated payload is
/// carried only after full signature/trust/binding/revocation validation; rejected results never
/// expose payload content. Decisions come from the signed payload, never from client input.
/// </summary>
public sealed record LicenseRuntimeStateSnapshot(
    LicenseRuntimeState State,
    string DeploymentMode,
    LicenseStatus? Status,
    string? ErrorCode,
    LicensePayload? ValidatedPayload,
    DateTimeOffset ResolvedAtUtc,
    bool DevelopmentTestBypassEnabled = false)
{
    /// <summary>
    /// Effective Development runtime access (D-169), kept strictly separate from
    /// <see cref="State"/>/<see cref="ValidatedPayload"/>: when true the Development runtime
    /// gates may admit the request, but <see cref="State"/> still describes the actual installed
    /// license (missing stays Unlicensed, invalid stays Invalid, expired stays Restricted) and
    /// <see cref="ValidatedPayload"/> is present only when a real license passed validation.
    /// Consumers that must judge the license itself (status endpoint, seat enforcement,
    /// first-activation phase) read the actual state and ignore this flag.
    /// </summary>
    public bool HasDevelopmentRuntimeAccess => DevelopmentTestBypassEnabled;

    /// <summary>Metadata-only text for logs; never includes payload or entitlement details.</summary>
    public override string ToString() =>
        $"LicenseRuntimeStateSnapshot {{ State = {State}, DeploymentMode = {DeploymentMode}, Status = {Status}, ErrorCode = {ErrorCode}, DevelopmentTestBypassEnabled = {DevelopmentTestBypassEnabled} }}";
}

public interface ILicenseRuntimeStateService
{
    Task<LicenseRuntimeStateSnapshot> ResolveAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Maps the revocation-aware runtime evaluation (D-058/D-059) onto the deployment state machine
/// of D-060 §1-6 and D-098. Re-resolves on every call; there is deliberately no cache that could
/// outlive a license import, revocation or expiry change.
/// </summary>
public sealed class LicenseRuntimeStateService(
    ICustomerLicenseRuntimeEvaluator evaluator,
    IOptions<CustomerProvisioningSettings> settings,
    IOptions<LicenseRuntimeGateOptions> options) : ILicenseRuntimeStateService
{
    public async Task<LicenseRuntimeStateSnapshot> ResolveAsync(CancellationToken cancellationToken = default)
    {
        var deploymentMode = options.Value.NormalisedDeploymentMode;
        // D-169: the Development bypass is carried as a separate flag and the installed license is
        // always evaluated for real. It must never short-circuit this projection into a synthetic
        // Active state or a fabricated/discarded payload: seat enforcement needs the actual
        // payload when a usable license exists, and every status/diagnostic consumer must keep
        // seeing the actual installed-license state.
        var developmentTestBypassEnabled = options.Value.DevelopmentTestBypass;
        var installationId = settings.Value.InstallationId;
        var result = string.IsNullOrWhiteSpace(installationId)
            ? CustomerLicenseRuntimeResult.Rejected("license_missing")
            : await evaluator.EvaluateCurrentAsync(installationId, cancellationToken);

        if (result.IsUsable)
        {
            // Valid/ExpiringSoon are normal operation; Restricted is the expiry state of
            // D-059 §7 whose concrete behaviour differs per deployment mode (D-098).
            var state = result.Status is LicenseStatus.Restricted
                ? LicenseRuntimeState.Restricted
                : LicenseRuntimeState.Active;
            return new LicenseRuntimeStateSnapshot(
                state,
                deploymentMode,
                result.Status,
                null,
                result.ValidatedPayload,
                DateTimeOffset.UtcNow,
                developmentTestBypassEnabled);
        }

        // A missing envelope (or a missing installation identity) is Unlicensed; any other
        // rejection is a fail-closed Invalid state that requires a corrected license.
        var rejectedState = result.ErrorCode is "license_missing" or "installation_id_invalid"
            ? LicenseRuntimeState.Unlicensed
            : LicenseRuntimeState.Invalid;
        return new LicenseRuntimeStateSnapshot(
            rejectedState,
            deploymentMode,
            result.Status,
            result.ErrorCode,
            null,
            DateTimeOffset.UtcNow,
            developmentTestBypassEnabled);
    }
}
