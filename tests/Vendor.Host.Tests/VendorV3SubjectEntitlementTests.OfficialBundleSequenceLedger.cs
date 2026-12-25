extern alias CustomerServer;

using System.Security.Cryptography;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// D-168 sequence rules of the activation-bundle assembler against a REAL Vendor SQL Server database:
/// a stale stored snapshot is never re-signed under its old sequence; the fresh snapshot is signed and
/// persisted through the shared ledger; a repeated assembly is idempotent without consuming a sequence;
/// the next approval-backed revocation continues above the ledger; and a failed signing leaves no ledger
/// state. The floors keep the D-167 customer contract (baseline = 1, first stored revocation = 2).
/// </summary>
public sealed partial class VendorV3SubjectEntitlementTests
{
    /// <summary>Fixed controlled clock shared by the seeded fixture artifacts and the assembler: the
    /// seeded stale snapshot stays stale relative to the license but unexpired at this moment, so the
    /// ledger tests never silently start failing (or change meaning) when the wall clock advances.</summary>
    private static readonly DateTimeOffset LedgerClock = IssuedAt.AddDays(30);

    private static readonly LedgerTestClock LedgerClockTime = new(LedgerClock);

    private sealed class FailingRevocationSigner : IOfflineRevocationSigningProvider
    {
        public ValueTask<LicenseSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Simulated revocation signer outage.");
    }

