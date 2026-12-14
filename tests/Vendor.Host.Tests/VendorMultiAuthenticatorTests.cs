using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Faranou.Vendor.Host.Authentication;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

public sealed partial class VendorMultiAuthenticatorTests
{
    [Fact]
    public void Rfc6238VerificationAcceptsValidCodeAndBlocksReplayInSameOrEarlierTimeStep()
    {
        var secret = VendorTotpAuthenticatorService.EncodeBase32([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20]);
        var t0 = new DateTimeOffset(2026, 12, 2, 12, 0, 10, TimeSpan.Zero);
        var code = VendorTotpAuthenticatorService.GenerateCodeForStep(secret, t0);

        Assert.True(VendorTotpAuthenticatorService.TryVerifyTotpCode(secret, code, t0, lastVerifiedTimeStep: null, out var step1));
        Assert.True(step1 > 0);

        // Replaying the exact same code at the same step (or within skew <= step1) must be rejected.
        Assert.False(VendorTotpAuthenticatorService.TryVerifyTotpCode(secret, code, t0.AddSeconds(5), lastVerifiedTimeStep: step1, out _));

        // ... and it is classified as a replay, so the sign-in endpoint does not count it towards
        // lockout, while a code that never matched stays a plain wrong code.
        Assert.True(VendorTotpAuthenticatorService.IsReplayedTotpCode(secret, code, t0.AddSeconds(5), step1));
        Assert.False(VendorTotpAuthenticatorService.IsReplayedTotpCode(secret, "000000", t0.AddSeconds(5), step1));
        Assert.False(VendorTotpAuthenticatorService.IsReplayedTotpCode(secret, code, t0, lastVerifiedTimeStep: null));

        // Advancing into the next 30-second step accepts the next code.
        var t1 = t0.AddSeconds(30);
        var nextCode = VendorTotpAuthenticatorService.GenerateCodeForStep(secret, t1);
        Assert.True(VendorTotpAuthenticatorService.TryVerifyTotpCode(secret, nextCode, t1, lastVerifiedTimeStep: step1, out var step2));
        Assert.Equal(step1 + 1, step2);
    }

    [Fact]
    public void NormalizeOtpCodeAcceptsPersianArabicAndFormattedDigitsAndRejectsInvalidInput()
    {
        Assert.Equal("123456", VendorTotpAuthenticatorService.NormalizeOtpCode("۱۲۳-۴۵۶"));
        Assert.Equal("987654", VendorTotpAuthenticatorService.NormalizeOtpCode("٩٨٧ ٦٥٤"));
        Assert.Null(VendorTotpAuthenticatorService.NormalizeOtpCode("12345"));
        Assert.Null(VendorTotpAuthenticatorService.NormalizeOtpCode("1234567"));
        Assert.Null(VendorTotpAuthenticatorService.NormalizeOtpCode("12AB56"));
    }

    [Fact]
    public async Task MultiAuthenticatorLifecycleMigratesLegacyKeySupportsIndependentPhonesAndBlocksLastFactorDeletion()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var configuredConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_ConnectionStrings__VendorDb");
        if (string.IsNullOrWhiteSpace(configuredConnection))
        {
            return;
        }

        // Unique per run: two concurrent test processes sharing one SQL Server must never
        // drop or single-user each other's database.
        var databaseName = $"FaranouVendorMultiAuthTests_{Guid.NewGuid():N}";
        var dbConnection = new SqlConnectionStringBuilder(configuredConnection)
        {
            InitialCatalog = databaseName
        }.ConnectionString;
        await CreateDatabaseAsync(configuredConnection, databaseName, cancellationToken);

