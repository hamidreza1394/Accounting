using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Data;
using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Infrastructure.VendorCommands;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// Live SQL Server verification of Stage 2 (real operational Lock/Unlock execution &amp; runtime gate
/// enforcement per D-026/D-098/D-099) and Stage 3 (signed ACK v2 generation, self-verification,
/// failure retry, replay idempotency, and append-only immutability).
/// </summary>
public sealed class VendorOperationalCommandExecutionSqlServerTests
{
    private const string VendorKeyId = "vendor-exec-key-1";
    private const string CustomerAckKeyId = "customer-ack-key-1";
    private const string InstallationId = "install-exec-sql-001";
    private const string CustomerReference = "customer-exec-sql-001";

    [Fact]
    public async Task LockAndUnlockExecuteRealControlTransitionsProduceSignedAckV2AndPreserveData()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithHarnessAsync(async harness =>
        {
            // 1. Apply installation-wide Lock (sequence 1)
            var lockEnvelope = harness.SignCommand(sequence: 1, action: VendorOperationalCommandValidator.ActionLock);
            var lockResult = await harness.ConsumeAsync(lockEnvelope);

            Assert.True(lockResult.Success, lockResult.ErrorCode);
            Assert.True(lockResult.Applied);
            Assert.False(lockResult.Replayed);
            Assert.Equal(VendorOperationalCommandInbox.StateApplied, lockResult.State);
            Assert.NotNull(lockResult.Acknowledgement);

            // Verify ACK v2 signature & binding against Customer public key
            var lockSha = VendorOperationalCommandValidator.ComputePayloadSha256(lockEnvelope.PayloadJson);
            Assert.True(VendorCommandAcknowledgementValidator.TryValidateAndVerifyV2(
                lockResult.Acknowledgement,
                harness.CustomerAckPublicKey,
                harness.ExtractCommandId(lockEnvelope),
                expectedCommandSequence: 1,
                expectedCommandNonce: harness.ExtractNonce(lockEnvelope),
                expectedCommandPayloadSha256: lockSha,
                expectedCustomerReference: CustomerReference,
                expectedInstallationId: InstallationId,
                expectedCompanyReference: null,
                expectedLicenseId: null,
                expectedAction: VendorOperationalCommandValidator.ActionLock,
                nowUtc: DateTimeOffset.UtcNow,
                out var verifiedLockAck,
                out var lockAckError), lockAckError);
            Assert.NotNull(verifiedLockAck);
            Assert.Equal(VendorCommandAcknowledgementValidator.ResultApplied, verifiedLockAck!.Result);
            Assert.Equal(harness.TenantId.ToString("D"), verifiedLockAck.TenantId);
            Assert.NotNull(verifiedLockAck.ProcessingStartedAtUtc);
            Assert.NotNull(verifiedLockAck.ProcessingCompletedAtUtc);
            Assert.True(verifiedLockAck.ProcessingMilliseconds >= 0);

            // Verify runtime control state is locked and D-026 preserved all company data
            await using (var db = harness.CreateContext())
            {
                var stateService = new CustomerOperationalControlStateService(db, harness.ProvisioningOptions);
                var lockedSnapshot = await stateService.ResolveAsync(harness.CompanyAId, TestContext.Current.CancellationToken);
                Assert.True(lockedSnapshot.InstallationLocked);
                Assert.True(lockedSnapshot.IsLocked);
                Assert.Equal("installation", lockedSnapshot.LockScope);

                // D-026: zero accounting/company data deleted
                Assert.Equal(2, await db.Companies.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
                Assert.Equal(1, await db.SecurityAuditEvents.AsNoTracking()
                    .CountAsync(e => e.EventType == "VendorCommandApplied", TestContext.Current.CancellationToken));
            }

            // Verify Dedicated middleware: GET allowed (D-026), POST blocked, /api/v1/licensing allowed
            Assert.Equal(StatusCodes.Status200OK, await harness.InvokeGateAsync("GET", "/api/v1/accounting/journals", LicenseDeploymentModes.Dedicated));
            Assert.Equal(StatusCodes.Status403Forbidden, await harness.InvokeGateAsync("POST", "/api/v1/accounting/journals", LicenseDeploymentModes.Dedicated));
            Assert.Equal(StatusCodes.Status200OK, await harness.InvokeGateAsync("POST", "/api/v1/licensing/vendor-commands/apply", LicenseDeploymentModes.Dedicated));

            // Verify Cloud middleware (D-098): normal login/GET blocked, recovery/licensing/logout allowed
            Assert.Equal(StatusCodes.Status403Forbidden, await harness.InvokeGateAsync("POST", "/account/login", LicenseDeploymentModes.Cloud));
            Assert.Equal(StatusCodes.Status403Forbidden, await harness.InvokeGateAsync("GET", "/api/v1/accounting/journals", LicenseDeploymentModes.Cloud));
            Assert.Equal(StatusCodes.Status200OK, await harness.InvokeGateAsync("POST", "/api/v1/licensing/vendor-commands/apply", LicenseDeploymentModes.Cloud));
            Assert.Equal(StatusCodes.Status200OK, await harness.InvokeGateAsync("POST", "/account/logout", LicenseDeploymentModes.Cloud));

            // Replay of the exact same Lock returns stored signed ACK v2 without creating duplicate rows
            var replay = await harness.ConsumeAsync(lockEnvelope);
            Assert.True(replay.Success);
            Assert.True(replay.Replayed);
            Assert.True(replay.Applied);
            Assert.NotNull(replay.Acknowledgement);
            Assert.Equal(lockResult.Acknowledgement!.SignatureBase64, replay.Acknowledgement!.SignatureBase64);

            // 2. Apply installation-wide Unlock (sequence 2)
            var unlockEnvelope = harness.SignCommand(sequence: 2, action: VendorOperationalCommandValidator.ActionUnlock);
            var unlockResult = await harness.ConsumeAsync(unlockEnvelope);
            Assert.True(unlockResult.Success, unlockResult.ErrorCode);
            Assert.True(unlockResult.Applied);
            Assert.NotNull(unlockResult.Acknowledgement);

            await using (var db = harness.CreateContext())
            {
                var stateService = new CustomerOperationalControlStateService(db, harness.ProvisioningOptions);
                var unlockedSnapshot = await stateService.ResolveAsync(harness.CompanyAId, TestContext.Current.CancellationToken);
                Assert.False(unlockedSnapshot.InstallationLocked);
                Assert.False(unlockedSnapshot.IsLocked);
            }

            // Writes and Cloud login are restored after Unlock
            Assert.Equal(StatusCodes.Status200OK, await harness.InvokeGateAsync("POST", "/api/v1/accounting/journals", LicenseDeploymentModes.Dedicated));
            Assert.Equal(StatusCodes.Status200OK, await harness.InvokeGateAsync("POST", "/account/login", LicenseDeploymentModes.Cloud));
        });
    }

