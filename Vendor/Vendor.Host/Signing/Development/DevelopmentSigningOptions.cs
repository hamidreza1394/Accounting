namespace Faranou.Vendor.Host.Signing.Development;

/// <summary>
/// Settings of the automatic Development signing infrastructure (SoftHSM2 + PKCS#11). Nothing here is a
/// secret: PINs are generated at runtime and kept in the Windows Credential Manager (or a 0600 file on
/// non-Windows development hosts), never in configuration, Git or logs.
/// </summary>
public sealed class DevelopmentSigningOptions
{
    public const string SectionName = "DevelopmentSigning";

    /// <summary>Opt-in per launch profile; only honoured in the Development environment.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Allow the Windows installer step (download + msiexec + UAC prompt) when SoftHSM2 is missing.
    /// Defaults to false: starting Vendor must never download software, run msiexec or raise a UAC
    /// prompt on its own. Operators who explicitly want the SoftHSM2 development token set
    /// DevelopmentSigning:AutoInstall=true together with DevelopmentSigning:Enabled=true.
    /// </summary>
    public bool AutoInstall { get; set; }

    /// <summary>Absolute persistent directory; default is the per-user local application data folder.</summary>
    public string? StateDirectory { get; set; }

    /// <summary>Explicit absolute PKCS#11 module path; skips discovery and installation.</summary>
    public string? ModulePath { get; set; }

    /// <summary>Explicit absolute path of <c>softhsm2-util</c>; default is derived from the module location.</summary>
    public string? UtilityPath { get; set; }

    public string TokenLabel { get; set; } = Pkcs11SigningEnvironmentPolicy.DevelopmentTokenLabelPrefix;

    public int RecoveryIntervalSeconds { get; set; } = 30;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(TokenLabel) ||
            System.Text.Encoding.UTF8.GetByteCount(TokenLabel) > 32 ||
            !TokenLabel.StartsWith(Pkcs11SigningEnvironmentPolicy.DevelopmentTokenLabelPrefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"DevelopmentSigning:TokenLabel must start with '{Pkcs11SigningEnvironmentPolicy.DevelopmentTokenLabelPrefix}' and fit in 32 bytes.");
        }

        if (StateDirectory is not null && !Path.IsPathFullyQualified(StateDirectory))
        {
            throw new InvalidOperationException("DevelopmentSigning:StateDirectory must be an absolute path.");
        }

        if (ModulePath is not null && !Path.IsPathFullyQualified(ModulePath))
        {
            throw new InvalidOperationException("DevelopmentSigning:ModulePath must be an absolute path.");
        }

        if (UtilityPath is not null && !Path.IsPathFullyQualified(UtilityPath))
        {
            throw new InvalidOperationException("DevelopmentSigning:UtilityPath must be an absolute path.");
        }

        if (RecoveryIntervalSeconds is < 5 or > 3600)
        {
            throw new InvalidOperationException("DevelopmentSigning:RecoveryIntervalSeconds must be between 5 and 3600.");
        }
    }
}

/// <summary>A signing state directory exists but is reachable or changeable by identities other than its owner.</summary>
public sealed class DevelopmentSigningDirectoryException(string path, string reason)
    : InvalidOperationException($"The Development signing directory is not private: {reason}")
{
    public string Path { get; } = path;

    public string MessageFa { get; } =
        "پوشهٔ وضعیت امضای Development خصوصی نیست و برای حساب‌های دیگر قابل دسترسی یا تغییر است (" + reason + "). " +
        "از مسیر پیش‌فرض کاربر استفاده کنید یا دسترسی پوشه را فقط به همین کاربر (و Administrators/SYSTEM در ویندوز) محدود کنید.";
}

