using System.Net;
using System.Text.Json;
using Faranou.Vendor.Host.DatabaseRecovery;
using Faranou.Vendor.Host.Errors;
using Faranou.Vendor.Host.Schema;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Final review regression tests for PR #1028 (Issue #1026, Vendor-only). Every test in this file is a NON-SQL test
/// and never calls Assert.Skip: SQL Server integration tests live in DatabaseRecoveryReviewSqlServerTests.cs.
/// </summary>
public sealed class DatabaseRecoveryFinalReviewTests
{
    private static readonly string[] TwelveProblemKeys =
    [
        "title", "status", "detail", "errorCode", "category", "severity",
        "userMessage", "suggestedAction", "correlationId", "isRetryable", "timestamp", "source"
    ];

    [Fact]
    public void RecoveryContextOptions_ForcesEncryptAndRemoteCertificateValidationEvenOnSavedStringInput()
    {
        var remoteCs = new SqlConnectionStringBuilder
        {
            DataSource = "sql-remote.example.test,1433",
            InitialCatalog = "VendorDb",
            UserID = "vendor_rt",
            Password = "LocalOnly-Test-Pass-123!",
            Encrypt = true,
            TrustServerCertificate = true
        }.ConnectionString;

        using (var db = new VendorDbContext(RecoveryDbContextOptions.Create(remoteCs, commandTimeoutSeconds: 15)))
        {
            var effective = new SqlConnectionStringBuilder(db.Database.GetConnectionString());
            Assert.Equal("sql-remote.example.test,1433", effective.DataSource);
            Assert.False(effective.TrustServerCertificate, "Remote SQL target must never trust an unvalidated server certificate.");
            Assert.True(effective.Encrypt);
        }

        foreach (var localSource in new[] { "localhost", "localhost,1433", "127.0.0.1,1433", "[::1]" })
        {
            var localCs = new SqlConnectionStringBuilder(remoteCs) { DataSource = localSource }.ConnectionString;
            using var localDb = new VendorDbContext(RecoveryDbContextOptions.Create(localCs, commandTimeoutSeconds: 15));
            var effectiveLocal = new SqlConnectionStringBuilder(localDb.Database.GetConnectionString());
            Assert.True(effectiveLocal.TrustServerCertificate, $"Loopback target {localSource} keeps local self-signed certificate trust.");
            Assert.True(effectiveLocal.Encrypt);
        }
    }

    [Fact]
    public async Task ApplySchema_BeforeMigrationDdlGuard_RunsBeforeDdlAndRefusesWithZeroDdlOnConflict()
    {
        var scopeFactory = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        var state = new SharedMigrationState();
        var beforeDdlCalls = 0;

        using var service = new GuardedVendorSchemaService(
            scopeFactory,
            state,
            cancellationToken =>
            {
                beforeDdlCalls++;
                throw new InvalidOperationException("snapshot-changed-before-ddl");
            });

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ApplyAsync("unit-test-pre-ddl-guard", null, CancellationToken.None));

        Assert.Equal("snapshot-changed-before-ddl", thrown.Message);
        Assert.Equal(1, beforeDdlCalls);
        Assert.Equal(0, state.MigrateCount);

        // The concrete RecoveryVendorSchemaService override must invoke its injected before-DDL guard too.
        var guardInvocations = 0;
        using var recoveryService = new RecoveryVendorSchemaService(
            scopeFactory,
            "Server=localhost;Database=VendorDb;User Id=rt;TrustServerCertificate=True;",
            "Server=localhost;Database=VendorDb;User Id=mig;TrustServerCertificate=True;",
            new VendorSchemaUpdateOptions(VendorSchemaUpdateMode.Confirm),
            TimeProvider.System,
            NullLogger<VendorSchemaService>.Instance,
            beforeMigrationDdlAsync: _ =>
            {
                guardInvocations++;
                return Task.CompletedTask;
            });

