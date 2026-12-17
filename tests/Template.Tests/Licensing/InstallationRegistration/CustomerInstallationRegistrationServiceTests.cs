using System.Net;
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
    private static readonly string VendorBaseUrl = "https://vendor.example.com";

    private readonly Data.DatabaseContext _database = new(
        new DbContextOptionsBuilder<Data.DatabaseContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly InstallationRegistrationTestSupport.TestSigningKey _vendorKey =
        InstallationRegistrationTestSupport.TestSigningKey.CreateVendorKey();

    public void Dispose()
    {
        _vendorKey.Dispose();
        _database.Dispose();
    }

    private Domain.InstallationIdentity EnrolledIdentity(
        Infrastructure.Licensing.LicenseInstallationKeyAssurance assurance) => new()
    {
        InstallationId = InstallationId,
        KeyId = InstallationRegistrationTestSupport.CustomerKeyId,
        KeyVersion = 1,
        ProviderName = assurance == Infrastructure.Licensing.LicenseInstallationKeyAssurance.HardwareTpm
            ? WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName
            : WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
        AssuranceLevel = assurance.ToString(),
        OsInstallationMarkerDigest = new string('a', 64),
        PublicKeyFingerprint = new string('b', 64),
        PublicKeySubjectPublicKeyInfoBase64 = string.Empty,
        SoftwareProviderRiskAcceptedAtUtc = assurance ==
            Infrastructure.Licensing.LicenseInstallationKeyAssurance.SoftwareProtected
                ? new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)
                : null,
        State = Domain.InstallationIdentity.StateCurrent,
        ProvisionedAtUtc = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
    };

    private CustomerInstallationRegistrationService CreateService(
        InstallationRegistrationTestSupport.TestSigningKey installationKey,
        HttpMessageHandler handler,
        InstallationRegistrationTestSupport.FixedTimeProvider time,
        InstallationRegistrationOptions? options = null,
        IInstallationServerInventoryCollector? collector = null)
    {
        return new CustomerInstallationRegistrationService(
            _database,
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
            Microsoft.Extensions.Options.Options.Create(options ?? new InstallationRegistrationOptions
            {
                Enabled = true,
                VendorBaseUrl = VendorBaseUrl,
            }),
            new InstallationRegistrationTestSupport.FakeInstallationKeyMetadataProvider(installationKey),
            new InstallationRegistrationTestSupport.FakeInstallationRegistrationSigner(installationKey),
            collector ?? new InstallationRegistrationTestSupport.FakeInventoryCollector(
                InstallationRegistrationTestSupport.DefaultFacts),
            new StaticTrustedKeyResolver(
            [
                new TrustedPublicKey(
                    InstallationRegistrationTestSupport.VendorKeyId,
                    LicenseAlgorithms.EcdsaP256Sha256,
                    _vendorKey.Metadata.PublicKeySubjectPublicKeyInfo)
            ]),
            new InstallationRegistrationTestSupport.FakeHttpClientFactory(handler),
            time,
            NullLogger<CustomerInstallationRegistrationService>.Instance);
    }

    [Fact]
    public async Task HardwareTpmInstallation_RegistersAndStoresTheAcceptedOutcome()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
            Infrastructure.Licensing.LicenseInstallationKeyAssurance.HardwareTpm);
        _database.InstallationIdentities.Add(EnrolledIdentity(
            Infrastructure.Licensing.LicenseInstallationKeyAssurance.HardwareTpm));
        await _database.SaveChangesAsync();
        var handler = new InstallationRegistrationTestSupport.FakeVendorRegistrationHandler(_vendorKey);
        var service = CreateService(key, handler, new InstallationRegistrationTestSupport.FixedTimeProvider(DateTimeOffset.UtcNow));

        var outcome = await service.RegisterAsync();

        Assert.True(outcome.Succeeded);
        Assert.False(outcome.AlreadyRegistered);
        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, outcome.Decision);
        Assert.Equal("registration-test0001", outcome.VendorInstallationReference);
        Assert.Equal("HardwareTpm", outcome.AssuranceLevel);
        Assert.Null(outcome.ErrorCode);
        Assert.Equal(1, handler.CallCount);
        Assert.NotNull(handler.LastRequest);
        Assert.Equal("HardwareTpm", handler.LastRequest!.Identity.AssuranceLevel);
        Assert.Equal(CustomerReference, handler.LastRequest.CustomerReference);
        Assert.Equal(InstallationId, handler.LastRequest.InstallationId);

        var audit = await _database.SecurityAuditEvents
            .Where(item => item.EventType == CustomerInstallationRegistrationService.AuditEventType)
            .ToListAsync();
        Assert.Contains(audit, item => item.DetailsJson!.Contains("Accepted"));
    }

    [Fact]
    public async Task AlreadyAcceptedRegistrationWithSameFacts_IsNotResubmitted()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
            Infrastructure.Licensing.LicenseInstallationKeyAssurance.HardwareTpm);
        _database.InstallationIdentities.Add(EnrolledIdentity(
            Infrastructure.Licensing.LicenseInstallationKeyAssurance.HardwareTpm));
        await _database.SaveChangesAsync();
        var handler = new InstallationRegistrationTestSupport.FakeVendorRegistrationHandler(_vendorKey);
        var service = CreateService(key, handler, new InstallationRegistrationTestSupport.FixedTimeProvider(DateTimeOffset.UtcNow));

        var first = await service.RegisterAsync();
        Assert.True(first.Succeeded);

        var second = await service.RegisterAsync();

        Assert.True(second.Succeeded);
        Assert.True(second.AlreadyRegistered);
        Assert.Equal(InstallationRegistrationContract.DecisionAccepted, second.Decision);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task NoTpmInstallation_SoftwareProtectedRequestAndHonestAssurance()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
            Infrastructure.Licensing.LicenseInstallationKeyAssurance.SoftwareProtected);
        _database.InstallationIdentities.Add(EnrolledIdentity(
            Infrastructure.Licensing.LicenseInstallationKeyAssurance.SoftwareProtected));
        await _database.SaveChangesAsync();
        var handler = new InstallationRegistrationTestSupport.FakeVendorRegistrationHandler(_vendorKey);
        var service = CreateService(key, handler, new InstallationRegistrationTestSupport.FixedTimeProvider(DateTimeOffset.UtcNow));

        var outcome = await service.RegisterAsync();

        Assert.True(outcome.Succeeded);
        Assert.Equal("SoftwareProtected", outcome.AssuranceLevel);
        Assert.NotNull(handler.LastRequest);
        Assert.Equal("SoftwareProtected", handler.LastRequest!.Identity.AssuranceLevel);
        Assert.Equal(WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
            handler.LastRequest.Identity.ProviderName);
    }

    [Fact]
    public async Task UntrustedVendorKeyFailsClosed()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
            Infrastructure.Licensing.LicenseInstallationKeyAssurance.HardwareTpm);
        _database.InstallationIdentities.Add(EnrolledIdentity(
            Infrastructure.Licensing.LicenseInstallationKeyAssurance.HardwareTpm));
        await _database.SaveChangesAsync();
        var handler = new InstallationRegistrationTestSupport.FakeVendorRegistrationHandler(
            InstallationRegistrationTestSupport.TestSigningKey.CreateVendorKey("unknown-vendor-key"));
        var service = CreateService(key, handler, new InstallationRegistrationTestSupport.FixedTimeProvider(DateTimeOffset.UtcNow));

        var outcome = await service.RegisterAsync();

        Assert.False(outcome.Succeeded);
        Assert.Equal("installation_registration_vendor_key_untrusted", outcome.ErrorCode);
    }

    [Fact]
    public async Task ResponseBindingMismatchFailsClosed()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
            Infrastructure.Licensing.LicenseInstallationKeyAssurance.HardwareTpm);
        _database.InstallationIdentities.Add(EnrolledIdentity(
            Infrastructure.Licensing.LicenseInstallationKeyAssurance.HardwareTpm));
        await _database.SaveChangesAsync();
        var handler = new InstallationRegistrationTestSupport.FakeVendorRegistrationHandler(
            _vendorKey,
            request => InstallationRegistrationTestSupport.FakeVendorRegistrationHandler
                .DefaultAcceptedResponse(request) with { Nonce = "wrong-nonce" });
        var service = CreateService(key, handler, new InstallationRegistrationTestSupport.FixedTimeProvider(DateTimeOffset.UtcNow));

        var outcome = await service.RegisterAsync();

        Assert.False(outcome.Succeeded);
        Assert.Equal("installation_registration_response_verification_failed", outcome.ErrorCode);
    }

    [Fact]
    public async Task TransportFailureIsAuditedWithoutCrashing()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
            Infrastructure.Licensing.LicenseInstallationKeyAssurance.HardwareTpm);
        _database.InstallationIdentities.Add(EnrolledIdentity(
            Infrastructure.Licensing.LicenseInstallationKeyAssurance.HardwareTpm));
        await _database.SaveChangesAsync();
        using var handler = new ThrowingHandler();
        var service = CreateService(key, handler, new InstallationRegistrationTestSupport.FixedTimeProvider(DateTimeOffset.UtcNow));

        var outcome = await service.RegisterAsync();

        Assert.False(outcome.Succeeded);
        Assert.Equal("installation_registration_transport_failed", outcome.ErrorCode);
    }

    [Fact]
    public async Task DisabledFeatureAnswersWithoutNetwork()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
            Infrastructure.Licensing.LicenseInstallationKeyAssurance.HardwareTpm);
        _database.InstallationIdentities.Add(EnrolledIdentity(
            Infrastructure.Licensing.LicenseInstallationKeyAssurance.HardwareTpm));
        await _database.SaveChangesAsync();
        var handler = new InstallationRegistrationTestSupport.FakeVendorRegistrationHandler(_vendorKey);
        var service = CreateService(key, handler, new InstallationRegistrationTestSupport.FixedTimeProvider(DateTimeOffset.UtcNow),
            new InstallationRegistrationOptions { Enabled = false, VendorBaseUrl = VendorBaseUrl });

        var outcome = await service.RegisterAsync();

        Assert.False(outcome.Succeeded);
        Assert.Equal("installation_registration_disabled", outcome.ErrorCode);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task NotEnrolledInstallationFailsClosed()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
            Infrastructure.Licensing.LicenseInstallationKeyAssurance.HardwareTpm);
        var handler = new InstallationRegistrationTestSupport.FakeVendorRegistrationHandler(_vendorKey);
        var service = CreateService(key, handler, new InstallationRegistrationTestSupport.FixedTimeProvider(DateTimeOffset.UtcNow));

        var outcome = await service.RegisterAsync();

        Assert.False(outcome.Succeeded);
        Assert.Equal("installation_identity_not_enrolled", outcome.ErrorCode);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task HttpsIsRequiredForTheVendorAddress()
    {
        using var key = InstallationRegistrationTestSupport.TestSigningKey.CreateInstallationKey(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
            Infrastructure.Licensing.LicenseInstallationKeyAssurance.HardwareTpm);
        _database.InstallationIdentities.Add(EnrolledIdentity(
            Infrastructure.Licensing.LicenseInstallationKeyAssurance.HardwareTpm));
        await _database.SaveChangesAsync();
        var handler = new InstallationRegistrationTestSupport.FakeVendorRegistrationHandler(_vendorKey);
        var service = CreateService(key, handler, new InstallationRegistrationTestSupport.FixedTimeProvider(DateTimeOffset.UtcNow),
            new InstallationRegistrationOptions { Enabled = true, VendorBaseUrl = "http://vendor.example.com" });

        var outcome = await service.RegisterAsync();

        Assert.False(outcome.Succeeded);
        Assert.Equal("installation_registration_vendor_unconfigured", outcome.ErrorCode);
        Assert.Equal(0, handler.CallCount);
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("simulated network failure");
    }
}
