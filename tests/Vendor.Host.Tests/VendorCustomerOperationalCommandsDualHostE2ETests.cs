extern alias CustomerServer;

using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Domain;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

using CustomerLicensing = CustomerServer::Infrastructure.Licensing;
using CustomerProvisioning = CustomerServer::Infrastructure.Provisioning;
using CustomerVendorCommands = CustomerServer::Infrastructure.VendorCommands;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Stage 6 Real SQL Server Dual-Host End-to-End Integration Test Suite covering all 22 scenarios:
/// 1. Lock issue (Vendor) -> 2. Customer receive -> 3. Signature verify -> 4. Ownership/scope verify ->
/// 5. Real Lock execution (D-026/D-098) -> 6. Signed ACK v2 -> 7. Vendor receive ACK -> 8. Applied confirm ->
/// 9. Unlock lifecycle -> 10. Duplicate command -> 11. Duplicate ACK -> 12. Invalid signature ->
/// 13. Invalid/revoked key -> 14. Expired command -> 15. Superseded command ->
/// 16. Disconnect during command delivery -> 17. Disconnect during ACK delivery -> 18. Retry after reconnect ->
/// 19. Concurrent commands for different companies -> 20. Installation-wide + company overlap ->
/// 21. Execution failure &amp; retry -> 22. No accidental lock on hardware change (D-099).
/// Runs against two independent disposable SQL Server databases (Vendor DB + Customer DB).
/// </summary>
public sealed class VendorCustomerOperationalCommandsDualHostE2ETests
{
    private const string VendorKeyId = "e2e-vendor-opcmd-key-v1";
    private const string CustomerAckKeyId = "e2e-customer-ack-key-v1";
    private const string UntrustedKeyId = "e2e-untrusted-key-v1";
    private const string RevokedAckKeyId = "e2e-revoked-ack-key-v1";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    [Fact]
    public async Task E2E_01To09_FullLockAndUnlockLifecycleBetweenVendorAndCustomerWithSignedAckV2AndRuntimeGate()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var harness = await DualHostHarness.CreateAsync(ct);

        // Scenarios 1-5: Vendor issues Lock -> Customer verifies signature & ownership -> executes real Lock
        var lockIssued = await harness.IssueVendorCommandAsync(VendorOperationalCommandValidator.ActionLock, ct);
        Assert.True(lockIssued.Succeeded, lockIssued.ErrorCode);
        var lockCmd = lockIssued.Command!;
        var lockEnvelope = JsonSerializer.Deserialize<VendorOperationalCommandEnvelope>(lockCmd.EnvelopeJson, JsonOptions)!;

        var customerLockResult = await harness.DeliverToCustomerAsync(lockEnvelope, ct);
        Assert.True(customerLockResult.Success, customerLockResult.ErrorCode);
        Assert.True(customerLockResult.Applied);
        Assert.False(customerLockResult.Replayed);
        Assert.Equal(VendorOperationalCommandInbox.StateApplied, customerLockResult.State);
        Assert.NotNull(customerLockResult.Acknowledgement);

        // Verify D-026 (no data deletion, Dedicated allows reads & blocks writes) + D-098 (Cloud blocks login, keeps recovery open)
        Assert.True((await harness.ResolveCustomerControlAsync(harness.CompanyAId, ct)).InstallationLocked);
        Assert.Equal(2, await harness.CountCustomerCompaniesAsync(ct));
        Assert.Equal(StatusCodes.Status200OK, await harness.InvokeCustomerGateAsync("GET", "/api/v1/accounting/journals", CustomerLicensing.LicenseDeploymentModes.Dedicated));
        Assert.Equal(StatusCodes.Status403Forbidden, await harness.InvokeCustomerGateAsync("POST", "/api/v1/accounting/journals", CustomerLicensing.LicenseDeploymentModes.Dedicated));
        Assert.Equal(StatusCodes.Status403Forbidden, await harness.InvokeCustomerGateAsync("POST", "/account/login", CustomerLicensing.LicenseDeploymentModes.Cloud));
        Assert.Equal(StatusCodes.Status200OK, await harness.InvokeCustomerGateAsync("POST", "/api/v1/licensing/vendor-commands/apply", CustomerLicensing.LicenseDeploymentModes.Cloud));
        Assert.Equal(StatusCodes.Status200OK, await harness.InvokeCustomerGateAsync("POST", "/account/logout", CustomerLicensing.LicenseDeploymentModes.Cloud));

        // Scenarios 6-8: Signed ACK v2 -> Vendor M2M intake -> Confirmed Applied with real execution timing
        var ackResp = await harness.SendAckToVendorAsync(lockCmd.Id, customerLockResult.Acknowledgement!, ct);
        Assert.Equal(HttpStatusCode.OK, ackResp.StatusCode);
        var ackBody = await ackResp.Content.ReadFromJsonAsync<OperationalCommandAcknowledgementResponse>(JsonOptions, ct);
        Assert.NotNull(ackBody);
        Assert.Equal(VendorOperationalCommandStatuses.Applied, ackBody!.PersistedStatus);
        Assert.False(ackBody.Replayed);
        Assert.Equal(CustomerAckKeyId, ackBody.AcknowledgementKeyId);
        Assert.True(ackBody.ProcessingMilliseconds >= 0);

        // Scenario 9: Vendor issues Unlock -> Customer executes Unlock -> Signed ACK v2 -> Vendor confirms Applied -> Access restored
        var unlockIssued = await harness.IssueVendorCommandAsync(VendorOperationalCommandValidator.ActionUnlock, ct);
        Assert.True(unlockIssued.Succeeded, unlockIssued.ErrorCode);
        var unlockCmd = unlockIssued.Command!;
        var unlockEnvelope = JsonSerializer.Deserialize<VendorOperationalCommandEnvelope>(unlockCmd.EnvelopeJson, JsonOptions)!;

        var customerUnlockResult = await harness.DeliverToCustomerAsync(unlockEnvelope, ct);
        Assert.True(customerUnlockResult.Success, customerUnlockResult.ErrorCode);
        Assert.True(customerUnlockResult.Applied);
        Assert.NotNull(customerUnlockResult.Acknowledgement);

