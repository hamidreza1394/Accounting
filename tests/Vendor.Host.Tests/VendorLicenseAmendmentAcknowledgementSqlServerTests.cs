using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// SQL Server cycle for license amendment delivery and signed acknowledgement intake (#393,
/// S-B owner decision): delivery stamps a per-delivery nonce and the exact issued payload hash,
/// re-export is idempotent, only the first valid signed acknowledgement wins, exact signed
/// retries are idempotent and any invalid/untrusted/mismatched acknowledgement advances nothing.
/// </summary>
public sealed class VendorLicenseAmendmentAcknowledgementSqlServerTests
{
    private const string LicenseKeyId = "test-license-kid";
    private const string CustomerAckKeyId = "customer-ack-key-v1";
    private const string OtherAckKeyId = "customer-ack-key-v2";
    private const string CustomerReference = "CUSTOMER-ACK-TEST";
    private const string InstallationCode = "INSTALL-ACK-TEST";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task DeliveryStampsMetadataThenReExportReturnsIdenticalNonceWithoutRestamping()
    {
        await using var fixture = await AckFixture.OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;

        var first = await fixture.DeliverAsync();
        Assert.True(first.Succeeded, first.ErrorCode);
        Assert.NotNull(first.Delivery);
        Assert.False(first.Delivery!.Repeated);
        Assert.Equal(VendorLicenseAmendmentRequest.StatusDelivered, first.Delivery.Status);
        Assert.Equal(fixture.PayloadSha256, first.Delivery.PayloadSha256);
        Assert.Equal(2, first.Delivery.Sequence);
        Assert.True(VendorLicenseAmendmentAcknowledgementRules.IsDeliveryNonceShape(first.Delivery.Nonce));
        Assert.Equal(fixture.PayloadJson, first.Delivery.PayloadJson);

        var second = await fixture.DeliverAsync();
        Assert.True(second.Succeeded, second.ErrorCode);
        Assert.NotNull(second.Delivery);
        Assert.True(second.Delivery!.Repeated);
        // Re-export of the same packet is idempotent: same bytes, same nonce, no restamp.
        Assert.Equal(first.Delivery.Nonce, second.Delivery.Nonce);
        Assert.Equal(first.Delivery.PayloadJson, second.Delivery.PayloadJson);

        fixture.Db.ChangeTracker.Clear();
        var request = await fixture.Db.LicenseAmendmentRequests.AsNoTracking().SingleAsync(ct);
        Assert.Equal(VendorLicenseAmendmentRequest.StatusDelivered, request.Status);
        Assert.Equal(first.Delivery.Nonce, request.DeliveredNonce);
        Assert.Equal(fixture.PayloadSha256, request.DeliveredPayloadSha256);
        Assert.NotNull(request.DeliveredAtUtc);
        Assert.Null(request.AcknowledgementSha256);
        Assert.Single(await fixture.Db.AuditEvents.AsNoTracking()
            .Where(item => item.ActionCode == "vendor.amendment.delivered").ToListAsync(ct));
        Assert.Single(await fixture.Db.AuditEvents.AsNoTracking()
            .Where(item => item.ActionCode == "vendor.amendment.delivery-retried").ToListAsync(ct));
    }

    [Fact]
    public async Task DeliveryIsRefusedForStatesThatNeverHeldAnEnvelope()
    {
        await using var requested = await AckFixture.OpenAsync();
        if (requested is null) return;
        await requested.Db.Database.ExecuteSqlRawAsync(
            "UPDATE VendorLicenseAmendmentRequests SET Status = 'Requested' WHERE IssuedSequence = 2",
            TestContext.Current.CancellationToken);
        var requestedResult = await requested.DeliverAsync();
        Assert.False(requestedResult.Succeeded);
        Assert.Equal("amendment_not_deliverable", requestedResult.ErrorCode);

        await using var rejected = await AckFixture.OpenAsync();
        if (rejected is null) return;
        await rejected.Db.Database.ExecuteSqlRawAsync(
            "UPDATE VendorLicenseAmendmentRequests SET Status = 'Rejected', IssuedSequence = NULL WHERE IssuedSequence = 2",
            TestContext.Current.CancellationToken);
        var rejectedResult = await rejected.DeliverAsync();
        Assert.False(rejectedResult.Succeeded);
        Assert.Equal("amendment_not_deliverable", rejectedResult.ErrorCode);
    }

