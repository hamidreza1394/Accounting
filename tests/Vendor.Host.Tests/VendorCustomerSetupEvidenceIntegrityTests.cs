using System.Data.Common;
using System.Net;
using System.Text.Json;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Setup evidence integrity on a real SQL Server: provisioning evidence must belong to the linked license
/// (finding 2) and the final completion check must be atomic with the commit (finding 3).
/// </summary>
public sealed partial class VendorCustomerMutationHttpIntegrationTests
{
    /// <summary>
    /// License A and License B of the same customer and installation, both Issued. A provisioning row applied for
    /// License B must never count as evidence for a setup that links License A, on both the PUT validation path
    /// (<c>ValidateLinksAsync</c>) and the evidence path (<c>LoadEvidenceAsync</c>, used by GET and /complete).
    /// </summary>
    [Fact]
    public async Task SetupProvisioningEvidenceOfAnotherLicenseIsRejectedAndNeverCountsAsEvidence()
    {
        var ct = TestContext.Current.CancellationToken;
        await WithEvidenceFixtureAsync(async fixture =>
        {
            var customer = SeedCustomer("EVI-A");
            var installation = SeedInstallation(customer.Id, "EVI-A1");
            var licenseA = SeedLicense(customer.Id, installation.Id, "EVI-LA", "perpetual", null);
            var licenseB = SeedLicense(customer.Id, installation.Id, "EVI-LB", "perpetual", null);
            var provisioningForB = SeedAppliedProvisioning(customer.Id, installation.Id, licenseB.Id);
            var provisioningLegacy = SeedAppliedProvisioning(customer.Id, installation.Id, licenseB.Id);
            provisioningLegacy.PayloadJson = "{}"; // pre-v4 payload: no license binding at all
            var provisioningCorrupt = SeedAppliedProvisioning(customer.Id, installation.Id, licenseB.Id);
            provisioningCorrupt.PayloadJson = "not-json{";
            var provisioningBadId = SeedAppliedProvisioning(customer.Id, installation.Id, licenseB.Id);
            provisioningBadId.PayloadJson = JsonSerializer.Serialize(new { licenseId = licenseB.Id.ToString("N") }); // not "D"
            await using (var scope = fixture.Factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                db.Customers.Add(customer);
                db.Installations.Add(installation);
                db.Licenses.AddRange(licenseA, licenseB);
                db.ProvisioningRequests.AddRange(provisioningForB, provisioningLegacy, provisioningCorrupt, provisioningBadId);
                await db.SaveChangesAsync(ct);
            }

            var (setupPath, version) = await CreateSetupAsync(fixture, customer.Id, ct);
            object Body(Guid? license, Guid? provisioning) => new
            {
                currentStep = 8, contractSkipped = true, contractId = (Guid?)null, licenseId = license,
                installationId = (Guid?)installation.Id, provisioningRequestId = provisioning, rowVersion = version
            };

            // PUT path: License A + evidence bound to License B (and unbound/unreadable/non-canonical payloads).
            foreach (var provisioning in new[] { provisioningForB.Id, provisioningLegacy.Id, provisioningCorrupt.Id, provisioningBadId.Id })
            {
                using var response = await SendPutAsync(fixture.Client, setupPath, Body(licenseA.Id, provisioning), fixture.Token, ct);
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "setup_provisioning_license_mismatch", ct);
            }

            // Provisioning evidence cannot be linked without a license at all.
            using (var response = await SendPutAsync(fixture.Client, setupPath, Body(null, provisioningForB.Id), fixture.Token, ct))
                await AssertErrorAsync(response, HttpStatusCode.BadRequest, "setup_provisioning_license_mismatch", ct);

            // The matching pair is accepted and proves steps 5..8.
            using (var response = await SendPutAsync(fixture.Client, setupPath, Body(licenseB.Id, provisioningForB.Id), fixture.Token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], Steps(json));
                version = json.RootElement.GetProperty("rowVersion").GetString()!;
            }

            // Evidence path: a stored link that predates the rule (License A + evidence of License B, written
            // directly, bypassing PUT validation) must not count, and the setup must not be completable.
            await using (var scope = fixture.Factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var setupId = SetupIdOf(setupPath);
                var setup = await db.CustomerSetups.SingleAsync(item => item.Id == setupId, ct);
                setup.LicenseId = licenseA.Id;
                await db.SaveChangesAsync(ct);
            }

            using (var response = await fixture.Client.GetAsync(setupPath, ct))
            {
                using var json = await ReadJsonAsync(response, ct);
                var steps = Steps(json);
                Assert.Contains(5, steps); // License A itself is issued and bound to the installation
                Assert.DoesNotContain(6, steps);
                Assert.DoesNotContain(7, steps);
                Assert.DoesNotContain(8, steps);
                version = json.RootElement.GetProperty("rowVersion").GetString()!;
            }

            using (var response = await PostWithTokenAsync(fixture.Client, setupPath + "/complete", new { rowVersion = version }, fixture.Token, ct))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "setup_step_not_satisfied", ct);
        }, ct);
    }

    /// <summary>
    /// The completion check is paused AFTER it has read every evidence row, inside its transaction. A concurrent
    /// change of that evidence (license revoked / acknowledgement turned into a rejection) must be blocked by the
    /// held key-range locks until the completion commits; it can never slip in between the validation and the
    /// commit. SQL Server decides this for real - nothing is mocked.
    /// </summary>
    [Theory]
    [InlineData("license-revoked")]
    [InlineData("provisioning-rejected")]
    public async Task SetupCompletionHoldsEvidenceLocksSoConcurrentInvalidationCannotInterleave(string variant)
    {
        var ct = TestContext.Current.CancellationToken;
        await WithEvidenceFixtureAsync(async fixture =>
        {
            var (setupPath, version, licenseId, provisioningId) = await ArrangeCompletableSetupAsync(fixture, "EVI-C-" + variant, ct);
            fixture.Gate.Enable(
                text => text.Contains("[VendorProvisioningRequests]", StringComparison.Ordinal) &&
                    text.Contains("PayloadJson", StringComparison.Ordinal),
                pauseAfterExecution: true);

            var completion = PostWithTokenAsync(fixture.Client, setupPath + "/complete", new { rowVersion = version }, fixture.Token, ct);
            await fixture.Gate.Reached.WaitAsync(TimeSpan.FromSeconds(30), ct);

            // The evidence has been read and validated; the transaction is still open. Invalidate it concurrently.
            var invalidation = Task.Run(() => variant == "license-revoked"
                ? ExecuteNonQueryAsync(fixture.Connection,
                    "UPDATE [VendorLicenses] SET [Status] = N'Revoked' WHERE [Id] = @id", licenseId, ct)
                : ExecuteNonQueryAsync(fixture.Connection,
                    "UPDATE [VendorProvisioningRequests] SET [AcknowledgementResult] = N'Rejected' WHERE [Id] = @id", provisioningId, ct), ct);
            var winner = await Task.WhenAny(invalidation, Task.Delay(TimeSpan.FromSeconds(3), ct));
            Assert.NotSame(invalidation, winner); // still blocked: the completion holds the evidence locks

            fixture.Gate.Release();
            using var response = await completion;
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using (var json = await ReadJsonAsync(response, ct))
                Assert.Equal("Completed", json.RootElement.GetProperty("status").GetString());
            Assert.Equal(1, await invalidation.WaitAsync(TimeSpan.FromSeconds(30), ct)); // proceeds only after the commit

            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            var setupId = SetupIdOf(setupPath);
            Assert.Equal(VendorCustomerSetup.StatusCompleted,
                (await db.CustomerSetups.AsNoTracking().SingleAsync(item => item.Id == setupId, ct)).Status);
            if (variant == "license-revoked")
                Assert.Equal("Revoked", (await db.Licenses.AsNoTracking().SingleAsync(item => item.Id == licenseId, ct)).Status);
            else
                Assert.Equal("Rejected", (await db.ProvisioningRequests.AsNoTracking().SingleAsync(item => item.Id == provisioningId, ct)).AcknowledgementResult);
        }, ct);
    }

    /// <summary>
    /// The opposite order: the invalidation commits after the completion request started but before its
    /// transactional evidence read. The completion must see it and be rejected; the setup stays open.
    /// </summary>
    [Fact]
    public async Task SetupCompletionIsRejectedWhenEvidenceIsInvalidatedBeforeItsTransactionalRead()
    {
        var ct = TestContext.Current.CancellationToken;
        await WithEvidenceFixtureAsync(async fixture =>
        {
            var (setupPath, version, licenseId, _) = await ArrangeCompletableSetupAsync(fixture, "EVI-D", ct);
            fixture.Gate.Enable(
                text => text.Contains("[VendorLicenses]", StringComparison.Ordinal) &&
                    text.Contains("LastIssuedSequence", StringComparison.Ordinal),
                pauseAfterExecution: false);

            var completion = PostWithTokenAsync(fixture.Client, setupPath + "/complete", new { rowVersion = version }, fixture.Token, ct);
            await fixture.Gate.Reached.WaitAsync(TimeSpan.FromSeconds(30), ct);
            Assert.Equal(1, await ExecuteNonQueryAsync(fixture.Connection,
                "UPDATE [VendorLicenses] SET [Status] = N'Revoked' WHERE [Id] = @id", licenseId, ct));
            fixture.Gate.Release();

            using var response = await completion;
            await AssertErrorAsync(response, HttpStatusCode.Conflict, "setup_step_not_satisfied", ct);
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            var setupId = SetupIdOf(setupPath);
            var setup = await db.CustomerSetups.AsNoTracking().SingleAsync(item => item.Id == setupId, ct);
            Assert.Equal(VendorCustomerSetup.StatusInProgress, setup.Status);
            Assert.Null(setup.CompletedAtUtc);
        }, ct);
    }

    /// <summary>The license-binding reader fails closed on everything that is not a canonical "D" Guid string at the root.</summary>
    [Theory]
    [InlineData("{\"licenseId\":\"3f2504e0-4f89-41d3-9a0c-0305e82c3301\"}", "3f2504e0-4f89-41d3-9a0c-0305e82c3301")]
    [InlineData("{\"licenseId\":\"3F2504E0-4F89-41D3-9A0C-0305E82C3301\"}", "3f2504e0-4f89-41d3-9a0c-0305e82c3301")]
    [InlineData("{\"licenseId\":\"3f2504e04f8941d39a0c0305e82c3301\"}", null)] // "N" format
    [InlineData("{\"licenseId\":\"{3f2504e0-4f89-41d3-9a0c-0305e82c3301}\"}", null)] // braces
    [InlineData("{\"licenseId\":12345}", null)]
    [InlineData("{\"licenseId\":null}", null)]
    [InlineData("{\"LicenseId\":\"3f2504e0-4f89-41d3-9a0c-0305e82c3301\"}", null)] // canonical JSON is camelCase
    [InlineData("{\"nested\":{\"licenseId\":\"3f2504e0-4f89-41d3-9a0c-0305e82c3301\"}}", null)]
    [InlineData("[\"3f2504e0-4f89-41d3-9a0c-0305e82c3301\"]", null)]
    [InlineData("{}", null)]
    [InlineData("not-json{", null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void ProvisioningLicenseBindingReaderFailsClosed(string? payloadJson, string? expected) =>
        Assert.Equal(expected is null ? null : Guid.Parse(expected),
            VendorCustomerSetupEndpoints.ReadProvisioningLicenseId(payloadJson));

    private static Guid SetupIdOf(string setupPath) => Guid.Parse(setupPath[^36..]);

    private static async Task<(string SetupPath, string Version)> CreateSetupAsync(
        EvidenceFixture fixture, Guid customerId, CancellationToken ct)
    {
        using var response = await PostWithTokenAsync(fixture.Client, "/api/vendor/customer-setups/", new { customerId }, fixture.Token, ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = await ReadJsonAsync(response, ct);
        return ($"/api/vendor/customer-setups/{json.RootElement.GetProperty("id").GetGuid():D}",
            json.RootElement.GetProperty("rowVersion").GetString()!);
    }

    /// <summary>One customer, installation, Issued license bound to it, and an Applied provisioning bound to that license.</summary>
    private static async Task<(string SetupPath, string Version, Guid LicenseId, Guid ProvisioningId)> ArrangeCompletableSetupAsync(
        EvidenceFixture fixture, string prefix, CancellationToken ct)
    {
        var customer = SeedCustomer(prefix);
        var installation = SeedInstallation(customer.Id, prefix + "-1");
        var license = SeedLicense(customer.Id, installation.Id, prefix + "-L", "perpetual", null);
        var provisioning = SeedAppliedProvisioning(customer.Id, installation.Id, license.Id);
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            db.Customers.Add(customer);
            db.Installations.Add(installation);
            db.Licenses.Add(license);
            db.ProvisioningRequests.Add(provisioning);
            await db.SaveChangesAsync(ct);
        }

        var (setupPath, version) = await CreateSetupAsync(fixture, customer.Id, ct);
        using var response = await SendPutAsync(fixture.Client, setupPath, new
        {
            currentStep = 8, contractSkipped = true, contractId = (Guid?)null, licenseId = (Guid?)license.Id,
            installationId = (Guid?)installation.Id, provisioningRequestId = (Guid?)provisioning.Id, rowVersion = version
        }, fixture.Token, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await ReadJsonAsync(response, ct);
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], Steps(json));
        return (setupPath, json.RootElement.GetProperty("rowVersion").GetString()!, license.Id, provisioning.Id);
    }

    private static async Task<int> ExecuteNonQueryAsync(string connectionString, string sql, Guid id, CancellationToken ct)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 60;
        command.Parameters.AddWithValue("@id", id);
        return await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task WithEvidenceFixtureAsync(Func<EvidenceFixture, Task> body, CancellationToken ct)
    {
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        var databaseName = "FaranouVendorEvidence_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, ct);
        try
        {
            await using var factory = CreateSetupFactory(testConnection, services =>
            {
                services.AddSingleton<EvidenceReadGate>();
                services.ConfigureDbContext<VendorDbContext>((provider, options) =>
                    options.AddInterceptors(provider.GetRequiredService<EvidenceReadGate>()));
            });
            await MigrateSetupDatabaseAsync(factory, ct);
            var adminName = await SeedSetupUserAsync(factory, "setup-admin-", SetupAdminPermissions);
            using var client = CreateSetupClient(factory);
            var token = await SignInForSetupAsync(factory, client, adminName, ct);
            var gate = factory.Services.GetRequiredService<EvidenceReadGate>();
            try
            {
                await body(new EvidenceFixture(factory, client, token, testConnection, gate));
            }
            finally
            {
                // A failed assertion must never leave the paused request hanging until the 60 s gate timeout.
                gate.Release();
            }
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
        }
    }

    private sealed record EvidenceFixture(
        WebApplicationFactory<Program> Factory, HttpClient Client, string Token, string Connection, EvidenceReadGate Gate);

    /// <summary>
    /// Holds the first matching command, either right before it executes or right after it has executed (its
    /// transaction and locks stay open), until <see cref="Release"/>. Later matches pass through.
    /// </summary>
    private sealed class EvidenceReadGate : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Func<string, bool>? _match;
        private bool _pauseAfterExecution;
        private int _fired;

        public Task Reached => _reached.Task;

        public void Enable(Func<string, bool> match, bool pauseAfterExecution)
        {
            _pauseAfterExecution = pauseAfterExecution;
            Volatile.Write(ref _match, match);
        }

        public void Release() => _released.TrySetResult();

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (!_pauseAfterExecution) await PauseAsync(command, cancellationToken);
            return result;
        }

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            if (_pauseAfterExecution) await PauseAsync(command, cancellationToken);
            return result;
        }

        private async Task PauseAsync(DbCommand command, CancellationToken cancellationToken)
        {
            var match = Volatile.Read(ref _match);
            if (match is null || !match(command.CommandText) || Interlocked.Increment(ref _fired) != 1) return;
            _reached.TrySetResult();
            await _released.Task.WaitAsync(TimeSpan.FromSeconds(60), cancellationToken);
        }
    }
}
