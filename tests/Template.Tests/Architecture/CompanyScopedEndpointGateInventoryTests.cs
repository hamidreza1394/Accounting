using System;
using System.Collections.Generic;
using System.Linq;
using Infrastructure.Access;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Server.Api.Trade;
using Template.Tests.Integration;
using Xunit;

namespace Template.Tests.Architecture;

/// <summary>
/// D-137 stage 3: inventory of /api/v1 endpoints. Every endpoint that carries a company id in
/// its route must either be behind a subsystem gate (Trade marker / CompanyModuleEndpointMetadata)
/// or sit in an explicit, reviewed category below. A new company-scoped route that is neither gated
/// nor classified fails this test. Limit: it only detects routes that carry a `{companyId` parameter
/// (company taken from the server-side work context is not detected) and only checks that a gate marker
/// is present, not that the gate runs; it is an inventory lock, not proof of enforcement.
/// Classification does not decide enforcement policy: the PendingOwnerDecision category (HR) stays
/// un-gated until the owner maps it to a subsystem (open decision), and nothing here activates v3.
/// </summary>
public sealed class CompanyScopedEndpointGateInventoryTests : IClassFixture<FaranouApplicationFactory>
{
    private const string ApiPrefix = "/api/v1";

    // Company administration (RBAC/membership/module catalog): must stay reachable while a module
    // is unlicensed so an administrator can still manage access and recover.
    private static readonly string[] CompanyAdministrationPrefixes =
    [
        "/api/v1/admin/companies/{companyId:guid}/",
        "/api/v1/companies/{companyId:guid}/users",
        "/api/v1/companies/{companyId:guid}/overview",
    ];

    // HR / organisation structure: subsystem mapping not yet decided by the owner => not gated, tracked here.
    private const string PendingOwnerDecisionPrefix = "/api/v1/companies/{companyId:guid}/org/";

    private readonly FaranouApplicationFactory factory;

    public CompanyScopedEndpointGateInventoryTests(FaranouApplicationFactory factory) => this.factory = factory;

    private sealed record Route(string Method, string Pattern, bool Gated);

    private IReadOnlyList<Route> Routes() =>
        factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith(ApiPrefix, StringComparison.OrdinalIgnoreCase) == true)
            .SelectMany(e =>
            {
                var gated = e.Metadata.GetMetadata<TradeGateMarker>() is not null ||
                            e.Metadata.GetMetadata<CompanyModuleEndpointMetadata>() is not null;
                var methods = e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"];
                return methods.Select(m => new Route(m, e.RoutePattern.RawText!.TrimEnd('/'), gated));
            })
            .ToArray();

    private static bool IsCompanyScoped(string pattern) =>
        pattern.Contains("{companyId", StringComparison.OrdinalIgnoreCase);

    private static bool IsAdministration(string pattern) =>
        CompanyAdministrationPrefixes.Any(p => pattern.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    private static bool IsPendingOwnerDecision(string pattern) =>
        pattern.StartsWith(PendingOwnerDecisionPrefix, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void EveryUngatedCompanyScopedEndpointIsExplicitlyClassified()
    {
        var unclassified = Routes()
            .Where(r => !r.Gated && IsCompanyScoped(r.Pattern))
            .Where(r => !IsAdministration(r.Pattern) && !IsPendingOwnerDecision(r.Pattern))
            .Select(r => $"{r.Method} {r.Pattern}")
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            unclassified.Length == 0,
            "Company-scoped /api/v1 endpoints neither gated nor classified:\n" + string.Join('\n', unclassified));
    }

    [Fact]
    public void ClassificationCategoriesAreNotStale()
    {
        var ungated = Routes().Where(r => !r.Gated && IsCompanyScoped(r.Pattern)).ToArray();

        Assert.Contains(ungated, r => IsPendingOwnerDecision(r.Pattern));
        foreach (var prefix in CompanyAdministrationPrefixes)
        {
            Assert.Contains(ungated, r => r.Pattern.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void TradeEndpointsAreGatedAndNothingGatedIsClassifiedAsExempt()
    {
        var routes = Routes();
        var trade = routes.Where(r => r.Pattern.StartsWith("/api/v1/trade", StringComparison.OrdinalIgnoreCase)).ToArray();

        Assert.NotEmpty(trade);
        Assert.All(trade, r => Assert.True(r.Gated, $"{r.Method} {r.Pattern} must be gated."));
        Assert.DoesNotContain(routes, r => r.Gated && (IsAdministration(r.Pattern) || IsPendingOwnerDecision(r.Pattern)));
    }

    [Fact]
    public void InstallationLevelEndpointsCarryNoCompanyRouteParameter()
    {
        // Login/logout/session/licensing/provisioning must never depend on a client-supplied company id.
        var offenders = Routes()
            .Where(r => r.Pattern.StartsWith("/api/v1/session", StringComparison.OrdinalIgnoreCase) ||
                        r.Pattern.StartsWith("/api/v1/licensing", StringComparison.OrdinalIgnoreCase) ||
                        r.Pattern.StartsWith("/api/v1/provisioning", StringComparison.OrdinalIgnoreCase))
            .Where(r => IsCompanyScoped(r.Pattern))
            .Select(r => $"{r.Method} {r.Pattern}")
            .ToArray();

        Assert.Empty(offenders);
    }

    [Fact]
    public void AmendmentProcessingEndpointRequiresAuthorizationAndTakesNoClientInstallationOrCompany()
    {
        var endpoint = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(e => string.Equals(e.RoutePattern.RawText, "/api/v1/licensing/amendments/process", StringComparison.OrdinalIgnoreCase));

        Assert.Contains("POST", endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods);
        Assert.NotEmpty(endpoint.Metadata.GetOrderedMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>());
        Assert.Empty(endpoint.Metadata.GetOrderedMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>());
        Assert.DoesNotContain("{", endpoint.RoutePattern.RawText!.Replace("/api/v1/licensing/amendments/process", string.Empty));

        // The request contract has no installation/tenant/company identifier: they come from server state.
        var properties = typeof(Server.Api.CustomerLicenseAmendmentRequest).GetProperties().Select(p => p.Name).ToArray();
        Assert.DoesNotContain(properties, n => n.Contains("Installation", StringComparison.Ordinal) ||
            n.Contains("Tenant", StringComparison.Ordinal) || n.Contains("Company", StringComparison.Ordinal));
    }
}
