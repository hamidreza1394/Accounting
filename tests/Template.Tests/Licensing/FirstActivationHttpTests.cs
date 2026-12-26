using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// First activation (D-142, Issue #929) on the real host and real SQL Server: real ECDSA chain for the
/// license and the provisioning package; only the hardware/OS edges (CNG identity, acknowledgement
/// signer, revocation applier) are replaced. Every test starts from a freshly migrated database.
/// </summary>
public static class ActivationHttp
{
    public const string CollectionName = "FirstActivation";
    public const string LicenseId = "0a5f7d20-3a2c-4c8d-9e1f-2a6b7c8d9e10";
    public const string InstallationId = "install-first-activation-01";
    public const string CustomerReference = "customer-first-activation";
    public const string CompanyReference = "company-ref-first-activation";
    public const string AdminUserName = "first.admin";
    // Generated per run: no literal credential-shaped value lives in the repository.
    public static readonly string AdminPassword = "Aa1!" + Guid.NewGuid().ToString("N");

    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
}

[CollectionDefinition(ActivationHttp.CollectionName, DisableParallelization = true)]
public sealed class FirstActivationCollection;

/// <summary>Signed material of one test host.</summary>
public sealed class ActivationMaterial : IDisposable
{
    public ECDsa LicenseKey { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public ECDsa VendorProvisioningKey { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public ECDsa AcknowledgementKey { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public (LicenseEnvelope Envelope, LicensePayload Payload) SignLicense(
        string installationId = ActivationHttp.InstallationId,
        string licenseId = ActivationHttp.LicenseId,
        int sequence = 1,
        string companyReference = ActivationHttp.CompanyReference,
        params string[] subsidiaryCompanyReferences)
    {
        var payload = new LicensePayload(
            LicensePayload.CurrentFormatVersion, licenseId, installationId, "faranou-accounting",
            LicensePayload.KindPerpetual, DateTimeOffset.UtcNow.AddDays(-1), null, null, 0, sequence,
            new LicenseLimits(3, Array.Empty<string>()))
        {
            CompanyEntitlements = new[] { new CompanyLicenseEntitlement(companyReference, new[] { "finance" }, 5, []) }
                .Concat(subsidiaryCompanyReferences.Select(reference =>
                    new CompanyLicenseEntitlement(reference, new[] { "finance" }, 5, [])))
                .Cast<CompanyLicenseEntitlement?>()
                .ToArray()
        };
        return (SignPayload(CanonicalJson.SerializePayload(payload)), payload);
    }

    public LicenseEnvelope SignPayload(string payloadJson)
    {
        var signature = LicenseKey.SignData(
            Encoding.UTF8.GetBytes(payloadJson), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new LicenseEnvelope(
            1, "license-key-1", LicenseAlgorithms.EcdsaP256Sha256, payloadJson,
            Convert.ToBase64String(signature));
    }

    public CustomerProvisioningPackage SignPackage(
        string licenseId = ActivationHttp.LicenseId,
        int sequence = 1,
        string companyReference = ActivationHttp.CompanyReference,
        string installationId = ActivationHttp.InstallationId)
    {
        var now = DateTimeOffset.UtcNow;
        var payload = new CustomerProvisioningPayload(
            CustomerProvisioningPackageValidator.CompanyReferencePayloadSchemaVersion,
            Guid.NewGuid().ToString("D"), ActivationHttp.CustomerReference, installationId,
            "شرکت فعال‌سازی نخست", "independent", ActivationHttp.AdminUserName, new[] { "finance" },
            now.AddMinutes(-1), now.AddHours(2), Guid.NewGuid().ToString("N"),
            "سال مالی ۱۴۰۵", new DateOnly(2026, 3, 21), new DateOnly(2027, 3, 20), null,
            "first.admin@example.test", licenseId, sequence, companyReference);
        var json = CustomerProvisioningCanonicalJson.Serialize(payload);
        var signature = VendorProvisioningKey.SignData(
            Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new CustomerProvisioningPackage(
            CustomerProvisioningPackageValidator.CurrentFormatVersion, "vendor-key-1",
            LicenseAlgorithms.EcdsaP256Sha256, json, Convert.ToBase64String(signature));
    }

    public static OfflineRevocationListEnvelope Snapshot(DateTimeOffset? issuedAt = null, params string[] revoked)
    {
        var list = new OfflineRevocationList(
            OfflineRevocationListValidator.CurrentSchemaVersion, "list-1", 1,
            issuedAt ?? DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(30), revoked);
        return new OfflineRevocationListEnvelope(
            1, "revocation-key-1", LicenseAlgorithms.EcdsaP256Sha256,
            JsonSerializer.Serialize(list, ActivationHttp.Web), "c2ln");
    }

    /// <summary>A schema v6 package: no administrator, thirty days at most.</summary>
    public CustomerProvisioningPackage SignLocalAdministratorPackage(
        DateTimeOffset? issuedAt = null,
        string installationId = ActivationHttp.InstallationId,
        string customerReference = ActivationHttp.CustomerReference)
    {
        var issued = issuedAt ?? DateTimeOffset.UtcNow.AddMinutes(-1);
        var payload = new CustomerProvisioningPayload(
            CustomerProvisioningPackageValidator.LocalAdministratorPayloadSchemaVersion,
            Guid.NewGuid().ToString("D"), customerReference, installationId,
            "شرکت فعال‌سازی نخست", "independent", null, new[] { "finance" },
            issued, issued.AddDays(30), Guid.NewGuid().ToString("N"),
            "سال مالی ۱۴۰۵", new DateOnly(2026, 3, 21), new DateOnly(2027, 3, 20), null,
            null, ActivationHttp.LicenseId, 1, ActivationHttp.CompanyReference);
        var json = CustomerProvisioningCanonicalJson.Serialize(payload);
        var signature = VendorProvisioningKey.SignData(
            Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new CustomerProvisioningPackage(
            CustomerProvisioningPackageValidator.CurrentFormatVersion, "vendor-key-1",
            LicenseAlgorithms.EcdsaP256Sha256, json, Convert.ToBase64String(signature));
    }

    public string Bundle(
        LicenseEnvelope? envelope = null,
        CustomerProvisioningPackage? package = null,
        OfflineRevocationListEnvelope? snapshot = null)
    {
        envelope ??= SignLicense().Envelope;
        var bundle = new CustomerActivationBundle(
            CustomerActivationBundle.CurrentFormatVersion,
            JsonSerializer.Serialize(envelope, ActivationHttp.Web),
            snapshot ?? Snapshot(),
            new[] { package ?? SignPackage() });
        return JsonSerializer.Serialize(bundle, ActivationHttp.Web);
    }

    public void Dispose()
    {
        LicenseKey.Dispose();
        VendorProvisioningKey.Dispose();
        AcknowledgementKey.Dispose();
    }
}

public class ActivationFactory : FaranouApplicationFactory
{
    protected override bool UseActiveLicenseStateFixture => false;

    public ActivationMaterial Material { get; protected init; } = new();
    public InMemoryRevocationStore RevocationStore { get; } = new();
    public CapturedLogs Logs { get; } = new();
    public bool AcknowledgementSignerUnavailable { get; set; }

    protected virtual bool FirstActivationEnabled => true;
    protected virtual bool RegisterRevocationApplier => true;
    protected virtual string DeploymentMode => "Dedicated";
    protected virtual int ActivationPermitLimit => 100_000;

    /// <summary>
    /// D-171: the first-activation surface requires the one-time local bootstrap credential, so the
    /// test host writes it into a private directory (production keeps it next to the installation
    /// binding) and every local test browser presents it — exactly the flow of the operator's page.
    /// </summary>
    public string BootstrapTokenDirectory { get; } = Path.Combine(
        Path.GetTempPath(), "faranou-activation-bootstrap-" + Guid.NewGuid().ToString("N"));

    /// <summary>The current credential, or NULL while the file has not been created (surface off).</summary>
    public string? BootstrapToken
    {
        get
        {
            try
            {
                return File.ReadAllText(Path.Combine(BootstrapTokenDirectory, "activation-bootstrap-token.txt")).Trim();
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or ArgumentException or
                    System.Security.SecurityException or NotSupportedException)
            {
                return null;
            }
        }
    }

    protected override IDictionary<string, string?> Settings
    {
        get
        {
            var settings = new Dictionary<string, string?>(base.Settings)
            {
                ["Licensing:RuntimeGate:Enabled"] = "true",
                ["Licensing:DeploymentMode"] = DeploymentMode,
                ["Licensing:FirstActivation:Enabled"] = FirstActivationEnabled ? "true" : "false",
                ["Licensing:FirstActivation:BootstrapTokenDirectory"] = BootstrapTokenDirectory,
                ["Provisioning:InstallationId"] = ActivationHttp.InstallationId,
                ["Provisioning:CustomerReference"] = ActivationHttp.CustomerReference,
                ["Provisioning:CustomerBoundaryId"] = Guid.NewGuid().ToString("D"),
                ["Licensing:TrustedLicenseKeys:license-key-1"] =
                    Convert.ToBase64String(Material.LicenseKey.ExportSubjectPublicKeyInfo()),
                ["Provisioning:TrustedVendorKeys:vendor-key-1"] =
                    Convert.ToBase64String(Material.VendorProvisioningKey.ExportSubjectPublicKeyInfo()),
                [ConfigurationCustomerProvisioningAcknowledgementTrustStore.SectionPath + ":customer-ack-test-key"] =
                    Convert.ToBase64String(Material.AcknowledgementKey.ExportSubjectPublicKeyInfo()),
                ["RateLimiting:Activation:PermitLimit"] = ActivationPermitLimit.ToString(),
                ["RateLimiting:ActivationGlobal:PermitLimit"] = "100000",
            };
            return settings;
        }
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IStartupFilter>(new RemoteIpStartupFilter());
        services.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(Logs);
        services.RemoveAll<Faranou.Licensing.Contracts.IOfflineRevocationStateStore>();
        services.AddSingleton<Faranou.Licensing.Contracts.IOfflineRevocationStateStore>(RevocationStore);
        // Replace the production registration in every test host. When this fixture opts out of
        // the fake applier, it must exercise the explicit fail-closed implementation rather than
        // accidentally resolving the production applier against the deliberately unsigned fixture.
        services.RemoveAll<IActivationRevocationStep>();
        if (RegisterRevocationApplier)
            services.AddScoped<IActivationRevocationStep>(_ => new FakeRevocationStep(RevocationStore));
        else
            services.AddSingleton<IActivationRevocationStep, UnavailableActivationRevocationStep>();
        services.RemoveAll<ILocalInstallationKeyMetadataProvider>();
        services.AddScoped<ILocalInstallationKeyMetadataProvider, FakeKeyMetadataProvider>();
        services.RemoveAll<IInstallationIdentityProofVerifier>();
        services.AddScoped<IInstallationIdentityProofVerifier, FakeProofVerifier>();
        services.RemoveAll<ICustomerProvisioningAcknowledgementSigningProvider>();
        services.AddSingleton<ICustomerProvisioningAcknowledgementSigningProvider>(
            new LocalAckSigner(Material.AcknowledgementKey, () => AcknowledgementSignerUnavailable));
    }

    public async Task ResetAsync()
    {
        RevocationStore.Clear();
        using var scope = Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<Data.DatabaseContext>().Database;
        await DropDatabaseAsync(IntegrationDatabase.SqlServerConnectionString!);
        await database.MigrateAsync();
        await scope.ServiceProvider
            .GetRequiredService<Faranou.Modules.Trade.Infrastructure.Persistence.TradeDbContext>()
            .Database.MigrateAsync();
        // A completed activation consumed the one-time bootstrap credential and left its durable
        // consumption latch behind; the reset re-opens the bootstrap window (a fresh installation
        // state), so the latch and the file are cleared first and a fresh credential is created for
        // the local browsers of the next test (D-171). Without this, TryEnsure would correctly keep
        // refusing to issue a credential that was already consumed.
        if (FirstActivationEnabled)
        {
            var bootstrapToken = scope.ServiceProvider
                .GetRequiredService<Infrastructure.Licensing.FirstActivationBootstrapToken>();
            bootstrapToken.ResetForReopenedBootstrapWindow();
            Assert.True(bootstrapToken.TryEnsure());
        }
    }

    /// <summary>Idle pooled connections of another host of this collection must not block the drop.</summary>
    private static async Task DropDatabaseAsync(string connectionString)
    {
        var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString);
        var name = builder.InitialCatalog;
        builder.InitialCatalog = "master";
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "IF DB_ID(@name) IS NOT NULL BEGIN DECLARE @sql nvarchar(400) = N'ALTER DATABASE ' + QUOTENAME(@name) + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE ' + QUOTENAME(@name); EXEC sp_executesql @sql; END";
        command.Parameters.AddWithValue("@name", name);
        await command.ExecuteNonQueryAsync();
    }

    public HttpClient CreateLocalBrowser(string? remoteIp = null)
    {
        var client = CreateBrowser();
        // The surface's one-time bootstrap credential (D-171): the server wrote the token file at
        // startup (surface enabled), so a local browser presents it like the operator's page does.
        // Remote and forwarded requests are refused on locality before the credential is read.
        if (FirstActivationEnabled && BootstrapToken is { } bootstrapToken)
            client.DefaultRequestHeaders.Add(Infrastructure.Licensing.FirstActivationBootstrapToken.HeaderName, bootstrapToken);
        if (remoteIp is not null)
            client.DefaultRequestHeaders.Add(RemoteIpStartupFilter.Header, remoteIp);
        return client;
    }

    public async Task<(string Header, string Token)> GetAntiforgeryAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/v1/provisioning/enrollment/antiforgery");
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("headerName").GetString()!, body.GetProperty("requestToken").GetString()!);
    }

    public async Task<HttpResponseMessage> PostActivationAsync(
        HttpClient client, string bundleJson, bool consent = false, string? token = "auto", string? host = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/licensing/activation")
        {
            Content = JsonContent.Create(new { bundleJson, confirmSoftwareProviderRisk = consent })
        };
        if (token == "auto")
        {
            var (header, value) = await GetAntiforgeryAsync(client);
            request.Headers.Add(header, value);
        }
        else if (token is not null)
        {
            request.Headers.Add("X-XSRF-TOKEN", token);
        }

        if (host is not null)
            request.Headers.Host = host;
        return await client.SendAsync(request);
    }

    public static async Task<string?> ErrorCodeAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        try
        {
            return JsonDocument.Parse(text).RootElement.TryGetProperty("detail", out var detail) ? detail.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<(int Licenses, int Identities, int Users, int Companies, int Claims)> CountsAsync() =>
        await WithDatabaseAsync(async db => (
            await db.InstalledLicenses.CountAsync(),
            await db.InstallationIdentities.CountAsync(),
            await db.Users.CountAsync(),
            await db.Companies.CountAsync(),
            await db.ProvisioningRequestClaims.CountAsync()));

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            Material.Dispose();
        base.Dispose(disposing);
    }

    private sealed class RemoteIpStartupFilter : IStartupFilter
    {
        public const string Header = "X-Test-Remote-Ip";

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = context.Request.Headers.TryGetValue(Header, out var value)
                    ? System.Net.IPAddress.Parse(value.ToString())
                    : System.Net.IPAddress.Loopback;
                await nextMiddleware();
            });
            next(app);
        };
    }