/// <summary>
/// Directory creation and verification that works on every OS. A directory that already exists is verified, not
/// trusted: on Unix no group/other bit may be set (0700); on Windows only the current user, SYSTEM and
/// Administrators may hold access (an elevated installer and the token files rely on this folder).
/// </summary>
internal static class DevelopmentSigningDirectories
{
    private const UnixFileMode GroupOrOther =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    internal static void CreateOwnerOnly(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
            VerifyPrivateWindows(path);
            return;
        }

        Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var mode = File.GetUnixFileMode(path);
        if ((mode & GroupOrOther) != 0)
        {
            throw new DevelopmentSigningDirectoryException(path, "مجوز گروه یا دیگران روی پوشه تنظیم شده است؛ مجوز مجاز 0700 است");
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void VerifyPrivateWindows(string path)
    {
        var security = new DirectoryInfo(path).GetAccessControl();
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var user = identity.User;
        var administrators = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null);
        var creatorOwner = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.CreatorOwnerSid, null);

        if (security.GetOwner(typeof(System.Security.Principal.SecurityIdentifier)) is not System.Security.Principal.SecurityIdentifier owner ||
            (owner != user && owner != administrators))
        {
            throw new DevelopmentSigningDirectoryException(path, "مالک پوشه کاربر جاری یا Administrators نیست");
        }

        const System.Security.AccessControl.FileSystemRights sensitive =
            System.Security.AccessControl.FileSystemRights.ReadData |
            System.Security.AccessControl.FileSystemRights.WriteData |
            System.Security.AccessControl.FileSystemRights.AppendData |
            System.Security.AccessControl.FileSystemRights.WriteExtendedAttributes |
            System.Security.AccessControl.FileSystemRights.WriteAttributes |
            System.Security.AccessControl.FileSystemRights.Delete |
            System.Security.AccessControl.FileSystemRights.DeleteSubdirectoriesAndFiles |
            System.Security.AccessControl.FileSystemRights.ChangePermissions |
            System.Security.AccessControl.FileSystemRights.TakeOwnership;

        foreach (System.Security.AccessControl.FileSystemAccessRule rule in
                 security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(System.Security.Principal.SecurityIdentifier)))
        {
            if (rule.AccessControlType == System.Security.AccessControl.AccessControlType.Allow &&
                (rule.FileSystemRights & sensitive) != 0 &&
                rule.IdentityReference is System.Security.Principal.SecurityIdentifier sid &&
                sid != user && sid != administrators && sid != system && sid != creatorOwner)
            {
                throw new DevelopmentSigningDirectoryException(path, "ACL پوشه به حساب‌های غیرمجاز دسترسی می‌دهد");
            }
        }
    }
}

public sealed class DevelopmentSigningPaths
{
    public DevelopmentSigningPaths(string stateDirectory)
    {
        if (!Path.IsPathFullyQualified(stateDirectory))
        {
            throw new ArgumentException("State directory must be absolute.", nameof(stateDirectory));
        }

        StateDirectory = Path.GetFullPath(stateDirectory);
    }

    public string StateDirectory { get; }
    public string TokenDirectory => Path.Combine(StateDirectory, "tokens");
    public string ConfigFile => Path.Combine(StateDirectory, "softhsm2.conf");
    public string StateFile => Path.Combine(StateDirectory, "state.json");
    public string PublicKeysFile => Path.Combine(StateDirectory, "public-keys.json");
    public string LockFile => Path.Combine(StateDirectory, "bootstrap.lock");
    public string PinFile => Path.Combine(StateDirectory, "pins.json");
    public string DownloadDirectory => Path.Combine(StateDirectory, "downloads");

    public static DevelopmentSigningPaths Resolve(DevelopmentSigningOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!string.IsNullOrWhiteSpace(options.StateDirectory))
        {
            return new DevelopmentSigningPaths(options.StateDirectory);
        }

        var root = OperatingSystem.IsWindows()
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } xdg && Path.IsPathFullyQualified(xdg)
                ? xdg
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new InvalidOperationException("The per-user application data folder could not be resolved.");
        }

        return new DevelopmentSigningPaths(Path.Combine(root, "Faranou", "Vendor", "Signing", "Development"));
    }
}
