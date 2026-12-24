using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// P4 (#929): fresh-install and existing-install offline revocation apply. Everything under test is real:
/// SQL Server, the TPM-protocol state store (in-memory anchor implementing the real NV Extend hash chain),
/// the consumer, the revocation-aware validator, the license import service and the runtime evaluator.
/// The in-memory anchor proves the protocol only; it is not evidence of TPM hardware assurance.
/// </summary>
public sealed class CustomerOfflineRevocationApplierSqlServerTests
{
    private const string InstallationId = "installation-0001";
    private const string LicenseId = "lic-00000001";
    private const string RevKid = "revocation-key-applier";
    private const string LicKid = "license-key-applier";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static bool SqlServerAvailable()
    {
        if (IntegrationDatabase.UsesSqlServer) return true;
        if (Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
            throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");
        return false;
    }

    private static Data.DatabaseContext CreateContext(string name, IInterceptor? interceptor = null)
    {
        var options = new DbContextOptionsBuilder<Data.DatabaseContext>()
            .UseSqlServer(new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString) { InitialCatalog = name }.ConnectionString,
                sql => sql.MigrationsAssembly(typeof(Data.DatabaseContext).Assembly.FullName));
        if (interceptor is not null)
        {
            options.AddInterceptors(interceptor);
        }

        return new Data.DatabaseContext(options.Options);
    }

    private static async Task WithEnvAsync(
        Func<Env, Task> test,
        bool anchorBroken = false,
        IInterceptor? interceptor = null,
        bool subjectEntitlements = false)
    {
        var name = "FaranouTests_RevApply_" + Guid.NewGuid().ToString("N")[..12];
        await using var db = CreateContext(name, interceptor);
        try
        {
            await db.Database.MigrateAsync();
            db.InstallationIdentities.Add(new Domain.InstallationIdentity
            {
                InstallationId = InstallationId, KeyId = "key-1", KeyVersion = 1, ProviderName = "Microsoft Platform Crypto Provider",
                AssuranceLevel = Domain.InstallationIdentity.AssuranceHardwareTpm,
                OsInstallationMarkerDigest = new string('a', 64), PublicKeyFingerprint = new string('b', 64),
                PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(new byte[] { 1 }),
                State = Domain.InstallationIdentity.StateCurrent
            });
            await db.SaveChangesAsync();
            await test(new Env(db, anchorBroken, subjectEntitlements));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static DateTimeOffset Now => DateTimeOffset.UtcNow;

    // ----------------------------------------------------------------------------- tests

    [Fact]
    public async Task PerpetualDedicated_ActivatesAndKeepsRunningOnAnExpiredSnapshot_UntilRevoked()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithEnvAsync(async env =>
        {
            var expired = env.SignRevocation(1, [], issuedAt: Now.AddDays(-10), expiresAt: Now.AddDays(-1));
            var strict = await env.Applier.ApplyAsync(expired, null);
            Assert.False(strict.Success);

            var step = new ApplierActivationRevocationStep(env.Applier, env.Services);
            Assert.False((await step.VerifyAsync(expired, default)).Success);
            Assert.True((await step.VerifyAllowingExpiredAsync(expired, default)).Success);
            var applied = await step.ApplyAllowingExpiredAsync(expired, default);
            Assert.True(applied.Success, applied.ErrorCode);
            // The same file again is a no-op.
            Assert.True((await step.ApplyAllowingExpiredAsync(expired, default)).Success);

            var imported = await env.ImportAsync(env.SignDedicatedLicense(1));
            Assert.True(imported.Success, imported.ErrorCode);
            var runtime = await env.Evaluator.EvaluateCurrentAsync(InstallationId);
            Assert.True(runtime.IsUsable, runtime.ErrorCode);

            var connection = env.Database.Database.GetConnectionString()!;
            await using var restartedDb = CreateContext(new SqlConnectionStringBuilder(connection).InitialCatalog);
            var restarted = await env.EvaluatorAfterRestart(restartedDb).EvaluateCurrentAsync(InstallationId);
            Assert.True(restarted.IsUsable, restarted.ErrorCode);

            // A newer snapshot with a revocation still takes effect, and stays in effect once it expires.
            var revoking = env.SignRevocation(2, [LicenseId], issuedAt: Now.AddDays(-5), expiresAt: Now.AddDays(-1));
            var revoked = await step.ApplyAllowingExpiredAsync(revoking, default);
            Assert.True(revoked.Success, revoked.ErrorCode);
            var blocked = await env.Evaluator.EvaluateCurrentAsync(InstallationId);
            Assert.False(blocked.IsUsable);
            Assert.Equal("license_revoked", blocked.ErrorCode);
        }, subjectEntitlements: true);
    }

    [Fact]
    public async Task LegacyPerpetualLicense_IsStillBlockedByAnExpiredSnapshot()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithEnvAsync(async env =>
        {
            var expired = env.SignRevocation(1, [], issuedAt: Now.AddDays(-10), expiresAt: Now.AddDays(-1));
            var step = new ApplierActivationRevocationStep(env.Applier, env.Services);
            Assert.True((await step.ApplyAllowingExpiredAsync(expired, default)).Success);

            var imported = await env.ImportAsync(env.SignLicense(1));

            Assert.False(imported.Success);
            Assert.Equal("offline_revocation_unavailable", imported.ErrorCode);
        });
    }

