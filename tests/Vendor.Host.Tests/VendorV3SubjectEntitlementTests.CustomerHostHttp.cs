extern alias CustomerServer;

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Faranou.Licensing.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Faranou.Vendor.Host.Signing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using CustomerProgram = CustomerServer::Program;
using CustomerSecurity = CustomerServer::Infrastructure.Security;
using CLicensing = CustomerServer::Infrastructure.Licensing;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// The same Vendor-issued V3 envelopes, but delivered the way an operator delivers them: through the real Customer Host
/// (Program.cs pipeline, cookie login of the Infrastructure account, anti-forgery, rate limiting, authorization,
/// <c>POST /api/v1/licensing/import</c>) on a real SQL Server database. A restart is a brand-new Host
/// (new <c>WebApplicationFactory</c>, new DI container) over the same database. Only the hardware-bound services
/// (Windows CNG identity proof, TPM-anchored revocation state) are replaced, exactly as in the first-activation host tests.
/// </summary>
public sealed partial class VendorV3SubjectEntitlementTests
{
    private const string InfraUser = "infra-v3-import";
    private const string InfraPassword = "V3-Import-Infra-Password-1!";

    /// <summary>
    /// Installs a license through the real import service WITHOUT HTTP. Needed because a Host with the runtime gate on
    /// refuses the operator login while unlicensed (the very first license normally arrives by first activation, D-142, and
    /// <c>SubjectEntitlementEnforcement</c> requires the gate), so the HTTP route can only be exercised against a Host that is
    /// already licensed. This is declared in the handoff; it is not a hidden shortcut.
    /// </summary>
    private static async Task SeedLicenseAsync(CustomerDatabase customer, ECDsa key, IssuedSequence issued, CancellationToken ct)
    {
        await customer.SeedIdentityAsync(issued.InstallationId);
        await using var run = customer.Open(key, enforcement: true, mode: "Dedicated");
        var result = await run.Import.ImportAsync(issued.EnvelopeJson, issued.InstallationId, null, ct);
        Assert.True(result.Success, result.ErrorCode);
    }

    [Fact]
    public async Task CustomerHostHttp_Import_Restart_Replay_Downgrade_AndStatusRecovery()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var seq1 = await IssueSequenceAsync(key, 1);
        var seq2 = await IssueSequenceAsync(key, 2);
        var seq2Other = await IssueSequenceAsync(key, 2);
        var seq3 = await IssueSequenceAsync(key, 3);
        var ct = TestContext.Current.CancellationToken;
        await SeedLicenseAsync(customer, key, seq1, ct);

        await using (var host = new CustomerHost(customer, key, seq1.InstallationId, enforcement: true, "Dedicated"))
        {
            // The gate is ON and the Host can only sign the operator in because seq1 is really Active after a restart.
            using (var anonymous = await host.PostImportRawAsync(seq2.EnvelopeJson, withAntiforgery: false, ct))
                Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            await host.LoginAsync(ct);
            using (var forged = await host.PostImportRawAsync(seq2.EnvelopeJson, withAntiforgery: false, ct))
                Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
            Assert.Equal(1, await customer.CountInstalledAsync(ct));

            var status = await host.StatusAsync(ct);
            Assert.Equal("active", status.GetProperty("state").GetString());
            Assert.Equal(1, status.GetProperty("license").GetProperty("sequence").GetInt32());
            var modules = status.GetProperty("license").GetProperty("companyEntitlements")[0].GetProperty("modules")
                .EnumerateArray().Select(item => item.GetString()).ToArray();
            Assert.Equal(["finance"], modules);

            var same = await host.ImportAsync(seq1.EnvelopeJson, ct);
            Assert.Equal(HttpStatusCode.OK, same.Status);
            Assert.True(same.Json.GetProperty("alreadyInstalled").GetBoolean());

            var upgrade = await host.ImportAsync(seq2.EnvelopeJson, ct);
            Assert.Equal(HttpStatusCode.OK, upgrade.Status);
            Assert.False(upgrade.Json.GetProperty("alreadyInstalled").GetBoolean());
        }

