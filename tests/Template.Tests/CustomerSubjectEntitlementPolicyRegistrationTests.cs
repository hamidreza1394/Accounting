using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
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
            options.Enabled = string.Equals(configuration["Licensing:RuntimeGate:Enabled"], "true", StringComparison.OrdinalIgnoreCase);
        });
        services.AddCustomerLicenseRuntimeEvaluator(configuration);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<SubjectEntitlementEnforcementPolicy>();
    }

    [Fact]
    public void MissingDeploymentMode_WithFlagOn_RefusesToStart()
    {
        var ex = Assert.Throws<OptionsValidationException>(() => Resolve(new()
        {
            ["Licensing:SubjectEntitlementEnforcement:Enabled"] = "true",
            ["Licensing:RuntimeGate:Enabled"] = "true"
        }));

        Assert.Contains("explicit Licensing:DeploymentMode", string.Join(" ", ex.Failures));
    }

    [Fact]
    public void FlagOn_WithoutEnabledRuntimeGate_RefusesToStart()
    {
        var ex = Assert.Throws<OptionsValidationException>(() => Resolve(new()
        {
            ["Licensing:SubjectEntitlementEnforcement:Enabled"] = "true",
            ["Licensing:DeploymentMode"] = "Dedicated"
        }));

        Assert.Contains("RuntimeGate:Enabled", string.Join(" ", ex.Failures));
    }

    [Theory]
    [InlineData("Hybrid")]
    [InlineData("Offline")]
    public void FlagOn_WithInvalidDeploymentMode_RefusesToStart(string mode)
    {
        Assert.Throws<OptionsValidationException>(() => Resolve(new()
        {
            ["Licensing:SubjectEntitlementEnforcement:Enabled"] = "true",
            ["Licensing:RuntimeGate:Enabled"] = "true",
            ["Licensing:DeploymentMode"] = mode
        }));
    }

    [Theory]
    [InlineData("Dedicated")]
    [InlineData("Cloud")]
    public void FlagOff_ImposesNoRequirement_ForEitherMode_AndForMissingMode(string mode)
    {
        Assert.False(Resolve(new() { ["Licensing:DeploymentMode"] = mode }).Enabled);
        Assert.False(Resolve(new()).Enabled);
    }

    [Theory]
    [InlineData("Cloud", "Cloud")]
    [InlineData("cloud", "Cloud")]
    [InlineData("Dedicated", "Dedicated")]
    public void ExplicitDeploymentMode_WithGate_IsAccepted_ForDedicatedAndCloudIndependently(string configured, string expected)
    {
        var policy = Resolve(new()
        {
            ["Licensing:SubjectEntitlementEnforcement:Enabled"] = "true",
            ["Licensing:RuntimeGate:Enabled"] = "true",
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
