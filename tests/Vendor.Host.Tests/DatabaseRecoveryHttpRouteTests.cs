using System.Net;
using System.Text.Json;
using System.Text;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.DatabaseRecovery;
using Faranou.Vendor.Host.Errors;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

public sealed class DatabaseRecoveryHttpRouteTests
{
    private const string FixedChallenge = "test-fixed-operator-challenge-1026";
    private const string AntiforgeryHeader = "X-CSRF-TOKEN";
    private const string ChallengeHeader = "X-Faranou-Setup-Challenge";
    private const string Canary = "Http-CANARY-Secret-Pw-987654321-DoNotLeak";

    private static readonly HashSet<string> ExpectedTwelveKeys = new(StringComparer.Ordinal)
    {
        "title", "status", "detail", "errorCode", "category", "severity",
        "userMessage", "suggestedAction", "correlationId", "isRetryable", "timestamp", "source"
    };

    [Fact]
    public async Task NonLoopbackHost_IsRefusedOnPreLoginRoutes_WithTwelveKeyNoStore()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

        foreach (var badHost in new[] { "public.example.com", "192.168.10.44" })
        {
            using var antiforgeryRequest = new HttpRequestMessage(HttpMethod.Get, DatabaseRecoveryEndpoints.AntiforgeryPath);
            antiforgeryRequest.Headers.Host = badHost;
            using var antiforgeryResponse = await client.SendAsync(antiforgeryRequest);
            await AssertRefusalAsync(antiforgeryResponse, HttpStatusCode.Forbidden, ErrorCatalog.AccessDenied);

            using var statusRequest = new HttpRequestMessage(HttpMethod.Get, DatabaseRecoveryEndpoints.StatusPath);
            statusRequest.Headers.Host = badHost;
            using var statusResponse = await client.SendAsync(statusRequest);
            await AssertRefusalAsync(statusResponse, HttpStatusCode.Forbidden, ErrorCatalog.AccessDenied);

            using var diagnoseRequest = new HttpRequestMessage(HttpMethod.Post, DatabaseRecoveryEndpoints.DiagnosePath)
            {
                Content = JsonContent("{}")
            };
            diagnoseRequest.Headers.Host = badHost;
            using var diagnoseResponse = await client.SendAsync(diagnoseRequest);
            await AssertRefusalAsync(diagnoseResponse, HttpStatusCode.Forbidden, ErrorCatalog.AccessDenied);
        }