        await recoveryService.CheckBeforeMigrationDdlAsync(CancellationToken.None);
        Assert.Equal(1, guardInvocations);
    }

    [Fact]
    public async Task SchemaApply_UsesProcessWideLockAcrossDifferentServiceInstances_OnlyOneMigrates()
    {
        var scopeFactory = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        var sharedDatabase = new SharedMigrationState();
        using var serviceA = new GuardedVendorSchemaService(scopeFactory, sharedDatabase, beforeDdl: null);
        using var serviceB = new GuardedVendorSchemaService(scopeFactory, sharedDatabase, beforeDdl: null);

        var results = await Task.WhenAll(
            serviceA.ApplyAsync("instance-a", null, TestContext.Current.CancellationToken),
            serviceB.ApplyAsync("instance-b", null, TestContext.Current.CancellationToken));

        Assert.Equal(1, sharedDatabase.MigrateCount);
        Assert.Equal(1, sharedDatabase.MaxConcurrentMigrators);
        Assert.Single(results, r => r.Outcome == VendorSchemaApplyOutcome.Applied);
        var nothingToDo = Assert.Single(results, r => r.Outcome == VendorSchemaApplyOutcome.NothingToDo);
        Assert.Empty(nothingToDo.Migrations);
    }

    [Fact]
    public async Task ProductionAuditAdmission_BlocksNormalAuthBootstrapSystemAndVendorApisUntilCheckpointVerified()
    {
        var root = NewTempDir("adm-gate");
        try
        {
            var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:VendorDb"] = "Server=localhost;Database=VendorDb;User Id=vendor_rt;TrustServerCertificate=True;"
            }).Build();
            var admission = new DatabaseRecoveryAuditAdmissionState();
            admission.MarkDeferred();

            await using (var app = await StartAdmissionHostAsync(Environments.Production, cfg, admission))
            {
                using var client = app.GetTestClient();
                foreach (var normalPath in new[]
                {
                    "/api/vendor/customers",
                    "/api/auth/me",
                    "/api/bootstrap/status",
                    "/api/system/schema",
                    "/api/development/database-setup",
                    "/api/admin/system-readiness"
                })
                {
                    using var response = await client.GetAsync(normalPath);
                    await AssertServiceUnavailable503Async(response);
                }

                using (var loginAttempt = await client.PostAsync("/api/auth/password", new StringContent("{}")))
                {
                    await AssertServiceUnavailable503Async(loginAttempt);
                }

                // Recovery endpoints, shell and health stay reachable.
                using (var recoveryStatus = await client.GetAsync(DatabaseRecoveryEndpoints.StatusPath))
                {
                    Assert.Equal(HttpStatusCode.OK, recoveryStatus.StatusCode);
                }
                using (var recoveryToken = await client.GetAsync(DatabaseRecoveryEndpoints.AntiforgeryPath))
                {
                    Assert.Equal(HttpStatusCode.OK, recoveryToken.StatusCode);
                }
                using (var shell = await client.GetAsync("/"))
                {
                    Assert.Equal(HttpStatusCode.OK, shell.StatusCode);
                }
                using (var health = await client.GetAsync("/health/live"))
                {
                    Assert.Equal(HttpStatusCode.OK, health.StatusCode);
                }

                // Only a successful independent audit checkpoint verification (MarkVerified) reopens normal traffic.
                admission.MarkVerified();
                foreach (var reopenedPath in new[] { "/api/vendor/customers", "/api/auth/me", "/api/bootstrap/status" })
                {
                    using var reopened = await client.GetAsync(reopenedPath);
                    Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
                }
            }

            // Integrity failure latches closed permanently (even if a later verification calls MarkVerified).
            var latchedAdmission = new DatabaseRecoveryAuditAdmissionState();
            latchedAdmission.MarkIntegrityFailure();
            latchedAdmission.MarkVerified();
            await using (var latchedApp = await StartAdmissionHostAsync(Environments.Production, cfg, latchedAdmission))
            {
                using var client = latchedApp.GetTestClient();
                await AssertServiceUnavailable503Async(await client.GetAsync("/api/vendor/customers"));
                await AssertServiceUnavailable503Async(await client.PostAsync("/api/auth/password", new StringContent("{}")));
                using var recoveryStatus = await client.GetAsync(DatabaseRecoveryEndpoints.StatusPath);
                Assert.Equal(HttpStatusCode.OK, recoveryStatus.StatusCode);
            }

            // Blank Runtime CS in Production also keeps normal APIs closed while recovery paths remain open.
            var blankCfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:VendorDb"] = ""
            }).Build();
            await using (var blankApp = await StartAdmissionHostAsync(
                Environments.Production, blankCfg, new DatabaseRecoveryAuditAdmissionState()))
            {
                using var client = blankApp.GetTestClient();
                await AssertServiceUnavailable503Async(await client.GetAsync("/api/auth/me"));
                using var recoveryStatus = await client.GetAsync(DatabaseRecoveryEndpoints.StatusPath);
                Assert.Equal(HttpStatusCode.OK, recoveryStatus.StatusCode);
            }

            // Non-Production is untouched by the Production recovery admission middleware.
            await using (var devApp = await StartAdmissionHostAsync(Environments.Development, cfg, new DatabaseRecoveryAuditAdmissionState()))
            {
                using var client = devApp.GetTestClient();
                using var devNormal = await client.GetAsync("/api/vendor/customers");
                Assert.Equal(HttpStatusCode.OK, devNormal.StatusCode);
            }
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [Fact]
    public async Task MissingRuntimeStartupCheckpoint_KeepsHostUpWithUnhealthyCheckpointAndBlockedNormalApis()
    {
        var root = NewTempDir("missing-rt-startup");
        try
        {
            var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:VendorDb"] = "",
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = Path.Combine(root, "store")
            }).Build();
            var env = new FakeHostEnvironment(Environments.Production, Path.Combine(root, "content"));
            var health = new Faranou.Vendor.Host.Authorization.VendorAuditCheckpointHealthState();
            var admission = new DatabaseRecoveryAuditAdmissionState();
            var probeCalls = 0;

            var startup = new DatabaseRecoveryAuditCheckpointStartupService(
                env,
                health,
                TimeProvider.System,
                _ =>
                {
                    probeCalls++;
                    return Task.CompletedTask;
                },
                NullLogger<DatabaseRecoveryAuditCheckpointStartupService>.Instance,
                admission,
                cfg);
            await startup.StartAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, probeCalls);
            Assert.Equal(DatabaseRecoveryAuditCheckpointStartupService.MissingRuntimeHealthFailure, health.Snapshot().LastFailureType);
            Assert.True(admission.RequiresAuditVerification);

            // Narrow missing-persistence guard branch when configuration object is unavailable to startup check.
            var persistenceMissingStartup = new DatabaseRecoveryAuditCheckpointStartupService(
                env,
                new Faranou.Vendor.Host.Authorization.VendorAuditCheckpointHealthState(),
                TimeProvider.System,
                _ => throw new InvalidOperationException("Vendor persistence is not configured."),
                NullLogger<DatabaseRecoveryAuditCheckpointStartupService>.Instance);
            await persistenceMissingStartup.StartAsync(TestContext.Current.CancellationToken); // must not throw

            // Integrity violation still fails closed and stops startup.
            var integrityStartup = new DatabaseRecoveryAuditCheckpointStartupService(
                env,
                new Faranou.Vendor.Host.Authorization.VendorAuditCheckpointHealthState(),
                TimeProvider.System,
                _ => throw new Faranou.Vendor.Persistence.Auditing.VendorAuditChainIntegrityException("chain-divergence"),
                NullLogger<DatabaseRecoveryAuditCheckpointStartupService>.Instance);
            await Assert.ThrowsAsync<Faranou.Vendor.Persistence.Auditing.VendorAuditChainIntegrityException>(
                () => integrityStartup.StartAsync(TestContext.Current.CancellationToken));
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [Fact]
    public async Task SchemaStartupService_WaitsWhileAuditCheckpointDeferredAndSkipsWhenIntegrityLatched()
    {
        var policy = new VendorSchemaStartupPolicy(2, TimeSpan.Zero, TimeSpan.Zero);
        var admission = new DatabaseRecoveryAuditAdmissionState();
        admission.MarkDeferred();

        var schema = new CountingUpToDateSchemaService();
        var delayCalls = 0;
        Task DelayThenVerifyAsync(TimeSpan _, CancellationToken __)
        {
            delayCalls++;
            admission.MarkVerified();
            return Task.CompletedTask;
        }

        var schemaHost = new DatabaseRecoverySchemaStartupService(
            schema,
            NullLogger<DatabaseRecoverySchemaStartupService>.Instance,
            policy,
            DelayThenVerifyAsync,
            admissionState: admission);

        await schemaHost.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, delayCalls);
        Assert.Equal(1, schema.ReadCount); // Auto schema startup ran AFTER checkpoint verification succeeded.

        var latchedAdmission = new DatabaseRecoveryAuditAdmissionState();
        latchedAdmission.MarkIntegrityFailure();
        var integritySchema = new CountingUpToDateSchemaService();
        var integrityHost = new DatabaseRecoverySchemaStartupService(
            integritySchema,
            NullLogger<DatabaseRecoverySchemaStartupService>.Instance,
            policy,
            (_, _) => Task.CompletedTask,
            admissionState: latchedAdmission);

        await integrityHost.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, integritySchema.ReadCount); // Normal schema migration never runs on a latched integrity failure.
        Assert.True(latchedAdmission.RequiresAuditVerification);
    }

    [Fact]
    public async Task RecoveryTargetHandoff_LoadsSavedStoreTargetEvenWithConflictingExplicitVendorDb_AndStatusHonorsFlag()
    {
        var root = NewTempDir("handoff-rec-target");
        try
        {
            var keysDir = Path.Combine(root, "keys");
            var storeDir = Path.Combine(root, "store");
            Directory.CreateDirectory(keysDir);
            var savedRuntime = BuildSqlCs("sql-recovery-target.test", "SavedRecoveryDb", "saved_rt", "SavedRt-Passw0rd!77");
            var savedMigration = BuildSqlCs("sql-recovery-target.test", "SavedRecoveryDb", "saved_mig", "SavedMig-Passw0rd!88");

            using (var dp = BuildDataProtection(keysDir))
            {
                var writerStore = new DatabaseRecoveryStore(
                    dp.GetRequiredService<IDataProtectionProvider>(),
                    new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir
                    }).Build());
                await writerStore.SaveRuntimeConnectionAsync(savedRuntime, null, TestContext.Current.CancellationToken);
                await writerStore.SaveMigrationConnectionAsync(savedMigration, TestContext.Current.CancellationToken);
            }

            // 1) Explicit --use-recovery-target loader overrides a DIFFERENT explicit VendorDb in this process only.
            var cm = new ConfigurationManager();
            cm.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir,
                ["DataProtection:KeysDirectory"] = keysDir,
                ["ConnectionStrings:VendorDb"] = BuildSqlCs("explicit-other-host.test", "ExplicitWrongDb", "exp_rt", "ExpPw123!abcd"),
                ["ConnectionStrings:VendorMigrationDb"] = BuildSqlCs("explicit-other-host.test", "ExplicitWrongDb", "exp_mig", "ExpMig123!abcd")
            });
            var prodEnv = new FakeHostEnvironment(Environments.Production, Path.Combine(root, "content"));
            var applied = await DatabaseRecoveryStartupConfiguration.ApplyRecoveryStoreTargetAsync(
                cm, TestContext.Current.CancellationToken, prodEnv);
            Assert.True(applied);
            Assert.Equal(savedRuntime, cm["ConnectionStrings:VendorDb"]);
            Assert.Equal(savedMigration, cm[VendorSchemaUpdateOptions.MigrationConnectionKey]);

            // 2) database-status accepts --use-recovery-target and honors --expect-* against saved recovery target BEFORE SQL.
            using (var services = new ServiceCollection().BuildServiceProvider())
            {
                var writer = new StringWriter();
                var outcome = await VendorDatabaseCommand.RunAsync(
                    services,
                    cm,
                    ["database-status", "--use-recovery-target", "--expect-server=some-other-server", "--expect-database=SomeOtherDb"],
                    writer,
                    TestContext.Current.CancellationToken,
                    NullLogger.Instance);
                Assert.Equal(VendorDatabaseCommandOutcome.Refused, outcome);
                var output = writer.ToString();
                Assert.Contains("server=sql-recovery-target.test", output, StringComparison.Ordinal);
                Assert.Contains("database=SavedRecoveryDb", output, StringComparison.Ordinal);
                Assert.DoesNotContain("SavedMig-Passw0rd", output, StringComparison.Ordinal);
                Assert.DoesNotContain("SavedRt-Passw0rd", output, StringComparison.Ordinal);

                // upgrade-database (DDL path) must never accept --use-recovery-target.
                var upgradeWriter = new StringWriter();
                var upgradeOutcome = await VendorDatabaseCommand.RunAsync(
                    services,
                    cm,
                    ["upgrade-database", "--use-recovery-target"],
                    upgradeWriter,
                    TestContext.Current.CancellationToken,
                    NullLogger.Instance);
                Assert.Equal(VendorDatabaseCommandOutcome.UsageError, upgradeOutcome);
            }

            // 3) Without recovery Runtime in store, ApplyRecoveryStoreTargetAsync returns false (never falls back silently).
            var emptyStoreCm = new ConfigurationManager();
            emptyStoreCm.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = Path.Combine(root, "empty-store"),
                ["DataProtection:KeysDirectory"] = keysDir,
                ["ConnectionStrings:VendorDb"] = "Server=explicit-other-host.test;Database=OtherDb;User Id=exp;TrustServerCertificate=True;"
            });
            var noneLoaded = await DatabaseRecoveryStartupConfiguration.ApplyRecoveryStoreTargetAsync(
                emptyStoreCm, TestContext.Current.CancellationToken, prodEnv);
            Assert.False(noneLoaded);
            Assert.Equal("Server=explicit-other-host.test;Database=OtherDb;User Id=exp;TrustServerCertificate=True;", emptyStoreCm["ConnectionStrings:VendorDb"]);

            // 4) Loader skips reading store in Production when DataProtection:KeysDirectory is blank or relative.
            foreach (var invalidKeyDir in new[] { "", "relative-keys-subdir" })
            {
                var explicitVendorDb = "Server=explicit-other-host.test;Database=OtherDb;User Id=exp;TrustServerCertificate=True;";
                var explicitVendorMigration = "Server=explicit-other-host.test;Database=OtherDb;User Id=mig;TrustServerCertificate=True;";
                var cfgDict = new Dictionary<string, string?>
                {
                    [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir,
                    ["DataProtection:KeysDirectory"] = invalidKeyDir,
                    ["ConnectionStrings:VendorDb"] = explicitVendorDb,
                    ["ConnectionStrings:VendorMigrationDb"] = explicitVendorMigration
                };
                var current = new ConfigurationBuilder().AddInMemoryCollection(cfgDict).Build();
                var outputBuilder = new ConfigurationBuilder();
                await DatabaseRecoveryStartupConfiguration.ApplyAsync(
                    outputBuilder, current, TestContext.Current.CancellationToken, prodEnv);
                var built = outputBuilder.Build();
                Assert.Equal(explicitVendorDb, built["ConnectionStrings:VendorDb"]);
                Assert.Equal(explicitVendorMigration, built[VendorSchemaUpdateOptions.MigrationConnectionKey]);
            }
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [Fact]
    public void RuntimePrivilegeProbe_RejectsExtraServerCreateImpersonateAndBackupRestorePermissions_WhileAllowingPublicConnectAndView()
    {
        var baselineProbe = new RuntimePrivilegeProbe(
            PrivilegedServerRoles: [],
            PrivilegedDatabaseRoles: [],
            DatabasePermissions: ["SELECT", "INSERT", "UPDATE"],
            ServerPermissions: ["CONNECT SQL", "VIEW ANY DATABASE"],
            IsDbDataReader: true,
            IsDbDataWriter: true);
        Assert.True(RecoveryRuntimePrivilegePolicy.Evaluate(baselineProbe).Allowed);

        foreach (var forbiddenServerPermission in new[]
        {
            "CREATE DATABASE",
            "CREATE ENDPOINT",
            "IMPERSONATE ANY LOGIN",
            "BACKUP ANY DATABASE",
            "RESTORE ANY DATABASE",
            "CREATE LOGIN"
        })
        {
            var elevated = baselineProbe with
            {
                ServerPermissions = ["CONNECT SQL", "VIEW ANY DATABASE", forbiddenServerPermission]
            };
            var verdict = RecoveryRuntimePrivilegePolicy.Evaluate(elevated);
            Assert.False(verdict.Allowed, $"Server permission {forbiddenServerPermission} must not be allowed for Runtime.");
            Assert.False(string.IsNullOrWhiteSpace(verdict.MessageFa));
        }
    }

    [Fact]
    public async Task ApplySchema_AdmissionPredicateIsRecheckedBeforeDdlInsideLock_AndStartedMigrationsFinish()
    {
        var scopeFactory = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();

        var state1 = new SharedMigrationState();
        var allowStart1 = true;
        using (var service1 = new GuardedVendorSchemaService(
            scopeFactory,
            state1,
            beforeDdl: _ =>
            {
                // Simulates admission getting latched right at the pre-DDL hook inside ProcessApplyLock.
                allowStart1 = false;
                return Task.CompletedTask;
            }))
        {
            var refused = await service1.ApplyAsync(
                "startup-auto", null, TestContext.Current.CancellationToken,
                canStartMigration: () => allowStart1);
            Assert.Equal(VendorSchemaApplyOutcome.Refused, refused.Outcome);
            Assert.Equal(VendorSchemaService.AuditCheckpointNotVerifiedCode, refused.ErrorCode);
            Assert.Equal(0, state1.MigrateCount); // Zero DDL executed!
        }

        // Once MigrateAsync has started (predicate was true at boundary), flipping admission later does not abandon DDL halfway.
        var state2 = new SharedMigrationState();
        var allowStart2 = true;
        state2.OnMigrateStarted = () => { allowStart2 = false; };
        using (var service2 = new GuardedVendorSchemaService(scopeFactory, state2, beforeDdl: null))
        {
            var applied = await service2.ApplyAsync(
                "startup-auto", null, TestContext.Current.CancellationToken,
                canStartMigration: () => allowStart2);
            Assert.False(allowStart2);
            Assert.Equal(VendorSchemaApplyOutcome.Applied, applied.Outcome);
            Assert.Equal(1, state2.MigrateCount);
            Assert.True(state2.Completed);
        }
    }

    [Fact]
    public async Task StartupSchemaService_DoesNotStartDdlWhenIntegrityLatchHappensDuringEnforceStatusRead()
    {
        var admission = new DatabaseRecoveryAuditAdmissionState();
        // Admission is healthy at DatabaseRecoverySchemaStartupService entry, then latches during EnforceAsync GetStatusAsync read:
        var state = new SharedMigrationState();
        var schema = new GuardedVendorSchemaService(
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            state,
            beforeDdl: null,
            onReadStatus: () => admission.MarkIntegrityFailure(),
            mode: VendorSchemaUpdateMode.Auto);

        var hostService = new DatabaseRecoverySchemaStartupService(
            schema,
            NullLogger<DatabaseRecoverySchemaStartupService>.Instance,
            policy: null,
            delay: null,
            admissionState: admission);

        await hostService.RunAsync(TestContext.Current.CancellationToken);
        Assert.True(admission.HasIntegrityFailure);
        Assert.Equal(0, state.MigrateCount);
    }

    [Fact]
    public async Task VendorSchemaStartupEnforce_DeferredByAdmissionReturnsBeforeAnyStatusQuery()
    {
        var schema = new CountingUpToDateSchemaService();
        var result = await Faranou.Vendor.Host.Schema.VendorSchemaStartup.EnforceAsync(
            schema,
            NullLogger.Instance,
            TestContext.Current.CancellationToken,
            policy: new VendorSchemaStartupPolicy(2, TimeSpan.Zero, TimeSpan.Zero),
            delay: (_, _) => Task.CompletedTask,
            canStartMigration: () => false);
        Assert.Equal(VendorSchemaStartupResult.DeferredByAdmission, result);
        Assert.Equal(0, schema.ReadCount);
    }

    [Fact]
    public void HandoffCommand_UsesRecoveryTargetOnlyForPreLoginAndQuotesSpecialServerAndDatabaseNames()
    {
        Assert.Equal(
            "dotnet run --project Vendor/Vendor.Host -- database-status --use-recovery-target --expect-server=localhost --expect-database=VendorDb",
            DatabaseRecoveryEndpoints.BuildDatabaseStatusCommand("localhost", "VendorDb", useRecoveryStoreTarget: true));

        var special = DatabaseRecoveryEndpoints.BuildDatabaseStatusCommand("localhost\\SQLEXPRESS", "Vendor Db", useRecoveryStoreTarget: true);
        Assert.Contains("database-status --use-recovery-target", special, StringComparison.Ordinal);
        Assert.Contains("--expect-server='localhost\\SQLEXPRESS'", special, StringComparison.Ordinal);
        Assert.Contains("--expect-database='Vendor Db'", special, StringComparison.Ordinal);

        var singleQuote = DatabaseRecoveryEndpoints.BuildDatabaseStatusCommand("localhost", "Db'O", useRecoveryStoreTarget: false);
        Assert.DoesNotContain("--use-recovery-target", singleQuote, StringComparison.Ordinal);
        Assert.Contains(@"--expect-database='Db'\''O'", singleQuote, StringComparison.Ordinal);

        var refusedResult = new VendorSchemaApplyResult(
            VendorSchemaApplyOutcome.Refused, [], ErrorCatalog.DestructiveMigrationRequiresReview);

        var adminMsg = DatabaseRecoveryEndpoints.MapApplyResult(
            refusedResult, fromPreLogin: false, reviewedServer: "cfg-host", reviewedDatabase: "CfgDb").Message;
        Assert.DoesNotContain("--use-recovery-target", adminMsg, StringComparison.Ordinal);
        Assert.Contains("--expect-server=cfg-host", adminMsg, StringComparison.Ordinal);
        Assert.Contains("--expect-database=CfgDb", adminMsg, StringComparison.Ordinal);

        var preLoginMsg = DatabaseRecoveryEndpoints.MapApplyResult(
            refusedResult, fromPreLogin: true, reviewedServer: "localhost", reviewedDatabase: "RecDb").Message;
        Assert.Contains("database-status --use-recovery-target", preLoginMsg, StringComparison.Ordinal);
        Assert.Contains("--expect-server=localhost", preLoginMsg, StringComparison.Ordinal);
        Assert.Contains("--expect-database=RecDb", preLoginMsg, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartupLoader_MarksStoreLoadedMigrationOnlyWhenItLoadedIt_NotForExternalConfigEvenWhenIdenticalString()
    {
        var root = NewTempDir("store-src-marker");
        try
        {
            var keysDir = Path.Combine(root, "keys");
            var storeDir = Path.Combine(root, "store");
            Directory.CreateDirectory(keysDir);
            var savedRt = BuildSqlCs("localhost", "VendorDb", "saved_rt", "SavedRt-Pass-12345");
            var savedMig = BuildSqlCs("localhost", "VendorDb", "saved_mig", "SavedMig-Pass-12345");
            using (var dp = BuildDataProtection(keysDir))
            {
                var writerStore = new DatabaseRecoveryStore(
                    dp.GetRequiredService<IDataProtectionProvider>(),
                    new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir
                    }).Build());
                await writerStore.SaveRuntimeConnectionAsync(savedRt, savedMig, TestContext.Current.CancellationToken);
            }

            var env = new FakeHostEnvironment(Environments.Staging, Path.Combine(root, "content"));

            // Case A: loader fills VendorMigrationDb from .dat -> co-located source marker is "true".
            var cmStore = new ConfigurationManager();
            cmStore.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir,
                ["DataProtection:KeysDirectory"] = keysDir,
                ["ConnectionStrings:VendorDb"] = ""
            });
            await DatabaseRecoveryStartupConfiguration.ApplyAsync(cmStore, cmStore, TestContext.Current.CancellationToken, env);
            Assert.Equal(savedMig, cmStore[VendorSchemaUpdateOptions.MigrationConnectionKey]);
            Assert.Equal("true", cmStore[DatabaseRecoveryStartupConfiguration.StoreLoadedMigrationSourceKey]);

            // Case B: external configuration explicitly sets VendorMigrationDb (same string value!) before ApplyAsync ->
            // loader does NOT mark it as store-loaded even though string equals savedMig.
            var cmExternal = new ConfigurationManager();
            cmExternal.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir,
                ["DataProtection:KeysDirectory"] = keysDir,
                ["ConnectionStrings:VendorDb"] = savedRt,
                [VendorSchemaUpdateOptions.MigrationConnectionKey] = savedMig
            });
            await DatabaseRecoveryStartupConfiguration.ApplyAsync(cmExternal, cmExternal, TestContext.Current.CancellationToken, env);
            Assert.Equal(savedMig, cmExternal[VendorSchemaUpdateOptions.MigrationConnectionKey]);
            Assert.Null(cmExternal[DatabaseRecoveryStartupConfiguration.StoreLoadedMigrationSourceKey]);
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [Fact]
    public async Task RecoveryTargetHandoff_KeysDirectoryPointingToExistingFile_ReturnsFalseWithoutThrowingIOException()
    {
        var root = NewTempDir("keydir-is-file");
        try
        {
            var keyFile = Path.Combine(root, "not-a-directory.dat");
            await File.WriteAllTextAsync(keyFile, "existing regular file");
            var cm = new ConfigurationManager();
            cm.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DataProtection:KeysDirectory"] = keyFile,
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = Path.Combine(root, "store"),
                ["ConnectionStrings:VendorDb"] = "Server=explicit.test;Database=OtherDb;"
            });
            var prodEnv = new FakeHostEnvironment(Environments.Production, Path.Combine(root, "content"));
            var ok = await DatabaseRecoveryStartupConfiguration.ApplyRecoveryStoreTargetAsync(
                cm, TestContext.Current.CancellationToken, prodEnv);
            Assert.False(ok);
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [Fact]
    public void PrepareGate_ResolutionFailure_UsesConstantFallbackKey_NeverStoresRuntimeConnectionStringOrPassword()
    {
        const string passwordCanary = "SuperSecret-Pw-CANARY-1026-NeverKey";
        var explicitCs = "Server=localhost;Database=VendorDb;User Id=sa;Password=" + passwordCanary + ";";
        var badCfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:VendorDb"] = explicitCs,
            // Relative StoreDirectory makes ResolveStoreDirectory throw config_invalid -> fallback branch runs:
            [DatabaseRecoveryStore.StoreDirectoryConfigKey] = "relative-store-subdir"
        }).Build();

        var key1 = DatabaseRecoveryEndpoints.ResolvePrepareGateKey(badCfg);
        var key2 = DatabaseRecoveryEndpoints.ResolvePrepareGateKey(badCfg);

        Assert.False(string.IsNullOrWhiteSpace(key1));
        Assert.Equal(key1, key2);
        Assert.NotEqual(explicitCs, key1);
        Assert.DoesNotContain(passwordCanary, key1, StringComparison.Ordinal);
        Assert.DoesNotContain("Password", key1, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TargetAuditScopeDisposalHelpers_AlwaysDisposeInnerScope_EvenWhenWriterDisposeThrows()
    {
        var innerDisposedCount = 0;
        void DisposeInner() => innerDisposedCount++;

        // Sync path: writer dispose throws -> inner scope must still be disposed via finally and original fault surfaces.
        var ex = Assert.Throws<InvalidOperationException>(() =>
            TargetAuditScopeFactory.DisposeSyncSafely(
                new ThrowingAsyncDisposable(() => throw new InvalidOperationException("writer-dispose-failed")),
                DisposeInner));
        Assert.Equal("writer-dispose-failed", ex.Message);
        Assert.Equal(1, innerDisposedCount);

        // Async path: same guarantee.
        var innerAsyncDisposed = 0;
        ValueTask DisposeInnerAsync()
        {
            innerAsyncDisposed++;
            return ValueTask.CompletedTask;
        }

        var asyncEx = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await TargetAuditScopeFactory.DisposeAsyncSafelyAsync(
                new ThrowingAsyncDisposable(() => throw new InvalidOperationException("writer-async-dispose-failed")),
                DisposeInnerAsync));
        Assert.Equal("writer-async-dispose-failed", asyncEx.Message);
        Assert.Equal(1, innerAsyncDisposed);

        // Healthy writer path disposes inner scope once too.
        var okInner = 0;
        await TargetAuditScopeFactory.DisposeAsyncSafelyAsync(
            new ThrowingAsyncDisposable(() => { }),
            () => { okInner++; return ValueTask.CompletedTask; });
        Assert.Equal(1, okInner);
    }

    private sealed class ThrowingAsyncDisposable(Action onDispose) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            onDispose();
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task StoreSaveMigration_RollsBackPriorBytesWhenVerificationCancelledAfterMove()
    {
        var root = NewTempDir("store-mig-cancel-rollback");
        try
        {
            var keysDir = Path.Combine(root, "keys");
            var storeDir = Path.Combine(root, "store");
            using var dp = BuildDataProtection(keysDir);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir
            }).Build();
            var store = new DatabaseRecoveryStore(dp.GetRequiredService<IDataProtectionProvider>(), config);
            var ct = TestContext.Current.CancellationToken;
            var rtA = BuildSqlCs("localhost", "VendorDb", "rt_a", "RtPass-91234567!");
            var migA = BuildSqlCs("localhost", "VendorDb", "mig_a", "MigPass-91234567!");
            await store.SaveRuntimeConnectionAsync(rtA, null, ct);

            var dataFile = Path.Combine(storeDir, DatabaseRecoveryStore.ProtectedFileName);
            var priorBytes = await File.ReadAllBytesAsync(dataFile, ct);

            using var cts = new CancellationTokenSource();
            store.AfterWriteBeforeVerifyForTests = async (path, _) =>
            {
                await File.WriteAllBytesAsync(path, [9, 8, 7, 6, 5], CancellationToken.None);
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            };

            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                store.SaveMigrationConnectionAsync(migA, cts.Token));
            store.AfterWriteBeforeVerifyForTests = null;

            Assert.True(
                (await File.ReadAllBytesAsync(dataFile, CancellationToken.None)).AsSpan().SequenceEqual(priorBytes),
                "cancelled verification after File.Move must roll back exact previous envelope bytes");
            var loaded = await store.LoadAsync(CancellationToken.None);
            Assert.NotNull(loaded);
            Assert.Equal(rtA, loaded!.RuntimeConnection);
            Assert.Null(loaded.MigrationConnection);
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [Fact]
    public async Task StoreSaveRuntime_RemovesFreshEnvelopeWhenVerificationCancelledAfterMove()
    {
        var root = NewTempDir("store-rt-cancel-rollback");
        try
        {
            var keysDir = Path.Combine(root, "keys");
            var storeDir = Path.Combine(root, "store");
            using var dp = BuildDataProtection(keysDir);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir
            }).Build();
            var store = new DatabaseRecoveryStore(dp.GetRequiredService<IDataProtectionProvider>(), config);
            var rtA = BuildSqlCs("localhost", "VendorDb", "rt_a", "RtPass-91234567!");
            var dataFile = Path.Combine(storeDir, DatabaseRecoveryStore.ProtectedFileName);

            using var cts = new CancellationTokenSource();
            store.AfterWriteBeforeVerifyForTests = (_, _) =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            };

            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                store.SaveRuntimeConnectionAsync(rtA, null, cts.Token));
            store.AfterWriteBeforeVerifyForTests = null;

            Assert.False(File.Exists(dataFile));
            Assert.Null(await store.LoadAsync(CancellationToken.None));
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [Fact]
    public void RuntimePrivilegeProbe_ProbeSqlAndPolicyCoverImpersonateAndSchemaOrObjectOwnership()
    {
        var sql = RecoveryRuntimePrivilegePolicy.BuildProbeSql();
        Assert.True(sql.Contains("dp.class = 4", StringComparison.Ordinal), "probe must query database-principal IMPERSONATE (dp.class = 4)");
        Assert.True(sql.Contains("sys.schemas", StringComparison.Ordinal), "probe must query schema/object ownership (sys.schemas)");

        var clean = new RuntimePrivilegeProbe([], [], ["SELECT", "INSERT", "UPDATE"], ["CONNECT SQL", "VIEW ANY DATABASE"], true, true);
        Assert.True(RecoveryRuntimePrivilegePolicy.Evaluate(clean).Allowed);
        Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(clean with { DatabasePermissions = ["SELECT", "IMPERSONATE"] }).Allowed);
    }

    [Fact]
    public async Task SchemaStartup_ResumesAutoMigrationAfterDeferralRaisedDuringStatusCheckClears()
    {
        var scopeFactory = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        var state = new SharedMigrationState();
        var admission = new DatabaseRecoveryAuditAdmissionState();
        var deferOnce = 0;
        var delayCalls = 0;

        void OnReadStatus()
        {
            // Healthy at entry; admission becomes deferred while EnforceAsync is reading status BEFORE its loop returns.
            if (Interlocked.Exchange(ref deferOnce, 1) == 0)
            {
                admission.MarkDeferred();
            }
        }

        Task DelayAsync(TimeSpan _, CancellationToken __)
        {
            delayCalls++;
            // Later checkpoint verification succeeds -> admission reopens (no integrity latch).
            admission.MarkVerified();
            return Task.CompletedTask;
        }

        var policy = new VendorSchemaStartupPolicy(2, TimeSpan.Zero, TimeSpan.Zero);
        using var service = new GuardedVendorSchemaService(
            scopeFactory, state, beforeDdl: null, onReadStatus: OnReadStatus, mode: VendorSchemaUpdateMode.Auto);
        var hostService = new DatabaseRecoverySchemaStartupService(
            service,
            NullLogger<DatabaseRecoverySchemaStartupService>.Instance,
            policy,
            DelayAsync,
            admissionState: admission);

        var ct = TestContext.Current.CancellationToken;
        await hostService.RunAsync(ct).WaitAsync(TimeSpan.FromSeconds(15), ct);

        Assert.False(admission.RequiresAuditVerification);
        Assert.True(delayCalls >= 1, $"expected deferral wait to be used (delayCalls={delayCalls})");
        Assert.Equal(1, state.MigrateCount);
    }

    [Fact]
    public async Task SchemaStartup_NeverResumesAutoMigrationWhenIntegrityLatchFollowsDeferral()
    {
        var scopeFactory = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        var state = new SharedMigrationState();
        var admission = new DatabaseRecoveryAuditAdmissionState();
        admission.MarkDeferred();

        Task DelayAsync(TimeSpan _, CancellationToken __)
        {
            admission.MarkIntegrityFailure();
            return Task.CompletedTask;
        }

        var policy = new VendorSchemaStartupPolicy(2, TimeSpan.Zero, TimeSpan.Zero);
        using var service = new GuardedVendorSchemaService(
            scopeFactory, state, beforeDdl: null, onReadStatus: null, mode: VendorSchemaUpdateMode.Auto);
        var hostService = new DatabaseRecoverySchemaStartupService(
            service,
            NullLogger<DatabaseRecoverySchemaStartupService>.Instance,
            policy,
            DelayAsync,
            admissionState: admission);

        var ct = TestContext.Current.CancellationToken;
        await hostService.RunAsync(ct).WaitAsync(TimeSpan.FromSeconds(15), ct);

        Assert.True(admission.HasIntegrityFailure);
        Assert.Equal(0, state.MigrateCount);
    }

    [Fact]
    public async Task AuditScopeWriterDisposal_BoundsHangingCleanupAndStillDisposesInnerScope()
    {
        var innerDisposed = 0;
        ValueTask DisposeInnerAsync()
        {
            innerDisposed++;
            return ValueTask.CompletedTask;
        }

        var writer = new HangingAsyncDisposable();
        Exception? caught = null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await TargetAuditScopeFactory.DisposeAsyncSafelyAsync(writer, DisposeInnerAsync)
                .AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception exception)
        {
            caught = exception;
        }
        sw.Stop();

        Assert.Equal(1, innerDisposed);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(9), $"writer cleanup exceeded budget: {sw.Elapsed.TotalSeconds:F1}s");
        Assert.True(caught is null || caught is TimeoutException, $"unexpected disposal outcome: {caught?.GetType().Name}");
    }

    private sealed class HangingAsyncDisposable : IAsyncDisposable
    {
        private readonly TaskCompletionSource<bool> _never = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask DisposeAsync() => new(_never.Task);
    }

    [Fact]
    public async Task RecoveryAuditRecorder_CommittedAuditStaysTrueWhenCleanupHangsWithinBudget()
    {
        var disposeCalled = false;
        var never = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer = new TargetBoundTestWriter(() =>
        {
            disposeCalled = true;
            return new ValueTask(never.Task);
        });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var committed = await RecoveryAuditRecorder.RunTargetAuditWithBoundedCleanupAsync(
            writer,
            _ => Task.CompletedTask,
            TimeSpan.FromSeconds(2),
            CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        sw.Stop();

        Assert.True(committed);
        Assert.True(disposeCalled);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(4), $"cleanup overran budget: {sw.Elapsed.TotalSeconds:F2}s");
    }

    [Fact]
    public async Task RecoveryAuditRecorder_CommittedAuditStaysTrueWhenCleanupThrows()
    {
        var disposeCalled = false;
        var writer = new TargetBoundTestWriter(() =>
        {
            disposeCalled = true;
            return ValueTask.FromException(new InvalidOperationException("cleanup-failed"));
        });
        var committed = await RecoveryAuditRecorder.RunTargetAuditWithBoundedCleanupAsync(
            writer,
            _ => Task.CompletedTask,
            TimeSpan.FromSeconds(2),
            CancellationToken.None);

        Assert.True(committed);
        Assert.True(disposeCalled);
    }

    [Fact]
    public async Task RecoveryAuditRecorder_AppendFailureStillRunsBoundedCleanupAndRethrowsOriginal()
    {
        var disposeCalled = false;
        var writer = new TargetBoundTestWriter(() =>
        {
            disposeCalled = true;
            return ValueTask.FromException(new InvalidOperationException("cleanup-also-failed"));
        });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await RecoveryAuditRecorder.RunTargetAuditWithBoundedCleanupAsync(
                writer,
                _ => Task.FromException(new InvalidOperationException("audit-write-failed")),
                TimeSpan.FromSeconds(2),
                CancellationToken.None);
        });
        Assert.Equal("audit-write-failed", ex.Message);
        Assert.True(disposeCalled);
    }

    [Fact]
    public async Task RecoveryAuditRecorder_HangingAppendHonorsBudgetAndStillAttemptsBoundedCleanup()
    {
        var disposeCalled = false;
        var never = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer = new TargetBoundTestWriter(() =>
        {
            disposeCalled = true;
            return ValueTask.CompletedTask;
        });

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(async () =>
        {
            await RecoveryAuditRecorder.RunTargetAuditWithBoundedCleanupAsync(
                writer,
                _ => never.Task,
                TimeSpan.FromMilliseconds(700),
                CancellationToken.None);
        });
        sw.Stop();
        Assert.True(disposeCalled);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"append cleanup overran budget: {sw.Elapsed.TotalSeconds:F2}s");
    }

    [Fact]
    public void RuntimePrivilegeProbe_OwnershipFlagRefusesEnrollmentAndProbeSqlCoversSchemasObjectsAndClass4()
    {
        var clean = new RuntimePrivilegeProbe([], [], ["SELECT", "INSERT", "UPDATE"], ["CONNECT SQL"], true, true);
        Assert.False(clean.OwnsSchemaOrObject);
        Assert.True(RecoveryRuntimePrivilegePolicy.Evaluate(clean).Allowed);

        var owner = clean with { OwnsSchemaOrObject = true };
        Assert.False(RecoveryRuntimePrivilegePolicy.Evaluate(owner).Allowed);

        var sql = RecoveryRuntimePrivilegePolicy.BuildProbeSql();
        Assert.Contains("sys.schemas", sql, StringComparison.Ordinal);
        Assert.Contains("sys.objects", sql, StringComparison.Ordinal);
        Assert.Contains("dp.class = 4", sql, StringComparison.Ordinal);
        Assert.Contains("IMPERSONATE", sql, StringComparison.Ordinal);
        Assert.Contains("dp.state IN (N'G', N'W')", sql, StringComparison.Ordinal);
    }

    private sealed class TargetBoundTestWriter(Func<ValueTask> onDispose) : IAsyncDisposable
    {
        private readonly Func<ValueTask> _onDispose = onDispose;

        public ValueTask DisposeAsync() => _onDispose();
    }

    // ================= helpers =================

    private static string BuildSqlCs(string dataSource, string catalog, string user, string password) => new SqlConnectionStringBuilder
    {
        DataSource = dataSource,
        InitialCatalog = catalog,
        UserID = user,
        Password = password,
        Encrypt = true,
        TrustServerCertificate = RecoveryConnectionStrings.IsLocalDataSource(dataSource),
        Pooling = false
    }.ConnectionString;

    private static ServiceProvider BuildDataProtection(string keysDir)
    {
        Directory.CreateDirectory(keysDir);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection()
            .SetApplicationName("Faranou.Vendor.ControlPlane")
            .PersistKeysToFileSystem(new DirectoryInfo(keysDir));
        return services.BuildServiceProvider();
    }

    private static string NewTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"faranou-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    private static async Task<WebApplication> StartAdmissionHostAsync(
        string environmentName,
        IConfiguration configuration,
        DatabaseRecoveryAuditAdmissionState admission)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = environmentName,
            ApplicationName = typeof(DatabaseRecoveryFinalReviewTests).Assembly.GetName().Name,
            ContentRootPath = Path.GetTempPath()
        });
        builder.WebHost.UseTestServer();
        builder.WebHost.UseSetting("ContentRoot", Path.GetTempPath());
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddConfiguration(configuration);
        builder.Services.AddLogging();
        builder.Services.AddRouting();
        builder.Services.AddSingleton(admission);

        var app = builder.Build();
        app.UseDatabaseRecoveryAuditAdmission();
        app.MapGet("/", () => Results.Content("<html>shell</html>", "text/html"));
        app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
        app.MapGet(DatabaseRecoveryEndpoints.StatusPath, () => Results.Ok(new { ok = true }));
        app.MapGet(DatabaseRecoveryEndpoints.AntiforgeryPath, () => Results.Ok(new { requestToken = "test" }));
        app.MapGet("/api/vendor/customers", () => Results.Ok(new { ok = true }));
        app.MapGet("/api/auth/me", () => Results.Ok(new { auth = true }));
        app.MapPost("/api/auth/password", () => Results.Ok(new { signedIn = true }));
        app.MapGet("/api/bootstrap/status", () => Results.Ok(new { bootstrap = true }));
        app.MapGet("/api/system/schema", () => Results.Ok(new { schema = true }));
        app.MapGet("/api/development/database-setup", () => Results.Ok(new { dev = true }));
        app.MapGet("/api/admin/system-readiness", () => Results.Ok(new { ready = true }));
        await app.StartAsync();
        return app;
    }

    private static async Task AssertServiceUnavailable503Async(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(ErrorCatalog.DatabaseUnavailable, doc.RootElement.GetProperty("errorCode").GetString());
            var keys = doc.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            Assert.True(keys.SetEquals(TwelveProblemKeys), $"Expected 12 problem keys, got {string.Join(",", keys)}");
        }
    }

    private sealed class FakeHostEnvironment(string environmentName, string contentRootPath) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Faranou.Vendor.Tests";
        public string ContentRootPath { get; set; } = contentRootPath;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    private sealed class SharedMigrationState
    {
        private int _migrateCount;
        private int _activeMigrators;
        private int _maxConcurrent;

        public volatile bool Completed;
        public int MigrateCount => Volatile.Read(ref _migrateCount);
        public int MaxConcurrentMigrators => Volatile.Read(ref _maxConcurrent);

        public Action? OnMigrateStarted;

        public async Task RunMigrateAsync()
        {
            var active = Interlocked.Increment(ref _activeMigrators);
            var previousMax = Volatile.Read(ref _maxConcurrent);
            while (active > previousMax &&
                   Interlocked.CompareExchange(ref _maxConcurrent, active, previousMax) != previousMax)
            {
                previousMax = Volatile.Read(ref _maxConcurrent);
            }

            try
            {
                OnMigrateStarted?.Invoke();
                await Task.Delay(TimeSpan.FromMilliseconds(120));
                Completed = true;
                Interlocked.Increment(ref _migrateCount);
            }
            finally
            {
                Interlocked.Decrement(ref _activeMigrators);
            }
        }
    }

    private sealed class GuardedVendorSchemaService(
        IServiceScopeFactory scopeFactory,
        SharedMigrationState state,
        Func<CancellationToken, Task>? beforeDdl,
        Action? onReadStatus = null,
        VendorSchemaUpdateMode mode = VendorSchemaUpdateMode.Confirm) : VendorSchemaService(
        scopeFactory,
        new ConfigurationBuilder().Build(),
        new VendorSchemaUpdateOptions(mode),
        TimeProvider.System,
        NullLogger<VendorSchemaService>.Instance)
    {
        private readonly FakeMigrationTarget _target = new(state);

        protected internal override Task<VendorSchemaStatus> ReadStatusAsync(CancellationToken cancellationToken)
        {
            onReadStatus?.Invoke();
            return Task.FromResult(state.Completed
                ? new VendorSchemaStatus(VendorSchemaState.UpToDate, [], 2)
                : new VendorSchemaStatus(VendorSchemaState.UpdateRequired, ["m1"], 1));
        }

        protected internal override Task<IVendorMigrationTarget> OpenMigrationTargetAsync(
            string? migrationConnection,
            CancellationToken cancellationToken) =>
            Task.FromResult<IVendorMigrationTarget>(_target);

        protected internal override async Task CheckBeforeMigrationDdlAsync(CancellationToken cancellationToken)
        {
            if (beforeDdl is not null)
            {
                await beforeDdl(cancellationToken);
            }
        }
    }

    private sealed class FakeMigrationTarget(SharedMigrationState state) : IVendorMigrationTarget
    {
        public Task<VendorDatabaseIdentity?> ReadIdentityAsync(CancellationToken cancellationToken) =>
            Task.FromResult<VendorDatabaseIdentity?>(new VendorDatabaseIdentity("srv", "VendorDb", "guid-1"));

        public async Task<VendorSchemaStatus> ReadStatusAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(40), cancellationToken);
            return state.Completed
                ? new VendorSchemaStatus(VendorSchemaState.UpToDate, [], 2)
                : new VendorSchemaStatus(VendorSchemaState.UpdateRequired, ["m1"], 1);
        }

        public Task MigrateAsync() => state.RunMigrateAsync();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class CountingUpToDateSchemaService() : VendorSchemaService(
        new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
        new ConfigurationBuilder().Build(),
        new VendorSchemaUpdateOptions(VendorSchemaUpdateMode.Auto),
        TimeProvider.System,
        NullLogger<VendorSchemaService>.Instance)
    {
        private int _readCount;
        public int ReadCount => Volatile.Read(ref _readCount);

        protected internal override Task<VendorSchemaStatus> ReadStatusAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _readCount);
            return Task.FromResult(new VendorSchemaStatus(VendorSchemaState.UpToDate, [], 5));
        }
    }
}
