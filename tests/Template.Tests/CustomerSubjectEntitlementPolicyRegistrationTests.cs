using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Template.Tests;

/// <summary>
/// The host policy for payload v3 must fail closed when the deployment mode is not configured explicitly,
/// instead of silently falling back to the Dedicated default of <see cref="LicenseRuntimeGateOptions"/>.
/// </summary>
public sealed class CustomerSubjectEntitlementPolicyRegistrationTests
{
    private static SubjectEntitlementEnforcementPolicy Resolve(Dictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddOptions<LicenseRuntimeGateOptions>().Configure(options =>
        {
            var configured = configuration[LicenseRuntimeGateOptions.DeploymentModeSectionName];
            if (!string.IsNullOrWhiteSpace(configured)) options.DeploymentMode = configured;
        });
        services.AddCustomerLicenseRuntimeEvaluator(configuration);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<SubjectEntitlementEnforcementPolicy>();
    }

    [Fact]
    public void MissingDeploymentMode_WithFlagOn_ExpectsNoModel_SoV3FailsClosed()
    {
        var policy = Resolve(new() { ["Licensing:SubjectEntitlementEnforcement:Enabled"] = "true" });

        Assert.True(policy.Enabled);
        Assert.Null(policy.ExpectedDeploymentModel);
    }

    [Theory]
    [InlineData("Cloud", "Cloud")]
    [InlineData("cloud", "Cloud")]
    [InlineData("Dedicated", "Dedicated")]
    public void ExplicitDeploymentMode_IsExpected(string configured, string expected)
    {
        var policy = Resolve(new()
        {
            ["Licensing:SubjectEntitlementEnforcement:Enabled"] = "true",
            ["Licensing:DeploymentMode"] = configured
        });

        Assert.Equal(expected, policy.ExpectedDeploymentModel);
    }

    [Fact]
    public void DefaultConfiguration_KeepsV3Disabled()
    {
        var policy = Resolve(new() { ["Licensing:DeploymentMode"] = "Dedicated" });

        Assert.False(policy.Enabled);
    }
}