        // Same routes on loopback Host respond normally without touching any database.
        using var localStatus = await client.GetAsync(DatabaseRecoveryEndpoints.StatusPath);
        Assert.Equal(HttpStatusCode.OK, localStatus.StatusCode);
        Assert.Equal("no-store", localStatus.Headers.CacheControl?.ToString());
        using var statusDoc = JsonDocument.Parse(await localStatus.Content.ReadAsStringAsync());
        Assert.Equal(6, statusDoc.RootElement.EnumerateObject().Count());
        Assert.False(statusDoc.RootElement.GetProperty("storeUnreadable").GetBoolean());
        Assert.True(statusDoc.RootElement.GetProperty("revision").GetInt64() >= 0);
        Assert.False(statusDoc.RootElement.GetProperty("hasSavedConnection").GetBoolean());
        Assert.False(statusDoc.RootElement.GetProperty("hasSavedMigrationConnection").GetBoolean());
        Assert.True(statusDoc.RootElement.GetProperty("readable").GetBoolean());
    }

    [Fact]
    public async Task PreLoginPostGuards_RunInOrder_Loopback_Challenge_Origin_ThenCsrf()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

        // 1) Missing challenge -> challenge refusal (even though Origin is missing too).
        using (var step1 = new HttpRequestMessage(HttpMethod.Post, DatabaseRecoveryEndpoints.DiagnosePath) { Content = JsonContent("{}") })
        {
            using var response = await client.SendAsync(step1);
            using var body = await ReadRefusalJsonAsync(response, HttpStatusCode.Forbidden, ErrorCatalog.AccessDenied);
            Assert.Contains("امنیتی بازیابی", body.RootElement.GetProperty("userMessage").GetString());
        }

        // 2) Wrong challenge + wrong Origin -> challenge wins.
        using (var step2 = new HttpRequestMessage(HttpMethod.Post, DatabaseRecoveryEndpoints.DiagnosePath) { Content = JsonContent("{}") })
        {
            step2.Headers.TryAddWithoutValidation(ChallengeHeader, "wrong-challenge-value");
            step2.Headers.TryAddWithoutValidation("Origin", "https://evil.example");
            using var response = await client.SendAsync(step2);
            using var body = await ReadRefusalJsonAsync(response, HttpStatusCode.Forbidden, ErrorCatalog.AccessDenied);
            Assert.Contains("امنیتی بازیابی", body.RootElement.GetProperty("userMessage").GetString());
        }

        // 3) Valid challenge + foreign Origin -> Origin refusal (proves Origin is checked before CSRF).
        using (var step3 = new HttpRequestMessage(HttpMethod.Post, DatabaseRecoveryEndpoints.DiagnosePath) { Content = JsonContent("{}") })
        {
            step3.Headers.TryAddWithoutValidation(ChallengeHeader, FixedChallenge);
            step3.Headers.TryAddWithoutValidation("Origin", "https://evil.example");
            using var response = await client.SendAsync(step3);
            using var body = await ReadRefusalJsonAsync(response, HttpStatusCode.Forbidden, ErrorCatalog.AccessDenied);
            Assert.Contains("Origin", body.RootElement.GetProperty("userMessage").GetString());
        }

        // 4) Valid challenge + exact Origin, NO CSRF -> manual antiforgery refusal in 12-key catalog format (not framework bare 400).
        using (var step4 = new HttpRequestMessage(HttpMethod.Post, DatabaseRecoveryEndpoints.DiagnosePath) { Content = JsonContent("{}") })
        {
            step4.Headers.TryAddWithoutValidation(ChallengeHeader, FixedChallenge);
            step4.Headers.TryAddWithoutValidation("Origin", "https://localhost");
            using var response = await client.SendAsync(step4);
            using var body = await ReadRefusalJsonAsync(response, HttpStatusCode.BadRequest, ErrorCatalog.BadRequest);
            Assert.Contains("ضدجعل", body.RootElement.GetProperty("userMessage").GetString());
        }
    }

    [Fact]
    public async Task DiagnoseWithFullGuards_ConnectionRefused_ReportsFourStagesAndNeverLeaksPassword()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

        var (requestToken, cookiePairs) = await GetTokensAsync(client);
        Assert.False(string.IsNullOrWhiteSpace(requestToken));
        Assert.Contains(cookiePairs, cookie => cookie.StartsWith("__Host-Faranou.Vendor.AntiForgery=", StringComparison.Ordinal));

        using var request = new HttpRequestMessage(HttpMethod.Post, DatabaseRecoveryEndpoints.DiagnosePath)
        {
            Content = JsonContent(JsonSerializer.Serialize(new
            {
                server = "localhost,1",
                database = "FaranouRecoveryProbeDb",
                authMode = "sql",
                userName = "recovery_probe_user",
                password = Canary,
                runtimeUserName = (string?)null
            }))
        };
        request.Headers.TryAddWithoutValidation(ChallengeHeader, FixedChallenge);
        request.Headers.TryAddWithoutValidation(AntiforgeryHeader, requestToken);
        request.Headers.TryAddWithoutValidation("Origin", "https://localhost");
        request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookiePairs));

        using var response = await client.SendAsync(request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"Unexpected status {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Canary, raw, StringComparison.Ordinal);
        Assert.DoesNotContain("User ID", raw, StringComparison.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(raw);
        Assert.False(doc.RootElement.TryGetProperty("schema", out var schemaProp) && schemaProp.ValueKind == JsonValueKind.Object);
        var stages = doc.RootElement.GetProperty("stages");
        Assert.Equal(4, stages.GetArrayLength());

        string[] expectedIds = ["network", "authentication", "database_access", "schema_permissions"];
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(expectedIds[i], stages[i].GetProperty("stage").GetString());
        }

        Assert.Equal("failed", stages[0].GetProperty("status").GetString());
        Assert.StartsWith("database_", stages[0].GetProperty("code").GetString(), StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(stages[0].GetProperty("message").GetString()));
        for (var i = 1; i < 4; i++)
        {
            Assert.Equal("not_reached", stages[i].GetProperty("status").GetString());
        }
    }

    [Fact]
    public async Task MutatingRoutesRequireExplicitConfirmations_AndMutateRateLimitReturns429WithNoStore()
    {
        await using (var confirmFactory = CreateFactory())
        {
            using var client = confirmFactory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false
            });
            var (requestToken, cookiePairs) = await GetTokensAsync(client);

            var saveBody = await PostGuardedAsync(client, DatabaseRecoveryEndpoints.SaveConnectionPath,
                "{\"server\":\"localhost\",\"database\":\"VendorDb\",\"authMode\":\"sql\",\"userName\":\"least_priv_user\",\"password\":\"" + Canary + "\",\"confirmSave\":false}",
                requestToken, cookiePairs);
            Assert.Equal(400, saveBody.StatusCode);

            var prepareBody = await PostGuardedAsync(client, DatabaseRecoveryEndpoints.PrepareMigrationPath,
                "{\"server\":\"localhost\",\"database\":\"VendorDb\",\"useWindowsSetupAuth\":true,\"confirmPrepareMigrationIdentity\":true}",
                requestToken, cookiePairs);
            Assert.Equal(400, prepareBody.StatusCode);
            Assert.Contains("گام ۲", prepareBody.Raw, StringComparison.Ordinal);

            // Third mutate call (limit is exactly 3/min per IP).
            var applyBody = await PostGuardedAsync(client, DatabaseRecoveryEndpoints.ApplyMigrationsPath,
                "{\"confirmApplyMigrations\":true}", requestToken, cookiePairs);
            Assert.Equal(400, applyBody.StatusCode);
            Assert.DoesNotContain(Canary, saveBody.Raw, StringComparison.Ordinal);
        }

        await using (var limitFactory = CreateFactory())
        {
            using var client = limitFactory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false
            });
            // Three mutate calls are permitted through the limiter (403 challenge refusal comes from our guard);
            // the fourth must be 429 and still carry Cache-Control: no-store.
            for (var i = 1; i <= 4; i++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, DatabaseRecoveryEndpoints.SaveConnectionPath)
                {
                    Content = JsonContent("{}")
                };
                request.Headers.TryAddWithoutValidation(ChallengeHeader, FixedChallenge);
                request.Headers.TryAddWithoutValidation("Origin", "https://localhost");
                using var response = await client.SendAsync(request);
                Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
                if (i <= 3)
                {
                    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); // CSRF 400 after challenge+Origin
                }
                else
                {
                    Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
                }
            }
        }
    }

    [Fact]
    public async Task AdminRoutes_AreProtectedByAdministratorsManagePolicy_AndAnonymousIsRejected()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

        var dataSource = factory.Services.GetRequiredService<EndpointDataSource>();
        var policyProvider = factory.Services.GetRequiredService<Microsoft.AspNetCore.Authorization.IAuthorizationPolicyProvider>();
        var adminPaths = new[] { DatabaseRecoveryEndpoints.AdminStatusPath, DatabaseRecoveryEndpoints.AdminApplyPath, DatabaseRecoveryEndpoints.AdminDiagnosePath };
        foreach (var path in adminPaths)
        {
            var endpoints = dataSource.Endpoints
                .OfType<RouteEndpoint>()
                .Where(endpoint => string.Equals(endpoint.RoutePattern.RawText, path, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            Assert.Single(endpoints);
            Assert.Null(endpoints[0].Metadata.GetMetadata<IAllowAnonymous>());
            var authorizeData = endpoints[0].Metadata.GetOrderedMetadata<IAuthorizeData>();
            Assert.NotEmpty(authorizeData);
            var policy = await AuthorizationPolicy.CombineAsync(policyProvider, authorizeData);
            Assert.NotNull(policy);
            Assert.Contains(policy!.Requirements, requirement =>
                requirement is VendorPermissionRequirement permission &&
                permission.Permission == VendorPermissionCatalog.AdministratorsManage);
        }

        using var getAdmin = await client.GetAsync(DatabaseRecoveryEndpoints.AdminStatusPath);
        Assert.True(getAdmin.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
        Assert.Equal("no-store", getAdmin.Headers.CacheControl?.ToString());

        using var postAdmin = await client.PostAsync(DatabaseRecoveryEndpoints.AdminApplyPath, JsonContent("{\"confirmed\":true,\"backupAcknowledged\":true}"));
        Assert.True(postAdmin.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
        Assert.Equal("no-store", postAdmin.Headers.CacheControl?.ToString());

        using var diagAdmin = await client.PostAsync(DatabaseRecoveryEndpoints.AdminDiagnosePath, JsonContent("{}"));
        Assert.True(diagAdmin.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
        Assert.Equal("no-store", diagAdmin.Headers.CacheControl?.ToString());
    }

    private static WebApplicationFactory<Program> CreateFactory()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"faranou-recovery-http-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(webHost =>
            {
                webHost.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        // Explicit (intentionally non-connected) connection string prevents fallback to host secrets.
                        ["ConnectionStrings:VendorDb"] = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder { DataSource = "localhost,1", InitialCatalog = "FaranouRecoveryStartupDb", UserID = "unused", Password = Canary, ConnectTimeout = 1, TrustServerCertificate = true, Pooling = false }.ConnectionString,
                        [DatabaseRecoveryStore.StoreDirectoryConfigKey] = Path.Combine(tempRoot, "store"),
                        ["DataProtection:KeysDirectory"] = Path.Combine(tempRoot, "dp-keys")
                    }));
                webHost.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IHostedService>();
                    services.RemoveAll<VendorDatabaseRecoveryChallenge>();
                    services.AddSingleton(new VendorDatabaseRecoveryChallenge(FixedChallenge));
                    services.AddSingleton<IStartupFilter, LoopbackStartupFilter>();
                });
            });
    }

    private static StringContent JsonContent(string json) =>
        new(json, Encoding.UTF8, "application/json");

    private static async Task<(string Token, List<string> Cookies)> GetTokensAsync(HttpClient client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, DatabaseRecoveryEndpoints.AntiforgeryPath);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var token = doc.RootElement.GetProperty("requestToken").GetString() ?? string.Empty;

        var cookies = new List<string>();
        if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
        {
            foreach (var header in setCookies)
            {
                var firstPart = header.Split(';')[0].Trim();
                if (firstPart.Length > 0)
                {
                    cookies.Add(firstPart);
                }
            }
        }

        return (token, cookies);
    }

    private static async Task<(int StatusCode, string Raw)> PostGuardedAsync(
        HttpClient client,
        string path,
        string json,
        string requestToken,
        List<string> cookiePairs)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent(json) };
        request.Headers.TryAddWithoutValidation(ChallengeHeader, FixedChallenge);
        request.Headers.TryAddWithoutValidation(AntiforgeryHeader, requestToken);
        request.Headers.TryAddWithoutValidation("Origin", "https://localhost");
        request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookiePairs));
        using var response = await client.SendAsync(request);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var raw = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(raw);
        var keys = doc.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        Assert.True(keys.SetEquals(ExpectedTwelveKeys), $"Expected 12-key refusal body, got: {string.Join(",", keys)}");
        return ((int)response.StatusCode, raw);
    }

    private static async Task AssertRefusalAsync(HttpResponseMessage response, HttpStatusCode expected, string expectedCode)
    {
        using var body = await ReadRefusalJsonAsync(response, expected, expectedCode);
        Assert.True(body.RootElement.TryGetProperty("correlationId", out _));
    }

    private static async Task<JsonDocument> ReadRefusalJsonAsync(HttpResponseMessage response, HttpStatusCode expected, string expectedCode)
    {
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Canary, raw, StringComparison.Ordinal);
        var doc = JsonDocument.Parse(raw);
        var keys = doc.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        Assert.True(keys.SetEquals(ExpectedTwelveKeys), $"Expected 12 keys, got {string.Join(",", keys)}");
        Assert.Equal(expectedCode, doc.RootElement.GetProperty("errorCode").GetString());
        Assert.Equal((int)expected, doc.RootElement.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("userMessage").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("suggestedAction").GetString()));
        return doc;
    }

    private sealed class LoopbackStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                app.Use(async (context, nextMiddleware) =>
                {
                    context.Connection.RemoteIpAddress ??= IPAddress.Loopback;
                    context.Connection.LocalIpAddress ??= IPAddress.Loopback;
                    await nextMiddleware(context);
                });
                next(app);
            };
    }
}
