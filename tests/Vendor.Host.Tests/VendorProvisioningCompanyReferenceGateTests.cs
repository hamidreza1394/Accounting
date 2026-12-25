using Faranou.Vendor.Host.Authorization;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// v5 (company-bound) provisioning issuance stays off unless a deployment explicitly opts in.
/// </summary>
public sealed class VendorProvisioningCompanyReferenceGateTests
{
    [Fact]
    public void DefaultGateIsDisabled()
    {
        Assert.False(VendorProvisioningCompanyReferenceGate.Disabled.IsEnabled);
    }

    [Fact]
    public void MissingConfigurationKeepsIssuanceDisabled()
    {
        var gate = VendorProvisioningCompanyReferenceGate.FromConfiguration(
            new ConfigurationBuilder().Build());

        Assert.False(gate.IsEnabled);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("")]
    [InlineData("yes")]
    [InlineData("1")]
    [InlineData("garbage")]
    public void OnlyAnExplicitTrueCanEverEnable(string value)
    {
        var gate = VendorProvisioningCompanyReferenceGate.FromConfiguration(Configure(value));

        Assert.False(gate.IsEnabled);
    }

    [Fact]
    public void ExplicitConfigurationEnablesIssuance_NowThatTheCustomerAppliesV5()
    {
        Assert.True(VendorProvisioningCompanyReferenceGate.CustomerConsumerReady);
        Assert.True(VendorProvisioningCompanyReferenceGate.FromConfiguration(Configure("true")).IsEnabled);
    }

    [Fact]
    public void ExplicitConstructionIsAvailableOnlyForTestsAndInternalWiring()
    {
        Assert.True(new VendorProvisioningCompanyReferenceGate(enabled: true).IsEnabled);
        Assert.False(new VendorProvisioningCompanyReferenceGate(enabled: false).IsEnabled);
    }

    private static IConfiguration Configure(string value) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [VendorProvisioningCompanyReferenceGate.ConfigurationKey] = value
            })
            .Build();
}
