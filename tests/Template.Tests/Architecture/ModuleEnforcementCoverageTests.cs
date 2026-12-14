using System;
using System.Collections.Generic;
using System.Linq;
using Domain;
using Faranou.Modules.Trade.Application.Licensing;
using Infrastructure.Access;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Server.Api.Trade;
using Template.Tests.Integration;
using Xunit;

namespace Template.Tests.Architecture;

/// <summary>
/// Guard for the data-driven module enforcement policy (<see cref="ModuleEnforcementRegistry"/>): every mapped
/// /api/v1 endpoint must be governed by the gate of the module that claims its prefix, or be listed (with a
/// reason) as module-independent. A new endpoint cannot silently bypass the module policy.
/// </summary>
public sealed class ModuleEnforcementCoverageTests : IClassFixture<FaranouApplicationFactory>
{
    private readonly FaranouApplicationFactory factory;

    public ModuleEnforcementCoverageTests(FaranouApplicationFactory factory) => this.factory = factory;

    private sealed record Route(string Method, string Pattern, string? GateModule);

    private IReadOnlyList<Route> Routes() =>
        factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith(ModuleEnforcementRegistry.ApiPrefix + "/", StringComparison.OrdinalIgnoreCase) == true)
            .SelectMany(e =>
            {
                var gateModule = e.Metadata.GetMetadata<CompanyModuleEndpointMetadata>()?.SubsystemCode ??
                                 (e.Metadata.GetMetadata<TradeGateMarker>() is not null ? CompanyModuleSubsystems.TradeImport : null);
                var methods = e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"];
                return methods.Select(m => new Route(m, e.RoutePattern.RawText!.TrimEnd('/'), gateModule));
            })
            .ToArray();

    [Fact]
    public void RegistryMapsEveryModuleCodeExactlyOnceWithUniquePrefixes()
    {
        Assert.Equal(
            CompanyModuleSubsystems.All.Order(StringComparer.Ordinal),
            ModuleEnforcementRegistry.Modules.Select(m => m.ModuleCode).Order(StringComparer.Ordinal));
        Assert.Equal(
            ModuleEnforcementRegistry.Modules.Count,
            ModuleEnforcementRegistry.Modules.Select(m => m.RoutePrefix.ToLowerInvariant()).Distinct().Count());
    }

    [Fact]
    public void AllowlistEntriesHaveReasonsAndNeverOverlapModulePrefixes()
    {
        Assert.All(ModuleEnforcementRegistry.IndependentRoutes, r => Assert.False(string.IsNullOrWhiteSpace(r.Reason), r.Pattern));
        Assert.Equal(
            ModuleEnforcementRegistry.IndependentRoutes.Count,
            ModuleEnforcementRegistry.IndependentRoutes.Select(r => r.Pattern.ToLowerInvariant()).Distinct().Count());
        foreach (var entry in ModuleEnforcementRegistry.IndependentRoutes)
        {
            Assert.False(
                ModuleEnforcementRegistry.TryResolveModuleForPath(entry.Pattern, out _),
                $"Allowlist entry {entry.Pattern} is under a module prefix.");
        }
    }

    [Fact]
    public void EveryApiEndpointIsModuleGatedOrExplicitlyModuleIndependent()
    {
        var violations = new List<string>();
        foreach (var route in Routes())
        {
            if (ModuleEnforcementRegistry.TryResolveModuleForPath(route.Pattern, out var module))
            {
                if (!string.Equals(route.GateModule, module, StringComparison.Ordinal))
                    violations.Add($"{route.Method} {route.Pattern}: under module {module} but gate is '{route.GateModule ?? "none"}'");
            }
            else if (route.GateModule is not null)
            {
                violations.Add($"{route.Method} {route.Pattern}: gated for {route.GateModule} but outside that module's registered prefix");
            }
            else if (!ModuleEnforcementRegistry.IsModuleIndependent(route.Pattern))
            {
                violations.Add($"{route.Method} {route.Pattern}: neither module-gated nor in the module-independent allowlist");
            }
        }

        Assert.True(violations.Count == 0, string.Join('\n', violations.Order(StringComparer.Ordinal)));
    }

    [Fact]
    public void KnownGapsAreLockedAndCapped()
    {
        // A module-backed route may only be un-gated while the owner decision is open. Adding a gap needs an
        // explicit edit here (review point); resolving one removes it from both lists.
        string[] approvedGaps = ["/api/v1/companies/{companyId:guid}/org"];

        var gaps = ModuleEnforcementRegistry.IndependentRoutes
            .Where(r => r.Status == ModuleIndependenceStatus.KnownGapPendingOwnerDecision)
            .Select(r => r.Pattern)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(approvedGaps.Order(StringComparer.Ordinal), gaps);
        Assert.True(gaps.Length <= 1, "The known-gap list must not grow.");
        Assert.All(
            ModuleEnforcementRegistry.IndependentRoutes.Where(r => r.Status == ModuleIndependenceStatus.KnownGapPendingOwnerDecision),
            r => Assert.Contains("owner", r.Reason, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AllowlistHasNoStaleEntriesAndTradeIsGated()
    {
        var routes = Routes();
        foreach (var entry in ModuleEnforcementRegistry.IndependentRoutes)
        {
            Assert.Contains(routes, r => ModuleEnforcementRegistry.MatchesSegmentPrefix(r.Pattern, entry.Pattern, entry.Exact));
        }

        var trade = routes.Where(r => r.Pattern.StartsWith("/api/v1/trade", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.NotEmpty(trade);
        Assert.All(trade, r => Assert.Equal(CompanyModuleSubsystems.TradeImport, r.GateModule));
    }

    [Fact]
    public void DirectOperationServicesEnforceTheirModuleAndNoModuleServiceIsUnlisted()
    {
        foreach (var operation in ModuleEnforcementRegistry.DirectOperations)
        {
            var enforced = operation.ServiceType.GetConstructors()
                .Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(ITradeModuleEntitlement)));
            Assert.True(enforced, $"{operation.ServiceType.Name} does not take ITradeModuleEntitlement.");
        }

        var listed = ModuleEnforcementRegistry.DirectOperations.Select(o => o.ServiceType).ToHashSet();
        var unlisted = typeof(ITradeModuleEntitlement).Assembly.GetTypes()
            .Where(t => t.IsPublic && t.IsClass && !t.IsAbstract && t.Name.EndsWith("Service", StringComparison.Ordinal))
            .Where(t => !listed.Contains(t))
            .Select(t => t.FullName)
            .ToArray();
        Assert.True(unlisted.Length == 0, "Trade services missing from the registry: " + string.Join(", ", unlisted));
    }

    [Fact]
    public void EveryHostedServiceIsListedAsModuleIndependent()
    {
        // Framework hosted services (Microsoft.*) are out of scope; every application-owned one must be classified.
        var hosted = factory.Services.GetServices<IHostedService>().Select(s => s.GetType())
            .Where(t => t.Namespace?.StartsWith("Microsoft.", StringComparison.Ordinal) != true)
            .ToArray();
        var listed = ModuleEnforcementRegistry.IndependentBackgroundServices.Select(s => s.ServiceType).ToHashSet();
        var unlisted = hosted.Where(t => !listed.Contains(t)).Select(t => t.FullName).ToArray();
        Assert.True(unlisted.Length == 0, "Hosted services not classified: " + string.Join(", ", unlisted));
    }
}