    private sealed class FakeRevocationStep(InMemoryRevocationStore store) : IActivationRevocationStep
    {
        public async Task<ActivationRevocationStepResult> ApplyAsync(
            OfflineRevocationListEnvelope snapshot, CancellationToken cancellationToken)
        {
            var list = new OfflineRevocationList(1, "list-1", 1, DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow.AddDays(30), Array.Empty<string>());
            await store.TryApplyAsync(list, snapshot, "digest", cancellationToken);
            return ActivationRevocationStepResult.Applied();
        }

        public Task<ActivationRevocationStepResult> VerifyAsync(
            OfflineRevocationListEnvelope snapshot, CancellationToken cancellationToken) =>
            Task.FromResult(ActivationRevocationStepResult.Applied());
    }

    private sealed class FakeKeyMetadataProvider : ILocalInstallationKeyMetadataProvider
    {
        public Task<WindowsCngLicenseInstallationKeyProvisioningResult> ReadExistingAsync(
            string installationId, bool softwareProviderRiskConsentRecorded,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<WindowsCngLicenseInstallationKeyProvisioningResult>(
                new("key-name", "identity-key-1", WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                    LicenseInstallationKeyAssurance.HardwareTpm, new byte[] { 1, 2, 3 }, new string('b', 64),
                    new string('a', 64), false));
    }

