using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// HTTP-level checks for the license-first runtime gate (Issue #396). The gate runs against the
/// real middleware pipeline; without a license the installation is Unlicensed, so normal
/// operations must fail closed while activation/status paths stay reachable.
/// </summary>
public sealed class LicenseRuntimeGateHttpTests : IClassFixture<GateEnabledFaranouApplicationFactory>
{
    private readonly GateEnabledFaranouApplicationFactory factory;

    public LicenseRuntimeGateHttpTests(GateEnabledFaranouApplicationFactory factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task WithoutLicense_StatusEndpointReportsUnlicensedAndStaysReachable()
    {
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/licensing/status");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl.NoStore);
        var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var state = document.RootElement.GetProperty("state").GetString();
        var deploymentMode = document.RootElement.GetProperty("deploymentMode").GetString();
        Assert.Equal("unlicensed", state);
        Assert.Equal("dedicated", deploymentMode);
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("license").ValueKind);
    }

    [Fact]
    public async Task WithoutLicense_NormalApiRequestsFailClosed()
    {
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/session");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("license_required", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Bearer", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutLicense_NormalLoginPageIsClosed()
    {
        var client = factory.CreateBrowser();

        var response = await client.GetAsync("/Account/Login");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("license_required", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProvisioningEnrollmentAntiforgeryStaysReachableWhileUnlicensed()
    {
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/provisioning/enrollment/antiforgery");

        // The endpoint itself stays reachable in the Unlicensed state; its own auth/antiforgery
        // rules are independent of the gate.
        Assert.NotEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }
}

public sealed class GateDisabledLicenseRuntimeGateHttpTests
{
    [Fact]
    public void ConfiguredHost_RejectsDisabledGateEvenWhenEnvironmentIsDevelopment()
    {
        using var factory = new GateDisabledFaranouApplicationFactory();

        var exception = Record.Exception(() => factory.CreateClient());

        Assert.NotNull(exception);
        Assert.Contains(
            "Licensing:RuntimeGate:Enabled must be true; refusing to start without the license gate.",
            exception.ToString(),
            StringComparison.Ordinal);
    }
}

/// <summary>Application factory with the license runtime gate enabled; no license installed.</summary>
public sealed class GateEnabledFaranouApplicationFactory : FaranouApplicationFactory
{
    protected override bool UseActiveLicenseStateFixture => false;

    protected override IDictionary<string, string?> Settings => new Dictionary<string, string?>(base.Settings)
    {
        ["Licensing:RuntimeGate:Enabled"] = "true",
        ["Database:ApplyMigrations"] = "false",
        ["Database:ApplyTradeMigrations"] = "false",
        ["DevelopmentLicenseBypass:EnableTrade"] = "false",
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        // Prove the unlicensed gate remains active even under the ordinary Development config.
        builder.UseEnvironment("Development");
    }
}

/// <summary>Configured-host startup probe: an attempted gate disable must be rejected.</summary>
public sealed class GateDisabledFaranouApplicationFactory : FaranouApplicationFactory
{
    protected override IDictionary<string, string?> Settings => new Dictionary<string, string?>(base.Settings)
    {
        ["Licensing:RuntimeGate:Enabled"] = "false",
        ["Database:ApplyMigrations"] = "false",
        ["Database:ApplyTradeMigrations"] = "false",
        ["DevelopmentLicenseBypass:EnableTrade"] = "false",
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        // Environment selection is not a security boundary; an attempted Development switch must
        // still fail startup when the customer database is configured and the gate is disabled.
        builder.UseEnvironment("Development");
    }
}
