using System.Security.Cryptography;
using System.Text;

namespace Faranou.Licensing.Contracts;

/// <summary>
/// Resolves revocation-signing key IDs from a trust store dedicated to offline revocation.
/// Implementations must not silently fall back to the license or provisioning key stores.
/// </summary>
public interface IOfflineRevocationKeyResolver
{
    bool TryResolve(string keyId, out ReadOnlyMemory<byte> trustedPublicKeySpki);
}

/// <summary>
/// Durable customer-installation state for the highest accepted revocation snapshot.
/// TryApplyAsync must atomically compare sequence and replace the snapshot state; implementations
/// must reject any sequence that is not strictly greater than the stored high-water mark.
/// </summary>
public interface IOfflineRevocationStateStore
{
    Task<OfflineRevocationState?> GetCurrentAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads state for an apply operation. Implementations with a hardware rollback anchor must
    /// propagate anchor unavailability instead of representing it as an empty installation.
    /// The default preserves compatibility for non-hardware test and adapter stores.
    /// </summary>
    Task<OfflineRevocationState?> GetCurrentForApplyAsync(CancellationToken cancellationToken = default) =>
        GetCurrentAsync(cancellationToken);

    /// <summary>
    /// Attempts to accept the snapshot. Anchor failures propagate as
    /// <see cref="OfflineRevocationRollbackAnchorUnavailableException"/>.
    /// </summary>
    Task<bool> TryApplyAsync(
        OfflineRevocationList list,
        OfflineRevocationListEnvelope envelope,
        string snapshotDigest,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// <see cref="TryApplyAsync"/> for a snapshot that may already have expired. Stores that re-check freshness
    /// override this; the default keeps their behaviour.
    /// </summary>
    Task<bool> TryApplyAllowingExpiredAsync(
        OfflineRevocationList list,
        OfflineRevocationListEnvelope envelope,
        string snapshotDigest,
        CancellationToken cancellationToken = default) =>
        TryApplyAsync(list, envelope, snapshotDigest, cancellationToken);
}

/// <summary>Raised when the configured hardware rollback anchor cannot be trusted or accessed.</summary>
public sealed class OfflineRevocationRollbackAnchorUnavailableException : Exception
{
    /// <summary><see cref="Exception.Data"/> key under which an anchor may attach a secret-free failure description.</summary>
    public const string FailureDetailDataKey = "FailureDetail";

    /// <summary>
    /// Secret-free diagnostic attached by the anchor (for the TPM: response code name and number, command type).
    /// Never contains authorization values, digests or key material. Null when the anchor attached none.
    /// </summary>
    public string? FailureDetail => Data[FailureDetailDataKey] as string;

    public OfflineRevocationRollbackAnchorUnavailableException()
        : base("The offline revocation rollback anchor is unavailable.")
    {
    }

    public OfflineRevocationRollbackAnchorUnavailableException(Exception innerException)
        : base("The offline revocation rollback anchor is unavailable.", innerException)
    {
    }
}

/// <summary>
/// Hardware-backed TPM 2.0 NV Extend index outside the customer database backup domain.
/// ReadDigestAsync returns the current 32-byte SHA-256 NV value as lowercase hexadecimal.
/// ExtendAsync must compare the current value, issue one NV_Extend, read it back and verify
/// the expected result; it must never emulate the operation in software.
/// </summary>
public interface IOfflineRevocationRollbackAnchor
{
    Task<string> ReadDigestAsync(CancellationToken cancellationToken = default);

