extern alias CustomerServer;

using System.Security.Cryptography;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Signing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using CData = global::Data;
using CDomain = global::Domain;
using CLic = CustomerServer::Infrastructure.Licensing;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// D-137 evidence, Customer side with a real database: envelopes produced by the real Vendor path are imported by
/// the real <c>CustomerLicenseImportService</c> (Serializable transaction, application lock, revocation-aware
/// validator, trust read from configuration) on a disposable SQL Server database created by the real Customer
/// migrations. "Restart" means a brand-new DbContext, validator and service over the same database.
/// Only two hardware-bound collaborators are stand-ins: the Windows CNG installation-identity proof and the TPM-anchored
/// revocation state (a current, empty revocation list). Those are exercised by their own suites; nothing about
/// signatures, trust, canonical form, sequence rules or entitlement evaluation is replaced.
/// </summary>
public sealed partial class VendorV3SubjectEntitlementTests
{
    private const string ImportKid = "v3-test-kid";

    [Fact]
    public async Task CustomerImport_VendorEnvelope_IsPersisted_SurvivesRestart_AndIsIdempotent()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var seq1 = await IssueSequenceAsync(key, 1);
        await customer.SeedIdentityAsync(seq1.InstallationId);

        await using (var run = customer.Open(key, enforcement: true, mode: "Dedicated"))
        {
            var imported = await run.Import.ImportAsync(seq1.EnvelopeJson, seq1.InstallationId, null, TestContext.Current.CancellationToken);
            Assert.True(imported.Success, imported.ErrorCode);
            Assert.False(imported.AlreadyInstalled);
        }

        // Restart: nothing is shared with the importing run except the database.
        await using var restarted = customer.Open(key, enforcement: true, mode: "Dedicated");
        var row = await restarted.Database.InstalledLicenses.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(CDomain.InstalledLicense.StateCurrent, row.State);
        Assert.Equal(1, row.Sequence);
        // InstalledLicense.FormatVersion is the envelope version; the stored payload itself must be the v3 contract.
        Assert.Equal(LicensePayload.SubjectEntitlementFormatVersion,
            JsonDocument.Parse(row.PayloadJson).RootElement.GetProperty("formatVersion").GetInt32());

        var runtime = await restarted.Runtime.EvaluateCurrentAsync(seq1.InstallationId, TestContext.Current.CancellationToken);
        Assert.True(runtime.IsUsable, runtime.ErrorCode);
        var companyRef = runtime.ValidatedPayload!.CompanyEntitlements![0]!.CompanyReference!;
        Assert.True(EntitlementPolicyEngine.EvaluateModuleV3(runtime.ValidatedPayload, companyRef, "finance", DateTimeOffset.UtcNow).Allowed);
        Assert.False(EntitlementPolicyEngine.EvaluateModuleV3(runtime.ValidatedPayload, companyRef, "sales", DateTimeOffset.UtcNow).Allowed);

        var again = await restarted.Import.ImportAsync(seq1.EnvelopeJson, seq1.InstallationId, null, TestContext.Current.CancellationToken);
        Assert.True(again.Success, again.ErrorCode);
        Assert.True(again.AlreadyInstalled);
        Assert.Equal(1, await restarted.Database.InstalledLicenses.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CustomerImport_SequenceIsDurable_ReplayAndDowngradeAreRejectedAcrossRestart_HigherSupersedes()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var seq1 = await IssueSequenceAsync(key, 1);
        var seq2 = await IssueSequenceAsync(key, 2);
        var seq2Resigned = await IssueSequenceAsync(key, 2);
        var seq3 = await IssueSequenceAsync(key, 3);
        Assert.NotEqual(seq2.EnvelopeJson, seq2Resigned.EnvelopeJson);
        await customer.SeedIdentityAsync(seq1.InstallationId);
        var ct = TestContext.Current.CancellationToken;

        await using (var run = customer.Open(key, true, "Dedicated"))
            Assert.True((await run.Import.ImportAsync(seq2.EnvelopeJson, seq2.InstallationId, null, ct)).Success);

        await using (var restarted = customer.Open(key, true, "Dedicated"))
        {
            var downgrade = await restarted.Import.ImportAsync(seq1.EnvelopeJson, seq1.InstallationId, null, ct);
            Assert.Equal("license_sequence_replay_or_downgrade", downgrade.ErrorCode);
            var replay = await restarted.Import.ImportAsync(seq2Resigned.EnvelopeJson, seq2.InstallationId, null, ct);
            Assert.Equal("license_sequence_replay_or_downgrade", replay.ErrorCode);
            var current = await restarted.Database.InstalledLicenses.AsNoTracking().SingleAsync(item => item.State == CDomain.InstalledLicense.StateCurrent, ct);
            Assert.Equal(2, current.Sequence);
        }

        await using var final = customer.Open(key, true, "Dedicated");
        Assert.True((await final.Import.ImportAsync(seq3.EnvelopeJson, seq3.InstallationId, null, ct)).Success);
        var rows = await final.Database.InstalledLicenses.AsNoTracking().OrderBy(item => item.Sequence).ToListAsync(ct);
        Assert.Equal([1 + 1, 3], rows.Select(item => item.Sequence).ToArray());
        Assert.Equal(CDomain.InstalledLicense.StateSuperseded, rows[0].State);
        Assert.Equal(CDomain.InstalledLicense.StateCurrent, rows[1].State);
    }