        Assert.False((await harness.ResolveCustomerControlAsync(harness.CompanyAId, ct)).IsLocked);
        Assert.Equal(StatusCodes.Status200OK, await harness.InvokeCustomerGateAsync("POST", "/api/v1/accounting/journals", CustomerLicensing.LicenseDeploymentModes.Dedicated));
        Assert.Equal(StatusCodes.Status200OK, await harness.InvokeCustomerGateAsync("POST", "/account/login", CustomerLicensing.LicenseDeploymentModes.Cloud));

        var unlockAckResp = await harness.SendAckToVendorAsync(unlockCmd.Id, customerUnlockResult.Acknowledgement!, ct);
        Assert.Equal(HttpStatusCode.OK, unlockAckResp.StatusCode);
        Assert.Equal(VendorOperationalCommandStatuses.Applied, await harness.GetVendorCommandStatusAsync(unlockCmd.Id, ct));
    }

    [Fact]
    public async Task E2E_10To15_DuplicatesInvalidSignaturesUntrustedKeysExpiryAndSupersedingFailClosed()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var harness = await DualHostHarness.CreateAsync(ct);

        // Issue sequence 1 Lock and apply cleanly
        var cmd1 = (await harness.IssueVendorCommandAsync(VendorOperationalCommandValidator.ActionLock, ct)).Command!;
        var env1 = JsonSerializer.Deserialize<VendorOperationalCommandEnvelope>(cmd1.EnvelopeJson, JsonOptions)!;
        var res1 = await harness.DeliverToCustomerAsync(env1, ct);
        Assert.True(res1.Success);
        Assert.NotNull(res1.Acknowledgement);
        var ack1Resp = await harness.SendAckToVendorAsync(cmd1.Id, res1.Acknowledgement!, ct);
        Assert.Equal(HttpStatusCode.OK, ack1Resp.StatusCode);

        // Scenario 10: Duplicate command delivery -> idempotent replay returning identical signed ACK, zero new rows
        var dupCmdRes = await harness.DeliverToCustomerAsync(env1, ct);
        Assert.True(dupCmdRes.Success);
        Assert.True(dupCmdRes.Replayed);
        Assert.True(dupCmdRes.Applied);
        Assert.Equal(res1.Acknowledgement!.SignatureBase64, dupCmdRes.Acknowledgement!.SignatureBase64);
        Assert.Equal(1, await harness.CountCustomerInboxRowsAsync(ct));

        // Scenario 11: Duplicate ACK delivery -> idempotent 200 OK (replayed=true), zero state mutation
        var dupAckResp = await harness.SendAckToVendorAsync(cmd1.Id, res1.Acknowledgement!, ct);
        Assert.Equal(HttpStatusCode.OK, dupAckResp.StatusCode);
        var dupAckBody = await dupAckResp.Content.ReadFromJsonAsync<OperationalCommandAcknowledgementResponse>(JsonOptions, ct);
        Assert.True(dupAckBody!.Replayed);

        // Scenario 12: Invalid signature on command AND invalid signature on ACK
        var cmd2 = (await harness.IssueVendorCommandAsync(VendorOperationalCommandValidator.ActionUnlock, ct)).Command!;
        var env2 = JsonSerializer.Deserialize<VendorOperationalCommandEnvelope>(cmd2.EnvelopeJson, JsonOptions)!;
        var badSigCmd = env2 with { SignatureBase64 = Convert.ToBase64String(new byte[64]) };
        var badSigCmdRes = await harness.DeliverToCustomerAsync(badSigCmd, ct);
        Assert.False(badSigCmdRes.Success);
        Assert.Equal(CustomerVendorCommands.VendorCommandCodes.SignatureInvalid, badSigCmdRes.ErrorCode);

        var badSigAck = res1.Acknowledgement! with { SignatureBase64 = Convert.ToBase64String(new byte[64]) };
        var badSigAckResp = await harness.SendAckToVendorAsync(cmd2.Id, badSigAck, ct);
        Assert.Equal(HttpStatusCode.BadRequest, badSigAckResp.StatusCode);
        Assert.Equal(VendorOperationalCommandStatuses.Issued, await harness.GetVendorCommandStatusAsync(cmd2.Id, ct));

        // Scenario 13: Invalid / untrusted / revoked key on command AND on ACK
        var untrustedCmd = env2 with { KeyId = UntrustedKeyId };
        var untrustedCmdRes = await harness.DeliverToCustomerAsync(untrustedCmd, ct);
        Assert.False(untrustedCmdRes.Success);
        Assert.Equal(CustomerVendorCommands.VendorCommandCodes.TrustedKeyInvalid, untrustedCmdRes.ErrorCode);

        var revokedKeyAck = harness.SignAckWithRevokedKey(cmd2);
        var revokedAckResp = await harness.SendAckToVendorAsync(cmd2.Id, revokedKeyAck, ct);
        Assert.Equal(HttpStatusCode.Forbidden, revokedAckResp.StatusCode);
        Assert.Equal(VendorOperationalCommandStatuses.Issued, await harness.GetVendorCommandStatusAsync(cmd2.Id, ct));

        // Scenario 14: Expired command -> both hosts observe time past ExpiresAtUtc -> Customer refuses & emits signed Expired ACK v2 -> Vendor records Expired
        harness.AdvanceClockTo(cmd2.ExpiresAtUtc.AddMinutes(5));
        var expiredRes = await harness.DeliverToCustomerAsync(env2, ct);
        Assert.False(expiredRes.Success);
        Assert.Equal(CustomerVendorCommands.VendorCommandCodes.Expired, expiredRes.ErrorCode);
        Assert.NotNull(expiredRes.Acknowledgement);
        var expiredAckResp = await harness.SendAckToVendorAsync(cmd2.Id, expiredRes.Acknowledgement!, ct);
        Assert.Equal(HttpStatusCode.OK, expiredAckResp.StatusCode);
        Assert.Equal(VendorOperationalCommandStatuses.Expired, await harness.GetVendorCommandStatusAsync(cmd2.Id, ct));

        // Scenario 15: Superseded command -> Vendor supersedes cmd3 with cmd4; late ACK on cmd3 rejected (409), cmd4 applies cleanly
        var cmd3 = (await harness.IssueVendorCommandAsync(VendorOperationalCommandValidator.ActionLock, ct)).Command!;
        var cmd4 = (await harness.IssueVendorCommandAsync(VendorOperationalCommandValidator.ActionUnlock, ct, supersede: true)).Command!;
        Assert.Equal(VendorOperationalCommandStatuses.Superseded, await harness.GetVendorCommandStatusAsync(cmd3.Id, ct));

        var env3 = JsonSerializer.Deserialize<VendorOperationalCommandEnvelope>(cmd3.EnvelopeJson, JsonOptions)!;
        var res3 = await harness.DeliverToCustomerAsync(env3, ct);
        Assert.True(res3.Success);
        Assert.NotNull(res3.Acknowledgement);
        var lateSupersededAckResp = await harness.SendAckToVendorAsync(cmd3.Id, res3.Acknowledgement!, ct);
        Assert.Equal(HttpStatusCode.Conflict, lateSupersededAckResp.StatusCode);
        Assert.Equal(VendorOperationalCommandStatuses.Superseded, await harness.GetVendorCommandStatusAsync(cmd3.Id, ct));

        var env4 = JsonSerializer.Deserialize<VendorOperationalCommandEnvelope>(cmd4.EnvelopeJson, JsonOptions)!;
        var res4 = await harness.DeliverToCustomerAsync(env4, ct);
        Assert.True(res4.Success);
        Assert.True(res4.Applied);
        Assert.Equal(HttpStatusCode.OK, (await harness.SendAckToVendorAsync(cmd4.Id, res4.Acknowledgement!, ct)).StatusCode);
        Assert.Equal(VendorOperationalCommandStatuses.Applied, await harness.GetVendorCommandStatusAsync(cmd4.Id, ct));
    }

    [Fact]
    public async Task E2E_16To18_DisconnectDuringCommandAndAckDeliveryRecoversCleanlyOnReconnect()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var harness = await DualHostHarness.CreateAsync(ct);

        // Issue Lock
        var cmd = (await harness.IssueVendorCommandAsync(VendorOperationalCommandValidator.ActionLock, ct)).Command!;
        var env = JsonSerializer.Deserialize<VendorOperationalCommandEnvelope>(cmd.EnvelopeJson, JsonOptions)!;

        // Scenario 16: Customer executes Lock, then network disconnects before response reaches caller
        var initialRes = await harness.DeliverToCustomerAsync(env, ct);
        Assert.True(initialRes.Success);
        Assert.True(initialRes.Applied);
        // Simulate caller never receiving response and retrying command delivery after reconnect
        var retryAfterDisconnect = await harness.DeliverToCustomerAsync(env, ct);
        Assert.True(retryAfterDisconnect.Success);
        Assert.True(retryAfterDisconnect.Replayed);
        Assert.True(retryAfterDisconnect.Applied);
        Assert.NotNull(retryAfterDisconnect.Acknowledgement);

        // Scenario 17: Network disconnects during ACK delivery -> Vendor still sees Issued; Customer retains stored ACK JSON
        Assert.Equal(VendorOperationalCommandStatuses.Issued, await harness.GetVendorCommandStatusAsync(cmd.Id, ct));
        var storedAckFromCustomerDb = await harness.ReadStoredAckFromCustomerDbAsync(Guid.ParseExact(cmd.CommandId, "D"), ct);
        Assert.NotNull(storedAckFromCustomerDb);

        // Scenario 18: Reconnect & deliver retained signed ACK -> Vendor verifies & confirms Applied cleanly
        var reconnectAckResp = await harness.SendAckToVendorAsync(cmd.Id, storedAckFromCustomerDb!, ct);
        Assert.Equal(HttpStatusCode.OK, reconnectAckResp.StatusCode);
        Assert.Equal(VendorOperationalCommandStatuses.Applied, await harness.GetVendorCommandStatusAsync(cmd.Id, ct));
    }

    [Fact]
    public async Task E2E_19To22_CompanyConcurrencyOverlapExecutionFailureRetryAndHardwareChangeSafety()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var harness = await DualHostHarness.CreateAsync(ct);

        // Scenario 19: Concurrent commands for Company A & Company B -> both succeed on Vendor and isolate locks on Customer
        var issueATask = Task.Run(() => harness.IssueVendorCommandAsync(
            VendorOperationalCommandValidator.ActionLock, ct, companyReference: harness.CompanyARef), CancellationToken.None);
        var issueBTask = Task.Run(() => harness.IssueVendorCommandAsync(
            VendorOperationalCommandValidator.ActionLock, ct, companyReference: harness.CompanyBRef), CancellationToken.None);
        var issuedPair = await Task.WhenAll(issueATask, issueBTask);
        Assert.All(issuedPair, r => Assert.True(r.Succeeded, r.ErrorCode));

        // Deliver Company A lock ONLY to Customer (in sequence order if B got lower sequence, deliver both or check ordering)
        var orderedPair = issuedPair.Select(r => r.Command!).OrderBy(c => c.Sequence).ToArray();
        var firstCompanyCmd = orderedPair[0];
        var secondCompanyCmd = orderedPair[1];
        var firstCompanyEnv = JsonSerializer.Deserialize<VendorOperationalCommandEnvelope>(firstCompanyCmd.EnvelopeJson, JsonOptions)!;
        var firstRes = await harness.DeliverToCustomerAsync(firstCompanyEnv, ct);
        Assert.True(firstRes.Success, firstRes.ErrorCode);
        Assert.True(firstRes.Applied);

        var firstLockedCompanyId = firstCompanyCmd.CompanyReference == harness.CompanyARef ? harness.CompanyAId : harness.CompanyBId;
        var otherCompanyId = firstLockedCompanyId == harness.CompanyAId ? harness.CompanyBId : harness.CompanyAId;
        Assert.True((await harness.ResolveCustomerControlAsync(firstLockedCompanyId, ct)).CompanyLocked);
        Assert.False((await harness.ResolveCustomerControlAsync(otherCompanyId, ct)).IsLocked);

        // Scenario 20: Installation-wide + company overlap blocked without supersede, allowed with supersede
        var overlapRefused = await harness.IssueVendorCommandAsync(
            VendorOperationalCommandValidator.ActionLock, ct, companyReference: null, supersede: false);
        Assert.False(overlapRefused.Succeeded);
        Assert.Equal("operational_command_open_conflict", overlapRefused.ErrorCode);

        var overlapSupersede = await harness.IssueVendorCommandAsync(
            VendorOperationalCommandValidator.ActionLock, ct, companyReference: null, supersede: true);
        Assert.True(overlapSupersede.Succeeded, overlapSupersede.ErrorCode);
        Assert.Equal(VendorOperationalCommandStatuses.Superseded, await harness.GetVendorCommandStatusAsync(secondCompanyCmd.Id, ct));

        // Scenario 21: Customer execution failure -> Failed ACK -> Vendor records Failed -> retry succeeds -> Vendor confirms Applied
        var wideCmd = overlapSupersede.Command!;
        var wideEnv = JsonSerializer.Deserialize<VendorOperationalCommandEnvelope>(wideCmd.EnvelopeJson, JsonOptions)!;
        var failOnce = new FailOnceEffectHook();

        var failRes = await harness.DeliverToCustomerAsync(wideEnv, ct, effectHook: failOnce);
        Assert.False(failRes.Success);
        Assert.False(failRes.Applied);
        Assert.Equal(VendorOperationalCommandInbox.StateFailed, failRes.State);
        Assert.NotNull(failRes.Acknowledgement);

        var vendorFailAckResp = await harness.SendAckToVendorAsync(wideCmd.Id, failRes.Acknowledgement!, ct);
        Assert.Equal(HttpStatusCode.OK, vendorFailAckResp.StatusCode);
        Assert.Equal(VendorOperationalCommandStatuses.Failed, await harness.GetVendorCommandStatusAsync(wideCmd.Id, ct));

        var retryRes = await harness.DeliverToCustomerAsync(wideEnv, ct, effectHook: failOnce);
        Assert.True(retryRes.Success, retryRes.ErrorCode);
        Assert.True(retryRes.Applied);
        Assert.NotNull(retryRes.Acknowledgement);

        var vendorAppliedAckResp = await harness.SendAckToVendorAsync(wideCmd.Id, retryRes.Acknowledgement!, ct);
        Assert.Equal(HttpStatusCode.OK, vendorAppliedAckResp.StatusCode);
        Assert.Equal(VendorOperationalCommandStatuses.Applied, await harness.GetVendorCommandStatusAsync(wideCmd.Id, ct));
        Assert.True((await harness.ResolveCustomerControlAsync(otherCompanyId, ct)).InstallationLocked);

        // Unlock installation cleanly, then Scenario 22: Hardware marker change alone NEVER locks installation (D-099)
        var finalUnlock = (await harness.IssueVendorCommandAsync(VendorOperationalCommandValidator.ActionUnlock, ct)).Command!;
        var finalUnlockEnv = JsonSerializer.Deserialize<VendorOperationalCommandEnvelope>(finalUnlock.EnvelopeJson, JsonOptions)!;
        Assert.True((await harness.DeliverToCustomerAsync(finalUnlockEnv, ct)).Applied);
        Assert.False((await harness.ResolveCustomerControlAsync(harness.CompanyAId, ct)).IsLocked);

        await harness.SimulateCustomerHardwareChangeAsync(ct);
        Assert.False((await harness.ResolveCustomerControlAsync(harness.CompanyAId, ct)).IsLocked);
        Assert.False((await harness.ResolveCustomerControlAsync(harness.CompanyBId, ct)).IsLocked);
    }

    private sealed class FailOnceEffectHook : CustomerVendorCommands.IVendorOperationalCommandEffectHook
    {
        private int _calls;

        public Task BeforeApplyAsync(
            VendorOperationalCommandPayload payload,
            Guid tenantId,
            Guid? companyId,
            CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _calls) == 1)
                throw new InvalidOperationException("Simulated transient E2E execution failure");
            return Task.CompletedTask;
        }
    }

    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset? _overrideUtc;
        public void SetUtcNow(DateTimeOffset value) => _overrideUtc = value;
        public override DateTimeOffset GetUtcNow() => _overrideUtc ?? DateTimeOffset.UtcNow;
    }

    private sealed class DualHostHarness : IAsyncDisposable
    {
        private readonly string _vendorMasterCs;
        private readonly string _customerMasterCs;
        private readonly string _vendorDbName;
        private readonly string _customerDbName;
        private readonly string _customerConnectionString;
        private readonly ECDsa _vendorKey;
        private readonly ECDsa _customerAckKey;
        private readonly ECDsa _revokedAckKey;
        private readonly IConfiguration _customerConfig;
        private readonly MutableTimeProvider _clock;

        public void AdvanceClockTo(DateTimeOffset utcNow) => _clock.SetUtcNow(utcNow);

        public WebApplicationFactory<Program> VendorFactory { get; }
        public HttpClient VendorM2MClient { get; }
        public Guid VendorCustomerId { get; }
        public Guid VendorInstallationId { get; }
        public Guid VendorActorId { get; }
        public string VendorActorName { get; }
        public string CustomerReference { get; }
        public string InstallationCode { get; }
        public Guid CustomerTenantId { get; }
        public Guid CompanyAId { get; }
        public Guid CompanyBId { get; }
        public string CompanyARef { get; }
        public string CompanyBRef { get; }

        private DualHostHarness(
            string vendorMasterCs,
            string customerMasterCs,
            string vendorDbName,
            string customerDbName,
            string customerConnectionString,
            ECDsa vendorKey,
            ECDsa customerAckKey,
            ECDsa revokedAckKey,
            IConfiguration customerConfig,
            MutableTimeProvider clock,
            WebApplicationFactory<Program> vendorFactory,
            Guid vendorCustomerId,
            Guid vendorInstallationId,
            Guid vendorActorId,
            string vendorActorName,
            string customerReference,
            string installationCode,
            Guid customerTenantId,
            Guid companyAId,
            Guid companyBId,
            string companyARef,
            string companyBRef)
        {
            _vendorMasterCs = vendorMasterCs;
            _customerMasterCs = customerMasterCs;
            _vendorDbName = vendorDbName;
            _customerDbName = customerDbName;
            _customerConnectionString = customerConnectionString;
            _vendorKey = vendorKey;
            _customerAckKey = customerAckKey;
            _revokedAckKey = revokedAckKey;
            _customerConfig = customerConfig;
            _clock = clock;
            VendorFactory = vendorFactory;
            VendorM2MClient = vendorFactory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                BaseAddress = new Uri("https://localhost")
            });
            VendorCustomerId = vendorCustomerId;
            VendorInstallationId = vendorInstallationId;
            VendorActorId = vendorActorId;
            VendorActorName = vendorActorName;
            CustomerReference = customerReference;
            InstallationCode = installationCode;
            CustomerTenantId = customerTenantId;
            CompanyAId = companyAId;
            CompanyBId = companyBId;
            CompanyARef = companyARef;
            CompanyBRef = companyBRef;
        }

        public static async Task<DualHostHarness> CreateAsync(CancellationToken ct)
        {
            var vendorBaseCs = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
            var customerBaseCs = Environment.GetEnvironmentVariable("FARANOU_TEST_SQLSERVER");
            if (string.IsNullOrWhiteSpace(vendorBaseCs) || string.IsNullOrWhiteSpace(customerBaseCs))
            {
                const string message = "Dual-host operational commands E2E requires FARANO_VENDOR_TEST_SQLSERVER and FARANOU_TEST_SQLSERVER.";
                if (Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER") == "1" ||
                    Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
                    Assert.Fail(message);
                Assert.Skip(message);
                return null!;
            }

            var vendorMasterCs = new SqlConnectionStringBuilder(vendorBaseCs) { InitialCatalog = "master" }.ConnectionString;
            var customerMasterCs = new SqlConnectionStringBuilder(customerBaseCs) { InitialCatalog = "master" }.ConnectionString;
            var vendorDbName = "FaranouVendorOpE2E_" + Guid.NewGuid().ToString("N")[..20];
            var customerDbName = "FaranouCustomerOpE2E_" + Guid.NewGuid().ToString("N")[..20];
            var vendorCs = new SqlConnectionStringBuilder(vendorBaseCs) { InitialCatalog = vendorDbName }.ConnectionString;
            var customerCs = new SqlConnectionStringBuilder(customerBaseCs) { InitialCatalog = customerDbName }.ConnectionString;

            await CreateDatabaseAsync(vendorMasterCs, vendorDbName, ct);
            await CreateDatabaseAsync(customerMasterCs, customerDbName, ct);

            var vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var customerAckKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var revokedAckKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

            var customerReference = "CUS-E2E-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
            var installationCode = "INS-E2E-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
            var companyARef = Guid.NewGuid().ToString("D");
            var companyBRef = Guid.NewGuid().ToString("D");
            var vendorCustomerId = Guid.NewGuid();
            var vendorInstallationId = Guid.NewGuid();
            var vendorLicenseId = Guid.NewGuid();

            var sharedClock = new MutableTimeProvider();
            var vendorFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
            {
                webHost.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:VendorDb"] = vendorCs,
                        ["OperationalCommandSigningTrust:Keys:0:KeyId"] = VendorKeyId,
                        ["OperationalCommandSigningTrust:Keys:0:PublicKeySubjectPublicKeyInfoBase64"] =
                            Convert.ToBase64String(vendorKey.ExportSubjectPublicKeyInfo()),
                        ["OperationalCommandSigningTrust:Keys:0:Revoked"] = "false",

                        ["ProvisioningAcknowledgementTrust:Keys:0:KeyId"] = CustomerAckKeyId,
                        ["ProvisioningAcknowledgementTrust:Keys:0:PublicKeySubjectPublicKeyInfoBase64"] =
                            Convert.ToBase64String(customerAckKey.ExportSubjectPublicKeyInfo()),
                        ["ProvisioningAcknowledgementTrust:Keys:0:Revoked"] = "false",
                        ["ProvisioningAcknowledgementTrust:Keys:0:AllowedInstallations:0:CustomerReference"] = customerReference,
                        ["ProvisioningAcknowledgementTrust:Keys:0:AllowedInstallations:0:InstallationCode"] = installationCode,

                        ["ProvisioningAcknowledgementTrust:Keys:1:KeyId"] = RevokedAckKeyId,
                        ["ProvisioningAcknowledgementTrust:Keys:1:PublicKeySubjectPublicKeyInfoBase64"] =
                            Convert.ToBase64String(revokedAckKey.ExportSubjectPublicKeyInfo()),
                        ["ProvisioningAcknowledgementTrust:Keys:1:Revoked"] = "true",
                        ["ProvisioningAcknowledgementTrust:Keys:1:AllowedInstallations:0:CustomerReference"] = customerReference,
                        ["ProvisioningAcknowledgementTrust:Keys:1:AllowedInstallations:0:InstallationCode"] = installationCode
                    });
                });
                webHost.ConfigureServices(services =>
                {
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(sharedClock);
                    services.RemoveAll<IOperationalCommandSigningProvider>();
                    services.AddSingleton<IOperationalCommandSigningProvider>(
                        new InMemoryVendorCommandSigner(vendorKey, VendorKeyId));
                });
            });

            Guid vendorActorId;
            string vendorActorName;
            await using (var vendorScope = vendorFactory.Services.CreateAsyncScope())
            {
                var vdb = vendorScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                await vdb.Database.MigrateAsync(ct);

                var now = DateTimeOffset.UtcNow;
                var users = vendorScope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
                vendorActorName = "e2e-admin-" + Guid.NewGuid().ToString("N")[..8];
                var user = new VendorAdminUser
                {
                    UserName = vendorActorName,
                    Email = vendorActorName + "@example.invalid",
                    EmailConfirmed = true,
                    IsEnabled = true,
                    MustChangePassword = false,
                    CreatedAtUtc = now
                };
                Assert.True((await users.CreateAsync(user, "StrongE2E!Pass123")).Succeeded);
                vendorActorId = user.Id;

                vdb.Customers.Add(new VendorCustomer
                {
                    Id = vendorCustomerId,
                    CustomerNumber = customerReference,
                    LegalName = "شرکت آزمون دو میزبان",
                    DisplayName = "آزمون دو میزبان",
                    Status = "Active",
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });
                vdb.Installations.Add(new VendorInstallation
                {
                    Id = vendorInstallationId,
                    CustomerId = vendorCustomerId,
                    InstallationCode = installationCode,
                    Name = "نصب آزمون دو میزبان",
                    Environment = "Production",
                    Status = "Active",
                    CreatedAtUtc = now
                });
                vdb.Licenses.Add(new VendorLicense
                {
                    Id = vendorLicenseId,
                    CustomerId = vendorCustomerId,
                    InstallationId = vendorInstallationId,
                    LicenseNumber = "LIC-E2E-001",
                    ProductCode = "farano-accounting",
                    LicenseKind = LicensePayload.KindPerpetual,
                    MaxCompanies = 4,
                    SubsystemsJson = "[\"finance\"]",
                    Status = "Issued",
                    LastIssuedSequence = 1,
                    ValidFromUtc = now.AddDays(-1),
                    CreatedAtUtc = now
                });

                // Seed two bound companies via confirmed provisioning requests so company-scoped commands work
                var provSequence = 1;
                foreach (var (compRef, compName) in new[] { (companyARef, "شرکت اول E2E"), (companyBRef, "شرکت دوم E2E") })
                {
                    var provPayload = new CustomerProvisioningPayload(
                        SchemaVersion: 5,
                        RequestId: Guid.NewGuid().ToString("D"),
                        CustomerReference: customerReference,
                        InstallationId: installationCode,
                        CompanyName: compName,
                        CompanyType: "independent",
                        InitialAdminUserName: "admin_" + compRef[..8],
                        Subsystems: ["finance"],
                        IssuedAtUtc: now.AddDays(-1),
                        ExpiresAtUtc: now.AddHours(24),
                        Nonce: VendorOperationalCommandRules.GenerateNonce(),
                        FiscalPeriodTitle: "سال مالی ۱۴۰۵",
                        FiscalPeriodStartDate: new DateOnly(2026, 3, 21),
                        FiscalPeriodEndDate: new DateOnly(2027, 3, 20),
                        ParentCompanyReference: null,
                        InitialAdminEmail: "admin@e2e.invalid",
                        LicenseId: vendorLicenseId.ToString("D"),
                        Sequence: provSequence++,
                        CompanyReference: compRef);
                    var provJson = JsonSerializer.Serialize(
                        provPayload,
                        new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                    vdb.ProvisioningRequests.Add(new VendorProvisioningRequest
                    {
                        Id = Guid.NewGuid(),
                        CustomerId = vendorCustomerId,
                        InstallationId = vendorInstallationId,
                        RequestId = provPayload.RequestId,
                        Nonce = provPayload.Nonce,
                        PayloadJson = provJson,
                        PayloadSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(provJson))).ToLowerInvariant(),
                        Status = "Confirmed",
                        CreatedAtUtc = now,
                        UpdatedAtUtc = now
                    });
                }

                await vdb.SaveChangesAsync(ct);
            }

            // Migrate and seed Customer SQL Server database
            var customerConfig = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [$"{CustomerVendorCommands.ConfigurationCustomerVendorCommandTrustStore.SectionPath}:{VendorKeyId}"] =
                        Convert.ToBase64String(vendorKey.ExportSubjectPublicKeyInfo()),
                    [$"{CustomerProvisioning.ConfigurationCustomerProvisioningAcknowledgementTrustStore.SectionPath}:{CustomerAckKeyId}"] =
                        Convert.ToBase64String(customerAckKey.ExportSubjectPublicKeyInfo())
                })
                .Build();

            Guid customerTenantId;
            Guid companyAId;
            Guid companyBId;
            await using (var cdb = CreateCustomerDbContext(customerCs))
            {
                await cdb.Database.MigrateAsync(ct);

                var tenant = new Tenant
                {
                    CustomerReference = customerReference,
                    Name = "مشتری E2E دو میزبان",
                    IsActive = true
                };
                cdb.Tenants.Add(tenant);

                cdb.InstallationIdentities.Add(new InstallationIdentity
                {
                    InstallationId = installationCode,
                    KeyId = CustomerAckKeyId,
                    KeyVersion = 1,
                    ProviderName = "Microsoft Platform Crypto Provider",
                    AssuranceLevel = InstallationIdentity.AssuranceHardwareTpm,
                    OsInstallationMarkerDigest = new string('a', 64),
                    PublicKeyFingerprint = new string('b', 64),
                    PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(customerAckKey.ExportSubjectPublicKeyInfo()),
                    State = InstallationIdentity.StateCurrent
                });

                var compA = new Company { TenantId = tenant.Id, Name = "شرکت اول E2E", IsActive = true };
                var compB = new Company { TenantId = tenant.Id, Name = "شرکت دوم E2E", IsActive = true };
                cdb.Companies.AddRange(compA, compB);
                cdb.CompanySetupRecords.AddRange(
                    new CompanySetupRecord
                    {
                        CompanyId = compA.Id,
                        CompanyReference = companyARef,
                        InstallationId = installationCode,
                        CreatedAtUtc = DateTime.UtcNow
                    },
                    new CompanySetupRecord
                    {
                        CompanyId = compB.Id,
                        CompanyReference = companyBRef,
                        InstallationId = installationCode,
                        CreatedAtUtc = DateTime.UtcNow
                    });

                await cdb.SaveChangesAsync(ct);
                customerTenantId = tenant.Id;
                companyAId = compA.Id;
                companyBId = compB.Id;
            }

            return new DualHostHarness(
                vendorMasterCs, customerMasterCs, vendorDbName, customerDbName, customerCs,
                vendorKey, customerAckKey, revokedAckKey, customerConfig, sharedClock, vendorFactory,
                vendorCustomerId, vendorInstallationId, vendorActorId, vendorActorName,
                customerReference, installationCode, customerTenantId, companyAId, companyBId,
                companyARef, companyBRef);
        }

        private static Data.DatabaseContext CreateCustomerDbContext(string connectionString) =>
            new(new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseSqlServer(connectionString, sql => sql.MigrationsAssembly(typeof(Data.DatabaseContext).Assembly.FullName))
                .Options);

        public async Task<VendorOperationalCommandIssueResult> IssueVendorCommandAsync(
            string action,
            CancellationToken ct,
            string? companyReference = null,
            bool supersede = false)
        {
            await using var scope = VendorFactory.Services.CreateAsyncScope();
            var svc = scope.ServiceProvider.GetRequiredService<VendorOperationalCommandIssuanceService>();
            return await svc.IssueAsync(
                new CreateVendorOperationalCommandRequest(
                    VendorCustomerId,
                    VendorInstallationId,
                    action,
                    "security_incident",
                    "E2E dual-host command",
                    "E2E-DOC-1",
                    24,
                    companyReference,
                    LicenseId: null,
                    SupersedeOpenCommands: supersede),
                VendorActorId,
                VendorActorName,
                Guid.NewGuid().ToString("N"),
                ct);
        }

        public async Task<CustomerVendorCommands.CustomerVendorCommandResult> DeliverToCustomerAsync(
            VendorOperationalCommandEnvelope envelope,
            CancellationToken ct,
            TimeProvider? clockOverride = null,
            CustomerVendorCommands.IVendorOperationalCommandEffectHook? effectHook = null)
        {
            var clock = clockOverride ?? _clock;
            await using var cdb = CreateCustomerDbContext(_customerConnectionString);
            var provOptions = Options.Create(new CustomerProvisioning.CustomerProvisioningSettings
            {
                CustomerReference = CustomerReference,
                InstallationId = InstallationCode,
                CustomerBoundaryId = Guid.NewGuid()
            });
            var verifier = new CustomerVendorCommands.CustomerVendorCommandVerifier(
                new CustomerVendorCommands.ConfigurationCustomerVendorCommandTrustStore(_customerConfig),
                provOptions,
                clock);
            var ackSigner = new CustomerVendorCommands.CustomerVendorCommandAcknowledgementSigner(
                new InMemoryCustomerAckSigner(_customerAckKey, CustomerAckKeyId),
                new CustomerProvisioning.ConfigurationCustomerProvisioningAcknowledgementTrustStore(_customerConfig),
                clock,
                NullLogger<CustomerVendorCommands.CustomerVendorCommandAcknowledgementSigner>.Instance);
            var consumer = new CustomerVendorCommands.VendorOperationalCommandConsumer(
                cdb,
                verifier,
                Options.Create(new CustomerVendorCommands.VendorOperationalCommandConsumerOptions
                {
                    Enabled = true,
                    ExecuteCommands = true
                }),
                clock,
                NullLogger<CustomerVendorCommands.VendorOperationalCommandConsumer>.Instance,
                ackSigner,
                effectHook);
            return await consumer.ConsumeAsync(envelope, ct);
        }

        public Task<HttpResponseMessage> SendAckToVendorAsync(
            Guid vendorCommandRowId,
            VendorCommandAcknowledgementEnvelope ackEnvelope,
            CancellationToken ct) =>
            VendorM2MClient.PostAsJsonAsync(
                $"/api/vendor/operational-commands/{vendorCommandRowId:D}/acknowledgement",
                ackEnvelope,
                ct);

        public async Task<string> GetVendorCommandStatusAsync(Guid id, CancellationToken ct)
        {
            await using var scope = VendorFactory.Services.CreateAsyncScope();
            var vdb = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            return await vdb.OperationalCommands.AsNoTracking()
                .Where(c => c.Id == id)
                .Select(c => c.Status)
                .SingleAsync(ct);
        }

        public async Task<CustomerVendorCommands.CustomerOperationalControlSnapshot> ResolveCustomerControlAsync(
            Guid? companyId,
            CancellationToken ct)
        {
            await using var cdb = CreateCustomerDbContext(_customerConnectionString);
            var svc = new CustomerVendorCommands.CustomerOperationalControlStateService(
                cdb,
                Options.Create(new CustomerProvisioning.CustomerProvisioningSettings { InstallationId = InstallationCode }));
            return await svc.ResolveAsync(companyId, ct);
        }

        public async Task<int> InvokeCustomerGateAsync(string method, string path, string deploymentMode)
        {
            await using var cdb = CreateCustomerDbContext(_customerConnectionString);
            var services = new ServiceCollection();
            services.AddSingleton(Options.Create(new CustomerLicensing.LicenseRuntimeGateOptions
            {
                Enabled = true,
                DeploymentMode = deploymentMode
            }));
            services.AddSingleton(Options.Create(new CustomerVendorCommands.VendorOperationalCommandConsumerOptions
            {
                Enabled = true,
                ExecuteCommands = true
            }));
            services.AddSingleton<CustomerVendorCommands.ICustomerOperationalControlStateService>(
                new CustomerVendorCommands.CustomerOperationalControlStateService(
                    cdb,
                    Options.Create(new CustomerProvisioning.CustomerProvisioningSettings { InstallationId = InstallationCode })));
            services.AddSingleton<Microsoft.Extensions.Logging.ILogger<CustomerLicensing.LicenseRuntimeGateMiddleware>>(
                NullLogger<CustomerLicensing.LicenseRuntimeGateMiddleware>.Instance);
            // The commercial-license stage is mandatory and resolves ILicenseRuntimeStateService on
            // every non-operational-lock path. This suite asserts operational command lock/unlock
            // enforcement, so it fixes only the commercial license state to Active (a licensed
            // installation); the gate itself stays enabled and no lock assertion is weakened.
            services.AddSingleton<CustomerLicensing.ILicenseRuntimeStateService>(
                new ActiveLicenseRuntimeStateService());

            await using var sp = services.BuildServiceProvider();
            var ctx = new DefaultHttpContext { RequestServices = sp };
            ctx.Request.Method = method;
            ctx.Request.Path = path;

            var middleware = new CustomerLicensing.LicenseRuntimeGateMiddleware(c =>
            {
                c.Response.StatusCode = StatusCodes.Status200OK;
                return Task.CompletedTask;
            });
            await middleware.InvokeAsync(ctx);
            return ctx.Response.StatusCode;
        }

        /// <summary>
        /// Narrowly scoped fixture: fixed Active commercial-license state for the operational-lock
        /// gate harness. Unlicensed/Restricted behaviour is covered by the focused licensing suites.
        /// </summary>
        private sealed class ActiveLicenseRuntimeStateService : CustomerLicensing.ILicenseRuntimeStateService
        {
            public Task<CustomerLicensing.LicenseRuntimeStateSnapshot> ResolveAsync(
                CancellationToken cancellationToken = default) =>
                Task.FromResult(new CustomerLicensing.LicenseRuntimeStateSnapshot(
                    CustomerLicensing.LicenseRuntimeState.Active,
                    CustomerLicensing.LicenseDeploymentModes.Dedicated,
                    Status: null,
                    ErrorCode: null,
                    ValidatedPayload: null,
                    ResolvedAtUtc: DateTimeOffset.UtcNow));
        }

        public async Task<int> CountCustomerCompaniesAsync(CancellationToken ct)
        {
            await using var cdb = CreateCustomerDbContext(_customerConnectionString);
            return await cdb.Companies.AsNoTracking().CountAsync(ct);
        }

        public async Task<int> CountCustomerInboxRowsAsync(CancellationToken ct)
        {
            await using var cdb = CreateCustomerDbContext(_customerConnectionString);
            return await cdb.VendorOperationalCommandInbox.AsNoTracking().CountAsync(ct);
        }

        public async Task<VendorCommandAcknowledgementEnvelope?> ReadStoredAckFromCustomerDbAsync(Guid commandId, CancellationToken ct)
        {
            await using var cdb = CreateCustomerDbContext(_customerConnectionString);
            var json = await cdb.VendorOperationalCommandInbox.AsNoTracking()
                .Where(item => item.CommandId == commandId)
                .Select(item => item.AcknowledgementEnvelopeJson)
                .SingleOrDefaultAsync(ct);
            return string.IsNullOrWhiteSpace(json)
                ? null
                : JsonSerializer.Deserialize<VendorCommandAcknowledgementEnvelope>(json, JsonOptions);
        }

        public async Task SimulateCustomerHardwareChangeAsync(CancellationToken ct)
        {
            await using var cdb = CreateCustomerDbContext(_customerConnectionString);
            var identity = await cdb.InstallationIdentities.SingleAsync(ct);
            identity.OsInstallationMarkerDigest = new string('e', 64);
            await cdb.SaveChangesAsync(ct);
        }

        public VendorCommandAcknowledgementEnvelope SignAckWithRevokedKey(VendorOperationalCommand cmd)
        {
            var now = DateTimeOffset.UtcNow;
            var ack = new VendorCommandAcknowledgementV2(
                VendorCommandAcknowledgementValidator.SchemaVersionV2,
                Guid.NewGuid().ToString("D"),
                cmd.CommandId,
                CustomerTenantId.ToString("D"),
                cmd.CustomerReference,
                cmd.InstallationCode,
                LicenseId: null,
                cmd.CompanyReference,
                cmd.Action,
                cmd.Sequence,
                cmd.Nonce,
                cmd.PayloadSha256,
                VendorCommandAcknowledgementValidator.ResultApplied,
                now.AddMilliseconds(-10),
                now,
                10,
                ErrorCode: null);
            var json = VendorCommandAcknowledgementValidator.SerializeV2(ack);
            var sig = _revokedAckKey.SignData(
                Encoding.UTF8.GetBytes(json),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return new VendorCommandAcknowledgementEnvelope(
                VendorCommandAcknowledgementValidator.FormatVersionV2,
                RevokedAckKeyId,
                LicenseAlgorithms.EcdsaP256Sha256,
                json,
                Convert.ToBase64String(sig));
        }

        private static async Task CreateDatabaseAsync(string masterCs, string dbName, CancellationToken ct)
        {
            await using var conn = new SqlConnection(masterCs);
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE [{dbName}];";
            await cmd.ExecuteNonQueryAsync(ct);
        }

        private static async Task DropDatabaseQuietlyAsync(string masterCs, string dbName)
        {
            try
            {
                await using var conn = new SqlConnection(masterCs);
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"""
                    IF DB_ID(N'{dbName}') IS NOT NULL
                    BEGIN
                        ALTER DATABASE [{dbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                        DROP DATABASE [{dbName}];
                    END
                    """;
                await cmd.ExecuteNonQueryAsync();
            }
            catch
            {
                // Best-effort cleanup of disposable SQL Server database.
            }
        }

        public async ValueTask DisposeAsync()
        {
            VendorM2MClient.Dispose();
            await VendorFactory.DisposeAsync();
            _vendorKey.Dispose();
            _customerAckKey.Dispose();
            _revokedAckKey.Dispose();
            await DropDatabaseQuietlyAsync(_vendorMasterCs, _vendorDbName);
            await DropDatabaseQuietlyAsync(_customerMasterCs, _customerDbName);
        }

        private sealed class InMemoryVendorCommandSigner(ECDsa key, string keyId) : IOperationalCommandSigningProvider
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

        private sealed class InMemoryCustomerAckSigner(ECDsa key, string keyId)
            : CustomerProvisioning.ICustomerProvisioningAcknowledgementSigningProvider
        {
            public Task<CustomerProvisioning.CustomerProvisioningAcknowledgementSigningResult> SignAsync(
                ReadOnlyMemory<byte> canonicalAcknowledgementUtf8,
                CancellationToken cancellationToken)
            {
                var sig = key.SignData(
                    canonicalAcknowledgementUtf8.Span,
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                return Task.FromResult(new CustomerProvisioning.CustomerProvisioningAcknowledgementSigningResult(
                    true, keyId, Convert.ToBase64String(sig), null));
            }
        }
    }
}
