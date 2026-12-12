namespace Faranou.Vendor.Host.Signing.Development;

/// <summary>Public verification key of one Development signing key. Contains no private material.</summary>
public sealed record DevelopmentSigningPublicKey(
    string Purpose,
    string KeyId,
    string PublicKeySubjectPublicKeyInfoBase64,
    string Sha256Fingerprint,
    bool Active);

/// <summary>Stable error code plus a Persian operator message; never contains a PIN, path of a secret or key bytes.</summary>
public sealed record DevelopmentSigningFailure(string Code, string MessageFa);

public sealed record DevelopmentSigningSnapshot(
    bool Active,
    string Phase,
    bool ToolInstalled,
    bool TokenPresent,
    bool KeysPresent,
    bool Pkcs11Connected,
    bool RestartRequired,
    DateTimeOffset? LastHealthCheckUtc,
    string? LastErrorCode,
    string? LastErrorMessageFa,
    int RecoveryAttempts,
    DateTimeOffset? LastRecoveryUtc,
    IReadOnlyList<DevelopmentSigningPublicKey> PublicKeys)
{
    public static DevelopmentSigningSnapshot Inactive { get; } = new(
        false, "Inactive", false, false, false, false, false, null, null, null, 0, null, []);
}

/// <summary>Thread-safe, secret-free status shown in the Vendor system-readiness panel.</summary>
public sealed class DevelopmentSigningStatus(TimeProvider timeProvider)
{
    private readonly object _gate = new();
    private DevelopmentSigningSnapshot _snapshot = DevelopmentSigningSnapshot.Inactive;

    public DevelopmentSigningSnapshot Snapshot()
    {
        lock (_gate)
        {
            return _snapshot;
        }
    }

    internal void Update(Func<DevelopmentSigningSnapshot, DevelopmentSigningSnapshot> change)
    {
        lock (_gate)
        {
            _snapshot = change(_snapshot);
        }
    }

    internal void Begin(string phase) =>
        Update(snapshot => snapshot with { Active = true, Phase = phase });

    internal void RecordToolInstalled(bool installed) =>
        Update(snapshot => snapshot with { ToolInstalled = installed });

    internal void RecordFailure(DevelopmentSigningFailure failure) =>
        Update(snapshot => snapshot with
        {
            Active = true,
            Phase = "Failed",
            Pkcs11Connected = false,
            LastErrorCode = failure.Code,
            LastErrorMessageFa = failure.MessageFa
        });

    internal void RecordReady(IReadOnlyList<DevelopmentSigningPublicKey> keys, ISet<string>? publishedKeyIds)
    {
        var restartRequired = publishedKeyIds is not null &&
                              keys.Any(key => !publishedKeyIds.Contains(key.KeyId));
        Update(snapshot => snapshot with
        {
            Active = true,
            Phase = "Ready",
            ToolInstalled = true,
            TokenPresent = true,
            KeysPresent = true,
            Pkcs11Connected = true,
            RestartRequired = snapshot.RestartRequired || restartRequired,
            LastErrorCode = null,
            LastErrorMessageFa = null,
            PublicKeys = keys
        });
    }

    internal void MarkRestartRequired() =>
        Update(snapshot => snapshot with { RestartRequired = true });

    internal void RecordHealth(bool healthy) =>
        Update(snapshot => snapshot with
        {
            LastHealthCheckUtc = timeProvider.GetUtcNow(),
            Pkcs11Connected = healthy,
            // A healthy probe supersedes a stale failure so it cannot block later recovery (e.g. pin_rejected).
            LastErrorCode = healthy ? null : snapshot.LastErrorCode,
            LastErrorMessageFa = healthy ? null : snapshot.LastErrorMessageFa,
            Phase = healthy
                ? snapshot.Phase is "Failed" or "Recovering" ? "Ready" : snapshot.Phase
                : snapshot.Phase == "Ready" ? "Recovering" : snapshot.Phase
        });

    internal void RecordRecoveryAttempt() =>
        Update(snapshot => snapshot with
        {
            RecoveryAttempts = snapshot.RecoveryAttempts + 1,
            LastRecoveryUtc = timeProvider.GetUtcNow()
        });
}
