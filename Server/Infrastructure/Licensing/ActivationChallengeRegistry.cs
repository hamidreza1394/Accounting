using System.Security.Cryptography;
using System.Text;

namespace Infrastructure.Licensing;

/// <summary>
/// Bounded, short-lived, single-use challenge registry for the OS-authenticated local activation pipe.
/// Challenges are intentionally memory-only: a service restart invalidates every outstanding challenge;
/// the underlying activation package retains its own durable replay protection in existing persistence.
/// </summary>
internal sealed class ActivationChallengeRegistry
{
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    internal const int MaximumOutstanding = 128;

    private readonly object sync = new();
    private readonly Dictionary<Guid, Challenge> entries = new();

    private sealed record Challenge(string InstallationId, string BundleHash, string CallerSid,
        byte[] TokenHash, DateTimeOffset ExpiresAtUtc);

    internal sealed record Issued(string Token, DateTimeOffset ExpiresAtUtc);

    public bool TryIssue(Guid requestId, string installationId, string bundleJson, string callerSid,
        DateTimeOffset nowUtc, out Issued? issued)
    {
        issued = null;
        if (requestId == Guid.Empty || string.IsNullOrWhiteSpace(installationId) || installationId.Length > 128 ||
            string.IsNullOrWhiteSpace(bundleJson) || string.IsNullOrWhiteSpace(callerSid))
            return false;

        lock (sync)
        {
            foreach (var expired in entries.Where(entry => entry.Value.ExpiresAtUtc <= nowUtc)
                         .Select(entry => entry.Key).ToArray())
                entries.Remove(expired);
            if (entries.ContainsKey(requestId) || entries.Count >= MaximumOutstanding)
                return false;

            var token = RandomNumberGenerator.GetBytes(32);
            var expires = nowUtc.Add(Lifetime);
            var challenge = new Challenge(installationId, HashBundle(bundleJson), callerSid,
                SHA256.HashData(token), expires);
            entries.Add(requestId, challenge);
            issued = new Issued(System.Convert.ToBase64String(token), expires);
            CryptographicOperations.ZeroMemory(token);
        }
        return true;
    }

    public bool TryConsume(Guid requestId, string installationId, string bundleJson, string callerSid,
        string? tokenText, DateTimeOffset nowUtc)
    {
        if (requestId == Guid.Empty || string.IsNullOrWhiteSpace(installationId) ||
            string.IsNullOrWhiteSpace(bundleJson) || string.IsNullOrWhiteSpace(callerSid) ||
            !TryDecodeToken(tokenText, out var token))
            return false;

        var tokenHash = SHA256.HashData(token);
        CryptographicOperations.ZeroMemory(token);
        var bundleHash = HashBundle(bundleJson);
        lock (sync)
        {
            if (!entries.TryGetValue(requestId, out var challenge) ||
                challenge.ExpiresAtUtc <= nowUtc ||
                !string.Equals(challenge.InstallationId, installationId, StringComparison.Ordinal) ||
                !string.Equals(challenge.BundleHash, bundleHash, StringComparison.Ordinal) ||
                !string.Equals(challenge.CallerSid, callerSid, StringComparison.Ordinal) ||
                !CryptographicOperations.FixedTimeEquals(challenge.TokenHash, tokenHash))
                return false;
            return entries.Remove(requestId);
        }
    }

    internal static string HashBundle(string bundleJson) =>
        System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(bundleJson))).ToLowerInvariant();

    private static bool TryDecodeToken(string? text, out byte[] token)
    {
        token = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var decoded = new byte[32];
        if (!System.Convert.TryFromBase64String(text, decoded, out var written) || written != decoded.Length)
        {
            CryptographicOperations.ZeroMemory(decoded);
            return false;
        }
        token = decoded;
        return true;
    }
}
