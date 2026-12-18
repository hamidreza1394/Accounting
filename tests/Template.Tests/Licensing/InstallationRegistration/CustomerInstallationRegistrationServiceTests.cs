using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Infrastructure.Licensing.InstallationRegistration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests.Licensing.InstallationRegistration;

public sealed class CustomerInstallationRegistrationServiceTests : IDisposable
{
    private static readonly string InstallationId = "install-0001";
    private static readonly string CustomerReference = "customer-ref-01";
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    private readonly string _databaseName = "reg-tests-" + Guid.NewGuid().ToString("N");
    private readonly Data.DatabaseContext _database;
    private readonly InstallationRegistrationTestSupport.TestSigningKey _vendorKey =
        InstallationRegistrationTestSupport.TestSigningKey.CreateVendorKey();
    private readonly string _exchangeDirectory =
        Path.Combine(Path.GetTempPath(), "faranou-registration-" + Guid.NewGuid().ToString("N"));

    public CustomerInstallationRegistrationServiceTests()
    {
        _database = new Data.DatabaseContext(
            new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase(_databaseName).Options);
        Directory.CreateDirectory(_exchangeDirectory);
    }

    public void Dispose()
    {
        _vendorKey.Dispose();
        _database.Dispose();
        try { Directory.Delete(_exchangeDirectory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static Domain.InstallationIdentity EnrolledIdentity(
        LicenseInstallationKeyAssurance assurance,
        int keyVersion = 1,
        string? providerName = null,
        string keyId = InstallationRegistrationTestSupport.CustomerKeyId) => new()
    {
        InstallationId = InstallationId,
        KeyId = keyId,
        KeyVersion = keyVersion,
        ProviderName = providerName ?? (assurance == LicenseInstallationKeyAssurance.HardwareTpm
            ? WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName
            : WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName),
        AssuranceLevel = assurance.ToString(),
        OsInstallationMarkerDigest = new string('a', 64),
        PublicKeyFingerprint = string.Empty,
        PublicKeySubjectPublicKeyInfoBase64 = string.Empty,
        SoftwareProviderRiskAcceptedAtUtc = assurance == LicenseInstallationKeyAssurance.SoftwareProtected
            ? new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
            : null,
        State = Domain.InstallationIdentity.StateCurrent,
        ProvisionedAtUtc = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
    };

    private async Task SeedIdentityAsync(
        LicenseInstallationKeyAssurance assurance,
        int keyVersion = 1,
        string? providerName = null,
        string keyId = InstallationRegistrationTestSupport.CustomerKeyId)
    {
        var identity = EnrolledIdentity(assurance, keyVersion, providerName, keyId);
        _database.InstallationIdentities.Add(identity);
        await _database.SaveChangesAsync();
        await InstallationRegistrationTestSupport.SeedInstalledLicenseAsync(
            _database, identity.Id, InstallationId, "FARANOU-BASE",
            "LIC-TEST-" + Guid.NewGuid().ToString("N")[..10], Now.AddDays(-1));
    }

    private async Task SeedIdentityWithFingerprintAsync(
        InstallationRegistrationTestSupport.TestSigningKey key,
        LicenseInstallationKeyAssurance assurance,
        int keyVersion = 1)
    {
        var identity = EnrolledIdentity(assurance, keyVersion);
        identity.KeyId = key.KeyId;
        identity.PublicKeyFingerprint = key.Metadata.PublicKeyFingerprint;
        _database.InstallationIdentities.Add(identity);
        await _database.SaveChangesAsync();
        await InstallationRegistrationTestSupport.SeedInstalledLicenseAsync(
            _database, identity.Id, InstallationId, "FARANOU-BASE",
            "LIC-TEST-" + Guid.NewGuid().ToString("N")[..10], Now.AddDays(-1));
    }

    private CustomerInstallationRegistrationService CreateService(
        InstallationRegistrationTestSupport.TestSigningKey? installationKey,
        InstallationRegistrationTestSupport.FixedTimeProvider? time = null,
        InstallationRegistrationOptions? options = null,
        IInstallationServerInventoryCollector? collector = null,
        ILocalInstallationKeyMetadataProvider? metadataProvider = null,
        IInstallationRegistrationSigner? signer = null,
        WindowsCngLicenseInstallationKeyOptions? keyOptions = null)
    {
        return new CustomerInstallationRegistrationService(
            _database,
            Microsoft.Extensions.Options.Options.Create(keyOptions ?? new WindowsCngLicenseInstallationKeyOptions
            {
                ProviderName = installationKey?.Metadata.ProviderName ??
                    WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                KeyVersion = 1,
            }),
            Microsoft.Extensions.Options.Options.Create(new Infrastructure.Provisioning.CustomerProvisioningSettings
            {
                InstallationId = InstallationId,
                CustomerReference = CustomerReference,
            }),
            Microsoft.Extensions.Options.Options.Create(options ?? new InstallationRegistrationOptions
            {
                Enabled = true,
                ExchangeDirectory = _exchangeDirectory,
            }),
            metadataProvider ?? new InstallationRegistrationTestSupport.FakeInstallationKeyMetadataProvider(installationKey),
            signer ?? new InstallationRegistrationTestSupport.FakeInstallationRegistrationSigner(installationKey),
            collector ?? new InstallationRegistrationTestSupport.FakeInventoryCollector(
                InstallationRegistrationTestSupport.DefaultFacts),
            new StaticTrustedKeyResolver(
            [
                new TrustedPublicKey(
                    InstallationRegistrationTestSupport.VendorKeyId,
                    LicenseAlgorithms.EcdsaP256Sha256,
                    _vendorKey.Metadata.PublicKeySubjectPublicKeyInfo)
            ]),
            time ?? new InstallationRegistrationTestSupport.FixedTimeProvider(Now),
            NullLogger<CustomerInstallationRegistrationService>.Instance);
    }

    private static async Task<InstallationRegistrationRequest> ExportAndReadRequestAsync(
        CustomerInstallationRegistrationService service, string expectedFilePathRoot)
    {
        var outcome = await service.ExportRequestAsync();
        Assert.True(outcome.Succeeded, outcome.ErrorCode);
        Assert.False(outcome.AlreadyRegistered);
        Assert.NotNull(outcome.FilePath);
        Assert.StartsWith(expectedFilePathRoot, outcome.FilePath);
        return InstallationRegistrationTestSupport.ReadRequest(outcome.FilePath!);
    }

    [Fact]
    public async Task HardwareTpm_ExportsSignedRequestAndImportsAcceptedResponse()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var signer = new InstallationRegistrationTestSupport.FakeInstallationRegistrationSigner(key);
        var service = CreateService(key, signer: signer);

        var request = await ExportAndReadRequestAsync(service, _exchangeDirectory);

        Assert.Equal("HardwareTpm", request.Identity.AssuranceLevel);
        Assert.Equal(WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, request.Identity.ProviderName);
        Assert.Equal(CustomerReference, request.CustomerReference);
        Assert.Equal(InstallationId, request.InstallationId);
        Assert.Equal(WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, signer.LastOptions!.ProviderName);

        var responseFile = InstallationRegistrationTestSupport.WriteResponseFile(_exchangeDirectory, _vendorKey, request);
        var imported = await service.ImportResponseAsync(responseFile);

        Assert.True(imported.Succeeded, imported.ErrorCode);
        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, imported.Decision);
        Assert.Equal("registration-test0001", imported.VendorInstallationReference);
        Assert.Equal("HardwareTpm", imported.AssuranceLevel);
        Assert.Null(imported.ErrorCode);

        var audit = await _database.SecurityAuditEvents
            .Where(item => item.EventType == CustomerInstallationRegistrationService.AuditEventType)
            .ToListAsync();
        Assert.Contains(audit, item => item.DetailsJson!.Contains("Accepted"));
        Assert.All(audit, item => Assert.DoesNotContain("PRIVATE", item.DetailsJson!));
    }

    [Fact]
    public async Task SoftwareProtected_SelectsSoftwareProviderHonestly()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName, LicenseInstallationKeyAssurance.SoftwareProtected);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.SoftwareProtected);
        var signer = new InstallationRegistrationTestSupport.FakeInstallationRegistrationSigner(key);
        var service = CreateService(key, signer: signer, keyOptions: new WindowsCngLicenseInstallationKeyOptions
        {
            // Default options point at TPM; the service must use the enrolled key's recorded provider.
            ProviderName = WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
            KeyVersion = 1,
            MachineKey = true,
        });

        var request = await ExportAndReadRequestAsync(service, _exchangeDirectory);

        Assert.Equal("SoftwareProtected", request.Identity.AssuranceLevel);
        Assert.Equal(WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName, request.Identity.ProviderName);
        Assert.Equal(WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName, signer.LastOptions!.ProviderName);
        Assert.True(signer.LastOptions.MachineKey);
        Assert.Equal(1, signer.LastOptions.KeyVersion);
        Assert.True(signer.LastSoftwareConsent);
    }

    [Fact]
    public async Task ProviderMismatch_FailsClosedBeforeSigning()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        using var wrongKey = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName, LicenseInstallationKeyAssurance.SoftwareProtected);
        var signer = new InstallationRegistrationTestSupport.FakeInstallationRegistrationSigner(key);
        var service = CreateService(key,
            metadataProvider: new InstallationRegistrationTestSupport.MismatchedProviderMetadataProvider(wrongKey.Metadata),
            signer: signer);

        var outcome = await service.ExportRequestAsync();

        Assert.False(outcome.Succeeded);
        Assert.Equal("installation_identity_key_provider_mismatch", outcome.ErrorCode);
        Assert.Empty(signer.SignedPayloads);
    }

    [Fact]
    public async Task KeyUnavailable_FailsClosed()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var service = CreateService(key,
            metadataProvider: new InstallationRegistrationTestSupport.FakeInstallationKeyMetadataProvider(key, @throw: true));

        var outcome = await service.ExportRequestAsync();

        Assert.False(outcome.Succeeded);
        Assert.Equal("installation_identity_key_unavailable", outcome.ErrorCode);
    }

    [Fact]
    public async Task KeyVersionMismatch_FailsClosed()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm, keyVersion: 2);
        var signer = new InstallationRegistrationTestSupport.FakeInstallationRegistrationSigner(key);
        var service = CreateService(key, signer: signer);

        var outcome = await service.ExportRequestAsync();

        Assert.False(outcome.Succeeded);
        Assert.Equal("installation_identity_key_mismatch", outcome.ErrorCode);
        Assert.Empty(signer.SignedPayloads);
    }

    [Fact]
    public async Task AcceptedRegistrationWithSameFacts_IsNotExportedAgain()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var service = CreateService(key);
        var request = await ExportAndReadRequestAsync(service, _exchangeDirectory);
        var responseFile = InstallationRegistrationTestSupport.WriteResponseFile(_exchangeDirectory, _vendorKey, request);
        Assert.True((await service.ImportResponseAsync(responseFile)).Succeeded);

        var second = await service.ExportRequestAsync();

        Assert.True(second.Succeeded);
        Assert.True(second.AlreadyRegistered);
        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, second.Decision);
        Assert.Equal("registration-test0001", second.VendorInstallationReference);
        Assert.Null(second.FilePath);
    }

    [Fact]
    public async Task SoftwareFactUpdate_ExportsANewRequest()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var service = CreateService(key);
        var firstRequest = await ExportAndReadRequestAsync(service, _exchangeDirectory);
        var firstResponse = InstallationRegistrationTestSupport.WriteResponseFile(
            _exchangeDirectory, _vendorKey, firstRequest);
        Assert.True((await service.ImportResponseAsync(firstResponse)).Succeeded);

        var patched = CreateService(key,
            time: new InstallationRegistrationTestSupport.FixedTimeProvider(Now.AddMinutes(5)),
            collector: new InstallationRegistrationTestSupport.FakeInventoryCollector(
                InstallationRegistrationTestSupport.FactsWithOsBuild("26200")));
        var secondOutcome = await patched.ExportRequestAsync();

        Assert.True(secondOutcome.Succeeded, secondOutcome.ErrorCode);
        Assert.False(secondOutcome.AlreadyRegistered);
        Assert.NotEqual(firstRequest.RequestId, secondOutcome.RequestId);
        Assert.NotNull(secondOutcome.FilePath);
    }

    [Fact]
    public async Task BaselineRollback_DoesNotReuseAnOlderHistoricalAcceptance()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var time = new InstallationRegistrationTestSupport.FixedTimeProvider(Now);
        var service = CreateService(key, time: time);

        // S1 accepted.
        var s1Request = await ExportAndReadRequestAsync(service, _exchangeDirectory);
        Assert.True((await service.ImportResponseAsync(
            InstallationRegistrationTestSupport.WriteResponseFile(_exchangeDirectory, _vendorKey, s1Request))).Succeeded);

        // S2 accepted (newer baseline).
        time.Advance(TimeSpan.FromMinutes(5));
        var s2Service = CreateService(key, time: time,
            collector: new InstallationRegistrationTestSupport.FakeInventoryCollector(
                InstallationRegistrationTestSupport.FactsWithOsBuild("26200")));
        var s2Request = await ExportAndReadRequestAsync(s2Service, _exchangeDirectory);
        Assert.True((await s2Service.ImportResponseAsync(
            InstallationRegistrationTestSupport.WriteResponseFile(_exchangeDirectory, _vendorKey, s2Request))).Succeeded);

        // Customer rolls back to S1: the historical S1 acceptance must not hide the newer S2 baseline.
        time.Advance(TimeSpan.FromMinutes(5));
        var rolledBack = CreateService(key, time: time,
            collector: new InstallationRegistrationTestSupport.FakeInventoryCollector(
                InstallationRegistrationTestSupport.FactsWithOsBuild("26100")));
        var outcome = await rolledBack.ExportRequestAsync();

        Assert.True(outcome.Succeeded, outcome.ErrorCode);
        Assert.False(outcome.AlreadyRegistered);
        Assert.NotNull(outcome.RequestId);
        Assert.NotEqual(s2Request.RequestId, outcome.RequestId);
        Assert.NotEqual(s1Request.RequestId, outcome.RequestId);
    }

    [Fact]
    public async Task HistoricalAcceptanceAlone_IsIgnoredWhenALaterAcceptanceExists()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var service = CreateService(key);
        var s1Request = await ExportAndReadRequestAsync(service, _exchangeDirectory);
        Assert.True((await service.ImportResponseAsync(
            InstallationRegistrationTestSupport.WriteResponseFile(_exchangeDirectory, _vendorKey, s1Request))).Succeeded);
        var s2Service = CreateService(key,
            time: new InstallationRegistrationTestSupport.FixedTimeProvider(Now.AddMinutes(10)),
            collector: new InstallationRegistrationTestSupport.FakeInventoryCollector(
                InstallationRegistrationTestSupport.FactsWithOsBuild("26200")));
        var s2Request = await ExportAndReadRequestAsync(s2Service, _exchangeDirectory);
        Assert.True((await s2Service.ImportResponseAsync(
            InstallationRegistrationTestSupport.WriteResponseFile(_exchangeDirectory, _vendorKey, s2Request))).Succeeded);

        // Newest acceptance is S2, but current facts are S1 -> a new request is required.
        var outcome = await CreateService(key,
            time: new InstallationRegistrationTestSupport.FixedTimeProvider(Now.AddMinutes(15))).ExportRequestAsync();

        Assert.True(outcome.Succeeded, outcome.ErrorCode);
        Assert.False(outcome.AlreadyRegistered);
    }

    [Fact]
    public async Task Import_TamperedSignature_FailsClosedWithoutConsumingTheRequest()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var service = CreateService(key);
        var request = await ExportAndReadRequestAsync(service, _exchangeDirectory);
        var responseFile = InstallationRegistrationTestSupport.WriteResponseFile(_exchangeDirectory, _vendorKey, request);
        var envelope = JsonSerializer.Deserialize<InstallationRegistrationResponseEnvelope>(
            File.ReadAllText(responseFile), InstallationRegistrationTestSupport.EnvelopeJsonOptions)!;
        envelope = envelope with { SignatureBase64 = Convert.ToBase64String(new byte[64]) };
        File.WriteAllText(responseFile, JsonSerializer.Serialize(envelope, InstallationRegistrationTestSupport.EnvelopeJsonOptions));

        var outcome = await service.ImportResponseAsync(responseFile);

        Assert.False(outcome.Succeeded);
        Assert.Equal("installation_registration_response_verification_failed", outcome.ErrorCode);

        // The real response is still acceptable afterwards.
        var validFile = InstallationRegistrationTestSupport.WriteResponseFile(_exchangeDirectory, _vendorKey, request, fileName: "valid.json");
        Assert.True((await service.ImportResponseAsync(validFile)).Succeeded);
    }

    [Fact]
    public async Task Import_NonceMismatch_FailsClosed()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var service = CreateService(key);
        var request = await ExportAndReadRequestAsync(service, _exchangeDirectory);
        var responseFile = InstallationRegistrationTestSupport.WriteResponseFile(
            _exchangeDirectory, _vendorKey, request,
            r => InstallationRegistrationTestSupport.DefaultAcceptedResponse(r) with { Nonce = "wrong-nonce" });

        var outcome = await service.ImportResponseAsync(responseFile);

        Assert.False(outcome.Succeeded);
        Assert.Equal("installation_registration_response_verification_failed", outcome.ErrorCode);
    }

    [Fact]
    public async Task Import_RequestIdMismatch_FailsClosed()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var service = CreateService(key);
        var request = await ExportAndReadRequestAsync(service, _exchangeDirectory);
        var responseFile = InstallationRegistrationTestSupport.WriteResponseFile(
            _exchangeDirectory, _vendorKey, request,
            r => InstallationRegistrationTestSupport.DefaultAcceptedResponse(r) with { RequestId = "another-request-id" });

        var outcome = await service.ImportResponseAsync(responseFile);

        Assert.False(outcome.Succeeded);
        Assert.Equal("installation_registration_request_not_found", outcome.ErrorCode);
    }

    [Fact]
    public async Task Import_ExpiredResponse_FailsClosed()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var service = CreateService(key);
        var request = await ExportAndReadRequestAsync(service, _exchangeDirectory);
        var responseFile = InstallationRegistrationTestSupport.WriteResponseFile(
            _exchangeDirectory, _vendorKey, request,
            r => InstallationRegistrationTestSupport.DefaultAcceptedResponse(r) with
            {
                IssuedAtUtc = Now.AddHours(-2),
                ValidUntilUtc = Now.AddHours(-1)
            });

        var outcome = await service.ImportResponseAsync(responseFile);

        Assert.False(outcome.Succeeded);
        Assert.Equal("installation_registration_response_verification_failed", outcome.ErrorCode);
    }

    [Fact]
    public async Task Import_Replay_ReturnsTheRecordedOutcomeWithoutASecondAccept()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var service = CreateService(key);
        var request = await ExportAndReadRequestAsync(service, _exchangeDirectory);
        var responseFile = InstallationRegistrationTestSupport.WriteResponseFile(_exchangeDirectory, _vendorKey, request);
        Assert.True((await service.ImportResponseAsync(responseFile)).Succeeded);

        // The decision state is durable, so a repeated import reconciles: it returns the recorded
        // outcome (AlreadyRegistered) and never records a second acceptance — this is the recovery
        // path for a crash between the durable decision write and the consumption marker.
        var replay = await service.ImportResponseAsync(responseFile);

        Assert.True(replay.Succeeded, replay.ErrorCode);
        Assert.True(replay.AlreadyRegistered);
        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, replay.Decision);
    }

    [Fact]
    public async Task Import_FileOutsideExchangeDirectory_IsRejected()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var service = CreateService(key);
        var request = await ExportAndReadRequestAsync(service, _exchangeDirectory);
        var outsidePath = Path.Combine(Path.GetTempPath(), "outside-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(outsidePath, File.ReadAllText(
            InstallationRegistrationTestSupport.WriteResponseFile(_exchangeDirectory, _vendorKey, request)));
        try
        {
            var outcome = await service.ImportResponseAsync(outsidePath);
            Assert.False(outcome.Succeeded);
            Assert.Equal("installation_registration_response_file_invalid", outcome.ErrorCode);
        }
        finally
        {
            File.Delete(outsidePath);
        }
    }

    [Fact]
    public async Task Import_MalformedFile_IsRejected()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var service = CreateService(key);
        var badFile = Path.Combine(_exchangeDirectory, "broken.json");
        File.WriteAllText(badFile, "{ not json");

        var outcome = await service.ImportResponseAsync(badFile);

        Assert.False(outcome.Succeeded);
        Assert.Equal("installation_registration_response_file_invalid", outcome.ErrorCode);
    }

    [Fact]
    public async Task Import_UntrustedVendorKey_FailsClosed()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var service = CreateService(key);
        var request = await ExportAndReadRequestAsync(service, _exchangeDirectory);
        using var rogueVendor = InstallationRegistrationTestSupport.TestSigningKey.CreateVendorKey("unknown-vendor-key");
        var responseFile = InstallationRegistrationTestSupport.WriteResponseFile(_exchangeDirectory, rogueVendor, request);

        var outcome = await service.ImportResponseAsync(responseFile);

        Assert.False(outcome.Succeeded);
        Assert.Equal("installation_registration_vendor_key_untrusted", outcome.ErrorCode);
    }

    [Fact]
    public async Task DisabledFeature_DoesNotExportOrImport()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var service = CreateService(key, options: new InstallationRegistrationOptions
        {
            Enabled = false,
            ExchangeDirectory = _exchangeDirectory,
        });

        var export = await service.ExportRequestAsync();
        var import = await service.ImportResponseAsync(Path.Combine(_exchangeDirectory, "none.json"));

        Assert.Equal("installation_registration_disabled", export.ErrorCode);
        Assert.Equal("installation_registration_disabled", import.ErrorCode);
    }

    [Fact]
    public async Task ExchangeDirectoryUnconfigured_FailsClosed()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var service = CreateService(key, options: new InstallationRegistrationOptions
        {
            Enabled = true,
            ExchangeDirectory = null,
        });

        var outcome = await service.ExportRequestAsync();

        Assert.False(outcome.Succeeded);
        Assert.Equal("installation_registration_exchange_unconfigured", outcome.ErrorCode);
    }

    [Fact]
    public async Task NotEnrolledInstallation_FailsClosed()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        var service = CreateService(key);

        var outcome = await service.ExportRequestAsync();

        Assert.False(outcome.Succeeded);
        Assert.Equal("installation_identity_not_enrolled", outcome.ErrorCode);
    }

    [Fact]
    public async Task FailingDecisionStatePersistence_NeverConsumesTheResponseAndRecoversOnRetry()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var service = CreateService(key);
        var request = await ExportAndReadRequestAsync(service, _exchangeDirectory);
        var responseFile = InstallationRegistrationTestSupport.WriteResponseFile(_exchangeDirectory, _vendorKey, request);

        // The first import hits a simulated SaveChanges failure while persisting the durable
        // decision state: the import must fail loudly and must NOT mark the response consumed.
        var importDatabase = new Data.DatabaseContext(
            new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase(_databaseName)
                .AddInterceptors(new FailFirstSaveChangesInterceptor())
                .Options);
        await using (var _ = importDatabase)
        {
            var failingService = CreateServiceFor(importDatabase, key);
            var failed = await failingService.ImportResponseAsync(responseFile);

            Assert.False(failed.Succeeded);
            Assert.Equal("installation_registration_decision_state_not_persisted", failed.ErrorCode);
            Assert.False(Directory.Exists(Path.Combine(_exchangeDirectory, "consumed")) &&
                Directory.GetFiles(Path.Combine(_exchangeDirectory, "consumed"), "*.consumed").Length > 0,
                "a consumed marker must never exist without a durable decision state");
        }

        // The retry (same response file, no injected failure) reconciles and completes the import.
        var retried = await service.ImportResponseAsync(responseFile);
        Assert.True(retried.Succeeded, retried.ErrorCode);
        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, retried.Decision);
        Assert.True(Directory.GetFiles(Path.Combine(_exchangeDirectory, "consumed"), "*.consumed").Length == 1);

        // The durable decision state exists exactly once.
        var decided = await _database.SecurityAuditEvents
            .Where(item => item.EventType == CustomerInstallationRegistrationService.AuditEventType)
            .ToListAsync();
        Assert.Contains(decided, item => item.DetailsJson!.Contains(request.RequestId) &&
            item.DetailsJson!.Contains("Accepted"));
    }

    [Fact]
    public async Task ReImportingAConsumedResponse_ReturnsTheRecordedOutcomeWithoutDoubleAccept()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var service = CreateService(key);
        var request = await ExportAndReadRequestAsync(service, _exchangeDirectory);
        var responseFile = InstallationRegistrationTestSupport.WriteResponseFile(_exchangeDirectory, _vendorKey, request);

        var first = await service.ImportResponseAsync(responseFile);
        Assert.True(first.Succeeded, first.ErrorCode);
        var acceptedCount = (await _database.SecurityAuditEvents
            .Where(item => item.EventType == CustomerInstallationRegistrationService.AuditEventType)
            .ToListAsync()).Count(item => item.DetailsJson!.Contains(request.RequestId) &&
            item.DetailsJson!.Contains("Accepted"));
        Assert.Equal(1, acceptedCount);

        var replay = await service.ImportResponseAsync(responseFile);

        Assert.True(replay.Succeeded, replay.ErrorCode);
        Assert.True(replay.AlreadyRegistered);
        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, replay.Decision);
        Assert.Equal(first.VendorInstallationReference, replay.VendorInstallationReference);
        acceptedCount = (await _database.SecurityAuditEvents
            .Where(item => item.EventType == CustomerInstallationRegistrationService.AuditEventType)
            .ToListAsync()).Count(item => item.DetailsJson!.Contains(request.RequestId) &&
            item.DetailsJson!.Contains("Accepted"));
        Assert.Equal(1, acceptedCount);
    }

    [Fact]
    public async Task ExportResolvesTheProductCodeFromTheCurrentInstalledLicense()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var service = CreateService(key);

        var request = await ExportAndReadRequestAsync(service, _exchangeDirectory);

        Assert.Equal("FARANOU-BASE", request.ProductCode);
    }

    [Fact]
    public async Task ExportWithoutAnInstalledLicense_FailsClosedInsteadOfGuessingAProduct()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName, LicenseInstallationKeyAssurance.HardwareTpm);
        await SeedIdentityWithFingerprintAsync(key, LicenseInstallationKeyAssurance.HardwareTpm);
        var current = await _database.InstalledLicenses
            .SingleAsync(item => item.InstallationId == InstallationId);
        _database.InstalledLicenses.Remove(current);
        await _database.SaveChangesAsync();
        var service = CreateService(key);

        var outcome = await service.ExportRequestAsync();

        Assert.False(outcome.Succeeded);
        Assert.Equal("installation_registration_product_code_unavailable", outcome.ErrorCode);
        Assert.Empty(Directory.GetFiles(_exchangeDirectory, "installation-registration-request-*.json"));
    }

    private CustomerInstallationRegistrationService CreateServiceFor(
        Data.DatabaseContext database,
        InstallationRegistrationTestSupport.TestSigningKey installationKey) =>
        new(
            database,
            Microsoft.Extensions.Options.Options.Create(new WindowsCngLicenseInstallationKeyOptions
            {
                ProviderName = installationKey.Metadata.ProviderName,
                KeyVersion = 1,
            }),
            Microsoft.Extensions.Options.Options.Create(new Infrastructure.Provisioning.CustomerProvisioningSettings
            {
                InstallationId = InstallationId,
                CustomerReference = CustomerReference,
            }),
            Microsoft.Extensions.Options.Options.Create(new InstallationRegistrationOptions
            {
                Enabled = true,
                ExchangeDirectory = _exchangeDirectory,
            }),
            new InstallationRegistrationTestSupport.FakeInstallationKeyMetadataProvider(installationKey),
            new InstallationRegistrationTestSupport.FakeInstallationRegistrationSigner(installationKey),
            new InstallationRegistrationTestSupport.FakeInventoryCollector(
                InstallationRegistrationTestSupport.DefaultFacts),
            new StaticTrustedKeyResolver(
            [
                new TrustedPublicKey(
                    InstallationRegistrationTestSupport.VendorKeyId,
                    LicenseAlgorithms.EcdsaP256Sha256,
                    _vendorKey.Metadata.PublicKeySubjectPublicKeyInfo)
            ]),
            new InstallationRegistrationTestSupport.FixedTimeProvider(Now),
            NullLogger<CustomerInstallationRegistrationService>.Instance);

    /// <summary>Fails the first SaveChangesAsync once, then passes: simulates the crash between
    /// the durable decision write and the consumption marker.</summary>
    private sealed class FailFirstSaveChangesInterceptor : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        private int _remaining = 1;

        public override Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> SavingChanges(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result)
        {
            if (_remaining-- > 0)
                throw new InvalidOperationException("simulated decision-state persistence failure");
            return result;
        }

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (_remaining-- > 0)
                throw new InvalidOperationException("simulated decision-state persistence failure");
            return ValueTask.FromResult(result);
        }
    }
}
