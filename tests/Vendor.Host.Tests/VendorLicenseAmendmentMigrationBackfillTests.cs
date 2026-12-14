using Faranou.Vendor.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Migration regression tests for <c>20261128161909_VendorLicenseAmendmentDeliveryAcknowledgement</c>
/// (review findings A1/A2), executed against a disposable real SQL Server database so the migration
/// runs exactly as it would in production:
/// <list type="bullet">
/// <item>Up on a database with legacy data: an amendment issued before the upgrade has no
/// <c>IssuedSequence</c>. The backfill restores the request-to-envelope relationship only from
/// provable recorded data (per-license amendment-envelope order plus the issuance timestamps that
/// were written from the same TimeProvider value inside the issuance transaction). Anything
/// ambiguous stays NULL and keeps answering <c>amendment_envelope_missing</c> (fail-closed).</item>
/// <item>Down: refuses (THROW, database untouched) when signed customer acknowledgement evidence
/// exists — an applied amendment is never faked back to an earlier state — and downgrades
/// evidence-free Delivered rows to Issued so the restored schema stays satisfiable.</item>
/// </list>
/// </summary>
public sealed class VendorLicenseAmendmentMigrationBackfillTests
{
    private const string PredecessorMigration = "20261120135809_VendorLicenseAmendmentRequests";

    [Fact]
    public async Task Up_MigratesLegacyDatabaseAndBackfillsOnlyProvableIssuedSequences()
    {
        await using var fixture = await MigrationFixture.OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;

        // Legacy shape: every license carries its initial-issuance envelope (Sequence 1), amendment
        // envelopes (Sequence >= 2) and pre-upgrade amendment requests without IssuedSequence.
        var single = new LegacyScenario("SINGLE", "ISSUE-SINGLE");
        single.Envelopes.Add((2, T(0)));
        single.Requests.Add((new Guid("10000000-0000-0000-0000-000000000001"), T(0), "Issued"));
        single.Requests.Add((new Guid("10000000-0000-0000-0000-000000000002"), T(1), "Rejected"));
        var ordered = new LegacyScenario("ORDERED", "ISSUE-ORDERED");
        ordered.Envelopes.Add((2, T(0)));
        ordered.Envelopes.Add((3, T(5)));
        ordered.Requests.Add((new Guid("20000000-0000-0000-0000-000000000001"), T(0), "Issued"));
        ordered.Requests.Add((new Guid("20000000-0000-0000-0000-000000000002"), T(5), "Issued"));
        var skewed = new LegacyScenario("SKEWED", "ISSUE-SKEWED");
        skewed.Envelopes.Add((2, T(0)));
        skewed.Envelopes.Add((3, T(1)));
        skewed.Requests.Add((new Guid("30000000-0000-0000-0000-000000000001"), T(0), "Issued"));
        skewed.Requests.Add((new Guid("30000000-0000-0000-0000-000000000002"), T(480), "Issued"));
        var mismatched = new LegacyScenario("MISMATCH", "ISSUE-MISMATCH");
        mismatched.Envelopes.Add((2, T(0)));
        mismatched.Envelopes.Add((3, T(5)));
        mismatched.Requests.Add((new Guid("40000000-0000-0000-0000-000000000001"), T(0), "Issued"));
        // Timestamp tie: two requests issued at the same recorded instant. The Id tie-break could
        // pair them with the wrong envelopes while every DATEDIFF check still passes, so the
        // whole license must stay un-backfilled (fail-closed).
        var tied = new LegacyScenario("TIED", "ISSUE-TIED");
        tied.Envelopes.Add((2, T(0)));
        tied.Envelopes.Add((3, T(0)));
        tied.Requests.Add((new Guid("45000000-0000-0000-0000-000000000001"), T(0), "Issued"));
        tied.Requests.Add((new Guid("45000000-0000-0000-0000-000000000002"), T(0), "Issued"));

        await fixture.MigrateToPredecessorAsync(ct);
        foreach (var scenario in new[] { single, ordered, skewed, mismatched, tied })
            await fixture.SeedLegacyScenarioAsync(scenario, ct);

        // Applies 20261128161909_VendorLicenseAmendmentDeliveryAcknowledgement (incl. the backfill).
        await fixture.MigrateToLatestAsync(ct);

        Assert.Equal(2, await fixture.IssuedSequenceAsync(single.Requests[0].RequestId, ct));
        Assert.Null(await fixture.IssuedSequenceAsync(single.Requests[1].RequestId, ct));
        // Provable order match: two envelopes, two Issued requests, exact issuance-time pairing.
        Assert.Equal(2, await fixture.IssuedSequenceAsync(ordered.Requests[0].RequestId, ct));
        Assert.Equal(3, await fixture.IssuedSequenceAsync(ordered.Requests[1].RequestId, ct));
        // Fail-closed: the second pair contradicts the recorded issuance time → license untouched.
        Assert.Null(await fixture.IssuedSequenceAsync(skewed.Requests[0].RequestId, ct));
        Assert.Null(await fixture.IssuedSequenceAsync(skewed.Requests[1].RequestId, ct));
        // Fail-closed: envelope/request count mismatch → nothing is guessed.
        Assert.Null(await fixture.IssuedSequenceAsync(mismatched.Requests[0].RequestId, ct));
        // Fail-closed: a timestamp tie makes the order pairing unprovable → license untouched.
        Assert.Null(await fixture.IssuedSequenceAsync(tied.Requests[0].RequestId, ct));
        Assert.Null(await fixture.IssuedSequenceAsync(tied.Requests[1].RequestId, ct));
    }