    [Fact]
    public async Task CustomerImport_RejectedEnvelopes_PersistNothingAndGrantNoAccess()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var good = await IssueSequenceAsync(key, 1);
        await customer.SeedIdentityAsync(good.InstallationId);
        var ct = TestContext.Current.CancellationToken;
        var envelope = JsonSerializer.Deserialize<LicenseEnvelope>(good.EnvelopeJson, JsonSerializerOptions.Web)!;
        string Json(LicenseEnvelope value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);

        var payloadTampered = envelope with { PayloadJson = envelope.PayloadJson.Replace("\"finance\"", "\"sales\"", StringComparison.Ordinal) };
        var signature = Convert.FromBase64String(envelope.SignatureBase64);
        signature[0] ^= 0x01;
        var signatureTampered = envelope with { SignatureBase64 = Convert.ToBase64String(signature) };
        var company = good.Payload.CompanyEntitlements![0]! with { Modules = ["finance", "sales"] };
        var unpurchased = Resign(good.Payload with { CompanyEntitlements = [company] }, key);

        await using var run = customer.Open(key, true, "Dedicated");
        Assert.Equal("signature_invalid", (await run.Import.ImportAsync(Json(payloadTampered), good.InstallationId, null, ct)).ErrorCode);
        Assert.Equal("signature_invalid", (await run.Import.ImportAsync(Json(signatureTampered), good.InstallationId, null, ct)).ErrorCode);
        Assert.Equal(LicensePayloadV3ErrorCodes.PayloadV3StructureInvalid, (await run.Import.ImportAsync(Json(unpurchased), good.InstallationId, null, ct)).ErrorCode);
        var otherInstallation = Guid.NewGuid().ToString("D");
        await customer.SeedIdentityAsync(otherInstallation);
        Assert.Equal("evaluation_invalid", (await run.Import.ImportAsync(good.EnvelopeJson, otherInstallation, null, ct)).ErrorCode);

        await using (var untrusted = customer.Open(otherKey, true, "Dedicated"))
            Assert.Equal("signature_invalid", (await untrusted.Import.ImportAsync(good.EnvelopeJson, good.InstallationId, null, ct)).ErrorCode);
        await using (var wrongMode = customer.Open(key, true, "Cloud"))
            Assert.Equal(LicensePayloadV3ErrorCodes.DeploymentModelMismatch, (await wrongMode.Import.ImportAsync(good.EnvelopeJson, good.InstallationId, null, ct)).ErrorCode);
        await using (var flagOff = customer.Open(key, false, "Dedicated"))
            Assert.False((await flagOff.Import.ImportAsync(good.EnvelopeJson, good.InstallationId, null, ct)).Success);

