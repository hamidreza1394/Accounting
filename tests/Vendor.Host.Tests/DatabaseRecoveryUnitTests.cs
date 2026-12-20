using System.ComponentModel;
using System.Net.Sockets;
using System.Net;
using System.Reflection;
using System.Text;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.DatabaseRecovery;
using Faranou.Vendor.Host.Errors;
using Faranou.Vendor.Host.Schema;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

public sealed class DatabaseRecoveryUnitTests
{
    private const string SecretCanary = "CanarY-Passw0rd-Secret-918273-Faranou";

    [Fact]
    public void SqlClassifier_UsesNumbersAndInnerExceptions_AndNeverLeaksMessage()
    {
        var canaryException = CreateSqlException(18456, SecretCanary);
        var wrapped = new InvalidOperationException("Wrapper quoting " + SecretCanary, canaryException);

        var failure = SqlFailureDiagnosis.Classify(wrapped);

        Assert.Equal(ErrorCatalog.DatabaseAuthenticationFailed, failure.Code);
        Assert.Contains(18456, failure.SqlErrorNumbers);
        Assert.False(string.IsNullOrWhiteSpace(failure.UserMessage));
        Assert.False(string.IsNullOrWhiteSpace(failure.SuggestedAction));
        Assert.DoesNotContain(SecretCanary, failure.UserMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretCanary, failure.SuggestedAction, StringComparison.Ordinal);
        Assert.DoesNotContain("Login failed", failure.UserMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(SqlFailureDiagnosis.IsNetworkStageFailure(failure));
    }

    [Theory]
    [InlineData(53, ErrorCatalog.DatabaseUnavailable, true)]
    [InlineData(2, ErrorCatalog.DatabaseUnavailable, true)]
    [InlineData(26, ErrorCatalog.DatabaseInstanceNotFound, true)]
    [InlineData(40, ErrorCatalog.DatabaseInstanceNotFound, true)]
    [InlineData(10060, ErrorCatalog.DatabaseUnavailable, true)]
    [InlineData(-2, ErrorCatalog.DatabaseTimeout, true)]
    [InlineData(233, ErrorCatalog.DatabaseConnectionClosed, true)]
    [InlineData(4060, ErrorCatalog.DatabaseAccessDenied, false)]
    [InlineData(916, ErrorCatalog.DatabaseAccessDenied, false)]
    [InlineData(229, ErrorCatalog.DatabasePermissionDenied, false)]
    [InlineData(1105, ErrorCatalog.DatabaseDiskFull, false)]
    [InlineData(5170, ErrorCatalog.DatabaseFileError, false)]
    public void SqlClassifier_MapsSpecificSqlNumbers(int number, string expectedCode, bool networkStageFailure)
    {
        var failure = SqlFailureDiagnosis.Classify(CreateSqlException(number, SecretCanary));

        Assert.Equal(expectedCode, failure.Code);
        Assert.Equal(networkStageFailure, SqlFailureDiagnosis.IsNetworkStageFailure(failure));
        Assert.DoesNotContain(SecretCanary, failure.UserMessage, StringComparison.Ordinal);
        Assert.True(failure.Status is >= 400 and < 600);
    }

    [Fact]
    public void SqlClassifier_MapsErrorsCollectionBeyondTopLevelNumber()
    {
        // Outer SqlException.Number differs from another error entry in Errors[*].Number (both are checked!).
        var failure = SqlFailureDiagnosis.Classify(CreateSqlExceptionWithManyErrors(
            primaryNumber: 50000,
            secondNumber: 18488,
            SecretCanary));

        Assert.Equal(ErrorCatalog.DatabaseAuthenticationFailed, failure.Code);
        Assert.Contains(50000, failure.SqlErrorNumbers);
        Assert.Contains(18488, failure.SqlErrorNumbers);
        Assert.DoesNotContain(SecretCanary, failure.UserMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void SqlClassifier_UsesWin32AndSocketCodes_AndDdlPreferenceFor262()
    {
        var win32Network = SqlFailureDiagnosis.Classify(new Win32Exception(53, SecretCanary));
        Assert.Equal(ErrorCatalog.DatabaseUnavailable, win32Network.Code);

        var win32Permission = SqlFailureDiagnosis.Classify(new Win32Exception(5, SecretCanary));
        Assert.Equal(ErrorCatalog.WindowsPermissionDenied, win32Permission.Code);

        var win32Ddl = SqlFailureDiagnosis.Classify(new Win32Exception(5, SecretCanary), preferDdlPermissionCode: true);
        Assert.Equal(ErrorCatalog.DdlPermissionDenied, win32Ddl.Code);

        var socket = SqlFailureDiagnosis.Classify(new SocketException((int)SocketError.ConnectionRefused), false);
        Assert.Equal(ErrorCatalog.DatabaseUnavailable, socket.Code);
        Assert.True(SqlFailureDiagnosis.IsNetworkStageFailure(socket));

        var ddl = SqlFailureDiagnosis.Classify(CreateSqlException(262, SecretCanary), preferDdlPermissionCode: true);
        Assert.Equal(ErrorCatalog.DdlPermissionDenied, ddl.Code);

        var plain = SqlFailureDiagnosis.Classify(new UnauthorizedAccessException(SecretCanary));
        Assert.Equal(ErrorCatalog.WindowsPermissionDenied, plain.Code);

        var other = SqlFailureDiagnosis.Classify(new Exception(SecretCanary));
        Assert.Equal(ErrorCatalog.InternalError, other.Code);
        Assert.DoesNotContain(SecretCanary, other.UserMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void FromApplyResult_ReturnsCatalogCodesAndPersianText_WithoutRawEcho()
    {
        var emptyRefusal = SqlFailureDiagnosis.FromApplyResult("database_not_proven_vendor");
        Assert.Equal(ErrorCatalog.DatabaseNotProvenVendor, emptyRefusal.Code);
        Assert.False(string.IsNullOrWhiteSpace(emptyRefusal.UserMessage));

        var review = SqlFailureDiagnosis.FromApplyResult("destructive_migration_requires_review");
        Assert.Equal(ErrorCatalog.DestructiveMigrationRequiresReview, review.Code);
        Assert.DoesNotContain("destructive_migration", review.UserMessage);

        var unknown = SqlFailureDiagnosis.FromApplyResult("sql-secret-canary-message");
        Assert.Equal(ErrorCatalog.MigrationFailed, unknown.Code);
        Assert.DoesNotContain("sql-secret-canary-message", unknown.UserMessage);
    }

    [Fact]
    public void Challenge_UsesFixedTimeHashValidation_AndHonoursFixedSecret()
    {
        var randomChallenge = new VendorDatabaseRecoveryChallenge(TimeProvider.System);
        var code = randomChallenge.Issue();
        Assert.False(string.IsNullOrWhiteSpace(code));
        Assert.Equal(code, randomChallenge.Issue());
        Assert.True(randomChallenge.TryValidate(code));
        Assert.False(randomChallenge.TryValidate(code + "x"));
        Assert.False(randomChallenge.TryValidate("wrong-code"));
        Assert.False(randomChallenge.TryValidate(null));
        Assert.False(randomChallenge.TryValidate("   "));

        var fixedChallenge = new VendorDatabaseRecoveryChallenge("fixed-operator-challenge-123");
        Assert.True(fixedChallenge.TryValidate("fixed-operator-challenge-123"));
        Assert.False(fixedChallenge.TryValidate("other"));
        fixedChallenge.PrintToConsoleOnce();
        fixedChallenge.PrintToConsoleOnce();
        Assert.True(fixedChallenge.TryValidate("fixed-operator-challenge-123"));
    }

    [Fact]
    public void InputValidators_RespectAllowedServersDatabaseNamesAndAuthModes()
    {
        var configuration = new ConfigurationBuilder().Build();

        Assert.True(RecoveryInputValidator.TryValidateTarget("localhost", "VendorDb", configuration, out _, out _, out _));
        Assert.True(RecoveryInputValidator.TryValidateTarget("127.0.0.1,1433", "Vendor_Db.1", configuration, out _, out _, out _));
        Assert.False(RecoveryInputValidator.TryValidateTarget("sql.internal.customer.example", "VendorDb", configuration, out _, out _, out var serverError));
        Assert.False(string.IsNullOrWhiteSpace(serverError));
        Assert.DoesNotContain("sql.internal.customer.example", serverError!);

        Assert.False(RecoveryInputValidator.TryValidateTarget("localhost", "master", configuration, out _, out _, out var dbError));
        Assert.False(string.IsNullOrWhiteSpace(dbError));
        Assert.False(RecoveryInputValidator.TryValidateTarget("localhost", "Vendor;DROP", configuration, out _, out _, out _));

        Assert.True(RecoveryInputValidator.TryValidateAuth("sql", "sa", out _, out _));
        Assert.True(RecoveryInputValidator.TryValidateAuth("integrated", null, out var integrated, out _));
        Assert.Equal("integrated", integrated);
        Assert.False(RecoveryInputValidator.TryValidateAuth("oauth", "user", out _, out _));
        Assert.False(RecoveryInputValidator.TryValidateAuth("sql", "", out _, out _));
    }

    [Fact]
    public void GuardChecksLoopbackHostAndRemoteIp()
    {
        Assert.True(DatabaseRecoveryGuard.IsLoopback(CreateContext("https", "localhost", IPAddress.Loopback)));
        Assert.True(DatabaseRecoveryGuard.IsLoopback(CreateContext("https", "::1", IPAddress.IPv6Loopback)));
        Assert.False(DatabaseRecoveryGuard.IsLoopback(CreateContext("https", "vendor.example.com", IPAddress.Loopback)));
        Assert.False(DatabaseRecoveryGuard.IsLoopback(CreateContext("https", "localhost", IPAddress.Parse("192.168.1.25"))));
        Assert.False(DatabaseRecoveryGuard.IsLoopback(CreateContext("https", "localhost", IPAddress.Parse("172.20.0.5"))));
    }

    [Fact]
    public void OriginGuardRequiresExactSchemeHostPortAndSingleOrigin()
    {
        var context = CreateContext("https", "localhost", IPAddress.Loopback, 5443);
        context.Request.Headers["Origin"] = "https://localhost:5443";
        Assert.True(DatabaseRecoveryGuard.HasExactOrigin(context));

        context.Request.Headers["Origin"] = "http://localhost:5443";
        Assert.False(DatabaseRecoveryGuard.HasExactOrigin(context));

        context.Request.Headers["Origin"] = "https://localhost";
        Assert.False(DatabaseRecoveryGuard.HasExactOrigin(context));

        context.Request.Headers["Origin"] = "https://evil.localhost:5443";
        Assert.False(DatabaseRecoveryGuard.HasExactOrigin(context));

        context.Request.Headers["Origin"] = new Microsoft.Extensions.Primitives.StringValues(new string[] { "https://localhost:5443", "https://localhost:5443" });
        Assert.False(DatabaseRecoveryGuard.HasExactOrigin(context));
    }

    [Fact]
    public async Task PreLoginBoundaryStripsOnlyIdentityCookiesAndSetsNoStore_OnAdminKeepsThem()
    {
        var services = new ServiceCollection()
            .AddLogging()
            .BuildServiceProvider();
        var app = new ApplicationBuilder(services);
        HttpContext? seen = null;
        app.UseDatabaseRecoveryPreAuthenticationBoundary();
        app.Run(context =>
        {
            seen = context;
            context.Response.StatusCode = 418;
            return Task.CompletedTask;
        });

        var preLoginContext = CreateContext("https", "localhost", IPAddress.Loopback);
        preLoginContext.Request.Path = DatabaseRecoveryEndpoints.BasePath + "/status";
        preLoginContext.Request.Headers["Cookie"] =
            "__Host-Faranou.Vendor.Auth=session; __Host-Faranou.Vendor.AntiForgery=csrf; __Host-Faranou.Vendor.TwoFactor=2fa";
        await app.Build()(preLoginContext);

        Assert.Equal("no-store", preLoginContext.Response.Headers.CacheControl);
        Assert.DoesNotContain("__Host-Faranou.Vendor.Auth", preLoginContext.Request.Headers.Cookie.ToString());
        Assert.DoesNotContain("__Host-Faranou.Vendor.TwoFactor", preLoginContext.Request.Headers.Cookie.ToString());
        Assert.Contains("__Host-Faranou.Vendor.AntiForgery=csrf", preLoginContext.Request.Headers.Cookie.ToString());
        Assert.NotNull(seen);

        var adminContext = CreateContext("https", "localhost", IPAddress.Loopback);
        adminContext.Request.Path = DatabaseRecoveryEndpoints.AdminStatusPath;
        adminContext.Request.Headers["Cookie"] = "__Host-Faranou.Vendor.Auth=session; __Host-Faranou.Vendor.AntiForgery=csrf";
        await app.Build()(adminContext);
        Assert.Contains("__Host-Faranou.Vendor.Auth=session", adminContext.Request.Headers.Cookie.ToString());
    }

    [Fact]
    public async Task ProtectedStore_RoundTripsEncryption_AtomicRollbackAndOwnerOnlyModes_NoJson()
    {
        var root = NewTempDirectory("dp-store");
        try
        {
            using var dpProviderFactory = BuildDataProtection();
            var protectorProvider = dpProviderFactory.GetRequiredService<IDataProtectionProvider>();
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [DatabaseRecoveryStore.StoreDirectoryConfigKey] = Path.Combine(root, "store")
                })
                .Build();
            var store = new DatabaseRecoveryStore(protectorProvider, configuration, webRootPath: null, contentRootPath: null);

            var runtimeCs = BuildConnectionString("localhost", "VendorRecoveryDb", "app_runtime", SecretCanary);
            await store.SaveRuntimeConnectionAsync(runtimeCs, migrationConnection: null, TestContext.Current.CancellationToken);

            var storeDir = Path.Combine(root, "store");
            var dataFile = Path.Combine(storeDir, DatabaseRecoveryStore.ProtectedFileName);
            Assert.True(File.Exists(dataFile));
            Assert.EndsWith(".dat", dataFile, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFiles(storeDir, "*.json", SearchOption.AllDirectories));
            Assert.False(File.Exists(dataFile + ".json"));

            var rawBytes = await File.ReadAllBytesAsync(dataFile);
            AssertBytesAbsent(rawBytes, Encoding.UTF8.GetBytes(SecretCanary));
            AssertBytesAbsent(rawBytes, Encoding.Unicode.GetBytes(SecretCanary));
            AssertBytesAbsent(rawBytes, Encoding.ASCII.GetBytes("Password"));

            if (!OperatingSystem.IsWindows())
            {
                var fileMode = File.GetUnixFileMode(dataFile);
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, fileMode);
                Assert.Equal(
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                    File.GetUnixFileMode(storeDir));
            }

            var loaded = await store.LoadAsync(TestContext.Current.CancellationToken);
            Assert.NotNull(loaded);
            Assert.Equal(runtimeCs, loaded!.RuntimeConnection);
            Assert.Null(loaded.MigrationConnection);

            // Save migration CS, then same-target runtime update keeps it; different-target runtime update drops it.
            var migrationCs = BuildConnectionString("localhost", "VendorRecoveryDb", "FaranouVendorMigrator", "Mig-Only-81923!x");
            await store.SaveMigrationConnectionAsync(migrationCs, TestContext.Current.CancellationToken);
            Assert.Equal(migrationCs, (await store.LoadAsync(TestContext.Current.CancellationToken))?.MigrationConnection);

            var updatedRuntime = runtimeCs + ";Application Name=updated";
            await store.SaveRuntimeConnectionAsync(updatedRuntime, migrationConnection: null, TestContext.Current.CancellationToken);
            var afterSameTarget = await store.LoadAsync(TestContext.Current.CancellationToken);
            Assert.Equal(updatedRuntime, afterSameTarget?.RuntimeConnection);
            Assert.Equal(migrationCs, afterSameTarget?.MigrationConnection);

            var otherServerRuntime = runtimeCs.Replace("localhost", "127.0.0.2", StringComparison.Ordinal);
            await store.SaveRuntimeConnectionAsync(otherServerRuntime, migrationConnection: null, TestContext.Current.CancellationToken);
            Assert.Null((await store.LoadAsync(TestContext.Current.CancellationToken))?.MigrationConnection);

            // Rollback when post-write verification fails (corrupt file before read-back).
            var priorBytes = await File.ReadAllBytesAsync(dataFile);
            store.AfterWriteBeforeVerifyForTests = async (targetPath, ct) =>
            {
                await File.WriteAllBytesAsync(targetPath, Encoding.UTF8.GetBytes("tampered-" + SecretCanary), ct);
            };
            await Assert.ThrowsAsync<DatabaseRecoveryStoreException>(() =>
                store.SaveRuntimeConnectionAsync(BuildConnectionString("localhost", "OtherDb", "other", "OtherSecret123!"),
                    null, TestContext.Current.CancellationToken));
            store.AfterWriteBeforeVerifyForTests = null;

            Assert.Equal(priorBytes, await File.ReadAllBytesAsync(dataFile));
            Assert.Equal(otherServerRuntime, (await store.LoadAsync(TestContext.Current.CancellationToken))?.RuntimeConnection);

            // Local .audit file is owner-only, non-json and secret-free.
            await store.AppendLocalAuditAsync(new LocalRecoveryAuditEntry(
                DateTimeOffset.UtcNow, "connection-save", "saved", "local-fallback", Guid.NewGuid().ToString("N"), "loopback"),
                TestContext.Current.CancellationToken);
            var auditPath = Path.Combine(storeDir, DatabaseRecoveryStore.LocalAuditFileName);
            Assert.True(File.Exists(auditPath));
            Assert.EndsWith(".audit", auditPath, StringComparison.Ordinal);
            var auditText = await File.ReadAllTextAsync(auditPath);
            Assert.DoesNotContain(SecretCanary, auditText, StringComparison.Ordinal);
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(auditPath));
            }

            // Deleting store directory cleans state and LoadAsync returns null afterwards (no crash).
            Directory.Delete(storeDir, recursive: true);
            Assert.Null(await store.LoadAsync(TestContext.Current.CancellationToken));
            Assert.True(Directory.Exists(storeDir)); // Load recreates an owner-only directory safely.
            Directory.Delete(root, recursive: true);
            Assert.False(Directory.Exists(root));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task ProtectedStore_RefusesWwwrootOrContentRootDirectory()
    {
        var root = NewTempDirectory("dp-wwwroot");
        try
        {
            using var dp = BuildDataProtection();
            var wwwroot = Path.Combine(root, "wwwroot");
            Directory.CreateDirectory(wwwroot);
            var store = new DatabaseRecoveryStore(
                dp.GetRequiredService<IDataProtectionProvider>(),
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [DatabaseRecoveryStore.StoreDirectoryConfigKey] = Path.Combine(wwwroot, "recovery")
                }).Build(),
                webRootPath: wwwroot,
                contentRootPath: root);

            await Assert.ThrowsAsync<DatabaseRecoveryStoreException>(() =>
                store.SaveRuntimeConnectionAsync(BuildConnectionString("localhost", "Db1", "u_test", "Abcd1234!xyz"), null, CancellationToken.None));

            // Content root ("project" directory) is also excluded even when outside wwwroot.
            var outsideWwwRoot = new DatabaseRecoveryStore(
                dp.GetRequiredService<IDataProtectionProvider>(),
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [DatabaseRecoveryStore.StoreDirectoryConfigKey] = Path.Combine(root, "app-recovery")
                }).Build(),
                webRootPath: wwwroot,
                contentRootPath: root);
            await Assert.ThrowsAsync<DatabaseRecoveryStoreException>(() =>
                outsideWwwRoot.SaveRuntimeConnectionAsync(BuildConnectionString("localhost", "Db1", "u_test", "Abcd1234!xyz"), null, CancellationToken.None));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task AuditCheckpointStartup_TamperThrowsFailClosed_SqlFailureDefers_NonSqlThrowsSanitized()
    {
        var prodEnvironment = new TestHostEnvironment(Environments.Production);
        var timeProvider = TimeProvider.System;

        // 1) Audit tampering MUST fail closed.
        var healthTamper = new VendorAuditCheckpointHealthState();
        var tamperService = new DatabaseRecoveryAuditCheckpointStartupService(
            prodEnvironment, healthTamper, timeProvider,
            _ => throw new VendorAuditChainIntegrityException("chain-fork-detected"),
            NullLogger<DatabaseRecoveryAuditCheckpointStartupService>.Instance);
        await Assert.ThrowsAsync<VendorAuditChainIntegrityException>(() => tamperService.StartAsync(CancellationToken.None));
        Assert.NotNull(healthTamper.Snapshot().LastFailureType);

        // 2) SQL Server down (SqlException with canary in .Message, wrapped in AggregateException) -> deferred, host stays up.
        var healthSql = new VendorAuditCheckpointHealthState();
        var sqlFailure = CreateSqlException(53, SecretCanary);
        var sqlService = new DatabaseRecoveryAuditCheckpointStartupService(
            prodEnvironment, healthSql, timeProvider,
            _ => throw new AggregateException("aggregate", new Exception("outer", sqlFailure)),
            NullLogger<DatabaseRecoveryAuditCheckpointStartupService>.Instance);
        await sqlService.StartAsync(CancellationToken.None);
        Assert.NotNull(healthSql.Snapshot().LastFailureType);
        Assert.Contains("Exception", healthSql.Snapshot().LastFailureType);

        // 3) Non-SQL unexpected failure -> fails closed with fixed sanitized message (never exception text).
        var healthOther = new VendorAuditCheckpointHealthState();
        var otherService = new DatabaseRecoveryAuditCheckpointStartupService(
            prodEnvironment, healthOther, timeProvider,
            _ => throw new InvalidOperationException(SecretCanary),
            NullLogger<DatabaseRecoveryAuditCheckpointStartupService>.Instance);
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => otherService.StartAsync(CancellationToken.None));
        Assert.Equal(DatabaseRecoveryAuditCheckpointStartupService.StartupFailureMessage, thrown.Message);
        Assert.DoesNotContain(SecretCanary, thrown.Message);