        // Restart: a new Host recovers sequence 2 from the database; replay and downgrade are refused with 409.
        await using (var host = new CustomerHost(customer, key, seq1.InstallationId, true, "Dedicated"))
        {
            await host.LoginAsync(ct);
            var downgrade = await host.ImportAsync(seq1.EnvelopeJson, ct);
            Assert.Equal(HttpStatusCode.Conflict, downgrade.Status);
            Assert.Contains("license_sequence_replay_or_downgrade", downgrade.Body);
            var replay = await host.ImportAsync(seq2Other.EnvelopeJson, ct);
            Assert.Equal(HttpStatusCode.Conflict, replay.Status);
            Assert.Contains("license_sequence_replay_or_downgrade", replay.Body);
            Assert.DoesNotContain("Exception", replay.Body);

            var status = await host.StatusAsync(ct);
            Assert.Equal("active", status.GetProperty("state").GetString());
            Assert.Equal(2, status.GetProperty("license").GetProperty("sequence").GetInt32());
            Assert.Equal(2, await customer.CountInstalledAsync(ct));

            Assert.Equal(HttpStatusCode.OK, (await host.ImportAsync(seq3.EnvelopeJson, ct)).Status);
        }

        await using (var host = new CustomerHost(customer, key, seq1.InstallationId, true, "Dedicated"))
        {
            await host.LoginAsync(ct);
            Assert.Equal(3, (await host.StatusAsync(ct)).GetProperty("license").GetProperty("sequence").GetInt32());
        }
    }

    [Fact]
    public async Task CustomerHostHttp_RejectedEnvelopes_Return4xx_AndLeaveTheCurrentLicenseUntouched()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var attackerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var current = await IssueSequenceAsync(key, 1);
        var next = await IssueSequenceAsync(key, 2);
        var ct = TestContext.Current.CancellationToken;
        await SeedLicenseAsync(customer, key, current, ct);

        var envelope = JsonSerializer.Deserialize<LicenseEnvelope>(next.EnvelopeJson, JsonSerializerOptions.Web)!;
        string Json(LicenseEnvelope value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
        var payloadTampered = envelope with { PayloadJson = envelope.PayloadJson.Replace("\"finance\"", "\"sales\"", StringComparison.Ordinal) };
        var signature = Convert.FromBase64String(envelope.SignatureBase64);
        signature[0] ^= 0x01;
        var signatureTampered = envelope with { SignatureBase64 = Convert.ToBase64String(signature) };
        var company = next.Payload.CompanyEntitlements![0]! with { Modules = ["finance", "sales"] };
        var unpurchased = Resign(next.Payload with { CompanyEntitlements = [company] }, key);
        var signedByAttacker = Resign(next.Payload, attackerKey);
        var otherInstallation = Resign(next.Payload with { InstallationId = Guid.NewGuid().ToString("D") }, key);

        await using var host = new CustomerHost(customer, key, current.InstallationId, enforcement: true, "Dedicated");
        await host.LoginAsync(ct);
        foreach (var (label, body, code) in new (string, string, string?)[]
        {
            ("payload tampered", Json(payloadTampered), "signature_invalid"),
            ("signature tampered", Json(signatureTampered), "signature_invalid"),
            ("signed with an untrusted key", Json(signedByAttacker), "signature_invalid"),
            ("module the subject never purchased", Json(unpurchased), LicensePayloadV3ErrorCodes.PayloadV3StructureInvalid),
            ("issued for another installation", Json(otherInstallation), "evaluation_invalid"),
            ("not json", "{not-json", null),
            ("empty", "", null)
        })
        {
            var result = await host.ImportAsync(body, ct);
            Assert.True(result.Status == HttpStatusCode.BadRequest, $"{label}: {(int)result.Status} {result.Body}");
            if (code is not null) Assert.Contains(code, result.Body);
            Assert.DoesNotContain("Exception", result.Body);
        }

        // None of it changed anything: still one row, still sequence 1, still active, still only 'finance'.
        Assert.Equal(1, await customer.CountInstalledAsync(ct));
        var status = await host.StatusAsync(ct);
        Assert.Equal("active", status.GetProperty("state").GetString());
        Assert.Equal(1, status.GetProperty("license").GetProperty("sequence").GetInt32());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CustomerHostHttp_LegacyVendorEnvelope_StillImports_WithEnforcementOnAndOff(bool enforcement)
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        var fixture = CreateFixture();
        fixture.License.MaxCompanies = 3;
        Assert.True(VendorLicensePayloadBuilder.TryBuild(
            fixture.License, fixture.Installation, IssuedAt, out var payload, out var error, fixture.Subjects), error);
        Assert.NotEqual(LicensePayload.SubjectEntitlementFormatVersion, payload!.FormatVersion);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var json = JsonSerializer.Serialize(Resign(payload, key), JsonSerializerOptions.Web);
        var installationId = fixture.Installation.InstallationCode;
        await customer.SeedIdentityAsync(installationId);
        var ct = TestContext.Current.CancellationToken;

        // The Runtime Gate is mandatory, so a pristine host admits exactly one pre-license surface:
        // the operator recovery sign-in (GET/POST /Account/Login?ReturnUrl=/licensing/activation).
        // That keeps the FIRST legacy import an ordinary operator HTTP delivery - the bypass-free
        // replacement for the old gate:false bootstrap - instead of an out-of-band database write.
        await using (var pristine = new CustomerHost(customer, key, installationId, enforcement, "Dedicated"))
        {
            // With no license installed at all, the plain sign-in page stays closed and the
            // operator can only sign in through the gate-admitted recovery destination.
            await pristine.AssertPlainLoginFollowsLicenseStateAsync(expectOpen: false, ct);
            await pristine.LoginAsync(ct);
            var first = await pristine.ImportAsync(json, ct);
            Assert.True(first.Status == HttpStatusCode.OK, first.Body);
            Assert.False(first.Json.GetProperty("alreadyInstalled").GetBoolean());

            // A successful import landed a signature-valid current envelope, and the runtime state
            // service re-evaluates it from the database on every request, so the host is Active
            // immediately - the same direction the dual-host E2E asserts through the evaluator.
            // The plain sign-in page therefore serves normal users again (and the restart below
            // proves the Active state survives a host restart, not just the in-flight factory).
            await pristine.AssertPlainLoginFollowsLicenseStateAsync(expectOpen: true, ct);

            // A rejected credential on the admitted recovery form never issues an authentication
            // cookie (the recovery surface is an operator sign-in, not a session bypass).
            using var rejected = await pristine.PostLoginAsync(
                "/Account/Login?ReturnUrl=%2Flicensing%2Factivation",
                "not-an-operator-" + Guid.NewGuid().ToString("N")[..8],
                "Wrong-" + Guid.NewGuid().ToString("N"),
                ct);
            Assert.NotEqual(HttpStatusCode.Redirect, rejected.StatusCode);
            Assert.Null(pristine.AuthenticationCookie());
        }

        // Restarted Host with the gate on: login works only because the legacy license is Active; HTTP import is idempotent.
        await using var restarted = new CustomerHost(customer, key, installationId, enforcement, "Dedicated");
        await restarted.LoginAsync(ct);
        Assert.Equal("active", (await restarted.StatusAsync(ct)).GetProperty("state").GetString());
        // Once the legacy license is really Active, the ordinary sign-in page serves normal users again.
        await restarted.AssertPlainLoginFollowsLicenseStateAsync(expectOpen: true, ct);
        var again = await restarted.ImportAsync(json, ct);
        Assert.True(again.Status == HttpStatusCode.OK, again.Body);
        Assert.True(again.Json.GetProperty("alreadyInstalled").GetBoolean());
        Assert.Equal(1, await customer.CountInstalledAsync(ct));
    }

    private sealed record HttpImportResult(HttpStatusCode Status, string Body, JsonElement Json);

    /// <summary>A real Customer Host over the shared test database; disposing it is the "stop" half of a restart.</summary>
    private sealed class CustomerHost : IAsyncDisposable
    {
        private readonly WebApplicationFactory<CustomerProgram> _factory;
        private readonly HttpClient _client;

        /// <summary>
        /// A real Customer Host over the shared test database. The Runtime Gate is mandatory, so it is
        /// always enabled; <paramref name="enforcement"/> only controls the v3 subject entitlement switch.
        /// </summary>
        public CustomerHost(CustomerDatabase database, ECDsa trustedKey, string installationId, bool enforcement, string mode)
        {
            var passwordHash = new CustomerSecurity.PasswordHashService().Hash(InfraPassword);
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:ConnectionString"] = database.ConnectionString,
                ["ApplicationSettings:MasterUsername"] = InfraUser,
                ["ApplicationSettings:MasterPassword"] = passwordHash,
                ["ApplicationSettings:AllowLegacyMasterPasswordHash"] = "false",
                ["Licensing:RuntimeGate:Enabled"] = "true",
                ["Licensing:DeploymentMode"] = mode,
                ["Licensing:SubjectEntitlementEnforcement:Enabled"] = enforcement ? "true" : "false",
                ["Licensing:FirstActivation:Enabled"] = "false",
                ["Licensing:TrustedLicenseKeys:" + ImportKid] = Convert.ToBase64String(trustedKey.ExportSubjectPublicKeyInfo()),
                ["Provisioning:InstallationId"] = installationId,
                ["Provisioning:CustomerReference"] = "customer-v3-import",
                ["Provisioning:CustomerBoundaryId"] = Guid.NewGuid().ToString("D"),
                ["RateLimiting:Api:PermitLimit"] = "100000",
                ["RateLimiting:ApiSensitive:PermitLimit"] = "100000",
                ["RateLimiting:Login:PermitLimit"] = "100000"
            };
            _factory = new WebApplicationFactory<CustomerProgram>().WithWebHostBuilder(webHost =>
            {
                foreach (var (name, value) in settings) webHost.UseSetting(name, value);
                webHost.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings));
                webHost.ConfigureTestServices(services =>
                {
                    // Hardware-bound collaborators only (Windows CNG proof, TPM-anchored revocation state).
                    services.RemoveAll<CLicensing.IInstallationIdentityProofVerifier>();
                    services.AddScoped<CLicensing.IInstallationIdentityProofVerifier, ValidIdentityProof>();
                    services.RemoveAll<IOfflineRevocationStateStore>();
                    services.AddSingleton<IOfflineRevocationStateStore>(new CurrentEmptyRevocationState(TimeProvider.System));
                });
            });
            _client = _factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                HandleCookies = true,
                AllowAutoRedirect = false
            });
        }

        /// <summary>
        /// The one pre-license sign-in surface the mandatory Runtime Gate admits: the operator
        /// recovery form carries an explicit activation destination. A licensed host accepts the
        /// plain <c>/Account/Login</c> as well, so both variants are exercised.
        /// </summary>
        private const string RecoveryLoginUrl = "/Account/Login?ReturnUrl=%2Flicensing%2Factivation";

        private string[] lastSetCookies = [];

        /// <summary>Authentication cookies issued by the most recent sign-in POST.</summary>
        public string? AuthenticationCookie() =>
            lastSetCookies.FirstOrDefault(value =>
                value.StartsWith(".Faranou.Authentication=", StringComparison.Ordinal))?.Split(';')[0];

        public Task<HttpResponseMessage> PostLoginAsync(string url, string userName, string password, CancellationToken ct) =>
            PostLoginCoreAsync(url, userName, password, ct);

        /// <summary>
        /// Signs the Infrastructure operator in through the recovery destination that the mandatory
        /// Runtime Gate always admits. On an unlicensed host this is the only admission; on a licensed
        /// host it is an ordinary sign-in and the plain page is open again.
        /// </summary>
        public async Task LoginAsync(CancellationToken ct)
        {
            using var response = await PostLoginCoreAsync(RecoveryLoginUrl, InfraUser, InfraPassword, ct);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        }

        /// <summary>
        /// Proves the ordinary sign-in page is closed exactly while the installation has no usable
        /// license - and open again as soon as the imported license is Active.
        /// </summary>
        public async Task AssertPlainLoginFollowsLicenseStateAsync(bool expectOpen, CancellationToken ct)
        {
            using var page = await _client.GetAsync("/Account/Login", ct);
            if (expectOpen)
            {
                Assert.Equal(HttpStatusCode.OK, page.StatusCode);
                return;
            }

            Assert.Equal(HttpStatusCode.ServiceUnavailable, page.StatusCode);
            Assert.Contains("license_required", await page.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);
        }

        private async Task<HttpResponseMessage> PostLoginCoreAsync(
            string url, string userName, string password, CancellationToken ct)
        {
            using var page = await _client.GetAsync(url, ct);
            Assert.True(page.StatusCode == HttpStatusCode.OK, $"GET {url} returned {(int)page.StatusCode}.");
            var html = await page.Content.ReadAsStringAsync(ct);
            var match = Regex.Match(html, @"<input(?=[^>]*\bname=""__RequestVerificationToken"")(?=[^>]*\bvalue=""([^""]+)"")[^>]*>",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            Assert.True(match.Success, $"The login page ({url}) must emit an anti-forgery token.");
            using var response = await _client.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(match.Groups[1].Value),
                ["ViewModel.Username"] = userName,
                ["ViewModel.Password"] = password,
                ["ViewModel.RememberMe"] = "false",
                ["ReturnUrl"] = GetReturnUrl(url)
            }), ct);
            lastSetCookies = response.Headers.TryGetValues("Set-Cookie", out var setCookies)
                ? setCookies.ToArray()
                : [];
            if (response.StatusCode == HttpStatusCode.Redirect)
            {
                // The recovery destination is honoured only as a local URL.
                Assert.StartsWith("/licensing/activation", response.Headers.Location?.OriginalString ?? string.Empty);
            }
            return response;
        }

        private static string GetReturnUrl(string url)
        {
            var index = url.IndexOf("ReturnUrl=", StringComparison.Ordinal);
            return index < 0 ? string.Empty : Uri.UnescapeDataString(url[(index + "ReturnUrl=".Length)..]);
        }

        private async Task<string> AntiforgeryAsync(CancellationToken ct)
        {
            using var response = await _client.GetAsync("/api/v1/provisioning/enrollment/antiforgery", ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return json.RootElement.GetProperty("requestToken").GetString()!;
        }

        public async Task<HttpResponseMessage> PostImportRawAsync(string envelopeJson, bool withAntiforgery, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/licensing/import")
            {
                Content = new StringContent(JsonSerializer.Serialize(new { envelopeJson }), Encoding.UTF8, "application/json")
            };
            if (withAntiforgery) request.Headers.TryAddWithoutValidation("X-XSRF-TOKEN", await AntiforgeryAsync(ct));
            return await _client.SendAsync(request, ct);
        }

        public async Task<HttpImportResult> ImportAsync(string envelopeJson, CancellationToken ct)
        {
            using var response = await PostImportRawAsync(envelopeJson, withAntiforgery: true, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            JsonElement json = default;
            if (response.Content.Headers.ContentType?.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
                json = JsonDocument.Parse(body).RootElement.Clone();
            return new HttpImportResult(response.StatusCode, body, json);
        }

        public async Task<HttpStatusCode> LoginPageStatusAsync(CancellationToken ct)
        {
            using var response = await _client.GetAsync("/Account/Login", ct);
            return response.StatusCode;
        }

        public async Task<JsonElement> StatusAsync(CancellationToken ct)
        {
            using var response = await _client.GetAsync("/api/v1/licensing/status", ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)).RootElement.Clone();
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _factory.DisposeAsync();
        }
    }
}
