using System.Net;
using System.Text.Json;
using Faranou.Vendor.Host.Schema;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// The real host pipeline: proves <c>Program</c> mounts the schema guard in front of data APIs (and only there),
/// using a stub schema service so no SQL Server is needed.
/// </summary>
public sealed class VendorSchemaGuardHostWiringTests
{
    [Theory]
    [InlineData(VendorSchemaState.UpdateRequired, "schema_update_required")]
    [InlineData(VendorSchemaState.Unsafe, "schema_state_unsafe")]
    [InlineData(VendorSchemaState.ReviewRequired, "schema_review_required")]
    public async Task DataApi_IsBlockedWith503WhileTheSchemaIsNotCurrent(VendorSchemaState state, string code)
    {
        await using var factory = FactoryWith(VendorSchemaUpdateMode.Confirm, state);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/vendor/customers", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString(), StringComparison.Ordinal);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(code, body.RootElement.GetProperty("errorCode").GetString());
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/administrators/security")]
    public async Task NonApiRoutes_AreNeverBlockedByTheGuard(string path)
    {
        await using var factory = FactoryWith(VendorSchemaUpdateMode.Confirm, VendorSchemaState.Unsafe);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        // Liveness and the SPA shell answer normally even while the schema is not current.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/system/schema")]
    [InlineData("/api/auth/session")]
    public async Task ExemptApiPaths_ReachTheirOwnHandlersInsteadOfTheGuard(string path)
    {
        await using var factory = FactoryWith(VendorSchemaUpdateMode.Confirm, VendorSchemaState.UpdateRequired);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        // The guard would answer 503 with a schema_* code; these paths must be answered by their own handler
        // (here: unauthenticated).
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("schema_update_required", body, StringComparison.Ordinal);
        Assert.NotEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/auth/password")]
    [InlineData("/api/auth/totp/verify")]
    [InlineData("/api/auth/passkey/sign-in")]
    [InlineData("/api/auth/recovery-code/verify")]
    [InlineData("/api/auth/recovery/email-otp/complete")]
    [InlineData("/api/auth/authenticators")]
    public async Task AutoMode_BlocksSignInUntilTheSchemaIsCurrent(string path)
    {
        await using var factory = FactoryWith(VendorSchemaUpdateMode.Auto, VendorSchemaState.UpdateRequired);
        using var client = factory.CreateClient();

        using var response = await client.PostAsync(path, content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("schema_update_required", body.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task AutoMode_BlocksSignInWithTransientRetryMetadata()
    {
        // Auto migration in flight with no recorded failure: the stable code stays
        // schema_update_required, but the response carries the in-progress retryability and
        // Retry-After — the migration can finish on its own and clear the guard.
        await using var factory = FactoryWith(VendorSchemaUpdateMode.Auto, VendorSchemaState.UpdateRequired);
        using var client = factory.CreateClient();

        using var response = await client.PostAsync("/api/auth/password", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("Retry-After", out var retryAfter),
            "An Auto-mode in-flight migration must carry Retry-After: 30.");
        Assert.Contains("30", retryAfter, StringComparer.Ordinal);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("schema_update_required", body.RootElement.GetProperty("errorCode").GetString());
        Assert.True(body.RootElement.GetProperty("isRetryable").GetBoolean());
    }

    [Fact]
    public async Task ConfirmMode_BlockedResponseStaysNonRetryable()
    {
        // Confirm-mode never carries the in-progress retry metadata: an operator must act.
        await using var factory = FactoryWith(VendorSchemaUpdateMode.Confirm, VendorSchemaState.UpdateRequired);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/vendor/customers", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.False(response.Headers.TryGetValues("Retry-After", out _),
            "Confirm-mode must never carry Retry-After.");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("schema_update_required", body.RootElement.GetProperty("errorCode").GetString());
        Assert.False(body.RootElement.GetProperty("isRetryable").GetBoolean());
    }

    [Theory]
    [InlineData("/api/auth/antiforgery")]
    [InlineData("/api/auth/me")]
    [InlineData("/api/system/schema")]
    public async Task AutoMode_KeepsStatusAndSessionReadsOpen(string path)
    {
        await using var factory = FactoryWith(VendorSchemaUpdateMode.Auto, VendorSchemaState.UpdateRequired);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.NotEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Theory]
    [InlineData("GET", "/api/auth/sessions")]
    [InlineData("POST", "/api/auth/sessions/revoke-others")]
    [InlineData("POST", "/api/auth/logout")]
    public async Task AutoMode_NeverPreventsAnAdministratorFromRevokingSessionsOrLeaving(string method, string path)
    {
        // A pending migration that needs manual review can keep this state for a long time; a suspicious
        // session must stay revocable meanwhile.
        await using var factory = FactoryWith(VendorSchemaUpdateMode.Auto, VendorSchemaState.ReviewRequired);
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.NotEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task ConfirmMode_KeepsSignInOpenSoAnAdministratorCanConfirm()
    {
        await using var factory = FactoryWith(VendorSchemaUpdateMode.Confirm, VendorSchemaState.UpdateRequired);
        using var client = factory.CreateClient();

        using var response = await client.PostAsync("/api/auth/password", content: null, TestContext.Current.CancellationToken);

        Assert.NotEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task OffMode_NeverBlocks()
    {
        await using var factory = FactoryWith(VendorSchemaUpdateMode.Off, VendorSchemaState.Unsafe);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/vendor/customers", TestContext.Current.CancellationToken);

        Assert.NotEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    private static WebApplicationFactory<Program> FactoryWith(VendorSchemaUpdateMode mode, VendorSchemaState state) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
            webHost.ConfigureTestServices(services =>
            {
                // Do not run real background startup workers (especially schema migrations) in wiring tests.
                services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();
                services.RemoveAll<VendorSchemaUpdateOptions>();
                services.AddSingleton(new VendorSchemaUpdateOptions(mode));
                services.RemoveAll<VendorSchemaService>();
                services.AddSingleton<VendorSchemaService>(provider => new StubSchemaService(
                    provider.GetRequiredService<IServiceScopeFactory>(),
                    provider.GetRequiredService<VendorSchemaUpdateOptions>(),
                    state));
            }));

    private sealed class StubSchemaService(
        IServiceScopeFactory scopeFactory,
        VendorSchemaUpdateOptions options,
        VendorSchemaState state)
        : VendorSchemaService(
            scopeFactory,
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
            options,
            TimeProvider.System,
            NullLogger<VendorSchemaService>.Instance)
    {
        protected internal override Task<VendorSchemaStatus> ReadStatusAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new VendorSchemaStatus(state, state == VendorSchemaState.UpToDate ? [] : ["20261201064250_VendorCustomerSetupWizard"], 1));
    }
}
