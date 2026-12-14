using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Provisioning;
using Infrastructure.VendorCommands;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// Live SQL Server verification of the Vendor operational command consumer (D-131/D-134): the
/// application lock serializes concurrent deliveries so a command is recorded exactly once, the
/// unique indexes of the inbox back the same invariant, and a refusal leaves the database
/// untouched. Each test uses its own uniquely named disposable database.
/// </summary>
public sealed class VendorOperationalCommandSqlServerTests
{
    private const string VendorKeyId = "vendor-command-sql-key";
    private const string InstallationId = "installation-command-sql";
    private const string CustomerReference = "customer-command-sql";

    [Fact]
    public async Task IdenticalDeliveriesThatOverlapRecordTheCommandExactlyOnce()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithHarnessAsync(async harness =>
        {
            var envelope = harness.Envelope(sequence: 1);

            // The test itself holds the consumer's application lock, so the deliveries started
            // below provably queue on it instead of merely happening to run one after the other.
            Task<CustomerVendorCommandResult> first;
            Task<CustomerVendorCommandResult> second;
            await using (var held = await harness.HoldApplicationLockAsync())
            {
                first = Task.Run(() => harness.ConsumeAsync(envelope), CancellationToken.None);
                second = Task.Run(() => harness.ConsumeAsync(envelope), CancellationToken.None);
                await WaitForApplicationLockWaitersAsync(harness, expectedWaiters: 2);
            }

            // Releasing the lock finished the held transaction; both deliveries now run in some
            // serialization order of the consumer's own lock.
            var results = await Task.WhenAll(first, second);

            Assert.All(results, result => Assert.True(result.Success, result.ErrorCode));
            Assert.Single(results, result => !result.Replayed);

            await using var database = harness.CreateContext();
            Assert.Equal(1, await database.VendorOperationalCommandInbox.AsNoTracking()
                .CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(1, await database.SecurityAuditEvents.AsNoTracking()
                .CountAsync(item => item.EntityType == "VendorOperationalCommand", TestContext.Current.CancellationToken));
        });
    }

