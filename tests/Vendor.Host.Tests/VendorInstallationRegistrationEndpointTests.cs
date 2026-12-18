using System.Net;
using System.Net.Http.Json;
using Faranou.Licensing.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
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
