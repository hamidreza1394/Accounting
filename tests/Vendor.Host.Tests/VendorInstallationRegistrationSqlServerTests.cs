extern alias CustomerServer;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

using CustomerLicensing = CustomerServer::Infrastructure.Licensing;
using CustomerRegistration = CustomerServer::Infrastructure.Licensing.InstallationRegistration;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Real SQL Server tests for the installation registration persistence contract: the filtered
/// unique index on InstallationId, Unicode persistence of contract text fields, the widened
/// AssuranceLevel and CloudProvider columns, and concurrent identical registration requests.
/// These tests run only when FARANO_VENDOR_TEST_SQLSERVER points to a disposable SQL Server
/// (the same gate as the other Vendor SQL Server integration tests); without it they skip.
/// </summary>
public sealed class VendorInstallationRegistrationSqlServerTests
{
    private const string ProductCode = "FARANOU-BASE";

    [Fact]
    public async Task Schema_PersistsUnicodeAndBoundaryValuesExactly()
    {
        await using var fixture = await OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;
        var db = fixture.Db;

        var persianReference = "مشتری-آزمایشی-۰۱";
        var unicodeRequestId = "درخواست-یک-۰۱";
        var unicodeKeyId = "کلید-نصب-۰۱";
        var unicodeProductVersion = "نسخه-۱.۲.۳";
        var maxCloudProvider = new string('☁', 256);
        var now = DateTimeOffset.UtcNow;

        db.InstallationRegistrations.Add(new VendorInstallationRegistration
        {
            Id = Guid.NewGuid(),
            CustomerReference = persianReference,
            InstallationId = "install-unicode-01",
            BaselineVersion = 1,
            Status = VendorInstallationRegistrationStatuses.Current,
            Decision = InstallationRegistrationContract.DecisionAccepted,
            VendorInstallationReference = "registration-unicode-01",
            KeyId = unicodeKeyId,
            KeyVersion = 1,
            PublicKeyFingerprintSha256 = new string('a', 64),
            AssuranceLevel = "SoftwareProtected",
            ProviderName = CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
            MachineKind = "Cloud",
            CloudProvider = maxCloudProvider,
            HardwareProfileJson = "{}",
            HardwareProfileSha256 = new string('b', 64),
            SoftwareProfileJson = "{}",
            ProductCode = ProductCode,
            ProductVersion = unicodeProductVersion,
            RequestId = unicodeRequestId,
            RegisteredAtUtc = now,
            UpdatedAtUtc = now,
        });
        await db.SaveChangesAsync(ct);

        db.InstallationRegistrationConsumedRequests.Add(new VendorInstallationRegistrationConsumedRequest
        {
            RequestId = unicodeRequestId,
            Nonce = Convert.ToBase64String(new byte[32]),
            RequestJsonSha256 = new string('c', 64),
            InstallationId = "install-unicode-01",
            CustomerReference = persianReference,
            Decision = InstallationRegistrationContract.DecisionAccepted,
            ResponseJson = "{}",
            SignatureBase64 = Convert.ToBase64String(new byte[64]),
            ResponseKeyId = unicodeKeyId,
            ConsumedAtUtc = now,
        });
        await db.SaveChangesAsync(ct);

        db.ChangeTracker.Clear();
        var row = await db.InstallationRegistrations.AsNoTracking()
            .SingleAsync(item => item.InstallationId == "install-unicode-01", ct);
        Assert.Equal(persianReference, row.CustomerReference);
        Assert.Equal(unicodeRequestId, row.RequestId);
        Assert.Equal(unicodeKeyId, row.KeyId);
        Assert.Equal(unicodeProductVersion, row.ProductVersion);
        Assert.Equal(maxCloudProvider, row.CloudProvider);
        Assert.Equal(256, row.CloudProvider!.Length);
        Assert.Equal("SoftwareProtected", row.AssuranceLevel);

        var consumed = await db.InstallationRegistrationConsumedRequests.AsNoTracking()
            .SingleAsync(item => item.RequestId == unicodeRequestId, ct);
        Assert.Equal(persianReference, consumed.CustomerReference);
        Assert.Equal(unicodeRequestId, consumed.RequestId);
        Assert.Equal(unicodeKeyId, consumed.ResponseKeyId);
    }

