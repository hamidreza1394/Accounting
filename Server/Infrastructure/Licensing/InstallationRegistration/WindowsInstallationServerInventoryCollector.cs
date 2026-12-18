using System.Data;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Infrastructure.Licensing.InstallationRegistration;

/// <summary>
/// Windows implementation of the real server inventory collection. It reads only public,
/// secret-free facts through the Windows registry and kernel32 APIs — the same lightweight
/// approach as the TPM capability probe (no WMI dependency, no network call, no elevated
/// rights). Every individual fact degrades to <c>null</c>; collection itself fails only when
/// even the operating-system facts are unavailable.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsInstallationServerInventoryCollector : IInstallationServerInventoryCollector
{
    private const string BiosRegistryKey = @"HARDWARE\DESCRIPTION\System\BIOS";
    private const string ProcessorRegistryKey = @"HARDWARE\DESCRIPTION\System\CentralProcessor\0";
    private const string SystemInformationRegistryKey = @"SYSTEM\CurrentControlSet\Control\SystemInformation";

    public InstallationServerInventoryFacts Collect(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The Windows server inventory collector requires Windows.");

        cancellationToken.ThrowIfCancellationRequested();

        var osVersion = Environment.OSVersion;
        var (sqlVersion, sqlEdition) = (null as string, null as string);
        return new InstallationServerInventoryFacts(
            IsWindows: true,
            MachineManufacturer: ReadRegistryValue(SystemInformationRegistryKey, "SystemManufacturer"),
            MachineModel: ReadRegistryValue(SystemInformationRegistryKey, "SystemProductName"),
            CpuVendor: ReadRegistryValue(ProcessorRegistryKey, "VendorIdentifier"),
            CpuModel: ReadRegistryValue(ProcessorRegistryKey, "ProcessorNameString"),
            LogicalProcessorCount: ReadLogicalProcessorCount(),
            PhysicalMemoryBytes: ReadInstalledPhysicalMemory(),
            MotherboardManufacturer: ReadRegistryValue(BiosRegistryKey, "BaseBoardManufacturer"),
            MotherboardProduct: ReadRegistryValue(BiosRegistryKey, "BaseBoardProduct"),
            BiosVendor: ReadRegistryValue(BiosRegistryKey, "BIOSVendor"),
            BiosVersion: ReadRegistryValue(BiosRegistryKey, "BIOSVersion"),
            SystemDiskCapacityBytes: ReadSystemDriveCapacity(),
            OperatingSystemName: SanitizeOperatingSystemName(osVersion),
            OperatingSystemVersion: $"{osVersion.Version.Major}.{osVersion.Version.Minor}",
            OperatingSystemBuild: osVersion.Version.Build.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Architecture: System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            DotNetRuntimeVersion: Environment.Version.ToString(),
            SqlServerProductVersion: sqlVersion,
            SqlServerEdition: sqlEdition);
    }

    /// <summary>
    /// Adds the SQL Server facts observed through the application's database connection.
    /// Kept separate from <see cref="Collect"/> so inventory collection never depends on database
    /// availability; when the query fails (for example a non-SQL Server provider in tests) the
    /// caller keeps the optional SQL fields empty.
    /// </summary>
    public static InstallationServerInventoryFacts WithSqlServerFacts(
        InstallationServerInventoryFacts facts,
        string? sqlServerProductVersion,
        string? sqlServerEdition) =>
        facts with { SqlServerProductVersion = sqlServerProductVersion, SqlServerEdition = sqlServerEdition };

    /// <summary>
    /// Reads the SQL Server product version and edition over the given connection. When the
    /// connection is closed it is opened for this query and closed again afterwards; a connection
    /// that was already open is left open. Every failure (open or query) is best-effort and
    /// returns empty facts — it never invents values and never leaks an open connection.
    /// </summary>
    public static async Task<(string? ProductVersion, string? Edition)> TryReadSqlServerFactsAsync(
        System.Data.Common.DbConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var connectionState = connection.State;
        if (connectionState is not (ConnectionState.Open or ConnectionState.Closed))
            return (null, null);

        var openedHere = false;
        try
        {
            if (connectionState == ConnectionState.Closed)
            {
                await connection.OpenAsync(cancellationToken);
                openedHere = true;
            }

            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(128)), " +
                "CAST(SERVERPROPERTY('Edition') AS nvarchar(128));";
            command.CommandTimeout = 5;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                return (null, null);

            var version = reader.IsDBNull(0) ? null : reader.GetString(0);
            var edition = reader.IsDBNull(1) ? null : reader.GetString(1);
            return (string.IsNullOrWhiteSpace(version) ? null : version, string.IsNullOrWhiteSpace(edition) ? null : edition);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return (null, null);
        }
        finally
        {
            if (openedHere)
            {
                try
                {
                    await connection.CloseAsync();
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // Closing a connection that this method opened is best-effort; a close failure
                    // must not turn a successful read into an error or mask the returned facts.
                }
            }
        }
    }

    private static string? ReadRegistryValue(string keyPath, string valueName)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(keyPath, writable: false);
            if (key?.GetValue(valueName) is not string value)
                return null;

            var cleaned = value.Trim('\0', ' ', '\t').Trim();
            return cleaned.Length == 0 ? null : cleaned;
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static int? ReadLogicalProcessorCount() =>
        Environment.ProcessorCount > 0 ? Environment.ProcessorCount : null;

    private static long? ReadInstalledPhysicalMemory()
    {
        try
        {
            return GetPhysicallyInstalledSystemMemory(out var kilobytes) && kilobytes > 0
                ? kilobytes * 1024
                : null;
        }
        catch (DllNotFoundException)
        {
            return null;
        }
    }

    private static long? ReadSystemDriveCapacity()
    {
        try
        {
            var systemRoot = Path.GetPathRoot(Environment.SystemDirectory);
            if (string.IsNullOrWhiteSpace(systemRoot) ||
                !GetDiskFreeSpaceExW(systemRoot, out _, out var totalBytes, out _))
                return null;

            return totalBytes > 0 ? totalBytes : null;
        }
        catch (DllNotFoundException)
        {
            return null;
        }
    }

    private static string SanitizeOperatingSystemName(OperatingSystem osVersion)
    {
        // "Microsoft Windows NT 10.0.26100" → the family name without the version suffix; the
        // version and build travel in their own contract fields.
        var platformText = osVersion.VersionString;
        var separator = platformText.IndexOf(" NT ", StringComparison.OrdinalIgnoreCase);
        return (separator > 0 ? platformText[..separator] : platformText).Trim();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out long totalMemoryInKilobytes);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool GetDiskFreeSpaceExW(
        string lpDirectoryName,
        out long lpFreeBytesAvailableToCaller,
        out long lpTotalNumberOfBytes,
        out long lpTotalNumberOfFreeBytes);
}
