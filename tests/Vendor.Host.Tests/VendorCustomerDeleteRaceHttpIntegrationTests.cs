using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Security.Cryptography;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Deterministic interleavings on a real SQL Server: one request is paused right before a chosen write while the
/// other one is started, so both orders of a race are exercised on purpose instead of by luck.
/// </summary>
public sealed partial class VendorCustomerMutationHttpIntegrationTests
{
    /// <summary>How long the second request is given to (wrongly) finish while the first one is paused.</summary>
    private static readonly TimeSpan RaceWindow = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Whether <paramref name="second"/> finishes while the first request is still paused. The window starts only
    /// once its contested command has been sent, so a slow start is not mistaken for waiting on a lock.
    /// </summary>
    private static async Task<bool> OvertakesAsync(Task contested, Task second, CancellationToken ct)
    {
        await Task.WhenAny(contested, second).WaitAsync(TimeSpan.FromSeconds(20), ct);
        await Task.WhenAny(second, Task.Delay(RaceWindow, ct));
        return second.IsCompleted;
    }

    [Theory]
    [InlineData("installation")]
    [InlineData("contract")]
    [InlineData("license")]
    [InlineData("licenseSubject")]
    [InlineData("salesOrder")]
    [InlineData("payment")]
    [InlineData("setup")]
    [InlineData("provisioningApproval")]
    [InlineData("customerStatusApproval")]
    [InlineData("installationStatusApproval")]
    [InlineData("licenseApproval")]
    [InlineData("operationalCommand")]
    public async Task CreationAndCustomerArchiveInterleavingsStayConsistent(string kind)
    {
        var ct = TestContext.Current.CancellationToken;
        await RunRaceHostAsync(async race =>
        {
            foreach (var creationFirst in new[] { true, false })
            {
                var label = $"{kind}, {(creationFirst ? "creation" : "archive")} first";
                var target = await race.SeedDeletableAsync(kind);
                var before = await race.DependentCountsAsync(target);
                var (path, body, insertInto) = CreationRequest(kind, target);
                var archivePath = $"/api/vendor/customers/{target.CustomerId}/delete";
                var archiveBody = new { rowVersion = target.CustomerVersion };

                var reached = race.Gate.Arm(creationFirst
                    ? text => text.Contains($"INSERT INTO [{insertInto}]", StringComparison.Ordinal)
                    : IsCustomerArchive);
                var first = creationFirst ? race.PostAsync(path, body) : race.PostAsync(archivePath, archiveBody);
                if (await Task.WhenAny(reached, first) == first)
                    Assert.Fail($"{label}: finished before the pause: {await DescribeAsync(await first, ct)}");
                var second = creationFirst ? race.PostAsync(archivePath, archiveBody) : race.PostAsync(path, body);
                // Give the second request a chance to reach (and, where the first holds row locks,
                // block on) its contested command. Archival destroys nothing, so the interleaving
                // itself is not asserted: the invariants below hold for both orders and for a
                // second request that finished, was refused, or is still waiting at Release.
                await Task.WhenAny(second, Task.Delay(RaceWindow, ct));
                race.Gate.Release();
                using var firstResponse = await first;
                using var secondResponse = await second;
                var (creation, archive) = creationFirst ? (firstResponse, secondResponse) : (secondResponse, firstResponse);
                var creationText = await creation.Content.ReadAsStringAsync(ct);
                var outcome = $"{label}: creation {(int)creation.StatusCode} {creationText}; " +
                    $"archive {await DescribeAsync(archive, ct)}";

                // Archival destroys nothing, so neither order may corrupt the other: no 5xx, no lost
                // creation, and the archive commits in both orders.
                Assert.False((int)creation.StatusCode >= 500 || (int)archive.StatusCode >= 500, outcome);
                Assert.True(archive.StatusCode == HttpStatusCode.NoContent, outcome);
                if (creationFirst)
                {
                    Assert.True(creation.IsSuccessStatusCode, outcome);
                }
                else if (kind is "installation" or "license")
                {
                    // Both creates read the customer status under the same customer lock the archive
                    // takes, so an archive that committed first MUST be seen: accepting a successful
                    // create here would let a removed guard go unnoticed.
                    Assert.Equal(HttpStatusCode.Conflict, creation.StatusCode);
                    Assert.Contains("customer_archived", creationText, StringComparison.Ordinal);
                }
                else
                {
                    Assert.True(creation.IsSuccessStatusCode ||
                        ((int)creation.StatusCode is >= 400 and < 500), outcome);
                }
                await race.AssertArchiveInterleavingAsync(target, before, kind, creation, outcome);
            }
        }, ct);
    }