    [Fact]
    public async Task Down_RefusesToDestroySignedAcknowledgementEvidence()
    {
        await using var fixture = await MigrationFixture.OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;

        var applied = new LegacyScenario("APPLIED", "ISSUE-ACK-EVIDENCE");
        applied.Requests.Add((new Guid("50000000-0000-0000-0000-000000000001"), T(0), "Issued"));
        await fixture.MigrateToLatestAsync(ct);
        await fixture.SeedLegacyScenarioAsync(applied, ct);
        await fixture.ExecuteAsync(
            "UPDATE VendorLicenseAmendmentRequests SET Status = N'Applied', IssuedSequence = 2, " +
            "AcknowledgementSha256 = '" + new string('a', 64) + "', AcknowledgementResult = N'Applied', " +
            "AcknowledgementKeyId = N'customer-ack-key', AcknowledgedAtUtc = SYSUTCDATETIME() " +
            "WHERE Id = '" + applied.Requests[0].RequestId + "'", ct);

        // The downgrade must fail closed: signed customer evidence is irreversible.
        var exception = await Assert.ThrowsAnyAsync<Exception>(
            () => fixture.MigrateToPredecessorAsync(ct));
        var sqlException = FindSqlException(exception);
        Assert.NotNull(sqlException);
        Assert.Equal(51000, sqlException!.Number);

        // Nothing was changed: the evidence columns and the row state are untouched.
        Assert.Equal(1, await fixture.ColumnCountAsync("IssuedSequence", ct));
        Assert.Equal("Applied", await fixture.ScalarAsync<string>(
            "SELECT Status FROM VendorLicenseAmendmentRequests WHERE Id = '" +
            applied.Requests[0].RequestId + "'", ct));
    }