    [Fact]
    public async Task Schema_AcceptsBothAssuranceLevels()
    {
        await using var fixture = await OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;
        var db = fixture.Db;
        var now = DateTimeOffset.UtcNow;

        foreach (var (installationId, assurance) in new[]
                 {
                     ("install-assurance-tpm", "HardwareTpm"),
                     ("install-assurance-soft", "SoftwareProtected")
                 })
        {
            db.InstallationRegistrations.Add(NewRow(installationId, assurance, now));
        }
        await db.SaveChangesAsync(ct);

        db.ChangeTracker.Clear();
        Assert.Equal(2, await db.InstallationRegistrations.AsNoTracking()
            .CountAsync(item => item.InstallationId.StartsWith("install-assurance-"), ct));
    }

    [Fact]
    public async Task FilteredUniqueIndex_EnforcesOneCurrentBaselinePerInstallationOnly()
    {
        await using var fixture = await OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;
        var db = fixture.Db;
        var now = DateTimeOffset.UtcNow;

        var current = NewRow("install-index-01", "HardwareTpm", now);
        db.InstallationRegistrations.Add(current);
        await db.SaveChangesAsync(ct);

        // A second Current row for the same installation violates the filtered unique index.
        db.ChangeTracker.Clear();
        db.InstallationRegistrations.Add(NewRow("install-index-01", "HardwareTpm", now));
        var conflict = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(ct));
        Assert.True(conflict.InnerException is SqlException { Number: 2601 or 2627 });

        // Superseded history rows for the same installation are allowed.
        db.ChangeTracker.Clear();
        var loaded = await db.InstallationRegistrations.SingleAsync(
            item => item.InstallationId == "install-index-01", ct);
        loaded.Status = VendorInstallationRegistrationStatuses.Superseded;
        await db.SaveChangesAsync(ct);
        db.InstallationRegistrations.Add(NewRow("install-index-01", "HardwareTpm", now));
        await db.SaveChangesAsync(ct);
        Assert.Equal(2, await db.InstallationRegistrations.AsNoTracking()
            .CountAsync(item => item.InstallationId == "install-index-01", ct));

