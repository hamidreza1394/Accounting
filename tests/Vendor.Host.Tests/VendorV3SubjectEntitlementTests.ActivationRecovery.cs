extern alias CustomerServer;

using System.Net;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Microsoft.EntityFrameworkCore;
using Xunit;
using CLic = CustomerServer::Infrastructure.Licensing;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Import and Apply are separate transactions (owner decision pending on a single one), so the guarantee is a recoverable state
/// machine, not atomicity: an interruption between them leaves a pending installation that only the same license can finish.
/// Real SQL Server, real Customer Host over HTTP; the interruption is injected at the EF save of the apply step.
/// </summary>
public sealed partial class VendorV3SubjectEntitlementTests
{
    private static async Task<string> ActivationPhaseAsync(ActivationHost host, CancellationToken ct)
    {
        using var response = await host.Client.GetAsync("/api/v1/licensing/activation/state", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("phase").GetString()!;
    }

    [Fact]
    public async Task FirstActivation_InterruptionBetweenImportAndApply_LeavesARecoverablePendingInstallation_ThatOnlyTheSameBundleCompletes()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var keys = new ActivationKeys();
        var material = await IssueActivationMaterialAsync(keys);
        var revocation = new DurableRevocationState();
        var ct = TestContext.Current.CancellationToken;
        var installationId = material.License.InstallationId;

        await using (var host = new ActivationHost(customer, keys, revocation, installationId))
        {
            host.FailApplyWrites = true;
            var interrupted = await host.ActivateAsync(material.Bundle(), ct);
            Assert.NotEqual(HttpStatusCode.OK, interrupted.Status);
            Assert.DoesNotContain("enrollmentToken", interrupted.Body, StringComparison.Ordinal);
            // Declared non-atomicity: the license import had committed; nothing of the apply step exists.
            Assert.Equal((1, 0, 0), await ActivationCountsAsync(customer, ct));
            Assert.Equal("bootstrap_pending", await ActivationPhaseAsync(host, ct));
        }

        // Restart in the pending state: the phase is recomputed from durable state, nothing else is needed.
        await using (var host = new ActivationHost(customer, keys, revocation, installationId))
        {
            Assert.Equal("bootstrap_pending", await ActivationPhaseAsync(host, ct));

            // A different (even Vendor-valid) license can not take over a pending installation, and writes nothing.
            var other = await IssueActivationMaterialAsync(keys, sequence: 2);
            var closed = await host.ActivateAsync(other.Bundle(), ct);
            Assert.Equal(HttpStatusCode.Conflict, closed.Status);
            Assert.Contains("activation_closed", closed.Body);
            Assert.Equal((1, 0, 0), await ActivationCountsAsync(customer, ct));

            // The same bundle finishes the job without a second license.
            var finished = await host.ActivateAsync(material.Bundle(), ct);
            Assert.True(finished.Status == HttpStatusCode.OK, finished.Body);
            Assert.Equal((1, 1, 1), await ActivationCountsAsync(customer, ct));
            Assert.Equal("bootstrap_pending", await ActivationPhaseAsync(host, ct));

            // Response lost after commit: the retry is idempotent and creates no duplicate.
            var retried = await host.ActivateAsync(material.Bundle(), ct);
            Assert.True(retried.Status == HttpStatusCode.OK, retried.Body);
            Assert.Equal((1, 1, 1), await ActivationCountsAsync(customer, ct));
        }
    }

    [Fact]
    public async Task FirstActivation_ConcurrentRequestsFromTwoHosts_ProduceExactlyOneLicenseCompanyAndAdministrator()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var keys = new ActivationKeys();
        var material = await IssueActivationMaterialAsync(keys);
        var revocation = new DurableRevocationState();
        var ct = TestContext.Current.CancellationToken;
        var installationId = material.License.InstallationId;

        await using var first = new ActivationHost(customer, keys, revocation, installationId);
        await using var second = new ActivationHost(customer, keys, revocation, installationId);
        var results = await Task.WhenAll(
            Task.Run(() => first.ActivateAsync(material.Bundle(), ct), ct),
            Task.Run(() => second.ActivateAsync(material.Bundle(), ct), ct));

        Assert.Contains(results, item => item.Status == HttpStatusCode.OK);
        // Whatever the loser answered, it neither succeeded in creating anything nor crashed with a server error body.
        foreach (var result in results.Where(item => item.Status != HttpStatusCode.OK))
            Assert.True(result.Status is HttpStatusCode.Conflict or HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadRequest,
                $"{(int)result.Status}: {result.Body}");
        Assert.Equal((1, 1, 1), await ActivationCountsAsync(customer, ct));

        // A later retry from either host converges on the same single result.
        var retry = await second.ActivateAsync(material.Bundle(), ct);
        Assert.True(retry.Status == HttpStatusCode.OK, retry.Body);
        Assert.Equal((1, 1, 1), await ActivationCountsAsync(customer, ct));
    }
}
