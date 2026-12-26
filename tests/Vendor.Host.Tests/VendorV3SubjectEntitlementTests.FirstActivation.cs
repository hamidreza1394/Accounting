extern alias CustomerServer;

using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Signing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using CustomerProgram = CustomerServer::Program;
using CLic = CustomerServer::Infrastructure.Licensing;
using CProv = CustomerServer::Infrastructure.Provisioning;
using CDomain = global::Domain;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// D-142 First Activation (Issue #929) driven by material produced by the real Vendor path and delivered over the real
/// Customer Host HTTP pipeline on a real SQL Server database that starts with NO license, NO user and NO company.
///
/// Real (not replaced): <c>VendorV3LicenseDraft</c>/<c>VendorLicensePayloadBuilder</c>/<c>VendorLicenseEnvelopeFactory</c> (the
/// license), <c>VendorOfflineRevocationSnapshotFactory</c> (the revocation snapshot, with the Vendor's own canonical form),
/// the canonical provisioning payload/package contract and its Customer verifier, <c>LicenseEnvelopeValidator</c>,
/// <c>SubjectEntitlementEnforcementPolicy</c>, <c>OfflineRevocationConsumer</c> (signature, trust, sequence rules),
/// <c>CustomerActivationService</c>, SQL transaction/applock, and <c>CustomerLicenseRuntimeEvaluator</c>.
///
/// Declared stand-ins (each is covered by its own suite or is an environment edge, none is a security decision):
/// the Windows CNG installation-identity proof and key metadata (hardware), the durable/TPM-anchored revocation state
/// (an in-memory store that survives a "restart" of the Host exactly as the durable store would), the acknowledgement
/// signer, and the provisioning package is assembled with the Vendor-contract signer and the same canonical serializer,
/// NOT through the Vendor approval workflow (that workflow needs the Vendor database; it has its own dual-host tests).
/// Nobody produces <c>CustomerActivationBundle</c> on the Vendor side yet: the test assembles the three signed parts.
/// </summary>
public sealed partial class VendorV3SubjectEntitlementTests
{
    private const string ActivationProvisioningKid = "vendor-prov-kid";
    private const string ActivationRevocationKid = "vendor-rev-kid";
    private const string ActivationCustomerReference = "customer-v3-activation";
    private const string ActivationAdminUser = "activation.admin";
    private static readonly string ActivationAdminPassword = "Aa1!" + Guid.NewGuid().ToString("N");

