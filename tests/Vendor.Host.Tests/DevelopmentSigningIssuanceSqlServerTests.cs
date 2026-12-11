using System.Security.Cryptography;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Host.Signing.Development;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// End to end proof (SQL Server + real SoftHSM2 PKCS#11) of the original defect and its fix:
/// without a signer the license approval stays Pending (retryable); once the automatic Development
/// signing infrastructure provides a real signer the same approval completes and the customer-side
/// validator accepts the issued envelope using only the published public key.
/// </summary>
[Collection("Pkcs11SoftHsm")]
public sealed class DevelopmentSigningIssuanceSqlServerTests
{
    [Fact]
    public async Task UnavailableSignerLeavesApprovalPendingThenRealPkcs11SignerCompletesTheSameApproval()
    {
        var location = SoftHsmLocator.Find(new DevelopmentSigningOptions());
        if (location?.UtilityPath is null)
        {
            if (Environment.GetEnvironmentVariable("FARANO_REQUIRE_PKCS11") == "1")
                Assert.Fail("Vendor CI requires SoftHSM2 for the issuance proof.");
            Assert.Skip("SoftHSM2 is not installed.");
            return;
        }

        var fixture = await VendorLicenseIssuanceAtomicityTests.OpenAsync();
        if (fixture is null) return;
        var directory = Path.Combine(Path.GetTempPath(), "faranou-issue-" + Guid.NewGuid().ToString("N")[..12]);
        var originalConfiguration = Environment.GetEnvironmentVariable("SOFTHSM2_CONF");
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var db = fixture.Db;
            var approval = await db.ApprovalRequests.SingleAsync(ct);
            var expectedVersion = approval.RowVersion.ToArray();
            var reviewer = approval.RequestedByUserId;

            // 1) The defect: no Signing Provider => 503 license_issuance_unavailable, nothing persisted, still Pending.
            var failing = new VendorLicenseIssuanceService(
                db, new VendorLicenseEnvelopeFactory(new UnavailableLicenseSigningProvider()),
                new VendorAuditWriter(db, TimeProvider.System), TimeProvider.System);
            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                var denied = await failing.IssueApprovedAsync(approval, reviewer, expectedVersion, "no signer", Guid.NewGuid().ToString("N"), ct);
                Assert.False(denied.Succeeded);
                Assert.Equal(503, denied.StatusCode);
                Assert.Equal("license_issuance_unavailable", denied.ErrorCode);
                await tx.RollbackAsync(ct);
            }

            db.ChangeTracker.Clear();
            Assert.Equal("Pending", (await db.ApprovalRequests.SingleAsync(ct)).Status);
            Assert.Equal("Draft", (await db.Licenses.SingleAsync(ct)).Status);
            Assert.Empty(await db.SignedLicenseEnvelopes.ToListAsync(ct));

            // 2) Automatic infrastructure creates the token and keys with no manual step.
            var options = new DevelopmentSigningOptions
            {
                Enabled = true, AutoInstall = false, StateDirectory = directory,
                ModulePath = location.ModulePath, UtilityPath = location.UtilityPath,
                TokenLabel = Pkcs11SigningEnvironmentPolicy.DevelopmentTokenLabelPrefix + Guid.NewGuid().ToString("N")[..8]
            };
            var paths = DevelopmentSigningPaths.Resolve(options);
            var bootstrap = new DevelopmentSigningBootstrap(
                options, paths, DevelopmentSigningSecretStores.Create(paths), new NoSoftHsmInstaller(),
                new DevelopmentProcessRunner(), new DevelopmentSigningStatus(TimeProvider.System), NullLogger.Instance);
            var ready = await bootstrap.EnsureAsync(allowInstall: false, ct);
            Assert.True(ready.Succeeded, ready.Failure?.Code);

            // 3) The very same approval now succeeds with a real PKCS#11 signature.
            approval = await db.ApprovalRequests.SingleAsync(ct);
            using var module = new Pkcs11SigningModule(
                Options.Create(ready.Options!), new TestEnvironment(), NullLogger<Pkcs11SigningModule>.Instance);
            var signer = new Pkcs11LicenseSigningProvider(
                module, Options.Create(ready.Options!), new VendorAuditWriter(db, TimeProvider.System),
                NullLogger<Pkcs11LicenseSigningProvider>.Instance);
            var service = new VendorLicenseIssuanceService(
                db, new VendorLicenseEnvelopeFactory(signer), new VendorAuditWriter(db, TimeProvider.System), TimeProvider.System);
            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                var issued = await service.IssueApprovedAsync(
                    approval, reviewer, approval.RowVersion.ToArray(), "real signer", Guid.NewGuid().ToString("N"), ct);
                Assert.True(issued.Succeeded, issued.ErrorCode);
                await tx.CommitAsync(ct);
            }

            db.ChangeTracker.Clear();
            Assert.Equal("Approved", (await db.ApprovalRequests.SingleAsync(ct)).Status);
            Assert.Equal("Issued", (await db.Licenses.SingleAsync(ct)).Status);
            var stored = await db.SignedLicenseEnvelopes.SingleAsync(ct);
            Assert.Equal("license-dev-v1", stored.KeyId);
            var envelope = JsonSerializer.Deserialize<LicenseEnvelope>(stored.EnvelopeJson)!;

            // 4) Customer side verifies with the published public key only.
            var published = ready.PublicKeys.Single(key => key.Purpose == "license");
            var spki = Convert.FromBase64String(published.PublicKeySubjectPublicKeyInfoBase64);
            Assert.True(new EcdsaP256Sha256Verifier().TryVerify(envelope, spki, out _));
            Assert.False(new EcdsaP256Sha256Verifier().TryVerify(
                envelope with { PayloadJson = envelope.PayloadJson + " " }, spki, out _));
            Assert.True((await VendorAuditChainVerifier.VerifyAsync(db, ct)).IsValid);
        }
        finally
        {
            if (originalConfiguration is null) NativeEnvironment.Unset("SOFTHSM2_CONF");
            else NativeEnvironment.Set("SOFTHSM2_CONF", originalConfiguration);
            await fixture.Db.Database.EnsureDeletedAsync(TestContext.Current.CancellationToken);
            fixture.Scope.Dispose();
            await fixture.Provider.DisposeAsync();
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch (IOException) { }
        }
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Faranou.Vendor.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
