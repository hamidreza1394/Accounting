using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Faranou.Vendor.Host.Signing.Development;

/// <summary>The two PINs of the Development token. They never leave the secret store except into process memory.</summary>
public sealed record DevelopmentSigningPins(string SoPin, string UserPin);

public interface IDevelopmentSigningSecretStore
{
    DevelopmentSigningPins? Read();

    void Write(DevelopmentSigningPins pins);
}

/// <summary>PIN storage: Windows Credential Manager (per user) or a user-only 0600 file elsewhere.</summary>
public static class DevelopmentSigningSecretStores
{
    public static IDevelopmentSigningSecretStore Create(DevelopmentSigningPaths paths) =>
        OperatingSystem.IsWindows()
            ? new WindowsCredentialSecretStore(paths)
            : new OwnerOnlyFileSecretStore(paths.PinFile);

    /// <summary>One credential per state directory so a custom directory never reuses another token's PINs.</summary>
    internal static string CredentialTarget(DevelopmentSigningPaths paths)
    {
        var hash = Convert.ToHexString(SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(paths.StateDirectory.ToUpperInvariant())))[..16];
        return "Faranou.Vendor.Development.Signing." + hash;
    }

    public static DevelopmentSigningPins GeneratePins() =>
        new(RandomPin(), RandomPin());

    private static string RandomPin() =>
        RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789", 32);

    private sealed record Stored(string SoPin, string UserPin);

    internal static string Serialize(DevelopmentSigningPins pins) =>
        JsonSerializer.Serialize(new Stored(pins.SoPin, pins.UserPin));

    internal static DevelopmentSigningPins? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var stored = JsonSerializer.Deserialize<Stored>(json);
            return string.IsNullOrWhiteSpace(stored?.SoPin) || string.IsNullOrWhiteSpace(stored.UserPin)
                ? null
                : new DevelopmentSigningPins(stored.SoPin, stored.UserPin);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed class OwnerOnlyFileSecretStore(string path) : IDevelopmentSigningSecretStore
    {
        public DevelopmentSigningPins? Read() =>
            File.Exists(path) ? Deserialize(File.ReadAllText(path)) : null;

        public void Write(DevelopmentSigningPins pins)
        {
            DevelopmentSigningDirectories.CreateOwnerOnly(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            try
            {
                using (var stream = new FileStream(temporary, options))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(Serialize(pins));
                }

                File.Move(temporary, path, overwrite: true);
            }
            catch
            {
                // The temporary file holds both PINs: remove it, but never let a cleanup failure mask the real error.
                try
                {
                    File.Delete(temporary);
                }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
                {
                }

                throw;
            }
        }
    }

    private sealed class WindowsCredentialSecretStore : IDevelopmentSigningSecretStore
    {
        private readonly string _target;

        public WindowsCredentialSecretStore(DevelopmentSigningPaths paths) => _target = CredentialTarget(paths);

        public DevelopmentSigningPins? Read() =>
            Deserialize(VendorDevelopmentDatabaseSetup.WindowsCredential.Read(_target));

        public void Write(DevelopmentSigningPins pins) =>
            VendorDevelopmentDatabaseSetup.WindowsCredential.Write(_target, Serialize(pins));
    }
}

/// <summary>
/// Sets a process environment variable so that native PKCS#11 modules (which read it through the C runtime)
/// see it. The managed <c>Environment.SetEnvironmentVariable</c> alone is not visible to native code on Unix.
/// </summary>
public static class NativeEnvironment
{
    public static void Set(string name, string value)
    {
        Environment.SetEnvironmentVariable(name, value);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                _ = _putenv_s(name, value);
            }
            else if (OperatingSystem.IsLinux())
            {
                _ = setenv_linux(name, value, 1);
            }
            else if (OperatingSystem.IsMacOS())
            {
                _ = setenv_macos(name, value, 1);
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            // The managed value is still set; the bootstrap verifies the token is visible afterwards.
        }
    }

    /// <summary>Removes the variable for managed and native readers (used to restore a test process).</summary>
    public static void Unset(string name)
    {
        Environment.SetEnvironmentVariable(name, null);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                _ = _putenv_s(name, string.Empty);
            }
            else if (OperatingSystem.IsLinux())
            {
                _ = unsetenv_linux(name);
            }
            else if (OperatingSystem.IsMacOS())
            {
                _ = unsetenv_macos(name);
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            // Best effort only.
        }
    }

    [DllImport("ucrtbase.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int _putenv_s(string name, string value);

    [DllImport("libc.so.6", EntryPoint = "unsetenv", CharSet = CharSet.Ansi)]
    private static extern int unsetenv_linux(string name);

    [DllImport("libSystem.dylib", EntryPoint = "unsetenv", CharSet = CharSet.Ansi)]
    private static extern int unsetenv_macos(string name);

    [DllImport("libc.so.6", EntryPoint = "setenv", CharSet = CharSet.Ansi)]
    private static extern int setenv_linux(string name, string value, int overwrite);

    [DllImport("libSystem.dylib", EntryPoint = "setenv", CharSet = CharSet.Ansi)]
    private static extern int setenv_macos(string name, string value, int overwrite);
}
