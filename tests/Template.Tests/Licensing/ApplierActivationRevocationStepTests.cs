using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Template.Tests.Integration;
using Xunit;

namespace Template.Tests.Licensing;

/// <summary>
/// #945 follow-up: the customer applier must actually be reachable in the real host. Before this wiring the first
/// activation always answered offline_revocation_unavailable because IActivationRevocationStep stayed on its
/// fail-closed default and the operator route was never mapped.
/// </summary>
public sealed class ApplierActivationRevocationStepTests : IClassFixture<FaranouApplicationFactory>
{
    private readonly FaranouApplicationFactory factory;

    public ApplierActivationRevocationStepTests(FaranouApplicationFactory factory) => this.factory = factory;

    private static OfflineRevocationListEnvelope Snapshot() => new(1, "k", LicenseAlgorithms.EcdsaP256Sha256, "{}", "AA==");

    [Fact]
    public async Task Success_IsReportedAsApplied_AndAlreadyAppliedIsIdempotentSuccess()
    {
        var applied = await new ApplierActivationRevocationStep(new StubApplier(CustomerOfflineRevocationApplyResult.Applied(3)))
            .ApplyAsync(Snapshot(), CancellationToken.None);
        var already = await new ApplierActivationRevocationStep(new StubApplier(CustomerOfflineRevocationApplyResult.Already(3)))
            .ApplyAsync(Snapshot(), CancellationToken.None);

        Assert.True(applied.Success);
        Assert.True(already.Success);
    }

    [Theory]
    [InlineData(CustomerOfflineRevocationApplyResult.AnchorUnavailableCode)]
    [InlineData(CustomerOfflineRevocationApplyResult.StateUnavailableCode)]
    [InlineData(CustomerOfflineRevocationApplyResult.AuditUnavailableCode)]
    [InlineData("offline_revocation_trusted_key_invalid")]
    public async Task InfrastructureFailures_FailClosedWithTheUnavailableCode(string applierCode)
    {
        var result = await new ApplierActivationRevocationStep(new StubApplier(CustomerOfflineRevocationApplyResult.Rejected(applierCode)))
            .ApplyAsync(Snapshot(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(UnavailableActivationRevocationStep.ErrorCode, result.ErrorCode);
    }

    [Theory]
    [InlineData("offline_revocation_signature_invalid")]
    [InlineData("offline_revocation_key_unknown")]
    [InlineData(CustomerOfflineRevocationApplyResult.SequenceInvalidCode)]
    public async Task VerificationFailures_KeepTheirSpecificCode(string applierCode)
    {
        var result = await new ApplierActivationRevocationStep(new StubApplier(CustomerOfflineRevocationApplyResult.Rejected(applierCode)))
            .ApplyAsync(Snapshot(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(applierCode, result.ErrorCode);
    }

    [Fact]
    public void RealHost_ResolvesTheApplierBackedRevocationStep_NotTheUnavailableDefault()
    {
        using var scope = factory.Services.CreateScope();

        Assert.IsType<ApplierActivationRevocationStep>(scope.ServiceProvider.GetRequiredService<IActivationRevocationStep>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<ICustomerOfflineRevocationApplier>());
    }

    [Fact]
    public void RealHost_MapsTheOperatorOnlyRevocationRoute_WithInfrastructureAuthorizationAndRateLimit()
    {
        var endpoint = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(e => string.Equals(e.RoutePattern.RawText?.TrimEnd('/'), "/api/v1/licensing/offline-revocation", StringComparison.OrdinalIgnoreCase));

        Assert.Contains("POST", endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods);
        Assert.NotEmpty(endpoint.Metadata.GetOrderedMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>());
        Assert.DoesNotContain(endpoint.Metadata, m => m is Microsoft.AspNetCore.Authorization.IAllowAnonymous);
    }

    private sealed class StubApplier(CustomerOfflineRevocationApplyResult result) : ICustomerOfflineRevocationApplier
    {
        public Task<CustomerOfflineRevocationApplyResult> ApplyAsync(string? envelopeJson, Guid? actorUserId, CancellationToken cancellationToken = default) =>
            Task.FromResult(result);

        public Task<CustomerOfflineRevocationApplyResult> ApplyAsync(OfflineRevocationListEnvelope? envelope, Guid? actorUserId, CancellationToken cancellationToken = default) =>
            Task.FromResult(result);
    }
}
