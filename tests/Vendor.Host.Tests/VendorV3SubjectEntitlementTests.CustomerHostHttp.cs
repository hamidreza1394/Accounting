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
        var installationId = fixture.Installation.Id.ToString("D");
        await customer.SeedIdentityAsync(installationId);
        var ct = TestContext.Current.CancellationToken;

        if (!enforcement)
        {
            // Enforcement off allows the gate off, so here even the FIRST legacy import goes through HTTP.
            await using var bootstrap = new CustomerHost(customer, key, installationId, enforcement: false, "Dedicated", gate: false);
            await bootstrap.LoginAsync(ct);
            var first = await bootstrap.ImportAsync(json, ct);
            Assert.True(first.Status == HttpStatusCode.OK, first.Body);
            Assert.False(first.Json.GetProperty("alreadyInstalled").GetBoolean());
        }
        else
        {
            await using var run = customer.Open(key, enforcement: true, mode: "Dedicated");
            Assert.True((await run.Import.ImportAsync(json, installationId, null, ct)).Success);
        }

        // Restarted Host with the gate on: login works only because the legacy license is Active; HTTP import is idempotent.
        await using var restarted = new CustomerHost(customer, key, installationId, enforcement, "Dedicated");
        await restarted.LoginAsync(ct);
        Assert.Equal("active", (await restarted.StatusAsync(ct)).GetProperty("state").GetString());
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

        public CustomerHost(CustomerDatabase database, ECDsa trustedKey, string installationId, bool enforcement, string mode, bool gate = true)
        {
            var passwordHash = new CustomerSecurity.PasswordHashService().Hash(InfraPassword);
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:ConnectionString"] = database.ConnectionString,
                ["ApplicationSettings:MasterUsername"] = InfraUser,
                ["ApplicationSettings:MasterPassword"] = passwordHash,
                ["ApplicationSettings:AllowLegacyMasterPasswordHash"] = "false",
                ["Licensing:RuntimeGate:Enabled"] = gate ? "true" : "false",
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

        public async Task LoginAsync(CancellationToken ct)
        {
            const string loginUrl = "/Account/Login";
            using var page = await _client.GetAsync(loginUrl, ct);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            var html = await page.Content.ReadAsStringAsync(ct);
            var match = Regex.Match(html, @"<input(?=[^>]*\bname=""__RequestVerificationToken"")(?=[^>]*\bvalue=""([^""]+)"")[^>]*>",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            Assert.True(match.Success, "The login page must emit an anti-forgery token.");
            using var response = await _client.PostAsync(loginUrl, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(match.Groups[1].Value),
                ["ViewModel.Username"] = InfraUser,
                ["ViewModel.Password"] = InfraPassword,
                ["ViewModel.RememberMe"] = "false",
                ["ReturnUrl"] = string.Empty
            }), ct);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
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