        // The run-owned database must be dropped even when client/scopes/factory setup fails.
        try
        {
            var clock = new AdjustableClock(DateTimeOffset.UtcNow);
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:VendorDb"] = dbConnection,
                        ["SchemaUpdate:Mode"] = "Off"
                    });
                });
                builder.ConfigureTestServices(services =>
                {
                    services.AddSingleton<TimeProvider>(clock);
                    services.AddSingleton<IStartupFilter, TestClientIpStartupFilter>();
                });
            });

            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                HandleCookies = false
            });

            await using var setupScope = factory.Services.CreateAsyncScope();
            var db = setupScope.ServiceProvider.GetRequiredService<VendorDbContext>();
            try
            {
                await db.Database.MigrateAsync(cancellationToken);
                var users = setupScope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
                var user = new VendorAdminUser
                {
                    UserName = "multi.admin",
                    Email = "multi.admin@faranou.example",
                    // Deliberately unconfirmed (matching CLI-bootstrapped owners) to prove second-factor
                    // discovery continues to work after legacy AuthenticatorKey removal.
                    EmailConfirmed = false,
                    IsEnabled = true,
                    MustChangePassword = false,
                    CreatedAtUtc = clock.GetUtcNow()
                };
                Assert.True((await users.CreateAsync(user, "Secure-Vendor#2026")).Succeeded);
                Assert.True((await users.ResetAuthenticatorKeyAsync(user)).Succeeded);
                var legacySecret = (await users.GetAuthenticatorKeyAsync(user))!;
                Assert.True((await users.SetTwoFactorEnabledAsync(user, true)).Succeeded);

                // 1. Sign in with legacy AuthenticatorKey -> transparently migrates into Data-Protected VendorTotpAuthenticators
                _ = await SignInWithTotpAsync(client, user.UserName!, "Secure-Vendor#2026",
                    VendorTotpAuthenticatorService.GenerateCodeForStep(legacySecret, clock.GetUtcNow()), cancellationToken, "192.0.2.21");

                // Advance 35s and sign in a second time after legacy AuthenticatorKey removal (with EmailConfirmed == false!)
                clock.Advance(TimeSpan.FromSeconds(35));
                var authCookie = await SignInWithTotpAsync(client, user.UserName!, "Secure-Vendor#2026",
                    VendorTotpAuthenticatorService.GenerateCodeForStep(legacySecret, clock.GetUtcNow()), cancellationToken, "192.0.2.22");

                // Plaintext legacy token in VendorAdminUserTokens is gone; ProtectedSecret is encrypted
                await using (var verifyScope = factory.Services.CreateAsyncScope())
                {
                    var verifyDb = verifyScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                    var rawToken = await verifyDb.UserTokens.FirstOrDefaultAsync(
                        t => t.UserId == user.Id && t.Name == "AuthenticatorKey", cancellationToken);
                    Assert.Null(rawToken);

                    var storedRow = await verifyDb.TotpAuthenticators.SingleAsync(a => a.UserId == user.Id, cancellationToken);
                    Assert.Equal(VendorTotpAuthenticatorService.DefaultLegacyDeviceName, storedRow.DeviceName);
                    Assert.NotEqual(legacySecret, storedRow.ProtectedSecret);
                    Assert.DoesNotContain(legacySecret, storedRow.ProtectedSecret, StringComparison.OrdinalIgnoreCase);
                }

                // 2. Attempting to delete the ONLY active authenticator must fail with 409 last_factor
                var listDoc1 = await GetJsonAsync(client, "/api/auth/authenticators", authCookie, cancellationToken);
                var primaryId = listDoc1.RootElement.GetProperty("devices")[0].GetProperty("id").GetGuid();
                using (var blockedDelete = await SendMutatingAsync(
                    client, HttpMethod.Delete, $"/api/auth/authenticators/{primaryId}", null, authCookie, cancellationToken))
                {
                    Assert.Equal(HttpStatusCode.Conflict, blockedDelete.StatusCode);
                    using var errDoc = JsonDocument.Parse(await blockedDelete.Content.ReadAsStringAsync(cancellationToken));
                    Assert.Equal("last_factor", errDoc.RootElement.GetProperty("error").GetString());
                }

                // 3. Enroll a second independent phone ("گوشی پشتیبان")
                string secondSecret;
                Guid pendingId;
                using (var setupRes = await SendMutatingAsync(
                    client, HttpMethod.Post, "/api/auth/authenticators/setup", new { deviceName = "گوشی پشتیبان" }, authCookie, cancellationToken))
                {
                    Assert.Equal(HttpStatusCode.OK, setupRes.StatusCode);
                    Assert.Contains("no-store", setupRes.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                    using var setupDoc = JsonDocument.Parse(await setupRes.Content.ReadAsStringAsync(cancellationToken));
                    pendingId = setupDoc.RootElement.GetProperty("pendingId").GetGuid();
                    secondSecret = setupDoc.RootElement.GetProperty("sharedKey").GetString()!;
                    Assert.False(string.IsNullOrWhiteSpace(secondSecret));
                    Assert.NotEqual(legacySecret, secondSecret);
                }

                var secondCode = VendorTotpAuthenticatorService.GenerateCodeForStep(secondSecret, clock.GetUtcNow());
                using (var confirmRes = await SendMutatingAsync(
                    client, HttpMethod.Post, "/api/auth/authenticators/confirm", new { pendingId, code = secondCode }, authCookie, cancellationToken))
                {
                    Assert.Equal(HttpStatusCode.OK, confirmRes.StatusCode);
                    authCookie = LastCookieOrExisting(confirmRes, "__Host-Faranou.Vendor.Auth=", authCookie);
                }

                // 4. Delete the first phone ("Authenticator اصلی") -> succeeds without breaking the second phone!
                using (var removePrimary = await SendMutatingAsync(
                    client, HttpMethod.Delete, $"/api/auth/authenticators/{primaryId}", null, authCookie, cancellationToken))
                {
                    Assert.Equal(HttpStatusCode.OK, removePrimary.StatusCode);
                    authCookie = LastCookieOrExisting(removePrimary, "__Host-Faranou.Vendor.Auth=", authCookie);
                }

                // 5. Advance clock 30s -> old phone's code is rejected (401), second phone's code signs in cleanly (200)!
                clock.Advance(TimeSpan.FromSeconds(35));
                var oldPhoneCode = VendorTotpAuthenticatorService.GenerateCodeForStep(legacySecret, clock.GetUtcNow());
                await AssertTotpRejectedAsync(client, user.UserName!, "Secure-Vendor#2026", oldPhoneCode, cancellationToken, "192.0.2.23");

                var validSecondPhoneCode = VendorTotpAuthenticatorService.GenerateCodeForStep(secondSecret, clock.GetUtcNow());
                var freshSession = await SignInWithTotpAsync(client, user.UserName!, "Secure-Vendor#2026", validSecondPhoneCode, cancellationToken, "192.0.2.24");
                Assert.False(string.IsNullOrWhiteSpace(freshSession));
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
        }
        finally
        {
            await DropDatabaseAsync(configuredConnection, databaseName, CancellationToken.None);
        }
    }

    private static async Task<string> SignInWithTotpAsync(
        HttpClient client,
        string userName,
        string password,
        string totpCode,
        CancellationToken cancellationToken,
        string clientIp = "192.0.2.20")
    {
        var (csrf1, afCookie1) = await GetAntiforgeryAsync(client, null, cancellationToken);
        using var pwReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/password")
        {
            Content = JsonContent.Create(new { userName, password })
        };
        pwReq.Headers.Add("X-CSRF-TOKEN", csrf1);
        pwReq.Headers.Add("X-Test-Client-Ip", clientIp);
        pwReq.Headers.TryAddWithoutValidation("Cookie", afCookie1);
        using var pwRes = await client.SendAsync(pwReq, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, pwRes.StatusCode);
        var twoFactorCookie = LastCookieOrExisting(pwRes, "__Host-Faranou.Vendor.TwoFactor=", string.Empty);

        var (csrf2, afCookie2) = await GetAntiforgeryAsync(client, $"{afCookie1}; {twoFactorCookie}", cancellationToken);
        using var totpReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/totp/verify")
        {
            Content = JsonContent.Create(new { code = totpCode })
        };
        totpReq.Headers.Add("X-CSRF-TOKEN", csrf2);
        totpReq.Headers.Add("X-Test-Client-Ip", clientIp);
        totpReq.Headers.TryAddWithoutValidation("Cookie", $"{afCookie2}; {twoFactorCookie}");
        using var totpRes = await client.SendAsync(totpReq, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, totpRes.StatusCode);
        return LastCookieOrExisting(totpRes, "__Host-Faranou.Vendor.Auth=", string.Empty);
    }

    private static async Task AssertTotpRejectedAsync(
        HttpClient client,
        string userName,
        string password,
        string totpCode,
        CancellationToken cancellationToken,
        string clientIp = "192.0.2.29")
    {
        using var totpRes = await PostTotpAsync(client, userName, password, totpCode, cancellationToken, clientIp);
        Assert.Equal(HttpStatusCode.Unauthorized, totpRes.StatusCode);
    }

    /// <summary>Signs in with the password and returns the raw answer of the second-factor step.</summary>
    private static async Task<HttpResponseMessage> PostTotpAsync(
        HttpClient client,
        string userName,
        string password,
        string totpCode,
        CancellationToken cancellationToken,
        string clientIp)
    {
        var (csrf1, afCookie1) = await GetAntiforgeryAsync(client, null, cancellationToken);
        using var pwReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/password")
        {
            Content = JsonContent.Create(new { userName, password })
        };
        pwReq.Headers.Add("X-CSRF-TOKEN", csrf1);
        pwReq.Headers.Add("X-Test-Client-Ip", clientIp);
        pwReq.Headers.TryAddWithoutValidation("Cookie", afCookie1);
        using var pwRes = await client.SendAsync(pwReq, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, pwRes.StatusCode);
        var twoFactorCookie = LastCookieOrExisting(pwRes, "__Host-Faranou.Vendor.TwoFactor=", string.Empty);

        var (csrf2, afCookie2) = await GetAntiforgeryAsync(client, $"{afCookie1}; {twoFactorCookie}", cancellationToken);
        var totpReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/totp/verify")
        {
            Content = JsonContent.Create(new { code = totpCode })
        };
        totpReq.Headers.Add("X-CSRF-TOKEN", csrf2);
        totpReq.Headers.Add("X-Test-Client-Ip", clientIp);
        totpReq.Headers.TryAddWithoutValidation("Cookie", $"{afCookie2}; {twoFactorCookie}");
        return await client.SendAsync(totpReq, cancellationToken);
    }

    private static async Task<JsonDocument> GetJsonAsync(
        HttpClient client,
        string uri,
        string authCookie,
        CancellationToken cancellationToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        req.Headers.TryAddWithoutValidation("Cookie", authCookie);
        using var res = await client.SendAsync(req, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return JsonDocument.Parse(await res.Content.ReadAsStringAsync(cancellationToken));
    }

    private static async Task<HttpResponseMessage> SendMutatingAsync(
        HttpClient client,
        HttpMethod method,
        string uri,
        object? payload,
        string authCookie,
        CancellationToken cancellationToken)
    {
        var (csrf, afCookie) = await GetAntiforgeryAsync(client, authCookie, cancellationToken);
        var req = new HttpRequestMessage(method, uri);
        if (payload is not null)
        {
            req.Content = JsonContent.Create(payload);
        }

        req.Headers.Add("X-CSRF-TOKEN", csrf);
        req.Headers.TryAddWithoutValidation("Cookie", $"{afCookie}; {authCookie}");
        return await client.SendAsync(req, cancellationToken);
    }

    private static async Task<(string Token, string Cookie)> GetAntiforgeryAsync(
        HttpClient client,
        string? cookieHeader,
        CancellationToken cancellationToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/auth/antiforgery");
        if (!string.IsNullOrWhiteSpace(cookieHeader))
        {
            req.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
        }

        using var res = await client.SendAsync(req, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(cancellationToken));
        var token = doc.RootElement.GetProperty("requestToken").GetString()!;
        var afCookie = res.Headers.TryGetValues("Set-Cookie", out var setCookies)
            ? setCookies.Select(v => v.Split(';', 2)[0])
                .LastOrDefault(v => v.StartsWith("__Host-Faranou.Vendor.AntiForgery=", StringComparison.Ordinal))
            : null;
        afCookie ??= cookieHeader?.Split(';', StringSplitOptions.TrimEntries)
            .FirstOrDefault(v => v.StartsWith("__Host-Faranou.Vendor.AntiForgery=", StringComparison.Ordinal)) ?? string.Empty;
        return (token, afCookie);
    }

    private static string LastCookieOrExisting(HttpResponseMessage response, string prefix, string fallback)
    {
        if (response.Headers.TryGetValues("Set-Cookie", out var values))
        {
            var matched = values
                .Select(v => v.Split(';', 2)[0])
                .LastOrDefault(v => v.StartsWith(prefix, StringComparison.Ordinal));
            if (!string.IsNullOrWhiteSpace(matched))
            {
                return matched;
            }
        }

        return fallback;
    }

    /// <summary>Creates this run's uniquely named database; never drops or alters an existing one.</summary>
    private static async Task CreateDatabaseAsync(string baseConn, string dbName, CancellationToken ct)
    {
        var master = new SqlConnectionStringBuilder(baseConn) { InitialCatalog = "master" }.ConnectionString;
        await using var conn = new SqlConnection(master);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"CREATE DATABASE [{dbName}];";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Removes only the database this run created itself.</summary>
    private static async Task DropDatabaseAsync(string baseConn, string dbName, CancellationToken ct)
    {
        var master = new SqlConnectionStringBuilder(baseConn) { InitialCatalog = "master" }.ConnectionString;
        await using var conn = new SqlConnection(master);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            IF DB_ID(N'{dbName}') IS NOT NULL
            BEGIN
                ALTER DATABASE [{dbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                DROP DATABASE [{dbName}];
            END;
            """;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private sealed class AdjustableClock(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _now = initialUtc;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class TestClientIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                app.Use((context, continuation) =>
                {
                    if (context.Request.Headers.TryGetValue("X-Test-Client-Ip", out var ipHeader) &&
                        IPAddress.TryParse(ipHeader.ToString(), out var parsed))
                    {
                        context.Connection.RemoteIpAddress = parsed;
                    }

                    return continuation();
                });
                next(app);
            };
    }
}