    [Fact]
    public async Task FreshInstall_ImportFailsUntilSnapshotApplied_ThenSucceeds()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithEnvAsync(async env =>
        {
            var license = env.SignLicense(1);
            var before = await env.ImportAsync(license);
            Assert.False(before.Success);
            Assert.Equal("offline_revocation_unavailable", before.ErrorCode);

            var applied = await env.Applier.ApplyAsync(env.SignRevocation(1, []), null);
            Assert.True(applied.Success, applied.ErrorCode);
            Assert.False(applied.AlreadyApplied);

            var after = await env.ImportAsync(license);
            Assert.True(after.Success, after.ErrorCode);
            var runtime = await env.Evaluator.EvaluateCurrentAsync(InstallationId);
            Assert.True(runtime.IsUsable, runtime.ErrorCode);
            Assert.Equal(1, await env.Database.SecurityAuditEvents.CountAsync(e => e.EventType == "OfflineRevocationSnapshotApplied"));
        });
    }

    [Fact]
    public async Task RevokedLicense_IsRejectedAtImport()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithEnvAsync(async env =>
        {
            Assert.True((await env.Applier.ApplyAsync(env.SignRevocation(1, [LicenseId]), null)).Success);
            var result = await env.ImportAsync(env.SignLicense(1));
            Assert.False(result.Success);
            Assert.Equal("license_revoked", result.ErrorCode);
            Assert.Equal(0, await env.Database.InstalledLicenses.CountAsync());
        });
    }

    [Fact]
    public async Task ExistingInstall_UpdateRevokesLicense_RuntimeNotUsable_DataKept()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithEnvAsync(async env =>
        {
            Assert.True((await env.Applier.ApplyAsync(env.SignRevocation(1, []), null)).Success);
            Assert.True((await env.ImportAsync(env.SignLicense(1))).Success);
            Assert.True((await env.Evaluator.EvaluateCurrentAsync(InstallationId)).IsUsable);

            var update = await env.Applier.ApplyAsync(env.SignRevocation(2, [LicenseId]), Guid.NewGuid());
            Assert.True(update.Success, update.ErrorCode);

            var runtime = await env.Evaluator.EvaluateCurrentAsync(InstallationId);
            Assert.False(runtime.IsUsable);
            Assert.Equal("license_revoked", runtime.ErrorCode);
            // Restriction only: the installed license row and identity are untouched.
            Assert.Equal(1, await env.Database.InstalledLicenses.CountAsync());
            Assert.Equal(1, await env.Database.InstallationIdentities.CountAsync());
        });
    }

    [Fact]
    public async Task OlderOrEqualSequenceWithDifferentContent_IsRejected_AntiRollback()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithEnvAsync(async env =>
        {
            Assert.True((await env.Applier.ApplyAsync(env.SignRevocation(5, [LicenseId]), null)).Success);
            var readsBeforeRejection = env.Anchor.ReadCalls;
            var older = await env.Applier.ApplyAsync(env.SignRevocation(4, []), null);
            Assert.False(older.Success);
            Assert.Equal("offline_revocation_sequence_invalid", older.ErrorCode);
            var equalDifferent = await env.Applier.ApplyAsync(env.SignRevocation(5, [], listId: "other"), null);
            Assert.False(equalDifferent.Success);
            Assert.Equal("offline_revocation_sequence_invalid", equalDifferent.ErrorCode);
            Assert.Equal(readsBeforeRejection + 2, env.Anchor.ReadCalls);
            Assert.Equal("license_revoked", (await env.ImportAsync(env.SignLicense(1))).ErrorCode);
            Assert.Equal(1, await env.Database.SecurityAuditEvents.CountAsync(e => e.EventType == "OfflineRevocationSnapshotApplied"));
            Assert.Equal(2, await env.Database.SecurityAuditEvents.CountAsync(e => e.EventType == "OfflineRevocationSnapshotRejected"));
        });
    }

    [Fact]
    public async Task ActivationStep_TreatsAnOlderSnapshotAsNoOp_OnlyWhileTheAppliedStateIsUsable()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithEnvAsync(async env =>
        {
            Assert.True((await env.Applier.ApplyAsync(env.SignRevocation(5, [LicenseId]), null)).Success);
            var step = new ApplierActivationRevocationStep(env.Applier, env.Services);
            var ct = TestContext.Current.CancellationToken;

            var older = await step.ApplyAsync(env.SignRevocation(4, []), ct);
            Assert.True(older.Success, older.ErrorCode);
            var equalDifferent = await step.ApplyAsync(env.SignRevocation(5, [], listId: "other"), ct);
            Assert.Equal("offline_revocation_sequence_invalid", equalDifferent.ErrorCode);
            // The applied list stays in force: the import still refuses the revoked license.
            Assert.Equal("license_revoked", (await env.ImportAsync(env.SignLicense(1))).ErrorCode);

            // Same older snapshot, but the applied state has expired by the step's clock.
            var later = new ApplierActivationRevocationStep(
                env.Applier, env.Services, new ShiftedClock(TimeSpan.FromDays(8)));
            var stale = await later.ApplyAsync(env.SignRevocation(4, []), ct);
            Assert.Equal("offline_revocation_sequence_invalid", stale.ErrorCode);

            // Write-free verification, used by the inspect endpoint.
            var good = env.SignRevocation(9, []);
            Assert.True((await step.VerifyAsync(good, ct)).Success);
            Assert.Equal("offline_revocation_key_unknown",
                (await step.VerifyAsync(good with { KeyId = "unknown" }, ct)).ErrorCode);
            Assert.Equal("offline_revocation_signature_invalid",
                (await step.VerifyAsync(good with { PayloadJson = good.PayloadJson + " " }, ct)).ErrorCode);
            Assert.Equal(5, (await env.Database.CustomerOfflineRevocationStates.AsNoTracking().SingleAsync(ct)).Sequence);
        });
    }

    private sealed class ShiftedClock(TimeSpan offset) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + offset;
    }

    [Fact]
    public async Task IdenticalReApply_IsIdempotent()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithEnvAsync(async env =>
        {
            var snapshot = env.SignRevocation(3, []);
            Assert.True((await env.Applier.ApplyAsync(snapshot, null)).Success);
            var anchorAfterFirst = env.Anchor.Digest;
            var readsBeforeReplay = env.Anchor.ReadCalls;
            var again = await env.Applier.ApplyAsync(JsonSerializer.Serialize(snapshot, Json), null);
            Assert.True(again.Success, again.ErrorCode);
            Assert.True(again.AlreadyApplied);
            Assert.Equal(readsBeforeReplay + 1, env.Anchor.ReadCalls);
            Assert.Equal(anchorAfterFirst, env.Anchor.Digest);
            Assert.Equal(1, (await env.Database.CustomerOfflineRevocationStates.SingleAsync()).AnchorGeneration);
        });
    }

    [Fact]
    public async Task ConcurrentApplyOfSameSnapshot_BothSucceed_OneAppliedOneAlreadyApplied_SingleExtend()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithEnvAsync(async env =>
        {
            var name = new SqlConnectionStringBuilder(env.Database.Database.GetConnectionString()).InitialCatalog;
            await using var second = CreateContext(name);
            var secondApplier = env.CreateApplierOn(second);
            var snapshot = env.SignRevocation(7, [LicenseId]);

            var results = await Task.WhenAll(env.Applier.ApplyAsync(snapshot, null), secondApplier.ApplyAsync(snapshot, null));

            Assert.All(results, r => Assert.True(r.Success, r.ErrorCode));
            Assert.Single(results, r => !r.AlreadyApplied);
            Assert.Single(results, r => r.AlreadyApplied);
            await using var verify = CreateContext(name);
            var state = await verify.CustomerOfflineRevocationStates.SingleAsync();
            Assert.Equal(7, state.Sequence);
            Assert.Equal(1, state.AnchorGeneration);
        });
    }

    [Fact]
    public async Task ConcurrentApplyOfNewerSnapshot_AfterStaleRead_ReturnsAlreadyApplied_NotUnavailable()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithEnvAsync(async env =>
        {
            // The first applier has the sequence-1 singleton tracked in its DbContext.
            Assert.True((await env.Applier.ApplyAsync(env.SignRevocation(1, []), null)).Success);

            // Another process accepts sequence 2 (same TPM anchor, its own DbContext).
            var name = new SqlConnectionStringBuilder(env.Database.Database.GetConnectionString()).InitialCatalog;
            await using var second = CreateContext(name);
            var snapshot2 = env.SignRevocation(2, [LicenseId]);
            Assert.True((await env.CreateApplierOn(second).ApplyAsync(snapshot2, null)).Success);

            // The first applier now receives the identical sequence-2 snapshot with a stale tracked row.
            var result = await env.Applier.ApplyAsync(snapshot2, null);
            Assert.True(result.Success, result.ErrorCode);
            Assert.True(result.AlreadyApplied);
        });
    }

    [Fact]
    public async Task CancelledAfterExtend_RecoveredOnReplay_RecordsAcceptanceAuditExactlyOnce()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithEnvAsync(async env =>
        {
            var name = new SqlConnectionStringBuilder(env.Database.Database.GetConnectionString()).InitialCatalog;
            var snapshot = env.SignRevocation(4, [LicenseId]);

            env.Anchor.CancelRequestAfterNextExtend = true;
            await using (var cancelledContext = CreateContext(name))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => env.CreateApplierOn(cancelledContext).ApplyAsync(snapshot, null));
            }
            Assert.NotEqual(Data.TpmAnchoredOfflineRevocationStateStore.InitialAnchorDigest, env.Anchor.Digest);

            // The replay finalizes the pending state through the store's recovery path and must audit the acceptance.
            await using (var recoveryContext = CreateContext(name))
            {
                var recovered = await env.CreateApplierOn(recoveryContext).ApplyAsync(snapshot, null);
                Assert.True(recovered.Success, recovered.ErrorCode);
                Assert.True(recovered.AlreadyApplied);
            }
            // An ordinary replay must not add a second acceptance event.
            await using (var replayContext = CreateContext(name))
            {
                Assert.True((await env.CreateApplierOn(replayContext).ApplyAsync(snapshot, null)).AlreadyApplied);
            }

            await using var verify = CreateContext(name);
            Assert.Equal(1, await verify.SecurityAuditEvents.CountAsync(e => e.EventType == "OfflineRevocationSnapshotApplied"));
        });
    }

    [Fact]
    public async Task AuditEvent_CarriesActorKind_AndNoSnapshotContent()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithEnvAsync(async env =>
        {
            using var cancelled = new CancellationTokenSource();
            Assert.True((await env.Applier.ApplyAsync(env.SignRevocation(1, [LicenseId]), null, cancelled.Token)).Success);
            var audit = await env.Database.SecurityAuditEvents.SingleAsync(e => e.EventType == "OfflineRevocationSnapshotApplied");
            Assert.Contains("\"actorKind\":\"Infrastructure\"", audit.DetailsJson);
            Assert.DoesNotContain(LicenseId, audit.DetailsJson);
        });
    }

    [Fact]
    public async Task TamperedUntrustedAndMalformedSnapshots_AreRejected()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithEnvAsync(async env =>
        {
            var good = env.SignRevocation(1, []);
            var tampered = good with { PayloadJson = good.PayloadJson.Replace("\"sequence\":1", "\"sequence\":9") };
            Assert.Equal("offline_revocation_signature_invalid", (await env.Applier.ApplyAsync(tampered, null)).ErrorCode);
            Assert.Equal(0, env.Anchor.ReadCalls);

            using var rogue = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var rogueSigned = good with
            {
                SignatureBase64 = Convert.ToBase64String(rogue.SignData(Encoding.UTF8.GetBytes(good.PayloadJson),
                    HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            };
            Assert.Equal("offline_revocation_signature_invalid", (await env.Applier.ApplyAsync(rogueSigned, null)).ErrorCode);
            Assert.Equal("offline_revocation_key_unknown", (await env.Applier.ApplyAsync(good with { KeyId = "unknown" }, null)).ErrorCode);
            Assert.Equal(0, env.Anchor.ReadCalls);
            Assert.Equal("offline_revocation_envelope_invalid", (await env.Applier.ApplyAsync("not json", null)).ErrorCode);
            Assert.Equal("offline_revocation_envelope_invalid", (await env.Applier.ApplyAsync((string?)null, null)).ErrorCode);

            var expired = env.SignRevocation(1, [], issuedAt: Now.AddDays(-10), expiresAt: Now.AddDays(-1));
            Assert.Equal("offline_revocation_payload_invalid", (await env.Applier.ApplyAsync(expired, null)).ErrorCode);
            Assert.Equal(0, env.Anchor.ReadCalls);
            Assert.Equal(0, env.Anchor.ExtendCalls);
            Assert.Empty(await env.Database.CustomerOfflineRevocationStates.ToListAsync());
        });
    }

    [Fact]
    public async Task AnchorUnavailable_FailsClosedAfterExactlyOneRead_ImportStaysRejected()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithEnvAsync(async env =>
        {
            var result = await env.Applier.ApplyAsync(env.SignRevocation(1, []), null);
            Assert.False(result.Success);
            Assert.Equal(CustomerOfflineRevocationApplyResult.AnchorUnavailableCode, result.ErrorCode);
            Assert.Equal(1, env.Anchor.ReadCalls);
            Assert.Equal(0, env.Anchor.ExtendCalls);
            var import = await env.ImportAsync(env.SignLicense(1));
            Assert.False(import.Success);
            Assert.Equal("offline_revocation_unavailable", import.ErrorCode);
            Assert.Empty(await env.Database.CustomerOfflineRevocationStates.ToListAsync());
        }, anchorBroken: true);
    }

    [Fact]
    public async Task AnchorFailureDuringStorePreflight_DoesNotTriggerApplierReconciliationRead()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithEnvAsync(async env =>
        {
            // Consumer's first state read succeeds; the store's apply preflight then fails.
            // The typed failure must bypass the applier's ordinary concurrency reread.
            env.Anchor.FailOnReadNumber = 2;
            var result = await env.Applier.ApplyAsync(env.SignRevocation(1, []), null);

            Assert.False(result.Success);
            Assert.Equal(CustomerOfflineRevocationApplyResult.AnchorUnavailableCode, result.ErrorCode);
            Assert.Equal(2, env.Anchor.ReadCalls);
            Assert.Equal(0, env.Anchor.ExtendCalls);
            Assert.Equal(Data.TpmAnchoredOfflineRevocationStateStore.InitialAnchorDigest, env.Anchor.Digest);
            Assert.Empty(await env.Database.CustomerOfflineRevocationStates.ToListAsync());
        });
    }

    [Fact]
    public async Task AnchorFailureDuringPrepare_DoesNotTriggerApplierReconciliationRead()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithEnvAsync(async env =>
        {
            // Consumer read and Store preflight succeed; the prepare transaction's TPM read fails.
            env.Anchor.FailOnReadNumber = 3;
            var result = await env.Applier.ApplyAsync(env.SignRevocation(1, []), null);

            Assert.False(result.Success);
            Assert.Equal(CustomerOfflineRevocationApplyResult.AnchorUnavailableCode, result.ErrorCode);
            Assert.Equal(3, env.Anchor.ReadCalls);
            Assert.Equal(0, env.Anchor.ExtendCalls);
            Assert.Empty(await env.Database.CustomerOfflineRevocationStates.ToListAsync());
        });
    }

    [Fact]
    public async Task AnchorFailureDuringExtend_DoesNotTriggerApplierReconciliationRead_AndLeavesRecoverablePendingState()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithEnvAsync(async env =>
        {
            env.Anchor.FailExtend = true;
            var result = await env.Applier.ApplyAsync(env.SignRevocation(1, []), null);

            Assert.False(result.Success);
            Assert.Equal(CustomerOfflineRevocationApplyResult.AnchorUnavailableCode, result.ErrorCode);
            Assert.Equal(3, env.Anchor.ReadCalls);
            Assert.Equal(1, env.Anchor.ExtendCalls);
            var pending = await env.Database.CustomerOfflineRevocationStates.SingleAsync();
            Assert.NotNull(pending.PendingEnvelopeJson);
            Assert.NotNull(pending.PendingExpectedAnchorDigest);
        });
    }

    [Fact]
    public async Task AnchorFailureDuringFinalize_DoesNotTriggerApplierReconciliationRead_AndLeavesRecoverablePendingState()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithEnvAsync(async env =>
        {
            // Consumer read, Store preflight and prepare read succeed; finalize read fails after Extend.
            env.Anchor.FailOnReadNumber = 4;
            var result = await env.Applier.ApplyAsync(env.SignRevocation(1, []), null);

            Assert.False(result.Success);
            Assert.Equal(CustomerOfflineRevocationApplyResult.AnchorUnavailableCode, result.ErrorCode);
            Assert.Equal(4, env.Anchor.ReadCalls);
            Assert.Equal(1, env.Anchor.ExtendCalls);
            var pending = await env.Database.CustomerOfflineRevocationStates.SingleAsync();
            Assert.NotNull(pending.PendingEnvelopeJson);
            Assert.NotNull(pending.PendingExpectedAnchorDigest);
            Assert.Equal(pending.PendingExpectedAnchorDigest, env.Anchor.Digest);
        });
    }

    [Fact]
    public async Task PrepareSaveFailure_DetachesPendingStateBeforeRejectionAudit()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var interceptor = new FailNextSaveChangesInterceptor();
        await WithEnvAsync(async env =>
        {
            interceptor.Arm();

            var result = await env.Applier.ApplyAsync(env.SignRevocation(1, []), null);

            Assert.False(result.Success);
            Assert.Equal(CustomerOfflineRevocationApplyResult.StateUnavailableCode, result.ErrorCode);
            Assert.Empty(await env.Database.CustomerOfflineRevocationStates.ToListAsync());
            Assert.Empty(env.Database.ChangeTracker.Entries<Domain.CustomerOfflineRevocationState>());
            Assert.Equal(1, await env.Database.SecurityAuditEvents.CountAsync(
                e => e.EventType == "OfflineRevocationSnapshotRejected"));
            Assert.Equal(0, env.Anchor.ExtendCalls);
        }, interceptor: interceptor);
    }

    [Fact]
    public async Task UnconfiguredAnchorRegistration_ThatThrowsOnConstruction_IsControlledNotUnhandled()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithEnvAsync(async env =>
        {
            var services = new ServiceCollection();
            services.AddSingleton(env.Database);
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>));
            services.AddSingleton<IOfflineRevocationRollbackAnchor>(_ => throw new InvalidOperationException("secret-config-value"));
            services.AddCustomerOfflineRevocationApplier();
            var applier = services.BuildServiceProvider().GetRequiredService<ICustomerOfflineRevocationApplier>();
            var result = await applier.ApplyAsync(env.SignRevocation(1, []), null);
            Assert.Equal("offline_revocation_anchor_unavailable", result.ErrorCode);
            Assert.DoesNotContain("secret", result.ErrorCode);
        });
    }

    // ----------------------------------------------------------------------------- fixture

    private sealed class Env
    {
        private readonly ECDsa _revocationKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly ECDsa _licenseKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly CustomerLicenseImportService _import;
        private readonly IServiceProvider _provider;
        private readonly KeyResolver _resolver;
        private readonly RevocationAwareLicenseEnvelopeValidator _validator;
        private readonly SubjectEntitlementEnforcementOptions _enforcement;

        /// <summary>The runtime evaluator as a restarted process would build it: new DbContext and state store.</summary>
        public ICustomerLicenseRuntimeEvaluator EvaluatorAfterRestart(Data.DatabaseContext database)
        {
            var store = new Data.TpmAnchoredOfflineRevocationStateStore(database, Anchor, _resolver, TimeProvider.System);
            var validator = new RevocationAwareLicenseEnvelopeValidator(
                new LicenseEnvelopeValidator(
                    new StaticTrustedKeyResolver([new TrustedPublicKey(LicKid, LicenseAlgorithms.EcdsaP256Sha256, _licenseKey.ExportSubjectPublicKeyInfo())]),
                    new EcdsaP256Sha256Verifier(), new LicenseEvaluator(TimeProvider.System),
                    new SubjectEntitlementEnforcementPolicy(_enforcement.Enabled, "Dedicated")),
                new OfflineRevocationConsumer(_resolver, store, TimeProvider.System));
            return new CustomerLicenseRuntimeEvaluator(database, validator,
                NullLogger<CustomerLicenseRuntimeEvaluator>.Instance, Options.Create(_enforcement));
        }

        public LicenseEnvelope SignDedicatedLicense(int sequence)
        {
            var payload = new LicensePayload(3, LicenseId, InstallationId, "faranou-accounting",
                LicensePayload.KindPerpetual, Now.AddDays(-30), Now.AddDays(-30), null, 0, sequence,
                new LicenseLimits(3, Array.Empty<string>()))
            {
                DeploymentModel = LicenseDeploymentModels.Dedicated,
                Subjects =
                [
                    new LicenseSubjectEntitlement("subject-0001", LicenseSubjectKinds.Legal,
                        [LicenseSubsystemCodes.Finance],
                        [new LicenseModuleTerm(LicenseSubsystemCodes.Finance)
                        {
                            SupportUntil = LicenseOptionalDate.Null, UpdatesUntil = LicenseOptionalDate.Null
                        }], [])
                ],
                CompanyEntitlements = new CompanyLicenseEntitlement?[]
                {
                    new("company-0001", [LicenseSubsystemCodes.Finance], 5, Array.Empty<LicenseFeatureEntitlement?>())
                    {
                        SubjectReference = "subject-0001"
                    }
                }
            };
            var jsonPayload = CanonicalJson.SerializePayload(payload);
            var signature = _licenseKey.SignData(Encoding.UTF8.GetBytes(jsonPayload), HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return new LicenseEnvelope(LicenseAlgorithms.CurrentFormatVersion, LicKid, LicenseAlgorithms.EcdsaP256Sha256,
                jsonPayload, Convert.ToBase64String(signature));
        }

        public Env(Data.DatabaseContext database, bool anchorBroken, bool subjectEntitlements = false)
        {
            var enforcement = new SubjectEntitlementEnforcementOptions
            {
                Enabled = subjectEntitlements
            };
            Database = database;
            Anchor = new RealChainAnchor(anchorBroken);
            var resolver = new KeyResolver(RevKid, _revocationKey.ExportSubjectPublicKeyInfo());
            _resolver = resolver;
            var store = new Data.TpmAnchoredOfflineRevocationStateStore(database, Anchor, resolver, TimeProvider.System);
            var consumer = new OfflineRevocationConsumer(resolver, store, TimeProvider.System);
            var validator = new RevocationAwareLicenseEnvelopeValidator(
                new LicenseEnvelopeValidator(
                    new StaticTrustedKeyResolver([new TrustedPublicKey(LicKid, LicenseAlgorithms.EcdsaP256Sha256, _licenseKey.ExportSubjectPublicKeyInfo())]),
                    new EcdsaP256Sha256Verifier(), new LicenseEvaluator(TimeProvider.System),
                    new SubjectEntitlementEnforcementPolicy(subjectEntitlements, "Dedicated")),
                consumer);
            _validator = validator;
            _import = new CustomerLicenseImportService(database, validator, new ValidIdentityProof(), TimeProvider.System,
                NullLogger<CustomerLicenseImportService>.Instance, Options.Create(enforcement));
            Evaluator = new CustomerLicenseRuntimeEvaluator(database, validator,
                NullLogger<CustomerLicenseRuntimeEvaluator>.Instance, Options.Create(enforcement));
            _enforcement = enforcement;

            var services = new ServiceCollection();
            services.AddSingleton(database);
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>));
            services.AddSingleton<IOfflineRevocationRollbackAnchor>(Anchor);
            services.AddSingleton<IOfflineRevocationKeyResolver>(resolver);
            services.AddSingleton<IOfflineRevocationStateStore>(store);
            services.AddSingleton(consumer);
            services.AddCustomerOfflineRevocationApplier();
            _provider = services.BuildServiceProvider();
        }

        public Data.DatabaseContext Database { get; }
        public RealChainAnchor Anchor { get; }
        public ICustomerLicenseRuntimeEvaluator Evaluator { get; }
        public IServiceProvider Services => _provider;
        public ICustomerOfflineRevocationApplier Applier => _provider.GetRequiredService<ICustomerOfflineRevocationApplier>();

        /// <summary>A second applier on its own DbContext (simulates another process) sharing the same TPM anchor.</summary>
        public ICustomerOfflineRevocationApplier CreateApplierOn(Data.DatabaseContext other)
        {
            var store = new Data.TpmAnchoredOfflineRevocationStateStore(other, Anchor, _resolver, TimeProvider.System);
            var services = new ServiceCollection();
            services.AddSingleton(other);
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>));
            services.AddSingleton<IOfflineRevocationRollbackAnchor>(Anchor);
            services.AddSingleton<IOfflineRevocationKeyResolver>(_resolver);
            services.AddSingleton<IOfflineRevocationStateStore>(store);
            services.AddSingleton(new OfflineRevocationConsumer(_resolver, store, TimeProvider.System));
            services.AddCustomerOfflineRevocationApplier();
            return services.BuildServiceProvider().GetRequiredService<ICustomerOfflineRevocationApplier>();
        }

        public Task<CustomerLicenseImportResult> ImportAsync(LicenseEnvelope envelope) =>
            _import.ImportAsync(JsonSerializer.Serialize(envelope, Json), InstallationId, null);

        public LicenseEnvelope SignLicense(int sequence)
        {
            var payload = new LicensePayload(
                1, LicenseId, InstallationId, "faranou-accounting", LicensePayload.KindPerpetual,
                Now.AddDays(-30), Now.AddDays(-30), null, 0, sequence, new LicenseLimits(3, Array.Empty<string>()));
            var jsonPayload = CanonicalJson.SerializePayload(payload);
            var signature = _licenseKey.SignData(Encoding.UTF8.GetBytes(jsonPayload), HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return new LicenseEnvelope(LicenseAlgorithms.CurrentFormatVersion, LicKid, LicenseAlgorithms.EcdsaP256Sha256,
                jsonPayload, Convert.ToBase64String(signature));
        }

        public OfflineRevocationListEnvelope SignRevocation(
            long sequence, string[] revoked, string listId = "list-applier",
            DateTimeOffset? issuedAt = null, DateTimeOffset? expiresAt = null)
        {
            var json = OfflineRevocationListValidator.Serialize(new OfflineRevocationList(
                1, listId, sequence, issuedAt ?? Now.AddMinutes(-1), expiresAt ?? Now.AddDays(7), revoked));
            var signature = _revocationKey.SignData(Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return new OfflineRevocationListEnvelope(1, RevKid, LicenseAlgorithms.EcdsaP256Sha256, json, Convert.ToBase64String(signature));
        }
    }

    private sealed class FailNextSaveChangesInterceptor : SaveChangesInterceptor
    {
        private int _armed;

        public void Arm() => Interlocked.Exchange(ref _armed, 1);

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _armed, 0) == 1)
            {
                throw new DbUpdateException("Injected prepare SaveChanges failure.");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class ValidIdentityProof : IInstallationIdentityProofVerifier
    {
        public Task<InstallationIdentityProofStatus> VerifyAsync(Domain.InstallationIdentity identity, CancellationToken cancellationToken = default) =>
            Task.FromResult(InstallationIdentityProofStatus.Valid);
    }

    private sealed class KeyResolver(string keyId, byte[] key) : IOfflineRevocationKeyResolver
    {
        public bool TryResolve(string requested, out ReadOnlyMemory<byte> spki)
        {
            spki = string.Equals(requested, keyId, StringComparison.Ordinal) ? key : ReadOnlyMemory<byte>.Empty;
            return !spki.IsEmpty;
        }
    }

    /// <summary>Implements the real NV Extend hash-chain protocol in memory (SHA-256(current || data)).</summary>
    private sealed class RealChainAnchor(bool broken) : IOfflineRevocationRollbackAnchor
    {
        private int _readCalls;
        private int _extendCalls;

        public string Digest { get; private set; } = Data.TpmAnchoredOfflineRevocationStateStore.InitialAnchorDigest;
        public int ReadCalls => Volatile.Read(ref _readCalls);
        public int ExtendCalls => Volatile.Read(ref _extendCalls);
        public int? FailOnReadNumber { get; set; }
        public bool FailExtend { get; set; }

        /// <summary>Test hook: the next Extend succeeds on the "TPM" and then the request is cancelled (before DB finalize).</summary>
        public bool CancelRequestAfterNextExtend { get; set; }

        public Task<string> ReadDigestAsync(CancellationToken cancellationToken = default)
        {
            var readNumber = Interlocked.Increment(ref _readCalls);
            return broken || readNumber == FailOnReadNumber
                ? Task.FromException<string>(new OfflineRevocationRollbackAnchorUnavailableException())
                : Task.FromResult(Digest);
        }

        public Task<string> ExtendAsync(string expectedCurrentDigest, ReadOnlyMemory<byte> extensionData,
            string expectedResultDigest, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _extendCalls);
            if (FailExtend || broken || !string.Equals(Digest, expectedCurrentDigest, StringComparison.Ordinal))
                throw new OfflineRevocationRollbackAnchorUnavailableException();
            var current = Convert.FromHexString(Digest);
            var input = new byte[current.Length + extensionData.Length];
            Buffer.BlockCopy(current, 0, input, 0, current.Length);
            extensionData.CopyTo(input.AsMemory(current.Length));
            var actual = Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
            if (!string.Equals(actual, expectedResultDigest, StringComparison.Ordinal))
                throw new OfflineRevocationRollbackAnchorUnavailableException();
            Digest = actual;
            if (CancelRequestAfterNextExtend)
            {
                CancelRequestAfterNextExtend = false;
                throw new OperationCanceledException();
            }
            return Task.FromResult(Digest);
        }
    }
}
