using System.Net;
using System.Net.Http.Json;
using Faranou.Vendor.Host.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// HTTP-level regression coverage for the Vendor business mutation boundary.
/// These tests deliberately use the production host and its authorization pipeline.
/// </summary>
public sealed class VendorBusinessMutationAuthorizationIntegrationTests
{
    [Fact]
    public async Task AnonymousCallersCannotReachAnyBusinessMutationEndpoint()
    {
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true
        });

        var id = Guid.NewGuid();
        var body = new
        {
            rowVersion = Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }),
            customerNumber = "anonymous-test",
            legalName = "Anonymous Test",
            displayName = "Anonymous Test",
            installationCode = "anonymous-test",
            name = "Anonymous Test",
            environment = "Development",
            status = "Suspended",
            contractNumber = "anonymous-test",
            currencyCode = "EUR",
            licenseNumber = "anonymous-test",
            productCode = "FARANOU"
        };

        var requests = new (HttpMethod Method, string Path)[]
        {
            (HttpMethod.Put, $"/api/vendor/customers/{id:D}"),
            (HttpMethod.Post, $"/api/vendor/customers/{id:D}/status"),
            (HttpMethod.Post, $"/api/vendor/customers/{id:D}/delete"),
            (HttpMethod.Post, $"/api/vendor/licenses/{id:D}/subsystems"),
            (HttpMethod.Put, $"/api/vendor/installations/{id:D}"),
            (HttpMethod.Post, $"/api/vendor/installations/{id:D}/status"),
            (HttpMethod.Put, $"/api/vendor/contracts/{id:D}"),
            (HttpMethod.Put, $"/api/vendor/licenses/{id:D}"),
            (HttpMethod.Post, $"/api/vendor/licenses/{id:D}/approval-request"),
            (HttpMethod.Post, "/api/vendor/approvals/status-change"),
            (HttpMethod.Post, "/api/vendor/license-subjects/"),
            (HttpMethod.Post, $"/api/vendor/approvals/{id:D}/decision")
        };

        foreach (var (method, path) in requests)
        {
            using var request = new HttpRequestMessage(method, path)
            {
                Content = JsonContent.Create(body)
            };

            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }


    [Fact]
    public async Task SubjectCollectionUsesSeparateReadAndManagePermissions()
    {
        await using var factory = new WebApplicationFactory<Program>();
        var source = factory.Services.GetRequiredService<EndpointDataSource>();
        var endpoints = source.Endpoints.OfType<RouteEndpoint>().ToList();
        var read = Assert.Single(endpoints.Where(endpoint =>
            endpoint.RoutePattern.RawText == "/api/vendor/license-subjects/" &&
            endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") == true));
        var create = Assert.Single(endpoints.Where(endpoint =>
            endpoint.RoutePattern.RawText == "/api/vendor/license-subjects/" &&
            endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("POST") == true));

        Assert.Equal(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesRead),
            read.Metadata.GetMetadata<IAuthorizeData>()?.Policy);
        Assert.Equal(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesManage),
            create.Metadata.GetMetadata<IAuthorizeData>()?.Policy);
    }

    [Fact]
    public async Task AnonymousCallerCannotReadVendorBusinessCollections()
    {
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true
        });

        foreach (var path in new[]
        {
            "/api/vendor/customers/",
            "/api/vendor/installations/",
            "/api/vendor/contracts/",
            "/api/vendor/licenses/",
            "/api/vendor/approvals/",
            // Recovering a pending approval is not a public read either: it names one approval of
            // one resource and is scoped to its requester.
            $"/api/vendor/approvals/pending/customer/{Guid.NewGuid():D}",
            "/api/vendor/license-subjects/?pageSize=100"
        })
        {
            using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }
}