    [Fact]
    public async Task CompanyScopedLockBlocksTargetWritesForCompanyAndInfrastructurePrincipals()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithHarnessAsync(async harness =>
        {
            var envelope = harness.SignCommand(
                sequence: 1,
                action: VendorOperationalCommandValidator.ActionLock,
                companyReference: "company-exec-alpha");
            var applied = await harness.ConsumeAsync(envelope);
            Assert.True(applied.Success, applied.ErrorCode);
            Assert.True(applied.Applied);
            Assert.Equal(VendorOperationalCommandInbox.StateApplied, applied.State);

            // The post-auth middleware enforces the target company, not merely installation-wide locks.
            Assert.Equal(StatusCodes.Status403Forbidden, await harness.InvokeCompanyGateAsync(
                "POST", "/api/v1/accounting/journals", LicenseDeploymentModes.Dedicated,
                harness.CompanyAId, Infrastructure.Tenancy.CompanyAccessService.UserAccountKind));
            Assert.Equal(StatusCodes.Status200OK, await harness.InvokeCompanyGateAsync(
                "GET", "/api/v1/accounting/journals", LicenseDeploymentModes.Dedicated,
                harness.CompanyAId, Infrastructure.Tenancy.CompanyAccessService.UserAccountKind));

            // Company B stays writable, and the Infrastructure identity has no general-purpose bypass
            // for an explicitly targeted locked company. The recovery exception remains path-scoped.
            Assert.Equal(StatusCodes.Status200OK, await harness.InvokeCompanyGateAsync(
                "POST", "/api/v1/accounting/journals", LicenseDeploymentModes.Dedicated,
                harness.CompanyBId, Infrastructure.Tenancy.CompanyAccessService.UserAccountKind));
            Assert.Equal(StatusCodes.Status403Forbidden, await harness.InvokeCompanyGateAsync(
                "POST", "/api/v1/accounting/journals", LicenseDeploymentModes.Dedicated,
                harness.CompanyAId, "Infrastructure"));
            Assert.Equal(StatusCodes.Status200OK, await harness.InvokeCompanyGateAsync(
                "POST", "/Account/Login", LicenseDeploymentModes.Dedicated,
                harness.CompanyAId, "Infrastructure", "/licensing/operational-commands"));
        });
    }

    [Fact]
    public async Task AppliedLockPersistsWhenResolvedThroughAFreshDatabaseContext()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithHarnessAsync(async harness =>
        {
            var envelope = harness.SignCommand(sequence: 1, action: VendorOperationalCommandValidator.ActionLock);
            var applied = await harness.ConsumeAsync(envelope);
            Assert.True(applied.Success, applied.ErrorCode);
            Assert.True(applied.Applied);

            // A fresh context/service (the durable state seen by a restarted host) must derive the
            // control state from the committed Applied inbox row, not process-local memory.
            await using var restartedHostContext = harness.CreateContext();
            var restartedState = new CustomerOperationalControlStateService(
                restartedHostContext, harness.ProvisioningOptions);
            var snapshot = await restartedState.ResolveAsync(
                harness.CompanyAId, TestContext.Current.CancellationToken);
            Assert.True(snapshot.InstallationLocked);
            Assert.Equal(Guid.ParseExact(harness.ExtractCommandId(envelope), "D"), snapshot.ActiveLockCommandId);

            // The real runtime middleware also reads from a new database context per request.
            Assert.Equal(StatusCodes.Status403Forbidden, await harness.InvokeGateAsync(
                "POST", "/api/v1/accounting/journals", LicenseDeploymentModes.Dedicated));
        });
    }

    [Fact]
    public async Task TransientExecutionFailureRecordsFailedAckAndSucceedsSafelyOnRetry()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithHarnessAsync(async harness =>
        {
            var envelope = harness.SignCommand(sequence: 1, action: VendorOperationalCommandValidator.ActionLock);
            var failOnceHook = new FailOnceHook();

            // Attempt 1: transient failure -> never reports Applied, signs Failed ACK v2
            var failed = await harness.ConsumeAsync(envelope, effectHook: failOnceHook);
            Assert.False(failed.Success);
            Assert.False(failed.Applied);
            Assert.Equal(VendorCommandCodes.ApplyFailed, failed.ErrorCode);
            Assert.Equal(VendorOperationalCommandInbox.StateFailed, failed.State);
            Assert.NotNull(failed.Acknowledgement);

            var sha = VendorOperationalCommandValidator.ComputePayloadSha256(envelope.PayloadJson);
            Assert.True(VendorCommandAcknowledgementValidator.TryValidateAndVerifyV2(
                failed.Acknowledgement,
                harness.CustomerAckPublicKey,
                harness.ExtractCommandId(envelope),
                1,
                harness.ExtractNonce(envelope),
                sha,
                CustomerReference,
                InstallationId,
                null,
                null,
                VendorOperationalCommandValidator.ActionLock,
                DateTimeOffset.UtcNow,
                out var verifiedFailedAck,
                out var failedAckErr), failedAckErr);
            Assert.Equal(VendorCommandAcknowledgementValidator.ResultFailed, verifiedFailedAck!.Result);
            Assert.Equal(VendorCommandCodes.ApplyFailed, verifiedFailedAck.ErrorCode);

            // Installation is NOT locked after a Failed command
            await using (var db = harness.CreateContext())
            {
                var stateService = new CustomerOperationalControlStateService(db, harness.ProvisioningOptions);
                Assert.False((await stateService.ResolveAsync(null, TestContext.Current.CancellationToken)).IsLocked);
            }

            // Attempt 2: retry same envelope -> succeeds cleanly with State=Applied and signed Applied ACK v2
            var retried = await harness.ConsumeAsync(envelope, effectHook: failOnceHook);
            Assert.True(retried.Success, retried.ErrorCode);
            Assert.True(retried.Applied);
            Assert.False(retried.Replayed);
            Assert.Equal(VendorOperationalCommandInbox.StateApplied, retried.State);
            Assert.NotNull(retried.Acknowledgement);

            await using (var db = harness.CreateContext())
            {
                var stateService = new CustomerOperationalControlStateService(db, harness.ProvisioningOptions);
                Assert.True((await stateService.ResolveAsync(null, TestContext.Current.CancellationToken)).InstallationLocked);
                Assert.Equal(1, await db.VendorOperationalCommandInbox.AsNoTracking()
                    .CountAsync(TestContext.Current.CancellationToken));
            }
        });
    }

    [Fact]
    public async Task HardwareFingerprintChangeNeverTriggersOperationalLockAndImmutableFieldsStayProtected()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithHarnessAsync(async harness =>
        {
            // D-099: hardware drift/change alone never triggers operational lock
            await using (var db = harness.CreateContext())
            {
                var identity = await db.InstallationIdentities.SingleAsync(TestContext.Current.CancellationToken);
                identity.OsInstallationMarkerDigest = new string('f', 64);
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);

                var stateService = new CustomerOperationalControlStateService(db, harness.ProvisioningOptions);
                var snapshot = await stateService.ResolveAsync(harness.CompanyAId, TestContext.Current.CancellationToken);
                Assert.False(snapshot.IsLocked);
            }

            // Apply one command, then prove immutable fields and deletion remain blocked by DatabaseContext
            var envelope = harness.SignCommand(sequence: 1, action: VendorOperationalCommandValidator.ActionLock);
            var applied = await harness.ConsumeAsync(envelope);
            Assert.True(applied.Success);

            await using (var db = harness.CreateContext())
            {
                var row = await db.VendorOperationalCommandInbox.SingleAsync(TestContext.Current.CancellationToken);
                row.Action = VendorOperationalCommandValidator.ActionUnlock;
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    db.SaveChangesAsync(TestContext.Current.CancellationToken));
            }

            await using (var db = harness.CreateContext())
            {
                var row = await db.VendorOperationalCommandInbox.SingleAsync(TestContext.Current.CancellationToken);
                db.VendorOperationalCommandInbox.Remove(row);
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    db.SaveChangesAsync(TestContext.Current.CancellationToken));
            }
        });
    }

    [Fact]
    public async Task NewerCompanyUnlockReopensTargetCompanyAfterInstallationLockAndMissingAckRecoversOnReplay()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithHarnessAsync(async harness =>
        {
            // Installation Lock at sequence 10 (initially applied without ACK signer configured)
            var installLock = harness.SignCommand(sequence: 10, action: VendorOperationalCommandValidator.ActionLock);
            var appliedNoSigner = await harness.ConsumeAsync(installLock, includeAckSigner: false);
            Assert.True(appliedNoSigner.Success);
            Assert.True(appliedNoSigner.Applied);
            Assert.Null(appliedNoSigner.Acknowledgement);

            DateTime? originalCompletedAt;
            await using (var db = harness.CreateContext())
            {
                var row = await db.VendorOperationalCommandInbox.SingleAsync(TestContext.Current.CancellationToken);
                originalCompletedAt = row.ProcessingCompletedAtUtc;
                Assert.Null(row.AcknowledgementEnvelopeJson);
            }

            // Once ACK signer recovers, replaying the identical Applied command lazily signs & persists
            // the ACK from the original execution record without overwriting completion time.
            var recoveredReplay = await harness.ConsumeAsync(installLock, includeAckSigner: true);
            Assert.True(recoveredReplay.Success);
            Assert.True(recoveredReplay.Replayed);
            Assert.True(recoveredReplay.Applied);
            Assert.NotNull(recoveredReplay.Acknowledgement);

            await using (var db = harness.CreateContext())
            {
                var row = await db.VendorOperationalCommandInbox.SingleAsync(TestContext.Current.CancellationToken);
                Assert.Equal(originalCompletedAt, row.ProcessingCompletedAtUtc);
                Assert.False(string.IsNullOrWhiteSpace(row.AcknowledgementEnvelopeJson));
            }

            // Company A Unlock at sequence 11 reopens Company A while Company B remains locked under seq 10.
            var companyAUnlock = harness.SignCommand(
                sequence: 11,
                action: VendorOperationalCommandValidator.ActionUnlock,
                companyReference: "company-exec-alpha");
            var unlockRes = await harness.ConsumeAsync(companyAUnlock);
            Assert.True(unlockRes.Success);
            Assert.True(unlockRes.Applied);

            await using (var db = harness.CreateContext())
            {
                var stateService = new CustomerOperationalControlStateService(db, harness.ProvisioningOptions);
                var stateA = await stateService.ResolveAsync(harness.CompanyAId, TestContext.Current.CancellationToken);
                var stateB = await stateService.ResolveAsync(harness.CompanyBId, TestContext.Current.CancellationToken);

                Assert.False(stateA.IsLocked);
                Assert.False(stateA.InstallationLocked);
                Assert.False(stateA.CompanyLocked);

                Assert.True(stateB.IsLocked);
                Assert.True(stateB.InstallationLocked);
            }
        });
    }

    [Fact]
    public async Task ExecutedLicenseBoundCommandIsAppliedAgainstACurrentRowAndAckEchoesTheLicenseId()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithHarnessAsync(async harness =>
        {
            const string licenseId = "license-exec-sql-001";
            await harness.SeedInstalledLicenseAsync(licenseId, 2, InstalledLicense.StateCurrent);

            var envelope = harness.SignCommand(
                sequence: 1,
                action: VendorOperationalCommandValidator.ActionLock,
                licenseId: licenseId,
                licenseSequence: 2);
            var result = await harness.ConsumeAsync(envelope);

            Assert.True(result.Success, result.ErrorCode);
            Assert.True(result.Applied);
            Assert.Equal(VendorOperationalCommandInbox.StateApplied, result.State);
            Assert.NotNull(result.Acknowledgement);

            // ACK v2 echoes the exact signed license binding; signature is verified against the Customer key.
            var sha = VendorOperationalCommandValidator.ComputePayloadSha256(envelope.PayloadJson);
            Assert.True(VendorCommandAcknowledgementValidator.TryValidateAndVerifyV2(
                result.Acknowledgement,
                harness.CustomerAckPublicKey,
                harness.ExtractCommandId(envelope),
                expectedCommandSequence: 1,
                expectedCommandNonce: harness.ExtractNonce(envelope),
                expectedCommandPayloadSha256: sha,
                expectedCustomerReference: CustomerReference,
                expectedInstallationId: InstallationId,
                expectedCompanyReference: null,
                expectedLicenseId: licenseId,
                expectedAction: VendorOperationalCommandValidator.ActionLock,
                nowUtc: DateTimeOffset.UtcNow,
                out var verified,
                out var verifyError), verifyError);
            Assert.NotNull(verified);
            Assert.Equal(VendorCommandAcknowledgementValidator.ResultApplied, verified!.Result);
            Assert.Equal(licenseId, verified.LicenseId);

            // The stored row persists the license binding exactly as the payload signed.
            await using var db = harness.CreateContext();
            var row = await db.VendorOperationalCommandInbox.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(licenseId, row.LicenseId);
            Assert.Equal(2, row.LicenseSequence);
            Assert.Equal(VendorOperationalCommandInbox.StateApplied, row.State);
        });
    }

    [Fact]
    public async Task ExecutedLicenseBoundCommandIsRefusedWhenOnlyASupersededRowSatisfiesTheSequence()
    {
        // Issue #936 regression: a Superseded row is audit history and must never authorize execution.
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithHarnessAsync(async harness =>
        {
            const string licenseId = "license-exec-sql-002";
            await harness.SeedInstalledLicenseAsync(licenseId, 3, InstalledLicense.StateSuperseded);

            var envelope = harness.SignCommand(
                sequence: 1,
                action: VendorOperationalCommandValidator.ActionLock,
                licenseId: licenseId,
                licenseSequence: 2);
            var result = await harness.ConsumeAsync(envelope);

            Assert.False(result.Success);
            Assert.False(result.Applied);
            Assert.Equal(VendorCommandCodes.BindingMismatch, result.ErrorCode);
            // Binding mismatch never produces an ACK and never persists any row.
            Assert.Null(result.Acknowledgement);

            await using var db = harness.CreateContext();
            Assert.Equal(0, await db.VendorOperationalCommandInbox.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0, await db.SecurityAuditEvents.AsNoTracking()
                .CountAsync(e => e.EntityType == "VendorOperationalCommand", TestContext.Current.CancellationToken));
        });
    }

    [Fact]
    public async Task ASupersededHigherSequenceCannotAuthorizeACommandBeyondTheCurrentRow()
    {
        // Issue #936 regression: the highest-sequence row being Superseded must not authorize a
        // command whose signed sequence only a Current row at >= that sequence can satisfy.
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithHarnessAsync(async harness =>
        {
            const string licenseId = "license-exec-sql-003";
            await harness.SeedInstalledLicenseAsync(licenseId, 2, InstalledLicense.StateCurrent);
            await harness.SeedInstalledLicenseAsync(licenseId, 3, InstalledLicense.StateSuperseded);

            var envelope = harness.SignCommand(
                sequence: 1,
                action: VendorOperationalCommandValidator.ActionLock,
                licenseId: licenseId,
                licenseSequence: 3);
            var result = await harness.ConsumeAsync(envelope);

            Assert.False(result.Success);
            Assert.Equal(VendorCommandCodes.BindingMismatch, result.ErrorCode);

            await using var db = harness.CreateContext();
            Assert.Equal(0, await db.VendorOperationalCommandInbox.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
        });
    }

    [Fact]
    public async Task ExecutedLicenseBoundCommandWithACurrentRowBelowTheSignedSequenceIsRefused()
    {
        // A Current row alone is not enough: the installed sequence must be >= the signed one.
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        await WithHarnessAsync(async harness =>
        {
            const string licenseId = "license-exec-sql-004";
            await harness.SeedInstalledLicenseAsync(licenseId, 1, InstalledLicense.StateCurrent);

            var envelope = harness.SignCommand(
                sequence: 1,
                action: VendorOperationalCommandValidator.ActionLock,
                licenseId: licenseId,
                licenseSequence: 5);
            var result = await harness.ConsumeAsync(envelope);

            Assert.False(result.Success);
            Assert.Equal(VendorCommandCodes.BindingMismatch, result.ErrorCode);

            await using var db = harness.CreateContext();
            Assert.Equal(0, await db.VendorOperationalCommandInbox.AsNoTracking().CountAsync(TestContext.Current.CancellationToken));
        });
    }

    private sealed class FailOnceHook : IVendorOperationalCommandEffectHook
    {
        private int _calls;

        public Task BeforeApplyAsync(
            VendorOperationalCommandPayload payload,
            Guid tenantId,
            Guid? companyId,
            CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _calls) == 1)
                throw new InvalidOperationException("Simulated transient apply failure");
            return Task.CompletedTask;
        }
    }

    private static bool SqlServerAvailable()
    {
        if (IntegrationDatabase.UsesSqlServer)
            return true;
        if (Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
            throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");
        return false;
    }

    private static async Task WithHarnessAsync(Func<ExecutionHarness, Task> run)
    {
        var dbName = "FaranouTests_VcExec_" + Guid.NewGuid().ToString("N")[..12];
        var connectionString = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString)
        {
            InitialCatalog = dbName,
        }.ConnectionString;

        await using var harness = await ExecutionHarness.CreateAsync(connectionString);
        try
        {
            await run(harness);
        }
        finally
        {
            await using var cleanup = harness.CreateContext();
            await cleanup.Database.EnsureDeletedAsync();
        }
    }

    private sealed class ExecutionHarness : IAsyncDisposable
    {
        private readonly string _connectionString;
        private readonly ECDsa _vendorKey;
        private readonly ECDsa _customerAckKey;
        private readonly IConfiguration _configuration;

        public byte[] CustomerAckPublicKey { get; }
        public Guid TenantId { get; }
        public Guid CompanyAId { get; }
        public Guid CompanyBId { get; }
        public IOptions<CustomerProvisioningSettings> ProvisioningOptions { get; }

        private ExecutionHarness(
            string connectionString,
            ECDsa vendorKey,
            ECDsa customerAckKey,
            IConfiguration configuration,
            Guid tenantId,
            Guid companyAId,
            Guid companyBId)
        {
            _connectionString = connectionString;
            _vendorKey = vendorKey;
            _customerAckKey = customerAckKey;
            _configuration = configuration;
            CustomerAckPublicKey = customerAckKey.ExportSubjectPublicKeyInfo();
            TenantId = tenantId;
            CompanyAId = companyAId;
            CompanyBId = companyBId;
            ProvisioningOptions = Options.Create(new CustomerProvisioningSettings
            {
                CustomerReference = CustomerReference,
                InstallationId = InstallationId
            });
        }

        public static async Task<ExecutionHarness> CreateAsync(string connectionString)
        {
            var vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var customerAckKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [$"{ConfigurationCustomerVendorCommandTrustStore.SectionPath}:{VendorKeyId}"] =
                        Convert.ToBase64String(vendorKey.ExportSubjectPublicKeyInfo()),
                    [$"{ConfigurationCustomerProvisioningAcknowledgementTrustStore.SectionPath}:{CustomerAckKeyId}"] =
                        Convert.ToBase64String(customerAckKey.ExportSubjectPublicKeyInfo())
                })
                .Build();

            var options = new DbContextOptionsBuilder<DatabaseContext>()
                .UseSqlServer(connectionString)
                .Options;

            Guid tenantId;
            Guid companyAId;
            Guid companyBId;
            await using (var db = new DatabaseContext(options))
            {
                await db.Database.MigrateAsync(TestContext.Current.CancellationToken);

                var tenant = new Tenant
                {
                    CustomerReference = CustomerReference,
                    Name = "Execution Test Tenant",
                    IsActive = true
                };
                db.Tenants.Add(tenant);

                var identity = new InstallationIdentity
                {
                    InstallationId = InstallationId,
                    KeyId = CustomerAckKeyId,
                    KeyVersion = 1,
                    ProviderName = "Microsoft Platform Crypto Provider",
                    AssuranceLevel = InstallationIdentity.AssuranceHardwareTpm,
                    OsInstallationMarkerDigest = new string('a', 64),
                    PublicKeyFingerprint = new string('b', 64),
                    PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(customerAckKey.ExportSubjectPublicKeyInfo()),
                    State = InstallationIdentity.StateCurrent
                };
                db.InstallationIdentities.Add(identity);

                var companyA = new Company
                {
                    TenantId = tenant.Id,
                    Name = "شرکت اول",
                    IsActive = true
                };
                var companyB = new Company
                {
                    TenantId = tenant.Id,
                    Name = "شرکت دوم",
                    IsActive = true
                };
                db.Companies.AddRange(companyA, companyB);
                db.CompanySetupRecords.AddRange(
                    new CompanySetupRecord
                    {
                        CompanyId = companyA.Id,
                        InstallationId = InstallationId,
                        CompanyReference = "company-exec-alpha",
                        CreatedAtUtc = DateTime.UtcNow
                    },
                    new CompanySetupRecord
                    {
                        CompanyId = companyB.Id,
                        InstallationId = InstallationId,
                        CompanyReference = "company-exec-beta",
                        CreatedAtUtc = DateTime.UtcNow
                    });

                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
                tenantId = tenant.Id;
                companyAId = companyA.Id;
                companyBId = companyB.Id;
            }

            return new ExecutionHarness(connectionString, vendorKey, customerAckKey, config, tenantId, companyAId, companyBId);
        }

        public async Task SeedInstalledLicenseAsync(string licenseId, int sequence, string state)
        {
            await using var db = CreateContext();
            var identityId = await db.InstallationIdentities.AsNoTracking()
                .Where(item => item.InstallationId == InstallationId)
                .Select(item => item.Id)
                .SingleAsync(TestContext.Current.CancellationToken);
            db.InstalledLicenses.Add(new InstalledLicense
            {
                InstallationIdentityId = identityId,
                InstallationId = InstallationId,
                LicenseId = licenseId,
                Sequence = sequence,
                FormatVersion = 1,
                Kid = "license-key-1",
                Algorithm = LicenseAlgorithms.EcdsaP256Sha256,
                PayloadJson = "{}",
                SignatureBase64 = "c2lnbmF0dXJl",
                EnvelopeJson = "{}",
                PayloadDigest = new string('c', 64),
                ImportedAtUtc = DateTime.UtcNow,
                State = state,
            });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        public DatabaseContext CreateContext() =>
            new(new DbContextOptionsBuilder<DatabaseContext>().UseSqlServer(_connectionString).Options);

        public VendorOperationalCommandEnvelope SignCommand(
            int sequence,
            string action,
            string? companyReference = null,
            TimeSpan? expiresIn = null,
            string? licenseId = null,
            int? licenseSequence = null)
        {
            var now = DateTimeOffset.UtcNow;
            var payload = new VendorOperationalCommandPayload(
                VendorOperationalCommandValidator.CurrentSchemaVersion,
                Guid.NewGuid().ToString("D"),
                sequence,
                CustomerReference,
                InstallationId,
                action,
                "billing_overdue",
                "Operational test",
                "REF-EXEC-1",
                now,
                now.Add(expiresIn ?? TimeSpan.FromMinutes(30)),
                $"nonce-{Guid.NewGuid():N}",
                companyReference,
                LicenseId: licenseId,
                LicenseSequence: licenseSequence);
            var json = VendorOperationalCommandValidator.Serialize(payload);
            var sig = _vendorKey.SignData(Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return new VendorOperationalCommandEnvelope(
                VendorOperationalCommandValidator.CurrentFormatVersion,
                VendorKeyId,
                LicenseAlgorithms.EcdsaP256Sha256,
                json,
                Convert.ToBase64String(sig));
        }

        public string ExtractCommandId(VendorOperationalCommandEnvelope envelope) =>
            System.Text.Json.JsonDocument.Parse(envelope.PayloadJson).RootElement.GetProperty("commandId").GetString()!;

        public string ExtractNonce(VendorOperationalCommandEnvelope envelope) =>
            System.Text.Json.JsonDocument.Parse(envelope.PayloadJson).RootElement.GetProperty("nonce").GetString()!;

        public async Task<CustomerVendorCommandResult> ConsumeAsync(
            VendorOperationalCommandEnvelope envelope,
            IVendorOperationalCommandEffectHook? effectHook = null,
            bool includeAckSigner = true)
        {
            await using var db = CreateContext();
            var trustStore = new ConfigurationCustomerVendorCommandTrustStore(_configuration);
            var verifier = new CustomerVendorCommandVerifier(trustStore, ProvisioningOptions, TimeProvider.System);
            CustomerVendorCommandAcknowledgementSigner? ackSigner = null;
            if (includeAckSigner)
            {
                var ackTrustStore = new ConfigurationCustomerProvisioningAcknowledgementTrustStore(_configuration);
                ackSigner = new CustomerVendorCommandAcknowledgementSigner(
                    new TestAckSigningProvider(_customerAckKey, CustomerAckKeyId),
                    ackTrustStore,
                    TimeProvider.System,
                    NullLogger<CustomerVendorCommandAcknowledgementSigner>.Instance);
            }
            var consumer = new VendorOperationalCommandConsumer(
                db,
                verifier,
                Options.Create(new VendorOperationalCommandConsumerOptions
                {
                    Enabled = true,
                    ExecuteCommands = true
                }),
                TimeProvider.System,
                NullLogger<VendorOperationalCommandConsumer>.Instance,
                ackSigner,
                effectHook);
            return await consumer.ConsumeAsync(envelope, TestContext.Current.CancellationToken);
        }

        public async Task<int> InvokeGateAsync(string method, string path, string deploymentMode)
        {
            await using var db = CreateContext();
            var services = new ServiceCollection();
            // The runtime gate is mandatory: an Enabled=false option is rejected at request time
            // (and at startup by ValidateOnStart). The harness therefore runs the real gate with the
            // gate enabled and supplies an Active commercial-license state, exactly like a licensed
            // installation. The operational lock under test is evaluated by the gate independently of
            // the commercial-license stage, so the lock assertions here keep their meaning.
            services.AddSingleton(Options.Create(new LicenseRuntimeGateOptions
            {
                Enabled = true,
                DeploymentMode = deploymentMode
            }));
            services.AddSingleton<ILicenseRuntimeStateService>(new ActiveLicenseRuntimeStateService());
            services.AddSingleton(Options.Create(new VendorOperationalCommandConsumerOptions
            {
                Enabled = true,
                ExecuteCommands = true
            }));
            services.AddSingleton<ICustomerOperationalControlStateService>(
                new CustomerOperationalControlStateService(db, ProvisioningOptions));
            services.AddSingleton<Microsoft.Extensions.Logging.ILogger<LicenseRuntimeGateMiddleware>>(
                NullLogger<LicenseRuntimeGateMiddleware>.Instance);

            await using var provider = services.BuildServiceProvider();
            var httpContext = new DefaultHttpContext { RequestServices = provider };
            httpContext.Request.Method = method;
            httpContext.Request.Path = path;

            var middleware = new LicenseRuntimeGateMiddleware(ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status200OK;
                return Task.CompletedTask;
            });
            await middleware.InvokeAsync(httpContext);
            return httpContext.Response.StatusCode;
        }

        public async Task<int> InvokeCompanyGateAsync(
            string method,
            string path,
            string deploymentMode,
            Guid companyId,
            string accountKind,
            string? recoveryReturnUrl = null)
        {
            await using var db = CreateContext();
            var services = new ServiceCollection();
            services.AddSingleton(Options.Create(new LicenseRuntimeGateOptions
            {
                Enabled = true,
                DeploymentMode = deploymentMode
            }));
            services.AddSingleton(Options.Create(new VendorOperationalCommandConsumerOptions
            {
                Enabled = true,
                ExecuteCommands = true
            }));
            services.AddSingleton<ICustomerOperationalControlStateService>(
                new CustomerOperationalControlStateService(db, ProvisioningOptions));
            services.AddSingleton<Microsoft.Extensions.Logging.ILogger<CompanyOperationalLockMiddleware>>(
                NullLogger<CompanyOperationalLockMiddleware>.Instance);

            await using var provider = services.BuildServiceProvider();
            var httpContext = new DefaultHttpContext { RequestServices = provider };
            httpContext.Request.Method = method;
            httpContext.Request.Path = path;
            if (recoveryReturnUrl is not null)
            {
                httpContext.Request.QueryString = QueryString.Create("ReturnUrl", recoveryReturnUrl);
            }
            httpContext.Request.RouteValues["companyId"] = companyId.ToString("D");
            httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString("D")),
                    new Claim(Infrastructure.Tenancy.CompanyAccessService.AccountKindClaimType, accountKind)
                ],
                authenticationType: "operational-lock-test"));

            var middleware = new CompanyOperationalLockMiddleware(ctx =>
            {
                ctx.Response.StatusCode = StatusCodes.Status200OK;
                return Task.CompletedTask;
            });
            await middleware.InvokeAsync(httpContext);
            return httpContext.Response.StatusCode;
        }

        /// <summary>
        /// Narrowly scoped fixture: this suite asserts operational-command lock enforcement, not
        /// commercial-license evaluation (covered by the focused licensing suites). The gate stays
        /// enabled and mandatory; only the commercial license state is fixed to Active.
        /// </summary>
        private sealed class ActiveLicenseRuntimeStateService : ILicenseRuntimeStateService
        {
            public Task<LicenseRuntimeStateSnapshot> ResolveAsync(CancellationToken cancellationToken = default) =>
                Task.FromResult(new LicenseRuntimeStateSnapshot(
                    LicenseRuntimeState.Active,
                    LicenseDeploymentModes.Dedicated,
                    Status: null,
                    ErrorCode: null,
                    ValidatedPayload: null,
                    ResolvedAtUtc: DateTimeOffset.UtcNow));
        }

        public ValueTask DisposeAsync()
        {
            _vendorKey.Dispose();
            _customerAckKey.Dispose();
            return ValueTask.CompletedTask;
        }

        private sealed class TestAckSigningProvider(ECDsa key, string keyId)
            : ICustomerProvisioningAcknowledgementSigningProvider
        {
            public Task<CustomerProvisioningAcknowledgementSigningResult> SignAsync(
                ReadOnlyMemory<byte> canonicalAcknowledgementUtf8,
                CancellationToken cancellationToken)
            {
                var sig = key.SignData(
                    canonicalAcknowledgementUtf8.Span,
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                return Task.FromResult(new CustomerProvisioningAcknowledgementSigningResult(
                    true, keyId, Convert.ToBase64String(sig), null));
            }
        }
    }
}