    private sealed class FakeProofVerifier : IInstallationIdentityProofVerifier
    {
        public Task<InstallationIdentityProofStatus> VerifyAsync(
            Domain.InstallationIdentity identity, CancellationToken cancellationToken = default) =>
            Task.FromResult(InstallationIdentityProofStatus.Valid);
    }

    private sealed class LocalAckSigner(ECDsa key, Func<bool> unavailable) : ICustomerProvisioningAcknowledgementSigningProvider
    {
        public Task<CustomerProvisioningAcknowledgementSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalAcknowledgementUtf8, CancellationToken cancellationToken)
        {
            if (unavailable())
                return Task.FromResult(new CustomerProvisioningAcknowledgementSigningResult(
                    false, null, null, "provisioning_acknowledgement_signer_unavailable"));
            var signature = key.SignData(
                canonicalAcknowledgementUtf8.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return Task.FromResult(new CustomerProvisioningAcknowledgementSigningResult(
                true, "customer-ack-test-key", Convert.ToBase64String(signature), null));
        }
    }
}

public sealed class InMemoryRevocationStore : Faranou.Licensing.Contracts.IOfflineRevocationStateStore
{
    private OfflineRevocationState? _state;

    public void Clear() => _state = null;

    public Task<OfflineRevocationState?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(_state);

    public Task<bool> TryApplyAsync(
        OfflineRevocationList list, OfflineRevocationListEnvelope envelope, string snapshotDigest,
        CancellationToken cancellationToken = default)
    {
        _state = new OfflineRevocationState(
            list.Sequence, snapshotDigest, list.ExpiresAtUtc, new HashSet<string>(list.RevokedLicenseIds));
        return Task.FromResult(true);
    }
}

/// <summary>Host on the EF in-memory provider: no SQL Server needed (feature-off / switch tests answer before any DB access).</summary>
public class ActivationInMemoryFactory : ActivationFactory
{
    private readonly string _name = "activation-inmem-" + Guid.NewGuid().ToString("N");

    protected virtual IDictionary<string, string?> Extra => new Dictionary<string, string?>();

    protected override IDictionary<string, string?> Settings
    {
        get
        {
            var settings = new Dictionary<string, string?>(base.Settings);
            foreach (var pair in Extra)
                settings[pair.Key] = pair.Value;
            return settings;
        }
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.RemoveAll<DbContextOptions<Data.DatabaseContext>>();
        services.RemoveAll<Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsConfiguration<Data.DatabaseContext>>();
        services.AddDbContext<Data.DatabaseContext>(options => options.UseInMemoryDatabase(_name));
    }

    public override ValueTask InitializeAsync() => ValueTask.CompletedTask;
}

public sealed class ActivationOffInMemoryFactory : ActivationInMemoryFactory
{
    protected override bool FirstActivationEnabled => false;
}

public sealed class ActivationProxyInMemoryFactory : ActivationInMemoryFactory
{
    protected override IDictionary<string, string?> Extra => new Dictionary<string, string?>
    {
        ["ReverseProxy:KnownProxies:0"] = "10.0.0.5"
    };
}

public sealed class ActivationExpiredInMemoryFactory : ActivationInMemoryFactory
{
    protected override IDictionary<string, string?> Extra => new Dictionary<string, string?>
    {
        ["Licensing:FirstActivation:EnabledUntilUtc"] = DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O")
    };
}

public sealed class ActivationDisabledFactory : ActivationFactory
{
    protected override bool FirstActivationEnabled => false;
}

public sealed class ActivationNoApplierFactory : ActivationFactory
{
    protected override bool RegisterRevocationApplier => false;
}

public sealed class ActivationCloudFactory : ActivationFactory
{
    protected override string DeploymentMode => "Cloud";
}

public sealed class ActivationThrottledFactory : ActivationFactory
{
    protected override int ActivationPermitLimit => 2;
}

[Collection(ActivationHttp.CollectionName)]
public sealed class FirstActivationHttpTests : IClassFixture<ActivationFactory>
{
    private readonly ActivationFactory _factory;

    public FirstActivationHttpTests(ActivationFactory factory) => _factory = factory;

    private static void RequireSql() =>
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "FARANOU_TEST_SQLSERVER is required.");