    Task<string> ExtendAsync(
        string expectedCurrentDigest,
        ReadOnlyMemory<byte> extensionData,
        string expectedResultDigest,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Current accepted revocation state. The digest is SHA-256 over the exact signed payload bytes.
/// </summary>
public sealed record OfflineRevocationState(
    long Sequence,
    string SnapshotDigest,
    DateTimeOffset ExpiresAtUtc,
    IReadOnlySet<string> RevokedLicenseIds)
{
    /// <summary>The TPM generation that anchors this state outside the database backup domain.</summary>
    public long AnchorGeneration { get; init; }
}

public enum OfflineRevocationCheckStatus
{
    Unavailable = 0,
    NotRevoked = 1,
    Revoked = 2
}

public sealed record OfflineRevocationCheckResult(
    OfflineRevocationCheckStatus Status,
    long? Sequence)
{
    public bool IsAvailable => Status != OfflineRevocationCheckStatus.Unavailable;
}

public sealed record OfflineRevocationApplyResult(bool Success, long? AcceptedSequence, string? ErrorCode)
{
    public const string AnchorUnavailableCode = "offline_revocation_anchor_unavailable";

    /// <summary>The verified snapshot when the sequence was already rejected before a write.</summary>
    public OfflineRevocationState? SequenceConflictState { get; init; }

    public static OfflineRevocationApplyResult Applied(long sequence) => new(true, sequence, null);

    public static OfflineRevocationApplyResult Rejected(string errorCode) => new(false, null, errorCode);
}

/// <summary>
/// Verifies and applies signed offline revocation snapshots. Sequence replay protection is
/// provided by the state store. Backup rollback protection is provided only when the store is
/// backed by a hardware TPM NV Extend anchor outside the customer database backup domain.
/// </summary>
public sealed class OfflineRevocationConsumer
{
    private readonly IOfflineRevocationKeyResolver _keyResolver;
    private readonly IOfflineRevocationStateStore _stateStore;
    private readonly TimeProvider _timeProvider;

    public OfflineRevocationConsumer(
        IOfflineRevocationKeyResolver keyResolver,
        IOfflineRevocationStateStore stateStore,
        TimeProvider timeProvider)
    {
        _keyResolver = keyResolver ?? throw new ArgumentNullException(nameof(keyResolver));
        _stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public Task<OfflineRevocationApplyResult> ApplyAsync(
        OfflineRevocationListEnvelope? envelope,
        CancellationToken cancellationToken = default) =>
        ApplyAsync(envelope, allowExpired: false, cancellationToken);

    /// <param name="allowExpired">True only for a license accepted by <see cref="ExpiredRevocationSnapshotTolerance"/>.</param>
    public async Task<OfflineRevocationApplyResult> ApplyAsync(
        OfflineRevocationListEnvelope? envelope,
        bool allowExpired,
        CancellationToken cancellationToken = default)
    {
        if (envelope is null)
        {
            return OfflineRevocationApplyResult.Rejected("offline_revocation_envelope_invalid");
        }

        if (!_keyResolver.TryResolve(envelope.KeyId, out var trustedKey) || trustedKey.IsEmpty)
        {
            return OfflineRevocationApplyResult.Rejected("offline_revocation_key_unknown");
        }

        // Verify the signed payload before touching the hardware anchor. Invalid or untrusted
        // requests must not be able to consume TPM authorization attempts.
        if (!TryVerify(envelope, trustedKey.Span, allowExpired, out var list, out var errorCode) || list is null)
        {
            return OfflineRevocationApplyResult.Rejected(errorCode);
        }

        OfflineRevocationState? current;
        try
        {
            current = await _stateStore.GetCurrentForApplyAsync(cancellationToken);
        }
        catch (OfflineRevocationRollbackAnchorUnavailableException)
        {
            return OfflineRevocationApplyResult.Rejected(OfflineRevocationApplyResult.AnchorUnavailableCode);
        }

        // State access can block on SQL/TPM operations. Revalidate freshness after that wait
        // and immediately before attempting to persist/extend the snapshot.
        if (!TryVerify(envelope, trustedKey.Span, allowExpired, out list, out errorCode) || list is null)
        {
            return OfflineRevocationApplyResult.Rejected(errorCode);
        }

        if (current is not null && list.Sequence <= current.Sequence)
        {
            return OfflineRevocationApplyResult.Rejected("offline_revocation_sequence_invalid") with
            {
                SequenceConflictState = current
            };
        }

        var payloadBytes = Encoding.UTF8.GetBytes(envelope.PayloadJson);
        var digest = Convert.ToHexString(SHA256.HashData(payloadBytes)).ToLowerInvariant();
        bool applied;
        try
        {
            applied = allowExpired
                ? await _stateStore.TryApplyAllowingExpiredAsync(list, envelope, digest, cancellationToken)
                : await _stateStore.TryApplyAsync(list, envelope, digest, cancellationToken);
        }
        catch (OfflineRevocationRollbackAnchorUnavailableException)
        {
            return OfflineRevocationApplyResult.Rejected(OfflineRevocationApplyResult.AnchorUnavailableCode);
        }

        if (applied)
        {
            return OfflineRevocationApplyResult.Applied(list.Sequence);
        }

        // TryApplyAsync acquires its own application lock. The envelope can expire while waiting
        // for that second lock, so classify expiry again before treating a false result as a
        // sequence conflict (which would trigger applier reconciliation).
        return !allowExpired && list.ExpiresAtUtc <= _timeProvider.GetUtcNow()
            ? OfflineRevocationApplyResult.Rejected("offline_revocation_payload_invalid")
            : OfflineRevocationApplyResult.Rejected("offline_revocation_sequence_invalid");
    }

    private bool TryVerify(
        OfflineRevocationListEnvelope envelope,
        ReadOnlySpan<byte> trustedKey,
        bool allowExpired,
        out OfflineRevocationList? list,
        out string errorCode) =>
        allowExpired
            ? OfflineRevocationListValidator.TryValidateAndVerifyAllowingExpired(
                envelope, trustedKey, _timeProvider.GetUtcNow(), 0, out list, out errorCode)
            : OfflineRevocationListValidator.TryValidateAndVerify(
                envelope, trustedKey, _timeProvider.GetUtcNow(), 0, out list, out errorCode);

    /// <summary>
    /// Runtime check for an already validated license. Only a license accepted by
    /// <see cref="ExpiredRevocationSnapshotTolerance"/> may be checked against an expired snapshot.
    /// </summary>
    public Task<OfflineRevocationCheckResult> CheckAsync(
        LicensePayload payload,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return CheckCoreAsync(
            payload.LicenseId, ExpiredRevocationSnapshotTolerance.AppliesTo(payload), cancellationToken);
    }

    /// <summary>
    /// A missing or expired snapshot is Unavailable, never equivalent to NotRevoked.
    /// Callers must fail closed when IsAvailable is false.
    /// </summary>
    public Task<OfflineRevocationCheckResult> CheckAsync(
        string licenseId,
        CancellationToken cancellationToken = default) =>
        CheckCoreAsync(licenseId, allowExpired: false, cancellationToken);

    private async Task<OfflineRevocationCheckResult> CheckCoreAsync(
        string licenseId,
        bool allowExpired,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(licenseId))
        {
            return new OfflineRevocationCheckResult(OfflineRevocationCheckStatus.Unavailable, null);
        }

        var current = await _stateStore.GetCurrentAsync(cancellationToken);
        if (current is null || !allowExpired && current.ExpiresAtUtc <= _timeProvider.GetUtcNow())
        {
            return new OfflineRevocationCheckResult(OfflineRevocationCheckStatus.Unavailable, current?.Sequence);
        }

        var status = current.RevokedLicenseIds.Contains(licenseId)
            ? OfflineRevocationCheckStatus.Revoked
            : OfflineRevocationCheckStatus.NotRevoked;
        return new OfflineRevocationCheckResult(status, current.Sequence);
    }
}
