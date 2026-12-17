using System.Security.Cryptography;
using System.Text;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

public sealed class Pkcs11SigningProviderTests
{
    [Fact]
    public async Task UnavailableOfflineRevocationProviderFailsClosed()
    {
        var provider = new UnavailableOfflineRevocationSigningProvider();

        var result = await provider.SignAsync(Encoding.UTF8.GetBytes("{\"sequence\":1}"));

        Assert.False(result.Succeeded);
        Assert.Equal("signing_provider_unavailable", result.ErrorCode);
    }

    [Fact]
    public void OptionsRequireDistinctVersionedPurposeSpecificKeyIds()
    {
        var options = ValidOptions();
        options.Validate();

        options.ProvisioningKey.KeyId = options.LicenseKey.KeyId;
        Assert.Throws<InvalidOperationException>(options.Validate);

        options.ProvisioningKey.KeyId = "vendor-package";
        Assert.Throws<InvalidOperationException>(options.Validate);

        options.ProvisioningKey.KeyId = "vendor-package-2026-v1";
        options.OfflineRevocationKey.KeyId = options.LicenseKey.KeyId;
        Assert.Throws<InvalidOperationException>(options.Validate);

        options.OfflineRevocationKey.KeyId = "vendor-revocation";
        Assert.Throws<InvalidOperationException>(options.Validate);
    }

    [Fact]
    public void ProductionSoftwareSigningRequiresExplicitRiskAcceptance()
    {
        var options = ValidOptions();
        options.AssuranceLevel = "Software";
        Assert.Throws<InvalidOperationException>(() => options.Validate(isProduction: true));

        options.AcceptSoftwareKeyRisk = true;
        options.Validate(isProduction: true);
    }

    [Fact]
    public void UnknownAssuranceLevelIsRejected()
    {
        var options = ValidOptions();
        options.AssuranceLevel = "Automatic";
        Assert.Throws<InvalidOperationException>(options.Validate);
    }

