extern alias CustomerServer;

using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// The official Activation Bundle endpoint on a REAL Vendor Host (Identity + MFA cookie, production permission and resource
/// handlers, anti-forgery, audit writer) over REAL SQL Server, and the exported bundle activating a REAL Customer Host.
/// Declared stand-in: the signed artifacts are inserted into the Vendor database (see <see cref="SeedVendorArtifactsAsync"/>).
/// </summary>
public sealed partial class VendorV3SubjectEntitlementTests
{
    private const string BundleOperatorPassword = "Strong-Vendor#2026-Password";

    private sealed record BundleOperator(string UserName, string AuthenticatorKey);

    private static async Task<BundleOperator> CreateBundleOperatorAsync(
        IServiceProvider services, string label, params string[] permissions)
    {
        var users = services.GetRequiredService<UserManager<VendorAdminUser>>();
        var roles = services.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        var role = new IdentityRole<Guid>("bundle-" + label) { Id = Guid.NewGuid() };
        Assert.True((await roles.CreateAsync(role)).Succeeded);
        foreach (var permission in permissions)
            Assert.True((await roles.AddClaimAsync(role, new Claim(VendorPermissionCatalog.ClaimType, permission))).Succeeded);
        var user = new VendorAdminUser
        {
            UserName = label + "-" + Guid.NewGuid().ToString("N"), Email = Guid.NewGuid().ToString("N") + "@example.invalid",
            EmailConfirmed = true, IsEnabled = true, MustChangePassword = false, CreatedAtUtc = DateTimeOffset.UtcNow
        };
        var created = await users.CreateAsync(user, BundleOperatorPassword);
        Assert.True(created.Succeeded, string.Join("; ", created.Errors.Select(error => error.Code)));
        Assert.True((await users.AddToRoleAsync(user, role.Name!)).Succeeded);
        Assert.True((await users.ResetAuthenticatorKeyAsync(user)).Succeeded);
        Assert.True((await users.SetTwoFactorEnabledAsync(user, true)).Succeeded);
        return new BundleOperator(user.UserName!, (await users.GetAuthenticatorKeyAsync(user))!);
    }

    private static string TotpCode(string base32Secret)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var secret = new List<byte>();
        var buffer = 0;
        var bits = 0;
        foreach (var character in base32Secret.Trim().TrimEnd('=').ToUpperInvariant())
        {
            buffer = (buffer << 5) | alphabet.IndexOf(character);
            bits += 5;
            if (bits >= 8) { bits -= 8; secret.Add((byte)((buffer >> bits) & 0xff)); }
        }
        Span<byte> counter = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(counter, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        using var hmac = new HMACSHA1(secret.ToArray());
        var hash = hmac.ComputeHash(counter.ToArray());
        var offset = hash[^1] & 0x0f;
        var code = ((hash[offset] & 0x7f) << 24) | ((hash[offset + 1] & 0xff) << 16) | ((hash[offset + 2] & 0xff) << 8) | (hash[offset + 3] & 0xff);
        return (code % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    private static async Task<string> VendorAntiforgeryAsync(HttpClient client, CancellationToken ct)
    {
        using var response = await client.GetAsync("/api/auth/antiforgery", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return json.RootElement.GetProperty("requestToken").GetString()!;
    }

    private static async Task<HttpResponseMessage> VendorPostAsync(HttpClient client, string path, object body, string? token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (token is not null) request.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", token);
        return await client.SendAsync(request, ct);
    }

    private static async Task<(HttpClient Client, string Token)> SignInBundleOperatorAsync(
        WebApplicationFactory<Program> factory, BundleOperator user, CancellationToken ct)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true });
        var token = await VendorAntiforgeryAsync(client, ct);
        using (var password = await VendorPostAsync(client, "/api/auth/password", new { userName = user.UserName, password = BundleOperatorPassword }, token, ct))
            Assert.Equal(HttpStatusCode.OK, password.StatusCode);
        using (var verify = await VendorPostAsync(client, "/api/auth/totp/verify", new { code = TotpCode(user.AuthenticatorKey) }, token, ct))
            Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        return (client, await VendorAntiforgeryAsync(client, ct));
    }

