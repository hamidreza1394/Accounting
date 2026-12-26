using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing;

/// <summary>
/// One-time local bootstrap credential of the anonymous first-activation HTTP surface (D-173).
/// A loopback peer with a local Host header and no forwarding headers cannot be distinguished from
/// a same-host port forwarder, so the surface additionally requires this token: a 24-byte random
/// value kept in a file whose ACL admits only SYSTEM, the local Administrators group and the
/// service identity — the same trust pattern as the first-run database setup token
/// (<c>DatabaseConnectionSettingsStore.TryEnsureSetupToken</c>). A remote client that reaches the
/// endpoint through a same-host forwarder cannot read a local file, so it cannot pass the check;
/// the operator on the server console reads the file (the activation page names its location) and
/// the browser sends it in every first-activation call.
/// </summary>
/// <remarks>
/// The credential is consumed after an activation that creates the first administrator. Consumption
/// is durable and independent of the cached value: a marker file stays next to the token directory,
/// so a restart, a second <see cref="TryEnsure"/> call or a deletion the platform refuses can never
/// resurrect the consumed value — and when the marker itself cannot be written, the token file is
/// kept so a restart records the consumption instead of issuing a fresh credential. An existing
/// value is trusted only when its permissions are already restricted, the proof of secure creation
/// and ownership; a file another local identity could read is not a credential — its value is
/// discarded and a fresh token is created through the secure creation path. Every failure
/// (unresolvable path, unwritable directory, unverifiable ACL) fails closed: the HTTP surface then
/// refuses every first-activation request instead of degrading to "loopback only".
/// </remarks>
public sealed class FirstActivationBootstrapToken
{
    public const string HeaderName = "X-Activation-Bootstrap";

    /// <summary>The token file name inside the bootstrap-token directory.</summary>
    public const string FileName = "activation-bootstrap-token.txt";

    /// <summary>
    /// The durable consumption latch next to the token file. It carries no secret; its presence is
    /// what makes <see cref="TryEnsure"/> refuse to issue or reload a credential again.
    /// </summary>
    public const string ConsumedMarkerFileName = FileName + ".consumed";

    /// <summary>The shortest value ever accepted as a credential (24 random bytes in Base64 = 32 chars).</summary>
    private const int MinimumTokenLength = 32;

    private const string ConsumedMarkerContent = "consumed";

    private static readonly UnixFileMode RestrictedUnixMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static readonly UnixFileMode GroupAndOtherModes =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private readonly Lock _gate = new();
    private string? _directory;
    private bool _directoryResolved;
    private string? _token;
    private bool _consumed;
    private readonly ILogger? _logger;

    public FirstActivationBootstrapToken(
        IOptions<FirstActivationOptions> firstActivationOptions,
        IConfiguration configuration,
        ILogger<FirstActivationBootstrapToken>? logger = null)
    {
        Options = firstActivationOptions;
        Configuration = configuration;
        _logger = logger;
    }

    private IOptions<FirstActivationOptions> Options { get; }

    private IConfiguration Configuration { get; }

    /// <summary>Why the configured directory could not be resolved, else NULL; safe to log.</summary>
    public string? PathError { get; private set; }

    /// <summary>
    /// Full path of the token file, resolved lazily and cached; NULL when the directory cannot be
    /// resolved. Never throws: an invalid configured directory must disable the surface, not stop
    /// the host (a log statement evaluates this property outside any catch).
    /// </summary>
    public string? FilePath => ResolveDirectory() is { } directory ? Path.Combine(directory, FileName) : null;

    /// <summary>Full path of the durable consumption latch, NULL when the directory cannot be resolved.</summary>
    public string? ConsumedMarkerPath =>
        ResolveDirectory() is { } directory ? Path.Combine(directory, ConsumedMarkerFileName) : null;

    /// <summary>True once the one-time credential was consumed; it is never issued again.</summary>
    public bool IsConsumed
    {
        get
        {
            lock (_gate)
            {
                return _consumed;
            }
        }
    }