    private sealed class ActivationKeys : IDisposable
    {
        public ECDsa License { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public ECDsa Provisioning { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public ECDsa Revocation { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public ECDsa Acknowledgement { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        public void Dispose()
        {
            License.Dispose();
            Provisioning.Dispose();
            Revocation.Dispose();
            Acknowledgement.Dispose();
        }
    }

    private sealed class ProvisioningSigner(ECDsa key) : IProvisioningSigningProvider
    {
        public ValueTask<LicenseSigningResult> SignAsync(ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(LicenseSigningResult.Success(ActivationProvisioningKid, LicenseAlgorithms.EcdsaP256Sha256,
                key.SignData(canonicalPayload.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
    }

    private sealed class RevocationSigner(ECDsa key) : IOfflineRevocationSigningProvider
    {
        public ValueTask<LicenseSigningResult> SignAsync(ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(LicenseSigningResult.Success(ActivationRevocationKid, LicenseAlgorithms.EcdsaP256Sha256,
                key.SignData(canonicalPayload.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
    }

    /// <summary>Everything one activation needs, produced by the Vendor side.</summary>
    private sealed record VendorActivationMaterial(IssuedSequence License, string CompanyReference, CustomerProvisioningPackage Package, OfflineRevocationListEnvelope Snapshot)
    {
        public string Bundle(
            string? envelopeJson = null, CustomerProvisioningPackage? package = null, OfflineRevocationListEnvelope? snapshot = null) =>
            JsonSerializer.Serialize(new CustomerActivationBundle(
                CustomerActivationBundle.CurrentFormatVersion, envelopeJson ?? License.EnvelopeJson,
                snapshot ?? Snapshot, [package ?? Package]), JsonSerializerOptions.Web);
    }

    private static async Task<VendorActivationMaterial> IssueActivationMaterialAsync(
        ActivationKeys keys, int sequence = 1, IReadOnlyCollection<string>? revokedLicenseIds = null,
        DateTimeOffset? packageSignedAtUtc = null)
    {
        var ct = TestContext.Current.CancellationToken;
        var license = await IssueSequenceAsync(keys.License, sequence);
        var companyReference = license.Payload.CompanyEntitlements![0]!.CompanyReference!;
        var package = await SignActivationPackageAsync(
            keys, license.Payload.LicenseId, sequence, companyReference, license.InstallationId,
            signedAtUtc: packageSignedAtUtc);
        var snapshot = await new VendorOfflineRevocationSnapshotFactory(new RevocationSigner(keys.Revocation), TimeProvider.System)
            .CreateAsync(1, revokedLicenseIds ?? [], TimeSpan.FromDays(30), ct);
        Assert.True(snapshot.Succeeded, snapshot.ErrorCode);
        return new VendorActivationMaterial(license, companyReference, package, snapshot.Envelope!);
    }

    private static async Task<CustomerProvisioningPackage> SignActivationPackageAsync(
        ActivationKeys keys, string licenseId, int sequence, string companyReference, string installationId,
        string[]? subsystems = null, DateTimeOffset? signedAtUtc = null)
    {
        // signedAtUtc windows the payload around a controlled clock so a test that freezes the
        // assembler's TimeProvider validates this package at that same moment (time-stable tests).
        var now = signedAtUtc ?? DateTimeOffset.UtcNow;
        var payload = new CustomerProvisioningPayload(
            CustomerProvisioningPackageValidator.CompanyReferencePayloadSchemaVersion,
            Guid.NewGuid().ToString("D"), ActivationCustomerReference, installationId,
            "شرکت فعال‌سازی V3", "independent", ActivationAdminUser, subsystems ?? ["finance"],
            now.AddMinutes(-1), now.AddHours(2), Guid.NewGuid().ToString("N"),
            "سال مالی ۱۴۰۵", new DateOnly(2026, 3, 21), new DateOnly(2027, 3, 20), null,
            "activation.admin@example.test", licenseId, sequence, companyReference);
        var json = CustomerProvisioningCanonicalJson.Serialize(payload);
        var signing = await new ProvisioningSigner(keys.Provisioning)
            .SignAsync(Encoding.UTF8.GetBytes(json), TestContext.Current.CancellationToken);
        Assert.True(signing.Succeeded);
        return new CustomerProvisioningPackage(
            CustomerProvisioningPackageValidator.CurrentFormatVersion, signing.KeyId!, signing.Algorithm!,
            json, Convert.ToBase64String(signing.Signature.Span));
    }

    /// <summary>Durable revocation state: shared by every Host of one test, as the TPM-anchored store is across restarts.</summary>
    private sealed class DurableRevocationState : IOfflineRevocationStateStore
    {
        private OfflineRevocationState? _state;
        public long? Sequence => _state?.Sequence;

        public Task<OfflineRevocationState?> GetCurrentAsync(CancellationToken cancellationToken = default) => Task.FromResult(_state);

        public Task<bool> TryApplyAsync(OfflineRevocationList list, OfflineRevocationListEnvelope envelope, string snapshotDigest,
            CancellationToken cancellationToken = default)
        {
            if (_state is not null && list.Sequence <= _state.Sequence) return Task.FromResult(false);
            _state = new OfflineRevocationState(list.Sequence, snapshotDigest, list.ExpiresAtUtc, new HashSet<string>(list.RevokedLicenseIds));
            return Task.FromResult(true);
        }
    }

    private sealed class FixedRevocationKeys(string keyId, byte[] spki) : IOfflineRevocationKeyResolver
    {
        public bool TryResolve(string requestedKeyId, out ReadOnlyMemory<byte> trustedPublicKeySpki)
        {
            var known = string.Equals(requestedKeyId, keyId, StringComparison.Ordinal);
            trustedPublicKeySpki = known ? spki : ReadOnlyMemory<byte>.Empty;
            return known;
        }
    }

    /// <summary>The REAL consumer (signature, trust, sequence) behind the activation revocation port.</summary>
    private sealed class ConsumerRevocationStep(
        OfflineRevocationConsumer consumer, IOfflineRevocationKeyResolver keyResolver, DurableRevocationState state, Func<bool> fail) : CLic.IActivationRevocationStep
    {
        public async Task<CLic.ActivationRevocationStepResult> VerifyAsync(
            OfflineRevocationListEnvelope snapshot, CancellationToken cancellationToken)
        {
            var verified = await new OfflineRevocationConsumer(
                keyResolver, new DurableRevocationState(), TimeProvider.System).ApplyAsync(snapshot, cancellationToken);
            return verified.Success
                ? CLic.ActivationRevocationStepResult.Applied()
                : CLic.ActivationRevocationStepResult.Failed(verified.ErrorCode ?? "offline_revocation_unavailable");
        }

        public async Task<CLic.ActivationRevocationStepResult> ApplyAsync(
            OfflineRevocationListEnvelope snapshot, CancellationToken cancellationToken)
        {
            if (fail()) return CLic.ActivationRevocationStepResult.Failed("offline_revocation_unavailable");
            // Port contract: an equal or older sequence is "already applied" (idempotent re-activation). The snapshot is still
            // fully verified (signature, trust, expiry) by the consumer when it is newer; for an equal sequence we verify it too.
            using var probe = JsonDocument.Parse(snapshot.PayloadJson);
            if (state.Sequence is { } current && probe.RootElement.TryGetProperty("sequence", out var sequence) &&
                sequence.GetInt64() <= current)
            {
                var verified = await new OfflineRevocationConsumer(
                    keyResolver, new DurableRevocationState(), TimeProvider.System).ApplyAsync(snapshot, cancellationToken);
                return verified.Success
                    ? CLic.ActivationRevocationStepResult.Applied()
                    : CLic.ActivationRevocationStepResult.Failed(verified.ErrorCode ?? "offline_revocation_unavailable");
            }
            var result = await consumer.ApplyAsync(snapshot, cancellationToken);
            return result.Success
                ? CLic.ActivationRevocationStepResult.Applied()
                : CLic.ActivationRevocationStepResult.Failed(result.ErrorCode ?? "offline_revocation_unavailable");
        }
    }

    private sealed class LoopbackStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Loopback;
                await nextMiddleware();
            });
            next(app);
        };
    }

    private sealed class StandInKeyMetadata : CLic.ILocalInstallationKeyMetadataProvider
    {
        public Task<CLic.WindowsCngLicenseInstallationKeyProvisioningResult> ReadExistingAsync(string installationId,
            bool softwareProviderRiskConsentRecorded, CancellationToken cancellationToken = default) =>
            Task.FromResult<CLic.WindowsCngLicenseInstallationKeyProvisioningResult>(new("key-name", "identity-key-1", CLic.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CLic.LicenseInstallationKeyAssurance.HardwareTpm, new byte[] { 1, 2, 3 }, new string('b', 64), new string('a', 64), false));
    }

    private sealed class AckSigner(ECDsa key) : CProv.ICustomerProvisioningAcknowledgementSigningProvider
    {
        public Task<CProv.CustomerProvisioningAcknowledgementSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalAcknowledgementUtf8, CancellationToken cancellationToken) =>
            Task.FromResult(new CProv.CustomerProvisioningAcknowledgementSigningResult(
                true, "customer-ack-test-key",
                Convert.ToBase64String(key.SignData(canonicalAcknowledgementUtf8.Span, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation)), null));
    }

    /// <summary>One Customer Host instance (a restart is a new instance over the same database and the same durable revocation state).</summary>
    private sealed class ActivationHost : IAsyncDisposable
    {
        private readonly WebApplicationFactory<CustomerProgram> _factory;
        private readonly CLic.FirstActivationBootstrapToken _bootstrapToken;
        public HttpClient Client { get; }
        public bool FailRevocationStep { get; set; }
        /// <summary>Simulates an infrastructure failure while the per-package apply writes (after the license import committed).</summary>
        public volatile bool FailApplyWrites;

        public ActivationHost(
            CustomerDatabase database, ActivationKeys keys, DurableRevocationState revocation, string installationId,
            string mode = "Dedicated", bool enforcement = true)
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:ConnectionString"] = database.ConnectionString,
                // D-171: a per-Host isolated credential directory keeps the suite independent of any
                // machine-wide token state; the real CustomerProgram start-up creates the file there.
                ["Licensing:FirstActivation:BootstrapTokenDirectory"] = Path.Combine(
                    Path.GetTempPath(), "faranou-v3-bootstrap-" + Guid.NewGuid().ToString("N")),
                ["Licensing:RuntimeGate:Enabled"] = "true",
                ["Licensing:DeploymentMode"] = mode,
                ["Licensing:SubjectEntitlementEnforcement:Enabled"] = enforcement ? "true" : "false",
                ["Licensing:FirstActivation:Enabled"] = "true",
                ["Licensing:TrustedLicenseKeys:" + ImportKid] = Convert.ToBase64String(keys.License.ExportSubjectPublicKeyInfo()),
                ["Provisioning:InstallationId"] = installationId,
                ["Provisioning:CustomerReference"] = ActivationCustomerReference,
                ["Provisioning:CustomerBoundaryId"] = Guid.NewGuid().ToString("D"),
                ["Provisioning:TrustedVendorKeys:" + ActivationProvisioningKid] = Convert.ToBase64String(keys.Provisioning.ExportSubjectPublicKeyInfo()),
                [CProv.ConfigurationCustomerProvisioningAcknowledgementTrustStore.SectionPath + ":customer-ack-test-key"] =
                    Convert.ToBase64String(keys.Acknowledgement.ExportSubjectPublicKeyInfo()),
                ["RateLimiting:Activation:PermitLimit"] = "100000",
                ["RateLimiting:ActivationGlobal:PermitLimit"] = "100000",
                ["RateLimiting:Api:PermitLimit"] = "100000",
                ["RateLimiting:ApiSensitive:PermitLimit"] = "100000",
                ["RateLimiting:Login:PermitLimit"] = "100000"
            };
            var revocationSpki = keys.Revocation.ExportSubjectPublicKeyInfo();
            _factory = new WebApplicationFactory<CustomerProgram>().WithWebHostBuilder(webHost =>
            {
                foreach (var (name, value) in settings) webHost.UseSetting(name, value);
                webHost.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings));
                webHost.ConfigureTestServices(services =>
                {
                    services.AddSingleton<IStartupFilter>(new LoopbackStartupFilter());
                    services.ConfigureDbContext<global::Data.DatabaseContext>(options =>
                        options.AddInterceptors(new ApplyFaultInterceptor(() => FailApplyWrites)));
                    services.RemoveAll<IOfflineRevocationStateStore>();
                    services.AddSingleton<IOfflineRevocationStateStore>(revocation);
                    services.RemoveAll<CLic.IActivationRevocationStep>();
                    services.AddScoped<CLic.IActivationRevocationStep>(_ =>
                    {
                        var resolver = new FixedRevocationKeys(ActivationRevocationKid, revocationSpki);
                        return new ConsumerRevocationStep(
                            new OfflineRevocationConsumer(resolver, revocation, TimeProvider.System), resolver, revocation, () => FailRevocationStep);
                    });
                    services.RemoveAll<CLic.ILocalInstallationKeyMetadataProvider>();
                    services.AddScoped<CLic.ILocalInstallationKeyMetadataProvider, StandInKeyMetadata>();
                    services.RemoveAll<CLic.IInstallationIdentityProofVerifier>();
                    services.AddScoped<CLic.IInstallationIdentityProofVerifier, ValidIdentityProof>();
                    services.RemoveAll<CProv.ICustomerProvisioningAcknowledgementSigningProvider>();
                    services.AddSingleton<CProv.ICustomerProvisioningAcknowledgementSigningProvider>(new AckSigner(keys.Acknowledgement));
                });
            });
            Client = _factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false
            });
            // The same singleton the endpoints guard with: FilePath resolves the isolated directory above.
            _bootstrapToken = _factory.Services.GetRequiredService<CLic.FirstActivationBootstrapToken>();
        }

        private async Task<(string Header, string Token)> AntiforgeryAsync(CancellationToken ct)
        {
            using var response = await Client.GetAsync("/api/v1/provisioning/enrollment/antiforgery", ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)).RootElement;
            return (body.GetProperty("headerName").GetString()!, body.GetProperty("requestToken").GetString()!);
        }

