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

    /// <summary>
    /// D-142 routing contract (independent of the FirstActivation switch): a browser navigating an
    /// unlicensed installation is never stranded on the raw JSON denial and never asked to sign in
    /// first — it is redirected to the activation page, which is reachable without credentials and
    /// degrades to the Infrastructure import screen when the anonymous surface is off.
    /// </summary>
    [Fact]
    public async Task WithoutLicense_BrowserNavigationIsSentToTheActivationPage()
    {
        var client = factory.CreateBrowser();

        var request = new HttpRequestMessage(HttpMethod.Get, "/Account/Login");
        request.Headers.Accept.ParseAdd("text/html");
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/licensing/activation", response.Headers.Location!.OriginalString);
        Assert.True(response.Headers.CacheControl.NoStore);
        Assert.NotEqual(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/licensing/activation")).StatusCode);
    }

    /// <summary>
    /// The gate admits exactly one pre-license sign-in surface and nothing broader: the sign-in page
    /// with an explicit recovery destination. The bare page, every other destination and every other
    /// path stay fail-closed, so the activation-to-login path cannot be widened into a public login.
    /// </summary>
    [Theory]
    [InlineData("/Account/Login", false)]
    [InlineData("/Account/Login?ReturnUrl=%2Fapp%2F", false)]
    [InlineData("/Account/Login?ReturnUrl=https%3A%2F%2Fevil.invalid", false)]
    [InlineData("/Account/Login?ReturnUrl=%2Flicensing%2Factivation", true)]
    [InlineData("/Account/Login?ReturnUrl=%2Flicensing%2Foperational-commands", true)]
    public async Task OnlyTheExplicitOperatorRecoverySignInIsAdmittedWhileUnlicensed(string path, bool admitted)
    {
        var client = factory.CreateBrowser();

        var response = await client.GetAsync(path);

        if (admitted)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return;
        }

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("license_required", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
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

/// <summary>
/// A customer host must refuse to start when the license runtime gate is configured off. The rule is a
/// property of the host, not of the environment: an explicit <c>false</c> is rejected identically in
/// Development, Testing and Production, because Environment selection is not a security boundary.
/// </summary>
public sealed class GateDisabledLicenseRuntimeGateHttpTests
{
    private const string ExpectedFailure =
        "Licensing:RuntimeGate:Enabled must be true; refusing to start without the license gate.";

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    [InlineData("Production")]
    public void ConfiguredHost_RejectsExplicitlyDisabledGate_InEveryEnvironment(string environment)
    {
        using var factory = new GateDisabledFaranouApplicationFactory(environment);

        var exception = Record.Exception(() => factory.CreateClient());

        Assert.NotNull(exception);
        Assert.Contains(ExpectedFailure, exception.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public void ConfiguredHost_StartsWhenTheGateIsEnabled_InEveryEnvironment(string environment)
    {
        // The mirrored control: the very same host configuration with Enabled=true serves requests,
        // so the failure above is caused by the disabled gate and by nothing else.
        using var factory = new GateEnabledInEnvironmentFactory(environment);

        using var client = factory.CreateClient();
        using var response = client.GetAsync("/api/v1/licensing/status").GetAwaiter().GetResult();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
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
public sealed class GateDisabledFaranouApplicationFactory(string environment = "Development")
    : FaranouApplicationFactory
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
        // Environment selection is not a security boundary; a Development switch must still fail
        // startup when the customer database is configured and the gate is disabled.
        builder.UseEnvironment(environment);
    }
}

/// <summary>The control host: identical settings, gate enabled, serving requests in that environment.</summary>
public sealed class GateEnabledInEnvironmentFactory(string environment) : FaranouApplicationFactory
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
        builder.UseEnvironment(environment);
    }
}
