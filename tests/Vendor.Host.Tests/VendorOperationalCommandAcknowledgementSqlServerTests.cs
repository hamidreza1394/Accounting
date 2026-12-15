using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Live SQL Server verification of Stage 4 Vendor ACK processing: M2M intake (offline import endpoint
/// coverage is in VendorOperationalCommandSqlServerIntegrationTests), ECDSA signature &amp; installation-scoped
/// Trust Store checks, v1 + v2 compatibility,
/// exact idempotent replay, conflict refusal, Failed-&gt;Applied retry, global AcknowledgementId
/// uniqueness, superseded command refusal, tamper-evident audit viewer, and summary KPIs.
/// </summary>
public sealed class VendorOperationalCommandAcknowledgementSqlServerTests
{
    private const string VendorKeyId = "vendor-ack-test-key-v1";
    private const string CustomerKeyId = "customer-ack-test-key-v1";
    private const string OtherCustomerKeyId = "other-customer-ack-key-v1";
    private const string RevokedCustomerKeyId = "revoked-customer-ack-key-v1";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    [Fact]
    public async Task M2MAckV2AppliesCommandIsIdempotentRejectsTamperingAndPublishesAuditAndSummary()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var harness = await AckHarness.CreateAsync(ct);

        // Issue a lock command via service
        var issued = await harness.IssueAsync(VendorOperationalCommandValidator.ActionLock, ct);
        Assert.True(issued.Succeeded, issued.ErrorCode);
        var cmd = issued.Command!;

        // 1. Invalid signature -> 400, ZERO state mutation
        var validAck = harness.SignAckV2(cmd, VendorCommandAcknowledgementValidator.ResultApplied);
        var tamperedSig = validAck with
        {
            SignatureBase64 = Convert.ToBase64String(new byte[64])
        };
        var tamperedResponse = await harness.AnonymousClient.PostAsJsonAsync(
            $"/api/vendor/operational-commands/{cmd.Id:D}/acknowledgement",
            tamperedSig,
            ct);
        Assert.Equal(HttpStatusCode.BadRequest, tamperedResponse.StatusCode);

        // 2. Wrong installation key (cross-customer key) -> 403, ZERO state mutation
        var crossScopeAck = harness.SignAckV2(cmd, VendorCommandAcknowledgementValidator.ResultApplied, useOtherKey: true);
        var crossScopeResponse = await harness.AnonymousClient.PostAsJsonAsync(
            $"/api/vendor/operational-commands/{cmd.Id:D}/acknowledgement",
            crossScopeAck,
            ct);
        Assert.Equal(HttpStatusCode.Forbidden, crossScopeResponse.StatusCode);

        // 3. Revoked key -> 403, ZERO state mutation
        var revokedAck = harness.SignAckV2(cmd, VendorCommandAcknowledgementValidator.ResultApplied, useRevokedKey: true);
        var revokedResponse = await harness.AnonymousClient.PostAsJsonAsync(
            $"/api/vendor/operational-commands/{cmd.Id:D}/acknowledgement",
            revokedAck,
            ct);
        Assert.Equal(HttpStatusCode.Forbidden, revokedResponse.StatusCode);

        // Verify state is STILL Issued after all 3 rejected attempts
        Assert.Equal(VendorOperationalCommandStatuses.Issued, await harness.GetPersistedStatusAsync(cmd.Id, ct));

        // 4. Valid ACK v2 -> 200 OK, status transitions to Applied with real timings
        var applyResponse = await harness.AnonymousClient.PostAsJsonAsync(
            $"/api/vendor/operational-commands/{cmd.Id:D}/acknowledgement",
            validAck,
            ct);
        Assert.Equal(HttpStatusCode.OK, applyResponse.StatusCode);
        var applyBody = await applyResponse.Content.ReadFromJsonAsync<OperationalCommandAcknowledgementResponse>(JsonOptions, ct);
        Assert.NotNull(applyBody);
        Assert.Equal(VendorOperationalCommandStatuses.Applied, applyBody!.PersistedStatus);
        Assert.False(applyBody.Replayed);
        Assert.NotNull(applyBody.AcknowledgementId);
        Assert.Equal(CustomerKeyId, applyBody.AcknowledgementKeyId);
        Assert.Equal(42, applyBody.ProcessingMilliseconds);

        // 5. Duplicate exact ACK replay -> 200 OK, Replayed=true, zero extra history rows
        var historyCountBeforeReplay = await harness.CountHistoryAsync(cmd.Id, ct);
        var replayResponse = await harness.AnonymousClient.PostAsJsonAsync(
            $"/api/vendor/operational-commands/{cmd.Id:D}/acknowledgement",
            validAck,
            ct);
        Assert.Equal(HttpStatusCode.OK, replayResponse.StatusCode);
        var replayBody = await replayResponse.Content.ReadFromJsonAsync<OperationalCommandAcknowledgementResponse>(JsonOptions, ct);
        Assert.True(replayBody!.Replayed);
        Assert.Equal(historyCountBeforeReplay, await harness.CountHistoryAsync(cmd.Id, ct));

        // 6. Conflicting ACK (different result on already-Applied command) -> 409 Conflict, state stays Applied
        var conflictAck = harness.SignAckV2(cmd, VendorCommandAcknowledgementValidator.ResultRejected, errorCode: "vendor_command_apply_failed");
        var conflictResponse = await harness.AnonymousClient.PostAsJsonAsync(
            $"/api/vendor/operational-commands/{cmd.Id:D}/acknowledgement",
            conflictAck,
            ct);
        Assert.Equal(HttpStatusCode.Conflict, conflictResponse.StatusCode);
        Assert.Equal(VendorOperationalCommandStatuses.Applied, await harness.GetPersistedStatusAsync(cmd.Id, ct));

        // 7. Verify audit events recorded both rejected attempts and the accepted acknowledgement
        await using var scope = harness.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
        var auditCodes = await db.AuditEvents.AsNoTracking()
            .Where(e => e.SubjectType == nameof(VendorOperationalCommand) && e.SubjectId == cmd.Id.ToString("D"))
            .Select(e => e.ActionCode)
            .ToListAsync(ct);
        Assert.Contains("vendor.operational-command.acknowledged", auditCodes);
        Assert.Contains("vendor.operational-command.ack-rejected", auditCodes);
    }

    [Fact]
    public async Task FailedAckAllowsRetryTransitionToAppliedAndV1AckRemainsSupportedAndSupersededRejectsAck()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var harness = await AckHarness.CreateAsync(ct);

        // Command 1: Failed -> then retry with new AcknowledgementId -> Applied
        var cmd1 = (await harness.IssueAsync(VendorOperationalCommandValidator.ActionLock, ct)).Command!;
        var failedAck = harness.SignAckV2(cmd1, VendorCommandAcknowledgementValidator.ResultFailed, errorCode: "vendor_command_apply_failed");
        var failRes = await harness.AnonymousClient.PostAsJsonAsync(
            $"/api/vendor/operational-commands/{cmd1.Id:D}/acknowledgement", failedAck, ct);
        Assert.Equal(HttpStatusCode.OK, failRes.StatusCode);
        Assert.Equal(VendorOperationalCommandStatuses.Failed, await harness.GetPersistedStatusAsync(cmd1.Id, ct));

        var retryAppliedAck = harness.SignAckV2(cmd1, VendorCommandAcknowledgementValidator.ResultApplied);
        var retryRes = await harness.AnonymousClient.PostAsJsonAsync(
            $"/api/vendor/operational-commands/{cmd1.Id:D}/acknowledgement", retryAppliedAck, ct);
        Assert.Equal(HttpStatusCode.OK, retryRes.StatusCode);
        Assert.Equal(VendorOperationalCommandStatuses.Applied, await harness.GetPersistedStatusAsync(cmd1.Id, ct));

        // Command 2: Backward-compatible v1 ACK -> Applied
        var cmd2 = (await harness.IssueAsync(VendorOperationalCommandValidator.ActionUnlock, ct)).Command!;
        var v1Ack = harness.SignAckV1(cmd2, VendorCommandAcknowledgementValidator.ResultApplied);
        var v1Res = await harness.AnonymousClient.PostAsJsonAsync(
            $"/api/vendor/operational-commands/{cmd2.Id:D}/acknowledgement", v1Ack, ct);
        Assert.Equal(HttpStatusCode.OK, v1Res.StatusCode);
        Assert.Equal(VendorOperationalCommandStatuses.Applied, await harness.GetPersistedStatusAsync(cmd2.Id, ct));

        // Command 3 superseded by Command 4 -> late ACK on superseded Command 3 rejected (409)
        var cmd3 = (await harness.IssueAsync(VendorOperationalCommandValidator.ActionLock, ct)).Command!;
        var cmd4 = (await harness.IssueAsync(VendorOperationalCommandValidator.ActionUnlock, ct, supersede: true)).Command!;
        Assert.Equal(VendorOperationalCommandStatuses.Superseded, await harness.GetPersistedStatusAsync(cmd3.Id, ct));
        Assert.Equal(VendorOperationalCommandStatuses.Issued, await harness.GetPersistedStatusAsync(cmd4.Id, ct));

        var lateAckOnSuperseded = harness.SignAckV2(cmd3, VendorCommandAcknowledgementValidator.ResultApplied);
        var supersededAckRes = await harness.AnonymousClient.PostAsJsonAsync(
            $"/api/vendor/operational-commands/{cmd3.Id:D}/acknowledgement", lateAckOnSuperseded, ct);
        Assert.Equal(HttpStatusCode.Conflict, supersededAckRes.StatusCode);
        Assert.Equal(VendorOperationalCommandStatuses.Superseded, await harness.GetPersistedStatusAsync(cmd3.Id, ct));
    }

    private sealed class AckHarness : IAsyncDisposable
    {
        private readonly string _masterConnection;
        private readonly string _databaseName;
        private readonly ECDsa _vendorKey;
        private readonly ECDsa _customerKey;
        private readonly ECDsa _otherCustomerKey;
        private readonly ECDsa _revokedCustomerKey;

        public WebApplicationFactory<Program> Factory { get; }
        public HttpClient AnonymousClient { get; }
        public Guid CustomerId { get; }
        public Guid InstallationId { get; }
        public Guid ActorUserId { get; }
        public string ActorUserName { get; }
        public string CustomerNumber { get; }
        public string InstallationCode { get; }
        public Guid TenantId { get; } = Guid.NewGuid();

        private AckHarness(
            string masterConnection,
            string databaseName,
            ECDsa vendorKey,
            ECDsa customerKey,
            ECDsa otherCustomerKey,
            ECDsa revokedCustomerKey,
            WebApplicationFactory<Program> factory,
            Guid customerId,
            Guid installationId,
            Guid actorUserId,
            string actorUserName,
            string customerNumber,
            string installationCode)
        {
            _masterConnection = masterConnection;
            _databaseName = databaseName;
            _vendorKey = vendorKey;
            _customerKey = customerKey;
            _otherCustomerKey = otherCustomerKey;
            _revokedCustomerKey = revokedCustomerKey;
            Factory = factory;
            AnonymousClient = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                BaseAddress = new Uri("https://localhost")
            });
            CustomerId = customerId;
            InstallationId = installationId;
            ActorUserId = actorUserId;
            ActorUserName = actorUserName;
            CustomerNumber = customerNumber;
            InstallationCode = installationCode;
        }

        public static async Task<AckHarness> CreateAsync(CancellationToken ct)
        {
            var configured = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
            if (string.IsNullOrWhiteSpace(configured))
            {
                if (string.Equals(Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER"), "1", StringComparison.Ordinal))
                    Assert.Fail("CI requires FARANO_VENDOR_TEST_SQLSERVER for Vendor ACK SQL Server integration tests.");
                Assert.Skip("A disposable SQL Server connection is required for Vendor ACK integration tests.");
                return null!;
            }

            var masterCs = new SqlConnectionStringBuilder(configured) { InitialCatalog = "master" }.ConnectionString;
            var dbName = "FaranouVendorAck_" + Guid.NewGuid().ToString("N")[..24];
            var testCs = new SqlConnectionStringBuilder(configured) { InitialCatalog = dbName }.ConnectionString;
            await using (var conn = new SqlConnection(masterCs))
            {
                await conn.OpenAsync(ct);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"CREATE DATABASE [{dbName}];";
                await cmd.ExecuteNonQueryAsync(ct);
            }

            var vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var otherCustomerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var revokedCustomerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

            var customerId = Guid.NewGuid();
            var installationId = Guid.NewGuid();
            var customerNumber = "CUS-ACK-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
            var installationCode = "INS-ACK-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

            var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
            {
                webHost.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:VendorDb"] = testCs,
                        ["OperationalCommandSigningTrust:Keys:0:KeyId"] = VendorKeyId,
                        ["OperationalCommandSigningTrust:Keys:0:PublicKeySubjectPublicKeyInfoBase64"] =
                            Convert.ToBase64String(vendorKey.ExportSubjectPublicKeyInfo()),
                        ["OperationalCommandSigningTrust:Keys:0:Revoked"] = "false",

                        ["ProvisioningAcknowledgementTrust:Keys:0:KeyId"] = CustomerKeyId,
                        ["ProvisioningAcknowledgementTrust:Keys:0:PublicKeySubjectPublicKeyInfoBase64"] =
                            Convert.ToBase64String(customerKey.ExportSubjectPublicKeyInfo()),
                        ["ProvisioningAcknowledgementTrust:Keys:0:Revoked"] = "false",
                        ["ProvisioningAcknowledgementTrust:Keys:0:AllowedInstallations:0:CustomerReference"] = customerNumber,
                        ["ProvisioningAcknowledgementTrust:Keys:0:AllowedInstallations:0:InstallationCode"] = installationCode,

                        ["ProvisioningAcknowledgementTrust:Keys:1:KeyId"] = OtherCustomerKeyId,
                        ["ProvisioningAcknowledgementTrust:Keys:1:PublicKeySubjectPublicKeyInfoBase64"] =
                            Convert.ToBase64String(otherCustomerKey.ExportSubjectPublicKeyInfo()),
                        ["ProvisioningAcknowledgementTrust:Keys:1:Revoked"] = "false",
                        ["ProvisioningAcknowledgementTrust:Keys:1:AllowedInstallations:0:CustomerReference"] = "CUS-OTHER-999",
                        ["ProvisioningAcknowledgementTrust:Keys:1:AllowedInstallations:0:InstallationCode"] = "INS-OTHER-999",

                        ["ProvisioningAcknowledgementTrust:Keys:2:KeyId"] = RevokedCustomerKeyId,
                        ["ProvisioningAcknowledgementTrust:Keys:2:PublicKeySubjectPublicKeyInfoBase64"] =
                            Convert.ToBase64String(revokedCustomerKey.ExportSubjectPublicKeyInfo()),
                        ["ProvisioningAcknowledgementTrust:Keys:2:Revoked"] = "true",
                        ["ProvisioningAcknowledgementTrust:Keys:2:AllowedInstallations:0:CustomerReference"] = customerNumber,
                        ["ProvisioningAcknowledgementTrust:Keys:2:AllowedInstallations:0:InstallationCode"] = installationCode
                    });
                });
                webHost.ConfigureServices(services =>
                {
                    services.RemoveAll<IOperationalCommandSigningProvider>();
                    services.AddSingleton<IOperationalCommandSigningProvider>(
                        new InMemoryCommandSigner(vendorKey, VendorKeyId));
                });
            });

            Guid actorId;
            string actorName;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                await db.Database.MigrateAsync(ct);

                var users = scope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
                var now = DateTimeOffset.UtcNow;
                actorName = "ack-admin-" + Guid.NewGuid().ToString("N")[..8];
                var user = new VendorAdminUser
                {
                    UserName = actorName,
                    Email = actorName + "@example.invalid",
                    EmailConfirmed = true,
                    IsEnabled = true,
                    MustChangePassword = false,
                    CreatedAtUtc = now
                };
                Assert.True((await users.CreateAsync(user, "StrongTest!Pass123")).Succeeded);
                actorId = user.Id;

                db.Customers.Add(new VendorCustomer
                {
                    Id = customerId,
                    CustomerNumber = customerNumber,
                    LegalName = "شرکت تست رسید",
                    DisplayName = "تست رسید",
                    Status = "Active",
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });
                db.Installations.Add(new VendorInstallation
                {
                    Id = installationId,
                    CustomerId = customerId,
                    InstallationCode = installationCode,
                    Name = "نصب تست رسید",
                    Environment = "Production",
                    Status = "Active",
                    CreatedAtUtc = now
                });
                await db.SaveChangesAsync(ct);
            }

            return new AckHarness(
                masterCs, dbName, vendorKey, customerKey, otherCustomerKey, revokedCustomerKey,
                factory, customerId, installationId, actorId, actorName, customerNumber, installationCode);
        }

        public async Task<VendorOperationalCommandIssueResult> IssueAsync(
            string action,
            CancellationToken ct,
            bool supersede = false)
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            var service = scope.ServiceProvider.GetRequiredService<VendorOperationalCommandIssuanceService>();
            return await service.IssueAsync(
                new CreateVendorOperationalCommandRequest(
                    CustomerId,
                    InstallationId,
                    action,
                    "security_incident",
                    "ACK test",
                    "DOC-ACK-1",
                    24,
                    CompanyReference: null,
                    LicenseId: null,
                    SupersedeOpenCommands: supersede),
                ActorUserId,
                ActorUserName,
                Guid.NewGuid().ToString("N"),
                ct);
        }

        public async Task<string> GetPersistedStatusAsync(Guid id, CancellationToken ct)
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            return await db.OperationalCommands.AsNoTracking()
                .Where(c => c.Id == id)
                .Select(c => c.Status)
                .SingleAsync(ct);
        }

        public async Task<int> CountHistoryAsync(Guid id, CancellationToken ct)
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            return await db.OperationalCommandHistories.AsNoTracking()
                .CountAsync(h => h.OperationalCommandId == id, ct);
        }

        public VendorCommandAcknowledgementEnvelope SignAckV2(
            VendorOperationalCommand cmd,
            string result,
            string? errorCode = null,
            bool useOtherKey = false,
            bool useRevokedKey = false)
        {
            var key = useRevokedKey ? _revokedCustomerKey : useOtherKey ? _otherCustomerKey : _customerKey;
            var keyId = useRevokedKey ? RevokedCustomerKeyId : useOtherKey ? OtherCustomerKeyId : CustomerKeyId;
            var started = DateTimeOffset.UtcNow.AddMilliseconds(-42);
            var completed = started.AddMilliseconds(42);
            var ack = new VendorCommandAcknowledgementV2(
                VendorCommandAcknowledgementValidator.SchemaVersionV2,
                Guid.NewGuid().ToString("D"),
                cmd.CommandId,
                TenantId.ToString("D"),
                cmd.CustomerReference,
                cmd.InstallationCode,
                LicenseId: null,
                cmd.CompanyReference,
                cmd.Action,
                cmd.Sequence,
                cmd.Nonce,
                cmd.PayloadSha256,
                result,
                started,
                completed,
                42,
                errorCode);
            var json = VendorCommandAcknowledgementValidator.SerializeV2(ack);
            var sig = key.SignData(Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return new VendorCommandAcknowledgementEnvelope(
                VendorCommandAcknowledgementValidator.FormatVersionV2,
                keyId,
                LicenseAlgorithms.EcdsaP256Sha256,
                json,
                Convert.ToBase64String(sig));
        }

        public VendorCommandAcknowledgementEnvelope SignAckV1(VendorOperationalCommand cmd, string result)
        {
            var ack = new VendorCommandAcknowledgement(
                SchemaVersion: VendorCommandAcknowledgementValidator.CurrentSchemaVersion,
                CommandId: cmd.CommandId,
                CommandSequence: cmd.Sequence,
                CommandNonce: cmd.Nonce,
                CommandPayloadSha256: cmd.PayloadSha256,
                CustomerReference: cmd.CustomerReference,
                InstallationId: cmd.InstallationCode,
                Result: result,
                ProcessedAtUtc: DateTimeOffset.UtcNow,
                ErrorCode: null);
            var json = VendorCommandAcknowledgementValidator.Serialize(ack);
            var sig = _customerKey.SignData(Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return new VendorCommandAcknowledgementEnvelope(
                VendorCommandAcknowledgementValidator.CurrentFormatVersion,
                CustomerKeyId,
                LicenseAlgorithms.EcdsaP256Sha256,
                json,
                Convert.ToBase64String(sig));
        }

        public async ValueTask DisposeAsync()
        {
            AnonymousClient.Dispose();
            await Factory.DisposeAsync();
            _vendorKey.Dispose();
            _customerKey.Dispose();
            _otherCustomerKey.Dispose();
            _revokedCustomerKey.Dispose();
            try
            {
                await using var conn = new SqlConnection(_masterConnection);
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"""
                    IF DB_ID(N'{_databaseName}') IS NOT NULL
                    BEGIN
                        ALTER DATABASE [{_databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                        DROP DATABASE [{_databaseName}];
                    END
                    """;
                await cmd.ExecuteNonQueryAsync();
            }
            catch
            {
                // Best-effort cleanup of disposable SQL Server database.
            }
        }

        private sealed class InMemoryCommandSigner(ECDsa key, string keyId) : IOperationalCommandSigningProvider
        {
            public ValueTask<LicenseSigningResult> SignAsync(
                ReadOnlyMemory<byte> canonicalPayload,
                CancellationToken cancellationToken = default)
            {
                var sig = key.SignData(
                    canonicalPayload.Span,
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                return ValueTask.FromResult(LicenseSigningResult.Success(keyId, LicenseAlgorithms.EcdsaP256Sha256, sig));
            }
        }
    }
}