    [Fact]
    public async Task PristineInstall_ValidBundle_Activates_ThenAuthenticationIsReachableAndAdminApisStayClosed()
    {
        RequireSql();
        await _factory.ResetAsync();
        var client = _factory.CreateLocalBrowser();

        // Unlicensed: HTML navigation goes to activation, the API keeps its JSON 503.
        var nav = new HttpRequestMessage(HttpMethod.Get, "/");
        nav.Headers.Add("Accept", "text/html");
        var navResponse = await client.SendAsync(nav);
        Assert.Equal(HttpStatusCode.Redirect, navResponse.StatusCode);
        Assert.Equal("/licensing/activation", navResponse.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/api/v1/session")).StatusCode);
        Assert.NotEqual(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/licensing/activation")).StatusCode);

        var bundle = _factory.Material.Bundle();
        var response = await _factory.PostActivationAsync(client, bundle);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        var body = JsonDocument.Parse(text).RootElement;
        Assert.False(body.GetProperty("alreadyActivated").GetBoolean());
        var company = body.GetProperty("companies")[0];
        var token = company.GetProperty("enrollmentToken").GetString();
        Assert.Equal(43, token!.Length);
        Assert.True(response.Headers.CacheControl!.NoStore);

        // No session / authentication cookie with power is created by activation.
        var cookies = response.Headers.TryGetValues("Set-Cookie", out var values) ? string.Join(';', values) : "";
        Assert.DoesNotContain("Faranou", cookies.Replace("Antiforgery", ""), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/session")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/admin/users")).StatusCode);

        // Same bundle again while the admin is pending: idempotent, no new token.
        var again = await _factory.PostActivationAsync(client, bundle);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var againBody = JsonDocument.Parse(await again.Content.ReadAsStringAsync()).RootElement;
        Assert.True(againBody.GetProperty("alreadyActivated").GetBoolean());

        // Set the first admin password (existing endpoint), then activation is closed for good.
        var (header, antiforgery) = await _factory.GetAntiforgeryAsync(client);
        var complete = new HttpRequestMessage(HttpMethod.Post, "/api/v1/provisioning/enrollment/complete")
        {
            Content = JsonContent.Create(new
            {
                username = ActivationHttp.AdminUserName,
                enrollmentToken = token,
                newPassword = ActivationHttp.AdminPassword
            })
        };
        complete.Headers.Add(header, antiforgery);
        var completeResponse = await client.SendAsync(complete);
        Assert.True(completeResponse.StatusCode == HttpStatusCode.NoContent, await completeResponse.Content.ReadAsStringAsync());

        var closed = await _factory.PostActivationAsync(client, bundle);
        Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode);
        Assert.Equal("activation_closed", await ActivationFactory.ErrorCodeAsync(closed));

        // Later runs: license validated locally, login reachable without any import request.
        var login = await client.GetAsync("/Account/Login");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        // The bootstrap window is closed now (the credential was consumed), so the state answers
        // the minimal phase-free payload and the fallback page stays reachable without a token.
        var state = JsonDocument.Parse(await (await client.GetAsync("/api/v1/licensing/activation/state"))
            .Content.ReadAsStringAsync()).RootElement;
        Assert.True(state.GetProperty("bootstrapWindowClosed").GetBoolean());

