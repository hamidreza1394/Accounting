using Faranou.Licensing.Contracts;
using Infrastructure.Licensing.InstallationRegistration;
using Xunit;

namespace Template.Tests.Licensing.InstallationRegistration;

public sealed class InstallationRegistrationProfileMapperTests
{
    [Fact]
    public void MapHardware_ShapesEveryContractFieldWithCurrentSchemaVersion()
    {
        var hardware = InstallationRegistrationProfileMapper.MapHardware(InstallationRegistrationTestSupport.DefaultFacts);

        Assert.Equal(InstallationRegistrationContract.CurrentSchemaVersion, hardware.SchemaVersion);
        Assert.Equal("Dedicated", hardware.MachineKind);
        Assert.Null(hardware.CloudProvider);
        Assert.Equal("GenuineIntel", hardware.CpuVendor);
        Assert.Equal("Intel(R) Core(TM) i7-10700 CPU @ 2.90GHz", hardware.CpuModel);
        Assert.Equal(16, hardware.LogicalProcessorCount);
        Assert.Equal(34_359_738_368L, hardware.PhysicalMemoryBytes);
        Assert.Equal("Contoso", hardware.MotherboardManufacturer);
        Assert.Equal("0K9T7X", hardware.MotherboardProduct);
        Assert.Equal("Contoso", hardware.BiosVendor);
        Assert.Equal("1.4.9", hardware.BiosVersion);
        Assert.Equal(512_110_190_592L, hardware.SystemDiskCapacityBytes);
    }

    [Fact]
    public void MapHardware_ConfirmedCloudMarkersProduceCloudKindWithProvider()
    {
        Assert.Equal(("Cloud", InstallationRegistrationProfileMapper.CloudProviderAws),
            InstallationRegistrationProfileMapper.ResolveMachineKind(
                InstallationRegistrationTestSupport.DefaultFacts with
                {
                    MachineManufacturer = "Amazon EC2",
                    MachineModel = "m5.large"
                }));

        Assert.Equal(("Cloud", InstallationRegistrationProfileMapper.CloudProviderAzure),
            InstallationRegistrationProfileMapper.ResolveMachineKind(
                InstallationRegistrationTestSupport.DefaultFacts with
                {
                    MachineManufacturer = "Microsoft Corporation",
                    MachineModel = "Virtual Machine"
                }));

        Assert.Equal(("Cloud", InstallationRegistrationProfileMapper.CloudProviderGcp),
            InstallationRegistrationProfileMapper.ResolveMachineKind(
                InstallationRegistrationTestSupport.DefaultFacts with
                {
                    MachineManufacturer = "Google",
                    MachineModel = "Google Compute Engine"
                }));
    }

    [Fact]
    public void MapHardware_GenericVirtualizationStaysDedicatedWithoutCloudProvider()
    {
        var (kind, provider) = InstallationRegistrationProfileMapper.ResolveMachineKind(
            InstallationRegistrationTestSupport.DefaultFacts with
            {
                MachineManufacturer = "VMware, Inc.",
                MachineModel = "VMware Virtual Platform"
            });

        Assert.Equal("Dedicated", kind);
        Assert.Null(provider);
    }

    [Fact]
    public void MapSoftware_SetsWindowsFamilyAndRequiredVersions()
    {
        var software = InstallationRegistrationProfileMapper.MapSoftware(
            InstallationRegistrationTestSupport.DefaultFacts, "1.2.3");

        Assert.Equal(InstallationRegistrationContract.CurrentSchemaVersion, software.SchemaVersion);
        Assert.Equal("Windows", software.OperatingSystemFamily);
        Assert.Equal("Microsoft Windows", software.OperatingSystemName);
        Assert.Equal("26100", software.OperatingSystemBuild);
        Assert.Equal("X64", software.Architecture);
        Assert.Equal("16.0.1000.6", software.SqlServerProductVersion);
        Assert.Equal("Standard Edition (64-bit)", software.SqlServerEdition);
        Assert.Equal("10.0.3", software.DotNetRuntimeVersion);
        Assert.Equal("1.2.3", software.FaranouProductVersion);
    }

    [Fact]
    public void MapSoftware_NonWindowsFactsFailClosed()
    {
        var facts = InstallationRegistrationTestSupport.DefaultFacts with { IsWindows = false };
        Assert.Throws<InvalidOperationException>(
            () => InstallationRegistrationProfileMapper.MapSoftware(facts, "1.2.3"));
    }

    [Fact]
    public void Sanitize_StripsControlCharactersCollapsesWhitespaceAndTruncates()
    {
        var longText = new string('x', InstallationRegistrationProfileMapper.HardwareTextLimit + 50);
        var sanitized = InstallationRegistrationProfileMapper.Sanitize(
            "  Contoso\t\r\n  Systems\u0001 Inc   Ltd  " + longText,
            InstallationRegistrationProfileMapper.HardwareTextLimit);

        Assert.NotNull(sanitized);
        Assert.DoesNotContain('\r', sanitized);
        Assert.DoesNotContain('\n', sanitized);
        Assert.DoesNotContain('\u0001', sanitized);
        Assert.Equal(InstallationRegistrationProfileMapper.HardwareTextLimit, sanitized.Length);
        Assert.StartsWith("Contoso Systems Inc Ltd", sanitized);
        Assert.DoesNotContain("  ", sanitized);
    }

    [Fact]
    public void Sanitize_BlankInputBecomesNull()
    {
        Assert.Null(InstallationRegistrationProfileMapper.Sanitize("   \t\r\n ", 32));
        Assert.Null(InstallationRegistrationProfileMapper.Sanitize(null, 32));
    }

    [Fact]
    public void MappedProfiles_SatisfyTheContractValidation()
    {
        var hardware = InstallationRegistrationProfileMapper.MapHardware(InstallationRegistrationTestSupport.DefaultFacts);
        var software = InstallationRegistrationProfileMapper.MapSoftware(
            InstallationRegistrationTestSupport.DefaultFacts, "1.2.3");

        // The digest computation requires a canonical-serializable profile; a contract-invalid
        // profile would break the vendor exchange, so assert the canonical round trip here.
        var digest = InstallationRegistrationContract.ComputeHardwareProfileSha256(hardware);
        Assert.Equal(64, digest.Length);
        Assert.All(digest, character => Assert.True(Uri.IsHexDigit(character)));
        Assert.True(software.OperatingSystemVersion.Length > 0);
        Assert.True(software.DotNetRuntimeVersion.Length > 0);
        Assert.True(software.FaranouProductVersion.Length > 0);
    }
}
