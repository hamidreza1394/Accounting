using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Host.Signing.Development;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Net.Pkcs11Interop.Common;
using Net.Pkcs11Interop.HighLevelAPI;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Real PKCS#11 integration tests of the automatic Development signing infrastructure. They run against
/// an actual SoftHSM2 module (no mocked cryptography). They are skipped locally when SoftHSM2 is absent and
/// fail when FARANO_REQUIRE_PKCS11=1 (Vendor CI installs SoftHSM2). They share a collection with the other
/// SoftHSM tests because SOFTHSM2_CONF is process-wide.
/// </summary>
[Collection("Pkcs11SoftHsm")]
public sealed class DevelopmentSigningInfrastructureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FirstRunCreatesPersistentTokenAndThreeSeparateKeysAndPublishesOnlyPublicMaterial()
    {
        using var harness = Harness.Create();
        var result = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);

        Assert.True(result.Succeeded, result.Failure?.Code);
        Assert.True(result.TokenCreated);
        Assert.Equal(
            ["license-dev-v1", "offline-revocation-dev-v1", "provisioning-dev-v1"],
            result.CreatedKeyIds.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(3, result.PublicKeys.Count);
        Assert.Equal(3, result.PublicKeys.Select(key => key.PublicKeySubjectPublicKeyInfoBase64).Distinct().Count());
        Assert.All(result.PublicKeys, key => Assert.True(key.Active));

        var pins = harness.Secrets.Read();
        Assert.NotNull(pins);
        Assert.Equal(32, pins!.UserPin.Length);
        Assert.NotEqual(pins.UserPin, pins.SoPin);

        // Nothing but public data and non-secret state is written to the state folder (PINs live in the secret store).
        foreach (var file in Directory.EnumerateFiles(harness.Paths.StateDirectory, "*", SearchOption.TopDirectoryOnly)
                     .Where(path => !path.EndsWith("pins.json", StringComparison.Ordinal)))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain(pins.UserPin, text, StringComparison.Ordinal);
            Assert.DoesNotContain(pins.SoPin, text, StringComparison.Ordinal);
        }

        Assert.Empty(Directory.EnumerateFiles(harness.Paths.StateDirectory, "*.pem", SearchOption.AllDirectories));
        Assert.True(File.Exists(harness.Paths.PublicKeysFile));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(harness.Paths.PinFile));
        }

        var snapshot = harness.Status.Snapshot();
        Assert.Equal("Ready", snapshot.Phase);
        Assert.True(snapshot.ToolInstalled && snapshot.TokenPresent && snapshot.KeysPresent && snapshot.Pkcs11Connected);
        var snapshotJson = JsonSerializer.Serialize(snapshot);
        Assert.DoesNotContain(pins.UserPin, snapshotJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SecondRunIsIdempotentAndNeverCreatesDuplicateTokensOrKeys()
    {
        using var harness = Harness.Create();
        var first = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        var second = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);

        Assert.True(first.Succeeded && second.Succeeded, second.Failure?.Code);
        Assert.False(second.TokenCreated);
        Assert.Empty(second.CreatedKeyIds);
        Assert.Equal(
            first.PublicKeys.Select(key => (key.KeyId, key.PublicKeySubjectPublicKeyInfoBase64)),
            second.PublicKeys.Select(key => (key.KeyId, key.PublicKeySubjectPublicKeyInfoBase64)));

        var counts = harness.CountObjects();
        Assert.Equal(1, counts.TokensWithLabel);
        Assert.All(first.PublicKeys, key =>
        {
            Assert.Equal(1, counts.PrivateKeys[key.KeyId]);
            Assert.Equal(1, counts.PublicKeys[key.KeyId]);
        });
    }

    [Fact]
    public async Task ConcurrentRunsProduceExactlyOneTokenAndOneKeyPerPurpose()
    {
        using var harness = Harness.Create();
        var tasks = Enumerable.Range(0, 6)
            .Select(_ => Task.Run(() => harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct), Ct))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        Assert.All(results, result => Assert.True(result.Succeeded, result.Failure?.Code));
        Assert.Equal(1, results.Count(result => result.TokenCreated));
        Assert.Equal(3, results.Sum(result => result.CreatedKeyIds.Count));
        Assert.Equal(1, harness.CountObjects().TokensWithLabel);
        Assert.All(results[0].PublicKeys, key => Assert.Equal(1, harness.CountObjects().PrivateKeys[key.KeyId]));
    }

    [Fact]
    public async Task LockHeldByAnotherProcessFailsClosedWithoutTouchingTheTokenAndSucceedsAfterRelease()
    {
        using var harness = Harness.Create();
        PrivateDirectory(harness.Paths.StateDirectory);
        FailureOrSuccess blocked;
        using (new FileStream(harness.Paths.LockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var result = await harness.NewBootstrap(lockTimeout: TimeSpan.FromMilliseconds(600))
                .EnsureAsync(allowInstall: false, Ct);
            blocked = new FailureOrSuccess(result.Succeeded, result.Failure?.Code);
        }

        Assert.False(blocked.Succeeded);
        Assert.Equal("lock_timeout", blocked.Code);
        Assert.Empty(Directory.GetDirectories(harness.Paths.TokenDirectory));

        var afterRelease = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(afterRelease.Succeeded, afterRelease.Failure?.Code);
    }

    [Fact]
    public async Task AfterRestartSignsARealLicenseThatCustomerValidationAcceptsAndTamperingIsDetected()
    {
        using var harness = Harness.Create();
        Assert.True((await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct)).Succeeded);

        // "Restart": a brand-new bootstrap and signing module instance over the same persistent folder.
        var restarted = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(restarted.Succeeded, restarted.Failure?.Code);
        var options = restarted.Options!;

        using var module = new Pkcs11SigningModule(
            Options.Create(options), new TestHostEnvironment(Environments.Development), NullLogger<Pkcs11SigningModule>.Instance);
        Assert.True(await module.IsAvailableAsync(Ct));

        var provider = new Pkcs11LicenseSigningProvider(
            module, Options.Create(options), new RecordingAuditWriter(), NullLogger<Pkcs11LicenseSigningProvider>.Instance);
        var creation = await new VendorLicenseEnvelopeFactory(provider).CreateAsync(ValidPayload(), Ct);
        Assert.True(creation.Succeeded, creation.ErrorCode);
        var envelope = creation.Envelope!;
        Assert.Equal("license-dev-v1", envelope.Kid);

        // Customer side: the validator only has the published public key and the key identifier.
        var licensePublicKey = restarted.PublicKeys.Single(key => key.Purpose == "license");
        var validator = new LicenseEnvelopeValidator(
            new StaticTrustedKeyResolver(
            [
                new TrustedPublicKey(
                    licensePublicKey.KeyId,
                    LicenseAlgorithms.EcdsaP256Sha256,
                    Convert.FromBase64String(licensePublicKey.PublicKeySubjectPublicKeyInfoBase64))
            ]),
            new EcdsaP256Sha256Verifier(),
            new LicenseEvaluator(TimeProvider.System));
        var valid = validator.Validate(envelope, "install-123");
        Assert.True(valid.Success, valid.ErrorCode);

        var tamperedPayload = validator.Validate(envelope with { PayloadJson = envelope.PayloadJson.Replace("license-123", "license-124") }, "install-123");
        Assert.False(tamperedPayload.Success);
        Assert.Equal("signature_invalid", tamperedPayload.ErrorCode);

        var signatureBytes = Convert.FromBase64String(envelope.SignatureBase64);
        signatureBytes[0] ^= 0x01;
        var tamperedSignature = validator.Validate(envelope with { SignatureBase64 = Convert.ToBase64String(signatureBytes) }, "install-123");
        Assert.False(tamperedSignature.Success);

        // Purpose separation: a provisioning signature never verifies under the license key.
        var provisioningProvider = new Pkcs11ProvisioningSigningProvider(
            module, Options.Create(options), new RecordingAuditWriter(), NullLogger<Pkcs11ProvisioningSigningProvider>.Instance);
        var payload = Encoding.UTF8.GetBytes("{\"purpose\":\"provisioning\"}");
        var provisioningSignature = await provisioningProvider.SignAsync(payload, Ct);
        Assert.True(provisioningSignature.Succeeded);
        Assert.Equal("provisioning-dev-v1", provisioningSignature.KeyId);
        using var licenseVerifier = ECDsa.Create();
        licenseVerifier.ImportSubjectPublicKeyInfo(Convert.FromBase64String(licensePublicKey.PublicKeySubjectPublicKeyInfoBase64), out _);
        Assert.False(licenseVerifier.VerifyData(
            payload, provisioningSignature.Signature.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    [Fact]
    public async Task PrivateKeysCannotBeReadOutOfTheToken()
    {
        using var harness = Harness.Create();
        var result = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(result.Succeeded, result.Failure?.Code);

        foreach (var keyId in result.PublicKeys.Select(key => key.KeyId))
        {
            var readable = harness.TryReadPrivateKeyValue(keyId, harness.Secrets.Read()!.UserPin);
            Assert.False(readable, $"The private key bytes of {keyId} must never be readable.");
        }
    }

    [Fact]
    public async Task WrongPinIsRejectedByTheTokenNeverRetriedAndNothingSigns()
    {
        using var harness = Harness.Create();
        var ready = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(ready.Succeeded, ready.Failure?.Code);

        // Module with a wrong PIN cannot sign.
        var wrong = ready.Options!;
        wrong.UserPin = "WrongPinWrongPinWrongPinWrongPin0";
        using (var module = new Pkcs11SigningModule(
                   Options.Create(wrong), new TestHostEnvironment(Environments.Development), NullLogger<Pkcs11SigningModule>.Instance))
        {
            var signed = await module.SignAsync(wrong.LicenseKey, Encoding.UTF8.GetBytes("payload"), Ct);
            Assert.False(signed.Succeeded);
        }

        // Bootstrap with a wrong stored PIN reports pin_rejected and does not create or change anything.
        var pins = harness.Secrets.Read()!;
        harness.Secrets.Write(pins with { UserPin = "AnotherWrongPinAnotherWrongPin001" });
        var rejected = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.False(rejected.Succeeded);
        Assert.Equal("pin_rejected", rejected.Failure!.Code);
        Assert.Equal("pin_rejected", harness.Status.Snapshot().LastErrorCode);
        Assert.Equal(1, harness.CountObjects(pins.UserPin).TokensWithLabel);
    }

    [Fact]
    public async Task ExistingTokenWithoutStoredPinFailsClosedInsteadOfReinitialisingTheToken()
    {
        using var harness = Harness.Create();
        var first = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(first.Succeeded);
        var pins = harness.Secrets.Read()!;
        harness.RemoveSecrets(); // Credential Manager on Windows, pins.json elsewhere

        var result = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);

        Assert.False(result.Succeeded);
        Assert.Equal("pin_unavailable", result.Failure!.Code);
        // Recovery guidance: restore the PIN first; deleting only the tokens folder is explicitly NOT the fix.
        Assert.Contains("بازیابی", result.Failure.MessageFa, StringComparison.Ordinal);
        Assert.Contains("به‌تنهایی راه‌حل نیست", result.Failure.MessageFa, StringComparison.Ordinal);
        var counts = harness.CountObjects(pins.UserPin);
        Assert.Equal(1, counts.TokensWithLabel);
        Assert.Equal(1, counts.PrivateKeys["license-dev-v1"]);
    }

    [Fact]
    public async Task PinsStoredBeforeTheTokenExistsAreReusedAndNeverOverwritten()
    {
        using var harness = Harness.Create();
        var stored = DevelopmentSigningSecretStores.GeneratePins();
        harness.Secrets.Write(stored);

        var result = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);

        Assert.True(result.Succeeded, result.Failure?.Code);
        Assert.Equal(stored, harness.Secrets.Read());
        // The stored user PIN is the one the token really accepts.
        Assert.Equal(1, harness.CountObjects(stored.UserPin).TokensWithLabel);
    }

    [Fact]
    public async Task TokenIsCreatedThroughThePkcs11ApiSoNoHelperProcessEverReceivesAPin()
    {
        var bootstrapSource = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "Vendor", "Vendor.Host", "Signing", "Development", "DevelopmentSigningBootstrap.cs"));
        Assert.DoesNotContain("--so-pin", bootstrapSource, StringComparison.Ordinal);
        Assert.DoesNotContain("Process.Start", bootstrapSource, StringComparison.Ordinal);

        using var harness = Harness.Create();
        var result = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(result.Succeeded, result.Failure?.Code);
        Assert.True(result.TokenCreated);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task ExistingTokenDirectoryInvisibleToTheModuleStopsWithoutCreatingADuplicateToken()
    {
        using var harness = Harness.Create();
        PrivateDirectory(harness.Paths.StateDirectory);
        PrivateDirectory(harness.Paths.TokenDirectory);
        PrivateDirectory(Path.Combine(harness.Paths.TokenDirectory, "orphan-token-slot")); // present, but not a token the module lists

        var result = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);

        Assert.False(result.Succeeded);
        Assert.Equal("env_not_applied", result.Failure!.Code);
        Assert.Null(harness.Secrets.Read());
        Assert.Single(Directory.EnumerateDirectories(harness.Paths.TokenDirectory));
    }

    [Fact]
    public async Task SuccessfulHealthProbeClearsAStaleFailureSoRecoveryIsNotBlockedForever()
    {
        using var harness = Harness.Create();
        harness.Status.RecordFailure(new DevelopmentSigningFailure("pin_rejected", "x"));
        harness.Status.RecordHealth(true);

        Assert.Null(harness.Status.Snapshot().LastErrorCode);
    }

    [Fact]
    public async Task RejectedPinIsPresentedToTheTokenExactlyOnceAcrossSupervisorCycles()
    {
        using var harness = Harness.Create();
        var ready = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(ready.Succeeded, ready.Failure?.Code);
        var live = ready.Options!;
        live.UserPin = "StaleStaleStaleStaleStaleStale0001"; // visible token + stale live PIN
        using var real = new Pkcs11SigningModule(
            Options.Create(live), new TestHostEnvironment(Environments.Development), NullLogger<Pkcs11SigningModule>.Instance);
        using var supervisor = new DevelopmentSigningSupervisor(
            harness.NewBootstrap(), real, live, harness.Status, harness.Options,
            ready.PublicKeys.ToDictionary(key => key.KeyId, key => key.Sha256Fingerprint, StringComparer.Ordinal),
            null, null, NullLogger<DevelopmentSigningSupervisor>.Instance);

        Assert.False(await supervisor.RunOnceAsync(Ct));
        Assert.False(await supervisor.RunOnceAsync(Ct));
        Assert.False(await supervisor.RunOnceAsync(Ct));

        Assert.Equal(1, real.LoginAttempts);
        Assert.Equal("pin_rejected", harness.Status.Snapshot().LastErrorCode);
        Assert.Equal(0, harness.Status.Snapshot().RecoveryAttempts);
        // Signing also refuses to retry the rejected PIN; a changed credential is allowed again.
        Assert.False((await real.SignAsync(live.LicenseKey, Encoding.UTF8.GetBytes("x"), Ct)).Succeeded);
        Assert.Equal(1, real.LoginAttempts);
        live.UserPin = harness.Secrets.Read()!.UserPin;
        Assert.True(await real.IsAvailableAsync(Ct));
        Assert.Equal(2, real.LoginAttempts);
    }

    [Fact]
    public void TrustMergeIsByKeyIdKeepsConfiguredRevocationAndRejectsConflictingMaterial()
    {
        var generated = new[]
        {
            new DevelopmentSigningPublicKey("provisioning", "provisioning-dev-v1", "AAAA", "f1", true),
            new DevelopmentSigningPublicKey("offline-revocation", "offline-revocation-dev-v1", "BBBB", "f2", true),
            new DevelopmentSigningPublicKey("license", "license-dev-v1", "CCCC", "f3", true)
        };
        var configured = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ProvisioningSigningTrust:Keys:0:KeyId"] = "legacy-prov",
            ["ProvisioningSigningTrust:Keys:0:PublicKeySubjectPublicKeyInfoBase64"] = "LEGACY",
            ["ProvisioningSigningTrust:Keys:0:Revoked"] = "true"
        }).Build();

        var merged = DevelopmentSigningBootstrap.BuildTrustConfiguration(generated, configured);

        // Appended after the configured record; index 0 (revoked legacy key) is never touched.
        Assert.False(merged.ContainsKey("ProvisioningSigningTrust:Keys:0:KeyId"));
        Assert.Equal("provisioning-dev-v1", merged["ProvisioningSigningTrust:Keys:1:KeyId"]);
        Assert.False(merged.ContainsKey("ProvisioningSigningTrust:Keys:1:Revoked"));
        Assert.Equal("offline-revocation-dev-v1", merged["OfflineRevocationSigningTrust:Keys:0:KeyId"]);

        // An INACTIVE key may stay revoked: the configured record is kept exactly as configured.
        var inactiveGenerated = new[] { generated[0] with { Active = false } };
        var sameKeyConfigured = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ProvisioningSigningTrust:Keys:3:KeyId"] = "provisioning-dev-v1",
            ["ProvisioningSigningTrust:Keys:3:PublicKeySubjectPublicKeyInfoBase64"] = "AAAA",
            ["ProvisioningSigningTrust:Keys:3:Revoked"] = "true"
        }).Build();
        var kept = DevelopmentSigningBootstrap.BuildTrustConfiguration(inactiveGenerated, sameKeyConfigured);
        Assert.DoesNotContain(kept.Keys, key => key.StartsWith("ProvisioningSigningTrust:", StringComparison.Ordinal));
        Assert.True(DevelopmentSigningBootstrap.IsRevokedInConfiguration(sameKeyConfigured, generated[0]));

        var conflicting = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ProvisioningSigningTrust:Keys:0:KeyId"] = "provisioning-dev-v1",
            ["ProvisioningSigningTrust:Keys:0:PublicKeySubjectPublicKeyInfoBase64"] = "DIFFERENT"
        }).Build();
        Assert.Throws<DevelopmentSigningTrustConflictException>(() =>
            DevelopmentSigningBootstrap.BuildTrustConfiguration(generated, conflicting));
        var licenseConflict = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Licensing:TrustedSigningKeys:license-dev-v1:PublicKeySubjectPublicKeyInfoBase64"] = "DIFFERENT"
        }).Build();
        Assert.Throws<DevelopmentSigningTrustConflictException>(() =>
            DevelopmentSigningBootstrap.BuildTrustConfiguration(generated, licenseConflict));
    }

    [Fact]
    public void TrustMergeComparesDecodedPublicKeyBytesAndRejectsMalformedBase64()
    {
        var spki = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 };
        var canonical = Convert.ToBase64String(spki);
        var wrapped = canonical[..8] + "\r\n" + canonical[8..]; // same bytes, Base64 with a line break
        var generated = new[] { new DevelopmentSigningPublicKey("license", "license-dev-v1", canonical, "f", true) };

        var sameBytes = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Licensing:TrustedSigningKeys:license-dev-v1:PublicKeySubjectPublicKeyInfoBase64"] = wrapped
        }).Build();
        Assert.Equal(canonical, DevelopmentSigningBootstrap.BuildTrustConfiguration(generated, sameBytes)
            ["Licensing:TrustedSigningKeys:license-dev-v1:PublicKeySubjectPublicKeyInfoBase64"]);

        var indexedSameBytes = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OfflineRevocationSigningTrust:Keys:0:KeyId"] = "offline-revocation-dev-v1",
            ["OfflineRevocationSigningTrust:Keys:0:PublicKeySubjectPublicKeyInfoBase64"] = wrapped
        }).Build();
        var offline = new[] { new DevelopmentSigningPublicKey("offline-revocation", "offline-revocation-dev-v1", canonical, "f", true) };
        Assert.Empty(DevelopmentSigningBootstrap.BuildTrustConfiguration(offline, indexedSameBytes));

        var malformed = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Licensing:TrustedSigningKeys:license-dev-v1:PublicKeySubjectPublicKeyInfoBase64"] = "***not base64***"
        }).Build();
        Assert.Throws<DevelopmentSigningTrustConflictException>(() =>
            DevelopmentSigningBootstrap.BuildTrustConfiguration(generated, malformed));
    }

    [Fact]
    public void TrustMergeRejectsAnActiveKeyThatIsRevokedInAnyOfTheThreeTrustSetsButAllowsInactiveOnes()
    {
        var spki = Convert.ToBase64String(new byte[] { 9, 8, 7, 6, 5, 4, 3, 2, 1 });
        foreach (var (purpose, keyId, section) in new[]
                 {
                     ("license", "license-dev-v1", null),
                     ("provisioning", "provisioning-dev-v1", "ProvisioningSigningTrust:Keys"),
                     ("offline-revocation", "offline-revocation-dev-v1", "OfflineRevocationSigningTrust:Keys")
                 })
        {
            var values = section is null
                ? new Dictionary<string, string?>
                {
                    [$"Licensing:TrustedSigningKeys:{keyId}:PublicKeySubjectPublicKeyInfoBase64"] = spki,
                    [$"Licensing:TrustedSigningKeys:{keyId}:Revoked"] = "true"
                }
                : new Dictionary<string, string?>
                {
                    [$"{section}:0:KeyId"] = keyId,
                    [$"{section}:0:PublicKeySubjectPublicKeyInfoBase64"] = spki,
                    [$"{section}:0:Revoked"] = "true"
                };
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
            var active = new DevelopmentSigningPublicKey(purpose, keyId, spki, "f", true);

            Assert.Throws<DevelopmentSigningTrustRevokedException>(() =>
                DevelopmentSigningBootstrap.BuildTrustConfiguration([active], configuration));
            Assert.True(DevelopmentSigningBootstrap.IsRevokedInConfiguration(configuration, active));
            // A revoked record of a key that is not the active one is left alone.
            DevelopmentSigningBootstrap.BuildTrustConfiguration([active with { Active = false }], configuration);
        }

        // An unparsable Revoked flag is treated as revoked (fail closed).
        var garbage = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Licensing:TrustedSigningKeys:license-dev-v1:PublicKeySubjectPublicKeyInfoBase64"] = spki,
            ["Licensing:TrustedSigningKeys:license-dev-v1:Revoked"] = "maybe"
        }).Build();
        Assert.Throws<DevelopmentSigningTrustRevokedException>(() =>
            DevelopmentSigningBootstrap.BuildTrustConfiguration(
                [new DevelopmentSigningPublicKey("license", "license-dev-v1", spki, "f", true)], garbage));
    }

    [Fact]
    public async Task InterruptedFirstRunAfterInitTokenCompletesTheUserPinWithoutReinitialisingTheToken()
    {
        using var harness = Harness.Create();
        var pins = DevelopmentSigningSecretStores.GeneratePins();
        harness.Secrets.Write(pins);
        harness.InitTokenOnly(pins); // the process stopped between C_InitToken and C_InitPIN

        var result = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);

        Assert.True(result.Succeeded, result.Failure?.Code);
        Assert.False(result.TokenCreated);
        var counts = harness.CountObjects(pins.UserPin); // logs in with the stored user PIN
        Assert.Equal(1, counts.TokensWithLabel);
        Assert.Equal(3, counts.PrivateKeys.Count);
        Assert.Equal(pins, harness.Secrets.Read());

        // A second run must not touch the (now initialised) user PIN again.
        var again = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(again.Succeeded, again.Failure?.Code);
        Assert.Equal(1, harness.CountObjects(pins.UserPin).TokensWithLabel);
    }

    [Fact]
    public async Task CommittedKeyPairMissingFromAnExistingTokenIsNeverRecreatedUnderTheSameId()
    {
        using var harness = Harness.Create();
        var first = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(first.Succeeded, first.Failure?.Code);
        var pins = harness.Secrets.Read()!;
        var stateBefore = File.ReadAllText(harness.Paths.StateFile);
        var manifestBefore = File.ReadAllText(harness.Paths.PublicKeysFile);

        harness.DestroyKeyObjects("license-dev-v1", pins.UserPin); // BOTH halves vanish; the token itself survives

        var result = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);

        Assert.False(result.Succeeded);
        Assert.Equal("committed_key_missing", result.Failure!.Code);
        var counts = harness.CountObjects(pins.UserPin);
        Assert.False(counts.PrivateKeys.ContainsKey("license-dev-v1"));
        Assert.False(counts.PublicKeys.ContainsKey("license-dev-v1"));
        Assert.Equal(stateBefore, File.ReadAllText(harness.Paths.StateFile));
        Assert.Equal(manifestBefore, File.ReadAllText(harness.Paths.PublicKeysFile));
    }

    [Fact]
    public async Task RotationFailingOnTheFirstPublishedFileLeavesEverythingAndTheActiveKeysUntouched()
    {
        using var harness = Harness.Create();
        Assert.True((await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct)).Succeeded);
        var stateBefore = File.ReadAllText(harness.Paths.StateFile);
        var manifestBefore = File.ReadAllText(harness.Paths.PublicKeysFile);

        var bootstrap = harness.NewBootstrap();
        bootstrap.BeforeAtomicWrite = path =>
        {
            if (path == harness.Paths.PublicKeysFile)
            {
                throw new IOException("injected failure of the first publication file");
            }
        };
        var failed = await bootstrap.RotateAsync([DevelopmentSigningBootstrap.LicensePurpose], Ct);

        Assert.False(failed.Succeeded);
        Assert.Equal("publication_failed", failed.Failure!.Code);
        Assert.Equal(stateBefore, File.ReadAllText(harness.Paths.StateFile));
        Assert.Equal(manifestBefore, File.ReadAllText(harness.Paths.PublicKeysFile));
        var afterwards = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(afterwards.Succeeded, afterwards.Failure?.Code);
        Assert.Equal("license-dev-v1", afterwards.Options!.LicenseKey.KeyId);
    }

    [Fact]
    public async Task RotationFailingOnTheSecondPublishedFileRestoresTheManifestAndKeepsThePreviousKeysActive()
    {
        using var harness = Harness.Create();
        Assert.True((await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct)).Succeeded);
        var stateBefore = File.ReadAllText(harness.Paths.StateFile);
        var manifestBefore = File.ReadAllText(harness.Paths.PublicKeysFile);

        var bootstrap = harness.NewBootstrap();
        bootstrap.BeforeAtomicWrite = path =>
        {
            if (path == harness.Paths.StateFile)
            {
                throw new IOException("injected failure of the second publication file");
            }
        };
        var failed = await bootstrap.RotateAsync([DevelopmentSigningBootstrap.LicensePurpose], Ct);

        Assert.False(failed.Succeeded);
        Assert.Equal("publication_failed", failed.Failure!.Code);
        Assert.Equal(stateBefore, File.ReadAllText(harness.Paths.StateFile));
        // The manifest must not keep announcing an activation that never happened.
        Assert.Equal(manifestBefore, File.ReadAllText(harness.Paths.PublicKeysFile));
        Assert.Empty(Directory.EnumerateFiles(harness.Paths.StateDirectory, "*.tmp"));
        var afterwards = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(afterwards.Succeeded, afterwards.Failure?.Code);
        Assert.Equal("license-dev-v1", afterwards.Options!.LicenseKey.KeyId);
    }

    [Fact]
    public async Task CleanupFailureAfterACommittedRotationDoesNotReportItAsFailedAndRetriesDoNotMintExtraVersions()
    {
        using var harness = Harness.Create();
        Assert.True((await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct)).Succeeded);

        var bootstrap = harness.NewBootstrap();
        bootstrap.BeforeSessionCleanup = _ => throw new Pkcs11Exception("C_Logout", CKR.CKR_DEVICE_ERROR);
        var rotated = await bootstrap.RotateAsync([DevelopmentSigningBootstrap.LicensePurpose], Ct);

        Assert.True(rotated.Succeeded, rotated.Failure?.Code);
        Assert.Equal("license-dev-v2", rotated.Options!.LicenseKey.KeyId);
        Assert.Contains("\"license\":2", File.ReadAllText(harness.Paths.StateFile), StringComparison.Ordinal);

        // A plain Ensure afterwards keeps v2 and creates nothing new.
        var ensured = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(ensured.Succeeded, ensured.Failure?.Code);
        Assert.Equal("license-dev-v2", ensured.Options!.LicenseKey.KeyId);
        Assert.Empty(ensured.CreatedKeyIds);
        var counts = harness.CountObjects();
        Assert.Equal(1, counts.PrivateKeys["license-dev-v2"]);
        Assert.False(counts.PrivateKeys.ContainsKey("license-dev-v3"));
    }

    [Fact]
    public async Task ExistingStateDirectoryReachableByOtherAccountsIsRefusedBeforeAnythingIsCreated()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix permission check; the Windows ACL check is exercised by WindowsAclRejectsADirectoryGrantedToAnotherIdentity.");
        }

        using var harness = Harness.Create();
        Directory.CreateDirectory(harness.Paths.StateDirectory);
        File.SetUnixFileMode(
            harness.Paths.StateDirectory,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        var shared = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.False(shared.Succeeded);
        Assert.Equal("state_directory_not_private", shared.Failure!.Code);
        Assert.Empty(Directory.EnumerateFileSystemEntries(harness.Paths.StateDirectory));

        File.SetUnixFileMode(harness.Paths.StateDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherWrite);
        var writable = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.Equal("state_directory_not_private", writable.Failure!.Code);

        // Tightened to 0700 the very same directory is accepted.
        File.SetUnixFileMode(harness.Paths.StateDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var accepted = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(accepted.Succeeded, accepted.Failure?.Code);
    }

    [Fact]
    public void WindowsAclRejectsADirectoryGrantedToAnotherIdentity()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows ACL check; not executable on this operating system.");
        }

        var root = Path.Combine(Path.GetTempPath(), "faranou-acl-" + Guid.NewGuid().ToString("N")[..10]);
        try
        {
            DevelopmentSigningDirectories.CreateOwnerOnly(root); // a private per-user directory is accepted
            GrantEveryoneModify(root);
            Assert.Throws<DevelopmentSigningDirectoryException>(() => DevelopmentSigningDirectories.CreateOwnerOnly(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PinFileTemporaryCopyIsRemovedWhenPublicationFailsAndTheOriginalErrorSurvives()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The PIN file store is used on non-Windows hosts; Windows uses Credential Manager.");
        }

        var directory = Path.Combine(Path.GetTempPath(), "faranou-pin-" + Guid.NewGuid().ToString("N")[..10]);
        try
        {
            var paths = new DevelopmentSigningPaths(directory);
            var store = DevelopmentSigningSecretStores.Create(paths);
            PrivateDirectory(paths.StateDirectory);
            // A directory with content occupies pins.json, so replacing it fails after the temp file was written.
            Directory.CreateDirectory(Path.Combine(paths.PinFile, "blocker"));

            var failure = Record.Exception(() => store.Write(DevelopmentSigningSecretStores.GeneratePins()));

            Assert.NotNull(failure);
            Assert.IsNotType<DevelopmentSigningDirectoryException>(failure);
            Assert.Empty(Directory.EnumerateFiles(paths.StateDirectory, "*.tmp"));

            // After the obstruction is gone a successful write is atomic and still owner-only (0600).
            Directory.Delete(paths.PinFile, recursive: true);
            store.Write(DevelopmentSigningSecretStores.GeneratePins());
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(paths.PinFile));
            Assert.Empty(Directory.EnumerateFiles(paths.StateDirectory, "*.tmp"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RestartRequiredKeepsAHealthyProbeAndAFreshReadyFromMakingTheStatusReady()
    {
        var status = new DevelopmentSigningStatus(TimeProvider.System);
        status.Begin("Starting");
        status.RecordFailure(new DevelopmentSigningFailure("restart_required_for_trust", "trust"));
        status.MarkRestartRequired();

        status.RecordHealth(healthy: true);
        var afterProbe = status.Snapshot();
        Assert.Equal("Failed", afterProbe.Phase);
        Assert.True(afterProbe.RestartRequired);
        Assert.Equal("restart_required_for_trust", afterProbe.LastErrorCode);
        Assert.True(afterProbe.Pkcs11Connected); // the connection itself is fine; trust is what is pending

        status.RecordReady([], publishedKeyIds: null);
        var afterReady = status.Snapshot();
        Assert.NotEqual("Ready", afterReady.Phase);
        Assert.Equal("restart_required_for_trust", afterReady.LastErrorCode);

        // Without a pending restart a healthy probe still clears a stale connection error.
        var plain = new DevelopmentSigningStatus(TimeProvider.System);
        plain.RecordFailure(new DevelopmentSigningFailure("pin_rejected", "x"));
        plain.RecordHealth(healthy: true);
        Assert.Equal("Ready", plain.Snapshot().Phase);
        Assert.Null(plain.Snapshot().LastErrorCode);
    }

    [Fact]
    public void OwnerOnlyDirectoryCreationWorksOnThisOsAndIsPrivateOnUnix()
    {
        var path = Path.Combine(Path.GetTempPath(), "faranou-dir-" + Guid.NewGuid().ToString("N")[..10], "nested");
        try
        {
            DevelopmentSigningDirectories.CreateOwnerOnly(path);
            Assert.True(Directory.Exists(path));
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                    File.GetUnixFileMode(path));
            }

            // The Unix-mode overload is never used on Windows (it throws PlatformNotSupportedException there).
            var source = File.ReadAllText(Path.Combine(
                FindRepositoryRoot(), "Vendor", "Vendor.Host", "Signing", "Development", "DevelopmentSigningOptions.cs"));
            Assert.Contains("OperatingSystem.IsWindows()", source, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public async Task LostTokenWithPersistedStateFailsClosedAndNeverMintsReplacementKeys()
    {
        using var harness = Harness.Create();
        var first = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(first.Succeeded, first.Failure?.Code);
        var stateBefore = File.ReadAllText(harness.Paths.StateFile);
        var parked = harness.Paths.TokenDirectory + ".parked";
        Directory.Move(harness.Paths.TokenDirectory, parked);

        var lost = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);

        Assert.False(lost.Succeeded);
        Assert.Equal("token_lost", lost.Failure!.Code);
        Assert.Equal(stateBefore, File.ReadAllText(harness.Paths.StateFile));
        Assert.Empty(Directory.EnumerateDirectories(harness.Paths.TokenDirectory));

        // Restoring the token directory recovers the very same keys (same fingerprints).
        Directory.Delete(harness.Paths.TokenDirectory, recursive: true);
        Directory.Move(parked, harness.Paths.TokenDirectory);
        var restored = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(restored.Succeeded, restored.Failure?.Code);
        Assert.Equal(
            first.PublicKeys.Select(key => key.Sha256Fingerprint).Order(StringComparer.Ordinal),
            restored.PublicKeys.Select(key => key.Sha256Fingerprint).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task FailedRotationCommitKeepsThePreviousKeysActiveAfterTheObstructionIsRemoved()
    {
        using var harness = Harness.Create();
        var first = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(first.Succeeded, first.Failure?.Code);
        var stateBefore = File.ReadAllText(harness.Paths.StateFile);

        // Fault injection: the public manifest cannot be replaced (a directory occupies its path).
        File.Delete(harness.Paths.PublicKeysFile);
        Directory.CreateDirectory(harness.Paths.PublicKeysFile);

        var failed = await harness.NewBootstrap().RotateAsync([DevelopmentSigningBootstrap.LicensePurpose], Ct);

        Assert.False(failed.Succeeded);
        Assert.Equal(stateBefore, File.ReadAllText(harness.Paths.StateFile));

        Directory.Delete(harness.Paths.PublicKeysFile);
        var afterwards = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(afterwards.Succeeded, afterwards.Failure?.Code);
        Assert.Equal("license-dev-v1", afterwards.Options!.LicenseKey.KeyId);
        Assert.Contains(afterwards.PublicKeys, key => key.KeyId == "license-dev-v2" && !key.Active);
    }

    [Fact]
    public async Task RecoveryNeverEnablesSigningForKeysThatTheRunningTrustDoesNotContain()
    {
        using var harness = Harness.Create();
        var ready = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(ready.Succeeded, ready.Failure?.Code);

        // Startup had failed (empty live options + empty trust); the token later becomes healthy.
        var placeholder = new Pkcs11SigningOptions
        {
            AssuranceLevel = "Software",
            TokenLabel = harness.Options.TokenLabel,
            LicenseKey = new Pkcs11SigningKeyOptions { KeyId = "license-dev-v1" },
            ProvisioningKey = new Pkcs11SigningKeyOptions { KeyId = "provisioning-dev-v1" },
            OfflineRevocationKey = new Pkcs11SigningKeyOptions { KeyId = "offline-revocation-dev-v1" }
        };
        using var real = new Pkcs11SigningModule(
            Options.Create(placeholder), new TestHostEnvironment(Environments.Development), NullLogger<Pkcs11SigningModule>.Instance);
        using var emptyTrust = new DevelopmentSigningSupervisor(
            harness.NewBootstrap(), real, placeholder, harness.Status, harness.Options,
            new Dictionary<string, string>(StringComparer.Ordinal), null, null, NullLogger<DevelopmentSigningSupervisor>.Instance);

        Assert.False(await emptyTrust.RunOnceAsync(Ct));
        Assert.Null(placeholder.UserPin);
        Assert.Equal("restart_required_for_trust", harness.Status.Snapshot().LastErrorCode);
        Assert.True(harness.Status.Snapshot().RestartRequired);
        Assert.False((await real.SignAsync(placeholder.LicenseKey, Encoding.UTF8.GetBytes("x"), Ct)).Succeeded);

        // Same KeyIds but a different fingerprint (recreated token) is also refused.
        var mismatching = ready.PublicKeys.ToDictionary(key => key.KeyId, _ => new string('0', 64), StringComparer.Ordinal);
        using var wrongFingerprint = new DevelopmentSigningSupervisor(
            harness.NewBootstrap(), real, placeholder, harness.Status, harness.Options,
            mismatching, null, null, NullLogger<DevelopmentSigningSupervisor>.Instance);
        Assert.False(await wrongFingerprint.RunOnceAsync(Ct));
        Assert.Null(placeholder.UserPin);

        // Matching KeyIds AND fingerprints are accepted and signing is enabled.
        var matching = ready.PublicKeys.ToDictionary(key => key.KeyId, key => key.Sha256Fingerprint, StringComparer.Ordinal);
        using var trusted = new DevelopmentSigningSupervisor(
            harness.NewBootstrap(), real, placeholder, harness.Status, harness.Options,
            matching, null, null, NullLogger<DevelopmentSigningSupervisor>.Instance);
        Assert.True(await trusted.RunOnceAsync(Ct));
        Assert.True((await real.SignAsync(placeholder.LicenseKey, Encoding.UTF8.GetBytes("x"), Ct)).Succeeded);
    }

    [Fact]
    public async Task StalledInstallerBodyIsCancelledByTheDeadlineAndLeavesNoTemporaryFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "faranou-installer-" + Guid.NewGuid().ToString("N")[..10]);
        using var release = new CancellationTokenSource();
        try
        {
            var paths = new DevelopmentSigningPaths(directory);
            var handler = new StallingHandler(release.Token);
            var installer = new WindowsMsiSoftHsmInstaller(
                paths,
                NullLogger<WindowsMsiSoftHsmInstaller>.Instance,
                () => new HttpClient(handler, disposeHandler: false),
                downloadDeadline: TimeSpan.FromMilliseconds(500));

            var download = installer.DownloadVerifiedMsiAsync(Ct);
            // Independent watchdog (much longer than the installer deadline): if the installer stopped applying its
            // deadline to the body read, this fires, releases the stub and FAILS the test instead of hanging.
            var watchdog = Task.Delay(TimeSpan.FromSeconds(20), Ct);
            var finished = await Task.WhenAny(download, watchdog);
            if (finished == watchdog)
            {
                release.Cancel();
                Assert.Fail("The installer did not cancel the stalled body read within its own deadline.");
            }

            Assert.True(handler.BodyReadStarted.IsCompleted, "The stub body read must have started.");
            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
            Assert.False(release.IsCancellationRequested, "Cancellation must come from the installer deadline, not the test.");
            Assert.NotNull(failure);
            Assert.Empty(Directory.EnumerateFiles(paths.DownloadDirectory));
        }
        finally
        {
            release.Cancel();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task CallerCancellationOfTheInstallerDownloadIsPropagatedAndNotReportedAsAFailedDownload()
    {
        var directory = Path.Combine(Path.GetTempPath(), "faranou-installer-" + Guid.NewGuid().ToString("N")[..10]);
        using var release = new CancellationTokenSource();
        try
        {
            var paths = new DevelopmentSigningPaths(directory);
            var handler = new StallingHandler(release.Token);
            var installer = new WindowsMsiSoftHsmInstaller(
                paths,
                NullLogger<WindowsMsiSoftHsmInstaller>.Instance,
                () => new HttpClient(handler, disposeHandler: false),
                downloadDeadline: TimeSpan.FromMinutes(5));
            using var caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);

            var download = installer.DownloadVerifiedMsiAsync(caller.Token);
            await handler.BodyReadStarted.WaitAsync(TimeSpan.FromSeconds(20), Ct);
            caller.Cancel();

            // The installer deadline is 5 minutes: finishing within seconds can only be the CALLER's cancellation.
            var finished = await Task.WhenAny(download, Task.Delay(TimeSpan.FromSeconds(20), Ct));
            if (finished != download)
            {
                release.Cancel();
                Assert.Fail("The installer did not honour the caller's cancellation (it waited for its own deadline).");
            }

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
            Assert.Empty(Directory.EnumerateFiles(paths.DownloadDirectory));
        }
        finally
        {
            release.Cancel();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task KeyRotationAddsANewVersionAndKeepsEarlierKeysTrustedForOldLicenses()
    {
        using var harness = Harness.Create();
        var first = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(first.Succeeded, first.Failure?.Code);

        // A signature made with the first key before rotation.
        var payload = Encoding.UTF8.GetBytes("{\"purpose\":\"license\"}");
        LicenseSigningResult oldSignature;
        using (var module = new Pkcs11SigningModule(
                   Options.Create(first.Options!), new TestHostEnvironment(Environments.Development), NullLogger<Pkcs11SigningModule>.Instance))
        {
            oldSignature = await module.SignAsync(first.Options!.LicenseKey, payload, Ct);
        }

        Assert.True(oldSignature.Succeeded);

        var rotated = await harness.NewBootstrap().RotateAsync([DevelopmentSigningBootstrap.LicensePurpose], Ct);
        Assert.True(rotated.Succeeded, rotated.Failure?.Code);
        Assert.Equal("license-dev-v2", rotated.Options!.LicenseKey.KeyId);
        Assert.Equal("provisioning-dev-v1", rotated.Options.ProvisioningKey.KeyId);
        Assert.Equal(["license-dev-v2"], rotated.CreatedKeyIds);

        var v1 = rotated.PublicKeys.Single(key => key.KeyId == "license-dev-v1");
        var v2 = rotated.PublicKeys.Single(key => key.KeyId == "license-dev-v2");
        Assert.False(v1.Active);
        Assert.True(v2.Active);
        Assert.NotEqual(v1.PublicKeySubjectPublicKeyInfoBase64, v2.PublicKeySubjectPublicKeyInfoBase64);

        // The old key is retained, so a license signed before rotation still verifies.
        using var oldVerifier = ECDsa.Create();
        oldVerifier.ImportSubjectPublicKeyInfo(Convert.FromBase64String(v1.PublicKeySubjectPublicKeyInfoBase64), out _);
        Assert.True(oldVerifier.VerifyData(
            payload, oldSignature.Signature.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        Assert.Equal(1, harness.CountObjects().PrivateKeys["license-dev-v1"]);

        // Both versions are published to the trust configuration; an idempotent re-run keeps v2 active.
        var trust = DevelopmentSigningBootstrap.BuildTrustConfiguration(rotated.PublicKeys);
        Assert.Contains("Licensing:TrustedSigningKeys:license-dev-v1:PublicKeySubjectPublicKeyInfoBase64", trust.Keys);
        Assert.Contains("Licensing:TrustedSigningKeys:license-dev-v2:PublicKeySubjectPublicKeyInfoBase64", trust.Keys);
        var again = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.Equal("license-dev-v2", again.Options!.LicenseKey.KeyId);
        Assert.Empty(again.CreatedKeyIds);

        var unknown = await harness.NewBootstrap().RotateAsync(["attacker"], Ct);
        Assert.Equal("unknown_purpose", unknown.Failure!.Code);
    }

    [Fact]
    public async Task PublishedTrustConfigurationIsAcceptedByAllThreeIndependentVendorTrustStores()
    {
        using var harness = Harness.Create();
        var result = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(result.Succeeded, result.Failure?.Code);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(DevelopmentSigningBootstrap.BuildTrustConfiguration(result.PublicKeys))
            .Build();

        Assert.True(new LicenseSigningTrustStore(configuration).TryGetTrustedPublicKey("license-dev-v1", out _));
        var provisioning = new ProvisioningPackageSigningTrustStore(
            configuration.GetSection("ProvisioningSigningTrust:Keys").Get<ProvisioningPackageSigningTrustedKeyOptions[]>()!);
        Assert.True(provisioning.TryGetTrustedPublicKey("provisioning-dev-v1", out _));
        var revocation = new OfflineRevocationSigningTrustStore(
            configuration.GetSection("OfflineRevocationSigningTrust:Keys").Get<OfflineRevocationSigningTrustedKeyOptions[]>()!);
        Assert.True(revocation.TryGetTrustedPublicKey("offline-revocation-dev-v1", out _));

        // A key of one purpose is not trusted in another purpose's store.
        Assert.False(provisioning.TryGetTrustedPublicKey("license-dev-v1", out _));
        Assert.False(revocation.TryGetTrustedPublicKey("provisioning-dev-v1", out _));
    }

    [Fact]
    public async Task ProductionNeverSignsWithSoftHsmEvenWhenSoftwareRiskIsAccepted()
    {
        using var harness = Harness.Create();
        var result = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(result.Succeeded, result.Failure?.Code);
        var options = result.Options!;
        options.AcceptSoftwareKeyRisk = true;

        using var production = new Pkcs11SigningModule(
            Options.Create(options), new TestHostEnvironment(Environments.Production), NullLogger<Pkcs11SigningModule>.Instance);
        Assert.False(await production.IsAvailableAsync(Ct));
        Assert.False((await production.SignAsync(options.LicenseKey, Encoding.UTF8.GetBytes("x"), Ct)).Succeeded);

        // The Development token and "-dev-v" keys are not usable in Staging either: separate tokens are required there.
        using var staging = new Pkcs11SigningModule(
            Options.Create(options), new TestHostEnvironment(Environments.Staging), NullLogger<Pkcs11SigningModule>.Instance);
        Assert.False(await staging.IsAvailableAsync(Ct));
        Assert.False((await staging.SignAsync(options.LicenseKey, Encoding.UTF8.GetBytes("x"), Ct)).Succeeded);
    }

    [Fact]
    public void RevokedLicenseKeyIsRejectedEvenWhenNoPublicKeyIsConfiguredAndDuplicateIndexedKeyIdsAreRefused()
    {
        var spki = Convert.ToBase64String(new byte[] { 4, 4, 4, 4, 5, 5, 5, 5 });
        var license = new DevelopmentSigningPublicKey("license", "license-dev-v1", spki, "f", true);
        var revokedWithoutKey = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Licensing:TrustedSigningKeys:license-dev-v1:Revoked"] = "true"
        }).Build();
        Assert.Throws<DevelopmentSigningTrustRevokedException>(() =>
            DevelopmentSigningBootstrap.BuildTrustConfiguration([license], revokedWithoutKey));
        // An unrevoked, unconfigured key can still be published.
        Assert.Single(DevelopmentSigningBootstrap.BuildTrustConfiguration([license], new ConfigurationBuilder().Build()));

        var provisioning = new DevelopmentSigningPublicKey("provisioning", "provisioning-dev-v1", spki, "f", true);
        var duplicated = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ProvisioningSigningTrust:Keys:0:KeyId"] = "provisioning-dev-v1",
            ["ProvisioningSigningTrust:Keys:0:PublicKeySubjectPublicKeyInfoBase64"] = spki,
            ["ProvisioningSigningTrust:Keys:0:Revoked"] = "true",
            ["ProvisioningSigningTrust:Keys:1:KeyId"] = "provisioning-dev-v1",
            ["ProvisioningSigningTrust:Keys:1:PublicKeySubjectPublicKeyInfoBase64"] = spki
        }).Build();
        Assert.Throws<DevelopmentSigningTrustConflictException>(() =>
            DevelopmentSigningBootstrap.BuildTrustConfiguration([provisioning], duplicated));
    }

    [Fact]
    public async Task RejectedStoredSoPinIsReportedAsPinRejectedAndNeverPresentedAgainSoTheTokenCannotLock()
    {
        using var harness = Harness.Create();
        var real = DevelopmentSigningSecretStores.GeneratePins();
        harness.InitTokenOnly(real); // token has the real SO PIN but no user PIN yet
        harness.Secrets.Write(real with { SoPin = "WrongWrongWrongWrongWrongWrong01" });

        var bootstrap = harness.NewBootstrap();
        for (var attempt = 0; attempt < 6; attempt++) // SoftHSM locks the SO PIN after 3 wrong logins
        {
            var rejected = await bootstrap.EnsureAsync(allowInstall: false, Ct);
            Assert.False(rejected.Succeeded);
            Assert.Equal("pin_rejected", rejected.Failure!.Code);
        }

        // The token was not locked: with the right SO PIN a fresh process completes the interrupted setup.
        harness.Secrets.Write(real);
        var completed = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(completed.Succeeded, completed.Failure?.Code);
    }

    [Fact]
    public async Task ManifestWithoutStateIsNeverUsedToGenerateKeysButAFreshDirectoryStillWorks()
    {
        using var harness = Harness.Create();
        Assert.True((await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct)).Succeeded);
        var manifestBefore = File.ReadAllText(harness.Paths.PublicKeysFile);
        var pins = harness.Secrets.Read()!;
        File.Delete(harness.Paths.StateFile); // lost state, token and manifest survive

        var result = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);

        Assert.False(result.Succeeded);
        Assert.Equal("state_missing_manifest_present", result.Failure!.Code);
        Assert.False(File.Exists(harness.Paths.StateFile));
        Assert.Equal(manifestBefore, File.ReadAllText(harness.Paths.PublicKeysFile));
        Assert.Equal(1, harness.CountObjects(pins.UserPin).PrivateKeys["license-dev-v1"]);

        File.WriteAllText(harness.Paths.StateFile, "{ not json");
        var corrupt = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.Equal("state_corrupt", corrupt.Failure!.Code);
        Assert.DoesNotContain("حذف کنید", corrupt.Failure.MessageFa, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FailedManifestRollbackIsReportedSeparatelyAndTheNextRunRealignsTheManifest()
    {
        using var harness = Harness.Create();
        Assert.True((await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct)).Succeeded);
        var stateBefore = File.ReadAllText(harness.Paths.StateFile);

        var bootstrap = harness.NewBootstrap();
        bootstrap.BeforeAtomicWrite = path =>
        {
            if (path == harness.Paths.StateFile)
            {
                // The new manifest is already published; make the rollback impossible too.
                File.Delete(harness.Paths.PublicKeysFile);
                Directory.CreateDirectory(Path.Combine(harness.Paths.PublicKeysFile, "blocker"));
                throw new IOException("injected failure of the second publication file");
            }
        };
        var failed = await bootstrap.RotateAsync([DevelopmentSigningBootstrap.LicensePurpose], Ct);

        Assert.False(failed.Succeeded);
        Assert.Equal("publication_inconsistent", failed.Failure!.Code);
        Assert.Equal(stateBefore, File.ReadAllText(harness.Paths.StateFile)); // state.json is authoritative

        Directory.Delete(harness.Paths.PublicKeysFile, recursive: true);
        File.WriteAllText(harness.Paths.PublicKeysFile, "{}");
        var realigned = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(realigned.Succeeded, realigned.Failure?.Code);
        Assert.Equal("license-dev-v1", realigned.Options!.LicenseKey.KeyId);
        Assert.Contains("license-dev-v1", File.ReadAllText(harness.Paths.PublicKeysFile), StringComparison.Ordinal);
    }

    [Fact]
    public void HealthyProbeClearsOnlyConnectionFailuresAndKeepsOtherBootstrapFailures()
    {
        var status = new DevelopmentSigningStatus(TimeProvider.System);
        status.RecordFailure(new DevelopmentSigningFailure("state_directory_not_private", "x"));
        status.RecordHealth(healthy: true);

        var snapshot = status.Snapshot();
        Assert.Equal("state_directory_not_private", snapshot.LastErrorCode);
        Assert.NotEqual("Ready", snapshot.Phase);
        Assert.True(snapshot.Pkcs11Connected);
    }

    [Fact]
    public async Task StartupRevocationDiagnosisSurvivesTheFirstRecoveryCycle()
    {
        using var harness = Harness.Create();
        var ready = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        var live = ready.Options!;
        using var real = new Pkcs11SigningModule(
            Options.Create(live), new TestHostEnvironment(Environments.Development), NullLogger<Pkcs11SigningModule>.Instance);
        var flaky = new LostConnectionModule(real);
        harness.Status.RecordFailure(new DevelopmentSigningFailure("trust_key_revoked", "revoked"));
        using var supervisor = new DevelopmentSigningSupervisor(
            harness.NewBootstrap(), flaky, live, harness.Status, harness.Options,
            new Dictionary<string, string>(StringComparer.Ordinal), // the revoked key was excluded from startup trust
            startupResult: null, scopeFactory: null, NullLogger<DevelopmentSigningSupervisor>.Instance);

        Assert.False(await supervisor.RunOnceAsync(Ct));

        var snapshot = harness.Status.Snapshot();
        Assert.Equal("trust_key_revoked", snapshot.LastErrorCode);
        Assert.True(snapshot.RestartRequired);
    }

    [Fact]
    public async Task SupervisorRecoversFromALostConnectionAndSignsAgainWithoutADeveloperStep()
    {
        using var harness = Harness.Create();
        var ready = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        Assert.True(ready.Succeeded, ready.Failure?.Code);
        var live = ready.Options!;

        using var real = new Pkcs11SigningModule(
            Options.Create(live), new TestHostEnvironment(Environments.Development), NullLogger<Pkcs11SigningModule>.Instance);
        var flaky = new LostConnectionModule(real);
        Assert.False(await flaky.IsAvailableAsync(Ct));

        using var supervisor = new DevelopmentSigningSupervisor(
            harness.NewBootstrap(), flaky, live, harness.Status, harness.Options,
            ready.PublicKeys.ToDictionary(key => key.KeyId, key => key.Sha256Fingerprint, StringComparer.Ordinal),
            startupResult: null, scopeFactory: null, NullLogger<DevelopmentSigningSupervisor>.Instance);
        // The connection stays "lost" until the supervisor's exclusive recovery cycle runs.
        Assert.True(await supervisor.RunOnceAsync(Ct));
        Assert.Equal(1, harness.Status.Snapshot().RecoveryAttempts);
        Assert.Equal("Ready", harness.Status.Snapshot().Phase);
        Assert.False(harness.Status.Snapshot().RestartRequired);

        var signature = await real.SignAsync(live.LicenseKey, Encoding.UTF8.GetBytes("after-recovery"), Ct);
        Assert.True(signature.Succeeded);
    }

    [Fact]
    public async Task SupervisorDoesNotRetryARejectedPinBecauseThatCouldLockTheToken()
    {
        using var harness = Harness.Create();
        var ready = await harness.NewBootstrap().EnsureAsync(allowInstall: false, Ct);
        var live = ready.Options!;
        using var real = new Pkcs11SigningModule(
            Options.Create(live), new TestHostEnvironment(Environments.Development), NullLogger<Pkcs11SigningModule>.Instance);
        var flaky = new LostConnectionModule(real);
        harness.Status.RecordFailure(new DevelopmentSigningFailure("pin_rejected", "x"));

        using var supervisor = new DevelopmentSigningSupervisor(
            harness.NewBootstrap(), flaky, live, harness.Status, harness.Options,
            new Dictionary<string, string>(StringComparer.Ordinal), null, null, NullLogger<DevelopmentSigningSupervisor>.Instance);

        Assert.False(await supervisor.RunOnceAsync(Ct));
        Assert.Equal(0, harness.Status.Snapshot().RecoveryAttempts);
    }

    [Fact]
    public async Task ExplicitModulePathThatDoesNotExistFailsWithoutRunningTheInstaller()
    {
        using var harness = Harness.Create();
        harness.Options.ModulePath = Path.Combine(harness.Dir, "missing", OperatingSystem.IsWindows() ? "softhsm2-x64.dll" : "libsofthsm2.so");
        var installer = new CountingInstaller();

        var result = await harness.NewBootstrap(installer).EnsureAsync(allowInstall: true, Ct);

        Assert.False(result.Succeeded);
        Assert.Equal("module_not_found", result.Failure!.Code);
        Assert.Equal(0, installer.Calls);
        Assert.Equal("module_not_found", harness.Status.Snapshot().LastErrorCode);
    }

    [Fact]
    public async Task InstallerRefusesADownloadWhoseHashDoesNotMatchAndLeavesNoFileBehind()
    {
        var directory = Path.Combine(Path.GetTempPath(), "faranou-installer-" + Guid.NewGuid().ToString("N")[..10]);
        try
        {
            var paths = new DevelopmentSigningPaths(directory);
            var handler = new StubHandler(Encoding.UTF8.GetBytes("not the pinned installer"));
            var installer = new WindowsMsiSoftHsmInstaller(
                paths, NullLogger<WindowsMsiSoftHsmInstaller>.Instance, () => new HttpClient(handler, disposeHandler: false));

            await Assert.ThrowsAsync<InvalidDataException>(() => installer.DownloadVerifiedMsiAsync(Ct));

            Assert.Empty(Directory.EnumerateFiles(paths.DownloadDirectory));
            Assert.Equal(64, WindowsMsiSoftHsmInstaller.MsiSha256.Length);
            Assert.StartsWith("https://github.com/disig/SoftHSM2-for-Windows/", WindowsMsiSoftHsmInstaller.MsiUrl, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task InstallerAcceptsAMatchingHashOnceAndReusesTheVerifiedFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "faranou-installer-" + Guid.NewGuid().ToString("N")[..10]);
        try
        {
            var bytes = Encoding.UTF8.GetBytes("pretend installer bytes");
            var paths = new DevelopmentSigningPaths(directory);
            var handler = new StubHandler(bytes);
            var installer = new WindowsMsiSoftHsmInstaller(
                paths,
                NullLogger<WindowsMsiSoftHsmInstaller>.Instance,
                () => new HttpClient(handler, disposeHandler: false),
                Convert.ToHexString(SHA256.HashData(bytes)));

            var first = await installer.DownloadVerifiedMsiAsync(Ct);
            var second = await installer.DownloadVerifiedMsiAsync(Ct);

            Assert.Equal(first, second);
            Assert.Equal(1, handler.Requests);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(first, Ct));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task InstallerDoesNothingOnNonWindowsHosts()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Covers the non-Windows refusal only.");
        }

        var installer = new WindowsMsiSoftHsmInstaller(
            new DevelopmentSigningPaths(Path.Combine(Path.GetTempPath(), "faranou-installer-unused")),
            NullLogger<WindowsMsiSoftHsmInstaller>.Instance);
        var result = await installer.InstallAsync(Ct);

        Assert.False(result.Succeeded);
        Assert.Equal("install_unsupported_platform", result.ErrorCode);
    }

    [Fact]
    public void EnvironmentPolicyForbidsSoftHsmInProductionAndDevelopmentArtefactsOutsideDevelopment()
    {
        var softHsm = DevelopmentOptions("/usr/lib/softhsm/libsofthsm2.so", Pkcs11SigningEnvironmentPolicy.DevelopmentTokenLabelPrefix);
        var hardware = DevelopmentOptions("/opt/hsm/libvendor-hsm.so", "VendorProdToken", "license-prod-v1", "provisioning-prod-v1", "offline-revocation-prod-v1");

        Assert.Throws<InvalidOperationException>(() =>
            Pkcs11SigningEnvironmentPolicy.EnsureAllowed(softHsm, new TestHostEnvironment(Environments.Production)));
        Assert.Throws<InvalidOperationException>(() =>
            Pkcs11SigningEnvironmentPolicy.EnsureAllowed(softHsm, new TestHostEnvironment(Environments.Staging)));
        Pkcs11SigningEnvironmentPolicy.EnsureAllowed(softHsm, new TestHostEnvironment(Environments.Development));
        Pkcs11SigningEnvironmentPolicy.EnsureAllowed(hardware, new TestHostEnvironment(Environments.Production));
        Pkcs11SigningEnvironmentPolicy.EnsureAllowed(hardware, new TestHostEnvironment(Environments.Staging));

        // A separate Staging SoftHSM token with its own non-development identifiers stays allowed (D-056).
        var stagingSoft = DevelopmentOptions("/usr/lib/softhsm/libsofthsm2.so", "VendorStagingToken", "license-stg-v1", "provisioning-stg-v1", "offline-revocation-stg-v1");
        Pkcs11SigningEnvironmentPolicy.EnsureAllowed(stagingSoft, new TestHostEnvironment(Environments.Staging));
        Assert.Throws<InvalidOperationException>(() =>
            Pkcs11SigningEnvironmentPolicy.EnsureAllowed(stagingSoft, new TestHostEnvironment(Environments.Production)));
    }

    [Fact]
    public async Task ProductionHostStartupRefusesASoftHsmModuleBeforeServing()
    {
        var options = DevelopmentOptions("/usr/lib/softhsm/libsofthsm2.so", "VendorProdToken", "license-prod-v1", "provisioning-prod-v1", "offline-revocation-prod-v1");
        options.AssuranceLevel = "Software";
        options.AcceptSoftwareKeyRisk = true;
        options.UserPin = "irrelevant-test-pin-0000000000000000";
        var service = new Pkcs11SigningAssuranceStartupService(
            Options.Create(options),
            new TestHostEnvironment(Environments.Production),
            scopeFactory: null!,
            NullLogger<Pkcs11SigningAssuranceStartupService>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(Ct));
    }

    [Fact]
    public void StandardLauncherProfileDoesNotEnableDevelopmentSigningOrAnyInstallerStep()
    {
        var launchSettings = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "Vendor", "Vendor.Host", "Properties", "launchSettings.json"));
        using var document = JsonDocument.Parse(launchSettings);
        var profiles = document.RootElement.GetProperty("profiles");

        // The standard product profile must never pull SoftHSM2/PKCS#11, download anything or run
        // msiexec at startup: entering the Vendor panel is independent of signing hardware.
        var standardVariables = profiles.GetProperty("Vendor.Host").GetProperty("environmentVariables");
        Assert.False(standardVariables.TryGetProperty("FARANO_VENDOR_DevelopmentSigning__Enabled", out _));
        Assert.False(standardVariables.TryGetProperty("FARANO_VENDOR_Signing__Pkcs11__Enabled", out _));

        // The SoftHSM2 development token stays available as an explicit opt-in profile only.
        var optInVariables = profiles.GetProperty("Vendor.Host.SoftHsmSigning").GetProperty("environmentVariables");
        Assert.Equal("true", optInVariables.GetProperty("FARANO_VENDOR_DevelopmentSigning__Enabled").GetString());
        Assert.DoesNotContain("PIN", launchSettings, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AutoInstallDefaultsToFalseSoStartupNeverInstallsSoftHsm()
    {
        var options = new DevelopmentSigningOptions();
        Assert.False(options.AutoInstall);
    }

    private static Pkcs11SigningOptions DevelopmentOptions(
        string modulePath,
        string tokenLabel,
        string licenseKey = "license-dev-v1",
        string provisioningKey = "provisioning-dev-v1",
        string revocationKey = "offline-revocation-dev-v1") => new()
    {
        ModulePath = modulePath,
        TokenLabel = tokenLabel,
        UserPin = "unused",
        AssuranceLevel = "Software",
        LicenseKey = new Pkcs11SigningKeyOptions { KeyId = licenseKey },
        ProvisioningKey = new Pkcs11SigningKeyOptions { KeyId = provisioningKey },
        OfflineRevocationKey = new Pkcs11SigningKeyOptions { KeyId = revocationKey }
    };

    private static void PrivateDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void GrantEveryoneModify(string path)
    {
        var info = new DirectoryInfo(path);
        var security = info.GetAccessControl();
        security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid, null),
            System.Security.AccessControl.FileSystemRights.Modify,
            System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
            System.Security.AccessControl.PropagationFlags.None,
            System.Security.AccessControl.AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    private static LicensePayload ValidPayload() => new(
        FormatVersion: LicenseAlgorithms.CurrentFormatVersion,
        LicenseId: "license-123",
        InstallationId: "install-123",
        ProductCode: "FARANOU",
        LicenseKind: LicensePayload.KindPerpetual,
        IssuedAtUtc: new DateTimeOffset(2026, 10, 28, 10, 0, 0, TimeSpan.Zero),
        NotBeforeUtc: new DateTimeOffset(2026, 10, 28, 10, 0, 0, TimeSpan.Zero),
        ExpiresAtUtc: null,
        GraceDays: 30,
        Sequence: 1,
        Limits: new LicenseLimits(null, new[] { "finance", "sales" }));

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Template.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private sealed record FailureOrSuccess(bool Succeeded, string? Code);

    private sealed class RecordingAuditWriter : IVendorAuditWriter
    {
        public Task<VendorAuditWriteResult> AppendAsync(VendorAuditWriteRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new VendorAuditWriteResult(Guid.NewGuid(), "hash", "previous"));
    }

    private sealed class StallingHandler(CancellationToken release) : HttpMessageHandler
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes when the installer has entered the body read.</summary>
        public Task BodyReadStarted => _started.Task;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StreamContent(new StallingStream(_started, release))
            });

        private sealed class StallingStream(TaskCompletionSource started, CancellationToken release) : Stream
        {
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                started.TrySetResult();
                // Only the caller's token (deadline / user) or the test's release token ends the stall.
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, release);
                await Task.Delay(Timeout.Infinite, linked.Token);
                return 0;
            }
        }
    }

    private sealed class CountingInstaller : ISoftHsmInstaller
    {
        public int Calls { get; private set; }

        public Task<SoftHsmInstallResult> InstallAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(SoftHsmInstallResult.Failure("install_failed", "x"));
        }
    }

    private sealed class StubHandler(byte[] content) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(content) });
        }
    }

    /// <summary>Reports the connection as lost until reset; every other call goes to the real PKCS#11 module.</summary>
    private sealed class LostConnectionModule(Pkcs11SigningModule inner) : IPkcs11SigningModule, IPkcs11SigningModuleRecovery
    {
        public bool LoginRejected => inner.LoginRejected;

        private bool _lost = true;

        public void Reset() => _lost = false;

        public ValueTask<LicenseSigningResult> SignAsync(
            Pkcs11SigningKeyOptions key, ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken = default) =>
            inner.SignAsync(key, canonicalPayload, cancellationToken);

        public ValueTask<bool> IsAvailableAsync(CancellationToken cancellationToken = default) =>
            _lost ? ValueTask.FromResult(false) : inner.IsAvailableAsync(cancellationToken);

        public async Task<T> RunWithExclusiveConnectionAsync<T>(
            Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken = default)
        {
            var result = await ((IPkcs11SigningModuleRecovery)inner).RunWithExclusiveConnectionAsync(action, cancellationToken);
            _lost = false;
            return result;
        }
    }

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Faranou.Vendor.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed record ObjectCounts(
        int TokensWithLabel,
        Dictionary<string, int> PrivateKeys,
        Dictionary<string, int> PublicKeys);

    /// <summary>Isolated Development state folder + token over the real SoftHSM2 module; restores SOFTHSM2_CONF.</summary>
    private sealed class Harness : IDisposable
    {
        private readonly string? _originalConfiguration = Environment.GetEnvironmentVariable("SOFTHSM2_CONF");
        private readonly SoftHsmLocation _location;

        private Harness(SoftHsmLocation location, string directory)
        {
            _location = location;
            Dir = directory;
            Options = new DevelopmentSigningOptions
            {
                Enabled = true,
                AutoInstall = false,
                StateDirectory = directory,
                ModulePath = location.ModulePath,
                UtilityPath = location.UtilityPath,
                TokenLabel = Pkcs11SigningEnvironmentPolicy.DevelopmentTokenLabelPrefix + Guid.NewGuid().ToString("N")[..8]
            };
            Paths = DevelopmentSigningPaths.Resolve(Options);
            Secrets = DevelopmentSigningSecretStores.Create(Paths);
        }

        public string Dir { get; }
        public DevelopmentSigningOptions Options { get; }
        public DevelopmentSigningPaths Paths { get; }
        public IDevelopmentSigningSecretStore Secrets { get; }
        public DevelopmentSigningStatus Status { get; } = new(TimeProvider.System);

        public static Harness Create()
        {
            var location = SoftHsmLocator.Find(new DevelopmentSigningOptions());
            if (location is null)
            {
                if (Environment.GetEnvironmentVariable("FARANO_REQUIRE_PKCS11") == "1")
                {
                    Assert.Fail("Vendor CI requires SoftHSM2 (module and softhsm2-util) for the Development signing tests.");
                }

                Assert.Skip("SoftHSM2 is not installed on this machine; Development signing integration tests are skipped.");
            }

            var directory = Path.Combine(Path.GetTempPath(), "faranou-devsign-" + Guid.NewGuid().ToString("N")[..12]);
            return new Harness(location, directory);
        }

        public DevelopmentSigningBootstrap NewBootstrap(ISoftHsmInstaller? installer = null, TimeSpan? lockTimeout = null) =>
            new(
                Options,
                Paths,
                Secrets,
                installer ?? new NoSoftHsmInstaller(NullLogger<NoSoftHsmInstaller>.Instance),
                Status,
                NullLogger.Instance,
                lockTimeout);

        /// <summary>Removes the stored PINs from the store this platform really uses (Credential Manager or pins.json).</summary>
        public void RemoveSecrets()
        {
            if (OperatingSystem.IsWindows())
            {
                _ = CredDelete(DevelopmentSigningSecretStores.CredentialTarget(Paths), 1, 0);
            }
            else if (File.Exists(Paths.PinFile))
            {
                File.Delete(Paths.PinFile);
            }
        }

        /// <summary>Creates the token with C_InitToken only, as a first run that stopped before C_InitPIN would leave it.</summary>
        public void InitTokenOnly(DevelopmentSigningPins pins)
        {
            DevelopmentSigningDirectories.CreateOwnerOnly(Paths.StateDirectory);
            DevelopmentSigningDirectories.CreateOwnerOnly(Paths.TokenDirectory);
            File.WriteAllText(
                Paths.ConfigFile,
                $"directories.tokendir = {Paths.TokenDirectory}{Environment.NewLine}objectstore.backend = file{Environment.NewLine}log.level = ERROR{Environment.NewLine}slots.removable = false{Environment.NewLine}");
            NativeEnvironment.Set("SOFTHSM2_CONF", Paths.ConfigFile);
            var factories = new Pkcs11InteropFactories();
            using var library = factories.Pkcs11LibraryFactory.LoadPkcs11Library(
                factories, _location.ModulePath, AppType.MultiThreaded);
            var free = library.GetSlotList(SlotsType.WithOrWithoutTokenPresent)
                .First(slot => !slot.GetTokenInfo().TokenFlags.TokenInitialized);
            free.InitToken(pins.SoPin, Options.TokenLabel);
        }

        /// <summary>Destroys BOTH halves of a key pair on the token (simulates a lost key under a surviving token).</summary>
        public void DestroyKeyObjects(string keyId, string userPin)
        {
            var factories = new Pkcs11InteropFactories();
            using var library = factories.Pkcs11LibraryFactory.LoadPkcs11Library(
                factories, _location.ModulePath, AppType.MultiThreaded);
            var slot = library.GetSlotList(SlotsType.WithTokenPresent)
                .Single(item => item.GetTokenInfo().Label.Trim() == Options.TokenLabel);
            using var session = slot.OpenSession(SessionType.ReadWrite);
            session.Login(CKU.CKU_USER, userPin);
            try
            {
                foreach (var kind in new[] { CKO.CKO_PRIVATE_KEY, CKO.CKO_PUBLIC_KEY })
                {
                    var template = new List<IObjectAttribute>
                    {
                        session.Factories.ObjectAttributeFactory.Create(CKA.CKA_CLASS, kind),
                        session.Factories.ObjectAttributeFactory.Create(CKA.CKA_LABEL, keyId)
                    };
                    foreach (var handle in session.FindAllObjects(template))
                    {
                        session.DestroyObject(handle);
                    }

                    template.ForEach(attribute => attribute.Dispose());
                }
            }
            finally
            {
                session.Logout();
            }
        }

        public ObjectCounts CountObjects(string? userPin = null)
        {
            userPin ??= Secrets.Read()!.UserPin;
            var factories = new Pkcs11InteropFactories();
            using var library = factories.Pkcs11LibraryFactory.LoadPkcs11Library(
                factories, _location.ModulePath, AppType.MultiThreaded);
            var slots = library.GetSlotList(SlotsType.WithTokenPresent)
                .Where(slot => slot.GetTokenInfo().Label.Trim() == Options.TokenLabel)
                .ToList();
            var privateKeys = new Dictionary<string, int>(StringComparer.Ordinal);
            var publicKeys = new Dictionary<string, int>(StringComparer.Ordinal);
            if (slots.Count == 1)
            {
                using var session = slots[0].OpenSession(SessionType.ReadOnly);
                session.Login(CKU.CKU_USER, userPin);
                try
                {
                    foreach (var (kind, target) in new[] { (CKO.CKO_PRIVATE_KEY, privateKeys), (CKO.CKO_PUBLIC_KEY, publicKeys) })
                    {
                        var template = new List<IObjectAttribute> { session.Factories.ObjectAttributeFactory.Create(CKA.CKA_CLASS, kind) };
                        foreach (var handle in session.FindAllObjects(template))
                        {
                            var label = session.GetAttributeValue(handle, [CKA.CKA_LABEL])[0].GetValueAsString();
                            target[label] = target.GetValueOrDefault(label) + 1;
                        }

                        template[0].Dispose();
                    }
                }
                finally
                {
                    session.Logout();
                }
            }

            return new ObjectCounts(slots.Count, privateKeys, publicKeys);
        }

        /// <summary>True only if the secret key bytes (CKA_VALUE-style attributes) could actually be read from the token.</summary>
        public bool TryReadPrivateKeyValue(string keyId, string userPin)
        {
            var factories = new Pkcs11InteropFactories();
            using var library = factories.Pkcs11LibraryFactory.LoadPkcs11Library(
                factories, _location.ModulePath, AppType.MultiThreaded);
            var slot = library.GetSlotList(SlotsType.WithTokenPresent)
                .Single(item => item.GetTokenInfo().Label.Trim() == Options.TokenLabel);
            using var session = slot.OpenSession(SessionType.ReadOnly);
            session.Login(CKU.CKU_USER, userPin);
            try
            {
                var template = new List<IObjectAttribute>
                {
                    session.Factories.ObjectAttributeFactory.Create(CKA.CKA_CLASS, CKO.CKO_PRIVATE_KEY),
                    session.Factories.ObjectAttributeFactory.Create(CKA.CKA_LABEL, keyId)
                };
                var handle = session.FindAllObjects(template).Single();
                template.ForEach(attribute => attribute.Dispose());
                try
                {
                    var attributes = session.GetAttributeValue(handle, [CKA.CKA_VALUE]);
                    return !attributes[0].CannotBeRead && attributes[0].GetValueAsByteArray() is { Length: > 0 };
                }
                catch (Pkcs11Exception exception) when (exception.RV == CKR.CKR_ATTRIBUTE_SENSITIVE)
                {
                    return false;
                }
            }
            finally
            {
                session.Logout();
            }
        }

        public void Dispose()
        {
            try
            {
                RemoveSecrets(); // leaves no test credential behind in Windows Credential Manager
            }
            catch (IOException)
            {
            }

            if (_originalConfiguration is null)
            {
                NativeEnvironment.Unset("SOFTHSM2_CONF");
            }
            else
            {
                NativeEnvironment.Set("SOFTHSM2_CONF", _originalConfiguration);
            }

            try
            {
                if (Directory.Exists(Dir))
                {
                    Directory.Delete(Dir, recursive: true);
                }
            }
            catch (IOException)
            {
                // Best effort cleanup of a throwaway test token.
            }
        }
    }
}
