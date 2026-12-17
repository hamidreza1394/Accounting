using System.Security.Cryptography;
using System.Text.Json;
using Faranou.Licensing.Contracts;

namespace Infrastructure.Licensing.KeyProtection;

/// <summary>
/// Automatic non-TPM rollback anchor for the offline revocation state: the NV-Extend hash chain
/// digest is persisted locally, protected by Windows DPAPI (bound to the dedicated service
/// account and the installation identity) inside the ACL-protected data directory.
///
/// The existing <see cref="Data.TpmAnchoredOfflineRevocationStateStore"/> keeps doing the
/// rollback detection by comparing the anchor digest with the database row; this anchor only
/// stores the chain value durably. Any inconsistency (missing file, tampering, stale digest)
/// fails closed with <see cref="OfflineRevocationRollbackAnchorUnavailableException"/> and never
/// deletes or resets activation data.
/// </summary>
public sealed class DpapiProtectedRollbackAnchor : IOfflineRevocationRollbackAnchor
{
    public const string DefaultAnchorFileName = "offline-revocation-anchor.bin";
    private const string StateFormatId = "Faranou.KeyProtection.LocalAnchor.v1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ProtectedLocalKeyFile _file;
    private readonly ILocalKeyProtector _protector;

    public DpapiProtectedRollbackAnchor(ILocalKeyProtector protector, string storageDirectory)
        : this(protector, new ProtectedLocalKeyFile(storageDirectory, DefaultAnchorFileName))
    {
    }

    internal DpapiProtectedRollbackAnchor(ILocalKeyProtector protector, ProtectedLocalKeyFile file)
    {
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _file = file ?? throw new ArgumentNullException(nameof(file));
    }

    public Task<string> ReadDigestAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ReadDigest();
        }, cancellationToken);

    public Task<string> ExtendAsync(
        string expectedCurrentDigest,
        ReadOnlyMemory<byte> extensionData,
        string expectedResultDigest,
        CancellationToken cancellationToken = default)
    {
        if (!IsSha256Digest(expectedCurrentDigest) ||
            !IsSha256Digest(expectedResultDigest) ||
            extensionData.IsEmpty || extensionData.Length > 1024)
        {
            throw new OfflineRevocationRollbackAnchorUnavailableException();
        }

        var data = extensionData.ToArray();
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Extend(expectedCurrentDigest, data, expectedResultDigest);
        }, cancellationToken);
    }

    private string ReadDigest()
    {
        if (!_file.Exists())
        {
            // Fresh installation: the initial chain value matches the store's initial state.
            return Data.TpmAnchoredOfflineRevocationStateStore.InitialAnchorDigest;
        }

        var blob = _file.Read();
        var state = TryOpenState(blob);
        if (state is null)
        {
            // Missing/corrupt/tampered state: fail closed, never reset or recreate silently.
            throw new OfflineRevocationRollbackAnchorUnavailableException();
        }

        return state.Digest;
    }

    private string Extend(string expectedCurrentDigest, byte[] extensionData, string expectedResultDigest)
    {
        var current = ReadDigest();
        if (!string.Equals(current, expectedCurrentDigest, StringComparison.Ordinal))
        {
            // A stale or rolled-forward expectation can never be extended; the store treats this
            // as an unavailable anchor and stays fail-closed without touching activation data.
            throw new OfflineRevocationRollbackAnchorUnavailableException();
        }

        var currentBytes = System.Convert.FromHexString(current);
        var input = new byte[currentBytes.Length + extensionData.Length];
        Buffer.BlockCopy(currentBytes, 0, input, 0, currentBytes.Length);
        Buffer.BlockCopy(extensionData, 0, input, currentBytes.Length, extensionData.Length);
        var computed = System.Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
        if (!string.Equals(computed, expectedResultDigest, StringComparison.Ordinal))
        {
            throw new OfflineRevocationRollbackAnchorUnavailableException();
        }

        var plaintext = JsonSerializer.SerializeToUtf8Bytes(new AnchorState(StateFormatId, expectedResultDigest), JsonOptions);
        var blob = _protector.TryProtect(plaintext);
        if (blob is null)
        {
            throw new OfflineRevocationRollbackAnchorUnavailableException();
        }

        _file.Write(blob);
        return expectedResultDigest;
    }

    private AnchorState? TryOpenState(byte[] blob)
    {
        try
        {
            var plaintext = _protector.TryUnprotect(blob);
            if (plaintext is null)
            {
                return null;
            }

            var state = JsonSerializer.Deserialize<AnchorState>(plaintext, JsonOptions);
            return state is not null &&
                   string.Equals(state.FormatId, StateFormatId, StringComparison.Ordinal) &&
                   IsSha256Digest(state.Digest)
                ? state
                : null;
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or
            FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    private sealed record AnchorState(string FormatId, string Digest);

    private static bool IsSha256Digest(string? value) =>
        value is not null &&
        value.Length == 64 &&
        value.All(IsHexDigit);

    private static bool IsHexDigit(char c) =>
        (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    /// <summary>
    /// DI factory: resolves the installation identity and the key-protection options and returns
    /// a ready anchor. Non-Windows hosts receive null (callers keep the fail-closed unavailable
    /// anchor, exactly like before this feature existed).
    /// </summary>
    public static DpapiProtectedRollbackAnchor? TryCreate(
        string installationId,
        KeyProtectionOptions options,
        string? defaultStorageDirectory)
    {
        if (string.IsNullOrWhiteSpace(installationId))
        {
            return null;
        }

        var protector = LocalKeyProtectorFactory.TryCreateWindowsDpapiProtector(installationId);
        if (protector is null)
        {
            return null;
        }

        var directory = ResolveStorageDirectory(options.KeyStorageDirectory, defaultStorageDirectory);
        return new DpapiProtectedRollbackAnchor(protector, directory);
    }

    public static string ResolveStorageDirectory(string? configuredDirectory, string? defaultDirectory)
    {
        if (!string.IsNullOrWhiteSpace(configuredDirectory))
        {
            return Path.GetFullPath(configuredDirectory);
        }

        if (!string.IsNullOrWhiteSpace(defaultDirectory))
        {
            return Path.GetFullPath(defaultDirectory);
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Faranou", "Customer", "KeyProtection");
    }
}