        // Anonymous status no longer leaks license identifiers.
        var status = await (await client.GetAsync("/api/v1/licensing/status")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(ActivationHttp.LicenseId, status, StringComparison.Ordinal);
        Assert.DoesNotContain(ActivationHttp.CompanyReference, status, StringComparison.Ordinal);
        Assert.Equal("active", JsonDocument.Parse(status).RootElement.GetProperty("state").GetString());

        // Audit rows exist and carry no secret.
        var audit = await _factory.WithDatabaseAsync(db => db.SecurityAuditEvents
            .Where(item => item.EventType == "InstallationActivationApplied").ToListAsync());
        Assert.Single(audit);
        Assert.DoesNotContain(token, audit[0].DetailsJson!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnrollmentComplete_Failure_AnswersStructuredBodyWithServerCorrelationId()
    {
        RequireSql();
        await _factory.ResetAsync();
        var client = _factory.CreateLocalBrowser();
        var bundle = _factory.Material.Bundle();
        var response = await _factory.PostActivationAsync(client, bundle);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var token = body.GetProperty("companies")[0].GetProperty("enrollmentToken").GetString()!;

        // Consume the one-time enrollment token (success path, asserted elsewhere).
        var (header, antiforgery) = await _factory.GetAntiforgeryAsync(client);
        var complete = new HttpRequestMessage(HttpMethod.Post, "/api/v1/provisioning/enrollment/complete")
        {
            Content = JsonContent.Create(new
            {
                username = ActivationHttp.AdminUserName,
                enrollmentToken = token,
                newPassword = ActivationHttp.AdminPassword
            })
        };
        complete.Headers.Add(header, antiforgery);
        var success = await client.SendAsync(complete);
        Assert.True(success.StatusCode == HttpStatusCode.NoContent, await success.Content.ReadAsStringAsync());

        // A repeat with the now-consumed token is a handled failure: the response carries the
        // stable snake_case code, the server-generated 32-hex correlation id shared with the
        // request log line, and the fixed Persian title — never the raw body or the token.
        var (header2, antiforgery2) = await _factory.GetAntiforgeryAsync(client);
        var repeat = new HttpRequestMessage(HttpMethod.Post, "/api/v1/provisioning/enrollment/complete")
        {
            Content = JsonContent.Create(new
            {
                username = ActivationHttp.AdminUserName,
                enrollmentToken = token,
                newPassword = ActivationHttp.AdminPassword
            })
        };
        repeat.Headers.Add(header2, antiforgery2);
        var repeatResponse = await client.SendAsync(repeat);
        Assert.Equal(HttpStatusCode.BadRequest, repeatResponse.StatusCode);
        var raw = await repeatResponse.Content.ReadAsStringAsync();
        var failure = JsonDocument.Parse(raw).RootElement;
        Assert.Equal("enrollment_invalid", failure.GetProperty("detail").GetString());
        Assert.Equal("enrollment_invalid", failure.GetProperty("errorCode").GetString());
        var correlationId = failure.GetProperty("correlationId").GetString()!;
        Assert.Equal(32, correlationId.Length);
        Assert.Matches("^[0-9a-f]{32}$", correlationId);
        Assert.Equal("business_validation", failure.GetProperty("category").GetString());
        Assert.Equal("low", failure.GetProperty("severity").GetString());
        Assert.False(failure.GetProperty("isRetryable").GetBoolean());
        Assert.Equal("فعال‌سازی حساب مدیر انجام نشد.", failure.GetProperty("title").GetString());
        Assert.Equal("فعال‌سازی حساب مدیر انجام نشد.", failure.GetProperty("userMessage").GetString());
        Assert.Equal("نام کاربری و توکن را بررسی کنید.", failure.GetProperty("suggestedAction").GetString());
        Assert.Equal("Server", failure.GetProperty("source").GetString());
        Assert.Matches("^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$", failure.GetProperty("timestamp").GetString()!);
        Assert.Equal(repeatResponse.Headers.GetValues("X-Correlation-Id").Single(), correlationId);
        Assert.DoesNotContain(token, raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InfrastructureMaster_WithoutNameIdentifier_CanImportAndSeesLicenseDetail()
    {
        RequireSql();
        await _factory.ResetAsync();
        var client = _factory.CreateLocalBrowser();
        var envelope = _factory.Material.SignLicense().Envelope;
        var activation = await _factory.PostActivationAsync(client, _factory.Material.Bundle(envelope));
        Assert.Equal(HttpStatusCode.OK, activation.StatusCode);

        var login = await Browser.PostLoginAsync(client, "faranou-test-master", "Faranou-Test-Master-Password-1");
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);

        var (header, token) = await _factory.GetAntiforgeryAsync(client);
        var import = new HttpRequestMessage(HttpMethod.Post, "/api/v1/licensing/import")
        {
            Content = JsonContent.Create(new { envelopeJson = JsonSerializer.Serialize(envelope, ActivationHttp.Web) })
        };
        import.Headers.Add(header, token);
        var importResponse = await client.SendAsync(import);
        Assert.True(importResponse.StatusCode == HttpStatusCode.OK, await importResponse.Content.ReadAsStringAsync());
        Assert.True(JsonDocument.Parse(await importResponse.Content.ReadAsStringAsync())
            .RootElement.GetProperty("alreadyInstalled").GetBoolean());

        var status = await (await client.GetAsync("/api/v1/licensing/status")).Content.ReadAsStringAsync();
        Assert.Contains(ActivationHttp.LicenseId, status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OtherInstallationId_IsRejectedWithoutAnyWrite()
    {
        RequireSql();
        await _factory.ResetAsync();
        var client = _factory.CreateLocalBrowser();
        var foreign = _factory.Material.SignLicense(installationId: "some-other-installation").Envelope;

        var response = await _factory.PostActivationAsync(client, _factory.Material.Bundle(foreign));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal((0, 0, 0, 0, 0), await _factory.CountsAsync());
    }

    [Fact]
    public async Task TamperedPayload_IsRejectedWithoutAnyWrite()
    {
        RequireSql();
        await _factory.ResetAsync();
        var client = _factory.CreateLocalBrowser();
        var envelope = _factory.Material.SignLicense().Envelope;
        var tampered = envelope with { PayloadJson = envelope.PayloadJson.Replace("\"sequence\":1", "\"sequence\":9") };

        var response = await _factory.PostActivationAsync(client, _factory.Material.Bundle(tampered));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("signature_invalid", await ActivationFactory.ErrorCodeAsync(response));
        Assert.Equal((0, 0, 0, 0, 0), await _factory.CountsAsync());
    }

    [Fact]
    public async Task PackageOfAnotherLicense_IsBindingMismatch_AndWritesNothing()
    {
        RequireSql();
        await _factory.ResetAsync();
        var client = _factory.CreateLocalBrowser();
        var package = _factory.Material.SignPackage(licenseId: "11111111-2222-4333-8444-555555555555");

        var response = await _factory.PostActivationAsync(client, _factory.Material.Bundle(package: package));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("activation_binding_mismatch", await ActivationFactory.ErrorCodeAsync(response));
        Assert.Equal((0, 0, 0, 0, 0), await _factory.CountsAsync());
    }

    [Fact]
    public async Task SnapshotOlderThanLicense_IsRejected()
    {
        RequireSql();
        await _factory.ResetAsync();
        var client = _factory.CreateLocalBrowser();
        var bundle = _factory.Material.Bundle(snapshot: ActivationMaterial.Snapshot(DateTimeOffset.UtcNow.AddDays(-30)));

        var response = await _factory.PostActivationAsync(client, bundle);

        Assert.Equal("activation_snapshot_older_than_license", await ActivationFactory.ErrorCodeAsync(response));
        Assert.Equal((0, 0, 0, 0, 0), await _factory.CountsAsync());
    }

    [Fact]
    public async Task DifferentLicenseWhileAdminPending_NeverReplaces()
    {
        RequireSql();
        await _factory.ResetAsync();
        var client = _factory.CreateLocalBrowser();
        Assert.Equal(HttpStatusCode.OK, (await _factory.PostActivationAsync(client, _factory.Material.Bundle())).StatusCode);

        var newer = _factory.Material.SignLicense(sequence: 2).Envelope;
        var package = _factory.Material.SignPackage(sequence: 2);
        var response = await _factory.PostActivationAsync(client, _factory.Material.Bundle(newer, package));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("activation_closed", await ActivationFactory.ErrorCodeAsync(response));
        Assert.Equal(1, (await _factory.CountsAsync()).Licenses);
    }

    [Fact]
    public async Task LegalCustomer_LicenseEntitlingSubsidiaries_ActivatesOnlyTheCompaniesWithAPackage()
    {
        RequireSql();
        await _factory.ResetAsync();
        var client = _factory.CreateLocalBrowser();
        // The license entitles the main company AND two subsidiaries; the bundle carries a package for the main company only.
        var (envelope, _) = _factory.Material.SignLicense(
            subsidiaryCompanyReferences: ["company-ref-subsidiary-1", "company-ref-subsidiary-2"]);

        var response = await _factory.PostActivationAsync(client, _factory.Material.Bundle(envelope));

        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        var companies = JsonDocument.Parse(text).RootElement.GetProperty("companies");
        Assert.Equal(1, companies.GetArrayLength());
        // Buying the software never creates or activates the subsidiaries by itself.
        Assert.Equal(1, (await _factory.CountsAsync()).Companies);
    }

    [Fact]
    public async Task IndividualScopePayload_IsRejectedBeforeAnyWrite()
    {
        RequireSql();
        await _factory.ResetAsync();
        var client = _factory.CreateLocalBrowser();
        var payload = new LicensePayload(
            3, "22222222-2222-4333-8444-555555555555", ActivationHttp.InstallationId, "faranou-accounting", LicensePayload.KindPerpetual,
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(-1), null, 0, 1,
            new LicenseLimits(3, Array.Empty<string>()))
        {
            DeploymentModel = LicenseDeploymentModels.Dedicated,
            CompanyEntitlements = Array.Empty<CompanyLicenseEntitlement?>(),
            Subjects = new LicenseSubjectEntitlement?[]
            {
                new LicenseSubjectEntitlement(
                    "subject-1", LicenseSubjectKinds.Individual, new[] { "finance" },
                    new LicenseModuleTerm?[]
                    {
                        new LicenseModuleTerm("finance")
                        {
                            SupportUntil = LicenseOptionalDate.Null,
                            UpdatesUntil = LicenseOptionalDate.Null
                        }
                    },
                    Array.Empty<LicenseFeatureEntitlement?>())
            }
        };
        var envelope = _factory.Material.SignPayload(CanonicalJson.SerializePayload(payload));

        var response = await _factory.PostActivationAsync(client, _factory.Material.Bundle(envelope));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("activation_individual_scope_not_supported", await ActivationFactory.ErrorCodeAsync(response));
        Assert.Equal((0, 0, 0, 0, 0), await _factory.CountsAsync());
    }

    [Fact]
    public async Task OversizedBody_Is413()
    {
        RequireSql();
        await _factory.ResetAsync();
        var client = _factory.CreateLocalBrowser();

        var response = await _factory.PostActivationAsync(client, new string('x', 1_200_000));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("activation_payload_too_large", await ActivationFactory.ErrorCodeAsync(response));
    }

    [Fact]
    public async Task MissingOrBadAntiforgery_Is400()
    {
        RequireSql();
        await _factory.ResetAsync();
        var client = _factory.CreateLocalBrowser();
        var bundle = _factory.Material.Bundle();

        Assert.Equal(HttpStatusCode.BadRequest, (await _factory.PostActivationAsync(client, bundle, token: null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _factory.PostActivationAsync(client, bundle, token: "forged")).StatusCode);
        Assert.Equal((0, 0, 0, 0, 0), await _factory.CountsAsync());
    }

    [Fact]
    public async Task NonLoopbackPeer_AndForgedHost_AreForbidden()
    {
        RequireSql();
        await _factory.ResetAsync();
        var bundle = _factory.Material.Bundle();

        var remote = _factory.CreateLocalBrowser("203.0.113.9");
        var remoteResponse = await _factory.PostActivationAsync(remote, bundle);
        Assert.Equal(HttpStatusCode.Forbidden, remoteResponse.StatusCode);
        Assert.Equal("activation_local_only", await ActivationFactory.ErrorCodeAsync(remoteResponse));

        var local = _factory.CreateLocalBrowser();
        var hostResponse = await _factory.PostActivationAsync(local, bundle, host: "evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, hostResponse.StatusCode);
        Assert.Equal((0, 0, 0, 0, 0), await _factory.CountsAsync());
    }

    [Fact]
    public async Task ConcurrentRequests_ExactlyOneWins()
    {
        RequireSql();
        await _factory.ResetAsync();
        var bundle = _factory.Material.Bundle();

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            var client = _factory.CreateLocalBrowser();
            var response = await _factory.PostActivationAsync(client, bundle);
            return (response.StatusCode, Text: await response.Content.ReadAsStringAsync());
        }));

        var tokens = responses.Count(item => item.StatusCode == HttpStatusCode.OK &&
            JsonDocument.Parse(item.Text).RootElement.GetProperty("companies")[0].GetProperty("enrollmentToken").ValueKind
                == JsonValueKind.String);
        Assert.Equal(1, tokens);
        Assert.All(responses.Where(item => item.StatusCode != HttpStatusCode.OK),
            item => Assert.Equal(HttpStatusCode.Conflict, item.StatusCode));
        var counts = await _factory.CountsAsync();
        Assert.Equal(1, counts.Licenses);
        Assert.Equal(1, counts.Claims);
    }

    [Fact]
    public async Task LoopbackPeer_WithForwardedHeaders_IsForbidden()
    {
        RequireSql();
        await _factory.ResetAsync();
        var bundle = _factory.Material.Bundle();
        foreach (var (name, value) in new[] { ("X-Forwarded-For", "203.0.113.9"), ("Forwarded", "for=203.0.113.9") })
        {
            var client = _factory.CreateLocalBrowser();
            var (header, token) = await _factory.GetAntiforgeryAsync(client);
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/licensing/activation")
            {
                Content = JsonContent.Create(new { bundleJson = bundle })
            };
            request.Headers.Add(header, token);
            request.Headers.Add(name, value);
            var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        Assert.Equal((0, 0, 0, 0, 0), await _factory.CountsAsync());
    }

    [Fact]
    public async Task NonLocalState_RevealsOnlyLocalClientFalse()
    {
        RequireSql();
        await _factory.ResetAsync();
        var client = _factory.CreateLocalBrowser("203.0.113.9");

        var text = await (await client.GetAsync("/api/v1/licensing/activation/state")).Content.ReadAsStringAsync();

        Assert.Equal("{\"localClient\":false}", text);
    }

    [Fact]
    public async Task LocalRequest_WithoutTheBootstrapCredential_IsRefused()
    {
        RequireSql();
        await _factory.ResetAsync();
        using var client = _factory.CreateBrowser();

        // Loopback alone is not the trust boundary — a same-host forwarder looks identical — so
        // without the one-time credential every first-activation call is refused, revealing
        // nothing, before the limiter and before any body is read (D-171).
        var state = await client.GetAsync("/api/v1/licensing/activation/state");
        Assert.Equal(HttpStatusCode.Forbidden, state.StatusCode);
        Assert.Equal("activation_bootstrap_required", await ActivationFactory.ErrorCodeAsync(state));

        var wrong = new HttpRequestMessage(HttpMethod.Get, "/api/v1/licensing/activation/state");
        wrong.Headers.Add(Infrastructure.Licensing.FirstActivationBootstrapToken.HeaderName, new string('0', 32));
        using var wrongResponse = await client.SendAsync(wrong);
        Assert.Equal(HttpStatusCode.Forbidden, wrongResponse.StatusCode);
        Assert.Equal("activation_bootstrap_required", await ActivationFactory.ErrorCodeAsync(wrongResponse));

        var inspect = new HttpRequestMessage(HttpMethod.Post, "/api/v1/licensing/activation/inspect")
        {
            Content = JsonContent.Create(new { bundleJson = _factory.Material.Bundle() })
        };
        using var inspectResponse = await client.SendAsync(inspect);
        Assert.Equal(HttpStatusCode.Forbidden, inspectResponse.StatusCode);
        Assert.Equal("activation_bootstrap_required", await ActivationFactory.ErrorCodeAsync(inspectResponse));

        Assert.Equal((0, 0, 0, 0, 0), await _factory.CountsAsync());
    }

    [Fact]
    public async Task ConsumedBootstrapCredential_IsNotResurrectedByTheNextEnsure()
    {
        RequireSql();
        await _factory.ResetAsync();
        var token = Assert.IsType<string>(_factory.BootstrapToken);
        // A completed administrator activation consumes the credential.
        _factory.Services.GetRequiredService<Infrastructure.Licensing.FirstActivationBootstrapToken>().Consume();

        // The window is still open (no administrator yet), yet the spent value is dead: the state
        // and every POST answer "credential required" instead of reviving it from the leftover file.
        using var client = _factory.CreateBrowser();
        var stale = new HttpRequestMessage(HttpMethod.Get, "/api/v1/licensing/activation/state");
        stale.Headers.Add(Infrastructure.Licensing.FirstActivationBootstrapToken.HeaderName, token);
        using var staleState = await client.SendAsync(stale);
        Assert.Equal(HttpStatusCode.Forbidden, staleState.StatusCode);
        Assert.Equal("activation_bootstrap_required", await ActivationFactory.ErrorCodeAsync(staleState));

        // The next request (and a restart, which creates a new instance) must not mint or reload a
        // credential: the durable latch refuses before the file can be read again.
        _factory.Services.GetRequiredService<Infrastructure.Licensing.FirstActivationBootstrapToken>().TryEnsure();
        Assert.Null(_factory.BootstrapToken);
        var replay = new HttpRequestMessage(HttpMethod.Post, "/api/v1/licensing/activation")
        {
            Content = JsonContent.Create(new { bundleJson = _factory.Material.Bundle() })
        };
        replay.Headers.Add(Infrastructure.Licensing.FirstActivationBootstrapToken.HeaderName, token);
        using var post = await client.SendAsync(replay);
        Assert.Equal(HttpStatusCode.Forbidden, post.StatusCode);
        Assert.Equal("activation_bootstrap_required", await ActivationFactory.ErrorCodeAsync(post));
        Assert.Equal((0, 0, 0, 0, 0), await _factory.CountsAsync());
    }

    [Fact]
    public async Task ClosedWindow_IsRefusedBeforeAntiforgeryAndBody()
    {
        RequireSql();
        await _factory.ResetAsync();
        // History closes the bootstrap window (no license, but a user exists).
        await _factory.WithDatabaseAsync(async db => await TestData.AddUserAsync(db));

        using var client = _factory.CreateLocalBrowser();
        // No antiforgery header and a non-JSON body: if the guard order were wrong this would be
        // 400 (antiforgery) or 415 (content type) instead of the phase refusal, and the request
        // would have consumed the shared limiter first.
        using var response = await client.PostAsync("/api/v1/licensing/activation",
            new StringContent("not-json", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("activation_closed", await ActivationFactory.ErrorCodeAsync(response));

        using var inspect = await client.PostAsync("/api/v1/licensing/activation/inspect",
            new StringContent("not-json", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.Conflict, inspect.StatusCode);
        Assert.Equal("activation_closed", await ActivationFactory.ErrorCodeAsync(inspect));
    }

    [Fact]
    public async Task NonJsonContentType_Is415_BeforeAntiforgery()
    {
        RequireSql();
        await _factory.ResetAsync();
        var client = _factory.CreateLocalBrowser();
        var response = await client.PostAsync("/api/v1/licensing/activation", new StringContent("x", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task UserAccount_IsForbiddenOnImportAndIdentityEnroll()
    {
        RequireSql();
        await _factory.ResetAsync();
        var client = _factory.CreateLocalBrowser();
        Assert.Equal(HttpStatusCode.OK, (await _factory.PostActivationAsync(client, _factory.Material.Bundle())).StatusCode);
        var user = await _factory.WithDatabaseAsync(db => TestData.AddUserAsync(db));
        await Browser.SignInAsync(client, user);

        var (header, token) = await _factory.GetAntiforgeryAsync(client);
        foreach (var path in new[] { "/api/v1/licensing/import", "/api/v1/licensing/installation-identity/enroll" })
        {
            var request = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = JsonContent.Create(new { envelopeJson = "{}", confirmSoftwareProviderRisk = true })
            };
            request.Headers.Add(header, token);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(request)).StatusCode);
        }
    }

    [Fact]
    public async Task StateEndpoint_ReportsPhase_WithoutLicenseDetail()
    {
        RequireSql();
        await _factory.ResetAsync();
        var client = _factory.CreateLocalBrowser();

        var text = await (await client.GetAsync("/api/v1/licensing/activation/state")).Content.ReadAsStringAsync();

        var state = JsonDocument.Parse(text).RootElement;
        Assert.Equal("unlicensed", state.GetProperty("phase").GetString());
        Assert.True(state.GetProperty("localClient").GetBoolean());
        Assert.DoesNotContain("licenseId", text, StringComparison.OrdinalIgnoreCase);
    }
}

[Collection(ActivationHttp.CollectionName)]
public sealed class FirstActivationDisabledHttpTests : IClassFixture<ActivationDisabledFactory>
{
    private readonly ActivationDisabledFactory _factory;

    public FirstActivationDisabledHttpTests(ActivationDisabledFactory factory) => _factory = factory;

    [Fact]
    public async Task FeatureOff_Answers404_AndStillRoutesBrowsersToTheActivationPage()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "FARANOU_TEST_SQLSERVER is required.");
        await _factory.ResetAsync();
        var client = _factory.CreateLocalBrowser();

        // The anonymous activation API stays fail-closed (D-142): 404 while the feature is off.
        var post = await _factory.PostActivationAsync(client, _factory.Material.Bundle(), token: null);
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/licensing/activation/state")).StatusCode);

        // The gate routing contract is independent of the feature switch: an unlicensed
        // installation must never answer a browser navigation with a raw JSON denial, so the
        // browser is sent to the activation page (which renders the Infrastructure import screen
        // because the state endpoint above is closed).
        var nav = new HttpRequestMessage(HttpMethod.Get, "/");
        nav.Headers.Add("Accept", "text/html");
        using var navResponse = await client.SendAsync(nav);
        Assert.Equal(HttpStatusCode.Redirect, navResponse.StatusCode);
        Assert.Equal("/licensing/activation", navResponse.Headers.Location!.OriginalString);
        Assert.True(navResponse.Headers.CacheControl!.NoStore);
        Assert.NotEqual(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/licensing/activation")).StatusCode);

        // The redirect opened no activation path at all.
        Assert.Equal((0, 0, 0, 0, 0), await _factory.CountsAsync());
    }
}

[Collection(ActivationHttp.CollectionName)]
public sealed class FirstActivationFailClosedHttpTests : IClassFixture<ActivationNoApplierFactory>
{
    private readonly ActivationNoApplierFactory _factory;

    public FirstActivationFailClosedHttpTests(ActivationNoApplierFactory factory) => _factory = factory;

    [Fact]
    public async Task WithoutRealRevocationApplier_ActivationFailsClosedWith503()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "FARANOU_TEST_SQLSERVER is required.");
        await _factory.ResetAsync();
        Assert.IsType<UnavailableActivationRevocationStep>(
            _factory.Services.GetRequiredService<IActivationRevocationStep>());
        var client = _factory.CreateLocalBrowser();

        var response = await _factory.PostActivationAsync(client, _factory.Material.Bundle());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("offline_revocation_unavailable", await ActivationFactory.ErrorCodeAsync(response));
        var counts = await _factory.CountsAsync();
        Assert.Equal(0, counts.Licenses);
        Assert.Equal(0, counts.Identities);
    }
}

[Collection(ActivationHttp.CollectionName)]
public sealed class FirstActivationCloudHttpTests : IClassFixture<ActivationCloudFactory>
{
    private readonly ActivationCloudFactory _factory;

    public FirstActivationCloudHttpTests(ActivationCloudFactory factory) => _factory = factory;

    [Fact]
    public async Task Cloud_IsControlledBlocked()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "FARANOU_TEST_SQLSERVER is required.");
        await _factory.ResetAsync();
        var client = _factory.CreateLocalBrowser();

        var response = await _factory.PostActivationAsync(client, _factory.Material.Bundle());

        Assert.Equal(HttpStatusCode.NotImplemented, response.StatusCode);
        Assert.Equal("activation_cloud_blocked", await ActivationFactory.ErrorCodeAsync(response));
        Assert.Equal((0, 0, 0, 0, 0), await _factory.CountsAsync());
    }
}

[Collection(ActivationHttp.CollectionName)]
public sealed class FirstActivationRateLimitHttpTests : IClassFixture<ActivationThrottledFactory>
{
    private readonly ActivationThrottledFactory _factory;

    public FirstActivationRateLimitHttpTests(ActivationThrottledFactory factory) => _factory = factory;

    [Fact]
    public async Task PerAddressLimit_Returns429()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "FARANOU_TEST_SQLSERVER is required.");
        var client = _factory.CreateLocalBrowser();

        var codes = new List<HttpStatusCode>();
        for (var attempt = 0; attempt < 4; attempt++)
            codes.Add((await client.GetAsync("/api/v1/licensing/activation/state")).StatusCode);

        Assert.Contains(HttpStatusCode.TooManyRequests, codes);
        Assert.Equal(HttpStatusCode.OK, codes[0]);
    }
}

[Collection(ActivationHttp.CollectionName)]
public sealed class FirstActivationOffNoSqlHttpTests : IClassFixture<ActivationOffInMemoryFactory>
{
    private readonly ActivationOffInMemoryFactory _factory;

