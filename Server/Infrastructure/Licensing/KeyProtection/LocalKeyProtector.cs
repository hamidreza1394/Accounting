using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Infrastructure.Licensing.KeyProtection;

/// <summary>
/// Protects small local key state with the dedicated service account. Implementations must
/// detect tampering (return null instead of plaintext) and must never log or return the
/// protecting secret. The production implementation is Windows DPAPI bound to the installation.
/// </summary>
public interface ILocalKeyProtector
{
    /// <summary>Protects the plaintext; returns null when protection is unavailable.</summary>
    byte[]? TryProtect(byte[] plaintext);

    /// <summary>
    /// Opens the ciphertext; returns null when the blob is missing, corrupt, tampered with or was
    /// produced under a different account/installation. Never throws for protected data problems.
    /// </summary>
    byte[]? TryUnprotect(byte[] ciphertext);
}

/// <summary>
/// Windows DPAPI protector (ProtectedData, CurrentUser scope) with installation-bound extra
/// entropy. The CurrentUser scope ties the protected state to the dedicated Windows service
/// account, and the entropy ties it to this installation identity, so blobs cannot be moved
/// between installations or accounts. Protect/unprotect failures are reported as null, never
/// as exceptions carrying DPAPI details.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsDpapiLocalKeyProtector : ILocalKeyProtector
{
    private readonly byte[] _entropy;

    public WindowsDpapiLocalKeyProtector(string installationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installationId);
        _entropy = SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("Faranou.KeyProtection.DpapiEntropy.v1|" + installationId));
    }

    public byte[]? TryProtect(byte[] plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        try
        {
            return ProtectedData.Protect(plaintext, _entropy, DataProtectionScope.CurrentUser);
        }
        catch (Exception exception) when (exception is CryptographicException or
            UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    public byte[]? TryUnprotect(byte[] ciphertext)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        try
        {
            return ProtectedData.Unprotect(ciphertext, _entropy, DataProtectionScope.CurrentUser);
        }
        catch (Exception exception) when (exception is CryptographicException or
            UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return null;
        }
    }
}

/// <summary>
/// Factory creating the protector for one installation. Windows-only; returns null on other
/// platforms so callers keep an explicit, reportable "unavailable" state.
/// </summary>
public static class LocalKeyProtectorFactory
{
    public static ILocalKeyProtector? TryCreateWindowsDpapiProtector(string installationId) =>
        OperatingSystem.IsWindows()
            ? new WindowsDpapiLocalKeyProtector(installationId)
            : null;
}

/// <summary>
/// File persistence for DPAPI-protected local key state. Writes are atomic (temporary file plus
/// <see cref="File.Replace"/>) so a crash can never leave a half-written anchor behind, and the
/// file must live inside the ACL-protected data directory owned by the service account.
/// </summary>
public sealed class ProtectedLocalKeyFile
{
    public ProtectedLocalKeyFile(string directory, string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        Directory = directory;
        FullPath = Path.Combine(directory, fileName);
    }

    public string Directory { get; }
    public string FullPath { get; }

    public bool Exists() => File.Exists(FullPath);

    /// <summary>Atomically replaces the stored blob; throws on IO failure (fail closed).</summary>
    public void Write(byte[] blob)
    {
        ArgumentNullException.ThrowIfNull(blob);
        System.IO.Directory.CreateDirectory(Directory);
        var temporaryPath = FullPath + ".new-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temporaryPath, blob);
            if (File.Exists(FullPath))
            {
                File.Replace(temporaryPath, FullPath, null);
            }
            else
            {
                File.Move(temporaryPath, FullPath);
            }
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
            catch (IOException)
            {
                // The temporary file is removed best-effort; the anchor file itself is untouched.
            }
        }
    }

    public byte[] Read() => File.ReadAllBytes(FullPath);
}
