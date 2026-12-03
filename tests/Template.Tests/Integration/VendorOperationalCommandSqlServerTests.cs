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
/// application lock serializes concurrent deliveries so a command is applied exactly once, the
/// unique indexes of the inbox back the same invariant, and a refusal leaves the database
/// untouched. Each test uses its own uniquely named disposable database.
/// </summary>
public sealed class VendorOperationalCommandSqlServerTests
{
    private const string VendorKeyId = "vendor-command-sql-key";
    private const string InstallationId = "installation-command-sql";
    private const string CustomerReference = "customer-command-sql";

    [Fact]
    public async Task ConcurrentIdenticalDeliveriesApplyTheCommandExactlyOnce()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithHarnessAsync(async harness =>
        {
            var envelope = harness.Envelope(sequence: 1);

            var first = Task.Run(() => harness.ConsumeAsync(envelope), CancellationToken.None);
            var second = Task.Run(() => harness.ConsumeAsync(envelope), CancellationToken.None);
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
    public async Task ConcurrentDeliveriesOfDifferentSequencesKeepATotalOrder()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        await WithHarnessAsync(async harness =>
        {
            // Sequence 2 is delivered while sequence 1 may not be applied yet. Whichever order the
            // application lock grants, the rows that exist form a strictly increasing prefix: the
            // lower sequence is either applied before the higher one or refused as out of order.
            var tasks = new[]
            {
                Task.Run(() => harness.ConsumeAsync(harness.Envelope(sequence: 1)), CancellationToken.None),
                Task.Run(() => harness.ConsumeAsync(harness.Envelope(sequence: 2)), CancellationToken.None),
            };
            var results = await Task.WhenAll(tasks);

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
                // Sequence 2 won the lock: sequence 1 must have been refused, never applied later.
                Assert.Equal(VendorCommandCodes.SequenceInvalid,
                    results.Where(result => !result.Success).Select(result => result.ErrorCode).Single());
            }
            else
            {
                Assert.Equal(new[] { 1, 2 }, stored);
            }

            // Every applied command has exactly one audit row; every refusal has none.
            Assert.Equal(
                results.Count(result => result.Success),
                await database.SecurityAuditEvents.AsNoTracking()
                    .CountAsync(item => item.EntityType == "VendorOperationalCommand",
                        TestContext.Current.CancellationToken));
        });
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

            var applied = await harness.ConsumeAsync(harness.Envelope(sequence: 1));
            Assert.True(applied.Success, applied.ErrorCode);
        });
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
        public async Task<CustomerVendorCommandResult> ConsumeAsync(VendorOperationalCommandEnvelope envelope)
        {
            await using var database = CreateContext();
            var consumer = new VendorOperationalCommandConsumer(
                database,
                new CustomerVendorCommandVerifier(
                    new ConfigurationCustomerVendorCommandTrustStore(_configuration),
                    Options.Create(Settings),
                    TimeProvider.System),
                Options.Create(new VendorOperationalCommandConsumerOptions { Enabled = true }),
                TimeProvider.System,
                NullLogger<VendorOperationalCommandConsumer>.Instance);
            return await consumer.ConsumeAsync(envelope, CancellationToken.None);
        }

        public VendorOperationalCommandEnvelope Envelope(int sequence, TimeSpan? expiresIn = null)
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
                Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"));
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
    }
}