        // No rejected import left a row, and the runtime still sees no license.
        await using var after = customer.Open(key, true, "Dedicated");
        Assert.Equal(0, await after.Database.InstalledLicenses.CountAsync(ct));
        var runtime = await after.Runtime.EvaluateCurrentAsync(good.InstallationId, ct);
        Assert.False(runtime.IsUsable);
        Assert.Equal("license_missing", runtime.ErrorCode);
        Assert.Null(runtime.ValidatedPayload);
    }

    [Fact]
    public async Task CustomerImport_Cloud_NotYetValidIsRejected_ExpiredIsPersistedAsRestrictedAndDeniesModules()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var financeEnd = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
        var contractEnd = new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var cloud = await IssueCloudAsync(financeEnd, new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero), contractEnd);
        var cloudJson = JsonSerializer.Serialize(Resign(cloud.Payload, key), JsonSerializerOptions.Web);
        cloud.Key.Dispose();
        await customer.SeedIdentityAsync(cloud.InstallationId);
        var ct = TestContext.Current.CancellationToken;

        await using (var early = customer.Open(key, true, "Cloud", new DateTimeOffset(2025, 12, 1, 0, 0, 0, TimeSpan.Zero)))
        {
            var rejected = await early.Import.ImportAsync(cloudJson, cloud.InstallationId, null, ct);
            Assert.Equal("evaluation_invalid", rejected.ErrorCode);
            Assert.Equal(0, await early.Database.InstalledLicenses.CountAsync(ct));
        }

        var afterContract = contractEnd.AddDays(1);
        await using var expired = customer.Open(key, true, "Cloud", afterContract);
        var imported = await expired.Import.ImportAsync(cloudJson, cloud.InstallationId, null, ct);
        Assert.True(imported.Success, imported.ErrorCode);
        Assert.Equal(LicenseStatus.Restricted, imported.Status);

        await using var restarted = customer.Open(key, true, "Cloud", afterContract);
        var runtime = await restarted.Runtime.EvaluateCurrentAsync(cloud.InstallationId, ct);
        Assert.True(runtime.IsUsable, runtime.ErrorCode);
        Assert.Equal(LicenseStatus.Restricted, runtime.Status);
        var companyRef = runtime.ValidatedPayload!.CompanyEntitlements![0]!.CompanyReference!;
        Assert.False(EntitlementPolicyEngine.EvaluateModuleV3(runtime.ValidatedPayload, companyRef, "finance", afterContract).Allowed);
        Assert.False(EntitlementPolicyEngine.EvaluateModuleV3(runtime.ValidatedPayload, companyRef, "sales", afterContract).Allowed);
    }

    [Fact]
    public async Task CustomerImport_LegacyVendorEnvelope_StillImportsWithEnforcementOnAndOff()
    {
        foreach (var enforcement in new[] { false, true })
        {
            await using var customer = await CustomerDatabase.TryCreateAsync();
            if (customer is null) return;
            var fixture = CreateFixture();
            fixture.License.MaxCompanies = 3;
            Assert.True(VendorLicensePayloadBuilder.TryBuild(
                fixture.License, fixture.Installation, IssuedAt, out var payload, out var error, fixture.Subjects), error);
            Assert.NotEqual(LicensePayload.SubjectEntitlementFormatVersion, payload!.FormatVersion);
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var json = JsonSerializer.Serialize(Resign(payload, key), JsonSerializerOptions.Web);
            var installationId = fixture.Installation.InstallationCode;
            await customer.SeedIdentityAsync(installationId);

            await using var run = customer.Open(key, enforcement, "Dedicated");
            var imported = await run.Import.ImportAsync(json, installationId, null, TestContext.Current.CancellationToken);
            Assert.True(imported.Success, $"enforcement={enforcement}: {imported.ErrorCode}");
            var runtime = await run.Runtime.EvaluateCurrentAsync(installationId, TestContext.Current.CancellationToken);
            Assert.True(runtime.IsUsable, runtime.ErrorCode);
        }
    }

    // ---------- helpers ----------

    private sealed record IssuedSequence(LicensePayload Payload, string EnvelopeJson, string InstallationId);

    /// <summary>Issues sequence <paramref name="sequence"/> of one Dedicated V3 license through the real Vendor path, signed by <paramref name="key"/>.</summary>
    private static async Task<IssuedSequence> IssueSequenceAsync(ECDsa key, int sequence)
    {
        // The installation and license identity must be stable across sequences of one license.
        var fixture = StableFixture();
        fixture.Subjects.RemoveAt(1);
        fixture.License.MaxCompanies = 1;
        fixture.License.LastIssuedSequence = sequence - 1;
        Assert.True(VendorV3LicenseDraft.TryNormalize(
            [Subject(SubjectA, LicenseSubjectKinds.Legal, ["finance"])], [Company(null, SubjectA, 10)],
            fixture.CustomerId, fixture.Subjects, LicenseDeploymentModels.Dedicated, 1, ValidFrom, null, null, null,
            out var json, out var error), error);
        fixture.License.CompanyEntitlementsDraftJson = json;
        Assert.True(VendorLicensePayloadBuilder.TryBuild(
            fixture.License, fixture.Installation, IssuedAt, out var payload, out error, fixture.Subjects), error);
        Assert.Equal(sequence, payload!.Sequence);
        var created = await new VendorLicenseEnvelopeFactory(new SigningProvider(key))
            .CreateAsync(payload, TestContext.Current.CancellationToken);
        Assert.True(created.Succeeded, created.ErrorCode);
        return new IssuedSequence(payload, JsonSerializer.Serialize(created.Envelope, JsonSerializerOptions.Web), fixture.Installation.InstallationCode);
    }

    private static readonly Guid StableCustomerId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid StableInstallationId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid StableLicenseId = Guid.Parse("33333333-3333-4333-8333-333333333333");

    private static Fixture StableFixture()
    {
        var fixture = CreateFixture();
        var installation = new Faranou.Vendor.Persistence.Domain.VendorInstallation
        {
            Id = StableInstallationId, InstallationCode = "INS-TEST-0001", CustomerId = StableCustomerId, Status = "Active", DeploymentType = "Dedicated"
        };
        foreach (var subject in fixture.Subjects) subject.CustomerId = StableCustomerId;
        fixture.License.Id = StableLicenseId;
        fixture.License.CustomerId = StableCustomerId;
        fixture.License.InstallationId = StableInstallationId;
        return fixture with { CustomerId = StableCustomerId, Installation = installation };
    }

    private sealed class CustomerDatabase : IAsyncDisposable
    {
        private readonly string _baseConnection;
        private readonly string _name;
        private readonly string _connection;

        private CustomerDatabase(string baseConnection, string name, string connection)
        {
            _baseConnection = baseConnection;
            _name = name;
            _connection = connection;
        }

        public static async Task<CustomerDatabase?> TryCreateAsync()
        {
            var baseConnection = Environment.GetEnvironmentVariable("FARANOU_TEST_SQLSERVER");
            if (string.IsNullOrWhiteSpace(baseConnection))
            {
                const string message = "Customer V3 import tests require FARANOU_TEST_SQLSERVER (a disposable SQL Server).";
                if (Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1" ||
                    Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER") == "1")
                    Assert.Fail(message);
                Assert.Skip(message);
                return null;
            }

            var name = "FaranouTests_V3Import_" + Guid.NewGuid().ToString("N");
            var connection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = name }.ConnectionString;
            var database = new CustomerDatabase(baseConnection, name, connection);
            try
            {
                await using var context = database.NewContext();
                await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
                return database;
            }
            catch
            {
                // Best-effort cleanup: a failing cleanup must never replace the original migration failure.
                try { await database.DisposeAsync(); }
                catch (Exception cleanupFailure)
                {
                    // Safe diagnostic only (type, never the connection string); the migration failure is rethrown below.
                    Console.Error.WriteLine($"V3 import test database cleanup failed: {cleanupFailure.GetType().Name}");
                }
                throw;
            }
        }

        public string ConnectionString => _connection;

        public async Task<int> CountInstalledAsync(CancellationToken ct)
        {
            await using var context = NewContext();
            return await context.InstalledLicenses.CountAsync(ct);
        }

        public CData.DatabaseContext NewContext() =>
            new(new DbContextOptionsBuilder<CData.DatabaseContext>().UseSqlServer(_connection).Options);

        public async Task SeedIdentityAsync(string installationId)
        {
            await using var context = NewContext();
            context.InstallationIdentities.Add(new CDomain.InstallationIdentity
            {
                InstallationId = installationId,
                KeyId = "key-" + installationId[..8],
                KeyVersion = 1,
                ProviderName = "Microsoft Platform Crypto Provider",
                AssuranceLevel = CDomain.InstallationIdentity.AssuranceHardwareTpm,
                OsInstallationMarkerDigest = new string('a', 64),
                PublicKeyFingerprint = new string('b', 64),
                PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(new byte[] { 1, 2, 3 }),
                State = CDomain.InstallationIdentity.StateCurrent
            });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        public Run Open(ECDsa trustedKey, bool enforcement, string mode, DateTimeOffset? now = null) =>
            new(NewContext(), trustedKey, enforcement, mode, now);

        public async ValueTask DisposeAsync()
        {
            SqlConnection.ClearAllPools();
            var master = new SqlConnectionStringBuilder(_baseConnection) { InitialCatalog = "master" };
            await using var connection = new SqlConnection(master.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                "IF DB_ID(@name) IS NOT NULL BEGIN DECLARE @sql nvarchar(max) = N'ALTER DATABASE ' + QUOTENAME(@name) + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE ' + QUOTENAME(@name); EXEC sp_executesql @sql; END";
            command.Parameters.AddWithValue("@name", _name);
            await command.ExecuteNonQueryAsync();
        }

        public sealed class Run : IAsyncDisposable
        {
            public Run(CData.DatabaseContext database, ECDsa trustedKey, bool enforcement, string mode, DateTimeOffset? now)
            {
                Database = database;
                TimeProvider time = now is { } fixedNow ? new FixedTimeProvider(fixedNow) : TimeProvider.System;
                var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Licensing:TrustedLicenseKeys:" + ImportKid] = Convert.ToBase64String(trustedKey.ExportSubjectPublicKeyInfo())
                }).Build();
                var licenseValidator = new LicenseEnvelopeValidator(
                    new CLic.ConfigurationLicenseTrustStore(configuration), new EcdsaP256Sha256Verifier(),
                    new LicenseEvaluator(time), new SubjectEntitlementEnforcementPolicy(enforcement, mode));
                var validator = new RevocationAwareLicenseEnvelopeValidator(
                    licenseValidator, new OfflineRevocationConsumer(new NoRevocationKeys(), new CurrentEmptyRevocationState(time), time));
                var options = Options.Create(new CLic.SubjectEntitlementEnforcementOptions { Enabled = enforcement });
                Import = new CLic.CustomerLicenseImportService(
                    database, validator, new ValidIdentityProof(), time,
                    NullLogger<CLic.CustomerLicenseImportService>.Instance, options);
                Runtime = new CLic.CustomerLicenseRuntimeEvaluator(
                    database, validator, NullLogger<CLic.CustomerLicenseRuntimeEvaluator>.Instance, options);
            }

            public CData.DatabaseContext Database { get; }
            public CLic.CustomerLicenseImportService Import { get; }
            public CLic.CustomerLicenseRuntimeEvaluator Runtime { get; }

            public ValueTask DisposeAsync() => Database.DisposeAsync();
        }
    }

    private sealed class ValidIdentityProof : CLic.IInstallationIdentityProofVerifier
    {
        public Task<CLic.InstallationIdentityProofStatus> VerifyAsync(
            CDomain.InstallationIdentity identity, CancellationToken cancellationToken = default) =>
            Task.FromResult(CLic.InstallationIdentityProofStatus.Valid);
    }

    private sealed class NoRevocationKeys : IOfflineRevocationKeyResolver
    {
        public bool TryResolve(string keyId, out ReadOnlyMemory<byte> trustedPublicKeySpki)
        {
            trustedPublicKeySpki = ReadOnlyMemory<byte>.Empty;
            return false;
        }
    }

    private sealed class CurrentEmptyRevocationState(TimeProvider time) : IOfflineRevocationStateStore
    {
        public Task<OfflineRevocationState?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<OfflineRevocationState?>(new OfflineRevocationState(
                1, new string('0', 64), time.GetUtcNow().AddDays(30), new HashSet<string>()));

        public Task<bool> TryApplyAsync(OfflineRevocationList list, OfflineRevocationListEnvelope envelope, string snapshotDigest,
            CancellationToken cancellationToken = default) => Task.FromResult(false);
    }
}
