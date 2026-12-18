using Infrastructure.Licensing.InstallationRegistration;
using Xunit;

namespace Template.Tests.Licensing.InstallationRegistration;

/// <summary>
/// Real Windows inventory collection tests. They run the actual registry/kernel32 collection on a
/// Windows runner (customer-key-protection-windows workflow) and prove that the collected facts map
/// to contract-shaped profiles. On non-Windows CI the class answers 404-equivalent: the tests are
/// skipped, and the Windows job is the place where the real behavior is enforced.
/// </summary>
public sealed class WindowsInstallationInventoryCollectorTests
{
    private static bool NotWindows() => !OperatingSystem.IsWindows();

    [Fact]
    public void Collect_ProducesRealWindowsFacts()
    {
        if (NotWindows())
            return;

        var collector = new WindowsInstallationServerInventoryCollector();
        var facts = collector.Collect();

        Assert.True(facts.IsWindows);
        Assert.False(string.IsNullOrWhiteSpace(facts.OperatingSystemName));
        Assert.False(string.IsNullOrWhiteSpace(facts.OperatingSystemVersion));
        Assert.False(string.IsNullOrWhiteSpace(facts.DotNetRuntimeVersion));
        Assert.True(facts.LogicalProcessorCount is > 0);
        Assert.True(facts.PhysicalMemoryBytes is > 0);
        Assert.True(facts.SystemDiskCapacityBytes is > 0);
        Assert.False(string.IsNullOrWhiteSpace(facts.Architecture));
    }

    [Fact]
    public void Collect_FactsMapToAContractShapedHardwareProfile()
    {
        if (NotWindows())
            return;

        var collector = new WindowsInstallationServerInventoryCollector();
        var facts = collector.Collect();
        var hardware = InstallationRegistrationProfileMapper.MapHardware(facts);

        Assert.Equal("Windows", InstallationRegistrationProfileMapper
            .MapSoftware(facts, "0.0.0-test").OperatingSystemFamily);
        // A real Windows machine always reports enough identity for the Dedicated contract rule.
        Assert.True(hardware.CpuModel is not null || hardware.MotherboardProduct is not null);
    }

    [Fact]
    public void NonWindowsCollector_FailsClosed()
    {
        if (OperatingSystem.IsWindows())
            return;

        Assert.Throws<PlatformNotSupportedException>(
            () => Infrastructure.Licensing.InstallationRegistration
                .NonWindowsInstallationServerInventoryCollector.Instance.Collect());
    }
}