    public FirstActivationOffNoSqlHttpTests(ActivationOffInMemoryFactory factory) => _factory = factory;

    [Fact]
    public async Task FeatureOff_Answers404_WithoutSqlServer_AndTheGateStillRoutesBrowsersToActivation()
    {
        var client = _factory.CreateLocalBrowser();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/licensing/activation/state")).StatusCode);
        var post = await client.PostAsJsonAsync("/api/v1/licensing/activation", new { bundleJson = "{}" });
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);

        // Routing contract independent of the feature switch: browsers are never stranded on the
        // raw JSON denial; the page renders its safe fallback instead of the anonymous flow.
        var nav = new HttpRequestMessage(HttpMethod.Get, "/Account/Login");
        nav.Headers.Add("Accept", "text/html");
        using var navResponse = await client.SendAsync(nav);
        Assert.Equal(HttpStatusCode.Redirect, navResponse.StatusCode);
        Assert.Equal("/licensing/activation", navResponse.Headers.Location!.OriginalString);
        Assert.True(navResponse.Headers.CacheControl!.NoStore);
    }
}

[Collection(ActivationHttp.CollectionName)]
public sealed class FirstActivationHistoryNoSqlHttpTests : IClassFixture<ActivationInMemoryFactory>
{
    private readonly ActivationInMemoryFactory _factory;