    [Fact]
    public async Task CorruptedStoredEnvelopeFailsDeliveryClosed()
    {
        await using var fixture = await AckFixture.OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;
        // A tampered payload hash must fail delivery: the exported bytes can no longer be
        // proven to be the envelope recorded at issuance.
        await fixture.Db.Database.ExecuteSqlRawAsync(
            "UPDATE VendorSignedLicenseEnvelopes SET PayloadSha256 = '" + new string('f', 64) + "' WHERE Sequence = 2", ct);

        var result = await fixture.DeliverAsync();
        Assert.False(result.Succeeded);
        Assert.Equal("amendment_envelope_invalid", result.ErrorCode);
        fixture.Db.ChangeTracker.Clear();
        var request = await fixture.Db.LicenseAmendmentRequests.AsNoTracking().SingleAsync(ct);
        Assert.Equal(VendorLicenseAmendmentRequest.StatusIssued, request.Status);
        Assert.Null(request.DeliveredAtUtc);
    }

    [Fact]
    public async Task ConcurrentDuplicateDeliveriesSerializeIntoOneStampPlusIdempotentReExport()
    {
        await using var fixture = await AckFixture.OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;

        // Mirrors the delivery endpoint's A3 read: UPDLOCK inside the caller's Serializable
        // transaction. A concurrent duplicate delivery blocks on the row lock until the first
        // delivery commits, then observes Delivered and answers as the idempotent re-export —
        // instead of deadlocking on two shared read locks or double-stamping the row.
        async Task<VendorLicenseAmendmentDeliveryResult> DeliverInOwnTransactionAsync()
        {
            var scope = fixture.Factory.Services.CreateAsyncScope();
            await using var owned = scope;
            var db = owned.ServiceProvider.GetRequiredService<VendorDbContext>();
            var service = owned.ServiceProvider.GetRequiredService<VendorLicenseAmendmentDeliveryService>();
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
            var request = await db.LicenseAmendmentRequests
                .FromSqlRaw("SELECT * FROM VendorLicenseAmendmentRequests WITH (UPDLOCK, ROWLOCK) WHERE Id = {0}",
                    fixture.AmendmentId)
                .SingleAsync(ct);
            var result = await service.DeliverAsync(request, Guid.NewGuid(), Guid.NewGuid().ToString("N"), ct);
            if (result.Succeeded) await tx.CommitAsync(ct);
            else await tx.RollbackAsync(ct);
            return result;
        }

        var results = await Task.WhenAll(
            Task.Run(DeliverInOwnTransactionAsync, ct),
            Task.Run(DeliverInOwnTransactionAsync, ct));

        Assert.All(results, result => Assert.True(result.Succeeded, result.ErrorCode));
        Assert.Equal(1, results.Count(result => !result.Delivery!.Repeated));
        Assert.Equal(1, results.Count(result => result.Delivery!.Repeated));
        Assert.Equal(results[0].Delivery!.Nonce, results[1].Delivery!.Nonce);

        fixture.Db.ChangeTracker.Clear();
        var request = await fixture.Db.LicenseAmendmentRequests.AsNoTracking().SingleAsync(ct);
        Assert.Equal(VendorLicenseAmendmentRequest.StatusDelivered, request.Status);
        Assert.Single(await fixture.Db.AuditEvents.AsNoTracking()
            .Where(item => item.ActionCode == "vendor.amendment.delivered").ToListAsync(ct));
        // The idempotent re-export commits its retried audit event, exactly like a sequential re-export.
        Assert.Single(await fixture.Db.AuditEvents.AsNoTracking()
            .Where(item => item.ActionCode == "vendor.amendment.delivery-retried").ToListAsync(ct));
    }

    [Fact]
    public async Task AcknowledgementKeyCannotBeReusedForAnotherInstallationOfTheSameCustomer()
    {
        await using var fixture = await AckFixture.OpenAsync("INSTALL-ACK-OTHER");
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;

        var delivery = await fixture.DeliverAsync();
        Assert.True(delivery.Succeeded, delivery.ErrorCode);

        using var response = await fixture.Client.PostAsJsonAsync(
            $"/api/vendor/license-amendment-requests/{fixture.AmendmentId:D}/acknowledgement",
            fixture.CreateAcknowledgement(delivery.Delivery!.Nonce, "Applied", fixture.ProcessedAtUtc, null),
            ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);

        fixture.Db.ChangeTracker.Clear();
        var request = await fixture.Db.LicenseAmendmentRequests.AsNoTracking().SingleAsync(ct);
        Assert.Equal(VendorLicenseAmendmentRequest.StatusDelivered, request.Status);
        Assert.Null(request.AcknowledgementSha256);
        Assert.Null(request.AcknowledgementResult);
        Assert.Empty(await fixture.Db.AuditEvents.AsNoTracking()
            .Where(item => item.ActionCode.StartsWith("vendor.amendment.acknowledgement-"))
            .ToListAsync(ct));
    }

