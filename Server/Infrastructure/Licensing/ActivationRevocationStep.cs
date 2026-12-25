using System.Text.Json;
using Faranou.Licensing.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Infrastructure.Licensing;

/// <summary>Outcome of the revocation-snapshot step of the first activation.</summary>
public sealed record ActivationRevocationStepResult(bool Success, string? ErrorCode, bool Changed = false)
{
    /// <param name="changed">A new revocation state was accepted (false for a replay or a superseded snapshot).</param>
    public static ActivationRevocationStepResult Applied(bool changed = false) => new(true, null, changed);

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

    /// <summary>Checks trust, signature and validity of the snapshot and writes nothing.</summary>
    Task<ActivationRevocationStepResult> VerifyAsync(
        OfflineRevocationListEnvelope snapshot,
        CancellationToken cancellationToken);

    /// <summary>
    /// <see cref="ApplyAsync"/> for a license accepted by <see cref="ExpiredRevocationSnapshotTolerance"/>: an
    /// expired snapshot is acceptable. The default stays strict.
    /// </summary>
    Task<ActivationRevocationStepResult> ApplyAllowingExpiredAsync(
        OfflineRevocationListEnvelope snapshot,
        CancellationToken cancellationToken) => ApplyAsync(snapshot, cancellationToken);

    /// <summary>The write-free counterpart of <see cref="ApplyAllowingExpiredAsync"/>.</summary>
    Task<ActivationRevocationStepResult> VerifyAllowingExpiredAsync(
        OfflineRevocationListEnvelope snapshot,
        CancellationToken cancellationToken) => VerifyAsync(snapshot, cancellationToken);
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

    public Task<ActivationRevocationStepResult> VerifyAsync(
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
public sealed class ApplierActivationRevocationStep(
    ICustomerOfflineRevocationApplier applier,
    IServiceProvider? services = null,
    TimeProvider? timeProvider = null) : IActivationRevocationStep
{
    public Task<ActivationRevocationStepResult> ApplyAsync(
        OfflineRevocationListEnvelope snapshot,
        CancellationToken cancellationToken) =>
        ApplyCoreAsync(snapshot, allowExpired: false, cancellationToken);

    public Task<ActivationRevocationStepResult> ApplyAllowingExpiredAsync(
        OfflineRevocationListEnvelope snapshot,
        CancellationToken cancellationToken) =>
        ApplyCoreAsync(snapshot, allowExpired: true, cancellationToken);

    private async Task<ActivationRevocationStepResult> ApplyCoreAsync(
        OfflineRevocationListEnvelope snapshot,
        bool allowExpired,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var result = allowExpired
            ? await applier.ApplyAllowingExpiredAsync(snapshot, null, cancellationToken)
            : await applier.ApplyAsync(snapshot, null, cancellationToken);
        if (result.Success)
            return ActivationRevocationStepResult.Applied(changed: !result.AlreadyApplied);

        // The applier reports a sequence refusal only after it verified the signature and validity, so an older
        // snapshot (the file was issued before a later one was applied) has nothing left to add.
        if (result.ErrorCode == CustomerOfflineRevocationApplyResult.SequenceInvalidCode &&
            await IsSupersededByCurrentStateAsync(snapshot, allowExpired, cancellationToken))
            return ActivationRevocationStepResult.Applied();

        return ActivationRevocationStepResult.Failed(Map(result.ErrorCode));
    }

    public Task<ActivationRevocationStepResult> VerifyAsync(
        OfflineRevocationListEnvelope snapshot,
        CancellationToken cancellationToken) => VerifyCore(snapshot, allowExpired: false);

    public Task<ActivationRevocationStepResult> VerifyAllowingExpiredAsync(
        OfflineRevocationListEnvelope snapshot,
        CancellationToken cancellationToken) => VerifyCore(snapshot, allowExpired: true);

    private Task<ActivationRevocationStepResult> VerifyCore(OfflineRevocationListEnvelope snapshot, bool allowExpired)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        string errorCode;
        try
        {
            var keys = services!.GetRequiredService<IOfflineRevocationKeyResolver>();
            if (!keys.TryResolve(snapshot.KeyId ?? string.Empty, out var trustedKey) || trustedKey.IsEmpty)
                errorCode = "offline_revocation_key_unknown";
            else if (allowExpired
                         ? OfflineRevocationListValidator.TryValidateAndVerifyAllowingExpired(
                             snapshot, trustedKey.Span, (timeProvider ?? TimeProvider.System).GetUtcNow(), 0, out _, out errorCode)
                         : OfflineRevocationListValidator.TryValidateAndVerify(
                             snapshot, trustedKey.Span, (timeProvider ?? TimeProvider.System).GetUtcNow(), 0, out _, out errorCode))
                return Task.FromResult(ActivationRevocationStepResult.Applied());
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            errorCode = UnavailableActivationRevocationStep.ErrorCode;
        }

        return Task.FromResult(ActivationRevocationStepResult.Failed(Map(errorCode)));
    }

    /// <summary>
    /// Only a readable, anchor-verified newer state makes an older snapshot a no-op; it must also be unexpired
    /// unless the license tolerates an expired one.
    /// </summary>
    private async Task<bool> IsSupersededByCurrentStateAsync(
        OfflineRevocationListEnvelope snapshot, bool allowExpired, CancellationToken cancellationToken)
    {
        if (services is null)
            return false;
        try
        {
            using var document = JsonDocument.Parse(snapshot.PayloadJson);
            if (!document.RootElement.TryGetProperty("sequence", out var sequence) ||
                !sequence.TryGetInt64(out var offered))
                return false;

            var current = await services.GetRequiredService<IOfflineRevocationStateStore>()
                .GetCurrentAsync(cancellationToken);
            return current is not null && offered < current.Sequence &&
                (allowExpired || current.ExpiresAtUtc > (timeProvider ?? TimeProvider.System).GetUtcNow());
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return false;
        }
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
