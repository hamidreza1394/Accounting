using Faranou.Licensing.Contracts;

namespace Infrastructure.Licensing.KeyProtection;

/// <summary>
/// The DPAPI anchor is bound to the installation identity, which a fresh server only learns from its first
/// activation file. It is therefore created on first use once an identity exists; until then it is unavailable.
/// </summary>
public sealed class DeferredDpapiRollbackAnchor(Func<IOfflineRevocationRollbackAnchor?> create)
    : IOfflineRevocationRollbackAnchor
{
    private IOfflineRevocationRollbackAnchor? _anchor;

    private IOfflineRevocationRollbackAnchor Anchor =>
        _anchor ??= create() ?? throw new OfflineRevocationRollbackAnchorUnavailableException();

    public Task<string> ReadDigestAsync(CancellationToken cancellationToken = default) =>
        Anchor.ReadDigestAsync(cancellationToken);

    public Task<string> ExtendAsync(
        string expectedCurrentDigest,
        ReadOnlyMemory<byte> extensionData,
        string expectedResultDigest,
        CancellationToken cancellationToken = default) =>
        Anchor.ExtendAsync(expectedCurrentDigest, extensionData, expectedResultDigest, cancellationToken);
}