    /// <summary>
    /// Creates the token file when needed and loads the current token. Idempotent: an existing
    /// file whose permissions are ALREADY restricted is reused (the server may restart before the
    /// operator activates); a consumed credential is never reloaded or reissued. An existing value
    /// is trusted only when its restricted permissions prove that only SYSTEM, the local
    /// Administrators and the service identity could have written it: a file another local identity
    /// could read — or one whose ACL was merely repaired just now — is not a credential, its value
    /// is discarded and a fresh token is created through the secure creation path. Returns false
    /// when no trusted token can be established — every HTTP first-activation call then fails
    /// closed.
    /// </summary>
    public bool TryEnsure()
    {
        lock (_gate)
        {
            if (_consumed)
            {
                return false;
            }

            if (_token is not null)
            {
                return true;
            }

            var path = FilePath;
            if (path is null)
            {
                _logger?.LogError(
                    "The activation bootstrap token directory could not be resolved ({Error}); first activation stays refused.",
                    PathError);
                return false;
            }

            try
            {
                if (File.Exists(ConsumedMarkerPath!))
                {
                    return RefuseConsumed("the consumption marker exists");
                }

                if (File.Exists(path))
                {
                    var existing = File.ReadAllText(path).Trim();
                    if (string.Equals(existing, ConsumedMarkerContent, StringComparison.Ordinal))
                    {
                        return RefuseConsumed("the token file carries the consumption marker");
                    }

                    if (existing.Length >= MinimumTokenLength)
                    {
                        // Verify-only: the value is accepted exactly when the file's permissions are
                        // ALREADY restricted, which is the proof of secure creation and ownership.
                        // A file another local identity could read (or one whose ACL was repaired
                        // moments ago) is never trusted on content: its value is discarded and a
                        // fresh credential is issued through the secure creation path below.
                        if (HasRestrictedPermissions(path))
                        {
                            _token = existing;
                            return true;
                        }

                        _logger?.LogWarning(
                            "The activation bootstrap token file at {Path} was not created with restricted permissions; its value is not a credential and a fresh one is issued.",
                            path);
                        File.Delete(path);
                    }
                    else
                    {
                        // A truncated, empty or otherwise tampered-down leftover is not a credential.
                        File.Delete(path);
                    }
                }

                var directory = Path.GetDirectoryName(path)!;
                Directory.CreateDirectory(directory);
                // System.Convert and System.Security.Cryptography.RandomNumberGenerator are spelled
                // out on purpose: the repository's own global-namespace Convert class shadows the
                // BCL one, and implicit usings do not cover cryptography.
                var token = System.Convert.ToBase64String(
                    System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
                CreateRestrictedFile(path, token);
                _token = token;
                return true;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or NotSupportedException or
                    System.Security.SecurityException or ArgumentException or PlatformNotSupportedException)
            {
                // No path, permission or platform detail of the exception is logged as text: the
                // type and the already-public directory name are enough to diagnose this.
                _logger?.LogError(
                    "The activation bootstrap token file could not be created at {Path} ({Error}); first activation stays refused.",
                    path, exception.GetType().Name);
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
    /// moment whether or not its file can be removed, and it stays dead across restarts. The durable
    /// latch is written BEFORE the secret is deleted, and if the deletion is refused the secret is
    /// overwritten in place, so no failure path leaves a usable value behind. When the durable latch
    /// itself cannot be written (access denied, disk full, an unwritable directory), the token file
    /// is KEPT: deleting it would leave a restarted instance with neither marker nor token, which
    /// would mint a fresh credential and break the one-time guarantee. The in-process flag already
    /// refuses reuse; a restart re-reads the same credential and records the consumption then.
    /// </summary>
    public void Consume()
    {
        lock (_gate)
        {
            _consumed = true;
            _token = null;
            var path = FilePath;
            if (path is null)
            {
                return;
            }

            var marker = ConsumedMarkerPath!;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
                File.WriteAllText(marker, ConsumedMarkerContent);
                RestrictCreatedFile(marker);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or NotSupportedException or
                    System.Security.SecurityException or ArgumentException or PlatformNotSupportedException)
            {
                // The durable latch is not in place. The token file MUST stay: a restarted instance
                // must re-read this same credential and retry the consumption instead of finding
                // neither marker nor token and issuing a fresh one.
                _logger?.LogError(
                    "The activation bootstrap consumption marker could not be written ({Error}); the token file is kept so a restart records the consumption instead of issuing a fresh credential.",
                    exception.GetType().Name);
                return;
            }

            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or NotSupportedException or
                    System.Security.SecurityException)
            {
                // The platform refused the deletion: overwrite the secret so a restart cannot read it
                // back. A failure here leaves the marker (or the in-process flag) as the only latch.
                _logger?.LogError(
                    "The consumed activation bootstrap token file could not be deleted ({Error}); its content is overwritten.",
                    exception.GetType().Name);
                TryOverwriteWithMarker(path);
            }
        }
    }

    /// <summary>
    /// Clears the consumption latch and the token file so a deliberately reopened bootstrap window
    /// (a fresh installation state: the database was replaced on purpose) can issue a new
    /// credential. The activation surface never calls this; only an operator action that reopens the
    /// window (and the integration fixture that simulates it) does.
    /// </summary>
    public void ResetForReopenedBootstrapWindow()
    {
        lock (_gate)
        {
            _consumed = false;
            _token = null;
            if (FilePath is not { } path)
            {
                return;
            }

            TryDelete(path);
            TryDelete(ConsumedMarkerPath!);
        }
    }

    private string? ResolveDirectory()
    {
        lock (_gate)
        {
            if (_directoryResolved)
            {
                return _directory;
            }

            _directoryResolved = true;
            try
            {
                var configured = Options.Value.BootstrapTokenDirectory;
                _directory = Path.GetFullPath(
                    !string.IsNullOrWhiteSpace(configured)
                        ? configured
                        // The default is the licensing data directory, next to
                        // installation-binding.json: the supported installer creates it, grants the
                        // service write access and resets its ACL to SYSTEM, the local
                        // Administrators and the service SID only (D-173), so a custom DataPath also
                        // carries the token.
                        : !string.IsNullOrWhiteSpace(Configuration[InstallationBindingStore.DirectoryKey])
                            ? Configuration[InstallationBindingStore.DirectoryKey]!
                            : Path.Combine(
                                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                                "Faranou", "Customer"));
            }
            catch (Exception exception) when (
                exception is ArgumentException or NotSupportedException or
                    System.Security.SecurityException or PathTooLongException)
            {
                // An invalid configured directory disables the surface; it must never stop the host.
                _directory = null;
                PathError = exception.GetType().Name;
            }

            return _directory;
        }
    }

    private bool RefuseConsumed(string reason)
    {
        _consumed = true;
        _token = null;
        _logger?.LogWarning("The activation bootstrap credential was already consumed ({Reason}); it is not issued again.", reason);
        return false;
    }

    /// <summary>
    /// Creates the file with restricted permissions FIRST and only then writes the secret, so no
    /// window exists in which the token is readable by another identity. A platform that refuses the
    /// restriction deletes the half-created file and fails closed.
    /// </summary>
    private static void CreateRestrictedFile(string path, string token)
    {
        // On Unix the creation mode is applied atomically by the open itself; on Windows the file is
        // created empty, its protected ACL is applied and verified, and only then the secret is
        // written. FileStreamOptions.UnixCreateMode must stay NULL on Windows.
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            UnixCreateMode = OperatingSystem.IsWindows() ? null : RestrictedUnixMode
        };
        using var stream = new FileStream(path, options);
        var restricted = OperatingSystem.IsWindows()
            ? TryApplyWindowsAcl(path) && HasRestrictedWindowsAcl(path)
            : HasRestrictedUnixMode(path);
        if (!restricted)
        {
            stream.Dispose();
            TryDelete(path);
            throw new IOException("The activation bootstrap token file permissions could not be restricted.");
        }

        stream.Write(Encoding.ASCII.GetBytes(token));
        stream.Flush(flushToDisk: true);
    }

    /// <summary>
    /// Verifies (without modifying) that an existing file's permissions admit only SYSTEM, the local
    /// Administrators and the service identity. This is the proof of secure creation and ownership
    /// an existing value needs before it is trusted; a file that fails the check is never repaired
    /// into a credential — its value is discarded and a fresh token is created securely.
    /// </summary>
    private static bool HasRestrictedPermissions(string path)
    {
        return OperatingSystem.IsWindows()
            ? HasRestrictedWindowsAcl(path)
            : HasRestrictedUnixMode(path);
    }

    private static bool HasRestrictedUnixMode(string path)
    {
        try
        {
            return (File.GetUnixFileMode(path) & GroupAndOtherModes) == 0;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException or
                System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>
    /// Reads the token file, and returns false when any allow entry names an identity outside SYSTEM,
    /// the local Administrators and the service identity, or when inheritance is still enabled.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool HasRestrictedWindowsAcl(string path)
    {
        try
        {
            var granted = GrantedSids();
            var security = new FileInfo(path).GetAccessControl(AccessControlSections.Access);
            if (!security.AreAccessRulesProtected)
            {
                return false;
            }

            foreach (FileSystemAccessRule rule in security.GetAccessRules(
                         includeExplicit: true, includeInherited: true, targetType: typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType != AccessControlType.Allow)
                {
                    continue;
                }

                if (rule.IdentityReference is not SecurityIdentifier sid || !granted.Contains(sid))
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException or
                System.Security.SecurityException or InvalidOperationException or IdentityNotMappedException or
                PlatformNotSupportedException)
        {
            return false;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool TryApplyWindowsAcl(string path)
    {
        try
        {
            ApplyWindowsAcl(path);
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException or
                System.Security.SecurityException or InvalidOperationException or IdentityNotMappedException or
                PlatformNotSupportedException)
        {
            return false;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void ApplyWindowsAcl(string path)
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in GrantedSids())
        {
            security.AddAccessRule(new FileSystemAccessRule(
                sid, FileSystemRights.FullControl, AccessControlType.Allow));
        }

        new FileInfo(path).SetAccessControl(security);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static HashSet<SecurityIdentifier> GrantedSids()
    {
        var sids = new HashSet<SecurityIdentifier>
        {
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null)
        };
        if (WindowsIdentity.GetCurrent().User is { } current)
        {
            sids.Add(current);
        }

        return sids;
    }

    /// <summary>Best-effort restriction of the (secret-free) consumption marker.</summary>
    private static void RestrictCreatedFile(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            TryApplyWindowsAcl(path);
            return;
        }

        try
        {
            File.SetUnixFileMode(path, RestrictedUnixMode);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException or
                System.Security.SecurityException)
        {
            // The marker is not a credential; a wider mode on it exposes no secret.
        }
    }

    private static void TryOverwriteWithMarker(string path)
    {
        try
        {
            File.WriteAllText(path, ConsumedMarkerContent);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException or
                System.Security.SecurityException)
        {
            // Nothing else can be done; the durable marker (or the in-process flag) still refuses.
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException or
                System.Security.SecurityException)
        {
            // A leftover file is either the marker (which refuses reuse) or a token whose ACL is
            // re-verified before any future trust.
        }
    }
}
