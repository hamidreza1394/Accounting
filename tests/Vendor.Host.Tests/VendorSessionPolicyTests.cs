using System.Net;
using System.Security.Claims;
using Faranou.Vendor.Host.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Verifies the Vendor session idle timeout: 30 minutes without activity expires the session,
/// authenticated activity slides it, elapsed time since sign-in alone never expires an active
/// session, probes do not count as activity, and an expired cookie cannot be replayed.
/// </summary>
public sealed class VendorSessionPolicyTests
{
    [Fact]
    public void ProgramAppliesIdleTimeoutPolicyToApplicationCookie()
    {
        using var factory = new WebApplicationFactory<Program>();
        var cookie = factory.Services
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme);
        var stamp = factory.Services.GetRequiredService<IOptions<SecurityStampValidatorOptions>>().Value;

        Assert.Equal(TimeSpan.FromMinutes(30), cookie.ExpireTimeSpan);
        Assert.True(cookie.SlidingExpiration);
        Assert.Equal("__Host-Faranou.Vendor.Auth", cookie.Cookie.Name);
        Assert.True(cookie.Cookie.HttpOnly);
        Assert.Equal(CookieSecurePolicy.Always, cookie.Cookie.SecurePolicy);
        Assert.Equal(SameSiteMode.Strict, cookie.Cookie.SameSite);
        Assert.Equal(VendorSessionPolicy.SecurityStampValidationInterval, stamp.ValidationInterval);
        Assert.NotNull(stamp.OnRefreshingPrincipal);
    }

    [Fact]
    public async Task SessionSurvivesShortIdleButExpiresAfterThirtyMinutesWithoutActivity()
    {
        await using var host = await SessionHost.StartAsync();
        var session = await host.SignInAsync();

        host.Clock.Advance(TimeSpan.FromMinutes(29));
        Assert.Equal(HttpStatusCode.OK, await host.GetAsync(session, "/activity"));

        var expired = await host.SignInAsync();
        host.Clock.Advance(TimeSpan.FromMinutes(30) + TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, await host.GetAsync(expired, "/activity"));
    }

    [Fact]
    public async Task ContinuousActivityKeepsSessionAliveWellBeyondThirtyMinutesFromSignIn()
    {
        await using var host = await SessionHost.StartAsync();
        var session = await host.SignInAsync();

        // Two hours of work with a request every 10 minutes: elapsed time since sign-in alone
        // must never expire an active session.
        for (var i = 0; i < 12; i++)
        {
            host.Clock.Advance(TimeSpan.FromMinutes(10));
            Assert.Equal(HttpStatusCode.OK, await host.GetAsync(session, "/activity"));
        }
    }

    [Fact]
    public async Task IdleWindowRestartsFromLastActivity()
    {
        await using var host = await SessionHost.StartAsync();
        var session = await host.SignInAsync();

        host.Clock.Advance(TimeSpan.FromMinutes(20));
        Assert.Equal(HttpStatusCode.OK, await host.GetAsync(session, "/activity"));

        // 29 minutes after the last activity (49 after sign-in) the session is still valid.
        host.Clock.Advance(TimeSpan.FromMinutes(29));
        Assert.Equal(HttpStatusCode.OK, await host.GetAsync(session, "/activity"));

        // Then 30+ minutes of inactivity expires it.
        host.Clock.Advance(TimeSpan.FromMinutes(30) + TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, await host.GetAsync(session, "/activity"));
    }

    [Fact]
    public async Task ActivityWithinRenewalThresholdDoesNotShortenIdleWindowBelowTwentyNineMinutes()
    {
        await using var host = await SessionHost.StartAsync();
        var session = await host.SignInAsync();

        // A request inside the renewal threshold does not reissue the cookie, so the idle window
        // is measured from sign-in; it must still be at least 29 minutes after that request.
        host.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(HttpStatusCode.OK, await host.GetAsync(session, "/activity"));
        Assert.Equal(1, session.CookieWrites);

        host.Clock.Advance(TimeSpan.FromMinutes(29));
        Assert.Equal(HttpStatusCode.OK, await host.GetAsync(session, "/activity"));
    }

    [Fact]
    public async Task ProbeDoesNotExtendSession()
    {
        await using var host = await SessionHost.StartAsync();
        var session = await host.SignInAsync();

        host.Clock.Advance(TimeSpan.FromMinutes(20));
        Assert.Equal(HttpStatusCode.OK, await host.GetAsync(session, "/activity", probe: true));
        Assert.Equal(1, session.CookieWrites);

        host.Clock.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, await host.GetAsync(session, "/activity", probe: true));
        Assert.Equal(HttpStatusCode.Unauthorized, await host.GetAsync(session, "/activity"));
    }

    [Fact]
    public async Task ExpiredCookieCannotBeReplayedAfterRenewal()
    {
        await using var host = await SessionHost.StartAsync();
        var session = await host.SignInAsync();
        var originalCookie = session.Cookie;

        host.Clock.Advance(TimeSpan.FromMinutes(20));
        Assert.Equal(HttpStatusCode.OK, await host.GetAsync(session, "/activity"));
        Assert.NotEqual(originalCookie, session.Cookie);

        host.Clock.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));
        var replay = new SessionCookie { Cookie = originalCookie };
        Assert.Equal(HttpStatusCode.Unauthorized, await host.GetAsync(replay, "/activity"));

        // The renewed cookie remains valid (only 10 minutes idle).
        Assert.Equal(HttpStatusCode.OK, await host.GetAsync(session, "/activity"));
    }

    [Fact]
    public async Task SignedOutCookieIsCleared()
    {
        await using var host = await SessionHost.StartAsync();
        var session = await host.SignInAsync();

        Assert.Equal(HttpStatusCode.OK, await host.PostAsync(session, "/signout"));
        Assert.Null(session.Cookie);
        Assert.Equal(HttpStatusCode.Unauthorized, await host.GetAsync(session, "/activity"));
    }

    [Fact]
    public async Task StampRefreshPreservesVerifiedAuthenticationMethods()
    {
        var options = new SecurityStampValidatorOptions();
        VendorSessionPolicy.ConfigureSecurityStampValidator(options);

        var current = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "u1"), new Claim("amr", "otp"), new Claim("amr", "pwd")],
            IdentityConstants.ApplicationScheme));
        var refreshed = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "u1"), new Claim("amr", "pwd")],
            IdentityConstants.ApplicationScheme));

        await options.OnRefreshingPrincipal!(new SecurityStampRefreshingPrincipalContext
        {
            CurrentPrincipal = current,
            NewPrincipal = refreshed
        });

        Assert.Equal(["pwd", "otp"], refreshed.FindAll("amr").Select(claim => claim.Value));
    }

    private sealed class SessionCookie
    {
        public string? Cookie { get; set; }

        public int CookieWrites { get; set; }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now = _now.Add(by);
    }

    private sealed class SessionHost : IAsyncDisposable
    {
        private const string CookieName = "__Host-Test.Auth";

        private readonly WebApplication _app;
        private readonly HttpClient _client;

        private SessionHost(WebApplication app, ManualTimeProvider clock)
        {
            _app = app;
            Clock = clock;
            _client = app.GetTestClient();
            _client.BaseAddress = new Uri("https://localhost");
        }

        public ManualTimeProvider Clock { get; }

        public static async Task<SessionHost> StartAsync()
        {
            var clock = new ManualTimeProvider();
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<TimeProvider>(clock);
            builder.Services
                .AddAuthentication(IdentityConstants.ApplicationScheme)
                .AddCookie(IdentityConstants.ApplicationScheme, options =>
                {
                    options.Cookie.Name = CookieName;
                    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                    options.Events.OnRedirectToLogin = context =>
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        return Task.CompletedTask;
                    };
                    VendorSessionPolicy.ConfigureApplicationCookie(options);
                });
            builder.Services.AddAuthorization();

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapPost("/signin", async (HttpContext context) =>
            {
                var identity = new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, "vendor-admin"), new Claim("amr", "otp")],
                    IdentityConstants.ApplicationScheme);
                await context.SignInAsync(IdentityConstants.ApplicationScheme, new ClaimsPrincipal(identity));
                return Results.Ok();
            });
            app.MapPost("/signout", async (HttpContext context) =>
            {
                await context.SignOutAsync(IdentityConstants.ApplicationScheme);
                return Results.Ok();
            }).RequireAuthorization();
            app.MapGet("/activity", () => Results.Ok()).RequireAuthorization();

            await app.StartAsync(TestContext.Current.CancellationToken);
            return new SessionHost(app, clock);
        }

        public async Task<SessionCookie> SignInAsync()
        {
            var session = new SessionCookie();
            Assert.Equal(HttpStatusCode.OK, await SendAsync(session, HttpMethod.Post, "/signin", probe: false));
            Assert.NotNull(session.Cookie);
            session.CookieWrites = 1;
            return session;
        }

        public Task<HttpStatusCode> GetAsync(SessionCookie session, string path, bool probe = false) =>
            SendAsync(session, HttpMethod.Get, path, probe);

        public Task<HttpStatusCode> PostAsync(SessionCookie session, string path) =>
            SendAsync(session, HttpMethod.Post, path, probe: false);

        private async Task<HttpStatusCode> SendAsync(SessionCookie session, HttpMethod method, string path, bool probe)
        {
            using var request = new HttpRequestMessage(method, path);
            if (session.Cookie is not null)
            {
                request.Headers.Add("Cookie", $"{CookieName}={session.Cookie}");
            }

            if (probe)
            {
                request.Headers.Add(VendorSessionPolicy.ProbeHeaderName, "1");
            }

            using var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
            if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
            {
                foreach (var header in setCookies)
                {
                    if (!header.StartsWith(CookieName + "=", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var value = header[(CookieName.Length + 1)..].Split(';', 2)[0];
                    session.Cookie = value.Length == 0 ? null : value;
                    session.CookieWrites++;
                }
            }

            return response.StatusCode;
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _app.DisposeAsync();
        }
    }
}