    [Fact]
    public async Task Down_DowngradesEvidenceFreeDeliveredRowsToIssuedAndDropsDeliveryColumns()
    {
        await using var fixture = await MigrationFixture.OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;

        var delivered = new LegacyScenario("DELIVERED", "ISSUE-DOWNGRADE");
        delivered.Requests.Add((new Guid("60000000-0000-0000-0000-000000000001"), T(0), "Issued"));
        delivered.Requests.Add((new Guid("60000000-0000-0000-0000-000000000002"), T(1), "Issued"));
        delivered.Envelopes.Add((2, T(0)));
        await fixture.MigrateToLatestAsync(ct);
        await fixture.SeedLegacyScenarioAsync(delivered, ct);
        await fixture.ExecuteAsync(
            "UPDATE VendorLicenseAmendmentRequests SET Status = N'Delivered', IssuedSequence = 2, " +
            "DeliveredNonce = '" + new string('b', 64) + "', DeliveredPayloadSha256 = '" + new string('c', 64) + "', " +
            "DeliveredAtUtc = SYSUTCDATETIME() WHERE Id = '" + delivered.Requests[0].RequestId + "'", ct);

        // No signed acknowledgement evidence exists: the downgrade is safe and completes.
        await fixture.MigrateToPredecessorAsync(ct);

        Assert.Equal(0, await fixture.ColumnCountAsync("IssuedSequence", ct));
        Assert.Equal(0, await fixture.ColumnCountAsync("AcknowledgementSha256", ct));
        Assert.Equal("Issued", await fixture.ScalarAsync<string>(
            "SELECT Status FROM VendorLicenseAmendmentRequests WHERE Id = '" +
            delivered.Requests[0].RequestId + "'", ct));
        Assert.Equal("Issued", await fixture.ScalarAsync<string>(
            "SELECT Status FROM VendorLicenseAmendmentRequests WHERE Id = '" +
            delivered.Requests[1].RequestId + "'", ct));
    }

    private static SqlException? FindSqlException(Exception exception)
    {
        if (exception is SqlException sql) return sql;
        if (exception.InnerException is null) return null;
        return FindSqlException(exception.InnerException);
    }