    [Fact]
    public async Task BundleEndpoint_AuthorizedOperatorExportsTheOfficialBundle_UnauthorizedOperatorsLearnNothing_AndTheRealCustomerHostActivates()
    {
        var baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
        if (string.IsNullOrWhiteSpace(baseConnection))
        {
            if (string.Equals(Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER"), "1", StringComparison.Ordinal))
                Assert.Fail("CI requires FARANO_VENDOR_TEST_SQLSERVER for the bundle export integration test.");
            Assert.Skip("A disposable SQL Server connection is required for the bundle export integration test.");
        }
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        var ct = TestContext.Current.CancellationToken;
        var databaseName = "FaranouVendorBundle_" + Guid.NewGuid().ToString("N");
        var master = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" }.ConnectionString;
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await using (var connection = new SqlConnection(master))
        {
            await connection.OpenAsync(ct);
            await using var create = connection.CreateCommand();
            create.CommandText = $"CREATE DATABASE [{databaseName}]";
            await create.ExecuteNonQueryAsync(ct);
        }

        using var keys = new ActivationKeys();
        try
        {
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
            {
                webHost.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:VendorDb"] = testConnection,
                    ["Licensing:TrustedSigningKeys:" + ImportKid + ":PublicKeySubjectPublicKeyInfoBase64"] =
                        Convert.ToBase64String(keys.License.ExportSubjectPublicKeyInfo())
                }));
                webHost.ConfigureTestServices(services =>
                {
                    services.RemoveAll<ProvisioningPackageSigningTrustStore>();
                    services.AddSingleton(new ProvisioningPackageSigningTrustStore([new ProvisioningPackageSigningTrustedKeyOptions
                    {
                        KeyId = ActivationProvisioningKid,
                        PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(keys.Provisioning.ExportSubjectPublicKeyInfo())
                    }]));
                    services.RemoveAll<OfflineRevocationSigningTrustStore>();
                    services.AddSingleton(new OfflineRevocationSigningTrustStore([new OfflineRevocationSigningTrustedKeyOptions
                    {
                        KeyId = ActivationRevocationKid,
                        PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(keys.Revocation.ExportSubjectPublicKeyInfo())
                    }]));
                });
            });