    public FirstActivationHistoryNoSqlHttpTests(ActivationInMemoryFactory factory) => _factory = factory;

    /// <summary>
    /// An installation with history (a user exists) must never re-enter the anonymous bootstrap,
    /// even while it currently has no usable license row: the phase rule keeps the activation
    /// closed, the state endpoint reports completed, and the gate still routes browsers to the
    /// activation page where no anonymous flow can appear.
    /// </summary>
    [Fact]
    public async Task InstallWithHistory_IsNeverReAdmittedToAnonymousBootstrap()
    {
        await _factory.WithDatabaseAsync(async db => await TestData.AddUserAsync(db));
        var client = _factory.CreateLocalBrowser();

        var state = JsonDocument.Parse(await (await client.GetAsync("/api/v1/licensing/activation/state"))
            .Content.ReadAsStringAsync()).RootElement;
        // The bootstrap window is closed (history exists), so the phase-free minimal payload answers
        // and the fallback page remains reachable; the anonymous POST stays closed by the phase rule.
        Assert.True(state.GetProperty("bootstrapWindowClosed").GetBoolean());

        // A structurally valid (fully signed) bundle is still refused by the phase rule and writes nothing.
        var post = await _factory.PostActivationAsync(client, _factory.Material.Bundle());
        Assert.Equal(HttpStatusCode.Conflict, post.StatusCode);
        Assert.Contains("activation_closed", await post.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // The browser routing stays on the activation page contract without widening the bootstrap.
        var nav = new HttpRequestMessage(HttpMethod.Get, "/");
        nav.Headers.Add("Accept", "text/html");
        using var navResponse = await client.SendAsync(nav);
        Assert.Equal(HttpStatusCode.Redirect, navResponse.StatusCode);
        Assert.Equal("/licensing/activation", navResponse.Headers.Location!.OriginalString);
    }
}

[Collection(ActivationHttp.CollectionName)]
public sealed class FirstActivationProxyGuardNoSqlHttpTests : IClassFixture<ActivationProxyInMemoryFactory>
{
    private readonly ActivationProxyInMemoryFactory _factory;

