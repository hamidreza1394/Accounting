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

    /// <summary>Allow the Windows installer step (UAC prompt) when SoftHSM2 is missing.</summary>
    public bool AutoInstall { get; set; } = true;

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

/// <summary>Persistent per-user locations of the Development token. All live outside the repository and temp folders.</summary>
/// <summary>Directory creation that works on every OS: owner-only (0700) on Unix, plain on Windows (where the mode overload throws).</summary>
internal static class DevelopmentSigningDirectories
{
    internal static void CreateOwnerOnly(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
            return;
        }

        Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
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