    /// <summary>Seeds a legitimately signed but stale stored snapshot: issued well before the fixed license
    /// issue time (<see cref="VendorV3SubjectEntitlementTests.IssuedAt"/>), beyond the customer clock skew.
    /// The triggering license is a DEDICATED row, not <c>world.License</c>: the immutable snapshot table
    /// keeps one row per triggering license, so a later real revocation of the bundle's license must stay
    /// possible in the same database.</summary>
    private static async Task SeedStaleStoredSnapshotAsync(
        VendorWorld world, long sequence, CancellationToken ct)
    {
        var staleMoment = IssuedAt.AddHours(-2);
        var stale = await new VendorOfflineRevocationSnapshotFactory(
                new RevocationSigner(world.Keys.Revocation),
                new LedgerTestClock(staleMoment))
            .CreateAsync(sequence, Array.Empty<string>(), TimeSpan.FromDays(OfflineRevocationListValidator.MaxValidityDays), ct);
        Assert.True(stale.Succeeded, stale.ErrorCode);
        var otherLicenseId = Guid.NewGuid();
        world.Db.Licenses.Add(new VendorLicense
        {
            Id = otherLicenseId, CustomerId = world.Customer.Id, InstallationId = null,
            LicenseNumber = "L-" + Guid.NewGuid().ToString("N")[..12], ProductCode = "faranou-accounting",
            Status = "Issued", LicenseKind = LicensePayload.KindPerpetual, MaxCompanies = 1,
            LastIssuedSequence = 1, ValidFromUtc = DateTimeOffset.UtcNow.AddDays(-1),
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        await world.Db.SaveChangesAsync(ct);
        await AddSnapshotRowAsync(world, stale.Envelope!, sequence, otherLicenseId);
    }

    private sealed class LedgerTestClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private static OfflineRevocationSigningTrustStore RevocationTrustStore(ActivationKeys keys) => new(
    [
        new OfflineRevocationSigningTrustedKeyOptions
        {
            KeyId = ActivationRevocationKid,
            PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(keys.Revocation.ExportSubjectPublicKeyInfo())
        }
    ]);

    private static VendorOfflineRevocationIssuanceService RevocationIssuanceService(
        VendorWorld world, VendorApprovalRequest approval) => new(
        world.Db,
        new VendorOfflineRevocationSnapshotFactory(
            new RevocationSigner(world.Keys.Revocation), LedgerClockTime),
        RevocationTrustStore(world.Keys),
        Options.Create(new VendorOfflineRevocationOptions { SnapshotValidityDays = 30 }),
        new VendorAuditWriter(world.Db, TimeProvider.System),
        LedgerClockTime,
        NullLogger<VendorOfflineRevocationIssuanceService>.Instance);

    [Fact]
    public async Task OfficialBundle_Assembler_SignsAFreshMonotonicSnapshot_WhenTheStoredSnapshotIsStale_AndReusesItOnRepeat()
    {
        await using var world = await OpenVendorWorldAsync(withSnapshot: false, packageSignedAtUtc: LedgerClock);
        if (world is null) return;
        var ct = TestContext.Current.CancellationToken;
        var package = await world.Db.ProvisioningRequests.SingleAsync(ct);
        await SeedStaleStoredSnapshotAsync(world, VendorActivationBundleAssembler.BaselineSequence, ct);

        var first = await world.Assembler(revocationSigner: new RevocationSigner(world.Keys.Revocation), timeProvider: LedgerClockTime)
            .AssembleAsync(Guid.NewGuid(), world.License.Id, [package.Id], Corr(), ct);
        Assert.True(first.Succeeded, first.ErrorCode);
        using var firstPayload = JsonDocument.Parse(first.Bundle!.RevocationSnapshot!.PayloadJson);
        var freshSequence = VendorActivationBundleAssembler.BaselineSequence + 1;
        Assert.Equal(freshSequence, firstPayload.RootElement.GetProperty("sequence").GetInt64());

        // The stale stored snapshot keeps its immutable row; the fresh snapshot lives in the ledger.
        var storedSequences = await world.Db.SignedRevocationSnapshots.AsNoTracking()
            .Select(item => item.Sequence).ToListAsync(ct);
        Assert.Equal(new long[] { VendorActivationBundleAssembler.BaselineSequence }, storedSequences);
        var ledger = await world.Db.OfflineRevocationLedgers.AsNoTracking().SingleAsync(ct);
        Assert.Equal(freshSequence, ledger.LastIssuedSequence);
        Assert.False(string.IsNullOrWhiteSpace(ledger.LastEnvelopeJson));
        Assert.Equal(VendorOfflineRevocationSequence.Sha256Hex(first.Bundle!.RevocationSnapshot!.PayloadJson), ledger.LastEnvelopePayloadSha256);

        // A repeated assembly reuses the persisted bundle snapshot verbatim: same bundle, no new sequence.
        var again = await world.Assembler(revocationSigner: new RevocationSigner(world.Keys.Revocation), timeProvider: LedgerClockTime)
            .AssembleAsync(Guid.NewGuid(), world.License.Id, [package.Id], Corr(), ct);
        Assert.Equal(first.BundleJson, again.BundleJson);
        var ledgerAfterRepeat = await world.Db.OfflineRevocationLedgers.AsNoTracking().SingleAsync(ct);
        Assert.Equal(ledger.LastIssuedSequence, ledgerAfterRepeat.LastIssuedSequence);
        Assert.Equal(ledger.LastEnvelopePayloadSha256, ledgerAfterRepeat.LastEnvelopePayloadSha256);
        Assert.Equal(new long[] { VendorActivationBundleAssembler.BaselineSequence },
            await world.Db.SignedRevocationSnapshots.AsNoTracking().Select(item => item.Sequence).ToListAsync(ct));
    }

    [Fact]
    public async Task OfficialBundle_NextApprovalRevocationContinuesAboveTheLedger_AndTheLicenseIsThenRevoked()
    {
        await using var world = await OpenVendorWorldAsync(withSnapshot: false, packageSignedAtUtc: LedgerClock);
        if (world is null) return;
        var ct = TestContext.Current.CancellationToken;
        var package = await world.Db.ProvisioningRequests.SingleAsync(ct);
        await SeedStaleStoredSnapshotAsync(world, VendorActivationBundleAssembler.BaselineSequence, ct);

        var first = await world.Assembler(revocationSigner: new RevocationSigner(world.Keys.Revocation), timeProvider: LedgerClockTime)
            .AssembleAsync(Guid.NewGuid(), world.License.Id, [package.Id], Corr(), ct);
        Assert.True(first.Succeeded, first.ErrorCode);
        var bundleSequence = VendorActivationBundleAssembler.BaselineSequence + 1;

        // The approval-backed revocation continues from the ledger, never colliding with the bundle sequence.
        var license = await world.Db.Licenses.AsNoTracking().SingleAsync(item => item.Id == world.License.Id, ct);
        var approval = new VendorApprovalRequest
        {
            Id = Guid.NewGuid(), ResourceType = "license", ResourceId = license.Id, TargetStatus = "Revoked",
            ExpectedResourceRowVersion = license.RowVersion.ToArray(), RequestedByUserId = Guid.NewGuid(),
            RequestedAtUtc = DateTimeOffset.UtcNow, Status = "Pending"
        };
        world.Db.ApprovalRequests.Add(approval);
        await world.Db.SaveChangesAsync(ct);

        var issuance = RevocationIssuanceService(world, approval);
        await using (var tx = await world.Db.Database.BeginTransactionAsync(ct))
        {
            var result = await issuance.RevokeApprovedAsync(
                approval, Guid.NewGuid(), approval.RowVersion.ToArray(), null, Corr(), ct);
            Assert.True(result.Succeeded, result.ErrorCode);
            await tx.CommitAsync(ct);
        }

        world.Db.ChangeTracker.Clear();
        var stored = await world.Db.SignedRevocationSnapshots.AsNoTracking()
            .OrderBy(item => item.Sequence).ToListAsync(ct);
        Assert.Equal(new long[] { VendorActivationBundleAssembler.BaselineSequence, bundleSequence + 1 },
            stored.Select(item => item.Sequence));
        var ledger = await world.Db.OfflineRevocationLedgers.AsNoTracking().SingleAsync(ct);
        Assert.Equal(bundleSequence + 1, ledger.LastIssuedSequence);

        // The bundle snapshot was never written into the immutable table; only the ledger carried it.
        var bundleDigest = VendorOfflineRevocationSequence.Sha256Hex(
            first.Bundle!.RevocationSnapshot!.PayloadJson);
        Assert.DoesNotContain(stored, item => item.PayloadSha256 == bundleDigest);

        // A new assembly after the revocation refuses the revoked license: the license state check
        // answers first (license_inactive), so the snapshot path is never even reached.
        var after = await world.Assembler(revocationSigner: new RevocationSigner(world.Keys.Revocation), timeProvider: LedgerClockTime)
            .AssembleAsync(Guid.NewGuid(), world.License.Id, [package.Id], Corr(), ct);
        Assert.False(after.Succeeded);
        Assert.Equal("activation_bundle_license_inactive", after.ErrorCode);
    }

    [Fact]
    public async Task OfficialBundle_Assembler_FailedBundleSigning_LeavesNoLedgerSequenceState()
    {
        await using var world = await OpenVendorWorldAsync(withSnapshot: false, packageSignedAtUtc: LedgerClock);
        if (world is null) return;
        var ct = TestContext.Current.CancellationToken;
        var package = await world.Db.ProvisioningRequests.SingleAsync(ct);
        await SeedStaleStoredSnapshotAsync(world, VendorActivationBundleAssembler.BaselineSequence, ct);

        var result = await world.Assembler(revocationSigner: new FailingRevocationSigner(), timeProvider: LedgerClockTime)
            .AssembleAsync(Guid.NewGuid(), world.License.Id, [package.Id], Corr(), ct);
        Assert.False(result.Succeeded);
        Assert.Equal("activation_bundle_revocation_snapshot_stale", result.ErrorCode);
        Assert.Null(result.BundleJson);

        // The rolled-back allocation consumed nothing: the next assembly still takes the next sequence.
        var ledger = await world.Db.OfflineRevocationLedgers.AsNoTracking().SingleAsync(ct);
        Assert.Equal(0, ledger.LastIssuedSequence);
        Assert.Null(ledger.LastEnvelopeJson);
        var retry = await world.Assembler(revocationSigner: new RevocationSigner(world.Keys.Revocation), timeProvider: LedgerClockTime)
            .AssembleAsync(Guid.NewGuid(), world.License.Id, [package.Id], Corr(), ct);
        Assert.True(retry.Succeeded, retry.ErrorCode);
        using var payload = JsonDocument.Parse(retry.Bundle!.RevocationSnapshot!.PayloadJson);
        Assert.Equal(VendorActivationBundleAssembler.BaselineSequence + 1,
            payload.RootElement.GetProperty("sequence").GetInt64());
    }

    [Fact]
    public async Task OfficialBundle_Assembler_KeepsTheD167Floors_WithNoLedgerAndNoStoredSnapshot()
    {
        await using var world = await OpenVendorWorldAsync(withSnapshot: false, packageSignedAtUtc: LedgerClock);
        if (world is null) return;
        var ct = TestContext.Current.CancellationToken;
        var package = await world.Db.ProvisioningRequests.SingleAsync(ct);

        var baseline = await world.Assembler(revocationSigner: new RevocationSigner(world.Keys.Revocation), timeProvider: LedgerClockTime)
            .AssembleAsync(Guid.NewGuid(), world.License.Id, [package.Id], Corr(), ct);
        Assert.True(baseline.Succeeded, baseline.ErrorCode);
        using var baselinePayload = JsonDocument.Parse(baseline.Bundle!.RevocationSnapshot!.PayloadJson);
        Assert.Equal(VendorActivationBundleAssembler.BaselineSequence, baselinePayload.RootElement.GetProperty("sequence").GetInt64());
        Assert.Empty(await world.Db.SignedRevocationSnapshots.ToListAsync(ct));
        var ledger = await world.Db.OfflineRevocationLedgers.AsNoTracking().SingleAsync(ct);
        Assert.Equal(VendorActivationBundleAssembler.BaselineSequence, ledger.LastIssuedSequence);

        // The first stored revocation of this database must still land above the baseline (D-167 contract).
        var nextRevocationSequence = await VendorOfflineRevocationSequence.AllocateNextAsync(
            world.Db, VendorOfflineRevocationSequence.RevocationFloor, ct);
        Assert.Equal(VendorActivationBundleAssembler.BaselineSequence + 1, nextRevocationSequence);
    }

    /// <summary>CodeRabbit round 3: retiring the revocation signing key must not strand bundle
    /// refresh. A ledger envelope signed by a key that is no longer trusted is replaced by a fresh
    /// snapshot with a HIGHER monotonic sequence, signed by the currently trusted key and rebuilt
    /// from the current revoked state; the retired key is never re-trusted and the old sequence
    /// stays the high-water mark.</summary>
    [Fact]
    public async Task OfficialBundle_Assembler_ReplacesALedgerEnvelopeSignedByARetiredKey_WithAFreshTrustedSnapshot()
    {
        await using var world = await OpenVendorWorldAsync(withSnapshot: false, packageSignedAtUtc: LedgerClock);
        if (world is null) return;
        var ct = TestContext.Current.CancellationToken;
        var package = await world.Db.ProvisioningRequests.SingleAsync(ct);

        // Simulate an earlier ledger generation signed by a key that has since been retired: its
        // KeyId is NOT in the assembler's trust store, the sequence advanced to 4, and the envelope
        // itself is well-formed and unexpired (only the key policy changed).
        using var retiredKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        const string retiredKeyId = "vendor-rev-retired-kid";
        var retiredEnvelope = await new VendorOfflineRevocationSnapshotFactory(
                new NamedRevocationSigner(retiredKey, retiredKeyId), LedgerClockTime)
            .CreateAsync(4, Array.Empty<string>(), TimeSpan.FromDays(30), ct);
        Assert.True(retiredEnvelope.Succeeded, retiredEnvelope.ErrorCode);
        // The migrated database already carries the seeded singleton ledger row: update it instead
        // of inserting a second one (the primary key is the singleton id).
        var ledgerRow = await world.Db.OfflineRevocationLedgers.SingleAsync(ct);
        ledgerRow.LastIssuedSequence = 4;
        ledgerRow.LastEnvelopeJson = JsonSerializer.Serialize(retiredEnvelope.Envelope, VendorOfflineRevocationSequence.EnvelopeJsonOptions);
        ledgerRow.LastEnvelopeKeyId = retiredKeyId;
        ledgerRow.LastEnvelopeAlgorithm = LicenseAlgorithms.EcdsaP256Sha256;
        ledgerRow.LastEnvelopePayloadSha256 = VendorOfflineRevocationSequence.Sha256Hex(retiredEnvelope.Envelope!.PayloadJson);
        ledgerRow.LastEnvelopeIssuedAtUtc = LedgerClock;
        ledgerRow.UpdatedAtUtc = LedgerClock;
        await world.Db.SaveChangesAsync(ct);
        world.Db.ChangeTracker.Clear();

        var result = await world.Assembler(revocationSigner: new RevocationSigner(world.Keys.Revocation), timeProvider: LedgerClockTime)
            .AssembleAsync(Guid.NewGuid(), world.License.Id, [package.Id], Corr(), ct);
        Assert.True(result.Succeeded, result.ErrorCode);

        // The replacement is signed by the CURRENTLY trusted key and continues ABOVE the retired
        // generation's sequence (high-water mark retained, never reused).
        using var payload = JsonDocument.Parse(result.Bundle!.RevocationSnapshot!.PayloadJson);
        Assert.Equal(5, payload.RootElement.GetProperty("sequence").GetInt64());
        Assert.Equal(ActivationRevocationKid, result.Bundle!.RevocationSnapshot!.KeyId);
        var ledger = await world.Db.OfflineRevocationLedgers.AsNoTracking().SingleAsync(ct);
        Assert.Equal(5, ledger.LastIssuedSequence);
        Assert.Equal(ActivationRevocationKid, ledger.LastEnvelopeKeyId);
    }

    /// <summary>Revocation signer with an explicit KeyId, for simulating a retired/rotated key generation.</summary>
    private sealed class NamedRevocationSigner(ECDsa key, string keyId) : IOfflineRevocationSigningProvider
    {
        public ValueTask<LicenseSigningResult> SignAsync(ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(LicenseSigningResult.Success(keyId, LicenseAlgorithms.EcdsaP256Sha256,
                key.SignData(canonicalPayload.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
    }
}
