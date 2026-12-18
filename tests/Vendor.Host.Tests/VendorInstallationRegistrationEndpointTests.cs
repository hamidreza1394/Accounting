using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// HTTP-surface guardrails of the offline-first installation registration intake. The anonymous
/// online route is gone; the operator import and review routes require an authenticated session
/// with the installations permission and a valid antiforgery token before the service is called.
/// </summary>
public sealed class VendorInstallationRegistrationEndpointTests
{
    private static void RequireVendorDatabase()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FARANO_VENDOR_ConnectionStrings__VendorDb")))
            Assert.Skip("The full Vendor HTTP host requires a configured Vendor database; covered by CI.");
    }

    [Fact]
    public async Task AnonymousOnlineRegistrationRoute_IsRemoved()
    {
        RequireVendorDatabase();
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/vendor/installations/registration",
            new InstallationRegistrationRequestEnvelope(
                FormatVersion: InstallationRegistrationContract.CurrentSchemaVersion,
                KeyId: "unconfigured-key",
                Algorithm: LicenseAlgorithms.EcdsaP256Sha256,
                RequestJson: "{}",
                SignatureBase64: System.Convert.ToBase64String(new byte[64])),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task OperatorImportRequiresAuthorizationAndDoesNotSucceed()
    {
        RequireVendorDatabase();
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/vendor/installations/registration/import",
            new InstallationRegistrationRequestEnvelope(
                FormatVersion: InstallationRegistrationContract.CurrentSchemaVersion,
                KeyId: "unconfigured-key",
                Algorithm: LicenseAlgorithms.EcdsaP256Sha256,
                RequestJson: "{}",
                SignatureBase64: System.Convert.ToBase64String(new byte[64])),
            TestContext.Current.CancellationToken);

        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains(response.StatusCode,
            new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
    }

    [Fact]
    public async Task PendingReviewEvidenceRequiresAuthorization()
    {
        RequireVendorDatabase();
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(
            "/api/vendor/installations/registration/pending-review",
            TestContext.Current.CancellationToken);

        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains(response.StatusCode,
            new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
    }

    [Fact]
    public async Task ReviewDecisionRequiresAuthorization()
    {
        RequireVendorDatabase();
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            $"/api/vendor/installations/registration/{Guid.NewGuid():D}/decision",
            new { decision = "Approved", reason = "unauthorized attempt" },
            TestContext.Current.CancellationToken);

        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains(response.StatusCode,
            new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
    }

    [Fact]
    public async Task ContractRejectionReturnsHttp400WithTheContractErrorCode()
    {
        // The endpoint returns 400 with the contract error code and no-store for an invalid
        // envelope. This test exercises the same service path the endpoint uses and asserts the
        // exact contract rejection, not merely a non-200 status.
        var database = new Faranou.Vendor.Persistence.VendorDbContext(
            new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<Faranou.Vendor.Persistence.VendorDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .ConfigureWarnings(warnings => warnings.Ignore(
                    Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
                .Options);
        try
        {
            var service = new Faranou.Vendor.Host.Authorization.VendorInstallationRegistrationService(
                database,
                new UnavailableSigner(),
                new NoopAuditWriter(),
                TimeProvider.System,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<Faranou.Vendor.Host.Authorization.VendorInstallationRegistrationService>.Instance);
            var envelope = new InstallationRegistrationRequestEnvelope(
                FormatVersion: InstallationRegistrationContract.CurrentSchemaVersion,
                KeyId: "unconfigured-key",
                Algorithm: LicenseAlgorithms.EcdsaP256Sha256,
                RequestJson: "{}",
                SignatureBase64: System.Convert.ToBase64String(new byte[64]));

            var result = await service.ProcessAsync(envelope, Guid.NewGuid(), "corr-400", TestContext.Current.CancellationToken);

            Assert.False(result.Succeeded);
            Assert.Equal(400, result.StatusCode);
            Assert.Equal("installation_registration_payload_invalid", result.ErrorCode);
        }
        finally
        {
            await database.DisposeAsync();
        }
    }

    [Fact]
    public async Task AntiforgeryRejectionReturnsExact400WithExactErrorCodeAndNoStoreHeaders()
    {
        // A 500, a missing no-store/Pragma header, a different status code or a different error
        // code must fail this test. The minimal host maps exactly the production endpoints with
        // production authorization policies; the test authentication + authorization handlers
        // satisfy the operator gate, so the antiforgery endpoint filter is what rejects the
        // request — the exact HTTP surface an operator hits with a stale token.
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication(TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization(options => VendorAuthorizationPolicies.Configure(options));
        builder.Services.AddSingleton<IAuthorizationPolicyProvider>(
            new VendorPermissionPolicyProvider(Options.Create(new AuthorizationOptions())));
        builder.Services.AddSingleton<IAuthorizationHandler, TestAuthorizationSucceedsAllHandler>();
        builder.Services.AddAntiforgery();
        // Minimal API parameter inference resolves the handler services at routing time, even when
        // the antiforgery filter short-circuits before the handler — so they must be registered.
        builder.Services.AddDbContext<Faranou.Vendor.Persistence.VendorDbContext>(options => options
            .UseInMemoryDatabase("endpoint-guard-" + Guid.NewGuid().ToString("N"))
            .ConfigureWarnings(warnings => warnings.Ignore(
                Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)));
        builder.Services.AddIdentityCore<Faranou.Vendor.Persistence.Identity.VendorAdminUser>()
            .AddEntityFrameworkStores<Faranou.Vendor.Persistence.VendorDbContext>();
        builder.Services.AddScoped<Faranou.Vendor.Host.Signing.ILicenseSigningProvider>(_ => new UnavailableSigner());
        builder.Services.AddScoped<Faranou.Vendor.Persistence.Auditing.IVendorAuditWriter>(_ => new NoopAuditWriter());
        builder.Services.AddScoped<VendorInstallationRegistrationService>();
        var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapVendorInstallationRegistrationEndpoints();
        await app.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            using var client = app.GetTestClient();

            using var response = await client.PostAsJsonAsync(
                "/api/vendor/installations/registration/import",
                new InstallationRegistrationRequestEnvelope(
                    FormatVersion: InstallationRegistrationContract.CurrentSchemaVersion,
                    KeyId: "unconfigured-key",
                    Algorithm: LicenseAlgorithms.EcdsaP256Sha256,
                    RequestJson: "{}",
                    SignatureBase64: System.Convert.ToBase64String(new byte[64])),
                TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.True(response.Headers.CacheControl.NoStore);
            Assert.Equal("no-cache", response.Headers.Pragma.ToString());
            var payload = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(VendorInstallationRegistrationEndpoints.InvalidAntiforgeryErrorCode,
                payload.GetProperty("error").GetString());
        }
        finally
        {
            await app.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Always-authenticated principal carrying the operator permission claim.</summary>
    private sealed class TestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public const string SchemeName = "endpoint-test-auth";

        public TestAuthHandler(
            IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder) : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString("D")),
                new Claim(VendorPermissionCatalog.ClaimType, VendorPermissionCatalog.InstallationsManage),
                new Claim("amr", "otp"),
            ], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }

    /// <summary>Succeeds every pending authorization requirement: the real MFA/permission gates
    /// are covered by their own tests; this minimal host only needs the request to pass the gate.</summary>
    private sealed class TestAuthorizationSucceedsAllHandler : IAuthorizationHandler
    {
        public Task HandleAsync(AuthorizationHandlerContext context)
        {
            foreach (var requirement in context.PendingRequirements.ToArray())
                context.Succeed(requirement);
            return Task.CompletedTask;
        }
    }

    private sealed class UnavailableSigner : Faranou.Vendor.Host.Signing.ILicenseSigningProvider
    {
        public ValueTask<Faranou.Vendor.Host.Signing.LicenseSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Faranou.Vendor.Host.Signing.LicenseSigningResult.Unavailable());
    }

    private sealed class NoopAuditWriter : Faranou.Vendor.Persistence.Auditing.IVendorAuditWriter
    {
        public Task<Faranou.Vendor.Persistence.Auditing.VendorAuditWriteResult> AppendAsync(
            Faranou.Vendor.Persistence.Auditing.VendorAuditWriteRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new Faranou.Vendor.Persistence.Auditing.VendorAuditWriteResult(Guid.NewGuid(), "h", "p"));
    }
}