        public async Task<(HttpStatusCode Status, string Body)> ActivateAsync(string bundleJson, CancellationToken ct)
        {
            var (header, token) = await AntiforgeryAsync(ct);
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/licensing/activation")
            {
                Content = JsonContent.Create(new { bundleJson, confirmSoftwareProviderRisk = false })
            };
            request.Headers.Add(header, token);
            // D-171: present the one-time local bootstrap credential from its file, like the real local
            // client does; once the file is gone (the credential was consumed) the activation phase rule
            // decides, so this client never fabricates a credential.
            var bootstrap = ReadBootstrapCredential();
            if (bootstrap is not null)
                request.Headers.Add(CLic.FirstActivationBootstrapToken.HeaderName, bootstrap);
            using var response = await Client.SendAsync(request, ct);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
        }

        private string? ReadBootstrapCredential()
        {
            try
            {
                var path = _bootstrapToken.FilePath!;
                return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        public async Task<JsonElement> StatusAsync(CancellationToken ct)
        {
            using var response = await Client.GetAsync("/api/v1/licensing/status", ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)).RootElement.Clone();
        }

        /// <summary>The first-activation state endpoint, called with the file-backed bootstrap credential (D-171).</summary>
        public async Task<JsonElement> ActivationStateAsync(CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/licensing/activation/state");
            // An OPEN bootstrap window answers the phase only to the caller that presents the one-time
            // credential; the file-backed credential is read per call, exactly like locally.
            var bootstrap = ReadBootstrapCredential();
            if (bootstrap is not null)
                request.Headers.Add(CLic.FirstActivationBootstrapToken.HeaderName, bootstrap);
            using var response = await Client.SendAsync(request, ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)).RootElement.Clone();
        }