    [Fact]
    public async Task DeliveriesOfTwoSequencesThatOverlapCannotOvertakeEachOther()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithHarnessAsync(async harness =>
        {
            // Sequence 2 is delivered while sequence 1 may not be recorded yet, and both are held
            // behind the same test-held lock, so they overlap for certain. Whichever order the
            // consumer's lock grants, the stored rows form a strictly increasing prefix: either both
            // sequences are recorded in order, or the higher one is refused as out of order.
            Task<CustomerVendorCommandResult> lower;
            Task<CustomerVendorCommandResult> higher;
            await using (var held = await harness.HoldApplicationLockAsync())
            {
                lower = Task.Run(() => harness.ConsumeAsync(harness.Envelope(sequence: 1)), CancellationToken.None);
                higher = Task.Run(() => harness.ConsumeAsync(harness.Envelope(sequence: 2)), CancellationToken.None);
                await WaitForApplicationLockWaitersAsync(harness, expectedWaiters: 2);
            }

            var results = await Task.WhenAll(lower, higher);

            await using var database = harness.CreateContext();
            var stored = await database.VendorOperationalCommandInbox.AsNoTracking()
                .OrderBy(item => item.Sequence)
                .Select(item => item.Sequence)
                .ToListAsync(TestContext.Current.CancellationToken);

            Assert.NotEmpty(stored);
            Assert.Equal(stored.Distinct().Count(), stored.Count);
            Assert.Contains(2, stored);
            if (stored.Count == 1)
            {
                // Sequence 2 won the lock: sequence 1 must have been refused, never recorded later.
                Assert.Equal(VendorCommandCodes.SequenceInvalid,
                    results.Where(result => !result.Success).Select(result => result.ErrorCode).Single());
            }
            else
            {
                Assert.Equal(new[] { 1, 2 }, stored);
            }

            // Every recorded command has exactly one audit row; every refusal has none.
            Assert.Equal(
                results.Count(result => result.Success),
                await database.SecurityAuditEvents.AsNoTracking()
                    .CountAsync(item => item.EntityType == "VendorOperationalCommand",
                        TestContext.Current.CancellationToken));
        });
    }

    /// <summary>
    /// Waits, with a bounded timeout, until the expected number of delivery sessions are observably
    /// WAITING on the consumer's application lock. A delivery that merely has not finished does not
    /// prove it reached <c>sp_getapplock</c>; reading <c>sys.dm_tran_locks</c> for WAIT requests on the
    /// APPLICATION resource of this isolated database proves both deliveries really queued on the held
    /// lock before the test releases it. The consumer's own lock timeout is 15s, so the bound is lower.
    /// </summary>
    private static async Task WaitForApplicationLockWaitersAsync(Harness harness, int expectedWaiters)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        var waiters = 0;
        while (DateTime.UtcNow < deadline)
        {
            await using (var probe = harness.CreateContext())
            {
                waiters = await probe.Database.SqlQueryRaw<int>(
                    "SELECT COUNT(*) AS [Value] FROM sys.dm_tran_locks " +
                    "WHERE resource_type = 'APPLICATION' AND request_status = 'WAIT' " +
                    "AND resource_database_id = DB_ID()")
                    .SingleAsync(TestContext.Current.CancellationToken);
            }

            if (waiters >= expectedWaiters)
                return;

            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.True(waiters >= expectedWaiters,
            $"Expected {expectedWaiters} deliveries waiting on the application lock; observed {waiters}.");
    }

    [Fact]
    public async Task ARefusedCommandWritesNothingAndCanBeFollowedByAValidOne()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithHarnessAsync(async harness =>
        {
            var expired = await harness.ConsumeAsync(harness.Envelope(sequence: 1, expiresIn: TimeSpan.FromMinutes(-1)));
            Assert.False(expired.Success);
            Assert.Equal(VendorCommandCodes.Expired, expired.ErrorCode);

            await using (var afterRefusal = harness.CreateContext())
            {
                Assert.Equal(0, await afterRefusal.VendorOperationalCommandInbox.AsNoTracking()
                    .CountAsync(TestContext.Current.CancellationToken));
            }

            var accepted = await harness.ConsumeAsync(harness.Envelope(sequence: 1));
            Assert.True(accepted.Success, accepted.ErrorCode);
        });
    }

    [Fact]
    public async Task ACompanyScopeProvisionedForAnotherInstallationIsRefusedOnSqlServer()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithHarnessAsync(async harness =>
        {
            const string companyReference = "company-sql-ref-0001";
            await using (var seed = harness.CreateContext())
            {
                var tenant = await seed.Tenants.SingleAsync(
                    item => item.CustomerReference == CustomerReference, TestContext.Current.CancellationToken);
                var company = new Domain.Company { Name = "شرکت نصب دیگر", TenantId = tenant.Id, IsActive = true };
                seed.Companies.Add(company);
                seed.CompanySetupRecords.Add(new Domain.CompanySetupRecord
                {
                    CompanyId = company.Id,
                    CompanyReference = companyReference,
                    // The same company reference, but provisioned for an installation whose identifier
                    // differs only by case. A case-insensitive database collation returns this row as a
                    // candidate; the consumer's ordinal installation comparison must still refuse it.
                    InstallationId = InstallationId.ToUpperInvariant(),
                    CreatedAtUtc = DateTime.UtcNow,
                });
                await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            var result = await harness.ConsumeAsync(harness.Envelope(sequence: 1, companyReference: companyReference));

            Assert.False(result.Success);
            Assert.Equal(VendorCommandCodes.BindingMismatch, result.ErrorCode);
            await using var database = harness.CreateContext();
            Assert.Equal(0, await database.VendorOperationalCommandInbox.AsNoTracking()
                .CountAsync(TestContext.Current.CancellationToken));
        });
    }

    [Fact]
    public async Task ALockTimeoutOnTheExpiredReplayLookupIsRetryableAndTheRetryIsStillReplayed()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithHarnessAsync(async harness =>
        {
            var envelope = harness.Envelope(sequence: 1, expiresIn: TimeSpan.FromMinutes(5));
            var accepted = await harness.ConsumeAsync(envelope);
            Assert.True(accepted.Success, accepted.ErrorCode);
            var afterExpiry = new FixedTimeProvider(DateTimeOffset.UtcNow.AddMinutes(10));

            // TRUNCATE holds a schema-modification lock, which blocks the lookup even under
            // row versioning; the transaction is rolled back, so the accepted row survives.
            await using (await harness.HoldTableLockAsync("TRUNCATE TABLE [VendorOperationalCommandInbox];"))
            {
                var blocked = await harness.ConsumeAsync(envelope, afterExpiry, lockTimeoutMilliseconds: 250);

                Assert.False(blocked.Success);
                Assert.Equal(VendorCommandCodes.ConsumerBusy, blocked.ErrorCode);
            }

            var retry = await harness.ConsumeAsync(envelope, afterExpiry);
            Assert.True(retry.Success, retry.ErrorCode);
            Assert.True(retry.Replayed);
        });
    }

    [Fact]
    public async Task ALockTimeoutWhileSavingIsRetryableAndWritesNothing()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithHarnessAsync(async harness =>
        {
            var envelope = harness.Envelope(sequence: 1);

            await using (await harness.HoldTableLockAsync(
                "SELECT TOP (0) 1 FROM [SecurityAuditEvents] WITH (TABLOCKX, HOLDLOCK);"))
            {
                var blocked = await harness.ConsumeAsync(envelope, lockTimeoutMilliseconds: 250);

                Assert.False(blocked.Success);
                Assert.Equal(VendorCommandCodes.ConsumerBusy, blocked.ErrorCode);
            }

            await using (var database = harness.CreateContext())
            {
                Assert.Equal(0, await database.VendorOperationalCommandInbox.AsNoTracking()
                    .CountAsync(TestContext.Current.CancellationToken));
            }

            var retry = await harness.ConsumeAsync(envelope);
            Assert.True(retry.Success, retry.ErrorCode);
            Assert.False(retry.Replayed);
        });
    }

    [Fact]
    public async Task NoncesThatDifferOnlyByCaseAreDistinctAndTheExactNonceCannotBeReused()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithHarnessAsync(async harness =>
        {
            const string nonce = "case-sensitive-nonce-abcdefghijklmnop";
            var first = await harness.ConsumeAsync(harness.Envelope(sequence: 1, nonce: nonce));
            Assert.True(first.Success, first.ErrorCode);

            // Only the binary collation lets the unique (InstallationId, Nonce) index agree with the
            // consumer's ordinal comparison; a case-insensitive column would fail this insert.
            var otherCase = await harness.ConsumeAsync(harness.Envelope(sequence: 2, nonce: nonce.ToUpperInvariant()));
            Assert.True(otherCase.Success, otherCase.ErrorCode);

            var reused = await harness.ConsumeAsync(harness.Envelope(sequence: 3, nonce: nonce));
            Assert.False(reused.Success);
            Assert.Equal(VendorCommandCodes.ReplayDetected, reused.ErrorCode);
        });
    }

    [Fact]
    public async Task ACancelledDeliveryWritesNothingAndTheRetryIsRecordedOnceThenReplayed()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithHarnessAsync(async harness =>
        {
            var envelope = harness.Envelope(sequence: 1);
            using var cancellation = new CancellationTokenSource();

            await using (await harness.HoldApplicationLockAsync())
            {
                var delivery = Task.Run(
                    () => harness.ConsumeAsync(envelope, cancellationToken: cancellation.Token), CancellationToken.None);
                await WaitForApplicationLockWaitersAsync(harness, expectedWaiters: 1);
                await cancellation.CancelAsync();

                // SqlClient reports a cancelled running command either as a cancellation or as its
                // own exception; neither may be turned into a result.
                var failure = await Assert.ThrowsAnyAsync<Exception>(() => delivery);
                Assert.True(failure is OperationCanceledException or SqlException, failure.ToString());
            }

            await using (var database = harness.CreateContext())
            {
                Assert.Equal(0, await database.VendorOperationalCommandInbox.AsNoTracking()
                    .CountAsync(TestContext.Current.CancellationToken));
            }

            var retry = await harness.ConsumeAsync(envelope);
            Assert.True(retry.Success, retry.ErrorCode);
            Assert.False(retry.Replayed);

            var replay = await harness.ConsumeAsync(envelope);
            Assert.True(replay.Success, replay.ErrorCode);
            Assert.True(replay.Replayed);

            await using var after = harness.CreateContext();
            var stored = await after.VendorOperationalCommandInbox.AsNoTracking()
                .SingleAsync(TestContext.Current.CancellationToken);
            // Stage 1 records only: neither the delivery nor its replay executes the command.
            Assert.Equal("Validated", stored.State);
            Assert.Null(stored.AppliedAtUtc);
            var audit = await after.SecurityAuditEvents.AsNoTracking()
                .SingleAsync(item => item.EntityType == "VendorOperationalCommand",
                    TestContext.Current.CancellationToken);
            Assert.Equal("VendorCommandRecorded", audit.EventType);
        });
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static bool SqlServerAvailable()
    {
        if (IntegrationDatabase.UsesSqlServer)
            return true;
        if (Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
            throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");
        return false;
    }

    private static async Task WithHarnessAsync(Func<Harness, Task> test)
    {
        var name = "FaranouTests_VendorCommand_" + Guid.NewGuid().ToString("N")[..12];
        using var harness = new Harness(name);
        try
        {
            await using (var setup = harness.CreateContext())
            {
                await setup.Database.MigrateAsync(TestContext.Current.CancellationToken);
            }

            await harness.SeedAsync();
            await test(harness);
        }
        finally
        {
            await using var cleanup = harness.CreateContext();
            await cleanup.Database.EnsureDeletedAsync();
        }
    }

    private sealed class Harness : IDisposable
    {
        private readonly ECDsa _vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly IConfiguration _configuration;

        public Harness(string databaseName)
        {
            DatabaseName = databaseName;
            Settings = new CustomerProvisioningSettings
            {
                CustomerReference = CustomerReference,
                InstallationId = InstallationId,
                CustomerBoundaryId = Guid.NewGuid(),
            };
            _configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [ConfigurationCustomerVendorCommandTrustStore.SectionPath + ":" + VendorKeyId] =
                        Convert.ToBase64String(_vendorKey.ExportSubjectPublicKeyInfo()),
                })
                .Build();
        }

        public string DatabaseName { get; }

        public CustomerProvisioningSettings Settings { get; }

        public string ConnectionString => new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString)
        {
            InitialCatalog = DatabaseName,
        }.ConnectionString;

        public Data.DatabaseContext CreateContext() =>
            new(new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseSqlServer(ConnectionString,
                    sql => sql.MigrationsAssembly(typeof(Data.DatabaseContext).Assembly.FullName))
                .Options);

        public async Task SeedAsync()
        {
            await using var database = CreateContext();
            database.InstallationIdentities.Add(new InstallationIdentity
            {
                InstallationId = InstallationId,
                KeyId = "identity-command-sql",
                KeyVersion = 1,
                ProviderName = "Microsoft Platform Crypto Provider",
                AssuranceLevel = InstallationIdentity.AssuranceHardwareTpm,
                OsInstallationMarkerDigest = new string('a', 64),
                PublicKeyFingerprint = new string('b', 64),
                PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(new byte[] { 1, 2, 3 }),
                State = InstallationIdentity.StateCurrent,
            });
            database.Tenants.Add(new Tenant
            {
                Name = "مشتری فرمان SQL",
                CustomerReference = CustomerReference,
                IsActive = true,
            });
            await database.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        /// <summary>
        /// Every delivery uses its own context and consumer, exactly like two concurrent HTTP
        /// requests: a DbContext is never shared across the racing calls.
        /// </summary>
        public async Task<CustomerVendorCommandResult> ConsumeAsync(
            VendorOperationalCommandEnvelope envelope,
            TimeProvider? timeProvider = null,
            int? lockTimeoutMilliseconds = null,
            CancellationToken cancellationToken = default)
        {
            await using var database = CreateContext();
            if (lockTimeoutMilliseconds is { } timeout)
            {
                // SET LOCK_TIMEOUT belongs to the session, so the connection stays open until the
                // context is disposed. A blocked statement then fails with SQL error 1222.
                await database.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
                await database.Database.ExecuteSqlRawAsync(
                    "SET LOCK_TIMEOUT " + timeout.ToString(System.Globalization.CultureInfo.InvariantCulture) + ";",
                    TestContext.Current.CancellationToken);
            }

            var clock = timeProvider ?? TimeProvider.System;
            var consumer = new VendorOperationalCommandConsumer(
                database,
                new CustomerVendorCommandVerifier(
                    new ConfigurationCustomerVendorCommandTrustStore(_configuration),
                    Options.Create(Settings),
                    clock),
                Options.Create(new VendorOperationalCommandConsumerOptions { Enabled = true }),
                clock,
                NullLogger<VendorOperationalCommandConsumer>.Instance);
            return await consumer.ConsumeAsync(envelope, cancellationToken);
        }

        /// <summary>
        /// Runs a locking statement in a separate transaction and keeps it open. Disposing the
        /// returned handle rolls the transaction back and releases the lock.
        /// </summary>
        public async Task<HeldLock> HoldTableLockAsync(string lockingStatement)
        {
            var database = CreateContext();
            try
            {
                var transaction = await database.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
                try
                {
                    await database.Database.ExecuteSqlRawAsync(lockingStatement, TestContext.Current.CancellationToken);
                    return new HeldLock(database, transaction);
                }
                catch
                {
                    await transaction.DisposeAsync();
                    throw;
                }
            }
            catch
            {
                await database.DisposeAsync();
                throw;
            }
        }

        /// <summary>
        /// Opens a transaction that owns the consumer's application lock, so a delivery started
        /// while it is held is provably queued on that lock. Disposing the returned handle rolls
        /// the transaction back and releases the lock.
        /// </summary>
        public async Task<HeldLock> HoldApplicationLockAsync()
        {
            // The handle outlives this call on purpose; the test disposes it from the same test
            // thread, so no context is shared with the deliveries running on the thread pool.
            var database = CreateContext();
            try
            {
                var transaction = await database.Database.BeginTransactionAsync(
                    System.Data.IsolationLevel.Serializable, TestContext.Current.CancellationToken);
                try
                {
                    var result = new SqlParameter("@result", System.Data.SqlDbType.Int)
                    {
                        Direction = System.Data.ParameterDirection.Output,
                    };
                    await database.Database.ExecuteSqlRawAsync(
                        "EXEC @result = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', " +
                        "@LockOwner = 'Transaction', @LockTimeout = 0;",
                        new object[]
                        {
                            result,
                            new SqlParameter("@resource", "faranou:licensing:vendor-command"),
                        },
                        TestContext.Current.CancellationToken);
                    // The acquiring EXEC itself can block, so a completed call always carries the code.
                    Assert.True(result.Value is int, "sp_getapplock did not report a result.");
                    Assert.Equal(0, (int)result.Value!);
                    // Ownership transfers to the handle only on success; any failure above disposes both.
                    return new HeldLock(database, transaction);
                }
                catch
                {
                    await transaction.DisposeAsync();
                    throw;
                }
            }
            catch
            {
                await database.DisposeAsync();
                throw;
            }
        }

        public VendorOperationalCommandEnvelope Envelope(
            int sequence, TimeSpan? expiresIn = null, string? companyReference = null, string? nonce = null)
        {
            var now = DateTimeOffset.UtcNow;
            var payload = new VendorOperationalCommandPayload(
                VendorOperationalCommandValidator.CurrentSchemaVersion,
                Guid.NewGuid().ToString("D"),
                sequence,
                CustomerReference,
                InstallationId,
                "lock",
                "payment_overdue",
                "sql server test",
                null,
                now.AddMinutes(-1),
                now.Add(expiresIn ?? TimeSpan.FromHours(2)),
                nonce ?? Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
                CompanyReference: companyReference);
            var payloadJson = VendorOperationalCommandValidator.Serialize(payload);
            return new VendorOperationalCommandEnvelope(
                VendorOperationalCommandValidator.CurrentFormatVersion,
                VendorKeyId,
                LicenseAlgorithms.EcdsaP256Sha256,
                payloadJson,
                Convert.ToBase64String(_vendorKey.SignData(
                    Encoding.UTF8.GetBytes(payloadJson),
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
        }

        public void Dispose()
        {
            _vendorKey.Dispose();
        }

        public sealed class HeldLock : IAsyncDisposable
        {
            private readonly Data.DatabaseContext _database;
            private readonly Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction _transaction;

            public HeldLock(
                Data.DatabaseContext database,
                Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction)
            {
                _database = database;
                _transaction = transaction;
            }

            public async ValueTask DisposeAsync()
            {
                // Rollback ends the transaction, which is what releases the transaction-owned lock.
                // Nested finally blocks keep transaction and context disposal running even when the
                // rollback or an earlier disposal step throws.
                try
                {
                    await _transaction.RollbackAsync(TestContext.Current.CancellationToken);
                }
                finally
                {
                    try
                    {
                        await _transaction.DisposeAsync();
                    }
                    finally
                    {
                        await _database.DisposeAsync();
                    }
                }
            }
        }
    }
}
