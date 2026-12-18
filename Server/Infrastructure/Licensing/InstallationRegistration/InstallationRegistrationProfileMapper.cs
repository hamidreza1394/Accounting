using Faranou.Licensing.Contracts;

namespace Infrastructure.Licensing.InstallationRegistration;

/// <summary>
/// Pure, deterministic mapping from raw inventory facts to the versioned contract profiles of
/// PR #991. All text is sanitized to the contract's bounded, trimmed, control-character-free
/// form; any fact that cannot be sanitized stays <c>null</c> instead of becoming invalid input.
/// This class must stay free of platform and I/O dependencies so it is fully testable on every OS.
/// </summary>
public static class InstallationRegistrationProfileMapper
{
    public const int HardwareTextLimit = InstallationRegistrationContract.MaxHardwareTextChars;
    public const int SoftwareTextLimit = InstallationRegistrationContract.MaxSoftwareTextChars;

    /// <summary>Confirmed cloud markers. An on-premises Hyper-V guest shares the Microsoft
    /// "Virtual Machine" model with Azure, so the marker is deliberately conservative and the
    /// resulting CloudProvider label is informational, never an entitlement.</summary>
    public const string CloudProviderAws = "AWS";
    public const string CloudProviderAzure = "Azure";
    public const string CloudProviderGcp = "GCP";

    public static InstallationHardwareProfile MapHardware(InstallationServerInventoryFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var (machineKind, cloudProvider) = ResolveMachineKind(facts);
        return new InstallationHardwareProfile(
            SchemaVersion: InstallationRegistrationContract.CurrentSchemaVersion,
            MachineKind: machineKind,
            CloudProvider: cloudProvider,
            CloudInstanceIdentityDigestSha256: null,
            CpuVendor: Sanitize(facts.CpuVendor, HardwareTextLimit),
            CpuModel: Sanitize(facts.CpuModel, HardwareTextLimit),
            LogicalProcessorCount: facts.LogicalProcessorCount,
            PhysicalMemoryBytes: facts.PhysicalMemoryBytes,
            MotherboardManufacturer: Sanitize(facts.MotherboardManufacturer, HardwareTextLimit),
            MotherboardProduct: Sanitize(facts.MotherboardProduct, HardwareTextLimit),
            BiosVendor: Sanitize(facts.BiosVendor, HardwareTextLimit),
            BiosVersion: Sanitize(facts.BiosVersion, HardwareTextLimit),
            SystemDiskCapacityBytes: facts.SystemDiskCapacityBytes);
    }

    public static InstallationSoftwareProfile MapSoftware(
        InstallationServerInventoryFacts facts, string productVersion)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentException.ThrowIfNullOrWhiteSpace(productVersion);
        return new InstallationSoftwareProfile(
            SchemaVersion: InstallationRegistrationContract.CurrentSchemaVersion,
            OperatingSystemFamily: facts.IsWindows ? "Windows" : throw new InvalidOperationException(
                "The customer server inventory is only defined for Windows installations."),
            OperatingSystemName: RequireSanitized(facts.OperatingSystemName, SoftwareTextLimit),
            OperatingSystemVersion: RequireSanitized(facts.OperatingSystemVersion, SoftwareTextLimit),
            OperatingSystemBuild: Sanitize(facts.OperatingSystemBuild, SoftwareTextLimit),
            Architecture: RequireSanitized(facts.Architecture, 32),
            SqlServerProductVersion: Sanitize(facts.SqlServerProductVersion, SoftwareTextLimit),
            SqlServerEdition: Sanitize(facts.SqlServerEdition, SoftwareTextLimit),
            DotNetRuntimeVersion: RequireSanitized(facts.DotNetRuntimeVersion, SoftwareTextLimit),
            FaranouProductVersion: RequireSanitized(productVersion, SoftwareTextLimit));
    }

    /// <summary>The machine kind resolution. Only a confirmed marker produces <c>Cloud</c>, and a
    /// cloud marker without a provider name is never emitted (the contract requires the pair).</summary>
    public static (string MachineKind, string? CloudProvider) ResolveMachineKind(
        InstallationServerInventoryFacts facts)
    {
        var manufacturer = facts.MachineManufacturer?.Trim();
        var model = facts.MachineModel?.Trim();
        var combined = $"{manufacturer} {model}".ToLowerInvariant();

        if (combined.Contains("amazon ec2", StringComparison.Ordinal))
            return ("Cloud", CloudProviderAws);
        if (combined.Contains("google compute engine", StringComparison.Ordinal) ||
            combined.Contains("google gce", StringComparison.Ordinal) ||
            string.Equals(manufacturer, "Google", StringComparison.OrdinalIgnoreCase))
            return ("Cloud", CloudProviderGcp);
        if (combined.Contains("microsoft corporation", StringComparison.Ordinal) &&
            combined.Contains("virtual machine", StringComparison.Ordinal))
            return ("Cloud", CloudProviderAzure);

        return ("Dedicated", null);
    }

    /// <summary>
    /// Contract-safe text: control characters removed, whitespace runs collapsed, trimmed and
    /// bounded. Capacity is checked before every appended character and before every inserted
    /// separator space, so the result never exceeds <paramref name="maxLength"/>. A trailing
    /// separator space is never emitted, and a UTF-16 surrogate pair is never split. Empty
    /// results become <c>null</c> so optional fields stay honestly empty.
    /// </summary>
    public static string? Sanitize(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value) || maxLength < 1)
            return null;

        var builder = new System.Text.StringBuilder(Math.Min(value.Length, maxLength));
        var previousWasWhitespace = false;
        foreach (var character in value)
        {
            if (char.IsWhiteSpace(character))
            {
                previousWasWhitespace = builder.Length > 0;
                continue;
            }
            if (char.IsControl(character))
                continue;

            if (previousWasWhitespace)
            {
                // Reserve room for the separator and the next character before adding either.
                if (builder.Length + 1 >= maxLength)
                    break;
                var needsPair = character is >= '\uD800' and <= '\uDBFF';
                if (needsPair && builder.Length + 2 > maxLength)
                    break;
                builder.Append(' ');
                previousWasWhitespace = false;
            }

            if (builder.Length >= maxLength)
                break;
            if (character is >= '\uD800' and <= '\uDBFF' && builder.Length + 1 >= maxLength)
                break;
            builder.Append(character);
        }

        var sanitized = builder.ToString().TrimEnd();
        return sanitized.Length == 0 ? null : sanitized;
    }

    private static string RequireSanitized(string? value, int maxLength) =>
        Sanitize(value, maxLength) ?? throw new InvalidOperationException(
            "A required installation registration profile field is empty after sanitization.");
}