    [Fact]
    public async Task SignedAppliedAcknowledgementMarksAppliedAndExactRetryIsIdempotent()
    {
        await using var fixture = await AckFixture.OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;
        var delivery = await fixture.DeliverAsync();
        Assert.True(delivery.Succeeded, delivery.ErrorCode);
        var nonce = delivery.Delivery!.Nonce;

        var appliedEnvelope = fixture.CreateAcknowledgement(
            nonce, "Applied", fixture.ProcessedAtUtc, null);
        using (var response = await fixture.Client.PostAsJsonAsync(
                   $"/api/vendor/license-amendment-requests/{fixture.AmendmentId:D}/acknowledgement",
                   appliedEnvelope, ct))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<StatusBody>(ct);
            Assert.NotNull(body);
            Assert.Equal(VendorLicenseAmendmentRequest.StatusApplied, body!.Status);
            Assert.False(body.Repeated);
            Assert.True(response.Headers.CacheControl?.NoStore);
        }

        // The exact signed retry is idempotent and never rewrites the customer health stamp.
        using (var retry = await fixture.Client.PostAsJsonAsync(
                   $"/api/vendor/license-amendment-requests/{fixture.AmendmentId:D}/acknowledgement",
                   appliedEnvelope, ct))
        {
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
            var body = await retry.Content.ReadFromJsonAsync<StatusBody>(ct);
            Assert.NotNull(body);
            Assert.True(body!.Repeated);
        }

