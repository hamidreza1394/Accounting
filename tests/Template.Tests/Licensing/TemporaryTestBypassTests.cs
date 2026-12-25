using Infrastructure.Licensing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests.Licensing;

public sealed class TemporaryTestBypassTests
{
    private static LicenseRuntimeGateOptions Resolve(bool isDevelopment, string? bypass)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Licensing:RuntimeGate:Enabled"] = "true",
            ["Licensing:RuntimeGate:DevelopmentTestBypass"] = bypass
        }).Build();
        var services = new ServiceCollection();
        services.AddLicenseRuntimeGate(configuration, isDevelopment);
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<LicenseRuntimeGateOptions>>().Value;
    }

    [Fact]
    public void BypassIsOffByDefault() => Assert.False(Resolve(isDevelopment: true, bypass: null).DevelopmentTestBypass);

    [Fact]
    public void BypassIsAcceptedInDevelopment() => Assert.True(Resolve(isDevelopment: true, bypass: "true").DevelopmentTestBypass);

    [Fact]
    public void BypassIsRejectedOutsideDevelopment() =>
        Assert.Throws<OptionsValidationException>(() => Resolve(isDevelopment: false, bypass: "true"));
}