            SeededVendorArtifacts seeded;
            BundleOperator issuer, readOnly, noCustomerAccess;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                await db.Database.MigrateAsync(ct);
                issuer = await CreateBundleOperatorAsync(scope.ServiceProvider, "issuer",
                    VendorPermissionCatalog.LicensesIssue, VendorPermissionCatalog.CustomersRead, VendorPermissionCatalog.InstallationsRead);
                readOnly = await CreateBundleOperatorAsync(scope.ServiceProvider, "reader",
                    VendorPermissionCatalog.LicensesRead, VendorPermissionCatalog.CustomersRead, VendorPermissionCatalog.InstallationsRead);
                noCustomerAccess = await CreateBundleOperatorAsync(scope.ServiceProvider, "nocustomer", VendorPermissionCatalog.LicensesIssue);
                seeded = await SeedVendorArtifactsAsync(db, keys, withSnapshot: true, ct);
            }

            var path = $"/api/vendor/licenses/{seeded.License.Id:D}/activation-bundle/export";
            var body = new { provisioningRequestIds = new[] { seeded.PackageRowId } };

            // Anonymous: no session, nothing returned.
            using (var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true }))
            {
                var token = await VendorAntiforgeryAsync(anonymous, ct);
                using var response = await VendorPostAsync(anonymous, path, body, token, ct);
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            }

            // Authenticated but without the issue permission: forbidden, no bundle.
            var (readerClient, readerToken) = await SignInBundleOperatorAsync(factory, readOnly, ct);
            using (readerClient)
            {
                using var response = await VendorPostAsync(readerClient, path, body, readerToken, ct);
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                Assert.DoesNotContain("licenseEnvelopeJson", await response.Content.ReadAsStringAsync(ct), StringComparison.OrdinalIgnoreCase);
            }

            // Issue permission but no access to the customer/installation: the license is not even confirmed to exist.
            var (strangerClient, strangerToken) = await SignInBundleOperatorAsync(factory, noCustomerAccess, ct);
            using (strangerClient)
            {
                using var response = await VendorPostAsync(strangerClient, path, body, strangerToken, ct);
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }

            // The Vendor sign-in limiter allows 5 attempts per minute per IP; it is production behaviour and is not weakened here.
            await Task.Delay(TimeSpan.FromSeconds(62), ct);
            var (issuerClient, issuerToken) = await SignInBundleOperatorAsync(factory, issuer, ct);
            using (issuerClient)
            {
                // The readiness pre-check names what this host still lacks (no signing keys, gate off) and only that.
                using (var readiness = await issuerClient.GetAsync("/api/vendor/quick-install/readiness", ct))
                {
                    Assert.Equal(HttpStatusCode.OK, readiness.StatusCode);
                    var text = await readiness.Content.ReadAsStringAsync(ct);
                    using var json = JsonDocument.Parse(text);
                    Assert.NotEmpty(json.RootElement.GetProperty("problems").EnumerateArray());
                    Assert.False(json.RootElement.GetProperty("ready").GetBoolean());
                    // Configuration names and key identifiers stay in the server log.
                    Assert.DoesNotContain("Provisioning:", text, StringComparison.Ordinal);
                }

                // Anti-forgery is mandatory, an empty package list is a bad request, an unknown package is not found.
                using (var noToken = await VendorPostAsync(issuerClient, path, body, null, ct))
                    Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
                using (var empty = await VendorPostAsync(issuerClient, path, new { provisioningRequestIds = Array.Empty<Guid>() }, issuerToken, ct))
                {
                    Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
                    Assert.Contains("activation_bundle_request_invalid", await empty.Content.ReadAsStringAsync(ct));
                }
                using (var unknown = await VendorPostAsync(issuerClient, path, new { provisioningRequestIds = new[] { Guid.NewGuid() } }, issuerToken, ct))
                    Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
                using (var unknownLicense = await VendorPostAsync(issuerClient,
                           $"/api/vendor/licenses/{Guid.NewGuid():D}/activation-bundle/export", body, issuerToken, ct))
                    Assert.Equal(HttpStatusCode.NotFound, unknownLicense.StatusCode);

                // Authorized export: no-store, deterministic (idempotent) and audited.
                string bundleJson;
                using (var ok = await VendorPostAsync(issuerClient, path, body, issuerToken, ct))
                {
                    Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
                    Assert.Contains("no-store", ok.Headers.CacheControl?.ToString());
                    bundleJson = await ok.Content.ReadAsStringAsync(ct);
                }
                using (var again = await VendorPostAsync(issuerClient, path, body, issuerToken, ct))
                    Assert.Equal(bundleJson, await again.Content.ReadAsStringAsync(ct));

                // Concurrent exports converge on the same bundle and each writes one audit event.
                var concurrent = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
                {
                    using var response = await VendorPostAsync(issuerClient, path, body, issuerToken, ct);
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    return await response.Content.ReadAsStringAsync(ct);
                }));
                Assert.All(concurrent, item => Assert.Equal(bundleJson, item));

                await using (var scope = factory.Services.CreateAsyncScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                    var actions = await db.Set<VendorAuditEvent>().AsNoTracking()
                        .Select(item => item.ActionCode).ToListAsync(ct);
                    Assert.Equal(6, actions.Count(item => item == "vendor.activation-bundle.assembled"));
                    // Refusals after authorization are audited; the unauthorized attempts above wrote no bundle audit.
                    Assert.True(actions.Count(item => item == "vendor.activation-bundle.refused") >= 2);
                }

                // The exported bytes are what the real Customer Host accepts over HTTP.
                var installationId = seeded.Material.License.InstallationId;
                await using var customerHost = new ActivationHost(customer, keys, new DurableRevocationState(), installationId);
                var activated = await customerHost.ActivateAsync(bundleJson, ct);
                Assert.True(activated.Status == HttpStatusCode.OK, activated.Body);
                Assert.Equal((1, 1, 1), await ActivationCountsAsync(customer, ct));
            }
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await using var connection = new SqlConnection(master);
            await connection.OpenAsync(CancellationToken.None);
            await using var drop = connection.CreateCommand();
            drop.CommandText = $"IF DB_ID(@name) IS NOT NULL DROP DATABASE [{databaseName}]";
            drop.Parameters.AddWithValue("@name", databaseName);
            await drop.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