        fixture.Db.ChangeTracker.Clear();
        var request = await fixture.Db.LicenseAmendmentRequests.AsNoTracking().SingleAsync(ct);
        Assert.Equal(VendorLicenseAmendmentRequest.StatusApplied, request.Status);
        Assert.Equal("Applied", request.AcknowledgementResult);
        Assert.Equal(CustomerAckKeyId, request.AcknowledgementKeyId);
        Assert.Null(request.AcknowledgementErrorCode);
        Assert.NotNull(request.CustomerProcessedAtUtc);
        Assert.NotNull(request.AcknowledgedAtUtc);
        Assert.Null(request.FailureCode);
        Assert.Single(await fixture.Db.AuditEvents.AsNoTracking()
            .Where(item => item.ActionCode == "vendor.amendment.acknowledgement-confirmed").ToListAsync(ct));
        // The exact signed retry appends the retried audit event by design (same as the
        // provisioning acknowledgement intake) and never rewrites the first result.
        Assert.Single(await fixture.Db.AuditEvents.AsNoTracking()
            .Where(item => item.ActionCode == "vendor.amendment.acknowledgement-retried").ToListAsync(ct));
    }

    [Fact]
    public async Task ConflictingSignedAcknowledgementIsRejectedAndKeepsTheFirstResult()
    {
        await using var fixture = await AckFixture.OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;
        var delivery = await fixture.DeliverAsync();
        Assert.True(delivery.Succeeded, delivery.ErrorCode);

        using (var first = await fixture.Client.PostAsJsonAsync(
                   $"/api/vendor/license-amendment-requests/{fixture.AmendmentId:D}/acknowledgement",
                   fixture.CreateAcknowledgement(delivery.Delivery!.Nonce, "Applied", fixture.ProcessedAtUtc, null), ct))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        // A different signed outcome (same trust key, different result) cannot overwrite the
        // first acknowledgement: the amendment stays Applied.
        using (var conflict = await fixture.Client.PostAsJsonAsync(
                   $"/api/vendor/license-amendment-requests/{fixture.AmendmentId:D}/acknowledgement",
                   fixture.CreateAcknowledgement(delivery.Delivery.Nonce, "Rejected", fixture.ProcessedAtUtc,
                       "license_sequence_replay_or_downgrade"), ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        }

        fixture.Db.ChangeTracker.Clear();
        var request = await fixture.Db.LicenseAmendmentRequests.AsNoTracking().SingleAsync(ct);
        Assert.Equal(VendorLicenseAmendmentRequest.StatusApplied, request.Status);
        Assert.Equal("Applied", request.AcknowledgementResult);
    }

    [Fact]
    public async Task InvalidOrUntrustedOrMismatchedAcknowledgementNeverAdvancesState()
    {
        await using var fixture = await AckFixture.OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;
        var delivery = await fixture.DeliverAsync();
        Assert.True(delivery.Succeeded, delivery.ErrorCode);
        var route = $"/api/vendor/license-amendment-requests/{fixture.AmendmentId:D}/acknowledgement";

        // Not delivered yet: the endpoint refuses before any signature validation.
        await using var undelivered = await AckFixture.OpenAsync();
        if (undelivered is null) return;
        using (var notDelivered = await undelivered.Client.PostAsJsonAsync(
                   $"/api/vendor/license-amendment-requests/{undelivered.AmendmentId:D}/acknowledgement",
                   undelivered.CreateAcknowledgement(new string('a', 64), "Applied", undelivered.ProcessedAtUtc, null), ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, notDelivered.StatusCode);
        }
        undelivered.Db.ChangeTracker.Clear();
        var undeliveredRequest = await undelivered.Db.LicenseAmendmentRequests.AsNoTracking().SingleAsync(ct);
        Assert.Equal(VendorLicenseAmendmentRequest.StatusIssued, undeliveredRequest.Status);
        Assert.Null(undeliveredRequest.AcknowledgementSha256);

        // Untrusted key: rejected before any state is read (fail-closed trust store).
        using (var untrusted = await fixture.Client.PostAsJsonAsync(route, new CustomerProvisioningAcknowledgementEnvelope(
                   1, "unconfigured-customer-key", LicenseAlgorithms.EcdsaP256Sha256,
                   "{}", Convert.ToBase64String(new byte[64])), ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, untrusted.StatusCode);
        }

        // Signature over the wrong nonce (delivery binding mismatch) — 400, state unchanged.
        using (var mismatch = await fixture.Client.PostAsJsonAsync(route,
                   fixture.CreateAcknowledgement(new string('9', 64), "Applied", fixture.ProcessedAtUtc, null), ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
        }

        // Customer rejection with a non-allowlisted code: fail closed, nothing recorded.
        using (var unapprovedCode = await fixture.Client.PostAsJsonAsync(route,
                   fixture.CreateAcknowledgement(delivery.Delivery!.Nonce, "Rejected", fixture.ProcessedAtUtc,
                       "SqlException: database unavailable for admin@example.com"), ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unapprovedCode.StatusCode);
        }

        fixture.Db.ChangeTracker.Clear();
        var request = await fixture.Db.LicenseAmendmentRequests.AsNoTracking().SingleAsync(ct);
        Assert.Equal(VendorLicenseAmendmentRequest.StatusDelivered, request.Status);
        Assert.Null(request.AcknowledgementSha256);
        Assert.Null(request.AcknowledgementResult);
        Assert.Null(request.FailureCode);
        Assert.Empty(await fixture.Db.AuditEvents.AsNoTracking()
            .Where(item => Microsoft.EntityFrameworkCore.EF.Functions.Like(
                item.ActionCode, "vendor.amendment.acknowledgement-%"))
            .ToListAsync(ct));
    }

    [Fact]
    public async Task CustomerRejectedAcknowledgementIsATerminalRejection()
    {
        await using var fixture = await AckFixture.OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;
        var delivery = await fixture.DeliverAsync();
        Assert.True(delivery.Succeeded, delivery.ErrorCode);

        using (var response = await fixture.Client.PostAsJsonAsync(
                   $"/api/vendor/license-amendment-requests/{fixture.AmendmentId:D}/acknowledgement",
                   fixture.CreateAcknowledgement(delivery.Delivery!.Nonce, "Rejected", fixture.ProcessedAtUtc,
                       "license_sequence_replay_or_downgrade"), ct))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        fixture.Db.ChangeTracker.Clear();
        var request = await fixture.Db.LicenseAmendmentRequests.AsNoTracking().SingleAsync(ct);
        Assert.Equal(VendorLicenseAmendmentRequest.StatusRejected, request.Status);
        Assert.Equal("Rejected", request.AcknowledgementResult);
        Assert.Equal("license_sequence_replay_or_downgrade", request.AcknowledgementErrorCode);
        Assert.Equal("amendment_ack_rejected", request.FailureCode);
        Assert.Single(await fixture.Db.AuditEvents.AsNoTracking()
            .Where(item => item.ActionCode == "vendor.amendment.acknowledgement-rejected").ToListAsync(ct));
    }

    [Fact]
    public async Task ADeliveredAmendmentStillBlocksASecondActiveRequestForTheSameLine()
    {
        await using var fixture = await AckFixture.OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;
        var delivery = await fixture.DeliverAsync();
        Assert.True(delivery.Succeeded, delivery.ErrorCode);

        fixture.Db.ChangeTracker.Clear();
        var original = await fixture.Db.LicenseAmendmentRequests.AsNoTracking().SingleAsync(ct);
        // Terminal states no longer block; Delivered does. Try to insert a second active request.
        var second = new VendorLicenseAmendmentRequest
        {
            Id = Guid.NewGuid(),
            OrderId = original.OrderId,
            OrderLineId = original.OrderLineId,
            CustomerId = original.CustomerId,
            LicenseId = original.LicenseId,
            Kind = original.Kind,
            Status = VendorLicenseAmendmentRequest.StatusRequested,
            RequestedByUserId = Guid.NewGuid(),
            CreatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        fixture.Db.LicenseAmendmentRequests.Add(second);
        // The filtered unique index (one active request per line) must be the rejection reason:
        // a duplicate-key SqlException (2601/2627), not an unrelated database failure such as a
        // timeout that would pass even if the migration no longer indexed Delivered rows.
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => fixture.Db.SaveChangesAsync(ct));
        var sqlException = Assert.IsType<SqlException>(exception.InnerException);
        Assert.True(
            sqlException.Number is 2601 or 2627,
            $"Expected a duplicate-key failure (2601/2627) but got {sqlException.Number}: {sqlException.Message}");
    }

    [Fact]
    public async Task AcknowledgementKeyNotMappedToTheCustomersRequestIsRejectedWithoutStateChange()
    {
        await using var fixture = await AckFixture.OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;
        var delivery = await fixture.DeliverAsync();
        Assert.True(delivery.Succeeded, delivery.ErrorCode);

        // Validly signed by a trusted key that is scoped to a DIFFERENT customer: the amendment
        // acknowledgement intake fails closed (401) — one customer's key can never acknowledge
        // another customer's amendment — and nothing advances.
        using (var response = await fixture.Client.PostAsJsonAsync(
                   $"/api/vendor/license-amendment-requests/{fixture.AmendmentId:D}/acknowledgement",
                   fixture.CreateAcknowledgementWithOtherKey(
                       delivery.Delivery!.Nonce, "Applied", fixture.ProcessedAtUtc, null), ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        fixture.Db.ChangeTracker.Clear();
        var request = await fixture.Db.LicenseAmendmentRequests.AsNoTracking().SingleAsync(ct);
        Assert.Equal(VendorLicenseAmendmentRequest.StatusDelivered, request.Status);
        Assert.Null(request.AcknowledgementSha256);
        Assert.Null(request.AcknowledgementResult);
        Assert.Empty(await fixture.Db.AuditEvents.AsNoTracking()
            .Where(item => EF.Functions.Like(item.ActionCode, "vendor.amendment.acknowledgement-%"))
            .ToListAsync(ct));
    }

    [Fact]
    public async Task AcknowledgementBindsToTheDeliveryTimeIdentifiersNotTheLiveRows()
    {
        await using var fixture = await AckFixture.OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;
        var delivery = await fixture.DeliverAsync();
        Assert.True(delivery.Succeeded, delivery.ErrorCode);

        // The customer and installation identifiers are edited AFTER delivery (the update
        // endpoints allow both): the queued offline ACK carries the delivery-time values and
        // must still validate — the binding is to what was delivered, not to the live rows.
        await fixture.Db.Database.ExecuteSqlRawAsync(
            "UPDATE VendorCustomers SET CustomerNumber = 'CUSTOMER-ACK-TEST-RENAMED', UpdatedAtUtc = SYSUTCDATETIME()", ct);
        await fixture.Db.Database.ExecuteSqlRawAsync(
            "UPDATE VendorInstallations SET InstallationCode = 'INSTALL-ACK-TEST-RENAMED', Name = N'Renamed installation'", ct);

        using (var response = await fixture.Client.PostAsJsonAsync(
                   $"/api/vendor/license-amendment-requests/{fixture.AmendmentId:D}/acknowledgement",
                   fixture.CreateAcknowledgement(delivery.Delivery!.Nonce, "Applied", fixture.ProcessedAtUtc, null), ct))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        fixture.Db.ChangeTracker.Clear();
        var request = await fixture.Db.LicenseAmendmentRequests.AsNoTracking().SingleAsync(ct);
        Assert.Equal(VendorLicenseAmendmentRequest.StatusApplied, request.Status);
        Assert.Equal("CUSTOMER-ACK-TEST", request.DeliveredCustomerNumber);
        Assert.Equal("INSTALL-ACK-TEST", request.DeliveredInstallationCode);
    }

    [Fact]
    public async Task UnverifiedRetrySubmissionIsRejectedWithoutARetriedAuditEvent()
    {
        await using var fixture = await AckFixture.OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;
        var delivery = await fixture.DeliverAsync();
        Assert.True(delivery.Succeeded, delivery.ErrorCode);

        using (var first = await fixture.Client.PostAsJsonAsync(
                   $"/api/vendor/license-amendment-requests/{fixture.AmendmentId:D}/acknowledgement",
                   fixture.CreateAcknowledgement(delivery.Delivery!.Nonce, "Applied", fixture.ProcessedAtUtc, null), ct))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        // Same ACK bytes and key id (so the replay digest matches the stored one) but an INVALID
        // signature: the retry branch verifies the signature first — no retried audit event, no
        // 200, and the stored outcome stays untouched.
        using (var unverified = await fixture.Client.PostAsJsonAsync(
                   $"/api/vendor/license-amendment-requests/{fixture.AmendmentId:D}/acknowledgement",
                   fixture.CreateAcknowledgementWithInvalidSignature(
                       delivery.Delivery.Nonce, "Applied", fixture.ProcessedAtUtc, null), ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unverified.StatusCode);
        }

        fixture.Db.ChangeTracker.Clear();
        var request = await fixture.Db.LicenseAmendmentRequests.AsNoTracking().SingleAsync(ct);
        Assert.Equal(VendorLicenseAmendmentRequest.StatusApplied, request.Status);
        Assert.Single(await fixture.Db.AuditEvents.AsNoTracking()
            .Where(item => item.ActionCode == "vendor.amendment.acknowledgement-confirmed").ToListAsync(ct));
        Assert.Empty(await fixture.Db.AuditEvents.AsNoTracking()
            .Where(item => item.ActionCode == "vendor.amendment.acknowledgement-retried").ToListAsync(ct));
    }

    private sealed record StatusBody(string Status, bool Repeated);
    /// <summary>Self-contained disposable database fixture seeded directly through VendorDbContext.</summary>
    private sealed class AckFixture : IAsyncDisposable
    {
        public WebApplicationFactory<Program> Factory { get; private set; } = null!;
        public HttpClient Client { get; private set; } = null!;
        public IServiceScope Scope { get; private set; } = null!;
        public VendorDbContext Db { get; private set; } = null!;
        public Guid CustomerId { get; private set; }
        public Guid InstallationId { get; private set; }
        public Guid LicenseId { get; private set; }
        public Guid AmendmentId { get; private set; }
        public Guid OrderLineId { get; private set; }
        public string InstallationCode { get; private set; } = string.Empty;
        public string PayloadJson { get; private set; } = string.Empty;
        public string PayloadSha256 { get; private set; } = string.Empty;
        public DateTimeOffset ProcessedAtUtc { get; private set; }
        private ECDsa SigningKey { get; set; } = null!;
        private ECDsa OtherSigningKey { get; set; } = null!;
        private string TestConnectionString { get; set; } = string.Empty;
        private string DatabaseName { get; set; } = string.Empty;
        private string AdminConnectionString { get; set; } = string.Empty;

        public async Task<VendorLicenseAmendmentDeliveryResult> DeliverAsync()
        {
            var service = Scope.ServiceProvider.GetRequiredService<VendorLicenseAmendmentDeliveryService>();
            await using var tx = await Db.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
            try
            {
                var request = await Db.LicenseAmendmentRequests.SingleAsync(
                    item => item.Id == AmendmentId, TestContext.Current.CancellationToken);
                var result = await service.DeliverAsync(
                    request, Guid.NewGuid(), Guid.NewGuid().ToString("N"), TestContext.Current.CancellationToken);
                if (result.Succeeded) await tx.CommitAsync(TestContext.Current.CancellationToken);
                else await tx.RollbackAsync(TestContext.Current.CancellationToken);
                return result;
            }
            catch
            {
                await tx.RollbackAsync(TestContext.Current.CancellationToken);
                throw;
            }
        }

        public CustomerProvisioningAcknowledgementEnvelope CreateAcknowledgement(
            string nonce, string result, DateTimeOffset processedAtUtc, string? errorCode)
        {
            var acknowledgement = new CustomerProvisioningAcknowledgement(
                1, AmendmentId.ToString("D"), nonce, PayloadSha256, CustomerReference,
                this.InstallationCode, result, processedAtUtc, errorCode);
            var json = CustomerProvisioningAcknowledgementValidator.Serialize(acknowledgement);
            var signature = SigningKey.SignData(
                Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return new CustomerProvisioningAcknowledgementEnvelope(
                1, CustomerAckKeyId, LicenseAlgorithms.EcdsaP256Sha256, json,
                Convert.ToBase64String(signature));
        }

        /// <summary>A validly signed ACK using the second trust key, scoped to ANOTHER customer.</summary>
        public CustomerProvisioningAcknowledgementEnvelope CreateAcknowledgementWithOtherKey(
            string nonce, string result, DateTimeOffset processedAtUtc, string? errorCode)
        {
            var acknowledgement = new CustomerProvisioningAcknowledgement(
                1, AmendmentId.ToString("D"), nonce, PayloadSha256, CustomerReference,
                this.InstallationCode, result, processedAtUtc, errorCode);
            var json = CustomerProvisioningAcknowledgementValidator.Serialize(acknowledgement);
            var signature = OtherSigningKey.SignData(
                Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return new CustomerProvisioningAcknowledgementEnvelope(
                1, OtherAckKeyId, LicenseAlgorithms.EcdsaP256Sha256, json,
                Convert.ToBase64String(signature));
        }

        /// <summary>An ACK whose bytes match the accepted one but whose signature does not verify.</summary>
        public CustomerProvisioningAcknowledgementEnvelope CreateAcknowledgementWithInvalidSignature(
            string nonce, string result, DateTimeOffset processedAtUtc, string? errorCode)
        {
            var acknowledgement = new CustomerProvisioningAcknowledgement(
                1, AmendmentId.ToString("D"), nonce, PayloadSha256, CustomerReference,
                this.InstallationCode, result, processedAtUtc, errorCode);
            var json = CustomerProvisioningAcknowledgementValidator.Serialize(acknowledgement);
            return new CustomerProvisioningAcknowledgementEnvelope(
                1, CustomerAckKeyId, LicenseAlgorithms.EcdsaP256Sha256, json,
                Convert.ToBase64String(new byte[64]));
        }

        public static async Task<AckFixture?> OpenAsync(string installationCode = VendorLicenseAmendmentAcknowledgementSqlServerTests.InstallationCode)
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

            var now = DateTimeOffset.UtcNow;
            var databaseName = "FaranouVendorAmendAck_" + Guid.NewGuid().ToString("N");
            var adminConnectionString = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" }.ConnectionString;
            var testConnectionString = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
            await using (var adminConnection = new SqlConnection(adminConnectionString))
            {
                await adminConnection.OpenAsync(TestContext.Current.CancellationToken);
                await using var createDatabase = adminConnection.CreateCommand();
                createDatabase.CommandText = $"CREATE DATABASE [{databaseName}]";
                await createDatabase.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }

            var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var otherSigningKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var payloadJson = JsonSerializer.Serialize(new
            {
                licenseId = Guid.NewGuid().ToString("D"),
                sequence = 2,
                formatVersion = LicenseAlgorithms.CurrentFormatVersion
            }, WebJson);
            var payloadSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payloadJson))).ToLowerInvariant();

            try
            {
                var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
                {
                    webHost.ConfigureAppConfiguration((_, configuration) =>
                        configuration.AddInMemoryCollection(new Dictionary<string, string?>
                        {
                            ["ConnectionStrings:VendorDb"] = testConnectionString,
                            ["ProvisioningAcknowledgementTrust:Keys:0:KeyId"] = CustomerAckKeyId,
                            ["ProvisioningAcknowledgementTrust:Keys:0:PublicKeySubjectPublicKeyInfoBase64"] =
                                Convert.ToBase64String(signingKey.ExportSubjectPublicKeyInfo()),
                            ["ProvisioningAcknowledgementTrust:Keys:0:Revoked"] = "false",
                            // Both provisioning and amendment ACKs require an exact customer/installation pair.
                            ["ProvisioningAcknowledgementTrust:Keys:0:AllowedInstallations:0:CustomerReference"] = CustomerReference,
                            ["ProvisioningAcknowledgementTrust:Keys:0:AllowedInstallations:0:InstallationCode"] = VendorLicenseAmendmentAcknowledgementSqlServerTests.InstallationCode,
                            ["ProvisioningAcknowledgementTrust:Keys:1:KeyId"] = OtherAckKeyId,
                            ["ProvisioningAcknowledgementTrust:Keys:1:PublicKeySubjectPublicKeyInfoBase64"] =
                                Convert.ToBase64String(otherSigningKey.ExportSubjectPublicKeyInfo()),
                            ["ProvisioningAcknowledgementTrust:Keys:1:Revoked"] = "false",
                            ["ProvisioningAcknowledgementTrust:Keys:1:AllowedInstallations:0:CustomerReference"] = "OTHER-CUSTOMER",
                            ["ProvisioningAcknowledgementTrust:Keys:1:AllowedInstallations:0:InstallationCode"] = "OTHER-INSTALLATION"
                        }));
                });

                AsyncServiceScope scope = default;
                var scopeCreated = false;
                try
                {
                    scope = factory.Services.CreateAsyncScope();
                    scopeCreated = true;
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                await db.Database.MigrateAsync(TestContext.Current.CancellationToken);

                var customer = new VendorCustomer
                {
                    Id = Guid.NewGuid(), CustomerNumber = CustomerReference,
                    LegalName = "Amendment acknowledgement test", DisplayName = "Amendment ACK test",
                    Status = "Active", CreatedAtUtc = now, UpdatedAtUtc = now
                };
                var installation = new VendorInstallation
                {
                    Id = Guid.NewGuid(), CustomerId = customer.Id, Customer = customer,
                    InstallationCode = installationCode, Name = "Test installation",
                    Environment = "Test", Status = "Active", CreatedAtUtc = now
                };
                var license = new VendorLicense
                {
                    Id = Guid.NewGuid(), CustomerId = customer.Id, Customer = customer,
                    InstallationId = installation.Id, Installation = installation,
                    LicenseNumber = $"L-{Guid.NewGuid():N}"[..14], ProductCode = "addon.company.seat",
                    Status = "Issued", LicenseKind = LicensePayload.KindPerpetual, MaxCompanies = 5,
                    SubsystemsJson = "[\"finance\"]", GraceDays = 30, LastIssuedSequence = 2,
                    ValidFromUtc = now.AddMinutes(-1), CreatedAtUtc = now
                };
                var order = new VendorSalesOrder
                {
                    Id = Guid.NewGuid(), CustomerId = customer.Id, Customer = customer,
                    OrderNumber = $"O-{Guid.NewGuid():N}"[..14], TotalAmount = 100m,
                    CurrencyCode = "EUR", CreatedAtUtc = now
                };
                var orderLine = new VendorSalesOrderLine
                {
                    Id = Guid.NewGuid(), OrderId = order.Id, Order = order,
                    ProductCode = "addon.company.seat", Description = "additional companies",
                    Quantity = 1, UnitAmount = 100m, LineAmount = 100m, LicenseId = license.Id,
                    CreatedAtUtc = now
                };
                var envelopeJson = JsonSerializer.Serialize(
                    new LicenseEnvelope(
                        LicenseAlgorithms.CurrentFormatVersion, LicenseKeyId,
                        LicenseAlgorithms.EcdsaP256Sha256, payloadJson,
                        Convert.ToBase64String(new byte[64])),
                    WebJson);
                var amendment = new VendorLicenseAmendmentRequest
                {
                    Id = Guid.NewGuid(), OrderId = order.Id, Order = order,
                    OrderLineId = orderLine.Id, OrderLine = orderLine,
                    CustomerId = customer.Id, Customer = customer,
                    LicenseId = license.Id, License = license,
                    Kind = VendorLicenseAmendmentRequest.KindMaxCompanies,
                    RequestedMaxCompanies = 8, Status = VendorLicenseAmendmentRequest.StatusIssued,
                    RequestedByUserId = Guid.NewGuid(), IssuedSequence = 2,
                    CreatedAtUtc = now, UpdatedAtUtc = now
                };
                db.AddRange(customer, installation, license, order, orderLine);
                db.SignedLicenseEnvelopes.Add(new VendorSignedLicenseEnvelope
                {
                    Id = Guid.NewGuid(), LicenseId = license.Id, Sequence = 2,
                    KeyId = LicenseKeyId, Algorithm = LicenseAlgorithms.EcdsaP256Sha256,
                    EnvelopeJson = envelopeJson, PayloadSha256 = payloadSha256, CreatedAtUtc = now
                });
                db.LicenseAmendmentRequests.Add(amendment);
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
                db.ChangeTracker.Clear();

                return new AckFixture
                {
                    Factory = factory,
                    Client = factory.CreateClient(),
                    Scope = scope,
                    Db = db,
                    CustomerId = customer.Id,
                    InstallationId = installation.Id,
                    LicenseId = license.Id,
                    AmendmentId = amendment.Id,
                    OrderLineId = orderLine.Id,
                    InstallationCode = installationCode,
                    PayloadJson = payloadJson,
                    PayloadSha256 = payloadSha256,
                    ProcessedAtUtc = DateTimeOffset.UtcNow,
                    SigningKey = signingKey,
                    OtherSigningKey = otherSigningKey,
                    TestConnectionString = testConnectionString,
                    DatabaseName = databaseName,
                    AdminConnectionString = adminConnectionString
                };
                }
                catch
                {
                    // Setup failed after the database was created: release every owned resource
                    // (scope, factory) and drop the disposable database before surfacing the
                    // original setup exception.
                    if (scopeCreated) await scope.DisposeAsync();
                    await factory.DisposeAsync();
                    await DropDatabaseAsync(adminConnectionString, databaseName);
                    throw;
                }
            }
            catch
            {
                signingKey.Dispose();
                otherSigningKey.Dispose();
                throw;
            }
        }

        private static async Task DropDatabaseAsync(string adminConnectionString, string databaseName)
        {
            try
            {
                await using var adminConnection = new SqlConnection(adminConnectionString);
                await adminConnection.OpenAsync(CancellationToken.None);
                await using var drop = adminConnection.CreateCommand();
                drop.CommandText = $"IF EXISTS (SELECT 1 FROM sys.databases WHERE name = N'{databaseName}') DROP DATABASE [{databaseName}]";
                await drop.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch
            {
                // The disposable test database is best-effort cleanup; CI tears the container down.
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            Scope.Dispose();
            await Factory.DisposeAsync();
            SigningKey.Dispose();
            OtherSigningKey.Dispose();
            // Disposing the EF context returns its SQL connections to the pool with potentially
            // live sessions; release the fixture's pool so DROP DATABASE cannot be rejected, and
            // run the cleanup on a token independent of a possibly-cancelled test.
            SqlConnection.ClearPool(new SqlConnection(TestConnectionString));
            await DropDatabaseAsync(AdminConnectionString, DatabaseName);
        }
    }
}
