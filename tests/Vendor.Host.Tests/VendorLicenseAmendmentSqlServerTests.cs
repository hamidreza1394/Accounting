using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// D-108/D-109 SQL Server cycle for explicit license amendment requests: an issued license is
/// amended through the official builder from its latest signature-verified envelope, signed by
/// the existing fail-closed signer as the next sequence of the same LicenseId, with full rollback
/// on audit failure. Payment state is never consulted during issuance.
/// </summary>
public sealed class VendorLicenseAmendmentSqlServerTests
{
    private const string TestKeyId = "test-kid";

    // The v3 subject-entitlements migration is no longer necessarily the newest one: migrations
    // added after it (for example the installation registration baseline) must not change what
    // these round-trip tests cover, so they locate the v3 migration explicitly instead of
    // assuming it is applied[^1].
    private const string V3SubjectEntitlementsMigrationId = "20261208000000_VendorV3SubjectEntitlements";

    [Fact]
    public async Task ApprovedAmendmentRebuildsCandidateFromVerifiedEnvelopeAndIssuesNextSequence()
    {
        await using var fixture = await AmendmentFixture.OpenAsync();
        if (fixture is null) return;
        await fixture.IssueBaseLicenseAsync();
        // No payment row at all: D-108 §1 — payment state never gates the amendment cycle.
        await fixture.SeedPurchasedLineAsync(productCode: "addon.company.seat");
        await fixture.SeedAmendmentRequestAsync(VendorLicenseAmendmentRequest.KindMaxCompanies, requestedMaxCompanies: 8);

        var result = await fixture.IssueAmendmentAsync();

        Assert.True(result.Succeeded, result.ErrorCode);
        fixture.Db.ChangeTracker.Clear();
        var license = await fixture.Db.Licenses.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, license.LastIssuedSequence);
        var envelopes = await fixture.Db.SignedLicenseEnvelopes.AsNoTracking()
            .OrderBy(item => item.Sequence).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, envelopes.Count);
        Assert.Equal(2, envelopes[1].Sequence);
        var envelope = JsonSerializer.Deserialize<LicenseEnvelope>(envelopes[1].EnvelopeJson)!;
        Assert.True(CanonicalJson.TryParsePayload(envelope.PayloadJson, out var payload, out _));
        Assert.Equal(8, payload!.Limits.MaxCompanies);
        Assert.Equal(1, payload.CompanyEntitlements!.Count); // v2 payload keeps every other entitlement untouched
        var request = await fixture.Db.LicenseAmendmentRequests.AsNoTracking()
            .SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(VendorLicenseAmendmentRequest.StatusIssued, request.Status);
        Assert.NotNull(request.ApprovalRequestId);
        var approval = await fixture.Db.ApprovalRequests.AsNoTracking()
            .SingleAsync(item => item.ResourceType == "licenseAmendment" && item.ResourceId == request.Id,
                TestContext.Current.CancellationToken);
        Assert.Equal("Approved", approval.Status);
        var audits = await fixture.Db.AuditEvents.AsNoTracking()
            .Where(item => item.ActionCode == "vendor.amendment.issued").ToListAsync(TestContext.Current.CancellationToken);
        Assert.Single(audits);
    }

    [Fact]
    public async Task V3AmendmentRejectsStaleBaseAndHashMismatchThenHitsReadinessGateWithoutSigning()
    {
        await using var fixture = await AmendmentFixture.OpenAsync();
        if (fixture is null) return;
        await fixture.IssueBaseLicenseAsync();
        var ct = TestContext.Current.CancellationToken;
        var db = fixture.Db;
        var license = await db.Licenses.SingleAsync(item => item.Id == fixture.LicenseId, ct);
        var installationId = license.InstallationId!.Value;
        var subject = new VendorLicenseSubject
        {
            Id = Guid.NewGuid(), CustomerId = fixture.CustomerId, SubjectReference = "sql-subject-0002",
            SubjectKind = LicenseSubjectKinds.Individual, Descriptor = "Individual", Status = "Active",
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
        db.LicenseSubjects.Add(subject);
        var payload = new LicensePayload(3, license.Id.ToString("D"), installationId.ToString("D"),
            license.ProductCode, LicensePayload.KindPerpetual, DateTimeOffset.UtcNow, license.ValidFromUtc,
            null, 0, 2, new LicenseLimits(5, []))
        {
            DeploymentModel = LicenseDeploymentModels.Dedicated,
            Subjects = [new LicenseSubjectEntitlement(subject.SubjectReference, LicenseSubjectKinds.Individual, [], [], [])],
            CompanyEntitlements = []
        };
        Assert.Empty(LicensePayloadV3Validation.ValidatePayloadV3(payload));
        var creation = await fixture.Factory.CreateAsync(payload, ct);
        Assert.True(creation.Succeeded, creation.ErrorCode);
        var envelope = creation.Envelope!;
        db.SignedLicenseEnvelopes.Add(new VendorSignedLicenseEnvelope
        {
            Id = Guid.NewGuid(), LicenseId = license.Id, Sequence = 2, KeyId = envelope.Kid,
            Algorithm = envelope.Algorithm, EnvelopeJson = JsonSerializer.Serialize(envelope),
            PayloadSha256 = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(envelope.PayloadJson))).ToLowerInvariant(),
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
                license.LastIssuedSequence = payload.Sequence;
                license.Status = "Issued";
                license.ProductCode = payload.ProductCode;
                license.LicenseKind = payload.LicenseKind;
                license.GraceDays = payload.GraceDays;
                license.MaxCompanies = payload.Limits.MaxCompanies;
                license.ValidFromUtc = payload.NotBeforeUtc!.Value;
                license.ValidUntilUtc = payload.ExpiresAtUtc;
                await db.SaveChangesAsync(ct);
        await fixture.SeedPurchasedLineAsync(productCode: "addon.company.seat");
        db.ChangeTracker.Clear();

        var body = new CreateVendorLicenseAmendmentRequest(fixture.OrderLineId!.Value, license.Id,
            VendorLicenseAmendmentRequest.KindV3Entitlements, null, null, null, 2, "Add individual scope", null,
            new VendorV3AmendmentEntitlements(5, null,
                [new VendorSubjectDraftInput(subject.SubjectReference, LicenseSubjectKinds.Individual,
                    subject.Descriptor, [], [], [])], []));
        var transient = new VendorLicenseAmendmentRequest
        {
            CustomerId = fixture.CustomerId, LicenseId = license.Id,
            Kind = VendorLicenseAmendmentRequest.KindV3Entitlements
        };
        var service = fixture.CreateService(failAudit: false);
        var prepared = await service.PrepareV3RequestAsync(body, transient, ct);
        Assert.Null(prepared.Error);
        Assert.NotNull(prepared.SnapshotJson);
        Assert.NotNull(prepared.BasePayloadSha256);

        var stale = body with { BaseSequence = 1 };
        var staleResult = await service.PrepareV3RequestAsync(stale, transient, ct);
        Assert.Equal("amendment_base_sequence_stale", staleResult.Error);

        var request = new VendorLicenseAmendmentRequest
        {
            Id = Guid.NewGuid(), OrderId = fixture.OrderId!.Value, OrderLineId = fixture.OrderLineId!.Value,
            CustomerId = fixture.CustomerId, LicenseId = license.Id,
            Kind = VendorLicenseAmendmentRequest.KindV3Entitlements,
            Status = VendorLicenseAmendmentRequest.StatusPendingApproval,
            BaseSequence = 2, BasePayloadSha256 = new string('0', 64),
            RequestedEntitlementsJson = prepared.SnapshotJson, Reason = "Add individual scope",
            RequestedByUserId = Guid.NewGuid(), CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        db.LicenseAmendmentRequests.Add(request);
        await db.SaveChangesAsync(ct);
        var approval = new VendorApprovalRequest
        {
            Id = Guid.NewGuid(), ResourceType = "licenseAmendment", ResourceId = request.Id,
            TargetStatus = "Issued", ExpectedResourceRowVersion = request.RowVersion.ToArray(),
            RequestedByUserId = Guid.NewGuid(), RequestedAtUtc = DateTimeOffset.UtcNow, Status = "Pending"
        };
        db.ApprovalRequests.Add(approval);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var mismatch = await service.IssueApprovedAsync(approval, Guid.NewGuid(), approval.RowVersion.ToArray(),
                null, Guid.NewGuid().ToString("N"), ct);
            Assert.Equal("amendment_base_payload_mismatch", mismatch.ErrorCode);
            await tx.RollbackAsync(ct);
        }
        db.ChangeTracker.Clear();
        request.BasePayloadSha256 = prepared.BasePayloadSha256;
        db.Attach(request);
        db.Entry(request).Property(item => item.BasePayloadSha256).IsModified = true;
        await db.SaveChangesAsync(ct);
        approval.ExpectedResourceRowVersion = request.RowVersion.ToArray();
        db.Attach(approval);
        db.Entry(approval).Property(item => item.ExpectedResourceRowVersion).IsModified = true;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        approval = await db.ApprovalRequests.AsNoTracking().SingleAsync(item => item.Id == approval.Id, ct);
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var gated = await service.IssueApprovedAsync(approval, Guid.NewGuid(), approval.RowVersion.ToArray(),
                null, Guid.NewGuid().ToString("N"), ct);
            Assert.Equal(VendorV3IssuanceGate.NotReadyCode, gated.ErrorCode);
            await tx.RollbackAsync(ct);
        }
        Assert.Equal(2, await db.SignedLicenseEnvelopes.CountAsync(item => item.LicenseId == license.Id, ct));
    }

    [Fact]
    public async Task MaxCompaniesAmendmentAgainstAV3LicenseCannotProduceASignedV3Envelope()
    {
        await using var fixture = await AmendmentFixture.OpenAsync();
        if (fixture is null) return;
        await fixture.IssueBaseLicenseAsync();
        var ct = TestContext.Current.CancellationToken;
        var db = fixture.Db;
        var license = await db.Licenses.SingleAsync(item => item.Id == fixture.LicenseId, ct);
        var installationId = license.InstallationId!.Value;
        var subject = new VendorLicenseSubject
        {
            Id = Guid.NewGuid(), CustomerId = fixture.CustomerId, SubjectReference = "sql-subject-0003",
            SubjectKind = LicenseSubjectKinds.Individual, Descriptor = "Individual", Status = "Active",
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
        db.LicenseSubjects.Add(subject);
        var payload = new LicensePayload(3, license.Id.ToString("D"), installationId.ToString("D"),
            license.ProductCode, LicensePayload.KindPerpetual, DateTimeOffset.UtcNow, license.ValidFromUtc,
            null, 0, 2, new LicenseLimits(5, []))
        {
            DeploymentModel = LicenseDeploymentModels.Dedicated,
            Subjects = [new LicenseSubjectEntitlement(subject.SubjectReference, LicenseSubjectKinds.Individual, [], [], [])],
            CompanyEntitlements = []
        };
        var creation = await fixture.Factory.CreateAsync(payload, ct);
        Assert.True(creation.Succeeded, creation.ErrorCode);
        var envelope = creation.Envelope!;
        db.SignedLicenseEnvelopes.Add(new VendorSignedLicenseEnvelope
        {
            Id = Guid.NewGuid(), LicenseId = license.Id, Sequence = 2, KeyId = envelope.Kid,
            Algorithm = envelope.Algorithm, EnvelopeJson = JsonSerializer.Serialize(envelope),
            PayloadSha256 = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(envelope.PayloadJson))).ToLowerInvariant(),
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        license.LastIssuedSequence = payload.Sequence;
        license.Status = "Issued";
        license.ProductCode = payload.ProductCode;
        license.LicenseKind = payload.LicenseKind;
        license.GraceDays = payload.GraceDays;
        license.MaxCompanies = payload.Limits.MaxCompanies;
        license.ValidFromUtc = payload.NotBeforeUtc!.Value;
        license.ValidUntilUtc = payload.ExpiresAtUtc;
        await db.SaveChangesAsync(ct);
        await fixture.SeedPurchasedLineAsync(productCode: "addon.company.seat");
        await fixture.SeedAmendmentRequestAsync(VendorLicenseAmendmentRequest.KindMaxCompanies, requestedMaxCompanies: 8);

        var result = await fixture.IssueAmendmentAsync();

        Assert.False(result.Succeeded);
        Assert.NotNull(result.ErrorCode);
        Assert.Equal("company_entitlements_require_payload_v2", result.ErrorCode);
        fixture.Db.ChangeTracker.Clear();
        Assert.Equal(2, await fixture.Db.SignedLicenseEnvelopes.CountAsync(item => item.LicenseId == license.Id, ct));
        Assert.Equal(2, (await fixture.Db.Licenses.AsNoTracking().SingleAsync(item => item.Id == license.Id, ct)).LastIssuedSequence);
    }

    [Fact]
    public async Task RealV3IssuancePathReturnsCustomerEnforcementNotReadyWithoutPersistingAnEnvelope()
    {
        await using var fixture = await AmendmentFixture.OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;
        var license = await fixture.Db.Licenses.SingleAsync(ct);
        // Even a deliberately incomplete v3 draft must hit the fixed readiness gate before
        // payload construction/signing; this proves the production issuance service cannot be
        // bypassed by calling the builder or signing an envelope directly.
        license.CompanyEntitlementsDraftJson = "{\"formatVersion\":3,\"companies\":[],\"subjects\":[]}";
        await fixture.Db.SaveChangesAsync(ct);
        var approval = await fixture.Db.ApprovalRequests.SingleAsync(
            item => item.ResourceType == "license" && item.ResourceId == license.Id, ct);
        approval.ExpectedResourceRowVersion = license.RowVersion.ToArray();
        await fixture.Db.SaveChangesAsync(ct);
        await using var tx = await fixture.Db.Database.BeginTransactionAsync(ct);
        var result = await fixture.LicenseIssuance.IssueApprovedAsync(
            approval, Guid.NewGuid(), approval.RowVersion.ToArray(), null,
            Guid.NewGuid().ToString("N"), ct);
        await tx.RollbackAsync(ct);

        Assert.False(result.Succeeded);
        Assert.Equal(VendorV3IssuanceGate.NotReadyCode, result.ErrorCode);
        Assert.Empty(await fixture.Db.SignedLicenseEnvelopes.ToListAsync(ct));
        var unchanged = await fixture.Db.Licenses.AsNoTracking().SingleAsync(item => item.Id == license.Id, ct);
        Assert.Equal("Draft", unchanged.Status);
        Assert.Equal(0, unchanged.LastIssuedSequence);
    }

    [Fact]
    public async Task SubsystemChangeReSignsTheSameLicenseWithTheNextSequence()
    {
        await using var fixture = await AmendmentFixture.OpenAsync(companyScoped: false);
        if (fixture is null) return;
        await fixture.IssueBaseLicenseAsync();
        var ct = TestContext.Current.CancellationToken;
        var before = await fixture.Db.Licenses.AsNoTracking().SingleAsync(ct);

        Task<VendorLicenseAmendmentIssuanceResult> Change(byte[] version, params string[] codes) =>
            fixture.Issuance.ReissueSubsystemsAsync(before.Id, version, codes, Guid.NewGuid(), Guid.NewGuid().ToString("N"), ct);

        Assert.Equal("subsystems_unchanged", (await Change(before.RowVersion, "sales", "finance")).ErrorCode);
        fixture.Db.ChangeTracker.Clear();
        Assert.Equal("invalid_subsystems", (await Change(before.RowVersion)).ErrorCode);
        Assert.Equal("trade_requires_company_scope", (await Change(before.RowVersion, "TRADE_IMPORT")).ErrorCode);
        Assert.Equal("stale_row_version", (await Change(new byte[8], "finance")).ErrorCode);
        fixture.Db.ChangeTracker.Clear();

        // One subsystem removed (sales) and one added (inventory).
        var result = await Change(before.RowVersion, "inventory", "finance");

        Assert.True(result.Succeeded, result.ErrorCode);
        fixture.Db.ChangeTracker.Clear();
        var license = await fixture.Db.Licenses.AsNoTracking().SingleAsync(ct);
        Assert.Equal(2, license.LastIssuedSequence);
        Assert.Equal("[\"finance\",\"inventory\"]", license.SubsystemsJson);
        var row = await fixture.Db.SignedLicenseEnvelopes.AsNoTracking()
            .OrderByDescending(item => item.Sequence).FirstAsync(ct);
        var envelope = JsonSerializer.Deserialize<LicenseEnvelope>(row.EnvelopeJson)!;
        Assert.True(new EcdsaP256Sha256Verifier().TryVerify(
            envelope, fixture.SigningKey.ExportSubjectPublicKeyInfo(), out var signatureError), signatureError);
        Assert.True(CanonicalJson.TryParsePayload(envelope.PayloadJson, out var payload, out _));
        Assert.Equal(before.Id.ToString("D"), payload!.LicenseId);
        Assert.Equal(2, payload.Sequence);
        Assert.Equal(["finance", "inventory"], payload.Limits.Subsystems);
        Assert.Equal(5, payload.Limits.MaxCompanies);
        var audit = await fixture.Db.AuditEvents.AsNoTracking()
            .SingleAsync(item => item.ActionCode == "vendor.license.subsystems-changed", ct);
        Assert.Contains("finance,sales", audit.MetadataJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SubsystemChangeKeepsTheOwnerStatusUnchangedWhileItSigns()
    {
        await using var fixture = await AmendmentFixture.OpenAsync(companyScoped: false);
        if (fixture is null) return;
        await fixture.IssueBaseLicenseAsync();
        var ct = TestContext.Current.CancellationToken;
        var license = await fixture.Db.Licenses.AsNoTracking().SingleAsync(ct);
        var signer = new SuspendingSigner(fixture.SigningKey, fixture.ConnectionString);

        var result = await fixture.CreateService(failAudit: false, signer).ReissueSubsystemsAsync(
            license.Id, license.RowVersion, ["finance"], Guid.NewGuid(), Guid.NewGuid().ToString("N"), ct);

        Assert.True(result.Succeeded, result.ErrorCode);
        // Every attempt to change the owner or the license during signing ran into the row locks (SQL Server error 1222).
        Assert.Equal([1222, 1222, 1222], signer.Errors);
    }

    [Theory]
    [InlineData(true, "license_approval_pending")]
    [InlineData(false, "license_not_amendable")]
    public async Task SubsystemChangeIsRefusedForAPendingApprovalOrASuspendedCustomer(bool pendingApproval, string error)
    {
        await using var fixture = await AmendmentFixture.OpenAsync(companyScoped: false);
        if (fixture is null) return;
        await fixture.IssueBaseLicenseAsync();
        var ct = TestContext.Current.CancellationToken;
        var license = await fixture.Db.Licenses.AsNoTracking().SingleAsync(ct);
        if (pendingApproval)
            fixture.Db.ApprovalRequests.Add(new VendorApprovalRequest
            {
                Id = Guid.NewGuid(), ResourceType = "license", ResourceId = license.Id, TargetStatus = "Revoked",
                ExpectedResourceRowVersion = license.RowVersion.ToArray(), RequestedByUserId = Guid.NewGuid(),
                RequestedAtUtc = DateTimeOffset.UtcNow, Status = "Pending"
            });
        else
            (await fixture.Db.Customers.SingleAsync(ct)).Status = "Suspended";
        await fixture.Db.SaveChangesAsync(ct);
        fixture.Db.ChangeTracker.Clear();

        var result = await fixture.Issuance.ReissueSubsystemsAsync(
            license.Id, license.RowVersion, ["finance"], Guid.NewGuid(), Guid.NewGuid().ToString("N"), ct);

        Assert.Equal(error, result.ErrorCode);
        Assert.Equal(1, await fixture.Db.SignedLicenseEnvelopes.CountAsync(ct));
    }

    [Fact]
    public async Task SubsystemChangeRejectsACompanyScopedLicense()
    {
        await using var fixture = await AmendmentFixture.OpenAsync();
        if (fixture is null) return;
        await fixture.IssueBaseLicenseAsync();
        var ct = TestContext.Current.CancellationToken;
        var license = await fixture.Db.Licenses.AsNoTracking().SingleAsync(ct);

        var result = await fixture.Issuance.ReissueSubsystemsAsync(
            license.Id, license.RowVersion, ["finance"], Guid.NewGuid(), Guid.NewGuid().ToString("N"), ct);

        Assert.Equal("subsystems_change_company_scoped", result.ErrorCode);
        Assert.Equal(1, await fixture.Db.SignedLicenseEnvelopes.CountAsync(ct));
    }

    [Fact]
    public async Task AuditFailureRollsBackEnvelopeSequenceAndRequestStatusTogether()
    {
        await using var fixture = await AmendmentFixture.OpenAsync();
        if (fixture is null) return;
        await fixture.IssueBaseLicenseAsync();
        await fixture.SeedPurchasedLineAsync(productCode: "addon.company.seat", paymentState: "Recorded");
        await fixture.SeedAmendmentRequestAsync(VendorLicenseAmendmentRequest.KindMaxCompanies, requestedMaxCompanies: 8);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.IssueAmendmentAsync(failAudit: true));

        fixture.Db.ChangeTracker.Clear();
        var license = await fixture.Db.Licenses.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, license.LastIssuedSequence);
        Assert.Equal(1, await fixture.Db.SignedLicenseEnvelopes.CountAsync(TestContext.Current.CancellationToken));
        var request = await fixture.Db.LicenseAmendmentRequests.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(VendorLicenseAmendmentRequest.StatusPendingApproval, request.Status);
    }

    [Fact]
    public async Task StaleApprovalVersionOrUndecidedRequestIsRejectedFailClosed()
    {
        await using var fixture = await AmendmentFixture.OpenAsync();
        if (fixture is null) return;
        await fixture.IssueBaseLicenseAsync();
        await fixture.SeedPurchasedLineAsync(productCode: "addon.company.seat", paymentState: "PartiallyPaid");
        await fixture.SeedAmendmentRequestAsync(VendorLicenseAmendmentRequest.KindMaxCompanies, requestedMaxCompanies: 8);

        // A decision built on a stale approval version never reaches the signing pipeline.
        var staleResult = await fixture.IssueAmendmentAsync(approvalVersionOverride: new byte[8]);
        Assert.False(staleResult.Succeeded);
        Assert.Equal("stale_approval_version", staleResult.ErrorCode);

        // A request that is not in PendingApproval cannot be decided: seed an independent
        // purchased line (the filtered unique index forbids two active requests on one line).
        await fixture.SeedPurchasedLineAsync(productCode: "addon.company.seat", paymentState: "Rejected");
        await fixture.SeedAmendmentRequestAsync(
            VendorLicenseAmendmentRequest.KindMaxCompanies, requestedMaxCompanies: 9,
            status: VendorLicenseAmendmentRequest.StatusRequested);
        await using var scope = fixture.Provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
        var undecidedRequest = await db.LicenseAmendmentRequests.AsNoTracking()
            .SingleAsync(item => item.OrderLineId == fixture.OrderLineId, TestContext.Current.CancellationToken);
        var undecidedApprovalId = await SeedApprovalAsync(db, undecidedRequest, status: "Pending");
        db.ChangeTracker.Clear();
        var undecidedApproval = await db.ApprovalRequests.AsNoTracking()
            .SingleAsync(item => item.Id == undecidedApprovalId, TestContext.Current.CancellationToken);
        var service = fixture.CreateService(failAudit: false);
        // The transaction must live on the fixture's context: it is the one the service uses.
        await using var undecidedTx = await fixture.Db.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
        var undecidedResult = await service.IssueApprovedAsync(
            undecidedApproval, Guid.NewGuid(), undecidedApproval.RowVersion.ToArray(), null,
            Guid.NewGuid().ToString("N"), TestContext.Current.CancellationToken);
        await undecidedTx.RollbackAsync(TestContext.Current.CancellationToken);
        // The request row is still Requested, not PendingApproval: fail closed.
        Assert.False(undecidedResult.Succeeded);
        Assert.Equal("approval_resource_stale", undecidedResult.ErrorCode);
    }

    [Fact]
    public async Task TamperedStoredEnvelopeBlocksAmendmentBeforeAnySigning()
    {
        await using var fixture = await AmendmentFixture.OpenAsync();
        if (fixture is null) return;
        await fixture.IssueBaseLicenseAsync();
        await fixture.SeedPurchasedLineAsync(productCode: "addon.company.seat", paymentState: "Verified");
        await fixture.SeedAmendmentRequestAsync(VendorLicenseAmendmentRequest.KindMaxCompanies, requestedMaxCompanies: 8);

        // Corrupt the stored payload hash: the candidate must never be built from an unverifiable envelope.
        await fixture.Db.Database.ExecuteSqlRawAsync(
            "UPDATE VendorSignedLicenseEnvelopes SET PayloadSha256 = '0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef'",
            TestContext.Current.CancellationToken);
        fixture.Db.ChangeTracker.Clear();

        var result = await fixture.IssueAmendmentAsync();
        Assert.False(result.Succeeded);
        Assert.Equal("amendment_envelope_invalid", result.ErrorCode);
        Assert.Equal(1, await fixture.Db.SignedLicenseEnvelopes.CountAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// D-108 §1 matrix: missing, recorded, verified, rejected and partially paid payment states
    /// all allow the amendment cycle. No payment state may gate issuance (or trigger it).
    /// </summary>
    [Theory]
    [InlineData("none")]
    [InlineData("Recorded")]
    [InlineData("Verified")]
    [InlineData("Rejected")]
    [InlineData("PartiallyPaid")]
    public async Task AmendmentIsIssuedRegardlessOfPaymentState(string paymentState)
    {
        await using var fixture = await AmendmentFixture.OpenAsync();
        if (fixture is null) return;
        await fixture.IssueBaseLicenseAsync();
        await fixture.SeedPurchasedLineAsync(productCode: "addon.company.seat", paymentState: paymentState);
        await fixture.SeedAmendmentRequestAsync(VendorLicenseAmendmentRequest.KindMaxCompanies, requestedMaxCompanies: 8);

        var result = await fixture.IssueAmendmentAsync();

        Assert.True(result.Succeeded, result.ErrorCode);
        fixture.Db.ChangeTracker.Clear();
        var license = await fixture.Db.Licenses.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, license.LastIssuedSequence);
    }

    [Fact]
    public async Task RejectedDecisionRunsThroughTheProductionPathAndAllowsACorrectedRetry()
    {
        await using var fixture = await AmendmentFixture.OpenAsync();
        if (fixture is null) return;
        await fixture.IssueBaseLicenseAsync();
        await fixture.SeedPurchasedLineAsync(productCode: "addon.company.seat");
        await fixture.SeedAmendmentRequestAsync(VendorLicenseAmendmentRequest.KindMaxCompanies, requestedMaxCompanies: 8);

        // Real production rejection path: the same RejectApprovedAsync service the decision
        // endpoint calls for licenseAmendment rejections — no helper mutates entities directly.
        var rejection = await fixture.RejectAmendmentAsync();
        Assert.True(rejection.Succeeded, rejection.ErrorCode);

        fixture.Db.ChangeTracker.Clear();
        var request = await fixture.Db.LicenseAmendmentRequests.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(VendorLicenseAmendmentRequest.StatusRejected, request.Status);
        Assert.Equal("amendment_rejected", request.FailureCode);
        var approval = await fixture.Db.ApprovalRequests.AsNoTracking()
            .SingleAsync(item => item.ResourceType == "licenseAmendment" && item.ResourceId == request.Id,
                TestContext.Current.CancellationToken);
        Assert.Equal("Rejected", approval.Status);
        Assert.Equal(1, await fixture.Db.SignedLicenseEnvelopes.CountAsync(TestContext.Current.CancellationToken));
        var amendmentAudit = await fixture.Db.AuditEvents.AsNoTracking()
            .Where(item => item.ActionCode == "vendor.amendment.rejected" && item.SubjectId == request.Id.ToString("D"))
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Single(amendmentAudit);
        var approvalAudit = await fixture.Db.AuditEvents.AsNoTracking()
            .Where(item => item.ActionCode == "vendor.approval.rejected" && item.SubjectId == approval.Id.ToString("D"))
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Single(approvalAudit);

        // A corrected retry: Rejected no longer blocks the line, so a NEW request with corrected
        // values can be submitted for approval and issued for real (envelope sequence 2).
        // (A supportUpdates retry is documented as Blocked-by-upstream: no issuance path grants
        // initial SupportUntilUtc/UpdatesUntilUtc, so the official extension builder rejects it
        // with support_period_not_previously_granted — an owner decision, not guessed here.)
        await fixture.SeedAmendmentRequestAsync(VendorLicenseAmendmentRequest.KindMaxCompanies, requestedMaxCompanies: 10);
        var retry = await fixture.IssueAmendmentAsync();
        Assert.True(retry.Succeeded, retry.ErrorCode);

        fixture.Db.ChangeTracker.Clear();
        var license = await fixture.Db.Licenses.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, license.LastIssuedSequence);
        Assert.Equal(2, await fixture.Db.SignedLicenseEnvelopes.CountAsync(TestContext.Current.CancellationToken));
        var requests = await fixture.Db.LicenseAmendmentRequests.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, requests.Count);
        Assert.Contains(requests, item => item.Status == VendorLicenseAmendmentRequest.StatusRejected);
        Assert.Contains(requests, item => item.Status == VendorLicenseAmendmentRequest.StatusIssued);
    }

    [Fact]
    public async Task V3MigrationEnforcesSubjectEvidenceAndIdempotencyUniquenessOnRealSqlServer()
    {
        await using var fixture = await AmendmentFixture.OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;
        var db = fixture.Db;
        await fixture.IssueBaseLicenseAsync();
        // Re-running migrations against the current schema must be a no-op and preserve data.
        await db.Database.MigrateAsync(ct);
        var subject = new VendorLicenseSubject
        {
            Id = Guid.NewGuid(), CustomerId = fixture.CustomerId,
            SubjectReference = "sql-subject-0001", SubjectKind = LicenseSubjectKinds.Individual,
            Descriptor = "SQL individual", Status = "Active", CreatedAtUtc = DateTimeOffset.UtcNow
        };
        db.LicenseSubjects.Add(subject);
        await db.SaveChangesAsync(ct);
        Assert.NotEmpty(subject.RowVersion);

        db.Entry(subject).State = EntityState.Detached;
        var restored = await db.LicenseSubjects.AsNoTracking().SingleAsync(item => item.Id == subject.Id, ct);
        Assert.Equal(subject.SubjectReference, restored.SubjectReference);
        Assert.Equal(subject.CustomerId, restored.CustomerId);

        db.LicenseSubjects.Add(new VendorLicenseSubject
        {
            Id = Guid.NewGuid(), CustomerId = fixture.CustomerId, SubjectReference = subject.SubjectReference,
            SubjectKind = LicenseSubjectKinds.Individual, Descriptor = "duplicate", Status = "Active",
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        var duplicateSubject = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(ct));
        Assert.IsType<SqlException>(duplicateSubject.InnerException);
        db.ChangeTracker.Clear();

        db.LicenseSubjects.Add(new VendorLicenseSubject
        {
            Id = Guid.NewGuid(), CustomerId = Guid.NewGuid(), SubjectReference = "foreign-subject-001",
            SubjectKind = LicenseSubjectKinds.Individual, Descriptor = "foreign", Status = "Active",
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        var foreignSubject = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(ct));
        var foreignSql = Assert.IsType<SqlException>(foreignSubject.InnerException);
        Assert.Equal(547, foreignSql.Number);
        db.ChangeTracker.Clear();

        await fixture.SeedPurchasedLineAsync(productCode: "addon.company.seat");
        VendorLicenseAmendmentRequest Request(string id, string fingerprint) => new()
        {
            Id = Guid.NewGuid(), OrderId = fixture.OrderId!.Value, OrderLineId = fixture.OrderLineId!.Value,
            CustomerId = fixture.CustomerId, LicenseId = fixture.LicenseId,
            Kind = VendorLicenseAmendmentRequest.KindV3Entitlements, Status = VendorLicenseAmendmentRequest.StatusRejected,
            BaseSequence = 1, BasePayloadSha256 = new string('a', 64), RequestedEntitlementsJson = "{}",
            Reason = "SQL constraint test", IdempotencyKey = id, IdempotencyFingerprint = fingerprint,
            RequestedByUserId = Guid.NewGuid(), CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        var missingEvidenceRequest = Request("sql-key-0001", new string('a', 64));
        missingEvidenceRequest.BasePayloadSha256 = null;
        db.LicenseAmendmentRequests.Add(missingEvidenceRequest);
        var missingEvidence = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(ct));
        Assert.Equal(547, Assert.IsType<SqlException>(missingEvidence.InnerException).Number);
        db.ChangeTracker.Clear();

        // SQL three-valued logic must not let a NULL BaseSequence satisfy the OR branch when
        // every other v3 evidence field is present.
        var missingSequenceRequest = Request("sql-key-null-sequence", new string('a', 64));
        missingSequenceRequest.BaseSequence = null;
        db.LicenseAmendmentRequests.Add(missingSequenceRequest);
        var missingSequence = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(ct));
        Assert.Equal(547, Assert.IsType<SqlException>(missingSequence.InnerException).Number);
        db.ChangeTracker.Clear();

        db.LicenseAmendmentRequests.Add(Request("sql-key-0001", new string('a', 64)));
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        db.LicenseAmendmentRequests.Add(Request("sql-key-0001", new string('b', 64)));
        var duplicateKey = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(ct));
        var duplicateSql = Assert.IsType<SqlException>(duplicateKey.InnerException);
        Assert.True(duplicateSql.Number is 2601 or 2627, $"Unexpected SQL error {duplicateSql.Number}");

        // Two independent DbContexts race on the same opaque key. The filtered unique index,
        // not an application pre-check, must allow exactly one insert and reject the other.
        async Task<bool> RaceAsync(string fingerprint)
        {
            await using var scope = fixture.Provider.CreateAsyncScope();
            var raceDb = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            raceDb.LicenseAmendmentRequests.Add(Request("sql-race-key-01", fingerprint));
            try
            {
                await raceDb.SaveChangesAsync(ct);
                return true;
            }
            catch (DbUpdateException exception)
            {
                var sql = Assert.IsType<SqlException>(exception.InnerException);
                Assert.True(sql.Number is 2601 or 2627, $"Unexpected SQL error {sql.Number}");
                return false;
            }
        }
        var outcomes = await Task.WhenAll(RaceAsync(new string('c', 64)), RaceAsync(new string('d', 64)));
        Assert.Single(outcomes, outcome => outcome);
        Assert.Single(outcomes, outcome => !outcome);

        // A populated rollback fails closed: restoring the old Kind check cannot silently
        // discard v3 requests. The successful empty round trip is a separate fact/fixture below.
        // Migrations added after v3 are additive and undo cleanly; the guarded v3 Down is the
        // step that must fail closed with v3 rows present, so the database is first brought
        // back to the v3 migration itself.
        db.ChangeTracker.Clear();
        var applied = (await db.Database.GetAppliedMigrationsAsync(ct)).ToArray();
        var v3Index = Array.IndexOf(applied, V3SubjectEntitlementsMigrationId);
        Assert.True(v3Index > 0, "The v3 subject entitlements migration must be applied with a predecessor.");
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(V3SubjectEntitlementsMigrationId, ct);
        var appliedAtV3 = (await db.Database.GetAppliedMigrationsAsync(ct)).ToArray();
        await Assert.ThrowsAsync<SqlException>(() => migrator.MigrateAsync(applied[v3Index - 1], ct));
        Assert.Equal(appliedAtV3, (await db.Database.GetAppliedMigrationsAsync(ct)).ToArray());
    }

    [Fact]
    public async Task CleanV3MigrationRoundTripPreservesUnrelatedData()
    {
        await using var fixture = await AmendmentFixture.OpenAsync();
        if (fixture is null) return;
        var ct = TestContext.Current.CancellationToken;
        var db = fixture.Db;
        await fixture.IssueBaseLicenseAsync();
        // This fixture has no v3 Subjects/amendments: Down and re-Up must both succeed. The
        // round trip targets the v3 migration and its predecessor explicitly; migrations added
        // after v3 stay out of the round trip on purpose.
        var applied = (await db.Database.GetAppliedMigrationsAsync(ct)).ToArray();
        var v3Index = Array.IndexOf(applied, V3SubjectEntitlementsMigrationId);
        Assert.True(v3Index > 0, "The v3 subject entitlements migration must be applied with a predecessor.");
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(applied[v3Index - 1], ct);
        await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlRawAsync(
            "SELECT COUNT(*) FROM VendorLicenseSubjects", ct));
        await migrator.MigrateAsync(applied[v3Index], ct);
        Assert.True(await db.Customers.AnyAsync(item => item.Id == fixture.CustomerId, ct));
        Assert.True(await db.Licenses.AnyAsync(item => item.Id == fixture.LicenseId, ct));
        Assert.Empty(await db.LicenseSubjects.ToListAsync(ct));
    }

    private static async Task<Guid> SeedApprovalAsync(VendorDbContext db, VendorLicenseAmendmentRequest request, string status)
    {
        var approval = new VendorApprovalRequest
        {
            Id = Guid.NewGuid(), ResourceType = "licenseAmendment", ResourceId = request.Id,
            TargetStatus = "Issued", ExpectedResourceRowVersion = request.RowVersion.ToArray(),
            RequestedByUserId = Guid.NewGuid(), RequestedAtUtc = DateTimeOffset.UtcNow, Status = status
        };
        db.ApprovalRequests.Add(approval);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return approval.Id;
    }

    private sealed class AmendmentFixture : IAsyncDisposable
    {
        public required Microsoft.Extensions.DependencyInjection.ServiceProvider Provider { get; init; }
        public required IServiceScope Scope { get; init; }
        public required VendorDbContext Db { get; init; }
        public required VendorLicenseAmendmentIssuanceService Issuance { get; init; }
        public required VendorLicenseEnvelopeFactory Factory { get; init; }
        public required VendorLicenseIssuanceService LicenseIssuance { get; init; }
        public Guid CustomerId { get; private set; }
        public Guid LicenseId { get; private set; }
        public Guid? OrderId { get; private set; }
        public Guid? OrderLineId { get; private set; }
        // ONE key signs every envelope and is the only trusted key: signing and verification
        // must agree or the signature check would fail closed for the wrong reason.
        public required ECDsa SigningKey { get; init; }
        private Guid _pendingAmendmentRequestId;

        public required string ConnectionString { get; init; }

        public VendorLicenseAmendmentIssuanceService CreateService(bool failAudit, ILicenseSigningProvider? signer = null) => new(
            Db, new VendorLicenseEnvelopeFactory(signer ?? new TestSigner(SigningKey)), BuildTrustStore(),
            failAudit ? new FailingAuditWriter() : new VendorAuditWriter(Db, TimeProvider.System), TimeProvider.System);

        private LicenseSigningTrustStore BuildTrustStore() => new(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"Licensing:TrustedSigningKeys:{TestKeyId}:PublicKeySubjectPublicKeyInfoBase64"] =
                    Convert.ToBase64String(SigningKey.ExportSubjectPublicKeyInfo())
            }).Build());

        public async Task IssueBaseLicenseAsync()
        {
            var license = await Db.Licenses.SingleAsync(TestContext.Current.CancellationToken);
            LicenseId = license.Id;
            CustomerId = license.CustomerId;
            var approval = await Db.ApprovalRequests.SingleAsync(TestContext.Current.CancellationToken);
            await using var tx = await Db.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
            var result = await LicenseIssuance.IssueApprovedAsync(
                approval, Guid.NewGuid(), approval.RowVersion.ToArray(), null,
                Guid.NewGuid().ToString("N"), TestContext.Current.CancellationToken);
            if (!result.Succeeded)
            {
                await tx.RollbackAsync(TestContext.Current.CancellationToken);
                Assert.Fail($"Base license issuance failed: {result.ErrorCode}");
            }
            await tx.CommitAsync(TestContext.Current.CancellationToken);
            Db.ChangeTracker.Clear();
        }

        public async Task SeedPurchasedLineAsync(string productCode, string paymentState = "none")
        {
            var now = DateTimeOffset.UtcNow;
            var order = new VendorSalesOrder
            {
                Id = Guid.NewGuid(), CustomerId = CustomerId,
                OrderNumber = "SO-" + Guid.NewGuid().ToString("N")[..12],
                TotalAmount = 400m, CurrencyCode = "EUR", CreatedAtUtc = now
            };
            var line = new VendorSalesOrderLine
            {
                Id = Guid.NewGuid(), OrderId = order.Id, Order = order,
                ProductCode = productCode, Description = "Add-on purchased line",
                Quantity = 2, UnitAmount = 200m, LineAmount = 400m,
                LicenseId = LicenseId, CreatedAtUtc = now
            };
            Db.AddRange(order, line);
            if (paymentState != "none")
            {
                // "PartiallyPaid": a verified payment below the total plus a recorded remainder.
                var partial = paymentState == "PartiallyPaid";
                Db.Add(new VendorPaymentRecord
                {
                    Id = Guid.NewGuid(), OrderId = order.Id, Order = order,
                    Amount = partial ? 150m : 400m, CurrencyCode = "EUR", Method = "bank_transfer",
                    Status = partial || paymentState == "Verified"
                        ? VendorPaymentRecord.StatusVerified
                        : paymentState == "Rejected" ? VendorPaymentRecord.StatusRejected
                        : VendorPaymentRecord.StatusRecorded,
                    VerifiedByUserId = partial || paymentState == "Verified" ? Guid.NewGuid() : null,
                    VerifiedAtUtc = partial || paymentState == "Verified" ? now : null,
                    CreatedAtUtc = now
                });
                if (partial)
                    Db.Add(new VendorPaymentRecord
                    {
                        Id = Guid.NewGuid(), OrderId = order.Id, Order = order,
                        Amount = 250m, CurrencyCode = "EUR", Method = "bank_transfer",
                        Status = VendorPaymentRecord.StatusRecorded, CreatedAtUtc = now
                    });
            }
            await Db.SaveChangesAsync(TestContext.Current.CancellationToken);
            OrderId = order.Id;
            OrderLineId = line.Id;
            Db.ChangeTracker.Clear();
        }

        public async Task SeedAmendmentRequestAsync(
            string kind, int? requestedMaxCompanies = null, DateTimeOffset? supportUntilUtc = null,
            string? status = null)
        {
            var request = new VendorLicenseAmendmentRequest
            {
                Id = Guid.NewGuid(), OrderId = OrderId!.Value, OrderLineId = OrderLineId!.Value,
                CustomerId = CustomerId, LicenseId = LicenseId, Kind = kind,
                RequestedMaxCompanies = requestedMaxCompanies, RequestedSupportUntilUtc = supportUntilUtc,
                Status = status ?? VendorLicenseAmendmentRequest.StatusPendingApproval,
                RequestedByUserId = Guid.NewGuid(),
                CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow
            };
            Db.LicenseAmendmentRequests.Add(request);
            await Db.SaveChangesAsync(TestContext.Current.CancellationToken);
            if (request.Status == VendorLicenseAmendmentRequest.StatusPendingApproval)
            {
                Db.ApprovalRequests.Add(new VendorApprovalRequest
                {
                    Id = Guid.NewGuid(), ResourceType = "licenseAmendment", ResourceId = request.Id,
                    TargetStatus = "Issued", ExpectedResourceRowVersion = request.RowVersion.ToArray(),
                    RequestedByUserId = Guid.NewGuid(), RequestedAtUtc = DateTimeOffset.UtcNow, Status = "Pending"
                });
                await Db.SaveChangesAsync(TestContext.Current.CancellationToken);
                _pendingAmendmentRequestId = request.Id;
            }
            Db.ChangeTracker.Clear();
        }

        public async Task<VendorLicenseAmendmentIssuanceResult> IssueAmendmentAsync(
            byte[]? approvalVersionOverride = null, bool failAudit = false)
        {
            var approval = await Db.ApprovalRequests
                .SingleAsync(item => item.ResourceId == _pendingAmendmentRequestId
                    && item.ResourceType == "licenseAmendment", TestContext.Current.CancellationToken);
            await using var tx = await Db.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
            try
            {
                var result = await CreateService(failAudit).IssueApprovedAsync(
                    approval, Guid.NewGuid(), approvalVersionOverride ?? approval.RowVersion.ToArray(), null,
                    Guid.NewGuid().ToString("N"), TestContext.Current.CancellationToken);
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

        /// <summary>
        /// Signs and stores a sequence+1 envelope that GRANTS initial support/updates periods on
        /// the current payload (no issuance path grants them natively yet). Uses the fixture's
        /// real signer, so the amendment service can verify it like any production envelope.
        /// </summary>
        public async Task GrantSupportPeriodsAsync(DateTimeOffset supportUntilUtc, DateTimeOffset updatesUntilUtc)
        {
            var envelopeRow = await Db.SignedLicenseEnvelopes.AsNoTracking()
                .Where(item => item.LicenseId == LicenseId)
                .OrderByDescending(item => item.Sequence)
                .FirstAsync(TestContext.Current.CancellationToken);
            var envelope = JsonSerializer.Deserialize<LicenseEnvelope>(envelopeRow.EnvelopeJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            Assert.True(CanonicalJson.TryParsePayload(envelope.PayloadJson, out var payload, out _));
            var granted = payload! with
            {
                Sequence = payload.Sequence + 1,
                IssuedAtUtc = DateTimeOffset.UtcNow,
                SupportUntilUtc = supportUntilUtc,
                UpdatesUntilUtc = updatesUntilUtc
            };
            var creation = await Factory.CreateAsync(granted, TestContext.Current.CancellationToken);
            Assert.True(creation.Succeeded, creation.ErrorCode);
            Db.SignedLicenseEnvelopes.Add(new VendorSignedLicenseEnvelope
            {
                Id = Guid.NewGuid(),
                LicenseId = LicenseId,
                Sequence = granted.Sequence,
                KeyId = creation.Envelope!.Kid,
                Algorithm = creation.Envelope.Algorithm,
                EnvelopeJson = System.Text.Json.JsonSerializer.Serialize(creation.Envelope, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                PayloadSha256 = Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(creation.Envelope.PayloadJson))).ToLowerInvariant(),
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            var trackedLicense = await Db.Licenses.SingleAsync(item => item.Id == LicenseId, TestContext.Current.CancellationToken);
            trackedLicense.LastIssuedSequence = granted.Sequence;
            await Db.SaveChangesAsync(TestContext.Current.CancellationToken);
            Db.ChangeTracker.Clear();
        }

        public async Task<VendorLicenseAmendmentRejectionResult> RejectAmendmentAsync()
        {
            var approval = await Db.ApprovalRequests
                .SingleAsync(item => item.ResourceId == _pendingAmendmentRequestId
                    && item.ResourceType == "licenseAmendment", TestContext.Current.CancellationToken);
            await using var tx = await Db.Database.BeginTransactionAsync(TestContext.Current.CancellationToken);
            try
            {
                var result = await CreateService(failAudit: false).RejectApprovedAsync(
                    approval, Guid.NewGuid(), approval.RowVersion.ToArray(), "reviewer rejected this amendment",
                    Guid.NewGuid().ToString("N"), TestContext.Current.CancellationToken);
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

        public static async Task<AmendmentFixture?> OpenAsync(bool companyScoped = true)
        {
            var baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
            if (string.IsNullOrWhiteSpace(baseConnection))
            {
                const string message = "Set FARANO_VENDOR_TEST_SQLSERVER to a disposable local SQL Server.";
                if (VendorSqlServerRequirement.IsRequired) Assert.Fail(message);
                Assert.Skip(message);
                return null;
            }

            var connection = new SqlConnectionStringBuilder(baseConnection)
            {
                InitialCatalog = $"FaranouVendorAmendment_{Guid.NewGuid():N}"
            }.ConnectionString;
            var provider = VendorTestServiceProviderFactory.Create(connection);
            try
            {
                var scope = provider.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                await db.Database.MigrateAsync(TestContext.Current.CancellationToken);
                var now = DateTimeOffset.UtcNow;
                var customer = new VendorCustomer
                {
                    Id = Guid.NewGuid(), CustomerNumber = $"C-{Guid.NewGuid():N}"[..14],
                    LegalName = "Amendment test customer", DisplayName = "Amendment test",
                    Status = "Active", CreatedAtUtc = now, UpdatedAtUtc = now
                };
                var installation = new VendorInstallation
                {
                    Id = Guid.NewGuid(), CustomerId = customer.Id, Customer = customer,
                    InstallationCode = $"I-{Guid.NewGuid():N}"[..14], Name = "Test installation",
                    Environment = "Production", Status = "Active", CreatedAtUtc = now
                };
                var draft = companyScoped ? AssertVendorCompanyDraft() : null;
                var license = new VendorLicense
                {
                    Id = Guid.NewGuid(), CustomerId = customer.Id, Customer = customer,
                    InstallationId = installation.Id, Installation = installation,
                    LicenseNumber = $"L-{Guid.NewGuid():N}"[..14], ProductCode = "FARANOU",
                    Status = "Draft", LicenseKind = LicensePayload.KindPerpetual, MaxCompanies = 5,
                    SubsystemsJson = "[\"finance\",\"sales\"]", GraceDays = 30, LastIssuedSequence = 0,
                    ValidFromUtc = now.AddMinutes(-1), CreatedAtUtc = now,
                    CompanyEntitlementsDraftJson = draft
                };
                db.AddRange(customer, installation, license);
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
                db.ApprovalRequests.Add(new VendorApprovalRequest
                {
                    Id = Guid.NewGuid(), ResourceType = "license", ResourceId = license.Id,
                    TargetStatus = "Issued", ExpectedResourceRowVersion = license.RowVersion.ToArray(),
                    RequestedByUserId = Guid.NewGuid(), RequestedAtUtc = now, Status = "Pending"
                });
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);

                var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                var trustStore = new LicenseSigningTrustStore(new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        [$"Licensing:TrustedSigningKeys:{TestKeyId}:PublicKeySubjectPublicKeyInfoBase64"] =
                            Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())
                    }).Build());
                var envelopeFactory = new VendorLicenseEnvelopeFactory(new TestSigner(key));
                var fixture = new AmendmentFixture
                {
                    Provider = provider, Scope = scope, Db = db, SigningKey = key, ConnectionString = connection,
                    LicenseIssuance = new VendorLicenseIssuanceService(
                        db, envelopeFactory, new VendorAuditWriter(db, TimeProvider.System), TimeProvider.System),
                    Issuance = new VendorLicenseAmendmentIssuanceService(
                        db, envelopeFactory, trustStore, new VendorAuditWriter(db, TimeProvider.System), TimeProvider.System),
                    Factory = envelopeFactory
                };
                return fixture;
            }
            catch
            {
                await provider.DisposeAsync();
                throw;
            }
        }

        private static string AssertVendorCompanyDraft()
        {
            Assert.True(VendorLicenseCompanyDraft.TryNormalize(
                [new VendorCompanyDraftInput(null, "Main", ["finance"], 7, null)], null, 5,
                out var json, out var error), error);
            return json!;
        }

        public async ValueTask DisposeAsync()
        {
            await Db.Database.EnsureDeletedAsync();
            Scope.Dispose();
            await Provider.DisposeAsync();
            SigningKey.Dispose();
        }
    }

    private sealed class TestSigner(ECDsa key) : ILicenseSigningProvider
    {
        public ValueTask<LicenseSigningResult> SignAsync(ReadOnlyMemory<byte> payload, CancellationToken ct = default) =>
            ValueTask.FromResult(LicenseSigningResult.Success(
                TestKeyId, LicenseAlgorithms.EcdsaP256Sha256,
                key.SignData(payload.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
    }

    /// <summary>Tries to suspend the customer and the installation from another connection while signing.</summary>
    private sealed class SuspendingSigner(ECDsa key, string connectionString) : ILicenseSigningProvider
    {
        public List<int> Errors { get; } = [];

        public async ValueTask<LicenseSigningResult> SignAsync(ReadOnlyMemory<byte> payload, CancellationToken ct = default)
        {
            foreach (var sql in new[]
                     {
                         "SET LOCK_TIMEOUT 300; UPDATE VendorCustomers SET Status = 'Suspended';",
                         "SET LOCK_TIMEOUT 300; UPDATE VendorInstallations SET Status = 'Suspended';",
                         // The lock a new approval or amendment request for this license waits on.
                         "SET LOCK_TIMEOUT 300; UPDATE VendorLicenses SET GraceDays = GraceDays;"
                     })
            {
                await using var connection = new SqlConnection(connectionString);
                await connection.OpenAsync(ct);
                await using var command = new SqlCommand(sql, connection);
                try { await command.ExecuteNonQueryAsync(ct); Errors.Add(0); }
                catch (SqlException exception) { Errors.Add(exception.Number); }
            }
            return await new TestSigner(key).SignAsync(payload, ct);
        }
    }

    private sealed class FailingAuditWriter : IVendorAuditWriter
    {
        public Task<VendorAuditWriteResult> AppendAsync(VendorAuditWriteRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Simulated audit write failure.");
    }

    [Fact]
    public async Task SupportUpdatesRequestWithoutPreviouslyGrantedPeriodIsRejected()
    {
        await using var fixture = await AmendmentFixture.OpenAsync();
        if (fixture is null) return;
        await fixture.IssueBaseLicenseAsync();

        // Real production validation path: the endpoints call ValidateRequestedPeriodsAsync
        // before storing anything, so the invalid request is never persisted as Requested.
        var (error, _) = await fixture.Issuance.ValidateRequestedPeriodsAsync(
            fixture.LicenseId, fixture.CustomerId,
            DateTimeOffset.UtcNow.AddYears(1), null, TestContext.Current.CancellationToken);

        Assert.Equal("support_period_not_previously_granted", error);
        Assert.Equal(0, await fixture.Db.LicenseAmendmentRequests.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SupportUpdatesValidationMeasuresRequestedDatesAgainstTheSignedEnvelope()
    {
        await using var fixture = await AmendmentFixture.OpenAsync();
        if (fixture is null) return;
        await fixture.IssueBaseLicenseAsync();
        var now = DateTimeOffset.UtcNow;
        // A previously granted period exists only after a signature-verified envelope carries it.
        await fixture.GrantSupportPeriodsAsync(now.AddDays(180), now.AddDays(180));

        var service = fixture.Issuance;
        var (validError, validStatus) = await service.ValidateRequestedPeriodsAsync(
            fixture.LicenseId, fixture.CustomerId, now.AddDays(365), null, TestContext.Current.CancellationToken);
        Assert.Null(validError);
        Assert.Equal(200, validStatus);
        var (validUpdatesError, _) = await service.ValidateRequestedPeriodsAsync(
            fixture.LicenseId, fixture.CustomerId, null, now.AddDays(365), TestContext.Current.CancellationToken);
        Assert.Null(validUpdatesError);
        var (supportError, _) = await service.ValidateRequestedPeriodsAsync(
            fixture.LicenseId, fixture.CustomerId, now.AddDays(180), null, TestContext.Current.CancellationToken);
        Assert.Equal("support_period_not_increased", supportError);
        var (updatesError, _) = await service.ValidateRequestedPeriodsAsync(
            fixture.LicenseId, fixture.CustomerId, null, now.AddDays(90), TestContext.Current.CancellationToken);
        Assert.Equal("updates_period_not_increased", updatesError);
        Assert.Equal(0, await fixture.Db.LicenseAmendmentRequests.CountAsync(TestContext.Current.CancellationToken));
    }
}