        // 4) Non-production hosts skip this startup check.
        var devService = new DatabaseRecoveryAuditCheckpointStartupService(
            new TestHostEnvironment(Environments.Development), new VendorAuditCheckpointHealthState(), timeProvider,
            _ => throw new InvalidOperationException("should not run"),
            NullLogger<DatabaseRecoveryAuditCheckpointStartupService>.Instance);
        await devService.StartAsync(CancellationToken.None);
    }

    [Fact]
    public async Task SchemaStartup_UnavailableAndMisconfiguredDoNotStopHost_AutoUpToDateRunsNormally()
    {
        var policy = new VendorSchemaStartupPolicy(2, TimeSpan.Zero, TimeSpan.Zero);
        Task DelayAsync(TimeSpan _, CancellationToken __) => Task.CompletedTask;

        var unavailableSchema = new FixedStatusSchemaService(new VendorSchemaStatus(VendorSchemaState.Unavailable, [], 0));
        var unavailableHost = new DatabaseRecoverySchemaStartupService(
            unavailableSchema, NullLogger<DatabaseRecoverySchemaStartupService>.Instance, policy, DelayAsync);
        await unavailableHost.RunAsync(CancellationToken.None);
        Assert.Equal(2, unavailableSchema.ReadCount);

        var misconfiguredSchema = new FixedStatusSchemaService(
            new VendorSchemaStatus(VendorSchemaState.Unavailable, [], 0) { Permanent = true });
        var misconfiguredHost = new DatabaseRecoverySchemaStartupService(
            misconfiguredSchema, NullLogger<DatabaseRecoverySchemaStartupService>.Instance, policy, DelayAsync);
        await misconfiguredHost.RunAsync(CancellationToken.None);
        Assert.Equal(1, misconfiguredSchema.ReadCount);

        var upToDateSchema = new FixedStatusSchemaService(new VendorSchemaStatus(VendorSchemaState.UpToDate, [], 12));
        var upToDateHost = new DatabaseRecoverySchemaStartupService(
            upToDateSchema, NullLogger<DatabaseRecoverySchemaStartupService>.Instance, policy, DelayAsync);
        await upToDateHost.RunAsync(CancellationToken.None);
        Assert.Equal(1, upToDateSchema.ReadCount);
    }

    [Fact]
    public async Task StartupConfiguration_LoadsSavedConnectionsOnlyWhenConfigKeysAreEmpty()
    {
        var root = NewTempDirectory("startup-cfg");
        try
        {
            var keyDir = Path.Combine(root, "keys");
            Directory.CreateDirectory(keyDir);
            var storeDir = Path.Combine(root, "store");
            var baseValues = new Dictionary<string, string?>
            {
                [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir,
                ["DataProtection:KeysDirectory"] = keyDir
            };

            // Build matching DataProtection keyring with app name Program.cs uses so ApplyAsync can decrypt.
            var dpServices = new ServiceCollection();
            dpServices.AddLogging();
            dpServices.AddDataProtection()
                .SetApplicationName("Faranou.Vendor.ControlPlane")
                .PersistKeysToFileSystem(new DirectoryInfo(keyDir));
            using var dpProvider = dpServices.BuildServiceProvider();

            var writeConfig = new ConfigurationBuilder().AddInMemoryCollection(baseValues).Build();
            var writerStore = new DatabaseRecoveryStore(dpProvider.GetRequiredService<IDataProtectionProvider>(), writeConfig);
            var savedRt = BuildConnectionString("localhost", "RecoveredVendorDb", "least_rt", SecretCanary);
            var savedMig = BuildConnectionString("localhost", "RecoveredVendorDb", "migrator_only", "MigPw-778899!a");
            await writerStore.SaveRuntimeConnectionAsync(savedRt, null, CancellationToken.None);
            await writerStore.SaveMigrationConnectionAsync(savedMig, CancellationToken.None);

            // Case 1: empty VendorDb in current config -> loads saved runtime and same-DB migration CS.
            var emptyValues = new Dictionary<string, string?>(baseValues) { ["ConnectionStrings:VendorDb"] = "" };
            var currentEmpty = new ConfigurationBuilder().AddInMemoryCollection(emptyValues).Build();
            var builderEmpty = new ConfigurationBuilder();
            await DatabaseRecoveryStartupConfiguration.ApplyAsync(builderEmpty, currentEmpty);
            var loaded = builderEmpty.Build();
            Assert.Equal(savedRt, loaded["ConnectionStrings:VendorDb"]);
            Assert.Equal(savedMig, loaded[VendorSchemaUpdateOptions.MigrationConnectionKey]);

            // Case 2: explicit operator VendorDb already set -> NEVER overridden by saved store.
            var explicitRt = BuildConnectionString("db-explicit.internal", "OperatorVendorDb", "op_user", "ExplicitPassw0rd!");
            var explicitValues = new Dictionary<string, string?>(baseValues) { ["ConnectionStrings:VendorDb"] = explicitRt };
            var currentExplicit = new ConfigurationBuilder().AddInMemoryCollection(explicitValues).Build();
            var builderExplicit = new ConfigurationBuilder();
            await DatabaseRecoveryStartupConfiguration.ApplyAsync(builderExplicit, currentExplicit);
            Assert.Equal(explicitRt, builderExplicit.Build()["ConnectionStrings:VendorDb"]);
            Assert.Null(builderExplicit.Build()[VendorSchemaUpdateOptions.MigrationConnectionKey]);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    private static HttpContext CreateContext(string scheme, string host, IPAddress remoteIp, int? port = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = scheme;
        var normalizedHost = host.Contains(':') && !host.StartsWith('[') ? "[" + host + "]" : host;
        context.Request.Host = port.HasValue
            ? new HostString(normalizedHost, port.Value)
            : new HostString(normalizedHost);
        context.Connection.RemoteIpAddress = remoteIp;
        context.Connection.LocalIpAddress = IPAddress.Loopback;
        context.Response.Body = new MemoryStream();
        return context;
    }

    internal static SqlException CreateSqlException(int number, string sensitiveMessage) =>
        CreateSqlExceptionWithManyErrors(number, null, sensitiveMessage);

    private static SqlException CreateSqlExceptionWithManyErrors(int primaryNumber, int? secondNumber, string sensitiveMessage)
    {
        const BindingFlags Internal = BindingFlags.NonPublic | BindingFlags.Instance;
        var errorConstructor = typeof(SqlError).GetConstructors(Internal)
            .Where(constructor =>
            {
                var parameters = constructor.GetParameters();
                return parameters.Length > 0 && parameters[0].ParameterType == typeof(int);
            })
            .OrderByDescending(constructor => constructor.GetParameters().Length)
            .First();
        var errors = (SqlErrorCollection)Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true)!;
        var addMethod = typeof(SqlErrorCollection).GetMethod("Add", Internal | BindingFlags.Public)!;

        void Add(int n)
        {
            var parameters = errorConstructor.GetParameters();
            var arguments = new object?[parameters.Length];
            for (var i = 0; i < parameters.Length; i++)
            {
                var parameterType = parameters[i].ParameterType;
                if (i == 0)
                {
                    arguments[i] = n;
                }
                else if (parameterType == typeof(string))
                {
                    arguments[i] = sensitiveMessage;
                }
                else if (parameterType == typeof(byte))
                {
                    arguments[i] = parameters[i].Name == "errorClass" ? (byte)14 : (byte)2;
                }
                else if (parameterType.IsValueType)
                {
                    arguments[i] = Activator.CreateInstance(parameterType);
                }
            }

            var error = errorConstructor.Invoke(arguments);
            addMethod.Invoke(errors, [error]);
        }

        Add(primaryNumber);
        if (secondNumber.HasValue)
        {
            Add(secondNumber.Value);
        }

        var createMethod = typeof(SqlException).GetMethod(
            "CreateException",
            BindingFlags.NonPublic | BindingFlags.Static,
            [typeof(SqlErrorCollection), typeof(string)])!;
        var createParameters = createMethod.GetParameters();
        var createArguments = new object?[createParameters.Length];
        for (var i = 0; i < createParameters.Length; i++)
        {
            if (i == 0)
            {
                createArguments[i] = errors;
            }
            else if (createParameters[i].ParameterType == typeof(string))
            {
                createArguments[i] = "16.0.0";
            }
            else if (createParameters[i].ParameterType.IsValueType)
            {
                createArguments[i] = Activator.CreateInstance(createParameters[i].ParameterType);
            }
        }

        return (SqlException)createMethod.Invoke(null, createArguments)!;
    }

    private static ServiceProvider BuildDataProtection()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection().SetApplicationName("Faranou.Vendor.DatabaseRecovery.UnitTests");
        return services.BuildServiceProvider();
    }

    private static void AssertBytesAbsent(byte[] haystack, byte[] needle)
    {
        Assert.NotEmpty(needle);
        for (var i = 0; i <= haystack.Length - needle.Length; i++)
        {
            var match = true;
            for (var j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j])
                {
                    match = false;
                    break;
                }
            }

            Assert.False(match);
        }
    }

    private static string BuildConnectionString(string server, string database, string user, string password, string? extra = null)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = server,
            InitialCatalog = database,
            UserID = user,
            Password = password,
            TrustServerCertificate = true
        };
        return string.IsNullOrEmpty(extra) ? builder.ConnectionString : builder.ConnectionString + ";" + extra.TrimStart(';');
    }

    private static string NewTempDirectory(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), $"faranou-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup on Windows when file handles are closing.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Vendor.Host.Tests";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static readonly IServiceScopeFactory SharedScopeFactory =
        new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();

    private sealed class FixedStatusSchemaService(VendorSchemaStatus status) : VendorSchemaService(
        SharedScopeFactory,
        new ConfigurationBuilder().Build(),
        new VendorSchemaUpdateOptions(VendorSchemaUpdateMode.Auto),
        TimeProvider.System,
        NullLogger<VendorSchemaService>.Instance)
    {
        public int ReadCount { get; private set; }

        protected internal override Task<VendorSchemaStatus> ReadStatusAsync(CancellationToken cancellationToken)
        {
            ReadCount++;
            return Task.FromResult(status);
        }
    }
}