        public async Task<HttpStatusCode> GetStatusCodeAsync(string path, CancellationToken ct)
        {
            using var response = await Client.GetAsync(path, ct);
            return response.StatusCode;
        }

        public async Task CompleteEnrollmentAsync(string enrollmentToken, CancellationToken ct)
        {
            var (header, token) = await AntiforgeryAsync(ct);
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/provisioning/enrollment/complete")
            {
                Content = JsonContent.Create(new { username = ActivationAdminUser, enrollmentToken, newPassword = ActivationAdminPassword })
            };
            request.Headers.Add(header, token);
            using var response = await Client.SendAsync(request, ct);
            Assert.True(response.StatusCode == HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(ct));
        }

        public async Task<HttpStatusCode> LoginAsync(CancellationToken ct)
        {
            using var page = await Client.GetAsync("/Account/Login", ct);
            if (page.StatusCode != HttpStatusCode.OK) return page.StatusCode;
            var html = await page.Content.ReadAsStringAsync(ct);
            var match = Regex.Match(html, @"<input(?=[^>]*\bname=""__RequestVerificationToken"")(?=[^>]*\bvalue=""([^""]+)"")[^>]*>",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            Assert.True(match.Success, "The login page must emit an anti-forgery token.");
            using var response = await Client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(match.Groups[1].Value),
                ["ViewModel.Username"] = ActivationAdminUser,
                ["ViewModel.Password"] = ActivationAdminPassword,
                ["ViewModel.RememberMe"] = "false",
                ["ReturnUrl"] = string.Empty
            }), ct);
            return response.StatusCode;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _factory.DisposeAsync();
        }
    }

    private sealed class ApplyFaultInterceptor(Func<bool> shouldFail) : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (shouldFail() && eventData.Context!.ChangeTracker.Entries().Any(entry =>
                    entry.State == EntityState.Added && entry.Metadata.ClrType.Name == "ProvisioningRequestClaim"))
                throw new DbUpdateException("Simulated infrastructure failure during provisioning apply.");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private static async Task<(int Licenses, int Users, int Companies)> ActivationCountsAsync(CustomerDatabase database, CancellationToken ct)
    {
        await using var context = database.NewContext();
        return (await context.InstalledLicenses.CountAsync(ct), await context.Users.CountAsync(ct), await context.Companies.CountAsync(ct));
    }

    [Fact]
    public async Task FirstActivation_VendorIssuedBundle_ActivatesFreshCustomer_SurvivesRestart_IsIdempotent_AndLoginOnlyFollowsActivation()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var keys = new ActivationKeys();
        var material = await IssueActivationMaterialAsync(keys);
        var revocation = new DurableRevocationState();
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal((0, 0, 0), await ActivationCountsAsync(customer, ct));

        string enrollmentToken;
        await using (var host = new ActivationHost(customer, keys, revocation, material.License.InstallationId))
        {
            // Unlicensed and gate on: the product (and so the operator login) is closed; the status route answers.
            Assert.Equal(HttpStatusCode.ServiceUnavailable, await host.GetStatusCodeAsync("/Account/Login", ct));
            Assert.Equal("unlicensed", (await host.StatusAsync(ct)).GetProperty("state").GetString());

            var activated = await host.ActivateAsync(material.Bundle(), ct);
            Assert.True(activated.Status == HttpStatusCode.OK, activated.Body);
            var body = JsonDocument.Parse(activated.Body).RootElement;
            Assert.False(body.GetProperty("alreadyActivated").GetBoolean());
            enrollmentToken = body.GetProperty("companies")[0].GetProperty("enrollmentToken").GetString()!;
            Assert.Equal(43, enrollmentToken.Length);

            // Activation creates no session: the administrator still has to set the password and log in.
            Assert.Equal(1, revocation.Sequence);
            Assert.Equal("active", (await host.StatusAsync(ct)).GetProperty("state").GetString());
            Assert.Equal(HttpStatusCode.Unauthorized, await host.GetStatusCodeAsync("/api/v1/session", ct));
            var (licenses, users, companies) = await ActivationCountsAsync(customer, ct);
            Assert.Equal(1, licenses);
            Assert.Equal(1, companies);
            Assert.Equal(1, users);

            // Same bundle again while enrollment is pending: idempotent, no second license/user/company.
            var again = await host.ActivateAsync(material.Bundle(), ct);
            Assert.True(again.Status == HttpStatusCode.OK, again.Body);
            Assert.True(JsonDocument.Parse(again.Body).RootElement.GetProperty("alreadyActivated").GetBoolean());
            Assert.Equal((1, 1, 1), await ActivationCountsAsync(customer, ct));
        }

        // Restart BEFORE the enrollment is finished: still the same single license, activation still idempotent.
        await using (var host = new ActivationHost(customer, keys, revocation, material.License.InstallationId))
        {
            Assert.Equal("active", (await host.StatusAsync(ct)).GetProperty("state").GetString());
            var again = await host.ActivateAsync(material.Bundle(), ct);
            Assert.True(again.Status == HttpStatusCode.OK, again.Body);
            Assert.Equal((1, 1, 1), await ActivationCountsAsync(customer, ct));
            await host.CompleteEnrollmentAsync(enrollmentToken, ct);

            // Activation is now closed for good, and a different (even valid) bundle cannot replace the license.
            var next = await IssueActivationMaterialAsync(keys, sequence: 2);
            var closed = await host.ActivateAsync(next.Bundle(), ct);
            Assert.Equal(HttpStatusCode.Conflict, closed.Status);
            Assert.Contains("activation_closed", closed.Body);
            Assert.Equal((1, 1, 1), await ActivationCountsAsync(customer, ct));
        }

        // Restart again: the administrator can log in only now; the runtime evaluator, over the same database, sees the Vendor license.
        await using (var host = new ActivationHost(customer, keys, revocation, material.License.InstallationId))
        {
            Assert.Equal(HttpStatusCode.Redirect, await host.LoginAsync(ct));
            Assert.Equal("active", (await host.StatusAsync(ct)).GetProperty("state").GetString());
        }

        await using var run = customer.Open(keys.License, enforcement: true, mode: "Dedicated");
        var row = await run.Database.InstalledLicenses.AsNoTracking().SingleAsync(ct);
        Assert.Equal(CDomain.InstalledLicense.StateCurrent, row.State);
        Assert.Equal(material.License.EnvelopeJson, row.EnvelopeJson);
        Assert.Equal(LicensePayload.SubjectEntitlementFormatVersion,
            JsonDocument.Parse(row.PayloadJson).RootElement.GetProperty("formatVersion").GetInt32());
        var setup = await run.Database.Set<CDomain.CompanySetupRecord>().AsNoTracking().SingleAsync(ct);
        Assert.Equal(material.CompanyReference, setup.CompanyReference);
    }

    [Fact]
    public async Task FirstActivation_RejectedBundles_LeaveTheInstallationUnlicensed_AndNothingIsCreated()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var keys = new ActivationKeys();
        using var attacker = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var material = await IssueActivationMaterialAsync(keys);
        var revocation = new DurableRevocationState();
        var ct = TestContext.Current.CancellationToken;

        var envelope = JsonSerializer.Deserialize<LicenseEnvelope>(material.License.EnvelopeJson, JsonSerializerOptions.Web)!;
        string Json(LicenseEnvelope value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
        var payloadTampered = envelope with { PayloadJson = envelope.PayloadJson.Replace("\"finance\"", "\"sales\"", StringComparison.Ordinal) };
        var signature = Convert.FromBase64String(envelope.SignatureBase64);
        signature[0] ^= 0x01;
        var signatureTampered = envelope with { SignatureBase64 = Convert.ToBase64String(signature) };
        var company = material.License.Payload.CompanyEntitlements![0]! with { Modules = ["finance", "sales"] };
        var unpurchased = Resign(material.License.Payload with { CompanyEntitlements = [company] }, keys.License);
        var signedByAttacker = Resign(material.License.Payload, attacker);
        var otherInstallation = Resign(material.License.Payload with { InstallationId = Guid.NewGuid().ToString("D") }, keys.License);
        var otherLicensePackage = await SignActivationPackageAsync(
            keys, Guid.NewGuid().ToString("D"), 1, material.CompanyReference, material.License.InstallationId);
        var otherSequencePackage = await SignActivationPackageAsync(
            keys, material.License.Payload.LicenseId, 7, material.CompanyReference, material.License.InstallationId);
        var otherCompanyPackage = await SignActivationPackageAsync(
            keys, material.License.Payload.LicenseId, 1, "company-not-entitled", material.License.InstallationId);
        var attackerPackage = material.Package with { SignatureBase64 = Convert.ToBase64String(new byte[64]) };
        var staleSnapshot = await new VendorOfflineRevocationSnapshotFactory(new RevocationSigner(attacker), TimeProvider.System)
            .CreateAsync(1, [], TimeSpan.FromDays(30), ct);
        Assert.True(staleSnapshot.Succeeded);

        await using var host = new ActivationHost(customer, keys, revocation, material.License.InstallationId);
        var cases = new (string Label, string Bundle)[]
        {
            ("payload tampered", material.Bundle(Json(payloadTampered))),
            ("signature tampered", material.Bundle(Json(signatureTampered))),
            ("license signed with an untrusted key", material.Bundle(Json(signedByAttacker))),
            ("module the subject never purchased", material.Bundle(Json(unpurchased))),
            ("license issued for another installation", material.Bundle(Json(otherInstallation))),
            ("provisioning package of another license", material.Bundle(package: otherLicensePackage)),
            ("provisioning package of another sequence", material.Bundle(package: otherSequencePackage)),
            ("provisioning package of a company the license does not entitle", material.Bundle(package: otherCompanyPackage)),
            ("provisioning package with a broken signature", material.Bundle(package: attackerPackage)),
            ("revocation snapshot signed with an untrusted key", material.Bundle(snapshot: staleSnapshot.Envelope)),
            ("not json", "{not-json"),
            ("empty", "")
        };

        foreach (var (label, bundle) in cases)
        {
            var result = await host.ActivateAsync(bundle, ct);
            Assert.True(result.Status is >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError, $"{label}: {(int)result.Status} {result.Body}");
            Assert.DoesNotContain("Exception", result.Body);
            var counts = await ActivationCountsAsync(customer, ct);
            Assert.True((0, 0, 0) == counts, $"{label}: the installation changed {counts} after {(int)result.Status} {result.Body}");
            Assert.Equal("unlicensed", (await host.StatusAsync(ct)).GetProperty("state").GetString());
        }

        // A failing revocation step (infrastructure failure in the middle of the flow) creates nothing and is retryable.
        host.FailRevocationStep = true;
        var failed = await host.ActivateAsync(material.Bundle(), ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.Status);
        Assert.Equal((0, 0, 0), await ActivationCountsAsync(customer, ct));
        host.FailRevocationStep = false;

        // None of the rejected attempts poisoned the installation: the genuine bundle still activates.
        var ok = await host.ActivateAsync(material.Bundle(), ct);
        Assert.True(ok.Status == HttpStatusCode.OK, ok.Body);
        Assert.Equal((1, 1, 1), await ActivationCountsAsync(customer, ct));
    }

    [Fact]
    public async Task FirstActivation_WrongInstallationOrMode_IsRefused_AndCloudNeverActivatesAnonymously()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var keys = new ActivationKeys();
        var material = await IssueActivationMaterialAsync(keys);
        var ct = TestContext.Current.CancellationToken;

        // This Host is configured as another installation: the signed license is not for it.
        await using (var other = new ActivationHost(customer, keys, new DurableRevocationState(), "install-someone-else"))
        {
            var result = await other.ActivateAsync(material.Bundle(), ct);
            Assert.True(result.Status is >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError, $"{(int)result.Status} {result.Body}");
            Assert.Equal((0, 0, 0), await ActivationCountsAsync(customer, ct));
        }

        // The Vendor revocation snapshot names this very license: refused, and nothing is created.
        var revokedSnapshot = await IssueActivationMaterialAsync(keys, 1, [material.License.Payload.LicenseId]);
        await using (var revoked = new ActivationHost(customer, keys, new DurableRevocationState(), material.License.InstallationId))
        {
            var result = await revoked.ActivateAsync(material.Bundle(snapshot: revokedSnapshot.Snapshot), ct);
            Assert.Equal(HttpStatusCode.BadRequest, result.Status);
            Assert.Contains("license_revoked", result.Body);
            Assert.Equal((0, 0, 0), await ActivationCountsAsync(customer, ct));
        }

        // A Cloud Host never activates through the anonymous local path.
        await using (var cloud = new ActivationHost(customer, keys, new DurableRevocationState(), material.License.InstallationId, mode: "Cloud"))
        {
            var result = await cloud.ActivateAsync(material.Bundle(), ct);
            Assert.Equal(HttpStatusCode.NotImplemented, result.Status);
            Assert.Contains("activation_cloud_blocked", result.Body);
            Assert.Equal((0, 0, 0), await ActivationCountsAsync(customer, ct));
        }
    }

    /// <summary>
    /// Atomicity: a provisioning package that asks for a module the license does not grant is refused by the write-free
    /// pre-validation, BEFORE any write. Nothing (license, user, company) is created, the phase stays Unlicensed and a
    /// retry with a valid Vendor bundle succeeds.
    /// </summary>
    [Fact]
    public async Task FirstActivation_PackageBeyondTheLicense_IsRefusedBeforeAnyWrite_AndARetryWithAValidBundleSucceeds()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var keys = new ActivationKeys();
        var material = await IssueActivationMaterialAsync(keys);
        var beyond = await SignActivationPackageAsync(
            keys, material.License.Payload.LicenseId, 1, material.CompanyReference, material.License.InstallationId, ["finance", "sales"]);
        var ct = TestContext.Current.CancellationToken;

        await using var host = new ActivationHost(customer, keys, new DurableRevocationState(), material.License.InstallationId);
        var rejected = await host.ActivateAsync(material.Bundle(package: beyond), ct);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.Status);
        Assert.Contains("provisioning_not_entitled_for_company", rejected.Body);
        Assert.Equal((0, 0, 0), await ActivationCountsAsync(customer, ct));

        var state = await host.ActivationStateAsync(ct);
        {
        {
            var text = state.GetRawText();
            Assert.True(string.Equals("unlicensed", state.GetProperty("phase").GetString(), StringComparison.OrdinalIgnoreCase), text);
        }

        // Retry with the valid Vendor bundle.
        var fixedUp = await host.ActivateAsync(material.Bundle(), ct);
        Assert.True(fixedUp.Status == HttpStatusCode.OK, fixedUp.Body);
        Assert.Equal((1, 1, 1), await ActivationCountsAsync(customer, ct));
    }
}
