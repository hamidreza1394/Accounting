extern alias CustomerServer;

using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

public sealed partial class VendorV3SubjectEntitlementTests
{
    /// <summary>
    /// HTTP-level replay and downgrade contract against separate real Customer Host processes (real SQL Server). A NEWER bundle
    /// (sequence 2) is activated; the same bundle is replayed; the OLDER bundle (sequence 1) is submitted as a downgrade; this is
    /// repeated after a process kill/restart and once more after the first-administrator enrollment completed the installation.
    /// The completion step is the only declared stand-in here: <c>EnrollmentConsumedAtUtc</c> is set directly in SQL instead of
    /// driving the administrator enrollment UI flow, which this test does not cover.
    /// </summary>
    [Fact]
    public async Task FirstActivation_HttpReplayIsIdempotent_AndAnOlderBundleIsRejected_BeforeAndAfterRestartAndCompletion()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var keys = new ActivationKeys();
        var older = await IssueActivationMaterialAsync(keys, sequence: 1);
        var newer = await IssueActivationMaterialAsync(keys, sequence: 2);
        var installationId = newer.License.InstallationId;
        Assert.Equal(older.License.InstallationId, installationId);
        var ct = TestContext.Current.CancellationToken;
        var directory = Path.Combine(Path.GetTempPath(), "faranou-replay-downgrade-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        static void AssertClosed((HttpStatusCode Status, string Body) response)
        {
            Assert.Equal(HttpStatusCode.Conflict, response.Status);
            using var json = JsonDocument.Parse(response.Body);
            Assert.Contains("activation_closed", response.Body);
            Assert.DoesNotContain("enrollmentToken", response.Body, StringComparison.OrdinalIgnoreCase);
            Assert.True(json.RootElement.ValueKind == JsonValueKind.Object);
        }

        void AssertUnchanged(ActivationDbSnapshot expected, ActivationDbSnapshot actual)
        {
            Assert.Equal(expected.LicenseIds, actual.LicenseIds);
            Assert.Equal(expected.UserIds, actual.UserIds);
            Assert.Equal(expected.CompanyIds, actual.CompanyIds);
            Assert.Equal((expected.Licenses, expected.Users, expected.Companies, expected.Claims),
                (actual.Licenses, actual.Users, actual.Companies, actual.Claims));
        }

        try
        {
            // ---- process 1: newer bundle activates, replay is idempotent, the older bundle is a rejected downgrade ----
            ActivationDbSnapshot activated;
            string firstCompanyReference;
            await using (var host1 = await ChildHost.StartAsync(directory, customer, keys, installationId, null, ct))
            {
                var first = await host1.ActivateAsync(newer.Bundle(), ct);
                Assert.True(first.Status == HttpStatusCode.OK, first.Body + host1.Diagnostics());
                using (var body = JsonDocument.Parse(first.Body))
                {
                    var root = body.RootElement;
                    Assert.Equal("bootstrap_pending", root.GetProperty("phase").GetString());
                    Assert.False(root.GetProperty("alreadyActivated").GetBoolean());
                    var company = Assert.Single(root.GetProperty("companies").EnumerateArray());
                    firstCompanyReference = company.GetProperty("companyReference").GetString()!;
                    Assert.Equal(newer.CompanyReference, firstCompanyReference);
                }

                activated = await SnapshotAsync(customer, ct);
                Assert.Equal((1, 1, 1, 1), (activated.Licenses, activated.Users, activated.Companies, activated.Claims));
                Assert.Equal(1, Audit(activated, "InstallationActivationApplied"));

                var replay = await host1.ActivateAsync(newer.Bundle(), ct);
                Assert.True(replay.Status == HttpStatusCode.OK, replay.Body);
                using (var body = JsonDocument.Parse(replay.Body))
                {
                    Assert.True(body.RootElement.GetProperty("alreadyActivated").GetBoolean());
                    var company = Assert.Single(body.RootElement.GetProperty("companies").EnumerateArray());
                    Assert.Equal(firstCompanyReference, company.GetProperty("companyReference").GetString());
                }

                AssertUnchanged(activated, await SnapshotAsync(customer, ct));

                var downgrade = await host1.ActivateAsync(older.Bundle(), ct);
                AssertClosed(downgrade);
                var afterDowngrade = await SnapshotAsync(customer, ct);
                AssertUnchanged(activated, afterDowngrade);
                Assert.Equal(1, Audit(afterDowngrade, "InstallationActivationApplied"));
                Assert.Equal(["activation_closed"], afterDowngrade.RejectionCodes);

                await host1.KillAsync(ct);
            }

            // ---- process 2 (after a SIGKILL): the durable state decides, not process memory ----
            await using (var host2 = await ChildHost.StartAsync(directory, customer, keys, installationId, null, ct))
            {
                Assert.Equal("bootstrap_pending", await host2.PhaseAsync(ct));
                AssertClosed(await host2.ActivateAsync(older.Bundle(), ct));
                var replay = await host2.ActivateAsync(newer.Bundle(), ct);
                Assert.True(replay.Status == HttpStatusCode.OK, replay.Body);
                Assert.True(JsonDocument.Parse(replay.Body).RootElement.GetProperty("alreadyActivated").GetBoolean());
                var afterRestart = await SnapshotAsync(customer, ct);
                AssertUnchanged(activated, afterRestart);
                Assert.Equal(1, Audit(afterRestart, "InstallationActivationApplied"));
                Assert.Equal(["activation_closed", "activation_closed"], afterRestart.RejectionCodes);
                await host2.KillAsync(ct);
            }

            // ---- declared stand-in: the first-administrator enrollment completed (claim consumed) ----
            await using (var context = customer.NewContext())
            {
                var claim = await context.ProvisioningRequestClaims.SingleAsync(ct);
                claim.EnrollmentConsumedAtUtc = DateTime.UtcNow;
                await context.SaveChangesAsync(ct);
            }

            // ---- process 3: the installation is completed; activation is closed for every bundle ----
            await using (var host3 = await ChildHost.StartAsync(directory, customer, keys, installationId, null, ct))
            {
                // The installation is completed, so the anonymous bootstrap window is closed and the
                // credential-free state answer is the phase-free closed payload.
                Assert.Equal("closed", await host3.PhaseAsync(ct));
                AssertClosed(await host3.ActivateAsync(newer.Bundle(), ct));
                AssertClosed(await host3.ActivateAsync(older.Bundle(), ct));
                var final = await SnapshotAsync(customer, ct);
                AssertUnchanged(activated, final);
                Assert.Equal(1, Audit(final, "InstallationActivationApplied"));
                Assert.Equal(1, Audit(final, "LicenseImported"));
                Assert.Equal(1, Audit(final, "ProvisioningApplied"));
                Assert.Equal(["activation_closed", "activation_closed", "activation_closed", "activation_closed"], final.RejectionCodes);
            }
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
        }
    }
}
