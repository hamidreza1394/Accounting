using Faranou.Licensing.Contracts;

namespace Infrastructure.Licensing;

/// <summary>Outcome of the revocation-snapshot step of the first activation.</summary>
public sealed record ActivationRevocationStepResult(bool Success, string? ErrorCode)
{
    public static ActivationRevocationStepResult Applied() => new(true, null);

    public static ActivationRevocationStepResult Failed(string errorCode) => new(false, errorCode);
}

/// <summary>
/// Narrow port (D-142 step 1): applies the signed offline-revocation snapshot carried by the activation
/// bundle BEFORE the license is imported, so a fresh install has a current revocation state to validate
/// against (finding F4). The real applier (verification, sequence replay protection, TPM anchoring) is a
/// separate component; the activation flow only depends on this contract.
/// Implementations must verify the snapshot with the Customer's own trust store, must treat an equal or
/// older sequence as already applied (idempotent), and must never log the snapshot content.
/// </summary>
public interface IActivationRevocationStep
{
    Task<ActivationRevocationStepResult> ApplyAsync(
        OfflineRevocationListEnvelope snapshot,
        CancellationToken cancellationToken);
}

/// <summary>
/// Default registration: fail-closed. Until a real applier is registered the activation can never
/// succeed, so no installation is activated against a missing revocation state.
/// </summary>
public sealed class UnavailableActivationRevocationStep : IActivationRevocationStep
{
    public const string ErrorCode = "offline_revocation_unavailable";

    public Task<ActivationRevocationStepResult> ApplyAsync(
        OfflineRevocationListEnvelope snapshot,
        CancellationToken cancellationToken) =>
        Task.FromResult(ActivationRevocationStepResult.Failed(ErrorCode));
}

/// <summary>
/// Production registration of the activation revocation step (D-142 step 1): delegates to the single customer-side
/// <see cref="ICustomerOfflineRevocationApplier"/> (signature, trust, sequence anti-rollback, TPM anchoring) so a
/// fresh install holds a current revocation state before the license is imported. Infrastructure failures
/// (anchor, state, audit, trust key) collapse to the fail-closed <see cref="UnavailableActivationRevocationStep.ErrorCode"/>;
/// verification failures keep their specific code. The snapshot content is never logged here.
/// </summary>
public sealed class ApplierActivationRevocationStep(ICustomerOfflineRevocationApplier applier) : IActivationRevocationStep
{
    public async Task<ActivationRevocationStepResult> ApplyAsync(
        OfflineRevocationListEnvelope snapshot,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var result = await applier.ApplyAsync(snapshot, null, cancellationToken);
        return result.Success
            ? ActivationRevocationStepResult.Applied()
            : ActivationRevocationStepResult.Failed(Map(result.ErrorCode));
    }

    internal static string Map(string? errorCode) => errorCode switch
    {
        null or "" or
        CustomerOfflineRevocationApplyResult.AnchorUnavailableCode or
        CustomerOfflineRevocationApplyResult.StateUnavailableCode or
        CustomerOfflineRevocationApplyResult.AuditUnavailableCode or
        "offline_revocation_trusted_key_invalid" => UnavailableActivationRevocationStep.ErrorCode,
        _ => errorCode
    };
}