    [Fact]
    public async Task BindingALicenseFollowsTheServersCurrentSelectionAndTargetState()
    {
        var ct = TestContext.Current.CancellationToken;
        await RunRaceHostAsync(async race =>
        {
            var target = await race.SeedBindingAsync();
            var path = $"/api/vendor/licenses/{target.LicenseId}";

            // Another session picked a different installation for this setup.
            await race.ChangeAsync(db => db.CustomerSetups.Where(item => item.Id == target.SetupId)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.InstallationId, target.OtherInstallationId), ct));
            using (var response = await race.PutAsync(path, BindBody(target, target.InstallationId)))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "setup_selection_changed", ct);
            await race.AssertLicenseAsync(target, installationId: null);

            // The setup moved to another license, or was closed.
            await race.ChangeAsync(db => db.CustomerSetups.Where(item => item.Id == target.SetupId)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.InstallationId, target.InstallationId)
                    .SetProperty(item => item.Status, VendorCustomerSetup.StatusCancelled), ct));
            using (var response = await race.PutAsync(path, BindBody(target, target.InstallationId)))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "setup_selection_changed", ct);
            await race.ChangeAsync(db => db.CustomerSetups.Where(item => item.Id == target.SetupId)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.Status, VendorCustomerSetup.StatusInProgress), ct));

            // The installation was deactivated.
            await race.ChangeAsync(db => db.Installations.Where(item => item.Id == target.InstallationId)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.Status, "Suspended"), ct));
            using (var response = await race.PutAsync(path, BindBody(target, target.InstallationId)))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "installation_inactive", ct);
            await race.AssertLicenseAsync(target, installationId: null);
            await race.ChangeAsync(db => db.Installations.Where(item => item.Id == target.InstallationId)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.Status, "Active"), ct));

            // The installation is gone.
            using (var response = await race.PutAsync(path, BindBody(target with { SetupId = null }, Guid.NewGuid())))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "installation_customer_mismatch", ct);

            // Deactivation that commits while the request is on its way: the check is repeated under the row lock.
            using (var scope = race.Factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await db.Installations.Where(item => item.Id == target.InstallationId)
                    .ExecuteUpdateAsync(set => set.SetProperty(item => item.Status, "Suspended"), ct);
                var contested = race.Gate.Observe(text => text.Contains("VendorInstallations", StringComparison.Ordinal));
                var binding = race.PutAsync(path, BindBody(target, target.InstallationId));
                Assert.False(await OvertakesAsync(contested, binding, ct));
                await tx.CommitAsync(ct);
                using var response = await binding;
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "installation_inactive", ct);
            }
            await race.ChangeAsync(db => db.Installations.Where(item => item.Id == target.InstallationId)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.Status, "Active"), ct));

            // A selection change cannot slip in between the check and the write of a binding.
            var reached = race.Gate.Arm(text => text.Contains("UPDATE [VendorLicenses]", StringComparison.Ordinal));
            var first = race.PutAsync(path, BindBody(target, target.InstallationId));
            if (await Task.WhenAny(reached, first) == first) Assert.Fail(await DescribeAsync(await first, ct));
            var changeSent = race.Gate.Observe(IsSetupUpdate);
            var changing = race.ChangeAsync(db => db.CustomerSetups.Where(item => item.Id == target.SetupId)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.InstallationId, target.OtherInstallationId), ct));
            var duplicateSent = race.Gate.Observe(text =>
                text.Contains("FROM VendorLicenses WITH (UPDLOCK", StringComparison.Ordinal));
            var duplicate = race.PutAsync(path, BindBody(target, target.InstallationId));
            var changedEarly = await OvertakesAsync(changeSent, changing, ct);
            var duplicatedEarly = await OvertakesAsync(duplicateSent, duplicate, ct);
            race.Gate.Release();
            using (var response = await first)
                Assert.True(response.IsSuccessStatusCode, await DescribeAsync(response, ct));
            await changing;
            // The identical request sent twice binds once; the second one is told to reload.
            using (var response = await duplicate)
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.False(changedEarly, "The selection changed while the binding was being written.");
            Assert.False(duplicatedEarly, "The duplicate did not wait for the first request.");
            await race.AssertLicenseAsync(target, target.InstallationId);
            Assert.Equal(1, await race.CountAsync(db => db.AuditEvents.CountAsync(item =>
                item.ActionCode == "vendor.license.metadata-updated" && item.SubjectId == target.LicenseId.ToString("D"), ct)));

            // Issuance after the binding re-checks the selection: it now points at the other installation.
            var version = await race.LicenseVersionAsync(target.LicenseId);
            using (var response = await race.PostAsync($"/api/vendor/licenses/{target.LicenseId}/approval-request",
                new { action = "issue", rowVersion = version, setupId = target.SetupId }))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "setup_selection_changed", ct);
            Assert.Equal(0, await race.CountAsync(db => db.ApprovalRequests.CountAsync(ct)));

            await race.ChangeAsync(db => db.CustomerSetups.Where(item => item.Id == target.SetupId)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.InstallationId, target.InstallationId), ct));
            Guid approvalId;
            string approvalVersion;
            using (var response = await race.PostAsync($"/api/vendor/licenses/{target.LicenseId}/approval-request",
                new { action = "issue", rowVersion = version, setupId = target.SetupId }))
            {
                Assert.True(response.IsSuccessStatusCode, await DescribeAsync(response, ct));
                using var json = await ReadJsonAsync(response, ct);
                approvalId = json.RootElement.GetProperty("id").GetGuid();
                approvalVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }
            // The selection changes between the request and the decision: nothing is signed.
            await race.ChangeAsync(db => db.CustomerSetups.Where(item => item.Id == target.SetupId)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.InstallationId, target.OtherInstallationId), ct));
            using (var response = await race.PostAsync($"/api/vendor/approvals/{approvalId}/decision",
                new { decision = "Approved", rowVersion = approvalVersion, setupId = target.SetupId }))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "setup_selection_changed", ct);
            Assert.Equal(0, await race.CountAsync(db => db.SignedLicenseEnvelopes.CountAsync(ct)));
        }, ct);
    }

    /// <summary>A decision from the approvals queue carries no setup id; the open setup still counts.</summary>
    [Fact]
    public async Task SigningFollowsTheOpenSetupEvenWhenTheDecisionNamesNoSetup()
    {
        var ct = TestContext.Current.CancellationToken;
        await RunRaceHostAsync(async race =>
        {
            foreach (var (status, selectsOther, signs) in new[]
                     {
                         (VendorCustomerSetup.StatusInProgress, true, false),
                         (VendorCustomerSetup.StatusInProgress, false, true),
                         (VendorCustomerSetup.StatusCompleted, true, true),
                         (VendorCustomerSetup.StatusCancelled, true, true)
                     })
            {
                var label = $"setup {status}, selects {(selectsOther ? "another" : "the same")} installation";
                var target = await race.SeedBindingAsync();
                await race.ChangeAsync(db => db.Licenses.Where(item => item.Id == target.LicenseId)
                    .ExecuteUpdateAsync(set => set.SetProperty(item => item.InstallationId, target.InstallationId), ct));
                var selected = selectsOther ? target.OtherInstallationId : target.InstallationId;
                await race.ChangeAsync(db => db.CustomerSetups.Where(item => item.Id == target.SetupId)
                    .ExecuteUpdateAsync(set => set.SetProperty(item => item.InstallationId, selected)
                        .SetProperty(item => item.Status, status), ct));
                Guid approvalId;
                string approvalVersion;
                using (var response = await race.PostAsync($"/api/vendor/licenses/{target.LicenseId}/approval-request",
                    new { action = "issue", rowVersion = await race.LicenseVersionAsync(target.LicenseId) }))
                {
                    Assert.True(response.IsSuccessStatusCode, $"{label}: {await DescribeAsync(response, ct)}");
                    using var json = await ReadJsonAsync(response, ct);
                    approvalId = json.RootElement.GetProperty("id").GetGuid();
                    approvalVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
                }
                var path = $"/api/vendor/approvals/{approvalId}/decision";
                var body = new { decision = "Approved", rowVersion = approvalVersion };

                if (status == VendorCustomerSetup.StatusInProgress && !selectsOther)
                {
                    // While the signature is being stored, the selection cannot move away.
                    var reached = race.Gate.Arm(text =>
                        text.Contains("INSERT INTO [VendorSignedLicenseEnvelopes]", StringComparison.Ordinal));
                    var deciding = race.PostAsync(path, body);
                    if (await Task.WhenAny(reached, deciding) == deciding)
                        Assert.Fail($"{label}: {await DescribeAsync(await deciding, ct)}");
                    var changeSent = race.Gate.Observe(IsSetupUpdate);
                    var changing = race.ChangeAsync(db => db.CustomerSetups.Where(item => item.Id == target.SetupId)
                        .ExecuteUpdateAsync(set => set.SetProperty(item => item.InstallationId, target.OtherInstallationId), ct));
                    var changedEarly = await OvertakesAsync(changeSent, changing, ct);
                    race.Gate.Release();
                    using var response = await deciding;
                    Assert.True(response.IsSuccessStatusCode, $"{label}: {await DescribeAsync(response, ct)}");
                    await changing;
                    Assert.False(changedEarly, $"{label}: the selection changed during signing.");
                }
                else
                {
                    using var response = await race.PostAsync(path, body);
                    if (signs) Assert.True(response.IsSuccessStatusCode, $"{label}: {await DescribeAsync(response, ct)}");
                    else await AssertErrorAsync(response, HttpStatusCode.Conflict, "setup_selection_changed", ct);
                }
                Assert.Equal(signs ? 1 : 0, await race.CountAsync(db =>
                    db.SignedLicenseEnvelopes.CountAsync(item => item.LicenseId == target.LicenseId, ct)));
            }
        }, ct);
    }

    [Fact]
    public async Task ANewLicenseIsRefusedForASuspendedInstallation()
    {
        var ct = TestContext.Current.CancellationToken;
        await RunRaceHostAsync(async race =>
        {
            var target = await race.SeedDeletableAsync("suspended");
            var (path, body, _) = CreationRequest("license", target);
            await race.ChangeAsync(db => db.Installations.Where(item => item.Id == target.OtherInstallationId)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.Status, "Suspended"), ct));
            using (var response = await race.PostAsync(path, body))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "installation_inactive", ct);
            Assert.Equal(1, await race.CountAsync(db => db.Licenses.CountAsync(item => item.CustomerId == target.CustomerId, ct)));

            await race.ChangeAsync(db => db.Installations.Where(item => item.Id == target.OtherInstallationId)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.Status, "Active"), ct));
            using (var response = await race.PostAsync(path, body))
                Assert.True(response.IsSuccessStatusCode, await DescribeAsync(response, ct));
        }, ct);
    }

    private static object BindBody(RaceTarget target, Guid installationId) => new
    {
        installationId,
        licenseNumber = target.LicenseNumber,
        productCode = "FARANOU-BASE",
        licenseKind = "perpetual",
        maxCompanies = 1,
        subsystems = new[] { "finance" },
        graceDays = 0,
        validFromUtc = target.ValidFromUtc,
        validUntilUtc = (DateTimeOffset?)null,
        rowVersion = target.LicenseVersion,
        setupId = target.SetupId
    };

    private static (string Path, object Body, string Table) CreationRequest(string kind, RaceTarget target) => kind switch
    {
        "installation" => ("/api/vendor/installations/",
            new { customerId = target.CustomerId, name = "late", deploymentType = "Dedicated" }, "VendorInstallations"),
        "contract" => ("/api/vendor/contracts/",
            new { customerId = target.CustomerId, contractNumber = "LATE-1", currencyCode = "EUR", startsAtUtc = DateTimeOffset.UtcNow },
            "VendorContracts"),
        "license" => ("/api/vendor/licenses/",
            new
            {
                customerId = target.CustomerId, installationId = target.OtherInstallationId, productCode = "FARANOU-BASE",
                licenseKind = "perpetual", maxCompanies = 1, subsystems = new[] { "finance" },
                validFromUtc = DateTimeOffset.UtcNow
            }, "VendorLicenses"),
        "licenseSubject" => ("/api/vendor/license-subjects/",
            new { customerId = target.CustomerId, subjectKind = LicenseSubjectKinds.Legal, descriptor = "late" },
            "VendorLicenseSubjects"),
        "salesOrder" => ("/api/vendor/sales-orders/",
            new { customerId = target.CustomerId, orderNumber = "LATE-1", currencyCode = "EUR", totalAmount = 1 },
            "VendorSalesOrders"),
        "payment" => ($"/api/vendor/sales-orders/{target.OrderId}/payments",
            new { amount = 1, currencyCode = "EUR", method = "cash" }, "VendorPaymentRecords"),
        "setup" => ("/api/vendor/customer-setups", new { customerId = target.CustomerId }, "VendorCustomerSetups"),
        "provisioningApproval" => ($"/api/vendor/provisioning-requests/{target.ProvisioningId}/approval-request",
            new { rowVersion = target.ProvisioningVersion }, "VendorApprovalRequests"),
        "customerStatusApproval" => ("/api/vendor/approvals/status-change",
            new { resourceType = "customer", resourceId = target.CustomerId, targetStatus = "Suspended", rowVersion = target.CustomerVersion },
            "VendorApprovalRequests"),
        "installationStatusApproval" => ("/api/vendor/approvals/status-change",
            new { resourceType = "installation", resourceId = target.InstallationId, targetStatus = "Suspended", rowVersion = target.InstallationVersion },
            "VendorApprovalRequests"),
        "licenseApproval" => ($"/api/vendor/licenses/{target.LicenseId}/approval-request",
            new { action = "issue", rowVersion = target.LicenseVersion }, "VendorApprovalRequests"),
        "operationalCommand" => ("/api/vendor/operational-commands/",
            new
            {
                customerId = target.CustomerId, installationId = target.InstallationId,
                action = "lock", reasonCode = "non_payment"
            }, "VendorOperationalCommands"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static async Task<string> DescribeAsync(HttpResponseMessage response, CancellationToken ct) =>
        $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(ct)}";

    private async Task RunRaceHostAsync(Func<RaceHost, Task> run, CancellationToken ct)
    {
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        var databaseName = "FaranouVendorDeleteRace_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, ct);
        try
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var gate = new PauseGate();
            await using var factory = CreateSetupFactory(testConnection, services =>
            {
                services.ConfigureDbContext<VendorDbContext>(options => options.AddInterceptors(gate));
                services.RemoveAll<IOperationalCommandSigningProvider>();
                services.AddSingleton<IOperationalCommandSigningProvider>(new RaceCommandSigner(key));
                services.RemoveAll<ILicenseSigningProvider>();
                services.AddSingleton<ILicenseSigningProvider>(new RaceLicenseSigner(key));
            }).WithWebHostBuilder(webHost =>
            {
                webHost.UseSetting("OperationalCommandSigningTrust:Keys:0:KeyId", RaceCommandSigner.KeyId);
                webHost.UseSetting("OperationalCommandSigningTrust:Keys:0:PublicKeySubjectPublicKeyInfoBase64",
                    Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
                webHost.UseSetting("OperationalCommandSigningTrust:Keys:0:Revoked", "false");
                webHost.UseSetting($"Licensing:TrustedSigningKeys:{RaceLicenseSigner.KeyId}:PublicKeySubjectPublicKeyInfoBase64",
                    Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
            });
            await MigrateSetupDatabaseAsync(factory, ct);
            string[] permissions =
            [
                .. SetupAdminPermissions, VendorPermissionCatalog.PaymentsManage, VendorPermissionCatalog.ApprovalsRequest,
                VendorPermissionCatalog.LicensesIssue, VendorPermissionCatalog.OperationalCommandsIssue
            ];
            var adminName = await SeedSetupUserAsync(factory, "race-admin-", permissions.Distinct().ToArray());
            using var client = CreateSetupClient(factory);
            var token = await SignInForSetupAsync(factory, client, adminName, ct);
            await run(new RaceHost(factory, client, token, gate, ct));
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
        }
    }

    private sealed record RaceTarget(
        Guid CustomerId, string CustomerVersion, Guid InstallationId, string InstallationVersion, Guid OtherInstallationId,
        Guid LicenseId, string LicenseNumber, string LicenseVersion, DateTimeOffset ValidFromUtc,
        Guid OrderId, Guid ProvisioningId, string ProvisioningVersion, Guid? SetupId);

    private sealed class RaceHost(
        WebApplicationFactory<Program> factory, HttpClient client, string token, PauseGate gate, CancellationToken ct)
    {
        private int _sequence;

        public WebApplicationFactory<Program> Factory => factory;
        public PauseGate Gate => gate;

        public Task<HttpResponseMessage> PostAsync(string path, object body) =>
            PostWithTokenAsync(client, path, body, token, ct);

        public async Task<HttpResponseMessage> PutAsync(string path, object body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = System.Net.Http.Json.JsonContent.Create(body) };
            request.Headers.Add("X-CSRF-TOKEN", token);
            return await client.SendAsync(request, ct);
        }

        public async Task ChangeAsync(Func<VendorDbContext, Task> change)
        {
            using var scope = factory.Services.CreateScope();
            await change(scope.ServiceProvider.GetRequiredService<VendorDbContext>());
        }

        public async Task<T> CountAsync<T>(Func<VendorDbContext, Task<T>> read)
        {
            using var scope = factory.Services.CreateScope();
            return await read(scope.ServiceProvider.GetRequiredService<VendorDbContext>());
        }

        public Task<string> LicenseVersionAsync(Guid id) => CountAsync(async db => Convert.ToBase64String(
            (await db.Licenses.AsNoTracking().SingleAsync(item => item.Id == id, ct)).RowVersion));

        public async Task AssertLicenseAsync(RaceTarget target, Guid? installationId) =>
            Assert.Equal(installationId, await CountAsync(db => db.Licenses.AsNoTracking()
                .Where(item => item.Id == target.LicenseId).Select(item => item.InstallationId).SingleAsync(ct)));

        /// <summary>An open customer whose records are seeded: archival keeps all of them.</summary>
        public async Task<RaceTarget> SeedDeletableAsync(string kind)
        {
            var number = $"RACE-{++_sequence:D4}";
            var now = DateTimeOffset.UtcNow;
            var customer = SeedCustomer(number);
            var installation = SeedInstallation(customer.Id, number + "-INS-A");
            var other = SeedInstallation(customer.Id, number + "-INS-B");
            var license = SeedLicense(customer.Id, installation.Id, number + "-LIC", "perpetual", null);
            license.Status = "Draft";
            license.LastIssuedSequence = 0;
            var order = new VendorSalesOrder
            {
                Id = Guid.NewGuid(), CustomerId = customer.Id, OrderNumber = number + "-O", TotalAmount = 10,
                CurrencyCode = "EUR", CreatedAtUtc = now
            };
            var provisioning = SeedAppliedProvisioning(customer.Id, installation.Id, license.Id);
            provisioning.Status = "AwaitingSigner";
            provisioning.ConfirmedAtUtc = null;
            provisioning.AcknowledgedAtUtc = null;
            provisioning.AcknowledgementResult = null;
            provisioning.AcknowledgementSha256 = null;
            provisioning.SignedAtUtc = null;
            provisioning.KeyId = null;
            provisioning.SignatureBase64 = null;
            provisioning.DeliveredAtUtc = null;
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            db.AddRange(customer, installation, other, license, order);
            if (kind == "provisioningApproval") db.ProvisioningRequests.Add(provisioning);
            await db.SaveChangesAsync(ct);
            return new RaceTarget(customer.Id, Convert.ToBase64String(customer.RowVersion), installation.Id,
                Convert.ToBase64String(installation.RowVersion), other.Id, license.Id, license.LicenseNumber,
                Convert.ToBase64String(license.RowVersion), license.ValidFromUtc, order.Id, provisioning.Id,
                kind == "provisioningApproval" ? Convert.ToBase64String(provisioning.RowVersion) : "", null);
        }

        /// <summary>A draft license without an installation and a setup that selected the first installation.</summary>
        public async Task<RaceTarget> SeedBindingAsync()
        {
            var target = await SeedDeletableAsync("binding");
            var now = DateTimeOffset.UtcNow;
            var setup = new VendorCustomerSetup
            {
                Id = Guid.NewGuid(), CustomerId = target.CustomerId, LicenseId = target.LicenseId,
                InstallationId = target.InstallationId, CreatedByUserId = Guid.NewGuid(), CreatedAtUtc = now, UpdatedAtUtc = now
            };
            await ChangeAsync(async db =>
            {
                var license = await db.Licenses.SingleAsync(item => item.Id == target.LicenseId, ct);
                license.InstallationId = null;
                license.MaxCompanies = 1;
                license.PlanCode = null;
                db.CustomerSetups.Add(setup);
                await db.SaveChangesAsync(ct);
            });
            return target with { SetupId = setup.Id, LicenseVersion = await LicenseVersionAsync(target.LicenseId) };
        }

        /// <summary>Row counts that must never shrink: archival keeps records, creations add one.</summary>
        public async Task<long[]> DependentCountsAsync(RaceTarget target)
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            var id = target.CustomerId;
            return
            [
                await db.Installations.LongCountAsync(item => item.CustomerId == id, ct),
                await db.Contracts.LongCountAsync(item => item.CustomerId == id, ct),
                await db.Licenses.LongCountAsync(item => item.CustomerId == id, ct),
                await db.LicenseSubjects.LongCountAsync(item => item.CustomerId == id, ct),
                await db.SalesOrders.LongCountAsync(item => item.CustomerId == id, ct),
                await db.CustomerSetups.LongCountAsync(item => item.CustomerId == id, ct),
                await db.ProvisioningRequests.LongCountAsync(item => item.CustomerId == id, ct),
                await db.OperationalCommands.LongCountAsync(item => item.CustomerId == id, ct),
                await db.ApprovalRequests.LongCountAsync(ct),
                await db.PaymentRecords.LongCountAsync(item => item.Order.CustomerId == id, ct)
            ];
        }

        /// <summary>
        /// After either interleaving the customer is archived exactly once and every pre-existing
        /// record survives; the racing creation either landed (+1 on its table) or was refused (±0).
        /// </summary>
        public async Task AssertArchiveInterleavingAsync(
            RaceTarget target, long[] before, string kind, HttpResponseMessage creation, string outcome)
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            var customer = await db.Customers.AsNoTracking().SingleAsync(item => item.Id == target.CustomerId, ct);
            Assert.Equal("Archived", customer.Status);
            Assert.Equal(1, await db.AuditEvents.LongCountAsync(item =>
                item.ActionCode == "vendor.customer.archived" &&
                item.SubjectId == target.CustomerId.ToString("D"), ct));
            Assert.Equal(0, await db.AuditEvents.LongCountAsync(
                item => item.ActionCode == "vendor.customer.dependent-deleted", ct));

            var after = await DependentCountsAsync(target);
            var touched = kind switch
            {
                "installation" => 0,
                "contract" => 1,
                "license" => 2,
                "licenseSubject" => 3,
                "salesOrder" => 4,
                "setup" => 5,
                "operationalCommand" => 7,
                "payment" => 9,
                "provisioningApproval" or "customerStatusApproval" or "installationStatusApproval"
                    or "licenseApproval" => 8,
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
            for (var index = 0; index < after.Length; index++)
                Assert.True(after[index] >= before[index],
                    $"{outcome}: table {index} lost rows ({before[index]} -> {after[index]}).");
            Assert.Equal(before[touched] + (creation.IsSuccessStatusCode ? 1 : 0), after[touched]);
        }
    }

    private static bool IsCustomerArchive(string text) =>
        text.Contains("[VendorCustomers]", StringComparison.Ordinal) &&
        (text.Contains("UPDATE ", StringComparison.Ordinal) || text.Contains("MERGE ", StringComparison.Ordinal));

    /// <summary>Holds the first command that matches, just before it is sent, until <see cref="Release"/>.</summary>
    private static bool IsSetupUpdate(string text) =>
        text.Contains("UPDATE ", StringComparison.Ordinal) && text.Contains("FROM [VendorCustomerSetups]", StringComparison.Ordinal);

    private sealed class PauseGate : DbCommandInterceptor
    {
        private Func<string, bool>? _match;
        private TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<(Func<string, bool> Match, TaskCompletionSource Seen)> _observed = new();

        public Task Arm(Func<string, bool> match)
        {
            _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _match, match);
            return _reached.Task;
        }

        /// <summary>Completes when a matching command is about to be sent; it is not held.</summary>
        public Task Observe(Func<string, bool> match)
        {
            var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _observed.Enqueue((match, seen));
            return seen.Task;
        }

        public void Release() => _released.TrySetResult();

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            await WaitAsync(command, cancellationToken);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await WaitAsync(command, cancellationToken);
            return result;
        }

        private async Task WaitAsync(DbCommand command, CancellationToken cancellationToken)
        {
            foreach (var observer in _observed)
                if (observer.Match(command.CommandText)) observer.Seen.TrySetResult();
            var match = Volatile.Read(ref _match);
            if (match is null || !match(command.CommandText) ||
                Interlocked.CompareExchange(ref _match, null, match) != match) return;
            _reached.TrySetResult();
            await _released.Task.WaitAsync(TimeSpan.FromSeconds(25), cancellationToken);
        }
    }

    private sealed class RaceLicenseSigner(ECDsa key) : ILicenseSigningProvider
    {
        public const string KeyId = "vendor-license-2026-v1";

        public ValueTask<LicenseSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(LicenseSigningResult.Success(KeyId, LicenseAlgorithms.EcdsaP256Sha256,
                key.SignData(canonicalPayload.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
    }

    private sealed class RaceCommandSigner(ECDsa key) : IOperationalCommandSigningProvider
    {
        public const string KeyId = "vendor-opcmd-2026-v1";

        public ValueTask<LicenseSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(LicenseSigningResult.Success(KeyId, LicenseAlgorithms.EcdsaP256Sha256,
                key.SignData(canonicalPayload.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
    }
}