    private static DateTimeOffset T(int minutes) =>
        new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero).AddMinutes(minutes);

    /// <summary>One license with its customer chain, amendment envelopes and pre-upgrade requests.</summary>
    private sealed class LegacyScenario
    {
        public LegacyScenario(string suffix, string prefix)
        {
            CustomerId = Guid.NewGuid();
            InstallationId = Guid.NewGuid();
            LicenseId = Guid.NewGuid();
            OrderId = Guid.NewGuid();
            CustomerNumber = prefix + "-" + suffix;
            InstallationCode = "INST-" + suffix;
            LicenseNumber = "L-" + suffix;
            OrderNumber = "O-" + suffix;
        }

        public Guid CustomerId { get; }
        public Guid InstallationId { get; }
        public Guid LicenseId { get; }
        public Guid OrderId { get; }
        public string CustomerNumber { get; }
        public string InstallationCode { get; }
        public string LicenseNumber { get; }
        public string OrderNumber { get; }
        public List<(int Sequence, DateTimeOffset CreatedAtUtc)> Envelopes { get; } = [];
        public List<(Guid RequestId, DateTimeOffset IssuedAtUtc, string Status)> Requests { get; } = [];
    }

    private sealed class MigrationFixture : IAsyncDisposable
    {
        public WebApplicationFactory<Program> Factory { get; private set; } = null!;
        public string AdminConnectionString { get; private set; } = string.Empty;
        public string TestConnectionString { get; private set; } = string.Empty;
        private string DatabaseName { get; set; } = string.Empty;

        public static async Task<MigrationFixture?> OpenAsync()
        {
            var baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
            if (string.IsNullOrWhiteSpace(baseConnection))
            {
                const string message = "Set FARANO_VENDOR_TEST_SQLSERVER to a disposable local SQL Server.";
                if (string.Equals(Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER"), "1",
                        StringComparison.Ordinal))
                    Assert.Fail(message);
                Assert.Skip(message);
                return null;
            }

            var databaseName = "FaranouVendorMigrate_" + Guid.NewGuid().ToString("N");
            var adminConnectionString = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" }.ConnectionString;
            var testConnectionString = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
            await using (var adminConnection = new SqlConnection(adminConnectionString))
            {
                await adminConnection.OpenAsync(TestContext.Current.CancellationToken);
                await using var createDatabase = adminConnection.CreateCommand();
                createDatabase.CommandText = $"CREATE DATABASE [{databaseName}]";
                await createDatabase.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }

            return new MigrationFixture
            {
                Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
                    webHost.ConfigureAppConfiguration((_, configuration) =>
                        configuration.AddInMemoryCollection(new Dictionary<string, string?>
                        {
                            ["ConnectionStrings:VendorDb"] = testConnectionString
                        }))),
                AdminConnectionString = adminConnectionString,
                TestConnectionString = testConnectionString,
                DatabaseName = databaseName
            };
        }

        public async Task MigrateToPredecessorAsync(CancellationToken ct)
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            await db.Database.MigrateAsync(PredecessorMigration, ct);
        }

        public async Task MigrateToLatestAsync(CancellationToken ct)
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            await db.Database.MigrateAsync(ct);
        }

        public async Task SeedLegacyScenarioAsync(LegacyScenario scenario, CancellationToken ct)
        {
            await using var connection = new SqlConnection(TestConnectionString);
            await connection.OpenAsync(ct);
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(ct);

            async Task ExecuteAsync(string sql, Action<SqlParameterCollection> parameters)
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = sql;
                parameters(command.Parameters);
                await command.ExecuteNonQueryAsync(ct);
            }

            await ExecuteAsync(
                "INSERT INTO VendorCustomers (Id, CustomerNumber, DisplayName, LegalName, Status, UpdatedAtUtc) " +
                "VALUES (@id, @customerNumber, N'Legacy migration customer', N'Legacy migration customer', N'Active', SYSUTCDATETIME()); " +
                "INSERT INTO VendorInstallations (Id, CustomerId, InstallationCode, Name, Environment, Status) " +
                "VALUES (@installationId, @id, @installationCode, N'Legacy installation', N'Test', N'Active'); " +
                "INSERT INTO VendorLicenses (Id, CustomerId, InstallationId, LicenseNumber, ProductCode, Status, ValidFromUtc, LastIssuedSequence) " +
                "VALUES (@licenseId, @id, @installationId, @licenseNumber, N'addon.company.seat', N'Issued', DATEADD(day, -1, SYSUTCDATETIME()), @lastIssuedSequence); " +
                "INSERT INTO VendorSalesOrders (Id, CustomerId, OrderNumber, CurrencyCode, TotalAmount) " +
                "VALUES (@orderId, @id, @orderNumber, N'EUR', 100);",
                parameters =>
                {
                    parameters.AddWithValue("@id", scenario.CustomerId);
                    parameters.AddWithValue("@installationId", scenario.InstallationId);
                    parameters.AddWithValue("@licenseId", scenario.LicenseId);
                    parameters.AddWithValue("@orderId", scenario.OrderId);
                    parameters.AddWithValue("@customerNumber", scenario.CustomerNumber);
                    parameters.AddWithValue("@installationCode", scenario.InstallationCode);
                    parameters.AddWithValue("@licenseNumber", scenario.LicenseNumber);
                    parameters.AddWithValue("@orderNumber", scenario.OrderNumber);
                    parameters.AddWithValue("@lastIssuedSequence",
                        scenario.Envelopes.Count == 0 ? 1 : scenario.Envelopes[^1].Sequence);
                });

            // Initial license issuance envelope (Sequence 1) — the backfill must ignore it.
            await ExecuteAsync(
                "INSERT INTO VendorSignedLicenseEnvelopes (Id, LicenseId, Sequence, KeyId, Algorithm, EnvelopeJson, PayloadSha256, CreatedAtUtc) " +
                "VALUES (NEWID(), @licenseId, 1, N'test-kid', N'ES256', N'{\"legacy\":true}', @sha, DATEADD(minute, -10, SYSUTCDATETIME()));",
                parameters =>
                {
                    parameters.AddWithValue("@licenseId", scenario.LicenseId);
                    parameters.AddWithValue("@sha", new string('0', 64));
                });

            foreach (var (sequence, createdAtUtc) in scenario.Envelopes)
            {
                await ExecuteAsync(
                    "INSERT INTO VendorSignedLicenseEnvelopes (Id, LicenseId, Sequence, KeyId, Algorithm, EnvelopeJson, PayloadSha256, CreatedAtUtc) " +
                    "VALUES (NEWID(), @licenseId, @sequence, N'test-kid', N'ES256', N'{\"legacy\":true}', @sha, @createdAt);",
                    parameters =>
                    {
                        parameters.AddWithValue("@licenseId", scenario.LicenseId);
                        parameters.AddWithValue("@sequence", sequence);
                        parameters.AddWithValue("@sha", new string('0', 64));
                        parameters.AddWithValue("@createdAt", createdAtUtc);
                    });
            }

            foreach (var (requestId, issuedAtUtc, status) in scenario.Requests)
            {
                // One order line per request: the one-active-amendment-per-line unique index (old and
                // new schema alike) forbids two active requests on the same purchased line.
                var lineId = Guid.NewGuid();
                await ExecuteAsync(
                    "INSERT INTO VendorSalesOrderLines (Id, OrderId, ProductCode, Description, Quantity, UnitAmount, LineAmount, LicenseId) " +
                    "VALUES (@lineId, @orderId, N'addon.company.seat', N'legacy amendment line', 1, 100, 100, @licenseId);",
                    parameters =>
                    {
                        parameters.AddWithValue("@lineId", lineId);
                        parameters.AddWithValue("@orderId", scenario.OrderId);
                        parameters.AddWithValue("@licenseId", scenario.LicenseId);
                    });
                await ExecuteAsync(
                    "INSERT INTO VendorLicenseAmendmentRequests (Id, OrderId, OrderLineId, CustomerId, LicenseId, Kind, Status, RequestedByUserId, RequestedMaxCompanies, UpdatedAtUtc) " +
                    "VALUES (@id, @orderId, @lineId, @customerId, @licenseId, N'maxCompanies', @status, NEWID(), 8, @issuedAt);",
                    parameters =>
                    {
                        parameters.AddWithValue("@id", requestId);
                        parameters.AddWithValue("@orderId", scenario.OrderId);
                        parameters.AddWithValue("@lineId", lineId);
                        parameters.AddWithValue("@customerId", scenario.CustomerId);
                        parameters.AddWithValue("@licenseId", scenario.LicenseId);
                        parameters.AddWithValue("@status", status);
                        parameters.AddWithValue("@issuedAt", issuedAtUtc);
                    });
            }

            await transaction.CommitAsync(ct);
        }

        public async Task ExecuteAsync(string sql, CancellationToken ct)
        {
            await using var connection = new SqlConnection(TestConnectionString);
            await connection.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(ct);
        }

        public async Task<T> ScalarAsync<T>(string sql, CancellationToken ct)
        {
            await using var connection = new SqlConnection(TestConnectionString);
            await connection.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            var result = await command.ExecuteScalarAsync(ct);
            if (result is null || result is DBNull) return (T)(object)null!;
            return (T)result;
        }

        public async Task<int?> IssuedSequenceAsync(Guid requestId, CancellationToken ct) =>
            await ScalarAsync<int?>(
                "SELECT IssuedSequence FROM VendorLicenseAmendmentRequests WHERE Id = '" + requestId + "'", ct);

        public async Task<int> ColumnCountAsync(string columnName, CancellationToken ct) =>
            await ScalarAsync<int>(
                "SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'VendorLicenseAmendmentRequests') " +
                "AND name = N'" + columnName + "'", ct);

        public async ValueTask DisposeAsync()
        {
            await Factory.DisposeAsync();
            // Disposing SqlConnections returns them to the pool with potentially live sessions;
            // release the fixture's pool so DROP DATABASE cannot be rejected, and run the cleanup
            // on a token independent of a possibly-cancelled test.
            SqlConnection.ClearPool(new SqlConnection(TestConnectionString));
            try
            {
                await using var adminConnection = new SqlConnection(AdminConnectionString);
                await adminConnection.OpenAsync(CancellationToken.None);
                await using var drop = adminConnection.CreateCommand();
                drop.CommandText = $"IF EXISTS (SELECT 1 FROM sys.databases WHERE name = N'{DatabaseName}') DROP DATABASE [{DatabaseName}]";
                await drop.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch
            {
                // The disposable test database is best-effort cleanup; CI tears the container down.
            }
        }
    }
}
