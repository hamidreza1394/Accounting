using System.Net;
using System.Text;
using System.Text.Json;
using Faranou.Vendor.Host.DatabaseRecovery;
using Faranou.Vendor.Host.Errors;
using Faranou.Vendor.Host.Schema;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Thread [GvF9E] server-side tests (no SQL Server needed, zero skips): server independently verifies that
/// Prepare and Apply requests match BOTH the stored snapshot's target (Server + Database) and its Revision
/// before touching SQL, login provisioning or VendorSchemaService.ApplyAsync — so invalid or mismatched
/// snapshot requests execute ZERO DDL and never mutate the protected store.
/// </summary>
public sealed class DatabaseRecoveryTargetBindingTests
{
    private const string FixedChallenge = "target-binding-challenge-1026";
    private const string ChallengeHeader = "X-Faranou-Setup-Challenge";
    private const string AntiforgeryHeader = "X-CSRF-TOKEN";

    private static readonly string[] TwelveKeys =
    [
        "title", "status", "detail", "errorCode", "category", "severity",
        "userMessage", "suggestedAction", "correlationId", "isRetryable", "timestamp", "source"
    ];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private sealed record PostResult(int Status, string Raw, string? ContentType);

    [Fact]
    public async Task Apply_TargetChangedBetweenPrepareAndApply_OrMissingTarget_RejectsWithZeroDdl()
    {
        var root = NewTempDir("apply-target-changed");
        try
        {
            await using var factory = CreateFactory(root);
            using var client = CreateClient(factory);
            var store = factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            await SeedRuntimeAndMigrationAsync(store, "localhost", "BoundDbAlpha");
            var (token, cookies) = await GetTokensAsync(client);

            var currentRev = DatabaseRecoveryStore.GetRevision((await store.LoadAsync(CancellationToken.None))!);
            var beforeBytes = await File.ReadAllBytesAsync(DataFilePath(root));

            // 1) Operator reviewed/prepared on BoundDbAlpha but tries to apply on BoundDbBeta with exact current revision.
            var changedDb = await PostAsync(client, DatabaseRecoveryEndpoints.ApplyMigrationsPath,
                new ApplyMigrationsRequest(true, true, currentRev, "localhost", "BoundDbBeta"),
                token, cookies);
            AssertRefusal(changedDb, HttpStatusCode.BadRequest, ErrorCatalog.ConfigInvalid, "هیچ DDL اجرا نشد");

            // 2) Same database name but different server (127.0.0.1 vs saved localhost) -> server mismatch.
            var changedServer = await PostAsync(client, DatabaseRecoveryEndpoints.ApplyMigrationsPath,
                new ApplyMigrationsRequest(true, true, currentRev, "127.0.0.1", "BoundDbAlpha"),
                token, cookies);
            AssertRefusal(changedServer, HttpStatusCode.BadRequest, ErrorCatalog.ConfigInvalid, "هیچ DDL اجرا نشد");

            // 3) No target fields at all (legacy/browser-manipulated request) -> refused before any DDL.
            var missingTarget = await PostAsync(client, DatabaseRecoveryEndpoints.ApplyMigrationsPath,
                new ApplyMigrationsRequest(true, true, currentRev),
                token, cookies);
            AssertRefusal(missingTarget, HttpStatusCode.BadRequest, ErrorCatalog.ConfigInvalid, "هیچ DDL اجرا نشد");

            Assert.Equal(beforeBytes, await File.ReadAllBytesAsync(DataFilePath(root)));
            Assert.Equal(currentRev, DatabaseRecoveryStore.GetRevision((await store.LoadAsync(CancellationToken.None))!));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Apply_StoreRevisionChangedOrMissingExpectedRevision_RejectsStaleRequestWithZeroDdl()
    {
        var root = NewTempDir("apply-rev-stale");
        try
        {
            await using var factory = CreateFactory(root);
            using var client = CreateClient(factory);
            var store = factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            await SeedRuntimeAndMigrationAsync(store, "localhost", "BoundDbRev");
            var (token, cookies) = await GetTokensAsync(client);

            var originalRev = DatabaseRecoveryStore.GetRevision((await store.LoadAsync(CancellationToken.None))!);

            // 1) Stale expectedRevision above current -> 409.
            var staleFuture = await PostAsync(client, DatabaseRecoveryEndpoints.ApplyMigrationsPath,
                new ApplyMigrationsRequest(true, true, originalRev + 99999, "localhost", "BoundDbRev"),
                token, cookies);
            AssertRefusal(staleFuture, HttpStatusCode.Conflict, ErrorCatalog.ConfigInvalid, "هیچ DDL اجرا نشد");

            // 2) Omitted expectedRevision even with matching target -> 409.
            var missingRev = await PostAsync(client, DatabaseRecoveryEndpoints.ApplyMigrationsPath,
                new { confirmApplyMigrations = true, backupAcknowledged = true, server = "localhost", database = "BoundDbRev" },
                token, cookies);
            AssertRefusal(missingRev, HttpStatusCode.Conflict, ErrorCatalog.ConfigInvalid, "هیچ DDL اجرا نشد");

            // 3) Store revision changes after review (another save on the same target DB keeps Migration and bumps Revision).
            var rtNew = LocalConnection("localhost", "BoundDbRev");
            var newRev = await store.SaveRuntimeConnectionAsync(rtNew, migrationConnection: null, CancellationToken.None);
            Assert.True(newRev > originalRev);
            var afterBumpBytes = await File.ReadAllBytesAsync(DataFilePath(root));

            var staleAfterBump = await PostAsync(client, DatabaseRecoveryEndpoints.ApplyMigrationsPath,
                new ApplyMigrationsRequest(true, true, originalRev, "localhost", "BoundDbRev"),
                token, cookies);
            AssertRefusal(staleAfterBump, HttpStatusCode.Conflict, ErrorCatalog.ConfigInvalid, "هیچ DDL اجرا نشد");

            Assert.Equal(afterBumpBytes, await File.ReadAllBytesAsync(DataFilePath(root)));
            var stillLoaded = (await store.LoadAsync(CancellationToken.None))!;
            Assert.Equal(newRev, DatabaseRecoveryStore.GetRevision(stillLoaded));
            Assert.False(string.IsNullOrWhiteSpace(stillLoaded.MigrationConnection));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Prepare_MissingOrStaleSnapshotRevisionOrMismatchedTarget_RejectsBeforeAnySqlOrDdl()
    {
        var root = NewTempDir("prepare-snapshot-guard");
        try
        {
            await using var factory = CreateFactory(root);
            using var client = CreateClient(factory);
            var store = factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            await store.SaveRuntimeConnectionAsync(LocalConnection("localhost", "PrepTargetDb"), migrationConnection: null, CancellationToken.None);
            var (token, cookies) = await GetTokensAsync(client);
            var rev = DatabaseRecoveryStore.GetRevision((await store.LoadAsync(CancellationToken.None))!);
            var beforeBytes = await File.ReadAllBytesAsync(DataFilePath(root));

            // 1) No expectedRevision -> refused 409 BEFORE EnsureAsync / TryResolveLoginName even with DBA fields provided.
            var noRev = await PostAsync(client, DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(
                    "localhost", "PrepTargetDb", "sa_not_used", "SaPasswordNotUsed!123", false, "NewMigLoginOne", null, true, ExpectedRevision: null),
                token, cookies);
            AssertRefusal(noRev, HttpStatusCode.Conflict, ErrorCatalog.ConfigInvalid, "هیچ تغییر یا DDL در SQL اجرا نشد");

            // 2) Stale expectedRevision -> refused 409 before any SQL.
            var staleRev = await PostAsync(client, DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(
                    "localhost", "PrepTargetDb", "sa_not_used", "SaPasswordNotUsed!123", false, "NewMigLoginOne", null, true, ExpectedRevision: rev + 777),
                token, cookies);
            AssertRefusal(staleRev, HttpStatusCode.Conflict, ErrorCatalog.ConfigInvalid, "هیچ تغییر یا DDL در SQL اجرا نشد");

            // 3) Correct revision but mismatched database (different from saved Runtime target) -> 400 before any SQL.
            var wrongTarget = await PostAsync(client, DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(
                    "localhost", "PrepOtherDb", "sa_not_used", "SaPasswordNotUsed!123", false, "NewMigLoginOne", null, true, ExpectedRevision: rev),
                token, cookies);
            AssertRefusal(wrongTarget, HttpStatusCode.BadRequest, ErrorCatalog.ConfigInvalid, "یکسان نیست");

            Assert.Equal(beforeBytes, await File.ReadAllBytesAsync(DataFilePath(root)));
            var afterStore = await store.LoadAsync(CancellationToken.None);
            Assert.Null(afterStore?.MigrationConnection);
            Assert.Equal(rev, DatabaseRecoveryStore.GetRevision(afterStore!));

            // Reconciliation local audit is only written AFTER SQL EnsureAsync ran; it must never appear here.
            var auditFile = Path.Combine(root, "store", DatabaseRecoveryStore.LocalAuditFileName);
            if (File.Exists(auditFile))
            {
                Assert.DoesNotContain("sql-done-store-save-failed-reconcile-needed", await File.ReadAllTextAsync(auditFile), StringComparison.Ordinal);
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Prepare_WindowsSetupAuthWithMatchingTarget_RejectsBeforeAnySqlAndKeepsStore()
    {
        var root = NewTempDir("prepare-windows-auth-refused");
        try
        {
            await using var factory = CreateFactory(root);
            using var client = CreateClient(factory);
            var store = factory.Services.GetRequiredService<IDatabaseRecoveryStore>();
            // Seed Runtime directly in the store (non-connecting localhost CS; zero HTTP /connection/save budget used).
            await store.SaveRuntimeConnectionAsync(LocalConnection("localhost", "IntPrepDb"), migrationConnection: null, CancellationToken.None);
            var (token, cookies) = await GetTokensAsync(client);
            var rev = DatabaseRecoveryStore.GetRevision((await store.LoadAsync(CancellationToken.None))!);
            var beforeBytes = await File.ReadAllBytesAsync(DataFilePath(root));

            // Matching target and current revision: UseWindowsSetupAuth=true on HTTP Prepare must be refused BEFORE
            // EnsureAsync / its Integrated fallback / server-level DENY on a possibly non-existent SQL login.
            var refused = await PostAsync(client, DatabaseRecoveryEndpoints.PrepareMigrationPath,
                new PrepareMigrationIdentityRequest(
                    "localhost", "IntPrepDb", null, null, true, "MigIntOnlyLogin1", null, true, ExpectedRevision: rev),
                token, cookies);
            AssertRefusal(refused, HttpStatusCode.BadRequest, ErrorCatalog.ConfigInvalid, "احراز هویت ویندوزی");
            Assert.DoesNotContain("Password=", refused.Raw, StringComparison.OrdinalIgnoreCase);

            Assert.Equal(beforeBytes, await File.ReadAllBytesAsync(DataFilePath(root)));
            var after = await store.LoadAsync(CancellationToken.None);
            Assert.Null(after?.MigrationConnection);
            Assert.Equal(rev, DatabaseRecoveryStore.GetRevision(after!));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void MatchesProvenDatabaseIdentity_RequiresTwoProvenIdenticalBrokerGuids_EvenWhenTargetsSameDatabasePasses()
    {
        var csUpper = new SqlConnectionStringBuilder(LocalConnection("localhost", "VendorDb")).ConnectionString;
        var csLower = new SqlConnectionStringBuilder(LocalConnection("localhost", "vendordb")).ConnectionString;
        // Existing CS-name comparison stays case-insensitive by design and is NOT changed by this fix.
        Assert.True(DatabaseRecoveryStore.TargetsSameDatabase(csUpper, csLower));

        var brokerGuid = Guid.NewGuid().ToString("D");
        var runtimeIdentity = new VendorDatabaseIdentity("SQLINSTANCE", "VendorDb", brokerGuid);
        var sameDbIdentity = new VendorDatabaseIdentity("SQLINSTANCE", "VendorDb", brokerGuid.ToUpperInvariant());
        var differentDbIdentity = new VendorDatabaseIdentity("SQLINSTANCE", "vendordb", Guid.NewGuid().ToString("D"));

        Assert.True(DatabaseRecoveryEndpoints.MatchesProvenDatabaseIdentity(runtimeIdentity, sameDbIdentity));
        Assert.False(DatabaseRecoveryEndpoints.MatchesProvenDatabaseIdentity(runtimeIdentity, differentDbIdentity));
        Assert.False(DatabaseRecoveryEndpoints.MatchesProvenDatabaseIdentity(runtimeIdentity, null));
        Assert.False(DatabaseRecoveryEndpoints.MatchesProvenDatabaseIdentity(null, runtimeIdentity));
        Assert.False(DatabaseRecoveryEndpoints.MatchesProvenDatabaseIdentity(
            new VendorDatabaseIdentity("", "VendorDb", brokerGuid), runtimeIdentity));
    }

    private static async Task SeedRuntimeAndMigrationAsync(
        IDatabaseRecoveryStore store, string server, string database)
    {
        await store.SaveRuntimeConnectionAsync(LocalConnection(server, database), migrationConnection: null, CancellationToken.None);
        await store.SaveMigrationConnectionAsync(LocalConnection(server, database), CancellationToken.None);
    }

    private static string LocalConnection(string server, string database) =>
        new SqlConnectionStringBuilder
        {
            DataSource = server,
            InitialCatalog = database,
            IntegratedSecurity = true,
            Encrypt = true,
            TrustServerCertificate = true,
            Pooling = false,
            ConnectTimeout = 5
        }.ConnectionString;

    private static string DataFilePath(string root) =>
        Path.Combine(root, "store", DatabaseRecoveryStore.ProtectedFileName);

    private static WebApplicationFactory<Program> CreateFactory(string root)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
        {
            webHost.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:VendorDb"] = LocalConnection("localhost,1", "HostExplicitNonConnectDb"),
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = Path.Combine(root, "store"),
                ["DataProtection:KeysDirectory"] = Path.Combine(root, "dp-keys"),
                ["SchemaUpdate:Mode"] = "Confirm"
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

    private static HttpClient CreateClient(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

    private static async Task<(string Token, List<string> Cookies)> GetTokensAsync(HttpClient client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, DatabaseRecoveryEndpoints.AntiforgeryPath);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var token = doc.RootElement.GetProperty("requestToken").GetString()!;
        var cookies = new List<string>();
        foreach (var header in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
        {
            cookies.Add(header.Split(';')[0].Trim());
        }

        return (token, cookies);
    }

    private static async Task<PostResult> PostAsync(
        HttpClient client, string path, object body, string token, List<string> cookies)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation(ChallengeHeader, FixedChallenge);
        request.Headers.TryAddWithoutValidation(AntiforgeryHeader, token);
        request.Headers.TryAddWithoutValidation("Origin", "https://localhost");
        request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies));
        using var response = await client.SendAsync(request);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        return new PostResult(
            (int)response.StatusCode,
            await response.Content.ReadAsStringAsync(),
            response.Content.Headers.ContentType?.MediaType);
    }

    private static void AssertRefusal(PostResult result, HttpStatusCode expected, string expectedCode, string messageFragment)
    {
        Assert.Equal((int)expected, result.Status);
        Assert.Equal("application/problem+json", result.ContentType);
        using var doc = JsonDocument.Parse(result.Raw);
        var keys = doc.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        Assert.True(keys.SetEquals(TwelveKeys), $"Expected 12 keys, got: {string.Join(",", keys)}");
        Assert.Equal(expectedCode, doc.RootElement.GetProperty("errorCode").GetString());
        Assert.Equal((int)expected, doc.RootElement.GetProperty("status").GetInt32());
        var message = doc.RootElement.GetProperty("userMessage").GetString();
        Assert.False(string.IsNullOrWhiteSpace(message));
        Assert.Contains(messageFragment, message, StringComparison.Ordinal);
        Assert.DoesNotContain("Password=", result.Raw, StringComparison.OrdinalIgnoreCase);
    }

    private static string NewTempDir(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), $"faranou-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    private sealed class LoopbackStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                app.Use(async (context, nextMiddleware) =>
                {
                    context.Connection.RemoteIpAddress = IPAddress.Loopback;
                    context.Connection.LocalIpAddress = IPAddress.Loopback;
                    await nextMiddleware(context);
                });
                next(app);
            };
    }
}