    [Fact]
    public async Task SoftHsmModuleInProductionStopsStartupEvenWhenTheRestOfTheConfigurationIsIncomplete()
    {
        // CodeRabbit regression: the environment policy must run before the IsConfigured early
        // return and before the Validate catch, so a Production host pointing at SoftHSM with a
        // missing PIN cannot quietly start with signing merely unavailable.
        var options = new Pkcs11SigningOptions
        {
            ModulePath = Path.Combine(Path.GetTempPath(), "softhsm2.dll"),
            TokenLabel = "VendorProductionToken",
            // UserPin deliberately missing: IsConfigured() is false, Validate() never runs.
            AssuranceLevel = string.Empty
        };
        var services = new ServiceCollection();
        await using var provider = services.BuildServiceProvider();
        var service = new Pkcs11SigningAssuranceStartupService(
            Options.Create(options),
            new TestHostEnvironment(Environments.Production),
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<Pkcs11SigningAssuranceStartupService>.Instance);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.StartAsync(CancellationToken.None));
        Assert.Contains("SoftHSM", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DevelopmentKeyIdentifiersOutsideDevelopmentStopStartupEvenWhenIncomplete()
    {
        var options = new Pkcs11SigningOptions
        {
            ModulePath = Path.Combine(Path.GetTempPath(), "hsm-module.dll"),
            TokenLabel = "FaranouVendorDev",
            // No PIN: the configuration is incomplete, but the Development artefact policy is fatal.
            LicenseKey = new Pkcs11SigningKeyOptions { KeyId = "license-dev-v1" }
        };
        var services = new ServiceCollection();
        await using var provider = services.BuildServiceProvider();
        var service = new Pkcs11SigningAssuranceStartupService(
            Options.Create(options),
            new TestHostEnvironment(Environments.Production),
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<Pkcs11SigningAssuranceStartupService>.Instance);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.StartAsync(CancellationToken.None));
        Assert.Contains("Development", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task IncompletePkcs11ConfigurationWithoutPolicyViolationStaysNonFatal()
    {
        // Ordinary incompleteness (no SoftHSM, no Development artefacts) must keep the host alive:
        // fail-closed signing, usable panel, no crash.
        var options = new Pkcs11SigningOptions
        {
            ModulePath = Path.Combine(Path.GetTempPath(), "hsm-module.dll"),
            TokenLabel = "VendorProductionToken"
        };
        var audit = new RecordingAuditWriter();
        var services = new ServiceCollection();
        services.AddScoped<IVendorAuditWriter>(_ => audit);
        await using var provider = services.BuildServiceProvider();
        var service = new Pkcs11SigningAssuranceStartupService(
            Options.Create(options),
            new TestHostEnvironment(Environments.Production),
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<Pkcs11SigningAssuranceStartupService>.Instance);

        await service.StartAsync(CancellationToken.None);

        Assert.Null(audit.LastRequest);
    }

    [Fact]
    public async Task InvalidAssuranceLevelWithCleanIdentifiersStaysNonFatalAndFailClosed()
    {
        // An assurance level that is simply wrong is a configuration error, not a security-policy
        // violation: the host must keep starting (signing unavailable) and never throw.
        var options = ValidOptions();
        options.AssuranceLevel = "Automatic";
        var audit = new RecordingAuditWriter();
        var services = new ServiceCollection();
        services.AddScoped<IVendorAuditWriter>(_ => audit);
        await using var provider = services.BuildServiceProvider();
        var service = new Pkcs11SigningAssuranceStartupService(
            Options.Create(options),
            new TestHostEnvironment(Environments.Staging),
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<Pkcs11SigningAssuranceStartupService>.Instance);

        await service.StartAsync(CancellationToken.None);

        Assert.Null(audit.LastRequest);
    }

    [Fact]
    public async Task ProductionSoftwareAssurance_AuditsExplicitRiskAcceptanceBeforeStartupCompletes()
    {
        var options = ValidOptions();
        options.AssuranceLevel = "Software";
        options.AcceptSoftwareKeyRisk = true;
        var audit = new RecordingAuditWriter();
        var services = new ServiceCollection();
        services.AddScoped<IVendorAuditWriter>(_ => audit);
        await using var provider = services.BuildServiceProvider();
        var service = new Pkcs11SigningAssuranceStartupService(
            Options.Create(options),
            new TestHostEnvironment(Environments.Production),
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<Pkcs11SigningAssuranceStartupService>.Instance);

        await service.StartAsync(CancellationToken.None);

        Assert.Equal("vendor.signing.assurance.software-risk-accepted", audit.LastRequest?.ActionCode);
        Assert.Equal("signing_assurance", audit.LastRequest?.SubjectType);
    }

    [Fact]
    public async Task ProductionSoftwareAssurance_AuditFailurePreventsStartup()
    {
        var options = ValidOptions();
        options.AssuranceLevel = "Software";
        options.AcceptSoftwareKeyRisk = true;
        var audit = new RecordingAuditWriter { Fail = true };
        var services = new ServiceCollection();
        services.AddScoped<IVendorAuditWriter>(_ => audit);
        await using var provider = services.BuildServiceProvider();
        var service = new Pkcs11SigningAssuranceStartupService(
            Options.Create(options),
            new TestHostEnvironment(Environments.Production),
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<Pkcs11SigningAssuranceStartupService>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.StartAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ProductionHardwareAssuranceAuditsSelectedAssuranceBeforeStartupCompletes()
    {
        var options = ValidOptions();
        options.AssuranceLevel = "Hardware";
        var audit = new RecordingAuditWriter();
        var services = new ServiceCollection();
        services.AddScoped<IVendorAuditWriter>(_ => audit);
        await using var provider = services.BuildServiceProvider();
        var service = new Pkcs11SigningAssuranceStartupService(
            Options.Create(options),
            new TestHostEnvironment(Environments.Production),
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<Pkcs11SigningAssuranceStartupService>.Instance);

        await service.StartAsync(CancellationToken.None);

        Assert.Equal("vendor.signing.assurance.hardware-selected", audit.LastRequest?.ActionCode);
        Assert.Equal("signing_assurance", audit.LastRequest?.SubjectType);
    }

    [Fact]
    public async Task ProductionHardwareAssuranceAuditFailurePreventsStartup()
    {
        var options = ValidOptions();
        options.AssuranceLevel = "Hardware";
        var audit = new RecordingAuditWriter { Fail = true };
        var services = new ServiceCollection();
        services.AddScoped<IVendorAuditWriter>(_ => audit);
        await using var provider = services.BuildServiceProvider();
        var service = new Pkcs11SigningAssuranceStartupService(
            Options.Create(options),
            new TestHostEnvironment(Environments.Production),
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<Pkcs11SigningAssuranceStartupService>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.StartAsync(CancellationToken.None));
    }

    [Fact]
    public async Task StagingSoftwareAssurance_DoesNotRequireProductionAuditSink()
    {
        var options = ValidOptions();
        options.AssuranceLevel = "Software";
        var services = new ServiceCollection();
        await using var provider = services.BuildServiceProvider();
        var service = new Pkcs11SigningAssuranceStartupService(
            Options.Create(options),
            new TestHostEnvironment(Environments.Staging),
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<Pkcs11SigningAssuranceStartupService>.Instance);

        await service.StartAsync(CancellationToken.None);
    }

    [Fact]
    public async Task LicenseProviderSignsCanonicalBytesAndWritesMetadataOnlyAudit()
    {
        var payload = Encoding.UTF8.GetBytes("{\"license\":\"canonical\"}");
        var module = new RecordingPkcs11SigningModule(
            LicenseSigningResult.Success("vendor-license-2026-v1", LicenseAlgorithms.EcdsaP256Sha256, new byte[64]));
        var audit = new RecordingAuditWriter();
        var provider = new Pkcs11LicenseSigningProvider(
            module,
            Options.Create(ValidOptions()),
            audit,
            NullLogger<Pkcs11LicenseSigningProvider>.Instance);

        var result = await provider.SignAsync(payload);

        Assert.True(result.Succeeded);
        Assert.Equal(payload, module.LastPayload);
        Assert.Equal("vendor-license-2026-v1", module.LastKey?.KeyId);
        Assert.NotNull(audit.LastRequest);
        Assert.Equal("vendor.signing.license.vendor-license-2026-v1.succeeded", audit.LastRequest.ActionCode);
        Assert.Equal("signing_operation", audit.LastRequest.SubjectType);
        Assert.Null(audit.LastRequest.SubjectId);
    }

    [Fact]
    public async Task ProvisioningProviderUsesItsOwnKeyAndAuditsFailure()
    {
        var module = new RecordingPkcs11SigningModule(LicenseSigningResult.Unavailable());
        var audit = new RecordingAuditWriter();
        var provider = new Pkcs11ProvisioningSigningProvider(
            module,
            Options.Create(ValidOptions()),
            audit,
            NullLogger<Pkcs11ProvisioningSigningProvider>.Instance);

        var result = await provider.SignAsync(Encoding.UTF8.GetBytes("{\"package\":1}"));

        Assert.False(result.Succeeded);
        Assert.Equal("vendor-package-2026-v1", module.LastKey?.KeyId);
        Assert.Equal("vendor.signing.provisioning.vendor-package-2026-v1.failed", audit.LastRequest?.ActionCode);
    }

    [Fact]
    public async Task OfflineRevocationProviderUsesItsOwnKeyAndAuditsMetadataOnly()
    {
        var payload = Encoding.UTF8.GetBytes("{\"schemaVersion\":1,\"sequence\":12}");
        var module = new RecordingPkcs11SigningModule(
            LicenseSigningResult.Success("vendor-revocation-2026-v1", LicenseAlgorithms.EcdsaP256Sha256, new byte[64]));
        var audit = new RecordingAuditWriter();
        var provider = new Pkcs11OfflineRevocationSigningProvider(
            module,
            Options.Create(ValidOptions()),
            audit,
            NullLogger<Pkcs11OfflineRevocationSigningProvider>.Instance);

        var result = await provider.SignAsync(payload);

        Assert.True(result.Succeeded);
        Assert.Equal(payload, module.LastPayload);
        Assert.Equal("vendor-revocation-2026-v1", module.LastKey?.KeyId);
        Assert.Equal("vendor.signing.offline-revocation.vendor-revocation-2026-v1.succeeded", audit.LastRequest?.ActionCode);
        Assert.Equal("signing_operation", audit.LastRequest?.SubjectType);
        Assert.Null(audit.LastRequest?.SubjectId);
    }

    [Fact]
    public async Task AuditFailureDiscardsSuccessfulSignatureAndFailsClosed()
    {
        var module = new RecordingPkcs11SigningModule(
            LicenseSigningResult.Success("vendor-license-2026-v1", LicenseAlgorithms.EcdsaP256Sha256, new byte[64]));
        var audit = new RecordingAuditWriter { Fail = true };
        var provider = new Pkcs11LicenseSigningProvider(
            module,
            Options.Create(ValidOptions()),
            audit,
            NullLogger<Pkcs11LicenseSigningProvider>.Instance);

        var result = await provider.SignAsync(Encoding.UTF8.GetBytes("canonical"));

        Assert.False(result.Succeeded);
        Assert.Equal("signing_provider_unavailable", result.ErrorCode);
    }

    private static Pkcs11SigningOptions ValidOptions() => new()
    {
        ModulePath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "pkcs11-test-module")),
        TokenLabel = "FaranouVendorCI",
        UserPin = "test-only-pin",
        AssuranceLevel = "Software",
        LicenseKey = new Pkcs11SigningKeyOptions { KeyId = "vendor-license-2026-v1" },
        ProvisioningKey = new Pkcs11SigningKeyOptions { KeyId = "vendor-package-2026-v1" },
        OfflineRevocationKey = new Pkcs11SigningKeyOptions { KeyId = "vendor-revocation-2026-v1" }
    };

    private sealed class RecordingPkcs11SigningModule(LicenseSigningResult result) : IPkcs11SigningModule
    {
        public Pkcs11SigningKeyOptions? LastKey { get; private set; }
        public byte[]? LastPayload { get; private set; }

        public ValueTask<LicenseSigningResult> SignAsync(
            Pkcs11SigningKeyOptions key,
            ReadOnlyMemory<byte> canonicalPayload,
            CancellationToken cancellationToken = default)
        {
            LastKey = key;
            LastPayload = canonicalPayload.ToArray();
            return ValueTask.FromResult(result);
        }

        public ValueTask<bool> IsAvailableAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(true);
    }

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Faranou.Vendor.Host.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class RecordingAuditWriter : IVendorAuditWriter
    {
        public VendorAuditWriteRequest? LastRequest { get; private set; }
        public bool Fail { get; init; }

        public Task<VendorAuditWriteResult> AppendAsync(
            VendorAuditWriteRequest request,
            CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            if (Fail)
            {
                throw new InvalidOperationException("simulated audit failure");
            }

            return Task.FromResult(new VendorAuditWriteResult(Guid.NewGuid(), new string('a', 64), new string('b', 64)));
        }
    }
}
