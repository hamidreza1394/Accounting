extern alias CustomerServer;

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;
using CDomain = global::Domain;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// The OFFICIAL Vendor bundle path: <see cref="VendorActivationBundleAssembler"/> composes the bundle from artifacts that are
/// persisted in a REAL Vendor database (signed license envelope, signed provisioning package, signed revocation snapshot),
/// the bundle is delivered to a REAL Customer Host over HTTP on a REAL Customer SQL Server database, the Host restarts, and the
/// installed license is evaluated again.
///
/// Declared limits: (1) the three artifacts are produced by the real Vendor code (license draft/builder/envelope factory,
/// revocation snapshot factory, canonical provisioning payload + provisioning-signer contract) and INSERTED into the Vendor
/// database by the test, because the approval workflow cannot yet issue a provisioning package for a V3 license (the company-bound
/// package gate is closed and the Vendor provisioning resolver only understands payload v2, see handoff); (2) the Customer's
/// revocation step is the test stand-in over the real <c>OfflineRevocationConsumer</c> until #949 is on main; (3) Windows CNG/TPM
/// is a stand-in. Nothing here opens <c>VendorV3IssuanceGate</c> or the company-reference gate.
/// </summary>
public sealed partial class VendorV3SubjectEntitlementTests
{
    private sealed record VendorWorld(
        VendorProvisioningLicenseResolverSqlServerTests.Fixture Fixture, ActivationKeys Keys, VendorActivationMaterial Material,
        VendorCustomer Customer, VendorInstallation Installation, VendorLicense License) : IAsyncDisposable
    {
        public VendorDbContext Db => Fixture.Db;

        public VendorActivationBundleAssembler Assembler(
            ECDsa? licenseKeyOverride = null, string? provisioningKid = null, string? revocationKid = null,
            IOfflineRevocationSigningProvider? revocationSigner = null, TimeProvider? timeProvider = null) => new(
            Db,
            new LicenseSigningTrustStore(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Licensing:TrustedSigningKeys:" + ImportKid + ":PublicKeySubjectPublicKeyInfoBase64"] =
                    Convert.ToBase64String((licenseKeyOverride ?? Keys.License).ExportSubjectPublicKeyInfo())
            }).Build()),
            new ProvisioningPackageSigningTrustStore([new ProvisioningPackageSigningTrustedKeyOptions
            {
                KeyId = provisioningKid ?? ActivationProvisioningKid,
                PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(Keys.Provisioning.ExportSubjectPublicKeyInfo())
            }]),
            new OfflineRevocationSigningTrustStore([new OfflineRevocationSigningTrustedKeyOptions
            {
                KeyId = revocationKid ?? ActivationRevocationKid,
                PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(Keys.Revocation.ExportSubjectPublicKeyInfo())
            }]),
            Fixture.Scope.ServiceProvider.GetRequiredService<IVendorAuditWriter>(),
            timeProvider ?? TimeProvider.System,
            new VendorOfflineRevocationSnapshotFactory(
                revocationSigner ?? new UnavailableOfflineRevocationSigningProvider(), timeProvider ?? TimeProvider.System),
            // A baseline list needs the same explicit validity policy as a real revocation (no default).
            Options.Create(new VendorOfflineRevocationOptions { SnapshotValidityDays = revocationSigner is null ? 0 : 30 }));

        public async Task<int> AuditCountAsync(CancellationToken ct) =>
            await Db.Set<VendorAuditEvent>().CountAsync(item => item.ActionCode == "vendor.activation-bundle.assembled", ct);

        public async ValueTask DisposeAsync()
        {
            Keys.Dispose();
            await VendorProvisioningLicenseResolverSqlServerTests.CleanupAsync(Fixture);
        }
    }

    private static string Corr() => Guid.NewGuid().ToString("D");

    private sealed record SeededVendorArtifacts(
        VendorActivationMaterial Material, VendorCustomer Customer, VendorInstallation Installation, VendorLicense License, Guid PackageRowId);

    private static async Task<VendorWorld?> OpenVendorWorldAsync(bool withSnapshot = true, DateTimeOffset? packageSignedAtUtc = null)
    {
        var fixture = await VendorProvisioningLicenseResolverSqlServerTests.OpenAsync();
        if (fixture is null) return null;
        var keys = new ActivationKeys();
        try
        {
            var seeded = await SeedVendorArtifactsAsync(fixture.Db, keys, withSnapshot, TestContext.Current.CancellationToken, packageSignedAtUtc);
            return new VendorWorld(fixture, keys, seeded.Material, seeded.Customer, seeded.Installation, seeded.License);
        }
        catch
        {
            keys.Dispose();
            await VendorProvisioningLicenseResolverSqlServerTests.CleanupAsync(fixture);
            throw;
        }
    }

    /// <summary>
    /// Seeds a Vendor database with artifacts produced by the real Vendor builders/signers, inserted directly (stand-in for the
    /// approval workflow, which cannot issue v3 while the code-locked <c>VendorV3IssuanceGate</c> is closed).
    /// </summary>
    private static async Task<SeededVendorArtifacts> SeedVendorArtifactsAsync(
        VendorDbContext db, ActivationKeys keys, bool withSnapshot, CancellationToken ct,
        DateTimeOffset? packageSignedAtUtc = null)
    {
        var material = await IssueActivationMaterialAsync(keys, packageSignedAtUtc: packageSignedAtUtc);
        var now = DateTimeOffset.UtcNow;
        var customer = new VendorCustomer
        {
            Id = StableCustomerId, CustomerNumber = ActivationCustomerReference, LegalName = "Official bundle customer",
            DisplayName = "Official bundle", Status = "Active", CreatedAtUtc = now, UpdatedAtUtc = now
        };
        var installation = new VendorInstallation
        {
            Id = StableInstallationId, CustomerId = customer.Id, Customer = customer, InstallationCode = "INS-TEST-0001",
            Name = "Official bundle installation", Environment = "Production", Status = "Active", DeploymentType = "Dedicated", CreatedAtUtc = now
        };
        var payload = material.License.Payload;
        var license = new VendorLicense
        {
            Id = StableLicenseId, CustomerId = customer.Id, Customer = customer, InstallationId = installation.Id, Installation = installation,
            LicenseNumber = "L-" + Guid.NewGuid().ToString("N")[..12], ProductCode = payload.ProductCode, Status = "Issued",
            LicenseKind = payload.LicenseKind, MaxCompanies = payload.Limits.MaxCompanies, GraceDays = payload.GraceDays,
            LastIssuedSequence = payload.Sequence, ValidFromUtc = payload.NotBeforeUtc ?? now.AddMinutes(-1), CreatedAtUtc = now
        };
        db.AddRange(customer, installation, license);
        await db.SaveChangesAsync(ct);
        // GraceDays has a database default; a 0 on insert would silently become the default, so align the stored row
        // with the signed payload (the resolver binds the two).
        await db.Licenses.Where(item => item.Id == license.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.GraceDays, payload.GraceDays), ct);
        db.Entry(license).State = EntityState.Detached;
        license = await db.Licenses.SingleAsync(item => item.Id == license.Id, ct);

        var envelope = JsonSerializer.Deserialize<LicenseEnvelope>(material.License.EnvelopeJson, JsonSerializerOptions.Web)!;
        db.SignedLicenseEnvelopes.Add(new VendorSignedLicenseEnvelope
        {
            Id = Guid.NewGuid(), LicenseId = license.Id, Sequence = payload.Sequence, KeyId = ImportKid,
            Algorithm = LicenseAlgorithms.EcdsaP256Sha256, EnvelopeJson = JsonSerializer.Serialize(envelope),
            PayloadSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(envelope.PayloadJson))).ToLowerInvariant(),
            CreatedAtUtc = now
        });
        await db.SaveChangesAsync(ct);
        var packageRow = await AddPackageRowAsync(db, customer, installation, material.Package, "PendingDelivery");
        if (withSnapshot) await AddSnapshotRowAsync(db, material.Snapshot, 1, license.Id);
        return new SeededVendorArtifacts(material, customer, installation, license, packageRow.Id);
    }

    private static Task<VendorProvisioningRequest> AddPackageRowAsync(VendorWorld world, CustomerProvisioningPackage package, string status) =>
        AddPackageRowAsync(world.Db, world.Customer, world.Installation, package, status);

    private static async Task<VendorProvisioningRequest> AddPackageRowAsync(
        VendorDbContext db, VendorCustomer customer, VendorInstallation installation, CustomerProvisioningPackage package, string status)
    {
        var payload = JsonSerializer.Deserialize<CustomerProvisioningPayload>(package.PayloadJson, JsonSerializerOptions.Web)!;
        var row = new VendorProvisioningRequest
        {
            Id = Guid.NewGuid(), CustomerId = customer.Id, InstallationId = installation.Id, RequestId = payload.RequestId,
            Nonce = payload.Nonce, PayloadJson = package.PayloadJson,
            PayloadSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(package.PayloadJson))).ToLowerInvariant(),
            Status = status, KeyId = package.KeyId, Algorithm = package.Algorithm, SignatureBase64 = package.SignatureBase64,
            CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow, SignedAtUtc = DateTimeOffset.UtcNow
        };
        db.ProvisioningRequests.Add(row);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return row;
    }

    private static Task AddSnapshotRowAsync(VendorWorld world, OfflineRevocationListEnvelope envelope, long sequence, Guid triggeringLicenseId) =>
        AddSnapshotRowAsync(world.Db, envelope, sequence, triggeringLicenseId);

    private static async Task AddSnapshotRowAsync(VendorDbContext db, OfflineRevocationListEnvelope envelope, long sequence, Guid triggeringLicenseId)
    {
        var approval = new VendorApprovalRequest
        {
            Id = Guid.NewGuid(), ResourceType = "license", ResourceId = triggeringLicenseId, TargetStatus = "Revoked",
            ExpectedResourceRowVersion = new byte[8], RequestedByUserId = Guid.NewGuid(), RequestedAtUtc = DateTimeOffset.UtcNow, Status = "Approved"
        };
        db.Add(approval);
        db.SignedRevocationSnapshots.Add(new VendorSignedRevocationSnapshot
        {
            Id = Guid.NewGuid(), ApprovalRequestId = approval.Id, TriggeringLicenseId = triggeringLicenseId, Sequence = sequence,
            ListId = JsonDocument.Parse(envelope.PayloadJson).RootElement.GetProperty("listId").GetString()!,
            KeyId = envelope.KeyId, Algorithm = envelope.Algorithm, EnvelopeJson = JsonSerializer.Serialize(envelope),
            PayloadSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(envelope.PayloadJson))).ToLowerInvariant(),
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task OfficialBundle_AssembledByVendor_ActivatesRealCustomerHost_Restarts_AndKeepsTheVendorEntitlements()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        await using var world = await OpenVendorWorldAsync();
        if (world is null) return;
        var ct = TestContext.Current.CancellationToken;
        var package = await world.Db.ProvisioningRequests.SingleAsync(ct);

        var assembled = await world.Assembler().AssembleAsync(Guid.NewGuid(), world.License.Id, [package.Id], Corr(), ct);
        Assert.True(assembled.Succeeded, assembled.ErrorCode);
        Assert.Equal(1, await world.AuditCountAsync(ct));

        // Idempotent: the same persisted artifacts give the same bundle.
        var again = await world.Assembler().AssembleAsync(Guid.NewGuid(), world.License.Id, [package.Id], Corr(), ct);
        Assert.Equal(assembled.BundleJson, again.BundleJson);
        Assert.Equal(2, await world.AuditCountAsync(ct));

        var installationId = world.Material.License.InstallationId;
        var revocation = new DurableRevocationState();
        string token;
        await using (var host = new ActivationHost(customer, world.Keys, revocation, installationId))
        {
            Assert.Equal((0, 0, 0), await ActivationCountsAsync(customer, ct));
            var activated = await host.ActivateAsync(assembled.BundleJson!, ct);
            Assert.True(activated.Status == HttpStatusCode.OK, activated.Body);
            token = JsonDocument.Parse(activated.Body).RootElement.GetProperty("companies")[0].GetProperty("enrollmentToken").GetString()!;
            Assert.Equal((1, 1, 1), await ActivationCountsAsync(customer, ct));
            Assert.Equal("active", (await host.StatusAsync(ct)).GetProperty("state").GetString());
        }

        await using (var host = new ActivationHost(customer, world.Keys, revocation, installationId))
        {
            Assert.Equal("active", (await host.StatusAsync(ct)).GetProperty("state").GetString());
            var repeated = await host.ActivateAsync(assembled.BundleJson!, ct);
            Assert.True(repeated.Status == HttpStatusCode.OK, repeated.Body);
            Assert.Equal((1, 1, 1), await ActivationCountsAsync(customer, ct));
            await host.CompleteEnrollmentAsync(token, ct);
        }

        await using (var host = new ActivationHost(customer, world.Keys, revocation, installationId))
        {
            Assert.Equal(HttpStatusCode.Redirect, await host.LoginAsync(ct));
        }

        // Entitlements after the restart come from the Vendor-signed license: 'finance' is usable, 'sales' (never bought) is not.
        await using var run = customer.Open(world.Keys.License, enforcement: true, mode: "Dedicated");
        var evaluated = await run.Runtime.EvaluateCurrentAsync(installationId, ct);
        Assert.True(evaluated.IsUsable, evaluated.ErrorCode);
        var entitlement = evaluated.ValidatedPayload!.CompanyEntitlements!.Single()!;
        Assert.Equal(world.Material.CompanyReference, entitlement.CompanyReference);
        Assert.Equal(["finance"], entitlement.Modules);
        Assert.DoesNotContain("sales", entitlement.Modules!);

        // Replay / downgrade (service level, declared): a re-signed copy of the installed sequence is refused and nothing changes.
        var replay = await IssueSequenceAsync(world.Keys.License, 1);
        var replayed = await run.Import.ImportAsync(replay.EnvelopeJson, installationId, null, ct);
        Assert.False(replayed.Success);
        Assert.Equal("license_sequence_replay_or_downgrade", replayed.ErrorCode);
        Assert.Equal(1, await customer.CountInstalledAsync(ct));
    }

    [Fact]
    public async Task OfficialBundle_Assembler_RefusesIncompleteOrInconsistentInputs_AndLeavesNoAuditAndNoBundle()
    {
        await using var world = await OpenVendorWorldAsync();
        if (world is null) return;
        var ct = TestContext.Current.CancellationToken;
        var package = await world.Db.ProvisioningRequests.SingleAsync(ct);
        var license = world.License;
        var expectedCode = new List<(string Label, Func<Task<VendorActivationBundleResult>> Act, string Code)>();

        // request shape
        expectedCode.Add(("no package", () => world.Assembler().AssembleAsync(Guid.NewGuid(), license.Id, [], Corr(), ct), "activation_bundle_request_invalid"));
        expectedCode.Add(("duplicate package id", () => world.Assembler().AssembleAsync(Guid.NewGuid(), license.Id, [package.Id, package.Id], Corr(), ct), "activation_bundle_request_invalid"));
        expectedCode.Add(("unknown package", () => world.Assembler().AssembleAsync(Guid.NewGuid(), license.Id, [Guid.NewGuid()], Corr(), ct), "activation_bundle_package_not_found"));
        expectedCode.Add(("unknown license", () => world.Assembler().AssembleAsync(Guid.NewGuid(), Guid.NewGuid(), [package.Id], Corr(), ct), "activation_bundle_license_not_found"));
        // trust
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        expectedCode.Add(("license key not trusted", () => world.Assembler(licenseKeyOverride: otherKey).AssembleAsync(Guid.NewGuid(), license.Id, [package.Id], Corr(), ct), "activation_bundle_license_invalid"));
        expectedCode.Add(("package key not trusted", () => world.Assembler(provisioningKid: "another-kid").AssembleAsync(Guid.NewGuid(), license.Id, [package.Id], Corr(), ct), "activation_bundle_package_key_untrusted"));
        expectedCode.Add(("revocation key not trusted", () => world.Assembler(revocationKid: "another-kid").AssembleAsync(Guid.NewGuid(), license.Id, [package.Id], Corr(), ct), "activation_bundle_revocation_key_untrusted"));

        foreach (var (label, act, code) in expectedCode)
        {
            var result = await act();
            Assert.False(result.Succeeded, label);
            Assert.Equal(code, result.ErrorCode);
            Assert.Null(result.BundleJson);
        }

        // inconsistent / not-ready artifacts
        var notReady = await AddPackageRowAsync(world,
            await SignActivationPackageAsync(world.Keys, license.Id.ToString("D"), 1, world.Material.CompanyReference, world.Material.License.InstallationId), "AwaitingSigner");
        var otherCompany = await AddPackageRowAsync(world,
            await SignActivationPackageAsync(world.Keys, license.Id.ToString("D"), 1, "company-not-entitled", world.Material.License.InstallationId), "PendingDelivery");
        var beyondModules = await AddPackageRowAsync(world,
            await SignActivationPackageAsync(world.Keys, license.Id.ToString("D"), 1, world.Material.CompanyReference, world.Material.License.InstallationId, ["finance", "sales"]), "PendingDelivery");
        var otherSequence = await AddPackageRowAsync(world,
            await SignActivationPackageAsync(world.Keys, license.Id.ToString("D"), 9, world.Material.CompanyReference, world.Material.License.InstallationId), "PendingDelivery");
        var otherInstallation = await AddPackageRowAsync(world,
            await SignActivationPackageAsync(world.Keys, license.Id.ToString("D"), 1, world.Material.CompanyReference, Guid.NewGuid().ToString("D")), "PendingDelivery");
        var duplicateCompany = await AddPackageRowAsync(world,
            await SignActivationPackageAsync(world.Keys, license.Id.ToString("D"), 1, world.Material.CompanyReference, world.Material.License.InstallationId), "PendingDelivery");
        foreach (var (label, ids, code) in new (string, Guid[], string)[]
                 {
                     ("package not signed yet", [notReady.Id], "activation_bundle_package_not_ready"),
                     ("company the license does not entitle", [otherCompany.Id], "activation_bundle_binding_mismatch"),
                     ("module beyond the license", [beyondModules.Id], "activation_bundle_package_not_entitled"),
                     ("another license sequence", [otherSequence.Id], "activation_bundle_binding_mismatch"),
                     ("another installation", [otherInstallation.Id], "activation_bundle_binding_mismatch"),
                     ("two packages for one company", [package.Id, duplicateCompany.Id], "activation_bundle_package_duplicate")
                 })
        {
            var result = await world.Assembler().AssembleAsync(Guid.NewGuid(), license.Id, ids, Corr(), ct);
            Assert.False(result.Succeeded, label);
            Assert.Equal(code, result.ErrorCode);
        }

        // stored envelope tampered after signing (digest no longer matches) and license no longer issued
        var envelopeRow = await world.Db.SignedLicenseEnvelopes.SingleAsync(ct);
        var original = envelopeRow.PayloadSha256;
        envelopeRow.PayloadSha256 = new string('0', 64);
        await world.Db.SaveChangesAsync(ct);
        Assert.Equal("activation_bundle_license_envelope_invalid",
            (await world.Assembler().AssembleAsync(Guid.NewGuid(), license.Id, [package.Id], Corr(), ct)).ErrorCode);
        envelopeRow.PayloadSha256 = original;
        await world.Db.SaveChangesAsync(ct);

        var tracked = await world.Db.Licenses.SingleAsync(ct);
        tracked.Status = "Suspended";
        await world.Db.SaveChangesAsync(ct);
        Assert.Equal("activation_bundle_license_inactive",
            (await world.Assembler().AssembleAsync(Guid.NewGuid(), license.Id, [package.Id], Corr(), ct)).ErrorCode);
        tracked.Status = "Issued";
        await world.Db.SaveChangesAsync(ct);

        // revocation: a newer signed snapshot that revokes this license blocks the bundle; a missing snapshot also blocks it
        var revoked = await new VendorOfflineRevocationSnapshotFactory(new RevocationSigner(world.Keys.Revocation), TimeProvider.System)
            .CreateAsync(2, [license.Id.ToString("D")], TimeSpan.FromDays(30), ct);
        Assert.True(revoked.Succeeded, revoked.ErrorCode);
        var otherLicenseId = Guid.NewGuid();
        world.Db.Licenses.Add(new VendorLicense
        {
            Id = otherLicenseId, CustomerId = world.Customer.Id, InstallationId = null, LicenseNumber = "L-" + Guid.NewGuid().ToString("N")[..12],
            ProductCode = "faranou-accounting", Status = "Issued", LicenseKind = LicensePayload.KindPerpetual, MaxCompanies = 1,
            ValidFromUtc = DateTimeOffset.UtcNow.AddDays(-1), CreatedAtUtc = DateTimeOffset.UtcNow
        });
        await world.Db.SaveChangesAsync(ct);
        await AddSnapshotRowAsync(world, revoked.Envelope!, 2, otherLicenseId);
        Assert.Equal("activation_bundle_license_revoked",
            (await world.Assembler().AssembleAsync(Guid.NewGuid(), license.Id, [package.Id], Corr(), ct)).ErrorCode);

        // None of the refusals was audited as an assembled bundle.
        Assert.Equal(0, await world.AuditCountAsync(ct));
    }

    [Fact]
    public async Task OfficialBundle_Assembler_RefusesWhenNoSignedRevocationSnapshotExists_AndWritesNoAudit()
    {
        await using var world = await OpenVendorWorldAsync(withSnapshot: false);
        if (world is null) return;
        var ct = TestContext.Current.CancellationToken;
        var package = await world.Db.ProvisioningRequests.SingleAsync(ct);
        var result = await world.Assembler().AssembleAsync(Guid.NewGuid(), world.License.Id, [package.Id], Corr(), ct);
        Assert.False(result.Succeeded);
        Assert.Equal("activation_bundle_revocation_snapshot_missing", result.ErrorCode);
        Assert.Null(result.BundleJson);
        Assert.Equal(0, await world.AuditCountAsync(ct));
    }

    [Fact]
    public async Task OfficialBundle_Assembler_SignsABaselineList_WhenNoRevocationWasEverRecorded()
    {
        await using var world = await OpenVendorWorldAsync(withSnapshot: false);
        if (world is null) return;
        var ct = TestContext.Current.CancellationToken;
        var package = await world.Db.ProvisioningRequests.SingleAsync(ct);

        var result = await world.Assembler(revocationSigner: new RevocationSigner(world.Keys.Revocation))
            .AssembleAsync(Guid.NewGuid(), world.License.Id, [package.Id], Corr(), ct);

        Assert.True(result.Succeeded, result.ErrorCode);
        using var payload = JsonDocument.Parse(result.Bundle!.RevocationSnapshot!.PayloadJson);
        Assert.Equal(VendorActivationBundleAssembler.BaselineSequence, payload.RootElement.GetProperty("sequence").GetInt64());
        Assert.Empty(payload.RootElement.GetProperty("revokedLicenseIds").EnumerateArray());
        // The baseline belongs to the file only; the table keeps recording approved revocations.
        Assert.Empty(await world.Db.SignedRevocationSnapshots.ToListAsync(ct));
    }
}
