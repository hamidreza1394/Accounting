using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Threading;
using System.Threading.Tasks;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Server.Api;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// Endpoint wiring of POST /licensing/offline-revocation on a local test host (the production route table is
/// not touched): authorization, anti-forgery and the error-code to status mapping. The applier is a counting
/// stand-in here because its behaviour is covered by the SQL Server tests; these tests prove that no
/// unauthorized or forged request ever reaches it.
/// </summary>
public sealed class CustomerOfflineRevocationEndpointTests
{
    private const string KindHeader = "X-Test-Kind";
    private const string AntiforgeryHeader = "X-Test-Antiforgery";

    [Fact]
    public async Task Anonymous_Gets401_UserAccount_Gets403_AndApplierIsNeverCalled()
    {
        var applier = new CountingApplier(CustomerOfflineRevocationApplyResult.Applied(1));
        using var server = CreateServer(applier);
        using var client = server.CreateClient();

        using var anonymous = await client.SendAsync(Request(kind: null, antiforgery: true));
        using var user = await client.SendAsync(Request(kind: "User", antiforgery: true));

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, user.StatusCode);
        Assert.Equal(0, applier.Calls);
    }

    [Fact]
    public async Task InfrastructureWithoutAntiforgery_Gets400_AndApplierIsNeverCalled()
    {
        var applier = new CountingApplier(CustomerOfflineRevocationApplyResult.Applied(1));
        using var server = CreateServer(applier);
        using var client = server.CreateClient();

        using var response = await client.SendAsync(Request(kind: "Infrastructure", antiforgery: false));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, applier.Calls);
    }

    [Theory]
    [InlineData("offline_revocation_signature_invalid", 400)]
    [InlineData("offline_revocation_sequence_invalid", 409)]
    [InlineData("offline_revocation_anchor_unavailable", 503)]
    [InlineData("offline_revocation_state_unavailable", 503)]
    public async Task Infrastructure_WithAntiforgery_MapsApplierErrorsToControlledStatus_WithoutLeaks(string code, int status)
    {
        var applier = new CountingApplier(CustomerOfflineRevocationApplyResult.Rejected(code));
        using var server = CreateServer(applier);
        using var client = server.CreateClient();

        using var response = await client.SendAsync(Request(kind: "Infrastructure", antiforgery: true));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Contains(code, body);
        Assert.DoesNotContain("Exception", body);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(1, applier.Calls);
    }

    [Fact]
    public async Task Infrastructure_WithAntiforgery_Success_Returns200()
    {
        var applier = new CountingApplier(CustomerOfflineRevocationApplyResult.Applied(5));
        using var server = CreateServer(applier);
        using var client = server.CreateClient();

        using var response = await client.SendAsync(Request(kind: "Infrastructure", antiforgery: true));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"sequence\":5", await response.Content.ReadAsStringAsync());
    }

    private static HttpRequestMessage Request(string? kind, bool antiforgery)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/licensing/offline-revocation")
        {
            Content = JsonContent.Create(new CustomerOfflineRevocationApplyRequest("{}"))
        };
        if (kind is not null) request.Headers.Add(KindHeader, kind);
        if (antiforgery) request.Headers.Add(AntiforgeryHeader, "ok");
        return request;
    }

    private static TestServer CreateServer(CountingApplier applier) => new(new WebHostBuilder()
        .ConfigureLogging(builder => builder.ClearProviders())
        .ConfigureServices(services =>
        {
            services.AddRouting();
            services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, HeaderAuthHandler>("Test", _ => { });
            services.AddAuthorization();
            services.AddSingleton<IAntiforgery, HeaderAntiforgery>();
            services.AddSingleton<ICustomerOfflineRevocationApplier>(applier);
        })
        .Configure(app =>
        {
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseEndpoints(endpoints => endpoints.MapGroup("/api/v1").MapCustomerOfflineRevocationEndpoints());
        }));

    private sealed class CountingApplier(CustomerOfflineRevocationApplyResult result) : ICustomerOfflineRevocationApplier
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);

        public Task<CustomerOfflineRevocationApplyResult> ApplyAsync(string? envelopeJson, Guid? actorUserId, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(result);
        }

        public Task<CustomerOfflineRevocationApplyResult> ApplyAsync(OfflineRevocationListEnvelope? envelope, Guid? actorUserId, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(result);
        }
    }

    private sealed class HeaderAntiforgery : IAntiforgery
    {
        public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext) => throw new NotSupportedException();
        public AntiforgeryTokenSet GetTokens(HttpContext httpContext) => throw new NotSupportedException();
        public Task<bool> IsRequestValidAsync(HttpContext httpContext) =>
            Task.FromResult(httpContext.Request.Headers[AntiforgeryHeader] == "ok");
        public Task ValidateRequestAsync(HttpContext httpContext) => Task.CompletedTask;
        public void SetCookieTokenAndHeader(HttpContext httpContext) { }
    }

    private sealed class HeaderAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(KindHeader, out var kind))
                return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim("AccountKind", kind.ToString())], "Test");
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), "Test")));
        }
    }
}