    public FirstActivationProxyGuardNoSqlHttpTests(ActivationProxyInMemoryFactory factory) => _factory = factory;

    [Fact]
    public async Task ConfiguredReverseProxy_SwitchesTheFeatureOffEvenWhenEnabled_AndKeepsRoutingSafe()
    {
        var client = _factory.CreateLocalBrowser();

        // M-1: the anonymous activation surface is suppressed behind a reverse proxy (404).
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/licensing/activation/state")).StatusCode);
        var post = await client.PostAsJsonAsync("/api/v1/licensing/activation", new { bundleJson = "{}" });
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);

        // The browser routing stays safe: the activation page is shown (never a raw JSON denial),
        // while no anonymous bootstrap endpoint is reachable through the proxy configuration.
        var nav = new HttpRequestMessage(HttpMethod.Get, "/");
        nav.Headers.Add("Accept", "text/html");
        using var navResponse = await client.SendAsync(nav);
        Assert.Equal(HttpStatusCode.Redirect, navResponse.StatusCode);
        Assert.Equal("/licensing/activation", navResponse.Headers.Location!.OriginalString);
        Assert.True(navResponse.Headers.CacheControl!.NoStore);
    }
}

[Collection(ActivationHttp.CollectionName)]
public sealed class FirstActivationExpiryNoSqlHttpTests : IClassFixture<ActivationExpiredInMemoryFactory>
{
    private readonly ActivationExpiredInMemoryFactory _factory;

    public FirstActivationExpiryNoSqlHttpTests(ActivationExpiredInMemoryFactory factory) => _factory = factory;

    [Fact]
    public async Task ExpiredEnabledUntilUtc_Answers404()
    {
        var client = _factory.CreateLocalBrowser();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/licensing/activation/state")).StatusCode);
    }
}

public sealed class InfrastructureActorResolutionTests
{
    private static System.Security.Claims.ClaimsPrincipal Principal(string? accountKind, params string[] nameIds)
    {
        var claims = new List<System.Security.Claims.Claim>();
        if (accountKind is not null)
            claims.Add(new System.Security.Claims.Claim("AccountKind", accountKind));
        claims.AddRange(nameIds.Select(id => new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, id)));
        return new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(claims, "test"));
    }

    [Fact]
    public void Master_WithoutNameIdentifier_ResolvesToNullActor()
    {
        Assert.True(Server.Api.ApiEndpoints.TryResolveInfrastructureActor(Principal("Infrastructure"), out var actor));
        Assert.Null(actor);
    }

    [Fact]
    public void Infrastructure_WithValidGuid_ResolvesToThatActor()
    {
        var id = Guid.NewGuid();
        Assert.True(Server.Api.ApiEndpoints.TryResolveInfrastructureActor(Principal("Infrastructure", id.ToString()), out var actor));
        Assert.Equal(id, actor);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("")]
    public void Infrastructure_WithInvalidNameIdentifier_IsRefused(string value)
    {
        Assert.False(Server.Api.ApiEndpoints.TryResolveInfrastructureActor(Principal("Infrastructure", value), out var actor));
        Assert.Null(actor);
    }

    [Fact]
    public void Infrastructure_WithMultipleNameIdentifiers_UsesTheFirstValidatedOne()
    {
        var first = Guid.NewGuid();
        Assert.True(Server.Api.ApiEndpoints.TryResolveInfrastructureActor(
            Principal("Infrastructure", first.ToString(), Guid.NewGuid().ToString()), out var actor));
        Assert.Equal(first, actor);
        Assert.False(Server.Api.ApiEndpoints.TryResolveInfrastructureActor(
            Principal("Infrastructure", "garbage", Guid.NewGuid().ToString()), out _));
    }

    [Theory]
    [InlineData("User")]
    [InlineData("")]
    [InlineData(null)]
    public void NonInfrastructureAccount_IsNeverResolved(string? kind)
    {
        Assert.False(Server.Api.ApiEndpoints.TryResolveInfrastructureActor(Principal(kind, Guid.NewGuid().ToString()), out _));
        Assert.False(Server.Api.ApiEndpoints.TryResolveInfrastructureActor(Principal(kind), out _));
    }

    [Fact]
    public void IsLocalRequest_RejectsForwardingHeadersAndNullPeer()
    {
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString("localhost");
        Assert.False(Server.Api.LicensingActivationEndpoints.IsLocalRequest(context));
        context.Connection.RemoteIpAddress = System.Net.IPAddress.IPv6Loopback;
        Assert.True(Server.Api.LicensingActivationEndpoints.IsLocalRequest(context));
        context.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("::ffff:127.0.0.1");
        Assert.True(Server.Api.LicensingActivationEndpoints.IsLocalRequest(context));
        context.Request.Headers["Forwarded"] = "for=1.2.3.4";
        Assert.False(Server.Api.LicensingActivationEndpoints.IsLocalRequest(context));
    }
}