        // A different installation can have its own Current baseline.
        db.InstallationRegistrations.Add(NewRow("install-index-02", "HardwareTpm", now));
        await db.SaveChangesAsync(ct);
        Assert.Equal(1, await db.InstallationRegistrations.AsNoTracking()
            .CountAsync(item => item.InstallationId == "install-index-02" &&
                                item.Status == VendorInstallationRegistrationStatuses.Current, ct));
    }

    [Fact]
    public async Task ConcurrentIdenticalRequests_BothSucceedAndReplayTheSameSignedResponse()
    {
        await using var fixture = await OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;
        using var customerKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey
            .CreateInstallationKey(
                CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                CustomerLicensing.LicenseInstallationKeyAssurance.HardwareTpm);
        using var vendorKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey.CreateVendorKey();
        var now = DateTimeOffset.UtcNow;
        await fixture.SeedBindingAsync("customer-concurrent-01", "install-concurrent-01", now);
        var envelope = BuildSignedEnvelope(customerKey, "install-concurrent-01", now);

        var tasks = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            using var scope = fixture.Provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            var service = new VendorInstallationRegistrationService(
                db,
                new FixedSigner(vendorKey),
                new NoopAuditWriter(),
                TimeProvider.System,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<VendorInstallationRegistrationService>.Instance);
            return await service.ProcessAsync(envelope, Guid.NewGuid(), "corr-concurrent", ct);
        })).ToArray();

        var results = await Task.WhenAll(tasks);

        Assert.All(results, result =>
        {
            Assert.True(result.Succeeded, result.ErrorCode);
            Assert.NotNull(result.ResponseEnvelopeJson);
        });
        Assert.Equal(1, results.Count(item => !item.Replayed));
        Assert.Equal(1, results.Count(item => item.Replayed));
        var envelopes = results.Select(item => JsonSerializer.Deserialize<InstallationRegistrationResponseEnvelope>(
            item.ResponseEnvelopeJson!, new JsonSerializerOptions(JsonSerializerDefaults.Web))!).ToList();
        Assert.Equal(envelopes[0].SignatureBase64, envelopes[1].SignatureBase64);
        Assert.Equal(envelopes[0].ResponseJson, envelopes[1].ResponseJson);

        await using var verifyScope = fixture.Provider.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<VendorDbContext>();
        Assert.Equal(1, await verifyDb.InstallationRegistrationConsumedRequests.AsNoTracking()
            .CountAsync(item => item.InstallationId == "install-concurrent-01", ct));
        Assert.Equal(1, await verifyDb.InstallationRegistrations.AsNoTracking()
            .CountAsync(item => item.InstallationId == "install-concurrent-01" &&
                                item.Status == VendorInstallationRegistrationStatuses.Current, ct));
    }

    [Fact]
    public async Task PersianReviewReasons_ApproveAndRejectPersistOnRealSqlServer()
    {
        await using var fixture = await OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;
        using var vendorKey = VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey.CreateVendorKey();
        var now = DateTimeOffset.UtcNow;
        var audit = fixture.Provider.GetRequiredService<IVendorAuditWriter>();
        var service = new VendorInstallationRegistrationService(
            fixture.Db,
            new FixedSigner(vendorKey),
            audit,
            TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<VendorInstallationRegistrationService>.Instance);

        // Approve with a 100-character Persian reason: the audit metadata keeps Persian literal, so
        // the whole decision transaction must commit on real SQL Server (the regression this test
        // guards used to abort on the default \uXXXX encoder).
        var pendingApprove = NewRow("install-farsi-approve", "HardwareTpm", now,
            VendorInstallationRegistrationStatuses.PendingReview);
        fixture.Db.InstallationRegistrations.Add(pendingApprove);
        await fixture.Db.SaveChangesAsync(ct);

        var approveReason = new string('ر', 100);
        var approval = await service.DecidePendingReviewAsync(
            pendingApprove.Id, Guid.NewGuid(), "Approved", approveReason,
            Guid.NewGuid().ToString("D"), ct);
        Assert.True(approval.Succeeded, approval.ErrorCode);
        Assert.Equal(VendorInstallationRegistrationStatuses.Current, approval.Status);

        fixture.Db.ChangeTracker.Clear();
        var approvedRow = await fixture.Db.InstallationRegistrations.AsNoTracking()
            .SingleAsync(item => item.Id == pendingApprove.Id, ct);
        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, approvedRow.Decision);

        // Reject with the boundary length of 200 Persian characters.
        var pendingReject = NewRow("install-farsi-reject", "HardwareTpm", now,
            VendorInstallationRegistrationStatuses.PendingReview);
        fixture.Db.InstallationRegistrations.Add(pendingReject);
        await fixture.Db.SaveChangesAsync(ct);

        var rejectReason = new string('ن', 200);
        var rejection = await service.DecidePendingReviewAsync(
            pendingReject.Id, Guid.NewGuid(), "Rejected", rejectReason,
            Guid.NewGuid().ToString("D"), ct);
        Assert.True(rejection.Succeeded, rejection.ErrorCode);
        Assert.Equal(VendorInstallationRegistrationStatuses.Rejected, rejection.Status);

        // The audit chain really recorded both Persian reasons (Unicode-safe persistence).
        fixture.Db.ChangeTracker.Clear();
        var events = await fixture.Db.AuditEvents.AsNoTracking()
            .Where(item => item.ActionCode == "vendor.installation-registration.review-approved" ||
                           item.ActionCode == "vendor.installation-registration.review-rejected")
            .ToListAsync(ct);
        Assert.Contains(events, item => item.MetadataJson != null && item.MetadataJson.Contains(approveReason));
        Assert.Contains(events, item => item.MetadataJson != null && item.MetadataJson.Contains(rejectReason));
    }

    private static VendorInstallationRegistration NewRow(
        string installationId, string assurance, DateTimeOffset now, string status = VendorInstallationRegistrationStatuses.Current) => new()
    {
        Id = Guid.NewGuid(),
        CustomerReference = "customer-" + installationId,
        InstallationId = installationId,
        BaselineVersion = 1,
        Status = status,
        Decision = status == VendorInstallationRegistrationStatuses.PendingReview
            ? InstallationRegistrationContract.DecisionPendingReview
            : InstallationRegistrationContract.DecisionAccepted,
        VendorInstallationReference = "registration-" + Guid.NewGuid().ToString("N")[..12],
        KeyId = "key-" + installationId,
        KeyVersion = 1,
        PublicKeyFingerprintSha256 = new string('a', 64),
        AssuranceLevel = assurance,
        ProviderName = CustomerLicensing.WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
        MachineKind = "Dedicated",
        CloudProvider = null,
        HardwareProfileJson = "{}",
        HardwareProfileSha256 = new string('b', 64),
        SoftwareProfileJson = "{}",
        ProductCode = ProductCode,
        ProductVersion = "1.0.0",
        RequestId = Guid.NewGuid().ToString("N"),
        RegisteredAtUtc = now,
        UpdatedAtUtc = now,
    };

    private static InstallationRegistrationRequestEnvelope BuildSignedEnvelope(
        VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey customerKey,
        string installationId,
        DateTimeOffset now)
    {
        var hardware = CustomerRegistration.InstallationRegistrationProfileMapper.MapHardware(
            VendorCustomerInstallationRegistrationE2ETestSupport.DefaultFacts);
        var software = CustomerRegistration.InstallationRegistrationProfileMapper.MapSoftware(
            VendorCustomerInstallationRegistrationE2ETestSupport.DefaultFacts, "1.2.3");
        var request = new InstallationRegistrationRequest(
            SchemaVersion: InstallationRegistrationContract.CurrentSchemaVersion,
            RequestId: Guid.NewGuid().ToString("N"),
            Nonce: Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            CustomerReference: "customer-concurrent-01",
            InstallationId: installationId,
            ProductCode: ProductCode,
            ProductVersion: "1.2.3",
            CreatedAtUtc: now,
            Identity: new InstallationIdentityPublicMetadata(
                KeyId: customerKey.KeyId,
                KeyVersion: 1,
                ProviderName: customerKey.Metadata.ProviderName,
                AssuranceLevel: "HardwareTpm",
                PublicKeyFingerprintSha256: customerKey.Metadata.PublicKeyFingerprint,
                PublicKeySubjectPublicKeyInfoBase64: Convert.ToBase64String(
                    customerKey.Metadata.PublicKeySubjectPublicKeyInfo),
                OsInstallationMarkerDigestSha256: customerKey.Metadata.OsInstallationMarkerDigest),
            Hardware: hardware,
            Software: software);
        var json = InstallationRegistrationContract.SerializeRequest(request);
        return new InstallationRegistrationRequestEnvelope(
            FormatVersion: InstallationRegistrationContract.CurrentSchemaVersion,
            KeyId: customerKey.KeyId,
            Algorithm: LicenseAlgorithms.EcdsaP256Sha256,
            RequestJson: json,
            SignatureBase64: Convert.ToBase64String(customerKey.SignP1363(Encoding.UTF8.GetBytes(json))));
    }

    private sealed class FixedSigner(
        VendorCustomerInstallationRegistrationE2ETestSupport.TestSigningKey vendorKey) : ILicenseSigningProvider
    {
        public ValueTask<LicenseSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(LicenseSigningResult.Success(
                vendorKey.KeyId,
                LicenseAlgorithms.EcdsaP256Sha256,
                vendorKey.SignP1363(canonicalPayload.Span)));
    }

    private sealed class NoopAuditWriter : IVendorAuditWriter
    {
        public Task<VendorAuditWriteResult> AppendAsync(
            VendorAuditWriteRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new VendorAuditWriteResult(Guid.NewGuid(), "h", "p"));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public required ServiceProvider Provider { get; init; }
        public required AsyncServiceScope Scope { get; init; }
        public required VendorDbContext Db { get; init; }
        public required string ConnectionString { get; init; }

        public async Task SeedBindingAsync(string customerReference, string installationCode, DateTimeOffset now)
        {
            await VendorCustomerInstallationRegistrationE2ETestSupport.SeedTrustedBindingAsync(
                Db, customerReference, installationCode, now);
        }

        public async ValueTask DisposeAsync()
        {
            await Db.Database.EnsureDeletedAsync();
            await Scope.DisposeAsync();
            await Provider.DisposeAsync();
        }
    }

    private static async Task<Fixture?> OpenAsync()
    {
        var baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
        if (string.IsNullOrWhiteSpace(baseConnection))
        {
            const string message = "Set FARANO_VENDOR_TEST_SQLSERVER to a disposable local SQL Server.";
            if (Environment.GetEnvironmentVariable("FARANOU_REQUIRE_VENDOR_SQLSERVER") == "1") Assert.Fail(message);
            Assert.Skip(message);
            return null;
        }

        var connectionString = new SqlConnectionStringBuilder(baseConnection)
        {
            InitialCatalog = $"FaranouVendorRegistration_{Guid.NewGuid():N}"
        }.ConnectionString;
        var provider = VendorTestServiceProviderFactory.Create(connectionString);
        var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
        await db.Database.MigrateAsync(TestContext.Current.CancellationToken);
        return new Fixture
        {
            Provider = provider,
            Scope = scope,
            Db = db,
            ConnectionString = connectionString,
        };
    }
}
