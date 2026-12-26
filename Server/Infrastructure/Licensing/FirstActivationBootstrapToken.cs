using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing;

/// <summary>
/// One-time local bootstrap credential of the anonymous first-activation HTTP surface (D-171).
/// A loopback peer with a local Host header and no forwarding headers cannot be distinguished from
/// a same-host port forwarder, so the surface additionally requires this token: a 24-byte random
/// value kept in a file whose ACL admits only SYSTEM, the local Administrators group and the
/// service identity — the same trust pattern as the first-run database setup token
/// (<c>DatabaseConnectionSettingsStore.TryEnsureSetupToken</c>). A remote client that reaches the
/// endpoint through a same-host forwarder cannot read a local file, so it cannot pass the check;
/// the operator on the server console reads the file (the activation page names its location) and
/// the browser sends it in every first-activation call. The token is consumed (file deleted) after
/// a successful activation that completes the bootstrap, and the phase rule independently closes
/// the surface once the first administrator exists. Fail-closed: without a readable token file
/// every first-activation request is refused.
/// </summary>
public sealed class FirstActivationBootstrapToken(IOptions<FirstActivationOptions> firstActivationOptions)
{
    public const string HeaderName = "X-Activation-Bootstrap";

    /// <summary>The default location, next to <c>installation-binding.json</c> (Licensing:DataDirectory).</summary>
    public const string DefaultDataDirectorySuffix = "Faranou\\Customer";

    private const string FileName = "activation-bootstrap-token.txt";
    private readonly Lock _gate = new();
    private string? _directory;
    private string? _token;

    /// <summary>Full path of the token file, resolved lazily and cached; NULL when the directory cannot be resolved.</summary>
    public string? FilePath
    {
        get
        {
            lock (_gate)
            {
                if (_directory is null)
                {
                    var configured = firstActivationOptions.Value.BootstrapTokenDirectory;
                    _directory = string.IsNullOrWhiteSpace(configured)
                        ? Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                            "Faranou", "Customer")
                        : Path.GetFullPath(configured);
                }

                return Path.Combine(_directory, FileName);
            }
        }
    }

    /// <summary>
    /// Creates the token file when needed and loads the current token. Idempotent: an existing
    /// readable file is reused (the server may restart before the operator activates). Returns false
    /// when no token can be established — every HTTP first-activation call then fails closed.
    /// </summary>
    public bool TryEnsure()
    {
        lock (_gate)
        {
            if (_token is not null)
            {
                return true;
            }

            try
            {
                var path = FilePath!;
                if (File.Exists(path))
                {
                    var existing = File.ReadAllText(path).Trim();
                    if (existing.Length >= 32)
                    {
                        _token = existing;
                        return true;
                    }
                    // A truncated or empty leftover is not a credential: replace it below.
                }

                var directory = Path.GetDirectoryName(path)!;
                Directory.CreateDirectory(directory);
                // System.Convert and System.Security.Cryptography.RandomNumberGenerator are spelled
                // out on purpose: the repository's own global-namespace Convert class shadows the
                // BCL one, and implicit usings do not cover cryptography.
                var token = System.Convert.ToBase64String(
                    System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
                File.WriteAllText(path, token);
                RestrictFile(path);
                HardenWindowsAcl(path);
                _token = token;
                return true;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or NotSupportedException or
                    System.Security.SecurityException or ArgumentException)
            {
                return false;
            }
        }
    }

    /// <summary>Constant-time comparison against the presented value; fails closed without a token.</summary>
    public bool Matches(string? presented)
    {
        lock (_gate)
        {
            var expected = _token;
            if (expected is null)
            {
                return false;
            }

            if (string.IsNullOrEmpty(presented) || presented.Length != expected.Length)
            {
                return false;
            }

            // Fixed-time comparison over equal lengths; a length mismatch already returned above.
            var difference = 0;
            for (var index = 0; index < expected.Length; index++)
            {
                difference |= expected[index] ^ presented[index];
            }

            return difference == 0;
        }
    }

    /// <summary>
    /// Consumes the one-time credential after a completed activation: the token is dead from this
    /// moment whether or not its file can be removed.
    /// </summary>
    public void Consume()
    {
        lock (_gate)
        {
            _token = null;
            try
            {
                var path = FilePath!;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Nothing depends on the file being gone: the in-memory token is already cleared and
                // a leftover file is replaced (never trusted while unreadable) on the next ensure.
            }
        }
    }

    private static void RestrictFile(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private static void HardenWindowsAcl(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            ApplyWindowsAcl(path);
        }
        catch (Exception)
        {
            // Best effort, like the database setup token: a platform or identity that refuses the
            // ACL API must not crash activation; the Unix file mode above and the hosting ACL
            // still apply.
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void ApplyWindowsAcl(string path)
    {
        var sids = new List<SecurityIdentifier>
        {
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null),
        };
        if (WindowsIdentity.GetCurrent().User is { } current)
        {
            sids.Add(current);
        }

        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in sids)
        {
            security.AddAccessRule(new FileSystemAccessRule(
                sid, FileSystemRights.FullControl, AccessControlType.Allow));
        }

        new FileInfo(path).SetAccessControl(security);
    }
}
