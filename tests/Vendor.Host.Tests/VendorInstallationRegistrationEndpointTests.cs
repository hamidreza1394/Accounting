using System.Net;
using System.Net.Http.Json;
using Faranou.Licensing.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// HTTP-surface guardrails of the installation registration intake. Like the acknowledgement
/// intake tests, these run without a database: every refusal here happens before any state is
/// read or written, proving that an unauthenticated caller learns nothing.
/// </summary>
public sealed class VendorInstallationRegistrationEndpointTests
{
    [Fact]
    public async Task MissingEnvelopeIsRefusedWithoutStateMutation()
    {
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

        Assert.False(response.IsSuccessStatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task OperatorImportRequiresAuthorization()
    {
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
    }
}
